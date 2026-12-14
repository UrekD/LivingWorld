using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditEChecks
{
    private static bool loaded, started, entered;
    internal static bool Loaded => loaded;
    private static readonly List<string> errors = new();

    private static int bandId, walkerId, factionId;
    private static PlanetTile expectedTile;
    private static float paid;
    private static Action queued;
    private static bool capture;

    internal static void Expect(WorldParty band, Pawn pawn, PlanetTile tile)
    {
        bandId = band.ID;
        walkerId = pawn.thingIDNumber;
        factionId = band.Faction.loadID;
        expectedTile = tile;
        paid = band.strengthPaid;
    }

    // Headless has no repaint to advance a synchronous map long event. Drain only our own event,
    // after checking the reservation and before the next simulated tick.
    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), typeof(Action), typeof(string),
        typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action))]
    private static class Drain
    {
        private static bool Prepare() => GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && plan == "auditfix";
        private static bool Prefix(Action action, string textKey)
        {
            if (!capture || textKey != "GeneratingMapForNewEncounter") return true;
            if (queued != null) errors.Add("E2 duplicate map callback");
            else queued = action;
            return false;
        }
    }

    private static void Postfix()
    {
        if (AutoTest.Plan is not ("auditfix" or "intercept")) return;
        Log.Message("[LivingWorld:test] audit E1/E2 registered");
        AutoTest.AfterReload.Add(() => loaded = true);
        AutoTest.Hourly.Add(Cross);
        AutoTest.Checks.Add(() =>
        {
            if (!entered) errors.Add("E1 no map with caravan, enemy lord and context");
            return errors;
        });
    }

    private static void Cross()
    {
        if (started || !loaded || AutoTest.Plan != "auditfix" || LongEventHandler.AnyEventNowOrWaiting) return;
        Map map = Neighbourhood.Home;
        Pawn walker = map.mapPawns.FreeColonistsSpawned.First(x => !x.Downed && x.DevelopmentalStage.Adult());
        var home = LivingWorldComponent.Instance.activeSettlements.First(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer)
            && x.Settlement.Faction.def.pawnGroupMakers?.Any(g => g.kindDef == PawnGroupKindDefOf.Combat) == true).Settlement;
        var tiles = new List<PlanetTile>();
        Find.WorldGrid.GetTileNeighbors(map.Tile, tiles);
        var tile = tiles.First(t => Find.World.pathGrid.Passable(t) && CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(t));
        Caravan caravan = CaravanMaker.MakeCaravan(new[] { walker }, Faction.OfPlayer, tile, true);
        WorldParty Make()
        {
            var p = WorldParty.Launch(LWPartyDefOf.LW_WarBand, home.Faction, home, map.Parent);
            p.Tile = tile;
            p.strength = 1000;
            p.strengthPaid = 100;
            p.deferredDef = IncidentDefOf.RaidEnemy;
            p.deferredParms = new IncidentParms { faction = home.Faction, target = map, points = 1000 };
            return p;
        }
        started = true;
        var difficulty = Find.Storyteller.difficulty;
        var old = (difficulty.allowBigThreats, Interception.TestNoMap, Interception.TestEmptyDraws);
        try
        {
            difficulty.allowBigThreats = false;
            Interception.TestNoMap = true;
            foreach (var phase in new[] { PartyPhase.Outbound, PartyPhase.Returning })
            {
                var off = Make();
                off.phase = phase;
                using var random = Rand.Block(114);
                var state = Traverse.Create(typeof(Rand)).Property("StateCompressed");
                ulong before = state.GetValue<ulong>();
                bool accepted = Interception.TryEncounter(off);
                if (accepted || off.Destroyed || off.deferredParms == null || before != state.GetValue<ulong>())
                    errors.Add($"E1 {phase} peaceful encounter consumed band or drew RNG");
                off.Disband();
            }
            difficulty.allowBigThreats = true;
            var dry = Make();
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    Interception.LastDraws = -1;
                    Interception.TestEmptyDraws = 5;
                    if (Interception.TryEncounter(dry) || Interception.LastDraws != 5 || Interception.TestEmptyDraws != 0 || dry.Destroyed || dry.deferredParms == null)
                        errors.Add($"E2 empty draw attempt {attempt} left a reservation or consumed the raid");
                }
            }
            finally { dry.Disband(); Interception.TestEmptyDraws = 0; }
            Interception.TestNoMap = false;
            var first = Make();
            var other = Make();
            Expect(first, walker, tile);
            capture = true;
            if (!Interception.TryEncounter(first) || queued == null || !first.encounterPending || first.Destroyed || first.deferredParms == null)
                errors.Add("E2 first band absent before entry");
            if (Interception.TryEncounter(first)) errors.Add("E2 same band queued twice");
            difficulty.allowBigThreats = false;
            queued?.Invoke();
            queued = null;
            if (first.encounterPending || first.Destroyed || first.deferredParms == null || first.strengthPaid != 100
                || !Traverse.Create(first).Field("needsPath").GetValue<bool>()) errors.Add("E2 peaceful abort lost mission");
            difficulty.allowBigThreats = true;
            int beforeEntry = Interception.StatEncounters;
            if (!Interception.TryEncounter(first) || queued == null) errors.Add("E2 fresh attempt refused");
            // Capture a second callback against the same caravan before the first one enters.
            // Draining the second reservation after entry must leave its raid intact.
            Action enter = queued;
            queued = null;
            if (!Interception.TryEncounter(other) || queued == null || !other.encounterPending)
                errors.Add("E2 second crossing never reserved");
            Action stale = queued;
            queued = null;
            capture = false;
            enter?.Invoke();
            stale?.Invoke();
            if (!first.Destroyed || first.deferredParms != null || first.encounterPending || Interception.StatEncounters != beforeEntry + 1
                || other.encounterPending || other.Destroyed || other.deferredParms == null || other.strengthPaid != 100
                || !Traverse.Create(other).Field("needsPath").GetValue<bool>())
                errors.Add("E2 duplicate crossing committed");
            other.Disband();
        }
        finally { queued = null; capture = false; (difficulty.allowBigThreats, Interception.TestNoMap, Interception.TestEmptyDraws) = old; }
    }

    [HarmonyPatch(typeof(Interception), nameof(Interception.MakeEncounterLord))]
    private static class Entry
    {
        private static void Postfix(Map map, List<Pawn> enemies, Lord __result)
        {
            if (AutoTest.Plan is not ("auditfix" or "intercept")) return;
            entered |= loaded && map.Tile == expectedTile && map.mapPawns.FreeColonistsSpawned.Any(x => x.thingIDNumber == walkerId)
                && __result != null && __result.faction.loadID == factionId && __result.faction.HostileTo(Faction.OfPlayer)
                && Bridge.ContextOf(__result) is { } ctx && ctx.partyId == bandId && ctx.raidShareAssigned && ctx.strengthPaid == paid && !WorldParty.All.Any(p => p.ID == ctx.partyId)
                && enemies.Any(p => p.Spawned && p.Map == map && p.GetLord() == __result);
            Log.Message($"[LivingWorld:test] E1 real map and lord={entered}");
        }
    }
}
