using System;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class NoticesFairsTour
        {
            private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            private static void Postfix() => steps.Insert(endTraceStep, ("fair-preview", OpenFairPreview));
        }

        private static void OpenFairPreview()
        {
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            HoldTraceFixture(CloseDialogs);
            NoticesChecks.FairReceipts().OpenArchived();
        }
    }
}
