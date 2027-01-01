using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

internal static partial class RoundsChecks
{
    private static void R9RealVisit()
    {
        using var pins = new Pins();
        using var visit = new RealVisit();
        visit.Open(ContextKind.Visit, 0);
        StopCounts stopCounts = StopCountsNow();
        WorldParty party = visit.Settle();
        Expect(party.kind == LWPartyDefOf.LW_Visitors,
            $"the real visit did not settle as one visitor party (kind {party.kind?.defName})");
        Settlement stop = ExtraStop(party, visit.home, stopCounts);
        int arrived = NpcVisits.StatArrived, counted = NpcVisits.StatCounted;
        party.Tile = stop.Tile;
        party.StepForTest();
        Expect(!party.Destroyed && party.phase == PartyPhase.Returning,
            $"the real visit did not turn home at the extra town (destroyed {party.Destroyed}, phase {party.phase})");
        Expect(NpcVisits.StatArrived == arrived + 1 && NpcVisits.StatCounted == counted + 1,
            $"the extra town did not apply the visit effects once (arrived {arrived} -> {NpcVisits.StatArrived}, counted {counted} -> {NpcVisits.StatCounted})");
        FinishHome(party, visit.home);
        Expect(NpcVisits.StatArrived == arrived + 1 && NpcVisits.StatCounted == counted + 1,
            "the visit effects happened again on the way home");
    }

    private static void R10Robbery()
    {
        using var pins = new Pins();
        using var visit = new RealVisit();
        visit.Open(ContextKind.Trade, 120);
        StopCounts stopCounts = StopCountsNow();
        WorldParty party = visit.Settle();
        Expect(party.kind == LWPartyDefOf.LW_Merchants && party.silver == 120f,
            $"the real caravan did not settle as a merchant party with its earnings (kind {party.kind?.defName}, silver {party.silver})");
        Settlement stop = ExtraStop(party, visit.home, stopCounts);
        CompSettlementLife stopLife = stop.GetComponent<CompSettlementLife>();
        Expect(stopLife != null, "the extra town has no settlement life component");

        float oldCamps = LivingWorldMod.Stored.banditCampFrequency;
        bool oldNoColony = Camps.TestNoColony;
        float? oldRoll = Camps.TestRoll;
        try
        {
            LivingWorldMod.Stored.banditCampFrequency = 1f;
            Camps.TestNoColony = true;
            WorldParty camp = MakeCamp(visit, stop);
            float campSilver = camp.silver, treasury = visit.Treasury;
            float[] homeStock = visit.home.stock.ToArray(), stopStock = stopLife.stock.ToArray();
            party.Tile = camp.Tile;
            Camps.TestRoll = 0f;
            bool stopped = Camps.TryAmbush(party);
            Expect(stopped, "the camp did not stop the merchant on its extra leg");
            Expect(!party.Destroyed && party.phase == PartyPhase.Returning && party.silver == 0f,
                $"the robbed extra leg did not turn home empty-handed (destroyed {party.Destroyed}, phase {party.phase}, silver {party.silver})");
            Expect(Math.Abs(camp.silver - (campSilver + 120f)) < 0.01f,
                $"the camp did not keep the merchant's silver ({campSilver} -> {camp.silver})");
            Camps.TestRoll = null;
            FinishHome(party, visit.home);
            Expect(Math.Abs(visit.Treasury - treasury) < 0.01f,
                $"the home town received the robbed silver ({treasury} -> {visit.Treasury})");
            Expect(visit.home.stock.SequenceEqual(homeStock) && stopLife.stock.SequenceEqual(stopStock),
                "a town received goods in the robbery");
            Expect(Math.Abs(camp.silver - (campSilver + 120f)) < 0.01f, "the camp lost the silver again on the way home");
        }
        finally
        {
            Camps.TestRoll = oldRoll;
            Camps.TestNoColony = oldNoColony;
            LivingWorldMod.Stored.banditCampFrequency = oldCamps;
        }
    }

    private static void R11Disabled()
    {
        using var pins = new Pins();
        using var visit = new RealVisit();
        visit.Open(ContextKind.Visit, 0);
        LivingWorldMod.Settings.npcVisitors = false;
        var before = RandState();
        WorldParty party = visit.Settle();
        Expect(RandState() == before, "the disabled stop path drew from the random state");
        Expect(party.phase == PartyPhase.Returning && !party.NpcVisitStop && party.lw_stopsLeft == 1,
            $"the disabled setting still gave the return an extra leg (phase {party.phase}, stops {party.lw_stopsLeft})");
        Expect(NextStop.Chance == 0f, "the disabled setting did not zero the stop chance");
        Expect(!NextStop.TryGo(party, visit.home), "the disabled setting allowed a manual extra leg");
        Expect(RandState() == before, "the disabled manual stop drew from the random state");
    }

