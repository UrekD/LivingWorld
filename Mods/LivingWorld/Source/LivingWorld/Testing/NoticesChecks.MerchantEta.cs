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

        /// <summary>An open order at the town, enough for its next caravan to count as awaited. Dispose takes it back: nothing else may read it.</summary>
        internal static IDisposable OrderAt(Settlement town, bool expired = false)
        {
            var comp = LivingWorldComponent.Instance;
            var orders = comp.purchaseOrders ??= new List<PurchaseOrder>();
            var merchant = new Figure { id = -2, homeId = town.ID, factionId = town.Faction.loadID,
                role = FigureRole.Merchant, pawn = CommissionChecks.NewPawn(town.Faction) };
            int now = Find.TickManager.TicksGame;
            var order = new PurchaseOrder { id = -2, figureId = merchant.id, townId = town.ID, ownerFactionId = town.Faction.loadID,
                thing = ThingDefOf.Cloth, commodity = Commodities.Of(ThingDefOf.Cloth), count = 40,
                expiresTick = expired ? now : now + GenDate.TicksPerDay };
            comp.figures.Insert(0, merchant);
            orders.Add(order);
            return new OrderScope(() =>
            {
                orders.Remove(order);
                comp.figures.Remove(merchant);
                merchant.pawn.Discard(silentlyRemoveReferences: true);
            });
        }

        private sealed class OrderScope : IDisposable
        {
            private readonly Action end;
            internal OrderScope(Action end) => this.end = end;
            public void Dispose() => end();
        }

        private static void CheckMerchantEta(List<string> problems)
        {
            problems.Clear();
            void Expect(bool ok, string what) { if (!ok) problems.Add("merchant ETA: " + what); }
            using var random = Rand.Block(0);
            Map map = Find.AnyPlayerHomeMap;
            Settlement merchants = DepartureTown(map) ?? throw new InvalidOperationException("No town for the merchant ETA checks");
            Settlement visitors = DepartureTown(map, visitors: true) ?? throw new InvalidOperationException("No town for the visitor ETA check");
            var settings = LivingWorldMod.Stored;
            var parts = (settings.purchaseOrders, settings.figures, settings.simulateEconomy);
            var log = LivingWorldComponent.Instance.chronicle;
            var chronicle = log.Snapshot();
            int renown = log.RenownScore();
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
                (settings.purchaseOrders, settings.figures, settings.simulateEconomy) = (true, true, true);
                for (int eta = threshold - 1; eta <= threshold + 1; eta++)
                {
                    CheckLaunch(IncidentDefOf.TraderCaravanArrival, merchants, eta, requested: true, eta >= threshold ? 1 : 0);
                    // A caravan nobody waits for is only written down, however long its walk.
                    CheckLaunch(IncidentDefOf.TraderCaravanArrival, merchants, eta, requested: false, count: 0);
                    using (OrderAt(merchants))
                        CheckLaunch(IncidentDefOf.TraderCaravanArrival, merchants, eta, requested: false, eta >= threshold ? 1 : 0);
                }
                using (OrderAt(merchants, expired: true))
                    CheckLaunch(IncidentDefOf.TraderCaravanArrival, merchants, threshold + 1, requested: false, count: 0);
                CheckLaunch(IncidentDefOf.VisitorGroup, visitors, threshold - 1, requested: false, count: 0);
                CheckLaunch(IncidentDefOf.VisitorGroup, visitors, threshold + 1, requested: false, count: 0);
                Expect(log.RenownScore() == renown, $"groups on the road changed the colony's renown {renown} -> {log.RenownScore()}");
                RequestedTraders.TestLaunchFails = true;
                CheckLaunch(IncidentDefOf.TraderCaravanArrival, merchants, threshold + 1, requested: true, count: 0);
            }
            finally
            {
                foreach (WorldParty party in WorldParty.All.Where(p => !snapshot.parties.Contains(p)).ToArray()) party.Disband();
                queued.Clear(); queued.AddRange(snapshot.queued);
                live.Clear(); live.AddRange(snapshot.live);
                archive.Clear(); archive.AddRange(snapshot.archive);
                log.Restore(chronicle);
                (settings.purchaseOrders, settings.figures, settings.simulateEconomy) = parts;
                (settings.merchantMaxHours, Tuning.T.traderRequestReach, RequestedTraders.TestLaunchFails,
                    RequestedTraders.StatLaunched, Bridge.StatMerchants, Bridge.StatVisitors) = old;
            }

            void CheckLaunch(IncidentDef def, Settlement town, int eta, bool requested, int count)
            {
                var parms = new IncidentParms { target = map, faction = town.Faction, points = 300f, forced = requested };
                if (requested) parms.traderKind = town.Faction.def.caravanTraderKinds.First(k => k.requestable && k.TitleRequiredToTrade == null);
                settings.merchantMaxHours = eta / (float)GenDate.TicksPerHour;
                bool failed = RequestedTraders.TestLaunchFails;
                int requestTick = GenTicks.TicksGame + GenDate.TicksPerDay, before = archive.Count, entries = log.Count, waiting = log.PendingDigest.Count;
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
                    Expect(party == null && WorldParty.All.All(snapshot.parties.Contains) && archive.Count == before && log.Count == entries, label + " left a party or sent a notice");
                    Expect(matchingQueue.Length == 1 && matchingQueue[0].FireTick == requestTick && matchingQueue[0].RetryDurationTicks == 240000,
                        label + " did not preserve the vanilla request");
                    return;
                }
                Expect(matchingQueue.Length == 0 && party?.Origin == town && party?.Destination == map.Parent
                    && party?.phase == PartyPhase.Outbound && party?.deferredDef == def && party?.TicksToArrive() == eta, label + " did not launch with the expected route and ETA");
                if (party == null) return;
                Message[] receipts = DepartureMessages(party).ToArray();
                Expect(receipts.Length == count, $"{label} archived {receipts.Length} departure messages, expected {count}");
                ChronicleEventDef told = def == IncidentDefOf.VisitorGroup ? LWChronicleDefOf.LW_VisitorsSetOut : LWChronicleDefOf.LW_MerchantsSetOut;
                bool written = log.Count == entries + 1 && log.entries[entries].def == told && log.entries[entries].text.Contains(town.Label);
                Expect(count == 1 ? log.Count == entries : written, $"{label} wrote {log.Count - entries} Chronicle entries beside {count} messages");
                Expect(log.PendingDigest.Count == waiting, label + " waits for the digest");
                if (count == 0)
                {
                    Expect(written && Page_News.PassesPlayerFilter(log.entries[entries]), label + " missing from Involving you");
                    Expect(party.PublicGoal, label + " is written down, yet the map hides where it goes");
                    string arrival = GenDate.DateFullStringWithHourAt((long)GenTicks.TicksAbs + eta, Find.WorldGrid.LongLatOf(map.Tile));
                    Expect(written && log.entries[entries].text.Contains(arrival), label + " lacks the local arrival date and hour");
                }
                Expect(receipts.All(m => m.text.Contains(eta.ToStringTicksToPeriod())), label + " notice did not use the party ETA");
                Log.Message($"[LivingWorld:test] {label} receipts={receipts.Length} {string.Join(" | ", receipts.Select(m => m.text))}");
                party.Disband();
            }
        }
    }
}
