using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The player is told what happened to an order (M1-M9): a lapse says so once, with its goods and days, after the refund and the fame cost
    /// that already happen; nothing is said before the lapse or when the save is prepared for removal; a town that changed hands ends the order
    /// with the reason, once; an offer answered after its merchant is gone, or while another order of theirs is
    /// open, is refused with the reason and nothing is touched; the new texts resolve and promise nothing.
    /// Every case must run to its end: one that finds no fixture is a problem, and the cases completed are counted against <see cref="MessagesTotal"/>.
    /// </summary>
    public static partial class CommissionChecks
    {
        private const int MessagesTotal = 9;
        private static int messageCases;

        private static void MessageCases(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            messageCases = 0;
            float treasury0 = fs.treasury;
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            float fame0 = life.fame;
            List<Figure> saved = comp.figures;
            try
            {
                MessageCase("M1", () => LapseMessage(comp, map, fs, home, life, goodsOnMap: true));
                MessageCase("M2", () => LapseMessage(comp, map, fs, home, life, goodsOnMap: false));
                MessageCase("M3", () => LapseSilence(comp, map, fs, home));
                MessageCase("M4", () => AcceptGone(comp, map, fs, home));
                MessageCase("M5", () => AcceptBusy(comp, map, fs, home));
                MessageCase("M6", () => LapseTexts());
                MessageCase("M7", () => AcceptHostileOffer(comp, map, fs, home));
                MessageCase("M8", () => AcceptHostileDelivery(comp, map, fs, home));
                MessageCase("M9", () => TownLostMessage(comp, map, fs, home));
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
                life.fame = fame0;
                fs.treasury = treasury0;
            }
            Expect(messageCases == MessagesTotal, $"messages: {messageCases} of {MessagesTotal} cases completed");
        }

        private static void MessageCase(string name, Func<bool> body)
        {
            try
            {
                if (body()) messageCases++;
            }
            catch (Exception e)
            {
                problems.Add($"commissions: messages: {name}: {e}");
            }
        }

        private static bool MessageSkip(string name, string reason)
        {
            Log.Message($"[LivingWorld:test] commissions: SKIP messages {name}: {reason}");
            return false;
        }

        private static string LapsedText(string name, int count, ThingDef def) =>
            "LW_Commission_Lapsed".Translate(name.Named("NAME"), count.Named("COUNT"), Commissions.Goods(def, count), Commissions.DueDays.Named("DAYS")).Resolve().StripTags();

        private static bool LapseMessage(LivingWorldComponent comp, Map map, FactionState fs, Settlement home, CompSettlementLife life, bool goodsOnMap)
        {
            string label = goodsOnMap ? "M1" : "M2";
            Figure m = NewMerchant(fs.faction, home);
            if (m == null || Take(m, fs, home, map, label) <= 0 || m.commissionDef == null) return MessageSkip(label, "no merchant could take an order");
            ThingDef def = m.commissionDef;
            // The goods-short lapse: the order asks for one more than the map holds (the colony's own stock of it is not ours to remove).
            if (!goodsOnMap) m.commissionCount = CountOnMap(map, def) + 1;
            int count = m.commissionCount, price = m.commissionPrice;
            if (goodsOnMap) BridgeChecks.Stock(map, def, count);
            List<Figure> saved = comp.figures;
            try
            {
                // Only this merchant is on the roster: no other figure's daily check can add a message.
                comp.figures = new List<Figure> { m };
                Figures.ResetCache();
                m.commissionDue = Find.TickManager.TicksGame - GenDate.TicksPerDay * (Commissions.DueDays + 1);
                float treasury = fs.treasury, fame = life.fame;
                using var scope = new MessageScope();
                Commissions.DailyCheck(comp);
                List<Message> seen = scope.Seen;
                string expected = LapsedText(m.name, count, def);
                Expect(SaidOnce(seen, MessageTypeDefOf.NeutralEvent) && SameText(Whole(seen).StripTags(), expected), $"{label}: the lapse was told as {Describe(seen)}, expected one NeutralEvent '{expected}'");
                Expect(m.commissionDef == null, $"{label}: the lapsed order is still open");
                Expect(Mathf.Approximately(fs.treasury, treasury + price), $"{label}: the treasury moved {treasury} -> {fs.treasury}, expected the {price} refunded once");
                float wantFame = goodsOnMap ? fame : Mathf.Clamp(fame - 0.05f, -1f, 1f);
                Expect(Mathf.Approximately(life.fame, wantFame), $"{label}: the town's fame moved {fame} -> {life.fame}, expected {wantFame}");
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
                if (goodsOnMap) RemoveUnits(map, def, Math.Min(count, CountOnMap(map, def)));
                m.ClearCommission();
            }
            return true;
        }

        /// <summary>The merchant's town changes hands while an order is open: the daily check ends it, gives the silver back and says so once.</summary>
        private static bool TownLostMessage(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            Faction owner = home.Faction;
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != owner && !x.IsPlayer && !x.defeated && FactionState.IsSimulated(x));
            if (other == null) return MessageSkip("M9", "no second faction to take the town");
            Figure m = NewMerchant(fs.faction, home);
            if (m == null || Take(m, fs, home, map, "M9") <= 0 || m.commissionDef == null) return MessageSkip("M9", "no merchant could take an order");
            int price = m.commissionPrice;
            float treasury = fs.treasury;
            List<Figure> saved = comp.figures;
            try
            {
                comp.figures = new List<Figure> { m };
                Figures.ResetCache();
                home.SetFaction(other);
                string expected = "LW_Commission_HomeGone".Translate(m.name.Named("NAME"), m.homeName.Named("HOME")).Resolve().StripTags();
                using (var scope = new MessageScope())
                {
                    Commissions.DailyCheck(comp);
                    List<Message> seen = scope.Seen;
                    Expect(SaidOnce(seen, MessageTypeDefOf.NegativeEvent) && SameText(Whole(seen).StripTags(), expected), $"M9: the end of the order was told as {Describe(seen)}, expected one NegativeEvent '{expected}'");
                    Expect(m.commissionDef == null && Mathf.Approximately(fs.treasury, treasury + price), $"M9: order {(m.commissionDef == null ? "ended" : "open")}, treasury {treasury} -> {fs.treasury}, expected the {price} back");
                }
                using (var scope = new MessageScope())
                {
                    Commissions.DailyCheck(comp);
                    Expect(scope.Seen.Count == 0, $"M9: the next day said {Describe(scope.Seen)}");
                }
            }
            finally
            {
                if (home.Faction != owner) home.SetFaction(owner);
                comp.figures = saved;
                Figures.ResetCache();
                m.ClearCommission();
            }
            return true;
        }

        /// <summary>Regression guard (it passes without the fix too): nothing is said before the lapse, and preparing for removal ends the order silently.</summary>
        private static bool LapseSilence(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            Figure m = NewMerchant(fs.faction, home);
            if (m == null || Take(m, fs, home, map, "M3") <= 0 || m.commissionDef == null) return MessageSkip("M3", "no merchant could take an order");
            List<Figure> saved = comp.figures;
            try
            {
                Log.Message("[LivingWorld:test] commissions: messages M3 is a regression guard");
                comp.figures = new List<Figure> { m };
                Figures.ResetCache();
                // Due, nineteen days over, just summoned (so no merchant is sent): the daily check says nothing.
                int now = Find.TickManager.TicksGame;
                m.commissionDue = now - GenDate.TicksPerDay * (Commissions.DueDays - 1);
                m.commissionSummoned = now;
                using (var scope = new MessageScope())
                {
                    Commissions.DailyCheck(comp);
                    Expect(scope.Seen.Count == 0 && m.commissionDef != null, $"M3: before the lapse the daily check said {Describe(scope.Seen)} (order {(m.commissionDef == null ? "ended" : "open")})");
                }
                // Behind shut gates nobody is sent for the goods, and no neighbours come from there.
                CompSettlementLife life = home.GetComponent<CompSettlementLife>();
                (life.sickKind, life.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                try
                {
                    m.commissionSummoned = FactionState.Never;
                    Commissions.DailyCheck(comp);
                    Expect(m.commissionSummoned == FactionState.Never && m.commissionDef != null, "M3: a merchant was sent from a town with shut gates");
                    Expect(!Neighbours.Eligible(life, map), "M3: neighbours may come from a town with shut gates");
                }
                finally { Sickness.Clear(life); }
                // Preparing the save for removal (on this merchant alone: the run's other open order stays) is silent.
                using (var scope = new MessageScope())
                {
                    Commissions.Notify_PreparedForRemoval(comp);
                    Expect(scope.Seen.Count == 0 && m.commissionDef == null, $"M3: preparing for removal said {Describe(scope.Seen)}");
                }
            }
            finally
            {
                comp.figures = saved;
                Figures.ResetCache();
                m.ClearCommission();
            }
            return true;
        }

        private static bool AcceptGone(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            Figure m = NewMerchant(fs.faction, home);
            fs.treasury = Rich;
            ChoiceLetter_Commission offer = m == null ? null : FreshOffer(m, home, map);
            if (offer == null) return MessageSkip("M4", "a rich faction's merchant made no offer");
            string expected = "LW_Commission_OfferGoneFigure".Translate().Resolve();
            try
            {
                // (a) the figure is not on the roster any more.
                offer.figureId = -987654;
                using (var scope = new MessageScope())
                {
                    bool closed = Commissions.Accept(offer);
                    ExpectRefusal(scope, expected, "M4 forgotten merchant");
                    Expect(closed && fs.treasury == Rich, $"M4: a forgotten merchant's offer left the treasury at {fs.treasury} of {Rich} (letter closed {closed})");
                }
                // (b) the figure is dead.
                offer.figureId = m.id;
                m.status = FigureStatus.Dead;
                using (var scope = new MessageScope())
                {
                    bool closed = Commissions.Accept(offer);
                    ExpectRefusal(scope, expected, "M4 dead merchant");
                    Expect(closed && fs.treasury == Rich && m.commissionDef == null, $"M4: a dead merchant's offer set something aside (treasury {fs.treasury}, order {m.commissionDef?.defName ?? "none"}, letter closed {closed})");
                }
            }
            finally
            {
                m.status = FigureStatus.Active;
                Find.LetterStack.RemoveLetter(offer);
                Tidy(new SellRig { Map = map, Fs = fs }, m);
            }
            return true;
        }

        private static bool AcceptBusy(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            FreeRosterRoom(2); // two merchants must both register: never fail on the roster the worlds before left full
            Figure holder = NewMerchant(fs.faction, home);
            Figure other = NewMerchant(fs.faction, home);
            if (holder == null || other == null || Take(holder, fs, home, map, "M5") <= 0 || holder.commissionDef == null) return MessageSkip("M5", "no merchant could take an order");
            ChoiceLetter_Commission second = FreshOffer(other, home, map);
            if (second == null) return MessageSkip("M5", "a second merchant made no offer");
            try
            {
                // A second offer in the holder's name, left unanswered: taking it too would lose the silver set aside for the first.
                second.figureId = holder.id;
                int id = holder.commissionId, price = holder.commissionPrice;
                ThingDef def = holder.commissionDef;
                float treasury = fs.treasury;
                using var scope = new MessageScope();
                bool closed = Commissions.Accept(second);
                ExpectRefusal(scope, "LW_Commission_SellNowBusy".Translate(holder.name.Named("NAME")).Resolve(), "M5 open order");
                Expect(closed, "M5: the busy offer's letter was kept");
                Expect(holder.commissionId == id && holder.commissionPrice == price && holder.commissionDef == def && fs.treasury == treasury, $"M5: the open order changed (id {holder.commissionId} of {id}, reserve {holder.commissionPrice} of {price}, treasury {fs.treasury} of {treasury})");
            }
            finally
            {
                Find.LetterStack.RemoveLetter(second);
                Tidy(new SellRig { Map = map, Fs = fs }, holder);
                Tidy(new SellRig { Map = map, Fs = fs }, other);
            }
            return true;
        }

        private static bool AcceptHostileOffer(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            var rig = new SellRig { Comp = comp, Map = map, Fs = fs, Home = home, Life = home.GetComponent<CompSettlementLife>() };
            Figure m = OnMapMerchant(rig);
            if (m == null) return MessageSkip("M7", "no merchant could be placed on the map");
            fs.treasury = Rich;
            try
            {
                ChoiceLetter_Commission offer = FreshOffer(m, home, map);
                if (offer == null) return MessageSkip("M7", "a rich faction's merchant made no offer");
                Action undo = Antagonise(fs.faction);
                try
                {
                    float treasury = fs.treasury;
                    using (var scope = new MessageScope())
                    {
                        bool closed = Commissions.Accept(offer);
                        Expect(!closed, "M7: the hostile offer's letter was closed");
                        ExpectRefusal(scope, "LW_Commission_AtWar".Translate(m.name.Named("NAME")).Resolve(), "M7: hostile offer");
                        Expect(m.commissionDef == null && fs.treasury == treasury, $"M7: the hostile offer opened an order or moved the treasury ({fs.treasury}, order {m.commissionDef?.defName ?? "none"})");
                    }
                }
                finally
                {
                    undo();
                }
                using (var scope = new MessageScope())
                {
                    bool closed = Commissions.Accept(offer);
                    Expect(closed && m.commissionDef == offer.thing && fs.treasury == Rich - offer.price, $"M7: after peace the offer did not open the order (closed {closed}, order {m.commissionDef?.defName ?? "none"}, treasury {fs.treasury})");
                }
            }
            finally
            {
                Tidy(rig, m);
                LeaveMap(m.pawn);
            }
            return true;
        }

        private static bool AcceptHostileDelivery(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            var rig = new SellRig { Comp = comp, Map = map, Fs = fs, Home = home, Life = home.GetComponent<CompSettlementLife>() };
            Figure m = OnMapMerchant(rig);
            if (m == null) return MessageSkip("M8", "no merchant could be placed on the map");
            ThingDef def = null;
            int count = 0;
            try
            {
                if (Take(m, fs, home, map, "M8") <= 0 || m.commissionDef == null) return MessageSkip("M8", "no merchant could take an order");
                def = m.commissionDef;
                count = m.commissionCount;
                int price = m.commissionPrice;
                BridgeChecks.Stock(map, def, count);
                Visit(m, home, map);
                ChoiceLetter_Commission delivery = Letters(m, delivery: true).FirstOrDefault();
                if (delivery == null) return MessageSkip("M8", "no delivery letter was made");
                string deliveryText = delivery.Text.Resolve();
                Expect(deliveryText.Contains("cheapest") && deliveryText.Contains("forbidden"), "M8: the delivery does not explain which goods are taken");
                Expect(deliveryText.Contains("Order: ") && deliveryText.Contains("\nPayment") && deliveryText.Contains("\nDue")
                    && deliveryText.Contains("\nFill") && deliveryText.Contains("\nIf not") && deliveryText.Contains($"send {m.name} away"),
                    "M8: the delivery letter must carry the five terms lines and what sending the merchant away costs");
                OrderView handover = OrderView.From(m, Find.TickManager.TicksGame);
                handover.termsKind = OrderView.TermsKind.Handover;
                string handoverText = handover.Terms();
                Expect(handoverText.Contains("Going back costs nothing") && handoverText.Contains("one surface colony") && handoverText.Contains("up to 5 points") && !handoverText.Contains("away"),
                    "M8: the handover confirmation must not threaten a loss for going back: " + handoverText);
                float treasury = fs.treasury;
                int silver = Demands.ColonySilver(map), goods = CountOnMap(map, def);
                int orderId = m.commissionId;
                Action undo = Antagonise(fs.faction);
                try
                {
                    using (var scope = new MessageScope())
                    {
                        bool closed = Commissions.Accept(delivery);
                        Expect(!closed, "M8: the hostile delivery's letter was closed");
                        ExpectRefusal(scope, "LW_Commission_AtWar".Translate(m.name.Named("NAME")).Resolve(), "M8: hostile delivery");
                        Expect(m.commissionDef == def && m.commissionId == orderId && fs.treasury == treasury
                            && Demands.ColonySilver(map) == silver && CountOnMap(map, def) == goods, $"M8: the hostile delivery moved goods, silver, treasury or the open order ({Describe(scope.Seen)})");
                    }
                }
                finally
                {
                    undo();
                }
                using (var scope = new MessageScope())
                {
                    bool closed = Commissions.Accept(delivery);
                    Expect(closed && m.commissionDef == null && fs.treasury == treasury
                        && Demands.ColonySilver(map) - silver == price && goods - CountOnMap(map, def) == count, $"M8: after peace the delivery did not pay once and take the order (closed {closed}, silver {Demands.ColonySilver(map) - silver} of {price}, goods {goods - CountOnMap(map, def)} of {count})");
                }
            }
            finally
            {
                Tidy(rig, m, def, count);
                LeaveMap(m.pawn);
            }
            return true;
        }

        private static bool LapseTexts()
        {
            string lapsed = LapsedText("Bo", 5, ThingDefOf.WoodLog);
            string gone = "LW_Commission_OfferGoneFigure".Translate().Resolve();
            string goneDelivery = "LW_Commission_OfferGoneDelivery".Translate().Resolve();
            foreach ((string key, string text) in new[] { ("LW_Commission_Lapsed", lapsed), ("LW_Commission_OfferGoneFigure", gone), ("LW_Commission_OfferGoneDelivery", goneDelivery) })
            {
                Expect(!text.Contains('{') && !text.Contains('}') && !SameText(text, key), $"M6: {key} renders as '{text}'");
            }
            foreach (string promise in new[] { "will", "next visit", "caravan" })
                Expect(lapsed.IndexOf(promise, StringComparison.OrdinalIgnoreCase) < 0, $"M6: the lapse text '{lapsed}' mentions '{promise}'");
            return true;
        }
    }
}