    private static void R12InvitedRelative()
    {
        using var pins = new Pins();
        BridgeChecks.RoundsInvitedRelative();
    }

    private static Settlement ExtraStop(WorldParty party, CompSettlementLife home, StopCounts before)
    {
        Settlement stop = party.NpcVisitStop ? party.Destination as Settlement : null;
        Expect(stop != null && party.NpcVisitStop, $"the settled party has no extra town (destination {party.Destination?.Label ?? "none"}, stops {party.lw_stopsLeft}) ({StopCountsSince(before)})");
        CheckStopText(party);
        return stop;
    }

    private static void FinishHome(WorldParty party, CompSettlementLife home)
    {
        party.Tile = home.Settlement.Tile;
        for (int i = 0; i < 12 && !party.Destroyed; i++) party.StepForTest();
        Expect(party.Destroyed, $"the party never finished the way home (phase {party.phase}, tile {party.Tile.tileId})");
    }

    private static (ulong state, int stack) RandState()
    {
        Traverse rand = Traverse.Create(typeof(Rand));
        return (rand.Property("StateCompressed").GetValue<ulong>(), rand.Field("stateStack").GetValue<Stack<ulong>>().Count);
    }

    private static WorldParty MakeCamp(RealVisit visit, Settlement stop)
    {
        Faction pirate = null;
        CompSettlementLife pirateHome = null;
        foreach (FactionState fs in visit.comp.factionStates)
        {
            if (!Camps.Eligible(fs.faction)) continue;
            pirateHome = fs.settlements.FirstOrDefault(s => s.Active && s.Settlement != null
                && s.Settlement.Spawned && s.Settlement.Tile.Layer == stop.Tile.Layer);
            if (pirateHome == null) continue;
            pirate = fs.faction;
            break;
        }
        if (pirate == null) Skip("no eligible pirate town on the extra town's layer");

        var tiles = new List<PlanetTile>();
        Territory.PassableWithin(stop.Tile, 5, tiles);
        PlanetTile tile = PlanetTile.Invalid;
        foreach (PlanetTile candidate in tiles)
        {
            if (candidate == stop.Tile || !Camps.TileOk(candidate)
                || !Find.WorldReachability.CanReach(stop.Tile, candidate)
                || WorldParty.All.Any(p => p.Tile == candidate)) continue;
            tile = candidate;
            break;
        }
        if (!tile.Valid) Skip("no free reachable camp tile near the extra town");

        WorldParty camp = WorldParty.Launch(LWPartyDefOf.LW_WarBand, pirate, pirateHome.Settlement, null, tile);
        camp.mission = Camps.Camp;
        camp.strength = 100f;
        camp.strengthPaid = 100f;
        camp.Tile = tile;
        Camps.Begin(camp);
        Expect(camp.Camping, $"the camp did not stand on tile {tile.tileId}");
        return camp;
    }

