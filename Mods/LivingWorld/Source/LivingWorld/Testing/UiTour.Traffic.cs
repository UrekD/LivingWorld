using System;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class TrafficTour
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        /// <summary>After the settings step: the Scale section at Normal, Bustling and the default, then the previous level is
        /// restored.</summary>
        private static void Postfix(bool __runOriginal)
        {
            int at = __runOriginal ? steps.FindIndex(s => s.name == "settings") : -1;
            if (at < 0) return;
            steps.Insert(at + 1, ("traffic-normal", () =>
            {
                levelBefore = LivingWorldMod.Stored.worldTraffic;
                ShowTraffic(WorldTraffic.Normal);
            }));
            steps.Insert(at + 2, ("traffic-bustling", () => ShowTraffic(WorldTraffic.Bustling)));
            steps.Insert(at + 3, ("traffic-default", () => ShowTraffic(WorldTraffic.Busy)));
            steps.Insert(at + 4, ("traffic-restore", () => ShowTraffic(levelBefore)));
            if (at < firstTraceStep)
            {
                firstTraceStep += 4;
                endTraceStep += 4;
            }
        }
    }

    private static WorldTraffic levelBefore = WorldTraffic.Busy;

    /// <summary>The traffic row's texts must all be translated (a raw key on screen would pass a screenshot), then the settings window is
    /// shown scrolled to the Scale section at the level.</summary>
    private static void ShowTraffic(WorldTraffic level)
    {
        foreach (string key in new[] { "LW_Settings_WorldTraffic", "LW_Settings_WorldTrafficDesc", "LW_Settings_NpcVisitors", "LW_Settings_NpcVisitorsDesc", "LW_Settings_MaxParties", "LW_Settings_MaxPartiesLive", "LW_Settings_MaxPartiesExact", "LW_WorldTraffic_" + level })
            if (!key.CanTranslate())
                throw new InvalidOperationException($"The traffic settings row has no text for {key}");
        LivingWorldMod.Stored.worldTraffic = level;
        ShowSettingsScrolled(200f);
    }
}
