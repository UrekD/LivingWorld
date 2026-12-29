using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What a replay step did to a town.</summary>
    internal enum TownChange : byte { None, Appeared, Fell, ChangedHands }

    /// <summary>The world map while the history replays: the live town icons give way to those of the recorded picture, what the
    /// step changed stands out, and the view turns to the event until the player moves it. Roads and ruins stay as they are now.</summary>
    [HarmonyPatch]
    internal static class HistoryReplayMap
    {
        private const float IconPoints = RelationMarks.BasePoints;
        private const float PulsePerSecond = 1.5f, PulseGrowth = 0.45f;
        private const float BracketPoints = 58f, BracketScale = 0.4f;
        private const float TurnRate = 4f;           // the part of the remaining way left after a second: e^-4
        private const float TurnedDegrees = 0.5f;
        private const float ViewAltitude = 220f;     // the site page starts at 550, where the towns' land is hidden under their icons
        private const float MaxSinLatitude = 0.966f; // the world camera refuses to look closer to a pole
        private const float MovedChord = 0.001f;     // on the unit sphere: rounding stays far below it, a drag far above

        private static TerritorySource[] shown; // null: no replay on the map
        private static ChronicleEntry shownEvent;
        private static readonly Dictionary<int, TownChange> changes = new Dictionary<int, TownChange>(); // by surface tile
        private static readonly Dictionary<int, TerritorySource> formerTowns = new Dictionary<int, TerritorySource>(); // fallen or taken, as they were

        private static bool following = true, turnAsked, turning, approached;
        private static Vector3? lastLook; // where the view was left at the last draw
        private static PlanetTile lastSelected = PlanetTile.Invalid;
        private static float lastDrawAt;

        /// <summary>true while a recorded picture is on the map in place of the live towns.</summary>
        internal static bool Showing => shown != null;

        /// <summary>What the step on the map did to the town of this surface tile.</summary>
        internal static TownChange ChangeAt(int tile) => changes.TryGetValue(tile, out TownChange change) ? change : TownChange.None;

        /// <summary>The tiles whose towns the step on the map changed.</summary>
        internal static int ChangeCount => changes.Count;

        /// <summary>false once the player took the view over: the replay leaves it alone until a step by hand.</summary>
        internal static bool Following => following;

        /// <summary>true while the view is on its way to the event.</summary>
        internal static bool Turning => following && (turnAsked || turning);

        /// <summary>Puts a recorded picture on the map. Events of one picture keep the marks of what it changed.</summary>
        internal static void Show(TerritorySource[] before, TerritorySource[] now, ChronicleEntry e)
        {
            bool first = shown == null;
            if (!ReferenceEquals(now, shown))
            {
                shown = now;
                CollectChanges(before, now, changes, formerTowns);
            }
            shownEvent = e;
            turnAsked = true;
            if (first) RedrawTownMeshes();
        }

        /// <summary>A step by hand takes the view back to the events, from wherever the player left it.</summary>
        internal static void FollowAgain()
        {
            following = true;
            lastLook = null;
        }

        /// <summary>The towns that appeared, fell or changed hands between two pictures, by tile.</summary>
        internal static void CollectChanges(TerritorySource[] before, TerritorySource[] now, Dictionary<int, TownChange> into, Dictionary<int, TerritorySource> former)
        {
            into.Clear();
            former.Clear();
            if (before == null) return;
            foreach (TerritorySource s in before)
                if (s.obj is Settlement) former[s.tile] = s;
            foreach (TerritorySource s in now)
            {
                if (s.obj is not Settlement) continue;
                if (!former.TryGetValue(s.tile, out TerritorySource old)) into[s.tile] = TownChange.Appeared;
                else if (old.factionId != s.factionId) into[s.tile] = TownChange.ChangedHands;
                else former.Remove(s.tile);
            }
            foreach (int tile in former.Keys)
                if (!into.ContainsKey(tile)) into[tile] = TownChange.Fell;
        }

        /// <summary>Statics only: a new world calls it on the thread that generates it.</summary>
        internal static void Clear()
        {
            shown = null;
            shownEvent = null;
            changes.Clear();
            formerTowns.Clear();
            following = true;
            turnAsked = turning = approached = false;
            lastLook = null;
            lastSelected = PlanetTile.Invalid;
            lastDrawAt = 0f;
        }

        /// <summary>The close-zoom markers are one mesh: it is printed again without the live towns, and with them at the end.</summary>
        internal static void RedrawTownMeshes()
        {
            World world = Find.World;
            if (world?.renderer != null && world.grid?.Surface != null) world.renderer.SetDirty<WorldDrawLayer_WorldObjects_Expandable>(world.grid.Surface);
        }

        // Travelling groups have a dynamic drawer, which would put the close-zoom art in place of a hidden icon; they stay. So do ruins: no picture draws them.
        [HarmonyPostfix, HarmonyPatch(typeof(ExpandableWorldObjectsUtility), nameof(ExpandableWorldObjectsUtility.HiddenByRules))]
        private static void HideLiveIcon(WorldObject wo, ref bool __result)
        {
            if (shown != null && !wo.def.useDynamicDrawer && wo is not DestroyedSettlement && !wo.Tile.LayerDef.isSpace) __result = true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(WorldDrawLayer_WorldObjects_Expandable), "ShouldSkip")]
        private static void SkipLiveMarker(WorldObject worldObject, ref bool __result)
        {
            if (shown != null && worldObject is not DestroyedSettlement && !worldObject.Tile.LayerDef.isSpace) __result = true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ExpandableWorldObjectsUtility), nameof(ExpandableWorldObjectsUtility.ExpandableWorldObjectsOnGUI))]
        private static void DrawPicture()
        {
            if (shown == null || Event.current.type != EventType.Repaint) return;
            PlanetLayer surface = Find.WorldGrid?.Surface;
            if (surface == null || PlanetLayer.Selected != surface || Find.WorldCamera == null) return;
            FollowEvent(surface);
            float pulse = 1f + PulseGrowth * Mathf.Abs(Mathf.Sin(Time.realtimeSinceStartup * PulsePerSecond * Mathf.PI));
            try
            {
                foreach (TerritorySource s in shown)
                    if (!changes.ContainsKey(s.tile)) DrawIcon(surface, s, 1f, 1f, Vector2.zero);
                foreach (TerritorySource s in shown) // the changed ones over their neighbours
                {
                    if (!changes.TryGetValue(s.tile, out TownChange change)) continue;
                    DrawIcon(surface, s, s.obj is Settlement ? pulse : 1f, 1f, Vector2.zero);
                    // Taken: the owner it had, small beside it.
                    if (change == TownChange.ChangedHands && s.obj is Settlement)
                        DrawIcon(surface, formerTowns[s.tile], 0.6f, 0.8f, new Vector2(-IconPoints * 0.75f, IconPoints * 0.5f));
                }
                foreach (KeyValuePair<int, TerritorySource> town in formerTowns)
                {
                    if (changes[town.Key] != TownChange.Fell || !DrawIcon(surface, town.Value, 1f, 0.5f, Vector2.zero)) continue;
                    GUI.color = Color.white;
                    GUI.DrawTexture(Around(ScreenPoint(surface, town.Key), IconPoints * 0.8f * pulse), Widgets.CheckboxOffTex);
                }
                GUI.color = Color.white;
                if (EventTile(surface, out int tile) && OnScreen(surface, tile, out Vector2 at))
                    SelectionDrawerUtility.DrawSelectionOverlayOnGUI(shownEvent, Around(at, BracketPoints), BracketScale, 0f);
            }
            finally
            {
                GUI.color = Color.white;
            }
        }

        private static bool DrawIcon(PlanetLayer surface, TerritorySource s, float size, float alpha, Vector2 offset)
        {
            Texture2D icon = s.obj is Settlement ? s.faction?.def.FactionIcon : s.obj?.def.ExpandingIconTexture;
            if (icon == null || !OnScreen(surface, s.tile, out Vector2 at)) return false;
            Color color = s.faction != null ? s.color : Color.white;
            color.a = alpha;
            GUI.color = color;
            GUI.DrawTexture(Around(at + offset, IconPoints * size), icon);
            return true;
        }

        private static Rect Around(Vector2 centre, float size) => new Rect(centre.x - size / 2f, centre.y - size / 2f, size, size);

        private static Vector2 ScreenPoint(PlanetLayer surface, int tile) => GenWorldUI.WorldToUIPosition(surface.GetTileCenter(tile));

        private static bool OnScreen(PlanetLayer surface, int tile, out Vector2 at)
        {
            Vector3 centre = surface.GetTileCenter(tile);
            at = GenWorldUI.WorldToUIPosition(centre);
            return at.x > -IconPoints && at.y > -IconPoints && at.x < UI.screenWidth + IconPoints && at.y < UI.screenHeight + IconPoints
                && !WorldRendererUtility.HiddenBehindTerrainNow(centre);
        }

        private static bool EventTile(PlanetLayer surface, out int tile)
        {
            tile = -1;
            if (shownEvent == null || Territory.LayerOf(shownEvent.tile) != surface) return false;
            tile = shownEvent.tile.tileId;
            return true;
        }

        /// <summary>Turns the view to an event outside the middle of the screen. A drag or a tile picked by the player ends that until
        /// a step by hand: the player is choosing a site.</summary>
        private static void FollowEvent(PlanetLayer surface)
        {
            float now = Time.realtimeSinceStartup, dt = Mathf.Min(now - lastDrawAt, 0.1f);
            lastDrawAt = now;
            if (!following) return;
            WorldCameraDriver driver = Find.WorldCameraDriver;
            Vector3 look = driver.CurrentlyLookingAtPointOnSphere;
            PlanetTile selected = Find.WorldSelector.SelectedTile;
            if (lastLook.HasValue && ((look - lastLook.Value).magnitude > MovedChord || selected != lastSelected))
            {
                following = false;
                return;
            }
            lastLook = look;
            lastSelected = selected;
            if (!EventTile(surface, out int tile)) { turning = false; return; }
            if (turnAsked)
            {
                turnAsked = false;
                if (!approached) // once: from then on the height is the player's
                {
                    approached = true;
                    try
                    {
                        // Only the first zoom needs this private field. World construction also calls Clear.
                        var desiredAltitude = AccessTools.FieldRefAccess<WorldCameraDriver, float>("desiredAltitude");
                        ref float altitude = ref desiredAltitude(driver);
                        altitude = Mathf.Min(altitude, ViewAltitude);
                    }
                    catch (System.Exception e)
                    {
                        following = false;
                        LWLog.Warning($"Replay camera follow disabled ({e.GetBaseException().Message})");
                        return;
                    }
                }
                var middle = new Rect(UI.screenWidth * 0.2f, UI.screenHeight * 0.25f, UI.screenWidth * 0.32f, UI.screenHeight * 0.45f); // clear of the panel
                turning = !OnScreen(surface, tile, out Vector2 at) || !middle.Contains(at);
            }
            if (!turning) return;
            Vector3 target = LookTarget(surface.GetTileCenter(tile));
            driver.JumpTo(Vector3.Slerp(look, target, 1f - Mathf.Exp(-dt * TurnRate)));
            lastLook = driver.CurrentlyLookingAtPointOnSphere;
            turning = Vector3.Angle(lastLook.Value, target) > TurnedDegrees;
        }

        /// <summary>The direction to look in for a tile, kept off the poles.</summary>
        internal static Vector3 LookTarget(Vector3 centre)
        {
            Vector3 dir = centre.normalized;
            if (Mathf.Abs(dir.y) <= MaxSinLatitude) return dir;
            var flat = new Vector3(dir.x, 0f, dir.z);
            flat = flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector3.forward;
            flat *= Mathf.Sqrt(1f - MaxSinLatitude * MaxSinLatitude);
            return new Vector3(flat.x, Mathf.Sign(dir.y) * MaxSinLatitude, flat.z);
        }
    }

    /// <summary>The left and right arrow keys step the open replay, so they do not turn the world as well; A and D still do.</summary>
    [HarmonyPatch(typeof(WorldCameraDriver), nameof(WorldCameraDriver.WorldCameraDriverOnGUI))]
    internal static class Patch_WorldCameraDriver_ReplayArrows
    {
        private static void Postfix(ref Vector2 ___desiredRotation)
        {
            if (WorldHistory.ReplayPanel != null && HistoryReplayPanel.TakesKeys && (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.RightArrow)))
                ___desiredRotation.x = 0f;
        }
    }
}
