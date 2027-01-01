using System;
using System.Globalization;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public enum OrderDirection : byte { Sell, Buy, Supply }

    /// <summary>A derived order row: five facts, its direction, urgency and click target; never saved.</summary>
    public struct OrderView
    {
        public enum TermsKind : byte { CommissionOffer, CommissionDelivery, GoodsOffer, PurchasePlace, PurchaseDelivery, Handover, Aid }

        public OrderDirection direction;
        public NamedArgument whatFact, whoFact, silverFact, whenFact, howFact, extraFact;
        public NamedArgument personFact, homeFact, amountFact, dateFact;
        public TermsKind termsKind;
        private NamedArgument pawnFact;
        public bool hasExtra, pricingOff, renewed;
        private bool aidClosed;
        public int now, dueTick, lapseTick, acceptanceTicks;
        public bool urgent;
        public GlobalTargetInfo target;
        internal TradeMatterKey? tradeKey;

        public static OrderView From(Figure f, int now, bool includeStock = true) =>
            FromFigure(f, now, f.commissionDef, f.commissionCount, f.commissionPrice, TermsKind.CommissionDelivery, f.commissionDue, includeStock);

        public static OrderView From(Figure f, int now, ThingDef thing, int count, int price,
            TermsKind kind = TermsKind.CommissionOffer) =>
            FromFigure(f, now, thing, count, price, kind, now + Commissions.DueDays * GenDate.TicksPerDay);

        private static OrderView FromFigure(Figure f, int now, ThingDef thing, int count, int price, TermsKind kind, int due, bool includeStock = true)
        {
            Settlement town = LivingWorldComponent.WorldObjectById(f.homeId) as Settlement;
            string home = town?.Label ?? f.homeName ?? "?";
            var view = new OrderView
            {
                direction = OrderDirection.Sell,
                termsKind = kind,
                whatFact = Fact("LW_Order_Goods", "WHAT", count.Named("COUNT"), Commissions.Goods(thing, count)),
                whoFact = Fact("LW_Order_PersonHome", "WHO", (f.name ?? "?").Named("NAME"), home.Named("HOME")),
                silverFact = Fact("LW_Order_FixedPrice", "SILVER", price.Named("PRICE")),
                personFact = (f.name ?? "?").Named("NAME"),
                homeFact = home.Named("HOME"),
                pawnFact = f.pawn.Named("PAWN"),
                amountFact = price.Named("PRICE"),
                now = now,
                dueTick = due,
                lapseTick = due + Commissions.DueDays * GenDate.TicksPerDay,
                acceptanceTicks = GenDate.TicksPerDay
            };
            Map map = includeStock ? Commissions.CollectionMap(f, thing, count) : null;
            if (map?.Parent is { } source)
            {
                view.extraFact = Fact("LW_Order_OnHand", "EXTRA", Mathf.Min(Commissions.CountOn(map, thing, count), count).Named("COUNT"),
                    count.Named("TOTAL"), source.Label.Named("MAP"));
                view.hasExtra = true;
            }
            int tick;
            string timing;
            if (now < due)
            {
                tick = due;
                timing = Say("LW_Order_SellBy", OpenMatters.Left(tick - now).Named("DUE"),
                    OpenMatters.Left(view.lapseTick - now).Named("LAPSE"));
            }
            else
            {
                tick = view.lapseTick;
                timing = now > view.lapseTick
                    ? "LW_Matter_Overdue".Translate().Resolve()
                    : "LW_Matter_Lapses".Translate(OpenMatters.Left(view.lapseTick - now)).Resolve();
            }
            view.dueTick = tick;
            view.whenFact = timing.StripTags().Named("WHEN");
            view.howFact = RouteText(OpenMatters.RouteFor(f, town, thing), town).Named("HOW");
            view.urgent = Urgent(tick, now, now > view.lapseTick);
            view.target = Target(f.pawn, f.homeId);
            view.tradeKey = OpenMatters.TradeKey(town, Commodities.Of(thing));
            return view;
        }

        public static OrderView From(PurchaseOrder o, int now) =>
            FromPurchase(Figures.ById(o.figureId), o.townId, o.merchantName, o.townName, o.commodity, o.thing,
                o.count, o.price, o.expiresTick, now, TermsKind.PurchaseDelivery);

        public static OrderView From(PurchaseQuote q, Figure f, Settlement town, int now) =>
            FromPurchase(f, town?.ID ?? -1, f.name, f.homeName, q.commodity, q.thing, q.count, q.price,
                now + PurchaseOrders.Days * GenDate.TicksPerDay, now, TermsKind.PurchasePlace);

        private static OrderView FromPurchase(Figure merchant, int townId, string person, string homeSnapshot,
            CommodityDef commodity, ThingDef thing, int count, int price, int expires, int now, TermsKind kind)
        {
            Settlement town = LivingWorldComponent.WorldObjectById(townId) as Settlement;
            string home = town?.Label ?? homeSnapshot ?? "?";
            return new OrderView
            {
                direction = OrderDirection.Buy,
                termsKind = kind,
                whatFact = Fact("LW_Order_Goods", "WHAT", count.Named("COUNT"), Commissions.Goods(thing, count)),
                whoFact = Fact("LW_Order_PersonHome", "WHO", (person ?? "?").Named("NAME"), home.Named("HOME")),
                silverFact = Fact("LW_Order_FixedPrice", "SILVER", price.Named("PRICE")),
                personFact = (person ?? "?").Named("NAME"),
                homeFact = home.Named("HOME"),
                amountFact = price.Named("PRICE"),
                whenFact = Fact("LW_Order_PurchaseWhen", "WHEN", OpenMatters.Left(expires - now).Named("TIME")),
                howFact = Fact("LW_Order_PurchaseHow", "HOW"),
                now = now,
                dueTick = expires,
                lapseTick = expires,
                urgent = Urgent(expires, now),
                target = Target(merchant?.pawn, townId),
                tradeKey = OpenMatters.TradeKey(town, commodity)
            };
        }

        public static OrderView From(AidRequest r, int now)
        {
            Settlement town = LivingWorldComponent.WorldObjectById(r.settlementId) as Settlement;
            string separator = "LW_Notices_NumberDecimalSeparator".Translate().Resolve();
            var numbers = new NumberFormatInfo { NumberDecimalSeparator = separator.NullOrEmpty() ? "." : separator };
            float remaining = Mathf.Max(0f, r.wanted - r.delivered);
            string amount = remaining > 0f && remaining < 0.01f
                ? "LW_Notices_AidSmallValue".Translate(0.01f.ToString("F2", numbers)).Resolve()
                : remaining.ToString("0.##", numbers);
            bool pricing = LivingWorldMod.Settings.marketPrices;
            bool closed = Sides.ShutTo(town?.Faction);
            string home = town?.Label ?? r.settlementName ?? "?";
            long deadlineAbs = (long)GenTicks.TicksAbs + r.deadlineTicks - now;
            string date = GenDate.DateFullStringAt(deadlineAbs,
                town == null ? Vector2.zero : Find.WorldGrid.LongLatOf(town.Tile));
            var view = new OrderView
            {
                direction = OrderDirection.Supply,
                termsKind = TermsKind.Aid,
                whatFact = (r.commodity?.label ?? "?").Named("WHAT"),
                whoFact = home.Named("WHO"),
                silverFact = Fact("LW_Order_AidAmount", "SILVER", amount.Named("AMOUNT")),
                personFact = home.Named("NAME"),
                homeFact = home.Named("HOME"),
                amountFact = amount.Named("AMOUNT"),
                dateFact = date.Named("DATE"),
                whenFact = OpenMatters.LeftLine(r.deadlineTicks, now).StripTags().Named("WHEN"),
                howFact = pricing
                    ? Fact(closed ? "LW_Order_AidClosed" : "LW_Order_AidHow", "HOW", AidRequests.FilledGoodwill.Named("GOODWILL"))
                    : "LW_Notices2_MattersAidPricesOff".Translate("LW_Settings_Markets".Translate()).Resolve().Named("HOW"),
                pricingOff = !pricing,
                aidClosed = closed,
                renewed = r.renewed,
                now = now,
                dueTick = r.deadlineTicks,
                lapseTick = r.deadlineTicks,
                urgent = Urgent(r.deadlineTicks, now, r.deadlineTicks < now),
                target = OpenMatters.TownTarget(r.settlementId),
                tradeKey = OpenMatters.TradeKey(town, r.commodity)
            };
            return view;
        }

        // Keep the game's normal Enter, Escape and Go back actions.
        internal static Dialog_MessageBox Confirmation(string text, Action confirm, string button)
        {
            var dialog = Dialog_MessageBox.CreateConfirmation(text, confirm);
            if (button != null) dialog.buttonAText = button;
            return dialog;
        }

        /// <summary>Decision text only. Open matters keeps the live stock, routes and lapse time.</summary>
        public string Terms() => termsKind switch
        {
            TermsKind.CommissionOffer => Say("LW_Order_CommissionOfferStory", pawnFact, whatFact, amountFact, homeFact,
                acceptanceTicks.ToStringTicksToPeriod(allowSeconds: false).Named("WINDOW"), Commissions.DueDays.Named("DAYS")),
            TermsKind.CommissionDelivery => Say("LW_Order_CommissionDeliveryStory", pawnFact, whatFact, amountFact, homeFact, CommissionDeliveryDue()),
            TermsKind.GoodsOffer => Say("LW_Order_GoodsOfferStory", whatFact, whoFact, amountFact, Commissions.DueDays.Named("DAYS")),
            TermsKind.Handover => Say("LW_Order_HandoverStory", whatFact, personFact, homeFact, amountFact, CommissionDeliveryDue()),
            TermsKind.PurchasePlace => Say("LW_Order_PurchasePlaceStory", whatFact, whoFact, amountFact, PurchaseOrders.Days.Named("DAYS")),
            TermsKind.PurchaseDelivery => Say("LW_Order_PurchaseDeliveryStory", personFact, whatFact, amountFact, homeFact, PurchaseDue()),
            TermsKind.Aid => (pricingOff
                ? Say("LW_Order_TermsAidFillOff", "LW_Settings_Markets".Translate().Named("SETTING"))
                : Say(aidClosed ? "LW_Order_TermsAidClosedFill" : "LW_Order_TermsAidFill", AidRequests.FilledGoodwill.Named("GOODWILL")))
                + "\n" + Say("LW_Order_TermsAidDue", dateFact),
            _ => throw new ArgumentOutOfRangeException()
        };

        private NamedArgument CommissionDeliveryDue()
        {
            int orderDue = lapseTick - Commissions.DueDays * GenDate.TicksPerDay;
            if (now < orderDue)
                return Fact("LW_Order_TermsCommissionDueBefore", "DUE", OpenMatters.Left(orderDue - now).Named("TIME"));
            if (now <= lapseTick)
                return Fact("LW_Order_TermsCommissionOverdue", "DUE", OpenMatters.Left(lapseTick - now).Named("TIME"));
            return Fact("LW_Order_TermsCommissionLapsePassed", "DUE");
        }

        private NamedArgument PurchaseDue() => now >= dueTick
            ? Fact("LW_Order_TermsPurchaseLapsed", "DUE")
            : Fact("LW_Order_TermsPurchaseDue", "DUE", OpenMatters.Left(dueTick - now).Named("TIME"));

        /// <summary>The normal-type row and the small time/fill row.</summary>
        public (string what, string due) Row()
        {
            string first = direction switch
            {
                OrderDirection.Sell when hasExtra => Say("LW_Order_SellOnHand", whatFact, whoFact, silverFact, extraFact),
                OrderDirection.Sell => Say("LW_Order_Sell", whatFact, whoFact, silverFact),
                OrderDirection.Buy => Say("LW_Order_Buy", whatFact, whoFact, silverFact),
                OrderDirection.Supply when (pricingOff || aidClosed) && renewed => Say("LW_Order_SupplyRenewedOff", whatFact, whoFact, silverFact),
                OrderDirection.Supply when pricingOff || aidClosed => Say("LW_Order_SupplyOff", whatFact, whoFact, silverFact),
                OrderDirection.Supply when renewed => Say("LW_Order_SupplyRenewed", whatFact, whoFact, silverFact),
                OrderDirection.Supply => Say("LW_Order_Supply", whatFact, whoFact, silverFact),
                _ => throw new ArgumentOutOfRangeException()
            };
            string second = direction switch
            {
                OrderDirection.Sell => Say("LW_Order_SellTiming", whenFact, howFact),
                OrderDirection.Buy => Say("LW_Order_BuyTiming", whenFact, howFact),
                OrderDirection.Supply => Say("LW_Order_SupplyTiming", whenFact, howFact),
                _ => throw new ArgumentOutOfRangeException()
            };
            return (first, second);
        }

        private static NamedArgument Fact(string key, string tag, params NamedArgument[] args) =>
            key.Translate(args).RawText.Named(tag); // Terms resolves the whole block: a fact resolved here too had its colours twice

        private static string Say(string key, params NamedArgument[] args) => key.Translate(args).Resolve();

        private static bool Urgent(int tick, int now, bool urgent = false) =>
            urgent || (tick >= 0 && tick - now < GenDate.TicksPerDay);

        private static GlobalTargetInfo Target(Pawn pawn, int townId)
        {
            if (pawn != null && pawn.Spawned) return new GlobalTargetInfo(pawn);
            return OpenMatters.TownTarget(townId);
        }

        private static string RouteText(OpenMatters.Collection route, Settlement town) => route switch
        {
            OpenMatters.Collection.Town => "LW_Notices2_MattersHandoverTown".Translate("LW_Handover_Label".Translate()).Resolve(),
            OpenMatters.Collection.Disabled => "LW_Notices_MattersFiguresOff".Translate("LW_Settings_Figures".Translate()).Resolve(),
            OpenMatters.Collection.Letter => "LW_Notices_MattersHandoverLetter".Translate().Resolve(),
            OpenMatters.Collection.AwaitReturn => "LW_Notices2_MattersHandoverReturn".Translate().Resolve(),
            OpenMatters.Collection.Shut => Sides.ShutReason(town),
            _ => "LW_Notices_MattersHandoverUnavailable".Translate().Resolve()
        };
    }
}
