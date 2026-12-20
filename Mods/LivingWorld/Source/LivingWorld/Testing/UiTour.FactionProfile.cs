using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The faction card and the readable war reasons on the tour (specs/faction-card.md §9): the card of a live faction staged with a break-away origin, two successions (one a new house
    /// after a fall), a war with a grudge cause and a war that ended, and the Wars page row with that cause. The fixture is injected while the window draws, never left in the world.
    /// LIVINGWORLD_TOUR_PROFILE_ONLY=1 trims the tour to the map step and these.
    /// </summary>
    public static partial class UiTour
    {
        private const string ProfileStep = "faction-profile", ProfileWarsStep = ProfileStep + "-wars", ReasonsStep = "war-reasons";

        private sealed class ProfileFixture
        {
            internal Faction subject;
            internal ChronicleLog log;
            internal List<War> wars;
            internal List<LegendRecord> legends;
            internal string origin, cause;
        }

        private static ProfileFixture profileFixture;

        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class FactionProfileTour
        {
            private static bool Prepare() => LegendsWorldTour.PrepareForTour();

            private static void Postfix(bool __runOriginal)
            {
                if (!__runOriginal || steps.Count == 0 || steps[0].name != "map" || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
                steps.Insert(endTraceStep++, (ProfileStep, ShowProfile));
                steps.Insert(endTraceStep++, (ProfileWarsStep, ShowProfileWars));
                steps.Insert(endTraceStep++, (ReasonsStep, ShowWarReasons));
            }
        }

        /// <summary>After every other tour's postfix, so the ranges they moved are the ones trimmed.</summary>
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class ProfileOnlyTour
        {
            private static bool Prepare() => Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_PROFILE_ONLY") == "1" && LegendsWorldTour.PrepareForTour();

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(bool __runOriginal)
            {
                if (!__runOriginal || steps.Count == 0 || steps[0].name != "map") return;
                steps.RemoveAll(s => s.name != "map" && s.name != ProfileStep && s.name != ProfileWarsStep && s.name != ReasonsStep);
                (firstTraceStep, endTraceStep) = (1, steps.Count);
            }
        }

        /// <summary>The staged records, on real factions: the busiest live one is the subject. Null (a loud skip) when the world has no three live factions.</summary>
        private static ProfileFixture StageProfile(LivingWorldComponent comp)
        {
            var strengths = ChroniclePage.LiveSettlements().ToLookup(town => town.Settlement.Faction, town => town.garrison);
            var live = comp.factionStates.Where(s => FactionNews.IsLive(comp, s?.faction) && !s.faction.def.permanentEnemy).Select(s => s.faction)
                .OrderByDescending(f => strengths[f].Sum()).ThenBy(f => f.loadID).ToList();
            if (live.Count < 3)
            {
                Log.Message("[LivingWorld:ui] SKIPPED faction card: the world has fewer than three live factions");
                return null;
            }
            Faction s = live[0], parent = live[1], foe = live[2];
            int now = SimClock.TicksAbs;
            int Day(int daysAgo) => now - daysAgo * GenDate.TicksPerDay;
            ChronicleEntry E(int id, string def, Faction a, Faction b, string text, int daysAgo, int cause = -1, string place = null) =>
                new() { id = id, defName = def, factionA = a?.loadID ?? -1, factionB = b?.loadID ?? -1, text = text, ticksAbs = Day(daysAgo), causeId = cause, placeName = place };
            const int declared = 31010;
            var fx = new ProfileFixture { subject = s, log = new ChronicleLog() };
            var split = E(31001, "LW_Rebellion", s, parent, "Hearthfall rose up against " + parent.Name + ". The rebels call themselves " + s.Name + ".", 420);
            var fell = E(31002, "LW_RulerFell", s, foe, "Edda, ruler of " + s.Name + ", died when " + foe.Name + " took Ashford.", 300, place: "Ashford");
            var house = E(31003, "LW_NewHouse", s, null, "House Vane seizes the rule of " + s.Name + ".", 299);
            var heir = E(31004, "LW_LeaderChanged", s, null, "" + s.Name + " has a new leader: Corin of House Vane succeeds Edda.", 299);
            var second = E(31005, "LW_LeaderChanged", s, null, s.Name + " has a new leader: Mara of House Vane succeeds Corin.", 120);
            var declaration = E(declared, "LW_WarDeclared", s, foe, s.Name + " declared war on " + foe.Name + " over an old grudge.", 40);
            fx.log.entries.AddRange(new[] { split, fell, house, heir, second, declaration,
                E(31006, "LW_SettlementCaptured", foe, s, foe.Name + " captured Ashford from " + s.Name + ".", 300, declared - 1), E(31007, "LW_SettlementRazed", foe, s, foe.Name + " razed Pell.", 30, declared) });
            string because = "LW_Grudge_Plundered".Translate("Hearthfall").Resolve();
            fx.cause = "LW_WarCause_GrudgeBecause".Translate(foe.Name, because).Resolve();
            fx.wars = new List<War>
            {
                new() { id = 31100, factionA = s.loadID, factionB = foe.loadID, nameA = s.Name, nameB = foe.Name, chronicleId = declared, cause = fx.cause, battles = 3, score = 450f,
                    startTicks = SimClock.Now - 40 * GenDate.TicksPerDay },
                new() { id = 31101, factionA = parent.loadID, factionB = s.loadID, nameA = parent.Name, nameB = s.Name, cause = "a border dispute", battles = 2, ended = true,
                    startTicks = SimClock.Now - 150 * GenDate.TicksPerDay, endTicks = SimClock.Now - 90 * GenDate.TicksPerDay },
            };
            int year = GenDate.Year(Day(500), 0f), day = GenDate.DayOfYear(Day(500), 0f);
            fx.legends = new List<LegendRecord>
            {
                new() { id = 31200, kind = LegendKind.War, year = year, day = (byte)day, factionA = s.loadID, factionB = parent.loadID, nameA = s.Name, nameB = parent.Name, detail = "years:3" },
            };
            WithProfileFixture(comp, fx, () => fx.origin = FactionProfile.Build(comp, s).Origin.text);
            return fx;
        }

        private static void WithProfileFixture(LivingWorldComponent comp, ProfileFixture fx, Action draw)
        {
            var saved = (comp.chronicle, comp.wars, comp.legends);
            (comp.chronicle, comp.wars, comp.legends) = (fx.log, fx.wars, fx.legends);
            try { draw(); }
            finally { (comp.chronicle, comp.wars, comp.legends) = saved; }
        }

        // The card sees the fixture only while it draws: a tick or a save between repaints sees the real world.
        private sealed class ProfilePreview(LivingWorldComponent comp, ProfileFixture fx) : Dialog_FactionProfile(fx.subject)
        {
            public override void DoWindowContents(Rect inRect) => WithProfileFixture(comp, fx, () => base.DoWindowContents(inRect));
        }

        private sealed class ReasonsPreview(LivingWorldComponent comp, ProfileFixture fx) : Page_Wars
        {
            public override void Draw(Rect rect) => WithProfileFixture(comp, fx, () => base.Draw(rect));
        }

        private static ProfilePreview profileWindow;

        private static void OpenProfile(bool toEnd)
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Faction card tour requires a live world");
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            profileFixture ??= StageProfile(comp);
            if (profileFixture == null) throw new InvalidOperationException("The faction card fixture could not be staged (see the SKIPPED line)");
            var fx = profileFixture;
            var speed = Find.TickManager.CurTimeSpeed;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused; // the real-control pass runs with the sim held
            WithProfileFixture(comp, fx, () => ExerciseRealControls(comp, fx));
            profileWindow = new ProfilePreview(comp, fx);
            var window = profileWindow;
            HoldTraceFixture(() =>
            {
                try { Find.WindowStack.TryRemove(window, doCloseSound: false); }
                finally { Find.TickManager.CurTimeSpeed = speed; }
            }, toEnd ? null : ProfileWarsStep);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.WindowStack.Add(window);
            if (toEnd) window.ScrollToEnd();
            // The rows of the card the shot must show: the origin and a succession with its how at the top; the war and its cause at the end.
            ExpectTraceRepaint(window, rows => toEnd
                ? rows.Any(r => r.Contains(fx.cause, StringComparison.OrdinalIgnoreCase)) && rows.Any(r => r.StartsWith("Against ", StringComparison.Ordinal))
                : rows.Contains(fx.origin) && rows.Any(r => r.Contains("(new house, after the fall of Ashford)")) && rows.Any(r => r.StartsWith("Foremost enemy: ", StringComparison.Ordinal)));
        }

        private static void ShowProfile() => OpenProfile(toEnd: false);

        // The same card, on its last section (the wars on record), for the shot of the war lines.
        private static void ShowProfileWars()
        {
            // The fixture of the step before stays (the window is kept through this step); only the scroll moves.
            if (profileWindow == null || !Find.WindowStack.IsOpen(profileWindow)) OpenProfile(toEnd: true);
            else
            {
                var fx = profileFixture;
                profileWindow.ScrollToEnd();
                ExpectTraceRepaint(profileWindow, rows => rows.Any(r => r.Contains(fx.cause, StringComparison.OrdinalIgnoreCase)) && rows.Any(r => r.StartsWith("Against ", StringComparison.Ordinal)));
            }
        }

        private static void ShowWarReasons()
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Wars tour requires a live world");
            CloseDialogs();
            if (profileWindow != null) Find.WindowStack.TryRemove(profileWindow, doCloseSound: false);
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            // A focused run of this step alone has no earlier step to have staged the fixture: stage it here.
            profileFixture ??= StageProfile(comp);
            var fx = profileFixture ?? throw new InvalidOperationException("The faction card fixture could not be staged (see the SKIPPED line)");
            var button = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var window = (MainTabWindow_Chronicle)button.TabWindow;
            var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            int index = pages.FindIndex(p => p is Page_Wars);
            var page = pages[index];
            var preview = new ReasonsPreview(comp, fx);
            var speed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                try { Find.MainTabsRoot.EscapeCurrentTab(playSound: false); }
                finally { pages[index] = page; Find.TickManager.CurTimeSpeed = speed; profileFixture = null; }
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            pages[index] = preview;
            Find.MainTabsRoot.SetCurrentTab(button, playSound: false);
            window.SelectPage(index);
            ExpectTraceRepaint(preview, rows => rows.Count >= 1 && rows[0].StartsWith(Page_Wars.CauseText(fx.wars[0]) + " · ", StringComparison.Ordinal));
        }

        /// <summary>The real controls lead here too: the Factions row's Profile button opens the staged card, and the guard closes a stale one.</summary>
        private static void ExerciseRealControls(LivingWorldComponent comp, ProfileFixture fx)
        {
            var tabButton = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var tab = (MainTabWindow_Chronicle)tabButton?.TabWindow;
            var pages = tab == null ? null : Traverse.Create(tab).Field("pages").GetValue<List<ChroniclePage>>();
            var page = pages?.OfType<Page_Factions>().FirstOrDefault();
            if (page == null) throw new InvalidOperationException("The chronicle tab has no Factions page: the real-control pass cannot run");
            var body = new Rect(0f, 0f, 930f, 620f);
            void Draw() => page.Draw(body);
            using var spy = new ProfileGuiSpy();
            spy.Render(Draw);
            var rect = spy.ButtonAfter("LW_Profile_Button".Translate().Resolve(), fx.subject.Name);
            if (rect == null) throw new InvalidOperationException("The Factions row drew no Profile button for the staged faction");
            spy.ClickAt(rect.Value, Draw);
            var open = Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().ToList();
            if (open.Count != 1) throw new InvalidOperationException(open.Count + " cards opened by the row's Profile button");
            fx.subject.defeated = true;
            try
            {
                var saved = (Event.current, Find.WindowStack.currentlyDrawnWindow, open[0].windowRect);
                try
                {
                    open[0].windowRect = new Rect(0f, 0f, 640f, 660f);
                    Find.WindowStack.currentlyDrawnWindow = open[0];
                    Event.current = new Event { type = EventType.Repaint, mousePosition = new Vector2(-1f, -1f) };
                    open[0].DoWindowContents(open[0].windowRect.ContractedBy(Window.StandardMargin).AtZero());
                }
                finally { (Event.current, Find.WindowStack.currentlyDrawnWindow, open[0].windowRect) = saved; }
                if (Find.WindowStack.Windows.Contains(open[0])) throw new InvalidOperationException("the stale card stayed open after the faction fell");
                Log.Message("[LivingWorld:ui] real controls: the row button opened the card and the guard closed the stale one");
            }
            finally { fx.subject.defeated = false; }
            foreach (var w in Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().ToList()) Find.WindowStack.TryRemove(w, doCloseSound: false);
        }

        /// <summary>Records the widgets a headless paint draws (the TownsGui/DeskGui pattern) so a check or the tour can click what a player clicks.</summary>
        internal sealed class ProfileGuiSpy : IDisposable
        {
            private static readonly System.Reflection.MethodInfo ButtonMethod = AccessTools.Method(typeof(Verse.Widgets), nameof(Verse.Widgets.ButtonText),
                new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) });
            private static readonly System.Reflection.MethodInfo InvisibleMethod = AccessTools.Method(typeof(Verse.Widgets), nameof(Verse.Widgets.ButtonInvisible),
                new[] { typeof(Rect), typeof(bool) });
            private static readonly System.Reflection.MethodInfo LabelMethod = AccessTools.Method(typeof(Verse.Widgets), nameof(Verse.Widgets.Label),
                new[] { typeof(Rect), typeof(string) });
            private static readonly System.Reflection.MethodInfo SectionMethod = AccessTools.Method(typeof(Verse.Widgets), nameof(Verse.Widgets.DrawMenuSection), new[] { typeof(Rect) });

            private static ProfileGuiSpy observing;
            private readonly HarmonyLib.Harmony hook = new("urekd.livingworld.test.profile.gui");
            internal readonly List<(string kind, Rect rect, string text)> Events = new();
            internal string LastLabel;

            internal ProfileGuiSpy()
            {
                hook.Patch(ButtonMethod, postfix: new HarmonyLib.HarmonyMethod(typeof(ProfileGuiSpy), nameof(Button)));
                hook.Patch(InvisibleMethod, postfix: new HarmonyLib.HarmonyMethod(typeof(ProfileGuiSpy), nameof(Invisible)));
                hook.Patch(LabelMethod, postfix: new HarmonyLib.HarmonyMethod(typeof(ProfileGuiSpy), nameof(Label)));
                hook.Patch(SectionMethod, postfix: new HarmonyLib.HarmonyMethod(typeof(ProfileGuiSpy), nameof(Section)));
            }

            private static bool Painting => observing != null && Event.current != null && Event.current.type == EventType.Repaint;
            private static void Button(Rect rect, string label, bool drawBackground, bool doMouseoverSound, bool active, TextAnchor? overrideTextAnchor) { if (Painting) observing.Events.Add(("button", rect, label)); }
            private static void Invisible(Rect butRect, bool doMouseoverSound) { if (Painting) observing.Events.Add(("invisible", butRect, observing.LastLabel)); }
            private static void Label(Rect rect, string label) { if (Painting) { observing.LastLabel = label; observing.Events.Add(("label", rect, label)); } }
            private static void Section(Rect rect) { if (Painting) observing.Events.Add(("section", rect, null)); }

            internal void Render(Action draw) => Run(draw, EventType.Repaint, new Vector2(-1f, -1f));
            internal void ClickAt(Rect rect, Action draw)
            {
                Run(draw, EventType.MouseDown, rect.center);
                Run(draw, EventType.MouseUp, rect.center);
                Run(draw, EventType.Repaint, new Vector2(-1f, -1f));
            }
            private void Run(Action draw, EventType type, Vector2 point)
            {
                var saved = Event.current;
                observing = this;
                Events.Clear();
                LastLabel = null;
                try { Event.current = new Event { rawType = type, type = type, button = 0, mousePosition = point }; draw(); }
                finally { observing = null; Event.current = saved; }
            }

            /// <summary>The row a widget belongs to: the events since the menu section that contains it. A control is only
            /// ever matched inside its own row, so a name of another row can never lend its button.</summary>
            private int RowOf(int i)
            {
                for (int j = i; j >= 0; j--)
                    if (Events[j].kind == "section" && Events[j].rect.Overlaps(Events[i].rect)) return j;
                return -1;
            }

            /// <summary>The button labelled <paramref name="label"/> in the row whose name label is <paramref name="name"/>.</summary>
            internal Rect? ButtonAfter(string label, string name)
            {
                for (int i = 0; i < Events.Count; i++)
                    if (Events[i].kind == "button" && Events[i].text == label)
                    {
                        int row = RowOf(i);
                        if (row < 0) continue;
                        for (int j = row + 1; j < i; j++)
                            if (Events[j].kind == "label" && Events[j].text == name) return Events[i].rect;
                    }
                return null;
            }

            /// <summary>The first button labelled <paramref name="label"/> (a header with no per-row name label).</summary>
            internal Rect? ButtonOnly(string label)
            {
                foreach (var e in Events)
                    if (e.kind == "button" && e.text == label) return e.rect;
                return null;
            }

            /// <summary>The invisible button covering the name label <paramref name="name"/> of its row (a Wars row's
            /// name): a name button is matched where it overlaps its own label, so an inert faction's row never lends
            /// a neighbour's button.</summary>
            internal Rect? InvisibleAfter(string name)
            {
                for (int i = 0; i < Events.Count; i++)
                    if (Events[i].kind == "invisible")
                    {
                        int row = RowOf(i);
                        if (row < 0) continue;
                        for (int j = row + 1; j < i; j++)
                            if (Events[j].kind == "label" && Events[j].text == name && Events[j].rect.Overlaps(Events[i].rect)) return Events[i].rect;
                    }
                return null;
            }

            public void Dispose()
            {
                hook.Unpatch(ButtonMethod, HarmonyLib.HarmonyPatchType.Postfix, hook.Id);
                hook.Unpatch(InvisibleMethod, HarmonyLib.HarmonyPatchType.Postfix, hook.Id);
                hook.Unpatch(LabelMethod, HarmonyLib.HarmonyPatchType.Postfix, hook.Id);
                hook.Unpatch(SectionMethod, HarmonyLib.HarmonyPatchType.Postfix, hook.Id);
                if (observing == this) observing = null;
            }
        }
    }
}
