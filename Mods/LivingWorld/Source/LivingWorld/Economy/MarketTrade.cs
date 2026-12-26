using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// Player trade meets the world economy: prices follow the trader's home market, completed deals move that
    /// market's stock, and trader stock leans toward what the home settlement has plenty of.
    /// </summary>
    public static class MarketTrade
    {
        // Ownership and lord membership can change during the same frame as the deal.
        public static CompSettlementLife CurrentOrigin() => OriginOf(TradeSession.trader);

        /// <summary>Tests: traders that are not world objects, pawns or parties, and the market they stand for (empty outside tests).</summary>
        internal static readonly Dictionary<ITrader, CompSettlementLife> TestOrigins = new Dictionary<ITrader, CompSettlementLife>();

        // Vanilla pawn and settlement currency getters dereference an optional trader kind.
        internal static bool UsesSilver(ITrader trader) => trader switch
        {
            Settlement town => town.Spawned && town.Faction != null && town.TraderKind?.tradeCurrency == TradeCurrency.Silver,
            Pawn pawn => pawn.TraderKind?.tradeCurrency == TradeCurrency.Silver,
            _ => trader?.TradeCurrency == TradeCurrency.Silver,
        };

        public static CompSettlementLife OriginOf(ITrader trader)
        {
            if (!UsesSilver(trader)) return null;
            if (TestOrigins.Count > 0 && TestOrigins.TryGetValue(trader, out CompSettlementLife forTest)) return forTest;
            Settlement s = trader switch
            {
                Settlement st => st,
                WorldParty p when p.AvailableMerchant => p.OwnedOrigin,
                Pawn pawn => OriginOf(pawn),
                _ => null,
            };
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            return WorldParty.Owned(s, s?.Faction) ? life : null;
        }

        private static Settlement OriginOf(Pawn pawn)
        {
            if (pawn.Faction == null || !FactionState.IsSimulated(pawn.Faction)) return null;
            Lord lord = pawn.GetLord();
            if (lord == null || pawn.Map is not { } map || !map.lordManager.lords.Contains(lord)
                || lord.faction != pawn.Faction || !lord.ownedPawns.Contains(pawn)) return null;
            IncidentContext ctx = Bridge.ContextOf(lord);
            if (ctx != null)
                return ctx.kind == ContextKind.Trade && Bridge.Linked(ctx, pawn.Faction)
                    ? LivingWorldComponent.WorldObjectById(ctx.originId) as Settlement : null;
            return lord.LordJob is LordJob_TradeWithColony ? Bridge.NearestSettlement(pawn.Faction, map.Tile) : null;
        }

        /// <summary>Multiplier on what the player pays and gets for a thing (softened scarcity of the home market).</summary>
        public static float PlayerPriceFactor(ThingDef def, out CompSettlementLife origin, out CommodityDef commodity)
        {
            origin = null;
            commodity = null;
            if (!LivingWorldMod.Settings.marketPrices) return 1f;
            commodity = Commodities.Of(def);
            if (commodity == null) return 1f;
            origin = CurrentOrigin();
            if (origin == null) return 1f;
            return Scarcity(origin, commodity);
        }

        private static float Scarcity(CompSettlementLife origin, CommodityDef c) => Soften(origin.PriceFactor(c));

        private static float Soften(float priceFactor) => Mathf.Pow(priceFactor, 0.75f);

        /// <summary>Fame and the yearly fair on what the player pays (buy) and gets (sell) at a market: 1 for no market.</summary>
        internal static (float buy, float sell) Modifiers(CompSettlementLife origin)
        {
            if (origin == null) return (1f, 1f);
            float buy = Fame.PriceMultiplier(origin, playerBuys: true), sell = Fame.PriceMultiplier(origin, playerBuys: false);
            if (origin.FairOn)
            {
                buy *= Shocks.FairPriceMultiplier(true);
                sell *= Shocks.FairPriceMultiplier(false);
            }
            return (buy, sell);
        }

        /// <summary>
        /// What the trade patch makes of the player's price for a good at a market, as a multiple of the vanilla price: 1 with
        /// market prices off, no market or an unmapped good, else scarcity × fame × fair. Pure: reads no trade session.
        /// </summary>
        public static float PlayerFactorAt(CompSettlementLife origin, CommodityDef c, bool playerBuys)
        {
            if (!LivingWorldMod.Settings.marketPrices || origin == null || c == null) return 1f;
            (float buy, float sell) = Modifiers(origin);
            return Scarcity(origin, c) * (playerBuys ? buy : sell);
        }

        /// <summary>
        /// The player's buy factor (<see cref="PlayerFactorAt"/>) with these units still in the market's stores: what the player paid who has just bought them there.
        /// Pure, like the other one.
        /// </summary>
        internal static float BuyFactorBefore(CompSettlementLife origin, CommodityDef c, float units)
        {
            if (!LivingWorldMod.Settings.marketPrices || origin == null || c == null) return 1f;
            return Soften(origin.PriceFactorAt(c, origin.Stock(c) + units)) * Modifiers(origin).buy;
        }

        /// <summary>
        /// <see cref="PlayerFactorAt"/> for every good at one market, into two arrays by commodity index (buy, sell): the same
        /// values, with fame and fair worked out once and the scarcity once per good.
        /// </summary>
        internal static void PlayerFactorsAt(CompSettlementLife origin, float[] buy, float[] sell)
        {
            int n = Commodities.Count;
            if (!LivingWorldMod.Settings.marketPrices || origin == null)
            {
                for (int i = 0; i < n; i++) buy[i] = sell[i] = 1f;
                return;
            }
            (float buyModifier, float sellModifier) = Modifiers(origin);
            for (int i = 0; i < n; i++)
            {
                float scarcity = Scarcity(origin, Commodities.All[i]);
                buy[i] = scarcity * buyModifier;
                sell[i] = scarcity * sellModifier;
            }
        }

        /// <summary>Things (silver value) moved by a finished deal into or out of the home market.</summary>
        public static void ApplyDeal(CompSettlementLife origin, List<(CommodityDef c, float soldToTrader, float boughtFromTrader)> moves)
        {
            float volume = 0f;
            foreach ((CommodityDef c, float sold, float bought) in moves)
            {
                if (sold > 0f) AidRequests.Notify_Sold(origin, c, sold);
                float units = (sold - bought) / c.silverPerUnit;
                origin.stock[c.index] = Mathf.Max(0f, origin.stock[c.index] + units);
                volume += (sold + bought) / c.silverPerUnit;
            }
            origin.recentTrade += volume;
        }

        /// <summary>Scales a trader's stack sizes by the home market (scarce goods are kept back, plentiful ones offered).</summary>
        public static void BiasStock(IEnumerable<Thing> things, CompSettlementLife origin)
        {
            if (origin == null || !LivingWorldMod.Settings.marketPrices) return;
            foreach (Thing t in things)
            {
                if (t is Pawn || t.def == ThingDefOf.Silver || t.def.stackLimit <= 1) continue;
                CommodityDef c = Commodities.Of(t.def);
                if (c == null) continue;
                float f = origin.PriceFactor(c);
                float scale = f > 1.4f ? 0.4f : f < 0.75f ? 1.6f : 1f;
                if (scale != 1f) t.stackCount = Mathf.Clamp(Mathf.RoundToInt(t.stackCount * scale), 1, t.def.stackLimit * 3);
            }
        }
    }

    [HarmonyPatch(typeof(Tradeable), "InitPriceDataIfNeeded")]
    public static class Patch_Tradeable_InitPriceData
    {
        // Prices are cached per tradeable; scale them only when this call actually computed them.
        public static void Prefix(float ___pricePlayerBuy, out bool __state) => __state = ___pricePlayerBuy <= 0f;

        public static void Postfix(Tradeable __instance, bool __state, ref float ___pricePlayerBuy, ref float ___pricePlayerSell)
        {
            if (!__state || __instance == null || __instance.IsCurrency || ___pricePlayerBuy <= 0f) return;
            float f = MarketTrade.PlayerPriceFactor(__instance.ThingDef, out CompSettlementLife origin, out _);
            (float fameBuy, float fameSell) = MarketTrade.Modifiers(origin);
            if (f == 1f && fameBuy == 1f) return;
            ___pricePlayerBuy *= f * fameBuy;
            ___pricePlayerSell *= f * fameSell;
            if (___pricePlayerSell >= ___pricePlayerBuy) ___pricePlayerSell = ___pricePlayerBuy;
        }
    }

    [HarmonyPatch(typeof(Tradeable), nameof(Tradeable.GetPriceTooltip))]
    public static class Patch_Tradeable_GetPriceTooltip
    {
        public static void Postfix(Tradeable __instance, TradeAction action, ref string __result)
        {
            if (__instance == null || !MarketTrade.UsesSilver(TradeSession.trader)) return;
            // The warning comes before the market early returns: it shows with market prices off.
            if (action == TradeAction.PlayerSells)
            {
                try
                {
                    if (ArmsTrade.TooltipLines(MarketTrade.CurrentOrigin(), TradeSession.trader?.Faction, Commodities.Of(__instance.ThingDef)) is string arms) __result += "\n\n" + arms;
                }
                catch (Exception e) { LWLog.ErrorOnce("arms tooltip: " + e, 0x4c57a202); }
                try
                {
                    if (DrugTrade.TooltipLines(MarketTrade.CurrentOrigin(), TradeSession.trader?.Faction, __instance.ThingDef) is string drugs) __result += "\n\n" + drugs;
                }
                catch (Exception e) { LWLog.ErrorOnce("drug tooltip: " + e, 0x4c57a204); }
            }
            if (__instance.IsCurrency) return;
            float f = MarketTrade.PlayerPriceFactor(__instance.ThingDef, out CompSettlementLife origin, out CommodityDef c);
            if (origin == null) return;
            bool lines = Mathf.Abs(f - 1f) >= 0.01f || Fame.Shown(origin) || origin.FairOn;
            if (lines)
            {
                string why = (f > 1f ? "LW_Market_Scarce" : "LW_Market_Plentiful").Translate(c.label);
                __result += "\n\n" + "LW_Market_Tooltip".Translate(origin.Settlement.Label, f.ToString("F2"), why);
                if (Fame.PriceLine(origin, action == TradeAction.PlayerBuys) is string fame) __result += "\n" + fame;
                if (origin.FairOn) __result += "\n" + "LW_Market_Fair".Translate();
            }
            // A town the Markets page found that pays more: named with or without the lines above (it needs no scarcity, fame or fair).
            if (action != TradeAction.PlayerSells) return;
            try
            {
                if (TradePlanner.BetterMarket(origin, c, out SellRow row))
                    __result += (lines ? "\n" : "\n\n") + "LW_Market_Better".Translate(row.town.Settlement.Label.Named("TOWN"), row.factor.ToString("F2").Named("FACTOR"), c.label.Named("GOOD"),
                        row.ticks.ToStringTicksToPeriod(allowSeconds: false).Named("ETA"), (row.note ?? "").Named("NOTE"),
                        GenDate.DateFullStringAt(GenTicks.TicksAbs, Find.WorldGrid.LongLatOf(row.town.Settlement.Tile)).Named("DATE"));
            }
            catch (Exception e) { LWLog.ErrorOnce("better market tooltip: " + e, 0x4c57a203); }
        }
    }

    // A trade dialog can outlive the party or its permission to sell. Vanilla resolves the
    // two transfer callbacks independently, so veto before the first row (including gifts).
    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
    internal static class CheckPartyDeal
    {
        private static bool Prefix(ref bool actuallyTraded)
        {
            if (TradeSession.trader is not WorldParty party || party.CanTradeNow) return true;
            actuallyTraded = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
    public static class Patch_TradeDeal_TryExecute
    {
        internal sealed record CapturedRows(List<(CommodityDef, float, float)> Moves, MarketReceipt Receipt = null, int TownId = -1, int OwnerId = -1, WorldParty Merchant = null,
            Dictionary<ThingDef, int> Drugs = null, float Medicine = 0f)
        {
            internal ITrader Seller;
            internal Dictionary<Thing, int> Before;
            internal HashSet<ThingDef> Delivered;
        }

        // The deal resets its tradeables after executing: capture what moves first.
        internal static void Prefix(TradeDeal __instance, out CapturedRows __state)
        {
            __state = null;
            var dialog = __instance != null ? MarketReceipt.Begin() : null;
            if (__instance?.AllTradeables is not { } rows || LivingWorldMod.Settings is not { } settings
                || !(settings.marketPrices || settings.armsTrade || DrugTrade.On) || MarketTrade.CurrentOrigin() is not { } origin) return;
            var moves = new List<(CommodityDef, float, float)>();
            foreach (Tradeable t in rows)
            {
                if (t == null || t.IsCurrency || t.CountToTransfer == 0) continue;
                CommodityDef c = Commodities.Of(t.ThingDef);
                if (c == null || t.AnyThing is not Thing item) continue;
                float value = item.MarketValue * Mathf.Abs(t.CountToTransfer);
                if (t.ActionToDo == TradeAction.PlayerSells) moves.Add((c, value, 0f));
                else if (t.ActionToDo == TradeAction.PlayerBuys) moves.Add((c, 0f, value));
            }
            __state = new CapturedRows(moves, moves.Count > 0 ? MarketReceipt.Capture(__instance, origin, dialog) : null,
                origin.Settlement.ID, origin.Settlement.Faction.loadID, TradeSession.trader as WorldParty,
                DrugTrade.Counts(origin, TradeSession.trader?.Faction) ? DrugTrade.Given(rows) : null,
                DrugTrade.Cures(origin, TradeSession.trader?.Faction) ? DrugTrade.Medicine(rows) : 0f);

            // Towns and road parties keep the split stacks. Visiting traders can merge them.
            if (SimClock.InHistory || TradeSession.trader is not (Settlement or WorldParty or Pawn)) return;
            foreach (Tradeable row in rows)
                if (row is { IsCurrency: false, ActionToDo: TradeAction.PlayerSells } && Commodities.Of(row.ThingDef) is { } good
                    && (settings.marketPrices || good == LWDefOf.LW_Medicine && __state.Medicine > 0f))
                    (__state.Delivered ??= new()).Add(row.ThingDef);
            if (__state.Delivered is not { } delivered) return;
            __state.Seller = TradeSession.trader;
            __state.Before = new();
            foreach (Thing item in TradeSession.trader.Goods)
                if (delivered.Contains(item.def)) __state.Before[item] = item.stackCount;
        }

        // Once trade memory has verified the transfer, put the delivered quantities into town
        // use. Only the trader's old stock can be resold, including after a save and reload.
        [HarmonyPriority(Priority.Last)]
        internal static void Finalizer(CapturedRows __state, bool __runOriginal, bool __result, bool actuallyTraded, Exception __exception)
        {
            if (__exception != null || !__runOriginal || !__result || __state?.Before == null
                || !actuallyTraded && !(__state.Medicine > 0f && TradeSession.giftMode)
                || TradeSession.trader != __state.Seller || MarketTrade.CurrentOrigin()?.Settlement.ID != __state.TownId) return;
            foreach (Thing item in TradeSession.trader.Goods.ToList())
            {
                if (item is Pawn || !__state.Delivered.Contains(item.def)
                    || !(actuallyTraded && LivingWorldMod.Settings.marketPrices) && Commodities.Of(item.def) != LWDefOf.LW_Medicine) continue;
                __state.Before.TryGetValue(item, out int kept);
                if (item.stackCount > kept) item.SplitOff(item.stackCount - kept).Destroy();
            }
        }

        internal static void Postfix(bool actuallyTraded, CapturedRows __state, bool __runOriginal, bool __result)
        {
            if (!__runOriginal || !__result || __state?.Moves is not { } moves || moves.Count == 0 && __state.Drugs == null
                || __state.TownId < 0 || __state.OwnerId < 0 || __state.Merchant != (TradeSession.trader as WorldParty)) return;
            CompSettlementLife origin = MarketTrade.CurrentOrigin();
            if (origin?.Settlement.ID != __state.TownId || origin.Settlement.Faction?.loadID != __state.OwnerId) return;
            if (actuallyTraded && moves.Count > 0 && LivingWorldMod.Settings?.marketPrices == true)
            {
                MarketReceipt receipt = __state.Receipt;
                var before = receipt?.BeforeStock(origin, moves);
                MarketTrade.ApplyDeal(origin, moves);
                if (before != null) receipt.AfterStock(before);
            }
            // A gift hands the things over whatever goodwill it buys (vanilla's actuallyTraded is false for a gift that buys none).
            if ((actuallyTraded || TradeSession.giftMode) && LivingWorldMod.Settings?.armsTrade == true)
            {
                try { ArmsTrade.Notify_Deal(origin, TradeSession.trader?.Faction, moves, TradeSession.playerNegotiator); }
                catch (Exception e) { LWLog.ErrorOnce("arms deal: " + e, 0x4c57a201); }
            }
            if ((actuallyTraded || TradeSession.giftMode) && (__state.Drugs != null || __state.Medicine > 0f))
            {
                try { DrugTrade.Notify_Deal(origin, __state.Drugs, __state.Medicine); }
                catch (Exception e) { LWLog.ErrorOnce("drug deal: " + e, 0x4c57a205); }
            }
        }
    }

    // The deal's own completion (the one vanilla path): the merchant figure remembers the trade — the silver
    // that actually settled and the negotiator becomes a friend (Figures.Notify_Traded), once per completed deal.
    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
    public static class Patch_TradeDeal_TryExecute_Figures
    {
        // TryExecute recomputes and caps the currency row, and Reset replaces the rows afterwards: capture the row,
        // the trader, the negotiator and gift mode, so a gift is never credited as traded silver if the session moved on.
        internal sealed record SettledSilver(TradeDeal Deal, Tradeable Currency, Pawn Trader, Pawn Negotiator, bool GiftMode);

        internal static void Prefix(TradeDeal __instance, out SettledSilver __state) =>
            __state = __instance?.CurrencyTradeable is { } currency && currency.AnyThing is Thing
                ? new SettledSilver(__instance, currency, TradeSession.trader as Pawn, TradeSession.playerNegotiator, TradeSession.giftMode)
                : null;

        internal static void Postfix(TradeDeal __instance, bool actuallyTraded, SettledSilver __state, bool __runOriginal, bool __result)
        {
            if (!__runOriginal || !__result || !actuallyTraded || __state is not { } state || state.Deal != __instance) return;
            if (state.GiftMode) return; // a gift is not a trade: no credit, no friendship
            if (TradeSession.trader != state.Trader) return; // the session moved on: these are no longer this deal's people
            if (state.Currency.AnyThing is not Thing cur) return;
            float settled = Mathf.Abs(state.Currency.CountToTransfer) * cur.MarketValue;
            if (settled > 0f) Figures.Notify_Traded(state.Trader, state.Negotiator, settled);
        }
    }

    [HarmonyPatch(typeof(Settlement_TraderTracker), "RegenerateStock")]
    public static class Patch_Settlement_TraderTracker_RegenerateStock
    {
        public static void Postfix(Settlement_TraderTracker __instance, ThingOwner<Thing> ___stock)
        {
            if (___stock == null) return;
            CompSettlementLife life = __instance.settlement?.GetComponent<CompSettlementLife>();
            if (life != null && life.Active) MarketTrade.BiasStock(___stock, life);
        }
    }
}
