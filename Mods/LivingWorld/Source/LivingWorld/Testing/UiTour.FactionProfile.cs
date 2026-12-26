using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Tours the faction card and readable war reasons (specs/faction-card.md §9); the staged fixture is injected only while the
    /// window draws, and LIVINGWORLD_TOUR_PROFILE_ONLY=1 trims the tour to these steps.</summary>
    public static partial class UiTour
    {
        private const string ProfileStep = "faction-profile", ProfileWarsStep = ProfileStep + "-wars", ReasonsStep = "war-reasons",
            ProfileEnemyLinkStep = ProfileStep + "-enemy-link", ProfileLegendLinkStep = ProfileStep + "-legend-link",
            ProfileTownLinkStep = ProfileStep + "-town-link", ProfileWarLinkStep = ProfileStep + "-war-link",
            ProfileLayoutStep = ProfileStep + "-layout";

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
                if (!__runOriginal || steps.FindIndex(s => s.name == "map") < 0 || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
                steps.Insert(endTraceStep++, (ProfileStep, ShowProfile));
                // The town jump reloads the planet: the shot must stand off the generating screen.
                DeclareSettle(ProfileTownLinkStep, 8f);
                steps.Insert(endTraceStep++, (ProfileEnemyLinkStep, ShowProfileEnemyLink));
                steps.Insert(endTraceStep++, (ProfileTownLinkStep, ShowProfileTownLink));
                steps.Insert(endTraceStep++, (ProfileLegendLinkStep, ShowProfileLegendLink));
                steps.Insert(endTraceStep++, (ProfileWarLinkStep, ShowProfileWarLink));
                steps.Insert(endTraceStep++, (ProfileLayoutStep, ShowProfileLayout));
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
                if (!__runOriginal || steps.FindIndex(s => s.name == "map") < 0) return;
                steps.RemoveAll(s => s.name != "map" && s.name != ProfileStep && s.name != ProfileEnemyLinkStep && s.name != ProfileTownLinkStep
                    && s.name != ProfileLegendLinkStep && s.name != ProfileWarLinkStep && s.name != ProfileLayoutStep && s.name != ProfileWarsStep && s.name != ReasonsStep);
                (firstTraceStep, endTraceStep) = (1, steps.Count);
            }
        }

        /// <summary>The staged records, on real factions: the busiest live one is the subject; null (a loud skip) when the world has no
        /// three live factions.</summary>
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

        private static void OpenProfile(bool toEnd, System.Action extraCleanup = null)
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
                try { extraCleanup?.Invoke(); Find.WindowStack.TryRemove(window, doCloseSound: false); }
                finally { Find.TickManager.CurTimeSpeed = speed; }
            }, toEnd ? null : ProfileWarsStep);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.WindowStack.Add(window);
            if (toEnd) window.ScrollToEnd();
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

        /// <summary>The card's links: the enemy line opens the Factions page on the enemy it names, and the rulers'
        /// succession lines stay plain text (no link paints over any of them).</summary>
        private static void ShowProfileEnemyLink()
        {
            profileLinkRepaints = 0;
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Faction card tour requires a live world");
            profileFixture ??= StageProfile(comp);
            var fx = profileFixture;
            if (fx == null) throw new InvalidOperationException("The faction card fixture could not be staged (see the SKIPPED line)");
            OpenProfile(toEnd: false);
            var (_, factions) = FactionsPageForLinks();
            int enemyId = fx.wars[0].factionB; // the active war's opponent: the tally's winner (its razed town decides)
            ResetCardScroll();
            using (var spy = new ProfileGuiSpy())
            {
                var rect = LinkContentRect();
                spy.Render(() => profileWindow.DoWindowContents(rect));
                AssertPlainRulers(spy);
                Rect row = LinkRowOver(spy, "Foremost enemy:", "the enemy line has no link");
                spy.ClickAt(row, () => profileWindow.DoWindowContents(rect));
            }
            ExpectTraceRepaint(factions, shown => shown.Contains("focus:" + enemyId) && Page_Factions.pendingFocus == -1 && ProfileLinkRepaint());
        }

        /// <summary>The largest-town line's link opens the town's story and closes the card with it (the card would otherwise
        /// sit on top of the story).</summary>
        private static void ShowProfileTownLink()
        {
            profileLinkRepaints = 0;
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Faction card tour requires a live world");
            profileFixture ??= StageProfile(comp);
            var fx = profileFixture;
            if (fx == null) throw new InvalidOperationException("The faction card fixture could not be staged (see the SKIPPED line)");
            OpenProfile(toEnd: false);
            ResetCardScroll();
            using (var spy = new ProfileGuiSpy())
            {
                var rect = LinkContentRect();
                spy.Render(() => profileWindow.DoWindowContents(rect));
                Rect row = LinkRowOver(spy, "Largest town:", "the largest-town line has no link");
                spy.ClickAt(row, () => profileWindow.DoWindowContents(rect));
            }
            if (Find.WindowStack.IsOpen(profileWindow)) throw new InvalidOperationException("the card stayed open over the story the link opened");
            if (!Find.WindowStack.TryRemove(typeof(Dialog_TownStory), doCloseSound: false)) throw new InvalidOperationException("the link did not open the town's story");
            Log.Message("[LivingWorld:ui] town link: the town's story opened and the card closed with it");
            // The card repaints once to satisfy the step's trace, then steps aside.
            Find.WindowStack.Add(profileWindow);
            ExpectTraceRepaint(profileWindow, rows =>
            {
                bool ok = rows.Contains(fx.origin) && rows.Any(r => r.Contains("(new house, after the fall of Ashford)"))
                    && rows.Any(r => r.StartsWith("Foremost enemy: ", StringComparison.Ordinal));
                if (ok) nextFrame = () => Find.WindowStack.TryRemove(profileWindow, doCloseSound: false);
                return ok;
            });
        }

        /// <summary>A war line's link opens the Wars page on that war's own focus (never toggling an already focused war
        /// off) and closes the card.</summary>
        private static void ShowProfileWarLink()
        {
            profileLinkRepaints = 0;
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Faction card tour requires a live world");
            profileFixture ??= StageProfile(comp);
            var fx = profileFixture;
            if (fx == null) throw new InvalidOperationException("The faction card fixture could not be staged (see the SKIPPED line)");
            FactionsPageForLinks();
            var tab = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>();
            var pages = Traverse.Create(tab).Field("pages").GetValue<List<ChroniclePage>>();
            int index = pages.FindIndex(p => p is Page_Wars);
            var real = pages[index];
            // The destination repaints through a preview page that keeps the fixture: the real page would resolve the
            // staged war id against the real records and draw no focus view.
            var preview = new ReasonsPreview(comp, fx);
            pages[index] = preview;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 0) OpenProfile(toEnd: true, () => pages[index] = real);
                else Find.WindowStack.Add(profileWindow);
                FactionsPageForLinks();
                using (var spy = new ProfileGuiSpy())
                {
                    var rect = LinkContentRect();
                    spy.Render(() => WithProfileFixture(comp, fx, () => profileWindow.DoWindowContents(rect)));
                    Rect row = LinkRowOver(spy, "Against", "the war line has no link");
                    spy.ClickAt(row, () => WithProfileFixture(comp, fx, () => profileWindow.DoWindowContents(rect)));
                }
                if (Find.WindowStack.IsOpen(profileWindow))
                {
                    var stuck = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>();
                    throw new InvalidOperationException($"the card stayed open over the Wars page (pass {pass}, chronicle={stuck != null})");
                }
                WithProfileFixture(comp, fx, () =>
                {
                    var window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>();
                    var wars = WarsPageOf(window);
                    if (wars == null || window.IsShowing(wars) != true) throw new InvalidOperationException("the war link did not open the Wars page");
                    if (wars.FocusOf(comp)?.id != fx.wars[0].id)
                        throw new InvalidOperationException("the war link did not focus the war the line names");
                });
            }
            Log.Message("[LivingWorld:ui] war link: the Wars page opened on the war's focus twice, the second click left it focused");
            string first = null;
            WithProfileFixture(comp, fx, () =>
            {
                var lines = preview.FocusLines(comp, fx.wars[0]);
                if (lines.Count == 0) throw new InvalidOperationException("the staged war has no focus lines to trace");
                first = lines[0].text;
            });
            ExpectTraceRepaint(preview, shown => first != null && shown.Contains(first));
        }

        /// <summary>The Wars page instance of an open chronicle tab, or null when the tab is gone.</summary>
        private static Page_Wars WarsPageOf(MainTabWindow_Chronicle window)
        {
            var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            return pages?.Find(p => p is Page_Wars) as Page_Wars;
        }

        /// <summary>Every linked line is one wrapped label like a plain one: its row covers the wrapped measure of the
        /// exact text it paints, the label never leaves the row width, and the whole row stays the click target.</summary>
        private static void ShowProfileLayout()
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Faction card tour requires a live world");
            profileFixture ??= StageProfile(comp);
            var fx = profileFixture;
            if (fx == null) throw new InvalidOperationException("The faction card fixture could not be staged (see the SKIPPED line)");
            OpenProfile(toEnd: false);
            FactionsPageForLinks(); // faction and war lines are links only while the Chronicle is open
            ResetCardScroll();
            using (var spy = new ProfileGuiSpy())
            {
                // A taller rect than the card's so every section paints in one pass; the width stays the card's.
                var rect = new Rect(0f, 0f, 640f, 2000f).ContractedBy(Window.StandardMargin).AtZero();
                spy.Render(() => profileWindow.DoWindowContents(rect));
                float width = rect.width - 16f;
                Text.Font = GameFont.Small;
                bool wrap = Text.WordWrap;
                Text.WordWrap = true;
                int wrapped = 0;
                try
                {
                    foreach (var (_, lines) in Dialog_FactionProfile.Sections(profileWindow.Shown))
                        foreach (ProfileLine line in lines)
                        {
                            if (line.target == ProfileTargetKind.None) continue;
                            string display = profileWindow.DisplayOf(line);
                            if (!LinkColourOf(display, out Color link))
                                throw new InvalidOperationException("a linked line is not drawn in the link colour: '" + line.text + "' -> '" + display + "'");
                            Color want = Widgets.NormalOptionColor;
                            if (Mathf.Abs(link.r - want.r) > 0.005f || Mathf.Abs(link.g - want.g) > 0.005f || Mathf.Abs(link.b - want.b) > 0.005f)
                                throw new InvalidOperationException($"the linked line's colour ({link.r:0.#},{link.g:0.#},{link.b:0.#}) is not the link colour ({want.r:0.#},{want.g:0.#},{want.b:0.#}): '{line.text}'");
                            float needed = Text.CalcHeight(display, width);
                            int drawn = 0;
                            Rect label = default;
                            for (int i = 0; i < spy.Events.Count; i++)
                                if (spy.Events[i].kind == "label" && spy.Events[i].text == display) { drawn++; label = spy.Events[i].rect; }
                            if (drawn != 1)
                                throw new InvalidOperationException($"the linked line drew as {drawn} labels, not one wrapped label: '{line.text}'");
                            if (label.height < needed - 0.5f)
                                throw new InvalidOperationException($"the linked line's row is {label.height:0.#} tall, the wrapped text needs {needed:0.#}: '{line.text}'");
                            if (label.width > width + 0.01f || label.xMax > width + 0.01f)
                                throw new InvalidOperationException($"the linked line's label exceeds the row width ({label.width:0.#} > {width:0.#}): '{line.text}'");
                            bool clickable = false;
                            for (int i = 0; i < spy.Events.Count; i++)
                                if (spy.Events[i].kind == "invisible" && spy.Events[i].rect.Overlaps(label)) { clickable = true; break; }
                            if (!clickable)
                                throw new InvalidOperationException("the linked line's row is not the click target: '" + line.text + "'");
                            if (needed > Text.CalcHeight("Ag", width) * 1.5f) wrapped++;
                        }
                }
                finally { Text.WordWrap = wrap; }
                if (wrapped == 0)
                    throw new InvalidOperationException("no linked line wrapped past one line: the check never saw a long name wrap");
                Log.Message($"[LivingWorld:ui] card layout: every linked line is one wrapped label within the row, {wrapped} of them multi-line");
            }
        }

        /// <summary>The colour a line's rich-text tag opens with, read back through the parser the renderer uses (a hex
        /// needs its '#'): false when the tag is missing, malformed or another colour.</summary>
        private static bool LinkColourOf(string display, out Color color)
        {
            color = default;
            const string open = "<color=";
            int start = display.IndexOf(open, StringComparison.Ordinal);
            if (start < 0) return false;
            start += open.Length;
            int end = display.IndexOf('>', start);
            if (end <= start) return false;
            return ColorUtility.TryParseHtmlString(display.Substring(start, end - start), out color);
        }

        /// <summary>A legends row's link opens the Factions page on the faction the record names (the card is reopened on
        /// its last section, where the legends row sits).</summary>
        private static void ShowProfileLegendLink()
        {
            profileLinkRepaints = 0;
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Faction card tour requires a live world");
            profileFixture ??= StageProfile(comp);
            var fx = profileFixture;
            if (fx == null) throw new InvalidOperationException("The faction card fixture could not be staged (see the SKIPPED line)");
            OpenProfile(toEnd: true);
            var (_, factions) = FactionsPageForLinks();
            LegendRecord legend = fx.legends[0];
            int linked = legend.factionA == fx.subject.loadID ? legend.factionB : legend.factionA;
            using (var spy = new ProfileGuiSpy())
            {
                var rect = LinkContentRect();
                spy.Render(() => profileWindow.DoWindowContents(rect));
                Rect row = LinkRowAfterHead(spy, "LW_Profile_Head_Legends".Translate().Resolve());
                spy.ClickAt(row, () => profileWindow.DoWindowContents(rect));
            }
            ExpectTraceRepaint(factions, shown => shown.Contains("focus:" + linked) && Page_Factions.pendingFocus == -1 && ProfileLinkRepaint());
        }

        /// <summary>The link steps' repaint gate: the focus trace must hold on two repaints (a warm-up frame cannot pass it).</summary>
        private static int profileLinkRepaints;

        private static bool ProfileLinkRepaint() => ++profileLinkRepaints >= 2;

        /// <summary>Opens the Chronicle on the Factions page for a link step and resets the last focus.</summary>
        private static (MainTabWindow_Chronicle window, Page_Factions factions) FactionsPageForLinks()
        {
            var tab = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var window = (MainTabWindow_Chronicle)tab.TabWindow;
            var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            var factions = pages.OfType<Page_Factions>().Single();
            Find.MainTabsRoot.SetCurrentTab(tab, playSound: false);
            window.SelectPage<Page_Factions>();
            factions.focusedFaction = -1;
            return (window, factions);
        }

        /// <summary>The content rect the card draws its rows in for a synthetic pass (the window's own layout rect).</summary>
        private static Rect LinkContentRect() => new Rect(0f, 0f, 640f, 660f).ContractedBy(Window.StandardMargin).AtZero();

        private static void ResetCardScroll() => Traverse.Create(profileWindow).Field("scroll").SetValue(Vector2.zero);

        /// <summary>The invisible-button row painted over the first label starting with <paramref name="prefix"/> (a link
        /// row of the card); throws when that row carries no link.</summary>
        private static Rect LinkRowOver(ProfileGuiSpy spy, string prefix, string missing)
        {
            for (int i = 0; i < spy.Events.Count; i++)
            {
                var label = spy.Events[i];
                if (label.kind != "label" || label.text == null || !label.text.StartsWith(prefix, StringComparison.Ordinal)) continue;
                for (int j = i + 1; j < spy.Events.Count; j++)
                    if (spy.Events[j].kind == "invisible" && spy.Events[j].rect.Overlaps(label.rect)) return spy.Events[j].rect;
                throw new InvalidOperationException(missing);
            }
            throw new InvalidOperationException("The card drew no row starting '" + prefix + "'");
        }

        /// <summary>The first link row painted under a section head (the legends section's one row).</summary>
        private static Rect LinkRowAfterHead(ProfileGuiSpy spy, string head)
        {
            int from = IndexOfLabel(spy, head);
            if (from < 0) throw new InvalidOperationException("The card drew no '" + head + "' section");
            for (int i = from + 1; i < spy.Events.Count; i++)
                if (spy.Events[i].kind == "invisible") return spy.Events[i].rect;
            throw new InvalidOperationException("the '" + head + "' section has no link row");
        }

        /// <summary>The rulers section's rows carry no link: no invisible row paints over any of them.</summary>
        private static void AssertPlainRulers(ProfileGuiSpy spy)
        {
            int from = IndexOfLabel(spy, "LW_Profile_Head_Leaders".Translate().Resolve());
            int to = IndexOfLabel(spy, "LW_Profile_Head_Enemy".Translate().Resolve());
            if (from < 0 || to < from) throw new InvalidOperationException("The card drew no rulers section");
            for (int i = from + 1; i < to; i++)
            {
                var label = spy.Events[i];
                if (label.kind != "label") continue;
                for (int j = 0; j < spy.Events.Count; j++)
                    if (spy.Events[j].kind == "invisible" && spy.Events[j].rect.Overlaps(label.rect))
                        throw new InvalidOperationException("a rulers row is linked: '" + label.text + "'");
            }
        }

        private static int IndexOfLabel(ProfileGuiSpy spy, string text)
        {
            for (int i = 0; i < spy.Events.Count; i++)
                if (spy.Events[i].kind == "label" && spy.Events[i].text == text) return i;
            return -1;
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

        /// <summary>The real controls lead here too: the Factions row's Profile button opens the staged card, and the guard closes a stale
        /// one.</summary>
        private static void ExerciseRealControls(LivingWorldComponent comp, ProfileFixture fx)
        {
            var tabButton = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var tab = (MainTabWindow_Chronicle)tabButton?.TabWindow;
            var pages = tab == null ? null : Traverse.Create(tab).Field("pages").GetValue<List<ChroniclePage>>();
            var page = pages?.OfType<Page_Factions>().FirstOrDefault();
            if (page == null) throw new InvalidOperationException("The chronicle tab has no Factions page: the real-control pass cannot run");
            var body = new Rect(0f, 0f, 930f, 100000f); // the page draws only the cards in view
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

        /// <summary>Records the widgets a headless paint draws (the TownsGui/DeskGui pattern) so a check or the tour can click what a
        /// player clicks.</summary>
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
                // Outside a GUI pass the host still answers "the real mouse is over a window" from its last pass, and GUI.Button then
                // drops every click: a mouse resting on any window would decide the replay.
                var backend = UnityStubs.Gui.GuiBackend.Current;
                var overWindow = backend == null ? null : AccessTools.Field(backend.GetType(), "physMouseOverWindow");
                object wasOver = overWindow?.GetValue(backend);
                observing = this;
                Events.Clear();
                LastLabel = null;
                try
                {
                    overWindow?.SetValue(backend, false);
                    Event.current = new Event { rawType = type, type = type, button = 0, mousePosition = point };
                    draw();
                }
                finally
                {
                    observing = null;
                    Event.current = saved;
                    overWindow?.SetValue(backend, wasOver);
                }
            }

            /// <summary>The row a widget belongs to (events since the containing menu section): a control is only ever matched inside its
            /// own row, so a name of another row can never lend its button.</summary>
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

            /// <summary>The invisible button covering the row's name label: matched where it overlaps its own label, so an inert
            /// faction's row never lends a neighbour's button.</summary>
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
