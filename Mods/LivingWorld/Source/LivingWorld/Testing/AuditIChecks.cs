using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditIChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan is not ("notices" or "normal" or "auditfix")) return;
        Log.Message("[LivingWorld:test] audit I registered");
        AutoTest.AfterReload.Add(Check);
        AutoTest.Checks.Add(() => errors);
    }
    private static readonly List<string> errors = new();

    private static void Check()
    {
        var c = LivingWorldComponent.Instance;
        var market = c.activeSettlements.First(x => x.Active && !x.Settlement.Faction.HostileTo(Faction.OfPlayer));
        var town = market.Settlement;
        int now = Find.TickManager.TicksGame;
        var r = new AidRequest { settlementId = town.ID, commodity = Commodities.All[0], wanted = 100, deadlineTicks = now };
        var settings = LivingWorldMod.Stored;
        bool prices = settings.marketPrices;
        c.aidRequests.Insert(0, r);
        try
        {
            settings.marketPrices = true;
            if (MarketTrade.OriginOf(new Pawn()) != null) errors.Add("I4 non-trader has market");
            if (AidRequests.ActiveFor(town.ID) == r) errors.Add("I5 unknown issuer displayed");
            r.issuerFactionId = town.Faction.loadID;
            AidRequests.Notify_Sold(market, r.commodity, 1);
            if (r.delivered != 1) errors.Add("I5 exact deadline refused");
            settings.marketPrices = false;
            AidRequests.Notify_Sold(market, r.commodity, 2);
            settings.marketPrices = true;
            r.deadlineTicks--;
            AidRequests.Notify_Sold(market, r.commodity, 4);
            r.deadlineTicks++;
            r.issuerFactionId = Faction.OfPlayer.loadID;
            AidRequests.Notify_Sold(market, r.commodity, 8);
            if (r.delivered != 1) errors.Add($"I5 invalid credit {r.delivered} expected 1");
            var other = c.activeSettlements.First(x => x.Active && x.Settlement.Faction != town.Faction);
            if (AutoTest.Plan == "auditfix") Merchant(other.Settlement.Faction);
        }
        finally
        {
            settings.marketPrices = prices;
            c.aidRequests.Remove(r);
        }
        Log.Message($"[LivingWorld:test] I4/I5 cases=7 failures={errors.Count}");
    }

    private static void Merchant(Faction captor)
    {
        using var random = Rand.Block(62);
        var life = AgencyChecks.TradeMemoryFixture.FindTown(t => t.Faction != captor);
        using var fixture = new AgencyChecks.TradeMemoryFixture(life);
        LivingWorldMod.Stored.marketPrices = true;
        var town = fixture.Town;
        var sender = town.Faction;
        var owner = AccessTools.Field(typeof(WorldObject), "factionInt");
        var old = ((float[])life.stock.Clone(), life.recentTrade);
        var party = WorldParty.Launch(LWPartyDefOf.LW_Merchants, sender, town, null);
        party.SetTraderKind(town.TraderKind);
        var stock = new ThingOwner<Thing>(party);
        AccessTools.Field(typeof(WorldParty), "stock").SetValue(party, stock);
        Thing buy = ThingMaker.MakeThing(fixture.BuyDef);
        stock.TryAdd(buy);
        Thing cash = ThingMaker.MakeThing(ThingDefOf.Silver);
        cash.stackCount = 650;
        fixture.Inventory.TryAdd(cash);
        var passenger = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            forceGenerateNewPawn: true, canGeneratePawnRelations: false));
        try
        {
            TradeSession.SetupWith(party, fixture.Carrier, false);
            var deal = TradeSession.deal;
            deal.AllTradeables.Single(t => t.thingsTrader.Contains(buy)).ForceToSource(1);
            deal.UpdateCurrencyCount();
            Patch_TradeDeal_TryExecute.Prefix(deal, out var capture);
            if (!party.CanTradeNow || !party.Goods.Contains(buy) || MarketTrade.CurrentOrigin() != life
                || capture?.Moves.Count != 1 || capture.Moves[0].Item3 <= 0 || deal.CurrencyTradeable.CountToTransfer == 0)
                throw new System.InvalidOperationException("I4 no priced purchase");
            void Post() => Patch_TradeDeal_TryExecute.Finalizer(true, capture, true, true, null);
            Post();
            if (life.recentTrade <= old.Item2) errors.Add("I4 valid control not credited");
            float credited = life.recentTrade;
            var stocks = life.stock.ToArray();
            owner.SetValue(town, captor);
            Post();
            if (MarketTrade.CurrentOrigin() != null || life.recentTrade != credited) errors.Add("I4 captured origin credited");
            owner.SetValue(town, sender);
            stock.TryAdd(passenger, false);
            bool accepted = deal.TryExecute(out bool traded);
            if (accepted || traded || party.CanTradeNow || party.Goods.Any() || !stock.Contains(passenger) || !stock.Contains(buy)
                || !fixture.Inventory.Contains(cash) || cash.stackCount != 650 || fixture.Inventory.Contains(buy)
                || !life.stock.SequenceEqual(stocks) || life.recentTrade != credited)
                errors.Add($"A quarantine open deal accepted={accepted} traded={traded} paid={650-cash.stackCount} bought={fixture.Inventory.Contains(buy)}");
            stock.Remove(passenger);
            party.Disband();
            Post();
            if (!party.Destroyed || MarketTrade.CurrentOrigin() != null || life.recentTrade != credited || !life.stock.SequenceEqual(stocks))
                errors.Add("I4 removed trader posted credit");
        }
        finally
        {
            owner.SetValue(town, sender);
            if (stock.Contains(passenger)) stock.Remove(passenger);
            passenger.Destroy();
            party.Disband();
            old.Item1.CopyTo(life.stock, 0);
            life.recentTrade = old.Item2;
        }
    }
}
