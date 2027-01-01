using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// A recurring merchant orders goods from the colony for their home town: what the town is short of (its market),
    /// so many by their next visit, at a better price. When they return the colony hands the goods over (silver from
    /// the town's treasury, the shortage eases, the colony's name rises there) or disappoints them. If the order is due
    /// and the merchant has not come, their town sends them. A caravan of the colony standing at the merchant's town can hand the order over there
    /// instead (<see cref="DeliverAtTown"/>): the same price from the same reserve, the same fame, the same receipt for the town's stores.
    /// Whichever route settles an order first wins; every route matches the delivery letter to the order by its id (<see cref="Figure.commissionId"/>),
    /// so an old letter never settles or disappoints a newer order of the same goods.
    /// The colony can also offer a merchant goods itself (<see cref="GoodsOffers"/>); such a deal is an order like any other once it is open.
    /// The price is the faction's own silver: an order is only offered when the treasury can fund it, the price is set aside
    /// (taken from the treasury) when the colony accepts, paid out on delivery, and given back to the treasury when the order
    /// ends any other way (<see cref="End"/>). The figure's saved <c>commissionPrice</c> is the record of the silver set aside:
    /// nothing else is saved for it.
    /// Saves from before commission reserves exist have open orders that were never set aside; the save cannot tell them from
    /// new ones (no field says which kind it is), so they are treated alike: delivered, they pay the colony the price without the
    /// faction ever having been debited, and lapsed they credit the treasury with a price it never gave up — a one-time difference
    /// of at most the price of each order open at the update, never silver created twice.
    /// </summary>
    public static class Commissions
    {
        public const float PriceFactor = 1.6f;
        public const int DueDays = 20;
        /// <summary>What a town thinks better of the colony for filling an order it asked for (an offer of the colony's own: <see cref="GoodsOffers.FameFor"/>).</summary>
        internal const float DeliveryFame = 0.2f;
        public static int StatOffers, StatDelivered, StatUnfunded;
        /// <summary>Orders settled by a caravan at the merchant's town (also counted in <see cref="StatDelivered"/>).</summary>
        public static int StatDeliveredAtTown;
        /// <summary>Tests: offer on every visit.</summary>
        public static bool TestAlways;

        /// <summary>The one rounding of a fixed order price: to the nearest 5 silver, never below 5. Goods without a value have no price (0).</summary>
        internal static int RoundPrice(float silver) => silver > 0f ? Mathf.Max(5, Mathf.RoundToInt(silver / 5f) * 5) : 0;

        /// <summary>The merchant figure is on the colony map with their caravan: deliver an open order, or offer a new one.</summary>
        public static void Notify_MerchantOnMap(Figure f, Settlement home, Map map)
        {
            if (Testing.AutoTest.Active && f.commissionDef != null)
                LWLog.Message($"[commissions] {f.name} is on the map for {f.commissionCount} {f.commissionDef.defName}: order {(CanCollect(f) ? "stands" : "is moot")}, ban {BanReason(f, f.commissionDef) ?? "none"}, home {home?.ID ?? -1} of {f.homeId}, faction {(home?.Faction == f.pawn?.Faction ? "same" : "differs")}, {Testing.BridgeChecks.StockReport(map, f.commissionDef)}");
            if (!CheckOrder(f) || home?.ID != f.homeId || home.Faction != f.pawn?.Faction) return;
            if (f.commissionDef != null)
            {
                Deliver(f, home, map);
                return;
            }
            if (TestAlways || !Neighbourhood.InFirstDays(Find.TickManager.TicksGame) && Rand.Chance(0.5f + 0.05f * Legends.Tier(Legends.Renown(LivingWorldComponent.Instance)))) Offer(f, home);
        }

        /// <summary>The commodity the town needs most (with goods the colony could make), and one concrete good for it.</summary>
        public static CommissionGood PickGood(CompSettlementLife life)
        {
            CommodityDef need = null;
            float worst = 1.15f;
            foreach (CommodityDef c in Commodities.All)
            {
                if (c.commissionGoods.NullOrEmpty() || GreyOutbreak.Banned(life, c, TradeAction.PlayerSells)) continue;
                float f = life.PriceFactor(c);
                if (f > worst)
                {
                    worst = f;
                    need = c;
                }
            }
            if (need == null && TestAlways) need = Commodities.All.FirstOrDefault(c => !c.commissionGoods.NullOrEmpty() && !GreyOutbreak.Banned(life, c, TradeAction.PlayerSells));
            return need?.commissionGoods.Where(g => g.thing != null && WtlCompat.AllowsWorld(g.thing)).RandomElementWithFallback();
        }

        private static void Offer(Figure f, Settlement home)
        {
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            CommissionGood good = life == null ? null : PickGood(life);
            if (good == null) return;
            int price = RoundPrice(good.thing.BaseMarketValue * good.count * PriceFactor);
            // The faction pays out of its own treasury: no state or not enough silver in it, no order.
            if (!CanFund(f, price))
            {
                StatUnfunded++;
                return;
            }
            StatOffers++;
            const int acceptanceTicks = GenDate.TicksPerDay;
            var letter = (ChoiceLetter_Commission)LetterMaker.MakeLetter(LWLetterDefOf.LW_Commission);
            letter.Label = "LW_Commission_OfferLabel".Translate(f.name);
            int now = Find.TickManager.TicksGame;
            OrderView view = OrderView.From(f, now, good.thing, good.count, price);
            letter.Text = view.Terms();
            letter.lookTargets = f.pawn;
            letter.relatedFaction = f.pawn.Faction;
            letter.figureId = f.id;
            letter.thing = good.thing;
            letter.count = good.count;
            letter.price = price;
            letter.delivery = false;
            letter.StartTimeout(acceptanceTicks);
            Find.LetterStack.ReceiveLetter(letter);
        }

        // Resolve the recorded town and issuer together. A historical label cannot identify a new payer.
        internal static Settlement IssuerTown(int id, Faction issuer)
        {
            if (issuer?.def == null || issuer.defeated || LivingWorldComponent.Instance?.FactionById(issuer.loadID) != issuer ||
                !Find.FactionManager.AllFactionsListForReading.Contains(issuer)) return null;
            return LivingWorldComponent.WorldObjectById(id) is Settlement town && town.Faction == issuer
                && town.GetComponent<CompSettlementLife>()?.Active == true ? town : null;
        }

        internal static bool CanCollect(Figure f) =>
            f != null && SellingOn(LivingWorldComponent.Instance) && f.Alive && PayerOf(f) != null &&
            !(f.commissionPrice > 0 && f.commissionDef == null) &&
            IssuerTown(f.homeId, LivingWorldComponent.Instance.FactionById(f.factionId)) != null;

        private static string BanReason(Figure f, ThingDef thing) =>
            GreyOutbreak.BanReason(LivingWorldComponent.WorldObjectById(f.homeId)?.GetComponent<CompSettlementLife>(), thing, TradeAction.PlayerSells);

        // Only mutation paths may end an order. An invalid order has no disappointed customer.
        private static bool CheckOrder(Figure f)
        {
            if (CanCollect(f)) return true;
            if (Hostages.EntryAllowed && !LivingWorldMod.PreparingForRemoval) End(f);
            return false;
        }

        /// <summary>Why an order nobody can settle any more is off: the part is off, the merchant is gone, or their town no longer stands behind it.</summary>
        private static string MootReason(Figure f) =>
            (!SellingOn(LivingWorldComponent.Instance) ? "LW_Commission_SellNowOff".Translate()
                : !f.Alive ? "LW_Commission_OfferGoneDelivery".Translate()
                : "LW_Commission_HomeGone".Translate(f.name.Named("NAME"), (f.homeName ?? "?").Named("HOME"))).Resolve();

        internal static void CloseStale(ChoiceLetter_Commission l)
        {
            if (l.delivery && LivingWorldComponent.Instance != null && Figures.ById(l.figureId) is Figure f && IsCurrent(l, f)) CheckOrder(f);
        }

        /// <summary>Whether a caravan of the colony can hand this merchant's order over at their town: the town is theirs, open to visits, alive, not hostile and not shut to the colony (Story/Sides.cs).</summary>
        internal static bool TownHandoverOpen(Figure f, ThingDef thing, out Faction owner, out Settlement town)
        {
            owner = LivingWorldComponent.Instance.FactionById(f.factionId);
            town = LivingWorldComponent.WorldObjectById(f.homeId) as Settlement;
            return CanCollect(f) && owner != null && town is { Spawned: true, Visitable: true } && town.Faction == owner
                && !owner.HostileTo(Faction.OfPlayer) && !Sides.ShutTo(owner) && town.GetComponent<CompSettlementLife>() is { } life
                && Sickness.CanTrade(life, Commodities.Of(thing), TradeAction.PlayerSells) && Find.WorldObjects.SettlementBases.Contains(town);
        }

        /// <summary>Mass goods that no plural fits when the stuff test does not catch them ("10 pemmican", "3 tribalwear", "5 formal wear").</summary>
        private static readonly HashSet<string> MassNouns = new HashSet<string> { "pemmican", "wear", "tribalwear", "clothing", "kibble", "chemfuel", "meat", "hay" };

        /// <summary>
        /// The goods' name for a "{COUNT} {THING}" text: plural where English needs it for this count ("10 simple meals", "5 components"), a mass good as it is
        /// ("120 wood", "60 steel"). Vanilla's English worker has no word list for this (Core's English has no plural table), so it would add an s to every
        /// label; the mass nouns above and the stuffs that make things (those with stuff categories: wood, steel, cloth, gold, jade, leather) are left alone.
        /// A def with stuff properties only for its colour (the component) is a countable good.
        /// </summary>
        internal static string LabelFor(ThingDef def, int count)
        {
            string label = def.label;
            if (count < 2 || def.stuffProps?.categories.NullOrEmpty() == false || MassNouns.Contains(label.Substring(label.LastIndexOf(' ') + 1).ToLowerInvariant())) return label;
            return Find.ActiveLanguageWorker.Pluralize(label, count);
        }

        internal static NamedArgument Goods(ThingDef def, int count) => LabelFor(def, count).Named("THING");

        /// <summary>The state of the faction that pays this figure's orders (never created here); null when it has none.</summary>
        internal static FactionState PayerOf(Figure f)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || f.factionId < 0) return null;
            var indexed = comp.ExistingStateFor(comp.FactionById(f.factionId));
            // The component indexes in list order, last record wins. This also covers a paused
            // reload before indexing and a retained state whose faction no longer exists.
            return indexed ?? comp.factionStates.FindLast(state => state?.factionId == f.factionId);
        }

        private static bool CanFund(Figure f, int price) => price > 0 && PayerOf(f) is FactionState fs && fs.treasury >= price;

        /// <summary>
        /// An order ends without delivery (it lapsed, was declined or missed, the merchant died or left, their people fell, the figure is
        /// forgotten, the mod is prepared for removal): the silver set aside for it goes back to the faction's treasury if the faction
        /// still has a state, and the order is cleared. Not for a hand-over to an heir (the silver stays with the order) or a delivery (paid).
        /// </summary>
        public static void End(Figure f)
        {
            if (f == null || (f.commissionDef == null && f.commissionPrice <= 0)) return;
            if (f.commissionPrice > 0)
            {
                // Leave unprovable reserves intact for removal preflight and recovery.
                if (PayerOf(f) is not FactionState fs) return;
                fs.treasury += f.commissionPrice;
            }
            f.ClearCommission();
        }

        /// <summary>The merchant died, was captured or joined the colony: their order ends, and the player hears it, as the colony may be making the goods.</summary>
        internal static void EndGone(Figure f)
        {
            ThingDef def = f.commissionDef;
            int count = f.commissionCount;
            End(f);
            if (def != null && f.commissionDef == null)
                MessageLines.Send("LW_Commission_MerchantGone".Translate(f.name.Named("NAME"), count.Named("COUNT"), Goods(def, count)),
                    LivingWorldComponent.WorldObjectById(f.homeId), MessageTypeDefOf.NegativeEvent);
        }

        /// <summary>Preparing the save for removal: every open order ends with its silver back in the treasury (nothing runs it afterwards).</summary>
        public static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            foreach (Figure f in comp.figures) End(f);
        }

        /// <summary>False when it cannot be done now (the letter stays, e.g. to unforbid the goods during the visit).</summary>
        public static bool Accept(ChoiceLetter_Commission l)
        {
            // The goods did not load (their mod is gone): nothing can be set aside or handed over; the letter closes, with the reason, before anything is touched.
            if (l.thing == null)
            {
                CloseStale(l);
                Refused("LW_Commission_GoodsGone".Translate().Resolve());
                return true;
            }
            if (LivingWorldComponent.Instance?.CanAllocate != true) return false;
            Figure f = Figures.ById(l.figureId);
            if (f == null || !f.Alive)
            {
                CloseStale(l);
                // The merchant is gone: the letter closes, with the reason (a delivery letter hands over goods; nothing was "taken" there).
                Refused((l.delivery ? "LW_Commission_OfferGoneDelivery" : "LW_Commission_OfferGoneFigure").Translate().Resolve());
                return true;
            }
            // A letter drawn before a war cannot trade while its faction or the merchant's current faction is hostile.
            if (l.relatedFaction?.HostileTo(Faction.OfPlayer) == true || f.pawn?.Faction?.HostileTo(Faction.OfPlayer) == true)
                return Refused("LW_Commission_AtWar".Translate(f.name.Named("NAME")).Resolve());
            if (!CheckOrder(f) || l.relatedFaction != null && l.relatedFaction != LivingWorldComponent.Instance.FactionById(f.factionId))
            {
                Refused(MootReason(f));
                return true;
            }
            if (l.delivery && !IsCurrent(l, f)) return true;
            if (BanReason(f, l.thing) is string ban) return Refused(ban);
            if (!l.delivery)
            {
                // An order is open already (a second offer left unanswered): taking this one too would lose the silver set aside for the first.
                if (f.commissionDef != null)
                {
                    Refused("LW_Commission_SellNowBusy".Translate(f.name.Named("NAME")).Resolve());
                    return true;
                }
                // Set aside now: the treasury may have dropped since the offer.
                if (!CanFund(f, l.price))
                {
                    StatUnfunded++;
                    MessageLines.Send("LW_Commission_Unfunded".Translate(f.name.Named("NAME")), MessageTypeDefOf.RejectInput, historical: false);
                    return true;
                }
                Open(f, l.thing, l.count, l.price);
                MessageLines.Send("LW_Commission_Taken".Translate(f.name.Named("NAME"), l.count.Named("COUNT"), Goods(l.thing, l.count), l.price.Named("SILVER"),
                    DueDays.Named("DAYS"), TakenRoutes(f).Named("ROUTES")), f.pawn, MessageTypeDefOf.PositiveEvent);
                return true;
            }
            // The merchant takes the goods themselves, from the colony they stand in. The order stays open for their next visit or a caravan to their town.
            if (SellingMap(f) is not Map map)
            {
                Refused("LW_Commission_SellNowGone".Translate(f.name.Named("NAME")).Resolve());
                return true;
            }
            if (CountOn(map, l.thing) < l.count)
            {
                MessageLines.Send("LW_Commission_NotEnough".Translate(l.count, LabelFor(l.thing, l.count)), MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            // The price was set aside when the order was taken: paid from that, the treasury is not debited again. The silver goes down first: no room for it, no sale.
            if (!PaySilver(map, l.price)) return NoRoom(l.price);
            Take(map, l.thing, l.count);
            Settled(f, l.thing, l.count, l.price);
            return true;
        }

        /// <summary>An order opens: its price is set aside from the payer's treasury. The caller checked that the merchant has none open and that their faction can pay.</summary>
        internal static void Open(Figure f, ThingDef thing, int count, int price)
        {
            PayerOf(f).treasury -= price;
            f.commissionDef = thing;
            f.commissionCount = count;
            f.commissionPrice = price;
            f.commissionDue = Find.TickManager.TicksGame + GenDate.TicksPerDay * DueDays;
            f.commissionId = LivingWorldComponent.Instance.NextId();
        }

        /// <summary>The ways the colony can still sell a freshly opened order: while the merchant stands on a colony map (not an offer of the colony's own), on their next visit, by caravan at their town.</summary>
        internal static string TakenRoutes(Figure f)
        {
            var routes = new List<string>(3);
            if (SellingMap(f) != null && !GoodsOffers.SameVisit(f)) routes.Add("LW_Commission_RouteHere".Translate(f.pawn.Named("PAWN")).Resolve());
            routes.Add("LW_Commission_RouteVisit".Translate(f.pawn.Named("PAWN")).Resolve());
            if (TownHandoverOpen(f, f.commissionDef, out _, out Settlement town)) routes.Add("LW_Commission_RouteCaravan".Translate((f.homeName ?? town.Label).Named("HOME")).Resolve());
            return routes.ToCommaListOr();
        }

        /// <summary>The seam for placing the silver (tests make it fail, or fail halfway).</summary>
        internal static System.Func<Thing, IntVec3, Map, System.Action<Thing, int>, bool> SilverPlacer = (thing, spot, map, placed) =>
            GenPlace.TryPlaceThing(thing, spot, map, ThingPlaceMode.Near, placed, c => PayCell(c, map));

        /// <summary>Whether pay may land in the cell: not where forbidden silver lies. It would merge into that stack, where colonists leave it and
        /// <see cref="Demands.ColonySilver"/> does not count it.</summary>
        internal static bool PayCell(IntVec3 c, Map map) => !c.GetThingList(map).Exists(t => t.def == ThingDefOf.Silver && t.IsForbidden(Faction.OfPlayer));

        /// <summary>A payment by drop pod, aimed clear of forbidden silver: a pod lands and unpacks some cells around its spot, and the game merges stacks whether forbidden or not.
        /// With no clear cell near the spot it lands there all the same.</summary>
        internal static void DropPay(List<Thing> pay, IntVec3 spot, Map map, Faction faction)
        {
            List<Thing> locked = map.listerThings.ThingsOfDef(ThingDefOf.Silver).FindAll(t => t.Spawned && t.IsForbidden(Faction.OfPlayer));
            bool Clear(IntVec3 c) => !locked.Exists(t => t.Position.InHorDistOf(c, 8f));
            if (pay.Exists(t => t.def == ThingDefOf.Silver) && !Clear(spot)
                && CellFinder.TryFindRandomCellNear(spot, map, 25, c => c.Standable(map) && !c.Roofed(map) && !c.Fogged(map) && Clear(c), out IntVec3 safe))
                spot = safe;
            DropPodUtility.DropThingsNear(spot, map, pay, forbid: false, faction: faction);
        }

        /// <summary>
        /// Silver at the trade drop spot, in stacks no taller than the stack limit: all of it, or none. A stack that does not fit (the spot is packed, or only part of it
        /// merged into stacks there) takes back everything placed so far, merges included, so the caller can refuse with nothing else changed.
        /// </summary>
        internal static bool PaySilver(Map map, int price)
        {
            IntVec3 spot = DropCellFinder.TradeDropSpot(map);
            var placed = new List<(Thing thing, int count)>();
            void Placed(Thing t, int n) => placed.Add((t, n));
            for (int left = price; left > 0;)
            {
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = Mathf.Min(left, silver.def.stackLimit);
                left -= silver.stackCount;
                if (SilverPlacer(silver, spot, map, Placed)) continue;
                foreach ((Thing t, int n) in placed)
                    if (!t.Destroyed) (t.stackCount > n ? t.SplitOff(n) : t).Destroy();
                if (!silver.Destroyed) silver.Destroy();
                return false;
            }
            return true;
        }

        private static bool NoRoom(int price) => Refused("LW_Commission_NoRoom".Translate(price.Named("SILVER")).Resolve());

        // ---- Selling on the spot ----

        /// <summary>
        /// The one rule for selling to a merchant now, for drawing a choice or a command and for answering it: the part is on, and the merchant is a merchant of the faction that pays,
        /// alive, spawned on a player home map, not downed or a prisoner, and their people are not hostile. The colony map they stand on, or null.
        /// </summary>
        internal static Map SellingMap(Figure f)
        {
            if (!CanCollect(f) || f.role != FigureRole.Merchant) return null;
            Pawn p = f.pawn;
            if (!p.Spawned || p.Map == null || !p.Map.IsPlayerHome || p.Downed || p.IsPrisoner) return null;
            Faction faction = p.Faction;
            return faction?.def == null || faction.IsPlayer || faction.loadID != f.factionId || faction.HostileTo(Faction.OfPlayer) ? null : p.Map;
        }

        internal static bool SellingOn(LivingWorldComponent comp) =>
            comp != null && comp.CanAllocate && !LivingWorldMod.PreparingForRemoval && LivingWorldMod.Settings.figures && !comp.preparedForRemoval && !SimClock.InHistory;

        /// <summary>The shortage of goods on the map (resolved text), or null when the map holds them. Counts only as far as the order needs; exact when short.</summary>
        private static string Shortage(Map map, ThingDef def, int count)
        {
            int have = CountOn(map, def, count);
            return have >= count ? null : "LW_Commission_NotEnoughMap".Translate(Goods(def, count), have.Named("HAVE"), count.Named("COUNT")).Resolve();
        }

        /// <summary>
        /// An offer can be answered once: while it is on the letter stack and its time has not run out. An option kept from a letter that was answered, rejected or
        /// expired would otherwise sell or take the order again; it is refused with the reason.
        /// </summary>
        internal static bool Answerable(ChoiceLetter_Commission l)
        {
            if (!l.TimeoutPassed && Find.LetterStack.LettersListForReading.Contains(l)) return true;
            Refused("LW_Commission_OfferGone".Translate().Resolve());
            return false;
        }

        /// <summary>The offer letter's sale choice: absent when the order cannot be sold now (no merchant on the map, no funds, an order open, the part off), disabled with the shortage when the map lacks the goods.</summary>
        internal static DiaOption SellNowOption(ChoiceLetter_Commission l)
        {
            Figure f = l.delivery || l.thing == null ? null : Figures.ById(l.figureId);
            if (f == null || f.commissionDef != null || !CanFund(f, l.price) || SellingMap(f) is not Map map) return null;
            var option = new DiaOption("LW_Commission_SellNow".Translate(l.price))
            {
                action = () =>
                {
                    if (SellNow(l)) Find.LetterStack.RemoveLetter(l);
                },
                resolveTree = true,
            };
            if ((BanReason(f, l.thing) ?? Shortage(map, l.thing, l.count)) is string why)
            {
                option.disabled = true;
                option.disabledReason = why;
            }
            return option;
        }

        /// <summary>
        /// Sells the offered goods to the merchant at once, from the map: the silver is placed at the drop spot first (no room, no sale), then the price is taken from the
        /// treasury (as taking the order would), the goods go, and the order is settled like a delivery without ever being open. Everything is checked again here (the
        /// letter may be answered long after it was drawn, or twice); false, with the reason said, changes nothing.
        /// </summary>
        public static bool SellNow(ChoiceLetter_Commission l)
        {
            if (l.delivery) return false;
            if (!Answerable(l)) return false;
            if (l.thing == null) return Refused("LW_Commission_GoodsGone".Translate().Resolve());
            Figure f = Figures.ById(l.figureId);
            NamedArgument name = (f?.name ?? "?").Named("NAME");
            if (l.relatedFaction != null && l.relatedFaction != f?.pawn?.Faction)
                return Refused("LW_Commission_SellNowGone".Translate(name).Resolve());
            if (SellingMap(f) is not Map map) return Refused((SellingOn(LivingWorldComponent.Instance) ? "LW_Commission_SellNowGone".Translate(name) : "LW_Commission_SellNowOff".Translate()).Resolve());
            if (f.commissionDef != null) return Refused("LW_Commission_SellNowBusy".Translate(name).Resolve());
            if (!CanFund(f, l.price)) return Refused("LW_Commission_SellNowUnfunded".Translate(name, l.count.Named("COUNT"), Goods(l.thing, l.count)).Resolve());
            if ((BanReason(f, l.thing) ?? Shortage(map, l.thing, l.count)) is string why) return Refused(why);
            if (!PaySilver(map, l.price)) return NoRoom(l.price);
            PayerOf(f).treasury -= l.price;
            Take(map, l.thing, l.count);
            Settled(f, l.thing, l.count, l.price);
            MessageLines.Send("LW_Commission_SoldNow".Translate(name, l.count.Named("COUNT"), Goods(l.thing, l.count), l.price.Named("SILVER")), f.pawn, MessageTypeDefOf.PositiveEvent, historical: false);
            return true;
        }

        /// <summary>The sale in the merchant's orders menu, for an open order they can take the goods of now (disabled with the reason when it is too early or the map lacks them); null when they cannot.</summary>
        internal static Command_Action SellCommand(Pawn p)
        {
            if (Figures.Of(p) is not Figure f || f.commissionDef == null || SellingMap(f) is not Map map) return null;
            ThingDef def = f.commissionDef;
            int count = f.commissionCount, price = f.commissionPrice;
            // The callback holds values, never the figure: it runs later, when the order may be another one.
            int figureId = f.id, orderId = f.commissionId;
            NamedArgument goods = count.Named("COUNT"), thing = Goods(def, count), silver = price.Named("SILVER");
            return Handover.Command("LW_Commission_SellGizmo".Translate(goods, thing, silver).Resolve(),
                "LW_Commission_SellGizmoDesc".Translate(f.name.Named("NAME"), goods, thing, silver).Resolve(),
                "LW_Commission_SellConfirm".Translate(f.name.Named("NAME"), goods, thing, silver).Resolve(),
                () => SellOrder(figureId, orderId), BanReason(f, def) ?? GoodsOffers.WhyNotYet(f) ?? Shortage(map, def, count), LWIcons.SellNow,
                "LW_Commission_Deliver".Translate(price).Resolve());
        }

        internal static Command_Action SellCommandSafe(Pawn p)
        {
            try
            {
                return SellCommand(p);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("commission command: " + e, 0x4c57b003);
                return null;
            }
        }

        /// <summary>
        /// The merchant takes the goods of their open order from the map and the colony is paid the silver set aside for it (the treasury is not
        /// touched again). The order is looked up by id and everything is checked again: the callback may run long after the command was made.
        /// </summary>
        public static bool SellOrder(int figureId, int orderId)
        {
            Figure f = Figures.ById(figureId);
            if (f == null || f.commissionDef == null || f.commissionId != orderId) return Refused("LW_Handover_Gone".Translate().Resolve());
            if (!CheckOrder(f)) return Refused(MootReason(f));
            Map map = SellingMap(f);
            if (map == null) return Refused("LW_Commission_SellNowGone".Translate(f.name.Named("NAME")).Resolve());
            ThingDef def = f.commissionDef;
            int count = f.commissionCount, price = f.commissionPrice;
            if ((BanReason(f, def) ?? GoodsOffers.WhyNotYet(f) ?? Shortage(map, def, count)) is string why) return Refused(why);
            if (!PaySilver(map, price)) return NoRoom(price);
            Take(map, def, count);
            Settled(f, def, count, price);
            MessageLines.Send("LW_Commission_SoldNow".Translate(f.name.Named("NAME"), count.Named("COUNT"), Goods(def, count), price.Named("SILVER")), f.pawn, MessageTypeDefOf.PositiveEvent, historical: false);
            return true;
        }

        /// <summary>
        /// The order is filled (goods and silver have moved, by either route): the town takes the goods into its stores, thinks better of the colony,
        /// the delivery is counted and told, the merchant remembers the trade, their other delivery letters go, and the order closes. Never a sale, never an import.
        /// </summary>
        private static void Settled(Figure f, ThingDef def, int count, int price)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Settlement town = IssuerTown(f.homeId, comp.FactionById(f.factionId));
            CompSettlementLife home = town?.GetComponent<CompSettlementLife>();
            if (home != null) Handover.Receive(home, def, count);
            if (home != null) home.fame = Mathf.Clamp(home.fame + GoodsOffers.FameFor(f, price), -1f, 1f);
            f.tradedSilver += price;
            StatDelivered++;
            ChronicleEventDef chronicle = LWChronicleDefOf.LW_CommissionDelivered;
            comp.chronicle.Record(chronicle, chronicle.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), count.Named("COUNT"), Goods(def, count), f.name.Named("NAME"),
                (f.homeName ?? "?").Named("HOME")).Resolve(), Faction.OfPlayer, comp.FactionById(f.factionId), town);
            f.ClearCommission();
            // A delivery letter still waiting for this order is of no use now; the letter that is being answered removes itself again, harmlessly.
            foreach (Letter letter in Find.LetterStack.LettersListForReading.ToList())
                if (letter is ChoiceLetter_Commission c && c.figureId == f.id && c.delivery) Find.LetterStack.RemoveLetter(c);
        }

        public static void Decline(ChoiceLetter_Commission l)
        {
            if (!l.delivery) return;
            Figure f = Figures.ById(l.figureId);
            if (IsCurrent(l, f)) Disappoint(f); // not when the order already lapsed, or a new one replaced it
        }

        private static void Deliver(Figure f, Settlement home, Map map)
        {
            if (BanReason(f, f.commissionDef) is string ban)
            {
                Refused(ban);
                return;
            }
            if (CountOn(map, f.commissionDef) < f.commissionCount)
            {
                // Early (the order is not due yet): they will come back for it, no harm done.
                if (Find.TickManager.TicksGame < f.commissionDue)
                {
                    MessageLines.Send("LW_Commission_NotYet".Translate(f.pawn.Named("PAWN"), f.commissionCount.Named("COUNT"), Goods(f.commissionDef, f.commissionCount)), f.pawn, MessageTypeDefOf.NeutralEvent, historical: false);
                    return;
                }
                // An ordinary visit to one colony while another has the goods ready: the daily check sends them there.
                if (ColonyWith(f.commissionDef, f.commissionCount) is { } ready)
                {
                    MessageLines.Send("LW_Commission_OtherColony".Translate(f.pawn.Named("PAWN"), f.commissionCount.Named("COUNT"), Goods(f.commissionDef, f.commissionCount),
                        ready.Parent.Label.Named("COLONY")), f.pawn, MessageTypeDefOf.NeutralEvent, historical: false);
                    return;
                }
                MessageLines.Send("LW_Commission_Missing".Translate(f.pawn.Named("PAWN"), f.commissionCount.Named("COUNT"), Goods(f.commissionDef, f.commissionCount),
                    (f.homeName ?? home.Label).Named("HOME")), f.pawn, MessageTypeDefOf.NegativeEvent);
                Disappoint(f);
                return;
            }
            var letter = (ChoiceLetter_Commission)LetterMaker.MakeLetter(LWLetterDefOf.LW_Commission);
            letter.Label = "LW_Commission_DeliveryLabel".Translate(f.name);
            OrderView view = OrderView.From(f, Find.TickManager.TicksGame);
            letter.Text = view.Terms();
            letter.lookTargets = f.pawn;
            letter.relatedFaction = f.pawn.Faction;
            letter.figureId = f.id;
            letter.thing = f.commissionDef;
            letter.count = f.commissionCount;
            letter.price = f.commissionPrice;
            letter.delivery = true;
            letter.orderId = f.commissionId;
            letter.StartTimeout(GenDate.TicksPerDay);
            Find.LetterStack.ReceiveLetter(letter);
        }

        private static void Disappoint(Figure f)
        {
            if (!CheckOrder(f)) return;
            if (LivingWorldComponent.WorldObjectById(f.homeId)?.GetComponent<CompSettlementLife>() is CompSettlementLife home
                && !GreyOutbreak.Banned(home, Commodities.Of(f.commissionDef), TradeAction.PlayerSells))
                home.fame = Mathf.Clamp(home.fame - 0.05f, -1f, 1f);
            End(f);
        }

        // ---- Handing the order over at the merchant's town ----

        /// <summary>
        /// Whether a letter is for the order that is open now: the same goods and price and, exactly, the same order id (a letter and an order from before
        /// orders had ids both hold -1 and match each other only; a new order never matches an older letter of the same goods).
        /// </summary>
        internal static bool IsCurrent(ChoiceLetter_Commission l, Figure f) =>
            f != null && f.commissionDef == l.thing && f.commissionCount == l.count && f.commissionPrice == l.price && l.orderId == f.commissionId;

        /// <summary>A caravan of the colony stands at this town, which is visitable, and the part is on.</summary>
        internal static bool Eligible(CompSettlementLife life, Caravan caravan)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            return LivingWorldMod.Settings.figures && life != null && comp != null && !comp.preparedForRemoval && !SimClock.InHistory
                   && caravan != null && caravan.IsPlayerControlled && CaravanVisitUtility.SettlementVisitedNow(caravan) == life.parent;
        }

        /// <summary>A command for every open order whose merchant lives in this town, while a caravan of the colony stands at it.</summary>
        public static IEnumerable<Gizmo> CaravanGizmos(CompSettlementLife life, Caravan caravan)
        {
            if (!Eligible(life, caravan)) yield break;
            Settlement town = life.Settlement;
            List<Figure> orders = LivingWorldComponent.Instance.figures.Where(f => f.commissionDef != null && f.homeId == town.ID).ToList();
            int now = Find.TickManager.TicksGame;
            foreach (Figure f in orders)
            {
                // The callback holds values, never the figure: it runs later, when the order may be another one.
                int figureId = f.id, orderId = f.commissionId;
                string label = "LW_Handover_Label".Translate().Resolve();
                if (orders.Count > 1) label += ": " + f.name;
                string timing = now < f.commissionDue
                    ? "LW_Handover_DueIn".Translate((f.commissionDue - now).ToStringTicksToPeriod()).Resolve()
                    : "LW_Handover_LapsesIn".Translate(Mathf.Max(0, f.commissionDue + GenDate.TicksPerDay * DueDays - now).ToStringTicksToPeriod()).Resolve();
                string desc = "LW_Handover_Desc".Translate(f.name.Named("NAME"), town.Label.Named("HOME"), f.commissionCount.Named("COUNT"), Goods(f.commissionDef, f.commissionCount), f.commissionPrice.Named("SILVER")).Resolve() + " " + timing;
                OrderView view = OrderView.From(f, now);
                view.termsKind = OrderView.TermsKind.Handover;
                string confirm = view.Terms();
                yield return Handover.Command(label, desc, confirm, () => DeliverAtTown(figureId, orderId, caravan, town), WhyNotAtTown(f, town, caravan),
                    confirmLabel: "LW_Handover_Confirm".Translate(f.commissionPrice).Resolve());
            }
        }

        /// <summary>Why this order cannot be handed over at this town by this caravan now (null: it can).</summary>
        public static string WhyNotAtTown(Figure f, Settlement town, Caravan caravan)
        {
            if (!f.Alive || f.commissionDef == null) return "LW_Handover_Gone".Translate().Resolve();
            if (town.Destroyed || town.ID != f.homeId) return "LW_Handover_Gone".Translate().Resolve();
            if (town.Faction == null || town.Faction.loadID != f.factionId)
                return "LW_Handover_NotTheirs".Translate(town.Label.Named("HOME"), (LivingWorldComponent.Instance.FactionById(f.factionId)?.Name ?? "?").Named("FACTION")).Resolve();
            if (!CanCollect(f) || town.Faction.HostileTo(Faction.OfPlayer)) return "LW_Handover_Gone".Translate().Resolve();
            if (Sides.ShutReason(town) is string shut) return shut;
            var life = town.GetComponent<CompSettlementLife>();
            if (!Sickness.CanTrade(life, Commodities.Of(f.commissionDef), TradeAction.PlayerSells))
                return GreyOutbreak.BanReason(life, f.commissionDef, TradeAction.PlayerSells) ?? "LW_Sick_Inspect".Translate().Resolve();
            if (GoodsOffers.WhyNotYet(f) is string early) return early;
            if (!Handover.Has(caravan, f.commissionDef, f.commissionCount)) return "LW_Handover_Lacking".Translate(TradeRequestUtility.RequestedThingLabel(f.commissionDef, f.commissionCount)).Resolve();
            return null;
        }

        /// <summary>
        /// The caravan hands the goods of the order over to the merchant's town and is paid the silver set aside for it. Everything is checked again here: the
        /// callback may run long after the command was made (the order, the caravan or the town may be other by then).
        /// </summary>
        public static bool DeliverAtTown(int figureId, int orderId, Caravan caravan, Settlement town)
        {
            Figure f = Figures.ById(figureId);
            if (f == null || f.commissionDef == null || f.commissionId != orderId || !CheckOrder(f)) return Refused("LW_Handover_Gone".Translate().Resolve());
            CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
            if (town == null || !Eligible(life, caravan)) return Refused("LW_Handover_Gone".Translate().Resolve());
            string why = WhyNotAtTown(f, town, caravan);
            if (why != null) return Refused(why);
            ThingDef def = f.commissionDef;
            int count = f.commissionCount, price = f.commissionPrice;
            // The reserve set aside at acceptance pays the caravan: the treasury is not touched again and nothing is refunded.
            if (!PayCaravan(caravan, f)) return Refused("LW_Audit_Room".Translate().Resolve());
            Handover.Take(caravan, def, count);
            StatDeliveredAtTown++;
            Settled(f, def, count, price);
            MessageLines.Send("LW_Handover_Done".Translate(town.Label.Named("HOME"), count.Named("COUNT"), Goods(def, count), f.name.Named("NAME"), price.Named("SILVER")), town, MessageTypeDefOf.PositiveEvent);
            return true;
        }

        // Keep new stacks separate so a refusal can undo this payment without touching the caravan's own silver.
        private static bool PayCaravan(Caravan caravan, Figure order)
        {
            int remaining = order.commissionPrice;
            if (remaining <= 0) return false;
            var stacks = new List<Thing>();
            try
            {
                while (remaining > 0)
                {
                    Thing coins = ThingMaker.MakeThing(ThingDefOf.Silver);
                    stacks.Add(coins);
                    int amount = coins.stackCount = Mathf.Min(remaining, coins.def.stackLimit);
                    var receiver = CaravanInventoryUtility.FindPawnToMoveInventoryTo(coins, caravan.PawnsListForReading, null);
                    var inventory = receiver?.inventory?.innerContainer;
                    if (inventory?.TryAdd(coins, canMergeWithExistingStacks: false) != true ||
                        coins.holdingOwner != inventory || coins.stackCount != amount) return false;
                    remaining -= amount;
                }
                order.commissionPrice = 0;
                return true;
            }
            finally
            {
                if (remaining > 0)
                    foreach (Thing coins in stacks)
                        if (!coins.Destroyed) coins.Destroy();
            }
        }

        internal static bool Refused(string reason)
        {
            MessageLines.Send(reason, MessageTypeDefOf.RejectInput, historical: false);
            return false;
        }

        /// <summary>The town's inspect lines: the orders from here that a caravan can hand over (null when none, or the part is off).</summary>
        public static string TownLine(CompSettlementLife life)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!LivingWorldMod.Settings.figures || comp == null) return null;
            List<string> lines = null;
            foreach (Figure f in comp.figures)
            {
                if (f.commissionDef == null || f.homeId != life.parent.ID || !CanCollect(f)) continue;
                (lines ??= new List<string>()).Add("LW_Inspect_TownOrder".Translate(f.name.Named("NAME"), f.commissionCount.Named("COUNT"), Goods(f.commissionDef, f.commissionCount), f.commissionPrice.Named("SILVER")).Resolve());
            }
            return lines == null ? null : string.Join("\n", lines);
        }

        /// <summary>Daily: an order that is due brings its merchant (their town sends a caravan with them).</summary>
        public static void DailyCheck(LivingWorldComponent comp)
        {
            int now = Find.TickManager.TicksGame;
            Map home = Neighbourhood.Home;
            // A direct trader can register or retire figures synchronously, including the last item.
            var orders = comp.figures.Where(f => f.commissionDef != null || f.commissionPrice > 0).Select(f => (f, f.commissionId)).ToArray();
            foreach (var (f, orderId) in orders)
            {
                if (!comp.figures.Contains(f) || f.commissionId != orderId) continue;
                bool open = f.commissionDef != null;
                if (!CheckOrder(f))
                {
                    // The colony may be making the goods: say that nobody pays for them any more. Only when the order did end.
                    if (open && f.commissionDef == null) MessageLines.Send(MootReason(f), LivingWorldComponent.WorldObjectById(f.homeId), MessageTypeDefOf.NegativeEvent);
                    continue;
                }
                if (!open) continue;
                if (home == null || now < f.commissionDue) continue;
                Map ready = ColonyWith(f.commissionDef, f.commissionCount);
                // Long overdue (the merchant never made it, or the letters were ignored): the order lapses.
                if (now > f.commissionDue + GenDate.TicksPerDay * DueDays)
                {
                    // The goods were waiting and nobody came: no one's fault, the order just lapses.
                    ThingDef lapsedDef = f.commissionDef;
                    int lapsedCount = f.commissionCount;
                    if (ready != null) End(f);
                    else Disappoint(f);
                    MessageLines.Send("LW_Commission_Lapsed".Translate(f.name.Named("NAME"), lapsedCount.Named("COUNT"), Goods(lapsedDef, lapsedCount), DueDays.Named("DAYS")),
                        LivingWorldComponent.WorldObjectById(f.homeId), MessageTypeDefOf.NeutralEvent);
                    continue;
                }
                if (now - f.commissionSummoned < GenDate.TicksPerDay * 5 || !f.Available) continue;
                Faction fac = f.pawn.Faction;
                if (fac == null || fac.loadID != f.factionId || fac.HostileTo(Faction.OfPlayer) || Sides.ShutTo(fac)) continue;
                // Nobody leaves a town with shut gates: the merchant is sent for when they open.
                var issuer = IssuerTown(f.homeId, fac)?.GetComponent<CompSettlementLife>();
                if (Sickness.Shut(issuer) || GreyOutbreak.Banned(issuer, Commodities.Of(f.commissionDef), TradeAction.PlayerSells)) continue;
                f.commissionSummoned = now;
                var result = Neighbours.Send(IncidentDefOf.TraderCaravanArrival, Bridge.PreferredTradeSource, fac, f.homeId, ready ?? home, notifyStoryteller: false);
                if (Testing.AutoTest.Active) LWLog.Message($"[commissions] {f.name} of {f.homeName} sent for the order: {result}");
            }
        }

        /// <summary>The first colony that has all the goods of an order (the merchant takes them from one map), or null. Only colonies on the surface: the merchant walks.</summary>
        internal static Map ColonyWith(ThingDef def, int count)
        {
            foreach (Map m in Find.Maps)
                if (Neighbourhood.OnSurface(m) && CountOn(m, def, count) >= count) return m;
            return null;
        }

        /// <summary>The map an open order is counted on: where the merchant is, else the colony that has the goods, else the one the merchant is sent to.</summary>
        internal static Map CollectionMap(Figure f, ThingDef def, int count) => f.pawn?.MapHeld ?? ColonyWith(def, count) ?? Neighbourhood.Home;

        private static IEnumerable<Thing> Available(Map map, ThingDef def) =>
            Handover.CheapestFirst(map.listerThings.ThingsOfDef(def).Where(t =>
                t.Spawned && !t.Position.Fogged(map) && (t.Faction == null || t.Faction == Faction.OfPlayer)));

        public static int CountOn(Map map, ThingDef def) => CountOn(map, def, int.MaxValue);

        /// <summary>The units of the goods on the map, counted only until <paramref name="enough"/> is reached (the result is at least that then); exact below it.</summary>
        public static int CountOn(Map map, ThingDef def, int enough)
        {
            int have = 0;
            foreach (Thing t in Available(map, def))
            {
                have += t.stackCount;
                if (have >= enough) break;
            }
            return have;
        }

        private static void Take(Map map, ThingDef def, int count)
        {
            foreach (Thing t in Available(map, def).ToList())
            {
                if (count <= 0) break;
                int take = Mathf.Min(count, t.stackCount);
                t.SplitOff(take).Destroy();
                count -= take;
            }
        }
    }

    /// <summary>A merchant's order (accept or not) or its delivery (hand the goods over or not).</summary>
    public class ChoiceLetter_Commission : ChoiceLetter
    {
        public int figureId = -1;
        public ThingDef thing;

        public override bool CanDismissWithRightClick => false;
        public int count;
        public int price;
        public bool delivery;
        /// <summary>The order a delivery letter is for (<see cref="Figure.commissionId"/>); -1 on a letter from before orders had ids.</summary>
        public int orderId = -1;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                // Goods that did not load (their mod is gone) cannot be sold, taken or handed over: the letter says so (OpenLetter) and can only be closed, which removes it.
                if (ArchivedOnly || LivingWorldComponent.Instance?.CanAllocate != true || thing == null)
                {
                    yield return Option_Close;
                    yield break;
                }
                if (!delivery && Commissions.SellNowOption(this) is DiaOption sellNow) yield return sellNow;
                yield return new DiaOption((delivery ? "LW_Commission_Deliver" : "LW_Commission_Accept").Translate(price))
                {
                    action = () =>
                    {
                        // An offer that was answered (or ran out) already cannot be taken again by an option kept from it.
                        if (!Commissions.Answerable(this)) return;
                        // Short of goods during the visit: the letter stays, so they can still be handed over.
                        if (Commissions.Accept(this)) Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return new DiaOption("RejectLetter".Translate())
                {
                    action = () =>
                    {
                        if (ArchivedOnly || TimeoutPassed) return;
                        Commissions.Decline(this);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
        }

        public override void Removed()
        {
            base.Removed();
            Commissions.CloseStale(this);
        }

        public override void OpenLetter()
        {
            if (thing != null)
            {
                base.OpenLetter();
                return;
            }
            var node = new DiaNode("LW_Commission_GoodsGone".Translate() + "\n\n" + Text);
            node.options.AddRange(Choices);
            Find.WindowStack.Add(new Dialog_NodeTreeWithFactionInfo(node, relatedFaction, delayInteractivity: false, radioMode, title));
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref figureId, "figure", -1);
            Scribe_Defs.Look(ref thing, "thing");
            Scribe_Values.Look(ref count, "count");
            Scribe_Values.Look(ref price, "price");
            Scribe_Values.Look(ref delivery, "delivery");
            Scribe_Values.Look(ref orderId, "order", -1);
        }
    }
}
