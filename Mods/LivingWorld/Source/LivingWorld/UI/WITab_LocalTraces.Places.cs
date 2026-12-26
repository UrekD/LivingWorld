using System.Collections.Generic;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public partial class WITab_LocalTraces
    {
        private sealed class PlaceCache
        {
            private readonly System.WeakReference<LivingWorldComponent> component;
            private readonly System.WeakReference<WorldObject> selected;
            private readonly System.WeakReference<ChronicleLog> log;
            private readonly System.WeakReference<PlanetLayer> layer;
            private readonly int revision, tileIndex, objectId;
            internal ChronicleEntry first, second;

            internal PlaceCache(TraceSelection selection, ChronicleLog history)
            {
                // The shared tab outlives a world. Keep the last lookup without retaining that world.
                component = new(selection.Component);
                selected = new(selection.Object);
                log = new(history);
                layer = new(selection.Layer);
                revision = history.Revision;
                tileIndex = selection.TileIndex;
                objectId = selection.Object.ID;
            }

            internal bool Matches(TraceSelection selection, ChronicleLog history) =>
                revision == history.Revision && tileIndex == selection.TileIndex && objectId == selection.Object.ID
                && layer.TryGetTarget(out PlanetLayer cachedLayer) && cachedLayer == selection.Layer
                && log.TryGetTarget(out ChronicleLog cachedLog) && cachedLog == history
                && component.TryGetTarget(out LivingWorldComponent cachedComponent) && cachedComponent == selection.Component
                && selected.TryGetTarget(out WorldObject cachedObject) && cachedObject == selection.Object;
        }

        private static PlaceCache placeCache;

        static partial void PlacesAvailable(TraceSelection selection, ref bool available)
        {
            available = PlaceEvents(selection)?.first != null;
        }

        static partial void AppendPlaces(TraceSelection selection, List<string> rows)
        {
            PlaceCache events = PlaceEvents(selection);
            if (events?.first == null) return;
            rows.Add("LW_PlacesRecorded".Translate());
            AddRow(events.first);
            if (events.second != null) AddRow(events.second);

            void AddRow(ChronicleEntry entry) => rows.Add("LW_PlacesEvent".Translate(entry.DateString, entry.text));
        }

        private static PlaceCache PlaceEvents(TraceSelection selection)
        {
            LivingWorldComponent comp = TraceContext.Live;
            if (comp == null || comp != selection.Component || comp.chronicle == null) return null;
            bool ruin = selection.Object is DestroyedSettlement;
            if (!ruin && !(selection.Object is Settlement town && town.GetComponent<CompSettlementLife>()?.Active == true))
                return null;

            ChronicleLog log = comp.chronicle;
            int id = selection.Object.ID;
            PlaceCache cached = placeCache;
            if (cached?.Matches(selection, log) == true) return cached;

            ChronicleEntry destruction = null, rebuild = null;
            int destructionOrder = -1, rebuildOrder = -1;
            for (int i = 0; i < log.entries.Count; i++)
            {
                ChronicleEntry entry = log.entries[i];
                if (entry == null) continue;
                bool destroyed = entry.defName is "LW_SettlementRazed" or "LW_PlayerDestroyedSettlement" or "LW_TownSilent";
                bool rebuilt = !ruin && entry.defName == "LW_RuinResettled" && entry.worldObjectId == id;
                if ((!destroyed && !rebuilt) || Territory.LayerOf(entry.tile) != selection.Layer || entry.tile.tileId != selection.TileIndex)
                    continue;

                // Later records at an equal tick win within each event type.
                if (destroyed && (destruction == null || entry.ticksAbs >= destruction.ticksAbs))
                {
                    destruction = entry;
                    destructionOrder = i;
                }
                if (rebuilt && (rebuild == null || entry.ticksAbs >= rebuild.ticksAbs))
                {
                    rebuild = entry;
                    rebuildOrder = i;
                }
            }

            var next = new PlaceCache(selection, log);
            if (ruin) next.first = destruction;
            else if (rebuild != null)
            {
                bool destructionFirst = destruction != null && (destruction.ticksAbs < rebuild.ticksAbs
                    || (destruction.ticksAbs == rebuild.ticksAbs && destructionOrder < rebuildOrder));
                next.first = destructionFirst ? destruction : rebuild;
                next.second = destructionFirst ? rebuild : destruction;
            }
            return placeCache = next;
        }
    }
}
