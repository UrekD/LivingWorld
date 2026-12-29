using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// How far "nearby" reaches for a colony. On a crowded planet the base range of a feature holds; a remote colony's
    /// neighbours are simply farther away, so the range stretches to its few nearest towns (capped).
    /// </summary>
    public static class Neighbourhood
    {
        public const float MaxRadius = 40f;
        private const int Towns = 4;
        private static PlanetTile cachedTile = PlanetTile.Invalid;
        private static int cachedTick = -1;
        private static float cachedReach;
        private static readonly List<float> distances = new List<float>();

        /// <summary>How many days after the landing nobody asks the colony for anything it would have to build, make or fight for.</summary>
        internal const int FirstDays = 15;
        /// <summary>Tests: the first days are over.</summary>
        internal static bool TestSettledIn;

        /// <summary>
        /// The colony's first days: no merchant brings an order of their own, no town offers a road contract and nobody posts a bounty. Counted from the start of the game, so
        /// a second colony, or a save that adds the mod later, is past them.
        /// </summary>
        internal static bool InFirstDays(int now) => !TestSettledIn && now < FirstDays * GenDate.TicksPerDay;

        /// <summary>The colony the world deals with: the first player home on the planet's surface (not orbit or space).</summary>
        public static Map Home
        {
            get
            {
                List<Map> maps = Find.Maps;
                if (maps == null) return null;
                foreach (Map m in maps)
                    if (OnSurface(m)) return m;
                return null;
            }
        }

        /// <summary>The first live colony settlement that can handle this visit. A gravship landing alone is not a settlement.</summary>
        internal static Map SettlementHome(System.Predicate<Map> eligible = null)
        {
            if (Find.Maps == null) return null;
            foreach (Map map in Find.Maps)
                if (map?.Parent is Settlement town && Invitations.GoodHome(map) && town.Tile == map.Tile
                    && (eligible == null || eligible(map))) return map;
            return null;
        }

        /// <summary>A player home on the planet's surface: a colony that people of the world can walk to.</summary>
        internal static bool OnSurface(Map m) => m.IsPlayerHome && m.Tile.Valid && m.Tile.Layer != null && m.Tile.Layer.IsRootSurface;

        /// <summary>A comms console the colony could use right now stands on one of its home maps.</summary>
        internal static bool HasRadio => Find.Maps.Any(m => m.IsPlayerHome && m.listerBuildings.AllBuildingsColonistOfDef(ThingDefOf.CommsConsole)
            .Any(b => b is Building_CommsConsole { CanUseCommsNow: true }));

        /// <summary>The feature's base range, stretched to reach the colony's nearest few towns.</summary>
        public static float Radius(PlanetTile home, float baseRange) => Mathf.Max(baseRange, Mathf.Min(MaxRadius, Reach(home)));

        /// <summary>
        /// <see cref="Radius"/> for a page or tab: the same value, but a stale cache is not refreshed — the simulation reads the cache, so a UI call must not stamp it.
        /// </summary>
        public static float RadiusNoStore(PlanetTile home, float baseRange) => Mathf.Max(baseRange, Mathf.Min(MaxRadius, ReachNoStore(home)));

        /// <summary>Distance to the colony's few nearest NPC towns (a little beyond the farthest of them).</summary>
        public static float Reach(PlanetTile home)
        {
            int now = Find.TickManager.TicksGame;
            if (home == cachedTile && now - cachedTick < GenDate.TicksPerDay) return cachedReach;
            cachedReach = ComputeReach(home);
            cachedTile = home;
            cachedTick = now;
            return cachedReach;
        }

        /// <summary><see cref="Reach"/> that never writes the cache (UI readers).</summary>
        public static float ReachNoStore(PlanetTile home)
        {
            int now = Find.TickManager.TicksGame;
            return home == cachedTile && now - cachedTick < GenDate.TicksPerDay ? cachedReach : ComputeReach(home);
        }

        internal static bool TryCachedReach(PlanetTile home, out float reach)
        {
            reach = cachedReach;
            return cachedTick >= 0 && home == cachedTile && Find.TickManager.TicksGame - cachedTick < GenDate.TicksPerDay;
        }

        private static float ComputeReach(PlanetTile home)
        {
            distances.Clear();
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s.Faction != null && !s.Faction.IsPlayer && !EmpireCompat.IsForeignManagedColony(s) && s.Tile.Layer == home.Layer)
                    distances.Add(Find.WorldGrid.ApproxDistanceInTiles(home, s.Tile));
            distances.Sort();
            return distances.Count == 0 ? 0f : distances[Mathf.Min(Towns, distances.Count) - 1] * 1.05f;
        }

        public static void Reset()
        {
            cachedTile = PlanetTile.Invalid;
            cachedTick = -1;
        }
    }
}
