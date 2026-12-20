using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public partial class WITab_LocalTraces
    {
        static partial void RoadsAvailable(TraceSelection selection, ref bool available)
        {
            using var links = VisibleRoadLinks(selection).GetEnumerator();
            available = links.MoveNext();
        }

        static partial void AppendRoads(TraceSelection selection, List<string> rows)
        {
            var links = new List<(int neighbor, RoadDef def)>(VisibleRoadLinks(selection));
            if (links.Count == 0 || selection.Component.roadState is not RoadState ledger) return;
            links.Sort((a, b) => a.neighbor.CompareTo(b.neighbor));
            rows.Add("LW_Traces_Roads".Translate());
            foreach (var (neighbor, def) in links)
            {
                RoadEdge edge = ledger.Edge(Roads.EdgeKey(selection.TileIndex, neighbor));
                rows.Add("LW_Traces_RoadLink".Translate(def.LabelCap, neighbor, RoadSupport(ledger, edge, def)));
                string upkeep = RoadUpkeepLine(selection.Component, selection.TileIndex, neighbor); // 5.4 R1: the upkeep facts of this stretch, read fresh from live state (review 01: no cache to go stale)
                if (upkeep != null) rows.Add(upkeep);
            }
        }

        internal static IEnumerable<(int neighbor, RoadDef def)> VisibleRoadLinks(TraceSelection selection)
        {
            if (TraceContext.Live is not LivingWorldComponent comp || comp != selection.Component
                || !Roads.Active || comp.roadState == null) yield break;
            PlanetLayer surface = Roads.Surface();
            int from = selection.TileIndex;
            if (surface == null || selection.Layer != surface || (uint)from >= (uint)surface.TilesCount
                || surface.Tiles[from] is not SurfaceTile origin || origin.PrimaryBiome == null
                || origin.Roads is not List<SurfaceTile.RoadLink> links) yield break;

            foreach (SurfaceTile.RoadLink link in links)
            {
                int to = Roads.SurfaceId(surface, link.neighbor);
                if (link.road == null || to < 0 || to == from || !surface.IsNeighbor(from, to)
                    || UniqueRoad(links, surface, to) != link.road
                    || surface.Tiles[to] is not SurfaceTile neighbor || neighbor.PrimaryBiome == null
                    || UniqueRoad(neighbor.Roads, surface, from) != link.road) continue;
                yield return (to, link.road);
            }
        }

        private static RoadDef UniqueRoad(List<SurfaceTile.RoadLink> links, PlanetLayer surface, int target)
        {
            if (links == null) return null;
            RoadDef found = null;
            foreach (SurfaceTile.RoadLink link in links)
            {
                if (Roads.SurfaceId(surface, link.neighbor) != target) continue;
                if (found != null || link.road == null) return null;
                found = link.road;
            }
            return found;
        }

        internal static string RoadSupport(RoadState ledger, RoadEdge edge, RoadDef visibleDef)
        {
            if (edge == null || edge.WrittenDef != visibleDef) return "LW_Traces_RoadUnknown".Translate();

            var builders = new SortedSet<int>();
            bool neglected = false;
            if (edge.claims != null)
            {
                foreach (int id in edge.claims)
                {
                    RoadRoute route = ledger.Route(id);
                    if (route?.claimed?.Contains(edge.key) != true) continue;
                    if (route.Building || (route.state == RouteState.Finished && !route.decaying))
                        builders.Add(route.builderId);
                    else if (route.decaying || route.state == RouteState.Abandoned)
                        neglected = true; // a route gone quiet OR abandoned holds nothing: its links are being worn down
                }
            }

            var keepers = new List<string>();
            var names = new List<string>();
            bool unnamed = false;
            foreach (int id in builders)
            {
                string name = Roads.ActiveTown(id)?.Settlement.Label;
                if (string.IsNullOrWhiteSpace(name)) unnamed = true;
                else if (!names.Contains(name)) names.Add(name);
            }
            if (edge.player) keepers.Add("LW_Traces_RoadPlayer".Translate());
            if (names.Count > 0) keepers.Add("LW_Traces_RoadTowns".Translate(names.ToCommaList()));
            if (unnamed) keepers.Add("LW_Traces_RoadSupported".Translate());
            if (keepers.Count > 0) return keepers.ToCommaList();
            return neglected ? "LW_Traces_RoadNeglected".Translate() : "LW_Traces_RoadUnknown".Translate();
        }
    }
}
