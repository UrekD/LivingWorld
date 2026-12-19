using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// v0.4 followups F (v04-plan.md §7): one row per pair-day of the dated road history, stored under
    /// <c>lw_roadHistory</c>. A row is a record, never a planner: nothing here touches routes, traffic or backoff.
    /// </summary>
    internal sealed class RoadDay : IExposable
    {
        public RoadDay()
        {
        }

        /// <summary>The <c>Roads.PairKey</c> of the pair this row covers.</summary>
        internal long pair = -1;

        /// <summary><c>floor(TicksAbs / TicksPerDay)</c> at longitude zero when the row was written.</summary>
        internal int day = -1;

        /// <summary>Raw stock units delivered over this pair-day; finite and positive once written.</summary>
        internal double units = 0;

        /// <summary>Actual merchant arrivals observed unloading on this pair-day.</summary>
        internal int arrivals = 0;

        public void ExposeData()
        {
            Scribe_Values.Look(ref pair, "pair");
            Scribe_Values.Look(ref day, "day");
            Scribe_Values.Look(ref units, "units");
            Scribe_Values.Look(ref arrivals, "arrivals");
        }
    }

    /// <summary>
    /// The dated road history: <see cref="Note"/> records one row per pair-day where deliveries happen,
    /// <see cref="Lines"/> renders the three most recent retained pair-days for the settlement tab.
    /// </summary>
    internal static class RoadHistory
    {
        /// <summary>The window <c>Lines</c> shows and writes prune: today plus the six days before it.</summary>
        internal const int WindowDays = 7;

        /// <summary>The pairs admitted per day; a later pair on a full day is dropped whole.</summary>
        internal const int PairsPerDay = 128;

        /// <summary>Hard cap on the stored rows: 7 days x 128 pairs.</summary>
        internal const int MaxRecords = WindowDays * PairsPerDay;

        /// <summary>The day a tick belongs to, at longitude zero.</summary>
        internal static int DayOf(int ticksAbs) => ticksAbs / GenDate.TicksPerDay;

        /// <summary>Records raw units (and one arrival) on the pair-day of <paramref name="ticksAbs"/>. Prehistory and the
        /// future record nothing; a pair past the day's admission is dropped whole; sums saturate; the window is pruned on
        /// write, both the rows and the indexes together, and a write reads neither by scanning (v0.4 15). A record, never a
        /// planner: nothing here touches routes, traffic or backoff.</summary>
        internal static void Note(RoadState state, long pair, int ticksAbs, double units, int arrivals)
        {
            if (state?.history == null || pair <= 0 || arrivals < 0 || !double.IsFinite(units) || units < 0) return;
            if (units <= 0 && arrivals <= 0) return;
            if (SimClock.InHistory) return;
            if (ticksAbs > SimClock.TicksAbs) return; // a future delivery is not a fact yet
            int day = DayOf(ticksAbs);
            int nowDay = DayOf(SimClock.TicksAbs);
            int minDay = nowDay - WindowDays + 1;
            if (day < minDay || day > nowDay) return; // outside the retained window
            Prune(state, minDay);
            RoadDay row = state.HistoryAt(pair, day); // the index is the lookup: no pass over the rows
            if (row == null)
            {
                state.historyAdmitted ??= new Dictionary<int, int>();
                state.historyAdmitted.TryGetValue(day, out int used);
                if (used >= PairsPerDay) return; // the day's pairs are admitted; a later pair is dropped whole
                row = new RoadDay { pair = pair, day = day };
                state.history.Add(row);
                if (state.historyIndex != null) state.historyIndex[(pair, day)] = row;
                state.historyAdmitted[day] = used + 1;
            }
            double sum = row.units + units;
            row.units = double.IsFinite(sum) ? sum : double.MaxValue; // saturating sum
            int next = row.arrivals + arrivals;
            row.arrivals = next < 0 ? int.MaxValue : next; // saturating count
            state.historyVersion++;
        }

        /// <summary>
        /// v0.4 15: drops the days before <paramref name="minDay"/> from the rows and from both indexes together, and only when
        /// the window moved (once a day, not once a write). Rows another caller pulled out from under us (the removal path
        /// clears the list and the index) leave the admission counts stale; an empty history admits again.
        /// </summary>
        private static void Prune(RoadState state, int minDay)
        {
            state.historyAdmitted ??= new Dictionary<int, int>();
            if (state.history.Count == 0 && (state.historyIndex == null || state.historyIndex.Count == 0))
            {
                state.historyAdmitted.Clear();
                state.historyPrunedDay = int.MinValue;
                return;
            }
            if (state.historyPrunedDay == minDay) return;
            state.historyPrunedDay = minDay;
            for (int i = state.history.Count - 1; i >= 0; i--)
                if (state.history[i] == null || state.history[i].day < minDay) state.history.RemoveAt(i);
            if (state.historyIndex == null) return;
            var stalePairs = new List<(long pair, int day)>();
            foreach (KeyValuePair<(long pair, int day), RoadDay> entry in state.historyIndex)
                if (entry.Key.day < minDay) stalePairs.Add(entry.Key);
            foreach ((long pair, int day) key in stalePairs) state.historyIndex.Remove(key);
            var staleDays = new List<int>();
            foreach (KeyValuePair<int, int> entry in state.historyAdmitted)
                if (entry.Key < minDay) staleDays.Add(entry.Key);
            foreach (int stale in staleDays) state.historyAdmitted.Remove(stale);
        }

        /// <summary>The three most recent retained pair-days involving <paramref name="town"/>, ties by pair, oldest last:
        /// each row's date, raw units, both endpoints' labels and the observed arrivals, then the hint after a zero-arrival
        /// row. Lost or inactive endpoints are skipped; the roads switch stays out of it; no path is ever drawn.</summary>
        internal static IEnumerable<string> Lines(RoadState state, Settlement town, int ticksAbs)
        {
            foreach (RoadDay row in Selected(state, town, ticksAbs))
                foreach (string text in LineTexts(row))
                    yield return text;
        }

        /// <summary>
        /// The rows <see cref="Lines"/> shows, newest first, without formatting: the settlement tab caches these and repaints
        /// the text, so it can tell when a painted endpoint was razed, renamed or went quiet (v0.4 16).
        /// </summary>
        internal static List<RoadDay> Selected(RoadState state, Settlement town, int ticksAbs)
        {
            var found = new List<RoadDay>();
            if (!LivingWorldMod.Settings.showRoadHistory) return found; // v0.4 X: display gate; the rows keep being recorded either way
            if (state?.history == null || town == null) return found;
            if (LivingWorldComponent.Instance == null) return found;
            CompSettlementLife mine = town.GetComponent<CompSettlementLife>();
            if (mine == null || !mine.Active) return found;
            int today = DayOf(ticksAbs);
            int minDay = today - WindowDays + 1;
            foreach (RoadDay row in state.history)
            {
                if (row == null || row.pair <= 0 || row.day < minDay || row.day > today) continue;
                if (row.units <= 0 && row.arrivals <= 0) continue;
                Roads.SplitKey(row.pair, out int a, out int b);
                if (a != town.ID && b != town.ID) continue;
                Settlement other = LivingWorldComponent.WorldObjectById(a == town.ID ? b : a) as Settlement;
                if (other == null) continue;
                CompSettlementLife theirs = other.GetComponent<CompSettlementLife>();
                if (theirs == null || !theirs.Active) continue;
                found.Add(row);
            }
            found.Sort((x, y) => x.day != y.day ? y.day.CompareTo(x.day) : x.pair.CompareTo(y.pair));
            if (found.Count > 3) found.RemoveRange(3, found.Count - 3);
            return found;
        }

        /// <summary>One selected row's painted text and, after a zero-arrival row, the hint. The endpoints are resolved here,
        /// so whoever caches the text has to re-check them against these rows (v0.4 16).</summary>
        internal static List<string> LineTexts(RoadDay row)
        {
            var texts = new List<string>(2);
            Roads.SplitKey(row.pair, out int a, out int b);
            Settlement first = LivingWorldComponent.WorldObjectById(a) as Settlement;
            Settlement second = LivingWorldComponent.WorldObjectById(b) as Settlement;
            string date = GenDate.DateFullStringAt((long)row.day * GenDate.TicksPerDay + GenDate.TicksPerDay / 2, Vector2.zero);
            texts.Add("LW_Followup_RoadDay".Translate(
                date.Named("DATE"),
                UnitsText(row.units).Named("UNITS"),
                first.Label.Named("A"),
                second.Label.Named("B"),
                row.arrivals.ToString().Named("COUNT")).Resolve());
            if (row.arrivals == 0) texts.Add("LW_Followup_RoadHint".Translate().Resolve());
            return texts;
        }

        /// <summary>
        /// v0.4 32: a positive amount below one unit never paints as zero - the precision grows until the text shows a value
        /// above zero, whole units keep the plain rounding. Fix round 2 N6: zero (an arrival-only row) reads "0", not
        /// "0.0000". Localized like every other number here.
        /// </summary>
        private static string UnitsText(double units)
        {
            if (units <= 0d || units >= 1d) return units.ToString("F0");
            for (int p = 1; p <= 4; p++)
            {
                string text = units.ToString("F" + p);
                if (double.TryParse(text, out double shown) && shown > 0d) return text;
            }
            return units.ToString("F4");
        }
    }
}