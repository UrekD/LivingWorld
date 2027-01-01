using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static partial class HomewardChecks
{
    private static int gatePawn, gateParty, gateTown, gateStart;
    private static bool gateSaved, gateLoaded, lastTick, diverted;

    private static void RegisterGates()
    {
        if (AutoTest.Days == 2) return; // the separate two-day compatibility run
        AutoTest.OnBegin.Add(() => Case("arrival at closed gates", StartWait, clear: false));
        AutoTest.BeforeSave.Add(() => Case("third day at the gate", () => gateSaved = StillWaiting(3 * GenDate.TicksPerDay), clear: false));
        AutoTest.AfterReload.Add(() => Case("third day reloaded", () => gateLoaded = StillWaiting(3 * GenDate.TicksPerDay)));
        AutoTest.Checks.Add(() => gateSaved && gateLoaded && lastTick && diverted
            ? Array.Empty<string>() : new[] { "homeward: incomplete gate wait, run the plan for six days" });
    }

    private static List<Settlement> Alternatives(Settlement from, Faction people) =>
        Find.WorldObjects.Settlements.Where(t => t != from && t.Faction == people && t.Tile.Layer == from.Tile.Layer
            && Commissions.IssuerTown(t.ID, people) == t && !Sickness.Shut(Life(t)) && Find.WorldReachability.CanReach(from.Tile, t.Tile))
            .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(from.Tile, t.Tile)).ThenBy(t => t.ID).ToList();

    private static void StartWait()
    {
        if (AutoTest.Days != 6) throw new InvalidOperationException("the gate test reloads halfway through six days");
        Settlement town = Comp.livingStates.Select(s => s.faction).Where(f => f != null && !f.def.permanentEnemy && FactionNews.IsLive(Comp, f)
                && Comp.livingStates.Any(other => other.faction != f && FactionNews.IsLive(Comp, other.faction) && other.faction.HostileTo(f)))
            .Select(f => Bridge.NearestSettlement(f, Home.Tile)).First(t => Reachable(t) && Life(t).sickKind == SickKind.None
                && !Sickness.Shut(Life(t)) && Alternatives(t, t.Faction).Take(3)
                    .Select(x => Find.WorldGrid.ApproxDistanceInTiles(t.Tile, x.Tile)).Distinct().Count() == 3);
        Pawn p = Colonist(town);
        Shut(town, true);
        WalkOff(p);
        WorldParty party = Launched(p, town, HomewardReason.Home);
        gateStart = Find.TickManager.TicksGame;
        (gateTown, gatePawn, gateParty) = (town.ID, p.thingIDNumber, party.ID);
        Walk(p, toGate: true);
        party.StepForTest();
        StillWaiting(0);
    }

    private static HomewardTrip WaitingTrip() => Comp.lw_homeward.Single(t => t.pawn.thingIDNumber == gatePawn);

    private static bool StillWaiting(int elapsed)
    {
        HomewardTrip trip = WaitingTrip();
        WorldParty party = Homeward.PartyOf(trip);
        var town = (Settlement)LivingWorldComponent.WorldObjectById(gateTown);
        bool waiting = Find.TickManager.TicksGame == gateStart + elapsed && Sickness.Shut(Life(town))
            && party.ID == gateParty && party.Destination == town && party.Tile == town.Tile && party.Passengers.Contains(trip.pawn)
            && trip.waitingSince == gateStart && trip.retargets == 0 && trip.townId == gateTown;
        Expect(waiting, $"expected {elapsed} ticks at the same gate, waited since {trip.waitingSince}, start {gateStart}, turns {trip.retargets}");
        return waiting;
    }

    internal static void GateStep(int elapsed)
    {
        const int expiry = 5 * GenDate.TicksPerDay;
        if (elapsed == expiry - 1) Case("last tick at the gates", () =>
        {
            Homeward.PartyOf(WaitingTrip()).StepForTest();
            lastTick = StillWaiting(elapsed);
        });
        if (elapsed == expiry) Case("expiry and the loss of two refuges", LoseRefuges);
    }

    private static void LoseRefuges()
    {
        HomewardTrip trip = WaitingTrip();
        Pawn p = trip.pawn;
        mine.Add(p);
        Faction f = p.Faction;
        var town = (Settlement)LivingWorldComponent.WorldObjectById(gateTown);
        WorldParty party = Homeward.PartyOf(trip);
        Faction enemy = Comp.livingStates.Select(s => s.faction).First(x => x != null && x != f && x.HostileTo(f) && FactionNews.IsLive(Comp, x));
        var taken = new List<Settlement>();
        try
        {
            Expect(lastTick && Sickness.Shut(Life(town)) && Find.TickManager.TicksGame == gateStart + 5 * GenDate.TicksPerDay, "wrong expiry");
            if (trip.retargets == 0) party.StepForTest(); // world objects need not tick on every game tick
            Settlement from = town;
            for (int turn = 1; turn <= 2; turn++)
            {
                List<Settlement> open = Alternatives(from, f);
                Expect(open.Count >= 4 - turn, "too few reachable alternatives");
                Settlement nearest = open.First();
                Expect(trip.retargets == turn && trip.waitingSince == -1 && trip.townId == nearest.ID && party.Destination == nearest
                    && party.ID == gateParty && party.Passengers.Contains(p), $"turn {turn}: expected {nearest.ID}, got {trip.townId}");
                taken.Add(nearest);
                Hand(nearest, enemy);
                if (turn == 1) Turned(p, nearest);
                else Walk(p);
                from = nearest;
            }
            Expect(Alternatives(from, f).Any(), "no third refuge to try");
            BackWithTheirPeople(p, f);
            Expect(party.Destroyed && p.holdingOwner == null && !WorldParty.All.Any(x => x.ID == gateParty || x.Passengers.Contains(p))
                && Find.WorldPawns.AllPawnsAliveOrDead.Count(x => x.thingIDNumber == gatePawn) == 1, "lost or duplicated walker or surviving party");
            diverted = true;
        }
        finally
        {
            foreach (Settlement t in taken) Hand(t, f);
            Shut(town, false);
        }
    }
}
