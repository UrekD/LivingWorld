using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.CommsHubChecks;

namespace LivingWorld.Testing;

// Settings-window search tour: rows come from the real dialog's draw; expectations are the inventory below plus
// the production helpers' texts (the helpers themselves are the settings plan's job).
public static partial class UiTour
{
    private const string SearchFilteredStep = "settings-search-filtered";
    private const string SearchLabelMatchStep = "settings-search-labelmatch";
    private const string SearchExactLabelStep = "settings-search-exactlabel";
    private const string SearchEmptyStep = "settings-search-empty";
    private const string SearchClearedStep = "settings-search-cleared";

    // The checkbox inventory as the window must show it unfiltered — independent of the production index on purpose.
    private static readonly string[] SearchToggleKeys =
    {
        "LW_Settings_Economy", "LW_Settings_Diplomacy", "LW_Settings_Warfare", "LW_Settings_Conquest", "LW_Settings_Tributaries",
        "LW_Settings_HireBands", "LW_Settings_ArmsTrade", "LW_Settings_DrugEpidemics", "LW_Settings_SilentTowns", "LW_Settings_Sieges", "LW_Settings_TownThreats", "LW_Settings_ReclaimWars",
        "LW_Settings_Expansion", "LW_Settings_Frontier", "LW_Settings_FactionsLearn", "LW_Settings_Parties", "LW_Settings_WarBands", "LW_Settings_AidFromTowns",
        "LW_Settings_RequestedCaravansWalk", "LW_Settings_ArrivalHolds", "LW_Settings_Markets", "LW_Settings_Figures", "LW_Settings_QuestsReadWorld",
        "LW_Settings_PurchaseOrders", "LW_Settings_Borders", "LW_Settings_Roads", "LW_Settings_RoadContracts", "LW_Settings_TownMaps",
        "LW_Settings_FriendsInside", "LW_Settings_Hostages", "LW_Settings_Abroad", "LW_Settings_Bounties", "LW_Settings_WarDead",
        "LW_Settings_Faiths", "LW_Settings_FaithSpread", "LW_Settings_Xenotypes", "LW_Settings_NpcVisitors",
        "LW_Settings_ShowRobberyReports", "LW_Settings_ShowRoadHistory", "LW_Settings_ShowVisitorRecalls",
        "LW_Settings_PerfLog", "LW_Settings_RuntimeCompat",
    };

    private static Dialog_ModSettings searchDialog;
    private static LivingWorldMod searchMod;
    private static bool originalRoads;
    private static readonly List<string> searchDrawn = new();
    // Checkbox labels only: the drawn-vs-searchable check reads this list, not every drawn row.
    private static readonly List<string> searchCheckboxLabels = new();
    private static bool searchWatching;
    private static string searchPhase;
    private static readonly List<(string kind, Rect rect)> searchRects = new();
    private static string searchTypeQuery;
    private static bool searchClickClear;
    private static int searchTypeInjections, searchClearInjections;
    private static LoadedLanguage searchLangSaved;
    private static bool searchLangSwapped;

