using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>VFE Medieval 2 chooses a hostile clan and sets points from current threat even when supplied both.
    /// Ask its own resolvers at departure, then keep the result while its worker makes the raid, letter and burn-and-steal lord.</summary>
    internal static class PillageCompat
    {
        internal const string PackageId = "oskarpotocki.vfe.medieval2";
        internal const string RaidName = "VFEM_PillageRaid";
        private static Type workerType;
        private static MethodInfo points, faction;

        internal static bool Active => workerType != null;
        internal static bool Handles(IncidentWorker worker) => Active && worker?.GetType() == workerType && worker.def?.defName == RaidName;

        internal static void Init(Harmony harmony)
        {
            if (ModLister.GetActiveModWithIdentifier(PackageId, ignorePostfix: true) == null) return;
            Type worker = AccessTools.TypeByName("VFEMedieval.IncidentWorker_PillageRaid");
            MethodInfo raid = Resolve(worker, out points, out faction, out MethodInfo text);
            if (raid == null || DefDatabase<IncidentDef>.GetNamedSilentFail(RaidName)?.workerClass != worker)
            {
                LWLog.Warning("VFE Medieval 2's pillage raid has changed; it comes at once as that mod makes it");
                return;
            }
            harmony.Patch(points, prefix: new HarmonyMethod(typeof(PillageCompat), nameof(Prefix_Points)));
            harmony.Patch(faction, prefix: new HarmonyMethod(typeof(PillageCompat), nameof(Prefix_Faction)),
                postfix: new HarmonyMethod(typeof(PillageCompat), nameof(Postfix_Faction)));
            harmony.Patch(text, postfix: new HarmonyMethod(typeof(ModRaids), nameof(ModRaids.Letter)));
            ModRaids.Patch(harmony, raid);
            workerType = worker;
            LWLog.Message("VFE Medieval 2 detected: pillagers march from a town of their clan");
        }

        internal static MethodInfo Resolve(Type worker, out MethodInfo strength, out MethodInfo clan, out MethodInfo text)
        {
            strength = clan = text = null;
            if (worker == null || !typeof(IncidentWorker_RaidEnemy).IsAssignableFrom(worker)) return null;
            MethodInfo Override(string name, Type result, params Type[] args)
            {
                MethodInfo m = AccessTools.DeclaredMethod(worker, name, args);
                return m?.ReturnType == result && m.GetBaseDefinition().DeclaringType != worker ? m : null;
            }
            Type p = typeof(IncidentParms);
            strength = Override("ResolveRaidPoints", typeof(void), p);
            clan = Override("TryResolveRaidFaction", typeof(bool), p);
            text = Override("GetLetterText", typeof(string), p, typeof(List<Pawn>));
            if (strength == null || clan == null || text == null || Override("ResolveRaidStrategy", typeof(void), p, typeof(PawnGroupKindDef)) == null
                || Override("ResolveRaidArriveMode", typeof(void), p) == null) return null;
            return Override("TryExecuteWorker", typeof(bool), p);
        }

        internal static bool Draw(IncidentWorker_RaidEnemy worker, IncidentParms parms)
        {
            object[] args = { parms };
            points.Invoke(worker, args);
            if (!(bool)faction.Invoke(worker, args) || !parms.faction.HostileTo(Faction.OfPlayer)) return false;
            worker.ResolveRaidStrategy(parms, PawnGroupKindDefOf.Combat);
            worker.ResolveRaidArriveMode(parms);
            return true;
        }

        private static bool Prefix_Points(IncidentWorker __instance, IncidentParms __0) => ModRaids.Held(__instance, __0) == null;

        private static bool Prefix_Faction(IncidentWorker __instance, IncidentParms __0, ref bool __result)
        {
            if (ModRaids.Held(__instance, __0) is not Faction clan) return true;
            __0.faction = clan;
            __result = true;
            return false;
        }

        private static void Postfix_Faction(IncidentWorker __instance, IncidentParms __0, ref bool __result)
        {
            if (__result && Handles(__instance)) __result = ModRaids.CanSend(__0.faction, __0);
        }
    }
}
