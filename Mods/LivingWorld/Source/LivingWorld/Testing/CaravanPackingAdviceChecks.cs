using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Checks for the caravan packing advice strip (UI/CaravanPackingAdvice.cs): the fixture owns a real
    /// Dialog_FormCaravan at a town whose market pays well for one packed good, asserts the cached advice lists that good at
    /// the planner's own factor and hides a good below the bar, one the trader refuses and all goods at a hostile town, that the
    /// tooltip names the royal title a trader asks for, and repeats after the midpoint reload.</summary>
    internal static class CaravanPackingAdviceChecks
    {
        public static void Register()
        {
            if (AutoTest.Plan == "caravan-packing-advice")
            {
                AutoTest.OnBegin.Add(Fixture);
                AutoTest.AfterReload.Add(() => reloadWanted = true);
                // The market targets rebuild at the first tick after a load, so the reload pass waits for the first
                // hourly callback rather than reading every factor as 1 at AfterReload.
                AutoTest.Hourly.Add(ReloadWhenReady);
                AutoTest.Checks.Add(EndOfRun);
            }
        }

        private static void ReloadWhenReady()
        {
            if (!reloadWanted || reloadPassDone) return;
            reloadWanted = false;
            Setup("reload");
        }

        private static void Report(string line) => Log.Message($"[LivingWorld:caravan-packing-advice] tick={Find.TickManager.TicksGame} {line}");

        private static readonly List<string> problems = new List<string>();
        private static bool firstPassDone, reloadPassDone, reloadWanted;
        private static Dialog_FormCaravan liveDialog;
        private static CompSettlementLife seededLife;
        private static Settlement seededTown;
        private static (CommodityDef good, float factor, ThingDef rep) paysWell, belowBar;

        private static void Fixture() => Setup("first");

        /// <summary>Finds the nearest town whose market pays well for a mapped good, opens the real dialog with that good (and,
        /// when one exists, a good below the bar) in its packing rows, chooses the town as the destination, asserts, then
        /// removes the dialog (it force-pauses while open).</summary>
        private static void Setup(string pass)
        {
            try
            {
                Map home = Find.AnyPlayerHomeMap;
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                if (home == null || comp == null) { problems.Add($"{pass}: fixture: no player home map or component"); return; }
                if (!PickTownAndGoods(pass, comp, home)) return;
                liveDialog = new Dialog_FormCaravan(home);
                // The real open flow fills transferables in PostOpen; a check calls Notify_ChoseRoute before any frame,
                // so give the dialog the empty list vanilla would have (SelectApproximateBestTravelSupplies LINQs it).
                liveDialog.transferables = new List<TransferableOneWay>();
                Find.WindowStack.Add(liveDialog); // PostOpen refills the rows from the colony, as the real flow does
                liveDialog.transferables = RowsFor(paysWell, belowBar); // the check's own goods, after PostOpen's refill
                liveDialog.Notify_ChoseRoute(seededTown.Tile); // the postfix clears the cache; AdviceFor below rebuilds it
                AssertOnce(pass);
                Find.WindowStack.TryRemove(liveDialog, doCloseSound: false); // forcePause: never leave it open across ticks
                liveDialog = null;
            }
            catch (Exception e) { problems.Add($"{pass}: fixture failed: " + e.Message); Log.Error($"[LivingWorld:caravan-packing-advice] {pass} fixture failed: " + e); }
        }

        /// <summary>The nearest town the trade planner would admit (CandidateFault: layer, hostility, activity, trader) whose
        /// market pays well (factor >= the bar) for a good with a mappable representative thing. Sets the picks; false with a
        /// loud SKIP reason when no town qualifies.</summary>
        private static bool PickTownAndGoods(string pass, LivingWorldComponent comp, Map home)
        {
            var towns = new List<(Settlement town, CompSettlementLife life)>();
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s is { Spawned: true } && s.GetComponent<CompSettlementLife>() is { } life
                    && TradePlanner.CandidateFault(life, home) == null)
                    towns.Add((s, life));
            towns.Sort((a, b) => Find.WorldGrid.ApproxDistanceInTiles(a.town.Tile, home.Tile).CompareTo(Find.WorldGrid.ApproxDistanceInTiles(b.town.Tile, home.Tile)));
            float bestFactor = 0f;
            foreach ((Settlement town, CompSettlementLife life) in towns)
            {
                CommodityDef well = null, cheap = null;
                float wellFactor = 0f;
                ThingDef wellRep = null, cheapRep = null;
                foreach (CommodityDef c in Commodities.All)
                {
                    ThingDef rep = RepOf(c, town.TraderKind);
                    if (rep == null) continue;
                    float factor = MarketTrade.PlayerFactorAt(life, c, playerBuys: false);
                    bestFactor = Math.Max(bestFactor, factor);
                    if (factor >= CaravanPackingAdvice.PaysWellFactor && well == null) { well = c; wellFactor = factor; wellRep = rep; }
                    else if (factor < CaravanPackingAdvice.PaysWellFactor && cheap == null) { cheap = c; cheapRep = rep; }
                }
                if (well == null) continue;
                seededTown = town;
                seededLife = life;
                paysWell = (well, wellFactor, wellRep);
                belowBar = cheap == null ? default : (cheap, MarketTrade.PlayerFactorAt(life, cheap, playerBuys: false), cheapRep);
                Report($"fixture: town {town.ID} '{town.Label}' pays well for {well.defName} ({wellFactor:F2}); below-bar good: {(cheap?.defName ?? "none")}");
                return true;
            }
            problems.Add($"{pass}: fixture: no planner-admitted town near the colony pays well for any mapped good (best factor seen {bestFactor:F2}) " +
                "— SKIP loudly, the panel has nothing to read");
            return false;
        }

        /// <summary>The most advanced good of the commodity the trader takes for it (a commission good first, then an explicit list).</summary>
        internal static ThingDef RepOf(CommodityDef c, TraderKindDef trader)
        {
            foreach (CommissionGood g in c.commissionGoods)
                if (g?.thing != null && Commodities.Of(g.thing) == c && TradePlanner.WillBuy(trader, g.thing)) return g.thing;
            foreach (ThingDef d in c.thingDefs)
                if (d != null && Commodities.Of(d) == c && TradePlanner.WillBuy(trader, d)) return d;
            return null;
        }

        private static List<TransferableOneWay> RowsFor((CommodityDef good, float factor, ThingDef rep) well, (CommodityDef good, float factor, ThingDef rep) below)
        {
            var rows = new List<TransferableOneWay>();
            foreach ((CommodityDef good, float factor, ThingDef rep) pick in new[] { well, below })
            {
                if (pick.rep == null) continue;
                var row = new TransferableOneWay();
                row.things.Add(ThingMaker.MakeThing(pick.rep));
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>The assertions, run once per pass against the dialog the fixture left open-then-removed:</summary>
        private static void AssertOnce(string pass)
        {
            if (liveDialog == null) { problems.Add($"{pass}: the dialog is gone before the assertions"); return; }
            CaravanPackingAdvice.Advice advice = CaravanPackingAdvice.AdviceFor(liveDialog);
            if (advice.Rows == null) { problems.Add($"{pass}: AdviceFor returned the default — the cache never built (destination unresolved?)"); return; }
            Report($"{pass}: town={seededTown.ID} rows=[{string.Join("; ", advice.Rows)}]");
            string expectedFactor = paysWell.factor.ToString("0.##");
            bool listed = advice.Rows.Any(r => r.Contains(paysWell.good.label, StringComparison.OrdinalIgnoreCase) && r.Contains(expectedFactor));
            if (!listed)
                problems.Add($"{pass}: no advice row for '{paysWell.good.label}' at town {seededTown.ID} (planner factor {expectedFactor}) " +
                    $"— the panel reads nothing the world records");
            else
            {
                string tip = CaravanPackingAdvice.Tooltip(advice);
                string date = GenDate.DateFullStringAt(GenTicks.TicksAbs, Find.WorldGrid.LongLatOf(seededTown.Tile));
                if (!tip.Contains("about", StringComparison.OrdinalIgnoreCase)) problems.Add($"{pass}: the tooltip promises rather than says 'about'");
                if (!tip.Contains(date, StringComparison.Ordinal)) problems.Add($"{pass}: the tooltip carries no date of the information");
                int silver = UnityEngine.Mathf.RoundToInt(TradePlanner.UsualSilver(seededTown.TraderKind) / 10f) * 10;
                if (silver <= 0) Report($"{pass}: trader kind {seededTown.TraderKind.defName} makes no silver, no silver line to check");
                else if (!tip.Contains($"about {silver} silver", StringComparison.Ordinal)) problems.Add($"{pass}: the tooltip does not say the trader has about {silver} silver: {tip}");
                TitleLine(pass, advice, seededTown);
            }
            if (belowBar.rep != null)
            {
                float below = MarketTrade.PlayerFactorAt(seededLife, belowBar.good, playerBuys: false);
                if (below < CaravanPackingAdvice.PaysWellFactor && advice.Rows.Any(r => r.Contains(belowBar.good.label, StringComparison.OrdinalIgnoreCase)))
                    problems.Add($"{pass}: a good below the bar ('{belowBar.good.label}', factor {below:F2}) was listed anyway");
            }
            PlagueGate(pass);
            Refusals(pass);
            TitledTown(pass);
            if (!CaravanPackingAdvice.TryGetCached(liveDialog, out _)) problems.Add($"{pass}: TryGetCached missed the cache AdviceFor just built");
            // Negative control: a null town yields no rows (nothing invented without a destination town).
            CaravanPackingAdvice.Advice none = CaravanPackingAdvice.BuildAdvice(LivingWorldComponent.Instance, null, new List<Thing>(), GenTicks.TicksAbs);
            if (none.Rows.Count != 0) problems.Add($"{pass}: a null-town build still produced advice rows");
            if (pass == "first") firstPassDone = true; else reloadPassDone = true;
        }

        private static void PlagueGate(string pass)
        {
            ThingDef cloth = ThingDefOf.Cloth;
            foreach (Settlement town in Find.WorldObjects.Settlements)
            {
                if (town.GetComponent<CompSettlementLife>() is not { } life || TradePlanner.TownCandidateFault(life, out var trader) != null
                    || !TradePlanner.WillBuy(trader, cloth) || life.DailyConsumption(Commodities.Of(cloth)) <= 0f || Sickness.Shut(life)) continue;
                var saved = (life.sickKind, life.sickSince);
                try
                {
                    life.sickKind = SickKind.Plague;
                    life.sickSince = SimClock.Now - 3 * GenDate.TicksPerDay;
                    NoAdvice(pass, "cloth at shut gates", town, life, cloth);
                    life.sickKind = SickKind.None;
                    if (AdviceWhenScarce(pass, "cloth after recovery", town, life, cloth, out _).Rows.Count != 1)
                        problems.Add($"{pass}: no cloth advice after recovery");
                }
                finally { (life.sickKind, life.sickSince) = saved; }
                return;
            }
            problems.Add($"{pass}: no cloth buyer for the plague case");
        }

        /// <summary>No advice where the planner would not trade: a good the town's trader refuses, and any good at a hostile town.</summary>
        private static void Refusals(string pass)
        {
            ThingDef refused = null;
            foreach (ThingDef d in DefDatabase<ThingDef>.AllDefsListForReading)
                if (d.category == ThingCategory.Item && d.thingClass == typeof(ThingWithComps) && Commodities.Of(d) is { } c
                    && seededLife.DailyConsumption(c) > 0f && !TradePlanner.WillBuy(seededTown.TraderKind, d)) { refused = d; break; }
            if (refused == null) Report($"{pass}: the trader of town {seededTown.ID} takes every mapped good, no refused good to check");
            else NoAdvice(pass, "a good the trader refuses", seededTown, seededLife, refused);
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (s.GetComponent<CompSettlementLife>() is not { Active: true } life || s.HasMap || s.Faction?.HostileTo(Faction.OfPlayer) != true || s.TraderKind == null) continue;
                foreach (CommodityDef c in Commodities.All)
                {
                    if (life.DailyConsumption(c) <= 0f || RepOf(c, s.TraderKind) is not { } rep) continue;
                    NoAdvice(pass, "a hostile town", s, life, rep);
                    return;
                }
            }
            Report($"{pass}: no hostile town with a trader to check");
        }

        /// <summary>A town whose trader asks for a royal title (the Empire's) is advised with the planner's line saying so.</summary>
        private static void TitledTown(string pass)
        {
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (s.GetComponent<CompSettlementLife>() is not { } life || TradePlanner.TownCandidateFault(life, out TraderKindDef trader) != null
                    || trader.TitleRequiredToTrade == null) continue;
                foreach (CommodityDef c in Commodities.All)
                {
                    if (life.DailyConsumption(c) <= 0f || RepOf(c, trader) is not { } rep) continue;
                    CaravanPackingAdvice.Advice advice = AdviceWhenScarce(pass, "a town that asks for a title", s, life, rep, out float factor);
                    if (advice.Rows.Count != 1) problems.Add($"{pass}: town {s.ID} asks for a title and pays {factor:F2} for {rep.defName}, but has {advice.Rows.Count} advice rows");
                    else TitleLine(pass, advice, s);
                    return;
                }
            }
            Report($"{pass}: no town that asks for a royal title to check (Royalty off, or the Empire hostile)");
        }

        /// <summary>The tooltip says that a royal title is required exactly when the town's trader asks for one.</summary>
        private static void TitleLine(string pass, CaravanPackingAdvice.Advice advice, Settlement town)
        {
            bool needed = town.TraderKind.TitleRequiredToTrade != null;
            bool said = CaravanPackingAdvice.Tooltip(advice).Contains("LW_Routes_NeedsTitle".Translate().Resolve(), StringComparison.Ordinal);
            if (needed != said) problems.Add($"{pass}: the trader of town {town.ID} {(needed ? "asks for a royal title, the tooltip does not say so" : "asks for no royal title, the tooltip says one is required")}");
            else Report($"{pass}: town {town.ID}: royal title required: {needed}, as the tooltip says");
        }

        /// <summary>Expects no row for a good that would pay well.</summary>
        private static void NoAdvice(string pass, string what, Settlement town, CompSettlementLife life, ThingDef def)
        {
            CaravanPackingAdvice.Advice advice = AdviceWhenScarce(pass, what, town, life, def, out float factor);
            if (advice.Rows.Count != 0) problems.Add($"{pass}: {what} was advised: {def.defName} at town {town.ID}: {string.Join("; ", advice.Rows)}");
            else Report($"{pass}: {what}: no row for {def.defName} at town {town.ID} (factor {factor:F2})");
        }

        /// <summary>Takes the good from the town so that it pays well, reads the advice for it, and puts the market back.</summary>
        private static CaravanPackingAdvice.Advice AdviceWhenScarce(string pass, string what, Settlement town, CompSettlementLife life, ThingDef def, out float factor)
        {
            CommodityDef good = Commodities.Of(def);
            (float stock, float[] produced, float[] imports) market = (life.stock[good.index], life.producedDaily, life.importsDaily);
            try
            {
                life.stock[good.index] = 0f;
                life.producedDaily = new float[Commodities.Count];
                life.importsDaily = new float[Commodities.Count];
                factor = MarketTrade.PlayerFactorAt(life, good, playerBuys: false);
                if (factor < CaravanPackingAdvice.PaysWellFactor) problems.Add($"{pass}: fixture: town {town.ID} without {good.defName} pays only {factor:F2} for it, '{what}' proves nothing");
                Thing thing = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
                return CaravanPackingAdvice.BuildAdvice(LivingWorldComponent.Instance, town, new List<Thing> { thing }, GenTicks.TicksAbs);
            }
            finally { (life.stock[good.index], life.producedDaily, life.importsDaily) = market; }
        }

        private static IEnumerable<string> EndOfRun()
        {
            if (liveDialog != null) { try { Find.WindowStack.TryRemove(liveDialog, doCloseSound: false); } catch { /* already gone */ } liveDialog = null; }
            if (!firstPassDone) problems.Add("the first assertion pass never ran");
            if (!reloadPassDone) problems.Add("the reload assertion pass never ran");
            Report($"when=end problems={problems.Count}");
            return problems;
        }
    }
}