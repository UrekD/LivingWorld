using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Coverage for the harness's second load: this class names a foreign slot and proves
    /// FirstRunChecks' cross-save hook stays inert for it.</summary>
    internal static class SecondSlotChecks
    {
        private const string Slot = "LW-second-slot";
        private const string Marker = "lw-secondslot-guard";
        private static bool named, hookRan;
        private static string expectedAck;
        private static readonly List<string> failures = new List<string>();

        internal static void Register()
        {
            if (AutoTest.Plan != "secondslot") return;
            AutoTest.BeforeSave.Add(BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Checks);
        }

        private static void BeforeSave()
        {
            GameDataSaveLoader.SaveGame(Slot);
            if (!File.Exists(GenFilePaths.FilePathForSavedGame(Slot)))
            {
                failures.Add($"S1 the save slot '{Slot}' was not written");
                return;
            }
            if (AutoTest.SecondLoadName != null)
            {
                failures.Add($"S1 a check class already named slot '{AutoTest.SecondLoadName}', this one yields");
                return;
            }
            AutoTest.SecondLoadName = Slot;
            named = true;
            expectedAck = LivingWorldComponent.Instance?.conflictAck;
            AutoTest.AfterSecondLoad.Add(AfterSecondLoad);
        }

        private static void StageMarker()
        {
            IncompatibleMods.TestActive.Clear();
            IncompatibleMods.TestActive.Add(Marker);
            IncompatibleMods.Invalidate();
        }

        // FirstRunChecks' own AfterReload (registered earlier) clears the set on the non-armed path; stage the
        // marker after it, so it is the set the harness's second load sees.
        private static void AfterReload() => StageMarker();

        private static void AfterSecondLoad()
        {
            hookRan = true;
            if (!AutoTest.SecondLoadName.Equals(Slot, StringComparison.OrdinalIgnoreCase))
                failures.Add($"S2 the second load ran for slot '{AutoTest.SecondLoadName}', expected '{Slot}'");
            if (FirstRunChecks.CrossLoadChecksRun != 1)
                failures.Add($"S2 FirstRunChecks' cross-save hook ran {FirstRunChecks.CrossLoadChecksRun} times for a foreign slot, expected 1 (counted, then inert)");
            if (!IncompatibleMods.TestActive.Contains(Marker))
                failures.Add($"S2 the staged marker did not survive the second load: [{string.Join(", ", IncompatibleMods.TestActive)}]");
            LWLog.Message($"[LivingWorld:test] S2 second load: foreign slot '{AutoTest.SecondLoadName}' loaded, FirstRunChecks' cross hook ran {FirstRunChecks.CrossLoadChecksRun} times, marker [{string.Join(", ", IncompatibleMods.TestActive)}] kept");
            // The harness loads the main save next: with the marker still active its conflict notice would see an
            // empty set and clear the acknowledgment, so the main fixture's set goes back before the restore.
            IncompatibleMods.TestActive.Clear();
            IncompatibleMods.TestActive.Add("rimwar");
            IncompatibleMods.Invalidate();
            string path = GenFilePaths.FilePathForSavedGame(Slot);
            if (File.Exists(path)) File.Delete(path);
        }

        private static IEnumerable<string> Checks()
        {
            if (!named) yield return "S1 the foreign slot was never named";
            else if (!hookRan) yield return "S2 the second load's hook never ran";
            foreach (string f in failures) yield return f;
            if (File.Exists(GenFilePaths.FilePathForSavedGame(Slot))) yield return "S2 the second slot's file outlived the run";
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (expectedAck.NullOrEmpty()) yield return "S1 the main save's acknowledgment was not captured before the save";
            else if (comp == null) yield return "S2 no component at the end of the run";
            else if (comp.conflictAck != expectedAck)
                yield return $"S2 the restored main save acknowledged '{comp.conflictAck ?? "(none)"}', expected '{expectedAck}'";
        }
    }
}