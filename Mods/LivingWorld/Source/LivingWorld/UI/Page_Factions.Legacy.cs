using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld;

/// <summary>
/// The breakaway legacy on the Factions card (specs/v04-plan.md §5): a split child's retained disposition paired with the earliest recorded new town.
/// A retained example only — never a live split or a full lineage; the lookup stops 360 world-days after the child's birth even with zero matches.
/// One lookup per page: the world, the log (reference and Revision) and the legend list (reference, count, nextLegendId) key the cache; any move rebuilds
/// every assigned child together, never per row. Live membership is revalidated on display, so the cache holds one result per assigned child.
/// </summary>
public partial class Page_Factions
{
    private const int LegacyDaysPerYear = GenDate.TicksPerYear / GenDate.TicksPerDay;

    // The cache keys: a new world, a new log, a moved Revision, a swapped legend list, an added record or a culled one all rebuild.
    private World legacyWorld;
    private ChronicleLog legacyLog;
    private int legacyRevision = -1;
    private List<LegendRecord> legacyLegends;
    private int legacyLegendCount = -1, legacyNextLegendId = -1;
    private readonly Dictionary<int, string> legacyLines = new();

    /// <summary>The earliest recorded settlement line for a split child (null when no retained completion carries a place).</summary>
    internal string LegacyLine(LivingWorldComponent comp, FactionState fs)
    {
        if (Tuning.Inert || comp?.chronicle == null || fs?.faction == null) return null;
        ChronicleLog log = comp.chronicle;
        List<LegendRecord> legends = comp.legends;
        World world = Find.World;
        if (legacyWorld != world || legacyLog != log || legacyRevision != log.Revision
            || legacyLegends != legends || legacyLegendCount != legends.Count || legacyNextLegendId != comp.nextLegendId)
        {
            legacyWorld = world;
            legacyLog = log;
            legacyRevision = log.Revision;
            legacyLegends = legends;
            legacyLegendCount = legends.Count;
            legacyNextLegendId = comp.nextLegendId;
            legacyLines.Clear();
            LegacyBuild(comp);
        }
        // The display gate is SplitDispositionLine's: a child gone, fallen or off-world keeps its result but shows nothing.
        if (fs.splitDisposition == SplitDisposition.None || !FactionState.IsSimulated(fs.faction)
            || !FactionNews.IsLive(comp, fs.faction)) return null;
        return legacyLines.GetValueOrDefault(fs.faction.loadID);
    }

    /// <summary>
    /// Builds every assigned child's example together: one pass over the log for the birth clocks (earliest retained LW_Rebellion/LW_FactionRestored by
    /// (ticksAbs, id)), one over the legend list for the Rise boundaries of children the log never saw, one more for the retained completions. A chronicle
    /// id never meets a legend id; the two logs only ever set each child's own clock.
    /// </summary>
    private void LegacyBuild(LivingWorldComponent comp)
    {
        var birth = new Dictionary<int, (int tick, int id)>();
        var birthPlace = new Dictionary<int, string>();
        foreach (ChronicleEntry e in comp.chronicle.entries)
        {
            if (e == null || e.factionA < 0 || e.defName is not ("LW_Rebellion" or "LW_FactionRestored")) continue;
            if (!birth.TryGetValue(e.factionA, out (int tick, int id) best) || e.ticksAbs < best.tick || (e.ticksAbs == best.tick && e.id < best.id))
            {
                birth[e.factionA] = (e.ticksAbs, e.id);
                birthPlace[e.factionA] = e.placeName;
            }
        }
        var rise = new Dictionary<int, (int year, int day, int id)>();
        var risePlace = new Dictionary<int, string>();
        foreach (LegendRecord r in comp.legends)
        {
            if (r == null || r.kind != LegendKind.Rise || r.factionA < 0 || r.detail is not ("split" or "restored")) continue;
            if (!rise.TryGetValue(r.factionA, out (int year, int day, int id) best)
                || r.year < best.year || (r.year == best.year && (r.day < best.day || (r.day == best.day && r.id < best.id))))
            {
                rise[r.factionA] = (r.year, r.day, r.id);
                risePlace[r.factionA] = r.place;
            }
        }
        var earliest = new Dictionary<int, ChronicleEntry>();
        var earliestKey = new Dictionary<int, (int tick, int id)>();
        foreach (ChronicleEntry e in comp.chronicle.entries)
        {
            if (e == null || e.factionA < 0
                || e.defName is not ("LW_SettlementFounded" or "LW_RuinResettled")) continue;
            bool hasClock = birth.ContainsKey(e.factionA);
            if (!hasClock && !rise.ContainsKey(e.factionA)) continue; // no birth evidence of any kind: never an example
            if (hasClock)
            {
                (int tick, int bid) = birth[e.factionA];
                // Same-log order by (ticksAbs, id): a match ordered before the birth at the same tick is not the child's. No upper cutoff.
                if (e.ticksAbs < tick || (e.ticksAbs == tick && e.id < bid)) continue;
            }
            else
            {
                // Only a split/restored Rise: compare (year, day) at longitude zero; the same day is allowed. No upper cutoff.
                (int year, int day, _) = rise[e.factionA];
                int delta = (GenDate.Year(e.ticksAbs, 0f) - year) * LegacyDaysPerYear + GenDate.DayOfYear(e.ticksAbs, 0f) - day;
                if (delta < 0) continue; // a pre-Rise match is not the child's
            }
            if (earliestKey.TryGetValue(e.factionA, out (int tick, int id) key)
                && (e.ticksAbs > key.tick || (e.ticksAbs == key.tick && e.id >= key.id))) continue;
            earliest[e.factionA] = e;
            earliestKey[e.factionA] = (e.ticksAbs, e.id);
        }
        foreach (FactionState fs in comp.factionStates)
        {
            if (fs?.faction == null || fs.splitDisposition == SplitDisposition.None) continue;
            int id = fs.faction.loadID;
            string line = null;
            // A place is required on the winner: an unnamed earliest completion means no example, never a later named town.
            if (earliest.TryGetValue(id, out ChronicleEntry e) && !e.placeName.NullOrEmpty())
            {
                string founded = e.defName == "LW_SettlementFounded"
                    ? "LW_Followup_Founded".Translate(e.DateString.Named("DATE"), e.placeName.Named("PLACE")).Resolve()
                    : "LW_Followup_Resettled".Translate(e.DateString.Named("DATE"), e.placeName.Named("PLACE")).Resolve();
                // The saved birthplace, from that Chronicle's placeName or the Rise's place only; without one the example stands alone.
                string broke = birth.ContainsKey(id) ? birthPlace.GetValueOrDefault(id) : risePlace.GetValueOrDefault(id);
                line = broke.NullOrEmpty() ? founded : "LW_Followup_BrokeAway".Translate(broke.Named("PLACE")).Resolve() + " " + founded;
            }
            legacyLines[id] = line;
        }
    }
}