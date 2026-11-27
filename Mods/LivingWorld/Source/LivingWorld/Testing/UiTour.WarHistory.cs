using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class WarHistoryTour
        {
            private static bool Prepare() =>
                (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                    ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            private static void Postfix(bool __runOriginal)
            {
                if (!__runOriginal || steps.Count == 0 || steps[0].name != "map"
                    || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
                steps.Insert(endTraceStep++, ("war-history", ShowWars));
            }
        }

        private static void ShowWars()
        {
            // The focused tour can start while the harness is still driving early ticks.
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = ShowWars;
                return;
            }
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Wars tour requires a live world");
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            var (previous, current, silent, peace) = WarHistoryChecks.Fixture();
            var button = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var window = (MainTabWindow_Chronicle)button.TabWindow;
            var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            int index = pages.FindIndex(p => p is Page_Wars);
            var page = pages[index];
            var preview = new WarHistoryPreview(comp, new() { current, silent, previous }, new() { entries = new() { peace } });
            var speed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                try { Find.MainTabsRoot.EscapeCurrentTab(playSound: false); }
                finally { pages[index] = page; Find.TickManager.CurTimeSpeed = speed; }
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            pages[index] = preview;
            Find.MainTabsRoot.SetCurrentTab(button, playSound: false);
            window.SelectPage(index);
            string rematch = "LW_WarHistory_PreviousAccount".Translate(peace.DateString, peace.text).Resolve();
            string ended = "LW_WarHistory_Account".Translate(peace.DateString, peace.text).Resolve();
            long offset = (long)SimClock.TicksAbs - SimClock.Now;
            string dateOnly = "LW_WarHistory_Date".Translate(GenDate.DateFullStringAt(offset + silent.endTicks, Vector2.zero)).Resolve();
            bool StartsWithCause(string row, War war) => row.StartsWith(war.cause + " · ", StringComparison.Ordinal);
            int repaints = 0;
            ExpectTraceRepaint(preview, rows =>
            {
                if (preview.Prepared && rows is [var active, var quiet, var recent] && StartsWithCause(active, current)
                    && StartsWithCause(quiet, silent) && StartsWithCause(recent, previous) && !quiet.Contains(dateOnly))
                    preview.Prepared = false;
                return !preview.Prepared && rows is [var cause, var prior, var dated, _, var account] && StartsWithCause(cause, current)
                    && prior == rematch && StartsWithCause(dated, silent) && dated.EndsWith(" · " + dateOnly, StringComparison.Ordinal)
                    && account == ended && ++repaints == 2;
            });
        }

        // The real page sees the fixture only during drawing, so a tick or save between repaints sees the original world.
        private sealed class WarHistoryPreview(LivingWorldComponent comp, List<War> wars, ChronicleLog log) : Page_Wars
        {
            internal bool Prepared = true;
            public override void Draw(Rect rect)
            {
                var saved = (comp.wars, comp.chronicle, comp.preparedForRemoval);
                (comp.wars, comp.chronicle, comp.preparedForRemoval) = (wars, log, Prepared);
                try { base.Draw(rect); }
                finally { (comp.wars, comp.chronicle, comp.preparedForRemoval) = saved; }
            }
        }
    }
}
