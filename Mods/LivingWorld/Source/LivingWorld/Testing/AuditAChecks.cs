using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditAChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan == "life") Census();
        if (AutoTest.Plan == "load" && int.TryParse(Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_DUPLICATE_PASSENGER"), out int childId))
        {
            Log.Message($"[LivingWorld:test] audit A2 registered id={childId}");
            AutoTest.OnBegin.Insert(0, () => CheckBirth(childId));
        }
        if (AutoTest.Plan != "auditfix") return;
        Log.Message("[LivingWorld:test] audit A1 registered 2 halves");
        AutoTest.BeforeSave.Insert(0, () => Hold(false));
        AutoTest.AfterReload.Add(() => Hold(true));
        AutoTest.Checks.Add(() => calls == 900000 ? failures : new[] { $"A1 calls={calls}" });
    }

    // A disposable pre-fix birth save already contains conflicting deep nodes. Do not repair either.
    private static void CheckBirth(int id)
    {
        WorldParty party = WorldParty.All.Single(p => p.Passengers.Any(x => x.thingIDNumber == id));
        Pawn held = party.Passengers.Single(x => x.thingIDNumber == id);
        Pawn other = Find.WorldPawns.AllPawnsAliveOrDead.Single(x => x.thingIDNumber == id);
        Pawn mother = party.Passengers.Single(x => x != held);
        Log.Message($"[LivingWorld:test] A2 id={id} distinct={!ReferenceEquals(held, other)} party={party.ID} mother={mother.thingIDNumber} heldMother={held.GetMother()?.thingIDNumber} registeredMother={other.GetMother()?.thingIDNumber}");
        if (ReferenceEquals(held, other)) throw new InvalidOperationException("A2 expected two live references");
        AccessTools.Method(typeof(WorldParty), "CheckPassengerIds")?.Invoke(party, null);
        if (AccessTools.Property(typeof(WorldParty), "BlocksPreparation")?.GetValue(party) is not true)
            throw new InvalidOperationException("A2 duplicate did not block preparation");
        bool refused = false;
        try { party.ReleaseToWorld(); }
        catch (InvalidOperationException failure) when (failure.GetType().Name == "CustodyException") { refused = true; }
        party.Disband();
        if (!refused || !party.Spawned || !party.Passengers.Contains(held) || !party.Passengers.Contains(mother)
            || !Find.WorldPawns.AllPawnsAliveOrDead.Any(x => ReferenceEquals(other, x)))
            throw new InvalidOperationException("A2 duplicate left quarantine");
        Log.Message($"[LivingWorld:test] A2 PASS id={id} release refused, source and registry intact");
    }

    private static void Census()
    {
        var seen = new HashSet<int>();
        var paid = new HashSet<int>();
        var captured = new HashSet<int>();
        int hours = 0, passengers = 0, orders = 0, truces = 0, queued = 0, crossings = 0, contested = 0, pending = 0;
        AutoTest.Hourly.Add(() =>
        {
            hours++;
            var comp = LivingWorldComponent.Instance;
            foreach (var party in WorldParty.All)
            {
                seen.Add(party.ID);
                passengers += party.Passengers.Count();
                if (party.Faction == Faction.OfPlayer && party.phase == PartyPhase.Returning && party.silver > 0) paid.Add(party.ID);
                if (party.Origin != null && party.Origin.Faction != party.Faction) captured.Add(party.ID);
            }
            orders += comp.figures.Count(x => x.commissionDef != null);
            foreach (var cause in comp.revenge.Where(x => x.queued))
            {
                queued++;
                if (comp.TributeTruce(comp.FactionById(cause.factionId))) truces++;
            }
            foreach (var c in Find.WorldObjects.Caravans.Where(c => c.IsPlayerControlled))
            {
                int n = WorldParty.All.Count(p => p.Tile == c.Tile && p.kind == LWPartyDefOf.LW_WarBand && p.Faction.HostileTo(Faction.OfPlayer));
                if (n > 0) crossings++;
                if (n > 1) contested++;
            }
            pending += KnowHow.TestPendingSplits.Count;
        });
        AutoTest.Checks.Add(() =>
        {
            Log.Message($"[LivingWorld:test] census hours={hours} parties={seen.Count} passengerHours={passengers} paid={paid.Count} openOrderHours={orders} changed={captured.Count} truced={truces}/{queued} competing={contested}/{crossings} pendingSplitHours={pending}");
            return Array.Empty<string>();
        });
    }

    private static readonly List<string> failures = new();
    private static int calls, freightId, bodyId, gearId;
    private static readonly int[] ids = new int[4], riders = new int[3];
    private static readonly long[] ages = new long[2];
    private static float pregnancy;
    private static bool holding;

    [HarmonyPatch(typeof(WorldParty), "TickInterval")]
    private static class HoldMovement
    {
        private static bool Prefix(WorldParty __instance) => !holding || !ids.Contains(__instance.ID);
    }

    private static void Hold(bool loaded)
    {
        using var random = Rand.Block(71);
        Map home = Neighbourhood.Home;
        var parties = new WorldParty[4];
        if (!loaded)
        {
            for (int i = 0; i < parties.Length; i++)
            {
                WorldParty p = parties[i] = WorldParty.Launch(i == 3 ? LWPartyDefOf.LW_Merchants : LWPartyDefOf.LW_Envoy,
                    Faction.OfPlayer, (Settlement)home.Parent, null);
                ids[i] = p.ID;
                if (i == 3)
                {
                    var goods = new ThingOwner<Thing>(p);
                    AccessTools.Field(typeof(WorldParty), "stock").SetValue(p, goods);
                    Thing food = ThingMaker.MakeThing(ThingDefOf.RawPotatoes);
                    freightId = food.thingIDNumber;
                    goods.TryAdd(food);
                    break;
                }
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                    fixedGender: Gender.Female, fixedBiologicalAge: 25f, fixedChronologicalAge: 25f));
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(home.Center, home, 8), home);
                if (i == 0 && ModsConfig.BiotechActive)
                {
                    Hediff h = HediffMaker.MakeHediff(HediffDefOf.PregnantHuman, pawn);
                    pawn.health.AddHediff(h);
                    h.Severity = 0.96f;
                    pregnancy = h.Severity;
                }
                else if (i == 0) Log.Message("[LivingWorld:test] A1 pregnancy SKIP no Biotech");
                p.mission = (byte)(i == 1 ? EnvoyMission.PlayerLearn : EnvoyMission.PlayerMercenary);
                if (!p.Board(pawn)) throw new InvalidOperationException("A1 boarding failed");
                riders[i] = pawn.thingIDNumber;
                if (i < 2) ages[i] = pawn.ageTracker.AgeBiologicalTicks;
                else
                {
                    p.phase = PartyPhase.Returning;
                    var stock = p.GetDirectlyHeldThings();
                    stock.Remove(pawn);
                    pawn.health.SetDead();
                    Corpse body = pawn.MakeCorpse(null, null);
                    stock.TryAdd(body, false);
                    bodyId = body.thingIDNumber;
                    var gear = ThingMaker.MakeThing(ThingDefOf.Gold);
                    gearId = gear.thingIDNumber;
                    pawn.inventory.innerContainer.TryAdd(gear, false);
                    p.silver = 137;
                    pawn.Destroy(DestroyMode.KillFinalize);
                    // Corpse saves a reference. Vanilla registered this dead pawn as its single deep owner.
                    if (!Find.WorldPawns.Contains(pawn)) throw new InvalidOperationException("A1 dead pawn not registered");
                }
            }
        }
        else for (int i = 0; i < ids.Length; i++) parties[i] = WorldParty.All.Single(p => p.ID == ids[i]);
        var delta = AccessTools.FieldRefAccess<WorldObject, int>("tickDelta");
        int[] stamps = parties.Select(p => delta(p)).ToArray();
        int now = Find.TickManager.TicksGame;
        int ticks = GenDate.TicksPerDay * (loaded ? 8 : 7);
        try
        {
            holding = true;
            for (int tick = 1; tick <= ticks; tick++)
            {
                Find.TickManager.DebugSetTicksGame(now + tick);
                foreach (WorldParty p in parties) p.DoTick();
                calls++;
            }
        }
        finally
        {
            holding = false;
            Find.TickManager.DebugSetTicksGame(now);
            for (int i = 0; i < parties.Length; i++) delta(parties[i]) = stamps[i];
        }
        for (int i = 0; i < 3; i++)
        {
            ThingOwner held = parties[i].GetDirectlyHeldThings();
            Pawn passenger = i == 2 ? held.OfType<Corpse>().FirstOrDefault()?.InnerPawn : parties[i].Passengers.FirstOrDefault();
            bool unchanged = passenger?.thingIDNumber == riders[i] && held.Count == 1
                && !Find.WorldPawns.AllPawnsAliveOrDead.Any(x => x.thingIDNumber == riders[i] && (i != 2 || x != passenger))
                && (i != 2 || Find.WorldPawns.Contains(passenger))
                && (i == 2 ? held[0].TryGetComp<CompRottable>().RotProgress == 0 : passenger.ageTracker.AgeBiologicalTicks == ages[i])
                && (i != 0 || !ModsConfig.BiotechActive || passenger.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.PregnantHuman)?.Severity == pregnancy);
            Log.Message($"[LivingWorld:test] A1 {(unchanged ? "PASS" : "FAIL")} id={riders[i]} frozen and unique at {calls} ticks, held={held.Count}");
            if (!unchanged) failures.Add($"A1 passenger {i} changed at {calls}");
        }
        Thing freight = parties[3].GetDirectlyHeldThings().SingleOrDefault();
        if (freight?.thingIDNumber != freightId || freight.TryGetComp<CompRottable>()?.RotProgress is not > 0f)
            failures.Add("A1 freight did not tick");
        if (!loaded)
        {
            // A real player caravan can receive the silver, but cannot stand in for the corpse.
            var receiver = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            var caravan = RoadChecks.MakeCaravan(home.Tile, receiver);
            var disabled = Traverse.Create(typeof(WorldParty)).Field("deinitializingMaps").GetValue<HashSet<Map>>();
            var maps = Find.Maps.Where(m => m.IsPlayerHome && disabled.Add(m)).ToList();
            try
            {
                var carrier = parties[2];
                int coins = receiver.inventory.innerContainer.TotalStackCountOfDef(ThingDefOf.Silver);
                if (carrier.PlayerHome() != null || !carrier.HasReceiver) failures.Add("A caravan receiver precondition");
                LivingWorldMod.PrepareForRemoval();
                if (LivingWorldComponent.Instance.preparedForRemoval || !carrier.Spawned || carrier.silver != 137
                    || carrier.GetDirectlyHeldThings().OfType<Corpse>().SingleOrDefault()?.thingIDNumber != bodyId
                    || receiver.inventory.innerContainer.TotalStackCountOfDef(ThingDefOf.Silver) != coins)
                    failures.Add("A no-home Prepare consumed body or balance");
            }
            finally
            {
                foreach (var m in maps) disabled.Remove(m);
                RoadChecks.DisposeCaravan(caravan);
            }
            return;
        }
        if ((object)parties[0] is IThingHolderTickable) Measure(parties);
        RecoverBody(parties[2], home);
        foreach (var p in parties) p.Disband();
        // Vanilla ticking resumes at the receiver. A returning student must no longer be suspended.
        var student = home.mapPawns.FreeColonistsSpawned.FirstOrDefault(x => x.thingIDNumber == riders[1]);
        if (student == null) failures.Add("A1 student did not disembark");
        else
        {
            long before = student.ageTracker.AgeBiologicalTicks;
            student.ageTracker.AgeTickInterval(60);
            if (student.ageTracker.AgeBiologicalTicks <= before) failures.Add("A1 age did not resume on return");
        }
    }

    private static void RecoverBody(WorldParty carrier, Map home)
    {
        var corpse = carrier.GetDirectlyHeldThings().OfType<Corpse>().Single();
        Pawn pawn = corpse.InnerPawn;
        bool Intact() => corpse.thingIDNumber == bodyId && !corpse.Destroyed && corpse.InnerPawn == pawn
            && pawn.inventory.innerContainer.Any(t => t.thingIDNumber == gearId);
        int Silver() => home.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(x => x.stackCount);
        int initial = Silver();
        var fault = AccessTools.Property(typeof(PrisonerChecks), nameof(PrisonerChecks.CustodyFault));
        var old = fault.GetValue(null);
        int hits = 0;
        Action<WorldParty, Pawn, WorldParty.CustodyBoundary> fail = (p, x, at) =>
        {
            if (p != carrier || x != pawn || at != WorldParty.CustodyBoundary.DisembarkRemoved) return;
            hits++;
            throw new InvalidOperationException("A interrupted corpse handoff");
        };
        try
        {
            fault.SetValue(null, fail);
            carrier.RecoverPassengers(home);
            if (hits != 1 || !carrier.Spawned || !Intact() || !carrier.GetDirectlyHeldThings().Contains(corpse))
                failures.Add($"A interrupted corpse lost hits={hits}");
        }
        finally { fault.SetValue(null, old); }
        carrier.RecoverPassengers(home);
        if (!Intact() || corpse.Map != home || !carrier.Destroyed || Silver() - initial != 137)
            failures.Add("A reload body, gear or pay not received once");
    }

    private static void Measure(WorldParty[] subjects)
    {
        var sample = Enumerable.Range(0, 300).Select(i => (IThingHolderTickable)(object)subjects[i % 4]).ToArray();
        long[] times = new long[10000];
        int ticks = 0;
        for (int n = 0; n < 100; n++)
            foreach (var party in sample) if (party.ShouldTickContents) ticks++;
        long baseline = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 0; n < times.Length; n++)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (var party in sample) if (party.ShouldTickContents) ticks++;
            times[n] = System.Diagnostics.Stopwatch.GetTimestamp() - start;
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - baseline;
        Array.Sort(times);
        double Ms(int i) => times[i] * 1000d / System.Diagnostics.Stopwatch.Frequency;
        Log.Message($"[LivingWorld:test] A1 300x10000 tickable={ticks} median={Ms(4999)} p95={Ms(9499)} max={Ms(9999)} ms allocated={bytes}");
        if (bytes != 0 || Ms(9499) > 0.2) failures.Add("A1 tick predicate budget");
    }
}
