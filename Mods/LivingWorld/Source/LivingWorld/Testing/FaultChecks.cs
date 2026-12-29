using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>
/// Headless plan "faults" (6 days, reload on day 3): parts of the tick that throw must not stop the others or the daily step, and
/// each logs one line. Before the save three parts throw, after the load the parts of its first tick, then the lists of one day.
/// The errors it causes are taken back; every other error still fails the plan.
/// </summary>
internal static class FaultChecks
{
    private const string Mark = "test fault in ";
    private static readonly string[] AfterLoad = { "town lists", "avengers", "sickness after a load", "visitors after a load" };

    private static readonly List<string> problems = new List<string>();
    private static readonly List<string> lines = new List<string>();
    /// <summary>Days whose last part ran.</summary>
    private static int daysDone;
    private static bool saved, loaded, disarmed, listsFailed, dayAfter;
    private static int hours, daysAtFault, states, hoursAtFault;
    private static CompSettlementLife brokenTown;
    /// <summary>The town whose climate cannot be read: its profile fails half way.</summary>
    private static CompSettlementLife brokenClimate;
    /// <summary>The town and the people of a generated day that fails.</summary>
    private static CompSettlementLife pastTown;
    private static FactionState pastPeople;
    private static List<string> skipped;

    private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

    internal static void Register()
    {
        var harmony = new Harmony("urekd.livingworld.test.faults");
        harmony.Patch(AccessTools.Method(typeof(Camps), nameof(Camps.DailyStep)), postfix: new HarmonyMethod(typeof(FaultChecks), nameof(DayDone)));
        harmony.Patch(AccessTools.Method(typeof(SettlementEconomy), nameof(SettlementEconomy.RecomputeProfile)), prefix: new HarmonyMethod(typeof(FaultChecks), nameof(BreakTown)));
        harmony.Patch(AccessTools.Method(typeof(TileTemperaturesComp), nameof(TileTemperaturesComp.AverageTemperatureForTwelfth)), prefix: new HarmonyMethod(typeof(FaultChecks), nameof(BreakClimate)));
        foreach ((Type type, string day) in new[] { (typeof(SettlementEconomy), nameof(SettlementEconomy.DailyStep)), (typeof(FactionEconomy), nameof(FactionEconomy.DailyStep)), (typeof(Narrative), nameof(Narrative.FactionDay)) })
            harmony.Patch(AccessTools.Method(type, day), prefix: new HarmonyMethod(typeof(FaultChecks), nameof(BreakDay)));
        AutoTest.OnBegin.Add(() => LivingWorldComponent.TestFaults = new HashSet<string> { "visitor stories", "couriers", "trade" });
        AutoTest.Hourly.Add(Hourly);
        AutoTest.BeforeSave.Add(BeforeSave);
        AutoTest.AfterReload.Add(AfterReload);
        AutoTest.Checks.Add(Finish);
    }

    private static void DayDone()
    {
        if (!SimClock.InHistory) daysDone++;
    }

    private static void BreakTown(CompSettlementLife s)
    {
        if (s == brokenTown) throw new InvalidOperationException(Mark + (SimClock.InHistory ? "the past" : "one town"));
    }

    private static void BreakClimate(PlanetTile tile)
    {
        if (brokenClimate != null && tile == brokenClimate.parent.Tile) throw new InvalidOperationException(Mark + "one town");
    }

    private static void BreakDay(object __0, MethodBase __originalMethod)
    {
        if (pastTown != null && (ReferenceEquals(__0, pastTown) || ReferenceEquals(__0, pastPeople)))
            throw new InvalidOperationException(Mark + "a day of " + __originalMethod.DeclaringType.Name);
    }

    /// <summary>Takes the errors this plan caused out of the run's count and keeps their lines.</summary>
    private static void TakeLines()
    {
        lock (AutoTest.CountLock)
            for (int i = AutoTest.FirstErrors.Count - 1; i >= 0; i--)
            {
                if (!AutoTest.FirstErrors[i].Contains(Mark)) continue;
                lines.Add(AutoTest.FirstErrors[i]);
                AutoTest.FirstErrors.RemoveAt(i);
                AutoTest.ErrorCount--;
            }
    }

