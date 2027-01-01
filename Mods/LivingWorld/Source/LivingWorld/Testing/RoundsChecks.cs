using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>The round stops of Parties/NextStop.cs: a group that leaves the colony, and travellers between two towns, may walk on to one
/// friendly town close by before they go home. Plan "rounds", registered like the traffic plan.</summary>
internal static partial class RoundsChecks
{
    private const string Plan = "rounds";
    private static readonly List<string> Problems = new();
    private static int midTripPartyId = -1, midTripStopId = -1;
    private static StopFixture midTripFixture;

    internal static void Register()
    {
        AutoTest.DailyMetrics.Add(() => $"rounds stops={NextStopStat()} live={WorldParty.All.Count}");
        if (AutoTest.Plan != Plan) return;
        AutoTest.BeforeSave.Add(LaunchMidTrip);
        AutoTest.AfterReload.Add(RunAll);
        AutoTest.Checks.Add(() => Problems);
    }

    private static string NextStopStat() => $"parties={WorldParty.All.Count}";

    internal readonly record struct StopCounts(int Tries, int Picked, int InRange, int Inactive, int OwnHome, int CameFrom,
        int Friend, int Full, int Guarded, int Reach, int Far);

    internal static StopCounts StopCountsNow() => new(NextStop.StatTries, NextStop.StatPicked, NextStop.StatInRange,
        NextStop.StatRejectedInactive, NextStop.StatRejectedOwnHome, NextStop.StatRejectedCameFrom,
        NextStop.StatRejectedFriend, NextStop.StatRejectedFull, NextStop.StatRejectedProtected,
        NextStop.StatRejectedReach, NextStop.StatRejectedFar);

    internal static string StopCountsSince(StopCounts before) =>
        $"tries={NextStop.StatTries - before.Tries} picked={NextStop.StatPicked - before.Picked} near={NextStop.StatInRange - before.InRange} " +
        $"inactive={NextStop.StatRejectedInactive - before.Inactive} ownHome={NextStop.StatRejectedOwnHome - before.OwnHome} " +
        $"cameFrom={NextStop.StatRejectedCameFrom - before.CameFrom} notFriendly={NextStop.StatRejectedFriend - before.Friend} " +
        $"pairFull={NextStop.StatRejectedFull - before.Full} protected={NextStop.StatRejectedProtected - before.Guarded} " +
        $"unreachable={NextStop.StatRejectedReach - before.Reach} tooFar={NextStop.StatRejectedFar - before.Far}";

    private static void TryGo(WorldParty p, CompSettlementLife cameFrom, string message)
    {
        StopCounts before = StopCountsNow();
        if (!NextStop.TryGo(p, cameFrom)) throw new InvalidOperationException($"{message} ({StopCountsSince(before)})");
    }

    // ---- pins and helpers --------------------------------------------------------------------------------

    private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

    private sealed class Pins : IDisposable
    {
        private readonly LivingWorldSettings s = LivingWorldMod.Stored;
        private readonly (bool parties, bool economy, bool visitors, WorldTraffic level, int cap) saved;
        private readonly float chance;
        private readonly bool figures;

        internal Pins()
        {
            saved = (s.worldParties, s.simulateEconomy, s.npcVisitors, s.worldTraffic, s.maxParties);
            chance = Tuning.T.nextStopChance;
            figures = s.figures;
            s.figures = false;
            (s.worldParties, s.simulateEconomy, s.npcVisitors, s.worldTraffic, s.maxParties) = (true, true, true, WorldTraffic.Busy, 300);
            Tuning.T.nextStopChance = 1f; // every roll succeeds: the fixtures judge the mechanism, not the draw
        }

        public void Dispose()
        {
            (s.worldParties, s.simulateEconomy, s.npcVisitors, s.worldTraffic, s.maxParties) = saved;
            Tuning.T.nextStopChance = chance;
            s.figures = figures;
        }
    }

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Skip(string reason) => throw new InvalidOperationException("SKIP " + reason);

