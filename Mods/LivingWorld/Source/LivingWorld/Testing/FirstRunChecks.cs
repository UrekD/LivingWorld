using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>The first-run letter (sent once) and the conflict acknowledgment (a persisted set).</summary>
    internal static class FirstRunChecks
    {
        // Observations from the letter's own hooks (cheap statics, no behaviour).
        private static int tailRuns;
        private static bool keyWrittenAtLanding;
        private static bool noHistory;
        private static int letterSends;
        private static bool runningAtSend;

        private static int firstRunLettersAtBegin = -1;
        private static int firstRunLettersAtSave = -1;
        private static string ackAtSave;
        private static Letter conflictLetterAtSave;
        private static int conflictLettersAtSave = -1;
        private static bool reloadChecked;
        private const string CrossSlot = "LW-cross-B";
        private static bool secondLoadArmed;
        private static string crossAckA, crossAckB;
        private static readonly List<string> crossSlots = new List<string>();
        internal static int CrossLoadChecksRun;

        internal static void Register()
        {
            if (AutoTest.Plan == "history-prelanding") // the letter is written on the site page there and learns its place at the landing
            {
                AutoTest.OnBegin.Add(LandingText);
                AutoTest.Checks.Add(() => errors);
            }
            if (AutoTest.Plan is not ("history" or "normal" or "secondslot")) return;
            AutoTest.OnBegin.Add(OnBegin);
            AutoTest.BeforeSave.Add(BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Checks);
        }

        /// <summary>Counts the landings and notes whether the landing wrote the first-run key.</summary>
        internal static void OnLanded(LivingWorldComponent comp)
        {
            tailRuns++;
            keyWrittenAtLanding = comp != null && comp.firstRunLetterSent;
        }

        /// <summary>Called at the letter's actual send: the run must never send while a history runs.</summary>
        internal static void OnLetterSend()
        {
            letterSends++;
            runningAtSend = WorldHistory.Running;
        }

        private static int LettersWithLabel(string labelKey)
        {
            string label = labelKey.Translate().Resolve();
            return Find.LetterStack.LettersListForReading.Count(l => string.Equals(l.Label.Resolve(), label, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The run's first frame: the letter of the landing must already be the one and only first-run letter
        /// (counted in the stack, the player-facing surface; later checks may clean letters up, so the count is taken here).</summary>
        private static void OnBegin()
        {
            firstRunLettersAtBegin = LettersWithLabel("LW_FirstRun_LetterLabel");
            LandingText();
            noHistory = LivingWorldMod.Settings.historyYears <= 0;
            Log.Message($"[LivingWorld:test] F1 at begin: {firstRunLettersAtBegin} first-run letters in the stack");
        }

        /// <summary>The letter names the nearest towns in order, each with its distance, its people and how they stand to the colony, and opens the Region page.</summary>
        private static void LandingText()
        {
            var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_FirstRun>().FirstOrDefault();
            Map home = Neighbourhood.Home;
            if (letter == null || home == null)
            {
                errors.Add($"F6 letter {letter != null}, colony {home != null}: the landing text was not checked");
                return;
            }
            string text = letter.Text.Resolve();
            float Tiles(Settlement s) => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
            List<Settlement> near = Find.WorldObjects.Settlements.Where(s => s.GetComponent<CompSettlementLife>()?.Active == true && s.Tile.Layer == home.Tile.Layer)
                .OrderBy(Tiles).ThenBy(s => s.ID).Take(3).ToList();
            if (near.Count < 3) errors.Add($"F6 only {near.Count} towns near the colony");
            string expected = "LW_FirstRun_Near".Translate().Resolve();
            foreach (Settlement s in near)
            {
                string standing = s.Faction.PlayerRelationKind switch
                {
                    FactionRelationKind.Hostile => "your enemies",
                    FactionRelationKind.Ally => "your friends",
                    _ => "neither friends nor enemies",
                };
                int tiles = UnityEngine.Mathf.RoundToInt(Tiles(s));
                expected += $"\n  - {s.Label}, {tiles} {(tiles == 1 ? "tile" : "tiles")} away. Its people, {s.Faction.Name}, are {standing}.";
            }
            if (!text.Contains(expected, StringComparison.OrdinalIgnoreCase)) errors.Add($"F6 the welcome letter does not say where the colony landed: '{text}', expected '{expected}'");
            if (text.Contains("{NEAR}")) errors.Add("F6 the welcome letter shows an unfilled place");

            var tab = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle").TabWindow as MainTabWindow_Chronicle;
            var region = HarmonyLib.Traverse.Create(tab).Field("regionPage").GetValue<Page_Region>();
            tab.SelectPage<Page_News>();
            letter.Choices.First().action();
            if (region == null || !tab.IsShowing(region)) errors.Add("F6 the welcome letter does not open the Region page");
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        }

        /// <summary>Diagnostic: every letter of ours in the stack, the queue and the archive (the run log shows when one goes).</summary>
        private static void DumpOurs(string when)
        {
            string Stack() => string.Join(", ", Find.LetterStack.LettersListForReading.Where(l => l.GetType().Assembly == typeof(LivingWorldMod).Assembly).Select(l => l.GetType().Name + " '" + l.Label.Resolve() + "'"));
            string Archive() => string.Join(", ", Find.Archive.ArchivablesListForReading.OfType<Letter>().Where(l => l.GetType().Assembly == typeof(LivingWorldMod).Assembly).Select(l => l.GetType().Name + " '" + l.Label.Resolve() + "'"));
            Log.Message($"[LivingWorld:test] F-dump {when}: stack [{Stack()}] archive [{Archive()}]");
        }

        private static void RemoveLetter(Letter letter)
        {
            if (letter == null) return;
            if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
            Find.Archive.Remove(letter);
        }

        /// <summary>Stages a conflict, optionally persists a second slot with another set's acknowledgment, and
        /// leaves the first state for the save and reload this fixture checks.</summary>
        private static void BeforeSave()
        {
            DumpOurs("before save");
            firstRunLettersAtSave = LettersWithLabel("LW_FirstRun_LetterLabel");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            IncompatibleMods.TestActive.Add("rimwar");
            IncompatibleMods.Invalidate();
            conflictLetterAtSave = IncompatibleMods.Notify_GameReady();
            if (conflictLetterAtSave == null) errors.Add("F2 the staged conflict sent no letter before the save");
            ackAtSave = comp?.conflictAck;
            conflictLettersAtSave = LettersWithLabel("LW_Conflict_LetterLabel");
            // The cross-save case: a second real save persists another conflict set's acknowledgment; the harness
            // loads it after the first reload's checks, then the main save again.
            secondLoadArmed = AutoTest.Plan == "history" && AutoTest.SecondLoadName == null;
            if (AutoTest.Plan == "history" && !secondLoadArmed)
                errors.Add($"F4 the cross-save case cannot arm: a check class already named slot '{AutoTest.SecondLoadName}'");
            if (secondLoadArmed)
            {
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.TestActive.Add("thenews");
                IncompatibleMods.Invalidate();
                Letter other = IncompatibleMods.Notify_GameReady();
                if (other != null) RemoveLetter(other);
                crossAckB = PersistSlot(CrossSlot);
                if (crossAckB.NullOrEmpty() || crossAckB == ackAtSave)
                    errors.Add($"F4 the second save slot persisted no distinct acknowledgment (B='{crossAckB ?? "(none)"}', A='{ackAtSave ?? "(none)"}')");
            }
            else
            {
                // A second conflict set, acknowledged by a second real save, so the two slots carry different acknowledgments.
                crossAckA = PersistSlot("LW-cross-A");
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.TestActive.Add("thenews");
                IncompatibleMods.Invalidate();
                Letter other = IncompatibleMods.Notify_GameReady();
                if (other != null) RemoveLetter(other);
                crossAckB = PersistSlot("LW-cross-B");
            }
            // Leave the first state for the save and reload this fixture checks.
            IncompatibleMods.TestActive.Clear();
            IncompatibleMods.TestActive.Add("rimwar");
            IncompatibleMods.Invalidate();
            if (comp != null) comp.conflictAck = ackAtSave;
            // Registered for every plan: a foreign slot's second load must reach the hook and be counted there, inert.
            AutoTest.AfterSecondLoad.Add(() => CrossSaveAfterLoad(LivingWorldComponent.Instance));
            if (secondLoadArmed) AutoTest.SecondLoadName = CrossSlot;
        }

        /// <summary>Saves the live world under a private name and returns the conflict acknowledgment its component persisted.</summary>
        private static string PersistSlot(string name)
        {
            crossSlots.Add(name);
            GameDataSaveLoader.SaveGame(name);
            string path = GenFilePaths.FilePathForSavedGame(name);
            if (!File.Exists(path))
            {
                errors.Add($"F4 the save slot '{name}' was not written");
                return null;
            }
            return ReadSlotAck(name);
        }

        private static string ReadSlotAck(string name)
        {
            string path = GenFilePaths.FilePathForSavedGame(name);
            if (!File.Exists(path)) return null;
            XElement component = XDocument.Load(path).Root.Element("game").Element("world").Element("components")
                .Elements("li").Single(x => (string)x.Attribute("Class") == typeof(LivingWorldComponent).FullName);
            return (string)component.Element("lw_conflictAck");
        }

        private static void AfterReload()
        {
            DumpOurs("after reload");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) return;
            // A loaded world's history is done: the letter must not fire for it, and the one from generation is the only one.
            int firstRun = LettersWithLabel("LW_FirstRun_LetterLabel");
            if (firstRun != firstRunLettersAtSave || firstRun != 1)
                errors.Add($"F1 after the reload there are {firstRun} first-run letters in the stack, expected the {firstRunLettersAtSave} the save kept");
            if (comp.conflictAck != ackAtSave)
                errors.Add($"F2 the conflict acknowledgment did not round-trip: '{comp.conflictAck ?? "(none)"}', expected '{ackAtSave ?? "(none)"}'");
            int conflictNow = LettersWithLabel("LW_Conflict_LetterLabel");
            if (conflictNow != conflictLettersAtSave)
                errors.Add($"F2 a reload sent another conflict letter: {conflictLettersAtSave} before, {conflictNow} after");
            if (!secondLoadArmed)
            {
                CrossSaveAfterReload(comp);
                RemoveLetter(conflictLetterAtSave);
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.Invalidate();
                reloadChecked = true;
                return;
            }
            RemoveLetter(conflictLetterAtSave);
            reloadChecked = true;
            // Stage the second slot's conflict set for the harness's second load. The cached lines stay on purpose:
            // the load path has to drop them, which is what this case proves.
            IncompatibleMods.TestActive.Clear();
            IncompatibleMods.TestActive.Add("thenews");
        }

        /// <summary>The real A -> B case: the loaded world shows its own conflict line and an acknowledgment from its
        /// own file, with no line of the first save and no second first-run letter.</summary>
        private static void CrossSaveAfterLoad(LivingWorldComponent comp)
        {
            // Counted before the guard: the foreign-slot coverage reads this to prove the hook stayed inert.
            CrossLoadChecksRun++;
            if (!secondLoadArmed) return;
            if (!string.Equals(AutoTest.SecondLoadName, CrossSlot, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"F5 the second load ran for slot '{AutoTest.SecondLoadName}', not the armed '{CrossSlot}'");
                return;
            }
            DumpOurs("after second load");
            if (comp == null)
            {
                errors.Add("F5 the second load left no component");
                return;
            }
            List<string> lines = IncompatibleMods.Lines().ToList();
            string lineB = "LW_Conflict_TheNews".Translate().Resolve();
            string lineA = "LW_Conflict_RimWar".Translate().Resolve();
            if (!lines.Contains(lineB))
                errors.Add($"F5 the second load's conflict line is missing, the cache kept the first save's: [{string.Join(", ", lines)}]");
            if (lines.Contains(lineA))
                errors.Add($"F5 the first save's cached line '{lineA}' survived into the second load");
            string ackFromFile = ReadSlotAck(CrossSlot);
            if (ackFromFile == null)
                errors.Add($"F5 the slot '{CrossSlot}' was gone before the second load's checks");
            else if (comp.conflictAck != ackFromFile)
                errors.Add($"F5 the acknowledgment did not come from the second save's file: '{comp.conflictAck ?? "(none)"}', the file holds '{ackFromFile}'");
            int firstRun = LettersWithLabel("LW_FirstRun_LetterLabel");
            if (firstRun != 1)
                errors.Add($"F5 the second load left {firstRun} first-run letters in the stack, expected 1");
            if (letterSends != 1)
                errors.Add($"F5 the second load sent another letter: {letterSends} total, expected 1");
            LWLog.Message($"[LivingWorld:test] F5 second load: lines [{string.Join(", ", lines)}], ack '{comp.conflictAck ?? "(none)"}' from the slot file '{ackFromFile ?? "(gone)"}'");
            // Back to the first save's set, so the harness's restore load acknowledges its own, and drop the slot file.
            IncompatibleMods.TestActive.Clear();
            IncompatibleMods.TestActive.Add("rimwar");
            IncompatibleMods.Invalidate();
            string path = GenFilePaths.FilePathForSavedGame(CrossSlot);
            if (File.Exists(path)) File.Delete(path);
        }

        private static readonly List<string> errors = new List<string>();

        private static IEnumerable<string> Checks()
        {
            DumpOurs("at evaluate");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null)
            {
                yield return "F1 no component at the end of the run";
                yield break;
            }
            // The letter came exactly once and never while a history ran; a world without history years gets it, and no history.
            int landings = noHistory ? 0 : 1;
            if (tailRuns != landings) yield return $"F1 the history landed {tailRuns} times, expected exactly {landings}";
            if (noHistory && comp.chronicle.entries.Any(e => e.defName == "LW_StoryBegins")) yield return "F1 a world without history years recorded a history";
            if (letterSends != 1) yield return $"F1 the letter was sent {letterSends} times, expected exactly 1";
            if (runningAtSend) yield return "F1 the letter was sent while a history was still running";
            if (!noHistory && !keyWrittenAtLanding) yield return "F1 the letter was not sent at the landing";
            if (!comp.firstRunLetterSent) yield return "F1 the first-run key was not written on the component";
            if (firstRunLettersAtBegin != 1) yield return $"F1 the run began with {firstRunLettersAtBegin} first-run letters in the stack, expected 1";
            if (!reloadChecked) yield return "F1 the midpoint reload never ran, the round-trip cases are unproven";
            foreach (string e in ConflictFixture(comp)) yield return e;
            foreach (string e in errors) yield return e;
        }

        /// <summary>The reloaded save acknowledges one conflict set and its line stays in the static cache; a second,
        /// different set in the same session must drop that line, send its own letter and acknowledge its own set.</summary>
        private static void CrossSaveAfterReload(LivingWorldComponent comp)
        {
            var made = new List<Letter>();
            try
            {
                if (crossAckA.NullOrEmpty() || crossAckB.NullOrEmpty())
                    errors.Add($"F4 a save slot persisted no acknowledgment (A='{crossAckA ?? "(none)"}', B='{crossAckB ?? "(none)"}')");
                else if (crossAckA == crossAckB)
                    errors.Add($"F4 the two save slots persisted the same acknowledgment '{crossAckA}'");
                // Cache the reloaded save's line, then activate a different set without invalidating, so the cached line
                // below is what the notice has to drop rather than reuse.
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.TestActive.Add("rimwar");
                IncompatibleMods.Invalidate();
                string lineA = IncompatibleMods.Lines().FirstOrDefault() ?? "";
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.TestActive.Add("thenews");
                string setB = IncompatibleMods.ConflictSet();
                if (lineA.Length == 0 || setB == comp.conflictAck)
                {
                    errors.Add($"F4 the two conflict states do not differ (acked='{comp.conflictAck}', B='{setB}', line='{lineA}')");
                    return;
                }
                Letter b = IncompatibleMods.Notify_GameReady();
                if (b == null)
                {
                    errors.Add("F4 the different conflict set sent no letter");
                    return;
                }
                made.Add(b);
                string text = (b as ChoiceLetter)?.Text.Resolve() ?? "";
                if (text.IndexOf("LW_Conflict_TheNews".Translate().Resolve(), StringComparison.OrdinalIgnoreCase) < 0)
                    errors.Add($"F4 the different set's letter does not carry its own conflict's line: '{text}'");
                if (text.IndexOf(lineA, StringComparison.OrdinalIgnoreCase) >= 0)
                    errors.Add($"F4 the letter leaked the reloaded save's cached line '{lineA}'");
                if (comp.conflictAck != setB)
                    errors.Add($"F4 the letter did not acknowledge its own set: '{comp.conflictAck ?? "(none)"}', expected '{setB}'");
                LWLog.Message($"[LivingWorld:test] F4 cross-save after reload: the cached line was dropped, the new set acknowledged ('{comp.conflictAck}')");
            }
            finally
            {
                foreach (Letter l in made) RemoveLetter(l);
                foreach (string name in crossSlots)
                {
                    string path = GenFilePaths.FilePathForSavedGame(name);
                    if (File.Exists(path)) File.Delete(path);
                }
                crossSlots.Clear();
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.Invalidate();
                comp.conflictAck = ackAtSave;
            }
        }

        /// <summary>The conflict letter's own cases: a changed set and a worker-only conflict send again, an unchanged
        /// set sends nothing, and the cached lines of one state never decide the next.</summary>
        private static IEnumerable<string> ConflictFixture(LivingWorldComponent comp)
        {
            string ackWas = comp.conflictAck;
            // The fixture starts unacked: the cases below prove "differs from the ack -> send", not "differs from nothing".
            comp.conflictAck = null;
            var made = new List<Letter>();
            try
            {
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.TestActive.Add("rimwar");
                IncompatibleMods.Invalidate();
                Letter first = IncompatibleMods.Notify_GameReady();
                if (first == null) yield return "F3 the made-up conflict sent no letter";
                else made.Add(first);
                string ackOne = comp.conflictAck;
                if (first != null && ackOne == null) yield return "F3 sending the letter did not write the acknowledgment";
                Letter unchanged = IncompatibleMods.Notify_GameReady();
                if (unchanged != null)
                {
                    made.Add(unchanged);
                    yield return "F3 an unchanged conflict set sent another letter";
                }
                // Widen the set WITHOUT invalidating: the notice must still see the new conflict (it drops the cache first).
                IncompatibleMods.TestActive.Add("wdx");
                Letter widened = IncompatibleMods.Notify_GameReady();
                if (widened == null) yield return "F3 a changed conflict set sent no letter (the cached lines leaked)";
                else made.Add(widened);
                if (widened != null && comp.conflictAck == ackOne) yield return "F3 the acknowledgment did not follow the changed set";
                string wideText = (widened as ChoiceLetter)?.Text.Resolve() ?? "";
                if (widened != null && wideText.IndexOf("LW_Conflict_WorldDomination".Translate().Resolve(), StringComparison.OrdinalIgnoreCase) < 0)
                    yield return $"F3 the widened letter does not carry the new conflict's line: '{wideText}'";
                // Worker-only conflict: no package key active, a foreign worker on a swapped incident.
                IncidentDef raid = IncidentDefOf.RaidEnemy;
                Type wasWorker = raid.workerClass;
                try
                {
                    IncompatibleMods.TestActive.Clear();
                    raid.workerClass = typeof(IncidentWorker_OrbitalTraderArrival);
                    IncompatibleMods.Invalidate();
                    Letter worker = IncompatibleMods.Notify_GameReady();
                    if (worker == null) yield return "F3 a worker-only conflict sent no letter";
                    else made.Add(worker);
                }
                finally
                {
                    raid.workerClass = wasWorker;
                    IncompatibleMods.Invalidate();
                }
                Letter cleared = IncompatibleMods.Notify_GameReady();
                if (cleared != null)
                {
                    made.Add(cleared);
                    yield return "F3 the restored workers sent a letter";
                }
                // An empty set drops the acknowledgment: the same conflicts returning must warn again.
                IncompatibleMods.TestActive.Add("rimwar");
                IncompatibleMods.Invalidate();
                Letter acked = IncompatibleMods.Notify_GameReady();
                if (acked == null) yield return "F3 the made-up conflict sent no letter after the worker cases";
                else made.Add(acked);
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.Invalidate();
                Letter empty = IncompatibleMods.Notify_GameReady();
                if (empty != null)
                {
                    made.Add(empty);
                    yield return "F3 an empty conflict set sent a letter";
                }
                if (comp.conflictAck != null) yield return "F3 the empty set kept the old acknowledgment";
                IncompatibleMods.TestActive.Add("rimwar");
                IncompatibleMods.Invalidate();
                Letter returned = IncompatibleMods.Notify_GameReady();
                if (returned == null) yield return "F3 the same conflict set returning after an empty set sent no letter";
                else made.Add(returned);
            }
            finally
            {
                foreach (Letter l in made) RemoveLetter(l);
                IncompatibleMods.TestActive.Clear();
                IncompatibleMods.Invalidate();
                comp.conflictAck = ackWas;
            }
        }
    }
}