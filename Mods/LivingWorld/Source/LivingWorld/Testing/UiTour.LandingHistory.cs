using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>The pre-landing flow's tour steps: the site page with the history starting on it, a real Skip click on
/// the lapse panel, the replay on the map (a town that appears, one that falls, one that is taken, close up, with a tile
/// selected, its longest text) with a real Skip click, the failed history's dialog, then the landing.</summary>
public static partial class UiTour
{
    static partial void AddLandingHistoryTourSteps()
    {
        AddTraceStep("prelanding-chain", PreLandingChainStep);
        AddTraceStep("prelanding-history", PreLandingHistoryStep);
        AddTraceStep("prelanding-replay-town", () => PreLandingReplayChange(TownChange.Appeared, required: true));
        AddTraceStep("prelanding-replay-zoom", PreLandingReplayZoomStep);
        AddTraceStep("prelanding-replay-fall", () => PreLandingReplayChange(TownChange.Fell, required: false));
        AddTraceStep("prelanding-replay-taken", () => PreLandingReplayChange(TownChange.ChangedHands, required: false));
        AddTraceStep("prelanding-replay-tile", PreLandingReplayTileStep);
        AddTraceStep("prelanding-replay-text", PreLandingReplayTextStep);
        AddTraceStep("prelanding-replay", PreLandingReplayStep);
        AddTraceStep("prelanding-failed", PreLandingFailedStep);
        AddTraceStep("prelanding-land", PreLandingLandStep);
    }

    private static int tourHistoryYears = -1;
    private static float tourPriorScale = -1f;
    private static float tourPriorZoom = -1f;
    private static PlanetTile tourPickedTile = PlanetTile.Invalid;

    private static void PreLandingChainStep()
    {
        DeclareTourStepGrace(600f, "the world generation and the site page opening");
        CloseTourWindows();
        Current.ProgramState = ProgramState.Entry;
        // Deterministic mid-history fixture: a long history cannot finish before the step frames it, and no
        // regeneration interrupts it (the headless plan keeps the regenerate proof).
        tourHistoryYears = LivingWorldMod.Stored.historyYears;
        LivingWorldMod.Stored.historyYears = 30;
        tourPriorScale = Prefs.UIScale;
        Prefs.UIScale = 1.25f; // the Skip clicks below must deliver at a non-1 UI scale
        PreLandingChain.RegenAfterDays = int.MaxValue;
        PreLandingChain.AutoLand = false;
        PreLandingChain.Begin();
        WorldHistory.TestPause = true; // the run holds at its start until the history step delivers the Skip click
        WorldHistory.TestPauseDay = 0;
        WorldHistory.TestReplayAfterSkip = true; // one chain shows both: a skipped history has no replay of its own
        HistoryReplayPanel.TestHold = true; // the replay steps below frame their own events
        // The chain runs in the entry scene; the host's playing roots keep ticking the map-less game.
        Current.ProgramState = ProgramState.Entry;
        PollChain(stage => stage == PreLandingChain.Stage.SitePage, "the site page opened");
        Log.Message("[LivingWorld:ui] prelanding: the site page is open - the history starts on it (the panel shows)");
    }

