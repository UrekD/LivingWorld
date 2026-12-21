using System;
using HarmonyLib;
using RimWorld.Planet;

namespace LivingWorld
{
    /// <summary>
    /// A Vehicle Framework <c>VehicleCaravan</c> moves with a pather of its own, so the road job that drives the plain
    /// caravan's is not offered to it. Detection by type name; no references.
    /// </summary>
    public static class VehiclesCompat
    {
        public const string PackageId = "smashphil.vehicleframework";

        private static bool? active;
        private static string missing;
        private static Type caravanType;

        public static bool Expected => Verse.ModsConfig.IsActive(PackageId);

        /// <summary>Active and its caravan type resolved (cached).</summary>
        public static bool Active => active ??= Resolve();

        /// <summary>The members that did not resolve; null when all did or the mod is not active.</summary>
        internal static string Missing
        {
            get
            {
                _ = Active;
                return missing;
            }
        }

        private static bool Resolve()
        {
            missing = null;
            if (!Expected) return false;
            caravanType = AccessTools.TypeByName("Vehicles.World.VehicleCaravan");
            if (caravanType != null && typeof(Caravan).IsAssignableFrom(caravanType)) return true;
            missing = "Vehicles.World.VehicleCaravan";
            LWLog.Warning("Vehicle Framework is active but Vehicles.World.VehicleCaravan was not found; vehicle caravans are treated as other caravan subclasses");
            return false;
        }

        public static bool IsVehicleCaravan(WorldObject o) => Active && o != null && caravanType.IsInstanceOfType(o);
    }
}
