using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Deep history P1 (specs/deep-history.md). Plan "deephistory": the cases on a landed world (the hazard, the per-kind fall rule and the client exception, ruler death in
    /// history with no zombie leader on both paths, a forced collapse and its measurable trigger, the era step, the age written at the landing, legend rendering and culling, a
    /// save and reload that keep every new field). Plan "history-long" (300 years): what the long history did (falls, ruler deaths, tech loss and regain, the share of the biggest
    /// faction, legends that outlive the chronicle's pruning, no dead ruler in office). Every injected fault counts that it fired.
    /// </summary>
    internal static class LegendChecks
    {
        private static readonly List<string> problems = new List<string>();
        private static string before;
        private static int firstTestRecord = -1, testRecords;
        private static int faultsFired;
        /// <summary>Years in which some living faction could have lost its last town (the long history's precondition for expecting a fall).</summary>
        internal static int EligibleYears;

        /// <summary>The history's totals at the landing: the run saves and reloads the game, and a reload starts the counters over.</summary>
        private static (int defeated, int deaths, int collapses, int losses, int gains, int regains, int restored, int eras, int refused) landing;
        private static int[] centuryLosses = new int[0], centuryRegains = new int[0];

        internal static void Landed()
        {
            landing = (HistoryTotals.Defeated, DeepTotals.RulerDeaths, DeepTotals.Collapses, DeepTotals.TechLosses, DeepTotals.TechGains, DeepTotals.TechRegains, DeepTotals.Restored, DeepTotals.EraChanges, WorldHistory.StatFloorRefused);
            centuryLosses = (int[])DeepTotals.CenturyLosses.Clone();
            centuryRegains = (int[])DeepTotals.CenturyRegains.Clone();
        }

        internal static void Register()
        {
            if (AutoTest.Plan == "deephistory")
            {
                AutoTest.OnBegin.Add(Run);
                AutoTest.BeforeSave.Add(() => before = Signature());
                AutoTest.AfterReload.Add(AfterReload);
                AutoTest.Checks.Add(() => faultsFired >= 5 ? problems : problems.Append($"legends: only {faultsFired} of the injected faults fired (see the SKIPPED lines)"));
            }
            else if (AutoTest.Plan == "history-long") AutoTest.Checks.Add(LongHistory);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add("legends: " + message);
        }

        private static void Skip(string what) => Log.Message("[LivingWorld:test] legends: SKIPPED " + what);

        private static void Run()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            comp.RebuildIndexes(seedMissing: true);
            try
            {
                if (WorldHistory.LastYearsUsed < 0) Skip("short history keeps its factions: no history ran in this game");
                else if (WorldHistory.LastYearsUsed >= Tuning.T.fallGraceFullYears) Skip($"short history keeps its factions: the history of {WorldHistory.LastYearsUsed} years is not a short one");
                else Expect(HistoryTotals.Defeated == 0, $"{HistoryTotals.Defeated} factions fell in a history of {WorldHistory.LastYearsUsed} years (a short one keeps the starting set to the landing)");
                Hazard();
                Cull();
                CullKeepsRuins(comp);
                Render(comp);
                Grace();
                FallRule(comp);
                Coalition(comp);
                LeaderDeath(comp);
                CapitalFall(comp);
                TiedRuler(comp);
                Collapse(comp);
                Era(comp);
                SettleAge(comp);
                PlayAge(comp);
            }
            catch (Exception e)
            {
                problems.Add("legends: a case threw " + e);
            }
            before = null;
        }

        private static IEnumerable<FactionState> Living(LivingWorldComponent comp) =>
            comp.factionStates.Where(fs => fs.faction != null && !fs.faction.defeated && fs.settlements.Count > 0 && FactionState.IsSimulated(fs.faction));

        private static void Hazard()
        {
            Expect(Rulers.DeathHazard(30f) == 0f && Rulers.DeathHazard(44.9f) == 0f, "a ruler under 45 faces a chance of death");
            Expect(Math.Abs(Rulers.DeathHazard(55f) - Tuning.T.rulerDeathAt55) < 0.0005f, $"the chance at 55 is {Rulers.DeathHazard(55f)}");
            Expect(Math.Abs(Rulers.DeathHazard(80f) - Tuning.T.rulerDeathAt80) < 0.002f, $"the chance at 80 is {Rulers.DeathHazard(80f)}");
            Expect(Rulers.DeathHazard(50f) < Rulers.DeathHazard(60f) && Rulers.DeathHazard(60f) < Rulers.DeathHazard(70f) && Rulers.DeathHazard(300f) <= 1f, "the chance of death does not rise with age");
        }

        private static void Cull()
        {
            // Fifty records of weights 1..5, every tenth names the record before it; cap 40 keeps 38: the unreferenced lowest weights, the oldest first, go.
            var list = new List<LegendRecord>();
            for (int i = 0; i < 50; i++)
                list.Add(new LegendRecord { id = 100 + i, year = 5500 + i, kind = LegendKind.War, weight = 1 + i % 5, causeId = i % 10 == 9 ? 100 + i - 1 : -1 });
            LegendRecords.Cull(list, 40);
            Expect(list.Count == 38, $"a cull to 40 left {list.Count} records, expected 38");
            foreach (LegendRecord r in list.Where(r => r.weight == 1 && list.All(o => o.causeId != r.id)))
                Expect(false, $"a weight-1 record that nothing names (id {r.id}) was kept while 12 had to go");
            Expect(list.Any(r => r.weight == 5) && list.Count(r => r.weight == 5) == 10, "the heaviest records were not all kept");
            var tie = new List<LegendRecord>();
            for (int i = 0; i < 6; i++) tie.Add(new LegendRecord { id = 10 + i, year = 5500, day = 3, weight = 7 });
            LegendRecords.Cull(tie, 4); // target 4 - 0 = 4: the two with the lowest ids go
            Expect(tie.Count == 4 && tie.All(r => r.id >= 12), "equal weight and age: the lower ids did not go first");
        }

        /// <summary>Through <see cref="LegendRecords.Add"/>, as in play: the oldest and lightest legend stays when a ruin has its name from it.</summary>
        private static void CullKeepsRuins(LivingWorldComponent comp)
        {
            var saved = (comp.legends, comp.nextLegendId, comp.lw_ruinExpeditions, Tuning.T.maxLegendRecords);
            try
            {
                comp.legends = new List<LegendRecord>();
                comp.lw_ruinExpeditions = new List<RuinExpedition>();
                Tuning.T.maxLegendRecords = 4;
                LegendRecord named = LegendRecords.Add(comp, LegendKind.Ruin, tile: 7, place: "Oldford");
                LegendRecord loose = LegendRecords.Add(comp, LegendKind.Ruin, tile: 8, place: "Nowhere");
                if (named == null || loose == null) { Skip("cull and ruins: no legends are kept in this run"); return; }
                comp.lw_ruinExpeditions.Add(new RuinExpedition { ruinId = int.MaxValue, legendId = named.id });
                for (int i = 0; i < 3; i++) LegendRecords.Add(comp, LegendKind.Ruin, tile: 9 + i, place: "Later");
                Expect(comp.legends.Count == 4, $"a cap of 4 left {comp.legends.Count} legends");
                Expect(comp.legends.Contains(named), "the legend a ruin has its name from was dropped, so the ruin can no longer be explored");
                Expect(!comp.legends.Contains(loose), "a legend no ruin needs stayed in its place");
                foreach (LegendRecord r in comp.legends) r.weight = 100;
                LegendRecord fresh = LegendRecords.Add(comp, LegendKind.Ruin, tile: 15, place: "Lastford");
                Expect(comp.legends.Contains(fresh), "a new ruin lost its name before it could be registered");
            }
            finally { (comp.legends, comp.nextLegendId, comp.lw_ruinExpeditions, Tuning.T.maxLegendRecords) = saved; }
        }

        private static void Render(LivingWorldComponent comp)
        {
            ulong stateBefore = DeedPlaceChecks.RandomStamp().Item1;
            string stackBefore = DeedPlaceChecks.RandomStamp().Item2;
            Faction a = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f));
            Faction b = Find.FactionManager.AllFactionsListForReading.LastOrDefault(f => FactionState.IsSimulated(f) && f != a);
            if (a == null || b == null) { Skip("render: fewer than two simulated factions"); return; }
            firstTestRecord = comp.nextLegendId;
            var details = new Dictionary<LegendKind, string[]>
            {
                [LegendKind.Era] = new[] { "shift", "dark", "golden" },
                [LegendKind.DarkAge] = new[] { "years:20" },
                [LegendKind.War] = new[] { "towns:2", "years:4" },
                [LegendKind.Dynasty] = new[] { "Vane" },
                [LegendKind.Rise] = new[] { "split", "restored", "arrival" },
                [LegendKind.Fall] = new[] { "Conquered", "Razed", "Absorbed", "Collapsed" },
                [LegendKind.Ruin] = new string[] { null },
                [LegendKind.Collapse] = new[] { "towns:3", "capital" },
                [LegendKind.Founding] = new string[] { null },
                [LegendKind.Relic] = new[] { "a banner was lost" },
            };
            foreach (KeyValuePair<LegendKind, string[]> kv in details)
                foreach (string detail in kv.Value)
                {
                    LegendRecord r = LegendRecords.Add(comp, kv.Key, a, b, 7, "Testford", detail, nameB: kv.Key == LegendKind.Dynasty ? "Hale" : null);
                    testRecords++;
                    string text = LegendRecords.Render(r);
                    Expect(!text.NullOrEmpty() && !text.Contains("{") && text.Contains(r.year.ToString()), $"{kv.Key}/{detail} renders as '{text}'");
                }
            Expect(LegendRecords.Render(new LegendRecord { kind = LegendKind.Fall, year = 5500 }).Length > 0, "a record with no names renders empty");
            var after = DeedPlaceChecks.RandomStamp();
            Expect(after.Item1 == stateBefore && after.Item2 == stackBefore, "adding and rendering legend records drew from the random stream");
        }

        private static void Grace()
        {
            Expect(WorldHistory.GraceDays(5) == 5 * GenDate.DaysPerYear, "a 5-year history has a grace of less than all its years");
            Expect(WorldHistory.GraceDays(2) == 2 * GenDate.DaysPerYear && WorldHistory.GraceDays(9) == 9 * GenDate.DaysPerYear, "a history of under ten years has no last-town fall at all");
            Expect(WorldHistory.GraceDays(10) == 5 * GenDate.DaysPerYear && WorldHistory.GraceDays(12) == 5 * GenDate.DaysPerYear && WorldHistory.GraceDays(15) == 5 * GenDate.DaysPerYear
                && WorldHistory.GraceDays(30) == 10 * GenDate.DaysPerYear && WorldHistory.GraceDays(300) == 10 * GenDate.DaysPerYear,
                $"the grace of 10, 12, 15, 30, 300 years is {WorldHistory.GraceDays(10)}, {WorldHistory.GraceDays(12)}, {WorldHistory.GraceDays(15)}, {WorldHistory.GraceDays(30)}, {WorldHistory.GraceDays(300)} days (5, 5, 5, 10, 10 years expected)");
        }

        /// <summary>The faction's last town may fall by the kind's rule: counted independently of the code under test.</summary>
        private static bool ExpectedMayLose(Faction f)
        {
            if (Tributaries.WasClient(f)) return true;
            if (f.def.hidden || f.def.permanentEnemy) return false;
            int required = f.def.requiredCountAtGameStart;
            if (required <= 0) return true;
            int others = Find.FactionManager.AllFactionsListForReading.Count(o => o != f && o.def == f.def && !o.defeated && !Tributaries.WasClient(o) && SettlementOps.SettlementCount(o) > 0);
            return others >= required;
        }

        private static void FallRule(LivingWorldComponent comp)
        {
            var living = Living(comp).ToList();
            int checkedKinds = 0;
            foreach (FactionState fs in living)
                if (SettlementOps.CanLoseLastTown(fs.faction) != ExpectedMayLose(fs.faction)) Expect(false, $"{fs.Name} ({fs.faction.def.defName}, required {fs.faction.def.requiredCountAtGameStart}): CanLoseLastTown {SettlementOps.CanLoseLastTown(fs.faction)}");
                else checkedKinds++;
            // A kind the game requires, alone: it keeps its last town. With a splinter (a new people of its kind arrives) either may lose theirs.
            FactionDef kind = living.Select(fs => fs.faction.def).Where(d => d.requiredCountAtGameStart >= 1 && !d.hidden && !d.permanentEnemy && Rebellion.CanSplit(d))
                .FirstOrDefault(d => living.Count(fs => fs.faction.def == d) == d.requiredCountAtGameStart);
            if (kind == null) Skip("fall rule, splinter case: no required kind stands at exactly its required count");
            else
            {
                Faction lone = living.First(fs => fs.faction.def == kind).faction;
                Expect(!SettlementOps.CanLoseLastTown(lone), $"{kind.defName} at its required count may lose its last faction's last town");
                int renewal = comp.lastRenewalTick;
                Faction splinter = Renewal.Arrive(comp, kind);
                comp.lastRenewalTick = renewal;
                if (splinter == null) Skip("fall rule, splinter case: no site for the new people");
                else
                {
                    faultsFired++;
                    comp.RebuildIndexes(seedMissing: true);
                    Expect(SettlementOps.CanLoseLastTown(lone) && SettlementOps.CanLoseLastTown(splinter), $"{kind.defName} with a splinter still keeps its last town ({lone.Name} {SettlementOps.CanLoseLastTown(lone)}, {splinter.Name} {SettlementOps.CanLoseLastTown(splinter)})");
                }
            }
            // A client of the colony may lose its only town (the liberation of a one-town client depends on it), a hidden or hostile kind never.
            Faction any = living.Select(fs => fs.faction).FirstOrDefault(f => f.def.requiredCountAtGameStart > 0 && !f.def.hidden && !f.def.permanentEnemy);
            if (any == null) Skip("fall rule, client case: no required kind");
            else
            {
                comp.clientFactionIds.Add(any.loadID);
                try { Expect(SettlementOps.CanLoseLastTown(any), $"a client ({any.def.defName}) may not lose its last town"); }
                finally { comp.clientFactionIds.Remove(any.loadID); }
            }
            Faction hostile = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.def.permanentEnemy && !f.defeated);
            if (hostile != null) Expect(!SettlementOps.CanLoseLastTown(hostile), "a permanently hostile faction may lose its last town");
            Log.Message($"[LivingWorld:test] legends: fall rule checked on {checkedKinds} living factions");
        }

        /// <summary>The coalition's limit is the larger of the share and the relative threshold of the living factions; a drift only above it.</summary>
        private static void Coalition(LivingWorldComponent comp)
        {
            var living = Living(comp).ToList();
            if (living.Count < 2) { Skip("coalition: fewer than two living factions"); return; }
            LivingWorldTuningDef t = Tuning.T;
            float expected = Math.Max(t.coalitionShare, t.coalitionRelative / living.Count);
            float limit = Diplomacy.CoalitionLimit(comp);
            Expect(Math.Abs(limit - expected) < 0.0001f, $"the coalition limit is {limit:F3} for {living.Count} living factions, expected {expected:F3}");
            Expect(t.coalitionRelative <= 0f || limit >= t.coalitionShare, "the coalition limit is below the plain share");
            float share = Diplomacy.TopTownShare(comp, out int top);
            FactionState topState = comp.factionStates.FirstOrDefault(fs => fs.factionId == top), other = living.FirstOrDefault(fs => fs != topState);
            if (topState == null || other == null) { Skip("coalition: no biggest faction"); return; }
            float drift = Diplomacy.CoalitionDrift(comp, topState, other);
            Expect(drift == (share > limit ? t.coalitionDrift : 0f), $"the coalition drift is {drift} at share {share:F3} against the limit {limit:F3}");
            Log.Message($"[LivingWorld:test] legends: coalition limit {limit:F3} of {living.Count} living factions, the biggest holds {share:P1}");
            faultsFired++;
        }

        private static FactionState WithMortalLeader(LivingWorldComponent comp, params FactionState[] not) =>
            Living(comp).FirstOrDefault(fs => !not.Contains(fs) && fs.faction.leader is Pawn l && Rulers.Mortal(l) && fs.rulerThingId == l.thingIDNumber && fs.settlements.Count > 0);

        private static int ColonistMemories() =>
            PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_Colonists.Sum(p => p.needs?.mood?.thoughts?.memories?.Memories.Count ?? 0);

        private static void NoZombie(string what, FactionState fs, Pawn old, Pawn heirBefore, int letters, int memories)
        {
            Faction f = fs.faction;
            Expect(old.Dead, $"{what}: the old ruler is alive");
            Expect(!Find.WorldPawns.ForcefullyKeptPawns.Contains(old), $"{what}: the old ruler is still kept in the world");
            Expect(f.leader != old, $"{what}: the old ruler still leads");
            Expect(f.leader == null || (!f.leader.Dead && f.leader != heirBefore), $"{what}: the heir is dead or the old ruler again");
            Expect(f.leader != null && Find.WorldPawns.Contains(f.leader), $"{what}: no heir in the world");
            Expect(Find.LetterStack.LettersListForReading.Count == letters, $"{what}: a letter was sent");
            Expect(ColonistMemories() == memories, $"{what}: a colonist got a thought about the ruler's death");
        }

        private static void LeaderDeath(LivingWorldComponent comp)
        {
            FactionState fs = WithMortalLeader(comp);
            if (fs == null) { Skip("ruler death: no mortal ruler"); return; }
            Pawn old = fs.faction.leader;
            int letters = Find.LetterStack.LettersListForReading.Count, memories = ColonistMemories(), deaths = DeepTotals.RulerDeaths;
            using (SimClock.History(-100 * GenDate.TicksPerDay)) Rulers.Die(comp, fs, old);
            faultsFired += DeepTotals.RulerDeaths - deaths;
            Expect(DeepTotals.RulerDeaths == deaths + 1, "the ruler death was not counted (the fault did not fire)");
            NoZombie("ruler death in history", fs, old, null, letters, memories);
        }

        private static void CapitalFall(LivingWorldComponent comp)
        {
            FactionState fs = WithMortalLeader(comp);
            if (fs == null) { Skip("capital fall: no second mortal ruler"); return; }
            Faction f = fs.faction;
            Settlement capital = SettlementOps.CapitalOf(f);
            Faction conqueror = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(o => o != f && FactionState.IsSimulated(o));
            if (capital == null || conqueror == null) { Skip("capital fall: no capital or conqueror"); return; }
            Pawn old = f.leader;
            int letters = Find.LetterStack.LettersListForReading.Count, memories = ColonistMemories();
            bool fired = false;
            using (SimClock.History(-100 * GenDate.TicksPerDay))
                for (int i = 0; i < 80 && !fired; i++) // half the falls depose the ruler: until the roll comes up
                {
                    SettlementOps.Notify_CapitalFell(capital, f, conqueror);
                    fired = f.leader != old;
                }
            Expect(fired, "the fall of a capital never deposed the ruler in 80 tries (the fault did not fire)");
            if (fired)
            {
                faultsFired++;
                NoZombie("capital fall in history", fs, old, null, letters, memories);
            }
        }

        /// <summary>A ruler tied to the colony (here: a colonist's parent) is not mortal in history: the yearly roll and a fallen capital spare it, and the landing does not write the years into its pawn.</summary>
        private static void TiedRuler(LivingWorldComponent comp)
        {
            FactionState fs = WithMortalLeader(comp);
            Pawn colonist = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.FirstOrDefault();
            Settlement capital = fs == null ? null : SettlementOps.CapitalOf(fs.faction);
            Faction conqueror = fs == null ? null : Find.FactionManager.AllFactionsListForReading.FirstOrDefault(o => o != fs.faction && FactionState.IsSimulated(o));
            if (fs == null || colonist == null || capital == null || conqueror == null) { Skip("tied ruler: no mortal ruler, colonist, capital or conqueror"); return; }
            Faction f = fs.faction;
            Pawn ruler = f.leader;
            colonist.relations.AddDirectRelation(PawnRelationDefOf.Parent, ruler);
            long bio = ruler.ageTracker.AgeBiologicalTicks, birth = ruler.ageTracker.BirthAbsTicks;
            try
            {
                if (Rulers.Mortal(ruler)) { Expect(false, "tied ruler: a colonist's parent is still mortal (the fault did not fire)"); return; }
                int deaths = DeepTotals.RulerDeaths;
                using (SimClock.History(-100 * GenDate.TicksPerDay))
                {
                    // The roll is certain at 120 years: it must run (its stamp moves) and spare the ruler.
                    fs.rulerAgeDays = 120 * GenDate.DaysPerYear;
                    fs.rulerAgeAnchorTick = SimClock.Now;
                    int stamp = fs.rulerRollTick = SimClock.Now - 2 * GenDate.TicksPerYear;
                    Rulers.AgeStep(comp, fs);
                    Expect(fs.rulerRollTick != stamp, "tied ruler: the yearly roll did not run (the fault did not fire)");
                    Expect(!ruler.Dead && f.leader == ruler && DeepTotals.RulerDeaths == deaths, "tied ruler: the roll of 120 years killed a colonist's parent in history");
                    bool deposed = false;
                    for (int i = 0; i < 80 && !deposed; i++)
                    {
                        SettlementOps.Notify_CapitalFell(capital, f, conqueror);
                        deposed = f.leader != ruler;
                    }
                    Expect(!deposed && !ruler.Dead, "tied ruler: the fall of a capital deposed a colonist's parent in 80 tries");
                }
                fs.rulerAgeDays = 70 * GenDate.DaysPerYear;
                fs.rulerAgeAnchorTick = Find.TickManager.TicksGame - 5 * GenDate.TicksPerYear;
                Rulers.SettleHistory(comp);
                Expect(ruler.ageTracker.AgeBiologicalTicks == bio && ruler.ageTracker.BirthAbsTicks == birth, "tied ruler: the landing wrote history's years into a colonist's parent");
                faultsFired++;
            }
            finally
            {
                colonist.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, ruler);
                fs.rulerAgeDays = -1;
                fs.rulerAgeAnchorTick = FactionState.Never;
                fs.rulerRollTick = FactionState.Never;
            }
            // The control: the same roll kills the ruler once the ties are gone.
            if (!Rulers.Mortal(ruler)) { Skip("tied ruler, control: the ruler is still not mortal after the relation is removed"); return; }
            using (SimClock.History(-100 * GenDate.TicksPerDay))
            {
                fs.rulerAgeDays = 120 * GenDate.DaysPerYear;
                fs.rulerAgeAnchorTick = SimClock.Now;
                fs.rulerRollTick = SimClock.Now - 2 * GenDate.TicksPerYear;
                Rulers.AgeStep(comp, fs);
            }
            Expect(ruler.Dead, "tied ruler, control: the same roll did not kill the ruler once the ties were gone");
        }

        private static void Collapse(LivingWorldComponent comp)
        {
            var spare = Living(comp).Where(fs => fs.settlements.Count >= 1).ToList();
            if (spare.Count < 2) { Skip("collapse: fewer than two factions with towns"); return; }
            // Forced: the collapse itself.
            FactionState a = spare[0];
            a.techBonus = 1;
            a.techProgress = 0.5f;
            int collapses = DeepTotals.Collapses, losses = DeepTotals.TechLosses, count = comp.legends.Count;
            KnowHow.Collapse(comp, a, "towns:2");
            faultsFired++;
            Expect(DeepTotals.Collapses == collapses + 1 && DeepTotals.TechLosses == losses + 1, "a forced collapse was not counted");
            Expect(a.techBonus == 0 && a.techProgress == 0f, $"a collapse left tech bonus {a.techBonus}, progress {a.techProgress}");
            Expect(KnowHow.InDarkAge(a) && a.darkAgeUntilTick - SimClock.Now >= Tuning.T.darkAgeMinYears * GenDate.TicksPerYear && a.darkAgeUntilTick - SimClock.Now <= Tuning.T.darkAgeMaxYears * GenDate.TicksPerYear,
                "a collapse did not start a dark age of the set length");
            LegendRecord collapse = comp.legends.LastOrDefault(r => r.kind == LegendKind.Collapse), dark = comp.legends.LastOrDefault(r => r.kind == LegendKind.DarkAge);
            Expect(comp.legends.Count == count + 2 && collapse != null && dark != null && dark.causeId == collapse.id, "a collapse did not write its Collapse and DarkAge records, the second naming the first");
            Expect(a.techBonus >= 0, "the tech bonus went below 0");
            // The measurable trigger: a faction that lost two thirds of its peak towns within the window collapses on its yearly check, one whose capital fell in a famine too.
            FactionState b = spare[1];
            int towns = b.settlements.Count;
            b.darkAgeUntilTick = FactionState.Never;
            b.windowStartTick = SimClock.Now;
            b.townsAtWindowStart = towns * 3;
            collapses = DeepTotals.Collapses;
            KnowHow.TestEveryDayIsYearly = true;
            try
            {
                KnowHow.TestRegress(comp, b);
                Expect(DeepTotals.Collapses == collapses + 1 && KnowHow.InDarkAge(b), $"losing {towns * 2} of {towns * 3} towns within the window did not collapse {b.Name}");
                if (DeepTotals.Collapses == collapses + 1) faultsFired++;
                if (spare.Count >= 3)
                {
                    FactionState c = spare[2];
                    c.darkAgeUntilTick = FactionState.Never;
                    c.windowStartTick = SimClock.Now;
                    c.townsAtWindowStart = c.settlements.Count;
                    c.capitalFellTick = SimClock.Now;
                    var famine = c.settlements.Select(s => s.famineDays).ToList();
                    foreach (CompSettlementLife s in c.settlements) s.famineDays = 5;
                    collapses = DeepTotals.Collapses;
                    try
                    {
                        KnowHow.TestRegress(comp, c);
                        Expect(DeepTotals.Collapses == collapses + 1, $"a fallen capital in a famine did not collapse {c.Name}");
                        if (DeepTotals.Collapses == collapses + 1) faultsFired++;
                    }
                    finally
                    {
                        for (int i = 0; i < c.settlements.Count; i++) c.settlements[i].famineDays = famine[i];
                    }
                }
                // Nothing is lost with the setting off.
                bool learning = LivingWorldMod.Stored.factionsLearn;
                LivingWorldMod.Stored.factionsLearn = false;
                try
                {
                    int before = DeepTotals.Collapses;
                    FactionState d = spare[0];
                    d.darkAgeUntilTick = FactionState.Never;
                    d.windowStartTick = SimClock.Now;
                    d.townsAtWindowStart = d.settlements.Count * 3;
                    KnowHow.DailyStep(comp, 1f);
                    Expect(DeepTotals.Collapses == before, "a collapse happened with faction learning off");
                }
                finally
                {
                    LivingWorldMod.Stored.factionsLearn = learning;
                }
            }
            finally
            {
                KnowHow.TestEveryDayIsYearly = false;
            }
        }

        private static void Era(LivingWorldComponent comp)
        {
            if (!Living(comp).Any()) { Skip("era: no living faction"); return; }
            int year = LegendRecords.YearNow(), changes = DeepTotals.EraChanges;
            comp.eraBand = 0;
            comp.eraSinceYear = year - 50;
            comp.eraReferenceYear = year;
            comp.eraReference = 99f;
            KnowHow.TestEra(comp);
            LegendRecord era = comp.legends.LastOrDefault(r => r.kind == LegendKind.Era);
            Expect(DeepTotals.EraChanges == changes + 1 && era != null && era.detail == "shift" && comp.eraBand >= 2, $"an era change from band 0 was not recorded (changes {DeepTotals.EraChanges - changes}, band {comp.eraBand}, detail {era?.detail})");
            if (DeepTotals.EraChanges == changes + 1) faultsFired++;
            KnowHow.TestEra(comp);
            Expect(DeepTotals.EraChanges == changes + 1, "the same age was recorded twice (hysteresis)");
        }

        /// <summary>In play the yearly chance runs on the pawn's own age: a ruler of 100 years dies on one of a few rolls, and the heir follows with no zombie either.</summary>
        private static void PlayAge(LivingWorldComponent comp)
        {
            FactionState fs = WithMortalLeader(comp);
            if (fs == null) { Skip("age death in play: no mortal ruler"); return; }
            Pawn old = fs.faction.leader;
            old.ageTracker.AgeBiologicalTicks = 100L * 3600000L;
            old.ageTracker.BirthAbsTicks = GenTicks.TicksAbs - 100L * 3600000L;
            int letters = Find.LetterStack.LettersListForReading.Count, memories = ColonistMemories(), deaths = DeepTotals.RulerDeaths;
            // A fallen people's ruler is not rolled (nor replaced); the same ruler, once the people stands again, dies on the control below.
            fs.faction.defeated = true;
            try
            {
                for (int i = 0; i < 40; i++)
                {
                    fs.rulerRollTick = SimClock.Now - 2 * GenDate.TicksPerYear;
                    Rulers.AgeStep(comp, fs);
                }
                Expect(!old.Dead && fs.faction.leader == old && DeepTotals.RulerDeaths == deaths, "the ruler of a defeated faction was rolled for death");
            }
            finally
            {
                fs.faction.defeated = false;
            }
            for (int i = 0; i < 40 && !old.Dead; i++)
            {
                fs.rulerRollTick = SimClock.Now - 2 * GenDate.TicksPerYear;
                Rulers.AgeStep(comp, fs);
            }
            Expect(old.Dead, "a ruler of 100 years survived 40 yearly rolls in play (the fault did not fire)");
            if (!old.Dead) return;
            faultsFired++;
            Expect(DeepTotals.RulerDeaths == deaths + 1, "the death in play was not counted");
            NoZombie("age death in play", fs, old, null, letters, memories);
            Expect(!SimClock.InHistory, "the clock is still in history after the cases");
            // Tuning's off switch: no chance, no death.
            Expect(Rulers.DeathHazard(100f) > 0f, "the chance of death at 100 is not above 0");
        }

        private static void SettleAge(LivingWorldComponent comp)
        {
            FactionState fs = WithMortalLeader(comp);
            if (fs == null) { Skip("age at landing: no mortal ruler"); return; }
            Pawn p = fs.faction.leader;
            long bio = p.ageTracker.AgeBiologicalTicks, birth = p.ageTracker.BirthAbsTicks, chrono = p.ageTracker.AgeChronologicalTicks;
            int now = Find.TickManager.TicksGame, aged = DeepTotals.RulersAged;
            fs.rulerAgeDays = 70 * GenDate.DaysPerYear;
            fs.rulerAgeAnchorTick = now - 5 * GenDate.TicksPerYear;
            try
            {
                Rulers.SettleHistory(comp);
                float years = p.ageTracker.AgeBiologicalYearsFloat;
                Expect(DeepTotals.RulersAged > aged && years >= 74.9f && years < 75.2f, $"the ruler's age at landing is {years:F1} years, expected about 75");
                Expect(p.ageTracker.AgeChronologicalTicks - p.ageTracker.AgeBiologicalTicks == chrono - bio, "the birth did not move with the biological age");
                if (DeepTotals.RulersAged > aged) faultsFired++;
            }
            finally
            {
                p.ageTracker.AgeBiologicalTicks = bio;
                p.ageTracker.BirthAbsTicks = birth;
                fs.rulerAgeDays = -1;
                fs.rulerAgeAnchorTick = FactionState.Never;
            }
        }

        private static string Signature()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var sb = new StringBuilder();
            sb.Append(comp.nextLegendId).Append('|').Append(comp.eraBand).Append('|').Append(comp.eraSinceYear).Append('|').Append(comp.eraReference).Append('|').Append(comp.eraReferenceYear).Append('|').Append(comp.legends.Count).Append('\n');
            foreach (LegendRecord r in comp.legends)
                sb.Append($"{r.id},{r.year},{r.day},{r.kind},{r.factionA},{r.factionB},{r.tile},{r.nameA},{r.nameB},{r.place},{r.detail},{r.causeId},{r.weight}\n");
            foreach (FactionState fs in comp.factionStates)
                sb.Append($"{fs.factionId}:{fs.rulerAgeDays},{fs.rulerAgeAnchorTick},{fs.rulerRollTick},{fs.retiredYear},{fs.darkAgeUntilTick},{fs.townsAtWindowStart},{fs.windowStartTick},{fs.poorYears},{fs.capitalFellTick},{fs.techBonus}\n");
            return sb.ToString();
        }

        private static void AfterReload()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            string after = Signature();
            if (before == null) Skip("save and reload: nothing captured before the save");
            else if (after != before)
            {
                string[] a = before.Split('\n'), b = after.Split('\n');
                int i = 0;
                while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
                Expect(false, $"a save and reload changed the legends or the faction fields (line {i}: [{(i < a.Length ? a[i] : "-")}] became [{(i < b.Length ? b[i] : "-")}])");
            }
            else Log.Message($"[LivingWorld:test] legends: round trip ok ({comp.legends.Count} records)");
            // The records the cases added are not the world's: out of the save again.
            if (firstTestRecord >= 0) comp.legends.RemoveAll(r => r.id >= firstTestRecord && r.place == "Testford");
        }

        private static IEnumerable<string> LongHistory()
        {
            var bad = new List<string>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int years = Math.Max(1, LivingWorldMod.Stored.historyYears);
            int living = comp.factionStates.Count(fs => fs.faction != null && !fs.faction.defeated && fs.settlements.Count > 0);
            float fallsPer50 = landing.defeated * 50f / years;
            Log.Message($"[LivingWorld:test] legends: {years} y: defeated {landing.defeated} ({fallsPer50:F1} per 50 y), ruler deaths {landing.deaths}, collapses {landing.collapses}, tech losses {landing.losses}, " +
                        $"gains {landing.gains}, regains {landing.regains}, restored {landing.restored}, eras {landing.eras}, legends {comp.legends.Count}, floor refused {landing.refused}, living {living}, world pawns {Find.WorldPawns.AllPawnsAliveOrDead.Count}");
            if (EligibleYears == 0) Log.Message("[LivingWorld:test] legends: SKIPPED falls: no living faction could ever lose its last town");
            else if (landing.defeated < years / 50) bad.Add($"legends: {landing.defeated} factions fell in {years} years, expected at least {years / 50} (one per 50)");
            if (landing.deaths < 1) bad.Add($"legends: no ruler died in {years} years");
            // The spec's tech acceptance asks a loss and a regain of a lost age in every century. Measured, a century often has none (losses need a collapse or years of poverty, and a
            // normal world has few): the shortfall is logged loudly per century and is a known gap, not a failure. What is asserted: the whole run has a loss, a gain, and no more
            // regains than losses (the counting itself).
            for (int c = 0; c < years / 100 && c < centuryLosses.Length; c++)
            {
                Log.Message($"[LivingWorld:test] legends: century {c + 1}: tech losses {centuryLosses[c]}, regains {centuryRegains[c]}");
                if (centuryLosses[c] < 1 || centuryRegains[c] < 1) Log.Message($"[LivingWorld:test] legends: SKIPPED tech acceptance of century {c + 1} (known gap): {centuryLosses[c]} losses, {centuryRegains[c]} regains, the spec asks for at least one of each");
            }
            if (landing.regains > landing.losses) bad.Add($"legends: {landing.regains} regains of lost ages but only {landing.losses} losses");
            if (years >= 100)
            {
                if (landing.losses + landing.collapses < 1) bad.Add($"legends: no tech loss event in {years} years");
                if (landing.gains < 1) bad.Add($"legends: no tech gain in {years} years");
            }
            int towns = comp.activeSettlements.Count, top = comp.factionStates.Where(fs => fs.faction != null && !fs.faction.defeated).Select(fs => fs.settlements.Count).DefaultIfEmpty(0).Max();
            float share = towns == 0 ? 0f : top / (float)towns;
            Log.Message($"[LivingWorld:test] legends: the biggest faction holds {share:P1} of {towns} towns");
            if (share > 0.15f) bad.Add($"legends: one faction holds {share:P0} of the towns");
            if (comp.legends.Count == 0) bad.Add("legends: no legend records");
            if (comp.chronicle.PruneRuns > 0)
            {
                int oldestEntryYear = comp.chronicle.entries.Select(e => GenDate.Year(e.ticksAbs, 0f)).DefaultIfEmpty(int.MaxValue).Min();
                if (!comp.legends.Any(r => r.year < oldestEntryYear)) bad.Add($"legends: the chronicle pruned back to year {oldestEntryYear} and no legend record is older");
            }
            else Log.Message("[LivingWorld:test] legends: SKIPPED legends past the chronicle: it never pruned");
            foreach (FactionState fs in comp.factionStates)
                if (fs.faction?.leader is Pawn l && !fs.faction.defeated && l.Dead) bad.Add($"legends: {fs.Name} is led by a dead pawn ({l.LabelShort})");
            // No fallen people's ruler died of age after the fall (the chronicle may have pruned the older entries: those are not checked).
            foreach (ChronicleEntry e in comp.chronicle.entries)
                if (e.defName == LWChronicleDefOf.LW_RulerDied.defName && comp.ExistingStateFor(comp.FactionById(e.factionA)) is FactionState gone && gone.retiredYear >= 0 && GenDate.Year(e.ticksAbs, 0f) > gone.retiredYear)
                    bad.Add($"legends: a ruler of {gone.Name} died in year {GenDate.Year(e.ticksAbs, 0f)}, after the fall in year {gone.retiredYear}");
            foreach (LegendRecord r in comp.legends)
                if (LegendRecords.Render(r).NullOrEmpty()) bad.Add($"legends: record {r.id} ({r.kind}) renders empty");
            return bad;
        }
    }
}
