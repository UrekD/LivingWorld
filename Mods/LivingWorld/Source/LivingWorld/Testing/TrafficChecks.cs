using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>World traffic: the per-kind metrics line on every plan and, in plan "traffic", the visit, gate and budget fixtures with
/// pinned settings.</summary>
internal static class TrafficChecks
{
    private const string Plan = "traffic";
    private static readonly List<string> Problems = new();
    private static int livePeak, midTripId = -1;
    private static int midTripOrigin, midTripDestination;
    /// <summary>A pair record and the world-wide Chronicle counters written just before the save: they must be the same after the
    /// reload.</summary>
    private const long SavedPairKey = -9100;
    private static bool savedMarks;
    private static (int quarter, int count) chronBeforeMarks;
    private static int warsBase = -1, alliancesBase;
    private static float goodwillBase;

    internal static void Register()
    {
        AutoTest.DailyMetrics.Add(MetricsLine);
        AutoTest.Hourly.Add(() => livePeak = Math.Max(livePeak, WorldParty.All.Count));
        // LIVINGWORLD_FORCE_PARTIES=N keeps N NPC visits live for the stress cost probe; in memory only, never in a save.
        if (int.TryParse(Environment.GetEnvironmentVariable("LIVINGWORLD_FORCE_PARTIES"), out int forced) && forced > 0) AutoTest.Hourly.Add(() => KeepLive(forced));
        if (AutoTest.Plan != Plan) return;
        AutoTest.BeforeSave.Add(LaunchMidTrip);
        AutoTest.AfterReload.Add(RunAll);
        AutoTest.Checks.Add(() => Problems);
    }

    private static int Live(PartyKindDef kind) => kind != null ? WorldParty.All.Count(p => p.kind == kind) : 0;

    private static int Launched(PartyKindDef kind) => kind != null && WorldParty.StatLaunchedBy.TryGetValue(kind.defName, out int n) ? n : 0;

    private static readonly List<(CompSettlementLife a, CompSettlementLife b)> forcedPairs = new();
    private static int forcedNext;

    private static void KeepLive(int target)
    {
        LivingWorldComponent comp = Comp;
        if (comp == null || SimClock.InHistory) return;
        if (forcedPairs.Count == 0)
            foreach (CompSettlementLife x in comp.activeSettlements)
            {
                foreach (CompSettlementLife y in comp.activeSettlements)
                    if (x != y && x.Settlement.Faction == y.Settlement.Faction && Usable(x) && Usable(y)
                        && Find.WorldGrid.ApproxDistanceInTiles(x.Settlement.Tile, y.Settlement.Tile) is >= 3f and <= 12f && Find.WorldReachability.CanReach(x.Settlement.Tile, y.Settlement.Tile))
                    {
                        forcedPairs.Add((x, y));
                        break;
                    }
                if (forcedPairs.Count >= 300) break;
            }
        for (int n = WorldParty.All.Count; n < target && forcedPairs.Count > 0; n++)
        {
            (CompSettlementLife a, CompSettlementLife b) = forcedPairs[forcedNext++ % forcedPairs.Count];
            if (a.Active && b.Active) NpcVisits.Launch(a, b);
        }
    }

    private static readonly System.Diagnostics.Stopwatch tickClock = System.Diagnostics.Stopwatch.StartNew();
    private static int lastTick = -1;
    private static double lastClockMs;

