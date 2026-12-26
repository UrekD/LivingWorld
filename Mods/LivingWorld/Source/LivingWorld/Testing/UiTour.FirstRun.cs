using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        // Shows the new world's landing letter and its empty Chronicle states.
        static partial void AddFirstRunSteps(List<(string, Action)> steps)
        {
            steps.Add(("first-run-letter", FirstRunLetter));
            steps.Add(("chronicle-empty-people", () => ChronicleEmptyPage(7, "people")));
            steps.Add(("chronicle-empty-people-group", ShowPeopleGroup));
            steps.Add(("chronicle-empty-legends", () => ChronicleEmptyPage(8, "legends")));
            steps.Add(("chronicle-empty-news", () =>
            {
                // Fast-forward past the opening hours first, so the bridge raid does not land in the staged empty log.
                int until = Find.TickManager.TicksGame + GenDate.TicksPerHour * 3;
                while (Find.TickManager.TicksGame < until && LivingWorld.Bridge.StatWarBands == 0)
                    Find.TickManager.DoSingleTick();
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                LongEventDrain.Drain("tour");
                ChronicleEmptyPage(0, "news", StageEmptyNews);
            }));
            steps.Add(("first-run-clean", () =>
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                RestoreStagedNews();
                Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), doCloseSound: false);
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                Find.WindowStack.TryRemove(typeof(Dialog_MessageBox), doCloseSound: false);
            }));
        }

        private static void FirstRunLetter()
        {
            string label = "LW_FirstRun_LetterLabel".Translate().Resolve();
            Letter letter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => l.Label.Resolve() == label)
                ?? Find.Archive.ArchivablesListForReading.OfType<Letter>().FirstOrDefault(l => l.Label.Resolve() == label);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Log.Message($"[LivingWorld:ui] first-run letter: {(letter == null ? "MISSING" : $"'{letter.Label.Resolve()}'")}, key {(comp != null && comp.firstRunLetterSent ? "sent" : "unsent")}, history running: {WorldHistory.Running}");
            if (letter == null)
            {
                Log.Error("[LivingWorld:ui] the first-run letter is missing on a new world");
                return;
            }
            (letter as ChoiceLetter)?.OpenLetter();
        }

        /// <summary>Opens a Chronicle page for the shot; <paramref name="pre"/> stages its empty state first.</summary>
        private static void ChronicleEmptyPage(int pageIndex, string name, Action pre = null)
        {
            CloseOpenFirstRunLetter();
            MainButtonDef chronicle = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
            MainTabWindow_Chronicle window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>();
            List<ChroniclePage> pages = window == null ? null : Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            if (window == null || pages == null || pageIndex >= pages.Count)
            {
                Log.Error($"[LivingWorld:ui] {name} empty state: the Chronicle page was not found");
                return;
            }
            if (name == "people") Log.Message($"[LivingWorld:ui] {name} empty state: {LivingWorldComponent.Instance?.figures.Count ?? -1} figures of note");
            pre?.Invoke();
            window.SelectPage(pageIndex);
            Log.Message($"[LivingWorld:ui] {name} empty state: open on '{pages[pageIndex].Label}'");
        }

        /// <summary>Closes the first-run letter (dialog window + stack entry) so the empty-state shots are not
        /// overlapped by it; the tour's own CleanUpConflict pattern.</summary>
        private static void CloseOpenFirstRunLetter()
        {
            string label = "LW_FirstRun_LetterLabel".Translate().Resolve();
            Letter letter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => l.Label.Resolve() == label);
            if (letter != null && Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
            CloseDialogs();
        }

        private static List<ChronicleEntry> stagedNews;

        /// <summary>A fresh world's news is never empty (the opening war bands already made it so), so the shot stages
        /// the empty state by putting the log aside; first-run-clean puts it back.</summary>
        private static void StageEmptyNews()
        {
            ChronicleLog log = LivingWorldComponent.Instance?.chronicle;
            if (log == null || stagedNews != null) return;
            stagedNews = new List<ChronicleEntry>(log.entries);
            log.entries.Clear();
            log.Revision++;
            Log.Message($"[LivingWorld:ui] news empty state: staged, {stagedNews.Count} entries put aside");
        }

        private static void RestoreStagedNews()
        {
            if (stagedNews == null) return;
            ChronicleLog log = LivingWorldComponent.Instance?.chronicle;
            if (log != null)
            {
                log.entries.AddRange(stagedNews);
                log.Revision++;
            }
            stagedNews = null;
        }
    }
}