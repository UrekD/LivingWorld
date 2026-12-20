using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

internal static class MovementChecks
{
    internal const WorldOverlayMode Mode = WorldOverlayMode.Movement;
    private const string Tag = "[LivingWorld:movement] ";
    private static readonly List<string> failures = new();
    private static int passed, skipped;

    // R10: a case whose subject is absent in this install counts as SKIP, never as a silent PASS.
    private sealed class CaseSkip : Exception
    {
        internal CaseSkip(string reason) : base(reason) { }
    }
    private static PlanetLayer Surface => Find.WorldGrid.Surface;
    private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
    private static int Tick => Find.TickManager.TicksGame;
    // Test-only knob (orbit fixture fix, run 1961de58860b): 1 makes every projection onto a non-Surface
    // layer land on the first one, staging a world too coarse for two fixture tiles to differ - it keeps
    // the movement-orbit SKIP path testable on worlds whose orbit layer is fine enough for a real pair.
    private static readonly bool CollapseProjections =
        Environment.GetEnvironmentVariable("LIVINGWORLD_MOVEMENT_ORBIT_COLLAPSE") == "1";

    internal static void Register()
    {
        // v0.4 4.6 C1 census rides the canonical two 30-day Movement runs (movement-view.md:44-46):
        // life plan + LIVINGWORLD_MOVEMENT_CENSUS=1, alongside the traffic census.
        if (AutoTest.Plan == "life" && Environment.GetEnvironmentVariable("LIVINGWORLD_MOVEMENT_CENSUS") == "1")
        {
            AutoTest.Hourly.Add(Census);
            AutoTest.Checks.Add(CensusReport);
            AutoTest.Hourly.Add(SiegeCensusHour);
            AutoTest.Checks.Add(SiegeCensusReport);
        }
        // v0.5 5.3 measurement gate (R8): shared tiles vs projected overlap and notice→object→result chains on
        // the canonical two-seed life protocol. Observer only — its own throwaway sample per hour, never the
        // live layer's snapshot; rides the life plan with LIVINGWORLD_GROUP_CENSUS=1.
        if (AutoTest.Plan == "life" && Environment.GetEnvironmentVariable("LIVINGWORLD_GROUP_CENSUS") == "1")
        {
            AutoTest.Hourly.Add(GroupCensusHour);
            AutoTest.Checks.Add(GroupCensusReport);
        }
        if (AutoTest.Plan != "movement") return;
        AutoTest.OnBegin.Add(() => Case(1, Settings));
        AutoTest.BeforeSave.Add(() =>
        {
            try { Save(); }
            catch (Exception e) { failures.Add("M5 before save " + e.Message); Log.Message($"{Tag}M5 FAIL {e}"); }
        });
        AutoTest.AfterReload.Add(() =>
        {
            Case(2, Ground);
            Case(3, Flights);
            Case(4, DebugRecords);
            Case(5, Reload);
            Case(6, Scale);
            Case(7, Emphasis);
            Case(8, PausedNearTiles);
            Case(9, RowClicks);
            // v0.5 5.3 group tracking (plan §5.3 GT1–GT9).
            Case(10, Grouping);
            Case(11, Cycle);
            Case(12, ShuttleGuard);
            Case(13, Selection);
            Case(14, Compat);
            // v0.5 review round 1 (astra): R10 ring sync must compare against the LAST WRITTEN position
            // (A -> B -> A without recollecting); R7 located-flight anchors must cost the neighbourhood,
            // not a scan of every layer tile per sample. Round 2 (opus) C7: the anchor cache must not
            // outlive its flights — a destroyed flight leaves it at the next collect, not at a Reset.
            Case(15, RingSync);
            Case(16, FlightCost);
            Case(17, FlightAnchorPrune);
        });
        // v0.4 4.6 C1 census: exact eligible Region rows with a public marker over the run's hours; observational only.
        AutoTest.Hourly.Add(SiegeCensusHour);
        AutoTest.Checks.Add(SiegeCensusReport);
        AutoTest.Checks.Add(() =>
        {
            // R10: skipped cases (absent subjects) are counted separately — they never complete the coverage.
            if (passed + skipped == 17) Prepare();
            Log.Message($"{Tag}cases={passed}/17 skipped={skipped} compat: {CompatCoverage}");
            if (passed + skipped != 17 && failures.Count == 0) failures.Add("movement coverage incomplete");
            return failures;
        });
    }

    internal static void Require(bool ok, string problem)
    {
        if (!ok) throw new InvalidOperationException(problem);
    }

    private static void Case(int n, Action run)
    {
        var settings = LivingWorldMod.Stored;
        var old = (settings.overlayMode, Prefs.DevMode, DebugViewSettings.drawWorldObjects);
        try
        {
            settings.overlayMode = Mode;
            DebugViewSettings.drawWorldObjects = true;
            run();
            Log.Message($"{Tag}M{n} PASS");
            passed++;
        }
        catch (CaseSkip e)
        {
            skipped++;
            Log.Message($"{Tag}M{n} SKIP {e.Message}");
        }
        catch (Exception e)
        {
            failures.Add($"M{n} {e.Message}");
            Log.Message($"{Tag}M{n} FAIL {e}");
        }
        finally
        {
            (settings.overlayMode, Prefs.DevMode, DebugViewSettings.drawWorldObjects) = old;
        }
    }

    internal static WorldDrawLayer_LWMovement Layer() => WorldDrawLayer_LWMovement.ForCurrentWorld();
    private static void Probe(string proof, string missing)
    {
        Log.Message(Tag + "fixture " + proof);
        Require(Layer() != null, missing);
    }

    private static void Settings()
    {
        var problems = new List<string>();
        OverlayChecks.SettingsFile(problems);
        Log.Message(Tag + "fixture XML migration, 0..7, legacy and invalid modes");
        Require(problems.Count == 0, string.Join(", ", problems));
        var s = LivingWorldMod.Stored;
        var old = (s.worldParties, s.simulateEconomy, s.borders);
        try
        {
            s.worldParties = s.simulateEconomy = s.borders = false;
            var menu = WorldOverlay.MenuEntries();
            Require(WorldOverlay.ImplementedModes.Last() == Mode && menu.Last().ticked && !menu.Last().Disabled
                && menu.Count(x => x.ticked) == 1 && new LivingWorldSettings { overlayModeRaw = 99 }.overlayMode == Mode, "menu/clamp");
            Probe("active with systems off", "missing Surface layer");
            using ((IDisposable)Activator.CreateInstance(AccessTools.Inner(typeof(LivingWorldMod), "RemovalScope")))
                Require(LivingWorldMod.PreparingForRemoval && WorldOverlay.Blocker(Mode) == OverlayBlock.Prepared, "preparation guard");
        }
        finally { (s.worldParties, s.simulateEconomy, s.borders) = old; }
    }

    internal sealed class Fixture : IDisposable
    {
        internal readonly Settlement A, B, Far;
        internal readonly Settlement[] Towns;
        internal readonly List<WorldObject> Groups = new();
        private readonly List<Pawn> pawns = new();
        private readonly List<Thing> engines = new();
        private readonly Dictionary<string, int> launches = new(WorldParty.StatLaunchedBy);
        private readonly LivingWorldComponent owner = Comp;
        private readonly Invitation invitation = Comp.invitation;
        private readonly List<PendingRevenge> revenge = Comp.revenge;
        private readonly List<PendingRefugees> refugees = Comp.refugees;
        private readonly List<TributaryRecord> tributaries = new(Comp.tributaries);
        private readonly int start = Tick;
        internal Fixture()
        {
            var towns = Find.WorldObjects.Settlements.Where(t => t.Spawned && t.HasName && t.Tile.Layer == Surface &&
                t.Faction is { Hidden:false, IsPlayer:false } && WorldParty.Owned(t, t.Faction) && Find.WorldReachability.CanReach(Find.CurrentMap.Tile, t.Tile))
                .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(Find.CurrentMap.Tile, t.Tile)).ToArray();
            Require(towns.Length >= 3, "SKIP need three reachable towns");
            A = towns[0];
            var trading = towns.Where(t => t.Tile != A.Tile && !A.Faction.HostileTo(t.Faction)).ToArray();
            Require(trading.Length >= 2, "SKIP need two public merchant destinations");
            B = trading.First();
            Far = trading.Last();
            Towns = towns;
            inFixture++;
        }

        /// <summary>v0.4 orbit fixture fix (run 1961de58860b): the flight fixture needs two surface tiles
        /// whose projections onto the flight's layer differ, but on a world whose orbit layer is coarser
        /// than the surface every tile can fall onto one orbit tile (the user's PC fast tour failed step 88
        /// that way: A and B projected onto the same orbit tile). Search the fixture's own tiles
        /// deterministically - the towns nearest the colony first, then the colony tile - no RNG; false when
        /// every candidate collapses onto one tile, which callers must then SKIP loudly, never fail on.</summary>
        internal bool TryProjectedPair(PlanetLayer layer, out PlanetTile from, out PlanetTile to)
        {
            from = to = default;
            var seen = new List<PlanetTile>();
            foreach (PlanetTile tile in Candidates())
            {
                PlanetTile projected = layer == Surface ? tile : layer.GetClosestTile_NewTemp(tile);
                if (!Invitations.TryTile(projected, out var l) || l != layer) continue;
                if (CollapseProjections && layer != Surface && seen.Count > 0) projected = seen[0];
                if (seen.Contains(projected)) continue;
                seen.Add(projected);
                if (seen.Count == 2) { from = seen[0]; to = seen[1]; return true; }
            }
            return false;
        }

        private IEnumerable<PlanetTile> Candidates()
        {
            yield return A.Tile;
            yield return B.Tile;
            yield return Far.Tile;
            foreach (var t in Towns) yield return t.Tile;
            if (Find.CurrentMap != null) yield return Find.CurrentMap.Tile;
        }

        internal WorldParty Party(PartyKindDef kind, byte mission = 0, Settlement goal = null, Faction faction = null, PlanetTile? tile = null)
        {
            var p = WorldParty.Launch(kind, faction ?? A.Faction, A, goal ?? B);
            Groups.Add(p);
            p.mission = mission;
            Require(p.Spawned && p.kind == kind && p.Tile == A.Tile && p.destinationId == (goal ?? B).ID, "party setup");
            if (tile.HasValue) p.Tile = tile.Value; // N10: stage on an empty reachable tile, computed after the launch assertion
            return p;
        }

