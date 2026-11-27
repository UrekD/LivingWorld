using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// People generated for a town are the town's people (specs/dlc-d4-exec.md): a group a war band, a trade caravan or a visit brings from the town
    /// (<see cref="Bridge.Scope"/>) and the defenders of the town's own map (<see cref="TownMixScope.MapTown"/>) take their xenotypes from the town's mix.
    /// Vanilla builds a dictionary of xenotype weights per call (<c>PawnGenerator.XenotypesAvailableFor</c>: the faction's set, the ideo's memes, the kind's own
    /// set, a baseliner remainder), then weighs the options of a group maker by it and picks a pawn's xenotype from it. This postfix rewrites that dictionary in
    /// place for a town in scope: the same total (a group maker mixing kinds keeps each kind's weight against the others), the split between peoples the town's.
    /// Only human kinds that take the faction's xenotypes and have no set of their own are rewritten; the peoples that are no combatant are left out; a
    /// mix with no usable people leaves vanilla's dictionary. The cost anchor keeps vanilla's cheapest combatant available (at a thousandth) when the mix has
    /// none as cheap, so the minimum points of a group, which the raid clamp and the town maps work out without the town, never exceed what generation can
    /// make (an empty group maker list is a vanilla error). It reads the town's existing mix and never seeds one. Biotech only (the patch does not exist without it).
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
