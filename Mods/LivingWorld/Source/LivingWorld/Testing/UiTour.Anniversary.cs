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
        private const int AnniversaryTourTicks = 2 * GenDate.TicksPerYear;
        private static (Page_Region page, ChronicleLog log) anniversaryTourFixture;

        private static bool AnniversaryTourEnabled()
        {
            if (!GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) || plan.NullOrEmpty())
                plan = Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");
            return plan == "uitour"
                && Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_PEACE_ONLY") != "1"
                && Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_FACTION_NEWS_ONLY") != "1";
        }

        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class AnniversaryTour
        {
            private static bool Prepare() => AnniversaryTourEnabled();

            private static void Postfix() => steps.Insert(endTraceStep++, ("landing-anniversary", ShowLandingAnniversary));
        }

        [HarmonyPatch(typeof(Page_Region), nameof(Page_Region.RefreshAnniversary))]
        private static class AnniversaryTourRefresh
        {
            private static bool Prepare() => AnniversaryTourEnabled();

            private static void Prefix(Page_Region __instance, ref ChronicleLog log, ref int now)
            {
                if (log == null || __instance != anniversaryTourFixture.page || Find.TickManager?.CurTimeSpeed != TimeSpeed.Paused) return;
                // Only this Region recap receives the detached fixture. Saving still sees the live clock and Chronicle.
                (log, now) = (anniversaryTourFixture.log, AnniversaryTourTicks);
            }
        }

        private static void ShowLandingAnniversary()
        {
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = ShowLandingAnniversary;
                return;
            }
            CloseDialogs();
            CameraJumper.TryHideWorld();
            if (TraceContext.Live?.chronicle == null) throw new InvalidOperationException("No live Chronicle");
            TickManager ticks = Find.TickManager;
            TimeSpeed speed = ticks.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                anniversaryTourFixture.page?.OnOpen();
                anniversaryTourFixture = default;
                try { Find.MainTabsRoot.EscapeCurrentTab(playSound: false); }
                finally { if (ticks.CurTimeSpeed != speed) ticks.CurTimeSpeed = speed; }
            });
            if (speed != TimeSpeed.Paused) ticks.CurTimeSpeed = TimeSpeed.Paused;
            if (ticks.CurTimeSpeed != TimeSpeed.Paused) throw new InvalidOperationException("Could not pause for the landing anniversary tour");
            int end = SimClock.TicksAbs;
            var colony = new ChronicleEntry { id = 1, ticksAbs = end - 31 * GenDate.TicksPerDay, def = LWChronicleDefOf.LW_AidDelivered,
                involvesPlayer = true, text = "The people of Redvale received the medicine they begged for." };
            var world = new ChronicleEntry { id = 2, ticksAbs = end - 12 * GenDate.TicksPerDay, def = LWChronicleDefOf.LW_GreatFair,
                text = "The great fair at Willowbank drew traders from across the region." };
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            var window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() ?? throw new InvalidOperationException("Chronicle did not open");
            window.SelectPage(1);
            var page = (Page_Region)Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[1];
            anniversaryTourFixture = (page, new ChronicleLog { entries = { colony, world } });
            var expected = new[] { "LW_Region_Anniversary".Translate(2).Resolve(), colony.DateString + " | " + colony.text, world.DateString + " | " + world.text };
            ExpectTraceRepaint(page, rows => rows.SequenceEqual(expected));
        }
    }
}
