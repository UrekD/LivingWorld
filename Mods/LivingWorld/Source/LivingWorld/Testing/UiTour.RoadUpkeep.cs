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

        /// <summary>
        /// 5.4's tour step (review 12, F8): select one existing road stretch and see its upkeep facts in the Local traces
        /// tab. The camera is waited for before anything is selected (the first world camera reset replaces the chosen
        /// tile), the selection happens after the jump, the live pane and the selected tile are verified, and the target
        /// pair is brought into view before the repaint is expected. The exact visible link block is verified against the
        /// LIVE def (a stale written def may not reject the live row): the link line, and directly under it the upkeep
        /// line when the stretch carries one. A stretch that carries a fact the link line does not (review 5.4 N3a) is
        /// preferred, so the shot shows the second line; where the whole world has none, the step verifies the single
        /// quiet line instead. Selection state and the visible rows are logged on failure, so a timeout names the tile
        /// and the rows that were actually on the tab.
        /// </summary>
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
            var (edge, tile, neighbor) = candidates[0].x; // the stretch nearest home that carries a fact: jumped to once the camera is up

            void WaitCamera()
            {
                // The first world camera reset selects the home tile (the movement tour's own witness): wait it out.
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
                // Review F8: the block is verified against the LIVE def of the visible link — the ledger's
                // written def can be stale (a replacement), and checking a stale one rejects the live row.
                RoadDef liveDef = default;
                bool visibleLink = false;
                foreach ((int n, RoadDef d) in WITab_LocalTraces.VisibleRoadLinks(selection))
                    if (n == neighbor) { liveDef = d; visibleLink = true; break; }
                if (!visibleLink)
                    throw new InvalidOperationException($"road-upkeep FAIL: the selected tile {selection.TileIndex} shows no visible link to tile {neighbor}");
                string expected = WITab_LocalTraces.RoadUpkeepLine(comp, selection.TileIndex, neighbor);
                string linkLine = "LW_Traces_RoadLink".Translate(liveDef.LabelCap, neighbor,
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
                    // The exact visible link block (review F8): the link line, and directly under it the upkeep
                    // line when the stretch carries one — an extra quiet row cannot stand in for the block.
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