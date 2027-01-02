using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Roads: <see cref="Controlled"/> builds and restores its situations and runs four caravans through the real click path; no
    /// interception or storyteller targets (encounter maps never finish generating under -headless); every case has a deadline.</summary>
    public static partial class RoadChecks
    {
        private const string Tag = "[LivingWorld:test] roads: ";
        private static readonly List<PlanetTile> neighbourBuf = new List<PlanetTile>();
        private static readonly List<string> liveProblems = new List<string>();
        private static string snapshot;
        private static LivingWorldTuningDef savedTuning;
        private static float savedWork;
        private static readonly List<Pawn> keptPawns = new List<Pawn>();
        private static readonly HashSet<string> testPawnIds = new HashSet<string>();

        /// <summary>Marks a caravan's pawns as test pawns.</summary>
        internal static void ExemptCaravan(Caravan c)
        {
            foreach (Pawn p in c.PawnsListForReading) testPawnIds.Add(p.ThingID);
        }

        /// <summary>For a test that goes on with a saved game: the road tests' caravans are in the save, the list that keeps them out of ambushes
        /// was only in the memory of the run that made it. An ambush queues an encounter map, and under -headless that waits for ever to be drawn.</summary>
        internal static void ExemptSavedCaravans()
        {
            foreach (Caravan c in Find.WorldObjects.Caravans)
                if (c.IsPlayerControlled) ExemptCaravan(c);
        }

        /// <summary>A caravan of the road tests' temporary colonists (kept out of the storyteller's incident targets).</summary>
        internal static bool IsTestCaravan(Caravan c)
        {
            if (testPawnIds.Count == 0) return false;
            foreach (Pawn p in c.PawnsListForReading)
                if (testPawnIds.Contains(p.ThingID)) return true;
            return false;
        }

        /// <summary>Removes the pawns first (a destroyed caravan would stay their un-fed holder in the world pawns), then destroys and
        /// discards them.</summary>
        internal static void DisposeCaravan(Caravan c)
        {
            if (c == null || c.Destroyed) return;
            var pawns = new List<Pawn>(c.PawnsListForReading);
            c.RemoveAllPawns();
            c.Destroy();
            foreach (Pawn p in pawns)
            {
                if (!p.Destroyed) p.Destroy();
                if (!p.Discarded) p.Discard(silentlyRemoveReferences: true);
            }
        }

        /// <summary>Where a job stands, for telling whether it moved: a change of phase alone is not progress.</summary>
        private readonly struct Progress
        {
            public readonly int tile, index;
            public readonly float work;
            public readonly RoadPhase phase;

            public Progress(int tile, int index, float work, RoadPhase phase)
            {
                this.tile = tile;
                this.index = index;
                this.work = work;
                this.phase = phase;
            }

            public static Progress Of(Caravan c, CompRoadBuilder comp) => new Progress(c.Tile.tileId, comp.HasJob ? comp.JobIndex : -1, comp.JobWork, comp.Phase);

            /// <summary>The caravan changed tile, the job went on to a later link, or work grew on the same link while working.</summary>
            public static bool Advanced(Progress then, Progress now) =>
                now.tile != then.tile || now.index > then.index
                || (now.index == then.index && then.phase == RoadPhase.Working && now.phase == RoadPhase.Working && now.work > then.work);

            public override string ToString() => $"{phase} at link {index}, tile {tile}, work {work:F0}";
        }

        /// <summary>An arrival action that only counts how often it ran.</summary>
        private sealed class CountingArrival : CaravanArrivalAction
        {
            public int arrived;
            public override string Label => "test";
            public override string ReportString => "test";
            public override void Arrived(Caravan caravan) => arrived++;
        }

        public static void Register()
        {
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1") return;
            // The five Tuning values the contract rigs lower, at the start of the run: Controlled compares them with the
            // end values, so a skip path that lowered them without a rig to restore them fails the run.
            LivingWorldTuningDef t0 = Tuning.T;
            if (t0 != null) tunStart = (t0.roadContractReserve, t0.roadContractMinPay, t0.roadContractPayFactor, t0.roadContractGoodwill, t0.roadContractFame);
            AutoTest.DailyMetrics.Add(() => Roads.Summary());
            AutoTest.DailyMetrics.Add(() => RoadContracts.Summary());
            AutoTest.Checks.Add(Controlled);
            AutoTest.Checks.Add(LiveProblems);
            // First of all, ahead of every module's pre-save snapshot (WorldChecks takes treasury and chronicle): the paid contract changes
            // both.
            AutoTest.BeforeSave.Insert(0, ContractLive.Notify_BeforeSave);
            AutoTest.BeforeSave.Add(() =>
            {
                if (AutoTest.Plan == "normal") Live.Notify_BeforeSave(); // puts the held job into its travelling phase: the snapshot is of
                // that state
                snapshot = Snapshot();
                Log.Message($"{Tag}before save: {snapshot}");
            });
            AutoTest.AfterReload.Add(() =>
            {
                string after = Snapshot();
                if (after != snapshot) liveProblems.Add($"roads: save/load round trip changed state: before [{snapshot}] after [{after}]");
                else Log.Message($"{Tag}round trip ok: {after}");
                Live.Notify_Reloaded();
                ContractLive.Notify_Reloaded();
            });
            // The throttle is session state: a load must not carry the old world's announcement into the new one.
            AutoTest.BeforeSave.Add(() =>
            {
                departureProbe = new RoadContract();
                CompRoadBuilder.Test_Announce(departureProbe);
            });
            AutoTest.AfterReload.Add(() =>
            {
                if (departureProbe != null && CompRoadBuilder.Test_Announced(departureProbe)) departureProbeSurvived = true;
            });
            AutoTest.Checks.Add(DepartureProbeClearedByLoad);
            if (AutoTest.Plan == "normal")
            {
                AutoTest.Hourly.Add(Live.Hourly);
                AutoTest.Hourly.Add(ContractLive.Hourly);
                AutoTest.Checks.Insert(0, Live.Finish); // before Controlled: it puts the test tuning back
                AutoTest.Checks.Insert(0, ContractLive.Finish); // likewise, and the contract case count is complete when Controlled reads
                // it
            }
        }

        // ---- Round-trip snapshot ----

        private static long Mix(long h, long v) => unchecked((h ^ v) * 1099511628211L);

        private static long Hash(string s)
        {
            long h = unchecked((long)14695981039346656037UL);
            if (s != null)
                foreach (char c in s) h = Mix(h, c);
            return h;
        }

        /// <summary>The ledger, routes, traffic pairs, backoffs, joined towns, every planet road link (order-independent sums) and each
        /// caravan job's saved fields; compared before the halfway save and after the reload.</summary>
        private static string Snapshot()
        {
            RoadState st = Roads.State;
            if (st == null) return "no state";
            long edgeHash = 0, routeHash = 0, linkHash = 0, jobHash = 0, trafficHash = 0, backoffHash = 0;
            foreach (RoadEdge e in st.edges)
                edgeHash += Mix(Mix(Mix(Mix(e.key, Hash(e.baseline)), Hash(e.written)), e.player ? 1 : 0), e.claims.Aggregate(7L, (h, id) => Mix(h, id)));
            foreach (RoadRoute r in st.routes)
            {
                long h = Mix(Mix(Mix(Mix(r.id, r.factionId), r.builderId), r.otherId), Hash(r.def));
                h = Mix(Mix(Mix(Mix(h, r.next), (long)r.state), r.blockedSince), (long)(r.condition * 1000f));
                h = Mix(Mix(Mix(h, r.decaying ? 1 : 0), r.changed), r.tiles.Aggregate(3L, (a, t) => Mix(a, t)));
                routeHash += Mix(h, r.claimed.Aggregate(5L, (a, k) => Mix(a, k)));
            }
            int links = 0;
            PlanetLayer surface = Find.WorldGrid.Surface;
            for (int t = 0; t < surface.TilesCount; t++)
            {
                if (!(surface.Tiles[t] is SurfaceTile tile) || tile.potentialRoads == null) continue;
                foreach (SurfaceTile.RoadLink l in tile.potentialRoads)
                {
                    links++;
                    linkHash += Mix(Mix(Mix(1L, t), l.neighbor.tileId), Hash(l.road.defName));
                }
            }
            foreach (KeyValuePair<long, float> kv in st.traffic) trafficHash += Mix(Mix(3L, kv.Key), (long)Math.Round(kv.Value * 1000d));
            foreach (KeyValuePair<long, int> kv in st.backoff) backoffHash += Mix(Mix(5L, kv.Key), kv.Value);
            long joinedHash = st.joinedTowns.Aggregate(13L, (h, id) => Mix(h, id));
            long contractHash = 0, skipHash = 0;
            foreach (RoadContract k in st.contracts)
            {
                long h = Mix(Mix(Mix(Mix(Mix(k.id, (long)k.phase), k.paid ? 1 : 0), k.amount), k.gapEdges), Mix(Mix(Mix(k.payerTownId, k.otherTownId), k.payerFactionId), k.otherFactionId));
                h = Mix(Mix(Mix(h, k.deadlineTick), k.endedTick), Mix(Hash(k.def), Hash(k.payerTownName)));
                contractHash += Mix(Mix(h, k.edges.Aggregate(3L, (a, e) => Mix(a, e))), k.edgeCaravans.Aggregate(5L, (a, e) => Mix(a, e)));
            }
            foreach (KeyValuePair<long, int> kv in st.contractSkip) skipHash += Mix(Mix(7L, kv.Key), kv.Value);
            var jobs = new List<string>();
            foreach (Caravan c in Find.WorldObjects.Caravans)
            {
                CompRoadBuilder comp = c.GetComponent<CompRoadBuilder>();
                if (comp == null || !comp.HasJob) continue;
                jobs.Add($"{comp.JobId}:{comp.Phase}:{comp.JobIndex}/{comp.JobEdges}:{comp.JobDef?.defName}:work={comp.JobWork:R}:changed={comp.JobChanged}:retries={comp.JobRetries}:owned={comp.JobOwnsMove}" +
                         $":new={(comp.JobNewEdges ?? new List<long>()).Aggregate(3L, (a, k) => Mix(a, k))}:tiles={comp.JobTiles.Aggregate(3L, (a, t) => Mix(a, t))}");
            }
            jobs.Sort(StringComparer.Ordinal);
            foreach (string j in jobs) jobHash = Mix(jobHash, Hash(j));
            return $"edges={st.edges.Count}/{edgeHash} routes={st.routes.Count}/{routeHash} traffic={st.traffic.Count}/{trafficHash} backoff={st.backoff.Count}/{backoffHash} joined={st.joinedTowns.Count}/{joinedHash} " +
                   $"timers={st.lastCheckTick}/{st.lastDegradeTick}/{st.lastFameTick} links={links}/{linkHash} contracts={st.contracts.Count}/{contractHash} skip={st.contractSkip.Count}/{skipHash} " +
                   $"next={st.nextContractTick} jobs=[{string.Join("; ", jobs)}]";
        }

        // ---- Controlled cases (end of the run) ----

        public static IEnumerable<string> Controlled()
        {
            var bad = new List<string>();
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1") return bad;
            if (!LivingWorldMod.Settings.roads)
            {
                Guard(bad, "roads off world", () => RoadsOffWorld(bad, c));
                return bad;
            }
            // Only the full-simulation plans run these; the scenario plans keep their own worlds undisturbed.
            if (AutoTest.Plan != "normal" && AutoTest.Plan != "normal-nodlc" && AutoTest.Plan != "history" && AutoTest.Plan != "stress") return bad;
            int tick = Find.TickManager.TicksGame;
            try
            {
                Guard(bad, "link integrity", () => LinkIntegrity(bad));
                Guard(bad, "planner", () => Planner(bad, c));
                Guard(bad, "planner rejection", () => PlannerRejections(bad));
                Guard(bad, "ledger", () => Ledger(bad, c));
                Guard(bad, "overlapping claims", () => Claims(bad, c));
                Guard(bad, "npc route", () => NpcRoute(bad, c));
                Guard(bad, "object index", () => ObjectIndex(bad, c));
                Guard(bad, "traffic", () => Traffic(bad, c));
                Guard(bad, "effects", () => Effects(bad, c));
                Guard(bad, "roads off", () => RoadsOff(bad, c));
                Guard(bad, "travel ownership", () => TravelOwnership(bad));
                Guard(bad, "progress gate", () => ProgressGate(bad));
                Guard(bad, "merge and split", () => MergeAndSplit(bad));
                Guard(bad, "player link drawn", () => PlayerLinkDrawn(bad));
                Guard(bad, "redraw", () => Redraw(bad));
                Guard(bad, "contracts", () => Contracts(bad, c));
                Guard(bad, "road upkeep", () => RoadUpkeepCases(bad)); // the census gate logs per run
                Guard(bad, "removal", () => Removal(bad, c)); // last: it switches this save off and back on
                if (AutoTest.Plan == "normal" && RoadContracts.Active)
                {
                    // The NOPAIR override must have fired: with LIVINGWORLD_TEST_NOPAIR=1 the override cleared at least
                    // one search, else the run would pass without exercising the skip.
                    if (Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOPAIR") == "1")
                    {
                        Log.Message($"{Tag}contracts: NOPAIR override cleared {noPairClears} searches");
                        if (noPairClears == 0) bad.Add("roads (contracts): LIVINGWORLD_TEST_NOPAIR=1 was set but the override never cleared a search (the skip was not exercised)");
                        // Exactly the skips the override must cause: only R-T10 may complete.
                        if (contractsSkip == null) bad.Add("roads (contracts): LIVINGWORLD_TEST_NOPAIR=1 but the controlled contract cases were not skipped (the override did not take)");
                        if (!ContractRemoval.Skipped) bad.Add("roads (contracts): LIVINGWORLD_TEST_NOPAIR=1 but R-T7 was not skipped");
                        if (AutoTest.Days >= 4)
                        {
                            if (!ContractLive.SaveSkipped) bad.Add("roads (contracts): LIVINGWORLD_TEST_NOPAIR=1 but R-T8 was not skipped");
                            if (!ContractLive.Skipped) bad.Add("roads (contracts): LIVINGWORLD_TEST_NOPAIR=1 but R-T11 was not skipped");
                        }
                        if (contractCases != 1) bad.Add($"roads (contracts): LIVINGWORLD_TEST_NOPAIR=1 but {contractCases} cases completed (only R-T10 may)");
                    }
                    // The five Tuning values must be back at the run's start values: a skip path that lowered them without
                    // a rig to restore them leaks them into the rest of the run.
                    if (tunStart is (float reserve, int minPay, float payFactor, int goodwill, float fame) && Tuning.T is LivingWorldTuningDef tEnd)
                    {
                        Log.Message($"{Tag}contracts: tuning restored: reserve={tEnd.roadContractReserve}/{reserve} minPay={tEnd.roadContractMinPay}/{minPay} payFactor={tEnd.roadContractPayFactor}/{payFactor} goodwill={tEnd.roadContractGoodwill}/{goodwill} fame={tEnd.roadContractFame}/{fame}");
                        if (tEnd.roadContractReserve != reserve || tEnd.roadContractMinPay != minPay || tEnd.roadContractPayFactor != payFactor || tEnd.roadContractGoodwill != goodwill || tEnd.roadContractFame != fame)
                            bad.Add($"roads (contracts): the tuning was left lowered (reserve {tEnd.roadContractReserve} != {reserve}, minPay {tEnd.roadContractMinPay} != {minPay}, payFactor {tEnd.roadContractPayFactor} != {payFactor}, goodwill {tEnd.roadContractGoodwill} != {goodwill}, fame {tEnd.roadContractFame} != {fame})");
                    }
                    // The two live cases need a run of four days; a skipped case is one expected case fewer each.
                    int expected = (AutoTest.Days >= 4 ? ContractCaseCount : ContractCaseCount - 2)
                        - (contractsSkip != null ? 9 : 0)          // the controlled cases
                        - (ContractRemoval.Skipped ? 1 : 0)        // R-T7
                        - (ContractLive.SaveSkipped ? 1 : 0)       // R-T8
                        - (ContractLive.Skipped ? 1 : 0);          // R-T11
                    Log.Message($"{Tag}contracts cases={contractCases}/{expected}");
                    if (contractCases < expected) bad.Add($"roads (contracts): only {contractCases} of {expected} cases reached their last assertion");
                }
            }
            finally
            {
                Log.Message($"{Tag}{Roads.Summary()}");
            }
            if (Find.TickManager.TicksGame != tick) bad.Add("roads: the tick moved during the controlled cases");
            if (Roads.StatMaxAttempts > Tuning.T.roadPlanAttempts) bad.Add($"roads: one planning check made {Roads.StatMaxAttempts} path searches (budget {Tuning.T.roadPlanAttempts})");
            return bad;
        }

        /// <summary>One case failing (even by exception) must not stop the others.</summary>
        private static void Guard(List<string> bad, string name, Action test)
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                bad.Add($"roads ({name}): {e.GetType().Name}: {e.Message}");
            }
        }

        /// <summary>What the live caravans and the reload comparison found (collected while the game ran).</summary>
        private static IEnumerable<string> LiveProblems() => liveProblems.ToList();

        // ---- Links ----

        private static SurfaceTile TileOf(PlanetLayer surface, int id) => surface.Tiles[id] as SurfaceTile;

        /// <summary>Every raw link on the planet joins two distinct neighbours, is present on both tiles with the same def, and appears
        /// once.</summary>
        private static void LinkIntegrity(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            int asym = 0, nonAdjacent = 0, self = 0, dup = 0, links = 0;
            for (int t = 0; t < surface.TilesCount; t++)
            {
                SurfaceTile tile = TileOf(surface, t);
                if (tile?.potentialRoads == null) continue;
                var seen = new HashSet<int>();
                foreach (SurfaceTile.RoadLink l in tile.potentialRoads)
                {
                    links++;
                    int n = l.neighbor.tileId;
                    if (n == t) self++;
                    else if ((uint)n >= (uint)surface.TilesCount || !surface.IsNeighbor(t, n)) nonAdjacent++;
                    else
                    {
                        if (!seen.Add(n)) dup++;
                        SurfaceTile other = TileOf(surface, n);
                        bool back = false;
                        if (other?.potentialRoads != null)
                            foreach (SurfaceTile.RoadLink o in other.potentialRoads)
                                if (o.neighbor.tileId == t && o.road == l.road) back = true;
                        if (!back) asym++;
                    }
                }
            }
            if (asym + nonAdjacent + self + dup > 0)
                bad.Add($"roads (links): {asym} without a matching link back, {nonAdjacent} to non-neighbours, {self} to themselves, {dup} duplicates of {links}");
            Log.Message($"{Tag}{links} road links checked");
        }

        // ---- Finding bare ground ----

        /// <summary>A chain of <paramref name="tiles"/> distinct neighbouring buildable tiles with no road links on or between
        /// them.</summary>
        private static bool FindChain(PlanetLayer surface, int tiles, out List<int> chain, int skip = 0, int startLimit = int.MaxValue)
        {
            chain = null;
            int found = 0;
            for (int start = 0; start < Math.Min(surface.TilesCount, startLimit); start += 3)
            {
                var c = new List<int> { start };
                if (!BareTile(surface, start)) continue;
                while (c.Count < tiles)
                {
                    surface.GetTileNeighbors(c[c.Count - 1], neighbourBuf);
                    int next = -1;
                    foreach (PlanetTile n in neighbourBuf)
                    {
                        if (c.Contains(n.tileId) || !BareTile(surface, n.tileId) || !Roads.Buildable(surface, c[c.Count - 1], n.tileId) || Roads.RoadBetween(c[c.Count - 1], n.tileId) != null) continue;
                        next = n.tileId;
                        break;
                    }
                    if (next < 0) break;
                    c.Add(next);
                }
                if (c.Count < tiles || found++ < skip) continue;
                chain = c;
                return true;
            }
            return false;
        }

        /// <summary>Two bare, buildable tiles that are not neighbours but share a neighbour (so the pair is as close as a wrong link could
        /// be).</summary>
        private static bool FindNonNeighbours(PlanetLayer surface, out int a, out int b)
        {
            a = b = -1;
            var around = new List<PlanetTile>();
            var next = new List<PlanetTile>();
            for (int start = 0; start < surface.TilesCount; start += 3)
            {
                if (!BareTile(surface, start)) continue;
                surface.GetTileNeighbors(start, around);
                foreach (PlanetTile n in around)
                {
                    if (!BareTile(surface, n.tileId)) continue;
                    surface.GetTileNeighbors(n.tileId, next);
                    foreach (PlanetTile m in next)
                    {
                        if (m.tileId == start || !BareTile(surface, m.tileId) || surface.IsNeighbor(start, m.tileId)) continue;
                        a = start;
                        b = m.tileId;
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool BareTile(PlanetLayer surface, int t) => TileOf(surface, t) is SurfaceTile tile && (tile.potentialRoads == null || tile.potentialRoads.Count == 0)
                                                                  && !tile.WaterCovered && Territory.Passable(tile) && tile.PrimaryBiome.allowRoads;

        private static RoadDef Raw(PlanetLayer surface, int a, int b)
        {
            SurfaceTile t = TileOf(surface, a);
            if (t?.potentialRoads == null) return null;
            foreach (SurfaceTile.RoadLink l in t.potentialRoads)
                if (l.neighbor.tileId == b) return l.road;
            return null;
        }

        private static bool Symmetric(PlanetLayer surface, int a, int b) => Raw(surface, a, b) == Raw(surface, b, a);

        // ---- Planner ----

        private static void Planner(List<string> bad, LivingWorldComponent c)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var tiles = new List<int>();
            // Rejections: the same tile, the invalid tile, out of bounds, another layer's tile with a surface id.
            var start = new PlanetTile(0, surface);
            if (Roads.PlanRoute(start, start, 30, tiles, out RouteReject r) || r != RouteReject.SameTile) bad.Add($"roads (planner): the same tile was {r}, not SameTile");
            if (Roads.PlanRoute(start, PlanetTile.Invalid, 30, tiles, out r) || r != RouteReject.Invalid) bad.Add($"roads (planner): the invalid tile was {r}, not Invalid");
            if (Roads.PlanRoute(start, new PlanetTile(surface.TilesCount, surface), 30, tiles, out r) || r != RouteReject.Invalid) bad.Add($"roads (planner): an out-of-bounds tile was {r}, not Invalid");
            foreach (KeyValuePair<int, PlanetLayer> kv in Find.WorldGrid.PlanetLayers)
            {
                if (kv.Value == surface) continue;
                var orbit = new PlanetTile(1, kv.Value);
                if (Roads.PlanRoute(start, orbit, 30, tiles, out r) || r != RouteReject.Invalid) bad.Add($"roads (planner): layer {kv.Key}'s tile with a surface id was {r}, not Invalid");
                break;
            }
            // A route between two neighbours of a town: contiguous, all links buildable, both ends right, never longer than allowed.
            if (!FindChain(surface, 8, out List<int> chain)) Log.Message(Tag + "no bare land for the planner cases");
            else
            {
                var from = new PlanetTile(chain[0], surface);
                var to = new PlanetTile(chain[chain.Count - 1], surface);
                if (!Roads.PlanRoute(from, to, 30, tiles, out r)) Log.Message($"{Tag}no route along the chain ({r}): contiguity case skipped");
                else
                {
                    if (tiles[0] != chain[0] || tiles[tiles.Count - 1] != chain[chain.Count - 1]) bad.Add("roads (planner): the route does not run from start to end");
                    for (int i = 0; i + 1 < tiles.Count; i++)
                        if (!Roads.Buildable(surface, tiles[i], tiles[i + 1])) bad.Add($"roads (planner): link {i} of the route is not buildable");
                    if (tiles.Distinct().Count() != tiles.Count) bad.Add("roads (planner): the route visits a tile twice");
                    if (Roads.PlanRoute(from, to, tiles.Count - 2, tiles, out r) || r != RouteReject.TooLong) bad.Add($"roads (planner): a route over the limit was {r}, not TooLong");
                    if (tiles.Count != 0) bad.Add("roads (planner): a rejected route left tiles behind");
                }
            }
            // Land that cannot take a road: water, and land whose biome forbids roads (ice sheets, sea ice).
            int water = -1, landBesideWater = -1, noRoad = -1, landBesideNoRoad = -1;
            for (int t = 0; t < surface.TilesCount && (water < 0 || noRoad < 0); t++)
            {
                SurfaceTile tile = TileOf(surface, t);
                if (tile == null) continue;
                bool isWater = tile.WaterCovered, isNoRoad = !isWater && Territory.Passable(tile) && !tile.PrimaryBiome.allowRoads;
                if (!isWater && !isNoRoad) continue;
                surface.GetTileNeighbors(t, neighbourBuf);
                foreach (PlanetTile n in neighbourBuf)
                    if (BareTile(surface, n.tileId))
                    {
                        if (isWater && water < 0) { water = t; landBesideWater = n.tileId; }
                        if (isNoRoad && noRoad < 0) { noRoad = t; landBesideNoRoad = n.tileId; }
                        break;
                    }
            }
            if (water >= 0)
            {
                if (Roads.Buildable(surface, landBesideWater, water)) bad.Add("roads (planner): a link into water is buildable");
                if (Roads.LaySegment(landBesideWater, water, LWRoadDefOf.DirtRoad) != LayResult.Invalid || Roads.RoadBetween(landBesideWater, water) != null) bad.Add("roads (planner): a road was laid into water");
            }
            if (noRoad >= 0)
            {
                if (Roads.Buildable(surface, landBesideNoRoad, noRoad)) bad.Add("roads (planner): a link onto land that forbids roads (ice) is buildable");
                if (Roads.LaySegment(landBesideNoRoad, noRoad, LWRoadDefOf.DirtRoad) != LayResult.Invalid || Roads.RoadBetween(landBesideNoRoad, noRoad) != null) bad.Add("roads (planner): a road was laid onto land that forbids roads");
            }
            else Log.Message(Tag + "no ice or other road-less land in this world: the ice case is skipped");
            // Not neighbours (a chain of three can close into a triangle, so its ends are not a safe pair), the same
            // tile twice, and an unfit def.
            RoadState st = c.roadState;
            if (FindNonNeighbours(surface, out int far0, out int far1))
            {
                int version = Roads.Version, entries = st.edges.Count;
                if (surface.IsNeighbor(far0, far1)) bad.Add("roads (planner): the fixture for the non-neighbour case is two neighbours");
                if (Roads.Buildable(surface, far0, far1)) bad.Add("roads (planner): a link between tiles that are not neighbours is buildable");
                if (Roads.LaySegment(far0, far1, LWRoadDefOf.DirtRoad) != LayResult.Invalid || Roads.RoadBetween(far0, far1) != null || Raw(surface, far0, far1) != null || Raw(surface, far1, far0) != null
                    || Roads.Version != version || st.edges.Count != entries)
                    bad.Add("roads (planner): a link between tiles that are not neighbours was laid");
            }
            else Log.Message(Tag + "no pair of bare non-neighbours for the non-neighbour case");
            if (FindChain(surface, 2, out List<int> two))
            {
                if (Roads.LaySegment(two[0], two[0], LWRoadDefOf.DirtRoad) != LayResult.Invalid) bad.Add("roads (planner): a link from a tile to itself was accepted");
                if (Roads.LaySegment(two[0], two[1], null) != LayResult.Invalid || Roads.RoadBetween(two[0], two[1]) != null) bad.Add("roads (planner): a link with no def was accepted");
            }
            Log.Message($"{Tag}planner cases done (water {water}, no-road land {noRoad})");
        }

        // ---- Planner rejection classification ----

        /// <summary>Classifies a <see cref="Roads.PlanRoute"/> rejection — true = search's fault (must fail), false = the world's reason
        /// (skip); Unreachable is ambiguous, so rerun the planner's path query: a way still found means malformed path.</summary>
        private static bool RouteRejectIsFault(RouteReject reject, PlanetTile from, PlanetTile to)
        {
            if (reject == RouteReject.Invalid || reject == RouteReject.SameTile) return true;
            if (reject != RouteReject.Unreachable) return false; // TooLong, Unbuildable: the world's reasons
            return PathQueryFindsWay(from, to);
        }

        /// <summary>Re-runs the planner's own public path query: true when a way is still found (the malformed-path tell).</summary>
        private static bool PathQueryFindsWay(PlanetTile from, PlanetTile to)
        {
            WorldPath path = Find.WorldGrid.Surface.Pather.FindPath(from, to, null);
            try
            {
                return path != null && path.Found;
            }
            finally
            {
                path?.ReleaseToPool();
            }
        }

        /// <summary>Injects planner rejections by patching the game's path search for one pair (the injection is asserted to have fired):
        /// TooLong is the world's reason (a skip), a malformed path (found, wrong endpoints) the search's fault (a fail).</summary>
        private static void PlannerRejections(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var tiles = new List<int>();
            if (!FindChain(surface, 8, out List<int> chain))
            {
                Log.Message(Tag + "no bare land for the rejection classification case");
                return;
            }
            var from = new PlanetTile(chain[0], surface);
            var to = new PlanetTile(chain[chain.Count - 1], surface);
            if (!Roads.PlanRoute(from, to, 30, tiles, out RouteReject r))
            {
                Log.Message($"{Tag}no route along the chain ({r}): the rejection classification case is skipped");
                return;
            }
            // An over-limit route: the world's reason, the contract search skips the pair (TooLong is not a fault).
            if (Roads.PlanRoute(from, to, tiles.Count - 2, tiles, out RouteReject over) || over != RouteReject.TooLong)
                bad.Add($"roads (planner rejection): a route over the limit was {(over == RouteReject.None ? "accepted" : over.ToString())}, not TooLong");
            else if (RouteRejectIsFault(over, from, to))
                bad.Add("roads (planner rejection): an over-limit route was classified as the search's fault (it is the world's reason: a skip)");
            // A malformed path (found, wrong endpoints): the search's fault, the contract search must fail the pair.
            malformedPair = (from, to);
            malformedFinds = 0;
            MethodInfo pather = AccessTools.DeclaredMethod(typeof(WorldPathing), nameof(WorldPathing.FindPath));
            MethodInfo hook = AccessTools.DeclaredMethod(typeof(RoadChecks), nameof(MalformedPath));
            var hooks = new Harmony("urekd.livingworld.test.roadrejections");
            try
            {
                hooks.Patch(pather, postfix: new HarmonyMethod(hook));
                if (Roads.PlanRoute(from, to, 30, tiles, out RouteReject malformed) || malformed != RouteReject.Unreachable)
                    bad.Add($"roads (planner rejection): the injected malformed path was {(malformed == RouteReject.None ? "accepted" : malformed.ToString())}, not Unreachable");
                else if (!RouteRejectIsFault(malformed, from, to))
                    bad.Add("roads (planner rejection): a malformed path was classified as the world's reason (it must fail: the search's fault)");
                if (malformedFinds == 0) bad.Add("roads (planner rejection): the malformed-path injection never fired");
                else Log.Message($"{Tag}planner rejection: TooLong skips, the malformed path ({malformedFinds} injected finds) fails");
            }
            finally
            {
                malformedPair = null;
                hooks.Unpatch(pather, hook);
            }
        }

        /// <summary>The pair the malformed-path injection is armed for (null: off).</summary>
        private static (PlanetTile from, PlanetTile to)? malformedPair;

        /// <summary>How many path searches the malformed-path injection has corrupted (PlannerRejections asserts it fired).</summary>
        private static int malformedFinds;

        /// <summary>Test-only patch of the game's path search, armed for one pair: the returned path keeps its found state but gets wrong
        /// endpoints — the malformed path <see cref="Roads.PlanRoute"/> turns into Unreachable.</summary>
        private static void MalformedPath(WorldPathing __instance, PlanetTile startTile, PlanetTile destTile, Caravan caravan, WorldPath __result)
        {
            (PlanetTile from, PlanetTile to)? armed = malformedPair;
            if (armed == null || startTile != armed.Value.from || destTile != armed.Value.to || __result == null || !__result.Found) return;
            malformedFinds++;
            List<PlanetTile> nodes = __result.NodesReversed;
            if (nodes.Count > 0) nodes[0] = PlanetTile.Invalid; // the destination slot: the endpoints are no longer the pair's
        }

        // ---- Ledger ----

        /// <summary>On bare land the mod's link has no baseline and decays tier by tier to nothing; on a vanilla road it stops at that
        /// road; a link changed from outside is let go; a lay no better than the one there changes nothing and is not claimed.</summary>
        private static void Ledger(List<string> bad, LivingWorldComponent c)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            RoadState st = c.roadState;
            if (!FindChain(surface, 4, out List<int> t))
            {
                Log.Message(Tag + "no bare chain for the ledger cases");
                return;
            }
            int version = Roads.Version, entries = st.edges.Count;
            try
            {
                // Bare land.
                if (Roads.LaySegment(t[0], t[1], LWRoadDefOf.StoneRoad) != LayResult.Changed) bad.Add("roads (ledger): stone on bare land was not laid");
                RoadEdge e = st.Edge(Roads.EdgeKey(t[0], t[1]));
                if (e == null || e.baseline != null || e.written != LWRoadDefOf.StoneRoad.defName) bad.Add("roads (ledger): the laid link has no entry, or one with a baseline / the wrong def");
                if (!Symmetric(surface, t[0], t[1]) || Raw(surface, t[0], t[1]) != LWRoadDefOf.StoneRoad) bad.Add("roads (ledger): the laid link is not stone on both tiles");
                if (Roads.Version == version) bad.Add("roads (ledger): the version did not move when a link was laid");
                if (Roads.LaySegment(t[0], t[1], LWRoadDefOf.DirtRoad) != LayResult.AlreadySatisfied || Roads.LaySegment(t[0], t[1], LWRoadDefOf.StoneRoad) != LayResult.AlreadySatisfied)
                    bad.Add("roads (ledger): laying a road no better than the one there was not 'already satisfied'");
                RoadDef[] chain = { LWRoadDefOf.DirtRoad, LWRoadDefOf.DirtPath, null };
                foreach (RoadDef expect in chain)
                {
                    if (e == null || !Roads.Downgrade(e)) bad.Add($"roads (ledger): downgrading towards {expect?.defName ?? "nothing"} changed nothing");
                    if (Raw(surface, t[0], t[1]) != expect || Raw(surface, t[1], t[0]) != expect) bad.Add($"roads (ledger): the link is not {expect?.defName ?? "gone"} on both tiles after a downgrade");
                }
                if (st.Edge(Roads.EdgeKey(t[0], t[1])) != null) bad.Add("roads (ledger): the entry outlived the link it described");
                // A vanilla road: the baseline is kept and the link never goes below it.
                Find.WorldGrid.OverlayRoad(new PlanetTile(t[1], surface), new PlanetTile(t[2], surface), LWRoadDefOf.DirtRoad);
                if (Roads.LaySegment(t[1], t[2], LWRoadDefOf.StoneRoad) != LayResult.Changed) bad.Add("roads (ledger): stone over a dirt road was not laid");
                RoadEdge v = st.Edge(Roads.EdgeKey(t[1], t[2]));
                if (v == null || v.baseline != LWRoadDefOf.DirtRoad.defName) bad.Add("roads (ledger): the vanilla road was not recorded as the baseline");
                if (v != null && !Roads.Downgrade(v)) bad.Add("roads (ledger): the upgraded vanilla road did not come back down");
                if (Raw(surface, t[1], t[2]) != LWRoadDefOf.DirtRoad || st.Edge(Roads.EdgeKey(t[1], t[2])) != null) bad.Add("roads (ledger): the link did not stop at the vanilla road, or its entry stayed");
                // Changed from outside: not ours any more.
                if (Roads.LaySegment(t[2], t[3], LWRoadDefOf.DirtRoad) != LayResult.Changed) bad.Add("roads (ledger): dirt on bare land was not laid");
                Find.WorldGrid.OverlayRoad(new PlanetTile(t[2], surface), new PlanetTile(t[3], surface), LWRoadDefOf.StoneRoad);
                RoadEdge x = st.Edge(Roads.EdgeKey(t[2], t[3]));
                if (x != null) Roads.Downgrade(x);
                if (st.Edge(Roads.EdgeKey(t[2], t[3])) != null || Raw(surface, t[2], t[3]) != LWRoadDefOf.StoneRoad)
                    bad.Add("roads (ledger): a link upgraded from outside was lowered, or its entry stayed");
            }
            finally
            {
                for (int i = 0; i + 1 < t.Count; i++) Roads.RestoreLink(t[i], t[i + 1], null);
            }
            if (st.edges.Count != entries) bad.Add($"roads (ledger): {st.edges.Count - entries} entries left behind");
        }

        // ---- NPC route ----

        /// <summary>A route forced between two towns of one faction is built a link a day for exactly its price, finishes with one
        /// chronicle entry, and (abandoned) decays tier by tier until its links are gone and its record dropped.</summary>
        private static void NpcRoute(List<string> bad, LivingWorldComponent c)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            RoadState st = c.roadState;
            var tiles = new List<int>();
            CompSettlementLife builder = null, other = null;
            int tries = 0;
            foreach (CompSettlementLife a in c.activeSettlements)
            {
                if (builder != null || !a.Active) continue;
                foreach (CompSettlementLife b in c.activeSettlements)
                {
                    if (b == a || !b.Active || b.Settlement.Faction != a.Settlement.Faction || st.RouteFor(Roads.PairKey(a.Settlement.ID, b.Settlement.ID)) != null) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(a.Settlement.Tile, b.Settlement.Tile);
                    if (d < 3f || d > 9f || tries++ > 40) continue;
                    if (!Roads.PlanRoute(a.Settlement.Tile, b.Settlement.Tile, Tuning.T.roadNpcMaxEdges, tiles, out RouteReject _)) continue;
                    bool clear = true;
                    for (int i = 0; i + 1 < tiles.Count; i++)
                        if (st.Edge(Roads.EdgeKey(tiles[i], tiles[i + 1])) != null) clear = false;
                    if (!clear) continue;
                    builder = a;
                    other = b;
                    break;
                }
            }
            if (builder == null)
            {
                Log.Message(Tag + "no pair of towns with a free buildable route for the NPC route case");
                return;
            }
            FactionState fs = c.StateFor(builder.Settlement.Faction);
            float treasury = fs.treasury;
            RoadRoute route = null;
            var baselines = new Dictionary<long, RoadDef>();
            for (int i = 0; i + 1 < tiles.Count; i++) baselines[Roads.EdgeKey(tiles[i], tiles[i + 1])] = Roads.RoadBetween(tiles[i], tiles[i + 1]);
            int lastEntryId = c.chronicle.entries.Count == 0 ? -1 : c.chronicle.entries.Max(e => e.id);
            try
            {
                // The reserve: a faction with less than the reserve plus a link's price builds nothing and keeps its silver.
                float poorTreasury = Tuning.T.roadTreasuryReserve + 1f;
                fs.treasury = poorTreasury;
                RoadRoute poor = Roads.CreateRoute(c, st, builder, other, tiles);
                bool anyNeeded = false;
                for (int i = 0; i + 1 < tiles.Count; i++)
                    if (Roads.Need(tiles[i], tiles[i + 1], poor.Def) == EdgeNeed.Needs) anyNeeded = true;
                int versionBefore = Roads.Version;
                Roads.StepOneRoute(c, poor);
                if (anyNeeded && (poor.changed != 0 || poor.state != RouteState.Blocked || fs.treasury != poorTreasury || Roads.Version != versionBefore))
                    bad.Add($"roads (npc route): with {poorTreasury:F0} silver (reserve {Tuning.T.roadTreasuryReserve:F0}) the route laid {poor.changed} links, is {poor.state} and the treasury is {fs.treasury:F0}");
                if (st.Route(poor.id) != null) st.Drop(poor);
                fs.treasury = 10_000f; // small enough for exact float arithmetic
                route = Roads.CreateRoute(c, st, builder, other, tiles);
                RoadDef def = route.Def;
                float expectedCost = 0f;
                int needed = 0;
                for (int i = 0; i + 1 < tiles.Count; i++)
                    if (Roads.Need(tiles[i], tiles[i + 1], def) == EdgeNeed.Needs)
                    {
                        expectedCost += Roads.NpcCost(def, tiles[i], tiles[i + 1]);
                        needed++;
                    }
                int steps = 0;
                while (route.state == RouteState.Open && steps++ < tiles.Count + 3)
                {
                    int before = route.changed;
                    Roads.StepOneRoute(c, route); // only this route: on a big world the others spend the same treasury and chronicle their
                    // own ends
                    if (route.changed - before > 1) bad.Add("roads (npc route): a route laid more than one link in a day");
                }
                if (route.state != RouteState.Finished && st.Route(route.id) != null) bad.Add($"roads (npc route): after {steps} days the route is {route.state}, not finished");
                if (route.changed != needed) bad.Add($"roads (npc route): {route.changed} links changed, {needed} needed");
                if (Math.Abs(10_000f - fs.treasury - expectedCost) > 0.05f) bad.Add($"roads (npc route): the treasury paid {10_000f - fs.treasury:F2} silver, the links cost {expectedCost:F2}");
                if (Math.Abs(route.paid - expectedCost) > 0.05f) bad.Add($"roads (npc route): the route's paid counter says {route.paid:F2} silver, the links cost {expectedCost:F2}");
                for (int i = 0; i + 1 < tiles.Count; i++)
                    if ((Roads.RoadBetween(tiles[i], tiles[i + 1])?.priority ?? 0) < def.priority) bad.Add($"roads (npc route): link {i} is not a {def.defName}");
                int joined = c.chronicle.entries.Count(e => e.id > lastEntryId && e.defName == LWChronicleDefOf.LW_RoadJoined.defName
                    && e.worldObjectId == builder.Settlement.ID && e.factionA == builder.Settlement.Faction.loadID);
                if (joined != (needed > 0 ? 1 : 0)) bad.Add($"roads (npc route): {joined} chronicle entries for the finished road (expected {(needed > 0 ? 1 : 0)})");
                // Abandoned: the links wear down, tier by tier, to what was there before.
                if (st.Route(route.id) != null)
                {
                    route.state = RouteState.Abandoned;
                    int rounds = 0;
                    while (st.Route(route.id) != null && rounds++ < 16) Roads.Degrade(c, st, Tuning.T);
                    if (st.Route(route.id) != null) bad.Add("roads (npc route): the abandoned route's record is still there after the links should have worn away");
                    foreach (KeyValuePair<long, RoadDef> kv in baselines)
                    {
                        Roads.SplitKey(kv.Key, out int x, out int y);
                        if (Roads.RoadBetween(x, y) != kv.Value) bad.Add($"roads (npc route): link {x}-{y} is {Roads.RoadBetween(x, y)?.defName ?? "gone"} after the decay, it was {kv.Value?.defName ?? "bare"}");
                        if (st.Edge(kv.Key) != null) bad.Add($"roads (npc route): link {x}-{y} still has a ledger entry");
                    }
                    Log.Message($"{Tag}npc route {builder.Settlement.Label} → {other.Settlement.Label}: {tiles.Count - 1} links ({needed} laid for {expectedCost:F0} silver) built in {steps} days, decayed in {rounds} checks");
                }
            }
            finally
            {
                fs.treasury = treasury;
                if (route != null && st.Route(route.id) != null) st.Drop(route);
                foreach (KeyValuePair<long, RoadDef> kv in baselines)
                {
                    Roads.SplitKey(kv.Key, out int x, out int y);
                    if (Roads.RoadBetween(x, y) != kv.Value || st.Edge(kv.Key) != null) Roads.RestoreLink(x, y, kv.Value);
                }
            }
            if (!baselines.All(kv => { Roads.SplitKey(kv.Key, out int x, out int y); return Symmetric(surface, x, y); })) bad.Add("roads (npc route): links are not symmetric after the route");
        }

        // ---- Object index ----

        private static WorldObject SpawnRuin(PlanetTile tile)
        {
            WorldObject wo = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.DestroyedSettlement);
            wo.Tile = tile;
            Find.WorldObjects.Add(wo);
            return wo;
        }

        /// <summary>The id index that tells a dead town from a live one: an object replaced by another (count and tick unchanged, as
        /// refounding a ruin does) must be seen at once, and new-object traffic must not be pruned as dead-town traffic.</summary>
        private static void ObjectIndex(List<string> bad, LivingWorldComponent c)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            RoadState st = c.roadState;
            var free = new List<PlanetTile>();
            for (int t = 0; t < surface.TilesCount && free.Count < 2; t += 7)
            {
                var tile = new PlanetTile(t, surface);
                if (TileOf(surface, t) is SurfaceTile st0 && !st0.WaterCovered && !Find.WorldObjects.AnyWorldObjectAt(tile)) free.Add(tile);
            }
            if (free.Count < 2)
            {
                Log.Message(Tag + "no two free tiles for the object index case");
                return;
            }
            CompSettlementLife town = c.activeSettlements.FirstOrDefault(x => x.Active);
            if (town == null) return;
            WorldObject first = null, second = null;
            var trafficBefore = new Dictionary<long, float>(st.traffic);
            try
            {
                first = SpawnRuin(free[0]);
                if (LivingWorldComponent.WorldObjectById(first.ID) != first) bad.Add("roads (index): an object just added to the world was not found by id");
                // The index is populated; nothing looks at it while the object is replaced by another.
                int tick = Find.TickManager.TicksGame, count = Find.WorldObjects.AllWorldObjects.Count;
                first.Destroy();
                second = SpawnRuin(free[1]);
                if (Find.WorldObjects.AllWorldObjects.Count != count || Find.TickManager.TicksGame != tick) bad.Add("roads (index): the fixture changed the object count or the tick");
                if (LivingWorldComponent.WorldObjectById(second.ID) != second) bad.Add("roads (index): an object that replaced another (same count, same tick) was not found by id");
                if (LivingWorldComponent.WorldObjectById(first.ID) != null) bad.Add("roads (index): a destroyed object is still found by id");
                // Days pass (the tick does not, as in history): traffic with the new object stays, traffic with the gone one goes.
                long key = Roads.PairKey(town.Settlement.ID, second.ID);
                long goneKey = Roads.PairKey(town.Settlement.ID, first.ID);
                st.traffic[key] = 5000f;
                st.traffic[goneKey] = 5000f;
                for (int day = 0; day < 3; day++) Roads.DecayTraffic(st, Tuning.T);
                float expected = 5000f * Mathf.Pow(Tuning.T.roadTrafficDecayPerDay, 3);
                if (!st.traffic.TryGetValue(key, out float left) || Math.Abs(left - expected) > 1f) bad.Add($"roads (index): traffic with an object that replaced another was {(st.traffic.ContainsKey(key) ? left.ToString("F0") : "pruned")}, expected {expected:F0}");
                if (st.traffic.ContainsKey(goneKey)) bad.Add("roads (index): traffic with a destroyed object was not pruned");
            }
            finally
            {
                if (first != null && !first.Destroyed) first.Destroy();
                if (second != null && !second.Destroyed) second.Destroy();
                st.traffic.Clear(); // the days of decay above touched every pair: back to what it was
                foreach (KeyValuePair<long, float> kv in trafficBefore) st.traffic[kv.Key] = kv.Value;
            }
        }

        // ---- Traffic ----

        private static void Traffic(List<string> bad, LivingWorldComponent c)
        {
            RoadState st = c.roadState;
            CompSettlementLife buyer = c.activeSettlements.FirstOrDefault(s => s.Active);
            CompSettlementLife seller = c.activeSettlements.FirstOrDefault(s => s.Active && s != buyer);
            if (buyer == null || seller == null) return;
            long key = Roads.PairKey(buyer.Settlement.ID, seller.Settlement.ID);
            st.traffic.TryGetValue(key, out float before);
            int pairs = st.traffic.Count;
            // Deliver adds the traffic exactly once (with the economy on: it is the economy that counts it, roads or not); goods from
            // nowhere, from the same town, or between a town and a non-town count for nothing.
            float want = LivingWorldMod.Settings.simulateEconomy ? 1f : 0f;
            Trade.Deliver(c, seller.Settlement, buyer, 0, 1f, out float _);
            st.traffic.TryGetValue(key, out float after);
            if (Math.Abs(after - before - want) > 0.001f) bad.Add($"roads (traffic): a delivery of 1 changed the pair's traffic by {after - before}, expected {want}");
            Trade.Deliver(c, null, buyer, 0, 1f, out float _);
            Trade.Deliver(c, buyer.Settlement, buyer, 0, 1f, out float _);
            st.traffic.TryGetValue(key, out float again);
            if (again != after || st.traffic.Count != (before == 0f && want > 0f ? pairs + 1 : pairs)) bad.Add("roads (traffic): a delivery from nowhere or from the same town was counted");
            // Undo what the deliveries did (stock, trade volume); the pair's traffic goes back to what it was.
            buyer.stock[0] -= 3f;
            buyer.recentTrade -= 3f;
            if (before == 0f) st.traffic.Remove(key);
            else st.traffic[key] = before;
        }

        // ---- Effects ----

        private static bool FindFriendlyTownWithRoute(LivingWorldComponent c, Map home, List<int> tiles, out CompSettlementLife town)
        {
            town = null;
            int tries = 0;
            foreach (CompSettlementLife s in c.activeSettlements.OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Settlement.Tile)))
            {
                Faction f = s.Settlement.Faction;
                // not one vanilla roads already join
                if (!s.Active || f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy || Roads.Connected(home, s.Settlement) || tries++ > 12) continue;
                if (!Roads.PlanRoute(home.Tile, s.Settlement.Tile, Tuning.T.roadPlayerMaxEdges, tiles, out RouteReject _)) continue;
                town = s;
                return true;
            }
            return false;
        }

        /// <summary>A road from the colony to a friendly town joins them (only while the road is visible and short enough), changes the
        /// Neighbours score, lifts fame by the rule (never past the ceiling), is credited once, and goes away with the road.</summary>
        private static void Effects(List<string> bad, LivingWorldComponent c)
        {
            Map home = Neighbourhood.Home;
            if (home == null)
            {
                Log.Message(Tag + "no colony on the surface for the effect cases");
                return;
            }
            RoadState st = c.roadState;
            var tiles = new List<int>();
            if (!FindFriendlyTownWithRoute(c, home, tiles, out CompSettlementLife town))
            {
                Log.Message(Tag + "no friendly town with a buildable road to the colony for the effect cases");
                return;
            }
            Settlement s = town.Settlement;
            var baselines = new List<RoadDef>();
            for (int i = 0; i + 1 < tiles.Count; i++) baselines.Add(Roads.RoadBetween(tiles[i], tiles[i + 1]));
            var fames = new Dictionary<CompSettlementLife, float>();
            foreach (CompSettlementLife x in c.activeSettlements) fames[x] = x.fame;
            int joined = st.joinedTowns.Count, lastFame = st.lastFameTick;
            int connectEdges = Tuning.T.roadConnectEdges;
            bool wasJoined = st.joinedTowns.Contains(s.ID);
            try
            {
                if (Roads.Connected(home, s) || Roads.InspectLine(s) != null || Roads.NeighbourFactor(home, s) != 1f) bad.Add("roads (effects): the town is joined to the colony before any road exists");
                for (int i = 0; i + 1 < tiles.Count; i++) Roads.LaySegment(tiles[i], tiles[i + 1], LWRoadDefOf.DirtRoad);
                if (!Roads.Connected(home, s)) bad.Add($"roads (effects): a road of {tiles.Count - 1} links from the colony to {s.Label} does not join them");
                if (Roads.NeighbourFactor(home, s) != Tuning.T.roadNeighbourFactor) bad.Add("roads (effects): the Neighbours factor of a joined town is not the tuned one");
                if (Roads.InspectLine(s) == null) bad.Add("roads (effects): a joined town has no inspect line");
                // The link-count boundary: a town as many links away as the limit is joined, one more is not.
                Tuning.T.roadConnectEdges = tiles.Count - 2;
                if (Roads.Connected(home, s)) bad.Add($"roads (effects): a town {tiles.Count - 1} links away is joined with a limit of {tiles.Count - 2}");
                Tuning.T.roadConnectEdges = tiles.Count - 1;
                if (!Roads.Connected(home, s)) bad.Add($"roads (effects): a town {tiles.Count - 1} links away is not joined with a limit of {tiles.Count - 1}");
                Tuning.T.roadConnectEdges = connectEdges;
                // Fame: 0.49 → the ceiling, the ceiling and above stay, a bad name mends a little.
                float ceiling = Tuning.T.roadFameCeiling, gain = Tuning.T.roadFameGain;
                foreach ((float from, float expect) in new[] { (ceiling - 0.01f, ceiling), (ceiling, ceiling), (0.8f, 0.8f), (-0.2f, -0.2f + gain) })
                {
                    town.fame = from;
                    st.lastFameTick = FactionState.Never;
                    Roads.FameDaily(c, st, SimClock.Now);
                    if (Math.Abs(town.fame - expect) > 0.0001f) bad.Add($"roads (effects): fame {from} became {town.fame}, expected {expect}");
                }
                // Credit goes only to a connection the job's own new links made: links of another builder or an unrelated job do not earn
                // the town (it was joined without them), a job that only upgraded roads earns nothing, the job's own links earn it once.
                var own = new List<long>();
                for (int i = 0; i + 1 < tiles.Count; i++) own.Add(Roads.EdgeKey(tiles[i], tiles[i + 1]));
                st.joinedTowns.Remove(s.ID);
                int before = c.chronicle.entries.Count;
                Roads.Notify_PlayerRouteFinished(null, new List<long> { Roads.EdgeKey(int.MaxValue - 1, int.MaxValue) });
                if (st.joinedTowns.Contains(s.ID) || c.chronicle.entries.Count != before) bad.Add("roads (effects): an unrelated new link was credited with a connection that exists without it");
                Roads.Notify_PlayerRouteFinished(null, new List<long>());
                if (st.joinedTowns.Contains(s.ID) || c.chronicle.entries.Count != before) bad.Add("roads (effects): a job that made no new link was credited");
                Roads.Notify_PlayerRouteFinished(null, own);
                int firstCredit = c.chronicle.entries.Count - before;
                Roads.Notify_PlayerRouteFinished(null, own);
                if (!st.joinedTowns.Contains(s.ID) || firstCredit < 1 || c.chronicle.entries.Count - before != firstCredit) bad.Add($"roads (effects): the connection was credited {c.chronicle.entries.Count - before} times (first {firstCredit}), not once");
                // The town is joined by the job's links together with a link of someone else: still the job's connection.
                if (own.Count >= 2)
                {
                    st.joinedTowns.Remove(s.ID);
                    before = c.chronicle.entries.Count;
                    Roads.Notify_PlayerRouteFinished(null, own.Skip(1).ToList());
                    if (!st.joinedTowns.Contains(s.ID) || c.chronicle.entries.Count == before) bad.Add("roads (effects): a connection completed by the job's links (and one of another builder's) was not credited");
                }
            }
            finally
            {
                Tuning.T.roadConnectEdges = connectEdges;
                for (int i = 0; i + 1 < tiles.Count; i++) Roads.RestoreLink(tiles[i], tiles[i + 1], baselines[i]);
                foreach (KeyValuePair<CompSettlementLife, float> kv in fames) kv.Key.fame = kv.Value;
                st.lastFameTick = lastFame;
                while (st.joinedTowns.Count > joined) st.joinedTowns.RemoveAt(st.joinedTowns.Count - 1);
                if (wasJoined && !st.joinedTowns.Contains(s.ID)) st.joinedTowns.Add(s.ID);
            }
            if (Roads.Connected(home, s)) bad.Add("roads (effects): the town is still joined after the road was taken away (cache not invalidated)");
            if (Roads.InspectLine(s) != null) bad.Add("roads (effects): the inspect line stays after the road was taken away");
        }

        // ---- Roads off ----

        /// <summary>Switched off (no NPC building, no effects, no gizmo; nothing is lost, what is built stays), while traffic is still
        /// counted (it follows the economy), so the cases only put the pair's traffic back to what it was.</summary>
        private static void RoadsOff(List<string> bad, LivingWorldComponent c)
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            RoadState st = c.roadState;
            CompSettlementLife a = c.activeSettlements.FirstOrDefault(s => s.Active);
            CompSettlementLife b = c.activeSettlements.FirstOrDefault(s => s.Active && s != a);
            if (a == null || b == null) return;
            var tiles = new List<int>();
            bool was = stored.roads;
            RoadRoute route = null;
            long key = Roads.PairKey(a.Settlement.ID, b.Settlement.ID);
            st.traffic.TryGetValue(key, out float traffic);
            var trafficBefore = new Dictionary<long, float>(st.traffic);
            float maxTraffic = Roads.StatMaxTraffic;
            try
            {
                stored.roads = false;
                Roads.Notify_RoadsSettingChanged();
                if (Roads.Active) bad.Add("roads (off): Active with the setting off");
                Roads.NoteDelivery(a.Settlement, b.Settlement, 5f);
                st.traffic.TryGetValue(key, out float after);
                bool economy = LivingWorldMod.Settings.simulateEconomy;
                if (Math.Abs(after - traffic - (economy ? 5f : 0f)) > 0.001f) bad.Add($"roads (off): a delivery of 5 changed the traffic by {after - traffic} with the economy {(economy ? "on" : "off")}");
                if (Roads.PlanRoute(a.Settlement.Tile, b.Settlement.Tile, 30, tiles, out RouteReject _) && tiles.Count > 1)
                {
                    route = Roads.CreateRoute(c, st, a, b, tiles);
                    int version = Roads.Version, next = route.next;
                    Roads.DailyStep(c, 1f);
                    if (Roads.Version != version || route.next != next) bad.Add("roads (off): the daily step built or changed a road");
                }
                Map home = Neighbourhood.Home;
                if (home != null && (Roads.Connected(home, a.Settlement) || Roads.NeighbourFactor(home, a.Settlement) != 1f || Roads.InspectLine(a.Settlement) != null)) bad.Add("roads (off): an effect is on");
            }
            finally
            {
                stored.roads = was;
                if (route != null && st.Route(route.id) != null) st.Drop(route);
                Roads.Notify_RoadsSettingChanged();
                st.traffic.Clear(); // the delivery above and the daily step's decay touched every pair
                foreach (KeyValuePair<long, float> kv in trafficBefore) st.traffic[kv.Key] = kv.Value;
                Roads.StatMaxTraffic = maxTraffic;
            }
            if (!Roads.Active) bad.Add("roads (off): not Active after the setting went back on");
        }

        /// <summary>A world prepared for removal / roads off from the start: nothing builds, no traffic is counted without the economy (it
        /// is with it, roads or not), and a caravan job is not kept.</summary>
        private static void RoadsOffWorld(List<string> bad, LivingWorldComponent c)
        {
            RoadState st = c.roadState;
            if (st.routes.Any(r => r.state == RouteState.Open && r.changed > 0)) bad.Add("roads (off world): a route was building with roads off");
            if (Roads.StatEdgesLaid > 0) bad.Add($"roads (off world): {Roads.StatEdgesLaid} links were laid with roads off");
            if (!LivingWorldMod.Settings.simulateEconomy && st.traffic.Count > 0) bad.Add($"roads (off world): {st.traffic.Count} pairs counted traffic with the economy off");
            // With the economy on, traffic is counted whether roads are on or not: history's direct deliveries leave some by landing.
            // Logged, not asserted: a short run may have none.
            if (LivingWorldMod.Settings.simulateEconomy) Log.Message($"{Tag}roads off world: {st.traffic.Count} pairs with traffic (counted with roads off, the economy on){(st.traffic.Count == 0 ? ", NONE: nothing was delivered yet, or counting is gated on roads again" : "")}");
            foreach (Caravan car in Find.WorldObjects.Caravans)
                if (car.GetComponent<CompRoadBuilder>()?.HasJob == true) bad.Add("roads (off world): a caravan still has a road job");
            if (AutoTest.Plan == "normal") InspectRoadsOff(bad);
        }

        // ---- Merge and removal ----

        internal static Pawn TempColonist()
        {
            for (int i = 0; i < 12; i++)
            {
                Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                if (p.skills == null || p.WorkTypeIsDisabled(WorkTypeDefOf.Construction))
                {
                    p.Discard(silentlyRemoveReferences: true);
                    continue;
                }
                p.health.RemoveAllHediffs(); // an illness or addiction they were born with must not lay them low in the middle of a case
                for (int k = 0; k < 2; k++)
                {
                    Thing meals = ThingMaker.MakeThing(ThingDefOf.MealSimple);
                    meals.stackCount = 10;
                    p.inventory.innerContainer.TryAdd(meals);
                }
                keptPawns.Add(p);
                testPawnIds.Add(p.ThingID);
                return p;
            }
            return null;
        }

        internal static Caravan MakeCaravan(PlanetTile at, params Pawn[] pawns) =>
            CaravanMaker.MakeCaravan(pawns, Faction.OfPlayer, at, addToWorldPawnsIfNotAlready: true);

        internal static void Give(Pawn p, ThingDef def, int count)
        {
            while (count > 0)
            {
                Thing t = ThingMaker.MakeThing(def);
                t.stackCount = Math.Min(count, def.stackLimit);
                count -= t.stackCount;
                p.inventory.innerContainer.TryAdd(t);
            }
        }

        /// <summary>Start tile by colony (not in <paramref name="used"/> ), target <paramref name="minEdges"/>
        /// – <paramref name="maxEdges"/> links off; <paramref name="requireDirtFirst"/> : ACTUAL first edge needs dirt. </summary>
        private static bool FindJobSites(PlanetLayer surface, int minEdges, int maxEdges, HashSet<int> used, out PlanetTile start, out PlanetTile dest, bool requireDirtFirst = false)
        {
            start = dest = PlanetTile.Invalid;
            Map home = Neighbourhood.Home;
            if (home == null) return false;
            surface.GetTileNeighbors(home.Tile, neighbourBuf);
            var starts = neighbourBuf.Where(n => Roads.Buildable(surface, n.tileId, home.Tile.tileId) && (used == null || !used.Contains(n.tileId))).ToList();
            var tiles = new List<int>();
            var around = new List<PlanetTile>();
            foreach (PlanetTile s in starts)
            {
                var seen = new Dictionary<int, int> { [s.tileId] = 0 };
                var queue = new List<int> { s.tileId };
                for (int head = 0; head < queue.Count; head++)
                {
                    int t = queue[head], d = seen[t];
                    if (d >= maxEdges) continue;
                    surface.GetTileNeighbors(t, around);
                    foreach (PlanetTile n in around)
                    {
                        if (seen.ContainsKey(n.tileId) || !BareTile(surface, n.tileId) || n.tileId == home.Tile.tileId) continue;
                        seen[n.tileId] = d + 1;
                        queue.Add(n.tileId);
                    }
                }
                int tried = 0;
                foreach (int t in queue)
                {
                    if (seen[t] < minEdges || seen[t] > maxEdges || tried++ > 25) continue;
                    var candidate = new PlanetTile(t, surface);
                    if (!Roads.PlanRoute(s, candidate, 30, tiles, out RouteReject _) || tiles.Count - 1 < minEdges || tiles.Count - 1 > maxEdges) continue;
                    if (requireDirtFirst && Roads.Need(tiles[0], tiles[1], LWRoadDefOf.DirtRoad) != EdgeNeed.Needs) continue;
                    start = s;
                    dest = candidate;
                    used?.Add(s.tileId);
                    return true;
                }
            }
            return false;
        }

        // ---- Caravan fixtures ----

        /// <summary>Caravans and links a test case makes, taken away again when it is done.</summary>
        private sealed class Rig : IDisposable
        {
            public readonly List<Caravan> caravans = new List<Caravan>();
            private readonly List<(int a, int b, RoadDef was)> links = new List<(int, int, RoadDef)>();

            /// <summary>A caravan of <paramref name="pawns"/> temporary colonists at the tile (null if none could be made); with
            /// <paramref name="walksAtNight"/> it has no rest need, since the clock-frozen walk would pass or stall by the seed.</summary>
            public Caravan Make(PlanetTile at, int pawns, bool walksAtNight = false)
            {
                var list = new List<Pawn>();
                for (int i = 0; i < pawns; i++)
                {
                    Pawn p = TempColonist();
                    if (p == null) return null;
                    if (walksAtNight && p.needs?.rest != null)
                    {
                        p.needs.AllNeeds.Remove(p.needs.rest);
                        p.needs.rest = null;
                    }
                    list.Add(p);
                }
                Caravan car = MakeCaravan(at, list.ToArray());
                caravans.Add(car);
                return car;
            }

            /// <summary>Starts a road job via the click path (working phase), finishing the first link at once with <paramref
            /// name="travelling"/> so the caravan walks on the job's account; <paramref name="def"/> orders a non-dirt grade.</summary>
            public bool Job(Caravan car, PlanetTile start, PlanetTile dest, bool travelling, out CompRoadBuilder comp, RoadDef def = null)
            {
                comp = car.GetComponent<CompRoadBuilder>();
                if (comp == null || !comp.OnTargetChosen(def ?? LWRoadDefOf.DirtRoad, start, new GlobalTargetInfo(dest)) || !comp.HasJob) return false;
                int a = comp.JobTiles[0], b = comp.JobTiles[1];
                links.Add((a, b, Roads.RoadBetween(a, b)));
                return !travelling || (comp.Test_CompleteLinkNow() && comp.Phase == RoadPhase.Travelling && car.pather.Moving && comp.JobOwnsMove);
            }

            public void Dispose()
            {
                foreach (Caravan car in caravans) DisposeCaravan(car);
                // newest first: the oldest record holds the original
                for (int i = links.Count - 1; i >= 0; i--) Roads.RestoreLink(links[i].a, links[i].b, links[i].was);
            }
        }

        /// <summary>The pather walks to the end of its walk (a walk costs a few thousand ticks; each call pays up to 30000).</summary>
        private static void Walk(Caravan car)
        {
            for (int i = 0; i < 8 && car.pather.Moving; i++) car.pather.PatherTickInterval(30000);
        }

        // ---- Who owns a caravan's walk ----

        /// <summary>Job's own walk vs others' orders and vanilla restarts: hop arrivals are swallowed but an arrival action set in the
        /// gap runs once; an order to the next tile ends the job and keeps it; a reload restart and a rest pause keep the job.</summary>
        private static void TravelOwnership(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            if (!FindJobSites(surface, 3, 6, null, out PlanetTile start, out PlanetTile dest))
            {
                Log.Message(Tag + "no sites for the travel cases");
                return;
            }
            using (var rig = new Rig())
            {
                bool Setup(string name, out Caravan car, out CompRoadBuilder comp, out PlanetTile next)
                {
                    next = PlanetTile.Invalid;
                    comp = null;
                    car = rig.Make(start, 1);
                    if (car == null)
                    {
                        bad.Add($"roads (travel {name}): no construction-capable temporary colonist");
                        return false;
                    }
                    if (!rig.Job(car, start, dest, travelling: true, out comp))
                    {
                        bad.Add($"roads (travel {name}): could not put a job into its travelling phase ({(comp == null ? "no comp" : comp.HasJob ? comp.Phase.ToString() : "no job")})");
                        return false;
                    }
                    next = new PlanetTile(comp.JobTiles[1], surface);
                    return true;
                }

                // Between the pather's arrival and the comp's next step: a current-tile arrival action must run, once.
                if (Setup("arrival", out Caravan car, out CompRoadBuilder comp, out PlanetTile next))
                {
                    Walk(car);
                    if (car.pather.Moving || car.Tile != next) bad.Add("roads (travel arrival): the job's own walk did not end on the next tile");
                    else if (!comp.HasJob || comp.Phase != RoadPhase.Travelling) bad.Add($"roads (travel arrival): the job changed before its comp stepped ({comp.Phase})");
                    var action = new CountingArrival();
                    bool accepted = car.pather.StartPath(car.Tile, action, repathImmediately: true);
                    if (!accepted || action.arrived != 1) bad.Add($"roads (travel arrival): an arrival action ordered at the current tile in that gap ran {action.arrived} times (accepted {accepted}), not once");
                    if (comp.HasJob) bad.Add("roads (travel arrival): the job outlived an order given at its caravan's tile");
                }
                // The same destination with an arrival action: the job ends, the walk and the action stay.
                if (Setup("same destination with an action", out car, out comp, out next))
                {
                    int jobId = comp.JobId;
                    var action = new CountingArrival();
                    bool accepted = car.pather.StartPath(next, action, repathImmediately: true);
                    if (!accepted) bad.Add("roads (travel same destination): the order was refused");
                    if (comp.HasJob || !Roads.CancelledJobs.TryGetValue(jobId, out string why) || why != "LW_Roads_Cancelled_Ordered") bad.Add("roads (travel same destination): an order to the job's next tile did not end the job as an order");
                    if (!car.pather.Moving || Patch_PathFollower_RoadHopArrived.ArrivalActionOf(car.pather) != action) bad.Add("roads (travel same destination): the order's walk or arrival action was disturbed");
                    Walk(car);
                    if (action.arrived != 1) bad.Add($"roads (travel same destination): the order's arrival action ran {action.arrived} times, not once");
                }
                // The same destination without an action; stopping the job or switching roads off right after leaves that walk alone.
                if (Setup("same destination", out car, out comp, out next))
                {
                    bool accepted = car.pather.StartPath(next, null, repathImmediately: true);
                    if (!accepted || comp.HasJob) bad.Add("roads (travel same destination): a plain order to the job's next tile did not end the job");
                    comp.Cancel(stopOwnMovement: true, "LW_Roads_Cancelled_Stopped");
                    Roads.CancelAllJobs();
                    if (!car.pather.Moving || car.pather.Destination != next) bad.Add("roads (travel same destination): stopping the job right after the order stopped the player's walk");
                }
                // The job's own walk is stopped by a cancel that says so.
                if (Setup("own walk", out car, out comp, out next))
                {
                    comp.Cancel(stopOwnMovement: true, null);
                    if (comp.HasJob || car.pather.Moving) bad.Add("roads (travel own walk): cancelling did not stop the job's own walk");
                }
                // Vanilla restarting the saved path after a load, and a rest's pause: neither is an order.
                if (Setup("reload and rest", out car, out comp, out next))
                {
                    car.pather.StartPath(car.pather.Destination, null, repathImmediately: true, resetPauseStatus: false);
                    if (!comp.HasJob || !comp.JobOwnsMove) bad.Add("roads (travel reload): vanilla restarting the saved path cancelled the job");
                    car.pather.Paused = true;
                    comp.CompTickInterval(250);
                    if (!comp.HasJob) bad.Add("roads (travel rest): a paused walk cancelled the job");
                    car.pather.Paused = false;
                }
                // Roads switched off in the main menu: after the load the caravan must not walk on while its comp waits for the next step.
                if (Setup("off after a load", out car, out comp, out next))
                {
                    bool roads = LivingWorldMod.Stored.roads;
                    try
                    {
                        LivingWorldMod.Stored.roads = false;
                        car.pather.StartPath(car.pather.Destination, null, repathImmediately: true, resetPauseStatus: false);
                        car.pather.nextTileCostLeft = 60f;
                        PlanetTile at = car.Tile;
                        comp.CompTickInterval(15);
                        Walk(car);
                        if (comp.HasJob || car.pather.Moving || car.Tile != at) bad.Add($"roads (travel off after a load): the caravan went on (job {comp.HasJob}, moving {car.pather.Moving}, left its tile {car.Tile != at})");
                        if (!car.pather.StartPath(next, null, repathImmediately: true)) bad.Add("roads (travel off after a load): an order was refused");
                        comp.CompTickInterval(15);
                        if (!car.pather.Moving) bad.Add("roads (travel off after a load): a walk that is not the job's was stopped");
                    }
                    finally { LivingWorldMod.Stored.roads = roads; }
                }
            }
        }

        // ---- The progress gate ----

        /// <summary>"Progress" means the caravan moved, the job went on or work grew, not a phase value alone: a deliberately frozen pather
        /// keeps the job in travelling phase and the gate must refuse it, while the same job with the pather running passes.</summary>
        private static void ProgressGate(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            if (!FindJobSites(surface, 3, 6, null, out PlanetTile start, out PlanetTile dest))
            {
                Log.Message(Tag + "no sites for the progress gate case");
                return;
            }
            using (var rig = new Rig())
            {
                Caravan car = rig.Make(start, 1);
                if (car == null || !rig.Job(car, start, dest, travelling: true, out CompRoadBuilder comp))
                {
                    bad.Add("roads (gate): could not put a job into its travelling phase");
                    return;
                }
                Progress before = Progress.Of(car, comp);
                car.pather.Paused = true; // frozen
                for (int i = 0; i < 6; i++)
                {
                    car.pather.PatherTickInterval(30000);
                    comp.CompTickInterval(250);
                }
                Progress frozen = Progress.Of(car, comp);
                if (!comp.HasJob || comp.Phase != RoadPhase.Travelling) bad.Add($"roads (gate): the frozen job is not in its travelling phase ({frozen})");
                if (Progress.Advanced(before, frozen)) bad.Add($"roads (gate): the gate accepted a frozen pather as progress ({before} → {frozen})");
                if (Progress.Advanced(before, new Progress(before.tile, before.index, before.work, RoadPhase.Working))) bad.Add("roads (gate): a change of phase alone was accepted as progress");
                car.pather.Paused = false;
                for (int i = 0; i < 6; i++)
                {
                    car.pather.PatherTickInterval(30000);
                    comp.CompTickInterval(250);
                }
                Progress moved = Progress.Of(car, comp);
                if (!Progress.Advanced(before, moved)) bad.Add($"roads (gate): the gate refused a job whose pather ran ({before} → {moved})");
            }
        }

        // ---- Merge, split, map entry ----

        /// <summary>Through the game's merge (bigger caravan survives, either listing order): loser's job gone, survivor's stays and
        /// revalidates; split-off caravans (dialog's steps) start idle, old job untouched; caravans entering a map keep no job.</summary>
        private static void MergeAndSplit(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            if (!FindJobSites(surface, 3, 6, null, out PlanetTile start, out PlanetTile dest))
            {
                Log.Message(Tag + "no sites for the merge case");
                return;
            }
            MethodInfo merge = AccessTools.Method(typeof(CaravanMergeUtility), "MergeCaravans");
            if (merge == null)
            {
                bad.Add("roads (merge): the game's merge entry point (CaravanMergeUtility.MergeCaravans) was not found");
                return;
            }
            using (var rig = new Rig())
            {
                foreach ((bool bigJob, bool smallJob) in new[] { (true, true), (false, true), (true, false) })
                {
                    foreach (bool bigFirst in new[] { true, false })
                    {
                        string name = $"survivor job {bigJob}, loser job {smallJob}, {(bigFirst ? "survivor" : "loser")} listed first";
                        Caravan big = rig.Make(start, 2), small = rig.Make(start, 1);
                        if (big == null || small == null)
                        {
                            bad.Add("roads (merge): no construction-capable temporary colonists");
                            return;
                        }
                        CompRoadBuilder cb = big.GetComponent<CompRoadBuilder>(), cs = small.GetComponent<CompRoadBuilder>();
                        if ((bigJob && !rig.Job(big, start, dest, false, out cb)) || (smallJob && !rig.Job(small, start, dest, false, out cs)))
                        {
                            bad.Add($"roads (merge {name}): could not start the jobs");
                            continue;
                        }
                        merge.Invoke(null, new object[] { bigFirst ? new List<Caravan> { big, small } : new List<Caravan> { small, big } });
                        if (!small.Destroyed || big.Destroyed) bad.Add($"roads (merge {name}): the bigger caravan did not survive the merge");
                        if (cs.HasJob) bad.Add($"roads (merge {name}): the merged-away caravan still has a job");
                        if (cb.HasJob != bigJob) bad.Add($"roads (merge {name}): the survivor {(bigJob ? "lost its job" : "has a job that was not its own")}");
                        if (cb.HasJob)
                        {
                            cb.CompTickInterval(250);
                            if (!cb.HasJob) bad.Add($"roads (merge {name}): the survivor's job was cancelled when it revalidated");
                        }
                    }
                }
                // Split, the way the split dialog does it (the dialog itself needs a window).
                Caravan whole = rig.Make(start, 2);
                if (whole != null && rig.Job(whole, start, dest, false, out CompRoadBuilder cw))
                {
                    Pawn leaving = whole.PawnsListForReading[1];
                    var leaves = new List<Pawn> { leaving };
                    CaravanInventoryUtility.MoveAllInventoryToSomeoneElse(leaving, whole.PawnsListForReading, leaves);
                    whole.RemovePawn(leaving);
                    Caravan fresh = CaravanMaker.MakeCaravan(leaves, whole.Faction, whole.Tile, addToWorldPawnsIfNotAlready: true);
                    rig.caravans.Add(fresh);
                    if (fresh.GetComponent<CompRoadBuilder>() is not CompRoadBuilder cf) bad.Add("roads (split): the new caravan has no road builder comp");
                    else if (cf.HasJob) bad.Add("roads (split): the new caravan started with a job");
                    cw.CompTickInterval(250);
                    if (!cw.HasJob) bad.Add("roads (split): the old caravan lost its job in the split");
                }
                else bad.Add("roads (split): could not set up the split case");
                // Entering a map takes the caravan out of the world: its job goes with it.
                Map map = Find.AnyPlayerHomeMap;
                Caravan entering = map == null ? null : rig.Make(start, 1);
                if (entering != null && rig.Job(entering, start, dest, false, out CompRoadBuilder ce))
                {
                    var pawns = new List<Pawn>(entering.PawnsListForReading);
                    CaravanEnterMapUtility.Enter(entering, map, CaravanEnterMode.Edge);
                    if (ce.HasJob) bad.Add("roads (map entry): a caravan that entered a map kept its job");
                    foreach (Pawn p in pawns)
                    {
                        if (!p.Destroyed) p.Destroy();
                        if (!p.Discarded) p.Discard(silentlyRemoveReferences: true);
                    }
                }
                else if (map != null) bad.Add("roads (map entry): could not set up the map entry case");
            }
        }

        // ---- Removal ----

        /// <summary>The real "prepare for removal" (via <see cref="LivingWorldMod.PrepareForRemoval"/> ): both jobs end at once; the
        /// job's own walk stops, the ordinary one does not; finished link stays, nothing built after, no new job starts.</summary>
        private static void Removal(List<string> bad, LivingWorldComponent c)
        {
            ContractRemoval contract = ContractRemoval.Begin(bad, c);
            try
            {
                RemovalJobs(bad, c, contract);
            }
            finally
            {
                contract?.Dispose();
            }
        }

        private static void RemovalJobs(List<string> bad, LivingWorldComponent c, ContractRemoval contract)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            if (!FindJobSites(surface, 3, 6, null, out PlanetTile start, out PlanetTile dest))
            {
                Log.Message(Tag + "no sites for the removal case");
                return;
            }
            using (var rig = new Rig())
            {
                Caravan w = rig.Make(start, 1), t = rig.Make(start, 1), e = rig.Make(start, 1);
                if (w == null || t == null || e == null)
                {
                    bad.Add("roads (removal): no construction-capable temporary colonists");
                    return;
                }
                if (!rig.Job(w, start, dest, false, out CompRoadBuilder cw) || !rig.Job(t, start, dest, true, out CompRoadBuilder ct))
                {
                    bad.Add("roads (removal): could not start the jobs");
                    return;
                }
                if (cw.Phase != RoadPhase.Working || w.pather.Moving || ct.Phase != RoadPhase.Travelling || !t.pather.Moving) bad.Add("roads (removal): the jobs are not in the phases the case needs");
                PlanetTile away = PlanetTile.Invalid;
                var around = new List<PlanetTile>();
                surface.GetTileNeighbors(start, around);
                foreach (PlanetTile n in around)
                    if (!cw.JobTiles.Contains(n.tileId) && Roads.Buildable(surface, start.tileId, n.tileId))
                    {
                        away = n;
                        break;
                    }
                bool walking = away.Valid && e.pather.StartPath(away, null, repathImmediately: true) && e.pather.Moving;
                if (!walking) Log.Message(Tag + "no ordinary walk for the removal case");
                int laid = ct.JobTiles[0], laidTo = ct.JobTiles[1];
                RoadDef laidDef = Roads.RoadBetween(laid, laidTo);
                if (laidDef == null) bad.Add("roads (removal): the travelling job has laid no link");
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                try
                {
                    contract?.Snapshot();
                    LivingWorldMod.PrepareForRemoval();
                    contract?.Prepared(bad);
                    if (cw.HasJob || ct.HasJob) bad.Add("roads (removal): a job survived 'prepare for removal'");
                    if (t.pather.Moving) bad.Add("roads (removal): the job's own walk was left going");
                    if (walking && (!e.pather.Moving || e.pather.Destination != away)) bad.Add("roads (removal): an ordinary walk was stopped along with the jobs");
                    if (Roads.RoadBetween(laid, laidTo) != laidDef) bad.Add("roads (removal): the link a cancelled job had finished was taken away");
                    if (Roads.Active) bad.Add("roads (removal): roads are still active on a save prepared for removal");
                    int version = Roads.Version;
                    cw.CompTickInterval(1000);
                    ct.CompTickInterval(1000);
                    cw.OnTargetChosen(LWRoadDefOf.DirtRoad, start, new GlobalTargetInfo(dest));
                    if (cw.HasJob) bad.Add("roads (removal): a job could be started on a save prepared for removal");
                    if (Roads.Version != version) bad.Add("roads (removal): a road was built or changed after preparing for removal");
                }
                finally
                {
                    c.preparedForRemoval = false;
                    Territory.Rebuild(c); // what the re-enable button does
                    Roads.Notify_RoadsSettingChanged();
                }
                if (!Roads.Active) bad.Add("roads (removal): roads are not active after the save was switched back on");
                contract?.Reenabled(bad);
            }
        }

        // ---- Redraw ----

        /// <summary>Layer dirtied once per burst; NPC changes while the view draws throttle to one per roadRedrawMinDays, player links go
        /// at once, a hidden view takes every change; full rebuild timed twice (first may include JIT) vs regression guard.</summary>
        private static void Redraw(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var layer = surface.GetLayer<WorldDrawLayer_Roads>();
            if (layer == null)
            {
                Log.Message(Tag + "no roads draw layer in the headless world");
                return;
            }
            try
            {
                Roads.ResetRedrawThrottle();
                Roads.WorldRenderedOverride = true;
                int redraws = Roads.StatRedraws;
                Roads.Notify_HistoryEnded();
                Roads.Notify_HistoryEnded();
                Roads.FlushRedraw(1_000_000);
                Roads.FlushRedraw(1_000_000);
                if (Roads.StatRedraws != redraws + 1) bad.Add($"roads (redraw): {Roads.StatRedraws - redraws} invalidations for one burst of changes");

                // A week of continuous NPC changes (one an hour) while the world is drawn.
                int minDays = Math.Max(1, Tuning.T.roadRedrawMinDays);
                Roads.ResetRedrawThrottle();
                redraws = Roads.StatRedraws;
                int start = 2_000_000, changes = 0;
                for (int h = 0; h < 7 * 24; h++)
                {
                    Roads.NoteChange(urgent: false);
                    changes++;
                    Roads.FlushRedraw(start + h * GenDate.TicksPerHour);
                }
                int shown = Roads.StatRedraws - redraws, allowed = (7 + minDays - 1) / minDays;
                if (shown < 1 || shown > allowed) bad.Add($"roads (redraw): {shown} invalidations in a week of {changes} NPC changes with the world drawn (expected 1 to {allowed}, one per {minDays} days)");

                // A player's link inside the window goes through at once.
                Roads.NoteChange(urgent: false);
                Roads.FlushRedraw(start + 7 * 24 * GenDate.TicksPerHour);
                int before = Roads.StatRedraws;
                Roads.NoteChange(urgent: true);
                Roads.FlushRedraw(start + 7 * 24 * GenDate.TicksPerHour + 1);
                if (Roads.StatRedraws != before + 1) bad.Add("roads (redraw): a player's link did not redraw the roads layer at once");

                // Hidden world view: no waiting, the layer is only marked.
                Roads.WorldRenderedOverride = false;
                Roads.ResetRedrawThrottle();
                redraws = Roads.StatRedraws;
                for (int h = 0; h < 24; h++)
                {
                    Roads.NoteChange(urgent: false);
                    Roads.FlushRedraw(start + h * GenDate.TicksPerHour);
                }
                if (Roads.StatRedraws - redraws != 24) bad.Add($"roads (redraw): with the world view hidden {Roads.StatRedraws - redraws} of 24 changes marked the layer");
                Log.Message($"{Tag}redraw batching: {shown} invalidations in a week of {changes} NPC changes with the world drawn (minimum {minDays} days apart)");
            }
            finally
            {
                Roads.WorldRenderedOverride = null;
                Roads.ResetRedrawThrottle();
                Roads.Notify_HistoryEnded(); // one real invalidation for whatever the checks changed
            }
            double limit = AutoTest.Plan == "stress" ? 1500d : 400d;
            var sw = Stopwatch.StartNew();
            layer.RegenerateNow();
            double first = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            layer.RegenerateNow();
            double second = sw.Elapsed.TotalMilliseconds;
            Log.Message($"[LivingWorld:metrics] roads regen ms first={first:F1} second={second:F1} tiles={surface.TilesCount}");
            if (Math.Max(first, second) > limit) bad.Add($"roads (redraw): a full regeneration of the roads layer took {Math.Max(first, second):F0} ms (regression guard {limit:F0})");
        }

        // ---- A player's link reaches the roads layer ----

        private static readonly FieldInfo subMeshesField = AccessTools.Field(typeof(WorldDrawLayerBase), "subMeshes");

        /// <summary>Vertices in the layer's meshes, and how many of them lie within one tile of the given tile centres.</summary>
        private static void CountVerts(WorldDrawLayer layer, PlanetLayer surface, List<Vector3> centres, out int all, out int near)
        {
            all = near = 0;
            float reach = surface.AverageTileSize;
            foreach (LayerSubMesh m in (List<LayerSubMesh>)subMeshesField.GetValue(layer))
            {
                all += m.verts.Count;
                foreach (Vector3 v in m.verts)
                    foreach (Vector3 c in centres)
                        if ((v - c).sqrMagnitude < reach * reach)
                        {
                            near++;
                            break;
                        }
            }
        }

        /// <summary>A player's new link marks the roads layer dirty at once with the throttle open, and the layer's next rebuild holds
        /// geometry for it; the layer is rebuilt with <c>RegenerateNow</c> because nothing is drawn here.</summary>
        private static void PlayerLinkDrawn(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var layer = surface.GetLayer<WorldDrawLayer_Roads>();
            if (layer == null)
            {
                Log.Message(Tag + "no roads draw layer in the headless world: the player link case is skipped");
                return;
            }
            if (!FindChain(surface, 4, out List<int> chain))
            {
                Log.Message(Tag + "no bare chain for the player link case");
                return;
            }
            var laid = new List<(int a, int b)>();
            var medicine = LWDefOf.LW_Medicine;
            try
            {
                LWDefOf.LW_Medicine = null;
                LivingWorldStartup.RefreshSimulationReady();
                if (LivingWorldStartup.SimulationReady || RoadContracts.Active) bad.Add("roads (drawn): economic work admitted without medicine");
                Roads.WorldRenderedOverride = true; // the world view is open: only an urgent change may pass the throttle
                Roads.ResetRedrawThrottle();
                layer.RegenerateNow();
                var centres = chain.Select(t => surface.GetTileCenter(t)).ToList();
                CountVerts(layer, surface, centres, out int before, out int nearBefore);
                if (layer.Dirty) bad.Add("roads (drawn): the roads layer is dirty right after it was rebuilt");
                for (int i = 0; i + 1 < chain.Count; i++)
                {
                    if (Roads.LaySegment(chain[i], chain[i + 1], LWRoadDefOf.StoneRoad, player: true) != LayResult.Changed) bad.Add($"roads (drawn): the player's link {i} was not laid");
                    else laid.Add((chain[i], chain[i + 1]));
                }
                int redraws = Roads.StatRedraws;
                LivingWorldComponent.Instance.WorldComponentTick();
                if (Roads.StatRedraws != redraws + 1 || !layer.Dirty) bad.Add($"roads (drawn): after a player's links and a flush the roads layer is {(layer.Dirty ? "dirty" : "clean")} ({Roads.StatRedraws - redraws} invalidations)");
                layer.RegenerateNow();
                CountVerts(layer, surface, centres, out int after, out int nearAfter);
                if (after <= before) bad.Add($"roads (drawn): the roads layer has {after} vertices after {laid.Count} player links, it had {before}");
                if (nearAfter <= nearBefore) bad.Add($"roads (drawn): no geometry was added at the laid tiles ({nearBefore} vertices near them before, {nearAfter} after)");
                Log.Message($"{Tag}player link drawn: {laid.Count} links, layer vertices {before} → {after}, near the tiles {nearBefore} → {nearAfter}");
            }
            finally
            {
                LWDefOf.LW_Medicine = medicine;
                LivingWorldStartup.RefreshSimulationReady();
                for (int i = laid.Count - 1; i >= 0; i--) Roads.RestoreLink(laid[i].a, laid[i].b, null);
                Roads.WorldRenderedOverride = false; // the view is "hidden": the layer is marked at once, so the next rebuild drops the
                // fixture
                Roads.FlushRedraw();
                Roads.WorldRenderedOverride = null;
                Roads.ResetRedrawThrottle();
            }
        }

        // ---- Road contracts ----

        /// <summary>Cases that reached their last assertion (pass or fail): an unwired or skipped case cannot pass (see <see
        /// cref="Controlled"/>).</summary>
        private static int contractCases;
        private const int ContractCaseCount = 13;
        /// <summary>Why the controlled contract cases had no pair of towns to run on (the search's tally); null when they ran.</summary>
        private static string contractsSkip;
        /// <summary>How many searches the LIVINGWORLD_TEST_NOPAIR=1 override cleared (Controlled requires it > 0 when the switch is
        /// set).</summary>
        private static int noPairClears;
        /// <summary>The five Tuning values the contract rigs lower, at the start of the run (Register); compared with the end values by
        /// Controlled.</summary>
        private static (float reserve, int minPay, float payFactor, int goodwill, float fame)? tunStart;
        private static readonly FieldInfo randSeed = typeof(Rand).GetField("seed", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo randIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        /// <summary>Rand's seed and the draws since it was set: equal strings mean nothing drew.</summary>
        private static string RandState() => $"{randSeed.GetValue(null)}/{randIterations.GetValue(null)}";

        private static void Chk(List<string> bad, string id, bool ok, string why)
        {
            if (!ok) bad.Add($"roads (contracts {id}): {why}");
        }

        private static float TreasuryOf(LivingWorldComponent c, Faction f) => c.ExistingStateFor(f)?.treasury ?? 0f;

        private static int PodsOn(Map map) => map == null ? 0 : map.listerThings.ThingsOfDef(ThingDefOf.DropPodIncoming).Count;

        private static int DoneEntries(LivingWorldComponent c, string a, string b) =>
            c.chronicle.entries.Count(e => e.defName == LWRoadContractDefOf.LW_RoadContractDone.defName && e.text != null && e.text.Contains(a) && e.text.Contains(b));

        private static int DeedsWith(LivingWorldComponent c, string text) => c.deeds.Count(d => d.text == text);

        private static List<ChoiceLetter_RoadContract> ContractLetters(int id) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_RoadContract>().Where(l => l.contractId == id).ToList();

        /// <summary>An option's label (the field is protected).</summary>
        private static string OptionText(DiaOption o) => (string)AccessTools.Field(typeof(DiaOption), "text").GetValue(o);

        private static (bool yes, ContractBlock block) Candidate(LivingWorldComponent c, ContractFixture fx, float range = 1000f)
        {
            bool yes = RoadContracts.IsCandidate(c, c.roadState, fx.pair, Neighbourhood.Home, range, Find.TickManager.TicksGame, out ContractBlock block);
            return (yes, block);
        }

        private static List<int> PlanFor(ContractFixture fx)
        {
            var tiles = new List<int>();
            Roads.PlanRoute(fx.payer.Settlement.Tile, fx.other.Settlement.Tile, Tuning.T.roadPlayerMaxEdges, tiles, out RouteReject _);
            return tiles;
        }

        /// <summary>The player's links over the whole route, recorded the way a job's commit records them (only a link made out of nothing
        /// counts).</summary>
        private static void LayRoute(ContractRig rig, List<int> plan, Caravan builder)
        {
            for (int i = 0; i + 1 < plan.Count; i++)
            {
                bool had = Roads.RoadBetween(plan[i], plan[i + 1]) != null;
                LayResult r = rig.Lay(plan[i], plan[i + 1], LWRoadDefOf.DirtRoad, player: true);
                if (r == LayResult.Changed && !had) RoadContracts.Notify_PlayerNewEdge(builder, Roads.EdgeKey(plan[i], plan[i + 1]));
            }
        }

        /// <summary>A bare buildable link from the tile to an off-route neighbour that has no road of its own (a spur), or -1;
        /// one touching the NPC roads would make the spur a bypass.</summary>
        private static int SpurFrom(PlanetLayer surface, int tile, List<int> route)
        {
            var around = new List<PlanetTile>();
            surface.GetTileNeighbors(tile, around);
            foreach (PlanetTile n in around)
                if (!route.Contains(n.tileId) && Roads.Buildable(surface, tile, n.tileId) && Roads.RoadBetween(tile, n.tileId) == null && !HasRoad(surface, n.tileId)) return n.tileId;
            return -1;
        }

        private static bool HasRoad(PlanetLayer surface, int tile)
        {
            var around = new List<PlanetTile>();
            surface.GetTileNeighbors(tile, around);
            foreach (PlanetTile n in around)
                if (Roads.RoadBetween(tile, n.tileId) != null) return true;
            return false;
        }

        /// <summary>A spur for a case — the one beside <paramref name="preferred"/> if it has one, else beside any other tile of the route
        /// (a spur is never needed to join the towns) — false when the route has none anywhere.</summary>
        private static bool SpurAlong(PlanetLayer surface, int preferred, List<int> route, out int from, out int to)
        {
            from = preferred;
            to = SpurFrom(surface, preferred, route);
            if (to >= 0) return true;
            foreach (int tile in route)
            {
                to = SpurFrom(surface, tile, route);
                if (to < 0) continue;
                from = tile;
                return true;
            }
            return false;
        }

        /// <summary>The index of a route link with no road that the towns cannot do without once every other link is laid, -1 if there is
        /// none (lays the whole route as a trial, then puts it back).</summary>
        private static int NecessaryGapLink(ContractRig rig, List<int> plan)
        {
            var gaps = new List<int>();
            for (int i = 0; i + 1 < plan.Count; i++)
                if (Roads.RoadBetween(plan[i], plan[i + 1]) == null) gaps.Add(i);
            foreach (int i in gaps) rig.Lay(plan[i], plan[i + 1], LWRoadDefOf.DirtRoad, player: false);
            int found = -1;
            foreach (int i in gaps)
                if (!Roads.Joined(plan[0], plan[plan.Count - 1], new HashSet<long> { Roads.EdgeKey(plan[i], plan[i + 1]) }))
                {
                    found = i;
                    break;
                }
            rig.RestoreLinks();
            return found;
        }

        private static bool GoodwillFits(Faction f, Faction player) =>
            f.RelationWith(player, allowNull: true) != null && f.CanChangeGoodwillFor(player, Tuning.T.roadContractGoodwill);

        internal sealed class ContractFixture
        {
            public CompSettlementLife payer, other;
            public long pair;
            public List<int> tiles;
        }

        /// <summary>Two live towns, first passing pair (pair-key order): friendly to colony/each other, not held, gift
        /// fits, no route record, unjoined, 3-30-link route, ≥2 gaps; <paramref name="sameFaction"/> wants one faction's towns. </summary>
        internal static ContractFixture FindContractPair(LivingWorldComponent comp, bool distinctFactions, HashSet<int> avoidTiles, bool sameFaction = false)
        {
            lastFound = lastPlannerFault = false;
            RoadState st = comp.roadState;
            LivingWorldTuningDef t = Tuning.T;
            Faction player = Faction.OfPlayer;
            List<CompSettlementLife> towns = comp.activeSettlements.Where(s => s.Active && !s.Settlement.Destroyed).OrderBy(s => s.Settlement.ID).ToList();
            // Test switch (LIVINGWORLD_TEST_NOPAIR=1): the search sees no eligible pair at all; Controlled requires
            // the override to have fired.
            bool forced = false;
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOPAIR") == "1") { towns.Clear(); forced = true; noPairClears++; }
            var pairs = new List<(long key, CompSettlementLife a, CompSettlementLife b)>();
            for (int i = 0; i < towns.Count; i++)
                for (int j = i + 1; j < towns.Count; j++)
                    pairs.Add((Roads.PairKey(towns[i].Settlement.ID, towns[j].Settlement.ID), towns[i], towns[j]));
            pairs.Sort((x, y) => x.key.CompareTo(y.key));
            var plan = new List<int>();
            int searches = 0;
            bool searchFault = false; // the search itself gave up (no plan, budget run out): the world's pairs were not all judged
            var why = new SortedDictionary<string, int>();
            bool Reject(string reason)
            {
                why.TryGetValue(reason, out int n);
                why[reason] = n + 1;
                return true;
            }
            foreach ((long key, CompSettlementLife a, CompSettlementLife b) in pairs)
            {
                Faction fa = a.Settlement.Faction, fb = b.Settlement.Faction;
                if ((distinctFactions && fa == fb) || (sameFaction && fa != fb)) { Reject("factions"); continue; }
                if (Roads.Hostile(comp, fa, fb) || Roads.Hostile(comp, fa, player) || Roads.Hostile(comp, fb, player)) { Reject("hostile"); continue; }
                if (Tributaries.HeldFor(a.Settlement) != null || Tributaries.HeldFor(b.Settlement) != null) { Reject("held"); continue; }
                if (!GoodwillFits(fa, player) || !GoodwillFits(fb, player))
                {
                    foreach (Faction f in new[] { fa, fb })
                        if (!GoodwillFits(f, player)) Reject($"{f.Name}'s goodwill cannot be changed");
                    continue;
                }
                if (st.RouteFor(key) != null) { Reject("route record"); continue; }
                if (Find.WorldGrid.ApproxDistanceInTiles(a.Settlement.Tile, b.Settlement.Tile) > t.roadPlayerMaxEdges * 1.25f) { Reject("far"); continue; }
                CompSettlementLife payer = TreasuryOf(comp, fa) >= TreasuryOf(comp, fb) ? a : b, other = payer == a ? b : a;
                if (searches++ >= 60) { Reject("search budget"); searchFault = true; break; }
                if (!Roads.PlanRoute(payer.Settlement.Tile, other.Settlement.Tile, t.roadPlayerMaxEdges, plan, out RouteReject reject))
                {
                    // A found-then-rejected route is the world's reason; Invalid/SameTile cannot happen to a live pair (the search's
                    // fault); Unreachable is ambiguous — the planner's own query is re-run to tell them apart.
                    bool ownFault = RouteRejectIsFault(reject, payer.Settlement.Tile, other.Settlement.Tile);
                    Reject(ownFault && reject == RouteReject.Unreachable ? "no plan (Unreachable, malformed path)" : ownFault ? "no plan" : $"no plan ({reject})");
                    if (ownFault) searchFault = lastPlannerFault = true;
                    continue;
                }
                if (plan.Count - 1 < 3 || plan.Count - 1 > t.roadPlayerMaxEdges) { Reject("plan length"); continue; }
                if (Roads.Joined(plan[0], plan[plan.Count - 1], null)) { Reject("joined"); continue; }
                bool avoided = false, ledger = false;
                int gaps = 0;
                for (int i = 0; i < plan.Count; i++)
                {
                    if (avoidTiles != null && avoidTiles.Contains(plan[i])) avoided = true;
                    if (i + 1 < plan.Count && st.Edge(Roads.EdgeKey(plan[i], plan[i + 1])) != null) ledger = true;
                    if (i + 1 < plan.Count && Roads.RoadBetween(plan[i], plan[i + 1]) == null) gaps++;
                }
                if (avoided) { Reject("tiles in use"); continue; }
                if (ledger) { Reject("ledger links"); continue; }
                if (gaps < 2) { Reject("fewer than two gaps"); continue; } // R-T2 lays one link as a dirt path and prices the rest: it
                // needs a gap on each side of that
                fixtureWhy = "";
                lastFound = true;
                lastNoEligiblePair = false;
                return new ContractFixture { payer = payer, other = other, pair = key, tiles = new List<int>(plan) };
            }
            fixtureWhy = forced ? "0 pairs: the LIVINGWORLD_TEST_NOPAIR=1 switch cleared the towns"
                : $"{pairs.Count} pairs, rejected: " + string.Join(", ", why.Select(kv => $"{kv.Key} {kv.Value}"));
            lastNoEligiblePair = !searchFault;
            return null;
        }

        /// <summary>Why the last <see cref="FindContractPair"/> found nothing (the pairs turned down, by reason).</summary>
        private static string fixtureWhy = "";

        /// <summary>True iff the last <see cref="FindContractPair"/> returned a pair (a skip that is taken while it is true dropped a pair
        /// that was found).</summary>
        private static bool lastFound;

        /// <summary>True iff the last <see cref="FindContractPair"/> returned null because the world has no eligible pair (every rejection
        /// in fixtureWhy's tally is a world's reason) and not because its own search gave up.</summary>
        private static bool lastNoEligiblePair;

        /// <summary>The last <see cref="FindContractPair"/> returned null for a reason that is the code's fault; the world truly has no
        /// eligible pair exactly when this is false.</summary>
        private static bool PairMissingIsFault => !lastNoEligiblePair;

        /// <summary>The last <see cref="FindContractPair"/> met a live pair the planner itself failed on (a used-up search budget alone is not that).</summary>
        private static bool lastPlannerFault;

        /// <summary>Two factions and the colony at peace for a case, by fields only (nothing is announced); <see cref="Dispose"/> puts the standings back. Not for a
        /// case that spans a reload: it holds the relation objects.</summary>
        private sealed class MadePeace : IDisposable
        {
            private readonly List<(FactionRelation rel, FactionRelationKind kind, int goodwill)> was = new List<(FactionRelation, FactionRelationKind, int)>();

            public MadePeace(Faction a, Faction b)
            {
                Faction player = Faction.OfPlayer;
                foreach (FactionRelation rel in new[] { a.RelationWith(b), b.RelationWith(a), a.RelationWith(player), player.RelationWith(a), b.RelationWith(player), player.RelationWith(b) })
                {
                    was.Add((rel, rel.kind, rel.baseGoodwill));
                    rel.kind = FactionRelationKind.Neutral;
                    rel.baseGoodwill = 0;
                }
            }

            public void Dispose()
            {
                foreach ((FactionRelation rel, FactionRelationKind kind, int goodwill) in was) (rel.kind, rel.baseGoodwill) = (kind, goodwill);
                was.Clear();
            }
        }

        /// <summary>How many made peaces <see cref="FindOrMakePair"/> tries, nearest factions first.</summary>
        private const int PeaceTries = 6;

        /// <summary>Faction pairs with towns near enough for a contract that only bad blood keeps from one (between them or with the colony, no war under way), nearest first.</summary>
        private static List<(Faction a, Faction b)> PeaceablePairs(LivingWorldComponent comp)
        {
            Faction player = Faction.OfPlayer;
            Map home = Neighbourhood.Home;
            bool Related(Faction x, Faction y) => x.RelationWith(y, allowNull: true) != null && y.RelationWith(x, allowNull: true) != null;
            // Pawns of theirs on the colony's map would have to be told of the peace.
            bool Fits(Faction f) => f != null && !f.IsPlayer && !f.defeated && !f.def.permanentEnemy && FactionState.IsSimulated(f) && !Tributaries.WasClient(f) && Related(f, player)
                && GoodwillFits(f, player) && Diplomacy.ActiveWar(comp, f, player) == null && (home == null || home.mapPawns.SpawnedPawnsInFaction(f).Count == 0);
            List<IGrouping<Faction, CompSettlementLife>> byFaction = comp.activeSettlements.Where(s => s.Active && !s.Settlement.Destroyed).GroupBy(s => s.Settlement.Faction)
                .Where(g => Fits(g.Key)).OrderBy(g => g.Key.loadID).ToList();
            var found = new List<(float dist, Faction a, Faction b)>();
            for (int i = 0; i < byFaction.Count; i++)
                for (int j = i + 1; j < byFaction.Count; j++)
                {
                    Faction a = byFaction[i].Key, b = byFaction[j].Key;
                    if (!Related(a, b) || Diplomacy.ActiveWar(comp, a, b) != null) continue;
                    if (!Roads.Hostile(comp, a, b) && !Roads.Hostile(comp, a, player) && !Roads.Hostile(comp, b, player)) continue;
                    float dist = byFaction[i].Min(x => byFaction[j].Min(y => Find.WorldGrid.ApproxDistanceInTiles(x.Settlement.Tile, y.Settlement.Tile)));
                    if (dist <= Tuning.T.roadPlayerMaxEdges * 1.25f) found.Add((dist, a, b));
                }
            return found.OrderBy(x => x.dist).Select(x => (x.a, x.b)).ToList();
        }

        /// <summary>A pair of two factions' towns for a case that runs at one go: the world's own, else one that a made peace allows (<paramref name="peace"/>, for the caller
        /// to dispose after its rig; null when none was needed). Null when even that finds none.</summary>
        private static ContractFixture FindOrMakePair(LivingWorldComponent comp, out MadePeace peace)
        {
            peace = null;
            ContractFixture fx = FindContractPair(comp, distinctFactions: true, avoidTiles: null);
            if (fx != null || PairMissingIsFault || Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOPAIR") == "1") return fx;
            string why = fixtureWhy;
            int tried = 0;
            foreach ((Faction a, Faction b) in PeaceablePairs(comp).Take(PeaceTries))
            {
                tried++;
                var made = new MadePeace(a, b);
                try { fx = FindContractPair(comp, distinctFactions: true, avoidTiles: null); }
                finally { if (fx == null) made.Dispose(); }
                if (fx != null)
                {
                    Log.Message($"{Tag}contract fixture: no pair in this world ({why}); {a.Name} and {b.Name} are at peace with each other and the colony for the case");
                    peace = made;
                    return fx;
                }
                if (lastPlannerFault) return null; // the planner's own failure stays a problem
            }
            fixtureWhy = $"{why}; {tried} made peaces gave none";
            lastNoEligiblePair = true;
            return null;
        }

        /// <summary>Contract-case changes, put back: holds ids, not references (live cases keep them across the reload); traffic,
        /// backoff, skip list, next offer, statics, Tuning saved; rig also contracts, treasuries, relations, fame, towns. </summary>
        internal sealed class ContractRig : IDisposable
        {
            private readonly long pair;
            private readonly int payerFaction, otherFaction, payerTown, otherTown;
            private readonly bool controlled, hadTraffic, hadBackoff, noColony;
            private readonly float traffic, reserve, payFactor, fame;
            private readonly int backoff, next, minPay, perFaction, worldwide, goodwill;
            private readonly Dictionary<long, int> skip;
            private readonly float? range;
            private readonly long? only;
            private readonly List<RoadContract> contracts;
            private readonly List<int> joined;
            private readonly Dictionary<int, float> treasuries = new Dictionary<int, float>();
            private readonly Dictionary<int, float> fames = new Dictionary<int, float>();
            private readonly Dictionary<int, (FactionRelationKind kindTo, int goodwillTo, FactionRelationKind kindFrom, int goodwillFrom)> relations =
                new Dictionary<int, (FactionRelationKind, int, FactionRelationKind, int)>();
            private readonly List<(int a, int b, RoadDef was)> links = new List<(int, int, RoadDef)>();
            private readonly List<int> routes = new List<int>();

            public ContractRig(ContractFixture fx, bool controlled)
            {
                RoadState st = Roads.State;
                LivingWorldTuningDef t = Tuning.T;
                this.controlled = controlled;
                pair = fx.pair;
                payerTown = fx.payer.Settlement.ID;
                otherTown = fx.other.Settlement.ID;
                payerFaction = fx.payer.Settlement.Faction.loadID;
                otherFaction = fx.other.Settlement.Faction.loadID;
                hadTraffic = st.traffic.TryGetValue(pair, out traffic);
                hadBackoff = st.backoff.TryGetValue(pair, out backoff);
                skip = new Dictionary<long, int>(st.contractSkip);
                next = st.nextContractTick;
                range = RoadContracts.TestRange;
                only = RoadContracts.TestOnlyPair;
                noColony = Tributaries.TestNoColony;
                reserve = t.roadContractReserve;
                minPay = t.roadContractMinPay;
                payFactor = t.roadContractPayFactor;
                goodwill = t.roadContractGoodwill;
                fame = t.roadContractFame;
                perFaction = t.roadOpenPerFaction;
                worldwide = t.roadOpenWorldwide;
                if (!controlled) return;
                Faction player = Faction.OfPlayer;
                contracts = new List<RoadContract>(st.contracts);
                joined = new List<int>(st.joinedTowns);
                fames[payerTown] = fx.payer.fame;
                fames[otherTown] = fx.other.fame;
                foreach (Faction f in new[] { fx.payer.Settlement.Faction, fx.other.Settlement.Faction })
                {
                    if (relations.ContainsKey(f.loadID)) continue;
                    FactionRelation toPlayer = f.RelationWith(player), fromPlayer = player.RelationWith(f);
                    relations[f.loadID] = (toPlayer.kind, toPlayer.baseGoodwill, fromPlayer.kind, fromPlayer.baseGoodwill);
                }
            }

            /// <summary>Saves the faction's treasury the first time, then sets it.</summary>
            public void SetTreasury(Faction f, float v)
            {
                FactionState fs = LivingWorldComponent.Instance.StateFor(f);
                if (!treasuries.ContainsKey(f.loadID)) treasuries[f.loadID] = fs.treasury;
                fs.treasury = v;
            }

            public void RestoreTreasuries()
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                foreach (KeyValuePair<int, float> kv in treasuries)
                    if (comp.ExistingStateFor(comp.FactionById(kv.Key)) is FactionState fs) fs.treasury = kv.Value;
                treasuries.Clear();
            }

            /// <summary>Both factions neutral at zero towards the colony, field by field (no relation notification), so a gift cannot
            /// cross a threshold; put back by <see cref="Dispose"/></summary>
            public void Neutral()
            {
                Faction player = Faction.OfPlayer;
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                foreach (int id in relations.Keys)
                {
                    Faction f = comp.FactionById(id);
                    if (f == null) continue;
                    foreach (FactionRelation rel in new[] { f.RelationWith(player), player.RelationWith(f) })
                    {
                        rel.kind = FactionRelationKind.Neutral;
                        rel.baseGoodwill = 0;
                    }
                }
            }

            /// <summary>The pair is busy and the NPC planner would not build it (a backoff of ten days).</summary>
            public void Block()
            {
                RoadState st = Roads.State;
                st.traffic.TryGetValue(pair, out float v);
                st.traffic[pair] = Math.Max(2f * Tuning.T.roadTrafficThreshold, v);
                st.backoff[pair] = Find.TickManager.TicksGame + 10 * GenDate.TicksPerDay;
            }

            /// <summary>Lays the link, remembering what it was.</summary>
            public LayResult Lay(int a, int b, RoadDef def, bool player)
            {
                links.Add((a, b, Roads.RoadBetween(a, b)));
                return Roads.LaySegment(a, b, def, -1, player);
            }

            /// <summary>Remembers the link as it is (for links a job or a route lays).</summary>
            public void Record(int a, int b) => links.Add((a, b, Roads.RoadBetween(a, b)));

            /// <summary>Newest first: the oldest record holds the original.</summary>
            public void RestoreLinks()
            {
                for (int i = links.Count - 1; i >= 0; i--) Roads.RestoreLink(links[i].a, links[i].b, links[i].was);
                links.Clear();
            }

            public void RestoreTuning()
            {
                LivingWorldTuningDef t = Tuning.T;
                t.roadContractReserve = reserve;
                t.roadContractMinPay = minPay;
                t.roadContractPayFactor = payFactor;
                t.roadContractGoodwill = goodwill;
                t.roadContractFame = fame;
                t.roadOpenPerFaction = perFaction;
                t.roadOpenWorldwide = worldwide;
            }

            /// <summary>An NPC route the case made: dropped on disposal.</summary>
            public void Track(RoadRoute r) => routes.Add(r.id);

            public void Dispose()
            {
                RoadState st = Roads.State;
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                Faction player = Faction.OfPlayer;
                if (st != null)
                {
                    foreach (RoadContract k in st.contracts.ToList())
                        if (k.Open && k.PairKey == pair) RoadContracts.Decline(k.id);
                    List<int> ids = st.contracts.Where(k => k.PairKey == pair).Select(k => k.id).ToList();
                    foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                        if (l is ChoiceLetter_RoadContract rc && ids.Contains(rc.contractId)) Find.LetterStack.RemoveLetter(l);
                    foreach (int id in routes)
                        if (st.Route(id) is RoadRoute r) st.Drop(r);
                }
                RestoreLinks();
                if (st != null)
                {
                    if (hadTraffic) st.traffic[pair] = traffic;
                    else st.traffic.Remove(pair);
                    if (hadBackoff) st.backoff[pair] = backoff;
                    else st.backoff.Remove(pair);
                    st.contractSkip.Clear();
                    foreach (KeyValuePair<long, int> kv in skip) st.contractSkip[kv.Key] = kv.Value;
                    st.nextContractTick = next;
                }
                RoadContracts.TestRange = range;
                RoadContracts.TestOnlyPair = only;
                Tributaries.TestNoColony = noColony;
                RestoreTuning();
                RestoreTreasuries();
                if (!controlled || st == null) return;
                st.contracts.Clear();
                st.contracts.AddRange(contracts);
                st.joinedTowns.Clear();
                st.joinedTowns.AddRange(joined);
                foreach (KeyValuePair<int, float> kv in fames)
                    if (LivingWorldComponent.WorldObjectById(kv.Key) is Settlement s && s.GetComponent<CompSettlementLife>() is CompSettlementLife life) life.fame = kv.Value;
                foreach (KeyValuePair<int, (FactionRelationKind kindTo, int goodwillTo, FactionRelationKind kindFrom, int goodwillFrom)> kv in relations)
                {
                    Faction f = comp.FactionById(kv.Key);
                    if (f == null) continue;
                    FactionRelation toPlayer = f.RelationWith(player), fromPlayer = player.RelationWith(f);
                    toPlayer.kind = kv.Value.kindTo;
                    toPlayer.baseGoodwill = kv.Value.goodwillTo;
                    fromPlayer.kind = kv.Value.kindFrom;
                    fromPlayer.baseGoodwill = kv.Value.goodwillFrom;
                }
            }
        }

        /// <summary>A controlled case's start: a rig, no contracts, the offer step quiet (unless the case tests offering), the pair the
        /// only candidate, payer 5000 and the other town's faction 100, the pair blocked.</summary>
        private static ContractRig ContractSetup(LivingWorldComponent c, ContractFixture fx, bool offering = false)
        {
            RoadState st = c.roadState;
            var rig = new ContractRig(fx, controlled: true);
            st.contracts.Clear();
            if (!offering) st.nextContractTick = Find.TickManager.TicksGame + 1000 * GenDate.TicksPerDay;
            RoadContracts.TestRange = 1000f;
            RoadContracts.TestOnlyPair = fx.pair;
            rig.SetTreasury(fx.payer.Settlement.Faction, 5000f);
            if (fx.other.Settlement.Faction != fx.payer.Settlement.Faction) rig.SetTreasury(fx.other.Settlement.Faction, 100f);
            rig.Block();
            rig.Neutral();
            return rig;
        }

        private static void ContractCase(List<string> bad, string name, Action test) => Guard(bad, "contracts " + name, test);

        /// <summary>Road contracts, the controlled cases (including R-T3e, two colony homes): each runs in its own rig and puts back what it
        /// touched.</summary>
        private static void Contracts(List<string> bad, LivingWorldComponent c)
        {
            if (AutoTest.Plan != "normal" || !RoadContracts.Active)
            {
                if (AutoTest.Plan == "normal") bad.Add("roads R-T3e needs active contracts");
                Log.Message($"{Tag}contract cases not run (plan {AutoTest.Plan}, contracts {(RoadContracts.Active ? "on" : "off")})");
                return;
            }
            ContractFixture fx = FindOrMakePair(c, out MadePeace peace);
            using MadePeace made = peace;
            if (fx == null && PairMissingIsFault) bad.Add($"roads (contracts): no pair of towns of two factions for the contract cases (the seed world has towns): {fixtureWhy}");
            else if (fx == null)
            {
                // NOPAIR deliberately removes the fixture to exercise the skip machinery.
                if (Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOPAIR") != "1") bad.Add($"roads R-T3e needs a contract pair: {fixtureWhy}");
                contractsSkip = fixtureWhy;
                Log.Message($"{Tag}contract cases: SKIP no eligible pair: {fixtureWhy}");
            }
            else
            {
                Log.Message($"{Tag}contract fixture: {fx.payer.Settlement.Label} pays {fx.other.Settlement.Label}, {fx.tiles.Count - 1} links");
                RoadContracts.StatMaxAttempts = 0;
                ContractCase(bad, "R-T1", () => ContractCandidates(bad, c, fx));
                ContractCase(bad, "R-T2", () => ContractOffer(bad, c, fx));
                ContractCase(bad, "R-T3", () => ContractCompletion(bad, c, fx));
                ContractCase(bad, "R-T3e", () => ContractPod(bad, c, fx));
                ContractCase(bad, "R-T4", () => ContractJoinedByOthers(bad, c, fx));
                ContractCase(bad, "R-T5", () => ContractVoids(bad, c, fx));
                ContractCase(bad, "R-T6", () => ContractLapseAndOff(bad, c, fx));
                ContractCase(bad, "R-T9", () => ContractLines(bad, c, fx));
                ContractCase(bad, "R-T12", () => ContractDepartureMessages(bad, c, fx));
                if (RoadContracts.StatMaxAttempts > Tuning.T.roadContractPlanAttempts)
                    bad.Add($"roads (contracts): one offer search made {RoadContracts.StatMaxAttempts} path searches (budget {Tuning.T.roadContractPlanAttempts})");
            }
            ContractCase(bad, "R-T10", () => ContractLoads(bad));
        }

        // R-T1

        private static void ContractCandidates(List<string> bad, LivingWorldComponent c, ContractFixture fx)
        {
            const string id = "R-T1";
            RoadState st = c.roadState;
            LivingWorldTuningDef t = Tuning.T;
            Map home = Neighbourhood.Home;
            int now = Find.TickManager.TicksGame;
            Faction fp = fx.payer.Settlement.Faction, fo = fx.other.Settlement.Faction;
            using (ContractRig rig = ContractSetup(c, fx))
            {
                string rand = RandState();
                // A control before each gate: blocked (a backoff), so the pair is a candidate, then one gate closes.
                void Control(string gate)
                {
                    rig.Block();
                    var control = Candidate(c, fx);
                    Chk(bad, id, control.yes, $"the control before '{gate}' is not a candidate");
                }
                var r = Candidate(c, fx);
                Chk(bad, id, r.yes && r.block == ContractBlock.Plan, $"a pair in backoff is {(r.yes ? r.block.ToString() : "not a candidate")}, not a Plan block");
                // The planner would build it: no backoff, no cap, a treasury to spare.
                st.backoff.Remove(fx.pair);
                t.roadOpenPerFaction = 99;
                t.roadOpenWorldwide = 999;
                r = Candidate(c, fx);
                Chk(bad, id, !r.yes, "a pair the NPC planner would build is a candidate");
                // Poor: both treasuries under the reserve.
                rig.SetTreasury(fp, 100f);
                rig.SetTreasury(fo, 100f);
                r = Candidate(c, fx);
                Chk(bad, id, r.yes && r.block == ContractBlock.Treasury, $"two poor towns give {(r.yes ? r.block.ToString() : "no candidate")}, not a Treasury block");
                // Caps full world-wide.
                t.roadOpenWorldwide = 0;
                r = Candidate(c, fx);
                Chk(bad, id, r.yes && r.block == ContractBlock.Cap, $"a full world cap gives {(r.yes ? r.block.ToString() : "no candidate")}, not a Cap block");
                t.roadOpenWorldwide = 999;
                rig.SetTreasury(fp, 5000f);
                if (fo != fp) rig.SetTreasury(fo, 100f);
                // An old route record on the pair (a record that is being built is not a candidate: the NPC is on it).
                RoadRoute route = Roads.CreateRoute(c, st, fx.payer, fx.other, fx.tiles);
                rig.Track(route);
                route.state = RouteState.Finished;
                r = Candidate(c, fx);
                Chk(bad, id, r.yes && r.block == ContractBlock.Record, $"a finished route record gives {(r.yes ? r.block.ToString() : "no candidate")}, not a Record block");
                route.state = RouteState.Open;
                Chk(bad, id, !Candidate(c, fx).yes, "a pair the NPC is building is a candidate");
                st.Drop(route);
                Control("traffic");
                st.traffic[fx.pair] = t.roadTrafficThreshold - 1f;
                Chk(bad, id, !Candidate(c, fx).yes, "a pair under the traffic threshold is a candidate");
                Control("skip list");
                st.contractSkip[fx.pair] = now + GenDate.TicksPerDay;
                Chk(bad, id, !Candidate(c, fx).yes, "a pair on the skip list is a candidate");
                st.contractSkip.Remove(fx.pair);
                // A town held by the colony (a record is enough for the lookup).
                Control("held town");
                var held = new TributaryRecord { id = -78, settlementId = fx.other.Settlement.ID, state = TributaryState.Held };
                c.tributaries.Add(held);
                try
                {
                    Chk(bad, id, !Candidate(c, fx).yes, "a pair with a town held by the colony is a candidate");
                }
                finally
                {
                    c.tributaries.Remove(held);
                }
                // Joined already by road (any road counts).
                Control("joined");
                for (int i = 0; i + 1 < fx.tiles.Count; i++) rig.Lay(fx.tiles[i], fx.tiles[i + 1], LWRoadDefOf.DirtRoad, player: false);
                Chk(bad, id, !Candidate(c, fx).yes, "a pair joined by road is a candidate");
                rig.RestoreLinks();
                // Out of range: the explicit radius, not the stretched one.
                Control("range");
                float far = Math.Max(Find.WorldGrid.ApproxDistanceInTiles(home.Tile, fx.payer.Settlement.Tile), Find.WorldGrid.ApproxDistanceInTiles(home.Tile, fx.other.Settlement.Tile));
                Chk(bad, id, !Candidate(c, fx, 0.5f * far).yes, "a pair out of the colony's range is a candidate");
                // Another pair only.
                Control("test pair");
                RoadContracts.TestOnlyPair = fx.pair ^ 1L;
                Chk(bad, id, !Candidate(c, fx).yes, "a pair other than the test pair is a candidate");
                RoadContracts.TestOnlyPair = fx.pair;
                Chk(bad, id, RandState() == rand, "IsCandidate drew from Rand");
            }
            contractCases++;
        }

        // R-T2

        private static void ContractOffer(List<string> bad, LivingWorldComponent c, ContractFixture fx)
        {
            const string id = "R-T2";
            RoadState st = c.roadState;
            LivingWorldTuningDef t = Tuning.T;
            int now = Find.TickManager.TicksGame;
            Faction fp = fx.payer.Settlement.Faction;
            using (ContractRig rig = ContractSetup(c, fx, offering: true))
            {
                // One link of the route as a dirt path (below both payer roads) that the replanned route still follows: it has a road, so
                // it is not paid for.
                int gapsBefore = 0, dirtLink = -1;
                for (int i = 0; i + 1 < fx.tiles.Count; i++)
                    if (Roads.RoadBetween(fx.tiles[i], fx.tiles[i + 1]) == null) gapsBefore++;
                var plan = new List<int>();
                for (int i = 0; gapsBefore >= 2 && dirtLink < 0 && i + 1 < fx.tiles.Count; i++)
                {
                    int a = fx.tiles[i], b = fx.tiles[i + 1];
                    if (Roads.RoadBetween(a, b) != null || rig.Lay(a, b, LWRoadDefOf.DirtPath, player: false) != LayResult.Changed) continue;
                    plan = PlanFor(fx);
                    bool on = false;
                    for (int j = 0; j + 1 < plan.Count; j++)
                        if (Roads.EdgeKey(plan[j], plan[j + 1]) == Roads.EdgeKey(a, b)) on = true;
                    if (on) dirtLink = i;
                    else rig.RestoreLinks();
                }
                if (dirtLink < 0)
                {
                    // Without it the independent price below uses the same formula as the code, and the mutation passes unseen.
                    bad.Add($"roads (contracts R-T2): no link of the {gapsBefore}-gap route could be laid as a dirt path and stay on the replanned route, the price case cannot tell a gap from an upgrade");
                    return;
                }
                int offered0 = RoadContracts.StatOffered;
                RoadContract k = RoadContracts.TryOffer(c, now, force: true);
                if (k == null)
                {
                    bad.Add("roads (contracts R-T2): no offer for the fixture pair");
                    return;
                }
                Chk(bad, id, st.contracts.Count(x => x.Open) == 1 && RoadContracts.OpenContract() == k && k.PairKey == fx.pair, "there is not exactly one open contract, on the pair");
                Chk(bad, id, RoadContracts.StatOffered == offered0 + 1, "the offer was not counted");
                Chk(bad, id, k.payerTownId == fx.payer.Settlement.ID, "the payer is not the richer faction's town");
                RoadDef def = KnowHow.Effective(fp) <= TechLevel.Neolithic ? LWRoadDefOf.DirtRoad : LWRoadDefOf.StoneRoad;
                Chk(bad, id, k.def == def.defName, $"the road is {k.def}, the payer's tech gives {def.defName}");
                // The price: the links with no road, recomputed from a fresh plan from the payer.
                var again = PlanFor(fx);
                float sum = 0f;
                int gaps = 0;
                for (int j = 0; j + 1 < again.Count; j++)
                {
                    if (Roads.RoadBetween(again[j], again[j + 1]) != null) continue;
                    sum += Roads.NpcCost(def, again[j], again[j + 1]);
                    gaps++;
                }
                int expected = Math.Max(t.roadContractMinPay, Mathf.RoundToInt(t.roadContractPayFactor * sum / 10f) * 10);
                Chk(bad, id, k.amount == expected && k.gapEdges == gaps, $"the offer is {k.amount} for {k.gapEdges} links, the links with no road cost {expected} for {gaps}");
                if (dirtLink >= 0) Chk(bad, id, k.gapEdges < again.Count - 1, "the link that already has a (dirt path) road was priced");
                // The letter.
                List<ChoiceLetter_RoadContract> letters = ContractLetters(k.id);
                Chk(bad, id, letters.Count == 1, $"{letters.Count} offer letters on the stack");
                if (letters.Count == 1)
                {
                    List<DiaOption> choices = letters[0].Choices.ToList();
                    Chk(bad, id, choices.Count == 3 && OptionText(choices[0]) == "LW_RoadContract_Agree".Translate().Resolve() && OptionText(choices[1]) == "LW_RoadContract_Decline".Translate().Resolve(),
                        "the offer's choices are not Agree, Decline and Postpone");
                    Chk(bad, id, st.nextContractTick == now + t.roadContractIntervalDays * GenDate.TicksPerDay, "the next offer is not an interval away");
                    Chk(bad, id, RoadContracts.TryOffer(c, now, force: false) == null, "a second offer came the same tick");
                    // Decline, through the letter's own button.
                    if (choices.Count == 3) choices[1].action();
                    Chk(bad, id, k.phase == RoadContractPhase.Declined, $"a declined offer is {k.phase}");
                    Chk(bad, id, ContractLetters(k.id).Count == 0, "the declined offer's letter is still on the stack");
                    Chk(bad, id, st.contractSkip.TryGetValue(fx.pair, out int until) && until == now + t.roadContractSkipDays * GenDate.TicksPerDay, "a declined pair is not left alone for the skip days");
                    Chk(bad, id, RoadContracts.ById(k.id) is RoadContract found && !found.Open, "the declined contract is open or gone");
                    Chk(bad, id, letters[0].Choices.Count() == 1, "a stale letter of an ended contract offers more than Close");
                }
                // Affordability: the payer keeps its reserve after paying. The least price is lowered so the cheap gate in
                // front of the price gate does not decide; the rig puts it back.
                t.roadContractMinPay = 10;
                st.contracts.Clear();
                st.contractSkip.Remove(fx.pair);
                rig.SetTreasury(fp, 5000f);
                RoadContract probe = RoadContracts.TryOffer(c, now, force: true);
                if (probe == null)
                {
                    bad.Add("roads (contracts R-T2): no offer with the least price lowered");
                    return;
                }
                int amount = probe.amount;
                RoadContracts.Decline(probe.id);
                st.contracts.Clear();
                st.contractSkip.Remove(fx.pair);
                rig.SetTreasury(fp, amount + t.roadContractReserve - 1f);
                Chk(bad, id, RoadContracts.TryOffer(c, now, force: true) == null, "an offer came with the payer one silver short of the reserve");
                Chk(bad, id, st.contractSkip.TryGetValue(fx.pair, out int poorUntil) && poorUntil == now + t.roadContractPoorSkipDays * GenDate.TicksPerDay, "an unaffordable pair is not skipped for the poor days");
                st.contractSkip.Remove(fx.pair);
                rig.SetTreasury(fp, amount + t.roadContractReserve);
                RoadContract exact = RoadContracts.TryOffer(c, now, force: true);
                Chk(bad, id, exact != null, "no offer with the payer exactly at the reserve after paying");
                if (exact != null) RoadContracts.Decline(exact.id);
                // Too poor for even the least offer: counted, no search, no skip.
                st.contractSkip.Remove(fx.pair);
                RoadContracts.StatMaxAttempts = 0;
                int poor0 = RoadContracts.StatPoor;
                rig.SetTreasury(fp, t.roadContractMinPay + t.roadContractReserve - 1f);
                Chk(bad, id, RoadContracts.TryOffer(c, now, force: true) == null, "an offer came from a payer that cannot afford the least offer");
                Chk(bad, id, RoadContracts.StatPoor == poor0 + 1 && !st.contractSkip.ContainsKey(fx.pair) && RoadContracts.StatMaxAttempts == 0,
                    "a payer too poor for the least offer was not counted, or was skipped, or cost a path search");
                // Grace: the first search after a new game (or an old save) only sets it.
                st.contracts.Clear();
                st.nextContractTick = FactionState.Never;
                int candidates0 = RoadContracts.StatCandidates;
                Chk(bad, id, RoadContracts.TryOffer(c, now, force: false) == null && st.nextContractTick == now + t.roadCheckDays * GenDate.TicksPerDay && RoadContracts.StatCandidates == candidates0,
                    "the first search did not only set the grace");
                // Due, but still in the colony's first days: no search, and the offer stays due.
                st.nextContractTick = 0;
                Chk(bad, id, RoadContracts.TryOffer(c, Neighbourhood.FirstDays * GenDate.TicksPerDay - 1, force: false) == null && st.nextContractTick == 0 && RoadContracts.StatCandidates == candidates0,
                    "a road contract was looked for in the colony's first days");
            }
            GraceCases(bad, id, t);
            contractCases++;
        }

        /// <summary>What is wrong with the date of the next offer in a live run, or null. A date that has passed is no fault by itself: in a run
        /// whose save comes after the grace, the offer is due and stays unsearched until the colony's first days are over.</summary>
        private static string GraceProblem(int next, int now, int start, int offered, int candidates)
        {
            if (next == FactionState.Never) return "the next offer was never set: no daily check ran";
            int first = start + Tuning.T.roadCheckDays * GenDate.TicksPerDay;
            string state = $"(next offer {next - now} ticks away, offered {offered}, candidates {candidates})";
            if (now < first || Neighbourhood.InFirstDays(now))
            {
                if (offered != 0 || candidates != 0) return $"an offer was looked for in the grace or the colony's first days {state}";
                // The first daily check falls in the run's first day. A search that finds nothing moves the date on as well.
                return Mathf.Abs(next - first) > GenDate.TicksPerDay ? $"the date is not the one the first daily check sets {state}" : null;
            }
            return now - next > GenDate.TicksPerDay ? $"an offer has been due for more than a day and no daily check looked for it {state}" : null;
        }

        /// <summary><see cref="GraceProblem"/> itself: the save of a 5 day and of a 20 day run are right, each fault is told.</summary>
        private static void GraceCases(List<string> bad, string id, LivingWorldTuningDef t)
        {
            const int start = 12;
            int day = GenDate.TicksPerDay, grace = t.roadCheckDays * day, due = 7 + grace, open = Mathf.Max(due, Neighbourhood.FirstDays * day);
            Chk(bad, id, GraceProblem(due, start + day * 5 / 2, start, 0, 0) == null, "the judge of the grace rejects a save inside the grace");
            Chk(bad, id, GraceProblem(due, due + 6, start, 0, 0) == null, "the judge of the grace rejects an offer that is due in the colony's first days");
            Chk(bad, id, GraceProblem(open + grace, open + day, start, 0, 3) == null, "the judge of the grace rejects a search after the colony's first days");
            Chk(bad, id, GraceProblem(FactionState.Never, due + 6, start, 0, 0) != null, "the judge of the grace passes a date that was never set");
            Chk(bad, id, GraceProblem(due, due + 6, start, 0, 1) != null, "the judge of the grace passes a search in the colony's first days");
            Chk(bad, id, GraceProblem(due + grace, due + 6, start, 0, 0) != null, "the judge of the grace passes a date moved on by an early search");
            Chk(bad, id, GraceProblem(due, open + day + 1, start, 0, 0) != null, "the judge of the grace passes an offer that is never looked for");
        }

        // R-T3

        private static void ContractCompletion(List<string> bad, LivingWorldComponent c, ContractFixture fx)
        {
            const string id = "R-T3";
            RoadState st = c.roadState;
            LivingWorldTuningDef t = Tuning.T;
            PlanetLayer surface = Find.WorldGrid.Surface;
            Faction player = Faction.OfPlayer, fp = fx.payer.Settlement.Faction, fo = fx.other.Settlement.Faction;
            int now = Find.TickManager.TicksGame;
            Map colony = Tributaries.ColonyFor(fx.payer.Settlement).map;
            if (colony == null)
            {
                bad.Add("roads (contracts R-T3): no colony map for the payout");
                return;
            }
            int Expected(Faction f)
            {
                int baseGoodwill = f.RelationWith(player).baseGoodwill;
                return Mathf.Clamp(baseGoodwill + f.CalculateAdjustedGoodwillChange(player, t.roadContractGoodwill), -100, 100) - baseGoodwill;
            }
            int BaseOf(Faction f) => f.RelationWith(player).baseGoodwill;
            using (ContractRig rig = ContractSetup(c, fx))
            {
                int wantP = Expected(fp), wantO = Expected(fo), baseP = BaseOf(fp), baseO = BaseOf(fo);
                RoadContract k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null)
                {
                    bad.Add("roads (contracts R-T3): no offer for the fixture pair");
                    return;
                }
                float fameP = fx.payer.fame, fameO = fx.other.fame;
                var expectEdges = new List<long>();
                using (var cars = new Rig())
                {
                    PlanetTile start = fx.payer.Settlement.Tile, dest = fx.other.Settlement.Tile;
                    Caravan car = cars.Make(start, 2, walksAtNight: true);
                    if (car == null || !cars.Job(car, start, dest, false, out CompRoadBuilder comp))
                    {
                        bad.Add("roads (contracts R-T3): could not start the road job");
                        return;
                    }
                    List<int> jobTiles = comp.JobTiles.ToList();
                    for (int i = 0; i + 1 < jobTiles.Count; i++)
                    {
                        rig.Record(jobTiles[i], jobTiles[i + 1]);
                        if (Roads.RoadBetween(jobTiles[i], jobTiles[i + 1]) == null) expectEdges.Add(Roads.EdgeKey(jobTiles[i], jobTiles[i + 1]));
                    }
                    for (int guard = 0; comp.HasJob && guard < 4 * jobTiles.Count + 8; guard++)
                    {
                        if (comp.Phase == RoadPhase.Working) comp.Test_CompleteLinkNow();
                        Walk(car);
                        comp.CompTickInterval(250);
                    }
                    Chk(bad, id, !comp.HasJob, $"the road job did not finish: {comp.Phase} at link {jobTiles.IndexOf(Roads.SurfaceId(surface, car.Tile))}/{jobTiles.Count - 1}, night resting {car.NightResting}, moving {car.pather.Moving}, cantMove {car.CantMove}");
                    Chk(bad, id, k.edges.SequenceEqual(expectEdges), $"the contract recorded {k.edges.Count} links, the job made {expectEdges.Count} out of nothing");
                    Chk(bad, id, k.edgeCaravans.Count == k.edges.Count && k.edgeCaravans.All(x => x == car.ID), "a recorded link is not the job caravan's");
                    Chk(bad, id, RoadContracts.Pending, "the job's links did not mark the contract for judging");
                    // The tick hook (one tick in 2500 is the component's hourly one: the check is called directly then).
                    int ticks = Find.TickManager.TicksGame;
                    var podsBefore = IncomingPods().ToHashSet();
                    int paid0 = RoadContracts.StatPaid, pods0 = PodsOn(colony), done0 = DoneEntries(c, k.payerTownName, k.otherTownName);
                    string deedText = "LW_RoadContract_Deed".Translate(k.payerTownName, k.otherTownName).Resolve();
                    int deeds0 = DeedsWith(c, deedText);
                    var workers = new List<Pawn>();
                    CompRoadBuilder.Workers(car, workers);
                    Pawn best = null;
                    foreach (Pawn p in workers)
                        if (best == null || p.skills.GetSkill(SkillDefOf.Construction).Level > best.skills.GetSkill(SkillDefOf.Construction).Level) best = p;
                    if (ticks % GenDate.TicksPerHour == 7)
                    {
                        Log.Message(Tag + "contract R-T3: the tick is the hourly one, TickCheck called directly");
                        RoadContracts.TickCheck(c);
                    }
                    else c.WorldComponentTick();
                    Chk(bad, id, k.phase == RoadContractPhase.Done && k.paid, $"the finished road's contract is {k.phase}");
                    Chk(bad, id, RoadContracts.StatPaid == paid0 + 1 && !RoadContracts.Pending, "the payment was not counted once, or the contract is still pending");
                    Chk(bad, id, Math.Abs(TreasuryOf(c, fp) - (5000f - k.amount)) < 0.01f, $"the payer's treasury is {TreasuryOf(c, fp):F2}, not {5000f - k.amount:F2}");
                    CheckPod(bad, id, podsBefore, colony, k.amount);
                    Chk(bad, id, PodsOn(colony) == pods0 + 1, "the silver did not come by one drop pod");
                    ChronicleEntry newest = c.chronicle.entries.LastOrDefault(e => e.defName == LWRoadContractDefOf.LW_RoadContractDone.defName && e.text != null && e.text.Contains(k.payerTownName) && e.text.Contains(k.otherTownName));
                    Chk(bad, id, DoneEntries(c, k.payerTownName, k.otherTownName) == done0 + 1 && newest != null && newest.involvesPlayer && newest.text.Contains(colony.Parent?.Label ?? player.Name),
                        "the road is not chronicled once, with the colony and both towns, as the colony's");
                    Chk(bad, id, DeedsWith(c, deedText) == deeds0 + 1 && c.deeds.Any(d => d.text == deedText && d.pawn == best), "the deed did not go once to the caravan's best builder");
                    Chk(bad, id, Math.Abs(fx.payer.fame - Mathf.Clamp(fameP + t.roadContractFame, -1f, 1f)) < 0.001f && Math.Abs(fx.other.fame - Mathf.Clamp(fameO + t.roadContractFame, -1f, 1f)) < 0.001f,
                        "a town's fame did not rise by the contract fame");
                    Chk(bad, id, BaseOf(fp) - baseP == wantP && BaseOf(fo) - baseO == wantO, $"goodwill rose by {BaseOf(fp) - baseP}/{BaseOf(fo) - baseO}, not {wantP}/{wantO}");
                    Chk(bad, id, Find.HistoryEventsManager.GetLastTicksGame(LWRoadContractDefOf.LW_BuiltOurRoad, fp) == ticks, "the history event was not recorded for the payer");
                    Chk(bad, id, ContractLetters(k.id).Count == 0, "the offer letter is still on the stack");
                    // Exactly once: a repeat of everything that can pay changes nothing.
                    int chronicle0 = c.chronicle.entries.Count;
                    RoadContracts.Notify_PlayerNewEdge(null, Roads.EdgeKey(jobTiles[0], jobTiles[1]));
                    RoadContracts.TickCheck(c);
                    RoadContracts.DailyCheck(c);
                    RoadContracts.DailyCheck(c);
                    Chk(bad, id, RoadContracts.StatPaid == paid0 + 1 && Math.Abs(TreasuryOf(c, fp) - (5000f - k.amount)) < 0.01f && PodsOn(colony) == pods0 + 1 && c.chronicle.entries.Count == chronicle0,
                        "a repeat of the checks paid again");
                    CheckPod(bad, id, podsBefore, colony, k.amount);
                }
                // 3b: no colony on the surface, two caravans: the spur one is not the road's builder.
                rig.RestoreLinks();
                rig.SetTreasury(fp, 5000f);
                st.contractSkip.Remove(fx.pair);
                rig.Block();
                Tributaries.TestNoColony = true;
                RoadContract forfeit = RoadContracts.Offer(c, fx.pair, now);
                if (forfeit == null) bad.Add("roads (contracts R-T3b): no offer for the no-colony case");
                else
                {
                    using (var cars = new Rig())
                    {
                        PlanetTile at = fx.payer.Settlement.Tile;
                        Caravan p = cars.Make(at, 1), q = cars.Make(at, 1);
                        if (p == null || q == null) bad.Add("roads (contracts R-T3b): no colonists for the two caravans");
                        else
                        {
                            List<int> route = PlanFor(fx);
                            LayRoute(rig, route, p);
                            // Q's link is a spur, the newest one (it gets the deed): beside the other town if it has room, else anywhere
                            // along the route.
                            if (!SpurAlong(surface, Roads.SurfaceId(surface, fx.other.Settlement.Tile), route, out int spurFrom, out int spur))
                            {
                                bad.Add("roads (contracts R-T3b): no spur link beside the route, the second caravan has no link and the deed case cannot tell the builders apart");
                                return;
                            }
                            if (rig.Lay(spurFrom, spur, LWRoadDefOf.DirtRoad, player: true) != LayResult.Changed)
                            {
                                bad.Add("roads (contracts R-T3b): the spur link was not laid");
                                return;
                            }
                            RoadContracts.Notify_PlayerNewEdge(q, Roads.EdgeKey(spurFrom, spur));
                            string deedText = "LW_RoadContract_Deed".Translate(forfeit.payerTownName, forfeit.otherTownName).Resolve();
                            int deeds0 = DeedsWith(c, deedText), pods0 = PodsOn(colony);
                            RoadContracts.Judge(c, forfeit, now);
                            Chk(bad, id + "b", forfeit.phase == RoadContractPhase.Done && forfeit.paid, $"a road built with a spur beside it is {forfeit.phase}");
                            Chk(bad, id + "b", Math.Abs(TreasuryOf(c, fp) - 5000f) < 0.01f && PodsOn(colony) == pods0, "silver was paid with no colony to send it to");
                            string label = "LW_RoadContract_DoneLostLabel".Translate(forfeit.payerTownName.Named("A"), forfeit.otherTownName.Named("B")).Resolve();
                            string lost = "LW_RoadContract_DoneLostText".Translate(forfeit.payerTownName.Named("A"), forfeit.otherTownName.Named("B"), forfeit.payerName.Named("PAYER"),
                                forfeit.amount.Named("SILVER"), player.Name.Named("COLONY")).CapitalizeFirst().Resolve();
                            Chk(bad, id + "b", Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Any(l => l.Label.Resolve() == label && l.Text.Resolve().StripTags() == lost.StripTags()), "no forfeit letter on the stack");
                            string record = c.chronicle.entries.FindLast(e => e.def == LWRoadContractDefOf.LW_RoadContractDone)?.text;
                            Chk(bad, id + "b", record != null && !label.Contains("paid") && !record.Contains("paid"), $"a forfeited price is told as paid: '{label}', '{record}'");
                            Chk(bad, id + "b", DeedsWith(c, deedText) == deeds0 + 1 && c.deeds.Any(d => d.text == deedText && d.pawn == p.PawnsListForReading[0]) && !c.deeds.Any(d => d.text == deedText && d.pawn == q.PawnsListForReading[0]),
                                "the deed did not go to the builder of the necessary link");
                        }
                    }
                }
                // 3c: a payer that spent meanwhile pays what it has, down to nothing.
                rig.RestoreLinks();
                Tributaries.TestNoColony = false;
                rig.SetTreasury(fp, 5000f);
                st.contractSkip.Remove(fx.pair);
                rig.Block();
                RoadContract poor = RoadContracts.Offer(c, fx.pair, now);
                if (poor == null) bad.Add("roads (contracts R-T3c): no offer for the depleted payer case");
                else
                {
                    LayRoute(rig, PlanFor(fx), null);
                    int has = poor.amount / 2;
                    rig.SetTreasury(fp, has);
                    int pods0 = PodsOn(colony);
                    var podsBefore = IncomingPods().ToHashSet();
                    RoadContracts.Judge(c, poor, now);
                    CheckPod(bad, id + "c", podsBefore, colony, has);
                    Chk(bad, id + "c", poor.phase == RoadContractPhase.Done && TreasuryOf(c, fp) == 0f && PodsOn(colony) == pods0 + 1, $"a payer with half the price paid: {poor.phase}, treasury {TreasuryOf(c, fp):F2}, pods +{PodsOn(colony) - pods0}");
                }
                // 3e: with less than one silver left nothing comes, and nothing is told as paid.
                rig.RestoreLinks();
                rig.SetTreasury(fp, 5000f);
                st.contractSkip.Remove(fx.pair);
                rig.Block();
                RoadContract broke = RoadContracts.Offer(c, fx.pair, now);
                if (broke == null) bad.Add("roads (contracts R-T3e2): no offer for the empty treasury case");
                else
                {
                    LayRoute(rig, PlanFor(fx), null);
                    rig.SetTreasury(fp, 0.5f);
                    int pods0 = PodsOn(colony);
                    var lettersBefore = Find.LetterStack.LettersListForReading.ToHashSet();
                    RoadContracts.Judge(c, broke, now);
                    var told = Find.LetterStack.LettersListForReading.Except(lettersBefore).OfType<ChoiceLetter>().FirstOrDefault(l => l.Label.Resolve().Contains(broke.payerTownName));
                    string record = c.chronicle.entries.FindLast(e => e.def == LWRoadContractDefOf.LW_RoadContractDone)?.text;
                    Chk(bad, id + "e2", broke.phase == RoadContractPhase.Done && PodsOn(colony) == pods0, $"with an empty treasury: {broke.phase}, pods +{PodsOn(colony) - pods0}");
                    Chk(bad, id + "e2", told != null && !told.Label.Resolve().Contains("paid") && !told.Text.Resolve().Contains("drop pod") && record != null && !record.Contains("paid by"),
                        $"nothing came, and it is told as paid: '{told?.Label.Resolve()}', '{told?.Text.Resolve()}', '{record}'");
                }
                rig.RestoreLinks();
            }
            // 3d: one faction's two towns: its goodwill changes once.
            ContractFixture same = FindContractPair(c, distinctFactions: false, avoidTiles: null, sameFaction: true);
            if (same == null) Log.Message(Tag + "contract R-T3d: no same-faction pair");
            else
            {
                Faction fs = same.payer.Settlement.Faction;
                using (ContractRig rig = ContractSetup(c, same))
                {
                    int want = Expected(fs), baseS = BaseOf(fs);
                    Tributaries.TestNoColony = true;
                    RoadContract k = RoadContracts.Offer(c, same.pair, now);
                    if (k == null) bad.Add("roads (contracts R-T3d): no offer for the same-faction pair");
                    else
                    {
                        LayRoute(rig, PlanFor(same), null);
                        RoadContracts.Judge(c, k, now);
                        Chk(bad, id + "d", k.phase == RoadContractPhase.Done && BaseOf(fs) - baseS == want, $"a same-faction road: {k.phase}, goodwill rose by {BaseOf(fs) - baseS}, once is {want}");
                    }
                }
            }
            contractCases++;
        }

        // R-T4

        private static void ContractJoinedByOthers(List<string> bad, LivingWorldComponent c, ContractFixture fx)
        {
            const string id = "R-T4";
            RoadState st = c.roadState;
            PlanetLayer surface = Find.WorldGrid.Surface;
            int now = Find.TickManager.TicksGame;
            Faction fp = fx.payer.Settlement.Faction;
            int payerTile = Roads.SurfaceId(surface, fx.payer.Settlement.Tile);
            // (a) The NPC builds a road on another path: the towns are joined without the player's links: void.
            using (ContractRig rig = ContractSetup(c, fx))
            {
                rig.SetTreasury(fp, 20000f); // a stone-building payer pays 50 a link and the NPC route stops below the reserve
                RoadContract k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null)
                {
                    bad.Add("roads (contracts R-T4a): no offer for the fixture pair");
                    return;
                }
                List<int> plan = PlanFor(fx);
                if (!SpurAlong(surface, payerTile, plan, out int spurFrom, out int spur) || rig.Lay(spurFrom, spur, LWRoadDefOf.DirtRoad, player: true) != LayResult.Changed)
                {
                    bad.Add("roads (contracts R-T4a): no spur link beside the route to lay as the player's link");
                    return;
                }
                RoadContracts.Notify_PlayerNewEdge(null, Roads.EdgeKey(spurFrom, spur));
                RoadRoute route = Roads.CreateRoute(c, st, fx.payer, fx.other, plan);
                rig.Track(route);
                for (int i = 0; i + 1 < plan.Count; i++) rig.Record(plan[i], plan[i + 1]);
                for (int steps = 0; route.state == RouteState.Open && steps < plan.Count + 3; steps++) Roads.StepOneRoute(c, route);
                Chk(bad, id + "a", route.state == RouteState.Finished, $"the NPC route is {route.state}, not finished");
                int paid0 = RoadContracts.StatPaid, void0 = RoadContracts.StatVoid;
                // The void must be the join without the player's links, not another reason (a gone town, a hostile payer).
                Chk(bad, id + "a", k.edges.Count > 0 && Roads.Joined(plan[0], plan[plan.Count - 1], new HashSet<long>(k.edges)), "the towns are not joined without the player's links before the daily check");
                RoadContracts.DailyCheck(c);
                Chk(bad, id + "a", k.phase == RoadContractPhase.Void && !k.paid && RoadContracts.StatPaid == paid0 && RoadContracts.StatVoid == void0 + 1,
                    $"a pair joined by the NPC on another path: the contract is {k.phase} (paid {k.paid})");
                Chk(bad, id + "a", Math.Abs((20000f - TreasuryOf(c, fp)) - route.paid) < 0.05f, $"the payer's treasury is down {20000f - TreasuryOf(c, fp):F2}, the NPC route cost {route.paid:F2}");
            }
            // (b) The player's one link is on the shared chain: necessary, so the colony is paid, and the payer pays the NPC route as
            // well.
            using (ContractRig rig = ContractSetup(c, fx))
            {
                rig.SetTreasury(fp, 20000f);
                RoadContract k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null)
                {
                    bad.Add("roads (contracts R-T4b): no offer for the fixture pair");
                    return;
                }
                List<int> plan = PlanFor(fx);
                // A link with no road (one that had a road is not made "out of nothing") such that, with the whole route
                // laid, the towns are not joined without it.
                int mine = NecessaryGapLink(rig, plan);
                if (mine < 0 || rig.Lay(plan[mine], plan[mine + 1], LWRoadDefOf.DirtRoad, player: true) != LayResult.Changed)
                {
                    bad.Add("roads (contracts R-T4b): no link without a road on the route that the towns cannot do without, to lay as the player's link");
                    return;
                }
                RoadContracts.Notify_PlayerNewEdge(null, Roads.EdgeKey(plan[mine], plan[mine + 1]));
                RoadRoute route = Roads.CreateRoute(c, st, fx.payer, fx.other, plan);
                rig.Track(route);
                for (int i = 0; i + 1 < plan.Count; i++)
                    if (i != mine) rig.Record(plan[i], plan[i + 1]);
                for (int steps = 0; route.state == RouteState.Open && steps < plan.Count + 3; steps++) Roads.StepOneRoute(c, route);
                Chk(bad, id + "b", route.state == RouteState.Finished, $"the NPC route is {route.state}, not finished");
                RoadContracts.DailyCheck(c);
                Chk(bad, id + "b", k.phase == RoadContractPhase.Done && k.paid, $"a road the player's link is necessary for: the contract is {k.phase} (link {mine} of {plan.Count - 1}, {k.edges.Count} recorded)");
                Chk(bad, id + "b", Math.Abs((20000f - TreasuryOf(c, fp)) - (route.paid + k.amount)) < 0.05f,
                    $"the payer's treasury is down {20000f - TreasuryOf(c, fp):F2}, the NPC route cost {route.paid:F2} and the contract {k.amount}");
            }
            contractCases++;
        }

        // R-T5

        private static void ContractVoids(List<string> bad, LivingWorldComponent c, ContractFixture fx)
        {
            const string id = "R-T5";
            Faction player = Faction.OfPlayer, fp = fx.payer.Settlement.Faction;
            int now = Find.TickManager.TicksGame;
            FactionRelation toPlayer = fp.RelationWith(player), fromPlayer = player.RelationWith(fp);
            FactionRelationKind kindTo = toPlayer.kind, kindFrom = fromPlayer.kind;
            int goodwillTo = toPlayer.baseGoodwill, goodwillFrom = fromPlayer.baseGoodwill;
            using (ContractRig rig = ContractSetup(c, fx))
            {
                int paid0 = RoadContracts.StatPaid;
                // (a) A town that changed hands (a stand-in: the saved faction is not the town's).
                RoadContract k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null)
                {
                    bad.Add("roads (contracts R-T5): no offer for the fixture pair");
                    return;
                }
                k.otherFactionId = player.loadID;
                RoadContracts.DailyCheck(c);
                Chk(bad, id + "a", k.phase == RoadContractPhase.Void && !k.paid, $"a town that changed hands: the contract is {k.phase}");
                // (c) A town that is gone.
                k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null) bad.Add("roads (contracts R-T5c): no second offer");
                else
                {
                    k.otherTownId = 2_000_000_000;
                    RoadContracts.DailyCheck(c);
                    Chk(bad, id + "c", k.phase == RoadContractPhase.Void && !k.paid, $"a town that is gone: the contract is {k.phase}");
                }
                // (b) The payer turned hostile (field by field: the setter refuses factions that use goodwill), the road built: not paid.
                k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null) bad.Add("roads (contracts R-T5b): no third offer");
                else
                {
                    LayRoute(rig, PlanFor(fx), null);
                    foreach (FactionRelation rel in new[] { toPlayer, fromPlayer })
                    {
                        rel.baseGoodwill = -80;
                        rel.kind = FactionRelationKind.Hostile;
                    }
                    Chk(bad, id + "b", fp.HostileTo(player), "the payer could not be made hostile to the colony");
                    RoadContracts.DailyCheck(c);
                    Chk(bad, id + "b", k.phase == RoadContractPhase.Void && !k.paid, $"a hostile payer's contract is {k.phase} (paid {k.paid})");
                }
                Chk(bad, id, RoadContracts.StatPaid == paid0, "a void contract was paid");
            }
            Chk(bad, id, toPlayer.kind == kindTo && toPlayer.baseGoodwill == goodwillTo && fromPlayer.kind == kindFrom && fromPlayer.baseGoodwill == goodwillFrom, "the rig did not put the relation back");
            contractCases++;
        }

        // R-T6

        private static void ContractLapseAndOff(List<string> bad, LivingWorldComponent c, ContractFixture fx)
        {
            const string id = "R-T6";
            RoadState st = c.roadState;
            LivingWorldTuningDef t = Tuning.T;
            Map home = Neighbourhood.Home;
            int now = Find.TickManager.TicksGame;
            Faction fp = fx.payer.Settlement.Faction;
            using (ContractRig rig = ContractSetup(c, fx))
            {
                // Lapse: nothing built by the deadline.
                RoadContract k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null)
                {
                    bad.Add("roads (contracts R-T6): no offer for the fixture pair");
                    return;
                }
                k.deadlineTick = now - 1;
                int paid0 = RoadContracts.StatPaid;
                RoadContracts.DailyCheck(c);
                Chk(bad, id, k.phase == RoadContractPhase.Lapsed && RoadContracts.StatPaid == paid0 && Math.Abs(TreasuryOf(c, fp) - 5000f) < 0.01f && ContractLetters(k.id).Count == 0,
                    $"an overdue offer is {k.phase}, or something was paid, or its letter stayed");
                Chk(bad, id, st.contractSkip.TryGetValue(fx.pair, out int until) && until == now + t.roadContractSkipDays * GenDate.TicksPerDay, "a lapsed pair is not left alone for the skip days");
                st.contractSkip.Remove(fx.pair);
                // The road is judged before the deadline: a join found past it still pays.
                k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null) bad.Add("roads (contracts R-T6): no second offer");
                else
                {
                    LayRoute(rig, PlanFor(fx), null);
                    k.deadlineTick = now - 1;
                    RoadContracts.Judge(c, k, now);
                    Chk(bad, id, k.phase == RoadContractPhase.Done && k.paid, $"a road laid in time but judged past the deadline is {k.phase}");
                    Chk(bad, id, !RoadContracts.Pending, "an ended contract left the pending flag set (the laid road marked it, nothing cleared it)");
                    rig.RestoreLinks();
                    rig.SetTreasury(fp, 5000f);
                }
                // The hook is gated while contracts are off, before any daily check; the daily check withdraws.
                foreach (string name in new[] { "roadContracts", "simulateEconomy", "roads" })
                {
                    k = RoadContracts.Offer(c, fx.pair, now);
                    if (k == null)
                    {
                        bad.Add($"roads (contracts R-T6): no offer for the '{name}' switch case");
                        continue;
                    }
                    int edges0 = k.edges.Count, withdrawn0 = RoadContracts.StatWithdrawn;
                    bool pending0 = RoadContracts.Pending; // whatever an earlier sub-case left: the gate is judged against it, not against
                    // the order of the cases
                    SetSwitch(name, false);
                    try
                    {
                        RoadContracts.Notify_PlayerNewEdge(null, Roads.EdgeKey(fx.tiles[0], fx.tiles[1]));
                        Chk(bad, id, k.edges.Count == edges0 && RoadContracts.Pending == pending0, $"a link was recorded with '{name}' off");
                        if (name != "roads")
                        {
                            RoadContracts.DailyCheck(c);
                            Chk(bad, id, k.phase == RoadContractPhase.Withdrawn && RoadContracts.StatWithdrawn == withdrawn0 + 1, $"with '{name}' off the daily check left the contract {k.phase}");
                        }
                    }
                    finally
                    {
                        SetSwitch(name, true);
                    }
                    if (k.Open) RoadContracts.Decline(k.id);
                    st.contractSkip.Remove(fx.pair);
                }
                // The settings window's own call.
                k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null) bad.Add("roads (contracts R-T6): no offer for the settings case");
                else
                {
                    SetSwitch("roadContracts", false);
                    try
                    {
                        RoadContracts.Notify_SwitchedOff();
                        Chk(bad, id, k.phase == RoadContractPhase.Withdrawn && ContractLetters(k.id).Count == 0, $"switching contracts off left the offer {k.phase}, or its letter");
                    }
                    finally
                    {
                        SetSwitch("roadContracts", true);
                    }
                }
                // Off with nothing open: no offer, no line, no search, no random numbers.
                SetSwitch("roadContracts", false);
                try
                {
                    string rand = RandState();
                    int candidates0 = RoadContracts.StatCandidates;
                    Chk(bad, id, RoadContracts.TryOffer(c, now, force: true) == null && RoadContracts.TabLine(fx.payer.Settlement) == null, "an offer or a tab line with contracts off");
                    RoadContracts.DailyCheck(c);
                    Chk(bad, id, RoadContracts.StatCandidates == candidates0 && RandState() == rand, "the daily check searched or drew random numbers with contracts off");
                }
                finally
                {
                    SetSwitch("roadContracts", true);
                }
                // The decision path draws no random numbers.
                k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null) bad.Add("roads (contracts R-T6): no offer for the random number case");
                else
                {
                    string rand = RandState();
                    RoadContracts.TestOnlyPair = null;
                    foreach (long key in st.traffic.Keys.ToList()) RoadContracts.IsCandidate(c, st, key, home, 1000f, now, out ContractBlock _);
                    RoadContracts.TestOnlyPair = fx.pair;
                    RoadContracts.Price(LWRoadDefOf.DirtRoad, fx.tiles, out int _);
                    RoadContracts.Judge(c, k, now);
                    Chk(bad, id, k.Open && RandState() == rand, "the decision path drew random numbers, or ended an open, unjoined contract that was not overdue");
                }
            }
            contractCases++;
        }

        private static void SetSwitch(string name, bool on)
        {
            LivingWorldSettings s = LivingWorldMod.Stored;
            if (name == "roadContracts") s.roadContracts = on;
            else if (name == "simulateEconomy") s.simulateEconomy = on;
            else s.roads = on;
        }

        // R-T9

        private static void ContractLines(List<string> bad, LivingWorldComponent c, ContractFixture fx)
        {
            const string id = "R-T9";
            int now = Find.TickManager.TicksGame;
            using (ContractRig rig = ContractSetup(c, fx))
            {
                RoadContract k = RoadContracts.Offer(c, fx.pair, now);
                if (k == null)
                {
                    bad.Add("roads (contracts R-T9): no offer for the fixture pair");
                    return;
                }
                // The offer text counts the gap in words ("1 link has", never "about 1 links").
                ChoiceLetter_RoadContract offer = ContractLetters(k.id).FirstOrDefault();
                string gap = CountLabel.Of("LW_RoadContract_Gap", k.gapEdges);
                Chk(bad, id, offer != null && offer.Text.Resolve().Contains(gap) && !offer.Text.Resolve().Contains(" 1 links"), $"the offer text does not carry the gap '{gap}' ({k.gapEdges} links) once and in the right number");
                Chk(bad, id, CountLabel.Of("LW_RoadContract_Gap", 1) == "1 link has no road yet" && CountLabel.Of("LW_RoadContract_Gap", 2) == "about 2 links have no road yet", "the gap text has no singular");
                Settlement third = c.activeSettlements.Where(s => s.Active && s.Settlement.ID != fx.payer.Settlement.ID && s.Settlement.ID != fx.other.Settlement.ID).Select(s => s.Settlement).FirstOrDefault();
                string line = RoadContracts.TabLine(fx.payer.Settlement);
                Chk(bad, id, line != null && RoadContracts.TabLine(fx.other.Settlement) != null && line.Contains(k.amount.ToString()) && line.Contains(k.payerName), "an end of the open contract has no (or a wrong) tab line");
                Chk(bad, id, third == null || RoadContracts.TabLine(third) == null, "a town outside the contract has a tab line");
                Chk(bad, id, RoadContracts.Summary().Contains($"open={k.id} "), $"the summary does not name the open contract: {RoadContracts.Summary()}");
                RoadContracts.Decline(k.id);
                Chk(bad, id, RoadContracts.TabLine(fx.payer.Settlement) == null && RoadContracts.TabLine(fx.other.Settlement) == null, "a declined contract still has a tab line");
                Chk(bad, id, RoadContracts.Summary().Contains("open=- "), $"the summary names an open contract after the decline: {RoadContracts.Summary()}");
            }
            contractCases++;
        }

        // R-T10

        /// <summary>A scribe node read from a hand-written file (as the tributary migration case does).</summary>
        private static T LoadNode<T>(string dir, string body) where T : class, IExposable
        {
            string file = Path.Combine(dir, "node.xml");
            File.WriteAllText(file, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Block><rec Class=\"" + typeof(T).FullName + "\">" + body + "</rec></Block>");
            T loaded = null;
            Scribe.loader.InitLoading(file);
            try
            {
                Scribe_Deep.Look(ref loaded, "rec");
            }
            finally
            {
                Scribe.loader.FinalizeLoading();
            }
            return loaded;
        }

        private static void ContractLoads(List<string> bad)
        {
            const string id = "R-T10";
            if (Scribe.mode != LoadSaveMode.Inactive)
            {
                bad.Add("roads (contracts R-T10): a Scribe session is open");
                return;
            }
            string dir = Path.Combine(Path.GetTempPath(), "lw-roadcontracts-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                RoadState old = LoadNode<RoadState>(dir, "<lastCheck>5</lastCheck>");
                Chk(bad, id, old != null && old.contracts != null && old.contracts.Count == 0 && old.contractSkip != null && old.contractSkip.Count == 0 && old.nextContractTick == FactionState.Never,
                    "a road state from before contracts did not load with empty lists and the grace marker");
                Chk(bad, id, new RoadState().nextContractTick == FactionState.Never, "a new road state does not start in grace");
                RoadContract bare = LoadNode<RoadContract>(dir, "<rc_id>7</rc_id>");
                Chk(bad, id, bare != null && bare.id == 7 && bare.payerTownId == -1 && bare.otherTownId == -1 && bare.payerFactionId == -1 && bare.otherFactionId == -1 && bare.endedTick == -1
                             && bare.edges != null && bare.edges.Count == 0 && bare.edgeCaravans != null && bare.edgeCaravans.Count == 0, "a contract with only an id did not load with the defaults");
                RoadContract odd = LoadNode<RoadContract>(dir, "<rc_id>8</rc_id><rc_phase>200</rc_phase>");
                Chk(bad, id, odd != null && odd.phase == RoadContractPhase.Void && RoadContracts.ReadPhase((byte)RoadContractPhase.Done) == RoadContractPhase.Done, "a phase out of range did not read as void");
                RoadState two = LoadNode<RoadState>(dir,
                    "<contracts><li Class=\"LivingWorld.RoadContract\"><rc_id>3</rc_id><rc_edges><li>11</li><li>12</li></rc_edges><rc_edgeCaravans><li>5</li></rc_edgeCaravans></li>" +
                    "<li Class=\"LivingWorld.RoadContract\"><rc_id>9</rc_id></li></contracts>");
                RoadContract first = two?.contracts.FirstOrDefault(x => x.id == 3), second = two?.contracts.FirstOrDefault(x => x.id == 9);
                Chk(bad, id, first != null && second != null && first.Open && second.phase == RoadContractPhase.Void && first.edgeCaravans.Count == first.edges.Count,
                    "two open contracts in a save did not leave the lowest id open, the other void, and the caravan list as long as the edges");
                // Prune: the newest ended ones and the open one stay.
                var scratch = new RoadState();
                for (int i = 1; i <= 12; i++) scratch.contracts.Add(new RoadContract { id = i, phase = RoadContractPhase.Done, endedTick = i });
                scratch.contracts.Add(new RoadContract { id = 100 });
                RoadContracts.Prune(scratch);
                Chk(bad, id, scratch.contracts.Count == RoadContracts.KeepEnded + 1 && scratch.contracts.Any(x => x.Open) && scratch.contracts.Where(x => !x.Open).All(x => x.id >= 3), "pruning did not keep the open contract and the newest ten ended ones");
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
            contractCases++;
        }

        // R-T7 (inside the removal case)

        /// <summary>An open contract and its letter, set up before "prepare for removal" and judged after it and after the save is switched
        /// back on.</summary>
        private sealed class ContractRemoval : IDisposable
        {
            /// <summary>Why the removal case (R-T7) had no pair of towns to run on (the search's tally); null when it ran.</summary>
            private static string removalSkip;

            /// <summary>R-T7 found no pair in this world: a logged skip, one case fewer.</summary>
            internal static bool Skipped => removalSkip != null;

            private readonly ContractRig rig;
            private readonly RoadContract k;
            private readonly LivingWorldComponent c;
            private readonly int paid0, withdrawn0;
            private readonly Faction payer;
            private readonly MadePeace peace;
            private float treasuryBefore, refund;
            /// <summary>The links the open contract has when the removal starts: the travelling job's first link can be laid after the
            /// offer (the contract counts it), and a withdrawn contract must not count another.</summary>
            private int edges0;
            private string shape;

            private ContractRemoval(LivingWorldComponent c, ContractFixture fx, ContractRig rig, RoadContract k, MadePeace peace)
            {
                this.peace = peace;
                this.c = c;
                this.rig = rig;
                this.k = k;
                payer = fx.payer.Settlement.Faction;
                paid0 = RoadContracts.StatPaid;
                withdrawn0 = RoadContracts.StatWithdrawn;
            }

            public static ContractRemoval Begin(List<string> bad, LivingWorldComponent c)
            {
                if (AutoTest.Plan != "normal" || !RoadContracts.Active) return null;
                ContractFixture fx = FindOrMakePair(c, out MadePeace peace);
                if (fx == null)
                {
                    if (PairMissingIsFault) bad.Add($"roads (contracts R-T7): no pair of towns for the removal case: {fixtureWhy}");
                    else
                    {
                        removalSkip = fixtureWhy;
                        Log.Message($"{Tag}contract R-T7: SKIP no eligible pair: {fixtureWhy}");
                    }
                    return null;
                }
                ContractRig rig = null;
                ContractRemoval removal = null;
                try
                {
                    rig = ContractSetup(c, fx);
                    RoadContract k = RoadContracts.Offer(c, fx.pair, Find.TickManager.TicksGame);
                    if (k == null)
                    {
                        bad.Add("roads (contracts R-T7): no offer for the removal case");
                        return null;
                    }
                    Chk(bad, "R-T7", ContractLetters(k.id).Count == 1, "the open contract has no letter before the removal");
                    return removal = new ContractRemoval(c, fx, rig, k, peace);
                }
                finally
                {
                    if (removal == null)
                    {
                        rig?.Dispose();
                        peace?.Dispose();
                    }
                }
            }

            /// <summary>Just before "prepare for removal": the payer's treasury and the refund the removal itself gives back (open
            /// commission orders), so only the change beyond that refund can be the contract's.</summary>
            public void Snapshot()
            {
                treasuryBefore = TreasuryOf(c, payer);
                refund = c.figures.Where(f => f.commissionDef != null && f.commissionPrice > 0 && f.factionId == payer.loadID).Sum(f => f.commissionPrice);
                edges0 = k.edges.Count;
            }

            /// <summary>Right after "prepare for removal".</summary>
            public void Prepared(List<string> bad)
            {
                Chk(bad, "R-T7", k.phase == RoadContractPhase.Withdrawn && RoadContracts.StatWithdrawn == withdrawn0 + 1, $"after 'prepare for removal' the open contract is {k.phase}");
                Chk(bad, "R-T7", ContractLetters(k.id).Count == 0 && !Find.Archive.ArchivablesListForReading.Any(a => a is ChoiceLetter_RoadContract l && l.contractId == k.id), "the offer letter is still on the stack or in the archive");
                Chk(bad, "R-T7", RoadContracts.StatPaid == paid0 && Math.Abs(TreasuryOf(c, payer) - (treasuryBefore + refund)) < 0.01f && !RoadContracts.Pending,
                    $"something was paid, or the contract is pending, after the removal (paid {paid0} -> {RoadContracts.StatPaid}, {payer.Name} treasury {treasuryBefore:F2} before the removal, " +
                    $"{TreasuryOf(c, payer):F2} after, {refund:F2} of it the refund of open orders, pending {RoadContracts.Pending})");
                RoadContracts.Notify_PlayerNewEdge(null, 1L);
                RoadContracts.TickCheck(c);
                RoadContracts.DailyCheck(c);
                shape = $"{k.phase}/{k.edges.Count}/{RoadContracts.StatWithdrawn}/{RoadContracts.StatPaid}/{RoadContracts.Pending}";
                Chk(bad, "R-T7", shape == $"{RoadContractPhase.Withdrawn}/{edges0}/{withdrawn0 + 1}/{paid0}/False", $"the checks after the removal changed something ({shape}; the contract had {edges0} links before the removal)");
            }

            /// <summary>After the case's own re-enable steps.</summary>
            public void Reenabled(List<string> bad)
            {
                Chk(bad, "R-T7", k.phase == RoadContractPhase.Withdrawn && RoadContracts.OpenContract() == null, $"after the save was switched back on the contract is {k.phase}");
                contractCases++;
            }

            public void Dispose()
            {
                rig.Dispose();
                peace?.Dispose();
            }
        }

        /// <summary>The contract letter already named the road: only the first batch of an open contract says the departure message, and
        /// a silent cancel between batches adds none.</summary>
        private static void ContractDepartureMessages(List<string> bad, LivingWorldComponent c, ContractFixture fx)
        {
            const string id = "R-T12";
            int now = Find.TickManager.TicksGame;
            List<Message> live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            Message[] saved = live.ToArray();
            live.Clear();
            int Departures() => live.Count(m => m.def == MessageTypeDefOf.TaskCompletion && m.text.StripTags().Contains("sets out to build"));
            try
            {
                using (ContractRig rig = ContractSetup(c, fx))
                {
                    RoadContract k = RoadContracts.Offer(c, fx.pair, now);
                    if (k == null || !k.Open)
                    {
                        bad.Add($"roads (contracts R-T12): no open offer for the fixture pair ({k?.phase.ToString() ?? "none"})");
                        return;
                    }
                    PlanetTile start = fx.payer.Settlement.Tile, dest = fx.other.Settlement.Tile;
                    using (var cars = new Rig())
                    {
                        Caravan car = cars.Make(start, 1);
                        if (car == null)
                        {
                            bad.Add("roads (contracts R-T12): no construction-capable temporary colonist");
                            return;
                        }
                        if (!cars.Job(car, start, dest, false, out CompRoadBuilder comp))
                        {
                            bad.Add("roads (contracts R-T12): could not start the first batch");
                            return;
                        }
                        int first = Departures();
                        Chk(bad, id, first == 1, $"the first batch of the contract said {first} departure messages, expected 1");
                        comp.Cancel(stopOwnMovement: false, messageKey: null);
                        Chk(bad, id, Departures() == first, "the silent cancel between the batches added a message");
                        if (!cars.Job(car, start, dest, false, out comp, LWRoadDefOf.StoneRoad))
                        {
                            bad.Add("roads (contracts R-T12): could not start the second batch");
                            return;
                        }
                        int second = Departures();
                        Chk(bad, id, second == first, $"the second batch of the same open contract said {second - first} more departure messages, expected 0 (the letter named the road)");
                        comp.Cancel(stopOwnMovement: false, messageKey: null);
                        // A route that only starts at a contract town is no batch of it: it still says its own message.
                        PlanetTile mid = new PlanetTile(fx.tiles[fx.tiles.Count / 2], Roads.Surface());
                        if (!cars.Job(car, start, mid, false, out comp))
                        {
                            bad.Add("roads (contracts R-T12): could not start the route that only touches the contract town");
                            return;
                        }
                        int third = Departures();
                        Chk(bad, id, third == second + 1, $"the unrelated route from the contract town said {third - second} departure messages, expected 1");
                        comp.Cancel(stopOwnMovement: false, messageKey: null);
                    }
                }
                contractCases++;
            }
            finally
            {
                live.Clear();
                live.AddRange(saved);
            }
        }

        private static RoadContract departureProbe;
        private static bool departureProbeSurvived;

        private static IEnumerable<string> DepartureProbeClearedByLoad()
        {
            if (departureProbeSurvived)
                yield return "roads: the departure throttle survived the halfway load (the staged contract is still announced)";
        }

        // R-T8 and R-T11 (live: the halfway save)

        /// <summary>One contract paid, one open, road laid cross the halfway save (paid by the component's first daily step after reload,
        /// judged in <see cref="Finish"/>; nothing paid inside an AfterReload hook), with scheduler offers before the end.</summary>
        private static class ContractLive
        {
            private static ContractRig first, second;
            private static int xId = -1, zId = -1, reloadTick, offered0, paid0, named0, deeds0;
            private static string deedText;
            private static long secondPair = -1;
            private static List<int> zTiles = new List<int>();
            private static bool began, zBaselined;
            private static readonly List<string> problems = new List<string>();
            /// <summary>Why the save case (R-T8) had no pair of towns to run on (the search's tally); null when it ran.</summary>
            private static string saveSkip;

            /// <summary>R-T8 found no pair in this world: a logged skip, one case fewer.</summary>
            internal static bool SaveSkipped => saveSkip != null;

            /// <summary>Why the scheduler case (R-T11) could not run: no second pair of towns (the search's tally), or what the world did to
            /// the pair before the search; null when it ran.</summary>
            private static string secondSkip;

            /// <summary>The second pair's towns and factions, and what an hour without an offer after the search found
            /// (<see cref="Hourly"/>): the world's reason against the pair, and the search's statistics.</summary>
            private static string secondNames, turned, searched;

            /// <summary>R-T11 had no second pair in this world, or lost it before the search: a logged skip, one case fewer.</summary>
            internal static bool Skipped => secondSkip != null;

            private static bool Applies => AutoTest.Plan == "normal" && AutoTest.Days >= 4 && RoadContracts.Active;

            private static void Lower()
            {
                LivingWorldTuningDef t = Tuning.T;
                t.roadContractReserve = 0f;
                t.roadContractMinPay = 10;
                t.roadContractPayFactor = 0.01f;
                // The live rigs are not controlled: what a payment gives must not reach the world the other modules read (BridgeChecks'
                // ally transition).
                t.roadContractGoodwill = 0;
                t.roadContractFame = 0f;
            }

            public static void Notify_BeforeSave()
            {
                if (!Applies) return;
                began = true;
                try
                {
                    BeforeSave();
                }
                catch (Exception e)
                {
                    problems.Add($"roads (contracts live): {e.GetType().Name}: {e.Message} (before the save)");
                }
                finally
                {
                    first?.RestoreTuning();
                }
            }

            private static void BeforeSave()
            {
                LivingWorldComponent c = LivingWorldComponent.Instance;
                RoadState st = c.roadState;
                int now = Find.TickManager.TicksGame;
                // R-T11, part 1: the first live daily check set the grace and searched nothing.
                string grace = GraceProblem(st.nextContractTick, now, AutoTest.StartTick, RoadContracts.StatOffered, RoadContracts.StatCandidates);
                if (grace != null) problems.Add($"roads (contracts R-T11): before the save {grace}");
                var avoid = new HashSet<int>(Live.UsedTiles());
                if (Neighbourhood.Home != null) avoid.Add(Neighbourhood.Home.Tile.tileId);
                ContractFixture fz = FindContractPair(c, distinctFactions: true, avoidTiles: avoid);
                if (fz == null)
                {
                    if (PairMissingIsFault) problems.Add($"roads (contracts R-T8): no pair of towns for the save case: {fixtureWhy}");
                    else
                    {
                        // The world has no eligible pair: the save case skips (its reload checks and the count below follow); R-T11 still
                        // looks for its own second pair.
                        saveSkip = fixtureWhy;
                        Log.Message($"{Tag}contract R-T8: SKIP no eligible pair: {fixtureWhy}");
                    }
                    return;
                }
                first = new ContractRig(fz, controlled: false);
                Lower();
                RoadContracts.TestRange = 1000f;
                RoadContracts.TestOnlyPair = fz.pair;
                first.Block();
                // X: paid, its road put back at once.
                RoadContract x = RoadContracts.Offer(c, fz.pair, now);
                if (x == null)
                {
                    problems.Add("roads (contracts R-T8): no first offer");
                    return;
                }
                xId = x.id;
                LayRoute(first, PlanFor(fz), null);
                RoadContracts.Judge(c, x, now);
                if (x.phase != RoadContractPhase.Done || !x.paid) problems.Add($"roads (contracts R-T8): the first contract is {x.phase} (paid {x.paid}) before the save");
                first.RestoreLinks();
                // Z: its whole road is laid, and it is not judged.
                RoadContract z = RoadContracts.Offer(c, fz.pair, now);
                if (z == null)
                {
                    problems.Add("roads (contracts R-T8): no second offer");
                    return;
                }
                zId = z.id;
                zTiles = PlanFor(fz);
                LayRoute(first, zTiles, null);
                if (z.edges.Count == 0 || !RoadContracts.Pending) problems.Add($"roads (contracts R-T8): the open contract has {z.edges.Count} links, pending {RoadContracts.Pending}");
                Log.Message($"{Tag}contracts live: {xId} paid, {zId} open with {z.edges.Count} links on {fz.payer.Settlement.Label}-{fz.other.Settlement.Label}");
            }

            public static void Notify_Reloaded()
            {
                if (!began) return;
                try
                {
                    Reloaded();
                }
                catch (Exception e)
                {
                    problems.Add($"roads (contracts live): {e.GetType().Name}: {e.Message} (after the reload)");
                }
            }

            private static void Reloaded()
            {
                LivingWorldComponent c = LivingWorldComponent.Instance;
                RoadState st = c.roadState;
                int now = Find.TickManager.TicksGame;
                if (saveSkip == null)
                {
                    RoadContract x = RoadContracts.ById(xId), z = RoadContracts.ById(zId);
                    if (x == null || z == null)
                    {
                        problems.Add($"roads (contracts R-T8): a contract is gone after the reload (x {x != null}, z {z != null})");
                        return;
                    }
                    // Baselines now: the statics were reset by the new component.
                    paid0 = RoadContracts.StatPaid;
                    named0 = DoneEntries(c, z.payerTownName, z.otherTownName);
                    deedText = "LW_RoadContract_Deed".Translate(z.payerTownName, z.otherTownName).Resolve();
                    deeds0 = DeedsWith(c, deedText);
                    var bad = new List<string>();
                    Chk(bad, "R-T8", !RoadContracts.Pending && z.Open && z.edges.Count > 0 && z.edgeCaravans.Count == z.edges.Count, $"after the reload the open contract is {z.phase} with {z.edges.Count} links, pending {RoadContracts.Pending}");
                    Chk(bad, "R-T8", x.phase == RoadContractPhase.Done && x.paid && named0 == 1, $"after the reload the first contract is {x.phase} (paid {x.paid}) with {named0} chronicle entries for its towns");
                    RoadContracts.TickCheck(c);
                    Chk(bad, "R-T8", z.Open, "the tick check judged an open contract that had no new link");
                    problems.AddRange(bad);
                    zBaselined = true;
                    // The road-complete contract is left to the component's own daily step (judged in Finish); its payment must not reach
                    // the world, so goodwill and fame go off again until the rigs are disposed.
                }
                // R-T11, part 2: due now, nobody calls an offer API.
                var avoid = new HashSet<int>(Live.UsedTiles());
                avoid.UnionWith(zTiles);
                if (Neighbourhood.Home != null) avoid.Add(Neighbourhood.Home.Tile.tileId);
                ContractFixture fw = FindContractPair(c, distinctFactions: true, avoidTiles: avoid);
                if (fw == null)
                {
                    // A world with too few friendly pairs has none: R-T11 is skipped (and R-T8's repeat check still runs). A pair the
                    // search did find must never be dropped.
                    if (lastFound) problems.Add("roads (contracts R-T11): skipped although a pair was found");
                    else if (!lastNoEligiblePair) problems.Add($"roads (contracts R-T11): no second pair, the search rejected the pairs for a reason that is not the world's: {fixtureWhy}");
                    else
                    {
                        secondSkip = fixtureWhy;
                        Log.Message($"{Tag}contract R-T11: SKIP no eligible pair: {fixtureWhy}");
                    }
                    // Lowering the tuning must always have a rig that puts it back on disposal (Finish); when R-T8 skipped too there is
                    // none, so the tuning stays as it was (Controlled compares it with the run's start values).
                    if (first != null) Lower();
                    return;
                }
                second = new ContractRig(fw, controlled: false);
                Lower();
                RoadContracts.TestRange = 1000f;
                RoadContracts.TestOnlyPair = fw.pair;
                Neighbourhood.TestSettledIn = true; // the run is over long before the colony's first days are
                second.Block();
                st.nextContractTick = now;
                secondPair = fw.pair;
                reloadTick = now;
                offered0 = RoadContracts.StatOffered;
                Settlement payer = fw.payer.Settlement, other = fw.other.Settlement;
                secondNames = $"{payer.Label} ({payer.Faction.Name})-{other.Label} ({other.Faction.Name})";
                Log.Message($"{Tag}contracts live: due now for the daily check: {secondNames}");
            }

            private static RoadContract SecondOffer(RoadState st) =>
                st.contracts.FirstOrDefault(k => k.PairKey == secondPair && k.offeredTick >= reloadTick);

            /// <summary>The search ran and made no offer: the next is roadCheckDays away, after the end of the run, so what stood against the
            /// pair is read within the hour.</summary>
            public static void Hourly()
            {
                if (second == null || searched != null) return;
                RoadState st = LivingWorldComponent.Instance?.roadState;
                if (st == null || st.nextContractTick == reloadTick || SecondOffer(st) != null) return;
                turned = AgainstPair();
                searched = RoadContracts.Summary();
                Log.Message($"{Tag}contracts live: the daily check passed over {secondNames}: {turned ?? "nothing in the world stands against the pair"}; {searched}");
            }

            /// <summary>What the world did to the second pair since it was found (<see cref="RoadContracts.IsCandidate"/> turns such a pair
            /// down rightly); null: nothing.</summary>
            private static string AgainstPair()
            {
                LivingWorldComponent c = LivingWorldComponent.Instance;
                Roads.SplitKey(secondPair, out int ida, out int idb);
                CompSettlementLife a = Roads.ActiveTown(ida), b = Roads.ActiveTown(idb);
                if (a == null || b == null) return "a town of the pair is gone";
                if (Tributaries.HeldFor(a.Settlement) != null || Tributaries.HeldFor(b.Settlement) != null) return "a town of the pair is held for the colony";
                Faction fa = a.Settlement.Faction, fb = b.Settlement.Faction;
                if (Roads.Hostile(c, fa, fb)) return $"{fa.Name} and {fb.Name} are at war";
                if (Roads.Hostile(c, fa, Faction.OfPlayer)) return $"{fa.Name} is hostile to the colony";
                if (Roads.Hostile(c, fb, Faction.OfPlayer)) return $"{fb.Name} is hostile to the colony";
                return null;
            }

            /// <summary>R-T8 after the reload: the open contract with its road laid was paid, once, by the component's own daily
            /// step.</summary>
            private static void JudgeReloaded(List<string> bad)
            {
                RoadContract z = RoadContracts.ById(zId);
                if (!zBaselined || z == null) return;
                LivingWorldComponent c = LivingWorldComponent.Instance;
                Chk(bad, "R-T8", z.phase == RoadContractPhase.Done && z.paid && RoadContracts.StatPaid == paid0 + 1, $"the daily step after the reload left the road-complete contract {z.phase} (paid {z.paid}, {RoadContracts.StatPaid - paid0} payments)");
                Chk(bad, "R-T8", DoneEntries(c, z.payerTownName, z.otherTownName) == named0 + 1, "the second contract is not chronicled once");
                Chk(bad, "R-T8", DeedsWith(c, deedText) == deeds0, "a deed was given for links no caravan is known to have made");
                // The silver, the treasury and the drop pod are not read here: the simulation moves the treasury every day and the pod
                // lands within the hour (R-T3 holds the debit and the pod to the exact amount).
            }

            /// <summary>After the R-T11 reading (a daily check may offer): one more daily check changes nothing of the paid
            /// contract.</summary>
            private static void RepeatDaily(List<string> bad)
            {
                RoadContract z = RoadContracts.ById(zId);
                if (!zBaselined || z == null) return;
                LivingWorldComponent c = LivingWorldComponent.Instance;
                RoadContracts.DailyCheck(c);
                Chk(bad, "R-T8", RoadContracts.StatPaid == paid0 + 1 && DoneEntries(c, z.payerTownName, z.otherTownName) == named0 + 1, "a repeated daily check paid again");
                contractCases++;
            }

            /// <summary>End of the run, before the controlled cases: the real daily check must have made the offer, unless the world turned
            /// against the pair before the search.</summary>
            public static IEnumerable<string> Finish()
            {
                var bad = new List<string>(problems);
                try
                {
                    if (!began) return bad;
                    JudgeReloaded(bad);
                    if (second == null && secondSkip == null)
                    {
                        bad.Add("roads (contracts R-T11): the scheduler case never started");
                        return bad;
                    }
                    if (second != null)
                    {
                        RoadState st = LivingWorldComponent.Instance.roadState;
                        RoadContract made = SecondOffer(st);
                        if (made == null && turned != null)
                        {
                            secondSkip = turned;
                            Log.Message($"{Tag}contract R-T11: SKIP the pair {secondNames} was no longer eligible at the search: {turned}");
                        }
                        else if (made == null)
                            bad.Add($"roads (contracts R-T11): the daily check made no offer on the due pair {secondNames}: "
                                + (searched != null ? "the search passed it over with nothing in the world against it; " + searched
                                    : $"no search ran (due at {st.nextContractTick}, now {Find.TickManager.TicksGame}); {RoadContracts.Summary()}"));
                        else
                        {
                            Chk(bad, "R-T11", RoadContracts.StatOffered == offered0 + 1, $"the offers rose by {RoadContracts.StatOffered - offered0}, not one");
                            Chk(bad, "R-T11", !made.Open || ContractLetters(made.id).Count == 1, "the open offer has no letter on the stack");
                            Log.Message($"{Tag}contracts live: the daily check offered {made.payerTownName} pays {made.amount} for {made.otherTownName} ({made.phase})");
                        }
                    }
                    RepeatDaily(bad);
                    if (second != null && secondSkip == null) contractCases++;
                }
                finally
                {
                    Neighbourhood.TestSettledIn = false;
                    second?.Dispose();
                    second = null;
                    first?.Dispose();
                    first = null;
                }
                return bad;
            }
        }

        // ---- Live caravans (normal plan) ----

        /// <summary>Four temporary-colonist caravans through the real click path, watched hourly, milestones due before deadlines
        /// (unset-up, lost, timed-out fail the run); judged cases removed at once; needs ≥4 days (halfway save in the middle).</summary>
        private static class Live
        {
            private sealed class Case
            {
                public string name;
                public readonly List<string> pawnIds = new List<string>();
                public PlanetTile start, dest;
                public RoadDef def;
                public List<int> route = new List<int>();
                public bool started, retired;
                public int startTick, jobId;
                public string verdict, problem;
                // dirt: held at link 1, put into its travelling phase for the save, compared after the reload
                public bool held, snapped;
                public Progress saved, loaded;
                // stone
                public int blocksGiven, expectedPaid;
                // waiting
                public bool waited, blocksAdded;
                public int waitIndex, blocksAddedTick;
            }

            private const int Day = GenDate.TicksPerDay;
            /// <summary>Time a case may take to reach each of its milestones (a night's rest and a few days' walks included).</summary>
            private const int Allowance = Day * 2;

            private static readonly Case dirt = new Case { name = "dirt" }, stone = new Case { name = "stone" },
                waiting = new Case { name = "waiting" }, ordered = new Case { name = "ordered" };
            private static readonly Case[] all = { dirt, stone, waiting, ordered };
            private static bool inited, reloaded;
            private static int reloadTick;
            /// <summary>The stone fixture's pre-laid link and what it was before (restored in <see cref="Finish"/>).</summary>
            private static (int a, int b, RoadDef was)? prelaid;

            private static bool Applies => AutoTest.Days >= 4;

            /// <summary>The tiles of the live road cases' routes (the contract cases keep their own roads clear of them).</summary>
            public static IEnumerable<int> UsedTiles()
            {
                foreach (Case k in all)
                    foreach (int t in k.route) yield return t;
            }

            private static Caravan CaravanOf(Case k)
            {
                if (k.pawnIds.Count == 0) return null;
                foreach (Caravan c in Find.WorldObjects.Caravans)
                    foreach (Pawn p in c.PawnsListForReading)
                        if (p.ThingID == k.pawnIds[0]) return c;
                return null;
            }

            /// <summary>What became of the colonist whose caravan is gone: a fixture that starved reads differently from a caravan the mod lost.</summary>
            private static string Fate(Case k)
            {
                Pawn p = Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(x => x.ThingID == k.pawnIds[0])
                    ?? Find.Maps.SelectMany(m => m.mapPawns.AllPawns).FirstOrDefault(x => x.ThingID == k.pawnIds[0]);
                if (p == null) return "its colonist is neither in the world nor on a map";
                string health = string.Join(", ", p.health.hediffSet.hediffs.Select(h => $"{h.def.defName} {h.Severity:F2}"));
                return $"its colonist {p.LabelShort} is {(p.Dead ? "dead" : "alive, faction " + (p.Faction?.Name ?? "none"))}, health: {(health.Length == 0 ? "nothing" : health)}";
            }

            /// <summary>Nobody manages the fixtures, and their meals do not last to the save of a long run (they starved from day 6 on). Only those
            /// who starve are fed: the others eat their own meals, so the caravans weigh what they did.</summary>
            private static void Feed(Case k)
            {
                if (!Open(k) || !(CaravanOf(k) is Caravan c)) return;
                foreach (Pawn p in c.PawnsListForReading)
                {
                    if (p.needs?.food == null || !p.needs.food.Starving) continue;
                    p.needs.food.CurLevelPercentage = 1f;
                    Log.Message($"{Tag}live {k.name}: {p.LabelShort} had nothing left to eat and was fed");
                }
            }

            private static string Why(Case k) => Roads.CancelledJobs.TryGetValue(k.jobId, out string why) ? why : "no record";

            private static string State(Case k)
            {
                Caravan c = CaravanOf(k);
                CompRoadBuilder comp = c?.GetComponent<CompRoadBuilder>();
                return c == null ? "no caravan" : comp == null ? "no comp" : comp.HasJob ? $"{comp.Phase} at link {comp.JobIndex}/{comp.JobEdges}, moving {c.pather.Moving}" : "no job";
            }

            private static string Mass(Caravan c) => $"mass {c.MassUsage:F1} of {c.MassCapacity:F1} kg";

            /// <summary>For a case that ran out of time: what the walk was doing (cost of the hop, where the pather is going, how far it
            /// has to go, what stops it).</summary>
            private static string Diagnose(Case k, Caravan c, CompRoadBuilder comp)
            {
                Caravan_PathFollower pather = c.pather;
                IReadOnlyList<int> tiles = comp.JobTiles;
                int next = tiles != null && comp.JobIndex + 1 < tiles.Count ? tiles[comp.JobIndex + 1] : -1;
                string hop = "?";
                if (next >= 0 && Roads.Surface() is PlanetLayer surface)
                    hop = $"{Caravan_PathFollower.CostToMove(c, c.Tile, new PlanetTile(next, surface))} ticks";
                return $"caravan at {c.Tile.tileId}, link target {next}, hop costs {hop}, pather destination {pather.Destination.tileId} next tile {pather.nextTile.tileId} "
                    + $"cost left {pather.nextTileCostLeft:F0}/{pather.nextTileCostTotal:F0}, path nodes left {pather.curPath?.NodesLeftCount.ToString() ?? "none"}, "
                    + $"paused {pather.Paused}, cantMove {c.CantMove}, nightResting {c.NightResting}, owned move {comp.JobOwnsMove}, {Mass(c)}, ticks per move {c.TicksPerMove}, "
                    + $"route {string.Join(">", k.route)}";
            }

            /// <summary>The case is over (judged or failed): its job is cancelled and the caravan leaves the world (and the storyteller's
            /// reach).</summary>
            private static void Retire(Case k)
            {
                if (k.retired) return;
                k.retired = true;
                Caravan c = CaravanOf(k);
                if (c == null || c.Destroyed) return;
                c.GetComponent<CompRoadBuilder>()?.Cancel(stopOwnMovement: true, null);
                DisposeCaravan(c);
            }

            private static void Fail(Case k, string why)
            {
                if (k.problem != null || k.verdict != null) return;
                k.problem = why;
                liveProblems.Add($"roads (live {k.name}): {why}");
                Retire(k);
            }

            private static void Pass(Case k, string how)
            {
                k.verdict = how;
                Log.Message($"{Tag}live {k.name}: {how}");
                Retire(k);
            }

            private static bool Open(Case k) => k.verdict == null && k.problem == null;

            /// <summary>Right before the halfway save: the dirt job (held at link 1) goes into its travelling phase; the waiting job must
            /// be waiting.</summary>
            public static void Notify_BeforeSave()
            {
                if (!Applies || !LivingWorldMod.Settings.roads) return;
                if (!inited)
                {
                    liveProblems.Add("roads (live): the live caravan cases had not started when the halfway save came");
                    return;
                }
                if (Open(dirt))
                {
                    Caravan c = CaravanOf(dirt);
                    CompRoadBuilder comp = c?.GetComponent<CompRoadBuilder>();
                    if (comp == null || !comp.HasJob || !dirt.held || comp.Phase != RoadPhase.Working) Fail(dirt, $"no held working job at the halfway save ({State(dirt)})");
                    else
                    {
                        comp.TestHold = false;
                        if (!comp.Test_CompleteLinkNow() || comp.Phase != RoadPhase.Travelling || !c.pather.Moving || !comp.JobOwnsMove)
                            Fail(dirt, $"could not put the held job into its travelling phase for the save ({State(dirt)})");
                        else
                        {
                            dirt.saved = Progress.Of(c, comp);
                            dirt.snapped = true;
                            Log.Message($"{Tag}live dirt: job {comp.JobId} saved while travelling: {dirt.saved}");
                        }
                    }
                }
                if (Open(waiting))
                {
                    CompRoadBuilder comp = CaravanOf(waiting)?.GetComponent<CompRoadBuilder>();
                    if (comp == null || !waiting.waited || !comp.HasJob || comp.Phase != RoadPhase.WaitingForMaterials) Fail(waiting, $"not waiting for materials at the halfway save ({State(waiting)})");
                }
            }

            /// <summary>The game is back from the reload (nothing has ticked): the saved dirt job must be where it was saved.</summary>
            public static void Notify_Reloaded()
            {
                reloaded = true;
                reloadTick = Find.TickManager.TicksGame;
                if (!Applies || !inited || !Open(dirt) || !dirt.snapped) return;
                Caravan c = CaravanOf(dirt);
                CompRoadBuilder comp = c?.GetComponent<CompRoadBuilder>();
                if (comp == null || !comp.HasJob) Fail(dirt, "the job did not survive the reload");
                else
                {
                    dirt.loaded = Progress.Of(c, comp);
                    if (dirt.loaded.tile != dirt.saved.tile || dirt.loaded.index != dirt.saved.index || dirt.loaded.phase != RoadPhase.Travelling || !c.pather.Moving)
                        Fail(dirt, $"after the reload the job is {dirt.loaded} (moving {c.pather.Moving}), it was saved as {dirt.saved}");
                }
            }

            public static void Hourly()
            {
                if (!Applies || !Roads.Active || Find.CurrentMap == null || Neighbourhood.Home == null) return;
                try
                {
                    if (!inited) Init();
                    foreach (Case k in all)
                    {
                        Feed(k);
                        Update(k);
                    }
                }
                catch (Exception e)
                {
                    liveProblems.Add($"roads (live): {e.GetType().Name}: {e.Message}");
                    foreach (Case k in all) Fail(k, "the live cases stopped on an exception");
                }
            }

            private static void Init()
            {
                inited = true;
                LivingWorldTuningDef t = Tuning.T;
                savedTuning = t;
                savedWork = t.roadWorkPerEdge;
                t.roadWorkPerEdge = 9000f; // the test's own pace: a link in a few hours, so the short roads end inside the run
                PlanetLayer surface = Find.WorldGrid.Surface;
                var used = new HashSet<int>();
                Setup(dirt, surface, used, LWRoadDefOf.DirtRoad, 6, 10, 1);
                Setup(stone, surface, used, LWRoadDefOf.StoneRoad, 2, 2, 2);
                Setup(waiting, surface, used, LWRoadDefOf.StoneRoad, 2, 2, 1);
                Setup(ordered, surface, used, LWRoadDefOf.DirtRoad, 3, 6, 1);
            }

            private static void Setup(Case k, PlanetLayer surface, HashSet<int> used, RoadDef def, int minEdges, int maxEdges, int pawnCount)
            {
                k.def = def;
                if (!FindJobSites(surface, minEdges, maxEdges, used, out k.start, out k.dest))
                {
                    Fail(k, $"no sites for the fixture ({minEdges}-{maxEdges} links of bare land from the colony)");
                    return;
                }
                var pawns = new List<Pawn>();
                for (int i = 0; i < pawnCount; i++)
                {
                    Pawn p = TempColonist();
                    if (p != null) pawns.Add(p);
                }
                if (pawns.Count < pawnCount)
                {
                    Fail(k, "not enough construction-capable temporary colonists for the fixture");
                    return;
                }
                if (k == stone)
                {
                    // Two carriers with different kinds of block, neither enough for the road but together over it, light enough that the
                    // caravan is not immobilised by mass (a granite block weighs 1.25 kg, a pawn carries 35 kg with its meals and gear).
                    int each = Tuning.T.roadStoneBlocksPerEdge * 3 / 5;
                    Give(pawns[0], ThingDefOf.BlocksGranite, each);
                    Give(pawns[1], DefDatabase<ThingDef>.GetNamed("BlocksSandstone"), each);
                    k.blocksGiven = each * 2;
                }
                foreach (Pawn p in pawns)
                {
                    // A random pawn's weapon and clothes are part of the caravan's mass; the fixtures must not depend on them.
                    p.equipment?.DestroyAllEquipment();
                    p.apparel?.DestroyAll();
                    k.pawnIds.Add(p.ThingID);
                }
                MakeCaravan(k.start, pawns.ToArray());
            }

            private static void Update(Case k)
            {
                if (!Open(k) || k.retired) return;
                Caravan c = CaravanOf(k);
                if (c == null || c.Destroyed)
                {
                    Fail(k, $"the caravan is gone before the case was judged: {Fate(k)}");
                    return;
                }
                CompRoadBuilder comp = c.GetComponent<CompRoadBuilder>();
                if (comp == null)
                {
                    Fail(k, "the caravan has no road builder comp");
                    return;
                }
                if (!k.started) StartCase(k, c, comp);
                else if (k == dirt) UpdateDirt(k, c, comp);
                else if (k == stone) UpdateStone(k, c, comp);
                else if (k == waiting) UpdateWaiting(k, c, comp);
                else UpdateOrdered(k, c, comp);
            }

            private static void StartCase(Case k, Caravan caravan, CompRoadBuilder comp)
            {
                if (caravan.pather.Moving || caravan.Tile != k.start)
                {
                    Fail(k, "the caravan is not standing at its start tile");
                    return;
                }
                if (caravan.ImmobilizedByMass)
                {
                    Fail(k, $"the fixture caravan is immobilised by mass ({Mass(caravan)}), it could never walk");
                    return;
                }
                if (k == stone)
                {
                    // The first link of the road is stone already: it is walked over, not paid for.
                    var tiles = new List<int>();
                    if (Roads.PlanRoute(k.start, k.dest, 30, tiles, out RouteReject _) && tiles.Count == 3)
                    {
                        // Laid for the fixture only: its ledger entry has no claim and is not the player's, so nothing would ever age it
                        // out; Finish puts the link back as it was.
                        RoadDef was = Roads.RoadBetween(tiles[0], tiles[1]);
                        if (Roads.LaySegment(tiles[0], tiles[1], LWRoadDefOf.StoneRoad) == LayResult.Changed) prelaid = (tiles[0], tiles[1], was);
                    }
                }
                if (!comp.OnTargetChosen(k.def, k.start, new GlobalTargetInfo(k.dest)) || !comp.HasJob)
                {
                    Fail(k, "the click path did not start a job");
                    return;
                }
                k.started = true;
                k.startTick = Find.TickManager.TicksGame;
                k.jobId = comp.JobId;
                k.route = new List<int>(comp.JobTiles);
                if (k == stone)
                    for (int i = 0; i + 1 < k.route.Count; i++)
                        if (Roads.Need(k.route[i], k.route[i + 1], LWRoadDefOf.StoneRoad) == EdgeNeed.Needs) k.expectedPaid += Tuning.T.roadStoneBlocksPerEdge;
                if (k == stone && k.expectedPaid != Tuning.T.roadStoneBlocksPerEdge) Fail(k, $"the fixture expects to pay {k.expectedPaid} blocks, not one link's worth");
                Log.Message($"{Tag}live {k.name}: job {comp.JobId} over {comp.JobEdges} links of {k.def.defName}, {k.pawnIds.Count} colonists, {CompRoadBuilder.StoneBlocksOwned(caravan)} blocks, expected to pay {k.expectedPaid}");
            }

            private static bool TimedOut(Case k) => Find.TickManager.TicksGame - k.startTick > Allowance;

            /// <summary>Held at link 1 until the halfway save (see <see cref="Notify_BeforeSave"/>); after the reload it must really move
            /// on.</summary>
            private static void UpdateDirt(Case k, Caravan c, CompRoadBuilder comp)
            {
                if (!comp.HasJob)
                {
                    Fail(k, $"the job ended ({(Roads.FinishedJobs.Contains(k.jobId) ? "finished before the halfway save" : "cancelled: " + Why(k))})");
                    return;
                }
                if (comp.JobId != k.jobId)
                {
                    Fail(k, "the job's id changed");
                    return;
                }
                if (!reloaded)
                {
                    if (k.held) return;
                    if (comp.JobIndex >= 1 && comp.Phase == RoadPhase.Working)
                    {
                        comp.TestHold = true;
                        k.held = true;
                        Log.Message($"{Tag}live dirt: held working at link {comp.JobIndex}/{comp.JobEdges} until the halfway save");
                    }
                    else if (TimedOut(k)) Fail(k, $"never reached link 1 in the working phase ({State(k)})");
                    return;
                }
                if (!k.snapped)
                {
                    Fail(k, "no job was saved while travelling, so none crossed the reload");
                    return;
                }
                Progress now = Progress.Of(c, comp);
                if (comp.JobIndex < k.saved.index) Fail(k, $"the job went back from link {k.saved.index} to {comp.JobIndex} across the reload");
                else if (Progress.Advanced(k.loaded, now)) Pass(k, $"saved travelling, after the reload {k.loaded} → {now}");
                else if (Find.TickManager.TicksGame - reloadTick > Allowance) Fail(k, $"no progress in {Allowance / (double)Day:F1} days after the reload ({k.loaded} → {now}, moving {c.pather.Moving})");
            }

            /// <summary>Must finish, pay exactly one link's blocks and leave stone links all along the road.</summary>
            private static void UpdateStone(Case k, Caravan c, CompRoadBuilder comp)
            {
                if (comp.HasJob)
                {
                    if (TimedOut(k)) Fail(k, $"not finished in time ({State(k)}, {k.blocksGiven - CompRoadBuilder.StoneBlocksOwned(c)} blocks paid; {Diagnose(k, c, comp)})");
                    return;
                }
                if (!Roads.FinishedJobs.Contains(k.jobId))
                {
                    Fail(k, $"the job ended without finishing ({Why(k)})");
                    return;
                }
                int paid = k.blocksGiven - CompRoadBuilder.StoneBlocksOwned(c);
                if (paid != k.expectedPaid)
                {
                    Fail(k, $"paid {paid} blocks, expected {k.expectedPaid}");
                    return;
                }
                RoadState st = Roads.State;
                int playerEdges = 0;
                for (int i = 0; i + 1 < k.route.Count; i++)
                {
                    if (st.Edge(Roads.EdgeKey(k.route[i], k.route[i + 1])) is RoadEdge e && e.player) playerEdges++;
                    if ((Roads.RoadBetween(k.route[i], k.route[i + 1])?.priority ?? 0) < LWRoadDefOf.StoneRoad.priority)
                    {
                        Fail(k, $"link {i} is not stone");
                        return;
                    }
                }
                if (playerEdges != k.expectedPaid / Tuning.T.roadStoneBlocksPerEdge) Fail(k, $"{playerEdges} links belong to the player, {k.expectedPaid / Tuning.T.roadStoneBlocksPerEdge} were paid for");
                else Pass(k, $"finished, paid {paid} blocks for {playerEdges} link(s)");
            }

            /// <summary>Waits for materials before the save, still waits after the reload, then the blocks come, exactly one link is paid
            /// and the job goes on.</summary>
            private static void UpdateWaiting(Case k, Caravan c, CompRoadBuilder comp)
            {
                if (!comp.HasJob)
                {
                    Fail(k, $"the job ended ({(Roads.FinishedJobs.Contains(k.jobId) ? "finished without any blocks" : "cancelled: " + Why(k))})");
                    return;
                }
                if (!k.waited)
                {
                    if (comp.Phase == RoadPhase.WaitingForMaterials)
                    {
                        k.waited = true;
                        k.waitIndex = comp.JobIndex;
                        if (Roads.Need(k.route[k.waitIndex], k.route[k.waitIndex + 1], LWRoadDefOf.StoneRoad) != EdgeNeed.Needs) Fail(k, "the link was laid without the blocks");
                        else Log.Message($"{Tag}live waiting: waiting for materials at link {k.waitIndex}");
                    }
                    else if (TimedOut(k)) Fail(k, $"never reached the material wait ({State(k)})");
                    return;
                }
                if (!reloaded)
                {
                    if (comp.Phase != RoadPhase.WaitingForMaterials || comp.JobIndex != k.waitIndex) Fail(k, $"left the material wait without any materials ({State(k)})");
                    return;
                }
                if (!k.blocksAdded)
                {
                    if (comp.Phase != RoadPhase.WaitingForMaterials || comp.JobIndex != k.waitIndex)
                    {
                        Fail(k, $"after the reload the job is {comp.Phase} at link {comp.JobIndex}, it was waiting at link {k.waitIndex}");
                        return;
                    }
                    k.blocksAdded = true;
                    k.blocksAddedTick = Find.TickManager.TicksGame;
                    k.blocksGiven = Tuning.T.roadStoneBlocksPerEdge;
                    Give(c.PawnsListForReading[0], ThingDefOf.BlocksGranite, k.blocksGiven);
                    return;
                }
                if (Roads.Need(k.route[k.waitIndex], k.route[k.waitIndex + 1], LWRoadDefOf.StoneRoad) == EdgeNeed.Satisfied)
                {
                    int left = CompRoadBuilder.StoneBlocksOwned(c);
                    bool resumed = comp.Phase != RoadPhase.WaitingForMaterials || comp.JobIndex != k.waitIndex;
                    if (left != 0) Fail(k, $"{left} of {k.blocksGiven} blocks left after one link was laid (should be none)");
                    else if (!resumed) Fail(k, "the link was laid but the job stayed in the material wait");
                    else Pass(k, $"waited across the reload, paid one link, went on as {comp.Phase}");
                }
                else if (Find.TickManager.TicksGame - k.blocksAddedTick > Day)
                    Fail(k, $"the blocks were there for a day and no link was paid for ({State(k)}, blocks {CompRoadBuilder.StoneBlocksOwned(c)}, someone can work {CompRoadBuilder.HasWorker(c)}, "
                        + $"{string.Join("; ", c.PawnsListForReading.Select(p => $"{p.LabelShort}: downed {p.Downed}, mental state {p.MentalStateDef?.defName ?? "none"}, {string.Join(", ", p.health.hediffSet.hediffs.Select(h => h.def.defName))}"))}; {Diagnose(k, c, comp)})");
            }

            /// <summary>An ordinary move order ends the job at once (not at the comp's next step) and leaves the caravan its own
            /// walk.</summary>
            private static void UpdateOrdered(Case k, Caravan c, CompRoadBuilder comp)
            {
                if (!comp.HasJob)
                {
                    Fail(k, $"the job ended before the order ({Why(k)})");
                    return;
                }
                if (comp.Phase != RoadPhase.Working)
                {
                    if (Find.TickManager.TicksGame - k.startTick > Day / 2) Fail(k, $"never in the working phase ({State(k)})");
                    return;
                }
                // The player sends it somewhere else: a neighbouring tile that is not on the road.
                PlanetLayer surface = Find.WorldGrid.Surface;
                var around = new List<PlanetTile>();
                surface.GetTileNeighbors(c.Tile, around);
                PlanetTile orderTile = PlanetTile.Invalid;
                foreach (PlanetTile n in around)
                    if (!k.route.Contains(n.tileId) && Roads.Buildable(surface, c.Tile.tileId, n.tileId))
                    {
                        orderTile = n;
                        break;
                    }
                if (!orderTile.Valid || !c.pather.StartPath(orderTile, null, repathImmediately: true))
                {
                    Fail(k, "no tile beside the road to send it to, or the order was refused");
                    return;
                }
                if (comp.HasJob) Fail(k, "the job survived an ordinary move order");
                else if (Why(k) != "LW_Roads_Cancelled_Ordered") Fail(k, $"the job ended as '{Why(k)}', not as an ordinary move order");
                else if (!c.pather.Moving && c.Tile != orderTile) Fail(k, "the caravan's own order was stopped along with the job");
                else Pass(k, "an ordinary move order ended the job and kept the caravan's own walk");
            }

            /// <summary>End of the run: every case must have been judged; the test pace is put back and nothing is left in the
            /// world.</summary>
            public static IEnumerable<string> Finish()
            {
                var bad = new List<string>();
                if (savedTuning != null)
                {
                    savedTuning.roadWorkPerEdge = savedWork;
                    savedTuning = null;
                }
                if (prelaid is { } link)
                {
                    Roads.RestoreLink(link.a, link.b, link.was);
                    prelaid = null;
                }
                if (!LivingWorldMod.Settings.roads) return bad;
                if (!Applies)
                {
                    Log.Message($"{Tag}live caravan cases need a run of at least 4 days (this one is {AutoTest.Days}): not run");
                    return bad;
                }
                if (!inited)
                {
                    bad.Add("roads (live): the live caravan cases never started");
                    return bad;
                }
                foreach (Case k in all)
                {
                    if (Open(k)) bad.Add($"roads (live {k.name}): not judged by the end of the run ({State(k)})");
                    Log.Message($"{Tag}live {k.name} at the end: {k.verdict ?? k.problem ?? "open"}");
                    Retire(k);
                }
                return bad;
            }
        }
    }

    /// <summary>Road-test caravans get no storyteller targets — incidents open dialogs/world view and none work headless (hang: war band
    /// interception) — applied by <c>LivingWorldStartup</c> when armed, not as <c>[HarmonyPatch]</c> (patches every game).</summary>
    public static class Patch_Storyteller_NoRoadTestCaravans
    {
        public static void Apply(Harmony harmony) =>
            harmony.Patch(AccessTools.PropertyGetter(typeof(Storyteller), nameof(Storyteller.AllIncidentTargets)),
                postfix: new HarmonyMethod(typeof(Patch_Storyteller_NoRoadTestCaravans), nameof(Postfix)));

        public static void Postfix(List<IIncidentTarget> __result)
        {
            if (AutoTest.Active) __result?.RemoveAll(t => t is Caravan c && RoadChecks.IsTestCaravan(c));
        }
    }
}
