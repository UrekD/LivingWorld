using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditJChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan != "normal") return;
        Log.Message("[LivingWorld:test] auditJ registered J1 normal");
        int townId = -1;
        float production = 0, imports = 0;
        var errors = new List<string>();
        bool reloaded = false;
        AutoTest.BeforeSave.Add(() =>
        {
            int food = LWDefOf.LW_Food.index;
            var town = LivingWorldComponent.Instance.activeSettlements.FirstOrDefault(t => t.Active && t.producedDaily?[food] > 0);
            if (town == null) { errors.Add("auditJ J1 SKIP no productive town before the midpoint save"); return; }
            townId = town.Settlement.ID;
            production = town.producedDaily[food];
            imports = town.importsDaily?[food] ?? 0;
        });
        AutoTest.AfterReload.Add(() =>
        {
            int food = LWDefOf.LW_Food.index;
            var town = (LivingWorldComponent.WorldObjectById(townId) as Settlement)?.GetComponent<CompSettlementLife>();
            if (town?.producedDaily?[food] != production || (town?.importsDaily?[food] ?? 0) != imports)
                errors.Add("auditJ J1 midpoint save changed food flows");
            reloaded = true;
        });
        AutoTest.Checks.Insert(0, () =>
        {
            if (!reloaded) errors.Add("auditJ J1 no midpoint reload");
            string file = Path.GetTempFileName();
            Rand.PushState();
            try { CheckFlows(file, errors); }
            catch (Exception ex) { errors.Add("auditJ J1 fixture: " + ex); }
            finally { Rand.PopState(); File.Delete(file); }
            return errors;
        });
    }

    private static void RoundTrip(string file, Action save, Action read)
    {
        Scribe.saver.InitSaving(file, "Block");
        try { save(); }
        finally { Scribe.saver.FinalizeSaving(); }
        Scribe.loader.InitLoading(file);
        try { read(); }
        finally { Scribe.loader.FinalizeLoading(); }
    }

    private static void CheckFlows(string file, List<string> errors)
    {
        var c = LivingWorldComponent.Instance;
        var town = c.activeSettlements.FirstOrDefault(t => t.Active)?.Settlement;
        if (town == null || Commodities.Count < 3 || Scribe.mode != LoadSaveMode.Inactive)
        {
            errors.Add("auditJ J1 SKIP needs an active town, three goods and inactive Scribe");
            return;
        }
        var food = LWDefOf.LW_Food;
        var fs = c.ExistingStateFor(town.Faction);
        // Keep the derived profile identical on both sides. Annual output is 99% of consumption
        // before imports. The stored flow reflects winter's lower yield.
        void Winter(CompSettlementLife t)
        {
            SettlementEconomy.RecomputeProfile(t);
            t.populationCapacity = 200;
            t.consumptionPerCapita[food.index] = 1;
            t.productionPerCapita[food.index] = 0.99f / (0.88f + 0.3f * t.prosperity);
            t.seasonRatio[(int)t.TwelfthNow] = 0.25f;
            t.seasonRatioMean = 1;
        }
        CompSettlementLife Load(CompSettlementLife t)
        {
            var result = new CompSettlementLife { parent = town };
            RoundTrip(file, t.PostExposeData, result.PostExposeData);
            Winter(result);
            return result;
        }

        var control = new CompSettlementLife { parent = town, initialized = true, population = 100, prosperity = 0.75f };
        Winter(control);
        foreach (var good in Commodities.All) control.stock[good.index] = control.TargetStock(good);
        control.producedDaily = new float[Commodities.Count];
        control.producedDaily[food.index] = 99 * control.SeasonFactor(food, control.TwelfthNow);
        control.AddImport(food, 80);
        float supply = control.DailySupply(food), price = control.PriceFactor(food);
        if (price <= Tuning.T.minPriceFactor || price >= Tuning.T.maxPriceFactor || supply >= 100)
            errors.Add("auditJ J1 winter price not interior or no seasonal shortfall");
        var loaded = Load(Load(control));
        if (loaded.DailySupply(food) != supply || loaded.PriceFactor(food) != price)
            errors.Add($"auditJ J1 reload changed supply {supply:R} to {loaded.DailySupply(food):R}, price {price:R} to {loaded.PriceFactor(food):R}");
        SettlementEconomy.DailyStep(control, fs, 1, false);
        SettlementEconomy.DailyStep(loaded, fs, 1, false);
        if (control.population <= 100 || control.population != loaded.population || control.growthState != loaded.growthState)
            errors.Add($"auditJ J1 expected growth to {control.population:R}, got {loaded.population:R}");

        control.producedDaily = new float[Commodities.Count];
        control.importsDaily = null;
        if (Load(control).DailySupply(food) != 0) errors.Add("auditJ J1 actual zero output became baseline production");
        control.producedDaily = null;
        if (Load(control).producedDaily != null) errors.Add("auditJ J1 absent output became a zero observation");
        var legacy = new CompSettlementLife { parent = town };
        float pop = 100;
        RoundTrip(file, () => Scribe_Values.Look(ref pop, "lw_population"), legacy.PostExposeData);
        Winter(legacy);
        if (legacy.producedDaily != null || legacy.DailySupply(food) != legacy.productionPerCapita[food.index] * pop)
            errors.Add("auditJ J1 missing old flow keys lost baseline supply");

        var first = Commodities.All[0];
        var last = Commodities.All[Commodities.Count - 1];
        var pairs = new Dictionary<string, float> { [last.defName] = 3, ["LW_UnknownCommodity"] = 42, [first.defName] = 7 };
        float[] mapped = null;
        RoundTrip(file, () => Scribe_Collections.Look(ref pairs, "flows", LookMode.Value, LookMode.Value),
            () => CommodityScribe.Look(ref mapped, "flows"));
        if (mapped.Length != Commodities.Count || Commodities.All.Any(g => mapped[g.index] != (g == first ? 7 : g == last ? 3 : 0)))
            errors.Add("auditJ J1 permuted, unknown or missing commodity mapped incorrectly");
        Log.Message($"[LivingWorld:test] auditJ J1 cases=6/6 supply={supply:R} price={price:R} next={loaded.population:R} errors={errors.Count}");
    }
}
