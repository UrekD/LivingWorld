using System.Globalization;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public static partial class AidRequests
    {
        internal static void SendLetter(AidRequest request, CompSettlementLife life, bool famine, int now)
        {
            Settlement town = life.Settlement;
            Faction faction = town.Faction;
            CommodityDef good = request.commodity;
            string separator = "LW_Notices_NumberDecimalSeparator".Translate().Resolve();
            var numbers = new NumberFormatInfo { NumberDecimalSeparator = separator.NullOrEmpty() ? "." : separator };
            OrderView view = OrderView.From(request, now);
            NamedArgument place = town.Label.Named("TOWN"), owner = faction.NameColored.Named("FACTION");
            TaggedString text = "LW_Notices_AidTown".Translate(place, owner);
            if (famine) text += " " + "LW_Notices_AidFamine".Translate();
            if (LivingWorldMod.Settings.marketPrices)
            {
                float factor = MarketTrade.PlayerFactorAt(life, good, playerBuys: false);
                text += "\n\n" + "LW_Notices_AidSellEstimate".Translate(factor.ToString("F2", numbers));
            }
            text += "\n\n" + view.Terms();

            Find.LetterStack.ReceiveLetter("LW_AidLabel".Translate(town.Label), text, LetterDefOf.NeutralEvent, town, faction);
        }
    }
}
