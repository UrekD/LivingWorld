using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    internal static partial class NoticesChecks
    {
        static partial void RegisterMerchantEta()
        {
            var problems = new List<string> { "merchant ETA: the midpoint reload did not run the checks" };
            AutoTest.AfterReload.Add(() => CheckMerchantEta(problems));
            AutoTest.Checks.Add(() => problems);
        }

        internal static Settlement DepartureTown(Map map, bool visitors = false) => TraceContext.Live?.activeSettlements.Select(s => s.Settlement)
            .Where(t => !t.Faction.HostileTo(Faction.OfPlayer) && !SettlementOps.Protected(t)
                && (visitors ? Bridge.CanSendVisitors(t.Faction) : BridgeChecks.AidRig.SendsCaravans(t.Faction)))
            .Select(t => (town: t, distance: Find.WorldGrid.ApproxDistanceInTiles(t.Tile, map.Tile)))
            .Where(t => t.distance >= 10f && Find.WorldReachability.CanReach(t.town.Tile, map.Tile))
            .OrderBy(t => t.distance).Select(t => t.town).FirstOrDefault();

        internal static bool DispatchPreferred(IncidentDef def, IncidentParms parms, Settlement town)
        {
            bool visits = def == IncidentDefOf.VisitorGroup;
            var preferred = visits ? Bridge.PreferredVisitSource : Bridge.PreferredTradeSource;
            int faction = town.Faction.loadID;
            bool hadPreference = preferred.TryGetValue(faction, out int previous);
            preferred[faction] = town.ID;
            try { return visits ? Bridge.TryDispatchVisitors(def, parms) : Bridge.TryDispatchTraders(def, parms); }
            finally
            {
                if (hadPreference) preferred[faction] = previous;
                else preferred.Remove(faction);
            }
        }

        internal static IEnumerable<Message> DepartureMessages(WorldParty party) => Find.Archive.ArchivablesListForReading
            .OfType<Message>().Where(m => m.lookTargets?.PrimaryTarget.WorldObject == party && m.def == MessageTypeDefOf.NeutralEvent);

        private static void CheckMerchantEta(List<string> problems)
        {
            problems.Clear();
            void Expect(bool ok, string what) { if (!ok) problems.Add("merchant ETA: " + what); }
            using var random = Rand.Block(0);
            Map map = Find.AnyPlayerHomeMap;
            Settlement merchants = DepartureTown(map) ?? throw new InvalidOperationException("No town for the merchant ETA checks");
            Settlement visitors = DepartureTown(map, visitors: true) ?? throw new InvalidOperationException("No town for the visitor ETA check");
            var settings = LivingWorldMod.Stored;
            var old = (settings.merchantMaxHours, Tuning.T.traderRequestReach, RequestedTraders.TestLaunchFails,
                RequestedTraders.StatLaunched, Bridge.StatMerchants, Bridge.StatVisitors);
            var queue = Find.Storyteller.incidentQueue;
            var queued = AccessTools.FieldRefAccess<IncidentQueue, List<QueuedIncident>>(queue, "queuedIncidents");
            var live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            var archive = Find.Archive.ArchivablesListForReading;
            var snapshot = (queued: queued.ToArray(), live: live.ToArray(), archive: archive.ToArray(), parties: WorldParty.All.ToHashSet());
            int threshold = 6 * GenDate.TicksPerHour;
            try
            {
                Tuning.T.traderRequestReach = Find.WorldGrid.ApproxDistanceInTiles(merchants.Tile, map.Tile) + 1f;
                foreach (bool requested in new[] { false, true })
                    for (int eta = threshold - 1; eta <= threshold + 1; eta++)
                        CheckLaunch(IncidentDefOf.TraderCaravanArrival, merchants, eta, requested, eta >= threshold ? 1 : 0);
                CheckLaunch(IncidentDefOf.VisitorGroup, visitors, threshold - 1, requested: false, count: 1);
                RequestedTraders.TestLaunchFails = true;
                CheckLaunch(IncidentDefOf.TraderCaravanArrival, merchants, threshold + 1, requested: true, count: 0);
            }
            finally
            {
                foreach (WorldParty party in WorldParty.All.Where(p => !snapshot.parties.Contains(p)).ToArray()) party.Disband();
                queued.Clear(); queued.AddRange(snapshot.queued);
                live.Clear(); live.AddRange(snapshot.live);
                archive.Clear(); archive.AddRange(snapshot.archive);
                (settings.merchantMaxHours, Tuning.T.traderRequestReach, RequestedTraders.TestLaunchFails,
                    RequestedTraders.StatLaunched, Bridge.StatMerchants, Bridge.StatVisitors) = old;
            }

            void CheckLaunch(IncidentDef def, Settlement town, int eta, bool requested, int count)
            {
                var parms = new IncidentParms { target = map, faction = town.Faction, points = 300f, forced = requested };
                if (requested) parms.traderKind = town.Faction.def.caravanTraderKinds.First(k => k.requestable && k.TitleRequiredToTrade == null);
                settings.merchantMaxHours = eta / (float)GenDate.TicksPerHour;
                bool failed = RequestedTraders.TestLaunchFails;
                int requestTick = GenTicks.TicksGame + GenDate.TicksPerDay, before = archive.Count;
                string label = $"{def.defName} requested={requested} failed={failed} ETA={eta}";
                bool accepted = false;
                if (requested)
                    RequestedTraders.Run(() => accepted = queue.Add(def, requestTick, parms, 240000), town.Faction, town, map);
                else
                    accepted = DispatchPreferred(def, parms, town);
                WorldParty party = WorldParty.All.SingleOrDefault(p => p.deferredParms == parms);
                var matchingQueue = queued.Where(q => q.FiringIncident.parms == parms).ToArray();
                Expect(accepted, label + " launch or queue refused the incident");
                if (failed)
                {
                    Expect(party == null && WorldParty.All.All(snapshot.parties.Contains) && archive.Count == before, label + " left a party or sent a notice");
                    Expect(matchingQueue.Length == 1 && matchingQueue[0].FireTick == requestTick && matchingQueue[0].RetryDurationTicks == 240000,
                        label + " did not preserve the vanilla request");
                    return;
                }
                Expect(matchingQueue.Length == 0 && party?.Origin == town && party?.Destination == map.Parent
                    && party?.phase == PartyPhase.Outbound && party?.deferredDef == def && party?.TicksToArrive() == eta, label + " did not launch with the expected route and ETA");
                if (party == null) return;
                Message[] receipts = DepartureMessages(party).ToArray();
                Expect(receipts.Length == count, $"{label} archived {receipts.Length} departure messages, expected {count}");
                Expect(receipts.All(m => m.text.Contains(eta.ToStringTicksToPeriod())), label + " notice did not use the party ETA");
                Log.Message($"[LivingWorld:test] {label} receipts={receipts.Length} {string.Join(" | ", receipts.Select(m => m.text))}");
                party.Disband();
            }
        }
    }
}
