using System;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class NoticesTributeDemandTour
    {
        private static bool Prepare() =>
            (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        private static void Postfix() => steps.Insert(endTraceStep, ("tribute-demand-terms", () =>
        {
            var town = NoticesChecks.TributeFixtureTown();
            if (town == null)
            {
                Log.Warning("[LivingWorld:ui] tribute-demand-terms SKIP: no simulated hostile town");
                return;
            }
            if (Neighbourhood.Home == null)
            {
                Log.Warning("[LivingWorld:ui] tribute-demand-terms SKIP: no surface home");
                return;
            }
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            using var random = Rand.Block(0);
            var restore = NoticesChecks.SnapshotTributePresentation();
            HoldTraceFixture(() => { CloseDialogs(); restore(); });
            var letter = Demands.SendTributeDemand(town.Faction, town, 200, timed: true);
            letter.answered = true;
            letter.OpenLetter();
        }));
    }
}
