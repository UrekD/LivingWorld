using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace LivingWorld;

// Keep the common path (no sick group) to a single guard, especially on job cleanup.
[HarmonyPatch]
internal static class PlagueContact
{
    private static bool Active => LivingWorldComponent.Instance is { exposedGroups.Count: > 0 } && Sickness.On;

    [HarmonyPostfix, HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.TryInteractWith))]
    internal static void Talk(Pawn ___pawn, Pawn recipient, bool __result)
    {
        if (!Active || !__result) return;
        if (___pawn.IsFreeColonist) PlagueTravel.Contact(___pawn, recipient);
        else PlagueTravel.Contact(recipient, ___pawn);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(TendUtility), nameof(TendUtility.DoTend))]
    internal static void Tend(Pawn doctor, Pawn patient)
    {
        if (Active && patient.health.HasHediffsNeedingTend()) PlagueTravel.Contact(doctor, patient);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Bill_Medical), nameof(Bill_Medical.Notify_IterationCompleted))]
    private static void BeforeOperation(Pawn billDoer, out int __state)
    {
        __state = Active ? billDoer.records.GetAsInt(RecordDefOf.OperationsPerformed) : -1;
    }

    // Only the branch that actually operated increments this record. Checking
    // CompletableEver ourselves would run the recipe worker a second time.
    [HarmonyPostfix, HarmonyPatch(typeof(Bill_Medical), nameof(Bill_Medical.Notify_IterationCompleted))]
    private static void AfterOperation(Bill_Medical __instance, Pawn billDoer, int __state)
    {
        if (Active && __state >= 0 && billDoer.records.GetAsInt(RecordDefOf.OperationsPerformed) > __state)
            PlagueTravel.Contact(billDoer, __instance.GiverPawn);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(JobDriver), nameof(JobDriver.Cleanup))]
    internal static void Feed(JobDriver __instance, JobCondition condition)
    {
        if (Active && condition == JobCondition.Succeeded && __instance is JobDriver_FoodFeedPatient)
            PlagueTravel.Contact(__instance.pawn, __instance.job.targetB.Pawn);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryStartCarry), typeof(Thing))]
    internal static void Carry(Pawn_CarryTracker __instance, Thing item, bool __result)
    {
        if (Active && __result && item is Pawn patient) PlagueTravel.Contact(__instance.pawn, patient);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryStartCarry), typeof(Thing), typeof(int), typeof(bool))]
    internal static void CarryCount(Pawn_CarryTracker __instance, Thing item, int __result)
    {
        if (Active && __result > 0 && item is Pawn patient) PlagueTravel.Contact(__instance.pawn, patient);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Pawn), nameof(Pawn.CheckAcceptArrest))]
    internal static void Arrest(Pawn __instance, Pawn arrester, bool __result)
    {
        if (Active && __result) PlagueTravel.Contact(arrester, __instance);
    }
}
