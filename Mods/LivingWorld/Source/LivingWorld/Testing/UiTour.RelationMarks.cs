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
    }
}
