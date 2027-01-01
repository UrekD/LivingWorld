using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld.Planet;
using RimWorld;
using Verse;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "spaceports": builds a powered spaceport (landing pad, beacon, power, conduits) at the start and expects
    /// visitors to come by shuttle (Spaceports' own arrivals, tagged by our contexts) instead of walking the world map.
    /// Plan "outposts": Vanilla Outposts Expanded outposts and ruins in founding and territory (see <see cref="OutpostCases"/>).
    /// Plan "compat": the mods that overlap Living World most, by group (CompatChecks.WaveC.cs).
    /// </summary>
    public static partial class CompatChecks
    {
        private static bool shuttleSeen, flown;
        private static int built;

        private static string PerfLogForeignInvokerCase()
        {
            const string name = "p1";
            MethodInfo prefix = AccessTools.Method(typeof(PerfLog), "Prefix");
            MethodBase known = AccessTools.Method(typeof(CompatChecks), nameof(PerfLogForeignInvokerCase));
            MethodBase unknown = AccessTools.Method(typeof(object), nameof(object.GetType));

            var fixture = new PerfLog.Slot("fixture");
            fixture.Add(17);
            PerfLog.Registration snapshot = PerfLog.Registration.Empty.WithSlot(known, fixture);
            int warned = 0, attempts = 0;
            Action warn = () => attempts++;
            void Sample(long start, MethodBase method) => PerfLog.RecordSample(snapshot, start, method, ref warned, warn);

            var prefixArgs = new object[] { null };
            long before = Stopwatch.GetTimestamp();
            prefix.Invoke(null, prefixArgs);
            long after = Stopwatch.GetTimestamp();
            long state = (long)prefixArgs[0];
            WChk(name, state > 0 && state >= before && state <= after, "the prefix timestamp fell outside the clock readings around the call");

            Sample(state, null);
            Sample(0L, null);
            WChk(name, attempts == 1, $"two invalid samples attempted {attempts} warnings, expected one");
            Sample(state, unknown);
            Sample(0L, known);
            Sample(long.MaxValue, known);
            WChk(name, fixture.Drain() == (17L, 1), "an invalid sample changed the fixture's ticks or calls");

            long minimumElapsed = Math.Max(1, Stopwatch.Frequency / 1000);
            Sample(Stopwatch.GetTimestamp() - minimumElapsed, known);
            (long ticks, int calls) = fixture.Drain();
            WChk(name, calls == 1 && ticks >= minimumElapsed, "a valid sample did not add one call and at least the known elapsed ticks");
            return null;
        }

        private static string ScatterFinalizerOwnershipCase()
        {
            const string name = "f1";
            FieldInfo open = AccessTools.Field(typeof(TownMaps), "open");
            object priorContext = open.GetValue(null);
            CompSettlementLife priorTown = TownMixScope.MapTown;
            var context = new TownMaps.Context();
            var town = new CompSettlementLife();
            var error = new InvalidOperationException("fixture");

            void Check(string source, Func<Exception, bool, Exception> finalize)
            {
                open.SetValue(null, context);
                TownMixScope.MapTown = town;
                Exception result = finalize(error, false); // The nested prefix never ran.
                WChk(name, ReferenceEquals(open.GetValue(null), context) && ReferenceEquals(TownMixScope.MapTown, town),
                    $"{source} finalizer cleared an outer scatter's context");
                WChk(name, ReferenceEquals(result, error), $"{source} finalizer replaced the incoming exception");

                finalize(error, true);
                WChk(name, open.GetValue(null) == null && TownMixScope.MapTown == null, $"{source} finalizer left its own context open");
            }

            try
            {
                Check("vanilla", Patch_GenStep_Settlement_ScatterAt.Finalizer);
                Check("KCSG", Patch_KcsgGenStep_ScatterAt.Finalizer);
            }
            finally
            {
                open.SetValue(null, priorContext);
                TownMixScope.MapTown = priorTown;
            }
            return null;
        }

        public static void Register()
        {
            AutoTest.BeforeSave.Add(RelationAudit.BeforeSave); // every plan: which relations point at pawns the save will not keep (a log line, never a problem)
            if (AutoTest.Plan == "compat")
            {
                RegisterWaveC();
                return;
            }
            if (AutoTest.Plan == "demands")
            {
                var problems = new List<string>();
                AutoTest.OnBegin.Add(() =>
                {
                    LivingWorldComponent comp = LivingWorldComponent.Instance;
                    comp.RebuildIndexes(seedMissing: true);
                    Map map = Find.CurrentMap;
                    Faction enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f) && f.HostileTo(Faction.OfPlayer) && Bridge.NearestSettlement(f, map.Tile) != null);
                    Faction friend = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f) && !f.HostileTo(Faction.OfPlayer) && !f.def.permanentEnemy);
                    if (enemy == null || friend == null)
                    {
                        problems.Add("no enemy/friend faction");
                        return;
                    }
                    Settlement near = Bridge.NearestSettlement(enemy, map.Tile);
                    // Tribute: refuse → a vendetta is scheduled.
                    ChoiceLetter_TributeDemand letter = Demands.ForceTribute(enemy, near, 300);
                    DiaOption refuse = letter.Choices.ToList()[1]; // [0] pay, [1] refuse, [2] postpone
                    int before = comp.revenge.Count;
                    refuse.action();
                    Log.Message($"[LivingWorld:test] demands: tribute refused, vendettas {before}->{comp.revenge.Count}");
                    if (comp.revenge.Count <= before) problems.Add("refusing tribute scheduled no vendetta");
                    // A letter that times out (or is dismissed) unanswered counts as a refusal.
                    comp.revenge.Clear();
                    ChoiceLetter_TributeDemand ignored = Demands.ForceTribute(enemy, near, 300);
                    Find.LetterStack.RemoveLetter(ignored);
                    Log.Message($"[LivingWorld:test] demands: tribute ignored, vendettas {comp.revenge.Count}");
                    if (comp.revenge.Count == 0) problems.Add("ignoring tribute scheduled no vendetta");
                    // Paying works from silver lying in the colony (no trade beacon), and the truce keeps the faction out of raids.
                    comp.revenge.Clear();
                    Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                    silver.stackCount = 400;
                    GenPlace.TryPlaceThing(silver, map.Center, map, ThingPlaceMode.Near);
                    int had = Demands.ColonySilver(map);
                    float treasury = comp.StateFor(enemy).treasury;
                    var interrupted = Demands.ForceTribute(enemy, near, 300).Choices.First();
                    DiplomacyChecks.BlockSilverSplit(() => interrupted.action());
                    interrupted.action();
                    if (comp.TributeTruce(enemy) || comp.StateFor(enemy).treasury != treasury || Demands.ColonySilver(map) != had)
                        problems.Add("interrupted tribute was credited or collected again");
                    ChoiceLetter_TributeDemand paid = Demands.ForceTribute(enemy, near, 300);
                    DiaOption pay = paid.Choices.ToList()[0];
                    if (pay.disabled) problems.Add("tribute: pay disabled with " + had + " silver on the map");
                    else pay.action();
                    bool truce = comp.TributeTruce(enemy);
                    var raidParms = new IncidentParms { target = map, points = 300f };
                    bool truceSource = ((IncidentWorker_RaidEnemy)IncidentDefOf.RaidEnemy.Worker).FactionCanBeGroupSource(enemy, raidParms);
                    Log.Message($"[LivingWorld:test] demands: paid, silver {had}->{Demands.ColonySilver(map)}, truce {truce}, still raid source {truceSource}, vendettas {comp.revenge.Count}");
                    if (Demands.ColonySilver(map) != had - 300) problems.Add("tribute: silver not taken");
                    if (!truce || truceSource) problems.Add("tribute: truce faction can still raid");
                    if (comp.revenge.Count > 0) problems.Add("tribute: paying scheduled a vendetta");
                    comp.SetTributeTruce(enemy, -1);
                    string terms = "LW_WarRequestText".Translate(friend.NameColored.Named("ASKER"), enemy.NameColored.Named("ENEMY"),
                        near.Label.Named("TARGET"), 500.Named("REWARD"), 30.Named("DAYS")).Resolve().StripTags();
                    if (!terms.Contains(enemy.Name + " still holds it") || !terms.Contains("25 goodwill") || !terms.Contains("changes hands"))
                        problems.Add("war request omits the owner or reward: " + terms);
                    // War request: the colony destroys the target → reward and chronicle.
                    Demands.ForceWarRequest(friend, near);
                    int chronicle = comp.chronicle.Count;
                    Demands.Notify_SettlementDestroyed(near.ID, enemy);
                    bool rewarded = comp.chronicle.Count > chronicle;
                    Log.Message($"[LivingWorld:test] demands: war request on {near.Label} for {friend.Name}: rewarded={rewarded}");
                    if (!rewarded) problems.Add("war request reward not given");
                    // ... but not when the town had changed hands meanwhile.
                    Demands.ForceWarRequest(friend, near);
                    chronicle = comp.chronicle.Count;
                    Demands.Notify_SettlementDestroyed(near.ID, friend);
                    if (comp.chronicle.Count > chronicle) problems.Add("war request rewarded for a town the asker held");
                    // A request whose target changed hands lapses without blame.
                    Settlement other = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction == enemy && s != near && SettlementOps.CanFall(s));
                    if (other != null)
                    {
                        Demands.ForceWarRequest(friend, other);
                        int gw = friend.PlayerGoodwill;
                        SettlementOps.Capture(other, friend);
                        comp.warRequests[comp.warRequests.Count - 1].deadlineTicks = Find.TickManager.TicksGame - 1;
                        Demands.DailyCheck(comp);
                        Log.Message($"[LivingWorld:test] demands: request on {other.Label} after capture: goodwill {gw}->{friend.PlayerGoodwill}, pending {comp.warRequests.Count}");
                        if (friend.PlayerGoodwill < gw) problems.Add("war request: blamed for a town that changed hands");
                    }
                    // Preparing the save for removal switches this save off, not the player's settings, and removes every
                    // letter of the mod (an audience here) from the stack and the archive.
                    if (friend.leader != null && comp.StateFor(friend)?.settlements.Count > 0) RulerAudience.Open(friend.leader, friend, comp.StateFor(friend).settlements[0].Settlement);
                    LivingWorldMod.PrepareForRemoval();
                    if (Find.LetterStack.LettersListForReading.Any(l => l is ChoiceLetter_RulerAudience) || Find.Archive.ArchivablesListForReading.Any(a => a is ChoiceLetter_RulerAudience))
                        problems.Add("prepare for removal: an audience letter is left");
                    bool off = !LivingWorldMod.Settings.simulateEconomy && !LivingWorldMod.Settings.worldParties;
                    if (PlayerDiplomacy.CannotSend(friend) == null) problems.Add("prepare for removal: envoys can still be sent");
                    comp.preparedForRemoval = false;
                    bool back = LivingWorldMod.Settings.simulateEconomy && LivingWorldMod.Settings.worldParties;
                    Log.Message($"[LivingWorld:test] demands: prepared for removal off={off}, re-enabled={back}");
                    if (!off || !back) problems.Add("prepare for removal: per-save switch broken");
                });
                // A raid party already marching when tribute is paid turns back on arrival.
                bool bandChecked = false;
                AutoTest.Hourly.Add(() =>
                {
                    if (bandChecked) return;
                    WorldParty band = WorldParty.All.FirstOrDefault(p => RaidBands.Is(p.kind) && p.deferredParms != null && p.Faction != null);
                    if (band == null) return;
                    bandChecked = true;
                    LivingWorldComponent comp = LivingWorldComponent.Instance;
                    comp.SetTributeTruce(band.Faction, Find.TickManager.TicksGame + GenDate.TicksPerDay * 10);
                    bool done = band.kind.Worker.ArrivedAtDestination(band);
                    Log.Message($"[LivingWorld:test] demands: raid party of {band.Faction.Name} under truce: raided={done} returning={band.phase == PartyPhase.Returning}");
                    if (done || band.deferredParms != null) problems.Add("tribute truce: a marching raid party still raided");
                    comp.SetTributeTruce(band.Faction, -1);
                });
                AutoTest.Checks.Add(() => problems);
                return;
            }
            if (AutoTest.Plan == "refugees")
            {
                AutoTest.OnBegin.Add(() =>
                {
                    Map map = Find.CurrentMap;
                    Settlement near = Find.WorldObjects.Settlements.Where(s => s.Faction != null && !s.Faction.IsPlayer)
                        .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(map.Tile, s.Tile)).FirstOrDefault();
                    Refugees.Notify_Disaster(near, razed: true, force: true);
                    Log.Message($"[LivingWorld:test] refugees: disaster at {near?.Label} ({(near == null ? -1f : Find.WorldGrid.ApproxDistanceInTiles(map.Tile, near.Tile)):F1} tiles, history {SimClock.InHistory}, home {Find.AnyPlayerHomeMap != null}), pending {LivingWorldComponent.Instance.refugees.Count}");
                });
                AutoTest.Checks.Add(() => Refugees.StatQuests > 0 ? new string[0] : new[] { "no refugee quest" });
                return;
            }
            if (AutoTest.Plan == "outposts")
            {
                RegisterOutposts();
                return;
            }
            if (AutoTest.Plan != "spaceports") return;
            AutoTest.OnBegin.Add(BuildSpaceport);
            AutoTest.Hourly.Add(() =>
            {
                Map map = Find.AnyPlayerHomeMap;
                // Once the port has power: a visit from a spacefaring faction, which Spaceports flies in.
                if (!flown && map != null && Find.TickManager.TicksGame > GenDate.TicksPerHour * 6)
                {
                    flown = true;
                    Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => !x.IsPlayer && !x.Hidden && !x.defeated
                        && x.def.techLevel >= TechLevel.Industrial && !x.HostileTo(Faction.OfPlayer) && !x.def.pawnGroupMakers.NullOrEmpty());
                    if (f != null)
                    {
                        IncidentParms visit = StorytellerUtility.DefaultParmsNow(IncidentDefOf.VisitorGroup.category, map);
                        visit.faction = f;
                        visit.points = 150f;
                        Log.Message($"[LivingWorld:test] spaceports: visit by {f.Name} ({f.def.techLevel}): {IncidentDefOf.VisitorGroup.Worker.TryExecute(visit)}");
                    }
                }
                if (map != null && Find.TickManager.TicksGame % (GenDate.TicksPerHour * 6) < GenDate.TicksPerHour && Find.TickManager.TicksGame < GenDate.TicksPerDay * 2) Diagnose(map);
                if (map != null && map.listerThings.AllThings.Any(t => t.def.defName.StartsWith("Spaceports_Shuttle") && t.def.defName != "Spaceports_ShuttleLandingPad"))
                {
                    if (!shuttleSeen) Log.Message("[LivingWorld:test] spaceports: a shuttle landed");
                    shuttleSeen = true;
                }
            });
            AutoTest.Checks.Add(Checks);
        }

        private static void BuildSpaceport()
        {
            Map map = Find.CurrentMap;
            // An open, unroofed spot near the colony for the 16x7 spaceport.
            IntVec3 c = map.Center;
            CellFinder.TryFindRandomCellNear(map.Center, map, 40, x => Clear(map, x), out c);
            // Power first: consumers connect to transmitters that exist when they spawn.
            Spawn(map, "VanometricPowerCell", c + new IntVec3(-6, 0, 0), Rot4.North);
            Spawn(map, "VanometricPowerCell", c + new IntVec3(-6, 0, 2), Rot4.North);
            Spawn(map, "VanometricPowerCell", c + new IntVec3(-6, 0, -2), Rot4.North);
            for (int x = -7; x <= 8; x++) Spawn(map, "PowerConduit", c + new IntVec3(x, 0, 3), Rot4.North);
            Spawn(map, "Spaceports_ShuttleLandingPad", c, Rot4.North);
            Spawn(map, "Spaceports_Beacon", c + new IntVec3(6, 0, 1), Rot4.North);
            System.Type modType = AccessTools.TypeByName("Spaceports.SpaceportsMod"), settingsType = AccessTools.TypeByName("Spaceports.SpaceportsSettings");
            Mod mod = LoadedModManager.ModHandles.FirstOrDefault(m => m.GetType() == modType);
            if (mod != null && settingsType != null)
            {
                object settings = AccessTools.Method(typeof(Mod), nameof(Mod.GetSettings)).MakeGenericMethod(settingsType).Invoke(mod, null);
                Traverse t = Traverse.Create(settings);
                t.Field("hospitalityChance").SetValue(1f);
                t.Field("visitorFrequencyDays").SetValue(0.5f);
                t.Field("airspaceLockdown").SetValue(false);
            }
            // A fed colony doesn't smash its own landing pad in a tantrum.
            Thing meals = ThingMaker.MakeThing(ThingDefOf.MealSurvivalPack);
            meals.stackCount = 60;
            GenPlace.TryPlaceThing(meals, map.mapPawns.FreeColonistsSpawned.First().Position, map, ThingPlaceMode.Near);
            Log.Message($"[LivingWorld:test] spaceports: built {built} buildings, settings {(mod != null ? "set" : "not found")}, wouldFly={SpaceportsCompat.WouldFly(map, Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => !f.IsPlayer && f.def.techLevel >= TechLevel.Industrial && !f.HostileTo(Faction.OfPlayer)))}");
        }

        private static bool Clear(Map map, IntVec3 center)
        {
            foreach (IntVec3 x in CellRect.CenteredOn(center, 9, 5))
                if (!x.InBounds(map) || x.Roofed(map) || !x.Standable(map) || x.GetEdifice(map) != null) return false;
            return true;
        }

        /// <summary>Asks Spaceports itself why shuttles can or cannot land.</summary>
        private static void Diagnose(Map map)
        {
            System.Type utils = AccessTools.TypeByName("Spaceports.Utils");
            Building pad = map.listerBuildings.allBuildingsColonist.FirstOrDefault(b => b.def.defName == "Spaceports_ShuttleLandingPad");
            Building beacon = map.listerBuildings.allBuildingsColonist.FirstOrDefault(b => b.def.defName == "Spaceports_Beacon");
            object Call(object target, string name) => target == null ? "-" : AccessTools.Method(target.GetType(), name)?.Invoke(target, null) ?? "?";
            object clear = utils == null ? "-" : AccessTools.Method(utils, "CheckIfClearForLanding")?.Invoke(null, new object[] { map, 1 });
            Log.Message($"[LivingWorld:test] spaceports diag: clearForLanding={clear} padAvailable={Call(pad, "IsAvailable")} padPowered={Call(pad, "IsPowered")} " +
                        $"padUnroofed={Call(pad, "IsUnroofed")} beaconPower={beacon?.GetComp<CompPowerTrader>()?.PowerOn} padNet={pad?.GetComp<CompPowerTrader>()?.PowerNet != null}");
        }

        private static void Spawn(Map map, string defName, IntVec3 cell, Rot4 rot)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                Log.Warning($"[LivingWorld:test] spaceports: no def {defName}");
                return;
            }
            Thing t = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            t.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(t, cell, map, rot, WipeMode.Vanish);
            built++;
        }

        private static IEnumerable<string> Checks()
        {
            if (built < 3) yield return $"spaceport not built ({built} buildings)";
            if (!shuttleSeen) yield return "no shuttle landed at the spaceport";
            if (Bridge.StatVisitLords == 0) yield return "no visiting group arrived";
        }

        // ---- Plan "outposts": Vanilla Outposts Expanded ----

        private static readonly List<string> outpostProblems = new List<string>();
        private static int outpostCases, outpostCasesTotal, warBandsBefore;
        private static bool bandSeen, outpostsSkipped;
        private static readonly List<(int id, int tile, int pawns)> outpostsSaved = new List<(int, int, int)>();
        private static readonly List<PlanetTile> tileBuf = new List<PlanetTile>();

        private static void RegisterOutposts()
        {
            AutoTest.OnBegin.Add(() =>
            {
                // Soft dependency: without VOE there is nothing to test, and the plan passes.
                if (!OutpostsCompat.Active)
                {
                    outpostsSkipped = true;
                    Log.Message("[LivingWorld:outposts] SKIP Vanilla Outposts Expanded not active");
                    return;
                }
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                comp.RebuildIndexes(seedMissing: true);
                warBandsBefore = Bridge.StatWarBands;
                FoundingCases(comp);
                TerritoryCase(comp);
                Territory.Rebuild(comp);
            });
            // Case 5: the first storyteller raid of the run (BridgeChecks fires it) still sends its band at the colony with an
            // outpost in the world; the outpost holds no map and is not a target.
            AutoTest.Hourly.Add(() =>
            {
                Map home = Find.AnyPlayerHomeMap;
                if (outpostsSkipped || bandSeen || home == null) return;
                if (WorldParty.All.Any(p => RaidBands.Is(p.kind) && p.Destination != null && p.Destination.Tile == home.Tile)) bandSeen = true;
            });
            AutoTest.BeforeSave.Add(() =>
            {
                if (outpostsSkipped) return;
                outpostsSaved.Clear();
                foreach (WorldObject o in OutpostsCompat.Outposts()) outpostsSaved.Add((o.ID, o.Tile.tileId, OccupantCount(o)));
                Log.Message($"[LivingWorld:test] outposts: {outpostsSaved.Count} before save");
            });
            AutoTest.AfterReload.Add(() =>
            {
                if (outpostsSkipped) return;
                // Case 6: the outposts came back with their tile and occupants, and the rebuilt territory lists them.
                var bad = new List<string>();
                if (outpostsSaved.Count == 0) bad.Add("no outpost was saved");
                foreach ((int id, int tile, int pawns) in outpostsSaved)
                {
                    WorldObject o = OutpostsCompat.Outposts().FirstOrDefault(x => x.ID == id);
                    if (o == null) bad.Add($"outpost {id} did not survive the reload");
                    else if (o.Tile.tileId != tile || OccupantCount(o) != pawns) bad.Add($"outpost {id} came back changed (tile {tile}->{o.Tile.tileId}, occupants {pawns}->{OccupantCount(o)})");
                    else if (LivingWorldMod.Settings.borders && Territory.OwnerOf(o.Tile) != o) bad.Add($"outpost {id} is not in the rebuilt territory");
                }
                FinishCase(bad, "save/reload");
            });
            AutoTest.Checks.Add(() =>
            {
                if (outpostsSkipped) return Enumerable.Empty<string>();
                var bad = new List<string>();
                if (!bandSeen) bad.Add("no raid party set out for the colony");
                if (Bridge.StatWarBands <= warBandsBefore) bad.Add("the storyteller raid dispatched no raid party");
                foreach (WorldObject o in OutpostsCompat.Outposts())
                    if (o is MapParent mp && mp.HasMap) bad.Add($"outpost {o.ID} generated a map");
                FinishCase(bad, "raid sanity");
                Log.Message($"[LivingWorld:outposts] cases={outpostCases}/{outpostCasesTotal}");
                return outpostProblems.Concat(outpostCases == outpostCasesTotal ? new string[0] : new[] { $"outposts: {outpostCases}/{outpostCasesTotal} cases passed" });
            });
        }

        private static int OccupantCount(WorldObject outpost) => Traverse.Create(outpost).Property("PawnCount").GetValue<int>();

        /// <summary>One case done: no problems means it passed; problems are kept for the verdict and logged.</summary>
        private static void FinishCase(List<string> bad, string name)
        {
            outpostCasesTotal++;
            if (bad.Count == 0) outpostCases++;
            foreach (string b in bad)
            {
                outpostProblems.Add($"outposts ({name}): {b}");
                Log.Message($"[LivingWorld:test] outposts ({name}): FAIL {b}");
            }
            if (bad.Count == 0) Log.Message($"[LivingWorld:test] outposts ({name}): ok");
        }

        /// <summary>An outpost the way VOE's Dialog_CreateCamp makes one: made from its def, named, placed, flown by the player. No occupants unless asked.</summary>
        private static WorldObject MakeOutpost(PlanetTile tile, string name, bool withPawn, List<string> bad)
        {
            WorldObject o = WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("Outpost_Farming"));
            o.Tile = tile;
            o.SetFaction(Faction.OfPlayer);
            Traverse.Create(o).Field("Name").SetValue(name);
            Find.WorldObjects.Add(o);
            if (withPawn)
            {
                // An empty outpost abandons itself on its first tick; the occupant is added through VOE's own AddPawn.
                Pawn pawn = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                LivingWorldComponent world = LivingWorldComponent.Instance;
                var saved = world.lw_ward;
                var ward = new WardRecord { state = WardState.Staying, pawn = pawn };
                try
                {
                    world.lw_ward = new List<WardRecord> { ward };
                    object[] args = { null, pawn, null };
                    var check = OutpostsCompat.OutpostType.Assembly.GetType("Outposts.Utils").GetMethod("CanAddPawn");
                    if ((bool)check.Invoke(null, args) || args[2] as string != "LW_Ward_NoOutpost".Translate().Resolve())
                        bad.Add("a guest heir was not refused with a reason");
                }
                finally { world.lw_ward = saved; }
                if (!(bool)AccessTools.Method(OutpostsCompat.OutpostType, "AddPawn").Invoke(o, new object[] { pawn })) bad.Add("VOE refused the outpost's occupant");
                ward.house = "Test";
                var fetch = AccessTools.Method(typeof(Wards), "SendRiders");
                fetch.Invoke(null, new object[] { world, ward, null });
                if (ward.warnedOutpost != o.ID || ward.partyId >= 0) bad.Add("pickup did not identify the occupied outpost");
            }
            return o;
        }

        private static void RemoveObject(WorldObject o)
        {
            if (o != null && !o.Destroyed) o.Destroy();
        }

        private static DestroyedSettlement MakeRuin(PlanetTile tile, Faction faction)
        {
            var ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.DestroyedSettlement);
            ruin.Tile = tile;
            ruin.SetFaction(faction);
            Find.WorldObjects.Add(ruin);
            return ruin;
        }

        /// <summary>A tile 3 to 12 tiles from the town where a ruin may be resettled by its faction: free, reachable, valid, open to it.</summary>
        private static bool FindRuinTile(Settlement town, out PlanetTile tile)
        {
            tile = PlanetTile.Invalid;
            Territory.PassableWithin(town.Tile, 16, tileBuf);
            foreach (PlanetTile t in tileBuf)
            {
                float d = Find.WorldGrid.ApproxDistanceInTiles(town.Tile, t);
                if (d < 3f || d > 12f || Find.WorldObjects.AnyWorldObjectAt(t) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)) continue;
                if (!TileFinder.IsValidTileForNewSettlement(t) || !Find.WorldReachability.CanReach(town.Tile, t) || !Territory.CanFound(town.Faction, t)) continue;
                tile = t;
                return true;
            }
            return false;
        }

        /// <summary>Cases 1 to 3 (1 and 2 for an outpost and for another map parent) on the first NPC town where the control (a bare ruin is the founding site) holds.</summary>
        private static void FoundingCases(LivingWorldComponent comp)
        {
            Territory.Rebuild(comp);
            var ruinBranch = new List<string>();
            var ruinOther = new List<string>();
            var settle = new List<string>();
            var settleOther = new List<string>();
            var control = new List<string>();
            int tried = 0;
            bool done = false;
            foreach (Settlement town in Find.WorldObjects.Settlements.Where(s => s.Faction != null && !s.Faction.IsPlayer && FactionState.IsSimulated(s.Faction)).ToList())
            {
                if (tried >= 12 || done) break;
                if (!FindRuinTile(town, out PlanetTile at)) continue;
                tried++;
                done = FoundingOn(comp, town, at, ruinBranch, ruinOther, settle, settleOther, control);
            }
            if (!done)
                foreach (List<string> bad in new[] { ruinBranch, ruinOther, settle, settleOther, control })
                    bad.Add("no town with a usable ruin site was found");
            FinishCase(ruinBranch, "ruin branch, outpost");
            FinishCase(ruinOther, "ruin branch, other map parent");
            FinishCase(settle, "settle, outpost");
            FinishCase(settleOther, "settle, other map parent");
            FinishCase(control, "control, no outpost");
            Territory.Rebuild(comp);
        }

        /// <summary>The founding cases on one ruin; false (nothing recorded) when the town's site search does not pick the bare ruin first.</summary>
        private static bool FoundingOn(LivingWorldComponent comp, Settlement town, PlanetTile at, List<string> ruinBranch, List<string> ruinOther, List<string> settle, List<string> settleOther, List<string> control)
        {
            DestroyedSettlement ruin = MakeRuin(at, town.Faction);
            Settlement made = null;
            WorldObject blocker = null;
            // Case 3 founds a real town: its ruler progress, chronicle entry and counter are put back afterwards (as FaithChecks does).
            int lastId = comp.chronicle.entries.Count == 0 ? 0 : comp.chronicle.entries[comp.chronicle.entries.Count - 1].id;
            int goal = comp.StateFor(town.Faction)?.goalProgress ?? 0, settled = Expansion.StatSettled;
            try
            {
                // The control first: another ruin found before this one makes the town no use.
                if (!Expansion.TryFindSite(town.Faction, town.Tile, out PlanetTile site) || site != at) return false;
                // Case 1: an outpost on the ruin takes it off the list.
                blocker = MakeOutpost(at, "Test outpost A", withPawn: false, settle);
                if (Expansion.TryFindSite(town.Faction, town.Tile, out site) && site == at) ruinBranch.Add($"the site search still picks the ruin at tile {at.tileId} with an outpost on it");
                // Case 2: settlers arriving at that ruin turn back, the ruin stays.
                int rejected = Expansion.StatSettleRejected;
                made = Expansion.Settle(comp, town.Faction, null, at, 5f);
                if (made != null) settle.Add("settlers founded a town on an outpost");
                if (ruin.Destroyed || !ruin.Spawned) settle.Add("the ruin under the outpost was destroyed");
                if (Expansion.StatSettleRejected != rejected + 1) settle.Add("the rejection was not counted");
                if (Find.WorldObjects.Settlements.Any(s => s.Tile == at)) settle.Add("a settlement stands on the outpost's tile");
                RemoveObject(made);
                made = null;
                RemoveObject(blocker);
                if (ruin.Destroyed) ruin = MakeRuin(at, town.Faction);
                // Cases 1b and 2b: the guards do not rest on the outpost rule. Any other map parent counts, here a site that the stale
                // territory snapshot knows nothing about (a rebuild would close the tile before the guards run).
                blocker = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Site);
                blocker.Tile = at;
                blocker.SetFaction(null);
                Find.WorldObjects.Add(blocker);
                if (Expansion.TryFindSite(town.Faction, town.Tile, out site) && site == at) ruinOther.Add($"the site search still picks the ruin at tile {at.tileId} with a site on it");
                made = Expansion.Settle(comp, town.Faction, null, at, 5f);
                if (made != null) settleOther.Add("settlers founded a town on a site");
                if (ruin.Destroyed || !ruin.Spawned) settleOther.Add("the ruin under the site was destroyed");
                RemoveObject(made);
                made = null;
                RemoveObject(blocker);
                if (ruin.Destroyed) ruin = MakeRuin(at, town.Faction);
                // Case 3: the same ruin with nothing on it is still found and settled, so the guard is what stopped the rest.
                if (!Expansion.TryFindSite(town.Faction, town.Tile, out site) || site != at) control.Add("the bare ruin is not the founding site");
                made = Expansion.Settle(comp, town.Faction, null, at, 5f);
                if (made == null) control.Add("settlers could not resettle the bare ruin");
                else if (made.Tile != at) control.Add("the new town is not on the ruin's tile");
                return true;
            }
            finally
            {
                RemoveObject(made);
                RemoveObject(blocker);
                RemoveObject(ruin);
                if (comp.StateFor(town.Faction) is FactionState fs) fs.goalProgress = goal;
                comp.chronicle.entries.RemoveAll(e => e.id > lastId);
                Expansion.StatSettled = settled;
                comp.RebuildIndexes(seedMissing: false);
            }
        }

        /// <summary>Case 4: an outpost inside an NPC town's land keeps its tile, and the tile next to it is closed to founding. The outpost stays (with an occupant) for the rest of the run.</summary>
        private static void TerritoryCase(LivingWorldComponent comp)
        {
            var bad = new List<string>();
            Territory.Rebuild(comp);
            TerritorySnapshot snap = Territory.Current;
            PlanetLayer surface = Find.WorldGrid.Surface;
            if (snap == null)
            {
                bad.Add("borders are off, no territory to check");
                FinishCase(bad, "territory");
                return;
            }
            foreach (int t in snap.Claimed)
            {
                if (!(snap.sources[snap.SourceIndexAt(t)].obj is Settlement town) || town.Faction == null || town.Faction.IsPlayer || !FactionState.IsSimulated(town.Faction) || t == town.Tile.tileId) continue;
                var at = new PlanetTile(t, surface);
                if (Find.WorldObjects.AnyWorldObjectAt(at) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(at)) continue;
                // A neighbour that is the town's land, empty, and open to the town's faction as things stand.
                surface.GetTileNeighbors(at, tileBuf);
                PlanetTile next = PlanetTile.Invalid;
                foreach (PlanetTile n in tileBuf)
                    if (snap.SourceIndexAt(n.tileId) == snap.SourceIndexAt(t) && !Find.WorldObjects.AnyWorldObjectAt(n) && Territory.CanFound(town.Faction, n))
                    {
                        next = n;
                        break;
                    }
                if (!next.Valid) continue;
                WorldObject outpost = MakeOutpost(at, "Test outpost B", withPawn: true, bad);
                Territory.Rebuild(comp);
                if (Territory.OwnerOf(at) != outpost) bad.Add($"tile {at.tileId} is owned by {Territory.OwnerOf(at)?.Label ?? "nobody"}, not by the outpost");
                if (Territory.FactionOf(at) != Faction.OfPlayer) bad.Add($"the outpost's tile reads as {Territory.FactionOf(at)?.Name ?? "no faction"}'s");
                if (Territory.CanFound(town.Faction, at)) bad.Add("the outpost's own tile is open to founding");
                if (Territory.CanFound(town.Faction, next)) bad.Add($"tile {next.tileId} next to the outpost is open to {town.Faction.Name}");
                FinishCase(bad, "territory");
                return;
            }
            bad.Add("no tile in an NPC town's land with a free neighbour was found");
            FinishCase(bad, "territory");
        }
    }
}
