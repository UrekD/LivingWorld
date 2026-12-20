using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.CommsHubChecks;

namespace LivingWorld.Testing;

// v0.5 5.5 SS1–SS3 (roadmap G10/G11/I13): the settings-window search tour. Three held shots: a query filtering the
// rows (with one prerequisite switched off so an inactive reason shows), a query with no match, and the cleared list.
// The rows are collected from the real draw of the real dialog; the expectation is the independent inventory below
// plus the production helpers' own texts (the helpers themselves are checked by the settings plan).
public static partial class UiTour
{
    private const string SearchFilteredStep = "settings-search-filtered";
    private const string SearchLabelMatchStep = "settings-search-labelmatch";
    private const string SearchExactLabelStep = "settings-search-exactlabel";
    private const string SearchEmptyStep = "settings-search-empty";
    private const string SearchClearedStep = "settings-search-cleared";

    // The checkbox inventory as the window must show it when nothing is filtered (independent of the production
    // index). Fix R5 (v0.5 round 1): the four experimental rows the window draws (Frontier expeditions, the three
    // display toggles) belong to the witness too — they were drawn but never indexed, so search dropped them.
    private static readonly string[] SearchToggleKeys =
    {
        "LW_Settings_Economy", "LW_Settings_Diplomacy", "LW_Settings_Warfare", "LW_Settings_Conquest", "LW_Settings_Tributaries",
        "LW_Settings_HireBands", "LW_Settings_ArmsTrade", "LW_Settings_Sieges", "LW_Settings_BanditCamps", "LW_Settings_ReclaimWars",
        "LW_Settings_Expansion", "LW_Settings_Frontier", "LW_Settings_FactionsLearn", "LW_Settings_Parties", "LW_Settings_WarBands", "LW_Settings_AidFromTowns",
        "LW_Settings_RequestedCaravansWalk", "LW_Settings_ArrivalHolds", "LW_Settings_Markets", "LW_Settings_Figures", "LW_Settings_QuestsReadWorld",
        "LW_Settings_PurchaseOrders", "LW_Settings_Borders", "LW_Settings_Roads", "LW_Settings_RoadContracts", "LW_Settings_TownMaps",
        "LW_Settings_FriendsInside", "LW_Settings_Hostages", "LW_Settings_Abroad", "LW_Settings_Bounties", "LW_Settings_WarDead",
        "LW_Settings_Faiths", "LW_Settings_Xenotypes", "LW_Settings_NpcVisitors",
        "LW_Settings_ShowRobberyReports", "LW_Settings_ShowRoadHistory", "LW_Settings_ShowVisitorRecalls",
        "LW_Settings_PerfLog", "LW_Settings_RuntimeCompat",
    };

    private static Dialog_ModSettings searchDialog;
    private static LivingWorldMod searchMod;
    private static bool originalRoads;
    private static readonly List<string> searchDrawn = new();
    // Fix R5: the checkbox labels only — the drawn-vs-searchable comparison reads this, not every drawn row.
    private static readonly List<string> searchCheckboxLabels = new();
    private static bool searchWatching;
    private static string searchPhase;
    // v0.5 5.5 fix R9: rectangle capture for the grouped and direct controls, and the injected real-widget input.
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

        // The byref-typed row hooks go through the runtime Patch helper (an attribute cannot express bool&),
        // the same pattern UiTour.Settings uses. Everything is unpatched again in SearchCleanup.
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
            // Fix R9: the widget-level rects (grouped checkboxes, direct sliders) and the injected real-widget input.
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

