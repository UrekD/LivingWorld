using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class NoticesTermsTour
        {
            private static bool Prepare()
            {
                if (!GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) || plan.NullOrEmpty())
                    plan = Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");
                return plan == "uitour";
            }

            private static void Postfix()
            {
                // Keep the notices on the standard repaint path, immediately after the trace range.
                steps.Insert(endTraceStep, ("aid-request-terms", () => OpenTermsLetter(life =>
                {
                    int now = Find.TickManager.TicksGame;
                    return NoticesChecks.AidReceipt(life, new AidRequest
                    {
                        settlementId = life.Settlement.ID,
                        issuerFactionId = life.Settlement.Faction.loadID,
                        settlementName = life.Settlement.Label,
                        commodity = NoticesChecks.AidGood,
                        wanted = 350,
                        delivered = 50,
                        deadlineTicks = now + 15 * GenDate.TicksPerDay,
                    }, now);
                })));
                steps.Insert(endTraceStep + 1, ("commission-offer-terms", () => OpenTermsLetter(life => CommissionChecks.FundedTermsOffer(life, out _))));
            }
        }

        private static void OpenTermsLetter(Func<CompSettlementLife, ChoiceLetter> receive) =>
            OpenNoticeLetter(receive, HasOrderTerms, "an order letter is missing the five terms lines");

        /// <summary>Receives and opens a letter whose text must pass <paramref name="states"/>.</summary>
        private static void OpenNoticeLetter(Func<CompSettlementLife, ChoiceLetter> receive, Predicate<string> states, string missing)
        {
            CloseDialogs();
            CompSettlementLife life = AgencyChecks.TradeMemoryFixture.FindTown() ?? throw new InvalidOperationException("No notices tour town");
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            using var random = Rand.Block(0);
            ChoiceLetter letter = receive(life);
            string text = letter.Text.Resolve();
            if (!states(text)) Log.Error("[LivingWorld:ui] " + missing);
            Log.Message($"[LivingWorld:ui] terms letter: {text.Replace('\n', ' ')}");
            HoldTraceFixture(() =>
            {
                CloseDialogs();
                if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
                Find.Archive.Remove(letter);
            });
            letter.OpenLetter();
        }

        private static bool HasOrderTerms(string text) => text != null
            && text.Contains("Order: ") && text.Contains("\nPayment") && text.Contains("\nDue")
            && text.Contains("\nFill") && text.Contains("\nIf not");
    }
}
