using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// People generated for a town are the town's people: a group brought from the town (<see cref="Bridge.Scope"/>) and the defenders of the town's own map
    /// (<see cref="TownMixScope.MapTown"/>) take their xenotypes from the town's mix. This postfix rewrites vanilla's per-call xenotype weight dictionary in
    /// place, keeping its total and cheapest-combatant anchor; Biotech only.
    /// </summary>
    [HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.XenotypesAvailableFor))]
    public static class Patch_PawnGenerator_XenotypesAvailableFor
    {
        /// <summary>The share of the mix's weight the anchor gets.</summary>
        internal const float AnchorShare = 0.001f;
        /// <summary>Dictionaries this patch rewrote, and those that got the anchor (stats and tests; reset with the world).</summary>
        internal static int Applied, Anchored;
        /// <summary>One error per world; tests reset it before their throw case.</summary>
        internal static bool FailureLogged;
        /// <summary>Test seam: throws after the buffer is filled, before the dictionary is cleared.</summary>
        internal static bool TestThrowBeforeClear;

        private static readonly XenotypeDef[] buf = new XenotypeDef[Peoples.MaxEntries + 1];
        private static readonly float[] w = new float[Peoples.MaxEntries + 1];

        static bool Prepare() => ModsConfig.BiotechActive;

        [HarmonyPriority(Priority.Low)]
        internal static void Postfix(PawnKindDef kind, Faction faction, Dictionary<XenotypeDef, float> __result)
        {
            // Pure static reads first: outside both scopes (almost every call) nothing else is touched.
            if (Bridge.Scope == null && TownMixScope.MapTown == null) return;
            if (!Dlc.Xenotypes || Peoples.Seeding || faction == null || kind == null || __result == null) return;
            try
            {
                if (kind.race != ThingDefOf.Human || !kind.useFactionXenotypes || kind.xenotypeSet != null) return;
                CompSettlementLife town = TownMixScope.For(faction);
                List<string> keys = town?.xenoKeys;
                List<float> shares = town?.xenoShares;
                if (keys == null || shares == null || keys.Count != shares.Count) return;
                // Vanilla's total and its cheapest combatant (the first of the lowest factor).
                float total = 0f;
                XenotypeDef cheapest = null;
                foreach (KeyValuePair<XenotypeDef, float> kv in __result)
                {
                    total += kv.Value;
                    if (kv.Value > 0f && kv.Key != null && kv.Key.canGenerateAsCombatant && (cheapest == null || kv.Key.combatPowerFactor < cheapest.combatPowerFactor)) cheapest = kv.Key;
                }
                if (!(total > 0f)) return;
                int n = 0;
                float sum = 0f, minFactor = float.PositiveInfinity;
                bool hasCheapest = false;
                for (int i = 0; i < keys.Count && n < Peoples.MaxEntries; i++)
                {
                    XenotypeDef d = Peoples.Resolve(keys[i]);
                    if (d == null || !d.canGenerateAsCombatant || !(shares[i] > 0f) || !HarCompat.CanUseXenotype(d, kind.race) || !WtlCompat.AllowsXenotype(d, faction)) continue;
                    buf[n] = d;
                    w[n] = shares[i];
                    sum += w[n];
                    n++;
                    if (d.combatPowerFactor < minFactor) minFactor = d.combatPowerFactor;
                    hasCheapest |= d == cheapest;
                }
                if (n == 0) return;
                if (cheapest != null && !hasCheapest && minFactor > cheapest.combatPowerFactor + 1e-4f)
                {
                    buf[n] = cheapest;
                    w[n] = AnchorShare * sum;
                    sum += w[n];
                    n++;
                    Anchored++;
                }
                if (TestThrowBeforeClear) throw new InvalidOperationException("test seam");
                // In place: vanilla reads its own static after the call (the trader path ignores the return value).
                __result.Clear();
                for (int i = 0; i < n; i++) __result[buf[i]] = w[i] / sum * total;
                Applied++;
            }
            catch (Exception e)
            {
                // Before the clear the dictionary is vanilla's; the pawn is generated the vanilla way.
                if (FailureLogged) return;
                FailureLogged = true;
                LWLog.Error($"town xenotype generation: {e}");
            }
        }
    }
}
