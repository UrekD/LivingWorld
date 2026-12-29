using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Drives the real new-game page chain (params → generation → site page → history → landing): the
    /// "history-prelanding" plan runs it headlessly, the tour's prelanding steps windowed. The plan goes back to the world params twice
    /// (after a whole history, then from the middle of one) and generates the same seed again: the first and the last history must be
    /// the same one (<see cref="HistoryChunkChecks.RegeneratedProblem"/>), though the page picked tiles with other start ticks.</summary>
    internal static class PreLandingChain
    {
        internal enum Stage { Idle, Configured, Generating, SitePage, HistoryRunning, RegenBack, RegenGenerating, HistoryDone, Landing, Landed, Failed }

        internal static Stage Chain { get; private set; }
        internal static string Failure { get; private set; }

        /// <summary>True while the chain owns the game (the tour's tick fast-forward and fixtures stand down).</summary>
        internal static bool Active => Chain is not (Stage.Idle or Stage.Landed or Stage.Failed);

        /// <summary>True when the mechanism lands on its own once the history is done (the plan); the tour drives the
        /// landing itself so its step can frame the shot.</summary>
        internal static bool AutoLand;

        /// <summary>The chain leaves the second history in its middle, once it passed this many days, and holds it there until it has
        /// (the back/regenerate proof; int.MaxValue leaves it out, and one history runs).</summary>
        internal static int RegenAfterDays = 5;

        internal static Page_CreateWorldParams WorldPage { get; private set; }
        internal static Page_SelectStartingSite SitePage { get; private set; }

        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private const int StartTimeoutMs = 180_000; // the history must start on the site page well inside this
        private const int DoneTimeoutMs = 600_000; // the whole chain (world gen + history) must fit the watchdog phase

        private static bool genQueued;
        private static Window preRegenWindow; // the run's progress window before the regeneration (must be closed after)
        private static int started; // the histories started so far
        private static int provisionalStart, firstStart; // the start tick of the tile the site page picked itself: for the running history, for the first one
        private static Page offStackIdeo; // the ideo page's PostOpen+Next run unadded: joining the window stack ends the engine application
        private static bool directLanding;  // the headless-only direct landing path is in use

        /// <summary>The windowed tour drives the real page continuation; headless plans keep the documented fallback.</summary>
        private static bool Windowed => Testing.AutoTest.Plan == "uitour";

        internal static void Begin()
        {
            try
            {
                // The progress window is this chain's regeneration evidence; lift the autotest suppression for it.
                System.Environment.SetEnvironmentVariable("LW_PROGRESS_WINDOW_IN_AUTOTEST", "1");
                LandingSettle.LastShift = null;
                WorldHistory.TestPause = false; // the first history runs whole; StartRegen holds the later ones
                started = 0;
                Game.ClearCaches();
                Rand.PushState(20261029);
                try { Current.Game = new Game(); }
                finally { Rand.PopState(); }
                Current.Game.InitData = new GameInitData();
                Scenario scen = ScenarioDefOf.Crashlanded.scenario;
                Current.Game.Scenario = scen;
                scen.PreConfigure();
                // startedFromEntry stays false (as in AutoTest.StartGame): the player faction takes an ideoligion at
                // world generation; the ideo page re-picks it on its way to the landing.
                Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, DifficultyDefOf.Rough);
                // The scenario's own stitched chain: the real page instances, the real next links.
                Page first = scen.GetFirstConfigPage();
                WorldPage = first?.next as Page_CreateWorldParams;
                SitePage = WorldPage?.next as Page_SelectStartingSite;
                if (WorldPage == null || SitePage == null) { Fail("the scenario's page chain has no world params/site page pair"); return; }
                // Pin the harness's fixed world parameters (the page would randomise them on its first draw).
                // Its first opening (going back from the site page) would set them all anew, the seed too, so that has to be behind it.
                var t = Traverse.Create(WorldPage);
                WorldPage.Reset();
                t.Field("initialized").SetValue(true);
                t.Field("seedString").SetValue("livingworld");
                t.Field("planetCoverage").SetValue(0.3f);
                Chain = Stage.Configured;
                LWLog.Message("[LivingWorld:prelanding] chain: configured on the scenario's real page chain");
            }
            catch (System.Exception e)
            {
                Fail("begin: " + e.GetBaseException().Message);
            }
        }

        /// <summary>Advances the chain one frame's worth; call every frame while the caller owns the chain. Returns the
        /// current stage; the caller fails the run on <see cref="Stage.Failed"/> and moves on from <see cref="Stage.Landed"/>.</summary>
        internal static Stage StepUpdate()
        {
            if (Chain is Stage.Failed or Stage.Landed or Stage.Idle) return Chain;
            try
            {
                switch (Chain)
                {
                    case Stage.Configured:
                        if (!genQueued)
                        {
                            // The params page's own Next: it queues the real asynchronous world generation (and
                            // returns false - the queued event is the continuation).
                            Traverse.Create(WorldPage).Method("CanDoNext").GetValue<bool>();
                            if (!LongEventHandler.AnyEventNowOrWaiting) { Fail("the world params page refused to generate"); break; }
                            genQueued = true;
                            Chain = Stage.Generating;
                            Clock.Restart();
                            LWLog.Message("[LivingWorld:prelanding] chain: the params page queued the real world generation");
                        }
                        break;
                    case Stage.Generating:
                        if (GenerationDone() && WindowOfType<Page_SelectStartingSite>() != null)
                        {
                            Chain = Stage.SitePage;
                            Clock.Restart();
                            LWLog.Message("[LivingWorld:prelanding] chain: world generated, the site page opened");
                        }
                        else if (Clock.ElapsedMilliseconds > StartTimeoutMs) Fail("the world generation did not finish (or the site page never opened)");
                        break;
                    case Stage.SitePage:
                        if (WorldHistory.Running) { Chain = Stage.HistoryRunning; Clock.Restart(); LWLog.Message("[LivingWorld:prelanding] chain: the history started on the site page"); NoteFirst(); }
                        else if (WorldHistory.Landed) { Chain = Stage.HistoryDone; NoteFirst(); OnHistoryDone(); } // only a completed tail sets it
                        else if (WorldHistory.Failed || LivingWorldComponent.Instance?.historyFailed == true) Fail("the history ended without landing it");
                        else if (Clock.ElapsedMilliseconds > StartTimeoutMs) Fail("the history did not start on the site page (nothing starts it there in this build)");
                        break;
                    case Stage.HistoryRunning:
                        if (started == 2 && WorldHistory.ProgressDays >= RegenAfterDays) { StartRegen(); break; }
                        if (!WorldHistory.Running)
                        {
                            LivingWorldComponent comp = LivingWorldComponent.Instance;
                            if (comp == null || !comp.historyDone || comp.historyFailed || WorldHistory.Failed || !WorldHistory.Landed)
                                Fail("the history ended without landing it (failed=" + (comp?.historyFailed ?? true) + ")");
                            else { Chain = Stage.HistoryDone; OnHistoryDone(); }
                        }
                        else if (Clock.ElapsedMilliseconds > DoneTimeoutMs) Fail("the history did not finish in time");
                        break;
                    case Stage.RegenBack:
                        // What the site page's Back button does: the params page reopens over the same world.
                        if (WindowOfType<Page_CreateWorldParams>() != null)
                        {
                            Traverse.Create(WorldPage).Method("CanDoNext").GetValue<bool>();
                            if (!LongEventHandler.AnyEventNowOrWaiting) { Fail("the params page refused to regenerate"); break; }
                            Chain = Stage.RegenGenerating;
                            Clock.Restart();
                            LWLog.Message("[LivingWorld:prelanding] regen: back at the world params, regenerating");
                        }
                        else if (Clock.ElapsedMilliseconds > DoneTimeoutMs) Fail("regen: the site page never went back");
                        break;
                    case Stage.RegenGenerating:
                        if (GenerationDone() && WindowOfType<Page_SelectStartingSite>() != null)
                        {
                            System.Collections.Generic.List<Window> windows = StackWindows();
                            if (preRegenWindow != null && windows != null && windows.Contains(preRegenWindow))
                                Fail("regen: the abandoned run's window survived the regeneration");
                            else if (!WorldHistory.Running) Fail("regen: the new world's history did not start on the site page");
                            else
                            {
                                started++;
                                Chain = Stage.HistoryRunning;
                                Clock.Restart();
                                LWLog.Message($"[LivingWorld:prelanding] regen: nothing of the history before is left running and history {started} started");
                                NoteProvisionalTile();
                                if (started < Histories || Chain == Stage.Failed) break;
                                OtherProvisionalTile();
                                WorldHistory.TestPause = false;
                            }
                        }
                        else if (Clock.ElapsedMilliseconds > DoneTimeoutMs) Fail("regen: the new generation did not finish");
                        break;
                    case Stage.HistoryDone:
                        if (AutoLand)
                        {
                            if (started < Histories)
                            {
                                WorldHistory.ReplayStop(); // the panel closes itself once its page is gone; no frame draws it here
                                StartRegen();
                                break;
                            }
                            if (Histories > 1 && HistoryChunkChecks.RegeneratedProblem() is { } differs) { Fail("regen: " + differs); break; }
                            ProveReplay();
                            if (Chain == Stage.Failed) break; // the proof failed: never land over it
                            Land();
                        }
                        break;
                    case Stage.Landing:
                        if (offStackIdeo != null && WindowOfType<Page_SelectStartingSite>() == null)
                        {
                            RunOffStackIdeo();
                            break;
                        }
                        // The headless direct landing drives no pages (the host ends the app inside their DoNext/Close).
                        if (!directLanding) DriveLandingPages();
                        if (Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null && !LongEventHandler.AnyEventNowOrWaiting)
                        {
                            Chain = Stage.Landed;
                            LWLog.Message("[LivingWorld:prelanding] chain: landed on the map");
                            ProveLandingDates();
                        }
                        else if (Clock.ElapsedMilliseconds > DoneTimeoutMs) Fail("the landing never completed");
                        break;
                }
            }
            catch (System.Exception e)
            {
                Fail("step: " + e.GetBaseException().Message);
            }
            return Chain;
        }

        /// <summary>The tour's landing step: land once the history is done.</summary>
        internal static void LandIfReady()
        {
            if (Chain == Stage.HistoryDone) Land();
        }
        private static bool GenerationDone() => !LongEventHandler.AnyEventNowOrWaiting;

        private static T WindowOfType<T>() where T : class => Find.WindowStack?.WindowOfType<T>();

        private static System.Collections.Generic.List<Window> StackWindows() =>
            Find.WindowStack == null ? null : Traverse.Create(Find.WindowStack).Field("windows").GetValue<System.Collections.Generic.List<Window>>();

        /// <summary>Back to the world params (the site page's Back), after a whole history or in the middle of one, remembering the run's
        /// window so the regeneration can prove it was closed.</summary>
        private static void StartRegen()
        {
            // A frame's worth of days may be the whole history: without the hold the way back from its middle would silently not happen.
            // The last history waits at its start until its tile is another one than the first history's.
            WorldHistory.TestPauseDay = started == 1 ? RegenAfterDays : 0;
            WorldHistory.TestPause = true;
            preRegenWindow = Traverse.Create(typeof(WorldHistory)).Field("runWindow").GetValue<Window>();
            Chain = Stage.RegenBack;
            Clock.Restart();
            AccessTools.Method(typeof(Page), "DoBack").Invoke(SitePage, null);
            if (started == 2 && (WorldHistory.Running || SimClock.InHistory || SimClock.LandingBase != null || LandingHistory.Hooked
                || preRegenWindow?.IsOpen == true))
            {
                Fail("regen: Back left the unfinished history, its clock or its window active before regeneration");
                return;
            }
            LWLog.Message($"[LivingWorld:prelanding] regen: going back from the site page (history {started}, {(WorldHistory.Running ? "running" : "done")}, day {WorldHistory.ProgressDays}, window {(preRegenWindow != null ? "open" : "none")})");
        }

        private static void OnHistoryDone()
        {
            Clock.Restart();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            LWLog.Message($"[LivingWorld:prelanding] chain: history done before the landing ({comp?.chronicle?.Count ?? -1} chronicle entries)");
            if (started == 2) Fail("the history ended before the chain could go back from its middle");
        }

        /// <summary>The histories the chain starts: a whole one, one it leaves in the middle, and the first one's twin. The synchronous driver has no mid-history to go back from.</summary>
        private static int Histories => RegenAfterDays == int.MaxValue || HistoryChunkChecks.ForceSync ? 1 : 3;

        private static void NoteFirst()
        {
            started = 1;
            NoteProvisionalTile();
            firstStart = provisionalStart;
        }

        /// <summary>The page has picked a tile of its own and the history runs: it must run from the fixed base, not from that tile.</summary>
        private static void NoteProvisionalTile()
        {
            PlanetTile tile = Find.GameInitData.startingTile;
            provisionalStart = StartTicksOf(tile);
            if (!WorldHistory.Running) return; // it ended within a frame: its clock is gone
            LWLog.Message($"[LivingWorld:prelanding] chain: the page picked tile {tile} itself (start tick {provisionalStart}); the history runs from tick {SimClock.FrozenTicksAbs}");
            if (SimClock.FrozenTicksAbs != SimClock.LandingBaseTicksAbs)
                Fail($"the history runs from tick {SimClock.FrozenTicksAbs}, not from the fixed base {SimClock.LandingBaseTicksAbs}: it follows the tile the page picked");
        }

        /// <summary>The last history's days must see another provisional tile than the first one's, or their being the same says nothing about the tile.
        /// The page picks at random, so its own pick is replaced when it starts at the same tick.</summary>
        private static void OtherProvisionalTile()
        {
            if (provisionalStart != firstStart) return;
            if (!TryFindTile(firstStart, out PlanetTile tile)) { Fail("regen: no tile with another start tick than the first history's"); return; }
            Find.GameInitData.startingTile = tile;
            NoteProvisionalTile();
        }

        /// <summary>A tile to land on whose colony starts at another tick than this (null: any).</summary>
        private static bool TryFindTile(int? notAt, out PlanetTile tile)
        {
            var reasons = new StringBuilder();
            for (int i = 0; i < 200; i++)
            {
                tile = TileFinder.RandomStartingTile();
                reasons.Clear();
                if (tile.Valid && TileFinder.IsValidTileForNewSettlement(tile, reasons) && StartTicksOf(tile) != notAt) return true;
            }
            tile = PlanetTile.Invalid;
            return false;
        }

        /// <summary>The tick a colony on this tile starts at (GenTicks.ConfiguredTicksAbsAtGameStart, without a season of its own).</summary>
        private static int StartTicksOf(PlanetTile tile) => (int)TwelfthUtility.FindStartingWarmTwelfth(tile) * GenDate.TicksPerTwelfth
            + (6 + (24 - GenDate.TimeZoneAt(Find.WorldGrid.LongLatOf(tile).x)) % 24) * GenDate.TicksPerHour;

        /// <summary>The past ends where the colony starts: the opening entry has the game's own start tick, and nothing in the
        /// chronicle or the legends is dated later than now.</summary>
        private static void ProveLandingDates()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int start = Find.TickManager.gameStartAbsTick, now = Find.TickManager.TicksAbs;
            if (SimClock.LandingBase != null || LandingSettle.LastShift is not { } shift) { Fail("the landing did not settle the past"); return; }
            if (shift != start - SimClock.LandingBaseTicksAbs) { Fail($"the past moved {shift} ticks, expected {start - SimClock.LandingBaseTicksAbs}"); return; }
            ChronicleEntry opening = comp.chronicle.entries.FindLast(e => e.defName == "LW_StoryBegins");
            if (opening == null || opening.ticksAbs != start) { Fail($"the colony starts at tick {start}, its history ends at {opening?.ticksAbs.ToString() ?? "(no opening entry)"}"); return; }
            int late = comp.chronicle.entries.Count(e => e.ticksAbs > now);
            if (late > 0) { Fail($"{late} chronicle entries are dated after the landing"); return; }
            int year = GenDate.Year(now, 0f), day = GenDate.DayOfYear(now, 0f);
            int lateLegends = comp.legends.Count(r => r.year > year || (r.year == year && r.day > day));
            if (lateLegends > 0) { Fail($"{lateLegends} legend records are dated after the landing"); return; }
            LWLog.Message($"[LivingWorld:prelanding] dates: the past ends at the colony's start (tick {start}, the page's own tile {provisionalStart}, moved by {shift})");
        }

        /// <summary>Headless proof of the replay: every recorded event carries a picture and the map shows it - event 0
        /// at the opening, each later event at its step; a refused or missing picture fails the run.</summary>
        private static void ProveReplay()
        {
            if (WorldHistory.ReplayFailed) { Fail("replay: it failed before its first step"); return; }
            if (!WorldHistory.ReplayPlaying)
            {
                if (WorldHistory.LastReplayMode != HistoryTimeLapseMode.Off && WorldHistory.ReplayRecorded > 0)
                    Fail($"replay: {WorldHistory.ReplayRecorded} events were recorded and none is shown");
                else LWLog.Message("[LivingWorld:prelanding] replay: none (time-lapse off or nothing recorded)");
                return;
            }
            int events = WorldHistory.ReplayEvents.Count;
            int opened = WorldHistory.ReplayCursor; // the panel's own timer may have stepped once
            if (!FoundingsShown(out string foundWhy, required: WorldHistory.LastYearsUsed > 1)) { WorldHistory.ReplayStop(); Fail("replay: " + foundWhy); return; }
            for (int i = 0; i < events; i++)
                if (WorldHistory.ReplayPictureOf(i) < 0)
                {
                    WorldHistory.ReplayStop();
                    Fail($"replay: recorded event {i} carries no picture");
                    return;
                }
            int firstYear = WorldHistory.ReplayYearOf(WorldHistory.ReplayEvents[0]), lastYear = WorldHistory.ReplayYearOf(WorldHistory.ReplayEvents[events - 1]);
            if (firstYear > lastYear || lastYear != WorldHistory.LastYearsUsed)
            {
                WorldHistory.ReplayStop();
                Fail($"replay: it counts years {firstYear} to {lastYear} of a history of {WorldHistory.LastYearsUsed}");
                return;
            }
            if (ReplayByHand(opened) is { } handWhy) { WorldHistory.ReplayStop(); Fail("replay by hand: " + handWhy); return; }
            int finalRevision = Territory.Current?.revision ?? -1;
            TerritorySource[] finalSources = WorldHistory.ReplayFinalPicture;
            int publishesBefore = Territory.ReplayPublishes;
            // The opening publish happened when the replay started: the map must already show its event's picture.
            if (!SamePicture(WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(opened)), Territory.Current?.sources, out string whyOpen))
            {
                WorldHistory.ReplayStop();
                Fail($"replay: the opening does not show event {opened}'s picture (" + whyOpen + ")");
                return;
            }
            int steps = 0, marked = HistoryReplayMap.ChangeCount > 0 ? 1 : 0; // the steps that marked a town on the map, the opening among them
            string change = TownChangeFrom(opened);
            string stepWhy = null;
            while (WorldHistory.ReplayPlaying && steps < events)
            {
                try { WorldHistory.ReplayStep(); }
                catch (System.Exception e) { stepWhy = "stepping threw: " + e.GetBaseException().Message; break; }
                steps++;
                int cur = WorldHistory.ReplayCursor; // -1 once the last event stopped it
                if (HistoryReplayMap.ChangeCount > 0) marked++;
                if (cur >= 0 && !SamePicture(WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(cur)), Territory.Current?.sources, out string why))
                {
                    stepWhy = $"step {steps} does not show event {cur}'s picture ({why})";
                    break;
                }
            }
            if (stepWhy != null || steps != events - opened)
            {
                WorldHistory.ReplayStop();
                Fail("replay: " + (stepWhy ?? $"played {steps} of {events - opened} events"));
                return;
            }
            if (WorldHistory.ReplayPublishFails > 0 || WorldHistory.ReplayFailed)
            {
                WorldHistory.ReplayStop();
                Fail($"replay: {WorldHistory.ReplayPublishFails} picture publishes were refused (failed={WorldHistory.ReplayFailed})");
                return;
            }
            if (marked == 0 && change != null)
            {
                WorldHistory.ReplayStop();
                Fail($"replay: no step marked a town on the map, though {change}");
                return;
            }
            int delta = Territory.ReplayPublishes - publishesBefore;
            if (delta != events - opened - 1) // every step after the opening publishes its own picture once
            {
                WorldHistory.ReplayStop();
                Fail($"replay: published {delta} pictures, expected {events - opened - 1}");
                return;
            }
            LWLog.Message($"[LivingWorld:prelanding] replay: played as state - {steps} steps, {delta} picture publishes, all {events} events picture-checked, {marked} steps with a changed town, borders revision {finalRevision} -> {Territory.Current?.revision}");
            if (!SamePicture(finalSources, Territory.Current?.sources, out string finalWhy))
            {
                Fail("replay: the final picture was not restored after the stop (" + finalWhy + ")");
                return;
            }
            LWLog.Message("[LivingWorld:prelanding] replay: every event published and the final picture is back");
        }

        /// <summary>The replay's buttons, keys and timer: back shows each step as forward did (picture, marks, text), a step by hand waits
        /// for Play, and a text has its whole time. Leaves the replay paused at <paramref name="opened"/>; null when all of it holds.</summary>
        private static string ReplayByHand(int opened)
        {
            HistoryReplayPanel panel = WorldHistory.ReplayPanel;
            if (panel == null) return "it has no panel";
            int last = WorldHistory.ReplayEvents.Count - 1;
            if (last == 0) return null;
            var changes = (Dictionary<int, TownChange>)AccessTools.Field(typeof(HistoryReplayMap), "changes").GetValue(null);
            string Shown() => WorldHistory.ReplayCursor + " " + WorldHistory.ReplayShown?.id + " " + string.Join(",", changes.OrderBy(c => c.Key).Select(c => c.Key + ":" + c.Value));
            string Wrong(string step)
            {
                if (!WorldHistory.ReplayPlaying) return step + " ended the replay";
                if (!panel.Paused) return step + " did not pause it";
                int at = WorldHistory.ReplayCursor;
                return SamePicture(WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(at)), Territory.Current?.sources, out string why) ? null : $"{step} does not show event {at}'s picture ({why})";
            }
            void Press(KeyCode key)
            {
                Event before = Event.current;
                try { Event.current = new Event { type = EventType.KeyDown, keyCode = key }; panel.ExtraOnGUI(); }
                finally { Event.current = before; }
            }

            while (WorldHistory.ReplayCursor > 0) panel.Back();
            var forward = new List<string> { Shown() };
            while (WorldHistory.ReplayPlaying && WorldHistory.ReplayCursor < last)
            {
                panel.Forward();
                if (Wrong("forward") is { } why) return why;
                forward.Add(Shown());
            }
            for (int i = forward.Count - 2; i >= 0; i--)
            {
                panel.Back();
                if (Wrong("back") is { } why) return why;
                if (Shown() != forward[i]) return $"back shows '{Shown()}' where forward showed '{forward[i]}'";
            }
            panel.ToEnd();
            if (Wrong("to the end") is { } endWhy) return endWhy;
            if (Shown() != forward[^1]) return $"to the end shows '{Shown()}', forward showed '{forward[^1]}'";

            AccessTools.Field(typeof(HistoryReplayMap), "following").SetValue(null, false); // the player moved the map
            Press(KeyCode.LeftArrow);
            if (Shown() != forward[^2]) return "the left arrow does not go back";
            if (!HistoryReplayMap.Turning) return "the view does not turn to the event after a step by hand";
            Press(KeyCode.RightArrow);
            if (Shown() != forward[^1]) return "the right arrow does not go forward";
            while (WorldHistory.ReplayCursor > 0) panel.Back();
            float now = 1000f, stays = WorldHistory.ReplaySeconds(WorldHistory.ReplayShown.text);
            panel.Advance(now);
            panel.Advance(now += 500f);
            if (WorldHistory.ReplayCursor != 0) return "it played on by itself after a step by hand";
            Press(KeyCode.Space);
            panel.Advance(now);
            panel.Advance(now + stays - 0.1f);
            if (WorldHistory.ReplayCursor != 0) return $"the first text did not have its {stays:F1} s";
            panel.Advance(now + stays + 0.1f);
            if (Shown() != forward[1]) return "Play does not go on once the text had its time";
            Press(KeyCode.Space);
            if (!panel.Paused) return "the space bar does not pause";
            WorldHistory.ReplayGoTo(opened, 1);
            LWLog.Message($"[LivingWorld:prelanding] replay by hand: {forward.Count} steps forward and back show the same, the first text stays {stays:F1} s");
            return null;
        }

        /// <summary>The first event from this one on that changes a town on the surface and lasts into its picture (null: none).</summary>
        private static string TownChangeFrom(int first)
        {
            for (int i = first; i < WorldHistory.ReplayEvents.Count; i++)
            {
                ChronicleEntry e = WorldHistory.ReplayEvents[i];
                if (e.defName is "LW_SettlementFounded" or "LW_RuinResettled" or "LW_SettlementRazed" or "LW_SettlementCaptured" or "LW_TownLiberated"
                    && Territory.LayerOf(e.tile) == Find.WorldGrid.Surface && !GoneInTheSamePicture(i, WorldHistory.ReplayPictureOf(i)))
                    return $"event {i} is {e.defName} at {e.placeName} (tile {e.tile})";
            }
            return null;
        }

        /// <summary>Every recorded founding has its town in its own event's picture (a day's picture is taken before its events). A history
        /// long enough to found towns is required to have one, or this shows nothing.</summary>
        internal static bool FoundingsShown(out string why, bool required = false)
        {
            why = null;
            int foundings = 0;
            for (int i = 0; i < WorldHistory.ReplayEvents.Count; i++)
            {
                ChronicleEntry e = WorldHistory.ReplayEvents[i];
                if (e.defName != "LW_SettlementFounded" || Territory.LayerOf(e.tile) != Find.WorldGrid.Surface) continue;
                int picture = WorldHistory.ReplayPictureOf(i);
                if (picture < 0) { why = $"event {i} carries no picture"; return false; }
                if (GoneInTheSamePicture(i, picture)) continue;
                foundings++;
                if (WorldHistory.ReplayPicture(picture).Any(s => s.objectId == e.worldObjectId)) continue;
                why = $"event {i} founds {e.placeName} (tile {e.tile}) and its picture does not have the town";
                return false;
            }
            if (required && foundings == 0) { why = $"none of its {WorldHistory.ReplayEvents.Count} events founds a town, so it shows nothing about them"; return false; }
            LWLog.Message($"[LivingWorld:prelanding] replay: {foundings} foundings are in their own pictures");
            return true;
        }

        /// <summary>A later event of the same picture on this event's tile: what it did may have been undone before the picture was taken.</summary>
        private static bool GoneInTheSamePicture(int index, int picture)
        {
            for (int i = index + 1; i < WorldHistory.ReplayEvents.Count && WorldHistory.ReplayPictureOf(i) == picture; i++)
                if (WorldHistory.ReplayEvents[i].tile == WorldHistory.ReplayEvents[index].tile) return true;
            return false;
        }

        internal static bool SamePicture(TerritorySource[] a, TerritorySource[] b, out string why)
        {
            why = "";
            if (a == null || b == null) { why = $"null side ({(a == null ? "a" : "b")})"; return a == null && b == null; }
            if (a.Length != b.Length) { why = $"length {a.Length} vs {b.Length}"; return false; }
            int diffs = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (!SameSource(a[i], b[i]))
                {
                    if (diffs == 0) why = $"first diff at {i}: {Describe(a[i])} vs {Describe(b[i])}";
                    diffs++;
                }
            }
            if (diffs > 0) why += $", {diffs} diffs of {a.Length}";
            return diffs == 0;
        }

        private static bool SameSource(TerritorySource x, TerritorySource y) =>
            ReferenceEquals(x.obj, y.obj) && ReferenceEquals(x.faction, y.faction) && x.objectId == y.objectId && x.tile == y.tile
            && x.factionId == y.factionId && x.color == y.color && x.reach == y.reach && x.priority == y.priority && x.player == y.player;

        private static string Describe(TerritorySource s) =>
            $"(obj {s.objectId}, tile {s.tile}, faction {s.factionId}, color {s.color}, reach {s.reach}, priority {s.priority}, player {s.player})";

        /// <summary>The landing: a valid tile (kept when the tour already selected one; the plan lands on one with another start tick
        /// than the page's own pick, or the dates would prove nothing), then the real page continuation - or the documented headless-only direct fallback.</summary>
        private static void Land()
        {
            PlanetTile tile = Find.WorldInterface.SelectedTile;
            var reasons = new StringBuilder();
            if (AutoLand || !tile.Valid || !TileFinder.IsValidTileForNewSettlement(tile, reasons))
            {
                if (!TryFindTile(AutoLand ? provisionalStart : null, out tile)) { Fail("no landable tile left after the history"); return; }
            }
            Find.WorldInterface.SelectedTile = tile;
            Find.GameInitData.mapSize = 100; // the harness's map size, as AutoTest.StartGame sets it
            if (!Windowed)
            {
                // Headless-only limitation: the headless host ends the engine application inside the landing pages'
                // own DoNext/Close, so the landing mirrors AutoTest.StartGame instead.
                directLanding = true;
                Rand.PushState(20261028);
                try { Find.Scenario.PostIdeoChosen(); }
                finally { Rand.PopState(); }
                Find.GameInitData.startingTile = tile;
                PageUtility.InitGameStart();
                Chain = Stage.Landing;
                Clock.Restart();
                LWLog.Message("[LivingWorld:prelanding] chain: landing directly (headless host; mirrors StartGame, not the page continuation) with tile " + tile);
                return;
            }
            // The ideo page must not join the window stack (joining it ends the engine application inside its
            // PostOpen); the handoff runs off-stack, the pawn page is really Added by its DoNext.
            if (SitePage.next is Page_ChooseIdeoPreset ideo)
            {
                offStackIdeo = ideo;
                SitePage.next = null;
            }
            Chain = Stage.Landing;
            Clock.Restart();
            LWLog.Message("[LivingWorld:prelanding] chain: landing through the page continuation with tile " + tile);
            DriveLandingPages();
            LWLog.Message("[LivingWorld:prelanding] landing: the first page drive returned");
        }

        /// <summary>Runs the rewired ideo page's PostOpen (it generates and assigns the player ideo) and then its
        /// Next, without adding it to the window stack.</summary>
        private static void RunOffStackIdeo()
        {
            if (offStackIdeo == null) return;
            Page ideo = offStackIdeo;
            offStackIdeo = null;
            LWLog.Message("[LivingWorld:prelanding] landing: running the ideo page's Next off-stack");
            AccessTools.Method(typeof(Page_ChooseIdeoPreset), "PostOpen").Invoke(ideo, null);
            AccessTools.Method(typeof(Page), "DoNext").Invoke(ideo, null);
            LWLog.Message("[LivingWorld:prelanding] landing: the off-stack ideo Next ran");
        }

        /// <summary>Continues whichever page is open, through the very methods its buttons call.</summary>
        private static void DriveLandingPages()
        {
            Dialog_MessageBox box = WindowOfType<Dialog_MessageBox>();
            if (box is Dialog_HistoryFailed) { Fail("the site page says that the history failed"); return; }
            if (box != null)
            {
                // The proximity confirm the site page's Next can raise: what its Confirm button runs.
                System.Action accept = box.buttonAAction;
                Find.WindowStack.TryRemove(box, doCloseSound: false);
                LWLog.Message("[LivingWorld:prelanding] landing: confirming the settle dialog");
                accept?.Invoke();
                return;
            }
            Page page = WindowOfType<Page>();
            if (page == null) return; // no page open: the off-stack ideo or InitGameStart's map generation is running
            if (!Traverse.Create(page).Method("CanDoNext").GetValue<bool>()) { Fail($"the {page.GetType().Name} page refuses Next"); return; }
            LWLog.Message($"[LivingWorld:prelanding] landing: continuing the {page.GetType().Name} page");
            AccessTools.Method(typeof(Page), "DoNext").Invoke(page, null);
        }

        private static void Fail(string why)
        {
            Failure = why;
            Chain = Stage.Failed;
            WorldHistory.TestPause = false;
            LWLog.Message("[LivingWorld:prelanding] chain FAILED: " + why);
        }
    }
}