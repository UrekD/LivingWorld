using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal enum ProfileSource : byte { Chronicle, Legend, War, Live }

/// <summary>What a card line links to when drawn: a faction (its loadID: opens the Factions page on it), a settlement
/// (its world id: opens its story), a war (opens the Wars page) or a known person (opens the People page on
/// them). None: the line is plain text.</summary>
internal enum ProfileTargetKind : byte { None, Faction, Settlement, War, Person }

/// <summary>One line of a faction's card: where it comes from and when (year/day are the absolute in-game year and day
/// of the year, 0 for lines without a date), and what it links to (None: plain text).</summary>
internal sealed class ProfileLine
{
    internal int year, day;
    internal string text;
    internal ProfileSource source;
    internal ProfileTargetKind target;
    internal int targetId = -1;
    /// <summary>The named entity a target points at, as drawn (null: none); the card colours its span in the line.</summary>
    internal string targetName;
    /// <summary>The character span of <see cref="targetName"/> in <see cref="text"/> (0,0 when not locatable).</summary>
    internal int nameStart, nameEnd;
    internal List<ProfileLine> otherLinks;

    public override string ToString() => text;
}

/// <summary>What the world has on record of a faction: only recorded facts, each dated, "not recorded" otherwise; read-only
/// (no Rand, no ids), with a cached derived layer and a live layer read at every build since battles move no revision.</summary>
internal sealed class FactionProfile
{
    internal ProfileLine Origin;
    internal readonly List<ProfileLine> Leaders = new();
    /// <summary>The foremost enemy over the wars on record, as a line of its own (null: no war on record); the line's
    /// target is the enemy faction's loadID.</summary>
    internal ProfileLine Enemy;
    /// <summary>The towns lost in the chronicle and ruined in the legends (null: none), a measure of its own.</summary>
    internal string Towns;
    /// <summary>The ruler, the towns and the strength, read now.</summary>
    internal readonly List<ProfileLine> Present = new();
    internal readonly List<ProfileLine> Wars = new();
    /// <summary>Legend rows no chronicle entry or war record covers (wars that ended, a fall).</summary>
    internal readonly List<ProfileLine> Legends = new();
    /// <summary>The living known people of the faction (the ruler excluded), the most important first; empty when the
    /// faction has none on record.</summary>
    internal readonly List<ProfileLine> People = new();

    private enum Kind : byte { Rebellion, Arrival, Restored, Rise, LeaderChanged, NewHouse, Dynasty, RulerFell, RulerDied, TownLost, Razed, Fall, Ruin, War }

    private sealed class Src
    {
        internal Kind kind;
        internal ChronicleEntry entry;
        internal LegendRecord legend;
        internal int year, day, tick, id;
        internal string text;
    }

    private sealed class Derived
    {
        internal List<Src> sources;
        internal ProfileLine[] origins;
        internal List<ProfileLine> leaders;
        internal int townsLost, townsRuined;
    }

    private static readonly Dictionary<int, Derived> cache = new();
    private static readonly System.WeakReference<ChronicleLog> cachedLog = new(null);
    private static readonly System.WeakReference<LivingWorldComponent> cachedComp = new(null);
    private static int cachedRevision = -1, cachedLegends = -1, cachedLegendId = -1, cachedWars;
    private static object cachedLang;

    /// <summary>Tests: builds of the derived layer so far.</summary>
    internal static int DerivedBuilds;

    /// <summary>Tests: whole cards built so far (the derived layer is cached inside one, so this counts the reads).</summary>
    internal static int Builds;

    internal static string DateAt(long ticks) => GenDate.DateFullStringAt(ticks + ((long)SimClock.TicksAbs - SimClock.Now), Vector2.zero);

    private static ProfileLine Line(string text, ProfileSource source, int year = 0, int day = 0,
        ProfileTargetKind target = ProfileTargetKind.None, int targetId = -1) => new() { text = text, source = source, year = year, day = day, target = target, targetId = targetId };

    /// <summary>The other faction a legend record names, besides the card's own, as a link target; plain when it names none.</summary>
    private static (ProfileTargetKind kind, int id) LegendTarget(LegendRecord r, int subjectId)
    {
        int other = r == null ? -1 : r.factionA >= 0 && r.factionA != subjectId ? r.factionA : r.factionB != subjectId ? r.factionB : -1;
        return other >= 0 ? (ProfileTargetKind.Faction, other) : (ProfileTargetKind.None, -1);
    }

