using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        private static DiaOption digestTourChoice;
        private static ChronicleEntry digestTourRaid;
        private static Game digestTourGame;
        private static bool InDigestTourGame => digestTourGame != null && Current.ProgramState == ProgramState.Playing
            && ReferenceEquals(digestTourGame, Current.Game);

        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class NoticesDigestTour
        {
            internal static bool Prepare() =>
                (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                    ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            private static void Postfix()
            {
                steps.Insert(endTraceStep++, ("plunder-digest", OpenDigest));
                steps.Insert(endTraceStep++, ("plunder-history", OpenHistory));
            }

            private static void OpenDigest()
            {
                if (Neighbourhood.Home == null)
                    throw new InvalidOperationException("Plunder digest tour requires a home colony");
                if (TraceContext.Live == null)
                    throw new InvalidOperationException("Plunder digest tour requires a live Chronicle");
                var town = AgencyChecks.TradeMemoryFixture.FindTown()?.Settlement
                    ?? throw new InvalidOperationException("Plunder digest tour requires an eligible market town");
                var origins = Find.WorldObjects.Settlements.Where(t => t.Faction is { IsPlayer: false } && t.Faction != town.Faction)
                    .DistinctBy(t => t.Faction).Take(2).ToArray();
                if (origins.Length < 2)
                    throw new InvalidOperationException("Plunder digest tour requires two other settlement factions");

                using var random = Rand.Block(0);
                CloseDialogs();
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                CameraJumper.TryHideWorld();
                var game = Current.Game;
                var clock = Find.TickManager;
                var speed = clock.CurTimeSpeed;
                var windows = Find.WindowStack;
                var letters = Find.LetterStack.LettersListForReading;
                var archive = Find.Archive.ArchivablesListForReading;
                int start = clock.TicksGame;
                (int letters, int archive)? fixtureCounts = null;
                var restoreLetters = NoticesChecks.PreserveDigestLetters();
                Action restoreFixture = null;
                HoldTraceFixture(() =>
                {
                    try
                    {
                        if (InDigestTourGame)
                        {
                            windows.TryRemove(typeof(DigestIncidentHistory.HistoryDialog), doCloseSound: false);
                            CloseDialogs();
                            if (fixtureCounts is { } counts && (clock.TicksGame != start || counts != (letters.Count, archive.Count)))
                                throw new InvalidOperationException("The plunder tour changed the live tick or receipt counts");
                        }
                    }
                    finally
                    {
                        try
                        {
                            try { restoreFixture?.Invoke(); }
                            finally { restoreLetters(); }
                            Log.Message($"[LivingWorld:ui] plunder fixture restored at tick {clock.TicksGame} with {letters.Count} letters and {archive.Count} archived receipts");
                        }
                        finally
                        {
                            bool restoreSpeed = InDigestTourGame;
                            digestTourChoice = null;
                            digestTourRaid = null;
                            digestTourGame = null;
                            if (restoreSpeed) clock.CurTimeSpeed = speed;
                        }
                    }
                }, throughStep: "plunder-history");
                digestTourGame = game;
                restoreFixture = NoticesChecks.InstallDigestFixture(out var log);
                if (!GameDataSaveLoader.SavingIsTemporarilyDisabled)
                    throw new InvalidOperationException("The plunder fixture allowed saving before the letter opened");
                clock.CurTimeSpeed = TimeSpeed.Paused;
                Log.Message($"[LivingWorld:ui] plunder fixture installed at tick {start} with {letters.Count} letters and {archive.Count} archived receipts");
                var def = LWChronicleDefOf.LW_SettlementPlundered;
                ChronicleEntry Record(Settlement origin) =>
                    log.Record(def, def.text.Formatted(origin.Faction.Name.Named("ATTACKER"), origin.Label.Named("ORIGIN"),
                        town.Label.Named("SETTLEMENT"), town.Faction.Name.Named("DEFENDER")).Resolve(), origin.Faction, town.Faction, town);
                Record(origins[0]);
                clock.DebugSetTicksGame(start + GenDate.TicksPerDay);
                NoticesChecks.ForceDigestLetter(log);
                clock.DebugSetTicksGame(start + 2 * GenDate.TicksPerDay);
                foreach (var origin in origins) digestTourRaid = Record(origin);
                var issue = NoticesChecks.ForceDigestLetter(log);
                clock.DebugSetTicksGame(start);
                fixtureCounts = (letters.Count, archive.Count);
                var options = NoticesChecks.OpenDigestOptions(issue);
                digestTourChoice = options.Skip(2).Single();
                if (NoticesChecks.DigestChoiceLabel(digestTourChoice) != $"View raid at {digestTourRaid.placeName} on {digestTourRaid.DateString}")
                    throw new InvalidOperationException("The plunder digest choice lost the recorded town or raid date");
                ExpectTraceRepaint(digestTourChoice.dialog, painted => painted.Count == 0);
            }

            private static void OpenHistory()
            {
                if (digestTourChoice == null) OpenDigest(); // A focused tour can start at the history step.
                using var random = Rand.Block(0);
                var clock = Find.TickManager;
                var windows = Find.WindowStack;
                var letter = digestTourChoice.dialog;
                try
                {
                    clock.CurTimeSpeed = TimeSpeed.Normal;
                    if (clock.CurTimeSpeed != TimeSpeed.Normal || !clock.Paused || !letter.forcePause || !windows.IsOpen(letter))
                        throw new InvalidOperationException("The plunder digest did not pause a running speed");
                    NoticesChecks.ActivateDigestOption(digestTourChoice);
                    var history = windows.WindowOfType<DigestIncidentHistory.HistoryDialog>();
                    if (history == null || windows.IsOpen(letter) || !history.forcePause || !clock.Paused || clock.CurTimeSpeed != TimeSpeed.Normal)
                        throw new InvalidOperationException("The plunder history did not keep the game paused at running speed after the letter closed");
                    ExpectTraceRepaint(history, painted => painted.FirstOrDefault() == digestTourRaid.text);
                }
                finally
                {
                    // Freeze the synthetic Chronicle between frames, including if someone closes the window.
                    clock.CurTimeSpeed = TimeSpeed.Paused;
                }
            }
        }

        // The tour's startup burst calls DoSingleTick directly, bypassing the game's pause.
        [HarmonyPatch(typeof(AutoTest), "RunTicksFor")]
        private static class SuspendDigestTourTickBurst
        {
            private static bool Prepare() => NoticesDigestTour.Prepare();
            private static bool Prefix() => !InDigestTourGame;
        }

        // The fixture survives both windows. Disable the save controls and block already queued saves.
        [HarmonyPatch(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SavingIsTemporarilyDisabled), MethodType.Getter)]
        private static class BlockDigestTourSaveControls
        {
            private static bool Prepare() => NoticesDigestTour.Prepare();
            private static void Postfix(ref bool __result) => __result |= InDigestTourGame;
        }

        [HarmonyPatch(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame))]
        private static class BlockDigestTourSave
        {
            private static bool Prepare() => NoticesDigestTour.Prepare();
            private static bool Prefix() => !InDigestTourGame;
        }

        [HarmonyPatch(typeof(Window), "InnerWindowOnGUI")]
        private static class NoticesDigestRepaint
        {
            private static bool Prepare() => NoticesDigestTour.Prepare();
            private static void Postfix(Window __instance, bool __runOriginal)
            {
                if (__runOriginal && ExpectsTraceRepaint(__instance) && Find.WindowStack.GetsInput(__instance))
                    TraceRepaint(__instance, __instance is DigestIncidentHistory.HistoryDialog history
                        ? history.Rows.Take(1).Select(e => e.text).ToArray() : Array.Empty<string>());
            }
        }
    }
}
