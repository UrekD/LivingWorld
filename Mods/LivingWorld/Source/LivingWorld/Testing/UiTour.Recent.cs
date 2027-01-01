using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static TourPage tourPage;

    private static void AddRecentPages()
    {
        Recent("settings-danger", p => SettingPage(p, "LW_Settings_Danger"));
        Recent("settings-sickness", p => SettingPage(p, "LW_Settings_SilentTowns"));
        Recent("settings-camps-off", p => SettingPage(p, "LW_Settings_BanditCampFrequency"));
        Recent("news-quiet", QuietNewsPage);
        Recent("welcome-neighbours", WelcomePage);
        AddSicknessPages();
        AddSilentPages();
        AddCaptivePages();
        AddTollPages();
        AddFaithPage();
        AddReevePages();
        AddThreatPages();
        AddV22Pages();
        AddSignpostPages();
        Recent("visitor-thanks", VisitorThanksPage);
        Recent("raid-cost", RaidCostPage);
        Recent("report-path", p =>
        {
            // No file creation, folder launch or real user name in the screenshot.
            const string file = @"C:\Users\Player\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\LivingWorld\Reports\report_5500-01-03_10-30-00.txt";
            var dialog = new ReportFile.PathWindow(file);
            p.Open(dialog);
            p.Need(file);
            p.Verify = () => p.Require(dialog.optionalTitle == "LW_Report_Path".Translate().Resolve() && !Raw(dialog.optionalTitle), "report title");
        });
        Recent("end-credits", CreditsPage);
    }

    private static void Recent(string name, Action<TourPage> show)
    {
        steps.Add((name, () =>
        {
            var page = new TourPage(name);
            HoldTraceFixture(page.Close);
            tourPage = page;
            void Begin()
            {
                if (AutoTest.LoadSaveName == null && !AutoTest.BridgeFiredForTour)
                {
                    nextFrame = Begin;
                    return;
                }
                var mode = Find.World.renderer.wantedMode;
                var tab = Find.MainTabsRoot.OpenTab;
                Vector2 mouse = Input.mousePosition;
                page.Undo(() => UnityEngine.InputSystem.InputSystem.QueueMouseMove(mouse));
                var scroll = Traverse.Create(typeof(InspectPaneFiller)).Field("inspectStringScrollPos");
                Vector2 oldScroll = scroll.GetValue<Vector2>();
                page.Undo(() => scroll.SetValue(oldScroll));
                scroll.SetValue(Vector2.zero);
                page.Undo(() => Find.World.renderer.wantedMode = mode);
                page.Undo(() => Find.MainTabsRoot.SetCurrentTab(tab, playSound: false));
                CloseDialogs();
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                TimeSpeed speed = Find.TickManager.CurTimeSpeed;
                page.Undo(() => Find.TickManager.CurTimeSpeed = speed);
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                show(page);
            }
            Begin();
        }));
    }

    private static bool Raw(string text) => text.Contains("LW_", StringComparison.Ordinal) || text.Contains('{') || text.Contains('}');

    // Watch only the actual repaint for the shot. Use screen coordinates so groups and scroll origins
    // don't make unrelated labels collide. A bad page still gets a shot and counts against the final result.
    private sealed class TourPage(string name)
    {
        private readonly Stack<Action> undo = new();
        private readonly List<string> expected = new();
        private readonly List<(Window owner, Rect ink, string text, bool whole, int block)> rows = new();
        private readonly HashSet<string> faults = new();
        // The visible box, and the box of the rolling list around it, if any.
        private readonly Stack<(Rect box, Rect? roll)> clips = new();
        internal Func<Window, bool> Watch;
        internal Action Verify;
        internal List<Message> Notices;
        internal Rect? ZeroSlider;
        internal string CheckedLabel;
        /// <summary>The last repaint had no frame of the step still to come, so its windows drew under the check.</summary>
        internal bool AtRest;
        /// <summary>The page rolls its list as a tall group inside a lower one, without a scroll view.</summary>
        internal bool GroupsRoll;
        /// <summary>The game's own drawing method the labels now come from, 0 for none. Each call has its own number.</summary>
        internal int Block;
        private int blocks;
        // The game sets the inspect text 26 px under the top of its Medium title, and a faction's relation 7 px into its goodwill.
        private const float GameOverlap = 8f;
        internal readonly HashSet<string> Buttons = new();
        internal void Undo(Action restore) => undo.Push(restore);
        internal void Need(params string[] labels) => expected.AddRange(labels);
        internal void Require(bool ok, string why) { if (!ok) faults.Add(why); }
        internal void Fail(string why) => Log.Error($"[LivingWorld] ui tour {name}: {why}");

        internal void Open(Window window)
        {
            Undo(() => Find.WindowStack.TryRemove(window, false));
            Watch = w => w == window;
            Find.WindowStack.Add(window);
        }

        internal void Close()
        {
            tourPage = null;
            while (undo.TryPop(out Action restore))
            {
                try { restore(); }
                catch (Exception e) { Fail("cleanup: " + e); }
            }
        }

        internal bool Watches => waitingForRepaint && nextFrame == null && Event.current?.type == EventType.Repaint
            && Watch?.Invoke(Find.WindowStack.currentlyDrawnWindow) == true;

        private static Rect ScreenBox(Rect rect) => new(GUIUtility.GUIToScreenPoint(rect.min) / Prefs.UIScale, rect.size);
        private Rect Clip => clips.Count > 0 ? clips.Peek().box : Find.WindowStack.currentlyDrawnWindow.windowRect;

        internal void PushClip(Rect rect, bool rolls = false)
        {
            if (!Watches) return;
            Rect box = ScreenBox(rect), outer = Clip;
            Rect? roll = clips.Count > 0 ? clips.Peek().roll : null;
            var clip = Rect.MinMaxRect(Mathf.Max(outer.xMin, box.xMin), Mathf.Max(outer.yMin, box.yMin),
                Mathf.Min(outer.xMax, box.xMax), Mathf.Min(outer.yMax, box.yMax));
            if (rolls || (GroupsRoll && box.height > outer.height)) roll = clip;
            clips.Push((clip, roll));
        }

        internal void PopClip()
        {
            if (Watches && clips.Count > 0) clips.Pop();
        }

        internal int BeginBlock()
        {
            int outer = Block;
            Block = ++blocks;
            return outer;
        }

        // Only the first label of such a block, the one the game itself draws into, and only by the game's few pixels.
        private bool GameLaidOut(int first, Rect ink) => Block != 0 && rows[first].block == Block
            && !rows.Take(first).Any(r => r.block == Block)
            && Mathf.Min(rows[first].ink.yMax, ink.yMax) - Mathf.Max(rows[first].ink.yMin, ink.yMin) <= GameOverlap;

        internal bool Visible(Rect ink) => ink.xMin >= Mathf.Max(0f, Clip.xMin) - 2f
            && ink.yMin >= Mathf.Max(0f, Clip.yMin) - 2f && ink.xMax <= Mathf.Min(UI.screenWidth, Clip.xMax) + 2f
            && ink.yMax <= Mathf.Min(UI.screenHeight, Clip.yMax) + 2f;

        internal void Observe(Rect rect, string text, bool area = false)
        {
            if (!Watches || string.IsNullOrWhiteSpace(text)) return;
            try
            {
                Rect box = ScreenBox(rect);
                if (!box.Overlaps(Clip)) return;
                float width = Mathf.Max(1f, box.width);
                float h = area ? Text.CurTextAreaReadOnlyStyle.CalcHeight(new GUIContent(text), width) : Text.CalcHeight(text, width);
                float w = area ? width : Text.CalcSize(text).x;
                if (!area && Text.WordWrap && w > width)
                {
                    w = width;
                    foreach (string word in text.Split(' ', '\n'))
                        Require(Text.CalcSize(word).x <= width + 2f, "word cut: " + word);
                }
                int anchor = area ? 0 : (int)Text.Anchor;
                var ink = new Rect(box.x + (box.width - w) * (anchor % 3) / 2f,
                    box.y + (box.height - h) * (anchor / 3) / 2f, w, h);
                Require(!Raw(text), "unresolved: " + text);
                // A rolling list always ends inside some row. Only its upper and lower edge may do that, only to a row
                // that fits the view, and CheckPaint still wants the texts of the step whole.
                Rect seen = ink;
                if (clips.Count > 0 && clips.Peek().roll is Rect roll && h <= roll.height)
                {
                    seen.yMin = Mathf.Max(ink.yMin, roll.yMin);
                    seen.yMax = Mathf.Min(ink.yMax, roll.yMax);
                }
                bool rolledOut = seen.height <= 0f;
                Require(w <= width + 2f && h <= box.height + 2f && (rolledOut || Visible(seen)), $"cut: {text} ({ink} in {box}, clip {Clip})");
                if (rolledOut) return;
                var owner = Find.WindowStack.currentlyDrawnWindow;
                for (int i = 0; i < rows.Count; i++)
                    if ((rows[i].owner == owner || Notices != null) && rows[i].ink.Overlaps(seen.ContractedBy(2f)) && !GameLaidOut(i, seen))
                        faults.Add($"overlap: {rows[i].text} / {text}");
                rows.Add((owner, seen, text, seen.height >= h - 2f, Block));
            }
            catch (Exception e) { faults.Add(e.Message); }
        }

        // The pane draws a period or a name without the colour codes that the translated text has.
        internal bool Has(string part, bool whole = false) => !part.NullOrEmpty()
            && rows.Any(r => (r.whole || !whole) && r.text.StripTags().Contains(part.StripTags(), StringComparison.Ordinal));
        internal void CheckPaint()
        {
            try
            {
                Require(rows.Count > 0, "no visible rows");
                foreach (string label in expected) Require(Has(label, whole: true), (Has(label) ? "cut: " : "missing: ") + label);
                Verify?.Invoke();
                if (faults.Count != 0) Fail(string.Join(" | ", faults));
                else Log.Message($"[LivingWorld:ui] {name} checked {rows.Count} rows: {string.Join(" | ", expected)}");
            }
            catch (Exception e) { Fail(e.ToString()); }
        }

        internal void ClearPaint()
        {
            clips.Clear();
            Buttons.Clear();
            rows.Clear();
            faults.Clear();
            ZeroSlider = null;
            CheckedLabel = null;
        }
    }

    [HarmonyPatch]
    private static class RecentPaint
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.BeginScrollView))]
        private static void Scroll(Rect outRect, Rect viewRect)
        {
            if (IsFollowupsStep && Event.current?.type == EventType.Repaint) followupView = outRect;
            tourPage?.PushClip(outRect, rolls: viewRect.height > outRect.height);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.BeginGroup))]
        private static void Group(Rect rect) => tourPage?.PushClip(rect);

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.EndGroup))]
        private static void EndGroup() => tourPage?.PopClip();

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.EndScrollView))]
        private static void EndScroll() => tourPage?.PopClip();

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.Label), typeof(Rect), typeof(string))]
        private static void Label(Rect rect, string label) => tourPage?.Observe(rect, label);

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonText), typeof(Rect), typeof(string),
            typeof(bool), typeof(bool), typeof(Color), typeof(bool), typeof(TextAnchor?))]
        private static void Button(string label, bool active)
        {
            if (active && tourPage?.Watches == true) tourPage.Buttons.Add(label);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.TextArea))]
        private static void Area(Rect rect, string text, bool readOnly)
        {
            if (readOnly) tourPage?.Observe(rect, text, area: true);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.CheckboxLabeled))]
        private static void Checkbox(Rect rect, string label, ref bool checkOn, bool disabled)
        {
            if (tourPage?.Watches != true || disabled || !checkOn) return;
            var box = new Rect(rect.xMax - 24f, rect.center.y - 12f, 24f, 24f);
            if (tourPage.Visible(new Rect(GUIUtility.GUIToScreenPoint(box.min) / Prefs.UIScale, box.size)))
                tourPage.CheckedLabel = label;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.HorizontalSlider), typeof(Rect), typeof(float),
            typeof(float), typeof(float), typeof(bool), typeof(string), typeof(string), typeof(string), typeof(float))]
        private static void Slider(Rect rect, float value, float min, float max)
        {
            if (tourPage?.Watches == true && value == 0f && min == 0f && max == LivingWorldSettings.BanditCampFrequencyMax)
            {
                var rail = new Rect(GUIUtility.GUIToScreenPoint(rect.min) / Prefs.UIScale, rect.size);
                if (tourPage.Visible(rail)) tourPage.ZeroSlider = rail;
            }
        }
    }

    // The two methods of the game that draw one label a few pixels into the one above.
    [HarmonyPatch]
    private static class GameBlocks
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(InspectPaneUtility), nameof(InspectPaneUtility.InspectPaneOnGUI));
            yield return AccessTools.Method(typeof(FactionUIUtility), nameof(FactionUIUtility.DrawRelatedFactionInfo));
        }

        private static void Prefix(out int __state) => __state = tourPage?.BeginBlock() ?? 0;

        private static void Finalizer(int __state)
        {
            if (tourPage != null) tourPage.Block = __state;
        }
    }

    // Dialog_ModSettings.PreClose writes the live settings to disk.
    private sealed class PreviewSettings(LivingWorldMod mod) : Dialog_ModSettings(mod)
    {
        public override void PreClose() { }
    }

    private static void SettingPage(TourPage p, string key)
    {
        var mod = LoadedModManager.GetMod<LivingWorldMod>();
        var s = LivingWorldMod.Stored;
        var saved = (s.worldDanger, s.simulateEconomy, s.silentTowns, s.banditCampFrequency);
        p.Undo(() => (s.worldDanger, s.simulateEconomy, s.silentTowns, s.banditCampFrequency) = saved);
        foreach (string field in new[] { "settingsSearch", "settingsScroll", "settingsHeight" })
        {
            var slot = Traverse.Create(mod).Field(field);
            object old = slot.GetValue();
            p.Undo(() => slot.SetValue(old));
        }
        s.worldDanger = WorldDanger.Standard;
        s.simulateEconomy = s.silentTowns = true;
        s.banditCampFrequency = 0f;
        string label = key == "LW_Settings_BanditCampFrequency" ? key.Translate("0").Resolve() : key.Translate().Resolve();
        Traverse.Create(mod).Field("settingsSearch").SetValue(label);
        Traverse.Create(mod).Field("settingsScroll").SetValue(Vector2.zero);
        var dialog = new PreviewSettings(mod);
        p.Open(dialog);
        if (key == "LW_Settings_BanditCampFrequency")
        {
            p.Need(key.Translate("0").Resolve());
            p.Verify = () => p.Require(p.ZeroSlider is Rect rail && rail.width > 0f && rail.height > 0f
                && dialog.windowRect.Contains(rail.center), "no visible slider at zero");
        }
        else p.Need(key.Translate().Resolve());
        if (key == "LW_Settings_Danger")
        {
            string choice = "LW_WorldDanger_Standard".Translate().Resolve().CapitalizeFirst();
            p.Need(choice);
            p.Verify = () => p.Require(p.Buttons.Contains(choice), "no danger choice button");
        }
        if (key == "LW_Settings_SilentTowns")
            p.Verify = () => p.Require(p.CheckedLabel == label, "sickness checkbox missing, disabled or off");
    }

    private static void CreditsPage(TourPage p)
    {
        var input = new EndInput { colony = "High Meadow", stood = "4 years", startYear = 5500,
            captive = new EndPerson("Cam", "West Ford", "The Union"), settled = new EndPerson("Kit", "Hill", "The Union"),
            ruins = 2, friends = 3, leaves = true };
        input.homes.Add(new EndPerson("Jo", "Red Rock", null, 5502));
        input.towns.Add("West Ford");
        var lines = EndCredits.Lines(new[] { new LegendRecord { year = 5480, kind = LegendKind.Fall } }, input);
        var was = (Screen_Credits.creditsShowing, Screen_Credits.creationRealtime, Text.Font);
        p.Undo(() => (Screen_Credits.creditsShowing, Screen_Credits.creationRealtime, Text.Font) = was);
        var credits = new Screen_Credits(EndCredits.Append("", lines));
        Text.Font = was.Font;
        p.GroupsRoll = true;
        p.Open(credits);
        Traverse.Create(credits).Field("scrollPosition").SetValue(300f);
        Traverse.Create(credits).Field("timeUntilAutoScroll").SetValue(float.MaxValue);
        p.Need("LW_End_Heading".Translate().Resolve(), "Cam", "Kit", "Red Rock", "High Meadow", "LW_End_GoesOn".Translate().Resolve());
        p.Need(lines.ToArray());
    }
}
