using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// One upright relation mark per marked world group, drawn
    /// in a single repaint pass between the expanding icons and the selection UI.
    ///
    /// Meaning (truth rule): friendly = the player's faction or a known ally, enemy = a known hostile owner. Neutral,
    /// unknown, hidden or missing owners get no mark. Nothing is inferred from swords, a siege, cargo, orders or a
    /// private destination, and the relation is resolved afresh on every repaint (<see cref="MovementOverlay.RelationOf"/>).
    ///
    /// One atlas, one material, one screen-space mesh per repaint. The pass is independent of the movement overlay
    /// mode: it runs whenever the style is not Off, on any layer, overlay on or off.
    /// </summary>
    internal static class RelationMarks
    {
        /// <summary>The base size of an expanded icon in UI points (vanilla's WorldObjectIconSize).</summary>
        internal const float BasePoints = 30f;

        // Placement in UI points, relative to the visible icon.
        internal const float BadgeInset = 2f;      // 01: 2 in from both lower-right edges
        internal const float SignAbove = 7f;       // 02: centred 7 above the top
        internal const float UnderlineBelow = 5f;  // 03: centred 5 below the bottom

        // The atlas cell geometry produced by .work/scripts/make-relation-marks-atlas.py:
        // 1024x256, one row of six 160 px cells holding 128 px art.
        private const float AtlasWidth = 1024f, AtlasHeight = 256f, Cell = 160f, Art = 128f;

        /// <summary>The sprite pair for a style, as atlas cell indices (0-based, left to right).</summary>
        private static readonly Dictionary<RelationMarkStyle, (int Friendly, int Enemy)> Cells = new()
        {
            [RelationMarkStyle.Badges] = (0, 1),
            // User decision: style 02 reuses style 01's enemy mark (the warning triangle); its friendly heart stays.
            [RelationMarkStyle.Signs] = (2, 1),
            [RelationMarkStyle.Underlines] = (4, 5),
        };

        private static Texture2D atlas;
        private static int removal = LivingWorldMod.RemovalRevision;

        internal static long Builds { get; private set; }
        internal static long Marks { get; private set; }
        internal static long Skipped { get; private set; }

        /// <summary>The atlas cell rect of one sprite, in Unity's flipped-V UV convention.</summary>
        internal static Rect CellRect(int index)
        {
            float x = index % 6 * Cell + (Cell - Art) / 2f;
            float y = index / 6 * Cell + (Cell - Art) / 2f;
            return new Rect(x / AtlasWidth, 1f - (y + Art) / AtlasHeight, Art / AtlasWidth, Art / AtlasHeight);
        }

        /// <summary>True when the marks can show at all: a live component in the current world that is not prepared
        /// for removal, with the removal boundary consumed. This is the gate <see cref="Style"/> applies before it
        /// reads the setting; the world button follows it, so the button goes dark where Style is forced Off
        /// (review N12).</summary>
        internal static bool Live
        {
            get
            {
                if (removal != LivingWorldMod.RemovalRevision) SyncRemoval();
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                return comp != null && !comp.preparedForRemoval && comp.world == Find.World;
            }
        }

        /// <summary>The style in effect, or Off when the mod is prepared for removal or no world component is live.</summary>
        internal static RelationMarkStyle Style => Live ? LivingWorldMod.Settings.relationMarks : RelationMarkStyle.Off;

        /// <summary>Consume an old removal boundary the way <see cref="MovementOverlay.Reset"/> re-syncs its copy:
        /// the revision alone gates nothing (the component gate in <see cref="Live"/> is the truth), so marks come
        /// back after a prepare-for-removal is reversed, on a reload, a new game or another save, instead of staying
        /// Off for the rest of the session (review N6).</summary>
        private static void SyncRemoval()
        {
            removal = LivingWorldMod.RemovalRevision;
            Clear();
        }

        /// <summary>Clears the cached atlas reference and the counters (world, layer or removal revision changed).</summary>
        internal static void Clear()
        {
            atlas = null;
            Marks = 0;
            Skipped = 0;
        }

        // ---------------------------------------------------------------- drawing

        /// <summary>
        /// The one repaint pass: a postfix on the expanding-icon draw, so the marks land between the icons and the
        /// selection UI (WorldInterface.cs:91-95). It never mutates the sim and never reads a cached relation.
        /// </summary>
        [HarmonyPatch(typeof(ExpandableWorldObjectsUtility), nameof(ExpandableWorldObjectsUtility.ExpandableWorldObjectsOnGUI))]
        private static class Patch_ExpandableWorldObjectsOnGUI
        {
            private static void Postfix() => Draw();
        }

        private static void Draw()
        {
            if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing) return;
            // Review N11: the pass is a postfix on every GUI event; only Repaint may draw, so the ScreenRect and
            // RelationOf scan runs once per frame and the perf counters count frames, not events.
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            if (removal != LivingWorldMod.RemovalRevision) SyncRemoval();
            RelationMarkStyle style = Style;
            if (style == RelationMarkStyle.Off || !Cells.TryGetValue(style, out var cells)) { Clear(); return; }
            if (!DebugViewSettings.drawWorldObjects || Scribe.mode != LoadSaveMode.Inactive) { Skipped++; return; }
            PlanetLayer layer = PlanetLayer.Selected;
            if (layer == null || !layer.Visible || Find.WorldCamera == null) { Skipped++; return; }
            Texture2D tex = atlas ??= ContentFinder<Texture2D>.Get("LivingWorld/UI/RelationMarks", reportFailure: true);
            if (tex == null) { Skipped++; return; }

            float transition = ExpandableWorldObjectsUtility.RawTransitionPct;
            float tilePixels = GenWorldUI.CurUITileSize();
            int drawn = 0;
            foreach (WorldObject o in Find.WorldObjects.AllWorldObjects)
            {
                if (o is not (WorldParty or Caravan or TravellingTransporters or Gravship)) continue;
                if (o is WorldParty { MovementCleanupPending: true } || o.Destroyed || !o.Spawned) continue;
                if (!Invitations.TryTile(o.Tile, out var on) || on != layer) continue;
                if (o.HiddenBehindTerrainNow()) continue;
                MovementRelation relation = MovementOverlay.RelationOf(o.Faction);
                if (relation == MovementRelation.Unknown) continue; // neutral, unknown, hidden: no mark (truth rule)
                Rect rect = ScreenRect(o, transition, tilePixels);
                if (rect.width <= 0f || rect.height <= 0f) continue;
                rect = Placed(rect, style, relation);
                if (!TrySnap(rect, out Rect snapped)) continue;
                DrawMark(tex, cells, relation, snapped); // r3-astra A8: the SNAPPED rect is the one drawn
                drawn++;
            }
            Marks = drawn;
            if (drawn == 0) { Skipped++; return; }
            Builds++;
        }

        /// <summary>
        /// The icon's own screen rect, blended from the projected close-zoom quad to the expanded rect through the
        /// fade. Expanded and orbit use the real <see cref="ExpandableWorldObjectsUtility.ExpandedIconScreenRect"/>
        /// (size modifiers included); the close surface pass projects the visible 0.7-tile quad around the
        /// interpolated DrawPos. Space has no close quad, so orbit stays on the expanded rect alone.
        /// </summary>
        private static Rect ScreenRect(WorldObject o, float transition, float tilePixels)
        {
            Rect expanded = ExpandableWorldObjectsUtility.ExpandedIconScreenRect(o);
            if (o.Tile.LayerDef.isSpace || tilePixels <= 0f) return expanded;
            // The group's own art is drawn with WorldParty.CloseZoomRotation (-90); a square mark's screen bounds are
            // rotation invariant, so the projected quad is the same square at either angle.
            float size = 0.7f * tilePixels;
            Vector2 centre = o.ScreenPos();
            var close = new Rect(centre.x - size / 2f, centre.y - size / 2f, size, size);
            if (transition >= 1f) return expanded;
            return Rect.MinMaxRect(
                Mathf.LerpUnclamped(close.xMin, expanded.xMin, transition),
                Mathf.LerpUnclamped(close.yMin, expanded.yMin, transition),
                Mathf.LerpUnclamped(close.xMax, expanded.xMax, transition),
                Mathf.LerpUnclamped(close.yMax, expanded.yMax, transition));
        }

        /// <summary>The mark's own rect, placed beside its icon and scaled with it.</summary>
        private static Rect Placed(Rect icon, RelationMarkStyle style, MovementRelation relation)
        {
            float scale = icon.width / BasePoints;
            float size = 16f * scale;
            bool friendly = relation == MovementRelation.Friendly;
            switch (style)
            {
                case RelationMarkStyle.Badges:
                    // 2 in from both lower-right edges.
                    return new Rect(icon.xMax - BadgeInset * scale - size, icon.yMax - BadgeInset * scale - size, size, size);
                case RelationMarkStyle.Signs:
                    // Centred 7 above the top.
                    return new Rect(icon.x + icon.width / 2f - size / 2f, icon.y - SignAbove * scale - size, size, size);
                default:
                    // Centred 5 below the bottom; the underline art fills 70 of the 128 px cell, so the square is widened.
                    float wide = size * (AtlasHeight / 70f);
                    return new Rect(icon.x + icon.width / 2f - wide / 2f, icon.yMax + UnderlineBelow * scale, wide, size);
            }
        }

        /// <summary>Snap to physical pixels once and require the mark to be on screen; the snapped rect is the
        /// one handed to the draw (r3-astra A8: the old version rounded a by-value copy for the overlap check
        /// alone, so GUI.DrawTexture received the original fractional rectangle).</summary>
        internal static bool TrySnap(Rect rect, out Rect snapped)
        {
            float scale = Mathf.Max(0.01f, Prefs.UIScale);
            snapped = new Rect(
                Mathf.Round(rect.x * scale) / scale,
                Mathf.Round(rect.y * scale) / scale,
                Mathf.Round(rect.width * scale) / scale,
                Mathf.Round(rect.height * scale) / scale);
            return new Rect(0f, 0f, UI.screenWidth, UI.screenHeight).Overlaps(snapped);
        }

        /// <summary>
        /// One quad from the shared atlas, selected by UV. Every mark uses this one texture and the GUI's one
        /// material, so Unity's IMGUI batcher merges the pass into a single draw call.
        /// </summary>
        private static void DrawMark(Texture2D tex, (int Friendly, int Enemy) cells, MovementRelation relation, Rect rect)
        {
            Rect uv = CellRect(relation == MovementRelation.Friendly ? cells.Friendly : cells.Enemy);
            GUI.DrawTextureWithTexCoords(rect, tex, uv);
        }
    }
}
