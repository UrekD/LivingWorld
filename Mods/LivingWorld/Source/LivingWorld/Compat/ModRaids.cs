using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>Only these two workers can be held to a draw and safely retried before spawning. Other raids keep their own timing.</summary>
    internal static class ModRaids
    {
        private sealed record Run(IncidentWorker Worker, IncidentParms Parms, Faction Draw, RaidRefusal Reason, PawnsArrivalModeDef WayIn = null);
        [ThreadStatic] private static Run current;

        internal static bool Handles(IncidentWorker worker) => MercenariesCompat.Handles(worker) || PillageCompat.Handles(worker);

        private static bool Known(string name) => name is MercenariesCompat.RaidName or PillageCompat.RaidName;

        // A saved band whose incident disappeared or changed must turn back without running an unknown raid.
        internal static bool Gone(string name) => Known(name) && DefDatabase<IncidentDef>.GetNamedSilentFail(name) == null;
        internal static bool Changed(IncidentWorker worker) => Known(worker.def?.defName) && (!Handles(worker) || worker.def.workerClass != worker.GetType());

        internal static bool CanSend(Faction f, IncidentParms parms) => f != null && CeCompat.CanRaid(f)
            && (parms.forced || parms.quest != null || LivingWorldComponent.Instance?.TributeTruce(f) != true);

        internal static Faction Held(IncidentWorker worker, IncidentParms parms) =>
            current?.Worker == worker && current?.Parms == parms ? current.Draw : null;

        /// <summary>The way in that was drawn with the people.</summary>
        internal static PawnsArrivalModeDef WayIn(IncidentWorker worker, IncidentParms parms) =>
            current?.Worker == worker && current?.Parms == parms ? current.WayIn : null;

        internal static void Patch(Harmony harmony, MethodInfo raid) =>
            harmony.Patch(raid, prefix: new HarmonyMethod(typeof(ModRaids), nameof(Prefix)),
                postfix: new HarmonyMethod(typeof(ModRaids), nameof(Postfix)), finalizer: new HarmonyMethod(typeof(ModRaids), nameof(Finalizer)));

        // By position: the two mods need not name their parameters alike. A nested raid must get its own draw and reason.
        private static bool Prefix(IncidentWorker_RaidEnemy __instance, IncidentParms __0, ref bool __result, out object __state)
        {
            __state = current;
            current = null;
            if (!Handles(__instance)) return true;
            IncidentParms parms = __0;
            if (Bridge.BypassesDispatch(__instance, parms))
            {
                current = new Run(__instance, parms, parms.faction, RaidRefusal.None, parms.raidArrivalMode);
                return true;
            }
            if (!Bridge.MayMarch(parms))
            {
                current = new Run(__instance, parms, null, UnmarchedRaids.Refusal);
                return true;
            }
            bool hired = MercenariesCompat.Handles(__instance);
            if (hired)
            {
                if (!MercenariesCompat.Draw(__instance, parms))
                {
                    current = new Run(__instance, parms, null, RaidRefusal.OtherIncident);
                    return true;
                }
            }
            else if (!PillageCompat.Draw(__instance, parms))
            {
                __result = false;
                return false;
            }
            // Pillagers are the town's own people: its warlord can lead them, or one of them can become its warlord.
            if (hired ? Bridge.TryDispatchHiredRaid(__instance.def, parms) : Bridge.TryDispatchRaid(__instance.def, parms))
            {
                __result = true;
                return false;
            }
            current = new Run(__instance, parms, parms.faction, UnmarchedRaids.Refusal, parms.raidArrivalMode);
            return true;
        }

        private static void Postfix(IncidentWorker __instance, IncidentParms __0, bool __result)
        {
            if (__result && current?.Worker == __instance && current.Parms == __0 && current.Reason != RaidRefusal.None)
                UnmarchedRaids.Report(__instance, __0, current.Reason);
        }

        internal static void Letter(IncidentWorker __instance, IncidentParms __0, ref string __result)
        {
            if (current?.Worker == __instance && current.Parms == __0 && UnmarchedRaids.Sentence(__0, current.Reason) is { } sentence)
                __result += "\n\n" + sentence;
        }

        private static void Finalizer(object __state) => current = (Run)__state;
    }
}
