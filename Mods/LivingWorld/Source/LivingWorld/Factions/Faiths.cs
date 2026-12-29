using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The faith map (Ideology only): each simulated town keeps a mix of ideoligions; the owner's faith pulls it, neighbours
    /// and trade carry others in, a conqueror takes a part. Nothing runs unless Dlc.Faiths: no vanilla ideo is touched, no RNG drawn.
    /// </summary>
    public static class Faiths
    {
        // Spec constants of the zeal, spread and intolerance factors (the tuning def has the numbers that need balancing).
        private const float ProselytizerZeal = 1.5f, ZealousTraitZeal = 1.3f, ProselytizerSpread = 1.6f;
        private const float DriftSameFaith = 0.2f, DriftDifferentFaith = -0.1f, DriftCoreligionists = 0.1f, DriftMin = -0.45f, DriftMax = 0.2f;
        private const float CoreligionistShare = 0.2f, TradeSellerMinShare = 0.4f, TradeBuyerMaxShare = 0.95f, NeighbourMinShare = 0.5f, MajorityShare = 0.5f;
        private const int CacheDays = 10;
        /// <summary>A foreign faith that was announced as a town's majority is forgotten (and may be announced again) once its share is below this.</summary>
        private const float MajorityForgetShare = 0.4f;

        // Diversity precepts, from Abhorrent to Exalted: what each means for how much its faith resists others and pushes its own.
        private static readonly string[] DiversityNames =
        {
            "IdeoDiversity_Abhorrent", "IdeoDiversity_Horrible", "IdeoDiversity_Disapproved", "IdeoDiversity_Standard", "IdeoDiversity_Approved", "IdeoDiversity_Respected", "IdeoDiversity_Exalted",
        };
        private static readonly float[] DiversityIntolerance = { 2f, 1.5f, 1.2f, 1f, 0.9f, 0.8f, 0.7f };
        private static readonly float[] DiversityZeal = { 1.5f, 1.25f, 1.1f, 1f, 1f, 1f, 1f };

        // Per world, rebuilt from the ideo manager once per simulated day.
        private static readonly Dictionary<string, Ideo> resolved = new Dictionary<string, Ideo>();
        private static readonly Dictionary<int, Ideo> byId = new Dictionary<int, Ideo>();
        private static readonly Dictionary<int, string> keyById = new Dictionary<int, string>();
        private static World resolveWorld;
        private static int resolveDay = int.MinValue, cacheClearDay = int.MinValue;
        private static AccessTools.FieldRef<IdeoManager, List<Ideo>> toRemoveRef;
        private static bool toRemoveTried;

        // Per session: DLC defs looked up by name (a missing one counts as absent), and caches cleared every few days (fluid ideos can change).
        private static bool defsLooked;
        private static MemeDef proselytizer;
        private static FactionTraitDef zealous;
        private static readonly PreceptDef[] diversity = new PreceptDef[DiversityNames.Length];
        private static readonly List<GoodwillSituationDef> memeSituations = new List<GoodwillSituationDef>();
        private static readonly Dictionary<int, int> diversityLevel = new Dictionary<int, int>();
        private static readonly Dictionary<long, int> memeOffsets = new Dictionary<long, int>();
        private static readonly Dictionary<(FactionDef def, int ideoId), bool> fits = new Dictionary<(FactionDef, int), bool>();

        // The mean of the raw different-faith drift over the world's pairs (re-centring), taken once per simulated day.
        private static readonly List<FactionState> driftStates = new List<FactionState>();
        private static World meanWorld;
        private static int meanDay = int.MinValue, meanPairs;
        private static float meanRaw;

        private static readonly List<CompSettlementLife> near = new List<CompSettlementLife>();
        private static readonly List<string> gainKeys = new List<string>();
        private static readonly List<float> gainValues = new List<float>();
        internal static readonly Func<string, bool> IsResolved = key => Resolve(key) != null;

        // Towns that changed hands (battle, liberation, rising) with the faith they held then: a foreign faith that is still the same one is inherited, not spread (history logs).
        private static readonly HashSet<(int townId, string key)> heritage = new HashSet<(int, string)>();
        private static readonly List<string> heritageTmp = new List<string>();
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
        // Time spent in what the daily step does not cover (the unrest term, the pair drift, deliveries), taken by the next daily step.
        private static long effectTicks;

        /// <summary>Per-step gains of a foreign faith in a town, by size (history logs, for calibration): upper edges of the buckets, the last one open.</summary>
        internal static readonly float[] GainEdges = { 0f, 0.002f, 0.005f, 0.01f, 0.02f, 0.03f };
        /// <summary>Town steps by the size of the gain from neighbouring towns (all together, after the cap) and from trade since the town's last step.</summary>
        internal static readonly int[] StatGainDiffuse = new int[GainEdges.Length + 1], StatGainTrade = new int[GainEdges.Length + 1];

        /// <summary>Town steps taken, by the last daily step; towns whose faith majority was chronicled; uprisings (liberations and risings) by whether faith could be behind them (history logs).</summary>
        public static int StatTownSteps, StatTookRoot, StatUprisingsOccupiedForeign, StatUprisingsOther;
        /// <summary>Test switch: the next <see cref="DailyStep"/> takes a town step for every town (not only the ones due today).</summary>
        internal static bool TestStepAll;

        /// <summary>A new world: nothing from the previous one may leak through statics.</summary>
        public static void ResetStatics()
        {
            resolved.Clear();
            byId.Clear();
            keyById.Clear();
            resolveWorld = null;
            resolveDay = cacheClearDay = int.MinValue;
            driftStates.Clear();
            meanWorld = null;
            meanDay = int.MinValue;
            meanPairs = 0;
            meanRaw = 0f;
            defsLooked = false;
            proselytizer = null;
            zealous = null;
            memeSituations.Clear();
            ClearCaches();
            near.Clear();
            heritage.Clear();
            townTexts.Clear();
            factionLines.Clear();
            effectTicks = 0;
            Array.Clear(StatGainDiffuse, 0, StatGainDiffuse.Length);
            Array.Clear(StatGainTrade, 0, StatGainTrade.Length);
            StatTownSteps = StatTookRoot = StatUprisingsOccupiedForeign = StatUprisingsOther = 0;
            TestStepAll = false;
            TownMixScope.ResetStatics();
            Patch_PawnGenerator_TownFaith.Applied = 0;
        }

        /// <summary>The past holds faiths and none of them exists any more: the classic mode was chosen on the ideoligion page and left again,
        /// and the game made new ideoligions for every faction.</summary>
        internal static bool AllGone(LivingWorldComponent comp)
        {
            resolveDay = int.MinValue; // the day's table still has the deleted ones
            bool any = false;
            foreach (Settlement town in Find.WorldObjects.Settlements)
                if (Lives(town.GetComponent<CompSettlementLife>()?.faithKeys, ref any)) return false;
            foreach (FactionState fs in comp.factionStates)
                if (Lives(fs.faithKeys, ref any)) return false;
            return any;
        }

        private static bool Lives(List<string> keys, ref bool any)
        {
            if (keys == null) return false;
            any |= keys.Count > 0;
            return keys.Exists(key => IsResolved(key));
        }

        /// <summary>The player chose the classic mode after a history had run on the site page: the game gave every faction one
        /// ideoligion and deleted the others (<see cref="AllGone"/>: also when the mode was left again), so the towns' mixes, the factions'
        /// marks and the tales of those faiths go, as if the faith part had never run.</summary>
        internal static void ForgetHistory(LivingWorldComponent comp)
        {
            foreach (Settlement town in Find.WorldObjects.Settlements)
            {
                CompSettlementLife s = town.GetComponent<CompSettlementLife>();
                if (s == null) continue;
                s.faithKeys = null;
                s.faithShares = null;
                s.faithMajority = null;
                s.faithTradeUsed = 0f;
            }
            foreach (FactionState fs in comp.factionStates)
            {
                fs.faithKeys = null;
                fs.faithShares = null;
                fs.addedMinors.Clear();
                fs.minorDropStreak.Clear();
                fs.colonyHeldMinors.Clear();
            }
            var tales = new List<int>();
            foreach (ChronicleEntry e in comp.chronicle.entries)
                if (e.def == LWChronicleDefOf.LW_FaithTookRoot || e.def == LWChronicleDefOf.LW_FaithTolerated) tales.Add(e.id);
            comp.chronicle.RemoveEntries(tales);
            ResetStatics(); // the caches hold deleted ideoligions
        }

        private static void ClearCaches()
        {
            diversityLevel.Clear();
            memeOffsets.Clear();
            fits.Clear();
        }

        private static int Day() => FloorDiv(SimClock.Now, GenDate.TicksPerDay);

        private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        private static int Mod(int a, int b) => ((a % b) + b) % b;

        // ---- Ideos by key ----

        /// <summary>
        /// Rebuilds the key tables when the day (or the world) changed, and clears the derived caches every few days. The
        /// tables are a day's snapshot: a step that writes to a vanilla ideo list must re-check the live lists itself.
        /// </summary>
        private static void EnsureFresh()
        {
            World world = Current.Game?.World;
            int day = Day();
            if (ReferenceEquals(resolveWorld, world) && resolveDay == day) return;
            resolveWorld = world;
            resolveDay = day;
            if (cacheClearDay == int.MinValue || day - cacheClearDay >= CacheDays || day < cacheClearDay)
            {
                ClearCaches();
                cacheClearDay = day;
            }
            resolved.Clear();
            byId.Clear();
            keyById.Clear();
            IdeoManager manager = world?.ideoManager;
            if (manager == null) return;
            List<Ideo> queued = QueuedForRemoval(manager);
            foreach (Ideo ideo in manager.IdeosListForReading)
            {
                if (ideo == null || (queued != null && queued.Contains(ideo))) continue;
                string key = ideo.GetUniqueLoadID();
                resolved[key] = ideo;
                byId[ideo.id] = ideo;
                keyById[ideo.id] = key;
            }
        }

        /// <summary>The ideos the manager is about to remove (private list): a faith held only by one of them must not be added or counted.</summary>
        private static List<Ideo> QueuedForRemoval(IdeoManager manager)
        {
            if (!toRemoveTried)
            {
                toRemoveTried = true;
                try
                {
                    toRemoveRef = AccessTools.FieldRefAccess<IdeoManager, List<Ideo>>("toRemove");
                }
                catch (Exception e)
                {
                    LWLog.Warning($"faiths: the ideo manager's removal queue was not found ({e.GetBaseException().Message}); queued ideos are not skipped");
                }
            }
            return toRemoveRef == null ? null : toRemoveRef(manager);
        }

        /// <summary>
        /// A faction is about to hold the ideo: false when the manager no longer has it, otherwise true after taking it off
        /// the removal queue (vanilla's check would refuse it now, and its next tick would remove it from under the holder).
        /// </summary>
        internal static bool Claim(Ideo ideo)
        {
            IdeoManager manager = Current.Game?.World?.ideoManager;
            if (ideo == null || manager == null || !manager.IdeosListForReading.Contains(ideo)) return false;
            QueuedForRemoval(manager)?.Remove(ideo);
            return true;
        }

        /// <summary>The ideo a key names, null when it no longer exists or is queued for removal.</summary>
        public static Ideo Resolve(string key)
        {
            if (key == null) return null;
            EnsureFresh();
            return resolved.TryGetValue(key, out Ideo ideo) ? ideo : null;
        }

        /// <summary>The colony holds the faith (as its primary or one of its minors): vanilla's goodwill situations read it, so an NPC faction never takes it up.</summary>
        public static bool PlayerHolds(Ideo ideo) => ideo != null && !HistoryPeople.InDay /* the past does not know the colony */ && (Faction.OfPlayerSilentFail?.ideos is { } tracker && tracker.Has(ideo) || TestPlayerHolds?.Invoke(ideo) == true);

        /// <summary>Tests only: faiths the colony holds besides the ones it really does (no colonists needed). Null in play, and restored by the test that sets it.</summary>
        internal static Func<Ideo, bool> TestPlayerHolds;

        public static Ideo ResolveId(int id)
        {
            EnsureFresh();
            return byId.TryGetValue(id, out Ideo ideo) ? ideo : null;
        }

        /// <summary>The key a mix stores an ideo under (its load id).</summary>
        public static string KeyOf(Ideo ideo)
        {
            if (ideo == null) return null;
            EnsureFresh();
            return keyById.TryGetValue(ideo.id, out string key) ? key : ideo.GetUniqueLoadID();
        }

        /// <summary>What the key is called for the player: the faith's name, or "a forgotten faith".</summary>
        public static string LabelOf(string key) => Resolve(key)?.name ?? "LW_Faith_Forgotten".Translate().Resolve();

        private static Ideo PrimaryOf(Faction f) => f?.ideos?.PrimaryIdeo;

        /// <summary>The owner's primary ideoligion (null: it has none, so the town has no mix).</summary>
        public static Ideo OwnerFaith(CompSettlementLife s) => PrimaryOf(s.Settlement.Faction);

        // ---- Defs and the factors (zeal, spread, intolerance) ----

        private static void LookupDefs()
        {
            if (defsLooked) return;
            defsLooked = true;
            proselytizer = DefDatabase<MemeDef>.GetNamedSilentFail("Proselytizer");
            zealous = DefDatabase<FactionTraitDef>.GetNamedSilentFail("LW_Zealous");
            for (int i = 0; i < DiversityNames.Length; i++) diversity[i] = DefDatabase<PreceptDef>.GetNamedSilentFail(DiversityNames[i]);
            memeSituations.Clear();
            foreach (GoodwillSituationDef d in DefDatabase<GoodwillSituationDef>.AllDefsListForReading)
                if (d.meme != null && d.workerClass != null && typeof(GoodwillSituationWorker_MemeCompatibility).IsAssignableFrom(d.workerClass)) memeSituations.Add(d);
        }

        /// <summary>The diversity precept's place from Abhorrent (0) to Exalted (6); Standard (3) when it has none (or the defs are missing).</summary>
        private static int DiversityLevel(Ideo ideo)
        {
            if (ideo == null) return 3;
            LookupDefs();
            if (diversityLevel.TryGetValue(ideo.id, out int level)) return level;
            level = 3;
            for (int i = 0; i < diversity.Length; i++)
                if (diversity[i] != null && ideo.HasPrecept(diversity[i]))
                {
                    level = i;
                    break;
                }
            diversityLevel[ideo.id] = level;
            return level;
        }

        /// <summary>How much the faith resists others (Abhorrent 2 … Exalted 0.7; no diversity precept: 1).</summary>
        public static float Intolerance(Ideo ideo) => DiversityIntolerance[DiversityLevel(ideo)];

        /// <summary>How hard a faith's holders press it on others: the faith's own zeal in a ruler's hands (Proselytizer, a zealous people, a diversity precept that wants uniformity).</summary>
        public static float Zeal(Faction f)
        {
            Ideo p = PrimaryOf(f);
            if (p == null) return 1f;
            LookupDefs();
            float zeal = DiversityZeal[DiversityLevel(p)];
            if (proselytizer != null && p.HasMeme(proselytizer)) zeal *= ProselytizerZeal;
            if (zealous != null && LivingWorldComponent.Instance?.ExistingStateFor(f) is FactionState fs && fs.traits.Contains(zealous)) zeal *= ZealousTraitZeal;
            return zeal;
        }

        /// <summary>How readily a faith is carried to other places (Proselytizer 1.6, else 1).</summary>
        public static float Spread(Ideo ideo)
        {
            if (ideo == null) return 1f;
            LookupDefs();
            return proselytizer != null && ideo.HasMeme(proselytizer) ? ProselytizerSpread : 1f;
        }

        // ---- Mixes ----

        /// <summary>The town's largest faith that still exists (an unresolved key is skipped).</summary>
        public static bool Dominant(CompSettlementLife s, out Ideo ideo, out float share)
        {
            ideo = null;
            share = 0f;
            List<string> keys = s?.faithKeys;
            List<float> shares = s?.faithShares;
            if (keys == null || shares == null) return false;
            for (int i = 0; i < keys.Count && i < shares.Count; i++)
            {
                if (ideo != null && shares[i] <= share) continue;
                Ideo candidate = Resolve(keys[i]);
                if (candidate == null) continue;
                ideo = candidate;
                share = shares[i];
            }
            return ideo != null;
        }

        /// <summary>The town has a mix and at least one of its faiths exists.</summary>
        public static bool HasMix(CompSettlementLife s) => Dominant(s, out _, out _);

        /// <summary>A mix of the owner's faith alone, when the town has none (or none of its faiths exist any more). False: the owner has no faith, so there is no mix.</summary>
        public static bool EnsureMix(CompSettlementLife s)
        {
            Ideo p = OwnerFaith(s);
            if (p == null) return false;
            if (!HasMix(s) || s.faithKeys.Count != s.faithShares.Count)
            {
                s.faithKeys = new List<string>(4) { KeyOf(p) };
                s.faithShares = new List<float>(4) { 1f };
                s.faithMajority = null;
            }
            return true;
        }

        // ---- The daily step ----

        /// <summary>
        /// Staggered by the day: a fraction (1 / faithStepDays) of the towns, then of the factions, steps each day. A town
        /// whose step throws skips it and is logged once per day.
        /// </summary>
        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!Dlc.Faiths) return;
            EnsureFresh();
            int step = Math.Max(1, Tuning.T.faithStepDays), day = Day();
            string failure = null;
            StatTownSteps = 0;
            for (int i = 0; i < comp.activeSettlements.Count; i++)
            {
                CompSettlementLife s = comp.activeSettlements[i];
                if (!TestStepAll && Mod(day + s.parent.ID, step) != 0) continue;
                try
                {
                    TownStep(comp, s, pace);
                    StatTownSteps++;
                }
                catch (Exception e)
                {
                    failure ??= $"{s.Settlement?.Label}: {e}";
                }
            }
            for (int i = 0; i < comp.factionStates.Count; i++)
            {
                FactionState fs = comp.factionStates[i];
                if (fs.faction == null || fs.faction.defeated || fs.settlements.Count == 0) continue;
                if (!TestStepAll && Mod(day + fs.factionId, step) != 0) continue;
                try
                {
                    RecomputeAggregate(fs);
                    MinorStep(fs);
                }
                catch (Exception e)
                {
                    failure ??= $"faction {fs.Name}: {e}";
                }
            }
            if (failure != null) LWLog.Error("faith step failed for " + failure);
        }

        /// <summary>Tests: one town's step now, whatever the day (the gate is the caller's business).</summary>
        internal static void TestTownStep(LivingWorldComponent comp, CompSettlementLife s, float pace) => TownStep(comp, s, pace);

        private static void TownStep(LivingWorldComponent comp, CompSettlementLife s, float pace)
        {
            LivingWorldTuningDef t = Tuning.T;
            Faction owner = s.Settlement.Faction;
            Ideo p = PrimaryOf(owner);
            if (p == null || !EnsureMix(s)) return;
            string pKey = KeyOf(p);
            // 1. The state faith pulls the town.
            TownMix.Add(ref s.faithKeys, ref s.faithShares, pKey, t.faithOwnerPull * Zeal(owner) * (1f - TownMix.Get(s.faithKeys, s.faithShares, pKey)) * pace);
            // 2. Neighbours whose majority faith is another than this town's.
            Dominant(s, out Ideo own, out _);
            comp.spatial.Near(s.Settlement.Tile, t.faithDiffuseRange, near);
            gainKeys.Clear();
            gainValues.Clear();
            float total = 0f, intolerance = Intolerance(p);
            foreach (CompSettlementLife n in near)
            {
                if (n == s || !n.Active || !Dominant(n, out Ideo d, out float share) || share < NeighbourMinShare || d == own || d.hidden) continue;
                float gain = t.faithDiffuse * share * Spread(d) * n.population / Mathf.Max(1f, n.population + s.population) * pace;
                if (d != p) gain /= intolerance;
                gainKeys.Add(KeyOf(d));
                gainValues.Add(gain);
                total += gain;
            }
            float cap = t.faithDiffuseCap * pace, scale = total > cap && total > 0f ? cap / total : 1f;
            for (int i = 0; i < gainKeys.Count; i++) TownMix.Add(ref s.faithKeys, ref s.faithShares, gainKeys[i], gainValues[i] * scale);
            StatGainDiffuse[GainBucket(total * scale)]++;
            StatGainTrade[GainBucket(s.faithTradeUsed)]++;
            // 3. Faiths that no longer exist and dust go; the town keeps its few largest. The floor is far below what is shown (faithMinShare): a faith
            // that gains a little every step must be able to build up against the owner's pull, so it is not erased while it is small.
            TownMix.Normalize(s.faithKeys, s.faithShares, t.faithDropShare, t.faithMaxPerTown, IsResolved, FaithSpread.Carried(comp, s));
            if (s.faithKeys.Count == 0) EnsureMix(s);
            s.faithTradeUsed = 0f;
            // 4. A foreign faith that became the town's majority is chronicled once. A majority that was there already (a conquered town's old faith, a
            // risen town's, settlers') was acknowledged by the event that made it and is not news; the owner's faith winning it back lets it be told again.
            if (!Dominant(s, out Ideo major, out float majorShare)) return;
            if (major != p && majorShare >= MajorityShare)
            {
                string key = KeyOf(major);
                if (key == s.faithMajority) return;
                s.faithMajority = key;
                StatTookRoot++;
                ChronicleEventDef def = LWChronicleDefOf.LW_FaithTookRoot;
                comp.chronicle.Record(def, def.text.Formatted(major.name.Named("FAITH"), s.Settlement.Label.Named("SETTLEMENT"), owner.Name.Named("FACTION")).Resolve(), owner, wo: s.Settlement);
            }
            else if (major == p && majorShare >= MajorityShare) s.faithMajority = null;
            else if (s.faithMajority != null && TownMix.Get(s.faithKeys, s.faithShares, s.faithMajority) < MajorityForgetShare) s.faithMajority = null;
        }

        private static int GainBucket(float gain)
        {
            int i = 0;
            if (!(gain > 0f)) return 0;
            while (i < GainEdges.Length && gain > GainEdges[i]) i++;
            return i;
        }

        /// <summary>The faith that is already the town's majority against its owner counts as announced (null when none is).</summary>
        private static void Acknowledge(CompSettlementLife s)
        {
            Ideo p = OwnerFaith(s);
            s.faithMajority = p != null && Dominant(s, out Ideo major, out float share) && major != p && share >= MajorityShare ? KeyOf(major) : null;
        }

        private static void RememberHeritage(CompSettlementLife s)
        {
            if (Dominant(s, out Ideo ideo, out _)) heritage.Add((s.parent.ID, KeyOf(ideo)));
        }

        // ---- Faction aggregates ----

        /// <summary>The faction's mix: its active towns' mixes weighted by population (faiths that no longer exist are left out).</summary>
        private static void RecomputeAggregate(FactionState fs)
        {
            fs.faithKeys ??= new List<string>(8);
            fs.faithShares ??= new List<float>(8);
            fs.faithKeys.Clear();
            fs.faithShares.Clear();
            float total = 0f;
            foreach (CompSettlementLife s in fs.settlements)
            {
                if (!s.Active || s.Settlement.Faction != fs.faction || s.faithKeys == null || s.faithShares == null) continue;
                for (int i = 0; i < s.faithKeys.Count && i < s.faithShares.Count; i++)
                {
                    if (Resolve(s.faithKeys[i]) == null) continue;
                    float w = s.population * s.faithShares[i];
                    int at = TownMix.IndexOf(fs.faithKeys, s.faithKeys[i]);
                    if (at < 0)
                    {
                        fs.faithKeys.Add(s.faithKeys[i]);
                        fs.faithShares.Add(w);
                    }
                    else fs.faithShares[at] += w;
                    total += w;
                }
            }
            if (total <= 0f)
            {
                fs.faithKeys.Clear();
                fs.faithShares.Clear();
                return;
            }
            for (int i = 0; i < fs.faithShares.Count; i++) fs.faithShares[i] /= total;
        }

        /// <summary>The faction's mix, worked out now if it never was (after a load, or before its first step).</summary>
        public static void EnsureAggregate(FactionState fs)
        {
            if (fs.faithKeys == null) RecomputeAggregate(fs);
        }

        // ---- Faith at the colony: minor faiths ----

        /// <summary>A faction whose primary faith is this intolerant (Horrible, Abhorrent) takes up no other faith.</summary>
        private const float MinorMaxIntolerance = 1.5f;

        /// <summary>The ideo is in the manager's list and not in its removal queue right now (the day's key tables can be a few ticks old, and the manager removes what is queued without looking again).</summary>
        private static bool IsLive(Ideo ideo)
        {
            IdeoManager manager = Current.Game?.World?.ideoManager;
            if (manager == null || !manager.IdeosListForReading.Contains(ideo)) return false;
            List<Ideo> queued = QueuedForRemoval(manager);
            return queued == null || !queued.Contains(ideo);
        }

        /// <summary>
        /// The faction's minor faiths (a sub-step of its faith step, after its mix was recomputed). A foreign faith that holds a share of the faction's people
        /// (<c>minorAdoptShare</c>, less for a tolerant primary faith) and fits the faction's kind becomes one of its minor faiths, at most <c>minorMax</c> added
        /// by us, none for a faction whose primary faith is Horrible or Abhorrent about other faiths. One that we added is let go again when it is below
        /// <c>minorDropShare</c> on two steps in a row, unless the colony holds it: that one stays marked (<c>colonyHeldMinors</c>), counts toward the maximum and
        /// is let go by the same rule only after the colony has let go of it. Minor faiths the game gave a faction are never touched. Vanilla then hands the minor to some of the
        /// faction's new pawns. Every key is resolved again at its use: ideos can be removed, queued for removal, reformed or taken by the colony meanwhile.
        /// </summary>
        internal static void MinorStep(FactionState fs)
        {
            if (!Dlc.Faiths) return;
            Faction f = fs.faction;
            FactionIdeosTracker tracker = f?.ideos;
            Ideo p = tracker?.PrimaryIdeo;
            // A faction without a mix (no town has stepped yet) says nothing about its people; one whose ideology is fixed by its kind takes no other.
            if (p == null || f.def.fixedIdeo || fs.faithKeys == null || fs.faithShares == null || fs.faithKeys.Count == 0) return;
            fs.addedMinors ??= new List<string>();
            fs.minorDropStreak ??= new List<string>();
            fs.colonyHeldMinors ??= new List<string>();
            LivingWorldTuningDef t = Tuning.T;
            List<Ideo> minors = tracker.IdeosMinorListForReading;
            // Let go: what we added and is gone from the minors (or became the primary faith) is forgotten; one the colony holds is kept and marked, however small;
            // the rest by its share. The mark goes with the colony's hold, and the drop rule starts again from then.
            for (int i = fs.addedMinors.Count - 1; i >= 0; i--)
            {
                string key = fs.addedMinors[i];
                Ideo ideo = Resolve(key);
                bool manage = ideo != null && ideo != p && minors.Contains(ideo);
                if (ideo != null && ideo == p) minors.Remove(ideo);
                if (manage && PlayerHolds(ideo))
                {
                    if (!fs.colonyHeldMinors.Contains(key)) fs.colonyHeldMinors.Add(key);
                    fs.minorDropStreak.Remove(key);
                    continue;
                }
                fs.colonyHeldMinors.Remove(key);
                if (manage)
                {
                    if (TownMix.Get(fs.faithKeys, fs.faithShares, key) >= t.minorDropShare)
                    {
                        fs.minorDropStreak.Remove(key);
                        continue;
                    }
                    if (!fs.minorDropStreak.Contains(key))
                    {
                        fs.minorDropStreak.Add(key);
                        continue;
                    }
                    minors.Remove(ideo);
                }
                fs.addedMinors.RemoveAt(i);
                fs.minorDropStreak.Remove(key);
            }
            for (int i = fs.minorDropStreak.Count - 1; i >= 0; i--)
                if (!fs.addedMinors.Contains(fs.minorDropStreak[i])) fs.minorDropStreak.RemoveAt(i);
            for (int i = fs.colonyHeldMinors.Count - 1; i >= 0; i--)
                if (!fs.addedMinors.Contains(fs.colonyHeldMinors[i])) fs.colonyHeldMinors.RemoveAt(i);
            // Take up: the foreign faith with the most people first, while there is room.
            float intolerance = Intolerance(p);
            if (intolerance >= MinorMaxIntolerance) return;
            float threshold = t.minorAdoptShare * Mathf.Min(1f, intolerance);
            string pKey = KeyOf(p);
            while (fs.addedMinors.Count < t.minorMax)
            {
                string bestKey = null;
                Ideo best = null;
                float bestShare = 0f;
                for (int i = 0; i < fs.faithKeys.Count && i < fs.faithShares.Count; i++)
                {
                    float share = fs.faithShares[i];
                    if (share < threshold || share <= bestShare || fs.faithKeys[i] == pKey) continue;
                    Ideo ideo = Resolve(fs.faithKeys[i]);
                    if (ideo == null || ideo.hidden || tracker.Has(ideo) || PlayerHolds(ideo) || !FaithFits(f.def, ideo) || !IsLive(ideo)) continue;
                    (bestKey, best, bestShare) = (fs.faithKeys[i], ideo, share);
                }
                if (best == null) break;
                minors.Add(best);
                fs.addedMinors.Add(bestKey);
                fs.minorDropStreak.Remove(bestKey);
                ChronicleEventDef def = LWChronicleDefOf.LW_FaithTolerated;
                LivingWorldComponent.Instance?.chronicle.Record(def, def.text.Formatted(best.name.Named("FAITH"), f.Name.Named("FACTION")).Resolve(), f);
            }
        }

        // ---- Events ----

        /// <summary>
        /// Goods were delivered (<see cref="Trade.Deliver"/>): the seller town's majority faith (when at least 40 %) reaches the buyer in proportion to the size of
        /// the delivery, at most <c>faithTradeCap</c> between two steps of the buyer. Goods from nowhere (the colony's aid) carry no faith.
        /// </summary>
        public static void Notify_Delivery(Settlement seller, CompSettlementLife buyer, float amount)
        {
            if (!Dlc.Faiths || seller == null || buyer == null || amount <= 0f || !buyer.Active) return;
            long t0 = Stopwatch.GetTimestamp();
            DeliverFaith(seller, buyer, amount);
            effectTicks += Stopwatch.GetTimestamp() - t0;
        }

        /// <summary>
        /// Pilgrims walked from one town to another (<see cref="NpcVisits"/>): the visiting town's majority faith reaches the host the way a small delivery's does, under the
        /// same <c>faithTradeCap</c> (the cap is shared with trade: a town takes in at most that much between two faith steps, from either).
        /// </summary>
        public static void Notify_Pilgrims(Settlement from, CompSettlementLife to, float people)
        {
            if (!Dlc.Faiths || from == null || to == null || people <= 0f || !to.Active) return;
            long t0 = Stopwatch.GetTimestamp();
            DeliverFaith(from, to, people);
            effectTicks += Stopwatch.GetTimestamp() - t0;
        }

        private static void DeliverFaith(Settlement seller, CompSettlementLife buyer, float amount)
        {
            CompSettlementLife from = seller.GetComponent<CompSettlementLife>();
            if (from == null || from == buyer || !Dominant(from, out Ideo d, out float sellerShare) || sellerShare < TradeSellerMinShare || d.hidden) return;
            if (!EnsureMix(buyer)) return;
            string key = KeyOf(d);
            if (TownMix.Get(buyer.faithKeys, buyer.faithShares, key) >= TradeBuyerMaxShare) return;
            LivingWorldTuningDef t = Tuning.T;
            // The buyer's owner resists faiths other than its own: its own faith is not slowed by its intolerance.
            Ideo pb = OwnerFaith(buyer);
            float resistance = d != pb ? Intolerance(pb) : 1f;
            float gain = t.faithTrade * Mathf.Min(1f, amount / Mathf.Max(1f, buyer.population * 1.5f)) * sellerShare * Spread(d) / resistance;
            gain = Mathf.Min(gain, t.faithTradeCap - buyer.faithTradeUsed);
            if (gain <= 0f) return;
            buyer.faithTradeUsed += gain;
            TownMix.Add(ref buyer.faithKeys, ref buyer.faithShares, key, gain);
        }

        /// <summary>
        /// A town is about to be taken by force (<see cref="Battle.Resolve"/>, right before the capture): it gets its mix while the old owner is still the
        /// owner (a town with none would otherwise be seeded with the conqueror's faith alone), and the faith it holds now is noted as its heritage.
        /// </summary>
        public static void Notify_Capturing(CompSettlementLife s)
        {
            if (!Dlc.Faiths || s == null || !EnsureMix(s)) return;
            RememberHeritage(s);
        }

        /// <summary>
        /// A town was taken by force (<see cref="Battle.Resolve"/>, right after the capture): part of its people take the conqueror's faith, twice as many in
        /// a holy war. Whatever faith is the town's majority against its new owner afterwards was there before: it is not announced as having taken root.
        /// </summary>
        public static void Notify_Conquered(CompSettlementLife s, Faction conqueror, bool holyWar)
        {
            if (!Dlc.Faiths || s == null || conqueror == null) return;
            Ideo c = PrimaryOf(conqueror);
            if (c == null || !EnsureMix(s)) return;
            if (!c.hidden) TownMix.Add(ref s.faithKeys, ref s.faithShares, KeyOf(c), Tuning.T.faithConquest * Zeal(conqueror) * (holyWar ? 2f : 1f));
            Acknowledge(s);
        }

        /// <summary>
        /// A town changed hands without a battle (<see cref="Rebellion"/>: a liberation or a rising, right after the capture). Its people keep the mix they
        /// had; a majority against the new owner is the people's own faith, not news.
        /// </summary>
        public static void Notify_Rebelled(CompSettlementLife s)
        {
            if (!Dlc.Faiths || s == null || !EnsureMix(s)) return;
            Acknowledge(s);
        }

        /// <summary>Settlers carry their home town's faiths (and what the origin had inherited) to the town they found.</summary>
        public static void Notify_Founded(CompSettlementLife town, CompSettlementLife origin)
        {
            if (!Dlc.Faiths || town == null || origin == null || origin.faithKeys == null || origin.faithShares == null) return;
            TownMix.CopyFrom(ref town.faithKeys, ref town.faithShares, origin.faithKeys, origin.faithShares);
            Acknowledge(town);
            heritageTmp.Clear();
            foreach ((int id, string key) in heritage)
                if (id == origin.parent.ID) heritageTmp.Add(key);
            foreach (string key in heritageTmp) heritage.Add((town.parent.ID, key));
        }

        /// <summary>
        /// A liberation or a rising is about to happen in the town: it gets its mix while the old owner still is the owner and notes the faith it holds as
        /// its heritage; the history counts, in an occupied town whose owner's faith is not the majority, faith may be adding to the occupation's own unrest,
        /// every other uprising has nothing to do with it.
        /// </summary>
        public static void Notify_Uprising(CompSettlementLife s)
        {
            if (!Dlc.Faiths || s == null) return;
            if (EnsureMix(s)) RememberHeritage(s);
            Ideo p = OwnerFaith(s);
            bool foreign = p != null && s.faithKeys != null && TownMix.Get(s.faithKeys, s.faithShares, KeyOf(p)) < MajorityShare;
            if (s.Occupied && foreign) StatUprisingsOccupiedForeign++;
            else StatUprisingsOther++;
        }

        // ---- Effects ----

        /// <summary>
        /// Unrest a town feels for being ruled by another faith than most of its people follow: 0 while the owner's faith holds half, up to <c>faithUnrest</c>
        /// times the owner's intolerance when it holds none, at most <c>faithUnrestMax</c>. 0 when inert.
        /// </summary>
        public static float UnrestTerm(CompSettlementLife s)
        {
            if (!Dlc.Faiths || s.faithKeys == null) return 0f;
            long t0 = Stopwatch.GetTimestamp();
            float term = UnrestTermOf(s);
            effectTicks += Stopwatch.GetTimestamp() - t0;
            return term;
        }

        private static float UnrestTermOf(CompSettlementLife s)
        {
            Ideo p = OwnerFaith(s);
            if (p == null) return 0f;
            LivingWorldTuningDef t = Tuning.T;
            float own = TownMix.Get(s.faithKeys, s.faithShares, KeyOf(p));
            Ideo ruler = s.Settlement.Faction.leader?.Ideo;
            if (ruler != null && ruler != p)
                own += TownMix.Get(s.faithKeys, s.faithShares, KeyOf(ruler));
            return Mathf.Min(t.faithUnrest * Mathf.Clamp01((0.5f - own) / 0.5f) * Intolerance(p), t.faithUnrestMax);
        }

        /// <summary>
        /// The faith part of two factions' daily drift (<see cref="Diplomacy.PairDay"/>): +0.2 for the same primary faith. Otherwise the raw term (−0.1 times
        /// the greater intolerance, plus the meme compatibility of the two faiths) is re-centred so that its mean over the world's different-faith pairs is
        /// the old fixed −0.1 (the pairs rank as the raw term does, the level does not wander with the world's diversity precepts and memes), plus 0.1 when
        /// one faith holds a fifth of the other faction's people; at most +0.2, at least −0.45. A world whose pairs all have the raw term of Standard
        /// diversity and no meme interactions gets −0.1, as the old fixed value was. 0 when either has no faith.
        /// </summary>
        public static float PairDrift(FactionState x, FactionState y)
        {
            long t0 = Stopwatch.GetTimestamp();
            float drift = PairDriftOf(x, y);
            effectTicks += Stopwatch.GetTimestamp() - t0;
            return drift;
        }

        /// <param name="makeAggregates">False for the history logs: a faction without an aggregate yet has no coreligionists, and none is made.</param>
        private static float PairDriftOf(FactionState x, FactionState y, bool makeAggregates = true)
        {
            Ideo pa = PrimaryOf(x.faction), pb = PrimaryOf(y.faction);
            if (pa == null || pb == null) return 0f;
            if (pa == pb) return DriftSameFaith;
            float raw = RawDrift(pa, pb);
            float drift = DriftDifferentFaith + (raw - MeanRawDrift(raw));
            if (makeAggregates)
            {
                EnsureAggregate(x);
                EnsureAggregate(y);
            }
            if (TownMix.Get(y.faithKeys, y.faithShares, KeyOf(pa)) >= CoreligionistShare || TownMix.Get(x.faithKeys, x.faithShares, KeyOf(pb)) >= CoreligionistShare)
                drift += DriftCoreligionists;
            return Mathf.Clamp(drift, DriftMin, DriftMax);
        }

        /// <summary>The different-faith drift before the re-centring: −0.1 times the greater intolerance plus the meme compatibility.</summary>
        private static float RawDrift(Ideo pa, Ideo pb) =>
            DriftDifferentFaith * Mathf.Max(Intolerance(pa), Intolerance(pb)) + Tuning.T.faithMemeScale * MemeOffset(pa, pb);

        /// <summary>The factions whose pairs drift (<see cref="Diplomacy.PairDay"/>) and that have a primary faith, in the component's order.</summary>
        private static void CollectDriftStates(LivingWorldComponent comp, List<FactionState> into)
        {
            into.Clear();
            if (comp == null) return;
            foreach (FactionState fs in comp.factionStates)
                if (fs.faction != null && FactionState.IsSimulated(fs.faction) && Diplomacy.Diplomatic(fs.faction) && !fs.faction.defeated && fs.settlements.Count > 0 && PrimaryOf(fs.faction) != null)
                    into.Add(fs);
        }

        /// <summary>The sum of the raw drift over every unordered pair of the factions with two different primary faiths (in list order: the same float sum on every run), and the number of pairs.</summary>
        private static double RawSum(List<FactionState> states, out int pairs)
        {
            double sum = 0;
            pairs = 0;
            for (int i = 0; i < states.Count; i++)
            {
                Ideo pa = PrimaryOf(states[i].faction);
                for (int j = i + 1; j < states.Count; j++)
                {
                    Ideo pb = PrimaryOf(states[j].faction);
                    if (pa == pb) continue;
                    sum += RawDrift(pa, pb);
                    pairs++;
                }
            }
            return sum;
        }

        /// <summary>
        /// The mean raw drift over the world's different-faith pairs, worked out once per simulated day (again when the world or the day changes, so also right
        /// after a load); <paramref name="whenNone"/> when there are no such pairs (the pair then drifts −0.1).
        /// </summary>
        private static float MeanRawDrift(float whenNone)
        {
            World world = Current.Game?.World;
            int day = Day();
            if (!ReferenceEquals(meanWorld, world) || meanDay != day)
            {
                meanWorld = world;
                meanDay = day;
                CollectDriftStates(LivingWorldComponent.Instance, driftStates);
                double sum = RawSum(driftStates, out meanPairs);
                meanRaw = meanPairs == 0 ? 0f : (float)(sum / meanPairs);
                driftStates.Clear();
            }
            return meanPairs == 0 ? whenNone : meanRaw;
        }

        /// <summary>
        /// History logs: the number of different-faith pairs, the mean raw drift the diplomacy applies (the cached one, as the final drift uses it) and the mean of the
        /// final drift (after the coreligionists and the clamp) over the pairs now; 0 / 0 when there are none. Reads only: it makes no aggregate.
        /// </summary>
        internal static void DriftStats(LivingWorldComponent comp, out int pairs, out float rawMean, out float finalMean)
        {
            var states = new List<FactionState>();
            CollectDriftStates(comp, states);
            rawMean = finalMean = 0f;
            RawSum(states, out pairs);
            if (pairs == 0) return;
            rawMean = MeanRawDrift(0f);
            double final = 0;
            for (int i = 0; i < states.Count; i++)
                for (int j = i + 1; j < states.Count; j++)
                    if (PrimaryOf(states[i].faction) != PrimaryOf(states[j].faction)) final += PairDriftOf(states[i], states[j], makeAggregates: false);
            finalMean = (float)(final / pairs);
        }

        /// <summary>
        /// The natural goodwill vanilla's meme compatibility situations would give two faiths, summed over the situations that apply to the pair in either
        /// direction, each counted once (vanilla's own OR). The same-ideo situation has another worker and is not part of it. Cached per pair.
        /// </summary>
        public static int MemeOffset(Ideo a, Ideo b)
        {
            if (a == null || b == null) return 0;
            LookupDefs();
            long key = a.id < b.id ? ((long)a.id << 32) | (uint)b.id : ((long)b.id << 32) | (uint)a.id;
            if (memeOffsets.TryGetValue(key, out int cached)) return cached;
            int sum = 0;
            foreach (GoodwillSituationDef d in memeSituations)
                if (SituationApplies(d, a, b) || SituationApplies(d, b, a)) sum += d.naturalGoodwillOffset;
            memeOffsets[key] = sum;
            return sum;
        }

        private static bool SituationApplies(GoodwillSituationDef d, Ideo x, Ideo y) =>
            x.memes.Contains(d.meme) && (d.versusAll || (d.otherMeme != null && y.memes.Contains(d.otherMeme)));

        /// <summary>
        /// Whether a faction of the kind could hold the faith, by vanilla's rules without the culture rule (which would refuse nearly every foreign faith):
        /// the kind's required memes, every meme allowed for it, none of the kind's disallowed precepts (the kind's own list: there are no generation
        /// parameters here), every ritual usable at its tech level and every role's apparel compatible. Cached per kind and faith.
        /// </summary>
        public static bool FaithFits(FactionDef def, Ideo ideo)
        {
            if (def == null || ideo == null) return false;
            EnsureFresh();
            if (fits.TryGetValue((def, ideo.id), out bool cached)) return cached;
            bool ok = ComputeFits(def, ideo);
            fits[(def, ideo.id)] = ok;
            return ok;
        }

        private static bool ComputeFits(FactionDef def, Ideo ideo)
        {
            if (def.requiredMemes != null)
                foreach (MemeDef m in def.requiredMemes)
                    if (!ideo.memes.Contains(m)) return false;
            foreach (MemeDef m in ideo.memes)
                if (!IdeoUtility.IsMemeAllowedFor(m, def)) return false;
            foreach (Precept precept in ideo.PreceptsListForReading)
            {
                if (def.disallowedPrecepts != null && def.disallowedPrecepts.Contains(precept.def)) return false;
                if (precept is Precept_Ritual ritual && !RitualPatternDef.CanUseWithTechLevel(def.techLevel, ritual.minTechLevel, ritual.maxTechLevel)) return false;
                if (precept is Precept_Role role && !role.apparelRequirements.NullOrEmpty())
                    foreach (PreceptApparelRequirement req in role.apparelRequirements)
                        if (!req.Compatible(ideo, def)) return false;
            }
            return true;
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

        /// <summary>The faith texts of a town, worked out again only when its mix (or the day) changed; null when inert or the town has no mix.</summary>
        private static TownText TextsOf(CompSettlementLife s)
        {
            if (!Dlc.Faiths || s.faithKeys == null || s.faithShares == null || s.faithKeys.Count == 0) return null;
            int sig = Signature(s.faithKeys, s.faithShares, s.parent.ID);
            if (townTexts.TryGetValue(s.parent.ID, out TownText cached) && cached.sig == sig) return cached;
            LivingWorldTuningDef t = Tuning.T;
            int n = Math.Min(s.faithKeys.Count, s.faithShares.Count);
            var rows = new List<string>(n);
            var index = new List<int>(n);
            var inspect = new StringBuilder();
            for (int i = 0; i < n; i++)
            {
                if (i > 0 && s.faithShares[i] < t.faithMinShare) continue;
                string row = LabelOf(s.faithKeys[i]) + " " + s.faithShares[i].ToStringPercent();
                rows.Add(row);
                index.Add(i);
                if (inspect.Length > 0) inspect.Append(", ");
                inspect.Append(row);
            }
            var text = new TownText { sig = sig, rows = rows.ToArray(), index = index.ToArray(), inspect = "LW_Inspect_Faith".Translate(inspect.ToString()).Resolve() };
            text.tip = string.Join("\n", text.rows);
            townTexts[s.parent.ID] = text;
            return text;
        }

        /// <summary>The town's faiths as a line ("Faith: Name 62%, Other 30%"); null when inert or the town has no mix.</summary>
        public static string InspectLine(CompSettlementLife s) => TextsOf(s)?.inspect;

        /// <summary>The rows the settlement tab lists ("Name 62%", the faiths below the shown share left out), the mix entry each row is, and the tooltip of its bar; null when inert or no mix.</summary>
        public static string[] TabRows(CompSettlementLife s, out int[] index, out string tip)
        {
            TownText text = TextsOf(s);
            index = text?.index;
            tip = text?.tip;
            return text?.rows;
        }

        /// <summary>The faction's faith for the Factions page: its primary faith and how much of its people follow it, then the other faiths it holds; null when inert.</summary>
        public static string FactionLine(FactionState fs)
        {
            if (!Dlc.Faiths || fs.faction == null) return null;
            Ideo p = PrimaryOf(fs.faction);
            if (p == null) return null;
            EnsureAggregate(fs);
            List<Ideo> minors = fs.faction.ideos.IdeosMinorListForReading;
            int sig = Signature(fs.faithKeys, fs.faithShares, p.id);
            if (minors != null)
                foreach (Ideo m in minors) sig = Mix(sig, m?.id ?? -1);
            if (factionLines.TryGetValue(fs.factionId, out var cached) && cached.sig == sig) return cached.line;
            string line = "LW_Faction_Faith".Translate(p.name, TownMix.Get(fs.faithKeys, fs.faithShares, KeyOf(p)).ToStringPercent()).Resolve();
            if (minors != null && minors.Count > 0)
            {
                var names = new List<string>();
                foreach (Ideo m in minors)
                    if (m != null) names.Add(m.name);
                if (names.Count > 0) line += " · " + "LW_Faction_FaithAlso".Translate(string.Join(", ", names)).Resolve();
            }
            factionLines[fs.factionId] = (sig, line);
            return line;
        }

        // ---- Test and log support ----

        /// <summary>Milliseconds spent since the last call in the unrest term, the pair drift and deliveries (what the daily step's own timing does not cover).</summary>
        internal static double TakeEffectMs()
        {
            double ms = effectTicks * 1000.0 / Stopwatch.Frequency;
            effectTicks = 0;
            return ms;
        }

        /// <summary>Tests: the live removal queue of the ideo manager (null when it was not found), and the day's key tables thrown away.</summary>
        internal static List<Ideo> TestRemovalQueue() => Current.Game?.World?.ideoManager is IdeoManager m ? QueuedForRemoval(m) : null;

        internal static void TestInvalidate()
        {
            resolveDay = int.MinValue;
            meanDay = int.MinValue;
        }

        /// <summary>Tests: the day the derived caches were last cleared (int.MinValue: never).</summary>
        internal static int TestCacheClearDay => cacheClearDay;

        /// <summary>The active towns' faith numbers: those with a mix, with a foreign faith of at least a fifth, with a foreign majority (each split by whether the faith is inherited), unrest.</summary>
        internal struct FaithCounts
        {
            public int towns, withMix, foreign20, foreignMajority;
            /// <summary>Towns with a foreign faith of at least a fifth that is not the heritage of a handover (spread) / that is (inherited), and the same for majorities.</summary>
            public int spread20, inherited20, spreadMajority, inheritedMajority;
            /// <summary>Towns with a faith unrest term, and the sum of the terms.</summary>
            public int unrestTowns;
            public float unrestSum;
        }

        internal static FaithCounts Counts(LivingWorldComponent comp)
        {
            var c = new FaithCounts();
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                c.towns++;
                Ideo p = OwnerFaith(s);
                if (p == null || !HasMix(s)) continue;
                c.withMix++;
                string pKey = KeyOf(p);
                float own = TownMix.Get(s.faithKeys, s.faithShares, pKey), best = 0f;
                bool bestInherited = false, any20 = false, spread20 = false, inherited20 = false;
                for (int i = 0; i < s.faithKeys.Count && i < s.faithShares.Count; i++)
                {
                    if (s.faithKeys[i] == pKey || Resolve(s.faithKeys[i]) == null) continue;
                    float share = s.faithShares[i];
                    bool inherited = heritage.Contains((s.parent.ID, s.faithKeys[i]));
                    if (share > best)
                    {
                        best = share;
                        bestInherited = inherited;
                    }
                    if (share < 0.2f) continue;
                    any20 = true;
                    if (inherited) inherited20 = true;
                    else spread20 = true;
                }
                if (any20) c.foreign20++;
                if (spread20) c.spread20++;
                if (inherited20) c.inherited20++;
                if (best >= MajorityShare && best > own)
                {
                    c.foreignMajority++;
                    if (bestInherited) c.inheritedMajority++;
                    else c.spreadMajority++;
                }
                float term = UnrestTermOf(s);
                if (term > 0f)
                {
                    c.unrestTowns++;
                    c.unrestSum += term;
                }
            }
            return c;
        }

        /// <summary>The gain histograms as "n/n/…" in bucket order (none, up to .002, .005, .01, .02, .03, above).</summary>
        internal static string GainHistogram(int[] counts) => string.Join("/", counts);
    }
}
