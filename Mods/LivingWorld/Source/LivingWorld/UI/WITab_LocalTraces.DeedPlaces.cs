using System.Collections.Generic;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    internal static class DeedPlaces
    {
        private sealed class Index
        {
            private readonly System.WeakReference<World> world;
            private readonly System.WeakReference<ChronicleLog> log;
            private readonly int revision;
            internal readonly Dictionary<(int townId, int tileId), ChronicleEntry> ByPlace = new();
            internal readonly List<ChronicleEntry> NewestFirst = new();

            internal Index(World currentWorld, ChronicleLog history, PlanetLayer surface)
            {
                world = new(currentWorld);
                log = new(history);
                revision = history.Revision;
                // The Chronicle appends in ID order. A later write wins even if it records an older date.
                for (int i = history.entries.Count - 1; i >= 0; i--)
                {
                    ChronicleEntry entry = history.entries[i];
                    if (TryPlace(entry, surface, out var place) && ByPlace.TryAdd(place, entry))
                        NewestFirst.Add(entry);
                }
            }

            internal bool Matches(World currentWorld, ChronicleLog history) =>
                revision == history.Revision && world.TryGetTarget(out World cachedWorld) && cachedWorld == currentWorld
                && log.TryGetTarget(out ChronicleLog cachedLog) && cachedLog == history;
        }

        private static Index index;

        private static Index For(LivingWorldComponent comp, PlanetLayer surface)
        {
            if (comp?.chronicle?.entries == null || surface == null) return null;
            ChronicleLog history = comp.chronicle;
            if (index?.Matches(comp.world, history) != true) index = new Index(comp.world, history, surface);
            return index;
        }

        internal static IEnumerable<(ChronicleEntry entry, Settlement town)> Latest()
        {
            LivingWorldComponent comp = TraceContext.Live;
            PlanetLayer surface = comp?.world.grid?.Surface;
            Index deeds = For(comp, surface);
            if (deeds == null) yield break;

            int shown = 0;
            foreach (ChronicleEntry entry in deeds.NewestFirst)
            {
                if (ResolveTown(entry, surface) is not Settlement town) continue;
                yield return (entry, town);
                if (++shown == 3) yield break;
            }
        }

        internal static ChronicleEntry At(TraceSelection selection)
        {
            LivingWorldComponent comp = TraceContext.Live;
            PlanetLayer surface = comp?.world.grid?.Surface;
            if (comp == null || selection.Component != comp || selection.Layer != surface || selection.Object is not Settlement town)
                return null;

            ChronicleEntry entry = LatestAt(comp, surface, town.ID, selection.TileIndex);
            return ResolveTown(entry, surface) == town ? entry : null;
        }

        internal static Settlement ResolveLatestTown(LivingWorldComponent comp, ChronicleEntry entry)
        {
            PlanetLayer surface = comp.world.grid?.Surface;
            Settlement town = ResolveTown(entry, surface);
            return town != null && LatestAt(comp, surface, town.ID, town.Tile.tileId) == entry ? town : null;
        }

        private static ChronicleEntry LatestAt(LivingWorldComponent comp, PlanetLayer surface, int townId, int tileId) =>
            For(comp, surface)?.ByPlace.GetValueOrDefault((townId, tileId));

        private static Settlement ResolveTown(ChronicleEntry entry, PlanetLayer surface)
        {
            if (!TryPlace(entry, surface, out var place)
                || LivingWorldComponent.WorldObjectById(place.townId) is not Settlement { Spawned: true, Destroyed: false } town)
                return null;

            PlanetTile tile = town.Tile;
            return tile.tileId == place.tileId && Territory.LayerOf(tile) == surface && town.SelectableNow ? town : null;
        }

        private static bool TryPlace(ChronicleEntry entry, PlanetLayer surface, out (int townId, int tileId) place)
        {
            place = default;
            if (entry is not { involvesPlayer: true, worldObjectId: >= 0 } || string.IsNullOrWhiteSpace(entry.text)
                || surface == null || Territory.LayerOf(entry.tile) != surface)
                return false;

            if (entry.defName is not ("LW_PlayerTookTown" or "LW_ColonyRaidedTown" or "LW_AidDelivered" or "LW_ColonyRoadJoined"
                or "LW_RoadContractDone" or "LW_ColonyBrokeSiege" or "LW_ColonyDefended" or "LW_ColonySavedTown"))
                return false;

            place = (entry.worldObjectId, entry.tile.tileId);
            return true;
        }
    }

    public partial class WITab_LocalTraces
    {
        static partial void DeedPlacesAvailable(TraceSelection selection, ref bool available) => available = DeedPlaces.At(selection) != null;

        static partial void AppendDeedPlaces(TraceSelection selection, List<string> rows)
        {
            if (DeedPlaces.At(selection) is ChronicleEntry entry)
                rows.Add("LW_DeedPlacesLocal".Translate(entry.DateString, entry.text).Resolve());
        }
    }
}
