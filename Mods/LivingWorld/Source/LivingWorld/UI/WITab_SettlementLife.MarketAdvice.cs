using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public partial class WITab_SettlementLife
    {
        private ((LivingWorldComponent world, Settlement town, Faction owner, TraderKindDef trader, int revision, int hour, bool shut, bool epidemic, bool noFoodSales, bool noFoodPurchases) key,
            List<string> rows) marketAdvice;
        internal IReadOnlyList<string> MarketAdvice => marketAdvice.rows;

        public override void OnOpen() => marketAdvice = default;

        // The tab outlives the world: whatever it drew last would keep the old one in memory.
        public override void Notify_ClearingAllMapsMemory()
        {
            marketAdvice = default;
            histTown = null;
            histLog = null;
            histRows = new List<string>();
            roadHistState = null;
            roadHistRows = null;
            roadHistLabels = null;
            roadHistText = null;
        }

        private void DrawMarketAdvice(CompSettlementLife life, float width, ref float y)
        {
            var world = TraceContext.Live;
            Settlement town = life.Settlement;
            if (world is not { historyDone: true } || LivingWorldMod.PreparingForRemoval
                || LivingWorldMod.Settings?.marketPrices != true || Commodities.Count == 0
                || town != SelObject || town is not { Faction: { IsPlayer: false, defeated: false } owner }
                || Find.WorldGrid?.Surface is not PlanetLayer surface || Territory.LayerOf(town.Tile) != surface
                || life.Occupied || world.FactionById(owner.loadID) != owner || world.ExistingStateFor(owner)?.faction != owner
                || Faction.OfPlayer is not Faction player || owner.RelationWith(player, allowNull: true) is not { kind: not FactionRelationKind.Hostile }
                || TradePlanner.TownCandidateFault(life, out TraderKindDef trader) != null)
            {
                marketAdvice = default;
                return;
            }

            var key = (world, town, owner, trader, LivingWorldMod.RemovalRevision, Find.TickManager.TicksGame / GenDate.TicksPerHour,
                Sickness.Shut(life), DrugTrade.Epidemic(life),
                GreyOutbreak.Banned(life, LWDefOf.LW_Food, TradeAction.PlayerSells),
                GreyOutbreak.Banned(life, LWDefOf.LW_Food, TradeAction.PlayerBuys));
            if (marketAdvice.rows == null || marketAdvice.key != key)
                marketAdvice = (key, MarketAdviceRows(life, trader));

            Text.Font = GameFont.Small;
            foreach (string row in marketAdvice.rows) Line(ref y, width, row);
            Text.Font = GameFont.Tiny;
            y += 4f;
        }

        private static List<string> MarketAdviceRows(CompSettlementLife life, TraderKindDef trader)
        {
            (CommodityDef good, float factor) buy = (null, 0.87f), sell = (null, 1.15f);
            foreach (CommodityDef good in Commodities.All)
            {
                if (TradePlanner.SellsAny(trader, good, life))
                {
                    float factor = MarketTrade.PlayerFactorAt(life, good, playerBuys: true);
                    if (factor < buy.factor || (factor == buy.factor && Earlier(good, buy.good))) buy = (good, factor);
                }
                if (TradePlanner.BuysAny(trader, good, life))
                {
                    float factor = MarketTrade.PlayerFactorAt(life, good, playerBuys: false);
                    if (factor > sell.factor || (factor == sell.factor && Earlier(good, sell.good))) sell = (good, factor);
                }
            }

            var rows = new List<string>(3);
            if (buy.good != null) rows.Add("LW_TownMarketAdvice_Buy".Translate(buy.good.label.Named("GOOD"), buy.factor.ToString("F2").Named("FACTOR")));
            if (sell.good != null) rows.Add("LW_TownMarketAdvice_Sell".Translate(sell.good.label.Named("GOOD"), sell.factor.ToString("F2").Named("FACTOR")));
            if (rows.Count == 0) rows.Add("LW_TownMarketAdvice_Quiet".Translate());
            if (trader.TitleRequiredToTrade != null) rows.Add("LW_Routes_NeedsTitle".Translate());
            return rows;
        }

        private static bool Earlier(CommodityDef good, CommodityDef best) =>
            best != null && StringComparer.Ordinal.Compare(good.defName, best.defName) < 0;
    }
}