    /// <summary>Records the drawn name of a target and its span in the line text (the whole line when the name is not
    /// locatable, so a link is never colourless).</summary>
    private static void Name(ProfileLine line, string name)
    {
        line.targetName = name;
        int at = line.text != null && name != null ? line.text.IndexOf(name, StringComparison.Ordinal) : -1;
        if (at < 0) { line.nameStart = 0; line.nameEnd = line.text?.Length ?? 0; }
        else { line.nameStart = at; line.nameEnd = at + name.Length; }
    }

    /// <summary>The wars the Wars page lists (active plus the fifteen most recent ended), cached across builds: a fold
    /// of every war's id, state and end date rebuilds it only when those change.</summary>
    private static readonly System.WeakReference<LivingWorldComponent> listedComp = new(null);
    private static HashSet<int> listedIds;
    private static long listedSig;

    private static HashSet<int> Listed(LivingWorldComponent comp)
    {
        long sig = 7;
        foreach (War w in comp.wars)
        {
            sig = unchecked(sig * 31 + (w == null ? 0 : w.id));
            sig = unchecked(sig * 31 + (w != null && w.Active ? 1 : 0));
            sig = unchecked(sig * 31 + (w == null ? 0 : w.endTicks));
        }
        if (listedComp.TryGetTarget(out var owner) && ReferenceEquals(owner, comp) && listedIds != null && listedSig == sig) return listedIds;
        var ids = new HashSet<int>();
        foreach (War w in comp.wars)
            if (w != null && w.Active) ids.Add(w.id);
        foreach (War w in comp.wars.Where(w => w != null && w.ended).OrderByDescending(w => w.endTicks).Take(15))
            ids.Add(w.id);
        listedComp.SetTarget(comp);
        (listedIds, listedSig) = (ids, sig);
        return listedIds;
    }

    internal static FactionProfile Build(LivingWorldComponent comp, Faction faction)
    {
        var profile = new FactionProfile();
        if (comp == null || faction == null) return profile;
        Builds++;
        Derived d = DerivedFor(comp, faction);
        // First match by positive evidence: a break-away, an arrival, a client, a restoration, a Rise legend; else nothing is recorded.
        profile.Origin = d.origins[0] ?? d.origins[1] ?? ClientOrigin(comp, faction) ?? d.origins[2] ?? d.origins[3] ?? Line("LW_Profile_OriginNone".Translate().Resolve(), ProfileSource.Live);
        profile.Leaders.AddRange(d.leaders);
        profile.AddWars(comp, faction, d);
        profile.AddPeople(comp, faction);
        profile.AddNow(comp, faction);
        return profile;
    }

    /// <summary>The living named people of the faction (not the ruler again), the ones the colony has met first, then
    /// renown; every line reads records only.</summary>
    private void AddPeople(LivingWorldComponent comp, Faction faction)
    {
        int fid = faction.loadID;
        Pawn ruler = faction.leader;
        var mine = new List<Figure>();
        foreach (Figure f in comp.figures)
            if (f != null && f.factionId == fid && f.Alive && f.pawn != ruler)
                mine.Add(f);
        if (mine.Count == 0) return;
        // Those who came to the colony first, then the renowned, then the rest: within a group, most visited and
        // recorded first.
        mine.SortBy(f => f.lastColonyVisitAbs > 0 ? 0 : f.Renowned ? 1 : 2, f => -f.visits, f => f.id);
        foreach (Figure f in mine.Take(6))
        {
            string role = f.RoleLabel.CapitalizeFirst();
            string visit = f.lastColonyVisitAbs > 0 && f.lastColonyVisitAbs <= SimClock.TicksAbs
                ? ", " + "LW_Profile_Known_Visit".Translate(GenDate.DateFullStringAt(f.lastColonyVisitAbs, Vector2.zero)).Resolve()
                : "";
            var line = Line("LW_Profile_Known".Translate(f.name, role, visit).Resolve(), ProfileSource.Live,
                target: ProfileTargetKind.Person, targetId: f.id);
            Name(line, f.name);
            People.Add(line);
        }
        if (mine.Count > 6) People.Add(Plain("LW_Profile_Known_More".Translate(mine.Count - 6).Resolve()));
    }

