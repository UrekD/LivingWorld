using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal enum ProfileSource : byte { Chronicle, Legend, War, Live }

/// <summary>One line of a faction's card: where it comes from and when (year/day are the absolute in-game year and day of the year, 0 for lines without a date).</summary>
internal sealed class ProfileLine
{
    internal int year, day;
    internal string text;
    internal ProfileSource source;

    public override string ToString() => text;
}

/// <summary>
/// What the world has on record of a faction (specs/faction-card.md): where it came from, who ruled it, who it fights, and what it holds now. Only recorded facts, each with its
/// date; "not recorded" otherwise. Read-only: no Rand, no ids, nothing in the component changes. Two layers: the derived one (chronicle and legends) is cached on the log and
/// the legend list; the live one (wars, grievances, towns) is read at every build, since a battle or a grudge moves no revision.
/// </summary>
internal sealed class FactionProfile
{
    internal ProfileLine Origin;
    internal readonly List<ProfileLine> Leaders = new();
    /// <summary>The foremost enemy over the wars on record (null: no war on record).</summary>
    internal string Enemy;
    /// <summary>The towns lost in the chronicle and ruined in the legends (null: none), a measure of its own.</summary>
    internal string Towns;
    /// <summary>The ruler, the towns and the strength, read now.</summary>
    internal readonly List<ProfileLine> Present = new();
    internal readonly List<ProfileLine> Wars = new();
    /// <summary>Legend rows no chronicle entry or war record covers (wars that ended, a fall).</summary>
    internal readonly List<ProfileLine> Legends = new();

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

