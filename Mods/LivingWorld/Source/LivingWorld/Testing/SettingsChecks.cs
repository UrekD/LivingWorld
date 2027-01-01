using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Grammar;

namespace LivingWorld.Testing;

// Reflection only for new members and private entry points; the same cases run against the original 1x game.
internal static class SettingsChecks
{
    private static readonly FieldInfo Frequency = AccessTools.Field(typeof(LivingWorldSettings), "banditCampFrequency");
    private static readonly PropertyInfo Effective = AccessTools.Property(typeof(LivingWorldSettings), "BanditCampFrequency");
    private static readonly MethodInfo Spawn = AccessTools.Method(typeof(Camps), "SpawnStep");
    private static readonly MethodInfo Invalidate = AccessTools.Method(typeof(Camps), "InvalidateLive");
    private static readonly List<string> problems = new();
    private static readonly HashSet<int> parties = new(), letters = new();
    private static readonly HashSet<string> completed = new();
    internal static readonly float Maximum = (float)(AccessTools.Field(typeof(LivingWorldSettings), "BanditCampFrequencyMax")?.GetRawConstantValue() ?? 3f);
    private static readonly float[] factors = new[] { 0, .5f, 1, 1.25f, 2, 3 }.Where(m => m <= Maximum).ToArray();
    // The search, inactive-reason and integration members, found by name.
    private static readonly Type SearchType = AccessTools.TypeByName("LivingWorld.SettingsSearch");
    private static readonly MethodInfo SearchMatches = AccessTools.Method(SearchType, "Matches");
    private static readonly MethodInfo SearchShown = AccessTools.Method(SearchType, "Shown");
    private static readonly MethodInfo SearchMatchCount = AccessTools.Method(SearchType, "MatchCount");
    private static readonly MethodInfo SearchIndex = AccessTools.Method(SearchType, "Index");
    private static readonly MethodInfo SearchInvalidate = AccessTools.Method(SearchType, "Invalidate");
    private static readonly MethodInfo SearchKeys = AccessTools.Method(SearchType, "Keys");
    private static readonly MethodInfo SearchBindingOf = AccessTools.Method(SearchType, "BindingOf");
    private static readonly MethodInfo SearchLabelOf = AccessTools.Method(SearchType, "LabelOf");
    private static readonly MethodInfo SearchGate = AccessTools.Method(SearchType, "Gate");
    private static readonly MethodInfo SearchGateArgument = AccessTools.Method(SearchType, "GateArgument");
    private static readonly MethodInfo SearchReasonText = AccessTools.Method(SearchType, "ReasonText");
    private static readonly MethodInfo SearchStoredChoice = AccessTools.Method(SearchType, "StoredChoice");
    private static readonly MethodInfo SearchIntegrationNote = AccessTools.Method(SearchType, "IntegrationNote");
    private static readonly MethodInfo SearchNoneText = AccessTools.Method(SearchType, "NoneText");
    private static readonly Type LifeType = typeof(LifeChecks);
    private static readonly MethodInfo CensusSample = AccessTools.Method(LifeType, "FollowTickSample", new[] { typeof(ChronicleLog) });
    private static readonly MethodInfo CensusLetters = AccessTools.Method(LifeType, "FollowTickLetters", new[] { typeof(ChronicleLog) });
    private static readonly MethodInfo CensusBar = AccessTools.Method(LifeType, "VerdictBar");
    private static readonly MethodInfo CensusReplay = AccessTools.Method(LifeType, "ReplayDelivered");
    private static readonly MethodInfo SearchAdapterLines = AccessTools.Method(SearchType, "AdapterLines");
    private static LivingWorldSettings Settings => LivingWorldMod.Stored;
    private static LivingWorldTuningDef Tune => Tuning.T;
    private static int Now => Find.TickManager.TicksGame;
    private static float Raw(LivingWorldSettings s) => (float)(Frequency?.GetValue(s) ?? 1f);
    private static float Value(LivingWorldSettings s) => (float)(Effective?.GetValue(s) ?? 1f);
    private static void Set(float value) => Frequency?.SetValue(Settings, value);
    private static void Record(string line) => Log.Message("[LivingWorld:settings] " + line);
    private static void Expect(bool ok, string message) { if (!ok) problems.Add(message); }
    private sealed class Skip(string reason) : Exception(reason);
    private static void Require(bool ok, string reason) { if (!ok) throw new Skip(reason); }

    internal static void Register()
    {
        if (AutoTest.Plan is "settings3x" or "settings2x" or "settings0x") RegisterExtreme();
        if (AutoTest.Plan != "settings") return;
        bool cost = GenCommandLine.CommandLineArgPassed("livingworld-settings-cost");
        AutoTest.OnBegin.Add(() =>
        {
            if (Frequency == null) Record("Missing banditCampFrequency, exercising legacy 1x at every requested value");
            Case("settings-config", Config);
            Case("frontier-settings", FrontierSettings);
            Case("frontier-old-save", FrontierOldSave);
            Case("history-years", HistoryYears);
            Case("history-before-landing", HistoryBeforeLanding);
            Case("settings-camp-rate", () => WithWorld(Rate));
            Case("settings-camp-caps", () => WithWorld(Caps));
            Case("settings-camp-lifecycle", () => WithWorld(Lifecycle));
            Case("settings-search", Search);
            Case("settings-inactive", Inactive);
            Case("claims", Claims);
            Case("settings-integration", Integration);
            Case("settings-search-alloc", SearchAlloc);
            Case("follow-census", FollowCensus);
            Case("report-file", () => problems.AddRange(ReportChecks.Problems()));
            if (cost)
                Case("settings-camp-caps-cost", () => WithWorld(Cost));
        });
        RequireRoundTrip(() => CheckClean("before save"), CheckSave);
        AutoTest.Checks.Add(() =>
        {
            Case("report-days", () => problems.AddRange(ReportChecks.AfterDays()));
            foreach (string name in new[] { "report-file", "report-days", "frontier-settings", "frontier-old-save", "history-years", "history-before-landing", "settings-config", "settings-camp-rate", "settings-camp-caps", "settings-camp-lifecycle", "settings-search", "settings-inactive", "claims", "settings-integration", "settings-search-alloc", "follow-census" })
                Expect(completed.Contains(name), "missing " + name);
            if (cost) Expect(completed.Contains("settings-camp-caps-cost"), "missing settings-camp-caps-cost");
            return Results();
        });
    }

    private static void RequireRoundTrip(Action before, Action after)
    {
        AutoTest.BeforeSave.Add(() => Case("settings-before-save", before));
        AutoTest.AfterReload.Add(() => Case("settings-reload", after));
    }

    private static IEnumerable<string> Results()
    {
        Expect(completed.Contains("settings-before-save"), "missing settings-before-save");
        Expect(completed.Contains("settings-reload"), "missing settings-reload");
        return problems;
    }

    // The members must exist for the cases below to mean anything.
    private static bool SearchApi()
    {
        bool ok = SearchType != null && SearchMatches != null && SearchShown != null && SearchMatchCount != null
            && SearchIndex != null && SearchInvalidate != null && SearchKeys != null && SearchBindingOf != null && SearchLabelOf != null
            && SearchGate != null && SearchGateArgument != null && SearchReasonText != null && SearchStoredChoice != null
            && SearchIntegrationNote != null && SearchNoneText != null;
        Expect(ok, "missing LivingWorld.SettingsSearch members");
        return ok;
    }

