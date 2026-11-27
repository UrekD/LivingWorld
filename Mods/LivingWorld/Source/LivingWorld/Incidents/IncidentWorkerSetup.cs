using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;

namespace LivingWorld
{
    internal static class IncidentWorkers
    {
        private sealed class Failure
        {
            internal Type failedConstructor;
            internal bool reported;
        }

        private static readonly ConditionalWeakTable<IncidentDef, Failure> failures = new();
        private static readonly HashSet<string> missing = new();
        private static readonly FieldInfo cache = AccessTools.DeclaredField(typeof(IncidentDef), "workerInt");

        internal static void Swap(IncidentDef def, string name, Type vanilla, Type owned)
        {
            if (def == null)
            {
                if (missing.Add(name)) LWLog.Warning($"{name}: missing incident def; LW dispatch unavailable");
            }
            else if (def.workerClass == vanilla) def.workerClass = owned;
        }

        internal static void Warn(IncidentDef def, string reason)
        {
            var failure = failures.GetOrCreateValue(def);
            if (failure.reported) return;
            failure.reported = true;
            LWLog.Warning($"{def.defName}: {reason}");
        }

        // Ordinary producers can use a foreign worker. Only an owned declaration may be
        // constructed for a readiness check. Neither path replaces the game's cached worker.
        internal static IncidentWorker Read(IncidentDef def)
        {
            if (def == null) return null;
            var declared = def.workerClass;
            failures.TryGetValue(def, out var failure);
            if (failure != null && failure.failedConstructor != declared) failure.failedConstructor = null;
            if (declared == null)
            {
                Warn(def, "missing worker class");
                return null;
            }
            if (failure?.failedConstructor == declared)
                return cache?.GetValue(def) as IncidentWorker;
            try { return def.Worker; }
            catch (Exception e)
            {
                failures.GetOrCreateValue(def).failedConstructor = declared;
                Warn(def, $"{declared.FullName} worker construction failed: {e.GetBaseException().Message}");
                return null;
            }
        }

        internal static IncidentWorker ReadDeferred(IncidentDef def)
        {
            var live = Read(def);
            if (live == null) return null;
            bool owned = live is IncidentWorker_RaidEnemy_LW or IncidentWorker_TraderCaravanArrival_LW or IncidentWorker_VisitorGroup_LW;
            if (live.def == def && (!owned || live.GetType() == def.workerClass)) return live;
            Warn(def, "saved incident worker no longer matches its declaration");
            return null;
        }

        internal static bool Ready(IncidentDef def, Type expected, IncidentWorker receiver = null) => ReadReady(def, expected, receiver) != null;

        internal static IncidentWorker ReadReady(IncidentDef def, Type expected, IncidentWorker receiver = null)
        {
            if (def == null || expected == null) return null;
            if (def.workerClass != expected)
            {
                if (failures.TryGetValue(def, out var failure) && failure.failedConstructor != def.workerClass)
                    failure.failedConstructor = null;
                if (failure?.reported != true) Warn(def, $"expected {expected.Name}, declared {def.workerClass?.Name ?? "(missing)"}; live worker unobserved");
                return null;
            }
            var live = Read(def);
            if (live?.GetType() == expected && live.def == def && def.workerClass == expected
                && (receiver == null || ReferenceEquals(receiver, live))) return live;
            if (!failures.TryGetValue(def, out var prior) || !prior.reported) Warn(def, $"expected {expected.Name}, live {live?.GetType().Name ?? "(missing)"}; LW worker unavailable");
            return null;
        }
    }
}
