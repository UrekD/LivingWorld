using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld;

// Hospital's mass casualty event picks directly from WorldPawns, bypassing
// the game's redress check. Keep the same people out of both draws.
[HarmonyPatch]
internal static class Patch_Hospital_ValidPatient
{
    private static MethodInfo TargetMethod() =>
        AccessTools.TypeByName("Hospital.IncidentHelper")?.GetMethod("ValidPatient",
            BindingFlags.Static | BindingFlags.NonPublic, null, new[] { typeof(Pawn), typeof(Faction) }, null);

    private static bool Prepare() => TargetMethod()?.ReturnType == typeof(bool);

    internal static void Postfix(Pawn __0, ref bool __result)
    {
        if (!__result || !Riders.EntryAllowed || LivingWorldMod.PreparingForRemoval) return;
        // The game also lists prisoners travelling in a colony caravan as world pawns.
        if (__0.IsPrisonerOfColony || Figures.ShouldKeep(__0) || __0.holdingOwner?.Owner is WorldParty || Wards.IsGuest(__0)
            || Taken.Of(__0) != null || Invitations.InKidnapCustody(__0))
            __result = false;
    }
}

// Ordinary patients avoid enemies already on the map. The mass casualty
// worker skips that check, and discharge ends guest protection before exit.
[HarmonyPatch]
internal static class Patch_Hospital_MassCasualty
{
    private static MethodInfo TargetMethod() =>
        AccessTools.TypeByName("Hospital.IncidentWorker_MassCasualtyEvent")?.GetMethod("TryExecuteWorker",
            BindingFlags.Instance | BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic,
            null, new[] { typeof(IncidentParms) }, null);

    private static bool Prepare() => TargetMethod()?.ReturnType == typeof(bool);

    // Filter the worker's own shortlist before its empty check and random choice.
    // Leave an unfamiliar implementation alone.
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        MethodInfo list = ((System.Func<IEnumerable<Faction>, List<Faction>>)Enumerable.ToList).Method;
        int site = body.FindIndex(i => i.Calls(list));
        if (site < 0 || body.FindLastIndex(i => i.Calls(list)) != site || body[site].blocks.Count != 0) return body;
        body.InsertRange(site + 1, new[] { CodeInstruction.LoadArgument(1),
            CodeInstruction.Call(typeof(Patch_Hospital_MassCasualty), nameof(Filter)) });
        return body;
    }

    internal static List<Faction> Filter(List<Faction> choices, IncidentParms parms)
    {
        if (!Riders.EntryAllowed || LivingWorldMod.PreparingForRemoval || parms.target is not Map map) return choices;
        foreach (var lord in map.lordManager.lords)
            if (lord.faction is Faction group && lord.AnyActivePawn && !group.HostileTo(Faction.OfPlayer)
                && Bridge.ContextOf(lord) != null)
                choices.RemoveAll(f => group.HostileTo(f));
        return choices;
    }
}