    /// <summary>Every line of the card as text, in the order it is shown (the dialog draws these; the tests compare them).</summary>
    internal List<string> Rendered()
    {
        var lines = new List<string> { Origin?.text };
        lines.AddRange(Leaders.Select(l => l.text));
        lines.Add(Enemy?.text);
        lines.Add(Towns);
        lines.AddRange(Present.Select(l => l.text));
        lines.AddRange(Wars.Select(l => l.text));
        lines.AddRange(People.Select(l => l.text));
        lines.AddRange(Legends.Select(l => l.text));
        return lines.Where(l => l != null).ToList();
    }

    // ---- derived layer ----

    private static Derived DerivedFor(LivingWorldComponent comp, Faction faction)
    {
        ChronicleLog log = comp.chronicle;
        bool same = cachedLog.TryGetTarget(out ChronicleLog l) && l == log && cachedComp.TryGetTarget(out LivingWorldComponent c) && c == comp
            && cachedRevision == (log?.Revision ?? -1) && cachedLegends == LegendSignature(comp) && cachedLegendId == comp.nextLegendId
            && cachedWars == WarSignature(comp) && cachedLang == LanguageDatabase.activeLanguage;
        if (!same)
        {
            cache.Clear();
            cachedLog.SetTarget(log);
            cachedComp.SetTarget(comp);
            cachedRevision = log?.Revision ?? -1;
            cachedLegends = LegendSignature(comp);
            cachedLegendId = comp.nextLegendId;
            cachedWars = WarSignature(comp);
            cachedLang = LanguageDatabase.activeLanguage;
        }
        if (cache.TryGetValue(faction.loadID, out Derived hit)) return hit;
        DerivedBuilds++;
        return cache[faction.loadID] = BuildDerived(comp, faction);
    }

    /// <summary>The war records the War legends are matched against, with the calendar year and window state each ends in
    /// (the clock moving can change either without a revision bump).</summary>
    private static int WarSignature(LivingWorldComponent comp)
    {
        var h = new HashCode();
        long offset = (long)SimClock.TicksAbs - SimClock.Now;
        foreach (War w in comp.wars)
            if (w is { ended: true })
                h.Add((w.id, w.endTicks, w.factionA, w.factionB, GenDate.Year((int)(w.endTicks + offset), 0f), SimClock.Now - w.endTicks <= GenDate.TicksPerYear * 3));
        return h.ToHashCode();
    }

    /// <summary>A hash of the legend records themselves: an equal-count replacement is a change too.</summary>
    private static int LegendSignature(LivingWorldComponent comp)
    {
        var h = new HashCode();
        foreach (LegendRecord r in comp.legends)
        {
            if (r == null) { h.Add(0); continue; }
            h.Add((r.id, (int)r.kind, r.factionA, r.factionB, r.year, r.day));
        }
        return h.ToHashCode();
    }

    private static Kind? KindOf(LivingWorldComponent comp, ChronicleEntry e, int fid)
    {
        if (e == null || string.IsNullOrWhiteSpace(e.text)) return null;
        switch (e.defName)
        {
            case "LW_SettlementCaptured" or "LW_SettlementReclaimed": return e.factionB == fid ? Kind.TownLost : null;
            // A free town that submits to the colony once more is no new loss.
            case "LW_PlayerTookTown": return e.factionB == fid && !comp.tributaries.Exists(r => r is { resubmit: true } && r.chronicleId == e.id) ? Kind.TownLost : null;
            case "LW_SettlementRazed": return e.factionB == fid ? Kind.Razed : null;
        }
        if (e.factionA != fid) return null;
        return e.defName switch
        {
            "LW_Rebellion" => Kind.Rebellion,
            "LW_NewPeopleArrive" => Kind.Arrival,
            "LW_FactionRestored" => Kind.Restored,
            "LW_LeaderChanged" or "LW_GuestHeirRules" => Kind.LeaderChanged,
            "LW_NewHouse" => Kind.NewHouse,
            "LW_RulerFell" => Kind.RulerFell,
            "LW_RulerDied" => Kind.RulerDied,
            _ => null,
        };
    }

