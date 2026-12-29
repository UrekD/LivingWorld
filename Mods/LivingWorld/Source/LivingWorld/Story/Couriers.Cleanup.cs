using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    [HarmonyPatch(typeof(MapDeiniter),nameof(MapDeiniter.Deinit))]
    internal static class Patch_CourierMapRemoving
    {
        private static void Prefix(Map map) => Couriers.MapRemoving(map);
    }

    internal static partial class Couriers
    {
        private static void Warn(Exception e) => LWLog.Warning("courier interrupted: " + e);

        // A map owns a spawned thing before the save lister and cell grid know it. Unwind
        // just that incomplete registration. A normal DeSpawn assumes completed SpawnSetup.
        private static void Recover(WorldParty p, Corpse body)
        {
            CourierLoad c = p.courier;
            if (!Exact(c,body)) return;
            if (body.Map is Map map)
            {
                if (Placed(body,map)) return;
                // A throwing removal notification can interrupt DeSpawn before grid cleanup.
                if (body.Position.GetThingList(map).Contains(body))
                {
                    try { body.DeSpawn(); }
                    catch (Exception ex) { Warn(ex); }
                }
                try { RegionListersUpdater.DeregisterInRegions(body,map); }
                catch (Exception ex) { Warn(ex); }
                try { if (map.spawnedThings.IndexOf(body) >= 0) map.spawnedThings.Remove(body); }
                catch (Exception ex) { Warn(ex); }
                try { if (map.listerThings.Contains(body)) map.listerThings.Remove(body); }
                catch (Exception ex) { Warn(ex); }
                map.thingGrid.Deregister(body);
                body.ForceSetStateToUnspawned();
            }
            if (body.holdingOwner is ThingOwner holder)
            {
                if (holder.IndexOf(body) >= 0) return;
                body.holdingOwner = null;
            }
            // PostRemove can be between unregistering and restoring this very party.
            if (c.contents.Count == 0 && bound.Contains(p))
            {
                try { c.contents.TryAdd(body,false); }
                catch (Exception ex) { Warn(ex); }
            }
            if (Cargo(c) == body || Owned(body.holdingOwner,body)) return;
            if (Colony(c) is Map home)
            {
                try { GenPlace.TryPlaceThing(body,c.pickupCell,home,ThingPlaceMode.Near); }
                catch (Exception ex) { Warn(ex); }
                if (Placed(body,home)) return;
            }
            throw new InvalidOperationException("Could not recover courier body " + body.ThingID);
        }

        private static void Transfer(WorldParty p, Corpse body, ThingOwner target)
        {
            if (!Owned(body.holdingOwner,body) || !Exact(p.courier,body)) return;
            try { body.holdingOwner.TryTransferToContainer(body,target,false); }
            catch (Exception ex) { Warn(ex); }
            finally { Recover(p,body); }
        }

        // Deinit clears even fully registered things. Recover must finish any interrupted despawn first.
        private static bool Placed(Corpse body, Map map) => map != null && !closing.Contains(map.uniqueID)
            && Find.Maps.Contains(map) && body.Spawned && body.Map == map
            && map.listerThings.Contains(body) && body.Position.GetThingList(map).Contains(body)
            && body.holdingOwner == map.spawnedThings && map.spawnedThings.IndexOf(body) >= 0;

        private static bool TryDrop(WorldParty p, Corpse body, Map map, IntVec3 cell)
        {
            if (map == null || closing.Contains(map.uniqueID) || !cell.InBounds(map) || !Find.Maps.Contains(map) || !Exact(p.courier,body)) return false;
            if (Placed(body,map)) return true;
            if (!Owned(body.holdingOwner,body)) return false;
            bool forbidden = body.IsForbidden(Faction.OfPlayer);
            try { body.holdingOwner.TryDrop(body,cell,map,ThingPlaceMode.Near,out _); }
            catch (Exception ex) { Warn(ex); }
            finally
            {
                Recover(p,body);
                if (Exact(p.courier,body)) body.SetForbidden(forbidden,false);
            }
            return Exact(p.courier,body) && Placed(body,map);
        }

        private static void Stop(WorldParty p, CleanupAction action, string reason)
        {
            CourierLoad c = p.courier;
            c.stage = TripStage.Stopping;
            c.cleanup = action;
            if (reason != null) c.reasonKey = reason;
        }

        internal static void Cancel(WorldParty p)
        {
            if (p?.courier?.Local != true) return;
            CourierLoad c = p.courier;
            string reason = "Interrupted";
            if (c.debitAttempted && !c.paid) reason = "Incomplete";
            else if (!Ready) reason = "Off";
            else if (Now > c.deadlineTick) reason = "Late";
            else if (c.visitUntil >= 0 && Now > c.visitUntil) reason = "Timeout";
            else if (Record(p) is not WarDeadRecord r) reason = "Closed";
            else if (WarDead.BodyOf(r) is Corpse body && body.IsForbidden(Faction.OfPlayer)) reason = "Forbidden";
            else if (LivingWorldComponent.WorldObjectById(c.townId) is not Settlement town || !WarDead.AcceptsAt(r,town)) reason = "Changed";
            else if (!Relations(town.Faction,p.Faction,c.Kin)) reason = "Relations";
            Stop(p,CleanupAction.ReleaseLocal,reason);
        }

        internal static void MarkLost(WorldParty p, string reasonKey)
        {
            p.courier.creditClosed = true;
            Stop(p,CleanupAction.DisposeLost,reasonKey);
        }

        internal static void Lost(WorldParty p, string reasonKey)
        {
            if (!Live(p)) return;
            MarkLost(p,reasonKey);
            if (Record(p) is WarDeadRecord r) WarDead.End(r,WarDeadEnd.Lost);
            if (!working.Add(p)) return;
            try { Resolve(p); }
            finally { working.Remove(p); }
        }

        private static void SendOut(Map map, Faction f, IEnumerable<Pawn> people)
        {
            if (map == null || f == null || Bridge.Scope != null) return;
            var survivors = people.Where(a => Fit(a,map) && a.Faction == f && a.GetLord() == null).ToList();
            if (survivors.Count > 0) LordMaker.MakeNewLord(f,new LordJob_ExitMapBest(),map,survivors);
        }

        private static void ReleaseLord(Lord lord)
        {
            if (lord?.LordJob is not LordJob_KinCollection) return;
            var pawns = lord.ownedPawns.ToArray();
            Map map = lord.Map;
            map.lordManager.RemoveLord(lord);
            SendOut(map,lord.faction,pawns);
        }

        // Eligibility to receive a drop is stricter than identity for finding a stranded actor.
        private static Map PickupMap(CourierLoad c) => Find.Maps.Find(m => m.uniqueID == c.mapId);

        private static void EndJobs(WorldParty p, Map map = null)
        {
            CourierLoad c = p.courier;
            map ??= PickupMap(c);
            if (map == null) return;
            bool Own(Job j) => j?.def == LWCourierDefOf.LW_CourierPickup && (j.loadID == c.jobId || j.loadID == c.companionJobId);
            foreach (int id in c.roster)
                if (LocalPawn(map,id) is Pawn pawn)
                {
                    pawn.jobs?.jobQueue.RemoveAll(pawn,Own);
                    if (Own(pawn.CurJob)) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                }
            if (!c.Kin) return;
            // MakeNewLord can throw after adding the pawns and job but before returning its ID.
            foreach (Lord lord in map.lordManager.lords.ToArray())
                if (lord.LordJob is LordJob_KinCollection job && job.partyId == p.ID) ReleaseLord(lord);
            SendOut(map,p.Faction,c.roster.Select(id => LocalPawn(map,id)));
        }

        private static void Orphans(bool all)
        {
            foreach (Map map in Find.Maps)
            {
                foreach (Lord lord in map.lordManager.lords.ToArray())
                    if (lord.LordJob is LordJob_KinCollection job && (all || !bound.Any(p => p.ID == job.partyId && p.courier.lordId == lord.loadID)))
                        ReleaseLord(lord);
                foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToArray())
                {
                    if (pawn.jobs == null || !all && Member(pawn) != null) continue;
                    pawn.jobs.jobQueue.RemoveAll(pawn,j => j.def == LWCourierDefOf.LW_CourierPickup);
                    if (pawn.CurJob?.def == LWCourierDefOf.LW_CourierPickup) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                }
            }
        }

        private static Corpse Retained(WorldParty p, Map map = null)
        {
            CourierLoad c = p.courier;
            if (Cargo(c) is Corpse cargo) return cargo;
            if (c.collectorId < 0) return null;
            Pawn actor = LocalPawn(map ?? PickupMap(c),c.collectorId) ?? Find.WorldPawns.AllPawnsAlive.FirstOrDefault(a => a.thingIDNumber == c.collectorId);
            if (actor?.carryTracker?.CarriedThing is Corpse carried && Exact(c,carried) && Owned(actor.carryTracker.innerContainer,carried)) return carried;
            if (actor?.inventory != null)
                foreach (Thing item in actor.inventory.innerContainer)
                    if (item is Corpse b && Exact(c,b) && Owned(actor.inventory.innerContainer,b)) return b;
            return null;
        }

        private static void ReleaseLocal(WorldParty p)
        {
            CourierLoad c = p.courier;
            Corpse body = Retained(p);
            if (body != null && Cargo(c) == null)
            {
                Transfer(p,body,c.contents);
                if (Cargo(c) != body) return;
            }
            EndJobs(p);
            if (body != null && (c.reasonKey == "MapClosed" || !TryDrop(p,body,Colony(c),c.pickupCell))) return;
            if (c.contents.Count > 0 || Retained(p) != null) return;
            if (!c.resultSent)
            {
                c.resultSent = true;
                Notice(p,c.reasonKey == "Incomplete" ? "Incomplete" : "CalledOff");
            }
            Finish(p);
        }

        private static void Resolve(WorldParty p)
        {
            CourierLoad c = p.courier;
            switch (c.cleanup)
            {
                case CleanupAction.ReleaseLocal:
                    ReleaseLocal(p);
                    break;
                case CleanupAction.DisposeLost:
                    if (Record(p) is WarDeadRecord r) WarDead.End(r,WarDeadEnd.Lost);
                    if (Cargo(c) is Corpse lost && !WarDead.Consume(lost,lost.InnerPawn)) return;
                    if (c.contents.Count != 0) return;
                    Outcome(p,true);
                    Stop(p,CleanupAction.Retire,null);
                    break;
                case CleanupAction.Unload:
                    if (Colony(c) is not Map map || p.Tile != map.Tile || Cargo(c) is not Corpse body)
                    {
                        MarkLost(p,"Stranded");
                        return;
                    }
                    IntVec3 edge = CellRect.WholeMap(map).EdgeCells.FirstOrDefault(cell => Edge(map,cell)
                        && map.reachability.CanReachColony(cell),IntVec3.Invalid);
                    if (!TryDrop(p,body,map,edge) && !TryDrop(p,body,map,c.pickupCell) && !TryDrop(p,body,map,map.Center)) return;
                    c.resultSent = true;
                    Notice(p,"Unloaded");
                    Finish(p);
                    break;
                case CleanupAction.RetryDelivery:
                case CleanupAction.HandOverUncredited:
                    HandOver(p);
                    break;
            }
        }

        /// <summary>The group's lord is gone but no departure was reported (the RemoveLord hook stayed silent): takes the
        /// departure here, since this check cancels the trip before the hourly sweep can reach it.</summary>
        private static void DepartUnheard(WorldParty p)
        {
            CourierLoad c = p.courier;
            if (c.Kin)
            {
                c.lordEnded = c.roster.Count > 0 && c.exited.Count == c.roster.Count && Cargo(c) != null;
                return;
            }
            List<IncidentContext> contexts = LivingWorldComponent.Instance?.contexts;
            IncidentContext ctx = contexts?.Find(x => x.id == p.contextId);
            if (ctx?.lordRef != null && TakeDeparture(ctx.lordRef,ctx)) contexts.Remove(ctx);
        }

        private static void CheckLocal(WorldParty p)
        {
            CourierLoad c = p.courier;
            if (!TermsValid(p,out Corpse body)) { Cancel(p); return; }
            if (c.stage == TripStage.Approaching) return;
            if (!c.lordEnded && LocalLord(c) == null) DepartUnheard(p);
            if (c.lordEnded)
            {
                if (c.stage == TripStage.Gathering) Depart(p);
                else Cancel(p);
                return;
            }
            Lord lord = LocalLord(c);
            if (!GroupHolds(p,lord,body)) { Stop(p,CleanupAction.ReleaseLocal,"GroupChanged"); return; }
            if (c.stage == TripStage.Gathering && Cargo(c) != body) { Cancel(p); return; }
            foreach (Pawn member in lord.ownedPawns)
            {
                int id = member.thingIDNumber;
                if ((id == c.collectorId || id == c.companionId) && !Matches(member,c,member.CurJob) && !Reissue(p,member)) { Cancel(p); return; }
            }
        }

        internal static void Tick(LivingWorldComponent comp)
        {
            if (reconcile)
            {
                reconcile = false;
                Orphans(false);
            }
            else if (bound.Count == 0 || Now % 250 != 0) return;
            if (reissues.Count != 0)
                foreach (WorldParty stale in reissues.Keys.ToArray())
                    if (!bound.Contains(stale)) reissues.Remove(stale);
            if (exits.Count != 0)
            {
                foreach (var e in exits.Values) Cancel(e.party);
                exits.Clear();
            }
            for (int i = bound.Count - 1; i >= 0; --i)
            {
                if (i >= bound.Count) continue;
                WorldParty p = bound[i];
                CourierLoad c = p.courier;
                if (!Live(p) || p.kind?.UsableWorker != true || !KindMatches(p) || !working.Add(p)) continue;
                try
                {
                    if (c.Local) CheckLocal(p);
                    else if (c.OnRoad) CheckCredit(p);
                    if (c.stage == TripStage.Stopping) Resolve(p);
                }
                catch (Exception ex) { Warn(ex); if (c.Local) Cancel(p); }
                finally { working.Remove(p); }
                if (c.cleanup == CleanupAction.Retire && Live(p)) p.Disband();
            }
        }

        internal static bool Removing(WorldParty p)
        {
            CourierLoad c = p.courier;
            if (working.Contains(p) || exits.Values.Any(e => e.party == p)) return false;
            if (c.Local) Cancel(p);
            else if (c.OnRoad || c.Departed && c.cleanup != CleanupAction.DisposeLost) MarkLost(p,"Missing");
            if (c.stage == TripStage.Stopping) Resolve(p);
            return c.contents.Count == 0 && (c.stage == TripStage.Homeward || c.cleanup == CleanupAction.Retire);
        }

        // Deinit can run with or without a registered parent. Never release into a map
        // whose lists vanilla is about to clear. Map IDs are unique for this world.
        private static readonly HashSet<int> closing = new();
        internal static void MapRemoving(Map map)
        {
            if (bound.Count == 0) return;
            closing.Add(map.uniqueID);
            foreach (WorldParty p in bound.ToArray())
            {
                CourierLoad c = p.courier;
                if (c.mapId != map.uniqueID) continue;
                if (c.stage == TripStage.BringingBack || c.cleanup == CleanupAction.Unload)
                {
                    Lost(p,"Stranded");
                    continue;
                }
                if (!c.Local && c.cleanup != CleanupAction.ReleaseLocal) continue;
                Stop(p,CleanupAction.ReleaseLocal,"MapClosed");
                Corpse body = Retained(p,map);
                if (body == null && WarDead.BodyOf(Record(p)) is Corpse loose && Exact(c,loose) &&
                    loose.Map == map && loose.Position == c.pickupCell)
                {
                    body = loose;
                    try { body.DeSpawn(); }
                    catch (Exception ex) { Warn(ex); }
                    finally { Recover(p,body); }
                }
                if (body != null && Cargo(c) != body) Transfer(p,body,c.contents);
                if (body == null || Cargo(c) == body) EndJobs(p,map);
            }
        }

        // Check before any envoy turns back, then again at handover in case a receiver changed.
        internal static bool CanPrepareForRemoval(out Map fallback)
        {
            fallback = null;
            if (working.Count > 0 || exits.Count > 0 || booking) return false;
            try
            {
                fallback = Find.Maps.FirstOrDefault(m => !closing.Contains(m.uniqueID) && m.IsPlayerHome && m.Parent?.Spawned == true && m.Parent.Map == m);
                return fallback != null || !bound.Any(p => p.courier.cleanup != CleanupAction.DisposeLost && Retained(p) != null);
            }
            catch (Exception e) { Warn(e); return false; }
        }

        internal static bool PrepareForRemoval(LivingWorldComponent comp)
        {
            Decline();
            if (!CanPrepareForRemoval(out Map fallback)) return false;
            try
            {
                foreach (WorldParty p in bound.ToArray())
                {
                    CourierLoad c = p.courier;
                    if (c.cleanup == CleanupAction.DisposeLost) Resolve(p);
                    else if (Retained(p) is Corpse b)
                    {
                        Map map = Colony(c) ?? fallback;
                        if (map == null) return false;
                        if (c.Local) Cancel(p);
                        if (Cargo(c) != b) Transfer(p,b,c.contents);
                        if (Cargo(c) != b) return false;
                        EndJobs(p);
                        if (!TryDrop(p,b,map,map == fallback ? map.Center : c.pickupCell)) return false;
                    }
                    if (c.contents.Count != 0) return false;
                    Stop(p,CleanupAction.Retire,null);
                    EndJobs(p);
                    p.Disband();
                    if (p.Spawned || bound.Contains(p)) return false;
                }
                Orphans(true);
                return bound.Count == 0;
            }
            catch (Exception e) { Warn(e); return false; }
        }
    }
}
