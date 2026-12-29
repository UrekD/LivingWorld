using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Request trader from a town (specs/aid.md part B), cases b1-b7 (normal; b1 and b2 also in hospitality and spaceports), run right after the aid
    /// cases on the same rig and inside the same <see cref="Isolation"/>. What a case queued is put back, what it spawned goes (see <see cref="AidMark"/>).
    /// </summary>
    public static partial class BridgeChecks
    {
        private const string TraderTag = "[LivingWorld:test] trader ";
        private static int traderRan, traderFailed;
        private static readonly List<string> traderProblems = new List<string>();

        private static int TraderExpected => AutoTest.Plan == "normal" ? 7 : 2;

        private static readonly FieldInfo QueueField = AccessTools.Field(typeof(IncidentQueue), "queuedIncidents");

        private static List<QueuedIncident> QueueList => (List<QueuedIncident>)QueueField.GetValue(Find.Storyteller.incidentQueue);

        private static List<QueuedIncident> CaravansQueued(Faction f) =>
            QueueList.Where(q => q.FiringIncident.def == IncidentDefOf.TraderCaravanArrival && q.FiringIncident.parms?.faction == f).ToList();

        private static void TraderCases(Map map)
        {
            TraderCase(map, "b1", () => B1Picker(map));
            TraderCase(map, "b2", () => B2Arrival(map));
            if (AutoTest.Plan != "normal") return;
            TraderCase(map, "b3", () => B3HandBack(map));
            TraderCase(map, "b4", () => B4Vanilla(map));
            TraderCase(map, "b5", () => B5FailedLaunch(map));
            TraderCase(map, "b7", () => B7LaunchThrows(map));
        }

        private static void TraderCase(Map map, string name, Action run)
        {
            var mark = AidMark.Take(map);
            List<QueuedIncident> queue = QueueList.ToList();
            aidNow = new List<string>();
            aidSkipNow = null;
            var setAside = new List<(Lord lord, int index)>();
            try
            {
                // A stray raid on the map holds back every trader.
                AidSetAsideHostileLords(map, setAside);
                run();
            }
            catch (Exception e)
            {
                aidNow.Add("threw " + e);
            }
            finally
            {
                try { AidRestoreLords(map, setAside, what => aidNow.Add(what)); }
                catch (Exception e) { aidNow.Add("restoring set-aside lords threw " + e.Message); }
            }
            TraderFinish(map, name, mark, queue);
        }

        private static void TraderFinish(Map map, string name, AidMark mark, List<QueuedIncident> queue)
        {
            try
            {
                mark.Cleanup(map);
                List<QueuedIncident> list = QueueList;
                list.Clear();
                list.AddRange(queue);
            }
            catch (Exception e)
            {
                aidNow.Add("cleanup threw " + e.Message);
            }
            RequestedTraders.TestLaunchFails = false;
            Bridge.TestFailNextTrade = false;
            TraderDone(name, aidNow);
        }

        private static void TraderDone(string name, List<string> problems)
        {
            traderRan++;
            if (problems.Count > 0)
            {
                traderFailed++;
                string text = string.Join("; ", problems);
                traderProblems.Add($"trader {name}: {text}");
                Log.Message($"{TraderTag}{name}: FAIL {text}");
            }
            else Log.Message($"{TraderTag}{name}: PASS");
        }

        private static IEnumerable<string> TraderChecks()
        {
            if (AutoTest.Plan != "normal" && AutoTest.Plan != "hospitality" && AutoTest.Plan != "spaceports") yield break;
            int expected = TraderExpected;
            Log.Message($"[LivingWorld:test] trader cases={traderRan}/{expected} (failed {traderFailed})");
            if (traderRan < expected) yield return $"trader cases={traderRan}/{expected}" + (aidStarted ? "" : " (they never ran)");
            foreach (string p in traderProblems) yield return p;
        }

        // ---- The rig and the dialog ----

        internal static AidRig TraderRig(Map map)
        {
            AidRig r = AidRig.Make(map, traders: true);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach that sends caravans: " + AidRig.WhyNot);
                return null;
            }
            // The towns the dialog can offer, as the code under test would find them (not the rig's towns for aid: a camped one counts here), nearest first:
            // T1 the first, T2 the last of the (at most six) it lists.
            r.SetTraderReach(100000f);
            List<Settlement> towns = RequestedTraders.TownsFor(r.A, map);
            if (towns.Count < 2)
            {
                aidNow.Add($"{towns.Count} towns of {r.A.Name} can send a caravan");
                r.Dispose();
                return null;
            }
            r.T1 = towns[0].GetComponent<CompSettlementLife>();
            r.T2 = towns[towns.Count - 1].GetComponent<CompSettlementLife>();
            r.d1 = Find.WorldGrid.ApproxDistanceInTiles(towns[0].Tile, map.Tile);
            r.d2 = Find.WorldGrid.ApproxDistanceInTiles(towns[towns.Count - 1].Tile, map.Tile);
            if (!(r.d1 < r.d2))
            {
                aidNow.Add($"the nearest and the farthest town are {r.d1:F1} and {r.d2:F1} tiles away");
                r.Dispose();
                return null;
            }
            r.SetTraderReach(r.d2 + 1f);
            return r;
        }

        /// <summary>The kind options of the (rewritten) kind node: the ones that lead to a choice of town.</summary>
        internal static List<DiaOption> KindsWithTowns(DiaNode kinds) =>
            kinds.options.Where(o => o.action == null && o.linkLateBind == null && o.link != null && o.link.options.Count >= 2 && o.link.options.Any(t => t.action != null)).ToList();

        private static TraderKindDef KindOf(Faction f, DiaOption kindOption)
        {
            string label = AidRig.TextOf(kindOption);
            return f.def.caravanTraderKinds.FirstOrDefault(k => (string)k.LabelCap == label);
        }

        private sealed class Requested
        {
            public TraderKindDef kind;
            public WorldParty party;
            public DiaNode kinds;
            public List<DiaOption> towns;
        }

        /// <summary>The player's path: the dialog, the first kind, a town clicked. Null (and the case failed) when the dialog is not as expected.</summary>
        private static readonly FieldInfo NextWorldObjectId = AccessTools.Field(typeof(UniqueIDsManager), "nextWorldObjectID");

        /// <summary>The kind a caravan is when nothing says: what its id picks (<see cref="WorldParty.TraderKind"/>).</summary>
        private static TraderKindDef DefaultKindFor(Faction f, int partyId) => f.def.caravanTraderKinds[Mathf.Abs(partyId) % f.def.caravanTraderKinds.Count];

        /// <param name="otherThanDefault">Ask for a kind other than the one the party would be given by its id, so a caravan that forgets the request shows.</param>
        private static Requested RequestFrom(AidRig r, Func<List<DiaOption>, DiaOption> pick, bool otherThanDefault = false)
        {
            DiaOption opt = r.TraderOption();
            if (opt == null || opt.disabled || opt.link == null)
            {
                aidNow.Add($"the request trader option is {(opt == null ? "missing" : opt.disabled ? "disabled: " + opt.disabledReason : "without a kind node")}");
                return null;
            }
            AidOk(RequestedTraders.LastKindNode == opt.link, "the kind node was not remembered");
            List<DiaOption> kindOptions = KindsWithTowns(opt.link);
            if (kindOptions.Count == 0)
            {
                aidNow.Add("no kind option leads to a choice of town");
                return null;
            }
            DiaOption kindOption = kindOptions[0];
            if (otherThanDefault)
            {
                int next = (int)NextWorldObjectId.GetValue(Find.UniqueIDsManager);
                kindOption = kindOptions.FirstOrDefault(o => KindOf(r.A, o) is TraderKindDef k && k != DefaultKindFor(r.A, next)) ?? kindOption;
            }
            var towns = kindOption.link.options.Where(o => o.action != null).ToList();
            TraderKindDef kind = KindOf(r.A, kindOption);
            if (kind == null)
            {
                aidNow.Add($"no trader kind is called '{AidRig.TextOf(kindOption)}'");
                return null;
            }
            var before = new HashSet<int>(WorldParty.All.Select(p => p.ID));
            DiaOption chosen = pick(towns);
            AidClick(chosen);
            WorldParty party = WorldParty.All.FirstOrDefault(p => !before.Contains(p.ID) && p.kind == LWPartyDefOf.LW_Merchants && p.Faction == r.A);
            return new Requested { kind = kind, party = party, kinds = opt.link, towns = towns };
        }

        // ---- b1 the picker and the launch, b2 the arrival ----

        private static void B1Picker(Map map)
        {
            using AidRig r = TraderRig(map);
            if (r == null) return;
            int goodwill = r.A.PlayerGoodwill, adjusted = Faction.OfPlayer.CalculateAdjustedGoodwillChange(r.A, -15), queued = CaravansQueued(r.A).Count;
            Requested q = RequestFrom(r, towns => towns.Last(), otherThanDefault: true);
            if (q == null) return;
            string first = AidRig.TextOf(q.towns[0]), last = AidRig.TextOf(q.towns[q.towns.Count - 1]);
            AidOk(first.Contains(r.T1.Settlement.Label) && last.Contains(r.T2.Settlement.Label), $"the towns offered run '{first}' to '{last}', not {r.T1.Settlement.Label} to {r.T2.Settlement.Label}");
            AidOk(CaravansQueued(r.A).Count == queued, $"{CaravansQueued(r.A).Count - queued} caravans of the faction were queued");
            WorldParty p = q.party;
            AidOk(p != null && p.originId == r.T2.Settlement.ID, $"the caravan {(p == null ? "did not set out" : "comes from " + p.originName)}, not from {r.T2.Settlement.Label}");
            if (p != null) AidOk(p.deferredParms != null && p.deferredParms.forced && p.deferredParms.traderKind == q.kind, $"the request carried by the caravan: forced {p.deferredParms?.forced}, kind {p.deferredParms?.traderKind?.defName} (asked {q.kind.defName})");
            AidOk(p?.lw_stopsLeft == 0, "a requested caravan set out with a spare stop");
            if (p != null) AidOk(p.TraderKind == q.kind, $"the caravan on the road is a {p.TraderKind?.defName} trader, asked for {q.kind.defName} (the default for its id is {DefaultKindFor(r.A, p.ID).defName})");
            AidOk(r.A.lastTraderRequestTick == Find.TickManager.TicksGame, "the cooldown was not started");
            AidOk(r.A.PlayerGoodwill == Mathf.Clamp(goodwill + adjusted, -100, 100), $"goodwill {r.A.PlayerGoodwill}, want {Mathf.Clamp(goodwill + adjusted, -100, 100)}");
        }

        private static void B2Arrival(Map map)
        {
            using AidRig r = TraderRig(map);
            if (r == null) return;
            Requested q = RequestFrom(r, towns => towns.Last(), otherThanDefault: true);
            if (q == null) return;
            if (q.party == null)
            {
                aidNow.Add("the caravan did not set out");
                return;
            }
            AidOk(q.party.TraderKind == q.kind, $"met on the road the caravan trades as {q.party.TraderKind?.defName}, not {q.kind.defName}");
            AidOk(q.party.deferredParms?.traderKind == q.kind, $"the caravan on the road asks for kind {q.party.deferredParms?.traderKind?.defName}, not {q.kind.defName}");
            LivingWorldComponent comp = AidComp;
            int mark = comp.contexts.Count;
            bool arrived = q.party.kind.Worker.ArrivedAtDestination(q.party);
            IncidentContext ctx = comp.contexts.Skip(mark).FirstOrDefault(c => c.kind == ContextKind.Trade);
            AidOk(ctx?.mayStop == false, "a requested caravan could take another stop after arriving");
            AidOk(arrived && ctx != null && ctx.originId == r.T2.Settlement.ID, $"arrived {arrived}, trade context {(ctx == null ? "none" : "from " + ctx.originName)}");
            Lord lord = ctx == null ? null : map.lordManager.lords.FirstOrDefault(l => l.loadID == ctx.lordId);
            Pawn trader = lord?.ownedPawns.FirstOrDefault(p => p.TraderKind != null);
            AidOk(trader != null && trader.TraderKind == q.kind, $"the trader's kind is {trader?.TraderKind?.defName}, asked for {q.kind.defName}");
        }

        // ---- b3 hand-back ----

        private static WorldParty LaunchRequested(AidRig r, Settlement town, TraderKindDef kind)
        {
            var parms = new IncidentParms { target = r.map, faction = r.A, traderKind = kind, forced = true };
            return Bridge.TryDispatchRequestedTraders(IncidentDefOf.TraderCaravanArrival, parms, town) ? WorldParty.All.FirstOrDefault(p => p.deferredParms == parms) : null;
        }

        private static void CheckHandedBack(string what, AidRig r, TraderKindDef kind, int before, int expected)
        {
            List<QueuedIncident> now = CaravansQueued(r.A);
            AidOk(now.Count == before + expected, $"{what}: {now.Count - before} requests were handed back, expected {expected}");
            if (expected == 0 || now.Count <= before) return;
            QueuedIncident qi = now[now.Count - 1];
            AidOk(qi.FiringIncident.parms.forced && qi.FiringIncident.parms.traderKind == kind && qi.RetryDurationTicks == 240000 && qi.FireTick <= Find.TickManager.TicksGame,
                $"{what}: the handed-back request is forced {qi.FiringIncident.parms.forced}, kind {qi.FiringIncident.parms.traderKind?.defName} (asked {kind.defName}), retry {qi.RetryDurationTicks}, fires in {qi.FireTick - Find.TickManager.TicksGame}");
            AidOk(!qi.FiringIncident.parms.spawnCenter.IsValid, $"{what}: the handed-back request keeps the entry cell the failed attempt found ({qi.FiringIncident.parms.spawnCenter})");
        }

        private static void B3HandBack(Map map)
        {
            using AidRig r = TraderRig(map);
            if (r == null) return;
            TraderKindDef kind = r.A.def.caravanTraderKinds.First(k => k.requestable && k.TitleRequiredToTrade == null);
            int queued = CaravansQueued(r.A).Count;
            // An arrival that fails.
            WorldParty p1 = LaunchRequested(r, r.T1.Settlement, kind);
            if (p1 == null)
            {
                aidNow.Add("the first caravan did not set out");
                return;
            }
            p1.deferredParms.spawnCenter = new IntVec3(3, 0, 3); // what a failed attempt may have resolved
            Bridge.TestFailNextTrade = true;
            AidOk(!p1.kind.Worker.ArrivedAtDestination(p1), "a failed arrival reported success");
            CheckHandedBack("arrival failure", r, kind, queued, 1);
            // Both definitions have a cold, throwing worker. The paid arrival must settle once.
            IncidentDef ColdThrowingDef() => new IncidentDef { defName = "LW_TestPaidThrowing", category = IncidentDefOf.TraderCaravanArrival.category, workerClass = typeof(CompatChecks.FixtureWorker) };
            var throwing = ColdThrowingDef();
            CheckPaidQueue(r, throwing, invalidSaved: throwing, failArrival: true);
            // A live non-trader can report success without delivering. The saved trader lacks its execution category.
            var nonTrader = new IncidentDef { defName = "LW_TestPaidNonTrader", category = IncidentDefOf.TraderCaravanArrival.category, workerClass = typeof(QueueWitness) };
            var cached = (QueueWitness)nonTrader.Worker;
            nonTrader.workerClass = typeof(IncidentWorker_TraderCaravanArrival);
            var uncategorized = new IncidentDef { defName = "LW_TestPaidNoCategory", workerClass = typeof(IncidentWorker_TraderCaravanArrival) };
            CheckPaidQueue(r, nonTrader, invalidSaved: uncategorized);
            AidOk(cached.executions == 0, "the queue ran the cached non-trader for a paid request");
            var lost = LaunchRequested(r, r.T1.Settlement, kind);
            if (lost == null) { aidNow.Add("lost-route fixture did not launch"); return; }
            queued = CaravansQueued(r.A).Count;
            lost.kind.Worker.DestinationLost(lost);
            CheckHandedBack("lost route", r, kind, queued, 1);
            // No def remains on the party or in the incident slot. Settle before the request is cleared.
            WorldParty orphan = LaunchRequested(r, r.T1.Settlement, kind);
            if (orphan == null) { aidNow.Add("missing-def fixture did not launch"); return; }
            var original = IncidentDefOf.TraderCaravanArrival;
            int previousTick = r.A.lastTraderRequestTick;
            int baseGoodwill = r.A.BaseGoodwillWith(Faction.OfPlayer);
            try
            {
                orphan.deferredDef = IncidentDefOf.TraderCaravanArrival = null;
                r.A.lastTraderRequestTick = orphan.departedTicks;
                orphan.kind.Worker.ArrivedAtDestination(orphan);
                AidOk(orphan.deferredParms == null && r.A.lastTraderRequestTick == Find.TickManager.TicksGame - 240000
                    && r.A.BaseGoodwillWith(Faction.OfPlayer) == Math.Min(100, baseGoodwill + 19), "absent def lost the settlement or kept the cooldown");
            }
            finally
            {
                IncidentDefOf.TraderCaravanArrival = original;
                r.A.lastTraderRequestTick = previousTick;
                r.A.ChangeGoodwill_Debug(Faction.OfPlayer, baseGoodwill - r.A.BaseGoodwillWith(Faction.OfPlayer));
            }
            // Removal with a broken current definition still has the healthy saved trader.
            CheckPaidQueue(r, ColdThrowingDef());
        }

        public sealed class QueueWitness : IncidentWorker
        {
            internal int executions;
            protected override bool TryExecuteWorker(IncidentParms parms)
            {
                executions++;
                return true;
            }
        }

        private static void CheckPaidQueue(AidRig r, IncidentDef currentCandidate, IncidentDef invalidSaved = null, bool failArrival = false)
        {
            bool settle = invalidSaved != null;
            var storyteller = Find.Storyteller;
            var queue = storyteller.incidentQueue;
            var current = IncidentDefOf.TraderCaravanArrival;
            int lastIncident = storyteller.LastIncidentTick;
            if (settle) r.SetRelation(r.A, Faction.OfPlayer, 80, FactionRelationKind.Ally); // two credits would be visible below the cap
            int goodwill = r.A.PlayerGoodwill;
            var paid = RequestFrom(r, towns => towns.First());
            var party = paid?.party;
            if (party == null) { aidNow.Add("paid caravan did not set out"); return; }
            var request = party.deferredParms;
            request.spawnCenter = new IntVec3(3, 0, 3);
            int charged = r.A.BaseGoodwillWith(Faction.OfPlayer);
            int cooldown = r.A.lastTraderRequestTick;
            AidOk(r.A.PlayerGoodwill < goodwill && cooldown == party.departedTicks, "request did not spend goodwill and start its cooldown");
            var others = WorldParty.All.Where(p => p != party && p.deferredParms != null).Select(p => (p, p.deferredParms)).ToList();
            var lords = r.map.lordManager.lords.ToHashSet();
            try
            {
                foreach (var (p, _) in others) p.deferredParms = null;
                storyteller.incidentQueue = new IncidentQueue();
                IncidentDefOf.TraderCaravanArrival = currentCandidate;
                if (settle) party.deferredDef = invalidSaved;
                if (failArrival)
                    AidOk(!party.kind.Worker.ArrivedAtDestination(party) && party.phase == PartyPhase.Returning, "broken trader did not turn back");
                else RequestedTraders.Notify_PreparedForRemoval(AidComp);
                RequestedTraders.Notify_PreparedForRemoval(AidComp);
                AidOk(party.deferredParms == null, "party still owns the paid request");
                int now = Find.TickManager.TicksGame;
                if (settle)
                    AidOk(QueueList.Count == 0 && r.A.BaseGoodwillWith(Faction.OfPlayer) == Math.Min(100, charged + 19)
                        && r.A.lastTraderRequestTick == now - 240000, "broken trader was queued or the paid request was not settled");
                else
                    AidOk(QueueList.Count == 1 && QueueList[0].FiringIncident.def == current && QueueList[0].FiringIncident.parms == request
                        && QueueList[0].RetryDurationTicks == 240000 && QueueList[0].FireTick == now && !request.spawnCenter.IsValid
                        && r.A.BaseGoodwillWith(Faction.OfPlayer) == charged && r.A.lastTraderRequestTick == cooldown, "healthy saved trader lost the request or retry terms");

                // Rev60 walks the sorted queue backwards. An older due incident runs after the handback.
                var witness = new IncidentDef { defName = "LW_TestLaterIncident", category = new IncidentCategoryDef(), workerClass = typeof(QueueWitness) };
                storyteller.incidentQueue.Add(witness, now - 1, new IncidentParms { forced = true, target = r.map });
                storyteller.incidentQueue.IncidentQueueTick();
                storyteller.incidentQueue.IncidentQueueTick();
                int delivered = r.map.lordManager.lords.Count(l => !lords.Contains(l) && l.faction == r.A && l.LordJob is LordJob_TradeWithColony
                    && l.ownedPawns.Any(p => p.TraderKind == paid.kind));
                AidOk(delivered == (settle ? 0 : 1) && ((QueueWitness)witness.Worker).executions == 1 && QueueList.Count == 0,
                    $"paid caravans delivered {delivered}, later incidents fired {((QueueWitness)witness.Worker).executions}, remaining queue {QueueList.Count}");
            }
            finally
            {
                storyteller.incidentQueue = queue;
                AccessTools.Field(typeof(Storyteller), "lastIncidentTick").SetValue(storyteller, lastIncident);
                IncidentDefOf.TraderCaravanArrival = current;
                foreach (var (p, parms) in others) p.deferredParms = parms;
            }
        }

        // ---- b4 vanilla, b5 a launch that fails ----

        private static void B4Vanilla(Map map)
        {
            using AidRig r = TraderRig(map);
            if (r == null) return;
            // No town in reach: the option is vanilla's, and vanilla's action queues the caravan.
            r.SetTraderReach(r.d1 - 1f);
            VanillaQueues(r, "no town in reach");
            // The setting off.
            r.SetTraderReach(r.d2 + 1f);
            LivingWorldMod.Settings.requestedCaravansWalk = false;
            VanillaQueues(r, "the setting off");
            LivingWorldMod.Settings.requestedCaravansWalk = true;
            // A kind node of a shape this mod does not know: left as it is.
            LivingWorldMod.Settings.requestedCaravansWalk = false;
            r.A.lastTraderRequestTick = -9999999;
            DiaOption opt = r.TraderOption();
            LivingWorldMod.Settings.requestedCaravansWalk = true;
            DiaOption kind = opt?.link?.options.FirstOrDefault(o => o.action != null);
            if (kind == null)
            {
                aidNow.Add("a foreign kind node: no vanilla kind option to start from");
                return;
            }
            kind.link = new DiaNode("a sent node no mod here knows");
            Action vanilla = kind.action;
            MethodInfo postfix = AccessTools.Method(typeof(Patch_FactionDialogMaker_RequestTraderOption), "Postfix");
            postfix.Invoke(null, new object[] { opt, map, r.A, r.N });
            AidOk(kind.action == vanilla && kind.link.text.RawText == "a sent node no mod here knows", "a kind node of a foreign shape was changed");
            int queued = CaravansQueued(r.A).Count;
            kind.action();
            AidOk(CaravansQueued(r.A).Count == queued + 1, "a foreign kind node: vanilla's action did not queue the caravan");
            // One of the two patches not on: vanilla's option, not a town picked for a caravan that vanilla would queue.
            PropertyInfo patched = typeof(RequestedTraders).GetProperty(nameof(RequestedTraders.Patched));
            MethodInfo set = patched.GetSetMethod(nonPublic: true);
            bool was = RequestedTraders.Patched;
            set.Invoke(null, new object[] { false });
            try
            {
                VanillaQueues(r, "the patches off");
            }
            finally
            {
                set.Invoke(null, new object[] { was });
            }
        }

        /// <summary>A fresh dialog whose kind option still carries vanilla's action: clicking it queues exactly one caravan and sends no party.</summary>
        private static void VanillaQueues(AidRig r, string what)
        {
            r.A.lastTraderRequestTick = -9999999;
            DiaOption opt = r.TraderOption();
            DiaOption kind = opt?.link?.options.FirstOrDefault(o => o.action != null);
            if (kind == null)
            {
                aidNow.Add($"{what}: no kind option with vanilla's action");
                return;
            }
            int queued = CaravansQueued(r.A).Count;
            var before = new HashSet<int>(WorldParty.All.Select(p => p.ID));
            kind.action();
            AidOk(CaravansQueued(r.A).Count == queued + 1, $"{what}: {CaravansQueued(r.A).Count - queued} caravans were queued, expected 1");
            AidOk(!WorldParty.All.Any(p => !before.Contains(p.ID) && p.kind == LWPartyDefOf.LW_Merchants), $"{what}: a caravan set out");
        }

        private static void B5FailedLaunch(Map map)
        {
            using AidRig r = TraderRig(map);
            if (r == null) return;
            int queued = CaravansQueued(r.A).Count, launched = RequestedTraders.StatLaunched, rerouted = RequestedTraders.StatRerouted;
            RequestedTraders.TestLaunchFails = true;
            Requested q = RequestFrom(r, towns => towns[0]);
            if (q == null) return;
            AidOk(q.party == null, "a caravan set out though its launch failed");
            AidOk(CaravansQueued(r.A).Count == queued + 1, $"{CaravansQueued(r.A).Count - queued} requests were queued, expected exactly the one of vanilla's queue");
            AidOk(RequestedTraders.StatLaunched == launched && RequestedTraders.StatRerouted == rerouted, $"launched {RequestedTraders.StatLaunched - launched}, handed back {RequestedTraders.StatRerouted - rerouted}");
            AidOk(!WorldParty.All.Any(p => p.kind == LWPartyDefOf.LW_Merchants && p.Faction == r.A && p.deferredParms != null && p.deferredParms.forced), "a party that carries the request is left on the map");
        }

        /// <summary>A launch that throws after the request is attached to its party: the party is gone, and the request is vanilla's alone (one delivery).</summary>
        private static void B7LaunchThrows(Map map)
        {
            using AidRig r = TraderRig(map);
            if (r == null) return;
            int queued = CaravansQueued(r.A).Count, parties = WorldParty.All.Count, errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            RequestedTraders.TestLaunchThrows = true;
            Requested q;
            try
            {
                q = RequestFrom(r, towns => towns[0]);
            }
            finally
            {
                RequestedTraders.TestLaunchThrows = false;
            }
            // The failure is logged once, as an error the run would count: it is the case's own, taken back.
            int logged = AutoTest.ErrorCount - errors;
            AutoTest.ErrorCount = errors;
            while (AutoTest.FirstErrors.Count > first) AutoTest.FirstErrors.RemoveAt(AutoTest.FirstErrors.Count - 1);
            AidOk(logged == 1, $"{logged} errors were logged for the failed launch, expected 1");
            if (q == null) return;
            AidOk(q.party == null, "a party set out though its launch threw");
            AidOk(CaravansQueued(r.A).Count == queued + 1, $"{CaravansQueued(r.A).Count - queued} requests were queued, expected exactly the one of vanilla's queue");
            AidOk(WorldParty.All.Count == parties, $"{WorldParty.All.Count - parties} parties are left on the map by the failed launch");
            AidOk(!WorldParty.All.Any(p => p.kind == LWPartyDefOf.LW_Merchants && p.Faction == r.A && p.deferredParms != null && p.deferredParms.forced), "a party that carries the request is left on the map");
        }

        // ---- b6 in transit across the reload ----

        private sealed class TraderAcross
        {
            public AidRig rig;
            public AidMark mark;
            public List<string> problems;
            public int partyId;
            public string kindName;
        }

        private static TraderAcross traderAcross;

        private static void TraderBeforeSave()
        {
            traderAcross = null;
            Map map = Find.AnyPlayerHomeMap;
            if (map == null) return;
            aidNow = new List<string>();
            BridgeStats stats = BridgeStats.Take(); // the request launches a caravan, which counts as a dispatch; the cleanup takes the caravan away, not its count
            AidMark mark = AidMark.Take(map);
            List<QueuedIncident> queue = QueueList.ToList();
            AidRig r = null;
            try
            {
                r = TraderRig(map);
                if (r == null) return;
                Requested q = RequestFrom(r, towns => towns.Last(), otherThanDefault: true);
                if (q == null) return;
                if (q.party == null)
                {
                    aidNow.Add("the caravan did not set out");
                    return;
                }
                traderAcross = new TraderAcross { rig = r, mark = mark, problems = aidNow, partyId = q.party.ID, kindName = q.kind.defName };
            }
            catch (Exception e)
            {
                aidNow.Add("threw " + e);
            }
            finally
            {
                List<string> problems = aidNow;
                try
                {
                    if (traderAcross == null)
                    {
                        mark.Cleanup(map);
                        List<QueuedIncident> list = QueueList;
                        list.Clear();
                        list.AddRange(queue);
                        r?.Dispose();
                    }
                }
                catch (Exception e)
                {
                    problems.Add("cleanup threw " + e.Message);
                }
                finally
                {
                    CloseCounters(stats, problems, "b6 before the save");
                    if (traderAcross == null) TraderDone("b6", problems);
                }
            }
        }

        private static void TraderAfterReload()
        {
            TraderAcross t = traderAcross;
            if (t == null) return;
            traderAcross = null;
            aidNow = t.problems; // what failed before the save is still a failure
            BridgeStats stats = BridgeStats.Take();
            Map map = Find.AnyPlayerHomeMap;
            try
            {
                WorldParty p = WorldParty.All.FirstOrDefault(x => x.ID == t.partyId);
                AidOk(p != null && p.phase == PartyPhase.Outbound && p.kind == LWPartyDefOf.LW_Merchants, $"after the reload the caravan is {(p == null ? "gone" : p.phase.ToString())}");
                AidOk(p?.deferredParms != null && p.deferredParms.forced && p.deferredParms.traderKind?.defName == t.kindName,
                    $"the request after the reload: forced {p?.deferredParms?.forced}, kind {p?.deferredParms?.traderKind?.defName} (asked {t.kindName})");
                AidOk(p?.lw_stopsLeft == 0, "a requested caravan gained a stop after reload");
                AidOk(p?.TraderKind?.defName == t.kindName, $"after the reload the caravan trades as {p?.TraderKind?.defName}, asked for {t.kindName}");
            }
            catch (Exception e)
            {
                aidNow.Add("threw " + e);
            }
            try
            {
                // The queue is not put back: it was read again from the save, and the request left it untouched (the caravan took it).
                t.mark.Cleanup(map);
                t.rig.Dispose();
            }
            catch (Exception e)
            {
                aidNow.Add("cleanup threw " + e.Message);
            }
            CloseCounters(stats, aidNow, "b6 after the reload");
            TraderDone("b6", aidNow);
        }
    }
}
