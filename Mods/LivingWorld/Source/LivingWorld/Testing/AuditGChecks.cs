using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(AgesChecks), nameof(AgesChecks.Register))]
internal static class AuditGChecks
{
    private static readonly List<string> failures = new();
    private static int[] queued;
    private static int cases;
    private static void Check(bool ok, string error)
    {
        if (!ok) failures.Add(error);
    }

    private static void Postfix()
    {
        if (AutoTest.Plan != "ages") return;
        Log.Message("[LivingWorld:test] audit G registered expected=2");
        AutoTest.BeforeSave.Insert(0, Capture);
        AutoTest.AfterReload.Add(Drain);
        AutoTest.OnBegin.Add(() => AutoTest.Checks.Add(Ownership));
    }

    private static IEnumerable<FactionState> Parents(LivingWorldComponent c) => c.factionStates
        .Where(fs => fs.faction is { defeated: false } f && !f.def.permanentEnemy && Rebellion.CanSplit(f.def))
        .OrderByDescending(fs => fs.settlements.Count);

    private static void Capture()
    {
        var c = LivingWorldComponent.Instance;
        c.RebuildIndexes(false);
        var parents = Parents(c).Where(x => x.settlements.Count >= 5 && x.faction.def.techLevel < TechLevel.Ultra).Take(2).ToList();
        if (parents.Count != 2) throw new InvalidOperationException("G2 SKIP need two large factions");
        var teacher = c.factionStates.First(x => x.faction is { defeated: false } && x.faction.def.techLevel >= TechLevel.Industrial && !parents.Contains(x));
        teacher.techBonus = 2;
        KnowHow.TestPendingSplits = new();
        foreach (var fs in parents)
        {
            fs.techBonus = 0;
            fs.techProgress = .9f;
            KnowHow.Notify_Captured(c, fs.faction, teacher.faction);
            Check(fs.techBonus == 1, $"G2 capture did not advance {fs.factionId}");
        }
        queued = parents.Select(x => x.factionId).ToArray();
        Check(KnowHow.TestPendingSplits.SequenceEqual(queued), "G2 queue not seeded");
        c.lastRebellionTick = int.MinValue / 2;
        Log.Message($"[LivingWorld:test] G2 saved {string.Join(",", KnowHow.TestPendingSplits)}");
    }

    private static void Drain()
    {
        using var random = Rand.Block(176);
        var c = LivingWorldComponent.Instance;
        string ids = string.Join(",", KnowHow.TestPendingSplits);
        Check(KnowHow.TestPendingSplits.SequenceEqual(queued), $"G2 reload [{ids}] expected [{string.Join(",", queued)}]");
        int before = c.rebellions;
        var a = c.FactionById(queued[0]);
        var b = c.FactionById(queued[1]);
        int first = SettlementOps.SettlementCount(a), second = SettlementOps.SettlementCount(b);
        bool force = KnowHow.TestForceSplit;
        try
        {
            KnowHow.TestForceSplit = true;
            KnowHow.ProcessSplits(c);
            Check(!Rebellion.CanRise(c), "G2 first rise did not start cooldown");
            KnowHow.ProcessSplits(c);
            Check(c.rebellions == before + 1 && SettlementOps.SettlementCount(a) == first - 1 &&
                SettlementOps.SettlementCount(b) == second && KnowHow.TestPendingSplits.Count == 0, "G2 ordered drain/cooldown");
            KnowHow.TestPendingSplits = new() { int.MaxValue };
            int n = c.factionStates.Count;
            KnowHow.ProcessSplits(c);
            Check(KnowHow.TestPendingSplits.Count == 0 && c.factionStates.Count == n, "G2 missing parent seeded");
            Log.Message($"[LivingWorld:test] G2 loaded [{ids}] rises={c.rebellions - before}");
            cases++;
        }
        finally { KnowHow.TestForceSplit = force; c.RebuildIndexes(false); }
    }

    // Observe the decisions without allowing the first bad decision to change the next fixture.
    private static bool probing;
    private static readonly List<int> picks = new();
    private static bool ObserveRise(CompSettlementLife s)
    {
        if (!probing) return true;
        picks.Add(s.Settlement.ID);
        return false;
    }

