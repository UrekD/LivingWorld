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
            Step("ruin comps", RuinCompInjector.Inject);
            Step("storyteller worker declarations", Bridge.SwapWorkers);
            Step("aid worker declaration", MilitaryAid.SwapWorker);
            var harmony = new Harmony(HarmonyId);
            Testing.AutoTest.CheckCommandLine(); // must precede PatchTypes(): its Testing-namespace filter keys off AutoTest.Active
            if (Testing.AutoTest.Active) Testing.DuplicateInstallChecks.Register(); // the two-copies detection's pure check, on every plan
            if (Testing.AutoTest.Active) Testing.CourierExitTrace.Register(); // inert unless LIVINGWORLD_COURIER_EXIT_TRACE is set
            if (Testing.AutoTest.Active) Testing.TierProbe.Register(); // inert unless LIVINGWORLD_TIER_PROBE=1
            if (Testing.AutoTest.Active) Step("determinism trace", () => Testing.DeterminismLog.Hook(harmony)); // inert unless LIVINGWORLD_DETERMINISM=1
            Type[] types = PatchTypes();
            RuntimeCompatProbe.RegisterWithRuntimeTrace(LivingWorldMod.Stored.runtimeCompatProbe, types, () =>
            {
                PatchAllSafely(harmony, types);
                Step("military aid hooks", () => MilitaryAid.CheckPatched(harmony));
                Step("requested trader hooks", () => RequestedTraders.CheckPatched(harmony));
                Step("outpost guests", () => OutpostsCompat.Init(harmony));
                Step("Hospital patients", () => HospitalRoster.Init(harmony, AccessTools.TypeByName));
                Step("patients from sick towns", () => TownPatients.Init(harmony, AccessTools.TypeByName));
                Step("Hospital mass casualties", () => Patch_Hospital_MassCasualty.Init(harmony));
                Step("Hospitality adapter", () => HospitalityCompat.Init(harmony));
                Step("They Remember adapter", () => TheyRememberCompat.Init(harmony));
                Step("Eternal Pawns adapter", () => EternalPawnsCompat.Init(harmony));
                Step("Remember Me adapter", RememberMeCompat.Init);
                Step("Dynamic Trade Interface adapter", () => DynamicTradeCompat.Init(harmony));
                Step("VFE Medieval 2 adapter", () => PillageCompat.Init(harmony));
                Step("Mercenaries For Me adapter", () => MercenariesCompat.Init(harmony));
                Step("Simple Warrants hunts", SimpleWarrantsCompat.Init);
                Step("Trading Control dismissal", () => TradingControlCompat.Init(harmony));
                Step("VFE Settlers protection demands", UnmarchedRaids.InitSettlers);
                Step("storyteller workers", Bridge.VerifyWorkers);
                Step("aid worker", MilitaryAid.VerifyWorker);
                // The player's performance log (setting): times our systems and known heavy mods, one CSV line per day.
                if (LivingWorldMod.Stored.perfLog)
                    Step("performance log", () => PerfLog.Enable(PerfLog.DefaultTargets, toFile: true, warnMissing: false));
            }, RuntimeCompatProbe.Prepare, RuntimeCompatProbe.Install);
            if (Testing.AutoTest.Active && Testing.AutoTest.Plan is "arrivals" or "normal") Testing.LocalityChecks.Register();
            if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "locality-census") Testing.StorytellerACensus.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "locality-odds") Testing.LocalityOdds.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "reeve-odds") Testing.ReeveOdds.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "reeve-census") Testing.ReeveCensus.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "threats-world") Testing.ThreatChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "threats-ping") Testing.ThreatChecks.RegisterPing();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan is Testing.ThreatMapChecks.MapPlan or Testing.ThreatMapChecks.JoinPlan) Testing.ThreatMapChecks.Register(Testing.AutoTest.Plan);
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "threats-census") Testing.ThreatCensus.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "coherence-census") Testing.CoherenceCensus.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "ward-reach") Testing.WardChecks.RegisterReach();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "mourners") Testing.MournerChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan is "courier-census" or "courier") Testing.CourierChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "war-focus") { Testing.WarFocusChecks.Register(); Testing.WarFocusFeature.Register(); Testing.WarTitleChecks.Register(); } // its own registrations only, like the census plans
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "history-twice") Testing.HistoryChunkChecks.Register(); // the other checks keep state of one world, this plan makes two
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "pollution") Testing.PollutionChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "landrecovers") Testing.LandRecoveryChecks.Register(); // a full planet with pollution, its own checks only
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "balance") Testing.BalanceRuleChecks.Register(); // the three balance rules, with their own save/reload fixtures
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan is ("silent" or "silent-ano")) Testing.SilentTownChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "faith-spread") Testing.FaithSpreadChecks.Register(); // its own plan only
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "why") Testing.WhyChecks.Register(); // the Why? button (specs/v22.md A1)
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "side") Testing.SidesChecks.Register(); // choose a side (specs/v22.md C1)
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "drugs") Testing.DrugTradeChecks.Register(); // its own plan only
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan is "followups" or "followups-census" or "followups-visits")
            {
                // The followup plans run their own registrations only — no shared scenario checks and no Bridge
                // hourly/invite hook; the censuses keep the life plan's hourly block through LifeChecks.
                if (Testing.AutoTest.Plan == "followups") Testing.FollowupChecks.Register();
                else
                {
                    Testing.FollowupCensus.Register();
                    Testing.LifeChecks.Register();
                }
            }
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "caravan-packing-advice")
                Testing.CaravanPackingAdviceChecks.Register(); // its own plan only, like the courier and followups plans
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "ruins") Testing.RuinChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "survivors") Testing.SurvivorChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "reeve") Testing.ReeveChecks.Register(); // specs/storyteller-reeve.md: the A/B plan runs the Reeve checks only (control and test arms differ by LIVINGWORLD_STORYTELLER)
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "reeveremoval") Testing.ReeveChecks.RegisterRemoval(); // the saves for tools/removal-check.sh
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "fighter-gear") Testing.FighterChecks.Register();
            else if (Testing.AutoTest.Active && Testing.AutoTest.Plan == "faults") Testing.FaultChecks.Register();
            else if (Testing.AutoTest.Active)
            {
                Testing.WorldChecks.Register();
                if (!Testing.SplitChecks.Isolated) Testing.BridgeChecks.Register();
                Testing.AnswerChecks.Register(); // plan bridge only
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
                Testing.TownPageChecks.Register(); // plan town-page only
                Testing.RisingChecks.Register(); // plan rising only
                Testing.SeatChecks.Register(); // plan seats only
                Testing.OathChecks.Register(); // plan oath only
                Testing.WardChecks.Register(); // plan ward only
                Testing.TakenChecks.Register(); // plan taken only
                Testing.EndCreditsChecks.Register(); // plan credits only
                Testing.AfterYouChecks.Register(); // plan afteryou only (specs/v22.md part B, slice 1)
                Testing.LeaverChecks.Register(); // plan leavers only
                Testing.HomewardChecks.Register(); // plan homeward only
                Testing.RoadChecks.Register();
                Testing.FaithChecks.Register();
                Testing.XenoChecks.Register();
                Testing.DlcInertChecks.Register();
                Testing.TributaryChecks.RegisterTributaries();
                Testing.AgencyChecks.Register();
                Testing.TradedFriendChecks.Register(); // prototype: a completed trade befriends the merchant figure once
                Testing.CommissionChecks.Register();
                Testing.KnownVoicesChecks.Register();
                Testing.FeudFightChecks.Register(); // plan feud-fight only
                Testing.WarbandChecks.Register(); // a 1-pawn band from a warlord-less town crowns nobody
                // The red checks dispatch raids of their own: only the plans that judge them, never observation-only ones.
                if (Testing.AutoTest.Plan is "warlord" or "movement" or "normal")
                {
                    Testing.SmallRaidRedCheck.Register();
                    Testing.RaidReturnRedCheck.Register();
                }
                Testing.AgencyCampaign.Register();
                Testing.LegibilityChecks.Register(); // before NewsChecks: its cases run first, its checks before the last one
                Testing.WarTitleChecks.Register(); // earned war names; self-gates to its plans
                Testing.WarTitleCensus.Register(); // the war-names census gate; history plans only, it self-gates
                Testing.CommsHubChecks.Register(); // diplomacy plan only, after the other diplomacy checks
                Testing.NoticesChecks.Register();
                Testing.SettingsChecks.Register();
                Testing.SignpostChecks.Register(); // plan signposts only
                Testing.CampChecks.Register(); // the bandits plan (and the tuning acceptance run); its last check prepares the run's world for removal
                Testing.TrafficChecks.Register();
                Testing.RoundsChecks.Register();
                Testing.MovementChecks.Register();
                Testing.MapMarksChecks.Register(); // the movement key: legend rows + keyed labels
                Testing.MapDetailSelectorChecks.Register(); // the map detail selector's settings round-trip and reset
                Testing.RelationMarksChecks.Register(); // the relation-mark style's key, cycle, atlas and truth rule
                Testing.RoadHistoryChecks.Register(); // the dated road history; it self-gates on the plan
                Testing.HistoryChunkChecks.Register(); // history equivalence: chronicle digest of the produced history (LW_CHUNK_PHASE)
                Testing.FirstRunChecks.Register(); // the first-run letter and the conflict acknowledgment
                Testing.SecondSlotChecks.Register(); // the harness's second-load composition coverage
                Testing.AutoTest.Checks.Add(PatchTypeFilterCheck); // partial discovery must not abort the normal-play filter
                Testing.UpgradeChecks.Register(); // the upgrade plan only
                Testing.NewsChecks.Register(); // last: its last check prepares the run's world for removal
                Testing.SplitChecks.Register();
                Testing.FrontierCensus.Register();
                Testing.FrontierChecks.Register(); // plan "frontier" only; self-gates like CampChecks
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
                    PerfLog.Enable(spec.Split(','), toFile: true, warnMissing: true);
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
            // Test-only patch classes must not apply in normal play: on newer engine revisions their targets
            // drift and Harmony logs "Error patching". Autotest runs include them via AutoTest.Active.
            return FilterPatchTypes(AllPatchTypes(), Testing.AutoTest.Active);
        }

        /// <summary>Drops the nulls a partial assembly load leaves in <see cref="ReflectionTypeLoadException.Types"/> and,
        /// outside autotest, the Testing-namespace patch classes; nulls first, since reading a null's namespace aborts startup.</summary>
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

        /// <summary>A partial discovery (nulls in the array) must neither abort the normal-play filter nor let a
        /// Testing patch class through it; an autotest run keeps every non-null class.</summary>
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
