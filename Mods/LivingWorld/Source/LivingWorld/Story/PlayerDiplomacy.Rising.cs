using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public static partial class PlayerDiplomacy
    {
        /// <summary>The founders take the silver when it can still raise the town against the occupier it was sent against; else it goes home.</summary>
        private static void AnswerRising(LivingWorldComponent comp, WorldParty p, Faction founders, FactionState fs)
        {
            int silver = Mathf.RoundToInt(p.silver);
            CompSettlementLife town = (LivingWorldComponent.WorldObjectById(p.recordId) as Settlement)?.GetComponent<CompSettlementLife>();
            Rising.Offer offer = Rising.OfferFor(comp, founders, town, travelTicks: 0);
            if (fs == null || offer == null || offer.Refusal != null || offer.Occupier.loadID != p.secondFactionId)
            {
                string target = town?.Settlement.Label;
                Letter(p, "LW_Rising_MootLabel", target == null ? "LW_Rising_MootGone" : "LW_Rising_MootText", founders, LetterDefOf.NeutralEvent, silver, town: target);
                return;
            }
            p.silver = 0f;
            fs.treasury += silver;
            town.risingUntil = SimClock.Now + Tuning.T.risingDays * GenDate.TicksPerDay;
            string name = town.Settlement.Label;
            Find.LetterStack.ReceiveLetter("LW_Rising_PaidLabel".Translate(name),
                "LW_Rising_PaidText".Translate((p.Destination?.Label ?? "?").Named("HOST"), founders.NameColored.Named("FOUNDERS"), silver.Named("SILVER"), name.Named("TOWN"),
                    offer.Occupier.NameColored.Named("OCCUPIER"), Rebellion.RiseUnrest.ToStringPercent().Named("LINE"), town.unrest.ToStringPercent().Named("NOW"),
                    CountLabel.Days(offer.Days).Named("DAYS"), CountLabel.Days(Tuning.T.risingDays).Named("LIMIT")),
                LetterDefOf.PositiveEvent, new LookTargets(town.Settlement), founders);
        }
    }
}
