using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Paired live campaigns. Process-local measurements survive the harness's halfway reload.</summary>
internal sealed class FrontierYears
{
    private static readonly string Mode = Environment.GetEnvironmentVariable("LIVINGWORLD_FRONTIER_YEARS");
    internal static bool Requested => AutoTest.Plan == "life" && Mode is "on" or "off";
    internal static FrontierYears Current { get; private set; }

    internal int scouts, columns, lostColumns;
    private int turnedBack, far, near, lostTowns, days, years, previousTick;
    private int samples, peak, frontierPeak, warBands, envoys;
    private long partyHours;
    private HashSet<int> towns = new();
    private readonly List<double> cost = new();
    private readonly List<string> failures = new();

    internal static void Register()
    {
        LivingWorldMod.Stored.frontierExpeditions = Mode == "on";
        AutoTest.OnBegin.Add(() =>
        {
            Current = new FrontierYears();
            Current.CheckSettings();
            Current.towns = Towns();
            Current.previousTick = LivingWorldComponent.Instance.lastDailyTick;
            Current.warBands = Launches(LWPartyDefOf.LW_WarBand);
            Current.envoys = Launches(LWPartyDefOf.LW_Envoy);
            Log.Message($"[LivingWorld:frontier] seed={FrontierCensus.Seed} mode={Mode} startTowns={Current.towns.Count}");
        });
        AutoTest.Hourly.Add(() => Current.Sample());
        AutoTest.AfterReload.Add(() => Current.CheckSettings());
        AutoTest.Checks.Add(() => Current.Finish());
    }

    private void CheckSettings()
    {
        var s = LivingWorldMod.Settings;
        if (Find.World.info.seedString != FrontierCensus.Seed || Find.Storyteller.difficultyDef?.defName != "Peaceful"
            || Frontier.Enabled != (Mode == "on") || !s.simulateEconomy || !s.allowExpansion || !s.worldParties
            || !s.borders || s.worldTraffic != WorldTraffic.Busy || !s.npcVisitors || s.maxParties != 40
            || s.warBandMaxHours != 48f || s.merchantMaxHours != 48f || Frontier.ChanceOverride >= 0f || Frontier.ForceAttempt)
            failures.Add("frontier campaign settings or launch odds changed");
    }

    private static int Launches(PartyKindDef kind) => WorldParty.StatLaunchedBy.TryGetValue(kind.defName, out int n) ? n : 0;

    private static HashSet<int> Towns() => Find.WorldObjects.Settlements
        .Where(CompSettlementLife.IsSimulatable).Select(s => s.ID).ToHashSet();

    internal void Founded(Settlement town, bool frontier)
    {
        if (frontier) far++;
        else near++;
        towns.Add(town.ID); // count even a founding and destruction within one day
    }

    internal void TurnBack(WorldParty p)
    {
        if (p.kind != LWPartyDefOf.LW_Settlers) return;
        if (p.mission == Frontier.ColumnMission || p.mission == Frontier.ScoutMission
            && LivingWorldComponent.Instance.lw_frontierExpeditions?.Exists(r => r.partyId == p.ID && r.Status == FrontierStatus.ReportedGood) != true)
            turnedBack++;
    }

    private void Sample()
    {
        int n = WorldParty.All.Count;
        samples++;
        partyHours += n;
        peak = Math.Max(peak, n);
        frontierPeak = Math.Max(frontierPeak, Frontier.CountLive());
    }

    internal static double Percentile95(List<double> values)
    {
        values.Sort();
        return values[(int)Math.Ceiling(0.95 * values.Count) - 1];
    }

    // A long event can skip the harness callback on the exact boundary tick.
    internal void Observe(int elapsed)
    {
        if (elapsed < (days + 1) * GenDate.TicksPerDay) return;
        var comp = LivingWorldComponent.Instance;
        if (comp.lastDailyTick == previousTick || comp.lastDailyMs <= 0)
            failures.Add($"frontier missing daily timing at day {days + 1}");
        previousTick = comp.lastDailyTick;
        cost.Add(comp.lastDailyMs);
        var live = Towns();
        towns.ExceptWith(live);
        lostTowns += towns.Count;
        towns = live;
        if (++days % GenDate.DaysPerYear != 0) return;

        int warsNow = Launches(LWPartyDefOf.LW_WarBand), envoysNow = Launches(LWPartyDefOf.LW_Envoy);
        double mean = (double)partyHours / Math.Max(1, samples);
        Log.Message($"[LivingWorld:frontier] seed={FrontierCensus.Seed} mode={Mode} year={++years} scouts={scouts} columns={columns} " +
            $"turnedBack={turnedBack} lostColumns={lostColumns} far={far} near={near} towns={towns.Count} lostTowns={lostTowns} " +
            $"samples={samples} partiesMean={mean:F2} partiesPeak={peak} frontierPeak={frontierPeak} warBands={warsNow - warBands} envoys={envoysNow - envoys} " +
            $"steps={cost.Count} dailyMeanMs={cost.Average():F2} dailyP95Ms={Percentile95(cost):F2} dailyMaxMs={cost.Max():F2} pathPeakToDateMs={WorldParty.StatPathMsPeak:F2}");
        if (peak > LivingWorldMod.Settings.maxParties || frontierPeak > Frontier.MaxParties || samples < GenDate.DaysPerYear * 23
            || Mode == "off" && scouts + columns + lostColumns + turnedBack + far + frontierPeak != 0)
            failures.Add($"frontier campaign traffic or off-switch violation in year {years}");
        warBands = warsNow;
        envoys = envoysNow;
        scouts = columns = lostColumns = turnedBack = far = near = lostTowns = samples = peak = frontierPeak = 0;
        partyHours = 0;
        cost.Clear();
    }

    private IEnumerable<string> Finish()
    {
        if (days != AutoTest.Days || years < 5 || cost.Count != 0)
            failures.Add($"frontier campaign needs whole years and at least five (saw {days} days)");
        Current = null;
        return failures;
    }
}
