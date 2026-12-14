using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace LivingWorld
{
    // Applies every [HarmonyPatch] class in this assembly once the game has loaded its defs.
    [StaticConstructorOnStartup]
    public static class LivingWorldStartup
    {
        public const string HarmonyId = "UrekD.LivingWorld";
        public static int PatchFailures;

        static LivingWorldStartup()
        {
            Step("commodity registry", () =>
            {
                Commodities.Init();
                RefreshSimulationReady();
                if (!SimulationReady) LWLog.Warning("world simulation unavailable: required tuning, commodity or settlement tier defs are missing");
            });
            Step("party defs", PartyBudget.VerifyDefs);
            Step("settlement comps", SettlementCompInjector.Inject);
            Step("road comps", RoadCompInjector.Inject);
            Step("siege comps", SiegeCompInjector.Inject);
            Step("storyteller worker declarations", Bridge.SwapWorkers);
            Step("aid worker declaration", MilitaryAid.SwapWorker);
            var harmony = new Harmony(HarmonyId);
            Type[] types = PatchTypes();
            RuntimeCompatProbe.RegisterWithRuntimeTrace(LivingWorldMod.Stored.runtimeCompatProbe, types, () =>
            {
                PatchAllSafely(harmony, types);
                Step("military aid hooks", () => MilitaryAid.CheckPatched(harmony));
                Step("requested trader hooks", () => RequestedTraders.CheckPatched(harmony));
                Step("Hospitality adapter", () => HospitalityCompat.Init(harmony));
                Step("storyteller workers", Bridge.VerifyWorkers);
                Step("aid worker", MilitaryAid.VerifyWorker);
                // The player's performance log (setting): times our systems and known heavy mods, one CSV line per day.
                if (LivingWorldMod.Stored.perfLog)
                    Step("performance log", () => PerfLog.Enable(PerfLog.DefaultTargets, toFile: true, warnMissing: false));
            }, RuntimeCompatProbe.Prepare, RuntimeCompatProbe.Install);
            Testing.AutoTest.CheckCommandLine();
            if (Testing.AutoTest.Active && Testing.AutoTest.Plan is "courier-census" or "courier") Testing.CourierChecks.Register();
            else if (Testing.AutoTest.Active)
            {
                Testing.WorldChecks.Register();
                if (!Testing.SplitChecks.Isolated) Testing.BridgeChecks.Register();
                Testing.CompatChecks.Register();
                Testing.DiplomacyChecks.Register();
                Testing.PrisonerChecks.Register();
                Testing.LifeChecks.Register();
                Testing.AgesChecks.Register();
                Testing.HistoryLimitChecks.Register();
                Testing.LegendViewChecks.Register(); // before LegendChecks: its reload step takes the records its cases added out of the list, and the view's round trip compares with them in
                Testing.LegendChecks.Register();
                Testing.RoadChecks.Register();
                Testing.FaithChecks.Register();
                Testing.XenoChecks.Register();
                Testing.DlcInertChecks.Register();
                Testing.TributaryChecks.RegisterTributaries();
                Testing.AgencyChecks.Register();
                Testing.CommissionChecks.Register();
                Testing.KnownVoicesChecks.Register();
                Testing.AgencyCampaign.Register();
                Testing.LegibilityChecks.Register(); // before NewsChecks: its cases run first, its checks before the last one
                Testing.CommsHubChecks.Register(); // diplomacy plan only, after the other diplomacy checks
                Testing.NoticesChecks.Register();
                Testing.SettingsChecks.Register();
                Testing.CampChecks.Register(); // the bandits plan (and the tuning acceptance run); its last check prepares the run's world for removal
                Testing.TrafficChecks.Register();
                Testing.MovementChecks.Register();
                Testing.UpgradeChecks.Register(); // the upgrade plan only
                Testing.NewsChecks.Register(); // last: its last check prepares the run's world for removal
                Testing.SplitChecks.Register();
                Testing.Patch_StartJob_Diagnostics.Apply(harmony);
                Testing.Patch_Storyteller_NoRoadTestCaravans.Apply(harmony);
                // Tests of the player's performance log file (normal plan in tools/regression.sh).
                if (System.Environment.GetEnvironmentVariable("LIVINGWORLD_PERFLOG") == "file")
                {
                    PerfLog.Enable(PerfLog.DefaultTargets, toFile: true, warnMissing: false);
                    Testing.AutoTest.Checks.Add(Testing.WorldChecks.PerfLogFile);
                }
                if (System.Environment.GetEnvironmentVariable("LIVINGWORLD_PROFILE") is { Length: > 0 } spec)
                {
                    PerfLog.Enable(spec.Split(','), toFile: false, warnMissing: true);
                    Testing.AutoTest.DailyMetrics.Add(() => PerfLog.LastLine ?? "profile (first day pending)");
                }
            }
            if (Testing.AutoTest.Active && PatchFailures > 0)
            {
                // An unattended test would only hang until the harness timeout; fail fast instead.
                Log.Message($"[LivingWorld:test] FAIL harmony: {PatchFailures} patch classes failed to apply");
                Root.Shutdown();
            }
            Log.Message("[LivingWorld] loaded");
        }

        internal static bool SimulationReady { get; private set; }

        internal static void RefreshSimulationReady() =>
            SimulationReady = Tuning.T != null && LWDefOf.LW_Food != null && LWDefOf.LW_Weapons != null
                && LWDefOf.LW_Medicine != null && CompSettlementLife.TierFor(0f) != null;

        internal static void Step(string name, Action apply)
        {
            try { apply(); }
            catch (Exception e) { LWLog.Warning($"{name} unavailable: {e.GetBaseException().Message}"); }
        }

        private static Type[] PatchTypes()
        {
            try { return typeof(LivingWorldStartup).Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e)
            {
                foreach (Exception failure in e.LoaderExceptions ?? Array.Empty<Exception>())
                    if (failure != null) LWLog.Warning($"patch type unavailable: {failure.GetBaseException().Message}");
                return e.Types;
            }
            catch (Exception e)
            {
                LWLog.Warning($"patch discovery unavailable: {e.GetBaseException().Message}");
                return Array.Empty<Type>();
            }
        }

        /// <summary>Patches class by class so one broken target (game update) does not disable every other patch.</summary>
        private static void PatchAllSafely(Harmony harmony, Type[] types)
        {
            int ok = 0, failed = 0;
            foreach (Type type in types)
            {
                if (type == null) continue;
                try
                {
                    if (!type.IsDefined(typeof(HarmonyPatch), false)) continue;
                    harmony.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    LWLog.Error($"patch {type.Name} failed: {e.GetBaseException().Message}");
                }
            }
            LWLog.Message($"harmony: {ok} patch classes processed, {failed} failed");
            PatchFailures = failed;
        }
    }
}
