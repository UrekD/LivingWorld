using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld;

internal static class TradingControlCompat
{
    internal static void Init(Harmony harmony)
    {
        if (ModLister.GetActiveModWithIdentifier("tradingcontrol.tad.rimworld.core", ignorePostfix: true) == null) return;
        try
        {
            if (Patch(harmony, AccessTools.TypeByName("TradingControl.definitions.JobDriver_DismissAny"))) return;
        }
        catch (Exception e)
        {
            LWLog.Warning("Trading Control dismissal integration unavailable: " + e.Message);
            return;
        }
        LWLog.Warning("Trading Control's dismissal job has changed. Leaving it alone.");
    }

    // Intercept only the final action, after the colonist reaches the chosen pawn.
    // The compiler numbers the two callbacks. Identify the destructive one by its work.
    internal static bool Patch(Harmony harmony, Type driver)
    {
        if (driver == null || !typeof(JobDriver).IsAssignableFrom(driver)) return false;
        MethodInfo target = AccessTools.DeclaredPropertyGetter(driver, "DismissTarget");
        if (target?.ReturnType != typeof(Pawn) || target.IsStatic) return false;
        var flag = AccessTools.Field(typeof(Pawn_MindState), nameof(Pawn_MindState.traderDismissed));
        var remove = AccessTools.Method(typeof(LordManager), nameof(LordManager.RemoveLord));
        MethodInfo action = null;
        foreach (MethodInfo method in driver.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (!method.Name.StartsWith("<MakeNewToils>b__", StringComparison.Ordinal)
                || method.ReturnType != typeof(void) || method.GetParameters().Length != 0) continue;
            var body = PatchProcessor.GetOriginalInstructions(method);
            if (!body.Any(i => i.Calls(target)) || !body.Any(i => i.StoresField(flag)) || !body.Any(i => i.Calls(remove))) continue;
            if (action != null) return false;
            action = method;
        }
        if (action == null) return false;
        harmony.Patch(action, prefix: new HarmonyMethod(typeof(TradingControlCompat), nameof(Dismiss)));
        return true;
    }

    private static bool Dismiss(JobDriver __instance)
    {
        Lord lord = __instance.job.targetA.Pawn?.GetLord();
        IncidentContext ctx = Bridge.ContextOf(lord);
        if (ctx == null || !Riders.EntryAllowed || LivingWorldMod.PreparingForRemoval) return true;
        if (ctx.kind == ContextKind.Trade && lord.LordJob.GetType() == typeof(LordJob_TradeWithColony))
        {
            // The trigger captured the original trader, who may since have been
            // replaced by the town's merchant. Use its own transition when ready.
            if (TraderCaravanUtility.FindTrader(lord) is Pawn trader) trader.mindState.traderDismissed = true;
            lord.Graph.transitions.FirstOrDefault(t => t.target is LordToil_ExitMapAndEscortCarriers
                && t.sources.Contains(lord.CurLordToil) && t.triggers.Any(trigger => trigger is Trigger_Custom))?.Execute(lord);
            return false;
        }
        if (ctx.kind != ContextKind.Visit || lord.LordJob.GetType() != typeof(LordJob_VisitColony)) return true;
        StateGraph exit = ((LordJob_VisitColony)lord.LordJob).exitSubgraph;
        if (exit.lordToils.Contains(lord.CurLordToil)) return false;
        var leave = new Transition(lord.CurLordToil, exit.StartingToil);
        // The mod's own notice is skipped along with its action.
        leave.AddPreAction(new TransitionAction_Message("VisitorsLeaving".Translate(lord.faction.Name)));
        leave.AddPreAction(new TransitionAction_EnsureHaveExitDestination());
        leave.AddPostAction(new TransitionAction_WakeAll());
        leave.AddPostAction(new TransitionAction_EndAllJobs());
        leave.Execute(lord);
        return false;
    }
}
