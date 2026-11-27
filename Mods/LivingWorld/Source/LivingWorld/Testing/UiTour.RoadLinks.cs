using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        static partial void RegisterRoadLinksTour() => AddTraceStep("road-maintainers", RoadMaintainers);

        private static void RoadMaintainers()
        {
            CleanUpInvite();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            LivingWorldComponent comp = TraceContext.Live;
            PlanetLayer surface = Roads.Surface();
            Map home = Neighbourhood.Home;
            if (comp?.roadState == null || !Roads.Active || home == null || Roads.SurfaceId(surface, home.Tile) < 0)
                throw new InvalidOperationException("road-maintainers SKIP: roads and a live surface colony are required");

            RoadState ledger = comp.roadState;
            var candidates = ledger.edges.Where(e => e?.WrittenDef != null).Select(e =>
            {
                Roads.SplitKey(e.key, out int a, out int b);
                var tile = new PlanetTile(a, surface);
                return (Edge: e, Tile: tile, Neighbor: b);
            }).Where(x => Roads.SurfaceId(surface, x.Tile) >= 0 && (uint)x.Neighbor < (uint)surface.TilesCount)
                .OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Tile))
                .ToArray();

            Action restoreSelection = RoadChecks.PreserveRoadSelection(comp.world.UI);
            TimeSpeed oldSpeed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                try { restoreSelection(); }
                finally { Find.TickManager.CurTimeSpeed = oldSpeed; }
            });

            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            CameraJumper.TryShowWorld();
            WorldSelector selector = comp.world.UI.selector;
            selector.ClearSelection();
            selector.SelectedLayer = surface;
            // Prefer a named town's existing road. The legacy road step also leaves verified player roads.
            foreach (bool named in new[] { true, false })
            {
                foreach (var (edge, tile, neighbor) in candidates)
                {
                    string town = named ? edge.claims?.Select(ledger.Route)
                        .Where(r => r?.claimed?.Contains(edge.key) == true
                            && (r.Building || r.state == RouteState.Finished && !r.decaying))
                        .Select(r => Roads.ActiveTown(r.builderId)?.Settlement.Label)
                        .FirstOrDefault(label => !string.IsNullOrWhiteSpace(label)) : null;
                    if (named ? town == null : !edge.player) continue;
                    selector.SelectedTile = tile;
                    if (!TraceSelection.TryGet(out TraceSelection selection)
                        || !WITab_LocalTraces.VisibleRoadLinks(selection).Contains((neighbor, edge.WrittenDef))) continue;

                    string keeper = WITab_LocalTraces.RoadSupport(ledger, edge, edge.WrittenDef);
                    if (!(named ? keeper.Contains(town) : keeper.Contains((string)"LW_Traces_RoadPlayer".Translate()))) continue;
                    string expected = "LW_Traces_RoadLink".Translate(edge.WrittenDef.LabelCap, neighbor, keeper);
                    CameraJumper.TryJump(tile);
                    Find.WorldCameraDriver.ResetAltitude();
                    nextFrame = () =>
                    {
                        var panel = (WITab_LocalTraces)InspectTabManager.GetSharedInstance(typeof(WITab_LocalTraces));
                        panel.OnOpen();
                        comp.world.UI.inspectPane.OpenTabType = typeof(WITab_LocalTraces);
                        ExpectTraceRepaint(panel, rows => rows.Contains(expected));
                    };
                    return;
                }
            }
            throw new InvalidOperationException("road-maintainers SKIP: no existing visible road with a verified keeper");
        }
    }
}
