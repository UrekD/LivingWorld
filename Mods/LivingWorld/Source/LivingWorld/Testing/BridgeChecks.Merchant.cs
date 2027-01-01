using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class BridgeChecks
{
    private static bool checkingMerchant, merchantReturned;

    // Before the commission fixture can nominate a seller. Ordinary dispatch chooses among at
    // most five towns, so six independent draws must include a repeat. Only stage the map rosters.
    private static void NaturalMerchant()
    {
        Map map = Find.AnyPlayerHomeMap;
        var archive = new CommissionChecks.SuccessionArchive();
        var parties = new List<WorldParty>();
        var generated = new List<Pawn>();
        var lords = new List<Lord>();
        int dispatched = Bridge.StatMerchants;
        checkingMerchant = true;
        Rand.PushState(4711);
        try
        {
            Faction people = LivingWorldComponent.Instance.livingStates.Select(s => s.faction).First(f =>
                Bridge.PartiesAllowed(f) && !f.HostileTo(Faction.OfPlayer) && CommissionChecks.SuccessionTraderKind(f) != null
                && CommissionChecks.SuccessionPawnKind(f, map) != null && Bridge.NearestSettlement(f, map.Tile) is { } t
                && Find.WorldReachability.CanReach(t.Tile, map.Tile));
            var sources = new HashSet<int>();
            for (int i = 0; i < 6; i++)
            {
                if (Bridge.PreferredTradeSource.ContainsKey(people.loadID) || Bridge.PreferredSource.ContainsKey(people.loadID)
                    || PurchaseOrders.OriginFor(people, map) != null) throw new InvalidOperationException("seller already requested");
                var parms = new IncidentParms { target = map, faction = people, traderKind = CommissionChecks.SuccessionTraderKind(people), points = 300 };
                if (!Bridge.TryDispatchTraders(IncidentDefOf.TraderCaravanArrival, parms)) throw new InvalidOperationException("dispatch refused");
                WorldParty party = WorldParty.All.Single(x => x.deferredParms == parms);
                parties.Add(party);
                if (!sources.Add(party.Origin.ID)) break;
            }
            WorldParty second = parties.Last();
            Settlement home = second.Origin;
            WorldParty first = parties.First(p => p != second && p.Origin == home);
            if (Figures.FindFor(home.ID, FigureRole.Merchant, people.loadID) != null) throw new InvalidOperationException("merchant already known");

            Lord Arrive(WorldParty party)
            {
                Pawn trader = TestPeople.New(CommissionChecks.SuccessionPawnKind(people, map), people);
                generated.Add(trader);
                GenSpawn.Spawn(trader, CellFinder.RandomClosewalkCellNear(map.Center, map, 12), map);
                trader.mindState.wantsToTradeWithColony = true;
                trader.trader = new Pawn_TraderTracker(trader) { traderKind = party.deferredParms.traderKind };
                // As when a party arrives: without its context the new group would count as one of the nearest town.
                IncidentContext scope = Bridge.Scope;
                Bridge.Scope = new IncidentContext { kind = ContextKind.Trade, originId = party.originId, originName = home.Label, factionId = people.loadID,
                    createdTicks = Find.TickManager.TicksGame };
                try
                {
                    Lord lord = LordMaker.MakeNewLord(people, new LordJob_TradeWithColony(people, trader.Position), map, new[] { trader });
                    lords.Add(lord);
                    return lord;
                }
                finally { Bridge.Scope = scope; }
            }

            Lord one = Arrive(first);
            Pawn original = TraderCaravanUtility.FindTrader(one);
            Figure figure = Figures.Of(original);
            if (figure?.visits != 1 || figure.homeId != home.ID || figure.role != FigureRole.Merchant)
                throw new InvalidOperationException($"first caravan registered {figure?.role.ToString() ?? "nobody"} of {figure?.homeId}, visits {figure?.visits}, trader {original?.kindDef.defName ?? "none"}, expected a merchant of {home.ID}");
            one.RemovePawn(original);
            original.DeSpawn();
            Find.WorldPawns.PassToWorld(original);
            if (!figure.Available) throw new InvalidOperationException("merchant not available for a return");
            Lord two = Arrive(second);
            merchantReturned = one != two && original.Spawned && original.GetLord() == two && TraderCaravanUtility.FindTrader(two) == original
                && Figures.Of(original) == figure && figure.homeId == home.ID && figure.visits == 2 && original != generated.Last();
        }
        catch (Exception e) { probeProblems.Add("recurring merchant: " + e); }
        finally
        {
            foreach (Pawn p in generated)
            {
                if (p.Spawned) p.GetLord()?.RemovePawn(p);
                LivingWorldComponent.Instance.figures.RemoveAll(f => f.pawn == p);
                CommissionChecks.DiscardSuccessionPawn(p);
            }
            Figures.ResetCache();
            foreach (Lord lord in lords)
                if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            foreach (WorldParty party in parties)
            {
                party.deferredParms = null;
                party.Disband();
            }
            Bridge.StatMerchants = dispatched;
            archive.Restore();
            Rand.PopState();
            checkingMerchant = false;
        }
    }
}