    [HarmonyPatch]
    private static class SettingsSearchHooks
    {
        private static bool Prepare() =>
            (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        private static Harmony hooks;

        [HarmonyPostfix, HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static void Register(bool __runOriginal)
        {
            if (!__runOriginal || steps.Count == 0 || steps[0].name != "map"
                || firstTraceStep < 0 || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
            Install();
            steps.Insert(endTraceStep++, (SearchFilteredStep, ShowSearchFiltered));
            steps.Insert(endTraceStep++, (SearchLabelMatchStep, ShowSearchLabelMatch));
            steps.Insert(endTraceStep++, (SearchExactLabelStep, ShowSearchExactLabel));
            steps.Insert(endTraceStep++, (SearchEmptyStep, ShowSearchEmpty));
            steps.Insert(endTraceStep++, (SearchClearedStep, ShowSearchCleared));
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static void Focus(Exception __exception)
        {
            if (__exception != null || Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_SETTINGS_SEARCH_ONLY") != "1"
                || !steps.Any(s => s.name == SearchFilteredStep)) return;
            steps.RemoveAll(s => s.name != SearchFilteredStep && s.name != SearchLabelMatchStep && s.name != SearchExactLabelStep
                && s.name != SearchEmptyStep && s.name != SearchClearedStep);
            (firstTraceStep, endTraceStep) = (0, steps.Count);
        }

        // Byref-typed hooks need the runtime Patch helper (a Harmony attribute cannot express bool&); unpatched in SearchCleanup.
        private static void Install()
        {
            hooks = new Harmony("urekd.livingworld.tour.settingssearch");
            void Patch(Type type, string method, string prefix = null, string postfix = null, Type[] args = null) =>
                hooks.Patch(AccessTools.Method(type, method, args),
                    prefix == null ? null : new HarmonyMethod(typeof(SettingsSearchHooks), prefix),
                    postfix == null ? null : new HarmonyMethod(typeof(SettingsSearchHooks), postfix));
            Patch(typeof(LivingWorldMod), nameof(LivingWorldMod.DoSettingsWindowContents), nameof(BeginSettings), nameof(EndSettings));
            Patch(typeof(Listing_Standard), "CheckboxLabeled", nameof(Checkbox),
                args: new[] { typeof(string), typeof(bool).MakeByRefType(), typeof(string), typeof(float), typeof(float) });
            Patch(typeof(Listing_Standard), "Label", postfix: nameof(Label), args: new[] { typeof(string), typeof(float), typeof(TipSignal?) });
            Patch(typeof(Listing_Standard), "ButtonTextLabeled", nameof(ButtonLabeled),
                args: new[] { typeof(string), typeof(string), typeof(TextAnchor), typeof(string), typeof(string) });
            Patch(typeof(Listing_Standard), "ButtonText", nameof(Button), args: new[] { typeof(string), typeof(string), typeof(float) });
            Patch(typeof(Listing_Standard), "TextEntryLabeled", nameof(Field), args: new[] { typeof(string), typeof(string), typeof(int) });
            Patch(typeof(Widgets), "CheckboxLabeled", prefix: nameof(CheckRect),
                args: new[] { typeof(Rect), typeof(string), typeof(bool).MakeByRefType(), typeof(bool), typeof(Texture2D), typeof(Texture2D), typeof(bool), typeof(bool) });
            Patch(typeof(Widgets), "HorizontalSlider", prefix: nameof(SliderRect),
                args: new[] { typeof(Rect), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(string), typeof(string), typeof(string), typeof(float) });
            Patch(typeof(Widgets), "TextEntryLabeled", postfix: nameof(FieldResult), args: new[] { typeof(Rect), typeof(string), typeof(string) });
            Patch(typeof(Widgets), "ButtonText", postfix: nameof(ButtonResult),
                args: new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) });
        }

        internal static void Uninstall()
        {
            hooks?.UnpatchAll(hooks.Id);
            hooks = null;
        }

        private static void BeginSettings(LivingWorldMod __instance, Rect inRect)
        {
            if (searchDialog == null || __instance != searchMod || Find.WindowStack.currentlyDrawnWindow != searchDialog
                || !Find.WindowStack.CurrentWindowGetsInput) return;
            searchWatching = true;
            searchDrawn.Clear();
            searchCheckboxLabels.Clear();
            searchRects.Clear();
        }

        private static void EndSettings(LivingWorldMod __instance)
        {
            if (!searchWatching || __instance != searchMod) return;
            searchWatching = false;
            if (waitingForRepaint) EvaluateSearch();
        }

        private static void Checkbox(string label)
        {
            Row(label);
            if (searchWatching && label != null) searchCheckboxLabels.Add(label);
        }

        private static void Label(string label, Rect __result) { Row(label); Recture("label", __result); }

        private static void ButtonLabeled(string label) => Row(label);

        private static void Button(string label) => Row(label);

        private static void Field(string label) => Row(label);

        // The injected query rides the real TextEntryLabeled result, so the production assignment acts on it.
        private static void FieldResult(Rect rect, string label, ref string __result)
        {
            Recture("field", rect);
            if (searchWatching && searchTypeQuery != null
                && (label == "LW_Settings_Search" || label == "LW_Settings_Search".Translate().Resolve()))
            {
                __result = searchTypeQuery;
                searchTypeQuery = null;
                searchTypeInjections++;
            }
        }

        private static void ButtonResult(Rect rect, string label, bool drawBackground, bool doMouseoverSound, bool active, TextAnchor? overrideTextAnchor, ref bool __result)
        {
            Recture("button", rect);
            if (searchWatching && searchClickClear
                && (label == "LW_Settings_SearchClear" || label == "LW_Settings_SearchClear".Translate().Resolve()))
            {
                __result = true;
                searchClickClear = false;
                searchClearInjections++;
            }
        }

        private static void CheckRect(Rect rect) => Recture("checkbox", rect);

        private static void SliderRect(Rect rect) => Recture("slider", rect);

        private static void Recture(string kind, Rect rect)
        {
            if (searchWatching) searchRects.Add((kind, rect));
        }

        private static void Row(string label)
        {
            if (searchWatching && label != null) searchDrawn.Add(label);
        }
    }

    private static void ShowSearchFiltered()
    {
        CloseDialogs();
        CameraJumper.TryHideWorld();
        searchMod = LoadedModManager.GetMod<LivingWorldMod>();
        originalRoads = LivingWorldMod.Stored.roads;
        LivingWorldMod.Stored.roads = false; // the Road contracts row shows its inactive reason in this shot
        searchDialog = new Dialog_ModSettings(searchMod);
        searchPhase = SearchFilteredStep;
        // Hold through the label-match step (the next one), not the cleared one.
        HoldTraceFixture(SearchCleanup, SearchLabelMatchStep);
        ExpectTraceRepaint(searchDialog, visible => SearchRowsMatch(SearchFilteredStep, visible));
        searchTypeQuery = "road";
        Find.WindowStack.Add(searchDialog);
        Log.Message("[LivingWorld:ui] settings-search filtered query=road roadsOff=1 drawn=0");
    }

    // A query matching only the live formatted label — no alias, and the cached label carries a placeholder.
    private static void ShowSearchLabelMatch()
    {
        Expect(searchDialog?.IsOpen == true, "the search dialog did not survive the filtered capture hold");
        keepTraceThrough = SearchExactLabelStep;
        searchPhase = SearchLabelMatchStep;
        searchTypeQuery = "bandit camp frequency";
        ExpectTraceRepaint(searchDialog, visible => SearchRowsMatch(SearchLabelMatchStep, visible));
        Log.Message("[LivingWorld:ui] settings-search labelmatch query=bandit camp frequency");
    }

    // A query equal to the row's own translated label must keep the row (exact match over the searchable index).
    private static void ShowSearchExactLabel()
    {
        Expect(searchDialog?.IsOpen == true, "the search dialog did not survive the label-match capture hold");
        keepTraceThrough = SearchEmptyStep;
        searchPhase = SearchExactLabelStep;
        string query = "LW_Settings_Frontier".Translate().Resolve();
        searchTypeQuery = query;
        ExpectTraceRepaint(searchDialog, visible => SearchRowsMatch(SearchExactLabelStep, visible));
        Log.Message($"[LivingWorld:ui] settings-search exactlabel query={query}");
    }

    private static void ShowSearchEmpty()
    {
        Expect(searchDialog?.IsOpen == true, "the search dialog did not survive the first capture hold");
        // Hold through the cleared step, the next one.
        keepTraceThrough = SearchClearedStep;
        searchPhase = SearchEmptyStep;
        searchTypeQuery = "qzxv-no-such-setting";
        ExpectTraceRepaint(searchDialog, visible => SearchRowsMatch(SearchEmptyStep, visible));
        Log.Message("[LivingWorld:ui] settings-search empty query=qzxv-no-such-setting");
    }

    private static void ShowSearchCleared()
    {
        Expect(searchDialog?.IsOpen == true, "the search dialog did not survive the empty capture hold");
        // Switch language: the search cache keys on the language identity, so the index must follow on its own.
        searchLangSaved = LanguageDatabase.activeLanguage;
        LoadedLanguage other = LanguageDatabase.AllLoadedLanguages.FirstOrDefault(l => !ReferenceEquals(l, searchLangSaved));
        if (other != null)
        {
            LanguageDatabase.activeLanguage = other;
            searchLangSwapped = true;
            Log.Message($"[LivingWorld:ui] settings-search language swapped to {other.folderName}");
        }
        else Log.Message("[LivingWorld:ui] settings-search language check skipped: only one language loaded");
        // The clear click rides the real button result, so the production clear handler must act on it.
        searchClickClear = true;
        searchPhase = SearchClearedStep;
        ExpectTraceRepaint(searchDialog, visible => SearchRowsMatch(SearchClearedStep, visible));
        Log.Message("[LivingWorld:ui] settings-search cleared");
    }

    private static void SearchCleanup()
    {
        searchWatching = false;
        SettingsSearchHooks.Uninstall();
        if (searchMod != null)
        {
            LivingWorldMod.Stored.roads = originalRoads;
            Traverse.Create(searchMod).Field("settingsSearch").SetValue(null);
        }
        if (searchLangSwapped) LanguageDatabase.activeLanguage = searchLangSaved;
        if (searchDialog != null && Find.WindowStack.IsOpen(searchDialog)) Find.WindowStack.TryRemove(searchDialog, false);
        searchDialog = null;
        Log.Message($"[LivingWorld:ui] settings-search cleanup drawn={searchDrawn.Count} rects={searchRects.Count} typed={searchTypeInjections} cleared={searchClearInjections}");
    }

    // Expected rows per phase: witness literals plus the production helpers' texts; here the window must draw
    // exactly what the helpers return (their correctness is the settings plan's job).
    private static List<string> SearchExpected(string phase)
    {
        var expected = new List<string> { "LW_Settings_Search".Translate().Resolve() };
        // the clear button only draws while a query is set The complete displayed note, multiline when known adapter limitations join it.
        if (phase != SearchClearedStep) expected.Add("LW_Settings_SearchClear".Translate().Resolve());
        string note = SettingsSearch.IntegrationNote(IncompatibleMods.Lines());
        if (note != null) expected.Add(note);
        var (ideology, biotech, classic) = SettingsSearch.WindowFlags();
        var s = LivingWorldMod.Stored;
        if (phase == SearchFilteredStep)
        {
            expected.Add("LW_Settings_Roads".Translate().Resolve());
            expected.Add("LW_Settings_RoadContracts".Translate().Resolve());
            string reason = SettingsSearch.ReasonText("LW_Settings_RoadContracts", s, ideology, biotech, classic);
            string stored = SettingsSearch.StoredChoice("LW_Settings_RoadContracts", s, ideology, biotech, classic);
            Expect(reason != null && stored != null, "the filtered shot lost its inactive reason or stored choice");
            expected.Add(reason);
            expected.Add(stored);
        }
        else if (phase == SearchLabelMatchStep)
        {
            expected.Add("LW_Settings_BanditCampFrequency".Translate(s.BanditCampFrequency.ToString("0.##")).Resolve());
        }
        else if (phase == SearchExactLabelStep)
        {
            expected.Add("LW_Settings_Frontier".Translate().Resolve());
        }
        else if (phase == SearchEmptyStep)
        {
            expected.Add(SettingsSearch.NoneText("qzxv-no-such-setting"));
        }
        return expected.Where(e => e != null).ToList();
    }

    // Every drawn rect must be positive-size and within the measured scroll content — nothing clipped or unreachable.
    private static bool SearchRectsValid()
    {
        if (searchRects.Count == 0) return false;
        float height = Traverse.Create(searchMod).Field("settingsHeight").GetValue<float>();
        foreach (var (kind, rect) in searchRects)
            if (rect.width <= 0f || rect.height <= 0f || rect.yMin < -1f || rect.yMax > height + 2f) return false;
        return true;
    }

    // Every drawn checkbox must be a searchable setting: a control missing from the index vanishes under search.
    // Drawn side = captured checkbox labels; searchable side = the production index's resolved labels.
    private static bool CheckboxesSearchable()
    {
        var searchable = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in SettingsSearch.Keys()) searchable.Add(SettingsSearch.LabelOf(key));
        foreach (string label in searchCheckboxLabels)
            if (!searchable.Contains(label)) return false;
        return true;
    }

