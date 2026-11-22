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
            if (p.deferredParms != null)
            {
                Faction f = p.Faction;
                // Tribute was paid while they marched: they keep the bargain and go home.
                bool truce = f != null && LivingWorldComponent.Instance.TributeTruce(f);
                DeferredOutcome outcome = DeferredOutcome.NotApplicable;
                if (f != null && !truce && f.HostileTo(Faction.OfPlayer) && Bridge.ExecuteDeferred(p, ContextKind.Raid, out outcome)) return true;
                if (truce || f == null || !f.HostileTo(Faction.OfPlayer)) Bridge.StatWarBandsTurnedBack++; // a world reason (no way in, no pawns are counted apart)
                if (Testing.AutoTest.Active) LWLog.Message($"[bridge] {p.Label} turned back at the colony: hostile={f?.HostileTo(Faction.OfPlayer)} truce={truce} outcome={outcome}");
                // Nobody came out of the group makers (all rolls): the band says it held back, instead of the generic turn-back.
                Bridge.SendTurnBackMessage(p, outcome == DeferredOutcome.NoPawns ? "LW_WarBandHeldBack" : "LW_WarBandTurnedBack");
                CallOff(p);
                return false;
            }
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
            if (!hired && ts.Faction == p.Faction)
            {
                // Taken by friends meanwhile: reinforce it.
                if (life != null) life.garrison += p.strength;
                return true;
            }
            if (!p.Faction.HostileTo(ts.Faction) || life == null || !life.Active)
            {
                CallOff(p);
                return false;
            }
            if (!hired && Sieges.TryBegin(p, ts, life)) return false; // camps before the walls first
            BattleResult r = Battle.Resolve(p.Faction, p.Origin, life, p.strength);
            p.strength = r.attackerSurvivors;
            p.silver += r.loot;
            for (int i = 0; i < r.plunder.Length && i < p.cargo.Length; i++) p.cargo[i] += r.plunder[i];
            if (hired) HiredBands.Complete(hire, ts, r);
            if (p.strength < 5f) return true;
            p.TurnBack();
            return false;
        }

        /// <summary>Goes home without fighting: the strength it took comes back with it. A hired band's contract is called off (half the fee back).</summary>
        private static void CallOff(WorldParty p, string whyKey = null)
        {
            if (whyKey != null && HiredBands.ContractOf(p) is HireContract hire) HiredBands.CallOffOrVoid(p, hire, whyKey);
            p.deferredParms = null;
            if (p.strengthPaid > 0f) p.strength = p.strengthPaid;
            p.TurnBack();
        }

        public override void DestinationLost(WorldParty p) => CallOff(p, p.Destination is not { Spawned: true } ? "LW_Hire_Why_TargetGone" : "LW_Hire_Why_NoRoute");

        public override void ArrivedHome(WorldParty p)
        {
            Settlement home = p.Origin;
            if (home == null) return;
            ArrivedHomeInstant(home, p.strength, p.silver);
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            if (life != null && life.initialized)
                for (int i = 0; i < p.cargo.Length && i < life.stock.Length; i++) life.stock[i] += p.cargo[i];
        }

        public override void ArrivedHomeInstant(Settlement home, float strength, float silver)
        {
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            if (life == null || !life.initialized) return;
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
        public override bool ArrivedAtDestination(WorldParty p)
        {
            if (p.deferredParms != null)
            {
                Faction f = p.Faction;
                IncidentParms requested = p.deferredParms;
                if (f != null && !f.HostileTo(Faction.OfPlayer) && Bridge.ExecuteDeferred(p, ContextKind.Trade)) return true;
                // A requested caravan that did not come hands its request back (consumed first, so once).
                RequestedTraders.HandBack(p, requested);
                Messages.Message("LW_MerchantsTurnedBack".Translate(p.Label), new LookTargets(p), MessageTypeDefOf.NeutralEvent);
                p.deferredParms = null;
                p.TurnBack();
                return false;
            }
            if (p.Destination is Settlement ts && ts.Spawned && p.Faction != null && !p.Faction.HostileTo(ts.Faction))
            {
                CompSettlementLife buyer = ts.GetComponent<CompSettlementLife>();
                if (buyer != null && buyer.Active)
                {
                    LivingWorldComponent comp = LivingWorldComponent.Instance;
                    for (int i = 0; i < p.cargo.Length; i++)
                    {
                        if (p.cargo[i] <= 0f) continue;
                        Trade.Deliver(comp, p.Origin, buyer, i, p.cargo[i], out float profit);
                        p.silver += profit;
                        p.population += p.cargo[i]; // remembered as trade volume for the way home
                        p.cargo[i] = 0f;
                    }
                }
            }
            p.TurnBack();
            return false;
        }

        /// <summary>The way to the colony is gone: a requested caravan hands its request back, then the merchants turn back.</summary>
        public override void DestinationLost(WorldParty p)
        {
            IncidentParms requested = p.deferredParms;
            p.deferredParms = null;
            RequestedTraders.HandBack(p, requested);
            p.TurnBack();
        }

        public override void ArrivedHome(WorldParty p)
        {
            Settlement home = p.Origin;
            if (home == null) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Trade.Earn(comp, home, p.silver, p.population + 50f);
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            if (life != null && life.initialized)
                for (int i = 0; i < p.cargo.Length && i < life.stock.Length; i++) life.stock[i] += p.cargo[i];
        }

        public override void ArrivedHomeInstant(Settlement home, float strength, float silver) =>
            Trade.Earn(LivingWorldComponent.Instance, home, silver, silver * 0.5f + 50f);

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
            if (p.deferredParms != null)
            {
                Faction f = p.Faction;
                IncidentParms parms = p.deferredParms;
                if (f != null && !f.HostileTo(Faction.OfPlayer) && Bridge.ExecuteDeferred(p, ContextKind.Visit)) return true;
                HospitalityCompat.Notify_VisitCalledOff(parms);
                p.deferredParms = null;
                p.TurnBack();
                return false;
            }
            return true;
        }

        public override void DestinationLost(WorldParty p)
        {
            HospitalityCompat.Notify_VisitCalledOff(p.deferredParms);
            p.deferredParms = null;
            p.TurnBack();
        }
    }
}
