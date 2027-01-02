using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static Action<string, string, string, Func<bool>> deedPlaceRepaint;
    internal static bool ExpectsDeedPlaceRepaint => deedPlaceRepaint != null && Event.current?.type == EventType.Repaint;
    internal static void DeedPlaceRepaint(string text, string button, string tip, Func<bool> showTown) =>
        deedPlaceRepaint?.Invoke(text, button, tip, showTown);

    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class DeedPlacesTour
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        private static void Postfix(bool __runOriginal)
        {
            if (__runOriginal && firstTraceStep > 0 && endTraceStep > firstTraceStep && endTraceStep <= steps.Count && steps.Exists(s => s.name == "map"))
                steps.Insert(endTraceStep++, ("deed-place", OpenDeedPlace));
        }
    }

    private static void OpenDeedPlace()
    {
        CloseDialogs();
        MainTabsRoot tabs = Find.MainTabsRoot;
        CameraJumper.TryHideWorld();
        LivingWorldComponent comp = TraceContext.Live ?? throw new InvalidOperationException("No live deed world");
        Settlement town = AgencyChecks.TradeMemoryFixture.FindTown()?.Settlement ?? throw new InvalidOperationException("No deed tour town");
        var deed = DeedPlaceChecks.Entry(1, "LW_ColonyRoadJoined", town,
            $"The colony helped build the road from {Find.CurrentMap.Parent.Label} to {town.Label}.");
        var rebuilt = DeedPlaceChecks.Entry(2, "LW_RuinResettled", town, $"{town.Label} was rebuilt.");
        var saved = (comp.chronicle, Find.TickManager.CurTimeSpeed);
        var restoreSelection = RoadChecks.PreserveRoadSelection(comp.world.UI);
        HoldTraceFixture(() =>
        {
            deedPlaceRepaint = null;
            tabs.EscapeCurrentTab(playSound: false);
            restoreSelection();
            (comp.chronicle, Find.TickManager.CurTimeSpeed) = saved;
        });
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        comp.chronicle = new ChronicleLog { entries = { deed, rebuilt } };
        tabs.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
        Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>().SelectPage(8);
        deedPlaceRepaint = (text, button, tip, showTown) =>
        {
            if (text != NewsChecks.PlaceRow(deed)
                || button != "LW_DeedPlacesShowTown".Translate().Resolve()
                || tip != "LW_DeedPlacesShowTownTip".Translate(town.LabelCap).Resolve()) return;
            deedPlaceRepaint = null;
            nextFrame = () =>
            {
                var rng = DeedPlaceChecks.RandomStamp();
                if (!WorldRendererUtility.DrawingMap || Find.CurrentMap?.IsPlayerHome != true || !showTown()
                    || rng != DeedPlaceChecks.RandomStamp() || !WorldRendererUtility.WorldSelected
                    || Find.WorldSelector.SingleSelectedObject != town || tabs.OpenTab != null)
                    throw new InvalidOperationException("Deed navigation failed or changed the simulation RNG");
                nextFrame = () =>
                {
                    var pane = Find.World.UI.inspectPane;
                    WITab_LocalTraces local = pane.CurTabs.OfType<WITab_LocalTraces>().Single(t => t.IsVisible);
                    local.OnOpen();
                    pane.OpenTabType = typeof(WITab_LocalTraces);
                    string expected = "LW_DeedPlacesLocal".Translate(deed.DateString, deed.text).Resolve();
                    ExpectTraceRepaint(local, rows => Find.WorldSelector.SingleSelectedObject == town
                        && rows.FirstOrDefault() == expected && rows.Contains(NewsChecks.PlaceRow(rebuilt)));
                };
            };
        };
    }
}
