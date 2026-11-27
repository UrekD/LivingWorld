using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    internal static class CaravanOptionsCompat
    {
        private const string PackageId = "zal.caravanoptions";
        private const string PatchOwner = "rimworld.torann.CaravanOptions";
        private const BindingFlags StaticFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        internal enum State : byte { Absent, Supported, Unavailable }

        internal readonly record struct Snapshot(State Status, float Speed, float Dirt, float Stone, float Asphalt, float Highway, float Glitter);

        internal static readonly Snapshot Absent = new Snapshot(State.Absent, 1f, 0f, 0f, 0f, 0f, 0f);
        private static readonly Snapshot Unavailable = Absent with { Status = State.Unavailable };
        private static Snapshot fallback = Unavailable;
        private static bool bound, warnedUnavailable, warnedCall;
        private static string bindingFault;
        private static Func<object> getSettings;
        private static Func<object, float> speed, dirt, stone, asphalt, highway, glitter;

        internal static void Bind()
        {
            if (bound || !StaticConstructorOnStartupUtility.coreStaticAssetsLoaded) return;
            bound = true;
            ModContentPack pack = LoadedModManager.RunningMods.FirstOrDefault(m => string.Equals(m.PackageIdPlayerFacing, PackageId, StringComparison.OrdinalIgnoreCase));
            if (pack == null)
            {
                fallback = Absent;
                return;
            }

            try
            {
                Assembly assembly = pack.assemblies?.loadedAssemblies?.SingleOrDefault(a => a.GetName().Name == "CaravanOptions");
                Type settingsType = assembly?.GetType("CaravanOptions.CaravanOptionsModSettings");
                FieldInfo settings = assembly?.GetType("CaravanOptions.Controller")?.GetField("Settings", StaticFields);
                if (settingsType == null || !settingsType.IsClass || settingsType.Assembly != assembly ||
                    settings == null || settings.DeclaringType.Assembly != assembly || settings.FieldType != settingsType)
                    throw new InvalidOperationException("the settings field has an unexpected type");

                MethodInfo estimator = AccessTools.DeclaredMethod(typeof(CaravanArrivalTimeEstimator), nameof(CaravanArrivalTimeEstimator.EstimatedTicksToArrive),
                    new[] { typeof(PlanetTile), typeof(PlanetTile), typeof(WorldPath), typeof(float), typeof(int), typeof(int) });
                MethodInfo roads = AccessTools.DeclaredMethod(typeof(WorldGrid), nameof(WorldGrid.GetRoadMovementDifficultyMultiplier),
                    new[] { typeof(PlanetTile), typeof(PlanetTile), typeof(StringBuilder) });
                RequirePostfix(assembly, estimator, "EstimatedTicksToArrive_Base_Patch", typeof(int).MakeByRefType());
                RequirePostfix(assembly, roads, "GetRoadMovementMultiplierFast_Postfix_Patch",
                    typeof(WorldGrid), typeof(PlanetTile), typeof(PlanetTile), typeof(float).MakeByRefType(), typeof(StringBuilder));

                speed = FloatGetter(settingsType, "caravanSpeedMultiplier");
                dirt = FloatGetter(settingsType, "dirtPathCost");
                stone = FloatGetter(settingsType, "stoneRoadCost");
                asphalt = FloatGetter(settingsType, "asphaltRoadCost");
                highway = FloatGetter(settingsType, "asphaltHighwayCost");
                glitter = FloatGetter(settingsType, "glitterRoadCost");
                getSettings = Expression.Lambda<Func<object>>(Expression.Convert(Expression.Field(null, settings), typeof(object))).Compile();
            }
            catch (Exception e)
            {
                bindingFault = e.Message;
            }
        }

        private static void RequirePostfix(Assembly assembly, MethodInfo target, string patchClass, params Type[] parameters)
        {
            Type type = assembly.GetType("CaravanOptions.Main+" + patchClass);
            MethodInfo method = type?.GetMethod("Postfix", StaticFields, null, parameters, null);
            if (target == null || method == null || method.DeclaringType.Assembly != assembly || method.ReturnType != typeof(void) ||
                Harmony.GetPatchInfo(target)?.Postfixes.Any(p => p.owner == PatchOwner && p.PatchMethod == method) != true)
                throw new InvalidOperationException("the expected postfix is missing from " + patchClass);
        }

        private static Func<object, float> FloatGetter(Type type, string name)
        {
            FieldInfo field = type.GetField(name, InstanceFields);
            if (field?.FieldType != typeof(float)) throw new InvalidOperationException("missing float field " + name);
            ParameterExpression settings = Expression.Parameter(typeof(object));
            return Expression.Lambda<Func<object, float>>(Expression.Field(Expression.Convert(settings, type), field), settings).Compile();
        }

        internal static Snapshot Read()
        {
            if (getSettings == null) return fallback;
            object settings = getSettings();
            if (settings == null) return Unavailable;

            var value = new Snapshot(State.Supported, speed(settings), dirt(settings), stone(settings), asphalt(settings), highway(settings), glitter(settings));
            return value.Speed >= 0.1f && value.Speed <= 100f && RoadCost(value.Dirt) && RoadCost(value.Stone) &&
                RoadCost(value.Asphalt) && RoadCost(value.Highway) && RoadCost(value.Glitter) ? value : Unavailable;
        }

        // The range checks also reject NaN and either infinity.
        private static bool RoadCost(float value) => value >= 0.01f && value <= 1f;

        internal static void WarnUnavailable(Snapshot value)
        {
            if (!bound || warnedUnavailable || value.Status != State.Unavailable) return;
            warnedUnavailable = true;
            Log.Warning("[LivingWorld] Markets is using approximate travel times for CaravanOptions. " +
                (bindingFault ?? "The live settings are missing or outside the supported ranges."));
        }

        internal static void WarnCall(string operation, Exception error)
        {
            if (warnedCall) return;
            warnedCall = true;
            Log.Warning($"[LivingWorld] Markets could not {operation} with CaravanOptions active: {error.GetType().Name}: {error.Message}");
        }
    }
}
