using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Goods the colony offers a merchant (O1-O22): the price stays near the ordinary sale price, within a share of the treasury and below what buying the goods there costs, no silver, quality,
    /// stuffed or rotten goods; the deal sets the price aside once; nothing changes hands on the visit it was made on, by any route; on a later visit (letter or command) or by caravan it
    /// pays exactly the price, once, and fame by value; every other end (lapse, rejection, death, a lost town, war, removal, a reload) gives the silver back once. The town's own request
    /// is answered first, and the merchant comes to the colony that has the goods.
    /// Every case must run to its end: one that finds no fixture is a problem, and the cases completed are counted against <see cref="OffersTotal"/>.
    /// </summary>
    public static partial class CommissionChecks
    {
        private const int OffersTotal = 22;
        private static int offerCases;
        private static int ownOrder = -1, ownFigure, ownFaction, ownCount, ownPrice, ownDue, ownVisit;
        private static ThingDef ownThing;

        private static void OfferCase(string name, Func<bool> body)
        {
            try
            {
                if (body()) offerCases++;
                else problems.Add($"commissions: offers: {name}: no fixture for the case (it did not run)");
            }
            catch (Exception e)
            {
                problems.Add($"commissions: offers: {name}: {e}");
            }
        }

        private static void OfferCases(LivingWorldComponent comp, Map map, List<FactionState> factions)
        {
            offerCases = 0;
            if (factions.Count == 0)
            {
                problems.Add("commissions: offers: fixture: no town of a faction a caravan can visit");
                return;
            }
            TownFixture t = MakeTown(factions[0]);
            float treasury0 = t.fs.treasury;
            var market = new MarketSnap(t.life);
            (bool prices, bool economy) = (LivingWorldMod.Settings.marketPrices, LivingWorldMod.Settings.simulateEconomy);
            var r = new SellRig { Comp = comp, Map = map, Fs = t.fs, Home = t.town, Life = t.life };
            List<Figure> saved = comp.figures;
            try
            {
                if (t.life.consumptionPerCapita == null) SettlementEconomy.RecomputeProfile(t.life);
                LivingWorldMod.Settings.simulateEconomy = true;
                // Only the merchant of the case is on the roster: a town has one merchant, and the cases before left many.
                comp.figures = new List<Figure>();
                OfferCase("O1 terms", () => OfferTerms(r));
                OfferCase("O2 placing", () => OfferPlaced(r));
                OfferCase("O3 same visit", () => OfferSameVisit(r));
                OfferCase("O4 next visit, letter", () => OfferDelivered(r));
                OfferCase("O5 next visit, command", () => OfferSold(r));
                OfferCase("O6 caravan", () => OfferByCaravan(r));
                OfferCase("O7 lapse without the goods", () => OfferLapse(r, goods: false));
                OfferCase("O8 lapse with the goods", () => OfferLapse(r, goods: true));
                OfferCase("O9 rejected", () => OfferRejected(r));
                OfferCase("O10 death", () => OfferEnds(r, "death", atOnce: true, f =>
                {
                    LeaveMap(f.pawn);
                    f.pawn.Kill(null);
                }));
                OfferCase("O11 town lost", () => OfferTownLost(r));
                OfferCase("O12 war", () => OfferWar(r));
                OfferCase("O13 removal", () => OfferEnds(r, "removal", atOnce: true, _ => Commissions.Notify_PreparedForRemoval(comp)));
                OfferCase("O14 refusals", () => OfferRefusals(r));
                OfferCase("O15 a town's own order", () => TownOrderKept(r));
                OfferCase("O17 no gain", () => OfferNoGain(r));
                OfferCase("O18 the town's request first", () => OfferAfterRequest(r));
                OfferCase("O19 second colony, own offer", () => OfferSecondColony(r, own: true));
                OfferCase("O20 second colony, town order", () => OfferSecondColony(r, own: false));
                OfferCase("O21 rotten goods, own offer", () => OfferRotten(r, own: true));
                OfferCase("O22 rotten goods, town order", () => OfferRotten(r, own: false));
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
                (LivingWorldMod.Settings.marketPrices, LivingWorldMod.Settings.simulateEconomy) = (prices, economy);
                foreach (Pawn p in r.Spawned) LeaveMap(p);
                foreach (Window w in Find.WindowStack.Windows.Where(w => w is Dialog_MessageBox).ToList()) Find.WindowStack.TryRemove(w, doCloseSound: false);
                t.unrelax();
                market.Restore();
                t.fs.treasury = treasury0;
            }
        }

        // ---- Fixtures ----

        /// <summary>The town's one merchant, just arrived on the colony map, their people rich.</summary>
        private static Figure Visitor(SellRig r)
        {
            r.Comp.figures.Clear();
            Figures.ResetCache();
            r.Fs.treasury = Rich;
            Figure f = OnMapMerchant(r);
            Figures.ResetCache();
            if (f != null) f.lastColonyVisitAbs = SimClock.TicksAbs;
            return f;
        }

        /// <summary>The visitor is offered the good; the price set aside, or -1.</summary>
        private static int Promise(SellRig r, Figure f, ThingDef def, string label)
        {
            GoodsQuote q = GoodsOffers.Quote(f, def);
            bool placed = q.Ok && GoodsOffers.Place(f.id, def, q.price, r.Map);
            Expect(placed && f.commissionDef == def && f.commissionCount == q.count && f.commissionPrice == q.price && r.Fs.treasury == Rich - q.price && GoodsOffers.IsOwn(f),
                $"offers: {label}: {def.defName} x{q.count} for {q.price} was not agreed ({q.refusal ?? GoodsOffers.WhyNotOffer(f, r.Map)}), treasury {r.Fs.treasury}");
            return placed ? q.price : -1;
        }

        /// <summary>The merchant went home and stands on the colony map again, five days after the offer.</summary>
        private static void ComeAgain(SellRig r, Figure f)
        {
            LeaveMap(f.pawn);
            if (Find.WorldPawns.Contains(f.pawn)) Find.WorldPawns.RemovePawn(f.pawn);
            GenSpawn.Spawn(f.pawn, CellFinder.RandomClosewalkCellNear(r.Map.Center, r.Map, 8), r.Map);
            f.commissionDue -= GenDate.TicksPerDay * 5;
            f.lastColonyVisitAbs = SimClock.TicksAbs;
        }

        private static void ExpectFame(SellRig r, int price, string label)
        {
            float want = Mathf.Min(GoodsOffers.FameCap, price * GoodsOffers.FamePerSilver);
            Expect(Mathf.Abs(r.Life.fame - want) < 1e-4f && want < Commissions.DeliveryFame, $"offers: {label}: the town's view of the colony is {r.Life.fame} after 0, expected {want}");
        }

        /// <summary>A text the player reads: resolved, no key, no gap where a name should be.</summary>
        private static void ExpectText(string text, string what, params string[] holds)
        {
            text = text?.StripTags() ?? "";
            Expect(text.Length > 0 && !text.Contains('{') && !text.Contains('}') && !text.Contains("LW_") && !text.Contains("  ") && holds.All(h => text.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0),
                $"offers: {what} reads '{text}' (expected to name {string.Join(", ", holds)})");
        }

        private static List<(ThingDef thing, int count)> ExpectedOfferGoods()
        {
            var expected = new List<(ThingDef thing, int count)>();
            foreach (CommodityDef c in Commodities.All)
            {
                if (c.commissionGoods.NullOrEmpty()) continue;
                foreach (CommissionGood g in c.commissionGoods)
                {
                    ThingDef d = g.thing;
                    if (g.count > 0 && d != null && d != ThingDefOf.Silver && Commodities.Of(d) != null
                        && !d.MadeFromStuff && !d.HasComp<CompQuality>() && WtlCompat.AllowsWorld(d))
                        expected.Add((d, g.count * 2));
                }
            }
            return expected;
        }

        // ---- The cases ----

        /// <summary>O1: every good is priced by the town's market, never above 1.1x its value; never silver, a quality or a stuffed good; within the treasury's share.</summary>
        private static bool OfferTerms(SellRig r)
        {
            Figure f = Visitor(r);
            List<(ThingDef thing, int count)> goods = GoodsOffers.Goods().ToList();
            Expect(goods.SequenceEqual(ExpectedOfferGoods()), "offers: the goods list does not match positive, offerable registry entries at two bundles");
            Expect(GoodsOffers.Premium == 1.25f && GoodsOffers.MarketCap == 1.1f && GoodsOffers.VanillaSell == 0.6f,
                "offers: the sale, premium and market-cap terms are not 0.6, 1.25 and 1.1");
            Expect(Mathf.Abs(GoodsOffers.BestBuyer - 0.585f) < 1e-6f, $"offers: the best-buyer factor is {GoodsOffers.BestBuyer}, not 0.585");
            Expect(GoodsOffers.TreasuryShare == 0.2f && GoodsOffers.Bundles == 2, "offers: the treasury share or bundle size changed");
            Expect(Mathf.Abs(GoodsOffers.FamePerSilver - 0.0002f) < 1e-8f && Mathf.Abs(GoodsOffers.FameCap - 0.1f) < 1e-6f,
                "offers: the fame-per-silver or fame cap changed");
            Expect(!GoodsOffers.Offerable(null) && !GoodsOffers.IsOwn(null) && !GoodsOffers.IsOwn(f), "offers: null or an open order was misclassified");
            if (f == null || goods.Count == 0) return false;
            LivingWorldMod.Settings.marketPrices = true;
            int follow = 0;
            foreach ((ThingDef thing, int count) in goods)
            {
                CommodityDef c = Commodities.Of(thing);
                Expect(thing != ThingDefOf.Silver && c != null && !thing.MadeFromStuff && !thing.HasComp<CompQuality>(), $"offers: {thing.defName} can be offered");
                float stock = r.Life.stock[c.index];
                r.Life.stock[c.index] = 0f;
                GoodsQuote scarce = GoodsOffers.Quote(f, thing);
                r.Life.stock[c.index] = 1e6f;
                GoodsQuote plenty = GoodsOffers.Quote(f, thing);
                r.Life.stock[c.index] = stock;
                float market = thing.BaseMarketValue * count;
                Expect(scarce.Ok && scarce.count == count && scarce.price > 0 && scarce.price <= market * 1.1f + 2.51f && scarce.price % 5 == 0 && plenty.price % 5 == 0 && plenty.price >= 5, $"offers: {count} {thing.defName} worth {market} are bought for {scarce.price} where the town has none ({scarce.refusal})");
                // A good at the clamp on both sides reads the same; most must not.
                Expect(plenty.price <= scarce.price, $"offers: the price of {thing.defName} runs against the town's market ({scarce.price} with none in stock, {plenty.price} with plenty)");
                if (plenty.price < scarce.price) follow++;
            }
            Expect(follow * 2 > goods.Count, $"offers: only {follow} of {goods.Count} prices follow the town's market");
            foreach (ThingDef never in new[] { ThingDefOf.Silver, Parka, ThingDefOf.Wall })
                Expect(!GoodsOffers.Offerable(never) && !GoodsOffers.Quote(f, never).Ok, $"offers: {never.defName} can be offered");
            foreach ((float silver, int price5) in new[] { (0f, 0), (0.4f, 5), (7.4f, 5), (7.6f, 10), (102.4f, 100), (102.6f, 105) })
                Expect(Commissions.RoundPrice(silver) == price5, $"offers: {silver} silver is rounded to {Commissions.RoundPrice(silver)}, not {price5}");
            // The treasury's share: one silver of the price too few, then enough.
            int price = GoodsOffers.Quote(f, ThingDefOf.WoodLog).price;
            r.Fs.treasury = (price - 1) * 5f;
            GoodsQuote dear = GoodsOffers.Quote(f, ThingDefOf.WoodLog);
            Expect(!dear.Ok && dear.price == price, $"offers: a treasury of {r.Fs.treasury} pays {price}, more than a fifth of it");
            ExpectText(dear.refusal, "the refusal of a poor town", r.Life.Settlement.Label);
            if (price <= 0) return false;
            r.Fs.treasury = price * 5f;
            Expect(GoodsOffers.Quote(f, ThingDefOf.WoodLog).Ok, $"offers: a treasury of {r.Fs.treasury} does not pay exactly one fifth of {price}");
            r.Fs.treasury = price * 5f + 1f;
            Expect(GoodsOffers.Quote(f, ThingDefOf.WoodLog).Ok, $"offers: a treasury of {r.Fs.treasury} does not pay {price}");
            return true;
        }

        /// <summary>O2: through the command, the menu and the confirmation: the price is set aside once, no goods or silver move, one order is open, the texts are whole.</summary>
        private static bool OfferPlaced(SellRig r)
        {
            Figure f = Visitor(r);
            if (f == null) return false;
            Pawn pawn = f.pawn;
            ThingDef def = ThingDefOf.WoodLog;
            IEnumerable<Gizmo> chain = pawn.GetGizmos();
            Patch_Pawn_GetGizmos_Orders.Postfix(pawn, ref chain);
            foreach (IEnumerable<Gizmo> gizmos in new[] { pawn.GetGizmos(), chain, chain })
                Expect(gizmos.OfType<MerchantOrders.OrdersCommand>().Count() == 1, $"offers: {gizmos.OfType<MerchantOrders.OrdersCommand>().Count()} orders commands on the merchant");
            Command_Action command = GoodsOffers.Command(pawn);
            Expect(command != null && OrderLines(pawn)?.Count(o => !o.Disabled && SameText(o.Label, command.defaultLabel)) == 1, "offers: the orders menu does not offer goods");
            Expect(command is { Disabled: false }, $"offers: the command is {(command == null ? "missing" : "disabled: " + command.disabledReason)}");
            ExpectText(command?.defaultLabel, "the command");
            ExpectText(command?.defaultDesc, "the command's description", f.name, f.homeName);
            // Nobody else has it, and not with the part off.
            Expect(GoodsOffers.Command(null) == null && r.Map.mapPawns.FreeColonistsSpawned.All(p => GoodsOffers.Command(p) == null), "offers: a colonist has the offer command");
            f.role = FigureRole.Traveller;
            Expect(GoodsOffers.Command(pawn) == null, "offers: a traveller has the offer command");
            f.role = FigureRole.Merchant;
            LivingWorldMod.Settings.simulateEconomy = false;
            Expect(GoodsOffers.Command(pawn) == null, "offers: the command is there without a market");
            LivingWorldMod.Settings.simulateEconomy = true;

            GoodsQuote q = GoodsOffers.Quote(f, def);
            List<FloatMenuOption> options = GoodsOffers.MenuOptions(f, r.Map);
            Expect(options.Count == GoodsOffers.Goods().Count(), $"offers: the menu has {options.Count} goods of {GoodsOffers.Goods().Count()}");
            foreach (FloatMenuOption o in options) ExpectText(o.Label, "a menu line");
            string line = "LW_Offer_Option".Translate(q.count.Named("COUNT"), Commissions.Goods(def, q.count), q.price.Named("SILVER")).Resolve();
            FloatMenuOption option = options.FirstOrDefault(o => SameText(o.Label, line));
            Expect(option?.action != null, $"offers: no menu line '{line}'");
            if (option?.action == null) return true;
            Books before = BooksOf(r, f, def);
            option.action();
            Dialog_MessageBox dialog = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
            ExpectText(dialog?.text.Resolve(), "the confirmation", f.name, f.homeName, q.price.ToString(), q.count.ToString(),
                Commissions.DueDays.ToString(), "later visit", "on delivery", "Breaking the deal costs up to 5");
            Expect(NoticesChecks.ShortOrder(dialog?.text.Resolve()) && dialog.buttonAText == $"Offer for {q.price} silver",
                "offers: expected short terms and the offer price on the button");
            Expect(BooksOf(r, f, def).Equals(before), "offers: opening the confirmation moved something");
            using var scope = new MessageScope();
            Confirm(dialog);
            Expect(BooksOf(r, f, def).Equals(before with { Treasury = Rich - q.price, Order = def, OrderId = f.commissionId }) && f.commissionId >= 1 && f.commissionPrice == q.price && f.commissionCount == q.count && GoodsOffers.IsOwn(f),
                $"offers: agreeing changed the books {before} -> {BooksOf(r, f, def)}, order of {f.commissionCount} for {f.commissionPrice}");
            string said = Whole(scope.Seen);
            Expect(SaidOnce(scope.Seen, MessageTypeDefOf.PositiveEvent), $"offers: agreeing said {Describe(scope.Seen)}");
            ExpectText(said, "the agreement", f.name, q.price.ToString());
            Expect(!said.Contains("LW_Commission_RouteHere".Translate(pawn.Named("PAWN")).Resolve()), "offers: the agreement promises a sale on this visit");
            // The confirmation answered again opens nothing more.
            Books agreed = BooksOf(r, f, def);
            Confirm(dialog);
            Expect(BooksOf(r, f, def).Equals(agreed), "offers: the confirmation answered twice set silver aside twice");
            command = GoodsOffers.Command(pawn);
            Expect(command is { Disabled: true } && SameText(command.disabledReason, "LW_Commission_SellNowBusy".Translate(f.name.Named("NAME")).Resolve()), "offers: a second offer can be made while one is open");
            Expect(command != null && OrderLines(pawn)?.Count(o => o.Disabled && SameText(o.Label, LineOf(command))) == 1, "offers: the orders menu does not say why a second offer has to wait");
            LeaveMap(pawn);
            Expect(GoodsOffers.Command(pawn) == null, "offers: a merchant off the map has the offer command");
            Expect(!GoodsOffers.SameVisit(f) && GoodsOffers.WhyNotYet(f) == null, "offers: an off-map merchant still waits for a visit");
            Expect(GoodsOffers.CommandSafe(null) == null, "offers: the safe command did not reject a null pawn");
            return true;
        }

        /// <summary>O3: with the goods in stock, no route takes them on the visit of the offer: the command is disabled, the sale refused, the caravan refused; a merchant whose arrival is not known too.</summary>
        private static bool OfferSameVisit(SellRig r)
        {
            Figure f = Visitor(r);
            ThingDef def = ThingDefOf.WoodLog;
            if (f == null || Promise(r, f, def, "same visit") <= 0) return false;
            int count = f.commissionCount;
            StockOn(r.Map, def, count);
            Caravan car = TownCaravan(r.Home, (def, count));
            int purse = car == null ? 0 : CaravanSilver(car);
            try
            {
                ThingDef ownDef = f.commissionDef;
                f.commissionCount = count - 1;
                Expect(!GoodsOffers.IsOwn(f), "offers: a different count reads as the colony's offer");
                f.commissionCount = count;
                f.commissionDef = ThingDefOf.Silver;
                Expect(!GoodsOffers.IsOwn(f), "offers: a different good reads as the colony's offer");
                f.commissionDef = ownDef;
                Expect(Mathf.Abs(GoodsOffers.FameFor(f, 1) - 0.0002f) < 1e-7f, "offers: one silver did not give 0.0002 fame");
                Expect(Mathf.Abs(GoodsOffers.FameFor(f, 499) - 0.0998f) < 1e-5f, "offers: 499 silver did not give 0.0998 fame");
                Expect(Mathf.Abs(GoodsOffers.FameFor(f, 500) - 0.1f) < 1e-6f, "offers: 500 silver did not reach the 0.1 fame cap");
                Expect(Mathf.Abs(GoodsOffers.FameFor(f, 1000) - 0.1f) < 1e-6f, "offers: fame exceeded the 0.1 cap");
                string reason = "LW_Offer_NextVisit".Translate(f.name.Named("NAME"), f.homeName.Named("HOME")).Resolve();
                Expect(Commissions.TownLine(r.Life)?.Contains("check caravan options") == true, "offers: the town promises handover during the same visit");
                ExpectText(reason, "the wait for the next visit", f.name, f.homeName);
                foreach (int arrival in new[] { SimClock.TicksAbs, -1 })
                {
                    f.lastColonyVisitAbs = arrival;
                    Command_Action sell = Commissions.SellCommand(f.pawn);
                    Expect(sell is { Disabled: true } && SameText(sell.disabledReason, reason), $"offers: on the visit of the offer (arrival {arrival}) the sell command is {(sell == null ? "missing" : sell.Disabled ? "disabled: " + sell.disabledReason : "enabled")}");
                    Books before = BooksOf(r, f, def);
                    using (var scope = new MessageScope())
                    {
                        Expect(!Commissions.SellOrder(f.id, f.commissionId) && BooksOf(r, f, def).Equals(before), $"offers: the goods were sold on the visit of the offer (arrival {arrival})");
                        ExpectRefusal(scope, reason, "offers: same visit");
                    }
                    Expect(car != null && !Commissions.DeliverAtTown(f.id, f.commissionId, car, r.Home) && Handover.Count(car, def) == count && CaravanSilver(car) == purse && BooksOf(r, f, def).Equals(before),
                        $"offers: a caravan handed the goods over while the merchant was still at the colony (arrival {arrival})");
                }
            }
            finally
            {
                if (car != null) RoadChecks.DisposeCaravan(car);
                Tidy(r, f, def, count);
            }
            return car != null;
        }

        /// <summary>O4: on the next visit the letter pays exactly the price from the silver set aside, once, and fame by value; a new offer on that visit has to wait again.</summary>
        private static bool OfferDelivered(SellRig r)
        {
            Figure f = Visitor(r);
            ThingDef def = ThingDefOf.WoodLog;
            int price = f == null ? -1 : Promise(r, f, def, "next visit");
            if (price <= 0) return false;
            int count = f.commissionCount;
            StockOn(r.Map, def, count);
            ComeAgain(r, f);
            Visit(f, r.Home, r.Map);
            ChoiceLetter_Commission letter = Letters(f, delivery: true).FirstOrDefault();
            Expect(letter != null, "offers: the merchant did not ask for the goods on their next visit");
            if (letter == null) return false;
            ExpectText(letter.Text.Resolve(), "the delivery letter", price.ToString());
            r.Life.fame = 0f;
            f.tradedSilver = 0f;
            Books before = BooksOf(r, f, def);
            Expect(Commissions.Accept(letter), "offers: the delivery was refused");
            Expect(f.tradedSilver == price, $"offers: the delivery for {price} counts as {f.tradedSilver} silver of trade with the merchant");
            Find.LetterStack.RemoveLetter(letter);
            Books after = BooksOf(r, f, def);
            Expect(after.Goods == before.Goods - count && after.Silver == before.Silver + price && after.Treasury == Rich - price && after.Order == null && after.Delivered == before.Delivered + 1,
                $"offers: the delivery of {count} for {price} changed the books {before} -> {after}");
            ExpectFame(r, price, "delivery");
            Commissions.Accept(letter);
            Commissions.End(f);
            Expect(BooksOf(r, f, def).Equals(after), "offers: the delivered goods were paid or refunded again");
            // The same visit again: the new offer waits, so no second fame on it.
            r.Fs.treasury = Rich;
            float fame = r.Life.fame;
            if (Promise(r, f, def, "second offer") <= 0) return false;
            StockOn(r.Map, def, count);
            Expect(!Commissions.SellOrder(f.id, f.commissionId) && r.Life.fame == fame, "offers: a second offer was sold on the visit it was made on");
            Tidy(r, f, def, count);
            return true;
        }

        /// <summary>O5: on the next visit the merchant's command sells them, once.</summary>
        private static bool OfferSold(SellRig r)
        {
            Figure f = Visitor(r);
            ThingDef def = ThingDefOf.Cloth;
            int price = f == null ? -1 : Promise(r, f, def, "next visit command");
            if (price <= 0) return false;
            int count = f.commissionCount, orderId = f.commissionId;
            StockOn(r.Map, def, count);
            ComeAgain(r, f);
            Command_Action sell = Commissions.SellCommand(f.pawn);
            Expect(sell is { Disabled: false }, $"offers: on the next visit the sell command is {(sell == null ? "missing" : "disabled: " + sell.disabledReason)}");
            r.Life.fame = 0f;
            Books before = BooksOf(r, f, def);
            Expect(Commissions.SellOrder(f.id, orderId), "offers: the goods could not be sold on the next visit");
            Books after = BooksOf(r, f, def);
            Expect(after.Goods == before.Goods - count && after.Silver == before.Silver + price && after.Treasury == Rich - price && after.Order == null, $"offers: the sale of {count} for {price} changed the books {before} -> {after}");
            ExpectFame(r, price, "sale");
            Expect(!Commissions.SellOrder(f.id, orderId) && BooksOf(r, f, def).Equals(after), "offers: the goods were sold twice");
            return true;
        }

        /// <summary>O6: once the merchant has left, a caravan hands the goods over at their town and is paid the price, once.</summary>
        private static bool OfferByCaravan(SellRig r)
        {
            Figure f = Visitor(r);
            ThingDef def = ThingDefOf.WoodLog;
            int price = f == null ? -1 : Promise(r, f, def, "caravan");
            if (price <= 0) return false;
            int count = f.commissionCount, orderId = f.commissionId;
            Expect(OpenMatters.RouteFor(f, r.Home) == OpenMatters.Collection.AwaitReturn, $"offers: on the visit of the offer the open matter points to {OpenMatters.RouteFor(f, r.Home)}");
            LeaveMap(f.pawn);
            Expect(OpenMatters.RouteFor(f, r.Home) == OpenMatters.Collection.Town, $"offers: once the merchant has left the open matter points to {OpenMatters.RouteFor(f, r.Home)}");
            Caravan car = TownCaravan(r.Home, (def, count + 7));
            if (car == null) return false;
            int purse = CaravanSilver(car);
            try
            {
                r.Life.fame = 0f;
                Command_Action hand = CommandFor(r.Life, car, f);
                Expect(hand is { Disabled: false }, $"offers: at the town the handover is {(hand == null ? "missing" : "disabled: " + hand.disabledReason)}");
                Expect(Commissions.DeliverAtTown(f.id, orderId, car, r.Home), "offers: the caravan's goods were refused");
                Expect(Handover.Count(car, def) == 7 && CaravanSilver(car) - purse == price && r.Fs.treasury == Rich - price && f.commissionDef == null,
                    $"offers: the caravan kept {Handover.Count(car, def)} of 7, was paid {CaravanSilver(car) - purse} of {price}, treasury {r.Fs.treasury}");
                ExpectFame(r, price, "caravan");
                Commissions.DeliverAtTown(f.id, orderId, car, r.Home);
                Commissions.End(f);
                Expect(Handover.Count(car, def) == 7 && CaravanSilver(car) - purse == price && r.Fs.treasury == Rich - price, "offers: the caravan was paid twice, or the price was refunded as well");
            }
            finally
            {
                RoadChecks.DisposeCaravan(car);
            }
            return true;
        }

        /// <summary>O7, O8: a deal nobody filled lapses: the silver goes back once; a colony without the goods loses a little fame, one that had them waiting does not.</summary>
        private static bool OfferLapse(SellRig r, bool goods)
        {
            Figure f = Visitor(r);
            ThingDef def = goods ? ThingDefOf.WoodLog : GoodsOffers.Goods().FirstOrDefault(g => CountOnMap(r.Map, g.thing) < g.count).thing;
            if (f == null || def == null || Promise(r, f, def, "lapse") <= 0) return false;
            int count = f.commissionCount;
            if (goods) StockOn(r.Map, def, count);
            LeaveMap(f.pawn);
            r.Life.fame = 0f;
            Books before = BooksOf(r, f, def);
            f.commissionDue = Find.TickManager.TicksGame - GenDate.TicksPerDay * (Commissions.DueDays + 1);
            Commissions.DailyCheck(r.Comp);
            Commissions.DailyCheck(r.Comp);
            Expect(BooksOf(r, f, def).Equals(before with { Treasury = Rich, Order = null, OrderId = -1 }), $"offers: the lapse changed the books {before} -> {BooksOf(r, f, def)}");
            Expect(Mathf.Approximately(r.Life.fame, goods ? 0f : -0.05f), $"offers: the lapse ({(goods ? "goods waiting" : "no goods")}) left the town's view of the colony at {r.Life.fame}");
            if (goods) RemoveUnits(r.Map, def, count);
            return true;
        }

        /// <summary>O9: the player sends the merchant away on the next visit: the silver goes back once, a little fame is lost.</summary>
        private static bool OfferRejected(SellRig r)
        {
            Figure f = Visitor(r);
            ThingDef def = ThingDefOf.WoodLog;
            if (f == null || Promise(r, f, def, "rejected") <= 0) return false;
            int count = f.commissionCount;
            StockOn(r.Map, def, count);
            ComeAgain(r, f);
            Visit(f, r.Home, r.Map);
            ChoiceLetter_Commission letter = Letters(f, delivery: true).FirstOrDefault();
            if (letter == null) return false;
            r.Life.fame = 0f;
            Books before = BooksOf(r, f, def);
            Commissions.Decline(letter);
            Commissions.Decline(letter);
            Commissions.Accept(letter);
            Expect(BooksOf(r, f, def).Equals(before with { Treasury = Rich, Order = null, OrderId = -1 }) && Mathf.Approximately(r.Life.fame, -0.05f), $"offers: rejecting changed the books {before} -> {BooksOf(r, f, def)}, fame {r.Life.fame}");
            Tidy(r, f, def, count);
            return true;
        }

        /// <summary>O10, O13: the deal ends without a sale and without anyone's fault: the silver goes back once, nothing else moves. What ends it does so
        /// <paramref name="atOnce"/> or at the next daily check, judged before the case ends the deal itself.</summary>
        private static bool OfferEnds(SellRig r, string label, bool atOnce, Action<Figure> end)
        {
            Figure f = Visitor(r);
            ThingDef def = ThingDefOf.WoodLog;
            if (f == null || Promise(r, f, def, label) <= 0) return false;
            int silver = Demands.ColonySilver(r.Map), goods = CountOnMap(r.Map, def), orderId = f.commissionId;
            r.Life.fame = 0f;
            end(f);
            if (!atOnce) Commissions.DailyCheck(r.Comp);
            Expect(f.commissionDef == null && r.Fs.treasury == Rich, $"offers: {label} did not end the deal (open {f.commissionDef != null}, treasury {r.Fs.treasury} of {Rich})");
            Commissions.DailyCheck(r.Comp);
            Commissions.End(f);
            Commissions.SellOrder(f.id, orderId);
            Expect(f.commissionDef == null && r.Fs.treasury == Rich && Demands.ColonySilver(r.Map) == silver && CountOnMap(r.Map, def) == goods && r.Life.fame == 0f,
                $"offers: {label}: treasury {r.Fs.treasury} of {Rich}, colony silver {Demands.ColonySilver(r.Map) - silver:+0;-0;0}, goods {CountOnMap(r.Map, def) - goods:+0;-0;0}, fame {r.Life.fame}, open {f.commissionDef != null}");
            return true;
        }

        /// <summary>O11: the town is captured, or gone: the deal ends with the silver back at those who set it aside.</summary>
        private static bool OfferTownLost(SellRig r)
        {
            Faction owner = r.Home.Faction;
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != owner && !x.IsPlayer && !x.defeated && FactionState.IsSimulated(x));
            if (other == null) return false;
            bool captured;
            try
            {
                captured = OfferEnds(r, "captured", atOnce: false, _ => r.Home.SetFaction(other));
            }
            finally
            {
                if (r.Home.Faction != owner) r.Home.SetFaction(owner);
            }
            return captured && OfferEnds(r, "town gone", atOnce: false, f => f.homeId = -987654);
        }

        /// <summary>O12: at war nothing is sold by any route and no new offer is taken; the deal waits, and its silver goes back when it lapses.</summary>
        private static bool OfferWar(SellRig r)
        {
            Figure f = Visitor(r);
            ThingDef def = ThingDefOf.WoodLog;
            if (f == null || Promise(r, f, def, "war") <= 0) return false;
            int count = f.commissionCount;
            StockOn(r.Map, def, count);
            ComeAgain(r, f);
            Action peace = Antagonise(r.Fs.faction);
            try
            {
                Books before = BooksOf(r, f, def);
                Expect(Commissions.SellCommand(f.pawn) == null && GoodsOffers.Command(f.pawn) == null && !Commissions.SellOrder(f.id, f.commissionId), "offers: an enemy merchant trades");
                LeaveMap(f.pawn);
                Commissions.DailyCheck(r.Comp);
                Expect(Commissions.WhyNotAtTown(f, r.Home, null) != null && BooksOf(r, f, def).Equals(before), $"offers: war changed the books {before} -> {BooksOf(r, f, def)}");
                f.commissionDue = Find.TickManager.TicksGame - GenDate.TicksPerDay * (Commissions.DueDays + 1);
                Commissions.DailyCheck(r.Comp);
                Expect(BooksOf(r, f, def).Equals(before with { Treasury = Rich, Order = null, OrderId = -1 }), $"offers: the lapse in war changed the books {before} -> {BooksOf(r, f, def)}");
            }
            finally
            {
                peace();
                RemoveUnits(r.Map, def, count);
            }
            return true;
        }

        private static void OfferAvailabilityGuards(SellRig r, Figure f, ThingDef def)
        {
            bool economy = LivingWorldMod.Settings.simulateEconomy;
            try
            {
                LivingWorldMod.Settings.simulateEconomy = false;
                string off = "LW_Commission_SellNowOff".Translate().Resolve();
                Expect(SameText(GoodsOffers.WhyNotOffer(f, r.Map), off), "offers: the disabled part did not refuse the offer");
                List<FloatMenuOption> options = GoodsOffers.MenuOptions(f, r.Map);
                Expect(options.Count == 1 && options[0].action == null && SameText(options[0].Label, off),
                    "offers: the disabled part did not produce one passive menu line");
                Books before = BooksOf(r, f, def);
                using (var scope = new MessageScope())
                {
                    Expect(!GoodsOffers.Place(f.id, def, 0, r.Map) && BooksOf(r, f, def).Equals(before),
                        "offers: the disabled part changed the books");
                    ExpectRefusal(scope, off, "offers: disabled part");
                }
            }
            finally
            {
                LivingWorldMod.Settings.simulateEconomy = economy;
            }
            string cannot = "LW_Offer_CannotTalk".Translate(f.name.Named("NAME")).Resolve();
            Expect(SameText(GoodsOffers.WhyNotOffer(f, null), cannot), "offers: a null map did not refuse the offer");
            List<FloatMenuOption> noMap = GoodsOffers.MenuOptions(f, null);
            Expect(noMap.Count == 1 && noMap[0].action == null && SameText(noMap[0].Label, cannot),
                "offers: a null map did not produce one passive menu line");
            Books noMapBefore = BooksOf(r, f, def);
            using (var scope = new MessageScope())
            {
                Expect(!GoodsOffers.Place(f.id, def, 0, null) && BooksOf(r, f, def).Equals(noMapBefore),
                    "offers: a null map changed the books");
                ExpectRefusal(scope, cannot, "offers: null map");
            }
            string nullName = "LW_Offer_CannotTalk".Translate("?".Named("NAME")).Resolve();
            Expect(SameText(GoodsOffers.WhyNotOffer(null, r.Map), nullName), "offers: a null figure did not refuse the offer");
            List<FloatMenuOption> nullFigure = GoodsOffers.MenuOptions(null, r.Map);
            Expect(nullFigure.Count == 1 && nullFigure[0].action == null && SameText(nullFigure[0].Label, nullName),
                "offers: a null figure did not produce one passive menu line");
            float treasury = r.Fs.treasury;
            try
            {
                r.Fs.treasury = 0f;
                List<FloatMenuOption> refused = GoodsOffers.MenuOptions(f, r.Map);
                Expect(refused.Count == GoodsOffers.Goods().Count() && refused.All(o => o.action == null),
                    "offers: a refused quote did not produce a passive menu line");
            }
            finally
            {
                r.Fs.treasury = treasury;
            }
        }

        private static void OfferQuoteGuards(SellRig r, Figure f, ThingDef def)
        {
            float[] consumption = r.Life.consumptionPerCapita;
            try
            {
                r.Life.consumptionPerCapita = null;
                GoodsQuote notReady = GoodsOffers.Quote(f, def);
                string ready = "LW_Purchase_NotReady".Translate(r.Life.Settlement.Label.Named("HOME")).Resolve();
                Expect(!notReady.Ok && SameText(notReady.refusal, ready), "offers: an unbuilt market profile was quoted");
            }
            finally
            {
                r.Life.consumptionPerCapita = consumption;
            }
            int home = f.homeId;
            try
            {
                f.homeId = -987654;
                GoodsQuote gone = GoodsOffers.Quote(f, def);
                string cannot = "LW_Offer_CannotTalk".Translate(f.name.Named("NAME")).Resolve();
                Expect(!gone.Ok && SameText(gone.refusal, cannot), "offers: a quote survived a missing town");
            }
            finally
            {
                f.homeId = home;
            }
            float loss = Find.Storyteller.difficulty.tradePriceFactorLoss;
            try
            {
                Find.Storyteller.difficulty.tradePriceFactorLoss = 1f;
                GoodsQuote zero = GoodsOffers.Quote(f, def);
                string cannotPay = "LW_Offer_CannotPay".Translate(zero.count.Named("COUNT"), Commissions.Goods(def, zero.count),
                    r.Life.Settlement.Label.Named("HOME")).Resolve();
                Expect(!zero.Ok && zero.price == 0 && SameText(zero.refusal, cannotPay), "offers: a zero price was quoted as payable");
            }
            finally
            {
                Find.Storyteller.difficulty.tradePriceFactorLoss = loss;
            }
            var byId = Traverse.Create(r.Comp).Field<Dictionary<int, FactionState>>("stateById").Value;
            int faction = r.Fs.faction.loadID;
            if (byId == null || !byId.ContainsKey(faction) || byId[faction] == null)
            {
                Expect(false, "offers: the missing-payer fixture is unavailable");
                return;
            }
            FactionState payer = byId[faction];
            var removed = new List<(int index, FactionState state)>();
            for (int i = r.Comp.factionStates.Count - 1; i >= 0; i--)
            {
                FactionState state = r.Comp.factionStates[i];
                if (state?.factionId != f.factionId) continue;
                removed.Add((i, state));
                r.Comp.factionStates.RemoveAt(i);
            }
            byId.Remove(faction);
            try
            {
                GoodsQuote noPayer = GoodsOffers.Quote(f, def);
                string cannot = "LW_Offer_CannotTalk".Translate(f.name.Named("NAME")).Resolve();
                Expect(!noPayer.Ok && SameText(noPayer.refusal, cannot), "offers: a quote survived a missing payer");
            }
            finally
            {
                foreach ((int index, FactionState state) in removed.OrderBy(x => x.index))
                    r.Comp.factionStates.Insert(index, state);
                byId[faction] = payer;
            }
        }

        /// <summary>O14: an answer that is out of date (another price, goods nobody offers, a poor town, the merchant gone) is refused with the reason and changes nothing.</summary>
        private static bool OfferRefusals(SellRig r)
        {
            Figure f = Visitor(r);
            if (f == null) return false;
            ThingDef def = ThingDefOf.WoodLog;
            int price = GoodsOffers.Quote(f, def).price;
            void Refuse(ThingDef thing, int at, string expected, string what)
            {
                Books before = BooksOf(r, f, def);
                using var scope = new MessageScope();
                Expect(!GoodsOffers.Place(f.id, thing, at, r.Map) && BooksOf(r, f, def).Equals(before), $"offers: {what} was taken");
                ExpectRefusal(scope, expected, "offers: " + what);
            }
            OfferAvailabilityGuards(r, f, def);
            OfferQuoteGuards(r, f, def);
            Refuse(def, price + 1, "LW_Purchase_Stale".Translate().Resolve(), "an old price");
            Refuse(ThingDefOf.Silver, price, "LW_Offer_NotWanted".Translate(f.name.Named("NAME")).Resolve(), "silver");
            r.Fs.treasury = price;
            Refuse(def, price, GoodsOffers.Quote(f, def).refusal, "an offer beyond the treasury's share");
            r.Fs.treasury = Rich;
            LeaveMap(f.pawn);
            Refuse(def, price, "LW_Offer_CannotTalk".Translate(f.name.Named("NAME")).Resolve(), "an offer to a merchant who left");
            return true;
        }

        /// <summary>O15: an order the town asked for is not read as an offer, whatever the good; it still sells on the spot and brings the fame it did.</summary>
        private static bool TownOrderKept(SellRig r)
        {
            Figure f = Visitor(r);
            if (f == null) return false;
            foreach (CommodityDef c in Commodities.All)
                foreach (CommissionGood g in c.commissionGoods ?? new List<CommissionGood>())
                {
                    (f.commissionDef, f.commissionCount) = (g.thing, g.count);
                    Expect(!GoodsOffers.IsOwn(f), $"offers: a town's order of {g.count} {g.thing?.defName} reads as an offer of the colony's");
                }
            f.ClearCommission();
            int price = Take(f, r.Fs, r.Home, r.Map, "town order");
            if (price <= 0) return false;
            ThingDef def = f.commissionDef;
            Expect(GoodsOffers.FameFor(f, price) == Commissions.DeliveryFame, "offers: a town's own order did not give the delivery fame");
            StockOn(r.Map, def, f.commissionCount);
            r.Life.fame = 0f;
            int silver = Demands.ColonySilver(r.Map);
            Expect(Commissions.SellOrder(f.id, f.commissionId) && Demands.ColonySilver(r.Map) - silver == price && Mathf.Abs(r.Life.fame - 0.2f) < 1e-4f, $"offers: a town's order no longer sells on the spot for +0.2 (fame {r.Life.fame})");
            return true;
        }

        // ---- O17-O22: the price against buying back, the town's own request, a second colony, rotten goods ----

        /// <summary>
        /// O17: nobody gains by buying goods from the town and offering them back: the quote after the purchase is what the best negotiator of the game paid for them at most
        /// (rounded to the nearest 5), whatever the town's stores, its view of the colony, a fair or the market setting. The cap leaves the ordinary price alone.
        /// </summary>
        private static bool OfferNoGain(SellRig r)
        {
            Figure f = Visitor(r);
            List<(ThingDef thing, int count)> goods = GoodsOffers.Goods().ToList();
            if (f == null || goods.Count == 0) return false;
            float loss = Find.Storyteller.difficulty.tradePriceFactorLoss;
            (float fame, int fair, bool market) = (r.Life.fame, r.Life.fairUntilTicks, LivingWorldMod.Settings.marketPrices);
            try
            {
                foreach (bool prices in new[] { true, false })
                    foreach (float view in new[] { 0f, 1f, -1f })
                        foreach (bool fairOn in new[] { false, true })
                        {
                            LivingWorldMod.Settings.marketPrices = prices;
                            r.Life.fame = view;
                            r.Life.fairUntilTicks = fairOn ? Find.TickManager.TicksGame + GenDate.TicksPerDay : -1;
                            foreach ((ThingDef thing, int count) in goods)
                            {
                                float value = thing.BaseMarketValue * count, units = Handover.Units(thing, count, out CommodityDef c), stock = r.Life.stock[c.index];
                                foreach (float held in new[] { units, units * 3f, r.Life.TargetStock(c) + units })
                                {
                                    r.Life.stock[c.index] = held;
                                    float paid = value * 1.4f * (1f + loss) * MarketTrade.PlayerFactorAt(r.Life, c, playerBuys: true) * (1f - 0.395f - 0.02f);
                                    r.Life.stock[c.index] = held - units;
                                    int back = GoodsOffers.Quote(f, thing).price;
                                    r.Life.stock[c.index] = stock;
                                    Expect(back <= paid + 2.51f, $"offers: {count} {thing.defName} bought for {paid} are taken back for {back} (market prices {prices}, view {view}, fair {fairOn}, {held} units in the stores)");
                                }
                                if (prices) continue;
                                float sale = value * 0.6f * thing.GetStatValueAbstract(StatDefOf.SellPriceFactor) * (1f - loss);
                                float bought = value * 1.4f * (1f + loss) * (1f - 0.395f - 0.02f);
                                float expected = Mathf.Min(sale * 1.25f, value * 1.1f, bought);
                                int quoted = GoodsOffers.Quote(f, thing).price;
                                Expect(Mathf.Abs(quoted - expected) <= 2.51f && quoted % 5 == 0, $"offers: without market prices {count} {thing.defName} are bought for {quoted}, expected the nearest 5 to {expected}");
                            }
                        }
            }
            finally
            {
                (r.Life.fame, r.Life.fairUntilTicks, LivingWorldMod.Settings.marketPrices) = (fame, fair, market);
            }
            return true;
        }

        private static void ExpectRequestFilters(SellRig r, Figure f, ThingDef def)
        {
            string answer = "LW_Offer_AnswerFirst".Translate(f.name.Named("NAME")).Resolve();
            void Filter(bool delivery, ThingDef thing, int figureId, int disappearAtTick, bool blocked, string label)
            {
                var letter = (ChoiceLetter_Commission)LetterMaker.MakeLetter(LWLetterDefOf.LW_Commission);
                letter.delivery = delivery;
                letter.thing = thing;
                letter.figureId = figureId;
                letter.disappearAtTick = disappearAtTick;
                Find.LetterStack.LettersListForReading.Add(letter);
                try
                {
                    string actual = GoodsOffers.WhyNotOffer(f, r.Map);
                    Expect(blocked ? SameText(actual, answer) : actual == null,
                        $"offers: {label} produced '{actual ?? "null"}' instead of {(blocked ? answer : "no refusal")}");
                }
                finally
                {
                    Find.LetterStack.LettersListForReading.Remove(letter);
                }
            }
            Filter(false, def, f.id, -1, true, "a live request");
            Filter(false, def, f.id, Find.TickManager.TicksGame + 1000, true, "an unexpired request");
            Filter(true, def, f.id, -1, false, "a delivery letter");
            Filter(false, null, f.id, -1, false, "a request without goods");
            Filter(false, def, f.id, Find.TickManager.TicksGame, false, "an expired request");
            Filter(false, def, int.MinValue, -1, false, "another merchant's request");
        }

        /// <summary>O18: while the town's own request waits for an answer no offer is taken, by the command, the menu or an old confirmation; once it is answered, one is.</summary>
        private static bool OfferAfterRequest(SellRig r)
        {
            Figure f = Visitor(r);
            if (f == null) return false;
            Visit(f, r.Home, r.Map);
            ChoiceLetter_Commission request = Letters(f, delivery: false).FirstOrDefault();
            if (request == null) return false;
            ThingDef def = ThingDefOf.WoodLog;
            string why = "LW_Offer_AnswerFirst".Translate(f.name.Named("NAME")).Resolve();
            ExpectText(why, "the reason while a request is open", f.name);
            Command_Action command = GoodsOffers.Command(f.pawn);
            Expect(command is { Disabled: true } && SameText(command.disabledReason, why), $"offers: with the town's request open the command is {(command == null ? "missing" : command.Disabled ? "disabled: " + command.disabledReason : "enabled")}");
            List<FloatMenuOption> options = GoodsOffers.MenuOptions(f, r.Map);
            Expect(options.Count == 1 && options[0].action == null && SameText(options[0].Label, why), $"offers: with the town's request open the menu has {options.Count} lines, the first '{options.FirstOrDefault()?.Label}'");
            Books before = BooksOf(r, f, def);
            using (var scope = new MessageScope())
            {
                Expect(!GoodsOffers.Place(f.id, def, GoodsOffers.Quote(f, def).price, r.Map) && BooksOf(r, f, def).Equals(before), "offers: an offer was agreed while the town's request was open");
                ExpectRefusal(scope, why, "offers: request open");
            }
            Find.LetterStack.RemoveLetter(request);
            ExpectRequestFilters(r, f, def);
            Expect(GoodsOffers.Command(f.pawn) is { Disabled: false }, "offers: the command stays disabled after the town's request was answered");
            bool placed = Promise(r, f, def, "after the request") > 0;
            Tidy(r, f);
            return placed;
        }

        private static Map sentTo;
        private static int sends;

        /// <summary>Stands in for <see cref="Neighbours.Send"/>: nobody sets out, the colony they were sent to is noted.</summary>
        private static bool RecordSend(Map home, ref Neighbours.SendResult __result)
        {
            sends++;
            sentTo = home;
            __result = Neighbours.SendResult.Sent;
            return false;
        }

        /// <summary>Runs the body with a second colony on the surface (a bare map), listed after the first; false when no tile near the first is free.</summary>
        private static bool WithSecondColony(SellRig r, Func<Map, bool> body) => WithSecondColony(r.Map, body);

        internal static bool WithSecondColony(Map first, Func<Map, bool> body)
        {
            var tiles = new List<PlanetTile> { first.Tile };
            PlanetTile free = PlanetTile.Invalid;
            for (int i = 0; i < tiles.Count && i < 20 && !free.Valid; i++)
            {
                var near = new List<PlanetTile>();
                first.Tile.Layer.GetTileNeighbors(tiles[i], near);
                foreach (PlanetTile t in near)
                {
                    if (tiles.Contains(t)) continue;
                    tiles.Add(t);
                    if (!free.Valid && !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t)) free = t;
                }
            }
            if (!free.Valid) return false;
            var parent = (Settlement)WorldObjectMaker.MakeWorldObject(free.LayerDef.SettlementWorldObjectDef);
            parent.Tile = free;
            parent.SetFaction(Faction.OfPlayer);
            parent.Name = "Second colony";
            Find.WorldObjects.Add(parent);
            try
            {
                Map second = MapGenerator.GenerateMap(new IntVec3(80, 1, 80), parent, new MapGeneratorDef { genSteps = new List<GenStepDef>() }, extraInitBeforeContentGen: m =>
                {
                    foreach (IntVec3 cell in m.AllCells) m.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
                });
                LongEventDrain.Drain("commissions"); // the burst has no frames; pump what the map queued
                return body(second);
            }
            finally
            {
                if (parent.HasMap) Current.Game.DeinitAndRemoveMap(parent.Map, notifyPlayer: false);
                if (parent.Spawned) parent.Destroy();
            }
        }

        /// <summary>An open deal of the visitor: one the colony offered (<paramref name="own"/>), or one the town asked for, half its size.</summary>
        private static bool OpenDeal(SellRig r, Figure f, ThingDef def, bool own, string label)
        {
            if (own) return Promise(r, f, def, label) > 0;
            Commissions.Open(f, def, GoodsOffers.Goods().First(g => g.thing == def).count / GoodsOffers.Bundles, 50);
            Expect(!GoodsOffers.IsOwn(f), $"offers: {label}: a town's order reads as an offer of the colony's");
            return true;
        }

        /// <summary>
        /// O19, O20: the goods are ready at the second colony only. A due visit to the first ends nothing, the merchant is sent to the second (to the first when no colony has
        /// the goods), a lapse costs no fame, and a delivery letter answered after the merchant left takes nothing.
        /// </summary>
        private static bool OfferSecondColony(SellRig r, bool own)
        {
            string label = own ? "second colony, own offer" : "second colony, town order";
            Figure f = Visitor(r);
            (ThingDef def, int size) = GoodsOffers.Goods().FirstOrDefault(g => CountOnMap(r.Map, g.thing) < g.count / GoodsOffers.Bundles);
            if (f == null || def == null || size <= 0) return false;
            return WithSecondColony(r, second =>
            {
                if (!OpenDeal(r, f, def, own, label)) return false;
                int count = f.commissionCount, now = Find.TickManager.TicksGame;
                StockOn(second, def, count);
                Expect(Neighbourhood.Home == r.Map && Commissions.ColonyWith(def, count) == second, $"offers: {label}: the goods are not found at the second colony");
                ComeAgain(r, f);
                f.commissionDue = now - 1;
                r.Life.fame = 0f;
                Books before = BooksOf(r, f, def);
                using (var scope = new MessageScope())
                {
                    Visit(f, r.Home, r.Map);
                    List<Message> seen = scope.Seen;
                    Expect(BooksOf(r, f, def).Equals(before) && r.Life.fame == 0f, $"offers: {label}: a due visit to the first colony changed the books {before} -> {BooksOf(r, f, def)}, fame {r.Life.fame}");
                    Expect(SaidOnce(seen, MessageTypeDefOf.NeutralEvent), $"offers: {label}: the visit to the first colony said {Describe(seen)}");
                    ExpectText(Whole(seen), "the visit to the wrong colony", count.ToString(), second.Parent.Label);
                }
                LeaveMap(f.pawn);
                if (!f.Available) return false;
                var rig = new Harmony("lw.test.offers.send");
                try
                {
                    rig.Patch(AccessTools.Method(typeof(Neighbours), nameof(Neighbours.Send)), prefix: new HarmonyMethod(typeof(CommissionChecks), nameof(RecordSend)));
                    foreach (Map expected in new[] { second, r.Map })
                    {
                        if (expected == r.Map) RemoveUnits(second, def, count);
                        (sentTo, sends) = (null, 0);
                        f.commissionSummoned = now - GenDate.TicksPerDay * 6;
                        Commissions.DailyCheck(r.Comp);
                        Expect(sends == 1 && sentTo == expected, $"offers: {label}: with the goods {(expected == second ? "at the second colony" : "nowhere")} the merchant was sent {sends} times, to {sentTo?.Parent?.Label ?? "nobody"}");
                    }
                }
                finally
                {
                    rig.UnpatchAll(rig.Id);
                    sentTo = null;
                }
                StockOn(second, def, count);
                f.commissionDue = now - GenDate.TicksPerDay * (Commissions.DueDays + 1);
                Commissions.DailyCheck(r.Comp);
                Expect(f.commissionDef == null && r.Fs.treasury == Rich && r.Life.fame == 0f, $"offers: {label}: the lapse left the treasury at {r.Fs.treasury} of {Rich}, fame {r.Life.fame}, open {f.commissionDef != null}");
                // The merchant asked at the second colony and has left; the letter is answered afterwards.
                Commissions.Open(f, def, count, 50);
                Visit(f, r.Home, second);
                ChoiceLetter_Commission letter = Letters(f, delivery: true).FirstOrDefault();
                Expect(letter != null && Commissions.Accept(letter) && f.commissionDef == def && CountOnMap(second, def) == count && Demands.ColonySilver(second) == 0,
                    $"offers: {label}: the letter answered late left {CountOnMap(second, def)} of {count} goods and {Demands.ColonySilver(second)} silver at the second colony, order {f.commissionDef?.defName ?? "none"}");
                if (letter != null) While(f, second, () => Commissions.Accept(letter));
                Expect(f.commissionDef == null && CountOnMap(second, def) == 0 && Demands.ColonySilver(second) == 50,
                    $"offers: {label}: with the merchant at the second colony the letter left {CountOnMap(second, def)} goods and {Demands.ColonySilver(second)} silver there");
                Tidy(r, f);
                return true;
            });
        }

        /// <summary>O21, O22: rotten goods on the colony map are not counted and not taken; fresh ones are.</summary>
        private static bool OfferRotten(SellRig r, bool own)
        {
            string label = own ? "rotten, own offer" : "rotten, town order";
            Figure f = Visitor(r);
            ThingDef def = GoodsOffers.Goods().FirstOrDefault(g => g.thing.HasComp<CompRottable>() && CountOnMap(r.Map, g.thing) == 0).thing;
            if (f == null || def == null || !OpenDeal(r, f, def, own, label)) return false;
            int count = f.commissionCount;
            var known = new HashSet<Thing>(r.Map.listerThings.ThingsOfDef(def));
            StockOn(r.Map, def, count);
            List<Thing> rotten = r.Map.listerThings.ThingsOfDef(def).Where(t => !known.Contains(t)).ToList();
            try
            {
                Expect(CountOnMap(r.Map, def) == count, $"offers: {label}: {CountOnMap(r.Map, def)} of {count} fresh {def.defName} are counted");
                foreach (Thing t in rotten)
                {
                    CompRottable rot = t.TryGetComp<CompRottable>();
                    rot.RotProgress = rot.PropsRot.TicksToRotStart + 100f;
                }
                Expect(CountOnMap(r.Map, def) == 0, $"offers: {label}: {CountOnMap(r.Map, def)} rotten {def.defName} are counted");
                ComeAgain(r, f);
                Books before = BooksOf(r, f, def);
                using (var scope = new MessageScope())
                {
                    Expect(!Commissions.SellOrder(f.id, f.commissionId) && BooksOf(r, f, def).Equals(before) && rotten.All(t => t.Spawned), $"offers: {label}: rotten {def.defName} were sold");
                    ExpectRefusal(scope, ShortText(r.Map, def, count), "offers: " + label);
                }
            }
            finally
            {
                foreach (Thing t in rotten)
                    if (!t.Destroyed) t.Destroy();
            }
            StockOn(r.Map, def, count);
            Expect(Commissions.SellOrder(f.id, f.commissionId) && CountOnMap(r.Map, def) == 0, $"offers: {label}: fresh {def.defName} were refused");
            Tidy(r, f, def, count);
            return true;
        }

        // ---- O16: a deal open across the save ----

        /// <summary>Set up after the sweep, like H8: the merchant is back on the roster, at home, and nothing summons them while the plan runs.</summary>
        private static void OfferAcrossSave(LivingWorldComponent comp, Map map, List<FactionState> factions)
        {
            ownOrder = -1;
            if (factions.Count == 0) return;
            TownFixture t = MakeTown(factions[0]);
            float treasury0 = t.fs.treasury;
            bool economy = LivingWorldMod.Settings.simulateEconomy;
            var r = new SellRig { Comp = comp, Map = map, Fs = t.fs, Home = t.town, Life = t.life };
            List<Figure> saved = comp.figures;
            Figure f = null;
            OfferCase("O16 across the save", () =>
            {
                LivingWorldMod.Settings.simulateEconomy = true;
                comp.figures = new List<Figure>();
                Figure g = Visitor(r);
                if (g == null || Promise(r, g, ThingDefOf.WoodLog, "across the save") <= 0) return false;
                f = g;
                return true;
            });
            comp.figures = saved;
            LivingWorldMod.Settings.simulateEconomy = economy;
            foreach (Pawn p in r.Spawned) LeaveMap(p);
            if (f != null)
            {
                f.commissionDue = int.MaxValue / 2;
                made.Remove(f);
                saved.Add(f);
                ownOrder = f.commissionId;
                ownFaction = f.factionId;
            }
            Figures.ResetCache();
            t.unrelax();
            t.fs.treasury = treasury0;
        }

        /// <summary>By the order: a merchant who retired has handed it to their heir.</summary>
        private static Figure OwnOrder() => LivingWorldComponent.Instance.figures.FirstOrDefault(f => f.commissionDef != null && f.commissionId == ownOrder);

        private static void OfferSnapshot()
        {
            if (ownOrder < 0) return;
            Figure f = OwnOrder();
            if (f == null)
            {
                Log.Message("[LivingWorld:test] commissions: the offer left open for the save is gone already (skipped)");
                ownOrder = -1;
                return;
            }
            (ownFigure, ownThing, ownCount, ownPrice, ownDue, ownVisit) = (f.id, f.commissionDef, f.commissionCount, f.commissionPrice, f.commissionDue, f.lastColonyVisitAbs);
        }

        private static void OfferAfterReload()
        {
            if (ownOrder < 0) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Figure f = OwnOrder();
            FactionState fs = comp.ExistingStateFor(comp.FactionById(ownFaction));
            if (f == null || fs == null)
            {
                problems.Add("commissions: offers: the open offer or its faction was lost across the save");
                return;
            }
            Expect(f.id == ownFigure && f.commissionDef == ownThing && f.commissionCount == ownCount && f.commissionPrice == ownPrice && f.commissionDue == ownDue && f.lastColonyVisitAbs == ownVisit && GoodsOffers.IsOwn(f),
                $"offers: across the save the deal became {f.commissionCount} {f.commissionDef?.defName} for {f.commissionPrice} (due {f.commissionDue}, last visit {f.lastColonyVisitAbs}, own {GoodsOffers.IsOwn(f)}), was {ownCount} {ownThing?.defName} for {ownPrice} (due {ownDue}, last visit {ownVisit})");
            CompSettlementLife life = (LivingWorldComponent.WorldObjectById(f.homeId) as Settlement)?.GetComponent<CompSettlementLife>();
            float treasury = fs.treasury, fame = life?.fame ?? 0f;
            f.commissionDue = Find.TickManager.TicksGame - GenDate.TicksPerDay * (Commissions.DueDays + 1);
            Commissions.DailyCheck(comp);
            Expect(f.commissionDef == null && Mathf.Approximately(fs.treasury, treasury + ownPrice), $"offers: the deal that lapsed after the reload gave back {fs.treasury - treasury} of {ownPrice} (open {f.commissionDef != null})");
            Commissions.End(f);
            Expect(Mathf.Approximately(fs.treasury, treasury + ownPrice), $"offers: the deal that lapsed after the reload was refunded again ({fs.treasury - treasury} of {ownPrice})");
            comp.figures.Remove(f);
            Figures.ResetCache();
            fs.treasury = treasury;
            if (life != null) life.fame = fame;
        }
    }
}