    private static bool Covers(Kind legend, Kind chronicle) => legend switch
    {
        Kind.Rise => chronicle is Kind.Rebellion or Kind.Arrival or Kind.Restored,
        Kind.Dynasty => chronicle == Kind.NewHouse,
        Kind.Ruin => chronicle == Kind.Razed,
        _ => false,
    };

    /// <summary>The chronicle entries and legend records that tell of the faction, ordered by time; a legend the chronicle still tells of
    /// (same faction, kind, year, day, a ruin also the town) collapses to its row; a kept War legend is dropped.</summary>
    private static List<Src> Sources(LivingWorldComponent comp, Faction faction)
    {
        int fid = faction.loadID;
        var list = new List<Src>();
        if (comp.chronicle?.entries != null)
            foreach (ChronicleEntry e in comp.chronicle.entries)
                if (KindOf(comp, e, fid) is Kind k)
                    list.Add(new Src { kind = k, entry = e, year = GenDate.Year(e.ticksAbs, 0f), day = GenDate.DayOfYear(e.ticksAbs, 0f), tick = e.ticksAbs, id = e.id });
        var covered = new HashSet<Src>();
        long offset = (long)SimClock.TicksAbs - SimClock.Now;
        // Only the wars the card displays can hide a legend, one war covers at most one legend, and a day two
        // displayed wars end on is ambiguous: the legend stays.
        var keptWars = new List<War>();
        foreach (War w in comp.wars)
            if (w is { ended: true } && InWindow(w)) keptWars.Add(w);
        var coveredWars = new HashSet<int>();
        var chronicleRows = list.ToList();
        foreach (LegendRecord r in comp.legends)
        {
            if (r == null) continue;
            Kind? kind = r.kind switch
            {
                LegendKind.Rise => Kind.Rise,
                LegendKind.Dynasty => Kind.Dynasty,
                LegendKind.Fall => Kind.Fall,
                LegendKind.Ruin => Kind.Ruin,
                LegendKind.War => Kind.War,
                _ => null,
            };
            bool mine = r.kind == LegendKind.War ? r.factionA == fid || r.factionB == fid : r.factionA == fid;
            if (kind == null || !mine) continue;
            if (kind == Kind.War)
            {
                // A War legend is stamped on the tick its war ended, so the day it names is exact: a same-year war of
                // another day is another war, and the legend of the pruned one stays.
                var matches = keptWars.FindAll(w => !coveredWars.Contains(w.id) && w.Between(r.factionA, r.factionB)
                    && GenDate.Year((int)(w.endTicks + offset), 0f) == r.year && GenDate.DayOfYear((int)(w.endTicks + offset), 0f) == r.day);
                if (matches.Count == 1) { coveredWars.Add(matches[0].id); continue; }
            }
            Src twin = chronicleRows.Find(s => !covered.Contains(s) && Covers(kind.Value, s.kind) && s.year == r.year && s.day == r.day
                && (kind != Kind.Ruin || r.place.NullOrEmpty() || s.entry.placeName.NullOrEmpty() || s.entry.placeName == r.place));
            if (twin != null)
            {
                covered.Add(twin);
                continue;
            }
            list.Add(new Src { kind = kind.Value, legend = r, year = r.year, day = r.day, tick = int.MaxValue, id = r.id, text = LegendRecords.Render(r) });
        }
        list.Sort((x, y) =>
        {
            int c = x.year.CompareTo(y.year);
            if (c == 0) c = x.day.CompareTo(y.day);
            if (c == 0) c = x.tick.CompareTo(y.tick);
            return c != 0 ? c : x.id.CompareTo(y.id);
        });
        return list;
    }

    private static string Dated(ChronicleEntry e) => "LW_Profile_Dated".Translate(e.DateString, e.text).Resolve();

