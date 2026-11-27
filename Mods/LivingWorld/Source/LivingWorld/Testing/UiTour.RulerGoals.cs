using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class RulerGoalsTour
    {
        private static bool Prepare()
        {
            if (!GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) || plan.NullOrEmpty())
                plan = Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");
            return plan == "uitour";
        }

        private static void Postfix()
        {
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_PEACE_ONLY") == "1"
                || Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_FACTION_NEWS_ONLY") == "1"
                || endTraceStep > steps.Count) return;
            steps.Insert(endTraceStep, ("ruler-goals", ShowRulerGoals));
            endTraceStep++;
        }
    }

    private static void ShowRulerGoals()
    {
        var ticks = Find.TickManager;
        // At exactly three hours the forced tick loop has finished, even if the bridge did not fire.
        if (!AutoTest.BridgeFiredForTour && ticks.TicksGame - AutoTest.StartTick < 3 * GenDate.TicksPerHour)
        {
            nextFrame = ShowRulerGoals;
            return;
        }
        var comp = TraceContext.Live ?? throw new InvalidOperationException("Ruler goals world is unavailable");
        var strengths = ChroniclePage.LiveSettlements().ToLookup(town => town.Settlement.Faction, town => town.garrison);
        var faction = comp.factionStates.Where(s => FactionNews.IsLive(comp, s?.faction))
            .OrderByDescending(s => strengths[s.faction].Sum()).First().faction;
        var tab = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
        var window = (MainTabWindow_Chronicle)tab.TabWindow;
        var original = comp.chronicle;
        var speed = ticks.CurTimeSpeed;
        HoldTraceFixture(() =>
        {
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            comp.chronicle = original;
            window.SelectPage(2);
            ticks.CurTimeSpeed = speed;
        });
        ticks.CurTimeSpeed = TimeSpeed.Paused;
        var def = LWChronicleDefOf.LW_RulerGoalDone;
        string goal = "LW_RulerGoal_Expand".Translate().Resolve();
        var outcome = new ChronicleEntry
        {
            id = 1, ticksAbs = SimClock.TicksAbs - GenDate.TicksPerDay, defName = def.defName, factionA = faction.loadID,
            text = def.text.Formatted("Mara".Named("NAME"), faction.LeaderTitle.Named("TITLE"), faction.Name.Named("FACTION"),
                goal.Named("GOAL")).Resolve()
        };
        comp.chronicle = new ChronicleLog();
        comp.chronicle.entries.Add(outcome);
        Find.MainTabsRoot.SetCurrentTab(tab, playSound: false);
        window.SelectPage(2);
        var page = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[2];
        ExpectTraceRepaint(page, rows => rows.Contains($"Last recorded ruler goal · {outcome.DateString}\n{outcome.text}"));
    }
}
