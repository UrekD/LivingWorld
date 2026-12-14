using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "history-limit": a history of any length up to <see cref="WorldHistory.MaxYears"/> (550 y) is safe or refused loudly. <c>Since</c> never
    /// wraps; the cooldown gates of rebellion, renewal and the sack scar read a <see cref="FactionState.Never"/> stamp at every depth from -100 to -550 y
    /// and open exactly at the dynamic gap (HL1/HL3); the length is clamped with one error per oversize call (HL1); the
    /// sentinel round-trips through the real serializer (HL6a). HL2 checks clock bounds and HL4 covers long elapsed times.
    /// </summary>
    internal static partial class HistoryLimitChecks
    {
        private static readonly List<string> problems = new List<string>();

        internal static void Register()
        {
            if (AutoTest.Plan is "history-long" or "history-start")
            {
                if (!AutoTest.NamedHistory) ObserveStart();
                return;
            }
            if (AutoTest.Plan != "history-limit") return;
            HookSteps(new Harmony("urekd.livingworld.test.refusal"));
            AutoTest.OnBegin.Add(Run);
            AutoTest.Checks.Add(() => completed == 7 ? problems : problems.Append($"HL cases completed {completed}/7"));
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add("history-limit: " + message);
        }

        private static int completed;
        private static void Run()
        {
            foreach (System.Action check in new System.Action[] { Since, Scopes, Clamp, Gates, Sentinel, FitsHistoryGuard, ElapsedReaders })
            {
                int before = problems.Count;
                try { check(); completed++; }
                catch (System.Exception ex) { problems.Add($"{check.Method.Name}: {ex}"); }
                Log.Message($"[LivingWorld:test] HL {check.Method.Name} issues={problems.Count - before}");
            }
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

        // HL1: every length up to MaxYears passes through (negatives to zero) without an error; every oversize request clamps to MaxYears with
        // exactly one error. On a build whose MaxYears is still 500 the 501 case is red (it would be clamped and logged instead of passing through).
        private static void Clamp()
        {
            foreach (int years in new[] { -1, 0, 1, 100, 101, 298, 299, 300, 500, 501, 550 })
            {
                int expected = years < 0 ? 0 : years;
                int logged = ClampCounted(years, out int got);
                Expect(got == expected, $"ClampYears({years}) is {got}, expected {expected}");
                Expect(logged == 0, $"ClampYears({years}) logged {logged} errors, expected none in range");
            }
            foreach (int years in new[] { 551, 596, 597, 600, 1000, int.MaxValue })
            {
                int logged = ClampCounted(years, out int got);
                Expect(got == WorldHistory.MaxYears && WorldHistory.MaxYears == 550, $"ClampYears({years}) is {got}, expected {WorldHistory.MaxYears} (550)");
                Expect(logged == 1, $"ClampYears({years}) logged {logged} errors, expected exactly 1 (a refused length is loud)");
            }
            Expect(WorldHistory.MaxYears == 550, $"MaxYears is {WorldHistory.MaxYears}, expected 550");
            Expect(WorldHistory.DaysFor(550) == 33000, $"DaysFor(550) is {WorldHistory.DaysFor(550)}, expected 33000");
            Expect(WorldHistory.DaysFor(3) == 3 * GenDate.DaysPerYear, "DaysFor(3) is not 3 years of days");
        }

        // Calls ClampYears and reports how many errors it logged, restoring the error count and trimming the new FirstErrors (so only this call's
        // oversize log is counted, nothing else is disturbed).
        private static int ClampCounted(int years, out int clamped)
        {
            int errorsBefore = AutoTest.ErrorCount, firstBefore = AutoTest.FirstErrors.Count;
            clamped = WorldHistory.ClampYears(years);
            int logged = AutoTest.ErrorCount - errorsBefore;
            if (years > 550) RemoveExpectedError(errorsBefore, firstBefore, $"history of {years} years requested,");
            return logged;
        }

        private static void RemoveExpectedError(int errors, int first, string prefix)
        {
            if (AutoTest.ErrorCount != errors + 1 || AutoTest.FirstErrors.Count != first + 1 ||
                !AutoTest.FirstErrors[first].StartsWith("[LivingWorld] " + prefix, System.StringComparison.Ordinal)) return;
            AutoTest.FirstErrors.RemoveAt(first);
            AutoTest.ErrorCount--;
        }

        private static void Gates()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "no component"); return; }
            int rebellion = comp.lastRebellionTick, renewal = comp.lastRenewalTick;
            try
            {
                // HL3: both Never cooldown gates stay open across the whole deep-history range (an earlier now used to wrap the subtraction negative).
                foreach (int years in new[] { -550, -400, -300, -298, -100 })
                {
                    comp.lastRebellionTick = comp.lastRenewalTick = FactionState.Never;
                    using (SimClock.History(years * GenDate.TicksPerYear))
                    {
                        Expect(Rebellion.CanRise(comp), $"a rebellion that never happened is not allowed at {years} y (Now - Never wrapped)");
                        Expect(Renewal.GapOpen(comp), $"a renewal that never happened is not due at {years} y (Now - Never wrapped)");
                    }
                }
                // A real stamp one tick short of the gap holds it closed; exactly at the (dynamic) gap it opens. The rebellion gap is dynamic, the renewal gap is a year.
                foreach (int years in new[] { -550, -400, -300, -298, -100 })
                {
                    using (SimClock.History(years * GenDate.TicksPerYear))
                    {
                        var state = new FactionState();
                        foreach (int end in new[] { FactionState.Never, FactionState.Never - 1, FactionState.Never + 1, SimClock.Now, SimClock.Now + 1 })
                        {
                            state.darkAgeUntilTick = end;
                            Expect(KnowHow.InDarkAge(state) == (end != -1073741824 && SimClock.Now < end), $"HL3 dark age end={end} at {years}");
                        }
                        int gap = Rebellion.Gap(comp);
                        comp.lastRebellionTick = SimClock.Now - (gap - 1);
                        Expect(!Rebellion.CanRise(comp), $"a rebellion {gap - 1} ticks old is wrongly due at {years} y");
                        comp.lastRebellionTick = SimClock.Now - gap;
                        Expect(Rebellion.CanRise(comp), $"a rebellion exactly {gap} ticks old is not due at {years} y");
                        comp.lastRenewalTick = SimClock.Now - (Renewal.GapTicks - 1);
                        Expect(!Renewal.GapOpen(comp), $"a renewal {Renewal.GapTicks - 1} ticks old is wrongly due at {years} y");
                        comp.lastRenewalTick = SimClock.Now - Renewal.GapTicks;
                        Expect(Renewal.GapOpen(comp), $"a renewal exactly {Renewal.GapTicks} ticks old is not due at {years} y");
                    }
                }
            }
            finally
            {
                comp.lastRebellionTick = rebellion;
                comp.lastRenewalTick = renewal;
            }
            CompSettlementLife town = comp.activeSettlements.FirstOrDefault(s => s.Active);
            if (town == null) { Expect(false, "the sack scar case: no active town"); return; }
            float severity = town.sackSeverity;
            int stamp = town.sackedTicks;
            try
            {
                foreach (int years in new[] { -550, -400, -300, -298, -100 })
                using (SimClock.History(years * GenDate.TicksPerYear))
                {
                    town.sackSeverity = 1f;
                    town.sackedTicks = SimClock.Now - 5 * GenDate.TicksPerDay;
                    Expect(town.Scar() > 0.9f, $"a sack five days old at {years} y reads as {town.Scar():F2}");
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

        // Drive the real LoadingVars pass without constructing another component (its
        // constructor resets global state). Only nested records need cross-ref/post-load.
        private static void Sentinel()
        {
            var c = LivingWorldComponent.Instance;
            var fields = AccessTools.GetDeclaredFields(typeof(LivingWorldComponent))
                .Where(f => !f.IsStatic && !f.IsInitOnly).Select(f => (f, value: f.GetValue(c))).ToArray();
            string path = Path.GetTempFileName();
            const int never = -1073741824;
            Expect(FactionState.Never == never, "HL6a changed Never");
            try
            {
                foreach (int? raw in new int?[] { null, never, never - 1, never + 1, -1, 0, -1980000000 })
                {
                    XElement Field(string name) => raw.HasValue ? new XElement(name, raw) : null;
                    XElement Row(string key, params object[] values) => new(key, new XElement("li", values));
                    var xml = new XElement("world", Field("lastRebellion"), Field("lastRenewal"),
                        new XElement("lw_pendingSplits"), Row("wars", Field("start"), Field("end")),
                        Row("factionStates", Field("rulerAgeAnchor"), Field("rulerRoll"), Field("darkAgeUntil")),
                        new XElement("chronicle", Row("entries", new XElement("def", "LW_StoryBegins"), Field("t"))),
                        Row("legends", Field("year"), new XElement("day", 59)),
                        new XElement("roadState", Field("lastCheck"), Row("routes", Field("blockedSince"),
                            new XElement("def", DefDatabase<RoadDef>.AllDefs.First().defName))),
                        Field("lw_founded"), Field("lw_occupiedSince"), Field("lw_sackedTicks"));
                    xml.Save(path);
                    var input = XElement.Load(path);
                    foreach (string key in new[] { "lastRebellion", "lastRenewal", "rulerAgeAnchor", "rulerRoll", "darkAgeUntil",
                        "start", "end", "t", "year", "lastCheck", "blockedSince", "lw_founded", "lw_occupiedSince", "lw_sackedTicks" })
                        Expect((int?)input.Descendants(key).SingleOrDefault() == raw, $"HL6a wrong input {key} {raw}");
                    for (int pass = 0; pass <= 1; pass++)
                    {
                        var town = new CompSettlementLife();
                        Scribe.loader.InitLoading(path);
                        try { c.ExposeData(); town.PostExposeData(); }
                        finally { Scribe.loader.FinalizeLoading(); }
                        int stamp = raw ?? never, zero = raw ?? 0;
                        string label = $"HL6a {(raw?.ToString() ?? "missing")} pass={pass}";
                        Expect(c.lastRebellionTick == stamp && c.lastRenewalTick == stamp, label + " real component cooldowns");
                        var fs = c.factionStates.Single();
                        Expect(fs.rulerAgeAnchorTick == stamp && fs.rulerRollTick == stamp && fs.darkAgeUntilTick == stamp, label + " ruler");
                        Expect(c.wars.Single().startTicks == zero && c.wars.Single().endTicks == zero &&
                            c.chronicle.entries.Single().ticksAbs == zero && c.legends.Single().year == zero && c.legends.Single().day == 59, label + " war/log/legend");
                        Expect(c.roadState.lastCheckTick == stamp && c.roadState.routes.Single().blockedSince == stamp, label + " roads");
                        Expect(town.foundedTicks == (raw ?? -1) && town.occupiedSinceTicks == (raw ?? -1) && town.sackedTicks == stamp, label + " town");
                        Expect(FactionState.Since(0, c.lastRenewalTick) == (stamp == never ? long.MaxValue / 2 : -(long)stamp), label + " meaning");
                        if (pass == 1) continue;
                        Scribe.saver.InitSaving(path, "world");
                        try { c.ExposeData(); town.PostExposeData(); }
                        finally { Scribe.saver.FinalizeSaving(); }
                    }
                }
            }
            finally
            {
                foreach (var (field, value) in fields) field.SetValue(c, value);
                File.Delete(path);
            }
        }

        private static void FitsHistoryGuard()
        {
            const int days = 33000;
            bool Fits(int tick, int abs = 0, int protect = 60, int length = days) =>
                WorldHistory.FitsHistory(length, tick, abs, protect);
            foreach (int tick in new[] { 0, 1, 18175, 18177, 59998, 60000 })
                Expect(Fits(tick), $"HL2 rejected safe phase {tick}");
            Expect(!Fits(-1) && !Fits(60001) && !Fits(1, -1), "HL2 accepted invalid clock");
            Expect(!Fits(18176) && !Fits(18176, length: 17895) && Fits(18176, length: 17836), "HL2 Never collision including stagger");
            Expect(!Fits(59999, length: 60), "HL2 accepted -1 collision");
            Expect(!Fits(1, int.MaxValue) && !Fits(1, protect: 3000), "HL2 missing absolute bounds");

            var t = Tuning.T;
            int dark = t.darkAgeMaxYears, road = t.roadPlanBackoffDays, protection = t.newsProtectDays;
            var comp = LivingWorldComponent.Instance;
            int used = WorldHistory.LastYearsUsed, count = comp.chronicle.Count, daily = stepCalls;
            bool done = comp.historyDone;
            try
            {
                t.darkAgeMaxYears = 597;
                Expect(!Fits(1), "HL2 accepted overflowing dark age");
                t.darkAgeMaxYears = dark;
                t.roadPlanBackoffDays = 35792;
                Expect(!Fits(1), "HL2 accepted overflowing road backoff");
                t.roadPlanBackoffDays = road;
                t.newsProtectDays = int.MaxValue;
                comp.historyDone = false;
                var before = RandomState();
                int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
                WorldHistory.Generate(comp, 1);
                Expect(stepCalls == daily, $"HL2 refusal ran {stepCalls - daily} DailyStep calls");
                Expect(AutoTest.ErrorCount == errors + 1, "HL2 expected one refusal");
                RemoveExpectedError(errors, first, "Skipped unsafe 1-year history ");
                Expect(WorldHistory.LastYearsUsed == 0 && comp.historyDone && comp.chronicle.Count == count &&
                    stepCalls == daily && RandomState() == before, "HL2 refusal changed world or RNG, or can retry");
            }
            finally
            {
                t.darkAgeMaxYears = dark;
                t.roadPlanBackoffDays = road;
                t.newsProtectDays = protection;
                comp.historyDone = done;
                WorldHistory.LastYearsUsed = used;
            }
        }

        private static void ElapsedReaders()
        {
            var clock = SimClock.Save();
            var comp = LivingWorldComponent.Instance;
            var wars = comp.wars;
            int abandoned = Roads.StatRoutesAbandoned;
            try
            {
                const int now = 47 * GenDate.TicksPerYear, old = -550 * GenDate.TicksPerYear;
                SimClock.Restore(new SimClock.State(false, now - Find.TickManager.TicksGame));
                Readers(comp);
                var cutoff = new War { ended = true, endTicks = now - 3 * GenDate.TicksPerYear };
                comp.wars = new List<War> { cutoff, new() { ended = true, endTicks = cutoff.endTicks - 1 }, new() { ended = true, endTicks = old } };
                AccessTools.Method(typeof(LivingWorldComponent), "PruneWars").Invoke(comp, null);
                Expect(comp.wars.Count == 1 && comp.wars[0] == cutoff, "HL4 pruning beyond three years");
                int due = now - Tuning.T.roadBlockedDaysToAbandon * GenDate.TicksPerDay;
                foreach (int stamp in new[] { FactionState.Never, due + 1, due, old })
                {
                    var route = new RoadRoute { state = RouteState.Blocked, blockedSince = stamp };
                    var ledger = new RoadState();
                    AccessTools.Method(typeof(Roads), "Block").Invoke(null, new object[] { ledger, route, now });
                    bool expired = stamp == old || stamp == due;
                    Expect((route.state == RouteState.Abandoned) == expired && ledger.backoff.ContainsKey(route.PairKey) == expired &&
                        (stamp != FactionState.Never || route.blockedSince == now), $"HL4 route abandonment at {stamp}");
                }
            }
            finally
            {
                Roads.StatRoutesAbandoned = abandoned;
                comp.wars = wars;
                SimClock.Restore(clock);
            }
        }
    }

}
