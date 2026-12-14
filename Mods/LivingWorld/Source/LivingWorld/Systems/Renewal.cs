using System.Buffers;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The world refills: when it has fewer peoples than it started with (wars, the colony's doing), or a whole band of
    /// ages is missing (no tribes left, or nobody industrial or beyond), a new people arrives from beyond the known lands
    /// and settles empty land. At most one arrival a year, so the change is slow and noticeable.
    /// </summary>
    public static class Renewal
    {
        public const int GapTicks = GenDate.TicksPerYear;
        public static int StatArrivals;
        internal static int LastCandidateCount;

        private static bool Simple(Faction f) => KnowHow.Effective(f) <= TechLevel.Medieval;
        private static bool Advanced(Faction f) => KnowHow.Effective(f) >= TechLevel.Industrial;

        /// <summary>The gap since the last renewal has passed (a renewal that never happened counts as long ago, at any clock).</summary>
        public static bool GapOpen(LivingWorldComponent comp) => FactionState.Since(SimClock.Now, comp.lastRenewalTick) >= GapTicks;

        public static void DailyStep(LivingWorldComponent comp)
        {
            if (!LivingWorldMod.Settings.allowExpansion || !GapOpen(comp)) return;
            Census(comp, out int alive, out bool simple, out bool advanced);
            if (comp.initialFactionCount <= 0) comp.initialFactionCount = alive;
            bool fewer = alive < comp.initialFactionCount;
            if (!fewer && simple && advanced) return;
            // Whatever band is missing comes first; otherwise anyone.
            FactionDef def = PickKind(need: !simple ? 1 : !advanced ? 2 : 0);
            if (def != null) Arrive(comp, def);
        }

        /// <summary>
        /// The peoples of the world: factions with towns, and whether any is simple (up to medieval) or advanced (industrial and beyond). Free towns the
        /// colony made are not peoples of the world: renewal acts as if the colony had made none.
        /// </summary>
        internal static void Census(LivingWorldComponent comp, out int alive, out bool simple, out bool advanced)
        {
            alive = 0;
            simple = advanced = false;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || fs.settlements.Count == 0 || Tributaries.WasClient(f)) continue;
                alive++;
                if (f.def.permanentEnemy) continue; // pirates do not stand for a band of ages
                simple |= Simple(f);
                advanced |= Advanced(f);
            }
        }

        /// <summary>A kind of people to arrive: need 1 = simple (up to medieval), 2 = advanced (industrial+), 0 = any.</summary>
        internal static FactionDef PickKind(int need)
        {
            var kinds = new List<FactionDef>();
            foreach (FactionDef d in DefDatabase<FactionDef>.AllDefsListForReading)
            {
                if (!Rebellion.CanSplit(d) || d.permanentEnemy || d.pawnGroupMakers.NullOrEmpty()) continue;
                if (d.techLevel > WtlCompat.Cap(d)) continue; // a world capped below the kind (World Tech Level) has no such people
                if (need == 1 && d.techLevel > TechLevel.Medieval) continue;
                if (need == 2 && d.techLevel < TechLevel.Industrial) continue;
                kinds.Add(d);
            }
            return kinds.TryRandomElementByWeight(d => d.settlementGenerationWeight, out FactionDef pick) ? pick : null;
        }

        // In 1.7 the seasonal cycle has one minimum per hemisphere. Use the same sample
        // nearest midwinter as Tile.MinTemperature, without warming 134 samples per tile.
        private static float WinterFactor(float latitude)
        {
            const int interval = 27000;
            float peak = Season.Winter.GetMiddleTwelfth(latitude).GetBeginningYearPct() * GenDate.TicksPerYear;
            int sample = Mathf.RoundToInt(peak / interval) * interval;
            // Match the game's float rounding through days. The phase is shared by
            // all tiles on this side of the equator, only the amplitude varies.
            float year = (float)sample / GenDate.TicksPerDay / GenDate.DaysPerYear;
            float phase = year - Season.Winter.GetMiddleTwelfth(0f).GetBeginningYearPct();
            return Mathf.Abs(Mathf.Cos(2f * Mathf.PI * phase));
        }

        private static readonly float NorthWinter = WinterFactor(1f), SouthWinter = WinterFactor(-1f);

        internal static float MinimumTemperature(PlanetLayer surface, Tile tile)
        {
            float y = surface.GetTileCenter(tile.tile).y / surface.Radius;
            float amplitude = TemperatureTuning.SeasonalTempVariationCurve.Evaluate(Mathf.Abs(y));
            return tile.temperature - amplitude * (y >= 0f ? NorthWinter : SouthWinter);
        }

        /// <summary>Sample eligible surface tiles in stable order. Vanilla final validation scans all bases,
        /// so call it only for a sampled site, removing rejected sites from this search.</summary>
        private static PlanetTile FindSite(FactionDef def, Map home) =>
            SearchSites(def, home, static site => TileFinder.IsValidTileForNewSettlement(site));

        internal static PlanetTile SearchSites(FactionDef def, Map home, System.Func<PlanetTile, bool> validate)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            int size = surface.TilesCount;
            bool[] blocked = ArrayPool<bool>.Shared.Rent(size);
            var candidates = ArrayPool<(int id, float weight)>.Shared.Rent(size);
            try
            {
                System.Array.Clear(blocked, 0, size);
                BlockSites(surface, home, blocked);

                int count = 0;
                double total = 0;
                var tiles = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(surface.Tiles);
                var curve = def.minSettlementTemperatureChanceCurve;
                for (int id = 0; id < size; id++)
                {
                    if (blocked[id]) continue;
                    Tile tile = tiles[id];
                    if (tile.hilliness == Hilliness.Impassable) continue;
                    BiomeDef biome = tile.PrimaryBiome;
                    if (!biome.canBuildBase || !biome.implemented || biome.settlementSelectionWeight <= 0f) continue;
                    float weight = biome.settlementSelectionWeight;
                    if (curve != null) weight *= curve.Evaluate(MinimumTemperature(surface, tile));
                    if (!(weight > 0f)) continue;
                    candidates[count++] = (id, weight);
                    total += weight;
                }
                LastCandidateCount = count;
                while (count > 0)
                {
                    double pick = Rand.Value * total;
                    int index = 0;
                    while (index < count - 1 && (pick -= candidates[index].weight) >= 0) index++;
                    var chosen = candidates[index];
                    PlanetTile site = tiles[chosen.id].tile;
                    if ((home == null || surface.ApproxDistanceInTiles(site, home.Tile) > 12f) &&
                        Territory.CanFound(null, site) && validate(site)) return site;
                    total -= chosen.weight;
                    count--;
                    System.Array.Copy(candidates, index + 1, candidates, index, count - index);
                }
                return PlanetTile.Invalid;
            }
            finally
            {
                ArrayPool<bool>.Shared.Return(blocked);
                ArrayPool<(int, float)>.Shared.Return(candidates);
            }
        }

        // CanFound checks live reach (including the colony's entire renown history) on each call.
        // Mark those same exclusions once and check CanFound itself at the final decision.
        private static void BlockSites(PlanetLayer surface, Map home, bool[] blocked)
        {
            var adjacent = new List<PlanetTile>(6);
            var nearby = new List<PlanetTile>();
            if (home != null)
            {
                // Flood the geometric radius over all neighbors, including impassable terrain and water.
                nearby.Add(home.Tile);
                blocked[home.Tile.tileId] = true;
                for (int i = 0; i < nearby.Count; i++)
                {
                    surface.GetTileNeighbors(nearby[i], adjacent);
                    foreach (PlanetTile t in adjacent)
                    {
                        if (blocked[t.tileId] || surface.ApproxDistanceInTiles(t, home.Tile) > 12f) continue;
                        blocked[t.tileId] = true;
                        nearby.Add(t);
                    }
                }
            }
            void BlockNeighbors(PlanetTile t)
            {
                surface.GetTileNeighbors(t, adjacent);
                foreach (PlanetTile neighbor in adjacent) blocked[neighbor.tileId] = true;
            }
            foreach (WorldObject obj in Find.WorldObjects.AllWorldObjects)
            {
                if (!obj.Tile.Valid || obj.Tile.Layer != surface) continue;
                blocked[obj.Tile.tileId] = true;
                if (OutpostsCompat.IsOutpost(obj)) BlockNeighbors(obj.Tile);
            }
            foreach (Settlement town in Find.WorldObjects.SettlementBases)
                if (town.Tile.Valid && town.Tile.Layer == surface) BlockNeighbors(town.Tile);

            if (!LivingWorldMod.Settings.borders) return;
            if (Territory.Current is { LiveOwners: { } owners } snapshot && snapshot.surface == surface)
            {
                // A source can disappear before the next territory rebuild. Each source needs one check.
                var sources = snapshot.sources;
                System.Span<bool> live = sources.Length <= 1024 ? stackalloc bool[sources.Length] : new bool[sources.Length];
                for (int i = 0; i < sources.Length; i++)
                    live[i] = sources[i].obj is { Destroyed: false, Spawned: true };
                foreach (int id in snapshot.ClaimedList)
                    if (live[owners[id] - 1]) blocked[id] = true;
            }

            int reach = 0;
            foreach (Map map in Find.Maps)
            {
                if (!map.IsPlayerHome || map.Parent is not Settlement { Destroyed: false, Faction.IsPlayer: true } colony ||
                    colony.Tile.Layer != surface) continue;
                if (reach == 0) reach = 1 + Legends.Tier(Legends.Renown(LivingWorldComponent.Instance));
                Territory.PassableWithin(colony.Tile, reach, nearby);
                foreach (PlanetTile tile in nearby) blocked[tile.tileId] = true;
            }
        }

        public static Faction Arrive(LivingWorldComponent comp, FactionDef def)
        {
            comp.lastRenewalTick = SimClock.Now;
            PlanetTile tile = FindSite(def, Neighbourhood.Home);
            if (!tile.Valid) return null;
            Faction f = Rebellion.CreateFaction(def);
            float people = def.techLevel <= TechLevel.Neolithic ? 70f : 140f;
            Settlement first = SettlementOps.Found(f, tile, people);
            // The second town through the settlers' path (it clears a ruin it settles on).
            if (Expansion.TryFindSite(f, tile, out PlanetTile second)) Expansion.Settle(comp, f, first, second, people * 0.6f);
            // Strangers: wary of everyone, neither friend nor enemy at first (a natural enemy's −80 needs 0 to stop
            // being hostile, then −10 stays neutral). Permanent enemies stay enemies.
            foreach (Faction other in Find.FactionManager.AllFactionsListForReading)
            {
                if (other == f || other.def.hidden || other.def.permanentEnemy || f.RelationWith(other, allowNull: true) == null) continue;
                if (f.HostileTo(other)) f.TryAffectGoodwillWith(other, -f.BaseGoodwillWith(other), canSendMessage: false, canSendHostilityLetter: false);
                int delta = -10 - f.BaseGoodwillWith(other);
                if (delta != 0) f.TryAffectGoodwillWith(other, delta, canSendMessage: false, canSendHostilityLetter: false);
            }
            comp.RebuildIndexes(seedMissing: true);
            Rulers.InitNewFaction(comp, f);
            StatArrivals++;
            ChronicleEventDef ce = LWChronicleDefOf.LW_NewPeopleArrive;
            comp.chronicle.Record(ce, ce.text.Formatted(f.Name.Named("FACTION"), def.techLevel.ToStringHuman().Named("TECH"), first.Label.Named("SETTLEMENT")).Resolve(), f, wo: first);
            LegendRecords.Add(comp, LegendKind.Rise, f, null, tile.tileId, first.Label, "arrival");
            LWLog.Message($"renewal: {f.Name} ({def.defName}) arrived at {first.Label}");
            return f;
        }
    }
}