        internal Caravan Caravan(Faction faction, PlanetTile? tile = null)
        {
            var pawn = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, faction);
            pawns.Add(pawn);
            var c = CaravanMaker.MakeCaravan(new[] { pawn }, faction, tile ?? A.Tile, true);
            Groups.Add(c);
            c.tweener.ResetTweenedPosToRoot();
            Require(c.ContainsPawn(pawn) && pawn.Faction == faction && c.pather.StartPath(B.Tile, null) && c.pather.Moving, "caravan assignment");
            c.pather.Paused = true;
            Require(c.pather.Paused && c.pather.Destination == B.Tile, "pause");
            return c;
        }

        internal void Records(Settlement town)
        {
            owner.revenge = new() { new() { homeId = town.ID, factionId = town.Faction.loadID, fireTicks = Tick + 111 } };
            owner.invitation = new() { townId = town.ID, factionId = town.Faction.loadID, createdTick = Tick - 22 };
            owner.refugees = new() { new() { fromName = town.Name, fireTicks = Tick + 333 } };
        }

        internal WorldObject Flight(string defName, PlanetLayer layer)
        {
            var def = DefDatabase<WorldObjectDef>.GetNamed(defName);
            // v0.4 orbit fixture fix: the premise is a pair whose projections onto the flight's layer differ.
            Require(TryProjectedPair(layer, out PlanetTile from, out PlanetTile to),
                $"SKIP no two fixture tiles project onto different {layer.Def.defName} tiles on this world");
            WorldObject obj;
            if (def == WorldObjectDefOf.Gravship)
            {
                var ship = (Gravship)Activator.CreateInstance(typeof(Gravship), true);
                var engine = (Building_GravEngine)ThingMaker.MakeThing(ThingDefOf.GravEngine);
                engines.Add(engine);
                engine.nameHidden = true;
                AccessTools.Field(typeof(Gravship), "engine").SetValue(ship, engine);
                obj = WorldObjectMaker.MakeWorldObject(def, ship);
                ship.destinationTile = to;
                Require(ship.Engine == engine && !ship.Label.NullOrEmpty(), "gravship engine");
            }
            else
            {
                obj = WorldObjectMaker.MakeWorldObject(def);
                ((TravellingTransporters)obj).destinationTile = to;
            }
            obj.SetFaction(Faction.OfPlayer);
            obj.Tile = from;
            Groups.Add(obj);
            Find.WorldObjects.Add(obj);
            Require(obj.Spawned && (PlanetTile)AccessTools.Field(obj.GetType(), "initialTile").GetValue(obj) == from, "flight registration");
            Vector3 last = Vector3.zero;
            foreach (float t in new[] { .25f, .75f })
            {
                AccessTools.Field(obj.GetType(), "traveledPct").SetValue(obj, t);
                Vector3 expected = Vector3.Slerp(layer.GetTileCenter(from), layer.GetTileCenter(to), t);
                Require((expected - obj.DrawPos).magnitude < .001f && expected != last, "vanilla interpolation");
                last = expected;
            }
            return obj;
        }

        public void Dispose()
        {
            inFixture--;
            owner.revenge = revenge;
            owner.refugees = refugees;
            owner.invitation = invitation;
            owner.tributaries = tributaries;
            foreach (var c in Groups.OfType<Caravan>())
                foreach (var pawn in pawns)
                    if (c.ContainsPawn(pawn)) c.RemovePawn(pawn);
            foreach (var o in Groups) if (o.Spawned) o.Destroy();
            foreach (var p in pawns)
            {
                if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                if (!p.Discarded && !p.Destroyed) p.Destroy();
                if (!p.Discarded) p.Discard(true);
                Require(!Find.WorldPawns.Contains(p), "retained pawn");
            }
            foreach (var engine in engines) if (!engine.Destroyed) engine.Destroy();
            WorldParty.StatLaunchedBy.Clear();
            foreach (var pair in launches) WorldParty.StatLaunchedBy.Add(pair.Key, pair.Value);
            Require(start == Tick, "fixture advanced");
        }
    }

    private static void Ground()
    {
        using var f = new Fixture();
        var player = f.Caravan(Faction.OfPlayer);
        var npc = f.Caravan(f.A.Faction);
        var merchant = f.Party(LWPartyDefOf.LW_Merchants);
        var camp = f.Party(LWPartyDefOf.LW_WarBand, Camps.Camp);
        var clear = f.Party(LWPartyDefOf.LW_WarBand, Camps.ClearCamp);
        var visitors = f.Party(LWPartyDefOf.LW_Visitors);
        var settlers = f.Party(LWPartyDefOf.LW_Settlers);
        var envoy = f.Party(LWPartyDefOf.LW_Envoy, faction: Faction.OfPlayer);
        var tribute = f.Party(LWPartyDefOf.LW_Tribute);
        settlers.destinationId = -1;
        settlers.destinationTile = default;
        Probe($"two assigned caravans and six defs at {f.A.Tile} to {f.B.Tile}", "no current rings, stops or assignment connectors");
        var check = new Sample(Surface);
        check.Row(player, MovementKind.PlayerCaravan, MovementStatus.Paused, f.B.Tile);
        check.Row(npc, MovementKind.NpcCaravan, MovementStatus.Present);
        check.Row(merchant, MovementKind.Merchants, MovementStatus.Outbound, f.B.Tile);
        check.Row(visitors, MovementKind.Visitors, MovementStatus.Outbound);
        check.Row(tribute, MovementKind.Tribute, MovementStatus.Outbound);
        var painted = check.Handle(merchant);
        var bases = Find.PlaySettings.showBasesExpandingIcons;
        try
        {
            Find.PlaySettings.showBasesExpandingIcons = false;
            Require(!check.Resolve(painted), "stale jump after hiding town");
            check.Read();
            check.Row(merchant, MovementKind.Merchants, MovementStatus.Outbound);
        }
        finally { Find.PlaySettings.showBasesExpandingIcons = bases; }
        check.Read();
        check.Row(settlers, MovementKind.Settlers, MovementStatus.Outbound);
        Require(check.S.IndexOf(f.A, false) < 0 && check.Detail(settlers).Destination == default(PlanetTile), "fixed/zero");
        var rows = check.S.Entries.ToArray();
        var vertices = check.PublicVertices();
        camp.destinationId = clear.destinationId = f.Far.ID;
        settlers.destinationTile = f.Far.Tile;
        check.Read();
        Require(rows.SequenceEqual(check.S.Entries) && vertices.SequenceEqual(check.PublicVertices()), "public retarget leak");
        check.Row(camp, MovementKind.Bandits, MovementStatus.Outbound);
        check.Row(clear, MovementKind.WarBand, MovementStatus.Outbound);
        check.Flags(clear, MovementDetail.PathNotComputed | MovementDetail.Clearing);
        check.Flags(camp, MovementDetail.PathNotComputed);
        player.pather.Paused = false;
        visitors.lw_npcVisit = true;
        check.Read();
        check.Row(player, MovementKind.PlayerCaravan, MovementStatus.AssignedDestination, f.B.Tile);
        check.Row(visitors, MovementKind.Visitors, MovementStatus.Outbound);
        player.pather.StopDead();
        Require(!player.pather.Moving && player.pather.Destination == f.B.Tile, "StopDead control");
        AccessTools.Field(typeof(WorldParty), "waitedTicks").SetValue(merchant, 1);
        camp.campUntilTick = Tick + 10;
        clear.phase = PartyPhase.Returning;
        clear.Tile = f.B.Tile;
        envoy.lw_abroadSince = 1;
        visitors.holdState = ArrivalHold.SendHome;
        tribute.Tile = default;
        var enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
            !x.Hidden && !x.defeated && FactionState.IsSimulated(x) && x.HostileTo(f.B.Faction));
        Require(enemy != null, "SKIP need a hostile siege attacker");
        var siege = f.Party(LWPartyDefOf.LW_WarBand, faction: enemy);
        siege.siegeFactionId = f.B.Faction.loadID;
        siege.siegeUntilTick = Tick;
        check.Read();
        check.Row(player, MovementKind.PlayerCaravan, MovementStatus.Idle);
        check.Row(merchant, MovementKind.Merchants, MovementStatus.AtCaravan);
        check.Row(camp, MovementKind.Bandits, MovementStatus.Camped);
        check.Row(clear, MovementKind.WarBand, MovementStatus.Returning);
        check.Row(envoy, MovementKind.Envoy, MovementStatus.Staying);
        check.Row(visitors, MovementKind.Visitors, MovementStatus.Holding);
        check.Row(siege, MovementKind.Siege, MovementStatus.Besieging, f.B.Tile);
        foreach (var stopped in new[] { merchant, camp, envoy, visitors, siege }) check.Flags(stopped, MovementDetail.None);
        check.Flags(clear, MovementDetail.PathNotComputed);
        Require(check.Detail(clear).Destination == f.A.Tile && !check.Detail(clear).Detail.HasFlag(MovementDetail.Clearing)
            && check.S.IndexOf(tribute, false) >= 0, "return and tile zero");
        visitors.holdState = default;
        visitors.phase = (PartyPhase)2;
        check.Read();
        check.Row(visitors, MovementKind.Visitors, MovementStatus.Present);
        Require(check.S.IndexOf(visitors, true) < 0, "unknown phase exposed intent or path");
    }

    private static void Flights()
    {
        using var f = new Fixture();
        var pod = f.Flight("TravellingTransporters", Surface);
        f.Flight("TravellingTransporters", Surface);
        if (ModsConfig.RoyaltyActive) f.Flight("TravelingShuttle", Surface);
        else Log.Message(Tag + "SKIP Royalty unavailable");
        if (ModsConfig.OdysseyActive)
        {
            f.Flight("PassengerShuttle", Surface);
            var orbit = Find.WorldGrid.PlanetLayers.Values.OfType<OrbitLayer>().First();
            if (f.TryProjectedPair(orbit, out _, out _))
            {
                f.Flight("Gravship", orbit);
                f.Flight("Gravship", orbit);
            }
            else
                Log.Message(Tag + $"SKIP orbit flights: every fixture tile projects onto one {orbit.Def.defName} tile on this world - the orbit layer is too coarse for the flight fixture");
        }
        else Log.Message(Tag + "SKIP Odyssey unavailable");
        Probe(string.Join(",", f.Groups.Select(o => o.def.defName)) + " .25/.75", "no flight markers or validated flight jumps");
        foreach (var flight in f.Groups)
        {
            var layer = flight.Tile.Layer;
            var check = new Sample(layer);
            var kind = flight.def.defName switch
            {
                "TravelingShuttle" => MovementKind.ImperialShuttle, "PassengerShuttle" => MovementKind.PassengerShuttle,
                "Gravship" => MovementKind.Gravship, _ => MovementKind.Pods
            };
            foreach (float t in new[] { .25f, .75f })
            {
                var painted = check.Handle(flight);
                long before = check.S.GeometryRevision;
                var prev = flight.DrawPos;
                AccessTools.Field(flight.GetType(), "traveledPct").SetValue(flight, t);
                check.Read();
                check.Row(flight, kind, MovementStatus.Airborne);
                Require(prev != flight.DrawPos && check.S.GeometryRevision == before + 1
                    && check.S.TryResolve(painted, check.Gate, out var current) && current == flight.DrawPos,
                    "painted jump lost across movement sample");
            }
            var invalid = new List<PlanetTile> { PlanetTile.Invalid, new(layer.TilesCount, layer), new(1, int.MaxValue) };
            foreach (var other in Find.WorldGrid.PlanetLayers.Values.Where(l => l != layer)) invalid.Add(new(0, other));
            foreach (string field in new[] { "initialTile", "destinationTile" })
            foreach (var bad in invalid)
            {
                check.Read();
                var click = check.Handle(flight);
                var info = AccessTools.Field(flight.GetType(), field);
                object saved = info.GetValue(flight);
                try
                {
                    info.SetValue(flight, bad);
                    Require(!check.Resolve(click), "invalid flight resolved");
                    check.Read();
                    Require(check.S.IndexOf(flight, false) < 0 && check.Detail(flight).Detail.HasFlag(MovementDetail.Unlocated), "bad endpoint visible");
                    if (layer == Surface) check.Row(flight == pod ? f.Groups[1] : pod, MovementKind.Pods, MovementStatus.Airborne);
                    else check.Row(f.Groups.Single(o => o != flight && o.Tile.Layer == layer), MovementKind.Gravship, MovementStatus.Airborne);
                }
                finally { info.SetValue(flight, saved); }
            }
        }
    }

    private static void DebugRecords()
    {
        using var f = new Fixture();
        f.Records(f.A);
        var envoy = f.Party(LWPartyDefOf.LW_Envoy);
        var unknown = f.Party(LWPartyDefOf.LW_Visitors);
        unknown.kind = null;
        var cleanup = f.Party(LWPartyDefOf.LW_Merchants);
        AccessTools.Field(typeof(WorldParty), "retryRemovalAt").SetValue(cleanup, Tick);
        var camp = f.Party(LWPartyDefOf.LW_WarBand, Camps.Camp);
        var clear = f.Party(LWPartyDefOf.LW_WarBand, Camps.ClearCamp);
        Probe($"pending revenge/invitation/refugees, camp, clearing, cleanup and unknown at {f.A.ID}", "no gated debug sources and intentions");
        var check = new Sample(Surface);
        var s = check.S;
        var pub = s.Entries.ToArray();
        envoy.mission++;
        s.SetDebug(false);
        check.Read();
        Require(pub.SequenceEqual(s.Entries) && s.DebugEntries.Count == 0, "debug changed public rows");
        s.SetDebug(true);
        check.Read();
        Require(check.Detail(cleanup).Detail.HasFlag(MovementDetail.Finishing) && check.Detail(unknown).Detail.HasFlag(MovementDetail.UnknownKind), "unknown/cleanup");
        foreach (var o in new[] { camp, clear, envoy })
            Require(!s.Entries[s.IndexOf(o, false)].Destination.Valid && check.Detail(o).Destination == f.B.Tile, "private destination");
        var r = Comp.revenge.Single();
        var invite = Comp.invitation;
        var a = check.Pending(MovementStatus.PendingCheck, r.fireTicks);
        var b = check.Pending(MovementStatus.Created, invite.createdTick);
        Require(check.Resolve(a) && check.Resolve(b) && !check.Resolve(check.Pending(MovementStatus.QuestCheck, Tick + 333)), "pending controls");
        Comp.invitation = null;
        Require(!check.Resolve(b), "cancel");
        Comp.invitation = invite;
        invite.state = InviteState.Dispatched;
        Require(!check.Resolve(b), "dispatch");
        Comp.revenge[0] = new() { homeId = r.homeId, factionId = r.factionId, fireTicks = r.fireTicks };
        Require(!check.Resolve(a), "record replacement");
        Comp.revenge[0] = r;
        r.fireTicks++;
        Require(!check.Resolve(a), "time change");
        check.Read();
        a = check.Pending(MovementStatus.PendingCheck, r.fireTicks);
        r.queued = true;
        Require(!check.Resolve(a), "handoff");
        r.fireTicks = Tick - 1;
        check.Read();
        a = check.Pending(MovementStatus.HandedOff, r.fireTicks);
        var owner = f.A.Faction;
        var factions = Find.FactionManager.AllFactionsListForReading;
        int slot = factions.IndexOf(owner);
        var hidden = owner.hidden;
        try
        {
            owner.hidden = true;
            check.Read();
            Require(!s.Entries[s.IndexOf(envoy, false)].Destination.Valid && check.Detail(envoy).Detail.HasFlag(MovementDetail.HiddenFaction), "hidden");
            a = check.Pending(MovementStatus.HandedOff, r.fireTicks);
            factions[slot] = new Faction { loadID = owner.loadID, def = owner.def };
            Require(!check.Resolve(a), "same ID replacement");
        }
        finally { factions[slot] = owner; owner.hidden = hidden; }
        var adjacent = new List<PlanetTile>();
        Surface.GetTileNeighbors(f.A.Tile, adjacent);
        var tile = adjacent.First(t => !Find.WorldObjects.AnySettlementAt(t) && Find.WorldReachability.CanReach(t, f.A.Tile));
        var source = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
        source.Tile = tile;
        source.Name = "Movement test town";
        source.SetFaction(owner);
        f.Groups.Add(source);
        Find.WorldObjects.Add(source);
        r.homeId = source.ID;
        check.Read();
        Require(!check.Resolve(check.Pending(MovementStatus.HandedOff, r.fireTicks)), "retargeted record silently rebound");
        Comp.revenge[0] = r = new PendingRevenge { homeId = source.ID, factionId = owner.loadID, queued = true, fireTicks = Tick - 1 };
        check.Read();
        a = check.Pending(MovementStatus.HandedOff, r.fireTicks);
        Require(check.Resolve(a) && !s.TryResolve(a, check.Gate with { Layer = null }, out _), "layer mismatch");
        source.SetFaction(Faction.OfPlayer);
        Require(!check.Resolve(a), "transfer");
        source.SetFaction(owner);
        Require(check.Resolve(a), "restored source");
        source.Destroy();
        Require(!check.Resolve(a), "destruction");
        check.Read();
        Require(!check.Resolve(check.Pending(MovementStatus.HandedOff, r.fireTicks)), "destroyed source rebound");
        DebugViewSettings.drawWorldObjects = false;
        check.Read();
        Require(s.Entries.Count == 0 && check.Detail(clear).Detail.HasFlag(MovementDetail.Suppressed), "draw switch");
        Prefs.DevMode = false;
        check.Read();
        Require(!s.ShowDebug && s.DebugEntries.Count == 0 && s.Entries.Count == 0, "DevMode revocation");
    }

    private static (int id, int origin, int target, int owner, PlanetTile tile, Vector3 pos, int tick) saved;
    private static MovementClick oldParty, oldSource;
    private static void Save()
    {
        using var f = new Fixture();
        var p = WorldParty.Launch(LWPartyDefOf.LW_Merchants, f.A.Faction, f.A, f.B);
        saved = (p.ID, f.A.ID, f.B.ID, f.A.Faction.loadID, p.Tile, p.DrawPos, Tick);
        Verify(p);
        Log.Message(Tag + "fixture save " + saved);
        var settings = LivingWorldMod.Stored;
        var prev = settings.overlayMode;
        try
        {
            settings.overlayMode = Mode;
            f.Records(f.A);
            var check = new Sample(Surface, WorldDrawLayer_LWMovement.ForCurrentWorld().Snapshot);
            Require(check.S.ShowDebug, "pre-save debug choice lost");
            oldParty = check.Handle(p);
            oldSource = check.Pending(MovementStatus.PendingCheck, Tick + 111);
            Require(check.Resolve(oldParty) && check.Resolve(oldSource), "pre-save handles");
        }
        finally { settings.overlayMode = prev; }
    }

    private static void Verify(WorldParty p) =>
        Require(p.Spawned && p.kind == LWPartyDefOf.LW_Merchants && p.Tile == saved.tile && p.phase == PartyPhase.Outbound
            && p.originId == saved.origin && p.destinationId == saved.target && p.Faction.loadID == saved.owner
            && p.DrawPos == saved.pos && Tick == saved.tick, "round trip mismatch");

    private static void Reload()
    {
        var p = WorldParty.All.Single(o => o.ID == saved.id);
        try
        {
            Verify(p);
            Probe($"reloaded merchant {p.ID} at {Tick}", "no snapshot epoch or reload-safe clicks");
            var s = WorldDrawLayer_LWMovement.ForCurrentWorld().Snapshot;
            Require(!s.ShowDebug && s.Samples == 0, "reload state");
            using var f = new Fixture();
            f.Records(p.Origin);
            var check = new Sample(Surface, s, debug: false);
            Require(!s.ShowDebug && s.DebugEntries.Count == 0 && s.Samples == 1, "first loaded sample exposed debug");
            check.Row(p, MovementKind.Merchants, MovementStatus.Outbound, p.Destination.Tile);
            s.SetDebug(true);
            check.Read();
            check.Flags(p, MovementDetail.PathNotComputed);
            var current = check.Handle(p);
            var source = check.Pending(MovementStatus.PendingCheck, Tick + 111);
            Require(current.Epoch != oldParty.Epoch && check.Resolve(current) && check.Resolve(source)
                && !check.Resolve(oldParty) && !check.Resolve(oldSource) && !check.Resolve(current with { Epoch = oldParty.Epoch })
                && !check.Resolve(source with { Epoch = oldSource.Epoch }), "stale epoch");
            check.Row(p, MovementKind.Merchants, MovementStatus.Outbound, p.Destination.Tile);
            Require(p.MovementNeedsPath, "reload did not reset the path");
            long rev = s.Revision, build = check.G.Builds;
            check.Read();
            Require(s.Revision == rev && check.G.Builds == build, "unchanged rebuild");
            p.destinationId = f.Far.ID;
            Require(!check.Resolve(current), "stale target");
            check.Read();
            Require(s.Revision == ++rev && check.G.Builds == ++build && !check.Resolve(current), "retarget");
            using var caravanFixture = new Fixture();
            caravanFixture.Caravan(Faction.OfPlayer);
            Require(p.Tile == caravanFixture.A.Tile, "merchant wait setup");
            var waited = AccessTools.Field(typeof(WorldParty), "waitedTicks");
            waited.SetValue(p, 1);
            check.Read();
            check.Row(p, MovementKind.Merchants, MovementStatus.AtCaravan);
            check.Flags(p, MovementDetail.None);
            p.holdState = ArrivalHold.Waiting;
            check.Read();
            check.Row(p, MovementKind.Merchants, MovementStatus.Holding);
            check.Flags(p, MovementDetail.None);
            p.holdState = default;
            waited.SetValue(p, 0);
            p.Tile = f.B.Tile;
            p.phase = PartyPhase.Returning;
            check.Read();
            check.Row(p, MovementKind.Merchants, MovementStatus.Returning);
            Require(check.Detail(p).Destination == f.A.Tile, "missing debug return");
            check.Flags(p, MovementDetail.PathNotComputed);
            current = check.Handle(p);
            p.Destroy();
            f.Party(LWPartyDefOf.LW_Merchants);
            Require(!check.Resolve(current), "replacement");
            check.Read();
            Require(s.IndexOf(p, false) < 0, "missing despawn");
            foreach (var other in Find.WorldGrid.PlanetLayers.Values.Where(l => l != Surface))
            {
                var old = check.Gate;
                long layerRevision = s.Revision;
                s.Refresh(s.ReadGate(other, true), 100);
                Require(s.Revision == layerRevision + 1 && !check.G.CanSubmit(0, old), "stale layer");
                s.Refresh(old, 101);
            }
            check.G.Invalidate();
            Require(check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1)) && check.G.BuildIfChanged(s, check.Gate, new(2, .2f, 1)), "scale/invalidate");
        }
        finally { if (p.Spawned) p.Destroy(); }
    }

    private static void Scale()
    {
        using var f = new Fixture();
        f.Records(f.A);
        var parties = Enumerable.Range(0, 300).Select(_ => f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far)).ToArray();
        f.Party(LWPartyDefOf.LW_WarBand, Camps.ClearCamp);
        Require(parties.Select(p => p.ID).Distinct().Count() == 300 && f.Far.Tile != f.A.Tile, "scale setup");
        Probe("300 registered merchants with distinct goals", "no batched geometry for 300 groups");
        var check = new Sample(Surface);
        foreach (var o in parties) check.Row(o, MovementKind.Merchants, MovementStatus.Outbound, f.Far.Tile);
        var g = check.G;
        Log.Message($"{Tag}scale coverage: publicBatches={g.Batches.Count(b => !b.Debug)} maxVertices={(g.Batches.All(b => b.Vertices <= 40000))} " +
            $"dash24={g.Ranges.Any(r => r.DashCount == 24)} debugDashes={g.Ranges.Any(r => r.Debug && r.DashCount > 0)} " +
            $"publicRings={g.Ranges.Count(r => !r.Debug && r.MarkerVertices > 0)}");
        Require(g.Batches.Count(b => !b.Debug) >= 1 && g.Batches.All(b => b.Vertices <= 40000)
            && g.Ranges.Any(r => r.DashCount == 24) && g.Ranges.Any(r => r.Debug && r.DashCount > 0)
            // v0.5 round 2: public rings are retired, so at this scale no public range carries ring vertices;
            // the debug pass keeps its diagnostic dashes instead of the old marker-only debug range.
            && g.Ranges.Where(r => !r.Debug).All(r => r.MarkerVertices == 0), "batch coverage");
        long builds = g.Builds;
        check.Read();
        Require(builds == g.Builds, "rebuilt stable geometry");
        var savedBatches = g.Batches.Select(b => (vertices: g.Vertices.GetRange(b.FirstVertex, b.Vertices),
            colours: g.Colours.GetRange(b.FirstVertex, b.Vertices), indices: g.Triangles.GetRange(b.FirstIndex, b.Indices))).ToArray();
        var mover = parties[0];
        var painted = check.Handle(mover);
        int dirty = g.Ranges.Single(r => !r.Debug && r.Row == painted.Index).Batch;
        mover.Tile = f.B.Tile;
        check.Read();
        Require(check.Resolve(painted) && g.Batches.Count == savedBatches.Length, "tile crossing invalidated painted jump or batch fixture");
        for (int i = 0; i < savedBatches.Length; i++)
        {
            var b = savedBatches[i];
            Require(g.Matches(g.Batches[i], b.vertices, b.colours, b.indices) == (i != dirty), $"wrong dirty batch {i}");
        }
        // Break the pending scan after the live pass has accumulated input. The next sample must start clean.
        var records = Comp.revenge;
        bool fired = false;
        try
        {
            Comp.revenge = null;
            check.S.Collect(Surface, true, true);
        }
        catch (NullReferenceException) { fired = true; }
        finally { Comp.revenge = records; }
        Require(fired, "pending scan fault did not fire");
        Require(!check.S.Current(check.Gate) && check.S.Entries.Count == 0 && check.S.DebugEntries.Count == 0,
            "partial sample remained usable");
        check.S.SetDebug(true);
        check.Read();
        check.Row(parties[0], MovementKind.Merchants, MovementStatus.Outbound, f.Far.Tile);
        Require(check.Resolve(check.Pending(MovementStatus.PendingCheck, Tick + 111)), "failed sample poisoned next pass");
        Log.Message($"{Tag}300 vertices={g.Vertices.Count} batches={g.Batches.Count}");
    }

    // v0.4 4.6 C1: brief siege emphasis. One live eligible siege band among 300 merchants; gate, selection and clock injected;
    // CPU geometry only (counts, connectors, ring vertices); expiry between samples, hidden objects, debug/mode toggles,
    // layer swap, deselect, despawn, same-ID replacement, reorder, owner change, reload, camp/clearing exclusion, arm deadline.
    private static void Emphasis()
    {
        using var f = new Fixture();
        var parties = Enumerable.Range(0, 300).Select(_ => f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far)).ToArray();
        var enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
            !x.Hidden && !x.defeated && FactionState.IsSimulated(x) && x.HostileTo(f.B.Faction));
        Require(enemy != null, "SKIP need a hostile siege attacker");
        var siege = f.Party(LWPartyDefOf.LW_WarBand, faction: enemy);
        siege.siegeUntilTick = Tick;
        siege.siegeFactionId = f.B.Faction.loadID; // a live AddSieges row at B (Besieging => PublicGoal)
        var camp = f.Party(LWPartyDefOf.LW_WarBand, Camps.Camp);
        var clear = f.Party(LWPartyDefOf.LW_WarBand, Camps.ClearCamp);
        var matter = new Matter { kind = MatterKind.Siege, sortId = siege.ID, target = new GlobalTargetInfo(siege) };
        // B is held by the colony, so the march is genuinely relevant (Relevant → HeldFor) and Build carries the row.
        Comp.tributaries.Add(new TributaryRecord { settlementId = f.B.ID, state = TributaryState.Held, townName = f.B.Label });
        Require(OpenMatters.Build(Tick).Any(m => m.kind == MatterKind.Siege && m.sortId == siege.ID), "no eligible Region row");
        Require(MovementOverlay.SiegeRowCurrent(matter, Tick) == siege, "recheck rejected the live band");
        Require(MovementOverlay.SiegeRowCurrent(new Matter { kind = MatterKind.Siege, sortId = siege.ID + 1, target = matter.target }, Tick) == null, "stale id accepted");
        Require(MovementOverlay.SiegeRowCurrent(new Matter { kind = MatterKind.Siege, sortId = camp.ID, target = new GlobalTargetInfo(camp) }, Tick) == null, "camp accepted");
        Require(MovementOverlay.SiegeRowCurrent(new Matter { kind = MatterKind.Siege, sortId = clear.ID, target = new GlobalTargetInfo(clear) }, Tick) == null, "clearing accepted");
        Probe("eligible Region rows rechecked at click", "300 merchants + camp + clearing present");

        var check = new Sample(Surface);
        var s = check.S;
        int index = s.IndexOf(siege, false);
        Require(index >= 0, "siege band has no public row");
        Vector3[] Slice(MovementRange r) => check.G.Vertices.GetRange(r.FirstVertex, r.MarkerVertices).ToArray();
        Vector3[] RingAt(int row) => Slice(check.G.Ranges.FirstOrDefault(r => !r.Debug && r.Row == row));
        // v0.5 5.3 A8: the first dash vertex of a row (rings paint first); a dashed row beside the selection dims
        Color32 DashColor(int row)
        {
            var r = check.G.Ranges.Single(x => !x.Debug && x.Row == row);
            return check.G.Colours[r.FirstVertex + r.MarkerVertices];
        }
        static bool SameColor(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
        s.Highlight(siege, check.Now);
        Require(s.PaintedIndex == -1, "painted before the first refresh");
        var baseRanges = check.G.Ranges.ToArray();
        var baseSlices = baseRanges.Where(r => !r.Debug).ToDictionary(r => r.Row, Slice);
        int dashRow = -1;
        for (int i = 0; i < s.Entries.Count; i++)
            if (i != index && check.G.Ranges.Any(x => !x.Debug && x.Row == i && x.DashCount > 0)) { dashRow = i; break; }
        Require(dashRow >= 0, "SKIP no dashed row beside the selected one");
        var dashBase = DashColor(dashRow);

        Find.WorldSelector.Select(siege, playSound: false);
        s.Refresh(check.Gate, check.Now + .05);
        check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1));
        Require(check.G.GeometryProblem() == null, check.G.GeometryProblem());
        Require(s.PaintedIndex == index && Find.WorldSelector.IsSelected(siege), "not painted after validation");
        // v0.4 review 28: a steady warmed measurement — the painted state has to settle over repeated repaints,
        // not be read off one sample. v0.4 N16: the clock is held at +1 second for the stability loop - a fixed
        // origin advanced by 0.05 s per sample reaches the +4 s expiry at sample 80, so the only state that could
        // stay stable for 120 samples was -1 - and the target index is required on every sample. The independent
        // expiry checks below are unchanged.
        int painted = s.PaintedIndex;
        int stable = 0;
        double hold = check.Now + 1; // v0.4 N16: hold the clock inside the +4 s expiry for the whole loop
        for (int k = 0; k < 120; k++)
        {
            s.Refresh(check.Gate, hold);
            check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1));
            Require(s.PaintedIndex == index, $"emphasis lost its target at stability sample {k} (painted={s.PaintedIndex})");
            stable = s.PaintedIndex == painted ? stable + 1 : 0;
            painted = s.PaintedIndex;
        }
        Require(stable == 120 && s.PaintedIndex == index, $"emphasis never reached a steady painted state (stable={stable})");
        Require(Find.WorldSelector.IsSelected(siege), "selection lost during the steady measurement");
        Require(!SameColor(DashColor(dashRow), dashBase), "A8 did not dim the other connectors");
        var ranges = check.G.Ranges.ToArray();
        Require(ranges.Length == baseRanges.Length, "range count changed");
        int emphasised = 0;
        for (int i = 0; i < ranges.Length; i++)
        {
            var b = baseRanges[i];
            // v0.5 relation markers: the public rings are retired, so the base carries no ring anywhere; arming the
            // emphasis gives the one painted row its ring back (widened). Every other count stays identical.
            Require(ranges[i].Debug == b.Debug && ranges[i].Row == b.Row && ranges[i].Batch == b.Batch
                && ranges[i].DashCount == b.DashCount && ranges[i].DotVertices == b.DotVertices
                && (ranges[i].MarkerVertices == b.MarkerVertices
                    || (b.Row == index && ranges[i].MarkerVertices > b.MarkerVertices)), $"counts changed at {i}");
            if (b.Debug) continue;
            bool same = Slice(ranges[i]).SequenceEqual(baseSlices[b.Row]);
            Require(same == (b.Row != index), $"ring mismatch at {i}");
            if (!same) emphasised++;
        }
        Require(emphasised == 1, "widened more than the one ring");
        // The emphasised ring keeps the v0.4 D2 siege rim — the only place a public ring survives (v0.5 retirement).
        // v0.5 round 2: with the rings retired, range positions no longer equal row indexes — select by Row.
        var emphasisedRange = ranges.First(r => !r.Debug && r.Row == index);
        var emphasisedColours = check.G.Colours.GetRange(emphasisedRange.FirstVertex, emphasisedRange.MarkerVertices);
        Log.Message($"{Tag}emphasis ring: vertices={emphasisedRange.MarkerVertices} colours={emphasisedColours.Count} " +
            $"siege={emphasisedColours.Count(c => c.Equals(MovementGeometry.SiegeRim))} first={emphasisedColours.FirstOrDefault()}");
        Require(emphasisedColours.Contains(MovementGeometry.SiegeRim), "the emphasised ring lost the siege rim (D2)");

        // Expiry between samples: armed 4 real seconds earlier; a refresh past expiry inside the cadence invalidates without resampling.
        s.Highlight(siege, 100);
        s.Refresh(check.Gate, 103.99);
        Require(s.PaintedIndex == index, "not painted at 103.99");
        long rev = s.GeometryRevision, samples = s.Samples;
        s.Refresh(check.Gate, 104.05);
        Require(s.Samples == samples && s.GeometryRevision == rev + 1 && s.PaintedIndex == -1, "expiry between samples");
        check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1));
        Require(RingAt(index).SequenceEqual(baseSlices[index]), "ring did not shrink back");
        // v0.5 5.3 R5: dimming follows ordinary selection, not the emphasis lifetime — the selection survives
        // the expiry, so the connectors stay dimmed; losing the selection invalidates the dim.
        Require(!SameColor(DashColor(dashRow), dashBase), "A8 dim dropped with emphasis while selected");
        Find.WorldSelector.Deselect(siege);
        s.Refresh(check.Gate, 104.1);
        check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1));
        Require(SameColor(DashColor(dashRow), dashBase), "A8 dim survived selection loss");
        Find.WorldSelector.Select(siege, playSound: false);
        s.Refresh(check.Gate, 104.15);
        check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1));
        Require(!SameColor(DashColor(dashRow), dashBase), "A8 dim did not return with selection");

        // Hidden objects: drawWorldObjects off clears the emphasis even while armed and selected.
        s.Highlight(siege, 200);
        s.Refresh(check.Gate, 200);
        Require(s.PaintedIndex == index, "not painted for hide");
        var oldDraw = DebugViewSettings.drawWorldObjects;
        try
        {
            DebugViewSettings.drawWorldObjects = false;
            s.Refresh(check.Gate, 200.05);
            Require(s.PaintedIndex == -1, "hidden objects kept emphasis");
        }
        finally { DebugViewSettings.drawWorldObjects = oldDraw; }

        // Debug toggle: public emphasis survives; the debug pass never carries it.
        s.Highlight(siege, 300);
        s.Refresh(check.Gate, 300);
        Require(s.PaintedIndex == index, "not painted for debug");
        s.SetDebug(false);
        s.Refresh(check.Gate, 300.05);
        Require(s.PaintedIndex == index && !s.ShowDebug, "debug toggle dropped public emphasis");
        s.SetDebug(true);
        s.Refresh(check.Gate, 300.1);
        Require(s.PaintedIndex == index, "debug restore dropped emphasis");

        // Mode exit: Reset clears the binding (WorldOverlay's removal path calls it).
        s.Reset();
        Require(s.PaintedIndex == -1 && s.HighlightedIndex(check.Gate, 301) == -1, "reset kept emphasis");

        // v0.4 N25: a Reset empties the objects index and an inactive refresh never builds it; a click landed before
        // the first active sample must survive an inactive refresh (pending focus judged by live holder membership and
        // expiry only) and paint on the first active one. Reset -> click -> inactive refresh -> active refresh.
        s.Reset();
        s.Highlight(siege, 302);
        var inactive = new MovementGate(Surface, false, true, true, LivingWorldMod.Stored.mapDetail);
        s.Refresh(inactive, 302.05);
        Require(s.PaintedIndex == -1, "N25: an inactive refresh resolved a pending focus without a sample");
        s.Refresh(check.Gate, 302.1);
        Require(s.PaintedIndex == index, $"N25: pending focus dropped before the first active sample (painted={s.PaintedIndex})");

        // Layer swap: leaving the sampled layer clears and never re-emphasises on return.
        var orbit = Find.WorldGrid.PlanetLayers.Values.FirstOrDefault(l => l != Surface);
        Require(orbit != null, "SKIP need a second layer");
        s.Highlight(siege, 400);
        s.Refresh(check.Gate, 400);
        Require(s.PaintedIndex == index, "not painted for layer");
        s.Refresh(s.ReadGate(orbit, true), 400.05);
        Require(s.PaintedIndex == -1, "layer swap kept emphasis");
        s.Refresh(check.Gate, 400.1);
        Require(s.PaintedIndex == -1, "emphasis returned after layer swap");

        // Deselect keeps the existing overlay selection behaviour: no selection, no emphasis.
        s.Highlight(siege, 500);
        s.Refresh(check.Gate, 500);
        Require(s.PaintedIndex == index, "not painted for deselect");
        Find.WorldSelector.Deselect(siege);
        long rev2 = s.GeometryRevision;
        s.Refresh(check.Gate, 500.05);
        Require(s.GeometryRevision == rev2 + 1 && s.PaintedIndex == -1, "deselect kept emphasis");
        Find.WorldSelector.Select(siege, playSound: false);

        // Despawn then a same-ID replacement: the holder map refuses the new instance.
        s.Highlight(siege, 600);
        s.Refresh(check.Gate, 600);
        Require(s.PaintedIndex == index, "not painted for despawn");
        siege.Destroy();
        s.Refresh(check.Gate, 600.05);
        Require(s.PaintedIndex == -1, "despawn kept emphasis");
        var replace = f.Party(LWPartyDefOf.LW_WarBand, faction: enemy);
        // The tracker keys on the ID at Add time, so swap the ID before re-registering.
        Find.WorldObjects.Remove(replace);
        replace.ID = siege.ID;
        Find.WorldObjects.Add(replace);
        replace.siegeUntilTick = Tick;
        replace.siegeFactionId = f.B.Faction.loadID;
        s.Refresh(check.Gate, 601);
        int rIdx = s.IndexOf(replace, false);
        Require(rIdx >= 0 && s.PaintedIndex == -1,
            $"replacement emphasised: idx={rIdx} painted={s.PaintedIndex} spawned={replace.Spawned} destroyed={replace.Destroyed} pos={replace.TryMovementPosition(out _)}");

        // Reorder: parties[0] despawns before the emphasised one; the index resolves afresh, no saved ordinal.
        int before = s.IndexOf(replace, false);
        Find.WorldSelector.Select(replace, playSound: false);
        s.Highlight(replace, 700);
        s.Refresh(check.Gate, 700);
        Require(before >= 0 && s.PaintedIndex == before, "not painted for reorder");
        parties[0].Destroy();
        s.Refresh(check.Gate, 701);
        Require(s.IndexOf(replace, false) == before - 1 && s.PaintedIndex == before - 1, "reorder lost the emphasis");

        // Owner change: the bound instance changing faction clears the emphasis.
        var ownerBand = f.Party(LWPartyDefOf.LW_WarBand, faction: enemy);
        ownerBand.siegeUntilTick = Tick;
        ownerBand.siegeFactionId = f.B.Faction.loadID;
        Find.WorldSelector.Select(ownerBand, playSound: false);
        s.Highlight(ownerBand, 800);
        s.Refresh(check.Gate, 800);
        int oi = s.IndexOf(ownerBand, false);
        Require(oi >= 0 && s.PaintedIndex == oi, "not painted for owner");
        ownerBand.SetFaction(Faction.OfPlayer);
        s.Refresh(check.Gate, 800.05);
        Require(s.PaintedIndex == -1, "owner change kept emphasis");

        // Camp and clearing bands: never emphasised, even selected and whatever the click says.
        Find.WorldSelector.Select(camp, playSound: false);
        s.Highlight(camp, 900);
        s.Refresh(check.Gate, 900);
        Require(s.PaintedIndex == -1 && s.HighlightedIndex(check.Gate, 900.05) == -1, "camp band emphasised");
        Find.WorldSelector.Select(clear, playSound: false);
        s.Highlight(clear, 901);
        s.Refresh(check.Gate, 901.05);
        Require(s.PaintedIndex == -1, "clearing band emphasised");
        s.Highlight(null, 902);
        Require(s.PaintedIndex == -1, "null highlight kept emphasis");

        // Arm deadline: a jump that lands after the deadline does not arm (the click path's honest window).
        Find.WorldSelector.Select(replace, playSound: false);
        Require(MovementOverlay.ArmSelected(replace, replace.ID, 950, 954), "arm rejected inside deadline");
        Require(!MovementOverlay.ArmSelected(replace, replace.ID, 955, 954), "arm accepted past deadline");
        Require(!MovementOverlay.ArmSelected(replace, replace.ID + 1, 950, 954), "arm accepted wrong id");
        Find.WorldSelector.Deselect(replace);
        Require(!MovementOverlay.ArmSelected(replace, replace.ID, 950, 954), "arm accepted unselected");
        Find.WorldSelector.Select(replace, playSound: false);

        // v0.4 review 28: Reset gives a fresh snapshot epoch, not a world reload — the real reload cycle is the
        // plan's BeforeSave/AfterReload, and Case 7 (Emphasis) runs inside AfterReload. This assertion checks the
        // epoch-reset semantics only.
        s.Reset();
        Require(s.PaintedIndex == -1, "reload kept emphasis");
    }

    /// <summary>Fix round 2 N5: the near-goal set must come from the sample being committed. The first sample after a
    /// Reset while paused saw the previous (empty) sample on the old order, so a goal that just came near lost its
    /// connector line and the geometry key never rebuilt it (paused positions do not change).</summary>
    private static void PausedNearTiles()
    {
        var settings = LivingWorldMod.Stored;
        var savedDetail = settings.mapDetail;
        try
        {
            Require(Layer() != null, "no movement draw layer");
            var S = Layer().Snapshot;
            PlanetTile home = Neighbourhood.Home?.Tile ?? PlanetTile.Invalid;
            Require(home.Valid, "SKIP the colony home tile is not set");
            float radius = Neighbourhood.RadiusNoStore(home, Tuning.T.newsNearRange);
            using var f = new Fixture();
            // v0.4 M8 diagnosis: a row only carries a destination when the party's goal is its public goal - a
            // town on another tile than the party (MovementOverlay.Describe) of a faction the party's faction is
            // not hostile to (WorldParty.HasPublicGoal). The old picker took the first named public town within
            // the radius, so on a world whose first such town is a hostile faction's (the local v0.4 rerun:
            // Gasqusqua hostile to the colony's nearest town's Refugee Empire) the row's destination was honestly
            // Invalid (-1,0) and the case failed. Pick a town that can be the party's public goal; stage one
            // beside the colony when none exists within the radius.
            Settlement near = null;
            foreach (Settlement t in Find.WorldObjects.Settlements)
                if (t is { Spawned: true, HasName: true } && t.Faction is { Hidden: false } && t.Tile.Layer == home.Layer
                    && t.Tile != f.A.Tile && !f.A.Faction.HostileTo(t.Faction) && WorldParty.Owned(t, t.Faction) // HasPublicGoal's own test
                    && Find.WorldGrid.ApproxDistanceInTiles(home, t.Tile) <= radius) { near = t; break; }
            if (near == null)
            {
                // Fix round 3 N26: stage the public nearby goal instead of skipping — a skipped case must never
                // count as a pass. The staged town dies with the fixture.
                var neighbors = new List<PlanetTile>();
                home.Layer.GetTileNeighbors(home, neighbors);
                PlanetTile spot = default;
                foreach (PlanetTile t in neighbors)
                    if (!Find.WorldObjects.AnySettlementAt(t) && Find.WorldReachability.CanReach(t, home)) { spot = t; break; }
                Require(spot != default(PlanetTile), "SKIP no free tile beside the colony to stage the neighbourhood goal on");
                // The product's founding path: a hand-made settlement has no seeded economy, so CompSettlementLife.Active
                // (and with it Owned/HasPublicGoal) is false and it could never read as the party's public goal.
                Settlement staged = SettlementOps.Found(f.A.Faction, spot, 100f);
                f.Groups.Add(staged);
                Require(staged is { Spawned: true, HasName: true } && !staged.Faction.Hidden && staged.Tile.Layer == home.Layer
                    && Find.WorldGrid.ApproxDistanceInTiles(home, staged.Tile) <= radius,
                    "the staged neighbourhood town does not read as a public nearby goal");
                near = staged;
                Log.Message($"{Tag}M8 fixture: staged the neighbourhood goal {staged.Label} at {spot} (no usable named public town existed within the {radius:F1}-tile radius)");
            }
            var party = f.Party(LWPartyDefOf.LW_Merchants, goal: near);
            Require(party.PublicGoal, "the near town is not the merchant's public goal - the case's premise is broken");
            var keepsExtra = AccessTools.Method(typeof(MovementOverlay), "ColonyKeepsExtra");
            Require(keepsExtra != null, "the colony extra-mark filter is missing (fix 06 is not implemented)");
            settings.mapDetail = MapDetailLevel.ColonyFocused;
            S.Reset(); // the first sample after a reset: the near set must be built from the rows this sample commits
            S.Refresh(S.ReadGate(Surface, true), 0.5);
            int index = S.IndexOf(party, false);
            Require(index >= 0, "the staged merchant is missing from the first sample after Reset");
            var row = S.Entries[index];
            Require(row.Destination == near.Tile, $"the goal is not the near town ({row.Destination} vs {near.Tile})");
            Require((bool)keepsExtra.Invoke(S, new object[] { row }),
                "fix N5: the first sample after Reset sees an empty near set - the near goal lost its connector mark");
            Log.Message($"{Tag}fixture M8: the first paused sample after Reset kept the near goal {near.Label}");
        }
        finally { settings.mapDetail = savedDetail; }
    }

    /// <summary>v0.4 N31: the Region page's real row-click handler (Page_Region.ClickMatterTarget, extracted from the
    /// draw path) drives the item-20 behaviour: a stale siege row is refused and clears the old focus without jumping,
    /// an unrelated row jumps to its target and clears the old focus too, a failed arm clears the old focus and escapes
    /// the source tab in Movement mode only - outside it a siege click keeps the source tab.</summary>
    private static void RowClicks()
    {
        using var f = new Fixture();
        var enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
            !x.Hidden && !x.defeated && FactionState.IsSimulated(x) && x.HostileTo(f.B.Faction));
        Require(enemy != null, "SKIP need a hostile siege attacker");
        var siege = f.Party(LWPartyDefOf.LW_WarBand, faction: enemy);
        siege.siegeFactionId = f.B.Faction.loadID;
        siege.siegeUntilTick = Tick;
        // v0.4 N31: B held as a tributary so Sieges.Relevant accepts the band (the tour's StageSiegeBand shape);
        // the Fixture's Dispose puts the tributary list back.
        Comp.tributaries.Add(new TributaryRecord { settlementId = f.B.ID, state = TributaryState.Held, townName = f.B.Label });
        int tick = Tick;
        Matter row = OpenMatters.Build(tick).FirstOrDefault(m => m.kind == MatterKind.Siege && m.sortId == siege.ID);
        Require(row != null, "SKIP the staged siege produced no Region row");
        var page = new Page_Region();
        var s = Layer().Snapshot;
        Require(s != null, "no movement snapshot");
        // Paint a real focus on the siege band (selected, shown, in the sample): every click below must clear it.
        s.Reset();
        s.Refresh(s.ReadGate(Surface, true), 900);
        int idx = s.IndexOf(siege, false);
        Require(idx >= 0, "the staged siege band is missing from the sample");
        Find.WorldSelector.Select(siege, playSound: false);
        s.Highlight(siege, 901);
        s.Refresh(s.ReadGate(Surface, true), 901.05);
        Require(s.PaintedIndex == idx, "the pre-set focus did not paint");
        var witness = f.A;
        try
        {
            // 1) Movement mode, stale siege row: the band stops being a march (phase off Outbound), the click is
            // refused - the old focus clears, nothing jumps (the witness stays selected) and the source tab is kept
            // (the refusal returns first).
            Find.WorldSelector.Select(witness, playSound: false);
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            Require(Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() != null, "the Chronicle tab did not open as the source");
            var savedPhase = siege.phase;
            siege.phase = PartyPhase.Returning;
            try { page.ClickMatterTarget(row, tick); }
            finally { siege.phase = savedPhase; }
            Require(s.PaintedIndex == -1, "a stale siege row did not clear the old focus");
            Require(Find.WorldSelector.IsSelected(witness), "a refused stale row jumped to the band");
            Require(Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() != null, "a refused stale row escaped the source tab");
            // 2) Movement mode, unrelated row: the click jumps to its target and clears the old focus too.
            s.Highlight(siege, 902);
            s.Refresh(s.ReadGate(Surface, true), 902.05);
            Require(s.PaintedIndex == idx, "the pre-set focus did not paint for the unrelated click");
            var unrelated = new Matter { kind = MatterKind.Abroad, sortId = f.B.ID, target = new GlobalTargetInfo(f.B) };
            page.ClickMatterTarget(unrelated, tick);
            Require(s.PaintedIndex == -1, "an unrelated row did not clear the old focus");
            Require(Find.WorldSelector.SingleSelectedObject == f.B, "an unrelated row did not jump to its target");
            // 3) Movement mode, failed arm: the injected fault (the band cannot be selected) makes the arm gate refuse;
            // the old focus clears and the source tab is escaped - the escape only the emphasis path performs.
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(siege, playSound: false);
            s.Highlight(siege, 903);
            s.Refresh(s.ReadGate(Surface, true), 903.05);
            Require(s.PaintedIndex == idx, "the pre-set focus did not paint for the failed-arm click");
            Find.WorldSelector.Deselect(siege); // the jump cannot re-select it: the arm must fail
            bool wasSelectable = siege.def.selectable;
            try
            {
                siege.def.selectable = false;
                double real = Time.realtimeSinceStartupAsDouble;
                Require(!MovementOverlay.ArmSelected(siege, siege.ID, real, real + MovementOverlay.HighlightSeconds),
                    "the arm gate accepted the unselectable band (the injected fault did not fire)");
                page.ClickMatterTarget(row, tick);
                Require(s.PaintedIndex == -1, "a failed arm kept the old focus");
                Require(!Find.WorldSelector.IsSelected(siege), "the failed-arm click selected the band anyway");
                Require(Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() == null,
                    "a failed arm in Movement mode did not escape the source tab");
            }
            finally { siege.def.selectable = wasSelectable; }
            // 4) Outside Movement mode: a stale refusal still clears the focus and keeps the source tab, and a live
            // siege row click keeps it too (the escape only happens where the emphasis is drawn). The focus is painted
            // while the mode is still on - the emphasis is only drawn and resolved there - then the mode goes off.
            var settings = LivingWorldMod.Stored;
            var wasMode = settings.overlayMode;
            try
            {
                Find.WorldSelector.Select(siege, playSound: false);
                s.Highlight(siege, 904);
                s.Refresh(s.ReadGate(Surface, true), 904.05);
                Require(s.PaintedIndex == idx, "the pre-set focus did not paint before the mode switch");
                settings.overlayMode = WorldOverlayMode.Off;
                Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
                Require(Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() != null, "the Chronicle tab did not reopen as the source");
                siege.phase = PartyPhase.Returning;
                try { page.ClickMatterTarget(row, tick); }
                finally { siege.phase = savedPhase; }
                Require(s.PaintedIndex == -1, "a stale row outside Movement did not clear the old focus");
                Require(Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() != null,
                    "a stale row outside Movement escaped the source tab");
                page.ClickMatterTarget(row, tick);
                Require(Find.WorldSelector.SingleSelectedObject == siege, "a live siege row outside Movement did not jump to the band");
                Require(Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() != null,
                    "a siege click outside Movement escaped the source tab");
            }
            finally { settings.overlayMode = wasMode; }
        }
        finally
        {
            if (Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() != null)
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            Find.WorldSelector.ClearSelection();
        }
    }

    // ---- v0.5 5.3 group tracking (GT1–GT9) --------------------------------------------------------------------

    // GT1: the grouping pass agrees with a linear scan of the painted rows (one pass per sample, no solver);
    // R11: a warmed, unchanged sample allocates nothing for the grouping (buffers are reused), a moving one
    // allocates only for the tile it moves to, and the numbers are logged against the warm control.
    private static void Grouping()
    {
        // R11: the allocation bar measures the grouping pass's own reuse on a FROZEN world — live simulation
        // traffic (a party crossing into a tile nobody has keyed yet) would otherwise register as allocation
        // (152B seen on a warm sample between two identical runs). Paused, the probe sees only the fixtures'
        // state changes; the census counts live tiles the same way on its own protocol.
        var speed = Find.TickManager.CurTimeSpeed;
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        try { GroupingBody(); }
        finally { Find.TickManager.CurTimeSpeed = speed; }
    }

    private static void GroupingBody()
    {
        using var f = new Fixture();
        WorldObject[] shared = new WorldObject[] { f.Party(LWPartyDefOf.LW_Merchants), f.Party(LWPartyDefOf.LW_Merchants),
            f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far), f.Caravan(Faction.OfPlayer) };
        Probe($"four fixture groups at {f.A.Tile}", "no shared-tile sample");
        var check = new Sample(Surface);
        int linear = check.S.Entries.Count(e => e.Anchor.Valid && e.Anchor == f.A.Tile);
        Require(linear >= shared.Length, $"GT1 fixture lost: linear={linear}");
        Require(check.S.CountAt(f.A.Tile) == linear, $"GT1 count {check.S.CountAt(f.A.Tile)} != scan {linear}");
        var group = check.S.EntriesAt(f.A.Tile);
        Require(group.Count == linear, "GT1 EntriesAt size");
        Require(group.SequenceEqual(group.OrderBy(i => i)), "GT1 not paint order");
        Require(group.All(i => check.S.Entries[i].Anchor == f.A.Tile), "GT1 foreign anchor in group");
        foreach (var o in shared)
            Require(group.Contains(check.S.IndexOf(o, false)), $"GT1 fixture group {o.ID} missing from the tile group");
        Require(check.S.EntriesAt(PlanetTile.Invalid).Count == 0 && check.S.CountAt(PlanetTile.Invalid) == 0, "GT1 invalid tile");
        // R11: allocation measurement on a throwaway overlay (same protocol as the census observers).
        var probe = new MovementOverlay();
        probe.Collect(Surface, false, true);
        probe.Collect(Surface, false, true); // warmed
        // M10 determinism (warm-sample flake 2026-12-19: 152B/280B on sparse worlds, 0B on busy ones —
        // evidence-v05-final-c7-n9 red-movement-with-tests-console.log:6013 count=5 warm=152B settled=0B):
        // RebuildTileGroups snapshots knownTiles BEFORE the refill creates a new key, so the first sample
        // after a tile becomes newly keyed refills K+1 entries into a buffer that can sit exactly at capacity
        // K — a one-shot growth that lands on the warm sample and scales with the world's keyed-tile count.
        // Presize the scratch from the probe's own keyed-tile count so the bar measures the grouping's reuse,
        // not where the buffer's growth points happen to land; a broken reuse still fails every gate below.
        var knownField = AccessTools.Field(typeof(MovementOverlay), "knownTiles");
        Require(knownField != null, "GT1: the knownTiles scratch is absent");
        var keyedField = AccessTools.Field(typeof(MovementOverlay), "tileGroups");
        Require(keyedField != null, "GT1: the tileGroups scratch is absent");
        var known = (List<PlanetTile>)knownField.GetValue(probe);
        var keyed = (Dictionary<PlanetTile, List<int>>)keyedField.GetValue(probe);
        while (known.Capacity < keyed.Count + 2) known.Add(default);
        known.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        probe.Collect(Surface, false, true);
        long unchanged = GC.GetAllocatedBytesForCurrentThread() - before;
        shared[0].Tile = f.B.Tile; // one group moves to a tile it has not occupied
        before = GC.GetAllocatedBytesForCurrentThread();
        probe.Collect(Surface, false, true);
        long moving = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        probe.Collect(Surface, false, true);
        long warm = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        probe.Collect(Surface, false, true); // settled: the scratch buffers have seen this exact state once already
        long settled = GC.GetAllocatedBytesForCurrentThread() - before;
        shared[0].Tile = f.A.Tile;
        probe.Collect(Surface, false, true); // the moved-from tile is empty again: its key must be pruned (N8)
        var tiles = (Dictionary<PlanetTile, List<int>>)AccessTools.Field(typeof(MovementOverlay), "tileGroups").GetValue(probe);
        Require(tiles.ContainsKey(f.A.Tile) && tiles[f.A.Tile].Count > 0, "GT1 live tile pruned");
        Require(!tiles.ContainsKey(f.B.Tile), "GT1 empty tile key kept (N8)");
        Log.Message($"{Tag}GT1 shared tile {f.A.Tile}: count={linear} alloc unchanged={unchanged}B moving={moving}B warm={warm}B settled={settled}B (census protocol counts live tiles the same way)");
        Require(unchanged == 0, $"GT1 grouping allocated {unchanged}B on an unchanged warm sample (buffers must be reused)");
        Require(warm == 0, $"GT1 grouping allocated {warm}B on the warm sample after the move");
        Require(settled == 0, $"GT1 grouping allocated {settled}B on a settled warm sample after the move (buffers must be reused)");
        // N13: a flight groups by the tile under its PUBLIC position, not its launch tile. Mid-flight (.75 toward
        // B) it must NOT count at the launch tile; at pct 0 (the launch centre) it joins the launch group.
        var pod = f.Flight("TravellingTransporters", Surface);
        check.Read();
        int podRow = check.S.IndexOf(pod, false);
        Require(podRow >= 0, "GT1/N13 flight row missing");
        Require(!check.S.EntriesAt(f.A.Tile).Contains(podRow), "GT1/N13 mid-flight pod counted at its launch tile");
        AccessTools.Field(pod.GetType(), "traveledPct").SetValue(pod, 0f);
        check.Read();
        Require(check.S.EntriesAt(f.A.Tile).Contains(check.S.IndexOf(pod, false)), "GT1/N13 landed pod missing from the launch tile group");
        Log.Message($"{Tag}GT1/N13 pod groups by public position: launch={f.A.Tile} mid-flight excluded, at-launch joined");
    }

    // GT2: every rejection path is exercised independently (R6): the cycle re-checks epoch, Revision and the
    // gate exactly like TryResolve, a lone tile never cycles, and a source or candidate that crossed tiles
    // since the sample is rejected against the sampled tile on both ends.
    private static void Cycle()
    {
        using var f = new Fixture();
        var a = f.Party(LWPartyDefOf.LW_Merchants);
        var b = f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far);
        var check = new Sample(Surface);
        check.Read();
        Require(check.S.CountAt(f.A.Tile) >= 2, "GT2 fixture lost its shared tile");
        var click = check.Handle(a);
        Require(check.S.TryCycle(click, check.Gate, out var next), "GT2 no cycle on a shared tile");
        Require(next.Index != click.Index && next.Epoch == click.Epoch && next.Revision == click.Revision && !next.Debug,
            "GT2 cycle click lost its binding");
        Require(check.Resolve(next), "GT2 cycle target unresolvable");
        Require(check.S.Entries[next.Index].Anchor == f.A.Tile, "GT2 cycled off the tile");
        // The tile's population is whatever the world put there (live traffic can share f.A.Tile on some
        // seeds), so the cycle is walked over the ACTUAL entries: a full walk returns to the start within
        // CountAt steps, never leaving the tile — deterministic on a crowded tile, unchanged on a pair.
        int tileCount = check.S.CountAt(f.A.Tile);
        Require(tileCount >= 2, "GT2 group count lost the shared tile");
        int steps = 1;
        var walk = next;
        while (walk.Index != click.Index)
        {
            Require(steps < tileCount, "GT2 cycle not cyclic");
            Require(check.S.TryCycle(walk, check.Gate, out var step), "GT2 cycle stalled mid-walk");
            Require(check.S.Entries[step.Index].Anchor == f.A.Tile, "GT2 cycled off the tile mid-walk");
            walk = step;
            steps++;
        }
        Require(steps <= tileCount, $"GT2 cycle walked {steps} steps over {tileCount} tile entries");
        // R6: the source crossed tiles since the sample — its live anchor is no longer the sampled tile.
        var stale = check.Handle(a);
        a.Tile = f.B.Tile;
        Require(!check.S.TryCycle(stale, check.Gate, out _), "GT2 crossed source cycled in its old group");
        a.Tile = f.A.Tile;
        check.Read();
        // R6: the candidate crossed tiles since the sample — the next group is no longer on the sampled tile.
        // A crossed candidate is never offered; on a tile live traffic shares the cycle survives via the other
        // entries, on the fixture's two-entry tile it dies with the crossed pair — the population decides.
        var click2 = check.Handle(a);
        Require(check.S.TryCycle(click2, check.Gate, out _), "GT2 cycle lost after restoring the source");
        int bIndex = check.S.IndexOf(b, false);
        Require(bIndex >= 0, "GT2 crossed-candidate fixture lost its row");
        b.Tile = f.B.Tile;
        bool crossedCycle = check.S.TryCycle(click2, check.Gate, out var crossedNext);
        Require(crossedCycle == (tileCount > 2), "GT2 crossed-candidate outcome contradicted the tile population");
        Require(!crossedCycle || (crossedNext.Index != bIndex && check.S.Entries[crossedNext.Index].Anchor == f.A.Tile),
            "GT2 crossed candidate cycled onto the old group");
        b.Tile = f.A.Tile;
        // A tile with exactly one group never cycles (ordinary matched pair, found in the live sample).
        int soloIndex = -1;
        for (int i = 0; i < check.S.Entries.Count; i++)
            if (check.S.Entries[i].Anchor.Valid && check.S.CountAt(check.S.Entries[i].Anchor) == 1) { soloIndex = i; break; }
        Require(soloIndex >= 0, "GT2 no ordinary tile in the sample");
        Require(!check.S.TryCycle(check.S.ClickAt(false, soloIndex), check.Gate, out _), "GT2 cycled a lone group");
        // R6: a valid click whose revision alone changed is rejected (the sample moved on).
        Require(!check.S.TryCycle(click with { Revision = click.Revision + 1 }, check.Gate, out _), "GT2 bumped revision accepted");
        Require(!check.S.TryCycle(click with { Epoch = new object() }, check.Gate, out _), "GT2 stale epoch accepted");
        long rev = check.S.Revision;
        check.S.Reset();
        Require(!check.S.TryCycle(click, check.Gate, out _), "GT2 post-reset cycle accepted");
        Require(rev + 1 == check.S.Revision, "GT2 reset revision");
        var fresh = new Sample(Surface);
        Require(!fresh.S.TryCycle(click, fresh.S.ReadGate(null, true), out _), "GT2 gate loss accepted");
        Require(!fresh.S.TryCycle(new MovementClick(click.Epoch, click.Revision, false, int.MaxValue), fresh.Gate, out _), "GT2 out-of-range accepted");
        // N1: the cycle crosses every row kind the legend counts — a player caravan beside the merchants cycles
        // both ways, and the painted-handle path (CyclePainted, the legend's own control) returns the next row's
        // group, whatever its kind.
        var caravan = f.Caravan(Faction.OfPlayer);
        check.Read();
        int caravanIndex = check.S.IndexOf(caravan, false);
        Require(caravanIndex >= 0 && check.S.CountAt(f.A.Tile) >= 3, "GT2 caravan fixture lost the shared tile");
        // Live traffic can share the tile: when an NPC caravan sorts between the player caravan and the
        // merchants, the first cycle step lands on it — the cross-kind claim holds either way.
        bool npcOnTile = false;
        for (int i = 0; i < check.S.Entries.Count; i++)
            if (check.S.Entries[i].Anchor == f.A.Tile && check.S.Entries[i].Kind == MovementKind.NpcCaravan) { npcOnTile = true; break; }
        var cycleClick = check.S.ClickAt(false, caravanIndex);
        Require(check.S.TryCycle(cycleClick, check.Gate, out var partyNext) && check.S.Entries[partyNext.Index].Anchor == f.A.Tile
            && check.S.Entries[partyNext.Index].Kind == (npcOnTile ? MovementKind.NpcCaravan : MovementKind.Merchants),
            "GT2 caravan did not cycle to a merchant");
        // Whatever else shares the tile, the walk from the caravan returns to it within the tile's entries
        // (the cross-kind wrap the legend counts: caravan -> merchants -> ... -> caravan).
        int crowdCount = check.S.CountAt(f.A.Tile);
        int steps2 = 1;
        var walk2 = partyNext;
        while (walk2.Index != caravanIndex)
        {
            Require(steps2 < crowdCount, "GT2 the tile did not cycle back to the caravan");
            Require(check.S.TryCycle(walk2, check.Gate, out var step2), "GT2 caravan walk stalled");
            Require(check.S.Entries[step2.Index].Anchor == f.A.Tile, "GT2 caravan walk left the tile");
            walk2 = step2;
            steps2++;
        }
        Require(steps2 <= crowdCount, "GT2 the tile did not cycle back to the caravan");
        Find.WorldSelector.Select(caravan, playSound: false);
        check.S.Refresh(check.Gate, check.Now + .05);
        Require(check.S.SelectedIndex == caravanIndex, "GT2 selection not resolved");
        // N11: the cycle control rides the PAINTED handle — it moves only while the live single selection is the
        // painted row's group and the painted anchor is still the group's live tile. A refresh between paint and
        // input can never silently cycle a different selection or revision.
        var paintedCaravan = check.Handle(caravan);
        var paintedNext = check.S.CyclePainted(paintedCaravan, check.Gate);
        Require(paintedNext != null && (npcOnTile ? paintedNext is Caravan : paintedNext is WorldParty),
            "GT2 CyclePainted did not return the next group across kinds");
        // The live selection is a different group: the painted row is stale — no replacement.
        Find.WorldSelector.Select(b, playSound: false);
        Require(check.S.CyclePainted(paintedCaravan, check.Gate) == null, "GT2 CyclePainted cycled over a different selection");
        // No selection at all: likewise.
        Find.WorldSelector.ClearSelection();
        Require(check.S.CyclePainted(paintedCaravan, check.Gate) == null, "GT2 CyclePainted cycled without a selection");
        // The painted path wraps across kinds too: from the tile group's LAST row the cycle returns to its
        // first (the caravan sorts first) — whatever else shares the tile, the wrap rides the group's own order.
        var groupRows = check.S.EntriesAt(f.A.Tile);
        int lastRow = groupRows[groupRows.Count - 1];
        WorldObject lastObj = null;
        foreach (var o in f.Groups)
            if (check.S.IndexOf(o, false) == lastRow) { lastObj = o; break; }
        Require(lastObj != null, "GT2 last-row fixture lost");
        Find.WorldSelector.Select(lastObj, playSound: false);
        Require(check.S.CyclePainted(check.Handle(lastObj), check.Gate) is Caravan,
            "GT2 CyclePainted from the last party did not wrap to the caravan");
        // Painted anchor stale: the selected group crossed tiles since the sample — no replacement.
        Find.WorldSelector.Select(caravan, playSound: false);
        caravan.Tile = f.B.Tile;
        Require(check.S.CyclePainted(paintedCaravan, check.Gate) == null, "GT2 CyclePainted cycled over a stale painted anchor");
        caravan.Tile = f.A.Tile;
        Find.WorldSelector.ClearSelection();
        // N1: one unresolvable group in the tile never stalls the cycle — the dead row is skipped.
        var third2 = f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far);
        check.Read();
        var members = check.S.EntriesAt(f.A.Tile);
        Require(members.Count >= 4, "GT2 skip fixture lost its tile");
        // The dead row must be a FIXTURE group (live traffic can share the tile, so a sampled row is not
        // necessarily ours to destroy): take two fixture rows from the tile's group.
        int from = -1, dead = -1;
        WorldObject deadObj = null;
        foreach (var o in f.Groups)
        {
            int i = check.S.IndexOf(o, false);
            if (i < 0 || check.S.Entries[i].Anchor != f.A.Tile) continue;
            if (from < 0) { from = i; continue; }
            dead = i; deadObj = o; break;
        }
        Require(from >= 0 && deadObj != null, "GT2 dead-row fixture lost");
        deadObj.Destroy();
        Require(!check.S.TryResolve(check.S.ClickAt(false, dead), check.Gate, out _), "GT2 dead row still resolved");
        Require(check.S.TryCycle(check.S.ClickAt(false, from), check.Gate, out var skipped) && skipped.Index != dead
            && check.S.Entries[skipped.Index].Anchor == f.A.Tile, "GT2 dead candidate stalled the cycle");
        // N2: a tile crossing moves the row's membership — the count the legend recomposes on follows it (the
        // crossing surfaces in the next sample's membership, which is exactly the input the legend keys on).
        check.Read(); // the destroyed row leaves the sample first: the crossing is measured alone
        int beforeCross = check.S.CountAt(f.A.Tile);
        third2.Tile = f.B.Tile;
        check.Read();
        Require(check.S.CountAt(f.A.Tile) == beforeCross - 1
            && check.S.CountAt(f.A.Tile) == check.S.Entries.Count(e => e.Anchor.Valid && e.Anchor == f.A.Tile),
            "GT2 crossing did not follow the membership");
        Log.Message($"{Tag}GT2 cycle verified on tile {f.A.Tile} (each rejection path independent; cross-kind and skip verified)");
    }

    // GT7/J3: a REAL vanilla landing runs to its end — the arrival action consumes the flight object — and
    // invents no lord, no duplicate walk and no caravan. Vanilla pod arrival provably makes no lord of its own
    // (the compat mods' landing lords are reported separately, R10); the trip-stage reading that once rode this
    // case was cut from the 5.3 scope (specs/followups.md, "follow its trip").
    private static void ShuttleGuard()
    {
        using var f = new Fixture();
        var pod = f.Flight("TravellingTransporters", Surface);
        if (ModsConfig.RoyaltyActive) f.Flight("TravelingShuttle", Surface);
        else Log.Message(Tag + "GT7 SKIP Royalty shuttle unavailable");
        var check = new Sample(Surface);
        var before = check.S.Entries.ToArray();
        int parties = WorldParty.All.Count;
        check.Read();
        Require(before.SequenceEqual(check.S.Entries) && WorldParty.All.Count == parties, "GT7 re-sample mutated the rows or walked a party");
        int index = check.S.IndexOf(pod, false);
        Require(index >= 0 && check.S.Entries[index].Status == MovementStatus.Airborne, "GT7 flight row changed");
        // N5: a REAL vanilla landing — the arrival action runs and consumes the flight object; nothing else is made.
        int lords = Find.Maps.Sum(m => m.lordManager.lords.Count);
        int caravans = Find.World.worldObjects.Caravans.Count;
        int objects = Find.WorldObjects.AllWorldObjects.Count;
        AccessTools.Field(pod.GetType(), "traveledPct").SetValue(pod, 1f);
        for (int i = 0; i < 64 && !pod.Destroyed; i++) pod.DoTick();
        Require(pod.Destroyed, "GT7 the real landing did not consume the flight");
        check.Read();
        Require(check.S.IndexOf(pod, false) < 0, "GT7 landed flight still listed");
        Require(WorldParty.All.Count == parties, "GT7 landing spawned a duplicate walk");
        Require(Find.WorldObjects.AllWorldObjects.Count == objects - 1,
            "GT7 landing left extra or missing world objects");
        Require(Find.Maps.Sum(m => m.lordManager.lords.Count) == lords, "GT7 landing invented a lord");
        Require(Find.World.worldObjects.Caravans.Count == caravans, "GT7 landing invented a caravan");
        // N5: the WouldFly predicate is honest — it never predicts without its mod, and when the mod is present
        // a true answer is backed by the two Spaceports buildings it heuristically checks for.
        bool wouldFly = SpaceportsCompat.WouldFly(Find.CurrentMap, Faction.OfPlayer);
        if (SpaceportsCompat.Active)
        {
            var pad = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => d.defName == "Spaceports_ShuttleLandingPad");
            var beacon = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => d.defName == "Spaceports_Beacon");
            Require(!wouldFly || (pad != null && beacon != null && Find.CurrentMap != null
                && Find.CurrentMap.listerBuildings.AllBuildingsColonistOfDef(pad).Any()
                && Find.CurrentMap.listerBuildings.AllBuildingsColonistOfDef(beacon).Any()),
                "GT7 WouldFly predicted without its buildings");
        }
        Log.Message($"{Tag}GT7 real landing consumed the flight and invented no lord/walk/caravan; WouldFly={wouldFly}" +
            $" (Spaceports active: {SpaceportsCompat.Active}); compat lord coverage: " +
            $"{(SpaceportsCompat.Active || HospitalityCompat.Active ? "compat present — verify manually" : "absent (mods not installed)")}"
            + " (vanilla pod arrival makes no lord of its own — R10)");
    }

    // GT8/A9: the selection harness — ordinary vs crowded matched pairs; R9 honest protocol: the baseline is a
    // player picking painted rows one by one until the target is selected (a naive first pick errs on the crowded
    // tile, and every pick pays the real resolve); the harness cycles with the revision rechecked per step. Both
    // timings measure the real selection path; missed vanilla clicks are the GUI's concern (the tour asserts Used).
    private static void Selection()
    {
        using var f = new Fixture();
        var crowd = Enumerable.Range(0, 40).Select(_ => f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far)).ToArray();
        var check = new Sample(Surface);
        check.Read();
        int size = check.S.CountAt(f.A.Tile);
        Require(size >= crowd.Length, $"GT8 fixture lost: {size}");
        int firstRow = check.S.EntriesAt(f.A.Tile)[0];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int basePicks = 0, baseWrong = 0, wrong = 0, cycles = 0, reached = 0;
        double baseMs = 0, harnessMs = 0;
        foreach (var target in crowd)
        {
            int index = check.S.IndexOf(target, false);
            // Baseline: pick rows in paint order until the target is selected; each pick pays the real resolve.
            double t0 = watch.Elapsed.TotalMilliseconds;
            int picks = 0;
            foreach (int row in check.S.EntriesAt(f.A.Tile))
            {
                picks++;
                Require(check.Resolve(check.S.ClickAt(false, row)), $"GT8 baseline row {row} did not resolve");
                if (row == index) break;
            }
            double t1 = watch.Elapsed.TotalMilliseconds;
            basePicks += picks;
            if (picks > 1) baseWrong++;
            // Harness: one naive first pick, then cycling with the revision rechecked per step.
            var click = check.S.ClickAt(false, firstRow);
            if (click.Index != index) wrong++;
            for (int guard = 0; guard < size && click.Index != index; guard++)
            {
                if (!check.S.TryCycle(click, check.Gate, out var next)) break;
                click = next;
                cycles++;
            }
            double t2 = watch.Elapsed.TotalMilliseconds;
            if (click.Index == index) reached++;
            baseMs += t1 - t0;
            harnessMs += t2 - t1;
        }
        // The ordinary matched pair: a tile with exactly one group needs no cycling and never errs.
        int soloIndex = -1;
        for (int i = 0; i < check.S.Entries.Count; i++)
            if (check.S.Entries[i].Anchor.Valid && check.S.CountAt(check.S.Entries[i].Anchor) == 1) { soloIndex = i; break; }
        Require(soloIndex >= 0, "GT8 no ordinary tile in the sample");
        Require(!check.S.TryCycle(check.S.ClickAt(false, soloIndex), check.Gate, out _), "GT8 ordinary pair cycled");
        watch.Stop();
        Require(reached == crowd.Length, $"GT8 cycling reached {reached}/{crowd.Length}");
        Require(baseWrong > 0, "GT8 baseline naive pick never erred on the crowded tile");
        Require(wrong > 0, "GT8 naive first pick never erred on the crowded tile");
        Log.Message($"{Tag}GT8 group-select crowded={size} ordinary=1 | baseline picks={basePicks} wrongTargets={baseWrong} ms={baseMs:F1}" +
            $" | harness naiveFirstErrs={wrong} cycles={cycles} reached={reached}/{crowd.Length} ms={harnessMs:F1}" +
            " (baseline picks rows until the target, harness rechecked cycles; missed vanilla clicks are not measured here — the tour asserts Used events)");
    }

    // v0.5 review round 1 R10: the per-frame ring sync compares the live position against the LAST WRITTEN one,
    // not the sampled one — a ring that leaves the sampled position and returns to it before the next sample must
    // be rewritten back (A -> B -> A without recollecting), never left stranded at the intermediate position.
    // v0.5 relation markers retired the public rings (a66afb6b): BuildPass writes a public ring only for the
    // emphasised row, so the walk rides the EMPHASISED march ring of a moving siege WorldParty (the Emphasis
    // fixture: live Region row + Highlight + selection inside the +4 s expiry) instead of a flight's.
    private static void RingSync()
    {
        using var f = new Fixture();
        var enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
            !x.Hidden && !x.defeated && FactionState.IsSimulated(x) && x.HostileTo(f.B.Faction));
        Require(enemy != null, "R10 fixture: no hostile siege attacker");
        var siege = f.Party(LWPartyDefOf.LW_WarBand, faction: enemy);
        siege.siegeUntilTick = Tick;
        siege.siegeFactionId = f.B.Faction.loadID; // a live AddSieges row at B (Besieging => PublicGoal)
        Comp.tributaries.Add(new TributaryRecord { settlementId = f.B.ID, state = TributaryState.Held, townName = f.B.Label });
        var check = new Sample(Surface);
        var s = check.S;
        var g = check.G;
        int index = s.IndexOf(siege, false);
        Require(index >= 0, "R10 fixture: the siege band has no public row");
        s.Highlight(siege, check.Now);
        Find.WorldSelector.Select(siege, playSound: false);
        s.Refresh(check.Gate, check.Now + .05); // inside the +4 s emphasis expiry; no further refresh follows
        check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1));
        Require(s.PaintedIndex == index, "R10 fixture: the emphasis did not paint the siege row");
        var range = g.Ranges.Single(r => !r.Debug && r.Row == index);
        Require(range.MarkerVertices > 0, "R10 fixture: the emphasised march ring has no vertices");
        Vector3[] Slice() => g.Vertices.GetRange(range.FirstVertex, range.MarkerVertices).ToArray();
        var sliceA = Slice();
        long samples = s.Samples, builds = g.Builds;
        Require(!g.SyncPositions(s, check.Gate), "R10: a stationary ring was rewritten");
        siege.Tile = f.B.Tile; // the live holder moves to B — TryLivePosition reads the party's tile; no sample recollected
        Require(g.SyncPositions(s, check.Gate), "R10: the moved ring was not synced");
        Vector3[] sliceB = Slice();
        Require(!sliceB.SequenceEqual(sliceA), "R10: the sync did not move the ring to B");
        siege.Tile = f.A.Tile; // the live holder returns to A before the next sample
        Require(g.SyncPositions(s, check.Gate),
            "R10: the ring returning to the sampled position was not rewritten — the sync compares against the sampled position instead of the last written one");
        Require(Slice().SequenceEqual(sliceA), "R10: the ring stayed stranded at the intermediate position B");
        Require(s.Samples == samples && g.Builds == builds, "R10: the A -> B -> A walk recollected or rebuilt");
        Find.WorldSelector.ClearSelection();
        Log.Message($"{Tag}R10 ring walked A->B->A between samples and returned to A without recollecting");
    }

    // v0.5 review round 1 R7: a located flight's anchor tile costs the layer's NEIGHBOURHOOD — a cached
    // nearby-tile climb (MovementOverlay.flightAnchors) — not a scan of every tile centre per sample. The cache
    // is the structural red (absent where a scan would run), every anchor at three flight fractions equals a
    // brute-force nearest-tile scan, and the warm-sample cost is logged with the 300-party crowd for before/after.
    private static void FlightCost()
    {
        using var f = new Fixture();
        var flights = new List<WorldObject>();
        for (int i = 0; i < 6; i++) flights.Add(f.Flight("TravellingTransporters", Surface));
        var parties = Enumerable.Range(0, 300).Select(_ => f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far)).ToArray();
        Require(parties.Length == 300 && flights.Count == 6, "R7 fixture lost");
        Probe($"6 simultaneous flights beside the 300-party crowd", "no sampled flights");
        var anchors = AccessTools.Field(typeof(MovementOverlay), "flightAnchors");
        Require(anchors != null, "R7: the cached nearby-tile lookup is absent — a per-flight tile scan is back");
        var probe = new MovementOverlay();
        probe.Collect(Surface, true, true); // warmed: every flight anchor is cached
        var watch = System.Diagnostics.Stopwatch.StartNew();
        probe.Collect(Surface, true, true);
        double sampleMs = watch.Elapsed.TotalMilliseconds; // one warm sample, uninstrumented
        var cache = (Dictionary<WorldObject, PlanetTile>)anchors.GetValue(probe);
        Require(flights.All(cache.ContainsKey), "R7: the warm sample cached no anchor for the flights");
        int cached = cache.Count;
        probe.Collect(Surface, true, true);
        Require(cache.Count == cached, "R7: the anchor cache grew on a settled warm sample");
        Log.Message($"{Tag}R7 flights={flights.Count} parties={parties.Length} tiles={Surface.TilesCount} " +
            $"cachedAnchors={cached} sampleMs={sampleMs:F2} (300-party crowd included)");
        // Correctness guard: at three flight fractions every anchor equals the brute-force nearest tile centre
        // of its public position — the climb must never strand an anchor at a stale or locally-best tile.
        PlanetTile BruteForce(Vector3 position)
        {
            int bestID = -1;
            float best = float.MaxValue;
            for (int tileID = 0; tileID < Surface.TilesCount; tileID++)
            {
                float d = (Surface.GetTileCenter(tileID) - position).sqrMagnitude;
                if (d < best) { best = d; bestID = tileID; }
            }
            return bestID < 0 ? PlanetTile.Invalid : new PlanetTile(bestID, Surface);
        }
        foreach (float pct in new[] { .02f, .5f, .98f })
        {
            foreach (var flight in flights)
                AccessTools.Field(flight.GetType(), "traveledPct").SetValue(flight, pct);
            probe.Collect(Surface, true, true);
            foreach (var flight in flights)
            {
                int index = probe.IndexOf(flight, false);
                Require(index >= 0, "R7: flight missing from the sample");
                var entry = probe.Entries[index];
                Require(entry.Anchor == BruteForce(entry.Position),
                    $"R7: anchor {entry.Anchor} != nearest tile for {flight.def.defName} at {entry.Position} (pct {pct})");
            }
        }
        Log.Message($"{Tag}R7 every flight anchor equals the brute-force nearest tile at .02/.5/.98");
    }

    // v0.5 review round 2 C7: the anchor cache must not outlive its flights. Reset runs only on a removal
    // revision, a component change or the overlay being disabled, so a long session of pod launches would keep
    // every WorldObject ever sampled — landed and destroyed ones included, with their emptied containers —
    // alive in flightAnchors. Each collect prunes the keys that are Destroyed or no longer Spawned.
    private static void FlightAnchorPrune()
    {
        using var f = new Fixture();
        var pod = f.Flight("TravellingTransporters", Surface);
        var probe = new MovementOverlay();
        probe.Collect(Surface, true, true); // warmed: the flight's anchor is cached
        var anchors = AccessTools.Field(typeof(MovementOverlay), "flightAnchors");
        Require(anchors != null, "C7: the cached nearby-tile lookup is absent");
        var cache = (Dictionary<WorldObject, PlanetTile>)anchors.GetValue(probe);
        Require(cache.ContainsKey(pod), "C7: the warm sample cached no anchor for the flight");
        pod.Destroy();
        probe.Collect(Surface, true, true);
        Require(!cache.ContainsKey(pod),
            "C7: a destroyed flight still holds its anchor — the dictionary keeps dead flights until Reset");
        Log.Message($"{Tag}C7 the destroyed flight left the anchor dictionary at the next collect");
    }

    // GT9: the two compat ranks (Caravan Formation Improvements, Trading Control). Installed integrations are
    // exercised when the mods exist; absent coverage is reported separately and never folded into a silent PASS.
    internal static string CompatCoverage = "not run";
    private static void Compat()
    {
        bool formation = ModLister.GetActiveModWithIdentifier("caravan.formation.improvements", ignorePostfix: true) != null
            || ModLister.GetActiveModWithIdentifier("CaravanFormationImprovements", ignorePostfix: true) != null;
        bool trading = ModLister.GetActiveModWithIdentifier("trading.control", ignorePostfix: true) != null
            || ModLister.GetActiveModWithIdentifier("TradingControl", ignorePostfix: true) != null;
        if (!formation && !trading)
        {
            CompatCoverage = "absent (neither mod installed; no adapters exist — nothing verified)";
            // R10: absence counts as SKIP, never as a silent PASS.
            throw new CaseSkip($"compat coverage ABSENT: caravanFormation={formation} tradingControl={trading}; no adapters exist, nothing was verified");
        }
        CompatCoverage = $"gap (installed: caravanFormation={formation} tradingControl={trading}; adapters absent — form/exit/meet/re-enter and one-dismiss return untested)";
        Log.Message($"{Tag}GT9 compat coverage GAP: {CompatCoverage}");
    }

    private static void Prepare()
    {
        var settings = LivingWorldMod.Stored;
        var prev = settings.overlayMode;
        try
        {
            settings.overlayMode = Mode;
            Require(WorldOverlay.MovementMode, "inactive before removal");
            Settlement from, to;
            using (var f = new Fixture()) (from, to) = (f.A, f.B);
            var merchant = WorldParty.Launch(LWPartyDefOf.LW_Merchants, from.Faction, from, to);
            var snapshot = Layer().Snapshot;
            snapshot.Reset();
            var check = new Sample(Surface, snapshot);
            var live = check.Handle(merchant);
            Require(check.Resolve(live), "no live pre-removal handle");
            LivingWorldMod.PrepareForRemoval();
            Require(!check.Resolve(live) && !merchant.Spawned, "prepared handle resolved or merchant survived");
            Require(Comp.preparedForRemoval && WorldOverlay.Mode == WorldOverlayMode.Off && !WorldOverlay.ButtonVisible, "removal");
            string path = GenFilePaths.FilePathForSavedGame("MovementPrepared");
            var before = File.GetLastWriteTimeUtc(path);
            GameDataSaveLoader.SaveGame("MovementPrepared");
            Require(File.Exists(path) && File.GetLastWriteTimeUtc(path) > before, "prepared save missing");
        }
        finally { settings.overlayMode = prev; }
    }
    private sealed class Sample
    {
        internal readonly MovementOverlay S;
        internal readonly MovementGeometry G = new();
        private readonly PlanetLayer layer;
        private double time;
        internal MovementGate Gate => S.ReadGate(layer, true);
        internal double Now => time;
        internal Sample(PlanetLayer layer, MovementOverlay existing = null, bool debug = true)
        {
            this.layer = layer;
            S = existing ?? new MovementOverlay();
            if (debug) S.SetDebug(true);
            Read();
        }

        internal void Read()
        {
            var source = WorldParty.All.Select(p => (p.ID, p.phase, p.Tile, p.destinationId, p.destinationTile, p.mission,
                p.MovementNeedsPath, p.MovementCleanupPending, p.MovementWaitRecorded)).ToArray();
            var rand = DeedPlaceChecks.RandomStamp();
            long before = S.Samples;
            S.Refresh(Gate, ++time);
            S.Refresh(Gate, time + .01);
            Require(S.Samples == before + 1, "cadence");
            G.BuildIfChanged(S, Gate, new(1, .1f, 1));
            Require(G.GeometryProblem() == null, G.GeometryProblem());
            for (int i = 0; i < G.Batches.Count; i++)
                Require(G.CanSubmit(i, Gate) && !G.CanSubmit(i, Gate with { Active = false }), "submission gate");
            Require(DeedPlaceChecks.RandomStamp() == rand, "RNG changed");
            Require(source.SequenceEqual(WorldParty.All.Select(p => (p.ID, p.phase, p.Tile, p.destinationId, p.destinationTile, p.mission,
                p.MovementNeedsPath, p.MovementCleanupPending, p.MovementWaitRecorded))), "party mutated during read");
        }

        internal MovementClick Handle(WorldObject o) => S.ClickAt(false, S.IndexOf(o, false));
        internal MovementEntry Detail(WorldObject o) => S.DebugEntries[S.IndexOf(o, true)];
        internal void Flags(WorldParty party, MovementDetail expected)
        {
            Require(party.MovementNeedsPath, "path flag fixture lost");
            int index = S.IndexOf(party, true);
            var flags = index < 0 ? MovementDetail.None : S.DebugEntries[index].Detail;
            Require((flags & (MovementDetail.Clearing | MovementDetail.PathNotComputed)) == expected,
                $"expected {expected} for {party.ID}, got {flags}");
        }
        internal MovementClick Pending(MovementStatus status, int tick)
        {
            int i = Enumerable.Range(0, S.DebugEntries.Count).SingleOrDefault(i => S.DebugEntries[i].Status == status && S.DebugEntries[i].RecordTick == tick, -1);
            Require(i >= 0, $"No {status} at {tick}, debug={S.ShowDebug}, rows={S.DebugEntries.Count}");
            string key = status switch
            {
                MovementStatus.PendingCheck => "CheckTick", MovementStatus.HandedOff => "HandoffTick",
                MovementStatus.Created => "CreatedTick", MovementStatus.QuestCheck => "QuestTick",
                _ => throw new InvalidOperationException("unexpected pending status")
            };
            var lines = (string[])AccessTools.Method(typeof(MovementLegend), "DebugLines").Invoke(null, new object[] { S.DebugEntries[i] });
            string copy = "LW_Movement_DebugDetail".Translate(("LW_Movement_" + key).Translate(tick).Resolve()).Resolve();
            Require(lines.Contains(copy) && lines.All(t => t.StartsWith("[DEBUG]")), $"pending copy {key} {tick}");
            return S.ClickAt(true, i);
        }
        internal bool Resolve(MovementClick click) => S.TryResolve(click, Gate, out _);
        internal Vector3[] PublicVertices() => G.Vertices.Take(G.Batches.Where(b => !b.Debug).Sum(b => b.Vertices)).ToArray();
        internal void Row(WorldObject o, MovementKind kind, MovementStatus status, PlanetTile? goal = null)
        {
            int index = S.IndexOf(o, false);
            Require(index >= 0, $"no row for {kind}");
            var row = S.Entries[index];
            var range = G.Ranges.FirstOrDefault(r => !r.Debug && r.Row == index);
            var rand = DeedPlaceChecks.RandomStamp();
            // The test changes a stationary party's tile within a paused tick. Vanilla caches its old DrawPos.
            var expected = o is WorldParty ? layer.Origin + layer.GetTileCenter(o.Tile) : o.DrawPos;
            Require(row.Kind == kind && row.Status == status && row.Detail == 0 && row.Destination == (goal ?? PlanetTile.Invalid)
                && range.MarkerVertices == 0 // v0.5: the public ring is retired; RelationMarks draws the marks
                && (range.DashCount > 0) == goal.HasValue && (range.DotVertices > 0) == goal.HasValue
                && S.Count(kind) == S.Entries.Count(e => e.Kind == kind)
                && S.TryResolve(Handle(o), Gate, out Vector3 pos) && pos == row.Position && pos == expected
                && DeedPlaceChecks.RandomStamp() == rand, $"expected {kind}/{status}/{goal} got {row}");
        }
    }

    private static readonly Dictionary<string, List<int>> hours = new();
    private static int inFixture;

    // v0.5 5.3 measurement gate (R8): per hour, one throwaway public sample per layer on the two-seed life
    // protocol. shared = tiles with 2+ public entries; co-location = two groups whose WORLD markers sit at the
    // same position (screen-marker overlap is not measured — the label says co-located, honestly); chains pair a
    // live notice (matter row) with its object (targeted party), deduplicated across hours. The chain RESULT side
    // is absent in this release: the trip-stage derivation that proved it was cut from the 5.3 scope
    // (specs/followups.md, "follow its trip") — outcomes are reported absent, never invented. Observational only.
    private static int gtHours, gtTiles, gtShared, gtSharedGroups, gtMax, gtColocated, gtSameDest, gtChains;
    private static readonly HashSet<int> gtChainParties = new();
    private static readonly Dictionary<int, int> gtSizes = new();

    private static void GroupCensusHour()
    {
        if (inFixture > 0) return;
        gtHours++;
        var old = DebugViewSettings.drawWorldObjects;
        try
        {
            DebugViewSettings.drawWorldObjects = true;
            foreach (var layer in Find.WorldGrid.PlanetLayers.Values)
            {
                var s = new MovementOverlay();
                s.Collect(layer, false, true);
                var byTile = new Dictionary<PlanetTile, List<int>>();
                for (int i = 0; i < s.Entries.Count; i++)
                {
                    var anchor = s.Entries[i].Anchor;
                    if (!anchor.Valid) continue;
                    gtTiles++;
                    if (!byTile.TryGetValue(anchor, out var list)) byTile[anchor] = list = new();
                    list.Add(i);
                }
                foreach (var (_, list) in byTile)
                {
                    if (list.Count < 2) continue;
                    gtShared++;
                    gtSharedGroups += list.Count;
                    gtMax = Math.Max(gtMax, list.Count);
                    if (!gtSizes.TryAdd(list.Count, 1)) gtSizes[list.Count]++;
                    // Co-location: two groups whose world markers sit at the same position (what the player
                    // cannot tell apart at the tile). Screen-marker overlap is NOT measured here; shared
                    // destinations are counted separately as information.
                    bool colocated = false, sameDest = false;
                    for (int a = 0; a < list.Count; a++)
                        for (int b = a + 1; b < list.Count; b++)
                        {
                            var ra = s.Entries[list[a]];
                            var rb = s.Entries[list[b]];
                            if (ra.Position.Equals(rb.Position)) colocated = true;
                            if (ra.Destination.Valid && ra.Destination == rb.Destination) sameDest = true;
                        }
                    if (colocated) gtColocated++;
                    if (sameDest) gtSameDest++;
                }
            }
            // notice→object: every live OpenMatters row is a notice; its object is the targeted party. The
            // result side is absent (see the header): chains are counted, outcomes are not claimed. Unique
            // parties are deduplicated across hours — a repeated sighting of one party is one chain.
            foreach (var m in OpenMatters.Build(Tick))
            {
                if (m.target.WorldObject is not WorldParty p || p.Destroyed || !p.Spawned) continue;
                gtChains++;
                gtChainParties.Add(p.ID);
            }
        }
        finally { DebugViewSettings.drawWorldObjects = old; }
    }

    private static IEnumerable<string> GroupCensusReport()
    {
        Log.Message($"{Tag}group-tiles hours={gtHours} tiles={gtTiles} shared={gtShared} groups={gtSharedGroups} max={gtMax} " +
            $"coLocatedWorldMarkers={gtColocated} sameDest={gtSameDest} sizes={string.Join(",", gtSizes.OrderBy(k => k.Key).Select(k => k.Value + "x" + k.Key))} " +
            "(co-location = world-marker position equality; screen-marker overlap not measured)");
        Log.Message($"{Tag}group-chains chains={gtChains} uniqueParties={gtChainParties.Count} results=absent " +
            "(trip-stage derivation out of the 5.3 scope — specs/followups.md 'follow its trip'; deduplicated across hours)");
        if (gtShared == 0)
            Log.Message(Tag + "group-tiles verdict: no shared tile occurred — A6 grouping has no occurrences");
        else if (gtColocated == 0)
            Log.Message(Tag + "group-tiles verdict: shared tiles occurred but no co-located markers — A9 cycling has no occurrences");
        else
            Log.Message(Tag + $"group-tiles verdict: shared tiles and co-located markers occurred — A6 and A9 have occurrences");
        return new string[0]; // observational only
    }

    // v0.4 4.6 C1 census: exact eligible Region rows over the run's hours (two 30-day samples per the roadmap row),
    // observational only — never clicks, never infers a jump. Zero is reported separately from missing support.
    private static readonly HashSet<int> censusEligible = new();
    private static readonly HashSet<int> censusMarked = new();
    private static int censusHours, censusMarchHours, censusSightings;

    private static void SiegeCensusHour()
    {
        if (inFixture > 0) return;
        censusHours++;
        var old = DebugViewSettings.drawWorldObjects;
        try
        {
            DebugViewSettings.drawWorldObjects = true;
            var s = new MovementOverlay();
            s.Collect(Surface, false, true);
            foreach (var band in WorldParty.All)
                if (OpenMatters.ShowMarch(band)) { censusMarchHours++; break; }
            foreach (var m in OpenMatters.Build(Tick))
            {
                if (m.kind != MatterKind.Siege) continue;
                censusSightings++;
                censusEligible.Add(m.sortId);
                if (s.IndexOf(LivingWorldComponent.WorldObjectById(m.sortId) as WorldParty, false) >= 0) censusMarked.Add(m.sortId);
            }
        }
        finally { DebugViewSettings.drawWorldObjects = old; }
    }

    private static IEnumerable<string> SiegeCensusReport()
    {
        Log.Message($"{Tag}C1 census hours={censusHours} marchHours={censusMarchHours} sightings={censusSightings} eligibleDistinct={censusEligible.Count} markedDistinct={censusMarked.Count} unmarkedDistinct={censusEligible.Count - censusMarked.Count}");
        if (censusEligible.Count == 0)
            Log.Message(Tag + $"C1 census zero eligible rows; support: {(censusMarchHours > 0 ? "marching war bands observed but no siege rows" : "no marching war bands observed (support absent)")}");
        return new string[0]; // observational only; the coverage check below owns failures
    }

    private static void Census()
    {
        var mode = LivingWorldMod.Stored.overlayMode;
        try { LivingWorldMod.Stored.overlayMode = Mode; CensusHour(); }
        finally { LivingWorldMod.Stored.overlayMode = mode; }
    }

    private static void CensusHour()
    {
        int live = 0;
        foreach (var layer in Find.WorldGrid.PlanetLayers.Values)
        {
            var s = new MovementOverlay();
            s.SetDebug(true);
            s.Collect(layer, true, true);
            void Record(string kind, int count)
            {
                string key = layer.Def.defName + "/" + kind;
                if (!hours.TryGetValue(key, out var values)) hours[key] = values = new();
                values.Add(count);
            }
            foreach (var kind in Enum.GetValues<MovementKind>().Where(k => k < MovementKind.PendingRevenge))
                Record(kind.ToString(), s.Count(kind));
            Record("all", s.Entries.Count);
            Record("stopped", s.Entries.Count(e => MovementOverlay.Stopped(e.Status)));
            Record("held", s.Entries.Count(e => e.Status == MovementStatus.Holding));
            Record("debug", s.DebugEntries.Count(e => e.Anchor.Valid || layer.IsRootSurface));
            live += s.Entries.Count(e => e.Kind is >= MovementKind.Merchants and <= MovementKind.Tribute or MovementKind.OtherParty);
        }
        if (live != WorldParty.All.Count) failures.Add($"census at {Tick}: {live} vs {WorldParty.All.Count}");
    }

    private static IEnumerable<string> CensusReport()
    {
        foreach (var (key, values) in hours)
        {
            values.Sort();
            Log.Message($"{Tag}{key} hours={values.Count} occupied={values.Count(v => v > 0)} sum={values.Sum()} p50={values[values.Count/2]} p95={values[(int)(values.Count*.95)]} max={values.Last()}");
        }
        return failures;
    }
}
