using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using UnityEngine.InputSystem;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch]
    private static class AuditRoadsTour
    {
        private static Dialog_ModSettings window;
        private static string description;
        private static int hovered, painted;

        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        [HarmonyPostfix, HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static void Register(bool __runOriginal)
        {
            int at = __runOriginal ? steps.FindIndex(s => s.name == "settings") : -1;
            if (at < 0) return;
            steps.Insert(at + 1, ("audit-roads", Show));
            if (at < firstTraceStep)
            {
                firstTraceStep++;
                endTraceStep++;
            }
        }

        private static void Show()
        {
            var prior = Find.WindowStack.WindowOfType<Dialog_ModSettings>();
            var mod = LoadedModManager.GetMod<LivingWorldMod>();
            var scroll = Traverse.Create(mod).Field("settingsScroll");
            var before = scroll.GetValue<Vector2>();
            Vector2 mouse = Input.mousePosition;
            bool enabled = LivingWorldMod.Stored.roads;
            hovered = painted = 0;
            description = "LW_Settings_RoadsDesc".Translate().Resolve();
            HoldTraceFixture(() =>
            {
                var dialog = window;
                window = null;
                if (prior == null && dialog?.IsOpen == true) dialog.Close();
                scroll.SetValue(before);
                InputSystem.QueueMouseMove(mouse);
                if (LivingWorldMod.Stored.roads != enabled || scroll.GetValue<Vector2>() != before
                    || Find.WindowStack.WindowOfType<Dialog_ModSettings>() != prior)
                    throw new InvalidOperationException("audit-roads settings were not restored");
                Log.Message($"[LivingWorld:ui] audit-roads hovers={hovered} repaints={painted} settings restored");
            });
            ShowSettingsScrolled(350f);
            window = Find.WindowStack.WindowOfType<Dialog_ModSettings>();
            // A settings-window repaint alone would make LegacyRepaint announce readiness before the hover delay.
            nextFrame += AwaitTooltip;
        }

        private static void AwaitTooltip()
        {
            if (painted == 0) nextFrame = AwaitTooltip;
        }

        // Hover the rectangle supplied by the actual settings listing. Let the host handle the delay and drawing.
        [HarmonyPostfix, HarmonyPatch(typeof(TooltipHandler), nameof(TooltipHandler.TipRegion), typeof(Rect), typeof(TipSignal))]
        private static void Hover(Rect rect, TipSignal tip)
        {
            if (window == null || Find.WindowStack.currentlyDrawnWindow != window
                || Event.current.type != EventType.Repaint || tip.text != description) return;
            Vector2 at = GUIUtility.GUIToScreenPoint(rect.center);
            if (Verse.Mouse.IsOver(rect)) hovered++;
            else InputSystem.QueueMouseMove(new Vector2(at.x, Screen.height - at.y));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ActiveTip), "DrawInner")]
        private static void Painted(Rect bgRect, string label)
        {
            if (window == null || hovered == 0 || Event.current.type != EventType.Repaint || label != description) return;
            if (++painted != 1) return;
            var min = GUIUtility.GUIToScreenPoint(bgRect.min);
            var max = GUIUtility.GUIToScreenPoint(bgRect.max);
            Log.Message($"[LivingWorld:ui] audit-roads tooltip {min} to {max} {label}");
            if (!label.Contains("neglected roads can decay if builders or endpoints disappear or turn hostile") || label.Contains("trade stops"))
                nextFrame = () => throw new InvalidOperationException("audit-roads tooltip has incorrect wording");
            else if (min.x < 0 || min.y < 0 || max.x > Screen.width || max.y > Screen.height
                || Text.CalcHeight(label, bgRect.width - 8f) > bgRect.height - 8f)
                nextFrame = () => throw new InvalidOperationException("audit-roads tooltip does not fit");
            else if (waitingForRepaint) MarkReady();
        }
    }
}