    private static void Kill(WorldParty p)
    {
        if (p != null && !p.Destroyed) p.Destroy();
    }

    private static void CheckStopText(WorldParty p)
    {
        Settlement stop = NextStop.StopTown(p);
        Expect(stop != null, "the onward town is not visible to the party text");
        string suffix = NextStop.LabelSuffix(p);
        string inspect = NextStop.InspectLine(p);
        Expect(suffix != null && suffix.Contains(stop.Label), $"the label does not name the onward town: {suffix}");
        Expect(inspect != null && inspect.Contains(stop.Label), $"the inspect text does not name the onward town: {inspect}");
        Expect(p.Label.Contains(stop.Label), $"the party label does not name the onward town: {p.Label}");
    }

    /// <summary>Two active towns of one faction within range, reachable from each other.</summary>
    private static bool FindPair(float minTiles, float maxTiles, out CompSettlementLife a, out CompSettlementLife b)
    {
        LivingWorldComponent comp = Comp;
        foreach (CompSettlementLife x in comp.activeSettlements)
        {
            if (x == null || !x.Active || x.Settlement == null || !x.Settlement.HasName
                || x.Settlement.Faction == null || x.Settlement.Faction.IsPlayer) continue;
            foreach (CompSettlementLife y in comp.activeSettlements)
            {
                if (x == y || y == null || !y.Active || y.Settlement == null || !y.Settlement.HasName
                    || y.Settlement.Faction == null || y.Settlement.Faction.IsPlayer) continue;
                Faction f = x.Settlement.Faction, g = y.Settlement.Faction;
                if (f != g || f.def.permanentEnemy || f.HostileTo(Faction.OfPlayer) || Roads.Hostile(comp, f, g)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(x.Settlement.Tile, y.Settlement.Tile);
                if (d < minTiles || d > maxTiles) continue;
                if (!Find.WorldReachability.CanReach(x.Settlement.Tile, y.Settlement.Tile)) continue;
                (a, b) = (x, y);
                return true;
            }
        }
        (a, b) = (null, null);
        return false;
    }

    private static void ArriveAt(WorldParty p, Settlement town)
    {
        p.Retarget(town);
        p.Tile = town.Tile;
        p.StepForTest();
    }

    /// <summary>A merchant party of <paramref name="f"/> launched as SettleLord does when its group leaves the colony: at the colony's
    /// tile, on its way home, with the silver it earned there.</summary>
    private static WorldParty ReturnMerchant(Faction f, CompSettlementLife home, Map map)
    {
        WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Merchants, f, home.Settlement, null, map.Tile);
        p.Tile = map.Tile;
        p.phase = PartyPhase.Returning;
        p.contextId = LivingWorldComponent.Instance.NextId();
        p.strength = 60f;
        p.silver = 120f;
        return p;
    }

    // ---- the cases --------------------------------------------------------------------------------------

    private static void RunAll()
    {
        var cases = new (string name, Action check)[]
        {
            ("R1 a trader group leaves the colony, visits one town, comes home; silver counted once", R1Trader),
            ("R2 the same for travellers; their effects happen once per stop", R2Visitors),
            ("R2b travellers whose home town fell make no further stop", R2bHomeless),
            ("R3 the town is razed or turns hostile on the way: they go home", R3Gone),
            ("R4 couriers, aid, raids and quest groups make no stop", R4NoStop),
            ("R4b an open invitation blocks a stop and ends once", R4bInvited),
            ("R5 save and load in the middle of the extra leg", R5Save),
            ("R6 an old save without the field makes no stop", R6OldSave),
            ("R7 no more groups than before over five days", R7Counts),
            ("R8 a second extra stop never happens", R8SecondStop),
            ("R9 a real visit settles through Bridge.SettleLord and takes one extra leg", R9RealVisit),
            ("R10 a robbery on the extra leg leaves the silver with the camp", R10Robbery),
            ("R11 visitors disabled settles the same world without a draw", R11Disabled),
            ("R12 a real invited relative comes home once", R12InvitedRelative),
        };
        int skipped = 0;
        foreach ((string name, Action check) in cases)
        {
            string result = null;
            try
            {
                check();
                Log.Message($"[LivingWorld:test] {Plan} {name}: PASS");
            }
            catch (InvalidOperationException e)
            {
                result = e.Message.StartsWith("SKIP ") ? e.Message : "FAIL " + e.Message;
                Log.Message($"[LivingWorld:test] {Plan} {name}: {result}");
            }
            catch (Exception e)
            {
                result = $"FAIL {e.GetType().Name}: {e.Message} {e.StackTrace}";
                Log.Message($"[LivingWorld:test] {Plan} {name}: {result}");
            }
            if (result == null) continue;
            Problems.Add($"{Plan} {name}: {result}");
            if (result.StartsWith("SKIP ")) skipped++;
        }
        Log.Message($"[LivingWorld:test] {Plan} required={cases.Length} executed={cases.Length - skipped} skipped={skipped}");
    }

