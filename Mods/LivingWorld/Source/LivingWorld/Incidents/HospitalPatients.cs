using System;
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

// Hospital's mass event skips the ordinary faction and disease checks. It is
// meant to overwhelm the hospital, so its bed gate and group size stay native.
internal static class Patch_Hospital_MassCasualty
{
    internal static void Init(Harmony harmony)
    {
        if (ModLister.GetActiveModWithIdentifier("adamas.hospital", ignorePostfix: true) == null) return;
        try
        {
            if (Patch(harmony, AccessTools.TypeByName("Hospital.IncidentWorker_MassCasualtyEvent"))) return;
        }
        catch (Exception e)
        {
            LWLog.Warning("Hospital mass casualty integration unavailable: " + e.Message);
            return;
        }
        LWLog.Warning("Hospital's mass casualty worker or admission rules changed. Leaving the event alone.");
    }

    internal static bool Patch(Harmony harmony, Type worker)
    {
        MethodInfo method = worker?.GetMethod("TryExecuteWorker", BindingFlags.Instance | BindingFlags.DeclaredOnly
            | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(IncidentParms) }, null);
        Type mode = worker?.GetNestedType("MCEType");
        if (!TownPatients.Active || method?.ReturnType != typeof(bool) || mode?.IsEnum != true
            || !Enum.GetNames(mode).SequenceEqual(new[] { "Pandemic", "Raid", "Crash", "Fire" })
            || Enum.GetUnderlyingType(mode) != typeof(int) || Enum.GetName(mode, 3) != "Fire"
            || !Sites(PatchProcessor.GetOriginalInstructions(method), method, out _, out _)) return false;
        harmony.Patch(method, transpiler: new HarmonyMethod(typeof(Patch_Hospital_MassCasualty), nameof(Transpiler)));
        return true;
    }

    // Require one faction shortlist and the exact enum draw. The other integer
    // draw in this worker sizes the event and must never be redirected.
    private static bool Sites(List<CodeInstruction> body, MethodBase worker, out int list, out int draw)
    {
        MethodInfo shortlist = ((Func<IEnumerable<Faction>, List<Faction>>)Enumerable.ToList).Method;
        MethodInfo range = ((Func<int, int, int>)Rand.Range).Method;
        Type mode = worker.DeclaringType.GetNestedType("MCEType");
        var locals = worker.GetMethodBody().LocalVariables;
        list = body.FindIndex(i => i.Calls(shortlist));
        draw = -1;
        if (list < 0 || body.FindLastIndex(i => i.Calls(shortlist)) != list || body[list].blocks.Count != 0) return false;
        for (int i = list + 3; i + 1 < body.Count; i++)
        {
            if (!body[i].Calls(range) || !body[i - 2].LoadsConstant(0) || !body[i - 1].LoadsConstant(4)
                || !body[i + 1].IsStloc() || body[i + 1].LocalIndex() >= locals.Count
                || locals[body[i + 1].LocalIndex()].LocalType != mode) continue;
            if (draw >= 0 || body[i].blocks.Count != 0 || body[i].labels.Count != 0) return false;
            draw = i;
        }
        return draw >= 0;
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var body = instructions.ToList();
        if (!Sites(body, original, out int site, out int draw)) return body;
        body[draw] = CodeInstruction.Call(typeof(Patch_Hospital_MassCasualty), nameof(EventType));
        body.Insert(draw, CodeInstruction.LoadArgument(1));
        body.InsertRange(site + 1, new[] { CodeInstruction.LoadArgument(1),
            CodeInstruction.Call(typeof(Patch_Hospital_MassCasualty), nameof(Filter)) });
        return body;
    }

    private static int EventType(int first, int end, IncidentParms parms)
    {
        if (Riders.EntryAllowed && !LivingWorldMod.PreparingForRemoval && TownPatients.Active && parms.target is Map map
            && map.GetComponent(HospitalRoster.Component) is { } hospital && !TownPatients.AllowsPlague(hospital)) first++;
        return Rand.Range(first, end);
    }

    internal static List<Faction> Filter(List<Faction> choices, IncidentParms parms)
    {
        if (!Riders.EntryAllowed || LivingWorldMod.PreparingForRemoval || parms.target is not Map map) return choices;
        if (TownPatients.Active && map.GetComponent(HospitalRoster.Component) is { } hospital)
            choices.RemoveAll(f => !TownPatients.AllowsFaction(hospital, f));
        foreach (var lord in map.lordManager.lords)
            if (lord.faction is Faction group && lord.AnyActivePawn && !group.HostileTo(Faction.OfPlayer)
                && Bridge.ContextOf(lord) != null)
                choices.RemoveAll(f => group.HostileTo(f));
        return choices;
    }
}
