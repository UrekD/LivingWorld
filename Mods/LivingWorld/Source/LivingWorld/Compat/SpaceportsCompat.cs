using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// With a Rimsential Spaceports pad and beacon on the map, spacefaring factions' visitors and traders fly in by
    /// shuttle and do not also walk across the world map. Detection by defName only, no types.
    /// </summary>
    public static class SpaceportsCompat
    {
        private static bool? active;

        public static bool Active => active ??= ModLister.GetActiveModWithIdentifier("zal.spaceports", ignorePostfix: true) != null;

        public static bool WouldFly(Map map, Faction faction)
        {
            if (!Active || map == null || faction == null || faction.def.techLevel <= TechLevel.Neolithic) return false;
            bool pad = false, beacon = false;
            foreach (Building b in map.listerBuildings.allBuildingsColonist)
            {
                if (b.def.defName == "Spaceports_ShuttleLandingPad") pad = true;
                else if (b.def.defName == "Spaceports_Beacon") beacon = true;
                if (pad && beacon) return true;
            }
            return false;
        }
    }
}
