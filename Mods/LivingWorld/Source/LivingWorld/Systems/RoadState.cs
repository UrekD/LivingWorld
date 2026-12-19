using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LivingWorld
{
    public enum RouteState : byte { Open, Blocked, Finished, Abandoned }

    /// <summary>
    /// One undirected road link between neighbouring surface tiles that this mod changed: what was there before, what it
    /// wrote last, and who holds it up. Links the mod never changed have no entry. Defs are saved by name.
    /// </summary>
    public class RoadEdge : IExposable
    {
        /// <summary>(lower tile id, higher tile id), see <see cref="Roads.EdgeKey"/>.</summary>
        public long key;
        /// <summary>The def found before the mod first wrote this link (null: none).</summary>
        public string baseline;
        /// <summary>The def the mod wrote last: the link counts as ours only while it still reads this on both tiles.</summary>
        public string written;
        /// <summary>Ids of the NPC routes that built or share this link.</summary>
        public List<int> claims = new List<int>();
        /// <summary>A player's caravan laid it: never degraded.</summary>
        public bool player;

        public RoadDef BaselineDef => baseline == null ? null : DefDatabase<RoadDef>.GetNamedSilentFail(baseline);

        public RoadDef WrittenDef => written == null ? null : DefDatabase<RoadDef>.GetNamedSilentFail(written);

        public void ExposeData()
        {
            Scribe_Values.Look(ref key, "key");
            Scribe_Values.Look(ref baseline, "baseline");
            Scribe_Values.Look(ref written, "written");
            Scribe_Collections.Look(ref claims, "claims", LookMode.Value);
            Scribe_Values.Look(ref player, "player");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) claims ??= new List<int>();
        }
    }

    /// <summary>A road an NPC town builds between itself and a trade partner, one link a day.</summary>
    public class RoadRoute : IExposable
    {
        public int id;
        /// <summary>The builder's faction (loadID) when the route began: war and ownership are judged against it.</summary>
        public int factionId;
        /// <summary>World object ids of the builder town and the town at the other end (never rebound to a refounded town on the same tile).</summary>
        public int builderId, otherId;
        public List<int> tiles = new List<int>();
        public string def;
        /// <summary>Index into <see cref="tiles"/> of the next link to lay (link i joins tiles[i] and tiles[i + 1]).</summary>
        public int next;
        public RouteState state;
        /// <summary>Sim time the route has been blocked since (<see cref="FactionState.Never"/> when not blocked).</summary>
        public int blockedSince = FactionState.Never;
        public float condition = 1f;
        /// <summary>Last degrade check found it neglected (abandoned, an end gone or at war): its links no longer hold others up.</summary>
        public bool decaying;
        /// <summary>Links this route actually changed.</summary>
        public int changed;
        /// <summary>Silver the builder's treasury has paid for this route so far.</summary>
        public float paid;
        /// <summary>The links it holds (keys of the ledger entries that list this route as a claim).</summary>
        public List<long> claimed = new List<long>();

        public RoadDef Def => def == null ? null : DefDatabase<RoadDef>.GetNamedSilentFail(def);

        public bool Building => state == RouteState.Open || state == RouteState.Blocked;

        public long PairKey => Roads.PairKey(builderId, otherId);

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref factionId, "faction");
            Scribe_Values.Look(ref builderId, "builder");
            Scribe_Values.Look(ref otherId, "other");
            Scribe_Collections.Look(ref tiles, "tiles", LookMode.Value);
            Scribe_Values.Look(ref def, "def");
            Scribe_Values.Look(ref next, "next");
            Scribe_Values.Look(ref state, "state");
            Scribe_Values.Look(ref blockedSince, "blockedSince", FactionState.Never);
            Scribe_Values.Look(ref condition, "condition", 1f);
            Scribe_Values.Look(ref decaying, "decaying");
            Scribe_Values.Look(ref changed, "changed");
            Scribe_Values.Look(ref paid, "paid");
            Scribe_Collections.Look(ref claimed, "claimed", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                tiles ??= new List<int>();
                claimed ??= new List<long>();
            }
        }
    }

    /// <summary>Everything the roads feature saves in the world component. Pre-roads saves have none of it: all defaults are empty.</summary>
    public class RoadState : IExposable
    {
        public List<RoadEdge> edges = new List<RoadEdge>();
        public List<RoadRoute> routes = new List<RoadRoute>();
        /// <summary>Goods delivered between an unordered pair of settlements (<see cref="Roads.PairKey"/>), decaying daily.</summary>
        public Dictionary<long, float> traffic = new Dictionary<long, float>();
        /// <summary>Pair → sim time before which it is not planned again.</summary>
        public Dictionary<long, int> backoff = new Dictionary<long, int>();
        /// <summary>Towns the colony has already been credited with joining by road (once each).</summary>
        public List<int> joinedTowns = new List<int>();
        public int lastCheckTick = FactionState.Never, lastDegradeTick = FactionState.Never, lastFameTick = FactionState.Never;
        /// <summary>The colony's road contracts (Systems/RoadContracts.cs): at most one is open.</summary>
        public List<RoadContract> contracts = new List<RoadContract>();
        /// <summary>Pair → sim time before which it is not offered as a contract again.</summary>
        public Dictionary<long, int> contractSkip = new Dictionary<long, int>();
        /// <summary>When the next contract may be offered (<see cref="FactionState.Never"/>: the first search only sets the grace).</summary>
        public int nextContractTick = FactionState.Never;

        /// <summary>v0.4 followups F: the dated road history under its own key; empty for an old save and a new game alike.</summary>
        internal List<RoadDay> history = new List<RoadDay>();

        /// <summary>Rebuilt in PostLoadInit; keeps <see cref="RoadHistory.Note"/> at one lookup per write.</summary>
        [Unsaved]
        internal Dictionary<(long pair, int day), RoadDay> historyIndex = new Dictionary<(long pair, int day), RoadDay>();

        /// <summary>
        /// Pairs admitted per day, rebuilt with <see cref="historyIndex"/>: v0.4 15 keeps the day's admission count here so a
        /// write never scans the row list to find out whether the day is full.
        /// </summary>
        [Unsaved]
        internal Dictionary<int, int> historyAdmitted = new Dictionary<int, int>();

        /// <summary>The day the window was last pruned to; <see cref="RoadHistory.Note"/> prunes both structures when it moves.</summary>
        [Unsaved]
        internal int historyPrunedDay = int.MinValue;

        /// <summary>Incremented on every history change so the tab's render cache knows when to re-read.</summary>
        [Unsaved]
        internal int historyVersion;

        // Set from the incoming world format before normalization. Prepared worlds defer the migration until re-enable.
        internal bool migrateClaims;

        // Derived indexes (not saved).
        private readonly Dictionary<long, RoadEdge> edgeByKey = new Dictionary<long, RoadEdge>();
        private readonly Dictionary<int, RoadRoute> routeById = new Dictionary<int, RoadRoute>();
        private readonly Dictionary<long, RoadRoute> routeByPair = new Dictionary<long, RoadRoute>();

        public RoadEdge Edge(long key) => edgeByKey.TryGetValue(key, out RoadEdge e) ? e : null;

        public RoadRoute Route(int id) => routeById.TryGetValue(id, out RoadRoute r) ? r : null;

        /// <summary>The route record for the pair, whatever its state.</summary>
        public RoadRoute RouteFor(long pair) => routeByPair.TryGetValue(pair, out RoadRoute r) ? r : null;

        public void Add(RoadEdge e)
        {
            edges.Add(e);
            edgeByKey[e.key] = e;
        }

        public void Add(RoadRoute r)
        {
            routes.Add(r);
            routeById[r.id] = r;
            routeByPair[r.PairKey] = r;
        }

        /// <summary>Forgets the link's entry and lets every route that listed it let go. The road itself is not touched.</summary>
        public void Drop(RoadEdge e)
        {
            edges.Remove(e);
            edgeByKey.Remove(e.key);
            foreach (int id in e.claims)
                if (routeById.TryGetValue(id, out RoadRoute r)) r.claimed.Remove(e.key);
            e.claims.Clear();
        }

        public void Drop(RoadRoute r)
        {
            routes.Remove(r);
            routeById.Remove(r.id);
            if (routeByPair.TryGetValue(r.PairKey, out RoadRoute at) && at == r) routeByPair.Remove(r.PairKey);
            foreach (long key in r.claimed)
                if (edgeByKey.TryGetValue(key, out RoadEdge e)) e.claims.Remove(r.id);
            r.claimed.Clear();
        }

        public int OpenCount(int factionId = -1)
        {
            int n = 0;
            foreach (RoadRoute r in routes)
                if (r.Building && (factionId < 0 || r.factionId == factionId)) n++;
            return n;
        }

        public void ExposeData()
        {
            Scribe_Collections.Look(ref edges, "edges", LookMode.Deep);
            Scribe_Collections.Look(ref routes, "routes", LookMode.Deep);
            Scribe_Collections.Look(ref traffic, "traffic", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref backoff, "backoff", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref joinedTowns, "joinedTowns", LookMode.Value);
            Scribe_Values.Look(ref lastCheckTick, "lastCheck", FactionState.Never);
            Scribe_Values.Look(ref lastDegradeTick, "lastDegrade", FactionState.Never);
            Scribe_Values.Look(ref lastFameTick, "lastFame", FactionState.Never);
            Scribe_Collections.Look(ref contracts, "contracts", LookMode.Deep);
            Scribe_Collections.Look(ref contractSkip, "contractSkip", LookMode.Value, LookMode.Value);
            Scribe_Values.Look(ref nextContractTick, "nextContract", FactionState.Never);
            // The history keys on its own: an old save simply has no rows, and the index is rebuilt from them below.
            Scribe_Collections.Look(ref history, "lw_roadHistory", LookMode.Deep);
            if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
            edges ??= new List<RoadEdge>();
            routes ??= new List<RoadRoute>();
            traffic ??= new Dictionary<long, float>();
            backoff ??= new Dictionary<long, int>();
            joinedTowns ??= new List<int>();
            contracts ??= new List<RoadContract>();
            contractSkip ??= new Dictionary<long, int>();
            // A def removed since the save: its entries cannot be judged any more (their links stay as they are).
            edges.RemoveAll(e => e == null || e.WrittenDef == null || (e.baseline != null && e.BaselineDef == null));
            routes.RemoveAll(r => r == null || r.Def == null);
            edgeByKey.Clear();
            foreach (RoadEdge e in edges) edgeByKey[e.key] = e;
            routeById.Clear();
            routeByPair.Clear();
            foreach (RoadRoute r in routes)
            {
                routeById[r.id] = r;
                routeByPair[r.PairKey] = r;
            }
            NormalizeContracts();
            history ??= new List<RoadDay>();
            NormalizeHistory();
        }

        /// <summary>The row stored for a pair-day, or null; the index is kept in sync by <see cref="RoadHistory.Note"/> and the rebuild.</summary>
        internal RoadDay HistoryAt(long pair, int day) =>
            historyIndex != null && historyIndex.TryGetValue((pair, day), out RoadDay d) ? d : null;

        /// <summary>Rebuilds the row index and the per-day admission counts together, so a write reads neither by scanning.</summary>
        internal void RebuildHistoryIndex()
        {
            historyIndex ??= new Dictionary<(long pair, int day), RoadDay>();
            historyAdmitted ??= new Dictionary<int, int>();
            historyIndex.Clear();
            historyAdmitted.Clear();
            foreach (RoadDay row in history)
            {
                if (row == null) continue;
                historyIndex[(row.pair, row.day)] = row;
                historyAdmitted.TryGetValue(row.day, out int used);
                historyAdmitted[row.day] = used + 1;
            }
            historyPrunedDay = int.MinValue; // the next write prunes to the current window
        }

        /// <summary>A hand-edited or corrupt history: no nulls, nothing outside the window, no duplicate pair-days, sorted, and the caps applied (first 128 pairs per day, 896 rows worldwide) before the index is rebuilt.</summary>
        private void NormalizeHistory()
        {
            int today = RoadHistory.DayOf(SimClock.TicksAbs);
            int minDay = today - RoadHistory.WindowDays + 1;
            history.RemoveAll(r => r == null || r.pair <= 0 || r.day < minDay || r.day > today
                || !double.IsFinite(r.units) || r.units < 0 || r.arrivals < 0
                || (r.units <= 0 && r.arrivals <= 0));
            history.Sort((a, b) => a.day != b.day ? a.day.CompareTo(b.day) : a.pair.CompareTo(b.pair));
            var seen = new HashSet<(long, int)>();
            var perDay = new Dictionary<int, int>();
            var kept = new List<RoadDay>(history.Count);
            foreach (RoadDay row in history)
            {
                if (!seen.Add((row.pair, row.day))) continue; // a duplicate pair-day loads once
                int used = perDay.TryGetValue(row.day, out int n) ? n : 0;
                if (used >= RoadHistory.PairsPerDay) continue; // the day's first pairs stay; later ones are dropped whole
                perDay[row.day] = used + 1;
                kept.Add(row);
                if (kept.Count == RoadHistory.MaxRecords) break;
            }
            history.Clear();
            history.AddRange(kept);
            RebuildHistoryIndex();
        }

        /// <summary>A hand-edited or corrupt save: no null contracts, the caravan list parallel to the edges, and at most one open contract (the lowest id stays).</summary>
        internal void NormalizeContracts()
        {
            contracts.RemoveAll(c => c == null);
            foreach (RoadContract c in contracts)
            {
                c.edges ??= new List<long>();
                c.edgeCaravans ??= new List<int>();
                while (c.edgeCaravans.Count < c.edges.Count) c.edgeCaravans.Add(-1);
                if (c.edgeCaravans.Count > c.edges.Count) c.edgeCaravans.RemoveRange(c.edges.Count, c.edgeCaravans.Count - c.edges.Count);
            }
            RoadContract keep = null;
            foreach (RoadContract c in contracts)
                if (c.Open && (keep == null || c.id < keep.id)) keep = c;
            int now = Current.Game?.tickManager?.TicksGame ?? 0, voided = 0;
            foreach (RoadContract c in contracts)
            {
                if (!c.Open || c == keep) continue;
                c.phase = RoadContractPhase.Void;
                c.endedTick = now;
                voided++;
            }
            if (voided > 0) LWLog.Warning($"road contracts: {voided} extra open contract(s) in the save made void (kept {keep.id})");
        }
    }
}
