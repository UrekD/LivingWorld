using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class AuditSettings
    {
        internal static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        private static void Postfix()
        {
            steps.Add(("audit-settings-missing", () =>
            {
                CloseDialogs();
                Find.MainTabsRoot.EscapeCurrentTab(false);
                var mod = LoadedModManager.GetMod<LivingWorldMod>();
                var scroll = Traverse.Create(mod).Field("settingsScroll");
                var old = scroll.GetValue<Vector2>();
                var tuning = LWDefOf.LW_Tuning;
                int hits = MissingTuning.repaints;
                HoldTraceFixture(() =>
                {
                    scroll.SetValue(old);
                    Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), doCloseSound: false);
                    if (LWDefOf.LW_Tuning != tuning || MissingTuning.repaints == hits)
                        throw new InvalidOperationException("D3 missing repaint or tuning was not restored");
                });
                ShowSettingsScrolled(10000f);
            }));
        }
    }

    [HarmonyPatch(typeof(LivingWorldMod), nameof(LivingWorldMod.DoSettingsWindowContents))]
    private static class MissingTuning
    {
        internal static int repaints;
        private static bool Prepare() => AuditSettings.Prepare();

        private static void Prefix(out LivingWorldTuningDef __state)
        {
            __state = null;
            if (step < 0 || step >= steps.Count || steps[step].name != "audit-settings-missing") return;
            __state = LWDefOf.LW_Tuning;
            LWDefOf.LW_Tuning = null;
        }

        private static void Finalizer(LivingWorldTuningDef __state, Exception __exception)
        {
            if (__state == null) return;
            LWDefOf.LW_Tuning = __state;
            if (__exception == null && Event.current?.type == EventType.Repaint && ++repaints == 1)
                Log.Message("[LivingWorld:ui] D3 settings repainted without tuning and restored");
        }
    }
}
