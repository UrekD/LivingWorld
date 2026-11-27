using System.Collections.Generic;
using Verse;

namespace LivingWorld
{
    public partial class Dialog_Diplomacy
    {
        private void AddPeaceOptions(List<Option> list, Map home, FactionState state, int? cap, int silver)
        {
            peaceStatus = cap switch
            {
                null => "LW_Dipl_PeaceUnavailable".Translate(),
                < 0 => "LW_Dipl_PeaceCap".Translate(cap.Value),
                _ => "LW_Dipl_PeaceEstimate".Translate(),
            };
            if (cap >= 0)
            {
                int gift = PlayerDiplomacy.SuggestedGift(home);
                list.Add(new Option
                {
                    label = "LW_Dipl_PeaceGift".Translate(gift), desc = "LW_Dipl_PeaceGiftDesc".Translate(),
                    chance = PlayerDiplomacy.PeaceChance(state, home, gift, gift),
                    disabled = silver < gift ? "LW_Dipl_NotEnoughSilver".Translate().Resolve() : null,
                    send = () => PlayerDiplomacy.Send(faction, EnvoyMission.PlayerPeace, gift),
                });
                list.Add(new Option
                {
                    label = "LW_Dipl_PeaceNoGift".Translate(), desc = "LW_Dipl_PeaceNoGiftDesc".Translate(),
                    chance = PlayerDiplomacy.PeaceChance(state, home, 0, gift),
                    send = () => PlayerDiplomacy.Send(faction, EnvoyMission.PlayerPeace),
                });
            }
        }
    }
}
