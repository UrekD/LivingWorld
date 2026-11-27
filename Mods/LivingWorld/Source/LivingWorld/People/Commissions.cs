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
    /// The price is the faction's own silver: an order is only offered when the treasury can fund it, the price is set aside
    /// (taken from the treasury) when the colony accepts, paid out on delivery, and given back to the treasury when the order
    /// ends any other way (<see cref="End"/>). The figure's saved <c>commissionPrice</c> is the record of the silver set aside:
    /// nothing else is saved for it.
    /// A save made before this change has open orders that were never set aside. The save cannot tell them from new ones (no field
    /// says which kind it is), so they are treated alike: delivered, they pay the colony the price without the faction ever having been
    /// debited, and lapsed they credit the treasury with a price it never gave up. That is a one-time difference of at most the price of
    /// each order open at the update, never silver created twice.
    /// </summary>
    public static class Commissions
    {
        public const float PriceFactor = 1.6f;
        public const int DueDays = 20;
        public static int StatOffers, StatDelivered, StatUnfunded;
        /// <summary>Orders settled by a caravan at the merchant's town (also counted in <see cref="StatDelivered"/>).</summary>
        public static int StatDeliveredAtTown;
        /// <summary>Tests: offer on every visit.</summary>
        public static bool TestAlways;

        /// <summary>The merchant figure is on the colony map with their caravan: deliver an open order, or offer a new one.</summary>
        public static void Notify_MerchantOnMap(Figure f, Settlement home, Map map)
        {
            if (f.commissionDef != null)
            {
                Deliver(f, home, map);
                return;
            }
            if (TestAlways || Rand.Chance(0.5f + 0.05f * Legends.Tier(Legends.Renown(LivingWorldComponent.Instance)))) Offer(f, home);
        }

        /// <summary>The commodity the town needs most (with goods the colony could make), and one concrete good for it.</summary>
        public static CommissionGood PickGood(CompSettlementLife life)
        {
            CommodityDef need = null;
            float worst = 1.15f;
            foreach (CommodityDef c in Commodities.All)
            {
                if (c.commissionGoods.NullOrEmpty()) continue;
                float f = life.PriceFactor(c);
                if (f > worst)
                {
                    worst = f;
                    need = c;
                }
            }
            if (need == null && TestAlways) need = Commodities.All.FirstOrDefault(c => !c.commissionGoods.NullOrEmpty());
            return need?.commissionGoods.Where(g => g.thing != null && WtlCompat.AllowsWorld(g.thing)).RandomElementWithFallback();
        }

        private static void Offer(Figure f, Settlement home)
        {
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            CommissionGood good = life == null ? null : PickGood(life);
            if (good == null) return;
            int price = Mathf.RoundToInt(good.thing.BaseMarketValue * good.count * PriceFactor / 5f) * 5;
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
            Faction owner = LivingWorldComponent.Instance.FactionById(f.factionId);
            Settlement town = LivingWorldComponent.WorldObjectById(f.homeId) as Settlement;
            bool townHandover = owner != null && town is { Spawned: true, Visitable: true } && town.Faction == owner
                && !owner.HostileTo(Faction.OfPlayer) && town.GetComponent<CompSettlementLife>() != null
                && Find.WorldObjects.SettlementBases.Contains(town);
            TaggedString route = (townHandover ? "LW_Notices_CommissionTownHandover" : "LW_Notices_CommissionTownUnavailable")
                .Translate((town?.Label ?? f.homeName ?? home.Label).Named("HOME"), (owner?.Name ?? "?").Named("FACTION"),
                    "LW_Handover_Label".Translate().Named("ACTION"));
            letter.Text = "LW_Notices_CommissionTerms".Translate(f.pawn.Named("PAWN"), home.Label.Named("HOME"),
                GenLabel.ThingLabel(good.thing, null, good.count).Named("GOODS"), price.Named("SILVER"),
                acceptanceTicks.ToStringTicksToPeriod(allowSeconds: false).Named("WINDOW"), DueDays.Named("DAYS")) + "\n\n" + route;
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

        /// <summary>The state of the faction that pays this figure's orders (never created here); null when it has none.</summary>
        private static FactionState PayerOf(Figure f)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            return comp.ExistingStateFor(comp.FactionById(f.factionId));
        }

        private static bool CanFund(Figure f, int price) => PayerOf(f) is FactionState fs && fs.treasury >= price;

        /// <summary>
        /// An order ends without delivery (it lapsed, was declined or missed, the merchant died or left, their people fell, the figure is
        /// forgotten, the mod is prepared for removal): the silver set aside for it goes back to the faction's treasury if the faction
        /// still has a state, and the order is cleared. Not for a hand-over to an heir (the silver stays with the order) or a delivery (paid).
        /// </summary>
        public static void End(Figure f)
        {
            if (f == null || f.commissionDef == null) return;
            if (f.commissionPrice > 0 && PayerOf(f) is FactionState fs) fs.treasury += f.commissionPrice;
            f.ClearCommission();
        }

        /// <summary>Preparing the save for removal: every open order ends with its silver back in the treasury (nothing runs it afterwards).</summary>
        public static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            foreach (Figure f in comp.figures) End(f);
        }

        /// <summary>False when it cannot be done now (the letter stays, e.g. to unforbid the goods during the visit).</summary>
        public static bool Accept(ChoiceLetter_Commission l)
        {
            if (LivingWorldComponent.Instance?.CanAllocate != true) return false;
            Figure f = Figures.ById(l.figureId);
            if (f == null || !f.Alive) return true; // the merchant is gone: nothing to do, drop the letter
            if (!l.delivery)
            {
                // An order is open already (a second offer left unanswered): taking this one too would lose the silver set aside for the first.
                if (f.commissionDef != null) return true;
                // Set aside now: the treasury may have dropped since the offer.
                if (!CanFund(f, l.price))
                {
                    StatUnfunded++;
                    Messages.Message("LW_Commission_Unfunded".Translate(f.name.Named("NAME")), MessageTypeDefOf.RejectInput, historical: false);
                    return true;
                }
                PayerOf(f).treasury -= l.price;
                f.commissionDef = l.thing;
                f.commissionCount = l.count;
                f.commissionPrice = l.price;
                f.commissionDue = Find.TickManager.TicksGame + GenDate.TicksPerDay * DueDays;
                f.commissionId = LivingWorldComponent.Instance.NextId();
                return true;
            }
            // The order is gone already (it lapsed or ended while the letter waited, its silver is back in the treasury, or a new order of the same goods
            // replaced it, or the town route settled it): nothing to pay.
            if (!IsCurrent(l, f)) return true;
            Map map = f.pawn?.MapHeld ?? Neighbourhood.Home;
            if (map == null || CountOn(map, l.thing) < l.count)
            {
                Messages.Message("LW_Commission_NotEnough".Translate(l.count, l.thing.label), MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            Take(map, l.thing, l.count);
            // The price was set aside when the order was taken: paid from that, the treasury is not debited again.
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = l.price;
            GenPlace.TryPlaceThing(silver, DropCellFinder.TradeDropSpot(map), map, ThingPlaceMode.Near);
            Settled(f, l.thing, l.count);
            return true;
        }

        /// <summary>
        /// The order is filled (goods and silver have moved, by either route): the town takes the goods into its stores, thinks better of the colony,
        /// the delivery is counted and told, the merchant's other delivery letters go, and the order closes. Never a sale, never an import.
        /// </summary>
        private static void Settled(Figure f, ThingDef def, int count)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            CompSettlementLife home = LivingWorldComponent.WorldObjectById(f.homeId)?.GetComponent<CompSettlementLife>();
            Handover.Receive(home, def, count);
            if (home != null) home.fame = Mathf.Clamp(home.fame + 0.2f, -1f, 1f);
            StatDelivered++;
            ChronicleEventDef chronicle = LWChronicleDefOf.LW_CommissionDelivered;
            comp.chronicle.Record(chronicle, chronicle.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), count.Named("COUNT"), def.label.Named("THING"), f.name.Named("NAME"),
                (f.homeName ?? "?").Named("HOME")).Resolve(), Faction.OfPlayer, f.pawn?.Faction, LivingWorldComponent.WorldObjectById(f.homeId));
            // A delivery letter still waiting for this order is of no use now; the letter that is being answered removes itself again, harmlessly.
            foreach (Letter letter in Find.LetterStack.LettersListForReading.ToList())
                if (letter is ChoiceLetter_Commission c && c.figureId == f.id && c.delivery) Find.LetterStack.RemoveLetter(c);
            f.ClearCommission();
        }

        public static void Decline(ChoiceLetter_Commission l)
        {
            if (!l.delivery) return;
            Figure f = Figures.ById(l.figureId);
            if (IsCurrent(l, f)) Disappoint(f); // not when the order already lapsed, or a new one replaced it
        }

        private static void Deliver(Figure f, Settlement home, Map map)
        {
            if (CountOn(map, f.commissionDef) < f.commissionCount)
            {
                // Early (the order is not due yet): they will come back for it, no harm done.
                if (Find.TickManager.TicksGame < f.commissionDue)
                {
                    Messages.Message("LW_Commission_NotYet".Translate(f.pawn.Named("PAWN"), f.commissionCount.Named("COUNT"), f.commissionDef.label.Named("THING")), f.pawn, MessageTypeDefOf.NeutralEvent, historical: false);
                    return;
                }
                Messages.Message("LW_Commission_Missing".Translate(f.pawn.Named("PAWN"), f.commissionCount.Named("COUNT"), f.commissionDef.label.Named("THING")), f.pawn, MessageTypeDefOf.NegativeEvent);
                Disappoint(f);
                return;
            }
            var letter = (ChoiceLetter_Commission)LetterMaker.MakeLetter(LWLetterDefOf.LW_Commission);
            letter.Label = "LW_Commission_DeliveryLabel".Translate(f.name);
            letter.Text = "LW_Commission_DeliveryText".Translate(f.pawn.Named("PAWN"), f.commissionCount.Named("COUNT"), f.commissionDef.label.Named("THING"), f.commissionPrice.Named("SILVER"));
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
            if (f == null) return;
            if (LivingWorldComponent.WorldObjectById(f.homeId)?.GetComponent<CompSettlementLife>() is CompSettlementLife home)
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
                    : "LW_Handover_LapsesIn".Translate(Mathf.Max(0, f.commissionDue + GenDate.TicksPerDay * DueDays - now).ToStringTicksToPeriod(), f.name.Named("NAME")).Resolve();
                string desc = "LW_Handover_Desc".Translate(f.name.Named("NAME"), town.Label.Named("HOME"), f.commissionCount.Named("COUNT"), f.commissionDef.label.Named("THING"), f.commissionPrice.Named("SILVER")).Resolve() + " " + timing;
                string confirm = "LW_Handover_Confirm".Translate(f.commissionCount.Named("COUNT"), f.commissionDef.label.Named("THING"), town.Label.Named("HOME"), f.name.Named("NAME"), f.commissionPrice.Named("SILVER")).Resolve();
                yield return Handover.Command(label, desc, confirm, () => DeliverAtTown(figureId, orderId, caravan, town), WhyNotAtTown(f, town, caravan));
            }
        }

        /// <summary>Why this order cannot be handed over at this town by this caravan now (null: it can).</summary>
        public static string WhyNotAtTown(Figure f, Settlement town, Caravan caravan)
        {
            if (!f.Alive || f.commissionDef == null) return "LW_Handover_Gone".Translate().Resolve();
            if (town.Destroyed || town.ID != f.homeId) return "LW_Handover_Gone".Translate().Resolve();
            if (town.Faction == null || town.Faction.loadID != f.factionId)
                return "LW_Handover_NotTheirs".Translate(town.Label.Named("HOME"), (LivingWorldComponent.Instance.FactionById(f.factionId)?.Name ?? "?").Named("FACTION"), f.name.Named("NAME")).Resolve();
            if (town.Faction.HostileTo(Faction.OfPlayer)) return "LW_Handover_Gone".Translate().Resolve();
            if (!Handover.Has(caravan, f.commissionDef, f.commissionCount)) return "LW_Handover_Lacking".Translate(TradeRequestUtility.RequestedThingLabel(f.commissionDef, f.commissionCount)).Resolve();
            return null;
        }

        /// <summary>
        /// The caravan hands the goods of the order over to the merchant's town and is paid the silver set aside for it. Everything is checked again here: the
        /// callback may run long after the command was made (the order, the caravan or the town may be other by then).
        /// </summary>
        public static bool DeliverAtTown(int figureId, int orderId, Caravan caravan, Settlement town)
        {
            CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
            if (town == null || !Eligible(life, caravan)) return Refused("LW_Handover_Gone".Translate().Resolve());
            Figure f = Figures.ById(figureId);
            if (f == null || f.commissionId != orderId) return Refused("LW_Handover_Gone".Translate().Resolve());
            string why = WhyNotAtTown(f, town, caravan);
            if (why != null) return Refused(why);
            ThingDef def = f.commissionDef;
            int count = f.commissionCount, price = f.commissionPrice;
            // The reserve set aside at acceptance pays the caravan: the treasury is not touched again and nothing is refunded.
            Handover.Take(caravan, def, count);
            Handover.Pay(caravan, price);
            StatDeliveredAtTown++;
            Settled(f, def, count);
            Messages.Message("LW_Handover_Done".Translate(town.Label.Named("HOME"), count.Named("COUNT"), def.label.Named("THING"), f.name.Named("NAME"), price.Named("SILVER")), town, MessageTypeDefOf.PositiveEvent);
            return true;
        }

        private static bool Refused(string reason)
        {
            Messages.Message(reason, MessageTypeDefOf.RejectInput, historical: false);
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
                if (f.commissionDef == null || f.homeId != life.parent.ID) continue;
                (lines ??= new List<string>()).Add("LW_Inspect_TownOrder".Translate(f.name.Named("NAME"), f.commissionCount.Named("COUNT"), f.commissionDef.label.Named("THING"), f.commissionPrice.Named("SILVER")).Resolve());
            }
            return lines == null ? null : string.Join("\n", lines);
        }

        /// <summary>Daily: an order that is due brings its merchant (their town sends a caravan with them).</summary>
        public static void DailyCheck(LivingWorldComponent comp)
        {
            int now = Find.TickManager.TicksGame;
            Map home = Neighbourhood.Home;
            if (home == null) return;
            foreach (Figure f in comp.figures)
            {
                if (f.commissionDef == null) continue;
                // Their people are gone: no one will send the merchant or take the order.
                if (comp.FactionById(f.factionId) is { defeated: true })
                {
                    End(f);
                    continue;
                }
                if (now < f.commissionDue) continue;
                // Long overdue (the merchant never made it, or the letters were ignored): the order lapses.
                if (now > f.commissionDue + GenDate.TicksPerDay * DueDays)
                {
                    // The goods were waiting and nobody came: no one's fault, the order just lapses.
                    if (CountOn(home, f.commissionDef) >= f.commissionCount) End(f);
                    else Disappoint(f);
                    continue;
                }
                if (now - f.commissionSummoned < GenDate.TicksPerDay * 5 || !f.Available) continue;
                Faction fac = f.pawn.Faction;
                if (fac == null || fac.HostileTo(Faction.OfPlayer)) continue;
                f.commissionSummoned = now;
                var result = Neighbours.Send(IncidentDefOf.TraderCaravanArrival, Bridge.PreferredTradeSource, fac, f.homeId, home, notifyStoryteller: false);
                if (Testing.AutoTest.Active) LWLog.Message($"[commissions] {f.name} of {f.homeName} sent for the order: {result}");
            }
        }

        /// <summary>The goods on the map, forbidden ones too: forbidding is how the colony keeps an order from being used up
        /// (colonists eat ordered meals) until the merchant comes.</summary>
        private static IEnumerable<Thing> Available(Map map, ThingDef def)
        {
            foreach (Thing t in map.listerThings.ThingsOfDef(def))
                if (t.Spawned && !t.Position.Fogged(map) && (t.Faction == null || t.Faction == Faction.OfPlayer)) yield return t;
        }

        public static int CountOn(Map map, ThingDef def) => Available(map, def).Sum(t => t.stackCount);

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
                if (ArchivedOnly || LivingWorldComponent.Instance?.CanAllocate != true)
                {
                    yield return Option_Close;
                    yield break;
                }
                yield return new DiaOption((delivery ? "LW_Commission_Deliver" : "LW_Commission_Accept").Translate(price))
                {
                    action = () =>
                    {
                        // Short of goods during the visit: the letter stays, so they can still be handed over.
                        if (Commissions.Accept(this)) Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return new DiaOption("RejectLetter".Translate())
                {
                    action = () =>
                    {
                        Commissions.Decline(this);
                        Find.LetterStack.RemoveLetter(this);
                    },
                    resolveTree = true,
                };
                yield return Option_Postpone;
            }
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
