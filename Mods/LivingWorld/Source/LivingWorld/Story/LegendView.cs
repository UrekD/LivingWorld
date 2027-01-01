using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public enum LegendMode : byte { Timeline, Peoples, Wars, Places, Ages }

    [Flags]
    public enum LegendChip : byte { None = 0, Eras = 1, Peoples = 2, Wars = 4, Places = 8, Rulers = 16 }

    /// <summary>What the legends list shows: kind chips (none = all), one faction (-1 = any; named as A or B), a year range,
    /// major records only.</summary>
    public readonly record struct LegendFilter(LegendChip Chips, int Faction, int YearMin, int YearMax, bool Major)
    {
        public static readonly LegendFilter None = new(LegendChip.None, -1, int.MinValue, int.MaxValue, false);
    }

    /// <summary>One row of the legends list: a header (a people and its entry count) or an entry (a record and its text).</summary>
    public sealed class LegendRow
    {
        public bool IsHeader;
        public string key, label;
        public int count;
        public bool collapsed;
        public LegendRecord record;
        public string text;
        public int indent;
        /// <summary>The faction the row is about (factionA of the record, -1: none; Peoples headers carry the people, their rows
        /// none); whether it is a live link is asked of <see cref="LegendView.LinkFor"/>.</summary>
        public int faction = -1;
        /// <summary>The name a header's link button shows.</summary>
        public string linkName;
        /// <summary>The expanded detail this row carries (null: none); the list's detail button reads it.</summary>
        public string detail;

        public static LegendRow Header(string key, string label, int count, bool collapsed, int faction = -1, string linkName = null) =>
            new LegendRow { IsHeader = true, key = key, label = label, count = count, collapsed = collapsed, faction = faction, linkName = linkName };

        public static LegendRow Entry(LegendRecord record, string text, int indent, int faction) =>
            new LegendRow { record = record, text = text, indent = indent, faction = faction };
    }

    /// <summary>The world's legends as a read-only list: modes, chips and filters, with each record's text cached per id until
    /// the source list changes; reads draw no random numbers and change nothing.</summary>
    public sealed class LegendView
    {
        public const int MajorWeight = 50;
        internal const string UnattributedKey = "p-1";

        private readonly Func<LegendRecord, string> render;
        private readonly Func<int, bool> isLive;
        private IReadOnlyList<LegendRecord> source = Array.Empty<LegendRecord>();
        private int sourceStamp = int.MinValue, sourceCount = -1, version, collapseVersion, detailVersion;
        private readonly Dictionary<int, (LegendRecord rec, string text)> texts = new Dictionary<int, (LegendRecord, string)>();
        private int detailId = -1;
        private readonly Dictionary<int, bool> liveMemo = new Dictionary<int, bool>();
        private readonly HashSet<string> collapsed = new HashSet<string>();
        private Derived derived;
        private IReadOnlyList<LegendRow> lastRows;
        private (LegendMode, LegendFilter, int, int, int) lastKey;

        /// <summary>How many times a record was rendered (a chip click or a range drag must not raise it).</summary>
        public int RenderCalls { get; private set; }

        public LegendView(Func<int, bool> isLive = null, Func<LegendRecord, string> render = null)
        {
            this.isLive = isLive;
            this.render = render ?? LegendRecords.Render;
        }

        // The single source of where a kind is shown: tested against a literal copy.
        public static bool Placed(LegendMode mode, LegendKind kind) => mode switch
        {
            LegendMode.Timeline => true,
            LegendMode.Peoples => kind is LegendKind.Rise or LegendKind.Dynasty or LegendKind.Collapse or LegendKind.DarkAge or LegendKind.Fall,
            LegendMode.Wars => kind == LegendKind.War,
            LegendMode.Places => kind is LegendKind.Ruin or LegendKind.Fall,
            LegendMode.Ages => kind is LegendKind.Era or LegendKind.DarkAge,
            _ => false,
        };

        // The fall of a home of the colony is no fact of a people: every home has the same faction.
        private static bool Placed(LegendMode mode, LegendRecord r) =>
            Placed(mode, r.kind) && !(mode == LegendMode.Peoples && r.kind == LegendKind.Fall && LegendRecords.IsHome(r));

        /// <summary>The chips a kind answers to (Founding, Relic and an unknown kind: none, so a chip hides them; Timeline shows
        /// without a chip).</summary>
        public static LegendChip ChipsOf(LegendKind kind) => kind switch
        {
            LegendKind.Era or LegendKind.DarkAge or LegendKind.Collapse => LegendChip.Eras,
            LegendKind.Rise => LegendChip.Peoples,
            LegendKind.Dynasty => LegendChip.Peoples | LegendChip.Rulers,
            LegendKind.Fall => LegendChip.Peoples | LegendChip.Places,
            LegendKind.War => LegendChip.Wars,
            LegendKind.Ruin => LegendChip.Places,
            _ => LegendChip.None,
        };

        public static bool Passes(LegendRecord r, LegendFilter f) =>
            (f.Chips == LegendChip.None || (ChipsOf(r.kind) & f.Chips) != 0)
            && (f.Faction < 0 || r.factionA == f.Faction || r.factionB == f.Faction)
            && r.year >= f.YearMin && r.year <= f.YearMax
            && (!f.Major || r.weight >= MajorWeight);

        private static int Older(LegendRecord a, LegendRecord b)
        {
            int c = a.year.CompareTo(b.year);
            if (c == 0) c = a.day.CompareTo(b.day);
            return c != 0 ? c : a.id.CompareTo(b.id);
        }

        private static int Newer(LegendRecord a, LegendRecord b) => Older(b, a);

        /// <summary>The first and one past the last row to draw for the scroll position (offsets: the top of each row, then total
        /// height); a binary search, no allocation.</summary>
        public static (int first, int last) VisibleRange(float[] offsets, float scrollY, float viewH)
        {
            int n = offsets == null ? 0 : offsets.Length - 1;
            if (n <= 0) return (0, 0);
            int lo = 0, hi = n - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (offsets[mid] <= scrollY) lo = mid; else hi = mid - 1;
            }
            float bottom = scrollY + viewH;
            int a = lo, b = n;
            while (a < b)
            {
                int mid = (a + b) / 2;
                if (offsets[mid] >= bottom) b = mid; else a = mid + 1;
            }
            return (lo, Math.Max(lo, a));
        }

        /// <summary>Takes the list to show; true when it differs from the last one, drops the rows but keeps cached texts while
        /// the same list stands, and keeps open details while their record stands.</summary>
        public bool Sync(IReadOnlyList<LegendRecord> list, int stamp)
        {
            list ??= Array.Empty<LegendRecord>();
            bool sameList = ReferenceEquals(list, source);
            if (sameList && stamp == sourceStamp && list.Count == sourceCount) return false;
            source = list;
            sourceStamp = stamp;
            sourceCount = list.Count;
            version++;
            if (!sameList) { texts.Clear(); detailId = -1; }
            else if (detailId >= 0)
            {
                // Lost evidence, read off the new list before any cached index is used: the open record is gone from the list,
                // its id is shared by two records, a restored Rise's cause id is duplicated, or it carries no detail.
                derived = null;
                LegendRecord open = null;
                bool shared = false;
                for (int i = 0; i < list.Count; i++)
                    if (list[i].id == detailId)
                    {
                        if (open != null) { shared = true; break; }
                        open = list[i];
                    }
                if (shared || open == null || DetailFor(open) == null || CauseDuplicated(open, list)) detailId = -1;
            }
            liveMemo.Clear();
            derived = null;
            lastRows = null;
            return true;
        }

        /// <summary>Forgets which factions are alive (the page calls it when it opens).</summary>
        public void ForgetLive()
        {
            liveMemo.Clear();
            derived = null;
            lastRows = null;
        }

        public IReadOnlyList<LegendRecord> Source => source;

        public bool HasEra => Derive().hasEra;

        public (int min, int max) YearBounds => (Derive().minYear, Derive().maxYear);

        /// <summary>Every faction named in a record (as A or B): living first, then by name.</summary>
        public IReadOnlyList<(int id, string name, bool live)> Factions => Derive().factions;

        public bool IsCollapsed(string key) => collapsed.Contains(key);

        public void ToggleCollapsed(string key)
        {
            if (!collapsed.Remove(key)) collapsed.Add(key);
            collapseVersion++;
        }

        /// <summary>The faction to link to (a living one only: a fallen people has no card on the Factions page), -1 for none.</summary>
        public int LinkFor(LegendRow row) => row != null && row.faction >= 0 && Live(row.faction) ? row.faction : -1;

        private bool Live(int id)
        {
            if (id < 0 || isLive == null) return false;
            if (!liveMemo.TryGetValue(id, out bool live)) liveMemo[id] = live = isLive(id);
            return live;
        }

        /// <summary>The text of a record (<see cref="LegendRecords.Render"/>), made once per record until the list changes; a
        /// cache hit answers only for the very record that made it.</summary>
        public string TextOf(LegendRecord r)
        {
            if (texts.TryGetValue(r.id, out (LegendRecord rec, string text) cached) && ReferenceEquals(cached.rec, r)) return cached.text;
            RenderCalls++;
            string text = render(r);
            texts[r.id] = (r, text);
            return text;
        }

        private sealed class People
        {
            public int first = int.MaxValue, fall = -1;
            public string name, label;
            public LegendRecord newest;
        }

        private sealed class Derived
        {
            public int minYear, maxYear;
            public bool hasEra;
            public readonly Dictionary<int, int> houseUntil = new Dictionary<int, int>(), eraNext = new Dictionary<int, int>();
            /// <summary>Every record by id, indexed before any filter; an id held by more than one record maps to null (ambiguous,
            /// never matched).</summary>
            public readonly Dictionary<int, LegendRecord> byId = new Dictionary<int, LegendRecord>();
            public readonly Dictionary<int, People> people = new Dictionary<int, People>();
            /// <summary>The text of a record with its suffix (a house's span), made once per record while the source stands; keyed
            /// by the record, so a removed duplicate cannot supply it.</summary>
            public readonly Dictionary<LegendRecord, string> suffixed = new Dictionary<LegendRecord, string>();
            public List<(int id, string name, bool live)> factions = new List<(int, string, bool)>();
        }

        private Derived Derive()
        {
            if (derived != null) return derived;
            var d = new Derived();
            var dynasties = new Dictionary<int, List<LegendRecord>>();
            var eras = new List<LegendRecord>();
            var names = new Dictionary<int, (LegendRecord rec, string name)>();
            d.minYear = int.MaxValue;
            d.maxYear = int.MinValue;
            void Name(int id, LegendRecord r, string name)
            {
                if (id < 0 || name.NullOrEmpty()) return;
                if (!names.TryGetValue(id, out var known) || Older(known.rec, r) < 0) names[id] = (r, name);
            }
            for (int i = 0; i < source.Count; i++)
            {
                LegendRecord r = source[i];
                d.minYear = Math.Min(d.minYear, r.year);
                d.maxYear = Math.Max(d.maxYear, r.year);
                if (d.byId.TryGetValue(r.id, out LegendRecord first)) { if (!ReferenceEquals(first, r)) d.byId[r.id] = null; }
                else d.byId[r.id] = r;
                Name(r.factionA, r, r.nameA);
                Name(r.factionB, r, r.nameB);
                if (r.kind == LegendKind.Era) eras.Add(r);
                if (r.kind == LegendKind.Dynasty)
                {
                    if (!dynasties.TryGetValue(r.factionA, out var list)) dynasties[r.factionA] = list = new List<LegendRecord>();
                    list.Add(r);
                }
                if (Placed(LegendMode.Peoples, r) && r.factionA >= 0)
                {
                    if (!d.people.TryGetValue(r.factionA, out People p)) d.people[r.factionA] = p = new People();
                    p.first = Math.Min(p.first, r.year);
                    if (r.kind == LegendKind.Fall) p.fall = Math.Max(p.fall, r.year);
                    if (!r.nameA.NullOrEmpty() && (p.newest == null || Older(p.newest, r) < 0)) (p.newest, p.name) = (r, r.nameA);
                }
            }
            if (source.Count == 0) d.minYear = d.maxYear = 0;
            // A house's span closes only when the next record names it as the line it ends: a culled record in between leaves it open.
            foreach (List<LegendRecord> list in dynasties.Values)
            {
                list.Sort(Older);
                for (int i = 0; i + 1 < list.Count; i++)
                    if (!list[i].detail.NullOrEmpty() && list[i + 1].nameB == list[i].detail) d.houseUntil[list[i].id] = list[i + 1].year;
            }
            eras.Sort(Older);
            d.hasEra = eras.Count > 0;
            for (int i = 0; i + 1 < eras.Count; i++) d.eraNext[eras[i].id] = eras[i + 1].year;
            foreach (var kv in names) d.factions.Add((kv.Key, kv.Value.name, Live(kv.Key)));
            d.factions.Sort((x, y) =>
            {
                int c = y.live.CompareTo(x.live);
                if (c == 0) c = string.Compare(x.name, y.name, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : x.id.CompareTo(y.id);
            });
            return derived = d;
        }

        /// <summary>The rows of a mode under a filter; the same list (reference) comes back while mode, filter, collapse and
        /// source hold.</summary>
        public IReadOnlyList<LegendRow> Build(LegendMode mode, LegendFilter filter)
        {
            var key = (mode, filter, collapseVersion, version, detailVersion);
            if (lastRows != null && key.Equals(lastKey)) return lastRows;
            Derived d = Derive();
            detailUnique = detailId < 0 || CountWithId(source, detailId) == 1; // an open id shared by two records claims neither
            var rows = new List<LegendRow>();
            var picked = new List<LegendRecord>();
            for (int i = 0; i < source.Count; i++)
                if (Placed(mode, source[i]) && Passes(source[i], filter)) picked.Add(source[i]);
            HomesOnce(picked);
            switch (mode)
            {
                case LegendMode.Peoples: BuildPeoples(rows, picked, d); break;
                case LegendMode.Ages: BuildAges(rows, picked, d); break;
                default:
                    picked.Sort(Newer);
                    foreach (LegendRecord r in picked)
                    {
                        var row = LegendRow.Entry(r, EntryText(r, d), 0, r.factionA);
                        row.detail = DetailFor(r, d);
                        rows.Add(row);
                    }
                    break;
            }
            lastKey = key;
            return lastRows = rows;
        }

        /// <summary>The end of the colony's own home has two records, its end and its ruin: where both would show, the ruin's row tells it alone.</summary>
        private static void HomesOnce(List<LegendRecord> picked)
        {
            HashSet<int> told = null;
            foreach (LegendRecord r in picked)
                if (r.kind == LegendKind.Ruin && r.causeId >= 0 && LegendRecords.IsHome(r)) (told ??= new HashSet<int>()).Add(r.causeId);
            if (told != null) picked.RemoveAll(r => r.kind == LegendKind.Fall && told.Contains(r.id) && LegendRecords.IsHome(r));
        }

        private string EntryText(LegendRecord r, Derived d)
        {
            string text = TextOf(r);
            // Only a closed span says when the house's rule ended: the record's year is when it took the rule.
            if (r.kind == LegendKind.Dynasty && d.houseUntil.TryGetValue(r.id, out int until))
            {
                if (!d.suffixed.TryGetValue(r, out string full)) d.suffixed[r] = full = text + " " + "LW_Legends_House_Until".Translate(r.detail, until).Resolve();
                text = full;
            }
            if (detailUnique && detailId == r.id && DetailFor(r, d) is string detail) text = text + " " + detail;
            return text;
        }

        /// <summary>The expanded detail a record carries (null: none): a restored Rise's dated fall, matched by its cause id
        /// alone, or a new house's outgoing and incoming rulers; reads only.</summary>
        internal string DetailFor(LegendRecord r) => r == null ? null : DetailFor(r, Derive());

        private string DetailFor(LegendRecord r, Derived d)
        {
            if (r.kind == LegendKind.Rise && r.detail == "restored" && r.causeId >= 0 && r.factionB >= 0)
            {
                if (d.byId.TryGetValue(r.causeId, out LegendRecord fall) && fall != null && fall.kind == LegendKind.Fall
                    && fall.factionA == r.factionB && Older(fall, r) < 0)
                    return "LW_Followup_Fall".Translate(TextOf(fall).Named("TEXT"), (fall.day + 1).Named("DAY")).Resolve();
            }
            if (r.kind == LegendKind.Dynasty)
            {
                string outgoing = LegendRecords.SnapName(r.outgoingRuler), incoming = LegendRecords.SnapName(r.incomingRuler);
                if (outgoing == null && incoming == null) return null;
                string line = outgoing == null ? "" : "LW_Followup_Outgoing".Translate(outgoing.Named("NAME")).Resolve();
                if (incoming != null) line += (line.NullOrEmpty() ? "" : " ") + "LW_Followup_Incoming".Translate(incoming.Named("NAME")).Resolve();
                return line;
            }
            return null;
        }

        /// <summary>Whether a record's detail is shown expanded (one open id per view).</summary>
        public bool DetailOpen(int recordId) => detailId == recordId;

        // Set by Build: the open id stands on exactly one record. An id shared by two records claims neither.
        private bool detailUnique;

        private static int CountWithId(IReadOnlyList<LegendRecord> list, int id)
        {
            int n = 0;
            for (int i = 0; i < list.Count; i++)
                if (list[i].id == id) n++;
            return n;
        }

        // A restored Rise's evidence is its cause record alone: a cause id carried by two records leaves it ambiguous.
        private static bool CauseDuplicated(LegendRecord open, IReadOnlyList<LegendRecord> list)
        {
            if (open.kind != LegendKind.Rise || open.detail != "restored" || open.causeId < 0) return false;
            int seen = 0;
            for (int i = 0; i < list.Count; i++)
                if (list[i].id == open.causeId && ++seen > 1) return true;
            return false;
        }

        /// <summary>Expands or collapses a record's detail (row button); the open id clears on a world change or lost evidence.</summary>
        public void ToggleDetail(int recordId)
        {
            detailId = detailId == recordId ? -1 : recordId;
            detailVersion++;
        }

        private void BuildPeoples(List<LegendRow> rows, List<LegendRecord> picked, Derived d)
        {
            var groups = new Dictionary<int, List<LegendRecord>>();
            foreach (LegendRecord r in picked)
            {
                int id = Math.Max(-1, r.factionA);
                if (!groups.TryGetValue(id, out var list)) groups[id] = list = new List<LegendRecord>();
                list.Add(r);
            }
            var order = new List<int>(groups.Keys);
            order.Sort((x, y) =>
            {
                int fx = d.people.TryGetValue(x, out People px) ? px.first : int.MaxValue, fy = d.people.TryGetValue(y, out People py) ? py.first : int.MaxValue;
                int c = fx.CompareTo(fy);
                return c != 0 ? c : x.CompareTo(y);
            });
            foreach (int id in order)
            {
                List<LegendRecord> list = groups[id];
                list.Sort(Older);
                string headerKey = "p" + id;
                string label, linkName = null;
                if (id < 0) label = "LW_Legends_Peoples_Unattributed".Translate().Resolve();
                else
                {
                    People p = d.people[id];
                    string name = linkName = p.name.NullOrEmpty() ? "?" : p.name;
                    label = p.label ??= (p.fall >= 0 ? "LW_Legends_Peoples_HeaderFell".Translate(name, p.first, p.fall) : "LW_Legends_Peoples_Header".Translate(name, p.first)).Resolve();
                }
                bool folded = collapsed.Contains(headerKey);
                // The people's link sits on its header; its rows name the same people and carry none.
                rows.Add(LegendRow.Header(headerKey, label, list.Count, folded, id, linkName));
                if (folded) continue;
                foreach (LegendRecord r in list)
                {
                    var row = LegendRow.Entry(r, EntryText(r, d), 1, -1);
                    row.detail = DetailFor(r, d);
                    rows.Add(row);
                }
            }
        }

        private void BuildAges(List<LegendRow> rows, List<LegendRecord> picked, Derived d)
        {
            var eras = new List<LegendRecord>();
            var darks = new List<LegendRecord>();
            foreach (LegendRecord r in picked) (r.kind == LegendKind.Era ? eras : darks).Add(r);
            eras.Sort(Older);
            darks.Sort(Older);
            int next = 0;
            // A dark age before the first era shown, or none, stands on its own; the others sit beneath their starting era.
            void Dark(LegendRecord r, int indent)
            {
                if (!d.suffixed.TryGetValue(r, out string text)) d.suffixed[r] = text = DarkAgeText(r);
                rows.Add(LegendRow.Entry(r, text, indent, r.factionA));
            }
            while (next < darks.Count && (eras.Count == 0 || Older(darks[next], eras[0]) < 0)) Dark(darks[next++], 0);
            for (int e = 0; e < eras.Count; e++)
            {
                LegendRecord era = eras[e];
                string text = TextOf(era);
                if (d.eraNext.TryGetValue(era.id, out int until))
                {
                    if (!d.suffixed.TryGetValue(era, out string full)) d.suffixed[era] = full = text + " " + "LW_Legends_Ages_Until".Translate(until).Resolve();
                    text = full;
                }
                rows.Add(LegendRow.Entry(era, text, 0, -1));
                while (next < darks.Count && (e + 1 == eras.Count || Older(darks[next], eras[e + 1]) < 0)) Dark(darks[next++], 1);
            }
        }

        /// <summary>A dark age as a start and the length drawn for it: a plan made at the collapse, never an end.</summary>
        private static string DarkAgeText(LegendRecord r)
        {
            string d = r.detail ?? "";
            string years = d.StartsWith("years:") ? d.Substring(6) : "?";
            return "LW_Legends_Ages_DarkAge".Translate(r.nameA.NullOrEmpty() ? "?" : r.nameA, r.year, years).Resolve();
        }
    }

    /// <summary>A town the colony could name: held by someone other than the people who first held it, since a year.</summary>
    public readonly record struct NowHolding(string Town, string FirstHeld, int FirstHeldId, string Owner, int SinceYear, float Distance);

    /// <summary>A grievance a living faction holds against the colony (the Factions page's own gate applies): when it was first
    /// held and the latest reason.</summary>
    public readonly record struct NowGrudge(int FactionId, string Faction, float Amount, int SinceYear, string Reason);

    /// <summary>What the "now" panel reads from the game state; tests build it from fixtures.</summary>
    public sealed class NowInput
    {
        public string colony = "?";
        public int playerId = -1;
        public readonly List<NowHolding> holdings = new List<NowHolding>();
        public readonly List<NowGrudge> grudges = new List<NowGrudge>();
        public Func<int, bool> isLive = _ => false;
        /// <summary>Tiles from the colony to a record's site (below 0: not measurable).</summary>
        public Func<LegendRecord, float> siteDistance = _ => -1f;
    }

    /// <summary>"What this means for you now": at most six lines, each a recorded fact with its year, built from state and records;
    /// nothing about routes, eligibility, claims or outcomes, and it can show with no legend records.</summary>
    public static class LegendNow
    {
        public const int MaxLines = 6;
        /// <summary>The Factions page's own gate: a grievance below it is not shown there either.</summary>
        public const float GrudgeMin = 5f;

        public static List<string> Lines(IReadOnlyList<LegendRecord> records, NowInput input)
        {
            var lines = new List<string>();
            records ??= Array.Empty<LegendRecord>();

            LegendRecord war = null;
            foreach (LegendRecord r in records)
                if (r.kind == LegendKind.War && input.isLive(r.factionA) && input.isLive(r.factionB) && (war == null || Newer(r, war))) war = r;
            if (war != null)
                lines.Add("LW_Legends_Now_War".Translate(Name(war.nameA), Name(war.nameB), war.year, WarDetail(war)).Resolve());

            var holdings = new List<NowHolding>(input.holdings);
            holdings.Sort((a, b) =>
            {
                int c = (a.Distance < 0f ? float.MaxValue : a.Distance).CompareTo(b.Distance < 0f ? float.MaxValue : b.Distance);
                return c != 0 ? c : string.CompareOrdinal(a.Town, b.Town);
            });
            for (int i = 0; i < holdings.Count && i < 2; i++)
            {
                NowHolding h = holdings[i];
                LegendRecord fall = null;
                foreach (LegendRecord r in records)
                    if (r.kind == LegendKind.Fall && r.factionA == h.FirstHeldId && (fall == null || Newer(r, fall))) fall = r;
                lines.Add(fall == null
                    ? "LW_Legends_Now_Held".Translate(h.Town, h.FirstHeld, h.Owner, h.SinceYear).Resolve()
                    : "LW_Legends_Now_HeldFell".Translate(h.Town, h.FirstHeld, h.Owner, h.SinceYear, fall.year, FallCause(fall)).Resolve());
            }

            LegendRecord site = null;
            float best = float.MaxValue;
            foreach (LegendRecord r in records)
            {
                if (r.kind != LegendKind.Ruin || r.place.NullOrEmpty() || r.tile < 0) continue;
                float d = input.siteDistance(r);
                if (d < 0f || d > best || (d == best && site != null && !Newer(r, site))) continue;
                (site, best) = (r, d);
            }
            if (site != null)
                lines.Add((site.Silent ? "LW_Silent_Site" : LegendRecords.IsHome(site) && site.detail == nameof(LivingWorld.FallCause.Abandoned) ? "LW_Legends_Now_SiteLeft" : "LW_Legends_Now_Site").Translate(site.place, Name(site.nameB), site.year, CountLabel.Of("LW_FirstRun_Tiles", (int)Math.Round(best)), input.colony).Resolve());

            var grudges = new List<NowGrudge>();
            foreach (NowGrudge g in input.grudges)
                if (g.Amount >= GrudgeMin) grudges.Add(g);
            grudges.Sort((a, b) => b.Amount.CompareTo(a.Amount));
            for (int i = 0; i < grudges.Count && i < 2; i++)
            {
                NowGrudge g = grudges[i];
                string reason = g.Reason.NullOrEmpty() ? "?" : g.Reason;
                LegendRecord pair = null;
                foreach (LegendRecord r in records)
                    if (r.kind is LegendKind.War or LegendKind.Fall && input.playerId >= 0
                        && ((r.factionA == g.FactionId && r.factionB == input.playerId) || (r.factionB == g.FactionId && r.factionA == input.playerId))
                        && (pair == null || Newer(r, pair))) pair = r;
                lines.Add(pair == null
                    ? "LW_Legends_Now_Grudge".Translate(g.Faction, input.colony, g.SinceYear, reason).Resolve()
                    : "LW_Legends_Now_GrudgeSee".Translate(g.Faction, input.colony, g.SinceYear, reason, pair.year).Resolve());
            }
            if (lines.Count > MaxLines) lines.RemoveRange(MaxLines, lines.Count - MaxLines);
            return lines;
        }

        private static bool Newer(LegendRecord a, LegendRecord b) => a.year != b.year ? a.year > b.year : a.day != b.day ? a.day > b.day : a.id > b.id;

        private static string Name(string name) => name.NullOrEmpty() ? "?" : name;

        /// <summary>A war's detail, from the record's own <see cref="LegendRecords.RenderDetail"/>.</summary>
        public static string WarDetail(LegendRecord r) => LegendRecords.RenderDetail(r, Name(r.nameA), Name(r.nameB));

        /// <summary>A fall's cause, from the record's own <see cref="LegendRecords.RenderDetail"/>.</summary>
        public static string FallCause(LegendRecord fall) => LegendRecords.RenderDetail(fall, Name(fall.nameA), Name(fall.nameB));

        /// <summary>The panel's inputs from the live game: occupied towns, grievances the living factions hold against the colony,
        /// and a measure from the colony's map.</summary>
        public static NowInput Gather(LivingWorldComponent comp, IReadOnlyList<LegendRecord> records)
        {
            var input = new NowInput();
            Faction player = Faction.OfPlayer;
            input.colony = player?.Name ?? "?";
            input.playerId = player?.loadID ?? -1;
            input.isLive = id => FactionNews.IsLive(comp, comp.FactionById(id));
            Map homeMap = Find.AnyPlayerHomeMap;
            PlanetTile home = homeMap?.Tile ?? PlanetTile.Invalid;
            float Tiles(PlanetTile tile) => home.Valid && tile.Valid && home.Layer == tile.Layer ? Find.WorldGrid.ApproxDistanceInTiles(home, tile) : -1f;
            input.siteDistance = r => Tiles(new PlanetTile(r.tile));
            string NameOf(int id)
            {
                if (comp.FactionById(id) is Faction f) return f.Name;
                if (records != null)
                    foreach (LegendRecord r in records)
                        if (r.factionA == id && !r.nameA.NullOrEmpty()) return r.nameA;
                        else if (r.factionB == id && !r.nameB.NullOrEmpty()) return r.nameB;
                return "LW_Export_GoneFaction".Translate().Resolve();
            }
            foreach (CompSettlementLife life in ChroniclePage.LiveSettlements())
            {
                // -1 is "not occupied"; any other stamp, history's negative ones too, is a date.
                if (!life.Occupied || life.occupiedSinceTicks == -1 || life.Settlement.Faction == null) continue;
                int year = GenDate.Year(LegendsExport.SimToAbs(life.occupiedSinceTicks), 0f);
                input.holdings.Add(new NowHolding(life.Settlement.Label, NameOf(life.originalFactionId), life.originalFactionId, life.Settlement.Faction.Name, year, Tiles(life.Settlement.Tile)));
            }
            if (comp.factionStates != null && player != null)
                foreach (FactionState fs in comp.factionStates)
                {
                    if (fs?.faction == null || !input.isLive(fs.faction.loadID)) continue;
                    foreach (Grievance g in fs.grievances)
                        if (g.otherFactionId == player.loadID)
                            input.grudges.Add(new NowGrudge(fs.faction.loadID, fs.faction.Name, g.amount, GenDate.Year(LegendsExport.SimToAbs(g.sinceTicks), 0f), g.reason));
                }
            return input;
        }

        /// <summary>What the panel's lines depend on besides the records: how many grievances live factions hold against the colony
        /// and their sum (a change in either is not a chronicle revision).</summary>
        public static (int count, float sum) GrudgeStamp(LivingWorldComponent comp)
        {
            int count = 0;
            float sum = 0f;
            int player = Faction.OfPlayer?.loadID ?? -1;
            if (comp?.factionStates != null)
                foreach (FactionState fs in comp.factionStates)
                    if (fs?.grievances != null)
                        foreach (Grievance g in fs.grievances)
                            if (g.otherFactionId == player) (count, sum) = (count + 1, sum + g.amount);
            return (count, sum);
        }
    }
}
