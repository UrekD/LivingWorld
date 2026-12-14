using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class AgencyChecks
    {
        private const string CaravanOptionsTag = "[LivingWorld:test] CaravanOptions: ";

        private static ModContentPack FindCaravanOptions() => LoadedModManager.RunningMods.FirstOrDefault(
            m => string.Equals(m.PackageIdPlayerFacing, "zal.caravanoptions", StringComparison.OrdinalIgnoreCase));

        private static void CaravanOptionsCase(Map home)
        {
            if (AutoTest.Plan != "normal") return;
            ModContentPack pack = FindCaravanOptions();
            if (pack == null)
            {
                int problemsBefore = problems.Count;
                Expect(CaravanOptionsCompat.Read() == CaravanOptionsCompat.Absent, "CaravanOptions absent snapshot is not neutral");
                TradePlanner.TestClearCache();
                TradePlanner.Rebuild(home, null, false);
                RouteRow rough = PendingRoute();
                Drive(FrameLimit);
                SellRow exact = TradePlanner.Sell.FirstOrDefault(row => row.exact && row.ticks > 0);
                if (exact.town == null || rough.good == null)
                {
                    CaravanOptionsSkip("absent control needs real exact and pending rows");
                    return;
                }
                Expect(exact.ticks == ExactTicks(home.Tile, exact.town.Settlement.Tile, KeptPath(home.Tile, exact.town.Settlement.Tile)),
                    "CaravanOptions absent exact leg disagrees with vanilla");
                CheckRoughLegs(home, rough, 1f);
                CaravanOptionsResult("absent control", problemsBefore);
                return;
            }
            Pawn negotiator = home.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !StatDefOf.TradePriceImprovement.Worker.IsDisabledFor(p));
            if (home.Tile.Layer != Find.WorldGrid.Surface || negotiator == null)
            {
                CaravanOptionsSkip("root-surface home or eligible negotiator missing");
                return;
            }
            Assembly assembly = pack.assemblies.loadedAssemblies.Single(a => a.GetName().Name == "CaravanOptions");
            FieldInfo settingsField = AccessTools.Field(assembly.GetType("CaravanOptions.Controller"), "Settings");
            object settings = settingsField.GetValue(null);
            if (settings == null || CaravanOptionsCompat.Read().Status != CaravanOptionsCompat.State.Supported)
            {
                CaravanOptionsSkip("the active pinned assembly did not bind with valid settings");
                return;
            }
            FieldInfo speed = AccessTools.Field(settings.GetType(), "caravanSpeedMultiplier");
            FieldInfo dirt = AccessTools.Field(settings.GetType(), "dirtPathCost");
            FieldInfo stone = AccessTools.Field(settings.GetType(), "stoneRoadCost");
            FieldInfo unused = AccessTools.Field(settings.GetType(), "dirtRoadCost");
            FieldInfo getter = AccessTools.Field(typeof(CaravanOptionsCompat), "getSettings");
            object originalGetter = getter.GetValue(null);
            FieldInfo[] fields = { speed, dirt, stone, unused };
            object[] originals = fields.Select(field => field.GetValue(settings)).ToArray();
            MethodInfo estimator = AccessTools.DeclaredMethod(typeof(CaravanArrivalTimeEstimator), nameof(CaravanArrivalTimeEstimator.EstimatedTicksToArrive),
                new[] { typeof(PlanetTile), typeof(PlanetTile), typeof(WorldPath), typeof(float), typeof(int), typeof(int) });
            MethodInfo roads = AccessTools.DeclaredMethod(typeof(WorldGrid), nameof(WorldGrid.GetRoadMovementDifficultyMultiplier),
                new[] { typeof(PlanetTile), typeof(PlanetTile), typeof(StringBuilder) });
            MethodInfo pather = AccessTools.DeclaredMethod(typeof(WorldPathing), nameof(WorldPathing.FindPath));
            MethodInfo watchPath = AccessTools.DeclaredMethod(typeof(AgencyChecks), nameof(ObserveCaravanPath));
            MethodInfo watchEstimate = AccessTools.DeclaredMethod(typeof(AgencyChecks), nameof(ObserveCaravanEstimate));
            var hooks = new Harmony("urekd.livingworld.test.caravanoptions");
            int? originalTick = TradePlanner.TestTicksAbs, originalFrame = TradePlanner.TestFrame;
            int departure = Find.TickManager.TicksAbs;
            try
            {
                speed.SetValue(settings, 1f);
                TradePlanner.TestTicksAbs = departure;
                TradePlanner.TestClearCache();
                TradePlanner.Rebuild(home, null, false);
                Drive(FrameLimit);
                Log.Message($"{CaravanOptionsTag}pid={Environment.ProcessId} game={VersionControl.CurrentVersionString} seed={Find.World.info.seedString} package={pack.PackageId} assembly={assembly.FullName} home={home.Tile} departure={departure} roadVersion={Roads.Version} reachable={TradePlanner.TownCount} negotiator={negotiator.ThingID} settings={CaravanOptionsCompat.Read()}");
                foreach (MethodInfo target in new[] { estimator, roads })
                {
                    Patch postfix = Harmony.GetPatchInfo(target).Postfixes.Single(p => p.owner == "rimworld.torann.CaravanOptions" && p.PatchMethod.Module.Assembly == assembly);
                    Log.Message($"{CaravanOptionsTag}{target.DeclaringType.FullName}.{target} <- {postfix.owner} {postfix.PatchMethod.DeclaringType.FullName}.{postfix.PatchMethod}");
                }

                CheckCaravanSpeed(home, negotiator, speed, settings, departure);
                speed.SetValue(settings, 1f);
                TradePlanner.Rebuild(home, null, false);
                Drive(FrameLimit);
                CheckCaravanRoads(home, speed, dirt, stone, unused, settings);
                dirt.SetValue(settings, originals[1]);
                stone.SetValue(settings, originals[2]);
                unused.SetValue(settings, originals[3]);

                hooks.Patch(pather, prefix: new HarmonyMethod(watchPath));
                hooks.Patch(estimator, prefix: new HarmonyMethod(watchEstimate));
                CheckCaravanFailures(home, settingsField, settings, speed, stone, getter, originalGetter);
            }
            finally
            {
                caravanProbe = null;
                hooks.Unpatch(pather, watchPath);
                hooks.Unpatch(estimator, watchEstimate);
                settingsField.SetValue(null, settings);
                getter.SetValue(null, originalGetter);
                for (int i = 0; i < fields.Length; i++) fields[i].SetValue(settings, originals[i]);
                TradePlanner.TestTicksAbs = originalTick;
                TradePlanner.TestFrame = originalFrame;
                TradePlanner.TestClearCache();
            }
        }

        private static void CheckCaravanSpeed(Map home, Pawn negotiator, FieldInfo speed, object settings, int departure)
        {
            CompSettlementLife origin = null;
            ThingDef rep = null;
            SellRow alternative = default;
            string hint = null;
            foreach (SellRow row in TradePlanner.Sell)
            {
                if (!row.exact || row.ticks <= 0) continue;
                rep = TradePlanner.RepsOf(row.good).FirstOrDefault();
                if (rep == null) continue;
                foreach (CompSettlementLife town in TradePlanner.Towns(true))
                {
                    if (!TradePlanner.BetterMarket(town, row.good, out alternative) || !alternative.exact) continue;
                    hint = MarketHint(alternative);
                    if (Plain(SellTooltip(town, rep, negotiator))?.Contains(hint) != true) continue;
                    origin = town;
                    break;
                }
                if (origin != null) break;
            }
            RouteRow route = TradePlanner.Routes.FirstOrDefault(r => r.ticksOnward > 1);
            if (origin == null || route.good == null)
            {
                CaravanOptionsSkip("paused edit needs a live paying alternative with a tooltip and a real onward row");
                return;
            }
            Log.Message($"{CaravanOptionsTag}speed=1 origin={origin.Settlement.ID} alternative={alternative.town.Settlement.ID}/{alternative.good.defName}/{alternative.ticks} route={route.buyAt.Settlement.ID}/{route.sellAt.Settlement.ID}/{route.good.defName}/{route.ticksOnward} baseline hint='{hint}'");
            int before = problems.Count;
            var counters = PlannerCounters();
            speed.SetValue(settings, 2f);
            bool staleHint = Plain(SellTooltip(origin, rep, negotiator))?.Contains(hint) == true;
            Expect(!staleHint && !TradePlanner.BetterMarket(origin, alternative.good, out _) && counters == PlannerCounters(),
                "CaravanOptions paused tooltip used stale rows or did planner work");
            int cachedBefore = TradePlanner.CachedLegs, keptBefore = TradePlanner.KeptPaths, searchesBefore = TradePlanner.StatSearches;
            Drive(1);
            Expect((cachedBefore, keptBefore, searchesBefore) == (TradePlanner.CachedLegs, TradePlanner.KeptPaths, TradePlanner.StatSearches),
                "CaravanOptions step mixed settings before rebuild");
            Expect(TradePlanner.RebuildIfStale(home, null, false) && TradePlanner.StatRebuilds == counters.Rebuilds + 1 &&
                TradePlanner.CachedLegs == 0 && TradePlanner.KeptPaths == 0, "CaravanOptions speed edit failed to rebuild once and clear both caches");

            RouteRow rough = PendingRoute();
            if (rough.good == null) CaravanOptionsSkip("speed edit needs a pending route with two rough legs");
            else CheckRoughLegs(home, rough, 2f);
            Drive(FrameLimit);
            RouteRow faster = TradePlanner.Routes.FirstOrDefault(r => r.buyAt == route.buyAt && r.sellAt == route.sellAt && r.good == route.good);
            int expected = ExpectedRough(route.buyAt.Settlement.Tile, route.sellAt.Settlement.Tile, 2f);
            Expect(faster.good != null && faster.ticksOnward == expected && route.ticksOnward != expected, "CaravanOptions pinned onward row did not scale once");
            Expect(TradePlanner.BetterMarket(origin, alternative.good, out SellRow refreshed) &&
                Plain(SellTooltip(origin, rep, negotiator))?.Contains(MarketHint(refreshed)) == true, "CaravanOptions refreshed tooltip lost a qualifying hint");
            PlanetTile target = alternative.town.Settlement.Tile;
            SellRow fastExact = TradePlanner.Sell.FirstOrDefault(r => r.town == alternative.town && r.good == alternative.good && r.exact);
            WorldPath kept = KeptPath(home.Tile, target);
            int scaled = ExactTicks(home.Tile, target, kept);
            speed.SetValue(settings, 1f);
            int neutral = ExactTicks(home.Tile, target, kept);
            speed.SetValue(settings, 2f);
            Expect(neutral > 1 && scaled == Mathf.RoundToInt(neutral / 2f) && fastExact.exact && fastExact.ticks == scaled,
                "CaravanOptions pinned exact leg did not match the once-scaled upstream estimator");
            Log.Message($"{CaravanOptionsTag}paused staleHint={staleHint} onward={route.ticksOnward}->{faster.ticksOnward} pending={rough.ticksToBuy}+{rough.ticksOnward} same-path exact={neutral}->{scaled}");
            Expect(!TradePlanner.RebuildIfStale(home, null, false), "CaravanOptions unchanged settings triggered a rebuild");
            searchesBefore = TradePlanner.StatSearches;
            keptBefore = TradePlanner.KeptPaths;
            TradePlanner.TestTicksAbs = departure + 15000;
            Drive(FrameLimit);
            Expect(kept != null && ReferenceEquals(kept, KeptPath(home.Tile, target)) &&
                TradePlanner.StatSearches - searchesBefore == TradePlanner.KeptPaths - keptBefore, "CaravanOptions departure-only change discarded a kept path");
            TradePlanner.TestTicksAbs = departure;

            PlanetTile a = route.buyAt.Settlement.Tile, b = route.sellAt.Settlement.Tile;
            float distance = Find.WorldGrid.ApproxDistanceInTiles(a, b);
            foreach (float endpoint in new[] { 0.1f, 100f })
            {
                speed.SetValue(settings, endpoint);
                var snapshot = CaravanOptionsCompat.Read();
                Expect(snapshot.Status == CaravanOptionsCompat.State.Supported && TradePlanner.ApproxTicks(distance, snapshot.Speed) == ExpectedRough(a, b, endpoint),
                    $"CaravanOptions speed endpoint {endpoint} did not produce the expected rough ticks");
            }
            int capped = TradePlanner.ApproxTicks(float.MaxValue, 0.1f);
            float days = TradePlanner.RouteDays(capped, capped);
            Expect(capped > int.MaxValue / 2 && capped < int.MaxValue && days == (2L * capped) / (float)GenDate.TicksPerDay && days > 0f && float.IsFinite(days),
                "CaravanOptions large rough legs overflowed the estimate or ranking duration");
            CaravanOptionsResult("paused speed, tooltip, departure and bounds", before);
        }

        private static string MarketHint(SellRow row) => Plain("LW_Market_Better".Translate(row.town.Settlement.Label.Named("TOWN"),
            row.factor.ToString("F2").Named("FACTOR"), row.good.label.Named("GOOD"),
            row.ticks.ToStringTicksToPeriod(allowSeconds: false).Named("ETA"), (row.note ?? "").Named("NOTE"),
                    GenDate.DateFullStringAt(GenTicks.TicksAbs, Find.WorldGrid.LongLatOf(row.town.Settlement.Tile)).Named("DATE")).Resolve());

        private static int ExpectedRough(PlanetTile a, PlanetTile b, float speed) =>
            Mathf.RoundToInt(Find.WorldGrid.ApproxDistanceInTiles(a, b) * (3300f * 1.3f) / speed);

        private static RouteRow PendingRoute()
        {
            for (int i = 0; i < FrameLimit; i++)
            {
                Drive(1);
                RouteRow row = TradePlanner.Routes.FirstOrDefault(r => !r.exact && r.ticksToBuy > 0 && r.ticksOnward > 0);
                if (row.good != null || (!TradePlanner.Searching && TradePlanner.Pending == 0)) return row;
            }
            return default;
        }

        private static void CheckRoughLegs(Map home, RouteRow row, float speed) =>
            Expect(row.ticksToBuy == ExpectedRough(home.Tile, row.buyAt.Settlement.Tile, speed) &&
                row.ticksOnward == ExpectedRough(row.buyAt.Settlement.Tile, row.sellAt.Settlement.Tile, speed),
                $"CaravanOptions pending route disagrees with the expected rough ticks at speed {speed}");

        private static (int Rebuilds, int Paths, int Times, int Searches, int ColdReach, int Last, int Peak) PlannerCounters() =>
            (TradePlanner.StatRebuilds, TradePlanner.KeptPaths, TradePlanner.CachedLegs, TradePlanner.StatSearches,
                TradePlanner.StatColdReach, TradePlanner.PathsLastFrame, TradePlanner.MaxPathsInFrame);

        private static WorldPath KeptPath(PlanetTile from, PlanetTile to)
        {
            var paths = (Dictionary<long, WorldPath>)AccessTools.Field(typeof(TradePlanner), "pathStore").GetValue(null);
            return paths.GetValueOrDefault(((long)from.tileId << 32) | (uint)to.tileId);
        }

        private static int ExactTicks(PlanetTile from, PlanetTile to, WorldPath path) => path == null || !path.Found ? 0 :
            CaravanArrivalTimeEstimator.EstimatedTicksToArrive(from, to, path, 0f, 3300, TradePlanner.TestTicksAbs ?? Find.TickManager.TicksAbs);

        private static void CaravanOptionsSkip(string reason)
        {
            Log.Message(CaravanOptionsTag + "SKIP " + reason);
            Expect(false, "CaravanOptions required setup: " + reason);
        }

        private static void CaravanOptionsResult(string name, int before) =>
            Log.Message($"{CaravanOptionsTag}{(before == problems.Count ? "PASS" : "FAIL")} {name}");

        private static void CheckCaravanRoads(Map home, FieldInfo speed, FieldInfo dirt, FieldInfo stone, FieldInfo unused, object settings)
        {
            int version = Roads.Version;
            PlanetTile from = home.Tile;
            RoadDef dirtRoad = DefDatabase<RoadDef>.GetNamed("DirtPath"), stoneRoad = DefDatabase<RoadDef>.GetNamed("StoneRoad");
            var prior = new Dictionary<SurfaceTile, List<SurfaceTile.RoadLink>>();

            void Link(PlanetTile a, PlanetTile b, RoadDef road)
            {
                var tile = (SurfaceTile)Find.WorldGrid[a];
                if (prior.TryAdd(tile, tile.potentialRoads))
                    tile.potentialRoads = tile.Roads == null ? new List<SurfaceTile.RoadLink>() : new List<SurfaceTile.RoadLink>(tile.Roads);
                tile.potentialRoads.RemoveAll(link => link.neighbor == b);
                tile.potentialRoads.Add(new SurfaceTile.RoadLink { neighbor = b, road = road });
            }

            void RestoreRoads()
            {
                foreach (var entry in prior) entry.Key.potentialRoads = entry.Value;
                prior.Clear();
            }

            float Cost(PlanetTile a, PlanetTile b) =>
                (int)(3300f * Find.World.pathGrid.PerceivedMovementDifficultyAt(b) * Find.WorldGrid.GetRoadMovementDifficultyMultiplier(a, b));
            bool Usable(PlanetTile tile) => !Find.World.Impassable(tile) && Find.WorldGrid[tile] is SurfaceTile surface && surface.PrimaryBiome.allowRoads;

            void CheckSlowBuyer()
            {
                int problemsBefore = problems.Count;
                const float slow = 0.1f;
                float maxDays = Tuning.T.plannerMaxDays;
                float minProfit = Tuning.T.plannerMinProfit;
                object originalStone = stone.GetValue(settings);
                try
                {
                    // Isolate the sell queue from exact work scheduled by the buy legs of routes.
                    Tuning.T.plannerMinProfit = float.PositiveInfinity;
                    foreach (CompSettlementLife town in TradePlanner.Towns(true))
                    {
                        PlanetTile to = town.Settlement.Tile;
                        int rough = ExpectedRough(from, to, slow);
                        if (rough / (float)GenDate.TicksPerDay <= maxDays) continue;
                        CommodityDef good = Commodities.All.Where(c => TradePlanner.BuysAny(town.Settlement.TraderKind, c))
                            .Select(c => (Good: c, Factor: MarketTrade.PlayerFactorAt(town, c, playerBuys: false)))
                            .Where(item => item.Factor >= Tuning.T.plannerMinSellFactor)
                            .OrderByDescending(item => item.Factor)
                            .FirstOrDefault().Good;
                        if (good == null) continue;
                        using WorldPath original = from.Layer.Pather.FindPath(from, to, null);
                        if (!original.Found || !original.NodesReversed.All(Usable)) continue;
                        List<PlanetTile> nodes = original.NodesReversed;
                        for (int i = 1; i < nodes.Count; i++)
                        {
                            Link(nodes[i - 1], nodes[i], stoneRoad);
                            Link(nodes[i], nodes[i - 1], stoneRoad);
                        }
                        speed.SetValue(settings, slow);
                        stone.SetValue(settings, 0.01f);
                        using WorldPath cheap = from.Layer.Pather.FindPath(from, to, null);
                        int exact = ExactTicks(from, to, cheap);
                        if (exact > 0 && exact / (float)GenDate.TicksPerDay <= maxDays)
                        {
                            TradePlanner.TestClearCache();
                            TradePlanner.Rebuild(home, good, false);
                            Drive(FrameLimit);
                            SellRow shown = TradePlanner.Sell.FirstOrDefault(r => r.town == town && r.good == good);
                            Expect(TradePlanner.Routes.Count == 0 && TradePlanner.Towns(true).Contains(town),
                                "CaravanOptions slow cheap road case did not isolate a reachable buyer");
                            Expect(shown.exact && shown.ticks == exact,
                                "CaravanOptions rough cutoff hid a reachable buyer whose exact ETA qualifies");
                            Expect(!TradePlanner.Searching && TradePlanner.Pending == 0 &&
                                TradePlanner.Sell.All(r => r.ticks / (float)GenDate.TicksPerDay <= maxDays) &&
                                TradePlanner.MaxPathsInFrame <= Tuning.T.plannerPathsPerFrame,
                                "CaravanOptions slow cheap road case exceeded the display cutoff or did not finish within the search budget");
                            Log.Message($"{CaravanOptionsTag}speed={slow} stone=0.01 target={to} good={good.defName} rough={rough} cutoffDays={maxDays} exact={exact} shown={shown.exact}/{shown.ticks}");
                            CaravanOptionsResult("slow buyer on cheap roads", problemsBefore);
                            return;
                        }
                        RestoreRoads();
                    }
                    CaravanOptionsSkip("no reachable buyer beyond the rough cutoff with a qualifying cheap-road ETA");
                }
                finally
                {
                    RestoreRoads();
                    speed.SetValue(settings, 1f);
                    stone.SetValue(settings, originalStone);
                    Tuning.T.plannerMinProfit = minProfit;
                    TradePlanner.TestClearCache();
                }
            }

            var left = new List<PlanetTile>();
            var right = new List<PlanetTile>();
            SellRow[] candidates = TradePlanner.Sell.Where(r => r.exact).OrderBy(r => r.ticks).ToArray();
            try
            {
                CheckSlowBuyer();
                int before = problems.Count;
                foreach (SellRow row in candidates)
                {
                    PlanetTile to = row.town.Settlement.Tile;
                    using WorldPath original = from.Layer.Pather.FindPath(from, to, null);
                    if (!original.Found || original.NodeCount < 3 || !original.NodesReversed.All(Usable)) continue;
                    PlanetTile[] dirtNodes = original.NodesReversed.AsEnumerable().Reverse().ToArray();
                    for (int i = 1; i < dirtNodes.Length - 1; i++)
                    {
                        (PlanetTile a, PlanetTile mid, PlanetTile b) = (dirtNodes[i - 1], dirtNodes[i], dirtNodes[i + 1]);
                        from.Layer.GetTileNeighbors(a, left);
                        from.Layer.GetTileNeighbors(b, right);
                        foreach (PlanetTile branch in left.Where(t => right.Contains(t) && !dirtNodes.Contains(t) && Usable(t)).OrderBy(t => t.tileId))
                        {
                            for (int j = 1; j < dirtNodes.Length; j++)
                            {
                                Link(dirtNodes[j - 1], dirtNodes[j], dirtRoad);
                                Link(dirtNodes[j], dirtNodes[j - 1], dirtRoad);
                            }
                            Link(a, branch, stoneRoad);
                            Link(branch, a, stoneRoad);
                            Link(branch, b, stoneRoad);
                            Link(b, branch, stoneRoad);
                            dirt.SetValue(settings, 0.2f);
                            stone.SetValue(settings, 1f);
                            using WorldPath slowStone = from.Layer.Pather.FindPath(from, to, null);
                            bool prefersDirt = slowStone.Found && slowStone.NodesReversed.SequenceEqual(dirtNodes.Reverse()) &&
                                Cost(a, mid) + Cost(mid, b) < Cost(a, branch) + Cost(branch, b);
                            stone.SetValue(settings, 0.01f);
                            using WorldPath fastStone = from.Layer.Pather.FindPath(from, to, null);
                            PlanetTile[] stoneNodes = (PlanetTile[])dirtNodes.Clone();
                            stoneNodes[i] = branch;
                            bool prefersStone = fastStone.Found && fastStone.NodesReversed.SequenceEqual(stoneNodes.Reverse()) &&
                                Cost(a, mid) + Cost(mid, b) > Cost(a, branch) + Cost(branch, b);
                            if (prefersDirt && prefersStone)
                            {
                                Expect(Find.WorldGrid.GetRoadMovementDifficultyMultiplier(a, mid) == 0.2f &&
                                    Find.WorldGrid.GetRoadMovementDifficultyMultiplier(a, branch) == 0.01f, "CaravanOptions corridor did not use the effective dirt and stone settings");
                                stone.SetValue(settings, 1f);
                                Expect(Find.WorldGrid.GetRoadMovementDifficultyMultiplier(a, branch) == 1f, "CaravanOptions stone multiplier did not change");
                                TradePlanner.TestClearCache();
                                TradePlanner.Rebuild(home, row.good, false);
                                Drive(FrameLimit);
                                WorldPath first = KeptPath(from, to);
                                SellRow dirtRow = TradePlanner.Sell.FirstOrDefault(r => r.town == row.town && r.good == row.good);
                                Expect(dirtRow.exact && first?.NodesReversed.SequenceEqual(slowStone.NodesReversed) == true &&
                                    dirtRow.ticks == ExactTicks(from, to, first), "CaravanOptions did not warm the real dirt row and copied path");
                                int? departure = TradePlanner.TestTicksAbs;
                                stone.SetValue(settings, 0.01f);
                                Expect(TradePlanner.RebuildIfStale(home, row.good, false) && TradePlanner.KeptPaths == 0 && TradePlanner.CachedLegs == 0,
                                    "CaravanOptions stone edit did not clear both caches");
                                Drive(FrameLimit);
                                WorldPath second = KeptPath(from, to);
                                SellRow stoneRow = TradePlanner.Sell.FirstOrDefault(r => r.town == row.town && r.good == row.good);
                                Expect(stoneRow.exact && second?.NodesReversed.SequenceEqual(fastStone.NodesReversed) == true &&
                                    first?.NodesReversed.SequenceEqual(second.NodesReversed) == false && stoneRow.ticks == ExactTicks(from, to, second) &&
                                    TradePlanner.StatSearches > TradePlanner.StatColdReach && TradePlanner.MaxPathsInFrame <= Tuning.T.plannerPathsPerFrame &&
                                    Roads.Version == version && TradePlanner.TestTicksAbs == departure, "CaravanOptions stone edit did not replace the copied path and exact row under the same road and departure stamps");
                                var counts = PlannerCounters();
                                unused.SetValue(settings, (float)unused.GetValue(settings) == 0.99f ? 0.98f : 0.99f);
                                Expect(!TradePlanner.RebuildIfStale(home, row.good, false) && counts == PlannerCounters() &&
                                    ReferenceEquals(second, KeptPath(from, to)), "CaravanOptions unused dirtRoadCost changed the planner stamp");
                                Log.Message($"{CaravanOptionsTag}roads home={from} town={row.town.Settlement.ID} good={row.good.defName} dirt=0.2 stone=1->0.01 version={version} departure={departure} dirtNodes={string.Join(",", dirtNodes.Select(t => t.tileId))} stoneNodes={string.Join(",", stoneNodes.Select(t => t.tileId))} exact={dirtRow.ticks}->{stoneRow.ticks}");
                                CaravanOptionsResult("competing roads and unused slider", before);
                                return;
                            }
                            RestoreRoads();
                            dirt.SetValue(settings, 0.2f);
                            stone.SetValue(settings, 1f);
                        }
                    }
                }
                CaravanOptionsSkip("no qualifying shown town with distinct preferred dirt and stone corridors");
            }
            finally
            {
                RestoreRoads();
                TradePlanner.TestClearCache();
            }
        }

        private enum CaravanFault { None, Unusable, Estimator, ColdPath }

        private sealed class CaravanProbe
        {
            public PlanetTile From, To = PlanetTile.Invalid;
            public CaravanFault Fault;
            public int PathsFromHome, Paths, Estimates, Hits;
            public WorldPath PooledPath;
        }

        private static CaravanProbe caravanProbe;

        private static void ObserveCaravanPath(WorldPathing __instance, PlanetTile startTile, PlanetTile destTile, Caravan caravan)
        {
            CaravanProbe probe = caravanProbe;
            if (probe == null || caravan != null || startTile != probe.From || __instance != probe.From.Layer.Pather || !destTile.Valid) return;
            probe.PathsFromHome++;
            if (probe.To.Valid && destTile != probe.To) return;
            probe.Paths++;
            if (probe.Fault != CaravanFault.ColdPath) return;
            probe.Hits++;
            throw new InvalidOperationException("CaravanOptions fixture cold path");
        }

        private static bool ObserveCaravanEstimate(PlanetTile from, PlanetTile to, WorldPath path, ref int __result)
        {
            CaravanProbe probe = caravanProbe;
            if (probe == null || path == null || !to.Valid || from != probe.From || (probe.To.Valid && to != probe.To)) return true;
            probe.Estimates++;
            if (probe.Fault != CaravanFault.Estimator && probe.Fault != CaravanFault.Unusable) return true;
            probe.Hits++;
            if (probe.Fault == CaravanFault.Estimator)
            {
                if (path.inUse) probe.PooledPath = path;
                throw new InvalidOperationException("CaravanOptions fixture estimator");
            }
            __result = 0;
            return false;
        }

        private static void CheckCaravanFailures(Map home, FieldInfo settingsField, object settings, FieldInfo speed, FieldInfo stone,
            FieldInfo getter, object originalGetter)
        {
            PlanetTile from = home.Tile;
            TradePlanner.Rebuild(home, null, false);
            Drive(FrameLimit);
            SellRow target = TradePlanner.Sell.FirstOrDefault(row => row.exact && row.ticks > 0);
            if (target.town == null)
            {
                CaravanOptionsSkip("failure cases need a real exact sell row");
                return;
            }

            PlanetTile to = target.town.Settlement.Tile;
            SellRow CurrentRow() => TradePlanner.Sell.FirstOrDefault(r => r.good == target.good && r.town == target.town);
            bool TerminalRough() => TradePlanner.HomeLegFailed(target.town) && !TradePlanner.HomeLegExact(target.town) &&
                TradePlanner.Pending == 0 && CurrentRow().town != null && !CurrentRow().exact &&
                CurrentRow().ticks == ExpectedRough(from, to, 1f);
            float originalStone = (float)stone.GetValue(settings);
            int before = problems.Count;
            foreach ((string name, Action invalidate, Action restore) in new (string, Action, Action)[]
            {
                ("null settings", () => settingsField.SetValue(null, null), () => settingsField.SetValue(null, settings)),
                ("invalid speed", () => speed.SetValue(settings, float.NaN), () => speed.SetValue(settings, 1f)),
                ("invalid road", () => stone.SetValue(settings, float.PositiveInfinity), () => stone.SetValue(settings, originalStone)),
                ("unsupported binding", () => getter.SetValue(null, null), () => getter.SetValue(null, originalGetter)),
            })
            {
                var probe = new CaravanProbe { From = from };
                caravanProbe = probe;
                invalidate();
                try
                {
                    var snapshot = CaravanOptionsCompat.Read();
                    Expect(snapshot.Status == CaravanOptionsCompat.State.Unavailable && snapshot.Speed == 1f && snapshot == CaravanOptionsCompat.Read(),
                        $"CaravanOptions {name} did not produce stable neutral unavailability");
                    if (name == "unsupported binding")
                        Expect(getter.GetValue(null) == null && ReferenceEquals(settingsField.GetValue(null), settings),
                            "CaravanOptions unsupported binding substitution did not fire with live settings present");
                    Expect(TradePlanner.RebuildIfStale(home, target.good, false), $"CaravanOptions {name} did not invalidate the planner");
                    Drive(FrameLimit);
                    Expect(TerminalRough() && TradePlanner.TownCount > 0 && TradePlanner.KeptPaths == 0 && probe.Paths == 0 && probe.Estimates == 0,
                        $"CaravanOptions {name} did not leave terminal rough rows while bypassing both path calls");
                    Log.Message($"{CaravanOptionsTag}{name} status={snapshot.Status} pather={probe.Paths} estimator={probe.Estimates} rough={CurrentRow().ticks}");
                }
                finally
                {
                    restore();
                    caravanProbe = null;
                }
                Expect(TradePlanner.RebuildIfStale(home, target.good, false), $"CaravanOptions {name} recovery did not rebuild");
                Drive(FrameLimit);
                Expect(CurrentRow().exact && CurrentRow().ticks > 0, $"CaravanOptions {name} did not recover exact travel");
            }
            CaravanOptionsResult("unavailable settings and binding", before);
            before = problems.Count;
            const int retryFrames = 5;
            foreach (CaravanFault fault in new[] { CaravanFault.Unusable, CaravanFault.Estimator, CaravanFault.ColdPath })
            {
                var probe = new CaravanProbe { From = from, To = to, Fault = fault };
                caravanProbe = probe;
                TradePlanner.TestClearCache();
                TradePlanner.Rebuild(home, target.good, false);
                int entered = 0, budgeted = 0, runnableAfterHit = 0;
                for (int i = 0; i < FrameLimit; i++)
                {
                    bool alreadyHit = probe.Hits > 0;
                    if (alreadyHit && TradePlanner.HoldFramesLeft == 0) runnableAfterHit++;
                    int pathsBefore = probe.PathsFromHome;
                    Drive(1);
                    if (!alreadyHit && probe.Hits > 0)
                    {
                        entered = probe.PathsFromHome - pathsBefore;
                        budgeted = TradePlanner.PathsLastFrame - TradePlanner.ColdReachLastFrame;
                    }
                    // Even a terminal frame can be followed by held frames. Keep stepping until work could have run again.
                    bool finished = !TradePlanner.Searching && TradePlanner.Pending == 0;
                    if (finished && probe.Hits == 0) break;
                    if (runnableAfterHit >= retryFrames && (finished || probe.Hits > 1)) break;
                }
                int budget = Tuning.T.plannerPathsPerFrame;
                Expect(entered > 0 && budgeted == entered && TradePlanner.MaxPathsInFrame <= budget,
                    $"CaravanOptions {fault} frame charged {budgeted} cold paths for {entered} planner pather entries");
                Expect(TerminalRough(), $"CaravanOptions {fault} did not leave a terminal rough leg");
                Expect(runnableAfterHit >= retryFrames && probe.Hits == 1 && probe.Paths == 1 && probe.Estimates == (fault == CaravanFault.ColdPath ? 0 : 1),
                    $"CaravanOptions {fault} expected one selected attempt across the hit frame and {runnableAfterHit} runnable frames, saw {probe.Hits}");
                if (fault == CaravanFault.Estimator)
                    Expect(probe.PooledPath != null && !probe.PooledPath.inUse, "CaravanOptions estimator fault did not return a leased path to the pool");
                Log.Message($"{CaravanOptionsTag}{fault} target={to} hit={probe.Hits} pather={probe.Paths} estimator={probe.Estimates} frameEntries={entered} charged={budgeted} runnableAfterHit={runnableAfterHit} rough={CurrentRow().ticks}");
                caravanProbe = null;
                speed.SetValue(settings, 2f);
                Expect(TradePlanner.RebuildIfStale(home, target.good, false), $"CaravanOptions {fault} recovery stamp did not rebuild");
                Drive(FrameLimit);
                Expect(CurrentRow().exact && CurrentRow().ticks == ExactTicks(from, to, KeptPath(from, to)), $"CaravanOptions {fault} did not recover exact travel");
                speed.SetValue(settings, 1f);
            }
            CaravanOptionsResult("exact and cold path faults", before);
        }
    }
}
