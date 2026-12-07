using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "history-limit": a history of any length is safe or refused loudly. The <c>Since</c> helper never wraps, the cooldown gates of
    /// rebellion, renewal and the sack scar read a stamp of -350..-400 y correctly (they read wrong before the sentinel audit), the length is
    /// clamped with an error, and <see cref="HistoryScope"/> nests and restores the flag and the offset.
    /// </summary>
    internal static class HistoryLimitChecks
    {
        private static readonly List<string> problems = new List<string>();

        internal static void Register()
        {
            if (AutoTest.Plan != "history-limit") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.Checks.Add(() => problems);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add("history-limit: " + message);
        }

        private static void Skip(string reason) => Log.Message("[LivingWorld:test] history-limit: SKIPPED " + reason);

        private static void Run()
        {
            Since();
            Scopes();
            Clamp();
            Gates();
        }

        private static void Since()
        {
            const int Never = FactionState.Never;
            Expect(FactionState.Since(-2_000_000_000, Never) > GenDate.TicksPerYear * 1000L, "Since(-2e9, Never) is not 'long ago'");
            Expect(FactionState.Since(0, Never) > GenDate.TicksPerYear * 1000L, "Since(0, Never) is not 'long ago'");
            Expect(FactionState.Since(2_000_000_000, Never) > GenDate.TicksPerYear * 1000L, "Since(2e9, Never) is not 'long ago'");
            Expect(FactionState.Since(-2_000_000_000, -1_900_000_000) == -100_000_000L, "Since(-2e9, -1.9e9) wrapped or has the wrong sign");
            Expect(FactionState.Since(2_000_000_000, 5) == 1_999_999_995L, "Since(2e9, 5) is wrong");
            Expect(FactionState.Since(-1_500_000_000, -1_500_000_000 + 10) == -10L, "Since of a stamp in the future is not negative");
            Expect(FactionState.SinceDays(-2_000_000_000, Never) == int.MaxValue, "SinceDays(Never) is not clamped to int range");
            Expect(FactionState.SinceDays(0, 5 * GenDate.TicksPerDay) == 0, "SinceDays of a future stamp is not 0");
            Expect(FactionState.SinceDays(10 * GenDate.TicksPerDay, 4 * GenDate.TicksPerDay) == 6, "SinceDays(10 d, 4 d) is not 6");
        }

        private static void Scopes()
        {
            Expect(!SimClock.InHistory && SimClock.Offset == 0, $"the clock is not live at the start (history {SimClock.InHistory}, offset {SimClock.Offset})");
            using (var outer = SimClock.History(-100))
            {
                Expect(SimClock.InHistory && SimClock.Offset == -100, "an outer scope did not set the flag and the offset");
                using (SimClock.History(-5))
                    Expect(SimClock.InHistory && SimClock.Offset == -5, "an inner scope did not set the offset");
                Expect(SimClock.InHistory && SimClock.Offset == -100, "the inner scope did not restore the outer one");
                outer.SetOffset(-200);
                Expect(SimClock.InHistory && SimClock.Offset == -200, "SetOffset did not move the clock");
            }
            Expect(!SimClock.InHistory && SimClock.Offset == 0, "the outer scope did not restore the live clock");
            try
            {
                using (SimClock.History(-7)) throw new System.InvalidOperationException("injected");
            }
            catch (System.InvalidOperationException) { faultsFired++; }
            Expect(faultsFired == 1, "the injected exception did not fire");
            Expect(!SimClock.InHistory && SimClock.Offset == 0, "an exception inside the scope left the clock in history");
            // A later (positive) offset is not history, and a saved state comes back whole.
            SimClock.State saved = SimClock.Save();
            SimClock.Restore(new SimClock.State(false, 3));
            Expect(!SimClock.InHistory && SimClock.Offset == 3, "a restored non-history state reads as history");
            SimClock.Restore(saved);
            Expect(!SimClock.InHistory && SimClock.Offset == 0, "Restore did not put the saved state back");
        }

        private static int faultsFired;

        private static void Clamp()
        {
            int errorsBefore = AutoTest.ErrorCount, firstBefore = AutoTest.FirstErrors.Count;
            int clamped = WorldHistory.ClampYears(600);
            int logged = AutoTest.ErrorCount - errorsBefore;
            AutoTest.ErrorCount = errorsBefore;
            while (AutoTest.FirstErrors.Count > firstBefore) AutoTest.FirstErrors.RemoveAt(AutoTest.FirstErrors.Count - 1);
            Expect(clamped == WorldHistory.MaxYears && WorldHistory.MaxYears == 500, $"ClampYears(600) is {clamped}, expected 500");
            Expect(logged == 1, $"ClampYears(600) logged {logged} errors, expected exactly 1 (a refused length is loud)");
            Expect(WorldHistory.ClampYears(10) == 10 && WorldHistory.ClampYears(0) == 0 && WorldHistory.ClampYears(-3) == 0, "ClampYears changed an in-range length or let a negative one through");
            errorsBefore = AutoTest.ErrorCount;
            firstBefore = AutoTest.FirstErrors.Count;
            int days = WorldHistory.DaysFor(600);
            AutoTest.ErrorCount = errorsBefore;
            while (AutoTest.FirstErrors.Count > firstBefore) AutoTest.FirstErrors.RemoveAt(AutoTest.FirstErrors.Count - 1);
            Expect(days == 500 * GenDate.DaysPerYear, $"DaysFor(600) is {days}, expected {500 * GenDate.DaysPerYear}");
            Expect(WorldHistory.DaysFor(3) == 3 * GenDate.DaysPerYear, "DaysFor(3) is not 3 years of days");
        }

        private static void Gates()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Skip("no component"); return; }
            int rebellion = comp.lastRebellionTick, renewal = comp.lastRenewalTick;
            try
            {
                comp.lastRebellionTick = comp.lastRenewalTick = FactionState.Never;
                using (SimClock.History(-400 * GenDate.TicksPerYear))
                {
                    Expect(Rebellion.CanRise(comp), "a rebellion that never happened is not allowed at -400 y (Now - Never wrapped)");
                    Expect(Renewal.GapOpen(comp), "a renewal that never happened is not due at -400 y (Now - Never wrapped)");
                }
                using (SimClock.History(-100 * GenDate.TicksPerYear))
                {
                    comp.lastRebellionTick = SimClock.Now - GenDate.TicksPerDay;
                    comp.lastRenewalTick = SimClock.Now - GenDate.TicksPerDay;
                    Expect(!Rebellion.CanRise(comp) && !Renewal.GapOpen(comp), "a rebellion or renewal a day ago does not hold the gap closed");
                }
            }
            finally
            {
                comp.lastRebellionTick = rebellion;
                comp.lastRenewalTick = renewal;
            }
            CompSettlementLife town = comp.activeSettlements.FirstOrDefault(s => s.Active);
            if (town == null) { Skip("the sack scar case: no active town"); return; }
            float severity = town.sackSeverity;
            int stamp = town.sackedTicks;
            try
            {
                using (SimClock.History(-350 * GenDate.TicksPerYear + 10 * GenDate.TicksPerDay))
                {
                    town.sackSeverity = 1f;
                    town.sackedTicks = SimClock.Now - 5 * GenDate.TicksPerDay;
                    Expect(town.Scar() > 0.9f, $"a sack five days old at -350 y reads as {town.Scar():F2} (a stamp below Never read as 'never sacked')");
                    town.sackedTicks = FactionState.Never;
                    Expect(town.Scar() == 0f, "a town never sacked is scarred");
                }
            }
            finally
            {
                town.sackSeverity = severity;
                town.sackedTicks = stamp;
            }
        }
    }
}
