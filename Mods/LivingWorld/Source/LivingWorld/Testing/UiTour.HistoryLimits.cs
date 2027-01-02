using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    static partial void AddHistoryLimitsTourSteps()
    {
        foreach (string mode in new[] { "normal", "dev", "disabled" })
            AddTraceStep("history-limits-" + mode, () => new HistoryDialog(mode).Open());
        AddTraceStep("history-limits-wars", HistoryWars);
    }

    // Optional release measurements. Only measure natural, warmed draws. Collect
    // the verification rows before timing, then leave all row probes inactive.
    private sealed class HistoryTiming(string view)
    {
        private readonly double[] times = new double[30];
        private int frame = -1, count = -5;
        private long stamp;
        internal bool Running;
        internal bool Start()
        {
            Running = GenCommandLine.CommandLineArgPassed("livingworld-history-timing");
            return Running;
        }
        internal bool Begin()
        {
            if (!Running || Event.current?.type != EventType.Repaint || frame == Time.frameCount) return false;
            frame = Time.frameCount;
            stamp = Stopwatch.GetTimestamp();
            return true;
        }
        internal bool End()
        {
            double ms = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            nextAt = Time.realtimeSinceStartup + RepaintTimeout;
            if (count >= 0) times[count] = ms;
            if (++count < times.Length) return false;
            Array.Sort(times);
            Log.Message($"[LivingWorld:ui] history timing {view} n={count} p95={times[28]:F4} ms");
            Running = false;
            return true;
        }
    }

    private sealed class HistoryDialog(string mode)
    {
        private static HistoryDialog active;
        private readonly HistorySettingsScope original = new();
        private readonly Harmony hooks = new("urekd.livingworld.tour.history");
        private Dialog_ModSettings dialog;
        private readonly HistoryTiming timing = new(mode);
        private bool timingDraw, pastHistory;
        private static LivingWorldSettings Stored => LivingWorldMod.Stored;
        private Traverse Fields => Traverse.Create(original.Mod);
        private string Buffer => Fields.Field("historyBuffer").GetValue<string>();
        private Rect rail, body, viewport;
        private Vector2 point;
        private bool synthetic, inside, numeric, warning, dormant, labelled, injected;
        private Rect fieldRect;
        private bool fieldSeen;
        private string edit;
        private int hlProbes;
        private int stage, shown, cap, drags;
        private static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("History settings " + detail);
        }

        internal void Open()
        {
            active = this;
            HoldTraceFixture(() =>
            {
                try
                {
                    if (Find.WindowStack.IsOpen(dialog)) Find.WindowStack.TryRemove(dialog, false);
                }
                finally
                {
                    active = null;
                    hooks.UnpatchAll(hooks.Id);
                    Widgets.ResetSliderDraggingIDs();
                    original.Dispose();
                }
            });
            void Patch(Type type, string name, string before, string after, params Type[] args)
            {
                HarmonyMethod Hook(string method) => method == null ? null : new(typeof(HistoryDialog), method);
                hooks.Patch(AccessTools.Method(type, name, args.Length > 0 ? args : null), Hook(before), Hook(after));
            }
            Patch(typeof(Dialog_ModSettings), "DoWindowContents", nameof(Begin), nameof(End));
            Patch(typeof(Listing_Standard), "Label", null, nameof(Label), typeof(string), typeof(float), typeof(TipSignal?));
            Patch(typeof(Widgets), "HorizontalSlider", nameof(Slider), null, typeof(Rect), typeof(float), typeof(float), typeof(float),
                typeof(bool), typeof(string), typeof(string), typeof(string), typeof(float));
            Patch(typeof(Widgets), "TextField", null, nameof(TextInput), typeof(Rect), typeof(string));
            Patch(typeof(UnityGUIBugsFixer), "MouseDrag", null, nameof(Pressed));
            Fields.Field("settingsScroll").SetValue(Vector2.zero);
            Prefs.DevMode = mode != "normal";
            Stored.historyYears = mode == "disabled" ? 501 : 100;
            Show();
        }

        private void Show()
        {
            dialog = new Dialog_ModSettings(original.Mod);
            ExpectTraceRepaint(dialog, rows => rows is ["history-verified"]);
            Find.WindowStack.Add(dialog);
        }

        private static void Begin(Dialog_ModSettings __instance, Rect inRect)
        {
            var a = active;
            if (a?.dialog != __instance || !a.synthetic && !ExpectsTraceRepaint(__instance)) return;
            if (a.timing.Running) { a.timingDraw = a.timing.Begin(); return; }
            a.inside = true;
            a.body = inRect;
            a.viewport = new Rect(0, 0, inRect.width - 16, inRect.height - 40 - Window.CloseButSize.y);
            a.pastHistory = a.labelled = a.numeric = a.warning = a.dormant = false;
            a.fieldSeen = false;
            a.hlProbes = 0;
            a.rail = default;
        }

        private bool Visible(Rect rect) => rect.width > 0 && rect.x >= 0 && rect.y >= 0 && rect.xMax <= viewport.width + 1 && rect.yMax <= viewport.height;

        private static void Label(string label, Rect __result)
        {
            var a = active;
            if (a?.inside != true || !a.Visible(__result)) return;
            if (a.rail.width > 0 && label == "LW_Settings_MaxPartiesLive".Translate(WorldParty.All.Count, Stored.maxParties).Resolve()) a.pastHistory = true;
            // Without the colour tags: the window resolves this text a second time, so its period has them twice.
            if (label.StripTags() == CountLabel.Of("LW_Settings_HistoryYears", Math.Min(Stored.historyYears, Prefs.DevMode ? 550 : 100)).StripTags()) a.labelled = true;
            if (label == "LW_Settings_HistoryYearsDev".Translate(550).Resolve()) a.warning = true;
            if (label == "LW_Settings_HistoryYearsStored".Translate(501, 100).Resolve()) a.dormant = true;
        }

        private static void Slider(Rect rect, float min, float max, float value)
        {
            var a = active;
            if (a?.inside != true || !a.labelled || min != 0 || a.rail.width > 0) return;
            (a.rail, a.shown, a.cap) = (rect, (int)value, (int)max);
            if (a.synthetic) Event.current.mousePosition = a.point;
        }

        // Supply the edited string at the host text box boundary. Vanilla still parses
        // partial input and the actual dialog owns the buffer and the settings writes.
        private static void TextInput(Rect rect, ref string __result)
        {
            var a = active;
            if (a?.inside != true) return;
            if (a.hlProbes++ < 3) Log.Message($"[LivingWorld:hl] TextInput#{a.hlProbes} rect={rect} edit={a.edit} rail={a.rail.width:0.#} numeric={a.numeric} past={a.pastHistory} vis={a.Visible(rect)} buf={a.Buffer}");
            if (!a.fieldSeen) { a.fieldSeen = true; a.fieldRect = rect; }
            // v0.5.1: the injection gate no longer consults pastHistory - Visible(rect) already proves the
            // field is on-screen, and the scroll-position flag made injection order-dependent (runs 1, 22,
            // 23: a preceding normal-shape window left the list scrolled so the flag gated '501' out).
            if (a.rail.width == 0 || a.numeric || !a.Visible(rect)) return;
            a.numeric = true;
            if (a.edit == null) return;
            __result = a.edit;
            a.injected = true;
        }

        private static void Pressed(int button, ref bool __result)
        {
            if (active?.synthetic != true || button != 0 || Event.current.type != EventType.MouseDrag) return;
            active.drags++;
            __result = true;
        }

        private void Drag(int first, int last)
        {
            var origin = rail;
            int hot = GUIUtility.hotControl;
            var saved = (Event.current, GUI.color, Text.Font, Text.Anchor);
            void Send(EventType type, float at)
            {
                point = new Vector2(origin.x + 6 + (origin.width - 12) * at / cap, origin.y + 6);
                Event.current = new Event { rawType = type, type = type, button = 0, mousePosition = point + new Vector2(0, 40) };
                dialog.DoWindowContents(body);
                Check(origin == rail, $"slider moved during drag from {origin} to {rail}");
            }
            synthetic = true;
            try
            {
                GUIUtility.hotControl = GUIUtility.GetControlID(FocusType.Passive, rail);
                Send(EventType.MouseDown, shown);
                Send(EventType.MouseDrag, first + .25f);
                Check(Stored.historyYears == first, $"first drag gave {Stored.historyYears}");
                Send(EventType.MouseDrag, last + .25f);
                Send(EventType.MouseUp, last);
                Check(drags == 2 && Stored.historyYears == last, $"drag events={drags} result={Stored.historyYears}");
                Log.Message($"[LivingWorld:ui] continuous history drag {first} to {last}");
            }
            finally
            {
                synthetic = inside = false;
                GUIUtility.hotControl = hot;
                (Event.current, GUI.color, Text.Font, Text.Anchor) = saved;
                Widgets.ResetSliderDraggingIDs();
            }
        }

        private static void End(Dialog_ModSettings __instance)
        {
            var a = active;
            if (a?.dialog != __instance) return;
            if (a.timingDraw)
            {
                a.timingDraw = false;
                if (a.timing.End()) TraceRepaint(a.dialog, new[] { "history-verified" });
                return;
            }
            if (!a.inside) return;
            a.inside = false;
            if (a.synthetic) return;
            try { a.Advance(); }
            catch (Exception e) { nextFrame = () => throw e; }
        }

        private void Advance()
        {
            bool dev = Prefs.DevMode;
            // The numeric field's own presence is proved by the edit-injection stage below (its input only arrives through the field).
            Check(labelled && pastHistory && Visible(rail) && cap == (dev ? 550 : 100) && warning == dev,
                $"{mode} stage={stage} label={labelled} end={pastHistory} slider={rail}/{cap} dev={dev} warning={warning} numeric={numeric}");
            Check(original.UnrelatedUnchanged(), "unrelated setting changed");
            if (edit != null)
            {
                Check(injected && Buffer == edit && (edit == "" || Stored.historyYears.ToString() == edit),
                    $"edit '{edit}' gave {Stored.historyYears} '{Buffer}' scroll={Fields.Field("settingsScroll").GetValue<Vector2>().y:0.#} " +
                    $"seen={fieldSeen} field={fieldRect} vis={fieldSeen && Visible(fieldRect)} rail={rail.width:0.#} past={pastHistory} numeric={numeric}");
                edit = null;
                injected = false;
            }
            if (mode == "dev")
            {
                switch (stage++)
                {
                    case 0: edit = "501"; return;
                    case 1: edit = ""; return;
                    case 2: return;
                    case 3:
                        Check(Buffer == "", "partial input lost");
                        Drag(300, 240);
                        Check(Buffer == "240", "slider did not reset partial input");
                        Stored.historyYears = 302;
                        return;
                    case 4: Check(Buffer == "302", "external edit ignored"); edit = "550"; return;
                    case 5: return;
                }
                Check(shown == 550 && Stored.historyYears == 550, "developer maximum");
            }
            else if (mode == "disabled")
            {
                Check(Stored.historyYears == 501 && shown == (dev ? 501 : 100) && dormant == !dev &&
                    Buffer == (dev ? "501" : null), $"dormant stage={stage} {shown}/{Stored.historyYears} buffer={Buffer} notice={dormant}");
                switch (stage++)
                {
                    case 0: Prefs.DevMode = false; return;
                    case 1: return;
                    case 2:
                        nextFrame = () =>
                        {
                            Find.WindowStack.TryRemove(dialog, false);
                            Check(Fields.Field("historyDevMode").GetValue<bool?>() == null && Buffer == null && original.ReadYears() == 501, "idle close lost 501");
                            Show();
                        };
                        return;
                    case 3: Prefs.DevMode = true; return;
                    case 4: Prefs.DevMode = false; return;
                    case 5: Drag(99, 37); Stored.historyYears = 501; return;
                }
            }
            else Check(shown == 100 && Stored.historyYears == 100 && !dormant, "ordinary maximum");
            if (!timing.Start()) TraceRepaint(dialog, new[] { "history-verified" });
        }
    }

    private static void HistoryWars()
    {
        if (!AutoTest.BridgeFiredForTour) { nextFrame = HistoryWars; return; }
        var comp = TraceContext.Live;
        var button = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
        var window = (MainTabWindow_Chronicle)button.TabWindow;
        var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
        int index = pages.FindIndex(p => p is Page_Wars);
        var saved = pages[index];
        var speed = Find.TickManager.CurTimeSpeed;
        var preview = new LongWars(comp);
        HoldTraceFixture(() =>
        {
            try { Find.MainTabsRoot.EscapeCurrentTab(playSound: false); }
            finally { pages[index] = saved; Find.TickManager.CurTimeSpeed = speed; }
        });
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        pages[index] = preview;
        Find.MainTabsRoot.SetCurrentTab(button, playSound: false);
        window.SelectPage(index);
        string day = GenDate.TicksPerDay.ToStringTicksToPeriod(allowSeconds: false, shortForm: true);
        string lasted = "LW_Wars_Lasted".Translate(day).Resolve();
        ExpectTraceRepaint(preview, rows => rows is ["wars-timed"] ||
            rows.Count(r => r.Contains("597 years")) == 2 &&
            rows.Any(r => r.Contains(lasted)) &&
            !preview.Timing.Start());
    }

    private sealed class LongWars(LivingWorldComponent comp) : Page_Wars
    {
        internal readonly HistoryTiming Timing = new("wars");
        public override void Draw(Rect rect)
        {
            var clock = SimClock.Save();
            var saved = (comp.wars, comp.chronicle);
            try
            {
                var (earlier, active, ended, _) = WarHistoryChecks.Fixture();
                active.startTicks = ended.startTicks = -550 * GenDate.TicksPerYear;
                ended.endTicks = 47 * GenDate.TicksPerYear;
                SimClock.Restore(new SimClock.State(false, ended.endTicks - Find.TickManager.TicksGame));
                earlier.startTicks = ended.endTicks - 4 * GenDate.TicksPerDay;
                earlier.endTicks = ended.endTicks - 3 * GenDate.TicksPerDay;
                comp.wars = new() { active, ended, earlier };
                comp.chronicle = new();
                bool timing = Timing.Running;
                if (timing) expectedTracePanel = null;
                bool measure = Timing.Begin();
                try { base.Draw(rect); }
                finally { if (timing) expectedTracePanel = this; }
                if (measure && Timing.End()) TraceRepaint(this, new[] { "wars-timed" });
            }
            finally { SimClock.Restore(clock); (comp.wars, comp.chronicle) = saved; }
        }
    }
}
