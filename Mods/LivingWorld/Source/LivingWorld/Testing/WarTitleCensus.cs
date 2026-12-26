using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// War-names census: a read-only audit at the end of the history runs (the 10-year "history" and 300-year
    /// "history-long" plans). Counts the milestone wars (<see cref="WarTitles.Earns"/>: a town changed hands or the
    /// war ran long, ancient feuds and bloodless endings aside), how many earn a title, the share that is distinct
    /// and non-generic (gate: at least 75 %), repeat titles (target zero: every title carries its war's
    /// declared year, and wars that would share one get their two sides' names), and that deriving the titles draws no RNG. Zero
    /// perturbation: it reads the war list and the chronicle and compares Rand's compressed state around the
    /// derivation.
    /// </summary>
    internal static class WarTitleCensus
    {
        private const string Tag = "[LivingWorld:war-titles-census] ";
        private static string Seed => Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") ?? "livingworld";

        internal static void Register()
        {
            if (AutoTest.Plan is not ("history" or "history-long")) return;
            AutoTest.Checks.Add(Census);
        }

        private static IEnumerable<string> Census()
        {
            var bad = new List<string>();
            var comp = LivingWorldComponent.Instance;
            if (comp?.wars == null)
            {
                bad.Add("war-titles census: no live component at the end of the run");
                return bad;
            }
            var rand = Traverse.Create(typeof(Rand));
            ulong before = (ulong)rand.Property("StateCompressed").GetValue<ulong>();
            var titles = WarTitles.TitlesFor(comp);
            ulong after = (ulong)rand.Property("StateCompressed").GetValue<ulong>();
            if (before != after) bad.Add("war-titles census: deriving titles drew RNG");
            int wars = 0, ancient = 0, milestone = 0, titled = 0, townTitled = 0, yearTitled = 0;
            var seen = new HashSet<string>();
            var dupes = new List<string>();
            foreach (War w in comp.wars)
            {
                if (w == null) continue;
                wars++;
                if (w.ancient) { ancient++; continue; }
                if (!WarTitles.Earns(comp, w)) continue;
                milestone++;
                if (!titles.TryGetValue(w, out string title)) continue;
                titled++;
                if (WarTitles.RecordedTowns(comp, w).Count > 0) townTitled++; else yearTitled++;
                if (!seen.Add(title)) dupes.Add(title);
            }
            string share = milestone == 0 ? "n/a" : ((double)titled / milestone).ToString("P1");
            Log.Message(Tag + $"seed={Seed} plan={AutoTest.Plan} wars={wars} ancient={ancient} milestone={milestone} " +
                $"titled={titled} (town={townTitled} years={yearTitled}) share={share} dupes={dupes.Count} " +
                $"rng={(before == after ? "clean" : "DRAWN")}" +
                (dupes.Count == 0 ? "" : " [" + string.Join(",", dupes.Distinct()) + "]"));
            if (milestone > 0 && (double)titled / milestone < 0.75)
                bad.Add($"war-titles census: only {titled}/{milestone} milestone wars earned a title (gate: 75 %)");
            if (dupes.Count > 0) bad.Add($"war-titles census: {dupes.Count} repeat titles (zero homonym confusion required)");
            return bad;
        }
    }
}