    private static IEnumerable<string> Ownership()
    {
        using var random = Rand.Block(122);
        var c = LivingWorldComponent.Instance;
        c.RebuildIndexes(false);
        var fs = Parents(c).FirstOrDefault(x => x.settlements.Count(s => s.Active && SettlementOps.CanFall(s.Settlement)) >= 7)
            ?? throw new InvalidOperationException("G1 SKIP need seven eligible towns");
        var f = fs.faction;
        var other = Parents(c).First(x => x != fs && x.settlements.Count > 1).faction;
        var capital = SettlementOps.CapitalOf(f);
        var all = fs.settlements.ToList();
        var towns = all.Where(s => s.Active && s.Settlement != capital && SettlementOps.CanFall(s.Settlement))
            .OrderByDescending(s => Find.WorldGrid.ApproxDistanceInTiles(capital.Tile, s.Settlement.Tile)).Take(6).ToList();
        var lost = towns[0];
        var active = c.activeSettlements.ToList();
        var unrest = active.ToDictionary(s => s, s => s.unrest);
        var saved = (c.lastRebellionTick, KnowHow.TestForceSplit, KnowHow.TestPendingSplits);
        var harmony = new Harmony("urekd.livingworld.test.rise");
        var rise = AccessTools.Method(typeof(Rebellion), "Rise");
        harmony.Patch(rise, prefix: new HarmonyMethod(typeof(AuditGChecks), nameof(ObserveRise)));
        try
        {
            c.lastRebellionTick = int.MinValue / 2;
            KnowHow.TestForceSplit = true;
            KnowHow.TestPendingSplits = new();
            fs.settlements.Clear();
            fs.settlements.Add(capital.GetComponent<CompSettlementLife>());
            fs.settlements.AddRange(towns.Take(4));
            KnowHow.TestAdvance(c, fs);
            SettlementOps.Capture(lost.Settlement, other);
            lost.prosperity = 0;
            Check(lost.Active && lost.Settlement.Faction == other && SettlementOps.CanFall(lost.Settlement) && Rebellion.CanRise(c), "G1 stale town not eligible");
            probing = true;
            picks.Clear();
            KnowHow.ProcessSplits(c);
            Check(picks.Count == 0, $"G1 five towns picked foreign={picks.Contains(lost.Settlement.ID)}");
            picks.Clear();
            var own = towns[1];
            own.originalFactionId = f.loadID;
            own.unrest = 1;
            c.activeSettlements.Clear();
            c.activeSettlements.Add(own);
            Rebellion.DailyStep(c, 1000);
            Check(picks.Count == 0, "G1 ordinary counted lost town");
            fs.settlements.Add(towns[4]);
            picks.Clear();
            Rebellion.DailyStep(c, 1000);
            Check(picks.SequenceEqual(new[] { own.Settlement.ID }), "G1 ordinary five control");
            picks.Clear();
            foreach (var town in towns) town.unrest = town == lost ? 1f : .95f;
            void Succession() => AccessTools.Method(typeof(Rulers), "TrySuccessionWar").Invoke(null, new object[] { c, fs, true });
            Succession();
            Check(picks.Count == 0, $"G1 succession picked lost={picks.Contains(lost.Settlement.ID)}");
            fs.settlements.Add(towns[5]);
            own.unrest = .99f;
            Succession();
            Check(picks.SequenceEqual(new[] { own.Settlement.ID }), $"G1 succession ranking picked [{string.Join(",", picks)}] expected {own.Settlement.ID}");
            picks.Clear();
            // The five eligible noncapitals contribute 2.0. The correct chance is .55,
            // versus .4071 with all seven cached towns in the denominator.
            lost.unrest = 0;
            foreach (var t in towns.Skip(1)) t.unrest = t == own ? .5f : .375f;
            const int seed = 4;
            Check(Rand.ValueSeeded(seed) is > .42f and < .54f, "G1 seed no longer distinguishes the denominators");
            using (Rand.Block(seed)) Succession();
            Check(picks.SequenceEqual(new[] { own.Settlement.ID }), "G1 succession denominator counted lost town");
            Log.Message($"[LivingWorld:test] G1 succession owned={own.Settlement.ID} lost={lost.Settlement.ID} seed={seed} roll={Rand.ValueSeeded(seed)}");
            fs.settlements.Remove(towns[5]);
            picks.Clear();
            KnowHow.TestPendingSplits = new() { f.loadID };
            KnowHow.ProcessSplits(c);
            Check(picks.Count == 1 && towns.Skip(1).Any(t => picks.Contains(t.Settlement.ID)), "G1 six did not pick own town");
            probing = false;
            int n = Find.FactionManager.AllFactionsListForReading.Count;
            Rebellion.Secede(c, lost, f, "stale");
            Check(Find.FactionManager.AllFactionsListForReading.Count == n && lost.Settlement.Faction == other, "G1 stale Secede registered rebels");
            KnowHow.TestPendingSplits = new() { f.loadID };
            KnowHow.ResetAll(c);
            Check(KnowHow.TestPendingSplits.Count == 0, "G2 reset kept queue");
            cases++;
        }
        finally
        {
            probing = false;
            harmony.Unpatch(rise, HarmonyPatchType.Prefix, harmony.Id);
            (c.lastRebellionTick, KnowHow.TestForceSplit, KnowHow.TestPendingSplits) = saved;
            foreach (var pair in unrest) pair.Key.unrest = pair.Value;
            c.RebuildIndexes(false);
        }
        Log.Message($"[LivingWorld:test] G1/G2 cases={cases}/2 failures={failures.Count}");
        Check(cases == 2, "G missing probes");
        return failures;
    }
}