    private static string MetricsLine()
    {
        int tick = Find.TickManager.TicksGame;
        double nowMs = tickClock.Elapsed.TotalMilliseconds;
        double tickMs = lastTick >= 0 && tick > lastTick ? (nowMs - lastClockMs) / (tick - lastTick) : 0d;
        (lastTick, lastClockMs) = (tick, nowMs);
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp == null) return null;
        livePeak = Math.Max(livePeak, WorldParty.All.Count);
        int npc = WorldParty.All.Count(NpcVisits.Is), visitors = Live(LWPartyDefOf.LW_Visitors);
        List<FactionState> states = comp.factionStates.Where(f => f.faction != null && f.settlements.Count > 0).ToList();
        float treasury = states.Count == 0 ? 0f : states.Average(f => f.treasury);
        float roadTraffic = comp.roadState?.traffic.Values.Sum() ?? 0f;
        LivingWorldSettings s = LivingWorldMod.Settings;
        (int wars, int alliances, float goodwill, float tradeDrift) = Politics(comp, states);
        return $"traffic level={s.worldTraffic} npcVisitors={s.npcVisitors} live={WorldParty.All.Count} peak={livePeak} cap={s.maxParties} merchants={Live(LWPartyDefOf.LW_Merchants)} warbands={Live(LWPartyDefOf.LW_WarBand)} raidParties={Live(LWPartyDefOf.LW_RaidingParty)} " +
               $"envoys={Live(LWPartyDefOf.LW_Envoy)} settlers={Live(LWPartyDefOf.LW_Settlers)} tribute={Live(LWPartyDefOf.LW_Tribute)} visitorsNpc={npc} visitorsPlayer={visitors - npc} " +
               $"launched{{merchants={Launched(LWPartyDefOf.LW_Merchants)} warbands={Launched(LWPartyDefOf.LW_WarBand)} raidParties={Launched(LWPartyDefOf.LW_RaidingParty)} envoys={Launched(LWPartyDefOf.LW_Envoy)} settlers={Launched(LWPartyDefOf.LW_Settlers)} " +
               $"tribute={Launched(LWPartyDefOf.LW_Tribute)} visitors={Launched(LWPartyDefOf.LW_Visitors)} npcVisits={NpcVisits.StatLaunched}}} visitRolls={NpcVisits.StatRolls} visitNoDest={NpcVisits.StatNoDestination}(self/inactive={NpcVisits.StatRejectedNear} notFriendly={NpcVisits.StatRejectedFriend} pairFull={NpcVisits.StatRejectedFull} unreachable={NpcVisits.StatRejectedReach}) " +
               $"stopColony={NextStop.StatColonyPicked}/{NextStop.StatColonyTries} stopTries={NextStop.StatTries} stopPicked={NextStop.StatPicked} stopNear={NextStop.StatInRange} " +
               $"stopRejected(inactive={NextStop.StatRejectedInactive} ownHome={NextStop.StatRejectedOwnHome} cameFrom={NextStop.StatRejectedCameFrom} notFriendly={NextStop.StatRejectedFriend} pairFull={NextStop.StatRejectedFull} protected={NextStop.StatRejectedProtected} unreachable={NextStop.StatRejectedReach} tooFar={NextStop.StatRejectedFar}) " +
               $"arrivedNpc={NpcVisits.StatArrived} counted={NpcVisits.StatCounted} chronicled={NpcVisits.StatChronicled} merchantsSent={Trade.StatLaunched} skippedFull={Trade.StatSkippedFull} pathStops={WorldParty.StatPathBudgetStops} pathQueuePeak={WorldParty.StatPathQueuePeak} " +
               $"pathMsPeak={WorldParty.StatPathMsPeak:F2} treasuryAvg={treasury:F0} roadTraffic={roadTraffic:F0} towns={comp.activeSettlements.Count} wars={wars} alliances={alliances} goodwillMean={goodwill:F2}(start {goodwillBase:F2}) tradeDrift={tradeDrift:F4} tickMs={tickMs:F3} tradeMs={comp.LastTradeSectionMs:F2} dailyMs={comp.lastDailyMs:F2}";
    }

    /// <summary>Wars and alliances since the first metrics line, the mean daily goodwill drift the trade links give, and the mean
    /// goodwill over town-owning faction pairs.</summary>
    private static (int wars, int alliances, float goodwill, float tradeDrift) Politics(LivingWorldComponent comp, List<FactionState> states)
    {
        // Both war-start defs count: a declaration and a neutral start are both a war begun (the field stays `wars=`).
        int wars = comp.chronicle.entries.Count(e => e.defName is "LW_WarDeclared" or "LW_WarBegan"), alliances = comp.chronicle.entries.Count(e => e.defName == "LW_AllianceFormed");
        float sum = 0f, drift = 0f;
        int pairs = 0;
        for (int i = 0; i < states.Count; i++)
            for (int j = i + 1; j < states.Count; j++)
            {
                Faction a = states[i].faction, b = states[j].faction;
                if (a.IsPlayer || b.IsPlayer || a.def.permanentEnemy || b.def.permanentEnemy) continue;
                sum += a.GoodwillWith(b);
                drift += Mathf.Min(0.5f, Diplomacy.TradeBetween(comp, a, b) / 2000f);
                pairs++;
            }
        float mean = pairs == 0 ? 0f : sum / pairs;
        if (warsBase < 0)
        {
            (warsBase, alliancesBase, goodwillBase) = (wars, alliances, mean);
            return (0, 0, mean, pairs == 0 ? 0f : drift / pairs);
        }
        return (wars - warsBase, alliances - alliancesBase, mean, pairs == 0 ? 0f : drift / pairs);
    }

    private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Skip(string reason) => throw new InvalidOperationException("SKIP " + reason);

    private static ulong RandState() => Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>();

    private static void Kill(WorldParty p)
    {
        if (p != null && !p.Destroyed) p.Destroy();
    }

    /// <summary>The settings and tuning this plan changes, restored when disposed.</summary>
    private sealed class Pins : IDisposable
    {
        private readonly LivingWorldSettings s = LivingWorldMod.Stored;
        private readonly (bool parties, bool economy, bool visitors, WorldTraffic level, int cap, bool roads) saved;
        private readonly (float chance, int factionCap, float goodwill, int pairCap, int chronicleCap) tuning;
        private readonly float nextStopChance;

        internal Pins(WorldTraffic level)
        {
            saved = (s.worldParties, s.simulateEconomy, s.npcVisitors, s.worldTraffic, s.maxParties, s.roads);
            LivingWorldTuningDef t = Tuning.T;
            nextStopChance = t.nextStopChance;
            t.nextStopChance = 0f;
            tuning = (t.npcVisitorChance, t.npcVisitorFactionCap, t.npcVisitorGoodwill, t.npcVisitorPairCap, t.npcVisitorChronicleCap);
            (s.worldParties, s.simulateEconomy, s.npcVisitors, s.worldTraffic, s.maxParties, s.roads) = (true, true, true, level, 300, true);
        }

        internal LivingWorldSettings S => s;

        public void Dispose()
        {
            (s.worldParties, s.simulateEconomy, s.npcVisitors, s.worldTraffic, s.maxParties, s.roads) = saved;
            LivingWorldTuningDef t = Tuning.T;
            t.nextStopChance = nextStopChance;
            (t.npcVisitorChance, t.npcVisitorFactionCap, t.npcVisitorGoodwill, t.npcVisitorPairCap, t.npcVisitorChronicleCap) = tuning;
        }
    }

    private static bool Usable(CompSettlementLife s) => s != null && s.Active && s.Settlement.Faction != null && !s.Settlement.Faction.IsPlayer;

    /// <summary>Two active towns, between minTiles and maxTiles apart, of one faction or of two friendly (not hostile) ones, reachable from
    /// each other.</summary>
    private static bool FindPair(bool sameFaction, float minTiles, float maxTiles, bool reachable, out CompSettlementLife a, out CompSettlementLife b, Func<CompSettlementLife, CompSettlementLife, bool> accept = null)
    {
        LivingWorldComponent comp = Comp;
        foreach (CompSettlementLife x in comp.activeSettlements)
        {
            if (!Usable(x)) continue;
            foreach (CompSettlementLife y in comp.activeSettlements)
            {
                if (x == y || !Usable(y)) continue;
                Faction f = x.Settlement.Faction, g = y.Settlement.Faction;
                if (sameFaction ? f != g : f == g || f.def.permanentEnemy || g.def.permanentEnemy || Roads.Hostile(comp, f, g)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(x.Settlement.Tile, y.Settlement.Tile);
                if (d < minTiles || d > maxTiles) continue;
                if (reachable && !Find.WorldReachability.CanReach(x.Settlement.Tile, y.Settlement.Tile)) continue;
                if (accept != null && !accept(x, y)) continue;
                (a, b) = (x, y);
                return true;
            }
        }
        (a, b) = (null, null);
        return false;
    }

    private static void LaunchMidTrip()
    {
        midTripId = -1;
        savedMarks = false;
        if (Comp != null)
        {
            LivingWorldComponent comp = Comp;
            chronBeforeMarks = (comp.npcVisitChronicleQuarter, comp.npcVisitChronicleCount);
            comp.npcVisits.RemoveAll(v => v.key == SavedPairKey);
            comp.npcVisits.Add(new NpcVisitPair { key = SavedPairKey, quarter = NpcVisits.Quarter, arrivals = 2, chronicled = true });
            (comp.npcVisitChronicleQuarter, comp.npcVisitChronicleCount) = (NpcVisits.Quarter, 2);
            savedMarks = true;
        }
        if (Comp == null || !FindPair(true, 3f, 12f, true, out CompSettlementLife a, out CompSettlementLife b)) return;
        WorldParty p = NpcVisits.Launch(a, b);
        if (p == null) return;
        midTripId = p.ID;
        midTripOrigin = a.Settlement.ID;
        midTripDestination = b.Settlement.ID;
        Log.Message($"[LivingWorld:test] {Plan}: travellers {p.ID} launched before the save ({a.Settlement.Label} to {b.Settlement.Label})");
    }

    /// <summary>The party stands on its goal tile and takes its next tick, which is its arrival (its path is made again first).</summary>
    private static void ArriveAt(WorldParty p, Settlement town)
    {
        p.Retarget(town);
        p.Tile = town.Tile;
        p.StepForTest();
    }

    private static void RunAll()
    {
        var cases = new (string name, Action check)[]
        {
            ("save: visit flag, route, pair record and Chronicle counters survive", CheckSaved),
            ("visit lifecycle on a fresh party: arrival, return, no leak", CheckLifecycle),
            ("arrival re-validation: a pair gone hostile mid-trip gets nothing", CheckRevalidation),
            ("trade-link credit is divided by the level, the rest of a delivery is not", CheckTradeCredit),
            ("gates launch nothing and draw no Rand", CheckGates),
            ("peaceful budget: merchants and visitors stop, war bands keep the slice", CheckBudget),
            ("level multiplier: monotonic, Normal equals the old roll, visits do not saturate", CheckMultiplier),
            ("inert at Normal with visitors off: the day's deals and Rand draws equal the pre-traffic rule", CheckInertNormal),
            ("party cap: a typed value above 300 survives the slider and the save", CheckCapEntry),
            ("road range: linked pair trades at 19 tiles, unlinked does not, gated by level and history", CheckRoadRange),
            ("road range: towns joined through a third one trade", CheckRoadChain),
            ("a buyer no one can walk to does not block the next best one", CheckUnreachable),
            ("pair cap, goodwill, Chronicle, pruning", CheckEffects),
            ("faith cap shared with trade holds", CheckFaithCap),
            ("fault: path budget exhausted", CheckPathBudget),
            ("fault: destination lost mid-trip", CheckDestinationLost),
            ("fault: faith entry throws", CheckFaithFault),
            ("reads draw no Rand", CheckReads),
        };
        int skipped = 0;
        foreach ((string name, Action check) in cases)
        {
            string result = null;
            try
            {
                check();
                Log.Message($"[LivingWorld:test] {Plan} {name}: PASS");
            }
            catch (InvalidOperationException e)
            {
                result = e.Message.StartsWith("SKIP ") ? e.Message : "FAIL " + e.Message;
                Log.Message($"[LivingWorld:test] {Plan} {name}: {result}");
            }
            catch (Exception e)
            {
                result = $"FAIL {e.GetType().Name}: {e.Message} {e.StackTrace}";
                Log.Message($"[LivingWorld:test] {Plan} {name}: {result}");
            }
            if (result == null) continue;
            Problems.Add($"{Plan} {name}: {result}");
            if (result.StartsWith("SKIP ")) skipped++;
        }
        Log.Message($"[LivingWorld:test] {Plan} required={cases.Length} executed={cases.Length - skipped} skipped={skipped}");
    }

    /// <summary>The travellers launched before the save, checked after the reload; with no party launched the case says SKIP, never
    /// PASS.</summary>
    private static void CheckSaved()
    {
        LivingWorldComponent comp = Comp;
        if (!savedMarks) Skip("the save hook did not run in this plan");
        try
        {
            NpcVisitPair pair = NpcVisits.PairRecord(comp, SavedPairKey);
            Expect(pair != null && pair.arrivals == 2 && pair.chronicled && pair.quarter == NpcVisits.Quarter, "the pair record did not survive the save");
            Expect(comp.npcVisitChronicleQuarter == NpcVisits.Quarter && comp.npcVisitChronicleCount == 2, "the world-wide Chronicle counters did not survive the save");
        }
        finally
        {
            comp.npcVisits.RemoveAll(v => v.key == SavedPairKey);
            (comp.npcVisitChronicleQuarter, comp.npcVisitChronicleCount) = chronBeforeMarks;
            savedMarks = false;
        }
        if (midTripId < 0) Skip("no party could be launched before the save (no pair of towns of one faction within 12 tiles, or the launch failed): the party's flag was not checked across the save");
        WorldParty p = WorldParty.All.FirstOrDefault(x => x.ID == midTripId);
        Expect(p != null, "the travellers launched before the save are gone after the reload");
        Expect(NpcVisits.Is(p) && p.kind == LWPartyDefOf.LW_Visitors && p.phase == PartyPhase.Outbound, "the reloaded travellers lost their flag, kind or phase");
        Expect(p.originId == midTripOrigin && p.destinationId == midTripDestination, "the reloaded travellers lost their origin or destination");
        using var pins = new Pins(WorldTraffic.Normal);
        RunLifecycle(p, WorldParty.All.Count - 1);
    }

    private static void CheckLifecycle()
    {
        if (!FindPair(true, 3f, 12f, true, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of one faction within 12 tiles");
        int baseline = WorldParty.All.Count;
        using var pins = new Pins(WorldTraffic.Normal);
        WorldParty p = NpcVisits.Launch(a, b);
        Expect(p != null, "NpcVisits.Launch made no party");
        RunLifecycle(p, baseline);
    }

    private static void RunLifecycle(WorldParty p, int baseline)
    {
        try
        {
            Settlement dest = (Settlement)p.Destination, home = p.Origin;
            Expect(dest != null && home != null, "travellers without a destination or a home");
            p.StepForTest();
            Expect(!p.NeedsPathForTest, "the travellers got no path to a reachable town");
            int arrived = NpcVisits.StatArrived;
            ArriveAt(p, dest);
            Expect(NpcVisits.StatArrived == arrived + 1, "the arrival at the town did not reach NpcVisits.Arrived");
            Expect(!p.Destroyed && p.phase == PartyPhase.Returning, "travellers did not turn home after the visit");
            p.Tile = home.Tile;
            for (int i = 0; i < 4 && !p.Destroyed; i++) p.StepForTest();
            Expect(p.Destroyed, "travellers never finished the way home");
            Expect(WorldParty.All.Count == baseline, $"parties leaked: {WorldParty.All.Count} live, {baseline} before");
        }
        finally { Kill(p); }
    }

    /// <summary>The pair went hostile mid-road: arrival re-checks the relation, so nothing counts and they turn home; a control arrival
    /// without the flip must count first.</summary>
    private static void CheckRevalidation()
    {
        LivingWorldComponent comp = Comp;
        if (!FindPair(false, 1f, 12f, true, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of friendly factions within 12 tiles");
        Faction f = a.Settlement.Faction, g = b.Settlement.Faction;
        using var pins = new Pins(WorldTraffic.Normal);
        LivingWorldTuningDef t = Tuning.T;
        if (t.npcVisitorPairCap < 2) Skip("the pair cap is below 2: no room for a control arrival and the test arrival");
        FactionRelation rel = f.RelationWith(g);
        FactionRelationKind kind = rel.kind;
        long key = Roads.PairKey(f.loadID, g.loadID);
        var oldPair = comp.npcVisits.FirstOrDefault(v => v.key == key);
        comp.npcVisits.RemoveAll(v => v.key == key);
        (int chronQuarter, int chronCount) = (comp.npcVisitChronicleQuarter, comp.npcVisitChronicleCount);
        comp.npcVisitChronicleQuarter = NpcVisits.Quarter;
        comp.npcVisitChronicleCount = 0;
        int start = f.GoodwillWith(g);
        if (start < 30) f.TryAffectGoodwillWith(g, 30 - start, canSendMessage: false, canSendHostilityLetter: false);
        WorldParty control = null, p = null;
        try
        {
            Expect(NpcVisits.Friendly(comp, f, g), "the pair is not friendly after raising goodwill: the case has no precondition");
            control = NpcVisits.Launch(a, b);
            Expect(control != null, "no control party");
            int counted0 = NpcVisits.StatCounted;
            ArriveAt(control, b.Settlement);
            Expect(NpcVisits.StatCounted == counted0 + 1 && (NpcVisits.PairRecord(comp, key)?.arrivals ?? 0) == 1, "the control arrival at a friendly pair did not count: the case cannot tell a re-check from an early return");
            Kill(control);

            p = NpcVisits.Launch(a, b);
            Expect(p != null, "no party");
            int arrivals0 = NpcVisits.PairRecord(comp, key).arrivals, counted1 = NpcVisits.StatCounted, gw0 = f.GoodwillWith(g);
            float asked0 = NpcVisits.StatGoodwillAsked;
            Expect(arrivals0 < t.npcVisitorPairCap, "the pair is at its cap before the flip");
            rel.kind = FactionRelationKind.Hostile;
            Expect(!NpcVisits.Friendly(comp, f, g), "the pair is still friendly after the flip");
            ArriveAt(p, b.Settlement);
            Expect(NpcVisits.StatCounted == counted1, "an arrival at a town of a hostile faction counted");
            Expect(NpcVisits.PairRecord(comp, key).arrivals == arrivals0 && NpcVisits.StatGoodwillAsked == asked0 && f.GoodwillWith(g) == gw0, "an arrival at a town of a hostile faction moved goodwill or the pair record");
            Expect(!p.Destroyed && p.phase == PartyPhase.Returning, "travellers did not turn home after a visit that counted for nothing");
        }
        finally
        {
            rel.kind = kind;
            Kill(control);
            Kill(p);
            comp.npcVisits.RemoveAll(v => v.key == key);
            if (oldPair != null) comp.npcVisits.Add(oldPair);
            (comp.npcVisitChronicleQuarter, comp.npcVisitChronicleCount) = (chronQuarter, chronCount);
            int back = start - f.GoodwillWith(g);
            if (back != 0) f.TryAffectGoodwillWith(g, back, canSendMessage: false, canSendHostilityLetter: false);
        }
    }

    /// <summary>The trade-link credit of a delivery is divided by the level's factor (politics stay as at Normal); everything else a
    /// delivery does is the same at every level.</summary>
    private static void CheckTradeCredit()
    {
        LivingWorldComponent comp = Comp;
        if (!FindPair(false, 1f, 14f, false, out CompSettlementLife seller, out CompSettlementLife buyer)) Skip("no town pair for a delivery");
        Faction f = seller.Settlement.Faction, g = buyer.Settlement.Faction;
        using var pins = new Pins(WorldTraffic.Normal);
        CommodityDef good = Commodities.All[0];
        const float amount = 8f;
        float stock0 = buyer.stock[good.index], recent0 = buyer.recentTrade;
        var linkBefore = comp.tradeLinks.Select(v => (v.a, v.b, v.value)).ToList();
        try
        {
            var seen = new List<(float credit, float stock, float recent, float profit, float expected)>();
            foreach (WorldTraffic level in new[] { WorldTraffic.Normal, WorldTraffic.Busy, WorldTraffic.Quiet })
            {
                pins.S.worldTraffic = level;
                float link = Diplomacy.TradeBetween(comp, f, g), stock = buyer.stock[good.index], recent = buyer.recentTrade;
                // The expectation is read before the delivery because each delivery moves the buyer's price.
                float expected = amount * Mathf.Max(0.1f, buyer.PriceFactor(good) - 0.8f);
                Trade.Deliver(comp, seller.Settlement, buyer, good.index, amount, out float profit);
                seen.Add((Diplomacy.TradeBetween(comp, f, g) - link, buyer.stock[good.index] - stock, buyer.recentTrade - recent, profit, expected));
            }
            const float eps = 0.001f;
            Expect(Math.Abs(seen[0].credit - amount) < eps, $"Normal credited {seen[0].credit} trade-link for {amount} delivered");
            Expect(Math.Abs(seen[1].credit - amount / 2f) < eps, $"Busy credited {seen[1].credit}, not {amount / 2f}");
            Expect(Math.Abs(seen[2].credit - amount * 2f) < eps, $"Quiet credited {seen[2].credit}, not {amount * 2f}");
            Expect(seen.All(x => Math.Abs(x.stock - amount) < eps && Math.Abs(x.recent - amount) < eps && Math.Abs(x.profit - x.expected) < eps), "stock, recent trade or profit of a delivery differ between levels");
        }
        finally
        {
            buyer.stock[good.index] = stock0;
            buyer.recentTrade = recent0;
            comp.tradeLinks.Clear();
            foreach (var (a, b, value) in linkBefore) comp.tradeLinks.Add(new PairValue { a = a, b = b, value = value });
        }
    }

    private static void CheckGates()
    {
        LivingWorldComponent comp = Comp;
        using var pins = new Pins(WorldTraffic.Bustling);
        LivingWorldSettings s = pins.S;
        LivingWorldTuningDef t = Tuning.T;
        t.npcVisitorChance = 1000f;
        var before = new HashSet<WorldParty>(WorldParty.All);
        void Clean()
        {
            foreach (WorldParty p in WorldParty.All.ToList())
                if (!before.Contains(p)) Kill(p);
        }
        SimClock.State clock0 = SimClock.Save();
        try
        {
            // The control proves open gates launch, so the closed gates below are not vacuous.
            int l0 = NpcVisits.StatLaunched;
            NpcVisits.DailyStep(comp, 1f);
            if (NpcVisits.StatLaunched == l0) Skip("no faction has a friendly town pair to visit, so a closed gate cannot be told from an empty world");
            Clean();

            void Closed(string gate, Action close, Action open)
            {
                int launched = NpcVisits.StatLaunched, live = WorldParty.All.Count;
                ulong rand = RandState();
                close();
                try { NpcVisits.DailyStep(comp, 1f); }
                finally { open(); }
                Expect(NpcVisits.StatLaunched == launched && WorldParty.All.Count == live, $"gate '{gate}' still launched travellers");
                Expect(RandState() == rand, $"gate '{gate}' drew from Rand");
            }
            Closed("npcVisitors off", () => s.npcVisitors = false, () => s.npcVisitors = true);
            SimClock.State live = SimClock.Save();
            Closed("history", () =>
            {
                SimClock.Restore(new SimClock.State(true, -1));
                Expect(SimClock.InHistory, "the history gate case did not turn InHistory on");
            }, () => SimClock.Restore(live));
            Closed("map full", () => s.maxParties = 0, () => s.maxParties = 300);
            Closed("no world parties", () => s.worldParties = false, () => s.worldParties = true);
            Closed("no economy", () => s.simulateEconomy = false, () => s.simulateEconomy = true);
            Expect(!SimClock.InHistory && SimClock.Offset == 0, "the history gate case left the clock in the past");

            int cap = t.npcVisitorFactionCap;
            t.npcVisitorFactionCap = 0;
            int n0 = NpcVisits.StatLaunched;
            NpcVisits.DailyStep(comp, 1f);
            t.npcVisitorFactionCap = cap;
            Expect(NpcVisits.StatLaunched == n0, "a faction cap of 0 still launched travellers");
            var enemies = comp.factionStates.Where(f => f.faction != null).Select(f => f.faction).Distinct().Select(f => (f.def, f.def.permanentEnemy)).Distinct().ToList();
            try
            {
                foreach ((FactionDef def, _) in enemies) def.permanentEnemy = true;
                NpcVisits.DailyStep(comp, 1f);
            }
            finally
            {
                foreach ((FactionDef def, bool was) in enemies) def.permanentEnemy = was;
            }
            Expect(NpcVisits.StatLaunched == n0, "permanent enemies still launched travellers");
            Clean();

            if (!FindPair(false, 1f, 14f, false, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two friendly factions with towns near each other for the hostile-pair gate");
            Faction f = a.Settlement.Faction, g = b.Settlement.Faction;
            FactionRelation rel = f.RelationWith(g);
            FactionRelationKind kind = rel.kind;
            try
            {
                rel.kind = FactionRelationKind.Hostile;
                Expect(!NpcVisits.Friendly(comp, f, g), "a hostile pair counted as friendly for a visit");
            }
            finally { rel.kind = kind; }
        }
        finally
        {
            SimClock.Restore(clock0);
            Clean();
        }
    }

    private static void CheckBudget()
    {
        LivingWorldComponent comp = Comp;
        using var pins = new Pins(WorldTraffic.Normal);
        LivingWorldSettings s = pins.S;
        int n = WorldParty.All.Count;
        int cap = -1;
        for (int c = 0; c < 2000 && cap < 0; c++)
            if (PartyBudget.PeacefulCeiling(c) <= n && n < c - PartyBudget.ReservedForPlayer) cap = c;
        Expect(cap >= 0, "no cap puts the peaceful ceiling at the live count");
        s.maxParties = cap;
        Expect(!PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_Merchants) && !PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_Visitors), "peaceful kinds may launch at the ceiling");
        Expect(PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_WarBand) && PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Settlers) && PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Envoy),
            "war bands, settlers or envoys lost the politics slice");
        Expect(PartyBudget.PeacefulReserve(40) == 10 && PartyBudget.PeacefulReserve(12) == 3 && PartyBudget.PeacefulCeiling(40) == 24, "the reserve is not min(10, cap / 4)");
        int launched = NpcVisits.StatLaunched;
        NpcVisits.DailyStep(comp, 1f);
        Expect(NpcVisits.StatLaunched == launched, "travellers launched at the peaceful ceiling");
        // Merchants deliver the deal at once, no party.
        if (!FindPair(false, 1f, 14f, false, out CompSettlementLife from, out CompSettlementLife to)) Skip("no town pair for a deal");
        CommodityDef good = Commodities.All[0];
        int full = Trade.StatSkippedFull, parties = WorldParty.All.Count;
        Trade.Send(comp, from, to, good, 1f);
        Expect(Trade.StatSkippedFull == full + 1 && WorldParty.All.Count == parties, "a merchant launched at the peaceful ceiling");
        s.maxParties = cap + 20;
        int sent = Trade.StatLaunched;
        Trade.Send(comp, from, to, good, 1f);
        Expect(Trade.StatLaunched == sent + 1 && WorldParty.All.Count == parties + 1, "a merchant did not launch below the peaceful ceiling");
        foreach (WorldParty p in WorldParty.All.ToList().Skip(parties)) Kill(p);
    }

    private static void CheckMultiplier()
    {
        LivingWorldComponent comp = Comp;
        var towns = comp.activeSettlements.Where(x => x.Active && comp.StateFor(x.Settlement.Faction) != null && !x.Settlement.Faction.def.permanentEnemy).ToList();
        if (towns.Count == 0) Skip("no active towns to roll for");
        using var pins = new Pins(WorldTraffic.Normal);
        int Count(Func<CompSettlementLife, float> chance)
        {
            int n = 0;
            Rand.PushState(20261205);
            try
            {
                for (int day = 0; day < 300; day++)
                    foreach (CompSettlementLife s in towns)
                        if (Rand.Chance(chance(s))) n++;
            }
            finally { Rand.PopState(); }
            return n;
        }
        // DayChance is the roll Trade.DailyStep makes, at each level.
        int[] counts = Enum.GetValues(typeof(WorldTraffic)).Cast<WorldTraffic>().Select(level => Count(s => Trade.DayChance(comp.StateFor(s.Settlement.Faction), s, 1f, PartyBudget.TrafficFactor(level)))).ToArray();
        Expect(counts[0] < counts[1] && counts[1] < counts[2] && counts[2] < counts[3], $"launch rolls are not monotonic in the level: {string.Join("/", counts)}");
        // The pre-setting roll, written out again as the reference.
        int reference = Count(s =>
        {
            FactionState fs = comp.StateFor(s.Settlement.Faction);
            return 0.1f * 1f * fs.TraitFactor(t => t.tradeVolume) * s.Tier.tradeFactor * (0.5f + s.prosperity);
        });
        Expect(reference == counts[1], $"the Normal roll differs from the one before the setting: {reference} against {counts[1]}");
        // The roll is not saturated at any level (a chance of 1 or more would make the levels equal).
        float[] visit = Enum.GetValues(typeof(WorldTraffic)).Cast<WorldTraffic>().Select(level => NpcVisits.VisitChance(1f, PartyBudget.TrafficFactor(level))).ToArray();
        Expect(visit[0] < visit[1] && visit[1] < visit[2] && visit[2] < visit[3] && visit[3] < 1f, $"the visit roll is not monotonic or saturates before Bustling at default tuning: {string.Join("/", visit)}");
        int[] caps = Enum.GetValues(typeof(WorldTraffic)).Cast<WorldTraffic>().Select(level => NpcVisits.FactionCap(1, PartyBudget.TrafficFactor(level))).ToArray();
        Expect(caps.SequenceEqual(new[] { 1, 1, 2, 3 }) && NpcVisits.FactionCap(0, 3f) == 0, $"the per-faction visit cap by level is {string.Join("/", caps)}, not 1/1/2/3 (0 stays 0)");
        Expect(NpcVisits.VisitChance(5f, 3f) < 1f, "a fast pace made the Bustling visit roll certain");
        Expect(NpcVisits.VisitChance(1f, 1f) == Tuning.T.npcVisitorChance, "the Normal visit roll is not the tuned chance");
        pins.S.worldTraffic = WorldTraffic.Bustling;
        Expect(PartyBudget.TrafficFactor() == 3f, "Bustling is not a factor of 3 live");
        using (SimClock.History(-1))
            Expect(SimClock.InHistory && PartyBudget.TrafficFactor() == 1f && PartyBudget.RoadRangeBonus() == 0f, "history has a traffic factor or a road bonus");
    }

    private static void CheckRoadRange()
    {
        LivingWorldComponent comp = Comp;
        RoadState st = Roads.State;
        Expect(st != null, "roads have no state");
        using var pins = new Pins(WorldTraffic.Busy);
        var found = new List<CompSettlementLife>();
        bool Has(CompSettlementLife from, CompSettlementLife to)
        {
            Trade.Candidates(comp, from, found);
            return found.Contains(to);
        }
        // a pair the save already joined, directly or through other towns, would fail "unlinked" for the wrong reason
        bool NoRoute(CompSettlementLife x, CompSettlementLife y) => st.RouteFor(Roads.PairKey(x.Settlement.ID, y.Settlement.ID)) == null && !Has(x, y);
        if (!FindPair(false, 15f, 19.5f, false, out CompSettlementLife a, out CompSettlementLife b, NoRoute) && !FindPair(true, 15f, 19.5f, false, out a, out b, NoRoute))
            Skip("no two active towns 15 to 19.5 tiles apart without a route between them");
        var route = new RoadRoute { id = -777001, factionId = a.Settlement.Faction.loadID, builderId = a.Settlement.ID, otherId = b.Settlement.ID, def = "DirtPath", state = RouteState.Finished };
        float d = Find.WorldGrid.ApproxDistanceInTiles(a.Settlement.Tile, b.Settlement.Tile);
        Expect(!Has(a, b), $"an unlinked pair {d:F1} tiles apart is a trade candidate");
        st.Add(route);
        try
        {
            Expect(Has(a, b) && Has(b, a), $"a road-linked pair {d:F1} tiles apart is not a trade candidate at Busy");
            pins.S.worldTraffic = WorldTraffic.Normal;
            Expect(!Has(a, b), "the road range applied at Normal");
            pins.S.worldTraffic = WorldTraffic.Quiet;
            Expect(!Has(a, b), "the road range applied at Quiet");
            pins.S.worldTraffic = WorldTraffic.Bustling;
            Expect(Has(a, b), "the road range did not apply at Bustling");
            using (SimClock.History(-1))
                Expect(SimClock.InHistory && !Has(a, b), "the road range applied in history");
            route.decaying = true;
            Expect(!Has(a, b), "a decaying road counted as a link");
            route.decaying = false;
            route.state = RouteState.Open;
            Expect(!Has(a, b), "a road still being built counted as a link");
            route.state = RouteState.Finished;
            pins.S.roads = false;
            Expect(!Has(a, b), "the road range applied with roads off");
            pins.S.roads = true;
            // Beyond the road-range bonus even a linked pair is out of reach.
            if (FindPair(false, 20.5f, 40f, false, out CompSettlementLife c, out CompSettlementLife e))
            {
                var far = new RoadRoute { id = -777002, factionId = c.Settlement.Faction.loadID, builderId = c.Settlement.ID, otherId = e.Settlement.ID, def = "DirtPath", state = RouteState.Finished };
                st.Add(far);
                try { Expect(!Has(c, e), "a linked pair beyond 20 tiles is a trade candidate"); }
                finally { st.Drop(far); }
            }
            else Log.Message($"[LivingWorld:test] {Plan}: no pair beyond 20.5 tiles for the far-link check");
            pins.S.worldTraffic = WorldTraffic.Normal;
            Trade.Candidates(comp, a, found);
            var plain = found.ToList();
            comp.spatial.Near(a.Settlement.Tile, Trade.MaxRange, found);
            Expect(plain.SequenceEqual(found), "candidates at Normal differ from the spatial index's");
        }
        finally { st.Drop(route); }
        Expect(st.RouteFor(Roads.PairKey(a.Settlement.ID, b.Settlement.ID)) == null || st.RouteFor(Roads.PairKey(a.Settlement.ID, b.Settlement.ID)) != route, "the test route was not removed");
    }

    /// <summary>Food is plentiful everywhere but in the given towns, which have none, and the seller has nothing else to sell.</summary>
    private sealed class FoodMarket : IDisposable
    {
        private readonly List<(CompSettlementLife town, float[] stock)> was = new();

        internal FoodMarket(CompSettlementLife seller, params CompSettlementLife[] buyers)
        {
            CommodityDef food = LWDefOf.LW_Food;
            foreach (CompSettlementLife s in Comp.activeSettlements)
            {
                was.Add((s, s.stock));
                s.stock = s == seller ? new float[s.stock.Length] : (float[])s.stock.Clone();
                s.stock[food.index] = buyers.Contains(s) ? 0f : s.TargetStock(food) * (s == seller ? 5f : 100f);
            }
            Trade.CachePrices(Comp);
        }

        public void Dispose()
        {
            foreach ((CompSettlementLife town, float[] stock) in was) town.stock = stock;
            Trade.CachePrices(Comp);
        }
    }

    /// <summary>A road is only built where goods already move, so towns beyond 14 tiles are joined through a town between them.</summary>
    private static void CheckRoadChain()
    {
        LivingWorldComponent comp = Comp;
        RoadState st = Roads.State;
        Expect(st != null, "roads have no state");
        using var pins = new Pins(WorldTraffic.Busy);
        var found = new List<CompSettlementLife>();
        CompSettlementLife between = null;
        float Apart(CompSettlementLife x, CompSettlementLife y) => Find.WorldGrid.ApproxDistanceInTiles(x.Settlement.Tile, y.Settlement.Tile);
        bool Joinable(CompSettlementLife x, CompSettlementLife y)
        {
            if (Sickness.Shut(x) || Sickness.Shut(y)) return false;
            Trade.Candidates(comp, x, found);
            if (found.Contains(y)) return false;
            between = comp.activeSettlements.FirstOrDefault(t => t != x && t != y && Usable(t) && Apart(x, t) <= Trade.MaxRange && Apart(t, y) <= Trade.MaxRange);
            return between != null;
        }
        if (!FindPair(false, 15f, 19.5f, true, out CompSettlementLife a, out CompSettlementLife c, Joinable) && !FindPair(true, 15f, 19.5f, true, out a, out c, Joinable))
            Skip("no two towns 15 to 19.5 tiles apart with a third one between them");
        RoadRoute Link(int id, CompSettlementLife x, CompSettlementLife y) => new() { id = id, factionId = x.Settlement.Faction.loadID,
            builderId = x.Settlement.ID, otherId = y.Settlement.ID, def = "DirtPath", state = RouteState.Finished };
        RoadRoute first = Link(-777003, a, between), second = Link(-777004, c, between);
        bool Sells() => Trade.FindDeal(comp, a, out CompSettlementLife to, out CommodityDef good, out _) && to == c && good == LWDefOf.LW_Food;
        using var market = new FoodMarket(a, c);
        Expect(!Sells(), "a town beyond 14 tiles got the deal without a road");
        st.Add(first);
        st.Add(second);
        try
        {
            Expect(Sells(), $"two towns {Apart(a, c):F1} tiles apart, joined by roads through a third one, do not trade at Busy");
            pins.S.worldTraffic = WorldTraffic.Normal;
            Expect(!Sells(), "the chain of roads applied at Normal");
            pins.S.worldTraffic = WorldTraffic.Busy;
            foreach (RoadRoute part in new[] { first, second })
            {
                part.decaying = true;
                Expect(!Sells(), "a chain with a decaying road counted as a link");
                part.decaying = false;
            }
        }
        finally
        {
            st.Drop(first);
            st.Drop(second);
        }
    }

    /// <summary>The best offer comes from across the water: the deal goes to the next best town, not to nobody.</summary>
    private static void CheckUnreachable()
    {
        LivingWorldComponent comp = Comp;
        using var pins = new Pins(WorldTraffic.Normal);
        var found = new List<CompSettlementLife>();
        CompSettlementLife seller = null;
        List<CompSettlementLife> buyers = null;
        foreach (CompSettlementLife s in comp.activeSettlements)
        {
            if (!Usable(s) || s.Settlement.Faction.def.permanentEnemy || Sickness.Shut(s)) continue;
            comp.spatial.Near(s.Settlement.Tile, Trade.MaxRange, found);
            buyers = found.Where(t => t != s && Usable(t) && !Sickness.Shut(t) && !t.Settlement.Faction.def.permanentEnemy
                && !t.Settlement.Faction.HostileTo(s.Settlement.Faction)
                && Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, t.Settlement.Tile) <= Trade.MaxRange
                && Find.WorldReachability.CanReach(s.Settlement.Tile, t.Settlement.Tile)).Take(2).ToList();
            if (buyers.Count < 2) continue;
            seller = s;
            break;
        }
        if (seller == null) Skip("no town with two friendly towns in reach");
        using var market = new FoodMarket(seller, buyers[0], buyers[1]);
        Expect(Trade.FindDeal(comp, seller, out CompSettlementLife best, out _, out _) && buyers.Contains(best), "neither hungry town got the deal");
        CompSettlementLife next = buyers.First(t => t != best);
        PlanetTile island = best.Settlement.Tile;
        int[] fields = HarmonyLib.AccessTools.FieldRefAccess<WorldReachability, Dictionary<PlanetLayer, int[]>>("layerFields")(Find.WorldReachability)[island.Layer];
        int field = fields[island.tileId];
        try
        {
            fields[island.tileId] = int.MaxValue;
            Expect(!Find.WorldReachability.CanReach(seller.Settlement.Tile, island), "the town is still in reach: the case proves nothing");
            Expect(Trade.FindDeal(comp, seller, out CompSettlementLife to, out CommodityDef good, out float amount) && to == next && good == LWDefOf.LW_Food && amount > 0f,
                "a better offer from a town out of reach blocked the deal with the next one");
        }
        finally { fields[island.tileId] = field; }
    }

    private static void CheckEffects()
    {
        LivingWorldComponent comp = Comp;
        if (!FindPair(false, 1f, 12f, true, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of friendly factions within 12 tiles");
        Faction f = a.Settlement.Faction, g = b.Settlement.Faction;
        using var pins = new Pins(WorldTraffic.Normal);
        LivingWorldTuningDef t = Tuning.T;
        int start = f.GoodwillWith(g), raised = 0;
        long key = Roads.PairKey(f.loadID, g.loadID);
        var oldPair = comp.npcVisits.FirstOrDefault(v => v.key == key);
        comp.npcVisits.RemoveAll(v => v.key == key);
        (int chronQuarter, int chronCount) = (comp.npcVisitChronicleQuarter, comp.npcVisitChronicleCount);
        var launched = new List<WorldParty>();
        (comp.npcVisitChronicleQuarter, comp.npcVisitChronicleCount) = (NpcVisits.Quarter, 0); // live visits may have used this quarter's
        // world-wide allowance already
        if (start < 30)
        {
            f.TryAffectGoodwillWith(g, 30 - start, canSendMessage: false, canSendHostilityLetter: false);
            raised = f.GoodwillWith(g) - start;
        }
        try
        {
            Expect(NpcVisits.Friendly(comp, f, g), "the pair is not friendly after raising goodwill");
            int entries0 = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_NpcVisit);
            int gw0 = f.GoodwillWith(g), counted0 = NpcVisits.StatCounted;
            Settlement dest = b.Settlement;
            for (int i = 0; i < 6; i++)
            {
                WorldParty p = NpcVisits.Launch(a, b);
                Expect(p != null, "no party for the visit");
                launched.Add(p);
                ArriveAt(p, dest);
                Kill(p);
            }
            NpcVisitPair pr = NpcVisits.PairRecord(comp, key);
            Expect(pr != null && pr.arrivals == t.npcVisitorPairCap, $"arrivals per pair are {pr?.arrivals}, not capped at {t.npcVisitorPairCap}");
            Expect(NpcVisits.StatCounted - counted0 == t.npcVisitorPairCap, $"{NpcVisits.StatCounted - counted0} arrivals counted, not {t.npcVisitorPairCap}");
            int gain = f.GoodwillWith(g) - gw0;
            Expect(gain >= 0 && gain <= Math.Ceiling(t.npcVisitorPairCap * t.npcVisitorGoodwill), $"goodwill rose {gain} for {t.npcVisitorPairCap} visits of {t.npcVisitorGoodwill}");
            Expect(comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_NpcVisit) == entries0 + 1, "the pair did not get exactly one Chronicle entry for the quarter");

            int now = f.GoodwillWith(g);
            int up = t.npcVisitorGoodwillCeiling + 1 - now;
            if (up > 0) f.TryAffectGoodwillWith(g, up, canSendMessage: false, canSendHostilityLetter: false);
            raised += f.GoodwillWith(g) - now;
            pr.arrivals = 0;
            int gw1 = f.GoodwillWith(g);
            Expect(gw1 >= t.npcVisitorGoodwillCeiling, "could not raise the pair to the goodwill ceiling");
            for (int i = 0; i < 3; i++)
            {
                WorldParty p = NpcVisits.Launch(a, b);
                launched.Add(p);
                ArriveAt(p, dest);
                Kill(p);
            }
            Expect(f.GoodwillWith(g) == gw1, "visits raised the goodwill of a pair at the ceiling");

            pr.arrivals = 0;
            pr.chronicled = false;
            comp.npcVisitChronicleQuarter = NpcVisits.Quarter;
            comp.npcVisitChronicleCount = t.npcVisitorChronicleCap;
            int entries1 = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_NpcVisit), capped = NpcVisits.StatChronicleCapped;
            WorldParty q = NpcVisits.Launch(a, b);
            launched.Add(q);
            ArriveAt(q, dest);
            Kill(q);
            Expect(comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_NpcVisit) == entries1 && NpcVisits.StatChronicleCapped == capped + 1, "the quarter's Chronicle cap did not hold");

            int quarter = NpcVisits.Quarter;
            comp.npcVisits.Add(new NpcVisitPair { key = -9001, quarter = quarter - 2 });
            comp.npcVisits.Add(new NpcVisitPair { key = -9002, quarter = quarter - 1 });
            NpcVisits.Prune(comp);
            Expect(NpcVisits.PairRecord(comp, -9001) == null && NpcVisits.PairRecord(comp, -9002) != null, "pruning kept a pair two quarters old or dropped last quarter's");
        }
        finally
        {
            foreach (WorldParty p in launched) Kill(p);
            comp.npcVisits.RemoveAll(v => v.key == key || v.key == -9001 || v.key == -9002);
            if (oldPair != null) comp.npcVisits.Add(oldPair);
            (comp.npcVisitChronicleQuarter, comp.npcVisitChronicleCount) = (chronQuarter, chronCount);
            int back = start - f.GoodwillWith(g);
            if (back != 0) f.TryAffectGoodwillWith(g, back, canSendMessage: false, canSendHostilityLetter: false);
        }
    }

    /// <summary>The live day at Normal with the travellers off must match the pre-traffic rule on the same seed: identical deals and Rand
    /// state; deals are recorded, not sent.</summary>
    private static void CheckInertNormal()
    {
        LivingWorldComponent comp = Comp;
        using var pins = new Pins(WorldTraffic.Normal);
        pins.S.npcVisitors = false;
        var seen = new List<string>();
        var reference = new List<string>();
        Trade.SendSeam = (from, to, good, amount) => seen.Add($"{from.Settlement.ID}>{to.Settlement.ID}:{good.defName}:{amount:R}");
        int deals = 0;
        try
        {
            foreach ((int seed, float pace) in new[] { (20261205, 1f), (7, 4f), (99, 25f) })
            {
                seen.Clear();
                reference.Clear();
                Rand.PushState(seed);
                ulong now;
                try
                {
                    Trade.DailyStep(comp, pace);
                    NpcVisits.DailyStep(comp, pace);
                    now = RandState();
                }
                finally { Rand.PopState(); }
                Rand.PushState(seed);
                ulong old;
                try
                {
                    PreTrafficDailyStep(comp, pace, reference);
                    old = RandState();
                }
                finally { Rand.PopState(); }
                Expect(seen.SequenceEqual(reference), $"seed {seed} pace {pace}: the day's deals differ from the pre-traffic rule ({seen.Count} now, {reference.Count} before)");
                Expect(now == old, $"seed {seed} pace {pace}: the Rand state after the day differs from the pre-traffic rule");
                deals += seen.Count;
            }
        }
        finally { Trade.SendSeam = null; }
        if (deals == 0) Skip("no deal was found in three days of rolls, so equality proves nothing here");
    }

    /// <summary>Trade.DailyStep and FindDeal before the traffic setting existed (but for towns out of reach, which no longer bid), recording deals instead of sending them.</summary>
    private static void PreTrafficDailyStep(LivingWorldComponent comp, float pace, List<string> deals)
    {
        var near = new List<CompSettlementLife>();
        foreach (CompSettlementLife s in comp.activeSettlements)
        {
            if (!s.Active) continue;
            FactionState fs = comp.StateFor(s.Settlement.Faction);
            if (fs == null || s.Settlement.Faction.def.permanentEnemy) continue;
            float chance = 0.1f * pace * fs.TraitFactor(t => t.tradeVolume) * s.Tier.tradeFactor * (0.5f + s.prosperity);
            if (!Rand.Chance(chance)) continue;
            CompSettlementLife best = null;
            CommodityDef bestGood = null;
            float bestAmount = 0f, bestScore = 0f;
            Faction f = s.Settlement.Faction;
            PlanetTile tile = s.Settlement.Tile;
            float capacity = 30f + s.population * 0.6f * s.Tier.tradeFactor;
            comp.spatial.Near(tile, Trade.MaxRange, near);
            foreach (CompSettlementLife to in near)
            {
                if (to == s || !to.Active) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(tile, to.Settlement.Tile);
                if (d > Trade.MaxRange) continue;
                Faction tf = to.Settlement.Faction;
                if (tf.HostileTo(f) || tf.def.permanentEnemy || !Find.WorldReachability.CanReach(tile, to.Settlement.Tile)) continue;
                foreach (CommodityDef c in Commodities.All)
                {
                    float surplus = s.Stock(c) - s.TargetStock(c) * 1.1f;
                    if (surplus <= 1f) continue;
                    float gap = to.PriceFactor(c) - s.PriceFactor(c);
                    if (gap < 0.35f) continue;
                    float amount = Mathf.Min(surplus, capacity, to.TargetStock(c));
                    float score = gap * amount / (d + 4f);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = to;
                        bestGood = c;
                        bestAmount = amount;
                    }
                }
            }
            if (best != null) deals.Add($"{s.Settlement.ID}>{best.Settlement.ID}:{bestGood.defName}:{bestAmount:R}");
        }
    }

    /// <summary>A typed cap above the slider's end survives a redraw and save/load; the check never sets the game's cap above
    /// 300.</summary>
    private static void CheckCapEntry()
    {
        Expect(LivingWorldMod.CapAfterSlider(450, 300) == 450, "a typed 450 was clamped back to 300 when the slider redrew (it returns its own end)");
        Expect(LivingWorldMod.CapAfterSlider(5000, 300) == 5000, "a typed 5000 was clamped when the slider redrew");
        Expect(LivingWorldMod.CapAfterSlider(450, 250) == 250, "dragging the slider from 450 did not move the cap");
        Expect(LivingWorldMod.CapAfterSlider(40, 40) == 40 && LivingWorldMod.CapAfterSlider(40, 100) == 100 && LivingWorldMod.CapAfterSlider(300, 300) == 300, "the slider's own moves changed");
        Expect(LivingWorldMod.CapEntryMax == 5000, "the numeric entry's upper bound is not 5000");
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lw-cap-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            var typed = new LivingWorldSettings { maxParties = 450 };
            Scribe.saver.InitSaving(file, "Block");
            try { Scribe_Deep.Look(ref typed, "settings"); }
            finally { Scribe.saver.FinalizeSaving(); }
            LivingWorldSettings loaded = null;
            Scribe.loader.InitLoading(file);
            try { Scribe_Deep.Look(ref loaded, "settings"); }
            finally { Scribe.loader.FinalizeLoading(); }
            Expect(loaded != null && loaded.maxParties == 450, $"the typed cap did not round-trip through the settings file ({loaded?.maxParties})");
        }
        finally
        {
            if (System.IO.File.Exists(file)) System.IO.File.Delete(file);
        }
        Expect(LivingWorldMod.Stored.maxParties <= LivingWorldMod.CapSliderMax, "the running game's cap is above 300 (the tests never run it there)");
    }

    private static void CheckFaithCap()
    {
        if (!Dlc.Faiths) Skip("Ideology faith mechanics are off in this run");
        LivingWorldComponent comp = Comp;
        using var pins = new Pins(WorldTraffic.Normal);
        float cap = Tuning.T.faithTradeCap;
        foreach (CompSettlementLife a in comp.activeSettlements)
        {
            if (!Usable(a)) continue;
            foreach (CompSettlementLife b in comp.activeSettlements)
            {
                if (a == b || !Usable(b) || Find.WorldGrid.ApproxDistanceInTiles(a.Settlement.Tile, b.Settlement.Tile) > 14f) continue;
                var saved = (keys: b.faithKeys?.ToList(), shares: b.faithShares?.ToList(), b.faithMajority, b.faithTradeUsed);
                try
                {
                    b.faithTradeUsed = 0f;
                    Faiths.Notify_Delivery(a.Settlement, b, 400f);
                    Faiths.Notify_Pilgrims(a.Settlement, b, NpcVisits.People);
                    if (b.faithTradeUsed <= 0f) continue; // nothing moved between these two: try another pair
                    for (int i = 0; i < 40; i++)
                    {
                        Faiths.Notify_Delivery(a.Settlement, b, 400f);
                        Faiths.Notify_Pilgrims(a.Settlement, b, NpcVisits.People);
                    }
                    Expect(b.faithTradeUsed <= cap + 1e-6f, $"trade plus pilgrims took in {b.faithTradeUsed}, over the cap of {cap}");
                    return;
                }
                finally { (b.faithKeys, b.faithShares, b.faithMajority, b.faithTradeUsed) = saved; }
            }
        }
        Skip("no pair of towns where a faith moves, so the shared cap could not be exercised");
    }

    private static void CheckPathBudget()
    {
        if (!FindPair(true, 3f, 12f, true, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of one faction within 12 tiles");
        using var pins = new Pins(WorldTraffic.Normal);
        WorldParty p = NpcVisits.Launch(a, b);
        try
        {
            Expect(p != null && p.NeedsPathForTest, "fresh travellers do not wait for a path");
            WorldParty.ForcePathBudgetSpent(Tuning.T.pathBudgetMs * 10f);
            int stops = WorldParty.StatPathBudgetStops;
            p.StepForTest(freshPathBudget: false);
            Expect(WorldParty.StatPathBudgetStops == stops + 1, "the time budget did not stop the path search (counter did not move)");
            Expect(p.NeedsPathForTest, "a party got a path after the tick's budget was spent");
            p.StepForTest();
            Expect(!p.NeedsPathForTest, "the party never got its path on a fresh tick");
        }
        finally { Kill(p); }
    }

    private static void CheckDestinationLost()
    {
        if (!FindPair(true, 3f, 12f, true, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of one faction within 12 tiles");
        using var pins = new Pins(WorldTraffic.Normal);
        WorldParty p = NpcVisits.Launch(a, b);
        try
        {
            Expect(p != null, "no party");
            p.StepForTest();
            int lost = NpcVisits.StatLost;
            p.destinationId = -1;
            p.Retarget(null);
            p.StepForTest();
            Expect(NpcVisits.StatLost == lost + 1, "a lost destination did not reach NpcVisits.Lost (counter did not move)");
            Expect(p.phase == PartyPhase.Returning, "travellers whose destination is gone did not turn home");
        }
        finally { Kill(p); }
    }

    private static void CheckFaithFault()
    {
        if (!FindPair(true, 3f, 12f, true, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of one faction within 12 tiles");
        using var pins = new Pins(WorldTraffic.Normal);
        WorldParty p = NpcVisits.Launch(a, b);
        try
        {
            Expect(p != null, "no party");
            int faults = NpcVisits.StatPilgrimFaults;
            NpcVisits.Fault = _ => throw new InvalidOperationException("injected fault in the arrival");
            ArriveAt(p, b.Settlement);
            Expect(NpcVisits.StatPilgrimFaults == faults + 1, "the injected fault did not fire (counter did not move)");
            Expect(!p.Destroyed && p.phase == PartyPhase.Returning, "travellers did not turn home after a fault in their arrival");
        }
        finally
        {
            NpcVisits.Fault = null;
            Kill(p);
        }
    }

    private static void CheckReads()
    {
        LivingWorldComponent comp = Comp;
        using var pins = new Pins(WorldTraffic.Busy);
        if (!FindPair(true, 3f, 12f, true, out CompSettlementLife a, out CompSettlementLife b)) Skip("no two towns of one faction within 12 tiles");
        WorldParty p = NpcVisits.Launch(a, b);
        try
        {
            ulong rand = RandState();
            _ = NpcVisits.InspectLine(p);
            _ = NpcVisits.Is(p);
            _ = NpcVisits.GatesOpen();
            _ = NpcVisits.Friendly(comp, a.Settlement.Faction, b.Settlement.Faction);
            _ = PartyBudget.TrafficFactor();
            _ = PartyBudget.RoadRangeBonus();
            _ = PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_Merchants);
            _ = Trade.RollChance(comp.StateFor(a.Settlement.Faction), a, 1f);
            Expect(rand == RandState(), "a read drew from Rand");
            Expect(NpcVisits.InspectLine(p) != null, "travellers on their way out show no 'visiting' line");
        }
        finally { Kill(p); }
    }
}