        // Fix R9: the injected real-widget input — the typed text and the clear click pass through the production
        // widget calls, so the production assignment and the clear handler must be there to act on them.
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
        // Fix R3: hold through the LABEL-MATCH step (the one right after this), not the cleared one.
        HoldTraceFixture(SearchCleanup, SearchLabelMatchStep);
        ExpectTraceRepaint(searchDialog, visible => SearchRowsMatch(SearchFilteredStep, visible));
        // Fix R9: the query goes through the real text field, so the production assignment must carry it.
        searchTypeQuery = "road";
        Find.WindowStack.Add(searchDialog);
        Log.Message("[LivingWorld:ui] settings-search filtered query=road roadsOff=1 drawn=0");
    }

    // Fix R9: a query that matches nothing but the translated label itself — "bandit camp frequency" is no alias of
    // the row and no substring of its cached label, only of the live formatted child label the window draws.
    private static void ShowSearchLabelMatch()
    {
        Expect(searchDialog?.IsOpen == true, "the search dialog did not survive the filtered capture hold");
        keepTraceThrough = SearchExactLabelStep;
        searchPhase = SearchLabelMatchStep;
        searchTypeQuery = "bandit camp frequency";
        ExpectTraceRepaint(searchDialog, visible => SearchRowsMatch(SearchLabelMatchStep, visible));
        Log.Message("[LivingWorld:ui] settings-search labelmatch query=bandit camp frequency");
    }

    // Fix R5 (v0.5 round 1): a query that is the row's own translated label must keep the row — the exact label
    // match over the searchable index. Frontier expeditions is the witness: it draws as a checkbox but was not
    // indexed, so even its exact label matched nothing and the row vanished under search.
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
        // Fix R3: the cleared step is the next one — hold through it.
        keepTraceThrough = SearchClearedStep;
        searchPhase = SearchEmptyStep;
        searchTypeQuery = "qzxv-no-such-setting";
        ExpectTraceRepaint(searchDialog, visible => SearchRowsMatch(SearchEmptyStep, visible));
        Log.Message("[LivingWorld:ui] settings-search empty query=qzxv-no-such-setting");
    }

    private static void ShowSearchCleared()
    {
        Expect(searchDialog?.IsOpen == true, "the search dialog did not survive the empty capture hold");
        // Fix R9: switch the language — the index must follow it on its own (the cache keys on the language
        // identity), and the expectations resolve in the current language.
        searchLangSaved = LanguageDatabase.activeLanguage;
        LoadedLanguage other = LanguageDatabase.AllLoadedLanguages.FirstOrDefault(l => !ReferenceEquals(l, searchLangSaved));
        if (other != null)
        {
            LanguageDatabase.activeLanguage = other;
            searchLangSwapped = true;
            Log.Message($"[LivingWorld:ui] settings-search language swapped to {other.folderName}");
        }
        else Log.Message("[LivingWorld:ui] settings-search language check skipped: only one language loaded");
        // Fix R9: the clear goes through the real button, so the production clear handler must be there to act on it.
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

    // The expected rows of a phase: the independent witness literals, the production helpers' texts for the reason and
    // the note (their correctness is the settings plan's job; here the window must draw exactly what they say).
    private static List<string> SearchExpected(string phase)
    {
        var expected = new List<string> { "LW_Settings_Search".Translate().Resolve() };
        if (phase != SearchClearedStep) expected.Add("LW_Settings_SearchClear".Translate().Resolve()); // the clear button only draws while a query is set
        // F5: the COMPLETE displayed note — multiline when known adapter limitations join it (the settings plan
        // checks the wiring; here the window must draw exactly what the helper returns).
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
            expected.Add("LW_Settings_BanditCamps".Translate().Resolve());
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

    // Fix R9: every drawn control's rect is a real, reachable one (grouped and direct alike): positive size and
    // within the measured scroll content (settingsHeight) — nothing clipped away or unreachable on repaint.
    private static bool SearchRectsValid()
    {
        if (searchRects.Count == 0) return false;
        float height = Traverse.Create(searchMod).Field("settingsHeight").GetValue<float>();
        foreach (var (kind, rect) in searchRects)
            if (rect.width <= 0f || rect.height <= 0f || rect.yMin < -1f || rect.yMax > height + 2f) return false;
        return true;
    }

    // Fix R5: every drawn checkbox control must be a searchable setting — a control whose key is not in the
    // index vanishes under search even on an exact label match. The drawn side is the captured checkbox labels,
    // the searchable side the production index's own resolved labels (the two independent halves of the review's
    // "compare drawn controls against searchable keys").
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
            // R5: the exact-label query keeps its own row; a non-matching row stays out.
            if (!drawn.Contains("LW_Settings_Frontier".Translate().Resolve())) return false;
            return !drawn.Contains("LW_Settings_Roads".Translate().Resolve());
        }
        if (phase == SearchEmptyStep)
        {
            // Nothing matched: not one toggle row of the whole inventory is drawn.
            foreach (string key in SearchToggleKeys)
                if (drawn.Contains(key.Translate().Resolve()) || drawn.Contains(SettingsSearch.LabelOf(key))) return false;
            return true;
        }
        // Cleared: the full toggle inventory is back.
        foreach (string key in SearchToggleKeys)
            if (!drawn.Contains(key.Translate().Resolve()) && !drawn.Contains(SettingsSearch.LabelOf(key))) return false;
        // Fix R9: the direct controls (sliders, the search field) are drawn with reachable rectangles too.
        if (!searchRects.Any(r => r.kind == "slider") || !searchRects.Any(r => r.kind == "field")) return false;
        return !drawn.Contains(SettingsSearch.NoneText("qzxv-no-such-setting"));
    }

    private static void EvaluateSearch()
    {
        var visible = searchDrawn.ToList();
        bool ok = SearchRowsMatch(searchPhase, visible);
        // Fix R9: the injected input must have fired through the real widgets — a broken typing or clear path fails here.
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