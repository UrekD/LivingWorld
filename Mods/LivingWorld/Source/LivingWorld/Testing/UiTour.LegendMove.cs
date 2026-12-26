using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.MovementChecks;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    // The movable/resizable legend steps: real drags move the panel, the world never sees the event, and the placement survives a settings
    // round-trip.
    static partial void AddLegendMoveSteps(List<(string, Action)> steps);

    static partial void AddLegendMoveSteps(List<(string, Action)> steps)
    {
        AddTraceStep("legend-move-default", LegendMoveDefault);
        AddTraceStep("legend-move-drag", LegendMoveDrag);
        AddTraceStep("legend-move-resize", LegendMoveResize);
        AddTraceStep("legend-move-clamp", LegendMoveClamp);
        AddTraceStep("legend-move-reset", LegendMoveReset);
        AddTraceStep("legend-move-style", LegendMoveStyle);
        AddTraceStep("legend-move-boxclick", LegendMoveBoxClick);
        AddTraceStep("legend-move-save", LegendMoveSave);
        AddTraceStep("legend-move-stationary", LegendMoveStationary);
        AddTraceStep("legend-move-buttons", LegendMoveButtons);
        AddTraceStep("legend-move-window", LegendMoveWindow);
    }

    // Injected gestures queue the physical press/release like the host's input pass: the capture tracks the physical
    // button (a lost MouseUp must end the gesture), and the player releases before the host's MouseUp pass.
    private static void QueueMousePress(Vector2 guiPoint) =>
        UnityEngine.InputSystem.InputSystem.QueueMouseButton(0, true, GUIUtility.GUIToScreenPoint(guiPoint));

    private static void QueueMouseRelease(Vector2 guiPoint) =>
        UnityEngine.InputSystem.InputSystem.QueueMouseButton(0, false, GUIUtility.GUIToScreenPoint(guiPoint));

    // Counts WriteSettings calls: a finished gesture saves the placement at once (RimWorld otherwise writes mod settings only when the
    // settings dialog closes).
    private static int legendWrites;

    private static void CountLegendWrites() => legendWrites++;

    private static Harmony HookLegendWrites()
    {
        var hooks = new Harmony("urekd.livingworld.tour.legendwrites");
        hooks.Patch(AccessTools.Method(typeof(LivingWorldMod), "WriteSettings"),
            postfix: new HarmonyMethod(typeof(UiTour), nameof(CountLegendWrites)));
        return hooks;
    }

    private static MovementLegend MovementLegend() => WorldDrawLayer_LWMovement.ForCurrentWorld()?.Snapshot?.Legend;

    private static string lastBlocked;

    /// <summary>True when the world view is settled enough for the legend's input gate, naming what still blocks.</summary>
    private static bool LegendReady(System.Action step)
    {
        // Nudge the world view up first: the gate below asks whether it came up (TryShowWorld is idempotent).
        if (Current.ProgramState == ProgramState.Playing && Find.WorldGrid != null && AutoTest.BridgeFiredForTour)
        {
            CameraJumper.TryShowWorld();
            if (PlanetLayer.Selected == null) PlanetLayer.Selected = Find.WorldGrid.Surface;
        }
        string blocked =
            Current.ProgramState != ProgramState.Playing ? "state"
            : Find.WorldGrid == null ? "grid"
            : !AutoTest.BridgeFiredForTour ? "bridge"
            : !WorldRendererUtility.WorldSelected ? "worldSelected"
            : LongEventHandler.AnyEventNowOrWaiting ? "longEvent"
            : Find.WorldCamera == null ? "cameraNull"
            : !Find.WorldCamera.gameObject.activeInHierarchy ? "cameraInactive"
            : null;
        if (blocked == null) return true;
        if (blocked != lastBlocked)
        {
            lastBlocked = blocked;
            Log.Warning($"[LivingWorld:legend] step waits for {blocked} (state={Current.ProgramState} bridge={AutoTest.BridgeFiredForTour} " +
                        $"selected={WorldRendererUtility.WorldSelected} longEvent={LongEventHandler.AnyEventNowOrWaiting} " +
                        $"camera={(Find.WorldCamera == null ? "null" : Find.WorldCamera.gameObject.activeInHierarchy.ToString())})");
        }
        nextFrame = step;
        return false;
    }

    /// <summary>LegendReady plus a stability streak: the gate must hold on consecutive frames so a transient event cannot reset an
    /// in-flight gesture.</summary>
    private static int legendReadyStreak;

    private static bool LegendStable(Action step)
    {
        if (!LegendReady(step)) { legendReadyStreak = 0; return false; }
        if (++legendReadyStreak < 3) { nextFrame = step; return false; }
        legendReadyStreak = 0;
        return true;
    }

    private static void LegendScene(WorldOverlayMode mode)
    {
        Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
        Find.WorldSelector.ClearSelection();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        // TryShowWorld schedules a camera transition that would reset the legend's gate mid-drag; only call it when the view is down.
        if (!WorldRendererUtility.WorldSelected) CameraJumper.TryShowWorld();
        if (PlanetLayer.Selected == null) PlanetLayer.Selected = Find.WorldGrid.Surface;
        WorldOverlay.SetMode(mode, null);
    }

    /// <summary>Drives one world-GUI repaint so the legend paints its panel (the input path reads last painted rects).</summary>
    private static void LegendRepaint() =>
        InputAt(new Vector2(UI.screenWidth / 2f, UI.screenHeight / 2f), EventType.Repaint, used: false);

    /// <summary>Samples the movement snapshot now (the step cannot wait for the layer's per-frame Render) so the legend composes and
    /// paints.</summary>
    private static void LegendSample()
    {
        var snapshot = WorldDrawLayer_LWMovement.ForCurrentWorld()?.Snapshot;
        if (snapshot == null) return;
        var gate = snapshot.ReadGate(PlanetLayer.Selected, WorldDrawLayer_LWMovement.ViewActive);
        snapshot.Refresh(gate, Time.realtimeSinceStartupAsDouble);
    }

    private static bool OnScreen(Rect r) =>
        r.x >= 0f && r.y >= 0f && r.xMax <= UI.screenWidth && r.yMax <= UI.screenHeight;

    /// <summary>Every gate the legend's draw path passes through, for a failure message.</summary>
    private static string LegendGateDump()
    {
        var snapshot = WorldDrawLayer_LWMovement.ForCurrentWorld()?.Snapshot;
        var mode = WorldOverlay.Mode;
        return $"mode={mode} viewActive={WorldDrawLayer_LWMovement.ViewActive} visible={OverlayLegend.Visible(mode)} " +
               $"shown={OverlayLegend.Shown(mode)} selected={PlanetLayer.Selected?.Def.defName}/{PlanetLayer.Selected?.Visible} " +
               $"snap={(snapshot != null)} entries={snapshot?.Entries.Count}";
    }

    private static void LegendProbe(string when)
    {
        var legend = MovementLegend();
        Log.Message($"[LivingWorld:legend] probe {when}: viewActive={WorldDrawLayer_LWMovement.ViewActive} " +
                    $"longEvent={LongEventHandler.AnyEventNowOrWaiting} gesture={(legend != null && legend.GestureActive)} " +
                    $"dx={LivingWorldMod.Stored.legendDX} panel={(legend != null ? legend.Panel.position.ToString() : "null")}");
    }

    /// <summary>Drives one world-GUI event and reports whether the postfix chain consumed it, without the low-priority
    /// follow-up.</summary>
    private static bool LegendEventUsed(Vector2 point, EventType type, int button = 0)
    {
        var backend = UnityStubs.Gui.GuiBackend.Current;
        var mouse = AccessTools.Field(backend.GetType(), "physMouse");
        var previousMouse = mouse.GetValue(backend);
        var screenPoint = GUIUtility.GUIToScreenPoint(point);
        var old = Event.current;
        try
        {
            mouse.SetValue(backend, Activator.CreateInstance(mouse.FieldType, screenPoint.x, screenPoint.y));
            Event.current = new Event { type = type, rawType = type, mousePosition = point, button = button, clickCount = 1 };
            Find.WorldInterface.WorldInterfaceOnGUI();
            return Event.current.type == EventType.Used;
        }
        finally
        {
            Event.current = old;
            mouse.SetValue(backend, previousMouse);
        }
    }

    /// <summary>Drives an event the click-through way: the legend postfix must ignore it and the world's low-priority input handles it;
    /// returns the world's verdict.</summary>
    private static bool LegendClickThrough(Vector2 point, EventType type)
    {
        var backend = UnityStubs.Gui.GuiBackend.Current;
        var mouse = AccessTools.Field(backend.GetType(), "physMouse");
        var previousMouse = mouse.GetValue(backend);
        var screenPoint = GUIUtility.GUIToScreenPoint(point);
        var old = Event.current;
        try
        {
            mouse.SetValue(backend, Activator.CreateInstance(mouse.FieldType, screenPoint.x, screenPoint.y));
            Event.current = new Event { type = type, rawType = type, mousePosition = point, button = 0, clickCount = 1 };
            Find.WorldInterface.WorldInterfaceOnGUI();
            Require(Event.current.type != EventType.Used,
                $"the legend consumed a {type} that belongs to the world view (N14: click-through)");
            Find.WorldInterface.HandleLowPriorityInput();
            Find.WorldCameraDriver.WorldCameraDriverOnGUI();
            return Event.current.type == EventType.Used;
        }
        finally
        {
            Event.current = old;
            mouse.SetValue(backend, previousMouse);
        }
    }

    // The production geometry constants the steps mirror for their expectations (OverlayLegend.cs).
    private const float RowLine = 23f, PanelPad = 16f, GripSize = 14f, LegendMinW = 170f;
    private static float LegendRight() => Alert.Width + 12f;
    private static float LegendMinH() => ((Prefs.DevMode ? 3 : 2) + 2) * RowLine + PanelPad;
    private static float LegendMaxW() => Mathf.Max(LegendMinW, UI.screenWidth - LegendRight() - 24f);

    private static void LegendMoveDefault()
    {
        if (!LegendStable(LegendMoveDefault)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        LegendScene(WorldOverlayMode.Movement);
        LegendSample();
        LegendRepaint();
        var legend = MovementLegend();
        Require(legend != null && legend.Panel.width > 0f, $"the movement legend did not paint ({LegendGateDump()})");
        Require(legend.PaintedFrame == Time.frameCount, $"the movement legend did not repaint this frame ({LegendGateDump()})");
        Require(OnScreen(legend.Panel), $"default panel off-screen: {legend.Panel}");
        Require(!settings.LegendMoved, "the default step found a moved placement");
        Require(legend.RowFits.Count > 0, $"the default legend painted no item rows ({LegendGateDump()})");
        var cut = legend.RowFits.Where(f => f.Height > f.Room + 0.5f).ToList();
        Require(cut.Count == 0, "a movement legend row is clipped (text taller than its row): " +
            string.Join(" | ", cut.Select(f => $"\"{f.Text}\" {f.Height:F0} > {f.Room:F0}")));
        var font = Text.Font;
        try
        {
            Text.Font = GameFont.Tiny;
            var wide = legend.RowFits.SelectMany(f => f.Text.StripTags().Split(' ')
                    .Where(w => w.Length > 0 && Text.CalcSize(w).x > f.Width + 0.5f)).ToList();
            Require(wide.Count == 0, "a movement legend row's text is wider than its row: " + string.Join(" | ", wide));
        }
        finally { Text.Font = font; }
        Log.Message($"[LivingWorld:legend] rows-fit: {legend.RowFits.Count} rows, " +
            $"tightest slack {legend.RowFits.Min(f => f.Room - f.Height):F0}px, no word wider than its row");
        Log.Message($"[LivingWorld:legend] default: panel={legend.Panel} box={OverlayLegend.BoxRect()} " +
                    $"screen={UI.screenWidth}x{UI.screenHeight} entries={WorldDrawLayer_LWMovement.ForCurrentWorld().Snapshot.Entries.Count}");
    }

    private static void LegendMoveDrag()
    {
        if (!LegendStable(LegendMoveDrag)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        settings.ResetLegendPlacement();
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        LegendScene(WorldOverlayMode.Movement);
        LegendSample();
        LegendRepaint();
        LegendProbe("repaint");
        var legend = MovementLegend();
        Require(legend != null && legend.Panel.width > 0f, $"the movement legend did not paint ({LegendGateDump()})");
        Require(legend.PaintedFrame == Time.frameCount, $"the legend did not repaint before the drag ({LegendGateDump()})");
        Rect panel = legend.Panel;
        Require(OnScreen(panel), $"panel starts off-screen: {panel}");
        var selector = Find.WorldSelector;
        var driver = Find.WorldCameraDriver;
        object selected = selector.SingleSelectedObject;
        Quaternion rotation = driver.sphereRotation;
        float altitude = driver.altitude;
        int windows = Find.WindowStack.Count;
        Vector2 delta = new(-150f, 90f);
        Vector2 handle = new(panel.x + panel.width * 0.5f, panel.y + 8f); // the title row: the drag handle
        var writes = HookLegendWrites();
        int saves = legendWrites;
        try
        {
            QueueMousePress(handle);
            try
            {
                InputAt(handle);                             // MouseDown on the handle
                LegendProbe("down");
                Require(legend.GestureActive, $"MouseDown on the handle did not begin a gesture (gate={LegendGateDump()})");
                InputAt(handle + delta);                     // MouseDrag
                LegendProbe("drag");
                // A repaint during the held press must not be consumed (Repaint carries button == 0).
                InputAt(handle + delta, EventType.Repaint, used: false);
                Require(legend.PaintedFrame == Time.frameCount,
                    $"the legend stopped painting during the held press (N1) ({LegendGateDump()})");
                Require(legend.GestureActive, "the held press ended the gesture before the release (N1)");
                // Keyboard events are never part of a pointer capture (the host leaves KeyDown/KeyUp at button zero); they must pass
                // through and the gesture survive.
                InputAt(handle + delta, EventType.KeyDown, used: false);
                InputAt(handle + delta, EventType.KeyUp, used: false);
                Require(legend.GestureActive, "a keyboard event ended the gesture (A3)");
                // Release physically like a player: the physical release is queued before the host delivers MouseUp.
                QueueMouseRelease(handle + delta);
                InputAt(handle + delta, EventType.MouseUp);  // MouseUp
            }
            finally { QueueMouseRelease(handle + delta); }
            LegendProbe("up");
            Require(!legend.GestureActive, "the gesture did not end on the release");
            Require(legendWrites > saves,
                $"the finished drag did not save the placement at once (N5: WriteSettings on gesture end)");
            // Lost release (MouseUp never arrives, e.g. alt-tab): the capture must end on the next event; a Repaint neither follows the
            // cursor nor is consumed.
            QueueMousePress(handle);
            LegendEventUsed(handle, EventType.MouseDown);
            LegendEventUsed(handle + delta, EventType.MouseDrag);
            QueueMouseRelease(handle + delta); // released with no MouseUp injected
            // BeginFrame clears the "released this frame" flag only when no MouseUp pass ran; the lost-release cleanup must wait for it.
            UnityEngine.InputSystem.InputSystem.BeginFrame();
            LegendRepaint();
            Require(!legend.GestureActive, "a lost release left the gesture running (N1)");
            LegendEventUsed(handle + delta + new Vector2(200f, 100f), EventType.MouseDrag);
            LegendEventUsed(handle + delta + new Vector2(200f, 100f), EventType.MouseUp);
            selector.ClearSelection();
            if (selected is WorldObject selectedObject) selector.Select(selectedObject, playSound: false);
            Require(!selector.dragBox.active, "the world view received the drag (drag box opened)");
            Require(selector.SingleSelectedObject == selected && driver.sphereRotation == rotation
                && driver.altitude == altitude && Find.WindowStack.Count == windows, "the world view received the drag");
            LegendRepaint();
            Require(legend.PaintedFrame == Time.frameCount, $"the panel did not repaint with the offset (dx={settings.legendDX} dy={settings.legendDY})");
            Vector2 expected = panel.position + delta;
            expected.x = Mathf.Clamp(expected.x, 0f, UI.screenWidth - panel.width);
            expected.y = Mathf.Clamp(expected.y, 0f, UI.screenHeight - panel.height);
            Require((legend.Panel.position - expected).magnitude < 0.01f,
                $"the legend did not move: {legend.Panel.position} expected {expected} (dx={settings.legendDX} dy={settings.legendDY})");
            Require(settings.legendDX == delta.x && settings.legendDY == delta.y,
                $"the drag was not remembered: {settings.legendDX},{settings.legendDY}");
            Log.Message($"[LivingWorld:legend] drag: {panel.position} -> {legend.Panel.position} (delta {delta}), world untouched");
            LegendBoxDrag(settings);
        }
        finally { writes.UnpatchAll(writes.Id); }
    }

    /// <summary>The swatch box (war fronts mode) drags by its title row the same way, and the world never sees it.</summary>
    private static void LegendBoxDrag(LivingWorldSettings settings)
    {
        WorldOverlay.SetMode(WorldOverlayMode.WarFronts, null);
        LegendRepaint();
        Rect box = OverlayLegend.DrawnRect();
        Require(OnScreen(box), $"the swatch box starts off-screen: {box}");
        var selector = Find.WorldSelector;
        var driver = Find.WorldCameraDriver;
        object selected = selector.SingleSelectedObject;
        Quaternion rotation = driver.sphereRotation;
        float altitude = driver.altitude;
        int windows = Find.WindowStack.Count;
        Vector2 delta = new(-80f, 60f);
        Vector2 handle = new(box.x + box.width * 0.5f, box.y + 8f);
        int saves = legendWrites; // the caller's WriteSettings hook is live
        QueueMousePress(handle);
        try
        {
            InputAt(handle);
            InputAt(handle + delta);
            QueueMouseRelease(handle + delta); // physical release before the host delivers MouseUp
            InputAt(handle + delta, EventType.MouseUp);
        }
        finally { QueueMouseRelease(handle + delta); }
        Require(legendWrites > saves, "the box drag did not save the placement at once (N5: WriteSettings on gesture end)");
        Require(!selector.dragBox.active && selector.SingleSelectedObject == selected
            && driver.sphereRotation == rotation && driver.altitude == altitude && Find.WindowStack.Count == windows,
            "the world view received the box drag");
        LegendRepaint();
        Vector2 expected = box.position + delta;
        expected.x = Mathf.Clamp(expected.x, 0f, UI.screenWidth - box.width);
        expected.y = Mathf.Clamp(expected.y, 0f, UI.screenHeight - box.height);
        Require((OverlayLegend.DrawnRect().position - expected).magnitude < 0.01f,
            $"the swatch box did not move: {OverlayLegend.DrawnRect().position} expected {expected}");
        Require(settings.boxDX == delta.x && settings.boxDY == delta.y,
            $"the box drag was not remembered: {settings.boxDX},{settings.boxDY}");
        Log.Message($"[LivingWorld:legend] box drag: {box.position} -> {OverlayLegend.DrawnRect().position} (delta {delta}), world untouched");
    }

    private static (float, float, int, int, float, float) LegendPlacementOf(LivingWorldSettings s) =>
        (s.legendDX, s.legendDY, s.legendW, s.legendH, s.boxDX, s.boxDY);

    private static void LegendRestore(LivingWorldSettings s, (float, float, int, int, float, float) p)
    {
        (s.legendDX, s.legendDY, s.legendW, s.legendH, s.boxDX, s.boxDY) = p;
    }


    private static void LegendMoveResize()
    {
        if (!LegendStable(LegendMoveResize)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        settings.ResetLegendPlacement();
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        LegendScene(WorldOverlayMode.Movement);
        LegendSample();
        LegendRepaint();
        var legend = MovementLegend();
        Require(legend != null && legend.Panel.width > 0f, $"the movement legend did not paint ({LegendGateDump()})");
        Vector2 auto = legend.Panel.size;
        Require(auto.x <= LegendMaxW() + 1f && auto.y >= LegendMinH() - 1f, $"auto size outside the bounds: {auto}");
        Vector2 grip = legend.ResizeGrip.center;
        Rect panelStart = legend.Panel;
        QueueMousePress(grip);
        try
        {
            InputAt(grip);
            Require(legend.GestureActive, $"the grip press did not begin a resize (gate={LegendGateDump()})");
            InputAt(grip + new Vector2(80f, 60f));
            QueueMouseRelease(grip + new Vector2(80f, 60f)); // physical release before MouseUp
            InputAt(grip + new Vector2(80f, 60f), EventType.MouseUp);
        }
        finally { QueueMouseRelease(grip + new Vector2(80f, 60f)); }
        LegendRepaint();
        float wantW = Mathf.Clamp(auto.x + 80f, LegendMinW, LegendMaxW());
        float wantH = Mathf.Clamp(auto.y + 60f, LegendMinH(), UI.screenHeight);
        Require(Mathf.Abs(legend.Panel.width - wantW) < 1f && Mathf.Abs(legend.Panel.height - wantH) < 1f,
            $"resize grow: {legend.Panel.size} expected ~({wantW}, {wantH}) from {auto}");
        Require(settings.legendW == Mathf.RoundToInt(wantW) && settings.legendH == Mathf.RoundToInt(wantH),
            $"the resize was not remembered: {settings.legendW}x{settings.legendH}");
        // The panel grows toward the cursor: the dragged edge follows the grip, the opposite edge stays anchored.
        Require(Mathf.Abs((legend.ResizeGrip.center.x - grip.x) - 80f) < 2f,
            $"the resize grip did not follow the cursor (N7): x {grip.x} -> {legend.ResizeGrip.center.x}, expected +80");
        Require(Mathf.Abs(legend.Panel.x - panelStart.x) < 2f,
            $"resize moved the anchored edge instead of the dragged corner (N7): x {panelStart.x} -> {legend.Panel.x}");
        Log.Message($"[LivingWorld:legend] resize grow: {auto} -> {legend.Panel.size}, the grip followed the cursor");
        grip = legend.ResizeGrip.center;
        QueueMousePress(grip);
        try
        {
            InputAt(grip);
            Require(legend.GestureActive, $"the grip press did not begin a resize (gate={LegendGateDump()})");
            InputAt(grip + new Vector2(-2000f, -2000f));
            QueueMouseRelease(grip + new Vector2(-2000f, -2000f)); // physical release before MouseUp
            InputAt(grip + new Vector2(-2000f, -2000f), EventType.MouseUp);
        }
        finally { QueueMouseRelease(grip + new Vector2(-2000f, -2000f)); }
        LegendRepaint();
        Require(Mathf.Abs(legend.Panel.width - LegendMinW) < 1f && settings.legendH == Mathf.CeilToInt(LegendMinH()),
            $"resize shrink did not clamp: {legend.Panel.size} saved {settings.legendH}");
        Require(legend.Panel.height >= LegendMinH() - 1f, $"the panel shrank below the minimum: {legend.Panel.height}");
        var minCut = legend.RowFits.Where(f => f.Height > f.Room + 0.5f).ToList();
        Require(legend.RowFits.Count > 0 && minCut.Count == 0,
            "a wrapped row is clipped at the minimum size: " +
            string.Join(" | ", minCut.Select(f => $"\"{f.Text}\" {f.Height:F0} > {f.Room:F0}")));
        InputAt(legend.Panel.center, EventType.ScrollWheel, 5);
        Require(legend.Offset >= 0 && legend.Offset <= legend.Limit, $"scroll left the range: {legend.Offset}/{legend.Limit}");
        Log.Message($"[LivingWorld:legend] resize shrink: clamped at {legend.Panel.size}, limit={legend.Limit} offset={legend.Offset} rows={legend.VisibleRows.Count}");
    }


    private static void LegendMoveClamp()
    {
        if (!LegendStable(LegendMoveClamp)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        var screen = (UI.screenWidth, UI.screenHeight);
        settings.ResetLegendPlacement();
        HoldTraceFixture(() =>
        {
            UI.screenWidth = screen.Item1;
            UI.screenHeight = screen.Item2;
            WorldOverlay.ApplyMode(settings, original, null, true);
            LegendRestore(settings, placement);
        });
        LegendScene(WorldOverlayMode.Movement);
        LegendSample();
        LegendRepaint();
        var legend = MovementLegend();
        Require(legend != null && legend.Panel.width > 0f, $"the movement legend did not paint ({LegendGateDump()})");
        // A drag far past the left edge: the drawn panel clamps to the screen, the saved offset keeps the intent.
        Rect panel = legend.Panel;
        Vector2 handle = new(panel.x + panel.width * 0.5f, panel.y + 8f);
        QueueMousePress(handle);
        try
        {
            InputAt(handle);
            InputAt(handle + new Vector2(-2000f, 120f));
            QueueMouseRelease(handle + new Vector2(-2000f, 120f)); // physical release before MouseUp
            InputAt(handle + new Vector2(-2000f, 120f), EventType.MouseUp);
        }
        finally { QueueMouseRelease(handle + new Vector2(-2000f, 120f)); }
        LegendRepaint();
        Require(settings.legendDX == -2000f, $"the past-edge offset was not saved: {settings.legendDX}");
        Require(OnScreen(legend.Panel), $"the panel left the screen: {legend.Panel}");
        UI.screenWidth = 640;
        UI.screenHeight = 480;
        LegendRepaint();
        Require(OnScreen(legend.Panel), $"off-screen after the shrink: {legend.Panel} at 640x480");
        Log.Message($"[LivingWorld:legend] clamp 640x480: {legend.Panel}");
        // With the placement reset, the panel rides the default anchor again.
        settings.ResetLegendPlacement();
        LegendRepaint();
        handle = new Vector2(legend.Panel.x + legend.Panel.width * 0.5f, legend.Panel.y + 8f);
        QueueMousePress(handle);
        try
        {
            InputAt(handle);
            InputAt(handle + new Vector2(-150f, 90f));
            QueueMouseRelease(handle + new Vector2(-150f, 90f)); // physical release before MouseUp
            InputAt(handle + new Vector2(-150f, 90f), EventType.MouseUp);
        }
        finally { QueueMouseRelease(handle + new Vector2(-150f, 90f)); }
        UI.screenWidth = 2560;
        UI.screenHeight = 1080;
        LegendRepaint();
        var bar = Find.ColonistBar;
        float top = OverlayLegend.TopFor(Prefs.DevMode, bar?.DrawLocs, bar?.Size ?? Vector2.zero, bar?.Scale ?? 1f);
        float autoW = legend.DefaultWidth(LegendRight());
        Vector2 expected = new(UI.screenWidth - autoW - LegendRight() - 150f, top + 90f);
        Require(OnScreen(legend.Panel) && (legend.Panel.position - expected).magnitude < 1.5f,
            $"at 2560x1080: {legend.Panel.position} expected ~{expected}");
        Log.Message($"[LivingWorld:legend] clamp 2560x1080: {legend.Panel} expected {expected} (the offset rides the anchor)");
    }


    private static void LegendMoveReset()
    {
        if (!LegendStable(LegendMoveReset)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        string dir = Path.Combine(Path.GetTempPath(), "lw-legend-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            settings.ResetLegendPlacement();
            // Scribe skips values equal to their default: seed every key non-default so all are really written, then strip them.
            settings.legendDX = -77f;
            settings.legendDY = 33f;
            settings.legendW = 410;
            settings.legendH = 320;
            settings.boxDX = 7f;
            settings.boxDY = 9f;
            string oldFile = Path.Combine(dir, "old.xml");
            LegendScribeSave(oldFile, settings);
            string text = File.ReadAllText(oldFile);
            foreach (string key in new[] { "legendDX", "legendDY", "legendW", "legendH", "boxDX", "boxDY" })
            {
                var start = text.IndexOf($"<{key}>", StringComparison.Ordinal);
                var end = start < 0 ? -1 : text.IndexOf($"</{key}>", start, StringComparison.Ordinal);
                Require(start >= 0 && end > start, $"the written settings lost key {key}: {text}");
                text = text.Remove(start, end + key.Length + 3 - start);
            }
            File.WriteAllText(oldFile, text);
            LegendScribeLoad(oldFile, out var old);
            Require(old != null && old.legendDX == 0f && old.legendDY == 0f && old.legendW == 0
                && old.legendH == 0 && old.boxDX == 0f && old.boxDY == 0f
                && old.simulateEconomy == settings.simulateEconomy,
                $"an old settings file did not read the defaults: {old?.legendDX}/{old?.legendW}/{old?.simulateEconomy}");
            Log.Message("[LivingWorld:legend] old-file round-trip: keys absent -> defaults, other settings intact");
            settings.legendDX = -123.5f;
            settings.legendDY = 45.25f;
            settings.legendW = 400;
            settings.legendH = 300;
            settings.boxDX = 12f;
            settings.boxDY = -8f;
            string movedFile = Path.Combine(dir, "moved.xml");
            LegendScribeSave(movedFile, settings);
            LegendScribeLoad(movedFile, out var moved);
            Require(moved != null && moved.legendDX == -123.5f && moved.legendDY == 45.25f && moved.legendW == 400
                && moved.legendH == 300 && moved.boxDX == 12f && moved.boxDY == -8f,
                $"the placement did not round-trip: {moved?.legendDX}/{moved?.legendW}/{moved?.boxDY}");
            Log.Message("[LivingWorld:legend] moved round-trip: -123.5/45.25 400x300 box 12/-8 survived");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (Exception e) { Log.Warning($"[LivingWorld:legend] temp cleanup failed: {e.Message}"); }
        }
        var mod = LoadedModManager.GetMod<LivingWorldMod>();
        var dialog = new Dialog_ModSettings(mod);
        dialog.windowRect = new Rect(100f, 40f, 900f, 660f);
        var hooks = new Harmony("urekd.livingworld.tour.legendreset");
        try
        {
            hooks.Patch(AccessTools.Method(typeof(Widgets), "ButtonText",
                new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) }),
                postfix: new HarmonyMethod(typeof(UiTour), nameof(LegendResetButtonHook)));
            string label = "LW_Settings_LegendReset".Translate().Resolve();
            legendResetSeen.Clear();
            legendResetRects.Clear();
            LegendDialogDraw(dialog, EventType.Repaint, Vector2.zero);
            Require(legendResetSeen.Contains(label), $"the reset legend button is missing while a legend is moved (saw: {string.Join("|", legendResetSeen)})");
            var button = legendResetRects[label];
            LegendDialogDraw(dialog, EventType.MouseDown, button.center);
            LegendDialogDraw(dialog, EventType.MouseUp, button.center);
            GUIUtility.hotControl = 0;
            Require(!settings.LegendMoved, $"the reset button did not reset: moved={settings.LegendMoved} dx={settings.legendDX}");
            legendResetSeen.Clear();
            LegendDialogDraw(dialog, EventType.Repaint, Vector2.zero);
            Require(!legendResetSeen.Contains(label), "the reset button stayed after the reset");
            Log.Message("[LivingWorld:legend] reset button: shown while moved, clicked, placement back to today's");
        }
        finally
        {
            hooks.UnpatchAll(hooks.Id);
            legendResetSeen.Clear();
            legendResetRects.Clear();
            GUIUtility.hotControl = 0;
        }
    }


    /// <summary>The key rows recompose when the mark style toggles in a paused game — the style is part of the staleness key; the panel
    /// is stretched so no row is clipped.</summary>
    private static void LegendMoveStyle()
    {
        if (!LegendStable(LegendMoveStyle)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        var marks = settings.relationMarks;
        string friendly = "LW_Movement_Key_MarkFriendly".Translate().Resolve();
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        try
        {
            settings.legendH = Mathf.CeilToInt(UI.screenHeight);
            LegendScene(WorldOverlayMode.Movement);
            LegendSample();
            settings.relationMarks = RelationMarkStyle.Off;
            LegendRepaint();
            var legend = MovementLegend();
            Require(legend != null && legend.Panel.width > 0f, $"the movement legend did not paint ({LegendGateDump()})");
            Require(legend.VisibleRows.Count > 0 && legend.VisibleRows.All(r => !r.Contains(friendly)),
                $"the off-style legend unexpectedly lists the friendly key: {string.Join(" | ", legend.VisibleRows)}");
            settings.relationMarks = RelationMarkStyle.Badges;
            LegendRepaint();
            Require(legend.VisibleRows.Any(r => r.Contains(friendly)),
                $"the legend did not recompose on a style toggle (N12): {string.Join(" | ", legend.VisibleRows)}");
            settings.relationMarks = RelationMarkStyle.Off;
            LegendRepaint();
            Require(legend.VisibleRows.All(r => !r.Contains(friendly)),
                $"the legend did not recompose back on a style toggle (N12): {string.Join(" | ", legend.VisibleRows)}");
            Log.Message("[LivingWorld:legend] style: the key rows recompose on a toggle (N12)");
        }
        finally { settings.relationMarks = marks; }
    }


    /// <summary>The swatch box captures only its title row; a press elsewhere is click-through to the world and must not move the
    /// box.</summary>
    private static void LegendMoveBoxClick()
    {
        if (!LegendStable(LegendMoveBoxClick)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        settings.ResetLegendPlacement();
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        LegendScene(WorldOverlayMode.WarFronts);
        LegendSample();
        LegendRepaint();
        Rect box = OverlayLegend.DrawnRect();
        Log.Message($"[LivingWorld:legend] boxclick probe: {LegendGateDump()} " +
            $"cam={(Find.WorldCamera == null ? "null" : Find.WorldCamera.gameObject.activeInHierarchy.ToString())} " +
            $"rect={box} bar={(Find.ColonistBar == null ? "null" : Find.ColonistBar.DrawLocs?.Count.ToString() ?? "null")}");
        Require(OnScreen(box), $"the swatch box starts off-screen: {box}");
        var selector = Find.WorldSelector;
        object selected = selector.SingleSelectedObject;
        // A press+drag on the swatch rows must leave the box alone and reach the world view.
        Vector2 swatch = new(box.x + box.width * 0.5f, box.yMax - 8f);
        Vector2 delta = new(-40f, 30f);
        QueueMousePress(swatch);
        try
        {
            LegendClickThrough(swatch, EventType.MouseDown); // the legend ignores it; the world's drag box opens
            Require(selector.dragBox.active, "the world view did not receive a click on the swatch box (N14: click-through)");
            LegendClickThrough(swatch + delta, EventType.MouseDrag);
            LegendClickThrough(swatch + delta, EventType.MouseUp); // the world completes the drag box
        }
        finally { QueueMouseRelease(swatch + delta); }
        selector.ClearSelection();
        if (selected is WorldObject selectedObject) selector.Select(selectedObject, playSound: false);
        Require(settings.boxDX == 0f && settings.boxDY == 0f,
            $"the swatch box saved an offset from a click outside its title row (N14): {settings.boxDX},{settings.boxDY}");
        LegendRepaint();
        Require((OverlayLegend.DrawnRect().position - box.position).magnitude < 0.01f,
            $"the swatch box moved on a click outside its title row (N14): {box.position} -> {OverlayLegend.DrawnRect().position}");
        // The title row still captures and drags the box.
        Vector2 handle = new(box.x + box.width * 0.5f, box.y + 8f);
        QueueMousePress(handle);
        try
        {
            InputAt(handle);
            InputAt(handle + new Vector2(60f, 40f));
            QueueMouseRelease(handle + new Vector2(60f, 40f)); // physical release before MouseUp
            InputAt(handle + new Vector2(60f, 40f), EventType.MouseUp);
        }
        finally { QueueMouseRelease(handle + new Vector2(60f, 40f)); }
        LegendRepaint();
        Vector2 moved = box.position + new Vector2(60f, 40f);
        moved.x = Mathf.Clamp(moved.x, 0f, UI.screenWidth - box.width);
        moved.y = Mathf.Clamp(moved.y, 0f, UI.screenHeight - box.height);
        Require((OverlayLegend.DrawnRect().position - moved).magnitude < 0.01f,
            $"the title row no longer drags the box: {OverlayLegend.DrawnRect().position} expected {moved}");
        Log.Message($"[LivingWorld:legend] box click: the swatch row is click-through, the title row drags (N14)");
    }


    /// <summary>A finished drag saves the placement at once (WriteSettings on the gesture's release), like
    /// WorldOverlay.SetMode — RimWorld otherwise writes mod settings only when the settings dialog closes.</summary>
    private static void LegendMoveSave()
    {
        if (!LegendStable(LegendMoveSave)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        settings.ResetLegendPlacement();
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        LegendScene(WorldOverlayMode.Movement);
        LegendSample();
        LegendRepaint();
        var legend = MovementLegend();
        Require(legend != null && legend.Panel.width > 0f, $"the movement legend did not paint ({LegendGateDump()})");
        Rect panel = legend.Panel;
        Vector2 handle = new(panel.x + panel.width * 0.5f, panel.y + 8f);
        Vector2 delta = new(-60f, 40f);
        var hooks = HookLegendWrites();
        int before = legendWrites;
        try
        {
            QueueMousePress(handle);
            try
            {
                InputAt(handle);
                Require(legend.GestureActive, $"MouseDown on the handle did not begin a gesture (gate={LegendGateDump()})");
                InputAt(handle + delta);
                QueueMouseRelease(handle + delta); // physical release before MouseUp
                InputAt(handle + delta, EventType.MouseUp);
            }
            finally { QueueMouseRelease(handle + delta); }
            Require(!legend.GestureActive, "the gesture did not end on the release");
            Require(legendWrites > before,
                $"the finished drag did not save the placement at once (N5: WriteSettings on gesture end; writes={legendWrites})");
            Log.Message($"[LivingWorld:legend] save: the gesture end wrote settings (N5), delta={delta}");
        }
        finally { hooks.UnpatchAll(hooks.Id); }
    }


    /// <summary>A stationary press writes nothing: a zero-delta gesture and a plain panel click must not write settings.</summary>
    private static void LegendMoveStationary()
    {
        if (!LegendStable(LegendMoveStationary)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        settings.ResetLegendPlacement();
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        LegendScene(WorldOverlayMode.Movement);
        LegendSample();
        LegendRepaint();
        var legend = MovementLegend();
        Require(legend != null && legend.Panel.width > 0f, $"the movement legend did not paint ({LegendGateDump()})");
        var hooks = HookLegendWrites();
        try
        {
            int before = legendWrites;
            // A zero-delta gesture on the title row: the placement never moved, so nothing may be written.
            Vector2 still = new(legend.Panel.x + legend.Panel.width * 0.5f, legend.Panel.y + 8f);
            QueueMousePress(still);
            try
            {
                InputAt(still);
                Require(legend.GestureActive, $"MouseDown on the handle did not begin a gesture ({LegendGateDump()})");
                InputAt(still, EventType.MouseUp);
            }
            finally { QueueMouseRelease(still); }
            Require(!legend.GestureActive, "the stationary gesture did not end");
            Require(legendWrites == before,
                $"a stationary gesture wrote settings (A3: write only changed placements; writes {before} -> {legendWrites})");
            // A plain panel click below the last row: the button is captured without a gesture, and its release must not write either.
            Vector2 pad = new(legend.Panel.center.x, legend.Panel.yMax - 8f); // inside the panel, below the last row: no hit
            QueueMousePress(pad);
            try
            {
                InputAt(pad);
                InputAt(pad, EventType.MouseUp);
            }
            finally { QueueMouseRelease(pad); }
            Require(legendWrites == before,
                $"a stationary panel click wrote settings (A3: write only changed placements; writes {before} -> {legendWrites})");
            Log.Message("[LivingWorld:legend] stationary: zero-delta gesture and plain click wrote nothing (A3)");
        }
        finally { hooks.UnpatchAll(hooks.Id); }
    }


    /// <summary>The capture tracks each button independently: a right press and release must not end the left drag.</summary>
    private static void LegendMoveButtons()
    {
        if (!LegendStable(LegendMoveButtons)) return;
        var settings = LivingWorldMod.Stored;
        var original = settings.overlayMode;
        var placement = LegendPlacementOf(settings);
        settings.ResetLegendPlacement();
        HoldTraceFixture(() => { WorldOverlay.ApplyMode(settings, original, null, true); LegendRestore(settings, placement); });
        LegendScene(WorldOverlayMode.Movement);
        LegendSample();
        LegendRepaint();
        var legend = MovementLegend();
        Require(legend != null && legend.Panel.width > 0f, $"the movement legend did not paint ({LegendGateDump()})");
        Rect panel = legend.Panel;
        Require(OnScreen(panel), $"panel starts off-screen: {panel}");
        var selector = Find.WorldSelector;
        var driver = Find.WorldCameraDriver;
        object selected = selector.SingleSelectedObject;
        Quaternion rotation = driver.sphereRotation;
        float altitude = driver.altitude;
        Vector2 handle = new(panel.x + panel.width * 0.5f, panel.y + 8f); // the title row: the drag handle
        Vector2 delta = new(-100f, 60f);
        Vector2 inside = panel.center; // inside the panel, away from the grip and the rows' actions
        QueueMousePress(handle);
        try
        {
            InputAt(handle);
            Require(legend.GestureActive, $"MouseDown on the handle did not begin a gesture ({LegendGateDump()})");
            InputAt(handle + delta);
            // The world's low-priority input must not see a right press mid-drag (it would rotate the camera).
            Require(LegendEventUsed(inside, EventType.MouseDown, button: 1), "the right press was not captured by the panel");
            Require(legend.GestureActive, "the right press ended the left gesture");
            Require(LegendEventUsed(inside, EventType.MouseUp, button: 1), "the right release was not captured by the panel");
            Require(legend.GestureActive, "the right release ended the left gesture (A3: per-button tracking)");
            // The player releases the left button physically before the host delivers its MouseUp.
            QueueMouseRelease(handle + delta);
            InputAt(handle + delta, EventType.MouseUp);
        }
        finally { QueueMouseRelease(handle + delta); }
        Require(!legend.GestureActive, "the gesture did not end on the left release");
        selector.ClearSelection();
        if (selected is WorldObject selectedObject) selector.Select(selectedObject, playSound: false);
        Require(!selector.dragBox.active && selector.SingleSelectedObject == selected && driver.sphereRotation == rotation
            && driver.altitude == altitude, "the world view received the two-button gesture");
        Log.Message("[LivingWorld:legend] buttons: the right press/release left the left gesture alive (A3)");
    }

    /// <summary>Synthetic rows through the paint window, no world fixture needed: the scroll range reaches the
    /// last row when equal short rows only partially fit, a shrink-while-scrolled clamps before the walk, and collapse/expand repaint through the same window.</summary>
    private static void LegendMoveWindow()
    {
        var type = typeof(MovementLegend);
        var seam = AccessTools.Method(type, "PaintWindow", new[] { typeof(float) });
        Require(seam != null, "the legend paint-window seam is missing");
        var itemType = type.GetNestedType("Item", BindingFlags.NonPublic);
        Require(itemType != null, "the legend row type is missing");
        var legend = new MovementLegend();
        var items = (IList)AccessTools.Field(type, "items").GetValue(legend);
        var heights = (IList)AccessTools.Field(type, "rowHeights").GetValue(legend);
        var setOffset = AccessTools.PropertySetter(type, "Offset");
        void Rows(params float[] rowHeights)
        {
            items.Clear();
            heights.Clear();
            foreach (float h in rowHeights) { heights.Add(h); items.Add(Activator.CreateInstance(itemType)); }
            setOffset.Invoke(legend, new object[] { 0 });
        }
        // Three 23px rows in a 50px window: two rows paint at offset 0, and the maximum offset must paint the last row.
        Rows(23f, 23f, 23f);
        var at0 = ((int, float))seam.Invoke(legend, new object[] { 50f });
        Require(at0 == (2, 46f) && legend.Limit == 1,
            $"legend-window: the last row must stay reachable (visible={at0.Item1}, painted={at0.Item2}, limit={legend.Limit})");
        setOffset.Invoke(legend, new object[] { legend.Limit });
        var atEnd = ((int, float))seam.Invoke(legend, new object[] { 50f });
        Require(atEnd == (2, 46f),
            $"legend-window: the maximum offset must paint the last row (visible={atEnd.Item1}, painted={atEnd.Item2})");
        // Shrink-while-scrolled: rows [46,23] in a 23px window with the old offset 1 clamp before the walk, so the
        // painted row and the panel fit read the same offset.
        Rows(46f, 23f);
        setOffset.Invoke(legend, new object[] { 1 });
        var shrunk = ((int, float))seam.Invoke(legend, new object[] { 23f });
        Require(shrunk == (1, 23f) && legend.Offset == 1 && legend.Limit == 1,
            $"legend-window: shrink-while-scrolled must paint the clamped window (offset={legend.Offset}, limit={legend.Limit})");
        // A list that fits paints whole and keeps offset 0.
        Rows(23f, 23f, 23f);
        var fitting = ((int, float))seam.Invoke(legend, new object[] { 100f });
        Require(fitting == (3, 69f) && legend.Offset == 0 && legend.Limit == 0,
            $"legend-window: a fitting list must paint whole without scrolling (visible={fitting.Item1}, limit={legend.Limit})");
        // Collapse and expand ride the same pixel walk: the collapsed window paints nothing while the limit
        // stays live, and expanding repaints the rows from the clamped offset.
        Rows(23f, 23f, 23f);
        var collapsedField = AccessTools.Field(type, "collapsed");
        Require(collapsedField != null, "the legend collapse field is missing");
        collapsedField.SetValue(legend, true);
        var shut = ((int, float))seam.Invoke(legend, new object[] { 50f });
        Require(shut == (0, 0f) && legend.Limit == 1,
            $"legend-window: a collapsed window must paint nothing (visible={shut.Item1}, painted={shut.Item2}, limit={legend.Limit})");
        collapsedField.SetValue(legend, false);
        var opened = ((int, float))seam.Invoke(legend, new object[] { 50f });
        Require(opened == (2, 46f) && legend.Offset == 0,
            $"legend-window: expanding must repaint the rows (visible={opened.Item1}, painted={opened.Item2}, offset={legend.Offset})");
        Log.Message("[LivingWorld:legend] window: the last row stays reachable, a shrink-while-scrolled repaint stays consistent, collapse and expand paint through the same window");
    }

    private static readonly List<string> legendResetSeen = new();
    private static readonly Dictionary<string, Rect> legendResetRects = new();

    private static void LegendResetButtonHook(Rect rect, string label)
    {
        if (label == "LW_Settings_LegendReset".Translate().Resolve())
        {
            legendResetSeen.Add(label);
            legendResetRects[label] = rect;
        }
    }

    /// <summary>Drives the settings dialog synchronously; the host rewrites the event position for scroll views, so the physical pointer
    /// is set as InputAt does.</summary>
    private static void LegendDialogDraw(Dialog_ModSettings dialog, EventType type, Vector2 point)
    {
        var savedEvent = Event.current;
        var savedWindow = Find.WindowStack.currentlyDrawnWindow;
        var backend = UnityStubs.Gui.GuiBackend.Current;
        var mouse = AccessTools.Field(backend.GetType(), "physMouse");
        var previousMouse = mouse.GetValue(backend);
        var screenPoint = GUIUtility.GUIToScreenPoint(point);
        mouse.SetValue(backend, Activator.CreateInstance(mouse.FieldType, screenPoint.x, screenPoint.y));
        try
        {
            Find.WindowStack.currentlyDrawnWindow = dialog;
            Event.current = new Event { rawType = type, type = type, mousePosition = point, button = 0 };
            dialog.DoWindowContents(new Rect(0f, 0f, 880f, 640f));
        }
        finally
        {
            mouse.SetValue(backend, previousMouse);
            Event.current = savedEvent;
            Find.WindowStack.currentlyDrawnWindow = savedWindow;
        }
    }

    private static void LegendScribeSave(string file, LivingWorldSettings s)
    {
        Require(Scribe.mode == LoadSaveMode.Inactive, "a Scribe session is open");
        Scribe.saver.InitSaving(file, "SettingsBlock");
        try { Scribe_Deep.Look(ref s, "ModSettings"); }
        finally { Scribe.saver.FinalizeSaving(); }
    }

    private static void LegendScribeLoad(string file, out LivingWorldSettings loaded)
    {
        loaded = null;
        Require(Scribe.mode == LoadSaveMode.Inactive, "a Scribe session is open");
        Scribe.loader.InitLoading(file);
        try { Scribe_Deep.Look(ref loaded, "ModSettings"); }
        finally { Scribe.loader.FinalizeLoading(); }
    }
}