    internal static void Dismissed(ContextKind kind, Action<Pawn> dismiss)
    {
        using var pins = new Pins();
        using var visit = new RealVisit();
        visit.Open(kind, earnings: 127, oldSave: true);
        Lord lord = visit.lord;
        // A merchant may be substituted after the lord built its graph.
        if (kind == ContextKind.Trade) visit.pawn.kindDef = DefDatabase<PawnKindDef>.AllDefs.First(k => k.trader);
        Pawn guard = TestPeople.New(PawnKindDefOf.Colonist, visit.faction);
        try
        {
            guard.inventory.innerContainer.ClearAndDestroyContents();
            GenSpawn.Spawn(guard, visit.pawn.Position, visit.map);
            lord.AddPawn(guard);
            dismiss(guard);
            Expect(Bridge.ContextOf(lord) == visit.context && guard.GetLord() == lord && visit.pawn.GetLord() == lord,
                "dismissal lost the group before departure");
            Expect(kind == ContextKind.Trade
                ? visit.pawn.mindState.traderDismissed && !guard.mindState.traderDismissed && lord.CurLordToil is LordToil_ExitMapAndEscortCarriers
                : ((LordJob_VisitColony)lord.LordJob).exitSubgraph.lordToils.Contains(lord.CurLordToil), "the group did not start leaving");
            guard.ExitMap(false, Rot4.Invalid);
            WorldParty party = visit.Settle(travellers: 2);
            Expect(party.phase == PartyPhase.Returning && party.silver == 127f, $"returned {party.phase} with {party.silver} silver");
        }
        finally
        {
            if (guard.Spawned) guard.Destroy();
            if (Find.WorldPawns.Contains(guard)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(guard);
        }
    }

    private sealed class RealVisit : IDisposable
    {
        internal LivingWorldComponent comp;
        internal Map map;
        internal CompSettlementLife home;
        internal Faction faction;
        internal FactionState state;
        internal WorldParty booking;
        internal Lord lord;
        internal Pawn pawn;
        internal IncidentContext context;
        private ContextKind kind;
        private HashSet<WorldParty> partiesBefore;
        private List<IncidentContext> contextsBefore;
        private List<Figure> figuresBefore;
        private StopFixture stop;

        internal float Treasury => state.treasury;

        internal void Open(ContextKind contextKind, int earnings, bool oldSave = false)
        {
            kind = contextKind;
            comp = Comp;
            map = Find.AnyPlayerHomeMap;
            if (comp == null || map == null) Skip("no component or colony map");
            stop = new StopFixture(map);
            home = stop.Home;
            faction = stop.Faction;
            state = comp.StateFor(faction);
            Expect(state != null, "the faction has no state");
            partiesBefore = new HashSet<WorldParty>(WorldParty.All);
            contextsBefore = comp.contexts.ToList();
            figuresBefore = comp.figures.ToList();

            PartyKindDef bookingKind = kind == ContextKind.Trade ? LWPartyDefOf.LW_Merchants : LWPartyDefOf.LW_Visitors;
            booking = WorldParty.Launch(bookingKind, faction, home.Settlement, map.Parent, map.Tile);
            if (oldSave) booking.lw_stopsLeft = 0;
            pawn = TestPeople.New(faction.RandomPawnKind(), faction);
            Expect(pawn != null, "the fixture could not generate a visitor");
            IntVec3 cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 8);
            GenSpawn.Spawn(pawn, cell, map);
            LordJob job;
            if (kind == ContextKind.Trade) job = new LordJob_TradeWithColony(faction, cell);
            else job = new LordJob_VisitColony(faction, cell);
            IncidentContext previous = Bridge.Scope;
            try
            {
                Bridge.Scope = new IncidentContext
                {
                    kind = kind, originId = home.Settlement.ID, originName = home.Settlement.Label,
                    factionId = faction.loadID, partyId = booking.ID, createdTicks = Find.TickManager.TicksGame,
                    mapLabel = map.Parent?.Label, mayStop = booking.lw_stopsLeft == 1,
                };
                lord = LordMaker.MakeNewLord(faction, job, map, new List<Pawn> { pawn });
            }
            finally { Bridge.Scope = previous; }
            context = Bridge.ContextOf(lord);
            Expect(context != null && context.kind == kind && context.originId == home.Settlement.ID
                && context.factionId == faction.loadID && context.partyId == booking.ID,
                $"the real lord got no matching {kind} context");
            booking.Destroy(); // provenance only: no party may arrive under the fixture's claim
            // Add the earnings after the lord context has recorded the purse the visitors arrived with.
            if (earnings > 0)
            {
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = earnings;
                Expect(pawn.inventory.innerContainer.TryAdd(silver, canMergeWithExistingStacks: false),
                    "the fixture could not load the visitor's earnings");
            }
        }

        internal WorldParty Settle(int travellers = 1)
        {
            int returns = Bridge.StatReturns;
            pawn.ExitMap(false, Rot4.Invalid);
            Expect(context.pawnsExited == travellers, $"counted {context.pawnsExited} exits for {travellers} travellers");
            Expect(Bridge.StatReturns == returns + 1, $"SettleLord did not return the group exactly once ({returns} -> {Bridge.StatReturns})");
            PartyKindDef wanted = kind == ContextKind.Trade ? LWPartyDefOf.LW_Merchants : LWPartyDefOf.LW_Visitors;
            List<WorldParty> made = WorldParty.All.Where(p => !partiesBefore.Contains(p) && !p.Destroyed
                && p.kind == wanted && p.Origin == home.Settlement).ToList();
            Expect(made.Count == 1, $"SettleLord left {made.Count} matching return parties instead of one");
            return made[0];
        }

        public void Dispose()
        {
            if (comp == null) return;
            if (lord != null)
            {
                IncidentContext live = Bridge.ContextOf(lord);
                if (live != null) comp.contexts.Remove(live);
                if (map != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
            }
            if (partiesBefore != null)
                foreach (WorldParty party in WorldParty.All.ToArray())
                    if (!partiesBefore.Contains(party) && !party.Destroyed) party.Destroy();
            if (pawn != null)
            {
                if (pawn.Spawned) pawn.DeSpawn();
                if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                else if (!pawn.Destroyed && !pawn.Discarded) pawn.Discard(silentlyRemoveReferences: true);
            }
            if (contextsBefore != null)
            {
                comp.contexts.Clear();
                comp.contexts.AddRange(contextsBefore);
            }
            if (figuresBefore != null)
            {
                comp.figures.Clear();
                comp.figures.AddRange(figuresBefore);
                Figures.ResetCache();
            }
            stop?.Dispose();
            stop = null;
        }
    }
}
