using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    [DefOf]
    public static class LWCourierDefOf
    {
        public static JobDef LW_CourierPickup;
        static LWCourierDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWCourierDefOf));
    }

    public sealed class LordJob_KinCollection : LordJob
    {
        internal int partyId = -1;
        public LordJob_KinCollection() { }
        internal LordJob_KinCollection(int partyId) => this.partyId = partyId;
        public override bool AddFleeToil => false;
        public override bool CanAutoAddPawns => false;
        public override void ExposeData() => Scribe_Values.Look(ref partyId,"lw_partyId",-1);
        public override StateGraph CreateGraph()
        {
            var graph = new StateGraph();
            graph.AddToil(new LordToil_Wait(false));
            return graph;
        }
    }

    public sealed class JobDriver_CourierPickup : JobDriver
    {
        public override string GetReport() => Couriers.Text(job.targetA.HasThing ? "Job" : "Companion");
        public override bool TryMakePreToilReservations(bool errorOnFailed) =>
            pawn.Reserve(job.targetA.HasThing ? job.targetA : job.targetB, job, 1, -1, null, errorOnFailed);

        protected override IEnumerable<Toil> MakeNewToils()
        {
            AddFinishAction(_ => Couriers.Interrupted(pawn,job));
            this.FailOn(() => !Couriers.ValidJob(pawn,job));
            // RimWorld saves only curToilIndex and rebuilds this list on load: yield the same
            // four toils always; a body already in hand, parked or absent needs no approach.
            Toil go = Toils_Goto.GotoThing(TargetIndex.A,PathEndMode.Touch);
            Func<bool> bodyReady = () => !job.targetA.HasThing || pawn.carryTracker?.CarriedThing == job.targetA.Thing || Couriers.Parked(pawn,job);
            List<Func<JobCondition>> fails = new List<Func<JobCondition>>(go.endConditions);
            go.endConditions.Clear();
            go.endConditions.Add(() =>
            {
                if (bodyReady()) return JobCondition.Ongoing;
                foreach (Func<JobCondition> fail in fails)
                {
                    JobCondition condition = fail();
                    if (condition != JobCondition.Ongoing) return condition;
                }
                return JobCondition.Ongoing;
            });
            Action approach = go.initAction;
            go.initAction = () => { if (bodyReady()) ReadyForNextToil(); else approach(); };
            yield return go;
            yield return Toils_General.Do(() =>
            {
                if (!job.targetA.HasThing || pawn.carryTracker?.CarriedThing == job.targetA.Thing) return;
                if (Couriers.Parked(pawn,job)) { if (!Couriers.Take(pawn,job)) EndJobWith(JobCondition.Incompletable); }
                else if (!Couriers.Grab(pawn,job)) EndJobWith(JobCondition.Incompletable);
            });
            yield return Toils_Goto.GotoCell(TargetIndex.B,PathEndMode.OnCell);
            Toil wait = ToilMaker.MakeToil("WaitForCollection");
            wait.defaultCompleteMode = ToilCompleteMode.Never;
            wait.tickAction = () =>
            {
                if (!Couriers.Staged(pawn)) return;
                if (ModsConfig.BiotechActive) MechanitorUtility.Notify_PawnGotoLeftMap(pawn,pawn.Map);
                if (ModsConfig.AnomalyActive && !MetalhorrorUtility.TryPawnExitMap(pawn)) { EndJobWith(JobCondition.Incompletable); return; }
                pawn.ExitMap(false,CellRect.WholeMap(Map).GetClosestEdge(pawn.Position));
            };
            yield return wait;
        }
    }

    [HarmonyPatch(typeof(Pawn),nameof(Pawn.ExitMap))]
    internal static class Patch_CourierExit
    {
        private static void Prefix(Pawn __instance, out (int partyId, float freeKg, bool validEdge) __state) =>
            __state = Couriers.Leaving(__instance);
        private static void Postfix(Pawn __instance, (int partyId, float freeKg, bool validEdge) __state)
        {
            if (__state.partyId >= 0) Couriers.Left(__instance,__state);
        }
    }

    [HarmonyPatch(typeof(MentalState),nameof(MentalState.RecoverFromState))]
    internal static class Patch_CourierRecovered
    {
        private static void Postfix(MentalState __instance) => Couriers.Recovered(__instance.pawn);
    }

    internal static partial class Couriers
    {
        private sealed class Exit
        {
            internal WorldParty party;
            internal bool notified;
        }
        private static readonly Dictionary<Pawn,Exit> exits = new();

        internal static bool Staged(Pawn pawn)
        {
            if (Member(pawn)?.courier is not CourierLoad c || pawn.Position != pawn.CurJob.targetB.Cell || !Edge(pawn.Map,pawn.Position)) return false;
            if (!c.Kin) return true;
            if (pawn.thingIDNumber == c.companionId) return c.exited.Contains(c.collectorId) && Now > c.visitUntil - SixHours;
            Pawn other = LocalPawn(pawn.Map,c.companionId);
            return other != null && other.Position == c.companionCell && Matches(other,c,other.CurJob);
        }

        // Vanilla destroys carried non-pawns inside ExitMap, before registering the pawn in WorldPawns.
        // Transfer first, certify only in the postfix, and never skip vanilla exit.
        internal static (int,float,bool) Leaving(Pawn pawn)
        {
            WorldParty p = Member(pawn);
            // Lost since the last check of the group: they leave as a stranger, not as a member who breaks the trip.
            if (p != null && pawn.GetLord()?.loadID != p.courier.lordId && LeaveBehind(p,LocalLord(p.courier))) p = Member(pawn);
            if (p == null || !p.courier.Local && p.courier.cleanup != CleanupAction.ReleaseLocal) return (-1,0,false);
            CourierLoad c = p.courier;
            bool collector = pawn.thingIDNumber == c.collectorId;
            Corpse carried = collector ? pawn.carryTracker?.CarriedThing as Corpse : null;
            bool protect = carried != null && carried.thingIDNumber == c.corpseId;
            bool ok = false;
            float kg = 0;
            try
            {
                exits[pawn] = new Exit { party = p };
                if (Live(p) && pawn.Spawned && !pawn.teleporting && !pawn.IsCaravanMember() && pawn.Position.OnEdge(pawn.Map)
                    && TermsValid(p,out Corpse body) && GroupHolds(p,pawn.GetLord(),body) && !c.exited.Contains(pawn.thingIDNumber)
                    && (!(collector || c.Kin) || Matches(pawn,c,pawn.CurJob) && Staged(pawn))
                    && (!collector || carried == body && c.contents.Count == 0 && Room(p,pawn.GetLord(),body)))
                {
                    kg = c.Kin ? 0f : Free(pawn,body);
                    if (!collector) ok = true;
                    else
                    {
                        bool moved = pawn.carryTracker.innerContainer.TryTransferToContainer(body,c.contents,false);
                        ok = moved && Cargo(c) == body;
                    }
                }
            }
            catch (Exception ex) { Warn(ex); }
            finally
            {
                if (protect)
                {
                    Recover(p,carried);
                    if (Owned(pawn.carryTracker.innerContainer,carried))
                    {
                        ok = false;
                        TryDrop(p,carried,pawn.MapHeld,pawn.PositionHeld);
                        if (Owned(pawn.carryTracker.innerContainer,carried)) Transfer(p,carried,c.contents);
                        if (Owned(pawn.carryTracker.innerContainer,carried)) Transfer(p,carried,pawn.inventory.innerContainer);
                    }
                    ok &= Cargo(c) == carried;
                }
                if (!ok) Stop(p,CleanupAction.ReleaseLocal,"Interrupted");
            }
            return (p.ID,kg,ok);
        }

        internal static void Exited(Pawn pawn, Lord lord)
        {
            if (exits.Count == 0 || !exits.TryGetValue(pawn,out Exit exit)) return;
            if (exit.notified || exit.party.courier.lordId != lord.loadID || lord != pawn.GetLord())
                Stop(exit.party,CleanupAction.ReleaseLocal,"Interrupted");
            else exit.notified = true;
        }

        internal static void Left(Pawn pawn, (int partyId, float freeKg, bool validEdge) state)
        {
            if (!exits.Remove(pawn,out Exit exit)) return;
            WorldParty p = exit.party;
            CourierLoad c = p.courier;
            if (!state.validEdge || state.partyId != p.ID || !exit.notified || !Live(p) || !c.Local || pawn.Spawned || pawn.Discarded ||
                pawn.Dead || pawn.Downed || pawn.IsCaravanMember() || !Find.WorldPawns.Contains(pawn) || c.exited.Contains(pawn.thingIDNumber))
            {
                Stop(p,CleanupAction.ReleaseLocal,"Interrupted");
                return;
            }
            c.exited.Add(pawn.thingIDNumber);
            c.departing[pawn.thingIDNumber] = pawn;
            if (!ExitsValid(p,null,out _)) { Cancel(p); return; }
            c.exitedFreeKg += state.freeKg;
            if (pawn.thingIDNumber == c.collectorId)
            {
                c.stage = TripStage.Gathering;
                c.visitUntil = Now + SixHours;
            }
        }

        internal static bool TakeDeparture(Lord lord, IncidentContext ctx)
        {
            if (bound.Count == 0) return false;
            foreach (WorldParty p in bound)
            {
                CourierLoad c = p.courier;
                if (c.lordId != lord.loadID || c.lordEnded || !c.Local || lord.faction != p.Faction) continue;
                // The lord also ends with the loss of its last member. Depart checks the room before it takes the fee.
                LeaveBehind(p,lord);
                if (c.Kin ? lord.LordJob is not LordJob_KinCollection kin || kin.partyId != p.ID :
                    ctx?.kind != ContextKind.Trade || ctx.id != p.contextId || ctx.pawnsExited != c.roster.Count ||
                    ctx.factionId != c.carrierFactionId || ctx.originId != p.originId || !Bridge.Linked(ctx, p.Faction)) return false;
                int verified = c.exited.Count;
                foreach (Exit exit in exits.Values) if (exit.party == p && exit.notified) verified++;
                if (verified != c.roster.Count || Cargo(c) == null) return false;
                c.lordEnded = true;
                if (!c.Kin)
                {
                    p.strength = ctx.exitedPower;
                    p.silver = Math.Max(0,ctx.exitedSilver - ctx.silverAtStart);
                    p.cargo[LWDefOf.LW_Food.index] += ctx.lw_food;
                    Bridge.StatReturns++;
                }
                return true;
            }
            return false;
        }
    }
}
