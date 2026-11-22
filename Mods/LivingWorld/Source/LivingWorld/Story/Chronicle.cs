using System.Collections.Generic;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// One recorded world event. Text is resolved when recorded (names snapshotted), so entries survive the factions,
    /// settlements and people they mention. Actor ids are kept for filtering and jumping.
    /// </summary>
    public class ChronicleEntry : IExposable
    {
        public int id;
        public int ticksAbs;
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
        /// <summary>The settlement's name when this was recorded (null for anything else): ruins and razed towns are nameless once gone (Legends export).</summary>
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

        public string DateString
        {
            get
            {
                Vector2 ll = tile.Valid ? Find.WorldGrid.LongLatOf(tile) : Vector2.zero;
                return GenDate.DateFullStringAt(ticksAbs, ll);
            }
        }

        public bool Concerns(Faction f) => f != null && (factionA == f.loadID || factionB == f.loadID);

        public GlobalTargetInfo Target
        {
            get
            {
                if (worldObjectId >= 0)
                {
                    WorldObject wo = LivingWorldComponent.WorldObjectById(worldObjectId);
                    if (wo != null && wo.Spawned) return wo;
                }
                return tile.Valid ? new GlobalTargetInfo(tile) : GlobalTargetInfo.Invalid;
            }
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref ticksAbs, "t");
            Scribe_Values.Look(ref defName, "def");
            Scribe_Values.Look(ref causeId, "cause", -1);
            Scribe_Values.Look(ref text, "text");
            Scribe_Values.Look(ref factionA, "fa", -1);
            Scribe_Values.Look(ref factionB, "fb", -1);
            Scribe_Values.Look(ref worldObjectId, "wo", -1);
            Scribe_Values.Look(ref tile, "tile", PlanetTile.Invalid);
            Scribe_Values.Look(ref involvesPlayer, "player");
            Scribe_Values.Look(ref placeName, "place");
            Scribe_Collections.Look(ref figures, "figures", LookMode.Value);
        }
    }

    /// <summary>
    /// The world's history: every event, newest last. Minor entries are capped, and so are notable and major ones together (pruning keeps
    /// what other records point at, what the colony is in, and what is young or not yet delivered).
    /// Decides how each event reaches the player (own letter, digest ordered by relevance, a letter of its own for followed news, or only the chronicle tab).
    /// </summary>
    public class ChronicleLog : IExposable
    {
        public List<ChronicleEntry> entries = new List<ChronicleEntry>();
        private List<int> pendingDigest = new List<int>();
        /// <summary>Saved: silent entries (notable or major, not the colony's own) since the last FollowTick. They are in no digest queue, but a followed target's news still gets its letter.</summary>
        private List<int> followCandidates = new List<int>();
        private int lastDigestTick = -1;
        private int minorCount;
        /// <summary>Notable and major entries (the ones maxMajorEntries caps).</summary>
        internal int MajorCount;
        /// <summary>Follow letters: entries up to this id were looked at (FollowTick), and how many letters went out on game day followDay.</summary>
        internal int followScannedId, followDay = -1, followLettersToday;
        /// <summary>Counts every change of the entries (record, prune, rollback): pages rebuild when it moves. Not saved.</summary>
        internal int Revision;
        /// <summary>Not saved: a prune that left its class over the cap (protected entries) waits until the class passes this count.</summary>
        internal int minorRetryAbove, majorRetryAbove;
        private bool forceDigest;
        /// <summary>Tests: prunes run so far (a prune builds the protected set).</summary>
        internal int PruneRuns;

        public int Count => entries.Count;
        /// <summary>Minor entries (the ones maxMinorEntries caps).</summary>
        internal int MinorCount => minorCount;

        public ChronicleEntry Record(ChronicleEventDef def, string text, Faction a = null, Faction b = null, WorldObject wo = null,
            PlanetTile? tile = null, bool involvesPlayer = false, bool silent = false, int causeId = -1)
        {
            var e = new ChronicleEntry
            {
                id = LivingWorldComponent.Instance.NextId(),
                ticksAbs = SimClock.TicksAbs,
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
            entries.Add(e);
            Revision++;
            if (SimClock.InHistory) followScannedId = e.id; // the past is never scanned for follow letters
            if (def.importance == ChronicleImportance.Minor)
            {
                if (++minorCount > Tuning.T.maxMinorEntries && minorCount > minorRetryAbove) Prune(minor: true);
            }
            else if (++MajorCount > Tuning.T.maxMajorEntries && MajorCount > majorRetryAbove) Prune(minor: false);
            if (!SimClock.InHistory)
            {
                if (!silent) Announce(e);
                else if (def.importance >= ChronicleImportance.Notable && !e.involvesPlayer) followCandidates.Add(e.id); // no letter about the colony's own deeds
            }
            if (Testing.AutoTest.Active && (!SimClock.InHistory || def.importance >= ChronicleImportance.Notable)) Log.Message($"[LivingWorld:chronicle] {def.defName}: {text}");
            return e;
        }

        /// <summary>The entry gets a letter of its own: the policy sends this importance (or its player involvement) as a letter, and its def has a letter.</summary>
        private static bool GetsOwnLetter(ChronicleEntry e, LetterPolicy policy)
        {
            bool ownLetter = policy == LetterPolicy.All
                ? e.def.importance >= ChronicleImportance.Notable
                : e.involvesPlayer && e.def.letterWhenPlayerInvolved;
            return ownLetter && e.def.letterDef != null;
        }

        private void Announce(ChronicleEntry e)
        {
            LetterPolicy policy = LivingWorldMod.Settings.letterPolicy;
            if (policy == LetterPolicy.Off) return;
            if (GetsOwnLetter(e, policy))
            {
                Find.LetterStack.ReceiveLetter(e.def.LabelCap, e.text, e.def.letterDef, new LookTargets(e.Target));
                return;
            }
            if (e.def.importance >= ChronicleImportance.Notable) pendingDigest.Add(e.id);
        }

        /// <summary>
        /// Hourly: entries recorded since the last look that concern something the player follows get a letter of their own and leave the digest
        /// (at most followLettersPerDay a game day; the rest stay in the digest). Two kinds of entry qualify: the ones Announce queued for the digest
        /// (no letter of their own), and the silent notable or major ones (<see cref="followCandidates"/>: a faction's succession, a ruler's vow, a
        /// retirement) that no queue holds, except the colony's own. Not at Record: the figures an entry mentions are added after it returns.
        /// </summary>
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
                if (e.def.importance < ChronicleImportance.Notable) continue;
                int queued = pendingDigest.IndexOf(e.id);
                if (queued < 0 && !followCandidates.Contains(e.id)) continue;
                if (!Follows.Matches(e, out FollowKey key)) continue;
                if (followDay != today)
                {
                    followDay = today;
                    followLettersToday = 0;
                }
                if (followLettersToday >= Tuning.T.followLettersPerDay) continue; // the digest has it (a silent entry has no other place: the chronicle tab)
                followLettersToday++;
                if (queued >= 0) pendingDigest.RemoveAt(queued);
                Find.LetterStack.ReceiveLetter("LW_FollowLetterLabel".Translate(key.label), e.text, e.def.letterDef ?? LetterDefOf.NeutralEvent, new LookTargets(e.Target));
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
            if (pendingDigest.Count == 0) return;
            var news = new List<ChronicleEntry>(pendingDigest.Count);
            foreach (int id in pendingDigest)
                if (Get(id) is ChronicleEntry e) news.Add(e);
            pendingDigest.Clear();
            if (news.Count == 0) return;
            NewsRelevance.Sort(news, NewsRelevance.Build());
            int max = Tuning.T.digestMaxLines;
            var sb = new StringBuilder("LW_DigestIntro".Translate().Resolve());
            for (int i = 0; i < news.Count && i < max; i++) sb.Append("\n\n• ").Append(news[i].text);
            if (news.Count > max) sb.Append("\n\n").Append("LW_DigestMore".Translate(news.Count - max).Resolve());
            Find.LetterStack.ReceiveLetter("LW_DigestLabel".Translate(), sb.ToString(), LetterDefOf.NeutralEvent, new LookTargets(news[0].Target));
        }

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

        /// <summary>
        /// Ids other records point at: the figures' deeds, the digest queue, the wars', tributaries' and pending revenges' own entries. A prune never
        /// takes them (the entries of the colony's own deeds and the ones not yet delivered or too young are kept by <see cref="Prune"/> itself).
        /// </summary>
        internal HashSet<int> ProtectedIds()
        {
            var ids = new HashSet<int>(pendingDigest);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (Figure f in comp.figures)
                foreach (int deed in f.deeds) ids.Add(deed);
            foreach (War w in comp.wars)
                if (w.chronicleId >= 0) ids.Add(w.chronicleId);
            foreach (TributaryRecord r in comp.tributaries)
                if (r.chronicleId >= 0) ids.Add(r.chronicleId);
            foreach (PendingRevenge r in comp.revenge)
                if (r.causeId >= 0) ids.Add(r.causeId);
            return ids;
        }

        /// <summary>
        /// One class of entries is over its cap: drops the oldest unprotected ones down to three quarters of it (at least one). Protected: what
        /// <see cref="ProtectedIds"/> holds, entries not yet looked at by FollowTick, entries younger than newsProtectDays, and the colony's own
        /// of either class (<see cref="Legends.Renown"/> counts them all). Notable entries go before major ones. The cap is soft: when protection
        /// leaves the class over it, the next prune waits until the class passes what protection holds plus the cap (protection that has since aged out
        /// can let the class grow to about twice the cap before the next prune).
        /// </summary>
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
            if (gone.Count > 0) entries.RemoveAll(e => gone.Contains(e.id));
            Recount();
            int left = minor ? minorCount : MajorCount;
            int retryAbove = left > cap ? kept + cap : 0;
            if (minor) minorRetryAbove = retryAbove;
            else majorRetryAbove = retryAbove;
            Revision++;
        }

        private void Recount()
        {
            minorCount = 0;
            MajorCount = 0;
            foreach (ChronicleEntry e in entries)
                if (e.def.importance == ChronicleImportance.Minor) minorCount++;
                else MajorCount++;
        }

        /// <summary>Takes back every entry recorded after <paramref name="lastId"/> (tests that make the world write history it must not keep): the entries, their digest lines and the counts. A prune cannot be taken back: see <see cref="Snapshot"/>.</summary>
        internal void RollbackAfter(int lastId)
        {
            entries.RemoveAll(e => e.id > lastId);
            pendingDigest.RemoveAll(id => id > lastId);
            followCandidates.RemoveAll(id => id > lastId);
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
            internal int lastDigestTick, minorCount, majorCount, followScannedId, followDay, followLettersToday, minorRetryAbove, majorRetryAbove;
        }

        internal State Snapshot() => new State
        {
            entries = new List<ChronicleEntry>(entries), pending = new List<int>(pendingDigest), candidates = new List<int>(followCandidates), lastDigestTick = lastDigestTick, minorCount = minorCount,
            majorCount = MajorCount, followScannedId = followScannedId, followDay = followDay, followLettersToday = followLettersToday,
            minorRetryAbove = minorRetryAbove, majorRetryAbove = majorRetryAbove,
        };

        internal void Restore(State s)
        {
            entries.Clear(); // in place: pages and layers hold this list
            entries.AddRange(s.entries);
            pendingDigest.Clear();
            pendingDigest.AddRange(s.pending);
            followCandidates.Clear();
            followCandidates.AddRange(s.candidates);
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
            Scribe_Values.Look(ref lastDigestTick, "lastDigestTick", -1);
            Scribe_Values.Look(ref followScannedId, "followScannedId");
            Scribe_Values.Look(ref followDay, "followDay", -1);
            Scribe_Values.Look(ref followLettersToday, "followLettersToday");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) AfterLoad();
        }

        /// <summary>What a loaded log needs: no gaps in the lists, no digest line or follow candidate for an entry that is gone, nothing looked at for follow letters in a save from before them (everything in it is old news: no flood of letters).</summary>
        internal void AfterLoad()
        {
            entries ??= new List<ChronicleEntry>();
            entries.RemoveAll(e => e == null || e.defName == null);
            pendingDigest ??= new List<int>();
            pendingDigest.RemoveAll(id => Get(id) == null);
            followCandidates ??= new List<int>();
            followCandidates.RemoveAll(id => Get(id) == null);
            if (followScannedId == 0 && entries.Count > 0) followScannedId = entries[entries.Count - 1].id;
            Recount();
            Revision++;
        }
    }
}
