using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    internal static partial class NoticesChecks
    {
        private const string DigestFixtureMark = "DIGESTTEST";
        private static readonly AccessTools.FieldRef<DiaOption, string> DigestOptionText =
            AccessTools.FieldRefAccess<DiaOption, string>("text");
        private static string[] NativeDigestChoices => new[] { "Close".Translate().Resolve(), "JumpToLocation".Translate().Resolve() };

        static partial void RegisterDigest()
        {
            var problems = new List<string> { "notices digest: the midpoint reload did not run the checks" };
            AutoTest.AfterReload.Add(() =>
            {
                problems.Clear();
                string RunScenarios()
                {
                    if (Neighbourhood.Home is not { } home) return "no home colony";
                    if (TraceContext.Live == null) return "no live Chronicle";
                    var settlements = Find.WorldObjects.Settlements.Where(t => t.Faction is { IsPlayer: false }).ToArray();
                    var local = settlements.Where(t => t.Tile.Layer == home.Tile.Layer)
                        .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Tile)).ToArray();
                    if (local.Length == 0) return "no non-player settlement on the home layer";
                    var otherTown = local.FirstOrDefault(t => t.Faction != local[0].Faction);
                    if (otherTown == null) return "no second settlement faction on the home layer";
                    var restore = PreserveDigestLetters();
                    try
                    {
                        var recurrenceTown = local.FirstOrDefault(t => !t.HasMap
                            && GenDate.LocalTicksOffsetFromLongitude(Find.WorldGrid.LongLatOf(t.Tile).x) != 0);
                        if (recurrenceTown == null)
                            Log.Warning("[LivingWorld:test] SKIP notices digest recurrence: no unmapped settlement with a nonzero local date offset");
                        else
                            Run("recurrence", log => ExerciseRecurrence(log, recurrenceTown,
                                settlements.First(t => t.Faction != recurrenceTown.Faction).Faction));
                        Run("receipt choices", log => ExerciseDigest(log, home.Tile, local[0], otherTown));
                        Run("history", log => ExerciseHistory(log, local[0]));
                        Run("link bound", log => ExerciseLinkBound(log, local[0]));
                        Run("intro", log => ExerciseIntro(log, home.Tile));
                    }
                    finally { restore(); }
                    return null;
                }

                try
                {
                    string skip = RunScenarios();
                    if (skip != null) Log.Warning($"[LivingWorld:test] SKIP notices digest: {skip}");
                    else if (problems.Count == 0)
                        Log.Message("[LivingWorld:test] notices digest: grouped issues and individual Follow letters observed");
                }
                catch (Exception e) { problems.Add($"notices digest fixture: {e.Message}"); }
            });
            AutoTest.Checks.Add(() => problems);

            void Run(string scenario, Action<ChronicleLog> exercise)
            {
                try
                {
                    WithDigestFixture(exercise);
                }
                catch (Exception e) { problems.Add($"notices digest {scenario}: {e.Message}"); }
            }
        }

        internal static void WithDigestFixture(Action<ChronicleLog> test)
        {
            using var random = Rand.Block(0);
            var restore = InstallDigestFixture(out var log);
            try { test(log); }
            finally { restore(); }
        }

        internal static Action InstallDigestFixture(out ChronicleLog log)
        {
            Game game = Current.Game;
            var clock = Find.TickManager;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            ChronicleLog live = comp.chronicle;
            var followed = comp.followed.ToArray();
            var settings = LivingWorldMod.Stored;
            var original = (settings.letterPolicy, Tuning.T.digestMaxLines, Tuning.T.newsMajorWeight);
            TimeSpeed speed = clock.CurTimeSpeed;
            int nextId = comp.IdHighWater;
            int ticksGame = clock.TicksGame;
            var restoreObjects = PreserveWorldObjectIndex();
            comp.chronicle = log = new ChronicleLog();
            comp.followed.Clear();
            settings.letterPolicy = LetterPolicy.Digest;
            return () =>
            {
                comp.chronicle = live;
                comp.followed.Clear();
                comp.followed.AddRange(followed);
                (settings.letterPolicy, Tuning.T.digestMaxLines, Tuning.T.newsMajorWeight) = original;
                clock.DebugSetTicksGame(ticksGame);
                AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(comp, nextId);
                if (Current.ProgramState == ProgramState.Playing && ReferenceEquals(game, Current.Game))
                {
                    clock.CurTimeSpeed = speed;
                    restoreObjects();
                }
            };
        }

        private static Action PreserveWorldObjectIndex()
        {
            var type = typeof(LivingWorldComponent);
            var index = (Dictionary<int, WorldObject>)AccessTools.Field(type, "objectById").GetValue(null);
            var entries = index.ToArray();
            var stamps = new[] { "objectIndexTick", "objectIndexWorld", "objectIndexCount", "objectIndexDirty" }
                .Select(name => AccessTools.Field(type, name)).Select(field => (field, value: field.GetValue(null))).ToArray();
            return () =>
            {
                index.Clear();
                foreach (var (id, worldObject) in entries) index.Add(id, worldObject);
                foreach (var (field, value) in stamps) field.SetValue(null, value);
            };
        }

        internal static Action PreserveDigestLetters()
        {
            var letters = Find.LetterStack;
            var stack = letters.LettersListForReading;
            var archive = Find.Archive.ArchivablesListForReading;
            var letterId = AccessTools.Field(typeof(UniqueIDsManager), "nextLetterID");
            var idManager = Find.UniqueIDsManager;
            object nextLetterId = letterId.GetValue(idManager);
            var before = new HashSet<Letter>(stack, ReferenceEqualityComparer.Instance);
            var archived = archive.ToArray();
            return () =>
            {
                foreach (Letter letter in stack.Where(letter => !before.Contains(letter)).ToArray())
                    letters.RemoveLetter(letter);
                archive.Clear();
                archive.AddRange(archived);
                letterId.SetValue(idManager, nextLetterId);
            };
        }

        internal static ChoiceLetter ForceDigestLetter(ChronicleLog log)
        {
            int before = Find.LetterStack.LettersListForReading.Count;
            log.ForceDigest();
            var letter = Find.LetterStack.LettersListForReading.Skip(before).OfType<ChoiceLetter>().Single();
            ExpectDigest(letter.Label == "LW_DigestLabel".Translate() && log.PendingDigest.Count == 0, "issue label or queue clearing changed");
            return letter;
        }

        private static void ExpectDigest(bool ok, string detail) { if (!ok) throw new InvalidOperationException(detail); }

        internal static string DigestChoiceLabel(DiaOption option) => DigestOptionText(option);

        private static string RaidChoiceLabel(ChronicleEntry entry) => $"View raid at {entry.placeName} on {entry.DateString}";

        private static void ExpectDigestChoices(IEnumerable<DiaOption> options, string detail, params ChronicleEntry[] raids) =>
            ExpectDigest(options.Select(DigestChoiceLabel).SequenceEqual(NativeDigestChoices.Concat(raids.Select(RaidChoiceLabel))), detail);

        internal static List<DiaOption> OpenDigestOptions(ChoiceLetter issue)
        {
            issue.OpenLetter();
            var dialog = Find.WindowStack.WindowOfType<Dialog_NodeTree>();
            return ((DiaNode)AccessTools.Field(typeof(Dialog_NodeTree), "curNode").GetValue(dialog)).options;
        }

        internal static void ActivateDigestOption(DiaOption option) =>
            AccessTools.Method(typeof(DiaOption), "Activate").Invoke(option, null);

        private static void ExerciseHistory(ChronicleLog log, Settlement replacement)
        {
            var site = replacement.Tile;
            ChronicleEntry Record(string text, bool oldTown = true, ChronicleEventDef kind = null, bool silent = false)
            {
                var entry = log.Record(kind ?? LWChronicleDefOf.LW_SettlementPlundered, DigestFixtureMark + " " + text,
                    wo: replacement, tile: site, involvesPlayer: true, silent: silent);
                if (oldTown) (entry.worldObjectId, entry.placeName) = (int.MaxValue, "Old Crossing");
                return entry;
            }

            Tuning.T.newsMajorWeight = 1f;
            var previous = Record("first raid at Old Crossing");
            Record("first raid at the replacement town", oldTown: false);
            ExpectDigest(ForceDigestLetter(log).Choices.Count() == 2, "first raid reports gained an incident choice");
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + GenDate.TicksPerDay);
            var lead = Record("fresh raid at the replacement town", oldTown: false);
            var fresh = Record("fresh raid at Old Crossing");
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + GenDate.TicksPerDay);
            var issue = ForceDigestLetter(log);
            ExpectDigest(issue.lookTargets.PrimaryTarget == lead.Target && issue.Choices.Count() == 4,
                "the non-lead raid did not gain a choice alongside the native lead jump");
            var newer = Record("a later repulse at Old Crossing", kind: LWChronicleDefOf.LW_AttackRepelled, silent: true);
            var lookalike = LetterMaker.MakeLetter(issue.Label, issue.Text, issue.def, issue.lookTargets);
            Find.Archive.Add(lookalike);
            ExpectDigest(lookalike.Choices.Count() == 2, "a same-label stock letter gained digest choices");

            var (archived, malformed) = RoundTripHistoryLetter(issue, replacement, ids => ids.Elements().Last().Value = "invalid");
            Find.Archive.Add(archived);
            Find.Archive.Add(malformed);
            ExpectDigest(archived.GetType() == typeof(StandardLetter) && archived.ArchivedOnly
                && archived.lookTargets.PrimaryTarget == lead.Target && malformed.Choices.Count() == 2,
                "the archived stock letter lost its jump or the malformed tag supplied an option");
            try
            {
                var options = OpenDigestOptions(archived);
                ExpectDigest(fresh.DateString != previous.DateString && fresh.DateString != fresh.DateStringAt(SimClock.TicksAbs),
                    "the history fixture needs distinct earlier issue, fresh event and fresh issue dates");
                ExpectDigestChoices(options, "the archived digest choices lost a recorded town or event date", lead, fresh);
                var stale = options.Last();
                ActivateDigestOption(stale);
                var history = Find.WindowStack.WindowOfType<DigestIncidentHistory.HistoryDialog>();
                ExpectDigest(history != null && history.Rows.SequenceEqual(new[] { fresh, newer, previous })
                    && DigestIncidentHistory.HistoryDialog.JumpTarget(fresh) == new GlobalTargetInfo(site),
                    "the clicked report lost its date, order or exact town identity");
                log.RollbackAfter(lead.id);
                ExpectDigest(history.Rows.Count == 0, "the open history retained a pruned report");
                history.Close(doCloseSound: false);
                var retained = OpenDigestOptions(archived);
                ExpectDigest(retained.Count == 3, "a pruned report still supplied a new option");
                ActivateDigestOption(stale);
                Find.Archive.Remove(archived);
                ActivateDigestOption(retained.Last());
                ExpectDigest(Find.WindowStack.WindowOfType<DigestIncidentHistory.HistoryDialog>() == null,
                    "a materialized option opened history after its record or receipt was removed");
            }
            finally
            {
                Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), doCloseSound: false);
                Find.WindowStack.TryRemove(typeof(DigestIncidentHistory.HistoryDialog), doCloseSound: false);
            }
            ExerciseHistoryCompatibility(issue);
            Log.Message($"[LivingWorld:test] notices digest history: View raid at {fresh.placeName} on {fresh.DateString}");
        }

        private static void ExerciseHistoryCompatibility(ChoiceLetter issue)
        {
            var getter = AccessTools.DeclaredPropertyGetter(typeof(StandardLetter), nameof(StandardLetter.Choices));
            var targets = new[] { AccessTools.EnumeratorMoveNext(getter), AccessTools.DeclaredMethod(typeof(ChoiceLetter), nameof(ChoiceLetter.OpenLetter)) };
            var harmony = new Harmony("urekd.livingworld.test.digest");
            var prefix = new HarmonyMethod(typeof(NoticesChecks), nameof(KeepNativeDigestBehavior));
            var incompatible = new List<string>();
            foreach (var target in targets)
            {
                var deferred = issue.Choices;
                var materialized = deferred.Last();
                harmony.Patch(target, prefix: prefix);
                try
                {
                    var options = OpenDigestOptions(issue);
                    ActivateDigestOption(materialized);
                    if (!options.Select(DigestChoiceLabel).SequenceEqual(NativeDigestChoices)
                        || !deferred.Select(DigestChoiceLabel).SequenceEqual(NativeDigestChoices)
                        || Find.WindowStack.WindowOfType<DigestIncidentHistory.HistoryDialog>() != null)
                        incompatible.Add(target.Name);
                }
                finally
                {
                    Find.WindowStack.TryRemove(typeof(Dialog_NodeTreeWithFactionInfo), doCloseSound: false);
                    Find.WindowStack.TryRemove(typeof(DigestIncidentHistory.HistoryDialog), doCloseSound: false);
                    harmony.Unpatch(target, HarmonyPatchType.Prefix, harmony.Id);
                }
            }
            ExpectDigest(incompatible.Count == 0, $"a foreign patch allowed history choices or activation on {string.Join(", ", incompatible)}");
        }

        private static void KeepNativeDigestBehavior() { }

        private static void ExerciseLinkBound(ChronicleLog log, Settlement target)
        {
            const int supported = 64;
            Tuning.T.digestMaxLines = supported + 1;
            Tuning.T.newsMajorWeight = 1f;
            ChronicleEntry Raid(int i)
            {
                var entry = log.Record(LWChronicleDefOf.LW_SettlementPlundered, $"{DigestFixtureMark} raid at fixture town {i}",
                    tile: target.Tile, involvesPlayer: true);
                (entry.worldObjectId, entry.placeName) = (int.MaxValue - i, $"Fixture Town {i}");
                return entry;
            }

            for (int i = 0; i <= supported; i++) Raid(i);
            ForceDigestLetter(log);
            Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + GenDate.TicksPerDay);
            var fresh = Enumerable.Range(0, supported + 1).Select(Raid).ToArray();
            var issue = ForceDigestLetter(log);
            ExpectDigest(Bullets(issue).Length == fresh.Length, "the link bound changed the displayed digest rows");
            var linked = fresh.Take(supported).ToArray();
            ExpectDigestChoices(issue.Choices, "the digest did not keep the first 64 links in display order", linked);

            var (archived, oversized) = RoundTripHistoryLetter(issue, target,
                ids => ids.Add(new XElement("li", fresh.Last().worldObjectId), new XElement("li", fresh.Last().id)));
            Find.Archive.Add(archived);
            Find.Archive.Add(oversized);
            ExpectDigestChoices(archived.Choices, "the loader lost the 64 supported links or changed their order", linked);
            ExpectDigestChoices(oversized.Choices, "the loader accepted an oversized receipt tag");
        }

        private static (ChoiceLetter, ChoiceLetter) RoundTripHistoryLetter(ChoiceLetter issue, Settlement target, Action<XElement> invalidate)
        {
            string file = Path.GetTempFileName();
            ChoiceLetter Read()
            {
                ChoiceLetter loaded = null;
                Scribe.loader.InitLoading(file);
                try
                {
                    var directory = (LoadedObjectDirectory)AccessTools.Field(typeof(CrossRefHandler), "loadedObjectDirectory")
                        .GetValue(Scribe.loader.crossRefs);
                    directory.RegisterLoaded(target);
                    Scribe_Deep.Look(ref loaded, "letter");
                }
                finally { Scribe.loader.FinalizeLoading(); }
                return loaded;
            }
            try
            {
                Scribe.saver.InitSaving(file, "Block");
                try { Scribe_Deep.Look(ref issue, "letter"); }
                finally { Scribe.saver.FinalizeSaving(); }
                var loaded = Read();
                var xml = XDocument.Load(file);
                invalidate(xml.Root.Element("letter").Element("livingWorldDigestIncidentIds"));
                xml.Save(file);
                return (loaded, Read());
            }
            finally { File.Delete(file); }
        }

        private static string[] Bullets(ChoiceLetter letter) =>
            letter.Text.Resolve().Split("\n\n• ").Skip(1).Select(row => row.Split("\n\n")[0]).ToArray();

        private static void ExerciseRecurrence(ChronicleLog log, Settlement liveTown, Faction captor)
        {
            var clock = Find.TickManager;
            int day = GenDate.TicksPerDay;
            var originalOwner = liveTown.Faction;
            Tuning.T.newsMajorWeight = 1f;
            var town = liveTown;
            var location = Find.WorldGrid.LongLatOf(town.Tile);
            int boundary = (SimClock.TicksAbs / day + 1) * day - (GenDate.LocalTicksOffsetFromLongitude(location.x) > 0 ? 1 : 0);
            int start = clock.TicksGame + boundary - SimClock.TicksAbs;
            clock.DebugSetTicksGame(start);
            ChronicleEntry Raid(string sentence, Faction faction) => log.Record(LWChronicleDefOf.LW_SettlementPlundered,
                DigestFixtureMark + " " + sentence, faction, town.Faction, wo: town, involvesPlayer: true);
            var first = Raid($"{captor.Name} plundered the town.", captor);
            clock.DebugSetTicksGame(start + 2 * day);
            int firstIssueAbs = SimClock.TicksAbs;
            var firstIssue = ForceDigestLetter(log);
            ExpectDigest(firstIssue.Text.Resolve().Contains(first.text, StringComparison.Ordinal), "the first report lost the recorded raid");
            Find.LetterStack.RemoveLetter(firstIssue);
            ExpectDigest(Find.Archive.Contains(firstIssue), "the original digest was not archived");
            clock.DebugSetTicksGame(start + 4 * day);
            try
            {
                liveTown.SetFaction(captor);
                ExpectDigest(liveTown.Faction == captor, "the live town did not change owner");
                var capture = log.Record(LWChronicleDefOf.LW_SettlementCaptured, $"{captor.Name} captured {liveTown.Label}.",
                    captor, originalOwner, wo: liveTown, involvesPlayer: true);
                (log, town) = RoundTripDigest(log, liveTown, first.id, firstIssueAbs);
                LivingWorldComponent.Instance.chronicle = log;
                var latest = Raid($"{originalOwner.Name} plundered the town.", originalOwner);
                clock.DebugSetTicksGame(start + 6 * day);
                var issue = ForceDigestLetter(log);
                string reportDate = GenDate.DateFullStringAt(firstIssueAbs, location);
                string freshDate = GenDate.DateFullStringAt(latest.ticksAbs, location);
                string expected = $"New raid on {freshDate}. {latest.text}\nAn earlier raid was reported on {reportDate}.";
                ExpectDigest(Bullets(issue).SequenceEqual(new[] { capture.text, expected }) && reportDate != first.DateString
                    && reportDate != GenDate.DateFullStringAt(firstIssueAbs, Vector2.zero)
                    && freshDate != GenDate.DateFullStringAt(latest.ticksAbs, Vector2.zero),
                    "the reloaded town's capture and repeat did not appear in separate rows with both town dates");
                ExpectDigest(latest.Target.WorldObject == liveTown && issue.lookTargets.PrimaryTarget == latest.Target,
                    "the issue did not jump to the same live town after capture and reload");
                ExpectDigest(reportDate != freshDate && latest.DateStringAt(SimClock.TicksAbs) != freshDate,
                    "the recurrence fixture needs distinct earlier issue, fresh event and fresh issue dates");
                ExpectDigestChoices(issue.Choices, "the fresh raid choice lost the town or used the wrong date", latest);
                Log.Message($"[LivingWorld:test] notices digest repeat: {expected.Replace('\n', ' ')}");
            }
            finally
            {
                liveTown.SetFaction(originalOwner);
                town = liveTown;
            }
            var saved = log.Snapshot();
            log.RollbackAfter(first.id);
            ExpectDigest(log.Snapshot().plunderReports.Count == 0, "rollback retained the removed raid as prior context");
            log.Restore(saved);

            clock.DebugSetTicksGame(start + 34 * day);
            Raid("a raid at the cutoff.", captor);
            ExpectDigest(ForceDigestLetter(log).Text.Resolve().Contains("An earlier raid was reported", StringComparison.Ordinal), "a raid exactly 30 days old did not count");
            clock.DebugSetTicksGame(start + 65 * day);
            var expired = Raid("a raid after the cutoff.", captor);
            ExpectDigest(ForceDigestLetter(log).Text.Resolve().EndsWith(expired.text, StringComparison.Ordinal), "an expired raid supplied prior context");
            log.entries.Remove(expired);
            var afterPrune = Raid("a raid after the prior record was pruned.", captor);
            ExpectDigest(ForceDigestLetter(log).Text.Resolve().EndsWith(afterPrune.text, StringComparison.Ordinal), "a missing raid supplied prior context");
        }

        private static (ChronicleLog, Settlement) RoundTripDigest(ChronicleLog log, Settlement town, int raidId, int issueAbs)
        {
            (ChronicleLog chronicle, Settlement settlement) Read(string path)
            {
                ChronicleLog loaded = null;
                Settlement settlement = null;
                Scribe.loader.InitLoading(path);
                try
                {
                    Scribe_Deep.Look(ref loaded, "chronicle");
                    // Resolve the isolated town's owner against the live faction, without reloading or editing the world.
                    var refs = Scribe.loader.crossRefs;
                    var directory = (LoadedObjectDirectory)AccessTools.Field(typeof(CrossRefHandler), "loadedObjectDirectory").GetValue(refs);
                    directory.RegisterLoaded(town.Faction);
                    Scribe_Deep.Look(ref settlement, "town");
                }
                finally { Scribe.loader.FinalizeLoading(); }
                return (loaded, settlement);
            }

            string file = Path.GetTempFileName();
            try
            {
                Scribe.saver.InitSaving(file, "Block");
                try
                {
                    Scribe_Deep.Look(ref log, "chronicle");
                    Scribe_Deep.Look(ref town, "town");
                }
                finally { Scribe.saver.FinalizeSaving(); }
                var (loaded, settlement) = Read(file);
                ExpectDigest(settlement != null && settlement != town && settlement.ID == town.ID
                    && settlement.Faction == town.Faction && settlement.Tile == town.Tile,
                    "the captured town did not reload with its original ID, tile and new owner");
                var report = loaded.Snapshot().plunderReports[settlement.ID];
                ExpectDigest(report.entryId == raidId && report.issuedAbs == issueAbs, "prior context changed on round trip");
                var xml = XDocument.Load(file);
                xml.Root.Element("chronicle").Element("plunderReports").Remove();
                xml.Save(file);
                ExpectDigest(Read(file).chronicle.Snapshot().plunderReports.Count == 0, "legacy metadata did not start empty");
                return (loaded, settlement);
            }
            finally { File.Delete(file); }
        }

        /// <summary>The heading speaks of the radio only while the colony has a console with power.</summary>
        private static void ExerciseIntro(ChronicleLog log, PlanetTile home)
        {
            const string Travellers = "Travellers bring news from across the world:",
                Radio = "Travellers and radio chatter bring news from across the world:";
            string Heading()
            {
                log.Record(LWChronicleDefOf.LW_SettlementCaptured, DigestFixtureMark + " heading", null, tile: home, involvesPlayer: true);
                return ForceDigestLetter(log).Text.Resolve().Split('\n')[0].TrimEnd();
            }
            void Is(string expected, string when)
            {
                string heading = Heading();
                ExpectDigest(heading == expected, $"{when} the heading was '{heading}'");
            }
            ExpectDigest(!Neighbourhood.HasRadio, "the test colony already has a radio");
            Is(Travellers, "without a console");
            using (var radio = new CommsHubChecks.RadioFixture())
            {
                radio.SetUp();
                radio.Console.SetFaction(Faction.OfPlayer);
                Is(Radio, "with a powered console");
                radio.Console.GetComp<CompPowerTrader>().PowerOn = false;
                Is(Travellers, "with a console without power");
            }
            Log.Message("[LivingWorld:test] notices digest: the heading names the radio only with a powered console");
        }

        private static void ExerciseDigest(ChronicleLog log, PlanetTile home, Settlement town, Settlement otherTown)
        {
            const int lostTown = int.MaxValue;
            Tuning.T.digestMaxLines = 3;
            Tuning.T.newsMajorWeight = 1f;
            ChronicleEntry Record(string text, Settlement site = null, Faction attacker = null, PlanetTile? tile = null,
                ChronicleEventDef kind = null) =>
                log.Record(kind ?? LWChronicleDefOf.LW_SettlementPlundered, DigestFixtureMark + " " + text,
                    attacker, wo: site, tile: tile ?? home, involvesPlayer: true);
            string Fresh(ChronicleEntry e, ChronicleEntry previous, string detail = null) => $"New raid on {e.DateString}. {e.text}\n"
                + (detail == null ? "" : detail + "\n")
                + $"An earlier raid was reported on {previous.DateString}."; // These issues all go out on the day of the raids.

            var first = Record("first plunder", attacker: town.Faction);
            first.worldObjectId = lostTown;
            first.placeName = "Old Crossing";
            var single = Record("another town was plundered", town);
            var latest = Record("latest plunder", attacker: otherTown.Faction, tile: town.Tile);
            latest.worldObjectId = lostTown;
            latest.placeName = "Mill Crossing";
            var capture = Record("Mill Crossing was captured", kind: LWChronicleDefOf.LW_SettlementCaptured);
            capture.worldObjectId = lostTown;
            Record("hidden plunder one", otherTown);
            Record("hidden plunder two", otherTown);
            Record("hidden plunder with no town");
            var raw = log.entries.Select(e => (e, e.text)).ToArray();
            ChoiceLetter issue = ForceDigestLetter(log);
            string[] issueRows = Bullets(issue);
            string grouped = $"Mill Crossing was plundered twice, once by {town.Faction.Name} and once by {otherTown.Faction.Name} (latest: {latest.DateString}).";
            ExpectDigest(issueRows.SequenceEqual(new[] { grouped, single.text, capture.text }), "the first issue did not name both attackers and retain the separate town and capture");
            ExpectDigest(issue.Text.Resolve().StartsWith("LW_DigestIntro".Translate().Resolve()) && issue.lookTargets.PrimaryTarget == first.Target
                && first.Target.Tile == home && first.Target != latest.Target, "the issue lost its intro or the first member's recorded-tile jump");
            ExpectDigest(issue.Text.Resolve().EndsWith("LW_DigestMore".Translate(3).Resolve()), "overflow did not count the three hidden events");
            ExpectDigest(log.entries.Select(e => (e, e.text)).SequenceEqual(raw), "the raw records changed");

            var next = Record("new issue plunder");
            next.worldObjectId = lostTown;
            var unknownOne = Record("unknown town one");
            var unknownTwo = Record("unknown town two");
            var unknownIssue = ForceDigestLetter(log);
            ExpectDigest(Bullets(unknownIssue).SequenceEqual(new[] { Fresh(next, latest), unknownOne.text, unknownTwo.text }), "plunders merged across issues or by tile alone");
            ExpectDigestChoices(unknownIssue.Choices, "unknown-town raids gained history choices");

            var firstVisible = Record("first visible plunder after the cap", otherTown, town.Faction, tile: latest.tile);
            Find.LetterStack.ReceiveLetter("LW_DigestLabel".Translate(), firstVisible.text, LetterDefOf.NeutralEvent, new LookTargets(firstVisible.Target));
            ExpectDigest(Bullets(ForceDigestLetter(log)).SequenceEqual(new[] { firstVisible.text }), "a capped raid, another town on the same tile, or a foreign letter supplied prior context");

            Tuning.T.digestMaxLines = 1;
            var visible = Record("visible unknown-town raid");
            Record("hidden fresh raid on a previously reported town", otherTown, town.Faction);
            var overflow = ForceDigestLetter(log);
            ExpectDigest(Bullets(overflow).SequenceEqual(new[] { visible.text })
                && overflow.Text.Resolve().EndsWith("LW_DigestMore".Translate(1).Resolve())
                && log.Snapshot().plunderReports[otherTown.ID].entryId == firstVisible.id, "the fresh raid was not below the digest cap");
            ExpectDigestChoices(overflow.Choices, "a hidden fresh raid gained a history choice");
            Tuning.T.digestMaxLines = 3;

            Record("repeat plunder one", town, otherTown.Faction);
            var repeat = Record("repeat plunder two", town, otherTown.Faction);
            string[] repeatRows = Bullets(ForceDigestLetter(log));
            ExpectDigest(repeatRows.SequenceEqual(new[] { Fresh(repeat, single, $"This news covers 2 raids on this town, twice by {otherTown.Faction.Name}.") }),
                "the repeat did not count both plunders under one faction name");

            Record("first plunder by one faction", town, otherTown.Faction);
            Record("plunder by another faction", town, town.Faction);
            var third = Record("second plunder by the first faction", town, otherTown.Faction);
            var multiAttacker = Bullets(ForceDigestLetter(log)).Single();
            ExpectDigest(multiAttacker == Fresh(third, repeat,
                $"This news covers 3 raids on this town, twice by {otherTown.Faction.Name} and once by {town.Faction.Name}."),
                "the grouped repeat did not count raids separately for each attacker");

            var unresolved = Record("the Lost Company plundered the town", town);
            unresolved.factionA = int.MaxValue;
            var resolved = Record("a known faction later plundered the town", town, otherTown.Faction);
            var fallback = Bullets(ForceDigestLetter(log)).Single();
            ExpectDigest(fallback == Fresh(resolved, third,
                $"This news covers 2 raids on this town, once by {otherTown.Faction.Name}.\n{unresolved.text}"),
                "the grouped repeat lost the recorded report for a missing faction");

            Record("old plunder before town labels were saved", attacker: town.Faction).worldObjectId = lostTown;
            var old = Record("latest plunder before town labels were saved", attacker: town.Faction);
            old.worldObjectId = lostTown;
            ExpectDigest(Bullets(ForceDigestLetter(log)).Single() == Fresh(old, next, $"This news covers 2 raids on this town, twice by {town.Faction.Name}."),
                "an older entry with no town label did not fall back to its latest original report");

            var followed = LivingWorldComponent.Instance.followed;
            followed.Add(new FollowKey { kind = FollowKind.Town, id = town.ID, label = town.Label });
            var reports = new[] { Record("first followed plunder", town).text, Record("second followed plunder", town).text };
            int beforeFollow = Find.LetterStack.LettersListForReading.Count;
            log.ForceDigest();
            var delivered = Find.LetterStack.LettersListForReading.Skip(beforeFollow).OfType<ChoiceLetter>().ToArray();
            ExpectDigest(delivered.Select(l => l.Text.Resolve()).SequenceEqual(reports)
                && delivered.All(l => l.Label == "LW_FollowLetterLabel".Translate(town.Label) && l.lookTargets.PrimaryTarget.WorldObject == town)
                && log.PendingDigest.Count == 0 && log.Snapshot().plunderReports[town.ID].entryId == resolved.id,
                "Follow did not deliver both individual plunders or changed digest context");
            foreach (var receipt in delivered) ExpectDigestChoices(receipt.Choices, "a Follow receipt gained a digest history choice");
            Log.Message($"[LivingWorld:test] notices digest: {issueRows[0]}\n[LivingWorld:test] notices digest: {repeatRows[0]}");
            Log.Message($"[LivingWorld:test] notices digest attackers: {multiAttacker.Replace('\n', ' ')}\n[LivingWorld:test] notices digest fallback: {fallback.Replace('\n', ' ')}");
        }
    }
}
