using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class RoadChecks
    {
        private delegate void RoadVisibility(TraceSelection selection, ref bool available);

        private static void InspectionSkip(List<string> bad, string reason)
        {
            string problem = "roads (inspection) SKIP: " + reason;
            Log.Message(Tag + problem);
            bad.Add(problem);
        }

        internal static Action PreserveRoadSelection(WorldInterface ui)
        {
            WorldSelector selector = ui.selector;
            PlanetLayer layer = selector.SelectedLayer;
            PlanetTile tile = selector.SelectedTile;
            WorldObject[] objects = selector.SelectedObjects.ToArray();
            Type tab = ui.inspectPane.OpenTabType;
            return () =>
            {
                selector.ClearSelection();
                if (selector.SelectedLayer != layer) selector.SelectedLayer = layer;
                if (tile.Valid) selector.SelectedTile = tile;
                foreach (WorldObject obj in objects)
                    if (obj.Spawned) selector.Select(obj, playSound: false);
                ui.inspectPane.OpenTabType = tab;
            };
        }

        private static Action<TraceSelection, List<string>> ReadRoadRows() =>
            AccessTools.Method(typeof(WITab_LocalTraces), "AppendRoads").CreateDelegate<Action<TraceSelection, List<string>>>();

        // The row the selected tile shows for its road to this neighbour.
        private static string RoadRow(RoadDef def, int tile, string state) =>
            TraceSelection.TryGet(out TraceSelection selection) ? WITab_LocalTraces.RoadLinkRow(selection, tile, def, state) : "no tile selected";

        /// <summary>The road row names the right direction for every neighbour of the selected tile: the bearing is worked out here from longitude and latitude, not by the code that writes the row.</summary>
        private static void Directions(List<string> bad, PlanetLayer surface, int from, RoadDef def)
        {
            string[] words = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
            var around = new List<PlanetTile>();
            surface.GetTileNeighbors(from, around);
            Vector2 a = Find.WorldGrid.LongLatOf(new PlanetTile(from, surface)) * Mathf.Deg2Rad;
            int compared = 0;
            foreach (PlanetTile neighbor in around)
            {
                Vector2 b = Find.WorldGrid.LongLatOf(new PlanetTile(neighbor.tileId, surface)) * Mathf.Deg2Rad;
                float bearing = Mathf.Atan2(Mathf.Sin(b.x - a.x) * Mathf.Cos(b.y),
                    Mathf.Cos(a.y) * Mathf.Sin(b.y) - Mathf.Sin(a.y) * Mathf.Cos(b.y) * Mathf.Cos(b.x - a.x)) * Mathf.Rad2Deg;
                float sector = Mathf.Repeat(bearing, 360f) / 45f;
                if (Mathf.Abs(sector - Mathf.Round(sector)) > 0.43f) continue; // too near the border of two directions
                compared++;
                string expected = $"{def.LabelCap} to the {words[Mathf.RoundToInt(sector) % 8]} — kept", row = RoadRow(def, neighbor.tileId, "kept");
                if (row != expected) bad.Add($"roads (inspection): the row towards tile {neighbor.tileId} (bearing {Mathf.Repeat(bearing, 360f):F0}) reads '{row}', not '{expected}'");
            }
            if (compared == 0) bad.Add($"roads (inspection): no neighbour of tile {from} lies clear of the border of two directions");
        }

        private static string RoadLinksAt(SurfaceTile tile) => tile.potentialRoads == null ? "null" :
            string.Join(",", tile.potentialRoads.Select(RoadLinkIdentity));

        // PlanetTile.ToString preserves the raw layer ID as well as the tile index.
        private static string RoadLinkIdentity(SurfaceTile.RoadLink link) =>
            $"{link.neighbor}:{link.road?.defName}";

        private static string RoadClaimAt(RoadState ledger, long key)
        {
            RoadEdge edge = ledger.Edge(key);
            if (edge == null) return "null";
            return $"{edge.baseline}:{edge.written}:{edge.player}:" + (edge.claims == null ? "null" :
                string.Join(",", edge.claims.Select(id =>
                {
                    RoadRoute route = ledger.Route(id);
                    return route == null ? $"{id}:missing" :
                        $"{id}:{route.builderId}:{route.state}:{route.decaying}:{string.Join("/", route.claimed)}";
                })));
        }

        private static void Claims(List<string> bad, LivingWorldComponent c)
        {
            PlanetLayer surface = Roads.Surface();
            RoadState ledger = c.roadState;
            bool inspect = AutoTest.Plan == "normal";
            PlanetLayer otherLayer = inspect ? Find.WorldGrid.PlanetLayers.Values.Where(l => l != surface)
                .OrderByDescending(l => l.TilesCount).FirstOrDefault() : null;
            if (inspect && ModsConfig.OdysseyActive && otherLayer == null)
            {
                InspectionSkip(bad, "Odyssey needs a second layer for same-index road decoys");
                return;
            }
            List<int> chain;
            int skip = 0, startLimit = otherLayer?.TilesCount ?? int.MaxValue;
            do
            {
                if (surface != null && FindChain(surface, 3, out chain, skip++, startLimit))
                {
                    if ((!inspect || !Find.WorldObjects.AnyWorldObjectAt(new PlanetTile(chain[1], surface)))
                        && ledger.Edge(Roads.EdgeKey(chain[0], chain[1])) == null
                        && ledger.Edge(Roads.EdgeKey(chain[1], chain[2])) == null) break;
                    continue;
                }
                InspectionSkip(bad, "no vacant bare chain with a valid same-index decoy on the second layer");
                return;
            } while (true);

            Settlement[] towns = inspect ? c.activeSettlements.Where(l => l.Active && !string.IsNullOrWhiteSpace(l.Settlement.Label))
                .Select(l => l.Settlement).OrderBy(s => s.ID).DistinctBy(s => s.Label).Take(2).ToArray() : Array.Empty<Settlement>();
            WorldInterface ui = c.world.UI;
            if (inspect && (towns.Length != 2 || ui?.selector == null || ui.inspectPane == null))
            {
                InspectionSkip(bad, "two distinct live town names and a live pane are required");
                return;
            }

            // These routes are present only during this synchronous test. They never allocate simulation IDs.
            RoadRoute a = FixtureRoute(int.MaxValue - 1, inspect ? towns[1].ID : -1, -2);
            RoadRoute b = FixtureRoute(int.MaxValue - 2, inspect ? towns[0].ID : -1, -3);
            RoadRoute unnamed = FixtureRoute(int.MaxValue - 3, -1, -4);
            RoadRoute[] routes = { a, b, unnamed };
            if (routes.Any(r => ledger.Route(r.id) != null || ledger.RouteFor(r.PairKey) != null))
            {
                InspectionSkip(bad, "temporary claim IDs and builder pairs must be unused");
                return;
            }

            int from = chain[1], to = chain[0], spur = chain[2];
            var selected = new PlanetTile(from, surface);
            var adjacent = new PlanetTile(to, surface);
            long key = Roads.EdgeKey(from, to), spurKey = Roads.EdgeKey(from, spur);
            SurfaceTile[] tiles = chain.Select(t => TileOf(surface, t)).ToArray();
            var savedLinks = tiles.Select(tile => tile.potentialRoads).ToArray();
            string LocalState() => string.Join("|", tiles.Select(RoadLinksAt)) + "|" +
                RoadClaimAt(ledger, key) + "|" + RoadClaimAt(ledger, spurKey);
            string original = LocalState();
            var stats = (Roads.StatEdgesLaid, Roads.StatEdgesDegraded, Roads.StatPlayerEdges);
            var ledgerCounts = (ledger.edges.Count, ledger.routes.Count);
            int idCursor = c.IdHighWater, failures = bad.Count, rowsChecked = 0;
            Action restoreSelection = inspect ? PreserveRoadSelection(ui) : null;
            var originalSelection = inspect ? ui.selector.SelectedObjects.ToArray() : null;
            var originalTile = inspect ? ui.selector.SelectedTile : PlanetTile.Invalid;
            var originalLayer = inspect ? ui.selector.SelectedLayer : null;
            var originalTab = inspect ? ui.inspectPane.OpenTabType : null;
            WorldObject obj = null;
            TraceSelection selection = default;
            RoadDef dirt = LWRoadDefOf.DirtRoad, stone = LWRoadDefOf.StoneRoad;
            string unknown = "LW_Traces_RoadUnknown".Translate(), neglected = "LW_Traces_RoadNeglected".Translate();
            string player = "LW_Traces_RoadPlayer".Translate();

            bool Expect(bool condition, string name)
            {
                if (!condition) bad.Add("roads (inspection): " + name);
                return condition;
            }

            void ExpectRows(string name, params string[] expected)
            {
                rowsChecked++;
                CheckRoadRows(bad, selection, LocalState, name, expected);
            }

            bool SelectTile(PlanetTile tile)
            {
                ui.selector.SelectedTile = tile;
                return TraceSelection.TryGet(out selection) && selection.Object == null && selection.TileIndex == tile.tileId;
            }

            bool Reciprocal(RoadDef def) => ledger.Edge(key) != null
                && TileOf(surface, from).Roads?.Any(link => Roads.SurfaceId(surface, link.neighbor) == to && link.road == def) == true
                && TileOf(surface, to).Roads?.Any(link => Roads.SurfaceId(surface, link.neighbor) == from && link.road == def) == true;
            bool LayShared()
            {
                LayResult first = Roads.LaySegment(from, to, dirt, a.id);
                LayResult second = Roads.LaySegment(from, to, stone, b.id);
                return first == LayResult.Changed && second == LayResult.Changed && Reciprocal(stone)
                    && ledger.Edge(key).claims.SequenceEqual(new[] { a.id, b.id })
                    && a.claimed.SequenceEqual(new[] { key }) && b.claimed.SequenceEqual(new[] { key });
            }

            try
            {
                for (int i = 0; i < tiles.Length; i++) tiles[i].potentialRoads = null;
                foreach (RoadRoute route in routes) ledger.Add(route);
                if (inspect)
                {
                    ui.selector.ClearSelection();
                    if (!SelectTile(selected))
                    {
                        InspectionSkip(bad, "the explicit surface tile could not be selected");
                        return;
                    }
                    Find.WorldGrid.OverlayRoad(selected, adjacent, dirt);
                    if (Raw(surface, from, to) != dirt || Raw(surface, to, from) != dirt || ledger.Edge(key) != null)
                    {
                        InspectionSkip(bad, "vanilla overlay did not establish an untracked reciprocal road");
                        return;
                    }
                    ExpectRows("vanilla baseline has unknown provenance", RoadRow(dirt, to, unknown));
                    Directions(bad, surface, from, dirt);
                    Roads.RestoreLink(from, to, null);
                }

                // Both wearing out in the same check: one grade per check in either listing order.
                foreach (bool reversed in new[] { false, true })
                {
                    if (!Expect(LayShared(), "simultaneous decay needs two reciprocal stone claims")) return;
                    var due = reversed ? new List<RoadRoute> { b, a } : new List<RoadRoute> { a, b };
                    foreach (RoadDef def in new[] { dirt, LWRoadDefOf.DirtPath, null })
                    {
                        Roads.DecayDue(ledger, due);
                        if (!Expect(Symmetric(surface, from, to) && Raw(surface, from, to) == def,
                            $"simultaneous decay (reversed={reversed}) did not lower both directions to {def?.defName ?? "nothing"}"))
                            return;
                    }
                    if (!Expect(ledger.Edge(key) == null && a.claimed.Count == 0 && b.claimed.Count == 0,
                        "the third decay did not clear the edge and both claims")) return;
                }

                if (!Expect(LayShared(), "dirt then stone must establish both directions and two reciprocal claims")) return;
                RoadEdge shared = ledger.Edge(key);
                a.decaying = b.decaying = false;
                if (inspect)
                {
                    string before = LocalState();
                    string both = "LW_Traces_RoadTowns".Translate(towns.Select(s => s.Label).ToCommaList());
                    ExpectRows("both named keepers in builder ID order", RoadRow(stone, to, both));
                    TraceChecks.Inspector(bad);
                    Expect(before == LocalState(), "tile pane callbacks changed the touched links or claims");
                }

                a.decaying = true;
                Roads.DecayDue(ledger, new List<RoadRoute> { a });
                if (!Expect(Reciprocal(stone) && shared.claims.SequenceEqual(new[] { b.id })
                    && a.claimed.Count == 0 && b.claimed.SequenceEqual(new[] { key }),
                    "the first route must detach and keep both directions at stone")) return;
                if (inspect) ExpectRows("healthy keeper after detach", RoadRow(stone, to, "LW_Traces_RoadTowns".Translate(towns[0].Label)));
                b.decaying = true;
                if (inspect)
                {
                    ExpectRows("last keeper decaying", RoadRow(stone, to, neglected));
                    a.decaying = false;
                    shared.claims.Add(a.id);
                    ExpectRows("one-way claim cannot mask neglect", RoadRow(stone, to, neglected));
                    shared.claims.Remove(a.id);
                    shared.claims.Add(int.MaxValue);
                    ExpectRows("missing route cannot mask neglect", RoadRow(stone, to, neglected));
                    shared.claims.Remove(int.MaxValue);
                    a.decaying = true;
                }

                Roads.DecayDue(ledger, new List<RoadRoute> { b });
                if (!Expect(Reciprocal(dirt) && ledger.Edge(key) == shared, "the last route's decay must lower both directions one grade")) return;
                if (inspect)
                {
                    ExpectRows("decaying road after downgrade", RoadRow(dirt, to, neglected));
                    shared.claims.Add(unnamed.id);
                    unnamed.claimed.Add(key);
                    unnamed.state = RouteState.Blocked;
                    ExpectRows("blocked unnamed route supports the road", RoadRow(dirt, to, "LW_Traces_RoadSupported".Translate()));
                    unnamed.state = RouteState.Abandoned;
                    ExpectRows("abandoned route cannot mask neglect", RoadRow(dirt, to, neglected));
                    shared.player = true;
                    ExpectRows("verified player work overrides neglect", RoadRow(dirt, to, player));
                    InspectBrokenLinks(bad, surface, otherLayer, selected, adjacent, shared, SelectTile, ExpectRows);
                    InspectRoadGuards(bad, c, selection, LocalState);
                }

                // A player's investment: a reciprocal route lets go, but the road stays.
                var duePlayer = new List<RoadRoute> { a };
                if (!Expect(Roads.LaySegment(from, spur, dirt, a.id) == LayResult.Changed
                    && Roads.LaySegment(from, spur, stone, player: true) == LayResult.Changed
                    && ledger.Edge(spurKey)?.claims.SequenceEqual(new[] { a.id }) == true
                    && a.claimed.SequenceEqual(new[] { spurKey }), "player decay needs a reciprocal route claim and a player upgrade")) return;
                Roads.DecayDue(ledger, duePlayer);
                Expect(Raw(surface, from, spur) == stone && Raw(surface, spur, from) == stone && ledger.Edge(spurKey)?.player == true
                    && a.claimed.Count == 0 && ledger.Edge(spurKey).claims.Count == 0, "the route must detach without lowering the player's road");
                if (inspect)
                {
                    TileOf(surface, from).potentialRoads.Sort((x, y) => y.neighbor.tileId.CompareTo(x.neighbor.tileId));
                    string[] sorted = new[] { (to, RoadRow(dirt, to, player)), (spur, RoadRow(stone, spur, player)) }
                        .OrderBy(x => x.Item1).Select(x => x.Item2).ToArray();
                    ExpectRows("neighboring tile order", sorted);
                    obj = MakeRoadInspectionObject(bad, selected);
                    if (obj == null) return;
                    Find.WorldObjects.Add(obj);
                    ui.selector.ClearSelection();
                    ui.selector.Select(obj, playSound: false);
                    if (!TraceSelection.TryGet(out selection) || selection.Object != obj || selection.TileIndex != from)
                    {
                        InspectionSkip(bad, "the real single-object pane did not select the fixture");
                        return;
                    }
                    string before = LocalState();
                    ExpectRows("selected object shows the reciprocal road rows", sorted);
                    InspectNativeRoadPane(bad, ui.inspectPane, selection);
                    TraceChecks.Inspector(bad);
                    Expect(before == LocalState(), "object pane callbacks changed the touched links or claims");
                    Expect(rowsChecked == (otherLayer != null ? 24 : 22), $"only {rowsChecked} required row witnesses ran");
                }
            }
            finally
            {
                try
                {
                    if (obj?.Spawned == true) DestroyRoadInspectionObject(bad, obj);
                    else if (obj?.Destroyed == false) obj.Destroy();
                }
                finally
                {
                    Roads.RestoreLink(from, to, null);
                    Roads.RestoreLink(from, spur, null);
                    foreach (RoadRoute route in routes) ledger.Drop(route);
                    for (int i = 0; i < tiles.Length; i++) tiles[i].potentialRoads = savedLinks[i];
                    (Roads.StatEdgesLaid, Roads.StatEdgesDegraded, Roads.StatPlayerEdges) = stats;
                    restoreSelection?.Invoke();
                }

                Expect(LocalState() == original && (ledger.edges.Count, ledger.routes.Count) == ledgerCounts
                    && routes.All(r => ledger.Route(r.id) == null && ledger.RouteFor(r.PairKey) == null && r.claimed.Count == 0)
                    && c.IdHighWater == idCursor && stats == (Roads.StatEdgesLaid, Roads.StatEdgesDegraded, Roads.StatPlayerEdges)
                    && (obj == null || (!obj.Spawned && obj.Destroyed)),
                    "fixture left links, ledger records, an object or Living World IDs behind");
                if (inspect)
                {
                    Expect(ui.selector.SelectedLayer == originalLayer && ui.selector.SelectedTile == originalTile
                        && ui.selector.SelectedObjects.SequenceEqual(originalSelection) && ui.inspectPane.OpenTabType == originalTab,
                        "fixture did not restore the original selection and tab");
                    Log.Message($"{Tag}inspection rows={rowsChecked} failures={bad.Count - failures} tiles={from},{to},{spur} " +
                        $"object={obj?.def.defName} objectId={obj?.ID} routes={string.Join(",", routes.Select(r => r.id))}");
                }
            }

            static RoadRoute FixtureRoute(int id, int builder, int other) => new RoadRoute
            {
                id = id, builderId = builder, otherId = other, def = LWRoadDefOf.StoneRoad.defName,
                state = RouteState.Finished, decaying = true
            };
        }

        private static void CheckRoadRows(List<string> bad, TraceSelection selection, Func<string> localState,
            string name, string[] expected)
        {
            string before = localState();
            int version = Roads.Version;
            var available = AccessTools.Method(typeof(WITab_LocalTraces), "RoadsAvailable").CreateDelegate<RoadVisibility>();
            bool visible = false;
            available(selection, ref visible);
            var rows = new List<string>();
            ReadRoadRows()(selection, rows);
            // The upkeep line renders only when it carries a fact the link line does not (WITab_LocalTraces.DistinctFact),
            // and then must sit directly under that link's own line.
            RoadState inspectionLedger = selection.Component.roadState;
            var rendered = new List<string>(rows);
            var upkeep = new List<string>();
            foreach ((int neighbor, RoadDef def) in WITab_LocalTraces.VisibleRoadLinks(selection))
            {
                string line = WITab_LocalTraces.RoadUpkeepLine(selection.Component, selection.TileIndex, neighbor);
                if (string.IsNullOrEmpty(line)) continue;
                upkeep.Add(line);
                string linkLine = WITab_LocalTraces.RoadLinkRow(selection, neighbor, def,
                    WITab_LocalTraces.RoadSupport(inspectionLedger, inspectionLedger.Edge(Roads.EdgeKey(selection.TileIndex, neighbor)), def));
                int at = rendered.IndexOf(linkLine);
                if (at < 0 || at + 1 >= rendered.Count || rendered[at + 1] != line)
                    bad.Add($"roads (inspection): {name} upkeep line for {def.LabelCap} to tile {neighbor} is not adjacent under its link line (rows={string.Join(" | ", rendered)})");
            }

            foreach (string line in upkeep)
                if (!rows.Remove(line)) bad.Add($"roads (inspection): {name} rendered no upkeep line for a visible link");
            var all = expected.Length == 0 ? expected : expected.Prepend((string)"LW_Traces_Roads".Translate());
            if (visible != (expected.Length > 0) || !rows.SequenceEqual(all))
                bad.Add($"roads (inspection): {name} (available={visible}, rows={string.Join(" | ", rows)})");
            if (localState() != before || Roads.Version != version) bad.Add("roads (inspection): " + name + " changed the touched links or claims");
        }

        private static void InspectBrokenLinks(List<string> bad, PlanetLayer surface, PlanetLayer other, PlanetTile from, PlanetTile to,
            RoadEdge edge, Func<PlanetTile, bool> select, Action<string, string[]> check)
        {
            SurfaceTile origin = TileOf(surface, from.tileId), neighbor = TileOf(surface, to.tileId);
            var forward = origin.potentialRoads;
            var reverse = neighbor.potentialRoads;
            RoadDef dirt = LWRoadDefOf.DirtRoad;
            string unknown = "LW_Traces_RoadUnknown".Translate(), player = "LW_Traces_RoadPlayer".Translate();
            bool foreignMod = ModsConfig.IsActive("mlie.roadsoftherim");
            RoadDef foreign = DefDatabase<RoadDef>.GetNamedSilentFail(foreignMod ? "GlitterRoad" : "AncientAsphaltRoad");
            BiomeDef hidden = DefDatabase<BiomeDef>.AllDefsListForReading.FirstOrDefault(b => !b.allowRoads);
            if (foreign == null || foreign.priority <= dirt.priority || hidden == null || (ModsConfig.OdysseyActive && other == null)
                || origin.Roads?.Count != 1 || neighbor.Roads?.Count != 1)
            {
                InspectionSkip(bad, "omission probes need reciprocal visible dirt, a higher foreign grade, a roadless biome and Odyssey's second layer");
                return;
            }

            string written = edge.written;
            BiomeDef originBiome = origin.PrimaryBiome, neighborBiome = neighbor.PrimaryBiome;
            string[] empty = Array.Empty<string>();
            string[] playerRoad = { RoadRow(dirt, to.tileId, player) };
            try
            {
                edge.written = "LW_MissingRoadInspectionDef";
                check("missing written def has unknown provenance", new[] { RoadRow(dirt, to.tileId, unknown) });
                edge.written = written;
                neighbor.potentialRoads = Link(from, foreign);
                check("foreign asymmetric upgrade is omitted", empty);
                origin.potentialRoads = Link(to, foreign);
                check("symmetric foreign rewrite has unknown provenance", new[] { RoadRow(foreign, to.tileId, unknown) });
                origin.potentialRoads = forward;
                neighbor.potentialRoads = null;
                check("one-sided road is omitted", empty);
                neighbor.potentialRoads = reverse.Concat(reverse).ToList();
                check("duplicate reverse entries are omitted", empty);
                neighbor.potentialRoads = reverse;
                origin.potentialRoads = forward.Concat(forward).ToList();
                check("duplicate forward entries are omitted", empty);
                origin.potentialRoads = Link(to, null);
                check("null visible def is omitted", empty);
                if (other != null)
                {
                    origin.potentialRoads = Link(new PlanetTile(to.tileId, other), dirt);
                    check("same-index off-layer forward entry is omitted", empty);
                    // View the same edge from its other endpoint. The forward link is now valid and the decoy is in reverse.
                    if (!select(to))
                        InspectionSkip(bad, "the reciprocal endpoint could not be selected for the reverse-layer probe");
                    else
                        check("same-index off-layer reverse entry is omitted", empty);
                    if (!select(from))
                        InspectionSkip(bad, "the original tile could not be restored after the reverse-layer probe");
                }
                else Log.Message(Tag + "inspection SKIP: no second layer without Odyssey");
                origin.potentialRoads = forward;
                neighbor.potentialRoads = reverse;
                // Roads of the Rim exposes links in biomes where the vanilla getter hides them.
                origin.PrimaryBiome = hidden;
                bool originVisible = !origin.Roads.NullOrEmpty();
                check("origin biome respects road visibility", originVisible ? playerRoad : empty);
                origin.PrimaryBiome = originBiome;
                neighbor.PrimaryBiome = hidden;
                bool reverseVisible = !neighbor.Roads.NullOrEmpty();
                check("reverse biome respects road visibility", reverseVisible ? playerRoad : empty);
                Log.Message($"{Tag}inspection biome {hidden.defName} road visibility origin={originVisible} reverse={reverseVisible}");
            }
            finally
            {
                edge.written = written;
                origin.potentialRoads = forward;
                neighbor.potentialRoads = reverse;
                origin.PrimaryBiome = originBiome;
                neighbor.PrimaryBiome = neighborBiome;
            }
            check("valid player link recovered after malformed links", playerRoad);
            Log.Message($"{Tag}inspection malformed links exercised with {foreign.defName} and biome {hidden.defName}");
        }

        private static List<SurfaceTile.RoadLink> Link(PlanetTile to, RoadDef def) =>
            new() { new SurfaceTile.RoadLink { neighbor = to, road = def } };

        private static WorldObject MakeRoadInspectionObject(List<string> bad, PlanetTile tile)
        {
            bool voe = ModsConfig.IsActive("vanillaexpanded.outposts");
            WorldObjectDef def = voe ? DefDatabase<WorldObjectDef>.GetNamedSilentFail("Outpost_Farming") : WorldObjectDefOf.DestroyedSettlement;
            if (def == null || (voe && !OutpostsCompat.Active))
            {
                InspectionSkip(bad, "the active profile's inspector object is unavailable");
                return null;
            }
            WorldObject obj = WorldObjectMaker.MakeWorldObject(def);
            obj.Tile = tile;
            if (voe)
            {
                obj.SetFaction(Faction.OfPlayer);
                Traverse.Create(obj).Field("Name").SetValue("Roadside outpost");
            }
            return obj;
        }

        private static void InspectNativeRoadPane(List<string> bad, WorldInspectPane pane, TraceSelection selection)
        {
            if (!ModsConfig.IsActive("vanillaexpanded.outposts")) return;

            var append = AccessTools.DeclaredMethod(typeof(WITab_LocalTraces), "AppendPlaces");
            var availability = AccessTools.DeclaredMethod(typeof(WITab_LocalTraces), "PlacesAvailable");
            if (append == null || availability == null)
            {
                InspectionSkip(bad, "VOE needs the integrated Places and Roads providers");
                return;
            }
            var rows = new List<string>();
            bool placesVisible = false;
            var native = selection.Object.GetInspectTabs()?.ToArray();
            var shared = InspectTabManager.GetSharedInstance(typeof(WITab_LocalTraces));
            LivingWorldComponent component = selection.Component;
            ChronicleLog history = component.chronicle;
            try
            {
                component.chronicle = new ChronicleLog();
                component.chronicle.entries.Add(new ChronicleEntry
                {
                    defName = "LW_SettlementRazed", tile = selection.Object.Tile, ticksAbs = SimClock.TicksAbs,
                    text = "Road inspection site record"
                });
                availability.CreateDelegate<RoadVisibility>()(selection, ref placesVisible);
                append.CreateDelegate<Action<TraceSelection, List<string>>>()(selection, rows);
                if (placesVisible || rows.Count != 0) bad.Add("roads (inspection): outpost offered Places rows");

                var composed = pane.CurTabs?.ToArray();
                if (native.NullOrEmpty() || composed?.SequenceEqual(native.Append(shared)) != true || !shared.IsVisible)
                    bad.Add("roads (inspection): real outpost pane did not preserve its native tab sequence and append one visible Local records tab");
                Log.Message($"{Tag}inspection VOE native tabs [{TabNames(native)}], composed [{TabNames(composed)}], Places={placesVisible}/{rows.Count}");
            }
            finally { component.chronicle = history; }

            static string TabNames(InspectTabBase[] tabs) => string.Join(", ",
                (tabs ?? Array.Empty<InspectTabBase>()).Select(t => t?.GetType().Name));
        }

        private static WorldObject roadRemovalTarget;
        private static int roadRemovalHits;
        private sealed class RoadRemovalFault : Exception { }

        private static void ThrowAfterRoadObjectRemoval(WorldObject __instance)
        {
            if (__instance == null || __instance != roadRemovalTarget) return;
            roadRemovalHits++;
            throw new RoadRemovalFault();
        }

        private static void DestroyRoadInspectionObject(List<string> bad, WorldObject obj)
        {
            var harmony = new Harmony("urekd.livingworld.test.road-removal");
            var callback = obj.GetType().GetMethod(nameof(WorldObject.PostRemove), Type.EmptyTypes);
            var target = AccessTools.DeclaredMethod(callback.DeclaringType, callback.Name);
            roadRemovalTarget = obj;
            roadRemovalHits = 0;
            try
            {
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(RoadChecks), nameof(ThrowAfterRoadObjectRemoval)));
                obj.Destroy();
                bad.Add("roads (inspection): removal callback did not throw");
            }
            catch (RoadRemovalFault)
            {
                // PostRemove throws after the holder removes the object and before Destroy finishes.
            }
            finally
            {
                harmony.Unpatch(target, HarmonyPatchType.Postfix, harmony.Id);
                roadRemovalTarget = null;
                if (roadRemovalHits != 1) bad.Add($"roads (inspection): removal fault hit {roadRemovalHits} times");
                Log.Message($"{Tag}inspection removal fault hits={roadRemovalHits}");
            }
            if (!obj.Destroyed) obj.Destroy();
        }

        private static void InspectRoadGuards(List<string> bad, LivingWorldComponent c, TraceSelection selection, Func<string> localState)
        {
            bool Hidden()
            {
                bool visible = false;
                AccessTools.Method(typeof(WITab_LocalTraces), "RoadsAvailable").CreateDelegate<RoadVisibility>()(selection, ref visible);
                var rows = new List<string>();
                ReadRoadRows()(selection, rows);
                return !visible && rows.Count == 0;
            }

            string ledger = localState();
            var seed = AccessTools.Field(typeof(Rand), "seed");
            var iterations = AccessTools.Field(typeof(Rand), "iterations");
            var stack = (ICollection)AccessTools.Field(typeof(Rand), "stateStack").GetValue(null);
            (uint, uint, int, int, int, int) State() => ((uint)seed.GetValue(null), (uint)iterations.GetValue(null), stack.Count,
                c.IdHighWater, c.chronicle.Count, c.chronicle.Revision);
            var before = State();
            int version = Roads.Version;
            bool prepared = c.preparedForRemoval;
            RoadState roadState = c.roadState;
            try
            {
                if (Hidden())
                {
                    InspectionSkip(bad, "guard probes require live, readable road rows");
                    return;
                }
                using (SimClock.History(-1))
                    if (!Hidden()) bad.Add("roads (inspection): a captured selection exposed history roads");
                if (!Task.Run(Hidden).GetAwaiter().GetResult()) bad.Add("roads (inspection): a captured selection exposed off-thread roads");
                c.preparedForRemoval = true;
                if (!Hidden()) bad.Add("roads (inspection): a captured selection exposed prepared roads");
                c.preparedForRemoval = prepared;
                c.roadState = null;
                if (!Hidden()) bad.Add("roads (inspection): a captured selection exposed roads with no ledger");
            }
            finally
            {
                c.preparedForRemoval = prepared;
                c.roadState = roadState;
            }
            if (localState() != ledger || Roads.Version != version) bad.Add("roads (inspection): a guarded read changed links or ledger");
            if (State() != before) bad.Add("roads (inspection): a guarded read changed RNG, the ID cursor or Chronicle");
        }

        private static void InspectRoadsOff(List<string> bad)
        {
            var c = TraceContext.Live;
            PlanetLayer surface = Roads.Surface();
            if (c?.world.UI?.selector == null || surface == null || !FindChain(surface, 2, out List<int> pair))
            {
                InspectionSkip(bad, "roads-off needs a live pane and a bare edge");
                return;
            }
            SurfaceTile a = TileOf(surface, pair[0]), b = TileOf(surface, pair[1]);
            var savedA = a.potentialRoads;
            var savedB = b.potentialRoads;
            var from = new PlanetTile(pair[0], surface);
            var to = new PlanetTile(pair[1], surface);
            Action restoreSelection = PreserveRoadSelection(c.world.UI);
            bool roads = LivingWorldMod.Stored.roads;
            try
            {
                a.potentialRoads = Link(to, LWRoadDefOf.DirtRoad);
                b.potentialRoads = Link(from, LWRoadDefOf.DirtRoad);
                c.world.UI.selector.ClearSelection();
                c.world.UI.selector.SelectedTile = from;
                if (!TraceSelection.TryGet(out TraceSelection selection))
                {
                    InspectionSkip(bad, "roads-off could not select the fixture tile");
                    return;
                }
                string LocalState() => RoadLinksAt(a) + "|" + RoadLinksAt(b);
                LivingWorldMod.Stored.roads = true;
                CheckRoadRows(bad, selection, LocalState, "roads-off positive control",
                    new[] { RoadRow(LWRoadDefOf.DirtRoad, to.tileId, "LW_Traces_RoadUnknown".Translate()) });
                LivingWorldMod.Stored.roads = false;
                CheckRoadRows(bad, selection, LocalState, "visible vanilla roads offered a section with roads disabled", Array.Empty<string>());
                Log.Message(Tag + "inspection roads off exercised with a reciprocal vanilla link");
            }
            finally
            {
                LivingWorldMod.Stored.roads = roads;
                a.potentialRoads = savedA;
                b.potentialRoads = savedB;
                restoreSelection();
            }
        }
    }
}
