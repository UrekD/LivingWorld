using System;
using System.Collections.Generic;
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
            // Two active copies split the assembly and the def database; fail loudly once.
            Step("duplicate install check", DuplicateInstall.Check);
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
            Testing.AutoTest.CheckCommandLine(); // must precede PatchTypes(): its Testing-namespace filter keys off AutoTest.Active
            if (Testing.AutoTest.Active) Testing.DuplicateInstallChecks.Register(); // v0.5: the two-copies detection's pure check, on every plan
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
            if (Testing.AutoTest.Active && Testing.AutoTest.Plan is "courier-census" or "courier") Testing.CourierChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "war-focus") { Testing.WarFocusChecks.Register(); Testing.WarFocusFeature.Register(); } // v0.5 5.2: its own registrations only, like the census plans
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan is "followups" or "followups-census" or "followups-visits")
            {
                // v0.4 P0.1 (specs/followups.md): the followup plans run their own registrations only — no shared
                // scenario checks and no Bridge hourly/invite hook; the censuses keep the life plan's fed-and-steady
                // hourly block through LifeChecks (allowed there for the two census plans only).
                if (Testing.AutoTest.Plan == "followups") Testing.FollowupChecks.Register();
                else
                {
                    Testing.FollowupCensus.Register();
                    Testing.LifeChecks.Register();
                }
            }
            else if (Testing.AutoTest.Active)
            {
                Testing.WorldChecks.Register();
                if (!Testing.SplitChecks.Isolated) Testing.BridgeChecks.Register();
                Testing.CompatChecks.Register();
                Testing.EmpireCompatChecks.Register(); // Empire Refactored player colonies stay alone (staged fixtures, self-cleaning)
                Testing.DiplomacyChecks.Register();
                Testing.PrisonerChecks.Register();
                Testing.LifeChecks.Register();
                Testing.AgesChecks.Register();
                Testing.HistoryLimitChecks.Register();
                Testing.LegendViewChecks.Register(); // before LegendChecks: its reload step takes the records its cases added out of the list, and the view's round trip compares with them in
                Testing.LegendChecks.Register();
                Testing.FactionProfileChecks.Register(); // plan faction-profile only
                Testing.RoadChecks.Register();
                Testing.FaithChecks.Register();
                Testing.XenoChecks.Register();
                Testing.DlcInertChecks.Register();
                Testing.TributaryChecks.RegisterTributaries();
                Testing.AgencyChecks.Register();
                Testing.TradedFriendChecks.Register(); // prototype: a completed trade befriends the merchant figure once
                Testing.CommissionChecks.Register();
                Testing.KnownVoicesChecks.Register();
                Testing.WarbandChecks.Register(); // v0.5 tiny-raid fix: a 1-pawn band from a warlord-less town crowns nobody
                Testing.AgencyCampaign.Register();
                Testing.LegibilityChecks.Register(); // before NewsChecks: its cases run first, its checks before the last one
                Testing.CommsHubChecks.Register(); // diplomacy plan only, after the other diplomacy checks
                Testing.NoticesChecks.Register();
                Testing.SettingsChecks.Register();
                Testing.CampChecks.Register(); // the bandits plan (and the tuning acceptance run); its last check prepares the run's world for removal
                Testing.TrafficChecks.Register();
                Testing.MovementChecks.Register();
                Testing.MapMarksChecks.Register(); // the v0.4 4.1 M2 movement key: legend rows + keyed labels
                Testing.MapDetailSelectorChecks.Register(); // v0.4 4.2 S1: the map detail selector's settings round-trip and reset
                Testing.RelationMarksChecks.Register(); // v0.5: the relation-mark style's key, cycle, atlas and truth rule
                Testing.RoadHistoryChecks.Register(); // v0.4 4.5: the dated road history; it self-gates on the plan
                Testing.HistoryChunkChecks.Register(); // history equivalence: chronicle digest of the produced history (LW_CHUNK_PHASE)
                Testing.AutoTest.Checks.Add(PatchTypeFilterCheck); // review 02: partial discovery must not abort the normal-play filter
                Testing.UpgradeChecks.Register(); // the upgrade plan only
                Testing.NewsChecks.Register(); // last: its last check prepares the run's world for removal
                Testing.SplitChecks.Register();
                Testing.FrontierCensus.Register();
                Testing.FrontierChecks.Register(); // plan "frontier" only (F1, specs/frontier-expeditions.md); self-gates like CampChecks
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
            // Test-only patch classes (e.g. BridgeChecks+PawnsArrivalModeWorker_AidProbe) must not apply in
            // normal play: on newer engine revisions their targets drift and Harmony logs "Error patching"
            // (user report 2026-12-15, 1.7.5028 rev893). Autotest runs include them via AutoTest.Active.
            return FilterPatchTypes(AllPatchTypes(), Testing.AutoTest.Active);
        }

        /// <summary>Drops the nulls a partial assembly load leaves in <see cref="ReflectionTypeLoadException.Types"/> and,
        /// outside autotest, the Testing-namespace patch classes. The nulls went first because reading <c>t.Namespace</c>
        /// of a null aborted startup before the safe per-class patching could skip it (review 02).</summary>
        internal static Type[] FilterPatchTypes(Type[] types, bool keepTesting)
        {
            var kept = new List<Type>(types.Length);
            foreach (Type t in types)
            {
                if (t == null) continue;
                if (!keepTesting && t.Namespace != null && t.Namespace.StartsWith("LivingWorld.Testing", StringComparison.Ordinal)) continue;
                kept.Add(t);
            }
            return kept.ToArray();
        }

        /// <summary>Review 02's test: a partial discovery (nulls in the array) must neither abort the normal-play filter
        /// nor let a Testing patch class through it, while an autotest run keeps every non-null class.</summary>
        internal static IEnumerable<string> PatchTypeFilterCheck()
        {
            Type[] probe = { null, typeof(LivingWorldStartup), typeof(Testing.HistoryChunkChecks), null };
            Type[] normal = FilterPatchTypes(probe, keepTesting: false);
            if (normal.Contains(null)) yield return "normal-play filter kept a null type";
            if (!normal.Contains(typeof(LivingWorldStartup))) yield return "normal-play filter dropped a real patch class";
            if (normal.Contains(typeof(Testing.HistoryChunkChecks))) yield return "normal-play filter kept a Testing patch class";
            Type[] autotest = FilterPatchTypes(probe, keepTesting: true);
            if (autotest.Length != 2) yield return $"autotest filter kept {autotest.Length} of the probe's 2 non-null types";
            if (!autotest.Contains(typeof(Testing.HistoryChunkChecks))) yield return "autotest filter dropped a Testing patch class";
        }

        private static Type[] AllPatchTypes()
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