    private static void Hourly()
    {
        TakeLines();
        hours++;
        if (!loaded)
        {
            // A part of every tick: a few hours of it show that it does not flood the log.
            if (hours == 3) LivingWorldComponent.TestFaults.Remove("couriers");
            return;
        }
        if (hours == 1) Expect(!Comp.indexesBuilt, "the lists count as built after their fault");
        if (hours == 4)
        {
            foreach (string part in AfterLoad) OneLine(part, $"the part \"{part}\" failed");
            LivingWorldComponent.TestFaults = null;
            disarmed = true;
        }
        if (hours == 6)
        {
            Expect(Comp.indexesBuilt && Comp.activeSettlements.Count > 0, "the lists were not built within an hour after the fault ended");
            Expect(!Traverse.Create(Comp).Field("sweepAfterLoad").GetValue<bool>(), "the visitors of the load were not settled after the fault ended");
            Expect(Comp.factionStates.Count == states, $"{states} peoples in the save, {Comp.factionStates.Count} after the load without lists");
            OneTown();
            LivingWorldComponent.TestFaults = new HashSet<string> { "daily lists" };
            daysAtFault = daysDone;
        }
        if (hours > 6 && !listsFailed && lines.Any(l => l.Contains(Mark + "daily lists")))
        {
            listsFailed = true;
            hoursAtFault = hours;
            LivingWorldComponent.TestFaults = null;
            Expect(daysDone == daysAtFault, "a day without lists was not skipped");
        }
        if (listsFailed && hours == hoursAtFault + 2)
            Expect(Comp.indexesBuilt && Comp.activeSettlements.Count > 0, "the lists of a failed day were not built again within an hour");
        if (listsFailed && daysDone > daysAtFault) dayAfter = true;
    }

    /// <summary>A town whose numbers cannot be read is left out of the lists alone.</summary>
    private static void OneTown()
    {
        int all = Comp.activeSettlements.Count;
        CompSettlementLife town = Comp.activeSettlements[0];
        var profile = town.productionPerCapita;
        try
        {
            brokenTown = town;
            town.productionPerCapita = null;
            Comp.RebuildIndexes(seedMissing: false);
            Comp.RebuildIndexes(seedMissing: false);
            Expect(Comp.activeSettlements.Count == all - 1 && !Comp.activeSettlements.Contains(town), $"one broken town of {all} left {Comp.activeSettlements.Count} in the lists");
        }
        finally
        {
            brokenTown = null;
            town.productionPerCapita = profile;
            Comp.RebuildIndexes(seedMissing: false);
        }
        Expect(Comp.activeSettlements.Count == all, $"{Comp.activeSettlements.Count} of {all} towns in the lists after the repair");
        HalfAProfile(town, all);
        TakeLines();
        OneLine("one town", "could not be listed");
    }

    /// <summary>As after a load, when no town has a profile: one that failed half way is computed again and does not count as whole.</summary>
    private static void HalfAProfile(CompSettlementLife town, int all)
    {
        float capacity = town.populationCapacity;
        try
        {
            brokenClimate = town;
            town.productionPerCapita = null;
            town.populationCapacity = 0f;
            Comp.RebuildIndexes(seedMissing: false);
            Comp.RebuildIndexes(seedMissing: false);
            Expect(Comp.activeSettlements.Count == all - 1 && !Comp.activeSettlements.Contains(town), $"a town with half a profile is in the lists, with room for {town.populationCapacity} people");
        }
        finally
        {
            brokenClimate = null;
            Comp.RebuildIndexes(seedMissing: false);
        }
        Expect(Comp.activeSettlements.Count == all && capacity > 0f && town.populationCapacity == capacity, $"after the repair the town has room for {town.populationCapacity} people, not {capacity}");
    }

