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

    internal static void Register()
    {
        if (AutoTest.Plan == "life" && Environment.GetEnvironmentVariable("LIVINGWORLD_MOVEMENT_CENSUS") == "1")
        {
            AutoTest.Hourly.Add(Census);
            AutoTest.Checks.Add(CensusReport);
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
        });
        AutoTest.Checks.Add(() =>
        {
            if (passed == 6) Prepare();
            Log.Message($"{Tag}cases={passed}/6");
            if (passed != 6 && failures.Count == 0) failures.Add("movement coverage incomplete");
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
        internal readonly List<WorldObject> Groups = new();
        private readonly List<Pawn> pawns = new();
        private readonly List<Thing> engines = new();
        private readonly Dictionary<string, int> launches = new(WorldParty.StatLaunchedBy);
        private readonly LivingWorldComponent owner = Comp;
        private readonly Invitation invitation = Comp.invitation;
        private readonly List<PendingRevenge> revenge = Comp.revenge;
        private readonly List<PendingRefugees> refugees = Comp.refugees;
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
            PlanetTile from = layer == Surface ? A.Tile : layer.GetClosestTile_NewTemp(A.Tile);
            PlanetTile to = layer == Surface ? B.Tile : layer.GetClosestTile_NewTemp(B.Tile);
            Require(Invitations.TryTile(from, out var l) && l == layer && Invitations.TryTile(to, out l) && l == layer && to != from, "flight projection");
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
            owner.revenge = revenge;
            owner.refugees = refugees;
            owner.invitation = invitation;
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
            f.Flight("Gravship", orbit);
            f.Flight("Gravship", orbit);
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
