using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.MovementChecks;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        // v0.4 M4: a visible smoke tour of the map marks. It stages one allied merchant, one hostile camp,
        // one returning leg and a crowded merchant field, opens the movement overlay at the dev resolution and
        // lets the screenshot catch the painted legend. The deep geometry, colour and preset assertions live in
        // the headless recognition census (MapMarksChecks); this step only proves the marks reach the screen.
        static partial void AddMapMarksSteps(List<(string, Action)> steps)
        {
            steps.Add(("map-marks", () => nextFrame = MapMarks));
            // v0.4 4.2 S3 red case 2 (painted half, plan :551): at 1280x720 the legend stays readable under every
            // map detail choice — the step cycles Quiet → ColonyFocused → Current and asserts the painted panel
            // fits the screen at each level. The headless layout math lives in MapMarksChecks.LegendFits.
            steps.Add(("map-detail", () => nextFrame = MapDetail));
        }

        private static void MapMarks()
        {
            if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
            {
                nextFrame = MapMarks;
                return;
            }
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
                camera.sphereRotation = pose.sphereRotation;
                camera.altitude = pose.altitude;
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
            var ally = f.Party(LWPartyDefOf.LW_Merchants);
            var pirate = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(Camps.Eligible);
            Require(pirate != null, "map-marks SKIP: no eligible pirate faction in the world");
            var camp = f.Party(LWPartyDefOf.LW_WarBand, Camps.Camp, f.Far, pirate);
            camp.Tile = NearbyCamp(f.A.Tile);
            camp.strength = 100f;
            var returning = f.Party(LWPartyDefOf.LW_Merchants, faction: Faction.OfPlayer);
            returning.phase = PartyPhase.Returning;
            returning.Tile = f.B.Tile;
            for (int i = 0; i < 40; i++) f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far);
            WorldOverlay.ApplyMode(settings, Mode, null, true);
            Find.WorldCameraDriver.ResetAltitude();
            Find.WorldCameraDriver.JumpTo(ally.DrawPos);
            var layer = MovementChecks.Layer();
            Require(layer != null, "map-marks fixture established but Surface movement layer missing");
            ExpectTraceRepaint(layer, rows => rows.Contains(WorldOverlay.ModeLabel(Mode).CapitalizeFirst()));
            // Unlike the test panels, the movement layer does not self-report: feed the legend
            // rows through the shared frame-end hook (MovementFrameEnd, see ObserveMovement)
            // while this step is current, so the repaint the step waits for can arrive.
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
                if (legend.PaintedFrame != Time.frameCount || !ExpectsTraceRepaint(layer)) return;
                TraceRepaint(layer, legend.VisibleRows);
            };
            Log.Message($"[LivingWorld:ui] map-marks staged entries={layer.Snapshot.Entries.Count} camp={camp.ID} returning={returning.ID}");
        }

        private static void MapDetail()
        {
            // The bridge gate doubles as the freeze: RunTicksFor stops once it is true, so the fixture below does not
            // advance under the step (map-marks relies on the same gate).
            if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
            {
                nextFrame = MapDetail;
                return;
            }
            var speed = Find.TickManager.CurTimeSpeed;
            var settings = LivingWorldMod.Stored;
            var original = (settings.overlayMode, settings.mapDetail, DebugViewSettings.drawWorldObjects,
                Find.PlaySettings.showImportantExpandingIcons);
            bool world = WorldRendererUtility.WorldSelected;
            var restoreSelection = RoadChecks.PreserveRoadSelection(Find.World.UI);
            var camera = Find.WorldCameraDriver;
            var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
            var pose = (camera.sphereRotation, camera.altitude, desired.GetValue(camera));
            var screen = (UI.screenWidth, UI.screenHeight);
            Fixture f = null;
            HoldTraceFixture(() =>
            {
                f?.Dispose();
                MovementChecks.Layer()?.ResetMovement();
                (settings.overlayMode, settings.mapDetail, DebugViewSettings.drawWorldObjects,
                    Find.PlaySettings.showImportantExpandingIcons) = original;
                camera.sphereRotation = pose.sphereRotation;
                camera.altitude = pose.altitude;
                desired.SetValue(camera, pose.Item3);
                (UI.screenWidth, UI.screenHeight) = screen;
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
            var ally = f.Party(LWPartyDefOf.LW_Merchants);
            var returning = f.Party(LWPartyDefOf.LW_Merchants, faction: Faction.OfPlayer);
            returning.phase = PartyPhase.Returning;
            returning.Tile = f.B.Tile;
            for (int i = 0; i < 40; i++) f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far);
            WorldOverlay.ApplyMode(settings, Mode, null, true);
            Find.WorldCameraDriver.ResetAltitude();
            Find.WorldCameraDriver.JumpTo(ally.DrawPos);
            var layer = MovementChecks.Layer();
            Require(layer != null, "map-detail fixture established but Surface movement layer missing");
            // The tour's windowed resolution is the red case's 1280x720; set it explicitly so the step proves the
            // fit at that size whatever the host resolution is.
            UI.screenWidth = 1280;
            UI.screenHeight = 720;
            var levels = new[] { MapDetailLevel.Quiet, MapDetailLevel.ColonyFocused, MapDetailLevel.Current };
            int levelIdx = 0;
            settings.mapDetail = levels[0];
            ExpectTraceRepaint(layer, rows => rows.Contains(WorldOverlay.ModeLabel(Mode).CapitalizeFirst()));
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
                if (legend.PaintedFrame != Time.frameCount || !ExpectsTraceRepaint(layer)) return;
                // The painted panel must fit the 1280x720 screen and carry rows: the legend is readable, not clipped.
                var level = levels[levelIdx];
                var panel = legend.Panel;
                Require(panel.height > 0 && panel.x >= -0.5f && panel.x + panel.width <= UI.screenWidth + 0.5f
                    && panel.y + panel.height <= UI.screenHeight + 0.5f,
                    $"map-detail: the legend panel does not fit 1280x720 ({panel}) at {level}");
                Require(legend.VisibleRows.Count > 0, $"map-detail: the legend painted no rows at {level}");
                if (++levelIdx == levels.Length)
                {
                    TraceRepaint(layer, legend.VisibleRows);
                    return;
                }
                settings.mapDetail = levels[levelIdx];
                ExpectTraceRepaint(layer, rows => rows.Contains(WorldOverlay.ModeLabel(Mode).CapitalizeFirst()));
            };
            Log.Message($"[LivingWorld:ui] map-detail staged entries={layer.Snapshot.Entries.Count} detail={levels[0]} screen=1280x720");
        }
    }
}
