using System.Collections.Generic;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Earned war names: a milestone war — a town changed hands in it, or it ended after at least
    /// <see cref="Tuning.legendWarYears"/> years — earns a title derived purely from recorded facts: the first town it took
    /// (a chronicle entry linked to its declaration, snapshotted at the time) or its length, always with the year the war
    /// began. Wars that would carry the same title all get their two sides' names added; a war the war list has dropped
    /// still counts while the chronicle tells of it, so the others keep their longer names (not by its length if a side was destroyed in history: that end has no entry). Wars that even then read the
    /// same (one pair, one town, one year) stay plain. No save key and no RNG: the title is made when shown and never
    /// stored, so it says what the record still holds (truth rule): when the chronicle prunes a town entry, the war is
    /// named after the next town it took, then by its length if it ran long, else it is listed plainly. A war that ended
    /// without a single battle — the stalemate peace of quiet days (<see cref="Diplomacy.StalematePeace"/>) — earns none.
    /// Ancient feuds predate the record and earn none.
    /// </summary>
    internal static class WarTitles
    {
        /// <summary>What a title says: the town, or the length when no town is recorded (null and 0 for the other), and the start year.</summary>
        private readonly record struct Milestone(string Town, int Years, int StartYear);

        // For one state of one chronicle, by the declaration they name: the town-taking entries, and the wars as the chronicle tells them.
        private static readonly Dictionary<int, List<ChronicleEntry>> townsByCause = new Dictionary<int, List<ChronicleEntry>>();
        private static readonly Dictionary<int, List<War>> warsByCause = new Dictionary<int, List<War>>();
        private static readonly System.WeakReference<ChronicleLog> indexed = new(null);
        private static int indexedRevision, indexedCount;

        // The Wars page asks on every GUI event: its titles are kept until a war or the chronicle changes.
        private static Dictionary<War, string> shown;
        private static (List<War> wars, ChronicleLog log, int state) shownFor;

        internal static void ResetStatics()
        {
            townsByCause.Clear();
            warsByCause.Clear();
            indexed.SetTarget(null);
            shown = null;
            shownFor = default;
        }

        /// <summary>Whether the index holds this chronicle's entries.</summary>
        internal static bool Indexes(ChronicleLog log) => indexed.TryGetTarget(out ChronicleLog cached) && cached == log;

        /// <summary>The town names a war took, from the chronicle entries that name its declaration as their cause
        /// (the <see cref="Diplomacy.TownsTaken"/> fact, kept by name): entries in id order, names as recorded.</summary>
        internal static List<string> RecordedTowns(LivingWorldComponent comp, War w)
        {
            var towns = new List<string>();
            if (comp?.chronicle?.entries == null || w == null || w.chronicleId < 0) return towns;
            Index(comp.chronicle);
            if (!townsByCause.TryGetValue(w.chronicleId, out List<ChronicleEntry> taken)) return towns;
            foreach (ChronicleEntry e in taken)
                if (w.Between(e.factionA, e.factionB)) towns.Add(e.placeName);
            return towns;
        }

        private static void Index(ChronicleLog log)
        {
            if (Indexes(log) && indexedRevision == log.Revision && indexedCount == log.entries.Count) return;
            townsByCause.Clear();
            warsByCause.Clear();
            long toSim = (long)SimClock.Now - SimClock.TicksAbs;
            foreach (ChronicleEntry e in log.entries)
            {
                if (e == null) continue;
                ChronicleEventDef def = e.def;
                // A rebels' war hangs on the entry of their rising, which names the same two sides.
                if (def == LWChronicleDefOf.LW_WarDeclared || def == LWChronicleDefOf.LW_WarBegan || def == LWChronicleDefOf.LW_Rebellion || def == LWChronicleDefOf.LW_FactionRestored) Add(warsByCause, e.id, ToldWar(e, e.id, toSim));
                else if (e.causeId < 0) continue;
                else if (def == LWChronicleDefOf.LW_JoinedWar) Add(warsByCause, e.causeId, ToldWar(e, e.causeId, toSim));
                else if (def == LWChronicleDefOf.LW_PeaceMade || def == LWChronicleDefOf.LW_WarEnded)
                {
                    if (!warsByCause.TryGetValue(e.causeId, out List<War> told) || told.Find(o => o.Active && o.Between(e.factionA, e.factionB)) is not War over) continue;
                    over.endTicks = (int)(e.ticksAbs + toSim);
                    over.ended = true;
                }
                else if (!e.placeName.NullOrEmpty()
                    && (def == LWChronicleDefOf.LW_SettlementCaptured || def == LWChronicleDefOf.LW_SettlementRazed || def == LWChronicleDefOf.LW_SettlementReclaimed))
                    Add(townsByCause, e.causeId, e);
            }
            indexed.SetTarget(log);
            indexedRevision = log.Revision;
            indexedCount = log.entries.Count;
        }

        private static void Add<T>(Dictionary<int, List<T>> index, int cause, T item)
        {
            if (!index.TryGetValue(cause, out List<T> list)) index[cause] = list = new List<T>();
            list.Add(item);
        }

        /// <summary>A war as its opening entry tells it, for comparing titles only: never in the war list, never shown.</summary>
        private static War ToldWar(ChronicleEntry e, int cause, long toSim) =>
            new War { factionA = e.factionA, factionB = e.factionB, chronicleId = cause, startTicks = (int)(e.ticksAbs + toSim) };

        /// <summary>How long an ended war ran, in whole years — the <see cref="Diplomacy.EndWar"/> milestone measure; 0 while
        /// it is still fought, its length is not settled yet.</summary>
        internal static int YearsOf(War w) => w.Active ? 0 : (int)(((long)w.endTicks - w.startTicks) / GenDate.TicksPerYear);

        /// <summary>The calendar year the war was declared in, as read at this longitude.</summary>
        private static int StartYear(War w, float longitude) => GenDate.Year((long)SimClock.TicksAbs - SimClock.Now + w.startTicks, longitude);

        /// <summary>The recorded milestone of a war (null: none, or an ancient feud), whether or not it was ever fought: the
        /// chronicle does not tell the battles of a war the list has dropped, so they must not decide which titles are the same.</summary>
        private static Milestone? MilestoneOf(LivingWorldComponent comp, War w, float longitude)
        {
            if (w.ancient) return null;
            List<string> taken = RecordedTowns(comp, w);
            if (taken.Count > 0) return new Milestone(taken[0], 0, StartYear(w, longitude));
            int years = YearsOf(w);
            return years >= Tuning.T.legendWarYears ? new Milestone(null, years, StartYear(w, longitude)) : null;
        }

        private static bool Bloodless(War w) => w.ended && w.battles == 0;

        /// <summary>True when the war earns a title: not an ancient feud, not a bloodless ending, and a town changed
        /// hands or it ran long.</summary>
        internal static bool Earns(LivingWorldComponent comp, War w) =>
            w != null && !Tuning.Inert && !Bloodless(w) && MilestoneOf(comp, w, 0f) != null;

        /// <summary>The titles for a page that asks on every GUI event: made again only when a war or the chronicle changed.</summary>
        internal static Dictionary<War, string> Shown(LivingWorldComponent comp)
        {
            var h = new System.HashCode();
            h.Add(Tuning.Inert);
            h.Add(Tuning.T.legendWarYears);
            h.Add(comp.chronicle?.Revision ?? 0);
            h.Add(comp.chronicle?.entries?.Count ?? 0);
            foreach (War w in comp.wars)
            {
                if (w == null) continue;
                h.Add(w.id);
                h.Add(w.ended);
                h.Add(w.endTicks);
                h.Add(w.battles == 0);
            }
            var now = (comp.wars, comp.chronicle, h.ToHashCode());
            if (shown != null && shownFor == now) return shown;
            shown = TitlesFor(comp);
            shownFor = now;
            return shown;
        }

        /// <summary>The title of every war that earns one, with the two sides' names where another war, listed or only told by the
        /// chronicle, has the same milestone. No war without an earned title is in the map. Draws no RNG and writes nothing.</summary>
        /// <param name="longitude">Where the start year is read: a reader that shows dates of a place passes that place's.</param>
        internal static Dictionary<War, string> TitlesFor(LivingWorldComponent comp, float longitude = 0f)
        {
            var titles = new Dictionary<War, string>();
            if (comp?.wars == null || Tuning.Inert) return titles;
            var named = new List<(War war, Milestone fact)>();
            var listed = new HashSet<(int cause, long pair)>();
            foreach (War w in comp.wars)
            {
                if (w == null) continue;
                listed.Add((w.chronicleId, Diplomacy.Key(w.factionA, w.factionB)));
                if (MilestoneOf(comp, w, longitude) is { } fact) named.Add((w, fact));
            }
            int own = named.Count;
            if (own > 0 && comp.chronicle?.entries != null)
            {
                Index(comp.chronicle);
                foreach (List<War> told in warsByCause.Values)
                    foreach (War w in told)
                        if (!listed.Contains((w.chronicleId, Diplomacy.Key(w.factionA, w.factionB))) && MilestoneOf(comp, w, longitude) is { } fact) named.Add((w, fact));
            }
            var same = new Dictionary<Milestone, int>();
            var sameSides = new Dictionary<(Milestone, int, int), int>();
            foreach ((War w, Milestone fact) in named)
            {
                var sides = (fact, w.factionA, w.factionB);
                same[fact] = same.GetValueOrDefault(fact) + 1;
                sameSides[sides] = sameSides.GetValueOrDefault(sides) + 1;
            }
            for (int i = 0; i < own; i++)
            {
                (War w, Milestone fact) = named[i];
                if (Bloodless(w) || sameSides[(fact, w.factionA, w.factionB)] > 1) continue;
                string title = fact.Town != null ? "LW_WarTitle_Town".Translate(fact.Town, fact.StartYear).Resolve() : YearsTitle(fact.Years, fact.StartYear);
                titles[w] = same[fact] == 1 ? title : "LW_WarTitle_Sides".Translate(title, w.nameA ?? "?", w.nameB ?? "?").Resolve();
            }
            return titles;
        }

        /// <summary>"The Three Years' War (5503)": the length in words where the language has one, else in digits.</summary>
        private static string YearsTitle(int years, int startYear)
        {
            string word = "LW_WarTitle_Number" + years;
            return "LW_WarTitle_Years".Translate(word.CanTranslate() ? word.Translate().Resolve() : years.ToString(), startYear).Resolve();
        }
    }
}