    private static Derived BuildDerived(LivingWorldComponent comp, Faction faction)
    {
        List<Src> sources = Sources(comp, faction);
        var d = new Derived { sources = sources, leaders = new List<ProfileLine>() };
        d.origins = OriginsOf(comp, sources);
        d.leaders.Add(Line("LW_Profile_FoundingRuler".Translate().Resolve(), ProfileSource.Live));
        var used = new HashSet<Src>();
        var rows = new List<(Src src, ProfileLine line)>();
        // Evidence must precede its succession in (tick, id) order, with no other succession crossed, and be unique:
        // a same-tick death of a later id follows the succession it would otherwise explain, two matches are ambiguous.
        bool Before(Src a, Src b) => a.entry != null && b.entry != null
            && (a.entry.ticksAbs < b.entry.ticksAbs || (a.entry.ticksAbs == b.entry.ticksAbs && a.entry.id < b.entry.id));
        foreach (Src s in sources.Where(s => s.kind == Kind.LeaderChanged))
        {
            var hows = new List<string>();
            var houses = sources.Where(h => !used.Contains(h) && h.kind is Kind.NewHouse or Kind.Dynasty && h.year == s.year && h.day == s.day
                && (h.entry == null || (Before(h, s) && !sources.Any(m => m.kind == Kind.LeaderChanged && m != s && Before(h, m) && Before(m, s))))).ToList();
            if (houses.Count == 1)
            {
                used.Add(houses[0]);
                hows.Add("LW_Profile_HowNewHouse".Translate().Resolve());
            }
            var falls = sources.Where(r => !used.Contains(r) && r.kind is Kind.RulerFell or Kind.RulerDied
                && s.tick - r.tick >= 0 && s.tick - r.tick <= GenDate.TicksPerDay && Before(r, s)
                && !sources.Any(m => m.kind == Kind.LeaderChanged && m != s && Before(r, m) && Before(m, s))).ToList();
            Src fell = falls.Count == 1 ? falls[0] : null;
            if (fell != null)
            {
                used.Add(fell);
                hows.Add(fell.kind == Kind.RulerFell
                    ? (fell.entry.placeName.NullOrEmpty() ? "LW_Profile_HowFellUnknown".Translate().Resolve() : "LW_Profile_HowFell".Translate(fell.entry.placeName).Resolve())
                    : "LW_Profile_HowDied".Translate().Resolve());
            }
            string text = Dated(s.entry) + (hows.Count == 0 ? "" : "LW_Profile_Hows".Translate(string.Join(", ", hows)).Resolve());
            rows.Add((s, Line(text, ProfileSource.Chronicle, s.year, s.day)));
        }
        // A house change whose succession entry the pruning took is still a recorded fact.
        foreach (Src s in sources.Where(s => s.kind is Kind.NewHouse or Kind.Dynasty && !used.Contains(s)))
        {
            var t = LegendTarget(s.legend, faction.loadID);
            var line = Line(s.legend != null ? s.text : Dated(s.entry), s.legend != null ? ProfileSource.Legend : ProfileSource.Chronicle, s.year, s.day, target: t.kind, targetId: t.id);
            if (line.target != ProfileTargetKind.None) Name(line, comp.FactionById(t.id)?.Name ?? "LW_Profile_Unknown".Translate().Resolve());
            rows.Add((s, line));
        }
        // The sources are in time order and the sort is stable.
        d.leaders.AddRange(rows.OrderBy(r => r.src.year).ThenBy(r => r.src.day).ThenBy(r => r.src.tick).ThenBy(r => r.src.id).Select(r => r.line));
        foreach (Src s in sources)
        {
            if (s.kind == Kind.Ruin) d.townsRuined++;
            if (s.kind is not (Kind.TownLost or Kind.Razed)) continue;
            d.townsLost++;
        }
        return d;
    }

