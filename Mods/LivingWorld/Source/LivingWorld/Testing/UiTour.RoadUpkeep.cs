using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        static partial void RegisterRoadUpkeepTour() => AddTraceStep("road-upkeep", RoadUpkeepStep);

        /// <summary>Select an existing road stretch and verify its upkeep facts in the Local traces tab against the live def.</summary>
        private static void RoadUpkeepStep()
        {
            CleanUpInvite();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            LivingWorldComponent comp = TraceContext.Live;
            PlanetLayer surface = Roads.Surface();
            Map home = Neighbourhood.Home;
            if (comp?.roadState == null || !Roads.Active || home == null || Roads.SurfaceId(surface, home.Tile) < 0)
                throw new InvalidOperationException("road-upkeep SKIP: roads and a live surface colony are required");

            RoadState ledger = comp.roadState;
            var candidates = ledger.edges.Where(e => e?.WrittenDef != null).Select(e =>
            {
                Roads.SplitKey(e.key, out int a, out int b);
                return (Edge: e, Tile: new PlanetTile(a, surface), Neighbor: b);
            }).Where(x => Roads.SurfaceId(surface, x.Tile) >= 0 && (uint)x.Neighbor < (uint)surface.TilesCount)
                .Select(x => (x, Line: WITab_LocalTraces.RoadUpkeepLine(comp, Roads.SurfaceId(surface, x.Tile), x.Neighbor)))
                .OrderByDescending(x => x.Line != null) // a stretch with a distinct fact first: the shot shows the second line
                .ThenBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.x.Tile))
                .ToArray();
            if (candidates.Length == 0)
                throw new InvalidOperationException("road-upkeep SKIP: no existing road link in this world");

            Action restoreSelection = RoadChecks.PreserveRoadSelection(comp.world.UI);
            TimeSpeed oldSpeed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                try { restoreSelection(); }
                finally { Find.TickManager.CurTimeSpeed = oldSpeed; }
            });

            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            CameraJumper.TryShowWorld();
            var (edge, tile, neighbor) = candidates[0].x;

            void WaitCamera()
            {
                // The first world camera reset selects the home tile; wait it out before selecting.
                if (!Find.WorldInterface.everReset || !Find.WorldCamera.gameObject.activeInHierarchy || LongEventHandler.AnyEventNowOrWaiting)
                {
                    nextFrame = WaitCamera;
                    return;
                }
                Find.WorldSelector.ClearSelection();
                CameraJumper.TryJump(tile);
                Find.WorldCameraDriver.ResetAltitude();
                nextFrame = SelectAndVerify;
            }

            void SelectAndVerify()
            {
                if (!Find.WorldInterface.everReset || !Find.WorldCamera.gameObject.activeInHierarchy || LongEventHandler.AnyEventNowOrWaiting)
                {
                    nextFrame = SelectAndVerify;
                    return;
                }
                Find.WorldSelector.ClearSelection(); // the jump's camera reset may have replaced the selection again
                WorldSelector selector = comp.world.UI.selector;
                selector.SelectedLayer = surface;
                selector.SelectedTile = tile;
                if (!TraceSelection.TryGet(out TraceSelection selection)
                    || selection.TileIndex != Roads.SurfaceId(surface, tile) || selection.Layer != surface)
                {
                    TraceSelection.TryGet(out TraceSelection got);
                    throw new InvalidOperationException($"road-upkeep FAIL: the selection did not stick on tile {tile} "
                        + $"(got tile {got.TileIndex}, layer matches={ReferenceEquals(got.Layer, surface)}, wanted tile {Roads.SurfaceId(surface, tile)} on the surface layer)");
                }
                // Verify against the LIVE def: the ledger's written def can be stale and would reject the live row.
                RoadDef liveDef = default;
                bool visibleLink = false;
                foreach ((int n, RoadDef d) in WITab_LocalTraces.VisibleRoadLinks(selection))
                    if (n == neighbor) { liveDef = d; visibleLink = true; break; }
                if (!visibleLink)
                    throw new InvalidOperationException($"road-upkeep FAIL: the selected tile {selection.TileIndex} shows no visible link to tile {neighbor}");
                string expected = WITab_LocalTraces.RoadUpkeepLine(comp, selection.TileIndex, neighbor);
                string linkLine = WITab_LocalTraces.RoadLinkRow(selection, neighbor, liveDef,
                    WITab_LocalTraces.RoadSupport(ledger, ledger.Edge(Roads.EdgeKey(selection.TileIndex, neighbor)), liveDef));
                if (string.IsNullOrEmpty(expected))
                    Log.Message("[LivingWorld:ui] road-upkeep: no stretch in this world carries a fact the link line lacks; verifying the single quiet line");
                else
                    Log.Message($"[LivingWorld:ui] road-upkeep: selected tile {selection.TileIndex} ({tile}), neighbour {neighbor}, "
                        + $"expected upkeep: {expected}");
                bool mismatchLogged = false;
                var panel = (WITab_LocalTraces)InspectTabManager.GetSharedInstance(typeof(WITab_LocalTraces));
                panel.OnOpen();
                comp.world.UI.inspectPane.OpenTabType = typeof(WITab_LocalTraces);
                ExpectTraceRepaint(panel, rows =>
                {
                    // The block is the link line with the upkeep line directly under it; an extra quiet row cannot stand in.
                    int at = -1;
                    for (int i = 0; i < rows.Count; i++) if (rows[i] == linkLine) { at = i; break; }
                    bool ok = at >= 0 && (expected == null || (at + 1 < rows.Count && rows[at + 1] == expected));
                    if (!ok && !mismatchLogged)
                    {
                        mismatchLogged = true;
                        Log.Message($"[LivingWorld:ui] road-upkeep FAIL: tile {selection.TileIndex}, neighbour {neighbor}; "
                            + $"visible rows: {string.Join(" | ", rows)}; wanted block: {linkLine} + {expected ?? "(none)"}");
                    }
                    return ok;
                });
            }

            nextFrame = WaitCamera;
        }
    }
}