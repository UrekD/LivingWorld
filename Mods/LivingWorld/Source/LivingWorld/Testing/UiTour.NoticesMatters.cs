using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class NoticesMattersTour
        {
            private static bool Prepare()
            {
                if (!GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) || plan.NullOrEmpty())
                    plan = Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");
                return plan == "uitour";
            }

            private static void Postfix()
            {
                steps.Insert(endTraceStep, ("notices-matters", () => ShowNoticesMatters(settingsOff: false)));
                steps.Insert(endTraceStep + 1, ("notices-matters-unavailable", () => ShowNoticesMatters(settingsOff: true)));
            }
        }

        private static void ShowNoticesMatters(bool settingsOff)
        {
            // The focused tour advances the opening incidents even while paused. Let those finish before caching the rows.
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = () => ShowNoticesMatters(settingsOff);
                return;
            }
            CloseDialogs();
            CameraJumper.TryHideWorld();
            TimeSpeed speed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                Find.TickManager.CurTimeSpeed = speed;
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            var window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() ?? throw new InvalidOperationException("Chronicle did not open");
            window.SelectPage(1);
            var page = (Page_Region)Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[1];
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            const int id = NoticesChecks.MattersFixture.Id;
            // The paused page retains its resolved rows. Release the live records before returning to the game loop.
            using (var fixture = new NoticesChecks.MattersFixture())
            {
                fixture.Aid.renewed = true;
                if (settingsOff) LivingWorldMod.Stored.marketPrices = LivingWorldMod.Stored.figures = false;
                page.Refresh(comp.chronicle, Find.TickManager.TicksGame, UnityEngine.Time.realtimeSinceStartup);
            }
            if (comp.aidRequests.Any(r => r.id == id) || comp.figures.Any(f => f.id == id))
                throw new InvalidOperationException("Synthetic notices matters remain in the world");
            Matter sale = page.matters.Find(m => m.kind == MatterKind.Aid && m.sortId == id && m.groupHeader != null);
            Matter handover = sale?.groupedAfter.Find(m => m.kind == MatterKind.Commission && m.sortId == id);
            if (handover == null)
                throw new InvalidOperationException("The notices tour did not group the Region actions");
            Log.Message($"[LivingWorld:ui] notices matters (live fixture absent): {sale.groupHeader} | {sale.what} | {handover.what}");
        }
    }
}
