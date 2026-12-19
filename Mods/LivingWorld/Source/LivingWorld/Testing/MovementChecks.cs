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
    private static int passed;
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
        });
        // v0.4 4.6 C1 census: exact eligible Region rows with a public marker over the run's hours; observational only.
        AutoTest.Hourly.Add(SiegeCensusHour);
        AutoTest.Checks.Add(SiegeCensusReport);
        AutoTest.Checks.Add(() =>
        {
            if (passed == 9) Prepare();
            Log.Message($"{Tag}cases={passed}/9");
            if (passed != 9 && failures.Count == 0) failures.Add("movement coverage incomplete");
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

        internal WorldParty Party(PartyKindDef kind, byte mission = 0, Settlement goal = null, Faction faction = null)
        {
            var p = WorldParty.Launch(kind, faction ?? A.Faction, A, goal ?? B);
            Groups.Add(p);
            p.mission = mission;
            Require(p.Spawned && p.kind == kind && p.Tile == A.Tile && p.destinationId == (goal ?? B).ID, "party setup");
            return p;
        }

        internal Caravan Caravan(Faction faction)
        {
            var pawn = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, faction);
            pawns.Add(pawn);
            var c = CaravanMaker.MakeCaravan(new[] { pawn }, faction, A.Tile, true);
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
        Require(g.Batches.Count(b => !b.Debug) >= 2 && g.Batches.All(b => b.Vertices <= 40000)
            && g.Ranges.Any(r => r.DashCount == 24) && g.Ranges.Any(r => r.Debug && r.DashCount > 0)
            && g.Ranges.Any(r => r.Debug && r.MarkerVertices > 0 && r.DashCount == 0), "batch coverage");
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
        Vector3[] RingAt(int row) => Slice(check.G.Ranges.Single(r => !r.Debug && r.Row == row));
        s.Highlight(siege, check.Now);
        Require(s.PaintedIndex == -1, "painted before the first refresh");
        var baseRanges = check.G.Ranges.ToArray();
        var baseSlices = baseRanges.Where(r => !r.Debug).ToDictionary(r => r.Row, Slice);

        Find.WorldSelector.Select(siege, playSound: false);
        s.Refresh(check.Gate, check.Now + .05);
        check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1));
        Require(check.G.GeometryProblem() == null, check.G.GeometryProblem());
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
        var ranges = check.G.Ranges.ToArray();
        Require(ranges.Length == baseRanges.Length, "range count changed");
        int emphasised = 0;
        for (int i = 0; i < ranges.Length; i++)
        {
            var b = baseRanges[i];
            Require(ranges[i].Debug == b.Debug && ranges[i].Row == b.Row && ranges[i].Batch == b.Batch
                && ranges[i].MarkerVertices == b.MarkerVertices && ranges[i].DashCount == b.DashCount
                && ranges[i].DotVertices == b.DotVertices, $"counts changed at {i}");
            if (b.Debug) continue;
            bool same = Slice(ranges[i]).SequenceEqual(baseSlices[b.Row]);
            Require(same == (b.Row != index), $"ring mismatch at {i}");
            if (!same) emphasised++;
        }
        Require(emphasised == 1, "widened more than the one ring");

        // Expiry between samples: armed 4 real seconds earlier; a refresh past expiry inside the cadence invalidates without resampling.
        s.Highlight(siege, 100);
        s.Refresh(check.Gate, 103.99);
        Require(s.PaintedIndex == index, "not painted at 103.99");
        long rev = s.GeometryRevision, samples = s.Samples;
        s.Refresh(check.Gate, 104.05);
        Require(s.Samples == samples && s.GeometryRevision == rev + 1 && s.PaintedIndex == -1, "expiry between samples");
        check.G.BuildIfChanged(s, check.Gate, new(1, .1f, 1));
        Require(RingAt(index).SequenceEqual(baseSlices[index]), "ring did not shrink back");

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
                    && t.Tile != f.A.Tile && !f.A.Faction.HostileTo(t.Faction)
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
            var range = G.Ranges.Single(r => !r.Debug && r.Row == index);
            var rand = DeedPlaceChecks.RandomStamp();
            // The test changes a stationary party's tile within a paused tick. Vanilla caches its old DrawPos.
            var expected = o is WorldParty ? layer.Origin + layer.GetTileCenter(o.Tile) : o.DrawPos;
            Require(row.Kind == kind && row.Status == status && row.Detail == 0 && row.Destination == (goal ?? PlanetTile.Invalid)
                && range.MarkerVertices > 0 && (range.DashCount > 0) == goal.HasValue && (range.DotVertices > 0) == goal.HasValue
                && S.Count(kind) == S.Entries.Count(e => e.Kind == kind)
                && S.TryResolve(Handle(o), Gate, out Vector3 pos) && pos == row.Position && pos == expected
                && DeedPlaceChecks.RandomStamp() == rand, $"expected {kind}/{status}/{goal} got {row}");
        }
    }

    private static readonly Dictionary<string, List<int>> hours = new();
    private static int inFixture;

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
