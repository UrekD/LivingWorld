using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Soft integration with World Tech Level (m00nl1ght.worldtechlevel; specs/compat-wave-d.md decision 7), by reflection and resolved lazily (the mod loads late, through
    /// LunarLoader): the world's level caps what factions learn and what Living World hands out by def: raiders' upgraded weapons, new peoples, tribute goods, orders,
    /// commissions and town xenotypes. Without the mod every cap is Archotech (none) and every filter lets everything through. A WTL member that does not resolve, or a
    /// WTL call that throws, leaves no cap, with one warning.
    /// </summary>
    public static class WtlCompat
    {
        public const string PackageId = "m00nl1ght.worldtechlevel";

        private static bool? active;
        private static string missing;
        private static bool warned;

        private static Func<FactionDef, TechLevel> filterLevel;
        private static Func<ThingDef, TechLevel> thingLevel;
        private static Func<XenotypeDef, TechLevel> xenotypeLevel;
        private static PropertyInfo currentProp;
        private static FieldInfo settingsField, filterWeaponsField, filterXenotypesField;
        private static FieldInfo weaponsValue, xenotypesValue;

        /// <summary>The mod is in the active list (case-insensitive).</summary>
        public static bool Expected => ModsConfig.IsActive(PackageId);

        /// <summary>The mod is active and everything resolved (cached).</summary>
        public static bool Active => active ??= Resolve();

        /// <summary>Fix N5: the cached resolution — null when never resolved. Reading this never resolves a
        /// member (no discovery).</summary>
        internal static bool? CachedActive => active;

        /// <summary>The members that did not resolve (null when all did, or when the mod is not active).</summary>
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
            var lost = new System.Collections.Generic.List<string>();
            Type wtl = AccessTools.TypeByName("WorldTechLevel.WorldTechLevel");
            Type util = AccessTools.TypeByName("WorldTechLevel.TechLevelUtility");
            if (wtl == null) lost.Add("WorldTechLevel");
            else
            {
                currentProp = AccessTools.Property(wtl, "Current");
                settingsField = AccessTools.Field(wtl, "Settings");
                if (currentProp == null || currentProp.PropertyType != typeof(TechLevel)) lost.Add("WorldTechLevel.Current");
                if (settingsField == null) lost.Add("WorldTechLevel.Settings");
                else
                {
                    filterWeaponsField = AccessTools.Field(settingsField.FieldType, "Filter_Weapons");
                    filterXenotypesField = AccessTools.Field(settingsField.FieldType, "Filter_Xenotypes");
                    weaponsValue = filterWeaponsField == null ? null : AccessTools.Field(filterWeaponsField.FieldType, "Value");
                    xenotypesValue = filterXenotypesField == null ? null : AccessTools.Field(filterXenotypesField.FieldType, "Value");
                    if (weaponsValue == null || weaponsValue.FieldType != typeof(bool)) lost.Add("Settings.Filter_Weapons");
                    if (xenotypesValue == null || xenotypesValue.FieldType != typeof(bool)) lost.Add("Settings.Filter_Xenotypes");
                }
            }
            if (util == null) lost.Add("TechLevelUtility");
            else
            {
                MethodInfo cap = AccessTools.DeclaredMethod(util, "CurrentFilterLevel", new[] { typeof(FactionDef) });
                if (cap == null || !cap.IsStatic || cap.ReturnType != typeof(TechLevel)) lost.Add("TechLevelUtility.CurrentFilterLevel");
                else filterLevel = (Func<FactionDef, TechLevel>)Delegate.CreateDelegate(typeof(Func<FactionDef, TechLevel>), cap);
                thingLevel = Bind<ThingDef>(util, lost);
                xenotypeLevel = Bind<XenotypeDef>(util, lost);
            }
            if (lost.Count == 0) return true;
            missing = string.Join(", ", lost);
            LWLog.Warning("World Tech Level is active but " + missing + " was not found; the world's tech level is not applied to Living World's raiders, peoples, goods and xenotypes");
            return false;
        }

        private static Func<T, TechLevel> Bind<T>(Type util, System.Collections.Generic.List<string> lost) where T : Def
        {
            foreach (MethodInfo m in util.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name != "MinRequiredTechLevel" || !m.IsGenericMethodDefinition || m.GetGenericArguments().Length != 1 || m.GetParameters().Length != 1) continue;
                return (Func<T, TechLevel>)Delegate.CreateDelegate(typeof(Func<T, TechLevel>), m.MakeGenericMethod(typeof(T)));
            }
            lost.Add("TechLevelUtility.MinRequiredTechLevel<" + typeof(T).Name + ">");
            return null;
        }

        private static void Warn(Exception e)
        {
            if (warned) return;
            warned = true;
            LWLog.Warning("World Tech Level's check threw, so nothing is capped: " + e.GetBaseException().Message);
        }

        /// <summary>The world's current level (Archotech, no cap, without the mod).</summary>
        private static TechLevel Current => (TechLevel)currentProp.GetValue(null);

        /// <summary>The level the faction's kind is held to: the world's level, or Archotech for a kind the mod excludes. Archotech without the mod and for no faction.</summary>
        public static TechLevel Cap(Faction f) => Cap(f?.def);

        public static TechLevel Cap(FactionDef d)
        {
            if (d == null || !Active) return TechLevel.Archotech;
            try
            {
                return filterLevel(d);
            }
            catch (Exception e)
            {
                Warn(e);
                return TechLevel.Archotech;
            }
        }

        /// <summary>A weapon the faction's raiders may carry: all of them unless the mod filters weapons, then those up to the faction's level.</summary>
        public static bool Allows(ThingDef d, Faction f)
        {
            if (d == null || !Active) return true;
            try
            {
                return !(bool)weaponsValue.GetValue(filterWeaponsField.GetValue(settingsField.GetValue(null))) || thingLevel(d) <= Cap(f);
            }
            catch (Exception e)
            {
                Warn(e);
                return true;
            }
        }

        /// <summary>A thing that may exist in the world: its level is within the world's.</summary>
        public static bool AllowsWorld(ThingDef d)
        {
            if (d == null || !Active) return true;
            try
            {
                return thingLevel(d) <= Current;
            }
            catch (Exception e)
            {
                Warn(e);
                return true;
            }
        }

        /// <summary>A xenotype the faction's people may be: all of them unless the mod filters xenotypes, then those up to the faction's level.</summary>
        public static bool AllowsXenotype(XenotypeDef d, Faction f)
        {
            if (d == null || !Active) return true;
            try
            {
                return !(bool)xenotypesValue.GetValue(filterXenotypesField.GetValue(settingsField.GetValue(null))) || xenotypeLevel(d) <= Cap(f);
            }
            catch (Exception e)
            {
                Warn(e);
                return true;
            }
        }

        // ---- Tests ----

        /// <summary>Tests: the world's level as the mod holds it (Archotech without it).</summary>
        internal static TechLevel World => Active ? Current : TechLevel.Archotech;

        /// <summary>Tests: sets the world's level; Dispose puts the old one back.</summary>
        internal static IDisposable TestWorldLevel(TechLevel t)
        {
            if (!Active) throw new InvalidOperationException("World Tech Level is not active");
            var scope = new LevelScope(Current);
            TestSetWorldLevel(t);
            return scope;
        }

        internal static void TestSetWorldLevel(TechLevel t)
        {
            if (!Active) throw new InvalidOperationException("World Tech Level is not active");
            currentProp.SetValue(null, t);
        }

        /// <summary>
        /// Tests: kinds the mod does not cap (its "excluded factions" setting, in memory only; <see cref="Cap(FactionDef)"/> reads Archotech for them). The game creates the Empire and
        /// the Traders Guild again whenever a save loads, whatever the world's generation filtered out, so a capped world holds them at Ultra and Spacer.
        /// </summary>
        internal static void TestExcludeFactions(params string[] defNames)
        {
            if (!Active) throw new InvalidOperationException("World Tech Level is not active");
            FieldInfo excluded = AccessTools.Field(settingsField.FieldType, "FactionsExcluded");
            if (excluded == null) throw new InvalidOperationException("Settings.FactionsExcluded was not found");
            object entry = excluded.GetValue(settingsField.GetValue(null));
            var list = (System.Collections.Generic.List<string>)AccessTools.Field(entry.GetType(), "Value").GetValue(entry);
            foreach (string n in defNames)
                if (!list.Contains(n)) list.Add(n);
        }

        private sealed class LevelScope : IDisposable
        {
            private readonly TechLevel old;
            public LevelScope(TechLevel old) => this.old = old;
            public void Dispose() => TestSetWorldLevel(old);
        }
    }
}
