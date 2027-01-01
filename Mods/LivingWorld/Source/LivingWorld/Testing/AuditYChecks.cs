using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan "ages": what a faction keeps, loses and signs when something changed earlier the same day (the hunt "factions", 29 Dec).</summary>
[HarmonyPatch(typeof(AgesChecks), nameof(AgesChecks.Register))]
internal static class AuditYChecks
{
    private const float Carry = 0.625f, Used = 0.004f;
    private static readonly List<string> failures = new();
    private static int carryA = -1, carryB = -1, faithTown = -1, xenoTown = -1;
    private static LivingWorldComponent C => LivingWorldComponent.Instance;
    private static Dictionary<long, float> Carries => Traverse.Create(typeof(Diplomacy)).Field("driftCarry").GetValue<Dictionary<long, float>>();

    private static void Check(bool ok, string error)
    {
        if (!ok) failures.Add("auditY " + error);
    }

    private static void Postfix()
    {
        if (AutoTest.Plan != "ages") return;
        Log.Message("[LivingWorld:test] auditY registered Y1-Y7 Y9 Y11 ages");
        AutoTest.BeforeSaveSerialize.Add(StageSave);
        AutoTest.AfterReload.Add(Reloaded);
        // The cases take towns and end peoples: in the world nobody uses any more, after every other check.
        AutoTest.AfterReload.Add(() => AutoTest.Checks.Add(Run));
    }

    private static List<FactionState> Realms(int towns) => C.livingStates
        .Where(s => Diplomacy.Diplomatic(s.faction) && !Tributaries.IsClient(s.faction) && s.faction.leader != null && s.settlements.Count(t => t.Active) >= towns)
        .OrderByDescending(s => s.settlements.Count).ToList();

    private static void Relate(Faction a, Faction b, FactionRelationKind kind, int goodwill)
    {
        foreach (FactionRelation r in new[] { a.RelationWith(b), b.RelationWith(a) }) (r.kind, r.baseGoodwill) = (kind, goodwill);
    }

    private static War Fight(Faction a, Faction b)
    {
        C.wars.RemoveAll(w => w.Between(a.loadID, b.loadID));
        Relate(a, b, FactionRelationKind.Hostile, -100);
        return Diplomacy.StartWar(C, a, b, "test", ancient: false, announce: false);
    }

    private static int Told(ChronicleEventDef def, Faction f) => C.chronicle.entries.Count(e => e.def == def && e.factionA == f.loadID);

    // ---- what the save keeps ----

    private static void StageSave()
    {
        var pair = Realms(1).Take(2).ToList();
        if (pair.Count == 2)
        {
            (carryA, carryB) = (pair[0].factionId, pair[1].factionId);
            Carries[Diplomacy.Key(carryA, carryB)] = Carry;
        }
        if (C.activeSettlements.FirstOrDefault(s => s.faithKeys != null) is { } believers)
        {
            faithTown = believers.Settlement.ID;
            believers.faithTradeUsed = Used;
        }
        if (C.activeSettlements.FirstOrDefault(s => s.xenoKeys != null) is { } mixed)
        {
            xenoTown = mixed.Settlement.ID;
            mixed.xenoTradeUsed = Used;
        }
    }

    private static void Reloaded()
    {
        CompSettlementLife Town(int id) => Find.WorldObjects.Settlements.Find(s => s.ID == id)?.GetComponent<CompSettlementLife>();
        Carries.TryGetValue(Diplomacy.Key(carryA, carryB), out float carry);
        Check(carryA >= 0 && Math.Abs(carry - Carry) < 0.001f, $"Y7 the part of a goodwill point a pair had gathered is {carry} after a reload, was {Carry}");
        Check(faithTown >= 0 && Math.Abs((Town(faithTown)?.faithTradeUsed ?? 0f) - Used) < 0.0001f, $"Y9 the faith a town took in by trade is {Town(faithTown)?.faithTradeUsed} after a reload, was {Used} (town {faithTown})");
        Check(xenoTown >= 0 && Math.Abs((Town(xenoTown)?.xenoTradeUsed ?? 0f) - Used) < 0.0001f, $"Y9 the people a town took in by trade are {Town(xenoTown)?.xenoTradeUsed} after a reload, were {Used} (town {xenoTown})");
    }

    // ---- the cases ----

