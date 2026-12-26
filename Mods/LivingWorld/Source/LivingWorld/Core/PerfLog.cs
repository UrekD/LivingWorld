using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Performance log (mod setting, or LIVINGWORLD_PROFILE in autotests): times named methods and writes one CSV line
    /// per in-game day — real seconds, average tick/frame cost, ms + calls per method — to the save-data folder.
    /// </summary>
    public static class PerfLog
    {
        /// <summary>Timed by default: the whole tick and frame, our systems, all map components, and known heavy mods.</summary>
        public static readonly string[] DefaultTargets =
        {
            "Verse.TickManager:DoSingleTick",
            "Verse.Root_Play:Update",
            "LivingWorld.LivingWorldComponent:WorldComponentTick",
            "LivingWorld.WorldParty:TickInterval",
            "Verse.MapComponentUtility:MapComponentTick",
            "RimWorld.Planet.WorldComponentUtility:WorldComponentTick",
            "Spaceports.SpaceportsMapComp:MapComponentTick",
            "Spaceports.Buildings.Building_ShuttlePad:Tick",
            "Hospitality.Hospitality_MapComponent:MapComponentTick",
        };

        internal sealed class Slot
        {
            internal readonly string Name;
            private readonly object gate = new object();
            private long ticks;
            private int calls;

            internal Slot(string name) => Name = name;

            internal void Add(long elapsed)
            {
                lock (gate)
                {
                    ticks += elapsed;
                    calls++;
                }
            }

            internal (long ticks, int calls) Drain()
            {
                lock (gate)
                {
                    var sample = (ticks, calls);
                    ticks = 0;
                    calls = 0;
                    return sample;
                }
            }
        }

        // Copy on registration. Existing slots keep their counters across snapshots.
        internal sealed class Registration
        {
            internal static readonly Registration Empty = new Registration(new Dictionary<MethodBase, Slot>(), new List<Slot>());
            private readonly Dictionary<MethodBase, Slot> slots;
            internal IReadOnlyList<Slot> Order { get; }

            private Registration(Dictionary<MethodBase, Slot> slots, List<Slot> order)
            {
                this.slots = slots;
                Order = order.AsReadOnly();
            }

            internal bool TryGetSlot(MethodBase method, out Slot slot) => slots.TryGetValue(method, out slot);

            internal Registration WithSlot(MethodBase method, Slot slot) =>
                new Registration(new Dictionary<MethodBase, Slot>(slots) { { method, slot } }, new List<Slot>(Order) { slot });
        }

        private static readonly object registrationLock = new object();
        private static volatile Registration registration = Registration.Empty;
        private static Harmony harmony;
        private static string filePath;
        private static long lastStamp;
        private static int lastTick = -1;
        private static bool headerWritten;
        private static int warnedInvalidSample;
        private static readonly System.Action warnInvalidSample = () =>
            LWLog.Warning("performance log: skipped a sample with an unknown method or invalid timestamp. Tick timings may be missing or incomplete if another mod runs the tick loop.");

        /// <summary>A game was started or loaded: the next line measures from now (not across the loading).</summary>
        public static void ResetClock()
        {
            lock (registrationLock)
            {
                Registration snapshot = registration;
                lastStamp = Stopwatch.GetTimestamp();
                lastTick = -1;
                foreach (Slot s in snapshot.Order) s.Drain();
            }
        }

        public static bool Enabled => harmony != null;
        public static string FilePath => filePath;
        /// <summary>The last day's line (for the autotest's daily metrics).</summary>
        public static string LastLine { get; private set; }

        /// <summary>Starts timing (once per session; more targets can be added later). toFile: write the CSV.</summary>
        public static void Enable(IEnumerable<string> targets, bool toFile, bool warnMissing)
        {
            lock (registrationLock) EnableLocked(targets, toFile, warnMissing);
        }

        private static void EnableLocked(IEnumerable<string> targets, bool toFile, bool warnMissing)
        {
            harmony ??= new Harmony("urekd.livingworld.perflog");
            var prefix = new HarmonyMethod(typeof(PerfLog), nameof(Prefix)) { priority = Priority.First };
            var postfix = new HarmonyMethod(typeof(PerfLog), nameof(Postfix)) { priority = Priority.Last };
            Registration snapshot = registration;
            foreach (string entry in targets)
            {
                string[] parts = entry.Trim().Split(':');
                System.Type type = parts.Length == 2 ? AccessTools.TypeByName(parts[0]) : null;
                MethodInfo m = type == null ? null : AccessTools.Method(type, parts[1]);
                if (m == null)
                {
                    if (warnMissing) Log.Warning($"[LivingWorld:profile] not found: {entry}");
                    continue;
                }
                if (snapshot.TryGetSlot(m, out _)) continue;
                Registration next = snapshot.WithSlot(m, new Slot(type.Name + "." + m.Name));
                // A callback can run as soon as Harmony installs it. Daily output waits for this registration to finish.
                registration = next;
                try
                {
                    harmony.Patch(m, prefix, postfix);
                }
                catch
                {
                    registration = snapshot;
                    throw;
                }
                snapshot = next;
            }
            if (toFile && filePath == null)
            {
                string dir = Path.Combine(GenFilePaths.SaveDataFolderPath, "LivingWorld");
                Directory.CreateDirectory(dir);
                filePath = Path.Combine(dir, $"perf-{System.DateTime.Now:yyyyMMdd-HHmmss}.csv");
                headerWritten = false; // written with the first line, once every target is known
                LWLog.Message($"performance log: {filePath}");
            }
            lastStamp = Stopwatch.GetTimestamp();
            lastTick = Current.Game?.tickManager?.TicksGame ?? -1; // no game yet when enabled at startup
        }

        private static void Prefix(out long __state)
        {
            try
            {
                __state = Stopwatch.GetTimestamp();
            }
            catch
            {
                // Profiling must never interrupt the profiled method.
                __state = 0;
            }
        }

        private static void Postfix(long __state, MethodBase __originalMethod) =>
            RecordSample(registration, __state, __originalMethod, ref warnedInvalidSample, warnInvalidSample);

        internal static void RecordSample(Registration snapshot, long start, MethodBase method, ref int warned, System.Action warn)
        {
            try
            {
                // A positive start at or before now is plausible. Stale, replayed, or cross-call timestamps can still be charged to this slot.
                if (start > 0 && method is not null && snapshot.TryGetSlot(method, out Slot slot))
                {
                    long now = Stopwatch.GetTimestamp();
                    if (now >= start)
                    {
                        slot.Add(now - start);
                        return;
                    }
                }

                // A replacement tick loop can invoke the callbacks without Harmony's method or state.
                if (Volatile.Read(ref warned) == 0 && Interlocked.Exchange(ref warned, 1) == 0) warn();
            }
            catch
            {
                // Fail open even if method lookup, timing, or the warning itself fails.
            }
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Once per in-game day: one line with everything since the last one, then reset.</summary>
        public static void Notify_Day(LivingWorldComponent comp)
        {
            lock (registrationLock) WriteDay(comp);
        }

        /// <summary>Drains the counters once at shutdown: the windowed tour holds the clock, so no day ever arrives and
        /// the day line would never be written; this writes the same line the next day would have.</summary>
        public static void DumpFinal()
        {
            lock (registrationLock) WriteDay(null);
        }

        private static void WriteDay(LivingWorldComponent comp)
        {
            if (!Enabled) return;
            Registration snapshot = registration;
            long now = Stopwatch.GetTimestamp();
            int tick = Find.TickManager.TicksGame;
            double realSeconds = (now - lastStamp) / (double)Stopwatch.Frequency;
            int pawns = 0;
            foreach (Map m in Find.Maps) pawns += m.mapPawns.AllPawnsSpawnedCount;
            var totals = new StringBuilder();
            var summary = new StringBuilder("profile");
            string avgTick = null, avgFrame = null;
            foreach (Slot s in snapshot.Order)
            {
                (long ticks, int calls) = s.Drain();
                double ms = Ms(ticks);
                if (avgTick == null && s.Name == "TickManager.DoSingleTick") avgTick = calls == 0 ? "" : (ms / calls).ToString("F3");
                if (avgFrame == null && s.Name == "Root_Play.Update") avgFrame = calls == 0 ? "" : (ms / calls).ToString("F2");
                string total = ms.ToString("F1");
                totals.Append(',').Append(total).Append(',').Append(calls);
                summary.Append(' ').Append(s.Name).Append('=').Append(total).Append("ms/").Append(calls);
            }
            LastLine = summary.Append($" realSecondsPerDay={realSeconds:F1}").ToString();
            if (filePath != null)
            {
                try
                {
                    if (!headerWritten)
                    {
                        var header = new StringBuilder("realTime,gameTick,day,speed,realSecondsPerDay,avgTickMs,avgFrameMs,lwDailyMs,worldParties,maps,pawnsSpawned");
                        foreach (Slot s in snapshot.Order) header.Append(',').Append(s.Name).Append("_ms,").Append(s.Name).Append("_calls");
                        File.WriteAllText(filePath, header.Append('\n').ToString());
                        headerWritten = true;
                    }
                    var line = new StringBuilder();
                    line.Append(System.DateTime.Now.ToString("HH:mm:ss")).Append(',').Append(tick).Append(',').Append(GenDate.DaysPassed).Append(',')
                        .Append(Find.TickManager.CurTimeSpeed).Append(',').Append(lastTick < 0 ? "" : realSeconds.ToString("F1")).Append(',')
                        .Append(avgTick).Append(',').Append(avgFrame).Append(',')
                        .Append(comp == null ? "0.0" : comp.lastDailyMs.ToString("F1")).Append(',').Append(WorldParty.All.Count).Append(',').Append(Find.Maps.Count).Append(',').Append(pawns)
                        .Append(totals).Append('\n');
                    File.AppendAllText(filePath, line.ToString());
                }
                catch (IOException e)
                {
                    LWLog.Warning("performance log: " + e.Message);
                    filePath = null;
                }
            }
            lastStamp = now;
            lastTick = tick;
        }
    }
}
