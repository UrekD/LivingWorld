using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Counts the daily step's work per section under LIVINGWORLD_WORK_COUNT — work counts and the container's CPU throttle time, not milliseconds.</summary>
    [StaticConstructorOnStartup]
    public static class WorkCounter
    {
        private const string Id = "urekd.livingworld.test.workcount";
        public static readonly bool On = Environment.GetEnvironmentVariable("LIVINGWORLD_WORK_COUNT") is { Length: > 0 };

        /// <summary>One entry per timed method; a section's bytes and calls accumulate under its name.</summary>
        private static readonly (Type Type, string Method, string Section)[] Sections =
        {
            (typeof(LivingWorldComponent), "RebuildIndexes", "index"),
            (typeof(Territory), "Rebuild", "territory"),
            (typeof(SettlementEconomy), "DailyStep", "economy"),
            (typeof(FactionEconomy), "DailyStep", "economy"),
            (typeof(KnowHow), "DailyStep", "economy"),
            (typeof(Trade), "DailyStep", "trade"),
            (typeof(NpcVisits), "DailyStep", "trade"),
            (typeof(Expansion), "DailyStep", "expand"),
            (typeof(Shocks), "DailyStep", "shocks"),
            (typeof(Diplomacy), "DailyStep", "diplomacy"),
            (typeof(Military), "DailyStep", "military"),
            (typeof(Roads), "DailyStep", "roads"),
        };

        private static readonly Dictionary<MethodBase, string> slotOf = new Dictionary<MethodBase, string>();
        private static readonly Dictionary<string, long> bytes = new Dictionary<string, long>();
        private static readonly Dictionary<string, long> calls = new Dictionary<string, long>();
        [ThreadStatic] private static Stack<long> entered;
        private static FieldInfo floodCountField;

        private static long floods, tiles, claimCalls, claimed, rebuilds, thisSources, notifies, planSearches;
        private static int borderDirty, borderRegions, borderFull;
        private static int planBase, planFailBase, rejectBase;
        private static int computeDepth;
        private static string cgroupStat;
        private static long thrBaseNr, thrBaseUs, thrNrDelta = -1, thrUsDelta = -1;
        private static bool thrOk;
        private static bool live;
        private static int day;

        static WorkCounter()
        {
            if (!On) return;
            var harmony = new Harmony(Id);
            int missing = 0, failed = 0;
            foreach ((Type type, string method, string section) in Sections)
            {
                MethodInfo m = AccessTools.Method(type, method);
                if (m == null) { missing++; continue; }
                slotOf[m] = section;
                if (!TryPatch(harmony, m, nameof(Enter), nameof(Leave))) failed++;
            }
            // Flood, Claim and Compute run inside Rebuild, so they take counters only and never a byte slot.
            if (!TryPatch(harmony, AccessTools.Method(typeof(Territory), "Flood", new[] { typeof(int), typeof(int) }), null, nameof(CountFlood))) failed++;
            if (!TryPatch(harmony, AccessTools.Method(typeof(Territory), "Claim"), null, nameof(CountClaim))) failed++;
            if (!TryPatch(harmony, AccessTools.Method(typeof(Territory), "Compute"), nameof(CountSources), nameof(CountComputed))) failed++;
            if (!TryPatch(harmony, AccessTools.Method(typeof(Territory), "Rebuild"), null, nameof(CountRebuild))) failed++;
            if (!TryPatch(harmony, AccessTools.Method(typeof(LivingWorldComponent), "DailyStep"), nameof(DayEnter), nameof(DayLeave))) failed++;
            // The border sync runs inside Rebuild but walks the claimed set, not the floods: count it separately.
            if (!TryPatch(harmony, AccessTools.Method(typeof(WorldDrawLayer_LWBorders), "Notify_Published"), null, nameof(CountNotify))) failed++;
            // Contracts plan through the same PlanRoute without touching StatPlanAttempts: count the call itself.
            if (!TryPatch(harmony, AccessTools.Method(typeof(Roads), "PlanRoute"), nameof(CountPlanRoute), null)) failed++;
            floodCountField = AccessTools.Field(typeof(Territory), "floodCount");
            cgroupStat = ResolveCgroupStat();
            if (missing + failed > 0) LWLog.Warning($"[LivingWorld:work] {missing} method(s) not found, {failed} failed to patch");
            else LWLog.Message($"[LivingWorld:work] counting cgroup={(cgroupStat ?? "none")}");
        }

        /// <summary>One target failing must not cost the others their counters.</summary>
        private static bool TryPatch(Harmony harmony, MethodInfo target, string prefix, string postfix)
        {
            if (target == null) return false;
            try
            {
                harmony.Patch(target,
                    prefix: prefix == null ? null : new HarmonyMethod(typeof(WorkCounter), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(WorkCounter), postfix));
                return true;
            }
            catch (Exception e)
            {
                LWLog.Warning($"[LivingWorld:work] {target.Name} unpatched: {e.Message}");
                return false;
            }
        }

        private static void Enter()
        {
            if (!live) return;
            (entered ??= new Stack<long>()).Push(GC.GetAllocatedBytesForCurrentThread());
        }

        private static void Leave(MethodBase __originalMethod)
        {
            Stack<long> stack = entered;
            if (!live || stack == null || stack.Count == 0) return;
            long spent = GC.GetAllocatedBytesForCurrentThread() - stack.Pop();
            if (!slotOf.TryGetValue(__originalMethod, out string section)) return;
            Add(bytes, section, spent);
            Add(calls, section, 1);
        }

        private static void DayEnter()
        {
            if (SimClock.InHistory) return;
            live = true;
            day++;
            floods = tiles = claimCalls = claimed = rebuilds = thisSources = notifies = planSearches = 0;
            borderDirty = borderRegions = borderFull = 0;
            computeDepth = 0;
            thrOk = ReadThrottle(out long thrNr, out long thrUs);
            thrBaseNr = thrNr;
            thrBaseUs = thrUs;
            bytes.Clear();
            calls.Clear();
            planBase = Roads.StatPlanAttempts;
            planFailBase = Roads.StatPlanFailures;
            rejectBase = SumRejects();
            (entered ??= new Stack<long>()).Push(GC.GetAllocatedBytesForCurrentThread());
        }

        private static void DayLeave()
        {
            if (!live) return;
            live = false;
            Stack<long> stack = entered;
            long total = stack != null && stack.Count > 0 ? GC.GetAllocatedBytesForCurrentThread() - stack.Pop() : 0;
            Add(bytes, "total", total);
            long named = 0;
            foreach (KeyValuePair<string, long> kv in bytes) if (kv.Key != "total") named += kv.Value;
            Add(bytes, "rest", total - named);
            if (thrOk && ReadThrottle(out long thrNr, out long thrUs))
            {
                thrNrDelta = thrNr - thrBaseNr;
                thrUsDelta = thrUs - thrBaseUs;
            }
            Emit(total);
        }

        // Flood also serves PassableWithin and InColonyReach outside the rebuild; only Compute's floods are territory work.
        private static void CountFlood()
        {
            if (!live || computeDepth == 0) return;
            floods++;
            tiles += floodCountField == null ? 0 : (int)floodCountField.GetValue(null);
        }

        private static void CountClaim()
        {
            if (live && computeDepth > 0) claimCalls++;
        }

        private static void CountRebuild()
        {
            if (live) rebuilds++;
        }

        // Harmony binds __instance for an instance method and the target's own parameters by name.
        private static void CountNotify(WorldDrawLayer_LWBorders __instance, TerritorySnapshot snap)
        {
            if (!live) return;
            notifies++;
            borderDirty = __instance.DirtyRegions;
            borderRegions = __instance.RegionCount;
            if (__instance.NeedsFull) borderFull = 1;
        }

        // Harmony binds a prefix's parameters to the target's by name, so this one must stay "sources".
        private static void CountSources(TerritorySource[] sources)
        {
            if (live) thisSources = sources?.Length ?? 0;
            computeDepth++;
        }

        private static void CountComputed(TerritorySnapshot __result)
        {
            if (computeDepth > 0) computeDepth--;
            if (live) claimed = __result?.claimedCount ?? 0;
        }

        private static void CountPlanRoute()
        {
            if (live) planSearches++;
        }

        // The container's own cgroup when the namespace is private; else the process's path under the mounted tree.
        private static string ResolveCgroupStat()
        {
            try
            {
                foreach (string line in File.ReadLines("/proc/self/cgroup"))
                {
                    int colon = line.IndexOf(':');
                    if (colon < 0) continue;
                    string[] parts = line.Substring(colon + 1).Split(':');
                    string rel = parts[parts.Length - 1].Trim('/');
                    foreach (string root in new[] { "/sys/fs/cgroup", "/sys/fs/cgroup/cpu", "/sys/fs/cgroup/cpu,cpuacct" })
                    {
                        string path = root + (rel.Length == 0 ? "" : "/" + rel) + "/cpu.stat";
                        if (File.Exists(path)) return path;
                    }
                }
            }
            catch (Exception e) { LWLog.Warning($"[LivingWorld:work] cgroup probe: {e.Message}"); }
            foreach (string path in new[] { "/sys/fs/cgroup/cpu.stat", "/sys/fs/cgroup/cpu/cpu.stat", "/sys/fs/cgroup/cpu,cpuacct/cpu.stat" })
                if (File.Exists(path)) return path;
            return null;
        }

        // v2 reports throttled_usec, v1 throttled_time in ns; both count throttle events as nr_throttled.
        private static bool ReadThrottle(out long nrThrottled, out long throttledUsec)
        {
            nrThrottled = throttledUsec = 0;
            if (cgroupStat == null) return false;
            try
            {
                foreach (string line in File.ReadLines(cgroupStat))
                {
                    int space = line.IndexOf(' ');
                    if (space < 0 || !long.TryParse(line.Substring(space + 1), out long value)) continue;
                    if (line.StartsWith("nr_throttled")) nrThrottled = value;
                    else if (line.StartsWith("throttled_usec")) throttledUsec = value;
                    else if (line.StartsWith("throttled_time")) throttledUsec = value / 1000;
                }
                return true;
            }
            catch { return false; }
        }

        private static int SumRejects()
        {
            int sum = 0;
            foreach (int n in Roads.StatRejects) sum += n;
            return sum;
        }

        private static void Emit(long total)
        {
            var line = new StringBuilder("[LivingWorld:work] day=").Append(day)
                .Append(" sources=").Append(thisSources)
                .Append(" rebuilds=").Append(rebuilds)
                .Append(" floods=").Append(floods)
                .Append(" tiles=").Append(tiles)
                .Append(" claimCalls=").Append(claimCalls)
                .Append(" claimed=").Append(claimed)
                .Append(" notifies=").Append(notifies)
                .Append(" borderDirty=").Append(borderDirty)
                .Append(" borderRegions=").Append(borderRegions)
                .Append(" borderFull=").Append(borderFull)
                .Append(" plans=").Append(Roads.StatPlanAttempts - planBase)
                .Append(" planSearches=").Append(planSearches)
                .Append(" planfails=").Append(Roads.StatPlanFailures - planFailBase)
                .Append(" rejects=").Append(SumRejects() - rejectBase)
                .Append(" thrUs=").Append(thrUsDelta)
                .Append(" thrNr=").Append(thrNrDelta);
            foreach (KeyValuePair<string, long> kv in bytes) line.Append(' ').Append(kv.Key).Append("_b=").Append(kv.Value);
            foreach (KeyValuePair<string, long> kv in calls) line.Append(' ').Append(kv.Key).Append("_c=").Append(kv.Value);
            LWLog.Message(line.ToString());
        }

        private static void Add(Dictionary<string, long> map, string key, long value)
        {
            map[key] = map.TryGetValue(key, out long have) ? have + value : value;
        }
    }
}