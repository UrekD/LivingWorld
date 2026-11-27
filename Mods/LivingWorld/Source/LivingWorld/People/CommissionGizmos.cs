using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>A merchant standing on the colony map with an open order gets the command to sell the goods of it on the spot (never throws: injected arguments may be null).</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class Patch_Pawn_GetGizmos_Commission
    {
        public static void Postfix(Pawn __instance, ref IEnumerable<Gizmo> __result)
        {
            try
            {
                // Cheap first: most pawns are no merchant with an open order and are left as they are.
                if (__result == null || __instance?.Faction is not Faction { def: not null } faction || faction.IsPlayer || !Commissions.HasOpenOrder(__instance)) return;
                if (__result is CommissionGizmos existing && existing.Pawn == __instance) return;
                __result = new CommissionGizmos(__result, __instance);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("commission gizmos: " + e, 0x4c57b004);
            }
        }

        private sealed class CommissionGizmos : IEnumerable<Gizmo>
        {
            private readonly IEnumerable<Gizmo> original;
            internal readonly Pawn Pawn;

            internal CommissionGizmos(IEnumerable<Gizmo> original, Pawn pawn)
            {
                this.original = original;
                Pawn = pawn;
            }

            public IEnumerator<Gizmo> GetEnumerator()
            {
                // The command may be there already: another wrapper (the purchase patch's) around an earlier wrapping of this one, replayed.
                bool has = false;
                foreach (Gizmo gizmo in original)
                {
                    has |= gizmo is Commissions.SellOrderCommand;
                    yield return gizmo;
                }
                if (!has && Commissions.SellCommandSafe(Pawn) is Gizmo command) yield return command;
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
