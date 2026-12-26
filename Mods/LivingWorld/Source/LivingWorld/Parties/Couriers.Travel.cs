using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public sealed class PartyWorker_KinCollection : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p) => Mourners.Is(p) ? Mourners.ArrivedAtDestination(p) : p.courier == null || Couriers.Arrive(p);
        public override void DestinationLost(WorldParty p)
        {
            if (Mourners.Is(p)) Mourners.DestinationLost(p);
            else if (p.courier == null) p.TurnBack();
            else Couriers.DestinationLost(p);
        }
    }

    internal static partial class Couriers
    {
        private static bool Carrier(WorldParty p) => p.Faction?.loadID == p.courier.carrierFactionId &&
            Valid(p.Faction) && Comp.FactionById(p.courier.carrierFactionId) == p.Faction;
        private static bool HomeStanding(WorldParty p) => Carrier(p) && p.OwnedOrigin is { } town && town.ID == p.originId;
        private static bool KindMatches(WorldParty p) => p.courier.mode switch
        {
            ReturnMode.Kin => p.kind == LWPartyDefOf.LW_KinCollection,
            ReturnMode.Courier => p.kind == LWPartyDefOf.LW_Merchants,
            _ => false
        };

        // This runs outside both Pawn.ExitMap and RemoveLord. A reloaded attempted debit is never repeated.
        private static void Depart(WorldParty p)
        {
            CourierLoad c = p.courier;
            if (!c.lordEnded || c.exited.Count != c.roster.Count || c.roster.Count == 0 || !TermsValid(p,out Corpse body)
                || !HomeStanding(p) || p.Tile != c.homeTile || Cargo(c) != body || !Room(p,null,body) || !KindMatches(p))
            {
                Cancel(p);
                return;
            }
            foreach (int id in c.roster)
                if (!c.exited.Contains(id)) { Cancel(p); return; }
            var town = (Settlement)LivingWorldComponent.WorldObjectById(c.townId);
            if (!c.Kin)
            {
                Map map = Colony(c);
                int available = Demands.ColonySilver(map);
                if (available < c.fee)
                {
                    c.silverAtRefusal = available;
                    Stop(p,CleanupAction.ReleaseLocal,"NoSilver");
                    return;
                }
                if (c.fee <= 0 || p.TraderKind?.defName != c.kindName || p.TraderKind.tradeCurrency != TradeCurrency.Silver ||
                    p.Faction.def.caravanTraderKinds?.Contains(p.TraderKind) != true ||
                    Comp.ExistingStateFor(p.Faction) is not FactionState state ||
                    c.traderId != c.collectorId || !c.exited.Contains(c.traderId))
                {
                    Cancel(p);
                    return;
                }
                c.debitAttempted = true;
                int count;
                try { count = Demands.TakeColonySilverCounted(map,c.fee); }
                catch (Exception ex) { Warn(ex); count = -1; }
                if (count != c.fee)
                {
                    Stop(p,CleanupAction.ReleaseLocal,"Incomplete");
                    return;
                }
                c.paid = true;
                if (HomeStanding(p) && Comp.ExistingStateFor(p.Faction) == state) state.treasury += c.fee;
                if (!Live(p) || c.stage != TripStage.Gathering || Cargo(c) != body || !Ready || map != Colony(c) ||
                    !HomeStanding(p) || !Room(p,null,body) || !WarDead.AcceptsAt(Record(p),town) || !Relations(town.Faction,p.Faction,false))
                {
                    Stop(p,CleanupAction.ReleaseLocal,"Interrupted");
                    return;
                }
            }
            c.departing.Clear();
            c.requesterHostileAtDeparture = !Peace(town.Faction,Faction.OfPlayer);
            c.stage = TripStage.Delivering;
            Track(p);
            p.Retarget(town);
            Notice(p,"Departed");
        }

        private static void Close(CourierLoad c, string reason)
        {
            if (c.creditClosed) return;
            c.creditClosed = true;
            if (c.cleanup != CleanupAction.ReleaseLocal) c.reasonKey = reason;
        }

        private static void CheckCredit(WorldParty p)
        {
            CourierLoad c = p.courier;
            if (c.creditClosed) return;
            if (Now > c.deadlineTick) Close(c,"Late");
            else if (!WarDead.Active || Record(p) is not { asked: true }) Close(c,"Closed");
            else if (!Peace(p.Faction,Faction.OfPlayer) || !c.requesterHostileAtDeparture &&
                !Peace(Comp.FactionById(c.requesterId),Faction.OfPlayer)) Close(c,"Relations");
        }

        internal static bool Ended(WarDeadRecord r, WarDeadEnd reason)
        {
            if (For(r.id) is not WorldParty p || p.courier.corpseId != r.corpseId) return false;
            CourierLoad c = p.courier;
            Close(c,reason == WarDeadEnd.Lapsed ? "Late" : "Closed");
            if (c.Local) Cancel(p);
            return c.Departed;
        }

        private static bool Accepts(WorldParty p, Settlement town)
        {
            CourierLoad c = p.courier;
            if (town is not { Spawned: true } || town.Tile.Layer != p.Tile.Layer || town.Faction?.loadID != c.requesterId ||
                !Valid(town.Faction) || Comp.FactionById(c.requesterId) != town.Faction || !c.Kin && !Peace(town.Faction,p.Faction)) return false;
            if (Record(p) is WarDeadRecord r) return WarDead.AcceptsAt(r,town);
            if (Sickness.Shut(town.GetComponent<CompSettlementLife>())) return false;
            return town.ID == c.originalHomeId || LivingWorldComponent.WorldObjectById(c.originalHomeId) is not Settlement { Spawned: true } home ||
                home.Faction != town.Faction;
        }

        internal static bool Eligible(WorldParty p, out WarDeadRecord r, out Corpse body, out Settlement town)
        {
            r = null;
            body = null;
            town = null;
            if (!Live(p) || !KindMatches(p) || !Carrier(p) || p.phase != PartyPhase.Outbound || p.courier.stage != TripStage.Delivering ||
                p.courier.creditClosed || !WarDead.Active || For(p.recordId) != p || !p.courier.Kin && !p.courier.paid) return false;
            r = Record(p);
            body = Cargo(p.courier);
            town = p.Destination as Settlement;
            return r?.asked == true && r.deadlineTick == p.courier.deadlineTick && body != null && WarDead.BodyOf(r) == body &&
                WarDead.Validate(r) == null && Accepts(p,town) && town.Tile == p.Tile && p.destinationTile == p.Tile;
        }

        internal static bool BeforeMove(WorldParty p)
        {
            CourierLoad c = p.courier;
            if (!Live(p) || !KindMatches(p) || working.Contains(p) || c.stage is TripStage.Collecting or TripStage.Gathering or TripStage.Stopping) return false;
            if (c.stage == TripStage.Homeward) return p.phase == PartyPhase.Returning;
            if (p.phase != PartyPhase.Outbound) return false;
            if (c.stage == TripStage.Approaching)
            {
                if (TermsValid(p,out _) && p.Destination == Colony(c).Parent) return true;
                Cancel(p);
                return false;
            }
            if (!c.OnRoad) return false;
            if (Cargo(c) == null || !Carrier(p)) { Lost(p,"Missing"); return false; }
            CheckCredit(p);
            if (c.stage == TripStage.BringingBack)
            {
                if (Colony(c) is Map home && p.Destination == home.Parent) return true;
                Lost(p,"Stranded");
                return false;
            }
            ForgetChangedTowns(c);
            if (Accepts(p,p.Destination as Settlement) && !c.failedTownIds.Contains(p.destinationId)) return true;
            Divert(p);
            return false;
        }

        // Failed routes apply only while the same owner holds the town. In particular, a conquest is not
        // a path failure. After recapture the standing home is again the only accepting destination.
        private static void ForgetChangedTowns(CourierLoad c)
        {
            for (int i = c.failedTownIds.Count - 1; i >= 0; i--)
                if (LivingWorldComponent.WorldObjectById(c.failedTownIds[i]) is not Settlement s || s.Faction?.loadID != c.requesterId)
                    c.failedTownIds.RemoveAt(i);
        }

        private static void Divert(WorldParty p)
        {
            CourierLoad c = p.courier;
            ForgetChangedTowns(c);
            Faction requester = Comp.FactionById(c.requesterId);
            if (!Valid(requester) && Record(p) is WarDeadRecord r) WarDead.End(r,WarDeadEnd.TownGone);
            foreach (Settlement town in Find.WorldObjects.Settlements.Where(s => s.Faction == requester && Accepts(p,s) && !c.failedTownIds.Contains(s.ID))
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(p.Tile,s.Tile)).ThenBy(s => s.ID))
            {
                if (p.Tile != town.Tile && !WorldParty.TryQuoteLeg(p.Tile,town.Tile,p.kind.ticksPerTile,out _,out _,out bool deferred))
                {
                    if (deferred) return;
                    c.failedTownIds.Add(town.ID);
                    continue;
                }
                p.Retarget(town);
                Notice(p,"Diverted");
                return;
            }
            BringBack(p);
        }

        internal static void DestinationLost(WorldParty p)
        {
            if (!Live(p)) return;
            CourierLoad c = p.courier;
            if (c.stage == TripStage.Approaching) Cancel(p);
            else if (c.stage == TripStage.BringingBack) Lost(p,"Stranded");
            else if (c.stage == TripStage.Delivering)
            {
                if (Accepts(p,p.Destination as Settlement) && !c.failedTownIds.Contains(p.destinationId)) c.failedTownIds.Add(p.destinationId);
                p.Retarget(null);
                Divert(p);
            }
        }

        internal static void BringBack(WorldParty p)
        {
            p.courier.returningBody = true;
            if (Colony(p.courier) is not Map map) { Lost(p,"Stranded"); return; }
            p.courier.stage = TripStage.BringingBack;
            p.Retarget(map.Parent);
            Notice(p,"TurnedBack");
        }

        internal static bool Arrive(WorldParty p)
        {
            if (!BeforeMove(p) || p.Tile != p.GoalTile || !working.Add(p)) return false;
            try
            {
                CourierLoad c = p.courier;
                if (c.stage == TripStage.Approaching) return ArriveKin(p);
                if (c.stage == TripStage.BringingBack) Stop(p,CleanupAction.Unload,null);
                else if (c.stage == TripStage.Delivering) Stop(p,c.creditClosed ? CleanupAction.HandOverUncredited : CleanupAction.RetryDelivery,null);
                Resolve(p);
                return c.cleanup == CleanupAction.Retire;
            }
            finally { working.Remove(p); }
        }

        private static void HandOver(WorldParty p)
        {
            CourierLoad c = p.courier;
            c.stage = TripStage.Delivering;
            c.cleanup = CleanupAction.None;
            if (!Carrier(p) || Cargo(c) is not Corpse body) { MarkLost(p,"Missing"); return; }
            CheckCredit(p);
            if (p.Destination is not Settlement town || !Accepts(p,town) || town.Tile != p.Tile) { Divert(p); return; }
            if (!c.creditClosed)
            {
                if (WarDead.Deliver(p)) { Finish(p); return; }
                Stop(p,CleanupAction.RetryDelivery,null);
                return;
            }
            Stop(p,CleanupAction.HandOverUncredited,null);
            if (!WarDead.Consume(body,body.InnerPawn)) return;
            if (Record(p) is WarDeadRecord r) WarDead.End(r,WarDeadEnd.Off);
            Outcome(p,false);
            Finish(p);
        }

        private static void Finish(WorldParty p)
        {
            CourierLoad c = p.courier;
            if (c.contents.Count != 0) return;
            bool home = c.Kin ? c.collectorId < 0 && p.Tile != p.Origin?.Tile : c.lordEnded;
            if (home && HomeStanding(p) && !LivingWorldMod.PreparingForRemoval && p.Spawned)
            {
                c.stage = TripStage.Homeward;
                c.cleanup = CleanupAction.None;
                Track(p);
                p.TurnBack();
            }
            else Stop(p,CleanupAction.Retire,null);
        }

        internal static bool CanPayHome(WorldParty p)
        {
            CourierLoad c = p.courier;
            if (!Live(p) || c.stage != TripStage.Homeward || c.profitSettled || c.contents.Count != 0 || !HomeStanding(p)
                || p.phase != PartyPhase.Returning || p.Origin.Tile != p.Tile) return false;
            c.profitSettled = true;
            return true;
        }
    }
}
