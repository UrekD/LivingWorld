using System;
using System.Collections.Generic;
using System.Linq;

namespace LivingWorld.Testing
{
    /// <summary>
    /// v0.4 E (§11 lane B): the E01 row over the landed visitor-return memory suite (FollowupChecks.E1.cs, E01a-E01r).
    /// The E02 row moved to FollowupChecks.E2.cs: the credited courier completion now has a production surface to
    /// drive (the E1 fixture's request plus the landed courier machinery), so it asserts instead of SKIPping.
    /// </summary>
    internal static partial class FollowupChecks
    {
        /// <summary>
        /// E01: every constituent of the landed visitor-return suite (E01a-E01r) executed clean in this run — v0.4
        /// review 26: the aggregate now fails on constituents that were skipped, absent or failed, not only on
        /// recorded problems, so a suite that never ran its witnesses can no longer report success.
        /// </summary>
        private static void E01Aggregate()
        {
            List<string> notRun = e1Constituents.Where(c => !e1Executed.Contains(c)).ToList();
            List<string> skipped = e1Constituents.Where(c => e1Skipped.Contains(c)).ToList();
            // v0.4 item 26: E01r's Hospitality guest is environment-gated — with Hospitality not active the case
            // cannot run, and its skip stays loud (SkipNote + the not-run report) but is not a witness failure;
            // with Hospitality active, a skipped E01r fails the aggregate as before.
            if (!HospitalityCompat.Active) skipped.Remove("E01r");
            List<string> failed = e1Constituents.Where(c => e1Failed.Contains(c)).ToList();
            Expect("E01", notRun.Count == 0 && skipped.Count == 0 && failed.Count == 0,
                $"the E01 constituents did not all execute clean: not-run=[{string.Join(",", notRun)}] skipped=[{string.Join(",", skipped)}] failed=[{string.Join(",", failed)}]");
        }

    }
}