    private static IEnumerable<string> Run()
    {
        int cases = 0;
        void Case(string id, Action test)
        {
            C.RebuildIndexes(false);
            using var random = Rand.Block(1229);
            try { test(); cases++; }
            catch (Exception ex) { failures.Add($"auditY {id}: {ex}"); }
        }
        Case("Y5", CapitalFalls);
        Case("Y1", NoHeir);
        Case("Y6", FallenRuler);
        Case("Y2", LateEnvoy);
        Case("Y4", TakenToday);
        Case("Y4 reset", ResetToday);
        Case("Y3", OneWar);
        Case("Y11", LastTownRestored);
        Log.Message($"[LivingWorld:test] auditY cases={cases}/8 failures={failures.Count}");
        return failures;
    }

    /// <summary>A capital two people larger than the next town is still the capital when the battle that takes it has killed more than two.</summary>
    private static void CapitalFalls()
    {
        foreach (int fall in new[] { 1, 2, 0 })
        {
            C.RebuildIndexes(false);
            FactionState loser = Realms(3)[0];
            Faction attacker = Realms(1).First(s => s != loser).faction;
            foreach (CompSettlementLife s in loser.settlements) s.population = 100f;
            CompSettlementLife seat = loser.settlements.First(s => s.Active && !SettlementOps.Protected(s.Settlement) && !Sickness.Shut(s));
            seat.population = 102f;
            seat.garrison = 0f;
            Check(SettlementOps.CapitalOf(loser.faction) == seat.Settlement, "Y5 the town of 102 is not the capital");
            Fight(attacker, loser.faction);
            loser.capitalFellTick = FactionState.Never;
            BattleResult r;
            try
            {
                (Battle.TestFall, Battle.TestNoFall) = (fall, fall == 0);
                r = Battle.Resolve(attacker, C.StateFor(attacker).settlements[0].Settlement, seat, 1000000f);
            }
            finally { (Battle.TestFall, Battle.TestNoFall) = (null, false); }
            Check(r.attackerWon && r.razed == (fall == 1) && r.captured == (fall == 2), $"Y5 the battle did not end as staged ({fall}): won {r.attackerWon}, razed {r.razed}, captured {r.captured}");
            Check((loser.capitalFellTick != FactionState.Never) == (fall != 0), $"Y5 {(fall == 1 ? "a razed" : fall == 2 ? "a captured" : "a plundered")} capital: fell at {loser.capitalFellTick}");
        }
    }

    private static int refused;
    private static bool RefuseLeader()
    {
        refused++;
        throw new InvalidOperationException("auditY: no leader can be made");
    }

