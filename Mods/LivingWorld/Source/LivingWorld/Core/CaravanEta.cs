using System;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A guess at how long a caravan of the colony needs to reach a tile: the straight distance from the nearest home, at vanilla's default pace, with a detour and
    /// night-rest factor on top. No path search, no random numbers; the only write is vanilla's reachability cache. Real trips differ (terrain, roads, load,
    /// departure hour), so every line built on it says "about" and "may" (specs/legibility.md, Decision 6).
    /// </summary>
    public static class CaravanEta
    {
        /// <summary>The home a caravan would leave from, the guess in ticks, and whether it can reach the tile over land at all.</summary>
        public struct Estimate
        {
            public Map home;
            public int ticks;
            public bool reachable;
            public bool Valid => home != null;
        }

        /// <summary>Tests: the colony has no home on the layer / no home can reach the tile.</summary>
        internal static bool TestNoHome, TestUnreachable;

        /// <summary>Ticks for a straight distance: tiles × ticks per tile × the detour factor, rounded and kept within half the int range.</summary>
        public static int Ticks(float tiles)
        {
            LivingWorldTuningDef t = Tuning.T;
            double ticks = Math.Round(tiles * (double)t.caravanEtaTicksPerTile * t.caravanEtaFactor);
            return (int)Math.Max(0.0, Math.Min(ticks, int.MaxValue / 2));
        }

        /// <summary>A caravan needing <paramref name="ticks"/> counts as in time for a storm in <paramref name="stormIn"/> ticks when it takes at most the tuned share of it.</summary>
        public static bool InTime(int ticks, int stormIn) => ticks <= Tuning.T.caravanEtaInTimeShare * (double)stormIn;

        /// <summary>
        /// The estimate from the player's nearest home on the tile's layer, one it can reach first: the rule of <see cref="Tributaries.ColonyFor"/> (homes on the
        /// planet's surface, reachable first, then nearest, ties by map id). Not valid for a tile that is not valid, on another layer than the surface, or with no home.
        /// </summary>
        public static Estimate FromHome(PlanetTile to)
        {
            var none = default(Estimate);
            if (!to.Valid || to.Layer == null || TestNoHome) return none;
            PlanetLayer layer = to.Layer;
            if (!layer.IsRootSurface) return none;
            Map best = null;
            bool bestReach = false;
            float bestDist = float.MaxValue;
            foreach (Map m in Find.Maps)
            {
                if (!m.IsPlayerHome || m.Parent is not Settlement || !m.Tile.Valid || m.Tile.Layer == null || !m.Tile.Layer.IsRootSurface || m.Tile.Layer != layer) continue;
                bool reach = !TestUnreachable && Find.WorldReachability.CanReach(to, m.Tile);
                float d = Find.WorldGrid.ApproxDistanceInTiles(to, m.Tile);
                bool better = best == null || (reach && !bestReach) || (reach == bestReach && (d < bestDist - 0.0001f || (Math.Abs(d - bestDist) <= 0.0001f && m.uniqueID < best.uniqueID)));
                if (!better) continue;
                best = m;
                bestReach = reach;
                bestDist = d;
            }
            if (best == null) return none;
            return new Estimate { home = best, ticks = Ticks(bestDist), reachable = bestReach };
        }

        internal static void ResetStatics()
        {
            TestNoHome = false;
            TestUnreachable = false;
        }
    }
}
