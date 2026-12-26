using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        static partial void RegisterTradeMemoryTour() => AddTraceStep("trade-memory", TradeMemoryStep);

        private static void TradeMemoryStep()
        {
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = TradeMemoryStep;
                return;
            }
            CompSettlementLife life = AgencyChecks.TradeMemoryFixture.FindTown()
                ?? throw new InvalidOperationException("SKIP trade-memory tour has no eligible settlement");
            var tab = (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
            var saved = (life.LastTrade, life.sackedTicks, life.sackSeverity, tab.TradeTourScroll, Find.TickManager.CurTimeSpeed);
            HoldTraceFixture(() =>
            {
                Find.World.UI.inspectPane.OpenTabType = null;
                Find.WorldSelector.ClearSelection();
                (life.LastTrade, life.sackedTicks, life.sackSeverity, tab.TradeTourScroll, Find.TickManager.CurTimeSpeed) = saved;
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            life.sackSeverity = 0f;
            using (var fixture = new AgencyChecks.TradeMemoryFixture(life))
                if (!fixture.ExchangeSale()) throw new InvalidOperationException("Trade-memory tour made no verified trade");
            life.sackedTicks = SimClock.Now;
            life.sackSeverity = 0.7f;
            string[] expected = SettlementTradeMemory.Lines(life).ToArray();
            if (expected.Length != 2 || expected[1] != "LW_TradeMemory_Scarred".Translate().Resolve())
                throw new InvalidOperationException("Trade-memory tour is missing the date or visible sack damage");
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryJumpAndSelect(life.Settlement);
            tab.TradeTourScroll = UnityEngine.Vector2.zero;
            tab.marketGroupOpen = true; // the trade-memory rows sit inside the Market group
            ExpectTraceRepaint(tab, rows => rows.SequenceEqual(expected));
            nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
        }
    }
}
