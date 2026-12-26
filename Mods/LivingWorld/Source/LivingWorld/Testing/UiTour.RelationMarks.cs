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
        // Focused smoke tour of the relation marks reaching the screen at every zoom and in orbit, and that Off leaves ordinary group art;
        // the deep assertions live in RelationMarksChecks.
        private static WorldParty marksFriendly, marksEnemy;
        private static WorldObject marksOrbit;
        private static Fixture marksFixture;

        static partial void AddRelationMarksSteps(List<(string, Action)> steps)
        {
            steps.Add(("relationmarks-far", () => RelationMarksStep(RelationMarkStyle.Badges, orbit: false, close: false)));
            steps.Add(("relationmarks-close", () => RelationMarksStep(RelationMarkStyle.Badges, orbit: false, close: true)));
            steps.Add(("relationmarks-signs", () => RelationMarksStep(RelationMarkStyle.Signs, orbit: false, close: false)));
            steps.Add(("relationmarks-underlines", () => RelationMarksStep(RelationMarkStyle.Underlines, orbit: false, close: false)));
            steps.Add(("relationmarks-orbit", () => RelationMarksStep(RelationMarkStyle.Badges, orbit: true, close: false)));
            steps.Add(("relationmarks-off", () => RelationMarksStep(RelationMarkStyle.Off, orbit: false, close: false)));
            steps.Add(("relationmarks-hint", RelationMarksHintStep));
        }

        private static void RelationMarksStep(RelationMarkStyle style, bool orbit, bool close)
        {
            if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
            {
                nextFrame = () => RelationMarksStep(style, orbit, close);
                return;
            }
            var settings = LivingWorldMod.Stored;
            var original = (style: settings.relationMarks, draws: DebugViewSettings.drawWorldObjects,
                icons: Find.PlaySettings.showImportantExpandingIcons);
            bool world = WorldRendererUtility.WorldSelected;
            var camera = Find.WorldCameraDriver;
            var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
            var pose = (camera.sphereRotation, camera.altitude, desired.GetValue(camera));
            var layerBefore = PlanetLayer.Selected;
            var restoreSelection = RoadChecks.PreserveRoadSelection(Find.World.UI);
            HoldTraceFixture(() =>
            {
                marksFixture?.Dispose();
                marksFixture = null;
                marksFriendly = marksEnemy = null;
            marksOrbit = null;
                settings.relationMarks = original.style;
                (DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons) =
                    (original.draws, original.icons);
                camera.sphereRotation = pose.sphereRotation;
                camera.altitude = pose.altitude;
                desired.SetValue(camera, pose.Item3);
                PlanetLayer.Selected = layerBefore;
                restoreSelection();
                if (!world) CameraJumper.TryHideWorld();
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.MainTabsRoot.EscapeCurrentTab(false);
            DebugViewSettings.drawWorldObjects = Find.PlaySettings.showImportantExpandingIcons = true;
            CameraJumper.TryShowWorld();
            Find.WorldSelector.ClearSelection();
            settings.relationMarks = style;
            if (LivingWorldMod.Stored.relationMarks != style)
                throw new InvalidOperationException($"relationmarks SKIP: {style} did not stick");

            marksFixture = new Fixture();
            var f = marksFixture;
            marksFriendly = f.Party(LWPartyDefOf.LW_Merchants, faction: Faction.OfPlayer, goal: f.Far);
            // Teleport to Far so the friendly mark stands alone on screen, not stacked on the enemy group's.
            marksFriendly.Tile = f.Far.Tile;
            Faction hostile = Find.FactionManager.AllFactionsListForReading
                .Where(x => x != null && !x.Hidden && x != Faction.OfPlayer && Faction.OfPlayer != null
                    && x.RelationKindWith(Faction.OfPlayer) == FactionRelationKind.Hostile)
                .FirstOrDefault();
            if (hostile == null) throw new InvalidOperationException("relationmarks SKIP: no faction is hostile to the colony");
            marksEnemy = f.Party(LWPartyDefOf.LW_WarBand, faction: hostile);
            var neutral = f.Party(LWPartyDefOf.LW_Merchants); // A's faction: neutral to the colony, so no mark
            Log.Message($"[LivingWorld:ui] relationmarks staged friendly={marksFriendly.ID} enemy={marksEnemy.ID} " +
                $"neutral={neutral.ID} hostile={hostile.Name} style={style}");

            PlanetLayer space = null;
            if (orbit)
            {
                space = Find.WorldGrid.PlanetLayers.Values
                    .FirstOrDefault(l => l != null && l.Def.isSpace);
                if (space == null) throw new InvalidOperationException("relationmarks-orbit SKIP: the world has no space layer");
                PlanetLayer.Selected = space;
                // Surface groups are never stamped through the globe, so the orbit shot stages a player-faction flight on the space layer.
                marksOrbit = f.Flight("TravellingTransporters", space);
                Log.Message($"[LivingWorld:ui] relationmarks orbit ship={marksOrbit.ID} layer={space.Def.label}");
            }
            else PlanetLayer.Selected = Find.WorldGrid.Surface;

            Find.WorldCameraDriver.ResetAltitude();
            Find.WorldCameraDriver.JumpTo((orbit ? marksOrbit : marksFriendly)?.DrawPos ?? Find.CurrentMap.Parent.DrawPos);
            // Re-assert the layer after the jump: whatever Reset/JumpTo does in between restores the planet layer, so win after.
            if (orbit) PlanetLayer.Selected = space;
            if (close)
            {
                // The closest zoom the driver allows (lower values clamp back up on the next Update); set altitude and desired together so
                // the first repaint is already zoomed.
                float min = WorldCameraDriver.MinAltitude + 0.01f;
                camera.altitude = min;
                desired.SetValue(camera, min);
                // Re-apply for the first frames: something between staging and the harness repaint restores the default altitude.
                int held = 0;
                void Reapply() {
                    camera.altitude = min;
                    desired.SetValue(camera, min);
                    if (++held < 90) nextFrame = Reapply;
                }
                nextFrame = Reapply;
            }
            Log.Message($"[LivingWorld:ui] relationmarks {style} orbit={orbit} close={close} " +
                $"layer={PlanetLayer.Selected?.Def.label} marks={RelationMarks.Marks} " +
                $"altitude={Find.WorldCameraDriver.altitude:F1} desired={AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude").GetValue(Find.WorldCameraDriver)}");
        }

        // The marks hint in the two legend-less modes: one row of the style's own glyphs while marked groups are
        // on screen; the x hides it for the session.
        private static int hintTries, hintFrame;
        private static WorldOverlayMode hintWantMode;
        private static RelationMarkStyle hintWantStyle;

        private static void RelationMarksHintStep()
        {
            if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
            {
                nextFrame = RelationMarksHintStep;
                return;
            }
            var settings = LivingWorldMod.Stored;
            var original = (style: settings.relationMarks, mode: settings.overlayMode,
                draws: DebugViewSettings.drawWorldObjects, icons: Find.PlaySettings.showImportantExpandingIcons);
            bool world = WorldRendererUtility.WorldSelected;
            var camera = Find.WorldCameraDriver;
            var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
            var pose = (camera.sphereRotation, camera.altitude, desired.GetValue(camera));
            var layerBefore = PlanetLayer.Selected;
            var restoreSelection = RoadChecks.PreserveRoadSelection(Find.World.UI);
            HoldTraceFixture(() =>
            {
                marksFixture?.Dispose();
                marksFixture = null;
                marksFriendly = marksEnemy = null;
                marksOrbit = null;
                settings.relationMarks = original.style;
                (DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons) =
                    (original.draws, original.icons);
                WorldOverlay.ApplyMode(settings, original.mode, null, false);
                camera.sphereRotation = pose.sphereRotation;
                camera.altitude = pose.altitude;
                desired.SetValue(camera, pose.Item3);
                PlanetLayer.Selected = layerBefore;
                restoreSelection();
                if (!world) CameraJumper.TryHideWorld();
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.MainTabsRoot.EscapeCurrentTab(false);
            DebugViewSettings.drawWorldObjects = Find.PlaySettings.showImportantExpandingIcons = true;
            CameraJumper.TryShowWorld();
            Find.WorldSelector.ClearSelection();
            settings.relationMarks = RelationMarkStyle.Badges;
            // Stage the marks the strip explains: a friendly player flight alone on screen and a hostile war band.
            marksFixture?.Dispose();
            marksFixture = new Fixture();
            marksFriendly = marksFixture.Party(LWPartyDefOf.LW_Merchants, faction: Faction.OfPlayer, goal: marksFixture.Far);
            marksFriendly.Tile = marksFixture.Far.Tile;
            Faction hostile = Find.FactionManager.AllFactionsListForReading
                .Where(x => x != null && !x.Hidden && x != Faction.OfPlayer && Faction.OfPlayer != null
                    && x.RelationKindWith(Faction.OfPlayer) == FactionRelationKind.Hostile)
                .FirstOrDefault();
            if (hostile == null) throw new InvalidOperationException("relationmarks-hint SKIP: no faction is hostile to the colony");
            marksEnemy = marksFixture.Party(LWPartyDefOf.LW_WarBand, faction: hostile);
            PlanetLayer.Selected = Find.WorldGrid.Surface;
            Find.WorldCameraDriver.ResetAltitude();
            Find.WorldCameraDriver.JumpTo(marksFriendly.DrawPos);
            WorldOverlay.ApplyMode(settings, WorldOverlayMode.Borders, null, true);
            Log.Message($"[LivingWorld:ui] relationmarks-hint staged mode={settings.overlayMode} style={settings.relationMarks} marks={RelationMarks.Marks} friendly={marksFriendly.ID} enemy={marksEnemy.ID}");
            hintTries = 0;
            hintFrame = -1;
            hintWantMode = WorldOverlayMode.Borders;
            hintWantStyle = RelationMarkStyle.Badges;
            nextFrame = () => RelationMarksHintPhase(0);
        }

        // Each phase records the mode and style it asked for and requires a fresh probe for exactly that pair;
        // a phase that never arrives fails loudly after the retries.
        private static void RelationMarksHintPhase(int phase)
        {
            bool fresh = Time.frameCount > hintFrame;
            bool drawn = OverlayLegend.MarksHintDrawn;
            bool want = phase switch
            {
                0 or 1 or 4 or 6 => fresh && drawn && OverlayLegend.MarksHintMode == hintWantMode && OverlayLegend.MarksHintStyle == hintWantStyle,
                _ => fresh && !drawn && OverlayLegend.MarksHintStyle == hintWantStyle,
            };
            if (!want)
            {
                Require(++hintTries <= 90, $"relationmarks-hint phase {phase}: want=({hintWantMode},{hintWantStyle}) drawn={drawn} probe=({OverlayLegend.MarksHintMode},{OverlayLegend.MarksHintStyle}) frame={Time.frameCount} hintFrame={hintFrame}");
                nextFrame = () => RelationMarksHintPhase(phase);
                return;
            }
            hintTries = 0;
            var settings = LivingWorldMod.Stored;
            switch (phase)
            {
                case 0:
                    Require(RelationMarks.Marks > 0, "relationmarks-hint: no marked group on the screen the strip explains");
                    string friendly = "LW_Movement_Key_MarkFriendly".Translate().Resolve();
                    string enemy = "LW_Movement_Key_MarkEnemy".Translate().Resolve();
                    Require(OverlayLegend.MarksHintRows.Count == 2 && OverlayLegend.MarksHintRows[0] == friendly && OverlayLegend.MarksHintRows[1] == enemy,
                        $"relationmarks-hint: the strip is not the two mark words: {string.Join(" | ", OverlayLegend.MarksHintRows)}");
                    hintWantMode = WorldOverlayMode.Off;
                    hintWantStyle = RelationMarkStyle.Badges;
                    hintFrame = Time.frameCount;
                    WorldOverlay.ApplyMode(settings, WorldOverlayMode.Off, null, true);
                    nextFrame = () => RelationMarksHintPhase(1);
                    break;
                case 1: // Off with marks on: the strip stands in here too.
                    hintWantMode = WorldOverlayMode.Off;
                    hintWantStyle = RelationMarkStyle.Off;
                    hintFrame = Time.frameCount;
                    settings.relationMarks = RelationMarkStyle.Off;
                    nextFrame = () => RelationMarksHintPhase(2);
                    break;
                case 2:
                    hintWantMode = WorldOverlayMode.Borders;
                    hintWantStyle = RelationMarkStyle.Off;
                    hintFrame = Time.frameCount;
                    WorldOverlay.ApplyMode(settings, WorldOverlayMode.Borders, null, true);
                    nextFrame = () => RelationMarksHintPhase(3);
                    break;
                case 3:
                    hintWantMode = WorldOverlayMode.Off;
                    hintWantStyle = RelationMarkStyle.Badges;
                    hintFrame = Time.frameCount;
                    settings.relationMarks = RelationMarkStyle.Badges;
                    WorldOverlay.ApplyMode(settings, WorldOverlayMode.Off, null, true);
                    nextFrame = () => RelationMarksHintPhase(4);
                    break;
                case 4: // The x hides the strip for this session.
                    Rect close = OverlayLegend.MarksHintClose;
                    Require(close.width > 0, "relationmarks-hint: the x has no rect");
                    var oldEvent = Event.current;
                    try
                    {
                        Event.current = new Event { type = EventType.MouseDown, rawType = EventType.MouseDown, mousePosition = close.center, button = 0, clickCount = 1 };
                        OverlayLegend.MarksHintInput();
                    }
                    finally { Event.current = oldEvent; }
                    hintWantMode = WorldOverlayMode.Off;
                    hintWantStyle = RelationMarkStyle.Badges;
                    hintFrame = Time.frameCount;
                    nextFrame = () => RelationMarksHintPhase(5);
                    break;
                case 5: // The shot must show the strip explaining the marks, so the session hide lifts here.
                    OverlayLegend.MarksHintResetSession();
                    hintWantMode = WorldOverlayMode.Off;
                    hintWantStyle = RelationMarkStyle.Badges;
                    hintFrame = Time.frameCount;
                    nextFrame = () => RelationMarksHintPhase(6);
                    break;
                default:
                    Log.Message($"[LivingWorld:ui] relationmarks-hint done: strip in both legend-less modes, absent with marks off and after the x, rows={string.Join(" | ", OverlayLegend.MarksHintRows)}");
                    break;
            }
        }
    }
}
