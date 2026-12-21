using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Geological Landforms keeps incident workers away by exact type, and our workers are subclasses of vanilla's, so
    /// CanHaveIncidentNow is handed the vanilla twin of our workers — a landform that keeps traders away keeps ours away too.
    /// </summary>
    public static class LandformsCompat
    {
        public const string PackageId = "m00nl1ght.geologicallandforms";

        private static bool? active;
        private static string missing;
        private static MethodBase canHaveIncidentNow;
        private static readonly Dictionary<(Type, IncidentDef), IncidentWorker> twins = new Dictionary<(Type, IncidentDef), IncidentWorker>();

        public static bool Expected => ModsConfig.IsActive(PackageId);

        /// <summary>Active and the patched member resolved (cached).</summary>
        public static bool Active => active ??= Resolve();

        /// <summary>The members that did not resolve; null when all did or the mod is not active.</summary>
        internal static string Missing
        {
            get
            {
                _ = Active;
                return missing;
            }
        }

        internal static MethodBase CanHaveIncidentNowMethod => Active ? canHaveIncidentNow : null;

        private static bool Resolve()
        {
            missing = null;
            if (!Expected) return false;
            Type node = AccessTools.TypeByName("GeologicalLandforms.GraphEditor.NodeUIMapIncidents");
            canHaveIncidentNow = node == null ? null : AccessTools.DeclaredMethod(node, "CanHaveIncidentNow", new[] { typeof(IncidentWorker) });
            // The patch binds the parameter by name; an upstream rename would make it throw while the adapter read as ready.
            if (canHaveIncidentNow != null && canHaveIncidentNow.GetParameters()[0].Name != "worker") canHaveIncidentNow = null;
            if (canHaveIncidentNow != null) return true;
            missing = node == null ? "GeologicalLandforms.GraphEditor.NodeUIMapIncidents" : "NodeUIMapIncidents.CanHaveIncidentNow(IncidentWorker worker)";
            LWLog.Warning("Geological Landforms is active but " + missing + " was not found; landforms will not keep our traders and visitors away");
            return false;
        }

        /// <summary>The first ancestor not declared in this assembly (the type itself when it is not ours).</summary>
        internal static Type TwinType(Type t)
        {
            Assembly ours = typeof(LandformsCompat).Assembly;
            while (t != null && t.Assembly == ours) t = t.BaseType;
            return t;
        }

        /// <summary>The worker itself when its type is not ours; otherwise a worker of its first non-LW ancestor with the same def (cached per type and def).</summary>
        internal static IncidentWorker VanillaTwin(IncidentWorker w)
        {
            if (w == null || w.GetType().Assembly != typeof(LandformsCompat).Assembly) return w;
            (Type, IncidentDef) key = (w.GetType(), w.def);
            if (twins.TryGetValue(key, out IncidentWorker twin)) return twin;
            try
            {
                Type type = TwinType(w.GetType());
                twin = type == null || type.IsAbstract ? null : (IncidentWorker)Activator.CreateInstance(type);
                if (twin != null) twin.def = w.def;
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce($"Geological Landforms: no vanilla twin for {w.GetType().Name}: {e.Message}", w.GetType().Name.GetHashCode());
            }
            twins[key] = twin ?? w;
            return twins[key];
        }
    }

    [HarmonyPatch]
    public static class Patch_GL_CanHaveIncidentNow
    {
        public static bool Prepare() => LandformsCompat.Active;

        public static MethodBase TargetMethod() => LandformsCompat.CanHaveIncidentNowMethod;

        public static void Prefix(ref IncidentWorker worker) => worker = LandformsCompat.VanillaTwin(worker);
    }
}
