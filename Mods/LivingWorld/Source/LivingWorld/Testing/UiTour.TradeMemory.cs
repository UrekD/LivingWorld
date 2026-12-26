using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        static partial void RegisterTradeMemoryTour()
        {
            RegisterMarketReceiptTour();
            AddTraceStep("trade-memory", TradeMemoryStep);
        }

        private static void TradeMemoryStep()
        {
            // The upstream single-step selector can run this step without the preceding receipt shot.
            if (marketReceiptShot == null)
            {
                if (AutoTest.BridgeFiredForTour) OpenMarketReceipt();
                nextFrame = TradeMemoryStep;
                return;
            }
            if (WorldRendererUtility.WorldSelected || !marketReceiptShot.IsOpen)
                throw new InvalidOperationException("Show market must start with the receipt on the colony map");
            marketReceiptShot.buttonBAction();
            marketReceiptShot.Close();
            var life = receiptMarket;
            life.sackedTicks = SimClock.Now;
            life.sackSeverity = 0.7f;
            string[] expected = SettlementTradeMemory.Lines(life).ToArray();
            if (expected.Length != 2 || expected[1] != "LW_TradeMemory_Scarred".Translate().Resolve())
                throw new InvalidOperationException("Trade-memory tour is missing the date or visible sack damage");

            nextFrame = () =>
            {
                if (!WorldRendererUtility.WorldSelected || Find.WorldSelector.SingleSelectedObject != life.Settlement
                    || Find.World.UI.inspectPane.OpenTabType != typeof(WITab_SettlementLife))
                    throw new InvalidOperationException("Show market did not open the Settlement tab from the colony map");
                var tab = (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
                tab.TradeTourScroll = UnityEngine.Vector2.zero;
                tab.marketGroupOpen = true; // the trade-memory rows sit inside the Market group
                ExpectTraceRepaint(tab, rows => rows.SequenceEqual(expected));
            };
        }
    }
}
