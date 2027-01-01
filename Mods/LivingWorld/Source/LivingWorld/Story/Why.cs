using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// What one fact of a Why? record is about (specs/v22.md, part A). A save holds the number, the ids and at most one
    /// name per fact; the words come from Keyed when the player looks. Append only: a saved number must keep its meaning.
    /// </summary>
    public enum WhyKind : byte
    {
        None = 0,
        /// <summary>The ruler had sworn against the other side: a = target faction, b = since (sim tick), v = the goal kind, name = the ruler.</summary>
        Vow = 1,
        /// <summary>Towns claimed: a = the faction holding them, v = how many.</summary>
        Claim = 2,
        /// <summary>A grudge: a = the other faction, b = since (sim tick), v = its amount, name = the reason as it was written.</summary>
        Grudge = 3,
        /// <summary>Strength: a = the other faction, v = own strength over theirs.</summary>
        Strength = 4,
        /// <summary>Goodwill: a = the other faction, v = the goodwill at the moment.</summary>
        Goodwill = 5,
        /// <summary>The colony called for the war.</summary>
        Call = 6,
        /// <summary>A joined war: a = the ally defended.</summary>
        Alliance = 7,
        /// <summary>The chronicle entry that caused it: a = its id.</summary>
        Cause = 8,
        /// <summary>The town it came from: a = its world object id, name = its label at the time.</summary>
        Home = 9,
        /// <summary>Decided at b (game tick), to come v days later.</summary>
        Scheduled = 10,
        /// <summary>Put off v times: a = 1 by a truce, 2 by the storyteller's pacing.</summary>
        Deferred = 11,
        /// <summary>Led by a figure: a = the figure id, name = their name.</summary>
        Avenger = 12,
        /// <summary>A hostage's rescue: name = the hostage.</summary>
        Rescue = 13,
        /// <summary>A tribute that was demanded and not paid.</summary>
        Tribute = 14,
        /// <summary>The storyteller asked for the raid; the world only chose who carried it.</summary>
        Storyteller = 15,
        /// <summary>The ruler's temperament: name = the traits as labelled.</summary>
        Temperament = 16,
        /// <summary>The weaker enemy picked as prey: a = that faction, v = own strength over theirs.</summary>
        Prey = 17,
        /// <summary>A reprisal of the world's whose reasons are not known (scheduled before 0.22, or its entry was lost).</summary>
        NotKept = 18,
    }

    public class WhyFact : IExposable
    {
        public WhyKind kind;
        public int a = -1, b = -1;
        public float v;
        public string name;

        public void ExposeData()
        {
            Scribe_Values.Look(ref kind, "k");
            Scribe_Values.Look(ref a, "a", -1);
            Scribe_Values.Look(ref b, "b", -1);
            Scribe_Values.Look(ref v, "v");
            Scribe_Values.Look(ref name, "n");
        }
    }

    /// <summary>The facts a decision was made on, keyed by the chronicle entry that tells of it. Written in the method that decided, after its roll.</summary>
    public class WhyRecord : IExposable
    {
        /// <summary>The chronicle entry id this answers.</summary>
        public int id = -1;
        /// <summary>SimClock.TicksAbs when it was written (the entry's own tick).</summary>
        public int ticks;
        /// <summary>A party that carries the deed (a war band): its world object id, so the letter of its arrival finds this record. -1 for none.</summary>
        public int link = -1;
        public List<WhyFact> facts = new List<WhyFact>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id", -1);
            Scribe_Values.Look(ref ticks, "t");
            Scribe_Values.Look(ref link, "l", -1);
            Scribe_Collections.Look(ref facts, "f", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                facts ??= new List<WhyFact>();
                facts.RemoveAll(f => f == null);
            }
        }
    }

    /// <summary>A world news letter and the wars told in it that have an answer: one letter, several tellings.</summary>
    public class WhyDigest : IExposable
    {
        /// <summary>The letter's vanilla ID.</summary>
        public int letter = -1;
        /// <summary>The chronicle entry ids, in the order of the letter's lines.</summary>
        public List<int> entries = new List<int>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref letter, "id", -1);
            Scribe_Collections.Look(ref entries, "e", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) entries ??= new List<int>();
        }
    }

    /// <summary>The records and the letters that point at them (vanilla letter ID → chronicle entry id, or a sentinel of <see cref="Why"/>). Saved only when it holds something; gone with the component.</summary>
    public class WhyStore : IExposable
    {
        public List<WhyRecord> records = new List<WhyRecord>();
        public Dictionary<int, int> letters = new Dictionary<int, int>();
        public List<WhyDigest> digests = new List<WhyDigest>();
        /// <summary>Entries older than this tick (SimClock.TicksAbs) were told before the mod could keep reasons: "Not recorded before 0.22". int.MinValue in a world born with it; -1 until the first load.</summary>
        public int since = -1;
        /// <summary>The first id that was free at that first load: of the entries of the very tick, those below it are older too. -1: not known (a save of 0.22.0-rc1).</summary>
        public int sinceId = -1;

        internal bool IsEmpty => records.Count == 0 && letters.Count == 0 && digests.Count == 0 && since == -1;

        public void ExposeData()
        {
            Scribe_Collections.Look(ref records, "records", LookMode.Deep);
            Scribe_Collections.Look(ref letters, "letters", LookMode.Value, LookMode.Value);
            if (Scribe.mode != LoadSaveMode.Saving || digests.Count > 0) Scribe_Collections.Look(ref digests, "digests", LookMode.Deep);
            Scribe_Values.Look(ref since, "since", -1);
            Scribe_Values.Look(ref sinceId, "sinceId", -1);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                records ??= new List<WhyRecord>();
                records.RemoveAll(r => r == null || r.id < 0);
                letters ??= new Dictionary<int, int>();
                digests ??= new List<WhyDigest>();
                digests.RemoveAll(d => d == null || d.letter < 0 || d.entries.Count == 0);
            }
        }
    }

    /// <summary>
    /// The "Why?" button: the reasons of a telling, as the simulation had them when it decided. <see cref="Begin"/> opens a draft
    /// inside the deciding method, the facts are added after its roll (never read by it), and <see cref="WhyDraft.Commit(ChronicleEntry)"/>
    /// keys them to the entry. Nothing is ever worked out later from the state of the day the player asks.
    /// </summary>
    public static class Why
    {
        public const int MaxRecords = 400, MaxLetters = 400, MaxDigests = 100;
        internal const int LiveFacts = 5, HistoryFacts = 2;
        /// <summary>A letter of a storyteller raid: the world had no part in it.</summary>
        internal const int StorytellerLetter = -3;
        /// <summary>A letter of a raid the world sent without a band (vanilla ran it): its reasons were not kept.</summary>
        internal const int WorldNoRecord = -2;
        /// <summary>A letter of a raid the world sent without a band whose cause is known: this minus the chronicle entry it answers.</summary>
        private const int WorldCause = -10;

        /// <summary>The entry kinds that get a record since 0.22; an older telling of one of them says "Not recorded before 0.22".</summary>
        private static readonly HashSet<string> Explained = new HashSet<string>
        {
            "LW_WarDeclared", "LW_JoinedWar", "LW_RulerVow", "LW_RulerNewGoal", "LW_WarBandMarches", "LW_RaidingPartyMarches",
        };

        private static bool Live(out LivingWorldComponent comp)
        {
            comp = LivingWorldComponent.Instance;
            return comp != null && !comp.preparedForRemoval && !LivingWorldMod.PreparingForRemoval;
        }

        internal static WhyStore Store(LivingWorldComponent comp)
        {
            WhyStore s = comp.lw_why ??= new WhyStore();
            // The first load of a world that lived before 0.22: everything told until now had no record.
            if (s.since == -1 && !SimClock.InHistory) (s.since, s.sinceId) = (SimClock.TicksAbs, comp.IdHighWater);
            return s;
        }

        /// <summary>A world was loaded: from now on nothing told is older than its records. Set at the load, not at the first question, or tellings of the time between would answer "Not recorded before 0.22".</summary>
        internal static void Notify_Loaded(LivingWorldComponent comp)
        {
            if (!comp.preparedForRemoval && !LivingWorldMod.PreparingForRemoval) Store(comp);
        }

        /// <summary>A world born with the mod at this version: nothing in it is older than the records.</summary>
        internal static void Notify_NewWorld(LivingWorldComponent comp) => (comp.lw_why ??= new WhyStore()).since = int.MinValue;

        public static WhyDraft Begin() => new WhyDraft();

        public static WhyRecord ForEntry(int entryId)
        {
            if (entryId < 0 || !Live(out LivingWorldComponent comp) || comp.lw_why == null) return null;
            List<WhyRecord> records = comp.lw_why.records;
            for (int i = records.Count - 1; i >= 0; i--)
                if (records[i].id == entryId) return records[i];
            return null;
        }

        /// <summary>The record of the band's deed (its dispatch), or null.</summary>
        internal static WhyRecord ForParty(int partyId)
        {
            if (partyId < 0 || !Live(out LivingWorldComponent comp) || comp.lw_why == null) return null;
            List<WhyRecord> records = comp.lw_why.records;
            for (int i = records.Count - 1; i >= 0; i--)
                if (records[i].link == partyId) return records[i];
            return null;
        }

        public static bool Has(int entryId) => ForEntry(entryId) != null;

        /// <summary>Whether the button has an answer for this telling; asked for every visible row, so no words are made here.</summary>
        public static bool HasAnswer(ChronicleEntry e) =>
            e != null && Live(out LivingWorldComponent comp) && (ForEntry(e.id) != null || ToldBefore(comp, e));

        private static bool ToldBefore(LivingWorldComponent comp, ChronicleEntry e)
        {
            WhyStore s = Store(comp);
            return s.since != int.MinValue && (e.ticksAbs < s.since || e.ticksAbs == s.since && e.id < s.sinceId) && Explained.Contains(e.defName);
        }

        /// <summary>A letter sent before 0.22 has no link. It holds the words of its telling, at most with a home ending behind them (<see cref="Roots.Display"/>). Null for any other letter.</summary>
        private static ChronicleEntry ToldBefore(LivingWorldComponent comp, Letter letter)
        {
            if (comp.lw_why.since == int.MinValue || comp.chronicle == null || letter is not StandardLetter told || told.Text.RawText is not { Length: > 0 } text) return null;
            List<ChronicleEntry> entries = comp.chronicle.entries;
            for (int i = entries.Count - 1; i >= 0; i--)
                if (!entries[i].text.NullOrEmpty() && ToldBefore(comp, entries[i]) && text.StartsWith(entries[i].text.CapitalizeFirst(), System.StringComparison.Ordinal)) return entries[i];
            return null;
        }

        /// <summary>What the button answers for this telling: the record's lines, "Not recorded before 0.22" for an older telling of an explained kind, null when there is no button.</summary>
        public static string Answer(ChronicleEntry e)
        {
            if (e == null || !Live(out LivingWorldComponent comp)) return null;
            WhyRecord r = ForEntry(e.id);
            if (r != null) return Text(comp, r, e);
            return ToldBefore(comp, e) ? "LW_Why_NotRecorded".Translate().Resolve() : null;
        }

        /// <summary>What the button answers on a letter, or null when the letter gets none.</summary>
        public static string Answer(Letter letter)
        {
            if (letter == null || !Live(out LivingWorldComponent comp) || comp.lw_why == null) return null;
            if (!comp.lw_why.letters.TryGetValue(letter.ID, out int key)) return Answer(ToldBefore(comp, letter));
            if (key == StorytellerLetter) return "LW_Why_Storyteller".Translate().Resolve();
            if (key == WorldNoRecord) return "LW_Why_WorldNoRecord".Translate().Resolve();
            if (key <= WorldCause) return Text(comp, new WhyRecord { facts = { new WhyFact { kind = WhyKind.Cause, a = WorldCause - key } } }, null);
            return key >= 0 ? Answer(comp.chronicle?.Get(key)) : null;
        }

        /// <summary>The letter tells of the entry: its Why? is the entry's.</summary>
        internal static void LinkLetter(Letter letter, int entryId)
        {
            if (letter == null || entryId < 0 || SimClock.InHistory || !Live(out LivingWorldComponent comp)) return;
            Note(Store(comp), letter.ID, entryId);
        }

        /// <summary>The world news letter shows this line: a war that has an answer gets its own choice on the letter.</summary>
        internal static bool AsksInDigest(ChronicleEntry e) => (e?.def == LWChronicleDefOf.LW_WarDeclared || e?.def == LWChronicleDefOf.LW_JoinedWar) && HasAnswer(e);

        /// <summary>The world news letter tells of these wars (the lines it shows, not those it only counts).</summary>
        internal static void LinkDigest(Letter letter, List<int> entryIds)
        {
            if (letter == null || entryIds == null || entryIds.Count == 0 || !Live(out LivingWorldComponent comp)) return;
            List<WhyDigest> digests = Store(comp).digests;
            digests.Add(new WhyDigest { letter = letter.ID, entries = entryIds });
            if (digests.Count > MaxDigests) digests.RemoveRange(0, digests.Count - MaxDigests);
        }

        /// <summary>The wars a world news letter can answer for, in the order of its lines; null for any other letter.</summary>
        internal static List<ChronicleEntry> DigestEntries(Letter letter)
        {
            if (letter == null || !Live(out LivingWorldComponent comp) || comp.lw_why?.digests.Find(d => d.letter == letter.ID) is not WhyDigest digest) return null;
            var told = new List<ChronicleEntry>(digest.entries.Count);
            foreach (int id in digest.entries)
                if (comp.chronicle?.Get(id) is ChronicleEntry e && HasAnswer(e)) told.Add(e);
            return told;
        }

        /// <summary>What a component of the storyteller asked for and is being tried now, the exact parms; null outside of it (<see cref="Patch_Storyteller_TryFire_Why"/>).</summary>
        internal static IncidentParms storytellerAsks;

        /// <summary>The storyteller itself asked for this raid. Vanilla's detection raids and quest reinforcements, and other mods, call the worker directly with nothing on the parms that tells them apart: those are nobody's here.</summary>
        internal static bool StorytellerAsked(IncidentParms parms) => parms != null && ReferenceEquals(parms, storytellerAsks);

        /// <summary>The letter of the vanilla raid that just ran (sent since index <paramref name="firstIndex"/> of the letter stack): a storyteller raid, or a raid of the world's that no band carried, with the chronicle entry it answers (<paramref name="cause"/>, -1: not known). Any other caller's raid (forced, a quest's, a caravan's detection, another mod's) gets no answer.</summary>
        internal static void NoteRaidLetters(int firstIndex, IncidentParms parms, int cause = -1)
        {
            if (parms == null || parms.quest != null || parms.forced || !Live(out LivingWorldComponent comp)) return;
            bool world = !parms.questTag.NullOrEmpty() && parms.questTag.StartsWith(Revenge.QuestTag, System.StringComparison.Ordinal);
            if (!world && (!parms.questTag.NullOrEmpty() || !StorytellerAsked(parms))) return; // another caller's raid: not ours to explain
            if (RaidLetter(firstIndex, parms) is Letter l) Note(Store(comp), l.ID, !world ? StorytellerLetter : cause >= 0 ? WorldCause - cause : WorldNoRecord);
        }

        /// <summary>The raid letter a war band's arrival just sent points at the record of its dispatch.</summary>
        internal static void LinkBandLetters(int firstIndex, int partyId, IncidentParms parms)
        {
            if (ForParty(partyId) is not WhyRecord r || !Live(out LivingWorldComponent comp)) return;
            if (RaidLetter(firstIndex, parms) is Letter l) Note(Store(comp), l.ID, r.id);
        }

        /// <summary>The raid's own letter: the first new one of its faction and kind. Other letters sent meanwhile (a relative among the raiders, another mod's) are not about the raid's reasons.</summary>
        private static Letter RaidLetter(int firstIndex, IncidentParms parms)
        {
            List<Letter> letters = Find.LetterStack?.LettersListForReading;
            if (letters == null || parms?.faction == null) return null;
            LetterDef def = parms.customLetterDef ?? LetterDefOf.ThreatBig;
            for (int i = Mathf.Max(0, firstIndex); i < letters.Count; i++)
                if (letters[i] is StandardLetter l && l.def == def && l.relatedFaction == parms.faction) return l;
            return null;
        }

        private static void Note(WhyStore s, int letterId, int key)
        {
            s.letters[letterId] = key;
            if (s.letters.Count <= MaxLetters) return;
            var ids = new List<int>(s.letters.Keys);
            ids.Sort();
            for (int i = 0; i < ids.Count - MaxLetters; i++) s.letters.Remove(ids[i]);
        }

        internal static WhyRecord Add(LivingWorldComponent comp, WhyRecord r)
        {
            WhyStore s = Store(comp);
            s.records.RemoveAll(x => x.id == r.id);
            s.records.Add(r);
            if (s.records.Count > MaxRecords) s.records.RemoveRange(0, s.records.Count - MaxRecords);
            return r;
        }

        /// <summary>The chronicle dropped these entries: their records go with them.</summary>
        internal static void Notify_Pruned(HashSet<int> gone)
        {
            if (gone == null || gone.Count == 0 || !Live(out LivingWorldComponent comp) || comp.lw_why == null) return;
            comp.lw_why.records.RemoveAll(r => gone.Contains(r.id));
            Forget(comp.lw_why, gone);
        }

        /// <summary>The past moved to the landing's clock (<see cref="LandingSettle"/>): a record keeps the tick of its entry. The facts' own moments are game ticks and stay.</summary>
        internal static void MoveDates(LivingWorldComponent comp, int shift)
        {
            if (comp.lw_why == null) return;
            foreach (WhyRecord r in comp.lw_why.records) r.ticks += shift;
            if (comp.lw_why.since != -1 && comp.lw_why.since != int.MinValue) comp.lw_why.since += shift;
        }

        /// <summary>Tests took back the entries after <paramref name="lastId"/>: their records too.</summary>
        internal static void RollbackAfter(int lastId)
        {
            if (!Live(out LivingWorldComponent comp) || comp.lw_why == null) return;
            var gone = new HashSet<int>();
            foreach (WhyRecord r in comp.lw_why.records)
                if (r.id > lastId) gone.Add(r.id);
            comp.lw_why.records.RemoveAll(r => r.id > lastId);
            Forget(comp.lw_why, gone);
        }

        private static void Forget(WhyStore s, HashSet<int> gone)
        {
            if (gone.Count == 0) return;
            foreach (WhyDigest d in s.digests) d.entries.RemoveAll(gone.Contains);
            s.digests.RemoveAll(d => d.entries.Count == 0);
            if (s.letters.Count == 0) return;
            var letters = new List<int>();
            foreach (KeyValuePair<int, int> kv in s.letters)
                if (gone.Contains(kv.Value)) letters.Add(kv.Key);
            foreach (int id in letters) s.letters.Remove(id);
        }

        /// <summary>After a load: a record whose entry is gone goes too (the chronicle culled it in a session that did not tell us).</summary>
        internal static void Cull(LivingWorldComponent comp)
        {
            if (comp?.lw_why == null || comp.chronicle == null) return;
            var gone = new HashSet<int>();
            foreach (WhyRecord r in comp.lw_why.records)
                if (comp.chronicle.Get(r.id) == null) gone.Add(r.id);
            if (gone.Count == 0) return;
            comp.lw_why.records.RemoveAll(r => gone.Contains(r.id));
            Forget(comp.lw_why, gone);
        }

        /// <summary>The record's lines, one fact each, in the order they were written (weight first). Words are made here and nowhere else. Plain text: the game colours spans of time by itself, and a line may stand inside a coloured letter.</summary>
        public static string Text(LivingWorldComponent comp, WhyRecord r, ChronicleEntry e)
        {
            var lines = new List<string>();
            foreach (WhyFact f in r.facts)
                if (Line(comp, f, e) is string line) lines.Add(line);
            return lines.Count == 0 ? "LW_Why_NotRecorded".Translate().Resolve() : string.Join("\n", lines).StripTags();
        }

        private static string FactionName(LivingWorldComponent comp, int id) => comp.FactionById(id)?.Name ?? "LW_Why_GonePeople".Translate().Resolve();

        /// <summary>How deep a grudge is, in words: its points mean nothing to a player. One declared war is 30, a town destroyed or taken 50.</summary>
        internal static string GrudgeWord(float amount) =>
            (amount < 20f ? "LW_Why_GrudgeSlight" : amount < 40f ? "LW_Why_GrudgePlain" : amount < 80f ? "LW_Why_GrudgeStrong" : "LW_Why_GrudgeBitter").Translate().Resolve();

        /// <summary>The goodwill in a word; the game's own marks for an enemy and an ally are -75 and 75.</summary>
        internal static string GoodwillWord(float goodwill) =>
            (goodwill <= -75f ? "LW_Why_GoodwillHostile" : goodwill <= -25f ? "LW_Why_GoodwillCold" : goodwill < 25f ? "LW_Why_GoodwillNeutral" : goodwill < 75f ? "LW_Why_GoodwillWarm" : "LW_Why_GoodwillAlly").Translate().Resolve();

        /// <summary>"2.4", from ten up without the decimal.</summary>
        private static string Ratio(float v) => v.ToString(v < 9.95f ? "0.0" : "0");

        private static string Line(LivingWorldComponent comp, WhyFact f, ChronicleEntry e)
        {
            string self = FactionName(comp, e?.factionA ?? -1);
            switch (f.kind)
            {
                case WhyKind.Vow:
                    return ((RulerGoalKind)(byte)f.v == RulerGoalKind.Avenge ? "LW_Why_VowAvenge" : "LW_Why_VowConquer")
                        .Translate((f.name ?? "?").Named("RULER"), self.Named("A"), FactionName(comp, f.a).Named("B"), FactionProfile.DateAt(f.b).Named("DATE")).Resolve();
                case WhyKind.Claim:
                    return "LW_Why_Claim".Translate(self.Named("A"), CountLabel.Of("LW_Why_Towns", Mathf.RoundToInt(f.v)).Named("TOWNS"), FactionName(comp, f.a).Named("B")).Resolve();
                case WhyKind.Grudge:
                    return (f.name.NullOrEmpty() ? "LW_Why_Grudge" : f.name == "LW_Grudge_DeclaredWar".Translate().Resolve() ? "LW_Why_GrudgeWar"
                            : Diplomacy.IsThirdPersonReason(f.name) ? "LW_Why_GrudgeDeed" : "LW_Why_GrudgeReason")
                        .Translate(self.Named("A"), FactionName(comp, f.a).Named("B"), GrudgeWord(f.v).Named("GRUDGE"), FactionProfile.DateAt(f.b).Named("DATE"), (f.name ?? "").Named("REASON")).Resolve();
                case WhyKind.Strength:
                    float over = f.v >= 1f ? f.v : 1f / Mathf.Max(0.01f, f.v);
                    if (over < 1.05f) return "LW_Why_Even".Translate(self.Named("A"), FactionName(comp, f.a).Named("B")).Resolve();
                    return f.v >= 1f
                        ? "LW_Why_Stronger".Translate(self.Named("A"), Ratio(over).Named("RATIO")).Resolve()
                        : "LW_Why_Stronger".Translate(FactionName(comp, f.a).Named("A"), Ratio(over).Named("RATIO")).Resolve();
                case WhyKind.Goodwill:
                    return "LW_Why_Goodwill".Translate(self.Named("A"), FactionName(comp, f.a).Named("B"), Mathf.RoundToInt(f.v).Named("GOODWILL"), GoodwillWord(f.v).Named("WORD")).Resolve();
                case WhyKind.Call:
                    return "LW_Why_Call".Translate(self.Named("A")).Resolve();
                case WhyKind.Alliance:
                    return "LW_Why_Alliance".Translate(self.Named("A"), FactionName(comp, f.a).Named("FRIEND")).Resolve();
                case WhyKind.Cause:
                    return comp.chronicle?.Get(f.a) is ChronicleEntry cause
                        ? "LW_Why_Cause".Translate(cause.DateString.Named("DATE"), (cause.text ?? "").Named("TEXT")).Resolve()
                        : "LW_Why_CauseGone".Translate().Resolve();
                case WhyKind.Home:
                    return "LW_Why_Home".Translate((f.name ?? "?").Named("TOWN")).Resolve();
                case WhyKind.Scheduled:
                    return "LW_Why_Scheduled".Translate(FactionProfile.DateAt(f.b).Named("DATE"), CountLabel.Of("LW_Why_Days", Mathf.RoundToInt(f.v)).Named("DAYS")).Resolve();
                case WhyKind.Deferred:
                    return (f.a == 1 ? "LW_Why_DeferredTruce" : "LW_Why_DeferredPacing").Translate(CountLabel.Of("LW_Why_Times", Mathf.RoundToInt(f.v)).Named("TIMES")).Resolve();
                case WhyKind.Avenger:
                    return "LW_Why_Avenger".Translate((f.name ?? "?").Named("NAME")).Resolve();
                case WhyKind.Rescue:
                    return "LW_Why_Rescue".Translate((f.name ?? "?").Named("NAME")).Resolve();
                case WhyKind.Tribute:
                    return "LW_Why_Tribute".Translate().Resolve();
                case WhyKind.Storyteller:
                    return "LW_Why_StorytellerBand".Translate().Resolve();
                case WhyKind.NotKept:
                    return "LW_Why_NotKept".Translate().Resolve();
                case WhyKind.Temperament:
                    return "LW_Why_Temperament".Translate((f.name ?? "?").Named("TRAITS")).Resolve();
                case WhyKind.Prey:
                    return "LW_Why_Prey".Translate(self.Named("A"), FactionName(comp, f.a).Named("B"), Ratio(f.v).Named("RATIO")).Resolve();
                default:
                    return "LW_Why_NotRecordedFact".Translate().Resolve(); // a kind this version does not know (a newer save)
            }
        }
    }

    /// <summary>Marks the parms a storyteller's component asked for while they are tried (<see cref="Why.StorytellerAsked"/>). A quest's incident and a queued one (another mod's, our own reprisals) have no such component. First, and with a finalizer: another prefix may take the incident over, and a try may throw or nest.</summary>
    [HarmonyPatch(typeof(Storyteller), nameof(Storyteller.TryFire))]
    internal static class Patch_Storyteller_TryFire_Why
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(FiringIncident fi, out IncidentParms __state)
        {
            __state = Why.storytellerAsks;
            Why.storytellerAsks = fi?.source != null && fi.sourceQuestPart == null ? fi.parms : null;
        }

        private static void Finalizer(IncidentParms __state) => Why.storytellerAsks = __state;
    }

    /// <summary>The facts of one decision while it is made; <see cref="Commit(ChronicleEntry)"/> keys them to the entry that tells of it. A draft that is never committed is simply dropped.</summary>
    public sealed class WhyDraft
    {
        private readonly List<WhyFact> facts = new List<WhyFact>();
        private readonly int max = SimClock.InHistory ? Why.HistoryFacts : Why.LiveFacts;
        /// <summary>A party that carries the deed (its world object id), so its arrival letter finds the record.</summary>
        internal int link = -1;

        internal IReadOnlyList<WhyFact> Facts => facts;

        /// <summary>Adds a fact; past the cap (five live, two in history) the later ones are dropped, so add them in order of weight.</summary>
        public WhyDraft Add(WhyKind kind, int a = -1, int b = -1, float v = 0f, string name = null)
        {
            if (facts.Count < max) facts.Add(new WhyFact { kind = kind, a = a, b = b, v = v, name = name });
            return this;
        }

        public WhyRecord Commit(ChronicleEntry e)
        {
            if (e == null || facts.Count == 0) return null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || comp.preparedForRemoval) return null;
            int now = SimClock.TicksAbs;
            // The rule of the feature: a record is written in the tick of its entry, by the method that decided, never later.
            if (e.ticksAbs != now && Testing.AutoTest.Active) LWLog.Error($"why: a record for entry {e.id} ({e.defName}) written at {now}, the entry is of {e.ticksAbs}");
            return Why.Add(comp, new WhyRecord { id = e.id, ticks = now, link = link, facts = new List<WhyFact>(facts) });
        }
    }
}
