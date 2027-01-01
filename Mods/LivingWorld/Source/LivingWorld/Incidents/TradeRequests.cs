using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Vanilla special trade requests read the world (setting <c>questsReadWorld</c>): seven patches watch vanilla's town and thing picks, so every choice
    /// stays one vanilla would have accepted, short towns weigh more in the town pick and the thing pick prefers what the town lacks most. Filling a
    /// request restocks the town like any handover; nothing is saved. Play only.
    /// </summary>
    public static class TradeRequests
    {
        public static bool Active
        {
            get
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                return comp != null && !comp.preparedForRemoval && !SimClock.InHistory && LivingWorldMod.Settings.questsReadWorld && LivingWorldMod.Settings.simulateEconomy;
            }
        }

        public static int StatTownPicks, StatTownChanged, StatThingPicks, StatThingChanged, StatFulfilled;

        /// <summary>Path searches made to learn whether a town can be reached in time.</summary>
        internal static int StatTownSearches;

        /// <summary>What the last town pick and thing pick saw, for tests (ids only under an autotest: no world object is held).</summary>
        internal static readonly List<int> LastTownIds = new List<int>();
        internal static readonly List<ThingDef> LastThings = new List<ThingDef>();
        internal static bool TestThrowWeight, TestThrowValidator;
        /// <summary>Stands in for the path search in tests: whether a town can be reached in time.</summary>
        internal static Func<Settlement, bool> TestReach;

        // ---- The two nodes (found by identity, once per process) ----

        private static HashSet<QuestNode> nodeSet;
        private static string townVar;

        /// <summary>
        /// The instances of the town and item nodes in the vanilla <c>TradeRequest</c> script. During <c>CanRun</c>'s test run the quest generator's root
        /// is not set, so node identity is the one test that holds in both paths; a script of another mod using the same classes is left alone. None
        /// found: inert, one warning.
        /// </summary>
        internal static IReadOnlyCollection<QuestNode> Nodes
        {
            get
            {
                Discover();
                return nodeSet ?? (IReadOnlyCollection<QuestNode>)Array.Empty<QuestNode>();
            }
        }

        /// <summary>The slate variable the town node stores its town in (its <c>storeAs</c>), "settlement" when it has none.</summary>
        internal static string TownVar
        {
            get
            {
                Discover();
                return townVar ?? "settlement";
            }
        }

        private static void Discover()
        {
            if (nodeSet != null) return;
            QuestScriptDef def = DefDatabase<QuestScriptDef>.GetNamedSilentFail("TradeRequest");
            if (def?.root == null) return; // defs not ready: asked again later
            var found = new HashSet<QuestNode>();
            Walk(def.root, found, new HashSet<object>(ReferenceEqualityComparer.Instance));
            string variable = null;
            foreach (QuestNode n in found)
                if (n is QuestNode_GetNearbySettlement town)
                {
                    try
                    {
                        variable = town.storeAs.GetValue(new Slate());
                    }
                    catch (Exception)
                    {
                        variable = null;
                    }
                }
            townVar = string.IsNullOrEmpty(variable) ? "settlement" : variable;
            nodeSet = found;
            if (found.Count == 0) LWLog.Warning("trade requests read the world: the TradeRequest quest script has no town or item node; the part is inert");
        }

        private static void Walk(QuestNode node, HashSet<QuestNode> found, HashSet<object> seen)
        {
            if (node == null || !seen.Add(node)) return;
            if (node is QuestNode_GetNearbySettlement || node is QuestNode_TradeRequest_GetRequestedThing) found.Add(node);
            for (Type t = node.GetType(); t != null && t != typeof(object); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (typeof(QuestNode).IsAssignableFrom(f.FieldType)) Walk((QuestNode)f.GetValue(node), found, seen);
                    else if (typeof(IEnumerable<QuestNode>).IsAssignableFrom(f.FieldType) && f.GetValue(node) is IEnumerable<QuestNode> list)
                        foreach (QuestNode child in list) Walk(child, found, seen);
                }
        }

        private static bool IsOurs(QuestNode node)
        {
            Discover();
            return nodeSet != null && node != null && nodeSet.Contains(node);
        }

        // ---- What a pick collects while vanilla's own validator runs ----

        private static readonly List<Settlement> towns = new List<Settlement>();
        private static readonly List<ThingDef> things = new List<ThingDef>();
        private static bool collectingTowns, collectingThings;
        private static PlanetTile townOrigin;
        private static Settlement itemTown;

        internal static bool CollectingTowns => collectingTowns;
        internal static bool CollectingThings => collectingThings;

        // ---- Requestable commodities ----

        private static List<CommodityDef> requestable;
        internal const string DrugsCommodity = "LW_Drugs";

        /// <summary>
        /// The non-essential commodities that at least one def vanilla's request validator accepts before it looks at the map maps to, without drugs (a DLC's
        /// serums pass the map-independent tests but almost never the map-dependent one). Built once per process. Materials stay through plasteel, uranium...
        /// </summary>
        internal static IReadOnlyCollection<CommodityDef> Requestable
        {
            get
            {
                if (requestable != null) return requestable;
                List<ThingDef> all = ThingSetMakerUtility.allGeneratableItems;
                if (all.NullOrEmpty()) return new List<CommodityDef>();
                var set = new HashSet<CommodityDef>();
                foreach (ThingDef d in all)
                    if (PassesBaseFilter(d) && Commodities.Of(d) is CommodityDef c && !c.essential && c.defName != DrugsCommodity) set.Add(c);
                requestable = new List<CommodityDef>(set);
                requestable.Sort((a, b) => a.index.CompareTo(b.index));
                return requestable;
            }
        }

        /// <summary>The part of vanilla's request validator that does not look at the map (<c>QuestNode_TradeRequest_GetRequestedThing.GlobalValidator</c>).</summary>
        internal static bool PassesBaseFilter(ThingDef td)
        {
            if (td.BaseMarketValue / td.BaseMass < 5f) return false;
            if (!td.alwaysHaulable) return false;
            CompProperties_Rottable rot = td.GetCompProperties<CompProperties_Rottable>();
            if (rot != null && rot.daysToRotStart < 10f) return false;
            if (td.ingestible != null && td.ingestible.HumanEdible) return false;
            if (td == ThingDefOf.Silver) return false;
            return td.PlayerAcquirable;
        }

        /// <summary>How short the town is of what a request could ask for: its worst price factor over <see cref="Requestable"/> (pure).</summary>
        internal static float Shortness(CompSettlementLife life)
        {
            float worst = 0f;
            foreach (CommodityDef c in Requestable) worst = Mathf.Max(worst, life.PriceFactor(c));
            return worst;
        }

        private static int feasTick = -1;
        private static PlanetTile feasOrigin = PlanetTile.Invalid;
        private static readonly Dictionary<int, bool> feasible = new Dictionary<int, bool>();

        /// <summary>Vanilla's own rule for whether a request to this town can be offered (its duration is not -1), without drawing: cached per tick and origin.</summary>
        internal static bool Feasible(PlanetTile origin, Settlement s)
        {
            PlanetTile tile = s.Tile;
            if (!origin.Valid || !tile.Valid || origin.Layer != tile.Layer || !origin.LayerDef.SurfaceTiles) return false;
            ForgetRoads(origin);
            if (feasible.TryGetValue(s.ID, out bool ok)) return ok;
            StatTownSearches++;
            ok = TestReach?.Invoke(s) ?? InTime(origin, tile);
            feasible[s.ID] = ok;
            return ok;
        }

        /// <summary>What is known of the roads from <paramref name="origin"/> lasts one tick.</summary>
        private static void ForgetRoads(PlanetTile origin)
        {
            int now = Find.TickManager.TicksGame;
            if (feasTick == now && feasOrigin.Equals(origin)) return;
            feasible.Clear();
            feasTick = now;
            feasOrigin = origin;
        }

        private static bool InTime(PlanetTile origin, PlanetTile tile)
        {
            float days = CaravanArrivalTimeEstimator.EstimatedTicksToArrive(origin, tile, null) / 60000f;
            return Mathf.CeilToInt(Mathf.Max(days + 6f, days * 1.35f)) <= SiteTuning.QuestSiteTimeoutDaysRange.max;
        }

        /// <summary>
        /// A town's weight in the town pick: 1, or 1 + <c>questTownWeight</c> x (how far its worst requestable commodity is above <c>questShortAt</c>) when the town
        /// is short and vanilla could offer a request there (<see cref="Feasible"/>: only feasible towns are up-weighted, so the later nodes fail no more often than
        /// vanilla's). Towns outside the simulation, with no active life or not short weigh 1.
        /// </summary>
        internal static float TownWeight(Settlement s, PlanetTile origin)
        {
            float w = ShortWeight(s);
            return w > 1f && Feasible(origin, s) ? w : 1f;
        }

        /// <summary>The weight a town has when it can be reached in time: no path search.</summary>
        private static float ShortWeight(Settlement s)
        {
            if (TestThrowWeight) throw new InvalidOperationException("test: failing town weight");
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            if (life == null || !life.Active) return 1f;
            float over = Shortness(life) - Tuning.T.questShortAt;
            return over > 0f ? 1f + Tuning.T.questTownWeight * over : 1f;
        }

        /// <summary>
        /// The commodity the candidates' town is shortest of (pure): among the candidates' commodities, not essential, the highest price factor above
        /// <c>questShortAt</c> (ties: the lower index); null when none is short.
        /// </summary>
        internal static CommodityDef ShortFor(CompSettlementLife life, IEnumerable<ThingDef> candidates)
        {
            CommodityDef best = null;
            float shortAt = Tuning.T.questShortAt, bestFactor = shortAt;
            foreach (ThingDef d in candidates)
            {
                CommodityDef c = Commodities.Of(d);
                if (c == null || c.essential) continue;
                float f = life.PriceFactor(c);
                if (f <= shortAt) continue;
                if (best == null || f > bestFactor || f == bestFactor && c.index < best.index)
                {
                    best = c;
                    bestFactor = f;
                }
            }
            return best;
        }

        /// <summary>The town pick of one of our nodes starts: vanilla's validator is watched from here until <see cref="EndTowns"/>.</summary>
        internal static bool BeginTowns(QuestNode node, PlanetTile origin)
        {
            if (collectingTowns || !Active || !IsOurs(node)) return false;
            towns.Clear();
            townOrigin = origin;
            collectingTowns = true;
            return true;
        }

        internal static void CollectTown(Settlement s) => towns.Add(s);

        /// <summary>
        /// Vanilla picked <paramref name="vanilla"/> among the towns its validator accepted: when one of them is short of something, draw again among those same
        /// towns by weight. No draw for no pick, a single candidate or all weights 1: Rand is then untouched.
        /// </summary>
        internal static Settlement EndTowns(Settlement vanilla)
        {
            collectingTowns = false;
            if (Testing.AutoTest.Active)
            {
                LastTownIds.Clear();
                foreach (Settlement s in towns) LastTownIds.Add(s.ID);
            }
            if (vanilla == null || towns.Count < 2) return vanilla;
            int shortTowns = 0;
            foreach (Settlement s in towns)
                if (ShortWeight(s) > 1f) shortTowns++;
            if (shortTowns > MaxSearches) return PickAmongMany(vanilla);
            bool any = false;
            foreach (Settlement s in towns)
                if (TownWeight(s, townOrigin) != 1f)
                {
                    any = true;
                    break;
                }
            if (!any) return vanilla;
            StatTownPicks++;
            Settlement pick = towns.TryRandomElementByWeight(s => TownWeight(s, townOrigin), out Settlement drawn) ? drawn : vanilla;
            if (pick != vanilla) StatTownChanged++;
            return pick;
        }

        /// <summary>The most path searches one town pick makes: in a world of many towns half of them can be short of something.</summary>
        private const int MaxSearches = 8;

        /// <summary>
        /// The draw by weight without a path search to every short town. A town is drawn as if all could be reached, and only the one drawn is looked for: when
        /// it is too far it stays with the odds of its true weight (1), else the draw is made again, knowing that. So every town keeps the odds
        /// <see cref="TownWeight"/> gives it. Vanilla's pick stands if all the towns looked for were turned down.
        /// </summary>
        private static Settlement PickAmongMany(Settlement vanilla)
        {
            StatTownPicks++;
            ForgetRoads(townOrigin);
            float Weight(Settlement s) => feasible.TryGetValue(s.ID, out bool ok) && !ok ? 1f : ShortWeight(s);
            for (int i = 0; i < MaxSearches; i++)
            {
                if (!towns.TryRandomElementByWeight(Weight, out Settlement drawn)) break;
                float w = Weight(drawn);
                if (w > 1f && !Feasible(townOrigin, drawn) && Rand.Value * w >= 1f) continue;
                if (drawn != vanilla) StatTownChanged++;
                return drawn;
            }
            return vanilla;
        }

        /// <summary>The item pick of one of our nodes starts: remembers the town it is for (the slate's town) when that is a simulated town.</summary>
        internal static bool BeginItems(QuestNode node, Slate slate)
        {
            if (itemTown != null || !Active || slate == null || !IsOurs(node) || !slate.TryGet(TownVar, out Settlement s) || s == null) return false;
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            if (life == null || !life.Active) return false;
            itemTown = s;
            return true;
        }

        internal static void EndItems()
        {
            itemTown = null;
            collectingThings = false;
            things.Clear();
        }

        /// <summary>Vanilla's thing pick starts for one of our item nodes at a simulated town: its validator is watched until <see cref="EndThings"/>.</summary>
        internal static bool BeginThings()
        {
            if (itemTown == null || collectingThings) return false;
            things.Clear();
            collectingThings = true;
            return true;
        }

        internal static void CollectThing(ThingDef d) => things.Add(d);

        /// <summary>
        /// Vanilla picked <paramref name="vanilla"/> among the things its validator accepted: when the town is short of the commodity of some of them, pick one
        /// of that commodity's (a commission good of it first), uniformly. Nothing short: vanilla's pick.
        /// </summary>
        internal static ThingDef EndThings(ThingDef vanilla)
        {
            collectingThings = false;
            LastThings.Clear();
            LastThings.AddRange(things);
            CompSettlementLife life = itemTown?.GetComponent<CompSettlementLife>();
            if (life == null) return vanilla;
            CommodityDef c = ShortFor(life, things);
            if (c == null) return vanilla;
            List<ThingDef> pool = things.FindAll(d => Commodities.Of(d) == c && c.commissionGoods.Exists(g => g.thing == d));
            if (pool.Count == 0) pool = things.FindAll(d => Commodities.Of(d) == c);
            if (pool.Count == 0) return vanilla;
            ThingDef pick = pool.RandomElement();
            StatThingPicks++;
            if (pick != vanilla) StatThingChanged++;
            return pick;
        }

        internal static void ClearTowns()
        {
            collectingTowns = false;
            towns.Clear();
        }

        internal static void ClearThings()
        {
            collectingThings = false;
            things.Clear();
        }

        /// <summary>
        /// A trade request was filled by a caravan that gave <paramref name="taken"/> of <paramref name="def"/>: the town takes them into its stores, thinks better of
        /// the colony, it is chronicled and the colonists from there are told. Vanilla's goodwill and reward are its own and untouched; the treasury pays nothing.
        /// </summary>
        internal static void Notify_Fulfilled(Settlement s, ThingDef def, int taken)
        {
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            if (!Active || life == null || !life.Active || taken <= 0) return;
            float units = Handover.Receive(life, def, taken);
            life.fame = Mathf.Clamp(life.fame + Tuning.T.questFame, -1f, 1f);
            ChronicleEventDef chronicle = LWChronicleDefOf.LW_TradeRequestFilled;
            LivingWorldComponent.Instance.chronicle.Record(chronicle, chronicle.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), s.Label.Named("TOWN"), taken.Named("COUNT"), def.label.Named("THING")).Resolve(),
                Faction.OfPlayer, s.Faction, s);
            Roots.Notify(s, HomeNews.Helped);
            if (units > 0f) MessageLines.Send("LW_TradeRequest_Restocked".Translate(s.Label.Named("TOWN"), (Commodities.Of(def)?.label ?? def.label).Named("GOOD")), s, MessageTypeDefOf.PositiveEvent);
            StatFulfilled++;
        }

        private static FieldInfo countDict;

        /// <summary>Vanilla's private <c>requestCountDict</c> (what its latest pick worked out per def), or null.</summary>
        internal static FieldInfo CountDictField => countDict ??= AccessTools.Field(typeof(QuestNode_TradeRequest_GetRequestedThing), "requestCountDict");

        /// <summary>The count vanilla worked out for a def in its latest pick.</summary>
        internal static int RequestCount(ThingDef def) => ((Dictionary<ThingDef, int>)CountDictField.GetValue(null))[def];

        // ---- The vanilla targets (resolved by name and parameter types; missing: the patch is not applied, one warning) ----

        private static readonly HashSet<string> warned = new HashSet<string>();
        private static MethodBase townPick, townValidator, itemRun, itemTestRun, thingPick, thingValidator, fulfill;
        private static bool resolved;

        internal static MethodBase TownPickMethod { get { Resolve(); return townPick; } }
        internal static MethodBase TownValidator { get { Resolve(); return townValidator; } }
        internal static MethodBase ItemRunMethod { get { Resolve(); return itemRun; } }
        internal static MethodBase ItemTestRunMethod { get { Resolve(); return itemTestRun; } }
        internal static MethodBase ThingPickMethod { get { Resolve(); return thingPick; } }
        internal static MethodBase ThingValidator { get { Resolve(); return thingValidator; } }
        internal static MethodBase FulfillMethod { get { Resolve(); return fulfill; } }

        private static void Resolve()
        {
            if (resolved) return;
            resolved = true;
            townPick = AccessTools.Method(typeof(QuestNode_GetNearbySettlement), "RandomNearbyTradeableSettlement", new[] { typeof(PlanetTile), typeof(Slate) });
            townValidator = Local(typeof(QuestNode_GetNearbySettlement), "<RandomNearbyTradeableSettlement>g__Validator", typeof(Settlement));
            itemRun = AccessTools.Method(typeof(QuestNode_TradeRequest_GetRequestedThing), "RunInt", Type.EmptyTypes);
            itemTestRun = AccessTools.Method(typeof(QuestNode_TradeRequest_GetRequestedThing), "TestRunInt", new[] { typeof(Slate) });
            thingPick = AccessTools.Method(typeof(QuestNode_TradeRequest_GetRequestedThing), "TryFindRandomRequestedThingDef",
                new[] { typeof(Map), typeof(ThingDef).MakeByRefType(), typeof(int).MakeByRefType(), typeof(List<ThingDef>) });
            thingValidator = Local(typeof(QuestNode_TradeRequest_GetRequestedThing), "<TryFindRandomRequestedThingDef>g__GlobalValidator", typeof(ThingDef));
            fulfill = AccessTools.Method(typeof(TradeRequestComp), "Fulfill", new[] { typeof(Caravan) });
        }

        /// <summary>A local function the compiler moved into a nested closure type: the method whose name starts with <paramref name="prefix"/> and has the one parameter.</summary>
        private static MethodBase Local(Type owner, string prefix, Type parameter)
        {
            foreach (Type nested in owner.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
                foreach (MethodInfo m in nested.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    ParameterInfo[] ps = m.GetParameters();
                    if (m.Name.StartsWith(prefix, StringComparison.Ordinal) && ps.Length == 1 && ps[0].ParameterType == parameter) return m;
                }
            return null;
        }

        /// <summary>Prepare of a patch class: its target, or false with one warning.</summary>
        internal static bool Prepared(MemberInfo target, string what)
        {
            if (target != null) return true;
            if (warned.Add(what)) LWLog.Warning($"trade requests read the world: {what} was not found in this game version; that patch is not applied");
            return false;
        }

        /// <summary>One metrics line: town picks and changes, thing picks and changes, requests filled, nodes found.</summary>
        public static string Summary()
        {
            if (LivingWorldComponent.Instance == null || !LivingWorldMod.Settings.questsReadWorld || !LivingWorldMod.Settings.simulateEconomy) return "quests off";
            return $"quests towns={StatTownPicks}/{StatTownChanged} things={StatThingPicks}/{StatThingChanged} fulfilled={StatFulfilled} nodes={nodeSet?.Count ?? 0}";
        }
    }

    // ---- The seven patches. Every call into our part is guarded: a failure logs one error and leaves vanilla's values. ----

    [HarmonyPatch]
    internal static class Patch_TR_TownPick
    {
        static bool Prepare() => TradeRequests.Prepared(TradeRequests.TownPickMethod, "QuestNode_GetNearbySettlement.RandomNearbyTradeableSettlement");
        static MethodBase TargetMethod() => TradeRequests.TownPickMethod;

        static void Prefix(QuestNode_GetNearbySettlement __instance, PlanetTile originTile, out bool __state)
        {
            __state = false;
            if (!TradeRequests.Active) return;
            try
            {
                __state = TradeRequests.BeginTowns(__instance, originTile);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: the town pick failed to start: " + e, 0x51A701);
            }
        }

        static void Postfix(bool __state, ref Settlement __result)
        {
            if (!__state) return;
            try
            {
                __result = TradeRequests.EndTowns(__result);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: the town pick failed, vanilla's town is kept: " + e, 0x51A702);
            }
        }

        static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) TradeRequests.ClearTowns();
            return __exception;
        }
    }

    [HarmonyPatch]
    internal static class Patch_TR_TownValidator
    {
        static bool Prepare() => TradeRequests.Prepared(TradeRequests.TownValidator, "the town validator of QuestNode_GetNearbySettlement");
        static MethodBase TargetMethod() => TradeRequests.TownValidator;

        static void Postfix(Settlement settlement, bool __result)
        {
            if (settlement == null || !TradeRequests.CollectingTowns) return;
            try
            {
                if (__result) TradeRequests.CollectTown(settlement);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: collecting a town failed: " + e, 0x51A703);
            }
            // Test seam: stands in for any failure of vanilla's or a third party's selector while it is being watched.
            if (TradeRequests.TestThrowValidator) throw new InvalidOperationException("test: failing town validator");
        }
    }

    [HarmonyPatch]
    internal static class Patch_TR_ItemRun
    {
        static bool Prepare() => TradeRequests.Prepared(TradeRequests.ItemRunMethod, "QuestNode_TradeRequest_GetRequestedThing.RunInt");
        static MethodBase TargetMethod() => TradeRequests.ItemRunMethod;

        static void Prefix(QuestNode_TradeRequest_GetRequestedThing __instance, out bool __state)
        {
            __state = false;
            if (!TradeRequests.Active) return;
            try
            {
                __state = TradeRequests.BeginItems(__instance, QuestGen.slate);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: the item pick failed to start: " + e, 0x51A704);
            }
        }

        static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) TradeRequests.EndItems();
            return __exception;
        }
    }

    [HarmonyPatch]
    internal static class Patch_TR_ItemTestRun
    {
        static bool Prepare() => TradeRequests.Prepared(TradeRequests.ItemTestRunMethod, "QuestNode_TradeRequest_GetRequestedThing.TestRunInt");
        static MethodBase TargetMethod() => TradeRequests.ItemTestRunMethod;

        static void Prefix(QuestNode_TradeRequest_GetRequestedThing __instance, Slate slate, out bool __state)
        {
            __state = false;
            if (!TradeRequests.Active) return;
            try
            {
                __state = TradeRequests.BeginItems(__instance, slate);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: the item pick failed to start: " + e, 0x51A705);
            }
        }

        static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) TradeRequests.EndItems();
            return __exception;
        }
    }

    [HarmonyPatch]
    internal static class Patch_TR_ThingPick
    {
        static bool Prepare() => TradeRequests.Prepared(TradeRequests.ThingPickMethod, "QuestNode_TradeRequest_GetRequestedThing.TryFindRandomRequestedThingDef")
                                 && TradeRequests.Prepared(TradeRequests.CountDictField, "QuestNode_TradeRequest_GetRequestedThing.requestCountDict");
        static MethodBase TargetMethod() => TradeRequests.ThingPickMethod;

        static void Prefix(out bool __state)
        {
            __state = false;
            try
            {
                __state = TradeRequests.BeginThings();
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: the thing pick failed to start: " + e, 0x51A706);
            }
        }

        // Vanilla's values are assigned only after both of ours succeeded.
        static void Postfix(bool __state, bool __result, ref ThingDef thingDef, ref int count)
        {
            if (!__state || !__result) return;
            try
            {
                ThingDef picked = TradeRequests.EndThings(thingDef);
                if (picked == thingDef) return;
                int pickedCount = TradeRequests.RequestCount(picked);
                thingDef = picked;
                count = pickedCount;
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: the thing pick failed, vanilla's thing is kept: " + e, 0x51A707);
            }
        }

        static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) TradeRequests.ClearThings();
            return __exception;
        }
    }

    [HarmonyPatch]
    internal static class Patch_TR_ThingValidator
    {
        static bool Prepare() => TradeRequests.Prepared(TradeRequests.ThingValidator, "the thing validator of QuestNode_TradeRequest_GetRequestedThing");
        static MethodBase TargetMethod() => TradeRequests.ThingValidator;

        static void Postfix(ThingDef td, bool __result)
        {
            if (!__result || !TradeRequests.CollectingThings) return;
            try
            {
                TradeRequests.CollectThing(td);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: collecting a thing failed: " + e, 0x51A708);
            }
        }
    }

    [HarmonyPatch]
    internal static class Patch_TR_Fulfill
    {
        static bool Prepare() => TradeRequests.Prepared(TradeRequests.FulfillMethod, "TradeRequestComp.Fulfill");
        static MethodBase TargetMethod() => TradeRequests.FulfillMethod;

        // What the request was and what the caravan could give before vanilla took it: vanilla takes up to the count of what it can give, without asking again,
        // and its quest rewards (given into the same caravan before Fulfill returns) may hold the same def, so the amount is worked out here and not from the inventory after.
        static void Prefix(TradeRequestComp __instance, Caravan caravan, out (bool active, ThingDef def, int taken) __state)
        {
            __state = default;
            if (!TradeRequests.Active) return;
            try
            {
                __state = (__instance.ActiveRequest, __instance.requestThingDef, Math.Min(__instance.requestCount, Handover.Count(caravan, __instance.requestThingDef, tradeRequest: true)));
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: reading a request to fill failed: " + e, 0x51A709);
            }
        }

        static void Postfix(TradeRequestComp __instance, (bool active, ThingDef def, int taken) __state, bool __runOriginal)
        {
            if (!__runOriginal || !__state.active || __instance.ActiveRequest || !TradeRequests.Active) return;
            try
            {
                TradeRequests.Notify_Fulfilled(__instance.parent as Settlement, __state.def, __state.taken);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("trade requests: restocking the town failed: " + e, 0x51A70A);
            }
        }
    }
}
