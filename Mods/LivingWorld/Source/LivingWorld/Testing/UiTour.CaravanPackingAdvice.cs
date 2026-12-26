using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        private static Dialog_FormCaravan packingAdviceDialog;
        private static CompSettlementLife packingAdviceFairTown;
        private static int packingAdviceFairWas;

        static partial void RegisterCaravanPackingAdviceTour() => AddTraceStep("caravan-packing-advice", CaravanPackingAdviceTour);

        /// <summary>Opens the real Form Caravan dialog at the nearest planner-admitted town whose market pays well for a packed
        /// good (a fair lifts the sell factors when no good does naturally), so the shot shows the advice strip.</summary>
        private static void CaravanPackingAdviceTour()
        {
            Map home = Neighbourhood.Home;
            if (home == null || LivingWorldComponent.Instance == null)
            {
                Log.Message("[LivingWorld:ui] caravan packing advice: no home map or component, step skipped");
                return;
            }
            var towns = new List<(Settlement town, CompSettlementLife life)>();
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s is { Spawned: true } && s.GetComponent<CompSettlementLife>() is { } life
                    && TradePlanner.CandidateFault(life, home) == null)
                    towns.Add((s, life));
            towns.Sort((a, b) => Find.WorldGrid.ApproxDistanceInTiles(a.town.Tile, home.Tile).CompareTo(Find.WorldGrid.ApproxDistanceInTiles(b.town.Tile, home.Tile)));
            HoldTraceFixture(CleanUpPackingAdvice); // before the fair: a skipped step puts it back as well
            (Settlement town, CompSettlementLife life, CommodityDef good, ThingDef rep, float factor)? pick = BestPayingGood(towns);
            if (pick == null && towns.Count > 0)
            {
                // A fair lifts what the town pays by a tenth; hold it only while the dialog is open.
                (Settlement town, CompSettlementLife life) nearest = towns[0];
                packingAdviceFairTown = nearest.life;
                packingAdviceFairWas = nearest.life.fairUntilTicks;
                nearest.life.fairUntilTicks = Find.TickManager.TicksGame + GenDate.TicksPerDay;
                pick = BestPayingGood(towns);
            }
            if (pick == null)
            {
                Log.Message("[LivingWorld:ui] caravan packing advice: no admitted town pays well for any mapped good, step skipped");
                return;
            }
            CloseDialogs();
            var dialog = new Dialog_FormCaravan(home);
            dialog.transferables = new List<TransferableOneWay>();
            Find.WindowStack.Add(dialog); // PostOpen refills the rows from the colony, as the real flow does
            dialog.transferables = PackingAdviceRows(pick.Value);
            dialog.Notify_ChoseRoute(pick.Value.town.Tile);
            packingAdviceDialog = dialog;
            Log.Message($"[LivingWorld:ui] caravan packing advice at {pick.Value.town.Label}: {pick.Value.good.label} about ×{pick.Value.factor:F2}");
        }

        /// <summary>The best (town, good, factor) over every listed town's market, highest factor first; null when no mapped
        /// good has a representative thing or none reaches the bar.</summary>
        private static (Settlement town, CompSettlementLife life, CommodityDef good, ThingDef rep, float factor)? BestPayingGood(
            List<(Settlement town, CompSettlementLife life)> towns)
        {
            (Settlement town, CompSettlementLife life, CommodityDef good, ThingDef rep, float factor)? best = null;
            foreach ((Settlement town, CompSettlementLife life) in towns)
                foreach (CommodityDef c in Commodities.All)
                {
                    ThingDef rep = CaravanPackingAdviceChecks.RepOf(c, town.TraderKind);
                    if (rep == null) continue;
                    float factor = MarketTrade.PlayerFactorAt(life, c, playerBuys: false);
                    if (best == null || factor > best.Value.factor) best = (town, life, c, rep, factor);
                }
            if (best == null || best.Value.factor < CaravanPackingAdvice.PaysWellFactor) return null;
            return best;
        }

        private static List<TransferableOneWay> PackingAdviceRows((Settlement town, CompSettlementLife life, CommodityDef good, ThingDef rep, float factor) pick)
        {
            var rows = new List<TransferableOneWay>();
            void AddRow(ThingDef rep)
            {
                var row = new TransferableOneWay();
                row.things.Add(ThingMaker.MakeThing(rep));
                rows.Add(row);
            }
            AddRow(pick.rep);
            // One good below the bar at the same town, when one maps, so the shot shows the filtering.
            foreach (CommodityDef c in Commodities.All)
            {
                if (c == pick.good) continue;
                ThingDef rep = CaravanPackingAdviceChecks.RepOf(c, pick.town.TraderKind);
                if (rep == null) continue;
                if (MarketTrade.PlayerFactorAt(pick.life, c, playerBuys: false) < CaravanPackingAdvice.PaysWellFactor)
                {
                    AddRow(rep);
                    break;
                }
            }
            return rows;
        }

        private static void CleanUpPackingAdvice()
        {
            if (packingAdviceDialog != null)
            {
                try { Find.WindowStack.TryRemove(packingAdviceDialog, doCloseSound: false); } catch { /* already gone */ }
                packingAdviceDialog = null;
            }
            if (packingAdviceFairTown != null)
            {
                packingAdviceFairTown.fairUntilTicks = packingAdviceFairWas;
                packingAdviceFairTown = null;
            }
        }
    }
}