    /// <summary>The ruler falls with the capital and the game cannot make another: the town still changes hands.</summary>
    private static void NoHeir()
    {
        FactionState loser = Realms(3).First(s => Find.WorldPawns.Contains(s.faction.leader) && !Find.QuestManager.IsReservedByAnyQuest(s.faction.leader));
        Faction f = loser.faction, conqueror = Realms(1).First(s => s != loser).faction;
        Settlement seat = SettlementOps.CapitalOf(f);
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".auditY1");
        var target = AccessTools.Method(typeof(Faction), nameof(Faction.TryGenerateNewLeader));
        refused = 0;
        string thrown = null;
        try
        {
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(AuditYChecks), nameof(RefuseLeader)) { priority = Priority.First });
            for (int i = 0; i < 60 && refused == 0; i++) // the ruler falls with half the capitals: until the roll comes up
            {
                if (seat.Faction != f) seat.SetFaction(f);
                seat.GetComponent<CompSettlementLife>().population = 100000f; // each capture takes some: still the largest
                try { SettlementOps.Capture(seat, conqueror); }
                catch (Exception e) { thrown = e.Message; }
            }
        }
        finally
        {
            harmony.Unpatch(target, HarmonyPatchType.Prefix, harmony.Id);
            if (f.leader == null) f.TryGenerateNewLeader();
        }
        Check(refused > 0, "Y1 no ruler fell with the capital in 60 tries");
        Check(thrown == null && seat.Faction == conqueror, $"Y1 the captured town belongs to {seat.Faction?.Name}, not to {conqueror.Name}; thrown: {thrown ?? "nothing"}");
    }

    /// <summary>A fallen people's ruler ends no plan and has no successor in the chronicle; the same ruler does while the people lives.</summary>
    private static void FallenRuler()
    {
        FactionState fs = Realms(1)[0];
        Faction f = fs.faction;
        Narrative.FactionDay(fs); // whatever this people had to tell before
        int Entries(bool defeated)
        {
            int before = C.chronicle.entries.Count(e => e.factionA == f.loadID);
            (fs.goal, fs.goalSince, fs.goalProgress) = (RulerGoalKind.Prosper, SimClock.Now - 100 * GenDate.TicksPerYear, 0);
            f.defeated = defeated;
            try
            {
                Narrative.FactionDay(fs);
                fs.lastLeaderThingId = f.leader.thingIDNumber + 1000000;
                Narrative.FactionDay(fs);
            }
            finally { f.defeated = false; }
            return C.chronicle.entries.Count(e => e.factionA == f.loadID) - before;
        }
        int fallen = Entries(true), living = Entries(false);
        Check(fallen == 0, $"Y6 the ruler of a fallen people wrote {fallen} entries");
        Check(living >= 2, $"Y6 control: the ruler of a living people wrote {living} entries, expected the plan's end and the succession");
    }

    /// <summary>The town an envoy walks to was taken while they walked: nothing is signed there. In the right hands: peace, once.</summary>
    private static void LateEnvoy()
    {
        var realms = Realms(2);
        FactionState asker = realms[0], other = realms.First(s => s != asker && !Diplomacy.BornEnemy(s.faction, asker.faction));
        Faction third = Realms(1).First(s => s != asker && s != other).faction;
        Settlement origin = asker.settlements.First(s => s.Active).Settlement, goal = other.settlements.First(s => s.Active).Settlement;
        foreach (bool taken in new[] { true, false })
        {
            War war = Fight(asker.faction, other.faction);
            war.AddScore(other.factionId, 1000f);
            (asker.treasury, other.treasury) = (4000f, 1000f);
            int told = Told(LWChronicleDefOf.LW_PeaceMade, asker.faction);
            WorldParty envoy = WorldParty.Launch(LWPartyDefOf.LW_Envoy, asker.faction, origin, goal);
            envoy.targetFactionId = other.factionId;
            envoy.mission = (byte)EnvoyMission.Peace;
            goal.SetFaction(taken ? third : other.faction);
            envoy.kind.Worker.ArrivedAtDestination(envoy);
            goal.SetFaction(other.faction);
            int signed = Told(LWChronicleDefOf.LW_PeaceMade, asker.faction) - told;
            string state = $"hostile {asker.faction.HostileTo(other.faction)}, war active {war.Active}, treasury {asker.treasury}, entries {signed}";
            if (taken) Check(asker.faction.HostileTo(other.faction) && war.Active && asker.treasury == 4000f && other.treasury == 1000f && signed == 0, "Y2 peace was signed in a town of a third people: " + state);
            else Check(!asker.faction.HostileTo(other.faction) && !war.Active && asker.treasury < 4000f && signed == 1, "Y2 control: no single peace in the right town: " + state);
            Check(envoy.Destroyed || envoy.phase == PartyPhase.Returning, $"Y2 the envoy did not turn back (taken: {taken})");
            if (!envoy.Destroyed) envoy.Disband();
        }
    }

    /// <summary>Whether the town's output is what its owner's age makes of it now.</summary>
    private static bool Fresh(CompSettlementLife s)
    {
        float[] had = s.productionPerCapita.ToArray();
        SettlementEconomy.RecomputeProfile(s);
        return had.Zip(s.productionPerCapita, (x, y) => Math.Abs(x - y) < 0.00001f).All(same => same);
    }

    private static (FactionState learner, FactionState other) Learner()
    {
        var realms = Realms(3);
        FactionState learner = realms.First(s => s.faction.def.techLevel < TechLevel.Spacer && KnowHow.CanLearn(s));
        return (learner, realms.First(s => s != learner));
    }

    /// <summary>A people that takes two towns in a day and learns from the second: the first one works with the new age too.</summary>
    private static void TakenToday()
    {
        (FactionState learner, FactionState other) = Learner();
        (learner.techBonus, learner.techProgress) = (0, 0f);
        foreach (CompSettlementLife s in learner.settlements) SettlementEconomy.RecomputeProfile(s);
        CompSettlementLife own = learner.settlements.First(s => s.Active), first = other.settlements.Where(s => s.Active && SettlementOps.CapitalOf(other.faction) != s.Settlement).First();
        SettlementOps.Capture(first.Settlement, learner.faction);
        float before = own.productionPerCapita.Sum();
        KnowHow.TestAdvance(C, learner);
        KnowHow.TestPendingSplits = null;
        Check(before != own.productionPerCapita.Sum(), "Y4 control: the new age changed nothing in an old town");
        Check(Fresh(own), "Y4 control: an old town works with the old age");
        Check(Fresh(first), "Y4 a town taken this morning works with the age its new owner had then");
    }

    /// <summary>The settings window's reset comes the day a town was lost and another one taken: it shrinks the towns the people has, not those it had.</summary>
    private static void ResetToday()
    {
        (FactionState learner, FactionState other) = Learner();
        foreach (FactionState s in C.factionStates) (s.techBonus, s.techProgress) = (0, 0f);
        learner.techBonus = 1;
        foreach (CompSettlementLife s in learner.settlements.Concat(other.settlements)) SettlementEconomy.RecomputeProfile(s);
        CompSettlementLife lost = learner.settlements.First(s => s.Active && SettlementOps.CapitalOf(learner.faction) != s.Settlement);
        CompSettlementLife taken = other.settlements.First(s => s.Active && SettlementOps.CapitalOf(other.faction) != s.Settlement);
        SettlementOps.Capture(lost.Settlement, other.faction);
        SettlementOps.Capture(taken.Settlement, learner.faction);
        (learner.techBonus, learner.techProgress) = (1, 0f); // what the captures taught is not the case
        (other.techBonus, other.techProgress) = (0, 0f);
        SettlementEconomy.RecomputeProfile(lost);
        SettlementEconomy.RecomputeProfile(taken);
        lost.population = lost.populationCapacity * 10f;
        taken.population = taken.populationCapacity * 10f;
        float had = lost.population, full = taken.population;
        KnowHow.ResetAll(C);
        Check(lost.population == had, $"Y4 the reset shrank a town its people lost this morning from {had:F0} to {lost.population:F0}");
        Check(taken.population < full, $"Y4 the reset left a town its people took this morning at {full:F0}");
        Check(Fresh(taken), "Y4 after the reset a town taken this morning still works with the learned age");
    }

    /// <summary>Goodwill climbs out of hostility in the day's drift and war is declared again before the next day: one war, not two.</summary>
    private static void OneWar()
    {
        var realms = Realms(1);
        FactionState x = realms[0], y = realms.First(s => s != x && !Diplomacy.BornEnemy(s.faction, x.faction));
        War old = Fight(x.faction, y.faction);
        Relate(x.faction, y.faction, FactionRelationKind.Hostile, -1);
        Carries[Diplomacy.Key(x.factionId, y.factionId)] = 6f;
        Diplomacy.PairDay(C, x, y, 1f);
        Check(!x.faction.HostileTo(y.faction), $"Y3 the drift did not end the hostility: goodwill {x.faction.GoodwillWith(y.faction)}");
        Check(!old.Active, "Y3 the war goes on between peoples that are no longer hostile");
        War next = Diplomacy.DeclareWar(C, x.faction, y.faction, "test");
        int active = C.wars.Count(w => w.Active && w.Between(x.factionId, y.factionId));
        Check(next != null && active == 1, $"Y3 {active} wars at once between the same two peoples");
    }

    /// <summary>An occupier loses its last town to the people it once ended: nobody is left to be at war with. With a town left there is one war.</summary>
    private static void LastTownRestored()
    {
        var rise = AccessTools.Method(typeof(Rebellion), "Rise");
        foreach (bool last in new[] { false, true })
        {
            C.RebuildIndexes(false);
            var realms = Realms(2);
            FactionState parent = realms.Last(s => Rebellion.CanSplit(s.faction.def));
            FactionState fallen = Realms(1).First(s => s != parent && Rebellion.CanSplit(s.faction.def) && !Diplomacy.BornEnemy(s.faction, parent.faction));
            var towns = parent.settlements.Where(s => s.Active).ToList();
            if (last)
            {
                foreach (Settlement s in Find.WorldObjects.Settlements.Where(s => s.Faction == parent.faction && s != towns[0].Settlement).ToList()) s.SetFaction(fallen.faction);
                C.RebuildIndexes(false);
            }
            rise.Invoke(null, new object[] { C, towns[0], parent.faction, null, null, 0, fallen.faction });
            Faction rebels = towns[0].Settlement.Faction;
            int wars = C.wars.Count(w => w.Active && w.Between(rebels.loadID, parent.factionId));
            Check(rebels != parent.faction && parent.faction.defeated == last, $"Y11 the rising did not go as staged (last town: {last}): owner {rebels.Name}, occupier defeated {parent.faction.defeated}");
            Check(wars == (last ? 0 : 1), $"Y11 {wars} wars between the restored people and an occupier {(last ? "without a town" : "with towns left")}");
        }
    }
}
