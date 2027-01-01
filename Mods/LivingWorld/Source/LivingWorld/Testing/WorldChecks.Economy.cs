using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class WorldChecks
{
    // Private stocks on real tiles. No other trader, tax or daily event can mask a stopped flow.
    private static CompSettlementLife Stores(Settlement town)
    {
        var life = new CompSettlementLife { parent = town, initialized = true, population = 100, prosperity = 0.75f };
        SettlementEconomy.RecomputeProfile(life);
        life.populationCapacity = 200;
        foreach (CommodityDef good in Commodities.All) life.stock[good.index] = 3 * life.DailyConsumption(good);
        return life;
    }

    private static IEnumerable<string> SeasonalEconomy(LivingWorldComponent world)
    {
        var errors = new List<string>();
        var towns = world.activeSettlements.Select(s => s.Settlement).ToList();
        var industrial = towns.FirstOrDefault(t => KnowHow.Effective(t.Faction) >= TechLevel.Industrial);
        string[] goods = { "Food", "Medicine", "Textiles", "Materials", "Components", "Weapons", "Apparel", "Drugs", "Luxuries", "Animals" };
        if (industrial == null || goods.Any(name => !Commodities.All.Any(c => c.defName == "LW_" + name)))
            errors.Add("economy: need an industrial town and all ten commodities");
        else
        {
            var s = Stores(industrial);
            float[] before = (float[])s.stock.Clone();
            SettlementEconomy.DailyStep(s, world.ExistingStateFor(industrial.Faction), 1f, false);
            foreach (CommodityDef good in Commodities.All)
            {
                int i = good.index;
                float made = s.producedDaily[i], used = 100 * s.consumptionPerCapita[i];
                if (!(made > 0 && used > 0 && Mathf.Abs(before[i] + made - s.stock[i] - used) < 0.001f))
                    errors.Add($"economy: {good.defName} {before[i]} + {made} - {used} became {s.stock[i]}");
            }
        }

        CommodityDef food = LWDefOf.LW_Food;
        var seasonal = towns.Select(Stores).FirstOrDefault(s => s.seasonRatio.Min() <= 0.3f && s.seasonRatio.Max() >= 1.5f
            && Pollution.FoodFactor(s) == 1f);
        if (seasonal == null)
        {
            errors.Add("economy: no clean town with a summer and winter");
            return errors;
        }
        var milder = towns.Select(Stores).FirstOrDefault(s => s.growingMean > seasonal.growingMean + 0.1f);
        if (milder == null || seasonal.TargetStock(food) / seasonal.DailyConsumption(food) <= milder.TargetStock(food) / milder.DailyConsumption(food))
            errors.Add("economy: longer winter does not call for more days of food");

        Settlement town = seasonal.Settlement;
        // Hold the yearly surplus at 15%. Take the actual warmest and coldest months from the tile.
        int[] months = Enumerable.Range(0, 12).OrderBy(q => Find.World.tileTemperatures.AverageTemperatureForTwelfth(town.Tile, (Twelfth)q)).ToArray();
        CompSettlementLife Day(int month, float days)
        {
            var s = Stores(town);
            s.productionPerCapita[food.index] = 1.15f / (0.88f + 0.3f * s.prosperity);
            s.consumptionPerCapita[food.index] = 1f;
            s.stock[food.index] = 100 * days;
            using var clock = SimClock.History(0);
            for (int q = 1; q <= 12 && (int)s.TwelfthNow != month; q++) clock.SetOffset(-q * 5 * GenDate.TicksPerDay);
            if ((int)s.TwelfthNow != month) errors.Add($"economy: could not reach month {month}");
            SettlementEconomy.DailyStep(s, world.ExistingStateFor(town.Faction), 1f, false);
            return s;
        }

        CompSettlementLife summer = Day(months.Last(), 15), winter = Day(months.First(), 15), empty = Day(months.First(), 0);
        if (!(summer.Stock(food) > 1500 && summer.population > 100 && summer.growthState == GrowthState.Growing
            && winter.Stock(food) < 1500 && winter.Stock(food) > 0 && winter.hunger == 0 && winter.PriceFactor(food) > summer.PriceFactor(food)))
            errors.Add($"economy: summer/winter stocks {summer.Stock(food)}/{winter.Stock(food)}, prices {summer.PriceFactor(food)}/{winter.PriceFactor(food)}, growth {summer.growthState}");
        if (!(empty.Stock(food) == 0 && empty.growthState == GrowthState.Famine && empty.famineDays == 1 && empty.hunger > 0.05f
            && empty.population < 100 && empty.PriceFactor(food) > winter.PriceFactor(food)))
            errors.Add($"economy: empty winter stores left {empty.population} people, hunger {empty.hunger}, price {empty.PriceFactor(food)}");
        return errors;
    }
}
