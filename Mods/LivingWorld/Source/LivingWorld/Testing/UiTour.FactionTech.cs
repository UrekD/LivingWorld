using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class FactionTechTour
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        /// <summary>Inserted after the settings step; the trace-step indices shift up by the two insertions.</summary>
        private static void Postfix(bool __runOriginal)
        {
            int at = __runOriginal ? steps.FindIndex(s => s.name == "settings") : -1;
            if (at < 0) return;
            steps.Insert(at + 1, ("faction-tech-toggle", ShowFactionTechToggle));
            steps.Insert(at + 2, ("faction-tech-reset", ShowFactionTechReset));
            if (at < firstTraceStep)
            {
                firstTraceStep += 2;
                endTraceStep += 2;
            }
        }
    }

    /// <summary>The settings window scrolled so the "Factions learn new ages" checkbox (first column, about a third down) is in
    /// view.</summary>
    private static void ShowFactionTechToggle() => ShowSettingsScrolled(150f);

    /// <summary>The settings window scrolled to its end: the "Reset faction tech levels" button is below the second column.</summary>
    private static void ShowFactionTechReset() => ShowSettingsScrolled(100000f);

    private static void ShowSettingsScrolled(float y)
    {
        Mod mod = LoadedModManager.GetMod<LivingWorldMod>();
        if (Find.WindowStack.WindowOfType<Dialog_ModSettings>() == null) Find.WindowStack.Add(new Dialog_ModSettings(mod));
        Traverse scroll = Traverse.Create(mod).Field("settingsScroll");
        // The scroll view clamps to last frame's measured height, so scroll only after the window has drawn.
        nextFrame = () => scroll.SetValue(new Vector2(0f, y));
    }
}
