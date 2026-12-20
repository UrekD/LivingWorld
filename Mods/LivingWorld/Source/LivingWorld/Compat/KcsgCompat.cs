using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.BaseGen;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Soft integration with the Kit's Custom Structure Generation (KCSG) that ships in Vanilla Expanded Framework (packageId
    /// oskarpotocki.vanillafactionsexpanded.core): a faction whose def carries <c>KCSG.CustomGenOption</c> gets a settlement map from
    /// <c>KCSG.GenStep_Settlement</c>, which replaces vanilla's town step. Living World steers only what KCSG reads (the defenders' points) and leaves the layout
    /// alone. Everything goes through reflection; an unresolved member disables the integration (tests fail on a folder that has the mod).
    /// </summary>
    public static class KcsgCompat
    {
        public const string PackageId = "oskarpotocki.vanillafactionsexpanded.core";

        private static bool? active;
        private static string missing;
        private static MethodBase scatterAt, settlementResolve;
        private static Type extensionType;
        private static FieldInfo chooseFromLayouts, genOptionExtension, genOptionLayout, genOptionStructure, layoutDefense, defenseMultiplier, defenseKind;

        /// <summary>The mod is in the active list (case-insensitive).</summary>
        public static bool Expected => ModsConfig.IsActive(PackageId);

        /// <summary>The mod is active and every member this integration reads resolved (cached).</summary>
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

        internal static MethodBase ScatterAt => Active ? scatterAt : null;
        internal static MethodBase SettlementResolve => Active ? settlementResolve : null;

        private static bool Resolve()
        {
            missing = null;
            if (!Expected) return false;
            var lost = new List<string>();
            Type step = AccessTools.TypeByName("KCSG.GenStep_Settlement");
            Type symbol = AccessTools.TypeByName("KCSG.SymbolResolver_Settlement");
            extensionType = AccessTools.TypeByName("KCSG.CustomGenOption");
            Type genOption = AccessTools.TypeByName("KCSG.GenOption");
            Type layout = AccessTools.TypeByName("KCSG.SettlementLayoutDef");
            Type defense = AccessTools.TypeByName("KCSG.DefenseOptions");
            scatterAt = step == null ? null : AccessTools.DeclaredMethod(step, "ScatterAt", new[] { typeof(IntVec3), typeof(Map), typeof(GenStepParams), typeof(int) });
            settlementResolve = symbol == null ? null : AccessTools.DeclaredMethod(symbol, "Resolve", new[] { typeof(ResolveParams) });
            chooseFromLayouts = extensionType == null ? null : AccessTools.Field(extensionType, "chooseFromlayouts");
            genOptionExtension = genOption == null ? null : AccessTools.Field(genOption, "customGenExt");
            genOptionStructure = genOption == null ? null : AccessTools.Field(genOption, "structureLayout");
            genOptionLayout = genOption == null ? null : AccessTools.Field(genOption, "settlementLayout");
            layoutDefense = layout == null ? null : AccessTools.Field(layout, "defenseOptions");
            defenseMultiplier = defense == null ? null : AccessTools.Field(defense, "pawnGroupMultiplier");
            defenseKind = defense == null ? null : AccessTools.Field(defense, "groupKindDef");
            // Our patches bind by name and type: the parameters "map" and "rp", and a step that still is a vanilla GenStep_Settlement (the prefix's __instance). A change upstream would
            // make the patch throw in PatchAllSafely while the adapter read as ready.
            if (step != null && !typeof(GenStep_Settlement).IsAssignableFrom(step)) scatterAt = null;
            if (scatterAt != null && !Array.Exists(scatterAt.GetParameters(), p => p.Name == "map" && p.ParameterType == typeof(Map))) scatterAt = null;
            if (settlementResolve != null && settlementResolve.GetParameters()[0].Name != "rp") settlementResolve = null;
            if (scatterAt == null) lost.Add("KCSG.GenStep_Settlement.ScatterAt (a GenStep_Settlement with a Map map parameter)");
            if (settlementResolve == null) lost.Add("KCSG.SymbolResolver_Settlement.Resolve (ResolveParams rp)");
            if (extensionType == null) lost.Add("KCSG.CustomGenOption");
            else if (chooseFromLayouts == null) lost.Add("KCSG.CustomGenOption.chooseFromlayouts");
            if (genOptionExtension == null) lost.Add("KCSG.GenOption.customGenExt");
            if (genOptionStructure == null) lost.Add("KCSG.GenOption.structureLayout");
            if (genOptionLayout == null) lost.Add("KCSG.GenOption.settlementLayout");
            if (layoutDefense == null) lost.Add("KCSG.SettlementLayoutDef.defenseOptions");
            if (defenseMultiplier == null) lost.Add("KCSG.DefenseOptions.pawnGroupMultiplier");
            if (defenseKind == null) lost.Add("KCSG.DefenseOptions.groupKindDef");
            if (lost.Count == 0) return true;
            missing = string.Join(", ", lost);
            LWLog.Warning("Vanilla Expanded Framework is active but KCSG members were not found (" + missing + "); Living World cannot adjust the defenders' points of KCSG towns");
            return false;
        }

        internal static DefModExtension ExtensionOf(Faction f)
        {
            List<DefModExtension> list = f?.def?.modExtensions;
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && extensionType.IsInstanceOfType(list[i])) return list[i];
            return null;
        }

        /// <summary>The faction's def has a <c>KCSG.CustomGenOption</c> extension: its settlements are KCSG's.</summary>
        public static bool Generates(Faction f) => Active && ExtensionOf(f) != null;

        /// <summary>The faction's extension chooses from single structure layouts (not settlement layouts).</summary>
        internal static bool SingleLayout(Faction f)
        {
            DefModExtension ext = Active ? ExtensionOf(f) : null;
            return ext != null && chooseFromLayouts.GetValue(ext) is ICollection { Count: > 0 };
        }

        /// <summary>KCSG multiplies the defenders' points by this when it resolves the town: the last settlement layout's factor of the session (1 before any), read now.</summary>
        internal static float PointsFactor()
        {
            object layout = Active ? genOptionLayout.GetValue(null) : null;
            object defense = layout == null ? null : layoutDefense.GetValue(layout);
            return defense == null ? 1f : (float)defenseMultiplier.GetValue(defense);
        }

        /// <summary>The def name of the layout the last KCSG town was made from (a settlement layout, or the single structure layout of a faction that has them), for logs and tests.</summary>
        internal static string LayoutName()
        {
            if (!Active) return "none";
            object ext = genOptionExtension.GetValue(null);
            bool single = ext != null && chooseFromLayouts.GetValue(ext) is ICollection { Count: > 0 };
            return ((single ? genOptionStructure : genOptionLayout).GetValue(null) as Def)?.defName ?? "none";
        }

        /// <summary>The kind of group KCSG makes for the town it resolves now: a single layout's is the settlement kind, a settlement layout's its own (default the settlement kind).</summary>
        internal static PawnGroupKindDef GroupKind()
        {
            if (!Active) return PawnGroupKindDefOf.Settlement;
            object ext = genOptionExtension.GetValue(null);
            if (ext != null && chooseFromLayouts.GetValue(ext) is ICollection { Count: > 0 }) return PawnGroupKindDefOf.Settlement;
            object layout = genOptionLayout.GetValue(null);
            object defense = layout == null ? null : layoutDefense.GetValue(layout);
            return defense == null ? PawnGroupKindDefOf.Settlement : defenseKind.GetValue(defense) as PawnGroupKindDef ?? PawnGroupKindDefOf.Settlement;
        }
    }

    /// <summary>KCSG's town step: the same hooks as vanilla's step, so the town's context opens before it and the post pass runs after it.</summary>
    [HarmonyPatch]
    public static class Patch_KcsgGenStep_ScatterAt
    {
        public static bool Prepare() => KcsgCompat.Active;

        public static MethodBase TargetMethod() => KcsgCompat.ScatterAt;

        public static void Prefix(GenStep_Settlement __instance, Map map, out bool __state)
        {
            __state = map != null && __instance != null;
            if (!__state) return;
            try
            {
                // Faiths and peoples use the town even if Begin leaves the map's parameters alone.
                TownMixScope.MapTown = map.Parent is Settlement owner && map.ParentFaction == owner.Faction ? owner.GetComponent<CompSettlementLife>() : null;
                TownMaps.ForgetRecord(map);
                TownMaps.Begin(__instance, map, TownGen.Kcsg);
            }
            catch (Exception e)
            {
                TownMaps.Abandon("kcsg begin", e);
            }
        }

        public static void Postfix(Map map, bool __state)
        {
            if (!__state) return;
            try
            {
                TownMaps.PostPass(map);
            }
            catch (Exception e)
            {
                TownMaps.Fail("kcsg post pass", e);
            }
        }

        public static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state)
            {
                TownMixScope.MapTown = null;
                TownMaps.End();
            }
            return __exception;
        }
    }

    /// <summary>KCSG's settlement symbol: sets the defenders' points it reads, and nothing else.</summary>
    [HarmonyPatch]
    public static class Patch_KcsgSettlement_Resolve
    {
        public static bool Prepare() => KcsgCompat.Active;

        public static MethodBase TargetMethod() => KcsgCompat.SettlementResolve;

        public static void Prefix(ref ResolveParams rp)
        {
            try
            {
                // A copy, so a failure part way leaves KCSG's parameters whole.
                ResolveParams changed = rp;
                TownMaps.ApplyKcsg(ref changed);
                rp = changed;
            }
            catch (Exception e)
            {
                TownMaps.Abandon("kcsg resolve", e);
            }
        }
    }
}
