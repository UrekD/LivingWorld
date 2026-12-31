using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Smarter Combat AI leads the pawns of a raid itself and picks their targets. An avenger who hunts their nemesis stays with the game's own AI,
    /// for as long as the hunt lasts; everybody else in the raid is that mod's.
    /// </summary>
    public static class SmarterCombatCompat
    {
        public const string PackageId = "smartercombatai.core";

        private static bool? active;
        private static MethodBase forPawn;

        public static bool Expected => ModsConfig.IsActive(PackageId);

        /// <summary>Active and the patched member resolved (cached).</summary>
        public static bool Active => active ??= Resolve();

        internal static MethodBase ForPawnMethod => Active ? forPawn : null;

        private static bool Resolve()
        {
            if (!Expected) return false;
            Type table = AccessTools.TypeByName("SmarterCombatAI.Control.ControlTable");
            forPawn = table == null ? null : AccessTools.DeclaredMethod(table, "ForPawn", new[] { typeof(Pawn) });
            // The patch binds the parameter by name.
            if (forPawn != null && forPawn.GetParameters()[0].Name == "pawn") return true;
            LWLog.Warning("Smarter Combat AI is active but ControlTable.ForPawn(Pawn pawn) was not found; it leads avengers too, and they may not go for the one they swore to kill");
            return false;
        }
    }

    /// <summary>The default answer of that lookup is "not controlled": the pawn is left to the game's AI.</summary>
    [HarmonyPatch]
    public static class Patch_SCA_ForPawn_Feuds
    {
        public static bool Prepare() => SmarterCombatCompat.Active;

        public static MethodBase TargetMethod() => SmarterCombatCompat.ForPawnMethod;

        public static bool Prefix(Pawn pawn) => Feuds.Quarry(pawn) == null;
    }
}
