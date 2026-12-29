using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Frontier census observer (specs/frontier-census-plan.md): measurement only, zero perturbation.
    /// Delegates live paired runs to FrontierYears. The older LIVINGWORLD_FRONTIER_CENSUS=1
    /// dry run serves plans life and stress. Its stubs draw no RNG,
    /// launch no parties, write no save keys, allocate no gameplay IDs and mutate no simulation state: CanFound's
    /// diagnostic counters are saved and restored around every census pass, and the daily stub search reads the
    /// territory snapshot only. Without a census request Register() registers nothing.
    /// </summary>
    internal static class FrontierCensus
    {
        // ---- wiring ----------------------------------------------------------------------------------------

        public static void Register()
        {
            if (FrontierYears.Requested)
            {
                FrontierYears.Register();
                return;
            }
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_FRONTIER_CENSUS") != "1") return;
            AutoTest.OnBegin.Add(AssertSetup);
            AutoTest.OnWorldReady.Add(WorldGenCensus);
            AutoTest.Hourly.Add(HourlySample);
            AutoTest.Checks.Add(EndOfRun);
        }

        public static string Seed => Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") ?? "livingworld";

        private static void Report(string line) =>
            Log.Message($"[LivingWorld:frontier] seed={Seed} tick={Find.TickManager.TicksGame} {line}");

        // ---- state ------------------------------------------------------------------------------------------

        private static bool setupDone, worldgenDone, day30Done;
        private static string setupProblem;
        private static string censusProblem;

        // C3 (live days only: WorldHistory.Generate calls comp.DailyStep under SimClock.InHistory, so history days
        // are skipped and the live count stays honest).
        private static int liveDays, lastLiveDay = -1;
        private static int c3Eligible, c3SenderDays, c3StubSearches, c3StubFound;
        private static readonly Dictionary<SplitDisposition, int> bucketEligible = new Dictionary<SplitDisposition, int>();
        private static readonly Dictionary<SplitDisposition, int> bucketTotal = new Dictionary<SplitDisposition, int>();

        // C5b.
        private static long peakParties;

        // C1/C2 scratch.
        private static readonly List<PlanetTile> legal30 = new List<PlanetTile>();
        private static readonly List<Settlement> towns = new List<Settlement>();
        private static readonly HashSet<int> ruinIds = new HashSet<int>();
        private static readonly List<Faction> legalFactions = new List<Faction>();
        private static readonly List<CompSettlementLife> senderTowns = new List<CompSettlementLife>();
        private static readonly HashSet<Faction> senderFactions = new HashSet<Faction>();

        // Stub-search scratch (census-owned; never handed to production code).
        private static readonly List<PlanetTile> flood = new List<PlanetTile>(8192);
        private static readonly List<PlanetTile> band = new List<PlanetTile>(4096);
        private static readonly List<PlanetTile> passing = new List<PlanetTile>(64);
        private static readonly Dictionary<int, DestroyedSettlement> ruins = new Dictionary<int, DestroyedSettlement>();
        private static readonly List<(bool vacant, float rank, int id)> ranked = new List<(bool, float, int)>(64);

        // C5a scratch.
        private static readonly HashSet<int> flood80 = new HashSet<int>();
        private static readonly HashSet<int> flood80Truth = new HashSet<int>();

        // ---- setup --------------------------------------------------------------------------------------------

        private static void AssertSetup()
        {
            if (setupDone) return;
            setupDone = true;
            try
            {
                LivingWorldSettings s = LivingWorldMod.Settings;
                LivingWorldSettings stored = LivingWorldMod.Stored;
                WorldInfo info = Find.World?.info;
                string seedEnv = Environment.GetEnvironmentVariable("LIVINGWORLD_SEED");
                string expectSeed = seedEnv ?? "livingworld";
                Report($"setup days={AutoTest.Days} plan={AutoTest.Plan} traffic={s.worldTraffic} visitors={(s.npcVisitors ? "on" : "off")} " +
                    $"history={stored.historyYears} coverage={info?.planetCoverage ?? -1f} difficulty={Find.Storyteller?.difficultyDef?.defName} " +
                    $"storyteller={Find.Storyteller?.def?.defName} cap={s.maxParties} warBandMaxHours={stored.warBandMaxHours} merchantMaxHours={stored.merchantMaxHours}");
                List<string> problems = new List<string>();
                if (info == null || info.seedString != expectSeed) problems.Add($"seed {info?.seedString} != {expectSeed}");
                if (AutoTest.Plan == "stress")
                {
                    // Stress asserts relax to seed + coverage only (plan section 1).
                    if (info != null && !Mathf.Approximately(info.planetCoverage, 1f)) problems.Add($"coverage {info.planetCoverage} != 1");
                }
                else
                {
                    if (s.worldTraffic != WorldTraffic.Busy) problems.Add($"traffic {s.worldTraffic} != Busy");
                    if (!s.npcVisitors) problems.Add("visitors off");
                    if (s.maxParties != 40) problems.Add($"cap {s.maxParties} != 40");
                    if (stored.warBandMaxHours != 48f || stored.merchantMaxHours != 48f)
                        problems.Add($"travel limits {stored.warBandMaxHours}/{stored.merchantMaxHours} != 48/48");
                    if (info != null && !Mathf.Approximately(info.planetCoverage, 0.3f)) problems.Add($"coverage {info.planetCoverage} != 0.3");
                    if (Find.Storyteller?.def != StorytellerDefOf.Cassandra || Find.Storyteller?.difficultyDef?.defName != "Peaceful")
                        problems.Add("storyteller/difficulty not Cassandra/Peaceful");
                    if (stored.historyYears != 2) problems.Add($"history {stored.historyYears} != 2");
                }
                if (problems.Count > 0) setupProblem = "setup: " + string.Join("; ", problems);
            }
            catch (Exception e)
            {
                setupProblem = "setup failed: " + e.Message;
                Log.Error("[LivingWorld:frontier] setup failed: " + e);
            }
        }

        // ---- world gen (C1 + C5a) -----------------------------------------------------------------------------

        private static void WorldGenCensus(World world)
        {
            if (worldgenDone) return;
            worldgenDone = true;
            try { C1("worldgen"); }
            catch (Exception e) { NoteFailure("c1 worldgen", e); }
            try { C5aRoutes(); }
            catch (Exception e) { NoteFailure("c5a route", e); }
            // The flood probe resolves the D3 cap on the widest world (plan section 5): stress only (coverage 1.0).
            if (Find.World?.info != null && Find.World.info.planetCoverage >= 0.99f)
            {
                try { C5aFlood(); }
                catch (Exception e) { NoteFailure("c5a flood", e); }
            }
        }

        private static void NoteFailure(string what, Exception e)
        {
            if (censusProblem == null) censusProblem = $"{what} failed: {e.Message}";
            Log.Error($"[LivingWorld:frontier] {what} failed: {e}");
        }

        // ---- hourly (day30 C1+C2, C5b) ------------------------------------------------------------------------

        private static void HourlySample()
        {
            if (SimClock.InHistory) return;
            try
            {
                int count = WorldParty.All.Count;
                if (count > peakParties) peakParties = count;
                // R6: total occupancy is reported, not judged — political parties (settlers, war bands, envoys)
                // lawfully fill the map past the peaceful ceiling up to the npc cap. The peaceful invariant is
                // enforced at dispatch (PartyBudget.CanLaunchPeaceful stops at the ceiling) and reported as
                // StatPeacefulChecks (checks passed, N7); the old all-party sample counter counted legal political admissions.
                if (!day30Done && !SimClock.InHistory && Find.TickManager.TicksGame >= 30 * GenDate.TicksPerDay)
                {
                    day30Done = true;
                    C1("day30");
                    C2();
                }
                DailyCensus();
            }
            catch (Exception e) { NoteFailure("hourly", e); }
        }

        // ---- C1: empty land inventory --------------------------------------------------------------------------

        private static void C1(string when)
        {
            var grid = Find.WorldGrid;
            PlanetLayer surface = grid.Surface;
            CollectTowns(surface);
            ruinIds.Clear();
            foreach (DestroyedSettlement r in Find.WorldObjects.DestroyedSettlements)
                if (!r.HasMap && Territory.LayerOf(r.Tile) == surface) ruinIds.Add(r.Tile.tileId);
            // Legal factions: comp.factionStates in order, first hit wins (empty before the first tick, e.g. at world
            // gen: fall back to the same criterion over FactionManager, documented in notes.md).
            legalFactions.Clear();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp != null)
                foreach (FactionState fs in comp.factionStates)
                {
                    Faction f = fs.faction;
                    if (f == null || f.defeated || !FactionState.IsSimulated(f)) continue;
                    legalFactions.Add(f);
                }
            if (legalFactions.Count == 0)
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                    if (f != null && !f.defeated && FactionState.IsSimulated(f)) legalFactions.Add(f);

            int[,] counts = new int[6, 5]; // per band: passable / legal / ruin / occupied / colonyReach
            legal30.Clear();
            var old = (Territory.StatChecks, Territory.StatRejected);
            try
            {
                Span<Tile> tiles = CollectionsMarshal.AsSpan(surface.Tiles);
                int size = surface.TilesCount;
                for (int id = 0; id < size; id++)
                {
                    Tile tile = tiles[id];
                    if (tile.hilliness == Hilliness.Impassable || tile.PrimaryBiome.impassable) continue;
                    PlanetTile t = new PlanetTile(id, surface);
                    float nearest = float.MaxValue;
                    foreach (Settlement s in towns)
                    {
                        float d = grid.ApproxDistanceInTiles(t, s.Tile);
                        if (d < nearest) nearest = d;
                    }
                    int band;
                    if (nearest < 10f) continue; // below the first band: context only, not counted
                    else if (nearest < 20f) band = 0;
                    else if (nearest < 30f) band = 1;
                    else if (nearest < 40f) band = 2;
                    else if (nearest < 60f) band = 3;
                    else if (nearest < 80f) band = 4;
                    else band = 5;
                    bool legal = false;
                    foreach (Faction f in legalFactions)
                        if (Territory.CanFound(f, t)) { legal = true; break; }
                    bool ruin = ruinIds.Contains(id);
                    bool occupied = Find.WorldObjects.AnyWorldObjectAt(t) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t);
                    bool reach = Territory.InColonyReachPublic(t);
                    counts[band, 0]++;
                    if (legal) counts[band, 1]++;
                    if (ruin) counts[band, 2]++;
                    if (occupied) counts[band, 3]++;
                    if (reach) counts[band, 4]++;
                    if (band >= 2 && legal) legal30.Add(t);
                }
            }
            finally { (Territory.StatChecks, Territory.StatRejected) = old; }

            int legalAll = 0, legal30Sum = 0;
            for (int b = 0; b < 6; b++) { legalAll += counts[b, 1]; if (b >= 2) legal30Sum += counts[b, 1]; }
            string line = $"{when} c1 rootTiles={surface.TilesCount} settlements={towns.Count} bands={Band(counts, -1)}";
            string[] names = { "b10-20", "b20-30", "b30-40", "b40-60", "b60-80", "b80-" };
            for (int b = 0; b < 6; b++) line += $" {names[b]}={Band(counts, b)}";
            Report(line + $" legal30={legal30Sum} legalAll={legalAll}");
        }

        private static string Band(int[,] counts, int band)
        {
            if (band < 0)
            {
                int p = 0, l = 0, r = 0, o = 0, c = 0;
                for (int b = 0; b < 6; b++) { p += counts[b, 0]; l += counts[b, 1]; r += counts[b, 2]; o += counts[b, 3]; c += counts[b, 4]; }
                return $"{p}/{l}/{r}/{o}/{c}";
            }
            return $"{counts[band, 0]}/{counts[band, 1]}/{counts[band, 2]}/{counts[band, 3]}/{counts[band, 4]}";
        }

        private static void CollectTowns(PlanetLayer surface)
        {
            towns.Clear();
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (!s.Destroyed && Territory.LayerOf(s.Tile) == surface) towns.Add(s);
        }

        // ---- C2: reachability of the legal frontier (day 30, after C1) -------------------------------------------

        private static void C2()
        {
            senderTowns.Clear();
            senderFactions.Clear();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp != null)
                foreach (FactionState fs in comp.factionStates)
                    foreach (CompSettlementLife s in fs.settlements)
                    {
                        // Expansion.Sender's predicate (Expansion.cs:75-100), over every faction's towns.
                        if (!Rebellion.OwnedTown(s, fs.faction)) continue;
                        if (!(s.population > s.populationCapacity * 0.45f && s.prosperity > 0.38f && s.famineDays == 0)) continue;
                        if (Territory.LayerOf(s.Settlement.Tile) != Find.WorldGrid.Surface) continue;
                        senderTowns.Add(s);
                        senderFactions.Add(fs.faction);
                    }
            int reachable = 0;
            foreach (PlanetTile t in legal30)
            {
                foreach (CompSettlementLife s in senderTowns)
                    if (Find.WorldReachability.CanReach(s.Settlement.Tile, t)) { reachable++; break; }
            }
            int legal = legal30.Count;
            int unreachable = legal - reachable;
            float share = legal > 0 ? 100f * reachable / legal : 0f;
            Report($"day30 c2 legal30={legal} reachable={reachable} unreachable={unreachable} shareReachable={share:F1} " +
                $"senderFactions={senderFactions.Count} senderTowns={senderTowns.Count}");
        }

        // ---- C3: live stub searches, once per live day on the hourly hook ---------------------------------------------

        private static void DailyCensus()
        {
            if (SimClock.InHistory) return; // history days are not live days (WorldHistory.Generate -> comp.DailyStep)
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                if (comp?.factionStates == null) return;
                if (!LivingWorldMod.Settings.allowExpansion) return;
                int day = Find.TickManager.TicksGame / GenDate.TicksPerDay;
                if (day == lastLiveDay) return; // hourly hook fires ~24x/day: one live day per pass, off the timed DailyStep (B1)
                lastLiveDay = day;
                liveDays++;
                foreach (FactionState fs in comp.factionStates)
                {
                    SplitDisposition policy = Tuning.Inert ? SplitDisposition.None : fs.splitDisposition;
                    int total = 0;
                    bucketTotal.TryGetValue(policy, out total);
                    bucketTotal[policy] = total + 1;
                    // The same gates in the same order as Expansion.DailyStep (Expansion.cs:19-27). No RNG is drawn.
                    Faction f = fs.faction;
                    if (f?.def == null || f.defeated || comp.FactionById(fs.factionId) != f || fs.settlements.Count == 0
                        || fs.treasury < 600f || Tributaries.IsClient(f)) continue;
                    if (fs.settlements.Count >= Expansion.Cap(comp, fs) || PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, f) > 0) continue;
                    c3Eligible++;
                    int eligible = 0;
                    bucketEligible.TryGetValue(policy, out eligible);
                    bucketEligible[policy] = eligible + 1;
                    CompSettlementLife origin = StubSender(fs, policy);
                    if (origin == null) continue;
                    c3SenderDays++;
                    c3StubSearches++;
                    var old = (Territory.StatChecks, Territory.StatRejected);
                    try
                    {
                        if (FrontierStubSearch(fs, origin.Settlement.Tile)) c3StubFound++;
                    }
                    finally { (Territory.StatChecks, Territory.StatRejected) = old; }
                }
            }
            catch (Exception e) { NoteFailure("c3 daily", e); }
        }

        /// <summary>Expansion.Sender's selection, read-only (Expansion.cs:75-100).</summary>
        private static CompSettlementLife StubSender(FactionState fs, SplitDisposition policy)
        {
            bool outward = policy == SplitDisposition.Migrants && OnSurface(fs.splitOriginTile);
            CompSettlementLife best = null;
            float farthest = -1f;
            foreach (CompSettlementLife s in fs.settlements)
            {
                if (!Rebellion.OwnedTown(s, fs.faction)) continue;
                if (!(s.population > s.populationCapacity * 0.45f && s.prosperity > 0.38f && s.famineDays == 0)) continue;
                if (!outward)
                {
                    if (best == null || s.population > best.population) best = s;
                    continue;
                }
                if (!OnSurface(s.Settlement.Tile)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(fs.splitOriginTile, s.Settlement.Tile);
                if (best == null || d > farthest || d == farthest && (s.population > best.population ||
                    s.population == best.population && s.Settlement.ID < best.Settlement.ID))
                {
                    best = s;
                    farthest = d;
                }
            }
            return best;
        }

        private static bool OnSurface(PlanetTile t) => Territory.LayerOf(t) == Find.WorldGrid.Surface;

        /// <summary>
        /// The D3 stub search (plan section 4), deterministic, no RNG, no state: flood 128 from the sender, keep the
        /// 30..80 band, shortlist the best 64 in the TryFindAutonomousSite shape (vacant, -distance, tileId), run the
        /// decision checks, then pick among the passers by the D3 biome score (ruins first, then score, tile ID).
        /// </summary>
        private static bool FrontierStubSearch(FactionState fs, PlanetTile senderTile)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            if (Territory.LayerOf(senderTile) != surface) return false;
            flood.Clear();
            Territory.PassableWithin(senderTile, 128, flood);
            band.Clear();
            foreach (PlanetTile t in flood)
            {
                float d = Find.WorldGrid.ApproxDistanceInTiles(senderTile, t);
                if (d < 30f || d > 80f) continue;
                band.Add(t);
            }
            ruins.Clear();
            foreach (DestroyedSettlement r in Find.WorldObjects.DestroyedSettlements)
                if (!r.HasMap && Territory.LayerOf(r.Tile) == surface) ruins[r.Tile.tileId] = r;
            const int limit = 64;
            ranked.Clear();
            foreach (PlanetTile t in band)
            {
                float rank = -Find.WorldGrid.ApproxDistanceInTiles(senderTile, t);
                var candidate = (!ruins.ContainsKey(t.tileId), rank, t.tileId);
                if (ranked.Count == limit)
                {
                    if (candidate.CompareTo(ranked[^1]) >= 0) continue;
                    ranked.RemoveAt(limit - 1);
                }
                // The flood visits each surface tile once, so the complete key is unique.
                ranked.Insert(~ranked.BinarySearch(candidate), candidate);
            }
            passing.Clear();
            foreach (var (vacant, _, id) in ranked)
            {
                PlanetTile t = new PlanetTile(id, surface);
                if (!Territory.CanFound(fs.faction, t)) continue;
                if (vacant)
                {
                    if (Find.WorldObjects.AnyWorldObjectAt(t) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
                        || !TileFinder.IsValidTileForNewSettlement(t)) continue;
                }
                else if (Expansion.OccupiedByOther(t, ruins[id]) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
                    || !Find.WorldReachability.CanReach(senderTile, t)) continue;
                passing.Add(t);
            }
            return passing.Count > 0;
        }

        // ---- C5a: route + flood probes (world gen) ------------------------------------------------------------------

        private static void C5aRoutes()
        {
            CollectTowns(Find.WorldGrid.Surface);
            towns.Sort((a, b) => a.Tile.tileId.CompareTo(b.Tile.tileId));
            if (towns.Count == 0) return;
            C5aRouteBucket(30);
            C5aRouteBucket(50);
            C5aRouteBucket(80);
        }

        private static void C5aRouteBucket(int bucket)
        {
            var grid = Find.WorldGrid;
            PlanetLayer surface = grid.Surface;
            // Origins: town tiles sorted by tile-ID, fixed stride, up to 8. Destinations: surface tiles in the band
            // [bucket, bucket+20) from the origin, fixed stride, enough for >=24 pairs per bucket. No Rand.
            int stride = Math.Max(1, (int)Math.Ceiling(towns.Count / 8.0));
            List<Settlement> origins = new List<Settlement>();
            for (int i = 0; i < towns.Count && origins.Count < 8; i += stride) origins.Add(towns[i]);
            int perOrigin = Math.Max(1, (int)Math.Ceiling(24.0 / origins.Count));
            List<float> times = new List<float>();
            List<float> foundNodes = new List<float>();
            int n = 0, found = 0;
            Span<Tile> tiles = CollectionsMarshal.AsSpan(surface.Tiles);
            foreach (Settlement origin in origins)
            {
                PlanetTile from = origin.Tile;
                Tile fromT = surface.Tiles[from.tileId];
                band.Clear();
                for (int id = 0; id < surface.TilesCount; id++)
                {
                    PlanetTile t = new PlanetTile(id, surface);
                    float d = grid.ApproxDistanceInTiles(from, t);
                    if (d >= bucket && d < bucket + 20f) band.Add(t);
                }
                int destStride = Math.Max(1, (int)Math.Ceiling(band.Count / (float)perOrigin));
                int taken = 0;
                for (int i = 0; i < band.Count && taken < perOrigin; i += destStride, taken++)
                {
                    PlanetTile to = band[i];
                    long start = Stopwatch.GetTimestamp();
                    WorldPath leg = null;
                    bool ok = false;
                    int nodeCount = 0;
                    try
                    {
                        leg = from.Layer.Pather.FindPath(from, to, null);
                        ok = leg != null && leg.Found;
                        nodeCount = leg?.NodeCount ?? 0;
                    }
                    finally
                    {
                        float ms = (float)((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
                        leg?.ReleaseToPool();
                        times.Add(ms);
                        if (ok) { found++; foundNodes.Add(nodeCount); }
                        n++;
                    }
                }
            }
            if (n == 0) { Report($"when=worldgen c5a route={bucket} n=0 found=0"); return; }
            times.Sort();
            foundNodes.Sort();
            float p50 = P(times, 0.50), p95 = P(times, 0.95), max = times[^1];
            float p50N = foundNodes.Count > 0 ? P(foundNodes, 0.50) : 0f;
            float p95N = foundNodes.Count > 0 ? P(foundNodes, 0.95) : 0f;
            Report($"when=worldgen c5a route={bucket} n={n} found={found} p50Ms={p50:F3} p95Ms={p95:F3} maxMs={max:F3} " +
                $"p50Nodes={p50N:F0} p95Nodes={p95N:F0}");
        }

        private static float P(List<float> sorted, double q) =>
            sorted[(int)Math.Ceiling(sorted.Count * q) - 1 < 0 ? 0 : (int)Math.Ceiling(sorted.Count * q) - 1];

        private static void C5aFlood()
        {
            var grid = Find.WorldGrid;
            CollectTowns(grid.Surface);
            towns.Sort((a, b) => a.Tile.tileId.CompareTo(b.Tile.tileId));
            if (towns.Count == 0) return;
            // Centers: up to 5 town tiles, fixed stride. stepsNeeded = the smallest tested step whose <=80-tile set
            // equals the 160-step ground-truth set; covers80 = stepsNeeded <= 128.
            int stride = Math.Max(1, (int)Math.Ceiling(towns.Count / 5.0));
            List<Settlement> centers = new List<Settlement>();
            for (int i = 0; i < towns.Count && centers.Count < 5; i += stride) centers.Add(towns[i]);
            int[] steps = { 96, 104, 112, 120, 128 };
            int worstNeeded = -1, minWithin80 = int.MaxValue, covered = 0;
            int centerIndex = 0;
            foreach (Settlement center in centers)
            {
                centerIndex++;
                PlanetTile c = center.Tile;
                flood80Truth.Clear();
                Territory.PassableWithin(c, 160, flood);
                foreach (PlanetTile t in flood)
                    if (grid.ApproxDistanceInTiles(c, t) <= 80f) flood80Truth.Add(t.tileId);
                int needed = -1;
                foreach (int step in steps)
                {
                    Territory.PassableWithin(c, step, flood);
                    flood80.Clear();
                    foreach (PlanetTile t in flood)
                        if (grid.ApproxDistanceInTiles(c, t) <= 80f) flood80.Add(t.tileId);
                    if (flood80.SetEquals(flood80Truth)) { needed = step; break; }
                }
                bool covers = needed > 0 && needed <= 128;
                if (covers) covered++;
                if (needed > worstNeeded) worstNeeded = needed;
                if (flood80Truth.Count < minWithin80) minWithin80 = flood80Truth.Count;
                Report($"when=worldgen c5a flood center={centerIndex} stepsNeeded={(needed > 0 ? needed.ToString() : "none")} " +
                    $"covers80={(covers ? "yes" : "no")} tilesWithin80={flood80Truth.Count}");
            }
            Report($"when=worldgen c5a flood cap=128 stepsNeeded={(worstNeeded > 0 ? worstNeeded.ToString() : "none")} " +
                $"covers80={(covered == centers.Count ? "yes" : "no")} tilesWithin80={minWithin80} centers={centers.Count}");
        }

        // ---- end of run (C3 + C5b reports) -------------------------------------------------------------------------

        private static IEnumerable<string> EndOfRun()
        {
            List<string> problems = new List<string>();
            if (setupProblem != null) problems.Add(setupProblem);
            try { C3End(); }
            catch (Exception e) { NoteFailure("c3 end", e); }
            try { C5bEnd(); }
            catch (Exception e) { NoteFailure("c5b end", e); }
            if (censusProblem != null) problems.Add(censusProblem);
            return problems;
        }

        private static void C3End()
        {
            float foundShare = c3StubSearches > 0 ? 100f * c3StubFound / c3StubSearches : 0f;
            Report($"when=end c3 live={liveDays} history=0 eligibleFactionDays={c3Eligible} senderDays={c3SenderDays} " +
                $"stubSearches={c3StubSearches} stubFound={c3StubFound} foundShare={foundShare:F1} " +
                $"byDisposition=Homebound:{Bucket(SplitDisposition.Homebound)}/{BucketTotal(SplitDisposition.Homebound)} " +
                $"Expansionist:{Bucket(SplitDisposition.Expansionist)}/{BucketTotal(SplitDisposition.Expansionist)} " +
                $"Migrants:{Bucket(SplitDisposition.Migrants)}/{BucketTotal(SplitDisposition.Migrants)} " +
                $"None:{Bucket(SplitDisposition.None)}/{BucketTotal(SplitDisposition.None)}");
            // Calibration on actual live days (the run's last day may be censored: a partial day never reaches its
            // daily step; noted in notes.md). attemptsPer120 = eligible faction-days per live day x 120; foundShare
            // from the stub searches; chanceFor2 = the frontierChance that yields 2 foundings per 120 days.
            double attempts120 = liveDays > 0 ? (double)c3Eligible / liveDays * 120.0 : 0.0;
            double foundShareRatio = c3StubSearches > 0 ? (double)c3StubFound / c3StubSearches : 0.0;
            double foundings120 = attempts120 * foundShareRatio;
            string chanceFor2 = foundings120 > 0 ? (2.0 / foundings120).ToString("F4") : "inf";
            Report($"when=end c3 calibration days={liveDays} eligibleFactionDays={c3Eligible} " +
                $"attemptsPer120AtChance1={attempts120:F2} foundingsPer120AtChance1={foundings120:F2} chanceFor2={chanceFor2}");
        }

        private static string Bucket(SplitDisposition d) => bucketEligible.TryGetValue(d, out int v) ? v.ToString() : "0";
        private static string BucketTotal(SplitDisposition d) => bucketTotal.TryGetValue(d, out int v) ? v.ToString() : "0";

        private static void C5bEnd()
        {
            int launched(string defName) => WorldParty.StatLaunchedBy.TryGetValue(defName, out int v) ? v : 0;
            Report($"when=end c5b peakParties={peakParties} peacefulCeiling={PartyBudget.PeacefulCeiling(LivingWorldMod.Settings.maxParties)} " +
                $"peacefulChecksPassed={PartyBudget.StatPeacefulChecks} warBandLaunches={launched(LWPartyDefOf.LW_WarBand.defName)} " +
                $"envoyLaunches={launched(LWPartyDefOf.LW_Envoy.defName)} settlerLaunches={launched(LWPartyDefOf.LW_Settlers.defName)} " +
                $"statPathMsPeak={WorldParty.StatPathMsPeak:F2} pathBudgetStops={WorldParty.StatPathBudgetStops} " +
                $"queuePeak={WorldParty.StatPathQueuePeak}");
        }
    }
}