    /// <summary>R1: the whole round trip on a fixture merchant: it leaves the colony, walks on to one town (silver only, nothing is
    /// sold there) and turns home; the silver earned at the colony reaches the faction exactly once.</summary>
    private static void R1Trader()
    {
        Map map = Find.AnyPlayerHomeMap;
        if (map == null) Skip("no colony map");
        using var fixture = new StopFixture(map);
        CompSettlementLife a = fixture.Home;
        LivingWorldComponent comp = Comp;
        using var pins = new Pins();
        Faction f = fixture.Faction;
        FactionState fs = comp.StateFor(f);
        Expect(fs != null, "the faction has no state");
        float treasuryBefore = fs.treasury;
        WorldParty p = ReturnMerchant(f, a, map);
        try
        {
            Expect(p.Spawned && p.phase == PartyPhase.Returning, "the returning merchant party did not launch");
            Expect(p.silver == 120f, $"the silver of the returning party is not what it earned ({p.silver})");
            Expect(NextStop.OwnCause(p), "a plain returning merchant was refused a stop");
            TryGo(p, a, "no town was picked for the fixture stop");
            Settlement stop = p.Destination as Settlement;
            Expect(p.phase == PartyPhase.Outbound && stop != null && stop != a.Settlement && stop != map.Parent,
                $"the party did not walk on to a town (phase {p.phase}, destination {p.Destination?.Label ?? "none"})");
            Expect(p.lw_stopsLeft == -1, $"the extra stop allowance was not consumed (lw_stopsLeft {p.lw_stopsLeft})");
            CheckStopText(p);
            // At the town it carries only silver: nothing is sold, it turns home with the silver it earned at the colony.
            p.Tile = stop.Tile;
            p.StepForTest();
            Expect(!p.Destroyed && p.phase == PartyPhase.Returning, $"the party did not turn home at the town (destroyed {p.Destroyed}, phase {p.phase})");
            Expect(p.silver == 120f, $"the silver changed at the town ({p.silver}): merchants carry only silver and sell nothing");
            p.Tile = a.Settlement.Tile;
            for (int i = 0; i < 4 && !p.Destroyed; i++) p.StepForTest();
            Expect(p.Destroyed, "the party never finished the way home");
            Expect(System.Math.Abs(fs.treasury - (treasuryBefore + 120f)) < 0.01f,
                $"the silver did not reach the faction's treasury exactly once ({treasuryBefore} -> {fs.treasury})");
        }
        finally { Kill(p); }
    }

