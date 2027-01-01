using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>One recorded world event: text resolved when recorded (names snapshotted), so entries survive the factions,
    /// settlements and people they mention; actor ids serve filtering and jumping.</summary>
    public class ChronicleEntry : IExposable
    {
        public int id;
        public int ticksAbs;
        internal long fairOpeningTick = -1;
        internal bool ExpiredPreview => def == LWChronicleDefOf.LW_FairPlanned && fairOpeningTick <= GenTicks.TicksGame;
        /// <summary>Stored by name so entries survive the removal of their def.</summary>
        public string defName;
        public string text;
        /// <summary>The entry that caused this one (-1 = none): wars link their battles, famines their refugees.</summary>
        public int causeId = -1;
        /// <summary>Faction load ids (-1 = none).</summary>
        public int factionA = -1, factionB = -1;
        /// <summary>World object id of the settlement or party concerned (-1 = none).</summary>
        public int worldObjectId = -1;
        public PlanetTile tile = PlanetTile.Invalid;
        public bool involvesPlayer;
        /// <summary>The settlement's name when this was recorded (null for anything else): ruins and razed towns are nameless
        /// once gone (Legends export).</summary>
        public string placeName;
        /// <summary>Figure ids mentioned (empty for most entries).</summary>
        public List<int> figures;

        [Unsaved] private ChronicleEventDef defCache;

        public ChronicleEventDef def
        {
            get => defCache ??= DefDatabase<ChronicleEventDef>.GetNamedSilentFail(defName) ?? LWChronicleDefOf.LW_Unknown;
            set
            {
                defCache = value;
                defName = value.defName;
            }
        }

        public string DateString => DateStringAt(ticksAbs);

        internal string DateStringAt(int tick) => DateStringAt(tick, tile);

        internal static string DateStringAt(int tick, PlanetTile tile)
        {
            Vector2 ll = Territory.LayerOf(tile) != null ? Find.WorldGrid.LongLatOf(tile) : Vector2.zero;
            return GenDate.DateFullStringAt(tick, ll);
        }

        public bool Concerns(Faction f) => f != null && (factionA == f.loadID || factionB == f.loadID);

        public GlobalTargetInfo Target
        {
            get
            {
                if (worldObjectId >= 0)
                {
                    WorldObject wo = LivingWorldComponent.WorldObjectById(worldObjectId);
                    if (wo != null && wo.Spawned && Territory.LayerOf(wo.Tile) != null) return wo;
                }
                return Territory.LayerOf(tile) != null ? new GlobalTargetInfo(tile) : GlobalTargetInfo.Invalid;
            }
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref ticksAbs, "t");
            Scribe_Values.Look(ref fairOpeningTick, "fairOpeningTick", -1L);
            Scribe_Values.Look(ref defName, "def");
            Scribe_Values.Look(ref causeId, "cause", -1);
            Scribe_Values.Look(ref text, "text");
            Scribe_Values.Look(ref factionA, "fa", -1);
            Scribe_Values.Look(ref factionB, "fb", -1);
            Scribe_Values.Look(ref worldObjectId, "wo", -1);
            Scribe_Values.Look(ref tile, "tile", PlanetTile.Invalid);
            Scribe_Values.Look(ref involvesPlayer, "player");
            Scribe_Values.Look(ref placeName, "place");
            if (figures != null || Scribe.mode != LoadSaveMode.Saving) Scribe_Collections.Look(ref figures, "figures", LookMode.Value); // most news name nobody
        }
    }

    /// <summary>The world's history: every event, newest last; minor entries and the notable-and-major pair are each capped,
    /// and it decides how each event reaches the player (letter, digest, follow letter or chronicle tab only).</summary>
    public class ChronicleLog : IExposable
    {
        private const int PlunderContextTicks = 30 * GenDate.TicksPerDay;
        private static readonly FieldInfo LetterQueue = AccessTools.DeclaredField(typeof(LetterStack), "letterQueue");

        public List<ChronicleEntry> entries = new List<ChronicleEntry>();
        private List<int> pendingDigest = new List<int>();
        // Exact town ID → last visible raid and the absolute tick at which the digest reported it.
        private Dictionary<int, PlunderReport> plunderReports = new Dictionary<int, PlunderReport>();
        /// <summary>Saved: silent entries (notable or major, not the colony's own) since the last FollowTick; in no digest
        /// queue, but a followed target's news still gets its letter.</summary>
        private List<int> followCandidates = new List<int>();
        private int lastDigestTick = -1;
        private int minorCount;
        /// <summary>Notable and major entries (the ones maxMajorEntries caps).</summary>
        internal int MajorCount;
        /// <summary>Follow letters: entries up to this id were looked at (FollowTick), and letters sent on game day followDay.</summary>
        internal int followScannedId, followDay = -1, followLettersToday;
        /// <summary>Counts every change of the entries (record, prune, rollback): pages rebuild when it moves; not saved.</summary>
        internal int Revision;
        // Derived cache, not saved: list identity, count and revision are the cheap validity check.
        private int renownScore;
        private int renownEntryCount = -1, renownRevision = -1;
        private List<ChronicleEntry> renownEntries;
        /// <summary>Not saved: a prune that left its class over the cap (protected ones) waits until the class passes the count.</summary>
        internal int minorRetryAbove, majorRetryAbove;
        private bool forceDigest;
        /// <summary>Tests: prunes run so far (a prune builds the protected set).</summary>
        internal int PruneRuns;

        internal bool ConflictsWith(int next) => followScannedId >= next
            || entries?.Exists(e => e != null && (e.id >= next || e.causeId >= next || e.figures?.Exists(id => id >= next) == true)) == true
            || pendingDigest?.Exists(id => id >= next) == true || followCandidates?.Exists(id => id >= next) == true;

        // Keep the entry so a shift to the landing clock also moves its date.
        private ChronicleEntry lastSilent;
        internal bool RecentSilent(int now) => lastSilent != null && (long)now - lastSilent.ticksAbs < 30 * GenDate.TicksPerDay;

        private readonly Dictionary<int, ChronicleEntry> latestPlague = new();
        private List<ChronicleEntry> plagueEntries;
        private int plagueCount, plagueRevision;
        internal int PlagueSearches;

        internal bool RecentPlague(int townId, int now)
        {
            const int span = 15 * GenDate.TicksPerDay;
            if (plagueEntries != entries || plagueRevision != Revision || plagueCount != Count)
            {
                latestPlague.Clear();
                plagueEntries = entries;
                plagueRevision = Revision;
                plagueCount = Count;
            }
            if (!latestPlague.TryGetValue(townId, out ChronicleEntry plague))
            {
                PlagueSearches++;
                for (int i = Count - 1; i >= 0; i--)
                {
                    ChronicleEntry e = entries[i];
                    if ((long)now - e.ticksAbs > span) break;
                    if (e.worldObjectId == townId && e.def == LWChronicleDefOf.LW_Plague) { plague = e; break; }
                }
                latestPlague[townId] = plague;
            }
            return plague != null && (long)now - plague.ticksAbs <= span;
        }

        public int Count => entries.Count;
        /// <summary>Minor entries (the ones maxMinorEntries caps).</summary>
        internal int MinorCount => minorCount;

        /// <summary>The nine-parameter form compiled callers bind: nine arguments and no defaults, because a nine-argument call
        /// prefers this candidate (overload resolution never reaches for optional arguments when an exact one exists).</summary>
        public ChronicleEntry Record(ChronicleEventDef def, string text, Faction a, Faction b, WorldObject wo,
            PlanetTile? tile, bool involvesPlayer, bool silent, int causeId) =>
            Record(true, def, text, a, b, wo, tile, involvesPlayer, silent, causeId, null);

        /// <summary>The dated form: the input (<c>ticksAbs</c>) rides an optional parameter, so calls shorter than nine arguments
        /// and calls naming <c>ticksAbs</c> bind here while the method above keeps the exact signature old binaries reference.</summary>
        public ChronicleEntry Record(ChronicleEventDef def, string text, Faction a = null, Faction b = null, WorldObject wo = null,
            PlanetTile? tile = null, bool involvesPlayer = false, bool silent = false, int causeId = -1, int? ticksAbs = null) =>
            Record(true, def, text, a, b, wo, tile, involvesPlayer, silent, causeId, ticksAbs);

        /// <summary>Records optional news and returns null when no ID can be issued.</summary>
        internal ChronicleEntry RecordIfAvailable(ChronicleEventDef def, string text, Faction a = null, Faction b = null, WorldObject wo = null,
            PlanetTile? tile = null, bool involvesPlayer = false, bool silent = false, int causeId = -1, long fairOpeningTick = -1) =>
            Record(false, def, text, a, b, wo, tile, involvesPlayer, silent, causeId, null, fairOpeningTick);

        internal ChronicleEntry Record(bool required, ChronicleEventDef def, string text, Faction a, Faction b, WorldObject wo,
            PlanetTile? tile, bool involvesPlayer, bool silent, int causeId, int? ticksAbs = null, long fairOpeningTick = -1)
        {
            var owner = LivingWorldComponent.Instance;
            if (!required && owner?.CanAllocate != true)
            {
                owner?.ReportIdFailure();
                return null;
            }
            bool history = SimClock.InHistory;
            Testing.NestedTags.Look("Chronicle entry", text);
            var e = new ChronicleEntry
            {
                ticksAbs = ticksAbs ?? SimClock.TicksAbs,
                fairOpeningTick = fairOpeningTick,
                def = def,
                text = text,
                factionA = a?.loadID ?? -1,
                factionB = b?.loadID ?? -1,
                worldObjectId = wo?.ID ?? -1,
                tile = tile ?? wo?.Tile ?? PlanetTile.Invalid,
                involvesPlayer = involvesPlayer || (a != null && a.IsPlayer) || (b != null && b.IsPlayer),
                placeName = wo is Settlement ? wo.Label : null,
                causeId = causeId,
            };
            // Reading a settlement label can reenter the Chronicle and use the last ID.
            if (!required && !owner.CanAllocate)
            {
                owner.ReportIdFailure();
                return null;
            }
            e.id = owner.NextId();
            entries.Add(e);
            if (e.defName == "LW_TownSilent") lastSilent = e;
            Revision++;
            RenownRecorded(e);
            if (history) WorldHistory.ReplayRecord(e);
            if (history) followScannedId = e.id; // the past is never scanned for follow letters
            if (def.importance == ChronicleImportance.Minor)
            {
                if (++minorCount > Tuning.T.maxMinorEntries && minorCount > minorRetryAbove) Prune(minor: true);
            }
            else if (++MajorCount > Tuning.T.maxMajorEntries && MajorCount > majorRetryAbove) Prune(minor: false);
            if (!history)
            {
                if (!silent) Announce(e);
                // No follow letter for the colony's own deeds.
                else if (def.importance >= ChronicleImportance.Notable && !e.involvesPlayer) followCandidates.Add(e.id);
            }
            if (Testing.AutoTest.Active && (!SimClock.InHistory || def.importance >= ChronicleImportance.Notable)) Log.Message($"[LivingWorld:chronicle] {def.defName}: {text}");
            return e;
        }

        /// <summary>The entry gets a letter of its own: the policy sends this importance (or its player involvement) as a
        /// letter, and its def has a letter.</summary>
        private static bool GetsOwnLetter(ChronicleEntry e, LetterPolicy policy)
        {
            bool ownLetter = policy == LetterPolicy.All
                ? e.def.importance >= ChronicleImportance.Notable
                : e.involvesPlayer && e.def.letterWhenPlayerInvolved;
            return ownLetter && e.def.letterDef != null;
        }

        /// <summary>The entry's own letter (the game's StandardLetter, as before), remembered by its ID: its Why? is the entry's (Story/Why.cs), and a declaration offers its two sides on it (Story/Sides.cs).</summary>
        private static void Send(ChronicleEntry e, TaggedString label, LetterDef def)
        {
            Letter letter = LetterMaker.MakeLetter(label, Roots.Display(e), def, new LookTargets(e.Target));
            Find.LetterStack.ReceiveLetter(letter);
            Why.LinkLetter(letter, e.id);
            Sides.Notify_Letter(e, letter);
        }

        internal void CancelFair(int townId)
        {
            foreach (ChronicleEntry e in entries)
                if (e.worldObjectId == townId && e.def == LWChronicleDefOf.LW_FairPlanned && !e.ExpiredPreview)
                    e.fairOpeningTick = -1;
        }

        internal void Announce(ChronicleEntry e)
        {
            LetterPolicy policy = LivingWorldMod.Settings.letterPolicy;
            if (policy == LetterPolicy.Off) return;
            if (policy == LetterPolicy.Digest && e.def == LWChronicleDefOf.LW_FairPlanned)
            {
                if (e.ExpiredPreview) return;
                long nextIssue = (lastDigestTick < 0 ? GenTicks.TicksGame : lastDigestTick)
                    + (long)LivingWorldMod.Settings.digestDays * GenDate.TicksPerDay;
                if (nextIssue >= e.fairOpeningTick)
                {
                    Send(e, e.def.LabelCap, LetterDefOf.NeutralEvent);
                    return;
                }
            }
            if (GetsOwnLetter(e, policy) || Sides.WantsOwnLetter(e))
            {
                Send(e, e.def.LabelCap, e.def.letterDef ?? LetterDefOf.NeutralEvent);
                return;
            }
            if (e.def.importance >= ChronicleImportance.Notable) pendingDigest.Add(e.id);
        }

        /// <summary>Hourly: entries since the last look that concern something followed get a letter of their own and leave the
        /// digest (at most followLettersPerDay a game day); the colony's own entries never qualify.</summary>
        public void FollowTick()
        {
            if (entries.Count == 0)
            {
                followCandidates.Clear();
                return;
            }
            int last = entries[entries.Count - 1].id;
            if (followScannedId >= last)
            {
                followCandidates.Clear();
                return;
            }
            int start = entries.Count;
            while (start > 0 && entries[start - 1].id > followScannedId) start--;
            followScannedId = last;
            List<FollowKey> followed = LivingWorldComponent.Instance.followed;
            if (LivingWorldMod.Settings.letterPolicy == LetterPolicy.Off || followed.Count == 0 || (pendingDigest.Count == 0 && followCandidates.Count == 0))
            {
                followCandidates.Clear();
                return;
            }
            int today = GenDate.DaysPassed;
            for (int i = start; i < entries.Count; i++)
            {
                ChronicleEntry e = entries[i];
                if (e.def.importance < ChronicleImportance.Notable || e.ExpiredPreview) continue;
                int queued = pendingDigest.IndexOf(e.id);
                if (queued < 0 && !followCandidates.Contains(e.id)) continue;
                if (!Follows.Matches(e, out FollowKey key)) continue;
                if (followDay != today)
                {
                    followDay = today;
                    followLettersToday = 0;
                }
                if (followLettersToday >= Tuning.T.followLettersPerDay) continue; // the digest has it (a silent entry: the chronicle tab)
                followLettersToday++;
                if (queued >= 0) pendingDigest.RemoveAt(queued);
                Send(e, "LW_FollowLetterLabel".Translate(key.label), e.def.letterDef ?? LetterDefOf.NeutralEvent);
            }
            followCandidates.Clear();
        }

        /// <summary>Called daily: sends the world news digest every digestDays, the most relevant news first.</summary>
        public void DigestTick()
        {
            FollowTick(); // what the daily step recorded before this is still in the queue
            // Nothing waits for a digest under another policy: the queue would grow without end.
            if (LivingWorldMod.Settings.letterPolicy != LetterPolicy.Digest) pendingDigest.Clear();
            int now = Find.TickManager.TicksGame;
            if (lastDigestTick < 0) lastDigestTick = now;
            if (!forceDigest && now - lastDigestTick < LivingWorldMod.Settings.digestDays * GenDate.TicksPerDay) return;
            forceDigest = false;
            lastDigestTick = now;
            int issueAbs = SimClock.TicksAbs;
            PrunePlunderReports(issueAbs);
            if (pendingDigest.Count == 0) return;
            var news = new List<ChronicleEntry>(pendingDigest.Count);
            foreach (int id in pendingDigest)
                if (Get(id) is ChronicleEntry e && !e.ExpiredPreview) news.Add(e);
            pendingDigest.Clear();
            if (news.Count == 0) return;
            NewsRelevance.Sort(news, NewsRelevance.Build());

            var rows = new List<(ChronicleEntry latest, List<ChronicleEntry> plunders)>(news.Count);
            var plunderRows = new Dictionary<int, int>();
            foreach (ChronicleEntry e in news)
            {
                if (e.def == LWChronicleDefOf.LW_SettlementPlundered && e.worldObjectId >= 0)
                {
                    if (plunderRows.TryGetValue(e.worldObjectId, out int index))
                    {
                        var (latest, plunders) = rows[index];
                        plunders ??= new List<ChronicleEntry> { latest };
                        plunders.Add(e);
                        if (e.ticksAbs > latest.ticksAbs || (e.ticksAbs == latest.ticksAbs && e.id > latest.id)) latest = e;
                        rows[index] = (latest, plunders);
                        continue;
                    }
                    plunderRows.Add(e.worldObjectId, rows.Count);
                }
                rows.Add((e, null));
            }

            int max = Tuning.T.digestMaxLines;
            int hidden = news.Count;
            var visiblePlunders = new List<ChronicleEntry>();
            List<int> incidentKeys = null, wars = null;
            var sb = new StringBuilder((Neighbourhood.HasRadio ? "LW_DigestIntroRadio" : "LW_DigestIntro").Translate().Resolve());
            for (int i = 0; i < rows.Count && i < max; i++)
            {
                var (latest, plunders) = rows[i];
                string line = Roots.Display(latest);
                if (latest.def == LWChronicleDefOf.LW_SettlementPlundered && latest.worldObjectId >= 0)
                {
                    visiblePlunders.Add(latest);
                    line = DigestPlunderText(latest, plunders, out bool fresh);
                    if (fresh && !latest.placeName.NullOrEmpty()
                        && (incidentKeys == null || incidentKeys.Count / 2 < DigestIncidentHistory.MaxLinks))
                    {
                        incidentKeys ??= new List<int>();
                        incidentKeys.Add(latest.worldObjectId);
                        incidentKeys.Add(latest.id);
                    }
                }
                if (Why.AsksInDigest(latest)) (wars ??= new List<int>()).Add(latest.id);
                sb.Append("\n\n• ").Append(line);
                hidden -= plunders?.Count ?? 1;
            }
            if (hidden > 0) sb.Append("\n\n").Append("LW_DigestMore".Translate(hidden).Resolve());
            var stack = Find.LetterStack;
            if (stack == null) return;
            var issue = LetterMaker.MakeLetter("LW_DigestLabel".Translate(), sb.ToString(), LetterDefOf.NeutralEvent, new LookTargets(news[0].Target));
            if (incidentKeys != null) DigestIncidentHistory.Bind(this, issue, incidentKeys);
            stack.ReceiveLetter(issue);
            Why.LinkDigest(issue, wars); // the wars on it answer Why?, each under its own name
            if (visiblePlunders.Count > 0 && WasReceived(stack, issue))
                foreach (ChronicleEntry raid in visiblePlunders)
                    plunderReports[raid.worldObjectId] = new PlunderReport { entryId = raid.id, issuedAbs = issueAbs };
        }

        private static bool WasReceived(LetterStack stack, Letter issue) =>
            stack.LettersListForReading.Any(letter => ReferenceEquals(letter, issue))
            || Find.Archive?.ArchivablesListForReading.Any(letter => ReferenceEquals(letter, issue)) == true
            || (LetterQueue?.GetValue(stack) is List<Letter> queued && queued.Any(letter => ReferenceEquals(letter, issue)));

        private string DigestPlunderText(ChronicleEntry latest, List<ChronicleEntry> plunders, out bool fresh)
        {
            fresh = false;
            if (!plunderReports.TryGetValue(latest.worldObjectId, out PlunderReport report)
                || Get(report.entryId) is not ChronicleEntry previous
                || previous.ticksAbs > latest.ticksAbs || (previous.ticksAbs == latest.ticksAbs && previous.id >= latest.id))
                return plunders == null ? latest.text : RepeatedPlunderText(latest, plunders);

            fresh = true;
            string line = "LW_DigestFreshRaid".Translate(latest.DateString.Named("DATE"), Roots.Display(latest).Named("REPORT")).Resolve();
            if (plunders != null) line += "\n" + RepeatedPlunderText(latest, plunders, withFreshReport: true);
            return line + "\n" + "LW_DigestPreviouslyReported".Translate(previous.DateStringAt(report.issuedAbs)).Resolve();
        }

        private void PrunePlunderReports(int? issueAbs = null)
        {
            foreach (var (townId, report) in plunderReports)
            {
                if (townId < 0 || report is not { entryId: >= 0, issuedAbs: >= 0 } || Get(report.entryId) is not ChronicleEntry raid
                    || raid.worldObjectId != townId || raid.def != LWChronicleDefOf.LW_SettlementPlundered
                    || report.issuedAbs < raid.ticksAbs
                    || (issueAbs.HasValue && (report.issuedAbs > issueAbs.Value || (long)issueAbs.Value - raid.ticksAbs > PlunderContextTicks)))
                    plunderReports.Remove(townId);
            }
        }

        private static string RepeatedPlunderText(ChronicleEntry latest, List<ChronicleEntry> plunders, bool withFreshReport = false)
        {
            var comp = LivingWorldComponent.Instance;
            var attackers = new List<(string name, int count)>();
            var reports = new List<ChronicleEntry>();
            foreach (var raids in plunders.GroupBy(e => e.factionA))
            {
                string name = raids.Key >= 0 ? comp.FactionById(raids.Key)?.Name : null;
                if (string.IsNullOrEmpty(name)) reports.AddRange(raids);
                else attackers.Add((name, raids.Count()));
            }

            bool oneAttacker = attackers.Count == 1 && reports.Count == 0;
            string attribution = attackers.Count > 0 && (withFreshReport || !oneAttacker)
                ? attackers.Select(a => "LW_DigestPlundersBy"
                    .Translate(PlunderFrequency(a.count).Named("COUNT"), a.name.Named("FACTION")).Resolve()).ToCommaList(useAnd: true)
                : null;
            string summary;
            if (withFreshReport)
            {
                summary = attribution == null
                    ? "LW_DigestRaidCount".Translate(plunders.Count).Resolve()
                    : "LW_DigestRaidCountWithAttackers".Translate(plunders.Count.Named("TOTAL"), attribution.Named("ATTACKERS")).Resolve();
                reports.Remove(latest); // The fresh report already includes its recorded text.
            }
            else
            {
                string townName = latest.placeName;
                if (string.IsNullOrEmpty(townName) && LivingWorldComponent.WorldObjectById(latest.worldObjectId) is Settlement { Spawned: true } live)
                    townName = live.Label;
                if (string.IsNullOrEmpty(townName))
                {
                    townName = "LW_DigestPlundersUnknownTown".Translate().Resolve();
                    if (!reports.Contains(latest)) reports.Insert(0, latest);
                }

                var town = townName.Named("TOWN");
                var number = PlunderFrequency(plunders.Count).Named("COUNT");
                var date = latest.DateString.Named("DATE");
                if (oneAttacker)
                    summary = "LW_DigestPlundersOneAttacker".Translate(town, number, attackers[0].name.Named("FACTION"), date).Resolve();
                else if (attribution != null)
                    summary = "LW_DigestPlundersWithAttackers".Translate(town, number, attribution.Named("ATTACKERS"), date).Resolve();
                else
                    summary = "LW_DigestPlunders".Translate(town, number, date).Resolve();
            }

            return reports.Count == 0 ? summary : summary + "\n" + string.Join("\n", reports.Select(Roots.Display));
        }

        private static string PlunderFrequency(int count) => count switch
        {
            1 => "LW_DigestPlundersOnce".Translate().Resolve(),
            2 => "LW_DigestPlundersTwice".Translate().Resolve(),
            _ => "LW_DigestPlundersTimes".Translate(count).Resolve(),
        };

        public ChronicleEntry Get(int id)
        {
            // Entries are appended with increasing ids: binary search.
            int lo = 0, hi = entries.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int v = entries[mid].id;
                if (v == id) return entries[mid];
                if (v < id) lo = mid + 1;
                else hi = mid - 1;
            }
            return null;
        }

        /// <summary>Ids other records point at: the figures' deeds, the digest queue, the wars', tributaries' and pending
        /// revenges' own entries, and the landing's, which alone tells the years of history (<see cref="ReportFile"/>); a prune never takes them (the rest are kept by <see cref="Prune"/> itself).</summary>
        internal HashSet<int> ProtectedIds()
        {
            var ids = new HashSet<int>(pendingDigest);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (Figure f in comp.figures)
                foreach (int deed in f.deeds) ids.Add(deed);
            foreach (War w in comp.wars)
                if (w.chronicleId >= 0) ids.Add(w.chronicleId);
            if (comp.lw_armsDeals != null)
                foreach (ArmsPairLedger d in comp.lw_armsDeals)
                {
                    if (d == null) continue;
                    if (d.chronicleId >= 0) ids.Add(d.chronicleId);
                }
            foreach (TributaryRecord r in comp.tributaries)
                if (r.chronicleId >= 0) ids.Add(r.chronicleId);
            foreach (PendingRevenge r in comp.revenge)
                if (r.causeId >= 0) ids.Add(r.causeId);
            foreach (ChronicleEntry e in entries)
                if (e.def == LWChronicleDefOf.LW_StoryBegins) ids.Add(e.id);
            return ids;
        }

        /// <summary>One class of entries is over its cap: drops the oldest unprotected ones (<see cref="ProtectedIds"/>, unseen by
        /// FollowTick, younger than newsProtectDays, the colony's own; notable before major) down to three quarters of it.</summary>
        private void Prune(bool minor)
        {
            PruneRuns++;
            Recount();
            int cap = minor ? Tuning.T.maxMinorEntries : Tuning.T.maxMajorEntries;
            int count = minor ? minorCount : MajorCount;
            int drop = Mathf.Max(1, count - cap * 3 / 4);
            HashSet<int> protectedIds = ProtectedIds();
            int youngSince = SimClock.TicksAbs - Tuning.T.newsProtectDays * GenDate.TicksPerDay;
            var notables = new List<int>();
            var majors = new List<int>();
            int kept = 0;
            foreach (ChronicleEntry e in entries)
            {
                ChronicleImportance imp = e.def.importance;
                if ((imp == ChronicleImportance.Minor) != minor) continue;
                if (protectedIds.Contains(e.id) || e.id > followScannedId || e.ticksAbs >= youngSince || e.involvesPlayer) kept++;
                else (imp == ChronicleImportance.Major ? majors : notables).Add(e.id);
            }
            var gone = new HashSet<int>();
            foreach (List<int> ids in new[] { notables, majors })
                foreach (int id in ids)
                    if (gone.Count < drop) gone.Add(id);
            if (gone.Count > 0)
            {
                entries.RemoveAll(e => gone.Contains(e.id));
                Why.Notify_Pruned(gone);
            }
            Recount();
            int left = minor ? minorCount : MajorCount;
            int retryAbove = left > cap ? kept + cap : 0;
            if (minor) minorRetryAbove = retryAbove;
            else majorRetryAbove = retryAbove;
            Revision++;
        }

        private void Recount()
        {
            lastSilent = entries.FindLast(e => e.defName == "LW_TownSilent");
            minorCount = 0;
            MajorCount = 0;
            foreach (ChronicleEntry e in entries)
                if (e.def.importance == ChronicleImportance.Minor) minorCount++;
                else MajorCount++;
        }

        internal int RenownScore()
        {
            if (renownEntryCount != entries.Count || renownRevision != Revision || renownEntries != entries)
                RecountRenown();
            return renownScore;
        }

        private static int RenownWeight(ChronicleEntry e) => !e.def.renown ? 0
            : e.def.importance == ChronicleImportance.Major ? 3
            : e.def.importance == ChronicleImportance.Notable ? 2 : 1;

        private void RecountRenown()
        {
            renownScore = 0;
            foreach (ChronicleEntry e in entries)
                if (e.involvesPlayer) renownScore += RenownWeight(e);
            renownEntryCount = entries.Count;
            renownRevision = Revision;
            renownEntries = entries;
        }

        private void RenownRecorded(ChronicleEntry e)
        {
            if (renownEntryCount == entries.Count - 1 && renownRevision == Revision - 1 && renownEntries == entries)
            {
                if (e.involvesPlayer) renownScore += RenownWeight(e);
                renownEntryCount = entries.Count;
                renownRevision = Revision;
            }
            else RecountRenown();
        }

        /// <summary>Takes back every entry recorded after <paramref name="lastId"/> (tests that write history the world must not
        /// keep): the entries, their digest lines and the counts; a prune cannot be taken back, see <see cref="Snapshot"/>.</summary>
        internal void RollbackAfter(int lastId)
        {
            entries.RemoveAll(e => e.id > lastId);
            Why.RollbackAfter(lastId);
            pendingDigest.RemoveAll(id => id > lastId);
            followCandidates.RemoveAll(id => id > lastId);
            PrunePlunderReports();
            Recount();
            Revision++;
        }

        /// <summary>Moves every date by this many ticks (<see cref="LandingSettle"/>: the past goes to the landing's clock).</summary>
        internal void MoveDates(int shift)
        {
            foreach (ChronicleEntry e in entries) e.ticksAbs += shift;
            Revision++;
        }

        /// <summary>Takes back exactly these entries and nothing else; entries recorded after them stay.</summary>
        internal void RemoveEntries(List<int> ids)
        {
            if (ids == null || ids.Count == 0) return;
            var gone = new HashSet<int>(ids);
            entries.RemoveAll(e => gone.Contains(e.id));
            pendingDigest.RemoveAll(gone.Contains);
            followCandidates.RemoveAll(gone.Contains);
            PrunePlunderReports();
            Recount();
            Revision++;
        }

        /// <summary>Tests: the digest queue (to empty it before a case, or to look at it).</summary>
        internal List<int> PendingDigest => pendingDigest;

        /// <summary>Tests: the silent entries FollowTick has yet to look at.</summary>
        internal List<int> FollowCandidates => followCandidates;

        /// <summary>Tests: the digest goes out now, whatever the day.</summary>
        internal void ForceDigest()
        {
            forceDigest = true;
            DigestTick();
        }

        /// <summary>Tests: everything a prune or a follow letter changes, to put back what <see cref="RollbackAfter"/> cannot.</summary>
        internal sealed class State
        {
            internal List<ChronicleEntry> entries;
            internal List<int> pending, candidates;
            internal Dictionary<int, PlunderReport> plunderReports;
            internal int lastDigestTick, minorCount, majorCount, followScannedId, followDay, followLettersToday, minorRetryAbove, majorRetryAbove;
        }

        internal sealed class PlunderReport : IExposable
        {
            internal int entryId;
            internal int issuedAbs;

            public void ExposeData()
            {
                Scribe_Values.Look(ref entryId, "entryId", -1);
                Scribe_Values.Look(ref issuedAbs, "issuedAbs", -1);
            }
        }

        internal State Snapshot() => new State
        {
            entries = new List<ChronicleEntry>(entries), pending = new List<int>(pendingDigest), candidates = new List<int>(followCandidates), lastDigestTick = lastDigestTick, minorCount = minorCount,
            plunderReports = new Dictionary<int, PlunderReport>(plunderReports),
            majorCount = MajorCount, followScannedId = followScannedId, followDay = followDay, followLettersToday = followLettersToday,
            minorRetryAbove = minorRetryAbove, majorRetryAbove = majorRetryAbove,
        };

        internal void Restore(State s)
        {
            entries.Clear(); // in place: pages and layers hold this list
            entries.AddRange(s.entries);
            lastSilent = entries.FindLast(e => e.defName == "LW_TownSilent");
            pendingDigest.Clear();
            pendingDigest.AddRange(s.pending);
            followCandidates.Clear();
            followCandidates.AddRange(s.candidates);
            plunderReports = new Dictionary<int, PlunderReport>(s.plunderReports);
            lastDigestTick = s.lastDigestTick;
            minorCount = s.minorCount;
            MajorCount = s.majorCount;
            followScannedId = s.followScannedId;
            followDay = s.followDay;
            followLettersToday = s.followLettersToday;
            minorRetryAbove = s.minorRetryAbove;
            majorRetryAbove = s.majorRetryAbove;
            Revision++;
        }

        public void ExposeData()
        {
            Scribe_Collections.Look(ref entries, "entries", LookMode.Deep);
            Scribe_Collections.Look(ref pendingDigest, "pendingDigest", LookMode.Value);
            Scribe_Collections.Look(ref followCandidates, "followCandidates", LookMode.Value);
            Scribe_Collections.Look(ref plunderReports, "plunderReports", LookMode.Value, LookMode.Deep);
            Scribe_Values.Look(ref lastDigestTick, "lastDigestTick", -1);
            Scribe_Values.Look(ref followScannedId, "followScannedId");
            Scribe_Values.Look(ref followDay, "followDay", -1);
            Scribe_Values.Look(ref followLettersToday, "followLettersToday");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) AfterLoad();
        }

        /// <summary>What a loaded log needs: no gaps in the lists, no digest line or follow candidate for an entry that is gone,
        /// nothing looked at for follow letters in a save from before them (all old news: no flood of letters).</summary>
        internal void AfterLoad()
        {
            entries ??= new List<ChronicleEntry>();
            entries.RemoveAll(e => e == null || e.defName == null);
            pendingDigest ??= new List<int>();
            pendingDigest.RemoveAll(id => Get(id) == null);
            followCandidates ??= new List<int>();
            followCandidates.RemoveAll(id => Get(id) == null);
            plunderReports ??= new Dictionary<int, PlunderReport>();
            PrunePlunderReports();
            if (followScannedId == 0 && entries.Count > 0) followScannedId = entries[entries.Count - 1].id;
            Recount();
            Revision++;
        }
    }

    /// <summary>The dated-record input (an explicit <c>ticksAbs</c>) as a standalone helper; <see cref="ChronicleLog.Record"/>
    /// carries a nine-argument form without defaults and a ten-argument optional form, and a nine-argument call binds the former.</summary>
    public static class ChronicleLogRecords
    {
        public static ChronicleEntry Record(ChronicleLog log, ChronicleEventDef def, string text, Faction a = null, Faction b = null, WorldObject wo = null,
            PlanetTile? tile = null, bool involvesPlayer = false, bool silent = false, int causeId = -1, int? ticksAbs = null) =>
            log.Record(true, def, text, a, b, wo, tile, involvesPlayer, silent, causeId, ticksAbs);
    }
}
