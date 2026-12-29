using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What the merchant would take of one good, and for how much.</summary>
    internal struct GoodsQuote
    {
        public ThingDef thing;
        public int count, price;
        /// <summary>Resolved; null = they agree.</summary>
        public string refusal;
        public bool Ok => refusal == null;
    }

    /// <summary>
    /// "We could make you some cloth": while a known merchant stands on the colony map the player can offer them goods the colony will make. The merchant agrees
    /// on a price near the ordinary sale price and buys the goods on a later visit, or from a caravan at their town. The deal is an ordinary commission from then on
    /// (<see cref="Commissions.Open"/>): the same reserve, the same routes, the same ends, no save key of its own.
    /// Which kind an open order is follows from its size: the colony offers <see cref="Bundles"/> bundles of a good, the town orders one (<see cref="IsOwn"/>).
    /// A wrong answer there could only change the fame and the wait for the next visit, never the silver.
    /// </summary>
    internal static class GoodsOffers
    {
        // ---- The terms, all in one place ----

        /// <summary>On top of the ordinary sale price at the town (<see cref="VanillaSell"/> of the market value, times the town's own factor), and the most it may reach of the market value.</summary>
        public const float Premium = 1.25f, MarketCap = 1.1f, VanillaSell = 0.6f;
        /// <summary>
        /// What the best negotiator of the game pays of a buy price: 39.5 % off (the most the stat gives) and 2 % at a settlement. No offer pays more than that but for the
        /// rounding (2.5 silver at most), so goods bought from the town cannot be offered back to it at a gain worth a visit. A constant, not the stat's own maximum: a mod that
        /// raises it must not bring the price down to nothing.
        /// </summary>
        public const float BestBuyer = 1f - 0.395f - 0.02f;
        /// <summary>The most one offer may take of the faction's treasury.</summary>
        public const float TreasuryShare = 0.2f;
        /// <summary>Bundles of a good (<see cref="CommodityDef.commissionGoods"/>) in one offer. Not 1: a town's own order is one bundle.</summary>
        public const int Bundles = 2;
        /// <summary>Fame for each silver of a kept offer, and the most one gives (a town's own order gives <see cref="Commissions.DeliveryFame"/>). A missed one costs what a missed order does.</summary>
        public const float FamePerSilver = 0.0002f, FameCap = 0.1f;

        /// <summary>Whether a merchant takes the good at all: one their market knows, never silver, and nothing with a quality or a material (so a poor or a worn piece cannot be passed off).</summary>
        internal static bool Offerable(ThingDef thing) =>
            thing != null && thing != ThingDefOf.Silver && Commodities.Of(thing) != null && !thing.MadeFromStuff && !thing.HasComp<CompQuality>() && WtlCompat.AllowsWorld(thing);

        // ---- The goods and the price ----

        internal static IEnumerable<(ThingDef thing, int count)> Goods()
        {
            foreach (CommodityDef c in Commodities.All)
            {
                if (c.commissionGoods.NullOrEmpty()) continue;
                foreach (CommissionGood g in c.commissionGoods)
                    if (g.count > 0 && Offerable(g.thing)) yield return (g.thing, g.count * Bundles);
            }
        }

        private static string Say(string key, params NamedArgument[] args) => key.Translate(args).Resolve();

        /// <summary>What the merchant would pay for this good, or why not. Pure: reads, never writes, never draws.</summary>
        internal static GoodsQuote Quote(Figure f, ThingDef thing)
        {
            var q = new GoodsQuote { thing = thing };
            foreach ((ThingDef good, int count) in Goods())
                if (good == thing) q.count = count;
            NamedArgument name = f.name.Named("NAME");
            if (q.count <= 0)
            {
                q.refusal = Say("LW_Offer_NotWanted", name);
                return q;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            CompSettlementLife life = Commissions.IssuerTown(f.homeId, comp.FactionById(f.factionId))?.GetComponent<CompSettlementLife>();
            if (life == null || Commissions.PayerOf(f) is not FactionState payer)
            {
                q.refusal = Say("LW_Offer_CannotTalk", name);
                return q;
            }
            q.refusal = GreyOutbreak.BanReason(life, thing, TradeAction.PlayerSells);
            if (!q.Ok) return q;
            NamedArgument home = life.Settlement.Label.Named("HOME");
            // The targets are rebuilt at the first tick after a load: until then every good reads as scarce as any other.
            if (life.consumptionPerCapita == null)
            {
                q.refusal = Say("LW_Purchase_NotReady", home);
                return q;
            }
            float market = thing.BaseMarketValue * q.count, loss = Find.Storyteller.difficulty.tradePriceFactorLoss;
            float units = Handover.Units(thing, q.count, out CommodityDef c);
            float sale = market * VanillaSell * thing.GetStatValueAbstract(StatDefOf.SellPriceFactor) * (1f - loss) * MarketTrade.PlayerFactorAt(life, c, playerBuys: false);
            // As if the goods were still in the town's stores: buying them there first made them scarcer, and the quote higher.
            float bought = market * PurchaseOrders.VanillaBuyMarkup * (1f + loss) * MarketTrade.BuyFactorBefore(life, c, units) * BestBuyer;
            q.price = Commissions.RoundPrice(Mathf.Min(sale * Premium, market * MarketCap, bought));
            if (q.price <= 0 || q.price > payer.treasury * TreasuryShare)
                q.refusal = Say("LW_Offer_CannotPay", q.count.Named("COUNT"), Commissions.Goods(thing, q.count), home);
            return q;
        }

        // ---- Placing ----

        /// <summary>The part is on and the goods have a market (the same two parts an order from a town needs).</summary>
        private static bool Active => Commissions.SellingOn(LivingWorldComponent.Instance) && LivingWorldMod.Settings.simulateEconomy;

        /// <summary>The merchant stands on this colony map, can deal, and is the one their town will send again.</summary>
        private static bool MayOffer(Figure f, Map map) => map != null && Commissions.SellingMap(f) == map && PurchaseOrders.MayTalk(f, map);

        /// <summary>Why this merchant cannot be offered goods now (resolved text), or null.</summary>
        internal static string WhyNotOffer(Figure f, Map map)
        {
            if (!Active) return Say("LW_Commission_SellNowOff");
            NamedArgument name = (f?.name ?? "?").Named("NAME");
            if (!MayOffer(f, map)) return Say("LW_Offer_CannotTalk", name);
            // One deal for each merchant: a second one would lose the silver set aside for the first.
            if (f.commissionDef != null) return Say("LW_Commission_SellNowBusy", name);
            // Their town's own request pays more, and an offer agreed now would close it.
            return AsksForGoods(f) ? Say("LW_Offer_AnswerFirst", name) : null;
        }

        /// <summary>A request of this merchant's town still waits for the player's answer.</summary>
        private static bool AsksForGoods(Figure f)
        {
            foreach (Letter letter in Find.LetterStack.LettersListForReading)
                if (letter is ChoiceLetter_Commission { delivery: false, thing: not null, TimeoutPassed: false } request && request.figureId == f.id) return true;
            return false;
        }

        /// <summary>One option per good (the price, or why not); a price opens a confirmation.</summary>
        internal static List<FloatMenuOption> MenuOptions(Figure f, Map map)
        {
            var options = new List<FloatMenuOption>();
            if (WhyNotOffer(f, map) is string why)
            {
                options.Add(new FloatMenuOption(why, null));
                return options;
            }
            // The callbacks hold values, never the figure: they run later, when the merchant may have another deal.
            int figureId = f.id;
            foreach ((ThingDef thing, int count) in Goods())
            {
                GoodsQuote q = Quote(f, thing);
                if (!q.Ok)
                {
                    options.Add(new FloatMenuOption(q.refusal, null));
                    continue;
                }
                int price = q.price;
                NamedArgument units = count.Named("COUNT"), goods = Commissions.Goods(thing, count), silver = price.Named("SILVER");
                int now = Find.TickManager.TicksGame;
                OrderView view = OrderView.From(f, now, thing, count, price, OrderView.TermsKind.GoodsOffer);
                string confirm = "LW_Order_GoodsOfferStory".Translate(f.name.Named("NAME"), (f.homeName ?? "?").Named("HOME")).Resolve()
                    + "\n\n" + view.Terms();
                options.Add(new FloatMenuOption(Say("LW_Offer_Option", units, goods, silver),
                    () => Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(confirm, () => Place(figureId, thing, price, map)))));
            }
            return options;
        }

        /// <summary>Everything is checked again (the confirmation may be old, or answered twice); then the price is set aside and the order is open. False, with the reason said, changes nothing.</summary>
        internal static bool Place(int figureId, ThingDef thing, int quotedPrice, Map map)
        {
            Figure f = Figures.ById(figureId);
            if (WhyNotOffer(f, map) is string why) return Commissions.Refused(why);
            GoodsQuote q = Quote(f, thing);
            if (!q.Ok) return Commissions.Refused(q.refusal);
            if (q.price != quotedPrice) return Commissions.Refused(Say("LW_Purchase_Stale"));
            Commissions.Open(f, thing, q.count, q.price);
            MessageLines.Send(Say("LW_Offer_Placed", f.name.Named("NAME"), q.count.Named("COUNT"), Commissions.Goods(thing, q.count), q.price.Named("SILVER"),
                Commissions.DueDays.Named("DAYS"), Commissions.TakenRoutes(f).Named("ROUTES")), f.pawn, MessageTypeDefOf.PositiveEvent, historical: false);
            return true;
        }

        // ---- What an open order is ----

        /// <summary>The open order is one the colony offered (not one the town asked for): a good the colony can offer, in the size of an offer.</summary>
        internal static bool IsOwn(Figure f)
        {
            if (f?.commissionDef == null) return false;
            foreach ((ThingDef thing, int count) in Goods())
                if (thing == f.commissionDef && count == f.commissionCount) return true;
            return false;
        }

        /// <summary>
        /// The merchant is still on the visit on which the offer was made: they have not been home, and take nothing yet. An unknown arrival counts as this visit;
        /// the merchant's next arrival asks for the goods by letter, whatever is known of it.
        /// </summary>
        internal static bool SameVisit(Figure f)
        {
            if (!IsOwn(f) || f.pawn is not { Spawned: true, Map.IsPlayerHome: true }) return false;
            long age = Find.TickManager.TicksGame - ((long)f.commissionDue - GenDate.TicksPerDay * Commissions.DueDays);
            return SimClock.TicksAbs - age >= f.lastColonyVisitAbs;
        }

        /// <summary>Why the goods of an offer cannot change hands yet (resolved text), or null.</summary>
        internal static string WhyNotYet(Figure f) =>
            SameVisit(f) ? Say("LW_Offer_NextVisit", f.name.Named("NAME"), (f.homeName ?? "?").Named("HOME")) : null;

        /// <summary>The fame a filled order brings (asked before the order is cleared). An offer needs a visit of its own to be made, so it pays fame at most once a visit.</summary>
        internal static float FameFor(Figure f, int price) => IsOwn(f) ? Mathf.Min(FameCap, price * FamePerSilver) : Commissions.DeliveryFame;

        // ---- The command ----

        /// <summary>The offer in the orders menu of a merchant standing on the colony map (disabled while an order with them is open); null for anyone else.</summary>
        internal static Command_Action Command(Pawn p)
        {
            if (!Active || p?.Map is not { IsPlayerHome: true } map || Figures.Of(p) is not Figure f || !MayOffer(f, map)) return null;
            var command = new Command_Action
            {
                defaultLabel = Say("LW_Offer_Gizmo"),
                defaultDesc = Say("LW_Offer_GizmoDesc", f.name.Named("NAME"), (f.homeName ?? "?").Named("HOME")),
                icon = LWIcons.SellNow,
                groupable = false,
                action = () => Find.WindowStack.Add(new FloatMenu(MenuOptions(f, map))),
            };
            if (WhyNotOffer(f, map) is string why) command.Disable(why);
            return command;
        }

        internal static Command_Action CommandSafe(Pawn p)
        {
            try
            {
                return Command(p);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("offer command: " + e, 0x4c57b005);
                return null;
            }
        }
    }
}
