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
        // v0.5 5.3 fix r3 (N10/N11/N15, scope cut): the canonical shared tile — three fixture groups (a player
        // caravan beside two merchants) staged on an EMPTY reachable tile, never on a town tile, and disposal
        // removes only the fixture objects (N10). The debug legend is OFF; the first selection is anchored
        // programmatically because the world pick reads the physical mouse (headless cannot synthesize it);
        // every selection-moving step after that is a REAL click on the painted cycle control (N11: the painted
        // handle), asserted to land on the exact expected group through the exact wrap (N15). The membership
        // phase then moves both peers off the tile WITHOUT removing them and without touching the selection:
        // the sample revision stays constant (tile crossings do not bump it), the count/cycle rows recompose on
        // membership alone — they disappear at a lone tile and return when a peer comes back (N15). The stage
        // line itself is out of this release's scope (specs/followups.md, "follow its trip"). The screenshot
        // catches the painted legend.
        static partial void AddSharedTileSteps(List<(string, Action)> steps) =>
            steps.Add(("movement-sharedtile", () => nextFrame = SharedTile));

        private static void SharedTile()
        {
            if (!AutoTest.BridgeFiredForTour || LongEventHandler.AnyEventNowOrWaiting)
            {
                nextFrame = SharedTile;
                return;
            }
            Log.Message("[LivingWorld:ui] sharedtile: bridge fired, staging");
            var speed = Find.TickManager.CurTimeSpeed;
            var settings = LivingWorldMod.Stored;
            var original = (settings.overlayMode, DebugViewSettings.drawWorldObjects, Find.PlaySettings.showImportantExpandingIcons);
            var originalDev = Prefs.DevMode;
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
                Prefs.DevMode = originalDev;
                camera.sphereRotation = pose.sphereRotation;
                camera.altitude = pose.altitude;
                desired.SetValue(camera, pose.Item3);
                Find.WorldSelector.ClearSelection();
                restoreSelection();
                endMovementFrame = null;
                if (!world) CameraJumper.TryHideWorld();
                Find.TickManager.CurTimeSpeed = speed;
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.MainTabsRoot.EscapeCurrentTab(false);
            // The player-facing check must see what a non-dev player sees: no [DEBUG] legend row, no DEV gizmos.
            Prefs.DevMode = false;
            DebugViewSettings.drawWorldObjects = Find.PlaySettings.showImportantExpandingIcons = true;
            CameraJumper.TryShowWorld();
            Find.WorldSelector.ClearSelection();
            PlanetLayer.Selected = Find.WorldGrid.Surface;
            BuildTourWorld();
            Log.Message("[LivingWorld:ui] sharedtile: world built");
            f = new Fixture();
            // N10: stage the three fixtures on an object-free reachable neighbour of the launch town — the old
            // version staged on the town tile and destroyed every other object there (the settlement included);
            // now nothing else is ever touched, and the tile holds exactly the three fixtures by construction.
            var surface = Find.WorldGrid.Surface;
            var neighbours = new List<PlanetTile>();
            surface.GetTileNeighbors(f.A.Tile, neighbours);
            var occupied = new HashSet<PlanetTile>(Find.WorldObjects.AllWorldObjects.Where(o => o.Tile.Valid).Select(o => o.Tile));
            var cross = neighbours.Where(t => t.Valid && !occupied.Contains(t) && Find.WorldReachability.CanReach(f.A.Tile, t)).DefaultIfEmpty(PlanetTile.Invalid).First();
            Require(cross.Valid, "SKIP need an object-free reachable neighbour of the launch town");
            var caravan = f.Caravan(Faction.OfPlayer, cross); // the player caravan on the empty tile
            var ally = f.Party(LWPartyDefOf.LW_Merchants, tile: cross);
            var other = f.Party(LWPartyDefOf.LW_Merchants, goal: f.Far, tile: cross); // three groups share the tile
            WorldOverlay.ApplyMode(settings, Mode, null, true);
            Find.WorldCameraDriver.ResetAltitude();
            Find.WorldCameraDriver.JumpTo(ally.DrawPos);
            var layer = MovementChecks.Layer();
            Require(layer != null, "movement-sharedtile fixture established but Surface movement layer missing");
            Log.Message($"[LivingWorld:ui] sharedtile: fixture staged entries={layer.Snapshot.Entries.Count} tile={cross}");
            ExpectTraceRepaint(layer, rows => rows.Contains(WorldOverlay.ModeLabel(Mode).CapitalizeFirst()));
            int observedStep = step;
            var harmony = new Harmony("urekd.livingworld.test.uitour");
            var root = AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI));
            if (!Harmony.GetPatchInfo(root).Postfixes.Any(p => p.PatchMethod.Name == nameof(MovementFrameEnd)))
                harmony.Patch(root, postfix: new HarmonyMethod(typeof(UiTour), nameof(MovementFrameEnd)));
            int phase = 0, sub = 0;
            int iCaravan = -1, iAlly = -1, iOther = -1;
            long heldRevision = -1;
            int stallFrames = 0;
            string cycleText = "LW_Group_Tile_Cycle".Translate().Resolve();
            endMovementFrame = () =>
            {
                if (step != observedStep)
                {
                    endMovementFrame = null;
                    return;
                }
                var legend = layer.Snapshot.Legend;
                if (legend.PaintedFrame != Time.frameCount || !ExpectsTraceRepaint(layer)) return;
                var s = layer.Snapshot;
                bool held = Find.WorldSelector.SingleSelectedObject == ally && s.SelectedIndex == iAlly && s.Revision == heldRevision;
                switch (phase)
                {
                    case 0: // R9/N10: the indices are computed AFTER staging; the tile holds exactly the three fixtures.
                        if (iAlly < 0)
                        {
                            Require(s.CountAt(cross) == 3, $"sharedtile: tile is not exactly the three fixtures: {s.CountAt(cross)}");
                            iCaravan = s.IndexOf(caravan, false);
                            iAlly = s.IndexOf(ally, false);
                            iOther = s.IndexOf(other, false);
                            Require(iCaravan >= 0 && iAlly >= 0 && iOther >= 0, "sharedtile: group rows missing");
                            Require(!s.ShowDebug, "sharedtile: debug legend must stay off for the player-facing check");
                        }
                        if (sub == 0)
                        {
                            // R9: the first selection anchors the merchant programmatically — the world pick path
                            // (WorldSelector → UI.MousePositionOnUI → Input.mousePosition) reads the PHYSICAL GLFW
                            // mouse, which a headless run cannot synthesize. Every selection MOVING operation below
                            // is a real click whose outcome is asserted.
                            Find.WorldSelector.Select(ally, playSound: false);
                            sub = 2;
                        }
                        else if (Find.WorldSelector.SingleSelectedObject == ally && s.SelectedIndex == iAlly)
                        {
                            heldRevision = s.Revision;
                            phase = 1;
                        }
                        else if (++stallFrames % 120 == 1)
                            Log.Message($"[LivingWorld:ui] sharedtile: waiting for the anchored selection: sel={(Find.WorldSelector?.SingleSelectedObject)?.GetType().Name ?? "null"} SelectedIndex={s.SelectedIndex} want={iAlly}");
                        if (phase == 0 && sub == 2 && stallFrames > 240)
                            Require(false, $"sharedtile: the anchored selection never sampled (sel={(Find.WorldSelector?.SingleSelectedObject)?.GetType().Name ?? "null"})");
                        break;
                    case 1: // the painted player-facing rows: the count and the cycle hint (no stage line in this release).
                        if (!held) { phase = 0; sub = 2; break; }
                        Require(legend.VisibleRows.Contains("LW_Group_Tile_Count".Translate(3).Resolve()), "sharedtile: painted count missing");
                        Require(legend.VisibleRows.Contains(cycleText), "sharedtile: painted cycle hint missing");
                        phase = 2;
                        break;
                    case 2: // N11: a real click on the painted cycle control — the painted handle drives the move.
                        var row = legend.CycleRow();
                        Require(row.width > 0, "sharedtile: cycle row not painted");
                        Log.Message($"[LivingWorld:ui] sharedtile: cycle click 1 at {row.center} sel={(Find.WorldSelector?.SingleSelectedObject)?.GetType().Name ?? "null"} idx={s.SelectedIndex}");
                        InputAt(row.center);
                        phase = 3;
                        break;
                    case 3: // N15: the exact next group — the other merchant.
                        if (Find.WorldSelector.SingleSelectedObject != other || s.SelectedIndex != iOther)
                        {
                            if (++stallFrames % 120 == 1)
                                Log.Message($"[LivingWorld:ui] sharedtile: waiting for cycle 1: sel={(Find.WorldSelector?.SingleSelectedObject)?.GetType().Name ?? "null"} SelectedIndex={s.SelectedIndex} want={iOther}");
                            break;
                        }
                        phase = 4;
                        break;
                    case 4: // cycle click 2 crosses the kinds: the exact next row is the player caravan (N1).
                        var row2 = legend.CycleRow();
                        Require(row2.width > 0, "sharedtile: cycle row not painted");
                        Log.Message($"[LivingWorld:ui] sharedtile: cycle click 2 at {row2.center} idx={s.SelectedIndex}");
                        InputAt(row2.center);
                        phase = 5;
                        break;
                    case 5: // the caravan is selected through a real click — cycling works across row kinds.
                        if (Find.WorldSelector.SingleSelectedObject != caravan || s.SelectedIndex != iCaravan)
                        {
                            if (++stallFrames % 120 == 1)
                                Log.Message($"[LivingWorld:ui] sharedtile: waiting for cycle 2: sel={(Find.WorldSelector?.SingleSelectedObject)?.GetType().Name ?? "null"} SelectedIndex={s.SelectedIndex} want={iCaravan}");
                            break;
                        }
                        // cycle click 3 wraps back to the first merchant — the exact wrap (N15).
                        var row3 = legend.CycleRow();
                        Require(row3.width > 0, "sharedtile: cycle row not painted");
                        InputAt(row3.center);
                        phase = 6;
                        break;
                    case 6: // N15: the exact wrap — the selection is the first merchant again.
                        if (Find.WorldSelector.SingleSelectedObject != ally || s.SelectedIndex != iAlly)
                        {
                            if (++stallFrames % 120 == 1)
                                Log.Message($"[LivingWorld:ui] sharedtile: waiting for the wrap: sel={(Find.WorldSelector?.SingleSelectedObject)?.GetType().Name ?? "null"} SelectedIndex={s.SelectedIndex} want={iAlly}");
                            break;
                        }
                        // N15: membership phase — move BOTH peers off the tile WITHOUT removing them and without
                        // touching the selection; the sample revision must stay constant (tile crossings do not
                        // bump it), so the recomposition can only come from the membership change.
                        heldRevision = s.Revision;
                        other.Tile = f.B.Tile;
                        phase = 7;
                        break;
                    case 7: // peer 1 left: the count follows to 2, both rows stay, selection and revision constant.
                        if (!held || s.CountAt(cross) != 2)
                        {
                            if (++stallFrames % 120 == 1)
                                Log.Message($"[LivingWorld:ui] sharedtile: waiting for peer 1: count={s.CountAt(cross)} held={held} rev={s.Revision}/{heldRevision}");
                            break;
                        }
                        Require(legend.VisibleRows.Contains("LW_Group_Tile_Count".Translate(2).Resolve()),
                            "sharedtile: the count did not follow the membership");
                        Require(legend.VisibleRows.Contains(cycleText), "sharedtile: the cycle row left with one peer gone");
                        caravan.Tile = f.A.Tile; // NOT B: the caravan's public destination is B, and a destination row that
                                                  // collapsed into the current tile would change the row (and the revision)
                        phase = 8;
                        break;
                    case 8: // N15: peer 2 left — a lone tile: the count and cycle rows disappear, nothing removed.
                        if (!held || s.CountAt(cross) != 1)
                        {
                            if (++stallFrames % 120 == 1)
                                Log.Message($"[LivingWorld:ui] sharedtile: waiting for peer 2: count={s.CountAt(cross)} held={held} rev={s.Revision}/{heldRevision}");
                            break;
                        }
                        Require(!legend.VisibleRows.Contains("LW_Group_Tile_Count".Translate(2).Resolve())
                            && !legend.VisibleRows.Contains(cycleText),
                            "sharedtile: the count or cycle row survived a lone tile");
                        Require(s.IndexOf(other, false) >= 0 && s.IndexOf(caravan, false) >= 0,
                            "sharedtile: a peer was removed instead of moved (N10/N15)");
                        other.Tile = cross; // the peer returns — membership alone brings the rows back
                        phase = 9;
                        break;
                    case 9: // N15: the peer is back — the count and cycle rows return, selection and revision constant.
                        if (!held || s.CountAt(cross) != 2)
                        {
                            if (++stallFrames % 120 == 1)
                                Log.Message($"[LivingWorld:ui] sharedtile: waiting for the peer back: count={s.CountAt(cross)} held={held} rev={s.Revision}/{heldRevision}");
                            break;
                        }
                        Require(legend.VisibleRows.Contains("LW_Group_Tile_Count".Translate(2).Resolve()),
                            "sharedtile: the count row did not return");
                        Require(legend.VisibleRows.Contains(cycleText), "sharedtile: the cycle row did not return");
                        endMovementFrame = null;
                        Log.Message($"[LivingWorld:ui] movement-sharedtile staged entries={s.Entries.Count} shared=3 tile={cross} " +
                            $"selected merchant->{iOther}->caravan->{iCaravan}->merchant cycle=real-clicks exact-wrap=yes " +
                            $"membership=peers-moved selection+revision-constant rows=disappeared-and-returned");
                        // Ready only once the whole player-facing sequence proved itself.
                        TraceRepaint(layer, legend.VisibleRows);
                        break;
                }
            };
            Log.Message($"[LivingWorld:ui] shared-tile staged entries={layer.Snapshot.Entries.Count} tile={ally.Tile}");
        }
    }
}