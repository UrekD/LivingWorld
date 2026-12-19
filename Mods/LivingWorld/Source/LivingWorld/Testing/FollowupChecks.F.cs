using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// v0.4 F (§11 lane B): the dated road history rows. The landed suite (RoadHistoryChecks: F01 the recording rules
    /// through real deliveries, F02 the storage side) self-gates on the normal plan, so this row drives its Run() through
    /// reflection on the unchanged production under the followups plan and remaps its collected failures onto the case
    /// IDs: F01's problems carry "F01:", F02's carry its internal L1-L8 ids. A red here means the landed F production
    /// failed under this plan; the suite's own log lines ("roadshist ...") carry the detail.
    /// </summary>
    internal static partial class FollowupChecks
    {
        private static void F01F02RoadHistory()
        {
            MethodInfo run = typeof(RoadHistoryChecks).GetMethod("Run", BindingFlags.NonPublic | BindingFlags.Static);
            if (run == null) throw new Skip("RoadHistoryChecks.Run was not found (reflection adapter)");
            run.Invoke(null, null);
            List<string> bad = (List<string>)typeof(RoadHistoryChecks).GetField("problems", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            List<string> skips = (List<string>)typeof(RoadHistoryChecks).GetField("skipNotes", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            if (bad == null) throw new Skip("RoadHistoryChecks.problems was not found (reflection adapter)");
            foreach (string s in bad)
            {
                if (s.StartsWith("F01:")) Expect("F01", false, s.Substring(4));
                else if (IsF02Id(s)) Expect("F02", false, s);
                else Expect("F01", false, $"road-history setup failure attributed to F01: {s}");
            }
            if (skips != null)
                foreach (string s in skips)
                    SkipNote(s); // already carries its F01:/F02: prefix from the suite's own runner
        }

        /// <summary>Drives the landed road-history suite once under this plan and reports the remapped rows (the suite logs its own detail).</summary>
        private static void RunFRoadHistory()
        {
            int before = problems.Count;
            int skipsBefore = skipCount();
            try { F01F02RoadHistory(); }
            catch (Skip s) { SkipNote($"F01/F02: SKIP ({s.Message})"); return; }
            catch (Exception e) { problems.Add($"F01: threw {e.GetType().Name}: {e.Message}"); Log.Message($"{T}F01/F02: threw {e}"); return; }
            // v0.4 N21: propagate each case's explicit result — a case the suite skipped is not an "ok", and a
            // failure under an L-id (L1b included) belongs to F02, never to F01.
            List<string> newProblems = problems.Skip(before).ToList();
            bool f01Fail = newProblems.Any(p => p.StartsWith("F01:"));
            bool f02Fail = newProblems.Any(p => p.StartsWith("F02:") || IsF02Id(p));
            bool f01Skip = SkippedCase("F01", skipsBefore);
            bool f02Skip = SkippedCase("F02", skipsBefore);
            Log.Message($"{T}F01: {Result(f01Fail, f01Skip)}, F02: {Result(f02Fail, f02Skip)}");
        }

        /// <summary>
        /// v0.4 X: the road display gate. With the setting OFF the reader shows no rows; with it ON the staged row paints
        /// again. A row staged while OFF stays in the stored history (the recorder never reads the switch), which is what
        /// a later ON would show.
        /// </summary>
        private static void RoadDisplayGate(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) throw new Skip("need two passable tiles within the camp radius");
            CompSettlementLife a = Town(f, f.facA, tiles[0], "Gate road A");
            CompSettlementLife b = Town(f, f.facB, tiles[1], "Gate road B");
            RoadState st = Roads.State;
            if (st == null) throw new Skip("no road state");
            var rowsBefore = st.history.Select(d => d == null ? null : new RoadDay { pair = d.pair, day = d.day, units = d.units, arrivals = d.arrivals }).ToList();
            int versionBefore = st.historyVersion;
            long pair = Roads.PairKey(a.Settlement.ID, b.Settlement.ID);
            int ticks = SimClock.TicksAbs;
            bool was = LivingWorldMod.Stored.showRoadHistory;
            try
            {
                LivingWorldMod.Stored.showRoadHistory = false;
                st.history.Add(new RoadDay { pair = pair, day = RoadHistory.DayOf(ticks), units = 4, arrivals = 1 }); // recorded while hidden
                st.historyVersion++;
                Expect("F03", !RoadHistory.Lines(st, a.Settlement, ticks).Any(), "a road row is shown with the setting off");
                Expect("F03", st.history.Any(d => d != null && d.pair == pair), "the staged row did not stay recorded with the setting off");
                LivingWorldMod.Stored.showRoadHistory = true;
                List<string> lines = RoadHistory.Lines(st, a.Settlement, ticks).ToList();
                Expect("F03", lines.Any(l => l.Contains(a.Settlement.Label) && l.Contains(b.Settlement.Label)),
                    $"the staged row is not shown with the setting on: {lines.Count} row(s)");
            }
            finally
            {
                LivingWorldMod.Stored.showRoadHistory = was;
                st.history.Clear();
                foreach (RoadDay d in rowsBefore) if (d != null) st.history.Add(d);
                st.RebuildHistoryIndex();
                st.historyVersion = versionBefore;
            }
        }

        /// <summary>v0.4 N21: the suite's skip notes carry "{id}: SKIP (...)"; count how many the run added.</summary>
        private static int skipCount()
        {
            List<string> notes = (List<string>)typeof(RoadHistoryChecks).GetField("skipNotes", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            return notes?.Count ?? 0;
        }

        private static bool SkippedCase(string id, int skipsBefore)
        {
            List<string> notes = (List<string>)typeof(RoadHistoryChecks).GetField("skipNotes", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            if (notes == null) return false;
            for (int i = skipsBefore; i < notes.Count; i++)
                if (notes[i].StartsWith($"{id}: SKIP")) return true;
            return false;
        }

        private static string Result(bool fail, bool skipped) => fail ? "FAIL" : skipped ? "SKIP" : "ok";

        /// <summary>F02's expectations carry the suite's internal L-ids, not "F02:" (a prefix-only remap would miss them).
        /// v0.4 N21: the id may carry a suffix (L1b from fix round 2 N6) — anything L&lt;digit&gt;&lt;suffix&gt;: is an F02 id.</summary>
        private static bool IsF02Id(string s)
        {
            int colon = s.IndexOf(':');
            if (colon < 2 || !char.IsDigit(s[1])) return false;
            for (int i = 1; i < colon; i++)
                if (!char.IsLetterOrDigit(s[i])) return false;
            return s[0] == 'L';
        }
    }
}