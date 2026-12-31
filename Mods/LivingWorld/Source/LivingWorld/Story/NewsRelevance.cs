using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>How much a chronicle entry matters to the colony: its importance scaled down with distance and up when it
    /// touches the colony or something followed; no RNG and no effect on the simulation.</summary>
    public static class NewsRelevance
    {
        /// <summary>What a score needs, read once per digest or page rebuild (one pass over the settlements, the
        /// tributaries, the colonists' roots and the figures).</summary>
        public sealed class Context
        {
            internal PlanetTile home = PlanetTile.Invalid;
            /// <summary>Tiles that count as near: the same stretch as <see cref="Neighbourhood.Radius"/>, worked out here
            /// so a page never touches that class's cache.</summary>
            internal float radius;
            /// <summary>Faction loadID → tiles to its nearest town (infinite: only on another layer); the colony's own
            /// faction is left out.</summary>
            internal readonly Dictionary<int, float> factionDistance = new Dictionary<int, float>();
            internal readonly HashSet<int> touchTowns = new HashSet<int>();
            internal readonly HashSet<int> touchFactions = new HashSet<int>();
            internal readonly HashSet<int> touchFigures = new HashSet<int>();

            internal bool HasHome => home.Valid;
        }

        /// <summary>The context for the colony the world deals with (no home: distance counts for nothing).</summary>
        public static Context Build() => Build(Neighbourhood.Home?.Tile ?? PlanetTile.Invalid);

        /// <summary>The context around <paramref name="home"/> (<see cref="PlanetTile.Invalid"/>: no colony on the surface).</summary>
        internal static Context Build(PlanetTile home)
        {
            var c = new Context { home = home };
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction player = Faction.OfPlayer;
            var owners = new Dictionary<int, Faction>();
            var distances = new List<float>();
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                Faction f = s?.Faction;
                if (f?.def == null || f.IsPlayer || EmpireCompat.IsForeignManagedColony(s)) continue;
                owners[f.loadID] = f;
                if (!c.HasHome) continue;
                bool sameLayer = s.Tile.Layer == home.Layer;
                float d = sameLayer ? Find.WorldGrid.ApproxDistanceInTiles(home, s.Tile) : float.PositiveInfinity;
                if (sameLayer) distances.Add(d);
                if (!c.factionDistance.TryGetValue(f.loadID, out float best) || d < best) c.factionDistance[f.loadID] = d;
            }
            if (c.HasHome)
            {
                // The base range, stretched to the fourth-nearest town (a little beyond it), at most the neighbourhood's cap.
                distances.Sort();
                float reach = distances.Count == 0 ? 0f : distances[Mathf.Min(4, distances.Count) - 1] * 1.05f;
                c.radius = Mathf.Max(Tuning.T.newsNearRange, Mathf.Min(Neighbourhood.MaxRadius, reach));
                // Hostile factions touch the colony only when a town of theirs is within three times the range.
                foreach (KeyValuePair<int, float> kv in c.factionDistance)
                    if (kv.Value <= c.radius * 3f && owners[kv.Key].HostileTo(player)) c.touchFactions.Add(kv.Key);
            }
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                if (f?.def != null && !f.IsPlayer && !f.defeated && f.HasGoodwill && f.PlayerRelationKind == FactionRelationKind.Ally) c.touchFactions.Add(f.loadID);
            if (comp == null) return c;
            foreach (TributaryRecord r in comp.tributaries)
            {
                if (!r.Live) continue;
                if (r.settlementId >= 0) c.touchTowns.Add(r.settlementId);
                if (r.clientFactionId >= 0) c.touchFactions.Add(r.clientFactionId);
            }
            // The towns the colonists came from (the filter Roots.Notify uses: free colonists of the colony, alive).
            foreach (PawnRoot r in comp.roots)
                if (r.settlementId >= 0 && r.pawn != null && !r.pawn.Dead && r.pawn.Faction == player) c.touchTowns.Add(r.settlementId);
            foreach (Figure fig in comp.figures)
                if (fig.visits > 0) c.touchFigures.Add(fig.id);
            foreach (FollowKey k in comp.followed)
            {
                if (k.kind == FollowKind.Faction) c.touchFactions.Add(k.id);
                else if (k.kind == FollowKind.Town) c.touchTowns.Add(k.id);
                else c.touchFigures.Add(k.id);
            }
            return c;
        }

        /// <summary>importance weight × proximity × (touch factor when it touches the colony or something followed).</summary>
        public static float Score(ChronicleEntry e, Context c)
        {
            float weight = e.def.importance == ChronicleImportance.Major ? Tuning.T.newsMajorWeight : e.def.importance == ChronicleImportance.Notable ? 1f : 0.5f;
            return weight * (c.HasHome ? Proximity(e, c) : 1f) * (Touches(e, c) ? Tuning.T.newsTouchFactor : 1f);
        }

        /// <summary>It involves the colony, or a town, faction or person that matters to it (tributaries, the colonists'
        /// home towns, allies and nearby enemies, those met, those followed).</summary>
        public static bool Touches(ChronicleEntry e, Context c)
        {
            if (e.involvesPlayer || c.touchTowns.Contains(e.worldObjectId) || c.touchFactions.Contains(e.factionA) || c.touchFactions.Contains(e.factionB)) return true;
            if (e.figures != null)
                foreach (int id in e.figures)
                    if (c.touchFigures.Contains(id)) return true;
            return false;
        }

        /// <summary>1 within the near range, falling in a line to the far floor at three times the range, the floor
        /// beyond; the unknown share for an entry with neither a place nor a faction with a town.</summary>
        private static float Proximity(ChronicleEntry e, Context c)
        {
            float d = float.PositiveInfinity;
            if (e.tile.Valid)
            {
                if (e.tile.Layer == c.home.Layer) d = Find.WorldGrid.ApproxDistanceInTiles(c.home, e.tile);
            }
            else
            {
                bool known = false;
                if (e.factionA >= 0 && c.factionDistance.TryGetValue(e.factionA, out float a))
                {
                    known = true;
                    d = Mathf.Min(d, a);
                }
                if (e.factionB >= 0 && c.factionDistance.TryGetValue(e.factionB, out float b))
                {
                    known = true;
                    d = Mathf.Min(d, b);
                }
                if (!known) return Tuning.T.newsUnknownProximity;
            }
            float floor = Tuning.T.newsFarFloor;
            if (d <= c.radius) return 1f;
            if (d >= c.radius * 3f) return floor;
            return Mathf.Lerp(1f, floor, (d - c.radius) / (c.radius * 2f));
        }

        /// <summary>Highest score first, the older entry first among equals (the same order every time); what caused an entry is told before it.</summary>
        public static void Sort(List<ChronicleEntry> list, Context c)
        {
            var keyed = new List<(float score, ChronicleEntry e)>(list.Count);
            foreach (ChronicleEntry e in list) keyed.Add((Score(e, c), e));
            keyed.Sort((x, y) =>
            {
                int r = y.score.CompareTo(x.score);
                return r != 0 ? r : x.e.id.CompareTo(y.e.id);
            });
            var byId = new Dictionary<int, ChronicleEntry>(keyed.Count);
            foreach (var (_, e) in keyed) byId[e.id] = e;
            var told = new HashSet<ChronicleEntry>();
            list.Clear();
            foreach (var (_, e) in keyed) Tell(e);

            // The cause moves up to its effect and not the effect down: what matters most stays on top.
            void Tell(ChronicleEntry e)
            {
                if (!told.Add(e)) return;
                if (e.causeId >= 0 && byId.TryGetValue(e.causeId, out ChronicleEntry cause)) Tell(cause);
                list.Add(e);
            }
        }
    }
}
