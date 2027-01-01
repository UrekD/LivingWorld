using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace LivingWorld;

// Eternal Pawns can recall a veteran before vanilla checks whether a world pawn may be reused.
internal static class EternalPawnsCompat
{
    internal const string PackageId = "helldan.eternalpawns";
    internal const string Manager = "FinitePopulationVeterans.WorldPopulationManager";
    internal static bool Active { get; private set; }

    internal static void Init(Harmony harmony)
    {
        if (ModLister.GetActiveModWithIdentifier(PackageId, ignorePostfix: true) == null) return;
        Active = TryPatch(harmony, AccessTools.TypeByName(Manager));
        if (!Active) LWLog.Warning("Eternal Pawns has changed. Its veteran recall or yearly deaths may affect people kept by Living World.");
    }

    internal static bool TryPatch(Harmony harmony, Type manager)
    {
        if (manager == null) return false;
        bool Filter(string name, params Type[] signature)
        {
            MethodInfo method = ExactMethod.Find(manager, name, signature);
            if (method?.ReturnType != typeof(bool)) return false;
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(EternalPawnsCompat), nameof(Exclude)));
            return true;
        }

        // Both checks can protect dispatch independently of changes in the yearly loop.
        bool available = Filter("IsPawnAvailableForDispatch", typeof(Pawn));
        bool matches = Filter("PawnMatchesRequest", typeof(Pawn), typeof(PawnGenerationRequest));
        MethodInfo year = ExactMethod.Find(manager, "ProcessYearlyVeteranAging");
        if (year?.ReturnType != typeof(void)
            || PatchProcessor.GetCurrentInstructions(year).Count(i => i.Calls(Spawned)) != 1) return false;
        harmony.Patch(year, transpiler: new HarmonyMethod(typeof(EternalPawnsCompat), nameof(Yearly)));
        return available && matches;
    }

    private static bool Reserved(Pawn pawn) => pawn != null && LivingWorldComponent.Instance != null
        && (Figures.ShouldKeep(pawn) || pawn.Faction?.leader == pawn || pawn.holdingOwner?.Owner is WorldParty
            || Homeward.TripOf(pawn) != null || Wards.IsGuest(pawn) || pawn.IsPrisonerOfColony || Prisoners.RecordOf(pawn) != null
            || Taken.Of(pawn) != null || Invitations.InKidnapCustody(pawn));

    private static void Exclude(Pawn __0, ref bool __result)
    {
        if (__result && Reserved(__0)) __result = false;
    }

    // The yearly pass skips spawned pawns before it changes health, records deaths, clears relations or removes
    // veterans. Extend just that check. The pool, mission flags and the game's own death handling stay untouched.
    private static readonly MethodInfo Spawned = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Spawned));

    private static bool SkipYear(Thing thing) => thing.Spawned || thing is Pawn pawn && Reserved(pawn);

    private static IEnumerable<CodeInstruction> Yearly(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        int site = body.FindIndex(i => i.Calls(Spawned));
        if (site >= 0 && site == body.FindLastIndex(i => i.Calls(Spawned)))
        {
            body[site].opcode = OpCodes.Call;
            body[site].operand = AccessTools.DeclaredMethod(typeof(EternalPawnsCompat), nameof(SkipYear));
        }
        return body;
    }
}
