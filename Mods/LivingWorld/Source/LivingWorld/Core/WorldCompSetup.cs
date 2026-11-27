using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    // The same foreign caravan can be examined by two injectors. Warn once for the
    // def, but track successful setup separately for each capability.
    internal sealed class WorldCompSetup
    {
        private static readonly ConditionalWeakTable<WorldObjectDef, object> reported = new();
        private static readonly object marker = new();
        private readonly ConditionalWeakTable<WorldObjectDef, object> installed = new();
        private readonly Type objectType, compType;
        private readonly Func<WorldObjectDef, bool> prepare;

        internal WorldCompSetup(Type objectType, Type compType, Func<WorldObjectDef, bool> prepare = null)
        {
            this.objectType = objectType;
            this.compType = compType;
            this.prepare = prepare;
        }

        internal bool Ready(WorldObjectDef def) => def != null && installed.TryGetValue(def, out _);

        internal static void Warn(WorldObjectDef def, string reason)
        {
            if (reported.TryAdd(def, marker)) LWLog.Warning($"{def.defName}: {reason}");
        }

        private static bool ValidComps(WorldObjectDef def)
        {
            if (def.comps == null) return true;
            foreach (var props in def.comps)
            {
                Type type = props?.compClass;
                if (type != null && typeof(WorldObjectComp).IsAssignableFrom(type) && !type.IsAbstract
                    && !type.ContainsGenericParameters && type.GetConstructor(Type.EmptyTypes) != null) continue;
                Warn(def, $"invalid world object comp class {type?.FullName ?? "(missing)"}; skipped LW comp setup");
                return false;
            }
            return true;
        }

        internal void Inject(IEnumerable<WorldObjectDef> defs)
        {
            int added = 0;
            foreach (WorldObjectDef def in defs)
            {
                if (def == null || !objectType.IsAssignableFrom(def.worldObjectClass)) continue;
                installed.Remove(def);
                try
                {
                    if (!ValidComps(def) || prepare?.Invoke(def) == false) continue;
                    def.comps ??= new List<WorldObjectCompProperties>();
                    if (!def.comps.Exists(p => p.compClass == compType))
                    {
                        def.comps.Add(new WorldObjectCompProperties { compClass = compType });
                        added++;
                    }
                    installed.Add(def, marker);
                }
                catch (Exception e)
                {
                    Warn(def, $"{compType.Name} setup failed: {e.GetBaseException().Message}");
                }
            }
            LWLog.Message($"{compType.Name} attached to {added} world object defs");
        }
    }
}
