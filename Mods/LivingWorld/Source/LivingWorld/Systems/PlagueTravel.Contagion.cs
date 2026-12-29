using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld;

internal static partial class PlagueTravel
{
    internal static string ContagionPrefix = ModsConfig.IsActive("cheatereater.contagion") ? "Contagion." : null;
    internal static bool UsesContagion => ContagionPrefix != null;

    // Contagion treats ApplyToPawns as a trait event. Use its arrival carriers
    // instead, after its own incident postfix has had a chance to seed the group.
    private static void BringPlague(Lord lord)
    {
        try
        {
            var cache = AccessTools.TypeByName(ContagionPrefix + "DiseaseProfileCache");
            var disease = AccessTools.TypeByName(ContagionPrefix + "ContagionDiseaseUtility");
            var arrivals = AccessTools.TypeByName(ContagionPrefix + "ContagionSeedingExecutionUtility");
            var args = new object[] { HediffDefOf.Plague, null };
            if (cache?.GetMethod("TryGetResolvedProfile")?.Invoke(null, args) is not true || args[1] == null) return;
            object profile = args[1];
            var variant = profile.GetType().GetMethod("ResolveHediffForPawn");
            var carries = disease?.GetMethod("HasDiseaseOrIncubation");
            var eligible = arrivals?.GetMethod("IsEligiblePawn");
            var seed = arrivals?.GetMethod("TrySeedArrivalCarrier");
            if (variant == null || carries == null || eligible == null || seed == null) return;

            var group = lord.ownedPawns.Where(p => p.Spawned && !p.Dead && p.Map == lord.Map).ToList();
            // A pack animal with the animal variant also counts for the whole party.
            foreach (Pawn pawn in group)
            {
                object def = variant.Invoke(profile, new object[] { pawn });
                if (carries.Invoke(null, new object[] { pawn, def }) is true) return;
            }

            bool Eligible(Pawn p) => eligible.Invoke(null, new object[] { p, profile, lord.Map, null }) is true;
            var visitors = group.Where(p => p.RaceProps.Humanlike && !p.IsColonist && p.kindDef != PawnKindDefOf.Slave
                && Eligible(p)).ToList();
            int count = Mathf.Max(1, Mathf.RoundToInt(visitors.Count / 3f));
            int seeded = 0;
            foreach (Pawn pawn in visitors.InRandomOrder())
            {
                // Each new case can fill the group's remaining allowance.
                if (seeded > 0 && !Eligible(pawn)) continue;
                // The same chance of mild symptoms as Contagion 1.04's neutral arrivals.
                if (seed.Invoke(null, new object[] { pawn, profile, 0.30f, null }) is true && ++seeded == count) break;
            }
        }
        catch (System.Exception e)
        {
            // A changed API must never send the same group through a second disease roll.
            Log.WarningOnce($"[LivingWorld] Could not give arriving travellers plague through Contagion: {e}", 0x4c57c017);
        }
    }
}
