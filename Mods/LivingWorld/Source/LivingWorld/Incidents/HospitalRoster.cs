using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace LivingWorld;

// Hospital keeps dismissed patients on its books until they cross the map edge.
// Mirror the keys, including those still in pods, without consulting maps in GenHostility.
internal static class HospitalRoster
{
    private static readonly HashSet<int> patients = new();
    // Reject both ends of a hostile pair with one mask check. IDs can share
    // the same low bits, so confirm possible matches against the exact set.
    private static ulong occupied;
    private static ulong Bit(int id) => 1UL << (id & 63);
    private static FieldInfo roster;
    internal static Type Component => roster?.DeclaringType;

    internal static void Init(Harmony harmony, Func<string, Type> resolve)
    {
        Clear();
        roster = null;
        Type type = resolve("Hospital.HospitalMapComponent");
        if (type?.GetField("Patients") is not { } field || !typeof(IDictionary).IsAssignableFrom(field.FieldType)
            || type.GetMethod("PatientArrived") is not { } arrive || type.GetMethod("PatientLeftTheMap") is not { } leave
            || type.GetMethod("StopBeingPatient") is not { } stop || type.GetMethod("RemoveLostPatients",
                BindingFlags.NonPublic | BindingFlags.Instance) is not { } sweep) return;
        roster = field;
        HarmonyMethod Hook(string name) => new(typeof(HospitalRoster), name);
        harmony.Patch(arrive, postfix: Hook(nameof(Add)));
        harmony.Patch(leave, postfix: Hook(nameof(Remove)));
        harmony.Patch(stop, postfix: Hook(nameof(Remove)));
        harmony.Patch(sweep, postfix: Hook(nameof(Refresh)));
        harmony.Patch(AccessTools.Method(typeof(GenHostility), nameof(GenHostility.HostileTo), new[] { typeof(Thing), typeof(Thing) }),
            postfix: Hook(nameof(Pair)));
        harmony.Patch(AccessTools.Method(typeof(GenHostility), nameof(GenHostility.HostileTo), new[] { typeof(Thing), typeof(Faction) }),
            postfix: Hook(nameof(AgainstFaction)));
        harmony.Patch(AccessTools.Method(typeof(NeutralGroupIncidentUtility), nameof(NeutralGroupIncidentUtility.AnyBlockingHostileLord)),
            transpiler: Hook(nameof(CheckGroups)));
    }

    internal static IDictionary Entries(object hospital) => roster.GetValue(hospital) as IDictionary;

    internal static bool IsPatient(Pawn pawn) => patients.Contains(pawn.thingIDNumber);

    internal static void Clear()
    {
        patients.Clear();
        occupied = 0;
    }

    internal static void Refresh()
    {
        Clear();
        if (LivingWorldComponent.Instance is not { preparedForRemoval: false } world) return;
        if (roster != null)
            foreach (Map map in Find.Maps)
                if (map.GetComponent(Component) is { } hospital && Entries(hospital) is { } entries)
                    foreach (Pawn pawn in entries.Keys) Add(pawn);
        // Lost patients and loads without Hospital have no departure callback.
        for (int i = world.townPatients.Count - 1; i >= 0; i--)
        {
            int id = world.townPatients[i].pawnId;
            if (TownPatients.Active && patients.Contains(id)) continue;
            world.townPatients.RemoveAt(i);
            world.exposedGroups.RemoveAll(c => c.sickVisitors?.Contains(id) == true);
        }
    }

    private static void Add(Pawn __0)
    {
        if (__0 != null && LivingWorldComponent.Instance is { preparedForRemoval: false } && patients.Add(__0.thingIDNumber))
            occupied |= Bit(__0.thingIDNumber);
    }

    private static void Remove(Pawn __0)
    {
        if (__0 == null || !patients.Remove(__0.thingIDNumber)) return;
        occupied = 0;
        foreach (int id in patients) occupied |= Bit(id);
        TownPatients.Finish(__0, died: false);
    }

    private static bool PrisonerOrEscaping(Thing thing) =>
        thing is Pawn pawn && (pawn.IsPrisoner || PrisonBreakUtility.IsPrisonBreaking(pawn));

    private static void Pair(Thing a, Thing b, ref bool __result)
    {
        if (!__result || occupied == 0) return;
        ulong hits = occupied & (Bit(a.thingIDNumber) | Bit(b.thingIDNumber));
        if (hits == 0 || PrisonerOrEscaping(a) || PrisonerOrEscaping(b)) return;
        // The game's check against the player includes forced hostility (manhunters).
        if ((hits & Bit(a.thingIDNumber)) != 0 && a is Pawn first && patients.Contains(first.thingIDNumber))
            __result = first.InAggroMentalState || b.HostileTo(Faction.OfPlayer);
        else if ((hits & Bit(b.thingIDNumber)) != 0 && b is Pawn second && patients.Contains(second.thingIDNumber))
            __result = second.InAggroMentalState || a.HostileTo(Faction.OfPlayer);
    }

    private static void AgainstFaction(Thing t, Faction fac, ref bool __result)
    {
        if (__result && occupied != 0 && t is Pawn pawn && patients.Contains(pawn.thingIDNumber) && !PrisonerOrEscaping(pawn) && !pawn.InAggroMentalState
            && !fac.HostileTo(Faction.OfPlayer)) __result = false;
    }

    // Keep vanilla's other conditions and the same choice of blocker in the letter.
    private static IEnumerable<CodeInstruction> CheckGroups(IEnumerable<CodeInstruction> instructions)
    {
        var active = AccessTools.PropertyGetter(typeof(Lord), nameof(Lord.AnyActivePawn));
        foreach (var instruction in instructions)
            yield return instruction.Calls(active)
                ? CodeInstruction.Call(typeof(HospitalRoster), nameof(HasBlocker)).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction)
                : instruction;
    }

    internal static bool HasBlocker(Lord lord)
    {
        if (patients.Count == 0) return lord.AnyActivePawn;
        foreach (Pawn pawn in lord.ownedPawns)
            if (pawn.mindState?.Active == true && !patients.Contains(pawn.thingIDNumber)) return true;
        return false;
    }
}
