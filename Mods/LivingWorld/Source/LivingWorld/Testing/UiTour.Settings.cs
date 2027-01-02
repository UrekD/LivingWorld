using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    static partial void AddSettingsTourSteps()
    {
        foreach (string name in new[] { "settings-order", "settings-expansions", "settings-bandit-frequency" })
            AddTraceStep(name, () => new SettingsTour(name).Open());
        AddTraceStep("settings-menus", () => new SettingsMenusTour().Open());
    }

    private sealed class SettingsTour(string stepName)
    {
        private readonly string name = stepName;
        private const string Prefix = "LW_Settings_";
        private static SettingsTour active;
        private static LivingWorldSettings Stored => LivingWorldMod.Stored;
        private static readonly FieldInfo Frequency = AccessTools.Field(typeof(LivingWorldSettings), "banditCampFrequency");
        private static float Raw => (float)(Frequency?.GetValue(Stored) ?? 1f);
        private readonly LivingWorldMod mod = LoadedModManager.GetMod<LivingWorldMod>();
        private readonly Harmony hooks = new("urekd.livingworld.tour.settings");
        private readonly Dictionary<FieldInfo, object> snapshot = typeof(LivingWorldSettings).GetFields(BindingFlags.Instance | BindingFlags.Public)
            .ToDictionary(f => f, f => f.GetValue(Stored));
        private readonly bool originalRuntime = Stored.runtimeCompatProbe;
        private readonly bool originalFrontier = LivingWorldComponent.Instance.frontierEnabled;
        private readonly float originalFrequency = Raw;
        private readonly List<string> errors = new(), calls = new();
        private readonly List<double> samples = new();
        private readonly List<(string key, Rect rect)> rows = new();
        private readonly Dictionary<string, string> replacements = new();
        private static float Maximum => SettingsChecks.Maximum;
        private readonly Queue<float> targets = new(new float[] { 0, .25f, 1, 1.25f, Maximum });
        private Dialog_ModSettings dialog;
        private Vector2 savedScroll, screenPoint;
        private Rect viewport, body, slider;
        private float height, expected = 1;
        private float savedHeight;
        private string savedBuffer;
        private bool synthetic, onThreats, dragging, closing, inside, painted, installed, final, dragConsumed;
        private int frame, injections, measured;
        private bool sampling;
        private string inject;
        private long stamp;
        private float before;
        private Vector2 Scroll
        {
            get => Traverse.Create(mod).Field("settingsScroll").GetValue<Vector2>();
            set => Traverse.Create(mod).Field("settingsScroll").SetValue(value);
        }

        // Independent inventory. Ref identity detects crossed bindings even when all checkboxes start true.
        private delegate ref bool Binding(LivingWorldSettings s);
        private sealed record Toggle(string key, Binding field, string dlc = null)
        {
            internal bool Disabled => (dlc == "Ideology" && !ModsConfig.IdeologyActive) || (dlc == "Biotech" && !ModsConfig.BiotechActive);
            internal string Text => (Prefix + key).Translate().Resolve() + (Disabled ? " (" + "LW_Settings_NeedsDlc".Translate(dlc) + ")" : "");
            internal string Tip => key switch
            {
                "SilentTowns" => "LW_Settings_SilentTownsDesc".Translate(
                    PlagueTravel.SpreadKey.Translate().Named("SPREAD")),
                "RuntimeCompat" => "LW_Settings_RuntimeCompatRestart".Translate(),
                "AidFromTowns" => "LW_Settings_AidFromTownsDesc".Translate(Tuning.T.aidShare.ToStringPercent(), Tuning.T.aidReachFoot.ToString("0"), Tuning.T.aidReachAir.ToString("0")),
                "FriendsInside" => "LW_Settings_FriendsInsideDesc".Translate(Tuning.T.friendsPerFigure.ToStringPercent(), Tuning.T.friendsMaxShare.ToStringPercent()),
                _ => (Prefix + key + "Desc").Translate()
            };
        }

        private static readonly Toggle[][] groups =
        {
            new Toggle[]
            {
                new("Economy", s => ref s.simulateEconomy),
                new("Diplomacy", s => ref s.simulateDiplomacy),
                new("Warfare", s => ref s.simulateWarfare),
                new("Conquest", s => ref s.allowConquest),
                new("Tributaries", s => ref s.tributaries),
                new("HireBands", s => ref s.hireWarBands),
                new("ArmsTrade", s => ref s.armsTrade),
                new("DrugEpidemics", s => ref s.drugEpidemics),
                new("SilentTowns", s => ref s.silentTowns),
                new("AnomalyTowns", s => ref s.anomalyTowns),
                new("TownPatients", s => ref s.townPatients),
                new("Sieges", s => ref s.sieges),
                new("TownThreats", s => ref s.townThreats),
                new("ReclaimWars", s => ref s.reclaimWars),
                new("Expansion", s => ref s.allowExpansion),
                new("Frontier", s => ref LivingWorldComponent.Instance.frontierEnabled),
                new("FactionsLearn", s => ref s.factionsLearn),
                new("Parties", s => ref s.worldParties),
                new("WarBands", s => ref s.raidsAsWarBands),
                new("AidFromTowns", s => ref s.aidFromTowns),
                new("RequestedCaravansWalk", s => ref s.requestedCaravansWalk),
                new("ArrivalHolds", s => ref s.arrivalHolds),
                new("Markets", s => ref s.marketPrices),
                new("Figures", s => ref s.figures),
                new("QuestsReadWorld", s => ref s.questsReadWorld),
                new("PurchaseOrders", s => ref s.purchaseOrders),
                new("Borders", s => ref s.borders),
                new("Roads", s => ref s.roads),
                new("RoadContracts", s => ref s.roadContracts),
                new("TownMaps", s => ref s.townMaps),
                new("FriendsInside", s => ref s.friendsInside),
                new("Hostages", s => ref s.hostages),
                new("Abroad", s => ref s.abroad),
                new("Bounties", s => ref s.bounties),
                new("WarDead", s => ref s.warDead),
            }.Where(t => (t.key != "AnomalyTowns" || ModsConfig.AnomalyActive) && (t.key != "TownPatients" || TownPatients.Active)).ToArray(),
            new Toggle[]
            {
                new("Faiths", s => ref s.faiths, "Ideology"),
                new("FaithSpread", s => ref s.faithSpread, "Ideology"),
                new("Xenotypes", s => ref s.xenotypes, "Biotech"),
                new("LandRecovers", s => ref s.landRecovers, "Biotech"),
            },
            new Toggle[]
            {
                new("NpcVisitors", s => ref s.npcVisitors),
                new("HistoryBeforeLanding", s => ref s.historyBeforeLanding),
                new("HistoryEta", s => ref s.historyEta),
            },
            new Toggle[] // the experimental followup displays and the diagnostics: one sorted group since v0.5
            {
                new("ShowRobberyReports", s => ref s.showRobberyReports),
                new("ShowRoadHistory", s => ref s.showRoadHistory),
                new("ShowVisitorRecalls", s => ref s.showVisitorRecalls),
                new("PerfLog", s => ref s.perfLog),
                new("RuntimeCompat", s => ref s.runtimeCompatProbe),
            },
        };
        private static readonly Toggle[] inventory = groups.SelectMany(g => g).ToArray();

        internal void Open()
        {
            active = this;
            savedScroll = Scroll;
            savedHeight = Traverse.Create(mod).Field("settingsHeight").GetValue<float>();
            savedBuffer = Traverse.Create(typeof(LivingWorldMod)).Field("capBuffer").GetValue<string>();
            dialog = new Dialog_ModSettings(mod);
            HoldTraceFixture(Cleanup);
            ExpectTraceRepaint(dialog, visible => final && errors.Count == 0 && VisibleTargets().All(visible.Contains));
            Patch(typeof(Dialog_ModSettings), "PreClose", nameof(BeforeClose));
            Patch(typeof(Dialog_ModSettings), "DoWindowContents", nameof(BeginDialog), nameof(EndDialog));
            Patch(typeof(LivingWorldMod), "DoSettingsWindowContents", nameof(BeginSettings), nameof(EndSettings));
            Scroll = Vector2.zero;
            Find.WindowStack.Add(dialog);
        }

        private void Patch(Type type, string method, string prefix = null, string postfix = null, Type[] args = null)
        {
            HarmonyMethod Hook(string hook) => hook == null ? null : new HarmonyMethod(typeof(SettingsTour), hook);
            hooks.Patch(AccessTools.Method(type, method, args), Hook(prefix), Hook(postfix));
        }

        private void InstallProbes()
        {
            Patch(typeof(Listing_Standard), "CheckboxLabeled", nameof(CheckRow), nameof(ChangeRow),
                new[] { typeof(string), typeof(bool).MakeByRefType(), typeof(string), typeof(float), typeof(float) });
            Patch(typeof(Widgets), "CheckboxLabeled", nameof(BoxRect));
            Patch(typeof(Listing_Standard), "Label", postfix: nameof(Label), args: new[] { typeof(string), typeof(float), typeof(TipSignal?) });
            Patch(typeof(Listing_Standard), "ButtonText", nameof(Button));
            Patch(typeof(Widgets), "HorizontalSlider", nameof(Slider), args: new[] { typeof(Rect), typeof(float), typeof(float), typeof(float),
                typeof(bool), typeof(string), typeof(string), typeof(string), typeof(float) });
            Patch(typeof(UnityGUIBugsFixer), "MouseDrag", postfix: nameof(Pressed));
            if (name == "settings-order" && steps.Count == 1)
            {
                Patch(typeof(Invitations), "ObserveSettings", nameof(Callback));
                Patch(typeof(RoadContracts), "Notify_SwitchedOff", nameof(Callback));
                Patch(typeof(Territory), "Notify_BordersSettingChanged", nameof(Callback));
                Patch(typeof(Roads), "Notify_RoadsSettingChanged", nameof(Callback));
                Patch(typeof(WorldOverlay), "InvalidateAll", nameof(Callback));
                Patch(typeof(LivingWorldMod), "StartPerfLog", nameof(Callback));
            }
            installed = true;
        }

        private void Restore()
        {
            foreach (var kv in snapshot) kv.Key.SetValue(Stored, kv.Value);
            LivingWorldComponent.Instance.frontierEnabled = originalFrontier;
            Traverse.Create(typeof(LivingWorldMod)).Field("capBuffer").SetValue(savedBuffer);
            foreach (var kv in replacements) LanguageDatabase.activeLanguage.keyedReplacements[kv.Key].value = kv.Value;
            replacements.Clear();
            Widgets.ResetSliderDraggingIDs();
        }

        private static void BeforeClose(Dialog_ModSettings __instance)
        {
            if (active?.dialog != __instance) return;
            active.Restore();
            active.Scroll = active.savedScroll;
            Traverse.Create(active.mod).Field("settingsHeight").SetValue(active.savedHeight);
            if (!active.closing) active.Fail("premature close");
        }

        private void Cleanup()
        {
            closing = true;
            Log.Message($"[LivingWorld:settings] {name} natural repaints={frame} samples={samples.Count} phase={phase} final={final}");
            try
            {
                Restore();
                Scroll = savedScroll;
                if (Find.WindowStack.IsOpen(dialog)) Find.WindowStack.TryRemove(dialog, false);
                string file = (string)AccessTools.Method(typeof(LoadedModManager), "GetSettingsFilename").Invoke(null, new object[] { mod.Content.FolderName, mod.GetType().Name });
                Check(System.IO.File.Exists(file), "config missing after close");
                var config = LoadedModManager.ReadModSettings<LivingWorldSettings>(mod.Content.FolderName, mod.GetType().Name);
                Check((float)(Frequency?.GetValue(config) ?? 1f) == originalFrequency, "persisted probe values");
                if (errors.Count != 0) throw new InvalidOperationException(string.Join(" / ", errors.Distinct()));
            }
            finally
            {
                active = null;
                hooks.UnpatchAll(hooks.Id);
            }
        }

        private void Check(bool ok, string why) { if (!ok) errors.Add(why); }
        private void Fail(string why)
        {
            errors.Add(why);
            string message = name + " " + string.Join(" / ", errors.Distinct());
            nextFrame = () => throw new InvalidOperationException(message);
        }

        private static void BeginDialog(Dialog_ModSettings __instance, Rect inRect)
        {
            if (active?.dialog != __instance) return;
            active.painted = false;
            active.body = inRect;
        }

        private static void BeginSettings(LivingWorldMod __instance, Rect inRect)
        {
            var a = active;
            if (a == null || a.mod != __instance || Find.WindowStack.currentlyDrawnWindow != a.dialog || !Find.WindowStack.CurrentWindowGetsInput) return;
            if (!a.synthetic && !ExpectsTraceRepaint(a.dialog)) return;
            a.inside = true;
            a.viewport = inRect;
            a.before = Raw;
            a.rows.Clear();
            a.slider = default;
            a.stamp = Stopwatch.GetTimestamp();
        }

        private static void EndSettings(LivingWorldMod __instance, bool __runOriginal)
        {
            long end = Stopwatch.GetTimestamp();
            var a = active;
            if (a == null || a.mod != __instance || !a.inside) return;
            a.inside = false;
            a.painted = __runOriginal;
            if (a.sampling && a.measured++ >= 5)
                a.samples.Add(Stopwatch.GetElapsedTime(a.stamp, end).TotalMilliseconds);
            if (a.synthetic) return;
            if (a.name == "settings-bandit-frequency") a.Check(a.before == Raw, "idle write");
            a.height = Traverse.Create(a.mod).Field("settingsHeight").GetValue<float>();
        }

        private static void EndDialog(Dialog_ModSettings __instance, bool __runOriginal)
        {
            var a = active;
            if (a == null || __instance != a.dialog || !__runOriginal || a.synthetic || !a.painted || !ExpectsTraceRepaint(__instance)) return;
            try { a.Advance(); }
            catch (Exception e) { a.Fail(e.ToString()); }
        }

        private static void CheckRow(string label, ref bool checkOn, string tooltip)
        {
            if (active?.inside != true) return;
            foreach (var item in inventory)
            {
                if (!Unsafe.AreSame(ref checkOn, ref item.field(Stored))) continue;
                active.Check(!item.Disabled && label == item.Text && tooltip == item.Tip, $"binding/tip {item.key} showed {label}");
                active.rows.Add((item.key, default));
                return;
            }
            active.errors.Add("unknown checkbox " + label);
        }

        private static void BoxRect(Rect rect)
        {
            if (active?.inside == true && active.rows.Count > 0) active.rows[^1] = (active.rows[^1].key, rect);
        }

        private static void ChangeRow(ref bool checkOn)
        {
            if (active?.inside != true || active.inject == null || active.rows.LastOrDefault().key != active.inject) return;
            active.injections++;
            checkOn = !checkOn;
        }

        private static void Label(string label, TipSignal? tipSignal, Rect __result)
        {
            var a = active;
            if (a?.inside != true) return;
            string key = label;
            foreach (var item in groups[1])
                if (label == item.Text)
                {
                    a.Check(item.Disabled && GUI.color == Color.gray && tipSignal?.text == item.Tip, item.key + " disabled row");
                    key = item.key;
                }
            if (label.StartsWith("Bandit camp frequency", StringComparison.Ordinal))
            {
                key = "frequency";
                string tip = "LW_Settings_BanditCampFrequencyDesc".Translate((int)Math.Ceiling(2 * a.expected), (int)Math.Ceiling(6 * a.expected));
                a.Check(label == $"Bandit camp frequency ({a.expected:0.##}×)" && tipSignal?.text == tip && GUI.color != Color.gray,
                    $"frequency label, color or tip for {a.expected} got {label} {tipSignal?.text}");
            }
            if (label == ThreatsLabel)
            {
                key = "threats-often";
                float often = Stored.TownThreatFrequency;
                string tip = "LW_Settings_TownThreatsFrequencyDesc".Translate(often.ToString("0.#"), TownThreats.NearAYear(3, often).ToString("0.#"), TownThreats.RestDays(often));
                a.Check(tipSignal?.text == tip && GUI.color == Color.gray == !Stored.townThreats, $"attacks' frequency, color or tip: {tipSignal?.text}");
            }
            a.rows.Add((key, __result));
        }

        private static string ThreatsLabel => "LW_Settings_TownThreatsFrequency".Translate(Stored.TownThreatFrequency.ToString("0.#")).Resolve();

        private static void Button(Listing_Standard __instance, string label)
        {
            if (active?.inside == true) active.rows.Add((label, new Rect(__instance.ColumnWidth + 17, __instance.CurHeight, __instance.ColumnWidth, 30)));
        }

        private static void Slider(Rect rect, float min, float max, float value)
        {
            if (active?.inside != true) return;
            bool threats = min == LivingWorldSettings.TownThreatFrequencyMin && max == LivingWorldSettings.TownThreatFrequencyMax;
            if (!threats && (min != 0 || max != Maximum)) return;
            // The Linux host replaces the event position with the physical pointer when entering a
            // scroll view or group. Restore the synthetic pointer in this group's coordinates.
            if (active.synthetic && threats == active.onThreats && Event.current.rawType is EventType.MouseDown or EventType.MouseDrag or EventType.MouseUp)
            {
                Event.current.mousePosition = GUIUtility.ScreenToGUIPoint(active.screenPoint);
                active.Check(Event.current.type == Event.current.rawType, $"{Event.current.rawType} reached rail as {Event.current.type}");
                active.Check(Mouse.IsOver(rect), $"rail missed at {Event.current.mousePosition} in {rect}");
            }
            if (threats)
            {
                active.Check(value == Stored.TownThreatFrequency, $"attacks' slider {value}");
                active.rows.Add(("threats-rail", rect));
                return;
            }
            active.slider = rect;
            active.Check(value == active.expected, $"slider {value} expected {active.expected}");
            active.rows.Add(("rail", rect));
        }

        private static void Pressed(int button, ref bool __result)
        {
            if (active?.inside != true || !active.dragging || button != 0 || Event.current.type != EventType.MouseDrag) return;
            active.dragConsumed = __result = true;
        }

        private static bool Callback(MethodBase __originalMethod)
        {
            var a = active;
            if (a?.inside != true || !a.synthetic) return true;
            string key = __originalMethod.Name;
            a.calls.Add(key);
            if (key == "ObserveSettings") a.Check(!Invitations.Active && a.rows.Any(r => r.key == "Parties") && a.rows.Any(r => r.key == "Figures"), "invitations before both switches");
            if (key == "Notify_SwitchedOff") a.Check(!RoadContracts.Active && a.rows.Any(r => r.key == "LW_Settings_ResetTech".Translate().Resolve()), "contracts before draw end");
            return false;
        }

        private void Draw(EventType type, Vector2 point)
        {
            var stack = Find.WindowStack;
            var saved = (Event.current, stack.currentlyDrawnWindow, dialog.windowRect, GUI.color, Text.Font, Text.Anchor);
            synthetic = true;
            try
            {
                stack.currentlyDrawnWindow = dialog;
                screenPoint = GUIUtility.GUIToScreenPoint(point);
                Event.current = new Event { rawType = type, type = type, mousePosition = point, button = 0 };
                dialog.DoWindowContents(body);
                Check(painted, "synthetic input missed dialog");
            }
            finally
            {
                synthetic = inside = false;
                (Event.current, stack.currentlyDrawnWindow, dialog.windowRect, GUI.color, Text.Font, Text.Anchor) = saved;
            }
        }

        private void Drag(Rect rail, float target, bool enabled = true)
        {
            Vector2 Point(float m) => new Vector2(rail.xMin + 6 + (rail.width - 12) * m / Maximum, rail.yMin + 6) + viewport.position - Scroll;
            dragConsumed = false;
            int previousControl = GUIUtility.hotControl;
            try
            {
                // Without a capture the Linux host turns mouse events into Ignore when the
                // physical pointer is outside the scroll clip, even for an in-bounds event.
                GUIUtility.hotControl = GUIUtility.GetControlID(FocusType.Passive, rail);
                Draw(EventType.MouseDown, Point(expected));
                dragging = true;
                Draw(EventType.MouseDrag, Point(target));
                dragging = false;
                if (enabled) expected = target;
                Draw(EventType.MouseUp, Point(target));
                Log.Message($"[LivingWorld:settings] drag to {target} enabled={enabled} pressed={dragConsumed} stored={Raw}");
                Check(dragConsumed == enabled && Raw == expected, $"drag to {target} enabled={enabled} pressed={dragConsumed} stored={Raw}");
            }
            finally
            {
                GUIUtility.hotControl = previousControl;
                dragging = false;
                Widgets.ResetSliderDraggingIDs();
            }
        }

        private void ToggleOnce(string key, params string[] callbacks)
        {
            calls.Clear();
            inject = key;
            injections = 0;
            try { Draw(EventType.KeyDown, new Vector2(-1, -1)); }
            finally { inject = null; }
            Check(injections == 1 && calls.SequenceEqual(callbacks), $"{key} injections={injections} callbacks={string.Join(",", calls)}");
            calls.Clear();
            Draw(EventType.Repaint, Vector2.zero);
            Check(calls.Count == 0, "repeated callback on idle " + key);
        }

        private void Callbacks()
        {
            Check(Invitations.Active && Invitations.Current == null && RoadContracts.Active && RoadContracts.OpenContract() == null, "callback prerequisites");
            foreach (string key in new[] { "Parties", "Figures", "RoadContracts", "Roads", "Economy", "Borders", "Faiths", "PerfLog", "RuntimeCompat" })
            {
                if (key == "Faiths" && !ModsConfig.IdeologyActive) continue;
                try
                {
                    string[] both = key switch
                    {
                        "Roads" => new[] { "Notify_RoadsSettingChanged" },
                        "Borders" => new[] { "Notify_BordersSettingChanged" },
                        "Economy" or "Faiths" => new[] { "InvalidateAll" },
                        _ => Array.Empty<string>()
                    };
                    string[] once = key switch
                    {
                        "Parties" or "Figures" => new[] { "ObserveSettings" },
                        "RoadContracts" or "Roads" or "Economy" => new[] { "Notify_SwitchedOff" },
                        "PerfLog" => new[] { "StartPerfLog" },
                        _ => Array.Empty<string>()
                    };
                    var item = inventory.Single(t => t.key == key);
                    bool was = item.field(Stored);
                    ToggleOnce(key, both.Concat(once).ToArray());
                    Check(item.field(Stored) != was, "field unchanged " + key);
                    if (key == "RuntimeCompat") Status("after toggle", !was);
                    ToggleOnce(key, both);
                    if (key == "RuntimeCompat") Status("after toggle back", was);
                    Check(item.field(Stored) == was, "field not restored " + key);
                }
                finally { Restore(); }
            }
        }

        private void Status(string phase, bool enabled)
        {
            // Listing.Label resolves tagged strings, including color markup around durations.
            var block = new List<string>
            {
                "LW_Settings_RuntimeCompatRestart".Translate().Resolve(),
                "LW_Settings_RuntimeCompatStatus".Translate(("LW_RuntimeCompat_" + RuntimeCompatProbe.InstallStatus).Translate(),
                    ("LW_RuntimeCompat_" + RuntimeCompatProbe.SinkStatus).Translate(), ("LW_RuntimeCompat_" + RuntimeCompatProbe.SaveStatus).Translate()).Resolve(),
                "LW_Settings_RuntimeCompatProgress".Translate(RuntimeCompatProbe.Progress(false), RuntimeCompatProbe.Progress(true)).Resolve(),
                (RuntimeCompatProbe.SawWorldAcrossDay ? "LW_Settings_RuntimeCompatWorldViewObserved" : "LW_Settings_RuntimeCompatWorldViewPending").Translate().Resolve()
            };
            if (RuntimeCompatProbe.FilePath is string path)
            {
                block.Add("LW_Settings_RuntimeCompatFile".Translate(path).Resolve());
                block.Add((LegendsExport.CanOpenFolder ? "LW_Legends_OpenFolder" : "LW_Legends_ShowFolder").Translate());
            }
            int i = rows.FindIndex(r => r.key == "RuntimeCompat");
            Check(i >= 0 && Stored.runtimeCompatProbe == enabled, phase + " runtime toggle");
            for (int j = 0; j < block.Count; j++)
            {
                int at = i + 1 + j;
                Check(rows.Count(r => r.key == block[j]) == (enabled ? 1 : 0)
                    && (!enabled || (at < rows.Count && rows[at].key == block[j])), $"{phase} runtime row {j} expected visible={enabled} {block[j]}");
            }
        }

        private void Replace(string key, string value)
        {
            var entry = LanguageDatabase.activeLanguage.keyedReplacements[Prefix + key];
            replacements[Prefix + key] = entry.value;
            entry.value = value;
        }

        private void Order(string phase)
        {
            var actual = rows.Select(r => r.key).Where(k => inventory.Any(t => t.key == k)).ToArray();
            foreach (var group in groups)
            {
                if (name == "settings-expansions" && group != groups[1]) continue;
                var order = group.OrderBy(t => t.Text, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.key, StringComparer.Ordinal).Select(t => t.key);
                var got = actual.Where(k => group.Any(t => t.key == k));
                Check(got.SequenceEqual(order), $"{phase} expected {string.Join(",", order)} got {string.Join(",", got)}");
            }
            Check(actual.Length == inventory.Length && actual.Distinct().Count() == inventory.Length, phase + " missing or repeated row");
            Check(actual.Select(k => Array.FindIndex(groups, g => g.Any(t => t.key == k))).SequenceEqual(groups.SelectMany((g,i) => g.Select(_ => i))), phase + " group boundaries");
            if (name == "settings-order")
            {
                int i = rows.FindIndex(r => r.key == "frequency");
                Check(i >= 0 && i + 1 < rows.Count && rows[i+1].key == "rail"
                    && rows.Count(r => r.key == "frequency") == 1 && rows.Count(r => r.key == "rail") == 1
                    && slider.yMin >= rows[i].rect.yMax && slider.width > 0,
                    phase + " camp frequency label or rail detached");
                i = rows.FindIndex(r => r.key == "TownThreats");
                Check(i >= 0 && i + 2 < rows.Count && rows[i+1].key == "threats-often" && rows[i+2].key == "threats-rail"
                    && rows.Count(r => r.key == "threats-often") == 1 && rows[i+2].rect.yMin >= rows[i+1].rect.yMax && rows[i+2].rect.width > 0,
                    phase + " the attacks' frequency is not right below its switch");
                Status(phase, phase == "substituted" || originalRuntime);
            }
            Check(rows.Count(r => r.key == "LW_Report_Button".Translate().Resolve()) == 1, phase + " report button");
            var c = LivingWorldComponent.Instance;
            foreach (var (key, wanted) in new[] { ("PrepareRemoval", !c.preparedForRemoval), ("ResetTech", !c.preparedForRemoval), ("ReEnable", c.preparedForRemoval && c.CanAllocate) })
                Check(rows.Count(r => r.key == (Prefix + key).Translate().Resolve()) == (wanted ? 1 : 0), phase + " " + key);
        }

        private void ProbeOrder()
        {
            Order("English");
            try
            {
                if (name == "settings-order")
                {
                    Replace("Sieges", "Zulu");
                    Replace("Warfare", "Alpha");
                    Replace("PerfLog", "Zulu");
                    Replace("RuntimeCompat", "Alpha");
                    Replace("Economy", "Equal");
                    Replace("Diplomacy", "Equal");
                    Stored.runtimeCompatProbe = true;
                }
                else
                {
                    Replace("Faiths", "Zulu");
                    Replace("Xenotypes", "Alpha");
                }
                Draw(EventType.Repaint, Vector2.zero);
                Order("substituted");
            }
            finally { Restore(); }
            Draw(EventType.Repaint, Vector2.zero);
            Order("restored");
            if (name == "settings-order") ThreatsOften();
            if (name == "settings-order" && steps.Count == 1) Callbacks();
        }

        /// <summary>The slider of the attacks takes the mouse, and with its switch off it is grey, stands where it stood and takes none.</summary>
        private void ThreatsOften()
        {
            try
            {
                foreach (bool on in new[] { true, false })
                {
                    (Stored.townThreats, Stored.townThreatFrequency) = (on, 1f);
                    Draw(EventType.Repaint, Vector2.zero);
                    Order("attacks on=" + on);
                    Rect at = rows.Find(r => r.key == "threats-rail").rect;
                    Vector2 point = new Vector2(at.xMax - 6f, at.yMin + 6f) + viewport.position - Scroll;
                    int control = GUIUtility.hotControl;
                    try
                    {
                        GUIUtility.hotControl = GUIUtility.GetControlID(FocusType.Passive, at);
                        (onThreats, dragConsumed) = (true, false);
                        Draw(EventType.MouseDown, point);
                        dragging = true;
                        Draw(EventType.MouseDrag, point);
                    }
                    finally
                    {
                        onThreats = dragging = false;
                        GUIUtility.hotControl = control;
                        Widgets.ResetSliderDraggingIDs();
                    }
                    Check(dragConsumed == on && Stored.townThreatFrequency == (on ? LivingWorldSettings.TownThreatFrequencyMax : 1f), $"attacks on={on}: pressed={dragConsumed}, the slider was drawn to {Stored.townThreatFrequency}");
                }
            }
            finally { Restore(); }
            Draw(EventType.Repaint, Vector2.zero);
        }

        private Rect rail;
        private int phase;
        private void FrequencyProbe()
        {
            int i = rows.FindIndex(r => r.key == "frequency");
            if (i < 0 || rows.Count <= i + 1 || rows[i+1].key != "rail")
            {
                Fail("missing camp frequency label, tip or slider");
                return;
            }
            Check(slider.yMin >= rows[i].rect.yMax && Visible(slider), "rail detached or clipped");
            rail = slider;
            if (final) return;
            if (phase == 0)
            {
                Check(Raw == 1, "initial frequency");
                Frequency.SetValue(Stored, 1.13f);
                expected = 1.25f;
                phase++;
            }
            else if (phase == 1)
            {
                Check(Raw == 1.13f, "sentinel rewritten");
                Restore();
                expected = 1;
                phase++;
            }
            else if (targets.Count > 0) Drag(rail, targets.Dequeue());
            else if (phase == 2) { Drag(rail, 1); phase++; }
            else { Restore(); final = true; }
        }

        private bool Visible(Rect rect) => rect.width > 0 && rect.Overlaps(new Rect(Scroll, viewport.size));
        private string[] VisibleTargets() => name switch
        {
            "settings-order" => new[] { "LW_Settings_Simulation".Translate().Resolve(), "frequency" },
            "settings-expansions" => new[] { "Faiths", "Xenotypes", "LW_Settings_ResetTech".Translate().Resolve(), "LW_Settings_PrepareRemoval".Translate().Resolve() },
            _ => new[] { "frequency", "rail" }
        };

        private void Advance()
        {
            frame++;
            if (!installed)
            {
                if (name == "settings-order")
                {
                    // Batch untouched draws during a real repaint so the frame rate of the software renderer
                    // does not decide whether 35 samples fit into the readiness timeout.
                    sampling = true;
                    try
                    {
                        for (int i = 0; i < 35; i++) Draw(EventType.Repaint, Vector2.zero);
                    }
                    finally { sampling = false; }
                    if (samples.Count != 30 || Scroll.y != 0) throw new InvalidOperationException($"draw samples={samples.Count} scroll={Scroll}");
                    samples.Sort();
                    Log.Message($"[LivingWorld:settings] draw top 1280x720 n=30 median={(samples[14]+samples[15])/2:F4} p95={samples[28]:F4} max={samples[29]:F4} ms sorted={string.Join(",", samples)}");
                }
                InstallProbes();
                if (name == "settings-expansions") Scroll = new Vector2(0, Math.Max(0, height - viewport.height));
                return;
            }
            bool ready = final;
            if (name == "settings-bandit-frequency")
            {
                FrequencyProbe();
                // Keep both idle draws and the final capture natural. Pair each input with a fresh
                // dialog repaint without waiting for another software-rendered game frame.
                while (phase >= 2 && !final && nextFrame == null)
                {
                    Draw(EventType.Repaint, Vector2.zero);
                    FrequencyProbe();
                }
            }
            else if (!final)
            {
                ProbeOrder();
                Restore();
                Scroll = new Vector2(0, name == "settings-order" ? 0 : Math.Max(0, height - viewport.height));
                final = true;
            }
            else Order("capture");
            if (!ready || nextFrame != null) return;
            var visible = rows.Where(r => Visible(r.rect)).Select(r => r.key).ToArray();
            Check(name != "settings-expansions" || Math.Abs(Scroll.y - (height - viewport.height)) < 1, "bottom scroll missed");
            Check(VisibleTargets().All(visible.Contains), "missing visible controls at " + Scroll + " " + string.Join(",", visible));
            Check(Raw == originalFrequency && replacements.Count == 0, "stale capture");
            if (errors.Count != 0) Fail("probe failed");
            else TraceRepaint(dialog, visible);
        }
    }

    /// <summary>The settings-menus step: each choice row opens a FloatMenu of its enum (current ticked), and picking
    /// the next value lands on it. The marks row also proves the Off pick remembers the style it left.</summary>
    private sealed class SettingsMenusTour
    {
        private const string Tag = "[LivingWorld:settings-menus] ";
        private static readonly string[] RowLabels =
        {
            "LW_Settings_Letters".Translate().Resolve(),
            "LW_Settings_MapDetail".Translate().Resolve(),
            "LW_Settings_RelationMarks".Translate().Resolve(),
            "LW_Settings_WorldTraffic".Translate().Resolve(),
            "LW_Settings_Danger".Translate().Resolve(),
        };
        private static readonly Type[] LabeledPctArgs = { typeof(string), typeof(string), typeof(float), typeof(TextAnchor), typeof(string), typeof(string), typeof(Texture2D) };
        private static readonly Type[] ButtonArgs = { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) };
        private static SettingsMenusTour active;
        private static LivingWorldSettings Stored => LivingWorldMod.Stored;
        private readonly LivingWorldMod mod = LoadedModManager.GetMod<LivingWorldMod>();
        private readonly Harmony hooks = new("urekd.livingworld.tour.settings-menus");
        private readonly List<(string label, Rect rect)> rows = new();
        private readonly List<string> errors = new();
        private (string label, string button) pending;
        private LetterPolicy letterWas;
        private MapDetailLevel mapWas;
        private RelationMarkStyle marksWas, marksLastWas;
        private WorldTraffic trafficWas;
        private WorldDanger dangerWas;
        private Dialog_ModSettings dialog;
        private Rect body, viewport;
        private Vector2 savedScroll, screenPoint, savedMouse;
        private float savedHeight;
        private bool synthetic, clicking, inside, painted, final;
        private Rect clickRect;
        private int hits;

        private Vector2 Scroll
        {
            get => Traverse.Create(mod).Field("settingsScroll").GetValue<Vector2>();
            set => Traverse.Create(mod).Field("settingsScroll").SetValue(value);
        }

        internal void Open()
        {
            active = this;
            letterWas = Stored.letterPolicy;
            mapWas = Stored.mapDetail;
            marksWas = Stored.relationMarks;
            marksLastWas = Stored.relationMarksLast;
            trafficWas = Stored.worldTraffic;
            dangerWas = Stored.worldDanger;
            savedScroll = Scroll;
            savedMouse = Input.mousePosition;
            savedHeight = Traverse.Create(mod).Field("settingsHeight").GetValue<float>();
            dialog = new Dialog_ModSettings(mod);
            ExpectTraceRepaint(dialog, visible => final && errors.Count == 0 && ShotShows(visible));
            HoldTraceFixture(Cleanup);
            Patch(typeof(Dialog_ModSettings), "PreClose", nameof(BeforeClose));
            Patch(typeof(Dialog_ModSettings), "DoWindowContents", nameof(BeginDialog), nameof(EndDialog));
            Patch(typeof(LivingWorldMod), "DoSettingsWindowContents", nameof(BeginSettings), nameof(EndSettings));
            Patch(typeof(Listing_Standard), "ButtonTextLabeledPct", nameof(LabeledPending), args: LabeledPctArgs);
            Patch(typeof(Widgets), "ButtonText", nameof(ButtonPre), nameof(ButtonPost), ButtonArgs);
            Scroll = Vector2.zero;
            Find.WindowStack.Add(dialog);
        }

        private void Patch(Type type, string method, string prefix = null, string postfix = null, Type[] args = null)
        {
            HarmonyMethod Hook(string hook) => hook == null ? null : new HarmonyMethod(typeof(SettingsMenusTour), hook);
            hooks.Patch(AccessTools.Method(type, method, args), Hook(prefix), Hook(postfix));
        }

        private void Restore()
        {
            Stored.letterPolicy = letterWas;
            Stored.mapDetail = mapWas;
            Stored.relationMarks = marksWas;
            Stored.relationMarksLast = marksLastWas;
            Stored.worldTraffic = trafficWas;
            Stored.worldDanger = dangerWas;
        }

        private void Check(bool ok, string why) { if (!ok) errors.Add(why); }

        private void Fail(string why)
        {
            errors.Add(why);
            string message = "settings-menus " + string.Join(" / ", errors.Distinct());
            nextFrame = () => throw new InvalidOperationException(message);
        }

        private void Cleanup()
        {
            Log.Message(Tag + "done, errors=" + errors.Count);
            try
            {
                Restore();
                UnityEngine.InputSystem.InputSystem.QueueMouseMove(savedMouse);
                Scroll = savedScroll;
                Traverse.Create(mod).Field("settingsHeight").SetValue(savedHeight);
                FloatMenu menu = Find.WindowStack.Windows.OfType<FloatMenu>().FirstOrDefault();
                if (menu != null) Find.WindowStack.TryRemove(menu, false);
                if (Find.WindowStack.IsOpen(dialog)) Find.WindowStack.TryRemove(dialog, false);
                string file = (string)AccessTools.Method(typeof(LoadedModManager), "GetSettingsFilename").Invoke(null, new object[] { mod.Content.FolderName, mod.GetType().Name });
                Check(System.IO.File.Exists(file), "config missing after close");
                if (errors.Count != 0) throw new InvalidOperationException(string.Join(" / ", errors.Distinct()));
            }
            finally
            {
                active = null;
                hooks.UnpatchAll(hooks.Id);
            }
        }

        private static void BeforeClose(Dialog_ModSettings __instance)
        {
            if (active?.dialog != __instance) return;
            active.Restore();
        }

        private static void BeginDialog(Dialog_ModSettings __instance, Rect inRect)
        {
            if (active?.dialog != __instance) return;
            active.painted = false;
            active.body = inRect;
        }

        private static void EndDialog(Dialog_ModSettings __instance, bool __runOriginal)
        {
            var a = active;
            if (a == null || __instance != a.dialog || !__runOriginal || a.synthetic || !a.painted) return;
            if (!ExpectsTraceRepaint(__instance)) return;
            try { a.Advance(); }
            catch (Exception e) { a.Fail(e.ToString()); }
        }

        private static void BeginSettings(LivingWorldMod __instance, Rect inRect)
        {
            var a = active;
            if (a == null || a.mod != __instance || Find.WindowStack.currentlyDrawnWindow != a.dialog || !Find.WindowStack.CurrentWindowGetsInput) return;
            if (!a.synthetic && !ExpectsTraceRepaint(a.dialog)) return;
            a.inside = true;
            a.viewport = inRect;
            a.rows.Clear();
            a.pending = default;
        }

        private static void EndSettings(LivingWorldMod __instance, bool __runOriginal)
        {
            var a = active;
            if (a == null || a.mod != __instance || !a.inside) return;
            a.inside = false;
            a.painted = __runOriginal;
        }

        private static void LabeledPending(Listing_Standard __instance, string label, string buttonLabel)
        {
            if (active?.inside == true) active.pending = (label, buttonLabel);
        }

        private static bool ButtonPre(Rect rect, string label)
        {
            var a = active;
            if (a == null || !a.synthetic || !a.clicking || rect != a.clickRect) return true;
            if (Event.current.rawType is EventType.MouseDown or EventType.MouseDrag or EventType.MouseUp)
            {
                a.hits++;
                // The Linux host replaces the event position with the physical pointer when entering a
                // scroll view or group. Restore the synthetic pointer in this group's coordinates.
                Event.current.mousePosition = GUIUtility.ScreenToGUIPoint(a.screenPoint);
                a.Check(Event.current.type == Event.current.rawType, $"{Event.current.rawType} reached button as {Event.current.type}");
                a.Check(Mouse.IsOver(rect), $"button '{label}' missed at {Event.current.mousePosition} in {rect}");
            }
            return true;
        }

        private static void ButtonPost(Rect rect, string label)
        {
            var a = active;
            if (a?.inside != true || a.pending.label == null) return;
            string shown = label.EndsWith("...", StringComparison.Ordinal) ? label[..^3] : label;
            if (shown.Length > 0 && (shown == a.pending.button || a.pending.button.StartsWith(shown))) a.rows.Add((a.pending.label, rect));
            a.pending = default;
        }

        private void Draw(EventType type, Vector2 point)
        {
            var stack = Find.WindowStack;
            var saved = (Event.current, stack.currentlyDrawnWindow, dialog.windowRect, GUI.color, Text.Font, Text.Anchor);
            synthetic = true;
            try
            {
                stack.currentlyDrawnWindow = dialog;
                screenPoint = GUIUtility.GUIToScreenPoint(point);
                Event.current = new Event { rawType = type, type = type, mousePosition = point, button = 0 };
                dialog.DoWindowContents(body);
                Check(painted, "synthetic input missed dialog");
            }
            finally
            {
                synthetic = inside = false;
                (Event.current, stack.currentlyDrawnWindow, dialog.windowRect, GUI.color, Text.Font, Text.Anchor) = saved;
            }
        }

        private bool Visible(Rect rect) => rect.width > 0 && rect.Overlaps(new Rect(Scroll, viewport.size));

        // The shot needs the rows it can show: letters and danger; the menu of the traffic row stays open over the rest.
        private static bool ShotShows(IReadOnlyList<string> visible) =>
            visible.Contains(RowLabels[0]) && visible.Contains(RowLabels[2]);

        private void Advance()
        {
            if (final) return;
            // Every row begins inside the viewport at scroll 0 (1280x720); OpenMenu scrolls to one that is cut off.
            var missing = RowLabels.Where(l => !rows.Any(r => r.label == l && Visible(r.rect))).ToArray();
            Check(missing.Length == 0, "rows not visible at scroll 0: " + string.Join(",", missing) + " at " + Scroll);
            ProbeRows();
            final = true;
            var visible = rows.Where(r => Visible(r.rect)).Select(r => r.label).ToArray();
            Check(ShotShows(visible), "shot rows not visible at " + Scroll + " got " + string.Join(",", visible));
            if (errors.Count != 0) Fail("probe failed");
            else TraceRepaint(dialog, visible);
        }

        private FloatMenu OpenMenu(string rowLabel)
        {
            // A pick can change the layout below the row (the digest-days note appears when letters leave
            // Digest), so record the rects afresh right before clicking.
            Draw(EventType.Repaint, Vector2.zero);
            var row = rows.Find(r => r.label == rowLabel);
            Check(row.rect.width > 0, rowLabel + " row not drawn");
            if (row.rect.width <= 0) return null;
            if (row.rect.yMax > Scroll.y + viewport.height) Scroll = new Vector2(0f, row.rect.yMax - viewport.height);
            Vector2 point = row.rect.center + viewport.position - Scroll;
            Vector2 screen = GUIUtility.GUIToScreenPoint(point);
            // FloatMenu opens at the real pointer (UI.MousePositionOnUIInverted), not the synthetic event:
            // park the tour mouse on the clicked row so the menu opens beside it.
            UnityEngine.InputSystem.InputSystem.QueueMouseMove(new Vector2(screen.x, Screen.height - screen.y));
            int previousControl = GUIUtility.hotControl;
            clicking = true;
            clickRect = row.rect;
            hits = 0;
            try
            {
                // Without a capture the Linux host turns mouse events into Ignore when the physical
                // pointer is outside the scroll clip, even for an in-bounds event.
                GUIUtility.hotControl = GUIUtility.GetControlID(FocusType.Passive, row.rect);
                Draw(EventType.MouseDown, point);
                Draw(EventType.MouseUp, point);
            }
            finally
            {
                clicking = false;
                GUIUtility.hotControl = previousControl;
                Widgets.ResetSliderDraggingIDs();
            }
            FloatMenu menu = Find.WindowStack.Windows.OfType<FloatMenu>().FirstOrDefault();
            Log.Message(Tag + $"{rowLabel} click rect={row.rect} point={point} hits={hits} menu={(menu == null ? "none" : "open")}");
            Check(hits > 0, rowLabel + " click never reached the button");
            Check(menu != null, rowLabel + " click opened no menu");
            return menu;
        }

        private static string[] MenuLabels(string prefix, System.Array values) =>
            values.Cast<object>().Select(v => (prefix + v).Translate().Resolve().CapitalizeFirst()).ToArray();

        private void AssertMenu(FloatMenu menu, string[] expected, int ticked, string rowLabel)
        {
            if (menu == null) return;
            var options = Traverse.Create(menu).Field("options").GetValue<List<FloatMenuOption>>();
            Check(options != null && options.Count == expected.Length,
                $"{rowLabel} menu has {(options == null ? -1 : options.Count)} options, expected {expected.Length}");
            if (options == null || options.Count != expected.Length) return;
            for (int i = 0; i < expected.Length; i++)
                Check(options[i].Label == expected[i], $"{rowLabel} option {i} is '{options[i].Label}', expected '{expected[i]}'");
            int[] tickedNow = Enumerable.Range(0, options.Count).Where(i => options[i].extraPartOnGUI != null).ToArray();
            Check(tickedNow.SequenceEqual(new[] { ticked }), $"{rowLabel} ticked {string.Join(",", tickedNow)}, expected {ticked}");
            Log.Message(Tag + $"{rowLabel} menu [{string.Join(" | ", expected)}] ticked={expected[ticked]}");
        }

        private void Pick(FloatMenu menu, int index)
        {
            var options = Traverse.Create(menu).Field("options").GetValue<List<FloatMenuOption>>();
            if (options == null || index < 0 || index >= options.Count) { Check(false, "pick without options"); return; }
            options[index].Chosen(false, menu);
            Find.WindowStack.TryRemove(menu, false);
        }

        private void ProbeRows()
        {
            LetterPolicy[] letters = (LetterPolicy[])System.Enum.GetValues(typeof(LetterPolicy));
            int li = System.Array.IndexOf(letters, Stored.letterPolicy);
            int lnext = (li + 1) % letters.Length;
            FloatMenu menu = OpenMenu(RowLabels[0]);
            AssertMenu(menu, MenuLabels("LW_LetterPolicy_", letters), li, "letters");
            Pick(menu, lnext);
            Check(Stored.letterPolicy == letters[lnext], $"letters pick stored {Stored.letterPolicy}, expected {letters[lnext]}");
            Log.Message(Tag + $"letters picked {letters[lnext]} (stored)");

            MapDetailLevel[] details = (MapDetailLevel[])System.Enum.GetValues(typeof(MapDetailLevel));
            int mi = System.Array.IndexOf(details, Stored.mapDetail);
            int mnext = (mi + 1) % details.Length;
            menu = OpenMenu(RowLabels[1]);
            AssertMenu(menu, MenuLabels("LW_MapDetail_", details), mi, "map detail");
            Pick(menu, mnext);
            Check(Stored.mapDetail == details[mnext], $"map detail pick stored {Stored.mapDetail}, expected {details[mnext]}");
            Log.Message(Tag + $"map detail picked {details[mnext]} (stored)");

            RelationMarkStyle[] marks = (RelationMarkStyle[])System.Enum.GetValues(typeof(RelationMarkStyle));
            int ki = System.Array.IndexOf(marks, Stored.relationMarks);
            int knext = (ki + 1) % marks.Length;
            menu = OpenMenu(RowLabels[2]);
            AssertMenu(menu, MenuLabels("LW_RelationMarks_", marks), ki, "marks");
            Pick(menu, knext);
            RelationMarkStyle landed = Stored.relationMarks;
            Check(landed == marks[knext], $"marks pick stored {landed}, expected {marks[knext]}");
            if (landed == RelationMarkStyle.Off)
                Check(Stored.relationMarksLast == marks[ki], $"leaving {marks[ki]} for Off forgot it: last={Stored.relationMarksLast}");
            else
            {
                menu = OpenMenu(RowLabels[2]);
                Pick(menu, System.Array.IndexOf(marks, RelationMarkStyle.Off));
                Check(Stored.relationMarks == RelationMarkStyle.Off && Stored.relationMarksLast == landed,
                    $"marks Off pick stored {Stored.relationMarks}/{Stored.relationMarksLast}, expected Off/{landed}");
            }
            Log.Message(Tag + $"marks landed {landed}, Off-remember path checked");

            WorldDanger[] danger = (WorldDanger[])System.Enum.GetValues(typeof(WorldDanger));
            int di = System.Array.IndexOf(danger, Stored.worldDanger);
            int dnext = (di + 1) % danger.Length;
            menu = OpenMenu(RowLabels[4]);
            AssertMenu(menu, MenuLabels("LW_WorldDanger_", danger), di, "danger");
            Pick(menu, dnext);
            Check(Stored.worldDanger == danger[dnext], $"danger pick stored {Stored.worldDanger}, expected {danger[dnext]}");
            Log.Message(Tag + $"danger picked {danger[dnext]} (stored)");

            WorldTraffic[] traffic = (WorldTraffic[])System.Enum.GetValues(typeof(WorldTraffic));
            int ti = System.Array.IndexOf(traffic, Stored.worldTraffic);
            int tnext = (ti + 1) % traffic.Length;
            menu = OpenMenu(RowLabels[3]);
            AssertMenu(menu, MenuLabels("LW_WorldTraffic_", traffic), ti, "traffic");
            Pick(menu, tnext);
            Check(Stored.worldTraffic == traffic[tnext], $"traffic pick stored {Stored.worldTraffic}, expected {traffic[tnext]}");
            Log.Message(Tag + $"traffic picked {traffic[tnext]} (stored)");
            OpenMenu(RowLabels[3]); // the menu stays open for the shot
        }
    }
}
