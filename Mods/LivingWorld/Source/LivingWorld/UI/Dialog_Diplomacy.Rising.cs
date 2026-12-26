using System.Collections.Generic;
using Verse;

namespace LivingWorld
{
    public partial class Dialog_Diplomacy
    {
        /// <summary>One row for each occupied town of theirs that could rise: with the day and the costs, or why silver is no use there.</summary>
        private void AddRisingOptions(List<Option> list, int silver)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (Rising.Offer offer in Rising.Offers(comp, faction, previewedTravel))
            {
                Rising.Offer o = offer;
                list.Add(new Option
                {
                    label = "LW_Rising_Option".Translate(o.Town.Settlement.Label.Named("TOWN"), o.Price.Named("SILVER")).Resolve(), desc = Rising.Describe(o), chance = -1f,
                    sure = "LW_Rising_Sure".Translate().Resolve(), disabled = o.Refusal ?? (silver < o.Price ? "LW_Dipl_NotEnoughSilver".Translate().Resolve() : null),
                    send = () => Rising.Send(comp, o),
                });
            }
        }
    }
}