    /// <summary>The origins the chronicle and the legends tell of, in the order they win; a client's is read live (its record
    /// and its id are not in either).</summary>
    private static ProfileLine[] OriginsOf(LivingWorldComponent comp, List<Src> sources)
    {
        Src Of(Kind kind) => sources.Find(s => s.kind == kind && s.entry != null);
        string Unknown() => "LW_Profile_Unknown".Translate().Resolve();
        (ProfileTargetKind kind, int id) Other(int fid) => fid >= 0 ? (ProfileTargetKind.Faction, fid) : (ProfileTargetKind.None, -1);
        ProfileLine split = null, arrival = null, restored = null, rise = null;
        if (Of(Kind.Rebellion) is Src r)
        {
            var t = Other(r.entry.factionB);
            string otherName = comp.FactionById(r.entry.factionB)?.Name ?? Unknown();
            split = Line("LW_Profile_OriginSplit".Translate(otherName, r.entry.DateString, r.entry.text).Resolve(), ProfileSource.Chronicle, r.year, r.day, target: t.kind, targetId: t.id);
            if (split.target != ProfileTargetKind.None) Name(split, otherName);
        }
        if (Of(Kind.Arrival) is Src a)
            arrival = Line("LW_Profile_OriginArrival".Translate(a.entry.DateString, a.entry.text).Resolve(), ProfileSource.Chronicle, a.year, a.day);
        if (Of(Kind.Restored) is Src o)
        {
            var t = Other(o.entry.factionB);
            string otherName = comp.FactionById(o.entry.factionB)?.Name ?? Unknown();
            restored = Line("LW_Profile_OriginRestored".Translate(otherName, o.entry.DateString, o.entry.text).Resolve(), ProfileSource.Chronicle, o.year, o.day, target: t.kind, targetId: t.id);
            if (restored.target != ProfileTargetKind.None) Name(restored, otherName);
        }
        if (sources.Find(s => s.kind == Kind.Rise) is Src l) rise = Line(l.text, ProfileSource.Legend, l.year, l.day);
        return new[] { split, arrival, restored, rise };
    }

    private static ProfileLine ClientOrigin(LivingWorldComponent comp, Faction faction)
    {
        TributaryRecord client = comp.tributaries.Find(r => r != null && !r.resubmit && r.clientFactionId == faction.loadID);
        if (client == null && !comp.clientFactionIds.Contains(faction.loadID)) return null;
        string master = Faction.OfPlayer?.Name ?? "LW_Profile_Unknown".Translate().Resolve();
        // Ticks before the landing are history's; a client is made in game time, so only a recorded tick is dated.
        // A resubmission is not a founding: only an original creation record carries the date.
        string text = client != null && client.heldSinceTicks >= 0
            ? "LW_Profile_OriginClientOn".Translate(master, DateAt(client.heldSinceTicks)).Resolve()
            : "LW_Profile_OriginClient".Translate(master).Resolve();
        return Line(text, ProfileSource.Live);
    }

    // ---- live layer ----

    /// <summary>One card line of plain text (no link).</summary>
    private static ProfileLine Plain(string text) => new() { text = text, source = ProfileSource.Live };

    private static bool InWindow(War w) => w.Active || SimClock.Now - w.endTicks <= GenDate.TicksPerYear * 3;

    /// <summary>The war's retained join entry (the exact pair and the declaration it shares), when the chronicle tells of one.</summary>
    internal static ChronicleEntry FindJoinEntry(LivingWorldComponent comp, War w) =>
        w != null && w.chronicleId >= 0
            ? comp.chronicle?.entries?.Find(e => e != null && e.defName == "LW_JoinedWar" && e.causeId == w.chronicleId && w.Between(e.factionA, e.factionB))
            : null;

    /// <summary>The war was joined as an ally of another: the retained join entry names the main war, or with it pruned a
    /// distinct-pair main war from the same start precedes it; a reversed-pair rematch shares neither and is no join.</summary>
    internal static bool IsJoinWar(LivingWorldComponent comp, War w, ChronicleEntry join) =>
        w != null && w.chronicleId >= 0 && (join != null || PrecedingMainWar(comp, w) != null);

    internal static bool IsJoinWar(LivingWorldComponent comp, War w) => IsJoinWar(comp, w, FindJoinEntry(comp, w));

    /// <summary>The main war this one joined, with the join entry pruned: the same declaration, an earlier record, a distinct
    /// pair from the same start sharing one faction; a rematch shares its pair and another cause's war shares neither.</summary>
    private static War PrecedingMainWar(LivingWorldComponent comp, War w) =>
        comp.wars?.Find(o => o != null && o != w && o.chronicleId == w.chronicleId && o.id < w.id && o.startTicks == w.startTicks
            && !w.Between(o.factionA, o.factionB)
            && (o.factionA == w.factionA || o.factionA == w.factionB || o.factionB == w.factionA || o.factionB == w.factionB));

    /// <summary>The subject is the side an ally joined against (never the joiner): the join entry names the pair, and with it
    /// pruned the war record does (a join is StartWar(ally, aggressor), so side B is the one joined against).</summary>
    internal static bool JoinedAgainst(ChronicleEntry join, War w, int fid) =>
        join != null ? join.factionA != fid && join.factionB == fid : w != null && w.factionB == fid;

