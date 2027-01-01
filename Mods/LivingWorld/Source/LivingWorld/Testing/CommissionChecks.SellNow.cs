using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Selling a commission on the spot (S1-S3): the offer letter's first choice sells the goods at once when the merchant stands on the colony map
    /// and the map holds them; an open order has a command on the merchant (the reserve pays, once); both re-check everything when answered (the
    /// merchant, the funds, the goods, the part, the letter itself, the room for the silver); a payout that cannot be placed changes nothing;
    /// the letters and messages say who buys what from whom and what it pays the colony.
    /// Every case must run to its end: one that finds no fixture is a problem, and the cases completed are counted against <see cref="SellNowTotal"/>.
    /// </summary>
    public static partial class CommissionChecks
    {
        private const int SellNowTotal = 28;
        private static int sellNowCases;

        private sealed class SellRig
        {
            public LivingWorldComponent Comp;
            public Map Map;
            public FactionState Fs;
            public Settlement Home;
            public CompSettlementLife Life;
            public readonly List<Pawn> Spawned = new List<Pawn>();
        }

        /// <summary>Everything a refused or failed sale must leave as it was.</summary>
        private readonly record struct Books(int Goods, int Silver, int SilverStacks, float Treasury, int Letters, ThingDef Order, int OrderId, int Delivered, int Chronicle);

        private static Books BooksOf(SellRig r, Figure f, ThingDef def)
        {
            List<Thing> silver = r.Map.listerThings.ThingsOfDef(ThingDefOf.Silver);
            return new Books(CountOnMap(r.Map, def), silver.Sum(t => t.stackCount), silver.Count, r.Fs.treasury, Find.LetterStack.LettersListForReading.Count,
                f.commissionDef, f.commissionId, Commissions.StatDelivered, r.Comp.chronicle.entries.Count);
        }

        /// <summary>Runs with an empty live-message list (the game keeps twelve and drops the oldest, so a count cannot tell what is new) and puts the list and the archive back.</summary>
        internal sealed class MessageScope : IDisposable
        {
            private readonly List<Message> live = LiveMessages();
            private readonly List<IArchivable> archive = Find.Archive.ArchivablesListForReading;
            private readonly Message[] savedLive;
            private readonly IArchivable[] savedArchive;

            public MessageScope()
            {
                savedLive = live.ToArray();
                savedArchive = archive.ToArray();
                live.Clear();
            }

            public List<Message> Seen => live.ToList();

            internal void Clear() => live.Clear();

            public void Dispose()
            {
                live.Clear();
                live.AddRange(savedLive);
                archive.Clear();
                archive.AddRange(savedArchive);
            }
        }

        private static string Describe(List<Message> seen) =>
            seen.Count == 0 ? "no message" : string.Join("; ", seen.Select(m => $"{m.def?.defName} '{m.text}'"));

        /// <summary>What was said, in the order it is read: a long text comes as several lines, the first sent last (MessageLines).</summary>
        private static string Whole(List<Message> seen) => string.Join(" ", Enumerable.Reverse(seen).Select(m => m.text));

        /// <summary>One thing was said, with this sound: its further lines have none.</summary>
        private static bool SaidOnce(List<Message> seen, MessageTypeDef def) =>
            seen.Count(m => m.def == def) == 1 && seen.All(m => m.def == def || m.def == MessageTypeDefOf.SilentInput);

        /// <summary>Exactly one refusal was said, with this text.</summary>
        private static void ExpectRefusal(MessageScope scope, string expected, string what)
        {
            List<Message> seen = scope.Seen;
            Expect(SaidOnce(seen, MessageTypeDefOf.RejectInput) && SameText(Whole(seen), expected), $"{what}: the refusal was {Describe(seen)}, expected '{expected}'");
        }

        private static void Case(string name, Func<bool> body)
        {
            try
            {
                if (body()) sellNowCases++;
                else problems.Add($"commissions: sell now: {name}: no fixture for the case (it did not run)");
            }
            catch (Exception e)
            {
                problems.Add($"commissions: sell now: {name}: {e}");
            }
        }

        private static void SellNowCases(LivingWorldComponent comp, Map map, FactionState fs, Settlement home)
        {
            float treasury0 = fs.treasury;
            Action unrelax = Relax(fs.faction);
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            var market = new MarketSnap(life);
            var r = new SellRig { Comp = comp, Map = map, Fs = fs, Home = home, Life = life };
            bool figures = LivingWorldMod.Settings.figures;
            Func<Thing, IntVec3, Map, Action<Thing, int>, bool> placer = Commissions.SilverPlacer;
            sellNowCases = 0;
            try
            {
                SellNowOffers(r);
                SellNowOrders(r);
                SellNowTexts(r);
            }
            catch (Exception e)
            {
                problems.Add("commissions: sell now: " + e);
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
                Commissions.SilverPlacer = placer;
                foreach (Pawn p in r.Spawned) LeaveMap(p);
                unrelax();
                market.Restore();
                fs.treasury = treasury0;
            }
            Expect(sellNowCases == SellNowTotal, $"sell now: {sellNowCases} of {SellNowTotal} cases completed");
        }

        /// <summary>The merchant stands on the colony map (null when their pawn is not of the faction: the case cannot judge them).</summary>
        private static Figure OnMapMerchant(SellRig r)
        {
            Figure f = NewMerchant(r.Fs.faction, r.Home);
            if (f == null || f.pawn.Faction != r.Fs.faction) return null;
            Pawn p = f.pawn;
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(r.Map.Center, r.Map, 8), r.Map);
            r.Spawned.Add(p);
            return f;
        }

        private static void LeaveMap(Pawn p)
        {
            if (p.Spawned) p.DeSpawn();
            if (!p.Dead && !p.Discarded && !Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
        }

        private static string SellNowLabel(int price) => "LW_Commission_SellNow".Translate(price).Resolve();

        private static string TakeLabel(int price) => "LW_Commission_Accept".Translate(price).Resolve();

        private static string ShortText(Map map, ThingDef def, int count) =>
            "LW_Commission_NotEnoughMap".Translate(Commissions.Goods(def, count), CountOnMap(map, def).Named("HAVE"), count.Named("COUNT")).Resolve();

        private static int CountOnMap(Map map, ThingDef def) => Commissions.CountOn(map, def);

        /// <summary>Places goods on the map. The centre is tried first (the ordinary case); a blocked centre is world state, so the trade drop
        /// spot and a few nearby cells are tried before giving up, rather than letting a case fail on wherever the map happened to be free.</summary>
        private static void StockOn(Map map, ThingDef def, int count)
        {
            while (count > 0)
            {
                Thing t = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
                t.stackCount = Math.Min(count, t.def.stackLimit);
                count -= t.stackCount;
                if (!PlaceGoods(t, map)) t.Destroy();
            }
        }

        private static bool PlaceGoods(Thing t, Map map)
        {
            IntVec3[] spots = { map.Center, DropCellFinder.TradeDropSpot(map), CellFinder.RandomClosewalkCellNear(map.Center, map, 12) };
            foreach (IntVec3 cell in spots)
            {
                if (cell.IsValid && GenPlace.TryPlaceThing(t, cell, map, ThingPlaceMode.Near, out Thing placed))
                {
                    placed.SetForbidden(true, warnOnFail: false);
                    return true;
                }
            }
            return false;
        }

        private static List<Message> LiveMessages() => AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");

        private static string OptionLabel(DiaOption o) => o == null ? null : NoticesChecks.DigestChoiceLabel(o);

        private static bool SameText(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static DiaOption SaleOption(ChoiceLetter_Commission l) => l.Choices.FirstOrDefault(o => SameText(OptionLabel(o), SellNowLabel(l.price)));

        private static DiaOption TakeOption(ChoiceLetter_Commission l) => l.Choices.FirstOrDefault(o => SameText(OptionLabel(o), TakeLabel(l.price)));

        /// <summary>A fresh offer from this merchant (they are on the map or not as the case made them).</summary>
        private static ChoiceLetter_Commission FreshOffer(Figure f, Settlement home, Map map)
        {
            Visit(f, home, map);
            return Letters(f, delivery: false).LastOrDefault();
        }

        /// <summary>A fresh offer with its goods in stock on the map, from a merchant who stands there (null, with the problem noted, when the merchant made none).</summary>
        private static ChoiceLetter_Commission StockedOffer(SellRig r, Figure f, int extra = 0)
        {
            r.Fs.treasury = Rich;
            ChoiceLetter_Commission offer = FreshOffer(f, r.Home, r.Map);
            if (offer == null)
            {
                problems.Add("commissions: sell now: a rich faction's merchant made no offer");
                return null;
            }
            StockOn(r.Map, offer.thing, offer.count + extra);
            return offer;
        }

        private static void Tidy(SellRig r, Figure f, ThingDef stocked = null, int count = 0)
        {
            foreach (ChoiceLetter_Commission l in Letters(f, false).Concat(Letters(f, true))) Find.LetterStack.RemoveLetter(l);
            f.ClearCommission();
            if (stocked != null && count > 0) RemoveUnits(r.Map, stocked, Math.Min(count, CountOnMap(r.Map, stocked)));
            r.Fs.treasury = Rich;
        }

        private static readonly Func<Thing, IntVec3, Map, Action<Thing, int>, bool> NoPlacement = (_, _, _, _) => false;

        /// <summary>Puts half of the silver down (merging into a stack there, if the spot has one) and reports failure for the rest.</summary>
        private static bool HalfPlacement(Thing t, IntVec3 spot, Map map, Action<Thing, int> placed)
        {
            Thing half = t.SplitOff(Math.Max(1, t.stackCount / 2));
            GenPlace.TryPlaceThing(half, spot, map, ThingPlaceMode.Near, placed);
            if (!half.Destroyed && !half.Spawned) half.Destroy();
            return false;
        }

        /// <summary>The answer is attempted while the silver cannot be placed (none of it, or half of it): refused with the reason, and nothing has changed.</summary>
        private static void FailsForRoom(string label, Func<Thing, IntVec3, Map, Action<Thing, int>, bool> placer, Action answer, Func<Books> books, int price)
        {
            Books before = books();
            using var scope = new MessageScope();
            Func<Thing, IntVec3, Map, Action<Thing, int>, bool> real = Commissions.SilverPlacer;
            Commissions.SilverPlacer = placer;
            try
            {
                answer();
            }
            finally
            {
                Commissions.SilverPlacer = real;
            }
            Books after = books();
            Expect(after.Equals(before), $"{label}: a payout that could not be placed changed the books: {before} -> {after}");
            ExpectRefusal(scope, "LW_Commission_NoRoom".Translate(price.Named("SILVER")).Resolve(), label);
        }

        private static void SellNowOffers(SellRig r)
        {
            Case("S1 sells", () => S1Sells(r));
            Case("S1 short, unfunded, away", () => S1Absent(r));
            Case("S1 late shortage", () => S1LateShortage(r));
            Case("S1 merchant gone", () => S1Late(r, "gone", f => { LeaveMap(f.pawn); }, f => "LW_Commission_SellNowGone".Translate(f.name.Named("NAME")).Resolve()));
            Case("S1 order busy", () => S1Late(r, "busy", f => { f.commissionDef = ThingDefOf.Silver; f.commissionCount = 1; f.commissionPrice = 1; }, f => "LW_Commission_SellNowBusy".Translate(f.name.Named("NAME")).Resolve()));
            Case("S1 funds gone", () => S1Late(r, "unfunded", f => r.Fs.treasury = 1, f => null));
            Case("S1 once only", () => S1OnceOnly(r));
            Case("S1 part off", () => S1PartOff(r));
            Case("S1 other faction", () => S1OtherFaction(r));
            Case("S1 no room", () => S1NoRoom(r));
            Case("goods did not load", () => GoodsGone(r));
            Case("Take once only", () => TakeOnce(r));
        }

        /// <summary>S1: the merchant is here and the map holds the goods: the first choice sells them now, once, and leaves no order behind.</summary>
        private static bool S1Sells(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            ChoiceLetter_Commission offer = StockedOffer(r, f);
            if (offer == null) return false;
            ThingDef def = offer.thing;
            int count = offer.count, price = offer.price;
            string text = offer.Text.Resolve().StripTags();
            Expect(text.Contains($"{count} {Commissions.LabelFor(def, count)}") && !text.Contains($"x{count}"), $"sell now: the terms do not name the goods as '{count} {Commissions.LabelFor(def, count)}': {text}");
            Expect(NoticesChecks.ShortOrder(text) && text.Contains($"You get {price} silver on delivery.") && text.Contains("Accept within"),
                "sell now: expected a short offer with a payment and a deadline: " + text);
            List<DiaOption> choices = offer.Choices.ToList();
            Expect(choices.Count > 0 && SameText(OptionLabel(choices[0]), SellNowLabel(price)) && !choices[0].disabled, $"sell now: the first choice is '{OptionLabel(choices.FirstOrDefault())}', not the enabled sale (+{price} silver)");
            Expect(choices.Any(c => SameText(OptionLabel(c), TakeLabel(price))) && TakeLabel(price).Contains($"+{price} silver"), "sell now: the Take the order choice is missing or does not carry '+N silver'");
            if (choices.Count == 0 || choices[0].disabled) return true;
            int onMap = CountOnMap(r.Map, def), silver = Demands.ColonySilver(r.Map), delivered = Commissions.StatDelivered;
            float treasury = r.Fs.treasury;
            float stock = r.Life.initialized && Commodities.Of(def) is CommodityDef commodity && commodity.index < r.Life.stock.Length ? r.Life.stock[commodity.index] : -1f;
            using var scope = new MessageScope();
            choices[0].action();
            Expect(CountOnMap(r.Map, def) == onMap - count, $"sell now: the map lost {onMap - CountOnMap(r.Map, def)} of {count} {def.label}");
            Expect(Demands.ColonySilver(r.Map) - silver == price, $"sell now: the colony was paid {Demands.ColonySilver(r.Map) - silver} of {price}");
            Expect(r.Fs.treasury == treasury - price, $"sell now: the treasury went {treasury} -> {r.Fs.treasury}, not down by {price} once");
            Expect(f.commissionDef == null && f.commissionId == -1 && f.commissionPrice == 0, "sell now: an order was left open");
            Expect(Commissions.StatDelivered == delivered + 1, "sell now: the sale was not counted as a delivery");
            if (stock >= 0f) Expect(r.Life.stock[Commodities.Of(def).index] > stock, "sell now: the town's stock did not rise");
            Expect(!Find.LetterStack.LettersListForReading.Contains(offer), "sell now: the offer letter stayed");
            string sold = "LW_Commission_SoldNow".Translate(f.name.Named("NAME"), count.Named("COUNT"), Commissions.Goods(def, count), price.Named("SILVER")).Resolve();
            List<Message> seen = scope.Seen;
            Expect(seen.Any(m => m.def == MessageTypeDefOf.PositiveEvent && SameText(m.text, sold)), $"sell now: the sale was not told as '{sold}' ({Describe(seen)})");
            return true;
        }

        /// <summary>S1, goods short: shown disabled with the shortage; the faction unable to pay or the merchant away: no sale choice, Take the order first.</summary>
        private static bool S1Absent(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            Figure away = NewMerchant(r.Fs.faction, r.Home);
            if (f == null || away == null) return false;
            r.Fs.treasury = Rich;
            ChoiceLetter_Commission shortOffer = FreshOffer(f, r.Home, r.Map);
            if (shortOffer == null) return false;
            shortOffer.count = CountOnMap(r.Map, shortOffer.thing) + 1;
            DiaOption first = shortOffer.Choices.FirstOrDefault();
            string reason = ShortText(r.Map, shortOffer.thing, shortOffer.count);
            Expect(first != null && SameText(OptionLabel(first), SellNowLabel(shortOffer.price)) && first.disabled && SameText(first.disabledReason, reason), $"sell now: short of goods the first choice is '{OptionLabel(first)}', disabled {first?.disabled} ({first?.disabledReason}), expected '{reason}'");
            r.Fs.treasury = shortOffer.price - 1;
            Expect(!shortOffer.Choices.Any(o => SameText(OptionLabel(o), SellNowLabel(shortOffer.price))), "sell now: the sale was offered to a faction that cannot fund it");
            r.Fs.treasury = Rich;
            Tidy(r, f);
            ChoiceLetter_Commission awayOffer = FreshOffer(away, r.Home, r.Map);
            if (awayOffer == null) return false;
            StockOn(r.Map, awayOffer.thing, awayOffer.count);
            List<DiaOption> awayChoices = awayOffer.Choices.ToList();
            Expect(awayChoices.Count > 0 && !awayChoices.Any(o => SameText(OptionLabel(o), SellNowLabel(awayOffer.price))) && SameText(OptionLabel(awayChoices[0]), TakeLabel(awayOffer.price)), "sell now: a merchant who is not on the map was offered a sale");
            Tidy(r, away, awayOffer.thing, awayOffer.count);
            return true;
        }

        /// <summary>S1, the answer comes later and the goods are gone: refused with the reason, nothing moves, the letter stays.</summary>
        private static bool S1LateShortage(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            r.Fs.treasury = Rich;
            ChoiceLetter_Commission late = FreshOffer(f, r.Home, r.Map);
            if (late == null) return false;
            late.count = CountOnMap(r.Map, late.thing) + 1;
            StockOn(r.Map, late.thing, 1);
            DiaOption sale = late.Choices.FirstOrDefault();
            Expect(sale != null && SameText(OptionLabel(sale), SellNowLabel(late.price)) && !sale.disabled, "sell now: the late case was not drawn enabled");
            RemoveUnits(r.Map, late.thing, 1);
            Books before = BooksOf(r, f, late.thing);
            using var scope = new MessageScope();
            sale?.action();
            Expect(BooksOf(r, f, late.thing).Equals(before), "sell now: a refused sale moved something");
            Expect(Find.LetterStack.LettersListForReading.Contains(late), "sell now: a refused sale removed the letter");
            ExpectRefusal(scope, ShortText(r.Map, late.thing, late.count), "sell now: late shortage");
            Tidy(r, f);
            return true;
        }

        /// <summary>S1: something changes after the letter was drawn (the merchant leaves, an order opens, the funds go): the answer is refused with the reason, nothing moves, the letter stays.</summary>
        private static bool S1Late(SellRig r, string label, Action<Figure> change, Func<Figure, string> reason)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            ChoiceLetter_Commission offer = StockedOffer(r, f);
            if (offer == null) return false;
            DiaOption sale = SaleOption(offer);
            Expect(sale != null && !sale.disabled, $"sell now ({label}): the sale was not drawn enabled");
            change(f);
            string expected = reason(f) ?? "LW_Commission_SellNowUnfunded".Translate(f.name.Named("NAME"), offer.count.Named("COUNT"), Commissions.Goods(offer.thing, offer.count)).Resolve();
            Books before = BooksOf(r, f, offer.thing);
            using var scope = new MessageScope();
            sale?.action();
            Expect(BooksOf(r, f, offer.thing).Equals(before), $"sell now ({label}): the refused sale moved something");
            Expect(Find.LetterStack.LettersListForReading.Contains(offer), $"sell now ({label}): the refused sale removed the letter");
            ExpectRefusal(scope, expected, $"sell now ({label})");
            Tidy(r, f, offer.thing, offer.count);
            return true;
        }

        /// <summary>S1, an answered, rejected or expired offer cannot sell again by an option kept from it, and a sold offer cannot be sold twice.</summary>
        private static bool S1OnceOnly(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            string gone = "LW_Commission_OfferGone".Translate().Resolve();
            // Answered: goods and funds for two sales, the same option invoked twice.
            ChoiceLetter_Commission offer = StockedOffer(r, f, extra: 0);
            if (offer == null) return false;
            StockOn(r.Map, offer.thing, offer.count);
            DiaOption sale = SaleOption(offer);
            Expect(sale != null && !sale.disabled, "sell now: once only: the sale was not drawn enabled");
            int onMap = CountOnMap(r.Map, offer.thing), silver = Demands.ColonySilver(r.Map), delivered = Commissions.StatDelivered;
            float treasury = r.Fs.treasury;
            sale?.action();
            Books afterFirst = BooksOf(r, f, offer.thing);
            Expect(afterFirst.Goods == onMap - offer.count && Demands.ColonySilver(r.Map) - silver == offer.price && afterFirst.Treasury == treasury - offer.price && afterFirst.Delivered == delivered + 1, "sell now: once only: the first answer did not sell once");
            using (var scope = new MessageScope())
            {
                sale?.action();
                Expect(BooksOf(r, f, offer.thing).Equals(afterFirst), "sell now: an answered offer sold again");
                ExpectRefusal(scope, gone, "sell now: answered offer");
            }
            RemoveUnits(r.Map, offer.thing, offer.count);
            // Rejected: the option kept from a letter that was removed.
            ChoiceLetter_Commission rejected = StockedOffer(r, f);
            if (rejected == null) return false;
            DiaOption kept = SaleOption(rejected);
            Find.LetterStack.RemoveLetter(rejected);
            Books before = BooksOf(r, f, rejected.thing);
            using (var scope = new MessageScope())
            {
                kept?.action();
                Expect(BooksOf(r, f, rejected.thing).Equals(before), "sell now: a rejected offer sold");
                ExpectRefusal(scope, gone, "sell now: rejected offer");
            }
            Tidy(r, f, rejected.thing, rejected.count);
            // Expired: the letter is still on the stack, its time has run out.
            ChoiceLetter_Commission expired = StockedOffer(r, f);
            if (expired == null) return false;
            DiaOption late = SaleOption(expired);
            expired.disappearAtTick = Find.TickManager.TicksGame - 1;
            before = BooksOf(r, f, expired.thing);
            using (var scope = new MessageScope())
            {
                late?.action();
                Expect(BooksOf(r, f, expired.thing).Equals(before), "sell now: an expired offer sold");
                ExpectRefusal(scope, gone, "sell now: expired offer");
            }
            Tidy(r, f, expired.thing, expired.count);
            return true;
        }

        /// <summary>S1 and the part: a letter drawn with the setting on, answered with it off, is refused with the reason; drawn with it off, it has no sale.</summary>
        private static bool S1PartOff(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            ChoiceLetter_Commission offer = StockedOffer(r, f);
            if (offer == null) return false;
            DiaOption sale = SaleOption(offer);
            Expect(sale != null && !sale.disabled, "sell now: part off: the sale was not drawn enabled");
            bool figures = LivingWorldMod.Settings.figures;
            try
            {
                LivingWorldMod.Settings.figures = false;
                Books before = BooksOf(r, f, offer.thing);
                using (var scope = new MessageScope())
                {
                    sale?.action();
                    Expect(BooksOf(r, f, offer.thing).Equals(before), "sell now: a sale answered with the part off moved something");
                    Expect(Find.LetterStack.LettersListForReading.Contains(offer), "sell now: a sale answered with the part off removed the letter");
                    ExpectRefusal(scope, "LW_Commission_SellNowOff".Translate().Resolve(), "sell now: part off");
                }
                Expect(SaleOption(offer) == null, "sell now: the sale was drawn with the part off");
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
            }
            Tidy(r, f, offer.thing, offer.count);
            return true;
        }

        /// <summary>The merchant's pawn belongs to another people now (not hostile): they do not spend the money of the faction the order is from.</summary>
        private static bool S1OtherFaction(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != null && !x.IsPlayer && x != r.Fs.faction && !x.def.permanentEnemy && !x.defeated);
            if (f == null || other == null) return false;
            ChoiceLetter_Commission offer = StockedOffer(r, f);
            if (offer == null) return false;
            DiaOption sale = SaleOption(offer);
            Expect(sale != null && !sale.disabled, "sell now: other faction: the sale was not drawn enabled");
            Faction was = f.pawn.Faction;
            Action unrelax = Relax(other);
            try
            {
                f.pawn.SetFactionDirect(other);
                Expect(SaleOption(offer) == null, "sell now: the sale was drawn for a merchant of another people");
                Books before = BooksOf(r, f, offer.thing);
                using var scope = new MessageScope();
                sale?.action();
                Expect(BooksOf(r, f, offer.thing).Equals(before), "sell now: a merchant of another people sold");
                ExpectRefusal(scope, "LW_Commission_SellNowGone".Translate(f.name.Named("NAME")).Resolve(), "sell now: other faction");
            }
            finally
            {
                f.pawn.SetFactionDirect(was);
                unrelax();
            }
            Tidy(r, f, offer.thing, offer.count);
            return true;
        }

        /// <summary>The silver cannot be placed (none of it, then half of it): refused, goods, treasury, letter and map silver as they were; with room it sells.</summary>
        private static bool S1NoRoom(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            ChoiceLetter_Commission offer = StockedOffer(r, f);
            if (offer == null) return false;
            DiaOption sale = SaleOption(offer);
            Expect(sale != null && !sale.disabled, "sell now: no room: the sale was not drawn enabled");
            if (sale == null) return false;
            Books Now() => BooksOf(r, f, offer.thing);
            FailsForRoom("sell now: no room (none placed)", NoPlacement, sale.action, Now, offer.price);
            FailsForRoom("sell now: no room (half placed)", HalfPlacement, sale.action, Now, offer.price);
            Expect(Find.LetterStack.LettersListForReading.Contains(offer) && f.commissionDef == null, "sell now: no room: the letter went or an order opened");
            Books before = Now();
            sale.action();
            Books after = Now();
            Expect(after.Goods == before.Goods - offer.count && after.Silver == before.Silver + offer.price && after.Treasury == before.Treasury - offer.price && after.Delivered == before.Delivered + 1
                && !Find.LetterStack.LettersListForReading.Contains(offer), $"sell now: with room again the sale did not go through: {before} -> {after}");
            Tidy(r, f);
            return true;
        }

        /// <summary>An offer whose goods did not load: no sale and no Take; answering it anyway closes it with the reason before the treasury or an id is touched.</summary>
        private static bool GoodsGone(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            ChoiceLetter_Commission offer = StockedOffer(r, f);
            if (offer == null) return false;
            int price = offer.price;
            ThingDef def = offer.thing;
            offer.thing = null;
            List<DiaOption> choices = offer.Choices.ToList();
            Expect(!choices.Any(o => SameText(OptionLabel(o), SellNowLabel(price)) || SameText(OptionLabel(o), TakeLabel(price))), "sell now: an offer for goods that did not load still offers the sale or Take the order");
            Expect(choices.Count > 0, "sell now: an offer for goods that did not load has no way to be closed");
            Books before = BooksOf(r, f, def);
            int ids = r.Comp.IdHighWater;
            using (var scope = new MessageScope())
            {
                Expect(Commissions.Accept(offer), "sell now: an offer for goods that did not load stays open when answered");
                Expect(BooksOf(r, f, def).Equals(before) && r.Comp.IdHighWater == ids && f.commissionDef == null, "sell now: answering an offer for goods that did not load touched the treasury, an id or the order");
                ExpectRefusal(scope, "LW_Commission_GoodsGone".Translate().Resolve(), "sell now: goods did not load");
            }
            using (var scope = new MessageScope())
            {
                Expect(!Commissions.SellNow(offer), "sell now: an offer for goods that did not load was sold");
                ExpectRefusal(scope, "LW_Commission_GoodsGone".Translate().Resolve(), "sell now: goods did not load (sale)");
            }
            Expect(choices.Count == 1 && choices[0].resolveTree, "sell now: an offer for goods that did not load has more than one way out");
            choices[0].action();
            Expect(!Find.LetterStack.LettersListForReading.Contains(offer), "sell now: closing an offer for goods that did not load left it on the stack");
            offer.thing = def;
            Tidy(r, f, def, offer.count);
            return true;
        }

        /// <summary>Take the order from an offer once: the option kept from an offer that was taken or sold cannot take it again.</summary>
        private static bool TakeOnce(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            string gone = "LW_Commission_OfferGone".Translate().Resolve();
            r.Fs.treasury = Rich;
            ChoiceLetter_Commission offer = FreshOffer(f, r.Home, r.Map);
            if (offer == null) return false;
            DiaOption take = TakeOption(offer);
            Expect(take != null && !take.disabled, "take once: the Take the order choice is not there");
            take?.action();
            int orderId = f.commissionId;
            Expect(f.commissionDef == offer.thing && r.Fs.treasury == Rich - offer.price && !Find.LetterStack.LettersListForReading.Contains(offer), "take once: the first answer did not take the order");
            Books after = BooksOf(r, f, offer.thing);
            using (var scope = new MessageScope())
            {
                take?.action();
                Expect(BooksOf(r, f, offer.thing).Equals(after) && f.commissionId == orderId, "take once: a taken offer took the order again");
                ExpectRefusal(scope, gone, "take once");
            }
            Tidy(r, f);
            // Sold: the Take kept from an offer that was sold does not open an order.
            ChoiceLetter_Commission sold = StockedOffer(r, f);
            if (sold == null) return false;
            DiaOption kept = TakeOption(sold);
            SaleOption(sold)?.action();
            Expect(!Find.LetterStack.LettersListForReading.Contains(sold), "take once: the offer was not sold");
            after = BooksOf(r, f, sold.thing);
            using (var scope = new MessageScope())
            {
                kept?.action();
                Expect(BooksOf(r, f, sold.thing).Equals(after) && f.commissionDef == null, "take once: a sold offer was taken");
                ExpectRefusal(scope, gone, "take once (sold)");
            }
            Tidy(r, f);
            return true;
        }

        // ---- S2: the merchant's command ----

        /// <summary>The lines of the menu behind the merchant's one orders command, reached as the player does; null when the merchant has no such command.</summary>
        private static List<FloatMenuOption> OrderLines(Pawn p)
        {
            MerchantOrders.OrdersCommand command = p.GetGizmos().OfType<MerchantOrders.OrdersCommand>().SingleOrDefault();
            if (command == null) return null;
            command.action();
            FloatMenu menu = Find.WindowStack.FloatMenu;
            Find.WindowStack.TryRemove(menu, doCloseSound: false);
            return (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu), "options").GetValue(menu);
        }

        /// <summary>The menu line of a command: its label, and the reason under it when it is disabled.</summary>
        private static string LineOf(Command_Action part) =>
            part.Disabled ? "LW_Orders_NotNow".Translate(part.defaultLabel.Named("ACTION"), part.disabledReason.Named("REASON")).Resolve() : part.defaultLabel;

        /// <summary>The sale's line in the merchant's orders menu, or null.</summary>
        private static FloatMenuOption SaleLine(Pawn p) =>
            Commissions.SellCommand(p) is Command_Action sale ? OrderLines(p)?.SingleOrDefault(o => SameText(o.Label, LineOf(sale))) : null;

        private static string SellCommandLabel(ThingDef def, int count, int price) =>
            "LW_Commission_SellGizmo".Translate(count.Named("COUNT"), Commissions.Goods(def, count), price.Named("SILVER")).Resolve();

        private static Command_Action SellCommand(Pawn p, ThingDef def, int count, int price) =>
            SaleLine(p) != null && Commissions.SellCommand(p) is Command_Action sale && SameText(sale.defaultLabel, SellCommandLabel(def, count, price)) ? sale : null;

        /// <summary>A merchant on the map with an open order and its goods in stock (null when no fixture).</summary>
        private static Figure OrderedMerchant(SellRig r, string label, bool stock = true)
        {
            Figure g = OnMapMerchant(r);
            if (g == null || Take(g, r.Fs, r.Home, r.Map, label) <= 0) return null;
            if (stock) StockOn(r.Map, g.commissionDef, g.commissionCount);
            return g;
        }

        private static void SellNowOrders(SellRig r)
        {
            Case("S2 sells", () => S2Sells(r));
            Case("S2 short", () => S2Short(r));
            Case("S2 worn", () => S2Worn(r));
            Case("S2 none or away", () => S2None(r));
            Case("S2 replaced", () => S2Stale(r, "replaced", g => g.commissionId -= 7, g => "LW_Handover_Gone".Translate().Resolve()));
            Case("S2 settled first", () => S2SettledFirst(r));
            Case("S2 merchant left", () => S2Stale(r, "merchant left", g => LeaveMap(g.pawn), g => "LW_Commission_SellNowGone".Translate(g.name.Named("NAME")).Resolve()));
            Case("S2 downed", () => S2Refused(r, "downed", g =>
            {
                var health = AccessTools.FieldRefAccess<Pawn_HealthTracker, PawnHealthState>("healthState");
                PawnHealthState was = health(g.pawn.health);
                health(g.pawn.health) = PawnHealthState.Down;
                return () => health(g.pawn.health) = was;
            }));
            // Status and host together, as a capture leaves them (vanilla reads the host of a prisoner); set as fields, not through SetGuestStatus, so that the figure is
            // not told of a capture (that ends its order, which this case is about) and nothing else of the pawn changes.
            Case("S2 prisoner", () => S2Refused(r, "prisoner", g =>
            {
                Pawn_GuestTracker guest = g.pawn.guest;
                var host = AccessTools.FieldRefAccess<Pawn_GuestTracker, Faction>("hostFactionInt");
                GuestStatus wasStatus = guest.guestStatusInt;
                Faction wasHost = host(guest);
                guest.guestStatusInt = GuestStatus.Prisoner;
                host(guest) = Faction.OfPlayer;
                return () =>
                {
                    guest.guestStatusInt = wasStatus;
                    host(guest) = wasHost;
                };
            }));
            Case("S2 hostile", () => S2Refused(r, "hostile", g => Antagonise(g.pawn.Faction)));
            Case("S2 other faction", () =>
            {
                Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != null && !x.IsPlayer && x != r.Fs.faction && !x.def.permanentEnemy && !x.defeated);
                return other != null && S2Refused(r, "other faction", g =>
                {
                    Faction was = g.pawn.Faction;
                    Action unrelax = Relax(other);
                    g.pawn.SetFactionDirect(other);
                    return () =>
                    {
                        g.pawn.SetFactionDirect(was);
                        unrelax();
                    };
                });
            });
            Case("faction without def", () => DefLessFaction(r));
            Case("S2 no room", () => S2NoRoom(r));
            Case("delivery letter no room", () => DeliveryNoRoom(r));
            Case("Take message", () => TakeMessage(r));
        }

        /// <summary>A faction made hostile to the colony (fields only); the returned action puts both sides back.</summary>
        private static Action Antagonise(Faction f)
        {
            Faction player = Faction.OfPlayer;
            FactionRelation toPlayer = f.RelationWith(player), fromPlayer = player.RelationWith(f);
            (FactionRelationKind kindTo, int goodwillTo, FactionRelationKind kindFrom, int goodwillFrom) = (toPlayer.kind, toPlayer.baseGoodwill, fromPlayer.kind, fromPlayer.baseGoodwill);
            toPlayer.kind = fromPlayer.kind = FactionRelationKind.Hostile;
            toPlayer.baseGoodwill = fromPlayer.baseGoodwill = -100;
            return () =>
            {
                toPlayer.kind = kindTo;
                toPlayer.baseGoodwill = goodwillTo;
                fromPlayer.kind = kindFrom;
                fromPlayer.baseGoodwill = goodwillFrom;
            };
        }

        /// <summary>S2: an open order, the merchant here, the goods on the map: the merchant's one command (the player's own GetGizmos, its patch replayed too) says so, and its menu sells them; the reserve pays, the treasury is not touched.</summary>
        private static bool S2Sells(SellRig r)
        {
            Figure g = OrderedMerchant(r, "sell order");
            if (g == null) return false;
            ThingDef def = g.commissionDef;
            int count = g.commissionCount, price = g.commissionPrice;
            Visit(g, r.Home, r.Map);
            Expect(Letters(g, delivery: true).Count == 1, "sell order: no delivery letter for the order with the goods in stock");
            ChoiceLetter_Commission deliveryLetter = Letters(g, delivery: true).FirstOrDefault();
            if (deliveryLetter != null)
            {
                string deliverLabel = "LW_Commission_Deliver".Translate(price).Resolve();
                Expect(deliverLabel.Contains($"+{price} silver") && deliveryLetter.Choices.Any(o => SameText(OptionLabel(o), deliverLabel)), "sell order: the delivery letter's sell choice does not carry '+N silver'");
                string deliveryText = deliveryLetter.Text.Resolve();
                Expect(deliveryText.Contains($"{price} silver") && deliveryText.Contains($"{count} {Commissions.LabelFor(def, count)}"), "sell order: the delivery text does not say what is paid for what");
            }
            Pawn pawn = g.pawn;
            // The player's entry point: exactly one command for all orders; another patch's wrapper around a replay of ours adds none.
            IEnumerable<Gizmo> Foreign(IEnumerable<Gizmo> gizmos)
            {
                foreach (Gizmo gizmo in gizmos) yield return gizmo;
            }
            foreach (bool wrapped in new[] { false, true })
            {
                IEnumerable<Gizmo> chain = pawn.GetGizmos();
                if (wrapped) chain = Foreign(chain);
                Patch_Pawn_GetGizmos_Orders.Postfix(pawn, ref chain);
                Patch_Pawn_GetGizmos_Orders.Postfix(pawn, ref chain);
                for (int i = 0; i < 2; i++)
                    Expect(chain.OfType<MerchantOrders.OrdersCommand>().Count() == 1, $"sell order: a replay ({(wrapped ? "around a foreign wrapper" : "direct")}) gave {chain.OfType<MerchantOrders.OrdersCommand>().Count()} orders commands");
            }
            List<Command_Action> shown = pawn.GetGizmos().OfType<Command_Action>().ToList();
            const string readyLabel = "Orders (ready)";
            Expect(shown.OfType<MerchantOrders.OrdersCommand>().Single().defaultDesc == Commissions.SellCommand(pawn).defaultDesc, "the ready command lost the sale details");
            Expect(shown.Count(c => SameText(c.defaultLabel, readyLabel)) == 1, $"sell order: with the goods in stock no command reads '{readyLabel}': {string.Join(" | ", shown.Select(c => c.defaultLabel))}");
            Expect(!shown.Any(c => SameText(c.defaultLabel, SellCommandLabel(def, count, price)) || SameText(c.defaultLabel, "LW_Offer_Gizmo".Translate().Resolve())
                || SameText(c.defaultLabel, "LW_Purchase_Gizmo".Translate().Resolve())), "sell order: one of the three old commands stands beside the orders command");
            FloatMenuOption line = SaleLine(pawn);
            Expect(line is { Disabled: false }, $"sell order: the menu's sale is {(line == null ? "missing" : "disabled: " + line.Label)}");
            Command_Action command = SellCommand(pawn, def, count, price);
            Expect(command != null && !command.Disabled && !command.groupable, $"sell order: the command is {(command == null ? "missing" : command.Disabled ? "disabled (" + command.disabledReason + ")" : "groupable")}");
            Expect(command != null && command.defaultDesc.Contains($"pays {price} silver") && command.defaultDesc.Contains("trade drop spot"), $"sell order: the command's description does not say who pays: {command?.defaultDesc}");
            if (command == null || command.Disabled) return true;
            int onMap = CountOnMap(r.Map, def), silver = Demands.ColonySilver(r.Map);
            float treasury = r.Fs.treasury;
            g.tradedSilver = 0f;
            line?.action?.Invoke();
            var confirmation = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
            Expect(confirmation?.buttonAText == $"Sell (+{price} silver)", "sell order: confirmation must show proceeds");
            Confirm(confirmation);
            Expect(CountOnMap(r.Map, def) == onMap - count, $"sell order: the map lost {onMap - CountOnMap(r.Map, def)} of {count} {def.label}");
            Expect(Demands.ColonySilver(r.Map) - silver == price, $"sell order: the colony was paid {Demands.ColonySilver(r.Map) - silver} of {price}");
            Expect(g.tradedSilver == price, $"sell order: the sale for {price} counts as {g.tradedSilver} silver of trade with the merchant");
            Expect(r.Fs.treasury == treasury, $"sell order: the treasury was touched again ({treasury} -> {r.Fs.treasury})");
            Expect(g.commissionDef == null && g.commissionId == -1, "sell order: the order stayed open");
            Expect(Letters(g, delivery: true).Count == 0, "sell order: the delivery letter of the order stayed");
            Expect(SellCommand(pawn, def, count, price) == null, "sell order: the command stayed after the sale");
            return true;
        }

        /// <summary>S2, the goods are short: the command is disabled with the shortage.</summary>
        private static bool S2Short(SellRig r)
        {
            Figure poor = OrderedMerchant(r, "sell order short", stock: false);
            if (poor == null) return false;
            poor.commissionCount = CountOnMap(r.Map, poor.commissionDef) + 1;
            Command_Action command = SellCommand(poor.pawn, poor.commissionDef, poor.commissionCount, poor.commissionPrice);
            string reason = ShortText(r.Map, poor.commissionDef, poor.commissionCount);
            Expect(command != null && command.Disabled && SameText(command.disabledReason, reason), $"sell order: short of goods the command is {(command == null ? "missing" : command.Disabled ? "disabled (" + command.disabledReason + ")" : "enabled")}, expected disabled '{reason}'");
            Expect(SaleLine(poor.pawn) is { Disabled: true } line && line.Label.Contains(reason), $"sell order: short of goods the menu's sale does not say '{reason}': {SaleLine(poor.pawn)?.Label ?? "missing"}");
            string label = "LW_Orders_Gizmo".Translate(poor.name.Named("NAME")).Resolve();
            Expect(poor.pawn.GetGizmos().OfType<MerchantOrders.OrdersCommand>().All(c => SameText(c.defaultLabel, label)), $"sell order: short of goods the merchant's command does not read '{label}'");
            Tidy(r, poor);
            return true;
        }

        /// <summary>
        /// S2, ordered meals that lie outdoors wear below what a merchant takes. The stock the plan normal keeps must outlast the hour until its next
        /// look (a stack at the limit, one meal eaten). Where the goods do fall short the colony loses nothing: no letter, the order and its silver stay,
        /// and the same merchant buys on the spot once there are sound meals.
        /// </summary>
        private static bool S2Worn(SellRig r)
        {
            Figure g = OrderedMerchant(r, "worn stock", stock: false);
            if (g == null) return false;
            ThingDef meal = ThingDefOf.MealSimple;
            g.commissionDef = meal;
            g.commissionCount = 10;
            int count = g.commissionCount, price = g.commissionPrice;
            void Wear(int below)
            {
                foreach (Thing t in r.Map.listerThings.ThingsOfDef(meal)) t.HitPoints = Math.Min(t.HitPoints, (int)Math.Ceiling(0.9f * t.MaxHitPoints) - below);
            }
            RemoveUnits(r.Map, meal, CountOnMap(r.Map, meal));
            StockOn(r.Map, meal, count);
            Wear(0);
            Expect(CountOnMap(r.Map, meal) == count, $"worn stock: {CountOnMap(r.Map, meal)} of {count} meals at the limit count");
            BridgeChecks.KeepInStock(r.Map, meal, count);
            foreach (Thing t in r.Map.listerThings.ThingsOfDef(meal)) t.HitPoints--;
            if (CountOnMap(r.Map, meal) > 0) RemoveUnits(r.Map, meal, 1);
            Visit(g, r.Home, r.Map);
            Expect(Letters(g, delivery: true).Count == 1, $"worn stock: an hour after the test looked after the goods the merchant does not collect them: {BridgeChecks.StockReport(r.Map, meal)}");
            foreach (ChoiceLetter_Commission l in Letters(g, delivery: true)) Find.LetterStack.RemoveLetter(l);

            Wear(1);
            float treasury = r.Fs.treasury;
            int orderId = g.commissionId;
            using (var scope = new MessageScope())
            {
                Visit(g, r.Home, r.Map);
                string notYet = "LW_Commission_NotYet".Translate(g.pawn.Named("PAWN"), count.Named("COUNT"), Commissions.Goods(meal, count)).Resolve().StripTags();
                Expect(SaidOnce(scope.Seen, MessageTypeDefOf.NeutralEvent) && SameText(Whole(scope.Seen), notYet), $"worn stock: told as {Describe(scope.Seen)}, expected '{notYet}'");
            }
            Expect(Letters(g, delivery: true).Count == 0 && g.commissionDef == meal && g.commissionId == orderId && g.commissionPrice == price && r.Fs.treasury == treasury,
                "worn stock: a merchant who found only worn meals gave a letter, or the order or its silver changed");
            StockOn(r.Map, meal, count);
            int silver = Demands.ColonySilver(r.Map);
            Expect(Commissions.SellOrder(g.id, orderId) && Demands.ColonySilver(r.Map) - silver == price && g.commissionDef == null && r.Fs.treasury == treasury,
                $"worn stock: with sound meals the same merchant paid {Demands.ColonySilver(r.Map) - silver} of {price}");
            foreach (Thing t in r.Map.listerThings.ThingsOfDef(meal).ToList()) t.Destroy();
            Tidy(r, g);
            return true;
        }

        /// <summary>S2, no open order, or the merchant away: no command.</summary>
        private static bool S2None(SellRig r)
        {
            Figure idle = OnMapMerchant(r);
            if (idle == null) return false;
            Expect(SaleLine(idle.pawn) == null, "sell order: a merchant with no order has a sale in the menu");
            if (Take(idle, r.Fs, r.Home, r.Map, "sell order away") <= 0) return false;
            Expect(SaleLine(idle.pawn) != null, "sell order: the merchant with an open order has no sale in the menu");
            LeaveMap(idle.pawn);
            Expect(!idle.pawn.GetGizmos().OfType<MerchantOrders.OrdersCommand>().Any(), "sell order: a merchant off the map has the orders command");
            Tidy(r, idle);
            return true;
        }

        /// <summary>S2, the callback is old: the order changed after the confirmation opened; refused with the reason, nothing moves.</summary>
        private static bool S2Stale(SellRig r, string label, Action<Figure> change, Func<Figure, string> reason)
        {
            Figure stale = OrderedMerchant(r, "sell order " + label);
            if (stale == null) return false;
            ThingDef def = stale.commissionDef;
            int count = stale.commissionCount, price = stale.commissionPrice, orderId = stale.commissionId;
            Command_Action command = SellCommand(stale.pawn, def, count, price);
            Dialog_MessageBox dialog = command == null ? null : OpenDialog(command);
            Expect(dialog != null, $"sell order ({label}): the confirmation did not open");
            change(stale);
            Books before = BooksOf(r, stale, def);
            int silver = Demands.ColonySilver(r.Map);
            using var scope = new MessageScope();
            Confirm(dialog);
            Expect(BooksOf(r, stale, def).Equals(before) && Demands.ColonySilver(r.Map) == silver, $"sell order ({label}): a callback for an order that changed moved something");
            ExpectRefusal(scope, reason(stale), $"sell order ({label})");
            stale.commissionId = orderId;
            Tidy(r, stale, def, count);
            return true;
        }

        /// <summary>S2, the order is settled by the delivery letter before the old confirmation is answered.</summary>
        private static bool S2SettledFirst(SellRig r)
        {
            Figure g = OrderedMerchant(r, "sell order settled first");
            if (g == null) return false;
            ThingDef def = g.commissionDef;
            int count = g.commissionCount, price = g.commissionPrice;
            Visit(g, r.Home, r.Map);
            ChoiceLetter_Commission delivery = Letters(g, delivery: true).FirstOrDefault();
            Command_Action command = SellCommand(g.pawn, def, count, price);
            Dialog_MessageBox dialog = command == null ? null : OpenDialog(command);
            Expect(delivery != null && dialog != null, "sell order (settled first): no delivery letter or confirmation");
            if (delivery == null || dialog == null) return false;
            Expect(Commissions.Accept(delivery), "sell order (settled first): the delivery did not settle");
            Find.LetterStack.RemoveLetter(delivery);
            StockOn(r.Map, def, count);
            Books before = BooksOf(r, g, def);
            using var scope = new MessageScope();
            Confirm(dialog);
            Expect(BooksOf(r, g, def).Equals(before), "sell order (settled first): the old confirmation sold the goods again");
            ExpectRefusal(scope, "LW_Handover_Gone".Translate().Resolve(), "sell order (settled first)");
            Tidy(r, g, def, count);
            return true;
        }

        /// <summary>S2, the merchant cannot trade now (downed, a prisoner, hostile people, another people): no command, and the confirmation opened before is refused.</summary>
        private static bool S2Refused(SellRig r, string label, Func<Figure, Action> impose)
        {
            Figure g = OrderedMerchant(r, "sell order " + label);
            if (g == null) return false;
            ThingDef def = g.commissionDef;
            int count = g.commissionCount, price = g.commissionPrice;
            Command_Action command = SellCommand(g.pawn, def, count, price);
            Dialog_MessageBox dialog = command == null ? null : OpenDialog(command);
            Expect(command != null && !command.Disabled && dialog != null, $"sell order ({label}): the command was not drawn enabled");
            Action undo = impose(g);
            try
            {
                Expect(Commissions.SellCommand(g.pawn) == null && SaleLine(g.pawn) == null, $"sell order ({label}): the sale is there for a merchant who cannot trade");
                Books before = BooksOf(r, g, def);
                using var scope = new MessageScope();
                Confirm(dialog);
                Expect(BooksOf(r, g, def).Equals(before), $"sell order ({label}): the confirmation sold to a merchant who cannot trade");
                ExpectRefusal(scope, "LW_Commission_SellNowGone".Translate(g.name.Named("NAME")).Resolve(), $"sell order ({label})");
            }
            finally
            {
                undo();
            }
            Expect(SellCommand(g.pawn, def, count, price) is { Disabled: false }, $"sell order ({label}): the command did not come back when the merchant could trade again");
            Tidy(r, g, def, count);
            return true;
        }

        /// <summary>A merchant whose people lost their def (their mod is gone): the offer's sale and the order's command are not there and the answer is refused, nothing throws.</summary>
        private static bool DefLessFaction(SellRig r)
        {
            Figure f = OnMapMerchant(r);
            if (f == null) return false;
            ChoiceLetter_Commission offer = StockedOffer(r, f);
            if (offer == null) return false;
            ThingDef def = offer.thing;
            Faction was = f.pawn.Faction;
            f.pawn.SetFactionDirect(new Faction());
            try
            {
                Expect(Commissions.SellNowOption(offer) == null, "faction without def: the offer still has its sale choice");
                using var scope = new MessageScope();
                Expect(!Commissions.SellNow(offer), "faction without def: the offer was sold");
                ExpectRefusal(scope, "LW_Commission_SellNowGone".Translate(f.name.Named("NAME")).Resolve(), "faction without def");
                f.commissionDef = def;
                f.commissionCount = offer.count;
                Expect(Commissions.SellCommand(f.pawn) == null, "faction without def: the merchant has the sale command");
                f.commissionDef = null;
            }
            finally
            {
                f.pawn.SetFactionDirect(was);
            }
            Tidy(r, f, def, offer.count);
            return true;
        }

        /// <summary>S2 and the silver that cannot be placed.</summary>
        private static bool S2NoRoom(SellRig r)
        {
            Figure g = OrderedMerchant(r, "sell order no room");
            if (g == null) return false;
            ThingDef def = g.commissionDef;
            int count = g.commissionCount, price = g.commissionPrice;
            Books Now() => BooksOf(r, g, def);
            Command_Action command = SellCommand(g.pawn, def, count, price);
            Expect(command != null && !command.Disabled, "sell order (no room): the command was not drawn enabled");
            if (command == null) return false;
            FailsForRoom("sell order (none placed)", NoPlacement, () => Confirm(OpenDialog(command)), Now, price);
            FailsForRoom("sell order (half placed)", HalfPlacement, () => Confirm(OpenDialog(command)), Now, price);
            Expect(g.commissionDef == def, "sell order (no room): the order closed");
            Books before = Now();
            Confirm(OpenDialog(command));
            Books after = Now();
            Expect(after.Goods == before.Goods - count && after.Silver == before.Silver + price && after.Treasury == before.Treasury && g.commissionDef == null, $"sell order (no room): with room again the sale did not go through: {before} -> {after}");
            Tidy(r, g);
            return true;
        }

        /// <summary>The return-visit delivery letter and the silver that cannot be placed: the letter stays, the order stays open, the goods stay.</summary>
        private static bool DeliveryNoRoom(SellRig r)
        {
            Figure g = OrderedMerchant(r, "delivery no room");
            if (g == null) return false;
            ThingDef def = g.commissionDef;
            int count = g.commissionCount, price = g.commissionPrice;
            Visit(g, r.Home, r.Map);
            ChoiceLetter_Commission delivery = Letters(g, delivery: true).FirstOrDefault();
            DiaOption deliver = delivery?.Choices.FirstOrDefault(o => SameText(OptionLabel(o), "LW_Commission_Deliver".Translate(price).Resolve()));
            Expect(deliver != null && !deliver.disabled, "delivery (no room): no enabled delivery choice");
            if (deliver == null) return false;
            Books Now() => BooksOf(r, g, def);
            FailsForRoom("delivery (none placed)", NoPlacement, deliver.action, Now, price);
            FailsForRoom("delivery (half placed)", HalfPlacement, deliver.action, Now, price);
            Expect(Find.LetterStack.LettersListForReading.Contains(delivery) && g.commissionDef == def, "delivery (no room): the letter went or the order closed");
            Books before = Now();
            deliver.action();
            Books after = Now();
            Expect(after.Goods == before.Goods - count && after.Silver == before.Silver + price && after.Treasury == before.Treasury && g.commissionDef == null && !Find.LetterStack.LettersListForReading.Contains(delivery), $"delivery (no room): with room again the delivery did not go through: {before} -> {after}");
            Tidy(r, g);
            return true;
        }

        /// <summary>S3: taking the order says what was taken in one historical message; "while here" only when the merchant is on a colony map, the caravan only when the town takes one.</summary>
        private static bool TakeMessage(SellRig r)
        {
            foreach (bool here in new[] { true, false })
            {
                Figure taker = here ? OnMapMerchant(r) : NewMerchant(r.Fs.faction, r.Home);
                if (taker == null) return false;
                r.Fs.treasury = Rich;
                ChoiceLetter_Commission offer = FreshOffer(taker, r.Home, r.Map);
                if (offer == null) return false;
                using var scope = new MessageScope();
                Expect(Commissions.Accept(offer) && taker.commissionDef == offer.thing, "take message: taking the order failed");
                string head = "LW_Commission_Taken".Translate(taker.name.Named("NAME"), offer.count.Named("COUNT"), Commissions.Goods(offer.thing, offer.count), offer.price.Named("SILVER"),
                    Commissions.DueDays.Named("DAYS"), "|".Named("ROUTES")).Resolve();
                // The message text is plain (the tags of the colored date went when the tagged text became the message's string): both sides are compared without them.
                head = ColoredText.StripTags(head);
                head = head.Substring(0, head.IndexOf('|'));
                List<Message> seen = scope.Seen;
                // A long text comes as several lines, the first sent last (MessageLines): one of them carries the sound, all are kept in the history.
                Message taken = seen.Count > 0 && seen.Count(m => m.def == MessageTypeDefOf.PositiveEvent) == 1 && seen.All(m => Find.Archive.Contains(m)) ? seen[seen.Count - 1] : null;
                string whole = ColoredText.StripTags(Whole(seen));
                Expect(taken != null && taken.def == MessageTypeDefOf.PositiveEvent && whole.StartsWith(head, StringComparison.OrdinalIgnoreCase),
                    $"take message ({(here ? "here" : "away")}): taking the order said {Describe(seen)}, expected a historical '{head}…'");
                string said = whole;
                Expect(said.Contains("LW_Commission_RouteVisit".Translate(taker.pawn.Named("PAWN")).Resolve()), $"take message ({(here ? "here" : "away")}): the next visit is not named: {said}");
                Expect(said.Contains("LW_Commission_RouteHere".Translate(taker.pawn.Named("PAWN")).Resolve()) == here, $"take message ({(here ? "here" : "away")}): 'while here' is {(here ? "missing" : "there for a merchant who is not")}: {said}");
                bool town = Commissions.TownHandoverOpen(taker, taker.commissionDef, out _, out Settlement settlement);
                Expect(said.Contains("LW_Commission_RouteCaravan".Translate((taker.homeName ?? settlement?.Label ?? "?").Named("HOME")).Resolve()) == town, $"take message ({(here ? "here" : "away")}): the caravan route is {(town ? "missing" : "there although the town takes no caravan")}: {said}");
                Tidy(r, taker);
            }
            return true;
        }

        // ---- Texts ----

        /// <summary>The count and the goods in one wording: plural where English needs it, a mass good as it is.</summary>
        private static bool SellNowTexts(SellRig r)
        {
            Case("plural goods", () =>
            {
                if (LanguageDatabase.activeLanguage != LanguageDatabase.defaultLanguage) return true; // the wording is English's
                ThingDef Named(string defName) => DefDatabase<ThingDef>.GetNamedSilentFail(defName);
                // Every good a commodity can order, at the count it is ordered in (Commodities.xml), and a few other counts.
                (string defName, int count, string expected)[] wanted =
                {
                    ("MealSimple", 10, "simple meals"), ("Pemmican", 60, "pemmican"), ("MedicineHerbal", 10, "herbal medicines"), ("MedicineIndustrial", 6, "medicines"),
                    ("Cloth", 40, "cloth"), ("WoodLog", 120, "wood"), ("Steel", 60, "steel"), ("ComponentIndustrial", 5, "components"), ("MeleeWeapon_Spear", 2, "spears"),
                    ("Gun_BoltActionRifle", 2, "bolt-action rifles"), ("Apparel_TribalA", 3, "tribalwear"), ("Apparel_Parka", 2, "parkas"), ("Beer", 25, "beers"),
                    ("SmokeleafJoint", 12, "smokeleaf joints"), ("Gold", 25, "gold"), ("Jade", 30, "jade"),
                    ("MealSimple", 1, "simple meal"), ("ComponentIndustrial", 1, "component"), ("Apparel_TribalA", 1, "tribalwear"), ("Gold", 12, "gold"), ("Apparel_Parka", 3, "parkas"),
                };
                foreach (CommodityDef commodity in Commodities.All)
                    foreach (CommissionGood good in commodity.commissionGoods ?? new List<CommissionGood>())
                        // Goods of other mods are theirs to word; the game's own are pinned here.
                        Expect(good.thing == null || good.thing.modContentPack?.IsOfficialMod != true || wanted.Any(w => w.defName == good.thing.defName && w.count == good.count), $"plural goods: {good.thing?.defName} x{good.count} of {commodity.defName} is not pinned");
                foreach ((string defName, int count, string expected) in wanted)
                {
                    ThingDef def = Named(defName);
                    if (def == null) return false;
                    string got = Commissions.LabelFor(def, count);
                    Expect(SameText(got, expected), $"plural goods: {count} {defName} reads '{count} {got}', expected '{count} {expected}'");
                }
                return true;
            });
            return true;
        }
    }
}
