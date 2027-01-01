using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>War band: raids the colony on arrival (bridge); strength returns to the garrison when it comes home.</summary>
    public class PartyWorker_WarBand : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p)
        {
            if (!Camps.IsCamp(p) && !Camps.IsClearing(p) && RetireDefeated(p)) return true;
            if (p.deferredParms != null)
            {
                float levy = p.strengthPaid;
                Faction f = p.Faction;
                // Tribute was paid while they marched: they keep the bargain and go home.
                bool truce = f != null && LivingWorldComponent.Instance.TributeTruce(f);
                DeferredOutcome outcome = DeferredOutcome.NotApplicable;
                if (f != null && !truce && f.HostileTo(Faction.OfPlayer) && Bridge.ExecuteDeferred(p, ContextKind.Raid, out outcome)) return true;
                if (truce || f == null || !f.HostileTo(Faction.OfPlayer)) Bridge.StatWarBandsTurnedBack++; // a world reason (no way in, no pawns are counted apart)
                if (Testing.AutoTest.Active) LWLog.Message($"[bridge] {p.Label} turned back at the colony: hostile={f?.HostileTo(Faction.OfPlayer)} truce={truce} outcome={outcome}");
                // Nobody came out of the group makers (all rolls): the band says it held back, instead of the generic turn-back.
                Bridge.SendTurnBackMessage(p, outcome == DeferredOutcome.NoPawns ? "LW_WarBandHeldBack" : "LW_WarBandTurnedBack");
                CallOff(p, levy: levy);
                return false;
            }
            // A bandit camp sets up on its tile, a band sent against one fights it there (Parties/Camps.cs): before the call-off of a non-town destination.
            if (Camps.IsCamp(p)) return Camps.Begin(p);
            if (Camps.IsClearing(p)) return Camps.ResolveNpc(p);
            // A camped band storms only from Sieges.Step; anything else that arrives it (the dev gizmo) does nothing.
            if (p.Besieging) return false;
            // Against another faction's settlement.
            if (p.Destination is not Settlement ts || !ts.Spawned || p.Faction == null)
            {
                CallOff(p, "LW_Hire_Why_TargetGone");
                return false;
            }
            // A band the colony hired: the contract decides whether it still fights, and it never reinforces a town.
            HireContract hire = HiredBands.ContractOf(p);
            if (hire != null && !HiredBands.OnArrival(p, hire, out string why, out bool refund))
            {
                HiredBands.CallOff(hire, why, refund);
                CallOff(p);
                return false;
            }
            bool hired = hire != null && hire.phase == HirePhase.Marching;
            CompSettlementLife life = ts.GetComponent<CompSettlementLife>();
            if (!hired && Sickness.Shut(life))
            {
                CallOff(p);
                return false;
            }
            if (!hired && ts.Faction == p.Faction)
            {
                // Taken by friends meanwhile: reinforce it.
                PlagueTravel.Reach(p, life);
                if (life != null) life.garrison += p.strength;
                return true;
            }
            if (!Military.CanAttack(p.Faction, life))
            {
                CallOff(p);
                return false;
            }
            if ((!hired || TownThreats.HoldsBattle(ts)) && Sieges.TryBegin(p, ts, life)) return false; // camps before the walls first; while a threat fights there a hired band waits too
            PlagueTravel.Reach(p, life);
            BattleResult r;
            try { r = Battle.Resolve(p.Faction, p.OwnedOrigin, life, p.strength, p.ID); }
            catch
            {
                p.TurnBack(); // the battle was fought: what failed after it must not let them fight it again
                throw;
            }
            p.strength = r.attackerSurvivors;
            p.strengthPaid = Mathf.Clamp(p.strengthPaid, 0f, p.strength);
            p.silver += r.loot;
            for (int i = 0; i < r.plunder.Length && i < p.cargo.Length; i++) p.cargo[i] += r.plunder[i];
            if (hired) HiredBands.Complete(hire, ts, r);
            if (p.strength < 5f) return true;
            p.TurnBack();
            return false;
        }

        internal static bool RetireDefeated(WorldParty p)
        {
            if (p.Faction is { defeated: false } f && FactionState.IsSimulated(f)
                && Find.FactionManager.AllFactionsListForReading.Contains(f)) return false;
            if (HiredBands.ContractOf(p) is HireContract hire)
                HiredBands.CallOffOrVoid(p, hire, "LW_Hire_Why_HirerHostile");
            return true;
        }

        /// <summary>Goes home without fighting: the strength it took comes back with it. A hired band's contract is called off (half the fee back).</summary>
        private static void CallOff(WorldParty p, string whyKey = null, float? levy = null)
        {
            if (whyKey != null && HiredBands.ContractOf(p) is HireContract hire) HiredBands.CallOffOrVoid(p, hire, whyKey);
            if (p.deferredParms != null) levy ??= p.strengthPaid;
            Revenge.SettleReturn(Revenge.TakeReturn(p.deferredParms), null);
            p.deferredParms = null;
            if (levy.HasValue || p.strengthPaid > 0f) p.strength = levy ?? p.strengthPaid;
            p.TurnBack();
        }

        public override void DestinationLost(WorldParty p) => CallOff(p, p.Destination is not { Spawned: true } ? "LW_Hire_Why_TargetGone" : "LW_Hire_Why_NoRoute");

        public override void ArrivedHome(WorldParty p)
        {
            Settlement home = p.OwnedOrigin;
            if (home == null) return;
            ArrivedHomeInstant(home, p.contextId >= 0 ? p.strengthPaid : p.strength, p.silver);
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            if (life != null && life.initialized)
                for (int i = 0; i < p.cargo.Length && i < life.stock.Length; i++) life.stock[i] += p.cargo[i];
        }

        public override void ArrivedHomeInstant(Settlement home, float strength, float silver)
        {
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            if (life == null || !life.initialized) return;
            if (Sickness.WaitOutside(life, strength, silver)) return;
            life.garrison += strength;
            FactionState fs = LivingWorldComponent.Instance.StateFor(home.Faction);
            if (fs != null) fs.treasury += silver;
        }

        public override string InspectExtra(WorldParty p)
        {
            string hired = HiredBands.InspectLine(p);
            return p.phase == PartyPhase.Outbound && p.deferredParms?.target is Map ? "LW_Party_RaidTarget".Translate().Resolve() : hired;
        }
    }

    /// <summary>Merchants: trade at the colony on arrival (bridge), or sell their cargo in another settlement.</summary>
    public class PartyWorker_Merchants : PartyWorker
    {
        /// <summary>Test-only fault: the next unload throws after taking the load but before delivering (the safeticks case: a load that throws is never paid twice).</summary>
        internal static bool TestUnloadThrows;

        public override bool ArrivedAtDestination(WorldParty p)
        {
            if (p.courier != null) return Couriers.Arrive(p);
            if (p.deferredParms != null)
            {
                Faction f = p.Faction;
                IncidentParms requested = p.deferredParms;
                bool friendly = f is { defeated: false } && !f.HostileTo(Faction.OfPlayer) && !Sides.ShutTo(f);
                // Enemies of theirs on the colony's map: they wait outside (stay on the tile, parms kept) or go home (Incidents/ArrivalHolds.cs).
                var worker = friendly ? IncidentWorkers.ReadDeferred(p.deferredDef) : null;
                ArrivalGate gate = friendly ? ArrivalHolds.Gate(p, worker) : ArrivalGate.Enter;
                if (gate == ArrivalGate.Wait) return false;
                if (!friendly) ArrivalHolds.NoteHostile(p);
                ArrivalHolds.Release(p);
                if (friendly && gate == ArrivalGate.Enter && Bridge.ExecuteDeferred(p, ContextKind.Trade, worker, out _, out _)) return true;
                // A requested caravan that did not come hands its request back (consumed first, so once).
                RequestedTraders.HandBack(p, requested);
                ArrivalHolds.TurnBackMessage(p, gate, "LW_MerchantsTurnedBack", requested);
                p.deferredParms = null;
                p.TurnBack();
                return false;
            }
            if (p.Destination is Settlement ts && ts.Spawned && p.Faction != null && !p.Faction.HostileTo(ts.Faction))
            {
                CompSettlementLife buyer = ts.GetComponent<CompSettlementLife>();
                if (buyer != null && buyer.Active && !Sickness.Shut(buyer))
                {
                    PlagueTravel.Reach(p, buyer);
                    LivingWorldComponent comp = LivingWorldComponent.Instance;
                    Settlement seller = p.OwnedOrigin;
                    // Consumed first: a failure after this must not sell the same load again on the next tick.
                    float[] unload = p.cargo;
                    p.cargo = new float[unload.Length];
                    if (TestUnloadThrows)
                    {
                        TestUnloadThrows = false;
                        throw new System.InvalidOperationException("unload fixture fault");
                    }
                    // The arrival is recorded once per unload, mirroring the NoteDelivery guards at delivery time. An instant send, an aborted load or the trip home never reaches here, and a robbery on the way home cannot take the row back. The endpoints are the very towns this unload names, not merely ids that resolve.
                    long histPair = 0;
                    bool counted = false;
                    for (int i = 0; i < unload.Length; i++)
                    {
                        if (unload[i] <= 0f) continue;
                        float amount = unload[i];
                        Trade.Deliver(comp, seller, buyer, i, amount, out float profit);
                        if (!counted && amount > 0f && float.IsFinite(amount) && comp != null
                            && LivingWorldMod.Settings.simulateEconomy
                            && Current.ProgramState == ProgramState.Playing
                            && seller != null && seller.GetComponent<CompSettlementLife>() is CompSettlementLife sellerLife && sellerLife.Active
                            && ts != seller
                            && ReferenceEquals(LivingWorldComponent.WorldObjectById(seller.ID), seller)
                            && ReferenceEquals(LivingWorldComponent.WorldObjectById(ts.ID), ts))
                        {
                            histPair = Roads.PairKey(seller.ID, ts.ID);
                            counted = true;
                        }
                        p.silver += profit;
                        p.population += amount; // remembered as trade volume for the way home
                    }
                    if (counted) RoadHistory.Note(Roads.State, histPair, SimClock.TicksAbs, 0d, 1);
                }
            }
            p.TurnBack();
            return false;
        }

        /// <summary>The way to the colony is gone: a requested caravan hands its request back, then the merchants turn back.</summary>
        public override void DestinationLost(WorldParty p)
        {
            if (p.courier != null) { Couriers.DestinationLost(p); return; }
            ArrivalHolds.Release(p);
            IncidentParms requested = p.deferredParms;
            RequestedTraders.HandBack(p, requested);
            p.deferredParms = null;
            p.TurnBack();
        }

        public override void ArrivedHome(WorldParty p)
        {
            if (p.courier != null && !Couriers.CanPayHome(p)) return;
            Settlement home = p.OwnedOrigin;
            if (home == null) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Trade.Earn(comp, home, p.silver, p.population + 50f);
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            if (life != null && life.initialized)
                for (int i = 0; i < p.cargo.Length && i < life.stock.Length; i++) life.stock[i] += p.cargo[i];
        }

        public override void ArrivedHomeInstant(Settlement home, float strength, float silver)
        {
            float volume = silver * 0.5f + 50f;
            if (!Sickness.WaitOutside(home.GetComponent<CompSettlementLife>(), 0f, silver, volume))
                Trade.Earn(LivingWorldComponent.Instance, home, silver, volume);
        }

        public override string InspectExtra(WorldParty p)
        {
            CommodityDef main = null;
            float most = 0f;
            foreach (CommodityDef c in Commodities.All)
                if (c.index < p.cargo.Length && p.cargo[c.index] > most)
                {
                    most = p.cargo[c.index];
                    main = c;
                }
            return main == null ? null : "LW_Party_Carrying".Translate(main.label).Resolve();
        }
    }

    /// <summary>Visitors: visit the colony on arrival (vanilla or Hospitality incident), then go home.</summary>
    public class PartyWorker_Visitors : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p)
        {
            if (p == null || Bridge.IsDispatchingParty(p) || Bridge.IsExecutingVisit(p)) return false;
            // Travellers between two towns: before the invitation and Hospitality code below (they never carry an incident or a decision).
            if (NpcVisits.Is(p)) return NpcVisits.Arrived(p);
            Invitation inv = Invitations.Current;
            bool bound = inv is { state: InviteState.Dispatched } && inv.partyId == p.ID;
            if (bound && (!UnityData.IsInMainThread || !Invitations.EnsureReady())) return false;
            if (bound && inv != Invitations.Current) bound = false;
            if (HospitalityCompat.ResolveClosedDecision(p) || HospitalityCompat.AwaitingDecision(p)) return false;
            if (bound)
            {
                InviteEnd? end = Invitations.ValidateLegAtDoor(inv, p);
                if (end.HasValue) Invitations.End(inv, end.Value);
            }
            if (p.deferredParms != null)
            {
                Faction f = p.Faction;
                IncidentParms parms = p.deferredParms;
                bool friendly = f is { defeated: false } && !f.HostileTo(Faction.OfPlayer);
                var worker = friendly ? IncidentWorkers.ReadDeferred(p.deferredDef) : null;
                ArrivalGate gate = friendly ? ArrivalHolds.Gate(p, worker) : ArrivalGate.Enter;
                if (gate == ArrivalGate.Wait) return false;
                if (!friendly) ArrivalHolds.NoteHostile(p);
                ArrivalHolds.Release(p);
                if (friendly && gate == ArrivalGate.Enter)
                {
                    bool finished = Bridge.ExecuteDeferred(p, ContextKind.Visit, worker, out _, out bool visitOwned);
                    // An invited group's dialog or turnback can keep the party alive. Its owner handles completion.
                    if (finished || visitOwned) return finished;
                }
                if (bound) Invitations.End(inv, InviteEnd.DidNotCome);
                HospitalityCompat.Notify_VisitCalledOff(parms);
                ArrivalHolds.TurnBackMessage(p, gate, null);
                p.deferredParms = null;
                p.TurnBack();
                return false;
            }
            if (p.NpcVisitStop) return NpcVisits.Arrived(p);
            return true;
        }

        /// <summary>The food they bought from the colony goes into the town's stores.</summary>
        public override void ArrivedHome(WorldParty p)
        {
            if (p.OwnedOrigin?.GetComponent<CompSettlementLife>() is not { initialized: true } life) return;
            for (int i = 0; i < p.cargo.Length && i < life.stock.Length; i++) life.stock[i] += p.cargo[i];
        }

        internal static bool CompleteVisit(VisitExecution visit, GuestArrivalOutcome result)
        {
            if (visit == null || visit.finishTaken || !visit.LiveOwner()
                || result is GuestArrivalOutcome.Stale or GuestArrivalOutcome.Waiting) return false;
            visit.finishTaken = true;
            if (visit.party.deferredParms != null && visit.party.deferredParms != visit.parms) return false;
            visit.party.deferredParms = null;
            if (result == GuestArrivalOutcome.LiveGroup || (result == GuestArrivalOutcome.NativeHandledNoGroup && !visit.explicitRefusal))
                return true;
            if (result == GuestArrivalOutcome.NeedsTurnback && !visit.nativeScheduling
                && visit.party.Faction is { defeated: false } faction && !faction.HostileTo(Faction.OfPlayer))
                HospitalityCompat.Notify_VisitCalledOff(visit.parms);
            if (visit.LiveOwner()) visit.party.TurnBack();
            return false;
        }

        public override string InspectExtra(WorldParty p) => NpcVisits.InspectLine(p);

        public override void DestinationLost(WorldParty p)
        {
            if (NpcVisits.Is(p))
            {
                NpcVisits.Lost(p);
                return;
            }
            if (Bridge.IsStagedInvitation(p) || Bridge.IsExecutingVisit(p)) return;
            Invitation inv = Invitations.Current;
            if (inv is { state: InviteState.Dispatched } && inv.partyId == p.ID)
                Invitations.End(inv, Invitations.ValidateLegAtDoor(inv, p) ?? InviteEnd.DidNotCome);
            ArrivalHolds.Release(p);
            if (!HospitalityCompat.RetireLostDecision(p)) HospitalityCompat.Notify_VisitCalledOff(p.deferredParms);
            p.deferredParms = null;
            p.TurnBack();
        }
    }
}