    private static void PreLandingHistoryStep()
    {
        DeclareTourStepGrace(300f, "the mid-run hold checks, the Next refusal and the skipped days finishing");
        // The paused fixture holds the run mid-history at any machine speed; the stage is read inside the frame loop
        // because a PollChain-style helper returns after scheduling its first frame, so reading right after races it.
        float deadline = Time.realtimeSinceStartup + 120f;
        HistoryLapsePanel panel = null;
        int frozenTicks = -1;
        int nextFrames = 0;
        void WaitRunning()
        {
            var stage = PreLandingChain.Chain;
            if (stage == PreLandingChain.Stage.HistoryRunning)
            {
                panel = Find.WindowStack.WindowOfType<HistoryLapsePanel>();
                if (panel == null) throw new InvalidOperationException("pre-landing chain: the lapse panel is not open");
                if (panel.SkipScreenCenter == Vector2.zero) { nextFrame = WaitRunning; return; } // not drawn yet
                // The lapse panel's forcePause must hold the clock: it reads paused and the tick must not move.
                if (!Find.TickManager.Paused) throw new InvalidOperationException("pre-landing chain: the clock is not held while the lapse panel is open");
                if (frozenTicks < 0) { frozenTicks = Find.TickManager.TicksGame; nextFrame = WaitClockFrozen; return; }
                Log.Message($"[LivingWorld:ui] prelanding: history at {WorldHistory.ProgressDays}/{WorldHistory.ProgressTotalDays} days - the panel and the map are on screen (UI scale {Prefs.UIScale})");
                LogDiagnostics("history", panel, panel.SkipScreenCenter);
                QueueClick(SitePageNextScreenCenter());
                nextFrame = WaitNextRefused;
                return;
            }
            if (stage is PreLandingChain.Stage.HistoryDone or PreLandingChain.Stage.Landing or PreLandingChain.Stage.Landed)
                throw new InvalidOperationException($"pre-landing chain: the history finished before the mid-run Skip could be delivered (stage {stage}, Skip untested)");
            if (stage == PreLandingChain.Stage.Failed)
                throw new InvalidOperationException("pre-landing chain: " + PreLandingChain.Failure);
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the history never got under way");
            PreLandingChain.StepUpdate();
            nextFrame = WaitRunning;
        }
        void WaitClockFrozen()
        {
            if (Find.TickManager.TicksGame != frozenTicks) throw new InvalidOperationException("pre-landing chain: the clock ticked while the lapse panel was open (no hold)");
            nextFrame = WaitRunning;
        }
        void WaitNextRefused()
        {
            if (++nextFrames < 4) { nextFrame = WaitNextRefused; return; } // the press/release pair and the page's redraw
            if (Find.WindowStack.WindowOfType<Page_SelectStartingSite>() == null) throw new InvalidOperationException("pre-landing chain: the Next click closed the site page mid-history");
            if (Current.ProgramState != ProgramState.Entry) throw new InvalidOperationException("pre-landing chain: the Next click started the landing mid-history");
            if (PreLandingChain.Chain != PreLandingChain.Stage.HistoryRunning || !WorldHistory.Running) throw new InvalidOperationException("pre-landing chain: the Next click moved the chain past the running history");
            Log.Message("[LivingWorld:ui] prelanding: the Next click mid-history changed nothing - the running history refused it");
            QueueClick(panel.SkipScreenCenter);
            nextFrame = WaitHit;
        }
        void WaitHit()
        {
            if (panel.SkipHit) { nextFrame = WaitEnded; return; }
            if (Time.realtimeSinceStartup > deadline)
            {
                LogDiagnostics("history-wait", panel, panel.SkipScreenCenter);
                throw new TimeoutException("pre-landing chain: the Skip click never reached the button");
            }
            nextFrame = WaitHit;
        }
        void WaitEnded()
        {
            if (PreLandingChain.Chain != PreLandingChain.Stage.HistoryRunning)
            {
                Log.Message("[LivingWorld:ui] prelanding: the Skip click hit the button from a real click and ended the history");
                return;
            }
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the skip did not end the history");
            PreLandingChain.StepUpdate();
            nextFrame = WaitEnded;
        }
        nextFrame = WaitRunning;
    }

    /// <summary>The replay's panel once it is drawn; the action runs with it.</summary>
    private static void WhenReplayDrawn(Action<HistoryReplayPanel> then)
    {
        float deadline = Time.realtimeSinceStartup + 120f;
        void Wait()
        {
            if (WorldHistory.ReplayPanel is { } panel && panel.SkipScreenCenter != Vector2.zero) { then(panel); return; }
            if (PreLandingChain.Chain == PreLandingChain.Stage.Failed) throw new InvalidOperationException("pre-landing chain: " + PreLandingChain.Failure);
            if (WorldHistory.ReplayFailed) throw new InvalidOperationException("pre-landing chain: the replay failed");
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the replay panel never opened");
            nextFrame = Wait;
        }
        Wait();
    }

