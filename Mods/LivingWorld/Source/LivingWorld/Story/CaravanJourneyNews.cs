using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>A quiet, event-driven recap for a player caravan that has been away for at least five days.</summary>
    public static class CaravanJourneyNews
    {
        private const int MinJourneyDays = 5;
        private const int MaxEntries = 2;

        // The archive survives a reload; the session cache also covers a live message culled from a full archive.
        private static Game lastGame;
        private static int lastMessageDay = -1;

        private static string Title => "LW_CaravanJourneyNewsTitle".Translate().Resolve();

        internal static void Arrived(Caravan caravan, Map map)
        {
            if (SimClock.InHistory || caravan == null || map == null || !caravan.IsPlayerControlled || !map.IsPlayerHome
                || caravan.creationGameTicks == -1) return; // -1: never set
            int nowGame = Find.TickManager.TicksGame;
            long elapsed = (long)nowGame - caravan.creationGameTicks;
            if (elapsed < (long)MinJourneyDays * GenDate.TicksPerDay || AlreadySentToday(nowGame)) return;

            long nowAbs = SimClock.TicksAbs;
            long startedAbs = nowAbs - elapsed;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.chronicle?.entries == null) return;
            List<ChronicleEntry> news = Select(comp.chronicle, map, startedAbs, nowAbs);
            if (news.Count == 0) return;

            // A message is one line and never wraps: one for each event.
            foreach (ChronicleEntry entry in news)
                MessageLines.Send(Title + ", " + "LW_CaravanJourneyNewsEntry".Translate(entry.DateString.Named("DATE"), Roots.Display(entry).Named("EVENT")).Resolve(),
                    new LookTargets(entry.Target), MessageTypeDefOf.SilentInput, historical: true);
            lastMessageDay = GenDate.DaysPassedAt(nowGame);
        }

        private static List<ChronicleEntry> Select(ChronicleLog log, Map map, long startedAbs, long nowAbs)
        {
            List<string> delivered = DeliveredLetters();
            int homeObject = map.Parent?.ID ?? -1;
            var candidates = new List<ChronicleEntry>();
            foreach (ChronicleEntry entry in log.entries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.defName) || string.IsNullOrEmpty(entry.text)
                    || entry.def.importance < ChronicleImportance.Notable || entry.involvesPlayer
                    || entry.tile == map.Tile || (homeObject >= 0 && entry.worldObjectId == homeObject)
                    || (long)entry.ticksAbs < startedAbs || (long)entry.ticksAbs > nowAbs
                    || Lettered(entry, delivered)) continue;
                candidates.Add(entry);
            }
            NewsRelevance.Sort(candidates, NewsRelevance.Build(map.Tile));
            if (candidates.Count > MaxEntries) candidates.RemoveRange(MaxEntries, candidates.Count - MaxEntries);
            return candidates;
        }

        private static List<string> DeliveredLetters()
        {
            var texts = new List<string>();
            void Add(IEnumerable<Letter> letters)
            {
                if (letters == null) return;
                foreach (Letter letter in letters)
                {
                    if (letter is not ChoiceLetter choice) continue;
                    string text = choice.Text.Resolve();
                    if (!string.IsNullOrEmpty(text)) texts.Add(text);
                }
            }
            Add(Find.LetterStack?.LettersListForReading);
            if (Find.Archive != null) Add(Find.Archive.ArchivablesListForReading.OfType<Letter>());
            return texts;
        }

        private static bool Lettered(ChronicleEntry entry, List<string> delivered)
        {
            foreach (string text in delivered)
                if (text.IndexOf(entry.text, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private static bool AlreadySentToday(int nowGame)
        {
            if (!ReferenceEquals(lastGame, Current.Game))
            {
                lastGame = Current.Game;
                lastMessageDay = -1;
            }
            int today = GenDate.DaysPassedAt(nowGame);
            if (lastMessageDay == today) return true;
            if (Find.Archive == null) return false;
            string marker = Title.CapitalizeFirst() + ",";
            foreach (IArchivable archivable in Find.Archive.ArchivablesListForReading)
            {
                if (archivable is not Message message || message.def != MessageTypeDefOf.SilentInput || message.text == null
                    || !message.text.StartsWith(marker, StringComparison.Ordinal)) continue;
                if (GenDate.DaysPassedAt(((IArchivable)message).CreatedTicksGame) == today) return true;
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(CaravanEnterMapUtility), nameof(CaravanEnterMapUtility.Enter), new[]
    {
        typeof(Caravan), typeof(Map), typeof(Func<Pawn, IntVec3>), typeof(CaravanDropInventoryMode), typeof(bool)
    })]
    public static class Patch_CaravanEnterMapUtility_Enter
    {
        public static void Prefix(Caravan caravan, Map map)
        {
            try
            {
                if (map != null && map.IsPlayerHome) CaravanJourneyNews.Arrived(caravan, map);
            }
            catch (Exception e)
            {
                LWLog.Error("caravan journey news: " + e);
            }
        }
    }
}
