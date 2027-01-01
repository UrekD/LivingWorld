using System;
using System.Collections.Generic;
using System.Diagnostics;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>Before the landing, the world lives through some years in fast mode (no parties on the map, no letters, every
    /// expedition resolved at once), so a new game starts with a chronicle reaching back into wars, ruins and new towns.</summary>
    public static class WorldHistory
    {
        /// <summary>The longest history there is: the int tick clock holds it (the oldest stamp at 550 years is about -2.0e9),
        /// and ordinary worlds stop at <see cref="NormalHistoryYears"/>.</summary>
        public const int MaxYears = 550;

        /// <summary>The most history an ordinary world runs; developer mode (and the history / history-long test plans) reaches
        /// <see cref="MaxYears"/>.</summary>
        internal const int NormalHistoryYears = 100;

        /// <summary>The running history's length in years (-1: none runs), the day it is on, and how many factions lived when
        /// it began (-1: not counted yet).</summary>
        private static int runYears = -1, runDay, initialLiving = -1;
        /// <summary>Queries of <see cref="SettlementOps.CanFall"/> the floor of living factions refused in the last history
        /// (a query count for the report; prevented falls are decided in Military).</summary>
        internal static int StatFloorRefused;

        /// <summary>Days with no last-town fall at the start of a history of this many years: all of a short one (under
        /// <c>fallGraceFullYears</c>), then a third of the history, within <c>fallGraceMinYears</c> and <c>fallGraceMaxYears</c>.</summary>
        internal static int GraceDays(int years) =>
            (years < Tuning.T.fallGraceFullYears ? years : System.Math.Min(years, System.Math.Max(Tuning.T.fallGraceMinYears, System.Math.Min(Tuning.T.fallGraceMaxYears, years / 3)))) * GenDate.DaysPerYear;

        /// <summary>In history, no faction loses its last town yet: the grace of the running history (history that
        /// <see cref="Generate"/> does not run has no end).</summary>
        internal static bool InGrace => runYears < 0 || runDay < GraceDays(runYears);

        private static int Living(LivingWorldComponent comp)
        {
            int n = 0;
            foreach (FactionState fs in comp.livingStates)
                if (fs.faction != null && !fs.faction.defeated && fs.settlements.Count > 0 && FactionState.IsSimulated(fs.faction)) n++;
            return n;
        }

        /// <summary>The living factions are at the floor (the larger of <c>minLivingFactions</c> and <c>minLivingShare</c> of
        /// those at the start): another fall is refused.</summary>
        internal static bool AtFloor()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) return false;
            int living = Living(comp);
            if (initialLiving < 0) initialLiving = living;
            int floor = System.Math.Max(Tuning.T.minLivingFactions, (int)System.Math.Ceiling(Tuning.T.minLivingShare * initialLiving));
            return living <= floor;
        }

        /// <summary>The year of the running history (0 on its first day).</summary>
        public static int RunYear => System.Math.Max(0, runDay) / GenDate.DaysPerYear;

        /// <summary>true while a history runs (either driver); the autotest harness must not tick through it, like a long event.</summary>
        public static bool Running => runYears >= 0;

        /// <summary>Days completed so far in the running history (0 before the first day, 0 when none runs).</summary>
        public static int ProgressDays => runYears < 0 ? 0 : runDay + 1;

        /// <summary>The days the running history totals (0 when none runs).</summary>
        public static int ProgressTotalDays => runYears < 0 ? 0 : runYears * GenDate.DaysPerYear;

        /// <summary>The last history ran chunked (the pump between frames), not synchronously (for the equivalence checks).</summary>
        internal static bool LastWasChunked;

        /// <summary>The years the last <see cref="Generate"/> ran (after the clamp), for the checks.</summary>
        internal static int LastYearsUsed = -1;

        /// <summary>A length in years limited to [0, <see cref="MaxYears"/>]; a longer request is logged, never cut silently.</summary>
        public static int ClampYears(int years)
        {
            if (years > MaxYears)
            {
                LWLog.Error($"history of {years} years requested, the longest supported is {MaxYears}; using {MaxYears}");
                return MaxYears;
            }
            return years < 0 ? 0 : years;
        }

        /// <summary>The years a new world actually runs: hard-clamped to [0, <see cref="MaxYears"/>], then capped at
        /// <see cref="NormalHistoryYears"/> unless developer mode is on (stored larger values stay dormant); pure, logs nothing.</summary>
        internal static int EffectiveHistoryYears(int requested, bool devMode)
        {
            int years = System.Math.Clamp(requested, 0, MaxYears);
            return devMode ? years : System.Math.Min(years, NormalHistoryYears);
        }

        /// <summary>The days a history of this many years runs (clamped like <see cref="ClampYears"/>).</summary>
        public static int DaysFor(int years) => ClampYears(years) * GenDate.DaysPerYear;

        // A daily shift preserves phase. Include ruler staggering and future deadlines when checking
        // for the reserved Never stamp. Founding and occupation reserve -1 on actual simulation days.
        internal static bool FitsHistory(int days, int gameTick, int absTick, int protectDays)
        {
            const long day = GenDate.TicksPerDay, year = GenDate.TicksPerYear;
            var t = Tuning.T;
            if (days <= 0 || gameTick < 0 || gameTick > day || absTick < 0 || protectDays < 0 ||
                t.darkAgeMinYears < 0 || t.darkAgeMaxYears < 0 || t.roadPlanBackoffDays < 0 || t.roadAbandonBackoffDays < 0)
                return false;

            long span = days * day;
            long protection = protectDays * day;
            long forward = System.Math.Max(System.Math.Max(t.darkAgeMinYears, t.darkAgeMaxYears) * year,
                System.Math.Max(t.roadPlanBackoffDays, t.roadAbandonBackoffDays) * day);
            long earliest = gameTick - span - (GenDate.DaysPerYear - 1) * day;
            long latest = gameTick - day + forward;
            if (span >= int.MaxValue - year || protection > int.MaxValue || forward > int.MaxValue ||
                earliest < int.MinValue || latest > int.MaxValue ||
                absTick - span - System.Math.Max(protection, year) < int.MinValue || absTick - day + year > int.MaxValue)
                return false;

            if (earliest <= FactionState.Never && FactionState.Never <= latest &&
                (gameTick - (long)FactionState.Never) % day == 0) return false;
            return gameTick != day - 1;
        }

        // ---- State of the running history, shared by the synchronous and the chunked driver ----
        private static LivingWorldComponent runComp;
        private static int runDaysTotal, runNextD;
        private static Stopwatch runSw;
        private static HistoryScope runScope;
        private static bool runObserve, runCompleted;
        private static TimeSpeed runPrevSpeed;
        private static bool runPaused;
        private static Window runWindow;

        // Post-generation time-lapse replay: the run's events plus the landing's opening, each with the territory
        // picture it was recorded at (Off records nothing), so the replay can drive the world map.
        private static readonly List<ChronicleEntry> replayEvents = new List<ChronicleEntry>();
        // The panel's exact step boundaries depend on the final event count. Share each town's unchanged
        // fields across revisions, keeping its position in the array and daily population tie-break exactly.
        private static readonly List<(int source, float priority)[]> replayPictures = new();
        private static readonly List<TerritorySource> replaySources = new();
        private static readonly Dictionary<int, int> replayLatestSource = new();
        private static readonly List<int> replayEventPicture = new List<int>(); // shorter than replayEvents while events wait for the day after theirs
        private static TerritorySource[] replayBefore; // the towns before the first event
        private static int replayLastPictureRevision = -1;
        private static int replayCursor = -1; // -1: not playing
        private static bool replayPublished;
        private static TerritorySource[] replayFinalSources; // the final picture, taken before the first replay publish
        private static HistoryTimeLapseMode replayMode; // the run's effective mode, taken while the hook still owns it
        private static HistoryReplayPanel replayPanel;
        private static bool replayPreLanding; // End captures the hook's ownership before it drops
        private static int replayShown = -1; // the event the current step names: the weightiest of those it covers
        private static bool replayFailed; // the last replay stopped over an error; the history itself is not touched by it
        // Test-only fault: throws from a replay publish once ReplayFaultAfterPublishes publishes succeeded.
        internal static Exception ReplayFault;
        internal static int ReplayFaultAfterPublishes;
        // Test-only fault: keeps every recorded event without a picture (the replay fails over it, the history does not).
        internal static bool TestRecordWithoutPicture;
        private static int replayPublishFails, replayPublishesDone, replayFaultsFired;

        /// <summary>Set by the Skip button (or a test): the pump takes longer slices, the map is not redrawn and no replay follows -
        /// the same days in the same order.</summary>
        private static bool runSkip;

        /// <summary>true while a skipped history runs its remaining days.</summary>
        internal static bool Skipping => runSkip;

        /// <summary>Test-only: a skipped history is replayed all the same (the tour shows Skip and the replay in one chain).</summary>
        internal static bool TestReplayAfterSkip;

        private static bool SkipsReplay => runSkip && !TestReplayAfterSkip;

        // The ETA's recent-window ring: per-year cost grows with the towns, so the run average systematically
        // under-estimates the tail; the recent window does not. Display only, no sim state from it.
        internal const int EtaWindowDays = 45;
        private static readonly long[] etaWindowMs = new long[4];
        private static int etaWindowCount, etaWindowSlot, etaWindowStartDay;
        private static long etaWindowStartMs;

        /// <summary>The pump of the running history, bound to the game it was armed for (null when no history runs);
        /// only this instance steps, and stray or earlier-game pumps are inert.</summary>
        private static HistoryPump runPump;

        /// <summary>The game the running history was started for (null when none runs); a game replaced mid-pump leaves its
        /// run's statics behind, so the abandoned run is reset when the ownership changes.</summary>
        private static Game runGame;

        /// <summary>True when the running history aborted half way: the world is partially generated and its live hooks must not
        /// run on it; the per-game copy is <see cref="LivingWorldComponent.historyFailed"/>, cleared on every game init.</summary>
        public static bool Failed { get; private set; }

        /// <summary>Set only after a completed Tail, cleared by every Begin and every abort: the chain's proof that a
        /// history landed. The component's historyDone is not that proof - it is set before the run starts.</summary>
        internal static bool Landed { get; private set; }

        /// <summary>Set when the last Begin refused over an unsafe tick: the run will not retry, its timing is final.</summary>
        internal static bool BeginRefusedUnsafe { get; private set; }

        /// <summary>Clears the refusal marker when a new start takes over: the marker belongs to one game's attempt.</summary>
        internal static void ClearBeginRefusedUnsafe() => BeginRefusedUnsafe = false;

        /// <summary>Clears the session-wide abort markers on every game init (LivingWorldComponent.FinalizeInit calls it).</summary>
        internal static void ResetFailed() { Failed = false; Landed = false; replayFailed = false; }

        /// <summary>Test-only fault: when set, the landing (<see cref="Tail"/>) throws it before touching the world, a real
        /// thrown landing through the real abort path; tests set and clear it, normal runs leave it null.</summary>
        internal static Exception LandingFault;

        /// <summary>Test-only fault: thrown from the chunked hold setup (pause/window) after Begin, through the real abort path.</summary>
        internal static Exception WindowSetupFault;

        /// <summary>Test-only: while set, the chunked pump advances no day past <see cref="TestPauseDay"/> (Skip overrides it). The
        /// deterministic mid-history fixture of the tour (its Skip click) and of the page chain (its regeneration).</summary>
        internal static bool TestPause;
        /// <summary>Test-only: the completed days <see cref="TestPause"/> holds the run at (0: its start).</summary>
        internal static int TestPauseDay;
        private static bool TestPauseHolds => TestPause && !runSkip && ProgressDays >= TestPauseDay;
        private static bool testPauseLogged;

        /// <summary>One unit of work with the caller's rand state pushed before it and restored after it in a finally; a slice
        /// never spans a frame, so unrelated draws between slices consume the caller's stream instead of the history's.</summary>
        private static void Slice(Action body)
        {
            Rand.PushState();
            try
            {
                body();
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>Everything both drivers do before the first day: the clamp, the safety guard, the seed push, the counters;
        /// false when the history is skipped unsafe (the guard path, as in the synchronous driver).</summary>
        private static bool Begin(LivingWorldComponent comp, int years)
        {
            BeginRefusedUnsafe = false;
            if (runYears >= 0)
            {
                // One history at a time: a second Begin over the live run's state would silently rewrite it.
                if (runGame != null && !ReferenceEquals(runGame, Current.Game))
                    ResetAbandoned();
                else
                {
                    LWLog.Error($"history of {years} years requested while a {runYears}-year history is running; refusing the second");
                    return false;
                }
            }
            years = ClampYears(years);
            LastYearsUsed = years;
            Landed = false;
            int days = years * GenDate.DaysPerYear;
            int gameTick = Find.TickManager.TicksGame, absTick = SimClock.TicksAbs;
            if (days > 0 && !FitsHistory(days, gameTick, absTick, Tuning.T.newsProtectDays))
            {
                LastYearsUsed = 0;
                comp.historyDone = true;
                BeginRefusedUnsafe = true;
                LWLog.Error($"Skipped unsafe {years}-year history at game tick {gameTick}, absolute tick {absTick}");
                return false;
            }
            runObserve = Testing.AutoTest.Active && Testing.AutoTest.Plan == "history-long";
            if (runObserve) Testing.HistoryLimitChecks.ObserveBoundary(comp, years, false);
            runSw = Stopwatch.StartNew();
            Failed = false;
            comp.historyFailed = false;
            comp.lw_historySkipped = null;
            runScope = null;
            runYears = years;
            runGame = Current.Game; // Begin runs inside the starting game's own tick (StartHistory)
            runDay = -1; // no day completed yet; SimulateHistoryDay sets it before each day
            runComp = comp;
            runDaysTotal = days;
            runNextD = days;
            runCompleted = false;
            runSkip = false;
            etaWindowCount = 0;
            etaWindowSlot = 0;
            etaWindowStartDay = 0;
            etaWindowStartMs = 0;
            initialLiving = Living(comp); // the floor counts from the world as history begins (0: not built yet)
            if (initialLiving == 0) initialLiving = -1;
            StatFloorRefused = 0;
            ReplayStop(); // headless hosts never draw the replay panel shut
            replayPreLanding = false;
            ReplayRecorded = 0;
            replayFaultsFired = 0;
            replayFailed = false;
            return true;
        }

        /// <summary>One day of the history: the loop body of both drivers, the same in content and order.</summary>
        private static void SimulateHistoryDay(int d)
        {
            // Re-establish the history's rand point before every day: between chunks other systems draw from the same static
            // stream, and (seed, iterations) fully determines it, so restoring both replays it exactly.
            InstallRandPosition();
            runDay = runDaysTotal - d;
            runScope.SetOffset(checked((int)(-(long)d * GenDate.TicksPerDay)));
            if (runObserve) Testing.HistoryLimitChecks.ObserveDay(runComp, d, false);
            int waiting = replayEvents.Count; // 0 without a replay
            HistoryPeople.InDay = true;
            try { runComp.DailyStep(); }
            finally { HistoryPeople.InDay = false; }
            // The day's picture is taken before its events: the one just published shows what the days before it did. The replay depends
            // on this call: without it every event waits for Tail and gets the final picture.
            if (waiting > 0) ReplayAttachPicture(waiting);
            if (runObserve) Testing.HistoryLimitChecks.ObserveDay(runComp, d, true);
            Testing.DeterminismLog.Day(runComp, runDaysTotal - d);
            if (Testing.AutoTest.Active && d % GenDate.DaysPerYear == 0) Testing.WorldChecks.LogYear(runYears - d / GenDate.DaysPerYear);
            // Long developer histories are watched as they run: one line per 50 completed years, past the ordinary cap (never at 100).
            if (runYears > NormalHistoryYears && (runDay + 1) % GenDate.DaysPerYear == 0 && (runDay + 1) / GenDate.DaysPerYear % 50 == 0)
                LWLog.Message($"[debug] history: {(runDay + 1) / GenDate.DaysPerYear} of {runYears} years, day {runDay + 1}, {runSw.ElapsedMilliseconds} ms elapsed");
            runRandIterations = (uint)randIterationsField.GetValue(null); // the replay point for the next chunk
            UpdateEtaWindow();
        }

        private static void UpdateEtaWindow()
        {
            int completed = runDay + 1;
            if (completed - etaWindowStartDay < EtaWindowDays) return;
            long now = runSw.ElapsedMilliseconds;
            etaWindowMs[etaWindowSlot] = now - etaWindowStartMs;
            etaWindowSlot = (etaWindowSlot + 1) % etaWindowMs.Length;
            if (etaWindowCount < etaWindowMs.Length) etaWindowCount++;
            etaWindowStartDay = completed;
            etaWindowStartMs = now;
        }

        /// <summary>The estimated milliseconds left in the running history (0 when none runs or none is left);
        /// <paramref name="rough"/> when no full window exists yet.</summary>
        internal static long EstimateRemainingMs(out bool rough)
        {
            rough = false;
            int daysLeft = ProgressTotalDays - ProgressDays;
            if (runYears < 0 || daysLeft <= 0) return 0;
            if (etaWindowCount > 0)
                return WindowEstimateMs(etaWindowMs[(etaWindowSlot + etaWindowMs.Length - 1) % etaWindowMs.Length], daysLeft);
            rough = true;
            return RoughEstimateMs(runSw.ElapsedMilliseconds, ProgressDays, daysLeft);
        }

        /// <summary>Pure ETA arithmetic: ms left from a completed window's cost.</summary>
        internal static long WindowEstimateMs(long windowMs, int daysLeft) =>
            System.Math.Max(0, (long)(windowMs / (double)EtaWindowDays * daysLeft));

        /// <summary>Pure ETA arithmetic: ms left from the run average (the double cast keeps a sub-1 ms/day rate).</summary>
        internal static long RoughEstimateMs(long elapsedMs, int done, int daysLeft) =>
            done <= 0 ? 0 : System.Math.Max(0, (long)((double)elapsedMs / done * daysLeft));

        /// <summary>true while days remain but the estimate says under a second and a half: the windows show
        /// "almost done" instead of a zero countdown.</summary>
        internal static bool AlmostDone => runYears >= 0 && ProgressDays < ProgressTotalDays && EstimateRemainingMs(out _) < 1500;

        /// <summary>Stops the replay and forgets it: the map goes back to the final picture, rebuilt from the live state.</summary>
        internal static void ReplayStop()
        {
            HistoryReplayPanel panel = replayPanel;
            bool published = replayPublished, shown = HistoryReplayMap.Showing;
            ForgetReplay();
            panel?.Close(false);
            if (shown) HistoryReplayMap.RedrawTownMeshes();
            if (published)
            {
                Territory.Rebuild(LivingWorldComponent.Instance);
                WorldOverlay.InvalidateAll();
            }
        }

        /// <summary>Drops everything a replay holds and touches nothing else, neither windows nor the map: a new world's
        /// component calls it, on the thread that generates the world.</summary>
        internal static void ForgetReplay()
        {
            replayCursor = -1;
            replayShown = -1;
            replayPublished = false;
            replayPanel = null;
            replayEvents.Clear();
            replayPictures.Clear();
            replaySources.Clear();
            replaySources.TrimExcess();
            replayLatestSource.Clear();
            replayEventPicture.Clear();
            replayLastPictureRevision = -1;
            replayBefore = null;
            replayFinalSources = null;
            HistoryReplayMap.Clear();
        }

        internal static bool ReplayPlaying => replayCursor >= 0;

        /// <summary>The last event the replay has reached (-1: not playing); the map shows the world after it.</summary>
        internal static int ReplayCursor => replayCursor;

        /// <summary>The event the current step names (null: not playing).</summary>
        internal static ChronicleEntry ReplayShown => replayCursor >= 0 && replayShown >= 0 ? replayEvents[replayShown] : null;

        /// <summary>The events the last run recorded, kept when the replay ends (for the checks).</summary>
        internal static int ReplayRecorded { get; private set; }

        // A long history puts several events into one step: of the key events by their number, of all events by the time the texts take.
        private const int ReplayMaxSteps = 20; // after the first event
        internal const float ReplayFullMaxSeconds = 300f;
        private const float ReplayMinSeconds = 4f, ReplayLookSeconds = 1.5f, ReplaySecondsPerWord = 0.35f;

        /// <summary>The events one step of the panel covers after the first event.</summary>
        internal static int ReplayEventsPerStep(List<ChronicleEntry> events, HistoryTimeLapseMode mode)
        {
            if (mode != HistoryTimeLapseMode.Full) return System.Math.Max(1, (events.Count - 2 + ReplayMaxSteps) / ReplayMaxSteps);
            int perStep = System.Math.Max(1, (int)(events.Count * ReplayMinSeconds / ReplayFullMaxSeconds)); // fewer never fit
            while (perStep < events.Count && ReplayTotalSeconds(events, perStep) > ReplayFullMaxSeconds) perStep++;
            return perStep;
        }

        /// <summary>The seconds a replay plays from its first event to its end when nobody stops it.</summary>
        internal static float ReplayTotalSeconds(List<ChronicleEntry> events, int perStep)
        {
            float seconds = ReplaySeconds(events[0].text);
            for (int from = 1; from < events.Count; from += perStep)
                seconds += ReplaySeconds(events[ReplayHeadline(events, from, System.Math.Min(from + perStep, events.Count) - 1)].text);
            return seconds;
        }

        /// <summary>The seconds a text stays: a slow reader finishes it, however many events follow.</summary>
        internal static float ReplaySeconds(string text)
        {
            int words = text?.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length ?? 0;
            return System.Math.Max(ReplayMinSeconds, ReplayLookSeconds + ReplaySecondsPerWord * words);
        }

        /// <summary>The event the step before the cursor's ends on (the first event at the start).</summary>
        internal static int ReplayPrevious(int cursor, int perStep) => System.Math.Max(0, (cursor - 1) / perStep * perStep);

        /// <summary>The event the step after the cursor's ends on (the last event at the end).</summary>
        internal static int ReplayNext(int cursor, int perStep, int events) => System.Math.Min((cursor / perStep + 1) * perStep, events - 1);

        /// <summary>The event to name out of <paramref name="from"/>..<paramref name="to"/>: the weightiest, then one with a place on the
        /// map, then the latest. The entry that closes the history always names its step.</summary>
        internal static int ReplayHeadline(List<ChronicleEntry> events, int from, int to)
        {
            if (events[to].def == LWChronicleDefOf.LW_StoryBegins) return to;
            int best = to, bestWeight = -1;
            for (int i = to; i >= from; i--)
            {
                int weight = 2 * (int)events[i].def.importance + (events[i].tile.Valid ? 1 : 0);
                if (weight > bestWeight) { best = i; bestWeight = weight; }
            }
            return best;
        }

        /// <summary>The year of the last history an entry of it was recorded in, counted from 1. The replay shows no calendar date:
        /// the dates are the landing's, and it is not chosen yet.</summary>
        internal static int ReplayYearOf(ChronicleEntry e)
        {
            long since = e.ticksAbs - SimClock.FrozenTicksAbs + (long)LastYearsUsed * GenDate.TicksPerYear;
            return (int)System.Math.Clamp(since / GenDate.TicksPerYear + 1, 1L, System.Math.Max(1, LastYearsUsed));
        }

        /// <summary>The final picture as of the last publish before the replay started (null when none).</summary>
        internal static TerritorySource[] ReplayFinalPicture => replayFinalSources;

        /// <summary>The recorded replay events.</summary>
        internal static List<ChronicleEntry> ReplayEvents => replayEvents;

        /// <summary>The replay panel when one is open (null on headless hosts).</summary>
        internal static HistoryReplayPanel ReplayPanel => replayPanel;

        /// <summary>False publishes this replay refused (the headless proof fails on any).</summary>
        internal static int ReplayPublishFails => replayPublishFails;

        /// <summary>True when the last replay stopped over an error; the history landed all the same.</summary>
        internal static bool ReplayFailed => replayFailed;

        /// <summary>true once this replay published a picture (ReplayStop restores the map when it did).</summary>
        internal static bool ReplayPublished => replayPublished;

        /// <summary>Throws the injected replay fault (the cleanup case asserts it fired exactly once).</summary>
        internal static int ReplayFaultsFired => replayFaultsFired;

        /// <summary>The picture index an event carries (-1: none recorded with it).</summary>
        internal static int ReplayPictureOf(int eventIndex) => replayEventPicture[eventIndex];

        /// <summary>The recorded picture at an index.</summary>
        internal static TerritorySource[] ReplayPicture(int pictureIndex)
        {
            var picture = replayPictures[pictureIndex];
            var sources = new TerritorySource[picture.Length];
            for (int i = 0; i < picture.Length; i++)
            {
                sources[i] = replaySources[picture[i].source];
                sources[i].priority = picture[i].priority;
            }
            return sources;
        }

        private static int ReplaySource(TerritorySource source)
        {
            if (replayLatestSource.TryGetValue(source.objectId, out int index))
            {
                TerritorySource old = replaySources[index];
                if (ReferenceEquals(old.obj, source.obj) && old.tile == source.tile && old.reach == source.reach
                    && ReferenceEquals(old.faction, source.faction) && old.factionId == source.factionId
                    && old.color.Equals(source.color) && old.player == source.player) return index;
            }
            replayLatestSource[source.objectId] = replaySources.Count;
            replaySources.Add(source);
            return replaySources.Count - 1;
        }

        /// <summary>Records an entry for the post-generation replay: Light keeps key events, Full every recorded
        /// event, Off nothing, and nothing once Skip was pressed; each kept event gets the picture of the towns after its day (deduplicated by revision).</summary>
        internal static void ReplayRecord(ChronicleEntry e)
        {
            if (!LandingHistory.Hooked || SkipsReplay) return; // only a hooked pre-landing run replays; the live flow records nothing
            ReplayRecordAt(e, HistoryTimeLapse.EffectiveMode);
        }

        /// <summary>Records the landing's opening entry: the tail runs after the hook dropped, so the ownership
        /// comes from the run's captured replayPreLanding/replayMode instead.</summary>
        private static void ReplayRecordOpening(ChronicleEntry e)
        {
            if (e != null && replayPreLanding) ReplayRecordAt(e, replayMode);
        }

        private static void ReplayRecordAt(ChronicleEntry e, HistoryTimeLapseMode mode)
        {
            if (mode == HistoryTimeLapseMode.Off) return;
            if (mode != HistoryTimeLapseMode.Full && e.def.importance < ChronicleImportance.Notable) return;
            TerritorySnapshot snap = Territory.Current;
            if (snap == null) return; // no picture to replay the event on: a picture-less event is never recorded
            if (replayEvents.Count == 0) replayBefore = (TerritorySource[])snap.sources.Clone();
            replayEvents.Add(e);
            ReplayRecorded++;
        }

        /// <summary>Gives the published picture to the events still waiting for theirs, up to <paramref name="count"/> of all.</summary>
        private static void ReplayAttachPicture(int count)
        {
            if (replayEventPicture.Count >= count) return;
            TerritorySnapshot snap = Territory.Current;
            if (snap != null && (snap.revision != replayLastPictureRevision || replayPictures.Count == 0))
            {
                replayLastPictureRevision = snap.revision;
                var picture = new (int source, float priority)[snap.sources.Length];
                for (int i = 0; i < picture.Length; i++)
                    picture[i] = (ReplaySource(snap.sources[i]), snap.sources[i].priority);
                replayPictures.Add(picture);
            }
            while (replayEventPicture.Count < count)
                replayEventPicture.Add(snap == null || TestRecordWithoutPicture ? -1 : replayPictures.Count - 1);
        }

        /// <summary>Advances the replay by this many events and publishes the last one's picture on the map (the panel's timer
        /// and the headless check drive it); stepping past the last event ends it.</summary>
        internal static void ReplayStep(int count = 1)
        {
            if (replayCursor < 0) return;
            if (replayCursor >= replayEvents.Count - 1)
            {
                ReplayStop();
                return;
            }
            int from = replayCursor + 1;
            replayCursor = System.Math.Min(replayCursor + count, replayEvents.Count - 1);
            try { ReplayApply(from); }
            catch (Exception e) { ReplayFail(e.GetBaseException().Message); }
        }

        /// <summary>Shows the step that ends on this event, forward or back; the last event does not end the replay here. The view turns
        /// to it even after the player moved the map: the step was asked for.</summary>
        internal static void ReplayGoTo(int to, int perStep)
        {
            if (replayCursor < 0 || to == replayCursor || to < 0 || to >= replayEvents.Count) return;
            replayCursor = to;
            HistoryReplayMap.FollowAgain();
            try { ReplayApply(to == 0 ? 0 : (to - 1) / perStep * perStep + 1); }
            catch (Exception e) { ReplayFail(e.GetBaseException().Message); }
        }

        /// <summary>Shows the world after the cursor's event; the events from <paramref name="from"/> on are this step's.</summary>
        private static void ReplayApply(int from)
        {
            int pic = replayEventPicture[replayCursor];
            if (pic < 0) { ReplayFail($"recorded event {replayCursor} carries no picture"); return; }
            if (ReplayFault != null && replayPublishesDone >= ReplayFaultAfterPublishes)
            {
                replayFaultsFired++;
                throw ReplayFault;
            }
            TerritorySource[] sources = ReplayPicture(pic);
            if (!Territory.ReplayPublish(sources))
            {
                replayPublishFails++;
                ReplayFail($"the publish of event {replayCursor}'s picture was refused");
                return;
            }
            replayPublished = true;
            replayPublishesDone++;
            replayShown = ReplayHeadline(replayEvents, from, replayCursor);
            // What the step changed, the same whichever way it was reached: against the last event before it with another picture.
            int before = from - 1;
            while (before >= 0 && replayEventPicture[before] == pic) before--;
            HistoryReplayMap.Show(before >= 0 ? ReplayPicture(replayEventPicture[before]) : replayBefore, sources, replayEvents[replayShown]);
        }

        /// <summary>An error ends the replay and nothing else: it is a show over a finished history, and the player may land.</summary>
        private static void ReplayFail(string why)
        {
            replayFailed = true;
            LWLog.Error($"[LivingWorld:history-chunk] replay failed: {why}; the history itself is complete");
            ReplayStop();
        }

        /// <summary>The player skipped the wait (the lapse panel's button): the pump takes longer slices and the replay is left
        /// out; the run finishes and lands as usual.</summary>
        internal static void RequestSkip()
        {
            if (runYears < 0 || runSkip) return;
            runSkip = true;
            if (SkipsReplay)
            {
                ForgetReplay(); // no replay follows: its pictures need not wait for the end
                ReplayRecorded = 0;
            }
            LWLog.Message("[LivingWorld:history-chunk] the player skipped the rest of the history");
        }

        /// <summary>The mode the last run replayed in (what the gate ended at, self-throttle included).</summary>
        internal static HistoryTimeLapseMode LastReplayMode => replayMode;

        private static void End()
        {
            replayPreLanding = LandingHistory.Hooked && !SkipsReplay; // captured before the hook drops: Tail starts the replay with it
            replayMode = HistoryTimeLapse.EffectiveMode; // the hook still owns the run: the gate's mode comes with it
            runScope?.Dispose();
            runScope = null;
            runYears = -1;
            runGame = null;
            runSkip = false;
            LandingHistory.ClearHook(); // the run ended: the time-lapse gate must not touch any later flow
            // The landing runs in history's stream; its slice restores the caller's rand state, so Tail runs outside it.
            if (runCompleted) Slice(() => { InstallRandPosition(); Rulers.SettleHistory(runComp); });
        }

        // The history's own stream position, carried between slices (Verse.Rand's seed/iterations); the caller's state is
        // never held here, so nothing of the run is installed across a frame.
        private static uint runHistorySeed;
        private static uint runRandIterations; // the stream position after the last completed day
        private static System.Reflection.FieldInfo randSeedField;
        private static System.Reflection.FieldInfo randIterationsField;

        /// <summary>Installs the history's stream position (the replay point carried between slices).</summary>
        private static void InstallRandPosition()
        {
            EnsureRandFields();
            randSeedField.SetValue(null, runHistorySeed);
            randIterationsField.SetValue(null, runRandIterations);
        }

        private static void SeedRandFromHistory()
        {
            EnsureRandFields();
            runHistorySeed = (uint)(GenText.StableStringHash(Find.World.info.seedString) ^ 0x4C57);
            randSeedField.SetValue(null, runHistorySeed);
            randIterationsField.SetValue(null, 0u);
            runRandIterations = 0u;
        }

        private static void EnsureRandFields()
        {
            if (randSeedField == null)
            {
                randSeedField = typeof(Rand).GetField("seed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                randIterationsField = typeof(Rand).GetField("iterations", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            }
        }

        private static void Tail(LivingWorldComponent comp)
        {
            if (LandingFault != null) throw LandingFault; // test-only fault through the real abort path
            int years = LastYearsUsed;
            comp.historyDone = true;
            Territory.Rebuild(comp); // the picture the player lands in
            WorldOverlay.InvalidateAll();
            Roads.Notify_HistoryEnded(); // the roads layer is redrawn once, not for every road history laid
            ChronicleEventDef def = LWChronicleDefOf.LW_StoryBegins;
            // The chunked pump leaves the live clock behind and Tail runs after the history scope is gone: stamp the landing
            // entry at the tick history was generated from, the frozen base, identical on both paths and across runs.
            ChronicleEntry opening = comp.chronicle.Record(def, def.text.Formatted(CountLabel.Of("LW_Count_Years", years).StripTags().Named("YEARS")).Resolve(), silent: true, ticksAbs: SimClock.FrozenTicksAbs);
            ReplayRecordOpening(opening); // the replay ends on the picture the player lands in
            ReplayAttachPicture(replayEvents.Count);
            if (runObserve) Testing.HistoryLimitChecks.ObserveBoundary(comp, years, true);
            try
            {
                ChoiceLetter_FirstRun.SendOnce(comp);
            }
            catch (Exception e)
            {
                LWLog.Warning("welcome letter: " + e); // a letter must never fail a history that is complete
            }
            HistoryPeople.WarnSilentHooks();
            Testing.FirstRunChecks.OnLanded(comp);
            LWLog.Message($"history: {years} years in {runSw.ElapsedMilliseconds} ms, {comp.chronicle.Count} chronicle entries" + (comp.lw_historySkipped == null ? "" : ", partial: a town or people was left out on some days"));
            if (Testing.AutoTest.Active) Testing.TownMapChecks.LogLanding(comp);
            Testing.HistoryChunkChecks.OnHistoryDone(comp); // gates itself: autotest or LIVINGWORLD_CHUNK_DIGEST=1
            Landed = true; // only now: a throw above routes to Abort
            try { TryStartReplay(); }
            catch (Exception e) { ReplayFail(e.GetBaseException().Message); }
        }

        /// <summary>Starts the post-generation replay of the recorded events on the world map: the panel steps it
        /// where windows draw, the state runs headless.</summary>
        private static void TryStartReplay()
        {
            HistoryTimeLapseMode mode = replayMode;
            replayPublishFails = 0;
            replayPublishesDone = 0;
            bool windowsDraw = !Testing.AutoTest.Active || Testing.AutoTest.Plan == "uitour"
                || System.Environment.GetEnvironmentVariable("LW_PROGRESS_WINDOW_IN_AUTOTEST") == "1";
            windowsDraw &= Find.WindowStack != null;
            // No replay without its page: the player went back while the history ran, and nothing would ever step or stop it.
            if (!replayPreLanding || mode == HistoryTimeLapseMode.Off || replayEvents.Count == 0
                || (windowsDraw && Find.WindowStack.WindowOfType<Page_SelectStartingSite>() == null))
            {
                ForgetReplay();
                return;
            }
            replayCursor = 0;
            replayFinalSources = Territory.Current != null ? (TerritorySource[])Territory.Current.sources.Clone() : null;
            ReplayApply(0); // the map opens on the oldest recorded event
            if (replayCursor < 0) return; // refused
            if (windowsDraw)
            {
                replayPanel = new HistoryReplayPanel(replayEvents, mode);
                Find.WindowStack.Add(replayPanel);
            }
            LWLog.Message($"[LivingWorld:history-chunk] replay: {replayEvents.Count} events ({mode}) recorded for the world-map replay");
        }

        /// <summary>The whole history in one call: the old synchronous path, kept as the reference for the equivalence checks.</summary>
        public static bool Generate(LivingWorldComponent comp, int years)
        {
            if (!Begin(comp, years)) return false;
            LastWasChunked = false;
            try
            {
                // One slice for the whole synchronous run: the days keep the pushed rand state (stack depth 1, as the
                // frozen goldens record) and the caller's stream comes back when the run ends.
                Slice(() =>
                {
                    Initialize();
                    for (int d = runDaysTotal; d > 0; d--) SimulateHistoryDay(d);
                    runCompleted = true;
                });
            }
            catch (Exception e)
            {
                Abort(e, "sync");
            }
            try
            {
                // Mirrors FinishChunked: the settlement and the landing share one try, so a throw from either is routed
                // through Abort, marking the component as well as the static flag.
                End();
                if (!Failed) Tail(comp);
                LandingSettle.SettleLive(comp);
            }
            catch (Exception e)
            {
                Abort(e, "sync-finish");
            }
            finally
            {
                runComp = null; // The component is released only after a successful landing or an abort marker.
            }
            return true;
        }

        /// <summary>The initialization slice, shared by both drivers: the history's stream, the id alignment and the day=start
        /// checksum all happen inside one pushed rand state, so every day line sees the same stream position.</summary>
        private static void Initialize()
        {
            Testing.HistoryChunkChecks.BeforeHistory(runComp); // gates itself: the plans that compare histories
            SeedRandFromHistory();
            HistoryPeople.Begin();
            Testing.DeterminismLog.Day(runComp, -1);
            runScope = SimClock.History(0);
        }

        /// <summary>The shipped path: the same days in the same order as <see cref="Generate"/>, advanced between frames by
        /// <see cref="HistoryPump"/> behind a progress window.</summary>
        public static bool GenerateChunked(LivingWorldComponent comp, int years)
        {
            // One pump bound to this exact game: Game.FillComponents has already reflected one into every game, so the run
            // arms that instance instead of adding a second one (two pumps would share the statics).
            HistoryPump pump = Current.Game?.GetComponent<HistoryPump>();
            if (pump == null) return Generate(comp, years); // no pump to arm: the synchronous path
            if (!Begin(comp, years)) return false;
            LastWasChunked = true;
            // The hold is established before the first slice in both modes: the engine pause first, and where it is refused
            // the progress window's forcePause holds the clock, even under autotest.
            try
            {
                runPrevSpeed = Find.TickManager.CurTimeSpeed;
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                runPaused = Find.TickManager.CurTimeSpeed == TimeSpeed.Paused; // the engine may refuse the pause at world start
                // Autotest suppresses the window except in the tour (or LW_PROGRESS_WINDOW_IN_AUTOTEST=1).
                if (WindowSetupFault != null) throw WindowSetupFault; // test-only: a failure inside the hold setup
                if (Find.WindowStack != null && (!Testing.AutoTest.Active || Testing.AutoTest.Plan == "uitour" || System.Environment.GetEnvironmentVariable("LW_PROGRESS_WINDOW_IN_AUTOTEST") == "1" || !runPaused))
                {
                    Window hold = LandingHistory.SuppressOpaqueWindow ? new HistoryLapsePanel() : new HistoryProgressWindow();
                    Find.WindowStack.Add(hold); // display, input absorption and forcePause: the engine's own hold on the clock
                    runWindow = hold;
                }
            }
            catch (Exception e)
            {
                Abort(e, "chunked-setup"); // the hold is transactional: a refused pause or window never leaves the run half-armed
                End();
                return true;
            }
            try
            {
                Slice(Initialize);
            }
            catch (Exception e)
            {
                Abort(e, "chunked-init");
                End();
                return true;
            }
            runPump = pump;
            pump.Arm(Current.Game);
            if (!runPaused)
            {
                if (Current.ProgramState != ProgramState.Playing)
                {
                    // The entry scene never ticks the world (Root_Entry does not reach the TickManager): no clock to hold.
                    LWLog.Message("[LivingWorld:history-chunk] the clock is not running in this scene (entry): nothing to hold");
                }
                else
                {
                    // The hold is verified, not assumed: a refused startup pause must be held by the window's forcePause, and
                    // with neither the autotest harness fails loudly on ticking frames.
                    bool held = Find.TickManager != null && Find.TickManager.Paused;
                if (runWindow != null && !held)
                    LWLog.Error("[LivingWorld:history-chunk] the progress window's forcePause is NOT holding the clock; the history runs unpaused");
                else
                {
                    string heldBy = runWindow != null ? "the progress window's forcePause (verified)" : "nothing (this run has no window): the frames tick the world on";
                    LWLog.Warning($"[LivingWorld:history-chunk] the engine refused the startup pause; the clock is held by {heldBy}");
                }
                }
            }
            LWLog.Message($"[LivingWorld:history-chunk] {years} years ({runDaysTotal} days), chunked at ~{HistoryPump.ChunkMs} ms/frame, paused={runPaused}");
            return true;
        }

        /// <summary>Logs the failure once, puts the clock, window, scope and rand state back, and marks the half-generated
        /// world so its live hooks never run; Tail is not run.</summary>
        private static void Abort(Exception e, string where)
        {
            if (Failed) return; // once per run
            Failed = true;
            Landed = false;
            if (runComp != null) runComp.historyFailed = true; // per game: the marker survives a load
            LWLog.Error($"[LivingWorld:history] ABORT ({where}): {e.GetBaseException().Message}; the world is left without a history and will not simulate");
            try
            {
                RestoreClockAndWindow();
                ReplayStop(); // a replay the throwing tail started must not survive the abort
                runScope?.Dispose(); // back to the live clock: an aborted run must not leave the world in the past
                runScope = null;
                runYears = -1;
                runGame = null;
                LandingHistory.ClearHook();
            }
            finally
            {
                runPump = null;
                runCompleted = false;
                runSkip = false;
                LandingSettle.SettleLive(runComp); // whatever failed above: the clock must not stay on history's base
            }
        }

        /// <summary>A start threw: drops a run that has simulated no day yet; false when the history ran, landed or failed.</summary>
        internal static bool DropUnstarted()
        {
            if (Failed || Landed || (runYears >= 0 && runDay >= 0)) return false;
            if (runYears >= 0) ResetAbandoned();
            return true;
        }

        /// <summary>Resets the running history's statics so a new Begin can start.</summary>
        internal static void ResetAbandoned()
        {
            LWLog.Message($"[LivingWorld:history] the {runYears}-year history was abandoned (its game or world was replaced); its state is reset");
            ReplayStop();
            if (ReferenceEquals(runGame, Current.Game)) RestoreClockAndWindow();
            else runWindow?.Close(false); // the clock is another game's, the window is still ours
            try { runScope?.Dispose(); }
            catch (Exception e) { LWLog.Error($"[LivingWorld:history] the abandoned scope could not be disposed: {e.GetBaseException().Message}"); }
            runScope = null;
            runYears = -1;
            runDay = -1;
            runComp = null;
            runGame = null;
            runPump = null;
            runCompleted = false;
            runPaused = false;
            runSkip = false;
            runWindow = null;
            LastWasChunked = false;
            Landed = false;
            LandingHistory.ClearHook();
        }

        /// <summary>true while the running history's world is not the current one.</summary>
        internal static bool RunningOnStaleWorld => runYears >= 0 && runComp != null && !ReferenceEquals(runComp.world, Find.World);

        /// <summary>Resets run state when the current world changes.</summary>
        internal static void ResetStaleRun()
        {
            if (RunningOnStaleWorld) ResetAbandoned();
        }

        /// <summary>Puts the clock and the progress window back, whatever went wrong (idempotent).</summary>
        private static void RestoreClockAndWindow()
        {
            if (runPaused) { Find.TickManager?.CurTimeSpeed = runPrevSpeed; runPaused = false; }
            runWindow?.Close(false);
            runWindow = null;
        }

        /// <summary>The chunked history is finished: settle, restore the clock, close the window, run the tail.</summary>
        private static void FinishChunked()
        {
            int frames = runPump.Frames;
            runPump = null;
            runCompleted = true;
            try
            {
                End();
                if (Failed) return;
                // The component stays available until the landing succeeded; a throwing landing is routed through Abort
                // below, which marks the component (the marker survives save and reload).
                Tail(runComp);
                LandingSettle.SettleLive(runComp);
                LWLog.Message($"[LivingWorld:history-chunk] done: {frames} frames, {runSw.ElapsedMilliseconds} ms");
            }
            catch (Exception e)
            {
                Abort(e, "chunked-finish");
            }
            finally
            {
                RestoreClockAndWindow(); // a throwing settlement must not leave the world paused behind a dead window
                runComp = null;
            }
        }

        /// <summary>Advances the chunked history between frames: whole days only, at most ~ChunkMs of simulation per frame, so
        /// starting a world never blocks; only the armed pump of the running history steps, and it is never removed.</summary>
        public sealed class HistoryPump : GameComponent
        {
            /// <summary>Game.FillComponents reflects over every GameComponent subclass and instantiates it with the game at
            /// world start, so the ctor must take one (InvitationLoadComponent does the same).</summary>
            public HistoryPump(Game game) { }
            internal const int ChunkMs = 100;
            /// <summary>After Skip: fewer frames for the same days, and the window still answers.</summary>
            internal const int SkipChunkMs = 250;
            private Game ownerGame;
            internal int Frames { get; private set; }

            /// <summary>Bind this instance to the game that is about to pump through it.</summary>
            internal void Arm(Game game)
            {
                ownerGame = game;
                Frames = 0;
            }

            public override void GameComponentUpdate()
            {
                // A pump of a different game discards the running history first, so Begin is never refused over it.
                if (runYears >= 0 && runGame != null && !ReferenceEquals(runGame, Current.Game))
                {
                    ResetAbandoned();
                    return;
                }
                // A run whose world is not the current one stops stepping.
                if (runYears >= 0 && runComp != null && Find.World != null && !ReferenceEquals(runComp.world, Find.World))
                {
                    ResetAbandoned();
                    return;
                }
                // Only the armed pump of the running history steps: a stray instance (every game has one) and the pump of
                // an earlier game see a different runPump and do nothing at all.
                if (!ReferenceEquals(runPump, this) || Current.Game == null || Current.Game != ownerGame) return;
                if (TestPauseHolds)
                {
                    if (!testPauseLogged) { testPauseLogged = true; LWLog.Message($"[LivingWorld:history-chunk] the test pause is holding the run at day {ProgressDays}"); }
                    return; // the deterministic mid-history fixture
                }
                testPauseLogged = false;
                Frames++;
                var sw = Stopwatch.StartNew();
                try
                {
                    // One slice per frame: the caller's rand state is pushed for the batch and restored in the finally, so
                    // nothing of the history's stream is installed between frames.
                    Slice(() =>
                    {
                        while (runNextD > 0)
                        {
                            SimulateHistoryDay(runNextD);
                            runNextD--;
                            if (sw.ElapsedMilliseconds >= (runSkip ? SkipChunkMs : ChunkMs) || TestPauseHolds) break;
                        }
                    });
                }
                catch (Exception e)
                {
                    // The day that threw is not retried against partially mutated state: the run is aborted once.
                    Abort(e, $"chunked-day-{runDaysTotal - runNextD}");
                    return;
                }
                if (runNextD > 0) return;
                try
                {
                    FinishChunked();
                }
                catch (Exception e)
                {
                    Abort(e, "chunked-finish");
                }
            }
        }
    }
}
