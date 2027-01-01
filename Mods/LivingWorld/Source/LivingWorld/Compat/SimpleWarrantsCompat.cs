using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace LivingWorld;

internal static class SimpleWarrantsCompat
{
    private static FieldInfo hunt;

    // Simple Warrants owns the target only for the duration of its RaidEnemy call.
    // A normal raid may also acquire a warrant, but only when the raiders arrive.
    internal static bool Hunting => hunt?.GetValue(null) is true;

    internal static void Init()
    {
        if (ModLister.GetActiveModWithIdentifier("pb3n.simplewarrants", ignorePostfix: true) == null) return;
        if (!Bind(AccessTools.TypeByName("SimpleWarrants.IncidentWorker_Raid_TryGenerateRaidInfo_Patch")))
            LWLog.Warning("Simple Warrants' hunt flag has changed. Hunts will use the normal raid rules.");
    }

    internal static bool Bind(Type patch)
    {
        FieldInfo flag = patch?.GetField("huntForWarrant", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        hunt = flag?.FieldType == typeof(bool) && !flag.IsLiteral && !flag.IsInitOnly ? flag : null;
        return hunt != null;
    }
}
