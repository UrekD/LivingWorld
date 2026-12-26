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
    internal static bool IsTownMemoryStep => IsTraceStep && steps[step].name == "town-memory";

    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class TownMemoryTour
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        private static void Postfix()
        {
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_PEACE_ONLY") == "1"
                || Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_FACTION_NEWS_ONLY") == "1") return;
            steps.Insert(endTraceStep, ("town-memory", TownMemoryStep));
            endTraceStep++;
        }
    }

    private static void TownMemoryStep()
    {
        var ticks = Find.TickManager;
        if (!AutoTest.BridgeFiredForTour && ticks.TicksGame - AutoTest.StartTick < GenDate.TicksPerHour * 3)
        {
            nextFrame = TownMemoryStep;
            return;
        }
        var comp = TraceContext.Live ?? throw new InvalidOperationException("Town memory requires a live Chronicle");
        var life = AgencyChecks.TradeMemoryFixture.FindTown() ?? throw new InvalidOperationException("No town for the town-memory tour");
        var town = life.Settlement;
        var tab = TownMarketAdviceChecks.Tab;
        var saved = (comp.chronicle, life.LastTrade, ticks.CurTimeSpeed, tab.TradeTourScroll, tab.marketGroupOpen);
        HoldTraceFixture(() =>
        {
            Find.World.UI.inspectPane.OpenTabType = null;
            Find.WorldSelector.ClearSelection();
            (comp.chronicle, life.LastTrade, ticks.CurTimeSpeed, tab.TradeTourScroll, tab.marketGroupOpen) = saved;
        });
        tab.marketGroupOpen = true; // the town-memory row sits inside the Market group
        ticks.CurTimeSpeed = TimeSpeed.Paused;
        using (var fixture = new AgencyChecks.TradeMemoryFixture(life, isolateHistory: true))
        {
            if (!fixture.ExchangeSale()) throw new InvalidOperationException("Town memory requires a verified town trade");
        }
        var later = new ChronicleEntry
        {
            id = 2, defName = "LW_SettlementGrew", ticksAbs = life.LastTrade.Tick + GenDate.TicksPerDay,
            worldObjectId = town.ID, tile = town.Tile, text = $"{town.Label} grew into a larger settlement.",
        };
        var older = new ChronicleEntry
        {
            id = 1, defName = "LW_Famine", ticksAbs = life.LastTrade.Tick - GenDate.TicksPerDay,
            worldObjectId = town.ID, tile = town.Tile, text = $"Food ran short in {town.Label}.",
        };
        comp.chronicle = new ChronicleLog { entries = { older, later } };
        string date = SettlementTradeMemory.Lines(life).First();
        string expected = $"Later recorded here · {later.DateString}: {later.text}";
        CloseDialogs();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        CameraJumper.TryJumpAndSelect(town);
        tab.TradeTourScroll = Vector2.zero;
        ExpectTraceRepaint(tab, rows => Find.WorldSelector.SingleSelectedObject == town
            && rows.Contains(date) && rows.Contains(expected));
        nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
    }
}
