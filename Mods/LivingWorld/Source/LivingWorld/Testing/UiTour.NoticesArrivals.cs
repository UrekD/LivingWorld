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
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class NoticesArrivalsTour
        {
            private static bool Prepare() =>
                (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                    ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            private static void Postfix()
            {
                steps.Insert(endTraceStep, ("merchant-departure-eta", OpenMerchantDeparture));
                steps.Insert(endTraceStep + 1, ("arrival-origin", OpenArrivalOrigin));
            }
        }

        private static void OpenArrivalOrigin()
        {
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            Map map = Find.AnyPlayerHomeMap;
            var town = NoticesChecks.DepartureTown(map) ?? throw new InvalidOperationException("No town for the arrival tour");
            var mark = BridgeChecks.AidMark.Take(map, departedPawns: true);
            var old = (Find.TickManager.CurTimeSpeed, Bridge.StatMerchants, Bridge.StatTradesArrived);
            var archived = Find.Archive.ArchivablesListForReading.ToHashSet();
            IArchivable[] added = Array.Empty<IArchivable>();
            HoldTraceFixture(() =>
            {
                CloseDialogs();
                var live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
                foreach (IArchivable notice in added)
                {
                    if (notice is Letter receipt) Find.LetterStack.RemoveLetter(receipt);
                    if (notice is Message message) live.Remove(message);
                    Find.Archive.Remove(notice);
                }
                mark.Cleanup(map);
                (Find.TickManager.CurTimeSpeed, Bridge.StatMerchants, Bridge.StatTradesArrived) = old;
            });
            Find.TickManager.Pause();
            StandardLetter letter;
            bool figures = LivingWorldMod.Stored.figures;
            using var random = Rand.Block(0);
            try
            {
                LivingWorldMod.Stored.figures = false;
                letter = NoticesChecks.ArriveForNotice(map, town);
            }
            finally
            {
                LivingWorldMod.Stored.figures = figures;
                added = Find.Archive.ArchivablesListForReading.Where(notice => !archived.Contains(notice)).ToArray();
            }
            if (letter?.Text.RawText.Contains(town.Label) != true) throw new InvalidOperationException("The tour arrival lacks its origin");
            letter.OpenLetter();
        }

        private static void OpenMerchantDeparture()
        {
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            Map map = Find.AnyPlayerHomeMap;
            var town = NoticesChecks.DepartureTown(map) ?? throw new InvalidOperationException("No town for the merchant ETA tour");
            var parms = new IncidentParms { target = map, faction = town.Faction, points = 300f };
            TimeSpeed previousSpeed = Find.TickManager.CurTimeSpeed;
            WorldParty party = null;
            Message receipt = null;
            HoldTraceFixture(() =>
            {
                CloseDialogs();
                if (receipt != null)
                {
                    Find.Archive.Remove(receipt);
                    AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages").Remove(receipt);
                }
                party?.Disband();
                Find.TickManager.CurTimeSpeed = previousSpeed;
            });
            Find.TickManager.Pause();
            using var random = Rand.Block(0);
            // Only a caravan the colony waits for sends a message.
            using (NoticesChecks.OrderAt(town))
                if (!NoticesChecks.DispatchPreferred(IncidentDefOf.TraderCaravanArrival, parms, town))
                    throw new InvalidOperationException("The merchant ETA tour could not dispatch a caravan");
            Bridge.StatMerchants--; // Exclude the fixture before other caravans set out during the tour.
            party = WorldParty.All.Single(p => p.deferredParms == parms);
            receipt = NoticesChecks.DepartureMessages(party).Single();
            ((IArchivable)receipt).OpenArchived();
        }
    }
}