    /// <summary>Plays the replay up to this event one by one, so that the map marks what its own day changed.</summary>
    private static void ReplayTo(int index)
    {
        while (WorldHistory.ReplayPlaying && WorldHistory.ReplayCursor < index) WorldHistory.ReplayStep();
        if (WorldHistory.ReplayCursor != index) throw new InvalidOperationException($"pre-landing chain: the replay stands at event {WorldHistory.ReplayCursor}, not at {index}");
    }

    /// <summary>The next event whose own town appeared, fell or changed hands with it (-1: none).</summary>
    private static int NextReplayChange(TownChange wanted)
    {
        var changes = new Dictionary<int, TownChange>();
        var former = new Dictionary<int, TerritorySource>();
        TerritorySource[] before = WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(WorldHistory.ReplayCursor));
        for (int i = WorldHistory.ReplayCursor + 1; i < WorldHistory.ReplayEvents.Count; i++)
        {
            TerritorySource[] now = WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(i));
            if (!ReferenceEquals(now, before)) HistoryReplayMap.CollectChanges(before, now, changes, former);
            before = now;
            PlanetTile tile = WorldHistory.ReplayEvents[i].tile;
            if (Territory.LayerOf(tile) == Find.WorldGrid.Surface && changes.TryGetValue(tile.tileId, out TownChange change) && change == wanted) return i;
        }
        return -1;
    }

    // The replay's point: the map shows the town that came, went or was taken, and the view is on it.
    private static void PreLandingReplayChange(TownChange wanted, bool required)
    {
        DeclareTourStepGrace(300f, "the replay playing up to a town event and the view turning to it");
        RestoreTourZoom();
        WhenReplayDrawn(_ =>
        {
            int index = NextReplayChange(wanted);
            if (index < 0)
            {
                if (required) throw new InvalidOperationException($"pre-landing chain: no event of the replay has a town that {wanted}");
                Log.Message($"[LivingWorld:ui] prelanding: no later event has a town that {wanted}; the picture stays on event {WorldHistory.ReplayCursor}");
                return;
            }
            ReplayTo(index);
            ChronicleEntry e = WorldHistory.ReplayEvents[index];
            float deadline = Time.realtimeSinceStartup + 240f; // software rendering draws a frame every few seconds
            int frames = 0;
            void WaitTurned()
            {
                if (++frames < 4 || HistoryReplayMap.Turning)
                {
                    if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the view never reached the event");
                    nextFrame = WaitTurned;
                    return;
                }
                if (!HistoryReplayMap.Following) throw new InvalidOperationException("pre-landing chain: the view stopped following the replay although nobody moved it");
                if (HistoryReplayMap.ChangeAt(e.tile.tileId) != wanted)
                    throw new InvalidOperationException($"pre-landing chain: the map marks {HistoryReplayMap.ChangeAt(e.tile.tileId)} at the event's town, expected {wanted}");
                Vector2 at = GenWorldUI.WorldToUIPosition(Find.WorldGrid.Surface.GetTileCenter(e.tile.tileId));
                if (!new Rect(0f, 0f, UI.screenWidth, UI.screenHeight).Contains(at)) throw new InvalidOperationException($"pre-landing chain: the event's town is off the screen at {at}");
                Log.Message($"[LivingWorld:ui] prelanding: replay event {index} ({e.defName}, {wanted}) is on the map at {at}, {HistoryReplayMap.ChangeCount} towns changed with it");
            }
            nextFrame = WaitTurned;
        });
    }

    // Close up the game prints its town markers into a mesh of their own: it must show the recorded towns only.
    private static void PreLandingReplayZoomStep()
    {
        DeclareTourStepGrace(60f, "the camera going down to the event");
        WhenReplayDrawn(_ =>
        {
            WorldCameraDriver camera = Find.WorldCameraDriver;
            Traverse desired = Traverse.Create(camera).Field("desiredAltitude");
            tourPriorZoom = desired.GetValue<float>();
            camera.altitude = WorldCameraDriver.MinAltitude;
            desired.SetValue(WorldCameraDriver.MinAltitude);
            WaitFrames(20);
        });
    }

    // The layout at scale 1 with a tile selected: the panel leaves the tile's pane alone, and the player's pick ends the turning.
    private static void PreLandingReplayTileStep()
    {
        DeclareTourStepGrace(60f, "the tile's pane opening beside the replay");
        Prefs.UIScale = 1f;
        WhenReplayDrawn(panel =>
        {
            tourPickedTile = Find.WorldInterface.SelectedTile;
            PlanetTile other = Find.WorldObjects.Settlements.Select(s => s.Tile).First(t => t != tourPickedTile && Territory.LayerOf(t) == Find.WorldGrid.Surface);
            Find.WorldInterface.SelectedTile = other;
            WaitFrames(10, () =>
            {
                Rect pane = Find.WorldInterface.inspectPane.windowRect;
                if (!Find.WindowStack.IsOpen<WorldInspectPane>()) throw new InvalidOperationException("pre-landing chain: the selected tile has no pane");
                if (panel.windowRect.Overlaps(pane)) throw new InvalidOperationException($"pre-landing chain: the replay panel {panel.windowRect} covers the tile's pane {pane}");
                foreach (Window tab in Find.WindowStack.Windows)
                    if (tab != panel && tab is ImmediateWindow && tab.windowRect.height > 200f && tab.windowRect.Overlaps(panel.windowRect))
                        throw new InvalidOperationException($"pre-landing chain: the tile's open tab {tab.windowRect} covers the replay panel {panel.windowRect}");
                if (HistoryReplayMap.Following) throw new InvalidOperationException("pre-landing chain: the view still follows the replay after a tile was picked");
                Log.Message($"[LivingWorld:ui] prelanding: the replay panel {panel.windowRect} and the tile's pane {pane} do not overlap (UI scale {Prefs.UIScale})");
            });
        });
    }

    // The longest text the replay still has to show, at the larger UI scale: nothing of it is cut.
    private static void PreLandingReplayTextStep()
    {
        DeclareTourStepGrace(120f, "the replay playing up to its longest text");
        Find.WorldInterface.SelectedTile = tourPickedTile;
        Prefs.UIScale = 1.25f;
        WhenReplayDrawn(panel =>
        {
            List<ChronicleEntry> events = WorldHistory.ReplayEvents;
            int perStep = WorldHistory.ReplayEventsPerStep(events.Count), longest = -1;
            for (int from = 1; from < events.Count; from += perStep)
            {
                int named = WorldHistory.ReplayHeadline(events, from, Math.Min(from + perStep, events.Count) - 1);
                if (named > WorldHistory.ReplayCursor && (longest < 0 || events[named].text.Length > events[longest].text.Length)) longest = named;
            }
            if (longest < 0) { Log.Message("[LivingWorld:ui] prelanding: the replay has no later text to show"); return; }
            ReplayTo(longest);
            WaitFrames(4, () =>
            {
                if (panel.TextNeeds > panel.TextHas) throw new InvalidOperationException($"pre-landing chain: event {longest}'s text needs {panel.TextNeeds:F0} and has {panel.TextHas:F0}");
                Log.Message($"[LivingWorld:ui] prelanding: the longest text ({events[longest].text.Length} characters) needs {panel.TextNeeds:F0} of {panel.TextHas:F0}");
            });
        });
    }

    // Next over a failed history: the dialog's text and its two ways on (the picture only; the headless plan proves the gate).
    private static void PreLandingFailedStep()
    {
        Find.WindowStack.Add(new Dialog_HistoryFailed(PreLandingChain.SitePage, LivingWorldComponent.Instance));
        WaitFrames(4);
    }

    private static void WaitFrames(int frames, Action then = null)
    {
        void Wait()
        {
            if (frames-- > 0) nextFrame = Wait;
            else then?.Invoke();
        }
        Wait();
    }

    private static void RestoreTourZoom()
    {
        if (tourPriorZoom <= 0f) return;
        Find.WorldCameraDriver.altitude = tourPriorZoom;
        Traverse.Create(Find.WorldCameraDriver).Field("desiredAltitude").SetValue(tourPriorZoom);
        tourPriorZoom = -1f;
    }

    private static void PreLandingReplayStep()
    {
        DeclareTourStepGrace(300f, "the replay panel opening and the Skip click landing");
        float deadline = Time.realtimeSinceStartup + 120f;
        HistoryReplayPanel panel = null;
        void WaitPanel()
        {
            if (WorldHistory.ReplayPanel is { } replayPanel && replayPanel.SkipScreenCenter != Vector2.zero)
            {
                panel = replayPanel;
                Log.Message($"[LivingWorld:ui] prelanding: the replay is on the world map ({WorldHistory.ReplayEvents.Count} events, UI scale {Prefs.UIScale})");
                LogDiagnostics("replay", replayPanel, replayPanel.SkipScreenCenter);
                QueueClick(replayPanel.SkipScreenCenter);
                nextFrame = WaitHit;
                return;
            }
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the replay panel never opened");
            nextFrame = WaitPanel;
        }
        void WaitHit()
        {
            if (panel.SkipHit) { nextFrame = WaitStopped; return; }
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the replay's Skip click never reached the button");
            nextFrame = WaitHit;
        }
        void WaitStopped()
        {
            if (!WorldHistory.ReplayPlaying)
            {
                Log.Message("[LivingWorld:ui] prelanding: the replay's Skip ended it from a real click");
                return;
            }
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the replay never stopped");
            nextFrame = WaitStopped;
        }
        nextFrame = WaitPanel;
    }

    private static void PreLandingLandStep()
    {
        DeclareTourStepGrace(600f, "the landing pages running through to the map");
        if (Find.WindowStack.WindowOfType<Dialog_HistoryFailed>() is { } failed) Find.WindowStack.TryRemove(failed, doCloseSound: false); // the step before showed it
        try
        {
            float deadline = Time.realtimeSinceStartup + 600f;
            void WaitDone()
            {
                var stage = PreLandingChain.Chain;
                if (stage == PreLandingChain.Stage.HistoryDone)
                {
                    PreLandingChain.LandIfReady(); // the chain keeps a valid tile pick (SelectRandomSite's own result)
                    nextFrame = WaitLanded;
                    return;
                }
                if (stage is PreLandingChain.Stage.Landing or PreLandingChain.Stage.Landed) { nextFrame = WaitLanded; return; }
                if (stage == PreLandingChain.Stage.Failed) throw new InvalidOperationException("pre-landing chain: " + PreLandingChain.Failure);
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the history never finished");
                PreLandingChain.StepUpdate();
                nextFrame = WaitDone;
            }
            void WaitLanded()
            {
                if (PreLandingChain.Chain == PreLandingChain.Stage.Landed)
                {
                    Log.Message("[LivingWorld:ui] prelanding: landed through the chain - the tour ends here");
                    if (steps.Count > 0 && steps[0].name == "prelanding-chain")
                    {
                        // Ready the landing shot; the game's own capture pacing ends the step, else hold past the external window.
                        MarkReady();
                        if (!SelfShotMode)
                        {
                            float shotUntil = Time.realtimeSinceStartup + StepSeconds;
                            void WaitShot() { if (Time.realtimeSinceStartup >= shotUntil) FinishTour(); else nextFrame = WaitShot; }
                            nextFrame = WaitShot;
                        }
                    }
                    return;
                }
                if (PreLandingChain.Chain == PreLandingChain.Stage.Failed) throw new InvalidOperationException("pre-landing chain: " + PreLandingChain.Failure);
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("pre-landing chain: the landing never completed");
                PreLandingChain.StepUpdate();
                nextFrame = WaitLanded;
            }
            nextFrame = WaitDone;
        }
        finally
        {
            WorldHistory.TestPause = false;
            WorldHistory.TestReplayAfterSkip = false;
            HistoryReplayPanel.TestHold = false;
            if (tourHistoryYears >= 0) LivingWorldMod.Stored.historyYears = tourHistoryYears;
            if (tourPriorScale > 0f) Prefs.UIScale = tourPriorScale;
        }
    }

    /// <summary>Drives the chain every frame until <paramref name="stop"/> accepts the stage (then the runner takes
    /// over: repaint wait, screenshot, next step). A failed chain or a timeout fails the tour loudly.</summary>
    private static void PollChain(Func<PreLandingChain.Stage, bool> stop, string what, float timeoutS = 600f)
    {
        float started = Time.realtimeSinceStartup;
        void Loop()
        {
            if (stop(PreLandingChain.Chain)) return;
            if (PreLandingChain.Chain == PreLandingChain.Stage.Failed)
                throw new InvalidOperationException("pre-landing chain: " + PreLandingChain.Failure);
            if (Time.realtimeSinceStartup - started > timeoutS)
                throw new TimeoutException($"pre-landing chain: {what} did not happen in time");
            PreLandingChain.StepUpdate();
            nextFrame = Loop;
        }
        nextFrame = Loop;
    }

    // A queued real mouse click in screen space (press, then release on the next dispatch); the panels' Skip
    // centres are captured in physical pixels while drawing. The host consumes events queued inside its dispatch.
    internal static (Vector2 Position, bool Press)? pendingClick;

    private static void QueueClick(Vector2 screenPoint) => pendingClick = (screenPoint, true);

    /// <summary>The site page's Next button centre in the host's click space: the bottom strip as
    /// Page_SelectStartingSite.DoCustomBottomButtons draws it (four buttons, one or two rows by screen width).</summary>
    private static Vector2 SitePageNextScreenCenter()
    {
        Vector2 but = (Vector2)AccessTools.Field(typeof(Page), "BottomButSize").GetValue(null);
        int rows = UI.screenWidth < 540f + 4f * (but.x + 10f) ? 2 : 1;
        int perRow = (int)System.Math.Ceiling(4f / rows);
        float stripW = but.x * perRow + 10f * (perRow + 1f);
        float stripH = rows * but.y + 10f * (rows + 1f);
        float x = (UI.screenWidth - stripW) / 2f + 10f + (3 % perRow) * (but.x + 10f);
        float y = UI.screenHeight - stripH - 4f + 10f + (3 / perRow) * (but.y + 10f);
        return HistoryLapsePanel.ToSkipScreen(new Vector2(x + but.x / 2f, y + but.y / 2f));
    }

    private static void LogDiagnostics(string what, Window panel, Vector2 skipScreen) =>
        Log.Message($"[LivingWorld:ui] prelanding: {what} click diagnostics - screen {Screen.width}x{Screen.height}, UI {UI.screenWidth}x{UI.screenHeight}, scale {Prefs.UIScale}, windowRect {panel.windowRect}, skipScreen {skipScreen}");

    private static void CloseTourWindows()
    {
        List<Window> windows = Traverse.Create(Find.WindowStack).Field("windows").GetValue<List<Window>>();
        if (windows == null) return;
        foreach (Window w in windows.ToArray())
        {
            Find.WindowStack.TryRemove(w, doCloseSound: false);
        }
    }
}

/// <summary>Delivers the queued tour click inside the host's input dispatch: events queued outside it are not
/// consumed (the towns steps hook the same method for the same reason).</summary>
[HarmonyPatch("RimWorldWaylith.Imgui.ImguiDispatch", "DispatchInput", MethodType.Normal)]
internal static class LandingHistoryTourInput
{
    [HarmonyPrefix]
    private static void SendInput()
    {
        if (UiTour.pendingClick is not { } click) return;
        UnityEngine.InputSystem.InputSystem.QueueMouseButton(0, click.Press, click.Position);
        UiTour.pendingClick = click.Press ? (click.Position, false) : null;
    }
}