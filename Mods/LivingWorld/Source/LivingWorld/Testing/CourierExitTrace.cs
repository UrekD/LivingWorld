using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    // Observation-only: records how each booked roster pawn leaves the map and whether the
    // exit notification saw it. Inactive unless LIVINGWORLD_COURIER_EXIT_TRACE is set.
    internal static class CourierExitTrace
    {
        private static readonly Dictionary<int, List<string>> events = new();

        internal static void Register()
        {
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_COURIER_EXIT_TRACE") is not { Length: > 0 }) return;
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".courierexittrace");
            harmony.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.ExitMap)), prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(ExitMapPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.DeSpawn)), prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(DeSpawnPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Lord), nameof(Lord.Notify_PawnLost)), prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(NotifyLostPrefix)));
            harmony.Patch(AccessTools.Method(typeof(CaravanExitMapUtility), nameof(CaravanExitMapUtility.ExitMapAndJoinOrCreateCaravan)), prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(CaravanJoinPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Bridge), nameof(Bridge.Notify_PawnExited)), postfix: new HarmonyMethod(typeof(CourierExitTrace), nameof(ExitedPostfix)));
            harmony.Patch(AccessTools.Method(typeof(Bridge), nameof(Bridge.Notify_LordRemoved)), prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(LordRemovedPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Couriers), "Stop"), prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(StopPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Couriers), "Leaving"),
                prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(LeavingPrefix)),
                postfix: new HarmonyMethod(typeof(CourierExitTrace), nameof(LeavingPostfix)));
            harmony.Patch(AccessTools.Method(typeof(Couriers), "Track"), prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(TrackPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Couriers), "Untrack"), prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(UntrackPrefix)));
            harmony.Patch(AccessTools.Method(typeof(Couriers), "TakeDeparture"), postfix: new HarmonyMethod(typeof(CourierExitTrace), nameof(TakeDeparturePostfix)));
            harmony.Patch(AccessTools.Method(typeof(Couriers), "Grab"),
                prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(GrabPrefix)),
                postfix: new HarmonyMethod(typeof(CourierExitTrace), nameof(GrabPostfix)));
            harmony.Patch(AccessTools.Method(typeof(Couriers), "Reissue"),
                prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(ReissuePrefix)),
                postfix: new HarmonyMethod(typeof(CourierExitTrace), nameof(ReissuePostfix)));
            harmony.Patch(AccessTools.Method(typeof(Couriers), "BeforeMove"),
                prefix: new HarmonyMethod(typeof(CourierExitTrace), nameof(BeforeMovePrefix)));
            AutoTest.Hourly.Add(Sweep);
            Log.Message("[LWTrace] armed");
        }

        private static bool Watched(Pawn pawn)
        {
            if (pawn == null) return false;
            foreach (WorldParty p in WorldParty.All)
                if (p.courier != null && p.courier.roster.Contains(pawn.thingIDNumber)) return true;
            return false;
        }

        private static void Note(int id, string line)
        {
            if (!events.TryGetValue(id, out List<string> list)) events[id] = list = new List<string>();
            if (list.Count < 48) list.Add(line);
            Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} {line}");
        }

        private static string Describe(Pawn pawn)
        {
            if (pawn == null) return "pawn=null";
            Lord lord = pawn.GetLord();
            return $"pawn={pawn.thingIDNumber} name={pawn.Name?.ToStringShort ?? "?"} spawned={pawn.Spawned} dead={pawn.Dead} downed={pawn.Downed} " +
                $"mental={pawn.mindState?.mentalStateHandler?.CurState?.def?.defName ?? "-"} lord={lord?.loadID ?? -1} job={pawn.CurJob?.def?.defName ?? "-"} " +
                $"driver={pawn.jobs?.curDriver?.GetType().Name ?? "-"} caravan={pawn.IsCaravanMember()} carry={pawn.carryTracker?.CarriedThing?.thingIDNumber ?? -1} " +
                $"pos={pawn.Position} world={Find.WorldPawns.Contains(pawn)} tele={pawn.teleporting}";
        }

        private static void ExitMapPrefix(Pawn __instance, bool allowedToJoinOrCreateCaravan, Rot4 exitDir)
        {
            if (!Watched(__instance)) return;
            Note(__instance.thingIDNumber, $"exitmap allowCaravan={allowedToJoinOrCreateCaravan} edge={__instance.Position.OnEdge(__instance.Map)} " +
                $"join={CaravanExitMapUtility.CanExitMapAndJoinOrCreateCaravanNow(__instance)} {Describe(__instance)}");
        }

        private static void DeSpawnPrefix(Pawn __instance, DestroyMode mode)
        {
            if (!Watched(__instance)) return;
            Note(__instance.thingIDNumber, $"despawn mode={mode} {Describe(__instance)}");
        }

        private static void NotifyLostPrefix(Lord __instance, Pawn pawn, PawnLostCondition cond)
        {
            if (!Watched(pawn)) return;
            Note(pawn.thingIDNumber, $"lost cond={cond} lord={__instance.loadID} getlord={pawn.GetLord()?.loadID ?? -1} owned={__instance.ownedPawns.Contains(pawn)}");
        }

        private static void CaravanJoinPrefix(Pawn pawn, Rot4 exitDir)
        {
            if (!Watched(pawn)) return;
            Note(pawn.thingIDNumber, $"caravanjoin {Describe(pawn)}");
        }

        private static void ExitedPostfix(Pawn pawn, Lord lord)
        {
            if (!Watched(pawn)) return;
            IncidentContext ctx = Bridge.ContextOf(lord);
            Note(pawn.thingIDNumber, $"notified lord={lord?.loadID ?? -1} ctx={ctx?.id ?? -1} pawnsExited={ctx?.pawnsExited ?? -1}");
        }

        private static void StopPrefix(WorldParty p, CleanupAction action, string reason)
        {
            if (p?.courier == null) return;
            Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} stop party={p.ID} action={action} reason={reason} stage={p.courier.stage}");
        }

        private static System.Reflection.FieldInfo membersField;
        private static System.Reflection.FieldInfo exitsField;

        private static WorldParty MemberOf(Pawn pawn)
        {
            membersField ??= AccessTools.Field(typeof(Couriers), "members");
            if (membersField.GetValue(null) is Dictionary<int, WorldParty> members && pawn != null
                && members.TryGetValue(pawn.thingIDNumber, out WorldParty p)) return p;
            return null;
        }

        private static void LeavingPrefix(Pawn pawn)
        {
            if (!Watched(pawn)) return;
            WorldParty member = MemberOf(pawn);
            CourierLoad c = member?.courier;
            Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} leaving pawn={pawn?.thingIDNumber ?? -1} member={member?.ID ?? -1} " +
                $"stage={c?.stage.ToString() ?? "-"} local={c?.Local.ToString() ?? "-"} cleanup={c?.cleanup.ToString() ?? "-"} lord={pawn?.GetLord()?.loadID ?? -1}");
            if (member != null) Conditions(pawn, member, "leave");
        }

        private static void GrabPrefix(Pawn pawn, Job job)
        {
            WorldParty member = MemberOf(pawn);
            if (member != null) Conditions(pawn, member, "grab");
        }

        private static void GrabPostfix(Pawn pawn, Job job, bool __result)
        {
            if (MemberOf(pawn) != null)
                Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} grabresult pawn={pawn?.thingIDNumber ?? -1} result={__result} " +
                    $"stage={MemberOf(pawn)?.courier.stage.ToString() ?? "-"}");
        }

        private static System.Reflection.FieldInfo reissuesField;
        private static int Restarts(WorldParty p)
        {
            reissuesField ??= AccessTools.Field(typeof(Couriers), "reissues");
            if (reissuesField?.GetValue(null) is Dictionary<WorldParty,int> map && map.TryGetValue(p,out int n)) return n;
            return -1;
        }

        private static void ReissuePrefix(WorldParty p, Pawn pawn)
        {
            if (p?.courier == null || pawn == null) return;
            Log.Message(Tick("reissue?", $"party={p.ID} pawn={pawn.thingIDNumber} collector={pawn.thingIDNumber == p.courier.collectorId} " +
                $"stage={p.courier.stage} restarts={Restarts(p)} toil={pawn.GetLord()?.CurLordToil?.GetType().Name ?? "-"} job={pawn.CurJob?.def?.defName ?? "-"}"));
        }

        private static void ReissuePostfix(WorldParty p, Pawn pawn, bool __result)
        {
            if (p?.courier == null || pawn == null) return;
            if (__result) { Log.Message(Tick("reissued", $"party={p.ID} pawn={pawn.thingIDNumber} restarts={Restarts(p)}")); return; }
            object[] terms = { p, null };
            bool termsOk = Invoke("TermsValid", terms) is true;
            Log.Message(Tick("reissue-refused", $"party={p.ID} pawn={pawn.thingIDNumber} terms={termsOk} roster={Flag("Roster", p, pawn.GetLord())} " +
                $"live={Flag("Live", p)} restarts={Restarts(p)} {TermsDetail(p, p.courier, terms[1] as Corpse)}"));
        }

        // Names the term that cancels a booking while it is still approaching.
        private static void BeforeMovePrefix(WorldParty p)
        {
            if (p?.courier?.stage != TripStage.Approaching) return;
            object[] terms = { p, null };
            if (Invoke("TermsHold", terms) is not true) // as BeforeMove asks: the body is not weighed at each step
            {
                Log.Message(Tick("approach-cancel", $"party={p.ID} term {TermsDetail(p, p.courier, terms[1] as Corpse)}"));
                return;
            }
            Map home = Invoke("Colony", p.courier) as Map;
            if (p.Destination != home?.Parent)
                Log.Message(Tick("approach-cancel", $"party={p.ID} dest dest={p.Destination?.ToString() ?? "null"} home={home?.ToString() ?? "null"}"));
        }

        private static void LeavingPostfix(Pawn pawn, (int partyId, float freeKg, bool validEdge) __result)
        {
            if (!Watched(pawn)) return;
            Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} leftresult pawn={pawn?.thingIDNumber ?? -1} partyId={__result.partyId} validEdge={__result.validEdge}");
        }

        private static void TrackPrefix(WorldParty p)
        {
            CourierLoad c = p?.courier;
            if (c == null) return;
            Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} track party={p.ID} stage={c.stage} cleanup={c.cleanup} roster={string.Join(",", c.roster)}");
        }

        private static void UntrackPrefix(WorldParty p)
        {
            CourierLoad c = p?.courier;
            if (c == null) return;
            Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} untrack party={p.ID} stage={c.stage} roster={string.Join(",", c.roster)}");
        }

        private static void TakeDeparturePostfix(Lord lord, IncidentContext ctx, bool __result)
        {
            WorldParty party = WorldParty.All.FirstOrDefault(p => p.courier != null && p.courier.lordId == lord?.loadID && !p.Destroyed);
            int notified = -1;
            try
            {
                exitsField ??= AccessTools.Field(typeof(Couriers), "exits");
                if (exitsField.GetValue(null) is System.Collections.IDictionary exits)
                {
                    Type exitType = exits.GetType().GetGenericArguments()[1];
                    System.Reflection.FieldInfo partyField = AccessTools.Field(exitType, "party");
                    System.Reflection.FieldInfo notifiedField = AccessTools.Field(exitType, "notified");
                    foreach (object exit in exits.Values)
                        if (partyField.GetValue(exit) is WorldParty ep && ep == party && notifiedField.GetValue(exit) is true)
                            notified++;
                }
            }
            catch (Exception) { notified = -2; }
            Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} takeparty lord={lord?.loadID ?? -1} result={__result} ctxPawns={ctx?.pawnsExited ?? -1} " +
                $"party={party?.ID ?? -1} exited={party?.courier.exited.Count ?? -1}/{party?.courier.roster.Count ?? -1} notifiedInExits={notified}");
        }

        private static void LordRemovedPrefix(Lord lord)
        {
            WorldParty party = WorldParty.All.FirstOrDefault(p => p.courier != null && p.courier.lordId == lord?.loadID && !p.Destroyed);
            if (party == null) return;
            CourierLoad c = party.courier;
            Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} lordgone party={party.ID} lord={lord.loadID} job={lord.LordJob?.GetType().Name ?? "-"} " +
                $"stage={c.stage} cleanup={c.cleanup} reason={c.reasonKey ?? "-"} exited={c.exited.Count}/{c.roster.Count} owned={lord.ownedPawns.Count}");
            Census(party, lord, c);
        }

        private static void Census(WorldParty party, Lord lord, CourierLoad c)
        {
            Map map = lord?.Map;
            foreach (int id in c.roster)
            {
                Pawn pawn = map != null ? map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id)
                    : Find.WorldPawns.AllPawnsAlive.FirstOrDefault(p => p.thingIDNumber == id);
                pawn ??= Find.WorldPawns.AllPawnsAlive.FirstOrDefault(p => p.thingIDNumber == id);
                string seen = events.TryGetValue(id, out List<string> list) ? string.Join(" | ", list) : "-";
                Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} census party={party.ID} rosterid={id} exitedlist={c.exited.Contains(id)} {seen} " +
                    $"final={(pawn == null ? "gone" : Describe(pawn))}");
            }
        }

        private static void Sweep()
        {
            foreach (WorldParty party in WorldParty.All.ToArray())
            {
                CourierLoad c = party.courier;
                if (c == null || !c.Local) continue;
                Map map = Find.Maps.FirstOrDefault(m => m.uniqueID == c.mapId);
                foreach (int id in c.roster)
                {
                    Pawn pawn = map?.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id)
                        ?? Find.WorldPawns.AllPawnsAlive.FirstOrDefault(p => p.thingIDNumber == id);
                    Log.Message($"[LWTrace] tick={Find.TickManager.TicksGame} sweep party={party.ID} stage={c.stage} rosterid={id} " +
                        $"state={(pawn == null ? "gone" : Describe(pawn))}");
                }
            }
        }

        // Diagnosis of a refused exit: re-evaluate every term the production guard reads.
        private static readonly Dictionary<string, System.Reflection.MethodInfo> probes = new();
        private static int Now => Find.TickManager.TicksGame;

        private static object Invoke(string name, params object[] args)
        {
            try
            {
                if (!probes.TryGetValue(name, out System.Reflection.MethodInfo method))
                    probes[name] = method = AccessTools.Method(typeof(Couriers), name);
                return method.Invoke(null, args);
            }
            catch (Exception ex) { return "!" + (ex.InnerException ?? ex).GetType().Name; }
        }

        private static bool Flag(string name, params object[] args) => Invoke(name, args) is true;
        private static string Pair(string name, object value) => name + "=" + value;
        private static string Tick(string tag, string line) => $"[LWTrace] tick={Now} {tag} {line}";

        private static void Conditions(Pawn pawn, WorldParty party, string tag)
        {
            try { ConditionsBody(pawn, party, tag); }
            catch (Exception ex) { Log.Message(Tick(tag + "cond-error", ex.GetType().Name + ": " + ex.Message)); }
        }

        private static void ConditionsBody(Pawn pawn, WorldParty party, string tag)
        {
            CourierLoad c = party.courier;
            Lord lord = pawn.GetLord();
            Map map = Invoke("Colony", c) as Map;
            bool collector = pawn.thingIDNumber == c.collectorId;
            object[] terms = { party, null };
            bool termsOk = Invoke("TermsValid", terms) is true;
            Corpse body = terms[1] as Corpse;
            bool rosterOk = Flag("Roster", party, lord);
            object[] exitsArgs = { party, null, 0f };
            bool exitsOk = Invoke("ExitsValid", exitsArgs) is true;
            float free = (float)(exitsArgs[2] ?? 0f);
            var head = new List<string>
            {
                Pair("pawn", pawn.thingIDNumber), Pair("kind", pawn.kindDef.defName), Pair("animal", !pawn.RaceProps.Humanlike),
                Pair("party", party.ID), Pair("stage", c.stage.ToString()), Pair("collector", collector), Pair("lord", lord?.loadID ?? -1),
                Pair("live", Flag("Live", party)), Pair("spawned", pawn.Spawned), Pair("teleporting", pawn.teleporting),
                Pair("caravan", pawn.IsCaravanMember()), Pair("onEdge", pawn.Position.OnEdge(pawn.Map)), Pair("terms", termsOk),
                Pair("roster", rosterOk), Pair("exits", exitsOk), Pair("freeKg", free.ToString("F1")),
                Pair("alreadyExited", c.exited.Contains(pawn.thingIDNumber)), Pair("matches", Flag("Matches", pawn, c, pawn.CurJob)),
                Pair("staged", Flag("Staged", pawn)),
                Pair("room", collector ? Flag("Room", party, lord, body) : "n/a"),
                Pair("toil", lord?.CurLordToil?.GetType().Name ?? "-"), Pair("lordJob", lord?.LordJob?.GetType().Name ?? "-"),
                Pair("owned", lord?.ownedPawns.Count ?? -1), Pair("rosterCount", c.roster.Count)
            };
            Log.Message(Tick(tag + "cond", string.Join(" ", head)));
            if (!termsOk) Log.Message(Tick(tag + "terms", TermsDetail(party, c, body)));
            if (!rosterOk || !exitsOk) Log.Message(Tick(tag + "roster", RosterDetail(party, lord, c, map)));
            foreach (Pawn member in lord?.ownedPawns ?? new List<Pawn>())
            {
                string fails = Failed(member, party, lord, c, map, exited: false);
                if (fails != null) Log.Message(Tick(tag + "member", fails));
            }
            foreach (int id in c.exited)
            {
                Pawn member = Find.WorldPawns.AllPawnsAlive.FirstOrDefault(p => p.thingIDNumber == id);
                if (member == null && c.departing.TryGetValue(id, out Pawn known)) member = known;
                string fails = member == null ? Pair("missing", id) : Failed(member, party, lord, c, map, exited: true);
                if (fails != null) Log.Message(Tick(tag + "exitedpawn", $"id={id} " + fails));
            }
        }

        private static string TermsDetail(WorldParty party, CourierLoad c, Corpse body)
        {
            WarDeadRecord r = Invoke("Record", party) as WarDeadRecord;
            Settlement town = LivingWorldComponent.WorldObjectById(c.townId) as Settlement;
            Map map = Invoke("Colony", c) as Map;
            return string.Join(" ",
                Pair("ready", Couriers.Ready), Pair("local", c.Local), Pair("asked", r?.asked == true),
                Pair("deadlineSame", r != null && r.deadlineTick == c.deadlineTick), Pair("inTime", Now <= c.deadlineTick),
                Pair("creditClosed", c.creditClosed), Pair("debitAttempted", c.debitAttempted),
                Pair("visitOpen", c.visitUntil < 0 || Now <= c.visitUntil), Pair("visitUntil", c.visitUntil + "/" + Now),
                Pair("carrierFaction", party.Faction?.loadID == c.carrierFactionId),
                Pair("origin", party.Origin is { Spawned: true } origin && origin.Faction == party.Faction),
                Pair("townAccepts", town == null || r == null ? "n/a" : Safe(() => WarDead.AcceptsAt(r, town)).ToString()),
                Pair("relations", town != null && Flag("Relations", town.Faction, party.Faction, c.Kin)),
                Pair("requesterFaction", LivingWorldComponent.Instance.FactionById(c.requesterId) == town?.Faction),
                Pair("bodyFound", body != null), Pair("exact", Flag("Exact", c, body)),
                Pair("forbidden", body != null && body.IsForbidden(Faction.OfPlayer)),
                Pair("mass", body == null ? "-" : body.GetStatValue(StatDefOf.Mass).ToString("F3") + "/" + c.massKg.ToString("F3")),
                Pair("colony", map != null), Pair("cargoIsBody", Invoke("Cargo", c) as Corpse == body),
                Pair("carriedByCollector", Invoke("Collector", c) is Pawn collector && collector.carryTracker?.CarriedThing == body));
        }

        private static object Safe(Func<bool> test)
        {
            try { return test(); }
            catch (Exception ex) { return "!" + (ex.InnerException ?? ex).GetType().Name; }
        }

        private static string RosterDetail(WorldParty party, Lord lord, CourierLoad c, Map map)
        {
            int owned = lord?.ownedPawns.Count ?? -1;
            return string.Join(" ",
                Pair("lordNull", lord == null), Pair("mapNull", map == null),
                Pair("lordId", (lord?.loadID ?? -2) + "/" + c.lordId), Pair("lordMap", lord != null && lord.Map == map),
                Pair("lordFaction", lord != null && lord.faction == party.Faction),
                Pair("lordListed", lord != null && map != null && map.lordManager.lords.Contains(lord)),
                Pair("count", owned + "+" + c.exited.Count + "/" + c.roster.Count),
                Pair("kin", c.Kin), Pair("rosterCount", c.roster.Count),
                Pair("lordJob", lord?.LordJob?.GetType().Name ?? "-"), Pair("toil", lord?.CurLordToil?.GetType().Name ?? "-"),
                Pair("dismissed", c.dismissed), Pair("context", Bridge.ContextOf(lord)?.kind.ToString() ?? "-"));
        }

        private static string Failed(Pawn pawn, WorldParty party, Lord lord, CourierLoad c, Map map, bool exited)
        {
            var fails = new List<string>();
            void Check(string name, bool bad) { if (bad) fails.Add(name); }
            Check("dead", pawn.Dead);
            Check("destroyed", pawn.Destroyed);
            Check("downed", pawn.Downed);
            Check("prisoner", pawn.IsPrisoner);
            Check("wrongFaction", pawn.Faction != party.Faction);
            Check("cannotMove", !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving));
            if (exited)
            {
                Check("spawned", pawn.Spawned);
                Check("holdingOwner", pawn.holdingOwner != null);
                Check("teleporting", pawn.teleporting);
                Check("notInWorldPawns", !Find.WorldPawns.Contains(pawn));
                Check("caravanMember", pawn.IsCaravanMember());
                Check("kidnapped", PawnUtility.IsKidnappedPawn(pawn));
                Check("notRostered", !c.roster.Contains(pawn.thingIDNumber));
                if (c.Kin) { Check("notAdult", pawn.ageTracker.Adult); Check("notHuman", pawn.RaceProps.Humanlike); }
            }
            else
            {
                Check("notMember", Invoke("Member", pawn) as WorldParty != party);
                Check("alreadyExited", c.exited.Contains(pawn.thingIDNumber));
                Check("wrongLord", pawn.GetLord() != lord);
                if (pawn.thingIDNumber == c.collectorId || pawn.thingIDNumber == c.companionId) Check("immobile", !Flag("Fit", pawn, map));
                if (pawn.thingIDNumber == c.collectorId && !c.Kin)
                    Check("traderKind", pawn.TraderKind?.defName != c.kindName);
            }
            return fails.Count == 0 ? null :
                $"id={pawn.thingIDNumber} kind={pawn.kindDef.defName} animal={!pawn.RaceProps.Humanlike} job={pawn.CurJob?.def?.defName ?? "-"} " +
                $"health={string.Join(",", pawn.health.hediffSet.hediffs.Take(4).Select(h => h.def.defName))} fails={string.Join(",", fails)} {Describe(pawn)}";
        }
    }
}