using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "commissions" (trade requests): short towns weigh more in the pick, picks agree with vanilla's acceptance, our
    /// failures leave vanilla's values, and with the setting off everything is vanilla.</summary>
    public static class QuestChecks
    {
        internal const int CasesTotal = 10;
        internal static int CasesDone;

        /// <summary>While not null, the items vanilla's request validator accepts (by its map-dependent tests) are exactly these.</summary>
        internal static HashSet<ThingDef> Rig;

        private static readonly FieldInfo randSeed = typeof(Rand).GetField("seed", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo randIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        private static Map map;
        private static QuestScriptDef script;
        private static QuestNode_GetNearbySettlement townNode;
        private static QuestNode_TradeRequest_GetRequestedThing itemNode;
        private static readonly List<Action> undo = new List<Action>();

        public static void Register()
        {
            if (AutoTest.Plan != "commissions") return;
            // Its own Harmony instance and no [HarmonyPatch]: PatchAllSafely does not see it, and it exists in this plan only.
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".questrig");
            harmony.Patch(AccessTools.Method(typeof(PlayerItemAccessibilityUtility), nameof(PlayerItemAccessibilityUtility.PlayerCanMake)), postfix: new HarmonyMethod(typeof(QuestChecks), nameof(RigCanMake)));
            harmony.Patch(AccessTools.Method(typeof(PlayerItemAccessibilityUtility), nameof(PlayerItemAccessibilityUtility.PossiblyAccessible)), postfix: new HarmonyMethod(typeof(QuestChecks), nameof(RigPossiblyAccessible)));
        }

        private static void RigCanMake(ThingDef thing, ref bool __result)
        {
            if (Rig != null) __result = Rig.Contains(thing);
        }

        private static void RigPossiblyAccessible(ThingDef thing, ref bool __result)
        {
            if (Rig != null) __result = Rig.Contains(thing);
        }

        private static void Expect(bool ok, string what) => CommissionChecks.Expect(ok, what);

        private static Slate TownSlate()
        {
            var slate = new Slate();
            slate.Set("map", map);
            return slate;
        }

        private static Slate ItemSlate(Settlement t)
        {
            Slate slate = TownSlate();
            slate.Set(TradeRequests.TownVar, t);
            return slate;
        }

        private static (uint seed, uint iterations) RandState() => ((uint)randSeed.GetValue(null), (uint)randIterations.GetValue(null));

        /// <summary>The town node's TestRun under a seed: success, the stored town (null when it failed) and Rand's state right
        /// after.</summary>
        private static bool RunTown(int seed, out Settlement picked, out (uint seed, uint iterations) rand)
        {
            Rand.PushState(seed);
            try
            {
                Slate slate = TownSlate();
                bool ok = townNode.TestRun(slate);
                picked = ok ? slate.Get<Settlement>(townNode.storeAs.GetValue(slate)) : null;
                rand = RandState();
                return ok;
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static bool RunItem(int seed, Settlement t, out ThingDef thing, out int count, out float value, out (uint seed, uint iterations) rand)
        {
            Rand.PushState(seed);
            try
            {
                Slate slate = ItemSlate(t);
                bool ok = itemNode.TestRun(slate);
                thing = ok ? slate.Get<ThingDef>(itemNode.storeThingAs.GetValue(slate)) : null;
                count = ok ? slate.Get<int>(itemNode.storeThingCountAs.GetValue(slate)) : 0;
                value = ok ? slate.Get<float>(itemNode.storeMarketValueAs.GetValue(slate)) : 0f;
                rand = RandState();
                return ok;
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static List<Settlement> Candidates()
        {
            TradeRequests.LastTownIds.Clear();
            RunTown(1, out _, out _);
            return TradeRequests.LastTownIds.Select(id => LivingWorldComponent.WorldObjectById(id) as Settlement).Where(s => s != null).ToList();
        }

        private static CompSettlementLife Life(Settlement s) => s?.GetComponent<CompSettlementLife>();

        private static bool IsLw(Settlement s) => Life(s) is CompSettlementLife l && l.Active;

        /// <summary>Every commodity at ease: the flow covers ten days over and the stores hold four times the target.</summary>
        private static bool Neutral(CompSettlementLife life)
        {
            life.importsDaily = new float[Commodities.Count];
            foreach (CommodityDef c in Commodities.All)
            {
                life.importsDaily[c.index] = 10f * life.DailyConsumption(c);
                if (c.index < life.stock.Length) life.stock[c.index] = 4f * life.TargetStock(c);
            }
            return TradeRequests.Shortness(life) < Tuning.T.questShortAt;
        }

        /// <summary>Short of one commodity: no stock, no imports, no output.</summary>
        private static bool Short(CompSettlementLife life, CommodityDef c)
        {
            if (life.DailyConsumption(c) <= 0f) return false;
            life.stock[c.index] = 0f;
            if (life.importsDaily != null && c.index < life.importsDaily.Length) life.importsDaily[c.index] = 0f;
            if (life.producedDaily != null && c.index < life.producedDaily.Length) life.producedDaily[c.index] = 0f;
            if (life.productionPerCapita != null && c.index < life.productionPerCapita.Length) life.productionPerCapita[c.index] = 0f;
            return life.PriceFactor(c) >= Tuning.T.questShortAt + 0.5f;
        }

        /// <summary>Every settlement but the kept ones gets a live trade request, so the town pick cannot choose it; returns the action
        /// that puts them back.</summary>
        private static Action Exclude(Func<Settlement, bool> keep)
        {
            var back = new List<Action>();
            int until = Find.TickManager.TicksGame + 1000;
            foreach (Settlement s in Find.WorldObjects.SettlementBases)
            {
                TradeRequestComp comp = s.GetComponent<TradeRequestComp>();
                if (comp == null || keep(s)) continue;
                int was = comp.expiration;
                comp.expiration = until;
                back.Add(() => comp.expiration = was);
            }
            Action all = () =>
            {
                for (int i = back.Count - 1; i >= 0; i--) back[i]();
                back.Clear();
            };
            undo.Add(all);
            return all;
        }

        /// <summary>Both sides' standing with the colony at goodwill 0 (away from the thresholds a goodwill reward could cross); the action
        /// puts them back.</summary>
        private static Action ZeroGoodwill(Faction f)
        {
            Faction player = Faction.OfPlayer;
            FactionRelation toPlayer = f.RelationWith(player), fromPlayer = player.RelationWith(f);
            (FactionRelationKind kindTo, int goodwillTo, FactionRelationKind kindFrom, int goodwillFrom) = (toPlayer.kind, toPlayer.baseGoodwill, fromPlayer.kind, fromPlayer.baseGoodwill);
            toPlayer.baseGoodwill = fromPlayer.baseGoodwill = 0;
            Action back = () =>
            {
                toPlayer.kind = kindTo;
                toPlayer.baseGoodwill = goodwillTo;
                fromPlayer.kind = kindFrom;
                fromPlayer.baseGoodwill = goodwillFrom;
            };
            undo.Add(back);
            return back;
        }

        /// <summary>Two defs of each requestable commodity that vanilla's validator accepts up to the map (a commission good first), in def
        /// order.</summary>
        private static HashSet<ThingDef> BuildRig(out int commodities)
        {
            List<ThingDef> dont = itemNode.dontRequest.GetValue(new Slate()) ?? new List<ThingDef>();
            var rig = new HashSet<ThingDef>();
            commodities = 0;
            foreach (CommodityDef c in TradeRequests.Requestable)
            {
                List<ThingDef> accepted = ThingSetMakerUtility.allGeneratableItems.Where(d => TradeRequests.PassesBaseFilter(d) && Commodities.Of(d) == c && !dont.Contains(d)
                    && !(d.thingSetMakerTags != null && d.thingSetMakerTags.Contains("RewardStandardHighFreq"))).ToList();
                if (accepted.Count == 0) continue;
                bool Goods(ThingDef d) => c.commissionGoods.Any(g => g.thing == d);
                foreach (ThingDef d in accepted.Where(Goods).Concat(accepted.Where(d => !Goods(d))).Take(2)) rig.Add(d);
                commodities++;
            }
            return rig;
        }

        private static List<CommodityDef> RigCommodities() =>
            Rig.Select(Commodities.Of).Where(c => c != null).Distinct().OrderBy(c => c.index).ToList();

        internal static void Run()
        {
            CasesDone = 0;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            map = Neighbourhood.Home;
            script = DefDatabase<QuestScriptDef>.GetNamedSilentFail("TradeRequest");
            var sequence = script?.root as QuestNode_Sequence;
            townNode = sequence?.nodes.OfType<QuestNode_GetNearbySettlement>().FirstOrDefault();
            itemNode = sequence?.nodes.OfType<QuestNode_TradeRequest_GetRequestedThing>().FirstOrDefault();
            if (map == null || townNode == null || itemNode == null)
            {
                CommissionChecks.problems.Add("commissions: quests: fixture: no colony map or the TradeRequest script has no town or item node");
                return;
            }
            LivingWorldSettings settings = LivingWorldMod.Stored;
            (bool reads, bool economy) = (settings.questsReadWorld, settings.simulateEconomy);
            var letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            var tags = Find.WorldObjects.SettlementBases.ToDictionary(s => s, s => s.questTags?.ToList());
            var quests = new List<Quest>();
            var snaps = new Dictionary<Settlement, CommissionChecks.MarketSnap>();
            var caravans = new List<Caravan>();
            // The standing of every simulated faction's towns with the colony: a hostile town is no candidate (not visitable).
            foreach (FactionState fs in comp.factionStates)
                if (fs.faction != null && FactionState.IsSimulated(fs.faction) && !fs.faction.def.permanentEnemy) undo.Add(CommissionChecks.Relax(fs.faction));
            try
            {
                settings.questsReadWorld = true;
                settings.simulateEconomy = true;
                TradeRequests.LastTownIds.Clear();
                TradeRequests.LastThings.Clear();
                Rig = BuildRig(out int rigCommodities);
                Expect(rigCommodities >= 4, $"Q0: fixture: the rig has {rigCommodities} commodities of {TradeRequests.Requestable.Count} requestable (need 4)");
                List<Settlement> candidates = Candidates();
                foreach (Settlement s in candidates)
                    if (IsLw(s)) snaps[s] = new CommissionChecks.MarketSnap(Life(s));
                void Neutralize()
                {
                    foreach (Settlement s in candidates)
                        if (IsLw(s) && !Neutral(Life(s))) CommissionChecks.problems.Add($"commissions: fixture: a neutral town is still short ({TradeRequests.Shortness(Life(s))})");
                }
                PlanetTile origin = map.Tile;
                List<CommodityDef> rigCommoditiesList = RigCommodities();
                CommodityDef star = rigCommoditiesList.FirstOrDefault();
                Settlement T = candidates.FirstOrDefault(s => IsLw(s) && TradeRequests.Feasible(origin, s));
                Settlement U = candidates.FirstOrDefault(s => s != T && IsLw(s) && s.GetComponent<TradeRequestComp>() != null);
                CompSettlementLife lifeT = Life(T);
                void ShortT()
                {
                    Neutralize();
                    if (!Short(lifeT, star)) CommissionChecks.problems.Add("commissions: Q2: fixture: the town cannot be made short of the first rig commodity");
                }
                int commissionsRaised() => comp.chronicle.entries.Count(e => e.defName == "LW_TradeRequestFilled");

                {
                    MethodBase[] targets = { TradeRequests.TownPickMethod, TradeRequests.ItemRunMethod, TradeRequests.ItemTestRunMethod, TradeRequests.ThingPickMethod, TradeRequests.TownValidator, TradeRequests.ThingValidator, TradeRequests.FulfillMethod };
                    Expect(targets.All(m => m != null), "Q0: a vanilla target was not found (a validator or Fulfill)");
                    foreach (MethodBase m in targets)
                        if (m != null) Expect(Harmony.GetPatchInfo(m)?.Owners.Contains(LivingWorldStartup.HarmonyId) == true, $"Q0: {m.DeclaringType?.Name}.{m.Name} is not patched by Living World");
                    Expect(TradeRequests.Nodes.Count == 2, $"Q0: {TradeRequests.Nodes.Count} TradeRequest nodes found of 2");
                    Expect(TradeRequests.TownVar == "settlement", $"Q0: the town variable is '{TradeRequests.TownVar}'");
                    // Vanilla's map-independent tests rewritten here (not via PassesBaseFilter) at def level — which catches a dropped
                    // test — and per commodity, without drugs (a DLC's serums pass pre-map, never requested) and essentials.
                    bool Vanilla(ThingDef td) => !(td.BaseMarketValue / td.BaseMass < 5f) && td.alwaysHaulable && !(td.GetCompProperties<CompProperties_Rottable>()?.daysToRotStart < 10f)
                        && !(td.ingestible?.HumanEdible ?? false) && td != ThingDefOf.Silver && td.PlayerAcquirable;
                    List<string> filterDiffers = ThingSetMakerUtility.allGeneratableItems.Where(d => TradeRequests.PassesBaseFilter(d) != Vanilla(d)).Select(d => d.defName).ToList();
                    Expect(filterDiffers.Count == 0, $"Q0: the base filter differs from vanilla's tests on {filterDiffers.Count} defs ({string.Join(", ", filterDiffers.Take(8))})");
                    var expected = new HashSet<CommodityDef>(ThingSetMakerUtility.allGeneratableItems.Where(Vanilla).Select(Commodities.Of).Where(c => c != null && !c.essential && c.defName != "LW_Drugs"));
                    Expect(TradeRequests.Requestable.Count > 0 && TradeRequests.Requestable.All(c => !c.essential && c.defName != "LW_Drugs") && expected.SetEquals(TradeRequests.Requestable),
                        $"Q0: Requestable ({string.Join(", ", TradeRequests.Requestable.Select(c => c.defName))}) holds an essential commodity or drugs, or is not the other commodities of the defs vanilla's validator accepts before the map ({string.Join(", ", expected.Select(c => c.defName))})");
                    LivingWorldTuningDef t = Tuning.T;
                    Expect(t.questShortAt >= 1f && t.questTownWeight >= 0f && t.questFame >= 0f && t.questFame <= 1f, "Q0: a quest tuning field is out of range");
                    CasesDone++;
                }
                {
                    if (T != null && star != null) ShortT();
                    var otherTown = new QuestNode_GetNearbySettlement { maxTileDistance = 32f, storeAs = "x", canBeSpace = false };
                    var otherItem = new QuestNode_TradeRequest_GetRequestedThing { storeThingAs = "y", storeThingCountAs = "yc", storeMarketValueAs = "yv", storeHasQualityAs = "yq" };
                    TradeRequests.LastTownIds.Clear();
                    TradeRequests.LastThings.Clear();
                    int towns = TradeRequests.StatTownPicks, things = TradeRequests.StatThingPicks;
                    Rand.PushState(11);
                    bool townOk = otherTown.TestRun(TownSlate());
                    bool itemOk = otherItem.TestRun(ItemSlate(T));
                    Rand.PopState();
                    Expect(townOk && itemOk, $"Q1: fixture: the unrelated nodes did not run (town {townOk}, item {itemOk})");
                    Expect(TradeRequests.StatTownPicks == towns && TradeRequests.StatThingPicks == things && TradeRequests.LastTownIds.Count == 0 && TradeRequests.LastThings.Count == 0,
                        $"Q1: an unrelated node was read (town picks +{TradeRequests.StatTownPicks - towns}, thing picks +{TradeRequests.StatThingPicks - things}, towns seen {TradeRequests.LastTownIds.Count}, things seen {TradeRequests.LastThings.Count})");
                    CasesDone++;
                }

                if (T == null || star == null || lifeT == null || candidates.Count < 2)
                {
                    CommissionChecks.problems.Add($"commissions: quests: fixture: {candidates.Count} candidate towns (need 2), a feasible LW town: {T != null}, a rig commodity: {star != null}");
                    return;
                }

                {
                    Neutralize();
                    Expect(candidates.Where(IsLw).All(s => Mathf.Abs(TradeRequests.TownWeight(s, origin) - 1f) < 1e-6f), "Q2: a neutral town weighs more than 1");
                    ShortT();
                    float w = 1f + Tuning.T.questTownWeight * (lifeT.PriceFactor(star) - Tuning.T.questShortAt);
                    Expect(Mathf.Abs(TradeRequests.TownWeight(T, origin) - w) < 1e-4f, $"Q2: the short town weighs {TradeRequests.TownWeight(T, origin)} of {w}");
                    Expect(TradeRequests.TownWeight(T, PlanetTile.Invalid) == 1f, "Q2: a town weighs more than 1 from an origin it cannot be reached from");
                    // Feasible must agree with the duration node's own rule (-1 = no offer); its draw needs a pushed Rand state.
                    int agree = 0, infeasible = 0;
                    var disagree = new List<string>();
                    foreach (Settlement s in Find.WorldObjects.SettlementBases)
                    {
                        if (!s.Tile.Valid || s.Tile.Layer != origin.Layer) continue;
                        Rand.PushState(9000);
                        int duration;
                        try
                        {
                            duration = QuestNode_TradeRequest_RandomOfferDuration.RandomOfferDurationTicks(origin, s.Tile, out _);
                        }
                        finally
                        {
                            Rand.PopState();
                        }
                        bool vanillaOk = duration != -1;
                        if (!vanillaOk) infeasible++;
                        if (TradeRequests.Feasible(origin, s) == vanillaOk) agree++;
                        else disagree.Add(s.Label);
                    }
                    Expect(disagree.Count == 0, $"Q2: Feasible differs from the duration node's own rule for {disagree.Count} towns ({string.Join(", ", disagree.Take(5))}; {agree} agree, {infeasible} unreachable in time)");
                    Log.Message($"[LivingWorld:test] quests: Q2 feasibility agrees for {agree} towns, {infeasible} of them too far");
                    // Drugs are never requested (DLC defs pass the pre-map test, none the next): short of them alone, a town weighs 1.
                    CommodityDef never = Commodities.All.FirstOrDefault(c => c.defName == "LW_Drugs");
                    Settlement neverTown = candidates.FirstOrDefault(s => s != T && IsLw(s) && TradeRequests.Feasible(origin, s)) ?? U;
                    if (neverTown != null && never != null)
                    {
                        Expect(!TradeRequests.Requestable.Contains(never), $"Q2: {never.defName} is requestable");
                        Expect(Short(Life(neverTown), never), $"Q2: fixture: a town cannot be made short of {never.defName}");
                        Expect(TradeRequests.TownWeight(neverTown, origin) == 1f, $"Q2: a town short of {never.defName} only (never requested) weighs more than 1");
                    }
                    else CommissionChecks.problems.Add($"commissions: Q2: fixture: no commodity a request cannot ask for ({never?.defName}) or no second town ({neverTown != null})");
                    // The fixture needs power: the guaranteed bound (three sigma under p) must clear what a uniform pick reaches (four
                    // sigma over 1/n).
                    int n = candidates.Count;
                    float p = w / (w + n - 1);
                    double bound = 60 * p - 3 * Math.Sqrt(60 * p * (1 - p));
                    double uniform = 60.0 / n + 4 * Math.Sqrt(60.0 / n * (1 - 1.0 / n));
                    Expect(bound > uniform, $"Q2: fixture: the short town would be picked {p:P0} of the time among {n}: at least {bound:F1} of 60, against up to {uniform:F1} when uniform");
                    int hits = 0;
                    for (int i = 0; i < 60; i++)
                        if (RunTown(1000 + i, out Settlement picked, out _) && picked == T) hits++;
                    Expect(hits >= bound, $"Q2: the short town was picked {hits} times of 60 (at least {bound:F1} expected of {p:P0}; {n} candidates)");
                    Log.Message($"[LivingWorld:test] quests: Q2 candidates {n}, short town weight {w:F2}, picked {hits}/60");
                    CasesDone++;
                }

                SearchBudget(comp, origin, star);

                {
                    ShortT();
                    TradeRequests.LastThings.Clear();
                    RunItem(3, T, out _, out _, out _, out _);
                    Expect(TradeRequests.LastThings.ToHashSet().SetEquals(Rig), $"Q3: the accepted items seen ({TradeRequests.LastThings.Count}) are not the rig ({Rig.Count})");
                    bool rigHasGoods = Rig.Any(d => star.commissionGoods.Any(g => g.thing == d));
                    for (int i = 0; i < 20; i++)
                    {
                        bool ok = RunItem(4000 + i, T, out ThingDef thing, out int count, out float value, out _);
                        if (!ok)
                        {
                            Expect(false, $"Q3: seed {4000 + i}: the item node found nothing with the rig");
                            continue;
                        }
                        Expect(Commodities.Of(thing) == star, $"Q3: seed {4000 + i}: {thing} is not {star.defName}");
                        Expect(!rigHasGoods || star.commissionGoods.Any(g => g.thing == thing), $"Q3: seed {4000 + i}: {thing} is not one of the commission goods of {star.defName}");
                        Expect(TradeRequests.LastThings.Contains(thing), $"Q3: seed {4000 + i}: {thing} was not among the accepted items");
                        Expect(count == TradeRequests.RequestCount(thing), $"Q3: seed {4000 + i}: the count {count} is not vanilla's {TradeRequests.RequestCount(thing)}");
                        Expect(Mathf.Abs(value - thing.GetStatValueAbstract(StatDefOf.MarketValue) * count) < 0.01f, $"Q3: seed {4000 + i}: the value {value} does not follow the thing and count");
                    }
                    CasesDone++;
                }

                {
                    ShortT();
                    int mismatches = 0, outside = 0;
                    for (int i = 0; i < 20; i++)
                    {
                        settings.questsReadWorld = true;
                        bool onTown = RunTown(5000 + i, out Settlement pickedOn, out _);
                        bool inSet = pickedOn == null || TradeRequests.LastTownIds.Contains(pickedOn.ID);
                        bool onItem = RunItem(5000 + i, T, out ThingDef thingOn, out _, out _, out _);
                        bool thingInSet = thingOn == null || TradeRequests.LastThings.Contains(thingOn);
                        settings.questsReadWorld = false;
                        bool offTown = RunTown(5000 + i, out _, out _);
                        bool offItem = RunItem(5000 + i, T, out _, out _, out _, out _);
                        settings.questsReadWorld = true;
                        if (onTown != offTown || onItem != offItem) mismatches++;
                        if (!inSet || !thingInSet) outside++;
                    }
                    Expect(mismatches == 0, $"Q4a: the nodes' success differed from vanilla's in {mismatches} of 20 seeds");
                    Expect(outside == 0, $"Q4a: a pick was outside the set vanilla accepted in {outside} of 20 seeds");
                    Action release = Exclude(_ => false);
                    int picks = TradeRequests.StatTownPicks;
                    bool onB = RunTown(6000, out Settlement pickedB, out _);
                    settings.questsReadWorld = false;
                    bool offB = RunTown(6000, out _, out _);
                    settings.questsReadWorld = true;
                    Expect(!onB && !offB && pickedB == null && TradeRequests.StatTownPicks == picks, $"Q4b: with every town excluded the pick succeeded (on {onB}, off {offB}, picks +{TradeRequests.StatTownPicks - picks})");
                    release();
                    HashSet<ThingDef> rig = Rig;
                    Rig = new HashSet<ThingDef>();
                    int thingPicks = TradeRequests.StatThingPicks;
                    bool onC = RunItem(6001, T, out _, out _, out _, out _);
                    settings.questsReadWorld = false;
                    bool offC = RunItem(6001, T, out _, out _, out _, out _);
                    settings.questsReadWorld = true;
                    Rig = rig;
                    Expect(!onC && !offC && TradeRequests.StatThingPicks == thingPicks, $"Q4c: with nothing accepted the item pick succeeded (on {onC}, off {offC}, picks +{TradeRequests.StatThingPicks - thingPicks})");
                    Neutralize();
                    picks = TradeRequests.StatTownPicks;
                    thingPicks = TradeRequests.StatThingPicks;
                    RunTown(6002, out _, out (uint seed, uint iterations) townOn);
                    RunItem(6002, T, out _, out _, out _, out (uint seed, uint iterations) itemOn);
                    settings.questsReadWorld = false;
                    RunTown(6002, out _, out (uint seed, uint iterations) townOff);
                    RunItem(6002, T, out _, out _, out _, out (uint seed, uint iterations) itemOff);
                    settings.questsReadWorld = true;
                    Expect(TradeRequests.StatTownPicks == picks && TradeRequests.StatThingPicks == thingPicks, "Q4d: with nothing short a pick was counted");
                    Expect(townOn == townOff && itemOn == itemOff, $"Q4d: with nothing short Rand moved differently from vanilla's (town {townOn} vs {townOff}, item {itemOn} vs {itemOff})");
                    ShortT();
                    release = Exclude(s => s == T);
                    picks = TradeRequests.StatTownPicks;
                    RunTown(6003, out Settlement only, out townOn);
                    settings.questsReadWorld = false;
                    RunTown(6003, out _, out townOff);
                    settings.questsReadWorld = true;
                    release();
                    Expect(only == T && TradeRequests.StatTownPicks == picks && townOn == townOff, $"Q4e: with one candidate a pick was counted or Rand moved differently (picked {only?.Label}, picks +{TradeRequests.StatTownPicks - picks}, {townOn} vs {townOff})");
                    CasesDone++;
                }

                {
                    ShortT();
                    int picks = TradeRequests.StatTownPicks, errorsBefore = AutoTest.ErrorCount, atT = 0;
                    for (int i = 0; i < 20; i++)
                    {
                        Quest q = null;
                        Rand.PushState(2000 + i);
                        try
                        {
                            q = QuestGen.Generate(script, TownSlate());
                        }
                        catch (Exception e)
                        {
                            Expect(false, $"Q5: seed {2000 + i}: generation threw {e.GetType().Name}: {e.Message}");
                        }
                        finally
                        {
                            Rand.PopState();
                        }
                        if (q == null) continue;
                        List<QuestPart_InitiateTradeRequest> parts = q.PartsListForReading.OfType<QuestPart_InitiateTradeRequest>().ToList();
                        Expect(parts.Count == 1, $"Q5: seed {2000 + i}: the quest has {parts.Count} initiate parts");
                        if (parts.Count == 1)
                        {
                            QuestPart_InitiateTradeRequest part = parts[0];
                            Expect(part.settlement != null && TradeRequests.LastTownIds.Contains(part.settlement.ID) && part.requestDuration > 0, $"Q5: seed {2000 + i}: the town ({part.settlement?.Label}) is not among the candidates or the duration is {part.requestDuration}");
                            if (part.settlement == T)
                            {
                                atT++;
                                Expect(Commodities.Of(part.requestedThingDef) == star && part.requestedCount == TradeRequests.RequestCount(part.requestedThingDef),
                                    $"Q5: seed {2000 + i}: the request at the short town is {part.requestedCount} {part.requestedThingDef} (commodity {Commodities.Of(part.requestedThingDef)?.defName}, expected {star.defName}, vanilla's count {TradeRequests.RequestCount(part.requestedThingDef)})");
                            }
                        }
                        q.CleanupQuestParts();
                    }
                    Expect(TradeRequests.StatTownPicks - picks == 20, $"Q5: the town pick was weighed {TradeRequests.StatTownPicks - picks} times in 20 generations");
                    Expect(AutoTest.ErrorCount == errorsBefore, $"Q5: {AutoTest.ErrorCount - errorsBefore} errors were logged generating");
                    Expect(atT >= 1, "Q5: no quest was at the short town in 20 generations");
                    foreach (KeyValuePair<Settlement, List<string>> kv in tags) kv.Key.questTags = kv.Value?.ToList();
                    CasesDone++;
                }

                {
                    ShortT();
                    settings.questsReadWorld = false;
                    bool offOk = RunTown(7000, out Settlement offPicked, out _);
                    settings.questsReadWorld = true;
                    int errorsBefore = AutoTest.ErrorCount, firstBefore = AutoTest.FirstErrors.Count;
                    TradeRequests.TestThrowWeight = true;
                    bool onOk;
                    Settlement onPicked;
                    try
                    {
                        onOk = RunTown(7000, out onPicked, out _);
                    }
                    finally
                    {
                        TradeRequests.TestThrowWeight = false;
                    }
                    int got = AutoTest.ErrorCount - errorsBefore;
                    AutoTest.ErrorCount = errorsBefore;
                    while (AutoTest.FirstErrors.Count > firstBefore) AutoTest.FirstErrors.RemoveAt(AutoTest.FirstErrors.Count - 1);
                    Expect(onOk == offOk && onPicked == offPicked, $"Q6a: a failing weight changed the result (ok {onOk} vs {offOk}, town {onPicked?.Label} vs {offPicked?.Label})");
                    Expect(got == 1, $"Q6a: a failing weight logged {got} errors, expected exactly 1");
                    errorsBefore = AutoTest.ErrorCount;
                    firstBefore = AutoTest.FirstErrors.Count;
                    TradeRequests.TestThrowValidator = true;
                    bool throwOk;
                    try
                    {
                        throwOk = RunTown(7001, out _, out _);
                    }
                    finally
                    {
                        TradeRequests.TestThrowValidator = false;
                    }
                    got = AutoTest.ErrorCount - errorsBefore;
                    AutoTest.ErrorCount = errorsBefore;
                    while (AutoTest.FirstErrors.Count > firstBefore) AutoTest.FirstErrors.RemoveAt(AutoTest.FirstErrors.Count - 1);
                    Expect(!throwOk && got == 1, $"Q6b: a failing validator gave ok={throwOk} with {got} errors (expected false and exactly 1)");
                    Expect(!TradeRequests.CollectingTowns, "Q6b: the town collector was left on after the failure");
                    var otherTown = new QuestNode_GetNearbySettlement { maxTileDistance = 32f, storeAs = "x", canBeSpace = false };
                    TradeRequests.LastTownIds.Clear();
                    Rand.PushState(7002);
                    otherTown.TestRun(TownSlate());
                    Rand.PopState();
                    var collector = AccessTools.Field(typeof(TradeRequests), "towns")?.GetValue(null) as System.Collections.ICollection;
                    Expect(TradeRequests.LastTownIds.Count == 0 && (collector == null || collector.Count == 0), $"Q6b: after the failure an unrelated town node was collected (seen {TradeRequests.LastTownIds.Count}, collector {collector?.Count})");
                    CasesDone++;
                }

                {
                    ShortT();
                    Action release = Exclude(s => s == T);
                    bool preflight = script.root.TestRun(TownSlate().DeepCopy());
                    Expect(preflight, "Q7: fixture: the TradeRequest script does not run at the short town");
                    Quest quest = preflight ? QuestUtility.GenerateQuestAndMakeAvailable(script, TownSlate()) : null;
                    if (quest != null) quests.Add(quest);
                    QuestPart_InitiateTradeRequest part = quest?.PartsListForReading.OfType<QuestPart_InitiateTradeRequest>().FirstOrDefault();
                    if (part == null) CommissionChecks.problems.Add("commissions: Q7: fixture: the quest generated no trade request");
                    else
                    {
                        ThingDef def = part.requestedThingDef;
                        int count = part.requestedCount;
                        Expect(part.settlement == T && Commodities.Of(def) == star && count == TradeRequests.RequestCount(def) && part.requestDuration > 0,
                            $"Q7: the request is {count} {def} at {part.settlement?.Label} (commodity {Commodities.Of(def)?.defName}, vanilla's count {TradeRequests.RequestCount(def)}, duration {part.requestDuration})");
                        // Choose rewards as the quest window does: accepting with a choice open is a vanilla error.
                        foreach (QuestPart_Choice choice in quest.PartsListForReading.OfType<QuestPart_Choice>().ToList())
                            if (choice.choices.Count > 0 && !choice.choiceUsed) choice.Choose(choice.choices[0]);
                        quest.Accept(null);
                        TradeRequestComp request = T.GetComponent<TradeRequestComp>();
                        Expect(request.ActiveRequest && request.requestThingDef == def && request.requestCount == count, "Q7: the settlement's request does not match the quest part");
                        int trader() => T.trader == null ? -1 : T.trader.StockListForReading.Where(x => x.def == def).Sum(x => x.stackCount);
                        int traderBefore = trader();
                        Caravan car = CommissionChecks.TownCaravan(T, (def, count + 1));
                        if (car == null) CommissionChecks.problems.Add("commissions: Q7: fixture: no test colonist");
                        else
                        {
                            caravans.Add(car);
                            Pawn colonist = car.PawnsListForReading[0];
                            var root = new PawnRoot { pawn = colonist, settlementId = T.ID, settlementName = T.Label, factionId = T.Faction.loadID };
                            comp.roots.Add(root);
                            undo.Add(() => comp.roots.Remove(root));
                            Action goodwill = ZeroGoodwill(T.Faction);
                            lifeT.fame = 0f;
                            lifeT.importsDaily = null;
                            CommodityDef c = Commodities.Of(def);
                            float stock = lifeT.Stock(c), recent = lifeT.recentTrade, units = Handover.Units(def, count, out _);
                            int have = Handover.Count(car, def), filled = commissionsRaised();
                            int goodwillBefore = Faction.OfPlayer.RelationWith(T.Faction).baseGoodwill;
                            int errorsBefore = AutoTest.ErrorCount;
                            object[] capture = { request, car, null };
                            HarmonyLib.AccessTools.Method(typeof(Patch_TR_Fulfill), "Prefix").Invoke(null, capture);
                            var post = HarmonyLib.AccessTools.Method(typeof(Patch_TR_Fulfill), "Postfix");
                            post.Invoke(null, post.GetParameters().Length == 2 ? new[] { request, capture[2] } : new[] { request, capture[2], false });
                            Expect(request.ActiveRequest && lifeT.Stock(c) == stock && lifeT.fame == 0f && commissionsRaised() == filled,
                                "I2: vetoed fulfillment credited the town");
                            TradeRequests.FulfillMethod.Invoke(request, new object[] { car });
                            Expect(have - Handover.Count(car, def) == count, $"Q7: the caravan gave {have - Handover.Count(car, def)} of {count}");
                            Expect(Mathf.Abs(lifeT.Stock(c) - stock - units) < 1e-3f && units > 0f && Mathf.Abs(lifeT.recentTrade - recent - units) < 1e-3f, $"Q7: the town's stock rose by {lifeT.Stock(c) - stock} and recent trade by {lifeT.recentTrade - recent} of {units}");
                            Expect(lifeT.importsDaily == null && trader() == traderBefore, $"Q7: the import flow was written or the trader's stock moved ({traderBefore} -> {trader()})");
                            Expect(Mathf.Abs(lifeT.fame - Tuning.T.questFame) < 1e-4f, $"Q7: the town's view of the colony is {lifeT.fame} after 0 (+{Tuning.T.questFame})");
                            Expect(commissionsRaised() == filled + 1 && comp.chronicle.entries.Last().worldObjectId == T.ID, "Q7: no single 'trade request filled' entry naming the town");
                            Expect(colonist.needs?.mood?.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_HomeHelped) != null, "Q7: the colonist rooted in the town has no 'helped home' memory");
                            Expect(Faction.OfPlayer.RelationWith(T.Faction).baseGoodwill - goodwillBefore >= 12, $"Q7: vanilla's goodwill was {Faction.OfPlayer.RelationWith(T.Faction).baseGoodwill - goodwillBefore} of at least 12");
                            Expect(quest.State == QuestState.EndedSuccess && !request.ActiveRequest, $"Q7: the quest is {quest.State} and the request {(request.ActiveRequest ? "still" : "no longer")} active");
                            Expect(AutoTest.ErrorCount == errorsBefore, $"Q7: {AutoTest.ErrorCount - errorsBefore} errors were logged filling the request");
                            Caravan empty = CommissionChecks.TownCaravan(T);
                            if (empty != null)
                            {
                                caravans.Add(empty);
                                stock = lifeT.Stock(c);
                                filled = commissionsRaised();
                                TradeRequests.FulfillMethod.Invoke(request, new object[] { empty });
                                Expect(lifeT.Stock(c) == stock && commissionsRaised() == filled, "Q7b: filling an inactive request with nothing in the caravan restocked the town");
                            }
                            // Vanilla's Fulfill does not re-check whether the request is live, so it takes what a caravan holds; the town
                            // still gets no receipt.
                            Caravan holding = CommissionChecks.TownCaravan(T, (def, 2));
                            if (holding != null)
                            {
                                caravans.Add(holding);
                                stock = lifeT.Stock(c);
                                filled = commissionsRaised();
                                TradeRequests.FulfillMethod.Invoke(request, new object[] { holding });
                                Expect(lifeT.Stock(c) == stock && commissionsRaised() == filled, "Q7b: filling an inactive request with goods in the caravan restocked the town");
                            }
                            goodwill();
                        }
                        if (U != null)
                        {
                            Neutral(Life(U));
                            Action goodwillU = ZeroGoodwill(U.Faction);
                            (float stock, float units, int filled) result = Synthetic(U, def, 5, 3, caravans);
                            Expect(Mathf.Abs(result.stock - result.units) < 1e-3f && result.units > 0f, $"Q7c: a request for 5 with 3 given restocked {result.stock} of {result.units}");
                            Expect(result.filled == 1, $"Q7c: {result.filled} entries for one filled request");
                            // A reward can land in the caravan before Fulfill returns (a market-value filler can be gold); the receipt
                            // covers only what the town was given.
                            Neutral(Life(U));
                            (float stock, float units, int filled) rewarded = Synthetic(U, def, 5, 5, caravans, reward: 5, quests: quests);
                            Expect(Mathf.Abs(rewarded.stock - rewarded.units) < 1e-3f && rewarded.units > 0f, $"Q7d: a request for 5 filled by 5 with 5 of the same def given back restocked {rewarded.stock} of {rewarded.units}");
                            Expect(rewarded.filled == 1, $"Q7d: {rewarded.filled} entries for one filled request with a reward of the same def");
                            goodwillU();
                        }
                        else CommissionChecks.problems.Add("commissions: Q7c: fixture: no second town with a trade request");
                    }
                    release();
                    CasesDone++;
                }

                {
                    ShortT();
                    ThingDef genDef = null;
                    int genCount = 0;
                    if (U != null)
                    {
                        Neutral(Life(U));
                        CommodityDef some = Commodities.Of(Rig.First());
                        Action goodwillU = ZeroGoodwill(U.Faction);
                        settings.questsReadWorld = false;
                        TradeRequests.LastTownIds.Clear();
                        int picks = TradeRequests.StatTownPicks, thingPicks = TradeRequests.StatThingPicks;
                        for (int i = 0; i < 60; i++) RunTown(1000 + i, out _, out _);
                        Expect(TradeRequests.StatTownPicks == picks && TradeRequests.LastTownIds.Count == 0, $"Q8: with the setting off the town pick was read ({TradeRequests.StatTownPicks - picks} picks, {TradeRequests.LastTownIds.Count} towns seen)");
                        Quest q = null;
                        Rand.PushState(8000);
                        try
                        {
                            q = QuestGen.Generate(script, TownSlate());
                        }
                        finally
                        {
                            Rand.PopState();
                        }
                        QuestPart_InitiateTradeRequest part = q?.PartsListForReading.OfType<QuestPart_InitiateTradeRequest>().FirstOrDefault();
                        Expect(part != null && TradeRequests.StatThingPicks == thingPicks, $"Q8: with the setting off a generation changed the item pick ({TradeRequests.StatThingPicks - thingPicks} picks)");
                        genDef = part?.requestedThingDef ?? Rig.First();
                        genCount = part?.requestedCount ?? 3;
                        q?.CleanupQuestParts();
                        foreach (KeyValuePair<Settlement, List<string>> kv in tags) kv.Key.questTags = kv.Value?.ToList();
                        (float stock, float units, int filled) off = Synthetic(U, genDef, genCount, genCount, caravans);
                        Expect(off.stock == 0f && off.filled == 0, $"Q8: with the setting off a fulfilment restocked {off.stock} or recorded {off.filled} entries");
                        settings.questsReadWorld = true;
                        settings.simulateEconomy = false;
                        (float stock, float units, int filled) noEconomy = Synthetic(U, genDef, genCount, genCount, caravans);
                        Expect(noEconomy.stock == 0f && noEconomy.filled == 0, $"Q8: with the economy off a fulfilment restocked {noEconomy.stock} or recorded {noEconomy.filled} entries");
                        // Back on: a request generated while off is paid like any other (no generation-time state is needed).
                        settings.simulateEconomy = true;
                        (float stock, float units, int filled) on = Synthetic(U, genDef, genCount, genCount, caravans);
                        Expect(Mathf.Abs(on.stock - on.units) < 1e-3f && on.units > 0f && on.filled == 1, $"Q8: a request generated with the setting off restocked {on.stock} of {on.units} ({on.filled} entries) once it was back on");
                        goodwillU();
                        if (some == null) CommissionChecks.problems.Add("commissions: Q8: fixture: the rig holds a thing that does not trade");
                    }
                    else CommissionChecks.problems.Add("commissions: Q8: fixture: no second town with a trade request");
                    int filledBefore = commissionsRaised(), fulfilled = TradeRequests.StatFulfilled, errorsBefore = AutoTest.ErrorCount;
                    ThingDef any = genDef ?? Rig.First();
                    // The receipt has its own gate, apart from the patch's: a direct call with the setting off does nothing.
                    if (U != null)
                    {
                        settings.questsReadWorld = false;
                        TradeRequests.Notify_Fulfilled(U, any, 3);
                        settings.questsReadWorld = true;
                        Expect(commissionsRaised() == filledBefore && TradeRequests.StatFulfilled == fulfilled && AutoTest.ErrorCount == errorsBefore, "Q8: a receipt called directly with the setting off recorded something or logged an error");
                    }
                    TradeRequests.Notify_Fulfilled(null, any, 3);
                    TradeRequests.Notify_Fulfilled(Find.AnyPlayerHomeMap?.Parent as Settlement, any, 3);
                    Expect(commissionsRaised() == filledBefore && TradeRequests.StatFulfilled == fulfilled && AutoTest.ErrorCount == errorsBefore, "Q8: a fulfilment at no town or at the colony's own settlement recorded something or logged an error");
                    CasesDone++;
                }
            }
            finally
            {
                Rig = null;
                settings.questsReadWorld = reads;
                settings.simulateEconomy = economy;
                TradeRequests.TestThrowWeight = false;
                TradeRequests.TestThrowValidator = false;
                TradeRequests.TestReach = null;
                for (int i = undo.Count - 1; i >= 0; i--) undo[i]();
                undo.Clear();
                foreach (Quest q in quests)
                {
                    if (q.State == QuestState.Ongoing) q.End(QuestEndOutcome.Unknown, sendLetter: false, playSound: false);
                    Find.QuestManager.Remove(q);
                }
                foreach (Caravan c in caravans) RoadChecks.DisposeCaravan(c);
                foreach (Letter l in Find.LetterStack.LettersListForReading.ToList()) if (!letters.Contains(l)) Find.LetterStack.RemoveLetter(l);
                foreach (KeyValuePair<Settlement, List<string>> kv in tags) kv.Key.questTags = kv.Value?.ToList();
                foreach (CommissionChecks.MarketSnap snap in snaps.Values) snap.Restore();
                TradeRequests.LastTownIds.Clear();
                TradeRequests.LastThings.Clear();
                Log.Message($"[LivingWorld:test] quests: {TradeRequests.Summary()}");
            }
        }

        /// <summary>
        /// Q9: a pick among many short towns looks for a way to a few of them only, and each town keeps the odds its weight gives it. A small pool, and a
        /// big one whose towns can all be reached, give the very town and Rand state a draw over all the weights gives.
        /// </summary>
        private static void SearchBudget(LivingWorldComponent comp, PlanetTile origin, CommodityDef star)
        {
            var pool = new List<Settlement>();
            var markets = new List<CommissionChecks.MarketSnap>();
            int tick = Find.TickManager.TicksGame, most = 0, total = 0, draws = 0;

            Settlement Draw(List<Settlement> among, int seed, bool weighAll, out (uint seed, uint iterations) rand)
            {
                Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 1); // what is known of the roads lasts one tick
                int searches = TradeRequests.StatTownSearches;
                Settlement pick = null;
                Rand.PushState(seed);
                try
                {
                    if (weighAll) among.TryRandomElementByWeight(s => TradeRequests.TownWeight(s, origin), out pick);
                    else
                    {
                        Expect(TradeRequests.BeginTowns(townNode, origin), "Q9: fixture: the town pick is not read");
                        foreach (Settlement s in among) TradeRequests.CollectTown(s);
                        pick = TradeRequests.EndTowns(among[0]);
                    }
                    rand = RandState();
                }
                finally
                {
                    Rand.PopState();
                    TradeRequests.ClearTowns();
                }
                if (weighAll) return pick;
                searches = TradeRequests.StatTownSearches - searches;
                most = Math.Max(most, searches);
                total += searches;
                draws++;
                return pick;
            }

            void Same(List<Settlement> among, string what)
            {
                most = total = draws = 0;
                int differ = 0;
                for (int i = 0; i < 40; i++)
                    if (Draw(among, 5000 + i, false, out var rand) != Draw(among, 5000 + i, true, out var randAll) || rand != randAll) differ++;
                Log.Message($"[LivingWorld:test] quests: Q9 {what}: {among.Count} short towns, {total} path searches in {draws} picks (most {most}), {differ} picks differ");
                Expect(differ == 0, $"Q9: {what}: {differ} of 40 picks or Rand states differ from a draw over all the weights");
            }

            try
            {
                foreach (CompSettlementLife life in comp.activeSettlements)
                {
                    Settlement s = life.Settlement;
                    if (pool.Count == 40) break;
                    if (!life.Active || !s.Tile.Valid || s.Tile.Layer != origin.Layer) continue;
                    markets.Add(new CommissionChecks.MarketSnap(life));
                    if (Neutral(life) && Short(life, star)) pool.Add(s);
                }
                if (pool.Count < 12)
                {
                    CommissionChecks.problems.Add($"commissions: Q9: fixture: {pool.Count} towns can be made short (need 12)");
                    return;
                }
                var far = new HashSet<Settlement>(pool.Where((s, i) => i % 2 == 1));
                TradeRequests.TestReach = s => !far.Contains(s);
                Same(pool.Take(8).ToList(), "a small pool, half of it too far");
                TradeRequests.TestReach = s => true;
                Same(pool, "a big pool in reach");
                Expect(most <= 8, $"Q9: a pick among {pool.Count} short towns in reach made {most} path searches");

                TradeRequests.TestReach = s => !far.Contains(s);
                const int rolls = 4000;
                most = total = draws = 0;
                int tooFar = 0;
                for (int i = 0; i < rolls; i++)
                    if (far.Contains(Draw(pool, 20000 + i, false, out _))) tooFar++;
                float p = far.Count / pool.Sum(s => TradeRequests.TownWeight(s, origin));
                double margin = 4 * Math.Sqrt(rolls * p * (1 - p));
                Log.Message($"[LivingWorld:test] quests: Q9 a big pool, half of it too far: {pool.Count} short towns, {total} path searches in {draws} picks (most {most}), a town too far {tooFar} times, {rolls * p:F0} by the weights");
                Expect(Math.Abs(tooFar - rolls * p) <= margin, $"Q9: a town too far was picked {tooFar} times of {rolls}, {rolls * p:F0} +- {margin:F0} by the weights");
                Expect(most <= 8, $"Q9: a pick among {pool.Count} short towns, half of them too far, made {most} path searches");

                TradeRequests.TestReach = null;
                most = total = draws = 0;
                Draw(pool, 31, false, out _);
                Log.Message($"[LivingWorld:test] quests: Q9 the real roads: {pool.Count} short towns, {total} path searches in one pick");
                Expect(most <= 8, $"Q9: a pick on the real roads made {most} path searches");
                CasesDone++;
            }
            finally
            {
                TradeRequests.TestReach = null;
                Find.TickManager.DebugSetTicksGame(tick);
                foreach (CommissionChecks.MarketSnap market in markets) market.Restore();
            }
        }

        /// <summary>A comp-fields-only request at a town filled by a caravan holding <paramref name="given"/> : the stock change, its
        /// worth for the units taken and the entries recorded; the comp is put back.</summary>
        private static (float stock, float units, int filled) Synthetic(Settlement s, ThingDef def, int asked, int given, List<Caravan> caravans, int reward = 0, List<Quest> quests = null)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            TradeRequestComp request = s.GetComponent<TradeRequestComp>();
            CompSettlementLife life = Life(s);
            (ThingDef was, int count, int expiration) = (request.requestThingDef, request.requestCount, request.expiration);
            request.requestThingDef = def;
            request.requestCount = asked;
            request.expiration = Find.TickManager.TicksGame + 1000;
            Caravan car = CommissionChecks.TownCaravan(s, (def, given));
            if (car == null) CommissionChecks.problems.Add("commissions: quests: fixture: no test colonist");
            else caravans.Add(car);
            // A quest giving <reward> of the same def when the town signals fulfilled (vanilla's order: the goods are destroyed, then the
            // signal).
            List<string> tagsWas = s.questTags?.ToList();
            if (reward > 0)
            {
                Quest rewardQuest = Quest.MakeRaw();
                rewardQuest.root = DefDatabase<QuestScriptDef>.GetNamed("TradeRequest");
                rewardQuest.SetInitiallyAccepted();
                string tag = $"Quest{rewardQuest.id}.fixture";
                var give = new QuestPart_GiveToCaravan { inSignal = tag + ".TradeRequestFulfilled" };
                var things = new List<Thing>();
                for (int left = reward; left > 0;)
                {
                    Thing t = CommissionChecks.MakeGood(def, Mathf.Min(left, def.stackLimit), QualityCategory.Normal);
                    left -= t.stackCount;
                    things.Add(t);
                }
                give.Things = things;
                rewardQuest.AddPart(give);
                Find.QuestManager.Add(rewardQuest);
                quests?.Add(rewardQuest);
                QuestUtility.AddQuestTag(ref s.questTags, tag);
            }
            try
            {
                CommodityDef c = Commodities.Of(def);
                float stock = c == null ? 0f : life.Stock(c);
                float units = Handover.Units(def, Math.Min(asked, given), out _);
                int filled = comp.chronicle.entries.Count(e => e.defName == "LW_TradeRequestFilled");
                int before = Handover.Count(car, def);
                if (car != null) TradeRequests.FulfillMethod.Invoke(request, new object[] { car });
                if (reward > 0)
                    Expect(Handover.Count(car, def) == before - Math.Min(asked, given) + reward, $"quests: fixture: the reward did not land in the caravan ({before} -> {Handover.Count(car, def)} of the {def} given, {reward} rewarded)");
                return (c == null ? 0f : life.Stock(c) - stock, units, comp.chronicle.entries.Count(e => e.defName == "LW_TradeRequestFilled") - filled);
            }
            finally
            {
                s.questTags = tagsWas;
                request.requestThingDef = was;
                request.requestCount = count;
                request.expiration = expiration;
            }
        }
    }
}