    /// <summary>The retained join entry of a war out of the index <see cref="JoinIndex"/> builds in one pass over the log.</summary>
    private static ChronicleEntry JoinOf(War w, Dictionary<int, List<ChronicleEntry>> joins) =>
        w != null && w.chronicleId >= 0 && joins.TryGetValue(w.chronicleId, out var list)
            ? list.Find(e => w.Between(e.factionA, e.factionB))
            : null;

    /// <summary>The join entries of the log grouped by the declaration they share, so one pass over the log serves every
    /// displayed war instead of one scan per war.</summary>
    private static Dictionary<int, List<ChronicleEntry>> JoinIndex(LivingWorldComponent comp)
    {
        var joins = new Dictionary<int, List<ChronicleEntry>>();
        if (comp.chronicle?.entries == null) return joins;
        foreach (ChronicleEntry e in comp.chronicle.entries)
            if (e != null && e.defName == "LW_JoinedWar" && e.causeId >= 0)
            {
                if (!joins.TryGetValue(e.causeId, out var list)) joins[e.causeId] = list = new List<ChronicleEntry>();
                list.Add(e);
            }
        return joins;
    }

    private void AddWars(LivingWorldComponent comp, Faction faction, Derived d)
    {
        int fid = faction.loadID;
        FactionState fs = comp.ExistingStateFor(faction);
        var mine = comp.wars.Where(w => w != null && w.Involves(fid) && InWindow(w)).OrderBy(w => w.Active ? 0 : 1).ThenByDescending(w => w.Active ? w.startTicks : w.endTicks).ThenBy(w => w.id).ToList();
        string NameOf(int id, string snapshot) => comp.FactionById(id)?.Name ?? snapshot ?? "LW_Profile_Unknown".Translate().Resolve();
        var joins = JoinIndex(comp);
        HashSet<int> listedWars = Listed(comp);
        var titles = WarTitles.Shown(comp); // earned war names: the same pass the Wars page leads its rows with
        foreach (War w in mine)
        {
            string other = w.factionA == fid ? NameOf(w.factionB, w.nameB) : NameOf(w.factionA, w.nameA);
            var parts = new List<string> { Page_Wars.CauseText(w) };
            string from = w.ancient ? "LW_Profile_War_Before".Translate().Resolve() : DateAt(w.startTicks);
            parts.Add(w.Active ? "LW_Profile_War_Since".Translate(from).Resolve() : "LW_Profile_War_Span".Translate(from, DateAt(w.endTicks)).Resolve());
            parts.Add(CountLabel.Of("LW_Wars_Battles", w.battles));
            if (w.Active)
            {
                float score = w.ScoreFor(fid);
                parts.Add(score == 0f ? "LW_Profile_War_Even".Translate().Resolve() : "LW_Profile_War_Favours".Translate(score > 0f ? faction.Name : other).Resolve());
            }
            ChronicleEntry join = JoinOf(w, joins);
            if (IsJoinWar(comp, w, join))
                // The attacked side's card reads a join the other way: an ally joined the war against it; the retained entry
                // says which side is which, and with it pruned the war's own order does (a join is StartWar(ally, aggressor)).
                parts.Add(JoinedAgainst(join, w, fid) ? "LW_Profile_War_JoinedAgainst".Translate().Resolve() : "LW_Profile_War_Joined".Translate().Resolve());
            // The link opens the Wars page on this war; a war the page no longer lists stays plain text.
            string text = "LW_Profile_War".Translate(other, string.Join(" · ", parts)).Resolve();
            if (titles.TryGetValue(w, out string title)) text = title + " · " + text;
            var warLine = Line(text, ProfileSource.War,
                target: listedWars.Contains(w.id) ? ProfileTargetKind.War : ProfileTargetKind.None, targetId: w.id);
            Name(warLine, other);
            Wars.Add(warLine);
        }

        // Per opponent: wars and battles over the records in the window, towns lost by the chronicle entries of exactly
        // these wars' declarations against exactly these opponents (a shared declaration never lends its pair).
        var listed = new HashSet<(int, int)>(mine.Where(w => w.chronicleId >= 0).Select(w => (w.chronicleId, w.Other(fid))));
        var tally = new Dictionary<int, (int wars, int battles, int towns)>();
        foreach (War w in mine)
        {
            var t = tally.GetValueOrDefault(w.Other(fid));
            tally[w.Other(fid)] = (t.wars + 1, t.battles + w.battles, t.towns);
        }
        if (listed.Count > 0 && comp.chronicle?.entries != null)
            foreach (ChronicleEntry e in comp.chronicle.entries)
            {
                if (e == null || e.factionB != fid || e.factionA < 0 || e.causeId < 0 || !listed.Contains((e.causeId, e.factionA)) || string.IsNullOrWhiteSpace(e.text)
                    || e.defName is not ("LW_SettlementCaptured" or "LW_SettlementReclaimed" or "LW_SettlementRazed")) continue;
                var t = tally.GetValueOrDefault(e.factionA);
                tally[e.factionA] = (t.wars, t.battles, t.towns + 1);
            }
        if (tally.Count > 0)
        {
            int best = tally.OrderByDescending(p => p.Value.towns).ThenByDescending(p => p.Value.battles).ThenByDescending(p => p.Value.wars).ThenBy(p => p.Key).First().Key;
            var (wars, battles, towns) = tally[best];
            string name = NameOf(best, null);
            string text = "LW_Profile_Enemy".Translate(name, CountLabel.Of("LW_Wars_Battles", battles), CountLabel.Of("LW_Profile_Count_Wars", wars),
                CountLabel.Of("LW_Profile_Count_Towns", towns)).Resolve();
            Grievance g = fs?.grievances.Find(x => x.otherFactionId == best);
            if (g != null && g.amount >= 5f && !g.reason.NullOrEmpty()) text += " " + "LW_Profile_EnemyNow".Translate(name, g.reason).Resolve();
            // The line carries the enemy faction as its link target: the card's enemies section draws it as a link.
            Enemy = Line(text, ProfileSource.War, target: ProfileTargetKind.Faction, targetId: best);
            Name(Enemy, name);
        }
        if (mine.Count == 0) Enemy = Line("LW_Profile_NoWars".Translate().Resolve(), ProfileSource.Live);

        if (d.townsLost + d.townsRuined > 0)
            Towns = "LW_Profile_TownsLost".Translate(CountLabel.Of("LW_Profile_Count_Towns", d.townsLost), CountLabel.Of("LW_Profile_Count_Towns", d.townsRuined)).Resolve();
        // Legend rows nothing else tells of: a war whose record is gone, a fall.
        foreach (Src s in d.sources)
            if (s.kind is Kind.Fall or Kind.War)
            {
                var t = LegendTarget(s.legend, fid);
                var line = Line(s.text, ProfileSource.Legend, s.year, s.day, target: t.kind, targetId: t.id);
                if (line.target != ProfileTargetKind.None) Name(line, comp.FactionById(line.targetId)?.Name ?? "LW_Profile_Unknown".Translate().Resolve());
                Legends.Add(line);
            }
    }

