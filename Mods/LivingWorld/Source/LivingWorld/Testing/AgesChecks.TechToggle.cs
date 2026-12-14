using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "ages", faction tech toggle and reset: a frozen faction does not advance (daily step, captured town, colonist teaching; the
    /// controls prove each would have), and the reset puts every faction back at its kind's tech level without a famine wave.
    /// </summary>
    public static partial class AgesChecks
    {
        private const int FamineDays = 5;

        private static void RunTechToggle()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            bool setting = LivingWorldMod.Stored.factionsLearn;
            try
            {
                TechCase("frozen faction does not advance", () => FrozenCases(comp));
                TechCase("reset to the kind's tech level", () => ResetCases(comp));
            }
            finally
            {
                LivingWorldMod.Stored.factionsLearn = setting;
            }
        }

        private static void TechCase(string name, Action body)
        {
            int before = problems.Count;
            try
            {
                body();
            }
            catch (Exception e)
            {
                problems.Add($"tech toggle: {name}: {e.GetType().Name}: {e.Message}");
            }
            Log.Message($"[LivingWorld:test] ages tech toggle: {(problems.Count == before ? "PASS" : "FAIL")} {name}");
        }

        private static void TechExpect(bool ok, string what)
        {
            if (!ok) problems.Add("tech toggle: " + what);
        }

        private static List<FactionState> Learners(LivingWorldComponent comp) => comp.factionStates
            .Where(x => x.faction != null && FactionState.IsSimulated(x.faction) && x.settlements.Count > 0 && KnowHow.CanLearn(x)).ToList();

        private static void FrozenCases(LivingWorldComponent comp)
        {
            FactionState fs = Learners(comp).OrderBy(x => x.faction.def.techLevel).FirstOrDefault();
            Faction loser = fs == null ? null : comp.factionStates.Select(x => x.faction)
                .FirstOrDefault(f => f != null && f != fs.faction && KnowHow.Effective(f) > KnowHow.Effective(fs.faction));
            if (fs == null || loser == null)
            {
                TechExpect(false, "fixture: needs a faction that can learn and a more advanced one to take a town from");
                return;
            }
            var all = comp.factionStates.Select(x => (x, x.techBonus, x.techProgress)).ToList();
            List<int> splits = KnowHow.TestPendingSplits; // a control step may push another faction over 1.0: its chronicle entry and split are not this test's
            var towns = fs.settlements.Select(s => (s, s.prosperity, s.hunger)).ToList();
            try
            {
                foreach (CompSettlementLife s in fs.settlements)
                {
                    s.prosperity = 0.9f; // a full prosperity factor: the daily step has a gain to give
                    s.hunger = 0f;
                }
                // Controls, learning on: each route moves the progress.
                LivingWorldMod.Stored.factionsLearn = true;
                foreach (var (x, _, _) in all) x.techProgress = x == fs ? 0.5f : 0f; // only fs can advance in the control step
                KnowHow.DailyStep(comp, 1f);
                TechExpect(fs.techProgress > 0.5f, $"control: the daily step did not move {fs.faction.Name}'s progress with learning on");
                fs.techProgress = 0.5f;
                KnowHow.Notify_Captured(comp, fs.faction, loser);
                TechExpect(Mathf.Approximately(fs.techProgress, 0.7f), $"control: a captured town moved progress to {fs.techProgress} (0.7 expected)");
                fs.techProgress = 0.5f;
                TechExpect(KnowHow.Teachable(fs) && Mathf.Approximately(KnowHow.Teach(comp, fs, 0.1f), 0.1f) && Mathf.Approximately(fs.techProgress, 0.6f), "control: teaching did not move progress with learning on");

                // Frozen: nothing moves, for any faction.
                LivingWorldMod.Stored.factionsLearn = false;
                foreach (var (x, _, _) in all) x.techProgress = 0.5f;
                int bonuses = all.Sum(a => a.x.techBonus);
                KnowHow.DailyStep(comp, 1f);
                TechExpect(comp.factionStates.All(x => x.techProgress == 0.5f) && comp.factionStates.Sum(x => x.techBonus) == bonuses, "frozen: the daily step advanced a faction");
                KnowHow.Notify_Captured(comp, fs.faction, loser);
                TechExpect(fs.techProgress == 0.5f, $"frozen: a captured town moved progress to {fs.techProgress}");
                TechExpect(!KnowHow.Teachable(fs) && KnowHow.Teach(comp, fs, 0.6f) == 0f && fs.techProgress == 0.5f, "frozen: a colonist's teaching moved progress");
                TechExpect(fs.techBonus == all.First(a => a.x == fs).techBonus, "frozen: the learned ages changed");
                Log.Message($"[LivingWorld:test] ages tech toggle: frozen {fs.faction.Name} ({KnowHow.Effective(fs.faction)}) held at progress 0.5 through a day, a capture of {loser.Name}'s town and a teaching");
            }
            finally
            {
                KnowHow.TestPendingSplits = splits;
                foreach (var (x, bonus, progress) in all)
                {
                    bool changed = x.techBonus != bonus;
                    x.techBonus = bonus;
                    x.techProgress = progress;
                    if (changed) foreach (CompSettlementLife s in x.settlements) SettlementEconomy.RecomputeProfile(s);
                }
                foreach (var (s, prosperity, hunger) in towns)
                {
                    s.prosperity = prosperity;
                    s.hunger = hunger;
                }
            }
        }

        /// <summary>The case rewrites ages, town sizes and stores (and runs days of the town economy): the world is put back as it was.</summary>
        private static void ResetCases(LivingWorldComponent comp)
        {
            var factions = comp.factionStates.Select(x => (x, x.techBonus, x.techProgress)).ToList();
            var towns = comp.factionStates.SelectMany(x => x.settlements)
                .Select(s => (s, s.population, s.famineDays, s.hunger, s.prosperity, (float[])s.stock.Clone())).ToList();
            List<int> splits = KnowHow.TestPendingSplits;
            Log.Message($"[LivingWorld:test] ages tech toggle: world before the reset case: techBonus sum {factions.Sum(f => f.techBonus)}, town population sum {towns.Sum(t => t.population):0.###}");
            try
            {
                ResetCasesBody(comp);
            }
            finally
            {
                KnowHow.TestPendingSplits = splits;
                foreach (var (x, bonus, progress) in factions)
                {
                    x.techBonus = bonus;
                    x.techProgress = progress;
                }
                foreach (var (s, population, famineDays, hunger, prosperity, stock) in towns)
                {
                    s.population = population;
                    s.famineDays = famineDays;
                    s.hunger = hunger;
                    s.prosperity = prosperity;
                    s.stock = stock;
                    SettlementEconomy.RecomputeProfile(s);
                }
                Log.Message($"[LivingWorld:test] ages tech toggle: world after the reset case: techBonus sum {comp.factionStates.Sum(x => x.techBonus)}, town population sum {comp.factionStates.SelectMany(x => x.settlements).Sum(s => s.population):0.###}");
            }
        }

        private static void ResetCasesBody(LivingWorldComponent comp)
        {
            List<FactionState> learners = Learners(comp);
            if (learners.Count == 0)
            {
                TechExpect(false, "fixture: no faction that can learn");
                return;
            }
            // A bonus to reset: every faction that can learn advances once (a reset of nothing proves nothing); no old-ways split comes of it.
            foreach (FactionState x in learners)
            {
                KnowHow.TestAdvance(comp, x);
                x.techProgress = 0.4f;
            }
            int bonusFactions = comp.factionStates.Count(x => x.faction != null && KnowHow.Effective(x.faction) > x.faction.def.techLevel);
            TechExpect(learners.All(x => x.techBonus > 0), "fixture: the test advance gave no faction a bonus");
            // The towns of those factions sit at what they feed at the higher tech; the others are left as they are.
            var raised = new Dictionary<CompSettlementLife, (float capacity, float population)>();
            CommodityDef food = LWDefOf.LW_Food;
            foreach (CompSettlementLife s in comp.factionStates.Where(x => x.techBonus > 0).SelectMany(x => x.settlements).Where(s => s.initialized))
            {
                s.population = Mathf.Max(Tuning.T.minPopulation, s.populationCapacity * SettlementEconomy.FoodEquilibrium(s));
                // Give the raised population two days' food. A small or blighted town's old stores can run out even with a correct reset.
                s.stock[food.index] = 2f * s.DailyConsumption(food);
                s.famineDays = 0;
                s.hunger = 0f;
                raised[s] = (s.populationCapacity, s.population);
            }
            var untouched = comp.factionStates.Where(x => x.techBonus == 0).SelectMany(x => x.settlements).Where(s => s.initialized).ToDictionary(s => s, s => s.population);
            int factions = comp.factionStates.Count;
            // The reset works while frozen and leaves the setting alone.
            LivingWorldMod.Stored.factionsLearn = false;
            (int lowered, int shrunk) = KnowHow.ResetAll(comp);
            TechExpect(!LivingWorldMod.Stored.factionsLearn, "reset: flipped the learning setting");
            TechExpect(comp.factionStates.Count == factions, "reset: undid an old-ways split or a new people");
            TechExpect(lowered == bonusFactions, $"reset: reported {lowered} factions lowered, {bonusFactions} stood above their kind");
            foreach (FactionState x in comp.factionStates.Where(x => x.faction != null))
                TechExpect(x.techBonus == 0 && x.techProgress == 0f && KnowHow.Effective(x.faction) == x.faction.def.techLevel,
                    $"reset: {x.faction.Name} stands at {KnowHow.Effective(x.faction)}, its kind is {x.faction.def.techLevel} (bonus {x.techBonus}, progress {x.techProgress})");
            // Profiles recomputed: what the land carries fell with the tech.
            TechExpect(raised.All(r => r.Key.populationCapacity <= r.Value.capacity) && raised.Any(r => r.Key.populationCapacity < r.Value.capacity),
                "reset: no town's capacity fell, the profiles were not recomputed");
            // The economy guard: nobody above what the land carries, and the towns of factions that lost nothing are as they were.
            foreach (CompSettlementLife s in comp.factionStates.SelectMany(x => x.settlements).Where(s => s.initialized))
                TechExpect(s.population <= s.populationCapacity + 0.001f, $"reset: {s.Settlement.Label} has {s.population:0} people, its capacity is {s.populationCapacity:0}");
            TechExpect(untouched.All(u => u.Key.population == u.Value), "reset: a town of a faction that had no bonus changed size");
            foreach (CompSettlementLife s in raised.Keys)
            {
                float fed = Mathf.Max(Tuning.T.minPopulation, s.populationCapacity * SettlementEconomy.FoodEquilibrium(s));
                float expected = Mathf.Min(raised[s].population, fed);
                TechExpect(Mathf.Approximately(s.population, expected), $"reset: {s.Settlement.Label} has {s.population:0} people, expected {expected:0} at food equilibrium");
            }
            List<CompSettlementLife> brought = raised.Keys.Where(s => s.population < raised[s].population).ToList();
            TechExpect(brought.Count > 0 && brought.Count == shrunk, $"reset: {brought.Count} towns came down, {shrunk} reported (a fixture without a town above the new capacity proves no clamp)");
            // No famine wave: the clamped towns live on for days (the town economy alone, as the daily step runs it).
            var after = brought.ToDictionary(s => s, s => s.population);
            for (int day = 0; day < FamineDays; day++)
                foreach (CompSettlementLife s in brought)
                    SettlementEconomy.DailyStep(s, comp.StateFor(s.Settlement.Faction), 1f, atWar: false);
            foreach (CompSettlementLife s in brought)
                TechExpect(s.famineDays < 3 && s.population >= 0.9f * after[s],
                    $"reset: {s.Settlement.Label} fell from {after[s]:0} to {s.population:0} with {s.famineDays} famine days in {FamineDays} days");
            Log.Message($"[LivingWorld:test] ages tech toggle: reset {lowered} factions to their kind's level, {shrunk} of {raised.Count} towns brought down ({brought.Sum(s => raised[s].population - after[s]):0} people), "
                + $"{brought.Count(s => s.famineDays > 0)} towns in famine after {FamineDays} days");
        }
    }
}
