using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class NewsChecks
    {
        private static readonly Action<TraceSelection, List<string>> appendPlaceRows =
            AccessTools.Method(typeof(WITab_LocalTraces), "AppendPlaces").CreateDelegate<Action<TraceSelection, List<string>>>();
        private static (int ruinId, int entryId)? savedPlace;
        private static int? fixtureOutpostId;

        internal static bool CanRebuildSite(PlanetTile site, MapParent allowed, Faction founder)
        {
            PlanetLayer layer = Territory.LayerOf(site);
            if (layer == null || founder == null || founder.defeated || !FactionState.IsSimulated(founder)
                || allowed?.HasMap == true || Find.Maps.Any(map => map.Tile == site) || Expansion.OccupiedByOther(site, allowed))
                return false;

            bool adjacent = allowed is Settlement
                ? Find.WorldObjects.SettlementBases.Any(s => s != allowed && Territory.LayerOf(s.Tile) == layer
                    && Find.WorldGrid.IsNeighborOrSame(s.Tile, site))
                : Find.WorldObjects.AnySettlementBaseAtOrAdjacent(site);
            return !adjacent && Territory.CanFound(founder, site);
        }

        internal static string PlaceRow(ChronicleEntry e) => "LW_PlacesEvent".Translate(e.DateString, e.text).Resolve();

        private static int placeSkips;

        /// <summary>A world shape the case needs and the run does not have: a LOUD SKIP, never a failure (a missing shape is the world's
        /// business, not the run's). Each line says how many there were.</summary>
        private static void PlaceSkip(string reason)
        {
            placeSkips++;
            Log.Message(Tag + $"Places SKIP {placeSkips}: " + reason);
        }

        /// <summary>A town on a road-free tile whose index the second layer has too: that layer is small, and the world's own towns seldom stand on
        /// so low an index. Null when no such tile can hold a town. <see cref="RemovePlaceTown"/> takes it down.</summary>
        private static CompSettlementLife MakePlaceTown(PlanetLayer surface, PlanetLayer other, Faction owner)
        {
            int count = Math.Min(surface.TilesCount, other?.TilesCount ?? surface.TilesCount);
            for (int id = 0; id < count; id++)
            {
                var tile = new PlanetTile(id, surface);
                if (Find.WorldGrid[tile] is not SurfaceTile ground || (ground.Roads?.Count ?? 0) > 0
                    || Find.WorldObjects.AnyWorldObjectAt(tile) || !TileFinder.IsValidTileForNewSettlement(tile)) continue;
                var st = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
                st.Tile = tile;
                st.SetFaction(owner);
                st.Name = "Places town";
                CompSettlementLife life = st.GetComponent<CompSettlementLife>();
                if (life == null) return null;
                Find.WorldObjects.Add(st);
                Rand.PushState(0x504C4143); // "PLAC"
                try { SettlementEconomy.Seed(life); }
                finally { Rand.PopState(); }
                Comp.activeSettlements.Add(life);
                Comp.StateFor(owner).settlements.Add(life);
                return life;
            }
            return null;
        }

        private static void RemovePlaceTown(CompSettlementLife life)
        {
            Comp.activeSettlements.Remove(life);
            Comp.StateFor(life.Settlement.Faction).settlements.Remove(life);
            if (life.Settlement.Spawned) life.Settlement.Destroy();
        }

        private static void CheckSiteLifecycle(PlanetTile site, int oldId, Settlement origin, ChronicleEntry razed)
        {
            DestroyedSettlement ruin = Find.WorldObjects.DestroyedSettlementAt(site);
            bool ready = ruin != null && ruin.Spawned && ruin.Tile == site && razed.tile == site && origin?.Spawned == true
                && CanRebuildSite(site, ruin, origin.Faction);
            if (!ready)
            {
                PlaceSkip("the actual ruin, exact tile and founder must pass preflight before settling");
                return;
            }

            WithPlaceSelection(() =>
            {
                SelectPlace(ruin);
                ExpectPlaceRows("actual ruin", razed);
                ExpectPlacePane("actual ruin", visible: true);
                TraceChecks.Inspector(problems);

                Settlement rebuilt = Expansion.Settle(Comp, origin.Faction, origin, site, 100f);
                bool replaced = ruin.Destroyed && rebuilt?.Spawned == true && rebuilt.Tile == site && rebuilt.ID != oldId
                    && rebuilt.ID != ruin.ID && rebuilt.GetComponent<CompSettlementLife>()?.Active == true;
                Expect(replaced, "Places lifecycle: settling did not replace the ruin with an active town with a fresh ID on the exact tile");
                if (!replaced) return;

                ChronicleEntry resettled = Chronicle.entries.LastOrDefault(e => e.defName == "LW_RuinResettled"
                    && e.worldObjectId == rebuilt.ID && Territory.LayerOf(e.tile) != null && e.tile == site);
                Expect(resettled != null, "Places lifecycle: settling did not record the rebuild for the new town and full tile");
                if (resettled == null) return;

                SelectPlace(rebuilt);
                ExpectPlaceRows("actual rebuild", razed, resettled);
                ExpectPlacePane("actual rebuild", visible: true);
                Expect(razed.Target == new GlobalTargetInfo(site) && resettled.Target == new GlobalTargetInfo(rebuilt),
                    "Places lifecycle: the News feed lost a jump target");
                Log.Message(Tag + $"Places lifecycle: razed town {oldId}, selected ruin {ruin.ID} and rebuilt town {rebuilt.ID} on {site}");
            });
        }

        private static void RememberPlaceBeforeSave()
        {
            // Use an existing historical ruin so the reload exercises the saved world without adding a fixture to it.
            foreach (ChronicleEntry entry in Chronicle.entries.OrderByDescending(e => e.ticksAbs).ThenByDescending(e => e.id))
            {
                if (entry.defName is not ("LW_SettlementRazed" or "LW_PlayerDestroyedSettlement") || Territory.LayerOf(entry.tile) == null)
                    continue;
                DestroyedSettlement ruin = Find.WorldObjects.DestroyedSettlementAt(entry.tile);
                if (ruin?.Spawned != true) continue;
                savedPlace = (ruin.ID, entry.id);
                break;
            }
            CheckSavedPlace("before save");
        }

        private static void CheckSavedPlace(string stage, bool prepared = false)
        {
            if (savedPlace is not { } site || LivingWorldComponent.WorldObjectById(site.ruinId) is not DestroyedSettlement ruin
                || !ruin.Spawned || Chronicle.Get(site.entryId) is not ChronicleEntry entry || entry.tile != ruin.Tile)
            {
                PlaceSkip(stage + ": the historical ruin and its retained destruction record must be present");
                return;
            }
            WithPlaceSelection(() =>
            {
                SelectPlace(ruin);
                Expect(Find.WorldSelector.SingleSelectedObject == ruin, $"Places {stage}: the historical ruin was not selected");
                if (!prepared) ExpectPlaceRows(stage, entry);
                ExpectPlacePane(stage, visible: !prepared);
                Log.Message(Tag + $"Places {stage}: historical ruin {ruin.ID}, retained destruction {entry.id}");
            });
        }

        private static void RetainedSiteEvents()
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            PlanetLayer other = Find.WorldGrid.PlanetLayers.Values.FirstOrDefault(layer => layer != surface && layer.TilesCount > 0);
            Settlement town = towns.FirstOrDefault(s => Find.WorldGrid[s.Tile] is SurfaceTile tile && (tile.Roads?.Count ?? 0) == 0
                && (other == null || s.Tile.tileId < other.TilesCount));
            CompSettlementLife made = null;
            if (town == null)
            {
                made = MakePlaceTown(surface, other, towns.First(s => Comp.StateFor(s.Faction) != null).Faction);
                if (made == null)
                {
                    PlaceSkip("no road-free tile with a matching second-layer index can hold a town");
                    return;
                }
                town = made.Settlement;
                Log.Message(Tag + $"Places: no town of the world fits, one made on {town.Tile}");
            }
            Settlement wrong = towns.First(s => s != town);
            PlanetTile site = town.Tile;
            ChronicleLog original = Chronicle;
            var isolated = new ChronicleLog();
            Comp.chronicle = isolated;
            try
            {
                WithPlaceSelection(() =>
                {
                    SelectPlace(town);
                    if (!TraceSelection.TryGet(out TraceSelection selection) || selection.Object != town
                        || town.GetComponent<CompSettlementLife>()?.Active != true)
                    {
                        PlaceSkip("retained events require a selected active town");
                        return;
                    }
                    ExpectPlaceRows("no history");
                    ExpectPlacePane("road-free town without history", visible: false);
                    object empty = ReadPlaceCache();
                    ExpectPlaceRows("empty cache hit");
                    Expect(ReferenceEquals(ReadPlaceCache(), empty), "Places cache: an empty result was rescanned");

                    ChronicleEntry old = Rec(LWChronicleDefOf.LW_SettlementRazed, "older raze across a missing founding", tile: site, silent: true);
                    old.ticksAbs -= GenDate.TicksPerDay;
                    Rec(LWChronicleDefOf.LW_RuinResettled, "wrong town", town: wrong, tile: site, silent: true);
                    ExpectPlaceRows("wrong ID");
                    Expect(!ReferenceEquals(ReadPlaceCache(), empty), "Places cache: a recorded entry did not invalidate an empty result");

                    ChronicleEntry rebuild = Rec(LWChronicleDefOf.LW_RuinResettled, "exact rebuild", town: town, silent: true);
                    CheckPlaceGuards(selection, "cold");
                    ExpectPlaceRows("missing founding boundary", old, rebuild);
                    object warm = ReadPlaceCache();
                    ExpectPlaceRows("warm cache hit", old, rebuild);
                    Expect(warm != null && ReferenceEquals(ReadPlaceCache(), warm), "Places cache: a warm result was rescanned");
                    CheckPlaceGuards(selection, "warm");

                    ChronicleEntry player = Rec(LWChronicleDefOf.LW_PlayerDestroyedSettlement, "player raze without ID", tile: site, silent: true, player: true);
                    Expect(player.worldObjectId < 0, "Places fixture: player raze unexpectedly has an ID");
                    ChronicleEntry older = Rec(LWChronicleDefOf.LW_SettlementRazed, "recorded later with an earlier date", tile: site, silent: true);
                    older.ticksAbs = old.ticksAbs - 1;
                    PlanetTile missing = new PlanetTile(site.tileId, int.MaxValue);
                    Rec(LWChronicleDefOf.LW_SettlementRazed, "missing layer", tile: missing, silent: true);
                    ExpectPlaceRows("player raze and date ties", rebuild, player);

                    if (other == null)
                    {
                        // A missing second layer while Odyssey is active is a real layer regression: FAIL, not a skip.
                        if (ModsConfig.OdysseyActive) Expect(false, "Places: no second planet layer although Odyssey is active");
                        else PlaceSkip("no second planet layer");
                    }
                    else
                    {
                        Expect(site.tileId < other.TilesCount, "Places fixture: second layer has no matching index");
                        PlanetTile decoy = new PlanetTile(site.tileId, other);
                        Rec(LWChronicleDefOf.LW_PlayerDestroyedSettlement, "other layer raze", tile: decoy, silent: true);
                        Rec(LWChronicleDefOf.LW_RuinResettled, "other layer rebuild", town: town, tile: decoy, silent: true);
                        ExpectPlaceRows("same index on another layer", rebuild, player);
                        Log.Message(Tag + $"Places second-layer witness: index {site.tileId} on {surface.LayerID} and {other.LayerID}");
                    }

                    isolated.RollbackAfter(rebuild.id);
                    ExpectPlaceRows("rollback invalidation", old, rebuild);
                    SelectPlace(wrong);
                    ExpectPlaceRows("fresh selection");
                    SelectPlace(town);
                    ExpectPlaceRows("original selection again", old, rebuild);

                    Comp.chronicle = new ChronicleLog();
                    ChronicleEntry alone = Rec(LWChronicleDefOf.LW_RuinResettled, "rebuild alone", town: town, silent: true);
                    Chronicle.Revision = isolated.Revision;
                    ExpectPlaceRows("log replacement at the same revision", alone);

                    T.newsProtectDays = -1;
                    T.maxMajorEntries = 1;
                    Chronicle.followScannedId = alone.id;
                    Rec(LWChronicleDefOf.LW_LeaderChanged, "prune the rebuild", silent: true);
                    Expect(Chronicle.PruneRuns == 1 && Chronicle.Get(alone.id) == null, "Places fixture: the rebuild was not pruned");
                    ExpectPlaceRows("pruned rebuild");

                    if (OutpostsCompat.Active) CheckOutpostPane(town, isolated);
                });
            }
            finally
            {
                try { if (made != null) RemovePlaceTown(made); }
                finally { Comp.chronicle = original; }
            }
        }

        private static void CheckOutpostPane(Settlement town, ChronicleLog log)
        {
            Comp.chronicle = log;
            WorldObject outpost = WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("Outpost_Farming"));
            outpost.Tile = town.Tile;
            outpost.SetFaction(Faction.OfPlayer);
            try
            {
                Find.WorldObjects.Add(outpost);
                fixtureOutpostId = outpost.ID;
                SelectPlace(outpost);
                Expect(Find.WorldSelector.SingleSelectedObject == outpost, "Places VOE: the outpost was not selected");
                ExpectPlaceRows("VOE outpost with a local town record");
                var vanilla = outpost.GetInspectTabs()?.ToArray() ?? Array.Empty<InspectTabBase>();
                var pane = Find.World.UI.inspectPane.CurTabs;
                bool ordered = vanilla.Length > 0 && vanilla.All(tab => tab is not WITab_LocalTraces)
                    && pane?.SequenceEqual(vanilla) == true;
                Expect(ordered, "Places outpost: the pane changed the foreign tab sequence or added a Records tab");
                if (ordered) Log.Message(Tag + $"Places VOE: selected outpost {outpost.ID} with {vanilla.Length} foreign tabs in source order");
            }
            finally { if (outpost.Spawned) outpost.Destroy(); }
        }

        private static object ReadPlaceCache() => AccessTools.Field(typeof(WITab_LocalTraces), "placeCache").GetValue(null);

        private static void CheckPlaceGuards(TraceSelection selection, string temperature)
        {
            var readState = AccessTools.Method(typeof(TraceChecks), "ReadState")
                .CreateDelegate<Func<LivingWorldComponent, (uint, uint, int, int, int, int)>>();
            var before = readState(selection.Component);
            object cache = ReadPlaceCache();
            bool Hidden()
            {
                var rows = new List<string>();
                appendPlaceRows(selection, rows);
                return !WITab_LocalTraces.HasSections(selection) && rows.Count == 0 && ReferenceEquals(cache, ReadPlaceCache());
            }

            using (SimClock.History(-1))
                Expect(Hidden(), $"Places {temperature} cache: history returned rows or changed the cache");
            Expect(Task.Run(Hidden).GetAwaiter().GetResult(), $"Places {temperature} cache: off-thread call returned rows or changed the cache");
            Expect(readState(selection.Component) == before, $"Places {temperature} cache: a guarded read changed RNG, IDs or the Chronicle");
        }

        private static void ExpectPlaceRows(string stage, params ChronicleEntry[] expected)
        {
            Expect(TraceSelection.TryGet(out TraceSelection selection), $"Places {stage}: no live selection");
            var rows = new List<string>();
            appendPlaceRows(selection, rows);
            var want = expected.Length == 0 ? Enumerable.Empty<string>()
                : expected.Select(PlaceRow).Prepend("LW_PlacesRecorded".Translate().Resolve());
            Expect(rows.SequenceEqual(want), $"Places {stage}: expected [{string.Join(" | ", want)}], got [{string.Join(" | ", rows)}]");
        }

        private static void ExpectPlacePane(string stage, bool visible)
        {
            WITab_LocalTraces[] tabs = Find.World.UI.inspectPane.CurTabs?.OfType<WITab_LocalTraces>().ToArray()
                ?? Array.Empty<WITab_LocalTraces>();
            Expect(visible ? tabs.Length == 1 && tabs[0].IsVisible : tabs.Length == 0,
                $"Places {stage}: the real inspector must contain {(visible ? "one visible Records tab" : "no Records tab")}");
        }

        private static void SelectPlace(WorldObject obj)
        {
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(obj, playSound: false);
        }

        private static void WithPlaceSelection(Action check)
        {
            WorldSelector selector = Find.WorldSelector;
            PlanetTile tile = selector.SelectedTile;
            WorldObject[] selected = selector.SelectedObjects.ToArray();
            try { check(); }
            finally
            {
                selector.ClearSelection();
                if (tile.Valid) selector.SelectedTile = tile;
                foreach (WorldObject obj in selected)
                    if (obj.Spawned) selector.Select(obj, playSound: false);
            }
        }
    }
}
