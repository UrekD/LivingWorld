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
            float remaining = Mathf.Max(0f, request.wanted - request.delivered);
            string amount = remaining > 0f && remaining < 0.01f
                ? "LW_Notices_AidSmallValue".Translate(0.01f.ToString("F2", numbers)).Resolve()
                : remaining.ToString("0.##", numbers);
            long deadlineAbs = (long)GenTicks.TicksAbs + request.deadlineTicks - now;
            string date = GenDate.DateFullStringAt(deadlineAbs, Find.WorldGrid.LongLatOf(town.Tile));
            NamedArgument place = town.Label.Named("TOWN"), owner = faction.NameColored.Named("FACTION");
            TaggedString text = "LW_Notices_AidTown".Translate(place, owner);
            if (famine) text += " " + "LW_Notices_AidFamine".Translate();
            text += " " + "LW_Notices_AidSale".Translate(amount.Named("AMOUNT"), (good?.label ?? "?").Named("GOOD"), date.Named("DATE"));
            text += "\n\n" + "LW_Notices_AidCredit".Translate(place);
            text += "\n\n" + "LW_Notices_AidClosure".Translate(place, owner, FilledGoodwill.Named("GOODWILL"));
            if (LivingWorldMod.Settings.marketPrices)
            {
                float factor = MarketTrade.PlayerFactorAt(life, good, playerBuys: false);
                text += "\n\n" + "LW_Notices_AidSellEstimate".Translate(factor.ToString("F2", numbers));
            }

            Find.LetterStack.ReceiveLetter("LW_AidLabel".Translate(town.Label), text, LetterDefOf.NeutralEvent, town, faction);
        }
    }
}
