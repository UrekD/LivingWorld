using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "xenotypes" (D4, Biotech): the peoples of the towns. The seed (vanilla's xenotypes for the faction, a border blend), the owner's pull, neighbours,
    /// trade, conquest, settlers, hook failures, the generation postfix (the raid path, traders, kinds left alone, the total, the cost anchor, no random
    /// numbers, in place, no seeding inside a generation, a town's own map), the round trip, and a reading of the postfix's cost. Every case works on a
    /// copy of the state it touches (<see cref="WorldSnap"/>) or a disposable town and puts it back. The fixtures do not depend on <see cref="Peoples"/>:
    /// the cases find eligible kinds with their own copy of the seed kind rule and compute vanilla's dictionary themselves. With the gate off the plan only
    /// logs that it is skipped (that the part is inert is <see cref="DlcInertChecks"/>'s job). <see cref="RemovalPawn"/> makes the pawn of the removal check.
    /// </summary>
    public static class XenoChecks
    {
        private const string Tag = "[LivingWorld:test] xenotypes: ";
        private const float Eps = 1e-4f;

        private static readonly List<string> problems = new List<string>();
        private static (int withMix, int seeded, int steps)? landed;
        private static int stepsTaken;
        private static string setsAtStart;
        private static int hashBefore;
        private static int withMixBefore;
        private static readonly FieldInfo RandIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        public static void Register()
        {
            if (AutoTest.Plan != "xenotypes") return;
            // After landing, before any test action: what the natural daily steps of the history made (x0), and the def sets as they were (x12).
            AutoTest.OnBegin.Add(() =>
            {
                setsAtStart = SetsFingerprint();
                LivingWorldComponent c = LivingWorldComponent.Instance;
                if (c == null || !Dlc.Xenotypes) return;
                landed = (Peoples.Counts(c).withMix, Peoples.StatSeeded, Peoples.StatTownSteps);
                stepsTaken = Peoples.StatTradeSteps;
            });
            AutoTest.BeforeSave.Add(() =>
            {
                LivingWorldComponent c = LivingWorldComponent.Instance;
                if (c == null || !Dlc.Xenotypes) return;
                hashBefore = Peoples.StateHash(c);
                withMixBefore = Peoples.Counts(c).withMix;
                Expect(problems, "x18 round trip", withMixBefore >= 1 && hashBefore != 0, $"before the halfway save {withMixBefore} towns have a mix and the state hash is {hashBefore:x}");
            });
            AutoTest.AfterReload.Add(() =>
            {
                LivingWorldComponent c = LivingWorldComponent.Instance;
                if (c == null || !Dlc.Xenotypes) return;
                int after = Peoples.StateHash(c);
                Expect(problems, "x18 round trip", after == hashBefore, $"the peoples changed over the save and load: hash {hashBefore:x} → {after:x}");
                int mismatched = 0;
                foreach (Settlement st in Find.WorldObjects.Settlements)
                    if (st.GetComponent<CompSettlementLife>() is { } s && ((s.xenoKeys == null) != (s.xenoShares == null) || (s.xenoKeys != null && s.xenoKeys.Count != s.xenoShares.Count))) mismatched++;
                Expect(problems, "x18 round trip", mismatched == 0, $"{mismatched} towns have lists of different length after the load");
                Log.Message(Tag + $"round trip: {withMixBefore} towns with a mix, hash {hashBefore:x} → {after:x}");
            });
            AutoTest.Checks.Add(Controlled);
        }

        public static IEnumerable<string> Controlled()
        {
            var bad = new List<string>(problems);
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1") return bad;
            if (!Dlc.Xenotypes)
            {
                Log.Message(Tag + $"skipped (biotech={(ModsConfig.BiotechActive ? "off" : "absent")}); {c.activeSettlements.Count(s => s.xenoKeys != null)} towns carry a mix");
                return bad;
            }
            Guard(bad, "x0 natural steps", () => Natural(bad, c));
            Guard(bad, "x1 seed", () => SeedIsVanilla(bad, c));
            Guard(bad, "x2 single peoples", () => SinglePeoples(bad, c));
            Guard(bad, "x3 border blend", () => BorderBlend(bad, c));
            Guard(bad, "x4 isolation", () => Isolation(bad, c));
            Guard(bad, "x5 owner pull", () => OwnerPull(bad, c));
            Guard(bad, "x6 neighbours", () => Neighbours(bad, c));
            Guard(bad, "x7 trade", () => TradeCases(bad, c));
            Guard(bad, "x8 conquest and hooks", () => Conquest(bad, c));
            Guard(bad, "x9 raid path", () => RaidPath(bad, c));
            Guard(bad, "x10 traders", () => Traders(bad, c));
            Guard(bad, "x11 left alone", () => LeftAlone(bad, c));
            Guard(bad, "x12 total", () => TotalAndSets(bad, c));
            Guard(bad, "x13 fallback", () => Fallback(bad, c));
            Guard(bad, "x14 no rng", () => NoRng(bad, c));
            Guard(bad, "x15 in place", () => InPlace(bad, c));
            Guard(bad, "x16 no seeding", () => NoSeedingInGeneration(bad, c));
            Guard(bad, "x17 town map", () => TownMap(bad, c));
            Guard(bad, "x19 cost anchor", () => CostAnchor(bad, c));
            Guard(bad, "x20 postfix cost", () => PostfixCost(c));
            Guard(bad, "x21 texts", () => Texts(bad, c));
            Guard(bad, "invariants", () => Invariants(bad, c));
            return bad;
        }

        // ---- Scaffolding ----

        private static void Guard(List<string> bad, string name, Action test)
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                bad.Add($"xenotypes ({name}): {e.GetType().Name}: {e.Message}");
            }
        }

        private static void Expect(List<string> bad, string group, bool ok, string message)
        {
            if (!ok) bad.Add($"xenotypes ({group}): {message}");
        }

        private static bool Near(float a, float b, float tolerance) => Math.Abs(a - b) <= tolerance;

        private static XenotypeDef Def(string name) => DefDatabase<XenotypeDef>.GetNamedSilentFail(name);

        /// <summary>A copy of the state the cases touch: every town's mix and trade weight, every faction's seed and aggregate, the counters and switches. Put back by <see cref="Restore"/>.</summary>
        private sealed class WorldSnap
        {
            private readonly List<(CompSettlementLife s, List<string> k, List<float> v, float used)> towns = new List<(CompSettlementLife, List<string>, List<float>, float)>();
            private readonly List<(FactionState fs, List<string> sk, List<float> sv, int ideo, List<string> ak, List<float> av, int day)> factions = new List<(FactionState, List<string>, List<float>, int, List<string>, List<float>, int)>();
            private readonly (int steps, int seeded, double tradeSum, int tradeSteps, bool all, bool hook, bool seedThrow, bool seedDraw, bool seeding) stats;
            private readonly LivingWorldComponent comp;
            private readonly List<CompSettlementLife> active;

            public WorldSnap(LivingWorldComponent c)
            {
                comp = c;
                foreach (Settlement st in Find.WorldObjects.Settlements)
                    if (st.GetComponent<CompSettlementLife>() is { } s)
                        towns.Add((s, s.xenoKeys == null ? null : new List<string>(s.xenoKeys), s.xenoShares == null ? null : new List<float>(s.xenoShares), s.xenoTradeUsed));
                foreach (FactionState fs in c.factionStates)
                    factions.Add((fs, Copy(fs.xenoSeedKeys), Copy(fs.xenoSeedShares), fs.xenoSeedIdeo, Copy(fs.xenoKeys), Copy(fs.xenoShares), fs.xenoAggregateDay));
                stats = (Peoples.StatTownSteps, Peoples.StatSeeded, Peoples.StatTradeWeightSum, Peoples.StatTradeSteps, Peoples.TestStepAll, Peoples.TestThrowInHook, Peoples.TestThrowInSeed, Peoples.TestDrawInSeed, Peoples.Seeding);
                active = new List<CompSettlementLife>(c.activeSettlements);
            }

            private static List<T> Copy<T>(List<T> l) => l == null ? null : new List<T>(l);

            public void Restore()
            {
                foreach ((CompSettlementLife s, List<string> k, List<float> v, float used) in towns)
                {
                    s.xenoKeys = k == null ? null : new List<string>(k);
                    s.xenoShares = v == null ? null : new List<float>(v);
                    s.xenoTradeUsed = used;
                }
                foreach ((FactionState fs, List<string> sk, List<float> sv, int ideo, List<string> ak, List<float> av, int day) in factions)
                    (fs.xenoSeedKeys, fs.xenoSeedShares, fs.xenoSeedIdeo, fs.xenoKeys, fs.xenoShares, fs.xenoAggregateDay) = (Copy(sk), Copy(sv), ideo, Copy(ak), Copy(av), day);
                (Peoples.StatTownSteps, Peoples.StatSeeded, Peoples.StatTradeWeightSum, Peoples.StatTradeSteps, Peoples.TestStepAll, Peoples.TestThrowInHook, Peoples.TestThrowInSeed, Peoples.TestDrawInSeed, Peoples.Seeding) = stats;
                comp.activeSettlements.Clear();
                comp.activeSettlements.AddRange(active);
            }
        }

        private static void ClearSeeds(LivingWorldComponent c)
        {
            foreach (FactionState fs in c.factionStates)
            {
                fs.xenoSeedKeys = null;
                fs.xenoSeedShares = null;
                fs.xenoSeedIdeo = int.MinValue;
            }
        }

        private static void SetMix(CompSettlementLife s, params (string key, float share)[] entries)
        {
            s.xenoKeys = entries.Select(e => e.key).ToList();
            s.xenoShares = entries.Select(e => e.share).ToList();
        }

        private static float Share(CompSettlementLife s, string key) => TownMix.Get(s.xenoKeys, s.xenoShares, key);

        private static void CopyMix(CompSettlementLife from, CompSettlementLife to)
        {
            to.xenoKeys = from.xenoKeys == null ? null : new List<string>(from.xenoKeys);
            to.xenoShares = from.xenoShares == null ? null : new List<float>(from.xenoShares);
        }

        /// <summary>One town's step now (the others do not step; their mixes are what the case set).</summary>
        private static void StepOnly(LivingWorldComponent c, CompSettlementLife town, float pace)
        {
            CompSettlementLife[] saved = c.activeSettlements.ToArray();
            bool all = Peoples.TestStepAll;
            c.activeSettlements.Clear();
            c.activeSettlements.Add(town);
            try
            {
                Peoples.TestStepAll = true;
                Peoples.DailyStep(c, pace);
            }
            finally
            {
                Peoples.TestStepAll = all;
                c.activeSettlements.Clear();
                c.activeSettlements.AddRange(saved);
            }
        }

        private static List<CompSettlementLife> NeighboursOf(LivingWorldComponent c, CompSettlementLife town)
        {
            var near = new List<CompSettlementLife>();
            c.spatial.Near(town.Settlement.Tile, Tuning.T.faithDiffuseRange, near);
            near.RemoveAll(n => n == town || !n.Active);
            return near;
        }

        /// <summary>Every neighbour of the town gets a copy of its mix, so none has a majority of another people.</summary>
        private static void Quiet(LivingWorldComponent c, CompSettlementLife town)
        {
            foreach (CompSettlementLife n in NeighboursOf(c, town)) CopyMix(town, n);
        }

        /// <summary>The dominant of a list of (key, share) with the earlier entry on a tie.</summary>
        private static string DominantKey(List<string> keys, List<float> shares) => TownMix.Dominant(keys, shares, out string key, out _) ? key : null;

        private static long Iterations() => RandIterations?.GetValue(null) is uint u ? u : -1L;

        private static void ExpectOneError(List<string> bad, string group, string what, Action action)
        {
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            action();
            int got = AutoTest.ErrorCount - errors;
            AutoTest.ErrorCount = errors;
            while (AutoTest.FirstErrors.Count > first) AutoTest.FirstErrors.RemoveAt(AutoTest.FirstErrors.Count - 1);
            Expect(bad, group, got == 1, $"{what}: {got} errors were logged, expected exactly 1");
        }

        // ---- The test's own copy of the seed rules (not Peoples') ----

        private static bool EligibleKind(PawnKindDef k) => k != null && k.race == ThingDefOf.Human && k.useFactionXenotypes && k.xenotypeSet == null;

        /// <summary>D3's rule: the first eligible kind of the basic member, the settlement makers, the combat makers, every other maker, the guards, the traders.</summary>
        private static PawnKindDef OwnKind(FactionDef def)
        {
            if (EligibleKind(def.basicMemberKind)) return def.basicMemberKind;
            List<PawnGroupMaker> makers = def.pawnGroupMakers;
            if (makers == null) return null;
            foreach (PawnGroupKindDef kind in new[] { PawnGroupKindDefOf.Settlement, PawnGroupKindDefOf.Combat })
                foreach (PawnGroupMaker m in makers)
                    if (m.kindDef == kind && m.options != null)
                        foreach (PawnGenOption o in m.options)
                            if (EligibleKind(o.kind)) return o.kind;
            foreach (PawnGroupMaker m in makers)
                if (m.kindDef != PawnGroupKindDefOf.Settlement && m.kindDef != PawnGroupKindDefOf.Combat && m.options != null)
                    foreach (PawnGenOption o in m.options)
                        if (EligibleKind(o.kind)) return o.kind;
            foreach (PawnGroupMaker m in makers)
                if (m.guards != null)
                    foreach (PawnGenOption o in m.guards)
                        if (EligibleKind(o.kind)) return o.kind;
            foreach (PawnGroupMaker m in makers)
                if (m.traders != null)
                    foreach (PawnGenOption o in m.traders)
                        if (EligibleKind(o.kind)) return o.kind;
            return null;
        }

        /// <summary>Vanilla's dictionary for the kind and faction as the game's rule reads (PawnGenerator.XenotypesAvailableFor), worked out here.</summary>
        private static Dictionary<XenotypeDef, float> Vanilla(PawnKindDef kind, Faction f)
        {
            var d = new Dictionary<XenotypeDef, float>();
            void Add(XenotypeSet set)
            {
                if (set == null) return;
                for (int i = 0; i < set.Count; i++)
                {
                    XenotypeChance x = set[i];
                    if (x.xenotype == XenotypeDefOf.Baseliner) continue;
                    d[x.xenotype] = (d.TryGetValue(x.xenotype, out float old) ? old : 0f) + x.chance;
                }
            }
            if (kind.useFactionXenotypes) Add(f.def.xenotypeSet);
            if (f.ideos?.PrimaryIdeo?.memes is { } memes)
                foreach (MemeDef m in memes) Add(m.xenotypeSet);
            Add(kind.xenotypeSet);
            float rest = 1f - d.Values.Sum();
            if (rest > 0f) d[XenotypeDefOf.Baseliner] = rest;
            return d;
        }

        /// <summary>The faction's seed as the rule says (null: no eligible kind): shares by defName, below the drop share gone, the K largest.</summary>
        private static List<KeyValuePair<string, float>> VanillaSeed(Faction f)
        {
            PawnKindDef kind = OwnKind(f.def);
            if (kind == null) return null;
            Dictionary<XenotypeDef, float> d = Vanilla(kind, f);
            float total = d.Values.Sum();
            List<KeyValuePair<string, float>> sorted = d.Where(kv => kv.Value > 0f).Select(kv => new KeyValuePair<string, float>(kv.Key.defName, kv.Value / total)).OrderByDescending(kv => kv.Value).ToList();
            var kept = new List<KeyValuePair<string, float>>();
            foreach (KeyValuePair<string, float> kv in sorted)
            {
                if (kept.Count >= Peoples.K || (kept.Count > 0 && kv.Value < Tuning.T.xenoDropShare)) break;
                kept.Add(kv);
            }
            float sum = kept.Sum(kv => kv.Value);
            return kept.Select(kv => new KeyValuePair<string, float>(kv.Key, kv.Value / sum)).ToList();
        }

        private static string SeedDominant(Faction f) => VanillaSeed(f)?.FirstOrDefault().Key;

        private sealed class Fix
        {
            public CompSettlementLife town;
            public Faction owner;
            public PawnKindDef kind;
            public PawnGroupMaker combat;
        }

        /// <summary>Towns of humanlike factions whose combat maker has an eligible option kind (the kind is the first such option).</summary>
        private static IEnumerable<Fix> Fixes(LivingWorldComponent c)
        {
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                Faction owner = s.Settlement.Faction;
                if (owner == null || owner.IsPlayer || owner.def.pawnGroupMakers == null || c.ExistingStateFor(owner) == null) continue;
                foreach (PawnGroupMaker m in owner.def.pawnGroupMakers)
                {
                    if (m.kindDef != PawnGroupKindDefOf.Combat || m.options == null) continue;
                    PawnKindDef kind = m.options.Select(o => o.kind).FirstOrDefault(EligibleKind);
                    if (kind == null) continue;
                    yield return new Fix { town = s, owner = owner, kind = kind, combat = m };
                    break;
                }
            }
        }

        private static Fix FirstFix(LivingWorldComponent c, Func<Fix, bool> pick = null) => Fixes(c).FirstOrDefault(f => pick == null || pick(f));

        private static Dictionary<XenotypeDef, float> Avail(PawnKindDef kind, Faction f) => new Dictionary<XenotypeDef, float>(PawnGenerator.XenotypesAvailableFor(kind, null, f));

        private static IncidentContext ScopeOf(CompSettlementLife town) => new IncidentContext { originId = town.Settlement.ID };

        /// <summary>Runs the action with the bridge's scope set to the town (the map scope cleared), then puts both back.</summary>
        private static void InScope(CompSettlementLife town, Action action)
        {
            (CompSettlementLife map, IncidentContext scope) = (TownMixScope.MapTown, Bridge.Scope);
            try
            {
                TownMixScope.MapTown = null;
                Bridge.Scope = ScopeOf(town);
                action();
            }
            finally
            {
                (TownMixScope.MapTown, Bridge.Scope) = (map, scope);
            }
        }

        private static void Outside(Action action)
        {
            (CompSettlementLife map, IncidentContext scope) = (TownMixScope.MapTown, Bridge.Scope);
            try
            {
                (TownMixScope.MapTown, Bridge.Scope) = (null, null);
                action();
            }
            finally
            {
                (TownMixScope.MapTown, Bridge.Scope) = (map, scope);
            }
        }

        private static bool Same(Dictionary<XenotypeDef, float> a, Dictionary<XenotypeDef, float> b, float tolerance = 1e-6f) =>
            a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out float v) && Near(kv.Value, v, tolerance));

        private static string Show(Dictionary<XenotypeDef, float> d) => string.Join(", ", d.Select(kv => $"{kv.Key.defName} {kv.Value:F4}"));

        private static void Discard(IEnumerable<Pawn> pawns)
        {
            foreach (Pawn pawn in pawns)
                if (pawn != null && !pawn.Discarded) pawn.Discard(silentlyRemoveReferences: true);
        }

        private static PawnGenerationRequest RequestFor(PawnKindDef kind, Faction f, bool violence = true) =>
            new PawnGenerationRequest(kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false, mustBeCapableOfViolence: violence);

        /// <summary>A xenotype that is no key of the list, is not the baseliner and can be a combatant (the first in a fixed preference, then any).</summary>
        private static XenotypeDef Foreign(IEnumerable<string> notIn)
        {
            var taken = new HashSet<string>(notIn ?? Enumerable.Empty<string>());
            foreach (string name in new[] { "Neanderthal", "Genie", "Dirtmole", "Hussar", "Impid", "Waster", "Yttakin" })
                if (Def(name) is { canGenerateAsCombatant: true } d && !taken.Contains(d.defName)) return d;
            return DefDatabase<XenotypeDef>.AllDefsListForReading.FirstOrDefault(d => d != XenotypeDefOf.Baseliner && d.canGenerateAsCombatant && !taken.Contains(d.defName));
        }

        private static string SetsFingerprint()
        {
            var sb = new System.Text.StringBuilder();
            void Add(string owner, XenotypeSet set)
            {
                if (set == null) return;
                sb.Append(owner).Append(':').Append(set.Count).Append(':').Append(set.BaselinerChance.ToString("R"));
                for (int i = 0; i < set.Count; i++) sb.Append(',').Append(set[i].xenotype?.defName).Append('=').Append(set[i].chance.ToString("R"));
                sb.Append('|');
            }
            foreach (FactionDef d in DefDatabase<FactionDef>.AllDefsListForReading) Add("F" + d.defName, d.xenotypeSet);
            foreach (PawnKindDef d in DefDatabase<PawnKindDef>.AllDefsListForReading) Add("K" + d.defName, d.xenotypeSet);
            foreach (MemeDef d in DefDatabase<MemeDef>.AllDefsListForReading) Add("M" + d.defName, d.xenotypeSet);
            return sb.ToString();
        }

        // ---- x0 ----

        private static void Natural(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x0 natural steps";
            if (landed is not { } l)
            {
                Log.Message(Tag + "x0: the run did not start in this game (no count taken after landing), skipped");
                return;
            }
            Expect(bad, g, l.withMix > 0 && l.seeded > 0, $"after landing {l.withMix} towns had a mix and {l.seeded} seeds were made without any test action");
            // Deliveries seed their buyers too, so the mixes alone do not show the daily step ran in the history: the steps taken do.
            Expect(bad, g, stepsTaken > 0, $"after landing no town had taken a peoples step (the daily step did not run in the history)");
            Log.Message(Tag + $"x0: after landing {l.withMix} towns with a mix, {l.seeded} seeded, {l.steps} town steps in the last daily step");
        }

        // ---- x1 ----

        private static void SeedIsVanilla(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x1 seed";
            using var snapshot = new Restorer(new WorldSnap(c));
            ClearSeeds(c);
            int checkedFactions = 0, noKind = 0;
            Faction noKindFaction = null;
            foreach (FactionState fs in c.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || fs.settlements.Count == 0) continue;
                List<KeyValuePair<string, float>> want = VanillaSeed(f);
                bool got = Peoples.FactionSeed(f, out List<string> keys, out List<float> shares);
                if (want == null)
                {
                    noKind++;
                    noKindFaction ??= f;
                    Expect(bad, g, !got, $"{f.Name} has no eligible kind and a seed was made for it");
                    continue;
                }
                checkedFactions++;
                if (!got)
                {
                    bad.Add($"xenotypes ({g}): {f.Name} has no seed, the rule gives {string.Join(", ", want.Select(kv => $"{kv.Key} {kv.Value:F3}"))}");
                    continue;
                }
                bool same = keys.Count == want.Count && want.All(kv => Near(TownMix.Get(keys, shares, kv.Key), kv.Value, Eps));
                Expect(bad, g, same, $"{f.Name}: the seed is {string.Join(", ", keys.Select((k, i) => $"{k} {shares[i]:F3}"))}, vanilla's rule gives {string.Join(", ", want.Select(kv => $"{kv.Key} {kv.Value:F3}"))}");
                Expect(bad, g, Near(shares.Sum(), 1f, Eps), $"{f.Name}: the seed sums to {shares.Sum():F4}");
                // (b) It also equals the dictionary of an out-of-scope call (divided by its total).
                PawnKindDef kind = f.def.pawnGroupMakers?.Where(m => m.kindDef == PawnGroupKindDefOf.Combat && m.options != null).SelectMany(m => m.options).Select(o => o.kind).FirstOrDefault(EligibleKind);
                if (kind != null)
                {
                    Dictionary<XenotypeDef, float> live = null;
                    Outside(() => live = Avail(kind, f));
                    float total = live.Values.Sum();
                    Expect(bad, g, total > 0f && live.Where(kv => kv.Value / total >= Tuning.T.xenoDropShare).All(kv => Near(TownMix.Get(keys, shares, kv.Key.defName), kv.Value / total, Eps)), $"{f.Name}: the seed differs from the game's own dictionary for {kind.defName}: {Show(live)}");
                }
            }
            Log.Message(Tag + $"x1: {checkedFactions} faction seeds equal vanilla's rule; {noKind} factions without an eligible kind ({noKindFaction?.Name ?? "none"})");
            Expect(bad, g, checkedFactions > 0, "no faction with an eligible kind to check");
            // (c) A faction with no eligible kind has no seed, and its virgin town no mix after a step.
            Fix none = null;
            foreach (CompSettlementLife s in c.activeSettlements)
                if (s.Settlement.Faction is { } owner && !owner.IsPlayer && c.ExistingStateFor(owner) != null && OwnKind(owner.def) == null) { none = new Fix { town = s, owner = owner }; break; }
            if (none == null) Log.Message(Tag + "x1c: SKIP no faction without an eligible kind in this world (the Empire is not among the towns)");
            else
            {
                none.town.xenoKeys = null;
                none.town.xenoShares = null;
                StepOnly(c, none.town, 1f);
                Expect(bad, g, none.town.xenoKeys == null, $"x1c: a virgin town of {none.owner.Name}, which has no seed, got a mix");
                // (d) An inherited mix stays valid, unchanged within 1e-6 (no pull) with no qualifying neighbour.
                if (Def("Hussar") != null)
                {
                    SetMix(none.town, ("Hussar", 0.7f), ("Baseliner", 0.3f));
                    Quiet(c, none.town);
                    StepOnly(c, none.town, 1f);
                    Expect(bad, g, none.town.xenoKeys != null && Near(Share(none.town, "Hussar"), 0.7f, 1e-6f) && Near(Share(none.town, "Baseliner"), 0.3f, 1e-6f), $"x1d: an inherited mix in a town of {none.owner.Name} changed or went: {(none.town.xenoKeys == null ? "null" : string.Join(", ", none.town.xenoKeys.Select((k, i) => $"{k} {none.town.xenoShares[i]:F6}")))}");
                }
            }
        }

        private sealed class Restorer : IDisposable
        {
            private readonly WorldSnap snap;
            public Restorer(WorldSnap snap) => this.snap = snap;
            public void Dispose() => snap.Restore();
        }

        // ---- x2 ----

        private static void SinglePeoples(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x2 single peoples";
            using var snapshot = new Restorer(new WorldSnap(c));
            ClearSeeds(c);
            int factions = 0, interior = 0, border = 0;
            foreach (FactionState fs in c.factionStates)
            {
                Faction f = fs.faction;
                XenotypeSet set = f?.def.xenotypeSet;
                if (f == null || f.defeated || set == null || fs.settlements.Count == 0 || OwnKind(f.def) == null) continue;
                XenotypeDef only = null;
                int entries = 0;
                for (int i = 0; i < set.Count; i++)
                    if (set[i].xenotype != XenotypeDefOf.Baseliner) { entries++; if (set[i].chance >= 1f) only = set[i].xenotype; }
                if (only == null || entries != 1) continue;
                factions++;
                bool got = Peoples.FactionSeed(f, out List<string> sk, out List<float> ss);
                Expect(bad, g, got && sk.Count == 1 && sk[0] == only.defName && Near(ss[0], 1f, Eps), $"{f.Name}: the seed of a single-xenotype faction is not {{{only.defName} 1}}");
                foreach (CompSettlementLife s in fs.settlements.Where(t => t.Active && t.Settlement.Faction == f).ToList())
                {
                    bool foreignNeighbour = NeighboursOf(c, s).Any(n => n.Settlement.Faction is { } o && o != f && VanillaSeed(o) is { } ns && !(ns.Count == 1 && ns[0].Key == only.defName));
                    bool otherFaction = NeighboursOf(c, s).Any(n => n.Settlement.Faction != f);
                    s.xenoKeys = null;
                    s.xenoShares = null;
                    Peoples.EnsureMix(s);
                    float x = Share(s, only.defName);
                    if (foreignNeighbour)
                    {
                        border++;
                        Expect(bad, g, 1f - x > 0f && 1f - x <= Tuning.T.xenoBorderBlend + Eps, $"{s.Settlement.LabelCap} ({f.Name}) next to another people holds {only.defName} {x:F4}, expected 1 − that in (0, {Tuning.T.xenoBorderBlend}]");
                    }
                    else if (!otherFaction)
                    {
                        interior++;
                        Expect(bad, g, x >= 0.999f, $"{s.Settlement.LabelCap} ({f.Name}) with no other faction near holds {only.defName} {x:F4}, expected at least 0.999");
                    }
                }
            }
            Log.Message(Tag + $"x2: {factions} single-xenotype factions, {interior} interior towns, {border} border towns checked{(factions == 0 ? " (none in this world)" : "")}");
        }

        // ---- x3 ----

        private static void BorderBlend(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x3 border blend";
            List<string> keys = new List<string> { "A" }, nKeys = new List<string> { "B" };
            List<float> shares = new List<float> { 1f }, nShares = new List<float> { 1f };
            Peoples.BorderBlend(ref keys, ref shares, nKeys, nShares, 0.5f);
            Expect(bad, g, Near(TownMix.Get(keys, shares, "B"), 0.5f * Tuning.T.xenoBorderBlend, 1e-5f) && Near(TownMix.Get(keys, shares, "A"), 1f - 0.5f * Tuning.T.xenoBorderBlend, 1e-5f), $"the pure blend of {{A 1}} with {{B 1}} at 0.5 gives B {TownMix.Get(keys, shares, "B"):F5}, expected {0.5f * Tuning.T.xenoBorderBlend:F5}");
            // Integration: a real town reseeded from scratch equals the recomputation from its neighbours' faction seeds.
            using var snapshot = new Restorer(new WorldSnap(c));
            ClearSeeds(c);
            CompSettlementLife best = null;
            float bestFf = 0f;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                Faction f = s.Settlement.Faction;
                if (f == null || f.IsPlayer || VanillaSeed(f) == null) continue;
                (int total, int foreign) = (0, 0);
                foreach (CompSettlementLife n in NeighboursOf(c, s))
                {
                    if (n.Settlement.Faction == null || VanillaSeed(n.Settlement.Faction) == null) continue;
                    total++;
                    if (n.Settlement.Faction != f) foreign++;
                }
                float ff = total == 0 ? 0f : (float)foreign / total;
                if (ff > bestFf && VanillaSeed(f).Count < Peoples.K - 3) (best, bestFf) = (s, ff);
            }
            if (best == null)
            {
                Log.Message(Tag + "x3: SKIP no town with a foreign neighbour near it");
                return;
            }
            Faction owner = best.Settlement.Faction;
            var expect = new Dictionary<string, float>();
            foreach (KeyValuePair<string, float> kv in VanillaSeed(owner)) expect[kv.Key] = kv.Value;
            var neighbourSeed = new Dictionary<string, float>();
            float popForeign = 0f;
            int totalN = 0, foreignN = 0;
            foreach (CompSettlementLife n in NeighboursOf(c, best))
            {
                Faction nf = n.Settlement.Faction;
                if (nf == null || VanillaSeed(nf) == null) continue;
                totalN++;
                if (nf == owner) continue;
                foreignN++;
                popForeign += n.population;
                foreach (KeyValuePair<string, float> kv in VanillaSeed(nf)) neighbourSeed[kv.Key] = (neighbourSeed.TryGetValue(kv.Key, out float o) ? o : 0f) + n.population * kv.Value;
            }
            float w = Tuning.T.xenoBorderBlend * (totalN == 0 ? 0f : (float)foreignN / totalN);
            if (popForeign > 0f)
            {
                var all = new Dictionary<string, float>();
                foreach (KeyValuePair<string, float> kv in expect) all[kv.Key] = kv.Value * (1f - w);
                foreach (KeyValuePair<string, float> kv in neighbourSeed) all[kv.Key] = (all.TryGetValue(kv.Key, out float o) ? o : 0f) + kv.Value / popForeign * w;
                expect = all;
            }
            var seedKeys = new HashSet<string>(VanillaSeed(owner).Select(kv => kv.Key));
            expect = expect.Where(kv => kv.Value >= Tuning.T.xenoDropShare || seedKeys.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            float sum = expect.Values.Sum();
            best.xenoKeys = null;
            best.xenoShares = null;
            bool made = Peoples.EnsureMix(best);
            Expect(bad, g, made && best.xenoKeys != null, $"{best.Settlement.LabelCap} ({owner.Name}) was not seeded from scratch");
            if (best.xenoKeys == null) return;
            bool equal = expect.Count == best.xenoKeys.Count && expect.All(kv => Near(Share(best, kv.Key), kv.Value / sum, Eps));
            Expect(bad, g, equal, $"{best.Settlement.LabelCap}: seeded {string.Join(", ", best.xenoKeys.Select((k, i) => $"{k} {best.xenoShares[i]:F4}"))}, expected {string.Join(", ", expect.Select(kv => $"{kv.Key} {kv.Value / sum:F4}"))} (blend {w:F4})");
            Log.Message(Tag + $"x3: {best.Settlement.LabelCap} ({owner.Name}) foreign fraction {(totalN == 0 ? 0f : (float)foreignN / totalN):F2}, blend weight {w:F4}");
        }

        // ---- x4 ----

        private static void Isolation(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x4 isolation";
            using var snapshot = new Restorer(new WorldSnap(c));
            // (a) Two towns of one faction: changing one list changes neither the other nor the faction's seed.
            FactionState two = c.factionStates.FirstOrDefault(fs => fs.faction != null && VanillaSeed(fs.faction) != null && fs.settlements.Count(s => s.Active && s.Settlement.Faction == fs.faction) >= 2);
            if (two == null) Log.Message(Tag + "x4a: SKIP no faction with two active towns and a seed");
            else
            {
                List<CompSettlementLife> towns = two.settlements.Where(s => s.Active && s.Settlement.Faction == two.faction).Take(2).ToList();
                ClearSeeds(c);
                foreach (CompSettlementLife s in towns)
                {
                    s.xenoKeys = null;
                    s.xenoShares = null;
                    Peoples.EnsureMix(s);
                }
                Expect(bad, g, towns.All(s => s.xenoKeys != null), "x4a: the towns were not seeded");
                if (towns.All(s => s.xenoKeys != null))
                {
                    Peoples.FactionSeed(two.faction, out List<string> seedKeys, out List<float> seedShares);
                    List<string> otherKeys = new List<string>(towns[1].xenoKeys);
                    List<float> otherShares = new List<float>(towns[1].xenoShares);
                    List<string> seedKeysBefore = new List<string>(seedKeys ?? new List<string>());
                    List<float> seedSharesBefore = new List<float>(seedShares ?? new List<float>());
                    Expect(bad, g, !ReferenceEquals(towns[0].xenoKeys, towns[1].xenoKeys) && !ReferenceEquals(towns[0].xenoShares, towns[1].xenoShares) && !ReferenceEquals(towns[0].xenoKeys, seedKeys) && !ReferenceEquals(towns[0].xenoShares, seedShares), "x4a: two towns (or a town and the seed) share a list");
                    towns[0].xenoKeys.Add("LW_Aliasing");
                    towns[0].xenoShares.Add(0.5f);
                    towns[0].xenoShares[0] = 0.123f;
                    Expect(bad, g, towns[1].xenoKeys.SequenceEqual(otherKeys) && towns[1].xenoShares.SequenceEqual(otherShares), "x4a: changing one town's list changed another town's");
                    Peoples.FactionSeed(two.faction, out List<string> seedKeysAfter, out List<float> seedSharesAfter);
                    Expect(bad, g, seedKeysAfter != null && seedKeysAfter.SequenceEqual(seedKeysBefore) && seedSharesAfter.SequenceEqual(seedSharesBefore), "x4a: changing a town's list changed the faction's seed");
                }
            }
            // (b) The seed ignores the scope: a town of the faction holding {Hussar 1} in scope does not change what the seed computes, and no rewrite happens.
            Fix fx = FirstFix(c, f => VanillaSeed(f.owner) != null);
            if (fx == null)
            {
                Log.Message(Tag + "x4b: SKIP no town with an eligible kind");
                return;
            }
            XenotypeDef hussar = Def("Hussar") ?? Foreign(null);
            ClearSeeds(c);
            SetMix(fx.town, (hussar.defName, 1f));
            int applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied;
            CompSettlementLife map = TownMixScope.MapTown;
            try
            {
                TownMixScope.MapTown = fx.town;
                bool got = Peoples.FactionSeed(fx.owner, out List<string> keys, out List<float> shares);
                List<KeyValuePair<string, float>> want = VanillaSeed(fx.owner);
                Expect(bad, g, got && keys.Count == want.Count && want.All(kv => Near(TownMix.Get(keys, shares, kv.Key), kv.Value, Eps)), $"x4b: with the town in scope the seed of {fx.owner.Name} is {(got ? string.Join(", ", keys.Select((k, i) => $"{k} {shares[i]:F3}")) : "none")}, expected the def-derived one");
                Expect(bad, g, Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied, "x4b: the seed's own call of the generation was rewritten (the Seeding guard)");
            }
            finally
            {
                TownMixScope.MapTown = map;
            }
            // (c) A throw inside the seed leaves Seeding false; the next scoped call is rewritten; with the seam off the seed computes.
            ClearSeeds(c);
            SetMix(fx.town, ("Genie", 1f));
            Peoples.TestThrowInSeed = true;
            bool threw = false;
            try
            {
                Peoples.FactionSeed(fx.owner, out _, out _);
            }
            catch (Exception)
            {
                threw = true;
            }
            finally
            {
                Peoples.TestThrowInSeed = false;
            }
            Expect(bad, g, threw, "x4c: the seed's test throw did not come out of FactionSeed");
            Expect(bad, g, !Peoples.Seeding, "x4c: Seeding is still set after the seed threw");
            // The history line and the metrics count towns while the seed throws (a foreign patch's fault): the town counts without a seed.
            ClearSeeds(c);
            bool counted = false;
            Peoples.PeopleCounts counts = default;
            Peoples.TestThrowInSeed = true;
            try
            {
                counts = Peoples.Counts(c);
                counted = true;
            }
            catch (Exception)
            {
            }
            finally
            {
                Peoples.TestThrowInSeed = false;
            }
            Expect(bad, g, counted && counts.withMix > 0, "x4c: Peoples.Counts threw while the seed threw, or counted no town with a mix");
            ClearSeeds(c);
            applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied;
            InScope(fx.town, () => PawnGenerator.XenotypesAvailableFor(fx.kind, null, fx.owner));
            Expect(bad, g, Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied + 1, $"x4c: after the seed threw, a scoped generation was not rewritten (applied {Patch_PawnGenerator_XenotypesAvailableFor.Applied - applied})");
            ClearSeeds(c);
            Expect(bad, g, Peoples.FactionSeed(fx.owner, out _, out _), "x4c: with the seam off the seed did not compute");
        }

        // ---- x5 ----

        private static void OwnerPull(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x5 owner pull";
            Fix fx = FirstFix(c, f => VanillaSeed(f.owner) is { Count: >= 2 });
            if (fx == null)
            {
                Log.Message(Tag + "x5: SKIP no town whose owner has a seed of two peoples");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            float a = Tuning.T.xenoOwnerPull;
            List<KeyValuePair<string, float>> seed = VanillaSeed(fx.owner);
            ClearSeeds(c);
            XenotypeDef foreign = Foreign(seed.Select(kv => kv.Key));
            // (a) and (b): a forced mix of the foreign people and the seed's dominant, one step, then at pace 2.
            foreach (float pace in new[] { 1f, 2f })
            {
                SetMix(fx.town, (foreign.defName, 0.6f), (seed[0].Key, 0.4f));
                Quiet(c, fx.town);
                StepOnly(c, fx.town, pace);
                var keys = new HashSet<string>(seed.Select(kv => kv.Key)) { foreign.defName, seed[0].Key };
                foreach (string key in keys)
                {
                    float m = key == foreign.defName ? 0.6f : key == seed[0].Key ? 0.4f : 0f;
                    float s = seed.FirstOrDefault(kv => kv.Key == key).Value;
                    float want = m + a * pace * (s - m);
                    Expect(bad, g, Near(Share(fx.town, key), want, Eps), $"{(pace == 1f ? "x5a" : "x5b")}: at pace {pace} {key} is {Share(fx.town, key):F5}, expected {want:F5} (mix {m:F2}, seed {s:F3})");
                }
            }
            // (c) A seed entry absent from the mix comes back at pull × its seed share and survives the prune.
            KeyValuePair<string, float> lost = seed.Last(kv => kv.Value >= 0.02f);
            var rest = seed.Where(kv => kv.Key != lost.Key).ToList();
            float restSum = rest.Sum(kv => kv.Value);
            fx.town.xenoKeys = rest.Select(kv => kv.Key).ToList();
            fx.town.xenoShares = rest.Select(kv => kv.Value / restSum).ToList();
            Quiet(c, fx.town);
            StepOnly(c, fx.town, 1f);
            Expect(bad, g, Near(Share(fx.town, lost.Key), a * lost.Value, 1e-5f) && fx.town.xenoKeys.Contains(lost.Key), $"x5c: {lost.Key} ({lost.Value:F3} of the seed) was absent and came back as {Share(fx.town, lost.Key):F6}, expected {a * lost.Value:F6}");
            // (d) A seed entry whose gain is below the floor is kept (a seed key).
            FactionState fs = c.ExistingStateFor(fx.owner);
            XenotypeDef b = Foreign(new[] { "Baseliner" });
            fs.xenoSeedKeys = new List<string> { "Baseliner", b.defName };
            fs.xenoSeedShares = new List<float> { 0.9995f, 0.0005f };
            fs.xenoSeedIdeo = fx.owner.ideos?.PrimaryIdeo?.id ?? -1;
            SetMix(fx.town, ("Baseliner", 1f));
            Quiet(c, fx.town);
            StepOnly(c, fx.town, 0.25f);
            Expect(bad, g, Share(fx.town, b.defName) > 0f && Near(Share(fx.town, b.defName), a * 0.25f * 0.0005f, 1e-6f), $"x5d: {b.defName} (seed share 0.0005, gain below the floor) is {Share(fx.town, b.defName):E2} after a step at pace 0.25, expected {a * 0.25f * 0.0005f:E2}");
        }

        // ---- x6 ----

        private static void Neighbours(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x6 neighbours";
            CompSettlementLife town = null, other = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                if (s.Settlement.Faction is not { } f || f.IsPlayer || VanillaSeed(f) == null) continue;
                CompSettlementLife n = NeighboursOf(c, s).FirstOrDefault();
                if (n == null) continue;
                (town, other) = (s, n);
                break;
            }
            if (town == null)
            {
                Log.Message(Tag + "x6: SKIP no town with a neighbour and a seed");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            List<KeyValuePair<string, float>> seed = VanillaSeed(town.Settlement.Faction);
            ClearSeeds(c);
            XenotypeDef d = Foreign(seed.Select(kv => kv.Key));
            LivingWorldTuningDef t = Tuning.T;
            float PopRatio(CompSettlementLife n) => n.population / Mathf.Max(1f, n.population + town.population);
            void Reset()
            {
                town.xenoKeys = seed.Select(kv => kv.Key).ToList();
                town.xenoShares = seed.Select(kv => kv.Value).ToList();
                Quiet(c, town);
            }
            // (a) A neighbour whose majority people is absent from the town's mix introduces it.
            Reset();
            SetMix(other, (d.defName, 0.8f), ("Baseliner", 0.2f));
            StepOnly(c, town, 1f);
            float want = t.xenoDiffuse * 0.8f * PopRatio(other);
            Expect(bad, g, Share(town, d.defName) > 0f && Near(Share(town, d.defName), want, Mathf.Max(1e-6f, 0.1f * want)), $"x6a: {d.defName} from a neighbour at 80 % is {Share(town, d.defName):E3}, expected {want:E3}");
            // (b) The same majority, or a majority share below 0.5, gives nothing: the town's mix is what the pull leaves of it (the seed itself: unchanged).
            bool Unchanged() => town.xenoKeys.Count == seed.Count && seed.All(kv => Near(Share(town, kv.Key), kv.Value, 1e-6f));
            Reset();
            CopyMix(town, other);
            StepOnly(c, town, 1f);
            Expect(bad, g, Share(town, d.defName) == 0f && Unchanged(), $"x6b: a neighbour with the town's own majority changed the town: {string.Join(", ", town.xenoKeys.Select((k, i) => $"{k} {town.xenoShares[i]:F6}"))}");
            Reset();
            SetMix(other, (d.defName, 0.4f), ("Baseliner", 0.3f), ("Hussar", 0.3f));
            StepOnly(c, town, 1f);
            Expect(bad, g, Share(town, d.defName) == 0f && Unchanged(), $"x6b: a neighbour whose largest people is only 40 % changed the town: {string.Join(", ", town.xenoKeys.Select((k, i) => $"{k} {town.xenoShares[i]:F6}"))}");
            // (c) The cap: with the per-neighbour gain raised to 1, one neighbour adds exactly the cap (times the pace).
            float diffuse = t.xenoDiffuse;
            try
            {
                t.xenoDiffuse = 1f;
                foreach (float pace in new[] { 1f, 0.5f })
                {
                    Reset();
                    SetMix(other, (d.defName, 0.8f), ("Baseliner", 0.2f));
                    StepOnly(c, town, pace);
                    Expect(bad, g, Near(Share(town, d.defName), t.xenoDiffuseCap * pace, 1e-5f), $"x6c: at pace {pace} one neighbour gave {Share(town, d.defName):E3}, expected the cap {t.xenoDiffuseCap * pace:E3}");
                }
                // Two neighbours of different majorities: their gains split in proportion and sum to the cap.
                CompSettlementLife second = NeighboursOf(c, town).FirstOrDefault(n => n != other);
                XenotypeDef d2 = Foreign(seed.Select(kv => kv.Key).Append(d.defName));
                if (second == null || d2 == null) Log.Message(Tag + "x6c: no second neighbour for the split case");
                else
                {
                    Reset();
                    SetMix(other, (d.defName, 0.8f), ("Baseliner", 0.2f));
                    SetMix(second, (d2.defName, 0.8f), ("Baseliner", 0.2f));
                    StepOnly(c, town, 1f);
                    float g1 = PopRatio(other), g2 = PopRatio(second), s1 = Share(town, d.defName), s2 = Share(town, d2.defName);
                    Expect(bad, g, Near(s1 + s2, t.xenoDiffuseCap, 2e-5f), $"x6c: two neighbours gave {s1:E3} + {s2:E3}, expected together {t.xenoDiffuseCap:E3}");
                    Expect(bad, g, g2 > 0f && Near(s1 / Mathf.Max(1e-9f, s2), g1 / g2, 0.05f * g1 / g2), $"x6c: the split {s1:E3}/{s2:E3} is not in proportion {g1:F3}/{g2:F3}");
                }
            }
            finally
            {
                t.xenoDiffuse = diffuse;
            }
        }

        // ---- x7 ----

        private static void TradeCases(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x7 trade";
            CompSettlementLife seller = null, buyer = null;
            foreach (CompSettlementLife s in c.activeSettlements)
                if (s.Settlement.Faction is { } f && !f.IsPlayer && VanillaSeed(f) != null)
                {
                    if (seller == null) seller = s;
                    else if (s.Settlement.Faction != seller.Settlement.Faction) { buyer = s; break; }
                }
            if (buyer == null)
            {
                Log.Message(Tag + "x7: SKIP no two towns of different factions with seeds");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            LivingWorldTuningDef t = Tuning.T;
            ClearSeeds(c);
            XenotypeDef n = Def("Neanderthal") ?? Foreign(null);
            float used = t.xenoTradeCap;
            // (a) A delivery of 0.15 × the buyer's people is a tenth of the size factor: w = 0.003 × 0.1.
            SetMix(seller, (n.defName, 0.9f), ("Baseliner", 0.1f));
            SetMix(buyer, ("Baseliner", 1f));
            buyer.xenoTradeUsed = 0f;
            float amount = 0.15f * buyer.population;
            float factor = Mathf.Min(1f, amount / Mathf.Max(1f, buyer.population * 1.5f));
            float w = t.xenoTrade * factor;
            Peoples.Notify_Delivery(seller.Settlement, buyer, amount);
            Expect(bad, g, Share(buyer, n.defName) > 0f && Near(Share(buyer, n.defName), 0.9f * w, 1e-5f), $"x7a: one delivery gave {n.defName} {Share(buyer, n.defName):E3}, expected {0.9f * w:E3} (w {w:E3})");
            for (int i = 1; i < 10; i++) Peoples.Notify_Delivery(seller.Settlement, buyer, amount);
            float want10 = 0.9f * (1f - Mathf.Pow(1f - w, 10));
            Expect(bad, g, Near(buyer.xenoTradeUsed, 10f * w, 1e-6f) && Near(Share(buyer, n.defName), want10, 1e-4f), $"x7a: after 10 deliveries the weight is {buyer.xenoTradeUsed:E3} (expected {10f * w:E3}) and {n.defName} {Share(buyer, n.defName):E3} (expected {want10:E3})");
            StepOnly(c, buyer, 1f);
            Expect(bad, g, Share(buyer, n.defName) > 0f, $"x7a: {n.defName} is gone after the buyer's step");
            Expect(bad, g, buyer.xenoTradeUsed == 0f, "x7a: a step did not reset the trade weight");
            // (b) The cap: the weight ends at the cap and the gains stop.
            SetMix(buyer, ("Baseliner", 1f));
            buyer.xenoTradeUsed = 0f;
            float product = 1f, weight = 0f;
            for (int i = 0; i < 60; i++)
            {
                float wi = Mathf.Min(w, used - weight);
                if (wi > 0f) { weight += wi; product *= 1f - wi; }
                Peoples.Notify_Delivery(seller.Settlement, buyer, amount);
            }
            Expect(bad, g, Near(buyer.xenoTradeUsed, used, 1e-6f), $"x7b: after 60 deliveries the weight is {buyer.xenoTradeUsed:E3}, the cap is {used:E3}");
            Expect(bad, g, Near(Share(buyer, n.defName), 0.9f * (1f - product), 2e-4f), $"x7b: {n.defName} is {Share(buyer, n.defName):E3} after the cap, expected {0.9f * (1f - product):E3}");
            // (c) Small deliveries add up, although each gain is below the floor.
            XenotypeDef x = Foreign(new[] { "Baseliner" });
            SetMix(seller, ("Baseliner", 0.95f), (x.defName, 0.05f));
            SetMix(buyer, ("Baseliner", 1f));
            buyer.xenoTradeUsed = 0f;
            float small = Mathf.Max(1f, buyer.population * 1.5f) * 1e-4f / t.xenoTrade;
            for (int i = 0; i < 10; i++) Peoples.Notify_Delivery(seller.Settlement, buyer, small);
            float built = Share(buyer, x.defName);
            Expect(bad, g, Near(built, 5e-5f, 1.5e-5f), $"x7c: after 10 small deliveries {x.defName} is {built:E3}, expected about 5e-5");
            StepOnly(c, buyer, 1f);
            Expect(bad, g, Share(buyer, x.defName) > 1e-5f, $"x7c: {x.defName} is {Share(buyer, x.defName):E3} after the buyer's step, expected about 5e-5 (the floor is {t.xenoDropShare:E0})");
            // (d) The buyer's own mix, a null seller: nothing. The mix stays a mix.
            CopyMix(seller, buyer);
            buyer.xenoTradeUsed = 0f;
            List<float> same = new List<float>(buyer.xenoShares);
            Peoples.Notify_Delivery(seller.Settlement, buyer, amount);
            Expect(bad, g, buyer.xenoShares.Zip(same, (p, q) => Near(p, q, 1e-6f)).All(ok => ok) && buyer.xenoTradeUsed == 0f, "x7d: a seller with the buyer's own mix changed it or used trade weight");
            SetMix(buyer, ("Baseliner", 0.5f), (n.defName, 0.5f));
            List<float> before = new List<float>(buyer.xenoShares);
            int nullErrors = AutoTest.ErrorCount;
            Peoples.Notify_Delivery(null, buyer, amount);
            Expect(bad, g, buyer.xenoShares.SequenceEqual(before) && buyer.xenoTradeUsed == 0f && AutoTest.ErrorCount == nullErrors, "x7d: goods from nowhere changed the mix or logged an error");
            SetMix(seller, (n.defName, 0.9f), ("Baseliner", 0.1f));
            SetMix(buyer, ("Baseliner", 1f));
            for (int i = 0; i < 20; i++) Peoples.Notify_Delivery(seller.Settlement, buyer, amount);
            Expect(bad, g, Near(buyer.xenoShares.Sum(), 1f, Eps) && buyer.xenoKeys.Count <= Peoples.K && buyer.xenoKeys.Count == buyer.xenoShares.Count, $"x7d: the mix after deliveries is not a mix (sum {buyer.xenoShares.Sum():F4}, {buyer.xenoKeys.Count} entries, K {Peoples.K})");
            // (e) One wired Trade.Deliver moves the buyer's mix (everything else it touches is put back).
            RoadState st = c.roadState;
            var trafficBefore = new Dictionary<long, float>(st.traffic);
            float maxBefore = Roads.StatMaxTraffic, stockBefore = buyer.stock[0], tradeBefore = buyer.recentTrade;
            float importBefore = buyer.importsDaily != null && buyer.importsDaily.Length > 0 ? buyer.importsDaily[0] : 0f;
            List<(PairValue link, float value)> linksBefore = c.tradeLinks.Select(l => (l, l.value)).ToList();
            (List<string> fk, List<float> fv, string fm, float fu) = (buyer.faithKeys, buyer.faithShares, buyer.faithMajority, buyer.faithTradeUsed);
            // Copies of the faith lists are attached for the delivery (Faiths.Notify_Delivery changes them in place); the references are put back after.
            (List<string> fkCopy, List<float> fvCopy) = (fk == null ? null : new List<string>(fk), fv == null ? null : new List<float>(fv));
            (List<string> fkWas, List<float> fvWas) = (fk == null ? null : new List<string>(fk), fv == null ? null : new List<float>(fv));
            int lastId = c.chronicle.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
            try
            {
                SetMix(buyer, ("Baseliner", 1f));
                buyer.xenoTradeUsed = 0f;
                (buyer.faithKeys, buyer.faithShares) = (fkCopy, fvCopy);
                LivingWorld.Trade.Deliver(c, seller.Settlement, buyer, 0, buyer.population * 1.5f, out _);
                Expect(bad, g, Share(buyer, n.defName) > 0f, $"x7e: a wired Trade.Deliver from a town of {n.defName} 90 % did not move the buyer's mix");
            }
            finally
            {
                (buyer.faithKeys, buyer.faithShares, buyer.faithMajority, buyer.faithTradeUsed) = (fk, fv, fm, fu);
                buyer.stock[0] = stockBefore;
                buyer.recentTrade = tradeBefore;
                if (buyer.importsDaily != null && buyer.importsDaily.Length > 0) buyer.importsDaily[0] = importBefore;
                c.tradeLinks.Clear();
                foreach ((PairValue link, float value) in linksBefore)
                {
                    link.value = value;
                    c.tradeLinks.Add(link);
                }
                st.traffic.Clear();
                foreach (KeyValuePair<long, float> kv in trafficBefore) st.traffic[kv.Key] = kv.Value;
                Roads.StatMaxTraffic = maxBefore;
                c.chronicle.entries.RemoveAll(e => e.id > lastId);
            }
            // What the wired delivery did to the faiths (D2) is gone: the original lists, the majority and the trade weight are as they were.
            Expect(bad, g, (buyer.faithKeys == null ? fkWas == null : fkWas != null && buyer.faithKeys.SequenceEqual(fkWas))
                && (buyer.faithShares == null ? fvWas == null : fvWas != null && buyer.faithShares.SequenceEqual(fvWas))
                && buyer.faithMajority == fm && buyer.faithTradeUsed == fu,
                "x7e: the buyer's faith keys, shares, majority or trade weight changed across the wired Trade.Deliver");
        }

        // ---- x8 ----

        private static Settlement Disposable(Faction f, PlanetTile near) =>
            Expansion.TryFindSite(f, near, out PlanetTile site) ? SettlementOps.Found(f, site, 70f) : null;

        private static void Conquest(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x8 conquest";
            FactionState attackerState = null, defenderState = null;
            foreach (FactionState a in c.factionStates)
            {
                if (a.faction == null || a.faction.defeated || !Diplomacy.Diplomatic(a.faction) || a.settlements.Count == 0 || SeedDominant(a.faction) == null) continue;
                foreach (FactionState d in c.factionStates)
                {
                    if (d == a || d.faction == null || d.faction.defeated || !Diplomacy.Diplomatic(d.faction) || d.settlements.Count < 3 || SeedDominant(d.faction) == null) continue;
                    if (SeedDominant(d.faction) == SeedDominant(a.faction)) continue;
                    (attackerState, defenderState) = (a, d);
                    break;
                }
                if (defenderState != null) break;
            }
            if (attackerState == null)
            {
                Log.Message(Tag + "x8: SKIP no two factions with seeds of different majorities");
                return;
            }
            Faction attacker = attackerState.faction, defender = defenderState.faction;
            PlanetTile near = defenderState.settlements[0].Settlement.Tile;
            Settlement forced = Disposable(defender, near), direct = null, third = null;
            if (forced == null)
            {
                Log.Message(Tag + "x8: SKIP no room for a disposable town");
                return;
            }
            using var snap = new Restorer(new WorldSnap(c));
            int lastId = c.chronicle.Count == 0 ? 0 : c.chronicle.entries[c.chronicle.entries.Count - 1].id;
            (float treasuryA, float weariA) = (attackerState.treasury, attackerState.warWeariness);
            (float treasuryD, float weariD) = (defenderState.treasury, defenderState.warWeariness);
            (float techA, int techBonusA, int goalA) = (attackerState.techProgress, attackerState.techBonus, attackerState.goalProgress);
            attackerState.techProgress = 0f;
            var grievancesA = attackerState.grievances.Select(x => new Grievance { otherFactionId = x.otherFactionId, amount = x.amount, reason = x.reason, sinceTicks = x.sinceTicks }).ToList();
            var grievancesD = defenderState.grievances.Select(x => new Grievance { otherFactionId = x.otherFactionId, amount = x.amount, reason = x.reason, sinceTicks = x.sinceTicks }).ToList();
            Battle.TestForceCapture = true;
            Rand.PushState(4242);
            try
            {
                CompSettlementLife town = forced.GetComponent<CompSettlementLife>();
                string conquerorKey = SeedDominant(attacker);
                town.xenoKeys = null;
                town.xenoShares = null;
                Peoples.EnsureMix(town);
                Expect(bad, g, town.xenoKeys != null, "the disposable town has no mix to start from");
                if (town.xenoKeys == null) return;
                float old = Share(town, conquerorKey);
                town.garrison = 0f;
                BattleResult r = AuditFChecks.HostileBattle(attacker, null, town, 1e6f);
                Expect(bad, g, r.captured && forced.Faction == attacker, $"the forced battle did not capture the town (captured {r.captured}, owner {forced.Faction?.Name})");
                float want = Mathf.Min(1f, old + Tuning.T.xenoConquest);
                Expect(bad, g, Near(Share(town, conquerorKey), want, Eps) && Near(town.xenoShares.Sum(), 1f, Eps), $"x8: after the conquest {conquerorKey} holds {Share(town, conquerorKey):F4} of the town, expected {want:F4} (was {old:F4} + {Tuning.T.xenoConquest})");
                // A direct capture of a town with no mix seeds it from the old owner, with no conquest gain.
                direct = Disposable(defender, near);
                if (direct != null)
                {
                    CompSettlementLife second = direct.GetComponent<CompSettlementLife>();
                    second.xenoKeys = null;
                    second.xenoShares = null;
                    SettlementOps.Capture(direct, attacker);
                    Expect(bad, g, second.xenoKeys != null && DominantKey(second.xenoKeys, second.xenoShares) == SeedDominant(defender), $"x8: a direct capture of a town without a mix left {(second.xenoKeys == null ? "none" : DominantKey(second.xenoKeys, second.xenoShares))}, expected the old owner's {SeedDominant(defender)}");
                    Expect(bad, g, second.xenoKeys == null || Share(second, SeedDominant(attacker)) < 0.5f, "x8: a direct capture of a town without a mix gave it the new owner's majority");
                }
                else Log.Message(Tag + "x8: no room for a second disposable town, the direct capture case is skipped");
                // The hook never breaks the capture.
                third = Disposable(defender, near);
                if (third != null)
                {
                    CompSettlementLife s3 = third.GetComponent<CompSettlementLife>();
                    s3.xenoKeys = null;
                    s3.xenoShares = null;
                    Peoples.TestThrowInHook = true;
                    Peoples.HookFailureDay = int.MinValue;
                    try
                    {
                        ExpectOneError(bad, g, "a throwing hook in Capture", () => SettlementOps.Capture(third, attacker));
                    }
                    finally
                    {
                        Peoples.TestThrowInHook = false;
                    }
                    Expect(bad, g, third.Faction == attacker, "x8: a throw in the capture hook stopped the capture");
                    Expect(bad, g, s3.xenoKeys == null, "x8: a throw in the capture hook left a mix behind");
                }
                else Log.Message(Tag + "x8: no room for a third disposable town, the hook failure case is skipped");
                // Settlers carry the origin's mix, into lists of their own.
                CompSettlementLife origin = attackerState.settlements.FirstOrDefault(s => s.Active && s.Settlement.Faction == attacker && !SettlementOps.Protected(s.Settlement));
                Settlement founded = null;
                if (origin != null && Expansion.TryFindSite(attacker, origin.Settlement.Tile, out PlanetTile site))
                {
                    SetMix(origin, ("Baseliner", 0.7f), ("Hussar", 0.3f));
                    int goal = c.StateFor(attacker)?.goalProgress ?? 0;
                    try
                    {
                        founded = Expansion.Settle(c, attacker, origin.Settlement, site, 30f);
                        if (founded == null) Log.Message(Tag + "x8: the site was refused on arrival, the settlers case is skipped");
                        else
                        {
                            CompSettlementLife s4 = founded.GetComponent<CompSettlementLife>();
                            Expect(bad, g, s4.xenoKeys != null && s4.xenoKeys.SequenceEqual(origin.xenoKeys) && s4.xenoShares.SequenceEqual(origin.xenoShares), "x8: the new town does not hold its origin's mix");
                            Expect(bad, g, !ReferenceEquals(s4.xenoKeys, origin.xenoKeys) && !ReferenceEquals(s4.xenoShares, origin.xenoShares), "x8: the new town shares its origin's lists");
                        }
                    }
                    finally
                    {
                        if (founded != null && !founded.Destroyed) founded.Destroy();
                        if (c.StateFor(attacker) is { } fs) fs.goalProgress = goal;
                    }
                }
                else Log.Message(Tag + "x8: no origin town or no site for settlers, the settlers case is skipped");
                Expect(bad, g, attackerState.techBonus == techBonusA, "x8: the captures advanced the attacker's age, which the test cannot undo");
            }
            finally
            {
                Battle.TestForceCapture = false;
                Rand.PopState();
                Peoples.TestThrowInHook = false;
                foreach (Settlement s in new[] { forced, direct, third })
                    if (s != null && !s.Destroyed) s.Destroy();
                (attackerState.treasury, attackerState.warWeariness, attackerState.techProgress, attackerState.techBonus, attackerState.goalProgress) = (treasuryA, weariA, techA, techBonusA, goalA);
                (defenderState.treasury, defenderState.warWeariness) = (treasuryD, weariD);
                attackerState.grievances.Clear();
                attackerState.grievances.AddRange(grievancesA);
                defenderState.grievances.Clear();
                defenderState.grievances.AddRange(grievancesD);
                c.chronicle.entries.RemoveAll(e => e.id > lastId);
                c.RebuildIndexes(seedMissing: false);
            }
        }

        // ---- x9 ----

        private static void RaidPath(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x9 raid path";
            Fix fx = FirstFix(c, f => Def("Hussar") != null && PawnGroupMakerUtility.CanGenerateAnyNormalGroup(f.owner, 1500f));
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town with an eligible combat kind to test the raid path on (a gap, not a pass)");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            bool freshWasOn = Patch_PawnGenerator_FreshUnrelated.On;
            var made = new List<Pawn>();
            try
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Enable();
                SetMix(fx.town, ("Hussar", 0.6f), ("Baseliner", 0.4f));
                int hussars = 0, eligible = 0, outside = 0, overBudget = 0;
                InScope(fx.town, () =>
                {
                    for (int seed = 1; seed <= 10; seed++)
                    {
                        var parms = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, faction = fx.owner, points = 1000f, seed = seed, tile = fx.town.Settlement.Tile };
                        float cost = 0f;
                        foreach (PawnGenOptionWithXenotype o in PawnGroupMakerUtility.ChoosePawnGenOptionsByPoints(1000f, fx.combat.options, parms))
                        {
                            cost += o.Cost;
                            if (!EligibleKind(o.Option.kind)) continue;
                            eligible++;
                            if (o.Xenotype?.defName == "Hussar") hussars++;
                            else if (o.Xenotype?.defName != "Baseliner") outside++;
                        }
                        if (cost > 1000f + 0.01f) overBudget++;
                    }
                });
                Expect(bad, g, eligible >= 10, $"x9: only {eligible} options of eligible kinds were chosen in ten draws");
                Expect(bad, g, eligible > 0 && hussars >= 0.4f * eligible, $"x9: Hussar was {hussars} of {eligible} chosen options in a town {0.6:P0} Hussar (expected at least 40 %)");
                Expect(bad, g, outside == 0, $"x9: {outside} chosen options had a xenotype outside the town's mix");
                Expect(bad, g, overBudget == 0, $"x9: {overBudget} of ten draws cost more than the 1000 points");
                int judged = 0, wrong = 0;
                InScope(fx.town, () =>
                {
                    var parms = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, faction = fx.owner, points = 1500f, tile = fx.town.Settlement.Tile };
                    foreach (Pawn pawn in PawnGroupMakerUtility.GeneratePawns(parms, warnOnZeroResults: false).ToList())
                    {
                        made.Add(pawn);
                        if (pawn.genes == null || !pawn.RaceProps.Humanlike || !EligibleKind(pawn.kindDef)) continue;
                        judged++;
                        string x = pawn.genes.Xenotype?.defName;
                        if (x != "Hussar" && x != "Baseliner") wrong++;
                    }
                });
                Expect(bad, g, judged >= 1 && wrong == 0, $"x9: a generated group had {judged} judged people, {wrong} with a xenotype outside the mix");
                Log.Message(Tag + $"x9: {fx.town.Settlement.LabelCap} ({fx.owner.Name}): Hussar {hussars} of {eligible} chosen options over ten draws; a group of {judged} people");
            }
            finally
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
                Discard(made);
            }
        }

        // ---- x10 ----

        private static void Traders(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x10 traders";
            Fix fx = null;
            PawnGroupMaker maker = null;
            foreach (Fix f in Fixes(c))
            {
                PawnGroupMaker m = f.owner.def.pawnGroupMakers.FirstOrDefault(x => x.kindDef == PawnGroupKindDefOf.Trader && x.traders.Any() && x.guards.Any(o => EligibleKind(o.kind)) && !f.owner.def.caravanTraderKinds.NullOrEmpty());
                if (m == null) continue;
                (fx, maker) = (f, m);
                break;
            }
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town with a trader group that has eligible guards (a gap, not a pass)");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            bool freshWasOn = Patch_PawnGenerator_FreshUnrelated.On;
            var made = new List<Pawn>();
            try
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Enable();
                SetMix(fx.town, ("Genie", 1f));
                int guards = 0, wrong = 0, traderJudged = 0, traderWrong = 0;
                var guardKinds = new HashSet<PawnKindDef>(maker.guards.Select(o => o.kind).Where(EligibleKind));
                var traderKinds = new HashSet<PawnKindDef>(maker.traders.Select(o => o.kind));
                InScope(fx.town, () =>
                {
                    var parms = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Trader, faction = fx.owner, points = 1500f, tile = fx.town.Settlement.Tile };
                    foreach (Pawn pawn in PawnGroupMakerUtility.GeneratePawns(parms, warnOnZeroResults: false).ToList())
                    {
                        made.Add(pawn);
                        if (pawn.genes == null || !pawn.RaceProps.Humanlike) continue;
                        bool isGenie = pawn.genes.Xenotype?.defName == "Genie";
                        if (pawn.trader != null && traderKinds.Contains(pawn.kindDef))
                        {
                            if (!EligibleKind(pawn.kindDef)) continue;
                            traderJudged++;
                            if (!isGenie) traderWrong++;
                        }
                        else if (guardKinds.Contains(pawn.kindDef))
                        {
                            guards++;
                            if (!isGenie) wrong++;
                        }
                    }
                });
                Expect(bad, g, guards >= 1, "x10: no new guard of an eligible kind was generated, the case is unexercised");
                Expect(bad, g, wrong == 0, $"x10: {wrong} of {guards} new guards of eligible kinds are not Genie in a town that is all Genie");
                Expect(bad, g, traderWrong == 0, $"x10: {traderWrong} of {traderJudged} traders of an eligible kind are not Genie");
                // A trader kind with its own set keeps vanilla's dictionary in scope.
                foreach (PawnKindDef kind in traderKinds.Where(k => k.xenotypeSet != null && k.race == ThingDefOf.Human))
                {
                    Dictionary<XenotypeDef, float> inScope = null, outScope = null;
                    InScope(fx.town, () => inScope = Avail(kind, fx.owner));
                    Outside(() => outScope = Avail(kind, fx.owner));
                    Expect(bad, g, Same(inScope, outScope), $"x10: {kind.defName} has its own xenotype set and its dictionary in the town's scope ({Show(inScope)}) differs from vanilla's ({Show(outScope)})");
                }
                Log.Message(Tag + $"x10: {fx.town.Settlement.LabelCap} ({fx.owner.Name}): {guards} guards judged, {traderJudged} traders judged");
            }
            finally
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
                Discard(made);
            }
        }

        // ---- x11 ----

        private static void LeftAlone(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x11 left alone";
            Fix fx = FirstFix(c);
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town with an eligible kind");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            SetMix(fx.town, ("Genie", 0.5f), ("Highmate", 0.5f));
            if (Def("Highmate") == null) SetMix(fx.town, ("Genie", 1f));
            var kinds = new List<(string what, PawnKindDef kind)>();
            PawnKindDef own = DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.race == ThingDefOf.Human && k.xenotypeSet != null);
            if (own != null) kinds.Add(("a kind with its own xenotype set", own));
            PawnKindDef noFaction = DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.race == ThingDefOf.Human && !k.useFactionXenotypes && k.xenotypeSet == null);
            if (noFaction != null) kinds.Add(("a kind that does not use the faction's xenotypes", noFaction));
            PawnKindDef animal = DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.race != null && k.race.race != null && !k.race.race.Humanlike && k.useFactionXenotypes && k.xenotypeSet == null);
            if (animal != null) kinds.Add(("an animal kind", animal));
            PawnKindDef modded = DefDatabase<PawnKindDef>.AllDefsListForReading.FirstOrDefault(k => k.race != null && k.race != ThingDefOf.Human && k.race.race?.Humanlike == true && k.useFactionXenotypes && k.xenotypeSet == null);
            if (modded == null && animal != null)
            {
                modded = (PawnKindDef)Activator.CreateInstance(typeof(PawnKindDef));
                modded.defName = "LW_TestOtherRace";
                modded.race = animal.race;
                modded.useFactionXenotypes = true;
                modded.xenotypeSet = null;
            }
            if (modded != null) kinds.Add(("a kind of another race", modded));
            int applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied;
            foreach ((string what, PawnKindDef kind) in kinds)
            {
                Dictionary<XenotypeDef, float> inScope = null, outScope = null;
                InScope(fx.town, () => inScope = Avail(kind, fx.owner));
                Outside(() => outScope = Avail(kind, fx.owner));
                Expect(bad, g, Same(inScope, outScope), $"{what} ({kind.defName}): the dictionary in the town's scope ({Show(inScope)}) differs from vanilla's ({Show(outScope)})");
            }
            Expect(bad, g, Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied, $"{Patch_PawnGenerator_XenotypesAvailableFor.Applied - applied} rewrites were counted for kinds that are left alone");
            // The positive control in the same scope and fixture: the eligible kind is rewritten.
            Dictionary<XenotypeDef, float> rewritten = null;
            InScope(fx.town, () => rewritten = Avail(fx.kind, fx.owner));
            Expect(bad, g, Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied + 1, $"the eligible kind {fx.kind.defName} was not rewritten in the town's scope (applied {Patch_PawnGenerator_XenotypesAvailableFor.Applied - applied})");
            if (Def("Highmate") != null) Expect(bad, g, !rewritten.Keys.Any(k => k.defName == "Highmate"), $"Highmate (not a combatant) is an option in the rewritten dictionary {Show(rewritten)}");
            // Negative outside both scopes: vanilla's own dictionary, no rewrite.
            applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied;
            Dictionary<XenotypeDef, float> plain = null;
            Outside(() => plain = Avail(fx.kind, fx.owner));
            Dictionary<XenotypeDef, float> independent = Vanilla(fx.kind, fx.owner);
            Expect(bad, g, Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied && Same(plain, independent, 1e-5f), $"outside both scopes the dictionary for {fx.kind.defName} is {Show(plain)}, the rule gives {Show(independent)}");
            // A request that names its xenotype keeps it, made for real.
            bool freshWasOn = Patch_PawnGenerator_FreshUnrelated.On;
            var made = new List<Pawn>();
            try
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Enable();
                XenotypeDef forced = Def("Hussar") ?? Foreign(new[] { "Genie" });
                InScope(fx.town, () =>
                {
                    PawnGenerationRequest r = RequestFor(fx.kind, fx.owner, violence: false);
                    r.ForcedXenotype = forced;
                    Pawn p1 = PawnGenerator.GeneratePawn(r);
                    made.Add(p1);
                    Expect(bad, g, p1.genes?.Xenotype == forced, $"a request that forces {forced.defName} made a {p1.genes?.Xenotype?.defName}");
                    PawnGenerationRequest r2 = RequestFor(fx.kind, fx.owner, violence: false);
                    r2.AllowedXenotypes = new List<XenotypeDef> { forced };
                    Pawn p2 = PawnGenerator.GeneratePawn(r2);
                    made.Add(p2);
                    Expect(bad, g, p2.genes?.Xenotype == forced, $"a request that allows only {forced.defName} made a {p2.genes?.Xenotype?.defName}");
                });
            }
            finally
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
                Discard(made);
            }
            Log.Message(Tag + $"x11: {kinds.Count} kinds left alone ({string.Join(", ", kinds.Select(k => k.what))})");
        }

        // ---- x12 ----

        private static void TotalAndSets(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x12 total";
            Fix fx = FirstFix(c);
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town with an eligible kind");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            foreach (Fix f in new[] { fx }.Concat(Fixes(c).Where(x => x.owner.def.xenotypeSet is { Count: 1 } && x.owner.def.xenotypeSet[0].chance >= 1f).Take(1)))
            {
                Dictionary<XenotypeDef, float> vanilla = null;
                Outside(() => vanilla = Avail(f.kind, f.owner));
                float total = vanilla.Values.Sum();
                bool single = f != fx;
                string x = single ? f.owner.def.xenotypeSet[0].xenotype.defName : "Genie";
                SetMix(f.town, (x, 0.5f), ("Baseliner", 0.5f));
                Dictionary<XenotypeDef, float> got = null;
                InScope(f.town, () => got = Avail(f.kind, f.owner));
                Expect(bad, g, Near(got.Values.Sum(), total, 1e-3f * Mathf.Max(1f, total)), $"{f.owner.Name}: the rewritten dictionary sums to {got.Values.Sum():F3}, vanilla's to {total:F3}");
                Expect(bad, g, got.Count == 2 && got.Keys.All(k => k.defName == x || k.defName == "Baseliner") && Near(got.First(kv => kv.Key.defName == x).Value / total, 0.5f, 1e-3f), $"{f.owner.Name}: the rewritten dictionary is {Show(got)} for a mix of {x} and Baseliner at half");
                Log.Message(Tag + $"x12: {f.owner.Name}: vanilla sums to {total:F3}{(single ? " (a single-xenotype faction)" : "")}, rewritten {Show(got)}");
            }
            if (setsAtStart != null) Expect(bad, g, SetsFingerprint() == setsAtStart, "a FactionDef, PawnKindDef or MemeDef xenotype set is not what it was at the start of the plan");
        }

        // ---- x13 ----

        private static void Fallback(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x13 fallback";
            Fix fx = FirstFix(c);
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town with an eligible kind");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            Dictionary<XenotypeDef, float> vanilla = null;
            Outside(() => vanilla = Avail(fx.kind, fx.owner));
            int applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied, errors = AutoTest.ErrorCount;
            SetMix(fx.town, ("LW_NoSuchXenotype", 1f));
            Dictionary<XenotypeDef, float> got = null;
            InScope(fx.town, () => got = Avail(fx.kind, fx.owner));
            Expect(bad, g, Same(got, vanilla) && Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied, $"a mix of an unresolved key gave {Show(got)}, vanilla's is {Show(vanilla)}");
            if (Def("Highmate") != null)
            {
                SetMix(fx.town, ("Highmate", 1f));
                InScope(fx.town, () => got = Avail(fx.kind, fx.owner));
                Expect(bad, g, Same(got, vanilla) && Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied, $"a mix of non-combatants only gave {Show(got)}, vanilla's is {Show(vanilla)}");
            }
            Expect(bad, g, AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged for mixes the postfix cannot use");
            // A throw before the clear leaves vanilla's dictionary and logs exactly one error.
            SetMix(fx.town, ("Genie", 1f));
            Patch_PawnGenerator_XenotypesAvailableFor.FailureLogged = false;
            Patch_PawnGenerator_XenotypesAvailableFor.TestThrowBeforeClear = true;
            try
            {
                ExpectOneError(bad, g, "a throw before the postfix's clear", () => InScope(fx.town, () => got = Avail(fx.kind, fx.owner)));
            }
            finally
            {
                Patch_PawnGenerator_XenotypesAvailableFor.TestThrowBeforeClear = false;
                Patch_PawnGenerator_XenotypesAvailableFor.FailureLogged = false;
            }
            Expect(bad, g, Same(got, vanilla), $"after the postfix threw before its clear, the dictionary is {Show(got)}, vanilla's is {Show(vanilla)}");
            // A town with an unresolved key loses it at its next step; the inspect line shows only what resolves.
            SetMix(fx.town, ("Baseliner", 0.9f), ("LW_NoSuchXenotype", 0.1f));
            string line = Peoples.InspectLine(fx.town);
            Expect(bad, g, line != null && !line.Contains("LW_NoSuchXenotype"), $"the inspect line of a town with an unresolved key is {(line ?? "null")}");
            Quiet(c, fx.town);
            StepOnly(c, fx.town, 1f);
            Expect(bad, g, fx.town.xenoKeys != null && !fx.town.xenoKeys.Contains("LW_NoSuchXenotype") && Near(fx.town.xenoShares.Sum(), 1f, Eps), $"the unresolved key is still in the mix after a step: {(fx.town.xenoKeys == null ? "null" : string.Join(", ", fx.town.xenoKeys))}");
        }

        // ---- x14 ----

        private static void NoRng(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x14 no rng";
            Fix fx = FirstFix(c, f => VanillaSeed(f.owner) != null);
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town with an eligible kind and a seed");
                return;
            }
            if (RandIterations == null)
            {
                Log.Message(Tag + "x14: SKIP Rand's iteration count is not readable");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            long before = Iterations();
            Peoples.TestStepAll = true;
            Peoples.DailyStep(c, 1f);
            Peoples.TestStepAll = false;
            Expect(bad, g, Iterations() == before, $"a forced daily step drew {Iterations() - before} random numbers");
            before = Iterations();
            List<CompSettlementLife> towns = c.activeSettlements.Where(s => s.Settlement.Faction is { } f && !f.IsPlayer && VanillaSeed(f) != null).Take(10).ToList();
            for (int i = 0; i < towns.Count; i++)
            {
                ClearSeeds(c);
                towns[i].xenoKeys = null;
                towns[i].xenoShares = null;
                Peoples.TestDrawInSeed = i == towns.Count - 1;
                try
                {
                    Peoples.EnsureMix(towns[i]);
                }
                finally
                {
                    Peoples.TestDrawInSeed = false;
                }
            }
            Expect(bad, g, Iterations() == before, $"{towns.Count} seeds from scratch (one with a foreign draw inside) drew {Iterations() - before} random numbers");
            before = Iterations();
            CompSettlementLife other = c.activeSettlements.FirstOrDefault(s => s != fx.town);
            Peoples.EnsureMix(fx.town);
            if (other != null)
            {
                Peoples.EnsureMix(other);
                Peoples.Notify_Delivery(other.Settlement, fx.town, 100f);
                Peoples.Notify_Founded(fx.town, other);
            }
            Peoples.Notify_Capturing(fx.town);
            Peoples.Notify_Conquered(fx.town, fx.owner);
            Expect(bad, g, Iterations() == before, $"the notifications drew {Iterations() - before} random numbers");
            before = Iterations();
            SetMix(fx.town, ("Genie", 1f));
            InScope(fx.town, () => PawnGenerator.XenotypesAvailableFor(fx.kind, null, fx.owner));
            Expect(bad, g, Iterations() == before, $"a scoped generation call drew {Iterations() - before} random numbers");
        }

        // ---- x15 ----

        private static void InPlace(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x15 in place";
            Fix fx = FirstFix(c);
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town with an eligible kind");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            SetMix(fx.town, ("Genie", 1f));
            int applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied;
            Dictionary<XenotypeDef, float> staticDict = AccessTools.StaticFieldRefAccess<Dictionary<XenotypeDef, float>>(typeof(PawnGenerator), "tmpXenotypeChances");
            Dictionary<XenotypeDef, float> returned = null;
            InScope(fx.town, () => returned = PawnGenerator.XenotypesAvailableFor(fx.kind, null, fx.owner));
            Expect(bad, g, Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied + 1 && ReferenceEquals(returned, staticDict), $"the dictionary after a rewrite is {(ReferenceEquals(returned, staticDict) ? "vanilla's own" : "another object")} (applied {Patch_PawnGenerator_XenotypesAvailableFor.Applied - applied})");
            int genie = 0;
            InScope(fx.town, () =>
            {
                for (int i = 0; i < 20; i++)
                    if (PawnGenerator.GetXenotypeForGeneratedPawn(RequestFor(fx.kind, fx.owner))?.defName == "Genie") genie++;
            });
            Expect(bad, g, genie == 20, $"{genie} of 20 pawns of a town that is all Genie were Genie");
        }

        // ---- x16 ----

        private static void NoSeedingInGeneration(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x16 no seeding";
            Fix fx = FirstFix(c, f => VanillaSeed(f.owner) != null);
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town with an eligible kind and a seed");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            fx.town.xenoKeys = null;
            fx.town.xenoShares = null;
            Dictionary<XenotypeDef, float> vanilla = null, got = null;
            Outside(() => vanilla = Avail(fx.kind, fx.owner));
            int applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied;
            InScope(fx.town, () => got = Avail(fx.kind, fx.owner));
            Expect(bad, g, Same(got, vanilla) && Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied, $"a town without a mix in scope got {Show(got)}, vanilla's is {Show(vanilla)}");
            bool freshWasOn = Patch_PawnGenerator_FreshUnrelated.On;
            Pawn pawn = null;
            try
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Enable();
                InScope(fx.town, () => pawn = PawnGenerator.GeneratePawn(RequestFor(fx.kind, fx.owner)));
            }
            finally
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
                Discard(new[] { pawn });
            }
            Expect(bad, g, fx.town.xenoKeys == null && fx.town.xenoShares == null, "a pawn generated in the scope of a town without a mix gave the town a mix (seeded inside a generation)");
            // The positive control: with a mix the next call is rewritten.
            Peoples.EnsureMix(fx.town);
            applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied;
            InScope(fx.town, () => PawnGenerator.XenotypesAvailableFor(fx.kind, null, fx.owner));
            Expect(bad, g, fx.town.xenoKeys != null && Patch_PawnGenerator_XenotypesAvailableFor.Applied == applied + 1, "after EnsureMix the next scoped call was not rewritten");
        }

        // ---- x17 ----

        private static void TownMap(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x17 town map";
            Fix fx = null;
            foreach (Fix f in Fixes(c))
            {
                if (SettlementOps.Protected(f.town.Settlement) || c.roots.Exists(r => r.settlementId == f.town.Settlement.ID)) continue;
                // The most defenders: the largest garrison (the map's defenders follow it), so the case judges as many as the world allows.
                if (fx == null || f.town.garrison > fx.town.garrison) fx = f;
            }
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town to generate a map for (a gap, not a pass)");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            CompSettlementLife town = fx.town;
            Settlement settlement = town.Settlement;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool mapsBefore = stored.townMaps, freshWasOn = Patch_PawnGenerator_FreshUnrelated.On;
            XenotypeDef n = Def("Neanderthal") ?? Foreign(null);
            try
            {
                if (!Patch_PawnGenerator_FreshUnrelated.On) Patch_PawnGenerator_FreshUnrelated.Enable();
                SetMix(town, (n.defName, 0.9f), ("Baseliner", 0.1f));
                foreach (bool maps in new[] { true, false })
                {
                    stored.townMaps = maps;
                    TownMapChecks.PawnBaseline baseline = TownMapChecks.PawnBaseline.Take();
                    var made = new List<Pawn>();
                    Map map = null;
                    int errors = AutoTest.ErrorCount, people = 0, picked = 0;
                    var others = new List<string>();
                    try
                    {
                        map = GetOrGenerateMapUtility.GetOrGenerateMap(settlement.Tile, new IntVec3(150, 1, 150), null);
                        LongEventDrain.Drain("xeno"); // v0.4 s13 round2: the burst has no frames; pump what the map queued
                        if (map == null)
                        {
                            bad.Add($"xenotypes ({g}): the map of {settlement.LabelCap} was not made");
                            continue;
                        }
                        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
                        {
                            if (pawn.Faction != fx.owner) continue;
                            made.Add(pawn);
                            if (pawn.genes == null || !pawn.RaceProps.Humanlike || !EligibleKind(pawn.kindDef)) continue;
                            people++;
                            if (pawn.genes.Xenotype == n) picked++;
                            else others.Add($"{pawn.kindDef.defName}/{pawn.genes.Xenotype?.defName}");
                        }
                    }
                    finally
                    {
                        TownMapChecks.Dispose(map, settlement, baseline, made);
                    }
                    Expect(bad, g, TownMixScope.MapTown == null, $"the map's town was still in scope after the map of {settlement.LabelCap} was made");
                    Expect(bad, g, AutoTest.ErrorCount == errors, $"{AutoTest.ErrorCount - errors} errors were logged while the map of {settlement.LabelCap} was made");
                    if (people < 10)
                    {
                        Log.Message(Tag + $"x17: UNEXERCISED the map of {settlement.LabelCap} (town maps {(maps ? "on" : "off")}) had {people} defenders of eligible kinds, too few to judge");
                        continue;
                    }
                    Expect(bad, g, picked * 2 > people, $"{picked} of {people} defenders of a town nine tenths {n.defName} are {n.defName} (town maps {(maps ? "on" : "off")}); vanilla would give a few percent (the others: {string.Join(", ", others)})");
                    Log.Message(Tag + $"x17: {settlement.LabelCap} (town maps {(maps ? "on" : "off")}): {picked} of {people} defenders are {n.defName}");
                }
            }
            finally
            {
                stored.townMaps = mapsBefore;
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
            }
        }

        // ---- x19 ----

        private static void CostAnchor(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x19 cost anchor";
            XenotypeDef neanderthal = Def("Neanderthal");
            Fix fx = null;
            XenotypeDef cheapest = null;
            foreach (Fix f in Fixes(c))
            {
                Dictionary<XenotypeDef, float> v = Vanilla(f.kind, f.owner);
                XenotypeDef cheap = null;
                foreach (KeyValuePair<XenotypeDef, float> kv in v)
                    if (kv.Value > 0f && kv.Key != null && kv.Key.canGenerateAsCombatant && (cheap == null || kv.Key.combatPowerFactor < cheap.combatPowerFactor)) cheap = kv.Key;
                if (cheap != null && cheap.combatPowerFactor < 1.6f - 1e-3f && neanderthal != null) { (fx, cheapest) = (f, cheap); break; }
            }
            if (fx == null)
            {
                bad.Add($"xenotypes ({g}): no town whose faction's cheapest combatant costs less than a Neanderthal (a gap, not a pass)");
                return;
            }
            using var snapshot = new Restorer(new WorldSnap(c));
            bool freshWasOn = Patch_PawnGenerator_FreshUnrelated.On;
            var made = new List<Pawn>();
            FactionDef def = fx.owner.def;
            try
            {
                SetMix(fx.town, ("Neanderthal", 1f));
                // (a) The dictionary: the mix and the anchor at a thousandth.
                Dictionary<XenotypeDef, float> vanilla = null, got = null;
                Outside(() => vanilla = Avail(fx.kind, fx.owner));
                float total = vanilla.Values.Sum();
                int anchored = Patch_PawnGenerator_XenotypesAvailableFor.Anchored;
                InScope(fx.town, () => got = Avail(fx.kind, fx.owner));
                bool shape = got.Count == 2 && got.TryGetValue(neanderthal, out float vn) && got.TryGetValue(cheapest, out float vc)
                             && Near(vn / (total / 1.001f), 1f, Eps) && Near(vc / (total * 0.001f / 1.001f), 1f, Eps);
                Expect(bad, g, shape && Patch_PawnGenerator_XenotypesAvailableFor.Anchored == anchored + 1, $"x19a: the dictionary is {Show(got)} (anchored {Patch_PawnGenerator_XenotypesAvailableFor.Anchored - anchored}), expected Neanderthal {total / 1.001f:F3} and {cheapest.defName} {total * 0.001f / 1.001f:F3}");
                // (b) The group makers' minimum in scope is no more than the def-derived one.
                foreach (PawnGroupMaker m in def.pawnGroupMakers.Where(m => m.kindDef == PawnGroupKindDefOf.Combat))
                {
                    float scoped = 0f, plain = 0f;
                    var parms = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, faction = fx.owner, tile = fx.town.Settlement.Tile };
                    InScope(fx.town, () => scoped = m.MinPointsToGenerateAnything(def, parms));
                    Outside(() => plain = m.MinPointsToGenerateAnything(def));
                    Expect(bad, g, scoped <= plain * (1f + 1e-4f), $"x19b: a combat maker's minimum is {scoped:F1} points in the town's scope, {plain:F1} by the def");
                }
                // (c) A group at the minimum the raid clamp computes is made, with no error.
                if (!Patch_PawnGenerator_FreshUnrelated.On) Patch_PawnGenerator_FreshUnrelated.Enable();
                int errors = AutoTest.ErrorCount, count = 0;
                InScope(fx.town, () =>
                {
                    var parms = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, faction = fx.owner, points = def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat) * 1.05f, seed = 1, tile = fx.town.Settlement.Tile };
                    foreach (Pawn pawn in PawnGroupMakerUtility.GeneratePawns(parms, warnOnZeroResults: false).ToList())
                    {
                        made.Add(pawn);
                        count++;
                    }
                });
                Expect(bad, g, count >= 1 && AutoTest.ErrorCount == errors, $"x19c: a group at the faction's minimum points had {count} pawns and logged {AutoTest.ErrorCount - errors} errors");
                // (d) Every settlement maker can be generated from at the bottom of the points the town map plans for it.
                foreach (PawnGroupMaker m in def.pawnGroupMakers.Where(m => m.kindDef == PawnGroupKindDefOf.Settlement))
                {
                    (float lo, float hi)? iv = TownMaps.MakerInterval(m.MinPointsToGenerateAnything(def), m.maxTotalPoints, Tuning.T.townMapMaxPoints);
                    if (iv == null) continue;
                    bool can = false;
                    InScope(fx.town, () => can = m.CanGenerateFrom(new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Settlement, faction = fx.owner, points = iv.Value.lo, tile = fx.town.Settlement.Tile }));
                    Expect(bad, g, can, $"x19d: a settlement maker of {def.defName} cannot generate from {iv.Value.lo:F0} points in a town of Neanderthal");
                }
                // (e) A mix that has people as cheap as vanilla's gets no anchor.
                SetMix(fx.town, ("Hussar", 0.6f), ("Baseliner", 0.4f));
                anchored = Patch_PawnGenerator_XenotypesAvailableFor.Anchored;
                InScope(fx.town, () => got = Avail(fx.kind, fx.owner));
                Expect(bad, g, Patch_PawnGenerator_XenotypesAvailableFor.Anchored == anchored && got.Keys.All(k => k.defName == "Hussar" || k.defName == "Baseliner"), $"x19e: a mix with Baseliner got an anchor or other keys: {Show(got)}");
            }
            finally
            {
                if (!freshWasOn) Patch_PawnGenerator_FreshUnrelated.Disable();
                Discard(made);
            }
        }

        // ---- x20 ----

        private static void PostfixCost(LivingWorldComponent c)
        {
            Fix fx = FirstFix(c);
            if (fx == null) return;
            using var snapshot = new Restorer(new WorldSnap(c));
            string[] six = { "Baseliner", "Hussar", "Genie", "Dirtmole", "Neanderthal", "Impid" };
            fx.town.xenoKeys = six.Where(k => Def(k) != null).ToList();
            fx.town.xenoShares = fx.town.xenoKeys.Select(_ => 1f / fx.town.xenoKeys.Count).ToList();
            // The scope is set once outside the loops (a closure or a context made per call would count as the patch's allocation).
            double Time(bool scoped, out long bytes)
            {
                CompSettlementLife map = TownMixScope.MapTown;
                TownMixScope.MapTown = scoped ? fx.town : null;
                try
                {
                    for (int i = 0; i < 50; i++) PawnGenerator.XenotypesAvailableFor(fx.kind, null, fx.owner);
                    long b0 = GC.GetAllocatedBytesForCurrentThread();
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < 2000; i++) PawnGenerator.XenotypesAvailableFor(fx.kind, null, fx.owner);
                    sw.Stop();
                    bytes = (GC.GetAllocatedBytesForCurrentThread() - b0) / 2000;
                    return sw.Elapsed.TotalMilliseconds * 1000.0 / 2000;
                }
                finally
                {
                    TownMixScope.MapTown = map;
                }
            }
            double inUs = Time(true, out long inBytes), outUs = Time(false, out long outBytes);
            string bytes = inBytes == 0 && outBytes == 0 ? "n/a" : (inBytes - outBytes).ToString();
            Log.Message($"[LivingWorld:peoples] postfix: in {inUs:F2} µs/call, out {outUs:F2} µs/call, extra bytes/call {bytes}");
        }

        // ---- x21: the texts ----

        private static void Texts(List<string> bad, LivingWorldComponent c)
        {
            const string g = "x21 texts";
            Fix fx = FirstFix(c);
            if (fx == null) return;
            using var snapshot = new Restorer(new WorldSnap(c));
            XenotypeDef x = Foreign(new[] { "Baseliner" });
            SetMix(fx.town, ("Baseliner", 0.6f), (x.defName, 0.395f), ("LW_NoSuchXenotype", 0.005f));
            string line = Peoples.InspectLine(fx.town);
            string[] rows = Peoples.TabRows(fx.town, out int[] index, out string tip);
            Expect(bad, g, line != null && line.Contains(x.LabelCap.Resolve()) && !line.Contains("LW_NoSuchXenotype"), $"the inspect line is {(line ?? "null")}");
            Expect(bad, g, rows != null && rows.Length >= 2 && index != null && index.Length == rows.Length && !string.IsNullOrEmpty(tip), $"the tab has {rows?.Length ?? -1} rows");
            Expect(bad, g, c.ExistingStateFor(fx.owner) is { } fs && (Peoples.FactionLine(fs) ?? "").Length > 0, "the faction line is empty");
            // Dust is kept out of the rows and summed into one "others" row.
            SetMix(fx.town, ("Baseliner", 0.99f), (x.defName, 0.005f), ("Hussar", 0.005f));
            rows = Peoples.TabRows(fx.town, out index, out _);
            Expect(bad, g, rows != null && rows.Length == 2 && index[1] == -1, $"a mix with two entries below the shown share has {rows?.Length ?? -1} rows (expected the first and an others row)");
        }

        // ---- Invariants ----

        private static void Invariants(List<string> bad, LivingWorldComponent c)
        {
            const string g = "invariants";
            // The daily metrics line carries the peoples while the part is on (also with Biotech alone, where the faiths are not).
            string metrics = WorldChecks.DlcMetrics();
            Expect(bad, g, metrics != null && metrics.Contains("peopleTowns"), $"the daily dlc metrics line is {(metrics ?? "null")}, expected it to carry peopleTowns");
            int broken = 0;
            string first = null;
            foreach (CompSettlementLife s in c.activeSettlements)
            {
                if (s.xenoKeys == null) continue;
                bool ok = s.xenoShares != null && s.xenoShares.Count == s.xenoKeys.Count && s.xenoKeys.Count <= Peoples.K && Near(s.xenoShares.Sum(), 1f, Eps) && s.xenoShares.All(v => !float.IsNaN(v) && v > 0f);
                if (!ok)
                {
                    broken++;
                    first ??= $"{s.Settlement.LabelCap}: {string.Join(", ", s.xenoKeys.Select((k, i) => $"{k} {(i < s.xenoShares?.Count ? s.xenoShares[i] : float.NaN):F4}"))}";
                }
            }
            Expect(bad, g, broken == 0, $"{broken} towns have a broken mix (first: {first})");
            Expect(bad, g, Bridge.Scope == null && TownMixScope.MapTown == null, "a scope was left set");
            Expect(bad, g, !Peoples.Seeding, "Seeding was left set");
            Log.Message(Tag + $"invariants: {c.activeSettlements.Count(s => s.xenoKeys != null)} towns with a mix, K {Peoples.K}, anchored {Patch_PawnGenerator_XenotypesAvailableFor.Anchored}, applied {Patch_PawnGenerator_XenotypesAvailableFor.Applied}");
        }

        // ---- The probe of DlcInertChecks ----

        /// <summary>
        /// One generation in a town's test scope with a forced mix {Genie 1}: (made, rewritten). <paramref name="real"/> makes a pawn through the generator
        /// instead of asking for the dictionary (pawns discarded). The town's mix and the scope are put back.
        /// </summary>
        internal static (bool made, bool rewritten) GenerationProbe(LivingWorldComponent c, bool real = false)
        {
            Fix fx = FirstFix(c);
            if (fx == null) return (false, false);
            (List<string> keys, List<float> shares, CompSettlementLife map) = (fx.town.xenoKeys, fx.town.xenoShares, TownMixScope.MapTown);
            int applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied;
            Pawn pawn = null;
            try
            {
                SetMix(fx.town, ("Genie", 1f));
                TownMixScope.MapTown = fx.town;
                if (real) pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(fx.kind, fx.owner, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                else PawnGenerator.XenotypesAvailableFor(fx.kind, null, fx.owner);
            }
            finally
            {
                TownMixScope.MapTown = map;
                (fx.town.xenoKeys, fx.town.xenoShares) = (keys, shares);
                if (pawn != null && !pawn.Discarded) pawn.Discard(silentlyRemoveReferences: true);
            }
            return (true, Patch_PawnGenerator_XenotypesAvailableFor.Applied != applied);
        }

        // ---- The removal fixture ----

        private const int RemovalDraws = 24;

        /// <summary>
        /// For tools/removal-check.sh (<see cref="TributaryChecks"/>' removal saves): one retained pawn of a xenotype outside its faction's set, made through a
        /// town's scope, so both saves carry a pawn only this part could have made. Returns the sidecar lines ("" when not applicable). A problem goes to
        /// <paramref name="bad"/>.
        /// </summary>
        internal static string RemovalPawn(List<string> bad)
        {
            if (!Dlc.Xenotypes)
            {
                Log.Message("[LivingWorld:test] removal: no xeno pawn (biotech " + (ModsConfig.BiotechActive ? "off" : "absent") + ")");
                return "";
            }
            LivingWorldComponent c = LivingWorldComponent.Instance;
            Fix fx = Fixes(c).FirstOrDefault(f => Tributaries.RecordFor(f.town.Settlement.ID) == null);
            if (fx == null)
            {
                bad.Add("removal: no town with an eligible combat kind for the xeno pawn");
                return "";
            }
            XenotypeDef x = DefDatabase<XenotypeDef>.AllDefsListForReading.FirstOrDefault(d => d.modContentPack?.IsOfficialMod == true && d.canGenerateAsCombatant && d != XenotypeDefOf.Baseliner && !(fx.owner.def.xenotypeSet?.Contains(d) ?? false));
            if (x == null)
            {
                bad.Add("removal: no xenotype outside the faction's set for the xeno pawn");
                return "";
            }
            (List<string> keys, List<float> shares, CompSettlementLife map) = (fx.town.xenoKeys, fx.town.xenoShares, TownMixScope.MapTown);
            Pawn pawn = null;
            int applied = Patch_PawnGenerator_XenotypesAvailableFor.Applied, draws = 0;
            string last = null;
            try
            {
                SetMix(fx.town, (x.defName, 1f));
                TownMixScope.MapTown = fx.town;
                // The forced mix keeps the owner's cost anchor (about 1 pawn in 1000), so a draw of another xenotype is discarded and drawn again, within a bound.
                for (; draws < RemovalDraws && pawn == null; draws++)
                {
                    Pawn drawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(fx.kind, fx.owner, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, mustBeCapableOfViolence: true));
                    last = drawn?.genes?.Xenotype?.defName;
                    if (drawn?.genes?.Xenotype == x) pawn = drawn;
                    else if (drawn != null && !drawn.Discarded) drawn.Discard(silentlyRemoveReferences: true);
                }
            }
            finally
            {
                TownMixScope.MapTown = map;
                (fx.town.xenoKeys, fx.town.xenoShares) = (keys, shares);
            }
            // Vanilla retries a generation that it discards, and each retry asks again, so the rewrites are at least one.
            int rewrites = Patch_PawnGenerator_XenotypesAvailableFor.Applied - applied;
            if (rewrites < 1 || pawn == null)
            {
                bad.Add($"removal: the xeno pawn is a {last} (expected {x.defName}) after {draws} draws, rewrites {rewrites}");
                return "";
            }
            Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            Log.Message($"[LivingWorld:test] removal: xeno pawn {pawn.LabelShort} ({x.defName}) kept in the world");
            return $"xenoPawn={pawn.thingIDNumber}\nxenoHash={GenText.StableStringHash(x.defName)}\n";
        }
    }
}
