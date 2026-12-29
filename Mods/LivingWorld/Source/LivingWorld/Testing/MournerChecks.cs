using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan mourners. The main case plays in real time: a colonist dies and is buried, two people walk in from a town beside the colony,
    /// with a save on the road and one at the grave. The shorter cases walk the same road with the game's clock standing still.
    /// </summary>
    internal static class MournerChecks
    {
        private sealed class Case
        {
            internal Pawn dead;
            internal Settlement town;
            internal Map map;
            internal Building_Grave grave;
            internal MourningRecord record;
            internal WorldParty party;
            internal Figure kin;
            internal readonly List<Pawn> visitors = new();
            internal readonly List<Thing> extras = new();
            internal readonly HashSet<int> jadeBefore = new();
        }

        private const int RoadSteps = 400_000;
        private static readonly List<string> problems = new();
        private static Case main;
        private static string stage = "New";
        private static bool completed, negativesDone, roadReloaded, graveReloaded, oldSaveChecked;
        private static int recordId = -1, partyId = -1, graveTick = -1, doneTick = -1;
        private static int goodwillExpected, chronicleBefore;
        private static float fameBefore;
        private static int Now => Find.TickManager.TicksGame;
        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static MourningRecord MainRecord => Comp?.lw_mournings?.FirstOrDefault(r => r.id == recordId);
        private static WorldParty MainParty => WorldParty.All.FirstOrDefault(p => !p.Destroyed && p.recordId == recordId && p.ID == partyId);

        internal static bool Failed => problems.Count > 0;

        internal static void Register()
        {
            AutoTest.OnBegin.Add(Begin);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Checks);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add(message);
        }

        /// <summary>What a failed line needs to be understood without another run.</summary>
        private static string Where(MourningRecord r, WorldParty p) => $" (record {r?.state.ToString() ?? "none"}, party "
            + (p == null || p.Destroyed ? "gone" : $"{p.phase} at tile {p.Tile}, hold {p.holdState} by {p.holdBlockerName ?? "nobody"}, {p.TicksToArrive()} ticks to go") + ")";

        private static void Begin()
        {
            if (AutoTest.LoadSaveName != null)
            {
                oldSaveChecked = true;
                Expect(Comp?.lw_mournings != null, "M8 an old save did not normalise the mourning list");
                Mourners.Step(Comp);
                Expect(Comp?.lw_mournings?.Count == 0, "M8 an old save invented a mourning for an earlier death");
                stage = "OldSave";
                return;
            }
            try { FoundNearby(); }
            catch (Exception e) { problems.Add("M1 fixture: " + e.GetBaseException().Message); }
            main = MakeCase(withParent: true);
            recordId = main.record?.id ?? -1;
            partyId = main.party?.ID ?? -1;
            Expect(main.kin != null && main.party?.Origin?.ID == main.kin.homeId, "M2 the road party did not start at the parent's town");
            if (main.kin != null && main.record != null) ParentAtCap(main);
            stage = "Road";
        }

        private static void ParentAtCap(Case c)
        {
            var saved = (Comp.figures, Comp.lw_mournings, Comp.invitation, Comp.IdHighWater, c.kin.kinOfId);
            try
            {
                Pawn newcomer = c.map.mapPawns.FreeColonistsSpawned.First();
                void Check(bool keep, string reason)
                {
                    Comp.figures = new List<Figure> { c.kin };
                    while (Comp.figures.Count <= Figures.MaxFigures)
                        Comp.figures.Add(new Figure { id = Comp.NextId(), visits = 10 });
                    Figure added = Figures.Register(newcomer, FigureRole.Merchant, c.town);
                    Expect(added != null && Comp.figures.Contains(c.kin) == keep
                        && Comp.figures.Count == Figures.MaxFigures + (keep ? 1 : 0), "M2 parent at the cap: " + reason);
                }

                Check(true, "mourning still on the road");
                Comp.lw_mournings = new List<MourningRecord>
                {
                    new MourningRecord { pawnId = c.kin.kinOfId, pawn = c.dead, state = MourningState.Done }
                };
                Comp.invitation = new Invitation { figureId = c.kin.id };
                Check(true, "invitation still open");
                Comp.invitation = null;
                c.kin.kinOfId = int.MaxValue;
                Check(true, "child missing");
                c.kin.kinOfId = saved.kinOfId;
                Check(false, "free parent after the visit");
            }
            finally
            {
                Comp.figures = saved.figures;
                Comp.lw_mournings = saved.lw_mournings;
                Comp.invitation = saved.invitation;
                c.kin.kinOfId = saved.kinOfId;
                AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(Comp, saved.IdHighWater);
                Figures.ResetCache();
            }
        }

        /// <summary>True when the runner must save now: once on the road, once at the grave.</summary>
        internal static bool Step(int elapsed)
        {
            // This visit runs in the live game, where a megaspider of the test map killed the mourners (26 Dec).
            if (stage is "RoadLoaded" or "GraveSave" or "GraveLoaded" && main?.map is { } map && Find.Maps.Contains(map)) Clear(map);
            switch (stage)
            {
                case "Road" when elapsed > 250:
                    Expect(MainRecord?.state == MourningState.Outbound && MainParty != null, "M1 the party was not on the road" + Where(MainRecord, MainParty));
                    stage = "RoadSave";
                    return problems.Count == 0;
                case "RoadLoaded" when MainRecord?.state == MourningState.AtGrave:
                    stage = "GraveSave";
                    return true;
                case "RoadLoaded" when elapsed > 2 * GenDate.TicksPerDay || MainRecord?.state is null or MourningState.Done:
                    problems.Add("M2 the party did not walk to the colony and in" + Where(MainRecord, MainParty));
                    stage = "Finished";
                    break;
                case "GraveLoaded" when MainRecord?.state == MourningState.Done:
                    CheckCompletion();
                    doneTick = Now;
                    stage = "DoneCheck";
                    break;
                case "GraveLoaded" when Now - graveTick > 6 * GenDate.TicksPerHour:
                    problems.Add($"M3 the two hours at the grave were never full: {MainRecord?.visitStartedTick} ticks" + Where(MainRecord, MainParty));
                    stage = "Finished";
                    break;
                case "DoneCheck" when Now - doneTick >= 500:
                    Expect(GiftCount(main) == 1, "M3 the jade was placed more than once or taken away");
                    Expect(Visits() == chronicleBefore + 1, "M3 the chronicle entry was repeated");
                    Expect(ArrivalLetters().Count == 1, "M3 the arrival letter was repeated");
                    completed = true;
                    RunShortCases();
                    stage = "Finished";
                    break;
            }
            return false;
        }

        private static void AfterReload()
        {
            if (main == null) return;
            main.map = Find.Maps.FirstOrDefault(m => m.uniqueID == main.map.uniqueID);
            main.record = MainRecord;
            main.party = MainParty;
            main.grave = main.map?.listerThings.ThingsInGroup(ThingRequestGroup.Grave).FirstOrDefault(t => t.thingIDNumber == main.grave.thingIDNumber) as Building_Grave;
            main.dead = main.grave?.Corpse?.InnerPawn;
            main.kin = Comp.figures.FirstOrDefault(f => f.id == main.kin?.id);
            main.town = LivingWorldComponent.WorldObjectById(main.record?.homeId ?? -1) as Settlement;
            Expect(main.record != null && !main.record.effectsDone && main.record.pawn == main.dead && main.dead != null, $"M4 the save lost the record or its body ({stage})");
            if (stage == "RoadSave")
            {
                Expect(main.record?.state == MourningState.Outbound && main.party?.Origin == main.town && main.town != null,
                    "M4 the road save lost its party" + Where(main.record, main.party));
                roadReloaded = true;
                stage = "RoadLoaded";
            }
            else if (stage == "GraveSave")
            {
                Lord lord = main.record == null || main.map == null ? null : Mourners.LordOf(main.record, main.map);
                Expect(main.record?.state == MourningState.AtGrave && lord?.ownedPawns.Count == 2, "M5 the save at the grave lost the two visitors" + Where(main.record, main.party));
                Expect(lord != null && Bridge.ContextOf(lord) == null, "M9 after the load the mourners are an ordinary visiting group of their town");
                if (lord != null) main.visitors.AddRange(lord.ownedPawns);
                Expect(main.kin != null && main.visitors.Contains(main.kin.pawn), "M2 the living parent did not come");
                CheckLetter(main);
                FactionRelation relation = main.town?.Faction?.RelationWith(Faction.OfPlayer);
                goodwillExpected = relation == null ? 0 : Mathf.Clamp(relation.baseGoodwill + main.town.Faction.CalculateAdjustedGoodwillChange(Faction.OfPlayer, 10), -100, 100);
                fameBefore = main.town?.GetComponent<CompSettlementLife>()?.fame ?? 0f;
                chronicleBefore = Visits();
                graveReloaded = true;
                graveTick = Now;
                stage = "GraveLoaded";
            }
        }

        private static int Visits() => Comp?.chronicle?.entries?.Count(e => e.defName == "LW_MournerVisited") ?? 0;

        private static List<ChoiceLetter> ArrivalLetters() => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>()
            .Where(l => l.Label.RawText?.Contains("Mourners at") == true).ToList();

        private static void CheckLetter(Case c)
        {
            List<ChoiceLetter> letters = ArrivalLetters();
            Expect(letters.Count == 1, $"M3 the arrival sent {letters.Count} letters instead of one");
            if (letters.Count != 1) return;
            string text = letters[0].Text.Resolve();
            Expect(c.town != null && text.Contains(c.town.Label) && text.Contains("jade")
                && c.kin?.pawn != null && text.Contains(c.kin.pawn.Name.ToStringFull) && c.dead != null && text.Contains(c.dead.LabelShort), "M3 the letter does not say who comes, from where, for whom and with what: " + text);
            Expect(letters[0].lookTargets?.PrimaryTarget.Thing is Thing shown && shown == c.grave, "M3 the letter does not point at the grave");
        }

        private static void ExpectNoVisitors(MourningRecord record)
        {
            foreach (var field in HarmonyLib.AccessTools.GetDeclaredFields(typeof(MourningRecord)))
                if (field.GetValue(record) is IEnumerable<Pawn> visitors)
                    Expect(!visitors.Any(), "a finished visit kept its visitors");
        }

        private static void CheckCompletion()
        {
            ExpectNoVisitors(MainRecord);
            Expect(MainRecord.effectsDone, "M3 the visit ended without a gift" + Where(MainRecord, MainParty));
            Expect(GiftCount(main) == 1, $"M3 the visit left {GiftCount(main)} stacks of jade instead of one");
            float value = Gifts(main).Sum(t => t.def.BaseMarketValue * t.stackCount);
            Expect(Math.Abs(value - 100f) <= 25f, "M3 the jade was not worth about 100 silver: " + value);
            Expect(Visits() == chronicleBefore + 1, "M3 the chronicle did not gain one entry");
            int goodwill = main.town.Faction.RelationWith(Faction.OfPlayer).baseGoodwill, back = Faction.OfPlayer.RelationWith(main.town.Faction).baseGoodwill;
            Expect(goodwill == goodwillExpected && back == goodwillExpected, $"M3 goodwill is {goodwill} and {back}, not {goodwillExpected}");
            float fame = main.town.GetComponent<CompSettlementLife>().fame, expected = Mathf.Clamp(fameBefore + 0.2f, -1f, 1f);
            Expect(Mathf.Abs(fame - expected) <= 0.01f, $"M3 fame is {fame}, not {expected}");
        }

        private static IEnumerable<Thing> Gifts(Case c) => c.map.listerThings.ThingsOfDef(ThingDefOf.Jade).Where(t => t.Spawned
            && !c.jadeBefore.Contains(t.thingIDNumber) && t.Position.InHorDistOf(c.grave.PositionHeld, 8f));

        private static int GiftCount(Case c) => c.map == null || c.grave == null ? 0 : Gifts(c).Count();

        private static List<Settlement> Towns() => Find.WorldObjects.Settlements.Where(s => s.Faction is { IsPlayer: false, HasGoodwill: true }
            && s.Tile.Layer == Neighbourhood.Home.Tile.Layer && !s.Faction.def.permanentEnemy && !s.Faction.HostileTo(Faction.OfPlayer) && WorldParty.Owned(s, s.Faction))
            .OrderBy(Distance).ToList();

        private static float Distance(Settlement s) => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, Neighbourhood.Home.Tile);

        /// <summary>A town of the nearest friendly people two or more tiles from the colony, so that its people are there within a day.</summary>
        private static void FoundNearby()
        {
            PlanetTile home = Neighbourhood.Home.Tile;
            Faction f = Towns().FirstOrDefault()?.Faction ?? throw new InvalidOperationException("no friendly people for a town beside the colony");
            var queue = new Queue<PlanetTile>();
            var seen = new HashSet<PlanetTile> { home };
            var neighbours = new List<PlanetTile>();
            queue.Enqueue(home);
            while (queue.TryDequeue(out PlanetTile tile) && seen.Count < 250)
            {
                if (tile != home && !Find.WorldGrid.IsNeighbor(tile, home) && !Find.WorldObjects.AnyWorldObjectAt(tile))
                {
                    SettlementOps.Found(f, tile, 300f);
                    return;
                }
                neighbours.Clear();
                tile.Layer.GetTileNeighbors(tile.tileId, neighbours);
                foreach (PlanetTile t in neighbours)
                    if (seen.Add(t) && !Find.World.Impassable(t)) queue.Enqueue(t);
            }
            throw new InvalidOperationException("no free tile beside the colony");
        }

        /// <summary>A death and, <paramref name="buriedAfter"/> ticks later, a burial. Without <paramref name="expect"/> nobody needs to come.</summary>
        private static Case MakeCase(bool withParent = false, bool parentElsewhere = false, bool far = false, bool slave = false,
            bool expect = true, int buriedAfter = 0, IntVec3? site = null)
        {
            var c = new Case { map = Neighbourhood.Home };
            try
            {
                c.town = far ? Towns().LastOrDefault(s => Distance(s) > 40f) : Towns().FirstOrDefault(s => Distance(s) <= 40f);
                if (c.map == null || c.town == null) throw new InvalidOperationException("no colony or no friendly town" + (far ? " far away" : ""));
                Clear(c.map);
                c.dead = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                if (slave) c.dead.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
                GenSpawn.Spawn(c.dead, OpenGround(c.map, 1, 1).CenterCell, c.map);
                Comp.roots.Add(new PawnRoot { pawn = c.dead, settlementId = c.town.ID, settlementName = c.town.Label, factionId = c.town.Faction.loadID });
                if (withParent) AddParent(c, parentElsewhere);
                c.dead.Kill(null);
                c.record = Comp.lw_mournings.LastOrDefault(r => r.pawnId == c.dead.thingIDNumber);
                if (expect) Expect(c.record != null, "M1 the death of a colonist from a town was not recorded");
                c.grave = (Building_Grave)GenSpawn.Spawn(ThingDefOf.Grave, site ?? OpenGround(c.map, 1, 2).Min, c.map);
                c.grave.SetFaction(Faction.OfPlayer);
                foreach (Thing jade in c.map.listerThings.ThingsOfDef(ThingDefOf.Jade)) c.jadeBefore.Add(jade.thingIDNumber);
                Later(buriedAfter, () => Bury(c));
                c.party = WorldParty.All.LastOrDefault(p => !p.Destroyed && c.record != null && p.recordId == c.record.id && p.ID == c.record.partyId);
                if (expect) Expect(c.party != null, "M1 the burial did not send anybody" + Where(c.record, c.party));
            }
            catch (Exception e) { problems.Add("M1 fixture: " + e.GetBaseException().Message); }
            return c;
        }

        private static void AddParent(Case c, bool elsewhere)
        {
            Settlement home = !elsewhere ? c.town : Towns().FirstOrDefault(s => s != c.town && s.Faction == c.town.Faction && Distance(s) <= 40f);
            if (home == null) return;
            Pawn parent = TestPeople.New(Couriers.MemberKind(home.Faction.def), home.Faction);
            Find.WorldPawns.PassToWorld(parent, PawnDiscardDecideMode.KeepForever);
            c.kin = Figures.Register(parent, FigureRole.Kin, home);
            if (c.kin == null) return;
            c.kin.kinOfId = c.dead.thingIDNumber;
            c.kin.visits = 1;
            Figures.ResetCache();
        }

        /// <summary>What the game does when a colonist lays a body in a grave: the body changes hands, then the grave is told.</summary>
        private static void Bury(Case c)
        {
            Pawn hauler = c.map.mapPawns.FreeColonistsSpawned.FirstOrDefault() ?? throw new InvalidOperationException("no colonist left to bury anybody");
            Corpse body = c.dead.Corpse ?? throw new InvalidOperationException("no corpse");
            if (body.Spawned) body.DeSpawn();
            if (!c.grave.GetDirectlyHeldThings().TryAddOrTransfer(body)) throw new InvalidOperationException("the grave did not take the body");
            c.grave.Notify_HauledTo(hauler, body, 1);
        }

        // A young game cannot be back-dated, so a long wait moves the clock on and puts it back.
        private static void Later(int ticks, Action body)
        {
            int was = Now;
            Find.TickManager.DebugSetTicksGame(was + ticks);
            try { body(); }
            finally { Find.TickManager.DebugSetTicksGame(was); }
        }

        /// <summary>The free ground nearest to the colonists: walkable, seen and empty but for plants and dirt.</summary>
        private static CellRect OpenGround(Map map, int width, int height)
        {
            IntVec3 middle = map.mapPawns.FreeColonistsSpawned.FirstOrDefault()?.Position ?? map.Center;
            TraverseParms walk = TraverseParms.For(TraverseMode.PassDoors);
            foreach (IntVec3 cell in map.AllCells.OrderBy(c => c.DistanceToSquared(middle)))
            {
                var rect = new CellRect(cell.x, cell.z, width, height);
                if (rect.Cells.All(c => c.InBounds(map) && !c.OnEdge(map) && c.Standable(map) && !c.Fogged(map)
                        && c.GetThingList(map).All(t => t.def.category is ThingCategory.Plant or ThingCategory.Filth))
                    && map.reachability.CanReachMapEdge(cell, walk)) return rect;
            }
            throw new InvalidOperationException($"no open ground of {width}x{height}");
        }

        /// <summary>The storyteller's enemies would hold every party at the door; the raid case brings its own.</summary>
        private static void Clear(Map map)
        {
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
                if (pawn.HostileTo(Faction.OfPlayer) && GenHostility.IsActiveThreatToPlayer(pawn)) pawn.Destroy();
        }

        /// <summary>The party walks its whole road through its own ticks while the game's clock stands still, up to the grave or a wait at the door.</summary>
        private static bool Walk(Case c, string id)
        {
            for (int i = 0; i < RoadSteps && c.party is { Destroyed: false, phase: PartyPhase.Outbound, Holding: false }; i++) c.party.StepForTest();
            Lord lord = c.record?.state == MourningState.AtGrave ? Mourners.LordOf(c.record, c.map) : null;
            if (lord != null) c.visitors.AddRange(lord.ownedPawns);
            Expect(c.visitors.Count == 2, id + " the two mourners did not come onto the map" + Where(c.record, c.party));
            return c.visitors.Count == 2;
        }

        // The game itself ticks on; its component supplies the check of every 250 ticks.
        private static void Advance(int checks)
        {
            for (int i = 0; i < checks; i++)
                do Find.TickManager.DoSingleTick();
                while (Now % 250 != 0);
        }

        /// <summary>Ticks until the visit is over (their stay is three hours at most).</summary>
        private static void Stay(Case c)
        {
            for (int i = 0; i < 64 && c.record.state == MourningState.AtGrave; i++)
                Advance(1);
        }

        private static void ExpectGift(Case c, string id, string message) =>
            Expect(c.record.effectsDone && GiftCount(c) == 1, $"{id} {message}: {GiftCount(c)} stacks, {c.record.visitStartedTick} ticks at the grave{Where(c.record, c.party)}");

        private static void ExpectNoGift(Case c, string id, string message) =>
            Expect(c.record.state == MourningState.Done && !c.record.effectsDone && GiftCount(c) == 0, $"{id} {message}{Where(c.record, c.party)}");

        private static void Cleanup(Case c)
        {
            try
            {
                if (c.party is { Destroyed: false }) c.party.Disband();
                if (c.record != null)
                {
                    if (Mourners.LordOf(c.record, c.map) is Lord lord) c.map.lordManager.RemoveLord(lord);
                    Comp.lw_mournings.Remove(c.record);
                }
                foreach (Pawn pawn in c.visitors)
                {
                    if (pawn.Dead) pawn.Corpse?.Destroy();
                    else if (pawn.Spawned)
                    {
                        pawn.DeSpawn();
                        Find.WorldPawns.PassToWorld(pawn);
                    }
                }
                if (c.kin != null) Comp.figures.Remove(c.kin);
                Comp.roots.RemoveAll(r => r.pawn == c.dead);
                foreach (ChoiceLetter letter in ArrivalLetters()) Find.LetterStack.RemoveLetter(letter);
                if (c.grave is { Destroyed: false }) c.grave.Destroy();
                if (c.dead?.Corpse is { Destroyed: false } body) body.Destroy();
                foreach (Thing thing in c.extras)
                    if (thing is Pawn { Dead: true } raider) raider.Corpse?.Destroy();
                    else if (!thing.Destroyed) thing.Destroy();
            }
            catch (Exception e) { problems.Add("M7 clean-up: " + e.GetBaseException().Message); }
            Figures.ResetCache();
        }

        private static void Run(string id, Case c, Action<Case> body)
        {
            LWLog.Message($"[LivingWorld:test] mourners case {id}");
            int before = problems.Count;
            try { if (c.dead != null && c.grave != null) body(c); }
            catch (Exception e) { problems.Add($"{id} threw: {e}"); }
            finally { Cleanup(c); }
            LWLog.Message($"[LivingWorld:test] mourners case {id} {(problems.Count == before ? "passed" : "failed")}");
        }

        private static void RunShortCases()
        {
            Cleanup(main);
            Run("M9 one visit", MakeCase(), OneVisit);
            Run("M9 no room for jade", MakeCase(), c =>
            {
                if (!Walk(c, "M9")) return;
                int visited = Mourners.StatVisited;
                foreach (IntVec3 cell in GenRadial.RadialCellsAround(c.grave.Position, 13f, true))
                    if (cell.InBounds(c.map) && cell.Standable(c.map) && cell.GetFirstItem(c.map) == null && !c.grave.OccupiedRect().Contains(cell))
                        c.extras.Add(GenSpawn.Spawn(ThingDefOf.Steel, cell, c.map));
                Mourners.CompleteVisit(c.record, c.grave);
                Expect(!c.record.effectsDone && c.record.state == MourningState.AtGrave && Mourners.StatVisited == visited,
                    "M9 a failed placement paid for the visit");
                foreach (Thing item in c.extras.Where(t => t.def == ThingDefOf.Steel)) item.Destroy();
                Mourners.CompleteVisit(c.record, c.grave);
                Mourners.CompleteVisit(c.record, c.grave);
                ExpectGift(c, "M9", "clearing space did not allow exactly one gift");
            });
            Run("M6 slave", MakeCase(slave: true, expect: false), c => Expect(c.record == null && c.party == null, "M6 the death of a slave brought mourners"));
            Run("M6 late", MakeCase(expect: false, buriedAfter: 16 * GenDate.TicksPerDay), c =>
                Expect(c.record?.state == MourningState.Done && c.record.partyId < 0, "M6 a burial sixteen days after the death brought mourners" + Where(c.record, c.party)));
            Run("M6 in time", MakeCase(buriedAfter: 14 * GenDate.TicksPerDay), c =>
            {
                Later(16 * GenDate.TicksPerDay, () => Mourners.Step(Comp));
                Expect(c.record.state == MourningState.Outbound, "M6 mourners sent in time turned back because the road took them past the fifteenth day" + Where(c.record, c.party));
            });
            Run("M6 queued burial", MakeCase(), busy =>
            {
                Case waiting = MakeCase(expect: false, buriedAfter: 14 * GenDate.TicksPerDay);
                try
                {
                    Expect(waiting.record is { state: MourningState.AwaitingBurial, graveId: >= 0 }, "M6 the timely burial did not queue");
                    Later(16 * GenDate.TicksPerDay, () => Mourners.Step(Comp));
                    busy.party.Disband();
                    var home = waiting.town.GetComponent<CompSettlementLife>();
                    var prior = (home.sickKind, home.sickSince);
                    try
                    {
                        (home.sickKind, home.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                        Mourners.Step(Comp);
                        Expect(waiting.record.state == MourningState.AwaitingBurial && waiting.record.partyId < 0, "M6 mourners left a shut town");
                    }
                    finally { (home.sickKind, home.sickSince) = prior; }
                    Later(16 * GenDate.TicksPerDay, () => Mourners.Step(Comp));
                    waiting.party = WorldParty.All.FirstOrDefault(p => p.ID == waiting.record.partyId);
                    Expect(waiting.record.state == MourningState.Outbound && waiting.party != null, "M6 the timely burial expired while waiting");
                }
                finally { Cleanup(waiting); }
            });
            Run("M6 far", MakeCase(far: true, expect: false), c =>
                Expect(c.record?.state == MourningState.Done && c.record.partyId < 0, "M6 a home more than forty tiles away sent mourners" + Where(c.record, c.party)));
            Run("M6 parent elsewhere", MakeCase(withParent: true, parentElsewhere: true), ParentElsewhere);
            Run("M5 grave gone on the road", MakeCase(), c =>
            {
                c.grave.Destroy();
                Advance(1);
                Expect(c.record.state == MourningState.Done && c.party.phase == PartyPhase.Returning, "M5 the party did not turn back when the grave was gone" + Where(c.record, c.party));
                var home = c.town.GetComponent<CompSettlementLife>();
                var prior = (home.sickKind, home.sickSince);
                try
                {
                    (home.sickKind, home.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                    for (int i = 0; i < RoadSteps && !c.party.Destroyed && c.party.Tile != c.town.Tile; i++) c.party.StepForTest();
                    if (!c.party.Destroyed) c.party.StepForTest();
                    Expect(!c.party.Destroyed && c.party.Tile == c.town.Tile, "M5 mourners did not wait at the shut gate");
                }
                finally { (home.sickKind, home.sickSince) = prior; }
                if (!c.party.Destroyed) c.party.StepForTest();
                Expect(c.party.Destroyed, "M5 mourners still waiting after the town reopened");
            });
            Run("M5 grave gone at the visit", MakeCase(), c =>
            {
                if (!Walk(c, "M5")) return;
                Advance(1);
                c.grave.Destroy();
                Advance(1);
                ExpectNoVisitors(c.record);
                Expect(c.record.state == MourningState.Done && !c.record.effectsDone, "M5 the visit went on without its grave" + Where(c.record, c.party));
            });
            Run("M6 switched off", MakeCase(), SwitchedOff);
            Run("M7 wounded", MakeCase(), Wounded);
            Run("M7 both killed", MakeCase(), c =>
            {
                if (!Walk(c, "M7")) return;
                foreach (Pawn pawn in c.visitors) pawn.Kill(null);
                Advance(1);
                ExpectNoGift(c, "M7", "the visit of two dead mourners did not end without a gift");
            });
            Run("M3 tomb", Tomb(out CellRect inside), c => InTomb(c, inside));
            Run("M3 raid, then peace", MakeCase(), RaidThenPeace);
            Run("M3 raid for a day", MakeCase(), RaidForADay);
            Run("M7 downed at removal", MakeCase(), c =>
            {
                if (!Walk(c, "M7")) return;
                HealthUtility.DamageUntilDowned(c.visitors[0], allowBleedingWounds: false);
                Expect(Mourners.PrepareForRemoval(Comp) && Comp.lw_mournings.Count == 0, "M7 a downed mourner blocked the removal of the mod");
            });
            Run("M5 town razed", MakeCase(), c => // last: it takes the town beside the colony away
            {
                SettlementOps.Raze(c.town, Find.FactionManager.AllFactionsListForReading.First(f => f != c.town.Faction && FactionState.IsSimulated(f)));
                Advance(1);
                ExpectNoGift(c, "M5", "the fall of the home town did not end the visit");
            });
            negativesDone = true;
        }

        /// <summary>The mourners are no visiting group of their town: when they are gone nobody sets out from the colony, and the visit has paid once.</summary>
        private static void OneVisit(Case c)
        {
            if (!Walk(c, "M9")) return;
            Lord lord = Mourners.LordOf(c.record, c.map);
            Expect(Bridge.ContextOf(lord) == null, "M9 the mourners were taken for an ordinary visiting group");
            Faction people = c.town.Faction;
            CompSettlementLife life = c.town.GetComponent<CompSettlementLife>();
            life.fame = 0f;
            int goodwill = Mathf.Clamp(people.RelationWith(Faction.OfPlayer).baseGoodwill + people.CalculateAdjustedGoodwillChange(Faction.OfPlayer, 10), -100, 100);
            int Praised() => Comp.chronicle.entries.Count(e => e.defName == "LW_GuestsPraised" && e.factionA == people.loadID);
            int praisedBefore = Praised();
            HashSet<int> before = WorldParty.All.Select(p => p.ID).ToHashSet();
            for (int i = 0; i < 120 && (c.record.state == MourningState.AtGrave || c.visitors.Any(p => p.Spawned)); i++) Advance(1);
            ExpectGift(c, "M9", "an undisturbed visit brought no gift");
            Expect(!c.visitors.Any(p => p.Spawned) && !c.map.lordManager.lords.Contains(lord), $"M9 the mourners did not leave the map ({lord.CurLordToil?.GetType().Name ?? "no toil"})");
            Expect(!Comp.contexts.Any(x => x.lordId == lord.loadID), "M9 a context of the mourners' group stayed behind");
            Expect(!WorldParty.All.Any(p => !before.Contains(p.ID) && p.kind == LWPartyDefOf.LW_Visitors && p.Faction == people && !NpcVisits.Is(p) && p.deferredParms == null),
                "M9 the mourners went home a second time, as visitors who left the colony");
            // Hours have passed, so both may have drifted a little; a second reward would be 0.17 of fame.
            Expect(Mathf.Abs(life.fame - 0.2f) <= 0.08f, $"M9 the visit brought {life.fame} fame, not 0.2 once");
            int now = people.RelationWith(Faction.OfPlayer).baseGoodwill;
            Expect(Math.Abs(now - goodwill) <= 5, $"M9 goodwill is {now} after the visit, not about {goodwill}");
            Expect(Praised() == praisedBefore, "M9 the chronicle praises the stay of the mourners as if they had been guests");
        }

        private static void ParentElsewhere(Case c)
        {
            if (c.kin == null)
            {
                LWLog.Message("[LivingWorld:test] mourners case M6 parent elsewhere: SKIP, the people of the nearest town have no second town within forty tiles");
                return;
            }
            Expect(c.party?.Origin?.ID == c.kin.homeId && c.kin.homeId != c.town.ID, "M6 the party did not start at the parent's new town" + Where(c.record, c.party));
            if (Walk(c, "M6")) Expect(c.visitors.Contains(c.kin.pawn), "M6 the parent from another town did not come");
        }

        private static void SwitchedOff(Case c)
        {
            if (!Walk(c, "M6")) return;
            bool old = LivingWorldMod.Stored.warDead;
            ProgramState state = Current.ProgramState;
            try
            {
                LivingWorldMod.Stored.warDead = false;
                Current.ProgramState = ProgramState.Entry;
                LivingWorldMod.NotifyVisitSettingsChanged();
                Expect(c.record.state == MourningState.AtGrave, "M6 menu settings reached the previous game");
                Current.ProgramState = state;
                LivingWorldMod.NotifyVisitSettingsChanged();
                string reason = "LW_Mourner_Off".Translate(c.record.name.Named("NAME"), c.town.Label.Named("TOWN")).Resolve();
                Expect(Find.Archive.ArchivablesListForReading.OfType<Message>().Any(m => m.text == reason), "M6 switching off a visible visit gave no reason");
            }
            finally
            {
                Current.ProgramState = state;
                LivingWorldMod.Stored.warDead = old;
            }
            ExpectNoGift(c, "M6", "switching off the return of the war dead did not end the visit");
        }

        private static void Wounded(Case c)
        {
            if (!Walk(c, "M7")) return;
            // Their party can be home again long before they leave the grave.
            for (int i = 0; i < RoadSteps && !c.party.Destroyed; i++) c.party.StepForTest();
            Expect(c.party.Destroyed && c.record.state == MourningState.AtGrave, "M7 the party's return home ended the visit" + Where(c.record, c.party));
            c.visitors[0].TakeDamage(new DamageInfo(DamageDefOf.Cut, 4f));
            Stay(c);
            ExpectGift(c, "M7", "one wounded mourner stopped the visit");
        }

        /// <summary>A closed tomb as a player builds it: wooden walls round the grave and one door.</summary>
        private static Case Tomb(out CellRect inside)
        {
            inside = CellRect.Empty;
            var built = new List<Thing>();
            try
            {
                Map map = Neighbourhood.Home;
                // One free row more, in front of the door: behind a blocked door nobody can go in, and the mourners rightly stay outside.
                CellRect ground = OpenGround(map, 5, 7);
                var walls = new CellRect(ground.minX, ground.minZ + 1, 5, 6);
                inside = walls.ContractedBy(1);
                var door = new IntVec3(walls.minX + 2, 0, walls.minZ);
                foreach (IntVec3 cell in walls.EdgeCells.ToList())
                {
                    Thing part = GenSpawn.Spawn(ThingMaker.MakeThing(cell == door ? ThingDefOf.Door : ThingDefOf.Wall, ThingDefOf.WoodLog), cell, map);
                    part.SetFaction(Faction.OfPlayer);
                    built.Add(part);
                }
            }
            catch (Exception e) { problems.Add("M3 fixture tomb: " + e.GetBaseException().Message); }
            Case c = MakeCase(site: new IntVec3(inside.minX + 1, 0, inside.minZ + 1));
            c.extras.AddRange(built);
            return c;
        }

        private static void InTomb(Case c, CellRect inside)
        {
            if (!Walk(c, "M3")) return;
            bool wentIn = false;
            var seen = new List<string>();
            IntVec3 spot = c.visitors[0].GetLord()?.Graph.StartingToil.FlagLoc ?? IntVec3.Invalid;
            // Every tick: they stroll in and out between two checks of the visit.
            for (int i = 0; i < 64 * 250 && c.record.state == MourningState.AtGrave; i++)
            {
                Find.TickManager.DoSingleTick();
                wentIn |= c.visitors.Any(p => p.Spawned && inside.Contains(p.Position));
                if (Now % 1000 == 0) seen.Add(string.Join(" ", c.visitors.Select(p => $"{p.Position}:{p.CurJobDef?.defName}/{p.GetLord()?.CurLordToil?.GetType().Name}/{(p.CanReach(inside.CenterCell, PathEndMode.OnCell, Danger.Some) ? "way in" : "no way in")}")));
            }
            Expect(wentIn, $"M3 nobody went through the door of the tomb {inside}, grave {c.grave.Position}, gathering at {spot} [{string.Join(" | ", seen)}]" + Where(c.record, c.party));
            ExpectGift(c, "M3", "the visit to a closed tomb brought no gift");
        }

        private static List<Pawn> Raid(Case c)
        {
            Faction enemy = Find.FactionManager.AllFactionsListForReading.First(f => !f.IsPlayer && !f.defeated && !f.Hidden && !f.temporary
                && f.def.humanlikeFaction && f.HostileTo(Faction.OfPlayer));
            if (!RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 cell, c.map, 0f)) throw new InvalidOperationException("no way in for raiders");
            var raiders = new List<Pawn>();
            for (int i = 0; i < 2; i++)
            {
                Pawn pawn = TestPeople.New(Couriers.MemberKind(enemy.def) ?? enemy.RandomPawnKind(), enemy);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(cell, c.map, 3), c.map);
                raiders.Add(pawn);
                c.extras.Add(pawn);
            }
            LordMaker.MakeNewLord(enemy, new LordJob_AssaultColony(enemy), c.map, raiders);
            return raiders;
        }

        private static bool Held(Case c)
        {
            for (int i = 0; i < RoadSteps && c.party is { Destroyed: false, phase: PartyPhase.Outbound, Holding: false }; i++) c.party.StepForTest();
            bool held = c.party.holdState == ArrivalHold.Waiting && c.record.state == MourningState.Outbound && Mourners.LordOf(c.record, c.map) == null;
            Expect(held, "M3 a raid on the colony did not keep the mourners at the door" + Where(c.record, c.party));
            return held;
        }

        private static void RaidThenPeace(Case c)
        {
            List<Pawn> raiders = Raid(c);
            if (!Held(c)) return;
            foreach (Pawn pawn in raiders) pawn.Kill(null);
            Advance(ArrivalHolds.CheckTicks / 250 + 1);
            Lord lord = Mourners.LordOf(c.record, c.map);
            if (lord != null) c.visitors.AddRange(lord.ownedPawns);
            Expect(c.record.state == MourningState.AtGrave && c.visitors.Count == 2, "M3 the mourners did not come in after the raid" + Where(c.record, c.party));
        }

        private static void RaidForADay(Case c)
        {
            Raid(c);
            bool holds = LivingWorldMod.Settings.arrivalHolds;
            try
            {
                LivingWorldMod.Settings.arrivalHolds = false;
                if (!Held(c)) return;
                Later(ArrivalHolds.WaitTicks, () => c.party.StepForTest());
            }
            finally { LivingWorldMod.Settings.arrivalHolds = holds; }
            ExpectNoGift(c, "M3", "a raid that lasts a day did not send the mourners home");
            Expect(c.party.phase == PartyPhase.Returning && ArrivalLetters().Count == 0, "M3 the mourners did not go home quietly after a day at the door" + Where(c.record, c.party));
        }

        private static IEnumerable<string> Checks()
        {
            if (AutoTest.LoadSaveName != null) Expect(oldSaveChecked, "M8 the old-save case did not run");
            else Expect(completed && negativesDone && roadReloaded && graveReloaded,
                $"M1 not everything ran: stage {stage}, road save {roadReloaded}, grave save {graveReloaded}, visit {completed}, short cases {negativesDone}");
            return problems;
        }
    }
}
