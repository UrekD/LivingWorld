using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        private static MarketReceipt.ReceiptDialog marketReceiptShot;
        private static CompSettlementLife receiptMarket;

        private static void RegisterMarketReceiptTour() => AddTraceStep("market-receipt", MarketReceiptStep);

        private static void MarketReceiptStep()
        {
            OpenMarketReceipt();
            ExpectTraceRepaint(marketReceiptShot, rows => rows.Contains("Show market")
                && rows[0].Contains("Into stock:") && rows[0].Contains("Out of stock:"));
        }

        private static void OpenMarketReceipt()
        {
            CompSettlementLife life = AgencyChecks.TradeMemoryFixture.FindTown()
                ?? throw new InvalidOperationException("SKIP market receipt tour has no eligible settlement");
            receiptMarket = life;
            var before = (Stock: (float[])life.stock.Clone(), life.recentTrade, life.LastTrade);
            var damage = (life.sackedTicks, life.sackSeverity);
            WorldObject[] selected = Find.WorldSelector.SelectedObjects.ToArray();
            object[] mapSelected = Find.Selector.SelectedObjects.ToArray();
            bool worldShown = WorldRendererUtility.WorldSelected;
            var inspect = Find.World.UI.inspectPane;
            Type openTab = inspect.OpenTabType;
            var tab = (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
            var scroll = tab.TradeTourScroll;
            TimeSpeed speed = Find.TickManager.CurTimeSpeed;
            var harmony = new Harmony("urekd.livingworld.test.uitour.market-receipt");
            var draw = AccessTools.Method(typeof(Dialog_MessageBox), nameof(Dialog_MessageBox.DoWindowContents));
            HoldTraceFixture(() =>
            {
                Find.TickManager.CurTimeSpeed = speed;
                harmony.Unpatch(draw, HarmonyPatchType.Postfix, harmony.Id);
                if (marketReceiptShot?.IsOpen == true) marketReceiptShot.Close();
                marketReceiptShot = null;
                receiptMarket = null;
                tab.TradeTourScroll = scroll;
                Array.Copy(before.Stock, life.stock, before.Stock.Length);
                (life.recentTrade, life.LastTrade) = (before.recentTrade, before.LastTrade);
                (life.sackedTicks, life.sackSeverity) = damage;
                if (worldShown) CameraJumper.TryShowWorld();
                else CameraJumper.TryHideWorld();
                Find.WorldSelector.ClearSelection();
                foreach (WorldObject obj in selected.Where(o => o.Spawned)) Find.WorldSelector.Select(obj, playSound: false);
                Find.Selector.ClearSelection();
                foreach (object obj in mapSelected) Find.Selector.Select(obj, playSound: false);
                inspect.OpenTabType = openTab;
            }, throughStep: "trade-memory");

            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            life.sackSeverity = 0f;
            using (var fixture = new AgencyChecks.TradeMemoryFixture(life))
            {
                LivingWorldMod.Settings.marketPrices = true;
                marketReceiptShot = AgencyChecks.MixedMarketTrade(life, fixture, distinct: true, report: false)
                    ?? throw new InvalidOperationException("No readable receipt from the mixed trade");
            }
            harmony.Patch(draw, postfix: new HarmonyMethod(typeof(UiTour), nameof(ObserveMarketReceipt)));
        }

        private static void ObserveMarketReceipt(Dialog_MessageBox __instance)
        {
            if (ReferenceEquals(__instance, marketReceiptShot) && ExpectsTraceRepaint(__instance))
                TraceRepaint(__instance, new[] { __instance.text.Resolve(), __instance.buttonBText });
        }
    }
}