    // The label index is cached by language and carries the binding.
    private static void Search()
    {
        if (!SearchApi()) return;
        Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_Roads", "road" }), "type: 'road' misses Roads");
        Expect(!(bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_Roads", "qzxv" }), "type: noise matches Roads");
        Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_BanditCampFrequency", "pirate" }), "alias: 'pirate' misses Bandit camps");
        Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_Danger", "reprisal" }), "alias: 'reprisal' misses Danger from the world");
        foreach (string query in new[] { "infestation", "attack" })
            Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_TownThreats", query }) && (bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_TownThreatsFrequency", query }),
                $"'{query}' misses the attacks on towns or how often they come");
        Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_Faiths", "ideology" }), "alias: 'ideology' misses Faiths");
        foreach (string query in new[] { "neighbours", "neighbors", "visitors" })
            Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_Parties", query }), $"alias: '{query}' misses Parties on the world map");
        string[] keys = (string[])SearchKeys.Invoke(null, null);
        Expect(keys.Contains("LW_Settings_AnomalyTowns") == ModsConfig.AnomalyActive && new LivingWorldSettings().anomalyTowns,
            "Anomaly town setting missing, visible without Anomaly or off by default");
        Expect(keys.Contains("LW_Settings_TownPatients") == TownPatients.Active, "Hospital setting in the wrong load order");
        Expect(new LivingWorldSettings().townPatients, "patients from sick towns off by default");
        int count = (int)SearchMatchCount.Invoke(null, new object[] { "" });
        Expect(count == keys.Length, $"empty query shows {count} of {keys.Length}");
        foreach (string key in keys)
            Expect((bool)SearchShown.Invoke(null, new object[] { key, "" }), "empty query hides " + key);
        Expect((int)SearchMatchCount.Invoke(null, new object[] { "   " }) == count, "blank query filters");
        Expect((int)SearchMatchCount.Invoke(null, new object[] { "qzxv-no-such-setting" }) == 0, "noise matches something");
        Expect(!((string)SearchNoneText.Invoke(null, new object[] { "qzxv-no-such-setting" })).NullOrEmpty(), "empty-result text missing");
        Expect(keys.Contains("LW_Settings_Faiths") && keys.Contains("LW_Settings_Xenotypes"), "DLC rows missing from the index");
        bool ideo = ModsConfig.IdeologyActive, bio = ModsConfig.BiotechActive;
        string ideoSuffix = " (" + "LW_Settings_NeedsDlc".Translate("Ideology").Resolve() + ")";
        string bioSuffix = " (" + "LW_Settings_NeedsDlc".Translate("Biotech").Resolve() + ")";
        Expect((string)SearchLabelOf.Invoke(null, new object[] { "LW_Settings_Faiths" }) == (ideo ? "LW_Settings_Faiths".Translate().Resolve() : "LW_Settings_Faiths".Translate().Resolve() + ideoSuffix),
            "Faiths label does not follow the Ideology state the window shows");
        Expect((string)SearchLabelOf.Invoke(null, new object[] { "LW_Settings_Xenotypes" }) == (bio ? "LW_Settings_Xenotypes".Translate().Resolve() : "LW_Settings_Xenotypes".Translate().Resolve() + bioSuffix),
            "Xenotypes label does not follow the Biotech state the window shows");
        object first = SearchIndex.Invoke(null, null);
        Expect(ReferenceEquals(first, SearchIndex.Invoke(null, null)), "index not cached between draws");
        SearchInvalidate.Invoke(null, null);
        Expect(!ReferenceEquals(first, SearchIndex.Invoke(null, null)), "index not rebuilt after invalidate");
        // The cache must follow the language change on its own (no explicit invalidation here).
        LoadedLanguage other = LanguageDatabase.AllLoadedLanguages.FirstOrDefault(l => !ReferenceEquals(l, LanguageDatabase.activeLanguage));
        if (other == null)
            Record("language invalidation skipped: only one language is loaded");
        else
        {
            LoadedLanguage saved = LanguageDatabase.activeLanguage;
            object current = SearchIndex.Invoke(null, null); // the real current index, for the consecutive comparisons below
            try
            {
                LanguageDatabase.activeLanguage = other;
                object swapped = SearchIndex.Invoke(null, null);
                Expect(!ReferenceEquals(swapped, current), "index not rebuilt on the language change");
                string label = (string)SearchLabelOf.Invoke(null, new object[] { "LW_Settings_Economy" });
                Expect(!label.NullOrEmpty() && label == "LW_Settings_Economy".Translate().Resolve(), "label did not resolve in the switched language");
                string token = label.Split(' ').FirstOrDefault(t => t.Length > 3)?.Trim('.', ',', ':') ?? "";
                Expect(token.Length <= 3 || (bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_Economy", token }), "a word of the switched-language label does not match");
            }
            finally { LanguageDatabase.activeLanguage = saved; }
            // Compare consecutive real indexes, not the retired first one: a restore handing back the swapped list must fail.
            Expect(!ReferenceEquals(SearchIndex.Invoke(null, null), current), "index not rebuilt when the language returns");
        }
        // The search must match the formatted on-screen labels, not the raw {0} template.
        int savedDigest = LivingWorldMod.Stored.digestDays;
        try
        {
            LivingWorldMod.Stored.digestDays = 5;
            Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_DigestDays", "digest every 5" }), "the formatted digest label is missed");
            Expect(!(bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_DigestDays", "digest every 6" }), "a stale digest value still matches");
            LivingWorldMod.Stored.digestDays = 1;
            Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_DigestDays", "digest every day" }), "a daily digest is not called one");
        }
        finally { LivingWorldMod.Stored.digestDays = savedDigest; }
        int savedYears = LivingWorldMod.Stored.historyYears;
        try
        {
            LivingWorldMod.Stored.historyYears = 1;
            Expect(!(bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_HistoryYears", "1 years" }), "one year of history is called '1 years'");
        }
        finally { LivingWorldMod.Stored.historyYears = savedYears; }
        float savedOften = LivingWorldMod.Stored.townThreatFrequency;
        try
        {
            LivingWorldMod.Stored.townThreatFrequency = 2.5f;
            string shown = "LW_Settings_TownThreatsFrequency".Translate(2.5f.ToString("0.#")).Resolve();
            Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_TownThreatsFrequency", shown }), "the formatted label of the attacks' frequency is missed");
            LivingWorldMod.Stored.townThreatFrequency = 3f;
            Expect(!(bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_TownThreatsFrequency", shown }), "a stale frequency of the attacks still matches");
        }
        finally { LivingWorldMod.Stored.townThreatFrequency = savedOften; }
        // The rows the window draws only at times: found while they are there, not counted while they are not.
        LivingWorldSettings stored = LivingWorldMod.Stored;
        var savedRows = (stored.historyBeforeLanding, stored.historyTimeLapse, stored.legendDX, stored.legendDY, stored.legendW, stored.legendH, stored.boxDX, stored.boxDY);
        bool Found(string key, string query) => (bool)SearchMatches.Invoke(null, new object[] { key, query });
        try
        {
            string lapse = "LW_Settings_HistoryTimeLapse".Translate().Resolve(), years = "LW_Settings_HistoryTimeLapseYears".Translate().Resolve(), reset = "LW_Settings_LegendReset".Translate().Resolve();
            (stored.historyBeforeLanding, stored.historyTimeLapse) = (true, HistoryTimeLapseMode.Light);
            Expect(Found("LW_Settings_HistoryTimeLapse", lapse) && Found("LW_Settings_HistoryTimeLapseYears", years), "the time-lapse rows are missed by their own labels");
            stored.historyTimeLapse = HistoryTimeLapseMode.Off;
            Expect(Found("LW_Settings_HistoryTimeLapse", lapse) && (int)SearchMatchCount.Invoke(null, new object[] { years }) == 0, "the years row counts as found while the time-lapse is off");
            stored.historyBeforeLanding = false;
            Expect((int)SearchMatchCount.Invoke(null, new object[] { lapse }) == 0, "the time-lapse row counts as found while it is hidden");
            (stored.legendDX, stored.legendDY, stored.legendW, stored.legendH, stored.boxDX, stored.boxDY) = (0f, 0f, 0, 0, 0f, 0f);
            Expect((int)SearchMatchCount.Invoke(null, new object[] { reset }) == 0, "the legend's reset counts as found while no legend was moved");
            stored.legendDX = 5f;
            Expect(Found("LW_Settings_LegendReset", reset), "the legend's reset is missed while a legend is moved");
        }
        finally { (stored.historyBeforeLanding, stored.historyTimeLapse, stored.legendDX, stored.legendDY, stored.legendW, stored.legendH, stored.boxDX, stored.boxDY) = savedRows; }
        Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_BanditCampFrequency", "bandit camp frequency" }), "the bandit-camp label is missed");
        if (Current.ProgramState == ProgramState.Playing && LivingWorldComponent.Instance != null)
            Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_MaxParties", "(now" }), "the live party-cap label is missed");
        // A formatted row matches its live text and aliases only — the cached '{0}' placeholder is never a match.
        Expect(!(bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_DigestDays", "0" }), "the digest template's {0} placeholder matches a digit query");
        Expect(!(bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_DigestDays", "{0}" }), "the placeholder itself matches a query");
        Expect(!(bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_MaxParties", "{0}" }), "the party-cap template's placeholder matches a query");
        // A translated label word no alias carries must still match the row (labels, not only aliases).
        Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_Tributaries", "conquered" }), "a label word with no alias does not match Tributasies");
        Expect((bool)SearchMatches.Invoke(null, new object[] { "LW_Settings_QuestsReadWorld", "world" }), "a label word with no alias does not match QuestsReadWorld");
        foreach (string key in keys)
        {
            string binding = (string)SearchBindingOf.Invoke(null, new object[] { key });
            Expect(!binding.NullOrEmpty() && typeof(LivingWorldSettings).GetMember(binding).Length > 0, $"binding '{binding}' for {key} is not a setting member");
        }
    }

    // The reason appears exactly when the gate is closed and vanishes when it opens.
    private static void Inactive()
    {
        if (!SearchApi()) return;
        var s = new LivingWorldSettings(); // defaults: every subsystem on, letters on digest
        // DLC gates through the existing capability flags (Core/Dlc.cs reads the same ones).
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_Faiths", s, false, true, false }) == 1, "Faiths without Ideology is not Dlc-gated");
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_Faiths", s, true, true, true }) == 1, "Faiths in classic mode is not Dlc-gated");
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_Faiths", s, true, true, false }) == 0, "open Faiths is gated");
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_FaithSpread", s, false, true, false }) == 1, "FaithSpread without Ideology is not Dlc-gated");
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_FaithSpread", s, true, true, true }) == 1, "FaithSpread in classic mode is not Dlc-gated");
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_Xenotypes", s, true, false, false }) == 1, "Xenotypes without Biotech is not Dlc-gated");
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_Xenotypes", s, true, true, false }) == 0, "open Xenotypes is gated");
        foreach (var (key, set) in new (string, System.Action<LivingWorldSettings, bool>)[]
                 {
                     ("LW_Settings_RoadContracts", (x, on) => { x.roads = on; x.simulateEconomy = on; }),
                     ("LW_Settings_HireBands", (x, on) => { x.simulateDiplomacy = on; x.worldParties = on; x.simulateWarfare = on; }),
                 })
        {
            set(s, false);
            Expect((int)SearchGate.Invoke(null, new object[] { key, s, true, true, false }) == 2, key + " with prerequisites off is not Prerequisite-gated");
            string reason = (string)SearchReasonText.Invoke(null, new object[] { key, s, true, true, false });
            Expect(!reason.NullOrEmpty(), key + " reason missing while the gate is closed");
            Expect((string)SearchGateArgument.Invoke(null, new object[] { key, s, true, true, false }) != null, key + " reason argument missing");
            set(s, true);
            Expect((int)SearchGate.Invoke(null, new object[] { key, s, true, true, false }) == 0, key + " still gated when open");
            Expect(SearchReasonText.Invoke(null, new object[] { key, s, true, true, false }) == null, key + " reason persists when open");
        }
        // Superseded: a stored value another setting makes inert.
        s.letterPolicy = LetterPolicy.Off;
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_DigestDays", s, true, true, false }) == 3, "DigestDays with letters off is not Superseded");
        Expect(!((string)SearchReasonText.Invoke(null, new object[] { "LW_Settings_DigestDays", s, true, true, false })).NullOrEmpty(), "DigestDays reason missing");
        s.letterPolicy = LetterPolicy.Digest;
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_DigestDays", s, true, true, false }) == 0, "DigestDays gated while letters are on");
        // The digest queue is cleared under both non-digest policies, and the reason shows the actual policy.
        s.letterPolicy = LetterPolicy.All;
        Expect((int)SearchGate.Invoke(null, new object[] { "LW_Settings_DigestDays", s, true, true, false }) == 3, "DigestDays under All is not Superseded");
        string allReason = (string)SearchReasonText.Invoke(null, new object[] { "LW_Settings_DigestDays", s, true, true, false });
        Expect(allReason != null && allReason.Contains("LW_LetterPolicy_All".Translate().Resolve(), System.StringComparison.OrdinalIgnoreCase), "the DigestDays reason does not show the actual policy");
        s.letterPolicy = LetterPolicy.Digest;
        // The prerequisites the subsystems themselves check, each toggled alone.
        foreach (var (key, prereq, set) in new (string, string, System.Action<LivingWorldSettings, bool>)[]
                 {
                     ("LW_Settings_QuestsReadWorld", "simulateEconomy", (x, on) => x.simulateEconomy = on),
                     ("LW_Settings_DrugEpidemics", "simulateEconomy", (x, on) => x.simulateEconomy = on),
                     ("LW_Settings_SilentTowns", "simulateEconomy", (x, on) => x.simulateEconomy = on),
                     ("LW_Settings_FaithSpread", "faiths", (x, on) => x.faiths = on),
                     ("LW_Settings_AnomalyTowns", "simulateEconomy", (x, on) => x.simulateEconomy = on),
                     ("LW_Settings_AnomalyTowns", "silentTowns", (x, on) => x.silentTowns = on),
                     ("LW_Settings_PurchaseOrders", "simulateEconomy", (x, on) => x.simulateEconomy = on),
                     ("LW_Settings_PurchaseOrders", "figures", (x, on) => x.figures = on),
                     ("LW_Settings_Bounties", "figures", (x, on) => x.figures = on),
                     ("LW_Settings_WarDead", "figures", (x, on) => x.figures = on),
                     // Abroad is inert unless PlayerDiplomacy.Enabled, which needs diplomacy and world parties.
                     ("LW_Settings_Abroad", "simulateDiplomacy+worldParties", (x, on) => { x.simulateDiplomacy = on; x.worldParties = on; }),
                 })
        {
            set(s, false);
            Expect((int)SearchGate.Invoke(null, new object[] { key, s, true, true, false }) == 2, key + " without " + prereq + " is not Prerequisite-gated");
            Expect(!((string)SearchReasonText.Invoke(null, new object[] { key, s, true, true, false })).NullOrEmpty(), key + " reason missing without " + prereq);
            set(s, true);
            Expect((int)SearchGate.Invoke(null, new object[] { key, s, true, true, false }) == 0, key + " still gated with " + prereq + " on");
            Expect(SearchReasonText.Invoke(null, new object[] { key, s, true, true, false }) == null, key + " reason persists with " + prereq + " on");
        }
        // Each dependent setting explains its dependency, toggled alone; world parties off stops NPC visits, walking
        // raids and requested caravans (NpcVisits.GatesOpen, Bridge.PartiesAllowed, RequestedTraders.OnOption).
        foreach (var (key, prereq, set) in new (string, string, System.Action<LivingWorldSettings, bool>)[]
                 {
                     ("LW_Settings_NpcVisitors", "simulateEconomy", (x, on) => x.simulateEconomy = on),
                     ("LW_Settings_NpcVisitors", "worldParties", (x, on) => x.worldParties = on),
                     ("LW_Settings_WarBands", "worldParties", (x, on) => x.worldParties = on),
                     ("LW_Settings_RequestedCaravansWalk", "worldParties", (x, on) => x.worldParties = on),
                     ("LW_Settings_TownThreatsFrequency", "townThreats", (x, on) => x.townThreats = on),
                 })
        {
            set(s, false);
            Expect((int)SearchGate.Invoke(null, new object[] { key, s, true, true, false }) == 2, key + " without " + prereq + " is not Prerequisite-gated");
            Expect(!((string)SearchReasonText.Invoke(null, new object[] { key, s, true, true, false })).NullOrEmpty(), key + " reason missing without " + prereq);
            set(s, true);
            Expect((int)SearchGate.Invoke(null, new object[] { key, s, true, true, false }) == 0, key + " still gated with " + prereq + " on");
            Expect(SearchReasonText.Invoke(null, new object[] { key, s, true, true, false }) == null, key + " reason persists with " + prereq + " on");
        }
        s.figures = false;
        s.purchaseOrders = true;
        Expect(!((string)SearchStoredChoice.Invoke(null, new object[] { "LW_Settings_PurchaseOrders", s, true, true, false })).NullOrEmpty(), "the stored choice is hidden behind the PurchaseOrders gate");
        s.purchaseOrders = false;
        // A grey row has no checkbox, so a stored OFF choice must show too, not only a stored ON one.
        Expect(!((string)SearchStoredChoice.Invoke(null, new object[] { "LW_Settings_PurchaseOrders", s, true, true, false })).NullOrEmpty(), "the stored off choice is hidden");
        s.figures = true;
        s.simulateDiplomacy = false;
        s.abroad = true;
        Expect(!((string)SearchStoredChoice.Invoke(null, new object[] { "LW_Settings_Abroad", s, true, true, false })).NullOrEmpty(), "the stored choice is hidden behind the Abroad gate");
        s.simulateDiplomacy = true;
        s.faiths = true;
        Expect(!((string)SearchStoredChoice.Invoke(null, new object[] { "LW_Settings_Faiths", s, false, true, false })).NullOrEmpty(), "stored choice missing while the gate is closed");
        Expect(SearchStoredChoice.Invoke(null, new object[] { "LW_Settings_Faiths", s, true, true, false }) == null, "stored choice shown while the gate is open");
        s.faiths = false;
        Expect(!((string)SearchStoredChoice.Invoke(null, new object[] { "LW_Settings_Faiths", s, false, true, false })).NullOrEmpty(), "the stored off choice is hidden behind the DLC gate");
    }

    // The note reuses the cached conflict lines; presence alone proves no conflict, no new warning is added.
    /// <summary>Texts that said more than the code does: what each of them must not claim.</summary>
    private static void Claims()
    {
        void Never(string what, string text, params string[] claims)
        {
            foreach (string claim in claims)
                Expect(!text.Contains(claim, StringComparison.OrdinalIgnoreCase), $"{what} says '{claim}': {text}");
        }
        Never("the letter policy", "LW_LetterPolicy_All".Translate().Resolve(), "every");
        Never("famine", LWChronicleDefOf.LW_Famine.text, "price");
        Never("blight", LWChronicleDefOf.LW_Blight.text, "dear");
        Never("arms to both sides", LWChronicleDefOf.LW_ColonyArmedBothSides.text + "LW_Deed_ArmedBothSides".Translate("A", "B").Resolve() + "LW_Grudge_ArmedEnemy".Translate("A").Resolve(), "sold");
        foreach (string key in new[] { "LW_SiegeBroken_Text", "LW_Siege_BrokenNoCredit", "LW_Siege_BrokenQuiet" }) Never(key, key.Translate().Resolve(), "home"); // perhaps nobody is left to go
        foreach (string key in new[] { "LW_SiegeAttack_Text", "LW_Camp_GizmoDesc", "LW_Camp_AttackText" }) Never(key, key.Translate().Resolve(), "of them standing"); // the line is strength, not heads
        foreach (ChronicleEventDef def in new[] { LWChronicleDefOf.LW_ColonyBrokeSiege, DefDatabase<ChronicleEventDef>.GetNamed("LW_ColonySavedTown") }) Never(def.defName, def.text, "{DEFENDER} remember ");
        Never("couriers", "LW_Courier_Approaching".Translate().Resolve(), " are ");
        Never("packing advice", "LW_CaravanPacking_Label".Translate().Resolve(), "(s)");
        // One topic stands for famine and plague.
        string talk = string.Join("\n", ((RulePack)HarmonyLib.AccessTools.Field(typeof(InteractionDef), "logRulesInitiator").GetValue(DefDatabase<InteractionDef>.GetNamed("LW_TalkFamine"))).Rules.Select(x => x.ToString()));
        Never("talk of hardship", talk, "hungry", "starving", "plague");
    }

    private static void Integration()
    {
        if (!SearchApi()) return;
        List<string> lines = IncompatibleMods.Lines();
        Expect(ReferenceEquals(lines, IncompatibleMods.Lines()), "conflict lines not cached");
        string note = (string)SearchIntegrationNote.Invoke(null, new object[] { lines });
        Expect(lines.Count == 0 ? !note.NullOrEmpty() : note == null, "integration note does not follow the cached conflict lines");
        IncompatibleMods.TestActive.Add("rimwar");
        IncompatibleMods.Invalidate();
        try
        {
            List<string> withConflict = IncompatibleMods.Lines();
            Expect(withConflict.Count == 1, "fake conflict did not produce a line");
            Expect(SearchIntegrationNote.Invoke(null, new object[] { withConflict }) == null, "note shown next to a conflict line");
        }
        finally
        {
            IncompatibleMods.TestActive.Remove("rimwar");
            IncompatibleMods.Invalidate();
        }
        Expect(IncompatibleMods.Lines().Count == lines.Count, "conflict lines not restored");
        // A FAILED conflict check (null lines) must stay silent — the calm promise belongs to an empty check only.
        Expect(SearchIntegrationNote.Invoke(null, new object[] { null }) == null, "a failed conflict check shows the calm promise");
        // The summary reports known adapter outcomes (cached results only, no discovery): an absent or unchecked
        // adapter stays silent, a ready one adds nothing, a failed one says so.
        Expect(SearchAdapterLines != null, "missing SettingsSearch.AdapterLines");
        if (SearchAdapterLines != null)
        {
            string Line(string noteKey, bool expected, bool? active) =>
                (string)SearchAdapterLines.Invoke(null, new object[] { new (string, bool, bool?)[] { (noteKey, expected, active) } });
            Expect(Line("LW_Settings_Integration_CeAmmo", true, false) != null, "a known CE ammo limitation is not reported");
            Expect(Line("LW_Settings_Integration_CeStrength", true, false) != null, "a known CE strength limitation is not reported");
            Expect(Line("LW_Settings_Integration_Wtl", true, false) != null, "a known WTL limitation is not reported");
            Expect(Line("LW_Settings_Integration_Kcsg", true, false) != null, "a known KCSG limitation is not reported");
            Expect(Line("LW_Settings_Integration_Wtl", false, false) == null, "an absent adapter is reported as a limitation");
            Expect(Line("LW_Settings_Integration_Wtl", true, null) == null, "an unchecked adapter is reported");
            Expect(Line("LW_Settings_Integration_Wtl", true, true) == null, "a ready adapter is reported as a limitation");
        }
        // The compat notes state only what Living World itself cannot do — never a claim that KCSG stopped generating
        // towns or that the world's tech level stopped applying globally.
        string wtlNote = "LW_Settings_Integration_Wtl".Translate().Resolve();
        string kcsgNote = "LW_Settings_Integration_Kcsg".Translate().Resolve();
        Expect(wtlNote.Contains("Living World", StringComparison.Ordinal), "F1: the WTL note does not say what Living World itself cannot do");
        Expect(!wtlNote.Contains("the world's tech level is not applied"), "F1: the WTL note claims the world's tech level is not applied");
        Expect(kcsgNote.Contains("Living World", StringComparison.Ordinal) && kcsgNote.Contains("defenders", StringComparison.OrdinalIgnoreCase),
            "F1: the KCSG note does not say Living World cannot adjust the defenders' points");
        Expect(!kcsgNote.Contains("without KCSG generation"), "F1: the KCSG note claims KCSG generation stopped");
        // The note is exercised through the real adapter wiring: the complete displayed note is compared against the
        // cached states the production helpers read, no synthetic tuples.
        if (lines.Count == 0)
        {
            var ce = CeCompat.CachedReadiness;
            string expectedNote = "LW_Settings_Integration_Note".Translate().Resolve();
            if (CeCompat.Expected && ce.ammo == false) expectedNote += "\n" + "LW_Settings_Integration_CeAmmo".Translate().Resolve();
            if (CeCompat.Expected && ce.strength == false) expectedNote += "\n" + "LW_Settings_Integration_CeStrength".Translate().Resolve();
            if (WtlCompat.Expected && WtlCompat.CachedActive == false) expectedNote += "\n" + "LW_Settings_Integration_Wtl".Translate().Resolve();
            if (KcsgCompat.Expected && KcsgCompat.CachedActive == false) expectedNote += "\n" + "LW_Settings_Integration_Kcsg".Translate().Resolve();
            Expect((string)SearchIntegrationNote.Invoke(null, new object[] { lines }) == expectedNote,
                "the displayed note does not follow the real cached adapter states");
        }
    }

    // A clean redraw must not allocate: the pipeline measured here is exactly what the window's draw loop consumes
    // per redraw (count + per-row match + note + reasons), cached per search revision + language.
    private static void SearchAlloc()
    {
        if (!SearchApi()) return;
        var s = LivingWorldMod.Stored;
        var (ideology, biotech, classic) = SettingsSearch.WindowFlags();
        string[] keys = (string[])SearchKeys.Invoke(null, null);
        var emptyLines = new List<string>();
        var matches = (Func<string, string, bool>)Delegate.CreateDelegate(typeof(Func<string, string, bool>), SearchMatches);
        var matchCount = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), SearchMatchCount);
        var integration = (Func<List<string>, string>)Delegate.CreateDelegate(typeof(Func<List<string>, string>), SearchIntegrationNote);
        var reasonText = (Func<string, LivingWorldSettings, bool, bool, bool, string>)Delegate.CreateDelegate(typeof(Func<string, LivingWorldSettings, bool, bool, bool, string>), SearchReasonText);
        var storedChoice = (Func<string, LivingWorldSettings, bool, bool, bool, string>)Delegate.CreateDelegate(typeof(Func<string, LivingWorldSettings, bool, bool, bool, string>), SearchStoredChoice);
        bool roadsSaved = s.roads;
        GameFont font = Text.Font;
        Text.Font = GameFont.Tiny;
        try
        {
            s.roads = false; // a closed prerequisite gate: the reason cache is exercised with real content
            void Pipeline(string query)
            {
                matchCount(query);
                foreach (string key in keys)
                {
                    matches(key, query);
                    reasonText(key, s, ideology, biotech, classic);
                    storedChoice(key, s, ideology, biotech, classic);
                }
                integration(emptyLines);
            }
            for (int i = 0; i < 3; i++) Pipeline("road"); // warm: caches built, JIT done
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++) Pipeline("road");
            long delta = GC.GetAllocatedBytesForCurrentThread() - before;
            Expect(delta == 0, $"a clean redraw allocated {delta} bytes over 20 redraws (F2)");
        }
        finally { s.roads = roadsSaved; Text.Font = font; }
    }

    // The census observer counts each distinct faction once per entry and tracks letter deltas by the delivery day;
    // its verdict needs a delivery-difference replay, never counts alone.
    private static object CensusValue(string name) => AccessTools.Field(LifeType, name)?.GetValue(null);

    private static void ResetCensus()
    {
        (CensusValue("followLogged") as HashSet<int>)?.Clear();
        foreach (string name in new[] { "followWar", "followOther", "followDayLetters", "followFactionCandidates" })
            (CensusValue(name) as System.Collections.IDictionary)?.Clear();
        foreach (string name in new[] { "followEntries", "followLetters", "followCapDays" })
            AccessTools.Field(LifeType, name)?.SetValue(null, 0);
    }

    private static int CensusInt(string name) => CensusValue(name) is int v ? v : 0;

    private static void FollowCensus()
    {
        Expect(CensusSample != null && CensusLetters != null, "missing LifeChecks follow observers");
        if (CensusSample == null || CensusLetters == null) return;
        ResetCensus();
        var warDef = DefDatabase<ChronicleEventDef>.AllDefs.FirstOrDefault(d => d.category == ChronicleCategory.War && d.importance >= ChronicleImportance.Notable);
        var otherDef = DefDatabase<ChronicleEventDef>.AllDefs.FirstOrDefault(d => d.category != ChronicleCategory.War && d.importance >= ChronicleImportance.Notable);
        Require(warDef != null && otherDef != null, "no Notable war and non-war chronicle defs");
        // One entry whose two towns share an owner supplies one count per faction, not two (Story/Follows.cs matches it once).
        var log = new ChronicleLog { followScannedId = 0 };
        log.entries.Add(new ChronicleEntry { id = 501, defName = otherDef.defName, factionA = 77, factionB = 77, worldObjectId = -1 });
        log.PendingDigest.Add(501);
        log.entries.Add(new ChronicleEntry { id = 502, defName = warDef.defName, factionA = 77, factionB = 77, worldObjectId = -1 });
        log.FollowCandidates.Add(502);
        CensusSample.Invoke(null, new object[] { log });
        int o = CensusValue("followOther") is System.Collections.IDictionary ob ? ob[77] as int? ?? -1 : -1;
        int w = CensusValue("followWar") is System.Collections.IDictionary wb ? wb[77] as int? ?? -1 : -1;
        Expect(o == 1, $"R1: a same-owner entry counts {o} times as other, expected 1");
        Expect(w == 1, $"R1: a same-owner entry counts {w} times as war, expected 1");
        // A quiet day must not inherit yesterday's letters and the first letters of a new day must count.
        var log2 = new ChronicleLog();
        log2.followDay = 5; log2.followLettersToday = 3;
        CensusLetters.Invoke(null, new object[] { log2 });
        log2.followDay = 6; log2.followLettersToday = 1;
        CensusLetters.Invoke(null, new object[] { log2 });
        log2.followLettersToday = 2;
        CensusLetters.Invoke(null, new object[] { log2 });
        Expect(CensusInt("followLetters") == 5, $"R8: letters of a new day or a same-day second tick go uncounted (got {CensusInt("followLetters")}, expected 5)");
        log2.followDay = 7; log2.followLettersToday = 3;
        CensusLetters.Invoke(null, new object[] { log2 });
        Expect(CensusInt("followCapDays") == 2, $"R8: cap days keyed on the game day, not the delivery day (got {CensusInt("followCapDays")}, expected 2)");
        // The verdict stays PENDING unless the delivery-difference replay shows a real difference.
        Expect(CensusBar != null && CensusReplay != null, "missing census verdict members (VerdictBar/ReplayDelivered)");
        if (CensusBar == null || CensusReplay == null) return;
        Expect((string)CensusBar.Invoke(null, new object[] { true, false }) == "PENDING", "counts alone must stay PENDING");
        Expect((string)CensusBar.Invoke(null, new object[] { true, true }) == "PASS", "counts plus a delivery difference must pass");
        Expect((string)CensusBar.Invoke(null, new object[] { false, true }) == "FAIL", "missing counts must fail");
        var stream = new List<(int day, int id, bool war)>
        {
            (1, 10, true), (1, 11, true), (1, 12, false), (2, 13, false), (2, 14, false),
        };
        var all = (List<int>)CensusReplay.Invoke(null, new object[] { stream, 3, false });
        var wars = (List<int>)CensusReplay.Invoke(null, new object[] { stream, 3, true });
        Expect(all.Count == 5 && all[0] == 10 && all[4] == 14, "replay order wrong for the all mode");
        Expect(wars.Count == 2 && wars[0] == 10 && wars[1] == 11, "replay wrong for the war-only mode");
        Expect(!all.SequenceEqual(wars), "the replay must show a delivery difference here");
        var five = Enumerable.Range(20, 5).Select(i => (day: 1, id: i, war: true)).ToList();
        Expect(((List<int>)CensusReplay.Invoke(null, new object[] { five, 3, true })).Count == 3, "the daily cap must hold in the replay");
    }

    private static void Case(string name, Action run)
    {
        int start = problems.Count;
        try { run(); Expect(completed.Add(name), "ran twice"); }
        catch (Skip e) { problems.Add("SKIP " + e.Message); }
        catch (Exception e) { problems.Add(e.ToString()); }
        for (int i = start; i < problems.Count; i++) problems[i] = name + " " + problems[i];
        Record((start == problems.Count ? "PASS " : "FAIL ") + name + " " + string.Join(" / ", problems.Skip(start)));
    }

    private static void CheckClean(string when)
    {
        Expect(!WorldParty.All.Any(p => parties.Contains(p.ID)), when + " fixture party survived");
        Expect(!Find.LetterStack.LettersListForReading.Any(l => letters.Contains(l.ID)), when + " fixture letter survived");
        Expect(!LivingWorldComponent.Instance.chronicle.entries.Any(e => e.defName == "LW_BanditCamp" || parties.Contains(e.worldObjectId)), when + " camp entry survived");
    }

    private static void CheckSave()
    {
        CheckClean("after reload");
        var save = XDocument.Load(Path.Combine(GenFilePaths.SavedGamesFolderPath, "LivingWorldAutotest.rws"));
        Expect(!save.Descendants("def").Any(d => d.Value == "LW_BanditCamp"), "camp entry in save");
        int parsed = 0;
        foreach (var id in save.Descendants("ID"))
        {
            string type = (string)id.Parent.Attribute("Class") ?? "";
            if (!int.TryParse(id.Value, out int n)) continue;
            if (type == typeof(WorldParty).FullName)
            {
                parsed++;
                Expect(!parties.Contains(n), $"party {n} in save");
            }
            if (type.Contains("Letter")) Expect(!letters.Contains(n), $"letter {n} in save");
        }
        Expect(parsed > 0, "no WorldParty IDs parsed from halfway save");
        Record($"parsed {parsed} WorldParty IDs, checked halfway save for {parties.Count} party IDs, {letters.Count} letter IDs and camp history");
    }

    private static LivingWorldSettings Read(string path)
    {
        LivingWorldSettings s = null;
        Scribe.loader.InitLoading(path);
        try { Scribe_Deep.Look(ref s, "ModSettings"); }
        finally { Scribe.loader.FinalizeLoading(); }
        return s;
    }

    private static void FrontierSettings()
    {
        Expect(new LivingWorldSettings().frontierExpeditions, "fresh settings disable expeditions");
        Expect(new LivingWorldSettings().frontierByDefault, "fresh settings count as the player's");
        string path = Path.GetTempFileName();
        try
        {
            foreach (bool? raw in new bool?[] { null, false, true })
            {
                string field = raw.HasValue ? $"<frontierExpeditions>{raw}</frontierExpeditions>" : "";
                File.WriteAllText(path, $"<SettingsBlock><ModSettings Class=\"LivingWorld.LivingWorldSettings\">{field}</ModSettings></SettingsBlock>");
                var settings = Read(path);
                Expect(settings.frontierExpeditions == (raw == true) && !settings.frontierByDefault, $"old settings read {raw} incorrectly");
                settings = Written(path, settings);
                Expect(settings.frontierExpeditions == (raw == true) && !settings.frontierByDefault, $"frontier settings round trip {raw}");

                field = raw.HasValue ? $"<lw_frontierEnabled>{raw}</lw_frontierEnabled>" : "";
                File.WriteAllText(path, $"<world>{field}</world>");
                foreach (bool legacy in new[] { false, true })
                {
                    bool enabled = !(raw ?? legacy);
                    Scribe.loader.InitLoading(path);
                    try { LivingWorldComponent.ScribeFrontierChoice(ref enabled, legacy); }
                    finally { Scribe.loader.FinalizeLoading(); }
                    Expect(enabled == (raw ?? legacy), $"old world read {raw} incorrectly with legacy choice {legacy}");
                }
            }
        }
        finally { File.Delete(path); }
    }

    /// <summary>The settings as the next start of the game reads them. Closing the window writes the file, whether or not anything was changed.</summary>
    private static LivingWorldSettings Written(string path, LivingWorldSettings settings)
    {
        Scribe.saver.InitSaving(path, "SettingsBlock");
        try { Scribe_Deep.Look(ref settings, "ModSettings"); }
        finally { Scribe.saver.FinalizeSaving(); }
        return Read(path);
    }

    /// <summary>A world saved before it had a switch of its own (0.5.2) keeps what the player had chosen, whether or not an expedition had started.</summary>
    private static void FrontierOldSave()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        bool enabled = comp.frontierEnabled, stored = LivingWorldMod.Stored.frontierExpeditions, byDefault = LivingWorldMod.Stored.frontierByDefault;
        var expeditions = comp.lw_frontierExpeditions;
        string path = Path.GetTempFileName();
        try
        {
            // On is the default of this version, off was that of 0.5.2: only a player who switched it opts an old world in.
            LivingWorldSettings fresh = new(), untouched = Written(path, new LivingWorldSettings()), chosen = new(), off = new();
            chosen.ChooseFrontier(false);
            chosen.ChooseFrontier(true);
            chosen = Written(path, chosen);
            off.ChooseFrontier(false);
            off = Written(path, off);
            Expect(untouched.frontierExpeditions && chosen.frontierExpeditions && !off.frontierExpeditions, "a written setting is not read as it was");
            foreach ((string saved, string name, LivingWorldSettings s, bool want) in new[]
            {
                ("", "chosen", chosen, true), ("", "off", off, false), ("", "fresh", fresh, false), ("", "untouched, but written", untouched, false),
                ("<lw_frontierExpeditions />", "chosen", chosen, true), ("<lw_frontierExpeditions />", "off", off, false),
                ("<lw_frontierEnabled>False</lw_frontierEnabled>", "chosen", chosen, false), ("<lw_frontierEnabled>True</lw_frontierEnabled>", "off", off, true)
            })
            {
                File.WriteAllText(path, $"<world>{saved}</world>");
                LivingWorldMod.Stored.frontierExpeditions = s.frontierExpeditions;
                LivingWorldMod.Stored.frontierByDefault = s.frontierByDefault;
                comp.frontierEnabled = !want;
                Scribe.loader.InitLoading(path);
                try { comp.ExposeFrontier(); }
                finally { Scribe.loader.FinalizeLoading(); }
                Expect(comp.frontierEnabled == want, $"a world saved with '{saved}' and the setting {name} loads with expeditions {comp.frontierEnabled}");
            }
        }
        finally
        {
            File.Delete(path);
            comp.frontierEnabled = enabled;
            comp.lw_frontierExpeditions = expeditions;
            LivingWorldMod.Stored.frontierExpeditions = stored;
            LivingWorldMod.Stored.frontierByDefault = byDefault;
        }
    }

    private static void HistoryYears()
    {
        var before = RandomState();
        string path = Path.GetTempFileName();
        try
        {
            foreach (int? raw in new int?[] { null, -1, 0, 30, 100, 101, 300, 500, 501, 550, 551, int.MaxValue })
            {
                string field = raw.HasValue ? $"<historyYears>{raw}</historyYears>" : "";
                File.WriteAllText(path, $"<SettingsBlock><ModSettings Class=\"LivingWorld.LivingWorldSettings\">{field}</ModSettings></SettingsBlock>");
                var s = Read(path);
                int stored = Math.Clamp(raw ?? LivingWorldSettings.DefaultHistoryYears, 0, 550);
                Expect(s.historyYears == stored, $"read {raw} as {s.historyYears}");
                foreach (bool dev in new[] { false, true })
                {
                    int shown = Math.Min(stored, dev ? 550 : 100);
                    Expect(WorldHistory.EffectiveHistoryYears(raw ?? LivingWorldSettings.DefaultHistoryYears, dev) == shown, $"effective {raw} dev={dev}");
                    Expect(LivingWorldMod.HistoryAfterSlider(stored, shown, dev) == stored, $"idle {raw} dev={dev}");
                }
                Scribe.saver.InitSaving(path, "SettingsBlock");
                try { Scribe_Deep.Look(ref s, "ModSettings"); }
                finally { Scribe.saver.FinalizeSaving(); }
                Expect(Read(path).historyYears == stored, $"round trip {raw}");
            }
            Expect(LivingWorldMod.HistoryAfterSlider(501, 99, false) == 99 &&
                LivingWorldMod.HistoryAfterSlider(501, 550, true) == 550 &&
                LivingWorldMod.HistoryAfterSlider(50, 550, false) == 100, "slider edits");
            Expect(RandomState() == before, "history settings changed RNG");
        }
        finally { File.Delete(path); }
    }

    /// <summary>The additive settings keys: defaults, raw-int saving, and round trip.</summary>
    private static void HistoryBeforeLanding()
    {
        var before = RandomState();
        string path = Path.GetTempFileName();
        try
        {
            LivingWorldSettings From(string fields)
            {
                File.WriteAllText(path, $"<SettingsBlock><ModSettings Class=\"LivingWorld.LivingWorldSettings\">{fields}</ModSettings></SettingsBlock>");
                return Read(path);
            }
            var missing = From("");
            Expect(missing.historyBeforeLanding && missing.historyTimeLapse == HistoryTimeLapseMode.Light && missing.historyEta && missing.historyTimeLapseYears == 5, "pre-landing keys do not default");
            foreach ((int? raw, HistoryTimeLapseMode expected) in new (int?, HistoryTimeLapseMode)[] { (null, HistoryTimeLapseMode.Light), (-1, HistoryTimeLapseMode.Off), (0, HistoryTimeLapseMode.Off), (1, HistoryTimeLapseMode.Light), (2, HistoryTimeLapseMode.Full), (9, HistoryTimeLapseMode.Full) })
            {
                string field = raw.HasValue ? $"<historyTimeLapse>{raw}</historyTimeLapse>" : "";
                var s = From(field);
                Expect(s.historyTimeLapse == expected, $"time-lapse {raw} read as {s.historyTimeLapse}");
            }
            foreach ((int? raw, int expected) in new (int?, int)[] { (null, 5), (-3, 1), (0, 1), (7, 7), (50, 50), (999, 50) })
            {
                string field = raw.HasValue ? $"<historyTimeLapseYears>{raw}</historyTimeLapseYears>" : "";
                Expect(From(field).historyTimeLapseYears == expected, $"time-lapse years {raw} read as {From(field).historyTimeLapseYears}");
            }
            var picked = From("<historyBeforeLanding>False</historyBeforeLanding><historyTimeLapse>2</historyTimeLapse><historyEta>False</historyEta><historyTimeLapseYears>9</historyTimeLapseYears>");
            Expect(!picked.historyBeforeLanding && picked.historyTimeLapse == HistoryTimeLapseMode.Full && !picked.historyEta && picked.historyTimeLapseYears == 9, "pre-landing picks not read");
            Scribe.saver.InitSaving(path, "SettingsBlock");
            try { Scribe_Deep.Look(ref picked, "ModSettings"); }
            finally { Scribe.saver.FinalizeSaving(); }
            var reloaded = Read(path);
            Expect(!reloaded.historyBeforeLanding && reloaded.historyTimeLapse == HistoryTimeLapseMode.Full && !reloaded.historyEta && reloaded.historyTimeLapseYears == 9, "pre-landing picks lost on round trip");
            Expect(RandomState() == before, "pre-landing settings changed RNG");
        }
        finally { File.Delete(path); }
    }

    private static void Config()
    {
        string path = Path.GetTempFileName();
        LivingWorldSettings From(string fields)
        {
            File.WriteAllText(path, $"<SettingsBlock><ModSettings Class=\"LivingWorld.LivingWorldSettings\">{fields}</ModSettings></SettingsBlock>");
            return Read(path);
        }
        try
        {
            foreach (bool off in new[] { false, true })
            {
                var old = From("<npcVisitors>False</npcVisitors><historyYears>30</historyYears><maxParties>120</maxParties><worldTraffic>Bustling</worldTraffic><overlayMode>1</overlayMode>"
                    + (off ? "<banditCamps>False</banditCamps>" : ""));
                Expect(!old.npcVisitors && old.historyYears == 30 && old.maxParties == 120 && old.worldTraffic == WorldTraffic.Bustling
                    && old.overlayMode == WorldOverlayMode.Borders && Raw(old) == (off ? 0 : 1) && Value(old) == Raw(old), $"v0.2.0 defaults, camps switched off={off}");
            }
            foreach (string fields in new[] { "<banditCamps>False</banditCamps>",
                "<banditCampFrequency>2</banditCampFrequency><banditCamps>False</banditCamps>",
                "<banditCamps>True</banditCamps><banditCampFrequency>2.1</banditCampFrequency>" })
                Expect(UpgradeChecks.ExpectedCampFrequency(XElement.Parse($"<ModSettings>{fields}</ModSettings>")) == Raw(From(fields)),
                    $"the upgrade check disagrees with camp migration for {fields}");
            // A file with the switch off and the slider moved: off wins, and the switch is not written again.
            var both = From("<banditCamps>False</banditCamps><banditCampFrequency>2</banditCampFrequency>");
            Expect(Raw(both) == 0 && Raw(From("<banditCamps>True</banditCamps><banditCampFrequency>2</banditCampFrequency>")) == 2, "the old camp switch is not read into the slider");
            Scribe.saver.InitSaving(path, "SettingsBlock");
            try { Scribe_Deep.Look(ref both, "ModSettings"); }
            finally { Scribe.saver.FinalizeSaving(); }
            Expect(!File.ReadAllText(path).Contains("<banditCamps>") && Raw(Read(path)) == 0, "the camps came back after a save");
            // Danger: a file from before the choice keeps today's rules, whichever of the old switches near it were off, and those switches stay as they were.
            foreach (bool people in new[] { true, false })
            foreach (bool learn in new[] { true, false })
            {
                var before = From((people ? "" : "<figures>False</figures>") + (learn ? "" : "<factionsLearn>False</factionsLearn>"));
                Expect(before.worldDanger == WorldDanger.Standard && before.AddsDanger && before.figures == people && before.factionsLearn == learn,
                    $"an old file (people {people}, learning {learn}) reads danger {before.worldDanger}, people {before.figures}, learning {before.factionsLearn}");
            }
            var calm = From("<worldDanger>AsVanilla</worldDanger>");
            Expect(calm.worldDanger == WorldDanger.AsVanilla && !calm.AddsDanger, "danger as vanilla is not read");
            Scribe.saver.InitSaving(path, "SettingsBlock");
            try { Scribe_Deep.Look(ref calm, "ModSettings"); }
            finally { Scribe.saver.FinalizeSaving(); }
            Expect(Read(path).worldDanger == WorldDanger.AsVanilla, "danger as vanilla lost on round trip");
            // The additive display keys keep their own defaults; explicit values survive a round trip.
            var missingKeys = From("");
            Expect(!missingKeys.showRobberyReports && !missingKeys.showRoadHistory && missingKeys.showVisitorRecalls, "display defaults changed");
            string recalls = "LW_Settings_ShowVisitorRecallsDesc".Translate().Resolve();
            Expect(recalls.Contains("thank you") && recalls.Contains("Turning this off") && recalls.Contains("mood and opinion"), "the visitor switch omits its effects: " + recalls);
            var picked = From("<showRobberyReports>True</showRobberyReports><showRoadHistory>True</showRoadHistory><showVisitorRecalls>False</showVisitorRecalls>");
            Expect(picked.showRobberyReports && picked.showRoadHistory && !picked.showVisitorRecalls, "experimental display keys not read");
            Scribe.saver.InitSaving(path, "SettingsBlock");
            try { Scribe_Deep.Look(ref picked, "ModSettings"); }
            finally { Scribe.saver.FinalizeSaving(); }
            var reloadedPicks = Read(path);
            Expect(reloadedPicks.showRobberyReports && reloadedPicks.showRoadHistory && !reloadedPicks.showVisitorRecalls, "experimental display keys lost on round trip");
            // How often towns are attacked: a file without the key has today's rolls, anything else lands on a step.
            Expect(new LivingWorldSettings().townThreatFrequency == 1f && From("").townThreatFrequency == 1f && From("<townThreats>False</townThreats>") is { townThreats: false, townThreatFrequency: 1f },
                "the attacks on towns do not start at 1x");
            foreach (var (input, expected) in new (float, float)[] { (.5f,.5f), (1,1), (2.5f,2.5f), (4,4), (0,.5f), (-3,.5f), (9,4), (1.2f,1), (1.3f,1.5f), (float.NaN,1), (float.PositiveInfinity,1) })
            {
                var s = From($"<townThreatFrequency>{input.ToString(CultureInfo.InvariantCulture)}</townThreatFrequency>");
                Expect(s.townThreatFrequency == expected && s.TownThreatFrequency == expected, $"attacks on towns: load {input} got {s.townThreatFrequency}, expected {expected}");
                Scribe.saver.InitSaving(path, "SettingsBlock");
                try { Scribe_Deep.Look(ref s, "ModSettings"); }
                finally { Scribe.saver.FinalizeSaving(); }
                Expect(File.ReadAllText(path).Contains("<townThreatFrequency>") == (expected != 1f) && Read(path).townThreatFrequency == expected, $"attacks on towns: {expected} lost on round trip");
                s.townThreatFrequency = input;
                Expect(s.TownThreatFrequency == expected, $"attacks on towns: effective getter {input}");
            }
            foreach (var (input, expected) in new (float, float)[] { (.5f,.5f), (0,0), (-0f,0), (1,1), (3,Maximum), (-5,0), (7,Maximum), (.3f,.25f),
                (.125f,0), (.375f,.5f), (.625f,.5f), (float.NaN,1), (float.PositiveInfinity,1), (float.NegativeInfinity,1) })
            {
                var s = From($"<banditCampFrequency>{input.ToString(CultureInfo.InvariantCulture)}</banditCampFrequency>");
                Expect(Raw(s) == expected && Value(s) == expected, $"load {input} got {Raw(s)}/{Value(s)}, expected {expected}");
                if (expected == 0) Expect(!float.IsNegative(Raw(s)) && !float.IsNegative(Value(s)), "negative zero on load");
                if (input == .5f)
                {
                    Scribe.saver.InitSaving(path, "SettingsBlock");
                    try { Scribe_Deep.Look(ref s, "ModSettings"); }
                    finally { Scribe.saver.FinalizeSaving(); }
                    Expect(File.ReadAllText(path).Contains("<banditCampFrequency>0.5</banditCampFrequency>"), "0.5 lost on save");
                    var reload = Read(path);
                    Expect(Raw(reload) == .5f && Value(reload) == .5f, "0.5 lost on reload");
                }
                Frequency?.SetValue(s, input);
                if (expected == 0) Expect(!float.IsNegative(Value(s)), "negative zero in getter");
                Expect(Value(s) == expected && (Frequency == null || Raw(s).Equals(input)), $"effective getter {input}");
            }
        }
        finally { File.Delete(path); }
    }

    private static (ulong, int) RandomState()
    {
        Traverse rand = Traverse.Create(typeof(Rand));
        return (rand.Property("StateCompressed").GetValue<ulong>(), rand.Field("stateStack").GetValue<Stack<ulong>>().Count);
    }

    private static float Draw(int tick, int salt = 0x4c570ba1)
    {
        Rand.PushState(Gen.HashCombineInt(tick, Gen.HashCombineInt(salt, GenText.StableStringHash(Find.World.info.seedString))));
        try { return Rand.Value; }
        finally { Rand.PopState(); }
    }

    // Each trial owns every party added synchronously since the snapshot, including the last launch made by
    // production (which would otherwise reserve the source for the next case).
    private sealed class Fixture
    {
        internal readonly LivingWorldComponent comp = LivingWorldComponent.Instance;
        internal readonly HashSet<WorldParty> initial = new(WorldParty.All);
        internal readonly List<Settlement> origins = new();
        internal readonly List<PlanetTile> near = new(), far = new();
        internal CompSettlementLife town;
        internal Settlement Source => town.Settlement;
        internal float surplus, radius;
        internal float[] stock;
        internal int tick;
        internal void Clear()
        {
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (!initial.Contains(p))
                {
                    parties.Add(p.ID);
                    if (!p.Destroyed) p.Destroy();
                }
            Invalidate.Invoke(null, null);
            if (stock == null) return;
            town.garrison = surplus;
            Array.Copy(stock, town.stock, stock.Length);
            Expect(Camps.CountBands() == 0 && Camps.Live == 0, "camp survived cleanup");
        }

        internal void Setup(Map home)
        {
            var towns = comp.factionStates.Where(fs => Camps.Eligible(fs.faction))
                .SelectMany(fs => fs.settlements.Where(s => s.Active && s.Settlement is { Spawned: true } t && t.Faction == fs.faction)
                    .Select(s => (fs, s))).ToList();
            foreach (var (_, s) in towns) s.garrison = 0;
            foreach (var (fs, s) in towns.OrderBy(x => Camps.DistanceToColony(x.s.Settlement.Tile)))
            {
                var at = s.Settlement.Tile;
                if (at.Layer != home.Tile.Layer || Camps.DistanceToColony(at) < 8) continue;
                Tune.banditNearRadius = Camps.DistanceToColony(at) + 1;
                if (!Camps.PickTile(at, PlanetTile.Invalid, fs.faction, true, true, out var target, true)
                    || Camps.DistanceToColony(target) >= Camps.DistanceToColony(at)) continue;
                town = s;
                surplus = Mathf.Max(400, SettlementEconomy.TargetGarrison(s, fs) * .6f + 100);
                stock = (float[])s.stock.Clone();
                s.garrison = surplus;
                Require(Military.HasSurplus(s, fs), "source below surplus");
                radius = Tune.banditNearRadius;
                break;
            }
            Require(town != null, "no eligible town with a reachable free corridor tile nearer the colony");
            origins.AddRange(Find.WorldObjects.Settlements.Where(t => t.Spawned && t != Source && t.Tile.Layer == home.Tile.Layer));
            for (tick = 90000; Draw(tick) >= .5f; tick += GenDate.TicksPerDay) { }
            comp.campEver = true;
            comp.campClockStartTick = Now;
            Tune.banditClearChance = 0;
            Chances(1, 0);
            Set(1);
            Trial("positive control", true);
            Clear();
        }

        internal void Tiles(int n, int distant = 0)
        {
            Require(origins.Count >= n + distant, "too few distinct occupant origins");
            var pool = new List<PlanetTile>();
            Territory.PassableWithin(Neighbourhood.Home.Tile, 12, pool);
            near.Clear();
            near.AddRange(pool.Where(t => Camps.NearColony(t) && Camps.TileOk(t)).Take(n));
            far.Clear();
            foreach (var origin in origins)
            {
                if (far.Count >= distant) break;
                Territory.PassableWithin(origin.Tile, 4, pool);
                far.AddRange(pool.Where(t => !Camps.NearColony(t) && !far.Contains(t) && Camps.TileOk(t)).Take(distant - far.Count));
            }
            Require(near.Count == n && far.Count == distant, $"cannot stage {n}/{distant} distinct near/far tiles");
        }

        internal WorldParty Stage(PlanetTile at, int i, bool returning = false, bool sameOrigin = false)
        {
            var p = WorldParty.Launch(LWPartyDefOf.LW_WarBand, Source.Faction, sameOrigin ? Source : origins[i], null, at);
            parties.Add(p.ID);
            p.mission = Camps.Camp;
            p.strength = p.strengthPaid = Mathf.Max(200, Tune.banditStrengthMin);
            p.Tile = at;
            if (returning) p.phase = PartyPhase.Returning;
            else p.campUntilTick = Now + GenDate.TicksPerDay;
            Invalidate.Invoke(null, null);
            return p;
        }

        internal WorldParty Trial(string label, bool allow, int days = 12, bool pity = false, bool daily = false, int? now = null, List<double> timings = null)
        {
            int before = Camps.StatSpawned, previous = Camps.StatPity, count = Camps.CountBands(), local = Camps.CountNear();
            bool ever = comp.campEver;
            var old = WorldParty.All.ToHashSet();
            var rng = RandomState();
            long start = Stopwatch.GetTimestamp();
            if (daily) Camps.DailyStep(comp);
            else Spawn.Invoke(null, new object[] { comp, now ?? tick, days });
            timings?.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Expect(rng == RandomState(), label + " changed random state or depth");
            var added = WorldParty.All.Where(p => !old.Contains(p)).ToArray();
            foreach (var p in added) parties.Add(p.ID);
            int delta = allow ? 1 : 0;
            Expect(Camps.StatSpawned - before == delta && added.Length == delta && Camps.CountBands() == count + delta,
                $"{label} expected {delta} launch, got {Camps.StatSpawned - before}/{added.Length}");
            Expect(Camps.StatPity == previous + (pity ? 1 : 0) && comp.campEver == (ever || allow && !Camps.TestNoColony), label + " pity/flag");
            Expect(Camps.CountNear() == local + (Camps.TestNoColony ? 0 : delta), label + " near reservations");
            foreach (var p in added)
                Expect(Camps.IsCamp(p) && p.originId == Source.ID && p.destinationTile.Valid && Camps.NearColony(p.destinationTile) != Camps.TestNoColony, label + " wrong party, origin or target");
            return added.FirstOrDefault();
        }
    }

    private static void Chances(float near, float far) => (Tune.banditSpawnChanceNear, Tune.banditSpawnChanceFar) = (near, far);

    private static void WithWorld(Action<Fixture> run)
    {
        var f = new Fixture();
        var c = f.comp;
        var home = Neighbourhood.Home;
        Require(c?.CanAllocate == true && home != null && Find.Maps.Count(m => m.IsPlayerHome && m.Tile.Valid) == 1, "need one home and an allocating world");
        c.RebuildIndexes(seedMissing: true);
        Require(Camps.Enabled && Settings.worldParties && PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_WarBand), "camps, workers or peaceful slot unavailable");
        Require(Camps.CountBands() == 0 && Camps.TrafficTiles == 0 && !Camps.TestNoColony && Camps.TestRefusedTiles.Count == 0 && Camps.TestColonyDays == null, "dirty camps, traffic or test overrides");
        var original = (c.campEver, c.campClockStartTick, Settings.figures, Settings.maxParties, Raw(Settings));
        var tuning = (Tune.banditSpawnChanceNear, Tune.banditSpawnChanceFar, Tune.banditClearChance, Tune.banditNearRadius);
        var counters = (Camps.StatSpawned, Camps.StatPity, Camps.StatPursed, Camps.StatReleased, Camps.StatRoams, Camps.StatMessages, Camps.StatChronicled);
        var launched = new Dictionary<string, int>(WorldParty.StatLaunchedBy);
        var saved = c.chronicle.Snapshot();
        var previous = Find.LetterStack.LettersListForReading.ToHashSet();
        var garrisons = c.factionStates.SelectMany(fs => fs.settlements).Distinct().ToDictionary(s => s, s => s.garrison);
        Rand.PushState(1735);
        try
        {
            Settings.figures = false;
            f.Setup(home);
            run(f);
        }
        finally
        {
            f.Clear();
            foreach (var l in Find.LetterStack.LettersListForReading.ToArray())
                if (!previous.Contains(l)) { letters.Add(l.ID); Find.LetterStack.RemoveLetter(l); }
            Expect(letters.Count == 0 && Camps.StatMessages == counters.StatMessages && Camps.StatChronicled == counters.StatChronicled
                && c.chronicle.entries.SequenceEqual(saved.entries), "fixture generated a letter, message or Chronicle event");
            c.chronicle.Restore(saved);
            foreach (var pair in garrisons) pair.Key.garrison = pair.Value;
            (c.campEver, c.campClockStartTick, Settings.figures, Settings.maxParties, _) = original;
            Set(original.Item5);
            (Tune.banditSpawnChanceNear, Tune.banditSpawnChanceFar, Tune.banditClearChance, Tune.banditNearRadius) = tuning;
            (Camps.StatSpawned, Camps.StatPity, Camps.StatPursed, Camps.StatReleased, Camps.StatRoams, Camps.StatMessages, Camps.StatChronicled) = counters;
            WorldParty.StatLaunchedBy.Clear();
            foreach (var pair in launched) WorldParty.StatLaunchedBy.Add(pair.Key, pair.Value);
            Camps.TestNoColony = false;
            Camps.TestColonyDays = null;
            Camps.TestRefusedTiles.Clear();
            Camps.ClearTraffic();
            Rand.PopState();
        }
    }

    private static void Rate(Fixture f)
    {
        foreach (bool near in new[] { true, false })
        {
            Camps.TestNoColony = !near;
            Require(Camps.PickTile(f.Source.Tile, PlanetTile.Invalid, f.Source.Faction, near, true, out _, near), $"no tile for near={near}");
            Chances(near ? 1 : 0, near ? 0 : 1);
            f.Trial("pass control", true);
            f.Clear();
            float p = near ? .1f : .003f;
            Chances(near ? p : 0, near ? 0 : p);
            var ticks = new List<int>();
            var intervals = new HashSet<int>();
            for (int day = 1; day <= 20000 && ticks.Count < factors.Length; day++)
            {
                int tick = day * GenDate.TicksPerDay + GenDate.TicksPerDay / 2;
                float draw = Draw(tick);
                if (intervals.Add(factors.Count(m => draw >= m * p))) ticks.Add(tick);
            }
            Expect(ticks.Count == factors.Length, "missing draw interval");
            int previous = -1;
            foreach (float m in factors)
            {
                Set(m);
                int start = Camps.StatSpawned;
                var decisions = new List<string>();
                foreach (int tick in ticks)
                {
                    float draw = Draw(tick);
                    bool expected = m == 1 ? draw < p : m > 0 && draw < Math.Min(1, p * m);
                    decisions.Add($"{tick}/{draw:R}/{(expected ? 1 : 0)}");
                    f.Trial($"p={p} m={m} tick={tick}", expected, now: tick);
                    f.Clear();
                }
                int total = Camps.StatSpawned - start;
                Record($"rate p={p} m={m} count={total} tick/draw/expected {string.Join(" ", decisions)}");
                Expect(total > previous && (m != 0 || total == 0) && (m != 1 || total > 0), $"p={p} m={m} total {total} after {previous}");
                previous = total;
            }
        }
    }

    // Constrain the real picker, for both a far source and an expired dwell, to one eligible near tile.
    private static PlanetTile Corridor(Fixture f, PlanetTile from, bool alreadyNear)
    {
        Camps.TestRefusedTiles.Clear();
        var pool = new List<PlanetTile>();
        Territory.PassableWithin(from, 16, pool);
        float distance = Camps.DistanceToColony(from);
        var target = pool.Where(t => Camps.DistanceToColony(t) < distance && Find.WorldGrid.ApproxDistanceInTiles(from, t) is >= 3 and <= 12
            && Camps.TileOk(t) && Find.WorldReachability.CanReach(from, t)).OrderBy(Camps.DistanceToColony).FirstOrDefault(PlanetTile.Invalid);
        Require(target.Valid, "no closer free corridor tile");
        Tune.banditNearRadius = alreadyNear ? distance + 1 : (Camps.DistanceToColony(target) + distance) / 2;
        foreach (var t in pool) if (t != target) Camps.TestRefusedTiles.Add(t.tileId);
        Require(Camps.NearColony(from) == alreadyNear && Camps.NearColony(target)
            && Camps.PickTile(from, PlanetTile.Invalid, f.Source.Faction, alreadyNear, true, out var picked) && picked == target
            && !Camps.PickTile(from, PlanetTile.Invalid, f.Source.Faction, alreadyNear, false, out _), "near-only picker control failed");
        return target;
    }

    private static void Caps(Fixture f)
    {
        var cap = AccessTools.Method(typeof(Camps), "ScaledCampCap");
        if (cap != null)
            foreach (var (b, m, expected) in new (int, float, int)[] { (0,3,0), (1,.25f,1), (2,1.25f,3), (6,1.25f,8), (int.MaxValue,3,int.MaxValue) })
                Expect((int)cap.Invoke(null, new object[] { b, m }) == expected, $"cap {b} at {m}");
        f.Tiles(3);
        foreach (var (n, m, allow) in new (int, float, bool)[] { (1,1,true), (1,.5f,false), (2,1.25f,true), (2,1,false), (2,2,true), (3,2,true), (3,1.25f,false) })
        {
            for (int i = 0; i < n; i++) f.Stage(f.near[i], i);
            Expect(Camps.CountNear() == n && Camps.CountBands() == n, "near setup");
            Set(m);
            f.Trial($"near {n} at {m}", allow);
            f.Clear();
        }
        Camps.TestNoColony = true;
        Chances(0, 1);
        f.Tiles(0, 8);
        foreach (var (n, m, allow) in new (int, float, bool)[] { (3,1,true), (3,.5f,false), (6,1.25f,true), (6,1,false), (7,1.25f,true), (8,2,true), (8,1.25f,false) })
        {
            for (int i = 0; i < n; i++) f.Stage(f.far[i], i, returning: true);
            Expect(Camps.CountNear() == 0 && Camps.CountBands() == n, "returning setup");
            Set(m);
            f.Trial($"world {n} at {m}", allow);
            f.Clear();
        }
        Camps.TestNoColony = false;
        foreach (bool fallback in new[] { true, false })
        {
            Chances(0, fallback ? 0 : 1);
            f.Tiles(2);
            foreach (float m in new[] { 1.25f, 1f })
            {
                for (int i = 0; i < 2; i++) f.Stage(f.near[i], i);
                if (!fallback) Corridor(f, f.Source.Tile, false);
                Expect(Camps.CountNear() == 2 && Camps.CountBands() == 2, "placement setup");
                f.comp.campEver = false;
                Set(m);
                f.Trial($"fallback={fallback} at {m}", m > 1, pity: fallback && m > 1);
                f.Clear();
                Camps.TestRefusedTiles.Clear();
                Tune.banditNearRadius = f.radius;
            }
        }

        Chances(1, 0);
        Set(2);
        f.comp.campEver = true;
        f.Trial("budget control", true);
        f.Clear();
        int max = Settings.maxParties;
        Settings.maxParties = Enumerable.Range(1, max).Last(v => PartyBudget.PeacefulCeiling(v) == WorldParty.All.Count);
        Expect(!PartyBudget.CanLaunchPeaceful() && PartyBudget.CanLaunchNpc(), "peaceful budget setup");
        f.Trial("peaceful ceiling", false);
        f.comp.campEver = false;
        int prior = Camps.StatPity;
        var launched = f.Trial("pity at peaceful ceiling", true, pity: true);
        int near = launched != null && Camps.NearColony(launched.destinationTile) ? 1 : 0;
        Expect(UpgradeChecks.PityLaunched(near, Camps.StatPity - prior, f.comp.campEver) &&
            !UpgradeChecks.PityLaunched(0, 0, false) && !UpgradeChecks.PityLaunched(0, 1, true) &&
            !UpgradeChecks.PityLaunched(1, 0, true) && !UpgradeChecks.PityLaunched(1, 1, false),
            "upgrade missed pity or credited unrelated traffic");
        f.Clear();
        f.Trial("no repeat at peaceful ceiling", false);
        Settings.maxParties = max;
        f.Trial("budget restored", true);
        f.Clear();
        f.Stage(f.near[0], 0, sameOrigin: true);
        f.Trial("occupied origin", false);
        f.Clear();
        f.Trial("origin restored", true);
        f.Clear();

        var pool = new List<PlanetTile>();
        Territory.PassableWithin(f.Source.Tile, 5, pool);
        var from = pool.FirstOrDefault(t => Camps.TileOk(t) && Camps.DistanceToColony(t) >= 8 && !f.near.Contains(t), PlanetTile.Invalid);
        Require(from.Valid, "no free dwell outside the radius");
        foreach (var (n, m, here, allow) in new (int, float, bool, bool)[] { (1,1,false,true), (1,.5f,false,false), (2,1.25f,false,true), (2,1,false,false), (0,0,false,false), (0,0,true,false) })
        {
            Set(m);
            for (int i = 0; i < n; i++) f.Stage(f.near[i], i);
            WorldParty p = f.Stage(from, n, sameOrigin: true);
            var target = Corridor(f, from, here);
            Expect(Camps.CountNear() == n + (here ? 1 : 0) && Camps.CountBands() == n + 1, "roam setup");
            int tick = Now;
            while (Draw(Gen.HashCombineInt(p.ID, tick), 0x4c570ba5) >= .4f) tick++;
            p.campUntilTick = tick;
            var rng = RandomState();
            int before = Camps.StatRoams;
            Camps.Step(p, tick);
            Expect(rng == RandomState() && Camps.StatRoams == before + (allow ? 1 : 0) && !p.Destroyed && !p.Camping
                && (allow ? p.phase == PartyPhase.Outbound && p.destinationTile == target : p.phase == PartyPhase.Returning), $"roam {n} at {m} here={here} expected {allow}");
            f.Clear();
            Camps.TestRefusedTiles.Clear();
            Tune.banditNearRadius = f.radius;
        }
    }

    private static void Lifecycle(Fixture f)
    {
        Set(Maximum);
        foreach (int day in new[] { 1, 2, 3 })
        {
            f.Trial($"startup day {day}", day == 3, day);
            f.Clear();
        }
        Chances(0, 0);
        foreach (var (m, day) in new (float, int)[] { (.5f,24), (1,12), (1.25f,10), (2,6), (3,4) })
        {
            if (m > Maximum) continue;
            Set(m);
            f.comp.campEver = false;
            f.Trial($"early {m}", false, day - 1);
            f.Clear();
            f.comp.campEver = false;
            f.Trial($"due {m}", true, day, pity: true);
            f.Clear();
            f.Trial($"replay {m}", false, day);
            f.Clear();
            f.comp.campEver = false;
            f.Trial($"flag cleared {m}", true, day, pity: true);
            f.Clear();
        }
        Chances(1, 0);
        Set(0);
        f.comp.campClockStartTick = -1;
        f.comp.campEver = false;
        f.Trial("zero", false, daily: true);
        Expect(!Camps.Enabled && f.comp.campClockStartTick == -1, "zero started the clock");
        Set(1);
        Chances(0, 0);
        f.Trial("start clock", false, daily: true);
        int start = f.comp.campClockStartTick;
        Expect(Camps.Enabled && start == Now, "the clock did not start");
        Camps.TestColonyDays = 12;
        Chances(0, 0);
        var band = f.Trial("resume clock", true, pity: true, daily: true);
        Expect(f.comp.campClockStartTick == start, "clock reset on resume");
        if (band != null)
        {
            Set(0);
            band.Tile = band.destinationTile;
            band.campUntilTick = Now + GenDate.TicksPerDay;
            Invalidate.Invoke(null, null);
            f.Trial("zero with existing camp", false, daily: true);
            band.campEngagedTick = Now;
            Camps.Step(band, Now);
            Expect(band.campEngagedTick == Now && band.Camping && !band.Destroyed, "zero ended fight");
            band.campEngagedTick = -1;
            Camps.Step(band, Now);
            Expect(!band.Destroyed && !band.Camping && band.phase == PartyPhase.Returning && band.Origin == f.Source, "failed to release");
        }
        f.Clear();
        Set(Maximum);
        Chances(1, 0);
        f.comp.campClockStartTick = -1;
        f.comp.campEver = false;
        using (SimClock.History(-GenDate.TicksPerDay)) f.Trial("history", false, daily: true);
        Expect(f.comp.campClockStartTick == -1 && !f.comp.campEver, "history changed clock or flag");
    }

    private static void Cost(Fixture f)
    {
        Set(Maximum);
        Camps.TestColonyDays = 12;
        int near = (int)(2 * Maximum), world = (int)(6 * Maximum);
        f.Tiles(near, world - near);
        foreach (int n in new[] { near - 1, near })
        {
            var samples = new List<double>();
            for (int i = -3; i < 30; i++)
            {
                int count = 0;
                foreach (var tile in f.near.Take(n).Concat(f.far)) f.Stage(tile, count++);
                Require(PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_WarBand), "no peaceful room after staging");
                Expect(Camps.Live == count && Camps.CountBands() == count && Camps.CountNear() == n, "cost setup");
                f.Trial($"cost {n}/{count}", n < near, daily: true, timings: i < 0 ? null : samples);
                Expect(Camps.Live == count && Camps.CountNear() == near && Camps.CountBands() == world, "cost result");
                f.Clear();
            }
            Report($"capacity {n}/{n + world - near}", samples);
        }
    }

    private static void Report(string name, List<double> samples, bool check = true, bool peak = true)
    {
        if (samples.Count == 0) { Expect(!check, name + " missing samples"); return; }
        samples.Sort();
        int n = samples.Count;
        double median = (samples[n/2] + samples[(n-1)/2]) / 2, p95 = samples[(int)Math.Ceiling(.95 * n) - 1], max = samples[^1];
        Record($"{name} n={n} median={median:F4} p95={p95:F4} max={max:F4} ms sorted={string.Join(",", samples.Select(x => x.ToString("F4")))}");
        if (check) Expect(p95 <= 10 && (!peak || max <= 40), $"{name} p95={p95:F3} max={max:F3} ms over budget");
    }

    // Only the two live plans install timers. Keep day buckets across the halfway reload, without world references.
    private sealed class Day
    {
        internal int tries, all;
        internal double tryMs, allMs;
    }

    private static readonly Dictionary<int, Day> ambush = new();
    private static readonly List<double> launches = new(), idle = new();
    private static float requested, initial;
    private static int firstDay, homeTile, initialCampClock, hourly, daily, beforeReload, firstNear = -1;
    private static (int near, int world) dailyPeak, hourlyPeak, launchPeak;
    private static Harmony observers;

    private static void RegisterExtreme()
    {
        requested = AutoTest.Plan switch { "settings3x" => 3, "settings2x" => 2, _ => 0 };
        AutoTest.OnBegin.Add(() =>
        {
            initial = Raw(Settings);
            initialCampClock = LivingWorldComponent.Instance.campClockStartTick;
            Set(requested);
            firstDay = GenDate.DaysPassed;
            homeTile = Neighbourhood.Home?.Tile.tileId ?? -1;
            CheckExtreme("begin");
            observers = new Harmony("urekd.livingworld.settings.extreme");
            HarmonyMethod Hook(string name) => new(typeof(SettingsChecks), name);
            observers.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.Kill)), prefix: Hook(nameof(Survive)));
            observers.Patch(AccessTools.Method(typeof(Camps), nameof(Camps.DailyStep)), Hook(nameof(StartDay)), Hook(nameof(EndDay)));
            foreach (string method in new[] { "TryAmbush", "AmbushAll" })
                observers.Patch(AccessTools.Method(typeof(Camps), method), Hook(nameof(StartAmbush)), Hook(nameof(EndAmbush)));
        });
        AutoTest.Hourly.Add(() => { hourly++; Observe(ref hourlyPeak); });
        RequireRoundTrip(() =>
        {
            CheckExtreme("before save");
            beforeReload = launches.Count + idle.Count;
        }, () => CheckExtreme("reload"));
        AutoTest.DailyMetrics.Add(() =>
        {
            daily++;
            Observe(ref dailyPeak);
            if (firstNear < 0 && Camps.Camped().Any(p => Camps.NearColony(p.Tile))) firstNear = GenDate.DaysPassed - firstDay;
            return $"settings first-near={firstNear} factor={Value(Settings)}";
        });
        AutoTest.Checks.Add(ExtremeResults);
    }

    private static void CheckExtreme(string phase)
    {
        float actual = Value(LivingWorldMod.Settings);
        Record($"{phase} requested={requested} effective={actual}");
        Expect(actual == requested, $"{phase} effective {actual} expected {requested}");
        Expect(Neighbourhood.Home != null && Camps.Enabled == (requested > 0), phase + " missing home or wrong camp state");
        if (requested == 0) Expect(LivingWorldComponent.Instance.campClockStartTick == initialCampClock, phase + " disabled camp clock changed");
    }

    private static bool Survive(Pawn __instance) => !(__instance.Faction == Faction.OfPlayer && __instance.RaceProps.Humanlike);

    private static void Observe(ref (int near, int world) peak)
    {
        if (Neighbourhood.Home?.Tile.tileId != homeTile && !problems.Contains("lost home")) problems.Add("lost home");
        peak = (Math.Max(peak.near, Camps.CountNear()), Math.Max(peak.world, Camps.CountBands()));
    }

    private static void StartDay(out (int count, long start) __state) => __state = (Camps.StatSpawned, Stopwatch.GetTimestamp());

    private static void EndDay((int count, long start) __state)
    {
        double ms = Stopwatch.GetElapsedTime(__state.start).TotalMilliseconds;
        bool launched = Camps.StatSpawned > __state.count;
        (launched ? launches : idle).Add(ms);
        if (launched) Observe(ref launchPeak);
        int clock = LivingWorldComponent.Instance.campClockStartTick;
        if (requested == 0) Expect(!Camps.Enabled && !launched && clock == initialCampClock, "disabled camps ran");
        else Expect(Camps.Enabled && clock >= 0, "inactive live step");
        Record($"day={GenDate.DaysPassed} step={ms:F4} launch={launched} near={Camps.CountNear()} world={Camps.CountBands()}");
    }

    private static void StartAmbush(out long __state) => __state = Stopwatch.GetTimestamp();

    private static void EndAmbush(MethodBase __originalMethod, long __state)
    {
        double ms = Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
        int day = GenDate.DaysPassed;
        if (!ambush.TryGetValue(day, out var a)) ambush[day] = a = new Day();
        if (__originalMethod.Name == "TryAmbush") { a.tries++; a.tryMs += ms; }
        else { a.all++; a.allMs += ms; }
    }

    private static IEnumerable<string> ExtremeResults()
    {
        try
        {
            var c = LivingWorldComponent.Instance;
            int towns = c.factionStates.Where(fs => Camps.Eligible(fs.faction)).Sum(fs => fs.settlements.Count(s => s.Active && s.Settlement.Spawned && Camps.NearColony(s.Settlement.Tile)));
            Record($"towns={towns} first-near={firstNear} spawned={Camps.StatSpawned} pity={Camps.StatPity} daily={daily}/{dailyPeak} hourly={hourly}/{hourlyPeak} launches={launchPeak} beforeReload={beforeReload}");
            Expect(daily == 30 && hourly >= 30 * 24 && beforeReload > 0 && beforeReload < launches.Count + idle.Count
                && launches.Count + idle.Count == 30 && launches.Count == Camps.StatSpawned, "missing steps or occupancy samples");
            foreach (var peak in new[] { dailyPeak, hourlyPeak, launchPeak })
                Expect(peak.near <= 2 * requested && peak.world <= 6 * requested, $"peak {peak} exceeds limits");
            Expect(requested == 0 ? Camps.StatSpawned == 0 && Camps.StatPity == 0 && Camps.CountBands() == 0 && !Camps.Enabled && c.campClockStartTick == initialCampClock
                : Camps.StatSpawned > 0 && ambush.Values.Any(a => a.tries > 0) && ambush.Values.Any(a => a.all > 0), "unexpected launches or missing ambush calls");
            Report("daily", launches.Concat(idle).ToList());
            Report("launch", launches, false);
            Report("idle", idle, false);
            var totals = new List<double>();
            for (int d = firstDay; d <= GenDate.DaysPassed; d++)
            {
                var a = ambush.GetValueOrDefault(d) ?? new Day();
                Record($"day={d} TryAmbush={a.tries}/{a.tryMs:F4} AmbushAll={a.all}/{a.allMs:F4} calls/ms");
                totals.Add(a.tryMs + a.allMs);
            }
            Report("ambush", totals, peak: false);
        }
        finally
        {
            Set(initial);
            observers?.UnpatchAll(observers.Id);
        }
        return Results();
    }
}
