using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    public static partial class BridgeChecks
    {
        private const string InviteTag = "[LivingWorld:test] invite ";
        private static readonly Dictionary<string, InviteCaseResult> inviteResults = new Dictionary<string, InviteCaseResult>();
        private static bool inviteRunning, inviteStarted;
        private static int savedInviteParty = -1, savedInvitePawn = -1, savedInviteFigure = -1, savedInviteDeadline;
        private static int savedPrimaryHome = -1, savedVisitHome = -1, savedCompletedParent = -1, savedCompletedChild = -1, savedCompletedLord = -1;
        private static int savedFixtureTown = -1;
        private static Invitation savedInviteRecord;
        private static readonly HashSet<int> savedCorePawns = new HashSet<int>();
        private static readonly HashSet<(int map, int lord)> savedCoreLords = new HashSet<(int, int)>();
        private static readonly HashSet<int> savedGuestPawns = new HashSet<int>();
        private static readonly HashSet<(int map, int lord)> savedGuestLords = new HashSet<(int, int)>();
        private static readonly List<string> saveInviteErrors = new List<string>();
        private static int inviteLifeSent;
        private static int inviteLifeLastDeparture = -1;
        private static bool inviteLifeSpacing = true;
        private static readonly HashSet<int> lifeTrips = new HashSet<int>();
        private static readonly HashSet<int> lifeArrivals = new HashSet<int>();
        private static readonly InviteCaseResult guestEvidence = new InviteCaseResult();
        private static int savedGuestParty = -1, savedGuestFigure = -1, savedGuestWorldPawn = -1, savedGuestChild = -1;
        private static Action oldGuestOption;
        private static bool savedNativePrompt;
        private static int savedGuestCompletedFigure = -1, savedGuestCompletedPawn = -1, savedGuestCompletedChild = -1, savedGuestCompletedCooldown;

        private sealed class InviteCaseResult
        {
            internal readonly List<string> errors = new List<string>();
            internal readonly List<string> missing = new List<string>();
            internal int assertions;
            internal void Check(bool condition, string assertion)
            {
                assertions++;
                if (!condition) errors.Add(assertion);
            }
            internal void Missing(string prerequisite) => missing.Add(prerequisite);
            internal string Outcome => errors.Count > 0 ? "FAIL" : missing.Count > 0 ? "SKIP" : "PASS";
        }

        private static void InviteRegister()
        {
            if (AutoTest.Plan != "arrivals" && AutoTest.Plan != "hospitality" && AutoTest.Plan != "life") return;
            AutoTest.Hourly.Add(InviteHourly);
            AutoTest.Checks.Add(InviteChecks);
            AutoTest.DailyMetrics.Add(() => $"invite invited={Invitations.StatInvited} dispatched={Invitations.StatDispatched} came={Invitations.StatCame} ended={Invitations.StatEnded} unbound={Invitations.StatUnbound}");
            if (AutoTest.Plan == "arrivals")
            {
                AutoTest.BeforeSave.Insert(0, InviteBeforeSave);
                AutoTest.AfterReload.Add(InviteAfterReload);
            }
            else if (AutoTest.Plan == "hospitality")
            {
                AutoTest.BeforeSave.Insert(0, GuestBeforeSave);
                AutoTest.AfterReload.Add(GuestAfterReload);
            }
            else AutoTest.AfterReload.Add(() => Bridge.ObserveVisitReturn = ObserveLifeReturn);
        }

        private static void InviteCase(string id, Action<InviteCaseResult> run)
        {
            if (inviteRunning || inviteResults.ContainsKey(id)) return;
            inviteRunning = true;
            var result = new InviteCaseResult();
            try { run(result); }
            catch (Exception e) { result.errors.Add(e.ToString()); }
            finally { inviteRunning = false; }
            if (result.assertions == 0 && result.missing.Count == 0 && result.errors.Count == 0)
                result.Missing("target assertion");
            if (AutoTest.Plan == "arrivals")
            {
                foreach (string prerequisite in result.missing)
                    result.Check(false, "unmet required prerequisite: " + prerequisite);
                result.missing.Clear();
            }
            inviteResults.Add(id, result);
            Log.Message($"{InviteTag}{id} {result.Outcome} ({result.assertions} assertions) {string.Join("; ", result.errors.Concat(result.missing))}");
        }

        private static IEnumerable<string> InviteChecks()
        {
            if (AutoTest.Plan == "life") FinishInviteLife();
            string[] expected = AutoTest.Plan switch
            {
                "arrivals" => Enumerable.Range(1, 14).Select(i => "i" + i).ToArray(),
                "hospitality" => new[] { "i-hosp", "i-hosp-recog" },
                "life" => new[] { "i-life", "i-life-controlled" },
                _ => new[] { "i-removal" },
            };
            var problems = new List<string>();
            int pass = 0, fail = 0, skip = 0;
            var missing = new List<string>();
            foreach (string id in expected)
            {
                if (!inviteResults.TryGetValue(id, out var result) || (result.missing.Count > 0 && id != "i-life"))
                {
                    missing.Add(id);
                    problems.Add($"invite {id}: missing {string.Join("; ", result?.missing ?? new List<string> { "case" })}");
                }
                switch (result?.Outcome ?? (AutoTest.Plan == "arrivals" ? "FAIL" : "SKIP"))
                {
                    case "FAIL": fail++; break;
                    case "SKIP": skip++; break;
                    default: pass++; break;
                }
                if (result != null) problems.AddRange(result.errors.Select(error => $"invite {id}: {error}"));
            }
            Log.Message($"{InviteTag}pass={pass} fail={fail} skip={skip} expected={expected.Length} missing={string.Join(",", missing)}");
            return problems;
        }

        private sealed class InviteFixture : IDisposable
        {
            internal readonly LivingWorldComponent comp = LivingWorldComponent.Instance;
            internal readonly Map map = Neighbourhood.Home;
            internal readonly Invitation old;
            internal readonly Dictionary<int, int> cooldowns;
            internal readonly bool figures = LivingWorldMod.Settings.figures, parties = LivingWorldMod.Settings.worldParties, holds = LivingWorldMod.Settings.arrivalHolds;
            internal readonly int gap;
            internal readonly int partyLimit = LivingWorldMod.Settings.maxParties;
            /// <summary>NPC town-to-town visits are LW_Visitors parties too: a fixture that looks for the one new visitors party must not find them (specs/traffic.md).</summary>
            internal readonly bool npcVisitors = LivingWorldMod.Settings.npcVisitors;
            internal readonly HashSet<WorldParty> beforeParties = new HashSet<WorldParty>(WorldParty.All);
            internal readonly HashSet<Pawn> beforePawns = new HashSet<Pawn>(PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead);
            internal readonly HashSet<Lord> beforeLords;
            internal readonly List<IncidentContext> contexts;
            internal readonly List<Figure> figuresBefore;
            internal readonly List<QueuedIncident> queue;
            internal readonly Map activeMap;
            internal readonly bool chanceKin = Kin.TestAlways;
            internal readonly List<(StoryState state, Dictionary<IncidentDef, int> ticks)> clocks = new List<(StoryState, Dictionary<IncidentDef, int>)>();
            internal readonly List<(IncidentWorker worker, object tick, object result)> fireCaches = new List<(IncidentWorker, object, object)>();
            internal Map secondHome;
            internal Settlement secondParent;
            internal Pawn secondChild;
            internal IntVec3 childCell;
            internal List<Thought_Memory> previousMemories;
            internal readonly List<Message> messages = (LiveMessagesField?.GetValue(null) as List<Message>)?.ToList();
            internal readonly List<IArchivable> archive = Find.Archive.ArchivablesListForReading.ToList();
            internal readonly HashSet<Letter> letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            internal readonly List<Letter> queuedLetters = QueuedInviteLetters().ToList();
            internal readonly (int invited, int dispatched, int came, int ended, int unbound, int neighbour, int merchants, int visitors, int arrived, int lords, int kin) counters;
            internal readonly IDisposable fresh;
            internal CompSettlementLife town;
            internal readonly List<CompSettlementLife> createdTowns = new List<CompSettlementLife>();
            internal Pawn child, parent;
            internal Figure figure;
            internal bool keep;
            internal Faction Faction => town.Settlement.Faction;
            internal int Now => Find.TickManager.TicksGame;

            internal InviteFixture()
            {
                fresh = FreshUnrelatedLease();
                Rand.PushState(0x494E5654);
                gap = comp.lastNeighbourVisitTick;
                old = comp.invitation;
                cooldowns = new Dictionary<int, int>(comp.inviteCooldowns);
                activeMap = Current.Game.CurrentMap;
                contexts = comp.contexts.ToList();
                figuresBefore = comp.figures.ToList();
                queue = QueueList.ToList();
                foreach (Map loaded in Find.Maps)
                    clocks.Add((loaded.StoryState, new Dictionary<IncidentDef, int>(loaded.StoryState.lastFireTicks)));
                foreach (IncidentDef def in new[] { IncidentDefOf.VisitorGroup, IncidentDefOf.TraderCaravanArrival })
                {
                    IncidentWorker worker = def.Worker;
                    fireCaches.Add((worker, InviteFireTick.GetValue(worker), InviteFireResult.GetValue(worker)));
                }
                beforeLords = new HashSet<Lord>(Find.Maps.SelectMany(m => m.lordManager.lords));
                counters = (Invitations.StatInvited, Invitations.StatDispatched, Invitations.StatCame, Invitations.StatEnded,
                    Invitations.StatUnbound, Neighbours.StatSent, Bridge.StatMerchants, Bridge.StatVisitors, Bridge.StatVisitsArrived, Bridge.StatVisitLords, Kin.StatVisits);
                LivingWorldMod.Settings.figures = true;
                LivingWorldMod.Settings.worldParties = true;
                LivingWorldMod.Settings.npcVisitors = false;
                LivingWorldMod.Settings.arrivalHolds = false;
                if (AutoTest.Plan is "arrivals" or "life")
                    LivingWorldMod.Settings.maxParties = Math.Max(partyLimit, beforeParties.Count + 4);
                Kin.TestAlways = false;
                comp.invitation = null;
            }

            internal bool SetUp(InviteCaseResult result, bool reportPreviousTown = false, Faction excludedFaction = null)
            {
                if (!Invitations.GoodHome(map))
                {
                    result.Missing("loaded surface player home");
                    return false;
                }
                child = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => Invitations.EligibleChild(p, map) && p.relations != null
                    && p.needs?.mood != null);
                if (child == null)
                {
                    result.Missing("spawned free colonist with relations and mood at " + map.Parent.Label);
                    return false;
                }
                var reachable = comp.activeSettlements.Where(s => s.Active && s.Settlement.Faction != excludedFaction && Bridge.CanSendVisitors(s.Settlement.Faction)
                    && !s.Settlement.Faction.defeated && !s.Settlement.Faction.def.permanentEnemy && s.Settlement.Faction.PlayerGoodwill >= 0
                    && s.Settlement.Tile.Layer == map.Tile.Layer && !s.Settlement.Faction.HostileTo(Faction.OfPlayer)
                    && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile))
                    .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, map.Tile)).ThenBy(s => s.Settlement.ID);
                bool requireTrader = AutoTest.Plan == "arrivals";
                bool localSource = requireTrader || AutoTest.Plan == "life";
                if (localSource)
                {
                    if (reportPreviousTown && reachable.FirstOrDefault() is CompSettlementLife previous)
                    {
                        float distance = Find.WorldGrid.ApproxDistanceInTiles(previous.Settlement.Tile, map.Tile);
                        Log.Message($"{InviteTag}i1 previous fixture origin={previous.Settlement.Label} distance={distance:F1} walking={Invitations.CheckWalking(previous, map, null)}");
                    }
                    // Use a local source with native worker eligibility and room for a secondary home.
                    town = reachable.FirstOrDefault(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, map.Tile) <= Neighbours.Range / 2
                        && CanSupplyVisits(s.Settlement.Faction, map) && (!requireTrader || Neighbours.CanSendTraders(s.Settlement.Faction, map)));
                    if (town == null)
                    {
                        Faction faction = Find.FactionManager.AllFactionsListForReading.OrderBy(f => f.loadID)
                            .FirstOrDefault(f => f != excludedFaction && CanSupplyVisits(f, map) && (!requireTrader || Neighbours.CanSendTraders(f, map)));
                        if (faction == null)
                        {
                            result.Missing("peaceful faction permitted by the native " + (requireTrader ? "visitor and trader workers" : "visitor worker")
                                + " at " + map.Parent.Label);
                            return false;
                        }
                        town = AddTown(faction, result);
                    }
                }
                else town = reachable.FirstOrDefault();
                if (town == null)
                {
                    if (!localSource)
                        result.Missing(excludedFaction == null ? "reachable peaceful visitor town"
                            : $"reachable peaceful visitor town from an alternate faction (held town faction: {excludedFaction.Name})");
                    return false;
                }
                previousMemories = child.needs?.mood?.thoughts?.memories?.Memories.ToList();
                parent = FreshParent();
                figure = Figures.Register(parent, FigureRole.Kin, town.Settlement);
                if (figure == null)
                {
                    result.Missing("registered Kin");
                    return false;
                }
                figure.kinOfId = child.thingIDNumber;
                child.relations.AddDirectRelation(PawnRelationDefOf.Parent, parent);
                bool available = figure.Available && parent.Faction != null && parent.Faction.leader != parent && parent.GetLord() == null
                    && parent.holdingOwner == null && !parent.IsPrisoner && !parent.IsSlave && !Invitations.QuestReserved(parent)
                    && Invitations.ChildOf(figure, out Map childHome) == child && childHome == map;
                result.Check(available, "fixture has a free world parent and the exact spawned child");
                return available;
            }

            internal CompSettlementLife AddTown(Faction faction, InviteCaseResult result, string name = "Invitation test town")
            {
                if (!FindInviteTile(map.Tile, map.Tile, out PlanetTile tile))
                {
                    result.Missing($"unoccupied passable test-town tile within {Neighbours.Range / 2} tiles of {map.Tile} for {faction.Name}");
                    return null;
                }
                var settlement = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
                settlement.Tile = tile;
                settlement.SetFaction(faction);
                settlement.Name = name;
                CompSettlementLife life = settlement.GetComponent<CompSettlementLife>();
                if (life == null)
                {
                    result.Missing("Living World settlement component on the test town");
                    return null;
                }
                createdTowns.Add(life);
                Find.WorldObjects.Add(settlement);
                Rand.PushState(0x494E5654);
                try { SettlementEconomy.Seed(life); }
                finally { Rand.PopState(); }
                comp.activeSettlements.Add(life);
                comp.StateFor(faction).settlements.Add(life);
                return life;
            }

            internal void ClearFireCaches()
            {
                foreach (var (worker, _, _) in fireCaches) InviteFireTick.SetValue(worker, -1);
            }

            internal Pawn FreshParent()
            {
                Pawn pawn = TestPeople.New(Faction.RandomPawnKind(), Faction);
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
                return pawn;
            }

            internal Invitation Seed()
            {
                var record = new Invitation
                {
                    figureId = figure.id, childId = child.thingIDNumber, townId = town.Settlement.ID, factionId = Faction.loadID,
                    parentName = parent.LabelShort, childName = child.LabelShort, townName = town.Settlement.Label,
                    createdTick = Now, expiresTick = Now + Invitations.LapseDays * GenDate.TicksPerDay,
                };
                comp.invitation = record;
                return record;
            }

            internal WorldParty DispatchFixture(bool atDoor = true, Map destination = null)
            {
                destination ??= child.Map;
                if (destination == null) destination = map;
                var record = Seed();
                var def = IncidentDefOf.VisitorGroup;
                var party = WorldParty.Launch(LWPartyDefOf.LW_Visitors, Faction, town.Settlement, destination.Parent);
                party.deferredDef = def;
                party.deferredParms = new IncidentParms { target = destination, faction = Faction, points = 160, pawnCount = 2 };
                if (atDoor) party.Tile = destination.Tile;
                record.partyId = party.ID;
                record.mapParentId = destination.Parent.ID;
                record.dispatchedTick = Now;
                record.state = InviteState.Dispatched;
                record.expectedWorker = def.Worker;
                record.worker = def.Worker.GetType() == typeof(IncidentWorker_VisitorGroup_LW) ? InviteWorker.Core : InviteWorker.Hospitality;
                comp.inviteCooldowns[parent.thingIDNumber] = Now + Invitations.CooldownDays * GenDate.TicksPerDay;
                return party;
            }

            public void Dispose()
            {
                try
                {
                    if (keep) return;
                    comp.invitation = old;
                    foreach (WorldParty party in WorldParty.All.Where(p => !beforeParties.Contains(p)).ToArray()) party.Disband();
                    foreach (Map loaded in new[] { map, secondHome }.Where(m => m != null))
                        foreach (Lord lord in loaded.lordManager.lords.Where(l => !beforeLords.Contains(l)).ToArray())
                        {
                            IncidentContext context = Bridge.ContextOf(lord);
                            if (context != null && !contexts.Contains(context)) comp.contexts.Remove(context);
                            loaded.lordManager.RemoveLord(lord);
                        }
                    if (parent != null) child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, parent);
                    if (secondChild != null && secondChild != child && parent != null)
                        secondChild.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, parent);
                    if (child != null && secondHome != null && child.Map == secondHome)
                    {
                        child.DeSpawn();
                        GenSpawn.Spawn(child, childCell, map);
                    }
                    foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Where(p => !beforePawns.Contains(p)).ToArray())
                    {
                        if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                        else if (!pawn.Destroyed && !pawn.Discarded && pawn.holdingOwner == null) pawn.Destroy();
                    }
                    if (previousMemories != null && child.needs?.mood?.thoughts?.memories?.Memories is List<Thought_Memory> memories)
                    {
                        memories.Clear();
                        memories.AddRange(previousMemories);
                    }
                    comp.figures.Clear();
                    comp.figures.AddRange(figuresBefore);
                    Figures.ResetCache();
                    comp.contexts.Clear();
                    comp.contexts.AddRange(contexts);
                    QueueList.Clear();
                    QueueList.AddRange(queue);
                    foreach (var (state, ticks) in clocks)
                    {
                        state.lastFireTicks.Clear();
                        foreach (var pair in ticks) state.lastFireTicks.Add(pair.Key, pair.Value);
                    }
                    if (secondHome != null && Find.Maps.Contains(secondHome)) Current.Game.DeinitAndRemoveMap(secondHome, notifyPlayer: false);
                    if (secondParent?.Spawned == true) secondParent.Destroy();
                    foreach (CompSettlementLife created in createdTowns)
                    {
                        comp.activeSettlements.Remove(created);
                        comp.StateFor(created.Settlement.Faction).settlements.Remove(created);
                        if (created.Settlement.Spawned) created.Settlement.Destroy();
                    }
                    Current.Game.CurrentMap = activeMap;
                    foreach (Letter letter in Find.LetterStack.LettersListForReading.Where(l => !letters.Contains(l)).ToArray()) Find.LetterStack.RemoveLetter(letter);
                    List<Letter> pendingLetters = QueuedInviteLetters();
                    pendingLetters.Clear();
                    pendingLetters.AddRange(queuedLetters);
                    if (messages != null && LiveMessagesField.GetValue(null) is List<Message> live)
                    {
                        live.Clear();
                        live.AddRange(messages);
                    }
                    List<IArchivable> entries = Find.Archive.ArchivablesListForReading;
                    entries.Clear();
                    entries.AddRange(archive);
                    comp.inviteCooldowns = cooldowns;
                    comp.lastNeighbourVisitTick = gap;
                    (Invitations.StatInvited, Invitations.StatDispatched, Invitations.StatCame, Invitations.StatEnded,
                        Invitations.StatUnbound, Neighbours.StatSent, Bridge.StatMerchants, Bridge.StatVisitors, Bridge.StatVisitsArrived, Bridge.StatVisitLords, Kin.StatVisits) = counters;
                }
                finally
                {
                    LivingWorldMod.Settings.figures = figures;
                    LivingWorldMod.Settings.worldParties = parties;
                    LivingWorldMod.Settings.npcVisitors = npcVisitors;
                    LivingWorldMod.Settings.arrivalHolds = holds;
                    LivingWorldMod.Settings.maxParties = partyLimit;
                    foreach (var (worker, tick, result) in fireCaches)
                    {
                        InviteFireTick.SetValue(worker, tick);
                        InviteFireResult.SetValue(worker, result);
                    }
                    Kin.TestAlways = chanceKin;
                    Rand.PopState();
                    fresh.Dispose();
                }
            }
        }

        private static readonly FieldInfo InviteQueuedLettersField = AccessTools.DeclaredField(typeof(LetterStack), "letterQueue");
        private static readonly FieldInfo InviteFireTick = AccessTools.DeclaredField(typeof(IncidentWorker), "lastCheckCanRunTick");
        private static readonly FieldInfo InviteFireResult = AccessTools.DeclaredField(typeof(IncidentWorker), "lastCanRunResult");

        private static List<Letter> QueuedInviteLetters() => (List<Letter>)InviteQueuedLettersField.GetValue(Find.LetterStack);

        private static bool CanSupplyVisits(Faction faction, Map map) => FactionState.IsSimulated(faction) && !faction.defeated
            && !faction.def.permanentEnemy && !faction.HostileTo(Faction.OfPlayer) && faction.PlayerGoodwill >= 0
            && Bridge.CanSendVisitors(faction) && IncidentDefOf.VisitorGroup.Worker is IncidentWorker_PawnsArrive worker
            && worker.FactionCanBeGroupSource(faction, new IncidentParms { target = map, faction = faction });

        private static bool FindInviteTile(PlanetTile primary, PlanetTile origin, out PlanetTile tile)
        {
            PlanetTile found = PlanetTile.Invalid;
            primary.Layer.Filler.FloodFill(primary, t => !Find.World.Impassable(t) && !t.Tile.WaterCovered, (t, steps) =>
            {
                if (steps > 12) return true;
                if (steps == 0 || Find.WorldObjects.AnyWorldObjectAt(t)
                    || Find.WorldGrid.ApproxDistanceInTiles(primary, t) > Neighbours.Range / 2
                    || Find.WorldGrid.ApproxDistanceInTiles(origin, t) > Neighbours.Range) return false;
                found = t;
                return true;
            });
            tile = found;
            return tile.Valid && Find.WorldReachability.CanReach(origin, tile);
        }

        private static bool WithSecondHome(InviteFixture fixture, InviteCaseResult result, bool moveChild)
        {
            Map primary = fixture.map;
            Settlement town = fixture.town.Settlement;
            if (!FindInviteTile(primary.Tile, town.Tile, out PlanetTile tile))
            {
                result.Missing($"unoccupied passable secondary home tile near {primary.Tile} and within {Neighbours.Range} tiles of {town.Label} ({town.Tile})");
                return false;
            }
            var settlement = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
            fixture.secondParent = settlement;
            settlement.Tile = tile;
            settlement.SetFaction(Faction.OfPlayer);
            settlement.Name = "Invitation test home";
            Find.WorldObjects.Add(settlement);
            Map home = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(75, 1, 75), null);
            fixture.secondHome = home;
            if (!Invitations.GoodHome(home) || Neighbourhood.Home != primary)
            {
                result.Missing("second loaded home distinct from the unchanged primary home");
                return false;
            }
            if (moveChild)
            {
                fixture.secondChild = fixture.child;
                fixture.childCell = fixture.child.Position;
                fixture.child.DeSpawn();
                GenSpawn.Spawn(fixture.child, CellFinder.RandomClosewalkCellNear(home.Center, home, 8), home);
                bool moved = Invitations.ChildOf(fixture.figure, out Map actual) == fixture.child && actual == home;
                result.Check(moved, "child is a spawned free colonist at the second home");
                if (!moved) return false;
            }
            InviteBlock walking = Invitations.CheckWalking(fixture.town, home, null);
            result.Check(walking == InviteBlock.None, $"test town can walk to the secondary home (walking={walking})");
            if (walking != InviteBlock.None) return false;
            return true;
        }

        private static void RunVisit(WorldParty party, bool suppressSmallTraders = true)
        {
            Faction faction = party.Faction;
            var traders = faction.def.visitorTraderKinds;
            try
            {
                if (suppressSmallTraders && party.deferredDef.Worker.GetType() == typeof(IncidentWorker_VisitorGroup_LW))
                    faction.def.visitorTraderKinds = null;
                ArrArriveMethod.Invoke(party, null);
            }
            finally { faction.def.visitorTraderKinds = traders; }
        }

        private static void WithInvite(string id, Action<InviteCaseResult, InviteFixture> run)
        {
            InviteCase(id, result =>
            {
                int merchants = Bridge.StatMerchants;
                using (var fixture = new InviteFixture())
                    if (fixture.SetUp(result, reportPreviousTown: id == "i1")) run(result, fixture);
                result.Check(Bridge.StatMerchants == merchants, "fixture restores the merchant metric after teardown");
            });
        }

        private static void InviteHourly()
        {
            if (inviteRunning || ArrTick <= GenDate.TicksPerHour * 4 || AidComp.lastDailyTick < 0 || Neighbourhood.Home == null) return;
            if (AutoTest.Plan == "life")
            {
                InviteLife();
                return;
            }
            if (inviteStarted) return;
            inviteStarted = true;
            if (AutoTest.Plan == "hospitality")
            {
                // Recognition probe first: it reinstalls the live adapter afterwards, so i-hosp below runs on the restored control.
                InviteCase("i-hosp-recog", HospRecogRecognition);
                InviteHospitality(guestEvidence);
                return;
            }
            WithInvite("i1", (result, f) =>
            {
                InviteDeparture(result, f);
                foreach (bool fails in new[] { false, true })
                    InviteSubcase(result, fails ? "failed trader fallthrough" : "selected trader control",
                        other => InviteTraderSlot(result, other, fails));
                InviteSubcase(result, "visitor slot of The Reeve", other => InviteReeveSlot(result, other));
            });
            WithInvite("i2", InviteSecondHome);
            WithInvite("i2-reeve", InviteReeveTwoHomes);
            WithInvite("i3", (result, f) =>
            {
                InviteRealArrival(result, f);
                foreach (string control in new[] { "solo", "trader and stock", "sole trader", "incoming relation", "published target", "borrowed visitor",
                    "duplicate slot", "reorder slots", "replace list", "append foreign slot" })
                    InviteSubcase(result, control, other => CoreRosterControl(result, other, control));
            });
            WithInvite("i4", (result, f) =>
            {
                InviteArrivalVeto(result, f);
                InviteSubcase(result, "caravan child link", other => InviteCaravanChild(result, other));
                InviteSubcase(result, "save inside transfer", other => InviteSaveInTransfer(result, other));
                foreach (string fault in new[] { "late lord read", "quest publication", "quest home change", "late parent reservation",
                    "new leader", "captured stand-in", "foreign stand-in lord", "mixed roster", "partial maker", "post-letter exception" })
                    InviteSubcase(result, fault, other => CoreArrivalFault(result, other, fault));
            });
            WithInvite("i5", InviteTransit);
            WithInvite("i6", InviteLapse);
            WithInvite("i7", (result, f) =>
            {
                InviteDispatchOwnership(result, f);
                foreach (bool earlierPrefix in new[] { false, true })
                    InviteSubcase(result, earlierPrefix ? "earlier worker recursion" : "late cold goodwill",
                        other => InviteLastLaunchCallback(result, other, earlierPrefix));
                InviteSubcase(result, "ordinary source after clean decline", other => InviteOrdinaryFallback(result, other));
                InviteSubcase(result, "ordinary faction on declined dispatch", other => InviteOrdinaryDecline(result, other));
                InviteSubcase(result, "throwing storyteller acknowledgement", other => InviteThrowingAcknowledgement(result, other));
            });
            WithInvite("i8", InviteQuest);
            WithInvite("i9", (result, f) =>
            {
                InviteFate(result, f);
                foreach (string fate in new[] { "capture and release", "kidnap", "death", "town ownership" })
                    InviteSubcase(result, fate, other => InviteLiveFate(result, other, fate));
            });
            WithInvite("i10", InviteReadPath);
            WithInvite("i11", InviteArrivalOwnership);
            WithInvite("i12", InviteWithdrawal);
            WithInvite("i13", InviteMatters);
        }

        private static void InviteTransit(InviteCaseResult result, InviteFixture f)
        {
            WorldParty party = f.DispatchFixture(false);
            Invitation record = Invitations.Current;
            party.holdState = ArrivalHold.Waiting;
            party.holdUntilTick = f.Now + GenDate.TicksPerHour;
            result.Check(Invitations.ValidateTransit(record, party) == null && Invitations.MatterAt(f.Now)?.target.WorldObject == party,
                "held outbound leg retains original parms and booking and supplies the Region target");
            FactionRelation relation = f.Faction.RelationWith(Faction.OfPlayer);
            FactionRelationKind kind = relation.kind;
            try
            {
                relation.kind = FactionRelationKind.Hostile;
                result.Check(Invitations.ValidateTransit(record, party) == InviteEnd.TownLost, "hostility on a valid outbound leg ends TownLost");
                party.phase = PartyPhase.Returning;
                result.Check(Invitations.ValidateTransit(record, party) == InviteEnd.DidNotCome, "returning with parameters precedes hostility");
            }
            finally { relation.kind = kind; }
            party.phase = PartyPhase.Outbound;
            PlanetTile originalTile = party.destinationTile;
            int absentLayer = int.MaxValue;
            result.Check(!Find.WorldGrid.PlanetLayers.ContainsKey(absentLayer), "fixture layer is missing");
            party.destinationTile = new PlanetTile(originalTile.tileId, absentLayer);
            try
            {
                result.Check(Invitations.ValidateTransit(record, party) == InviteEnd.DidNotCome && Invitations.MatterAt(f.Now)?.dueTick == -1,
                    "matching numeric tile on a removed destination layer is a stale leg with unknown ETA");
            }
            finally { party.destinationTile = originalTile; }
            int originalDestination = party.destinationId;
            party.destinationId = -1;
            result.Check(Invitations.ValidateTransit(record, party) == InviteEnd.DidNotCome, "lost map parent ends physical leg");
            party.destinationId = originalDestination;
            party.deferredParms = null;
            result.Check(Invitations.ValidateTransit(record, party) == InviteEnd.DidNotCome, "unowned consumed parms ends physical leg");
            int ended = Invitations.StatEnded;
            Invitations.HourlyTick(f.comp);
            Invitations.HourlyTick(f.comp);
            result.Check(Invitations.Current == null && Invitations.StatEnded == ended + 1, "two transit validations consume one end");
        }

        private static void InviteLapse(InviteCaseResult result, InviteFixture f)
        {
            Invitation inv = f.Seed();
            int ended = Invitations.StatEnded;
            Find.WorldPawns.RemovePawn(f.parent);
            GenSpawn.Spawn(f.parent, CellFinder.RandomClosewalkCellNear(f.map.Center, f.map, 5), f.map);
            try
            {
                result.Check(!Invitations.TryGetSlot(f.town, f.map, f.Now, out _, out _), "temporary map ownership cannot claim ordinary slot");
                Invitations.HourlyTick(f.comp);
                result.Check(Invitations.Current == inv, "temporary spawn preserves pending record");
            }
            finally
            {
                if (f.parent.Spawned) f.parent.DeSpawn();
                if (!Find.WorldPawns.Contains(f.parent)) Find.WorldPawns.PassToWorld(f.parent);
            }
            f.map.StoryState.lastFireTicks.Remove(IncidentDefOf.VisitorGroup);
            f.map.StoryState.lastFireTicks.Remove(IncidentDefOf.TraderCaravanArrival);
            result.Check(Invitations.TryGetSlot(f.town, f.map, f.Now, out Invitation restored, out Map home) && restored == inv && home == f.map,
                $"return to free world custody restores the same eligible slot before expiry (walking={Invitations.CheckWalking(f.town, f.map, null)})");
            inv.expiresTick = f.Now;
            inv.createdTick = inv.expiresTick - Invitations.LapseDays * GenDate.TicksPerDay;
            Invitations.HourlyTick(f.comp);
            result.Check(Invitations.Current == null && Invitations.StatEnded == ended + 1 && !f.comp.inviteCooldowns.ContainsKey(f.parent.thingIDNumber) && InviteMessageCount("LW_Invite_End_Expired", f) == 1,
                "fifteen-day lapse ends once without a departure cooldown");
        }

        private static void InviteFate(InviteCaseResult result, InviteFixture f)
        {
            void EndsAs(InviteEnd reason, Action apply, Action restore, string name)
            {
                Invitation inv = f.Seed();
                try
                {
                    apply();
                    result.Check(Invitations.ValidateIdentity(inv, f.Now, out _, out _) == reason, name);
                    Invitations.HourlyTick(f.comp);
                    result.Check(Invitations.Current == null, name + " releases exact booking");
                }
                finally { restore(); }
            }
            EndsAs(InviteEnd.Unavailable, () => f.figure.status = FigureStatus.Captured, () => f.figure.status = FigureStatus.Active, "capture with living figure");
            int originalHome = f.figure.homeId;
            EndsAs(InviteEnd.Unavailable, () => f.figure.homeId = -1, () => f.figure.homeId = originalHome, "recorded parent town changes");
            EndsAs(InviteEnd.Unavailable, () => f.child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, f.parent),
                () => f.child.relations.AddDirectRelation(PawnRelationDefOf.Parent, f.parent), "actual Parent relation broken");
            bool defeated = f.Faction.defeated;
            EndsAs(InviteEnd.TownLost, () => f.Faction.defeated = true, () => f.Faction.defeated = defeated, "standing town's faction defeated");
            Invitation booking = f.Seed();
            LivingWorldMod.Settings.figures = false;
            Invitations.ObserveSettings();
            LivingWorldMod.Settings.figures = true;
            result.Check(Invitations.Current != booking, "off/on in one moment does not revive the booking");
        }

        private static void InviteLiveFate(InviteCaseResult result, InviteFixture f, string fate)
        {
            Invitation record = f.Seed();
            int ended = Invitations.StatEnded;
            if (fate == "town ownership")
            {
                Settlement settlement = f.town.Settlement;
                Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != f.Faction && !x.IsPlayer);
                if (other == null) { result.Missing("different owner for the town"); return; }
                AccessTools.Field(typeof(WorldObject), "factionInt").SetValue(settlement, other);
                try
                {
                    Invitations.HourlyTick(f.comp);
                    result.Check(Invitations.Current == null && Invitations.StatEnded == ended + 1
                        && InviteMessageCount("LW_Invite_End_TownLost", f) == 1, "settlement with same ID and different owner cannot keep the booked identity");
                }
                finally { AccessTools.Field(typeof(WorldObject), "factionInt").SetValue(settlement, f.parent.Faction); }
                return;
            }

            if (fate == "death")
                f.parent.Kill(null);
            else
            {
                Find.WorldPawns.RemovePawn(f.parent);
                GenSpawn.Spawn(f.parent, CellFinder.RandomClosewalkCellNear(f.map.Center, f.map, 5), f.map);
                if (fate == "kidnap") Faction.OfPlayer.kidnapped.Kidnap(f.parent, f.child);
                else f.parent.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            }
            try
            {
                Invitations.HourlyTick(f.comp);
                result.Check(Invitations.Current == null && Invitations.StatEnded == ended + 1
                    && InviteMessageCount("LW_Invite_End_Unavailable", f) == 1, $"actual {fate} ends booking exactly once");
                if (fate == "capture and release")
                {
                    f.parent.guest.SetGuestStatus(null);
                    result.Check(!f.parent.IsPrisoner && Invitations.Current != record, "real release does not resurrect a spent booking");
                }
            }
            finally
            {
                if (fate == "kidnap" && Faction.OfPlayer.kidnapped.KidnappedPawnsListForReading.Contains(f.parent))
                    Faction.OfPlayer.kidnapped.RemoveKidnappedPawn(f.parent);
            }
        }

        private static void InviteCaravanChild(InviteCaseResult result, InviteFixture f)
        {
            WorldParty party = f.DispatchFixture();
            IntVec3 cell = f.child.Position;
            Caravan caravan = null;
            f.child.DeSpawn();
            try
            {
                caravan = CaravanMaker.MakeCaravan(new[] { f.child }, Faction.OfPlayer, f.map.Tile, addToWorldPawnsIfNotAlready: true);
                f.child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, f.parent);
                result.Check(caravan.PawnsListForReading.Contains(f.child) && Invitations.KnownChild(f.child.thingIDNumber) == f.child,
                    "known child with broken Parent link is owned by an actual caravan");
                int arrived = Bridge.StatVisitsArrived;
                RunVisit(party);
                result.Check(InviteMessageCount("LW_Invite_End_Unavailable", f) == 1 && InviteMessageCount("LW_Invite_Fail_NotHome", f) == 0
                    && Bridge.StatVisitsArrived == arrived + 1 && !f.parent.Spawned, "known broken caravan link ends Unavailable behind one ordinary arrival");
            }
            finally
            {
                if (caravan?.PawnsListForReading.Contains(f.child) == true) caravan.RemovePawn(f.child);
                if (caravan?.Spawned == true) caravan.Destroy();
                if (Find.WorldPawns.Contains(f.child)) Find.WorldPawns.RemovePawn(f.child);
                if (!f.child.Spawned) GenSpawn.Spawn(f.child, cell, f.map);
                if (!f.child.relations.DirectRelationExists(PawnRelationDefOf.Parent, f.parent))
                    f.child.relations.AddDirectRelation(PawnRelationDefOf.Parent, f.parent);
            }
        }

        private static void InviteReadPath(InviteCaseResult result, InviteFixture f)
        {
            if (!WithSecondHome(f, result, moveChild: true)) return;
            InviteReadSnapshot snapshot = InviteReadSnapshot.Capture(f.comp);
            var rng = (ArrRandSeed.GetValue(null), ArrRandIterations.GetValue(null));
            result.Check(snapshot.TryRadius(f.map, out float primary) && primary >= Neighbours.Range
                && snapshot.TryRadius(f.secondHome, out float second) && second >= Neighbours.Range, "two checked home radii");
            result.Check(Invitations.RowState(f.figure, snapshot, f.Now, out InviteBlock open, out _) == null && open == InviteBlock.None,
                "unbooked eligible row reads both the live child and walking eligibility");
            FactionRelation relation = f.Faction.RelationWith(Faction.OfPlayer);
            int goodwill = relation.baseGoodwill;
            try
            {
                relation.baseGoodwill = -1;
                result.Check(Invitations.CannotInvite(f.figure, InviteReadSnapshot.Capture(f.comp), out string cold) == InviteBlock.Cold
                    && !cold.NullOrEmpty(), "unbooked cold row reads its actual goodwill refusal");
            }
            finally { relation.baseGoodwill = goodwill; }
            Invitation inv = f.Seed();
            string state = Invitations.RowState(f.figure, snapshot, f.Now, out InviteBlock block, out string tooltip);
            result.Check(block == InviteBlock.Invited && !tooltip.NullOrEmpty() && !state.NullOrEmpty() && Invitations.Current == inv,
                "visible booked row has its precise state and refusal reason");
            foreach (float width in new[] { 640f, 1000f })
            {
                var hit = Page_People.InviteHitRects(new Rect(0f, 0f, width, width < 780f ? 84f : 60f), width);
                result.Check(hit.action.width > 0 && !hit.action.Overlaps(hit.pin) && !hit.action.Overlaps(hit.jump) && !hit.pin.Overlaps(hit.jump),
                    $"width {width} separates action, pin and jump");
            }
            result.Check(rng.Equals((ArrRandSeed.GetValue(null), ArrRandIterations.GetValue(null))), "invitation draw model consumes no RNG");
            Invitations.Withdraw(inv);
            IntVec3 position = f.child.Position;
            f.child.DeSpawn();
            try
            {
                InviteReadSnapshot unavailable = InviteReadSnapshot.Capture(f.comp);
                result.Check(Invitations.CannotInvite(f.figure, unavailable, out _) == InviteBlock.NoChild, "unspawned child gives NoChild");
            }
            finally { GenSpawn.Spawn(f.child, position, f.secondHome); }
        }

        private static void InviteWithdrawal(InviteCaseResult result, InviteFixture f)
        {
            Invitation first = f.Seed();
            result.Check(Invitations.Withdraw(first) && Invitations.Current == null && !f.comp.inviteCooldowns.ContainsKey(f.parent.thingIDNumber),
                "pending withdrawal releases booking without cooldown");
            WorldParty party = f.DispatchFixture();
            Invitation second = Invitations.Current;
            IncidentParms original = party.deferredParms;
            party.holdState = ArrivalHold.Waiting;
            party.holdUntilTick = f.Now + GenDate.TicksPerHour;
            result.Check(!Invitations.Withdraw(first) && Invitations.Current == second, "stale withdrawal preserved later booking");
            result.Check(Invitations.Withdraw(second) && party.deferredParms == original && party.holdState == ArrivalHold.Waiting && party.Spawned,
                "dispatched withdrawal leaves original party, hold and parameters");
            result.Check(Invitations.CannotInvite(f.figure, null, out _) == InviteBlock.Cooldown, "spent departure blocks same parent");
            f.comp.inviteCooldowns[f.parent.thingIDNumber] = f.Now;
            InviteBlock expired = Invitations.CannotInvite(f.figure, null, out _);
            result.Check(expired == InviteBlock.None, $"exact expiry can book again (booking={expired})");
            InviteWorker realType = Invitations.WorkerOf(IncidentDefOf.VisitorGroup, IncidentDefOf.VisitorGroup.Worker);
            var workerField = AccessTools.DeclaredField(typeof(IncidentDef), "workerInt");
            IncidentDef def = IncidentDefOf.VisitorGroup;
            IncidentWorker worker = def.Worker;
            try
            {
                Invitation launched = f.Seed();
                launched.state = InviteState.Dispatched;
                launched.dispatchedTick = f.Now;
                launched.partyId = party.ID;
                launched.mapParentId = f.map.Parent.ID;
                launched.expectedWorker = worker;
                launched.worker = realType;
                workerField.SetValue(def, new IncidentWorker_VisitorGroup_LW { def = def });
                Invitations.HourlyTick(f.comp);
                result.Check(Invitations.Current == null && party.deferredParms == original && party.Spawned,
                    "same-type worker replacement silently releases only the claim");
            }
            finally { workerField.SetValue(def, worker); }
        }

        private static void InviteMatters(InviteCaseResult result, InviteFixture f)
        {
            Invitation inv = f.Seed();
            Matter pending = Invitations.MatterAt(f.Now);
            result.Check(pending?.sortId == inv.figureId && pending.dueTick == inv.expiresTick && pending.target.WorldObject == f.town.Settlement,
                "pending matter uses town target and expiry");
            WorldParty party = f.DispatchFixture(false);
            LivingWorldMod.Settings.arrivalHolds = true;
            party.holdState = ArrivalHold.Waiting;
            party.holdUntilTick = f.Now + GenDate.TicksPerHour;
            List<Matter> matters = OpenMatters.Build(f.Now);
            result.Check(matters.Count(m => m.target.WorldObject == party) == 1 && matters.Any(m => m.kind == MatterKind.Invite
                && m.target.WorldObject == party && m.dueTick == party.holdUntilTick && m.urgent), "held invitation owns one urgent matter with the same deadline");
            party.Disband();
            Matter stale = Invitations.MatterAt(f.Now);
            result.Check(stale?.dueTick == -1 && stale.target.WorldObject == f.town.Settlement, "missing party falls back to town and unknown ETA");
            Invitations.HourlyTick(f.comp);
            result.Check(Invitations.MatterAt(f.Now) == null, "terminal invitation disappears from matters");
        }

        private static bool BookInvite(InviteCaseResult result, InviteFixture fixture)
        {
            bool booked = Invitations.Invite(fixture.figure.id)
                && Invitations.Current is { state: InviteState.Pending } record && record.figureId == fixture.figure.id;
            if (booked) result.Check(true, "booking exists");
            else
            {
                InviteBlock block = Invitations.CannotInvite(fixture.figure, null, out string reason);
                result.Check(false, $"booking exists for {fixture.town.Settlement.Label} to {fixture.child.Map.Parent.Label} (booking={block}, reason={reason})");
            }
            return booked;
        }

        private static void InviteDeparture(InviteCaseResult result, InviteFixture f)
        {
            int booked = Invitations.StatInvited, dispatched = Invitations.StatDispatched;
            if (!BookInvite(result, f)) return;
            Invitation record = Invitations.Current;
            result.Check(Invitations.StatInvited == booked + 1 && InviteMessageCount("LW_Invite_Sent", f) == 1,
                "booking sends one actual Sent message");
            int gap = f.comp.lastNeighbourVisitTick;
            f.comp.lastNeighbourVisitTick = f.Now;
            Neighbours.DailyCheck(f.comp);
            result.Check(f.comp.lastNeighbourVisitTick == f.Now && Invitations.Current?.state == InviteState.Pending, "ordinary gap blocks booking dispatch");
            f.comp.lastNeighbourVisitTick = gap;
            int sent = Neighbours.StatSent;
            DriveNeighbourRoll(f, f.town, winning: false, force: false);
            result.Check(Invitations.Current == record && record.state == InviteState.Pending && Neighbours.StatSent == sent,
                "a losing ordinary roll cannot depart or bind");
            DriveNeighbourRoll(f, f.town, winning: true, force: true);
            WorldParty forced = WorldParty.All.SingleOrDefault(p => !f.beforeParties.Contains(p) && p.kind == LWPartyDefOf.LW_Visitors);
            result.Check(forced != null && Neighbours.StatSent == sent + 1 && Invitations.Current == record && record.state == InviteState.Pending,
                "a forced ordinary visit can travel without binding the booking");
            forced?.Disband();
            CompSettlementLife other = f.comp.activeSettlements.FirstOrDefault(t => t != f.town && t.Active && t.Settlement.Tile.Layer == f.map.Tile.Layer
                && CanSupplyVisits(t.Settlement.Faction, f.map) && Neighbours.Eligible(t, f.map)
                && Find.WorldReachability.CanReach(t.Settlement.Tile, f.map.Tile)) ?? f.AddTown(f.Faction, result);
            if (other != null)
            {
                DriveNeighbourRoll(f, other, winning: true, force: false);
                WorldParty otherParty = WorldParty.All.SingleOrDefault(p => !f.beforeParties.Contains(p) && p.kind == LWPartyDefOf.LW_Visitors);
                result.Check(otherParty?.originId == other.Settlement.ID && Invitations.Current == record && record.state == InviteState.Pending,
                    "a real different-town visitor goes out from its own source and leaves the booking pending");
                otherParty?.Disband();
            }
            // A map at the ordinary limit refuses no invited visit, at the first look nor at the last check of the launch.
            int cap = LivingWorldMod.Settings.maxParties;
            LivingWorldMod.Settings.maxParties = Math.Max(1, WorldParty.All.Count);
            try { InviteDepartureAttempt(result, f, dispatched); }
            finally { LivingWorldMod.Settings.maxParties = cap; }
            result.Check(InviteMessageCount("LW_Invite_Coming", f) == 1, "committed ordinary slot publishes one actual Coming message");
        }

        private static void InviteSecondHome(InviteCaseResult result, InviteFixture f)
        {
            if (!WithSecondHome(f, result, moveChild: true) || !BookInvite(result, f)) return;
            int dispatched = Invitations.StatDispatched;
            IncidentDef[] traffic = { IncidentDefOf.TraderCaravanArrival, IncidentDefOf.VisitorGroup };
            foreach (Map map in new[] { f.map, f.secondHome })
                foreach (IncidentDef def in traffic)
                    map.StoryState.lastFireTicks.Remove(def);
            result.Check(Invitations.TryGetSlot(f.town, f.map, f.Now, out Invitation eligible, out Map target)
                && eligible == Invitations.Current && target == f.secondHome, "clear two-home slot is a positive control for spacing");
            foreach (Map map in new[] { f.map, f.secondHome })
            {
                foreach (IncidentDef def in traffic)
                {
                    var history = map.StoryState.lastFireTicks;
                    bool had = history.TryGetValue(def, out int previous);
                    history[def] = f.Now;
                    try
                    {
                        result.Check(!Invitations.TryGetSlot(f.town, f.map, f.Now, out _, out _), $"recent {def.defName} on map {map.Parent.ID} blocks the slot");
                    }
                    finally
                    {
                        if (had) history[def] = previous;
                        else history.Remove(def);
                    }
                }
            }
            InviteCacheControls(result, f);
            InviteEachFinalCondition(result, f);
            InviteOrdinaryHomeWorkerVeto(result, f);
            InviteDepartureAttempt(result, f, dispatched);
            Invitation record = Invitations.Current;
            result.Check(record?.mapParentId == f.secondParent.ID && Invitations.LiveParty(record.partyId)?.deferredParms?.target == f.secondHome,
                "ordinary selected visit routes only to the exact second home");
        }

        private static void CheckArrival(InviteCaseResult result, InviteFixture f, bool condition, string assertion)
        {
            if (condition)
            {
                result.Check(true, assertion);
                return;
            }
            var reason = Enum.GetValues<InviteFailure>().Where(value => value != InviteFailure.None)
                .Select(value => "LW_Invite_Fail_" + value)
                .Concat(new[] { "LW_Invite_End_Unavailable", "LW_Invite_End_TownLost", "LW_Invite_End_DidNotCome" })
                .FirstOrDefault(key => InviteMessageCount(key, f) > 0);
            result.Check(false, $"{assertion} (outcome={reason ?? "no named failure"}, parent spawned={f.parent.Spawned}, parent in world={Find.WorldPawns.Contains(f.parent)})");
        }

        private static void InviteCacheControls(InviteCaseResult result, InviteFixture f)
        {
            IncidentDef def = IncidentDefOf.VisitorGroup;
            IncidentWorker worker = def.Worker;
            var tick = InviteFireTick;
            var cached = InviteFireResult;
            object oldTick = tick.GetValue(worker), oldResult = cached.GetValue(worker);
            int oldGap = f.comp.lastNeighbourVisitTick;
            f.comp.lastNeighbourVisitTick = f.Now - Neighbours.MinGapTicks;
            var condition = new GameCondition { def = new GameConditionDef { preventNeutralVisitors = true } };
            f.map.GameConditionManager.ActiveConditions.Add(condition);
            try
            {
                using var probe = new InviteFaultProbe { map = f.map, faction = f.Faction };
                probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker), nameof(IncidentWorker.CanFireNow)),
                    nameof(InviteObserveFire), prefix: true);
                probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_NeutralGroup), "CanFireNowSub"),
                    nameof(InviteObserveFireSub));
                foreach (Map first in new[] { f.map, f.secondHome })
                {
                    Map second = first == f.map ? f.secondHome : f.map;
                    tick.SetValue(worker, f.Now);
                    cached.SetValue(worker, first == f.map);
                    probe.map = first;
                    probe.parms = new IncidentParms { target = first, faction = f.Faction, points = 160 };
                    var disjoint = new IncidentParms { target = second, faction = f.Faction, points = 160 };
                    int prefixHits = 0, subHits = 0;
                    bool? prefixResult = null, subResult = null, outerResult = null;
                    probe.fireChecking = current =>
                    {
                        prefixHits++;
                        prefixResult = current.CanFireNow(disjoint);
                    };
                    probe.fireSub = (current, value) =>
                    {
                        subHits++;
                        outerResult = value;
                        subResult = current.CanFireNow(disjoint);
                    };
                    InviteLaunch request = Bridge.NewInviteLaunch(Invitations.Current, def, worker, probe.parms, f.town, f.map,
                        first, f.comp.lastNeighbourVisitTick, null);
                    result.Check(Bridge.ExecuteInvitation(request, null) == InviteSend.Declined && prefixHits == 1 && subHits == 1
                        && prefixResult == (second == f.secondHome) && subResult == prefixResult && outerResult == (first == f.secondHome)
                        && Equals(tick.GetValue(worker), f.Now) && Equals(cached.GetValue(worker), first == f.map),
                        $"map {first.Parent.ID} gets its own real result before and after the native tick write and leaves the stale cache intact");
                }
            }
            finally
            {
                f.map.GameConditionManager.ActiveConditions.Remove(condition);
                tick.SetValue(worker, oldTick);
                cached.SetValue(worker, oldResult);
                f.comp.lastNeighbourVisitTick = oldGap;
            }
        }

        private static void InviteEachFinalCondition(InviteCaseResult result, InviteFixture f)
        {
            var def = IncidentDefOf.VisitorGroup;
            var worker = def.Worker;
            var tickField = InviteFireTick;
            var resultField = InviteFireResult;
            object oldTick = tickField.GetValue(worker), oldResult = resultField.GetValue(worker);
            int gap = f.comp.lastNeighbourVisitTick;
            var fireStates = new[] { f.map, f.secondHome }.Select(m =>
                (m, new Dictionary<IncidentDef, int>(m.StoryState.lastFireTicks))).ToArray();
            try
            {
                f.comp.lastNeighbourVisitTick = f.Now - Neighbours.MinGapTicks;
                foreach (var (m, _) in fireStates)
                {
                    m.StoryState.lastFireTicks.Remove(def);
                    m.StoryState.lastFireTicks.Remove(IncidentDefOf.TraderCaravanArrival);
                }
                foreach (bool neutral in new[] { false, true })
                {
                    var definition = new GameConditionDef { preventIncidents = !neutral, preventNeutralVisitors = neutral };
                    var condition = new GameCondition { def = definition };
                    List<GameCondition> active = f.secondHome.GameConditionManager.ActiveConditions;
                    tickField.SetValue(worker, f.Now);
                    resultField.SetValue(worker, false);
                    var parms = new IncidentParms { target = f.secondHome, faction = f.Faction, points = 160 };
                    int stages = 0;
                    using var probe = new InviteFaultProbe { map = f.secondHome, faction = f.Faction, parms = parms };
                    probe.stageAdded = _ =>
                    {
                        stages++;
                        active.Add(condition);
                    };
                    probe.Patch(AccessTools.DeclaredMethod(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add)), nameof(InviteObserveStageAdd));
                    InviteLaunch request = Bridge.NewInviteLaunch(Invitations.Current, def, worker, parms, f.town, f.map,
                        f.secondHome, f.comp.lastNeighbourVisitTick, null);
                    try
                    {
                        result.Check(Bridge.ExecuteInvitation(request, _ => { }) == InviteSend.Declined && stages == 1,
                            $"post-fire {(neutral ? "neutral-visitor" : "incident")} condition vetoes completed stage");
                        result.Check(Equals(tickField.GetValue(worker), f.Now) && Equals(resultField.GetValue(worker), false),
                            "same-tick declined launch preserves native cache pair");
                    }
                    finally { active.Remove(condition); }
                }
            }
            finally
            {
                f.comp.lastNeighbourVisitTick = gap;
                tickField.SetValue(worker, oldTick);
                resultField.SetValue(worker, oldResult);
                foreach (var (m, previous) in fireStates)
                {
                    m.StoryState.lastFireTicks.Clear();
                    foreach (var entry in previous) m.StoryState.lastFireTicks.Add(entry.Key, entry.Value);
                }
            }
        }

        private static void InviteOrdinaryHomeWorkerVeto(InviteCaseResult result, InviteFixture f)
        {
            Faction blocker = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(faction => faction != f.Faction
                && !faction.IsPlayer && !faction.Hidden && !faction.defeated && !faction.HostileTo(Faction.OfPlayer));
            if (blocker == null) { result.Missing("non-player faction able to block ordinary visitors"); return; }
            FactionRelation relation = blocker.RelationWith(f.Faction);
            FactionRelationKind oldRelation = relation.kind;
            int oldGap = f.comp.lastNeighbourVisitTick;
            int oldDispatch = Invitations.StatDispatched;
            var def = IncidentDefOf.VisitorGroup;
            var worker = (IncidentWorker_PawnsArrive)def.Worker;
            var parms = new IncidentParms { target = f.secondHome, faction = f.Faction, points = 160, spawnCenter = f.secondHome.Center };
            var ordinaryParms = new IncidentParms { target = f.map, faction = f.Faction };
            Pawn visitor = TestPeople.New(blocker.RandomPawnKind(), blocker);
            Lord lord = null;
            WorldParty stage = null;
            bool ordinaryVeto = false;
            try
            {
                f.comp.lastNeighbourVisitTick = f.Now - Neighbours.MinGapTicks;
                result.Check(worker.FactionCanBeGroupSource(f.Faction, ordinaryParms), "ordinary home has no initial worker veto");
                using var probe = new InviteFaultProbe { parms = parms, faction = f.Faction };
                probe.stageAdded = party =>
                {
                    stage = party;
                    relation.kind = FactionRelationKind.Hostile;
                    GenSpawn.Spawn(visitor, f.map.Center, f.map);
                    lord = LordMaker.MakeNewLord(blocker, new LordJob_VisitColony(blocker, f.map.Center), f.map, new[] { visitor });
                    ordinaryVeto = !worker.FactionCanBeGroupSource(f.Faction, ordinaryParms) && worker.FactionCanBeGroupSource(f.Faction, parms);
                };
                probe.Patch(AccessTools.DeclaredMethod(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add)), nameof(InviteObserveStageAdd));
                InviteLaunch request = Bridge.NewInviteLaunch(Invitations.Current, def, worker, parms, f.town, f.map, f.secondHome,
                    f.comp.lastNeighbourVisitTick, null);
                result.Check(Bridge.ExecuteInvitation(request, null) == InviteSend.Declined && ordinaryVeto && stage != null
                    && !WorldParty.All.Contains(stage) && !Find.WorldObjects.Contains(stage) && parms.spawnCenter == f.secondHome.Center
                    && Invitations.Current?.state == InviteState.Pending && Invitations.StatDispatched == oldDispatch,
                    "real post-Add hostile lord blocks only the ordinary home and the staged invitation rolls back");
            }
            finally
            {
                relation.kind = oldRelation;
                if (lord != null) f.map.lordManager.RemoveLord(lord);
                f.comp.lastNeighbourVisitTick = oldGap;
            }
        }

        private static void DriveNeighbourRoll(InviteFixture fixture, CompSettlementLife town, bool winning, bool force, bool allowTrader = false)
        {
            CompSettlementLife[] active = fixture.comp.activeSettlements.ToArray();
            KeyValuePair<IncidentDef, int>[] fireTicks = fixture.map.StoryState.lastFireTicks.ToArray();
            Faction faction = town.Settlement.Faction;
            var traders = faction.def.caravanTraderKinds;
            float fame = town.fame;
            try
            {
                PrepareInviteDeparture(fixture);
                fixture.ClearFireCaches();
                fixture.comp.activeSettlements.Clear();
                fixture.comp.activeSettlements.Add(town);
                if (!allowTrader) faction.def.caravanTraderKinds = null;
                town.fame = 20f;
                for (int seed = 0; seed < 4096; ++seed)
                {
                    Rand.Seed = seed;
                    float roll = Rand.Value;
                    if (winning ? roll >= 0.005f : roll < 0.99f) continue;
                    if (allowTrader && Enumerable.Range(0, 6).Any(_ => Rand.Value >= 0.6f)) continue;
                    Rand.Seed = seed;
                    break;
                }
                Neighbours.DailyCheck(fixture.comp, force);
            }
            finally
            {
                faction.def.caravanTraderKinds = traders;
                town.fame = fame;
                fixture.comp.activeSettlements.Clear();
                fixture.comp.activeSettlements.AddRange(active);
                fixture.map.StoryState.lastFireTicks.Clear();
                foreach (var entry in fireTicks) fixture.map.StoryState.lastFireTicks.Add(entry.Key, entry.Value);
            }
        }

        private static void InviteTraderSlot(InviteCaseResult result, InviteFixture f, bool fails)
        {
            if (!Neighbours.CanSendTraders(f.Faction, f.map)) { result.Missing("booked town permitted to send traders"); return; }
            Invitation record = f.Seed();
            int came = Invitations.StatDispatched, workerCalls = 0;
            using var probe = new InviteFaultProbe { map = f.map, faction = f.Faction };
            probe.traderExecuting = () => { workerCalls++; return !fails; };
            probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute)),
                nameof(InviteControlTrader), prefix: true);
            DriveNeighbourRoll(f, f.town, winning: true, force: false, allowTrader: true);
            WorldParty trader = WorldParty.All.SingleOrDefault(p => !f.beforeParties.Contains(p) && p.kind == LWPartyDefOf.LW_Merchants);
            result.Check(workerCalls == 1 && Invitations.Current == record && f.comp.lastNeighbourVisitTick == f.Now,
                "actual selected trader branch spends exactly one ordinary attempt stamp");
            if (fails)
                result.Check(trader == null && record.state == InviteState.Dispatched && Invitations.StatDispatched == came + 1
                    && Invitations.LiveParty(record.partyId)?.originId == f.town.Settlement.ID && InviteMessageCount("LW_Invite_Coming", f) == 1,
                    "failed selected trader falls through to the real selected-town visitor slot and its one acknowledgement");
            else
                result.Check(trader?.originId == f.town.Settlement.ID && record.state == InviteState.Pending && Invitations.StatDispatched == came,
                    "successful selected trader travels while the booking stays pending");
        }

        /// <summary>
        /// The Reeve silences the daily check, so its visitor slots take the booking (Reeve.SendInvited). Here one that was made under the run's storyteller, saved and read back
        /// before the switch: a traders' slot and another storyteller's slot leave it alone, the first visitor slot sends it out, and no slot sends it twice.
        /// </summary>
        private static void InviteReeveSlot(InviteCaseResult result, InviteFixture f)
        {
            StorytellerDef before = Find.Storyteller.def, reeve = Reeve.Def;
            if (reeve == null) { result.Missing("def " + Reeve.DefName); return; }
            FiringIncident Slot(IncidentDef def) => ReeveSlot(def, f.map);
            if (!BookInvite(result, f)) return;
            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lw-invite-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                Scribe.saver.InitSaving(file, "Block");
                try { Scribe_Deep.Look(ref f.comp.invitation, "invite"); }
                finally { Scribe.saver.FinalizeSaving(); }
                Scribe.loader.InitLoading(file);
                try { Scribe_Deep.Look(ref f.comp.invitation, "invite"); }
                finally { Scribe.loader.FinalizeLoading(); }
                Invitations.Normalize(f.comp);
                Invitations.ReconcileLoaded(Current.Game);
                Invitation record = Invitations.Current;
                result.Check(record is { state: InviteState.Pending }, "the booking comes back from a save");
                PrepareInviteDeparture(f);
                f.ClearFireCaches();
                ReeveChecks.Choose(reeve);
                result.Check(Reeve.OwnsCommerce(f.comp), "The Reeve owns the commerce after the switch");
                int dispatched = Invitations.StatDispatched, visitors = Bridge.StatVisitors;
                Neighbours.DailyCheck(f.comp);
                FiringIncident slot = Slot(IncidentDefOf.VisitorGroup);
                result.Check(Reeve.SendInvited(Slot(IncidentDefOf.TraderCaravanArrival)) == InviteSend.Declined
                    && Reeve.SendInvited(new FiringIncident(slot.def, null, slot.parms)) == InviteSend.Declined
                    && Invitations.StatDispatched == dispatched && record?.state == InviteState.Pending, "only a visitor slot of The Reeve takes the booking");
                int incident = Find.Storyteller.LastIncidentTick;
                bool fired = Find.Storyteller.TryFire(slot);
                result.Check(incident != f.Now && Find.Storyteller.LastIncidentTick == f.Now, $"the storyteller notes the time of the visit (before {incident}, after {Find.Storyteller.LastIncidentTick})");
                result.Check(fired && Invitations.Current == record && record?.state == InviteState.Dispatched && Invitations.StatDispatched == dispatched + 1
                    && Bridge.StatVisitors == visitors + 1 && f.map.StoryState.lastFireTicks.GetValueOrDefault(IncidentDefOf.VisitorGroup, -1) == f.Now,
                    "the first visitor slot sends the invited relative and nobody else");
                result.Check(Reeve.SendInvited(Slot(IncidentDefOf.VisitorGroup)) == InviteSend.Declined && Invitations.StatDispatched == dispatched + 1,
                    "the next slot does not send the booking again");
            }
            finally
            {
                ReeveChecks.Choose(before);
                if (System.IO.File.Exists(file)) System.IO.File.Delete(file);
            }
        }

        /// <summary>A slot of The Reeve in the running game, as its comp for this incident gives it for a home.</summary>
        private static FiringIncident ReeveSlot(IncidentDef def, Map home) => new FiringIncident(def,
            Find.Storyteller.storytellerComps.First(c => (c.props as StorytellerCompProperties_LW_Commerce)?.incident == def), StorytellerUtility.DefaultParmsNow(def.category, home));

        /// <summary>The child lives at the second home: a visitor slot of the first, where they are not awaited, leaves the booking alone; one of the second sends it there.</summary>
        private static void InviteReeveTwoHomes(InviteCaseResult result, InviteFixture f)
        {
            StorytellerDef before = Find.Storyteller.def;
            if (Reeve.Def == null) { result.Missing("def " + Reeve.DefName); return; }
            if (!WithSecondHome(f, result, moveChild: true) || !BookInvite(result, f)) return;
            foreach (Map map in new[] { f.map, f.secondHome })
                foreach (IncidentDef def in new[] { IncidentDefOf.TraderCaravanArrival, IncidentDefOf.VisitorGroup })
                    map.StoryState.lastFireTicks.Remove(def);
            f.comp.lastNeighbourVisitTick = f.Now - Neighbours.MinGapTicks;
            f.ClearFireCaches();
            try
            {
                ReeveChecks.Choose(Reeve.Def);
                Invitation record = Invitations.Current;
                int dispatched = Invitations.StatDispatched;
                result.Check(Invitations.TryGetSlot(f.town, f.map, f.Now, out _, out Map target) && target == f.secondHome, "both homes are free for the booking");
                result.Check(Reeve.SendInvited(ReeveSlot(IncidentDefOf.VisitorGroup, f.map)) == InviteSend.Declined && Invitations.StatDispatched == dispatched
                    && record?.state == InviteState.Pending, "a slot of the other home does not take the booking");
                result.Check(Reeve.SendInvited(ReeveSlot(IncidentDefOf.VisitorGroup, f.secondHome)) == InviteSend.Committed && Invitations.StatDispatched == dispatched + 1
                    && Invitations.LiveParty(record.partyId)?.deferredParms?.target == f.secondHome, "a slot of the home they visit sends them there");
            }
            finally
            {
                ReeveChecks.Choose(before);
            }
        }

        private static void InviteThrowingAcknowledgement(InviteCaseResult result, InviteFixture f)
        {
            Invitation record = f.Seed();
            int storyteller = 0;
            using var probe = new InviteFaultProbe { map = f.map, faction = f.Faction };
            probe.acknowledged = (_, _) =>
            {
                storyteller++;
                WorldParty p = Invitations.LiveParty(record.partyId);
                if (p != null) ArrArriveMethod.Invoke(p, null);
                throw new InvalidOperationException("LW invite test native storyteller acknowledgement fault");
            };
            probe.Patch(AccessTools.DeclaredMethod(typeof(StoryState), nameof(StoryState.Notify_IncidentFired)), nameof(InviteObserveAck));
            ObserveCoreHooks(probe, errors: true);
            DriveNeighbourRoll(f, f.town, winning: true, force: false);
            WorldParty committed = Invitations.LiveParty(record.partyId);
            result.Check(storyteller == 1 && probe.mutedFaults == 1 && InviteMessageCount("LW_Invite_Coming", f) == 1
                && committed is { Spawned: true, phase: PartyPhase.Outbound, deferredParms: not null } && Invitations.Current == record
                && f.comp.inviteCooldowns.ContainsKey(f.parent.thingIDNumber), "throwing actual StoryState callback neither refunds nor suppresses Coming");
        }

        private static void InviteDepartureAttempt(InviteCaseResult result, InviteFixture f, int dispatched)
        {
            var active = f.comp.activeSettlements.ToArray();
            var fireTicks = f.map.StoryState.lastFireTicks;
            var before = fireTicks.ToArray();
            var childTicks = f.child.Map.StoryState.lastFireTicks;
            var beforeChild = childTicks.ToArray();
            var traderKinds = f.Faction.def.caravanTraderKinds;
            float fame = f.town.fame;
            try
            {
                f.ClearFireCaches();
                f.comp.activeSettlements.Clear();
                f.comp.activeSettlements.Add(f.town);
                fireTicks.Remove(IncidentDefOf.VisitorGroup);
                fireTicks.Remove(IncidentDefOf.TraderCaravanArrival);
                childTicks.Remove(IncidentDefOf.VisitorGroup);
                childTicks.Remove(IncidentDefOf.TraderCaravanArrival);
                f.Faction.def.caravanTraderKinds = null;
                f.town.fame = 20f;
                f.comp.lastNeighbourVisitTick = f.Now - 6 * GenDate.TicksPerDay;
                for (int seed = 0; seed < 4096; seed++)
                {
                    Rand.Seed = seed;
                    if (Rand.Value >= 0.005f) continue;
                    Rand.Seed = seed;
                    break;
                }
                int sent = Neighbours.StatSent, visitors = Bridge.StatVisitors, acknowledgements = 0;
                using (var observe = new InviteFaultProbe
                {
                    map = f.child.Map, faction = f.Faction, acknowledged = (_, _) => acknowledgements++,
                })
                {
                    observe.Patch(AccessTools.DeclaredMethod(typeof(StoryState), nameof(StoryState.Notify_IncidentFired)), nameof(InviteObserveAck));
                    Neighbours.DailyCheck(f.comp);
                }
                Invitation record = Invitations.Current;
                result.Check(record?.state == InviteState.Dispatched && Invitations.StatDispatched == dispatched + 1, "selected departure binds the exact booking");
                result.Check(record?.dispatchedTick == f.Now && f.comp.lastNeighbourVisitTick == f.Now
                    && f.comp.inviteCooldowns.GetValueOrDefault(f.parent.thingIDNumber) == f.Now + Invitations.CooldownDays * GenDate.TicksPerDay,
                    "departure spends gap and absolute cooldown together");
                result.Check(Neighbours.StatSent == sent + 1 && Bridge.StatVisitors == visitors + 1
                    && childTicks.GetValueOrDefault(IncidentDefOf.VisitorGroup, -1) == f.Now && acknowledgements == 1,
                    "single normal send, visitor and actual target storyteller acknowledgement");
                if (record?.state == InviteState.Dispatched)
                {
                    WorldParty party = Invitations.LiveParty(record.partyId);
                    result.Check(party != null && party.kind == LWPartyDefOf.LW_Visitors && party.Faction == f.Faction
                        && party.originId == f.town.Settlement.ID && party.deferredParms?.target == f.child.Map
                        && party.deferredDef == IncidentDefOf.VisitorGroup && party.phase == PartyPhase.Outbound,
                        "committed party owns exact selected source, faction, target and deferred visitor incident");
                }
            }
            finally
            {
                f.comp.activeSettlements.Clear();
                f.comp.activeSettlements.AddRange(active);
                fireTicks.Clear();
                foreach (var entry in before) fireTicks.Add(entry.Key, entry.Value);
                childTicks.Clear();
                foreach (var entry in beforeChild) childTicks.Add(entry.Key, entry.Value);
                f.Faction.def.caravanTraderKinds = traderKinds;
                f.town.fame = fame;
            }
        }

        private sealed class InviteFaultProbe : IDisposable
        {
            private readonly Harmony harmony = new Harmony("urekd.livingworld.test.invitation-probe");
            private readonly InviteFaultProbe previous;
            internal Pawn parent;
            internal IncidentParms parms;
            internal Map map;
            internal Faction faction;
            internal Action<Lord> parentAdded;
            internal Action<List<Pawn>> rosterCreated;
            internal Action<WorldParty> stageAdded;
            internal Action<WorldParty> stageRemoved;
            internal Action<IncidentWorker> fireChecking;
            internal Action<IncidentWorker, bool> fireSub;
            internal Func<bool> traderExecuting;
            internal Action<StoryState, FiringIncident> acknowledged;
            internal Action<Pawn, Lord> guestInitialized;
            internal Action<Letter> letterReceived;
            internal Action<object> refreshFinished;
            internal Action<Lord, Pawn> pawnAdded, pawnRemoved;
            internal Action<Need> needChanging;
            internal Action<Lord, IEnumerable<Pawn>> makerReturned;
            internal Action<IncidentParms, List<Pawn>> coreLetter, coreSpawned;
            internal readonly List<(int slot, Pawn pawn, string exclusion)> replacementChecks = new List<(int, Pawn, string)>();
            internal bool observeCoreReplacement;
            internal VisitExecution observedVisit;
            internal Action<IncidentWorker, IncidentParms, List<Pawn>> convertTrader;
            internal Action<Pawn> lordRead;
            internal Action<Faction> groupSource;
            internal Settlement alternateSource;
            internal int normalSourceCalls;
            internal Action<IncidentWorker, IncidentParms> workerEntering;
            internal Action<IIncidentTarget, Faction> guestPlan;
            internal Action<IncidentParms, Map> guestRevisit;
            internal Action<List<Pawn>> guestCreated;
            internal bool loseGuestMaker;
            internal int unprovenGuestMakes;
            internal int mutedFaults;
            internal Func<bool, bool> workerReturned;

            internal InviteFaultProbe()
            {
                previous = inviteProbe;
                inviteProbe = this;
            }

            internal void Patch(MethodBase original, string callback, bool prefix = false, int priority = Priority.Normal)
            {
                var method = new HarmonyMethod(AccessTools.DeclaredMethod(typeof(BridgeChecks), callback)) { priority = priority };
                harmony.Patch(original, prefix: prefix ? method : null, postfix: prefix ? null : method);
            }

            public void Dispose()
            {
                try { harmony.UnpatchAll(harmony.Id); }
                finally { inviteProbe = previous; }
            }
        }

        private static InviteFaultProbe inviteProbe;

        private static void InviteObserveCoreRoster(IncidentParms parms, List<Pawn> pawns)
        {
            if (pawns != null && parms != null && inviteProbe?.parms == parms)
                inviteProbe.rosterCreated?.Invoke(pawns);
        }

        private static void InviteObserveParentAdd(Lord __instance, Pawn p)
        {
            if (p == null || inviteProbe == null) return;
            if (inviteProbe.parent == p) inviteProbe.parentAdded?.Invoke(__instance);
            inviteProbe.pawnAdded?.Invoke(__instance, p);
        }

        private static void InviteObserveMaker(Lord __result, IEnumerable<Pawn> startingPawns) => inviteProbe?.makerReturned?.Invoke(__result, startingPawns);
        private static void InviteObservePawnRemove(Lord __instance, Pawn p) => inviteProbe?.pawnRemoved?.Invoke(__instance, p);
        private static void InviteObserveNeedChange(Need __instance) => inviteProbe?.needChanging?.Invoke(__instance);
        private static void InviteObserveLordRead(Pawn p) => inviteProbe?.lordRead?.Invoke(p);
        private static void InviteObserveCoreLetter(IncidentWorker __instance, IncidentParms parms, List<Pawn> pawns, ref bool traderExists)
        {
            if (inviteProbe?.parms != parms) return;
            if (inviteProbe.observeCoreReplacement && Bridge.ExactVisit(__instance, parms) is VisitExecution visit)
            {
                InviteFaultProbe probe = inviteProbe;
                probe.observedVisit = visit;
                visit.observeReplacement = (slot, pawn, exclusion) => probe.replacementChecks.Add((slot, pawn, exclusion));
            }
            inviteProbe.coreLetter?.Invoke(parms, pawns);
            if (inviteProbe.convertTrader == null) return;
            inviteProbe.convertTrader(__instance, parms, pawns);
            traderExists = pawns.Any(p => p?.trader?.traderKind != null);
        }

        private static void InviteObserveCoreSpawn(IncidentParms parms, List<Pawn> __result)
        {
            if (inviteProbe?.parms == parms) inviteProbe?.coreSpawned?.Invoke(parms, __result);
        }
        private static void InviteObserveGroupSource(Faction f) => inviteProbe?.groupSource?.Invoke(f);
        private static bool InviteControlNormalSource(Faction faction, PlanetTile target, bool needStrength, ref Settlement __result)
        {
            InviteFaultProbe probe = inviteProbe;
            if (probe?.alternateSource == null || faction != probe.faction || target != probe.map.Tile || needStrength) return true;
            probe.normalSourceCalls++;
            __result = probe.alternateSource;
            return false;
        }

        private static void InviteObserveWorkerEntry(IncidentWorker __instance, IncidentParms parms) => inviteProbe?.workerEntering?.Invoke(__instance, parms);
        private static void InviteObserveGuestPlan(IIncidentTarget __0, Faction __2) => inviteProbe?.guestPlan?.Invoke(__0, __2);
        private static void InviteObserveGuestRevisit(IncidentParms __0, Map __1) => inviteProbe?.guestRevisit?.Invoke(__0, __1);
        private static bool InviteUnprovenGuestMaker(Faction faction, LordJob job, Map map, IEnumerable<Pawn> pawns, ref Lord __result)
        {
            InviteFaultProbe probe = inviteProbe;
            if (probe?.loseGuestMaker != true || Bridge.CurrentVisit?.parms != probe.parms || map != probe.map || faction != probe.faction) return true;
            probe.unprovenGuestMakes++;
            __result = LordMaker.MakeNewLord(faction, job, map, pawns);
            return false;
        }

        private static void InviteObserveGuestCreate(List<Pawn> pawns) => inviteProbe?.guestCreated?.Invoke(pawns);

        private static void InviteObserveStageAdd(WorldObject o)
        {
            if (o is WorldParty party && inviteProbe != null && Bridge.IsStagedInvitation(party)
                && party.Faction == inviteProbe.faction && (inviteProbe.parms == null || party.deferredParms == inviteProbe.parms))
                inviteProbe.stageAdded?.Invoke(party);
        }

        private static void InviteObserveStageRemove(WorldObject __instance)
        {
            if (inviteProbe != null && __instance is WorldParty party && party.deferredParms == inviteProbe.parms
                && Bridge.IsStagedInvitation(party)) inviteProbe.stageRemoved?.Invoke(party);
        }

        private static void InviteObserveFire(IncidentWorker __instance, IncidentParms parms)
        {
            if (inviteProbe?.parms == parms && parms != null && parms.target == inviteProbe.map)
                inviteProbe.fireChecking?.Invoke(__instance);
        }

        private static void InviteObserveFireSub(IncidentWorker __instance, IncidentParms parms, bool __result)
        {
            if (inviteProbe?.parms == parms) inviteProbe?.fireSub?.Invoke(__instance, __result);
        }

        private static bool InviteControlTrader(IncidentWorker __instance, IncidentParms parms, ref bool __result)
        {
            InviteFaultProbe probe = inviteProbe;
            if (probe?.traderExecuting == null || __instance.def != IncidentDefOf.TraderCaravanArrival
                || parms?.target != probe.map || parms.faction != probe.faction) return true;
            if (probe.traderExecuting()) return true;
            __result = false;
            return false;
        }

        private static void InviteObserveAck(StoryState __instance, FiringIncident fi)
        {
            if (inviteProbe == null || fi?.parms == null || fi.def != IncidentDefOf.VisitorGroup) return;
            if (inviteProbe.parms == fi.parms || (inviteProbe.parms == null && fi.parms.target == inviteProbe.map && fi.parms.faction == inviteProbe.faction))
                inviteProbe.acknowledged?.Invoke(__instance, fi);
        }

        private static void InviteObserveExecute(IncidentParms parms, ref bool __result)
        {
            if (inviteProbe?.parms == parms && parms != null && inviteProbe.workerReturned != null)
                __result = inviteProbe.workerReturned(__result);
        }

        private static bool InviteSilenceFault(ref string text)
        {
            if (inviteProbe == null || text == null || !text.Contains("LW invite test native ", StringComparison.Ordinal)) return true;
            inviteProbe.mutedFaults++;
            Log.Message(InviteTag + "observed injected native fault at logged boundary");
            text = null;
            return false;
        }

        private static void InviteObserveGuestInit(Pawn pawn, Lord lord)
        {
            if (inviteProbe != null && lord != null && inviteProbe.map == lord.Map && pawn != null && pawn.Faction == inviteProbe.faction)
                inviteProbe.guestInitialized?.Invoke(pawn, lord);
        }

        private static void InviteObserveLetter(Letter let)
        {
            if (let != null) inviteProbe?.letterReceived?.Invoke(let);
        }

        private static void InviteObserveGuestRefresh(object __instance)
        {
            if (inviteProbe != null && __instance is MapComponent component && inviteProbe.map.components.Contains(component))
                inviteProbe.refreshFinished?.Invoke(__instance);
        }

        private static void InviteArrivalVeto(InviteCaseResult result, InviteFixture f)
        {
            if (!WithSecondHome(f, result, moveChild: false)) return;
            WorldParty party = f.DispatchFixture();
            int ended = Invitations.StatEnded, came = Invitations.StatCame;
            int deadline = f.comp.inviteCooldowns[f.parent.thingIDNumber];
            int hit = 0;
            f.childCell = f.child.Position;
            using var probe = new InviteFaultProbe { parent = f.parent, parms = party.deferredParms };
            List<Pawn> native = null;
            var neutral = new List<Pawn> { f.child };
            int rollbackFault = 0, nativeLetters = 0;
            probe.rosterCreated = roster => native = roster;
            probe.pawnAdded = (lord, pawn) =>
            {
                if (hit != 1 || pawn == f.parent || lord != Bridge.CurrentVisit?.lord || rollbackFault != 0) return;
                rollbackFault++;
                native.Insert(0, null);
                neutral.Insert(1, null);
                throw new InvalidOperationException("LW invite test native stand-in restoration fault");
            };
            probe.letterReceived = letter =>
            {
                if (CoreVisitLetter(letter) && native?.FirstOrDefault(p => p != null) is Pawn target
                    && TargetsPawn(letter, target) && !TargetsPawn(letter, f.parent)) nativeLetters++;
            };
            ObserveCoreHooks(probe, roster: true, letter: true, errors: true);
            probe.parentAdded = _ =>
            {
                hit++;
                if (hit != 1) return;
                f.child.DeSpawn();
                GenSpawn.Spawn(f.child, CellFinder.RandomClosewalkCellNear(f.secondHome.Center, f.secondHome, 8), f.secondHome);
            };
            probe.Patch(AccessTools.DeclaredMethod(typeof(Lord), nameof(Lord.AddPawn)), nameof(InviteObserveParentAdd));
            party.deferredParms.storeGeneratedNeutralPawns = neutral;
            RunVisit(party);
            string notHomeText = "LW_Invite_Fail_NotHome".Translate(f.child.LabelShort.Named("CHILD")).Resolve();
            result.Check(notHomeText.Contains("could not receive") && !notHomeText.Contains("was away from the colony"),
                $"the NotHome reason asserts a plain failure: {notHomeText}");
            result.Check(hit == 1 && rollbackFault == 1 && probe.mutedFaults == 1,
                "real AddPawn veto followed by a second one-shot fault during stand-in restoration");
            result.Check(Invitations.StatEnded == ended + 1 && Invitations.StatCame == came
                && Invitations.Current == null && InviteMessage("LW_Invite_Fail_NotHome", f.child), "prepared arrival veto gives NotHome once");
            result.Check(!f.parent.Spawned && Find.WorldPawns.Contains(f.parent) && f.parent.GetLord() == null
                && f.comp.inviteCooldowns[f.parent.thingIDNumber] == deadline, "parent rollback preserves departure cooldown and world owner");
            result.Check(nativeLetters == 1 && native?.Count > 1 && native[0] == null && neutral.Count == native.Count + 1 && neutral[0] == f.child
                && neutral.Skip(1).SequenceEqual(native) && native.Skip(1).All(p => p != null && p != f.parent && p.Spawned && p.Map == f.map
                    && p.lord?.ownedPawns.Contains(p) == true && !Find.WorldPawns.Contains(p)),
                "both shifted native lists retain their inserted entries and are settled before the actual Core letter");
        }

        private static void InviteSaveInTransfer(InviteCaseResult result, InviteFixture f)
        {
            WorldParty party = f.DispatchFixture();
            string name = "lw-invite-transfer-" + Guid.NewGuid().ToString("N");
            string file = GenFilePaths.FilePathForSavedGame(name);
            int hit = 0, came = Invitations.StatCame;
            using var probe = new InviteFaultProbe { parent = f.parent };
            probe.parentAdded = _ =>
            {
                hit++;
                result.Check(Bridge.CurrentVisit?.transfer?.parent == f.parent && !f.parent.IsWorldPawn(),
                    "actual AddPawn callback is inside the provisional pawn hand-off");
                GameDataSaveLoader.SaveGame(name);
                result.Check(!System.IO.File.Exists(file), "native save is postponed while provisional ownership is open");
            };
            probe.Patch(AccessTools.DeclaredMethod(typeof(Lord), nameof(Lord.AddPawn)), nameof(InviteObserveParentAdd));
            var lastSave = AccessTools.DeclaredField(typeof(GameDataSaveLoader), "lastSaveTick");
            object oldTick = lastSave.GetValue(null);
            try
            {
                RunVisit(party);
                CheckArrival(result, f, hit == 1 && party.Destroyed && Invitations.StatCame == came + 1 && System.IO.File.Exists(file),
                    $"the queued native save flushes once the exact party and hand-off have finished (AddPawn hits={hit})");
                if (!System.IO.File.Exists(file)) return;
                var saved = System.Xml.Linq.XDocument.Load(file);
                string pawnId = f.parent.GetUniqueLoadID();
                string thingId = f.parent.ThingID;
                int owners = saved.Descendants("id").Count(n => n.Value == thingId);
                result.Check(owners == 1 && saved.Descendants("ownedPawns").Any(n => n.Elements("li").Any(p => p.Value == pawnId))
                    && !saved.Descendants("lw_invitation").Any(n => n.Element("party")?.Value == party.ID.ToString()),
                    "written XML has one exact parent and settled lord custody without a provisional booking");
            }
            finally
            {
                lastSave.SetValue(null, oldTick);
                System.IO.File.Delete(file);
            }
        }

        private static bool CoreVisitLetter(Letter letter) => letter.def == LetterDefOf.NeutralEvent
            && (letter.Label.Resolve().StartsWith("LetterLabelGroupVisitorsArrive".Translate().Resolve(), StringComparison.Ordinal)
                || letter.Label.Resolve().StartsWith("LetterLabelSingleVisitorArrives".Translate().Resolve(), StringComparison.Ordinal));

        private static string CoreReplacementDetails(InviteFaultProbe probe)
        {
            VisitExecution visit = probe.observedVisit;
            if (visit == null) return "Core visit frame was not observed";
            string selection = probe.replacementChecks.Count == 0 ? "selection did not run" : string.Join(", ", probe.replacementChecks.Select(
                entry => entry.slot < 0 ? entry.exclusion : $"slot {entry.slot} {entry.pawn?.ThingID ?? "<null>"}={entry.exclusion ?? "eligible"}"));
            return $"Core roster [{selection}], transfer attempted={visit.transferTaken}, journal still present={visit.transfer != null}, "
                + $"transfer refusal={visit.transferRefusal ?? "none"}";
        }

        private static void ObserveCoreHooks(InviteFaultProbe probe, bool roster = false, bool letter = false, bool errors = false)
        {
            if (roster) probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_VisitorGroup_LW), "CreateLordJob"), nameof(InviteObserveCoreRoster));
            if (probe.observeCoreReplacement)
                probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_VisitorGroup_LW), "SendLetter"), nameof(InviteObserveCoreLetter), prefix: true);
            if (letter) probe.Patch(AccessTools.DeclaredMethod(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
                new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) }), nameof(InviteObserveLetter));
            if (errors) probe.Patch(AccessTools.DeclaredMethod(typeof(Log), nameof(Log.Error), new[] { typeof(string) }), nameof(InviteSilenceFault), prefix: true);
        }

        private sealed class InviteReservationProbe : QuestPart
        {
            internal Action<Pawn> query;
            public override bool QuestPartReserves(Pawn pawn) { query(pawn); return false; }
        }

        private static void CoreArrivalFault(InviteCaseResult result, InviteFixture f, string fault)
        {
            WorldParty party = f.DispatchFixture();
            int came = Invitations.StatCame, arrived = Bridge.StatVisitsArrived, ended = Invitations.StatEnded;
            int lords = Bridge.StatVisitLords;
            int hit = 0, letters = 0, kinLetters = 0;
            int kinVisits = Kin.StatVisits;
            Lord publishedLord = null;
            bool questFault = fault is "quest publication" or "quest home change" or "late parent reservation" or "foreign stand-in lord";
            Pawn displaced = null;
            Lord foreign = fault == "foreign stand-in lord"
                ? LordMaker.MakeNewLord(f.Faction, new LordJob_VisitColony(f.Faction, f.map.Center), f.map) : null;
            Pawn leader = f.Faction.leader;
            var neutral = new List<Pawn>();
            party.deferredParms.storeGeneratedNeutralPawns = neutral;
            using var probe = new InviteFaultProbe { parent = f.parent, parms = party.deferredParms };
            var quest = new Quest { id = Find.UniqueIDsManager.GetNextQuestID(), appearanceTick = f.Now };
            var reservation = new QuestPart_ReservePawns();
            quest.AddPart(reservation);
            var query = new InviteReservationProbe
            {
                query = pawn =>
                {
                    InviteTransfer handle = Bridge.CurrentVisit?.transfer;
                    if (!questFault || hit != 0 || handle == null) return;
                    if (fault == "foreign stand-in lord")
                    {
                        if (pawn != handle.displaced || !handle.detachStarted || !pawn.Spawned || pawn.lord != null) return;
                        hit++;
                        displaced = pawn;
                        foreign.AddPawn(pawn);
                        return;
                    }
                    if (handle.displaced.Spawned || handle.displaced.holdingOwner != handle.held
                        || pawn != (fault == "late parent reservation" ? handle.displaced : handle.parent)) return;
                    hit++;
                    if (fault == "quest publication")
                        Find.LetterStack.ReceiveLetter("Fixture published stand-in", "", LetterDefOf.NeutralEvent, handle.displaced);
                    else if (fault == "late parent reservation") reservation.pawns.Add(f.parent);
                    else f.figure.homeId = -1;
                },
            };
            quest.AddPart(query);
            int originalTown = f.figure.homeId;
            probe.lordRead = pawn =>
            {
                InviteTransfer handle = Bridge.CurrentVisit?.transfer;
                if (fault != "late lord read" || hit != 0 || handle == null || handle.displaced.Spawned || pawn != handle.visit.roster.Last()) return;
                hit++;
                f.child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, f.parent);
            };
            probe.parentAdded = _ =>
            {
                if (fault != "new leader") return;
                hit++;
                f.Faction.leader = f.parent;
            };
            probe.pawnRemoved = (lord, pawn) =>
            {
                InviteTransfer handle = Bridge.CurrentVisit?.transfer;
                if (fault != "captured stand-in" || hit != 0 || handle?.displaced != pawn || handle.lord != lord) return;
                hit++;
                displaced = pawn;
                pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                throw new InvalidOperationException("LW invite test native detach fault");
            };
            probe.makerReturned = (lord, startingPawns) =>
            {
                if (fault != "partial maker" || hit != 0 || lord == null || Bridge.CurrentVisit?.roster != startingPawns
                    || lord.ownedPawns.Count < 2) return;
                hit++;
                lord.RemovePawn(lord.ownedPawns[^1]);
            };
            probe.coreLetter = (_, pawns) =>
            {
                if (fault != "mixed roster" || pawns.Count < 2) return;
                hit++;
                pawns[^1] = null;
            };
            probe.letterReceived = letter =>
            {
                if (CoreVisitLetter(letter))
                {
                    letters++;
                    VisitExecution visit = Bridge.CurrentVisit;
                    if (fault != "post-letter exception" || visit is not { committed: true, payoffTaken: false } || visit.party != party
                        || visit.roster?.FirstOrDefault() is not Pawn target || !TargetsPawn(letter, target)
                        || !Find.LetterStack.LettersListForReading.Contains(letter) || hit++ != 0) return;
                    publishedLord = visit.lord;
                    throw new InvalidOperationException("LW invite test native post-letter fault");
                }
                else if (TargetsPawn(letter, f.parent) && TargetsPawn(letter, f.child)) kinLetters++;
            };
            ObserveCoreHooks(probe, letter: true, errors: true);
            if (fault == "late lord read")
                probe.Patch(AccessTools.DeclaredMethod(typeof(LordUtility), nameof(LordUtility.GetLord), new[] { typeof(Pawn) }), nameof(InviteObserveLordRead));
            if (fault == "new leader")
                probe.Patch(AccessTools.DeclaredMethod(typeof(Lord), nameof(Lord.AddPawn)), nameof(InviteObserveParentAdd));
            if (fault == "captured stand-in")
                probe.Patch(AccessTools.DeclaredMethod(typeof(Lord), nameof(Lord.RemovePawn)), nameof(InviteObservePawnRemove));
            if (fault == "partial maker")
                probe.Patch(AccessTools.DeclaredMethod(typeof(LordMaker), nameof(LordMaker.MakeNewLord)), nameof(InviteObserveMaker));
            if (fault == "mixed roster")
                probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_VisitorGroup_LW), "SendLetter"), nameof(InviteObserveCoreLetter), prefix: true);
            if (questFault) Find.QuestManager.Add(quest);
            try
            {
                RunVisit(party);
                CheckArrival(result, f, hit == 1 && letters == 1 && party.Destroyed && Bridge.StatVisitsArrived == arrived + 1
                    && Invitations.Current == null, $"{fault}: exact seam, native letter and one physical visit (hits={hit}, letters={letters})");
                if (fault == "partial maker")
                    result.Check(Bridge.StatVisitLords == lords + 1 && f.comp.contexts.Any(c => c.partyId == party.ID)
                        && InviteMessageCount("LW_Invite_Fail_Group", f) == 1, "partial Core maker keeps its physical lord/context and refuses transfer attribution");
                if (fault == "post-letter exception")
                {
                    result.Check(hit == 1 && probe.mutedFaults == 1,
                        $"post-letter exception was injected after native publication and handled (hits={hit}, handled={probe.mutedFaults})");
                    result.Check(publishedLord != null && f.map.lordManager.lords.Contains(publishedLord) && f.parent.lord == publishedLord
                        && publishedLord.ownedPawns.Count(p => p == f.parent) == 1 && Figures.HasSpawnedMapCustody(f.parent, f.map)
                        && !Figures.HasWorldCustody(f.parent) && Invitations.StatCame == came + 1 && Invitations.StatEnded == ended
                        && Kin.StatVisits == kinVisits + 1 && kinLetters == 1 && HasFamilyMemory(f.parent, f.child) && HasFamilyMemory(f.child, f.parent),
                        "post-letter fault preserves committed owner and one family payoff");
                    return;
                }
                result.Check(Invitations.StatCame == came && Invitations.StatEnded == ended + 1 && kinLetters == 0
                    && Find.WorldPawns.Contains(f.parent) && !f.parent.Spawned && !neutral.Contains(f.parent), $"{fault}: transfer fails before any reunion");
                if (fault is "late lord read" or "quest home change")
                    result.Check(InviteMessageCount("LW_Invite_End_Unavailable", f) == 1, "last ownership query sees known broken Parent link");
                if (fault == "new leader")
                    result.Check(InviteMessageCount("LW_Invite_Fail_NotFree", f) == 1, "prepared faction leader veto is independent of lord custody");
                if (fault == "late parent reservation")
                    result.Check(reservation.pawns.Contains(f.parent) && InviteMessageCount("LW_Invite_Fail_Quest", f) == 1,
                        "stand-in quest callback adds the parent to an existing native reservation and the seal reports Quest");
                if (fault == "foreign stand-in lord")
                    result.Check(displaced is { Spawned: true } && displaced.Map == f.map && displaced.lord == foreign
                        && foreign.ownedPawns.Contains(displaced) && !neutral.Contains(displaced) && !Find.WorldPawns.Contains(displaced),
                        "native quest callback's same-faction lord keeps the detached stand-in spawned and owns it alone");
                if (fault == "captured stand-in")
                    result.Check(displaced is { Spawned: true, IsPrisoner: true } && displaced.lord == null
                        && !neutral.Contains(displaced) && !Find.WorldPawns.Contains(displaced) && probe.mutedFaults == 1,
                        "independently captured stand-in stays spawned as our prisoner and never returns to the visiting lord");
            }
            finally
            {
                f.figure.homeId = originalTown;
                f.Faction.leader = leader;
                if (!f.child.relations.DirectRelationExists(PawnRelationDefOf.Parent, f.parent))
                    f.child.relations.AddDirectRelation(PawnRelationDefOf.Parent, f.parent);
                if (questFault) Find.QuestManager.Remove(quest);
            }
        }

        private sealed class InviteStock : StockGenerator
        {
            internal Pawn pawn;
            public override IEnumerable<Thing> GenerateThings(PlanetTile forTile, Faction faction = null) { yield return pawn; }
            public override bool HandlesThingDef(ThingDef thingDef) => thingDef == pawn.def;
        }

        private static void CoreRosterControl(InviteCaseResult result, InviteFixture f, string control)
        {
            WorldParty party = f.DispatchFixture();
            int came = Invitations.StatCame, ended = Invitations.StatEnded, arrived = Bridge.StatVisitsArrived, letters = 0;
            int deadline = f.comp.inviteCooldowns[f.parent.thingIDNumber];
            bool trading = control is "trader and stock" or "sole trader";
            bool listFault = control is "duplicate slot" or "reorder slots" or "replace list" or "append foreign slot";
            bool solo = control != "trader and stock" && !listFault;
            var neutral = new List<Pawn> { f.child };
            if (listFault) party.deferredParms.storeGeneratedNeutralPawns = neutral;
            List<Pawn> afterEdit = null;
            Pawn[] expectedSlots = null;
            Pawn protectedPawn = null, trader = null, target = null;
            Quest borrowingQuest = null;
            TraderKindDef traderKind = trading ? DefDatabase<TraderKindDef>.GetNamed("Visitor_Outlander_Standard") : null;
            Pawn stock = trading ? f.FreshParent() : null;
            if (stock != null) Find.WorldPawns.RemovePawn(stock);
            using var probe = new InviteFaultProbe
            {
                parms = party.deferredParms,
                parent = f.parent,
                observeCoreReplacement = true,
            };
            probe.coreSpawned = (_, pawns) =>
            {
                if (!solo) return;
                foreach (Pawn extra in pawns.Skip(1).ToArray())
                {
                    pawns.Remove(extra);
                    extra.DeSpawn();
                    Find.WorldPawns.PassToWorld(extra);
                }
            };
            probe.rosterCreated = pawns =>
            {
                if (pawns.Count == 0) return;
                protectedPawn = pawns[0];
                if (control == "incoming relation") f.child.relations.AddDirectRelation(PawnRelationDefOf.Parent, protectedPawn);
                if (control == "borrowed visitor")
                {
                    borrowingQuest = new Quest { id = Find.UniqueIDsManager.GetNextQuestID(), appearanceTick = f.Now, acceptanceTick = f.Now };
                    var lend = new QuestPart_LendColonistsToFaction { lendColonistsToFaction = f.Faction };
                    lend.LentColonistsListForReading.Add(protectedPawn);
                    borrowingQuest.AddPart(lend);
                    Find.QuestManager.Add(borrowingQuest);
                    result.Check(protectedPawn.IsBorrowedByAnyFaction() && !Invitations.QuestReserved(protectedPawn),
                        "native lend part owns this spawned visitor without a quest reservation");
                }
                if (control == "published target")
                    Find.LetterStack.ReceiveLetter("Fixture published stand-in", "", LetterDefOf.NeutralEvent, protectedPawn, delayTicks: 60);
            };
            if (listFault)
                probe.coreLetter = (parms, pawns) =>
                {
                    if (pawns.Count < 2) return;
                    switch (control)
                    {
                        case "duplicate slot": neutral[2] = neutral[1]; break;
                        case "reorder slots": (neutral[1], neutral[2]) = (neutral[2], neutral[1]); break;
                        case "replace list": parms.storeGeneratedNeutralPawns = neutral.ToList(); break;
                        default: neutral.Add(f.child); break;
                    }
                    afterEdit = parms.storeGeneratedNeutralPawns;
                    expectedSlots = afterEdit.ToArray();
                };
            if (trading)
                probe.convertTrader = (worker, parms, pawns) =>
                {
                    MethodInfo convert = AccessTools.DeclaredMethod(typeof(IncidentWorker_VisitorGroup), "TryConvertOnePawnToSmallTrader");
                    // The native converter persists the kind on the pawn. Only the stock generator is a fixture.
                    List<TraderKindDef> kinds = f.Faction.def.visitorTraderKinds;
                    List<StockGenerator> generators = traderKind.stockGenerators;
                    try
                    {
                        f.Faction.def.visitorTraderKinds = new List<TraderKindDef> { traderKind };
                        traderKind.stockGenerators = new List<StockGenerator> { new InviteStock { pawn = stock } };
                        if (pawns.Count > 0) convert.Invoke(worker, new object[] { pawns, f.Faction, f.map });
                        trader = pawns.FirstOrDefault(p => p.trader?.traderKind == traderKind);
                    }
                    finally
                    {
                        traderKind.stockGenerators = generators;
                        f.Faction.def.visitorTraderKinds = kinds;
                    }
                };
            probe.letterReceived = letter =>
            {
                if (!CoreVisitLetter(letter)) return;
                letters++;
                target = letter.lookTargets?.targets?.FirstOrDefault().Thing as Pawn;
            };
            ObserveCoreHooks(probe, roster: true, letter: true);
            probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_NeutralGroup), "SpawnPawns"), nameof(InviteObserveCoreSpawn));
            var saved = (f.comp.chronicle, f.town.lw_thankedDeed, f.town.captiveNews, LivingWorldMod.Stored.showVisitorRecalls);
            try
            {
                if (control == "solo")
                {
                    LivingWorldMod.Stored.showVisitorRecalls = true;
                    f.town.captiveNews = CaptiveNews.None;
                    f.comp.chronicle = new ChronicleLog();
                    f.comp.chronicle.entries.Add(new ChronicleEntry
                    {
                        id = f.comp.NextId(), ticksAbs = SimClock.TicksAbs, def = LWChronicleDefOf.LW_WarDeadReturned,
                        worldObjectId = f.town.Settlement.ID, factionA = Faction.OfPlayer.loadID, factionB = f.Faction.loadID, involvesPlayer = true
                    });
                }
                RunVisit(party);
                result.Check(protectedPawn != null && letters == 1 && party.Destroyed, $"{control}: one actual Core letter and ordinary arrival");
                bool reunites = control is "solo" or "trader and stock";
                string details = CoreReplacementDetails(probe);
                CheckArrival(result, f, Invitations.StatCame == came + (reunites ? 1 : 0) && f.parent.Spawned == reunites,
                    $"{control}: exact expected transfer eligibility ({details})");
                if (control == "sole trader")
                {
                    VisitExecution visit = probe.observedVisit;
                    result.Check(probe.replacementChecks.Count == 1 && probe.replacementChecks[0] == (0, trader, "active trader")
                        && visit is { transferTaken: false, transfer: null }
                        && InviteMessageCount("LW_Invite_Fail_NoPlace", f) == 1 && Invitations.StatEnded == ended + 1
                        && Invitations.Current == null && Bridge.StatVisitsArrived == arrived + 1,
                        $"sole trader gives NoPlace once behind the ordinary visit ({details})");
                    result.Check(f.parent is { Spawned: false, holdingOwner: null, lord: null }
                        && Figures.HasWorldCustody(f.parent) && Figures.WasRetainedInWorld(f.parent)
                        && Find.Maps.All(m => !m.mapPawns.AllPawnsSpawned.Contains(f.parent)
                            && m.lordManager.lords.All(l => !l.ownedPawns.Contains(f.parent)))
                        && visit?.roster?.Contains(f.parent) == false && visit.parms.storeGeneratedNeutralPawns?.Contains(f.parent) != true
                        && f.comp.inviteCooldowns[f.parent.thingIDNumber] == deadline
                        && f.child.relations.DirectRelationExists(PawnRelationDefOf.Parent, f.parent)
                        && !HasFamilyMemory(f.child, f.parent) && !HasFamilyMemory(f.parent, f.child) && KinLetter(f.parent, f.child) == null,
                        $"NoPlace retains only the parent's original world ownership, relation and cooldown ({details})");
                }
                if (control == "solo")
                {
                    result.Check(target == f.parent && f.parent.lord?.ownedPawns.Count == 1, "real solo letter names and targets the invited parent");
                    string thanks = "LW_Thanks_Dead".Translate(f.parent.LabelShort.Named("TELLER"), f.town.Settlement.Label.Named("HOME")).Resolve();
                    result.Check(Find.Archive.ArchivablesListForReading.OfType<Message>().Count(m => m.text == thanks && TargetsPawn(m, f.parent)) == 1,
                        "the invited parent gives thanks after taking the only place");
                }
                if (listFault) result.Check(expectedSlots != null && probe.parms.storeGeneratedNeutralPawns == afterEdit
                    && afterEdit.SequenceEqual(expectedSlots) && !afterEdit.Contains(f.parent),
                    $"{control}: production refuses the exact mutated native output and leaves foreign edits untouched");
                if (trading)
                    result.Check(trader != null && trader.trader?.traderKind == traderKind && stock.Spawned && trader.Spawned && stock.lord == trader.lord && stock != trader
                        && (reunites ? f.parent.lord == trader.lord : target == trader), $"{control}: real trader and humanlike stock survive outside the disposable slot");
                else if (!reunites)
                    result.Check(target == protectedPawn && protectedPawn?.lord != null && Find.WorldPawns.Contains(f.parent),
                        $"{control}: original external reference and vanilla owner remain");
            }
            finally
            {
                (f.comp.chronicle, f.town.lw_thankedDeed, f.town.captiveNews, LivingWorldMod.Stored.showVisitorRecalls) = saved;
                if (borrowingQuest != null) Find.QuestManager.Remove(borrowingQuest);
                if (control == "incoming relation" && protectedPawn != null) f.child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, protectedPawn);
                if (stock != null && !stock.Spawned && !stock.Destroyed && !Find.WorldPawns.Contains(stock)) Find.WorldPawns.PassToWorld(stock);
            }
        }

        private static void InviteDispatchOwnership(InviteCaseResult result, InviteFixture f)
        {
            Invitation inv = f.Seed();
            result.Check(Invitations.Reserves(f.figure), "ordinary figure selection sees reserved Kin");
            f.comp.lastNeighbourVisitTick = f.Now - Neighbours.MinGapTicks;
            var clocks = f.map.StoryState.lastFireTicks;
            clocks.Remove(IncidentDefOf.VisitorGroup);
            clocks.Remove(IncidentDefOf.TraderCaravanArrival);
            var def = IncidentDefOf.VisitorGroup;
            using var probe = new InviteFaultProbe { map = f.map, faction = f.Faction };
            probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker), nameof(IncidentWorker.CanFireNow)), nameof(InviteObserveFire), prefix: true);
            probe.Patch(AccessTools.DeclaredMethod(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add)), nameof(InviteObserveStageAdd));
            probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute)), nameof(InviteObserveExecute));
            probe.Patch(AccessTools.DeclaredMethod(typeof(StoryState), nameof(StoryState.Notify_IncidentFired)), nameof(InviteObserveAck));
            probe.Patch(AccessTools.DeclaredMethod(typeof(WorldObject), nameof(WorldObject.PostRemove)), nameof(InviteObserveStageRemove), prefix: true);
            int nested = 0, stages = 0, acknowledgements = 0;
            WorldParty rejected = null;
            Lord observed = null;
            bool changedChildRelation = false;
            InviteLaunch Make()
            {
                probe.parms = new IncidentParms { target = f.map, faction = f.Faction, points = 160, spawnCenter = f.map.Center };
                return Bridge.NewInviteLaunch(inv, def, def.Worker, probe.parms, f.town, f.map, f.map,
                    f.comp.lastNeighbourVisitTick, null);
            }
            probe.fireChecking = worker =>
            {
                nested++;
                // The synthetic outer return belongs to the call after CanFireNow.
                var outerReturn = probe.workerReturned;
                probe.workerReturned = null;
                bool nestedRan;
                try { nestedRan = worker.TryExecute(probe.parms); }
                finally { probe.workerReturned = outerReturn; }
                result.Check(!nestedRan && !WorldParty.All.Any(p => p.deferredParms == probe.parms),
                    "same-object nested worker during Checking cannot stage");
                if (nested == 1)
                {
                    var disjoint = new IncidentParms { target = probe.parms.target, faction = probe.parms.faction,
                        points = probe.parms.points, spawnCenter = probe.parms.spawnCenter };
                    bool progressed = worker.TryExecute(disjoint);
                    WorldParty ordinary = WorldParty.All.SingleOrDefault(p => p.deferredParms == disjoint);
                    result.Check(progressed && ordinary != null && !Bridge.IsStagedInvitation(ordinary) && Invitations.Current == inv,
                        "equal fields with a different parms object take the ordinary path during Checking");
                    ordinary?.Disband();
                    bool rejectedThread = false;
                    var thread = new System.Threading.Thread(() =>
                    {
                        rejectedThread = Bridge.TryDispatchInvitation(worker, probe.parms, out bool ran) && !ran;
                    });
                    thread.Start();
                    thread.Join();
                    result.Check(rejectedThread, "foreign caller thread cannot fall through with the owned launch request");
                }
            };
            probe.stageAdded = p =>
            {
                stages++;
                rejected = p;
                result.Check(!p.Destroyed && p.deferredParms == probe.parms, "provisional stage already owns exact parms");
                ArrArriveMethod.Invoke(p, null);
                result.Check(!p.Destroyed && p.deferredParms == probe.parms, "provisional arrival cannot consume stage");
                f.child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, f.parent);
                changedChildRelation = true;
            };
            InviteLaunch refused = Make();
            if (refused == null)
            {
                result.Missing("recognized launch boundary");
                return;
            }
            try
            {
                result.Check(Bridge.ExecuteInvitation(refused, _ => acknowledgements++) == InviteSend.Declined, "post-Add relation loss cleanly declines");
                result.Check(nested == 1 && stages == 1 && rejected != null,
                    $"checking and stage probes reached (checking={nested}, stages={stages}, walking={Invitations.CheckWalking(f.town, f.map, null)})");
                result.Check(!Find.WorldObjects.Contains(rejected) && !WorldParty.All.Contains(rejected) && acknowledgements == 0 && refused.parms.spawnCenter == f.map.Center,
                    "declined dispatch restores both registries and spends no acknowledgement");
            }
            finally
            {
                if (changedChildRelation) f.child.relations.AddDirectRelation(PawnRelationDefOf.Parent, f.parent);
            }
            if (Invitations.Current != inv) f.comp.invitation = inv;

            int unbound = Invitations.StatUnbound, gap = f.comp.lastNeighbourVisitTick;
            int removals = 0;
            probe.stageAdded = p =>
            {
                rejected = p;
                throw new InvalidOperationException("LW invite test native fault after holder insertion");
            };
            probe.stageRemoved = _ =>
            {
                removals++;
                throw new InvalidOperationException("LW invite test native fault from base removal");
            };
            InviteLaunch broken = Make();
            result.Check(Bridge.ExecuteInvitation(broken, _ => acknowledgements++) == InviteSend.Unbound
                && Invitations.StatUnbound == unbound + 1 && removals == 1, "after-insertion and base-removal exceptions produce one Unbound");
            result.Check(rejected != null && !Find.WorldObjects.Contains(rejected) && !WorldParty.All.Contains(rejected)
                && f.comp.lastNeighbourVisitTick == gap && Invitations.Current == inv && broken.parms.spawnCenter == f.map.Center,
                "both stage registries clear without spending the slot or gap");

            probe.stageRemoved = null;
            probe.stageAdded = p =>
            {
                rejected = p;
                p.destinationId = -1;
            };
            probe.workerReturned = _ => true;
            InviteLaunch unclaimed = Make();
            result.Check(Bridge.ExecuteInvitation(unclaimed, _ => acknowledgements++) == InviteSend.Unbound
                && Invitations.StatUnbound == unbound + 2 && acknowledgements == 0 && Invitations.Current == inv,
                "a true wrapper without a binding records one Unbound and no acknowledgement");

            probe.stageAdded = null;
            probe.acknowledged = (state, _) =>
            {
                acknowledgements++;
                WorldParty live = Invitations.LiveParty(inv.partyId);
                if (live == null) return;
                ArrArriveMethod.Invoke(live, null);
                observed = f.parent.GetLord();
            };
            probe.workerReturned = value => value ? false : value;
            InviteLaunch accepted = Make();
            if (accepted == null)
            {
                result.Missing("second owned launch");
                return;
            }
            result.Check(Bridge.ExecuteInvitation(accepted, request => request.home.StoryState.Notify_IncidentFired(new FiringIncident(def, null, request.parms)))
                == InviteSend.Committed, "false wrapper exit cannot undo committed stage");
            result.Check(acknowledgements == 1 && observed == null && accepted.stage?.deferredParms == accepted.parms,
                "storyteller boundary reentry keeps the exact committed party intact");
            result.Check(Bridge.ExecuteInvitation(accepted, _ => acknowledgements++) == InviteSend.Declined && acknowledgements == 1,
                "duplicate request cannot acknowledge twice");
            Pawn visitor = f.FreshParent();
            Find.WorldPawns.RemovePawn(visitor);
            GenSpawn.Spawn(visitor, CellFinder.RandomClosewalkCellNear(f.map.Center, f.map, 5), f.map);
            Lord ordinary;
            LivingWorldMod.Settings.figures = false;
            try
            {
                ordinary = LordMaker.MakeNewLord(f.Faction, new LordJob_VisitColony(f.Faction, f.map.Center), f.map, new[] { visitor });
            }
            finally { LivingWorldMod.Settings.figures = true; }
            Kin.TestAlways = true;
            result.Check(!Kin.Visits(ordinary, f.town.Settlement) && visitor.GetLord() == ordinary && Find.WorldPawns.Contains(f.parent),
                "ordinary chance Kin skips the actual free reserved parent");
            result.Check(Invitations.Withdraw(inv) && Kin.Visits(ordinary, f.town.Settlement) && f.parent.GetLord() == ordinary,
                "withdrawal frees the same parent for ordinary chance Kin");
            result.Check(KinLetter(f.parent, f.child) is ChoiceLetter ordinaryLetter
                && !ordinaryLetter.Text.Resolve().Contains("LW_Invite_CameClause".Translate().Resolve().Trim()), "ordinary chance reunion uses ordinary payoff");
        }

        private static void PrepareInviteDeparture(InviteFixture f)
        {
            f.comp.lastNeighbourVisitTick = f.Now - Neighbours.MinGapTicks;
            f.map.StoryState.lastFireTicks.Remove(IncidentDefOf.VisitorGroup);
            f.map.StoryState.lastFireTicks.Remove(IncidentDefOf.TraderCaravanArrival);
        }

        private static void InviteLastLaunchCallback(InviteCaseResult result, InviteFixture f, bool earlierPrefix)
        {
            Invitation record = f.Seed();
            PrepareInviteDeparture(f);
            IncidentDef def = IncidentDefOf.VisitorGroup;
            IncidentWorker worker = def.Worker;
            IncidentParms parms = new IncidentParms { target = f.map, faction = f.Faction, points = 160, spawnCenter = f.map.Center };
            InviteLaunch request = Bridge.NewInviteLaunch(record, def, worker, parms, f.town, f.map, f.map, f.comp.lastNeighbourVisitTick, null);
            if (request == null) { result.Missing("last launch callback request"); return; }
            using var probe = new InviteFaultProbe { parms = parms, map = f.map, faction = f.Faction };
            FactionRelation relation = f.Faction.RelationWith(Faction.OfPlayer);
            int old = relation.baseGoodwill, reached = 0, stageAdds = 0, gap = f.comp.lastNeighbourVisitTick;
            int dispatched = Invitations.StatDispatched;
            probe.stageAdded = _ => stageAdds++;
            probe.Patch(AccessTools.DeclaredMethod(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add)), nameof(InviteObserveStageAdd));
            if (earlierPrefix)
            {
                bool nestedResult = true;
                probe.workerEntering = (caller, requestParms) =>
                {
                    if (caller != worker || requestParms != parms || reached++ != 0) return;
                    nestedResult = (bool)AccessTools.DeclaredMethod(worker.GetType(), "TryExecuteWorker").Invoke(worker, new object[] { parms });
                };
                probe.Patch(AccessTools.DeclaredMethod(worker.GetType(), "TryExecuteWorker"), nameof(InviteObserveWorkerEntry),
                    prefix: true, priority: Priority.First + 20);
                result.Check(Bridge.ExecuteInvitation(request, _ => result.Check(false, "unowned entry announced a trip")) == InviteSend.Declined
                    && reached == 2 && !nestedResult && stageAdds == 0 && request.stage == null,
                    "a real earlier-ordered direct worker recursion cannot claim the wrapper ticket");
            }
            else
            {
                probe.groupSource = faction =>
                {
                    if (faction != f.Faction || !Bridge.IsStagedInvitation(request.stage)) return;
                    reached++;
                    relation.baseGoodwill = -1;
                };
                probe.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_NeutralGroup), nameof(IncidentWorker_PawnsArrive.FactionCanBeGroupSource)),
                    nameof(InviteObserveGroupSource));
                try
                {
                    result.Check(Bridge.ExecuteInvitation(request, _ => result.Check(false, "cold stage announced a trip")) == InviteSend.Declined
                        && reached == 1 && stageAdds == 1 && request.stage != null
                        && !Find.WorldObjects.Contains(request.stage) && !WorldParty.All.Contains(request.stage),
                        "goodwill drops in the real post-Add faction-source callback and vetoes the completed staged route");
                }
                finally { relation.baseGoodwill = old; }
            }
            result.Check(Invitations.Current == record && f.comp.lastNeighbourVisitTick == gap && parms.spawnCenter == f.map.Center
                && !f.comp.inviteCooldowns.ContainsKey(f.parent.thingIDNumber) && Invitations.StatDispatched == dispatched,
                "decline preserves booking, spawn center, cooldown, dispatch count and pre-attempt gap");
        }

        private static void InviteOrdinaryDecline(InviteCaseResult result, InviteFixture f)
        {
            Invitation record = f.Seed();
            int cap = LivingWorldMod.Settings.maxParties;
            var parms = new IncidentParms { target = f.map, spawnCenter = f.map.Center, points = 160 };
            try
            {
                LivingWorldMod.Settings.maxParties = 0;
                result.Check(!Bridge.TryDispatchVisitors(IncidentDefOf.VisitorGroup, parms) && parms.faction == null
                    && parms.spawnCenter == f.map.Center && Invitations.Current == record,
                    "ordinary refusal after candidate selection cannot change the caller's incoming faction or spawn center");
            }
            finally { LivingWorldMod.Settings.maxParties = cap; }
        }

        private static void InviteOrdinaryFallback(InviteCaseResult result, InviteFixture f)
        {
            Invitation record = f.Seed();
            PrepareInviteDeparture(f);
            Settlement alternate = Find.WorldObjects.Settlements.FirstOrDefault(t => t != f.town.Settlement
                && t.Faction == f.Faction && t.Spawned && Find.WorldReachability.CanReach(t.Tile, f.map.Tile))
                ?? f.AddTown(f.Faction, result)?.Settlement;
            if (alternate == null) return;
            int staged = 0;
            IncidentParms declined = null;
            using var probe = new InviteFaultProbe { map = f.map, faction = f.Faction, alternateSource = alternate };
            probe.Patch(AccessTools.DeclaredMethod(typeof(Bridge), nameof(Bridge.PickSource),
                new[] { typeof(Faction), typeof(PlanetTile), typeof(bool) }), nameof(InviteControlNormalSource), prefix: true);
            result.Check(Bridge.PickSource(f.Faction, f.map.Tile, false) == alternate && probe.normalSourceCalls == 1,
                "the competing ordinary candidate would select a distinct same-faction town");
            probe.stageAdded = party =>
            {
                staged++;
                declined = party.deferredParms;
                party.destinationId = -1;
            };
            probe.Patch(AccessTools.DeclaredMethod(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add)), nameof(InviteObserveStageAdd));
            DriveNeighbourRoll(f, f.town, winning: true, force: false);
            WorldParty ordinary = WorldParty.All.SingleOrDefault(p => !f.beforeParties.Contains(p) && p.kind == LWPartyDefOf.LW_Visitors);
            result.Check(staged == 1 && ordinary?.deferredParms?.target == f.map && ordinary.deferredParms != declined
                && ordinary.originId == f.town.Settlement.ID && probe.normalSourceCalls == 1 && Invitations.Current == record && record.state == InviteState.Pending,
                "real clean-decline fallback uses fresh ordinary parms and the selected source");
        }

        private static void InviteArrivalOwnership(InviteCaseResult result, InviteFixture f)
        {
            Pawn travellerPawn = f.FreshParent();
            Figure traveller = Figures.Register(travellerPawn, FigureRole.Traveller, f.town.Settlement);
            if (traveller == null) { result.Missing("registered recurring Traveller"); return; }
            var competingFigures = f.comp.figures.Where(x => x != f.figure && x != traveller && x.homeId == f.town.Settlement.ID)
                .Select(x => (figure: x, status: x.status)).ToArray();
            foreach (var entry in competingFigures) entry.figure.status = FigureStatus.Retired;
            FactionRelation relation = f.Faction.RelationWith(Faction.OfPlayer);
            int oldGoodwill = relation.baseGoodwill;
            relation.baseGoodwill = 0;
            f.comp.inviteCooldowns.Remove(f.parent.thingIDNumber);
            WorldParty party = f.DispatchFixture();
            WorldParty disjoint = WorldParty.Launch(LWPartyDefOf.LW_Visitors, f.Faction, f.town.Settlement, f.map.Parent);
            disjoint.Tile = f.map.Tile;
            disjoint.deferredDef = party.deferredDef;
            var ordinaryParms = new IncidentParms { target = f.map, faction = f.Faction, points = 160 };
            disjoint.deferredParms = ordinaryParms;
            int addHits = 0, priorFamine = f.town.famineDays;
            Lord other = null;
            using var probe = new InviteFaultProbe { parent = f.parent, parms = party.deferredParms, observeCoreReplacement = true };
            ObserveCoreHooks(probe);
            probe.parentAdded = lord =>
            {
                addHits++;
                ArrArriveMethod.Invoke(party, null);
                result.Check(party.Spawned && party.deferredParms == null && Invitations.ValidateTransit(Invitations.Current, party) == null,
                    "recursive Arrive and transit leave the exact executing party intact");
                result.Check(traveller.visits == 0 && Find.WorldPawns.Contains(travellerPawn),
                    "the invited original lord does not run the available ordinary Traveller branch");
                RunVisit(disjoint);
                other = travellerPawn.lord;
                result.Check(disjoint.Destroyed && other != null && other != lord && traveller.visits == 1 && disjoint.deferredParms == null
                    && Bridge.ContextOf(other)?.partyId == disjoint.ID && !WorldParty.All.Any(p => p.deferredParms == ordinaryParms),
                    "a real disjoint ordinary visit creates its own context and positively selects the exact same Traveller");
                InviteImmediateTrader(result, f);
                Bridge.Notify_LordMade(lord, lord.Map);
            };
            probe.Patch(AccessTools.DeclaredMethod(typeof(Lord), nameof(Lord.AddPawn)), nameof(InviteObserveParentAdd));
            int lords = Bridge.StatVisitLords, visits = Bridge.StatVisitsArrived, kin = Kin.StatVisits;
            Thing purse = ThingMaker.MakeThing(ThingDefOf.Silver);
            purse.stackCount = 72;
            f.parent.inventory.innerContainer.TryAdd(purse);
            f.town.famineDays = 2;
            try { RunVisit(party); }
            finally
            {
                f.town.famineDays = priorFamine;
                relation.baseGoodwill = oldGoodwill;
                foreach (var entry in competingFigures) entry.figure.status = entry.status;
            }
            Lord arrived = f.parent.lord;
            CheckArrival(result, f, addHits == 1 && arrived != null && travellerPawn.lord == other && other != arrived,
                $"protected lord inserted only the reserved parent (AddPawn hits={addHits}, {CoreReplacementDetails(probe)})");
            if (arrived == null) return;
            Bridge.Notify_LordMade(arrived, arrived.Map, arrived.ownedPawns);
            Bridge.Notify_LordMade(arrived, arrived.Map);
            result.Check(Bridge.StatVisitLords == lords + 2 && Bridge.StatVisitsArrived == visits + 2 && Kin.StatVisits == kin + 1,
                "two real deliveries and one reunion with no double counting from replay");
            IncidentContext context = Bridge.ContextOf(arrived);
            result.Check(context?.partyId == party.ID && !Bridge.PendingVisitOrigin.TryGetValue(ordinaryParms, out _),
                "exact visit context keeps its party and leaves no delayed origin");
            result.Check(context?.silverAtStart == arrived.ownedPawns.Sum(Bridge.SilverOf),
                "the only change to the original purse baseline is the stand-in to parent delta");
            result.Check(context?.story == (byte)HomeStory.Starving && arrived.ownedPawns.All(p =>
                p.needs?.food == null || p.needs.food.CurLevelPercentage <= 0.25f), "captured home story caps the parent and ordinary visitors' hunger");
        }

        private static void InviteImmediateTrader(InviteCaseResult result, InviteFixture f)
        {
            IncidentDef def = IncidentDefOf.TraderCaravanArrival;
            CompSettlementLife source = f.comp.activeSettlements.FirstOrDefault(s => s.Active && s.Settlement.Faction != f.Faction
                && !s.Settlement.Faction.HostileTo(Faction.OfPlayer) && Neighbours.CanSendTraders(s.Settlement.Faction, f.map)
                && Find.WorldReachability.CanReach(s.Settlement.Tile, f.map.Tile)) ?? f.town;
            Faction faction = source.Settlement.Faction;
            var parms = new IncidentParms { faction = faction, target = f.map, points = 250 };
            int merchants = Bridge.StatMerchants;
            bool ran = Bridge.WithPreferred(Bridge.PreferredTradeSource, def, parms, faction, source.Settlement.ID,
                () => def.Worker.TryExecute(parms));
            WorldParty merchant = WorldParty.All.SingleOrDefault(p => p.deferredParms == parms);
            result.Check(ran && merchant?.kind == LWPartyDefOf.LW_Merchants && merchant.originId == source.Settlement.ID
                && Bridge.StatMerchants == merchants + 1,
                "unrelated immediate trader takes its ordinary world dispatch inside an invitation callback");
        }

        private static void InviteRealArrival(InviteCaseResult result, InviteFixture f)
        {
            WorldParty party = f.DispatchFixture();
            int came = Invitations.StatCame;
            var neutral = new List<Pawn> { f.child };
            bool core = party.deferredDef.Worker.GetType() == typeof(IncidentWorker_VisitorGroup_LW);
            List<Pawn> original = null;
            Pawn[] before = null;
            int nativeLetters = 0;
            bool nativeTarget = false;
            bool spawnedWithLord = false;
            string details = "";
            using (var probe = new InviteFaultProbe { parms = party.deferredParms, observeCoreReplacement = core })
            {
                if (core)
                {
                    party.deferredParms.storeGeneratedNeutralPawns = neutral;
                    probe.letterReceived = letter =>
                    {
                        if (!CoreVisitLetter(letter)) return;
                        nativeLetters++;
                        nativeTarget = TargetsPawn(letter, f.parent);
                    };
                    ObserveCoreHooks(probe, roster: true, letter: true);
                    probe.coreLetter = (_, roster) =>
                    {
                        Lord lord = roster.FirstOrDefault()?.lord;
                        spawnedWithLord = lord != null && lord.Map == f.map && roster.All(p => p is { Spawned: true }
                            && p.Map == f.map && p.holdingOwner == f.map.spawnedThings && p.lord == lord && lord.ownedPawns.Contains(p));
                    };
                    probe.rosterCreated = roster =>
                    {
                        original = roster;
                        before = roster.ToArray();
                        MakeFirstVisitorOldest(roster);
                    };
                }
                RunVisit(party);
                if (core) details = $" ({CoreReplacementDetails(probe)})";
            }
            result.Check(party.deferredParms == null, "real visitor consumed original incident");
            CheckArrival(result, f, f.parent.Spawned && f.parent.Map == f.child.Map && f.parent.GetLord()?.ownedPawns.Contains(f.parent) == true,
                "same parent joins the actual visiting group" + details);
            result.Check(Invitations.StatCame == came + 1 && Invitations.Current == null, "reunion counted once");
            result.Check(f.parent.Spawned && f.parent.Map == f.child.Map && f.parent.holdingOwner == f.child.Map.spawnedThings
                && !Find.WorldPawns.Contains(f.parent)
                && f.child.relations.DirectRelationExists(PawnRelationDefOf.Parent, f.parent), "same pawn identity, relation and single map owner");
            result.Check(HasFamilyMemory(f.child, f.parent) && HasFamilyMemory(f.parent, f.child), "mutual family memories");
            result.Check(KinLetter(f.parent, f.child) is Letter kin && kin is ChoiceLetter choice
                && choice.Text.ToString().Contains("LW_Invite_CameClause".Translate().Resolve().Trim()), "kin letter targeted both original pawns with invitation clause");
            if (core)
            {
                result.Check(spawnedWithLord, "Core entered SendLetter with the original roster spawned under the map owner and in its visiting lord");
                result.Check(before?.Length > 1 && original.Count == before.Length && original[0] == f.parent
                    && original.Skip(1).SequenceEqual(before.Skip(1)) && neutral.Count == original.Count + 1
                    && neutral[0] == f.child && neutral.Skip(1).SequenceEqual(original)
                    && !before[0].Spawned && Find.WorldPawns.Contains(before[0]) && nativeLetters == 1 && nativeTarget,
                    "Core updated the exact index zero of the original and neutral lists before the native target" + details);
            }
        }

        private static void MakeFirstVisitorOldest(List<Pawn> roster)
        {
            if (roster.Count > 0)
                roster[0].ageTracker.AgeBiologicalTicks = roster.Max(p => p.ageTracker.AgeBiologicalTicks) + GenDate.TicksPerYear;
        }

        private static bool InviteMessage(string key, Pawn pawn)
        {
            string home = Figures.Of(pawn)?.homeName ?? "";
            string pattern = key.Translate(pawn.LabelShort.Named("CHILD"), pawn.LabelShort.Named("PARENT"), home.Named("HOME")).Resolve();
            return (LiveMessagesField?.GetValue(null) as List<Message>)?.Any(m => m.text.Contains(pattern)) == true;
        }

        private static int InviteMessageCount(string key, InviteFixture fixture)
        {
            string text = key.Translate(fixture.parent.LabelShort.Named("PARENT"), fixture.child.LabelShort.Named("CHILD"),
                fixture.town.Settlement.Label.Named("HOME")).Resolve();
            return (LiveMessagesField?.GetValue(null) as List<Message>)?.Count(m => m.text.Contains(text, StringComparison.Ordinal)) ?? 0;
        }

        private static bool HasFamilyMemory(Pawn pawn, Pawn other) =>
            pawn.needs?.mood?.thoughts?.memories?.Memories.Any(m => m.def == LWThoughtDefOf.LW_FamilyVisit && m.otherPawn == other) == true;

        private static bool TargetsPawn(IArchivable archivable, Pawn pawn) =>
            archivable.LookTargets?.targets.Any(t => t.Thing == pawn) == true;

        private static Letter KinLetter(Pawn parent, Pawn child) => Find.LetterStack.LettersListForReading.FirstOrDefault(l =>
            l.Label == "LW_KinVisitLabel".Translate(child.LabelShort).Resolve() && TargetsPawn(l, parent) && TargetsPawn(l, child));

        private static void InviteQuest(InviteCaseResult result, InviteFixture f)
        {
            IncidentContext previousScope = Bridge.Scope;
            Lord pawnless = null;
            IncidentContext pawnlessContext = null;
            try
            {
                Bridge.Scope = new IncidentContext
                {
                    kind = ContextKind.Visit,
                    originId = f.town.Settlement.ID,
                    originName = f.town.Settlement.Label,
                    factionId = f.Faction.loadID,
                    createdTicks = f.Now,
                    mapLabel = f.map.Parent?.Label,
                    originUnlinked = true,
                };
                pawnless = LordMaker.MakeNewLord(f.Faction, new LordJob_VisitColony(f.Faction, f.map.Center), f.map);
                pawnlessContext = Bridge.ContextOf(pawnless);
                result.Check(pawnless != null && pawnless.ownedPawns.Count == 0, "the quest-mark fixture lord has pawns at creation");
                result.Check(pawnlessContext != null && pawnlessContext.questGroup, "a visit lord with no pawns at creation is not marked as a quest group");
            }
            finally
            {
                Bridge.Scope = previousScope;
                if (pawnlessContext != null) f.comp.contexts.Remove(pawnlessContext);
                if (pawnless != null && f.map.lordManager.lords.Contains(pawnless)) f.map.lordManager.RemoveLord(pawnless);
            }

            var quest = new Quest { id = Find.UniqueIDsManager.GetNextQuestID(), appearanceTick = f.Now };
            quest.AddPart(new QuestPart_ReservePawns { pawns = new List<Pawn> { f.parent } });
            Find.QuestManager.Add(quest);
            try
            {
                result.Check(Find.QuestManager.IsReservedByAnyQuest(f.parent), "quest manager owns the reservation");
                result.Check(Invitations.CannotInvite(f.figure, null, out _) == InviteBlock.Quest, "quest precedes generic freedom");
                f.Seed();
                Invitations.HourlyTick(f.comp);
                result.Check(Invitations.Current == null, "hourly validation releases newly reserved parent");
                WorldParty atDoor = f.DispatchFixture();
                RunVisit(atDoor);
                result.Check(!f.parent.Spawned && Invitations.Current == null && InviteMessage("LW_Invite_Fail_Quest", f.parent),
                    "quest discovered first at the door gives the named failure");
            }
            finally { Find.QuestManager.Remove(quest); }

            Quest previous = RimWorld.QuestGen.QuestGen.quest;
            try
            {
                RimWorld.QuestGen.QuestGen.quest = quest;
                result.Check(!Find.QuestManager.IsReservedByAnyQuest(f.parent)
                    && QuestUtility.IsReservedByQuestOrQuestBeingGenerated(f.parent)
                    && Invitations.CannotInvite(f.figure, null, out _) == InviteBlock.Quest,
                    "generation-time reservation is classified as Quest even without a published quest");
                WorldParty atDoor = f.DispatchFixture();
                int came = Invitations.StatCame;
                RunVisit(atDoor);
                result.Check(!f.parent.Spawned && Invitations.StatCame == came && !Invitations.Reserves(f.figure)
                    && InviteMessageCount("LW_Invite_Fail_Quest", f) >= 1, "generation-time quest also vetoes the actual prepared door");
            }
            finally { RimWorld.QuestGen.QuestGen.quest = previous; }
        }

        private sealed class GuestIsolation : IDisposable
        {
            private const string PatchId = "urekd.livingworld.test.invite-known-pool";
            private readonly Harmony harmony;
            private readonly MethodInfo known;
            private readonly List<QueuedIncident> queue, priorQueue;
            private readonly HashSet<Pawn> worldBefore;

            internal GuestIsolation(Map map, bool nativeKnownPool, Pawn allowedWorldPawn = null)
            {
                Type mapType = HospitalityCompat.VisitorWorkerType.Assembly.GetType("Hospitality.Hospitality_MapComponent");
                MapComponent component = map.components.First(c => c.GetType() == mapType);
                var incidentQueue = (IncidentQueue)AccessTools.DeclaredField(mapType, "incidentQueue").GetValue(component);
                queue = (List<QueuedIncident>)QueueField.GetValue(incidentQueue);
                priorQueue = queue.ToList();
                if (!nativeKnownPool)
                {
                    worldBefore = new HashSet<Pawn>(Find.WorldPawns.AllPawnsAlive.Where(p => p != allowedWorldPawn));
                    known = AccessTools.Method("Hospitality.Utilities.SpawnGroupUtility:GetKnownPawns");
                    harmony = new Harmony(PatchId);
                    harmony.Patch(known, prefix: new HarmonyMethod(typeof(BridgeChecks), nameof(ArrNoKnownGuests)));
                }
                queue.Clear();
            }

            internal void CheckOwners()
            {
                if (worldBefore != null && worldBefore.Any(p => p.Spawned || !Find.WorldPawns.Contains(p)))
                    throw new InvalidOperationException("an unrelated world pawn changed owner during the guest fixture");
            }

            public void Dispose()
            {
                try
                {
                    if (harmony != null) harmony.Unpatch(known, HarmonyPatchType.Prefix, PatchId);
                }
                finally
                {
                    queue.Clear();
                    queue.AddRange(priorQueue);
                }
            }
        }

        private sealed class GuestPolicy : IDisposable
        {
            private readonly object component;
            private readonly FieldInfo ask, waitBeds, welcome;
            private readonly bool asked, waited, welcomed;

            internal GuestPolicy(Map map, bool askForSafety)
            {
                Type type = HospitalityCompat.VisitorWorkerType?.Assembly.GetType("Hospitality.Hospitality_MapComponent");
                component = map.components.FirstOrDefault(c => c.GetType() == type);
                if (component == null) return;
                ask = AccessTools.DeclaredField(type, "askForSafety");
                waitBeds = AccessTools.DeclaredField(type, "refuseGuestsUntilWeHaveBeds");
                welcome = AccessTools.DeclaredField(type, "guestsAreWelcome");
                asked = (bool)ask.GetValue(component);
                waited = (bool)waitBeds.GetValue(component);
                welcomed = (bool)welcome.GetValue(component);
                ask.SetValue(component, askForSafety);
                waitBeds.SetValue(component, false);
                welcome.SetValue(component, true);
            }

            internal bool Available => component != null;
            internal bool AskForSafety => Available && (bool)ask.GetValue(component);
            internal bool RefusedUntilBeds => Available && (bool)waitBeds.GetValue(component);

            public void Dispose()
            {
                if (!Available) return;
                ask.SetValue(component, asked);
                waitBeds.SetValue(component, waited);
                welcome.SetValue(component, welcomed);
            }
        }

        private static DiaOption[] GuestOptions(HashSet<Window> before, out Dialog_NodeTree window)
        {
            window = Find.WindowStack.Windows.OfType<Dialog_NodeTree>().SingleOrDefault(w => !before.Contains(w));
            return window != null && AccessTools.DeclaredField(typeof(Dialog_NodeTree), "curNode").GetValue(window) is DiaNode node
                ? node.options.ToArray() : Array.Empty<DiaOption>();
        }

        private static void ActivateGuestOption(DiaOption option) => AccessTools.DeclaredMethod(typeof(DiaOption), "Activate").Invoke(option, null);

        private static void InviteSubcase(InviteCaseResult result, string name, Action<InviteFixture> run, bool nativeKnownPool = false)
        {
            try
            {
                var fixture = new InviteFixture();
                GuestIsolation isolation = null;
                try
                {
                    if (HospitalityCompat.Active) isolation = new GuestIsolation(fixture.map, nativeKnownPool);
                    if (fixture.SetUp(result)) run(fixture);
                }
                finally
                {
                    try { isolation?.CheckOwners(); }
                    finally
                    {
                        try { fixture.Dispose(); }
                        finally { isolation?.Dispose(); }
                    }
                }
            }
            catch (Exception error) { result.Check(false, $"{name}: {error}"); }
        }

        private static void InviteHospitality(InviteCaseResult result)
        {
            IncidentDef def = IncidentDefOf.VisitorGroup;
            IncidentWorker worker = def.Worker;
            Log.Message($"{InviteTag}i-hosp worker={worker.GetType().AssemblyQualifiedName} adapter={HospitalityCompat.InvitationAdapterReady}");
            result.Check(worker.GetType() == HospitalityCompat.VisitorWorkerType && HospitalityCompat.InvitationAdapterReady,
                "local exact Hospitality worker and adapter are active");
            InviteSubcase(result, "native synchronous guest", f =>
            {
                using var policy = new GuestPolicy(f.map, askForSafety: false);
                if (!policy.Available) { result.Missing("native Hospitality map component"); return; }
                int dispatch = Invitations.StatDispatched;
                bool booked = Invitations.Invite(f.figure.id);
                result.Check(booked, "guest parent can book");
                InviteDepartureAttempt(result, f, dispatch);
                WorldParty bound = Invitations.LiveParty(Invitations.Current?.partyId ?? -1);
                bound?.Disband();
                InviteRealArrival(result, f);
            });
            InviteSubcase(result, "native known pool", f => InviteKnownPool(result, f), nativeKnownPool: true);
            InviteSubcase(result, "native guest init rollback", f => GuestTransferFailure(result, f, failParent: true));
            InviteSubcase(result, "native second guest teardown", f => GuestTransferFailure(result, f, failParent: false));
            InviteSubcase(result, "recovered native refresh", f => GuestRefreshFailure(result, f));
            InviteSubcase(result, "native registration changed", f => GuestRefreshChanged(result, f, replaceWorker: false));
            InviteSubcase(result, "worker changed during guest registration", f => GuestRefreshChanged(result, f, replaceWorker: true));
            InviteSubcase(result, "one-shot guest journal fault", f => GuestRefreshChanged(result, f, replaceWorker: false, failJournal: true));
            InviteSubcase(result, "guest restoration double fault", f => GuestRefreshChanged(result, f, replaceWorker: false, failRecovery: true));
            InviteSubcase(result, "disjoint Hospitality arrival", f => GuestNestedArrival(result, f));
            InviteSubcase(result, "native guest maker without transfer provenance", f => GuestUnprovenMaker(result, f));
            InviteSubcase(result, "committed producer removes group", f => GuestCommittedTeardown(result, f));

            foreach (string decision in new[] { "allow", "refuse", "refuse until beds", "don't ask again", "close", "withdraw" })
            {
                InviteSubcase(result, decision, f =>
                {
                    var before = new HashSet<Window>(Find.WindowStack.Windows);
                    using var policy = new GuestPolicy(f.map, askForSafety: true);
                    WorldParty party = f.DispatchFixture();
                    IncidentParms parms = party.deferredParms;
                    int came = Invitations.StatCame;
                    RunVisit(party);
                    DiaOption[] options = GuestOptions(before, out Dialog_NodeTree window);
                    result.Check(options.Length is 3 or 4 && HospitalityCompat.AwaitingDecision(party) && party.deferredParms == parms
                        && Invitations.StatCame == came, $"{decision}: native prompt retains party and exact incident before any visit");
                    if (window == null) return;
                    try
                    {
                        Matter prompt = Invitations.MatterAt(f.Now);
                        result.Check(prompt?.target.WorldObject == party && prompt.urgent && prompt.dueTick == -1,
                            $"{decision}: prompt matter targets same waiting party");
                        if (decision == "refuse until beds" && options.Length != 4)
                        {
                            result.Missing("fourth native bed-policy option");
                            return;
                        }
                        if (decision == "withdraw") result.Check(Invitations.Withdraw(Invitations.Current), "withdrawal while at native prompt");
                        if (decision == "close")
                        {
                            Action replay = options[0].action;
                            Find.WindowStack.TryRemove(window, doCloseSound: false);
                            replay();
                            result.Check(Invitations.StatCame == came && party.deferredParms == parms, "standalone close makes saved action inert");
                            RunVisit(party);
                            result.Check(party.phase == PartyPhase.Returning && party.deferredParms == null, "next live step turns closed prompt back once");
                            return;
                        }

                        DiaOption selected = decision switch
                        {
                            "refuse" => options[1],
                            "refuse until beds" => options[2],
                            "don't ask again" => options[^1],
                            _ => options[0],
                        };
                        Action replayed = selected.action;
                        int nativeCreates = 0, nativePlans = 0, nativeRevisits = 0;
                        using var observe = new InviteFaultProbe { map = f.map, faction = f.Faction, parms = parms };
                        observe.guestCreated = _ => nativeCreates++;
                        observe.guestPlan = (map, faction) => { if (map == f.map && faction == f.Faction) nativePlans++; };
                        observe.guestRevisit = (request, map) => { if (map == f.map && request == parms) nativeRevisits++; };
                        ObserveGuestActivity(observe);
                        ActivateGuestOption(selected);
                        bool refuses = decision is "refuse" or "refuse until beds";
                        if (refuses)
                        {
                            result.Check(party.phase == PartyPhase.Returning && party.deferredParms == null && Invitations.StatCame == came,
                                $"{decision}: native no-group refusal spends the choice and turns the party home");
                            result.Check(nativeRevisits == 1 && nativePlans == 1 && nativeCreates == 0,
                                $"{decision}: actual native revisit and scheduling calls occur once with the empty queue");
                            if (decision == "refuse until beds") result.Check(policy.RefusedUntilBeds, "native bed-policy side effect ran");
                        }
                        else if (decision == "withdraw")
                        {
                            result.Check(party.Destroyed && Invitations.StatCame == came && nativeCreates > 0 && nativePlans == 0
                                && f.map.lordManager.lords.Any(l => Bridge.ContextOf(l)?.partyId == party.ID
                                    && l.ownedPawns.Any(p => p.Spawned && p != f.parent)),
                                "withdrawn prompt executes ordinary native allow and leaves actual guests");
                        }
                        else result.Check(party.Destroyed && f.parent.Spawned && Invitations.StatCame == came + 1, $"{decision}: exact live parent and one reunion");
                        if (decision == "don't ask again") result.Check(!policy.AskForSafety, "native don't-ask policy ran after spawn");
                        if (!refuses)
                            result.Check(nativeCreates == 2 && nativeRevisits == 0 && nativePlans == 0,
                                $"{decision}: one native setup entry and one verified presentation replay, without scheduling");
                        int counted = Invitations.StatCame;
                        var calls = (nativeCreates, nativePlans, nativeRevisits);
                        bool asked = policy.AskForSafety, beds = policy.RefusedUntilBeds;
                        replayed();
                        result.Check(Invitations.StatCame == counted && calls == (nativeCreates, nativePlans, nativeRevisits)
                            && asked == policy.AskForSafety && beds == policy.RefusedUntilBeds,
                            $"{decision}: retained action changes neither guest creation, scheduling, policy nor the reunion count");
                    }
                    finally
                    {
                        if (Find.WindowStack.IsOpen(window)) Find.WindowStack.TryRemove(window, doCloseSound: false);
                    }
                });
            }
        }

        private static void InviteKnownPool(InviteCaseResult result, InviteFixture f)
        {
            Type utility = HospitalityCompat.VisitorWorkerType?.Assembly.GetType("Hospitality.Utilities.SpawnGroupUtility");
            if (utility == null) { result.Missing("native known guest pool"); return; }
            MethodInfo pool = AccessTools.DeclaredMethod(utility, "GetKnownPawns");
            MethodInfo valid = AccessTools.DeclaredMethod(utility, "ValidGuest");
            Pawn other = f.FreshParent();
            var parms = new IncidentParms { target = f.map, faction = f.Faction };
            bool IsValid(Pawn pawn) => (bool)valid.Invoke(null, new object[] { pawn, f.Faction });
            IEnumerable<Pawn> Enumerate() => (IEnumerable<Pawn>)pool.Invoke(null, new object[] { parms });
            bool eligible = IsValid(f.parent) && IsValid(other);
            result.Check(eligible, "both known pawns pass actual native eligibility");
            Invitation record = f.Seed();
            var reserved = new HashSet<Pawn>(Enumerate());
            result.Check(!reserved.Contains(f.parent) && reserved.Contains(other), "actual native enumeration filters only booked parent");
            Invitations.Withdraw(record);
            var released = new HashSet<Pawn>(Enumerate());
            result.Check(released.Contains(f.parent) && released.Contains(other), "withdrawal restores both native candidates");
        }

        private static void GuestTransferFailure(InviteCaseResult result, InviteFixture f, bool failParent)
        {
            using var policy = new GuestPolicy(f.map, askForSafety: false);
            if (!policy.Available) { result.Missing("native Hospitality map component for fault"); return; }
            WorldParty party = f.DispatchFixture();
            int deadline = f.comp.inviteCooldowns[f.parent.thingIDNumber];
            int came = Invitations.StatCame, lords = Bridge.StatVisitLords;
            MethodInfo initializer = AccessTools.DeclaredMethod(HospitalityCompat.VisitorWorkerType, "InitializePawnForLord");
            using var probe = new InviteFaultProbe { parent = f.parent, map = f.map, faction = f.Faction };
            var initialized = new List<Pawn>();
            int faultHits = 0;
            probe.guestInitialized = (pawn, lord) =>
            {
                initialized.Add(pawn);
                if (faultHits != 0 || (failParent ? pawn != f.parent : pawn == f.parent)) return;
                faultHits++;
                throw new InvalidOperationException("LW invite test native initialization fault");
            };
            probe.Patch(initializer, nameof(InviteObserveGuestInit));
            probe.Patch(AccessTools.DeclaredMethod(typeof(Log), nameof(Log.Error), new[] { typeof(string) }), nameof(InviteSilenceFault), prefix: true);
            RunVisit(party);
            result.Check(faultHits == 1 && initialized.Count > 0 && probe.mutedFaults == 1, "actual native slot initializer reached the fault and its reporting site");
            result.Check(Invitations.StatCame == came && Find.WorldPawns.Contains(f.parent) && !f.parent.Spawned
                && f.parent.GetLord() == null && f.comp.inviteCooldowns[f.parent.thingIDNumber] == deadline,
                "pre-commit native initializer fault preserves booked parent's original ownership and spent deadline");
            if (failParent)
                result.Check(Bridge.StatVisitLords == lords + 1 && initialized.Distinct().Count() == initialized.Count
                    && InviteMessage("LW_Invite_Fail_Error", f.parent),
                    "restored guest and each surviving slot initialized once, with recovered Error");
            else
                result.Check(Bridge.StatVisitLords == lords && party.Destroyed && Invitations.Current == null
                    && KinLetter(f.parent, f.child) == null, "native catch owned teardown without visitor or family accounting");
        }

        private static void GuestRefreshFailure(InviteCaseResult result, InviteFixture f)
        {
            using var policy = new GuestPolicy(f.map, askForSafety: false);
            if (!policy.Available) { result.Missing("native refresh target"); return; }
            Type mapType = HospitalityCompat.VisitorWorkerType.Assembly.GetType("Hospitality.Hospitality_MapComponent");
            using var probe = new InviteFaultProbe { map = f.map, faction = f.Faction };
            int hits = 0;
            probe.refreshFinished = _ =>
            {
                if (Bridge.CurrentVisit == null || hits != 0) return;
                hits++;
                throw new InvalidOperationException("LW invite test native refresh fault");
            };
            probe.Patch(AccessTools.DeclaredMethod(mapType, "RefreshGuestListTotal"), nameof(InviteObserveGuestRefresh));
            probe.Patch(AccessTools.DeclaredMethod(typeof(Log), nameof(Log.Error), new[] { typeof(string) }), nameof(InviteSilenceFault), prefix: true);
            WorldParty party = f.DispatchFixture();
            int came = Invitations.StatCame;
            RunVisit(party);
            result.Check(hits == 1 && probe.mutedFaults == 1 && f.parent.Spawned && f.parent.GetLord() != null && Invitations.StatCame == came + 1,
                "native refresh fault recovered a registered visit before seal");
        }

        private static void ObserveGuestActivity(InviteFaultProbe probe)
        {
            Type type = HospitalityCompat.VisitorWorkerType;
            probe.Patch(AccessTools.DeclaredMethod(type, "CreateLord"), nameof(InviteObserveGuestCreate));
            probe.Patch(AccessTools.DeclaredMethod(type, "MaybeRevisit"), nameof(InviteObserveGuestRevisit), prefix: true);
            probe.Patch(AccessTools.Method("Hospitality.Utilities.GenericUtility:PlanNewVisit"), nameof(InviteObserveGuestPlan), prefix: true);
        }

        private static void GuestRefreshChanged(InviteCaseResult result, InviteFixture f, bool replaceWorker, bool failRecovery = false, bool failJournal = false)
        {
            using var policy = new GuestPolicy(f.map, askForSafety: false);
            WorldParty party = f.DispatchFixture();
            IncidentDef def = party.deferredDef;
            IncidentWorker original = def.Worker;
            var workerField = AccessTools.DeclaredField(typeof(IncidentDef), "workerInt");
            Type mapType = original.GetType().Assembly.GetType("Hospitality.Hospitality_MapComponent");
            Type compType = original.GetType().Assembly.GetType("Hospitality.CompGuest");
            FieldInfo shoppingField = AccessTools.DeclaredField(compType, "shoppingArea_int");
            FieldInfo guestLordField = AccessTools.DeclaredField(compType, "lord");
            using var probe = new InviteFaultProbe { parent = f.parent, map = f.map, parms = party.deferredParms, faction = f.Faction };
            int hit = 0, planned = 0, letters = 0, recoveryFault = 0, arrived = Bridge.StatVisitsArrived, came = Invitations.StatCame;
            int deadline = f.comp.inviteCooldowns[f.parent.thingIDNumber];
            Need_Food food = f.parent.needs?.food;
            float originalFood = food?.CurLevel ?? -1f;
            Pawn_WorkSettings originalWork = f.parent.workSettings;
            bool originalTrade = f.parent.mindState.wantsToTradeWithColony;
            int journalAttempts = 0;
            if (failJournal && food == null) { result.Missing("booked parent's original food need"); return; }
            Pawn changed = null, restored = null;
            Area changedTo = null;
            Lord originalLord = null;
            probe.refreshFinished = component =>
            {
                VisitExecution visit = Bridge.CurrentVisit;
                if (visit?.party != party || visit.transfer == null || hit != 0) return;
                Pawn other = visit.roster.FirstOrDefault(p => p != f.parent);
                ThingComp guest = other?.AllComps.FirstOrDefault(c => c.GetType() == compType);
                if (guest == null) return;
                hit++;
                changed = other;
                restored = visit.transfer.displaced;
                originalLord = visit.lord;
                if (replaceWorker)
                {
                    var replacement = (IncidentWorker)Activator.CreateInstance(original.GetType());
                    replacement.def = def;
                    workerField.SetValue(def, replacement);
                }
                else
                {
                    changedTo = shoppingField.GetValue(guest) == f.map.areaManager.Home ? null : f.map.areaManager.Home;
                    shoppingField.SetValue(guest, changedTo);
                    if (failJournal) f.parent.workSettings = new Pawn_WorkSettings(f.parent);
                }
            };
            probe.guestPlan = (target, faction) => { if (target == f.map && faction == f.Faction) planned++; };
            probe.letterReceived = letter =>
            {
                if (restored != null && TargetsPawn(letter, restored) && TargetsPawn(letter, changed) && !TargetsPawn(letter, f.parent)) letters++;
            };
            probe.Patch(AccessTools.DeclaredMethod(mapType, "RefreshGuestListTotal"), nameof(InviteObserveGuestRefresh));
            if (failRecovery)
            {
                probe.guestInitialized = (pawn, _) =>
                {
                    if (hit != 1 || restored != pawn) return;
                    recoveryFault++;
                    throw new InvalidOperationException("LW invite test native restored guest initializer fault");
                };
                probe.Patch(AccessTools.DeclaredMethod(original.GetType(), "InitializePawnForLord"), nameof(InviteObserveGuestInit));
            }
            if (failJournal)
            {
                probe.needChanging = need =>
                {
                    if (need != food || hit != 1 || Bridge.CurrentVisit?.transfer?.rollingBack != true) return;
                    if (++journalAttempts == 1) throw new InvalidOperationException("LW invite test native guest journal need fault");
                };
                probe.Patch(AccessTools.DeclaredPropertySetter(typeof(Need), nameof(Need.CurLevel)), nameof(InviteObserveNeedChange), prefix: true);
            }
            ObserveCoreHooks(probe, letter: true, errors: failRecovery || failJournal);
            ObserveGuestActivity(probe);
            try { RunVisit(party); }
            finally { workerField.SetValue(def, original); }
            object mapComp = f.map.components.First(c => c.GetType() == mapType);
            var guests = (HashSet<Pawn>)AccessTools.DeclaredProperty(mapType, "PresentGuests").GetValue(mapComp);
            if (failRecovery)
            {
                result.Check(hit == 1 && recoveryFault == 1 && probe.mutedFaults == 1 && letters == 0 && planned == 1
                    && party.phase == PartyPhase.Returning && Bridge.StatVisitsArrived == arrived && Invitations.StatCame == came
                    && restored is { Spawned: false } && changed is { Spawned: false } && Find.WorldPawns.Contains(f.parent)
                    && !guests.Contains(restored) && !guests.Contains(changed), "second fault retires exact guests before one LW replan and turnback");
                return;
            }
            ThingComp restoredComp = restored?.AllComps.FirstOrDefault(c => c.GetType() == compType);
            ThingComp changedComp = changed?.AllComps.FirstOrDefault(c => c.GetType() == compType);
            result.Check(hit == 1 && letters == 1 && planned == 0 && party.Destroyed && Bridge.StatVisitsArrived == arrived + 1,
                "real refresh mutation keeps one native letter, one visit and zero scheduling attempts");
            result.Check(restored?.lord == originalLord && originalLord != null && changed?.lord == originalLord && restoredComp != null
                && guestLordField.GetValue(restoredComp) == originalLord && guests.Contains(restored) && guests.Contains(changed) && !guests.Contains(f.parent)
                && Bridge.ContextOf(originalLord)?.partyId == party.ID,
                "restored stand-in is initialized and registered in the original live source context");
            if (!replaceWorker)
                result.Check(changedComp != null && shoppingField.GetValue(changedComp) == changedTo && InviteMessageCount("LW_Invite_Fail_Group", f) == 1,
                    "ordinary recovery preserves the unrelated guest's changed preference and reports failed transfer attribution");
            else
                result.Check(InviteMessageCount("LW_Invite_Fail_Group", f) == 0, "same-type replacement ends the booking silently");
            result.Check(Invitations.StatCame == came && Invitations.Current == null && Find.WorldPawns.Contains(f.parent)
                && f.comp.inviteCooldowns[f.parent.thingIDNumber] == deadline, "live ordinary fallback preserves the booking's spent cooldown and world parent");
            if (failJournal)
                result.Check(journalAttempts == 2 && probe.mutedFaults == 1 && f.parent.needs.food == food && food.CurLevel == originalFood
                    && f.parent.workSettings == originalWork && f.parent.mindState.wantsToTradeWithColony == originalTrade,
                    "one-shot need failure retries the journal through work and trade restoration before releasing the parent");
        }

        private static void GuestUnprovenMaker(InviteCaseResult result, InviteFixture f)
        {
            using var policy = new GuestPolicy(f.map, askForSafety: false);
            WorldParty party = f.DispatchFixture();
            int arrived = Bridge.StatVisitsArrived, came = Invitations.StatCame, lordCount = Bridge.StatVisitLords;
            int planned = 0, letters = 0, creates = 0;
            using var probe = new InviteFaultProbe { parms = party.deferredParms, map = f.map, faction = f.Faction, loseGuestMaker = true };
            probe.guestCreated = _ => creates++;
            probe.guestPlan = (target, faction) => { if (target == f.map && faction == f.Faction) planned++; };
            probe.letterReceived = letter =>
            {
                if (letter.def == LetterDefOf.PositiveEvent && !TargetsPawn(letter, f.parent)
                    && letter.lookTargets?.targets?.Any(t => t.Thing is Pawn p && p.Spawned && p.Map == f.map && p.Faction == f.Faction) == true)
                    letters++;
            };
            probe.Patch(AccessTools.DeclaredMethod(typeof(HospitalityCompat), "MakeGuestLordAtNativeSite"), nameof(InviteUnprovenGuestMaker), prefix: true);
            ObserveCoreHooks(probe, letter: true);
            ObserveGuestActivity(probe);
            RunVisit(party);
            result.Check(probe.unprovenGuestMakes == 1 && creates == 1 && letters == 1 && planned == 0 && party.Destroyed,
                "missing maker provenance preserves native presentation and forbids a second visit");
            result.Check(Bridge.StatVisitsArrived == arrived + 1 && Bridge.StatVisitLords == lordCount + 1
                && f.comp.contexts.Any(c => c.partyId == party.ID && c.originId == f.town.Settlement.ID)
                && Invitations.StatCame == came && InviteMessageCount("LW_Invite_Fail_Group", f) == 1 && Find.WorldPawns.Contains(f.parent),
                "surviving ordinary guests keep their exact party/source without authorizing an invited transfer");
        }

        private static void GuestNestedArrival(InviteCaseResult result, InviteFixture f)
        {
            using var policy = new GuestPolicy(f.map, askForSafety: false);
            WorldParty invited = f.DispatchFixture();
            WorldParty ordinary = WorldParty.Launch(LWPartyDefOf.LW_Visitors, f.Faction, f.town.Settlement, f.map.Parent);
            ordinary.Tile = f.map.Tile;
            ordinary.deferredDef = invited.deferredDef;
            var parms = new IncidentParms { target = f.map, faction = f.Faction, points = 160, pawnCount = 2 };
            ordinary.deferredParms = parms;
            int arrived = Bridge.StatVisitsArrived, lords = Bridge.StatVisitLords, hit = 0;
            IncidentContext ordinaryContext = null;
            using var probe = new InviteFaultProbe { parent = f.parent, map = f.map };
            probe.parentAdded = _ =>
            {
                if (hit++ != 0) return;
                RunVisit(ordinary);
                ordinaryContext = f.comp.contexts.SingleOrDefault(c => c.partyId == ordinary.ID);
                result.Check(ordinary.Destroyed && ordinary.deferredParms == null && ordinaryContext?.originId == f.town.Settlement.ID
                    && !WorldParty.All.Any(p => p.deferredParms == parms) && Bridge.CurrentVisit?.party == invited,
                    "nested ordinary Hospitality delivery creates its own lord/context and never redispatches the consumed request");
            };
            probe.Patch(AccessTools.DeclaredMethod(typeof(Lord), nameof(Lord.AddPawn)), nameof(InviteObserveParentAdd));
            RunVisit(invited);
            result.Check(hit == 1 && invited.Destroyed && ordinaryContext != null && ordinaryContext.partyId != invited.ID
                && Bridge.ContextOf(f.parent.lord)?.partyId == invited.ID && Bridge.StatVisitsArrived == arrived + 2
                && Bridge.StatVisitLords == lords + 2 && !Bridge.PendingVisitOrigin.TryGetValue(parms, out _),
                "both extant Hospitality lords and their exact arrivals are accounted independently");
        }

        private static void GuestCommittedTeardown(InviteCaseResult result, InviteFixture f, bool save = false)
        {
            using var policy = new GuestPolicy(f.map, askForSafety: false);
            if (!policy.Available) { result.Missing("native presentation target"); return; }
            WorldParty party = f.DispatchFixture();
            Invitation inv = Invitations.Current;
            inv.dispatchedTick -= 120;
            inv.createdTick -= 120;
            inv.expiresTick -= 120;
            f.comp.inviteCooldowns[f.parent.thingIDNumber] -= 120;
            int came = Invitations.StatCame, ended = Invitations.StatEnded, returned = Bridge.StatReturns, hits = 0;
            using var probe = new InviteFaultProbe { map = f.map, parent = f.parent };
            probe.letterReceived = letter =>
            {
                if (hits != 0 || Invitations.StatCame != came + 1 || !TargetsPawn(letter, f.parent)) return;
                Lord lord = f.parent.GetLord();
                if (lord == null) return;
                hits++;
                ArrArriveMethod.Invoke(party, null);
                foreach (Pawn pawn in lord.ownedPawns.ToArray())
                {
                    lord.RemovePawn(pawn);
                    pawn.DeSpawn();
                    if (pawn != f.parent) pawn.DestroyOrPassToWorld();
                }
                f.map.lordManager.RemoveLord(lord);
            };
            probe.Patch(AccessTools.DeclaredMethod(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
                new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) }), nameof(InviteObserveLetter));
            RunVisit(party);
            result.Check(hits == 1 && party.Destroyed && Invitations.Current == null && Invitations.StatCame == came + 1
                && Invitations.StatEnded == ended && Bridge.StatReturns == returned, "late native removal cannot refund or fabricate a return");
            result.Check(Find.WorldPawns.Contains(f.parent) && !f.parent.Spawned && f.parent.GetLord() == null
                && f.figure.status == FigureStatus.Active && f.figure.visits == 1
                && f.comp.inviteCooldowns[f.parent.thingIDNumber] == f.Now + Invitations.CooldownDays * GenDate.TicksPerDay,
                "late teardown retains completed history and reconciles actual parent ownership");
            result.Check(KinLetter(f.parent, f.child) != null && HasFamilyMemory(f.child, f.parent),
                "native and kin presentation retain original targets after late teardown");
            if (save && hits == 1 && Find.WorldPawns.Contains(f.parent) && Invitations.Current == null)
            {
                savedGuestCompletedFigure = f.figure.id;
                savedGuestCompletedPawn = f.parent.thingIDNumber;
                savedGuestCompletedChild = f.child.thingIDNumber;
                savedGuestCompletedCooldown = f.comp.inviteCooldowns.GetValueOrDefault(savedGuestCompletedPawn);
                RememberReloadFixture(f, savedGuestPawns, savedGuestLords);
                f.keep = true;
            }
        }

        private static void GuestBeforeSave()
        {
            if (savedGuestParty >= 0 || Neighbourhood.Home == null) return;
            InviteSubcase(guestEvidence, "native completed teardown before save", fixture => GuestCommittedTeardown(guestEvidence, fixture, save: true));
            InviteSubcase(guestEvidence, "native prompt before save", fixture =>
            {
                var before = new HashSet<Window>(Find.WindowStack.Windows);
                using var policy = new GuestPolicy(fixture.map, askForSafety: true);
                WorldParty party = fixture.DispatchFixture();
                IncidentParms parms = party.deferredParms;
                RunVisit(party);
                DiaOption[] options = GuestOptions(before, out Dialog_NodeTree window);
                savedNativePrompt = window != null && options.Length is 3 or 4 && HospitalityCompat.AwaitingDecision(party)
                    && party.deferredParms == parms && party.Spawned;
                guestEvidence.Check(savedNativePrompt, "real native prompt was waiting before the save");
                if (savedNativePrompt) oldGuestOption = options[0].action;
                else
                {
                    if (window != null) Find.WindowStack.TryRemove(window, doCloseSound: false);
                    if (party.Spawned) party.Disband();
                    party = fixture.DispatchFixture();
                }
                savedGuestParty = party.ID;
                savedGuestFigure = fixture.figure.id;
                savedGuestWorldPawn = fixture.parent.thingIDNumber;
                savedGuestChild = fixture.child.thingIDNumber;
                RememberReloadFixture(fixture, savedGuestPawns, savedGuestLords);
                fixture.keep = true;
                Log.Message($"{InviteTag}i-hosp before save party={savedGuestParty} prompt={savedNativePrompt}");
            });
        }

        private static void GuestAfterReload()
        {
            InviteCase("i-hosp", result =>
            {
                result.assertions += guestEvidence.assertions;
                result.errors.AddRange(guestEvidence.errors);
                result.missing.AddRange(guestEvidence.missing);
                WorldParty party = Invitations.LiveParty(savedGuestParty);
                Figure figure = Invitations.LiveFigure(savedGuestFigure);
                var knownBefore = new HashSet<int>(PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Select(p => p.thingIDNumber));
                Dialog_NodeTree prompt = null;
                GuestIsolation isolation = null;
                try
                {
                    Figure completed = Figures.ById(savedGuestCompletedFigure);
                    Pawn completedPawn = completed?.pawn;
                    Pawn completedChild = Invitations.SpawnedChild(savedGuestCompletedChild, out _);
                    result.Check(completedPawn?.thingIDNumber == savedGuestCompletedPawn && completed.visits == 1
                        && completed.status == FigureStatus.Active && !completedPawn.Spawned && completedPawn.GetLord() == null
                        && Find.WorldPawns.Contains(completedPawn), "late teardown reload retains the completed visit and exact world owner");
                    result.Check(AidComp.inviteCooldowns.GetValueOrDefault(savedGuestCompletedPawn) == savedGuestCompletedCooldown && savedGuestCompletedCooldown > 0,
                        "late teardown reload retains the renewed cooldown");
                    result.Check(completedPawn != null && completedChild != null && HasFamilyMemory(completedChild, completedPawn)
                        && KinLetter(completedPawn, completedChild) != null
                        && Find.LetterStack.LettersListForReading.Any(l => TargetsPawn(l, completedPawn) && l != KinLetter(completedPawn, completedChild)),
                        "late teardown reload retains actual family memory and original native and kin targets");
                    if (party?.deferredParms?.target is not Map map || figure?.pawn?.thingIDNumber != savedGuestWorldPawn)
                    {
                        result.Missing("saved exact guest party, incident and parent");
                        return;
                    }
                    var before = new HashSet<Window>(Find.WindowStack.Windows);
                    using var policy = new GuestPolicy(map, askForSafety: true);
                    isolation = new GuestIsolation(map, nativeKnownPool: false, allowedWorldPawn: figure.pawn);
                    using var fresh = FreshUnrelatedLease();
                    result.Check(Invitations.Current?.partyId == party.ID && Invitations.Current.expectedWorker == party.deferredDef.Worker
                        && !HospitalityCompat.AwaitingDecision(party), "paused guest reload retains original leg without a stale token");
                    int came = Invitations.StatCame;
                    oldGuestOption?.Invoke();
                    result.Check(Invitations.StatCame == came && party.deferredParms != null, "old game option never executes saved action");
                    RunVisit(party);
                    DiaOption[] freshOptions = GuestOptions(before, out prompt);
                    result.Check(savedNativePrompt && prompt != null && freshOptions.Length is 3 or 4 && HospitalityCompat.AwaitingDecision(party),
                        "normal arrival reopens the actual saved waiting prompt once");
                    if (prompt != null && freshOptions.Length > 0)
                    {
                        ActivateGuestOption(freshOptions[0]);
                        result.Check(figure.pawn.Spawned && party.Destroyed && Invitations.StatCame == came + 1,
                            "selected fresh native option after reload owns one reunion");
                    }
                    isolation.CheckOwners();
                }
                finally
                {
                    if (prompt != null && Find.WindowStack.IsOpen(prompt)) Find.WindowStack.TryRemove(prompt, doCloseSound: false);
                    try
                    {
                        RememberCreatedPawns(knownBefore, savedGuestPawns);
                        ClearReloadedInvite(party, savedGuestPawns, savedGuestLords, savedGuestParty,
                            savedGuestChild, savedGuestWorldPawn, savedGuestCompletedPawn);
                    }
                    finally
                    {
                        isolation?.Dispose();
                        oldGuestOption = null;
                    }
                }
            });
        }

        private static void InviteBeforeSave()
        {
            if (savedInviteParty >= 0) return;
            var result = new InviteCaseResult();
            try { PrepareInviteSave(result); }
            catch (Exception error) { result.Check(false, $"i14 pre-save fixture: {error}"); }
            saveInviteErrors.AddRange(result.errors.Concat(result.missing));
        }

        private static void PrepareInviteSave(InviteCaseResult result)
        {
            using var fixture = new InviteFixture();
            if (!fixture.SetUp(result) || !WithSecondHome(fixture, result, moveChild: true)) return;
            savedPrimaryHome = fixture.map.Parent.ID;
            savedVisitHome = fixture.secondParent.ID;
            savedFixtureTown = fixture.createdTowns.SingleOrDefault()?.Settlement.ID ?? -1;
            WorldParty completed = fixture.DispatchFixture(destination: fixture.secondHome);
            Pawn completedParent = fixture.parent;
            string completedDetails;
            using (var probe = new InviteFaultProbe
            {
                parms = completed.deferredParms,
                observeCoreReplacement = true,
                rosterCreated = MakeFirstVisitorOldest
            })
            {
                ObserveCoreHooks(probe, roster: true);
                RunVisit(completed);
                completedDetails = CoreReplacementDetails(probe);
            }
            savedCompletedParent = completedParent.thingIDNumber;
            savedCompletedChild = fixture.child.thingIDNumber;
            savedCompletedLord = completedParent.GetLord()?.loadID ?? -1;
            Letter kin = KinLetter(completedParent, fixture.child);
            CheckArrival(result, fixture, kin != null && savedCompletedLord >= 0 && completedParent.Spawned && completedParent.Map == fixture.secondHome,
                $"separate pre-save visit has a live parent and kin letter ({completedDetails})");
            if (kin != null) Find.LetterStack.RemoveLetter(kin);
            result.Check(Find.LetterStack.LettersListForReading.Any(l => CoreVisitLetter(l) && TargetsPawn(l, completedParent)),
                "original native active letter targets completed parent");
            if (fixture.child.Spawned && fixture.child.Map == fixture.secondHome)
            {
                fixture.child.DeSpawn();
                GenSpawn.Spawn(fixture.child, fixture.childCell, fixture.map);
            }
            fixture.parent = fixture.FreshParent();
            fixture.figure = Figures.Register(fixture.parent, FigureRole.Kin, fixture.town.Settlement);
            if (fixture.figure == null)
            {
                result.Missing("registered Kin for the open pre-save invitation");
                return;
            }
            fixture.figure.kinOfId = fixture.child.thingIDNumber;
            fixture.child.relations.AddDirectRelation(PawnRelationDefOf.Parent, fixture.parent);
            WorldParty party = fixture.DispatchFixture(false, fixture.map);
            savedInviteRecord = Invitations.Current;
            savedInviteParty = party.ID;
            savedInviteFigure = fixture.figure.id;
            savedInvitePawn = fixture.parent.thingIDNumber;
            savedInviteDeadline = fixture.comp.inviteCooldowns[savedInvitePawn];
            RememberReloadFixture(fixture, savedCorePawns, savedCoreLords);
            fixture.keep = true;
            Log.Message($"{InviteTag}i14 before save primary={savedPrimaryHome} second={savedVisitHome} openParty={savedInviteParty} completedLord={savedCompletedLord}");
        }

        private static void InviteAfterReload()
        {
            InviteCase("i14", result =>
            {
                foreach (string error in saveInviteErrors) result.Check(false, error);
                if (savedInviteParty < 0 && saveInviteErrors.Count > 0) return;
                WorldParty party = WorldParty.All.FirstOrDefault(p => p.ID == savedInviteParty);
                Figure figure = Figures.ById(savedInviteFigure);
                Map primary = Find.Maps.FirstOrDefault(m => m.Parent?.ID == savedPrimaryHome);
                Map second = Find.Maps.FirstOrDefault(m => m.Parent?.ID == savedVisitHome);
                bool figures = LivingWorldMod.Settings.figures, parties = LivingWorldMod.Settings.worldParties, holds = LivingWorldMod.Settings.arrivalHolds, visits = LivingWorldMod.Settings.npcVisitors;
                var before = new HashSet<int>(PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Select(p => p.thingIDNumber));
                try
                {
                    if (party?.deferredParms == null || figure?.pawn?.thingIDNumber != savedInvitePawn || primary == null || second == null)
                    {
                        result.Missing($"independently saved party #{savedInviteParty}, parent #{savedInvitePawn} and both homes #{savedPrimaryHome}/#{savedVisitHome}");
                        return;
                    }
                    Pawn completed = PawnsFinder.All_AliveOrDead.Find(p => p.thingIDNumber == savedCompletedParent);
                    Pawn child = primary.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.thingIDNumber == savedCompletedChild);
                    Invitation inv = Invitations.Current;
                    Invitation expected = savedInviteRecord;
                    result.Check(inv?.partyId == savedInviteParty && inv.figureId == savedInviteFigure && inv.state == InviteState.Dispatched
                        && inv.createdTick == expected.createdTick && inv.expiresTick == expected.expiresTick && inv.dispatchedTick == expected.dispatchedTick
                        && inv.townId == expected.townId && inv.factionId == expected.factionId && inv.childId == expected.childId && inv.mapParentId == expected.mapParentId
                        && inv.parentName == expected.parentName && inv.childName == expected.childName && inv.townName == expected.townName
                        && inv.expectedWorker == party.deferredDef.Worker && inv.worker == expected.worker, "paused reload restored all booking fields and live worker");
                    result.Check(LivingWorldComponent.Instance.inviteCooldowns.TryGetValue(savedInvitePawn, out int due) && due == savedInviteDeadline,
                        "departure cooldown survives reload");
                    result.Check(figure.pawn.lord == null && Find.WorldPawns.Contains(figure.pawn)
                        && Invitations.Reserves(figure) && Invitations.ReservesPawn(figure.pawn), "paused reload preserves the active exact reservation and vanilla owner");
                    result.Check(completed?.Map == second && completed.GetLord()?.loadID == savedCompletedLord
                        && Find.LetterStack.LettersListForReading.Any(l => CoreVisitLetter(l) && TargetsPawn(l, completed)), "native letter and original secondary-home lord survived");
                    result.Check(child != null && completed != null && Find.Archive.ArchivablesListForReading.Any(a => a is Letter
                        && TargetsPawn(a, completed) && TargetsPawn(a, child)), "archived kin letter retained the two original pawn targets");
                    using var lease = FreshUnrelatedLease();
                    LivingWorldMod.Settings.figures = LivingWorldMod.Settings.worldParties = true;
                    LivingWorldMod.Settings.npcVisitors = false;
                    LivingWorldMod.Settings.arrivalHolds = false;
                    if (party.deferredParms.target != primary) result.Check(false, "loaded incident points at primary destination");
                    party.Tile = primary.Tile;
                    int came = Invitations.StatCame;
                    RunVisit(party);
                    result.Check(party.deferredParms == null && figure.pawn.Map == primary && Invitations.StatCame == came + 1
                        && child != null && KinLetter(figure.pawn, child) != null, "real reloaded arrival used the retained incident once");
                    InviteNodeRoundTrip(expected, result);
                }
                finally
                {
                    LivingWorldMod.Settings.figures = figures;
                    LivingWorldMod.Settings.worldParties = parties;
                    LivingWorldMod.Settings.npcVisitors = visits;
                    LivingWorldMod.Settings.arrivalHolds = holds;
                    RememberCreatedPawns(before, savedCorePawns);
                    ClearReloadedInvite(party, savedCorePawns, savedCoreLords, savedInviteParty,
                        savedCompletedChild, savedInvitePawn, savedCompletedParent);
                    if (second != null)
                    {
                        MapParent mapParent = second.Parent;
                        if (primary != null) Current.Game.CurrentMap = primary;
                        if (Find.Maps.Contains(second)) Current.Game.DeinitAndRemoveMap(second, notifyPlayer: false);
                        if (mapParent.Spawned) mapParent.Destroy();
                    }
                    if (savedFixtureTown >= 0 && Invitations.LiveTown(savedFixtureTown)?.Settlement is { Spawned: true } testTown)
                    {
                        testTown.Destroy();
                        LivingWorldComponent.Instance.RebuildIndexes(seedMissing: false);
                    }
                }
            });
        }

        private static void InviteNodeRoundTrip(Invitation sample, InviteCaseResult result)
        {
            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lw-invite-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                var pending = new Invitation { figureId = sample.figureId, childId = sample.childId, townId = sample.townId,
                    factionId = sample.factionId, createdTick = sample.createdTick, expiresTick = sample.expiresTick };
                Scribe.saver.InitSaving(file, "Block");
                try { Scribe_Deep.Look(ref pending, "invite"); }
                finally { Scribe.saver.FinalizeSaving(); }
                Invitation Read()
                {
                    Invitation loaded = null;
                    Scribe.loader.InitLoading(file);
                    try { Scribe_Deep.Look(ref loaded, "invite"); }
                    finally { Scribe.loader.FinalizeLoading(); }
                    return loaded;
                }
                Invitation record = Read();
                result.Check(record?.state == InviteState.Pending && record.partyId == -1 && record.expectedWorker == null
                    && record.expiresTick == pending.expiresTick, "standalone pending node keeps exact shape");
                System.IO.File.WriteAllText(file, "<Block><invite><state>1</state><worker>255</worker></invite></Block>");
                Invitation malformed = Read();
                result.Check((byte)malformed.state == byte.MaxValue, "numeric enum names do not load as valid invite states");
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                Invitation old = comp.invitation;
                Dictionary<int, int> cooldowns = comp.inviteCooldowns;
                int due = Invitations.Now + GenDate.TicksPerDay;
                try
                {
                    foreach (Invitation bad in new[] { malformed, new Invitation
                        { figureId = -1, childId = sample.childId, townId = sample.townId, factionId = sample.factionId,
                            createdTick = sample.createdTick, expiresTick = sample.expiresTick } })
                    {
                        comp.invitation = bad;
                        comp.inviteCooldowns = new Dictionary<int, int> { [-1] = due, [savedInvitePawn] = due, [savedCompletedParent] = 0 };
                        Invitations.Normalize(comp);
                        result.Check(Invitations.Current == null && comp.inviteCooldowns.Count == 1
                            && comp.inviteCooldowns.GetValueOrDefault(savedInvitePawn) == due && !Invitations.ReservesPawn(Figures.ById(savedInviteFigure)?.pawn),
                            "production normalization rejects invalid identity/state while retaining the valid spent deadline");
                    }
                    System.IO.File.WriteAllText(file, "<Block/>");
                    comp.invitation = Read();
                    Invitations.Normalize(comp);
                    result.Check(Invitations.Current == null && comp.inviteCooldowns.GetValueOrDefault(savedInvitePawn) == due,
                        "old save without the invitation key stays empty and keeps valid cooldowns");
                }
                finally
                {
                    comp.invitation = old;
                    comp.inviteCooldowns = cooldowns;
                }
            }
            finally { System.IO.File.Delete(file); }
        }

        private static void RememberCreatedPawns(HashSet<int> before, HashSet<int> owned)
        {
            foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
                if (!before.Contains(pawn.thingIDNumber)) owned.Add(pawn.thingIDNumber);
        }

        private static void RememberReloadFixture(InviteFixture fixture, HashSet<int> pawns, HashSet<(int map, int lord)> lords)
        {
            RememberCreatedPawns(new HashSet<int>(fixture.beforePawns.Select(p => p.thingIDNumber)), pawns);
            foreach (Map map in Find.Maps)
                foreach (Lord lord in map.lordManager.lords)
                    if (!fixture.beforeLords.Contains(lord)) lords.Add((map.Parent.ID, lord.loadID));
        }

        private static void ClearReloadedInvite(WorldParty party, HashSet<int> ownedPawns, HashSet<(int map, int lord)> ownedLords,
            int partyId, int childId, params int[] parentIds)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (party?.Spawned == true) party.Disband();
            Pawn[] pawns = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Where(p => ownedPawns.Contains(p.thingIDNumber)).ToArray();
            Pawn[] parents = pawns.Where(p => parentIds.Contains(p.thingIDNumber)).ToArray();
            Pawn child = Invitations.KnownChild(childId);
            if (parentIds.Contains(Invitations.LiveFigure(comp.invitation?.figureId ?? -1)?.pawn?.thingIDNumber ?? -1)) comp.invitation = null;
            foreach (int id in parentIds) comp.inviteCooldowns.Remove(id);
            foreach (Letter letter in Find.LetterStack.LettersListForReading.Where(l => parents.Any(p => TargetsPawn(l, p))).ToArray())
                Find.LetterStack.RemoveLetter(letter);
            foreach (IArchivable entry in Find.Archive.ArchivablesListForReading.Where(a => parents.Any(p => TargetsPawn(a, p))).ToArray())
                Find.Archive.Remove(entry);
            QueuedInviteLetters().RemoveAll(l => parents.Any(p => TargetsPawn(l, p)));
            foreach (Map map in Find.Maps)
            {
                foreach (Lord lord in map.lordManager.lords.ToArray())
                {
                    IncidentContext context = Bridge.ContextOf(lord);
                    if (!ownedLords.Contains((map.Parent.ID, lord.loadID)) && (partyId < 0 || context?.partyId != partyId)) continue;
                    if (context != null) comp.contexts.Remove(context);
                    map.lordManager.RemoveLord(lord);
                }
            }
            foreach (Pawn parent in parents)
            {
                child?.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, parent);
                if (child?.needs?.mood?.thoughts?.memories?.Memories is List<Thought_Memory> memories)
                    memories.RemoveAll(m => m.def == LWThoughtDefOf.LW_FamilyVisit && m.otherPawn == parent);
            }
            comp.figures.RemoveAll(f => f.pawn != null && ownedPawns.Contains(f.pawn.thingIDNumber));
            foreach (Pawn pawn in pawns)
            {
                if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                else if (pawn.Spawned) pawn.Destroy();
            }
            Figures.ResetCache();
        }

        private static void InviteLife()
        {
            if (!inviteStarted)
            {
                inviteStarted = true;
                Bridge.ObserveVisitReturn = ObserveLifeReturn;
                WithInvite("i-life-controlled", (result, fixture) =>
                {
                    CheckLifeLapse(result, fixture);
                    CheckLifeReturn(result, fixture);
                });
            }

            if (Neighbours.StatSent > inviteLifeSent && AidComp.lastNeighbourVisitTick != inviteLifeLastDeparture)
            {
                int tick = AidComp.lastNeighbourVisitTick;
                WorldParty[] departures = WorldParty.All.Where(p => p.departedTicks == tick && p.phase == PartyPhase.Outbound
                    && (p.kind == LWPartyDefOf.LW_Visitors || p.kind == LWPartyDefOf.LW_Merchants) && p.deferredParms != null).ToArray();
                if (departures.Length == 1 && lifeTrips.Add(departures[0].ID))
                {
                    if (inviteLifeLastDeparture >= 0 && tick - inviteLifeLastDeparture < Neighbours.MinGapTicks) inviteLifeSpacing = false;
                    inviteLifeLastDeparture = tick;
                    WorldParty departure = departures[0];
                    Log.Message($"{InviteTag}life departure tick={tick} party={departure.ID} origin={departure.originId}");
                }
            }
            inviteLifeSent = Neighbours.StatSent;
            foreach (IncidentContext ctx in AidComp.contexts)
                if (lifeTrips.Contains(ctx.partyId) && lifeArrivals.Add(ctx.id))
                    Log.Message($"{InviteTag}life arrival tick={ArrTick} party={ctx.partyId} context={ctx.id} lord={ctx.lordId}");
        }

        private static void FinishInviteLife()
        {
            bool observing = Bridge.ObserveVisitReturn == ObserveLifeReturn;
            Bridge.ObserveVisitReturn = null;
            InviteCase("i-life", result =>
            {
                result.Check(observing, "exact visit-return observer remains installed after the halfway reload");
                result.Check(inviteLifeSpacing, "observed ordinary departures were at least six days apart");
                if (lifeTrips.Count < 2)
                    result.Missing($"organic traffic yielded {lifeTrips.Count} witnessed ordinary neighbour departures; two are required to measure six-day spacing");
            });
        }

        private static void ObserveLifeReturn(IncidentContext context, WorldParty returning)
        {
            if (context.kind != ContextKind.Visit || context.pawnsExited == 0 || !lifeTrips.Contains(context.partyId)
                || returning.phase != PartyPhase.Returning || returning.kind != LWPartyDefOf.LW_Visitors) return;
            Log.Message($"{InviteTag}life return tick={ArrTick} outbound={context.partyId} context={context.id} return={returning.ID}");
        }

        private static void CheckLifeLapse(InviteCaseResult result, InviteFixture f)
        {
            if (!BookInvite(result, f)) return;
            Invitation booking = Invitations.Current;
            int ended = Invitations.StatEnded, now = f.Now;
            PrepareInviteDeparture(f);
            result.Check(Invitations.TryGetSlot(f.town, f.map, now, out Invitation eligible, out _) && eligible == booking,
                "the booked parent can claim a slot before entering temporary custody");
            var casket = (Building_CryptosleepCasket)ThingMaker.MakeThing(ThingDefOf.AncientCryptosleepCasket);
            var held = casket.GetDirectlyHeldThings();
            Find.WorldPawns.RemovePawn(f.parent);
            try
            {
                bool contained = held.TryAdd(f.parent, canMergeWithExistingStacks: false);
                result.Check(contained, "the fixture casket took custody of the parent");
                if (!contained) return;
                result.Check(!Invitations.TryGetSlot(f.town, f.map, now, out _, out _), "the temporarily held parent cannot claim a slot");
                Find.TickManager.DebugSetTicksGame(booking.expiresTick - 1);
                Invitations.HourlyTick(f.comp);
                result.Check(Invitations.Current == booking && Invitations.StatEnded == ended && InviteMessageCount("LW_Invite_End_Expired", f) == 0,
                    "temporary custody leaves the same booking pending until its deadline");
                Find.TickManager.DebugSetTicksGame(booking.expiresTick);
                Invitations.HourlyTick(f.comp);
                Invitations.HourlyTick(f.comp);
                int notices = InviteMessageCount("LW_Invite_End_Expired", f);
                result.Check(Invitations.Current == null && Invitations.StatEnded == ended + 1 && notices == 1
                    && !f.comp.inviteCooldowns.ContainsKey(f.parent.thingIDNumber), "the unavailable parent had one named lapse and no departure cooldown");
                Log.Message($"{InviteTag}life controlled lapse tick={f.Now} parent={f.parent.thingIDNumber} notices={notices}");
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(now);
                if (held.Contains(f.parent)) held.Remove(f.parent);
                Find.WorldPawns.PassToWorld(f.parent, PawnDiscardDecideMode.KeepForever);
                casket.Destroy();
            }
        }

        private static void CheckLifeReturn(InviteCaseResult result, InviteFixture f)
        {
            PrepareInviteDeparture(f);
            f.ClearFireCaches();
            int sent = Neighbours.StatSent;
            var outcome = Neighbours.SendFrom(f.comp, f.town, f.map, trade: false, force: false,
                now: f.Now, gapBefore: f.comp.lastNeighbourVisitTick);
            WorldParty outbound = WorldParty.All.SingleOrDefault(p => !f.beforeParties.Contains(p) && p.kind == LWPartyDefOf.LW_Visitors);
            bool departed = outcome == Neighbours.SendResult.Sent && Neighbours.StatSent == sent + 1
                && outbound is { Spawned: true, phase: PartyPhase.Outbound } && outbound.originId == f.town.Settlement.ID
                && outbound.deferredParms?.target == f.map;
            result.Check(departed, "the ordinary visitor dispatch launched from the selected town");
            if (!departed) return;

            outbound.Tile = f.map.Tile;
            RunVisit(outbound);
            IncidentContext context = f.comp.contexts.SingleOrDefault(c => c.kind == ContextKind.Visit && c.partyId == outbound.ID);
            Lord lord = context == null ? null : f.map.lordManager.lords.SingleOrDefault(l => l.loadID == context.lordId);
            bool arrived = outbound.Destroyed && context?.originId == outbound.originId && lord?.ownedPawns.Count > 0;
            result.Check(arrived, "the actual visitor lord has a context tied to the outbound party");
            if (!arrived) return;

            var launches = new List<(IncidentContext context, WorldParty party)>();
            var observer = Bridge.ObserveVisitReturn;
            int returns = Bridge.StatReturns;
            int contextId = context.id;
            Pawn[] visitors = lord.ownedPawns.ToArray();
            try
            {
                Bridge.ObserveVisitReturn = (ctx, party) => launches.Add((ctx, party));
                foreach (Pawn visitor in visitors) visitor.ExitMap(false, Rot4.Invalid);
                WorldParty returning = launches.Count == 1 && launches[0].context == context
                    && context.id == contextId && context.partyId == outbound.ID ? launches[0].party : null;
                result.Check(context.pawnsExited == visitors.Length && !f.comp.contexts.Contains(context) && Bridge.StatReturns == returns + 1
                    && !f.map.lordManager.lords.Contains(lord)
                    && returning is { Spawned: true } && returning.kind == LWPartyDefOf.LW_Visitors
                    && (returning.phase == PartyPhase.Returning || returning.phase == PartyPhase.Outbound && returning.NpcVisitStop)
                    && returning.ID != outbound.ID && returning.originId == outbound.originId && returning.Faction == f.Faction
                    && WorldParty.All.Contains(returning), "real return launch matched the exact outbound party ID and visit context ID");
                Log.Message($"{InviteTag}life controlled return outbound={outbound.ID} context={context.id} return={returning?.ID ?? -1}");
            }
            finally
            {
                Bridge.ObserveVisitReturn = observer;
                Bridge.StatReturns = returns;
            }
        }

        internal static Func<IEnumerable<string>> InviteRemovalFixture(List<string> bad, Faction heldTownFaction, out string sidecarFields)
        {
            sidecarFields = null;
            using var fixture = new InviteFixture();
            var setup = new InviteCaseResult();
            void AddSetupResult(InviteCaseResult result)
            {
                result.assertions += setup.assertions;
                result.errors.AddRange(setup.errors);
                result.missing.AddRange(setup.missing);
            }

            // The vanilla removal probe generates the held town's defenders and can reuse world pawns of its faction.
            if (!fixture.SetUp(setup, excludedFaction: heldTownFaction))
            {
                InviteCase("i-removal", AddSetupResult);
                return InviteChecks;
            }

            Invitation pending = fixture.Seed();
            int ended = Invitations.StatEnded;
            int messages = ArrLive.Count;
            setup.Check(pending.state == InviteState.Pending && Invitations.Reserves(fixture.figure), "Pending fixture reserves the world parent");
            Invitations.Notify_PreparedForRemoval(fixture.comp);
            setup.Check(Invitations.Current == null && !Invitations.Reserves(fixture.figure) && RemovalWorldParent(fixture.parent)
                && Invitations.StatEnded == ended && ArrLive.Count == messages, "Pending removal silently releases the reservation and preserves vanilla world ownership");

            InviteRealArrival(setup, fixture);
            Pawn visiting = fixture.parent;
            Lord lord = visiting.GetLord();
            Pawn[] roster = lord?.ownedPawns.ToArray();
            Pawn_GuestTracker guest = visiting.guest;
            Letter native = Find.LetterStack.LettersListForReading.FirstOrDefault(l => CoreVisitLetter(l) && TargetsPawn(l, visiting));
            Letter family = KinLetter(visiting, fixture.child);
            setup.Check(lord?.LordJob?.GetType() == typeof(LordJob_VisitColony) && Bridge.ContextOf(lord)?.kind == ContextKind.Visit
                && native != null && family != null, "completed invitation has a Core visiting lord, LW attribution and both delivered letters");

            fixture.parent = fixture.FreshParent();
            fixture.figure = Figures.Register(fixture.parent, FigureRole.Kin, fixture.town.Settlement);
            if (fixture.figure == null)
            {
                bad.Add("i-removal: no registered world parent for the Dispatched fixture");
                return InviteChecks;
            }
            fixture.figure.kinOfId = fixture.child.thingIDNumber;
            fixture.child.relations.AddDirectRelation(PawnRelationDefOf.Parent, fixture.parent);
            WorldParty party = fixture.DispatchFixture(atDoor: false);
            Invitation dispatched = Invitations.Current;
            Pawn world = fixture.parent, child = fixture.child;
            setup.Check(dispatched.state == InviteState.Dispatched && dispatched.partyId == party.ID && party.Spawned
                && party.phase == PartyPhase.Outbound && party.deferredParms != null && RemovalWorldParent(world)
                && fixture.comp.inviteCooldowns.TryGetValue(world.thingIDNumber, out int due) && due > fixture.Now,
                "outbound invitation owns a real party and cooldown while its parent stays in WorldPawns");
            party.Tile = fixture.map.Tile;
            party.holdState = ArrivalHold.Waiting;
            party.holdUntilTick = fixture.Now + ArrivalHolds.WaitTicks;
            var hold = RemovalHoldLetter(party);
            var queued = RemovalHoldLetter(party);
            Find.LetterStack.ReceiveLetter(hold);
            Find.LetterStack.ReceiveLetter(queued, delayTicks: 1);
            setup.Check(Find.LetterStack.LettersListForReading.Contains(hold) && Find.Archive.Contains(hold)
                && QueuedInviteLetters().Contains(queued), "held invitation has live, archived and delayed hold letters");

            sidecarFields = $"\ninviteWorldPawn={world.thingIDNumber}\ninviteVisitingPawn={visiting.thingIDNumber}\ninviteChild={child.thingIDNumber}\ninviteMapParent={fixture.map.Parent.ID}\ninviteLord={lord?.loadID ?? -1}\ninviteNativeLetter={native?.ID ?? -1}\ninviteFamilyLetter={family?.ID ?? -1}";
            fixture.keep = true;
            return () =>
            {
                InviteCase("i-removal", result =>
                {
                    AddSetupResult(result);
                    result.Check(Invitations.Current == null && dispatched.expectedWorker == null && fixture.comp.inviteCooldowns.Count == 0
                        && Invitations.StatEnded == ended, "actual preparation silently clears the Dispatched booking, worker and cooldowns");
                    result.Check(party.Destroyed && !WorldParty.All.Contains(party) && !Find.WorldObjects.AllWorldObjects.Contains(party)
                        && RemovalWorldParent(world), "held party is gone and its parent has one living vanilla world owner");
                    result.Check(!Find.LetterStack.LettersListForReading.Contains(hold) && !Find.Archive.Contains(hold)
                        && !QueuedInviteLetters().Contains(queued), "all three hold letter stores are clear");
                    result.Check(lord != null && fixture.map.lordManager.lords.Contains(lord) && lord.ownedPawns.SequenceEqual(roster)
                        && Figures.HasSpawnedMapCustody(visiting, fixture.map) && !visiting.Dead && !Find.WorldPawns.Contains(visiting)
                        && visiting.GetLord() == lord && lord.ownedPawns.Count(p => p == visiting) == 1
                        && Find.Maps.Sum(m => m.lordManager.lords.Sum(l => l.ownedPawns.Count(p => p == visiting))) == 1,
                        "committed visitor keeps the same map owner, Core lord and roster");
                    result.Check(guest != null && visiting.guest == guest && guest.HostFaction == null && guest.GuestStatus == GuestStatus.Guest
                        && fixture.comp.contexts.All(c => c.lordId != lord?.loadID), "vanilla guest tracker stays and LW visit attribution is detached");
                    result.Check(new[] { native, family }.All(l => l != null && l.GetType().Assembly == typeof(Letter).Assembly
                        && Find.LetterStack.LettersListForReading.Contains(l) && Find.Archive.Contains(l) && TargetsPawn(l, visiting))
                        && child.relations.DirectRelationExists(PawnRelationDefOf.Parent, visiting)
                        && child.relations.DirectRelationExists(PawnRelationDefOf.Parent, world), "Core letters and both vanilla parent relations survive");
                    result.Check(new[] { child, world, visiting }.All(p => p.needs?.mood?.thoughts?.memories?.GetFirstMemoryOfDef(LWThoughtDefOf.LW_FamilyVisit) == null),
                        "family thoughts are stripped from both sides of the reunion");
                });
                return InviteChecks();
            };
        }

        private static bool RemovalWorldParent(Pawn pawn) => !pawn.Dead && !pawn.Spawned && pawn.holdingOwner == null && pawn.GetLord() == null
            && Find.WorldPawns.Contains(pawn) && Find.WorldPawns.ForcefullyKeptPawns.Contains(pawn);

        private static ChoiceLetter_ArrivalHold RemovalHoldLetter(WorldParty party)
        {
            var letter = (ChoiceLetter_ArrivalHold)LetterMaker.MakeLetter(LWArrivalDefOf.LW_ArrivalHold);
            letter.partyId = party.ID;
            letter.Label = "Invitation removal hold fixture";
            letter.Text = "This visitor party is waiting at the colony.";
            letter.lookTargets = new LookTargets(party);
            return letter;
        }

        // Drive the real installer in isolation. Keep dispatch installed and restore the live invitation
        // adapter before i-hosp runs its booking, arrival and save/reload checks.
        private enum HospShape
        {
            Monolithic116, SplitWrapperCore, SplitExtraInstruction, SplitDriftedCore, SplitDisconnectedCore,
            RenamedCoreParameters, T4ClosureDrift, DoublePlanCall, DoubleRosterCall, MissingRegistrationDiagnostic,
        }

        private static readonly FieldInfo HospWorkerTypeField = AccessTools.Field(typeof(HospitalityCompat), "<VisitorWorkerType>k__BackingField");
        private static readonly FieldInfo HospPlanField = AccessTools.Field(typeof(HospitalityCompat), "planNewVisit");
        private static readonly MethodInfo HospInitMethod = AccessTools.Method(typeof(HospitalityCompat), "InitInvitations", new[] { typeof(MethodInfo) });

        private static void HospRecogRecognition(InviteCaseResult result)
        {
            Type realOwner = HospitalityCompat.VisitorWorkerType;
            MethodInfo realWorker = realOwner == null ? null : AccessTools.DeclaredMethod(realOwner, "TryExecuteWorker");
            if (!HospitalityCompat.Active || realWorker == null || !HospitalityCompat.InvitationAdapterReady)
            {
                result.Missing("live Hospitality invitation adapter");
                return;
            }
            var realPlan = (MethodInfo)HospPlanField.GetValue(null);
            var adapter = new Harmony(HospitalityCompat.InvitationHarmonyId);
            int installed = adapter.GetPatchedMethods().Count();
            void Install(Type type, MethodInfo plan, MethodInfo worker)
            {
                HospitalityCompat.ResetInvitationStatics();
                HospWorkerTypeField.SetValue(null, type);
                HospPlanField.SetValue(null, plan);
                HospInitMethod.Invoke(null, new object[] { worker });
            }
            void Remove() => adapter.UnpatchAll(adapter.Id);
            void Refused(string test)
            {
                var residual = adapter.GetPatchedMethods().Select(m => m.Name).ToArray();
                result.Check(!HospitalityCompat.InvitationAdapterReady && residual.Length == 0,
                    $"{test}: refused adapter left hooks on {string.Join(", ", residual)}");
            }

            try
            {
                Remove();
                foreach (HospShape shape in Enum.GetValues(typeof(HospShape)))
                {
                    try
                    {
                        var dbl = HospDoubleBuilder.Build(shape);
                        Install(dbl.owner, dbl.planNewVisit, dbl.worker);
                        bool ready = HospitalityCompat.InvitationAdapterReady;
                        bool expected = shape switch
                        {
                            HospShape.Monolithic116 or HospShape.SplitWrapperCore or HospShape.SplitExtraInstruction
                                or HospShape.RenamedCoreParameters or HospShape.DoublePlanCall or HospShape.MissingRegistrationDiagnostic => true,
                            HospShape.SplitDriftedCore or HospShape.SplitDisconnectedCore or HospShape.T4ClosureDrift or HospShape.DoubleRosterCall => false,
                            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
                        };
                        Log.Message($"{InviteTag}i-hosp-recog shape={shape} adapter-ready={ready} expected={expected}");
                        result.Check(ready == expected, $"{shape}: expected readiness {expected}");
                        if (!expected) Refused(shape.ToString());
                        else if (ready)
                        {
                            if (shape == HospShape.DoublePlanCall)
                            {
                                var calls = PatchProcessor.GetCurrentInstructions(dbl.worker);
                                result.Check(calls.Count(i => i.Calls(dbl.planNewVisit)) == 2
                                    && calls.Count(i => i.Calls(AccessTools.DeclaredMethod(typeof(HospitalityCompat), "SpawnAtNativeSite"))) == 1,
                                    "optional duplicate scheduling calls stay native alongside the required spawn rewrite");
                            }
                            HospProvesRewriteAndSplit(result, shape, dbl.owner);
                            if (shape == HospShape.SplitWrapperCore)
                                Drift(dbl.owner, dbl.worker, "CreateLordCore", null, late: true);
                        }
                    }
                    catch (Exception e) { result.Check(false, $"{shape}: {e}"); }
                    finally { Remove(); }
                }

                MethodInfo body = AccessTools.DeclaredMethod(realOwner, "CreateLordCore") ?? AccessTools.DeclaredMethod(realOwner, "CreateLord");
                foreach (bool late in new[] { false, true })
                    foreach (var (method, call) in new[] {
                        (body.Name, (string)null), ("SpawnGroup", "SpawnPawns"), ("SpawnGroup", "CreateLord"),
                        ("GetPawnsToSpawn", "GenerateNewPawns"), ("ShowAskMayComeDialog", "Add"),
                    })
                    {
                        if (late) Install(realOwner, realPlan, realWorker);
                        Drift(realOwner, realWorker, method, call, late);
                    }

                // An earlier transpiler changes its output on a later rebuild, before our own rewrite.
                var foreign = new Harmony("urekd.livingworld.test.hospitality.rebuild");
                try
                {
                    hospDriftCall = "disabled";
                    foreign.Patch(body, transpiler: new HarmonyMethod(typeof(BridgeChecks), nameof(HospDrift)));
                    Install(realOwner, realPlan, realWorker);
                    result.Check(HospitalityCompat.InvitationAdapterReady, "unchanged rebuild control");
                    using var fixture = new InviteFixture();
                    if (fixture.SetUp(result))
                    {
                        var def = IncidentDefOf.VisitorGroup;
                        var parms = new IncidentParms { target = fixture.map, faction = fixture.Faction, points = 160 };
                        var request = Bridge.NewInviteLaunch(fixture.Seed(), def, def.Worker, parms, fixture.town,
                            fixture.map, fixture.map, fixture.comp.lastNeighbourVisitTick, null);
                        result.Check(request?.workerType == InviteWorker.Hospitality, "request bound before drift");
                        hospDriftCall = null;
                        foreign.Patch(body, postfix: new HarmonyMethod(typeof(BridgeChecks), nameof(HospRebuild)));
                        bool declined = request != null && Bridge.ExecuteInvitation(request, null) == InviteSend.Declined
                            && !request.started && request.stage == null;
                        result.Check(declined, "a previously bound request must decline before starting after a later NOP");
                        Log.Message($"{InviteTag}i-hosp-recog earlier transpiler rebuilt with NOP declined={declined} ready={HospitalityCompat.InvitationAdapterReady}");
                        Refused("earlier transpiler rebuilt with NOP");
                    }
                }
                finally
                {
                    Remove();
                    foreign.Unpatch(body, HarmonyPatchType.All, foreign.Id);
                    hospDriftCall = null;
                }
                Install(realOwner, realPlan, realWorker);
                adapter.Unpatch(AccessTools.DeclaredMethod(typeof(DiaOption), "Activate"), HarmonyPatchType.Prefix, adapter.Id);
                result.Check(!HospitalityCompat.InvitationAdapterReady, "missing activation prefix must revoke readiness");
                Refused("lost decision activation");
            }
            finally
            {
                Remove();
                Install(realOwner, realPlan, realWorker);
                result.Check(HospitalityCompat.InvitationAdapterReady && adapter.GetPatchedMethods().Count() == installed
                    && Invitations.ReadWorker(IncidentDefOf.VisitorGroup) == IncidentDefOf.VisitorGroup.Worker,
                    "live adapter restored with the original patch set and worker binding");
            }

            void Drift(Type owner, MethodInfo worker, string method, string call, bool late)
            {
                var foreign = new Harmony("urekd.livingworld.test.hospitality.drift");
                var target = AccessTools.DeclaredMethod(owner, method);
                string test = $"{method}/{call ?? "NOP"} {(late ? "after" : "before")} install";
                try
                {
                    if (late) result.Check(HospitalityCompat.InvitationAdapterReady, test + " needs a ready control");
                    hospDriftCall = call;
                    foreign.Patch(target, transpiler: new HarmonyMethod(typeof(BridgeChecks), nameof(HospDrift)));
                    if (!late) Install(realOwner, realPlan, worker);
                    bool bound = Invitations.ReadWorker(IncidentDefOf.VisitorGroup) != null;
                    bool ready = HospitalityCompat.InvitationAdapterReady;
                    Log.Message($"{InviteTag}i-hosp-recog drift={test} ready={ready} bound={bound} residual={adapter.GetPatchedMethods().Count()}");
                    result.Check(!ready && !bound && Harmony.GetPatchInfo(target).Owners.Contains(foreign.Id),
                        test + " must disable invitations and preserve the foreign patch");
                    Refused(test);
                }
                finally
                {
                    Remove();
                    foreign.Unpatch(target, HarmonyPatchType.All, foreign.Id);
                    hospDriftCall = null;
                }
            }
        }

        // Same priority in both install orders. Drop a call with its stack effect intact, whether it
        // is the native call or our replacement. These methods are rebuilt but never run under drift.
        private static void HospRebuild() { }
        private static string hospDriftCall;
        private static IEnumerable<CodeInstruction> HospDrift(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            if (hospDriftCall == "disabled") return instructions;
            string replacement = hospDriftCall switch
            {
                "CreateLord" => "CreateAtNativeSite",
                "SpawnPawns" => "SpawnPawnsAtNativeSite",
                "GenerateNewPawns" => "GenerateAtNativeSite",
                "Add" => "AddAtNativeSite",
                _ => null,
            };
            var body = instructions.ToList();
            if (hospDriftCall == null) body.Insert(0, new CodeInstruction(OpCodes.Nop));
            else
            {
                MethodInfo original = hospDriftCall == "Add"
                    ? AccessTools.DeclaredMethod(typeof(WindowStack), nameof(WindowStack.Add), new[] { typeof(Window) })
                    : AccessTools.DeclaredMethod(__originalMethod.DeclaringType, hospDriftCall);
                MethodInfo wrapper = AccessTools.DeclaredMethod(typeof(HospitalityCompat), replacement);
                var site = body.Single(i => i.Calls(original) || i.Calls(wrapper));
                int index = body.IndexOf(site);
                var method = (MethodInfo)site.operand;
                int args = method.GetParameters().Length + (method.IsStatic ? 0 : 1);
                site.opcode = OpCodes.Pop;
                site.operand = null;
                for (int i = 1; i < args; i++) body.Insert(index + i, new CodeInstruction(OpCodes.Pop));
                if (method.ReturnType != typeof(void)) body.Insert(index + args, new CodeInstruction(OpCodes.Ldnull));
            }
            return body;
        }

        private static void HospProvesRewriteAndSplit(InviteCaseResult result, HospShape shape, Type owner)
        {
            MethodInfo core = AccessTools.DeclaredMethod(owner, "CreateLordCore");
            var body = PatchProcessor.GetCurrentInstructions(core ?? AccessTools.DeclaredMethod(owner, "CreateLord"));
            foreach (string name in new[] { "MakeGuestLordAtNativeSite", "InitializeInviteRoster", "DeferPresentationFor", "IsPresentationReplay" })
                result.Check(body.Count(i => i.Calls(AccessTools.DeclaredMethod(typeof(HospitalityCompat), name))) == (name == "IsPresentationReplay" ? 2 : 1),
                    $"{shape}: incorrect number of {name} calls in the installed body");
            if (core == null) return;

            using var fixture = new InviteFixture();
            if (!fixture.SetUp(result)) return;
            var party = fixture.DispatchFixture();
            var visit = new VisitExecution(party, party.deferredDef.Worker, Invitations.Current);
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(fixture.Faction.RandomPawnKind(), fixture.Faction,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(fixture.map.Center, fixture.map, 8), fixture.map);
            visit.guest.roster = new List<Pawn> { pawn };
            int Count(string name) => (int)owner.GetField(name).GetValue(null);
            FieldInfo spawn = AccessTools.Field(typeof(HospitalityCompat), "spawnOwner");
            MethodInfo create = AccessTools.DeclaredMethod(typeof(HospitalityCompat), "CreateAtNativeSite");
            MethodInfo present = AccessTools.DeclaredMethod(typeof(HospitalityCompat), "PresentGuestLetter");
            Bridge.WithVisit(visit, () =>
            {
                spawn.SetValue(null, visit);
                try
                {
                    create.Invoke(null, new object[] { fixture.Faction, pawn.Position, visit.guest.roster, fixture.map, false, false, 0 });
                }
                finally { spawn.SetValue(null, null); }
                return true;
            });
            result.Check(visit.LiveGroup() && visit.makerResult == pawn.lord && visit.lord == pawn.lord && !visit.ambiguous
                && visit.guest.initialized?.Single() == pawn && Count("initialized") == 1 && Count("registered") == 1,
                $"{shape}: wrapper and core must share one ticket through lord takeover and roster initialization");
            result.Check(visit.guest.presentationDeferred && Count("presented") == 0, $"{shape}: presentation deferred");
            present.Invoke(null, new object[] { visit });
            present.Invoke(null, new object[] { visit });
            result.Check(visit.guest.published && Count("presented") == 1 && Count("registered") == 1 && Count("initialized") == 1
                && visit.LiveGroup() && visit.lord == pawn.lord, $"{shape}: exactly one presentation replay without a second creation");
            result.Check(new[] { "createTicket", "nativeCreate" }.All(n => AccessTools.Field(typeof(HospitalityCompat), n).GetValue(null) == null),
                $"{shape}: ticket and frames balanced");
            Log.Message($"{InviteTag}i-hosp-recog {shape} takeover={visit.lord == pawn.lord} initialized={Count("initialized")} deferred={visit.guest.presentationDeferred} replay={Count("presented")} registered={Count("registered")}");
        }

        private static class HospDoubleBuilder
        {
            internal sealed class HospDouble
            {
                internal Type owner;
                internal MethodInfo worker, planNewVisit;
            }

            private static int built;

            internal static HospDouble Build(HospShape shape)
            {
                bool split = shape is HospShape.SplitWrapperCore or HospShape.SplitExtraInstruction or HospShape.SplitDriftedCore
                    or HospShape.SplitDisconnectedCore or HospShape.RenamedCoreParameters;
                bool driftedCore = shape == HospShape.SplitDriftedCore;
                bool renamedCore = shape == HospShape.RenamedCoreParameters;
                bool t4Drift = shape == HospShape.T4ClosureDrift;
                // Saved and loaded, not run in place: Harmony replaces only bodies that stand in an assembly's metadata.
                string name = "HospitalitySynthetic" + ++built;
                var asm = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
                var mod = asm.DefineDynamicModule(name);

                TypeBuilder owner = mod.DefineType("Hospitality.IncidentWorker_VisitorGroup", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, typeof(IncidentWorker));
                TypeBuilder displayA = owner.DefineNestedType("<TryExecuteWorker>d__0", TypeAttributes.NestedPrivate | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit);
                TypeBuilder displayB = owner.DefineNestedType("<ShowAskMayComeDialog>d__0", TypeAttributes.NestedPrivate | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit);
                TypeBuilder displayC = owner.DefineNestedType("<CreateLord>d__0", TypeAttributes.NestedPrivate | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit);
                TypeBuilder utility = mod.DefineType("Hospitality.Utilities.SpawnGroupUtility", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit);
                TypeBuilder guests = mod.DefineType("Hospitality.Utilities.GuestUtility", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit);
                TypeBuilder generic = mod.DefineType("Hospitality.Utilities.GenericUtility", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit);
                // No real bases where recognition does not need them: MapComponent's ctor takes a Map and Mono then
                // demands an explicit derived default ctor; the adapter only reads members off these types.
                TypeBuilder mapComp = mod.DefineType("Hospitality.Hospitality_MapComponent", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit);
                TypeBuilder gameComp = mod.DefineType("Hospitality.Hospitality_GameComponent", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, typeof(GameComponent));
                TypeBuilder guestComp = mod.DefineType("Hospitality.CompGuest", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, typeof(ThingComp));
                var compCtor = guestComp.DefineDefaultConstructor(MethodAttributes.Public);
                TypeBuilder guestJob = mod.DefineType("Hospitality.LordJob_VisitColony", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit, typeof(LordJob_DefendPoint));
                ConstructorBuilder guestJobCtor = guestJob.DefineDefaultConstructor(MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.RTSpecialName);

                static MethodBuilder DefM(TypeBuilder t, string name, Type ret, MethodAttributes attrs, params Type[] args) => t.DefineMethod(name, attrs, ret, args);
                // Harmony binds prefix/postfix arguments by parameter NAME; dynamic methods start unnamed, so every
                // member the adapter patches by name needs its real parameter names back (found by the probe).
                static void ParamNames(MethodBuilder m, params string[] names)
                {
                    for (int i = 0; i < names.Length; i++) m.DefineParameter(i + 1, ParameterAttributes.None, names[i]);
                }
                static MethodInfo AnyMethod(Type type, string name) => type
                    .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == name);
                const MethodAttributes Inst = MethodAttributes.Public | MethodAttributes.HideBySig;
                const MethodAttributes Stat = MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig;

                FieldBuilder Counter(string name) => owner.DefineField(name, typeof(int), FieldAttributes.Public | FieldAttributes.Static);
                var initialized = Counter("initialized");
                var registered = Counter("registered");
                var presented = Counter("presented");
                static void Increment(ILGenerator il, FieldBuilder counter)
                {
                    il.Emit(OpCodes.Ldsfld, counter);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stsfld, counter);
                }
                MethodBuilder tryExecute = DefM(owner, "TryExecuteWorker", typeof(bool), Inst, typeof(IncidentParms));
                ParamNames(tryExecute, "parms");
                MethodBuilder spawnGroup = DefM(owner, "SpawnGroup", typeof(bool), Inst, typeof(IncidentParms), typeof(Map));
                MethodBuilder spawnPawns = DefM(owner, "SpawnPawns", typeof(void), Inst, typeof(IncidentParms), typeof(List<Pawn>));
                MethodBuilder generate = DefM(owner, "GenerateNewPawns", typeof(IEnumerable<Pawn>), Inst, typeof(IncidentParms), typeof(int));
                Type[] createArgs = { typeof(Faction), typeof(IntVec3), typeof(List<Pawn>), typeof(Map), typeof(bool), typeof(bool), typeof(int) };
                MethodBuilder createLord = DefM(owner, "CreateLord", typeof(void), Stat, createArgs);
                MethodBuilder createCore = split ? DefM(owner, "CreateLordCore", typeof(void), MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, createArgs.Concat(new[] { typeof(bool) }).ToArray()) : null;
                MethodBuilder recovered = split ? DefM(owner, "CreateRecoveredLord", typeof(void), MethodAttributes.FamORAssem | MethodAttributes.Static | MethodAttributes.HideBySig, createArgs) : null;
                ParamNames(createLord, "faction", "chillSpot", "pawns", "map", "showLetter", "getUpsetWhenLost", "duration");
                if (createCore != null)
                    ParamNames(createCore, renamedCore
                        ? new[] { "f2", "spot2", "p2", "m2", "show2", "upset2", "duration2", "recovered2" }
                        : new[] { "faction", "chillSpot", "pawns", "map", "showLetter", "getUpsetWhenLost", "duration", "recoveredOnMap" });
                if (recovered != null)
                    ParamNames(recovered, renamedCore
                        ? new[] { "f2", "spot2", "p2", "m2", "show2", "upset2", "duration2" }
                        : new[] { "faction", "chillSpot", "pawns", "map", "showLetter", "getUpsetWhenLost", "duration" });
                MethodBuilder initialize = DefM(owner, "InitializePawnForLord", typeof(void), Stat, typeof(Pawn), typeof(Lord), mapComp);
                MethodBuilder ask = DefM(owner, "AskForSafety", typeof(void), Inst, typeof(IncidentParms), typeof(Map), typeof(string), typeof(Action), typeof(Action), typeof(Action));
                MethodBuilder show = DefM(owner, "ShowAskMayComeDialog", typeof(void), Stat, typeof(Faction), typeof(Map), typeof(TaggedString), typeof(Direction8Way), typeof(Action), typeof(Action), typeof(Action));
                MethodBuilder revisit = DefM(owner, "MaybeRevisit", typeof(void), Stat, typeof(IncidentParms), typeof(Map), typeof(FloatRange));
                MethodBuilder removePawns = DefM(owner, "RemovePawnsFromMapLords", typeof(void), Stat, typeof(List<Pawn>), typeof(Map));
                MethodBuilder select = DefM(owner, "GetPawnsToSpawn", typeof(IEnumerable<Pawn>), Inst, typeof(IncidentParms));

                displayA.DefineField("<>4__this", owner, FieldAttributes.Private);
                displayA.DefineField("parms", typeof(IncidentParms), FieldAttributes.Private);
                displayA.DefineField("map", typeof(Map), FieldAttributes.Private);
                MethodBuilder allow = DefM(displayA, t4Drift ? "<TryExecuteWorker>g__AllowX|0_0" : "<TryExecuteWorker>g__Allow|0_0", typeof(void), MethodAttributes.Public | MethodAttributes.HideBySig);
                MethodBuilder refuse = DefM(displayA, "<TryExecuteWorker>g__Refuse|0_0", typeof(void), MethodAttributes.Public | MethodAttributes.HideBySig);
                MethodBuilder dontAsk = DefM(displayA, "<TryExecuteWorker>g__DontAskAgain|0_0", typeof(void), MethodAttributes.Public | MethodAttributes.HideBySig);
                displayB.DefineField("map", typeof(Map), FieldAttributes.Private);
                displayB.DefineField("refuse", typeof(Action), FieldAttributes.Private);
                MethodBuilder bedOption = DefM(displayB, "<ShowAskMayComeDialog>b__0_0", typeof(void), MethodAttributes.Public | MethodAttributes.HideBySig);
                MethodBuilder initializer = DefM(displayC, "<CreateLord>g__Init|0_0", typeof(void), MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, typeof(Pawn));

                MethodBuilder validGuest = DefM(utility, "ValidGuest", typeof(bool), Stat, typeof(Pawn), typeof(Faction));
                MethodBuilder setupVisitor = DefM(utility, "SetupAsVisitor", typeof(void), Stat, typeof(Pawn));
                MethodBuilder knownPool = DefM(utility, "GetKnownPawns", typeof(IEnumerable<Pawn>), Stat, typeof(IncidentParms));
                ParamNames(knownPool, "parms");
                MethodBuilder guestRegistered = DefM(guests, "OnLordSpawned", typeof(void), Stat, typeof(Lord));
                guests.DefineField("traderKindDef", typeof(TraderKindDef), FieldAttributes.Public | FieldAttributes.Static);
                MethodBuilder planVisit = DefM(generic, "PlanNewVisit", typeof(void), Stat, typeof(IIncidentTarget), typeof(float), typeof(Faction));
                MethodBuilder refresh = DefM(mapComp, "RefreshGuestListTotal", typeof(void), Inst);
                MethodBuilder mapRegistered = DefM(mapComp, shape == HospShape.MissingRegistrationDiagnostic ? "ChangedRegistration" : "OnLordSpawned",
                    typeof(void), Inst, typeof(Lord));
                mapComp.DefineField("defaultAreaRestriction", typeof(Area), FieldAttributes.Public);
                mapComp.DefineField("defaultAreaShopping", typeof(Area), FieldAttributes.Public);
                mapComp.DefineField("defaultEntertain", typeof(bool), FieldAttributes.Public);
                mapComp.DefineField("defaultMakeFriends", typeof(bool), FieldAttributes.Public);
                mapComp.DefineField("<PresentLords>k__BackingField", typeof(List<Lord>), FieldAttributes.Public);
                mapComp.DefineField("<PresentGuests>k__BackingField", typeof(HashSet<Pawn>), FieldAttributes.Public);
                gameComp.DefineField("defaultFoodRestriction", typeof(FoodPolicy), FieldAttributes.Public);
                MethodBuilder resetForGuest = DefM(guestComp, "ResetForGuest", typeof(void), Inst, typeof(Lord));
                FieldBuilder compLordField = guestComp.DefineField("lord", typeof(Lord), FieldAttributes.Public);
                guestComp.DefineField("bed", typeof(object), FieldAttributes.Public);
                guestComp.DefineField("guestArea_int", typeof(Area), FieldAttributes.Public);
                guestComp.DefineField("shoppingArea_int", typeof(Area), FieldAttributes.Public);
                guestComp.DefineField("entertain", typeof(bool), FieldAttributes.Public);
                guestComp.DefineField("makeFriends", typeof(bool), FieldAttributes.Public);
                guestJob.DefineField("leaving", typeof(bool), FieldAttributes.Public);
                guestJob.DefineField("recoveredOnMap", typeof(bool), FieldAttributes.Public);

                // Game members the recognition counts against, resolved exactly as the adapter resolves them.
                MethodInfo maker = AccessTools.DeclaredMethod(typeof(LordMaker), nameof(LordMaker.MakeNewLord))
                    ?? throw new InvalidOperationException("fixture: LordMaker.MakeNewLord missing");
                MethodInfo each = typeof(List<Pawn>).GetMethod(nameof(List<Pawn>.ForEach))
                    ?? throw new InvalidOperationException("fixture: List<Pawn>.ForEach missing");
                ConstructorInfo actionPawnCtor = typeof(Action<Pawn>).GetConstructor(new[] { typeof(object), typeof(IntPtr) })
                    ?? throw new InvalidOperationException("fixture: Action<Pawn> ctor missing");
                MethodInfo add = AccessTools.DeclaredMethod(typeof(WindowStack), nameof(WindowStack.Add), new[] { typeof(Window) })
                    ?? throw new InvalidOperationException("fixture: WindowStack.Add missing");
                MethodInfo pawnTable = AccessTools.DeclaredMethod(typeof(MainTabWindowUtility), nameof(MainTabWindowUtility.NotifyAllPawnTables_PawnsChanged))
                    ?? throw new InvalidOperationException("fixture: NotifyAllPawnTables_PawnsChanged missing");
                MethodInfo receiveLetter = AnyMethod(typeof(LetterStack), nameof(LetterStack.ReceiveLetter))
                    ?? throw new InvalidOperationException("fixture: LetterStack.ReceiveLetter missing");
                MethodInfo notifySeen = AnyMethod(typeof(PawnRelationUtility), "Notify_PawnsSeenByPlayer_Letter")
                    ?? throw new InvalidOperationException("fixture: PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter missing");

                // The letter calls must be stack-verifiable: Harmony JITs patched dynamic methods, so every synthetic
                // body has to balance its own stack with the real signatures.
                void NotifyLetter(ILGenerator il)
                {
                    ParameterInfo[] ps = notifySeen.GetParameters();
                    for (int i = 0; i < ps.Length; i++)
                    {
                        Type t = ps[i].ParameterType;
                        if (t.IsByRef) { LocalBuilder lb = il.DeclareLocal(t.GetElementType()); il.Emit(OpCodes.Ldloca, lb); }
                        else if (t == typeof(List<Pawn>)) il.Emit(OpCodes.Ldarg_2);
                        else if (t == typeof(bool)) il.Emit(OpCodes.Ldc_I4_1);
                        else il.Emit(OpCodes.Ldnull);
                    }
                    il.Emit(OpCodes.Call, notifySeen);
                }

                void Dummy(ILGenerator il, MethodInfo target, Type[] paramTypes)
                {
                    var locals = new Dictionary<int, LocalBuilder>();
                    PushDefaults(il, target, paramTypes, locals);
                    il.Emit(target.IsStatic ? OpCodes.Call : OpCodes.Callvirt, target);
                    if (target.ReturnType != typeof(void)) il.Emit(OpCodes.Pop);
                }

                void PushDefaults(ILGenerator il, MethodInfo target, Type[] ps, Dictionary<int, LocalBuilder> locals)
                {
                    if (!target.IsStatic) il.Emit(OpCodes.Ldnull);
                    for (int i = 0; i < ps.Length; i++)
                    {
                        Type t = ps[i];
                        if (t.IsEnum) il.Emit(OpCodes.Ldc_I4_0);
                        else if (t.IsValueType)
                        {
                            if (!locals.TryGetValue(i, out LocalBuilder lb)) { lb = il.DeclareLocal(t); locals[i] = lb; }
                            il.Emit(OpCodes.Ldloca, lb);
                            il.Emit(OpCodes.Initobj, t);
                            il.Emit(OpCodes.Ldloc, lb);
                        }
                        else il.Emit(OpCodes.Ldnull);
                    }
                }

                // The 1.1.6 monolithic body shape the adapter's deferral transpiler pins (verified against the real
                // DLL's IL): five instructions to Stfld+Ldarg_2, the removal call, MakeNewLord, the ForEach initializer,
                // one letter pair, then Ldloc_0/Ldfld(comp.lord)/call OnLordSpawned/Ret.
                void CreationBody(ILGenerator il, bool drift = false)
                {
                    if (drift) il.Emit(OpCodes.Nop); // N2 fixture: shifts every pinned anchor by one, so the shape pin must refuse
                    Label skipLetters = il.DefineLabel();
                    il.DeclareLocal(guestComp); // local 0: the comp whose `lord` field feeds OnLordSpawned
                    il.DeclareLocal(typeof(Lord));                     // local 1: the created lord
                    il.Emit(OpCodes.Newobj, compCtor);
                    il.Emit(OpCodes.Stloc_0);
                    il.Emit(OpCodes.Ldloc_0);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Stfld, compLordField);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Call, removePawns);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Newobj, guestJobCtor);
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Call, maker);
                    il.Emit(OpCodes.Stloc_1);
                    il.Emit(OpCodes.Ldloc_0);
                    il.Emit(OpCodes.Ldloc_1);
                    il.Emit(OpCodes.Stfld, compLordField);
                    il.Emit(OpCodes.Ldarg_2);
                    // Roslyn builds the ForEach delegate as target+fnptr+newobj (the real IL has the newobj between
                    // the Ldftn and the call, and the deferral pin reads body[init-2] as the Ldftn). A raw fnptr is
                    // not an Action<Pawn>: Mono rejects the patched body at JIT unless the delegate is really built.
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Ldftn, initializer);
                    il.Emit(OpCodes.Newobj, actionPawnCtor);
                    il.Emit(OpCodes.Callvirt, each);
                    Increment(il, presented); // observe the actual presentation block without sending a game letter
                    il.Emit(OpCodes.Ldarg, (short)4); // showLetter — the real body branches over the letters; keep that
                    il.Emit(OpCodes.Brfalse_S, skipLetters); // structure so the deferral rewrite meets real labels
                    PushDefaults(il, receiveLetter, receiveLetter.GetParameters().Select(p => p.ParameterType).ToArray(), new Dictionary<int, LocalBuilder>());
                    il.Emit(OpCodes.Call, receiveLetter);
                    NotifyLetter(il);
                    il.MarkLabel(skipLetters);
                    il.Emit(OpCodes.Ldloc_0);
                    il.Emit(OpCodes.Ldfld, compLordField);
                    il.Emit(OpCodes.Call, guestRegistered);
                    il.Emit(OpCodes.Ret);
                }

                { // TryExecuteWorker
                    ILGenerator il = tryExecute.GetILGenerator();
                    Dummy(il, ask, new[] { typeof(IncidentParms), typeof(Map), typeof(string), typeof(Action), typeof(Action), typeof(Action) });
                    Dummy(il, spawnGroup, new[] { typeof(IncidentParms), typeof(Map) });
                    Dummy(il, planVisit, new[] { typeof(IIncidentTarget), typeof(float), typeof(Faction) });
                    if (shape == HospShape.DoublePlanCall) Dummy(il, planVisit, new[] { typeof(IIncidentTarget), typeof(float), typeof(Faction) });
                    Dummy(il, revisit, new[] { typeof(IncidentParms), typeof(Map), typeof(FloatRange) });
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ret);
                }
                { // SpawnGroup: the two-clause teardown the structural gate reads (Clause(Exception) around one
                    // Finally), in the real 1.1.6 body's shape: try and catch both fall through to one shared tail
                    // outside the exception region. The inner finally models disposal inside the catch.
                    ILGenerator il = spawnGroup.GetILGenerator();
                    il.BeginExceptionBlock();
                    Dummy(il, spawnPawns, new[] { typeof(IncidentParms), typeof(List<Pawn>) });
                    if (shape == HospShape.DoubleRosterCall) Dummy(il, spawnPawns, new[] { typeof(IncidentParms), typeof(List<Pawn>) });
                    Dummy(il, createLord, createArgs);
                    Dummy(il, refresh, Type.EmptyTypes);
                    Dummy(il, planVisit, new[] { typeof(IIncidentTarget), typeof(float), typeof(Faction) });
                    il.BeginCatchBlock(typeof(Exception));
                    il.Emit(OpCodes.Pop); // consume the caught exception object, as Roslyn does
                    il.BeginExceptionBlock();
                    il.Emit(OpCodes.Nop);
                    il.BeginFinallyBlock();
                    il.Emit(OpCodes.Nop);
                    il.EndExceptionBlock();
                    il.EndExceptionBlock();
                    il.Emit(OpCodes.Ldc_I4_0); // shared tail
                    il.Emit(OpCodes.Ret);
                }
                {
                    spawnPawns.GetILGenerator().Emit(OpCodes.Ret);
                    generate.GetILGenerator().Emit(OpCodes.Ldnull);
                    generate.GetILGenerator().Emit(OpCodes.Ret);
                    Increment(initialize.GetILGenerator(), initialized);
                    initialize.GetILGenerator().Emit(OpCodes.Ret);
                    removePawns.GetILGenerator().Emit(OpCodes.Ret);
                    revisit.GetILGenerator().Emit(OpCodes.Ret);
                    validGuest.GetILGenerator().Emit(OpCodes.Ldc_I4_0);
                    validGuest.GetILGenerator().Emit(OpCodes.Ret);
                    setupVisitor.GetILGenerator().Emit(OpCodes.Ret);
                    knownPool.GetILGenerator().Emit(OpCodes.Ldnull);
                    knownPool.GetILGenerator().Emit(OpCodes.Ret);
                    planVisit.GetILGenerator().Emit(OpCodes.Ret);
                    resetForGuest.GetILGenerator().Emit(OpCodes.Ret);
                    mapRegistered.GetILGenerator().Emit(OpCodes.Ret);
                    bedOption.GetILGenerator().Emit(OpCodes.Ret);
                }
                { // AskForSafety -> ShowAskMayComeDialog -> WindowStack.Add, one call each.
                    ILGenerator il = ask.GetILGenerator();
                    Dummy(il, show, new[] { typeof(Faction), typeof(Map), typeof(TaggedString), typeof(Direction8Way), typeof(Action), typeof(Action), typeof(Action) });
                    il.Emit(OpCodes.Ret);
                    il = show.GetILGenerator();
                    Dummy(il, add, new[] { typeof(Window) });
                    il.Emit(OpCodes.Ret);
                }
                { // GuestUtility.OnLordSpawned -> map component + pawn table; RefreshGuestListTotal -> pawn table.
                    ILGenerator il = guestRegistered.GetILGenerator();
                    Increment(il, registered);
                    Label done = il.DefineLabel();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Brtrue, done);
                    Dummy(il, mapRegistered, new[] { typeof(Lord) });
                    Dummy(il, pawnTable, Type.EmptyTypes);
                    il.MarkLabel(done);
                    il.Emit(OpCodes.Ret);
                    il = refresh.GetILGenerator();
                    Dummy(il, pawnTable, Type.EmptyTypes);
                    il.Emit(OpCodes.Ret);
                }
                { // The worker's decision closures and the display-class members.
                    ILGenerator il = allow.GetILGenerator();
                    Dummy(il, spawnGroup, new[] { typeof(IncidentParms), typeof(Map) });
                    il.Emit(OpCodes.Ret);
                    il = dontAsk.GetILGenerator();
                    Dummy(il, spawnGroup, new[] { typeof(IncidentParms), typeof(Map) });
                    il.Emit(OpCodes.Ret);
                    il = refuse.GetILGenerator();
                    Dummy(il, revisit, new[] { typeof(IncidentParms), typeof(Map), typeof(FloatRange) });
                    il.Emit(OpCodes.Ret);
                    il = select.GetILGenerator();
                    // Return the generated sequence directly. Dummy would pop it.
                    PushDefaults(il, generate, new[] { typeof(IncidentParms), typeof(int) }, new Dictionary<int, LocalBuilder>());
                    il.Emit(OpCodes.Callvirt, generate);
                    il.Emit(OpCodes.Ret);
                    il = initializer.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Call, initialize);
                    il.Emit(OpCodes.Ret);
                }
                if (split)
                {
                    { // The ≥ 1.1.8 wrapper: the public signature preserved, the body delegated to the core.
                        ILGenerator il = createLord.GetILGenerator();
                        if (shape != HospShape.SplitDisconnectedCore)
                        {
                            for (int i = 0; i < 7; i++) il.Emit(OpCodes.Ldarg, (short)i);
                            il.Emit(OpCodes.Ldc_I4_0);
                            il.Emit(OpCodes.Call, createCore);
                        }
                        if (shape == HospShape.SplitExtraInstruction) il.Emit(OpCodes.Nop);
                        il.Emit(OpCodes.Ret);
                    }
                    { // CreateRecoveredLord delegates with recoveredOnMap true.
                        ILGenerator il = recovered.GetILGenerator();
                        for (int i = 0; i < 7; i++) il.Emit(OpCodes.Ldarg, (short)i);
                        il.Emit(OpCodes.Ldc_I4_1);
                        il.Emit(OpCodes.Call, createCore);
                        il.Emit(OpCodes.Ret);
                    }
                    CreationBody(createCore.GetILGenerator(), driftedCore);
                }
                else CreationBody(createLord.GetILGenerator());

                // Create the owner first: the display classes are nested in it. Body references stay lazy.
                owner.CreateType();
                displayB.CreateType();
                displayC.CreateType();
                displayA.CreateType();
                utility.CreateType();
                guests.CreateType();
                generic.CreateType();
                mapComp.CreateType();
                gameComp.CreateType();
                guestComp.CreateType();
                guestJob.CreateType();
                using var file = new System.IO.MemoryStream();
                asm.Save(file);
                file.Position = 0;
                Assembly loaded = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(IncidentWorker).Assembly).LoadFromStream(file);
                Type ownerType = loaded.GetType("Hospitality.IncidentWorker_VisitorGroup", throwOnError: true);
                Type genericType = loaded.GetType("Hospitality.Utilities.GenericUtility", throwOnError: true);
                // Resolved from the loaded types: the installer identity-checks the worker MethodInfo
                // (a raw MethodBuilder never equals the runtime method) and reads IL off it.
                return new HospDouble
                {
                    owner = ownerType,
                    worker = AccessTools.Method(ownerType, "TryExecuteWorker", new[] { typeof(IncidentParms) }),
                    planNewVisit = AccessTools.Method(genericType, "PlanNewVisit"),
                };
            }
        }
    }
}
