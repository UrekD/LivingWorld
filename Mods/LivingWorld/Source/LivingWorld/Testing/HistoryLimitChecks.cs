using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "history-limit": every history length up to <see cref="WorldHistory.MaxYears"/> is safe or refused
    /// loudly; the date arithmetic never wraps and the gates open exactly at the dynamic gap.</summary>
    internal static partial class HistoryLimitChecks
    {
        private static readonly List<string> problems = new List<string>();
        private static readonly System.Action[] Cases =
        {
            Since, NextGateClean, Scopes, Clamp, Gates, Sentinel, FitsHistoryGuard, StaleRefusalMarker, Eta, ElapsedReaders, SyncOffGate, ChunkedOffGate,
            DowngradePersists, PanelHold, LightReplayExact, FullReplayEveryEvent, ReplayFaultCleanup, ReplayMissingPicture, ReplayRefusedPublish,
            WindowSetupAborts, ReplayPlans, ReplayPictureAfterEvent, ReplayMarksChanges, LandingBaseClock, LandingMovesDates, LandingMovesWars,
            ClassicModeForgetsFaiths, LostFaithsForgotten, ThrownStartHandsBack, SkipKeepsFrames,
        };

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
            AutoTest.Checks.Add(() => completed == Cases.Length ? problems : problems.Append($"HL cases completed {completed}/{Cases.Length}"));
        }

        // The synchronous Off path: hook ownership is established before the driver starts; a real synchronous
        // generation must consult the gate on every notify, allow none, and leave the regen counters untouched.
        private static void SyncOffGate()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "HL9: no component"); return; }
            WorldDrawLayer_LWBorders layer = Find.World?.grid?.Surface?.GetLayer<WorldDrawLayer_LWBorders>();
            if (layer == null) { Expect(false, "HL9: no borders layer"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            int rebuilds = Territory.Rebuilds;
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Off;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                ExpectRegenAttempts(layer, () => WorldHistory.Generate(comp, 1), rebuilds);
                comp.lastDailyTick = Find.TickManager.TicksAbs; // the world's own history start sees the past as already generated
            }
            finally
            {
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                LandingHistory.ClearHook();
            }
        }

        // The chunked Off proof: the pump is driven by hand to the end (the harness never ticks a running history),
        // and the layer counters must not move around the run's two regen attempts.
        private static void ChunkedOffGate()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "HL10: no component"); return; }
            WorldDrawLayer_LWBorders layer = Find.World?.grid?.Surface?.GetLayer<WorldDrawLayer_LWBorders>();
            WorldHistory.HistoryPump pump = Current.Game?.GetComponent<WorldHistory.HistoryPump>();
            if (layer == null || pump == null) { Expect(false, "HL10: no borders layer or pump"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            int rebuilds = Territory.Rebuilds;
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Off;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                ExpectRegenAttempts(layer, () =>
                {
                    Expect(WorldHistory.GenerateChunked(comp, 1), "HL10: the chunked Off run did not start");
                    int guard = 0;
                    while (WorldHistory.Running && guard++ < 50000) pump.GameComponentUpdate();
                    Expect(!WorldHistory.Running, "HL10: the chunked Off run never finished");
                }, rebuilds);
                comp.lastDailyTick = Find.TickManager.TicksAbs;
            }
            finally
            {
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                LandingHistory.ClearHook();
            }
        }

        /// <summary>Runs a real regen attempt before and after <paramref name="run"/>: the counters move by that attempt
        /// alone, the gate is consulted but allows nothing, and the territory picture rebuilds during the run.</summary>
        private static void ExpectRegenAttempts(WorldDrawLayer_LWBorders layer, System.Action run, int rebuildsBefore)
        {
            int regens0 = layer.Regens, full0 = layer.FullRegens, incr0 = layer.IncrementalRegens;
            foreach (object _ in layer.Regenerate()) { } // a real regeneration attempt: the counters must move for it alone
            int afterAttempt = layer.Regens;
            Expect(afterAttempt == regens0 + 1 && layer.FullRegens == full0 + 1 && layer.IncrementalRegens == incr0,
                $"HL9/10: the test's own regen attempt did not move the counters ({regens0}/{full0}/{incr0} -> {layer.Regens}/{layer.FullRegens}/{layer.IncrementalRegens})");
            run();
            Expect(layer.Regens == afterAttempt && layer.FullRegens == full0 + 1 && layer.IncrementalRegens == incr0,
                $"HL9/10: the Off run moved the layer counters ({afterAttempt}/{full0 + 1}/{incr0} -> {layer.Regens}/{layer.FullRegens}/{layer.IncrementalRegens})");
            Expect(HistoryTimeLapse.StatDecisions > 0, "HL9/10: the Off run never consulted the gate (the hook was not owned during generation)");
            Expect(HistoryTimeLapse.StatAllowed == 0, $"HL9/10: Off allowed {HistoryTimeLapse.StatAllowed} layer notifies during the run");
            Expect(Territory.Rebuilds > rebuildsBefore, "HL9/10: the territory picture never rebuilt during the run");
            Expect(!LandingHistory.Hooked, "HL9/10: the hook outlived the run");
        }

        // The Full-to-Light self-throttle persists for the whole run: with every redraw over budget, exactly one
        // downgrade fires and the effective mode reads Light afterwards, not the stored Full.
        private static void DowngradePersists()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "HL11: no component"); return; }
            WorldDrawLayer_LWBorders layer = Find.World?.grid?.Surface?.GetLayer<WorldDrawLayer_LWBorders>();
            if (layer == null) { Expect(false, "HL11: no borders layer"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            double lastRegen = layer.LastRegenMs;
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Full;
                layer.LastRegenMs = HistoryTimeLapse.RedrawEveryMs + 1;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                WorldHistory.Generate(comp, 1);
                Expect(HistoryTimeLapse.StatDecisions >= 2, $"HL11: only {HistoryTimeLapse.StatDecisions} gate decisions, too few to prove persistence across calls");
                Expect(HistoryTimeLapse.StatDowngrades == 1, $"HL11: the self-throttle fired {HistoryTimeLapse.StatDowngrades} times, expected exactly 1");
                Expect(HistoryTimeLapse.RunMode == HistoryTimeLapseMode.Light, $"HL11: the run's mode reads {HistoryTimeLapse.RunMode} after the run, expected Light");
                Expect(WorldHistory.LastReplayMode == HistoryTimeLapseMode.Light, $"HL11: the replay would start in {WorldHistory.LastReplayMode}, expected Light (the downgraded mode)");
            }
            finally
            {
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                layer.LastRegenMs = lastRegen;
                LandingHistory.ClearHook();
            }
        }

        // The lapse panel's own hold, independent of the harness: ChunkBeat's pause enforcement off, TestPause off
        // and the startup pause refused, the clock must not move once from the run's first frame while days advance.
        private static void PanelHold()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "the panel-hold case: no component"); return; }
            WorldHistory.HistoryPump pump = Current.Game?.GetComponent<WorldHistory.HistoryPump>();
            if (pump == null) { Expect(false, "the panel-hold case: no pump"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            string envBefore = System.Environment.GetEnvironmentVariable("LW_PROGRESS_WINDOW_IN_AUTOTEST");
            bool enforceBefore = AutoTest.ChunkBeatNoPauseEnforce;
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Light;
                LandingHistory.SuppressOpaqueWindow = true;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                System.Environment.SetEnvironmentVariable("LW_PROGRESS_WINDOW_IN_AUTOTEST", "1");
                WorldHistory.TestPause = false;
                AutoTest.ChunkBeatNoPauseEnforce = true;
                Expect(WorldHistory.GenerateChunked(comp, 1), "the panel-hold run did not start");
                Expect(Find.WindowStack.WindowOfType<HistoryLapsePanel>() != null, "the panel-hold run left no lapse panel open");
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal; // refuse the startup pause: only the panel may hold the clock
                Expect(Find.TickManager.CurTimeSpeed != TimeSpeed.Paused, "the startup pause could not be refused (the player does not have control?)");
                Expect(Find.TickManager.Paused, "the lapse panel does not hold the clock on a refused startup pause");
                int baseTicks = Find.TickManager.TicksGame; // the run's first frame
                bool moved = false;
                int guard = 0;
                while (WorldHistory.Running && guard++ < 50000)
                {
                    pump.GameComponentUpdate();
                    if (!WorldHistory.Running) break;
                    Find.TickManager.TickManagerUpdate();
                    if (Find.TickManager.TicksGame != baseTicks) { moved = true; break; }
                }
                Expect(!moved, $"TicksGame moved {baseTicks} -> {Find.TickManager.TicksGame} while the lapse panel held it (no independent hold)");
                Expect(!WorldHistory.Running, "the panel-held run never finished");
            }
            finally
            {
                int drain = 0;
                while (WorldHistory.Running && drain++ < 50000) pump.GameComponentUpdate();
                WorldHistory.ReplayStop();
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                LandingHistory.SuppressOpaqueWindow = false;
                LandingHistory.ClearHook();
                AutoTest.ChunkBeatNoPauseEnforce = enforceBefore;
                if (envBefore != null) System.Environment.SetEnvironmentVariable("LW_PROGRESS_WINDOW_IN_AUTOTEST", envBefore);
                else System.Environment.SetEnvironmentVariable("LW_PROGRESS_WINDOW_IN_AUTOTEST", null);
            }
        }

        // Light replays exactly the key events: every Notable-or-higher chronicle entry (the opening is Major)
        // and nothing below it, each carrying its picture.
        private static void LightReplayExact()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "the light-replay case: no component"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            int pruneBefore = comp.chronicle.PruneRuns;
            var seen = comp.chronicle.entries.Select(e => e.id).ToHashSet();
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Light;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                WorldHistory.Generate(comp, 1);
                Expect(comp.chronicle.PruneRuns == pruneBefore, "the light case pruned the chronicle, so its counts no longer hold");
                var key = comp.chronicle.entries.Where(e => !seen.Contains(e.id) && e.def.importance >= ChronicleImportance.Notable).ToList();
                Expect(WorldHistory.ReplayEvents.All(e => e.def.importance >= ChronicleImportance.Notable), "the light replay recorded a below-key event");
                Expect(WorldHistory.ReplayEvents.Select(e => e.id).SequenceEqual(key.Select(e => e.id)),
                    $"the light replay is not exactly the {key.Count} key events (recorded {WorldHistory.ReplayEvents.Count})");
                for (int i = 0; i < WorldHistory.ReplayEvents.Count; i++)
                    Expect(WorldHistory.ReplayPictureOf(i) >= 0, $"the light replay's event {i} carries no picture");
            }
            finally
            {
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                LandingHistory.ClearHook();
            }
        }

        // Full records and picture-checks every chronicle event including the opening, publishes each on the map,
        // and a refused publish ends the replay.
        private static void FullReplayEveryEvent()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "the full-replay case: no component"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            int pruneBefore = comp.chronicle.PruneRuns;
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            var seen = comp.chronicle.entries.Select(e => e.id).ToHashSet();
            int publishesBefore = Territory.ReplayPublishes;
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Full;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                Expect(WorldHistory.Generate(comp, 1), "the full run did not start");
                Expect(comp.chronicle.PruneRuns == pruneBefore, "the full case pruned the chronicle, so its counts no longer hold");
                var every = comp.chronicle.entries.Where(e => !seen.Contains(e.id)).ToList();
                Expect(every.Any(e => e.defName == "LW_StoryBegins"), "the full run's chronicle holds no opening event");
                Expect(every.Find(e => e.defName == "LW_StoryBegins")?.text.StripTags().Contains("1 year of") == true, $"the opening of a one-year history reads: {every.Find(e => e.defName == "LW_StoryBegins")?.text}");
                Expect(WorldHistory.ReplayEvents.Select(e => e.id).SequenceEqual(every.Select(e => e.id)),
                    $"the full replay is not every chronicle event including the opening (replayed {WorldHistory.ReplayEvents.Count} of {every.Count})");
                int events = WorldHistory.ReplayEvents.Count;
                for (int i = 0; i < events; i++)
                    Expect(WorldHistory.ReplayPictureOf(i) >= 0, $"the full replay's event {i} carries no picture");
                Expect(PreLandingChain.FoundingsShown(out string foundWhy), "the full replay: " + foundWhy);
                Expect(events == 0 || WorldHistory.ReplayYearOf(WorldHistory.ReplayEvents[events - 1]) == 1, "the opening of a one-year history is not in its year 1");
                TerritorySource[] finalSources = WorldHistory.ReplayFinalPicture; // forgotten when the replay ends
                // the opening publishes inside Generate: the map must already show event 0's picture
                string stepWhy = null;
                int steps = 0;
                if (events == 0) stepWhy = "the replay recorded no events";
                else if (!PreLandingChain.SamePicture(WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(0)), Territory.Current?.sources, out string openWhy))
                    stepWhy = "the opening does not show event 0's picture (" + openWhy + ")";
                else
                {
                    while (WorldHistory.ReplayPlaying && steps < events)
                    {
                        try { WorldHistory.ReplayStep(); }
                        catch (System.Exception e) { stepWhy = "stepping threw: " + e.GetBaseException().Message; break; }
                        steps++;
                        int cur = WorldHistory.ReplayCursor; // -1 once the last event stopped it
                        if (cur >= 0 && !PreLandingChain.SamePicture(WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(cur)), Territory.Current?.sources, out string curWhy))
                        { stepWhy = $"step {steps} does not show event {cur}'s picture ({curWhy})"; break; }
                    }
                }
                Expect(steps == events && stepWhy == null, $"the full replay did not play every event onto the map ({steps} of {events}" + (stepWhy == null ? ")" : ": " + stepWhy + ")"));
                Expect(Territory.ReplayPublishes - publishesBefore == events, $"the full replay published {Territory.ReplayPublishes - publishesBefore} pictures for {events} events");
                Expect(WorldHistory.ReplayPublishFails == 0 && !WorldHistory.ReplayFailed, "the full replay had a false publish");
                if (events > 0 && stepWhy == null)
                    Expect(PreLandingChain.SamePicture(finalSources, Territory.Current?.sources, out string finalWhy), "the replay stop did not restore the final picture (" + finalWhy + ")");
                // A refused publish ends the replay and not the landing: a second pass with the fault on.
                int errors2 = AutoTest.ErrorCount, first2 = AutoTest.FirstErrors.Count;
                Territory.ReplayPublishFault = true;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                WorldHistory.Generate(comp, 1);
                Expect(WorldHistory.ReplayFailed && WorldHistory.Landed, "a refused publish did not end the full replay alone");
                Expect(!WorldHistory.ReplayPlaying && WorldHistory.ReplayPanel == null && !WorldHistory.ReplayPublished, "the failed full replay left state behind");
                RemoveExpectedError(errors2, first2, "[LivingWorld:history-chunk] replay failed");
            }
            finally
            {
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                Territory.ReplayPublishFault = false;
                LandingHistory.ClearHook();
            }
            Expect(AutoTest.ErrorCount == errors, "the full-replay case logged an unexpected extra error");
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add("history-limit: " + message);
        }

        private static int completed;
        private static void Run()
        {
            foreach (System.Action check in Cases)
            {
                int before = problems.Count;
                try { check(); completed++; }
                catch (System.Exception ex) { problems.Add($"{check.Method.Name}: {ex}"); }
                Log.Message($"[LivingWorld:test] HL {check.Method.Name} issues={problems.Count - before}");
            }
            WorldHistory.ReplayStop(); // the colony goes on with the live map
        }

        // The replay fault scenario: a throw from a replay publish ends the replay alone, leaves no replay state behind and lets
        // the player land; with one publish allowed first, the end restores the final picture.
        private static void ReplayFaultCleanup()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "the replay fault case: no component"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Light;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                WorldHistory.ReplayFault = new System.InvalidOperationException("the test replay publish throws");
                WorldHistory.ReplayFaultAfterPublishes = 0;
                WorldHistory.Generate(comp, 2);
                Expect(WorldHistory.ReplayFaultsFired == 1, $"the replay fault fired {WorldHistory.ReplayFaultsFired} times, expected exactly 1 (the first recorded event carried no picture?)");
                Expect(WorldHistory.ReplayFailed, "the replay throw did not mark the replay as failed");
                Expect(!WorldHistory.Failed && !comp.historyFailed && WorldHistory.Landed, "the replay throw failed the finished history");
                Expect(!WorldHistory.ReplayPlaying && WorldHistory.ReplayPanel == null && !WorldHistory.ReplayPublished, "the failed replay left state behind");
                CheckNextGate(false, "after a replay that threw");
                RemoveExpectedError(errors, first, "[LivingWorld:history-chunk] replay failed");
                // Second pass: one publish succeeds, the next throws; the end clears the published state and restores.
                errors = AutoTest.ErrorCount;
                first = AutoTest.FirstErrors.Count;
                WorldHistory.ReplayFaultAfterPublishes = 1;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                int publishes = Territory.ReplayPublishes;
                WorldHistory.Generate(comp, 2);
                Expect(WorldHistory.ReplayPlaying && Territory.ReplayPublishes > publishes, "the second replay did not start with a publish");
                TerritorySource[] finalSources = WorldHistory.ReplayFinalPicture;
                WorldHistory.ReplayStep(); // a panel draws on behind it: the fault must not reach the caller
                Expect(WorldHistory.ReplayFaultsFired == 1 && WorldHistory.ReplayFailed, "the replay step did not fail over the injected fault");
                Expect(!WorldHistory.ReplayPlaying && !WorldHistory.ReplayPublished, "the failed step did not clear the published replay state");
                Expect(PreLandingChain.SamePicture(finalSources, Territory.Current?.sources, out string why), "the failed step did not restore the final picture (" + why + ")");
            }
            finally
            {
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                WorldHistory.ReplayFault = null;
                WorldHistory.ReplayFaultAfterPublishes = 0;
                LandingHistory.ClearHook();
            }
            RemoveExpectedError(errors, first, "[LivingWorld:history-chunk] replay failed");
            Expect(AutoTest.ErrorCount == errors, "the replay fault case logged an unexpected extra error");
        }

        // A recorded event without a picture: the replay fails at its first event, the history lands all the same.
        private static void ReplayMissingPicture()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "the missing-picture case: no component"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Light;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                WorldHistory.TestRecordWithoutPicture = true;
                WorldHistory.Generate(comp, 2);
                Expect(WorldHistory.ReplayRecorded > 0, "the missing-picture case recorded no events (the fixture proves nothing)");
                Expect(WorldHistory.ReplayFailed, "the replay did not fail over a missing picture");
                Expect(WorldHistory.Landed && !comp.historyFailed, "a missing picture failed the finished history");
                Expect(!WorldHistory.ReplayPlaying && WorldHistory.ReplayPanel == null, "the failed replay left state behind");
                CheckNextGate(false, "after the missing-picture replay failure");
            }
            finally
            {
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                WorldHistory.TestRecordWithoutPicture = false;
                LandingHistory.ClearHook();
            }
            RemoveExpectedError(errors, first, "[LivingWorld:history-chunk] replay failed");
            Expect(AutoTest.ErrorCount == errors, "the missing-picture case logged an unexpected extra error");
        }

        // A refused publish: the replay fails at its first publish, the history lands all the same.
        private static void ReplayRefusedPublish()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "the refused-publish case: no component"); return; }
            int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            int publishes = Territory.ReplayPublishes;
            try
            {
                LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Light;
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                Territory.ReplayPublishFault = true;
                WorldHistory.Generate(comp, 2);
                Expect(WorldHistory.ReplayRecorded > 0, "the refused-publish case recorded no events (the fixture proves nothing)");
                Expect(Territory.ReplayPublishes == publishes, "the refused publish still published a picture");
                Expect(WorldHistory.ReplayPublishFails > 0 && WorldHistory.ReplayFailed, "the replay did not fail over a refused publish");
                Expect(WorldHistory.Landed && !comp.historyFailed, "a refused publish failed the finished history");
                Expect(!WorldHistory.ReplayPlaying && WorldHistory.ReplayPanel == null, "the failed replay left state behind");
                CheckNextGate(false, "after the refused-publish replay failure");
            }
            finally
            {
                LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
                Territory.ReplayPublishFault = false;
                LandingHistory.ClearHook();
            }
            RemoveExpectedError(errors, first, "[LivingWorld:history-chunk] replay failed");
            Expect(AutoTest.ErrorCount == errors, "the refused-publish case logged an unexpected extra error");
        }

        // The chunked hold setup is transactional: a failure after Begin aborts the run, and Next asks before it lands over it.
        private static void WindowSetupAborts()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "the window-fault case: no component"); return; }
            if (Current.Game?.GetComponent<WorldHistory.HistoryPump>() == null) { Expect(false, "the window-fault case: no pump"); return; }
            TimeSpeed speedBefore = Find.TickManager.CurTimeSpeed;
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            try
            {
                LandingHistory.TestEstablishHook(comp);
                HistoryTimeLapse.ResetRunState();
                WorldHistory.WindowSetupFault = new System.InvalidOperationException("the test window construction throws");
                Expect(WorldHistory.GenerateChunked(comp, 1), "the window fault did not report the run as handled");
                Expect(WorldHistory.Failed && comp.historyFailed, "the window fault did not abort the run");
                Expect(!WorldHistory.Running, "the aborted setup left a history running (Next stays locked)");
                Expect(!WorldHistory.Landed, "the aborted setup still reports a landing");
                Expect(Find.TickManager.CurTimeSpeed == speedBefore, "the aborted setup left the clock paused");
                Expect(Find.WindowStack.WindowOfType<HistoryProgressWindow>() == null && Find.WindowStack.WindowOfType<HistoryLapsePanel>() == null, "the aborted setup left a hold window open");
                CheckNextGate(true, "after the aborted window setup");
                LandingHistory.LandAnyway = comp; // what the dialog's Land button sets
                CheckNextGate(false, "after the player chose to land without a history");
            }
            finally
            {
                WorldHistory.WindowSetupFault = null;
                LandingHistory.LandAnyway = null;
                LandingHistory.ClearHook();
            }
            RemoveExpectedError(errors, first, "[LivingWorld:history] ABORT");
            Expect(AutoTest.ErrorCount == errors, "the window-fault case logged an unexpected extra error");
            // The plan's own history must still read complete afterwards: clear the case's abort markers.
            comp.historyFailed = false;
            WorldHistory.ResetFailed();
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

        // Both Next paths gate on the page's CanDoNext, whose postfix is the prelanding guard; a bare page exercises
        // the real method (dev mode auto-selects a tile), so a refusal is attributable to the run's own markers.
        private static void CheckNextGate(bool expectRefused, string when)
        {
            var page = new Page_SelectStartingSite();
            bool can;
            try { can = Traverse.Create(page).Method("CanDoNext").GetValue<bool>(); }
            catch (System.Exception e) { Expect(false, $"the site-page Next probe threw {when}: {e.GetBaseException().Message}"); return; }
            Expect(can != expectRefused, $"the site-page Next gate {(expectRefused ? "allowed" : "refused")} landing {when}");
            if (!expectRefused) return;
            var before = Find.GameInitData?.startingTile;
            page.OnAcceptKeyPressed(); // the accept-key path: behind a refused gate it must not reach DoNext
            var after = Find.GameInitData?.startingTile;
            Expect(System.Nullable.Equals(before, after), $"the accept key landed the player {when}");
            if (!WorldHistory.Failed && !(LivingWorldComponent.Instance?.historyFailed ?? false)) return;
            // Two refusals, one dialog: Next says why and offers the ways on.
            int dialogs = 0;
            while (Find.WindowStack.WindowOfType<Dialog_HistoryFailed>() is { } dialog && dialogs++ < 5) Find.WindowStack.TryRemove(dialog, doCloseSound: false);
            Expect(dialogs == 1, $"the refused Next opened {dialogs} dialogs over the failed history {when}, expected 1");
        }

        // The clean control for the gate: with no run marker set the site page accepts, so refusals elsewhere come
        // from the guard's markers alone.
        private static void NextGateClean()
        {
            CheckNextGate(false, "with clean run markers");
        }

        // StartHistory clears the unsafe-refusal marker on entry: one attempt's refusal cannot suppress the next start.
        private static void StaleRefusalMarker()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { Expect(false, "the stale-marker case: no component"); return; }
            var t = Tuning.T;
            int protection = t.newsProtectDays;
            int years = LivingWorldMod.Settings.historyYears;
            bool done = comp.historyDone;
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            try
            {
                t.newsProtectDays = int.MaxValue;
                comp.historyDone = false;
                Expect(!WorldHistory.Generate(comp, 1), "the stale-marker case did not force a refusal");
                Expect(WorldHistory.BeginRefusedUnsafe && comp.historyDone, "the refusal did not set the unsafe marker");
                comp.historyDone = false;
                LivingWorldMod.Settings.historyYears = 0;
                comp.StartHistoryForLanding();
                Expect(!WorldHistory.BeginRefusedUnsafe, "the early-return start kept the earlier game's unsafe marker");
                Expect(comp.historyDone, "the zero-year start did not mark the game done");
            }
            finally
            {
                t.newsProtectDays = protection;
                LivingWorldMod.Settings.historyYears = years;
                comp.historyDone = done;
            }
            RemoveExpectedError(errors, first, "Skipped unsafe 1-year history ");
        }

        // The ETA arithmetic: the rough estimate must not truncate a sub-1 ms/day rate to zero, and the completed-day
        // count it reads is the run's own (first, middle and last day).
        private static void Eta()
        {
            // 90 ms over 100 days = 0.9 ms/day; integer division would truncate the rate to 0.
            Expect(WorldHistory.RoughEstimateMs(90, 100, 365) == 328, "HL8 rough estimate truncated the sub-millisecond rate");
            Expect(WorldHistory.RoughEstimateMs(1000, 100, 200) == 2000, "HL8 rough estimate is wrong");
            Expect(WorldHistory.RoughEstimateMs(0, 100, 200) == 0 && WorldHistory.RoughEstimateMs(500, 0, 200) == 0, "HL8 rough estimate is not zero at the bounds");
            Expect(WorldHistory.WindowEstimateMs(4500, 100) == 10000, "HL8 window estimate is wrong");
            Expect(WorldHistory.WindowEstimateMs(0, 100) == 0, "HL8 window estimate is not zero");
            Expect(WorldHistory.EstimateRemainingMs(out _) == 0, "HL8 estimated time left with no history running");
            // One completed-day definition everywhere: after k completed days the run reads k (runDay is k-1 then,
            // -1 before the first day), and the ETA's done/left split uses that same count.
            System.Reflection.FieldInfo runDayField = AccessTools.Field(typeof(WorldHistory), "runDay");
            System.Reflection.FieldInfo runYearsField = AccessTools.Field(typeof(WorldHistory), "runYears");
            int yearsSaved = (int)runYearsField.GetValue(null), daySaved = (int)runDayField.GetValue(null);
            try
            {
                runYearsField.SetValue(null, 2);
                int total = WorldHistory.ProgressTotalDays;
                foreach (int k in new[] { 0, 1, total / 2, total - 1, total })
                {
                    runDayField.SetValue(null, k == 0 ? -1 : k - 1);
                    Expect(WorldHistory.ProgressDays == k, $"the progress reads {WorldHistory.ProgressDays} completed days, expected {k}");
                    Expect(WorldHistory.ProgressTotalDays - WorldHistory.ProgressDays == total - k, $"the days left read wrong at {k} completed days");
                    Expect(WorldHistory.RoughEstimateMs(900, WorldHistory.ProgressDays, total - k) == WorldHistory.RoughEstimateMs(900, k, total - k), "the ETA does not read the same completed-day count");
                }
            }
            finally
            {
                runYearsField.SetValue(null, yearsSaved);
                runDayField.SetValue(null, daySaved);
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
