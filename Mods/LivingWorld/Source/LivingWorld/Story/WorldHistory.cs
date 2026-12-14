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
        internal static int RunYear => System.Math.Max(0, runDay) / GenDate.DaysPerYear;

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

        public static void Generate(LivingWorldComponent comp, int years)
        {
            years = ClampYears(years);
            LastYearsUsed = years;
            int days = years * GenDate.DaysPerYear;
            int gameTick = Find.TickManager.TicksGame, absTick = GenTicks.TicksAbs;
            if (days > 0 && !FitsHistory(days, gameTick, absTick, Tuning.T.newsProtectDays))
            {
                LastYearsUsed = 0;
                comp.historyDone = true;
                LWLog.Error($"Skipped unsafe {years}-year history at game tick {gameTick}, absolute tick {absTick}");
                return;
            }
            bool observe = Testing.AutoTest.Active && Testing.AutoTest.Plan == "history-long";
            if (observe) Testing.HistoryLimitChecks.ObserveBoundary(comp, years, false);
            var sw = Stopwatch.StartNew();
            Rand.PushState(GenText.StableStringHash(Find.World.info.seedString) ^ 0x4C57);
            HistoryScope scope = null;
            bool completed = false;
            runYears = years;
            runDay = 0;
            initialLiving = Living(comp); // the floor counts from the world as history begins (0: not built yet, counted at the first query)
            if (initialLiving == 0) initialLiving = -1;
            StatFloorRefused = 0;
            try
            {
                Testing.DeterminismLog.AlignThingIds();
                Testing.DeterminismLog.Day(comp, -1);
                scope = SimClock.History(0);
                for (int d = days; d > 0; d--)
                {
                    runDay = days - d;
                    scope.SetOffset(checked((int)(-(long)d * GenDate.TicksPerDay)));
                    if (observe) Testing.HistoryLimitChecks.ObserveDay(comp, d, false);
                    comp.DailyStep();
                    if (observe) Testing.HistoryLimitChecks.ObserveDay(comp, d, true);
                    Testing.DeterminismLog.Day(comp, days - d);
                    if (Testing.AutoTest.Active && d % GenDate.DaysPerYear == 0) Testing.WorldChecks.LogYear(years - d / GenDate.DaysPerYear);
                    // Long developer histories are watched as they run: one line per 50 completed years, past the ordinary cap (never at 100).
                    if (years > NormalHistoryYears && (runDay + 1) % GenDate.DaysPerYear == 0 && (runDay + 1) / GenDate.DaysPerYear % 50 == 0)
                        LWLog.Message($"[debug] history: {(runDay + 1) / GenDate.DaysPerYear} of {years} years, day {runDay + 1}, {sw.ElapsedMilliseconds} ms elapsed");
                }
                completed = true;
            }
            finally
            {
                scope?.Dispose();
                runYears = -1;
                try
                {
                    // The landing, still in history's stream: what history decided about the rulers is written into the pawns.
                    if (completed) Rulers.SettleHistory(comp);
                }
                finally
                {
                    Rand.PopState();
                }
            }
            comp.historyDone = true;
            Territory.Rebuild(comp); // the picture the player lands in
            WorldOverlay.InvalidateAll();
            Roads.Notify_HistoryEnded(); // the roads layer is redrawn once, not for every road history laid
            ChronicleEventDef def = LWChronicleDefOf.LW_StoryBegins;
            comp.chronicle.Record(def, def.text.Formatted(years.Named("YEARS")).Resolve(), silent: true);
            if (observe) Testing.HistoryLimitChecks.ObserveBoundary(comp, years, true);
            LWLog.Message($"history: {years} years in {sw.ElapsedMilliseconds} ms, {comp.chronicle.Count} chronicle entries");
            if (Testing.AutoTest.Active) Testing.TownMapChecks.LogLanding(comp);
        }
    }
}
