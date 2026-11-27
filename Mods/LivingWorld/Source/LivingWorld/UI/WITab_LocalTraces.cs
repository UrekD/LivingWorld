using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    internal readonly struct TraceSelection
    {
        internal readonly LivingWorldComponent Component;
        internal readonly WorldObject Object;
        internal readonly PlanetLayer Layer;
        internal readonly int TileIndex;

        private TraceSelection(LivingWorldComponent component, WorldObject obj, PlanetLayer layer, int tileIndex)
        {
            Component = component;
            Object = obj;
            Layer = layer;
            TileIndex = tileIndex;
        }

        internal static bool TryGet(out TraceSelection selection)
        {
            selection = default;
            LivingWorldComponent comp = TraceContext.Live;
            WorldInterface ui = comp?.world.UI;
            WorldSelector selector = ui?.selector;
            if (ui?.inspectPane == null || selector == null || selector.NumSelectedObjects > 1) return false;

            WorldObject obj = selector.SingleSelectedObject;
            if (selector.NumSelectedObjects == 1 && (obj == null || obj.Destroyed || comp.world.worldObjects?.Contains(obj) != true))
                return false;

            PlanetTile tile = obj?.Tile ?? selector.SelectedTile;
            PlanetLayer layer = Territory.LayerOf(tile);
            if (layer == null) return false;
            selection = new TraceSelection(comp, obj, layer, tile.tileId);
            return true;
        }

        internal bool IsCurrent => TryGet(out TraceSelection now) && Component == now.Component && Object == now.Object
            && Layer == now.Layer && TileIndex == now.TileIndex;
    }

    public partial class WITab_LocalTraces : WITab
    {
        private Vector2 scroll;

        public WITab_LocalTraces()
        {
            labelKey = "LW_Tab_LocalTraces";
            size = new Vector2(460f, 260f);
        }

        static partial void PlacesAvailable(TraceSelection selection, ref bool available);
        static partial void AppendPlaces(TraceSelection selection, List<string> rows);
        static partial void RoadsAvailable(TraceSelection selection, ref bool available);
        static partial void AppendRoads(TraceSelection selection, List<string> rows);

        static partial void DeedPlacesAvailable(TraceSelection selection, ref bool available);
        static partial void AppendDeedPlaces(TraceSelection selection, List<string> rows);

        internal static bool HasSections(TraceSelection selection)
        {
            bool places = false, roads = false, deeds = false;
            PlacesAvailable(selection, ref places);
            RoadsAvailable(selection, ref roads);
            DeedPlacesAvailable(selection, ref deeds);
            return places || roads || deeds;
        }

        public override bool IsVisible => TraceSelection.TryGet(out TraceSelection selection) && HasSections(selection) && selection.IsCurrent;

        public override void OnOpen() => scroll = Vector2.zero;

        internal static List<string> TraceRows(TraceSelection selection)
        {
            var rows = new List<string>();
            AppendDeedPlaces(selection, rows);
            AppendPlaces(selection, rows);
            AppendRoads(selection, rows);
            return rows;
        }

        protected override void FillTab()
        {
            if (!TraceSelection.TryGet(out TraceSelection selection)) return;
            List<string> rows = TraceRows(selection);
            if (rows.Count == 0 || !selection.IsCurrent) return;

            Rect outer = new Rect(10f, 24f, size.x - 20f, size.y - 34f);
            float width = outer.width - 16f;
            GameFont oldFont = Text.Font;
            bool oldWrap = Text.WordWrap;
            Text.Font = GameFont.Small;
            Text.WordWrap = true;
            var heights = new float[rows.Count];
            float height = 0f;
            for (int i = 0; i < rows.Count; i++)
            {
                heights[i] = Text.CalcHeight(rows[i], width) + 4f;
                height += heights[i];
            }

            List<string> visibleRows = Testing.UiTour.ExpectsTraceRepaint(this) ? new List<string>() : null;
            Widgets.BeginScrollView(outer, ref scroll, new Rect(0f, 0f, width, height));
            try
            {
                float y = 0f;
                for (int i = 0; i < rows.Count; i++)
                {
                    Widgets.Label(new Rect(0f, y, width, heights[i]), rows[i]);
                    if (y >= scroll.y && y + heights[i] - 4f <= scroll.y + outer.height)
                        visibleRows?.Add(rows[i]);
                    y += heights[i];
                }
            }
            finally
            {
                Widgets.EndScrollView();
                Text.Font = oldFont;
                Text.WordWrap = oldWrap;
            }
            if (visibleRows != null) Testing.UiTour.TraceRepaint(this, visibleRows);
        }
    }

    [HarmonyPatch(typeof(WorldInspectPane), nameof(WorldInspectPane.CurTabs), MethodType.Getter)]
    internal static class Patch_WorldInspectPane_CurTabs_Traces
    {
        internal static void Postfix(WorldInspectPane __instance, bool __runOriginal, ref IEnumerable<InspectTabBase> __result)
        {
            if (!__runOriginal || __instance == null || !TraceSelection.TryGet(out TraceSelection selection)
                || selection.Component.world.UI.inspectPane != __instance || !WITab_LocalTraces.HasSections(selection)) return;

            __result = WithLocalTraces(__result, selection);
        }

        private static IEnumerable<InspectTabBase> WithLocalTraces(IEnumerable<InspectTabBase> source, TraceSelection selection)
        {
            bool seen = false;
            if (source != null)
            {
                foreach (InspectTabBase tab in source)
                {
                    if (tab?.GetType() == typeof(WITab_LocalTraces))
                    {
                        if (seen) continue;
                        seen = true;
                    }
                    yield return tab;
                }
            }
            if (!seen && selection.IsCurrent && WITab_LocalTraces.HasSections(selection))
                yield return InspectTabManager.GetSharedInstance(typeof(WITab_LocalTraces));
        }
    }
}