    private void AddNow(LivingWorldComponent comp, Faction faction)
    {
        FactionState fs = comp.ExistingStateFor(faction);
        if (fs != null && Page_Factions.CurrentRulerLine(comp, fs) is string ruler) Present.Add(Line(ruler, ProfileSource.Live));
        int towns = 0;
        float population = 0f, garrison = 0f;
        CompSettlementLife largest = null;
        foreach (CompSettlementLife town in ChroniclePage.LiveSettlements())
        {
            if (town.Settlement.Faction != faction) continue;
            towns++;
            population += town.population;
            garrison += town.garrison;
            if (largest == null || town.population > largest.population) largest = town;
        }
        var (holdings, strength) = ChroniclePage.HoldingLines(faction, towns, population, garrison);
        Present.Add(Line(holdings, ProfileSource.Live));
        Present.Add(Line(strength, ProfileSource.Live));
        if (largest != null)
        {
            // The link opens the town's story.
            var line = Line("LW_Profile_Largest".Translate(largest.Settlement.Label, CountLabel.Of("LW_Count_People", Mathf.RoundToInt(largest.population))).Resolve(),
                ProfileSource.Live, target: ProfileTargetKind.Settlement, targetId: largest.Settlement.ID);
            Name(line, largest.Settlement.Label);
            Present.Add(line);
        }
    }
}