    /// <summary>R2: travellers between two towns walk on to one more town by the same rule; their effects happen once per stop, never
    /// twice for one arrival.</summary>
    private static void R2Visitors()
    {
        LivingWorldComponent comp = Comp;
        if (!FindPair(3f, 18f, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of one faction within 18 tiles");
        using var pins = new Pins();
        int baseline = WorldParty.All.Count;
        WorldParty p = NpcVisits.Launch(a, b);
        try
        {
            Expect(p != null, "NpcVisits.Launch made no party");
            Settlement dest = (Settlement)p.Destination;
            ArriveAt(p, dest);
            if (p.NpcVisitStop)
            {
                Settlement next = p.Destination as Settlement;
                Expect(p.phase == PartyPhase.Outbound && next != null && next != dest && next != a.Settlement && next != b.Settlement,
                    $"the travellers did not walk on to a town (phase {p.phase}, destination {p.Destination?.Label ?? "none"})");
                CheckStopText(p);
                int counted = NpcVisits.StatCounted;
                ArriveAt(p, next);
                Expect(NpcVisits.StatCounted == counted + 1, $"the second arrival did not count once (counted {counted} -> {NpcVisits.StatCounted})");
                Expect(!p.Destroyed && p.phase == PartyPhase.Returning, "the travellers did not turn home after the second town");
                Expect(!NextStop.TryGo(p, next.GetComponent<CompSettlementLife>()),
                    "the travellers were allowed a second extra stop");
            }
            else Expect(p.phase == PartyPhase.Returning, "the travellers neither walked on nor turned home");
            p.Tile = a.Settlement.Tile;
            for (int i = 0; i < 6 && !p.Destroyed; i++) p.StepForTest();
            Expect(p.Destroyed, "the travellers never finished the way home");
            Expect(WorldParty.All.Count == baseline, $"parties leaked: {WorldParty.All.Count} live, {baseline} before");
        }
        finally { Kill(p); }
    }

    /// <summary>R2b: travellers walk on to one more town, but not when the town they come from is gone.</summary>
    private static void R2bHomeless()
    {
        if (!FindPair(3f, 18f, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of one faction within 18 tiles");
        using var pins = new Pins();
        foreach (bool homeless in new[] { false, true })
        {
            WorldParty p = NpcVisits.Launch(a, b);
            try
            {
                Expect(p != null, "NpcVisits.Launch made no party");
                if (homeless) p.originId = -1;
                ArriveAt(p, b.Settlement);
                if (!homeless) Expect(p.NpcVisitStop, "precondition: the travellers with a home did not walk on");
                else Expect(!p.NpcVisitStop && (p.Destroyed || p.phase == PartyPhase.Returning), $"the homeless travellers walked on to {p.Destination?.Label ?? "nowhere"} (phase {p.phase})");
            }
            finally { Kill(p); }
        }
    }

    /// <summary>R3: the town they walk on to turns hostile or is razed on the way: the guards of the leg send them home.</summary>
    private static void R3Gone()
    {
        Map map = Find.AnyPlayerHomeMap;
        if (map == null) Skip("no colony map");
        using var fixture = new StopFixture(map, differentFaction: true);
        CompSettlementLife a = fixture.Home;
        LivingWorldComponent comp = Comp;
        using var pins = new Pins();
        Faction f = fixture.Faction;
        var savedRelations = new List<(FactionRelation relation, FactionRelationKind kind, int goodwill)>();
        void MakeHostile(Faction partyFaction, Faction other)
        {
            foreach (FactionRelation relation in new[] { partyFaction.RelationWith(other), other.RelationWith(partyFaction) })
                savedRelations.Add((relation, relation.kind, relation.baseGoodwill));
            BridgeChecks.AidRig.Put(partyFaction, other, -100, FactionRelationKind.Hostile);
        }
        void RestoreRelations()
        {
            foreach (var saved in savedRelations)
            {
                saved.relation.kind = saved.kind;
                saved.relation.baseGoodwill = saved.goodwill;
            }
            savedRelations.Clear();
        }
        WorldParty p = null;
        Settlement razed = null;
        try
        {
            // Hostile on the way: the arrival re-checks the relation and turns them home.
            p = ReturnMerchant(f, a, map);
            TryGo(p, a, "no town was picked for the hostile fixture");
            Settlement stop = (Settlement)p.Destination;
            if (stop.Faction == f) p.Retarget(stop = fixture.Candidate.Settlement); // the picker may like a town of their own people better: that one can never turn hostile
            MakeHostile(f, stop.Faction);
            p.Tile = stop.Tile;
            p.StepForTest();
            Expect(!p.Destroyed && p.phase == PartyPhase.Returning, $"a hostile town on the way did not send them home (destroyed {p.Destroyed}, phase {p.phase})");
            Kill(p);
            RestoreRelations();
            // A temporary destination gives the worker a real lost target without razing a live town.
            p = ReturnMerchant(f, a, map);
            TryGo(p, a, "no town was picked for the raze fixture");
            stop = (Settlement)p.Destination;
            razed = (Settlement)WorldObjectMaker.MakeWorldObject(stop.Tile.LayerDef.SettlementWorldObjectDef);
            razed.Tile = stop.Tile;
            razed.SetFaction(stop.Faction);
            razed.Name = stop.Name;
            Find.WorldObjects.Add(razed);
            p.Retarget(razed);
            razed.Destroy();
            p.StepForTest();
            Expect(!p.Destroyed && p.phase == PartyPhase.Returning, $"a razed town on the way did not send them home (destroyed {p.Destroyed}, phase {p.phase})");
        }
        finally
        {
            RestoreRelations();
            if (razed != null && razed.Spawned) razed.Destroy();
            Kill(p);
        }
    }

    /// <summary>R4: couriers, aid, raids, requested caravans and quest groups make no stop; plain trade and visit groups do.</summary>
    private static void R4NoStop()
    {
        Map map = Find.AnyPlayerHomeMap;
        if (map == null) Skip("no colony map");
        using var fixture = new StopFixture(map);
        CompSettlementLife a = fixture.Home;
        LivingWorldComponent comp = Comp;
        using var pins = new Pins();
        Faction f = fixture.Faction;
        var parties = new List<WorldParty>();
        WorldParty Launch(PartyKindDef kind)
        {
            WorldParty party = WorldParty.Launch(kind, f, a.Settlement, null, map.Tile);
            party.Tile = map.Tile;
            parties.Add(party);
            return party;
        }
        try
        {
            WorldParty raid = Launch(LWPartyDefOf.LW_Raiders);
            Expect(!NextStop.OwnCause(raid), "a raid was given a stop");
            WorldParty aid = Launch(LWPartyDefOf.LW_WarBand);
            Expect(!NextStop.OwnCause(aid), "an aid group was given a stop");
            WorldParty courier = Launch(LWPartyDefOf.LW_Merchants);
            courier.courier = new CourierLoad(courier);
            Expect(!NextStop.OwnCause(courier), "a courier was given a stop");
            courier.courier = null; // an empty fixture load is not a real removal
            WorldParty asked = Launch(LWPartyDefOf.LW_Merchants);
            asked.deferredParms = new IncidentParms { target = map, faction = f, points = 300f, forced = true };
            Expect(!NextStop.OwnCause(asked), "a requested caravan was given a stop");
            WorldParty quest = Launch(LWPartyDefOf.LW_Visitors);
            quest.deferredDef = IncidentDefOf.VisitorGroup;
            quest.deferredParms = new IncidentParms { target = map, faction = f, forced = true };
            Expect(!NextStop.OwnCause(quest), "a quest group was given a stop");
            WorldParty plain = Launch(LWPartyDefOf.LW_Merchants);
            Expect(NextStop.OwnCause(plain), "a plain trade group was refused a stop");
            TryGo(plain, a, "a plain trade group did not walk on");
            Expect(plain.phase == PartyPhase.Outbound, "a plain trade group did not walk on");
            CheckStopText(plain);
            WorldParty visit = Launch(LWPartyDefOf.LW_Visitors);
            Expect(NextStop.OwnCause(visit), "a plain visit group was refused a stop");
            TryGo(visit, a, "a plain visit group did not walk on");
            Expect(visit.phase == PartyPhase.Outbound, "a plain visit group did not walk on");
            CheckStopText(visit);
        }
        finally
        {
            foreach (WorldParty party in parties) Kill(party);
        }
    }

    /// <summary>R4b: the booking blocks a stop even without deferred parameters. R12 checks the return.</summary>
    private static void R4bInvited()
    {
        Map map = Find.AnyPlayerHomeMap;
        if (map == null) Skip("no colony map");
        using var fixture = new StopFixture(map);
        CompSettlementLife a = fixture.Home;
        LivingWorldComponent comp = Comp;
        using var pins = new Pins();
        Faction f = fixture.Faction;
        WorldParty invited = WorldParty.Launch(LWPartyDefOf.LW_Visitors, f, a.Settlement, null, map.Tile);
        invited.Tile = map.Tile;
        invited.phase = PartyPhase.Outbound;
        invited.contextId = comp.NextId();
        Invitation previous = comp.invitation;
        int ended = Invitations.StatEnded;
        try
        {
            // No deferred incident: the dispatched invitation itself must refuse the leg.
            invited.deferredParms = null;
            var invitation = new Invitation
            {
                state = InviteState.Dispatched, partyId = invited.ID, mapParentId = map.Parent.ID,
            };
            comp.invitation = invitation;
            Expect(!NextStop.OwnCause(invited), "an open invitation was given a stop");
            Expect(invited.lw_stopsLeft == 1 && invited.phase == PartyPhase.Outbound, "the open invitation changed the party's leg");
            Expect(Invitations.End(invitation, InviteEnd.Off), "the invitation did not end");
            Expect(comp.invitation == null && Invitations.StatEnded == ended + 1, "the invitation did not end exactly once");
            Expect(!Invitations.End(invitation, InviteEnd.Off) && Invitations.StatEnded == ended + 1, "the invitation ended twice");
        }
        finally
        {
            comp.invitation = previous;
            invited.deferredParms = null;
            Kill(invited);
        }
    }

    /// <summary>R5: a party mid-stop survives the save and load with its leg and its remaining stops.</summary>
    private static void R5Save()
    {
        // The midpoint save of the plan launches the party (LaunchMidTrip); this case reads it back after the reload.
        WorldParty p = null;
        try
        {
            Expect(midTripPartyId >= 0, "the save hook did not run in this plan");
            p = WorldParty.All.FirstOrDefault(q => q.ID == midTripPartyId);
            Expect(p != null, "the party launched before the save is gone after the reload");
            Expect(p.lw_stopsLeft == -1 && p.NpcVisitStop, $"the stop did not survive the save (lw_stopsLeft {p.lw_stopsLeft}, NpcVisitStop {p.NpcVisitStop})");
            Settlement stop = p.Destination as Settlement;
            Expect(p.phase == PartyPhase.Outbound && stop != null && stop.ID == midTripStopId,
                $"the leg did not survive the save (phase {p.phase}, destination {p.Destination?.ID ?? -1}, want {midTripStopId})");
            CheckStopText(p);
            p.Tile = stop.Tile;
            p.StepForTest();
            Expect(p.phase == PartyPhase.Returning, "the reloaded party did not turn home at the town");
        }
        finally
        {
            Kill(p);
            try { midTripFixture?.Dispose(); }
            finally
            {
                midTripFixture = null;
                midTripPartyId = midTripStopId = -1;
            }
        }
    }

    private static void LaunchMidTrip()
    {
        midTripPartyId = midTripStopId = -1;
        midTripFixture?.Dispose();
        midTripFixture = null;
        LivingWorldComponent comp = Comp;
        Map map = Find.AnyPlayerHomeMap;
        if (comp == null || map == null) return;
        using var pins = new Pins();
        StopFixture fixture = null;
        WorldParty p = null;
        try
        {
            fixture = new StopFixture(map);
            CompSettlementLife a = fixture.Home;
            Faction f = fixture.Faction;
            p = ReturnMerchant(f, a, map);
            StopCounts before = StopCountsNow();
            if (!NextStop.TryGo(p, a))
            {
                Log.Message($"[LivingWorld:test] {Plan} mid-trip no town ({StopCountsSince(before)})");
                Kill(p);
                return;
            }
            midTripFixture = fixture;
            fixture = null;
            midTripPartyId = p.ID;
            midTripStopId = p.Destination?.ID ?? -1;
            Log.Message($"[LivingWorld:test] {Plan} mid-trip party {p.ID} saved with its stop at {midTripStopId}");
        }
        finally { fixture?.Dispose(); }
    }

    /// <summary>R6: an old save has no lw_stopsLeft: the field loads as 0, TryGo with 0 left refuses, and the party keeps its leg.</summary>
    private static void R6OldSave()
    {
        if (!FindPair(3f, 18f, out CompSettlementLife a, out CompSettlementLife _)) Skip("no two towns of one faction within 18 tiles");
        Map map = Find.AnyPlayerHomeMap;
        if (map == null) Skip("no colony map");
        using var pins = new Pins();
        Faction f = a.Settlement.Faction;
        WorldParty p = ReturnMerchant(f, a, map);
        try
        {
            Expect(p.lw_stopsLeft == 1, $"a new trip did not receive its allowance (lw_stopsLeft {p.lw_stopsLeft})");
            p.lw_stopsLeft = 0; // an old save has no field and therefore loads this default
            Expect(!p.NpcVisitStop, "an old save was marked as having an extra stop");
            Expect(!NextStop.TryGo(p, a), "a party with no stops left was given one");
            Expect(p.phase == PartyPhase.Returning && p.Destination is null, "a party with no stops left changed its leg");
        }
        finally { Kill(p); }
        using var visit = new RealVisit();
        visit.Open(ContextKind.Visit, 0, oldSave: true);
        WorldParty returned = visit.Settle();
        Expect(returned.phase == PartyPhase.Returning && returned.lw_stopsLeft == 0, "an older group gained a stop after visiting");
    }

    /// <summary>R7: five days of live traffic launch no more groups than the cap allows (the stops do not add groups).</summary>
    private static void R7Counts()
    {
        LivingWorldComponent comp = Comp;
        if (comp == null) Skip("no component");
        using var pins = new Pins();
        int launchesBefore = WorldParty.StatLaunchedBy.Values.Sum();
        int liveBefore = WorldParty.All.Count;
        for (int d = 0; d < 5; d++) comp.DailyStep(); // the real daily step, the same one the live tick runs
        int launchesAfter = WorldParty.StatLaunchedBy.Values.Sum();
        int live = WorldParty.All.Count;
        int launchDelta = launchesAfter - launchesBefore;
        Expect(live <= liveBefore + launchDelta, $"a live group appeared without a launch ({liveBefore} -> {live}, launches {launchesBefore} -> {launchesAfter})");
        Expect(live <= LivingWorldMod.Settings.maxParties, $"more parties live than the cap ({live} > {LivingWorldMod.Settings.maxParties})");
        Log.Message($"[LivingWorld:test] {Plan} R7 launches {launchesBefore} -> {launchesAfter} over 5 daily steps, live {liveBefore} -> {live}, cap {LivingWorldMod.Settings.maxParties}");
    }

    /// <summary>R8: the allowance is consumed by the first pick; neither another pick nor another group can follow it.</summary>
    private static void R8SecondStop()
    {
        Map map = Find.AnyPlayerHomeMap;
        if (map == null) Skip("no colony map");
        using var fixture = new StopFixture(map);
        CompSettlementLife a = fixture.Home;
        using var pins = new Pins();
        Faction f = fixture.Faction;
        WorldParty p = ReturnMerchant(f, a, map);
        try
        {
            int groups = WorldParty.All.Count;
            int launches = WorldParty.StatLaunchedBy.Values.Sum();
            TryGo(p, a, "the first extra stop was not picked");
            Expect(!NextStop.TryGo(p, a), "a second extra stop was allowed");
            Expect(p.lw_stopsLeft == -1 && p.NpcVisitStop, "the extra stop was not counted down");
            Expect(WorldParty.All.Count == groups && WorldParty.StatLaunchedBy.Values.Sum() == launches,
                "an extra stop launched another group");
            CheckStopText(p);
        }
        finally { Kill(p); }
    }
}