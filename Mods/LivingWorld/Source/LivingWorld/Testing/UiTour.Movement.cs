using System;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.MovementChecks;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    // Exercise accumulated counters and fixture cleanup without running the unrelated gallery.
    private static void SelectMovementSequence()
    {
        steps.RemoveAll(s => s.name is not ("movement-jump" or "movement-debug" or "movement-orbit" or "movement-300"));
        Require(steps.Count >= 3, "movement sequence requires development mode");
        (firstTraceStep, endTraceStep) = (0, steps.Count);
    }

    static partial void AddMovementSteps(List<(string, Action)> steps)
    {
        if (Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_CAPTURE") != "1")
            steps.Add(("audit-debug", () => nextFrame = () => StartMovement("debug", audit: true)));
        foreach (string name in new[] { "menu", "map", "jump", "debug", "orbit", "300", "upgrade", "reopen", "prepared" })
        {
            if (name is "upgrade" or "reopen" or "prepared" && AutoTest.LoadSaveName == null) continue;
            if (name is "debug" or "300" && Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_CAPTURE") == "1") continue;
            if (name == "orbit" && !ModsConfig.OdysseyActive) continue;
            steps.Add(("movement-" + name, () => nextFrame = () => StartMovement(name)));
        }
        // Only registered when LIVINGWORLD_MARKSPERF=1, so ordinary tours never see these steps.
        if (Environment.GetEnvironmentVariable("LIVINGWORLD_MARKSPERF") == "1")
        {
            steps.Add(("marksperf-40", () => nextFrame = () => MarksPerfStage(40)));
            steps.Add(("marksperf-300", () => nextFrame = () => MarksPerfStage(300)));
        }
        // Only registered when LIVINGWORLD_TOUR_SMALLRAID=1, so ordinary tours never see this step.
        if (Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_SMALLRAID") == "1")
            steps.Add(("movement-smallraid", () => nextFrame = () => SmallRaidPair()));
        steps.Add(("movement-map-key-open", () => nextFrame = () => MovementMapKeyOpen()));
        // Only registered when LIVINGWORLD_TOUR_RETURNLABEL=1, so ordinary tours never see this step.
        if (Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_RETURNLABEL") == "1")
            steps.Add(("movement-returnlabel", () => nextFrame = () => SurvivorReturn()));
    }

    /// <summary>The v0.6.1 icon comparison: a raiding party and a war band of the same faction side by side on the
    /// world map, movement overlay on, so one settled 1280x720 frame carries both map icons and both legend rows.</summary>
    private static void SmallRaidPair()
    {
        if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
        {
            nextFrame = () => SmallRaidPair();
            return;
        }
        Require(LWPartyDefOf.LW_RaidingParty != null, "movement-smallraid: no LW_RaidingParty def on this build");
        var speed = Find.TickManager.CurTimeSpeed;
        var settings = LivingWorldMod.Stored;
        var original = (settings.overlayMode, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons);
        bool world = WorldRendererUtility.WorldSelected;
        var restoreSelection = RoadChecks.PreserveRoadSelection(Find.World.UI);
        var camera = Find.WorldCameraDriver;
        var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
        var pose = (camera.sphereRotation, camera.altitude, desired.GetValue(camera));
        Fixture f = null;
        HoldTraceFixture(() =>
        {
            f?.Dispose();
            MovementChecks.Layer()?.ResetMovement();
            (settings.overlayMode, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons) = original;
            camera.sphereRotation = pose.Item1;
            camera.altitude = pose.Item2;
            desired.SetValue(camera, pose.Item3);
            restoreSelection();
            endMovementFrame = null;
            if (!world) CameraJumper.TryHideWorld();
            Find.TickManager.CurTimeSpeed = speed;
        });
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        DebugViewSettings.drawWorldObjects = Find.PlaySettings.showImportantExpandingIcons = true;
        CameraJumper.TryShowWorld();
        Find.WorldSelector.ClearSelection();
        PlanetLayer.Selected = Find.WorldGrid.Surface;
        BuildTourWorld();
        f = new Fixture();
        var raid = f.Party(LWPartyDefOf.LW_RaidingParty);
        var band = f.Party(LWPartyDefOf.LW_WarBand);
        // Same faction (the origin town's), a few tiles apart north of it: both icons fit one frame at the
        // default altitude without overlapping, and the inset legend keeps its rows left of the panel.
        raid.Tile = NorthHops(f.A.Tile, 2);
        band.Tile = NorthHops(f.A.Tile, 5);
        WorldOverlay.ApplyMode(settings, Mode, null, true);
        Find.WorldCameraDriver.ResetAltitude();
        Find.WorldCameraDriver.JumpTo(Vector3.Slerp(raid.DrawPos, band.DrawPos, .5f));
        var layer = MovementChecks.Layer();
        Require(layer != null, "movement-smallraid fixture established but Surface movement layer missing");
        string CountRow(MovementKind kind)
        {
            var snap = layer.Snapshot;
            return "LW_Movement_Count".Translate(("LW_Movement_Kind_" + kind).Translate().Resolve(),
                snap.Entries.Count(e => e.Kind == kind)).Resolve();
        }
        string raidRow = CountRow(MovementKind.RaidingParty), bandRow = CountRow(MovementKind.WarBand);
        Log.Message($"[LivingWorld:ui] movement-smallraid staged raid={raid.ID} tile={raid.Tile} band={band.ID} tile={band.Tile} faction={raid.Faction?.Name} rows=[{raidRow} | {bandRow}]");
        ExpectTraceRepaint(layer, rows => rows.Contains(CountRow(MovementKind.RaidingParty)) && rows.Contains(CountRow(MovementKind.WarBand)));
        int observedStep = step;
        var harmony = new Harmony("urekd.livingworld.test.uitour");
        var root = AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI));
        if (!Harmony.GetPatchInfo(root).Postfixes.Any(p => p.PatchMethod.Name == nameof(MovementFrameEnd)))
            harmony.Patch(root, postfix: new HarmonyMethod(typeof(UiTour), nameof(MovementFrameEnd)));
        endMovementFrame = () =>
        {
            if (step != observedStep)
            {
                endMovementFrame = null;
                return;
            }
            var legend = layer.Snapshot.Legend;
            if (legend.PaintedFrame != Time.frameCount || legend.Panel.width <= 0 || !ExpectsTraceRepaint(layer)) return;
            // Framing proof for the shot: both subjects inside the map area left of the inset legend, and both
            // staged parties present in the painted snapshot.
            var snap = layer.Snapshot;
            Require(snap.IndexOf(raid, false) >= 0 && snap.IndexOf(band, false) >= 0,
                $"movement-smallraid: a staged subject is missing from the snapshot raid={snap.IndexOf(raid, false)} band={snap.IndexOf(band, false)}");
            var viewport = new Rect(50, 95, legend.Panel.xMin - 100, UI.screenHeight - 225);
            foreach (var obj in new WorldObject[] { raid, band })
                Require(viewport.Contains(GenWorldUI.WorldToUIPosition(obj.DrawPos)),
                    $"movement-smallraid: subject {obj.ID} offscreen at {GenWorldUI.WorldToUIPosition(obj.DrawPos)}");
            TraceRepaint(layer, legend.VisibleRows);
        };
    }

    /// <summary>Gallery picture of the open two-tier key: the raid-and-band scene, the title-row toggle pressed,
    /// the whole key painted with its glyph mark rows; the shot catches the open key.</summary>
    private static void MovementMapKeyOpen()
    {
        if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
        {
            nextFrame = () => MovementMapKeyOpen();
            return;
        }
        Require(LWPartyDefOf.LW_RaidingParty != null, "movement-map-key-open: no LW_RaidingParty def on this build");
        var speed = Find.TickManager.CurTimeSpeed;
        var settings = LivingWorldMod.Stored;
        var original = (settings.overlayMode, settings.relationMarks, settings.legendH, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons);
        bool world = WorldRendererUtility.WorldSelected;
        var restoreSelection = RoadChecks.PreserveRoadSelection(Find.World.UI);
        var camera = Find.WorldCameraDriver;
        var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
        var pose = (camera.sphereRotation, camera.altitude, desired.GetValue(camera));
        Fixture f = null;
        HoldTraceFixture(() =>
        {
            f?.Dispose();
            MovementChecks.Layer()?.ResetMovement();
            (settings.overlayMode, settings.relationMarks, settings.legendH, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons) = original;
            camera.sphereRotation = pose.Item1;
            camera.altitude = pose.Item2;
            desired.SetValue(camera, pose.Item3);
            restoreSelection();
            endMovementFrame = null;
            if (!world) CameraJumper.TryHideWorld();
            Find.TickManager.CurTimeSpeed = speed;
        });
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        DebugViewSettings.drawWorldObjects = Find.PlaySettings.showImportantExpandingIcons = true;
        CameraJumper.TryShowWorld();
        Find.WorldSelector.ClearSelection();
        PlanetLayer.Selected = Find.WorldGrid.Surface;
        BuildTourWorld();
        f = new Fixture();
        var raid = f.Party(LWPartyDefOf.LW_RaidingParty);
        var band = f.Party(LWPartyDefOf.LW_WarBand);
        // Same faction (the origin town's), a few tiles apart north of it: both icons fit one frame at the
        // default altitude without overlapping, and the inset legend keeps its rows left of the panel.
        raid.Tile = NorthHops(f.A.Tile, 2);
        band.Tile = NorthHops(f.A.Tile, 5);
        // The glyph rows compose only with a mark style on; the saved height must leave the whole composed
        // key inside the paint budget, so the panel takes the full screen height.
        settings.relationMarks = RelationMarkStyle.Badges;
        var bar = Find.ColonistBar;
        float top = OverlayLegend.TopFor(Prefs.DevMode, bar?.DrawLocs, bar?.Size ?? Vector2.zero, bar?.Scale ?? 1f);
        settings.legendH = Mathf.CeilToInt(UI.screenHeight);
        WorldOverlay.ApplyMode(settings, Mode, null, true);
        Find.WorldCameraDriver.ResetAltitude();
        Find.WorldCameraDriver.JumpTo(Vector3.Slerp(raid.DrawPos, band.DrawPos, .5f));
        var layer = MovementChecks.Layer();
        Require(layer != null, "movement-map-key-open fixture established but Surface movement layer missing");
        string Key(string key) => key.Translate().Resolve();
        string[] fullKeys = { "LW_Movement_Key_GOrders", "LW_Movement_Key_OrderOut", "LW_Movement_Key_OrderIn", "LW_Movement_Key_GRelations", "LW_Movement_Key_MarkFriendly", "LW_Movement_Key_MarkFriendlyInfo", "LW_Movement_Key_MarkEnemy", "LW_Movement_Key_MarkEnemyInfo", "LW_Movement_Key_MarkUnknown", "LW_Movement_Key_GMarks", "LW_Movement_Key_Ribbon", "LW_Movement_Key_OldBattle", "LW_Movement_Key_Labels", "LW_Movement_Key_Scar", "LW_Movement_Key_Outpost", "LW_Movement_Key_PodReceipt", "LW_Movement_Key_Meeting", "LW_Movement_Key_GExamples", "LW_Movement_Key_Example", "LW_Movement_Key_GTracks", "LW_Movement_Key_Track" };
        int Head() => layer.Snapshot.Legend.Toggle.width > 0 ? 2 : 1;
        IEnumerable<string> WantRows()
        {
            var entries = layer.Snapshot.Entries;
            var groups = new List<string>();
            for (int i = 0; i < entries.Count;)
            {
                int n = 1;
                while (i + n < entries.Count && entries[i + n].Kind == entries[i].Kind) n++;
                groups.Add("LW_Movement_Count".Translate(("LW_Movement_Kind_" + entries[i].Kind).Translate().Resolve(), n).Resolve());
                i += n;
            }
            return groups.Concat(Array.ConvertAll(fullKeys, Key));
        }
        ExpectTraceRepaint(layer, rows => rows.Skip(Head()).SequenceEqual(WantRows()));
        Log.Message($"[LivingWorld:ui] movement-map-key-open staged raid={raid.ID} tile={raid.Tile} band={band.ID} tile={band.Tile} marks={settings.relationMarks} legendH={settings.legendH} top={top}");
        int observedStep = step;
        var harmony = new Harmony("urekd.livingworld.test.uitour");
        var root = AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI));
        if (!Harmony.GetPatchInfo(root).Postfixes.Any(p => p.PatchMethod.Name == nameof(MovementFrameEnd)))
            harmony.Patch(root, postfix: new HarmonyMethod(typeof(UiTour), nameof(MovementFrameEnd)));
        int tries = 0, probes = 0;
        bool openLogged = false;
        endMovementFrame = () =>
        {
            if (step != observedStep)
            {
                endMovementFrame = null;
                return;
            }
            var legend = layer.Snapshot.Legend;
            if (++probes % 30 == 1)
                Log.Message($"[LivingWorld:ui] movement-map-key-open probe painted={legend.PaintedFrame}/{Time.frameCount} panel={legend.Panel.width:F0}x{legend.Panel.height:F0} expanded={legend.KeyExpanded} toggle={legend.KeyToggle.width:F0} rows={legend.VisibleRows.Count}");
            if (legend.PaintedFrame != Time.frameCount || legend.Panel.width <= 0) return;
            if (!legend.KeyExpanded)
            {
                Require(++tries <= 30 && legend.KeyToggle.width > 0,
                    $"movement-map-key-open: the key toggle never opened the key (tries={tries}, expanded={legend.KeyExpanded})");
                LegendPress(layer, legend.KeyToggle.center);
                return;
            }
            if (!openLogged)
            {
                openLogged = true;
                Log.Message($"[LivingWorld:ui] movement-map-key-open open rows={legend.VisibleRows.Count} all=[{string.Join(" | ", legend.VisibleRows)}]");
            }
            var want = WantRows().ToArray();
            Require(legend.VisibleRows.Skip(Head()).SequenceEqual(want),
                $"movement-map-key-open: the painted key is not the whole key: [{string.Join(" | ", legend.VisibleRows)}]");
            // Framing proof for the shot: both subjects inside the map area left of the inset legend, and both
            // staged parties present in the painted snapshot.
            var snap = layer.Snapshot;
            Require(snap.IndexOf(raid, false) >= 0 && snap.IndexOf(band, false) >= 0,
                $"movement-map-key-open: a staged subject is missing from the snapshot raid={snap.IndexOf(raid, false)} band={snap.IndexOf(band, false)}");
            var viewport = new Rect(50, 95, legend.Panel.xMin - 100, UI.screenHeight - 225);
            foreach (var obj in new WorldObject[] { raid, band })
                Require(viewport.Contains(GenWorldUI.WorldToUIPosition(obj.DrawPos)),
                    $"movement-map-key-open: subject {obj.ID} offscreen at {GenWorldUI.WorldToUIPosition(obj.DrawPos)}");
            TraceRepaint(layer, legend.VisibleRows);
        };
    }

    /// <summary>One settled frame of a returning raiders group: the movement overlay's Raiders row and the
    /// world inspect pane carrying the group's label and its returning-home line.</summary>
    private static void SurvivorReturn()
    {
        if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
        {
            nextFrame = () => SurvivorReturn();
            return;
        }
        Require(LWPartyDefOf.LW_Raiders != null, "movement-returnlabel: no LW_Raiders def on this build");
        var speed = Find.TickManager.CurTimeSpeed;
        var settings = LivingWorldMod.Stored;
        var original = (settings.overlayMode, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons);
        bool world = WorldRendererUtility.WorldSelected;
        var restoreSelection = RoadChecks.PreserveRoadSelection(Find.World.UI);
        var camera = Find.WorldCameraDriver;
        var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
        var pose = (camera.sphereRotation, camera.altitude, desired.GetValue(camera));
        Fixture f = null;
        HoldTraceFixture(() =>
        {
            f?.Dispose();
            MovementChecks.Layer()?.ResetMovement();
            (settings.overlayMode, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons) = original;
            camera.sphereRotation = pose.Item1;
            camera.altitude = pose.Item2;
            desired.SetValue(camera, pose.Item3);
            restoreSelection();
            endMovementFrame = null;
            if (!world) CameraJumper.TryHideWorld();
            Find.TickManager.CurTimeSpeed = speed;
        });
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        DebugViewSettings.drawWorldObjects = Find.PlaySettings.showImportantExpandingIcons = true;
        CameraJumper.TryShowWorld();
        Find.WorldSelector.ClearSelection();
        PlanetLayer.Selected = Find.WorldGrid.Surface;
        BuildTourWorld();
        f = new Fixture();
        var raiders = f.Party(LWPartyDefOf.LW_Raiders);
        raiders.phase = PartyPhase.Returning;
        raiders.strength = 40f;
        raiders.Tile = NorthHops(f.A.Tile, 3);
        WorldOverlay.ApplyMode(settings, Mode, null, true);
        Find.WorldCameraDriver.ResetAltitude();
        Find.WorldCameraDriver.JumpTo(raiders.DrawPos);
        Find.WorldSelector.Select(raiders);
        var layer = MovementChecks.Layer();
        Require(layer != null, "movement-returnlabel fixture established but Surface movement layer missing");
        // The row is recomputed when the predicate runs: the snapshot staging sees is a frame stale, and the
        // legend paints the fresh count.
        string Row() => "LW_Movement_Count".Translate(("LW_Movement_Kind_" + MovementKind.Raiders).Translate().Resolve(),
            layer.Snapshot.Entries.Count(e => e.Kind == MovementKind.Raiders)).Resolve();
        Log.Message($"[LivingWorld:ui] movement-returnlabel staged raiders={raiders.ID} tile={raiders.Tile} faction={raiders.Faction?.Name} row=[{Row()}] inspect=[{raiders.Label} | {raiders.GetInspectString().Replace('\n', ' ')}]");
        ExpectTraceRepaint(layer, rows => rows.Contains(Row()));
        int observedStep = step;
        var harmony = new Harmony("urekd.livingworld.test.uitour");
        var root = AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI));
        if (!Harmony.GetPatchInfo(root).Postfixes.Any(p => p.PatchMethod.Name == nameof(MovementFrameEnd)))
            harmony.Patch(root, postfix: new HarmonyMethod(typeof(UiTour), nameof(MovementFrameEnd)));
        endMovementFrame = () =>
        {
            if (step != observedStep)
            {
                endMovementFrame = null;
                return;
            }
            var legend = layer.Snapshot.Legend;
            if (legend.PaintedFrame != Time.frameCount || legend.Panel.width <= 0 || !ExpectsTraceRepaint(layer)) return;
            Require(layer.Snapshot.IndexOf(raiders, false) >= 0, $"movement-returnlabel: the staged group is missing from the snapshot raiders={layer.Snapshot.IndexOf(raiders, false)}");
            string row = Row();
            Log.Message($"[LivingWorld:ui] movement-returnlabel painted row=[{row}] inLegend={legend.VisibleRows.Contains(row)}");
            TraceRepaint(layer, legend.VisibleRows);
        };
    }

    private const int MarksPerfSamples = 40;
    private const int MarksPerfWarmup = 5;
    private static Harmony marksPerfHarmony;
    private static LivingWorldSettings marksPerfSettings;
    private static RelationMarkStyle marksPerfOriginal;
    private static int marksPerfCount, marksPerfPhase = -1, marksPerfStageFrame = -1;
    private static double marksPerfMs;
    private static int marksPerfFrames;
    private static float marksPerfLast = -1f;

    private static void MarksPerfStage(int count)
    {
        if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
        {
            nextFrame = () => MarksPerfStage(count);
            return;
        }
        var settings = LivingWorldMod.Stored;
        var original = (style: settings.relationMarks, draws: DebugViewSettings.drawWorldObjects,
            icons: Find.PlaySettings.showImportantExpandingIcons);
        bool world = WorldRendererUtility.WorldSelected;
        var layerBefore = PlanetLayer.Selected;
        var restoreSelection = RoadChecks.PreserveRoadSelection(Find.World.UI);
        HoldTraceFixture(() =>
        {
            marksFixture?.Dispose();
            marksFixture = null;
            settings.relationMarks = original.style;
            (DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons) =
                (original.draws, original.icons);
            PlanetLayer.Selected = layerBefore;
            restoreSelection();
            if (!world) CameraJumper.TryHideWorld();
        });
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        DebugViewSettings.drawWorldObjects = Find.PlaySettings.showImportantExpandingIcons = true;
        CameraJumper.TryShowWorld();
        Find.WorldSelector.ClearSelection();
        PlanetLayer.Selected = Find.WorldGrid.Surface;
        marksFixture = new Fixture();
        var f = marksFixture;
        // Player-faction merchants (friendly marks) so the staged groups stay in the camera's view;
        // a neutral faction would mark nothing and the on/off delta would be meaningless.
        for (int i = 0; i < count; i++) f.Party(LWPartyDefOf.LW_Merchants, faction: Faction.OfPlayer);
        Find.WorldCameraDriver.ResetAltitude();
        Find.WorldCameraDriver.JumpTo(f.Groups[0].DrawPos);
        settings.relationMarks = RelationMarkStyle.Off;
        marksPerfSettings = settings;
        marksPerfOriginal = original.style;
        marksPerfCount = count;
        marksPerfPhase = 0;
        marksPerfMs = 0;
        marksPerfFrames = 0;
        marksPerfLast = -1f;
        marksPerfStageFrame = Time.frameCount;
        if (marksPerfHarmony != null) marksPerfHarmony.UnpatchAll(marksPerfHarmony.Id);
        marksPerfHarmony = new Harmony("urekd.livingworld.test.marksperf");
        marksPerfHarmony.Patch(AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI)),
            postfix: new HarmonyMethod(typeof(UiTour), nameof(MarksPerfFrameEnd)));
        Log.Message($"[LivingWorld:perf] staged groups={count} style=Off samples={MarksPerfSamples}");
    }

    private static void MarksPerfFrameEnd()
    {
        if (marksPerfPhase < 0) return;
        try
        {
            float now = Time.realtimeSinceStartup;
            if (Time.frameCount - marksPerfStageFrame < MarksPerfWarmup) { marksPerfLast = now; return; }
            if (marksPerfLast >= 0f)
            {
                marksPerfMs += (now - marksPerfLast) * 1000.0;
                marksPerfFrames++;
            }
            marksPerfLast = now;
            if (marksPerfFrames < MarksPerfSamples) return;
            Log.Message($"[LivingWorld:perf] groups={marksPerfCount} marks={(marksPerfPhase == 0 ? "off" : "on")} " +
                $"frames={marksPerfFrames} ms/frame={marksPerfMs / marksPerfFrames:F3} drawn={RelationMarks.Marks} " +
                $"builds={RelationMarks.Builds} skipped={RelationMarks.Skipped} draws={MarksPerfDrawCalls()}");
            marksPerfMs = 0;
            marksPerfFrames = 0;
            marksPerfLast = -1f;
            if (marksPerfPhase == 0)
            {
                marksPerfSettings.relationMarks = RelationMarkStyle.Badges;
                marksPerfPhase = 1;
                Log.Message($"[LivingWorld:perf] groups={marksPerfCount} style=Badges samples={MarksPerfSamples}");
            }
            else
            {
                marksPerfSettings.relationMarks = marksPerfOriginal;
                marksPerfPhase = -1;
                if (marksPerfHarmony != null) marksPerfHarmony.UnpatchAll(marksPerfHarmony.Id);
                marksPerfHarmony = null;
            }
        }
        catch (Exception e)
        {
            marksPerfPhase = -1;
            if (marksPerfHarmony != null) marksPerfHarmony.UnpatchAll(marksPerfHarmony.Id);
            marksPerfHarmony = null;
            Log.Error($"[LivingWorld:perf] sampling failed: {e}");
        }
    }

    /// <summary>The frame's draw-call count from Unity's internal Stats, or -1 when unreachable.</summary>
    private static int MarksPerfDrawCalls()
    {
        try
        {
            var type = AccessTools.TypeByName("UnityEngine.Stats");
            foreach (string name in new[] { "categorizedDrawCalls", "batchesCount", "setPassCount" })
            {
                var prop = type?.GetProperty(name, System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                if (prop?.GetValue(null) is int value) return value;
            }
        }
        catch { }
        return -1;
    }

    private static void StartMovement(string name, bool audit = false)
    {
        bool loaded = AutoTest.LoadSaveName != null;
        if ((!loaded && !AutoTest.BridgeFiredForTour) || LongEventHandler.AnyEventNowOrWaiting)
        {
            nextFrame = () => StartMovement(name, audit);
            return;
        }
        var speed = Find.TickManager.CurTimeSpeed;
        var settings = LivingWorldMod.Stored;
        var original = (settings.overlayMode, settings.relationMarks, Prefs.DevMode, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons);
        bool world = WorldRendererUtility.WorldSelected;
        var restoreSelection = RoadChecks.PreserveRoadSelection(Find.World.UI);
        int tick = Find.TickManager.TicksGame;
        Fixture f = null;
        Letter letter = null;
        Alert alert = null;
        List<Alert> alerts = null;
        FloatMenu menu = null;
        var camera = Find.WorldCameraDriver;
        var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
        var pose = (camera.sphereRotation, camera.altitude, desired.GetValue(camera));
        bool training = Prefs.AdaptiveTrainingEnabled;
        HoldTraceFixture(() =>
        {
            try
            {
                if (menu?.IsOpen == true) menu.Close(false);
                if (letter != null) Find.LetterStack.LettersListForReading.Remove(letter);
                if (alert != null) alerts.Remove(alert);
                f?.Dispose();
                Require(tick == Find.TickManager.TicksGame, "movement tick drift");
            }
            finally
            {
                MovementChecks.Layer()?.ResetMovement();
                (settings.overlayMode, settings.relationMarks, Prefs.DevMode, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons) = original;
                camera.sphereRotation = pose.sphereRotation;
                camera.altitude = pose.altitude;
                desired.SetValue(camera, pose.Item3);
                Prefs.AdaptiveTrainingEnabled = training;
                movementObserver = null;
                endMovementFrame = null;
                measure?.Report();
                measure = null;
                restoreSelection();
                if (!world) CameraJumper.TryHideWorld();
                Find.TickManager.CurTimeSpeed = speed;
            }
        });
        WorldParty oldParty = null;
        MovementStatus savedStatus = default;
        if (audit && loaded)
            Require(speed == TimeSpeed.Paused && !MovementChecks.Layer().Snapshot.ShowDebug, "debug enabled on load");
        if (loaded && !audit)
        {
            Require(speed == TimeSpeed.Paused && settings.overlayMode == (name == "upgrade" ? WorldOverlayMode.Borders : Mode), "load mode/speed");
            var game = XDocument.Load(GenFilePaths.FilePathForSavedGame(AutoTest.LoadSaveName)).Root.Element("game");
            Require((int)game.Element("tickManager").Element("ticksGame") == tick, "a tick elapsed during load");
            if (name != "prepared")
            {
                // Prefer the returning visitor in the release fixture. A fresh movement save can
                // have only an outbound visitor, whose default phase is omitted by Scribe.
                var old = game.Element("world").Element("worldObjects").Element("worldObjects").Elements("li")
                    .Where(e => (string)e.Attribute("Class") == "LivingWorld.WorldParty" && (string)e.Element("kind") == "LW_Visitors")
                    .OrderByDescending(e => (string)e.Element("phase") == "Returning").FirstOrDefault();
                Require(old != null, "movement save has no visitor to verify");
                string phase = (string)old.Element("phase") ?? "Outbound";
                savedStatus = phase switch
                {
                    "Returning" => MovementStatus.Returning,
                    "Outbound" => MovementStatus.Outbound,
                    _ => throw new InvalidOperationException($"unknown saved visitor phase {phase}")
                };
                oldParty = WorldParty.All.Single(p => p.ID == (int)old.Element("ID"));
                Require(oldParty.kind.defName == (string)old.Element("kind") && oldParty.Tile.ToString() == (string)old.Element("tile") &&
                    oldParty.phase.ToString() == phase, "saved party changed");
                Log.Message($"[LivingWorld:movement] saved {tick} {oldParty.ID} {oldParty.kind.defName} {oldParty.Tile} {oldParty.phase} mode={(int)settings.overlayMode}");
                if (name == "upgrade") WorldOverlay.MenuEntries().Last().action();
                Require(System.IO.Directory.GetFiles(GenFilePaths.ConfigFolderPath, "Mod_*.xml")
                    .Any(path => System.IO.File.ReadAllText(path).Contains("<overlayMode>7</overlayMode>")), "persisted mode missing");
            }
        }
        Prefs.AdaptiveTrainingEnabled = false;
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        Find.MainTabsRoot.EscapeCurrentTab(false);
        Find.PlaySettings.showImportantExpandingIcons = DebugViewSettings.drawWorldObjects = true;
        CameraJumper.TryShowWorld();
        Find.WorldSelector.ClearSelection();
        // A tab an earlier step left open would come back with the town the jump step selects and cover the map's left half.
        Find.World.UI.inspectPane.OpenTabType = null;
        PlanetLayer.Selected = Find.WorldGrid.Surface;
        BuildTourWorld();
        void Stage()
        {
            if (!Find.WorldInterface.everReset || !Find.WorldCamera.gameObject.activeInHierarchy || LongEventHandler.AnyEventNowOrWaiting)
            {
                nextFrame = Stage;
                return;
            }
            Find.WorldSelector.ClearSelection(); // The first world camera reset selects the home tile.
            WorldObject focus = null, flight = null;
            if (!loaded || audit)
            {
                f = new Fixture();
                focus = f.Party(LWPartyDefOf.LW_Merchants);
                if (audit) f.Party(LWPartyDefOf.LW_Envoy);
                if (name is "debug" or "jump")
                {
                    letter = LetterMaker.MakeLetter("Movement test", "Movement test", LetterDefOf.NeutralEvent);
                    Find.LetterStack.LettersListForReading.Add(letter);
                    alerts = (List<Alert>)AccessTools.Field(typeof(AlertsReadout), "activeAlerts").GetValue(Find.Alerts);
                    alert = new Alert_Custom { label = "Movement test", explanation = "Movement test", report = true };
                    alert.Recalculate();
                    alerts.Add(alert);
                    if (name == "jump") Find.WorldSelector.Select(f.A, false);
                }
                if (name is "map" or "debug" or "300")
                {
                    var pirate = name == "map" ? Find.FactionManager.AllFactionsListForReading.FirstOrDefault(Camps.Eligible) : null;
                    var camp = f.Party(LWPartyDefOf.LW_WarBand, Camps.Camp, f.Far, pirate);
                    camp.Tile = name == "map" ? NearbyCamp(f.A.Tile) : f.B.Tile;
                    if (name == "map")
                    {
                        camp.strength = 100f;
                        Find.WorldSelector.Select(camp, false);
                        // One raiding party beside the band (the camp tile's neighbour), so the default shot and
                        // the legend carry both kinds without the smallraid opt-in.
                        f.Party(LWPartyDefOf.LW_RaidingParty, faction: camp.Faction, tile: NorthHops(f.A.Tile, 5));
                    }
                    f.Party(LWPartyDefOf.LW_WarBand, Camps.ClearCamp).Tile = Find.CurrentMap.Tile;
                    f.Records(f.B);
                }
                if (name is "jump" or "300")
                    for (int i = 1; i < (name == "300" ? 300 : 40); i++)
                        f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far);
                if (name is "map" or "jump") flight = f.Flight("TravellingTransporters", PlanetLayer.Selected);
                if (name == "map")
                {
                    ((TravellingTransporters)flight).destinationTile = Find.CurrentMap.Tile;
                    AccessTools.Field(flight.GetType(), "traveledPct").SetValue(flight, .5f);
                }
                if (name == "orbit")
                {
                    var orbit = Find.WorldGrid.PlanetLayers.Values.OfType<OrbitLayer>().First();
                    if (!f.TryProjectedPair(orbit, out _, out _))
                    {
                        // On a coarse orbit layer every fixture tile can project onto one orbit tile, so no
                        // flight can be staged — skip loudly, never a misleading FAIL or silent pass.
                        Log.Message($"[LivingWorld:ui] movement-orbit: SKIP every fixture tile projects onto one {orbit.Def.defName} tile on this world - no flight can be staged, step skipped");
                        f.Dispose();
                        f = null;
                        ReadyWithoutRowRepaint();
                        return;
                    }
                    focus = flight = f.Flight("Gravship", orbit);
                    PlanetLayer.Selected = flight.Tile.Layer;
                    BuildTourWorld();
                }
                WorldOverlay.ApplyMode(settings, Mode, null, true);
            }
            else if (name != "prepared") focus = oldParty;
            else Require(LivingWorldComponent.Instance.preparedForRemoval && !WorldOverlay.ButtonVisible, "unprepared");
            Find.WorldCameraDriver.ResetAltitude();
            Find.WorldCameraDriver.JumpTo(focus?.DrawPos ?? Find.CurrentMap.Parent.DrawPos);
            var layer = MovementChecks.Layer();
            Require(layer != null, $"movement-{name} fixture established but Surface movement layer missing");
            if (name == "menu")
            {
                var entries = WorldOverlay.MenuEntries();
                Require(entries.Last().ticked && entries.Count(x => x.ticked) == 1, "menu check");
                var options = WorldOverlay.MenuOptions();
                Require(options.Last().Label.Contains(WorldOverlay.ModeLabel(Mode).CapitalizeFirst()), "movement label");
                menu = new FloatMenu(options) { vanishIfMouseDistant = false };
                Find.WindowStack.Add(menu);
            }
            ExpectTraceRepaint(layer, rows => name == "prepared" ? rows.Count == 0 : rows.Contains(WorldOverlay.ModeLabel(Mode).CapitalizeFirst()));
            ObserveMovement(layer, name, focus, flight, f, menu, letter, alert, savedStatus);
        }
        nextFrame = Stage;
    }

    private static void BuildTourWorld()
    {
        // Initialise all visible layers together. Some renderers (e.g. clouds)
        // need materials prepared before their first Render call.
        var timer = Stopwatch.StartNew();
        Find.World.renderer.RegenerateAllLayersNow();
        // Exclude only the synchronous terrain/material build. Keep the 60 s deadline for the actual scene.
        nextAt += (float)timer.Elapsed.TotalSeconds;
        Log.Message($"[LivingWorld:movement] generated world layers in {timer.ElapsedMilliseconds} ms");
    }

    private static Action<WorldDrawLayer_LWMovement, IReadOnlyList<string>, Rect> movementObserver;
    private static void ObserveMovement(WorldDrawLayer_LWMovement layer, string name, WorldObject focus, WorldObject flight, Fixture f, FloatMenu menu, Letter letter, Alert alert, MovementStatus savedStatus)
    {
        // audit-debug drives the same checks as movement-debug under its own manifest name.
        int observedStep = step;
        int phase = 0, last = -1;
        jumpParked = false;
        jumpPhase0Tries = 0;
        jumpPhase3Tries = 0;
        jumpPhase4Set = 0;
        jumpPhase5Tries = 0;
        long before = layer.Geometry.Builds;
        var s = layer.Snapshot;
        var harmony = new Harmony("urekd.livingworld.test.uitour");
        var root = AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI));
        if (!Harmony.GetPatchInfo(root).Postfixes.Any(p => p.PatchMethod.Name == nameof(MovementFrameEnd)))
            harmony.Patch(root, postfix: new HarmonyMethod(typeof(UiTour), nameof(MovementFrameEnd)));
        int settled = 0, verified = -1;
        long paintedRevision = -1;
        long ordinary = layer.PublicSubmissions, diagnostics = layer.DebugSubmissions;
        long hiddenSamples = 0;
        MovementClick stale = default;
        int previousFrame = -1;
        int orbitFrameProbe = 0, orbitGateProbe = 0, orbitHeaderTries = 0;
        int keyToggleTries = 0;
        bool keyScrolled = false;
        bool orbitSampleBound = false;
        int initialErrors = AutoTest.ErrorCount;
        int expectedTick = Find.TickManager.TicksGame;
        endMovementFrame = () =>
        {
            if (previousFrame == Time.frameCount) return;
            previousFrame = Time.frameCount;
            if (Find.TickManager.TicksGame != expectedTick || AutoTest.ErrorCount != initialErrors)
            {
                endMovementFrame = null;
                nextFrame = () => throw new InvalidOperationException("Movement tour tick drift or logged error");
                return;
            }
            int initialPhase = phase;
            if (name == "orbit" && waitingForRepaint && ++orbitFrameProbe % 20 == 1)
                Log.Message($"[LivingWorld:movement] orbit frame={previousFrame} paintedFrame={s.Legend.PaintedFrame} rev={s.Legend.PaintedRevision}/{s.Revision} viewActive={WorldDrawLayer_LWMovement.ViewActive} layer={PlanetLayer.Selected?.Def.defName} visible={PlanetLayer.Selected?.Visible}");
            // Dispatch test input after the real world GUI and window stack finish painting.
            if (s.Legend.PaintedFrame == Time.frameCount)
            {
                measure?.RepeatWidgets(s);
                movementObserver?.Invoke(layer, s.Legend.VisibleRows, s.Legend.Panel);
            }
            bool active = WorldDrawLayer_LWMovement.ViewActive;
            if (!waitingForRepaint)
                Require(active && (name == "prepared" || verified == Time.frameCount) && paintedRevision == s.Revision, $"movement-{name} scene lost during dwell");
            if (name == "debug" && phase is >= 9 and <= 11 && !WorldRendererUtility.WorldSelected && last != Time.frameCount)
            {
                Require(s.Legend.PaintedFrame < 0 && s.Legend.Panel.width == 0 && s.Samples == hiddenSamples, "hidden hits or sampling");
                if (phase == 9) Prefs.DevMode = false;
                else
                {
                    Require(!s.ShowDebug && s.DebugEntries.Count == 0, "hidden DevMode revocation");
                    if (phase == 10) Prefs.DevMode = true;
                    else Require(CameraJumper.TryShowWorld(), "world did not reopen");
                }
                phase++;
            }
            if (waitingForRepaint && phase != initialPhase)
            {
                nextAt = Time.realtimeSinceStartup + RepaintTimeout;
                Log.Message($"[LivingWorld:movement] {steps[step].name} frame={previousFrame} phase={initialPhase}->{phase}");
            }
            if (!active) return;
            if (name == "prepared")
            {
                Require(WorldOverlay.Mode == WorldOverlayMode.Off && !WorldOverlay.ButtonVisible &&
                    s.Samples == 0 && s.Entries.Count == 0 && s.DebugEntries.Count == 0 && layer.Uploads == 0 &&
                    layer.PublicSubmissions + layer.DebugSubmissions == 0 && s.Legend.PaintedFrame < 0, "prepared output");
                verified = Time.frameCount;
                paintedRevision = s.Revision;
                if (++settled >= 3) TraceRepaint(layer, Array.Empty<string>());
            }
            if (name == "debug" && phase == 8 && last != Time.frameCount && WorldOverlay.Mode == WorldOverlayMode.Off)
            {
                Require(!layer.DebugDrawn && !s.ShowDebug && s.Legend.PaintedFrame != Time.frameCount, "mode revocation");
                Require(layer.DebugSubmissions == diagnostics, "debug submitted after mode exit");
                WorldOverlay.ApplyMode(LivingWorldMod.Stored, Mode, null, true);
            }
            measure?.EndFrame(layer);
        };
        if (name == "300") measure = new CostTrace(f, layer);
        movementObserver = (actual, rows, panel) =>
        {
            if (layer != actual || last == Time.frameCount || PlanetLayer.Selected != focus.Tile.Layer || step != observedStep) return;
            last = Time.frameCount;
            long publicDelta = layer.PublicSubmissions - ordinary, debugDelta = layer.DebugSubmissions - diagnostics;
            (ordinary, diagnostics) = (layer.PublicSubmissions, layer.DebugSubmissions);
            if (name == "orbit" && waitingForRepaint && ++orbitGateProbe % 20 == 1)
            {
                var probeGate = s.ReadGate(PlanetLayer.Selected, true);
                Vector2 probeUi = GenWorldUI.WorldToUIPosition(focus.DrawPos);
                float probeOff = (probeUi - new Vector2(UI.screenWidth, UI.screenHeight) / 2).magnitude;
                Log.Message($"[LivingWorld:movement] orbit gates frame={last} rows={rows.Count} gateActive={probeGate.Active} current={s.Current(probeGate)} centredOff={probeOff:0.#} trans={ExpandableWorldObjectsUtility.TransitionPct(focus):0.##} focusIdx={s.IndexOf(focus, false)} expanded={LegendExpanded(layer)?.ToString() ?? "null"} pubDrawn={layer.PublicDrawn} pubDelta={publicDelta} pubSub={layer.PublicSubmissions}");
            }
            if (rows.Count == 0 || s.Legend.PaintedFrame != last) return;
            var gate = s.ReadGate(PlanetLayer.Selected, true);
            Require(s.Current(gate) && s.Legend.PaintedRevision == s.Revision && rows.Contains(WorldOverlay.ModeLabel(Mode).CapitalizeFirst()),
                "wrong painted snapshot");
            var batches = layer.Geometry.Batches;
            Require(publicDelta == batches.Count(b => !b.Debug) && debugDelta == batches.Count(b => b.Debug)
                && layer.PublicDrawn == (publicDelta > 0) && layer.DebugDrawn == (debugDelta > 0), $"wrong submitted passes {publicDelta}+{debugDelta}");
            if (letter != null)
                Require(Find.LetterStack.LettersListForReading.Contains(letter) && alert.Active && Find.Alerts.AlertsHeight > 0
                    && !Find.WorldRoutePlanner.Active && panel.xMax <= UI.screenWidth - Alert.Width, "panel covers or activated world controls");
            // The orbit layer draws no public geometry by design (the orbit case requires the subject's public
            // ring absent), so the "public pass drawn" precondition exempts the orbit step only.
            if (name != "debug" && (s.IndexOf(focus, false) < 0 || (name != "orbit" && !layer.PublicDrawn) || rows.Count == 0)) return;
            if (name != "debug" && name != "300" && s.ShowDebug) throw new InvalidOperationException("unexpected debug output");
            switch (name)
            {
                case "menu":
                    if (!menu.IsOpen) return;
                    break;
                case "map":
                    if (s.IndexOf(flight, false) < 0 || s.ShowDebug || ExpandableWorldObjectsUtility.TransitionPct(focus) <= 0) return;
                    var driver = Find.WorldCameraDriver;
                    if (phase == 0)
                    {
                        before = layer.Geometry.Builds;
                        driver.altitude = 220;
                        AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude").SetValue(driver, driver.altitude);
                        driver.ApplyMapPositionToGameObject();
                        phase = 1;
                        return;
                    }
                    if (phase == 1)
                    {
                        if (layer.Geometry.Builds <= before) return;
                        driver.ResetAltitude();
                        driver.ApplyMapPositionToGameObject();
                        phase = 2;
                        return;
                    }
                    if (layer.Geometry.Builds < before + 2) return;
                    if (Math.Abs(Find.WorldCameraDriver.altitude - 160) > .1f || ExpandableWorldObjectsUtility.TransitionPct(focus) < .99f) return;
                    if (phase == 2)
                    {
                        if (!Centred(focus)) return;
                        var ring = layer.Geometry.Ranges.Single(r => !r.Debug && r.Row == s.IndexOf(focus, false));
                        Require(ring.MarkerVertices == 0, "the public ring is retired (v0.5 relation markers)");
                        Log.Message($"[LivingWorld:movement] default altitude no public ring builds={layer.Geometry.Builds-before}");
                        // After the centred zoom check, frame the formation left of the inset legend.
                        driver.JumpTo(Vector3.Slerp(focus.DrawPos, Find.CurrentMap.Parent.DrawPos, .72f));
                        phase++;
                        return;
                    }
                    var viewport = new Rect(50, 95, panel.xMin - 100, UI.screenHeight - 225);
                    foreach (var obj in f.Groups)
                        Require(viewport.Contains(GenWorldUI.WorldToUIPosition(obj.DrawPos)), $"offscreen map subject {obj.ID}");
                    foreach (var group in f.Groups.OfType<WorldParty>().Where(p => Camps.IsCamp(p) || Camps.IsClearing(p)))
                        Require(!s.Entries[s.IndexOf(group, false)].Destination.Valid, "private camp destination");
                    // The two-tier key: pin the style, require the group list plus the two mark rows collapsed, then
                    // the exact painted prefix of the whole list once the toggle stands open; the shot catches collapsed.
                    string[] fullKeys = { "LW_Movement_Key_GOrders", "LW_Movement_Key_OrderOut", "LW_Movement_Key_OrderIn", "LW_Movement_Key_GRelations", "LW_Movement_Key_MarkFriendly", "LW_Movement_Key_MarkFriendlyInfo", "LW_Movement_Key_MarkEnemy", "LW_Movement_Key_MarkEnemyInfo", "LW_Movement_Key_MarkUnknown", "LW_Movement_Key_GMarks", "LW_Movement_Key_Ribbon", "LW_Movement_Key_OldBattle", "LW_Movement_Key_Labels", "LW_Movement_Key_Scar", "LW_Movement_Key_Outpost", "LW_Movement_Key_PodReceipt", "LW_Movement_Key_Meeting", "LW_Movement_Key_GExamples", "LW_Movement_Key_Example", "LW_Movement_Key_GTracks", "LW_Movement_Key_Track" };
                    string[] markKeys = { "LW_Movement_Key_MarkFriendly", "LW_Movement_Key_MarkEnemy" };
                    string Key(string key) => key.Translate().Resolve();
                    var groups = new List<string>();
                    for (int i = 0; i < s.Entries.Count;)
                    {
                        int n = 1;
                        while (i + n < s.Entries.Count && s.Entries[i + n].Kind == s.Entries[i].Kind) n++;
                        groups.Add("LW_Movement_Count".Translate(Key("LW_Movement_Kind_" + s.Entries[i].Kind), n).Resolve());
                        i += n;
                    }
                    var marks = Array.ConvertAll(markKeys, Key);
                    int head = s.Legend.Toggle.width > 0 ? 2 : 1; // the title, then the dev toggle when it shows
                    if (phase == 3)
                    {
                        if (LivingWorldMod.Stored.relationMarks != RelationMarkStyle.Badges)
                        {
                            LivingWorldMod.Stored.relationMarks = RelationMarkStyle.Badges;
                            return; // the recompose lands on a later frame
                        }
                        Require(groups.Count > 0, "movement-map: the fixture staged no group rows to keep");
                        Require(!s.Legend.KeyExpanded && s.Legend.KeyToggle.width > 0 &&
                            rows.Skip(head).SequenceEqual(groups.Concat(marks)),
                            $"movement-map: collapsed must keep every group row plus the two marks: {string.Join(" | ", rows.Skip(head))}");
                        phase = 4;
                    }
                    if (phase is >= 4 and <= 5)
                    {
                        // Hold readiness until the cycle ends, so the shot never catches the open key mid-sequence.
                        nextFrame = () => { };
                        bool wantExpanded = phase == 4;
                        if (s.Legend.KeyExpanded != wantExpanded)
                        {
                            Require(++keyToggleTries <= 30 && s.Legend.KeyToggle.width > 0, $"key toggle phase {phase}: expanded={s.Legend.KeyExpanded} want={wantExpanded}");
                            LegendPress(layer, s.Legend.KeyToggle.center);
                            return;
                        }
                        if (wantExpanded)
                        {
                            // The window clips the long list: require the exact painted prefix of groups + whole key, then its end after the wheel.
                            string[] full = Array.ConvertAll(fullKeys, Key);
                            var want = groups.Concat(full).ToArray();
                            int shown = rows.Count - head;
                            if (!keyScrolled)
                            {
                                Require(shown > 0 && shown < want.Length && rows.Skip(head).SequenceEqual(want.Take(shown)),
                                    $"movement-map: the open key is not the exact prefix: {string.Join(" | ", rows.Skip(head))}");
                                // 17 lines fit at 1280x720: up to seven kinds of group leave room for the relations rows, more push them down.
                                int need = Math.Min(groups.Count + Array.IndexOf(full, Key("LW_Movement_Key_MarkUnknown")) + 1, 17 - head);
                                Require(shown >= need, $"movement-map: the open key stops before the relations rows: {shown} of {want.Length}, " +
                                    $"{need} needed under {groups.Count} kinds of group: {string.Join(" | ", groups)}");
                                keyScrolled = true;
                                keyToggleTries = 0;
                                LegendPress(layer, panel.center, EventType.ScrollWheel, 100); // InputAt would be held by the press on the key button
                                return;
                            }
                            if (!rows.Skip(head).SequenceEqual(want.Skip(want.Length - shown)))
                            {
                                Require(++keyToggleTries <= 30, $"movement-map: the wheel does not reach the end of the open key: {string.Join(" | ", rows.Skip(head))}");
                                return;
                            }
                        }
                        keyToggleTries = 0;
                        phase++;
                    }
                    break;
                case "jump":
                    if (!MovementJumpCheck(layer, focus, flight, f.A, panel, ref phase)) return;
                    break;
                case "debug":
                    if (!MovementDebugCheck(layer, rows, f, ref phase, ref hiddenSamples, ref stale)) return;
                    break;
                case "300":
                    if (!measure.Ready || !layer.DebugDrawn || !s.ShowDebug) return;
                    measure.CheckSubjects(s, layer.Geometry);
                    if (phase == 0)
                    {
                        InputAt(s.Legend.Header(MovementKind.Merchants).center);
                        phase++;
                        return;
                    }
                    Require(s.Legend.VisibleRows.Count > 10, "final merchant list collapsed");
                    break;
                case "orbit":
                case "upgrade":
                case "reopen":
                    if (!Centred(focus)) return;
                    var kind = name == "orbit" ? MovementKind.Gravship : MovementKind.Visitors;
                    var status = name == "orbit" ? MovementStatus.Airborne : savedStatus;
                    int index = s.IndexOf(focus, false);
                    var entry = s.Entries[index];
                    if (name == "orbit")
                    {
                        // Judge the orbital subject only from a fresh sample: the painted snapshot must postdate
                        // the first paint that already bound the entry to the flight's interpolated position.
                        bool matched = entry.Position == focus.DrawPos;
                        if (!orbitSampleBound || !matched) { orbitSampleBound = matched; return; }
                    }
                    // A flight row anchors at the tile under its interpolated position, which can differ from the
                    // reported tile; a WorldParty row anchors at its reported tile.
                    Require(!s.ShowDebug && debugDelta == 0 && entry.Position == focus.DrawPos
                        && (name == "orbit"
                            ? entry.Anchor.Valid && entry.Anchor.Layer == PlanetLayer.Selected
                                && (uint)entry.Anchor.tileId < PlanetLayer.Selected.TilesCount
                            : entry.Anchor == focus.Tile)
                        && entry.Kind == kind && entry.Status == status
                        && !layer.Geometry.Ranges.Any(r => !r.Debug && r.Row == index && r.MarkerVertices > 0) // no public ring
                        && s.Entries.All(e => e.Anchor.Layer == PlanetLayer.Selected),
                        $"wrong saved or orbital subject dbg={s.ShowDebug} dd={debugDelta} pos={entry.Position == focus.DrawPos} anch={entry.Anchor} tile={focus.Tile} kind={entry.Kind == kind} stat={entry.Status == status} ring={layer.Geometry.Ranges.Any(r => !r.Debug && r.Row == index && r.MarkerVertices > 0)} layAll={s.Entries.All(e => e.Anchor.Layer == PlanetLayer.Selected)}");
                    if (name == "orbit")
                        Require(f.Groups.Where(o => o != flight).All(o => s.IndexOf(o, false) < 0), "Surface group on Orbit");
                    if (phase == 0)
                    {
                        var header = s.Legend.Header(kind);
                        if (name == "orbit")
                        {
                            // The header is pressable only inside the painted hit window; scroll it into view and
                            // keep pressing through the production handler until the group expands.
                            if (header.width <= 0)
                            {
                                Require(++orbitHeaderTries <= 40, $"group header never pressable; kind={kind} rows={rows.Count} offset={LegendOffset(layer)} limit={s.Legend.Limit}");
                                InputAt(s.Legend.Panel.center, EventType.ScrollWheel, 3);
                                return;
                            }
                            LegendPress(layer, header.center);
                            Require(LegendExpanded(layer) == kind, $"header press did not expand {kind}; expanded={LegendExpanded(layer)} rows={rows.Count}");
                        }
                        else
                        {
                            InputAt(header.center);
                        }
                        phase++;
                        return;
                    }
                    int ordinal = s.Entries.Take(index + 1).Count(e => e.Kind == kind);
                    string label = "LW_Movement_Row".Translate(("LW_Movement_Kind_" + kind).Translate().Resolve(), ordinal,
                        ("LW_Movement_Status_" + status).Translate().Resolve()).Resolve();
                    Require(s.Legend.Jump(index).width > 0 && rows.Contains(label), "missing displayed group status");
                    break;
            }
            verified = last;
            if (waitingForRepaint) paintedRevision = s.Revision;
            if (ExpectsTraceRepaint(layer))
                Log.Message($"[LivingWorld:movement] {name} frame={last} layer={PlanetLayer.Selected.Def.defName} revision={s.Revision} public={layer.PublicSubmissions} debug={layer.DebugSubmissions} rows={string.Join(" | ", rows)}");
            TraceRepaint(layer, rows);
        };
    }
    private static void InputAt(Vector2 point, EventType type = EventType.MouseDown, float scroll = 0, bool used = true, int button = 0)
    {
        // The 1.7 GUI backend recomputes Event.mousePosition from its physical
        // coordinates on every group push/pop, including before the letter buttons.
        var backend = UnityStubs.Gui.GuiBackend.Current;
        var mouse = AccessTools.Field(backend.GetType(), "physMouse");
        var previous = mouse.GetValue(backend);
        var screen = GUIUtility.GUIToScreenPoint(point);
        var old = Event.current;
        try
        {
            mouse.SetValue(backend, Activator.CreateInstance(mouse.FieldType, screen.x, screen.y));
            Event.current = new Event { type = type, rawType = type, mousePosition = point, button = button, clickCount = 1, delta = new Vector2(0, scroll) };
            Find.WorldInterface.WorldInterfaceOnGUI();
            Require((Event.current.mousePosition - point).magnitude < 1 && (Event.current.type == EventType.Used) == used,
                $"input {type} at {point} button={button} became {Event.current.type} at {Event.current.mousePosition}, " +
                $"windows={Find.WindowStack.GetWindowAt(point)}/{Find.WindowStack.GetWindowAt(UI.MousePositionOnUIInverted)}");
            Find.Alerts.AlertsReadoutOnGUI();
            if (used)
            {
                Find.WorldInterface.HandleLowPriorityInput();
                Find.WorldCameraDriver.WorldCameraDriverOnGUI();
            }
        }
        finally
        {
            Event.current = old;
            mouse.SetValue(backend, previous);
        }
    }

    // Place the band north of the merchants, clear of the lower-left inspect pane.
    private static PlanetTile NearbyCamp(PlanetTile start) => NorthHops(start, 6);

    /// <summary>Walk n north-biased reachable hops from start (the tour's deterministic neighbour pick).</summary>
    private static PlanetTile NorthHops(PlanetTile start, int hops)
    {
        var tile = start;
        var neighbours = new List<PlanetTile>();
        for (int i = 0; i < hops; i++)
        {
            tile.Layer.GetTileNeighbors(tile, neighbours);
            tile = neighbours.Where(t => Find.WorldReachability.CanReach(start, t))
                .MaxBy(t => Find.WorldGrid.LongLatOf(t).y);
        }
        return tile;
    }

    private static bool Centred(WorldObject obj) =>
        (GenWorldUI.WorldToUIPosition(obj.DrawPos) - new Vector2(UI.screenWidth, UI.screenHeight) / 2).magnitude < 4;

    private static bool jumpParked; // the jump step has moved the pointer off the windows
    private static int jumpDiag, jumpPhase0Tries, jumpPhase3Tries, jumpPhase4Set, jumpPhase5Tries;

    // Private legend internals for the tour's own diagnostics (offset + the Covered gate of the wheel handler).
    private static int LegendOffset(WorldDrawLayer_LWMovement layer)
    {
        var legend = layer.Snapshot.Legend;
        return (int)(AccessTools.Property(typeof(MovementLegend), "Offset")?.GetValue(legend) ?? 0);
    }

    private static MovementKind? LegendExpanded(WorldDrawLayer_LWMovement layer)
        => (MovementKind?)AccessTools.Field(typeof(MovementLegend), "expanded")?.GetValue(layer.Snapshot.Legend);

    // The headless/lavapipe GUI backend drops synthetic MouseDown presses aimed at the legend (runs 4-14:
    // wheels land in phase 1 but no press ever toggled, while the same rects hit-test fine). Drive the
    // production input handler directly with a real Unity event so the step still asserts the mod's own
    // toggle/jump logic and its Covered/Panel gates - only Unity's event routing is bypassed.
    private static void LegendPress(WorldDrawLayer_LWMovement layer, Vector2 point, EventType type = EventType.MouseDown, float scroll = 0)
    {
        var input = AccessTools.Method(typeof(MovementLegend), "Input", new[] { typeof(MovementOverlay) });
        Require(input != null, "MovementLegend.Input missing");
        var old = Event.current;
        try
        {
            Event.current = new Event { type = type, rawType = type, mousePosition = point, button = 0, clickCount = 1, delta = new Vector2(0, scroll) };
            input.Invoke(layer.Snapshot.Legend, new object[] { layer.Snapshot });
        }
        finally { Event.current = old; }
    }

    private static bool MovementJumpCheck(WorldDrawLayer_LWMovement layer, WorldObject focus, WorldObject flight, Settlement selected, Rect panel, ref int phase)
    {
        var list = layer.Snapshot.Legend;
        var driver = Find.WorldCameraDriver;
        var selector = Find.WorldSelector;
        // The legend takes no input while the pointer rests on a window, and the step before may have left it anywhere.
        if (Find.WindowStack.GetWindowAt(UI.MousePositionOnUIInverted) is { } covering)
        {
            tourPendingReason = $"the pointer at {UI.MousePositionOnUIInverted} resting on {covering.GetType().Name} {covering.windowRect}";
            if (!jumpParked)
            {
                jumpParked = true;
                ParkMouseForShot();
            }
            return false;
        }
        tourPendingReason = null;
        Require(selector.SingleSelectedObject == selected && !Find.WorldInterface.inspectPane.windowRect.Overlaps(panel), "selection or inspect overlap");
        int target = layer.Snapshot.IndexOf(focus, false);
        if (phase == 0)
        {
            // Accordion open: click the Merchants header until the toggle lands (synthetic presses can be
            // dropped by the window-stack routing on a software renderer; retry, never skip the assertion).
            if (LegendExpanded(layer) == MovementKind.Merchants)
            {
                phase++;
                return false;
            }
            Require(jumpPhase0Tries++ < 30, $"Merchants header click never expanded; expanded={LegendExpanded(layer)} headW={list.Header(MovementKind.Merchants).width}");
            LegendPress(layer, list.Header(MovementKind.Merchants).center);
            return false;
        }
        if (phase == 1)
        {
            Vector2 point = list.Jump(target).center;
            Require(panel.Contains(point), "jump offscreen");
            var outside = new Vector2(UI.screenWidth / 2f, UI.screenHeight / 2f);
            var padding = panel.position + Vector2.one;
            InputAt(padding);
            InputAt(outside, EventType.MouseUp, used:false, button:1);
            InputAt(outside, EventType.MouseDrag);
            var blocker = new FloatMenu(WorldOverlay.MenuOptions()) { vanishIfMouseDistant = false };
            Find.WindowStack.Add(blocker);
            try
            {
                blocker.windowRect = new Rect(point - Vector2.one * 10, blocker.InitialSize);
                Require(Find.WindowStack.GetWindowAt(point) == blocker, "overlap");
                var rotation = driver.sphereRotation;
                InputAt(point, EventType.MouseUp, used:false);
                InputAt(point, used:false);
                Require(driver.sphereRotation == rotation, "covered jump");
            }
            finally { blocker.Close(false); }
            InputAt(outside, EventType.MouseDrag, used:false);
            InputAt(outside, EventType.MouseUp, used:false);
            float altitude = driver.altitude;
            var windows = Find.WindowStack.Count;
            var corner = panel.max - Vector2.one;
            foreach (int button in new[] { 0, 1 })
            {
                InputAt(corner, button:button);
                InputAt(corner, EventType.MouseUp, button:button);
            }
            Require(Find.WindowStack.Count == windows && !Find.WorldRoutePlanner.Active, "world action beneath list");
            InputAt(panel.center, EventType.ScrollWheel, 3);
            Require(list.Offset > 0 && !selector.dragBox.active && selector.SingleSelectedObject == selected && driver.altitude == altitude, "input leak");
            InputAt(panel.center, EventType.ScrollWheel, -30);
            driver.JumpTo(flight.DrawPos);
            phase++;
            return false;
        }
        if (phase == 2)
        {
            if (Centred(focus)) return false;
            InputAt(list.Jump(target).center);
            phase++;
            return false;
        }
        if (phase == 3)
        {
            if (!Centred(focus)) return false;
            // Accordion close: the same header click collapses the open group; retry until it lands.
            if (LegendExpanded(layer) == null)
            {
                phase++;
                return false;
            }
            Require(jumpPhase3Tries++ < 30, $"Merchants header click never collapsed; expanded={LegendExpanded(layer)} headW={list.Header(MovementKind.Merchants).width}");
            LegendPress(layer, list.Header(MovementKind.Merchants).center);
            return false;
        }
        if (phase == 4)
        {
            // Open the flight's own group through the production toggle: the v0.4 blind Header(Pods) click
            // assumed every header was visible at offset 0, but the v0.5 accordion keeps one kind open and
            // windows the hit-tested rows (runs 4-13 proved the synthetic reach never landed on this harness).
            if (LegendExpanded(layer) == MovementKind.Pods)
            {
                int flightRow = layer.Snapshot.IndexOf(flight, false);
                Require(flightRow >= 0 && list.Jump(flightRow).width > 0,
                    $"Pods group open did not draw the flight row; rows={string.Join("|", layer.Snapshot.Legend.VisibleRows.Take(8))}");
                phase++;
                return false;
            }
            var podsHeader = list.Header(MovementKind.Pods);
            Require(podsHeader.width > 0 && jumpPhase4Set++ < 30,
                $"Pods header never pressable; expanded={LegendExpanded(layer)} headW={podsHeader.width} rows={string.Join("|", layer.Snapshot.Legend.VisibleRows.Take(8))}");
            LegendPress(layer, podsHeader.center);
            return false;
        }
        if (phase == 5)
        {
            // The Jump affordance itself: click the flight row's button until the camera centres on it.
            int jumpTarget = layer.Snapshot.IndexOf(flight, false);
            Require(jumpTarget >= 0, "flight party missing from movement snapshot");
            if (Centred(flight))
            {
                phase++;
                return false;
            }
            Require(jumpPhase5Tries++ < 30, $"Jump click never centred the flight; jumpW={list.Jump(jumpTarget).width} offset={LegendOffset(layer)}");
            var jumpRect = list.Jump(jumpTarget);
            if (jumpRect.width > 0) LegendPress(layer, jumpRect.center);
            else InputAt(panel.center, EventType.ScrollWheel, 3);
            return false;
        }
        if (phase >= 6)
        {
            // The jumped party keeps moving; on a slow software renderer the camera can lag a moving
            // target by more than the 4 px tolerance between sparse legend draws. Report the split so a
            // timeout says which half failed instead of burning the whole repaint grace blind.
            Vector2 ui = GenWorldUI.WorldToUIPosition(flight.DrawPos);
            float off = (ui - new Vector2(UI.screenWidth, UI.screenHeight) / 2).magnitude;
            bool sel = selector.SingleSelectedObject == selected;
            if ((!Centred(flight) || !sel || panel.Contains(ui)) && ++jumpDiag % 60 == 1)
                Log.Message($"[LivingWorld:movement] jump phase6 diag off={off:0.#} sel={sel} panelHas={panel.Contains(ui)} rows={layer.Snapshot.Legend.VisibleRows.Count} jumpBtn={layer.Snapshot.Legend.Jump(layer.Snapshot.IndexOf(flight, false)).width:0.#}");
            return Centred(flight) && sel && !panel.Contains(ui);
        }
        return false;
    }

    private static bool MovementDebugCheck(WorldDrawLayer_LWMovement layer, IReadOnlyList<string> rows, Fixture f,
        ref int phase, ref long hiddenSamples, ref MovementClick stale)
    {
        var s = layer.Snapshot;
        var legend = s.Legend;
        void Toggle()
        {
            var point = legend.Toggle.center;
            Require(legend.Toggle.width > 0, "missing debug toggle");
            InputAt(point);
            InputAt(point, EventType.MouseUp); // No Render or new rows between press and release.
            InputAt(point, EventType.MouseDrag, used:false);
        }
        void Disarmed()
        {
            Require(!s.ShowDebug && !layer.DebugDrawn && layer.PublicDrawn && s.DebugEntries.Count == 0 &&
                rows.All(t => !t.Contains("[DEBUG]") || Prefs.DevMode && t == "LW_Movement_DebugToggle".Translate().Resolve()),
                "diagnostic output while disarmed");
        }
        int CheckDiagnostics(bool suppressed)
        {
            Require(s.ShowDebug && layer.DebugDrawn && layer.PublicDrawn != suppressed, "diagnostic pass missing");
            var ranges = layer.Geometry.Ranges;
            foreach (var party in f.Groups.OfType<WorldParty>().Where(p => Camps.IsCamp(p) || Camps.IsClearing(p)))
            {
                int i = s.IndexOf(party, true);
                var row = s.DebugEntries[i];
                var range = ranges.Single(r => r.Debug && r.Row == i);
                Require(row.Detail.HasFlag(MovementDetail.Intent) && row.Destination == (Camps.IsCamp(party) ? f.Far.Tile : f.B.Tile) &&
                    row.Detail.HasFlag(MovementDetail.Suppressed) == suppressed && (range.MarkerVertices > 0) == suppressed &&
                    range.DashCount > 0 && range.DotVertices == 4, "wrong camp or clearing geometry");
                if (!suppressed) Require(!s.Entries[s.IndexOf(party, false)].Destination.Valid, "ordinary camp intent");
            }
            foreach (var envoy in f.Groups.OfType<WorldParty>().Where(p => p.kind == LWPartyDefOf.LW_Envoy))
            {
                Require(!envoy.PublicGoal && !envoy.GetInspectString().Contains(f.B.Label)
                    && s.DebugEntries[s.IndexOf(envoy, true)].Destination == f.B.Tile, "private envoy disclosure");
                if (!suppressed) Require(!s.Entries[s.IndexOf(envoy, false)].Destination.Valid, "ordinary envoy intent");
            }
            int source = Enumerable.Range(0, s.DebugEntries.Count).Single(i => s.DebugEntries[i].Kind == MovementKind.PendingRevenge);
            var pending = s.DebugEntries[source];
            Require(pending.Anchor == f.B.Tile && pending.RecordTick == Find.TickManager.TicksGame + 111 &&
                ranges.Any(r => r.Debug && r.Row == source && r.MarkerVertices > 0 && r.DashCount == 0 && r.DotVertices == 0)
                && s.DebugEntries.Any(e => e.Kind == MovementKind.PendingRefugees && !e.Anchor.Valid &&
                    e.Detail.HasFlag(MovementDetail.Unlocated)), "pending sources");
            return source;
        }
        switch (phase)
        {
            case 0:
                Disarmed();
                Toggle();
                phase++;
                return false;
            case 1:
            case 13:
                int source = CheckDiagnostics(false);
                Require(legend.Panel.yMax <= UI.screenHeight - 164 && legend.Jump(source, true).width > 0 &&
                    rows.Contains("LW_Movement_DebugKey".Translate().Resolve()) &&
                    rows.Contains("LW_Movement_DebugDetail".Translate("LW_Movement_Kind_PendingRevenge".Translate().Resolve()).Resolve()) &&
                    rows.Contains("LW_Movement_DebugDetail".Translate("LW_Movement_CheckTick".Translate(Find.TickManager.TicksGame + 111).Resolve()).Resolve()) &&
                    rows.Contains("LW_Movement_DebugDetail".Translate("LW_Movement_Unlocated".Translate().Resolve()).Resolve()) &&
                    // The diagnostics stand in for the key: no key toggle and no key row may ride along with them.
                    legend.KeyToggle.width <= 0 && !legend.KeyExpanded &&
                    !rows.Contains("LW_Movement_Key_GOrders".Translate().Resolve()),
                    "missing tagged records, obscured source, or a key beside the diagnostics");
                if (phase == 13) return true;
                var point = legend.Jump(source, true).center;
                Require(!Centred(f.B), "source already centred");
                InputAt(point);
                InputAt(point, EventType.MouseUp);
                InputAt(legend.Panel.center, EventType.ScrollWheel, 100);
                phase++;
                return false;
            case 2:
                if (!Centred(f.B)) return false;
                var clear = f.Groups.OfType<WorldParty>().Single(Camps.IsClearing);
                Require(rows.Contains("LW_Movement_DebugDetail".Translate("LW_Movement_Detail_Clearing".Translate().Resolve()).Resolve()),
                    "untagged clearing detail");
                CheckHover(s, legend.Jump(s.IndexOf(clear, true), true));
                DebugViewSettings.drawWorldObjects = false;
                phase++;
                return false;
            case 3:
                CheckDiagnostics(true);
                Require(s.Entries.Count == 0 && s.Count(MovementKind.Merchants) == 0, "suppressed count");
                DebugViewSettings.drawWorldObjects = true;
                phase++;
                return false;
            case 4:
            case 7:
                stale = s.ClickAt(true, CheckDiagnostics(false));
                Require(s.Count(MovementKind.Merchants) > 0 && s.TryResolve(stale, s.ReadGate(PlanetLayer.Selected, true), out _),
                    "no restored public count or live source");
                if (phase == 4) Prefs.DevMode = false;
                else WorldOverlay.ApplyMode(LivingWorldMod.Stored, WorldOverlayMode.Off, null, true);
                Require(!s.TryJump(stale) && !s.ShowDebug && legend.Panel.width == 0, "stale debug jump");
                phase++;
                return false;
            case 5:
                Disarmed();
                Prefs.DevMode = true;
                phase++;
                return false;
            case 6:
            case 8:
            case 12:
                Disarmed();
                Require(Prefs.DevMode && !s.TryJump(stale), "stale handle after re-entry");
                Toggle();
                phase = phase == 8 ? 14 : phase + 1;
                return false;
            case 14:
                stale = s.ClickAt(true, CheckDiagnostics(false));
                hiddenSamples = s.Samples;
                Require(CameraJumper.TryHideWorld(), "world did not close");
                phase = 9;
                return false;
            default:
                return false;
        }
    }

    private static void CheckHover(MovementOverlay s, Rect hit)
    {
        Require(hit.width > 0, "missing diagnostic jump");
        var e = Event.current;
        var original = e.mousePosition;
        try
        {
            e.mousePosition = hit.center;
            var legend = s.Legend;
            for (int i = 0; i < 6; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                legend.Draw(s, legend.Panel.y);
                long after = GC.GetAllocatedBytesForCurrentThread();
                legend.RepeatWidgets(s);
                long widgets = GC.GetAllocatedBytesForCurrentThread() - after;
                if (i >= 3) Require(after - before <= widgets, $"diagnostic hover allocated {after-before} vs widgets {widgets}");
            }
        }
        finally { e.mousePosition = original; }
    }

    private static Action endMovementFrame;
    private static void MovementFrameEnd()
    {
        if (Event.current.type != EventType.Repaint || endMovementFrame == null) return;
        try { endMovementFrame(); }
        catch (Exception e)
        {
            endMovementFrame = null;
            nextFrame = () => throw new InvalidOperationException("Movement frame verification failed", e);
        }
    }

    private static CostTrace measure;
    internal static MovementTimer TimeMovement(bool gui) =>
        measure == null || measure.Ready ? default : new MovementTimer(gui);

    internal readonly struct MovementTimer : IDisposable
    {
        private readonly bool enabled, gui;
        private readonly long start, bytes;
        private readonly ulong random;

        internal MovementTimer(bool gui)
        {
            enabled = true;
            this.gui = gui;
            random = CostTrace.RandomState();
            bytes = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (!enabled) return;
            long elapsed = Stopwatch.GetTimestamp() - start;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (gui)
            {
                measure.GuiTicks += elapsed;
                measure.GuiBytes += allocated;
            }
            else
            {
                measure.RenderTicks += elapsed;
                measure.RenderBytes += allocated;
            }
            if (!gui || Event.current.type == EventType.Repaint)
                Require(random == CostTrace.RandomState(), "movement draw changed Rand");
        }
    }

    private sealed class CostTrace
    {
        private readonly WorldParty[] parties;
        private readonly PlanetTile[] neighbours;
        internal static readonly Func<ulong> RandomState = AccessTools.PropertyGetter(typeof(Rand), "StateCompressed").CreateDelegate<Func<ulong>>();
        private readonly AccessTools.FieldRef<MovementOverlay, double> nextSample = AccessTools.FieldRefAccess<MovementOverlay, double>("nextSample");
        private readonly record struct Sample(int Frame, int Phase, string Cohort, long Render, long Gui, long RenderBytes,
            long GuiBytes, long Widgets, long WidgetBytes, int Ordinary, int Debug, int Vertices, long Uploads, long Builds,
            long Revision, long Samples, double Interval)
        {
            internal long Ticks => Render + Gui;
            internal long Bytes => RenderBytes + GuiBytes;
        }

        private readonly List<Sample> data = new(4096);
        private int phase = 2, warm, changed, sampled, cached, frame = -1;
        private long samples, uploads, ordinary, debug, builds, revision, widgetTicks, widgetBytes;
        private double previousDeadline;
        private bool moving, painted, reported, single, settled;
        private readonly bool software;
        private readonly AccessTools.FieldRef<MovementGeometry, MovementScale> scale =
            AccessTools.FieldRefAccess<MovementGeometry, MovementScale>("scale");
        // The 40-party probe runs beside the fixture; origin/radius come by FieldRef so the check
        // compiles against a build without the position sync.
        private readonly WorldDrawLayer_LWMovement probeLayer;
        private readonly Settlement probeA, probeB;
        private readonly Faction probeFaction;
        private static readonly AccessTools.FieldRef<MovementGeometry, Vector3> geoOrigin =
            AccessTools.FieldRefAccess<MovementGeometry, Vector3>("origin");
        private static readonly AccessTools.FieldRef<MovementGeometry, float> geoRadius =
            AccessTools.FieldRefAccess<MovementGeometry, float>("radius");
        private readonly HashSet<int> changedBatches = new();
        private int publicBefore, debugBefore;
        private long previousDebugUploads;
        internal bool Ready;
        internal long RenderTicks, RenderBytes, GuiTicks, GuiBytes;

        private readonly AccessTools.FieldRef<WorldParty, float> left = AccessTools.FieldRefAccess<WorldParty, float>("costLeft");
        internal CostTrace(Fixture f, WorldDrawLayer_LWMovement layer)
        {
            string renderer = SystemInfo.graphicsDeviceName ?? "";
            software = new[] { "llvmpipe", "lavapipe", "softpipe", "swiftshader" }
                .Any(name => renderer.Contains(name, StringComparison.OrdinalIgnoreCase));
            Log.Message($"[LivingWorld:cost] renderer='{renderer}' timing={(software ? "informational" : "enforced")}");
            parties = f.Groups.OfType<WorldParty>().Where(p => p.kind == LWPartyDefOf.LW_Merchants).ToArray();
            Require(parties.Length == 300, "scale subjects");
            var tiles = new List<PlanetTile> { f.A.Tile };
            neighbours = new PlanetTile[300];
            var adjacent = new List<PlanetTile>();
            for (int i = 0; i < parties.Length; i++)
            {
                var p = parties[i];
                p.Tile = tiles[i];
                if (i == 1) // One genuine short connector, from a neighbour of A.
                {
                    p.destinationId = f.A.ID;
                    p.destinationTile = f.A.Tile;
                }
                p.Tile.Layer.GetTileNeighbors(p.Tile, adjacent);
                foreach (var t in adjacent)
                    if (t != f.Far.Tile && !tiles.Contains(t) && Find.WorldReachability.CanReach(p.Tile, t)) tiles.Add(t);
                neighbours[i] = adjacent.First(t => Find.WorldReachability.CanReach(p.Tile, t));
                AccessTools.Field(typeof(WorldParty), "nextTile").SetValue(p, neighbours[i]);
                AccessTools.Field(typeof(WorldParty), "costTotal").SetValue(p, 1f);
                left(p) = .75f;
            }
            var snapshot = layer.Snapshot;
            (samples, builds, uploads, ordinary, debug, revision) =
                (snapshot.Samples, layer.Geometry.Builds, layer.Uploads, layer.PublicSubmissions, layer.DebugSubmissions, snapshot.GeometryRevision);
            previousDebugUploads = layer.DebugUploads;
            probeLayer = layer; probeA = f.A; probeB = f.B; probeFaction = f.A.Faction;
            snapshot.SetDebug(true);
            Log.Message($"[LivingWorld:cost] baseline samples={samples} builds={builds} uploads={uploads} draws={ordinary}+{debug} geometry={revision}");
            Log.Message($"[LivingWorld:cost] {VersionControl.CurrentVersionString} runtime={Environment.Version} {UI.screenWidth}x{UI.screenHeight} objects={Find.WorldObjects.AllWorldObjects.Count} frequency={Stopwatch.Frequency}");
        }

        internal void RepeatWidgets(MovementOverlay s)
        {
            if (Ready || painted) return;
            painted = true;
            long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            s.Legend.RepeatWidgets(s);
            widgetTicks = Stopwatch.GetTimestamp() - start;
            widgetBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        }

        // The drawn ring centre must sit on the icon's own per-frame position (DrawPos) within a small
        // epsilon; the symmetric ring band's averaged segment starts recover the centre.
        private const float RingSmoothEpsilon = 1e-4f;
        private string RingSmoothProblem(MovementOverlay s, MovementGeometry g)
        {
            var origin = geoOrigin(g);
            float radius = geoRadius(g);
            float worst = 0;
            int worstId = -1;
            foreach (var p in parties)
            {
                int i = s.IndexOf(p, false);
                if (i < 0) continue;
                var range = g.Ranges[i]; // All public entries emit one range in list order (as CheckSubjects).
                if (range.Debug || range.MarkerVertices == 0) continue;
                int n = range.MarkerVertices / 4;
                var center = Vector3.zero;
                for (int k = 0; k < n; k++) center += g.Vertices[range.FirstVertex + k * 4];
                center /= n;
                var draw = p.DrawPos;
                var expected = origin + (draw - origin).normalized * radius;
                float delta = (center - expected).magnitude;
                if (delta > worst)
                {
                    worst = delta;
                    worstId = p.ID;
                }
            }
            return worst <= RingSmoothEpsilon ? null
                : $"ring-smooth: drawn ring centre lags the icon DrawPos by {worst:F5} (party {worstId}, epsilon {RingSmoothEpsilon}, row {(worstId >= 0 ? s.IndexOf(parties.First(p => p.ID == worstId), false) : -1)}, entryPos {s.Entries[Mathf.Max(0, s.IndexOf(parties.First(p => p.ID == worstId), false))].Position}, drawPos {parties.First(p => p.ID == worstId).DrawPos})";
        }

        internal void CheckSubjects(MovementOverlay s, MovementGeometry g)
        {
            Require(s.Count(MovementKind.Merchants) >= parties.Length, "300 merchants missing");
            bool shortLine = false, longLine = false;
            foreach (var party in parties)
            {
                int i = s.IndexOf(party, false);
                Require(i >= 0 && s.Entries[i].Position == party.DrawPos, "changed party mismatch");
                var range = g.Ranges[i]; // All public entries emit one range in list order.
                Require(!range.Debug && range.Row == i && range.MarkerVertices == 0 && range.DashCount > 0 && range.DotVertices == 4, "incomplete merchant geometry (public ring retired)");
                shortLine |= range.DashCount < 24;
                longLine |= range.DashCount == 24;
            }
            Require(shortLine && longLine, "expected short and capped lines");
            if (s.ShowDebug)
                Require(g.Ranges.Any(r => r.Debug && r.MarkerVertices > 0) && g.Ranges.Any(r => r.Debug && r.DashCount > 0), "diagnostic source and intent");
        }

        // The only moving subjects are known merchants with ordinary goals. Their path
        // annotations have no diagnostic geometry. Count the batches containing them.
        private void Move(MovementOverlay s, MovementGeometry g, bool one)
        {
            single = one;
            changedBatches.Clear();
            publicBefore = g.Batches.Count(b => !b.Debug);
            debugBefore = g.Batches.Count - publicBefore;
            foreach (var p in parties)
            {
                var range = g.Ranges[s.IndexOf(p, false)];
                if (one && range.DashCount != 24) continue; // Avoid moving a batch boundary with a short line.
                changedBatches.Add(range.Batch);
                left(p) = left(p) == .75f ? .25f : .75f;
                if (one) break;
            }
            Require(changedBatches.Count > 0, "no moving batch");
            moving = true;
        }

        // Software frames can outlast the 100 ms sample period. Observe 120 extra
        // static repaints there, retaining their true cohorts. Hardware must hit cache.
        private int StaticFrames => cached + (software ? Math.Max(0, sampled - 20) : 0);
        private int Progress => Math.Min(120, StaticFrames) + Math.Min(20, sampled) + changed;

        internal void EndFrame(WorldDrawLayer_LWMovement layer)
        {
            if (Ready || frame == Time.frameCount) return;
            frame = Time.frameCount;
            var s = layer.Snapshot;
            var g = layer.Geometry;
            int normalCalls = (int)(layer.PublicSubmissions - ordinary), debugCalls = (int)(layer.DebugSubmissions - debug);
            long uploaded = layer.Uploads - uploads;
            bool sample = s.Samples > samples, rebuilt = g.Builds > builds;
            double interval = sample && previousDeadline > 0 ? nextSample(s) - previousDeadline : 0;
            if (sample) previousDeadline = nextSample(s);
            bool revised = s.GeometryRevision == revision + 1;
            (samples, builds, uploads, ordinary, debug, revision) =
                (s.Samples, g.Builds, layer.Uploads, layer.PublicSubmissions, layer.DebugSubmissions, s.GeometryRevision);
            bool live = phase == 0 || painted;
            bool warming = warm < 20;
            string cohort = !sample ? "cached" : !rebuilt ? "unchanged" : "changed";
            if (live) data.Add(new(frame, phase, warming ? "warm-" + cohort : cohort, RenderTicks, GuiTicks, RenderBytes, GuiBytes,
                widgetTicks, widgetBytes, normalCalls, debugCalls, g.Vertices.Count, uploaded, builds, revision, samples, interval));
            RenderTicks = GuiTicks = RenderBytes = GuiBytes = widgetTicks = widgetBytes = 0;
            painted = false;
            if (!live) return;
            // Keep a deadline for stalls. A slow renderer needs more than a minute for
            // hundreds of real repaints. Only count progress toward an outstanding quota.
            int progress = Progress;
            // A cached frame never rebuilds, but a party that moved since the sample repositions its
            // ring (vertex rewrite + upload); the bound keeps the upload to one pass per batch.
            if (!sample) Require(!rebuilt && uploaded <= g.Batches.Count, "cached frame rebuilt or uploaded beyond the batch bound");
            // Checked before this frame's own Move inputs: the rings must already sit on the icons'
            // positions as this frame's render left them.
            if (phase > 0 && s.Entries.Count > 0)
            {
                var problem = RingSmoothProblem(s, g);
                Require(problem == null, problem);
            }

            if (phase == 0)
                Require(normalCalls + debugCalls == 0 && !sample && !rebuilt && uploaded == 0 && s.Entries.Count == 0 &&
                    s.DebugEntries.Count == 0 && s.Legend.VisibleRows.Count == 0, "Off performed work");
            else
            {
                Require(normalCalls == g.Batches.Count(b => !b.Debug) && debugCalls == g.Batches.Count(b => b.Debug)
                    && layer.PublicDrawn && (phase == 2) == layer.DebugDrawn && (rebuilt || uploaded <= g.Batches.Count),
                    $"calls={normalCalls}+{debugCalls} uploads={uploaded} batches={g.Batches.Count}");
                if (warm == 0 || rebuilt) CheckSubjects(s, g);
                if (!settled)
                    Log.Message($"[LivingWorld:cost] settling frame={frame} scale={scale(g)} sample={sample} builds={builds} uploads={uploaded}");
                if (moving && sample)
                {
                    Require(rebuilt && revised && debugCalls == debugBefore && normalCalls == publicBefore
                        && uploaded == changedBatches.Count && layer.DebugUploads == previousDebugUploads,
                        $"moving uploads {uploaded} (debug {layer.DebugUploads - previousDebugUploads}, scale {scale(g)}), expected {changedBatches.Count} ordinary, 0 debug");
                    if (single) Log.Message($"[LivingWorld:cost] one merchant uploads={uploaded} calls={normalCalls}+{debugCalls}");
                    moving = false;
                    if (!warming) changed++;
                }
                else if (rebuilt && !warming) throw new InvalidOperationException("unexpected rebuild");
                previousDebugUploads = layer.DebugUploads;
                if (warm == 0)
                {
                    var header = s.Legend.Header(MovementKind.Merchants).center;
                    InputAt(header);
                    InputAt(header, EventType.MouseUp);
                }
                // ResetAltitude and JumpTo set the driver before the camera transform catches up.
                // Establish a static sampled frame first so the single move is the only change.
                if (!settled)
                {
                    if (warm == 0 || !sample || rebuilt)
                    {
                        if (warm == 0) nextAt = Time.realtimeSinceStartup + RepaintTimeout;
                        warm = 1;
                        return;
                    }
                    settled = true;
                    Move(s, g, true);
                }
                else if (warming && warm <= 10 && sample && !moving) Move(s, g, false);
                if (warm >= 2) Require(s.Legend.VisibleRows.Count > 10, "merchant list collapsed");
            }
            if (warming)
            {
                if (warm < 19 || !moving)
                {
                    warm++;
                    nextAt = Time.realtimeSinceStartup + RepaintTimeout;
                }
                return;
            }
            Require(interval == 0 || interval >= .099999, "sampling above 10 Hz");
            if (!sample) cached++;
            else if (!rebuilt) sampled++;
            if (Progress > progress)
                nextAt = Time.realtimeSinceStartup + RepaintTimeout;
            if (phase > 0 && changed < 60 && !moving && (sampled >= 20 || changed < sampled))
                Move(s, g, false);
            if (sample && (changed == 1 || changed == 30 || changed == 60) && rebuilt)
                Log.Message($"[LivingWorld:cost] phase={phase} changed={changed} last={1000.0 * data[^1].Ticks / Stopwatch.Frequency:F3} ms");
            if (phase > 0 && (sampled < 20 || changed < 60)) return;
            if (StaticFrames < 120) return;
            Log.Message($"[LivingWorld:cost] phase={phase} cached={cached} unchanged={sampled} changed={changed}");
            warm = cached = changed = sampled = 0;
            settled = false;
            previousDeadline = 0;
            if (--phase == 1) s.SetDebug(false);
            else if (phase == 0) WorldOverlay.ApplyMode(LivingWorldMod.Stored, WorldOverlayMode.Off, null, true);
            else
            {
                WorldOverlay.ApplyMode(LivingWorldMod.Stored, Mode, null, true);
                s.SetDebug(true);
                // Report in fixture cleanup, after the final repaint and dwell checks.
                // Budget failures still fail the tour, with the screenshot available.
                Ready = true;
            }
        }

        internal void Report()
        {
            if (reported) return;
            reported = true;
            Log.Message($"[LivingWorld:cost] complete={Ready} phase={phase} warm={warm} cached={cached} unchanged={sampled} changed={changed}");
            System.IO.File.WriteAllLines(System.IO.Path.Combine(GenFilePaths.ConfigFolderPath, "movement.csv"),
                data.Select(d => FormattableString.Invariant($"{d.Frame},{d.Phase},{d.Cohort},{d.Render},{d.Gui},{d.RenderBytes},{d.GuiBytes},{d.Widgets},{d.WidgetBytes},{d.Ordinary},{d.Debug},{d.Vertices},{d.Uploads},{d.Builds},{d.Revision},{d.Samples},{d.Interval}"))
                    .Prepend("frame,phase,cohort,renderTicks,guiTicks,renderBytes,guiBytes,widgetTicks,widgetBytes,publicCalls,debugCalls,vertices,uploads,builds,revision,samples,interval"));
            Require(Ready && data.Count == data.Select(d => d.Frame).Distinct().Count(), "incomplete or repeated movement frames");
            foreach (var group in data.GroupBy(x => (x.Phase, x.Cohort)))
            {
                var times = group.Select(x => 1000.0 * x.Ticks / Stopwatch.Frequency).OrderBy(x => x).ToArray();
                var memory = group.Select(x => x.Bytes).OrderBy(x => x).ToArray();
                int mid = times.Length / 2, high = (int)Math.Ceiling(times.Length * .95) - 1;
                int calls = group.Max(x => x.Ordinary + x.Debug);
                Log.Message($"[LivingWorld:cost] {group.Key} n={times.Length} ms={times[mid]:F4}/{times[high]:F4}/{times.Last():F4} bytes={memory[mid]}/{memory[high]}/{memory.Last()} vertices={group.Max(x=>x.Vertices)} calls={calls} widgetBytesMax={group.Max(x=>x.WidgetBytes)}");
                if (group.Key.Cohort.StartsWith("warm-")) continue;
                if ((!software && times[high] > (group.Key.Cohort == "cached" ? .25 : 3)) || calls > 4 ||
                    group.Key.Cohort != "changed" && group.Any(x => x.RenderBytes != 0 || x.GuiBytes > x.WidgetBytes))
                    Log.Error($"Movement cost budget exceeded {group.Key}");
            }
            Probe40();
        }

        // The idle crowd runs exactly what every cached frame ran — the sync finds nothing to do; the
        // moving crowd pays the rewrite. Draw calls must be identical: the sync adds no submission.
        private void Probe40()
        {
            const int n = 40, frames = 12;
            var settings = LivingWorldMod.Stored;
            var saved = (settings.overlayMode, DebugViewSettings.drawWorldObjects);
            var layer = probeLayer;
            var snap = layer.Snapshot;
            var next = AccessTools.FieldRefAccess<WorldParty, PlanetTile>("nextTile");
            var total = AccessTools.FieldRefAccess<WorldParty, float>("costTotal");
            var parties = new WorldParty[n];
            try
            {
                WorldOverlay.ApplyMode(LivingWorldMod.Stored, Mode, null, true);
                DebugViewSettings.drawWorldObjects = true;
                var adjacent = new List<PlanetTile>();
                probeA.Tile.Layer.GetTileNeighbors(probeA.Tile, adjacent);
                var neighbour = adjacent.First(t => Find.WorldReachability.CanReach(probeA.Tile, t));
                for (int i = 0; i < n; i++)
                {
                    parties[i] = WorldParty.Launch(LWPartyDefOf.LW_Merchants, probeFaction, probeA, probeB);
                    next(parties[i]) = neighbour;
                    total(parties[i]) = 1f;
                    left(parties[i]) = .75f;
                }
                layer.Render(); // warm: sample, build and draw the probe crowd once
                if (!WorldDrawLayer_LWMovement.ViewActive || snap.Entries.Count == 0)
                {
                    Log.Message("[LivingWorld:cost] probe40 skipped: the world view is not active at report time");
                    return;
                }
                (double ms, long calls) Measure(bool move)
                {
                    long submissions = layer.PublicSubmissions + layer.DebugSubmissions;
                    var sw = Stopwatch.StartNew();
                    for (int i = 0; i < frames; i++)
                    {
                        if (move)
                            foreach (var p in parties)
                                left(p) = left(p) == .75f ? .25f : .75f;
                        layer.Render();
                    }
                    sw.Stop();
                    return (sw.Elapsed.TotalMilliseconds / frames, (layer.PublicSubmissions + layer.DebugSubmissions - submissions) / frames);
                }
                var idle = Measure(false);
                var moving = Measure(true);
                Log.Message($"[LivingWorld:cost] probe40 n={n} frames={frames} idle={idle.ms:F3}ms moving={moving.ms:F3}ms calls idle={idle.calls} moving={moving.calls} (idle = the pre-fix cached-frame path; moving includes the ring position sync)");
                Require(idle.calls == moving.calls, "probe40: the ring position sync must not add draw calls");
            }
            finally
            {
                foreach (var p in parties)
                    if (p != null && p.Spawned) p.Destroy();
                layer.ResetMovement();
                (settings.overlayMode, DebugViewSettings.drawWorldObjects) = saved;
            }
        }
    }
}
