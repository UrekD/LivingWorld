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
                CheckLineFits();
                CheckDrawnKind();
                CheckKnownFor();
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

            // The line fits its row with long names (the Chronicle is 1010 wide at every resolution; borders, scroll bar and the row's own margins take 72).
            void CheckLineFits()
            {
                TraderKindDef kind = DefDatabase<TraderKindDef>.AllDefsListForReading.Where(k => k.defName.StartsWith("Caravan_")).MaxBy(k => k.label.Length);
                long lastHour = GenDate.TicksPerYear - 1; // the 15th of Decembary, 23h: no date is longer
                string line = LWChronicleDefOf.LW_MerchantsSetOut.text.Formatted("Upper Thornbury Hill".Named("ORIGIN"), "The Free Union of Western Hill".Named("FACTION"),
                    "New Blackwater Haven".Named("COLONY"), Bridge.ArrivalDate(lastHour, 0f).Named("ETA"), TraderKinds.Head(kind).Named("KIND")).Resolve();
                GameFont font = Text.Font;
                Text.Font = GameFont.Small;
                float width = Text.CalcSize(line).x;
                Text.Font = font;
                Expect(width <= 938f, $"the Chronicle cuts a trade caravan's line, {width:F0} wide in 938: {line}");
                Log.Message($"[LivingWorld:test] merchant ETA: the Chronicle's line is {width:F0} wide in 938: {line}");
            }

            // The storyteller's way: the game draws the kind before the group sets out, so the texts can name it.
            void CheckDrawnKind()
            {
                var parms = new IncidentParms { target = map, faction = merchants.Faction, points = 300f };
                int entries = log.Count;
                bool ran = IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(parms);
                WorldParty party = WorldParty.All.SingleOrDefault(p => p.deferredParms == parms);
                Expect(ran && party != null, "the trader incident sent no group");
                if (party == null) return;
                TraderKindDef kind = parms.traderKind;
                Expect(kind != null && merchants.Faction.def.caravanTraderKinds.Contains(kind) && party.TraderKind == kind, $"the group set out as {kind?.defName ?? "no kind"}, on the road it trades as {party.TraderKind?.defName}");
                Expect(kind != null && log.Count == entries + 1 && log.entries[entries].text.StartsWith($"{kind.label} from ", StringComparison.OrdinalIgnoreCase), "the Chronicle does not name the drawn kind: " + log.entries.Skip(entries).FirstOrDefault()?.text);
                Log.Message($"[LivingWorld:test] merchant ETA: drawn {kind?.defName}, {log.entries.Skip(entries).FirstOrDefault()?.text}");
                party.Disband();
            }

            // What a kind is said to bring is what its stock can hold, and each of the game's own caravan kinds has its line.
            void CheckKnownFor()
            {
                var brings = new Dictionary<string, (string[] goods, bool slaves, bool animals)>
                {
                    ["Caravan_Outlander_BulkGoods"] = (new[] { "ComponentIndustrial", "Steel", "RawPotatoes" }, false, false),
                    ["Caravan_Outlander_CombatSupplier"] = (new[] { "Gun_BoltActionRifle", "Apparel_FlakVest", "MedicineIndustrial" }, false, false),
                    ["Caravan_Outlander_PirateMerchant"] = (new[] { "GoJuice" }, true, true),
                    ["Caravan_Outlander_Exotic"] = (new[] { "Plasteel", "Gold", "BionicArm" }, false, false),
                    ["Caravan_Neolithic_BulkGoods"] = (new[] { "WoodLog", "Cloth", "RawPotatoes" }, false, false),
                    ["Caravan_Neolithic_WarMerchant"] = (new[] { "MeleeWeapon_Spear", "MedicineHerbal" }, false, true),
                    ["Caravan_Neolithic_Slaver"] = (new[] { "Pemmican", "MedicineHerbal" }, true, false),
                    ["Caravan_Neolithic_ShamanMerchant"] = (new[] { "PsychicSoothePulser", "Plasteel", "Gold" }, false, false),
                    ["Empire_Caravan_TraderGeneral"] = (new[] { "ComponentIndustrial", "Steel", "MedicineUltratech" }, false, false),
                    ["Empire_Caravan_TributeCollector"] = (new string[0], false, false),
                };
                foreach (TraderKindDef kind in DefDatabase<FactionDef>.AllDefs.Where(f => f.modContentPack?.IsOfficialMod == true).SelectMany(f => f.caravanTraderKinds ?? new List<TraderKindDef>()).Distinct())
                {
                    if (!brings.TryGetValue(kind.defName, out var said) || !(TraderKinds.KnownKey + kind.defName).TryTranslate(out _))
                    {
                        Expect(false, $"no text says what {kind.defName} brings");
                        continue;
                    }
                    foreach (string good in said.goods)
                        Expect(DefDatabase<ThingDef>.GetNamedSilentFail(good) is ThingDef d && TradePlanner.WillSell(kind, d), $"{kind.defName} does not sell {good}");
                    Expect(!said.slaves || kind.stockGenerators.Any(g => g is StockGenerator_Slaves), kind.defName + " sells no slaves");
                    Expect(!said.animals || kind.stockGenerators.Any(g => g is StockGenerator_Animals), kind.defName + " sells no animals");
                }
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
                    string arrival = Bridge.ArrivalDate((long)GenTicks.TicksAbs + eta, Find.WorldGrid.LongLatOf(map.Tile).x);
                    Expect(written && log.entries[entries].text.Contains(arrival), label + " lacks the local arrival date and hour");
                }
                if (def == IncidentDefOf.TraderCaravanArrival)
                {
                    string kind = $"Kind of trader: {parms.traderKind?.label ?? "not known yet"}.";
                    string head = (parms.traderKind?.label ?? "trade caravan") + " from ";
                    Expect(receipts.All(m => m.text.Contains(kind, StringComparison.OrdinalIgnoreCase)), $"{label} does not say '{kind}'");
                    Expect(log.entries.Skip(entries).All(e => e.text.StartsWith(head, StringComparison.OrdinalIgnoreCase)), $"{label} the Chronicle does not start with '{head}': {log.entries.Skip(entries).FirstOrDefault()?.text}");
                    Expect(party.GetInspectString().Contains(kind.TrimEnd('.'), StringComparison.OrdinalIgnoreCase) || !party.PublicGoal, $"{label} the inspect pane does not say '{kind}': {party.GetInspectString()}");
                }
                else Expect(!log.entries.Skip(entries).Any(e => e.text.Contains("trade")), label + " calls visitors traders");
                Expect(receipts.All(m => m.text.Contains(eta.ToStringTicksToPeriod())), label + " notice did not use the party ETA");
                Log.Message($"[LivingWorld:test] {label} receipts={receipts.Length} {string.Join(" | ", receipts.Select(m => m.text))}");
                party.Disband();
            }
        }
    }
}
