using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal static class DynamicTradeCompat
{
    internal const string PackageId = "zeracronius.dynamictradeinterface";
    internal const string WindowName = "DynamicTradeInterface.UserInterface.Window_DynamicTrade";
    internal static bool Active { get; private set; }

    internal static void Init(Harmony harmony)
    {
        if (ModLister.GetActiveModWithIdentifier(PackageId, ignorePostfix: true) == null) return;
        Active = TryPatch(harmony, AccessTools.TypeByName(WindowName));
        if (!Active) LWLog.Warning("Dynamic Trade Interface has changed. Its trade window cannot show the Living World order button.");
    }

    internal static bool TryPatch(Harmony harmony, Type window)
    {
        if (window == null || !window.IsSubclassOf(typeof(Window)) || window.IsAbstract) return false;
        ConstructorInfo create = AccessTools.DeclaredConstructor(window, new[] { typeof(bool) });
        MethodInfo open = AccessTools.DeclaredMethod(window, nameof(Window.PreOpen), Type.EmptyTypes);
        MethodInfo draw = AccessTools.DeclaredMethod(window, nameof(Window.DoWindowContents), new[] { typeof(Rect) });
        if (create == null || create.GetParameters()[0].ParameterType != typeof(bool)
            || open?.GetBaseDefinition().DeclaringType != typeof(Window)
            || draw?.GetBaseDefinition().DeclaringType != typeof(Window)) return false;
        harmony.Patch(create, postfix: new HarmonyMethod(typeof(DynamicTradeCompat), nameof(Bind)));
        harmony.Patch(open, postfix: new HarmonyMethod(typeof(TradeOrderChoice), nameof(TradeOrderChoice.Open)));
        harmony.Patch(draw, prefix: new HarmonyMethod(typeof(DynamicTradeCompat), nameof(Draw)));
        return true;
    }

    // DTI builds its window inside Dialog_Trade.PostOpen, before it removes the original from the stack.
    private static void Bind(Window __instance, bool __0, bool __runOriginal, MethodBase __originalMethod)
    {
        if (__runOriginal && !__0 && __instance.GetType() == __originalMethod.DeclaringType)
            TradeOrderChoice.BindReplacement(__instance);
    }

    private static void Draw(Window __instance, ref Rect __0, bool __runOriginal)
    {
        if (__runOriginal) TradeOrderChoice.Draw(__instance, ref __0, replacement: true);
    }
}
