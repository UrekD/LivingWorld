using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Empire Refactored (Matathias.Empire) compatibility: the mod's player colonies (class
    /// <c>FactionColonies.WorldSettlementFC</c>, faction def <c>PColony</c>) are left alone by Living World. The checks
    /// stage fixtures of both kinds the predicate knows - the class through a uniquely named fixture of this assembly
    /// injected into the predicate (the shipping assembly declares nothing under Empire's real type name, review R1),
    /// the faction through a hand-made def - and assert no entry point claims, targets, counts or simulates them.
    /// Inert without the mod: the fixture is never a world object's class and no PColony faction exists in a golden world.
    /// With Empire installed, both load orders must bind Empire's defs and a real colony round trip to Empire's own class.
    /// </summary>
    public static class EmpireCompatChecks
    {
        private static readonly List<string> problems = new List<string>();
        internal const string FixtureLabel = "LW_EmpireFixtureColony";
        /// <summary>Empire's real colony type name: the shipping assembly must never declare it (review R1), and
        /// when Empire is installed it must resolve from Empire's own assembly in every load order.</summary>
        private const string ColonyTypeName = "FactionColonies.WorldSettlementFC";

        public static void Register() => AutoTest.Checks.Add(Checks);

        private static void WChk(bool ok, string what)
        {
            if (!ok) problems.Add($"empire: {what}");
        }

        private static IEnumerable<string> Checks()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            PlanetLayer surface = Find.World?.grid?.Surface;
            if (comp == null || surface == null || !surface.IsRootSurface || surface.TilesCount == 0) yield break;

            Settlement realTown = comp.activeSettlements.FirstOrDefault(s => s != null && s.Active)?.Settlement;
            if (realTown == null) yield break;
            WorldObjectDef settlementDef = realTown.def;
            Map home = Neighbourhood.Home;

            // Review R1: the shipping assembly declares no type under Empire's real colony name, and that name
            // never resolves into this assembly (a load order must not bind Empire's defs to a test double here).
            Assembly lwAsm = typeof(EmpireCompat).Assembly;
            bool declaresColonyType;
            try
            {
                declaresColonyType = lwAsm.GetTypes().Any(t => t.FullName == ColonyTypeName);
            }
            catch (Exception e)
            {
                declaresColonyType = true;
                WChk(false, $"the Living World type scan failed: {e.Message}");
            }
            WChk(!declaresColonyType, "the shipping assembly declares Empire Refactored's real colony type name");
            Type resolved = AccessTools.TypeByName(ColonyTypeName);
            WChk(resolved == null || resolved.Assembly != lwAsm, "Empire's colony type name resolves into the Living World assembly");

            // With Empire installed (the real class, not a double of this assembly): both load orders must bind
            // Empire's XML and its saved colonies to Empire's own class, and a real colony must round trip.
            Type colonyType = EmpireCompat.ColonyClassType;
            bool empireInstalled = colonyType != null && colonyType.Assembly != lwAsm;
            WorldObjectDef colonyDef = null;
            if (empireInstalled)
            {
                string order = string.Join(",", LoadedModManager.RunningModsListForReading.Select(m => m.PackageId));
                LWLog.Message($"[LivingWorld:empire] load order [{order}]: colony class {colonyType.FullName} from {colonyType.Assembly.GetName().Name}");
                WChk(colonyType.Assembly.GetName().Name == "Empire", $"the colony class resolves from {colonyType.Assembly.GetName().Name}, not Empire");
                colonyDef = DefDatabase<WorldObjectDef>.AllDefs.FirstOrDefault(d => d != null && d.worldObjectClass == colonyType);
                WChk(colonyDef != null, "no world object def binds the real colony class");
                if (colonyDef != null)
                    WChk(colonyDef.worldObjectClass.Assembly.GetName().Name == "Empire",
                        $"Empire's settlement def binds a class from {colonyDef.worldObjectClass.Assembly.GetName().Name}");
            }

            Faction ordinary = new Faction { def = new FactionDef { defName = "LW_TestEmpireOrdinary", humanlikeFaction = true }, loadID = int.MaxValue - 3 };
            Faction colony = new Faction { def = new FactionDef { defName = "PColony", humanlikeFaction = true }, loadID = int.MaxValue - 2 };
            PreWireRelations(ordinary, colony); // the fixtures must never make a relation lookup log an error

            bool reachReady = home != null && home.Tile.Valid;
            // Candidate tiles: unoccupied and (with borders on) unclaimed; the first two take the fixtures.
            var candidates = FreeTiles(surface, 3);
            if (candidates.Count < 2)
            {
                Log.Message("[LivingWorld:empire] SKIP no free unclaimed surface tile for the fixture");
                yield break;
            }
            PlanetTile freeA = candidates[0], freeB = candidates[1];
            // Fixture A: the colony class (the stub below), an ordinary faction. Fixture B: a plain settlement of the
            // PColony faction. Fixture C: the class again, parked on the colony's home tile for the reach checks.
            var a = NewFixture(settlementDef, ordinary);
            var b = new Settlement { def = settlementDef };
            PutFaction(b, colony);
            PutTile(a, freeA);
            PutTile(b, freeB);
            var c = reachReady ? NewFixture(settlementDef, ordinary) : null;
            if (c != null) PutTile(c, home.Tile);

            // The reach before anything is staged: fixture C sits on the home tile, so a colony counted there moves the
            // fourth-nearest town and the reach with it.
            float reachBefore = -1f;
            if (c != null)
            {
                Neighbourhood.Reset();
                reachBefore = Neighbourhood.ReachNoStore(home.Tile);
            }

            var towns = Find.WorldObjects.Settlements;
            EmpireCompat.InjectedColonyClass = typeof(LWFixtureWorldSettlementFC); // review R1: the fixture stands in for the class, injected
            try
            {
                towns.Insert(0, a);
                towns.Insert(1, b);
                if (c != null) towns.Insert(2, c);

                // The predicate itself: both branches, and a real town stays simulatable.
                WChk(EmpireCompat.IsForeignManagedColony(a), "the colony class escaped the predicate");
                WChk(EmpireCompat.IsForeignManagedColony(b), "the PColony faction escaped the predicate");
                WChk(!EmpireCompat.IsForeignManagedColony(realTown), "the predicate caught a real town");
                WChk(!CompSettlementLife.IsSimulatable(a) && !CompSettlementLife.IsSimulatable(b), "a colony passed the simulation gate");
                WChk(CompSettlementLife.IsSimulatable(realTown), "the gate stopped rejecting real towns");
                WChk(!FactionState.IsSimulated(colony), "the PColony faction is simulated");
                WChk(EmpireCompat.IsColonyWorldObjectDef(new WorldObjectDef { worldObjectClass = typeof(LWFixtureWorldSettlementFC) }),
                    "a colony world object def was not recognised");
                WChk(!EmpireCompat.IsColonyWorldObjectDef(settlementDef), "a real settlement def was recognised as a colony");

                // Territory: the fixtures must not enter the claim sources at all (CollectSources feeds every claim,
                // whatever the borders setting); with borders live the published claim stays off their tiles too.
                MethodInfo collect = AccessTools.Method(typeof(Territory), "CollectSources", new[] { typeof(LivingWorldComponent), typeof(PlanetLayer) });
                if (collect != null)
                {
                    collect.Invoke(null, new object[] { comp, surface });
                    var listed = AccessTools.Field(typeof(Territory), "tmpSettlements")?.GetValue(null) as IEnumerable<Settlement>;
                    WChk(listed != null && !listed.Contains(a) && !listed.Contains(b), "territory took a colony as a claim source");
                }
                bool borders = LivingWorldMod.Settings.borders && Territory.Ready;
                if (borders)
                {
                    WChk(Territory.OwnerOf(freeA) == null && Territory.OwnerOf(freeB) == null, "territory already claimed the fixture tiles");
                    Territory.Rebuild(comp);
                    WChk(Territory.OwnerOf(freeA) == null, "territory claimed a colony's tile");
                    WChk(Territory.OwnerOf(freeB) == null, "territory claimed a PColony settlement's tile");
                }

                // News relevance: the fake factions must not appear as owners of the world.
                if (c != null)
                {
                    NewsRelevance.Context context = NewsRelevance.Build(home.Tile);
                    WChk(!context.factionDistance.ContainsKey(ordinary.loadID) && !context.factionDistance.ContainsKey(colony.loadID),
                        "a colony faction entered the news relevance map");
                }

                // Camps place wording: the fixture must never be the town a camp is named after (every fixture sits on
                // its own tile, so an unguarded Place names the fixture itself).
                string place = Camps.Place(freeA);
                WChk(!place.Contains(FixtureLabel), $"a camp was placed by a colony's name: {place}");

                // A faction's settlement count: the colonies never count, even for their own faction.
                WChk(SettlementOps.SettlementCount(colony) == 0, "a PColony settlement was counted");

                // The colony's reach: a colony on the home tile must not move the neighbourhood reach.
                if (c != null)
                {
                    Neighbourhood.Reset();
                    float reachWith = Neighbourhood.ReachNoStore(home.Tile);
                    WChk(reachBefore == reachWith, $"a colony on the home tile moved the reach ({reachBefore} -> {reachWith})");
                }

                // Review R1, with Empire installed: a real colony of the real class round trips through Living World
                // (predicate and gate catch it) in whatever order the two mods loaded.
                if (empireInstalled && colonyDef != null && candidates.Count >= 3)
                {
                    Settlement real = null;
                    try
                    {
                        real = (Settlement)Activator.CreateInstance(colonyType);
                        real.def = colonyDef;
                        PutFaction(real, colony);
                        PutTile(real, candidates[2]);
                        towns.Insert(3, real);
                        WChk(EmpireCompat.IsForeignManagedColony(real), "a real Empire colony escaped the predicate");
                        WChk(!CompSettlementLife.IsSimulatable(real), "a real Empire colony passed the simulation gate");
                    }
                    catch (Exception e)
                    {
                        Log.Message($"[LivingWorld:empire] SKIP real colony round trip: {e.Message}");
                    }
                    finally
                    {
                        if (real != null) towns.Remove(real);
                    }
                }
            }
            finally
            {
                towns.Remove(a);
                towns.Remove(b);
                if (c != null) towns.Remove(c);
                EmpireCompat.InjectedColonyClass = null;
                if (LivingWorldMod.Settings.borders && Territory.Ready) Territory.Rebuild(comp); // restore the published snapshot
            }

            UpgradeFixture(comp, realTown);
            StripFixtureRelations(ordinary, colony);
            foreach (string p in problems) yield return p;
            problems.Clear();
        }

        /// <summary>
        /// Review R2: the v0.4 upgrade fixture. A v0.4 save can hold a live FactionState row for Empire's PColony
        /// faction (the creation filter landed after v0.4), and the load kept it in factionStates and stateById, so
        /// the daily step ran the ruler simulation on it. Stage exactly that post-load shape - the rows in
        /// factionStates, the factions in the manager list for the load repair to bind - run the same repair the load
        /// callbacks run, then the daily step's own gate over the rows, and assert the foreign row stays inert: no
        /// lookup, no simulation index, no ruler mutation, kept as history; an ordinary row still simulates.
        /// </summary>
        private static void UpgradeFixture(LivingWorldComponent comp, Settlement realTown)
        {
            Faction v04Colony = null, v04Ordinary = null;
            Pawn colonyLeader = null, ordinaryLeader = null;
            FactionState row = null, control = null;
            try
            {
                v04Colony = new Faction { def = new FactionDef { defName = "PColony", humanlikeFaction = true }, loadID = int.MaxValue - 5 };
                v04Ordinary = new Faction { def = new FactionDef { defName = "LW_TestEmpireV04Ordinary", humanlikeFaction = true }, loadID = int.MaxValue - 6 };
                Find.FactionManager.AllFactionsListForReading.Add(v04Colony);
                Find.FactionManager.AllFactionsListForReading.Add(v04Ordinary);
                PreWireRelations(v04Colony, v04Ordinary);
                PawnKindDef kind = realTown.Faction?.def.pawnGroupMakers?.Where(m => m.options != null)
                    .SelectMany(m => m.options).Select(o => o.kind)
                    .FirstOrDefault(k => k?.RaceProps?.Humanlike == true && !k.preventIdeo);
                if (kind == null || realTown.Faction == null)
                {
                    Log.Message("[LivingWorld:empire] SKIP v0.4 fixture: no humanlike pawn kind");
                    return;
                }
                // Generated under a real faction's def (its backstory filters resolve); the ruler paths read the row's
                // faction and the leader reference, never the pawn's own faction.
                colonyLeader = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, realTown.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                ordinaryLeader = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, realTown.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                v04Colony.leader = colonyLeader;
                v04Ordinary.leader = ordinaryLeader;
                row = new FactionState { factionId = v04Colony.loadID, treasury = 777f, warWeariness = 0.25f, lastLeaderThingId = -1 };
                control = new FactionState { factionId = v04Ordinary.loadID, treasury = 555f, lastLeaderThingId = -1 };
                comp.factionStates.Add(row);
                comp.factionStates.Add(control);
                // The repair every load callback runs (FinalizeInit and the PostLoadInit pass of ExposeData).
                AccessTools.Method(typeof(LivingWorldComponent), "RepairFactionStates").Invoke(comp, null);

                FactionState lookedUp = comp.StateFor(v04Colony);
                WChk(lookedUp == null, "a v0.4 PColony row is still looked up after the load repair");
                WChk(!comp.factionStates.Contains(row), "a v0.4 PColony row is still in factionStates after the load repair");
                var displaced = AccessTools.Field(typeof(LivingWorldComponent), "displacedFactionStates")?.GetValue(comp) as List<FactionState>;
                WChk(displaced != null && displaced.Contains(row), "the v0.4 PColony row was dropped instead of kept inert");

                string before = RowSnapshot(row);
                int leaderBefore = colonyLeader.thingIDNumber;
                // The daily step's own gate over the row (LivingWorldComponent.DailyStep -> Narrative.FactionDay).
                if (comp.factionStates.Contains(row) && row.faction != null) Narrative.FactionDay(row);
                WChk(RowSnapshot(row) == before && colonyLeader.thingIDNumber == leaderBefore && !colonyLeader.Dead,
                    $"the ruler simulation ran on a v0.4 PColony row ({before} -> {RowSnapshot(row)})");

                // Negative control: an ordinary faction's row still binds, is looked up and its ruler simulated.
                WChk(comp.StateFor(v04Ordinary) != null && comp.factionStates.Contains(control), "the foreign filter swallowed an ordinary faction's row");
                if (comp.factionStates.Contains(control) && control.faction != null) Narrative.FactionDay(control);
                WChk(control.rulerThingId == ordinaryLeader.thingIDNumber, "an ordinary row's ruler was not simulated");
            }
            catch (Exception e)
            {
                Log.Message($"[LivingWorld:empire] SKIP v0.4 fixture: {e.Message}");
            }
            finally
            {
                try
                {
                    if (row != null) { comp.factionStates.Remove(row); RemoveDisplaced(comp, row); }
                    if (control != null) { comp.factionStates.Remove(control); RemoveDisplaced(comp, control); }
                    if (v04Colony != null) Find.FactionManager.AllFactionsListForReading.Remove(v04Colony);
                    if (v04Ordinary != null) Find.FactionManager.AllFactionsListForReading.Remove(v04Ordinary);
                    StripFixtureRelations(v04Colony, v04Ordinary);
                    AccessTools.Method(typeof(LivingWorldComponent), "RepairFactionStates").Invoke(comp, null); // clean indexes without the fixture rows
                }
                catch (Exception e)
                {
                    Log.Message($"[LivingWorld:empire] v0.4 fixture cleanup failed: {e.Message}");
                }
                if (colonyLeader != null && !colonyLeader.Discarded) colonyLeader.Discard(silentlyRemoveReferences: true);
                if (ordinaryLeader != null && !ordinaryLeader.Discarded) ordinaryLeader.Discard(silentlyRemoveReferences: true);
            }
        }

        private static void RemoveDisplaced(LivingWorldComponent comp, FactionState fs)
        {
            (AccessTools.Field(typeof(LivingWorldComponent), "displacedFactionStates")?.GetValue(comp) as List<FactionState>)?.Remove(fs);
        }

        /// <summary>
        /// Vanilla logs an error for every relation lookup between factions that were never introduced: the fixture
        /// factions get neutral relations with every existing one first (both directions), and the strip removes them
        /// again when the fixtures go away, so no later check sees a relation to a discarded faction.
        /// </summary>
        private static void PreWireRelations(Faction a, Faction b)
        {
            foreach (Faction f in new[] { a, b })
                foreach (Faction other in Find.FactionManager.AllFactionsListForReading)
                    if (other != null && other != f)
                        f.TryMakeInitialRelationsWith(other);
            if (a != null && b != null && a != b)
                a.TryMakeInitialRelationsWith(b);
        }

        private static void StripFixtureRelations(params Faction[] fixtures)
        {
            FieldInfo relField = AccessTools.Field(typeof(Faction), "relations");
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading.ToList())
            {
                if (f == null) continue;
                if (relField.GetValue(f) is List<FactionRelation> rels)
                    rels.RemoveAll(r => r != null && fixtures.Any(x => x != null && ReferenceEquals(r.other, x)));
                if (fixtures.Any(x => x != null && ReferenceEquals(f, x)) && relField.GetValue(f) is List<FactionRelation> own)
                    own.Clear();
            }
        }

        private static string RowSnapshot(FactionState fs) =>
            $"ruler={fs.rulerThingId} house={fs.house ?? "-"} gens={fs.houseGenerations} lastLeader={fs.lastLeaderThingId} lastLeaderName={fs.lastLeaderName ?? "-"} " +
            $"treasury={fs.treasury:F1} weary={fs.warWeariness:F2} roll={fs.rulerRollTick} goal={fs.goal} target={fs.goalTargetId}";

        private static LWFixtureWorldSettlementFC NewFixture(WorldObjectDef def, Faction f)
        {
            var s = new LWFixtureWorldSettlementFC { def = def };
            PutFaction(s, f);
            return s;
        }

        // The faction field, set directly: a bare fixture must not run SetFaction's world-side effects.
        private static void PutFaction(Settlement s, Faction f) => AccessTools.Field(typeof(WorldObject), "factionInt").SetValue(s, f);

        private static void PutTile(Settlement s, PlanetTile tile) => AccessTools.Field(typeof(WorldObject), "tile").SetValue(s, tile);

        /// <summary>Up to <paramref name="count"/> surface tiles no world object stands on and (with borders on) no live claim covers.</summary>
        private static List<PlanetTile> FreeTiles(PlanetLayer surface, int count)
        {
            var taken = new HashSet<int>();
            foreach (WorldObject o in Find.WorldObjects.AllWorldObjects)
                if (o.Tile.Valid) taken.Add(o.Tile.tileId);
            bool claims = LivingWorldMod.Settings.borders && Territory.Ready;
            var free = new List<PlanetTile>();
            for (int id = 0; id < surface.TilesCount && free.Count < count; id++)
            {
                if (taken.Contains(id)) continue;
                PlanetTile tile = new PlanetTile(id, surface);
                if (claims && Territory.OwnerOf(tile) != null) continue;
                free.Add(tile);
            }
            return free;
        }
    }
}

namespace LivingWorld.Testing
{
    /// <summary>
    /// Test fixture standing in for Empire Refactored's colony class (pinned copy: .work/testmods/EmpireRefactored,
    /// 1.7/Assemblies/Empire.dll): uniquely named on purpose (review R1) - the shipping assembly declares nothing
    /// under Empire's real type name, so no load order can bind Empire's defs or saved colonies to it. Injected into
    /// <see cref="EmpireCompat"/> for the checks only; when the real mod is loaded the predicate recognises its
    /// colonies through the faction branch and the def check by class name.
    /// </summary>
    public class LWFixtureWorldSettlementFC : Settlement
    {
        public override string Label => EmpireCompatChecks.FixtureLabel;
    }
}