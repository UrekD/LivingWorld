using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The peoples map (Biotech only, specs/dlc-d4-exec.md). Each simulated town keeps a mix of xenotypes (<see cref="CompSettlementLife.xenoKeys"/>: xenotype
    /// defNames, shares summing to 1). It starts as what vanilla would generate for the owner's faction (<see cref="FactionSeed"/>) blended with the
    /// neighbouring factions at the border; then the owner's seed pulls it, neighbouring towns of another majority seep in, trade carries a sample of the
    /// seller's people, a conqueror's majority settles, settlers bring their home town's mix. Groups generated for a town take their xenotypes from the mix
    /// (<see cref="Patch_PawnGenerator_XenotypesAvailableFor"/>). Nothing here draws a number from the shared random stream (the one foreign call, vanilla's
    /// own dictionary in the seed, runs inside a pushed state), nothing runs unless <see cref="Dlc.Xenotypes"/>, and only our own comp fields are written.
    /// </summary>
    public static class Peoples
    {
        /// <summary>Hard cap on a town's entries (the postfix's buffers are made for it, plus one for the cost anchor).</summary>
        internal const int MaxEntries = 16;
        /// <summary>The random state pushed around the seed's call into vanilla's code.</summary>
        internal const int SeedRandSeed = 1704;
        private const float MajorityShare = 0.5f;
        private const int ShownRows = 4;
        private const float OthersRowShare = 0.005f;

        internal static int K => Mathf.Clamp(Tuning.T.xenoMaxPerTown, 1, MaxEntries);

        /// <summary>True only inside <see cref="FactionSeed"/>'s call into vanilla's dictionary (try/finally): the generation patch stands down.</summary>
        internal static bool Seeding;
        /// <summary>Test switch, sticky: every <see cref="DailyStep"/> takes a town step for every town until it is cleared (the callers put it back in a finally; a new world resets it).</summary>
        internal static bool TestStepAll;
        /// <summary>Test seams: every Notify_* throws inside its try; the seed throws; the seed draws a number inside its pushed state (a foreign patch's draw).</summary>
        internal static bool TestThrowInHook, TestThrowInSeed, TestDrawInSeed;
        /// <summary>Town steps taken by the last daily step; seeds made since the reset (history logs, tests).</summary>
        public static int StatTownSteps, StatSeeded;
        /// <summary>The sum of the trade weight towns had taken in at their steps, and the number of steps (the mean is a reading).</summary>
        internal static double StatTradeWeightSum;
        internal static int StatTradeSteps;
        /// <summary>The day of the last hook failure that was logged (one error per day); tests reset it.</summary>
        internal static int HookFailureDay = int.MinValue;

        internal static readonly Func<string, bool> Resolves = key => Resolve(key) != null;

        private static readonly Dictionary<string, XenotypeDef> resolved = new Dictionary<string, XenotypeDef>();
        private static readonly Dictionary<FactionDef, PawnKindDef> seedKinds = new Dictionary<FactionDef, PawnKindDef>();
        private static readonly List<CompSettlementLife> near = new List<CompSettlementLife>();
        private static readonly List<CompSettlementLife> nearSeed = new List<CompSettlementLife>();
        private static readonly List<string> gainKeys = new List<string>();
        private static readonly List<float> gainValues = new List<float>();
        private static readonly List<string> blendKeys = new List<string>();
        private static readonly List<float> blendShares = new List<float>();
        // What a hook saves of the town it changes, so a failure leaves the mix as it was.
        private static readonly List<string> snapKeys = new List<string>();
        private static readonly List<float> snapShares = new List<float>();
        private static bool snapHadKeys, snapHadShares;
        private static float snapUsed;
        // Texts the UI asks for every frame, kept while the mix (and the day) is the same.
        private sealed class TownText
        {
            public int sig;
            public string[] rows;
            public int[] index;
            public string tip, inspect;
        }
        private static readonly Dictionary<int, TownText> townTexts = new Dictionary<int, TownText>();
        private static readonly Dictionary<int, (int sig, string line)> factionLines = new Dictionary<int, (int, string)>();
        private static long effectTicks;

        /// <summary>A new world: nothing from the previous one may leak through statics.</summary>
        public static void ResetStatics()
        {
            resolved.Clear();
            seedKinds.Clear();
            near.Clear();
            nearSeed.Clear();
            gainKeys.Clear();
            gainValues.Clear();
            blendKeys.Clear();
            blendShares.Clear();
            snapKeys.Clear();
            snapShares.Clear();
            townTexts.Clear();
            factionLines.Clear();
            effectTicks = 0;
            StatTownSteps = StatSeeded = 0;
            StatTradeWeightSum = 0;
            StatTradeSteps = 0;
            TestThrowInHook = TestThrowInSeed = TestDrawInSeed = false;
            Seeding = false;
            TestStepAll = false;
            HookFailureDay = int.MinValue;
            Patch_PawnGenerator_XenotypesAvailableFor.Applied = 0;
            Patch_PawnGenerator_XenotypesAvailableFor.Anchored = 0;
            Patch_PawnGenerator_XenotypesAvailableFor.FailureLogged = false;
        }

        private static int Day() => FloorDiv(SimClock.Now, GenDate.TicksPerDay);

        private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        private static int Mod(int a, int b) => ((a % b) + b) % b;

        // ---- Xenotypes by key ----

        /// <summary>The xenotype a key names (its defName), null when it does not exist or the part is inert. Cached, also for a missing one.</summary>
        public static XenotypeDef Resolve(string key)
        {
            if (key == null || !Dlc.Xenotypes) return null;
            if (resolved.TryGetValue(key, out XenotypeDef def)) return def;
            def = DefDatabase<XenotypeDef>.GetNamedSilentFail(key);
            resolved[key] = def;
            return def;
        }

        public static string KeyOf(XenotypeDef def) => def?.defName;

        /// <summary>Both lists exist, are as long as each other and at least one key resolves.</summary>
        private static bool ValidMix(List<string> keys, List<float> shares)
        {
            if (keys == null || shares == null || keys.Count != shares.Count) return false;
            for (int i = 0; i < keys.Count; i++)
                if (Resolve(keys[i]) != null) return true;
            return false;
        }

        /// <summary>The town's largest people that still exists (an unresolved key is skipped; the earlier entry on a tie).</summary>
        public static bool Dominant(CompSettlementLife s, out XenotypeDef def, out float share)
        {
            def = null;
            share = 0f;
            if (!Dlc.Xenotypes) return false;
            List<string> keys = s?.xenoKeys;
            List<float> shares = s?.xenoShares;
            if (keys == null || shares == null) return false;
            for (int i = 0; i < keys.Count && i < shares.Count; i++)
            {
                if (def != null && shares[i] <= share) continue;
                XenotypeDef candidate = Resolve(keys[i]);
                if (candidate == null) continue;
                def = candidate;
                share = shares[i];
            }
            return def != null;
        }

        // ---- The faction's seed ----

        private static bool EligibleKind(PawnKindDef k) => k != null && k.race == ThingDefOf.Human && k.useFactionXenotypes && k.xenotypeSet == null;

        private static PawnKindDef FirstEligible(List<PawnGenOption> options)
        {
            if (options == null) return null;
            for (int i = 0; i < options.Count; i++)
                if (EligibleKind(options[i].kind)) return options[i].kind;
            return null;
        }

        /// <summary>
        /// The kind whose xenotype dictionary is the faction's own: the first kind of the basic member, the settlement makers, the combat makers, every other
        /// maker, then the guards, then the traders that is a human taking the faction's xenotypes with no set of its own. Null: none (the faction gets no seed).
        /// </summary>
        internal static PawnKindDef SeedKind(FactionDef def)
        {
            if (def == null) return null;
            if (seedKinds.TryGetValue(def, out PawnKindDef cached)) return cached;
            PawnKindDef kind = EligibleKind(def.basicMemberKind) ? def.basicMemberKind : null;
            List<PawnGroupMaker> makers = def.pawnGroupMakers;
            if (kind == null && makers != null)
            {
                foreach (PawnGroupKindDef want in new[] { PawnGroupKindDefOf.Settlement, PawnGroupKindDefOf.Combat })
                    foreach (PawnGroupMaker m in makers)
                        if (kind == null && m.kindDef == want) kind = FirstEligible(m.options);
                foreach (PawnGroupMaker m in makers)
                    if (kind == null && m.kindDef != PawnGroupKindDefOf.Settlement && m.kindDef != PawnGroupKindDefOf.Combat) kind = FirstEligible(m.options);
                foreach (PawnGroupMaker m in makers)
                    if (kind == null) kind = FirstEligible(m.guards);
                foreach (PawnGroupMaker m in makers)
                    if (kind == null) kind = FirstEligible(m.traders);
            }
            seedKinds[def] = kind;
            return kind;
        }

        /// <summary>
        /// What vanilla would generate for the faction's people (its xenotype set, the primary ideo's memes, the baseliner remainder, and every other mod's patch on
        /// the method), as shares summing to 1, the K largest above the erase floor. Cached on the faction's existing <see cref="FactionState"/> with the primary
        /// ideo's id it was made with. False: no seed (no eligible kind, or the faction has no state). Never called from a generation or the UI: vanilla's call
        /// refills the scratch dictionary a generation may be iterating.
        /// </summary>
        internal static bool FactionSeed(Faction f, out List<string> keys, out List<float> shares)
        {
            keys = null;
            shares = null;
            if (!Dlc.Xenotypes || f == null) return false;
            FactionState fs = LivingWorldComponent.Instance?.ExistingStateFor(f);
            if (fs == null) return false;
            int ideoId = f.ideos?.PrimaryIdeo?.id ?? -1;
            if (fs.xenoSeedIdeo != ideoId || fs.xenoSeedKeys == null || fs.xenoSeedShares == null)
            {
                var madeKeys = new List<string>(8);
                var madeShares = new List<float>(8);
                PawnKindDef kind = SeedKind(f.def);
                if (kind != null)
                {
                    // The one foreign call: a patch of another mod on it runs inside the pushed state, so nothing it draws reaches the shared stream.
                    Seeding = true;
                    Rand.PushState(SeedRandSeed);
                    try
                    {
                        if (TestThrowInSeed) throw new InvalidOperationException("test seam");
                        if (TestDrawInSeed) _ = Rand.Value;
                        float total = 0f;
                        Dictionary<XenotypeDef, float> dictionary = PawnGenerator.XenotypesAvailableFor(kind, null, f);
                        foreach (KeyValuePair<XenotypeDef, float> kv in dictionary)
                            if (kv.Key != null && kv.Value > 0f) total += kv.Value;
                        if (total > 0f)
                            foreach (KeyValuePair<XenotypeDef, float> kv in dictionary)
                                if (kv.Key != null && kv.Value > 0f)
                                {
                                    madeKeys.Add(kv.Key.defName);
                                    madeShares.Add(kv.Value / total);
                                }
                    }
                    finally
                    {
                        Rand.PopState();
                        Seeding = false;
                    }
                    TownMix.Normalize(madeKeys, madeShares, Tuning.T.xenoDropShare, K, Resolves);
                }
                fs.xenoSeedKeys = madeKeys;
                fs.xenoSeedShares = madeShares;
                fs.xenoSeedIdeo = ideoId;
            }
            keys = fs.xenoSeedKeys;
            shares = fs.xenoSeedShares;
            return keys.Count > 0 && shares.Count == keys.Count;
        }

        /// <summary>Entries below the erase floor go (their share is set to 0 for the next normalise), except the owner's own seed peoples.</summary>
        internal static void Prune(List<string> keys, List<float> shares, List<string> seedKeys)
        {
            float floor = Tuning.T.xenoDropShare;
            for (int i = 0; i < keys.Count && i < shares.Count; i++)
                if (shares[i] < floor && TownMix.IndexOf(seedKeys, keys[i]) < 0) shares[i] = 0f;
        }

        /// <summary>The seed takes in a share of the neighbours' seed: (1 − w) of itself and w of theirs, w = the border blend times the foreign fraction.</summary>
        internal static void BorderBlend(ref List<string> keys, ref List<float> shares, List<string> nKeys, List<float> nShares, float foreignFraction) =>
            TownMix.Blend(ref keys, ref shares, nKeys, nShares, Tuning.T.xenoBorderBlend * foreignFraction);

        /// <summary>
        /// A valid mix, seeding one if needed: the owner's seed with the border blend (neighbouring towns' factions' seeds, population-weighted over the
        /// foreign ones, by the share of the neighbours that are foreign). It uses faction seeds, not neighbours' mixes, so the order of seeding does not
        /// matter. False: no valid mix and the owner has no seed (the lists are left as they were).
        /// </summary>
        public static bool EnsureMix(CompSettlementLife s)
        {
            if (!Dlc.Xenotypes || s == null) return false;
            if (ValidMix(s.xenoKeys, s.xenoShares)) return true;
            Faction owner = s.Settlement?.Faction;
            if (!FactionSeed(owner, out List<string> seedKeys, out List<float> seedShares)) return false;
            var keys = new List<string>(seedKeys);
            var shares = new List<float>(seedShares);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp != null)
            {
                comp.spatial.Near(s.Settlement.Tile, Tuning.T.faithDiffuseRange, nearSeed);
                blendKeys.Clear();
                blendShares.Clear();
                int total = 0, foreign = 0;
                float popForeign = 0f;
                foreach (CompSettlementLife n in nearSeed)
                {
                    Faction nf = n.Settlement.Faction;
                    if (n == s || !n.Active || nf == null || !FactionSeed(nf, out List<string> nk, out List<float> ns)) continue;
                    total++;
                    if (nf == owner) continue;
                    foreign++;
                    popForeign += n.population;
                    for (int i = 0; i < nk.Count; i++)
                    {
                        int at = TownMix.IndexOf(blendKeys, nk[i]);
                        if (at < 0)
                        {
                            blendKeys.Add(nk[i]);
                            blendShares.Add(n.population * ns[i]);
                        }
                        else blendShares[at] += n.population * ns[i];
                    }
                }
                if (popForeign > 0f)
                {
                    for (int i = 0; i < blendShares.Count; i++) blendShares[i] /= popForeign;
                    BorderBlend(ref keys, ref shares, blendKeys, blendShares, (float)foreign / total);
                }
            }
            Prune(keys, shares, seedKeys);
            TownMix.Normalize(keys, shares, 0f, K, Resolves);
            if (keys.Count == 0) return false;
            s.xenoKeys = keys;
            s.xenoShares = shares;
            StatSeeded++;
            return true;
        }

        // ---- The daily step ----

        /// <summary>
        /// Staggered by the day: a fraction (1 / xenoStepDays) of the towns steps each simulated day. Exceptions in one town are caught (the town skips its
        /// step) and logged once per step. Reads towns and factions, writes only the towns' own lists, draws nothing.
        /// </summary>
        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!Dlc.Xenotypes) return;
            int step = Math.Max(1, Tuning.T.xenoStepDays), day = Day();
            string failure = null;
            StatTownSteps = 0;
            for (int i = 0; i < comp.activeSettlements.Count; i++)
            {
                CompSettlementLife s = comp.activeSettlements[i];
                if (!TestStepAll && Mod(day + s.parent.ID, step) != 0) continue;
                try
                {
                    if (TownStep(comp, s, pace)) StatTownSteps++;
                }
                catch (Exception e)
                {
                    failure ??= $"{s.Settlement?.Label}: {e}";
                }
            }
            if (failure != null) LWLog.Error("peoples step failed for " + failure);
        }

        private static bool TownStep(LivingWorldComponent comp, CompSettlementLife s, float pace)
        {
            LivingWorldTuningDef t = Tuning.T;
            if (!EnsureMix(s)) return false;
            bool hasSeed = FactionSeed(s.Settlement.Faction, out List<string> seedKeys, out List<float> seedShares);
            // 1. The owner's people pull the town.
            if (hasSeed) TownMix.Blend(ref s.xenoKeys, ref s.xenoShares, seedKeys, seedShares, t.xenoOwnerPull * pace);
            // 2. Neighbours whose majority people is another than this town's: the majorities seep across borders, all together at most the cap.
            Dominant(s, out XenotypeDef own, out _);
            comp.spatial.Near(s.Settlement.Tile, t.faithDiffuseRange, near);
            gainKeys.Clear();
            gainValues.Clear();
            float total = 0f;
            foreach (CompSettlementLife n in near)
            {
                if (n == s || !n.Active || !Dominant(n, out XenotypeDef d, out float share) || share < MajorityShare || d == own) continue;
                float gain = t.xenoDiffuse * share * n.population / Mathf.Max(1f, n.population + s.population) * pace;
                gainKeys.Add(d.defName);
                gainValues.Add(gain);
                total += gain;
            }
            float cap = t.xenoDiffuseCap * pace, scale = total > cap && total > 0f ? cap / total : 1f;
            for (int i = 0; i < gainKeys.Count; i++) TownMix.Add(ref s.xenoKeys, ref s.xenoShares, gainKeys[i], gainValues[i] * scale);
            // 3. Peoples that no longer exist and dust go (the owner's own peoples stay); the town keeps its K largest.
            Prune(s.xenoKeys, s.xenoShares, hasSeed ? seedKeys : null);
            TownMix.Normalize(s.xenoKeys, s.xenoShares, 0f, K, Resolves);
            if (s.xenoKeys.Count == 0)
            {
                s.xenoKeys = null;
                s.xenoShares = null;
            }
            StatTradeWeightSum += s.xenoTradeUsed;
            StatTradeSteps++;
            s.xenoTradeUsed = 0f;
            return true;
        }

        // ---- Events ----

        private static void Save(CompSettlementLife s)
        {
            snapHadKeys = s.xenoKeys != null;
            snapHadShares = s.xenoShares != null;
            snapKeys.Clear();
            snapShares.Clear();
            if (snapHadKeys) snapKeys.AddRange(s.xenoKeys);
            if (snapHadShares) snapShares.AddRange(s.xenoShares);
            snapUsed = s.xenoTradeUsed;
        }

        private static void Undo(CompSettlementLife s)
        {
            s.xenoKeys = snapHadKeys ? new List<string>(snapKeys) : null;
            s.xenoShares = snapHadShares ? new List<float>(snapShares) : null;
            s.xenoTradeUsed = snapUsed;
        }

        /// <summary>A hook failed: the town's mix is put back, the first failure of the day is logged, and the host operation goes on.</summary>
        private static void HookFailed(string hook, CompSettlementLife s, Exception e)
        {
            Undo(s);
            int day = Day();
            if (HookFailureDay == day) return;
            HookFailureDay = day;
            LWLog.Error($"peoples hook {hook} failed for {s?.Settlement?.Label}: {e}");
        }

        /// <summary>
        /// Goods were delivered (<see cref="Trade.Deliver"/>): the buyer takes a sample of the seller's people, its weight in proportion to the size of the
        /// delivery, at most <c>xenoTradeCap</c> between two steps of the buyer. There is no floor per delivery: small ones add up until the buyer's step judges
        /// them. Goods from nowhere (the colony's aid, a town that is gone) and a seller with no mix carry nobody.
        /// </summary>
        public static void Notify_Delivery(Settlement seller, CompSettlementLife buyer, float amount)
        {
            if (!Dlc.Xenotypes || seller == null || buyer == null || amount <= 0f || !buyer.Active) return;
            CompSettlementLife from = seller.GetComponent<CompSettlementLife>();
            if (from == null || from == buyer || !ValidMix(from.xenoKeys, from.xenoShares)) return;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                Save(buyer);
                if (TestThrowInHook) throw new InvalidOperationException("test seam");
                if (!EnsureMix(buyer) || SameMix(buyer, from)) return;
                LivingWorldTuningDef t = Tuning.T;
                float w = Mathf.Min(t.xenoTrade * Mathf.Min(1f, amount / Mathf.Max(1f, buyer.population * 1.5f)), t.xenoTradeCap - buyer.xenoTradeUsed);
                if (!(w > 0f)) return;
                buyer.xenoTradeUsed += w;
                TownMix.Blend(ref buyer.xenoKeys, ref buyer.xenoShares, from.xenoKeys, from.xenoShares, w);
                TownMix.Normalize(buyer.xenoKeys, buyer.xenoShares, 0f, K, Resolves);
            }
            catch (Exception e)
            {
                HookFailed("delivery", buyer, e);
            }
            finally
            {
                effectTicks += Stopwatch.GetTimestamp() - t0;
            }
        }

        private static bool SameMix(CompSettlementLife a, CompSettlementLife b)
        {
            if (a.xenoKeys.Count != b.xenoKeys.Count) return false;
            for (int i = 0; i < a.xenoKeys.Count; i++)
                if (Math.Abs(a.xenoShares[i] - TownMix.Get(b.xenoKeys, b.xenoShares, a.xenoKeys[i])) > 1e-6f) return false;
            return true;
        }

        /// <summary>
        /// A town is about to change hands (<see cref="SettlementOps.Capture"/>, its first line): it gets its mix while the old owner is still the owner (a town
        /// with none would otherwise be seeded with the new owner's people), whatever path takes it: a battle, a liberation, a rising, a tributary's capture.
        /// </summary>
        public static void Notify_Capturing(CompSettlementLife s)
        {
            if (!Dlc.Xenotypes || s == null || !s.initialized) return;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                Save(s);
                if (TestThrowInHook) throw new InvalidOperationException("test seam");
                EnsureMix(s);
            }
            catch (Exception e)
            {
                HookFailed("capturing", s, e);
            }
            finally
            {
                effectTicks += Stopwatch.GetTimestamp() - t0;
            }
        }

        /// <summary>A town was taken by force (<see cref="Battle.Resolve"/>, right after the capture): the conqueror's majority people gain <c>xenoConquest</c> of it.</summary>
        public static void Notify_Conquered(CompSettlementLife s, Faction conqueror)
        {
            if (!Dlc.Xenotypes || s == null || conqueror == null) return;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                Save(s);
                if (TestThrowInHook) throw new InvalidOperationException("test seam");
                EnsureMix(s);
                if (ValidMix(s.xenoKeys, s.xenoShares) && FactionSeed(conqueror, out List<string> seedKeys, out List<float> seedShares) && TownMix.Dominant(seedKeys, seedShares, out string key, out _))
                {
                    TownMix.Add(ref s.xenoKeys, ref s.xenoShares, key, Tuning.T.xenoConquest);
                    TownMix.Normalize(s.xenoKeys, s.xenoShares, 0f, K, Resolves);
                }
            }
            catch (Exception e)
            {
                HookFailed("conquest", s, e);
            }
            finally
            {
                effectTicks += Stopwatch.GetTimestamp() - t0;
            }
        }

        /// <summary>Settlers carry their home town's mix (into lists of their own) to the town they found; with none to carry, the town seeds at its first step.</summary>
        public static void Notify_Founded(CompSettlementLife town, CompSettlementLife origin)
        {
            if (!Dlc.Xenotypes || town == null || origin == null) return;
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                Save(town);
                if (TestThrowInHook) throw new InvalidOperationException("test seam");
                if (ValidMix(origin.xenoKeys, origin.xenoShares)) TownMix.CopyFrom(ref town.xenoKeys, ref town.xenoShares, origin.xenoKeys, origin.xenoShares);
            }
            catch (Exception e)
            {
                HookFailed("settlers", town, e);
            }
            finally
            {
                effectTicks += Stopwatch.GetTimestamp() - t0;
            }
        }

        // ---- Faction aggregates ----

        /// <summary>The faction's mix: its active towns' mixes weighted by population, worked out once per simulated day from the mixes alone (UI, D5).</summary>
        public static void EnsureAggregate(FactionState fs)
        {
            if (!Dlc.Xenotypes || fs == null) return;
            int day = Day();
            if (fs.xenoKeys != null && fs.xenoShares != null && fs.xenoAggregateDay == day) return;
            fs.xenoKeys ??= new List<string>(8);
            fs.xenoShares ??= new List<float>(8);
            fs.xenoKeys.Clear();
            fs.xenoShares.Clear();
            fs.xenoAggregateDay = day;
            float total = 0f;
            foreach (CompSettlementLife s in fs.settlements)
            {
                if (!s.Active || s.Settlement.Faction != fs.faction || !ValidMix(s.xenoKeys, s.xenoShares)) continue;
                for (int i = 0; i < s.xenoKeys.Count; i++)
                {
                    if (Resolve(s.xenoKeys[i]) == null) continue;
                    float w = s.population * s.xenoShares[i];
                    int at = TownMix.IndexOf(fs.xenoKeys, s.xenoKeys[i]);
                    if (at < 0)
                    {
                        fs.xenoKeys.Add(s.xenoKeys[i]);
                        fs.xenoShares.Add(w);
                    }
                    else fs.xenoShares[at] += w;
                    total += w;
                }
            }
            if (total <= 0f)
            {
                fs.xenoKeys.Clear();
                fs.xenoShares.Clear();
                return;
            }
            for (int i = 0; i < fs.xenoShares.Count; i++) fs.xenoShares[i] /= total;
        }

        // ---- What the player reads ----

        private static int Mix(int h, int v) => unchecked((h * 31) ^ v);

        private static int Signature(List<string> keys, List<float> shares, int seed)
        {
            int h = Mix(seed, Day());
            if (keys == null || shares == null) return h;
            for (int i = 0; i < keys.Count && i < shares.Count; i++) h = Mix(Mix(h, keys[i]?.GetHashCode() ?? 0), BitConverter.SingleToInt32Bits(shares[i]));
            return h;
        }

        private static string LabelOf(XenotypeDef def) => def.label.NullOrEmpty() ? def.defName : def.LabelCap.Resolve();

        /// <summary>
        /// The peoples texts of a town, worked out again only when its mix (or the day) changed; null when inert or the town has no mix. Rows are the resolving
        /// peoples of at least <c>xenoMinShare</c>, largest first, then one "others" row for the rest when it is worth showing (index −1).
        /// </summary>
        private static TownText TextsOf(CompSettlementLife s)
        {
            if (!Dlc.Xenotypes || s == null || !ValidMix(s.xenoKeys, s.xenoShares)) return null;
            int sig = Signature(s.xenoKeys, s.xenoShares, s.parent.ID);
            if (townTexts.TryGetValue(s.parent.ID, out TownText cached) && cached.sig == sig) return cached;
            float minShare = Tuning.T.xenoMinShare;
            var order = new List<int>(s.xenoKeys.Count);
            float all = 0f;
            for (int i = 0; i < s.xenoKeys.Count; i++)
                if (Resolve(s.xenoKeys[i]) != null)
                {
                    order.Add(i);
                    all += s.xenoShares[i];
                }
            order.Sort((a, b) => s.xenoShares[b].CompareTo(s.xenoShares[a]));
            var rows = new List<string>(order.Count);
            var index = new List<int>(order.Count);
            var inspect = new StringBuilder();
            var tip = new StringBuilder();
            float shown = 0f;
            int inspectCount = 0;
            foreach (int i in order)
            {
                XenotypeDef def = Resolve(s.xenoKeys[i]);
                string row = LabelOf(def) + " " + s.xenoShares[i].ToStringPercent();
                if (tip.Length > 0) tip.Append('\n');
                tip.Append(LabelOf(def)).Append(' ').Append(s.xenoShares[i].ToStringPercent("0.###"));
                if (rows.Count > 0 && s.xenoShares[i] < minShare) continue;
                rows.Add(row);
                index.Add(i);
                shown += s.xenoShares[i];
                if (inspectCount < ShownRows)
                {
                    if (inspect.Length > 0) inspect.Append(", ");
                    inspect.Append(row);
                    inspectCount++;
                }
            }
            float rest = all - shown;
            if (rest >= OthersRowShare)
            {
                rows.Add("LW_Tab_PeoplesOthers".Translate(rest.ToStringPercent()).Resolve());
                index.Add(-1);
            }
            var text = new TownText { sig = sig, rows = rows.ToArray(), index = index.ToArray(), tip = tip.ToString(), inspect = "LW_Inspect_People".Translate(inspect.ToString()).Resolve() };
            townTexts[s.parent.ID] = text;
            return text;
        }

        /// <summary>The town's peoples as a line ("People: Baseliner 82%, Hussar 5%"); null when inert or the town has no mix.</summary>
        public static string InspectLine(CompSettlementLife s) => TextsOf(s)?.inspect;

        /// <summary>The rows the settlement tab lists, the mix entry each row is (−1: "others"), and the tooltip of its bar; null when inert or no mix.</summary>
        public static string[] TabRows(CompSettlementLife s, out int[] index, out string tip)
        {
            TownText text = TextsOf(s);
            index = text?.index;
            tip = text?.tip;
            return text?.rows;
        }

        /// <summary>The faction's peoples for the Factions page (its top four of at least <c>xenoMinShare</c>); null when inert or it has none.</summary>
        public static string FactionLine(FactionState fs)
        {
            if (!Dlc.Xenotypes || fs == null || fs.faction == null) return null;
            EnsureAggregate(fs);
            if (fs.xenoKeys == null || fs.xenoKeys.Count == 0) return null;
            int sig = Signature(fs.xenoKeys, fs.xenoShares, fs.factionId);
            if (factionLines.TryGetValue(fs.factionId, out var cached) && cached.sig == sig) return cached.line;
            var order = new List<int>(fs.xenoKeys.Count);
            for (int i = 0; i < fs.xenoKeys.Count; i++) order.Add(i);
            order.Sort((a, b) => fs.xenoShares[b].CompareTo(fs.xenoShares[a]));
            var line = new StringBuilder();
            int shown = 0;
            foreach (int i in order)
            {
                if (shown >= ShownRows || (shown > 0 && fs.xenoShares[i] < Tuning.T.xenoMinShare)) break;
                XenotypeDef def = Resolve(fs.xenoKeys[i]);
                if (def == null) continue;
                if (line.Length > 0) line.Append(", ");
                line.Append(LabelOf(def)).Append(' ').Append(fs.xenoShares[i].ToStringPercent());
                shown++;
            }
            string text = shown == 0 ? null : "LW_Faction_Peoples".Translate(line.ToString()).Resolve();
            factionLines[fs.factionId] = (sig, text);
            return text;
        }

        // ---- Test and log support ----

        /// <summary>Milliseconds spent since the last call in deliveries, captures and foundings (what the daily step's own timing does not cover).</summary>
        internal static double TakeEffectMs()
        {
            double ms = effectTicks * 1000.0 / Stopwatch.Frequency;
            effectTicks = 0;
            return ms;
        }

        /// <summary>The active towns' peoples numbers (history logs): those with a mix, with a second people of at least 5 %, with a people the owner's seed lacks at 5 % or more, and the single-xenotype towns by purity.</summary>
        internal struct PeopleCounts
        {
            public int towns, withMix, mixed5, foreign5, singleTowns, singlePure;
            public float foreignMax, meanEntries;
        }

        /// <summary>May compute faction seeds (arithmetic, inside a pushed random state); never call it inside a generation.</summary>
        internal static PeopleCounts Counts(LivingWorldComponent comp)
        {
            var c = new PeopleCounts();
            if (!Dlc.Xenotypes) return c;
            int entries = 0;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                c.towns++;
                if (!ValidMix(s.xenoKeys, s.xenoShares)) continue;
                c.withMix++;
                bool hasSeed;
                List<string> seedKeys;
                try
                {
                    hasSeed = FactionSeed(s.Settlement.Faction, out seedKeys, out _);
                }
                catch (Exception)
                {
                    // A foreign XenotypesAvailableFor patch threw (the step logs it): this town counts without a seed, so the history line and the metrics go on.
                    hasSeed = false;
                    seedKeys = null;
                }
                int atFive = 0;
                bool foreign5 = false;
                for (int i = 0; i < s.xenoKeys.Count; i++)
                {
                    if (Resolve(s.xenoKeys[i]) == null) continue;
                    entries++;
                    float share = s.xenoShares[i];
                    if (share >= 0.05f) atFive++;
                    if (hasSeed && TownMix.IndexOf(seedKeys, s.xenoKeys[i]) < 0)
                    {
                        if (share >= 0.05f) foreign5 = true;
                        c.foreignMax = Mathf.Max(c.foreignMax, share);
                    }
                }
                if (atFive >= 2) c.mixed5++;
                if (foreign5) c.foreign5++;
                if (hasSeed && seedKeys.Count == 1)
                {
                    c.singleTowns++;
                    if (TownMix.Get(s.xenoKeys, s.xenoShares, seedKeys[0]) >= 0.999f) c.singlePure++;
                }
            }
            c.meanEntries = c.withMix == 0 ? 0f : (float)entries / c.withMix;
            return c;
        }

        /// <summary>A stable hash of every town's mix (the same on every run and after a save and load; no string.GetHashCode).</summary>
        internal static int StateHash(LivingWorldComponent comp)
        {
            int total = 0;
            foreach (Settlement st in Find.WorldObjects.Settlements)
            {
                CompSettlementLife s = st.GetComponent<CompSettlementLife>();
                if (s == null || s.xenoKeys == null || s.xenoShares == null) continue;
                int h = Mix(0, st.ID);
                for (int i = 0; i < s.xenoKeys.Count && i < s.xenoShares.Count; i++) h = Mix(Mix(h, GenText.StableStringHash(s.xenoKeys[i] ?? "")), BitConverter.SingleToInt32Bits(s.xenoShares[i]));
                unchecked { total += h; }
            }
            return total;
        }
    }
}
