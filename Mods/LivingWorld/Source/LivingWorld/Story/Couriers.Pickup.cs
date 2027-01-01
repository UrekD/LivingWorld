using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    internal static partial class Couriers
    {
        private const int SixHours = 6 * GenDate.TicksPerHour;

        private static bool Launch(CourierQuote q, int[] roster)
        {
            WarDeadRecord r = Comp.warDead.Find(a => a.id == q.RecordId);
            if (r == null || !Ready || For(r.id) != null) return false;
            Map map = WarDead.BodyOf(r)?.Map;
            bool kin = q.Mode == ReturnMode.Kin;
            Pawn trader = LocalPawn(map,q.TraderId);
            Lord lord = trader?.GetLord();
            Faction carrier = Comp.FactionById(q.FactionId);
            var kind = kin ? LWPartyDefOf.LW_KinCollection : LWPartyDefOf.LW_Merchants;
            if (map?.uniqueID != q.MapId || !PartyBudget.CanMake(kind) || !Bridge.PartiesAllowed(carrier) ||
                LivingWorldComponent.WorldObjectById(q.SourceId) is not Settlement { Spawned: true } origin || origin.Faction != carrier ||
                LivingWorldComponent.WorldObjectById(q.TownId) is not Settlement town || !WarDead.AcceptsAt(r,town)) return false;
            WorldParty p = null;
            bool complete = false;
            try
            {
                WorldParty.Launch(kind,carrier,origin,kin ? map.Parent : null,null, party =>
                {
                    p = party;
                    p.recordId = r.id;
                    p.contextId = q.ContextId;
                    p.speedFactor = 1;
                    if (!kin) { p.SetTraderKind(trader.TraderKind); p.Tile = map.Tile; p.Retarget(null); }
                    p.courier = new CourierLoad(p)
                    {
                        mode = q.Mode, stage = kin ? TripStage.Approaching : TripStage.Collecting,
                        corpseId = q.CorpseId, pawnId = r.pawn.thingIDNumber, diedTick = r.diedTick, deadlineTick = r.deadlineTick,
                        requesterId = r.factionId, originalHomeId = r.homeId, townId = town.ID, carrierFactionId = carrier.loadID,
                        mapParentId = q.ParentId, mapId = q.MapId, lordId = q.LordId, traderId = q.TraderId, collectorId = q.TraderId,
                        bookedTick = Now, visitUntil = kin ? -1 : Now + SixHours, fee = q.Fee, edges = q.Edges, massKg = q.Kg,
                        travelTicks = q.TravelTicks, approachTicks = q.ApproachTicks, name = r.name, townName = town.Label,
                        requesterName = town.Faction.Name, traderName = trader?.LabelShort, carrierName = carrier.Name,
                        mapName = map.Parent.Label, homeTile = map.Tile, pickupCell = q.Cell, roster = roster.ToList(), kindName = q.KindName
                    };
                });
                if (!Live(p) || For(r.id) != p || !TermsValid(p, out Corpse body)) return Failed("registration");
                if (!kin)
                {
                    CourierLoad c = p.courier;
                    if (Dismissal(lord) is not Transition transition || !Roster(p,lord) || lord.ownedPawns.Any(a => !Mobile(a,map))
                        || !trader.CanTradeNow || trader.mindState.traderDismissed) return Failed("dismissal requirements");
                    if (PickupJob(p,trader,body) is not Job pickup) return Failed("pickup job");
                    c.dismissed = trader.mindState.traderDismissed = true;
                    // The dismissal ends the merchant's job and gives them the next one at once. On an edge cell the exit
                    // order would take them off the map in that same call, so the pickup has to wait first in their queue.
                    trader.jobs.jobQueue.EnqueueFirst(pickup);
                    transition.Execute(lord);
                    if (!Live(p) || lord.CurLordToil != transition.target || !Roster(p,lord)) return Failed("dismissal result");
                    if (trader.jobs.jobQueue.Extract(pickup) != null) trader.jobs.StartJob(pickup,JobCondition.InterruptForced,preToilReservationsCanFail:true);
                    if (!Matches(trader,c,trader.CurJob) || c.stage != TripStage.Collecting) return Failed("pickup start");
                }
                complete = true;
                Notice(p,kin ? "KinSent" : "Booked");
                return true;
            }
            catch (Exception ex) { Warn(ex); return false; }
            finally
            {
                if (!complete && p != null)
                {
                    if (p.Spawned && p.courier != null) Cancel(p);
                    else Untrack(p);
                    // The dismissal passes over a merchant without a job: their queued pickup must not outlive a trip that is called off.
                    if (p.courier is CourierLoad c) trader?.jobs?.jobQueue.RemoveAll(trader,j => j.def == LWCourierDefOf.LW_CourierPickup && j.loadID == c.jobId);
                }
            }
        }

        private static bool Failed(string operation)
        {
            if (Testing.AutoTest.Active) LWLog.Warning("courier booking interrupted during " + operation);
            return false;
        }

        /// <summary>How often a body's mass was worked out, for tests.</summary>
        internal static int StatWeighed;

        private static float Weigh(Corpse body)
        {
            StatWeighed++;
            return body.GetStatValue(StatDefOf.Mass);
        }

        private static bool TermsValid(WorldParty p, out Corpse body) =>
            TermsHold(p, out body) && Weigh(body) <= p.courier.massKg; // a lighter body still fits

        // All the terms but the mass, for every step of a kin party on its way here: working out a mass goes over all the
        // body wears. CheckLocal weighs it every 250 ticks and ArriveKin before anyone is sent in.
        private static bool TermsHold(WorldParty p, out Corpse body)
        {
            CourierLoad c = p.courier;
            WarDeadRecord r = Record(p);
            body = WarDead.BodyOf(r);
            return Ready && c.Local && r?.asked == true && r.deadlineTick == c.deadlineTick && Now <= c.deadlineTick &&
                !c.creditClosed && !c.debitAttempted && (c.visitUntil < 0 || Now <= c.visitUntil) &&
                p.Faction?.loadID == c.carrierFactionId && p.Origin is { Spawned: true } origin && origin.Faction == p.Faction &&
                LivingWorldComponent.WorldObjectById(c.townId) is Settlement town && WarDead.AcceptsAt(r,town) &&
                Relations(town.Faction,p.Faction,c.Kin) && Comp.FactionById(c.requesterId) == town.Faction &&
                Exact(c,body) && !body.IsForbidden(Faction.OfPlayer) &&
                Colony(c) is Map map && (body.Spawned ? body.Map == map && body.Position == c.pickupCell :
                    Cargo(c) == body || Collector(c)?.carryTracker?.CarriedThing == body);
        }

        // An exit notification proves a past event, not continued world custody. The
        // transient references save repeated WorldPawns scans while the group is split.
        private static bool ExitsValid(WorldParty p, Corpse body, out float free)
        {
            free = 0;
            CourierLoad c = p.courier;
            if (c.Kin && (c.roster.Count != 2 || c.collectorId == c.companionId ||
                !c.roster.Contains(c.collectorId) || !c.roster.Contains(c.companionId))) return false;
            for (int i = 0; i < c.exited.Count; i++)
            {
                int id = c.exited[i];
                if (!c.roster.Contains(id) || c.exited.IndexOf(id) != i) return false;
                if (!c.departing.TryGetValue(id,out Pawn pawn))
                {
                    foreach (Pawn candidate in Find.WorldPawns.AllPawnsAlive)
                        if (candidate.thingIDNumber == id) { pawn = candidate; break; }
                    if (pawn == null) return false;
                    c.departing.Add(id,pawn);
                }
                if (pawn.Dead || pawn.Destroyed || pawn.Spawned || pawn.Downed || pawn.IsPrisoner ||
                    pawn.Faction != p.Faction || pawn.holdingOwner != null ||
                    pawn.teleporting || !Find.WorldPawns.Contains(pawn) || pawn.IsCaravanMember() || PawnUtility.IsKidnappedPawn(pawn) ||
                    !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving) ||
                    c.Kin && (!pawn.ageTracker.Adult || !pawn.RaceProps.Humanlike)) return false;
                if (!c.Kin && body != null) free += Free(pawn,body);
            }
            return true;
        }

        private static bool Roster(WorldParty p, Lord lord)
        {
            CourierLoad c = p.courier;
            Map map = Colony(c);
            if (lord == null || map == null || lord.loadID != c.lordId || lord.Map != map || lord.faction != p.Faction ||
                !map.lordManager.lords.Contains(lord) || lord.ownedPawns.Count + c.exited.Count != c.roster.Count ||
                !ExitsValid(p,null,out _)) return false;
            if (c.Kin)
            {
                if (lord.LordJob is not LordJob_KinCollection job || job.partyId != p.ID || c.roster.Count != 2) return false;
            }
            else if (Bridge.ContextOf(lord) is not { kind: ContextKind.Trade } ctx || ctx.id != p.contextId ||
                ctx.originId != p.originId || !Bridge.Linked(ctx, p.Faction) || lord.LordJob is not LordJob_TradeWithColony) return false;
            foreach (Pawn pawn in lord.ownedPawns)
            {
                if (pawn.Faction != p.Faction || Member(pawn) != p || c.exited.Contains(pawn.thingIDNumber) || pawn.GetLord() != lord) return false;
                // Another member can be unfit for a moment before vanilla takes them out of the lord (carried off in an arrest).
                if ((pawn.thingIDNumber == c.collectorId || pawn.thingIDNumber == c.companionId) && !Fit(pawn,map)) return false;
                if (pawn.thingIDNumber == c.collectorId && (pawn.Faction != p.Faction || !c.Kin && pawn.TraderKind?.defName != c.kindName)) return false;
            }
            return true;
        }

        // Vanilla takes a member out of the lord for good when they are downed, killed, captured, recruited or walk off, and
        // leaves them behind. So does the trip, and they are free of it. Whoever left the map, or is just leaving it, stays in
        // the roster. So do a lost collector and a kin pair: without them the roster no longer adds up and the trip ends.
        private static bool LeaveBehind(WorldParty p, Lord lord)
        {
            CourierLoad c = p.courier;
            if (c.Kin || !c.Local || lord == null || lord.loadID != c.lordId || lord.ownedPawns.Count + c.exited.Count >= c.roster.Count) return false;
            int before = c.roster.Count;
            for (int i = before - 1; i >= 0; i--)
            {
                int id = c.roster[i];
                if (id == c.collectorId || c.exited.Contains(id) || lord.ownedPawns.Any(a => a.thingIDNumber == id)
                    || exits.Any(e => e.Value.party == p && e.Key.thingIDNumber == id)) continue;
                c.roster.RemoveAt(i);
                if (members.TryGetValue(id,out WorldParty owner) && owner == p) members.Remove(id);
            }
            return c.roster.Count != before;
        }

        // The group as it is now: without the members it lost, if the others can still carry the body.
        private static bool GroupHolds(WorldParty p, Lord lord, Corpse body)
        {
            if (LeaveBehind(p,lord) && !Room(p,lord,body))
            {
                Stop(p,CleanupAction.ReleaseLocal,"GroupChanged");
                return false;
            }
            return Roster(p,lord);
        }

        private static bool Room(WorldParty p, Lord lord, Corpse body)
        {
            if (!ExitsValid(p,body,out float kg)) return false;
            if (p.courier.Kin) return true;
            if (lord != null)
                foreach (Pawn pawn in lord.ownedPawns) kg += Free(pawn,body);
            return float.IsFinite(kg) && kg >= p.courier.massKg;
        }

        internal static bool ArriveKin(WorldParty p)
        {
            if (Bridge.Scope != null) return false;
            CourierLoad c = p.courier;
            Map map = Colony(c);
            if (map == null || p.Tile != c.homeTile || p.Destination != map.Parent || !TermsValid(p,out Corpse body)
                || Loose(body,map) != null || ArrivalHolds.Blocked(map,p.Faction,out _) || MemberKind(p.Faction.def) is not PawnKindDef kind
                || !RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 cell,map,0f,false,
                    x => Edge(map,x) && map.reachability.CanReach(x,body,PathEndMode.Touch,TraverseMode.NoPassClosedDoors,Danger.Some)
                         && GenAdj.CardinalDirections.Any(d => Edge(map,x+d))))
            {
                Cancel(p);
                return false;
            }
            var people = new List<Pawn>(2);
            bool success = false;
            try
            {
                IntVec3 other = cell + GenAdj.CardinalDirections.First(d => Edge(map,cell+d));
                foreach (IntVec3 site in new[] { cell,other })
                {
                    Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind,p.Faction,forceGenerateNewPawn:true,canGeneratePawnRelations:false));
                    if (pawn == null || people.Contains(pawn)) return false;
                    people.Add(pawn);
                    if (pawn.Faction != p.Faction || !pawn.ageTracker.Adult || pawn.Dead || pawn.Downed || !pawn.RaceProps.Humanlike || !Edge(map,site)) return false;
                    GenSpawn.Spawn(pawn,site,map);
                    if (!Mobile(pawn,map) || pawn.Position != site || !CanCarry(pawn,body)) return false;
                }
                if (!TermsValid(p,out body) || Bridge.Scope != null || !Live(p)) return false;
                c.collectorId = people[0].thingIDNumber;
                c.companionId = people[1].thingIDNumber;
                c.roster.Add(c.collectorId);
                c.roster.Add(c.companionId);
                Track(p);
                Lord lord = LordMaker.MakeNewLord(p.Faction,new LordJob_KinCollection(p.ID),map,people);
                c.lordId = lord.loadID;
                if (!Roster(p,lord)) return false;
                p.Retarget(null);
                c.visitUntil = Now + SixHours;
                c.stage = TripStage.Collecting;
                success = StartJobs(p,people[0],people[1],body);
                if (success) Notice(p,"Entered");
            }
            catch (Exception ex) { Warn(ex); }
            finally
            {
                if (!success)
                {
                    foreach (Pawn pawn in people)
                        if (!pawn.Spawned && !pawn.Discarded && !Find.WorldPawns.Contains(pawn)) Find.WorldPawns.PassToWorld(pawn);
                    Cancel(p);
                    EndJobs(p,map);
                    SendOut(map,p.Faction,people);
                }
            }
            return false;
        }

        private static Job PickupJob(WorldParty p, Pawn actor, Corpse body)
        {
            CourierLoad c = p.courier;
            if (!TermsValid(p,out var current) || current != body || Loose(body,actor.Map) != null || !CanCarry(actor,body)
                || !Room(p,actor.GetLord(),body) || !actor.CanReach(body,PathEndMode.Touch,Danger.Some)
                || !ExitCells(actor.Map,body,actor,c.Kin,out c.exitCell,out c.companionCell)) return null;
            Job job = JobMaker.MakeJob(LWCourierDefOf.LW_CourierPickup,body,c.exitCell);
            c.jobId = job.loadID;
            return job;
        }

        private static bool StartJobs(WorldParty p, Pawn actor, Pawn companion, Corpse body)
        {
            CourierLoad c = p.courier;
            if (PickupJob(p,actor,body) is not Job job || !companion.CanReach(c.companionCell,PathEndMode.OnCell,Danger.Some)) return false;
            Job wait = JobMaker.MakeJob(LWCourierDefOf.LW_CourierPickup,LocalTargetInfo.Invalid,c.companionCell);
            c.companionJobId = wait.loadID;
            companion.jobs.StartJob(wait,JobCondition.InterruptForced,preToilReservationsCanFail:true);
            if (companion.CurJob != wait) return false;
            actor.jobs.StartJob(job,JobCondition.InterruptForced,preToilReservationsCanFail:true);
            return actor.CurJob == job && c.stage == TripStage.Collecting;
        }

        private static bool Matches(Pawn pawn, CourierLoad c, Job job)
        {
            if (job?.def != LWCourierDefOf.LW_CourierPickup || pawn.CurJob != job) return false;
            return pawn.thingIDNumber == c.collectorId ? job.loadID == c.jobId && job.targetA.Thing?.thingIDNumber == c.corpseId && job.targetB.Cell == c.exitCell
                : pawn.thingIDNumber == c.companionId && job.loadID == c.companionJobId && job.targetB.Cell == c.companionCell;
        }

        internal static bool ValidJob(Pawn pawn, Job job)
        {
            WorldParty p = Member(pawn);
            if (!Live(p) || !Matches(pawn,p.courier,job) || !TermsValid(p,out Corpse body) || !GroupHolds(p,pawn.GetLord(),body)) return false;
            return !body.Spawned || Loose(body,pawn.Map,Collector(p.courier)?.CurJob) == null;
        }

        internal static bool Grab(Pawn pawn, Job job)
        {
            WorldParty p = Member(pawn);
            if (!ValidJob(pawn,job) || job.targetA.Thing is not Corpse body || !body.Spawned ||
                !CanCarry(pawn,body) || !Room(p,pawn.GetLord(),body)) return false;
            bool ok = false;
            try { ok = pawn.carryTracker.TryStartCarry(body,1,false) == 1; }
            catch (Exception ex) { Warn(ex); }
            finally
            {
                Recover(p,body);
                if (!ok || !Owned(pawn.carryTracker.innerContainer,body) || !Exact(p.courier,body)) Stop(p,CleanupAction.ReleaseLocal,"Interrupted");
            }
            return ok && p.courier.stage == TripStage.Collecting;
        }

        private const int MaxReissues = 6;
        private static readonly Dictionary<WorldParty,int> reissues = new();

        // A vanilla toil switch can end the booked job while every promise still holds;
        // re-issue it (bounded, transient, never saved) instead of cancelling the trip.
        private static bool Reissue(WorldParty p, Pawn pawn)
        {
            CourierLoad c = p.courier;
            bool collector = pawn.thingIDNumber == c.collectorId;
            if (!collector && pawn.thingIDNumber != c.companionId) return false;
            int bookedId = collector ? c.jobId : c.companionJobId;
            if (pawn.jobs.jobQueue.Any(q => q.job?.loadID == bookedId)) return true;
            if (reissues.GetValueOrDefault(p) >= MaxReissues) return false;
            if (!Live(p) || !c.Local || c.stage != TripStage.Collecting || c.lordEnded) return false;
            if (!TermsValid(p,out Corpse body) || !GroupHolds(p,pawn.GetLord(),body)) return false;
            if (GenHostility.AnyHostileActiveThreatTo(pawn.Map,p.Faction,true)) return false;
            // The job tracker drops anything left in hand after driver cleanup; park it first.
            if (collector && pawn.carryTracker?.CarriedThing is Corpse carried && Exact(c,carried) && c.contents.Count == 0)
                Transfer(p,carried,c.contents);
            // Vanilla clears the job queue right after an upset pawn's job ends. Wait for Recovered; the time limits still count.
            if (pawn.InMentalState) return true;
            Job job = collector ? JobMaker.MakeJob(LWCourierDefOf.LW_CourierPickup,body,c.exitCell)
                : JobMaker.MakeJob(LWCourierDefOf.LW_CourierPickup,LocalTargetInfo.Invalid,c.companionCell);
            if (collector) c.jobId = job.loadID; else c.companionJobId = job.loadID;
            reissues[p] = reissues.GetValueOrDefault(p) + 1;
            pawn.jobs.jobQueue.EnqueueFirst(job);
            return true;
        }

        // A calm actor gets the lord's exit duty at once and could walk off the map without the job
        // before the next check, so re-issue it now. A refusal is left to that check.
        internal static void Recovered(Pawn pawn)
        {
            if (Member(pawn) is not WorldParty p || !pawn.Spawned || pawn.Dead || pawn.InMentalState || exits.ContainsKey(pawn)
                || Matches(pawn,p.courier,pawn.CurJob)) return;
            try { Reissue(p,pawn); }
            catch (Exception ex) { Warn(ex); }
        }

        // A re-issued job starts with the body parked in the party's hold; take it back into the
        // collector's hand before the walk to the edge.
        internal static bool Take(Pawn pawn, Job job)
        {
            WorldParty p = Member(pawn);
            if (!ValidJob(pawn,job) || job.targetA.Thing is not Corpse body || Cargo(p.courier) != body || !CanCarry(pawn,body)) return false;
            Transfer(p,body,pawn.carryTracker.innerContainer);
            return Owned(pawn.carryTracker.innerContainer,body) && Exact(p.courier,body);
        }

        internal static bool Parked(Pawn pawn, Job job) =>
            job.targetA.HasThing && job.targetA.Thing is Corpse b && Member(pawn)?.courier is CourierLoad c && Cargo(c) == b;

        internal static void Interrupted(Pawn pawn, Job job)
        {
            if (Member(pawn) is not WorldParty p || exits.ContainsKey(pawn)) return;
            CourierLoad c = p.courier;
            if (c.exited.Contains(pawn.thingIDNumber) || (c.jobId != job.loadID && c.companionJobId != job.loadID)) return;
            if (Reissue(p,pawn)) return;
            Cancel(p);
            // The job tracker tries to drop a load immediately after driver cleanup. Keep the
            // exact body in the parked hold until we can verify its placement and forbid state.
            if (c.cleanup == CleanupAction.ReleaseLocal && pawn.thingIDNumber == c.collectorId &&
                pawn.carryTracker?.CarriedThing is Corpse body && Exact(c,body) && c.contents.Count == 0)
                Transfer(p,body,c.contents);
        }
    }
}
