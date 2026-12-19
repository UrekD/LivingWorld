using System;
using System.Diagnostics;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Before the landing, the world lives through some years in fast mode (no parties on the map, no letters, every
    /// expedition resolved at once), so a new game starts with wars, ruins, new towns and a chronicle reaching back.
    /// </summary>
    public static class WorldHistory
    {
        /// <summary>The longest history there is: the int tick clock holds it (the oldest stamp at 550 years is about -2.0e9) and nothing longer is generated. Ordinary (non-developer) worlds stop at <see cref="NormalHistoryYears"/>.</summary>
        public const int MaxYears = 550;

        /// <summary>The most history an ordinary world runs; developer mode (and the history / history-long test plans) reaches <see cref="MaxYears"/>.</summary>
        internal const int NormalHistoryYears = 100;

        /// <summary>The running history's length in years (-1: none runs), the day it is on, and how many factions lived when it began (-1: not counted yet).</summary>
        private static int runYears = -1, runDay, initialLiving = -1;
        /// <summary>Queries of <see cref="SettlementOps.CanFall"/> the floor of living factions refused in the last history (a query count for the report, not a count of prevented falls: those are decided in Military).</summary>
        internal static int StatFloorRefused;

        /// <summary>Days with no last-town fall at the start of a history of this many years: all of a short one (under <c>fallGraceFullYears</c>, the starting factions live to the landing), then a third
        /// of the history, at least <c>fallGraceMinYears</c> and at most <c>fallGraceMaxYears</c> years (and never more than the history itself).</summary>
        internal static int GraceDays(int years) =>
            (years < Tuning.T.fallGraceFullYears ? years : System.Math.Min(years, System.Math.Max(Tuning.T.fallGraceMinYears, System.Math.Min(Tuning.T.fallGraceMaxYears, years / 3)))) * GenDate.DaysPerYear;

        /// <summary>In history, no faction loses its last town yet: the grace of the running history (and any history that <see cref="Generate"/> does not run, a test's scope, has no end of it).</summary>
        internal static bool InGrace => runYears < 0 || runDay < GraceDays(runYears);

        private static int Living(LivingWorldComponent comp)
        {
            int n = 0;
            foreach (FactionState fs in comp.livingStates)
                if (fs.faction != null && !fs.faction.defeated && fs.settlements.Count > 0 && FactionState.IsSimulated(fs.faction)) n++;
            return n;
        }

        /// <summary>The living factions are at the floor (the larger of <c>minLivingFactions</c> and <c>minLivingShare</c> of those at the start): another fall is refused.</summary>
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

        /// <summary>Days simulated so far in the running history (0 before the first day, 0 when none runs).</summary>
        public static int ProgressDays => runYears < 0 ? 0 : System.Math.Max(0, runDay);

        /// <summary>The days the running history totals (0 when none runs).</summary>
        public static int ProgressTotalDays => runYears < 0 ? 0 : runYears * GenDate.DaysPerYear;

        /// <summary>The last history ran chunked (the pump between frames), not synchronously (for the equivalence checks).</summary>
        internal static bool LastWasChunked;

        /// <summary>The years the last <see cref="Generate"/> ran (after the clamp), for the checks.</summary>
        internal static int LastYearsUsed = -1;

        /// <summary>A length in years limited to [0, <see cref="MaxYears"/>]; a longer request is logged as an error, never cut silently.</summary>
        public static int ClampYears(int years)
        {
            if (years > MaxYears)
            {
                LWLog.Error($"history of {years} years requested, the longest supported is {MaxYears}; using {MaxYears}");
                return MaxYears;
            }
            return years < 0 ? 0 : years;
        }

        /// <summary>The years a new world actually runs: hard-clamped to [0, <see cref="MaxYears"/>], then capped at <see cref="NormalHistoryYears"/> unless developer mode is on (a stored 101–<see cref="MaxYears"/> stays dormant for ordinary play). Pure: logs nothing.</summary>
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

        /// <summary>The pump of the running history, bound to the game it was armed for (null when no history runs).
        /// Only this instance steps: a stray one (Game.FillComponents reflects over every GameComponent subclass for
        /// every game) and any pump of an earlier game are inert.</summary>
        private static HistoryPump runPump;

        /// <summary>The game the running history was started for (null when none runs). Fix round 3 05: a game replaced
        /// mid-pump leaves its run's statics behind - the former pump can never finish and a new Begin would refuse -
        /// so the abandoned run is reset when the ownership changes.</summary>
        private static Game runGame;

        /// <summary>True when the running history aborted half way: the world is partially generated and its live hooks
        /// must not run on it (LivingWorldComponent.WorldComponentTick checks this). The per-game copy of it is
        /// <see cref="LivingWorldComponent.historyFailed"/>; <see cref="ResetFailed"/> clears this on every game init.</summary>
        public static bool Failed { get; private set; }

        /// <summary>Clears the session-wide abort marker (LivingWorldComponent.FinalizeInit calls it for every game):
        /// one game's aborted history must never block another game's simulation (fix round 2 N2).</summary>
        internal static void ResetFailed() => Failed = false;

        /// <summary>Test-only fault (fix round 3 N24): when set, the landing (<see cref="Tail"/>) throws it before
        /// touching the world - a real thrown landing through the real abort path. Tests set and clear it; every
        /// normal run leaves it null.</summary>
        internal static Exception LandingFault;

        /// <summary>One unit of work with the caller's rand state pushed before it and restored after it in a finally.
        /// A slice never spans a frame, so Root.Update's Rand.EnsureStateStackEmpty never sees our frame, and an
        /// unrelated draw between two slices consumes the caller's stream instead of the history's (review 03).</summary>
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

        /// <summary>Everything both drivers do before the first day: the clamp, the safety guard, the seed push, the counters.
        /// false when the history is skipped unsafe (the guard path, unchanged from the synchronous driver).</summary>
        private static bool Begin(LivingWorldComponent comp, int years)
        {
            if (runYears >= 0)
            {
                // One history at a time: a second Begin over the live run's state would silently rewrite it (review 05).
                // Fix round 3 05: except when the run's game was replaced mid-pump - the abandoned run is reset and
                // the new game's history starts over it instead of being refused.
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
            int days = years * GenDate.DaysPerYear;
            int gameTick = Find.TickManager.TicksGame, absTick = GenTicks.TicksAbs;
            if (days > 0 && !FitsHistory(days, gameTick, absTick, Tuning.T.newsProtectDays))
            {
                LastYearsUsed = 0;
                comp.historyDone = true;
                LWLog.Error($"Skipped unsafe {years}-year history at game tick {gameTick}, absolute tick {absTick}");
                return false;
            }
            runObserve = Testing.AutoTest.Active && Testing.AutoTest.Plan == "history-long";
            if (runObserve) Testing.HistoryLimitChecks.ObserveBoundary(comp, years, false);
            runSw = Stopwatch.StartNew();
            Failed = false;
            comp.historyFailed = false; // a new history supersedes this game's earlier abort marker (N2)
            runScope = null;
            runYears = years;
            runGame = Current.Game; // Begin runs inside the starting game's own tick (StartHistory)
            runDay = 0;
            runComp = comp;
            runDaysTotal = days;
            runNextD = days;
            runCompleted = false;
            initialLiving = Living(comp); // the floor counts from the world as history begins (0: not built yet, counted at the first query)
            if (initialLiving == 0) initialLiving = -1;
            StatFloorRefused = 0;
            return true;
        }

        /// <summary>One day of the history: the loop body of both drivers, unchanged in content and order.</summary>
        private static void SimulateHistoryDay(int d)
        {
            // Re-establish the history's rand point before every day. Between chunked chunks the rest of the
            // game (menu/UI/other components) draws from the same static stream, which would shift every
            // subsequent draw away from the synchronous sequence; (seed, iterations) fully determines the
            // stream (Verse.Rand increments iterations per draw), so restoring both replays it exactly.
            // In the synchronous path these are the values the day already has, so both drivers stay identical.
            InstallRandPosition();
            runDay = runDaysTotal - d;
            runScope.SetOffset(checked((int)(-(long)d * GenDate.TicksPerDay)));
            if (runObserve) Testing.HistoryLimitChecks.ObserveDay(runComp, d, false);
            runComp.DailyStep();
            if (runObserve) Testing.HistoryLimitChecks.ObserveDay(runComp, d, true);
            Testing.DeterminismLog.Day(runComp, runDaysTotal - d);
            if (Testing.AutoTest.Active && d % GenDate.DaysPerYear == 0) Testing.WorldChecks.LogYear(runYears - d / GenDate.DaysPerYear);
            // Long developer histories are watched as they run: one line per 50 completed years, past the ordinary cap (never at 100).
            if (runYears > NormalHistoryYears && (runDay + 1) % GenDate.DaysPerYear == 0 && (runDay + 1) / GenDate.DaysPerYear % 50 == 0)
                LWLog.Message($"[debug] history: {(runDay + 1) / GenDate.DaysPerYear} of {runYears} years, day {runDay + 1}, {runSw.ElapsedMilliseconds} ms elapsed");
            runRandIterations = (uint)randIterationsField.GetValue(null); // the replay point for the next chunk
        }

        private static void End()
        {
            runScope?.Dispose();
            runScope = null;
            runYears = -1;
            runGame = null;
            // The landing, still in history's stream: what history decided about the rulers is written into the pawns.
            // The slice puts the caller's rand state back afterwards, so Tail runs outside the history's stream as before.
            if (runCompleted) Slice(() => { InstallRandPosition(); Rulers.SettleHistory(runComp); });
        }

        // The history's own stream position, carried between slices (Verse.Rand's seed/iterations; field names verified
        // against the 1.7 decompile). The caller's state is never held here: Slice pushes and pops it around each slice,
        // so nothing of the run is installed across a frame (Root.Update drains the state stack every frame).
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
            // Fix round 3 N24 (test-only fault): when set, the landing throws it before touching the world - a real
            // exception through the real abort path, not the static flag. Unset in every normal run; tests clear it.
            if (LandingFault != null) throw LandingFault;
            int years = LastYearsUsed;
            comp.historyDone = true;
            Territory.Rebuild(comp); // the picture the player lands in
            WorldOverlay.InvalidateAll();
            Roads.Notify_HistoryEnded(); // the roads layer is redrawn once, not for every road history laid
            ChronicleEventDef def = LWChronicleDefOf.LW_StoryBegins;
            // The chunked pump leaves the live clock behind (the engine refused to pause it at world start, so Find.TickManager
            // crept while the days pumped), and Tail runs after the history scope is gone. Stamp the landing entry at the tick
            // history was generated from - the frozen base - so it is identical on both paths and across runs.
            comp.chronicle.Record(def, def.text.Formatted(years.Named("YEARS")).Resolve(), silent: true, ticksAbs: SimClock.FrozenTicksAbs);
            if (runObserve) Testing.HistoryLimitChecks.ObserveBoundary(comp, years, true);
            LWLog.Message($"history: {years} years in {runSw.ElapsedMilliseconds} ms, {comp.chronicle.Count} chronicle entries");
            if (Testing.AutoTest.Active) Testing.TownMapChecks.LogLanding(comp);
            Testing.HistoryChunkChecks.OnHistoryDone(comp); // gates itself: autotest or LIVINGWORLD_CHUNK_DIGEST=1
        }

        /// <summary>The whole history in one call: the old synchronous path, kept as the reference for the equivalence checks.</summary>
        public static void Generate(LivingWorldComponent comp, int years)
        {
            if (!Begin(comp, years)) return;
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
                // Fix round 3 N32: mirrors FinishChunked - the settlement and the landing share one try, so a throw
                // from either is routed through Abort (a landing that throws is an aborted history on the component
                // too, not only on the static flag - the per-game marker survives the save and the reload, N24/N2).
                End();
                if (!Failed) Tail(comp);
            }
            catch (Exception e)
            {
                Abort(e, "sync-finish");
            }
            finally
            {
                runComp = null; // released only once the landing succeeded or the abort marked it (N24/N32)
            }
        }

        /// <summary>The initialization slice, shared by both drivers: the history's stream, the id alignment and the
        /// day=start checksum all happen inside one pushed rand state, so the first [LivingWorld:det] line sees the same
        /// stream position and the same stack depth as every day line (the frozen goldens record stack=1).</summary>
        private static void Initialize()
        {
            SeedRandFromHistory();
            Testing.DeterminismLog.AlignThingIds();
            Testing.DeterminismLog.Day(runComp, -1);
            runScope = SimClock.History(0);
        }

        /// <summary>The shipped path: the same days in the same order as <see cref="Generate"/>, advanced between frames by
        /// <see cref="HistoryPump"/> (at most ~100 ms of simulation per frame) behind a progress window. The game is paused
        /// while it runs, like the old long event froze it; the clock is restored when the history ends.</summary>
        public static void GenerateChunked(LivingWorldComponent comp, int years)
        {
            // One pump bound to this exact game: Game.FillComponents has already reflected one into every game, so the
            // run arms that instance instead of adding a second one (two pumps sharing the statics was review finding 05).
            HistoryPump pump = Current.Game?.GetComponent<HistoryPump>();
            if (pump == null) { Generate(comp, years); return; } // no pump to arm: the synchronous path
            if (!Begin(comp, years)) return;
            LastWasChunked = true;
            // Fix round 3 04: the hold is established before the first slice, in both modes. The engine pause is tried
            // first; where it is refused (the world-start fade) the progress window's forcePause is the engine's own
            // hold on the clock (WindowStack.WindowsForcePause -> TickManager.ForcePaused) and is added even under
            // autotest, so no frame can tick the world between the arm and the first day. The autotest harness fails
            // on any TicksGame change while the history runs (AutoTest.ChunkBeat), so an unheld clock cannot pass.
            runPrevSpeed = Find.TickManager.CurTimeSpeed;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            runPaused = Find.TickManager.CurTimeSpeed == TimeSpeed.Paused; // the engine may refuse the pause at world start
            // LW_PROGRESS_WINDOW_IN_AUTOTEST=1 lifts the autotest suppression for windowed screenshot evidence runs.
            if (Find.WindowStack != null && ((!Testing.AutoTest.Active || System.Environment.GetEnvironmentVariable("LW_PROGRESS_WINDOW_IN_AUTOTEST") == "1") || !runPaused))
            {
                runWindow = new HistoryProgressWindow();
                Find.WindowStack.Add(runWindow); // display, input absorption and forcePause: the engine's own hold on the clock
            }
            try
            {
                Slice(Initialize);
            }
            catch (Exception e)
            {
                Abort(e, "chunked-init");
                End();
                return;
            }
            runPump = pump;
            pump.Arm(Current.Game);
            if (!runPaused)
            {
                // Fix round 2 04: the hold is verified, not assumed. A refused startup pause must be held by the
                // window's forcePause; with neither, the frames tick the world on and the autotest harness fails loudly.
                bool held = Find.TickManager != null && Find.TickManager.Paused;
                if (runWindow != null && !held)
                    LWLog.Error("[LivingWorld:history-chunk] the progress window's forcePause is NOT holding the clock; the history runs unpaused");
                else
                {
                    string heldBy = runWindow != null ? "the progress window's forcePause (verified)" : "nothing (this run has no window): the frames tick the world on";
                    LWLog.Warning($"[LivingWorld:history-chunk] the engine refused the startup pause; the clock is held by {heldBy}");
                }
            }
            LWLog.Message($"[LivingWorld:history-chunk] {years} years ({runDaysTotal} days), chunked at ~{HistoryPump.ChunkMs} ms/frame, paused={runPaused}");
        }

        /// <summary>One failed history: logged once, the clock/window/scope/rand state put back, and the half-generated
        /// world marked so its live hooks never run (WorldHistory.Failed). Tail is not run: a partial history is not landed.</summary>
        private static void Abort(Exception e, string where)
        {
            if (Failed) return; // once per run
            Failed = true;
            if (runComp != null) runComp.historyFailed = true; // per game: the marker survives a load (N2)
            LWLog.Error($"[LivingWorld:history] ABORT ({where}): {e.GetBaseException().Message}; the world is left without a history and will not simulate");
            try
            {
                RestoreClockAndWindow();
                runScope?.Dispose(); // back to the live clock: an aborted run must not leave the world in the past
                runScope = null;
                runYears = -1;
                runGame = null;
            }
            finally
            {
                runPump = null;
                runCompleted = false;
            }
        }

        /// <summary>Discards a history whose game was replaced mid-run (fix round 3 05): the abandoned run's statics
        /// are put back so the new game's Begin can start. The old game's clock, window and scope died with the game,
        /// so nothing of theirs is restored here; the session clock scope is disposed (an abandoned run must not
        /// leave the world in the past).</summary>
        private static void ResetAbandoned()
        {
            LWLog.Message($"[LivingWorld:history] the {runYears}-year history of a replaced game was abandoned; its state is reset");
            try { runScope?.Dispose(); }
            catch (Exception e) { LWLog.Error($"[LivingWorld:history] the abandoned scope could not be disposed: {e.GetBaseException().Message}"); }
            runScope = null;
            runYears = -1;
            runDay = 0;
            runComp = null;
            runGame = null;
            runPump = null;
            runCompleted = false;
            runPaused = false;
            runWindow = null;
            LastWasChunked = false;
        }

        /// <summary>Puts the clock and the progress window back, whatever went wrong (idempotent).</summary>
        private static void RestoreClockAndWindow()
        {
            if (runPaused) { Find.TickManager?.CurTimeSpeed = runPrevSpeed; runPaused = false; }
            runWindow?.Close(false);
            runWindow = null;
        }

        /// <summary>The chunked history is finished (the pump ran its last day): settle, restore the clock, close the window, run the tail.</summary>
        private static void FinishChunked()
        {
            int frames = runPump.Frames;
            runPump = null;
            runCompleted = true;
            try
            {
                End();
                if (Failed) return;
                // Fix round 3 N24: the component stays available until the landing succeeded; a throwing landing is
                // routed through Abort below, which marks the component (the marker survives save and reload).
                Tail(runComp);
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

        /// <summary>Advances the chunked history between frames: whole days only, at most ~ChunkMs of simulation per frame,
        /// so starting a world never blocks the main thread for longer. The instance is the one Game.FillComponents already
        /// put in this game; it steps only while it is the armed pump of the running history, so a stray instance and any
        /// pump of another game are inert. It is never removed from the components list (that list is being walked by
        /// GameComponentUtility while this runs).</summary>
        public sealed class HistoryPump : GameComponent
        {
            /// <summary>Game.FillComponents reflects over every GameComponent subclass and instantiates it with the game at
            /// world start, so the ctor must take one (InvitationLoadComponent does the same).</summary>
            public HistoryPump(Game game) { }
            internal const int ChunkMs = 100;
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
                // Fix round 3 05: a history whose game was replaced mid-pump leaves its statics behind (the old pump
                // never runs again); the first pump of the new game discards it, so Begin is never refused over it.
                if (runYears >= 0 && runGame != null && !ReferenceEquals(runGame, Current.Game))
                {
                    ResetAbandoned();
                    return;
                }
                // Only the armed pump of the running history steps: a stray instance (every game has one) and the pump of
                // an earlier game see a different runPump and do nothing at all.
                if (!ReferenceEquals(runPump, this) || Current.Game == null || Current.Game != ownerGame) return;
                Frames++;
                var sw = Stopwatch.StartNew();
                try
                {
                    // One slice per frame: the caller's rand state is pushed for the batch and restored in the finally, so
                    // nothing of the history's stream is installed between frames and a draw from elsewhere cannot consume
                    // (or be rewound by) a history value.
                    Slice(() =>
                    {
                        while (runNextD > 0)
                        {
                            SimulateHistoryDay(runNextD);
                            runNextD--;
                            if (sw.ElapsedMilliseconds >= ChunkMs) break;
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
