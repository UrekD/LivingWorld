using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The Why? button, slice A1 (specs/v22.md). Plan "why": a war declared on real factions with a known vow and grudge gets a record with
    /// those facts and numbers; the ruler's goal pick and a vendetta's schedule keep theirs; a letter linked to the entry offers the button and
    /// a storyteller raid's letter answers that the world had no part; an older telling says "Not recorded"; the record goes with its entry;
    /// writing and reading draws nothing from Rand; the records survive the save and reload. A fixture that cannot be met is a loud SKIP.
    /// </summary>
    internal static partial class WhyChecks
    {
        private static readonly List<string> problems = new();
        private static int cases, skipped;
        private static string beforeSave;
        private static int warEntryId = -1;
        private static readonly FieldInfo RandIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly Regex Nested = new(@"<color[^>]*>[^<]*<color", RegexOptions.IgnoreCase);

        internal static void Register()
        {
            if (AutoTest.Plan != "why") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(() => beforeSave = Why.ForEntry(warEntryId) is WhyRecord r ? Why.Text(LivingWorldComponent.Instance, r, LivingWorldComponent.Instance.chronicle.Get(warEntryId)) : null);
            AutoTest.BeforeSave.Add(StageRetaliation);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.AfterReload.Add(Retaliation);
            AutoTest.AfterSecondLoad.Add(ReadLimits);
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(bool ok, string message)
        {
            cases++;
            if (!ok) problems.Add("why: " + message);
        }

        private static bool Precondition(bool ok, string what)
        {
            if (ok) return true;
            skipped++;
            Log.Message("[LivingWorld:test] why: SKIPPED " + what);
            problems.Add("why: SKIPPED (required): " + what);
            return false;
        }

        private static IEnumerable<string> Finish()
        {
            RetaliationRead();
            Expect(limitsReloaded, "the explanation limits save never reloaded");
            Log.Message($"[LivingWorld:test] why: {cases} cases, {skipped} skipped, {problems.Count} problems");
            if (cases < 30) problems.Add($"why: only {cases} cases ran");
            return problems;
        }

        private static readonly AccessTools.FieldRef<DiaOption, string> OptionText = AccessTools.FieldRefAccess<DiaOption, string>("text");

        private static readonly AccessTools.FieldRef<DiaNode, TaggedString> NodeText = AccessTools.FieldRefAccess<DiaNode, TaggedString>("text");

        private static bool Offers(StandardLetter letter) => letter.Choices.Any(o => OptionText(o) == "LW_Why_Button".Translate().Resolve());

        private static object Draws() => RandIterations?.GetValue(null);

        private static void Run()
        {
            var comp = LivingWorldComponent.Instance;
            try
            {
                Declaration(comp);
                Cards(comp);
                Letters(comp);
                Digest(comp);
                Callers(comp);
                NotRecorded(comp);
                Goal(comp);
                Conquest(comp);
                Vendetta(comp);
                Culling(comp);
                FirstLoad(comp);
                Landing();
            }
            catch (System.Exception e)
            {
                problems.Add("why: threw " + e);
            }
        }

        private static (FactionState agg, FactionState def) Pair(LivingWorldComponent comp)
        {
            var live = comp.factionStates.Where(s => s.faction is { defeated: false } f && Diplomacy.Diplomatic(f) && s.settlements.Count > 0 && !Tributaries.IsClient(f)).ToList();
            foreach (FactionState a in live.Where(s => s.faction.leader?.thingIDNumber == s.rulerThingId)) // a ruler who can have sworn: no heir of this very day
                foreach (FactionState b in live)
                    if (a != b && !Diplomacy.BornEnemy(a.faction, b.faction) && !a.faction.HostileTo(b.faction) && comp.wars.All(w => !w.Active || !w.Between(a.factionId, b.factionId)))
                        return (a, b);
            return default;
        }

        /// <summary>A real declaration: the record holds the vow, the grudge with its amount and written reason, the strength ratio and the goodwill of the moment.</summary>
        private static void Declaration(LivingWorldComponent comp)
        {
            var (agg, def) = Pair(comp);
            if (!Precondition(agg != null && agg.faction.leader != null, "two live diplomatic factions at peace, the aggressor with a leader")) return;
            const string reason = "plundered Ford";
            agg.goal = RulerGoalKind.Avenge;
            agg.goalTargetId = def.factionId;
            agg.goalSince = SimClock.Now - 10 * GenDate.TicksPerDay;
            Diplomacy.AddGrudge(agg, def.faction, 48f, reason);
            Grievance g = agg.grievances.Find(x => x.otherFactionId == def.factionId);
            int goodwill = agg.faction.GoodwillWith(def.faction);
            float ratio = (agg.strength + 1f) / (def.strength + 1f);
            object draws = Draws();
            WhyDraft pure = Diplomacy.ExplainWar(comp, agg.faction, def.faction, WarCauseKind.Ordinary);
            Expect(Equals(draws, Draws()), "ExplainWar drew from Rand");
            Expect(pure.Facts.Count >= 4 && pure.Facts[0].kind == WhyKind.Vow && pure.Facts[1].kind == WhyKind.Grudge, $"facts in order of weight: {string.Join(",", pure.Facts.Select(f => f.kind))}");
            War w = Diplomacy.DeclareWar(comp, agg.faction, def.faction, "Why fixture cause");
            if (!Precondition(w != null && w.chronicleId >= 0, "the declaration went through")) return;
            warEntryId = w.chronicleId;
            ChronicleEntry entry = comp.chronicle.Get(w.chronicleId);
            WhyRecord r = Why.ForEntry(w.chronicleId);
            Expect(r != null, "no record for the declaration");
            if (r == null || entry == null) return;
            Expect(r.ticks == entry.ticksAbs, "the record's tick is not the entry's");
            WhyFact vow = r.facts.Find(f => f.kind == WhyKind.Vow);
            Expect(vow != null && vow.a == def.factionId && vow.name == Rulers.DisplayName(agg.faction.leader) && (RulerGoalKind)(byte)vow.v == RulerGoalKind.Avenge, "the vow fact");
            WhyFact grudge = r.facts.Find(f => f.kind == WhyKind.Grudge);
            Expect(grudge != null && grudge.a == def.factionId && Mathf.Abs(grudge.v - g.amount) <= 0.01f && grudge.name == reason && grudge.b == g.sinceTicks, "the grudge fact with the amount and the written reason");
            WhyFact strength = r.facts.Find(f => f.kind == WhyKind.Strength);
            Expect(strength != null && Mathf.Abs(strength.v - ratio) <= 0.001f, "the strength fact");
            WhyFact gw = r.facts.Find(f => f.kind == WhyKind.Goodwill);
            Expect(gw != null && Mathf.RoundToInt(gw.v) == goodwill, $"the goodwill before the declaration ({gw?.v} vs {goodwill})");
            Expect(r.facts.Count <= 5, "more than five facts");
            draws = Draws();
            string text = Why.Text(comp, r, entry);
            Expect(Equals(draws, Draws()), "reading the record drew from Rand");
            string[] lines = text.Split('\n');
            Expect(lines.Length == r.facts.Count, "one line per fact");
            Expect(text.Contains(agg.faction.Name) && text.Contains(def.faction.Name), "the lines name both peoples");
            Expect(text.Contains(Why.GrudgeWord(g.amount)) && text.Contains(reason) && !text.Contains("points"), "the grudge line says how deep it is and the latest reason, without points: " + text);
            Expect(new[] { 10f, 30f, 48f, 90f }.Select(Why.GrudgeWord).Distinct().Count() == 4, "the four depths of a grudge read alike");
            Expect(Regex.IsMatch(text, @"\d+(\.\d)? to 1|evenly matched"), "the strength line reads as a ratio to 1: " + text);
            string Strength(float v) => Why.Text(comp, new WhyRecord { facts = { new WhyFact { kind = WhyKind.Strength, a = def.factionId, v = v } } }, entry);
            Expect(Strength(1.02f).Contains("evenly") && Strength(0.99f).Contains("evenly") && Strength(2.44f).Contains("2.4 to 1") && Strength(0.05f).Contains("20 to 1") && Strength(0.05f).Contains(def.faction.Name),
                $"the strength in words: {Strength(1.02f)} {Strength(0.99f)} {Strength(2.44f)} {Strength(0.05f)}");
            Expect(!Nested.IsMatch(text), "a colour tag inside a colour tag: " + text);
            Expect(lines.All(l => l.Trim().Length > 0 && l.EndsWith(".")), "every line is a sentence: " + text);
            // Told once: the head without the cause, the latest deed as a plain sentence, the goodwill in a word.
            string head = Dialog_Why.Head(entry);
            Expect(head == "LW_Why_HeadWar".Translate(agg.faction.Name.Named("A"), def.faction.Name.Named("B")).Resolve() && !head.Contains("Why fixture cause"), "the head of the window repeats the reasons: " + head);
            Expect(text.Contains($"Most recently, {def.faction.Name} {reason}.") && !text.Contains("\""), "the latest deed is quoted: " + text);
            Expect(text.Contains($"was {Why.GoodwillWord(goodwill)}, at {goodwill} on a scale"), "the goodwill has no word: " + text);
            Expect(new[] { -100f, -75f, -74f, -24f, 13f, 25f, 75f }.Select(Why.GoodwillWord).SequenceEqual(new[] { "hostile", "hostile", "cold", "neutral", "neutral", "warm", "that of an ally" }), "the words of the goodwill");
            string Latest(string written) => Why.Text(comp, new WhyRecord { facts = { new WhyFact { kind = WhyKind.Grudge, a = def.factionId, v = 48f, b = g.sinceTicks, name = written } } }, entry);
            Expect(Latest("LW_Grudge_DeclaredWar".Translate().Resolve()).EndsWith($"Most recently, {def.faction.Name} declared war on {agg.faction.Name}."), "a war as the latest reason: " + Latest("LW_Grudge_DeclaredWar".Translate().Resolve()));
            Expect(Latest("took our kin").Contains($"in the words of {agg.faction.Name}, was \"took our kin\"."), "any other reason: " + Latest("took our kin"));
            // The declaration's own sentence names the enemy once; a cause of any other kind stays as it is.
            string enemy = def.faction.Name;
            Expect(Diplomacy.ToldCause("LW_WarCause_GrudgeBecause".Translate(enemy, reason).Resolve(), enemy) == "an old grudge; most recently, they " + reason
                && Diplomacy.ToldCause("LW_WarCause_Grudge".Translate(enemy).Resolve(), enemy) == "an old grudge" && Diplomacy.ToldCause("hunger for land", enemy) == "hunger for land" && Diplomacy.ToldCause(null, enemy) == null,
                "the cause in the declaration: " + Diplomacy.ToldCause("LW_WarCause_GrudgeBecause".Translate(enemy, reason).Resolve(), enemy));
            Expect(Why.Answer(entry) == text, "the button's answer is the record's text");
            // A joined war, when an ally came: its own entry has the alliance fact.
            foreach (ChronicleEntry joined in comp.chronicle.entries.Where(e => e.defName == "LW_JoinedWar" && e.causeId == w.chronicleId))
                Expect(Why.ForEntry(joined.id)?.facts.Exists(f => f.kind == WhyKind.Alliance && f.a == def.factionId) == true, "the joined war's record");
            Log.Message("[LivingWorld:test] why: declaration answer:\n" + text);
        }

        /// <summary>The first load of an older world, and a telling in its very tick: what lay there before has no record and says so, the new one has none to miss. The mark holds over a save, and one of 0.22.0-rc1 without it reads as it did.</summary>
        private static void FirstLoad(LivingWorldComponent comp)
        {
            WhyStore kept = comp.lw_why;
            int lastId = comp.chronicle.entries[^1].id;
            Faction x = comp.FactionById(comp.chronicle.Get(warEntryId)?.factionA ?? -1), y = comp.FactionById(comp.chronicle.Get(warEntryId)?.factionB ?? -1);
            if (!Precondition(x != null && y != null, "first load: the two peoples of the declaration")) return;
            string file = System.IO.Path.Combine(GenFilePaths.SaveDataFolderPath, "lw-why-since.xml");
            try
            {
                comp.lw_why = null;
                ChronicleEntry Declared(string text) => comp.chronicle.Record(LWChronicleDefOf.LW_WarDeclared, "Why fixture: " + text, x, y);
                ChronicleEntry old = Declared("before the load");
                Why.Notify_Loaded(comp);
                ChronicleEntry fresh = Declared("after the load");
                string none = "LW_Why_NotRecorded".Translate().Resolve();
                void Both(string when) => Expect(old.ticksAbs == fresh.ticksAbs && Why.HasAnswer(old) && Why.Answer(old) == none && !Why.HasAnswer(fresh) && Why.Answer(fresh) == null,
                    $"{when}: the old telling answers '{Why.Answer(old)}', the new one of the same tick '{Why.Answer(fresh)}'");
                Both("at the first load");
                // A letter of 0.21 has no link to its entry, only its words.
                StandardLetter Unlinked(string text) => (StandardLetter)LetterMaker.MakeLetter(old.def.LabelCap, text, LetterDefOf.NeutralEvent);
                StandardLetter before = Unlinked(old.text), after = Unlinked(fresh.text), news = Unlinked("World news:\n\n• " + old.text);
                Expect(Offers(before) && Why.Answer(before) == none && Offers(Unlinked(old.text + " Home.")), $"the letter of the old telling answers '{Why.Answer(before)}'");
                Expect(!Offers(after) && !Offers(news), "a letter that is not the old telling's has the button");
                WhyStore store = comp.lw_why;
                Scribe.saver.InitSaving(file, "why");
                Scribe_Deep.Look(ref store, "store");
                Scribe.saver.FinalizeSaving();
                store = null;
                Scribe.loader.InitLoading(file);
                Scribe_Deep.Look(ref store, "store");
                Scribe.loader.FinalizeLoading();
                comp.lw_why = store;
                Why.Notify_Loaded(comp);
                Both("after a save");
                store.sinceId = -1;
                Expect(!Why.HasAnswer(old) && !Why.HasAnswer(fresh), "a save of 0.22.0-rc1, which did not keep the mark, reads otherwise than before");
            }
            finally
            {
                comp.lw_why = kept;
                comp.chronicle.RollbackAfter(lastId);
                System.IO.File.Delete(file);
            }
        }

        private static int joinScans;

        private static void CountJoinScan() => joinScans++;

        /// <summary>The Wars page asks for its cards on every draw: the declared war has its entry, an ally's war under the same declaration has none, and neither scans the chronicle.</summary>
        private static void Cards(LivingWorldComponent comp)
        {
            War war = comp.wars.Find(w => w.chronicleId == warEntryId && FactionProfile.FindJoinEntry(comp, w) == null);
            Faction ally = war == null ? null : comp.factionStates.Select(s => s.faction).FirstOrDefault(f => f != null && f.loadID != war.factionA && f.loadID != war.factionB);
            if (!Precondition(ally != null, "the declared war and a third people")) return;
            var joined = new War { id = int.MaxValue, factionA = ally.loadID, factionB = war.factionA, nameA = ally.Name, nameB = war.nameA, startTicks = war.startTicks, cause = "", causeKind = WarCauseKind.Alliance, chronicleId = warEntryId };
            var titles = new Dictionary<War, string>();
            var over = new War { nameA = war.nameA, nameB = war.nameB, cause = "", ended = true, startTicks = SimClock.Now - 100, endTicks = SimClock.Now };
            string fresh = Page_Wars.WarMetadata(war, titles), brief = Page_Wars.WarMetadata(over, titles);
            Expect(fresh.Contains(" · since today · ") && brief.Contains(" · lasted less than a day · "), $"a war of a few hours reads '{fresh}' and '{brief}'");
            Expect(new War { startTicks = SimClock.Now - GenDate.TicksPerDay }.BeganToday == false, "a war of a full day reads as begun today");
            var harmony = new Harmony("livingworld.test.whycards");
            MethodInfo scan = AccessTools.Method(typeof(FactionProfile), nameof(FactionProfile.FindJoinEntry));
            harmony.Patch(scan, prefix: new HarmonyMethod(typeof(WhyChecks), nameof(CountJoinScan)));
            comp.wars.Add(joined);
            try
            {
                FactionProfile.FindJoinEntry(comp, war);
                if (!Precondition(joinScans > 0, "the scans are counted")) return;
                joinScans = 0;
                Expect(Page_Wars.DeclaredWithReasons(comp, war)?.id == warEntryId, "the declared war's card has no Why?");
                Expect(Page_Wars.DeclaredWithReasons(comp, joined) == null, "an ally's war shows the declaration's Why? as its own");
                Expect(joinScans == 0, $"two cards scanned the chronicle and the wars {joinScans} times in one draw");
            }
            finally
            {
                comp.wars.Remove(joined);
                harmony.Unpatch(scan, HarmonyPatchType.Prefix, harmony.Id);
            }
        }

        /// <summary>A letter linked to the entry offers Why?; a storyteller raid's letter answers the one line; a tagged raid without a band says the reasons were not kept.</summary>
        private static void Letters(LivingWorldComponent comp)
        {
            if (!Precondition(warEntryId >= 0, "the declaration case ran")) return;
            var letter = (StandardLetter)LetterMaker.MakeLetter("Why fixture", "Why fixture letter", LetterDefOf.NeutralEvent);
            Find.LetterStack.ReceiveLetter(letter);
            Expect(!Offers(letter), "an unlinked letter has the button");
            Why.LinkLetter(letter, warEntryId);
            Expect(Offers(letter), "a linked letter has no button");
            Expect(Why.Answer(letter) == Why.Answer(comp.chronicle.Get(warEntryId)), "the letter's answer is the entry's");
            List<string> choices = letter.Choices.Select(o => OptionText(o)).ToList();
            Expect(choices[^1] == "Close".Translate().Resolve() && choices.Count(c => c == choices[^1]) == 1 && choices[^2] == "LW_Why_Button".Translate().Resolve(), "Close is not the last choice, below Why?: " + string.Join(" | ", choices));
            DiaNode node = Patch_StandardLetter_Choices_Why.Option(letter).link;
            node.options[^1].action();
            Expect(!Find.LetterStack.LettersListForReading.Contains(letter), "Close on the answer leaves the letter lying");

            Faction raiders = comp.FactionById(comp.chronicle.Get(warEntryId).factionA);
            // Sent in the middle of a raid: a letter of another kind, then the raid's own.
            int before = Find.LetterStack.LettersListForReading.Count;
            var relative = (StandardLetter)LetterMaker.MakeLetter("Why fixture relative", "Why fixture relative letter", LetterDefOf.NeutralEvent, raiders);
            Find.LetterStack.ReceiveLetter(relative);
            var stranger = (StandardLetter)LetterMaker.MakeLetter("Why fixture stranger", "Why fixture letter of another mod", LetterDefOf.ThreatBig);
            Find.LetterStack.ReceiveLetter(stranger);
            var raid = (StandardLetter)LetterMaker.MakeLetter("Why fixture raid", "Why fixture raid letter", LetterDefOf.ThreatBig, raiders);
            Find.LetterStack.ReceiveLetter(raid);
            Why.NoteRaidLetters(before, new IncidentParms { faction = raiders, forced = true });
            Expect(Why.Answer(raid) == null, "a forced raid is told as the storyteller's");
            var asked = new IncidentParms { faction = raiders };
            Why.NoteRaidLetters(before, asked);
            Expect(Why.Answer(raid) == null, "a raid of an unknown caller (a caravan's detection, a quest's reinforcement) is told as the storyteller's");
            Why.storytellerAsks = asked;
            try { Why.NoteRaidLetters(before, asked); }
            finally { Why.storytellerAsks = null; }
            Expect(Why.Answer(relative) == null && Why.Answer(stranger) == null, "a letter that is not the raid's own got a Why?");
            Find.LetterStack.RemoveLetter(relative);
            Find.LetterStack.RemoveLetter(stranger);
            Expect(Why.Answer(raid) == "LW_Why_Storyteller".Translate().Resolve(), "a storyteller raid's letter does not say the world had no part");
            Log.Message("[LivingWorld:test] why: storyteller letter answer:\n" + Why.Answer(raid));
            Expect(Offers(raid), "a storyteller raid's letter has no button");
            Find.LetterStack.RemoveLetter(raid);

            before = Find.LetterStack.LettersListForReading.Count;
            var world = (StandardLetter)LetterMaker.MakeLetter("Why fixture vendetta", "Why fixture vendetta letter", LetterDefOf.ThreatBig, raiders);
            Find.LetterStack.ReceiveLetter(world);
            Why.NoteRaidLetters(before, new IncidentParms { faction = raiders, questTag = Revenge.QuestTag });
            Expect(Why.Answer(world) == "LW_Why_WorldNoRecord".Translate().Resolve(), "a vendetta vanilla ran is told as the storyteller's");
            Find.LetterStack.RemoveLetter(world);

            before = Find.LetterStack.LettersListForReading.Count;
            var quest = (StandardLetter)LetterMaker.MakeLetter("Why fixture quest", "Why fixture quest letter", LetterDefOf.ThreatBig, raiders);
            Find.LetterStack.ReceiveLetter(quest);
            Why.NoteRaidLetters(before, new IncidentParms { faction = raiders, questTag = "SomeOtherMod" });
            Expect(Why.Answer(quest) == null, "another mod's tagged raid got a Why?");
            Find.LetterStack.RemoveLetter(quest);
        }

        /// <summary>The letters as the game sends them: the world news with one war and with two, each under its own name, and the letter of a followed people. One letter each, as before.</summary>
        private static void Digest(LivingWorldComponent comp)
        {
            ChronicleLog log = comp.chronicle;
            ChronicleEntry real = log.Get(warEntryId);
            if (!Precondition(real != null, "the declaration case ran")) return;
            var kept = (LivingWorldMod.Stored.letterPolicy, log.followDay, log.followLettersToday);
            var pending = new List<int>(log.PendingDigest);
            int lastId = log.entries[^1].id;
            var sent = new List<Letter>();
            Letter Sent(System.Action tick)
            {
                var before = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                tick();
                List<Letter> fresh = Find.LetterStack.LettersListForReading.Where(l => !before.Contains(l)).ToList();
                sent.AddRange(fresh);
                Expect(fresh.Count == 1, $"{fresh.Count} letters came, expected one");
                return fresh.FirstOrDefault();
            }
            List<string> Asks(DiaNode node) => node.options.Select(o => OptionText(o)).Where(t => t.StartsWith("LW_Why_Button".Translate().Resolve())).ToList();
            string Label(ChronicleEntry e) => "LW_Why_War".Translate(comp.FactionById(e.factionA).Name.Named("A"), comp.FactionById(e.factionB).Name.Named("B")).Resolve();
            try
            {
                LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
                log.PendingDigest.Clear();
                log.FollowCandidates.Clear();
                log.PendingDigest.Add(real.id);
                if (Sent(log.ForceDigest) is not StandardLetter news) return;
                List<DiaOption> asks = news.Choices.Where(o => OptionText(o).StartsWith("LW_Why_Button".Translate().Resolve())).ToList();
                Expect(asks.Count == 1 && OptionText(asks[0]) == Label(real), "the world news with one war offers: " + string.Join(" | ", asks.Select(o => OptionText(o))));
                Expect(asks.Count == 1 && NodeText(asks[0].link).Resolve() == Why.Answer(real), "the world news does not answer with the declaration's record");

                ChronicleEntry War(Faction a, Faction b, float goodwill)
                {
                    ChronicleEntry e = log.Record(LWChronicleDefOf.LW_WarDeclared, $"Why fixture: {a.Name} on {b.Name}", a, b);
                    Why.Begin().Add(WhyKind.Goodwill, b.loadID, v: goodwill).Commit(e);
                    return e;
                }
                Faction x = comp.FactionById(real.factionA), y = comp.FactionById(real.factionB);
                log.PendingDigest.Clear();
                ChronicleEntry one = War(x, y, -61f), two = War(y, x, -62f);
                log.FollowCandidates.Clear();
                if (Sent(log.ForceDigest) is not StandardLetter both) return;
                asks = both.Choices.Where(o => OptionText(o).StartsWith("LW_Why_Button".Translate().Resolve())).ToList();
                DiaNode list = asks.Count == 1 ? asks[0].link : null;
                Expect(list != null && Asks(list).OrderBy(t => t).SequenceEqual(new[] { Label(one), Label(two) }.OrderBy(t => t)), "the world news with two wars offers: " + (list == null ? "nothing" : string.Join(" | ", Asks(list))));
                foreach (ChronicleEntry e in new[] { one, two })
                    Expect(list?.options.Find(o => OptionText(o) == Label(e)) is { link: DiaNode n } && NodeText(n).Resolve() == Why.Answer(e), "a war of the world news answers with another war's record");
                Log.Message("[LivingWorld:test] why: digest choices: " + (list == null ? "none" : string.Join(" | ", Asks(list))));

                log.PendingDigest.Clear();
                (log.followDay, log.followLettersToday) = (GenDate.DaysPassed, 0);
                bool followed = Follows.Is(FollowKind.Faction, x.loadID);
                if (!followed) Follows.Toggle(FollowKind.Faction, x.loadID, x.Name);
                try
                {
                    ChronicleEntry followedWar = War(x, y, -63f);
                    Letter follow = Sent(log.FollowTick);
                    Expect(follow is StandardLetter s && Offers(s) && Why.Answer(follow) == Why.Answer(followedWar), "the letter of a followed people's war does not answer with its record");
                }
                finally { if (!followed) Follows.Toggle(FollowKind.Faction, x.loadID, x.Name); }
                log.RollbackAfter(lastId);
                Expect(Why.DigestEntries(both) == null && Why.DigestEntries(news)?.Count == 1, "the entries are gone, their digest still points at them, or the other digest lost its war");
            }
            finally
            {
                foreach (Letter l in sent) Find.LetterStack.RemoveLetter(l);
                log.RollbackAfter(lastId);
                log.PendingDigest.Clear();
                log.PendingDigest.AddRange(pending);
                (LivingWorldMod.Stored.letterPolicy, log.followDay, log.followLettersToday) = kept;
            }
        }

        /// <summary>One raid marches for a storyteller's component through its own TryFire, one for a caller that goes to the worker directly (as vanilla's detection raids do): only the first is told as the storyteller's.</summary>
        private static void Callers(LivingWorldComponent comp)
        {
            Map map = Neighbourhood.Home;
            Faction f = map == null ? null : Find.FactionManager.AllFactionsListForReading.Where(x => !x.IsPlayer && !x.defeated && x.def.humanlikeFaction && x.HostileTo(Faction.OfPlayer)
                && Bridge.PartiesAllowed(x) && Bridge.PickSource(x, map.Tile, needStrength: true) != null && comp.TributeTruce(x) != true).OrderBy(x => x.loadID).FirstOrDefault();
            StorytellerComp source = Find.Storyteller.storytellerComps.FirstOrDefault();
            if (!Precondition(f != null && source != null && LivingWorldMod.Settings.raidsAsWarBands, "a hostile faction with a town that can send a band, and a storyteller with a component")) return;
            int lastId = comp.chronicle.entries[^1].id;
            string Marched(string caller, FiringIncident slot, System.Func<bool> fire)
            {
                int letters = Find.LetterStack.LettersListForReading.Count;
                bool fired = fire();
                WorldParty band = WorldParty.All.FirstOrDefault(p => p.deferredParms == slot.parms);
                try
                {
                    if (!Precondition(fired && band != null, $"the raid of {caller} set out as a band (fired {fired})")) return null;
                    Expect(Why.storytellerAsks == null, $"after the raid of {caller} the storyteller still asks");
                    WhyRecord r = Why.ForParty(band.ID);
                    Letter spotted = Find.LetterStack.LettersListForReading.Skip(letters).LastOrDefault(l => l.lookTargets?.targets?.Exists(t => t.WorldObject == band) == true);
                    Expect(spotted != null && Why.Answer(spotted) == (r == null ? null : Why.Answer(comp.chronicle.Get(r.id))), $"the letter of the raid of {caller} does not answer as its entry");
                    return r == null ? "" : string.Join(",", r.facts.Select(x => x.kind));
                }
                finally { if (band != null) BridgeChecks.RetireBand(map, band); }
            }
            FiringIncident Slot()
            {
                IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                parms.faction = f;
                parms.points = 500f;
                parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
                parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
                parms.bypassStorytellerSettings = true;
                return new FiringIncident(IncidentDefOf.RaidEnemy, source, parms);
            }
            int respite = Find.GameEnder.newWanderersCreatedTick;
            try
            {
                // In a world's first days the game takes its own default here for new wanderers, whom no great threat may meet.
                Find.GameEnder.newWanderersCreatedTick = Find.TickManager.TicksGame - 6 * GenDate.TicksPerDay;
                FiringIncident own = Slot(), direct = Slot(), queued = Slot();
                string told = Marched("the storyteller", own, () => Find.Storyteller.TryFire(own));
                Expect(told == null || told == $"{WhyKind.Storyteller},{WhyKind.Home}", "the storyteller's own raid is told by: " + told);
                told = Marched("a direct caller", direct, () => direct.def.Worker.TryExecute(direct.parms));
                Expect(told.NullOrEmpty(), "a raid that nobody of the world or the storyteller asked for is told by: " + told);
                queued.source = null; // as the game's incident queue has it
                told = Marched("the queue", queued, () => Find.Storyteller.TryFire(queued));
                Expect(told.NullOrEmpty(), "a queued raid without a source is told by: " + told);
            }
            finally
            {
                Find.GameEnder.newWanderersCreatedTick = respite;
                comp.chronicle.RollbackAfter(lastId);
            }
        }

        /// <summary>An explained kind told before the records began says so; a recent one without a record and an unexplained kind get no button.</summary>
        private static void NotRecorded(LivingWorldComponent comp)
        {
            WhyStore store = Why.Store(comp);
            int since = store.since;
            int lastId = comp.chronicle.entries.Count > 0 ? comp.chronicle.entries[^1].id : -1;
            try
            {
                ChronicleEvent(comp, "LW_WarDeclared", out ChronicleEntry told);
                ChronicleEvent(comp, "LW_Famine", out ChronicleEntry famine);
                Expect(Why.Answer(told) == null, "a recent telling without a record has a button");
                store.since = SimClock.TicksAbs + 1; // as a save that lived before 0.22 would have it
                Expect(Why.Answer(told) == "LW_Why_NotRecorded".Translate().Resolve(), "an older declaration does not say Not recorded");
                Expect(Why.Answer(famine) == null, "an older famine has a button");
            }
            finally
            {
                store.since = since;
                comp.chronicle.RollbackAfter(lastId);
            }
        }

        private static void ChronicleEvent(LivingWorldComponent comp, string defName, out ChronicleEntry e)
        {
            ChronicleEventDef def = DefDatabase<ChronicleEventDef>.GetNamed(defName);
            e = comp.chronicle.Record(def, "Why fixture: " + defName, silent: true);
        }

        /// <summary>The ruler's pick keeps the input behind it and the temperament, never an input that was not picked. Rolled on a real state until vengeance came up, then put back.</summary>
        private static void Goal(LivingWorldComponent comp)
        {
            FactionState agg = comp.StateFor(comp.FactionById(comp.wars.Find(w => w.chronicleId == warEntryId)?.factionA ?? -1));
            if (!Precondition(agg != null, "the declaration's aggressor")) return;
            var kept = (agg.goal, agg.goalTargetId, agg.goalSince, agg.goalProgress);
            try
            {
                Grievance worst = agg.grievances.Where(g => g.amount > 15f && comp.FactionById(g.otherFactionId) is { defeated: false }).OrderByDescending(g => g.amount).FirstOrDefault();
                bool avenged = false, other = false;
                WhyDraft why = null;
                for (int i = 0; i < 400 && !(avenged && other); i++)
                {
                    Rulers.ChooseGoal(comp, agg, out why);
                    WhyFact g = why.Facts.FirstOrDefault(f => f.kind == WhyKind.Grudge);
                    if (agg.goal == RulerGoalKind.Avenge)
                    {
                        if (!avenged) Expect(worst != null && g != null && why.Facts[0] == g && g.a == worst.otherFactionId && Mathf.Abs(g.v - worst.amount) <= 0.01f && g.name == worst.reason, "vengeance does not name the worst grudge first");
                        avenged = true;
                    }
                    else
                    {
                        if (!other || g != null) Expect(g == null, $"the goal {agg.goal} names a grudge that was not picked");
                        other = true;
                    }
                }
                Expect(avenged && other, $"the rolls gave vengeance: {avenged}, another goal: {other}");
                Expect(why.Facts.Count >= 1 && why.Facts.Any(f => f.kind == WhyKind.Temperament && f.name == Rulers.TraitsLabel(agg)), "the temperament fact");
                Expect(why.Facts.Count <= 5, "the goal's facts over the cap");
                // Committed against a goal entry, the lines read.
                int lastId = comp.chronicle.entries[^1].id;
                ChronicleEvent(comp, "LW_RulerNewGoal", out ChronicleEntry e);
                e.factionA = agg.factionId;
                WhyRecord r = why.Commit(e);
                string text = r == null ? "" : Why.Text(comp, r, e);
                Expect(text.Contains(Rulers.TraitsLabel(agg)), "the goal's record does not name the temperament");
                Log.Message("[LivingWorld:test] why: goal answer:\n" + text);
                comp.chronicle.RollbackAfter(lastId);
                Expect(Why.ForEntry(e.id) == null, "the record outlived its entry (rollback)");
            }
            finally
            {
                (agg.goal, agg.goalTargetId, agg.goalSince, agg.goalProgress) = kept;
            }
        }

        /// <summary>The prey also holds a claimed town, so conquest of it stands twice among the options: the answer is the one drawn, its strength or the claim.</summary>
        private static void Conquest(LivingWorldComponent comp)
        {
            War war = comp.wars.Find(w => w.chronicleId == warEntryId);
            FactionState agg = comp.StateFor(comp.FactionById(war?.factionA ?? -1)), prey = comp.StateFor(comp.FactionById(war?.factionB ?? -1));
            CompSettlementLife town = prey == null ? null : comp.activeSettlements.FirstOrDefault(s => s.Settlement.Faction == prey.faction);
            if (!Precondition(agg != null && town != null && agg.faction.HostileTo(prey.faction), "the declaration's sides, the attacked one with a town")) return;
            var kept = (agg.goal, agg.goalTargetId, agg.goalSince, agg.goalProgress, agg.strength, prey.strength, town.originalFactionId, Tuning.T.reclaimGoalWeight, LivingWorldMod.Stored.reclaimWars, Claims.StatGoals);
            var goals = comp.factionStates.Where(s => s != agg).Select(s => (s, s.goal)).ToList();
            try
            {
                LivingWorldMod.Stored.reclaimWars = true;
                foreach ((FactionState s, _) in goals) s.goal = RulerGoalKind.Hold; // nobody else hunts them: a hunted prey is worth less
                (agg.strength, prey.strength) = (100f, -0.5f); // nobody else is as weak
                town.originalFactionId = agg.factionId;
                Claims.Rebuild(comp);
                Faction holder = Claims.StrongestHolder(comp, agg, out int claimed);
                if (!Precondition(holder == prey.faction && claimed > 0, "the prey is the strongest holder of claimed towns")) return;
                foreach ((float weight, WhyKind reason) in new[] { (0f, WhyKind.Prey), (1e6f, WhyKind.Claim) })
                {
                    Tuning.T.reclaimGoalWeight = weight; // nothing or everything: which of the two options was drawn is known
                    WhyDraft why = null;
                    for (int i = 0; i < 400 && (why == null || agg.goal != RulerGoalKind.Conquer); i++) Rulers.ChooseGoal(comp, agg, out why);
                    if (!Precondition(agg.goal == RulerGoalKind.Conquer && agg.goalTargetId == prey.factionId, $"the ruler chose conquest for {reason}")) continue;
                    WhyFact first = why.Facts[0];
                    Expect(first.kind == reason && first.a == prey.factionId && Mathf.Abs(first.v - (reason == WhyKind.Claim ? claimed : 202f)) <= 0.01f, $"conquest drawn for {reason} is told by {first.kind} {first.v}");
                }
            }
            finally
            {
                (agg.goal, agg.goalTargetId, agg.goalSince, agg.goalProgress, agg.strength, prey.strength, town.originalFactionId, Tuning.T.reclaimGoalWeight, LivingWorldMod.Stored.reclaimWars, Claims.StatGoals) = kept;
                foreach ((FactionState s, RulerGoalKind goal) in goals) s.goal = goal;
                Claims.Rebuild(comp);
            }
        }

        /// <summary>A vendetta keeps when it was decided and for when, counts its deferrals, and the band's record reads them back with the deed it answers.</summary>
        private static void Vendetta(LivingWorldComponent comp)
        {
            Faction f = comp.FactionById(comp.wars.Find(w => w.chronicleId == warEntryId)?.factionA ?? -1);
            Settlement home = f == null ? null : comp.StateFor(f)?.settlements.FirstOrDefault()?.Settlement;
            if (!Precondition(f != null && home != null, "a faction with a town")) return;
            int lastId = comp.chronicle.entries[^1].id;
            ChronicleEvent(comp, "LW_WarlordFell", out ChronicleEntry deed);
            int now = Find.TickManager.TicksGame;
            if (Revenge.CanSchedule(f))
            {
                int count = comp.revenge.Count;
                Expect(Revenge.Schedule(f, home.ID, deed.id) && comp.revenge.Count == count + 1, "the vendetta was not scheduled");
                PendingRevenge q = comp.revenge[^1];
                Expect(q.lw_scheduledTick == now && q.lw_firstFire == q.fireTicks && q.fireTicks > now, "the schedule's moment and date were not kept");
                int until = q.fireTicks + GenDate.TicksPerDay * 3;
                Revenge.DeferForTruce(comp, f, until);
                Expect(q.lw_deferTruce == 1 && q.fireTicks == until && q.lw_firstFire < until, "the truce deferral was not counted");
                comp.revenge.Remove(q);
            }
            else Log.Message("[LivingWorld:test] why: Revenge.Schedule not allowed here (danger setting or caps); the live schedule case is skipped, the facts are tested on a built record");
            var built = new PendingRevenge { factionId = f.loadID, homeId = home.ID, causeId = deed.id, lw_scheduledTick = now, lw_firstFire = now + 7 * GenDate.TicksPerDay, lw_deferTruce = 1, lw_deferPacing = 2, lw_vowSince = now - GenDate.TicksPerDay, lw_vowRuler = "Mara" };
            WhyDraft why = Why.Begin();
            Revenge.Explain(why, built, led: false);
            why.Add(WhyKind.Home, home.ID, name: home.Label);
            var kinds = why.Facts.Select(x => x.kind).ToList();
            Expect(kinds.SequenceEqual(new[] { WhyKind.Cause, WhyKind.Vow, WhyKind.Scheduled, WhyKind.Deferred, WhyKind.Deferred }), "the vendetta's facts: " + string.Join(",", kinds));
            Expect(why.Facts[0].a == deed.id && Mathf.Abs(why.Facts[2].v - 7f) <= 0.01f && why.Facts[3].a == 1 && why.Facts[4].a == 2, "the vendetta's numbers");
            if (comp.figures.FirstOrDefault(x => x != null && x.id >= 0) is Figure avenger)
            {
                built.figureId = avenger.id;
                WhyDraft stayed = Why.Begin(), led = Why.Begin();
                Revenge.Explain(stayed, built, led: false);
                Revenge.Explain(led, built, led: true);
                Expect(!stayed.Facts.Any(x => x.kind == WhyKind.Avenger) && led.Facts.Any(x => x.kind == WhyKind.Avenger && x.a == avenger.id), "an avenger who stayed home is told as the leader, or one who rides is not");
            }
            ChronicleEvent(comp, "LW_WarBandMarches", out ChronicleEntry marched);
            marched.factionA = f.loadID;
            WhyRecord r = why.Commit(marched);
            string text = r == null ? "" : Why.Text(comp, r, marched);
            Expect(text.Contains(deed.text) && text.Contains("Mara") && text.Contains("7 days") && text.Contains("once") && text.Contains("2 times"), "the band's answer: " + text);
            Expect(!text.Contains("<color"), "a colour tag in the band's answer: " + text);
            Log.Message("[LivingWorld:test] why: vendetta answer:\n" + text);
            // The storyteller's raid carried by a band says so.
            ChronicleEvent(comp, "LW_WarBandMarches", out ChronicleEntry carried);
            WhyRecord s = Why.Begin().Add(WhyKind.Storyteller).Add(WhyKind.Home, home.ID, name: home.Label).Commit(carried);
            Expect(s != null && Why.Text(comp, s, carried).StartsWith("LW_Why_StorytellerBand".Translate().Resolve()), "a carried storyteller raid does not say so first");
            Log.Message("[LivingWorld:test] why: storyteller band answer:\n" + (s == null ? "" : Why.Text(comp, s, carried)));
            comp.chronicle.RollbackAfter(lastId);
        }

        /// <summary>A record whose entry the chronicle no longer holds goes (the prune's hook and the load's sweep), with the letters that pointed at it.</summary>
        private static void Culling(LivingWorldComponent comp)
        {
            int lastId = comp.chronicle.entries[^1].id;
            ChronicleEvent(comp, "LW_WarDeclared", out ChronicleEntry e);
            WhyRecord r = Why.Begin().Add(WhyKind.Goodwill, -1, v: -60f).Commit(e);
            var letter = (StandardLetter)LetterMaker.MakeLetter("Why fixture cull", "Why fixture cull letter", LetterDefOf.NeutralEvent);
            Find.LetterStack.ReceiveLetter(letter);
            Why.LinkLetter(letter, e.id);
            Expect(r != null && Why.Has(e.id) && Why.Answer(letter) != null, "the record and its letter before the cull");
            comp.chronicle.entries.Remove(e); // as a prune in a session without the records would have left it
            Why.Cull(comp);
            Expect(!Why.Has(e.id) && Why.Answer(letter) == null, "the record or its letter outlived the entry (sweep)");
            Find.LetterStack.RemoveLetter(letter);
            ChronicleEvent(comp, "LW_WarDeclared", out ChronicleEntry e2);
            Why.Begin().Add(WhyKind.Goodwill, -1, v: -60f).Commit(e2);
            Why.Notify_Pruned(new HashSet<int> { e2.id });
            Expect(!Why.Has(e2.id), "the record outlived the prune");
            comp.chronicle.RollbackAfter(lastId);
            int size = comp.lw_why.records.Count;
            Expect(size <= 400, $"records over the cap: {size}");
        }

        /// <summary>A past told on the site page's held clock moves to the colony's at the landing: the record goes with its entry, a fact's own game tick stays.</summary>
        private static void Landing() => HistoryLimitChecks.WithOwnPast(comp =>
        {
            WhyStore store = comp.lw_why;
            try
            {
                comp.lw_why = new WhyStore { since = int.MinValue };
                ChronicleEvent(comp, "LW_WarDeclared", out ChronicleEntry e);
                WhyRecord r = Why.Begin().Add(WhyKind.Grudge, -1, 1234, 48f).Commit(e);
                if (!Precondition(r != null && r.ticks == e.ticksAbs, "a record on the held clock")) return;
                const int shift = 8 * GenDate.TicksPerTwelfth;
                int told = e.ticksAbs;
                LandingSettle.Settle(comp, SimClock.LandingBaseTicksAbs + shift);
                Expect(e.ticksAbs == told + shift && r.ticks == e.ticksAbs, $"after the landing the entry is of {e.ticksAbs}, its record of {r.ticks}");
                Expect(r.facts[0].b == 1234 && comp.lw_why.since == int.MinValue, "the landing moved a fact's game tick or the mark of a world born with the records");
            }
            finally { comp.lw_why = store; }
        });

        private static void AfterReload()
        {
            var comp = LivingWorldComponent.Instance;
            if (!Precondition(beforeSave != null, "a record to compare across the save")) return;
            WhyRecord r = Why.ForEntry(warEntryId);
            ChronicleEntry e = comp.chronicle.Get(warEntryId);
            Expect(r != null && e != null && Why.Text(comp, r, e) == beforeSave, "the record did not survive the save and reload unchanged");
            Expect(comp.lw_why != null && comp.lw_why.since == int.MinValue, "a world born with the records marks nothing as older");
        }
    }
}