    /// <summary>In the generated history a town or people that fails is left out for that day too: the others go on, the report counts it, names it with its mod, and the
    /// history is marked as partial.</summary>
    private static void History()
    {
        Expect(Comp.lw_historySkipped == null, "a history without a fault counts as partial");
        CompSettlementLife town = Comp.activeSettlements[^1];
        FactionState people = Comp.StateFor(town.Settlement.Faction);
        int all = Comp.activeSettlements.Count, left;
        var profile = town.productionPerCapita;
        try
        {
            pastTown = brokenTown = town;
            pastPeople = people;
            using (SimClock.History(0))
            {
                foreach ((string part, object[] args) in new[] { ("TownsDay", new object[] { 1f }), ("FactionEconomiesDay", new object[] { 1f }), ("RulersDay", new object[0]) })
                    try { AccessTools.Method(typeof(LivingWorldComponent), part).Invoke(Comp, args); }
                    catch (TargetInvocationException e) { Expect(false, $"{part} ends the generated history: {e.InnerException?.Message}"); }
                town.productionPerCapita = null;
                try { Comp.RebuildIndexes(seedMissing: false); }
                catch (InvalidOperationException e) { Expect(false, "the lists end the generated history: " + e.Message); }
                left = Comp.activeSettlements.Count;
            }
        }
        finally
        {
            pastTown = brokenTown = null;
            pastPeople = null;
            town.productionPerCapita = profile;
            Comp.RebuildIndexes(seedMissing: false);
        }
        Expect(left == all - 1, $"one broken town of {all} left {left} in the lists of the past");
        TakeLines();
        string mod = $" ({people.faction.def.modContentPack.PackageIdPlayerFacing})", townName = $"{town.parent.Label}, {people.faction.Name}{mod}", peopleName = people.faction.Name + mod;
        OneLine("a day of SettlementEconomy", townName);
        OneLine("a day of FactionEconomy", peopleName);
        OneLine("a day of Narrative", peopleName);
        OneLine("the past", townName);
        skipped = Comp.lw_historySkipped;
        Expect(skipped != null && skipped.SequenceEqual(new[] { townName, peopleName }), $"the partial history names {string.Join("; ", skipped ?? new List<string>())}, not {townName}; {peopleName}");
        string report = ReportFile.Build(Comp);
        List<string> masked = ReportFile.NamesInGame(Comp); // a town can share its name with a pawn
        foreach (string part in new[] { townName, peopleName, "LW_Report_Partial".Translate().Resolve(), "the day of a town failed: 1", "the economy of a people failed: 1", "the day of a ruler failed: 1", "a town could not be listed: 1" })
            Expect(report.Contains(ReportFile.Clean(part, masked)), $"the report does not hold \"{part}\"");
    }

    private static void BeforeSave()
    {
        TakeLines();
        Expect(daysDone >= 3, $"the daily step ran {daysDone} times to its end in three days with a failing part");
        OneLine("visitor stories", "the part \"visitor stories\" failed");
        OneLine("couriers", "the part \"couriers\" failed");
        OneLine("trade", "the daily step trade failed");
        Expect(LivingWorldComponent.Faults.Any(f => f.Key == "the part \"couriers\" failed" && f.Value > 1), "the report does not count how often a part failed");
        History();
        states = Comp.factionStates.Count;
        saved = true;
    }

    private static void AfterReload()
    {
        loaded = true;
        hours = 0;
        Expect(!LivingWorldComponent.Faults.Keys.Any(k => k.Contains("couriers")), "after a load the report counts the faults of the game before");
        Expect(skipped != null && Comp.lw_historySkipped != null && Comp.lw_historySkipped.SequenceEqual(skipped), "the load lost the mark of the partial history");
        LivingWorldComponent.TestFaults = new HashSet<string>(AfterLoad);
    }

    private static IEnumerable<string> Finish()
    {
        LivingWorldComponent.TestFaults = null;
        Expect(saved && loaded && disarmed, "the reload or its checks did not run");
        Expect(listsFailed, "the day without lists did not come");
        Expect(dayAfter, "the day after the one without lists did not run");
        OneLine("daily lists", "the daily step daily lists failed, the rest of this day is skipped");
        Expect(lines.Count == 13, $"{lines.Count} lines for 13 faults");
        Log.Message($"[LivingWorld:test] faults: {daysDone} days, {lines.Count} lines, {problems.Count} problems");
        return problems;
    }

    private static void OneLine(string part, string text)
    {
        List<string> found = lines.Where(l => l.Contains(Mark + part)).ToList();
        Expect(found.Count == 1 && found[0].Contains(text), $"{part}: {found.Count} log lines for one fault, or not named: {string.Join(" | ", found)}");
    }

    private static void Expect(bool ok, string what)
    {
        if (!ok) problems.Add("faults: " + what);
    }
}
