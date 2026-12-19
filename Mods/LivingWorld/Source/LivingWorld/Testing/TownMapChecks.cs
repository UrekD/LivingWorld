using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Town maps follow the world (plan "townmaps", and the end of the normal and history plans).
    /// The scars data: the severity of a lost attack, how a scar fades, that a new one never lightens an older one that still shows, and that
    /// a won attack reaches the town's comp through the real <see cref="Battle.Resolve"/> while a repulse does not.
    /// The map parameters: the points bounds, the quest relation and the inspect words (every plan above), and, in the plan "townmaps" only,
    /// real maps of one town in several states (size, defenders, loot, switched off, bare gen step, skipped resolver, Empire).
    /// The state post pass: the thinning shares and the hunger severity (every plan), and, in the plan "townmaps", maps of a sacked and starving town (twice,
    /// for determinism), a healthy one, one whose scar has faded and one made without the loot hook.
    /// Each case restores what it touched; the world's chronicle entries made by the battle are removed again, and generated maps are removed
    /// with the pawns they made.
    /// </summary>
    public static partial class TownMapChecks
    {
        private const string Tag = "[LivingWorld:test] townmap: ";
        private const float Eps = 0.001f;

        public static void Register()
        {
            AutoTest.Checks.Add(Controlled);
            // Before the world check's snapshot is taken (it registers after this), so the snapshot includes what the friends' case leaves.
            if (AutoTest.Plan == "townmaps") AutoTest.BeforeSave.Add(FriendsBeforeSave);
        }

        /// <summary>What the player lands among, logged when the world's history is done: towns whose last lost attack still shows, and the defenders' points by tier.</summary>
        internal static void LogLanding(LivingWorldComponent comp)
        {
            LogScarred(comp);
            Log.Message($"[LivingWorld:history] {TownMaps.PointsDistribution(comp)}");
            Log.Message($"[LivingWorld:townmap] {TownMaps.StockDistribution(comp)}");
            WorldChecks.LogTotals(comp);
            WorldChecks.LogDlc(comp);
        }

        private static void LogScarred(LivingWorldComponent comp)
        {
            int n = 0;
            float max = 0f;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                float scar = s.Scar();
                if (scar < CompSettlementLife.ScarVisible) continue;
                n++;
                max = Math.Max(max, scar);
            }
            Log.Message($"[LivingWorld:history] scarred towns at landing: {n} (max {max:F2})");
        }

        public static IEnumerable<string> Controlled()
        {
            var bad = new List<string>();
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1") return bad;
            if (AutoTest.Plan != "normal" && AutoTest.Plan != "history" && AutoTest.Plan != "townmaps") return bad;
            Guard(bad, "sack severity", () => SackSeverity(bad));
            Guard(bad, "scar fade", () => ScarFade(bad));
            Guard(bad, "notify sacked", () => NotifySacked(bad));
            Guard(bad, "battle hook", () => BattleHook(bad, c));
            Guard(bad, "hooks", () => Hooks(bad));
            Guard(bad, "points bounds", () => PointsBounds(bad, c));
            Guard(bad, "defender words", () => DefenderWords(bad, c));
            Guard(bad, "quest relation", () => QuestRelation(bad));
            Guard(bad, "state units", () => StateUnits(bad));
            AftermathCase(bad, "persistence", () => AftermathPersistence(bad));
            AftermathCase(bad, "words", () => AftermathWords(bad));
            AftermathCase(bad, "friends share", () => FriendsShare(bad));
            AftermathCase(bad, "friends points", () => FriendsPoints(bad, c));
            AftermathCase(bad, "friends pending", () => FriendsPending(bad));
            AftermathCase(bad, "friends scope", () => FriendsScope(bad));
            AftermathCase(bad, "friends attack gate", () => FriendsAttackGate(bad));
            if (AutoTest.Plan != "history") Guard(bad, "stock distribution", () => Log.Message($"[LivingWorld:townmap] {TownMaps.StockDistribution(c)}"));
            if (AutoTest.Plan == "townmaps")
            {
                // On a KCSG folder Maps() is the proof of the generator-aware rule: it too fails on an upstream error but KCSG's own room generation.
                kcsgSkips = 0;
                (int total, int rooms) mark = UpstreamMark();
                Guard(bad, "maps", () => Maps(bad, c));
                if (KcsgCompat.Active) UpstreamCheck(bad, "maps", mark);
            }
            if (AutoTest.Plan == "townmaps") Guard(bad, "kcsg", () => KcsgCases(bad, c));
            if (AutoTest.Plan == "townmaps") Guard(bad, "friends reload", () => FriendsReloadResult(bad));
            return bad;
        }

        /// <summary>One case failing (even by exception) must not stop the others.</summary>
        private static void Guard(List<string> bad, string name, Action test)
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                bad.Add($"townmap ({name}): {e.GetType().Name}: {e.Message}");
            }
        }

        private static bool Near(float a, float b) => Math.Abs(a - b) < Eps;

        // ---- Unit cases ----

        /// <summary>Even match 0.35, twice the defence 0.85, captured 1, never past 1.</summary>
        private static void SackSeverity(List<string> bad)
        {
            Expect(bad, "ratio 1.0", Battle.SackSeverity(1f, false), 0.35f);
            Expect(bad, "ratio 2.0", Battle.SackSeverity(2f, false), 0.85f);
            Expect(bad, "ratio 5.0", Battle.SackSeverity(5f, false), 1f);
            Expect(bad, "captured at ratio 1.2", Battle.SackSeverity(1.2f, true), 1f);
            Expect(bad, "captured at ratio 3", Battle.SackSeverity(3f, true), 1f);
        }

        private static void Expect(List<string> bad, string what, float got, float want)
        {
            if (!Near(got, want)) bad.Add($"townmap (severity {what}): {got:F3} instead of {want:F3}");
        }

        /// <summary>Whole for the first days, half at the middle of the fade, none at the end and after it.</summary>
        private static void ScarFade(List<string> bad)
        {
            var life = new CompSettlementLife { sackSeverity = 0.8f };
            int now = SimClock.Now;
            foreach ((float days, float share) in new[] { (0f, 1f), (5f, 1f), (10f, 1f), (35f, 0.5f), (60f, 0f), (61f, 0f), (400f, 0f) })
            {
                life.sackedTicks = now - Mathf.RoundToInt(days * GenDate.TicksPerDay);
                if (!Near(life.Scar(), 0.8f * share)) bad.Add($"townmap (scar fade): {days:F0} days after the attack the scar is {life.Scar():F3}, expected {0.8f * share:F3}");
            }
            life.sackedTicks = FactionState.Never;
            if (life.Scar() != 0f) bad.Add($"townmap (scar fade): a town never attacked has a scar of {life.Scar():F3}");
            life.sackedTicks = now;
            life.sackSeverity = 0f;
            if (life.Scar() != 0f) bad.Add($"townmap (scar fade): a time with no severity has a scar of {life.Scar():F3}");
            // The pure fade, with a degenerate window (fade end not after the full days): all or nothing, never a division by zero.
            if (CompSettlementLife.ScarFade(5f, 10, 10) != 1f || CompSettlementLife.ScarFade(11f, 10, 10) != 0f || CompSettlementLife.ScarFade(11f, 10, 5) != 0f)
                bad.Add("townmap (scar fade): a fade window of no length is not all-or-nothing");
        }

        /// <summary>A lighter attack keeps a heavier scar that still shows (and resets the time); a heavier one, or any one after the old scar faded, replaces it.</summary>
        private static void NotifySacked(List<string> bad)
        {
            int now = SimClock.Now;
            var life = new CompSettlementLife { sackSeverity = 0.9f, sackedTicks = now - 2 * GenDate.TicksPerDay };
            life.Notify_Sacked(0.3f);
            if (!Near(life.sackSeverity, 0.9f) || life.sackedTicks != now) bad.Add($"townmap (notify): 0.3 after a fresh 0.9 scar gave severity {life.sackSeverity:F3}, time {life.sackedTicks - now:+#;-#;0} ticks from now");
            life.sackedTicks = now - 2 * GenDate.TicksPerDay;
            life.Notify_Sacked(0.95f);
            if (!Near(life.sackSeverity, 0.95f)) bad.Add($"townmap (notify): 0.95 after a 0.9 scar gave {life.sackSeverity:F3}");
            life.sackSeverity = 0.9f;
            life.sackedTicks = now - 61 * GenDate.TicksPerDay;
            life.Notify_Sacked(0.3f);
            if (!Near(life.sackSeverity, 0.3f) || life.sackedTicks != now) bad.Add($"townmap (notify): 0.3 after a faded 0.9 scar gave {life.sackSeverity:F3}");
            life.Notify_Sacked(1.7f);
            if (life.sackSeverity > 1f) bad.Add($"townmap (notify): a severity of 1.7 was kept as {life.sackSeverity:F3}");
        }

        // ---- Battle hook ----

        /// <summary>Everything a battle writes to a town, its two factions and the chronicle, to put back.</summary>
        private sealed class Saved
        {
            private readonly CompSettlementLife town;
            private readonly FactionState attacker, defender;
            private readonly LivingWorldComponent comp;
            private readonly float population, prosperity, unrest;
            public readonly float garrison;
            private readonly float[] stock;
            private readonly int sackedTicks;
            private readonly float sackSeverity, attackerTreasury, defenderTreasury, attackerWeariness, defenderWeariness;
            private readonly List<Grievance> attackerGrievances, defenderGrievances;
            private readonly int lastEntryId;

            public Saved(LivingWorldComponent comp, CompSettlementLife town, FactionState attacker, FactionState defender)
            {
                this.comp = comp;
                this.town = town;
                this.attacker = attacker;
                this.defender = defender;
                garrison = town.garrison;
                population = town.population;
                prosperity = town.prosperity;
                unrest = town.unrest;
                stock = (float[])town.stock.Clone();
                sackedTicks = town.sackedTicks;
                sackSeverity = town.sackSeverity;
                attackerTreasury = attacker.treasury;
                defenderTreasury = defender.treasury;
                attackerWeariness = attacker.warWeariness;
                defenderWeariness = defender.warWeariness;
                attackerGrievances = Copy(attacker.grievances);
                defenderGrievances = Copy(defender.grievances);
                lastEntryId = comp.chronicle.entries.Count == 0 ? 0 : comp.chronicle.entries[comp.chronicle.entries.Count - 1].id;
            }

            private static List<Grievance> Copy(List<Grievance> list)
            {
                var copy = new List<Grievance>();
                foreach (Grievance g in list)
                    copy.Add(new Grievance { otherFactionId = g.otherFactionId, amount = g.amount, reason = g.reason, sinceTicks = g.sinceTicks });
                return copy;
            }

            /// <summary>Writes the saved list back into the live one (no new list object, in case something holds the old one).</summary>
            private static void Put(List<Grievance> live, List<Grievance> saved)
            {
                live.Clear();
                live.AddRange(Copy(saved));
            }

            public void RestoreTown()
            {
                town.garrison = garrison;
                town.population = population;
                town.prosperity = prosperity;
                town.unrest = unrest;
                Array.Copy(stock, town.stock, stock.Length);
                town.sackedTicks = sackedTicks;
                town.sackSeverity = sackSeverity;
            }

            public void Restore()
            {
                RestoreTown();
                attacker.treasury = attackerTreasury;
                defender.treasury = defenderTreasury;
                attacker.warWeariness = attackerWeariness;
                defender.warWeariness = defenderWeariness;
                Put(attacker.grievances, attackerGrievances);
                Put(defender.grievances, defenderGrievances);
                comp.chronicle.RollbackAfter(lastEntryId);
            }
        }

        /// <summary>A town that can be attacked in a test without touching the colony: simulated, no map, not protected, nobody of the colony rooted there; and a faction not at war with it.</summary>
        private static bool FindFixture(LivingWorldComponent c, out CompSettlementLife town, out Faction attacker)
        {
            town = null;
            attacker = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                Settlement ts = s.Settlement;
                Faction owner = ts.Faction;
                if (!s.Active || owner == null || SettlementOps.Protected(ts) || c.ExistingStateFor(owner) == null || c.roots.Exists(r => r.settlementId == ts.ID)) continue;
                foreach (FactionState fs in c.factionStates)
                {
                    Faction f = fs.faction;
                    if (f == null || f == owner || f.IsPlayer || f.defeated || Diplomacy.ActiveWar(c, f, owner) != null) continue;
                    town = s;
                    attacker = f;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The real <see cref="Battle.Resolve"/> with the raze/capture roll off and a fixed seed: an overwhelming attack stamps the town's comp with
        /// the time and a severity of at least 0.35; an attack that is repulsed leaves the scar fields as they were. The town, both factions and the
        /// chronicle are put back whatever happens.
        /// </summary>
        private static void BattleHook(List<string> bad, LivingWorldComponent c)
        {
            if (!FindFixture(c, out CompSettlementLife town, out Faction attacker))
            {
                // The plan built for this case must not pass without it; the other plans only note it.
                if (AutoTest.Plan == "townmaps") bad.Add("townmap (battle): no town and attacker without a war or a rooted colonist for the battle case");
                else Log.Message(Tag + "no town and attacker without a war or a rooted colonist for the battle case (skipped)");
                return;
            }
            Settlement ts = town.Settlement;
            Faction defender = ts.Faction;
            var saved = new Saved(c, town, c.StateFor(attacker), c.StateFor(defender));
            int now = SimClock.Now;
            Rand.PushState(12345);
            Battle.TestNoFall = true;
            try
            {
                town.sackedTicks = FactionState.Never;
                town.sackSeverity = 0f;
                float strength = 10f * (town.garrison + 10f) * town.Tier.fortification * 1.2f;
                BattleResult won = AuditFChecks.HostileBattle(attacker, null, town, strength);
                if (!won.attackerWon) bad.Add($"townmap (battle): an attack of {strength:F0} against {ts.LabelCap} (garrison {saved.garrison:F0}) did not win");
                else
                {
                    if (won.razed || won.captured) bad.Add($"townmap (battle): the town fell with the raze and capture roll switched off (razed {won.razed}, captured {won.captured})");
                    if (town.sackedTicks != now) bad.Add($"townmap (battle): after a won attack sackedTicks is {town.sackedTicks} (now {now})");
                    if (town.sackSeverity < 0.35f - Eps || town.sackSeverity > 1f) bad.Add($"townmap (battle): after a won attack the severity is {town.sackSeverity:F3}, expected 0.35..1");
                    if (ts.Destroyed || ts.Faction != defender) bad.Add("townmap (battle): the town changed hands or was destroyed with the roll switched off");
                    Log.Message($"{Tag}battle on {ts.LabelCap}: strength {strength:F0} against garrison {saved.garrison:F0}, severity {town.sackSeverity:F2}, scar {town.Scar():F2}");
                }
                // A repulse: the old scar (a known one) is left exactly as it was.
                saved.RestoreTown();
                town.sackedTicks = now - 3 * GenDate.TicksPerDay;
                town.sackSeverity = 0.5f;
                BattleResult held = AuditFChecks.HostileBattle(attacker, null, town, 1f);
                if (held.attackerWon)
                {
                    if (AutoTest.Plan == "townmaps") bad.Add("townmap (battle): an attack of strength 1 won, so the repulse was not checked");
                    else Log.Message(Tag + "an attack of strength 1 won, no repulse to check (skipped)");
                }
                else if (town.sackedTicks != now - 3 * GenDate.TicksPerDay || !Near(town.sackSeverity, 0.5f))
                    bad.Add($"townmap (battle): a repulsed attack changed the scar (time {town.sackedTicks - now:+#;-#;0} ticks from now, severity {town.sackSeverity:F3})");
            }
            finally
            {
                Battle.TestNoFall = false;
                Rand.PopState();
                saved.Restore();
            }
        }

        // ---- Map parameters: unit cases (every plan) ----

        /// <summary>Both hooks are really on their targets (a class that patched nothing, or the wrong method, would leave vanilla maps without a failed patch class).</summary>
        private static void Hooks(List<string> bad)
        {
            const string owner = LivingWorldStartup.HarmonyId;
            System.Reflection.MethodBase scatter = HarmonyLib.AccessTools.Method(typeof(GenStep_Settlement), "ScatterAt");
            System.Reflection.MethodBase resolve = HarmonyLib.AccessTools.Method(typeof(RimWorld.BaseGen.SymbolResolver_Settlement), nameof(RimWorld.BaseGen.SymbolResolver_Settlement.Resolve));
            HarmonyLib.Patches scatterPatches = scatter == null ? null : HarmonyLib.Harmony.GetPatchInfo(scatter);
            HarmonyLib.Patches resolvePatches = resolve == null ? null : HarmonyLib.Harmony.GetPatchInfo(resolve);
            bool Has(IEnumerable<HarmonyLib.Patch> list) => list != null && list.Any(p => p.owner == owner);
            if (scatterPatches == null || !Has(scatterPatches.Prefixes) || !Has(scatterPatches.Postfixes) || !Has(scatterPatches.Finalizers)) bad.Add("townmap (hooks): GenStep_Settlement.ScatterAt lacks our prefix, postfix or finalizer");
            if (resolvePatches == null || !Has(resolvePatches.Prefixes)) bad.Add("townmap (hooks): SymbolResolver_Settlement.Resolve lacks our prefix");
            System.Reflection.MethodBase loot = HarmonyLib.AccessTools.Method(typeof(RimWorld.BaseGen.SymbolResolver_LootScatter), nameof(RimWorld.BaseGen.SymbolResolver_LootScatter.Resolve));
            HarmonyLib.Patches lootPatches = loot == null ? null : HarmonyLib.Harmony.GetPatchInfo(loot);
            if (lootPatches == null || !Has(lootPatches.Prefixes) || !Has(lootPatches.Finalizers)) bad.Add("townmap (hooks): SymbolResolver_LootScatter.Resolve lacks our prefix or finalizer");
            System.Reflection.MethodBase removal = HarmonyLib.AccessTools.Method(typeof(MapParent), nameof(MapParent.Notify_MyMapAboutToBeRemoved));
            HarmonyLib.Patches removalPatches = removal == null ? null : HarmonyLib.Harmony.GetPatchInfo(removal);
            if (removalPatches == null || !Has(removalPatches.Prefixes)) bad.Add("townmap (hooks): MapParent.Notify_MyMapAboutToBeRemoved lacks our prefix");
            else
            {
                // The aftermath and the hunger cleanup run after the tributary snapshot, which is taken from the pawns as they stand.
                int Effective(HarmonyLib.Patch p) => p.priority < 0 ? HarmonyLib.Priority.Normal : p.priority;
                HarmonyLib.Patch ours = removalPatches.Prefixes.FirstOrDefault(p => p.PatchMethod.DeclaringType == typeof(Patch_MapParent_Notify_MyMapAboutToBeRemoved_TownMaps));
                HarmonyLib.Patch snapshot = removalPatches.Prefixes.FirstOrDefault(p => p.PatchMethod.DeclaringType == typeof(Patch_MapParent_Notify_MyMapAboutToBeRemoved_Tributaries));
                if (ours == null || snapshot == null) bad.Add("townmap (hooks): the town maps or the tributary prefix of the map removal is missing");
                else if (Effective(ours) >= Effective(snapshot)) bad.Add($"townmap (hooks): the town maps prefix of the map removal (priority {Effective(ours)}) does not run after the tributary snapshot ({Effective(snapshot)})");
            }
            if (!TownMaps.LootHookOk) bad.Add("townmap (hooks): LootHookOk is false, so no stockpile would be thinned");
            FriendsHooks(bad);
        }

        /// <summary>Points stay inside one maker's range (or are left to vanilla when no maker fits); strength and loot stay inside their bounds.</summary>
        private static void PointsBounds(List<string> bad, LivingWorldComponent c)
        {
            // The pure parts, with makers as plain numbers: a maker capped at 500, two makers with a gap between them, a floor above the cap.
            var one = new List<(float lo, float hi)> { (106f, 500f) };
            Expect(bad, "points clamp: 2000 into 106..500", TownMaps.ClampToIntervals(2000f, one) ?? -1f, 500f);
            Expect(bad, "points clamp: 50 into 106..500", TownMaps.ClampToIntervals(50f, one) ?? -1f, 106f);
            Expect(bad, "points clamp: 300 into 106..500", TownMaps.ClampToIntervals(300f, one) ?? -1f, 300f);
            var two = new List<(float lo, float hi)> { (106f, 500f), (800f, 3200f) };
            Expect(bad, "points clamp: 600 between makers goes down", TownMaps.ClampToIntervals(600f, two) ?? -1f, 500f);
            Expect(bad, "points clamp: 700 between makers goes up", TownMaps.ClampToIntervals(700f, two) ?? -1f, 800f);
            Expect(bad, "points clamp: 4000 over the last maker", TownMaps.ClampToIntervals(4000f, two) ?? -1f, 3200f);
            Expect(bad, "points clamp: 1000 inside the second maker", TownMaps.ClampToIntervals(1000f, two) ?? -1f, 1000f);
            if (TownMaps.ClampToIntervals(1000f, new List<(float lo, float hi)>()) != null) bad.Add("townmap (points clamp): no maker did not leave vanilla's points");
            if (TownMaps.MakerInterval(900f, 9999999f, 800f) != null) bad.Add("townmap (points clamp): a floor above the cap still gave an interval");
            (float lo, float hi)? capped = TownMaps.MakerInterval(100f, 500f, 3200f);
            if (capped == null || !Near(capped.Value.lo, 106f) || !Near(capped.Value.hi, 500f)) bad.Add($"townmap (points clamp): maker 100..500 gave {capped}");
            (float lo, float hi)? open = TownMaps.MakerInterval(100f, 9999999f, 3200f);
            if (open == null || !Near(open.Value.hi, 3200f)) bad.Add($"townmap (points clamp): an open maker is not capped at 3200 ({open})");

            // Every town now: strength and loot inside their bounds, points that vanilla's own predicate accepts.
            LivingWorldTuningDef t = Tuning.T;
            int towns = 0, vanilla = 0;
            foreach (CompSettlementLife life in c.activeSettlements)
            {
                if (!life.Active) continue;
                towns++;
                float strength = TownMaps.Strength(life);
                if (strength < t.townMapMinStrength - Eps || strength > t.townMapMaxStrength + Eps) bad.Add($"townmap (bounds): {life.Settlement.LabelCap} strength {strength:F2} outside {t.townMapMinStrength}..{t.townMapMaxStrength}");
                float loot = TownMaps.PlannedLoot(life);
                if (loot <= 0f || loot > t.townMapMaxLoot + Eps) bad.Add($"townmap (bounds): {life.Settlement.LabelCap} loot {loot:F0} outside 0..{t.townMapMaxLoot}");
                float? points = TownMaps.PlannedPoints(life);
                if (points == null)
                {
                    vanilla++;
                    if (TownMaps.MakerIntervals(life.Settlement.Faction.def, PawnGroupKindDefOf.Settlement, t.townMapMaxPoints).Count > 0) bad.Add($"townmap (bounds): {life.Settlement.LabelCap} has maker ranges but no planned points");
                }
                else if (!VanillaAccepts(life.Settlement, points.Value))
                    bad.Add($"townmap (bounds): {life.Settlement.LabelCap} planned points {points.Value:F0} fit no maker of {life.Settlement.Faction.def.defName} by PawnGroupMaker.CanGenerateFrom");
            }
            TownMaps.PointsReport report = TownMaps.Distribution(c);
            Log.Message($"{Tag}points bounds: {towns} towns, {vanilla} left to vanilla; {report}");
            DistributionShape(bad, report);
        }

        /// <summary>Vanilla's own test of the points: a maker of the settlement kind that can generate a group from them (what <c>SymbolResolver_Settlement</c> and the pawn group symbol ask).</summary>
        private static bool VanillaAccepts(Settlement s, float points)
        {
            Faction f = s.Faction;
            var parms = new PawnGroupMakerParms { faction = f, points = points, groupKind = PawnGroupKindDefOf.Settlement, inhabitants = true, tile = s.Tile };
            return f.def.pawnGroupMakers != null && f.def.pawnGroupMakers.Any(m => m.kindDef == PawnGroupKindDefOf.Settlement && m.CanGenerateFrom(parms));
        }

        /// <summary>Enough towns for the shares below to mean something.</summary>
        private const int MinTownsForShape = 20;
        /// <summary>No more than this share of the towns may sit on a strength clamp (the relative signal would be a constant) ...</summary>
        private const float MaxStrengthClampShare = 0.5f;
        /// <summary>... nor on the militarization maximum, where it is a faction trait and many towns share it: a warning at the first number, a failure at the second.</summary>
        private const float WarnMilClampShare = 0.5f;
        private const int MinWordsInUse = 3;

        /// <summary>
        /// The points must not collapse into a number per tier (P1-1): most towns off the strength clamps, at least three of the four words in
        /// use. A failure only in the history plan (the world the player lands in); the other plans log a warning.
        /// </summary>
        private static void DistributionShape(List<string> bad, TownMaps.PointsReport r)
        {
            if (r.towns < MinTownsForShape)
            {
                Log.Message($"{Tag}distribution: {r.towns} towns, too few to check its shape (skipped)");
                return;
            }
            bool hard = AutoTest.Plan == "history";
            void Check(bool failed, bool fatal, string what)
            {
                if (!failed) return;
                if (hard && fatal) bad.Add($"townmap (distribution): {what}");
                else Log.Warning($"{Tag}distribution: {what}");
            }
            Check(r.Fraction(r.atMaxStrength) > MaxStrengthClampShare, true, $"{r.atMaxStrength}/{r.towns} towns sit on the strength maximum {Tuning.T.townMapMaxStrength}");
            Check(r.Fraction(r.atMinStrength) > MaxStrengthClampShare, true, $"{r.atMinStrength}/{r.towns} towns sit on the strength minimum {Tuning.T.townMapMinStrength}");
            Check(r.Fraction(r.atMaxMil) > WarnMilClampShare, false, // world-dependent (a warlike faction mix saturates it): a warning only
                 $"{r.atMaxMil}/{r.towns} towns sit on the militarization maximum {Tuning.T.townMapMilMax}");
            Check(r.words.Count < MinWordsInUse, true, $"only {r.words.Count} of 4 defender words are in use");
        }

        /// <summary>The words follow the thresholds; a real town's inspect line names the word of its planned points.</summary>
        private static void DefenderWords(List<string> bad, LivingWorldComponent c)
        {
            Vector3 w = Tuning.T.townMapDefenderWords;
            foreach ((float points, string key) in new[]
                     {
                         (0f, "LW_Inspect_Defenders_Handful"), (w.x - 1f, "LW_Inspect_Defenders_Handful"), (w.x, "LW_Inspect_Defenders_Company"), (w.y - 1f, "LW_Inspect_Defenders_Company"),
                         (w.y, "LW_Inspect_Defenders_Strong"), (w.z - 1f, "LW_Inspect_Defenders_Strong"), (w.z, "LW_Inspect_Defenders_Fortress"), (3200f, "LW_Inspect_Defenders_Fortress"),
                     })
                if (TownMaps.DefenderWordKey(points) != key) bad.Add($"townmap (words): {points:F0} points gave {TownMaps.DefenderWordKey(points)} instead of {key}");
            // Full garrison, ordinary faction: each tier reads a different word, rising with the tier, at peace and at war.
            // So "a handful" and "a company" are what healthy hamlets and villages show.
            SettlementTierDef[] tiers = DefDatabase<SettlementTierDef>.AllDefsListForReading.OrderBy(d => d.order).ToArray();
            foreach ((string state, float war) in new[] { ("peace", 1f), ("war", Tuning.T.townMapWarFactor) })
            {
                int previous = -1;
                foreach (SettlementTierDef tier in tiers)
                {
                    float points = TownMaps.RawPoints(tier, 1f, 1f, war);
                    int word = TownMaps.DefenderWordIndex(points);
                    if (word <= previous) bad.Add($"townmap (words): a healthy {tier.label} at {state} has {points:F0} points, the word '{TownMaps.DefenderWordKey(points)}' that a smaller tier already has");
                    previous = word;
                }
            }
            foreach (CompSettlementLife life in c.activeSettlements)
            {
                if (!TownMaps.Eligible(life.Settlement) || TownMaps.PlannedPoints(life) is not float points) continue;
                string line = TownMaps.DefendersLine(life);
                string word = TownMaps.DefenderWordKey(points).Translate().Resolve();
                // The formatter capitalises what follows a colon ("Would defend with: A fortress"), as everywhere in RimWorld's UI text.
                if (line == null || line.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) bad.Add($"townmap (words): {life.Settlement.LabelCap} inspect line '{line}' lacks '{word}'");
                if (line != null && line.Contains("(") != (TownMaps.Strength(life) < TownMaps.WeakenedBelow)) bad.Add($"townmap (words): {life.Settlement.LabelCap} inspect line '{line}' disagrees with strength {TownMaps.Strength(life):F2} about 'weakened'");
                Log.Message($"{Tag}inspect line of {life.Settlement.LabelCap}: {line}");
                return;
            }
            Log.Message(Tag + "no eligible town with planned points for the inspect line (skipped)");
        }

        /// <summary>Which quest tags tie a town to a live quest: live yes, historical no, unknown id no, another mod's format yes.</summary>
        private static void QuestRelation(List<string> bad)
        {
            bool? Live(int id) => id == 12 ? true : id == 13 ? false : (bool?)null;
            void Check(string what, string[] tags, bool want)
            {
                bool got = SettlementOps.QuestRelated(tags, Live);
                if (got != want) bad.Add($"townmap (quest relation): {what} gave {got}, expected {want}");
            }
            Check("live quest 12", new[] { "Quest12.settlement" }, true);
            Check("historical quest 13", new[] { "Quest13.settlement" }, false);
            Check("unknown quest 14", new[] { "Quest14.settlement" }, false);
            Check("another mod's tag", new[] { "SomeMod_Tag" }, true);
            Check("no tags", new string[0], false);
            Check("a stale tag then a live one", new[] { "Quest14.a", "Quest12.b" }, true);
            Check("a stale tag and a historical one", new[] { "Quest14.a", "Quest13.b" }, false);
            foreach ((string tag, int id, bool parses) in new[]
                     {
                         ("Quest12.settlement", 12, true), ("Quest0.x", 0, true), ("Quest.x", 0, false), ("Quest12", 0, false), ("Quest12settlement", 0, false),
                         ("Questx.y", 0, false), ("quest12.x", 0, false), ("SomeMod_Tag", 0, false), ("Quest99999999999.a", 0, false),
                     })
            {
                bool got = SettlementOps.TryParseQuestId(tag, out int parsed);
                if (got != parses || (parses && parsed != id)) bad.Add($"townmap (quest relation): '{tag}' parsed as {got} {parsed}, expected {parses} {id}");
            }
        }

        // ---- State: unit cases (every plan) ----

        /// <summary>The thinning share by stock and the hunger severity by famine days: the bounds, the proportions, and never the moderate stage.</summary>
        private static void StateUnits(List<string> bad)
        {
            LivingWorldTuningDef t = Tuning.T;
            void Check(string what, float got, float want)
            {
                if (!Near(got, want)) bad.Add($"townmap (state): {what} gave {got:F3} instead of {want:F3}");
            }
            Check("stock scale at the normal share", TownMaps.ScaleOf(t.townStockNormal, false), 1f);
            Check("stock scale above it", TownMaps.ScaleOf(3f, false), 1f);
            Check("stock scale at half the normal share", TownMaps.ScaleOf(t.townStockNormal / 2f, false), 0.5f);
            Check("stock scale of empty stores", TownMaps.ScaleOf(0f, false), t.townMinStockScale);
            Check("famine food at the normal share", TownMaps.ScaleOf(t.townStockNormal, true), t.townFamineFoodFactor);
            Check("famine food with empty stores", TownMaps.ScaleOf(0f, true), t.townMinStockScale * t.townFamineFoodFactor);
            Check("hunger after 0 days", TownMaps.HungerSeverity(0), 0.05f);
            Check("hunger after 3 days", TownMaps.HungerSeverity(3), 0.11f);
            Check("hunger after 8 days", TownMaps.HungerSeverity(8), 0.21f);
            Check("hunger after 10 days", TownMaps.HungerSeverity(10), Mathf.Min(0.25f, t.townMalnutritionMax));
            Check("hunger after 400 days", TownMaps.HungerSeverity(400), t.townMalnutritionMax);
            // The famine shows only while the economy is simulated: its day count does not move otherwise.
            var starving = new CompSettlementLife { famineDays = 5 };
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool economy = stored.simulateEconomy;
            try
            {
                stored.simulateEconomy = true;
                if (TownMaps.FamineDays(starving) != 5) bad.Add($"townmap (state): famine of 5 days shows as {TownMaps.FamineDays(starving)} with the economy on");
                stored.simulateEconomy = false;
                if (TownMaps.FamineDays(starving) != 0) bad.Add($"townmap (state): famine of 5 days shows as {TownMaps.FamineDays(starving)} with the economy off");
            }
            finally
            {
                stored.simulateEconomy = economy;
            }
            if (t.townMalnutritionMax >= 0.4f) bad.Add($"townmap (state): the malnutrition cap {t.townMalnutritionMax} reaches the moderate stage (0.4)");
        }

        // ---- Map parameters: real maps (plan "townmaps") ----

        /// <summary>The town's sim state that these cases (and the tour's town shots) change, to put back.</summary>
        internal sealed class TownState
        {
            private readonly CompSettlementLife town;
            private readonly float population, garrison, prosperity, sackSeverity;
            private readonly int famineDays, sackedTicks;
            private readonly float[] stock;

            public TownState(CompSettlementLife town)
            {
                this.town = town;
                population = town.population;
                garrison = town.garrison;
                prosperity = town.prosperity;
                famineDays = town.famineDays;
                sackedTicks = town.sackedTicks;
                sackSeverity = town.sackSeverity;
                stock = (float[])town.stock.Clone();
            }

            public void Restore()
            {
                town.population = population;
                town.garrison = garrison;
                town.prosperity = prosperity;
                town.famineDays = famineDays;
                town.sackedTicks = sackedTicks;
                town.sackSeverity = sackSeverity;
                if (town.stock.Length == stock.Length) Array.Copy(stock, town.stock, stock.Length);
            }

            /// <summary>The town at this size, with its garrison at this share of what it regrows toward (the strength the map is generated with).</summary>
            public void Set(float newPopulation, float garrisonShare)
            {
                town.population = newPopulation;
                town.garrison = garrisonShare * TownMaps.GarrisonGoal(town);
            }

            /// <summary>Stores at the normal share of their target (townStockNormal) in every commodity, so nothing is thinned, no famine, no scar. Set the population first: the target follows it.</summary>
            public void Healthy()
            {
                town.famineDays = 0;
                town.sackedTicks = FactionState.Never;
                town.sackSeverity = 0f;
                foreach (CommodityDef c in Commodities.All)
                    if (c.index < town.stock.Length) town.stock[c.index] = Mathf.Max(town.stock[c.index], Tuning.T.townStockNormal * town.TargetStock(c));
            }

            /// <summary>A town that lost an attack <paramref name="daysAgo"/> days ago, is in famine for <paramref name="famine"/> days, and holds this share of its target food. Set the population first.</summary>
            public void Sacked(float daysAgo, float severity, int famine, float foodShare)
            {
                town.sackedTicks = SimClock.Now - Mathf.RoundToInt(daysAgo * GenDate.TicksPerDay);
                town.sackSeverity = severity;
                town.famineDays = famine;
                town.stock[LWDefOf.LW_Food.index] = foodShare * town.TargetStock(LWDefOf.LW_Food);
            }
        }

        /// <summary>What one generated map showed, collected before it was removed.</summary>
        internal sealed class Generated
        {
            public Map map;
            public TownMapStats stats;
            public string skip;
            public int entries, defenders, errors, landingBeacons;
            public double ms;
            public CellRect seen;
            /// <summary>The town's faction's buildings in the final grounds and an order-free hash of their defs and positions (determinism).</summary>
            public int buildings;
            public long layoutHash;
            /// <summary>Loot things recorded, and how many of them are gone or have another stack count at the end of the generation.</summary>
            public int lootThings, lootChanged;
            /// <summary>Defenders that can be hungry, how many have malnutrition, and the highest severity.</summary>
            public int hungryCandidates, hungryHave;
            /// <summary>Faction pawns with malnutrition on the map, whether or not our hooks ran (a map of vanilla's generation must have none).</summary>
            public int malnourished;
            public string malnourishedWho = "";
            /// <summary>Pawns the map made that still carried malnutrition beyond their baseline right after the map was removed (it must be none).</summary>
            public int malnourishedAfterRemoval;
            /// <summary>The faction's roof holders and doors on the finished map, counted again here (a later gen step that removed one would show).</summary>
            public int roofHoldersFinal, doorsFinal;
            /// <summary>Roof holders and doors the post pass found before its scars that are gone, destroyed or unspawned on the finished map (it must be none).</summary>
            public int holdersLost;
            public float maxMalnutrition;
            /// <summary>The owner's town maps are KCSG's (its layout keeps its grounds; only the points are steered) and the layout it was made from.</summary>
            public bool kcsg;
            public string layout;
        }

        /// <summary>
        /// A map of the town as an assault would make it (150 x 150), measured, then removed again with the pawns it made (those the world did not
        /// already have), the detection raids it started and the inhabitants the settlement remembers.
        /// </summary>
        internal static Generated GenerateAndRemove(Settlement s, IEnumerable<GenStepWithParams> extraGenSteps = null)
        {
            var g = new Generated { kcsg = KcsgCompat.Generates(s.Faction) };
            ResetStaleKcsgLayout();
            TownMaps.Last = null;
            TownMaps.LastSkip = null;
            TownMaps.Entries = 0;
            TownMaps.SeenRect = CellRect.Empty;
            PawnBaseline baseline = PawnBaseline.Take();
            int errorsBefore = AutoTest.ErrorCount;
            var made = new List<Pawn>();
            Map map = null;
            var sw = Stopwatch.StartNew();
            try
            {
                map = GetOrGenerateMapUtility.GetOrGenerateMap(s.Tile, new IntVec3(150, 1, 150), null, extraGenSteps);
                LongEventDrain.Drain("townmaps"); // v0.4 s13 round2: the burst has no frames; pump what the map queued
                g.ms = sw.Elapsed.TotalMilliseconds;
                g.map = map;
                if (map == null) return g;
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                {
                    if (p.Faction != s.Faction) continue;
                    made.Add(p);
                    if (p.RaceProps.Humanlike) g.defenders++;
                    Hediff malnutrition = p.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Malnutrition);
                    if (malnutrition != null && !baseline.Had(p, malnutrition.Severity))
                    {
                        g.malnourished++;
                        g.malnourishedWho += $" {p.LabelShort}{(baseline.Knew(p) ? " (the world's)" : "")}{(Figures.ShouldKeep(p) ? " (a figure)" : "")}";
                    }
                }
                // The beacon is a Royalty def (null without it; ThingsOfDef(null) throws).
                g.landingBeacons = ThingDefOf.ShipLandingBeacon == null ? 0 : map.listerThings.ThingsOfDef(ThingDefOf.ShipLandingBeacon).Count;
                g.stats = TownMaps.Last;
                g.skip = TownMaps.LastSkip;
                g.entries = TownMaps.Entries;
                g.seen = TownMaps.SeenRect;
                if (g.kcsg) g.layout = KcsgCompat.LayoutName();
                Inspect(g, s);
            }
            finally
            {
                g.malnourishedAfterRemoval = Dispose(map, s, baseline, made);
                g.errors = AutoTest.ErrorCount - errorsBefore;
            }
            return g;
        }

        /// <summary>
        /// What the world's pawns were before a town map was generated: which pawns existed, and the malnutrition they had. Vanilla redresses world
        /// pawns into a new map's defenders (and keeps the hediffs it does not clear), and the figures the simulation keeps are never discarded, so
        /// whatever a case did to such a pawn would otherwise be seen by the next case.
        /// </summary>
        internal sealed class PawnBaseline
        {
            private readonly HashSet<Pawn> known = new HashSet<Pawn>();
            private readonly Dictionary<Pawn, float> malnutrition = new Dictionary<Pawn, float>();

            public static PawnBaseline Take()
            {
                var b = new PawnBaseline();
                foreach (Pawn p in Find.WorldPawns.AllPawnsAliveOrDead)
                {
                    b.known.Add(p);
                    Hediff h = p.health?.hediffSet?.GetFirstHediffOfDef(HediffDefOf.Malnutrition);
                    if (h != null) b.malnutrition[p] = h.Severity;
                }
                return b;
            }

            public bool Knew(Pawn p) => known.Contains(p);

            /// <summary>Whether the pawn had malnutrition of at most this severity before the map (so it is not ours).</summary>
            public bool Had(Pawn p, float severity) => malnutrition.TryGetValue(p, out float was) && severity <= was + Eps;

            /// <summary>The malnutrition the pawn has beyond what it had (the severity above its old one; all of it for a pawn that had none).</summary>
            public float Beyond(Pawn p)
            {
                Hediff h = p.health?.hediffSet?.GetFirstHediffOfDef(HediffDefOf.Malnutrition);
                if (h == null) return 0f;
                return malnutrition.TryGetValue(p, out float was) ? Mathf.Max(0f, h.Severity - was) : h.Severity;
            }

            /// <summary>Puts the pawn's malnutrition back as it was (none, if it had none).</summary>
            public void Restore(Pawn p)
            {
                Hediff h = p.health?.hediffSet?.GetFirstHediffOfDef(HediffDefOf.Malnutrition);
                if (!malnutrition.TryGetValue(p, out float severity))
                {
                    if (h != null) p.health.RemoveHediff(h);
                }
                else if (h != null) h.Severity = severity;
                else
                {
                    // The map's removal clears mild malnutrition of its defenders, the pawn's own included.
                    h = HediffMaker.MakeHediff(HediffDefOf.Malnutrition, p);
                    h.Severity = severity;
                    p.health.AddHediff(h);
                }
            }
        }

        /// <summary>
        /// Takes a generated town map away again, with the pawns it made (those the world did not already have), the detection raids it started and the
        /// inhabitants the settlement remembers (so the next generation starts from the same world). The pawns that stay in the world (ones it already
        /// had, and the simulation's figures) get their malnutrition back as it was. Also used by the tour's town shots. Returns how many of the pawns
        /// still had malnutrition beyond their baseline right after the map was removed (before it is put back): none, if the removal cleared the famine's.
        /// </summary>
        internal static int Dispose(Map map, Settlement s, PawnBaseline baseline, List<Pawn> made)
        {
            if (map != null && Current.Game.Maps.Contains(map)) Current.Game.DeinitAndRemoveMap(map, false);
            s.GetComponent<TimedDetectionRaids>()?.ResetCountdown();
            int hungry = 0;
            foreach (Pawn p in made)
                if (!p.Dead && baseline.Beyond(p) > Eps) hungry++;
            foreach (Pawn p in made)
            {
                if (!baseline.Knew(p) && !Figures.ShouldKeep(p))
                {
                    if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                }
                else baseline.Restore(p);
            }
            s.previouslyGeneratedInhabitants.Clear();
            return hungry;
        }

        /// <summary>What the finished map shows, read before it is removed: the buildings of the town, the loot that is still as it was, the hungry defenders.</summary>
        private static void Inspect(Generated g, Settlement s)
        {
            TownMapStats st = g.stats;
            Map map = g.map;
            if (st == null) return;
            var standing = new HashSet<int>();
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
                if (t.Spawned && !t.Destroyed) standing.Add(t.thingIDNumber);
            foreach (int id in st.holderIds)
                if (!standing.Contains(id)) g.holdersLost++;
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial))
            {
                if (t is not Building b || b.Faction != s.Faction || !st.rect.Contains(b.Position)) continue;
                g.buildings++;
                if (b.def.holdsRoof) g.roofHoldersFinal++;
                if (b is Building_Door) g.doorsFinal++;
                g.layoutHash += Gen.HashCombineInt(Gen.HashCombineInt(b.def.shortHash, b.Position.x), b.Position.z);
            }
            var haulables = new Dictionary<int, Thing>();
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)) haulables[t.thingIDNumber] = t;
            foreach (KeyValuePair<int, int> loot in st.lootStacks)
            {
                g.lootThings++;
                if (!haulables.TryGetValue(loot.Key, out Thing t) || !t.Spawned || t.stackCount != loot.Value) g.lootChanged++;
            }
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
            {
                if (!TownMaps.HungryCandidate(p, s.Faction, st.rect)) continue;
                g.hungryCandidates++;
                Hediff h = p.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Malnutrition);
                if (h == null) continue;
                g.hungryHave++;
                g.maxMalnutrition = Mathf.Max(g.maxMalnutrition, h.Severity);
            }
        }

        private static void LogMs(string what, Generated g)
        {
            Log.Message($"{Tag}ms: {what} {g.ms:F0} ms");
            if (g.ms > 3000) Log.Warning($"{Tag}{what} took {g.ms:F0} ms (soft limit 3000)");
        }

        /// <summary>A map that went through our hooks: no errors, parameters set, and the main rect is the town's rect.</summary>
        private static bool Applied(List<string> bad, string what, Generated g)
        {
            LogMs(what, g);
            if (g.map == null)
            {
                bad.Add($"townmap ({what}): no map was generated");
                return false;
            }
            if (g.errors > 0) bad.Add($"townmap ({what}): {g.errors} errors logged while generating");
            if (g.stats == null)
            {
                bad.Add($"townmap ({what}): the parameters were not applied (skip: {g.skip ?? "none"})");
                return false;
            }
            if (g.stats.mainRect != g.stats.rect) bad.Add($"townmap ({what}): the main rect {g.stats.mainRect} is not the town's rect {g.stats.rect}");
            string wantStep = g.kcsg ? "KCSG_Settlement" : "Settlement";
            if (g.stats.genStepDef != wantStep) bad.Add($"townmap ({what}): the step def was {g.stats.genStepDef}, expected {wantStep}");
            if (g.kcsg && g.stats.generator != "kcsg") bad.Add($"townmap ({what}): the generator was {g.stats.generator}, expected kcsg");
            return true;
        }

        /// <summary>A map that went through vanilla's generation: no errors, nothing applied, and a rect of vanilla's 34..38.</summary>
        private static void Vanilla(List<string> bad, string what, Generated g, string skip)
        {
            LogMs(what, g);
            if (g.map == null)
            {
                bad.Add($"townmap ({what}): no map was generated");
                return;
            }
            if (g.errors > 0) bad.Add($"townmap ({what}): {g.errors} errors logged while generating");
            if (g.stats != null) bad.Add($"townmap ({what}): the parameters were applied although the case switches them off");
            if (g.malnourished > 0) bad.Add($"townmap ({what}): {g.malnourished} defenders have malnutrition on a map of vanilla's generation:{g.malnourishedWho}");
            if (g.skip != skip) bad.Add($"townmap ({what}): the skip reason was {g.skip ?? "none"}, expected {skip ?? "none"}");
            if (g.kcsg)
            {
                if (g.seen.IsEmpty) bad.Add($"townmap ({what}): the settlement symbol was never resolved with a rect (a KCSG layout's rect is empty here)");
            }
            else if (g.seen.Width < 34 || g.seen.Width > 38 || g.seen.Height < 34 || g.seen.Height > 38) bad.Add($"townmap ({what}): the rect is {g.seen.Width}x{g.seen.Height}, not vanilla's 34..38");
        }


        /// <summary>
        /// An active town of a non-Empire faction that can be attacked in a test: no map, no quest, nobody of the colony rooted there, no freed captive or parent homed there (friends would change its map), and planned points to check.
        /// Never a <see cref="ReplacedTown"/> (its step is another mod's). The first town <paramref name="prefer"/> accepts; else the first town, or with <paramref name="strict"/> none.
        /// </summary>
        private static CompSettlementLife FindMapFixture(LivingWorldComponent c, bool empire, Func<Faction, bool> prefer = null, bool strict = false, Func<CompSettlementLife, bool> skip = null)
        {
            CompSettlementLife fallback = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                Settlement ts = s.Settlement;
                Faction owner = ts.Faction;
                if (!s.Active || owner == null || (owner == Faction.OfEmpire) != empire || SettlementOps.Protected(ts) || c.ExistingStateFor(owner) == null
                    || c.roots.Exists(r => r.settlementId == ts.ID) || c.figures.Exists(f => (f.role == FigureRole.Freed || f.role == FigureRole.Kin) && f.homeId == ts.ID)) continue;
                if (!empire && TownMaps.PlannedPoints(s) == null) continue;
                if (ReplacedTown(owner) || (skip != null && skip(s))) continue;
                if (prefer == null || prefer(owner)) return s;
                fallback ??= s;
            }
            return strict ? null : fallback;
        }

        /// <summary>VFE Settlers makes its civil settlers' towns in its own gen step (our context opens, the step is skipped): not a fixture for the maps' parameters.</summary>
        internal static bool ReplacedTown(Faction f) =>
            ModsConfig.IsActive(SettlersPackageId) && f?.def?.defName is "SettlerCivil" or "SettlerBandits";

        private const string SettlersPackageId = "oskarpotocki.vanillafactionsexpanded.settlersmodule";

        private static void Maps(List<string> bad, LivingWorldComponent c)
        {
            // On a KCSG folder the suite is the KCSG proof: its fixture is a town whose faction generates with KCSG.
            CompSettlementLife town = FindMapFixture(c, empire: false, prefer: KcsgCompat.Active ? KcsgCompat.Generates : null);
            if (town == null)
            {
                bad.Add("townmap (maps): no active town to generate a map for");
                return;
            }
            var state = new TownState(town);
            try
            {
                Guard(bad, "size and points", () => SizeAndPoints(bad, c, town, state));
                Guard(bad, "state", () => MapState(bad, town, state));
                Guard(bad, "off", () => Off(bad, c, town, state));
                Guard(bad, "quest tags on a map", () => QuestOnMap(bad, c, town));
                Guard(bad, "bare gen step", () => BareGenStep(bad, c, town));
            }
            finally
            {
                state.Restore();
            }
            Guard(bad, "skipped resolver", () => SkippedResolver(bad, c));
            Guard(bad, "empire", () => EmpireTown(bad, c));
            Guard(bad, "aftermath", () => Aftermath(bad, c));
        }

        /// <summary>A healthy town, a depleted hamlet and a city of the same tile: the hamlet's grounds are smaller, its defenders fewer and its loot lower; the city's grounds are not smaller.</summary>
        private static void SizeAndPoints(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state)
        {
            Settlement ts = town.Settlement;
            state.Set(200f, 1f);
            float townPlanned = TownMaps.PlannedPoints(town) ?? -1f, townLoot = TownMaps.PlannedLoot(town);
            Generated healthy = GenerateAndRemove(ts);
            state.Set(30f, 0.2f);
            float hamletPlanned = TownMaps.PlannedPoints(town) ?? -1f, hamletLoot = TownMaps.PlannedLoot(town);
            Generated hamlet = GenerateAndRemove(ts);
            state.Set(600f, 1f);
            float cityPlanned = TownMaps.PlannedPoints(town) ?? -1f;
            Generated city = GenerateAndRemove(ts);
            bool okTown = Applied(bad, "healthy town", healthy), okHamlet = Applied(bad, "depleted hamlet", hamlet), okCity = Applied(bad, "city", city);
            bool kcsg = healthy.kcsg;
            // A KCSG town keeps its layout's own grounds and has no loot scatter: its rect is the layout's, never scaled, and its loot value is 0.
            void KcsgGrounds(string what, TownMapStats st)
            {
                if (st.rect != st.vanillaRect || st.rect.IsEmpty) bad.Add($"townmap ({what}): a KCSG layout's grounds {st.vanillaRect} became {st.rect} (or are empty)");
                if (st.loot != 0f) bad.Add($"townmap ({what}): loot {st.loot:F0} on a KCSG map (it has no loot scatter)");
            }
            if (okTown)
            {
                TownMapStats st = healthy.stats;
                if (kcsg) KcsgGrounds("healthy town", st);
                else
                {
                    if (st.rect != st.vanillaRect) bad.Add($"townmap (healthy town): a town's grounds changed from {st.vanillaRect} to {st.rect}");
                    if (st.vanillaRect.Width < 34 || st.vanillaRect.Width > 38 || st.vanillaRect.Height < 34 || st.vanillaRect.Height > 38) bad.Add($"townmap (healthy town): vanilla's rect is {st.vanillaRect.Width}x{st.vanillaRect.Height}");
                    if (!Near(st.loot, townLoot)) bad.Add($"townmap (healthy town): loot {st.loot:F0}, planned {townLoot:F0}");
                }
                if (!Near(st.points, townPlanned) || !VanillaAccepts(ts, st.points)) bad.Add($"townmap (healthy town): points {st.points:F0}, planned {townPlanned:F0}, in a maker's range: {VanillaAccepts(ts, st.points)}");
            }
            if (okHamlet)
            {
                TownMapStats st = hamlet.stats;
                if (kcsg) KcsgGrounds("depleted hamlet", st);
                else
                {
                    if (st.rect.Width < 20 || st.rect.Width > 27 || st.rect.Height < 20 || st.rect.Height > 27) bad.Add($"townmap (depleted hamlet): the rect is {st.rect.Width}x{st.rect.Height}, expected 20..27");
                    if (!Near(st.loot, hamletLoot)) bad.Add($"townmap (depleted hamlet): loot {st.loot:F0}, planned {hamletLoot:F0}");
                }
                if (!Near(st.points, hamletPlanned) || !VanillaAccepts(ts, st.points)) bad.Add($"townmap (depleted hamlet): points {st.points:F0}, planned {hamletPlanned:F0}, in a maker's range: {VanillaAccepts(ts, st.points)}");
                if (st.strength > 0.7f + Eps) bad.Add($"townmap (depleted hamlet): strength {st.strength:F2} at a garrison of a fifth of the target");
            }
            if (okTown && okHamlet)
            {
                if (kcsg) Log.Message($"{Tag}SKIP (kcsg: layout keeps its grounds, no loot scatter) the hamlet-vs-town rect and loot comparisons");
                else
                {
                    if (hamlet.stats.rect.Width >= healthy.stats.rect.Width || hamlet.stats.rect.Height >= healthy.stats.rect.Height) bad.Add($"townmap (size): the hamlet's rect {hamlet.stats.rect.Width}x{hamlet.stats.rect.Height} is not smaller than the town's {healthy.stats.rect.Width}x{healthy.stats.rect.Height}");
                    if (hamlet.stats.loot >= healthy.stats.loot) bad.Add($"townmap (loot): the hamlet's loot {hamlet.stats.loot:F0} is not lower than the town's {healthy.stats.loot:F0}");
                }
                if (hamlet.stats.points >= healthy.stats.points) bad.Add($"townmap (points): the hamlet's {hamlet.stats.points:F0} points are not fewer than the town's {healthy.stats.points:F0}");
                // The layout is chosen at random for each map and carries its own multiplier: defenders compare only between maps of one layout.
                if (kcsg && healthy.layout != hamlet.layout) Log.Message($"{Tag}SKIP (kcsg: layouts differ, {healthy.layout} and {hamlet.layout}) the hamlet-vs-town defenders comparison");
                else if (hamlet.defenders >= healthy.defenders) bad.Add($"townmap (points): the hamlet has {hamlet.defenders} humanlike defenders, the town {healthy.defenders}");
            }
            if (okCity && kcsg)
            {
                KcsgGrounds("city", city.stats);
                if (okTown && city.stats.points < healthy.stats.points) bad.Add($"townmap (city): {city.stats.points:F0} points are fewer than the town's {healthy.stats.points:F0}");
                if (!Near(city.stats.points, cityPlanned)) bad.Add($"townmap (city): points {city.stats.points:F0}, planned {cityPlanned:F0}");
                Log.Message($"{Tag}SKIP (kcsg: layout keeps its grounds, no loot scatter) the city margin check");
            }
            else if (okCity)
            {
                TownMapStats st = city.stats;
                bool grew = st.rect != st.vanillaRect;
                if (st.rect.Width < st.vanillaRect.Width || st.rect.Height < st.vanillaRect.Height || st.rect.Width > 49 || st.rect.Height > 49) bad.Add($"townmap (city): the rect is {st.rect.Width}x{st.rect.Height} from {st.vanillaRect.Width}x{st.vanillaRect.Height}");
                if (grew && (!new CellRect(10, 10, 130, 130).Contains(st.rect.Min) || !new CellRect(10, 10, 130, 130).Contains(st.rect.Max))) bad.Add($"townmap (city): the rect {st.rect} leaves the map's margin");
                if (okTown && st.points < healthy.stats.points) bad.Add($"townmap (city): {st.points:F0} points are fewer than the town's {healthy.stats.points:F0}");
                if (!Near(st.points, cityPlanned)) bad.Add($"townmap (city): points {st.points:F0}, planned {cityPlanned:F0}");
                Log.Message($"{Tag}city grounds {(grew ? "expanded" : "kept at the vanilla size (did not fit)")}: {st.vanillaRect.Width}x{st.vanillaRect.Height} -> {st.rect.Width}x{st.rect.Height}");
            }
            Log.Message($"{Tag}defenders: town {healthy.defenders} ({healthy.stats?.points:F0} points), hamlet {hamlet.defenders} ({hamlet.stats?.points:F0}), city {city.defenders} ({city.stats?.points:F0})");
        }

        /// <summary>
        /// The state post pass on real maps of one town (200 people, a full garrison): a sacked, starving town (scars, food thinned, loot untouched, roof
        /// holders and doors all there, hungry defenders) twice for determinism; a healthy one (nothing changed); a scar that has faded; and the loot hook
        /// missing (nothing thinned).
        /// </summary>
        private static void MapState(List<string> bad, CompSettlementLife town, TownState state)
        {
            Settlement ts = town.Settlement;
            LivingWorldTuningDef t = Tuning.T;
            CommodityDef food = LWDefOf.LW_Food;
            var skips = new List<string>();

            state.Set(200f, 1f);
            state.Sacked(daysAgo: 1f, severity: 1f, famine: 10, foodShare: 0.1f);
            float foodScale = TownMaps.StockScale(town, food, famine: true);
            Generated sacked = GenerateAndRemove(ts);
            Generated again = GenerateAndRemove(ts);

            state.Set(200f, 1f);
            state.Healthy();
            Generated healthy = GenerateAndRemove(ts);

            // A commodity at half the normal share (not food: it is the one the famine cuts again) loses about half of its value, in proportion.
            CommodityDef under = null;
            float underValue = 0f;
            if (healthy.stats != null)
                foreach (KeyValuePair<CommodityDef, (int countBefore, float valueBefore, int countAfter, float valueAfter)> pair in healthy.stats.byCommodity)
                    if (pair.Key != food && pair.Value.valueBefore > underValue)
                    {
                        under = pair.Key;
                        underValue = pair.Value.valueBefore;
                    }
            Generated thinned = null;
            float underScale = 0f;
            if (under != null)
            {
                state.Set(200f, 1f);
                state.Healthy();
                town.stock[under.index] = 0.5f * t.townStockNormal * town.TargetStock(under);
                underScale = TownMaps.StockScale(town, under, famine: false);
                thinned = GenerateAndRemove(ts);
            }

            // A scar that has run its course shows nothing.
            town.sackedTicks = SimClock.Now - 70 * GenDate.TicksPerDay;
            town.sackSeverity = 1f;
            Generated faded = GenerateAndRemove(ts);

            // The loot hook missing: the stockpiles are left alone rather than risk thinning the loot.
            state.Sacked(daysAgo: 1f, severity: 1f, famine: 10, foodShare: 0.1f);
            TownMaps.TestLootHookOff = true;
            Generated noHook;
            try
            {
                noHook = GenerateAndRemove(ts);
            }
            finally
            {
                TownMaps.TestLootHookOff = false;
            }

            // The hook is there, but its prefix does not see this map's loot scatter (another resolver, a prefix that skips ours): same.
            TownMaps.TestLootBeforeNull = true;
            Generated noRun;
            try
            {
                noRun = GenerateAndRemove(ts);
            }
            finally
            {
                TownMaps.TestLootBeforeNull = false;
            }

            if (Applied(bad, "sacked and starving town", sacked))
            {
                TownMapStats st = sacked.stats;
                if (st.thinSkip != null) bad.Add($"townmap (sacked): the stockpiles were not looked at ({st.thinSkip})");
                if (st.scar < 0.99f) bad.Add($"townmap (sacked): the scar of an attack a day ago is {st.scar:F2}, expected 1");
                if (st.ash <= 0) bad.Add("townmap (sacked): no ash on the grounds of a town just sacked");
                if (st.destroyed <= 0) bad.Add("townmap (sacked): no building destroyed in a town just sacked");
                if (st.roofHoldersBefore == 0) bad.Add("townmap (sacked): the town has no walls, doors or columns, so the roof case proves nothing");
                if (st.roofHoldersBefore != st.roofHoldersAfter) bad.Add($"townmap (sacked): roof holders {st.roofHoldersBefore} before the scars, {st.roofHoldersAfter} after");
                if (st.doorsBefore != st.doorsAfter) bad.Add($"townmap (sacked): doors {st.doorsBefore} before the scars, {st.doorsAfter} after");
                // Every roof holder and door the post pass saw is still standing on the finished map (later gen steps may add more, so the totals are only logged).
                if (sacked.holdersLost > 0) bad.Add($"townmap (sacked): {sacked.holdersLost} of the {st.holderIds.Count} roof holders and doors the post pass saw are gone from the finished map");
                if (!Thinned(bad, "sacked", st, food, foodScale)) Skip(skips, "sacked: no food in the stockpiles of this map, so the food share was not checked");
                if (st.loot > 0f && sacked.lootThings == 0) bad.Add($"townmap (sacked): a loot value of {st.loot:F0} but no loot thing was recorded");
                if (sacked.lootChanged > 0) bad.Add($"townmap (sacked): {sacked.lootChanged} of {sacked.lootThings} loot things were removed or had their stack changed");
                if (sacked.malnourishedAfterRemoval > 0) bad.Add($"townmap (sacked): {sacked.malnourishedAfterRemoval} defenders still had the famine's malnutrition after the map was removed (they go to the world)");
                if (sacked.hungryCandidates == 0) Skip(skips, "sacked: no defender can be hungry on this map, so the hunger was not checked");
                else
                {
                    if (sacked.hungryHave != sacked.hungryCandidates) bad.Add($"townmap (sacked): {sacked.hungryHave} of {sacked.hungryCandidates} defenders have malnutrition");
                    if (sacked.maxMalnutrition > t.townMalnutritionMax + Eps) bad.Add($"townmap (sacked): malnutrition {sacked.maxMalnutrition:F3} above the cap {t.townMalnutritionMax}");
                    if (sacked.maxMalnutrition < TownMaps.HungerSeverity(10) - Eps) bad.Add($"townmap (sacked): malnutrition {sacked.maxMalnutrition:F3}, expected {TownMaps.HungerSeverity(10):F3} after 10 days of famine");
                }
                Log.Message($"{Tag}sacked: scar {st.scar:F2}, destroyed {st.destroyed}, damaged {st.damaged}, weakened {st.weakened}, ash {st.ash}, rubble {st.rubble}, burned {st.burned}, " +
                            $"roof holders {st.roofHoldersBefore}/{st.roofHoldersAfter} (finished map {sacked.roofHoldersFinal}), doors {st.doorsBefore}/{st.doorsAfter} (finished map {sacked.doorsFinal}), items {st.itemsRemoved}/{st.itemsBefore} removed, " +
                            $"stockpile {st.stockpileValueBefore:F0} -> {st.stockpileValueAfter:F0}, loot {sacked.lootThings} things, hungry {sacked.hungryHave}/{sacked.hungryCandidates}");
            }

            // Same state, same tile: the same map (the items are logged only: stockpile contents come out of the generators' own random draws).
            if (Applied(bad, "sacked and starving town again", again) && sacked.stats != null)
            {
                TownMapStats a = sacked.stats, b = again.stats;
                if (sacked.kcsg)
                {
                    // KCSG lays its settlements out with an unseeded System.Random: two maps of one tile differ in layout, buildings and so in what the scars touch.
                    // What the town's state decides is still the same: the points and the scar.
                    if (a.points != b.points || a.scar != b.scar) bad.Add($"townmap (determinism): points {a.points:F1} and scar {a.scar:F2}, then {b.points:F1} and {b.scar:F2}");
                    Log.Message($"{Tag}SKIP (kcsg: its layouts are not seeded) the determinism of the rect, the buildings and the scars: {sacked.buildings} then {again.buildings} buildings ({sacked.layout}, {again.layout})");
                }
                else
                {
                    if (a.rect != b.rect) bad.Add($"townmap (determinism): the rect was {a.rect}, then {b.rect}");
                    if (sacked.buildings != again.buildings) bad.Add($"townmap (determinism): {sacked.buildings} buildings, then {again.buildings}");
                    if (sacked.layoutHash != again.layoutHash) bad.Add("townmap (determinism): the buildings' defs and positions differ between the two generations");
                    if (a.destroyed != b.destroyed || a.damaged != b.damaged || a.ash != b.ash || a.burned != b.burned)
                        bad.Add($"townmap (determinism): destroyed/damaged/ash/burned {a.destroyed}/{a.damaged}/{a.ash}/{a.burned}, then {b.destroyed}/{b.damaged}/{b.ash}/{b.burned}");
                }
                Log.Message($"{Tag}determinism: {sacked.buildings} buildings, items {a.itemsBefore} then {b.itemsBefore}");
            }

            if (Applied(bad, "healthy stores", healthy))
            {
                TownMapStats st = healthy.stats;
                if (st.thinSkip != null) bad.Add($"townmap (healthy): the stockpiles were not looked at ({st.thinSkip})");
                if (st.itemsRemoved != 0) bad.Add($"townmap (healthy): {st.itemsRemoved} stockpile things were removed with the stores at the normal share");
                if (Math.Abs(st.stockpileValueBefore - st.stockpileValueAfter) > 0.01f) bad.Add($"townmap (healthy): the stockpile went from {st.stockpileValueBefore:F0} to {st.stockpileValueAfter:F0}");
                if (st.scar != 0f || st.ash != 0 || st.destroyed != 0 || st.burned != 0) bad.Add($"townmap (healthy): scar {st.scar:F2}, ash {st.ash}, destroyed {st.destroyed}, burned {st.burned} for a town never attacked");
                if (st.hungry != 0 || healthy.hungryHave != 0) bad.Add($"townmap (healthy): {st.hungry} defenders were given malnutrition ({healthy.hungryHave} have it)");
                if (st.roofHoldersBefore != st.roofHoldersAfter || st.doorsBefore != st.doorsAfter) bad.Add("townmap (healthy): roof holders or doors changed");
                if (healthy.holdersLost > 0) bad.Add($"townmap (healthy): {healthy.holdersLost} roof holders or doors are gone from the finished map");
                Log.Message($"{Tag}healthy: stockpile {st.stockpileValueBefore:F0} -> {st.stockpileValueAfter:F0}, {st.itemsBefore} things, {healthy.buildings} buildings");
            }

            // Monotone only: the sacked town has a scar and the healthy one none. Rect and points are the params cases' business.
            if (sacked.stats != null && healthy.stats != null && !(sacked.stats.scar > healthy.stats.scar)) bad.Add($"townmap (state): scar {sacked.stats.scar:F2} of the sacked town is not above the healthy town's {healthy.stats.scar:F2}");

            if (thinned != null && Applied(bad, "commodity under the normal share", thinned))
            {
                TownMapStats st = thinned.stats;
                if (st.thinSkip != null) bad.Add($"townmap (thinning): the stockpiles were not looked at ({st.thinSkip})");
                // The scale is a half; each stack is rounded at random, so the value kept lies between the roundings of its stacks, around that half.
                else if (!Thinned(bad, $"thinning of {under.defName}", st, under, underScale))
                    Skip(skips, $"thinning: {under.defName} is not in the stockpiles of the second map (their contents are random), so its proportional thinning was not checked");
            }
            else if (thinned == null) Skip(skips, "thinning: no non-food commodity in the stockpiles of the healthy map, so the proportional thinning was not checked");

            if (Applied(bad, "faded scar", faded))
            {
                TownMapStats st = faded.stats;
                if (st.scar != 0f || st.ash != 0 || st.destroyed != 0 || st.burned != 0) bad.Add($"townmap (fade): 70 days after the attack scar {st.scar:F2}, ash {st.ash}, destroyed {st.destroyed}, burned {st.burned}");
            }

            if (Applied(bad, "loot hook missing", noHook))
            {
                TownMapStats st = noHook.stats;
                if (st.thinSkip != "no loot hook" || st.itemsRemoved != 0 || st.itemsBefore != 0) bad.Add($"townmap (no loot hook): skip '{st.thinSkip ?? "none"}', {st.itemsRemoved}/{st.itemsBefore} things looked at or removed");
            }

            if (noRun.kcsg) Skip(skips, "loot hook did not run: a KCSG map has no loot scatter, so there is no loot value to lose track of");
            else if (Applied(bad, "loot hook did not run", noRun))
            {
                TownMapStats st = noRun.stats;
                if (st.loot <= 0f) bad.Add("townmap (loot hook did not run): no loot value was set, so the case proves nothing");
                if (st.thinSkip != "loot hook did not run" || st.itemsRemoved != 0 || st.itemsBefore != 0) bad.Add($"townmap (loot hook did not run): skip '{st.thinSkip ?? "none"}', {st.itemsRemoved}/{st.itemsBefore} things looked at or removed");
                if (noRun.lootThings != 0) bad.Add($"townmap (loot hook did not run): {noRun.lootThings} loot things recorded although the prefix recorded nothing");
            }

            if (skips.Count > 0) Log.Warning($"{Tag}SKIPPED {skips.Count} checks of the state cases: {string.Join("; ", skips)}");
            if (KcsgCompat.Active) kcsgSkips += skips.Count; // the generator-aware skips of the state cases count in the KCSG tally
        }

        private static void Skip(List<string> skips, string what)
        {
            skips.Add(what);
            Log.Message($"{Tag}SKIP {what}");
        }

        /// <summary>
        /// The thinning of one commodity on a map: the stack rounding bounds enclose the share the scale asks for, and the value left lies between them.
        /// False when the commodity is not in the stockpiles.
        /// </summary>
        internal static bool Thinned(List<string> bad, string what, TownMapStats st, CommodityDef commodity, float scale)
        {
            if (!st.byCommodity.TryGetValue(commodity, out var e) || e.valueBefore <= 0f || !st.afterBounds.TryGetValue(commodity, out var bounds)) return false;
            float want = scale * e.valueBefore;
            if (want < bounds.low - 0.01f || want > bounds.high + 0.01f)
                bad.Add($"townmap ({what}): the share {scale:F2} of {e.valueBefore:F0} is {want:F1}, outside what the stacks' rounding allows ({bounds.low:F1}..{bounds.high:F1})");
            if (e.valueAfter < bounds.low - 0.01f || e.valueAfter > bounds.high + 0.01f)
                bad.Add($"townmap ({what}): value {e.valueBefore:F0} -> {e.valueAfter:F0}, outside the rounding bounds {bounds.low:F1}..{bounds.high:F1} of the share {scale:F2}");
            Log.Message($"{Tag}{what}: {commodity.defName} {e.countBefore} -> {e.countAfter} units, value {e.valueBefore:F0} -> {e.valueAfter:F0} (ratio {e.valueAfter / e.valueBefore:F2}, scale {scale:F2}, bounds {bounds.low:F0}..{bounds.high:F0})");
            return true;
        }

        /// <summary>The setting off, and a save prepared for removal (which turns it off for the save): no context, vanilla's rect, and no state shown (the town is sacked and starving).</summary>
        private static void Off(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state)
        {
            state.Set(200f, 1f);
            state.Sacked(daysAgo: 1f, severity: 1f, famine: 10, foodShare: 0.1f);
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool was = stored.townMaps;
            stored.townMaps = false;
            try
            {
                Vanilla(bad, "town maps off", GenerateAndRemove(town.Settlement), "setting");
            }
            finally
            {
                stored.townMaps = was;
            }
            bool prepared = c.preparedForRemoval;
            c.preparedForRemoval = true;
            try
            {
                Vanilla(bad, "prepared for removal", GenerateAndRemove(town.Settlement), "setting");
            }
            finally
            {
                c.preparedForRemoval = prepared;
            }
        }

        /// <summary>A tag of a quest that does not exist leaves the town eligible; a live quest that names a settlement keeps it out.</summary>
        private static void QuestOnMap(List<string> bad, LivingWorldComponent c, CompSettlementLife town)
        {
            Settlement ts = town.Settlement;
            int id = 900000;
            while (Find.QuestManager.QuestsListForReading.Exists(q => q.id == id)) id++;
            List<string> original = ts.questTags;
            ts.questTags = new List<string>(original ?? new List<string>()) { $"Quest{id}.settlement" };
            try
            {
                if (SettlementOps.QuestRelated(ts) || SettlementOps.Protected(ts) || !TownMaps.Eligible(ts)) bad.Add("townmap (quest tags): a stale tag still ties the town to a quest");
                Applied(bad, "stale quest tag", GenerateAndRemove(ts));
            }
            finally
            {
                ts.questTags = original;
            }
            int tagged = 0;
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (s.questTags.NullOrEmpty()) continue;
                tagged++;
                foreach (string tag in s.questTags)
                    foreach (Quest q in Find.QuestManager.QuestsListForReading)
                        if (!q.Historical && tag.StartsWith($"Quest{q.id}.", StringComparison.Ordinal) && (!SettlementOps.QuestRelated(s) || TownMaps.Eligible(s)))
                            bad.Add($"townmap (quest tags): {s.LabelCap} is named by the live quest {q.id} but is not kept out");
            }
            Log.Message($"{Tag}quest tags: {tagged} tagged settlements in the world");
        }

        /// <summary>A gen step with no def, as the abandoned colony mutator builds it (order 500, after the town's own at 400).</summary>
        private static GenStepWithParams BareStep(Faction other) =>
            new GenStepWithParams(new GenStepDef { defName = "LW_TestBareSettlement", order = 500f, genStep = new GenStep_Settlement { generatePawns = false, overrideFaction = other, count = 1, warnOnFail = false } }, default);

        /// <summary>
        /// A second gen step with no def (the abandoned colony mutator's kind) next to the town's own: the town's stats come from its own run only,
        /// and the second is refused for having no def (checked only if its scatterer found a place to run).
        /// </summary>
        private static void BareGenStep(List<string> bad, LivingWorldComponent c, CompSettlementLife town)
        {
            Settlement ts = town.Settlement;
            Faction other = c.factionStates.Select(fs => fs.faction).FirstOrDefault(f => f != null && f != ts.Faction && !f.IsPlayer && !f.defeated && f != Faction.OfEmpire);
            if (other == null)
            {
                Log.Message(Tag + "no second faction for the bare gen step case (skipped)");
                return;
            }
            TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
            Generated g = GenerateAndRemove(ts, new[] { BareStep(other) });
            if (!Applied(bad, "bare gen step", g)) return;
            if (g.entries >= 2)
            {
                if (g.skip != "def null") bad.Add($"townmap (bare gen step): the second step ran and was skipped for '{g.skip ?? "none"}', expected 'def null'");
                // The aftermath's record survives the second step: the removal found one ('none' is no record; a charge or a skip with a reason means it was there).
                (int id, string skip, float _, float _) = TownMaps.LastAftermath;
                if (id != ts.ID || skip == "none") bad.Add($"townmap (bare gen step): the second step erased the town's record (the removal was '{skip}', town {id})");
            }
            else Log.Message($"{Tag}bare gen step found no place to run (SKIP of the skip reason; entries {g.entries})");
        }

        /// <summary>Another mod skipping the resolver: the context opens, nothing is applied (no scars, thinning or hunger either, the town being sacked and starving), vanilla's rect stands and nothing logs an error.</summary>
        private static void SkippedResolver(List<string> bad, LivingWorldComponent c)
        {
            // Its own fixture: a town vanilla generates (a KCSG town's symbol is another resolver, which the switch does not cover).
            CompSettlementLife town = FindMapFixture(c, empire: false, prefer: f => !KcsgCompat.Generates(f), strict: true);
            if (town == null)
            {
                Log.Message($"{Tag}SKIP (kcsg: no vanilla-generated town) the skipped resolver case");
                return;
            }
            var state = new TownState(town);
            try
            {
                SkippedResolver(bad, town, state);
            }
            finally
            {
                state.Restore();
            }
        }

        private static void SkippedResolver(List<string> bad, CompSettlementLife town, TownState state)
        {
            state.Set(200f, 1f);
            state.Sacked(daysAgo: 1f, severity: 1f, famine: 10, foodShare: 0.1f);
            // An older map's record: this generation applies nothing, so it records nothing and forgets the old one (the removal finds none, and charges nothing).
            float mapGarrison = town.mapGarrison;
            int mapDefenders = town.mapDefenders, mapFactionId = town.mapFactionId;
            town.mapGarrison = 50f;
            town.mapDefenders = 3;
            town.mapFactionId = town.Settlement.Faction.loadID;
            TownMaps.TestSkipResolve = true;
            try
            {
                TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                Vanilla(bad, "skipped resolver", GenerateAndRemove(town.Settlement), null);
                (int id, string skip, float _, float _) = TownMaps.LastAftermath;
                if (id != town.Settlement.ID || skip != "none") bad.Add($"townmap (skipped resolver): the removal after a stale record was '{skip ?? "a charge"}' (town {id}), expected 'none'");
            }
            finally
            {
                TownMaps.TestSkipResolve = false;
                town.mapGarrison = mapGarrison;
                town.mapDefenders = mapDefenders;
                town.mapFactionId = mapFactionId;
            }
        }

        /// <summary>An Empire town (Royalty only): its grounds are never resized, its landing pad is there and nothing logs an error.</summary>
        private static void EmpireTown(List<string> bad, LivingWorldComponent c)
        {
            if (!ModsConfig.RoyaltyActive || Faction.OfEmpire == null)
            {
                Log.Message(Tag + "no Royalty: Empire case skipped");
                return;
            }
            CompSettlementLife town = FindMapFixture(c, empire: true);
            if (town == null)
            {
                Log.Message(Tag + "no active Empire town for the Empire case (skipped)");
                return;
            }
            var state = new TownState(town);
            try
            {
                state.Set(600f, 1f);
                Generated g = GenerateAndRemove(town.Settlement);
                if (!Applied(bad, "empire city", g)) return;
                if (g.stats.rect != g.stats.vanillaRect) bad.Add($"townmap (empire): the grounds were resized from {g.stats.vanillaRect} to {g.stats.rect}");
                if (g.landingBeacons == 0)
                {
                    // A KCSG layout puts beacons in some rooms only, and picks its rooms at random.
                    if (g.kcsg) Log.Message($"{Tag}SKIP (kcsg: layout {g.layout} has no landing beacon; its rooms are chosen at random) the Empire landing pad");
                    else bad.Add("townmap (empire): no landing pad on the map");
                }
            }
            finally
            {
                state.Restore();
            }
        }

        // ---- Aftermath: what the colony's raid on a town's map leaves of the town ----

        /// <summary>One case of the aftermath, logged as PASS or FAIL by name (the unit cases in every plan, the map cases in "townmaps").</summary>
        private static void AftermathCase(List<string> bad, string name, Action test) => AftermathCase(bad, name, () =>
        {
            test();
            return true;
        });

        /// <summary>As above for a case that may not run (returns false: logged as SKIP, never PASS).</summary>
        private static void AftermathCase(List<string> bad, string name, Func<bool> test)
        {
            int before = bad.Count;
            bool ran = true;
            Guard(bad, "aftermath " + name, () => ran = test());
            Log.Message($"{Tag}aftermath {name}: {(bad.Count != before ? "FAIL" : ran ? "PASS" : "SKIP")}");
        }

        private static void AftermathFail(List<string> bad, string name, string what) => bad.Add($"townmap (aftermath {name}): {what}");

        /// <summary>The words of the chronicle line change at 0.6 and 0.85, whatever the threshold.</summary>
        private static void AftermathWords(List<string> bad)
        {
            (float lost, string key)[] words = { (0.3f, "LW_Aftermath_Few"), (0.59f, "LW_Aftermath_Few"), (0.6f, "LW_Aftermath_Many"), (0.84f, "LW_Aftermath_Many"), (0.85f, "LW_Aftermath_Most"), (1f, "LW_Aftermath_Most") };
            foreach ((float lost, string key) in words)
                if (TownMaps.LostWord(lost) != key.Translate().Resolve()) AftermathFail(bad, "words", $"{lost:F2} of the defenders lost is not '{key}'");
        }

        /// <summary>
        /// The comp's three record fields through the real <c>PostExposeData</c> into a fresh comp (written, read back), and a comp saved without them (an old save) reads
        /// as no record. Distinct non-default values: dropping any one scribe line fails. (Case-local; the plan's halfway reload does not hold a map open.)
        /// </summary>
        private static bool AftermathPersistence(List<string> bad)
        {
            if (Scribe.mode != LoadSaveMode.Inactive)
            {
                Log.Message(Tag + "a Scribe session is open, aftermath persistence skipped");
                return false;
            }
            string dir = Path.Combine(Path.GetTempPath(), "lw-aftermath-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string written = Path.Combine(dir, "written.xml"), old = Path.Combine(dir, "old.xml");
                var a = new CompSettlementLife { mapGarrison = 37.5f, mapDefenders = 12, mapFactionId = 42 };
                Scribe.saver.InitSaving(written, "Block");
                try
                {
                    Scribe.EnterNode("life");
                    a.PostExposeData();
                    Scribe.ExitNode();
                }
                finally
                {
                    Scribe.saver.FinalizeSaving();
                }
                CompSettlementLife b = ReadLife(bad, written);
                if (b != null && (!Near(b.mapGarrison, 37.5f) || b.mapDefenders != 12 || b.mapFactionId != 42))
                    AftermathFail(bad, "persistence", $"saved 37.5/12/42, read back {b.mapGarrison:F1}/{b.mapDefenders}/{b.mapFactionId}");
                File.WriteAllText(old, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Block><life><lw_population>3</lw_population></life></Block>");
                CompSettlementLife o = ReadLife(bad, old);
                if (o != null && (!Near(o.mapGarrison, -1f) || o.mapDefenders != 0 || o.mapFactionId != -1))
                    AftermathFail(bad, "persistence", $"a comp saved without the keys reads {o.mapGarrison:F1}/{o.mapDefenders}/{o.mapFactionId}, expected -1/0/-1");
                return true;
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }

        private static CompSettlementLife ReadLife(List<string> bad, string file)
        {
            var life = new CompSettlementLife();
            Scribe.loader.InitLoading(file);
            try
            {
                if (!Scribe.EnterNode("life"))
                {
                    AftermathFail(bad, "persistence", "the comp's node is not in the file");
                    return null;
                }
                life.PostExposeData();
                Scribe.ExitNode();
            }
            finally
            {
                Scribe.loader.FinalizeLoading();
            }
            return life;
        }

        /// <summary>A town's map held open for a case: the defenders it was generated with, and the ones the case may take down (never the world's pawns, figures or the leader).</summary>
        private sealed class RaidMap
        {
            public Settlement town;
            public CompSettlementLife life;
            public Faction faction;
            public Map map;
            public PawnBaseline baseline;
            public readonly List<Pawn> made = new List<Pawn>(), victims = new List<Pawn>(), kept = new List<Pawn>();
            public int defenders;
            /// <summary>The garrison the map was generated with.</summary>
            public float record;
            public bool closed;
        }

        /// <summary>A map of the town (a full garrison, 200 people, no scar or famine, prosperity 0.5) with its record read: it must be what this case counted (the garrison less the friends' cut, <paramref name="expectedCut"/>).</summary>
        private static RaidMap OpenRaid(List<string> bad, string name, CompSettlementLife town, TownState state, IEnumerable<GenStepWithParams> extraGenSteps = null, float expectedCut = 0f, int minDefenders = 4)
        {
            state.Set(200f, 1f);
            state.Healthy();
            town.prosperity = 0.5f;
            // The record is the garrison less the friends' cut (none: the garrison itself).
            var r = new RaidMap { town = town.Settlement, life = town, faction = town.Settlement.Faction, baseline = PawnBaseline.Take(), record = town.garrison * (1f - expectedCut) };
            ResetStaleKcsgLayout();
            try
            {
                r.map = GetOrGenerateMapUtility.GetOrGenerateMap(r.town.Tile, new IntVec3(150, 1, 150), null, extraGenSteps);
                LongEventDrain.Drain("townmaps"); // v0.4 s13 round2: the burst has no frames; pump what the map queued
                if (r.map == null) AftermathFail(bad, name, "no map was generated");
                else
                    foreach (Pawn p in r.map.mapPawns.AllPawnsSpawned)
                    {
                        if (p.Faction != r.faction) continue;
                        r.made.Add(p);
                        if (!p.RaceProps.Humanlike || p.Dead || p.IsPrisoner || p.GuestStatus != null) continue;
                        r.defenders++;
                        (!r.baseline.Knew(p) && !Figures.ShouldKeep(p) && p != r.faction.leader ? r.victims : r.kept).Add(p);
                    }
                if (r.map != null)
                {
                    // A case that accepts an empty garrison expects the game to leave no garrison record.
                    float expectedRecord = minDefenders == 0 && r.defenders == 0 ? -1f : r.record;
                    if (!Near(town.mapGarrison, expectedRecord) || town.mapDefenders != r.defenders || town.mapFactionId != r.faction.loadID)
                        AftermathFail(bad, name, $"the record is {town.mapGarrison:F1}/{town.mapDefenders}/{town.mapFactionId}, expected {expectedRecord:F1}/{r.defenders}/{r.faction.loadID} from the generated map");
                    else if (r.defenders < minDefenders) AftermathFail(bad, name, $"the map has {r.defenders} defenders: too few for the case (fixture)");
                    else return r;
                }
            }
            catch
            {
                CloseRaid(r);
                throw;
            }
            CloseRaid(r);
            return null;
        }

        /// <summary>The real removal of the map (the aftermath runs in its prefix), with the pawns it made taken away again.</summary>
        private static void CloseRaid(RaidMap r)
        {
            if (r.closed) return;
            r.closed = true;
            Dispose(r.map, r.town, r.baseline, r.made);
        }

        /// <summary>Takes down <paramref name="count"/> of the case's victims (killed, or beaten until downed); how many of them are dead, downed or gone at the end, by the case's own count.</summary>
        private static int TakeDown(RaidMap r, int count, bool kill)
        {
            int n = 0;
            foreach (Pawn p in r.victims.Take(count))
            {
                if (kill) p.Kill(null);
                else HealthUtility.DamageUntilDowned(p, allowBleedingWounds: false);
                if (p.Dead || p.Downed || !p.Spawned) n++;
            }
            // The fall of half the garrison can send the rest fleeing (vanilla panic, RaidMorale), and a fleeing pawn is no threat: the town would read as
            // defeated, which is not the case under test. The survivors stand their ground.
            foreach (Pawn p in r.map.mapPawns.SpawnedPawnsInFaction(r.faction))
                if (!p.Dead && !p.Downed && p.InMentalState && p.MentalStateDef == MentalStateDefOf.PanicFlee) p.MentalState.RecoverFromState();
            return n;
        }

        /// <summary>Why each of the faction's standing humanlikes on the map is no active threat (fixture failures).</summary>
        private static string NoThreatWhy(RaidMap r)
        {
            var why = new List<string>();
            foreach (Pawn p in r.map.mapPawns.SpawnedPawnsInFaction(r.faction))
            {
                if (!p.RaceProps.Humanlike || p.Dead || p.Downed || GenHostility.IsActiveThreatToPlayer(p, true)) continue;
                why.Add(!p.HostileTo(Faction.OfPlayer) ? "not hostile" : p.InMentalState ? p.MentalStateDef.defName : !p.Awake() ? "asleep"
                    : p.ThreatDisabled(null) ? "threat disabled" : "other");
            }
            return why.Count == 0 ? "" : " (no threat: " + string.Join(", ", why.GroupBy(w => w).Select(g => $"{g.Key} x{g.Count()}")) + ")";
        }

        /// <summary>What the removal should leave: the garrison now, less the share lost of the garrison the map was generated with, never more than the town has.</summary>
        private static float AfterRaid(float garrison, float record, float lost) => garrison - Math.Min(garrison, record * lost);

        private static bool Near01(float a, float b) => Math.Abs(a - b) < 0.01f;

        private static int RaidEntries(LivingWorldComponent c, int lastId) =>
            c.chronicle.entries.Count(e => e.id > lastId && e.def == LWChronicleDefOf.LW_ColonyRaidedTown);

        /// <summary>A hostile town of its own faction at war with nobody for a case, and a colonist to take the home news: the same fixture every case of the aftermath shares.</summary>
        private static void Aftermath(List<string> bad, LivingWorldComponent c)
        {
            CompSettlementLife town = FindMapFixture(c, empire: false, prefer: f => f.def.permanentEnemy);
            if (town == null)
            {
                bad.Add("townmap (aftermath): no active town to generate a map for");
                return;
            }
            Settlement ts = town.Settlement;
            Faction faction = ts.Faction, player = Faction.OfPlayer;
            FactionRelation toPlayer = faction.RelationWith(player), fromPlayer = player.RelationWith(faction);
            FactionRelationKind kindTo = toPlayer.kind, kindFrom = fromPlayer.kind;
            int goodwillTo = toPlayer.baseGoodwill, goodwillFrom = fromPlayer.baseGoodwill;
            bool hostile = faction.HostileTo(player);
            // The relation is set field by field, never through Notify_RelationKindChanged (it destroys sites, makes prisoners and removes ships for good): the sites stay as they were.
            int sites = Find.WorldObjects.Sites.Count(site => site.Faction == faction);
            var state = new TownState(town);
            float mapGarrison = town.mapGarrison;
            int mapDefenders = town.mapDefenders, mapFactionId = town.mapFactionId, lastId = c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
            bool prepared = c.preparedForRemoval;
            Pawn colonist = Find.Maps.Where(m => m.IsPlayerHome).SelectMany(m => m.mapPawns.FreeColonistsSpawned).FirstOrDefault(p => p.needs?.mood != null);
            var root = new PawnRoot { pawn = colonist, settlementId = ts.ID, settlementName = ts.Label, factionId = faction.loadID };
            ThoughtDef plundered = LWThoughtDefOf.LW_HomePlundered;
            // The colonist's own home-plundered memories, put back as they were (age and all) once the cases are done.
            List<Thought_Memory> memories = colonist == null ? new List<Thought_Memory>() : colonist.needs.mood.thoughts.memories.Memories.Where(m => m.def == plundered).ToList();
            try
            {
                if (!hostile) SetRaidRelation(faction, player, FactionRelationKind.Hostile, -80);
                if (!faction.HostileTo(player))
                {
                    bad.Add("townmap (aftermath): the town's faction could not be made hostile to the colony");
                    return;
                }
                if (colonist == null) bad.Add("townmap (aftermath): no colonist on a home map to take the home news (the main case needs one)");
                else
                {
                    c.roots.Add(root);
                    foreach (Thought_Memory m in memories) colonist.needs.mood.thoughts.memories.RemoveMemory(m);
                }
                AftermathCase(bad, "main", () => RaidMain(bad, c, town, state, colonist, plundered));
                AftermathCase(bad, "probes", () => RaidProbes(bad, c, town, state, player));
                AftermathCase(bad, "all down", () => RaidAllDown(bad, c, town, state));
                AftermathCase(bad, "control 10%", () => RaidControl(bad, c, town, state));
                AftermathCase(bad, "downed", () => RaidDowned(bad, c, town, state));
                AftermathCase(bad, "bare step", () => RaidBareStep(bad, c, town, state));
                FriendsCases(bad, c, town, state, colonist);
                AftermathCase(bad, "siege waits for the assault map", () => SiegeWaits(bad, c, town, state));
                AftermathCase(bad, "siege relief end", () => SiegeReliefEnd(bad, c, town, state));
            }
            finally
            {
                c.roots.Remove(root);
                if (colonist != null)
                {
                    colonist.needs.mood.thoughts.memories.RemoveMemoriesOfDef(plundered);
                    colonist.needs.mood.thoughts.memories.Memories.AddRange(memories);
                }
                c.preparedForRemoval = prepared;
                if (ts.Faction != faction) ts.SetFaction(faction);
                if (!hostile)
                {
                    toPlayer.kind = kindTo;
                    toPlayer.baseGoodwill = goodwillTo;
                    fromPlayer.kind = kindFrom;
                    fromPlayer.baseGoodwill = goodwillFrom;
                }
                int sitesNow = Find.WorldObjects.Sites.Count(site => site.Faction == faction);
                if (sitesNow != sites) bad.Add($"townmap (aftermath): the faction's sites went from {sites} to {sitesNow} (the fixture changed the world)");
                state.Restore();
                town.mapGarrison = mapGarrison;
                town.mapDefenders = mapDefenders;
                town.mapFactionId = mapFactionId;
                c.chronicle.RollbackAfter(lastId);
            }
        }

        /// <summary>
        /// The relation of the colony and a faction set both ways, field by field: no <c>Notify_RelationKindChanged</c>, whose effects (sites destroyed, guests made prisoners, ships
        /// removed, a letter) cannot be taken back. <c>HostileTo</c> reads the kind alone. The caller puts the exact fields back the same way (<see cref="Aftermath"/>, the peaceful probe).
        /// </summary>
        private static void SetRaidRelation(Faction f, Faction player, FactionRelationKind kind, int goodwill)
        {
            foreach (FactionRelation rel in new[] { f.RelationWith(player), player.RelationWith(f) })
            {
                rel.baseGoodwill = goodwill;
                rel.kind = kind;
            }
        }

        /// <summary>
        /// Half of the defenders killed, the garrison lowered by a tenth in between (a sim plunder while the map lived), then the real removal: the garrison falls by the
        /// share lost of the generated one, the town is scarred, loses prosperity, is chronicled once and its colonist hears of it; the record is spent.
        /// </summary>
        private static void RaidMain(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state, Pawn colonist, ThoughtDef plundered)
        {
            const string name = "main";
            RaidMap r = OpenRaid(bad, name, town, state);
            if (r == null) return;
            int lastId = c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
            try
            {
                int count = r.defenders / 2;
                if (r.victims.Count < count)
                {
                    AftermathFail(bad, name, $"only {r.victims.Count} of the {r.defenders} defenders can be killed, {count} are needed (fixture)");
                    return;
                }
                int killed = TakeDown(r, count, kill: true);
                float lost = killed / (float)r.defenders;
                if (killed < count || SettlementDefeatUtility.IsDefeated(r.map, r.faction) || lost < Tuning.T.v8LostThreshold)
                {
                    AftermathFail(bad, name, $"{killed} of {count} killed, defeated {SettlementDefeatUtility.IsDefeated(r.map, r.faction)}{NoThreatWhy(r)}, lost {lost:F2} (fixture)");
                    return;
                }
                town.garrison *= 0.9f;
                float garrison = town.garrison, prosperity = town.prosperity, scar = town.Scar();
                int memories = colonist == null ? 0 : colonist.needs.mood.thoughts.memories.Memories.Count(m => m.def == plundered);
                TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                CloseRaid(r);
                (int id, string skip, float got, float loss) = TownMaps.LastAftermath;
                if (id != r.town.ID || skip != null) AftermathFail(bad, name, $"the removal skipped the town ({(id != r.town.ID ? "another or no town" : skip)})");
                if (!Near(got, lost)) AftermathFail(bad, name, $"lost {got:F3}, expected {lost:F3} ({killed} of {r.defenders})");
                float want = AfterRaid(garrison, r.record, lost);
                if (!Near01(town.garrison, want)) AftermathFail(bad, name, $"garrison {town.garrison:F2}, expected {want:F2} (before {garrison:F2}, generated with {r.record:F2}, lost {lost:F3})");
                if (!Near01(loss, garrison - want)) AftermathFail(bad, name, $"the loss is {loss:F2}, expected {garrison - want:F2}");
                if (town.Scar() < lost - Eps) AftermathFail(bad, name, $"the scar is {town.Scar():F3}, below the share lost {lost:F3} (it was {scar:F3})");
                if (!Near(town.prosperity, Math.Max(0f, prosperity - Tuning.T.v8ProsperityHit))) AftermathFail(bad, name, $"prosperity {town.prosperity:F3}, expected {prosperity - Tuning.T.v8ProsperityHit:F3}");
                if (town.mapGarrison != -1f) AftermathFail(bad, name, $"the record was not spent (mapGarrison {town.mapGarrison:F1})");
                List<ChronicleEntry> entries = c.chronicle.entries.Where(e => e.id > lastId && e.def == LWChronicleDefOf.LW_ColonyRaidedTown).ToList();
                if (entries.Count != 1) AftermathFail(bad, name, $"{entries.Count} LW_ColonyRaidedTown entries, expected 1");
                else
                {
                    ChronicleEntry e = entries[0];
                    string word = TownMaps.LostWord(lost);
                    if (!e.involvesPlayer || e.factionA != Faction.OfPlayer.loadID || e.factionB != r.faction.loadID || e.worldObjectId != r.town.ID)
                        AftermathFail(bad, name, $"the entry's parties are {e.factionA}/{e.factionB}/{e.worldObjectId}, involves the colony {e.involvesPlayer}");
                    if (!e.text.Contains(r.town.Label) || !e.text.Contains(r.faction.Name) || !e.text.Contains(word)) AftermathFail(bad, name, $"the entry '{e.text}' lacks the town, the faction or '{word}'");
                }
                if (colonist != null)
                {
                    int now = colonist.needs.mood.thoughts.memories.Memories.Count(m => m.def == plundered);
                    if (now != memories + 1) AftermathFail(bad, name, $"the colonist from the town has {now} home-plundered memories, expected {memories + 1}");
                }
                Log.Message($"{Tag}aftermath main: {killed} of {r.defenders} killed, lost {got:F2}, garrison {garrison:F1} -> {town.garrison:F1} (generated with {r.record:F1}), scar {town.Scar():F2}, entries {entries.Count}");
            }
            finally
            {
                CloseRaid(r);
            }
        }

        /// <summary>
        /// One map of the town with half of its defenders dead, and the aftermath called by hand with the record put back each time: the cases that must leave the town alone
        /// say why (none, owner, peaceful, tributary, off), each next to a call that charges it; the garrison is held at a fifth of the record (exactly 0 after), a repeat call is
        /// spent, and reinforcements beyond the record cost nothing. The map is then removed for real: nothing left to charge.
        /// </summary>
        private static void RaidProbes(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state, Faction player)
        {
            const string name = "probes";
            RaidMap r = OpenRaid(bad, name, town, state);
            if (r == null) return;
            try
            {
                // The record is recounted when the whole map is made (later steps can take defenders away): a count taken earlier comes back to the map's.
                town.mapDefenders = r.defenders + 2;
                TownMaps.RecountRecord(r.map);
                if (town.mapDefenders != r.defenders) AftermathFail(bad, name, $"the recount at the end of generation left {town.mapDefenders} defenders, the map has {r.defenders}");
                int count = r.defenders / 2;
                if (r.victims.Count < count)
                {
                    AftermathFail(bad, name, $"only {r.victims.Count} of the {r.defenders} defenders can be killed, {count} are needed (fixture)");
                    return;
                }
                int killed = TakeDown(r, count, kill: true);
                float lost = killed / (float)r.defenders;
                if (killed < count || SettlementDefeatUtility.IsDefeated(r.map, r.faction) || lost < Tuning.T.v8LostThreshold)
                {
                    AftermathFail(bad, name, $"{killed} of {count} killed, defeated {SettlementDefeatUtility.IsDefeated(r.map, r.faction)}{NoThreatWhy(r)}, lost {lost:F2} (fixture)");
                    return;
                }
                float garrison = town.garrison, prosperity = town.prosperity;
                int sackedTicks = town.sackedTicks, lastId = c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
                float sackSeverity = town.sackSeverity;
                Faction owner = r.faction;
                Faction other = c.factionStates.Select(fs => fs.faction).FirstOrDefault(f => f != null && f != owner && !f.IsPlayer && !f.defeated);

                void Arm()
                {
                    town.mapGarrison = r.record;
                    town.mapDefenders = r.defenders;
                    town.mapFactionId = owner.loadID;
                }

                // What a charge did, taken back: the town as the probes found it.
                void Reset()
                {
                    town.garrison = garrison;
                    town.prosperity = prosperity;
                    town.sackedTicks = sackedTicks;
                    town.sackSeverity = sackSeverity;
                    c.chronicle.RollbackAfter(lastId);
                }

                bool Unchanged() => town.garrison == garrison && town.prosperity == prosperity && town.sackedTicks == sackedTicks && town.sackSeverity == sackSeverity && RaidEntries(c, lastId) == 0;

                // A call the town must not escape (the twin of each skip): charged by the share lost.
                void Twin(string after)
                {
                    Arm();
                    TownMaps.Aftermath(r.town);
                    (int id, string skip, float got, float loss) = TownMaps.LastAftermath;
                    if (skip != null || id != r.town.ID) AftermathFail(bad, name, $"after '{after}' the same town was skipped ({skip ?? "no town"}) with nothing in the way");
                    else if (!Near(got, lost) || !Near01(town.garrison, AfterRaid(garrison, r.record, lost)) || RaidEntries(c, lastId) != 1)
                        AftermathFail(bad, name, $"after '{after}' the twin lost {got:F3} (expected {lost:F3}), garrison {town.garrison:F2}, {RaidEntries(c, lastId)} entries");
                    Reset();
                }

                void Skipped(string why, Action tweak, Action undo)
                {
                    Arm();
                    tweak();
                    try
                    {
                        TownMaps.Aftermath(r.town);
                    }
                    finally
                    {
                        undo();
                    }
                    (int id, string skip, float _, float _) = TownMaps.LastAftermath;
                    if (id != r.town.ID || skip != why) AftermathFail(bad, name, $"expected the skip '{why}', got '{skip ?? "a charge"}' (town {id}, expected {r.town.ID})");
                    if (!Unchanged()) AftermathFail(bad, name, $"a skip ('{why}') changed the garrison {town.garrison:F2} (was {garrison:F2}), prosperity, scar or the chronicle");
                    if (town.mapGarrison != -1f) AftermathFail(bad, name, $"a skip ('{why}') left the record");
                    Reset();
                    Twin(why);
                }

                Skipped("none", () => town.mapGarrison = -1f, () => { });
                Skipped("none", () => town.mapDefenders = 0, () => { });
                if (other == null) AftermathFail(bad, name, "no other faction to take the town for the owner case (fixture)");
                else Skipped("owner", () => r.town.SetFaction(other), () => r.town.SetFaction(owner));
                FactionRelation toPlayer = owner.RelationWith(player), fromPlayer = player.RelationWith(owner);
                (FactionRelationKind kindTo, int goodwillTo, FactionRelationKind kindFrom, int goodwillFrom) = (toPlayer.kind, toPlayer.baseGoodwill, fromPlayer.kind, fromPlayer.baseGoodwill);
                Skipped("peaceful", () => SetRaidRelation(owner, player, FactionRelationKind.Neutral, 0), () =>
                {
                    toPlayer.kind = kindTo;
                    toPlayer.baseGoodwill = goodwillTo;
                    fromPlayer.kind = kindFrom;
                    fromPlayer.baseGoodwill = goodwillFrom;
                });
                var yielded = new TributaryRecord { id = -77, settlementId = r.town.ID, state = TributaryState.Yielded, oldFactionId = owner.loadID };
                Skipped("tributary", () => c.tributaries.Add(yielded), () => c.tributaries.Remove(yielded));
                Skipped("off", () => c.preparedForRemoval = true, () => c.preparedForRemoval = false);

                // A repeat call is spent: the first charges, the second finds no record.
                Arm();
                TownMaps.Aftermath(r.town);
                float once = town.garrison;
                TownMaps.Aftermath(r.town);
                if (TownMaps.LastAftermath.skip != "none") AftermathFail(bad, name, $"a second call after a charge was '{TownMaps.LastAftermath.skip ?? "charged"}', expected 'none'");
                if (town.garrison != once || RaidEntries(c, lastId) != 1) AftermathFail(bad, name, $"a second call changed the garrison {once:F2} -> {town.garrison:F2} or made {RaidEntries(c, lastId)} entries");
                Reset();

                // The town had a fifth of the generated garrison left: the loss is all of it, to exactly 0.
                town.garrison = 0.2f * r.record;
                Arm();
                TownMaps.Aftermath(r.town);
                if (town.garrison != 0f) AftermathFail(bad, name, $"a town with a fifth of its generated garrison left, half its defenders lost: garrison {town.garrison:F4}, expected exactly 0");
                Reset();

                // Reinforcements: more standing than the map started with is a loss of nothing.
                var extras = new List<Pawn>();
                try
                {
                    Pawn model = r.victims.First();
                    for (int i = 0; i < killed + 1; i++)
                    {
                        Pawn extra = PawnGenerator.GeneratePawn(new PawnGenerationRequest(model.kindDef, r.faction, PawnGenerationContext.NonPlayer, tile: r.map.Tile));
                        GenSpawn.Spawn(extra, CellFinder.RandomClosewalkCellNear(r.map.Center, r.map, 12), r.map);
                        extras.Add(extra);
                        r.made.Add(extra);
                    }
                    Arm();
                    TownMaps.Aftermath(r.town);
                    (int id, string skip, float got, float loss) = TownMaps.LastAftermath;
                    if (id != r.town.ID || skip != null || got != 0f || loss != 0f) AftermathFail(bad, name, $"{TownMaps.CountDefenders(r.map, r.faction, true)} standing of {r.defenders}: lost {got:F3}, loss {loss:F2}, skip '{skip}'");
                    if (!Unchanged()) AftermathFail(bad, name, "reinforcements changed the garrison, prosperity, scar or the chronicle");
                    Reset();
                }
                finally
                {
                    foreach (Pawn extra in extras)
                        if (!extra.Dead && extra.Spawned) extra.Kill(null);
                }

                // The map removed for real after all that: the record is spent, nothing is left to charge.
                Reset();
                TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                CloseRaid(r);
                if (TownMaps.LastAftermath.skip != "none" || !Unchanged()) AftermathFail(bad, name, $"the removal after the probes was '{TownMaps.LastAftermath.skip ?? "a charge"}', expected 'none' with the town unchanged");
            }
            finally
            {
                CloseRaid(r);
            }
        }

        /// <summary>Every defender gone or down, the town still a settlement (the vanilla defeat has not run): the whole generated garrison is lost, with the scar and the entry.</summary>
        private static void RaidAllDown(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state)
        {
            const string name = "all down";
            RaidMap r = OpenRaid(bad, name, town, state);
            if (r == null) return;
            int lastId = c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
            try
            {
                TakeDown(r, r.victims.Count, kill: true);
                // The world's pawns, the figures and the leader are not killed: they leave the map, as vanilla's own removal would take them.
                foreach (Pawn p in r.kept)
                {
                    p.DeSpawn();
                    Find.WorldPawns.PassToWorld(p);
                }
                if (!SettlementDefeatUtility.IsDefeated(r.map, r.faction) || r.town.Destroyed)
                {
                    AftermathFail(bad, name, $"the town is not left undefended (defeated {SettlementDefeatUtility.IsDefeated(r.map, r.faction)}, destroyed {r.town.Destroyed}) (fixture)");
                    return;
                }
                town.garrison *= 0.9f;
                float garrison = town.garrison;
                TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                CloseRaid(r);
                (int id, string skip, float got, float loss) = TownMaps.LastAftermath;
                if (id != r.town.ID || skip != null) AftermathFail(bad, name, $"the removal skipped the town ({(id != r.town.ID ? "another or no town" : skip)})");
                if (!Near(got, 1f)) AftermathFail(bad, name, $"lost {got:F3}, expected 1 with nobody standing");
                if (!Near01(town.garrison, AfterRaid(garrison, r.record, 1f))) AftermathFail(bad, name, $"garrison {town.garrison:F2}, expected {AfterRaid(garrison, r.record, 1f):F2}");
                if (town.Scar() < 1f - Eps) AftermathFail(bad, name, $"the scar is {town.Scar():F3}, expected 1");
                int entries = RaidEntries(c, lastId);
                if (entries != 1) AftermathFail(bad, name, $"{entries} LW_ColonyRaidedTown entries, expected 1");
                Log.Message($"{Tag}aftermath all down: lost {got:F2}, garrison {garrison:F1} -> {town.garrison:F1}, scar {town.Scar():F2}, entries {entries}");
            }
            finally
            {
                CloseRaid(r);
            }
        }

        /// <summary>A tenth of the defenders killed: the garrison falls by that share, nothing else changes (no scar, no prosperity, no entry).</summary>
        private static void RaidControl(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state)
        {
            const string name = "control 10%";
            RaidMap r = OpenRaid(bad, name, town, state);
            if (r == null) return;
            int lastId = c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
            try
            {
                int count = Math.Max(1, r.defenders / 10);
                if (r.victims.Count < count)
                {
                    AftermathFail(bad, name, $"only {r.victims.Count} of the {r.defenders} defenders can be killed, {count} are needed (fixture)");
                    return;
                }
                int killed = TakeDown(r, count, kill: true);
                float lost = killed / (float)r.defenders;
                if (killed < count || SettlementDefeatUtility.IsDefeated(r.map, r.faction) || lost >= Tuning.T.v8LostThreshold)
                {
                    AftermathFail(bad, name, $"{killed} of {count} killed, defeated {SettlementDefeatUtility.IsDefeated(r.map, r.faction)}{NoThreatWhy(r)}, lost {lost:F2} (fixture)");
                    return;
                }
                float garrison = town.garrison, prosperity = town.prosperity;
                int sackedTicks = town.sackedTicks;
                float sackSeverity = town.sackSeverity;
                TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                CloseRaid(r);
                (int id, string skip, float got, float loss) = TownMaps.LastAftermath;
                if (id != r.town.ID || skip != null) AftermathFail(bad, name, $"the removal skipped the town ({(id != r.town.ID ? "another or no town" : skip)})");
                if (!Near(got, lost)) AftermathFail(bad, name, $"lost {got:F3}, expected {lost:F3}");
                if (!Near01(town.garrison, AfterRaid(garrison, r.record, lost)) || !(town.garrison < garrison)) AftermathFail(bad, name, $"garrison {town.garrison:F2}, expected {AfterRaid(garrison, r.record, lost):F2} below {garrison:F2}");
                if (town.prosperity != prosperity || town.sackedTicks != sackedTicks || town.sackSeverity != sackSeverity) AftermathFail(bad, name, "a tenth lost changed the prosperity or the scar");
                if (RaidEntries(c, lastId) != 0) AftermathFail(bad, name, "a tenth lost was chronicled");
                if (town.mapGarrison != -1f) AftermathFail(bad, name, "the record was not spent");
            }
            finally
            {
                CloseRaid(r);
            }
        }

        /// <summary>
        /// A second, def-less gen step on the town's map (the abandoned colony mutator's): the record the town's own step made survives it (the open map holds it, as read by
        /// <see cref="OpenRaid"/>), and the removal after half the defenders died charges the town as in the main case.
        /// </summary>
        private static bool RaidBareStep(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state)
        {
            const string name = "bare step";
            Faction owner = town.Settlement.Faction;
            Faction other = c.factionStates.Select(fs => fs.faction).FirstOrDefault(f => f != null && f != owner && !f.IsPlayer && !f.defeated && f != Faction.OfEmpire);
            if (other == null)
            {
                Log.Message(Tag + "no second faction for the bare step aftermath case (skipped)");
                return false;
            }
            TownMaps.Entries = 0;
            RaidMap r = OpenRaid(bad, name, town, state, new[] { BareStep(other) });
            if (r == null) return true;
            int lastId = c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
            try
            {
                if (TownMaps.Entries < 2)
                {
                    Log.Message($"{Tag}bare step found no place to run (entries {TownMaps.Entries}), aftermath case skipped");
                    return false;
                }
                int count = r.defenders / 2;
                if (r.victims.Count < count)
                {
                    AftermathFail(bad, name, $"only {r.victims.Count} of the {r.defenders} defenders can be killed, {count} are needed (fixture)");
                    return true;
                }
                int killed = TakeDown(r, count, kill: true);
                float lost = killed / (float)r.defenders;
                if (killed < count || SettlementDefeatUtility.IsDefeated(r.map, r.faction) || lost < Tuning.T.v8LostThreshold)
                {
                    AftermathFail(bad, name, $"{killed} of {count} killed, defeated {SettlementDefeatUtility.IsDefeated(r.map, r.faction)}{NoThreatWhy(r)}, lost {lost:F2} (fixture)");
                    return true;
                }
                float garrison = town.garrison;
                TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                CloseRaid(r);
                (int id, string skip, float got, float _) = TownMaps.LastAftermath;
                if (id != r.town.ID || skip != null) AftermathFail(bad, name, $"the removal skipped the town ({(id != r.town.ID ? "another or no town" : skip)}): the second step erased the record");
                if (!Near(got, lost)) AftermathFail(bad, name, $"lost {got:F3}, expected {lost:F3}");
                if (!Near01(town.garrison, AfterRaid(garrison, r.record, lost))) AftermathFail(bad, name, $"garrison {town.garrison:F2}, expected {AfterRaid(garrison, r.record, lost):F2}");
                if (RaidEntries(c, lastId) != 1) AftermathFail(bad, name, $"{RaidEntries(c, lastId)} LW_ColonyRaidedTown entries, expected 1");
                return true;
            }
            finally
            {
                CloseRaid(r);
            }
        }

        /// <summary>Defenders beaten until they are down (not dead) count as lost: the same arithmetic over what the case counted down, dead or gone.</summary>
        private static void RaidDowned(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state)
        {
            const string name = "downed";
            RaidMap r = OpenRaid(bad, name, town, state);
            if (r == null) return;
            int lastId = c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
            try
            {
                int count = r.defenders / 2;
                if (r.victims.Count < count)
                {
                    AftermathFail(bad, name, $"only {r.victims.Count} of the {r.defenders} defenders can be taken down, {count} are needed (fixture)");
                    return;
                }
                int down = TakeDown(r, count, kill: false);
                float lost = down / (float)r.defenders;
                if (down < count || SettlementDefeatUtility.IsDefeated(r.map, r.faction) || lost < Tuning.T.v8LostThreshold)
                {
                    AftermathFail(bad, name, $"{down} of {count} downed, defeated {SettlementDefeatUtility.IsDefeated(r.map, r.faction)}{NoThreatWhy(r)}, lost {lost:F2} (fixture)");
                    return;
                }
                float garrison = town.garrison;
                TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                CloseRaid(r);
                (int id, string skip, float got, float loss) = TownMaps.LastAftermath;
                if (id != r.town.ID || skip != null) AftermathFail(bad, name, $"the removal skipped the town ({(id != r.town.ID ? "another or no town" : skip)})");
                if (!Near(got, lost)) AftermathFail(bad, name, $"lost {got:F3}, expected {lost:F3} ({down} of {r.defenders} down)");
                if (!Near01(town.garrison, AfterRaid(garrison, r.record, lost))) AftermathFail(bad, name, $"garrison {town.garrison:F2}, expected {AfterRaid(garrison, r.record, lost):F2}");
                if (RaidEntries(c, lastId) != 1) AftermathFail(bad, name, $"{RaidEntries(c, lastId)} LW_ColonyRaidedTown entries, expected 1");
            }
            finally
            {
                CloseRaid(r);
            }
        }

        // ---- Friends inside (specs/friends.md) ----

        /// <summary>The cases of the map half of the feature: the plan's log says how many ran (T1-T10 and T12; the save lifecycle, T11, is its own hook).</summary>
        private const int FriendsCasesExpected = 11;

        /// <summary>The fixture the friends cases share: the aftermath's hostile town, the colonist rooted there, and what to put back.</summary>
        private sealed class FriendsFx
        {
            public LivingWorldComponent c;
            public CompSettlementLife town;
            public Settlement ts;
            public TownState state;
            public Faction faction, player;
            public Pawn colonist;
        }

        private static int LastId(LivingWorldComponent c) => c.chronicle.entries.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;

        private static List<ChronicleEntry> FriendsEntries(LivingWorldComponent c, int lastId = 0) =>
            c.chronicle.entries.Where(e => e.id > lastId && e.def == LWChronicleDefOf.LW_FriendsInside).ToList();

        /// <summary>A figure as <see cref="Figures.Register"/> makes one, without its prune: a new pawn of the town's faction in the world's hands.</summary>
        private static Figure TempFigure(FigureRole role, Settlement home, Pawn kinOf = null, Gender? gender = null)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction faction = home.Faction;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(faction.RandomPawnKind(), faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedGender: gender));
            Find.WorldPawns.PassToWorld(pawn);
            var f = new Figure
            {
                id = comp.NextId(),
                pawn = pawn,
                role = role,
                factionId = faction.loadID,
                homeId = home.ID,
                homeName = home.Label,
                name = pawn.Name.ToStringFull,
                kinOfId = kinOf?.thingIDNumber ?? -1,
            };
            comp.figures.Add(f);
            Figures.ResetCache();
            return f;
        }

        /// <summary>The figure and what the case made of it gone: its relation to the colonist, the colonist's memories of it, the pawn.</summary>
        private static void DropFigure(Figure f, Pawn colonist)
        {
            if (f == null) return;
            LivingWorldComponent.Instance.figures.Remove(f);
            if (colonist?.relations != null)
                foreach (DirectPawnRelation r in colonist.relations.DirectRelations.Where(r => r.otherPawn == f.pawn).ToList())
                    colonist.relations.RemoveDirectRelation(r);
            colonist?.needs?.mood?.thoughts.memories.Memories.RemoveAll(m => m.otherPawn == f.pawn);
            if (f.pawn != null && !f.pawn.Discarded) Find.WorldPawns.RemoveAndDiscardPawnViaGC(f.pawn);
            Figures.ResetCache();
        }

        private static readonly System.Reflection.FieldInfo randSeedField = HarmonyLib.AccessTools.Field(typeof(Rand), "seed");
        private static readonly System.Reflection.FieldInfo randIterationsField = HarmonyLib.AccessTools.Field(typeof(Rand), "iterations");

        /// <summary>Verse.Rand's current seed and the draws since it was set (the fields DeterminismLog reads): equal before and after means nothing was drawn.</summary>
        private static (uint seed, uint iter) RandMark() => (Convert.ToUInt32(randSeedField.GetValue(null)), Convert.ToUInt32(randIterationsField.GetValue(null)));

        private static string FriendsLabel(Settlement s) => "LW_FriendsInsideLabel".Translate(s.Label.Named("TOWN")).CapitalizeFirst().Resolve();

        private static bool IsFriendsLetter(Letter l, Settlement s) => l.Label.Resolve() == FriendsLabel(s);

        /// <summary>The letters of the friends of this town in the stack.</summary>
        private static int FriendsLetters(Settlement s) => Find.LetterStack.LettersListForReading.Count(l => IsFriendsLetter(l, s));

        private static string LetterText(Letter l) => (l as ChoiceLetter)?.Text.Resolve() ?? "";

        private static Letter LastFriendsLetter(Settlement s) => Find.LetterStack.LettersListForReading.LastOrDefault(l => IsFriendsLetter(l, s));

        private static void RemoveLettersWhere(Func<Letter, bool> match)
        {
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(match).ToList())
            {
                Find.LetterStack.RemoveLetter(l);
                Find.Archive.Remove(l);
            }
            foreach (Letter l in Find.Archive.ArchivablesListForReading.OfType<Letter>().Where(match).ToList()) Find.Archive.Remove(l);
        }

        private static void RemoveFriendsLetters(Settlement s) => RemoveLettersWhere(l => IsFriendsLetter(l, s));

        /// <summary>The letter Kin.Notify_HomeRazed sends when a parent dies.</summary>
        private static void RemoveKinDiedLetters(Pawn child) => RemoveLettersWhere(l => l.Label.Resolve() == "LW_KinDiedLabel".Translate(child.LabelShort).CapitalizeFirst().Resolve());

        private static List<Thought_Memory> MemoriesOf(Pawn p, ThoughtDef def) => p.needs.mood.thoughts.memories.Memories.Where(m => m.def == def).ToList();

        /// <summary>Whether the method's body (read from its IL) calls a method of this type and name.</summary>
        private static bool Calls(System.Reflection.MethodBase caller, Type type, string name) => CallIndex(caller, type, name) >= 0;

        /// <summary>The position of the first call of that method in the body's order, or -1.</summary>
        private static int CallIndex(System.Reflection.MethodBase caller, Type type, string name)
        {
            int i = 0;
            foreach (KeyValuePair<System.Reflection.Emit.OpCode, object> instruction in HarmonyLib.PatchProcessor.ReadMethodBody(caller))
            {
                if (instruction.Value is System.Reflection.MethodBase called && called.DeclaringType == type && called.Name == name) return i;
                i++;
            }
            return -1;
        }

        // Unit cases (every plan).

        /// <summary>U1: the share follows the number of friends and is capped; the tuning keeps its invariant.</summary>
        private static void FriendsShare(List<string> bad)
        {
            float[] want = { 0f, 0.12f, 0.24f, 0.25f, 0.25f };
            for (int n = 0; n < want.Length; n++)
                if (!Near(FriendsInside.ShareFor(n), want[n])) AftermathFail(bad, "friends share", $"{n} friends give {FriendsInside.ShareFor(n):F3}, expected {want[n]:F3}");
            if (!Near(FriendsInside.ShareFor(10), 0.25f)) AftermathFail(bad, "friends share", $"10 friends give {FriendsInside.ShareFor(10):F3}, expected 0.25");
            LivingWorldTuningDef t = Tuning.T;
            if (!(0f < t.friendsPerFigure && t.friendsPerFigure <= t.friendsMaxShare && t.friendsMaxShare < 1f))
                AftermathFail(bad, "friends share", $"the tuning {t.friendsPerFigure}/{t.friendsMaxShare} breaks 0 < per figure <= max < 1");
        }

        /// <summary>U2: the pure cut (what is kept, what is refused and why), with literal expectations and the real interval clamp.</summary>
        private static void FriendsPoints(List<string> bad, LivingWorldComponent c)
        {
            void Check(string what, float basePoints, float reduced, float share, float wantPoints, float wantCut, string wantSkip)
            {
                float got = TownMaps.FriendPoints(basePoints, reduced, share, out float cut, out string skip);
                if (!Near01(got, wantPoints) || !Near01(cut, wantCut) || skip != wantSkip)
                    AftermathFail(bad, "friends points", $"{what}: {got:F2} cut {cut:F3} skip {skip ?? "none"}, expected {wantPoints:F2} cut {wantCut:F3} skip {wantSkip ?? "none"}");
            }
            Check("1000 -> 880 at 12%", 1000f, 880f, 0.12f, 880f, 0.12f, null);
            Check("1000 -> 750 at 25%", 1000f, 750f, 0.25f, 750f, 0.25f, null);
            Check("1000 -> 900 at 12% (a clamp below the share)", 1000f, 900f, 0.12f, 900f, 0.10f, null);
            Check("1000 -> 1000 at 12% (floor)", 1000f, 1000f, 0.12f, 1000f, 0f, "floor");
            Check("1000 -> 700 at 25% (gap)", 1000f, 700f, 0.25f, 1000f, 0f, "gap");
            Check("1000 -> 800 at 12% (one friend never takes more than its share)", 1000f, 800f, 0.12f, 1000f, 0f, "gap");
            // Through the real clamp: two makers with a gap, and one wide maker.
            var gap = new List<(float lo, float hi)> { (100f, 800f), (1000f, 2000f) };
            Check("makers (100..800, 1000..2000): 1000 -> 880 clamps to 800", TownMaps.ClampToIntervals(1000f, gap) ?? -1f, TownMaps.ClampToIntervals(1000f * (1f - 0.12f), gap) ?? -1f, 0.12f, 1000f, 0f, "gap");
            var wide = new List<(float lo, float hi)> { (100f, 2000f) };
            Check("maker 100..2000: 1000 -> 880", TownMaps.ClampToIntervals(1000f, wide) ?? -1f, TownMaps.ClampToIntervals(1000f * (1f - 0.12f), wide) ?? -1f, 0.12f, 880f, 0.12f, null);
            // The overload with no friends is the old value exactly (a real town; T1 holds it against a real map).
            foreach (CompSettlementLife life in c.activeSettlements)
            {
                if (!TownMaps.Eligible(life.Settlement) || TownMaps.PlannedPoints(life) == null) continue;
                if (TownMaps.PlannedPoints(life, null, 0f) != TownMaps.PlannedPoints(life)) AftermathFail(bad, "friends points", $"{life.Settlement.LabelCap}: the overload with no friends gives another value than PlannedPoints");
                return;
            }
        }

        /// <summary>U3: each map's word is flushed once and another map's stays; the list is bounded, one per map, and reset with the world.</summary>
        private static void FriendsPending(List<string> bad)
        {
            List<TownMaps.PendingFriends> saved = TownMaps.pendingFriends.ToList();
            TownMaps.PendingFriends Entry(int id) => new TownMaps.PendingFriends { mapId = id, friendIds = new List<int>() };
            try
            {
                TownMaps.ClearFriendsPending();
                TownMaps.PendingFriends a = Entry(1001), b = Entry(1002);
                TownMaps.AddFriendsPending(a);
                TownMaps.AddFriendsPending(b);
                if (TownMaps.TakeFriendsPending(1002) != b) AftermathFail(bad, "friends pending", "taking map 1002 did not give its entry");
                if (!TownMaps.pendingFriends.Contains(a)) AftermathFail(bad, "friends pending", "taking map 1002 took map 1001's entry too");
                if (TownMaps.TakeFriendsPending(1002) != null) AftermathFail(bad, "friends pending", "map 1002's entry was taken twice");
                if (TownMaps.TakeFriendsPending(1001) != a) AftermathFail(bad, "friends pending", "map 1001's entry was lost");
                if (TownMaps.TakeFriendsPending(1001) != null) AftermathFail(bad, "friends pending", "map 1001's entry was taken twice");
                for (int i = 0; i < 9; i++) TownMaps.AddFriendsPending(Entry(2000 + i));
                if (TownMaps.pendingFriends.Count != 8 || TownMaps.pendingFriends.Any(p => p.mapId == 2000) || !TownMaps.pendingFriends.Any(p => p.mapId == 2001))
                    AftermathFail(bad, "friends pending", $"nine entries left {TownMaps.pendingFriends.Count} (the oldest must be the one gone)");
                TownMaps.ClearFriendsPending();
                TownMaps.AddFriendsPending(Entry(3000));
                TownMaps.AddFriendsPending(Entry(3000));
                if (TownMaps.pendingFriends.Count != 1) AftermathFail(bad, "friends pending", $"the same map twice left {TownMaps.pendingFriends.Count} entries");
                FriendsInside.ResetStatics();
                if (TownMaps.pendingFriends.Count != 0) AftermathFail(bad, "friends pending", "ResetStatics left entries");
            }
            finally
            {
                TownMaps.pendingFriends.Clear();
                TownMaps.pendingFriends.AddRange(saved);
            }
        }

        /// <summary>U4: the raze scope returns what it replaces and restores it.</summary>
        private static void FriendsScope(List<string> bad)
        {
            int original = FriendsInside.EnterPlayerRaze(-1);
            try
            {
                int first = FriendsInside.EnterPlayerRaze(5), nested = FriendsInside.EnterPlayerRaze(7);
                if (first != -1 || nested != 5) AftermathFail(bad, "friends scope", $"entering 5 then 7 returned {first} and {nested}, expected -1 and 5");
                FriendsInside.ExitPlayerRaze(nested);
                int back = FriendsInside.EnterPlayerRaze(9);
                if (back != 5) AftermathFail(bad, "friends scope", $"leaving the nested scope restored {back}, expected 5");
                FriendsInside.ExitPlayerRaze(back);
                FriendsInside.ExitPlayerRaze(first);
                back = FriendsInside.EnterPlayerRaze(9);
                if (back != -1) AftermathFail(bad, "friends scope", $"leaving the outer scope restored {back}, expected -1");
                // No scope is -1, and so is the home of a figure saved without one: a death outside any scope never acts (the pawn is not read before the cause).
                FriendsInside.ExitPlayerRaze(-1);
                string homeless = FriendsInside.KinFellSkipReason(new Figure { role = FigureRole.Kin, homeId = -1 }, null);
                if (homeless == null) AftermathFail(bad, "friends scope", "a kin figure with home -1 outside any scope would have acted");
            }
            finally
            {
                FriendsInside.ExitPlayerRaze(original);
            }
        }

        /// <summary>U5: the attack gate refuses no town, and a destroyed one (SettleTile calls the relations after it destroyed the settlement), and one with no owner.</summary>
        private static void FriendsAttackGate(List<string> bad)
        {
            if (FriendsInside.AttackSkipReason(null) != "null") AftermathFail(bad, "friends attack gate", $"no settlement gave '{FriendsInside.AttackSkipReason(null)}', expected 'null'");
            var destroyed = new Settlement();
            HarmonyLib.AccessTools.Field(typeof(WorldObject), "destroyed").SetValue(destroyed, true);
            if (FriendsInside.AttackSkipReason(destroyed) != "destroyed") AftermathFail(bad, "friends attack gate", $"a destroyed settlement gave '{FriendsInside.AttackSkipReason(destroyed)}', expected 'destroyed'");
            var ownerless = new Settlement();
            if (FriendsInside.AttackSkipReason(ownerless) != "owner") AftermathFail(bad, "friends attack gate", $"a settlement with no faction gave '{FriendsInside.AttackSkipReason(ownerless)}', expected 'owner'");
        }

        /// <summary>The hooks of this feature, on their targets: the postfix by the patch table, the calls by the IL of the method that must make them.</summary>
        private static void FriendsHooks(List<string> bad)
        {
            System.Reflection.MethodBase attacked = HarmonyLib.AccessTools.Method(typeof(SettlementUtility), nameof(SettlementUtility.AffectRelationsOnAttacked));
            HarmonyLib.Patches patches = attacked == null ? null : HarmonyLib.Harmony.GetPatchInfo(attacked);
            if (patches == null || !patches.Postfixes.Any(p => p.PatchMethod.DeclaringType == typeof(Patch_SettlementUtility_AffectRelationsOnAttacked_Friends)))
                bad.Add("townmap (hooks): SettlementUtility.AffectRelationsOnAttacked lacks the friends postfix");
            void Need(string what, System.Reflection.MethodBase caller, Type type, string name)
            {
                if (caller == null || !Calls(caller, type, name)) bad.Add($"townmap (hooks): {what} does not call {type.Name}.{name}");
            }
            Need("Figures.Notify_Died", typeof(Figures).GetMethod(nameof(Figures.Notify_Died)), typeof(FriendsInside), nameof(FriendsInside.Notify_FigureDied));
            System.Reflection.MethodBase razed = typeof(PlayerDeeds).GetMethod(nameof(PlayerDeeds.Notify_SettlementDestroyedByPlayer));
            if (razed == null) bad.Add("townmap (hooks): PlayerDeeds.Notify_SettlementDestroyedByPlayer is missing");
            else
            {
                int enter = CallIndex(razed, typeof(FriendsInside), nameof(FriendsInside.EnterPlayerRaze)), notify = CallIndex(razed, typeof(Roots), nameof(Roots.Notify)),
                    exit = CallIndex(razed, typeof(FriendsInside), nameof(FriendsInside.ExitPlayerRaze));
                if (enter < 0 || notify < 0 || exit < 0 || !(enter < notify && notify < exit))
                    bad.Add($"townmap (hooks): PlayerDeeds.Notify_SettlementDestroyedByPlayer does not enter the raze scope, notify the roots and leave it, in that order (at {enter}, {notify}, {exit})");
            }
            Need("LivingWorldMod.PrepareForRemoval", typeof(LivingWorldMod).GetMethod(nameof(LivingWorldMod.PrepareForRemoval)), typeof(FriendsInside), nameof(FriendsInside.Notify_PreparedForRemoval));
            Need("the LivingWorldComponent constructor", typeof(LivingWorldComponent).GetConstructor(new[] { typeof(World) }), typeof(FriendsInside), nameof(FriendsInside.ResetStatics));
            Need("the GenerateMap postfix", typeof(Patch_MapGenerator_GenerateMap_TownMaps).GetMethod(nameof(Patch_MapGenerator_GenerateMap_TownMaps.Postfix)), typeof(TownMaps), nameof(TownMaps.FlushFriendsLetter));
        }

        // Map cases (plan "townmaps", in the aftermath's fixture).

        /// <summary>The friends cases, one after the other, each with its own friends and everything put back; the colonist's memories of what they touch are kept aside for all of them.</summary>
        private static void FriendsCases(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state, Pawn colonist)
        {
            var x = new FriendsFx { c = c, town = town, ts = town.Settlement, state = state, faction = town.Settlement.Faction, player = Faction.OfPlayer, colonist = colonist };
            var defs = new List<ThoughtDef> { LWThoughtDefOf.LW_AttackedMyHome, LWThoughtDefOf.LW_AttackedKinHome, LWThoughtDefOf.LW_KinFellInOurAttack, LWThoughtDefOf.LW_HomeRazed };
            foreach (ThoughtDef grief in new[] { PawnRelationDefOf.Parent.diedThought, PawnRelationDefOf.Parent.diedThoughtFemale })
                if (grief != null) defs.Add(grief);
            List<Thought_Memory> kept = colonist == null ? new List<Thought_Memory>() : colonist.needs.mood.thoughts.memories.Memories.Where(m => defs.Contains(m.def)).ToList();
            foreach (Thought_Memory m in kept) colonist.needs.mood.thoughts.memories.RemoveMemory(m);
            List<TownMaps.PendingFriends> pending = TownMaps.pendingFriends.ToList();
            bool setting = LivingWorldMod.Stored.friendsInside, figures = LivingWorldMod.Stored.figures, always = Kin.TestAlways;
            int ran = 0;
            void Run(string name, Func<bool> test) => AftermathCase(bad, "friends " + name, () =>
            {
                bool did = test();
                if (did) ran++;
                return did;
            });
            try
            {
                Run("main", () => FriendsMain(bad, x));
                Run("cap", () => FriendsCap(bad, x));
                Run("aftermath", () => FriendsAftermath(bad, x));
                Run("bare step", () => FriendsBareStep(bad, x));
                Run("off", () => FriendsOff(bad, x));
                Run("peaceful", () => FriendsPeaceful(bad, x));
                Run("gates", () => FriendsGates(bad, x));
                Run("inspect", () => FriendsInspect(bad, x));
                Run("thoughts", () => FriendsThoughts(bad, x));
                Run("prepare", () => FriendsPrepare(bad, x));
                Run("repeat", () => FriendsRepeat(bad, x));
            }
            finally
            {
                LivingWorldMod.Stored.friendsInside = setting;
                LivingWorldMod.Stored.figures = figures;
                Kin.TestAlways = always;
                TownMaps.pendingFriends.Clear();
                TownMaps.pendingFriends.AddRange(pending);
                if (colonist != null)
                {
                    foreach (ThoughtDef def in defs) colonist.needs.mood.thoughts.memories.RemoveMemoriesOfDef(def);
                    colonist.needs.mood.thoughts.memories.Memories.AddRange(kept);
                }
            }
            Log.Message($"{Tag}friends cases={ran}/{FriendsCasesExpected}");
            if (ran != FriendsCasesExpected) bad.Add($"townmap (friends): {ran} of {FriendsCasesExpected} cases ran");
        }

        /// <summary>
        /// T1. A map with no friend (the control), then one friend, with a stale entry of another map pending: the points drop by the friend's share, the record holds the reduced
        /// garrison, one letter and one chronicle entry with the deed come out, another map's flush leaves the stale entry, and a second flush of the same map sends nothing.
        /// </summary>
        private static bool FriendsMain(List<string> bad, FriendsFx x)
        {
            const string name = "friends main";
            LivingWorldComponent c = x.c;
            int lastId = LastId(c);
            Figure f = null;
            RaidMap g1 = null;
            try
            {
                RaidMap g0 = OpenRaid(bad, name, x.town, x.state);
                if (g0 == null) return true;
                TownMapStats s0 = TownMaps.Last;
                int defenders0 = g0.defenders;
                try
                {
                    if (s0 == null || s0.friendShare != 0f || s0.friendSkip != "none" || s0.friendCut != 0f) AftermathFail(bad, name, $"without a friend the stats say share {s0?.friendShare}, skip {s0?.friendSkip ?? "none"}");
                    if (x.town.mapGarrison != g0.record) AftermathFail(bad, name, $"without a friend the record is {x.town.mapGarrison:F2}, expected the garrison {g0.record:F2} exactly");
                    if (FriendsLetters(x.ts) != 0 || FriendsEntries(c, lastId).Count != 0) AftermathFail(bad, name, "a map without a friend sent a letter or made an entry");
                }
                finally
                {
                    CloseRaid(g0);
                }
                if (s0 == null) return true;
                TownMaps.AddFriendsPending(new TownMaps.PendingFriends { mapId = int.MaxValue - 1, friendIds = new List<int>() });
                f = TempFigure(FigureRole.Freed, x.ts);
                int renown = Legends.Renown(c), letters = FriendsLetters(x.ts);
                g1 = OpenRaid(bad, name, x.town, x.state, expectedCut: 0.12f);
                if (g1 == null) return true;
                TownMapStats s1 = TownMaps.Last;
                float garrison = x.town.garrison;
                if (s1 == null) AftermathFail(bad, name, "the map with a friend has no stats");
                else
                {
                    if (s1.pointsWithoutFriends != s0.points) AftermathFail(bad, name, $"the points without friends are {s1.pointsWithoutFriends:F1}, the control map had {s0.points:F1}");
                    if (TownMaps.PlannedPoints(x.town, null, 0.12f) != s1.points) AftermathFail(bad, name, $"the points are {s1.points:F1}, PlannedPoints with 12% says {TownMaps.PlannedPoints(x.town, null, 0.12f)}");
                    if (Math.Abs(s1.points - s0.points * (1f - 0.12f)) > 0.5f) AftermathFail(bad, name, $"the points are {s1.points:F1}, expected {s0.points * (1f - 0.12f):F1} (the control map's less 12%)");
                    if (Math.Abs(s1.friendCut - 0.12f) > Eps || s1.friendIds.Count != 1 || s1.friendIds[0] != f.id) AftermathFail(bad, name, $"cut {s1.friendCut:F3} for {s1.friendIds.Count} friends (skip {s1.friendSkip ?? "none"})");
                    if (!Near01(x.town.mapGarrison, garrison * (1f - 0.12f))) AftermathFail(bad, name, $"the record is {x.town.mapGarrison:F2}, expected {garrison * (1f - 0.12f):F2} (the garrison less 12%)");
                }
                Log.Message($"{Tag}friends main: defenders {defenders0} without the friend, {g1.defenders} with");
                if (FriendsLetters(x.ts) != letters + 1) AftermathFail(bad, name, $"{FriendsLetters(x.ts) - letters} new letters, expected 1");
                else
                {
                    Letter letter = LastFriendsLetter(x.ts);
                    string text = LetterText(letter);
                    if (!text.Contains(f.name) || !text.Contains(x.ts.Label) || !text.Contains(0.12f.ToStringPercent()) || text.Contains("{")) AftermathFail(bad, name, $"the letter '{text}' lacks the friend, the town or 12%, or has a placeholder left");
                }
                List<ChronicleEntry> entries = FriendsEntries(c, lastId);
                if (entries.Count != 1) AftermathFail(bad, name, $"{entries.Count} LW_FriendsInside entries, expected 1");
                else
                {
                    ChronicleEntry e = entries[0];
                    if (e.factionA != x.player.loadID || e.factionB != x.faction.loadID || e.worldObjectId != x.ts.ID || !e.involvesPlayer || e.figures == null || e.figures.Count != 1 || e.figures[0] != f.id)
                        AftermathFail(bad, name, $"the entry's parties are {e.factionA}/{e.factionB}/{e.worldObjectId}, involves the colony {e.involvesPlayer}, figures {(e.figures == null ? "none" : string.Join(",", e.figures))}");
                    if (!f.deeds.Contains(e.id)) AftermathFail(bad, name, "the friend's deeds lack the entry");
                }
                if (Legends.Renown(c) != renown + 1) AftermathFail(bad, name, $"renown is {Legends.Renown(c)}, expected {renown + 1}");
                if (!TownMaps.pendingFriends.Any(p => p.mapId == int.MaxValue - 1)) AftermathFail(bad, name, "another map's pending entry was taken by this map's flush");
                TownMaps.TakeFriendsPending(int.MaxValue - 1);
                int deeds = f.deeds.Count, entryCount = FriendsEntries(c).Count, letterCount = FriendsLetters(x.ts);
                TownMaps.FlushFriendsLetter(g1.map);
                if (FriendsLetters(x.ts) != letterCount || FriendsEntries(c).Count != entryCount || f.deeds.Count != deeds) AftermathFail(bad, name, "a second flush of the same map sent a letter or made an entry again");
                return true;
            }
            finally
            {
                if (g1 != null) CloseRaid(g1);
                RemoveFriendsLetters(x.ts);
                TownMaps.TakeFriendsPending(int.MaxValue - 1);
                DropFigure(f, x.colonist);
            }
        }

        /// <summary>T2. Three friends make 25%, not 36%; one letter and one entry name all three in id order, and each has the deed.</summary>
        private static bool FriendsCap(List<string> bad, FriendsFx x)
        {
            const string name = "friends cap";
            int lastId = LastId(x.c);
            var friends = new List<Figure>();
            RaidMap r = null;
            try
            {
                for (int i = 0; i < 3; i++) friends.Add(TempFigure(FigureRole.Freed, x.ts));
                r = OpenRaid(bad, name, x.town, x.state, expectedCut: 0.25f);
                if (r == null) return true;
                TownMapStats st = TownMaps.Last;
                if (st == null || Math.Abs(st.friendCut - 0.25f) > Eps || st.friendIds.Count != 3) AftermathFail(bad, name, $"cut {st?.friendCut:F3} for {st?.friendIds.Count} friends (skip {st?.friendSkip ?? "none"}), expected 0.25 for 3");
                else if (TownMaps.PlannedPoints(x.town, null, 0.25f) != st.points) AftermathFail(bad, name, $"the points are {st.points:F1}, PlannedPoints with 25% says {TownMaps.PlannedPoints(x.town, null, 0.25f)}");
                string text = LetterText(LastFriendsLetter(x.ts));
                int[] at = friends.Select(f => text.IndexOf(f.name, StringComparison.Ordinal)).ToArray();
                if (at.Any(i => i < 0) || at[0] > at[1] || at[1] > at[2]) AftermathFail(bad, name, $"the letter '{text}' does not name the three in id order");
                List<ChronicleEntry> entries = FriendsEntries(x.c, lastId);
                if (entries.Count != 1) AftermathFail(bad, name, $"{entries.Count} entries, expected 1");
                else
                {
                    if (entries[0].figures == null || !entries[0].figures.SequenceEqual(friends.Select(f => f.id))) AftermathFail(bad, name, "the entry does not hold the three friends in id order");
                    foreach (Figure f in friends)
                        if (!f.deeds.Contains(entries[0].id)) AftermathFail(bad, name, $"{f.name} has no deed for the entry");
                }
                return true;
            }
            finally
            {
                if (r != null) CloseRaid(r);
                RemoveFriendsLetters(x.ts);
                foreach (Figure f in friends) DropFigure(f, x.colonist);
            }
        }

        /// <summary>
        /// T3. One friend, half of the defenders killed, the real removal: the garrison falls by the share lost of the reduced record, strictly less than the share of the whole
        /// garrison (the friends' share stayed away from the gate, so it is not charged).
        /// </summary>
        private static bool FriendsAftermath(List<string> bad, FriendsFx x)
        {
            const string name = "friends aftermath";
            Figure f = null;
            RaidMap r = null;
            try
            {
                f = TempFigure(FigureRole.Freed, x.ts);
                r = OpenRaid(bad, name, x.town, x.state, expectedCut: 0.12f);
                if (r == null) return true;
                // Half the defenders, or as many as the case may kill: redressed world pawns are kept, and on some worlds they are most of the map.
                int count = Math.Min(r.defenders / 2, r.victims.Count);
                if (count < 1)
                {
                    AftermathFail(bad, name, $"none of the {r.defenders} defenders can be killed (fixture)");
                    return true;
                }
                int killed = TakeDown(r, count, kill: true);
                float lost = killed / (float)r.defenders;
                if (killed < count || SettlementDefeatUtility.IsDefeated(r.map, r.faction) || lost < Tuning.T.v8LostThreshold)
                {
                    AftermathFail(bad, name, $"{killed} of {count} killed, defeated {SettlementDefeatUtility.IsDefeated(r.map, r.faction)}{NoThreatWhy(r)}, lost {lost:F2} (fixture)");
                    return true;
                }
                float garrison = x.town.garrison;
                TownMaps.LastAftermath = (-1, "not run", 0f, 0f);
                CloseRaid(r);
                (int id, string skip, float got, float loss) = TownMaps.LastAftermath;
                if (id != r.town.ID || skip != null) AftermathFail(bad, name, $"the removal skipped the town ({(id != r.town.ID ? "another or no town" : skip)})");
                float want = AfterRaid(garrison, garrison * (1f - 0.12f), lost);
                if (!Near01(x.town.garrison, want)) AftermathFail(bad, name, $"garrison {x.town.garrison:F2}, expected {want:F2} (before {garrison:F2}, lost {lost:F3} of a record of {garrison * (1f - 0.12f):F2})");
                if (!(loss < garrison * lost - Eps)) AftermathFail(bad, name, $"the loss {loss:F2} is not below {garrison * lost:F2}, the share of the whole garrison");
                return true;
            }
            finally
            {
                if (r != null) CloseRaid(r);
                RemoveFriendsLetters(x.ts);
                DropFigure(f, x.colonist);
            }
        }

        /// <summary>T4. A def-less second gen step next to the town's own: the points are cut once (not twice), the record is the reduced one after the recount, one letter.</summary>
        private static bool FriendsBareStep(List<string> bad, FriendsFx x)
        {
            const string name = "friends bare step";
            Faction other = x.c.factionStates.Select(fs => fs.faction).FirstOrDefault(fa => fa != null && fa != x.faction && !fa.IsPlayer && !fa.defeated && fa != Faction.OfEmpire);
            if (other == null)
            {
                Log.Message(Tag + "no second faction for the friends bare step case (skipped)");
                return false;
            }
            Figure f = null;
            RaidMap r = null;
            try
            {
                f = TempFigure(FigureRole.Freed, x.ts);
                int letters = FriendsLetters(x.ts);
                TownMaps.Entries = 0;
                r = OpenRaid(bad, name, x.town, x.state, new[] { BareStep(other) }, expectedCut: 0.12f, minDefenders: 0);
                if (r == null) return true;
                Log.Message($"{Tag}{name}: {r.defenders} defenders after generation");
                if (r.defenders == 0)
                {
                    Log.Warning($"{Tag}SKIP {name}: the generated map has no defenders, so there is no garrison record to check");
                    return false;
                }
                if (TownMaps.Entries < 2)
                {
                    Log.Message($"{Tag}friends bare step found no place to run (entries {TownMaps.Entries}), case skipped");
                    return false;
                }
                TownMapStats st = TownMaps.Last;
                if (st == null || TownMaps.PlannedPoints(x.town, null, 0.12f) != st.points) AftermathFail(bad, name, $"the points are {st?.points:F1}, expected one cut of 12%: {TownMaps.PlannedPoints(x.town, null, 0.12f)}");
                if (!Near01(x.town.mapGarrison, x.town.garrison * (1f - 0.12f))) AftermathFail(bad, name, $"the record after the second step is {x.town.mapGarrison:F2}, expected {x.town.garrison * (1f - 0.12f):F2}");
                if (FriendsLetters(x.ts) != letters + 1) AftermathFail(bad, name, $"{FriendsLetters(x.ts) - letters} new letters, expected 1");
                return true;
            }
            finally
            {
                if (r != null) CloseRaid(r);
                RemoveFriendsLetters(x.ts);
                DropFigure(f, x.colonist);
            }
        }

        /// <summary>The map's points, defenders, layout and record: what a generation without friends must repeat exactly.</summary>
        private static (float points, int defenders, long layout, float record) Fingerprint(RaidMap r, CompSettlementLife town)
        {
            var g = new Generated { map = r.map, stats = TownMaps.Last };
            Inspect(g, town.Settlement);
            // KCSG's layouts are not seeded (System.Random): two maps of one town differ in defenders and layout, so only the points and the record can repeat.
            if (KcsgCompat.Generates(town.Settlement.Faction)) return (g.stats?.points ?? -1f, -1, 0L, town.mapGarrison);
            return (g.stats?.points ?? -1f, r.defenders, g.layoutHash, town.mapGarrison);
        }

        /// <summary>
        /// T5. With the setting off a friend changes nothing: the same points, defenders, layout and record as the map before there was a friend, skip "setting", no letter or entry,
        /// an empty inspect line, and nothing drawn from the random generator by the friends' entry points. Figures off is its own reason.
        /// </summary>
        private static bool FriendsOff(List<string> bad, FriendsFx x)
        {
            const string name = "friends off";
            int lastId = LastId(x.c);
            Figure f = null;
            bool setting = LivingWorldMod.Stored.friendsInside, figures = LivingWorldMod.Stored.figures;
            try
            {
                RaidMap g0 = OpenRaid(bad, name, x.town, x.state);
                if (g0 == null) return true;
                (float points, int defenders, long layout, float record) before = Fingerprint(g0, x.town);
                CloseRaid(g0);
                f = TempFigure(FigureRole.Freed, x.ts);
                int letters = FriendsLetters(x.ts);
                LivingWorldMod.Stored.friendsInside = false;
                RaidMap r = OpenRaid(bad, name, x.town, x.state);
                if (r == null) return true;
                try
                {
                    (float points, int defenders, long layout, float record) after = Fingerprint(r, x.town);
                    TownMapStats st = TownMaps.Last;
                    if (after.points != before.points || after.defenders != before.defenders || after.layout != before.layout || after.record != before.record)
                        AftermathFail(bad, name, $"with the setting off the map has points {after.points:F1}, {after.defenders} defenders, layout {after.layout}, record {after.record:F2}; without a friend {before.points:F1}, {before.defenders}, {before.layout}, {before.record:F2}");
                    if (st == null || st.friendSkip != "setting" || st.friendShare != 0f) AftermathFail(bad, name, $"the skip is '{st?.friendSkip ?? "none"}', expected 'setting'");
                    if (FriendsLetters(x.ts) != letters || FriendsEntries(x.c, lastId).Count != 0) AftermathFail(bad, name, "with the setting off a letter was sent or an entry made");
                    if (FriendsInside.InspectLine(x.town) != null) AftermathFail(bad, name, "with the setting off the inspect line is not empty");
                    (uint seed, uint iter) mark = RandMark();
                    FriendsInside.Notify_ColonyAttacked(x.ts);
                    FriendsInside.InspectLine(x.town);
                    FriendsInside.SkipReason(x.ts);
                    TownMaps.FlushFriendsLetter(r.map);
                    if (RandMark() != mark) AftermathFail(bad, name, "with the setting off the friends' entry points drew from the random generator");
                    LivingWorldMod.Stored.friendsInside = setting;
                    LivingWorldMod.Stored.figures = false;
                    if (FriendsInside.SkipReason(x.ts) != "figures") AftermathFail(bad, name, $"with figures off the skip is '{FriendsInside.SkipReason(x.ts)}', expected 'figures'");
                }
                finally
                {
                    LivingWorldMod.Stored.friendsInside = setting;
                    LivingWorldMod.Stored.figures = figures;
                    CloseRaid(r);
                }
                return true;
            }
            finally
            {
                LivingWorldMod.Stored.friendsInside = setting;
                LivingWorldMod.Stored.figures = figures;
                RemoveFriendsLetters(x.ts);
                DropFigure(f, x.colonist);
            }
        }

        /// <summary>T6. A town at peace with the colony has its map made before the attack makes it hostile: the friend does nothing there (skip "peaceful").</summary>
        private static bool FriendsPeaceful(List<string> bad, FriendsFx x)
        {
            const string name = "friends peaceful";
            FactionRelation toPlayer = x.faction.RelationWith(x.player), fromPlayer = x.player.RelationWith(x.faction);
            FactionRelationKind kindTo = toPlayer.kind, kindFrom = fromPlayer.kind;
            int goodwillTo = toPlayer.baseGoodwill, goodwillFrom = fromPlayer.baseGoodwill;
            Figure f = null;
            RaidMap r = null;
            try
            {
                f = TempFigure(FigureRole.Freed, x.ts);
                SetRaidRelation(x.faction, x.player, FactionRelationKind.Neutral, 0);
                if (FriendsInside.SkipReason(x.ts) != "peaceful") AftermathFail(bad, name, $"a neutral town gave '{FriendsInside.SkipReason(x.ts) ?? "none"}', expected 'peaceful'");
                int letters = FriendsLetters(x.ts);
                r = OpenRaid(bad, name, x.town, x.state);
                if (r == null) return true;
                TownMapStats st = TownMaps.Last;
                if (st == null || st.friendSkip != "peaceful" || st.points != TownMaps.PlannedPoints(x.town, null, 0f)) AftermathFail(bad, name, $"the map has skip '{st?.friendSkip ?? "none"}' and points {st?.points:F1}, expected 'peaceful' and the points without friends");
                if (FriendsLetters(x.ts) != letters) AftermathFail(bad, name, "a letter was sent for a town at peace");
                return true;
            }
            finally
            {
                toPlayer.kind = kindTo;
                toPlayer.baseGoodwill = goodwillTo;
                fromPlayer.kind = kindFrom;
                fromPlayer.baseGoodwill = goodwillFrom;
                if (r != null) CloseRaid(r);
                RemoveFriendsLetters(x.ts);
                DropFigure(f, x.colonist);
            }
        }

        /// <summary>T7. Who counts as inside (no map): a held or yielded town is out, and so is a friend who is captured, of another faction or from another town; each next to the same call with the friend back.</summary>
        private static bool FriendsGates(List<string> bad, FriendsFx x)
        {
            const string name = "friends gates";
            Figure f = null;
            try
            {
                f = TempFigure(FigureRole.Freed, x.ts);
                void Twin(string after)
                {
                    List<Figure> inside = FriendsInside.InsideOf(x.ts);
                    if (FriendsInside.SkipReason(x.ts) != null || inside.Count != 1 || inside[0] != f) AftermathFail(bad, name, $"after '{after}' the friend does not count again (skip {FriendsInside.SkipReason(x.ts) ?? "none"}, {inside.Count} inside)");
                }
                Twin("start");
                foreach (TributaryState state in new[] { TributaryState.Held, TributaryState.Yielded })
                {
                    var record = new TributaryRecord { settlementId = x.ts.ID, state = state };
                    x.c.tributaries.Add(record);
                    try
                    {
                        if (FriendsInside.SkipReason(x.ts) != "tributary") AftermathFail(bad, name, $"a {state} town gave '{FriendsInside.SkipReason(x.ts) ?? "none"}', expected 'tributary'");
                    }
                    finally
                    {
                        x.c.tributaries.Remove(record);
                    }
                    Twin($"a {state} record");
                }
                f.status = FigureStatus.Captured;
                if (FriendsInside.InsideOf(x.ts).Count != 0) AftermathFail(bad, name, "a captured friend counts as inside");
                f.status = FigureStatus.Active;
                Twin("captured");
                int factionId = f.factionId;
                f.factionId = factionId + 1000;
                if (FriendsInside.InsideOf(x.ts).Count != 0) AftermathFail(bad, name, "a friend of another faction counts as inside");
                f.factionId = factionId;
                Twin("another faction");
                f.homeId = x.ts.ID + 1000;
                if (FriendsInside.InsideOf(x.ts).Count != 0) AftermathFail(bad, name, "a friend from another town counts as inside");
                f.homeId = x.ts.ID;
                Twin("another town");
                return true;
            }
            finally
            {
                DropFigure(f, x.colonist);
            }
        }

        /// <summary>T8. The inspect line names the friend; with the setting off, or the town at peace, there is none.</summary>
        private static bool FriendsInspect(List<string> bad, FriendsFx x)
        {
            const string name = "friends inspect";
            Figure f = null;
            bool setting = LivingWorldMod.Stored.friendsInside;
            FactionRelation toPlayer = x.faction.RelationWith(x.player), fromPlayer = x.player.RelationWith(x.faction);
            FactionRelationKind kindTo = toPlayer.kind, kindFrom = fromPlayer.kind;
            int goodwillTo = toPlayer.baseGoodwill, goodwillFrom = fromPlayer.baseGoodwill;
            try
            {
                x.state.Set(200f, 1f);
                x.state.Healthy();
                x.town.prosperity = 0.5f;
                f = TempFigure(FigureRole.Freed, x.ts);
                string line = FriendsInside.InspectLine(x.town);
                if (line == null || !line.Contains(f.pawn.LabelShort)) AftermathFail(bad, name, $"the line '{line ?? "none"}' lacks {f.pawn.LabelShort}");
                LivingWorldMod.Stored.friendsInside = false;
                if (FriendsInside.InspectLine(x.town) != null) AftermathFail(bad, name, "the line shows with the setting off");
                LivingWorldMod.Stored.friendsInside = setting;
                SetRaidRelation(x.faction, x.player, FactionRelationKind.Neutral, 0);
                if (FriendsInside.InspectLine(x.town) != null) AftermathFail(bad, name, "the line shows for a town at peace");
                return true;
            }
            finally
            {
                LivingWorldMod.Stored.friendsInside = setting;
                toPlayer.kind = kindTo;
                toPlayer.baseGoodwill = goodwillTo;
                fromPlayer.kind = kindFrom;
                fromPlayer.baseGoodwill = goodwillFrom;
                DropFigure(f, x.colonist);
            }
        }

        /// <summary>The real relations call of an attack on the town: the postfix is on it, so this is what every attack path runs.</summary>
        private static void RealAttack(Settlement ts)
        {
            TaggedString letter = "";
            SettlementUtility.AffectRelationsOnAttacked(ts, ref letter);
        }

        /// <summary>
        /// T9. What the colonist feels. The real attack call gives a home memory, once per assault map (a repeat in the same map, or a call for an older map, does nothing, and aged memories
        /// stay aged), a new map renews it and draws no random number; a parent in the town makes it the kin memory and removes nothing; a death of a parent outside the colony's destruction
        /// of the town (an NPC raze, an unrelated death) gives no strong thought; a death inside it gives the strong thought next to vanilla's parent grief; prepared and switched-off saves feel nothing.
        /// </summary>
        private static bool FriendsThoughts(List<string> bad, FriendsFx x)
        {
            const string name = "friends thoughts";
            Pawn colonist = x.colonist;
            if (colonist == null)
            {
                Log.Message(Tag + "no colonist for the friends thoughts case (skipped)");
                return false;
            }
            Settlement ts = x.ts;
            LivingWorldComponent c = x.c;
            ThoughtDef myHome = LWThoughtDefOf.LW_AttackedMyHome, kinHome = LWThoughtDefOf.LW_AttackedKinHome, kinFell = LWThoughtDefOf.LW_KinFellInOurAttack;
            ThoughtDef Grief(Figure k) => PawnRelationDefOf.Parent.GetGenderSpecificDiedThought(k.pawn);
            bool Has(ThoughtDef def, Pawn other) => colonist.needs.mood.thoughts.memories.Memories.Any(m => m.def == def && m.otherPawn == other);
            int Count(ThoughtDef def) => MemoriesOf(colonist, def).Count;
            Figure NewKin(Settlement home = null) => TempFigure(FigureRole.Kin, home ?? ts, colonist, Gender.Male);
            void ParentOf(Figure k)
            {
                if (colonist.relations.DirectRelations.Count(r => r.def == PawnRelationDefOf.Parent) < 2) colonist.relations.AddDirectRelation(PawnRelationDefOf.Parent, k.pawn);
            }
            var made = new List<Figure>();
            var open = new List<RaidMap>();
            RaidMap Open(string what)
            {
                RaidMap map = OpenRaid(bad, what, x.town, x.state);
                if (map != null) open.Add(map);
                return map;
            }
            bool always = Kin.TestAlways;
            int generationShift = 0;
            Map shifted = null;
            bool prepared = c.preparedForRemoval, setting = LivingWorldMod.Stored.friendsInside;
            try
            {
                FriendsInside.ResetStatics();
                // 1. Home: the real call.
                RaidMap r1 = Open(name + " 1");
                if (r1 == null) return true;
                FactionRelationKind kind = x.faction.PlayerRelationKind;
                int goodwill = x.faction.PlayerGoodwill, messages = FriendsInside.StatAttackMessages;
                RealAttack(ts);
                if (x.faction.PlayerRelationKind != kind || x.faction.PlayerGoodwill != goodwill) AftermathFail(bad, name, "the attack call changed the relation of an already hostile town");
                if (Count(myHome) != 1 || FriendsInside.StatAttackMessages != messages + 1) AftermathFail(bad, name, $"1: {Count(myHome)} home memories and {FriendsInside.StatAttackMessages - messages} messages, expected 1 and 1");
                // 2. The same map again.
                MemoriesOf(colonist, myHome).ForEach(m => m.age = 1000);
                messages = FriendsInside.StatAttackMessages;
                RealAttack(ts);
                if (MemoriesOf(colonist, myHome).Any(m => m.age != 1000) || FriendsInside.StatAttackMessages != messages) AftermathFail(bad, name, "2: a second call for the same map renewed the memory or sent a message");
                // 3. An older map (the last one acted on forgotten).
                FriendsInside.ResetStatics();
                shifted = r1.map;
                shifted.generationTick -= 1;
                generationShift = 1;
                RealAttack(ts);
                if (MemoriesOf(colonist, myHome).Any(m => m.age != 1000) || FriendsInside.StatAttackMessages != messages) AftermathFail(bad, name, "3: a call for a map made in an earlier tick renewed the memory or sent a message");
                shifted.generationTick += generationShift;
                generationShift = 0;
                // 4. A new assault renews it; no random number is drawn.
                open.Remove(r1);
                CloseRaid(r1);
                RaidMap r2 = Open(name + " 4");
                if (r2 == null) return true;
                messages = FriendsInside.StatAttackMessages;
                (uint seed, uint iter) mark = RandMark();
                FriendsInside.Notify_ColonyAttacked(ts);
                if (Count(myHome) != 1 || MemoriesOf(colonist, myHome).Any(m => m.age != 0) || FriendsInside.StatAttackMessages != messages + 1) AftermathFail(bad, name, "4: a new assault did not renew the one home memory and send one message");
                if (RandMark() != mark) AftermathFail(bad, name, "4: the attack's thoughts drew from the random generator");
                // 5. An NPC raze: the parent dies, vanilla's grief follows, the strong thought does not.
                Kin.TestAlways = true;
                Figure k4 = NewKin();
                made.Add(k4);
                ParentOf(k4);
                Kin.Notify_HomeRazed(ts);
                if (!k4.pawn.Dead) AftermathFail(bad, name, "5: the parent did not die in the raze (fixture)");
                if (!Has(Grief(k4), k4.pawn) || Count(kinFell) != 0) AftermathFail(bad, name, $"5: after an NPC raze the colonist has the parent grief {Has(Grief(k4), k4.pawn)} and {Count(kinFell)} strong thoughts, expected true and 0");
                RemoveKinDiedLetters(colonist);
                DropFigure(k4, colonist);
                made.Remove(k4);
                // 6. An unrelated death while the assault map is open.
                Figure k3 = NewKin();
                made.Add(k3);
                k3.pawn.Kill(null);
                if (Count(kinFell) != 0) AftermathFail(bad, name, "6: a death outside the colony's destruction of the town gave the strong thought");
                DropFigure(k3, colonist);
                made.Remove(k3);
                // 7. A parent in the town: the kin memory, the home memory neither removed nor renewed.
                MemoriesOf(colonist, myHome).ForEach(m => m.age = 500);
                open.Remove(r2);
                CloseRaid(r2);
                RaidMap r3 = Open(name + " 7");
                if (r3 == null) return true;
                Figure k = NewKin();
                made.Add(k);
                ParentOf(k);
                messages = FriendsInside.StatAttackMessages;
                RealAttack(ts);
                if (!Has(kinHome, k.pawn)) AftermathFail(bad, name, "7: no kin memory about the parent");
                if (Count(myHome) != 1 || MemoriesOf(colonist, myHome).Any(m => m.age != 500)) AftermathFail(bad, name, "7: the home memory was removed or renewed by the kin case");
                if (FriendsInside.StatAttackMessages != messages + 1) AftermathFail(bad, name, $"7: {FriendsInside.StatAttackMessages - messages} messages, expected 1");
                // 8. A parent in another town: the one kin memory is about them now, the home memory about this town stays.
                Settlement other = c.activeSettlements.Select(l => l.Settlement).FirstOrDefault(s => s != ts && !s.Destroyed && s.Faction != null && !s.Faction.IsPlayer && !s.HasMap
                    && !c.roots.Exists(r => r.settlementId == s.ID) && !c.figures.Exists(f => f.role == FigureRole.Kin && f.homeId == s.ID));
                if (other == null) Log.Message(Tag + "no second town for the two towns step of friends thoughts (skipped)");
                else
                {
                    Figure k2 = NewKin(other);
                    made.Add(k2);
                    FriendsInside.Notify_ColonyAttacked(other);
                    if (!Has(kinHome, k2.pawn) || Has(kinHome, k.pawn) || Count(kinHome) != 1) AftermathFail(bad, name, "8: the kin memory is not about the parent in the other town only");
                    if (Count(myHome) != 1) AftermathFail(bad, name, "8: the attack on another town removed the home memory about this one");
                    DropFigure(k2, colonist);
                    made.Remove(k2);
                }
                colonist.needs.mood.thoughts.memories.TryGainMemory(kinHome, k.pawn);
                // 9. The colony destroys the town: the real kill and grief path inside the scope.
                int previous = FriendsInside.EnterPlayerRaze(ts.ID);
                try
                {
                    Kin.Notify_HomeRazed(ts);
                }
                finally
                {
                    FriendsInside.ExitPlayerRaze(previous);
                }
                if (!k.pawn.Dead) AftermathFail(bad, name, "9: the parent did not die in the raze (fixture)");
                if (!Has(Grief(k), k.pawn) || !Has(kinFell, k.pawn)) AftermathFail(bad, name, $"9: the colonist has the parent grief {Has(Grief(k), k.pawn)} and the strong thought {Has(kinFell, k.pawn)}, expected both");
                if (Has(kinHome, k.pawn)) AftermathFail(bad, name, "9: the kin memory was not replaced by the strong thought");
                RemoveKinDiedLetters(colonist);
                DropFigure(k, colonist);
                made.Remove(k);
                // 10. Twins: a prepared save and the setting off feel nothing, the same call on the same map does.
                colonist.needs.mood.thoughts.memories.RemoveMemoriesOfDef(myHome);
                colonist.needs.mood.thoughts.memories.RemoveMemoriesOfDef(kinHome);
                colonist.needs.mood.thoughts.memories.RemoveMemoriesOfDef(kinFell);
                open.Remove(r3);
                CloseRaid(r3);
                RaidMap r4 = Open(name + " 10");
                if (r4 == null) return true;
                FriendsInside.ResetStatics();
                messages = FriendsInside.StatAttackMessages;
                c.preparedForRemoval = true;
                FriendsInside.Notify_ColonyAttacked(ts);
                if (Count(myHome) != 0 || FriendsInside.StatAttackMessages != messages || FriendsInside.AttackSkipReason(ts) != "setting") AftermathFail(bad, name, "10: a prepared save felt the attack or did not skip at 'setting'");
                c.preparedForRemoval = prepared;
                LivingWorldMod.Stored.friendsInside = false;
                FriendsInside.Notify_ColonyAttacked(ts);
                if (Count(myHome) != 0 || FriendsInside.StatAttackMessages != messages || FriendsInside.AttackSkipReason(ts) != "setting") AftermathFail(bad, name, "10: the setting off felt the attack or did not skip at 'setting'");
                Figure k5 = NewKin();
                made.Add(k5);
                int scope = FriendsInside.EnterPlayerRaze(ts.ID);
                try
                {
                    if (FriendsInside.KinFellSkipReason(k5, k5.pawn) != "setting") AftermathFail(bad, name, $"10: inside the scope with the setting off the death gave '{FriendsInside.KinFellSkipReason(k5, k5.pawn) ?? "none"}', expected 'setting'");
                    LivingWorldMod.Stored.friendsInside = setting;
                    if (FriendsInside.KinFellSkipReason(k5, k5.pawn) != null) AftermathFail(bad, name, $"10: inside the scope the death gave '{FriendsInside.KinFellSkipReason(k5, k5.pawn)}', expected to act");
                }
                finally
                {
                    FriendsInside.ExitPlayerRaze(scope);
                }
                // The colonist's parent in the town (k5) would make the call the kin case, which comes first: the home memory is for a colonist with no parent there.
                DropFigure(k5, colonist);
                made.Remove(k5);
                FriendsInside.Notify_ColonyAttacked(ts);
                if (Count(myHome) != 1) AftermathFail(bad, name, "10: the same call on the same map with everything back on gave no home memory");
                return true;
            }
            finally
            {
                if (shifted != null && generationShift != 0) shifted.generationTick += generationShift;
                Kin.TestAlways = always;
                c.preparedForRemoval = prepared;
                LivingWorldMod.Stored.friendsInside = setting;
                foreach (Figure k in made.ToList()) DropFigure(k, colonist);
                foreach (RaidMap m in open) CloseRaid(m);
                RemoveKinDiedLetters(colonist);
            }
        }

        /// <summary>T10. The preparation for removing the mod takes the three thoughts from the colonist and empties the pending list (the other pawns' memories of them are put back: the preparation strips the whole world).</summary>
        private static bool FriendsPrepare(List<string> bad, FriendsFx x)
        {
            const string name = "friends prepare";
            Pawn colonist = x.colonist;
            if (colonist == null)
            {
                Log.Message(Tag + "no colonist for the friends prepare case (skipped)");
                return false;
            }
            Figure k = null;
            // The preparation strips every pawn in the world: what the others hold of the three thoughts is put back.
            ThoughtDef[] feature = { LWThoughtDefOf.LW_AttackedMyHome, LWThoughtDefOf.LW_AttackedKinHome, LWThoughtDefOf.LW_KinFellInOurAttack };
            var others = new List<(Pawn pawn, List<Thought_Memory> memories)>();
            foreach (Pawn p in PawnsFinder.AllMapsWorldAndTemporary_Alive.ToList())
            {
                MemoryThoughtHandler held = p.needs?.mood?.thoughts?.memories;
                if (p == colonist || held == null) continue;
                List<Thought_Memory> mine = held.Memories.Where(m => feature.Contains(m.def)).ToList();
                if (mine.Count > 0) others.Add((p, mine));
            }
            try
            {
                k = TempFigure(FigureRole.Kin, x.ts, colonist, Gender.Male);
                MemoryThoughtHandler memories = colonist.needs.mood.thoughts.memories;
                memories.TryGainMemory(LWThoughtDefOf.LW_AttackedMyHome);
                memories.TryGainMemory(LWThoughtDefOf.LW_AttackedKinHome, k.pawn);
                memories.TryGainMemory(LWThoughtDefOf.LW_KinFellInOurAttack, k.pawn);
                TownMaps.AddFriendsPending(new TownMaps.PendingFriends { mapId = int.MaxValue - 3, friendIds = new List<int>() });
                if (MemoriesOf(colonist, LWThoughtDefOf.LW_AttackedMyHome).Count + MemoriesOf(colonist, LWThoughtDefOf.LW_AttackedKinHome).Count + MemoriesOf(colonist, LWThoughtDefOf.LW_KinFellInOurAttack).Count != 3)
                    AftermathFail(bad, name, "the colonist did not take the three memories (fixture)");
                FriendsInside.Notify_PreparedForRemoval(x.c);
                if (memories.Memories.Any(m => m.def == LWThoughtDefOf.LW_AttackedMyHome || m.def == LWThoughtDefOf.LW_AttackedKinHome || m.def == LWThoughtDefOf.LW_KinFellInOurAttack))
                    AftermathFail(bad, name, "a thought of the feature is left on the colonist");
                if (TownMaps.pendingFriends.Count != 0) AftermathFail(bad, name, "the pending list is not empty");
                return true;
            }
            finally
            {
                DropFigure(k, colonist);
                foreach ((Pawn pawn, List<Thought_Memory> memories) in others)
                    foreach (Thought_Memory m in memories)
                        if (pawn.needs?.mood?.thoughts?.memories != null && !pawn.needs.mood.thoughts.memories.Memories.Contains(m)) pawn.needs.mood.thoughts.memories.Memories.Add(m);
            }
        }

        /// <summary>
        /// T12. Credit is for a friend's first help to a town: the second map with the same friend has the cut and the letter but no entry, deed or renown; a map with a second
        /// friend as well gets an entry for the new one only.
        /// </summary>
        private static bool FriendsRepeat(List<string> bad, FriendsFx x)
        {
            const string name = "friends repeat";
            int lastId = LastId(x.c);
            Figure fa = null, fb = null;
            RaidMap r = null;
            try
            {
                fa = TempFigure(FigureRole.Freed, x.ts);
                fb = TempFigure(FigureRole.Freed, x.ts);
                // Not inside until the third map: living in another town, not captured. A captured figure is not one the mod keeps, so vanilla may redress it as a
                // defender while a map is generated (the redress resets its guest status, which puts a captured figure back to active): a coin flip per run.
                fb.homeId = x.ts.ID + 1000;
                if (!Figures.ShouldKeep(fb.pawn) || !Figures.ShouldKeep(fa.pawn)) AftermathFail(bad, name, "the friends are not kept from vanilla's redress of world pawns (fixture)");
                int renown = Legends.Renown(x.c), letters = FriendsLetters(x.ts), deedsA = fa.deeds.Count, deedsB = fb.deeds.Count;
                // 1. The first help.
                r = OpenRaid(bad, name, x.town, x.state, expectedCut: 0.12f);
                if (r == null) return true;
                if (FriendsEntries(x.c, lastId).Count != 1 || fa.deeds.Count != deedsA + 1 || Legends.Renown(x.c) != renown + 1) AftermathFail(bad, name, $"1: {FriendsEntries(x.c, lastId).Count} entries, {fa.deeds.Count - deedsA} deeds, renown {Legends.Renown(x.c) - renown:+#;-#;0}, expected 1, 1, +1");
                CloseRaid(r);
                r = null;
                // 2. The same friend again: the cut and the letter, no credit.
                if (FriendsInside.InsideOf(x.ts).Count != 1) AftermathFail(bad, name, $"2: {FriendsInside.InsideOf(x.ts).Count} friends inside before the map, expected 1 (fixture)");
                letters = FriendsLetters(x.ts);
                r = OpenRaid(bad, name, x.town, x.state, expectedCut: 0.12f);
                if (r == null) return true;
                TownMapStats st = TownMaps.Last;
                if (FriendsLetters(x.ts) != letters + 1) AftermathFail(bad, name, $"2: {FriendsLetters(x.ts) - letters} new letters, expected 1");
                if (FriendsEntries(x.c, lastId).Count != 1 || fa.deeds.Count != deedsA + 1 || Legends.Renown(x.c) != renown + 1) AftermathFail(bad, name, "2: the second help made an entry, a deed or renown");
                if (st == null || Math.Abs(st.friendCut - 0.12f) > Eps) AftermathFail(bad, name, $"2: the cut is {st?.friendCut:F3}, expected 0.12");
                CloseRaid(r);
                r = null;
                // 3. A new friend with the old one: an entry for the new one only.
                fb.homeId = x.ts.ID;
                if (FriendsInside.InsideOf(x.ts).Count != 2) AftermathFail(bad, name, $"3: {FriendsInside.InsideOf(x.ts).Count} friends inside before the map, expected 2 (fixture)");
                letters = FriendsLetters(x.ts);
                r = OpenRaid(bad, name, x.town, x.state, expectedCut: 0.24f);
                if (r == null) return true;
                string text = LetterText(LastFriendsLetter(x.ts));
                if (FriendsLetters(x.ts) != letters + 1 || !text.Contains(fa.name) || !text.Contains(fb.name)) AftermathFail(bad, name, $"3: the letter '{text}' does not name both friends");
                List<ChronicleEntry> entries = FriendsEntries(x.c, lastId);
                if (entries.Count != 2 || !entries[1].text.Contains(fb.name) || entries[1].text.Contains(fa.name) || entries[1].figures == null || !entries[1].figures.SequenceEqual(new[] { fb.id }))
                    AftermathFail(bad, name, $"3: {entries.Count} entries, expected a second one for {fb.name} only");
                if (fb.deeds.Count != deedsB + 1 || fa.deeds.Count != deedsA + 1 || Legends.Renown(x.c) != renown + 2) AftermathFail(bad, name, $"3: deeds {fa.deeds.Count - deedsA}/{fb.deeds.Count - deedsB}, renown {Legends.Renown(x.c) - renown:+#;-#;0}, expected 1/1 and +2 in all");
                return true;
            }
            finally
            {
                if (r != null) CloseRaid(r);
                RemoveFriendsLetters(x.ts);
                DropFigure(fa, x.colonist);
                DropFigure(fb, x.colonist);
            }
        }

        // T11: the credit rule and the pending list across a save (the plan's halfway reload).

        private static int friendsReload, friendsFigureId = -1, friendsTownId = -1, friendsEntryCount, friendsDeedCount, friendsRenown, friendsLetterCount, friendsLastId;
        private static readonly List<string> friendsProblems = new List<string>();

        /// <summary>A map made and removed again for the town as hostile, in a healthy state, with the town and its relation put back.</summary>
        private static Generated GenerateHostile(CompSettlementLife town)
        {
            Settlement ts = town.Settlement;
            Faction faction = ts.Faction, player = Faction.OfPlayer;
            FactionRelation toPlayer = faction.RelationWith(player), fromPlayer = player.RelationWith(faction);
            FactionRelationKind kindTo = toPlayer.kind, kindFrom = fromPlayer.kind;
            int goodwillTo = toPlayer.baseGoodwill, goodwillFrom = fromPlayer.baseGoodwill;
            var state = new TownState(town);
            try
            {
                if (!faction.HostileTo(player)) SetRaidRelation(faction, player, FactionRelationKind.Hostile, -80);
                state.Set(200f, 1f);
                state.Healthy();
                return GenerateAndRemove(ts);
            }
            finally
            {
                toPlayer.kind = kindTo;
                toPlayer.baseGoodwill = goodwillTo;
                fromPlayer.kind = kindFrom;
                fromPlayer.baseGoodwill = goodwillFrom;
                state.Restore();
            }
        }

        /// <summary>
        /// Before the save: a friend, a map made and removed (one letter, one entry, one deed), a stale pending entry. The state stays: the credit is in the chronicle the save keeps. Runs before
        /// the world check's snapshot, so the snapshot includes what this leaves.
        /// </summary>
        private static void FriendsBeforeSave()
        {
            friendsProblems.Clear();
            AutoTest.AfterReload.Add(FriendsAfterReload);
            try
            {
                LivingWorldComponent c = LivingWorldComponent.Instance;
                CompSettlementLife town = FindMapFixture(c, empire: false, prefer: fa => fa.def.permanentEnemy);
                if (town == null)
                {
                    friendsProblems.Add("no town for the friends reload case");
                    return;
                }
                Settlement ts = town.Settlement;
                friendsLastId = LastId(c);
                Figure f = TempFigure(FigureRole.Freed, ts);
                friendsFigureId = f.id;
                friendsTownId = ts.ID;
                Generated g = GenerateHostile(town);
                if (g.stats == null || g.stats.friendCut <= 0f || FriendsLetters(ts) != 1 || FriendsEntries(c, friendsLastId).Count != 1 || f.deeds.Count != 1)
                    friendsProblems.Add($"before the save: the map gave cut {g.stats?.friendCut:F3} (skip {g.stats?.friendSkip ?? g.skip ?? "none"}), {FriendsLetters(ts)} letters, {FriendsEntries(c, friendsLastId).Count} entries, {f.deeds.Count} deeds, expected a cut, 1, 1, 1");
                TownMaps.AddFriendsPending(new TownMaps.PendingFriends { mapId = int.MaxValue - 2, friendIds = new List<int>() });
                friendsEntryCount = FriendsEntries(c).Count;
                friendsDeedCount = f.deeds.Count;
                friendsRenown = Legends.Renown(c);
                friendsLetterCount = FriendsLetters(ts);
                friendsReload = 1;
            }
            catch (Exception e)
            {
                friendsProblems.Add($"before the save: {e.GetType().Name}: {e.Message}");
            }
        }

        /// <summary>After the load: nothing pending and nothing sent by the load; a map for the same town sends a letter but credits nobody again; the case is cleaned up.</summary>
        private static void FriendsAfterReload()
        {
            if (friendsFigureId < 0) return;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            Figure f = null;
            try
            {
                if (TownMaps.pendingFriends.Count != 0) friendsProblems.Add($"after the load {TownMaps.pendingFriends.Count} pending entries are left");
                f = Figures.ById(friendsFigureId);
                if (f == null)
                {
                    friendsProblems.Add("after the load the friend is gone");
                    return;
                }
                CompSettlementLife town = c.activeSettlements.FirstOrDefault(l => l.Settlement.ID == friendsTownId);
                if (town == null)
                {
                    friendsProblems.Add("after the load the town is gone");
                    return;
                }
                Settlement ts = town.Settlement;
                if (f.deeds.Count != friendsDeedCount || FriendsEntries(c).Count != friendsEntryCount || Legends.Renown(c) != friendsRenown || FriendsLetters(ts) != friendsLetterCount)
                    friendsProblems.Add($"after the load deeds {f.deeds.Count}/{friendsDeedCount}, entries {FriendsEntries(c).Count}/{friendsEntryCount}, renown {Legends.Renown(c)}/{friendsRenown}, letters {FriendsLetters(ts)}/{friendsLetterCount}: the load sent or made something");
                Generated g = GenerateHostile(town);
                if (g.stats == null || g.stats.friendCut <= 0f) friendsProblems.Add($"after the load the map had no cut (skip {g.stats?.friendSkip ?? g.skip ?? "none"})");
                if (FriendsLetters(ts) != friendsLetterCount + 1 || FriendsEntries(c).Count != friendsEntryCount || f.deeds.Count != friendsDeedCount || Legends.Renown(c) != friendsRenown)
                    friendsProblems.Add($"after the load the credit rule: letters {FriendsLetters(ts) - friendsLetterCount:+#;-#;0}, entries {FriendsEntries(c).Count - friendsEntryCount:+#;-#;0}, deeds {f.deeds.Count - friendsDeedCount:+#;-#;0}, renown {Legends.Renown(c) - friendsRenown:+#;-#;0}, expected +1, 0, 0, 0");
                RemoveFriendsLetters(ts);
            }
            catch (Exception e)
            {
                friendsProblems.Add($"after the load: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                DropFigure(f, null);
                // RollbackAfter (Chronicle is read-only for this stream) is the one call that also puts back the digest and the counts, so it takes every entry after the id: say so if it takes another's.
                int foreign = c.chronicle.entries.Count(e => e.id > friendsLastId && e.def != LWChronicleDefOf.LW_FriendsInside && e.def != LWChronicleDefOf.LW_FigureDied);
                if (foreign > 0) Log.Message($"{Tag}friends reload: the rollback also takes {foreign} entries of other defs after id {friendsLastId}");
                c.chronicle.RollbackAfter(friendsLastId);
                friendsReload = 2;
            }
        }

        /// <summary>The plan's verdict on the reload case.</summary>
        private static void FriendsReloadResult(List<string> bad)
        {
            if (friendsReload == 0 && friendsProblems.Count == 0)
            {
                // A lost registration must not read as a pass: the hook has to be in the plan's list, and then only a run without a halfway save is a skip.
                if (!AutoTest.BeforeSave.Contains(FriendsBeforeSave)) friendsProblems.Add("FriendsBeforeSave is not registered for the halfway save");
                else
                {
                    Log.Message($"{Tag}friends reload: SKIP (no halfway save)");
                    return;
                }
            }
            if (friendsReload == 1) friendsProblems.Add("AfterReload never ran");
            foreach (string p in friendsProblems) bad.Add("townmap (friends reload): " + p);
            Log.Message($"{Tag}friends reload: {(friendsProblems.Count == 0 ? "PASS" : "FAIL")}");
        }

        // ---- Sieges (specs/wars.md): the storm and the colony's attack on a camp, on real maps of the aftermath's town ----

        /// <summary>
        /// The besieger of the siege cases: a simulated faction (the bridge gives its lords a context) hostile to the town's owner, that can field a combat group, with an
        /// active town on the same layer (the nearest one). One not at war with the owner is preferred, so a storm moves no war's score.
        /// </summary>
        private static bool SiegeAttacker(LivingWorldComponent c, Settlement ts, out Faction attacker, out CompSettlementLife from)
        {
            attacker = null;
            from = null;
            Faction owner = ts.Faction;
            bool atWar = false;
            foreach (FactionState fs in c.factionStates)
            {
                Faction f = fs.faction;
                if (!FactionState.IsSimulated(f) || f == owner || f.defeated || owner == null || !f.HostileTo(owner) || c.ExistingStateFor(f) == null) continue;
                if (f.def.pawnGroupMakers == null || !f.def.pawnGroupMakers.Any(m => m.kindDef == PawnGroupKindDefOf.Combat)) continue;
                bool war = Diplomacy.ActiveWar(c, f, owner) != null;
                if (attacker != null && war) continue;
                CompSettlementLife nearest = null;
                float best = float.MaxValue;
                foreach (CompSettlementLife s in c.activeSettlements)
                {
                    if (!s.Active || s.Settlement.Faction != f || s.Settlement.Tile.Layer != ts.Tile.Layer) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, ts.Tile);
                    if (d < best)
                    {
                        best = d;
                        nearest = s;
                    }
                }
                if (nearest == null) continue;
                attacker = f;
                from = nearest;
                atWar = war;
                if (!atWar) break;
            }
            return attacker != null;
        }

        /// <summary>A war band of 150 (paid as much) of the faction, arrived at the town: it camps before the walls when the town has a window (the caller checks).</summary>
        private static WorldParty SiegeCamp(Faction f, CompSettlementLife from, Settlement ts)
        {
            WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, f, from.Settlement, ts);
            band.strength = band.strengthPaid = 150f;
            band.Tile = ts.Tile;
            band.kind.Worker.ArrivedAtDestination(band);
            return band;
        }

        /// <summary>
        /// m-siege. A band camped before the town, its window already over on the real clock, does not storm while the colony's raid map of the town is open, nor with the
        /// setting off. The case then removes the map itself, and the next step at the same tick ends the siege one of the ways the arrival code allows (a battle, the
        /// owner-change path, a call-off of a razed or inactive town), logged which. The raze and capture roll is off; what a battle writes to the town, both factions,
        /// a war and the chronicle is put back.
        /// </summary>
        private static bool SiegeWaits(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state)
        {
            const string name = "siege waits for the assault map";
            Settlement ts = town.Settlement;
            Faction owner = ts.Faction;
            if (!SiegeAttacker(c, ts, out Faction f, out CompSettlementLife from))
            {
                Log.Message($"{Tag}no simulated faction hostile to {owner?.Name ?? "nobody"} with an active town and combat groups, aftermath {name} skipped");
                return false;
            }
            bool sieges = LivingWorldMod.Stored.sieges, noFall = Battle.TestNoFall;
            int busy = Sieges.TestBusyTownId, armsFactionId = town.armsFactionId, lastId = LastId(c);
            float armsSupplied = town.armsSupplied, unrest = town.unrest;
            War war = Diplomacy.ActiveWar(c, f, owner);
            float score = war?.score ?? 0f;
            int warBattles = war?.battles ?? 0;
            WorldParty band = null;
            RaidMap r = null;
            Saved saved = null;
            try
            {
                LivingWorldMod.Stored.sieges = true;
                Battle.TestNoFall = true; // a storm may plunder the fixture town, never take or raze it
                Sieges.TestBusyTownId = -1;
                if (!Sieges.Active)
                {
                    AftermathFail(bad, name, "sieges are off with the setting on (prepared for removal?) (fixture)");
                    return true;
                }
                if (town.Tier.order < Tuning.T.siegeMinTier) town.population = 100f;
                band = SiegeCamp(f, from, ts);
                if (band.Destroyed || !band.Besieging)
                {
                    AftermathFail(bad, name, $"{f.Name}'s band did not camp before {ts.Label} (tier {town.Tier.order}, window {Sieges.WindowTicks(town)}, destroyed {band.Destroyed}, phase {band.phase})");
                    return true;
                }
                r = OpenRaid(bad, name, town, state);
                if (r == null) return true;
                if (!ts.HasMap)
                {
                    AftermathFail(bad, name, $"{ts.Label} has no map with the raid open (fixture)");
                    return true;
                }
                // Whatever battle the steps fight (the one expected after the removal, or one that should not happen), it is taken back.
                FactionState fa = c.ExistingStateFor(f), fd = c.ExistingStateFor(owner);
                if (fa != null && fd != null) saved = new Saved(c, town, fa, fd);
                int now = Find.TickManager.TicksGame, until = now - 1, battles = HistoryTotals.Battles;
                band.siegeUntilTick = until; // overdue on the real clock: only the map holds the storm back
                bool Waits(string when)
                {
                    if (HistoryTotals.Battles == battles && !band.Destroyed && band.Besieging && band.phase == PartyPhase.Outbound && band.siegeUntilTick == until) return true;
                    AftermathFail(bad, name, $"{when}: battles +{HistoryTotals.Battles - battles}, destroyed {band.Destroyed}, besieging {band.Besieging} (until {band.siegeUntilTick}, set {until}), "
                        + $"phase {band.phase}: the band did not wait for the map");
                    return false;
                }
                Sieges.Step(band, now);
                bool waited = Waits("with the map open");
                LivingWorldMod.Stored.sieges = false;
                Sieges.Step(band, now);
                waited &= Waits("with the map open and the setting off");
                LivingWorldMod.Stored.sieges = true;
                if (!waited) return true;

                // The real removal, then a step at the same tick.
                CloseRaid(r);
                Faction ownerNow = ts.Faction;
                bool standing = !ts.Destroyed && town.Active;
                battles = HistoryTotals.Battles;
                Sieges.Step(band, now);
                int fought = HistoryTotals.Battles - battles;
                string outcome = null;
                if (fought == 1 && !band.Besieging && (band.Destroyed || band.phase == PartyPhase.Returning))
                    outcome = band.Destroyed ? "one battle, the band is spent" : $"one battle, the band goes home with {band.strength:F0}";
                else if (fought == 0 && ownerNow != owner && ownerNow == f && band.Destroyed)
                    outcome = "the owner-change path: the town is the band's own, it reinforced it";
                else if (fought == 0 && ownerNow != owner && ownerNow != f && !band.Destroyed && band.Besieging && band.siegeFactionId == ownerNow?.loadID)
                    outcome = "the owner-change path: a fresh siege against the new owner";
                else if (fought == 0 && !standing && !band.Destroyed && !band.Besieging && band.phase == PartyPhase.Returning && Near(band.strength, band.strengthPaid))
                    outcome = "the town is razed or inactive: called off";
                if (outcome == null)
                    AftermathFail(bad, name, $"after the map's removal the step left battles +{fought}, destroyed {band.Destroyed}, besieging {band.Besieging} (until {band.siegeUntilTick}, faction {band.siegeFactionId}), "
                        + $"phase {band.phase}, strength {band.strength:F1} of {band.strengthPaid:F1} paid, owner {ownerNow?.Name ?? "none"} (was {owner.Name}), standing {standing}");
                else Log.Message($"{Tag}aftermath {name}: {f.Name}'s band waited out the map of {ts.Label} (also with the setting off); after its removal: {outcome}");
                return true;
            }
            finally
            {
                if (r != null) CloseRaid(r);
                if (band != null && !band.Destroyed) band.Disband();
                saved?.Restore();
                town.unrest = unrest;
                town.armsSupplied = armsSupplied;
                town.armsFactionId = armsFactionId;
                if (war != null)
                {
                    war.score = score;
                    war.battles = warBattles;
                }
                LivingWorldMod.Stored.sieges = sieges;
                Battle.TestNoFall = noFall;
                Sieges.TestBusyTownId = busy;
                c.chronicle.RollbackAfter(lastId);
            }
        }

        /// <summary>
        /// m-relief. The real end of the colony's attack on a camp, headless: a group made through <see cref="Interception.MakeEncounterLord"/> on the town's map (only a
        /// battlefield), tied to a camped band, and ended by vanilla. (a) Broken: every pawn killed, the lord removed with the last one: the siege breaks (not credited, the
        /// town is hostile to the colony), no raid entry, no party home, and a second removal notification does nothing. (c) Orphan: the band gone before the end: nothing.
        /// (d) An ordinary interception's group: measured too, and its end is still the raid's. (b) Held through the map's removal: one of a bigger group killed, the map
        /// closed (the standing pawns stay in the lord's list): the siege goes on with the band's strength cut by the share that fell. Figures are off for the case (no
        /// warlord registered from, or swapped into, its groups); every band, context and pawn of the case is taken away again.
        /// </summary>
        private static bool SiegeReliefEnd(List<string> bad, LivingWorldComponent c, CompSettlementLife town, TownState state)
        {
            const string name = "siege relief end";
            Settlement ts = town.Settlement;
            if (!SiegeAttacker(c, ts, out Faction f, out CompSettlementLife from))
            {
                Log.Message($"{Tag}no simulated faction hostile to {ts.Faction?.Name ?? "nobody"} with an active town and combat groups, aftermath {name} skipped");
                return false;
            }
            bool sieges = LivingWorldMod.Stored.sieges, figures = LivingWorldMod.Stored.figures;
            float fromGarrison = from.garrison;
            int lastId = LastId(c);
            var bands = new List<WorldParty>();
            // Every context made from here on is the case's (nothing else runs in between; a town map's own lord gets none off the colony's maps).
            var contexts = new HashSet<IncidentContext>(c.contexts);
            RaidMap r = null;

            WorldParty Camp(string variant)
            {
                WorldParty b = SiegeCamp(f, from, ts);
                bands.Add(b);
                if (!b.Destroyed && b.Besieging) return b;
                AftermathFail(bad, name, $"({variant}) {f.Name}'s band did not camp before {ts.Label} (tier {town.Tier.order}, destroyed {b.Destroyed}, phase {b.phase})");
                return null;
            }

            // The group, spawned near the map's centre; the pawns are the map's to take away at its removal (Dispose discards those the world did not have).
            List<Pawn> Pawns(float points)
            {
                List<Pawn> pawns = PawnGroupMakerUtility.GeneratePawns(new PawnGroupMakerParms
                {
                    groupKind = PawnGroupKindDefOf.Combat,
                    faction = f,
                    points = Math.Max(points, f.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat)),
                    tile = ts.Tile,
                    generateFightersOnly = true,
                }).ToList();
                foreach (Pawn p in pawns) GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(r.map.Center, r.map, 20), r.map);
                r.made.AddRange(pawns);
                return pawns;
            }

            IncidentContext Ctx(WorldParty band, int defended) => new IncidentContext
            {
                id = c.NextId(),
                kind = ContextKind.Raid,
                partyId = band?.ID ?? -1,
                defendedTownId = defended,
                originId = from.Settlement.ID,
                originName = from.Settlement.Label,
                factionId = f.loadID,
                points = 150f,
                strengthPaid = 150f,
                createdTicks = Find.TickManager.TicksGame,
            };

            // The lord as an encounter makes it, with its context checked: tied to the lord, the defended town, the combat power of the group it ended up with.
            Lord Lead(string variant, WorldParty band, int defended, float points, out IncidentContext made)
            {
                made = null;
                List<Pawn> pawns = Pawns(points);
                if (pawns.Count == 0)
                {
                    AftermathFail(bad, name, $"({variant}) {f.Name} made no combat pawns at {points:F0} points (fixture)");
                    return null;
                }
                Lord lord = Interception.MakeEncounterLord(f, r.map, pawns, Ctx(band, defended));
                made = Bridge.ContextOf(lord);
                float sum = lord.ownedPawns.Sum(p => p.kindDef?.combatPower ?? 40f);
                if (made == null) AftermathFail(bad, name, $"({variant}) the encounter's lord has no context");
                else
                {
                    if (made.defendedTownId != defended) AftermathFail(bad, name, $"({variant}) the context defends {made.defendedTownId}, expected {defended}");
                    if (made.generatedPower <= 0f || Math.Abs(made.generatedPower - sum) > 0.01f)
                        AftermathFail(bad, name, $"({variant}) generatedPower {made.generatedPower:F2}, the group's combat power is {sum:F2} ({lord.ownedPawns.Count} pawns)");
                }
                return lord;
            }

            // Every pawn of the group killed: the lord removes itself with the last one, synchronously.
            void KillAll(string variant, Lord lord)
            {
                foreach (Pawn p in lord.ownedPawns.ToList())
                    if (!p.Dead) p.Kill(null);
                if (r.map.lordManager.lords.Contains(lord)) AftermathFail(bad, name, $"({variant}) the lord outlived its pawns ({lord.ownedPawns.Count} left) (fixture)");
            }

            (int broken, int held, int returns, int raidEnded, int brokeSiege, int contexts) Snap() =>
                (Sieges.StatBroken, Sieges.StatHeld, Bridge.StatReturns, c.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_RaidEnded),
                    c.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_ColonyBrokeSiege), c.contexts.Count);

            try
            {
                LivingWorldMod.Stored.sieges = true;
                LivingWorldMod.Stored.figures = false;
                if (!Sieges.Active)
                {
                    AftermathFail(bad, name, "sieges are off with the setting on (prepared for removal?) (fixture)");
                    return true;
                }

                // Map 1: broken, orphan, an ordinary interception.
                r = OpenRaid(bad, name, town, state);
                if (r == null) return true;
                {
                    var s0 = Snap();
                    WorldParty b = Camp("a");
                    if (b != null)
                    {
                        b.siegeEngagedTick = Find.TickManager.TicksGame;
                        Lord lord = Lead("a", b, ts.ID, 150f, out IncidentContext made);
                        if (lord != null)
                        {
                            int errors = AutoTest.ErrorCount;
                            KillAll("a", lord);
                            var s1 = Snap();
                            if (AutoTest.ErrorCount != errors) AftermathFail(bad, name, $"(a) {AutoTest.ErrorCount - errors} errors while the group fell");
                            if (s1.broken != s0.broken + 1) AftermathFail(bad, name, $"(a) broken +{s1.broken - s0.broken} (held +{s1.held - s0.held}), expected +1: the end of the fight did not break the siege");
                            if (b.Besieging || !(b.Destroyed || b.phase == PartyPhase.Returning)) AftermathFail(bad, name, $"(a) the band is besieging {b.Besieging}, destroyed {b.Destroyed}, phase {b.phase}: expected gone or going home");
                            if (s1.brokeSiege != s0.brokeSiege) AftermathFail(bad, name, $"(a) {s1.brokeSiege - s0.brokeSiege} LW_ColonyBrokeSiege entries for a town hostile to the colony");
                            if (s1.raidEnded != s0.raidEnded || s1.returns != s0.returns) AftermathFail(bad, name, $"(a) raid entries +{s1.raidEnded - s0.raidEnded}, parties home +{s1.returns - s0.returns}: a relief ended as a raid");
                            if (s1.contexts != s0.contexts || (made != null && c.contexts.Contains(made))) AftermathFail(bad, name, $"(a) the context is still there ({s1.contexts} contexts, {s0.contexts} before)");
                            // Exactly once: the context went first, so another notification for the same lord finds nothing.
                            errors = AutoTest.ErrorCount;
                            Bridge.Notify_LordRemoved(lord);
                            var s2 = Snap();
                            if (s2 != s1 || AutoTest.ErrorCount != errors) AftermathFail(bad, name, $"(a) a second removal notification changed the counters {s1} -> {s2} or logged {AutoTest.ErrorCount - errors} errors");
                            Log.Message($"{Tag}aftermath {name} (a): {made?.generatedPower:F0} power killed, the band {(b.Destroyed ? "is gone" : $"goes home with {b.strength:F0}")}");
                        }
                    }
                }
                {
                    var s0 = Snap();
                    WorldParty b = Camp("c");
                    if (b != null)
                    {
                        Lord lord = Lead("c", b, ts.ID, 150f, out IncidentContext made);
                        if (lord != null)
                        {
                            b.Disband();
                            int errors = AutoTest.ErrorCount;
                            KillAll("c", lord);
                            var s1 = Snap();
                            if (AutoTest.ErrorCount != errors) AftermathFail(bad, name, $"(c) {AutoTest.ErrorCount - errors} errors at the end of a fight whose band is gone");
                            if (s1.broken != s0.broken || s1.held != s0.held || s1.returns != s0.returns || s1.raidEnded != s0.raidEnded)
                                AftermathFail(bad, name, $"(c) with the band gone: broken +{s1.broken - s0.broken}, held +{s1.held - s0.held}, parties home +{s1.returns - s0.returns}, raid entries +{s1.raidEnded - s0.raidEnded}, expected none");
                            if (s1.contexts != s0.contexts || (made != null && c.contexts.Contains(made))) AftermathFail(bad, name, $"(c) the context is still there ({s1.contexts} contexts, {s0.contexts} before)");
                        }
                    }
                }
                {
                    var s0 = Snap();
                    Lord lord = Lead("d", null, -1, 150f, out IncidentContext made);
                    if (lord != null)
                    {
                        KillAll("d", lord);
                        var s1 = Snap();
                        if (s1.raidEnded != s0.raidEnded + 1) AftermathFail(bad, name, $"(d) raid entries +{s1.raidEnded - s0.raidEnded}, expected +1: an ordinary interception's group did not end as a raid");
                        if (s1.broken != s0.broken || s1.held != s0.held) AftermathFail(bad, name, $"(d) an ordinary interception counted as a relief (broken +{s1.broken - s0.broken}, held +{s1.held - s0.held})");
                        if (s1.returns != s0.returns) AftermathFail(bad, name, $"(d) parties home +{s1.returns - s0.returns} with no pawn exited");
                        if (s1.contexts != s0.contexts || (made != null && c.contexts.Contains(made))) AftermathFail(bad, name, $"(d) the context is still there ({s1.contexts} contexts, {s0.contexts} before)");
                    }
                }
                CloseRaid(r);

                // Map 2: held through the map's removal.
                r = OpenRaid(bad, name, town, state);
                if (r == null) return true;
                {
                    var s0 = Snap();
                    WorldParty b = Camp("b");
                    Lord lord = null;
                    IncidentContext made = null;
                    if (b != null)
                    {
                        b.siegeEngagedTick = Find.TickManager.TicksGame;
                        lord = Lead("b", b, ts.ID, 400f, out made);
                    }
                    if (lord != null && made != null)
                    {
                        int count = lord.ownedPawns.Count;
                        // One loss of four or more stays under vanilla's flee threshold (40 % at the least); the weakest, so the share standing stays above the broken line.
                        if (count >= 4) lord.ownedPawns.OrderBy(p => p.kindDef?.combatPower ?? 40f).First().Kill(null);
                        float standing = lord.ownedPawns.Where(p => !p.Dead).Sum(p => p.kindDef?.combatPower ?? 40f), gen = made.generatedPower;
                        if (lord.CurLordToil is LordToil_PanicFlee)
                            Log.Message($"{Tag}aftermath {name} (b): the group of {count} fled after one loss, the held variant is skipped (SKIP)");
                        else
                        {
                            CloseRaid(r); // vanilla: the pawns passed to the world without telling the lord, then every lord removed
                            var s1 = Snap();
                            float want = gen > 0f ? 150f * standing / gen : -1f;
                            if (s1.held != s0.held + 1 || s1.broken != s0.broken) AftermathFail(bad, name, $"(b) held +{s1.held - s0.held}, broken +{s1.broken - s0.broken}, expected held +1: the map's removal did not end the fight as held");
                            if (b.Destroyed || !b.Besieging) AftermathFail(bad, name, $"(b) the band is destroyed {b.Destroyed}, besieging {b.Besieging}, phase {b.phase}: the siege should go on");
                            if (Math.Abs(b.strength - want) > 0.5f) AftermathFail(bad, name, $"(b) the band's strength is {b.strength:F2}, expected {want:F2} (150 x {standing:F0} standing of {gen:F0})");
                            if (b.siegeEngagedTick != -1) AftermathFail(bad, name, $"(b) the band is still engaged ({b.siegeEngagedTick})");
                            if (s1.raidEnded != s0.raidEnded || s1.returns != s0.returns) AftermathFail(bad, name, $"(b) raid entries +{s1.raidEnded - s0.raidEnded}, parties home +{s1.returns - s0.returns}: a relief ended as a raid");
                            if (c.contexts.Contains(made)) AftermathFail(bad, name, "(b) the context is still there after the map's removal");
                            Log.Message($"{Tag}aftermath {name} (b): {count} pawns, {standing:F0} of {gen:F0} power standing at the map's removal, the band holds with {b.strength:F1}");
                        }
                    }
                }
                return true;
            }
            finally
            {
                if (r != null) CloseRaid(r);
                foreach (WorldParty b in bands)
                    if (!b.Destroyed) b.Disband();
                c.contexts.RemoveAll(x => !contexts.Contains(x));
                from.garrison = fromGarrison; // the ordinary interception's end charges its home for the fallen
                LivingWorldMod.Stored.sieges = sieges;
                LivingWorldMod.Stored.figures = figures;
                c.chronicle.RollbackAfter(lastId);
            }
        }
    }
}
