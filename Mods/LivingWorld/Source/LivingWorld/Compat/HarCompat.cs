using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Humanoid Alien Races restricts which weapons and xenotypes a race may use; Living World's raider-weapon and
    /// town-xenotype picks do not know that, so both are asked here first (every answer true without the mod).
    /// </summary>
    public static class HarCompat
    {
        public const string PackageId = "erdelf.humanoidalienraces";

        private static bool? active;
        private static string missing;
        private static Func<ThingDef, ThingDef, bool> canEquip;
        private static Func<XenotypeDef, ThingDef, bool> canUseXenotype;
        private static bool warned;

        public static bool Expected => ModsConfig.IsActive(PackageId);

        /// <summary>Active and both restriction checks resolved (cached).</summary>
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
            Type settings = AccessTools.TypeByName("AlienRace.RaceRestrictionSettings");
            System.Reflection.MethodInfo equip = settings == null ? null : AccessTools.DeclaredMethod(settings, "CanEquip", new[] { typeof(ThingDef), typeof(ThingDef) });
            System.Reflection.MethodInfo xeno = settings == null ? null : AccessTools.DeclaredMethod(settings, "CanUseXenotype", new[] { typeof(XenotypeDef), typeof(ThingDef) });
            if (equip != null && xeno != null && equip.IsStatic && xeno.IsStatic && equip.ReturnType == typeof(bool) && xeno.ReturnType == typeof(bool))
            {
                canEquip = (Func<ThingDef, ThingDef, bool>)Delegate.CreateDelegate(typeof(Func<ThingDef, ThingDef, bool>), equip);
                canUseXenotype = (Func<XenotypeDef, ThingDef, bool>)Delegate.CreateDelegate(typeof(Func<XenotypeDef, ThingDef, bool>), xeno);
                return true;
            }
            missing = settings == null ? "AlienRace.RaceRestrictionSettings" : (equip == null ? "RaceRestrictionSettings.CanEquip " : "") + (xeno == null ? "RaceRestrictionSettings.CanUseXenotype" : "");
            LWLog.Warning("Humanoid Alien Races is active but " + missing.Trim() + " was not found; race restrictions are not applied to raiders' weapons and town xenotypes");
            return false;
        }

        /// <summary>May carry the weapon; true without HAR or when its check throws (one warning).</summary>
        public static bool CanEquip(ThingDef weapon, ThingDef race)
        {
            if (!Active) return true;
            try
            {
                return canEquip(weapon, race);
            }
            catch (Exception e)
            {
                Warn(e);
                return true;
            }
        }

        /// <summary>May be of the xenotype; true without HAR or when its check throws (one warning).</summary>
        public static bool CanUseXenotype(XenotypeDef x, ThingDef race)
        {
            if (!Active) return true;
            try
            {
                return canUseXenotype(x, race);
            }
            catch (Exception e)
            {
                Warn(e);
                return true;
            }
        }

        private static void Warn(Exception e)
        {
            if (warned) return;
            warned = true;
            LWLog.Warning("Humanoid Alien Races' restriction check threw, so nothing is filtered: " + e.GetBaseException().Message);
        }
    }
}
