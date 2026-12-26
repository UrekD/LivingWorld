using System.Collections;
using System.Reflection;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// LIVINGWORLD_DETERMINISM=1: one <c>[LivingWorld:det]</c> line per simulated history day (and one for the state history starts from), so
    /// two runs of tools/history-golden.sh show the first day they part.
    /// <list type="bullet">
    /// <item><c>state</c> is a checksum of the sim state, made of <c>towns</c> (every town's numbers by their exact bits), <c>factions</c> (treasury,
    /// weariness, know-how, traits, the ruler's name, traits and goal), <c>wars</c> and <c>rel</c> (vanilla goodwill and relation kind of every
    /// pair). Raw thing ids are left out: the game's id counters are shared with everything it makes, so they are logged apart (below).</item>
    /// <item><c>seed</c> and <c>iter</c> are Verse.Rand's own state (the seed history pushed and the draws taken from it since), read directly;
    /// <c>stack</c> is the depth of Rand's state stack (history's push included).</item>
    /// </list>
    /// Once, before the first day, a <c>[LivingWorld:detids]</c> line logs the id counters and the leaders' thing ids: tools/history-golden.sh
    /// does not compare it, but it tells whether two runs started from other ids.
    /// Reads only: no RNG, no writes.
    /// </summary>
    public static class DeterminismLog
    {
        public static readonly bool Enabled = System.Environment.GetEnvironmentVariable("LIVINGWORLD_DETERMINISM") == "1";

        /// <summary>LW_CHUNK_PROBE=1 (with LIVINGWORLD_DETERMINISM=1): one extra [LivingWorld:detfac] line per faction per day, hashing the
        /// exact sub-fields hFac mixes (same order, same expressions), so two runs (or the sync and chunked drivers) can be diffed field by
        /// field to find which faction state a frame-dependent write changes. Reads only.</summary>
        public static readonly bool Probe = Enabled && System.Environment.GetEnvironmentVariable("LW_CHUNK_PROBE") == "1";

        // Rand's state (private): the current seed, the draws since it was set, and the stack PushState saves to.
        private static readonly FieldInfo randSeed = typeof(Rand).GetField("seed", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo randIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo randStack = typeof(Rand).GetField("stateStack", BindingFlags.NonPublic | BindingFlags.Static);

        /// <summary>A line naming a step and the stream's draws so far (tests: where two runs of one seed part).</summary>
        public static void Note(string step)
        {
            if (!Enabled || Tuning.Inert || !SimClock.InHistory) return;
            Log.Message($"[LivingWorld:det] note {step} iter={randIterations?.GetValue(null) ?? "?"}");
        }

        /// <summary>With LIVINGWORLD_DETERMINISM=1: a trace line at every stage of a person's generation, and what the apparel is chosen by.</summary>
        internal static void Hook(HarmonyLib.Harmony harmony)
        {
            if (!Enabled) return;
            var stage = new HarmonyLib.HarmonyMethod(typeof(DeterminismLog), nameof(Stage));
            foreach (string name in new[] { "GenerateTraits", "GenerateBodyType", "GenerateGenes", "GenerateSkills", "GenerateInitialHediffs", "GenerateGearFor" })
                harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnGenerator), name), stage);
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnStyleItemChooser), nameof(PawnStyleItemChooser.RandomHairFor)), stage);
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnInventoryGenerator), nameof(PawnInventoryGenerator.GenerateInventoryFor)), stage);
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnWeaponGenerator), nameof(PawnWeaponGenerator.TryGenerateWeaponFor)), stage);
            foreach (string name in new[] { "AddRequiredScars", "AddBlindness" }) harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnGenerator), name), stage);
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnTechHediffsGenerator), nameof(PawnTechHediffsGenerator.GenerateTechHediffsFor)), stage);
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnAddictionHediffsGenerator), nameof(PawnAddictionHediffsGenerator.GenerateAddictionsAndTolerancesFor)), stage);
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(AgeInjuryUtility), nameof(AgeInjuryUtility.GenerateRandomOldAgeInjuries)), new HarmonyLib.HarmonyMethod(typeof(DeterminismLog), nameof(OldAge)));
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(HediffMaker), nameof(HediffMaker.MakeHediff)), postfix: new HarmonyLib.HarmonyMethod(typeof(DeterminismLog), nameof(Condition)));
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnApparelGenerator), "ApparelWarmthNeededNow"), postfix: new HarmonyLib.HarmonyMethod(typeof(DeterminismLog), nameof(Warmth)));
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(PawnApparelGenerator), "GenerateWorkingPossibleApparelSetFor"), new HarmonyLib.HarmonyMethod(typeof(DeterminismLog), nameof(ApparelSet)));
        }

        private static void Stage(MethodBase __originalMethod) => Trace(__originalMethod.Name);

        private static void OldAge(Pawn pawn) =>
            Trace($"old age {pawn.ageTracker.AgeBiologicalYearsFloat:R} {pawn.gender} {pawn.genes?.Xenotype?.defName} genes={pawn.genes?.GenesListForReading.Count ?? 0} cancer={pawn.GetStatValue(StatDefOf.CancerRate):R} traits={string.Join(",", pawn.story?.traits?.allTraits.ConvertAll(t => t.def.defName + t.Degree) ?? new System.Collections.Generic.List<string>())} hediffs={pawn.health.hediffSet.hediffs.Count}");

        private static void Condition(Hediff __result) => Trace($"condition {__result?.def.defName} {__result?.Part?.def.defName}");

        private static void Warmth(PawnGenerationRequest request, float mapTemperature, object __result) =>
            Trace($"warmth {__result} at {mapTemperature:R} request tile {request.Tile} home {Find.AnyPlayerHomeMap?.Tile.ToString() ?? "none"} abs {GenTicks.TicksAbs}");

        private static void ApparelSet(Pawn pawn, float money, System.Collections.Generic.List<ThingStuffPair> apparelCandidates)
        {
            uint pairs = Fnv, prices = Fnv;
            foreach (ThingStuffPair p in apparelCandidates)
            {
                pairs = Mix(Mix(pairs, p.thing.shortHash), p.stuff?.shortHash ?? 0);
                prices = Mix(Mix(prices, p.Price), p.Commonality);
            }
            Trace($"apparel money={money:R} candidates={apparelCandidates.Count} pairs={pairs:x8} prices={prices:x8} ideo={pawn.Ideo?.id ?? -1}");
        }

        /// <summary>A step of a person's generation, in history or while a world is created: the draws so far, and who the game sees (tests: where two runs of one seed part).</summary>
        internal static void Trace(string step, System.Collections.Generic.List<Pawn> seen = null)
        {
            if (!Enabled || Tuning.Inert || (!SimClock.InHistory && Current.CreatingWorld == null)) return;
            string who = "";
            if (seen != null)
            {
                uint ids = Fnv;
                foreach (Pawn p in seen) ids = Mix(ids, p.thingIDNumber);
                who = $" seen={seen.Count} ids={ids:x8}" + (seen.Count <= 12 ? " " + string.Join(",", seen.ConvertAll(p => p.thingIDNumber + ":" + p.def.defName)) : "");
            }
            Log.Message($"[LivingWorld:dettrace] {step} iter={randIterations?.GetValue(null) ?? "?"} seed={randSeed?.GetValue(null) ?? "?"}{who}");
        }

        /// <param name="day">The history day just simulated (0 is the first), or -1 for the state before the first.</param>
        public static void Day(LivingWorldComponent comp, int day)
        {
            if (!Enabled || comp == null) return;
            if (day < 0) Ids(comp);
            uint towns = Fnv, factions = Fnv, wars = Fnv, rel = Fnv;
            int settlements = 0;
            double pop = 0d, garrison = 0d, stock = 0d, treasury = 0d;
            foreach (Settlement st in Find.WorldObjects.Settlements)
            {
                CompSettlementLife s = st.GetComponent<CompSettlementLife>();
                if (s == null || !s.initialized) continue;
                settlements++;
                towns = Mix(towns, st.Faction?.loadID ?? -1);
                towns = Mix(towns, st.Tile.tileId);
                towns = Mix(towns, s.population);
                towns = Mix(towns, s.garrison);
                towns = Mix(towns, s.prosperity);
                towns = Mix(towns, s.unrest);
                pop += s.population;
                garrison += s.garrison;
                foreach (float v in s.stock)
                {
                    towns = Mix(towns, v);
                    stock += v;
                }
            }
            foreach (FactionState fs in comp.factionStates)
            {
                factions = Mix(factions, fs.factionId);
                factions = Mix(factions, fs.treasury);
                factions = Mix(factions, fs.warWeariness);
                factions = Mix(factions, fs.techProgress);
                factions = Mix(factions, fs.techBonus);
                foreach (FactionTraitDef t in fs.traits) factions = Mix(factions, t.shortHash);
                factions = Mix(factions, fs.rulerThingId < 0 ? 0 : GenText.StableStringHash(fs.faction?.leader?.Name?.ToStringFull ?? "?"));
                foreach (RulerTraitDef t in fs.rulerTraits) factions = Mix(factions, t.shortHash);
                factions = Mix(factions, (int)fs.goal);
                factions = Mix(factions, fs.goalTargetId);
                factions = Mix(factions, fs.goalProgress);
                factions = Mix(factions, fs.grievances.Count);
                if (!Tuning.Inert)
                {
                    // Deep history: the ruler's age, the faction's dark age and collapse window, whether it fell.
                    factions = Mix(factions, fs.rulerAgeDays);
                    factions = Mix(factions, fs.darkAgeUntilTick);
                    factions = Mix(factions, fs.townsAtWindowStart);
                    factions = Mix(factions, fs.retiredYear);
                    factions = Mix(factions, fs.poorYears);
                    if (fs.splitDisposition != SplitDisposition.None)
                    {
                        factions = Mix(factions, (int)fs.splitDisposition);
                        PlanetLayer layer = Territory.LayerOf(fs.splitOriginTile);
                        factions = Mix(factions, layer == null ? -1 : fs.splitOriginTile.tileId);
                        factions = Mix(factions, layer?.LayerID ?? -1);
                        UnityEngine.Color32 tint = fs.faction?.Color ?? default;
                        factions = Mix(factions, fs.faction == null ? -1 : tint.r);
                        factions = Mix(factions, fs.faction == null ? -1 : tint.g);
                        factions = Mix(factions, fs.faction == null ? -1 : tint.b);
                        factions = Mix(factions, fs.faction == null ? -1 : tint.a);
                    }
                }
                treasury += fs.treasury;
            }
            if (!Tuning.Inert)
            {
                factions = Mix(factions, comp.livingStates.Count);
                factions = Mix(factions, comp.legends.Count);
                factions = Mix(factions, comp.eraBand);
            }
            int active = 0;
            foreach (War w in comp.wars)
            {
                wars = Mix(wars, w.id);
                wars = Mix(wars, w.factionA);
                wars = Mix(wars, w.factionB);
                wars = Mix(wars, w.ended ? 1 : 0);
                wars = Mix(wars, w.score);
                if (w.Active) active++;
            }
            wars = Mix(wars, comp.chronicle.Count);
            for (int i = 0; i < comp.factionStates.Count; i++)
            {
                Faction a = comp.factionStates[i].faction;
                if (a == null) continue;
                for (int j = i + 1; j < comp.factionStates.Count; j++)
                {
                    Faction b = comp.factionStates[j].faction;
                    if (b == null || !a.HasGoodwill || !b.HasGoodwill) continue;
                    rel = Mix(rel, a.GoodwillWith(b));
                    rel = Mix(rel, (int)a.RelationKindWith(b));
                }
            }
            uint state = Mix(Mix(Mix(Mix(Fnv, (int)towns), (int)factions), (int)wars), (int)rel);
            state = Mix(state, Find.FactionManager.AllFactionsListForReading.Count);
            object seed = randSeed?.GetValue(null), iter = randIterations?.GetValue(null);
            int stack = (randStack?.GetValue(null) as ICollection)?.Count ?? -1;
            Log.Message($"[LivingWorld:det] day={(day < 0 ? "start" : day.ToString())} state={state:x8} seed={(seed is uint u ? u.ToString("x8") : "?")} iter={iter ?? "?"} stack={stack} " +
                        $"hTown={towns:x8} hFac={factions:x8} hWar={wars:x8} hRel={rel:x8} settlements={settlements} pop={pop:F0} garrison={garrison:F0} " +
                        $"stock={stock:F0} treasury={treasury:F0} factions={comp.factionStates.Count} chronicle={comp.chronicle.Count} wars={comp.wars.Count} active={active}");
            if (Probe) Facets(comp, day);
        }

        /// <summary>The per-faction breakdown of hFac (LW_CHUNK_PROBE=1): every sub-field hFac mixes, per faction, as its own value or hash.
        /// Diff two runs' detfac lines to find the first faction field a divergent write touches. Reads only: no RNG, no writes.</summary>
        private static void Facets(LivingWorldComponent comp, int day)
        {
            foreach (FactionState fs in comp.factionStates)
            {
                uint tr = Fnv, rt = Fnv, sp = Fnv;
                foreach (FactionTraitDef t in fs.traits) tr = Mix(tr, t.shortHash);
                foreach (RulerTraitDef t in fs.rulerTraits) rt = Mix(rt, t.shortHash);
                if (fs.splitDisposition != SplitDisposition.None)
                {
                    sp = Mix(sp, (int)fs.splitDisposition);
                    PlanetLayer layer = Territory.LayerOf(fs.splitOriginTile);
                    sp = Mix(sp, layer == null ? -1 : fs.splitOriginTile.tileId);
                    sp = Mix(sp, layer?.LayerID ?? -1);
                    UnityEngine.Color32 tint = fs.faction?.Color ?? default;
                    sp = Mix(sp, fs.faction == null ? -1 : tint.r);
                    sp = Mix(sp, fs.faction == null ? -1 : tint.g);
                    sp = Mix(sp, fs.faction == null ? -1 : tint.b);
                    sp = Mix(sp, fs.faction == null ? -1 : tint.a);
                }
                Log.Message($"[LivingWorld:detfac] day={(day < 0 ? "start" : day.ToString())} fid={fs.factionId} " +
                            $"tre={fs.treasury.ToString("R", System.Globalization.CultureInfo.InvariantCulture)} ww={fs.warWeariness.ToString("R", System.Globalization.CultureInfo.InvariantCulture)} " +
                            $"tp={fs.techProgress.ToString("R", System.Globalization.CultureInfo.InvariantCulture)} tb={fs.techBonus} tr={tr:x8} " +
                            $"rn={(fs.rulerThingId < 0 ? 0 : GenText.StableStringHash(fs.faction?.leader?.Name?.ToStringFull ?? "?")):x8} rt={rt:x8} " +
                            $"go={(int)fs.goal} gt={fs.goalTargetId} gp={fs.goalProgress} gr={fs.grievances.Count} " +
                            $"ra={fs.rulerAgeDays} da={fs.darkAgeUntilTick} tw={fs.townsAtWindowStart} ry={fs.retiredYear} py={fs.poorYears} sp={sp:x8}");
            }
            Log.Message($"[LivingWorld:detfac] day={(day < 0 ? "start" : day.ToString())} fid=- comp ls={comp.livingStates.Count} lg={comp.legends.Count} eb={comp.eraBand} now={SimClock.Now} t={Find.TickManager?.TicksGame ?? -1} off={SimClock.Offset} psd={Find.TickManager?.Paused.ToString()} spd={Find.TickManager?.CurTimeSpeed}");
        }

        /// <summary>The game's id counters and each simulated faction's leader (loadID:thingIDNumber) as history starts.</summary>
        private static void Ids(LivingWorldComponent comp)
        {
            UniqueIDsManager ids = Find.UniqueIDsManager;
            var sb = new StringBuilder("[LivingWorld:detids]");
            foreach (string field in new[] { "nextThingID", "nextWorldObjectID", "nextFactionID", "nextIdeoID", "nextHediffID" })
                sb.Append(' ').Append(field).Append('=').Append(ids == null ? "?" : typeof(UniqueIDsManager).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(ids) ?? "?");
            sb.Append(" leaders=");
            foreach (FactionState fs in comp.factionStates)
                sb.Append(fs.factionId).Append(':').Append(fs.faction?.leader?.thingIDNumber.ToString() ?? "-").Append(' ');
            sb.Append("worldPawns=").Append(Find.WorldPawns?.AllPawnsAliveOrDead.Count ?? -1);
            Log.Message(sb.ToString());
        }

        private const uint Fnv = 2166136261u;

        // FNV-1a over the value's four bytes.
        private static uint Mix(uint h, int v)
        {
            unchecked
            {
                for (int i = 0; i < 4; i++)
                {
                    h ^= (uint)(v >> (8 * i)) & 0xffu;
                    h *= 16777619u;
                }
            }
            return h;
        }

        private static uint Mix(uint h, float v) => Mix(h, System.BitConverter.SingleToInt32Bits(v));
    }
}
