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
            origin = TradeListOrigin.ForRow();
            if (origin == null) return 1f;
            return Scarcity(origin, commodity);
        }

        private static float Scarcity(CompSettlementLife origin, CommodityDef c, float restored = 0f)
        {
            float factor = Mathf.Pow(origin.PriceFactorAt(c, origin.Stock(c) + restored), 0.75f);
            return c == LWDefOf.LW_Medicine && Sickness.Sick(origin) ? Mathf.Min(1f, factor) : factor;
        }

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
            return Scarcity(origin, c, units) * Modifiers(origin).buy;
        }

        /// <summary>The player's sell factor with these units still in the market's stores, as <see cref="BuyFactorBefore"/>: what the player got before they were lost.</summary>
        internal static float SellFactorBefore(CompSettlementLife origin, CommodityDef c, float units)
        {
            if (!LivingWorldMod.Settings.marketPrices || origin == null || c == null) return 1f;
            return Scarcity(origin, c, units) * Modifiers(origin).sell;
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
        public static void ApplyDeal(CompSettlementLife origin, List<(CommodityDef c, float soldToTrader, float boughtFromTrader)> moves, float reserved = 0f, bool reliefOnly = false)
        {
            var net = new Dictionary<CommodityDef, float>();
            float volume = 0f;
            foreach ((CommodityDef c, float sold, float bought) in moves)
            {
                if (reliefOnly && !Sickness.Allowed(c)) continue;
                net.TryGetValue(c, out float value);
                net[c] = value + (sold - bought);
                if (reliefOnly) continue;
                volume += (sold + bought) / c.silverPerUnit;
            }
            foreach (var (c, value) in net)
            {
                // Medicine used for plague relief was delivered too. Only the remainder goes into stores.
                if (!reliefOnly) AidRequests.Notify_Sold(origin, c, value);
                float change = value - (c == LWDefOf.LW_Medicine ? reserved : 0f);
                origin.TradeStock(c, change / c.silverPerUnit);
            }
            origin.recentTrade += volume;
        }

        /// <summary>One line after a finished deal: how far it met the town's plea, else what the market now has more and less of (the two biggest moves).
        /// Only at the town itself or with a merchant known to come from it, and not for a gift.</summary>
        internal static void Report(CompSettlementLife origin, float[] before, AidRequest plea, float delivered)
        {
            Settlement town = origin.Settlement;
            if (TradeSession.giftMode || TradeSession.trader != town
                && !(TradeSession.trader is Pawn merchant && Bridge.ContextOf(merchant.GetLord()) != null)) return;
            string text;
            if (plea != null && plea.delivered > delivered && plea.delivered > 0f)
                text = plea.done
                    ? "LW_MarketReceipt_PleaComplete".Translate(town.Label.Named("TOWN"), plea.commodity.label.Named("GOOD"))
                    : "LW_MarketReceipt_PleaProgress".Translate(town.Label.Named("TOWN"), plea.commodity.label.Named("GOOD"),
                        Mathf.FloorToInt(plea.delivered).Named("DELIVERED"), Mathf.RoundToInt(plea.wanted).Named("WANTED"));
            else
            {
                List<string> changes = Commodities.All.Select(c => (good: c, units: origin.stock[c.index] - before[c.index])).Where(x => x.units != 0f)
                    .OrderByDescending(x => Mathf.Abs(x.units)).ThenBy(x => x.good.index).Take(2)
                    .Select(x => (x.units > 0f ? "LW_MarketReceipt_More" : "LW_MarketReceipt_Less").Translate(x.good.label.Named("GOOD")).Resolve()).ToList();
                if (changes.Count == 0) return;
                text = "LW_MarketReceipt_Stock".Translate(town.Label.Named("TOWN"), changes.ToCommaList(useAnd: true).Named("CHANGES"));
            }
            MessageLines.Send(text, town, MessageTypeDefOf.SilentInput, historical: false);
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

    // Only the list draw and sort share a lookup. Deal checks always call CurrentOrigin directly.
    [HarmonyPatch]
    internal sealed class TradeListOrigin
    {
        private static TradeListOrigin current;
        private ITrader trader;
        private CompSettlementLife origin;

        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Dialog_Trade), "FillMainRect");
            yield return AccessTools.Method(typeof(Dialog_Trade), "CacheTradeables");
        }

        internal static void Prefix(out TradeListOrigin __state)
        {
            __state = current;
            current = new TradeListOrigin();
        }

        internal static void Finalizer(TradeListOrigin __state) => current = __state;

        internal static CompSettlementLife ForRow()
        {
            if (current == null) return MarketTrade.CurrentOrigin();
            if (current.trader != TradeSession.trader)
            {
                var home = MarketTrade.CurrentOrigin();
                current.trader = TradeSession.trader;
                current.origin = home;
            }
            return current.origin;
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
                    if (GreyOutbreak.Any && GreyOutbreak.BanReason(MarketTrade.CurrentOrigin(), __instance.ThingDef, action) is string ban)
                        __result += "\n\n" + ban;
                    if (Sickness.Any && Sickness.Tooltip(MarketTrade.CurrentOrigin(), __instance.ThingDef) is string cure) __result += "\n\n" + cure;
                    if (DrugTrade.TooltipLines(MarketTrade.CurrentOrigin(), TradeSession.trader?.Faction, __instance.ThingDef) is string drugs) __result += "\n\n" + drugs;
                }
                catch (Exception e) { LWLog.ErrorOnce("drug tooltip: " + e, 0x4c57a204); }
            }
            if (__instance.IsCurrency) return;
            float f = MarketTrade.PlayerPriceFactor(__instance.ThingDef, out CompSettlementLife origin, out CommodityDef c);
            if (origin == null) return;
            bool lines = Mathf.Abs(f - 1f) >= 0.01f;
            if (lines)
            {
                string why = (f > 1f ? "LW_Market_Scarce" : "LW_Market_Plentiful").Translate(c.label);
                __result += "\n\n" + "LW_Market_Tooltip".Translate(origin.Settlement.Label, f.ToString("F2"), why);
            }
            if (Fame.PriceLine(origin, action == TradeAction.PlayerBuys) is string fame)
            {
                __result += (lines ? "\n" : "\n\n") + fame;
                lines = true;
            }
            if (origin.FairOn)
            {
                __result += (lines ? "\n" : "\n\n") + "LW_Market_Fair".Translate();
                lines = true;
            }
            // A town the Markets page found that pays more: named with or without the lines above (it needs no scarcity, fame or fair).
            if (action != TradeAction.PlayerSells) return;
            try
            {
                if (TradePlanner.BetterMarket(origin, c, out SellRow row, __instance.ThingDef))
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
        private static bool Prefix(TradeDeal __instance, ref bool actuallyTraded)
        {
            var town = Sickness.Any || GreyOutbreak.Any || DrugTrade.On ? MarketTrade.CurrentOrigin() : null;
            if (GreyOutbreak.Banned(town) && __instance.AllTradeables.Any(row => row.CountToTransfer != 0
                && !row.IsCurrency && GreyOutbreak.Banned(town, Commodities.Of(row.ThingDef), row.ActionToDo)))
            {
                actuallyTraded = false;
                MessageLines.Send(GreyOutbreak.BanLine(town), MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            if (DrugTrade.Epidemic(town) && __instance.AllTradeables.Any(row => row.CountToTransfer != 0 && DrugTrade.Banned(town, row.ThingDef)))
            {
                actuallyTraded = false;
                MessageLines.Send("LW_Drug_Banned".Translate(town.Settlement.Label.Named("TOWN")).Resolve(), MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            if (Sickness.Any && Sickness.Shut(town)
                && __instance.AllTradeables.Any(row => row.CountToTransfer != 0 && !Sickness.Allowed(row)))
            {
                actuallyTraded = false;
                MessageLines.Send("LW_Sick_Inspect".Translate().Resolve(), MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            if (TradeSession.trader is not WorldParty party || party.CanTradeNow) return true;
            actuallyTraded = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
    public static class Patch_TradeDeal_TryExecute
    {
        internal sealed record CapturedRows(List<(CommodityDef good, float sold, float bought)> Moves, int TownId = -1, int OwnerId = -1, WorldParty Merchant = null,
            Dictionary<ThingDef, int> Drugs = null, bool Treat = false)
        {
            internal ITrader Seller;
            internal bool Relief;
            internal Dictionary<ThingDef, Delivery> Delivered;
            // Animals live on with the trader, so their sale has its own check.
            internal List<(int index, int ordered, List<Pawn> animals)> Animals;
            // Counted drugs have their own check of the stock (DrugTrade.Consume): only the doses the town used up count.
            internal Dictionary<Thing, int> Before;
        }

        internal sealed class Delivery
        {
            internal int Before, Bought;
            internal readonly Dictionary<Thing, int> Stock = new();
            internal Dictionary<Thing, int> OlderInfections;
            private readonly List<(int index, int ordered, Dictionary<Thing, int> sources, TaintedFood meals)> rows = new();

            internal void Capture(Tradeable row, int index, bool mealsOn = false)
            {
                var sources = new Dictionary<Thing, int>();
                TaintedFood meals = null;
                foreach (Thing item in row.thingsColony)
                {
                    if (item is Pawn || item.def != row.ThingDef || !sources.TryAdd(item, item.stackCount)) continue;
                    if (mealsOn) TaintedFood.Capture(ref meals, item);
                }
                rows.Add((index, row.CountToTransferToDestination, sources, meals));
            }

            /// <summary>What of this good really came in; the moves are put right by it. It uses nothing up (<see cref="Consume"/>).</summary>
            internal int Verify(List<Thing> goods, List<(CommodityDef, float, float)> moves, CompSettlementLife origin = null)
            {
                // A successful deal can skip one grade. Keep each row's own value and require both a debit and a stock gain.
                int candidates = 0, growth = 0;
                foreach (Thing item in goods)
                {
                    Stock.TryGetValue(item, out int kept);
                    if (item.stackCount <= kept) continue;
                    candidates++;
                    growth += item.stackCount - kept;
                }
                int available = Math.Min(growth, Math.Max(0, goods.Sum(t => t.stackCount) - Before + Bought));
                int verified = 0;
                List<TaintedFood> delivered = null;
                foreach (var (index, ordered, sources, meals) in rows)
                {
                    int debit = 0;
                    foreach (var (source, count) in sources)
                        debit += source.Destroyed || goods.Contains(source) ? count : Math.Max(0, count - source.stackCount);
                    // Selling a pack animal can merge its leftovers into another source, overstating the debit.
                    int received = Math.Min(ordered, Math.Min(debit, available));
                    // A merged source cannot say whose infected meals stayed behind: then none are counted.
                    if (meals != null && received > 0 && received == debit) (delivered ??= new()).Add(meals);
                    available -= received;
                    verified += received;
                    var (good, sold, _) = moves[index];
                    if (received != ordered) moves[index] = (good, sold * received / ordered, 0f);
                }
                // Several replacements could have different quality or materials. Do not guess which one was sold.
                if (candidates > 1 && growth > verified)
                {
                    foreach (var row in rows) moves[row.index] = (moves[row.index].Item1, 0f, 0f);
                    return 0;
                }
                if (delivered != null && origin != null)
                    foreach (var meals in delivered) meals.Notify_Deal(origin, goods);
                return verified;
            }

            /// <summary>The town puts so much of what came in to use.</summary>
            internal void Consume(List<Thing> goods, int verified)
            {
                int left = verified;
                foreach (Thing item in goods)
                {
                    if (left <= 0) break;
                    Stock.TryGetValue(item, out int kept);
                    int take = Math.Min(left, item.stackCount - kept);
                    if (take <= 0) continue;
                    if (OlderInfections != null && OlderInfections.TryGetValue(item, out int infections) && take == item.stackCount - kept)
                        TaintedFood.UseMerged(item, take, infections);
                    else item.SplitOff(take).Destroy();
                    left -= take;
                }
            }
        }

        // The deal resets its tradeables after executing: capture what moves first.
        internal static void Prefix(TradeDeal __instance, out CapturedRows __state)
        {
            __state = null;
            if (__instance?.AllTradeables is not { } rows || LivingWorldMod.Settings is not { } settings
                || !(settings.marketPrices || settings.armsTrade || DrugTrade.On || Sickness.Any || TaintedFood.On) || MarketTrade.CurrentOrigin() is not { } origin) return;
            var moves = new List<(CommodityDef, float, float)>();
            bool relief = Sickness.Accepts(origin, TradeSession.trader?.Faction);
            __state = new CapturedRows(moves, origin.Settlement.ID, origin.Settlement.Faction.loadID, TradeSession.trader as WorldParty,
                DrugTrade.Counts(origin, TradeSession.trader?.Faction) ? DrugTrade.Given(rows) : null,
                DrugTrade.Cures(origin, TradeSession.trader?.Faction) || relief)
                { Relief = relief };

            bool verify = !SimClock.InHistory && TradeSession.trader is (Settlement or WorldParty or Pawn);
            bool mealsOn = verify && origin.Settlement.Faction == TradeSession.trader.Faction && TaintedFood.On;
            foreach (Tradeable t in rows)
            {
                if (t == null || t.IsCurrency || t.CountToTransfer == 0) continue;
                CommodityDef c = Commodities.Of(t.ThingDef);
                if (c == null || t.AnyThing is not Thing item) continue;
                float value = item.MarketValue * Mathf.Abs(t.CountToTransfer);
                if (t.ActionToDo == TradeAction.PlayerSells)
                {
                    if (verify && item is Pawn)
                        (__state.Animals ??= new()).Add((moves.Count, t.CountToTransferToDestination, t.thingsColony.OfType<Pawn>().ToList()));
                    else if (verify)
                    {
                        __state.Delivered ??= new();
                        if (!__state.Delivered.TryGetValue(t.ThingDef, out Delivery sale))
                            __state.Delivered[t.ThingDef] = sale = new();
                        sale.Capture(t, moves.Count, mealsOn && c == LWDefOf.LW_Food);
                    }
                    moves.Add((c, value, 0f));
                }
                else if (t.ActionToDo == TradeAction.PlayerBuys) moves.Add((c, 0f, value));
            }
            if (!verify) return;
            if (__state.Drugs?.Values.Any(doses => doses > 0) == true) __state.Before = new();
            if (__state.Delivered == null && __state.Before == null && __state.Animals == null) return;
            __state.Seller = TradeSession.trader;
            if (__state.Delivered == null && __state.Before == null) return;
            foreach (Thing item in ReceiptStock(__state.Seller))
            {
                if (Dosed(__state, item.def)) __state.Before[item] = item.stackCount;
                if (item is not Pawn && __state.Delivered is { } delivered && delivered.TryGetValue(item.def, out Delivery sale) && sale.Stock.TryAdd(item, item.stackCount))
                {
                    sale.Before += item.stackCount;
                    if (mealsOn && item.TryGetComp<CompMetalhorrorInfectible>() is { } meal)
                        (sale.OlderInfections ??= new())[item] = meal.Infections;
                }
            }
            // Buying another grade of the same item can hide the sale in the trader's total.
            if (__state.Delivered != null)
                foreach (Tradeable row in rows)
                    if (row is { IsCurrency: false, ActionToDo: TradeAction.PlayerBuys, ThingDef: { } def }
                        && __state.Delivered.TryGetValue(def, out Delivery sale))
                        sale.Bought += row.CountToTransferToSource;
        }

        // With no loaded carrier left the trader takes deliveries personally. The trade window still uses Goods.
        // The snapshots key by stack, so a pawn who also offers their inventory counts it only once.
        private static IEnumerable<Thing> ReceiptStock(ITrader trader) =>
            trader is Pawn pawn && pawn.inventory?.innerContainer is { } inventory ? trader.Goods.Concat(inventory) : trader.Goods;

        // A road party sends the animals home at once. A caravan on the map keeps them in its group: a loaded pack animal is not for sale there.
        private static bool Received(ITrader trader, Pawn animal) => trader switch
        {
            WorldParty => animal.Destroyed,
            Pawn pawn => !animal.Destroyed && pawn.GetLord() is { } lord && animal.GetLord() == lord,
            _ => !animal.Destroyed && trader.Goods.Contains(animal),
        };

        private static bool Dosed(CapturedRows state, ThingDef def) => state.Drugs != null && state.Drugs.TryGetValue(def, out int doses) && doses > 0;

        // Trade memory must see the transferred stacks before the town puts them to use.
        [HarmonyPriority(Priority.Last)]
        internal static void Finalizer(bool actuallyTraded, CapturedRows __state, bool __runOriginal, bool __result, Exception __exception)
        {
            if (__exception != null || !__runOriginal || !__result || !actuallyTraded && !TradeSession.giftMode
                || __state?.Moves is not { } moves || moves.Count == 0 && __state.Drugs == null
                || __state.TownId < 0 || __state.OwnerId < 0 || __state.Merchant != (TradeSession.trader as WorldParty)
                || __state.Seller != null && __state.Seller != TradeSession.trader) return;
            CompSettlementLife origin = MarketTrade.CurrentOrigin();
            if (origin?.Settlement.ID != __state.TownId || origin.Settlement.Faction?.loadID != __state.OwnerId) return;
            bool relief = __state.Relief && Sickness.Accepts(origin, TradeSession.trader?.Faction);
            bool market = actuallyTraded && LivingWorldMod.Settings?.marketPrices == true;
            if (__state.Animals != null)
                foreach (var (index, ordered, animals) in __state.Animals)
                {
                    int received = Math.Min(ordered, animals.Count(a => Received(TradeSession.trader, a)));
                    if (received != ordered) moves[index] = (moves[index].good, moves[index].sold * received / ordered, 0f);
                }
            float Medicine() => __state.Treat ? Mathf.Max(0f, moves.Where(m => m.good == LWDefOf.LW_Medicine).Sum(m => m.sold - m.bought)) : 0f;
            if (__state.Delivered != null)
            {
                var goods = ReceiptStock(TradeSession.trader).Where(t => t is not Pawn && !t.Destroyed && __state.Delivered.ContainsKey(t.def))
                    .Distinct().ToLookup(t => t.def);
                // First what really came in of every good, and only then what is used up: whether it arms the town depends on all of it.
                var verified = new Dictionary<ThingDef, int>();
                foreach (var (def, sale) in __state.Delivered) verified[def] = sale.Verify(goods[def].ToList(), moves, origin);
                bool arms = ArmsTrade.Counts(origin, TradeSession.trader?.Faction, moves, relief ? Sickness.ReserveValue(origin, Medicine()) : 0f);
                foreach (var (def, sale) in __state.Delivered)
                {
                    CommodityDef good = Commodities.Of(def);
                    bool consume = market || relief && good == LWDefOf.LW_Food || __state.Treat && good == LWDefOf.LW_Medicine
                        || arms && (good == LWDefOf.LW_Weapons || good == LWDefOf.LW_Medicine);
                    // Even with prices off, use up meals after counting infections. Clean meals look the same.
                    if (good == LWDefOf.LW_Food && TaintedFood.On && def.HasComp(typeof(CompMetalhorrorInfectible))) consume = true;
                    if (Dosed(__state, def)) __state.Drugs[def] = Math.Min(__state.Drugs[def], verified[def]);
                    else if (consume) sale.Consume(goods[def].ToList(), verified[def]);
                }
            }
            float medicine = Medicine();
            float reserved = relief && medicine > 0f ? Sickness.Aid(origin, medicine) : 0f;
            if (market && moves.Count > 0)
            {
                AidRequest plea = AidRequests.ActiveFor(origin.Settlement.ID);
                float delivered = plea?.delivered ?? 0f;
                var before = (float[])origin.stock.Clone();
                MarketTrade.ApplyDeal(origin, moves, reserved);
                try { MarketTrade.Report(origin, before, plea, delivered); }
                catch (Exception e) { LWLog.ErrorOnce("market line: " + e, 0x4c57a220); }
            }
            else if (relief)
            {
                // Even with market prices off, and for gifts below a goodwill point,
                // the town receives the food and medicine handed over at its gate.
                MarketTrade.ApplyDeal(origin, moves, reserved, reliefOnly: true);
            }
            if (LivingWorldMod.Settings?.armsTrade == true)
            {
                try { ArmsTrade.Notify_Deal(origin, TradeSession.trader?.Faction, moves, TradeSession.playerNegotiator, reserved); }
                catch (Exception e) { LWLog.ErrorOnce("arms deal: " + e, 0x4c57a201); }
            }
            if (DrugTrade.On && (__state.Before != null || medicine > 0f))
            {
                try
                {
                    if (__state.Before != null) DrugTrade.Consume(__state.Drugs, __state.Before, ReceiptStock(TradeSession.trader).ToList());
                    DrugTrade.Notify_Deal(origin, __state.Before == null ? null : __state.Drugs, medicine - reserved);
                }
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
        // The unit value too: a deal that takes the trader's last silver leaves the row empty.
        internal sealed record SettledSilver(TradeDeal Deal, Tradeable Currency, Pawn Trader, Pawn Negotiator, bool GiftMode, float UnitValue);

        internal static void Prefix(TradeDeal __instance, out SettledSilver __state) =>
            __state = __instance?.CurrencyTradeable is { } currency && currency.AnyThing is Thing silver
                ? new SettledSilver(__instance, currency, TradeSession.trader as Pawn, TradeSession.playerNegotiator, TradeSession.giftMode, silver.MarketValue)
                : null;

        internal static void Postfix(TradeDeal __instance, bool actuallyTraded, SettledSilver __state, bool __runOriginal, bool __result)
        {
            if (!__runOriginal || !__result || !actuallyTraded || __state is not { } state || state.Deal != __instance) return;
            if (state.GiftMode) return; // a gift is not a trade: no credit, no friendship
            if (TradeSession.trader != state.Trader) return; // the session moved on: these are no longer this deal's people
            float settled = Mathf.Abs(state.Currency.CountToTransfer) * state.UnitValue;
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
