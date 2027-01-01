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
    internal static partial class NoticesChecks
    {
        internal static CommodityDef AidGood => DefDatabase<CommodityDef>.GetNamed("LW_Food");
        private static string Lead(string text) => text.Split("\n\n")[0];

        internal static bool ShortOrder(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string plain = text.StripTags();
            string[] lines = plain.Split('\n');
            return lines.Length is >= 4 and <= 6 && lines[0].Length > 0 && lines[1].Length == 0
                && lines.Skip(2).All(line => line.Length > 0) && !plain.Contains('{') && !plain.Contains("LW_")
                && plain.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length <= 45;
        }

        static partial void RegisterTerms()
        {
            string[] problems = { "notices terms: the midpoint reload did not run the checks" };
            AutoTest.AfterReload.Add(() => problems = CheckTerms());
            AutoTest.Checks.Add(() => problems);
        }

        internal static ChoiceLetter AidReceipt(CompSettlementLife life, AidRequest request, int now)
        {
            AidRequests.SendLetter(request, life, famine: false, now);
            return Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Last(l => l.def == LetterDefOf.NeutralEvent
                && l.lookTargets.PrimaryTarget.WorldObject == life.Settlement
                && l.Label == "LW_AidLabel".Translate(life.Settlement.Label));
        }

        private static string[] CheckTerms()
        {
            var problems = new List<string>();
            void Expect(bool ok, string what) { if (!ok) problems.Add("notices terms: " + what); }
            using var random = Rand.Block(0);
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                CompSettlementLife life = AgencyChecks.TradeMemoryFixture.FindTown(s =>
                    GenDate.LocalTicksOffsetFromLongitude(Find.WorldGrid.LongLatOf(s.Tile).x) != 0)
                    ?? throw new InvalidOperationException("no trade town outside the zero-offset time zone");
                Settlement town = life.Settlement;
                int now = Find.TickManager.TicksGame, day = GenDate.TicksPerDay;
                var location = Find.WorldGrid.LongLatOf(town.Tile);
                long deadline = (GenTicks.TicksAbs / day + 15L) * day - (GenDate.LocalTicksOffsetFromLongitude(location.x) > 0 ? 1 : 0);
                string localDate = GenDate.DateFullStringAt(deadline, location);
                Expect(localDate != GenDate.DateFullStringAt(deadline, Vector2.zero), "the fixture needs a different date at zero longitude");
                var request = new AidRequest { settlementId = town.ID, issuerFactionId = town.Faction.loadID, settlementName = town.Label, commodity = AidGood,
                    wanted = 300, deadlineTicks = now + (int)(deadline - GenTicks.TicksAbs) };
                var archive = Find.Archive.ArchivablesListForReading;
                IArchivable[] archived = archive.ToArray();
                var messages = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
                Message[] liveMessages = messages.ToArray();
                var ids = Find.UniqueIDsManager;
                var messageId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextMessageID");
                var letterId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextLetterID");
                var worldObjectId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextWorldObjectID");
                var fixtureIds = (messageId(ids), letterId(ids), worldObjectId(ids));
                var speed = Find.TickManager.CurTimeSpeed;
                var market = new CommissionChecks.MarketSnap(life);
                var old = (life.consumptionPerCapita, life.fairUntilTicks, life.LastTrade, comp.aidRequests, comp.lastAidRequestTick);
                try
                {
                    using var trade = new AgencyChecks.TradeMemoryFixture(life);
                    life.consumptionPerCapita = new float[Commodities.Count];
                    life.consumptionPerCapita[AidGood.index] = 1f;
                    life.producedDaily = new float[Commodities.Count];
                    life.importsDaily = new float[Commodities.Count];
                    life.stock[AidGood.index] = 0;
                    LivingWorldMod.Stored.marketPrices = true;
                    life.fame = 0;
                    life.fairUntilTicks = now;
                    Expect(life.PriceFactor(AidGood) == 2.5f, "expected raw scarcity of 2.5");
                    string plain = AidReceipt(life, request, now).Text.Resolve();
                    Expect(ShortOrder(plain) && Lead(plain).StartsWith(town.Label) && Lead(plain).Contains("needs 300 silver worth of food."),
                        "the short plea must lead with the town, amount and commodity: " + plain);
                    Expect(plain.Contains($"Due by {localDate}.") && plain.Contains("About +12 goodwill when filled.")
                        && plain.Contains("Sell to the town or its traders."), "missing local deadline, reward or buyer");
                    string estimate = Mathf.Pow(2.5f, 0.75f).ToString("F2");
                    Expect(plain.Contains($"Price when sent · about ×{estimate} the usual price"), "missing estimate at issue");
                    Log.Message("[LivingWorld:test] notices aid receipt: " + plain.StripTags().Replace('\n', ' '));
                    LivingWorldMod.Stored.marketPrices = false;
                    string unpriced = AidReceipt(life, request, now).Text.Resolve();
                    Expect(ShortOrder(unpriced) && !unpriced.Contains("×") && unpriced.Contains("Nothing counts while")
                        && !unpriced.Contains("goodwill"), "pricing off must omit the estimate and aid credit");
                    LivingWorldMod.Stored.marketPrices = true;
                    life.fame = 1;
                    life.fairUntilTicks = now + day;
                    request.delivered = 299.996f;
                    ChoiceLetter modified = AidReceipt(life, request, now);
                    string text = modified.Text.Resolve();
                    Expect(modified.relatedFaction == town.Faction, "missing aid receipt faction");
                    Expect(text.Contains("×" + (Mathf.Pow(2.5f, 0.75f) * 1.08f * 1.1f).ToString("F2")), "aid estimate omits fame or fair");
                    Expect(text.Contains($"less than {0.01f:F2} silver worth of") && text.Contains($"Due by {localDate}."),
                        "the request must show the positive sub-cent remainder and local deadline");

                    request.delivered = 0;
                    comp.aidRequests = new() { request };
                    comp.lastAidRequestTick = now;
                    CheckAidSales(comp, life, request, trade, now, Expect);

                    life.consumptionPerCapita[request.commodity.index] = 0f;
                    life.consumptionPerCapita[AidGood.index] = 1f;
                    life.producedDaily[AidGood.index] = life.stock[AidGood.index] = 0f;
                    var commissionGoods = AidGood.commissionGoods;
                    ChoiceLetter_Commission offer;
                    Figure merchant;
                    try
                    {
                        AidGood.commissionGoods = commissionGoods.Where(g => g.thing == ThingDefOf.MealSimple).ToList();
                        offer = CommissionChecks.FundedTermsOffer(life, out merchant)
                            ?? throw new InvalidOperationException("the original owner issued no commission offer");
                    }
                    finally { AidGood.commissionGoods = commissionGoods; }
                    text = offer.Text.RawText;
                    Expect(!NestedTags.In(text) && text.Contains("<color="), "a colour inside the same colour, or no colour at all: " + text);
                    text = offer.Text.Resolve().StripTags();
                    bool Has(string part) => text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
                    Expect(offer.thing == ThingDefOf.MealSimple && Has($"{offer.count} {Commissions.LabelFor(offer.thing, offer.count)}")
                        && Has($"You get {offer.price} silver on delivery."), "missing the counted goods or payout");
                    Expect(ShortOrder(text) && Has("Breaking the deal costs up to 5") && Has(town.Label), "missing concise penalty: " + text);
                    Expect(Has("accept within " + day.ToStringTicksToPeriod(allowSeconds: false)) && offer.disappearAtTick == now + day, "missing one-day acceptance window");
                    Expect(Has($"due {Commissions.DueDays} days after acceptance"), "missing due interval");
                    Log.Message("[LivingWorld:test] notices commission offer: " + text.Replace('\n', ' '));
                    comp.figures.Add(merchant);
                    FactionState payer = comp.ExistingStateFor(town.Faction);
                    float treasury = payer.treasury;
                    int nextId = comp.IdHighWater;
                    try
                    {
                        payer.treasury = 100000;
                        Expect(Commissions.Accept(offer) && merchant.commissionDue == now + Commissions.DueDays * day, "acceptance did not start the due interval");
                    }
                    finally
                    {
                        comp.figures.Remove(merchant);
                        payer.treasury = treasury;
                        AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(comp, nextId);
                    }

                    Faction owner = town.Faction;
                    Faction friendly = Find.FactionManager.AllFactionsListForReading.First(f => f != owner && !f.IsPlayer && !f.HostileTo(Faction.OfPlayer) && FactionState.IsSimulated(f));
                    merchant.ClearCommission();
                    town.SetFaction(friendly);
                    try
                    {
                        var captured = CommissionChecks.FundedTermsOffer(life, out _, merchant);
                        Expect(captured == null, "friendly takeover produced a new offer from the former owner");
                        Expect(!Commissions.TownHandoverOpen(merchant, merchant.commissionDef, out var issuer, out var target) && issuer == owner && target == town,
                            "friendly takeover left the former owner's handover open");
                    }
                    finally { town.SetFaction(owner); }
                }
                finally
                {
                    (life.consumptionPerCapita, life.fairUntilTicks, life.LastTrade, comp.aidRequests, comp.lastAidRequestTick) = old;
                    market.Restore();
                    archive.Clear();
                    archive.AddRange(archived);
                    messages.Clear();
                    messages.AddRange(liveMessages);
                    (messageId(ids), letterId(ids), worldObjectId(ids)) = fixtureIds;
                    Find.TickManager.CurTimeSpeed = speed;
                }
            }
            catch (Exception e) { problems.Add("notices terms fixture: " + e); }
            Log.Message($"[LivingWorld:test] notices terms: {problems.Count} problems after midpoint reload");
            return problems.ToArray();
        }

        private static void CheckAidSales(LivingWorldComponent comp, CompSettlementLife life, AidRequest request,
            AgencyChecks.TradeMemoryFixture trade, int now, Action<bool, string> expect)
        {
            const int count = 2;
            ChoiceLetter original = null;
            float initialEstimate = 0f, initialPrice = 0f, credit = 0f;
            expect(trade.Run("partial aid sale", d => d.Exchanged && d.SaleHeld && d.Sale.stackCount == count
                && !request.done && Mathf.Approximately(request.delivered, credit), d =>
                {
                    request.commodity = Commodities.Of(d.Sale.def);
                    life.consumptionPerCapita[request.commodity.index] = 1f;
                    life.stock[request.commodity.index] = 0f;
                    initialEstimate = MarketTrade.PlayerFactorAt(life, request.commodity, playerBuys: false);
                    original = AidReceipt(life, request, now);
                    credit = d.Sale.MarketValue * count;
                    initialPrice = d.Sell(count).GetPriceFor(TradeAction.PlayerSells);
                }, records: null, report: false), "a partial sale did not credit goods value");

            CommodityDef good = request.commodity;
            life.producedDaily[good.index] = life.DailyConsumption(good);
            life.stock[good.index] = life.TargetStock(good);
            expect(MarketTrade.PlayerFactorAt(life, good, playerBuys: false) < initialEstimate, "market failed to reprice");
            original.OpenLetter();
            var window = Find.WindowStack.WindowOfType<Dialog_NodeTreeWithFactionInfo>();
            try
            {
                var node = AccessTools.Field(typeof(Dialog_NodeTree), "curNode").GetValue(window) as DiaNode;
                expect(node != null && node.text.Resolve().Contains("silver worth of")
                    && node.text.Resolve().Contains("×" + initialEstimate.ToString("F2")), "reopened letter lost its original amount or price estimate");
            }
            finally { window?.Close(doCloseSound: false); }

            request.deadlineTicks = now;
            AidRequests.DailyCheck(comp);
            expect(!request.Expired && !request.done, "the sweep closed the request at its exact deadline");
            request.deadlineTicks = now - 1;
            float repriced = 0f;
            expect(request.Expired && trade.Run("post-deadline aid sale", d => d.Exchanged && !request.done && repriced < initialPrice
                && Mathf.Approximately(request.delivered, credit), d => repriced = d.Sell(count).GetPriceFor(TradeAction.PlayerSells),
                records: null, report: false), "a sale after expiry incorrectly credited aid");

            AidRequests.DailyCheck(comp);
            float closedCredit = request.delivered;
            expect(request.done && trade.Run("aid sale after sweep", d => d.Exchanged && request.delivered == closedCredit,
                d => d.Sell(count), records: null, report: false), "the expiry sweep did not stop credit on a completed sale");
        }
    }

    public static partial class CommissionChecks
    {
        internal static ChoiceLetter_Commission FundedTermsOffer(CompSettlementLife life, out Figure merchant, Figure formerOwner = null)
        {
            Settlement town = life.Settlement;
            merchant = formerOwner ?? new Figure { id = -1234, pawn = town.Faction.leader, factionId = town.Faction.loadID, homeId = town.ID, name = town.Faction.leader.LabelShort };
            FactionState payer = LivingWorldComponent.Instance.ExistingStateFor(merchant.pawn.Faction);
            var old = (payer.treasury, Commissions.StatOffers, Commissions.TestAlways);
            try
            {
                payer.treasury = Rich;
                var before = Letters(merchant, delivery: false);
                Visit(merchant, town, Neighbourhood.Home);
                return Letters(merchant, delivery: false).Except(before).SingleOrDefault();
            }
            finally { (payer.treasury, Commissions.StatOffers, Commissions.TestAlways) = old; }
        }
    }
}
