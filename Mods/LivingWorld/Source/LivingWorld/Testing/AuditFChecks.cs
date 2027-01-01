using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditFChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan is not ("normal" or "diplomacy" or "auditfix")) return;
        Log.Message("[LivingWorld:test] audit F registered");
        AutoTest.Checks.Add(Checks);
        if (AutoTest.Plan == "auditfix")
        {
            AutoTest.BeforeSave.Insert(0, () => RaidGroups(true, true));
            AutoTest.AfterReload.Add(() =>
            {
                var map = Neighbourhood.Home;
                Lord lord = map.lordManager.lords.Single(l => l.loadID == savedLord);
                var ctx = Bridge.ContextOf(lord);
                var life = ((Settlement)LivingWorldComponent.WorldObjectById(savedTown)).GetComponent<CompSettlementLife>();
                if (ctx is not { raidShareAssigned: true, strengthPaid: 150 } || life.garrison != expectedGarrison)
                    errors.Add("F5 shares or credit across reload");
                Remove(map, lord, false);
                if (life.garrison != expectedGarrison || Bridge.ContextOf(lord) != null) errors.Add("F5 paid twice on removal");
                life.garrison = originalGarrison;
            });
        }
    }

    private static readonly List<string> errors = new();
    private static int savedTown, savedLord;
    private static float originalGarrison, expectedGarrison;

    private static void Remove(Map map, Lord lord, bool exited)
    {
        foreach (var pawn in lord.ownedPawns.ToArray())
        {
            lord.Notify_PawnLost(pawn, exited ? PawnLostCondition.ExitedMap : PawnLostCondition.Vanished);
            pawn.Destroy();
        }
        if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
    }

    private static void RaidGroups(bool escaped, bool reload)
    {
        using var random = Rand.Block(97);
        var map = Neighbourhood.Home;
        var life = LivingWorldComponent.Instance.activeSettlements.First(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer));
        var town = life.Settlement;
        var f = town.Faction;
        var settings = LivingWorldMod.Stored;
        var old = (Bridge.Scope, settings.worldParties, settings.figures);
        float start = life.garrison;
        var scope = new IncidentContext { kind = ContextKind.Raid, originId = town.ID, factionId = f.loadID,
            partyId = town.ID, strengthPaid = 200, raidLords = new() };
        var kind = f.def.basicMemberKind ?? f.RandomPawnKind();
        Lord Make(int count)
        {
            var pawns = new List<Pawn>();
            for (int i = 0; i < count; i++)
            {
                var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, forceGenerateNewPawn: true,
                    canGeneratePawnRelations: false));
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                pawns.Add(pawn);
            }
            return LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, pawns);
        }
        try
        {
            settings.worldParties = settings.figures = false;
            Bridge.Scope = scope;
            life.garrison = 500;
            Lord first = Make(1);
            var small = Bridge.ContextOf(first);
            Remove(map, first, escaped);
            Lord second = Make(3);
            var large = Bridge.ContextOf(second);
            if (life.garrison != 500 || scope.raidLords.Count != 2 || small.pawnsExited != (escaped ? 1 : 0))
                errors.Add("F5 removal precondition");
            Bridge.AssignRaidShares(scope);
            Log.Message($"[LivingWorld:test] F5 early exit={escaped} levy={small.strengthPaid}/{large.strengthPaid} home={life.garrison}");
            if (!small.raidShareAssigned || !large.raidShareAssigned || small.strengthPaid != 50 || large.strengthPaid != 150
                || life.garrison != (escaped ? 550 : 500)) errors.Add($"F5 early removal escaped={escaped}");
            if (reload)
            {
                savedLord = second.loadID;
                savedTown = town.ID;
                originalGarrison = start;
                expectedGarrison = 550;
            }
            else
            {
                Remove(map, second, !escaped);
                if (life.garrison != (escaped ? 550 : 650)) errors.Add($"F5 wrong total escaped={escaped}");
            }
        }
        finally
        {
            (Bridge.Scope, settings.worldParties, settings.figures) = old;
            if (!reload) life.garrison = start;
        }
    }

    private static void TurnBacks(LivingWorldComponent comp)
    {
        Map map = Neighbourhood.Home;
        var source = comp.activeSettlements.First(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer)
            && Find.WorldReachability.CanReach(x.Settlement.Tile, map.Tile));
        var f = source.Settlement.Faction;
        var settings = LivingWorldMod.Stored;
        var truces = AccessTools.FieldRefAccess<LivingWorldComponent, Dictionary<int, int>>("tributeTruces");
        var old = (settings.raidsAsWarBands, source.garrison, truces(comp));
        var restore = NoticesChecks.SnapshotTributePresentation();
        bool had = Bridge.PreferredSource.TryGetValue(f.loadID, out int hint);
        var faults = Bridge.TestRaidFaults.ToArray();
        try
        {
            settings.raidsAsWarBands = true;
            Bridge.TestRaidFaults.Clear();
            foreach (bool truce in new[] { false, true })
            foreach (int levy in new[] { 0, 100 })
            {
                truces(comp) = new();
                source.garrison = levy;
                Bridge.PreferredSource[f.loadID] = source.Settlement.ID;
                var parms = new IncidentParms { faction = f, target = map, points = 1000, raidStrategy = RaidStrategyDefOf.ImmediateAttack,
                    raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn };
                if (!Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, parms))
                {
                    errors.Add($"F4 walk-in refusal levy={levy}");
                    continue;
                }
                var band = WorldParty.All.Single(x => x.deferredParms == parms);
                try
                {
                    if (band.strengthPaid != levy || source.garrison != 0 || band.Origin != source.Settlement)
                        errors.Add("F4 wrong starting debit");
                    band.Tile = map.Tile;
                    if (truce) comp.SetTributeTruce(f, Find.TickManager.TicksGame + GenDate.TicksPerDay);
                    else Bridge.TestRaidFaults.Enqueue(DeferredOutcome.NotApplicable);
                    band.kind.Worker.ArrivedAtDestination(band);
                    if (band.phase != PartyPhase.Returning || band.strength != levy || band.deferredParms != null || Bridge.TestRaidFaults.Count != 0)
                        errors.Add($"F4 return levy={levy} truce={truce}");
                    band.kind.Worker.ArrivedHome(band);
                    if (source.garrison != levy) errors.Add("F4 garrison changed after refund");
                }
                finally { band.Disband(); }
            }
        }
        finally
        {
            (settings.raidsAsWarBands, source.garrison, truces(comp)) = old;
            if (had) Bridge.PreferredSource[f.loadID] = hint;
            else Bridge.PreferredSource.Remove(f.loadID);
            Bridge.TestRaidFaults.Clear();
            foreach (var fault in faults) Bridge.TestRaidFaults.Enqueue(fault);
            restore();
        }
    }

    private static void Seller()
    {
        Map map = Neighbourhood.Home;
        var towns = LivingWorldComponent.Instance.activeSettlements;
        var valid = towns.First(x => x.Active && !x.Settlement.Faction.HostileTo(Faction.OfPlayer)
            && Find.WorldReachability.CanReach(x.Settlement.Tile, map.Tile)).Settlement;
        var f = valid.Faction;
        var captured = towns.First(x => x.Active && x.Settlement.Faction != f).Settlement;
        var settings = LivingWorldMod.Stored;
        int cap = settings.maxParties;
        var def = IncidentDefOf.TraderCaravanArrival;
        bool Direct(Settlement town)
        {
            Lord lord = LordMaker.MakeNewLord(f, new LordJob_TradeWithColony(f, map.Center), map);
            var ctx = Bridge.ContextOf(lord);
            map.lordManager.RemoveLord(lord);
            return ctx != null && ctx.originId == town.ID && ctx.originUnlinked == (town == captured);
        }
        try
        {
            foreach (bool full in new[] { false, true })
            {
                settings.maxParties = full ? 0 : cap; // the hard stop: a full map refuses no trader any more
                var p = new IncidentParms { faction = f, target = map };
                var inner = new IncidentParms { faction = f, target = map };
                bool ok = Bridge.WithPreferred(Bridge.PreferredTradeSource, def, p, f, captured.ID, () =>
                {
                    if (Bridge.TryDispatchTraders(def, p))
                    {
                        WorldParty.All.Single(x => x.deferredParms == p).Disband();
                        return false;
                    }
                    return Bridge.RunDirectTrade(def, p, () =>
                        Bridge.WithPreferred(Bridge.PreferredTradeSource, def, inner, f, valid.ID,
                            () => Bridge.RunDirectTrade(def, inner, () => Direct(valid))) && Direct(captured));
                });
                if (!ok) errors.Add($"F2 rejected preferred seller redirected full={full}");
            }
        }
        finally { settings.maxParties = cap; }
    }

    internal static BattleResult HostileBattle(Faction attacker, Settlement origin, CompSettlementLife target, float strength)
    {
        var defender = target.Settlement.Faction;
        var ab = attacker.RelationWith(defender);
        var ba = defender.RelationWith(attacker);
        var old = (ab.kind, ba.kind);
        try
        {
            ab.kind = ba.kind = FactionRelationKind.Hostile;
            return Battle.Resolve(attacker, origin, target, strength);
        }
        finally { (ab.kind, ba.kind) = old; }
    }

    private static IEnumerable<string> Checks()
    {
        using var random = Rand.Block(42);
        var comp = LivingWorldComponent.Instance;
        var a = comp.activeSettlements.First(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer));
        var b = comp.activeSettlements.First(x => x.Active && a.Settlement.Faction.HostileTo(x.Settlement.Faction));
        var sender = a.Settlement.Faction;
        var fs = comp.ExistingStateFor(sender);
        float before = b.garrison;
        float from = a.garrison;
        var settings = LivingWorldMod.Stored;
        var old = (settings.worldParties, settings.maxParties);
        var party = WorldParty.Launch(LWPartyDefOf.LW_WarBand, sender, a.Settlement, b.Settlement);
        var failures = new List<string>();
        void Test(bool ok, string id)
        {
            Log.Message($"[LivingWorld:test] {id} {(ok ? "PASS" : "FAIL")}");
            if (!ok) failures.Add(id);
        }
        try
        {
            settings.worldParties = true;
            settings.maxParties = 10000;
            if (AutoTest.Plan == "auditfix") TurnBacks(comp);
            Seller();
            RaidGroups(false, false);
            RaidGroups(true, false);
            failures.AddRange(errors);
            Test(Bridge.PickSource(sender, a.Settlement.Tile, false, 1, s => s == a) == a.Settlement, "F1 live source");
            fs.settlements.Add(b);
            Test(Bridge.PickSource(sender, b.Settlement.Tile, false, 1, s => s == b) == null, "F1 stale source");
            party.originId = b.Settlement.ID;
            party.strength = 100;
            party.kind.Worker.ArrivedHome(party);
            Test(b.garrison == before, "F2 captor credited");
            party.originId = a.Settlement.ID;
            party.kind.Worker.ArrivedHome(party);
            Test(UnityEngine.Mathf.Abs(a.garrison - from - 100f) <= 0.01f, "F2 owned credit");
            var launched = Military.LaunchBand(comp, fs, a, b, 25f);
            if (launched.party == null || Mathf.Abs(a.garrison - from - 75f) > 0.01f)
                Log.Message($"[LivingWorld:test] F3 party={launched.party != null} instant={launched.instant} garrison={a.garrison:R} from={from:R} hostile={sender.HostileTo(b.Settlement.Faction)}");
            Test(launched.party != null && Mathf.Abs(a.garrison - from - 75f) <= 0.01f, "F3 live launch");
            launched.party?.Disband();
            party.strength = 1000;
            party.deferredParms = new IncidentParms();
            party.kind.Worker.DestinationLost(party);
            Test(party.strength == 0, "F4 zero levy");
            var scope = new IncidentContext { kind = ContextKind.Raid, partyId = party.ID, strengthPaid = 200 };
            Test(scope.CloneForLord(1).strengthPaid + scope.CloneForLord(2).strengthPaid <= 200, "F5 duplicate levy");
            party.strengthPaid = 80;
            party.strength = 32;
            Test(Bridge.InterceptionCredit(party) == 32, "F5 survivor cap");
            party.contextId = scope.id;
            party.strengthPaid = 0;
            Test(Bridge.InterceptionCredit(party) == 0, "F5 zero credit marked return");
            bool defeated = sender.defeated;
            try
            {
                sender.defeated = true;
                var launch = Military.LaunchBand(comp, fs, a, b, 25f);
                Test(!launch.instant && launch.party == null && launch.result.loot == 0, "F3 defeated attacker");
                launch.party?.Disband();
            }
            finally { sender.defeated = defeated; }
        }
        finally
        {
            fs.settlements.Remove(b);
            b.garrison = before;
            a.garrison = from;
            (settings.worldParties, settings.maxParties) = old;
            party.Disband();
        }
        return failures;
    }
}