    private static ProfileLine Line(string text, ProfileSource source, int year = 0, int day = 0) => new() { text = text, source = source, year = year, day = day };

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
        profile.AddNow(comp, faction);
        return profile;
    }

    /// <summary>Every line of the card as text, in the order it is shown (the dialog draws these; the tests compare them).</summary>
    internal List<string> Rendered()
    {
        var lines = new List<string> { Origin?.text };
        lines.AddRange(Leaders.Select(l => l.text));
        lines.Add(Enemy);
        lines.Add(Towns);
        lines.AddRange(Present.Select(l => l.text));
        lines.AddRange(Wars.Select(l => l.text));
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

    /// <summary>The war records the War legends are matched against, with the calendar year and window state each ends in (the clock moving can change either without a revision bump).</summary>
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

    private static Kind? KindOf(ChronicleEntry e, int fid)
    {
        if (e == null || string.IsNullOrWhiteSpace(e.text)) return null;
        switch (e.defName)
        {
            case "LW_SettlementCaptured" or "LW_SettlementReclaimed": return e.factionB == fid ? Kind.TownLost : null;
            case "LW_SettlementRazed": return e.factionB == fid ? Kind.Razed : null;
        }
        if (e.factionA != fid) return null;
        return e.defName switch
        {
            "LW_Rebellion" => Kind.Rebellion,
            "LW_NewPeopleArrive" => Kind.Arrival,
            "LW_FactionRestored" => Kind.Restored,
            "LW_LeaderChanged" => Kind.LeaderChanged,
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

    /// <summary>
    /// The chronicle entries and legend records that tell of the faction, ordered by time. A legend that the chronicle still tells of (same faction, kind and year and day, a ruin
    /// also the same town) collapses to the chronicle row, one entry covering one record; a War legend whose war record is still kept (same two peoples, same year it ended) is dropped.
    /// </summary>
    private static List<Src> Sources(LivingWorldComponent comp, Faction faction)
    {
        int fid = faction.loadID;
        var list = new List<Src>();
        if (comp.chronicle?.entries != null)
            foreach (ChronicleEntry e in comp.chronicle.entries)
                if (KindOf(e, fid) is Kind k)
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
            rows.Add((s, Line(s.legend != null ? s.text : Dated(s.entry), s.legend != null ? ProfileSource.Legend : ProfileSource.Chronicle, s.year, s.day)));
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

    /// <summary>The origins the chronicle and the legends tell of, in the order they win; a client's is read live (its record and its id are not in either).</summary>
    private static ProfileLine[] OriginsOf(LivingWorldComponent comp, List<Src> sources)
    {
        Src Of(Kind kind) => sources.Find(s => s.kind == kind && s.entry != null);
        string Unknown() => "LW_Profile_Unknown".Translate().Resolve();
        ProfileLine split = null, arrival = null, restored = null, rise = null;
        if (Of(Kind.Rebellion) is Src r)
            split = Line("LW_Profile_OriginSplit".Translate(comp.FactionById(r.entry.factionB)?.Name ?? Unknown(), r.entry.DateString, r.entry.text).Resolve(), ProfileSource.Chronicle, r.year, r.day);
        if (Of(Kind.Arrival) is Src a)
            arrival = Line("LW_Profile_OriginArrival".Translate(a.entry.DateString, a.entry.text).Resolve(), ProfileSource.Chronicle, a.year, a.day);
        if (Of(Kind.Restored) is Src o)
            restored = Line("LW_Profile_OriginRestored".Translate(comp.FactionById(o.entry.factionB)?.Name ?? Unknown(), o.entry.DateString, o.entry.text).Resolve(), ProfileSource.Chronicle, o.year, o.day);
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

    private static bool InWindow(War w) => w.Active || SimClock.Now - w.endTicks <= GenDate.TicksPerYear * 3;

    /// <summary>The retained join entry of the war (the exact pair and the declaration it shares), when the chronicle still tells of one.</summary>
    internal static ChronicleEntry FindJoinEntry(LivingWorldComponent comp, War w) =>
        w != null && w.chronicleId >= 0
            ? comp.chronicle?.entries?.Find(e => e != null && e.defName == "LW_JoinedWar" && e.causeId == w.chronicleId && w.Between(e.factionA, e.factionB))
            : null;

    /// <summary>The war was joined as an ally of another: the retained join entry names it, or — with the entry pruned —
    /// a main war of a distinct pair from the same start involving the aggressor precedes it. One predicate for the card
    /// and the tooltip; a reversed-pair rematch after peace shares neither a distinct pair nor a start, so it is never
    /// read as a join.</summary>
    internal static bool IsJoinWar(LivingWorldComponent comp, War w, ChronicleEntry join) =>
        w != null && w.chronicleId >= 0 && (join != null || PrecedingMainWar(comp, w) != null);

    internal static bool IsJoinWar(LivingWorldComponent comp, War w) => IsJoinWar(comp, w, FindJoinEntry(comp, w));

    /// <summary>The main war this one joined, with the join entry pruned: the same declaration, an earlier record, a
    /// distinct pair from the same start sharing one faction — the aggressor both wars name. A rematch shares its pair,
    /// another cause's war shares neither, so neither can pass for a join.</summary>
    private static War PrecedingMainWar(LivingWorldComponent comp, War w) =>
        comp.wars?.Find(o => o != null && o != w && o.chronicleId == w.chronicleId && o.id < w.id && o.startTicks == w.startTicks
            && !w.Between(o.factionA, o.factionB)
            && (o.factionA == w.factionA || o.factionA == w.factionB || o.factionB == w.factionA || o.factionB == w.factionB));

    /// <summary>The subject is the side an ally joined against (never the joiner): the retained join entry names the pair, and
    /// with the entry pruned the war record itself does — a join war is recorded as <c>StartWar(ally, aggressor)</c>, so the
    /// subject on side B is the one joined against. Nothing else is read: no entry and side A is the joiner's own card.</summary>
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
                // The attacked side's card reads a join the other way: an ally joined the war against it. The retained
                // entry says which side is which; with the entry pruned the war's own order does (a join is recorded as
                // StartWar(ally, aggressor), so the subject on side B is the one the ally joined against).
                parts.Add(JoinedAgainst(join, w, fid) ? "LW_Profile_War_JoinedAgainst".Translate().Resolve() : "LW_Profile_War_Joined".Translate().Resolve());
            Wars.Add(Line("LW_Profile_War".Translate(other, string.Join(" · ", parts)).Resolve(), ProfileSource.War));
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
        if (tally.Count == 0) Enemy = null;
        else
        {
            int best = tally.OrderByDescending(p => p.Value.towns).ThenByDescending(p => p.Value.battles).ThenByDescending(p => p.Value.wars).ThenBy(p => p.Key).First().Key;
            var (wars, battles, towns) = tally[best];
            string name = NameOf(best, null);
            Enemy = "LW_Profile_Enemy".Translate(name, CountLabel.Of("LW_Wars_Battles", battles), CountLabel.Of("LW_Profile_Count_Wars", wars),
                CountLabel.Of("LW_Profile_Count_Towns", towns)).Resolve();
            Grievance g = fs?.grievances.Find(x => x.otherFactionId == best);
            if (g != null && g.amount >= 5f && !g.reason.NullOrEmpty()) Enemy += " " + "LW_Profile_EnemyNow".Translate(name, g.reason).Resolve();
        }
        if (mine.Count == 0) Enemy = "LW_Profile_NoWars".Translate().Resolve();

        if (d.townsLost + d.townsRuined > 0)
            Towns = "LW_Profile_TownsLost".Translate(CountLabel.Of("LW_Profile_Count_Towns", d.townsLost), CountLabel.Of("LW_Profile_Count_Towns", d.townsRuined)).Resolve();
        // Legend rows nothing else tells of: a war whose record is gone, a fall.
        foreach (Src s in d.sources)
            if (s.kind is Kind.Fall or Kind.War) Legends.Add(Line(s.text, ProfileSource.Legend, s.year, s.day));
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
        Present.Add(Line("LW_Faction_Settlements".Translate(CountLabel.Of("LW_Count_Settlements", towns), CountLabel.Of("LW_Count_People", Mathf.RoundToInt(population))).Resolve(), ProfileSource.Live));
        Present.Add(Line("LW_Faction_Strength".Translate(Mathf.RoundToInt(garrison)).Resolve(), ProfileSource.Live));
        if (largest != null)
            Present.Add(Line("LW_Profile_Largest".Translate(largest.Settlement.Label, CountLabel.Of("LW_Count_People", Mathf.RoundToInt(largest.population))).Resolve(), ProfileSource.Live));
    }
}