    private static bool SearchRowsMatch(string phase, IReadOnlyList<string> visible)
    {
        if (!SearchRectsValid()) return false;
        if (!CheckboxesSearchable()) return false;
        var drawn = visible.ToHashSet();
        var expected = SearchExpected(phase);
        foreach (string row in expected)
            if (!drawn.Contains(row)) return false;
        if (phase == SearchFilteredStep)
        {
            // Filtering removed the rows the query does not match: a non-matching toggle stays out.
            return !drawn.Contains("LW_Settings_Diplomacy".Translate().Resolve());
        }
        if (phase == SearchLabelMatchStep)
        {
            // Only the live-label row survives, with its frequency slider drawn inside the row.
            if (drawn.Contains("LW_Settings_Roads".Translate().Resolve())) return false;
            return searchRects.Any(r => r.kind == "slider");
        }
        if (phase == SearchExactLabelStep)
        {
            // The exact-label query keeps its own row; a non-matching row stays out.
            if (!drawn.Contains("LW_Settings_Frontier".Translate().Resolve())) return false;
            return !drawn.Contains("LW_Settings_Roads".Translate().Resolve());
        }
        if (phase == SearchEmptyStep)
        {
            foreach (string key in SearchToggleKeys)
                if (drawn.Contains(key.Translate().Resolve()) || drawn.Contains(SettingsSearch.LabelOf(key))) return false;
            return true;
        }
        foreach (string key in SearchToggleKeys)
            if (!drawn.Contains(key.Translate().Resolve()) && !drawn.Contains(SettingsSearch.LabelOf(key))) return false;
        if (drawn.Contains("LW_Settings_AnomalyTowns".Translate().Resolve()) != ModsConfig.AnomalyActive) return false;
        if (drawn.Contains("LW_Settings_TownPatients".Translate().Resolve()) != TownPatients.Active) return false;
        if (!searchRects.Any(r => r.kind == "slider") || !searchRects.Any(r => r.kind == "field")) return false;
        return !drawn.Contains(SettingsSearch.NoneText("qzxv-no-such-setting"));
    }

    private static void EvaluateSearch()
    {
        var visible = searchDrawn.ToList();
        bool ok = SearchRowsMatch(searchPhase, visible);
        // The injection counters prove the typed text and clear click went through the real widgets.
        if (ok && searchPhase == SearchFilteredStep) ok = searchTypeInjections >= 1;
        if (ok && searchPhase == SearchLabelMatchStep) ok = searchTypeInjections >= 2;
        if (ok && searchPhase == SearchExactLabelStep) ok = searchTypeInjections >= 3;
        if (ok && searchPhase == SearchEmptyStep) ok = searchTypeInjections >= 4;
        if (ok && searchPhase == SearchClearedStep) ok = searchTypeInjections >= 4 && searchClearInjections >= 1;
        Log.Message($"[LivingWorld:ui] settings-search phase={searchPhase} drawn={visible.Count} typed={searchTypeInjections} clearClicks={searchClearInjections} match={ok} rows={string.Join(" | ", visible)}");
        if (!ok) nextFrame = () => throw new InvalidOperationException($"settings-search {searchPhase} drew {string.Join(" | ", visible)}");
        else TraceRepaint(searchDialog, visible);
    }
}