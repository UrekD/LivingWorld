using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>Observes a deal's existing market update and acknowledges the successful close of its trade dialog.</summary>
    internal sealed class MarketReceipt(Game game, LivingWorldComponent world, TradeDeal deal, CompSettlementLife life,
        Settlement town, Faction owner, ITrader trader, Pawn negotiator, PlanetTile tile, PlanetLayer layer)
    {
        private static readonly ConditionalWeakTable<Dialog_Trade, MarketReceipt> Pending = new();

        private readonly int removalRevision = LivingWorldMod.RemovalRevision;
        private readonly int ownerId = owner.loadID;
        private readonly int frame = Time.frameCount;
        private Dialog_Trade dialog;
        private Caravan caravan;
        private Settlement_TraderTracker tracker;
        private Map map;
        private Lord lord;
        private IncidentContext context;
        private TradeMemoryDeal.Attempt tradeAttempt;
        private (CommodityDef good, float units)[] changes;
        private string shortage;

        internal sealed record StockSnapshot(Dictionary<CommodityDef, float> Stock, AidRequest Plea, float Delivered);

        private static LivingWorldComponent ReadyWorld =>
            TraceContext.Live is { historyDone: true } world && LivingWorldStartup.SimulationReady
            && !LivingWorldMod.PreparingForRemoval && LivingWorldMod.Settings?.marketPrices == true ? world : null;

        internal static Dialog_Trade Begin()
        {
            try
            {
                if (ReadyWorld == null) return null;
                var dialog = Find.WindowStack?.WindowOfType<Dialog_Trade>();
                // A later or nested attempt supersedes the observation even when it has no mapped rows.
                if (dialog != null) Pending.Remove(dialog);
                return dialog;
            }
            catch (Exception e) { LWLog.ErrorOnce("market receipt dialog: " + e, 0x4c57a220); return null; }
        }

        internal static MarketReceipt Capture(TradeDeal deal, CompSettlementLife life, Dialog_Trade dialog)
        {
            try
            {
                if (dialog == null || deal == null || ReadyWorld is not { } world || life?.Settlement is not Settlement town
                    || town.Faction is not { } owner || TradeSession.trader is not { } trader
                    || TradeSession.playerNegotiator is not { } negotiator || Territory.LayerOf(town.Tile) is not { } layer) return null;

                var receipt = new MarketReceipt(Current.Game, world, deal, life, town, owner, trader, negotiator, town.Tile, layer)
                    { dialog = dialog };
                if (trader == town)
                {
                    receipt.caravan = negotiator.GetCaravan();
                    receipt.tracker = town.trader;
                }
                else if (trader is Pawn merchant)
                {
                    receipt.map = merchant.Map;
                    receipt.lord = merchant.GetLord();
                    receipt.context = Bridge.ContextOf(receipt.lord);
                }
                if (!receipt.IsCurrent()) return null;
                Pending.Add(dialog, receipt);
                return receipt;
            }
            catch (Exception e) { LWLog.ErrorOnce("market receipt entry: " + e, 0x4c57a221); return null; }
        }

        private bool TownIsCurrent() =>
            ReadyWorld == world && Current.Game == game && removalRevision == LivingWorldMod.RemovalRevision
            && town.Faction == owner && owner.loadID == ownerId && world.FactionById(ownerId) == owner
            && town.GetComponent<CompSettlementLife>() == life && life.Active
            && LivingWorldComponent.WorldObjectById(town.ID) == town && OnTile(town.Tile);

        private bool IsCurrent() =>
            TownIsCurrent() && !TradeSession.giftMode && TradeSession.deal == deal && TradeSession.trader == trader
            && TradeSession.playerNegotiator == negotiator && tradeAttempt?.Invalidated != true
            && (trader == town ? CaravanIsCurrent() : trader is Pawn merchant && GroupIsCurrent(merchant));

        private bool CaravanIsCurrent() =>
            tracker != null && town.trader == tracker && tracker.settlement == town
            && caravan is { Spawned: true, IsPlayerControlled: true } && negotiator.GetCaravan() == caravan
            && caravan.ContainsPawn(negotiator) && OnTile(caravan.Tile);

        private bool GroupIsCurrent(Pawn merchant) =>
            map is { IsPlayerHome: true } && layer.IsRootSurface && Territory.LayerOf(map.Tile) == layer
            && merchant.Spawned && merchant.Map == map && merchant.Faction == owner
            && negotiator.Spawned && negotiator.Map == map && negotiator.Faction == Faction.OfPlayer
            && lord != null && lord.faction == owner && lord.lordManager == map.lordManager
            && map.lordManager.lords.Contains(lord) && merchant.GetLord() == lord && lord.ownedPawns.Contains(merchant)
            && context is { kind: ContextKind.Trade } && context.lordId == lord.loadID
            && context.originId == town.ID && context.factionId == ownerId && Bridge.ContextOf(lord) == context;

        private bool OnTile(PlanetTile current) => current.tileId == tile.tileId && Territory.LayerOf(current) == layer;

        internal StockSnapshot BeforeStock(CompSettlementLife origin, List<(CommodityDef, float, float)> moves)
        {
            try
            {
                if (origin != life || !Pending.TryGetValue(dialog, out var current) || current != this || !IsCurrent()) return null;
                TradeMemoryDeal.Attempt attempt = TradeMemoryDeal.CurrentAttempt;
                if (attempt != null && (attempt.Deal != deal || attempt.Invalidated)) return null;
                tradeAttempt = attempt;
                var stock = new Dictionary<CommodityDef, float>();
                foreach ((CommodityDef good, _, _) in moves)
                    stock.TryAdd(good, life.stock[good.index]);
                AidRequest plea = AidRequests.ActiveFor(town.ID);
                return new StockSnapshot(stock, plea, plea?.delivered ?? 0f);
            }
            catch (Exception e) { LWLog.ErrorOnce("market receipt initial stock: " + e, 0x4c57a222); return null; }
        }

        internal void AfterStock(StockSnapshot before)
        {
            try
            {
                changes = before.Stock.Select(pair => (good: pair.Key, units: life.stock[pair.Key.index] - pair.Value))
                    .Where(move => float.IsFinite(move.units) && move.units != 0f)
                    .OrderByDescending(move => Math.Abs(move.units))
                    .ThenBy(move => move.good.index)
                    .Take(2).ToArray();
                if (before.Plea is { } plea && world.aidRequests.Contains(plea) && plea.delivered > before.Delivered)
                    shortage = plea.done
                        ? "LW_MarketReceipt_PleaComplete".Translate(plea.commodity.LabelCap).Resolve()
                        : "LW_MarketReceipt_PleaProgress".Translate(plea.commodity.LabelCap, plea.delivered.ToString("G4"), plea.wanted.ToString("G4")).Resolve();
            }
            catch (Exception e) { LWLog.ErrorOnce("market receipt final stock: " + e, 0x4c57a223); }
        }

        // The vanilla accept callback only calls Close(false) when TryExecute returned both success flags.
        // Its finalizers have all returned by then, including on the short-funds confirmation path.
        [HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.Close))]
        private static class CompletedTrade
        {
            private static void Postfix(Dialog_Trade __instance, bool doCloseSound, bool __runOriginal)
            {
                if (!UnityData.IsInMainThread || __instance == null || !Pending.TryGetValue(__instance, out var receipt)) return;
                Pending.Remove(__instance);
                if (__runOriginal && !doCloseSound) receipt.Publish();
            }
        }

        private void Publish()
        {
            try
            {
                if (Time.frameCount != frame || dialog.IsOpen || changes is not { Length: > 0 } || !IsCurrent()
                    || MarketTrade.OriginOf(trader) != life) return;
                dialog = null;
                string heading = town.Label;
                if (trader is Pawn merchant && Figures.Of(merchant) is { Alive: true, role: FigureRole.Merchant } figure
                    && figure.pawn == merchant && figure.factionId == ownerId && figure.homeId == town.ID && !figure.name.NullOrEmpty())
                    heading = "LW_MarketReceipt_Merchant".Translate(heading, figure.name).Resolve();
                string directions = string.Join("\n", changes.Select(move =>
                    (move.units > 0f ? "LW_MarketReceipt_Into" : "LW_MarketReceipt_Out").Translate(
                        move.good.LabelCap, Math.Abs(move.units).ToString("G4")).Resolve()));
                string text = "LW_MarketReceipt_Stock".Translate(heading, directions).Resolve();
                if (shortage != null) text += "\n" + shortage;
                Find.WindowStack.Add(new ReceiptDialog(text, ShowMarket));
            }
            catch (Exception e) { LWLog.ErrorOnce("market receipt publication: " + e, 0x4c57a224); }
        }

        private void ShowMarket()
        {
            try
            {
                if (!TownIsCurrent() || !town.SelectableNow) return;
                CameraJumper.TryJump(tile);
                CameraJumper.TrySelect(town, skipTargetAdjustment: true);
                if (Find.WorldSelector.SingleSelectedObject == town)
                    Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            }
            catch (Exception e) { LWLog.ErrorOnce("market receipt jump: " + e, 0x4c57a225); }
        }

        internal sealed class ReceiptDialog : Dialog_MessageBox
        {
            internal ReceiptDialog(string text, Action showMarket)
                : base(text, buttonBText: "LW_MarketReceipt_ShowMarket".Translate(), buttonBAction: showMarket,
                    title: "LW_MarketReceipt".Translate())
            {
                forcePause = false;
                absorbInputAroundWindow = false;
                closeOnAccept = true;
                closeOnCancel = true;
            }

            public override Vector2 InitialSize => new Vector2(Mathf.Min(460f, Verse.UI.screenWidth), 240f);
        }
    }
}
