using HarmonyLib;
using LudeonTK;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Plan "uitour": steps through the mod's UI on a real-time timer, logging "[LivingWorld:ui] step N name" so tools/uitour.sh
    /// can screenshot each step; quits at the end.</summary>
    public static partial class UiTour
    {
        // Windowed runs on a loaded host can spend over a minute on the first frame (shader compilation under
        // lavapipe); LIVINGWORLD_TOUR_REPAINT_TIMEOUT raises the repaint grace without touching the default.
        private static readonly float RepaintTimeout = float.TryParse(
            System.Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_REPAINT_TIMEOUT"),
            out float repTimeout) && repTimeout > 60f ? repTimeout : 60f;
        // A step whose own settle budget outlasts RepaintTimeout declares it (DeclareTourStepGrace) and names the
        // waiting phase; the outer timeout then reports the pending reason instead of masking the step's diagnosis.
        private static float tourRepaintGrace;
        private static string tourPendingReason;
        private static int step = -1;
        private static float nextAt;
        private static readonly List<(string name, System.Action action)> steps = new List<(string, System.Action)>();
        private static int firstTraceStep, endTraceStep;
        private static bool waitingForRepaint, finished;
        // Repaint-gate telemetry: an OnGUI Repaint is dispatched only inside FrameRenderer.CaptureFrame, which
        // EngineApplication.RunLoop skips while the window presents no framebuffer (ProbeWindowPresentation).
        private static long stepRepaints;
        private static float stepArmedAt = -1f;
        private static int frameAtArm = -1;
        private static int lastOnGuiFrame = -1;
        private static readonly float RepaintStallCeiling = float.TryParse(
            System.Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_REPAINT_STALL_CEILING"),
            out float stallCeiling) && stallCeiling > 0f ? stallCeiling : 600f;
        // Measurement runs on deep-history worlds: the sim tail (courier and follow-up steps) is pathologically slow there,
        // so LIVINGWORLD_TOUR_STOP_AFTER ends the tour after this step index; FinishTour still runs, dumping the perf
        // counters and reporting like any completed tour.
        private static readonly int StopAfterStep = int.TryParse(
            System.Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_STOP_AFTER"), out int stopAfter) ? stopAfter : -1;
        private static bool windowProbeReported;
        private static object expectedTracePanel;
        private static System.Func<IReadOnlyList<string>, bool> expectedTraceRows;
        private static System.Action traceCleanup;
        private static string keepTraceThrough;
        // A step that exercises a jump arms the requirement before it lands and marks itself verified once it has;
        // ReleaseTraceFixture refuses to pass a trace step whose jump was never verified.
        private static bool traceVerifiedRequired, traceVerified;

        internal static void ArmTraceVerification() { traceVerifiedRequired = true; traceVerified = false; }

        internal static void MarkTraceVerified() => traceVerified = true;
        private const int TownMaxLinks = 8;
        private const int BareLinks = 5;
        private const float TradeShotTiles = 12f;
        private static Caravan roadCaravan;
        /// <summary>The road contract step's rig: what the step made the world (a blocked pair, an open offer) until the next step takes it
        /// back.</summary>
        private static RoadChecks.ContractRig tourContract;
        private static readonly List<(int a, int b, RoadDef was)> roadLinks = new List<(int, int, RoadDef)>();
        // The hold steps: the assault map and town the dialog is for, what the tour put on the world (speed, the town's old masters'
        // relation with the colony, a made-up war) and takes back.
        private static TributaryChecks.Assault holdAssault;
        private static Settlement holdTown;
        private static TimeSpeed holdSpeed;
        private static (int factionId, FactionRelationKind kind, int goodwill)? holdRelation;
        private static War holdWar;
        // The arms step: the town and the supply it held before the tour made one up (put back by CleanUpArms).
        private static (CompSettlementLife town, float supplied, int factionId)? armsShot;
        /// <summary>Runs on the frame after the step that set it (the inspect pane takes a selection a frame later, and only then keeps the
        /// tab it is told to open).</summary>
        private static System.Action nextFrame;
        // The friends-inside step: the made-up freed captive (figure and pawn) and the letter it sent, which the next step takes back.
        private static Figure friendsFigure;
        private static Pawn friendsPawn;
        private static Letter friendsLetter;
        // The siege step: the caravan beside the camp, and what the step made the world (a band of its own sent from FROM, the besieged
        // town's food before the camp), put back by CleanUpSiege.
        private const float SiegeStrength = 200f;
        private static Caravan siegeCaravan;
        private static WorldParty siegeBand;
        private static CompSettlementLife siegeFrom;
        private static (CompSettlementLife town, float food)? siegeFood;
        private static Settlement siegeTown;
        // The aid and request-trader steps' rigs (what they made of the world is put back by CleanUpAid).
        private static BridgeChecks.AidRig aidRig, traderRig;
        // The purchase, commission and open-matters steps' visiting merchants with the market and relations they changed; the hostage
        // step's captive; the matters step's made-up records.
        private static TourVisit purchase, commission, mattersOrder;
        private static Pawn hostagePawn;
        private static Figure hostageFigure;
        private static ChoiceLetter_Ransom hostageLetter;
        // The conflict-letter step's made-up conflict: its letter, and the acknowledgment it stashes and restores.
        private static Letter conflictLetter;
        private static string conflictLetterWas;
        private static (FactionState fs, float treasury)? hostageTreasury;
        // The arrival-hold step's prompt and what puts its party, lord and relations back.
        private static ChoiceLetter_ArrivalHold arrivalLetter;
        private static System.Action arrivalCleanUp;
        private static AidRequest mattersAid;
        private static WarRequest mattersWar;
        private static int mattersSeeded;
        private static TimeSpeed? mattersSpeed;
        // The trade request step's quest, the letters before it, and the undo of what it made of the market and the other towns' requests.
        private static Quest requestQuest;
        private static HashSet<Letter> requestLetters;
        private static readonly List<System.Action> requestUndo = new List<System.Action>();

        static partial void RegisterTradeMemoryTour();
        static partial void RegisterPlaceHistoryTour();
        static partial void RegisterSuccessionTour();
        static partial void RegisterRoadLinksTour();
        static partial void RegisterRoadUpkeepTour();
        static partial void RegisterTownTabTour();
        static partial void RegisterCaravanPackingAdviceTour();
        static partial void AddMovementSteps(List<(string, System.Action)> steps);
        static partial void AddSharedTileSteps(List<(string, System.Action)> steps);
        static partial void AddMapMarksSteps(List<(string, System.Action)> steps);
        static partial void AddRelationMarksSteps(List<(string, System.Action)> steps);
        static partial void AddRisingSteps(List<(string, System.Action)> steps);
        static partial void AddPeaceConversationSteps(List<(string, System.Action)> steps);
        static partial void AddFactionNewsTour();
        static partial void AddSettingsTourSteps();
        static partial void AddHistoryLimitsTourSteps();
        static partial void AddLandingHistoryTourSteps();
        static partial void AddRuinTourSteps();
        static partial void AddCourierSteps(List<(string, System.Action)> steps);
        static partial void AddFollowupsTour();
        static partial void AddGlossaryTourSteps();
        static partial void AddUxSmallFixesTour();
        static partial void AddFirstRunSteps(List<(string, System.Action)> steps);
        static partial void CleanUpCourier();

        private static void AddTraceStep(string name, System.Action setup) => steps.Add((name, setup));

        /// <summary>The clean-up runs when the next step begins, or, with <paramref name="throughStep"/>, when the step after that one begins.</summary>
        private static void HoldTraceFixture(System.Action cleanup, string throughStep = null)
        {
            if (traceCleanup != null) throw new System.InvalidOperationException($"A trace tour fixture is already active (held through {keepTraceThrough ?? "its own step"})");
            traceCleanup = cleanup ?? throw new System.ArgumentNullException(nameof(cleanup));
            keepTraceThrough = throughStep;
        }

        private static void ReleaseTraceFixture(string next = null)
        {
            if (traceVerifiedRequired && !traceVerified)
            {
                traceVerifiedRequired = false;
                int completed = next == null ? step : step - 1;
                throw new System.InvalidOperationException(
                    $"tour step {(completed >= 0 && completed < steps.Count ? steps[completed].name : "?")} left its jump unverified");
            }
            // The step that begins is the last one of the fixture, or comes before it.
            if (next != null && keepTraceThrough != null && steps.FindIndex(s => s.name == keepTraceThrough) >= step) return;
            System.Action cleanup = traceCleanup;
            traceCleanup = null;
            keepTraceThrough = null;
            cleanup?.Invoke();
        }

        /// <summary>The steps that go on with the windows of the step before them: the landing's own pages and panels, and the settings window the
        /// traffic steps scroll (closing it would save the level they show). Any other step that needs an earlier window holds a fixture for it.</summary>
        private static bool GoesOnWithWindows(string name) =>
            (name.StartsWith("prelanding-", System.StringComparison.Ordinal) && name != "prelanding-chain")
            || name.StartsWith("traffic-", System.StringComparison.Ordinal);

        // The game opens and closes these itself, with the selection or on every repaint.
        private static bool GameOwnsWindow(Window window) => window is ImmediateWindow or WorldInspectPane or MainTabWindow_Inspect;

        /// <summary>A step begins without the windows, the open inspect tab and the tooltips of the steps before it, however they ended: a window a
        /// real click opened belongs to no fixture and would cover every later picture.</summary>
        private static void CloseEarlierWindows(string next)
        {
            if (traceCleanup != null || GoesOnWithWindows(next)) return;
            WindowStack stack = Find.WindowStack;
            // Twice: a dialog can open another one as it closes.
            for (int pass = 0; pass < 2; pass++)
                foreach (Window window in stack.Windows.Where(w => !GameOwnsWindow(w)).ToList())
                    stack.TryRemove(window, doCloseSound: false);
            var left = stack.Windows.Where(w => !GameOwnsWindow(w)).Select(w => w.GetType().Name).ToList();
            if (left.Count > 0) Log.Error($"[LivingWorld] ui tour: step {step} {next} begins with windows that would not close: {string.Join(", ", left)}");
            if (Find.World?.UI?.inspectPane is { } pane) pane.OpenTabType = null; // it would come back with the next selected place
            // A tip draws once more after its window is gone, and its text may read what the clean-up has just taken away.
            ((Dictionary<int, ActiveTip>)TooltipActiveTips.GetValue(null)).Clear();
        }

        /// <summary>The step declares the repaint grace its settle needs beyond RepaintTimeout (the largest declaration wins) and the
        /// reason it is waiting for.</summary>
        private static void DeclareTourStepGrace(float graceSeconds, string pendingReason)
        {
            tourRepaintGrace = Mathf.Max(tourRepaintGrace, graceSeconds);
            tourPendingReason = pendingReason;
        }

        private static void ExpectTraceRepaint(object panel, System.Func<IReadOnlyList<string>, bool> matchesRows)
        {
            expectedTracePanel = panel ?? throw new System.ArgumentNullException(nameof(panel));
            expectedTraceRows = matchesRows ?? throw new System.ArgumentNullException(nameof(matchesRows));
        }

        private static bool IsTraceStep => step >= firstTraceStep && step < endTraceStep;

        internal static bool IsMarketAdviceStep => IsTraceStep && steps[step].name == "town-market-advice";

        internal static bool ExpectsTraceRepaint(object panel) => waitingForRepaint && IsTraceStep
            && nextFrame == null && expectedTracePanel != null && ReferenceEquals(panel, expectedTracePanel)
            && Event.current?.type == EventType.Repaint;

        internal static void TraceRepaint(object panel, IReadOnlyList<string> visibleRows)
        {
            if (ExpectsTraceRepaint(panel) && expectedTraceRows(visibleRows)) MarkReady();
        }

        private static void LegacyRepaint()
        {
            if (Event.current?.type != EventType.Repaint) return;
            stepRepaints++;
            lastOnGuiFrame = Time.frameCount;
            bool drawn = true;
            if (tourPage != null && waitingForRepaint)
            {
                // The windows of a frame draw behind this postfix, so the rows here are those of the repaint before.
                // A page that keeps the pointer has no parking frame between: it waits for one repaint at rest.
                bool parks = ShouldParkMouse(steps[step].name);
                drawn = parks || tourPage.AtRest;
                if (nextFrame == null && (parks ? parkedStep == step : drawn))
                    tourPage.CheckPaint();
                tourPage.AtRest = nextFrame == null;
                tourPage.ClearPaint();
            }
            // Parked trace steps also finish from this postfix after their pointer frame has drawn.
            if (waitingForRepaint && nextFrame == null && drawn && (!IsTraceStep || parkedStep == step))
                MarkReady();
        }

        /// <summary>(hold, diagnosis): hold is true only when the host positively reports a minimized framebuffer.</summary>
        private static (bool hold, string diagnosis) ProbeWindowPresentation()
        {
            try
            {
                var app = AccessTools.TypeByName("Waylith.EngineApplication")?.GetProperty("Instance")?.GetValue(null);
                var context = app?.GetType().GetProperty("RenderContext")?.GetValue(app);
                if (context == null) return (false, ""); // headless or off-host: no presentation state to diagnose
                bool minimized = (bool)context.GetType().GetMethod("IsFramebufferMinimized", System.Type.EmptyTypes)?.Invoke(context, null);
                return minimized
                    ? (true, "host presents no framebuffer (RenderContext.IsFramebufferMinimized; RunLoop skips CaptureFrame)")
                    : (false, "");
            }
            catch (System.Exception e)
            {
                if (!windowProbeReported)
                {
                    windowProbeReported = true;
                    Log.Warning($"[LivingWorld:ui] repaint gate window probe failed: {e}");
                }
                return (false, ""); // probe error: fail at RepaintTimeout
            }
        }

        /// <summary>True only when the host reports a minimized framebuffer and nothing has painted since the step armed.</summary>
        internal static bool HoldsRepaintGate(bool notPresenting, long repaints) => notPresenting && repaints == 0;

        private static bool repaintGateTested;

        // The hold decision is pure so its cases run without a window; a regression fails the tour at once.
        private static void RepaintGateTest()
        {
            MovementChecks.Require(HoldsRepaintGate(true, 0), "a starved minimized step must hold");
            MovementChecks.Require(!HoldsRepaintGate(true, 1), "a minimized step with flowing repaints and an unmet predicate must fail, not hold");
            MovementChecks.Require(!HoldsRepaintGate(false, 0), "a presenting step must never hold");
        }

        /// <summary>A fixture held through its third step lives in all three and is cleaned up once, when the fourth begins. Runs before the tour is built.</summary>
        private static void FixtureHoldTest()
        {
            int cleaned = 0;
            try
            {
                foreach (string name in new[] { "first", "second", "last", "after" }) steps.Add((name, () => { }));
                HoldTraceFixture(() => cleaned++, "last");
                for (step = 1; step < steps.Count; step++)
                {
                    ReleaseTraceFixture(steps[step].name);
                    MovementChecks.Require(cleaned == (step == 3 ? 1 : 0), $"a fixture held through step 2 was cleaned up {cleaned} times when step {step} began");
                }
            }
            finally
            {
                steps.Clear();
                step = -1;
                (traceCleanup, keepTraceThrough) = (null, null);
            }
        }

        private sealed class PointerParkWindow : Window
        {
            private readonly Rect testRect;

            public PointerParkWindow(Rect rect, string title)
            {
                testRect = rect;
                optionalTitle = title;
                doCloseX = true;
                layer = WindowLayer.GameUI;
                focusWhenOpened = false;
                soundAppear = null;
                soundClose = null;
            }

            public override void DoWindowContents(Rect inRect) { }
            protected override void SetInitialSizeAndPosition() => windowRect = testRect;
        }

        /// <summary>A window an earlier step left is closed as the next one begins, unless a held fixture or the step's own name keeps it.</summary>
        private static void WindowCloseTest()
        {
            if (Find.UIRoot == null) throw new System.InvalidOperationException("window closing test has no UI root");
            WindowStack savedStack = Find.UIRoot.windows;
            try
            {
                Find.UIRoot.windows = new WindowStack();
                var window = new PointerParkWindow(new Rect(0f, 0f, 100f, 100f), "Title");
                Find.WindowStack.Add(window);
                CloseEarlierWindows("prelanding-land");
                MovementChecks.Require(window.IsOpen, "a step that goes on with the window before it lost it");
                HoldTraceFixture(() => { });
                CloseEarlierWindows("after");
                MovementChecks.Require(window.IsOpen, "a held fixture lost its window");
                traceCleanup = null;
                CloseEarlierWindows("after");
                MovementChecks.Require(!window.IsOpen, "a window of an earlier step stayed open");
            }
            finally
            {
                traceCleanup = null;
                Find.UIRoot.windows = savedStack;
            }
        }

        /// <summary>Exercise pointer parking with no window, a half-screen window, and a window over every candidate.</summary>
        private static void PointerParkTest()
        {
            WindowStack savedStack = Find.UIRoot?.windows;
            World world = Find.World;
            WorldObjectsHolder savedObjects = world?.worldObjects;
            try
            {
                if (Find.UIRoot == null) throw new System.InvalidOperationException("pointer parking test has no UI root");
                Find.UIRoot.windows = new WindowStack();
                if (world != null) world.worldObjects = null;

                Vector2 noWindow = FreeMapPoint();
                Vector2 first = new Vector2(UI.screenWidth * 0.5f, UI.screenHeight * 0.3f);
                MovementChecks.Require(noWindow == first, "window parking changed the no-window candidate");

                Find.UIRoot.windows = new WindowStack();
                var half = new PointerParkWindow(new Rect(UI.screenWidth * 0.25f, 0f, UI.screenWidth * 0.5f, UI.screenHeight), null);
                Find.WindowStack.Add(half);
                Vector2 halfPoint = FreeMapPoint();
                MovementChecks.Require(halfPoint.x < half.windowRect.xMin, "window over half did not leave the left candidate free");

                Find.UIRoot.windows = new WindowStack();
                var full = new PointerParkWindow(new Rect(0f, 0f, UI.screenWidth, UI.screenHeight), "Title");
                Find.WindowStack.Add(full);
                Vector2 parked = FreeMapPoint();
                float titleLeft = full.windowRect.xMin + Window.StandardMargin;
                float titleRight = titleLeft + Text.CalcSize("Title").x;
                float closeLeft = full.windowRect.xMax - 22f;
                MovementChecks.Require(parked.x >= titleRight + 3f && parked.x < closeLeft,
                    "window over everything did not park right of the title");
                MovementChecks.Require(parked.y >= full.windowRect.yMin + Window.StandardMargin
                    && parked.y < full.windowRect.yMin + Window.StandardMargin + 25f,
                    "window over everything did not park on the title line");
                MovementChecks.Require(full.windowRect.Contains(parked), "window over everything parked outside the window");
                MovementChecks.Require(parked.x >= 0f && parked.x < UI.screenWidth && parked.y >= 0f && parked.y < UI.screenHeight,
                    "window parking left the screen");
            }
            finally
            {
                if (Find.UIRoot != null) Find.UIRoot.windows = savedStack;
                if (world != null) world.worldObjects = savedObjects;
            }
        }

        private static void MarkReady()
        {
            if (ParkIfOptedIn()) return;
            waitingForRepaint = false;
            nextAt = Time.realtimeSinceStartup + StepSeconds;
            Log.Message($"[LivingWorld:ui] ready {step} {steps[step].name}");
            if (ShotDir != null)
            {
                // Self-shot mode: the hold above is now the settle+shot budget (UiTour.Pacing).
                readyAt = Time.realtimeSinceStartup;
                viewMovedAt = readyAt;
                viewMoves = 0;
                haveView = false;
                pace = Pace.Settling;
            }
        }

        public static void Update()
        {
            if (finished) return;
            try
            {
                if (!repaintGateTested) { repaintGateTested = true; RepaintGateTest(); FixtureHoldTest(); WindowCloseTest(); PointerParkTest(); }
                if (digestTourGame != null && !InDigestTourGame)
                    throw new System.InvalidOperationException("The tour left the game holding the plunder fixture");
                if (steps.Count == 0)
                {
                    Build();
                    AddLastHomeTourSteps(); // after the steps patched onto Build too: they give up the colony's last home for real
                    if (GenCommandLine.TryGetCommandLineArg("livingworld-tour-focus", out string focus))
                    {
                        if (focus == "movement-sequence") SelectMovementSequence();
                        else if (focus == "orders") SelectOrderSteps();
                        else if (focus == "history-limits")
                        {
                            steps.RemoveAll(s => !s.name.StartsWith("history-limits-", System.StringComparison.Ordinal));
                            if (steps.Count != 4) throw new System.InvalidOperationException("Incomplete history tour");
                            (firstTraceStep, endTraceStep) = (0, steps.Count);
                        }
                        else
                        {
                            var index = steps.FindIndex(s => s.name == focus);
                            if (index < 0) throw new System.InvalidOperationException($"Unknown tour step {focus}");
                            steps.RemoveAll(s => s.name != focus);
                            (firstTraceStep, endTraceStep) = (0, IsTraceIndex(index) ? 1 : 0);
                        }
                    }
                    else if (GenCommandLine.TryGetCommandLineArg("livingworld-tour-from", out string from))
                    {
                        // Resume at a step: keep that step and everything after it; the trace window shifts down like the focus parse does.
                        // a step name or its zero-based index
                        var index = int.TryParse(from, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int at) && at < steps.Count ? at : steps.FindIndex(s => s.name == from);
                        if (index < 0) throw new System.InvalidOperationException($"Unknown tour step {from}");
                        steps.RemoveRange(0, index);
                        int keptFirst = System.Math.Max(0, firstTraceStep - index);
                        (firstTraceStep, endTraceStep) = (keptFirst, System.Math.Max(keptFirst, endTraceStep - index));
                        // The trimmed prelanding tour ends with the story pages of the landed world: declare only the steps it runs.
                        if (steps.Count > 0 && (steps[0].name == "prelanding-chain" || steps[0].name.StartsWith(TownStoryStep, System.StringComparison.Ordinal)))
                        {
                            int last = steps.FindLastIndex(s => s.name.StartsWith(TownStoryStep, System.StringComparison.Ordinal));
                            if (last < 0) throw new System.InvalidOperationException("The prelanding tour lost its story pages");
                            steps.RemoveRange(last + 1, steps.Count - last - 1);
                            endTraceStep = System.Math.Min(endTraceStep, steps.Count);
                        }
                    }
                    if (steps.Any(s => s.action == null || !System.Text.RegularExpressions.Regex.IsMatch(s.name ?? "", @"\A[a-z0-9-]+\z"))
                        || steps.Select(s => s.name).Distinct().Count() != steps.Count)
                        throw new System.InvalidOperationException("Invalid or duplicate tour step registration");
                    Log.Message("[LivingWorld:ui] manifest " + string.Join(" ", steps.Select((s, i) => $"{i}:{s.name}")));
                    DeclareSettles();
                    Log.Message(PacingLine());
                    Log.Message($"[LivingWorld:ui] repaint gate: framebuffer probe {(AccessTools.TypeByName("Waylith.EngineApplication") == null ? "unavailable (not the Waylith host)" : "available")}, stall ceiling {RepaintStallCeiling:0.#} s");
                    if (ShotDir != null) System.IO.Directory.CreateDirectory(ShotDirFull);
                    if (GenCommandLine.TryGetCommandLineArg("livingworld-tour-register", out _))
                    {
                        FinishTour();
                        return;
                    }
                    SuppressTourOverlays();
                    if (System.Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_CAPTURE") == "1")
                    {
                        // Turn off Development mode before opening the first fixture, without an Options window taking input.
                        Prefs.DevMode = false;
                        Prefs.AdaptiveTrainingEnabled = false; // The Learning helper can cover the page being captured.
                        Log.Message("[LivingWorld:ui] capture profile: Development mode off");
                    }
                }
                if (nextFrame != null)
                {
                    System.Action pending = nextFrame;
                    nextFrame = null;
                    pending();
                }
                if (ShotDir != null) PaceUpdate();
                if (Time.realtimeSinceStartup < nextAt) return;
                if (waitingForRepaint)
                {
                    (bool notPresenting, string windowDiag) = ProbeWindowPresentation();
                    // Hold only while the host reports a minimized framebuffer and nothing has painted since arming;
                    // flowing repaints with an unmet predicate are a real failure and time out instead.
                    if (HoldsRepaintGate(notPresenting, stepRepaints) && Time.realtimeSinceStartup - stepArmedAt < RepaintStallCeiling)
                    {
                        Log.Message($"[LivingWorld:ui] {steps[step].name}: holding - {windowDiag}; held {Time.realtimeSinceStartup - stepArmedAt:0.#} s of {RepaintStallCeiling:0.#} s, frame {frameAtArm}->{Time.frameCount}");
                        nextAt = Time.realtimeSinceStartup + RepaintTimeout;
                        return;
                    }
                    throw new System.TimeoutException($"No expected repaint for {steps[step].name}" +
                        (string.IsNullOrEmpty(tourPendingReason) ? "" : $" - pending: {tourPendingReason}") +
                        (string.IsNullOrEmpty(windowDiag) ? "" : $" - {windowDiag}") +
                        $" - frame {frameAtArm}->{Time.frameCount}, repaints={stepRepaints}, lastRepaintFrame={lastOnGuiFrame}");
                }

                if (step + 1 == steps.Count || (StopAfterStep >= 0 && step >= StopAfterStep))
                {
                    FinishTour();
                    return;
                }
                // Drain the counters after every step: a tour that dies mid-run (Xvfb, watchdog) still
                // leaves its per-step totals in the CSV instead of nothing.
                PerfLog.DumpFinal();
                step++;
                ReleaseTraceFixture(steps[step].name);
                CloseEarlierWindows(steps[step].name);
                expectedTracePanel = null;
                expectedTraceRows = null;
                tourRepaintGrace = 0f;
                tourPendingReason = null;
                traceVerifiedRequired = traceVerified = false;
                // Before the action: when it throws, the last step in the log is the one that failed.
                Log.Message($"[LivingWorld:ui] step {step} {steps[step].name}");
                steps[step].action();
                CloseDiagnosticWindows();
                waitingForRepaint = true;
                nextAt = Time.realtimeSinceStartup + Mathf.Max(RepaintTimeout, tourRepaintGrace);
                stepRepaints = 0;
                stepArmedAt = Time.realtimeSinceStartup;
                frameAtArm = Time.frameCount;
                lastOnGuiFrame = -1;
            }
            catch (System.Exception e)
            {
                if (tourPage != null)
                {
                    tourPage.Fail(e.Message);
                    nextFrame = null;
                    pace = Pace.Idle;
                    waitingForRepaint = false;
                    nextAt = 0f;
                    ReleaseTraceFixture();
                    return;
                }
                Log.Error($"[LivingWorld] ui tour failed: {e}");
                FinishTour(failed: true);
            }
        }

        private static bool IsTraceIndex(int index) => index >= firstTraceStep && index < endTraceStep;

        private static void FinishTour(bool failed = false)
        {
            finished = true;
            nextFrame = null;
            expectedTracePanel = null;
            expectedTraceRows = null;
            try { ReleaseTraceFixture(); }
            catch (System.Exception e)
            {
                failed = true;
                Log.Error($"[LivingWorld] ui tour fixture cleanup failed: {e}");
            }
            if (step >= 0)
            {
                CleanUpCourier();
                CleanUpConflict();
                CleanUpRoads();
                CleanUpRoadContract();
                CleanUpTownShots();
                CleanUpFriends();
                CleanUpHold();
                CleanUpArms();
                CleanUpSiege();
                CleanUpOrderSteps();
                CleanUpBounty();
                CleanUpWarDead();
                CleanUpInvite();
                CleanUpRepelledFixture();
            }
            PerfLog.DumpFinal();
            if (!failed) Log.Message("[LivingWorld:ui] done");
            Log.Message($"[LivingWorld:test] {(!failed && AutoTest.ErrorCount == 0 ? "PASS" : "FAIL")} plan=uitour errors={AutoTest.ErrorCount} {string.Join(" | ", AutoTest.FirstErrors)}");
            Root.Shutdown();
        }

        private static ref bool LogCanAutoOpen => ref AccessTools.StaticFieldRefAccess<bool>(typeof(EditWindow_Log), "canAutoOpen");

        private static bool SkipMessageDrawing()
        {
            if (tourPage?.Notices is { } notices)
            {
                int y = (int)Messages.MessagesTopLeftStandard.y;
                for (int i = notices.Count - 1; i >= 0; i--)
                {
                    notices[i].ResetTimer();
                    notices[i].Draw((int)Messages.MessagesTopLeftStandard.x, y);
                    y += 26;
                }
            }
            return false;
        }

        /// <summary>The resting tooltips a shot may carry: the tour's own awaited tip, or the courier step's own region.</summary>
        private static bool TourOwnsTooltip(TipSignal tip)
        {
            if (orderTip != null && tip.text == orderTip) return true;
            if (tooltipTip != null || tooltipContains != null || tooltipHeld != null)
            {
                string text = tip.text.NullOrEmpty() ? tip.textGetter?.Invoke() : tip.text; // a badge on the world map works its text out late
                if (text != null && (text == tooltipTip || tooltipContains != null && text.Contains(tooltipContains)
                    || tooltipHeld != null && text.Contains(tooltipHeld))) return true;
            }
            return courierTooltip != null && step >= 0 && step < steps.Count
                && steps[step].name.StartsWith("courier-", System.StringComparison.Ordinal) && tip.text == courierTooltip;
        }

        // A false result skips registration for the real mouse outside window drawing; requested tour tips still run.
        private static bool SkipRestingMouseTooltip(TipSignal tip)
        {
            if (Event.current.type != EventType.Repaint || Find.WindowStack.currentlyDrawnWindow != null) return true;
            return TourOwnsTooltip(tip);
        }

        private static readonly System.Reflection.FieldInfo TooltipActiveTips =
            AccessTools.Field(typeof(TooltipHandler), "activeTips");

        /// <summary>A shot of a step that asks for no tooltip must carry none: a resting tip of the real mouse (the Architect
        /// button's, say) is logged naming the tip text and the step, so the picture gets checked.</summary>
        private static void ReportStrayTooltips(string name)
        {
            if (parkedStep == step && haveParkPoint)
            {
                Vector3 mouse = Input.mousePosition;
                if (Mathf.Abs(mouse.x - parkPoint.x) > 1f || Mathf.Abs(mouse.y - parkPoint.y) > 1f)
                {
                    Log.Warning($"[LivingWorld:ui] stray-tooltip check for step {step} {name} skipped: "
                        + $"user mouse moved from parked {parkPoint} to {mouse}");
                    return;
                }
            }
            Dictionary<int, ActiveTip> activeTips;
            try
            {
                activeTips = (Dictionary<int, ActiveTip>)TooltipActiveTips.GetValue(null);
            }
            catch (System.Exception e)
            {
                Log.Warning($"[LivingWorld:ui] stray-tooltip check for step {step} {name} could not read the tooltip table: {e.Message}");
                return;
            }
            if (activeTips == null) return;
            var firstLines = new List<string>();
            foreach (ActiveTip tip in activeTips.Values)
            {
                string text;
                try
                {
                    text = tip.signal.textGetter != null ? tip.signal.textGetter() : tip.signal.text;
                }
                catch (System.Exception e)
                {
                    text = "(unreadable: " + e.Message + ")";
                }
                if (text.NullOrEmpty() || TourOwnsTooltip(new TipSignal(text))) continue;
                string line = text.Split('\n')[0];
                firstLines.Add(line.Length > 80 ? line.Substring(0, 80) + "..." : line);
            }
            if (firstLines.Count == 0) return;
            Log.Error($"[LivingWorld] ui tour: step {step} {name} carries a resting tooltip while it asks for none: '{string.Join(" | ", firstLines.Distinct())}'");
        }

        private static void SuppressTourOverlays()
        {
            // Messages can arrive after the step marker, while uitour.sh waits for the window to draw.
            var harmony = new Harmony("urekd.livingworld.test.uitour");
            var drawMessages = AccessTools.Method(typeof(Messages), nameof(Messages.MessagesDoGUI));
            var drawUi = AccessTools.Method(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI));
            var tipRegion = AccessTools.Method(typeof(TooltipHandler), nameof(TooltipHandler.TipRegion), new[] { typeof(Rect), typeof(TipSignal) });
            bool wasAutoOpen = LogCanAutoOpen;
            // Both normal completion and an autotest abort call Root.Shutdown().
            Application.quitting += RestoreOverlays;
            LogCanAutoOpen = false;
            harmony.Patch(drawMessages, prefix: new HarmonyMethod(typeof(UiTour), nameof(SkipMessageDrawing)));
            harmony.Patch(drawUi, postfix: new HarmonyMethod(typeof(UiTour), nameof(LegacyRepaint)));
            harmony.Patch(tipRegion, prefix: new HarmonyMethod(typeof(UiTour), nameof(SkipRestingMouseTooltip)));
            void RestoreOverlays()
            {
                Application.quitting -= RestoreOverlays;
                try { ReleaseTraceFixture(); }
                finally
                {
                    LogCanAutoOpen = wasAutoOpen;
                    harmony.Unpatch(drawMessages, HarmonyPatchType.Prefix, harmony.Id);
                    harmony.Unpatch(drawUi, HarmonyPatchType.Postfix, harmony.Id);
                    harmony.Unpatch(tipRegion, HarmonyPatchType.Prefix, harmony.Id);
                }
            }
        }

        private static void CloseDiagnosticWindows()
        {
            // UIRoot may still have an open request from before the tour disabled auto-open.
            EditWindow_Log.wantsToOpen = false;
            WindowStack windows = Find.WindowStack;
            windows.TryRemove(typeof(EditWindow_Log), doCloseSound: false);
            windows.TryRemove(typeof(EditWindow_DebugInspector), doCloseSound: false);
            windows.TryRemove(typeof(EditWindow_TweakValues), doCloseSound: false);
            windows.TryRemove(typeof(Dialog_Debug), doCloseSound: false);
            bool devPalette = DebugSettings.devPalette;
            if (windows.TryRemove(typeof(Dialog_DevPalette), doCloseSound: false))
                DebugSettings.devPalette = devPalette; // PostClose switches the setting off.
        }

        private static bool seededEnvoy, seededFeud;
        private static int mattersBuildsBefore;
        private static float mattersOpenedAt;
        private static (int hour, int revision) mattersClockBefore;

        private static (int hour, int revision) MattersClock => (Find.TickManager.TicksGame / GenDate.TicksPerHour, LivingWorldComponent.Instance.chronicle?.Revision ?? -1);

        // The tab's own page, open or closed: the step after the Region page logs what that one showed.
        private static Page_Region RegionPage() =>
            Traverse.Create(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle").TabWindow).Field("pages").GetValue<List<ChroniclePage>>()?.OfType<Page_Region>().FirstOrDefault();

        /// <summary>Called when a step has just opened the Region page: the tab's badge builds the same rows while any other page shows,
        /// so only the builds from here on are the page's.</summary>
        private static void NoteMattersOpened()
        {
            mattersBuildsBefore = RegionPage()?.mattersBuilds ?? 0;
            mattersOpenedAt = Time.realtimeSinceStartup;
            mattersClockBefore = MattersClock;
        }

        /// <summary>Logs the Region page's open matters rows and how many times they were built since the page was opened (the badge and
        /// the first draw build them, later draws only when the hour or the chronicle changed; a seeded envoy or feud must have a row).</summary>
        private static void LogOpenMatters()
        {
            Page_Region page = RegionPage();
            if (page == null)
            {
                Log.Error("[LivingWorld:ui] open matters: the Region page was not found");
                return;
            }
            string kinds = string.Join(", ", page.matters.Select(m => m.kind).GroupBy(k => k).Select(g => $"{g.Key} {g.Count()}"));
            Log.Message($"[LivingWorld:ui] open matters: {page.matters.Count} ({(kinds.Length == 0 ? "none" : kinds)}) builds {page.mattersBuilds - mattersBuildsBefore} since the page opened, {mattersBuildsBefore} before; seeded: envoy {seededEnvoy}, feud {seededFeud}");
            if ((seededEnvoy || seededFeud) && page.matters.Count == 0) Log.Error("[LivingWorld:ui] open matters: an envoy or a feud was seeded but the page lists nothing");
            if (page.matters.Count < mattersSeeded) Log.Error($"[LivingWorld:ui] open matters: {mattersSeeded} records were made up for the page but it lists {page.matters.Count} rows");
            int builds = page.mattersBuilds - mattersBuildsBefore;
            float shown = Time.realtimeSinceStartup - mattersOpenedAt;
            int most = MattersClock == mattersClockBefore ? 2 : 2 + Mathf.CeilToInt(shown / Page_Region.RebuildSeconds);
            if (builds < 1 || builds > most)
                Log.Error($"[LivingWorld:ui] open matters: {builds} builds in the {shown:0.0} s the page was open, expected 1 to {most}; " +
                    $"game hour and chronicle revision {mattersClockBefore} then, {MattersClock} now, {mattersBuildsBefore} builds before it opened");
        }

        private static void Build()
        {
            MainButtonDef chronicle = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            // The first-run steps run first, on the untouched new world.
            AddFirstRunSteps(steps);
            steps.Add(("map", () =>
            {
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                // An envoy on its way, so the Factions page shows one.
                Faction foe = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => PlayerDiplomacy.CannotSend(f) == null && f.HostileTo(Faction.OfPlayer));
                WorldParty envoy = foe == null ? null : PlayerDiplomacy.Send(foe, EnvoyMission.PlayerPeace);
                Log.Message($"[LivingWorld:ui] envoy to {foe?.Name ?? "nobody"}: {(envoy != null ? PlayerDiplomacy.EnvoyStatus(envoy) : "not sent")}");
                seededEnvoy = envoy != null;
                // Followed, so the Region page has a row (and the factions page a lit pin).
                if (foe != null && !Follows.Is(FollowKind.Faction, foe.loadID)) Follows.Toggle(FollowKind.Faction, foe.loadID, foe.Name);
                // A blood feud with the faction the diplomacy dialog will show (People, Legends and the blood price offer).
                Faction feudFaction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => PlayerDiplomacy.CannotSend(x) == null && x.HostileTo(Faction.OfPlayer));
                Settlement town = feudFaction == null ? null : Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == feudFaction);
                Pawn slayer = Find.CurrentMap?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                if (town != null && slayer != null)
                {
                    Pawn warlord = PawnGenerator.GeneratePawn(new PawnGenerationRequest(feudFaction.RandomPawnKind(), feudFaction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
                        fixedBiologicalAge: 50f, fixedChronologicalAge: 50f));
                    Find.WorldPawns.PassToWorld(warlord);
                    Figures.FindFor(town.ID, FigureRole.Warlord)?.pawn?.Kill(null);
                    Figures.Register(warlord, FigureRole.Warlord, town);
                    warlord.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: slayer));
                    Log.Message($"[LivingWorld:ui] feud with {feudFaction.Name}: {Feuds.HasOpenFeud(feudFaction)}");
                    seededFeud = Feuds.HasOpenFeud(feudFaction);
                }
            }));
            string[] pages = { "news", "region", "factions", "relations", "wars", "settlements", "markets", "people", "legends" };
            for (int i = 0; i < pages.Length; i++)
            {
                int index = i;
                steps.Add(("chronicle-" + pages[i], () =>
                {
                    // The Markets page is left on its prices view again, and what the routes view did is logged.
                    if (pages[index] == "people") Log.Message($"[LivingWorld:ui] {TradePlanner.MetricsLine()}");
                    if (pages[index] == "factions") LogOpenMatters(); // the step after the Region page: it was drawn for a whole step
                    Page_Markets.View = Page_Markets.MarketsView.Prices;
                    Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
                    Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>()?.SelectPage(index);
                    if (pages[index] == "region") NoteMattersOpened();
                }));
                if (pages[i] == "people") steps.Add(("chronicle-people-group", ShowPeopleGroup));
                if (pages[i] != "markets") continue;
                steps.Add(("markets-routes", () =>
                {
                    Page_Markets.View = Page_Markets.MarketsView.Routes;
                    Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
                    Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>()?.SelectPage(index);
                }));
            }
            steps.Add(("diplomacy-dialog", () =>
            {
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => PlayerDiplomacy.CannotSend(x) == null && x.HostileTo(Faction.OfPlayer))
                            ?? Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => PlayerDiplomacy.CannotSend(x) == null);
                if (f != null) Find.WindowStack.Add(new Dialog_Diplomacy(f));
            }));
            steps.Add(("world-warband", () =>
            {
                Find.WindowStack.TryRemove(typeof(Dialog_Diplomacy), doCloseSound: false);
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                Find.WorldSelector.ClearSelection();
                // The world view framed on the band, nothing selected (the next step selects it).
                WorldParty p = TourBand();
                if (p != null) CameraJumper.TryJump(p);
                else CameraJumper.TryShowWorld();
            }));
            steps.Add(("world-warband-select", () =>
            {
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                WorldParty p = TourBand();
                if (p != null) CameraJumper.TryJumpAndSelect(p);
                else CameraJumper.TryShowWorld();
            }));
            steps.Add(("world-siege", SiegeShot));
            steps.Add(("world-siege-tab", () =>
            {
                // The besieged town's tab, with its siege line (the camp of the step before is still there).
                if (siegeTown == null) return;
                Find.WorldSelector.ClearSelection();
                CameraJumper.TryShowWorld();
                CameraJumper.TryJumpAndSelect(siegeTown);
                nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
                Log.Message($"[LivingWorld:ui] siege tab: {siegeTown.LabelCap}: {Sieges.TownLine(siegeTown.GetComponent<CompSettlementLife>()) ?? "no siege line"}");
                if (Sieges.TownLine(siegeTown.GetComponent<CompSettlementLife>()) == null) Log.Error($"[LivingWorld] ui tour: the tab of the besieged {siegeTown.LabelCap} has no siege line");
            }));
            steps.Add(("world-settlement", () =>
            {
                CleanUpSiege();
                Find.WorldSelector.ClearSelection();
                Map home = Find.AnyPlayerHomeMap;
                // The avenger's town (its tab shows the oath), else the nearest town.
                Figure avenger = LivingWorldComponent.Instance.figures.FirstOrDefault(x => x.FeudOpen && x.Alive);
                Settlement s = (avenger == null ? null : LivingWorldComponent.WorldObjectById(avenger.homeId) as Settlement)
                    ?? LivingWorldComponent.Instance.activeSettlements.Select(c => c.Settlement)
                    .OrderBy(x => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Tile)).FirstOrDefault();
                if (s != null) CameraJumper.TryJumpAndSelect(s);
            }));
            steps.Add(("world-settlement-tab", () =>
            {
                WorldObject sel = Find.WorldSelector.SingleSelectedObject;
                if (sel != null) Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            }));
            steps.Add(("world-settlement-peoples", PeoplesShot));
            steps.Add(("world-friends-inside", FriendsInsideShot));
            steps.Add(("arms-tab", ArmsTab));
            steps.Add(("world-overview", () =>
            {
                CleanUpFriends();
                CleanUpArms();
                Find.WorldSelector.ClearSelection();
                CameraJumper.TryShowWorld();
            }));
            steps.Add(("world-borders", () =>
            {
                // The overlay on, centred on the colony and its neighbours.
                WorldOverlay.SetMode(WorldOverlayMode.Borders);
                Find.WorldSelector.ClearSelection();
                Map home = Find.AnyPlayerHomeMap;
                if (home != null) CameraJumper.TryJump(home.Tile);
                Log.Message($"[LivingWorld:ui] {Territory.Summary()}");
            }));
            steps.Add(("world-overlay-prosperity", () => OverlayShot(WorldOverlayMode.Prosperity, null)));
            steps.Add(("world-overlay-shortage", () => OverlayShot(WorldOverlayMode.Shortage, LWDefOf.LW_Food)));
            steps.Add(("world-overlay-war", () => OverlayShot(WorldOverlayMode.WarFronts, null)));
            steps.Add(("world-overlay-trade", () => OverlayShot(WorldOverlayMode.Trade, null)));
            steps.Add(("world-overlay-faiths", () =>
            {
                if (!Dlc.Faiths)
                {
                    Log.Message("[LivingWorld:ui] faith overlay: the faith part is off (no Ideology, classic mode or switched off), step skipped");
                    return;
                }
                OverlayShot(WorldOverlayMode.Faiths, null);
            }));
            steps.Add(("world-overlay-menu", () =>
            {
                // The button's menu over the trade routes map (the second menu, for the good, is the same list with a check mark on food).
                Find.WindowStack.Add(new FloatMenu(WorldOverlay.MenuOptions()));
                Log.Message($"[LivingWorld:ui] overlay menu: {string.Join(" | ", WorldOverlay.MenuEntries().Select(e => e.label + (e.ticked ? " [current]" : "")))}; shortage menu has {WorldOverlay.ShortageMenuEntries().Count} entries");
            }));
            steps.Add(("settings", () =>
            {
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                WorldOverlay.SetMode(WorldOverlayMode.Borders); // the overlay is left as it was before the heatmap and war steps
                CameraJumper.TryHideWorld();
                // A made-up conflict (Rim War) for this step and the next: the red line atop the settings and the letter (put back by
                // CleanUpConflict at the step after).
                conflictLetterWas = LivingWorldComponent.Instance?.conflictAck;
                IncompatibleMods.TestActive.Add("rimwar");
                IncompatibleMods.Invalidate();
                Mod mod = LoadedModManager.GetMod<LivingWorldMod>();
                Find.WindowStack.Add(new Dialog_ModSettings(mod));
            }));
            steps.Add(("conflict-letter", () =>
            {
                Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), doCloseSound: false);
                if (LivingWorldComponent.Instance != null) LivingWorldComponent.Instance.conflictAck = null;
                conflictLetter = IncompatibleMods.Notify_GameReady();
                Log.Message($"[LivingWorld:ui] conflict letter: {(conflictLetter == null ? "missing" : $"'{conflictLetter.Label.Resolve()}'")}, lines: {string.Join(" | ", IncompatibleMods.Lines())}");
                (conflictLetter as ChoiceLetter)?.OpenLetter();
            }));
            steps.Add(("world-road-gizmo", () =>
            {
                CleanUpConflict();
                Map home = Neighbourhood.Home;
                PlanetLayer surface = Roads.Surface();
                if (!Roads.Active || home == null || Roads.SurfaceId(surface, home.Tile) < 0)
                {
                    Log.Message("[LivingWorld:ui] roads: off or no colony on the surface, road steps skipped");
                    return;
                }
                // Colonists next to the colony, as the road tests form them, with stone blocks for the stone tier.
                var around = new List<PlanetTile>();
                surface.GetTileNeighbors(home.Tile, around);
                PlanetTile at = PlanetTile.Invalid;
                foreach (PlanetTile n in around)
                    if (Roads.Buildable(surface, n.tileId, home.Tile.tileId) && !Find.WorldObjects.AnyWorldObjectAt(n))
                    {
                        at = n;
                        break;
                    }
                var pawns = new List<Pawn>();
                for (int i = 0; at.Valid && i < 3; i++)
                {
                    Pawn p = RoadChecks.TempColonist();
                    if (p != null) pawns.Add(p);
                }
                if (pawns.Count == 0)
                {
                    Log.Message("[LivingWorld:ui] roads: no free tile beside the colony or no colonist to send, gizmo step skipped");
                    return;
                }
                GiveBlocksForLinks(pawns, 2);
                roadCaravan = RoadChecks.MakeCaravan(at, pawns.ToArray());
                CameraJumper.TryJumpAndSelect(roadCaravan);
                // The build gizmo is only offered while the caravan is the single selection; its click opens the tier menu.
                Command_Action build = roadCaravan.GetComponent<CompRoadBuilder>()?.GetGizmos().OfType<Command_Action>().FirstOrDefault();
                build?.action();
                Log.Message($"[LivingWorld:ui] road gizmo: {(build == null ? "missing" : build.Disabled ? build.disabledReason : "ready")} (blocks {CompRoadBuilder.StoneBlocksOwned(roadCaravan)}, mass {roadCaravan.MassUsage:F0}/{roadCaravan.MassCapacity:F0})");
            }));
            steps.Add(("world-road-built", () =>
            {
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                Find.WorldSelector.ClearSelection();
                RoadChecks.DisposeCaravan(roadCaravan);
                roadCaravan = null;
                Map home = Neighbourhood.Home;
                PlanetLayer surface = Roads.Surface();
                if (!Roads.Active || home == null || Roads.SurfaceId(surface, home.Tile) < 0) return;
                List<int> route = RoadSite(surface, home, out Settlement town);
                if (route.Count < 3)
                {
                    Log.Message("[LivingWorld:ui] roads: no bare land beside the colony, built-road step skipped");
                    return;
                }
                for (int i = 0; i + 1 < route.Count; i++)
                {
                    RoadDef was = Roads.RoadBetween(route[i], route[i + 1]);
                    if (Roads.LaySegment(route[i], route[i + 1], LWRoadDefOf.StoneRoad, player: true) == LayResult.Changed) roadLinks.Add((route[i], route[i + 1], was));
                }
                Roads.FlushRedraw();
                CameraJumper.TryShowWorld();
                CameraJumper.TryJump(new PlanetTile(route[route.Count / 2], surface));
                // The joined town's inspect pane carries the "Joined to <colony> by road" line.
                if (town != null) Find.WorldSelector.Select(town, playSound: false);
                Log.Message($"[LivingWorld:ui] roads layer dirty after the flush: {surface.GetLayer<WorldDrawLayer_Roads>()?.Dirty.ToString() ?? "no layer"}");
                Log.Message($"[LivingWorld:ui] road of {route.Count - 1} links ({roadLinks.Count} laid), town {town?.Label ?? "none"}: {(town == null ? "-" : Roads.InspectLine(town) ?? "not joined")}");
            }));
            steps.Add(("world-road-contract", RoadContractShot));
            // What the merchants and the comms console show a player (each step puts back what the one before made, the last one at the
            // start of town-healthy).
            steps.Add(("aid-call", AidCall));
            steps.Add(("aid-refused", AidRefused));
            steps.Add(("request-trader", RequestTrader));
            steps.Add(("purchase-order", PurchaseMenu));
            steps.Add(("orders-tip", () => ShowOrderTip(purchase)));
            steps.Add(("purchase-confirm", PurchaseConfirm));
            steps.Add(("purchase-delivery", PurchaseDelivery));
            steps.Add(("commission-handover", CommissionHandover));
            steps.Add(("trade-request-quest", TradeRequestQuest));
            steps.Add(("hostage-letter", HostageLetter));
            steps.Add(("arrival-hold", ArrivalHoldLetter));
            steps.Add(("abroad-menu", AbroadMenu));
            steps.Add(("call-home", CallHomeLetter));
            steps.Add(("bounty-letter", BountyLetter));
            steps.Add(("war-dead", WarDeadStep));
            AddCourierSteps(steps);
            steps.Add(("open-matters", () => OpenMatters(chronicle)));
            // The nearest town's map as an attack would find it: healthy stores, then sacked and starving. Each map goes at the next step
            // (and at the end).
            steps.Add(("town-healthy", () =>
            {
                LogOpenMatters(); // the Region page of the step before: it was drawn for a whole step with the made-up matters
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                CleanUpOrderSteps();
                CleanUpRoadContract();
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                Find.WorldSelector.ClearSelection();
                TownShots.Show(sacked: false);
            }));
            steps.Add(("town-sacked", () => TownShots.Show(sacked: true)));
            // These steps leave the held town in the world. The invitation uses another active town.
            steps.Add(("hold-dialog", HoldDialog));
            steps.Add(("tributary-tab", TributaryTab));
            steps.Add(("tribute-goods", TributeGoodsStep));
            steps.Add(("invite", InviteTour));
            firstTraceStep = steps.Count;
            RegisterTradeMemoryTour();
            RegisterPlaceHistoryTour();
            RegisterSuccessionTour();
            RegisterRoadLinksTour();
            RegisterRoadUpkeepTour();
            RegisterMarketAdviceTour();
            AddSettingsTourSteps();
            AddHistoryLimitsTourSteps();
            AddMovementSteps(steps);
            AddSharedTileSteps(steps);
            AddMapMarksSteps(steps);
            RegisterFactionSplitsTour();
            AddFollowupsTour();
            endTraceStep = steps.Count;
            // After endTraceStep, so the marks' own steps are not legend-trace steps.
            AddRelationMarksSteps(steps);
            AddRisingSteps(steps); // before the peace steps, which can clear the list
            AddPeaceConversationSteps(steps);
            AddFactionNewsTour();
            AddIconZoomSteps(steps);
            AddMapDetailMenuSteps(steps);
            AddIconsV3Steps(steps);
            AddLegendMoveSteps(steps);
            AddOverlayMenuSteps(steps); // last, so -livingworld-tour-from=overlay-ux-button-borders keeps only these steps
            RegisterTownTabTour();
            RegisterCaravanPackingAdviceTour();
            AddGlossaryTourSteps();
            AddUxSmallFixesTour();
            AddRecentPages();
            AddLandingHistoryTourSteps();
            AddRuinTourSteps();
        }

        private static void RegisterMarketAdviceTour() => AddTraceStep("town-market-advice", () =>
        {
            var life = TownMarketAdviceChecks.Pick();
            var tab = TownMarketAdviceChecks.Tab;
            var old = (life.consumptionPerCapita, life.fame, life.fairUntilTicks, tab.TradeTourScroll, tab.marketGroupOpen);
            HoldTraceFixture(() =>
            {
                // The open tab would come back, over the left half of the map, with the next town a later step selects.
                Find.World.UI.inspectPane.OpenTabType = null;
                Find.WorldSelector.ClearSelection();
                (life.consumptionPerCapita, life.fame, life.fairUntilTicks, tab.TradeTourScroll, tab.marketGroupOpen) = old;
            });
            bool quiet = System.Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_MARKET_QUIET") == "1";
            if (quiet) (life.consumptionPerCapita, life.fame, life.fairUntilTicks) = (null, 0, -1);
            var expected = quiet ? new[] { TownMarketAdviceChecks.Quiet } : TownMarketAdviceChecks.Expected(life);
            tab.marketGroupOpen = true; // the advice rows sit inside the Market group a player unfolds
            CloseDialogs();
            ExpectTraceRepaint(tab, rows => Find.WorldSelector.SingleSelectedObject == life.Settlement
                && rows?.Where(TownMarketAdviceChecks.IsAdvice).SequenceEqual(expected) == true);
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryJumpAndSelect(life.Settlement);
            nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
        });

        private static System.Action inviteCleanup;

        private static void InviteTour()
        {
            CleanUpInvite();
            CleanUpHold();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            CameraJumper.TryHideWorld();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            Pawn child = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.IsQuestLodger() && !p.IsSlave);
            if (child == null)
            {
                Log.Message("[LivingWorld:ui] invite: no eligible invitation child on the home map, step skipped");
                return;
            }

            CompSettlementLife town = comp.activeSettlements
                .Where(t => t.Active && Bridge.PartiesAllowed(t.Settlement.Faction)
                    && Invitations.CheckWalking(t, map, null) == InviteBlock.None)
                .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(t.Settlement.Tile, map.Tile)).FirstOrDefault();
            if (town == null)
            {
                // A generated world can leave every town blocked (hostile or cold factions); say why and skip, like the hold steps do.
                string why = string.Join("; ", comp.activeSettlements.Where(t => t.Active).Take(8)
                    .Select(t => $"{t.Settlement.Label}:{(Bridge.PartiesAllowed(t.Settlement.Faction) ? Invitations.CheckWalking(t, map, null).ToString() : "parties")}"));
                Log.Message($"[LivingWorld:ui] invite: no eligible invitation town ({why}), step skipped");
                return;
            }

            Invitation old = comp.invitation;
            bool oldFigures = LivingWorldMod.Settings.figures, oldParties = LivingWorldMod.Settings.worldParties;
            TimeSpeed oldSpeed = Find.TickManager.CurTimeSpeed;
            List<Message> messages = (List<Message>)AccessTools.DeclaredField(typeof(Messages), "liveMessages").GetValue(null);
            var oldMessages = messages.ToArray();
            List<IArchivable> archive = Find.Archive.ArchivablesListForReading;
            var oldArchive = archive.ToArray();
            var windows = new HashSet<Window>(Find.WindowStack.Windows);
            Pawn parent = null;
            Figure figure = null;
            inviteCleanup = () =>
            {
                foreach (Dialog_MessageBox dialog in Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Where(w => !windows.Contains(w)).ToArray())
                    Find.WindowStack.TryRemove(dialog, doCloseSound: false);
                comp.invitation = old;
                if (figure != null) comp.figures.Remove(figure);
                if (parent != null)
                {
                    child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, parent);
                    if (Find.WorldPawns.Contains(parent)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(parent);
                }
                Figures.ResetCache();
                messages.Clear();
                messages.AddRange(oldMessages);
                archive.Clear();
                archive.AddRange(oldArchive);
                LivingWorldMod.Settings.figures = oldFigures;
                LivingWorldMod.Settings.worldParties = oldParties;
                Find.TickManager.CurTimeSpeed = oldSpeed;
            };

            LivingWorldMod.Settings.figures = LivingWorldMod.Settings.worldParties = true;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            comp.invitation = null;
            Rand.PushState(0x494E5654);
            try
            {
                Faction faction = town.Settlement.Faction;
                parent = PawnGenerator.GeneratePawn(new PawnGenerationRequest(faction.RandomPawnKind(), faction,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                Find.WorldPawns.PassToWorld(parent, PawnDiscardDecideMode.KeepForever);
                figure = Figures.Register(parent, FigureRole.Kin, town.Settlement);
                figure.kinOfId = child.thingIDNumber;
                child.relations.AddDirectRelation(PawnRelationDefOf.Parent, parent);
            }
            finally { Rand.PopState(); }

            bool Confirm(bool stale)
            {
                Page_People.ConfirmInvite(figure.id);
                Dialog_MessageBox dialog = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault(w => !windows.Contains(w));
                if (dialog?.buttonAAction == null) return false;
                if (stale) comp.figures.Remove(figure);
                try { dialog.buttonAAction(); }
                finally
                {
                    if (stale) comp.figures.Add(figure);
                    Find.WindowStack.TryRemove(dialog, doCloseSound: false);
                }
                return stale ? Invitations.Current == null : Invitations.Current?.figureId == figure.id;
            }

            var hit = Page_People.InviteHitRects(new UnityEngine.Rect(0f, 0f, 640f, 84f), 640f);
            if (hit.action.Overlaps(hit.pin) || hit.jump.Overlaps(hit.action) || hit.jump.Overlaps(hit.pin)
                || !Confirm(stale: true) || !Confirm(stale: false) || !Invitations.Withdraw(Invitations.Current) || !Confirm(stale: false))
            {
                Log.Error("[LivingWorld] ui tour: invitation controls did not produce a live booking");
                return;
            }

            Current.Game.CurrentMap = map;
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            MainTabWindow_Chronicle chronicle = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>();
            chronicle?.SelectPage(7);
            if (chronicle != null && AccessTools.DeclaredField(typeof(MainTabWindow_Chronicle), "pages").GetValue(chronicle) is List<ChroniclePage> pages
                && pages[7] is Page_People people) people.ScrollToFigure(figure.id);
            int matters = LivingWorld.OpenMatters.Build(Find.TickManager.TicksGame).Count(m => m.kind == MatterKind.Invite);
            Log.Message($"[LivingWorld:ui] invite: {figure.id}/{parent.LabelShort} of {town.Settlement.ID}/{town.Settlement.Label} for {child.thingIDNumber}/{child.LabelShort}; state={Invitations.Current.state}; matters Invite={matters}");
        }

        private static void CleanUpInvite()
        {
            System.Action cleanup = inviteCleanup;
            inviteCleanup = null;
            cleanup?.Invoke();
        }

        /// <summary>The hold choice as a player meets it: an attacked town of a faction at odds with the colony, with the real defeat
        /// dialog over the assault map and time stood still.</summary>
        private static void HoldDialog()
        {
            TownShots.Clear();
            CleanUpHold();
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryHideWorld();
            Map home = Find.AnyPlayerHomeMap;
            CompSettlementLife pick = HoldTarget(home);
            if (pick == null)
            {
                Log.Message("[LivingWorld:ui] hold dialog: no town the colony could hold (needs a faction with another town, no quest, room under the cap), steps skipped");
                return;
            }
            Settlement s = pick.Settlement;
            Faction owner = s.Faction;
            FactionRelation relation = owner.RelationWith(Faction.OfPlayer);
            holdRelation = (owner.loadID, relation.kind, relation.baseGoodwill);
            holdSpeed = Find.TickManager.CurTimeSpeed;
            holdTown = s;
            holdAssault = TributaryChecks.Attack(s);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Tributaries.TestChoice = null;
            Current.Game.CurrentMap = holdAssault.map; // the player meets the dialog looking at the assault map (removed with the assault,
            // by the next step or CleanUpHold)
            SettlementDefeatUtility.CheckDefeated(s);
            bool open = Find.WindowStack.WindowOfType<Dialog_NodeTree>() != null;
            string cannot = Tributaries.CannotHold(s);
            Log.Message($"[LivingWorld:ui] hold dialog: {s.LabelCap} of {owner.Name}, dialog open {open}, hold option {(cannot == null ? "enabled" : "disabled (" + cannot + ")")}");
            if (!open) Log.Error($"[LivingWorld] ui tour: the hold dialog did not open for {s.LabelCap}");
        }

        /// <summary>A marching war band out in the open reads best; one sitting in a town hides under its icon.</summary>
        private static WorldParty TourBand() =>
            WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_WarBand && Marching(x) && TilesToNearestSettlement(x) >= 3f)
            ?? WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_WarBand) ?? WorldParty.All.FirstOrDefault();

        /// <summary>The colony presses Hold, its people walk out and the transfer runs (a war with a faction the colony is not at odds
        /// with is answered by standing aside), and the world view opens on the town's tab.</summary>
        private static void TributaryTab()
        {
            Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), doCloseSound: false);
            Settlement s = holdTown;
            if (s == null || holdAssault == null)
            {
                Log.Message("[LivingWorld:ui] tributary tab: no town was offered, step skipped");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            DiaOption hold = Tributaries.BuildHoldNode(s).options[(int)HoldChoice.Hold];
            if (hold.disabled) Log.Error($"[LivingWorld] ui tour: the hold option is disabled: {hold.disabledReason}");
            else hold.action();
            TributaryChecks.Leave(holdAssault);
            holdAssault = null;
            TributaryRecord r = Tributaries.RecordFor(s.ID);
            for (int i = 0; r != null && i < 6 && r.state == TributaryState.Yielded; i++) Tributaries.Tick(comp, r);
            Find.TickManager.CurTimeSpeed = holdSpeed;
            if (r == null || r.state != TributaryState.Held)
            {
                Log.Error($"[LivingWorld] ui tour: the town is {(r == null ? "not held (no record)" : r.state.ToString())} after the transfer");
                return;
            }
            AnswerWar(comp, r);
            Messages.Clear(); // the war's "stood aside" line would hang over the tab in the shot
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(s);
            nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            Log.Message($"[LivingWorld:ui] tributary tab: {s.LabelCap} held by {comp.FactionById(r.clientFactionId)?.Name}, abandoned until {(r.abandonedUntilTick > SimClock.Now ? "day +" + ((r.abandonedUntilTick - SimClock.Now) / GenDate.TicksPerDay) : "never (no war letter)")}, " +
                        $"tab line: {(Tributaries.InspectLine(s) ?? "none")}");
        }

        /// <summary>The colony asks the town it holds for medicine (food in surplus too, so medicine is the town's own choice): the world
        /// view opens on the town's tab and the Goods menu's options are logged.</summary>
        private static void TributeGoodsStep()
        {
            const string tag = "[LivingWorld:ui] tribute goods: ";
            Settlement s = holdTown;
            TributaryRecord r = s == null ? null : Tributaries.RecordFor(s.ID);
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            if (r == null || r.state != TributaryState.Held || life == null || !life.initialized)
            {
                Log.Message(tag + "the tour holds no town, step skipped");
                return;
            }
            CommodityDef med = LWDefOf.LW_Medicine, food = LWDefOf.LW_Food;
            TributeGoods.GoodsPlan one = TributeGoods.Plan(med, Tuning.T.tributeGoodsMaxValue, KnowHow.Effective(LivingWorldComponent.Instance.FactionById(r.clientFactionId)));
            float share = Tributaries.Share(r.rate);
            if (!one.Any || share <= 0f)
            {
                Log.Message(tag + $"{s.LabelCap}: no medicine to plan ({(one.Any ? "rate " + r.rate : "none within the cap")}), step skipped");
                return;
            }
            life.stock[food.index] = 1.2f * life.TargetStock(food) + 400f;
            life.stock[med.index] = 1.2f * life.TargetStock(med) + Mathf.Ceil(2f * one.madeValue / one.count / (share * med.silverPerUnit)) + 1f;
            Tributaries.AskGoods(r, GoodsAsk.Commodity, med);
            if (r.goodsRequest != med.defName) Log.Error($"[LivingWorld] ui tour: the ask for medicine was rejected ({Tributaries.CannotAskGoods(r, s) ?? "no reason"})");
            Tributaries.EstimateNextPayment(r, out GoodsPick pick);
            List<string> lines = Tributaries.GoodsLines(r, s).Select(l => ColoredText.StripTags(l)).ToList();
            string item = pick.Any ? $"{pick.plan.count} {pick.plan.def.label}" : null;
            if (item == null || !lines.Any(l => l.Contains(item))) Log.Error($"[LivingWorld] ui tour: no line of the tab says the planned goods ('{item}'): {string.Join(" / ", lines)}");
            List<FloatMenuOption> options = Tributaries.GoodsOptions(r);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(s);
            nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            Log.Message(tag + $"{s.LabelCap} asked medicine; lines '{lines.ElementAtOrDefault(1)}' '{lines.ElementAtOrDefault(0)}'; options {options.Count}: {string.Join(" | ", options.Select(o => ColoredText.StripTags(o.Label)))}");
        }

        /// <summary>A war between the held town's client and a faction the colony is at peace with, as the game would tell it: the letter
        /// comes, and the colony stands aside; the made-up war ends at once.</summary>
        private static void AnswerWar(LivingWorldComponent comp, TributaryRecord r)
        {
            Faction client = comp.FactionById(r.clientFactionId);
            Faction third = comp.factionStates.Select(f => f.faction).FirstOrDefault(f => f != null && f != client && !f.IsPlayer && !f.defeated && f.loadID != r.oldFactionId
                                                                                        && Diplomacy.Diplomatic(f) && FactionState.IsSimulated(f) && !f.HostileTo(Faction.OfPlayer) && !Tributaries.WasClient(f));
            if (client == null || third == null)
            {
                Log.Message("[LivingWorld:ui] tributary tab: no faction to make a war letter of, the tab has no A5 line");
                return;
            }
            holdWar = Diplomacy.StartWar(comp, third, client, "a war for the tour", ancient: false, announce: false);
            War war = holdWar;
            ChoiceLetter_TributaryWar letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TributaryWar>().FirstOrDefault(l => l.recordId == r.id && l.warId == war.id);
            if (letter == null)
            {
                Log.Error($"[LivingWorld] ui tour: no war letter for the war between {client.Name} and {third.Name}");
                return;
            }
            Tributaries.StandAside(letter);
            Find.LetterStack.RemoveLetter(letter);
        }

        /// <summary>The nearest town the colony could hold, one of a faction already at odds with it when there is one (the assault then
        /// changes no relation): see <see cref="HoldDialog"/>.</summary>
        private static CompSettlementLife HoldTarget(Map home)
        {
            CompSettlementLife best = null;
            bool bestHostile = false;
            float bestDistance = float.MaxValue;
            foreach (CompSettlementLife life in LivingWorldComponent.Instance.activeSettlements)
            {
                Settlement s = life.Settlement;
                Faction owner = s.Faction;
                if (!life.Active || owner == null || owner == Faction.OfEmpire || owner.def.permanentEnemy || s.HasMap || SettlementOps.Protected(s) || SettlementOps.SettlementCount(owner) < 2
                    || Tributaries.RecordFor(s.ID) != null || Tributaries.WasClient(owner) || Tributaries.CannotHold(s) != null) continue;
                bool hostile = owner.HostileTo(Faction.OfPlayer);
                float distance = home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
                if (best != null && (hostile != bestHostile ? !hostile : distance >= bestDistance)) continue;
                best = life;
                bestHostile = hostile;
                bestDistance = distance;
            }
            return best;
        }

        /// <summary>A freed captive of the nearest hostile town, made up for the shot: the town selected with its "Friends inside: ..."
        /// inspect line and the friends' letter; taken back by <see cref="CleanUpFriends"/> .</summary>
        private static void FriendsInsideShot()
        {
            Find.World.UI.inspectPane.OpenTabType = null;
            Find.WorldSelector.ClearSelection();
            Map home = Find.AnyPlayerHomeMap;
            CompSettlementLife pick = LivingWorldComponent.Instance.activeSettlements
                .OrderBy(l => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, l.Settlement.Tile))
                .FirstOrDefault(l => l.Settlement.Faction != null && !l.Settlement.HasMap && TownMaps.Eligible(l.Settlement) && FriendsInside.SkipReason(l.Settlement) == null);
            if (pick == null)
            {
                Log.Message("[LivingWorld:ui] friends inside: no hostile town eligible, step skipped");
                return;
            }
            // Register prunes the oldest figure at the cap, and a pruned one cannot be put back.
            if (LivingWorldComponent.Instance.figures.Count >= Figures.MaxFigures)
            {
                Log.Message("[LivingWorld:ui] friends inside: the figure list is full (registering would prune a real figure), step skipped");
                return;
            }
            Settlement s = pick.Settlement;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(s.Faction.RandomPawnKind(), s.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true));
            Find.WorldPawns.PassToWorld(pawn);
            Figure figure = Figures.RegisterFreed(pawn, s, null);
            if (figure == null)
            {
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                Log.Message("[LivingWorld:ui] friends inside: the freed captive could not be registered, step skipped");
                return;
            }
            friendsPawn = pawn;
            friendsFigure = figure;
            FriendsInside.SendLetter(s, new List<Figure> { figure }, FriendsInside.ShareFor(1));
            Letter last = Find.LetterStack.LettersListForReading.LastOrDefault();
            friendsLetter = last != null && last.Label.Resolve() == "LW_FriendsInsideLabel".Translate(s.Label.Named("TOWN")).CapitalizeFirst().Resolve() ? last : null;
            CameraJumper.TryJumpAndSelect(s);
            string line = FriendsInside.InspectLine(pick);
            Log.Message($"[LivingWorld:ui] friends inside: {s.LabelCap}: {line ?? "no line"}, letter {(friendsLetter != null ? "sent" : "missing")}");
            if (line == null || friendsLetter == null) Log.Error($"[LivingWorld] ui tour: friends inside at {s.LabelCap}: inspect line {line ?? "missing"}, letter {(friendsLetter != null ? "sent" : "missing")}");
        }

        /// <summary>The friends step's made-up captive, its letter and the pawn go again (a figure of the world's is never
        /// touched).</summary>
        private static void CleanUpFriends()
        {
            try
            {
                if (friendsLetter != null)
                {
                    if (Find.LetterStack.LettersListForReading.Contains(friendsLetter)) Find.LetterStack.RemoveLetter(friendsLetter);
                    Find.Archive.Remove(friendsLetter);
                }
                if (friendsFigure != null) LivingWorldComponent.Instance.figures.Remove(friendsFigure);
                if (friendsPawn != null && !friendsPawn.Discarded) Find.WorldPawns.RemoveAndDiscardPawnViaGC(friendsPawn);
                Figures.ResetCache();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour friends clean-up failed: {e}");
            }
            finally
            {
                friendsLetter = null;
                friendsFigure = null;
                friendsPawn = null;
            }
        }

        /// <summary>The settlement tab of a town at war that the colony armed (a supply made up for the shot): the arms line under the
        /// fame line.</summary>
        private static void ArmsTab()
        {
            CleanUpArms();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Find.AnyPlayerHomeMap;
            var wars = new List<War>();
            CompSettlementLife pick = null;
            bool bestAtWar = false;
            float bestDistance = float.MaxValue;
            foreach (CompSettlementLife life in comp.activeSettlements)
            {
                Faction owner = life.Settlement.Faction;
                if (!life.Active || !Diplomacy.Diplomatic(owner)) continue;
                bool atWar = false;
                if (!owner.HostileTo(Faction.OfPlayer))
                {
                    ArmsTrade.QualifyingWars(comp, owner, wars);
                    atWar = wars.Count > 0;
                }
                float distance = home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, life.Settlement.Tile);
                if (pick != null && (atWar != bestAtWar ? !atWar : distance >= bestDistance)) continue;
                pick = life;
                bestAtWar = atWar;
                bestDistance = distance;
            }
            if (pick == null)
            {
                Log.Message("[LivingWorld:ui] arms tab: no town, step skipped");
                return;
            }
            if (!bestAtWar) Log.Message("[LivingWorld:ui] arms tab: no town at war, the line shows without a war");
            Settlement s = pick.Settlement;
            Faction faction = s.Faction;
            armsShot = (pick, pick.armsSupplied, pick.armsFactionId);
            pick.armsFactionId = faction.loadID;
            pick.armsSupplied = 0.6f * Tuning.T.armsDefenceCap * (pick.garrison + 10f) * Tuning.T.armsSilverPerPoint;
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(s);
            nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            ArmsTrade.QualifyingWars(comp, faction, wars);
            string enemies = string.Join(", ", wars.Select(w => comp.FactionById(w.Other(faction.loadID))?.Name));
            string line = ArmsTrade.TabLine(pick);
            Log.Message($"[LivingWorld:ui] arms tab: {s.LabelCap} of {faction.Name}, at war with {(enemies.Length > 0 ? enemies : "none")}, tab line: {line ?? "none"}");
            if (line == null) Log.Error($"[LivingWorld] ui tour: the arms line is missing from the tab of {s.LabelCap}");
        }

        /// <summary>The arms step's supply goes back as it was.</summary>
        private static void CleanUpArms()
        {
            if (!armsShot.HasValue) return;
            (CompSettlementLife town, float supplied, int factionId) = armsShot.Value;
            town.armsSupplied = supplied;
            town.armsFactionId = factionId;
            armsShot = null;
        }

        /// <summary>The settlement tab of a town with more than one people (the peoples bar under the faith bar): the nearest town whose
        /// mix has two peoples of at least 5 %, else the town with the largest second entry.</summary>
        private static void PeoplesShot()
        {
            if (!Dlc.Xenotypes)
            {
                Log.Message("[LivingWorld:ui] peoples: the part is off (no Biotech or switched off), step skipped");
                return;
            }
            Map home = Find.AnyPlayerHomeMap;
            float Second(CompSettlementLife s)
            {
                float best = 0f, second = 0f;
                if (s.xenoShares == null) return 0f;
                foreach (float v in s.xenoShares)
                {
                    if (v > best) (best, second) = (v, best);
                    else if (v > second) second = v;
                }
                return second;
            }
            IEnumerable<CompSettlementLife> towns = LivingWorldComponent.Instance.activeSettlements.Where(s => s.xenoKeys != null);
            CompSettlementLife pick = towns.Where(s => Second(s) >= 0.05f).OrderBy(s => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile)).FirstOrDefault()
                                      ?? towns.OrderByDescending(Second).FirstOrDefault();
            if (pick == null || Second(pick) <= 0f)
            {
                Log.Message("[LivingWorld:ui] peoples: no town with more than one people, step skipped");
                return;
            }
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryJumpAndSelect(pick.Settlement);
            Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            string line = Peoples.InspectLine(pick);
            string[] rows = Peoples.TabRows(pick, out _, out _);
            if (line == null || rows == null) Log.Error($"[LivingWorld:ui] peoples: {pick.Settlement.LabelCap} has no peoples line or rows (line {line ?? "null"}, rows {rows?.Length ?? -1})");
            else Log.Message($"[LivingWorld:ui] peoples: {pick.Settlement.LabelCap} ({pick.Settlement.Faction?.Name}): {line}; tab rows {rows.Length}");
        }

        /// <summary>A war band camped before a town of village size or more with a colony caravan on the camp, selected, with the attack
        /// gizmo in the gizmo bar; <see cref="CleanUpSiege"/> takes back what the step made.</summary>
        private static void SiegeShot()
        {
            CleanUpSiege();
            Map home = Find.AnyPlayerHomeMap;
            WorldParty band = CampedBand(home) ?? MakeCamp(home);
            if (band == null) return;
            Settlement town = (Settlement)band.Destination;
            siegeTown = town;
            // Two colonists; one more (up to five) only while none of them may fight (a caravan of pacifists has the gizmo disabled).
            var pawns = new List<Pawn>();
            for (int i = 0; i < 5 && (pawns.Count < 2 || !pawns.Any(p => !p.WorkTagIsDisabled(WorkTags.Violent))); i++)
            {
                Pawn p = RoadChecks.TempColonist();
                if (p != null) pawns.Add(p);
            }
            if (pawns.Count == 0)
            {
                Log.Error("[LivingWorld] ui tour: siege: no colonist to send to the camp");
                return;
            }
            siegeCaravan = RoadChecks.MakeCaravan(band.Tile, pawns.ToArray());
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(siegeCaravan);
            // The command for this band (with two camps in reach the label names the faction and strength, as the gizmo does).
            List<Command_Action> gizmos = siegeCaravan.GetComponent<CompSiegeRelief>()?.GetGizmos().OfType<Command_Action>().ToList() ?? new List<Command_Action>();
            string label = gizmos.Count == 1 ? "LW_Siege_Gizmo".Translate(town.Label) : "LW_Siege_GizmoOf".Translate(town.Label, band.Faction.Name, BandSize.Word(band.strength));
            Command_Action gizmo = gizmos.FirstOrDefault(g => g.defaultLabel == label);
            string state = gizmo == null ? "missing" + (gizmos.Count > 0 ? $" (offered: {string.Join(" | ", gizmos.Select(g => g.defaultLabel))})" : "")
                : gizmo.Disabled ? "disabled: " + gizmo.disabledReason : gizmo.defaultLabel;
            Log.Message($"[LivingWorld:ui] siege: {band.Label} before {town.Label}, camp {band.Tile.tileId}, gizmo: {state}");
            if (gizmo == null || gizmo.Disabled) Log.Error($"[LivingWorld] ui tour: the siege gizmo of the caravan on the camp before {town.LabelCap} is {state}");
        }

        /// <summary>The camped band of the world's nearest the colony that a caravan on its camp could attack now (a hostile camp beside
        /// its town, not in a fight, on ground an encounter map can be made on); null when none.</summary>
        private static WorldParty CampedBand(Map home)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            WorldParty best = null;
            float bestDistance = float.MaxValue;
            foreach (WorldParty p in WorldParty.All)
            {
                if (!p.Besieging || p.Destroyed || !p.Spawned || p.siegeEngagedTick >= 0 || p.Faction?.HostileTo(Faction.OfPlayer) != true || p.Destination is not Settlement s || !s.Spawned
                    || p.Tile.Layer != surface || p.Tile == s.Tile || !CaravanIncidentUtility.CanFireIncidentWhichWantsToGenerateMapAt(p.Tile)) continue;
                float distance = home == null || home.Tile.Layer != surface ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, p.Tile);
                if (best != null && distance >= bestDistance) continue;
                best = p;
                bestDistance = distance;
            }
            return best;
        }

        /// <summary>A camp made for the shot: E's band of <see cref="SiegeStrength"/> launched from its town FROM, stood on T (hostile to
        /// E, village size or more) and arrived; null when no such pair exists.</summary>
        private static WorldParty MakeCamp(Map home)
        {
            if (!Sieges.Active || !LivingWorldMod.Settings.worldParties)
            {
                Log.Message("[LivingWorld:ui] siege: sieges or world parties are off, step skipped");
                return null;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            PlanetLayer surface = Find.WorldGrid.Surface;
            var froms = new List<(FactionState fs, CompSettlementLife from)>();
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || f.IsPlayer || !f.HostileTo(Faction.OfPlayer)) continue;
                CompSettlementLife from = null;
                foreach (CompSettlementLife s in fs.settlements)
                    if (s.Active && s.Settlement.Faction == f && s.Settlement.Spawned && s.Settlement.Tile.Layer == surface && (from == null || s.garrison > from.garrison)) from = s;
                if (from != null) froms.Add((fs, from));
            }
            CompSettlementLife target = null;
            (FactionState fs, CompSettlementLife from) attacker = default;
            bool bestHostile = false;
            float bestDistance = float.MaxValue;
            foreach (CompSettlementLife life in comp.activeSettlements)
            {
                Settlement s = life.Settlement;
                Faction owner = s.Faction;
                if (!life.Active || owner == null || owner.IsPlayer || !s.Spawned || s.HasMap || s.Tile.Layer != surface || Sieges.WindowTicks(life) <= 0) continue;
                bool hostile = owner.HostileTo(Faction.OfPlayer);
                float distance = home == null || home.Tile.Layer != surface ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
                if (target != null && (hostile != bestHostile ? hostile : distance >= bestDistance)) continue;
                // E's town nearest T among the factions at war with its owner.
                int e = -1;
                float eDistance = float.MaxValue;
                for (int i = 0; i < froms.Count; i++)
                {
                    Faction f = froms[i].fs.faction;
                    if (f == owner || !f.HostileTo(owner)) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(froms[i].from.Settlement.Tile, s.Tile);
                    if (d >= eDistance) continue;
                    e = i;
                    eDistance = d;
                }
                if (e < 0 || Sieges.CampTile(s, PlanetTile.Invalid) == s.Tile) continue;
                target = life;
                attacker = froms[e];
                bestHostile = hostile;
                bestDistance = distance;
            }
            if (target == null)
            {
                Log.Message("[LivingWorld:ui] siege: no town to besiege, step skipped");
                return null;
            }
            LivingWorldSettings stored = LivingWorldMod.Stored;
            int maxParties = stored.maxParties;
            float food = target.Stock(LWDefOf.LW_Food);
            BandLaunch launch;
            try
            {
                stored.maxParties = Mathf.Max(maxParties, WorldParty.All.Count + PartyBudget.ReservedForPlayer + 1);
                launch = Military.LaunchBand(comp, attacker.fs, attacker.from, target, SiegeStrength);
            }
            finally
            {
                stored.maxParties = maxParties;
            }
            WorldParty band = launch.party;
            if (band == null)
            {
                Log.Error($"[LivingWorld] ui tour: siege: {attacker.fs.faction.Name}'s band against {target.Settlement.LabelCap} was fought at once, not launched");
                return null;
            }
            siegeBand = band;
            siegeFrom = attacker.from;
            siegeFood = (target, food);
            band.Tile = target.Settlement.Tile;
            if (band.kind.Worker.ArrivedAtDestination(band)) band.Disband();
            if (!band.Besieging)
            {
                Log.Error($"[LivingWorld] ui tour: siege: {band.Label} did not camp before {target.Settlement.LabelCap} ({(band.Destroyed ? "gone" : band.phase.ToString())})");
                return null;
            }
            return band;
        }

        /// <summary>The siege step's caravan goes, its band (if it made one) is disbanded with the strength back in FROM, and the besieged
        /// town's food is as it was before the camp.</summary>
        private static void CleanUpSiege()
        {
            try
            {
                if (siegeCaravan != null)
                {
                    Find.WorldSelector.ClearSelection();
                    RoadChecks.DisposeCaravan(siegeCaravan);
                }
                if (siegeBand != null && !siegeBand.Destroyed)
                {
                    siegeBand.Disband();
                    if (siegeFrom != null) siegeFrom.garrison += SiegeStrength;
                }
                if (siegeFood.HasValue)
                {
                    (CompSettlementLife town, float food) = siegeFood.Value;
                    int index = LWDefOf.LW_Food.index;
                    if (town.stock != null && index >= 0 && index < town.stock.Length) town.stock[index] = food;
                }
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour siege clean-up failed: {e}");
            }
            finally
            {
                siegeCaravan = null;
                siegeBand = null;
                siegeFrom = null;
                siegeFood = null;
                siegeTown = null;
            }
        }

        /// <summary>The hold steps' loose ends: the dialog and the assault map (if the tab step never ran), the made-up war, the old
        /// masters' relation, time as it was.</summary>
        private static void CleanUpHold()
        {
            try
            {
                Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), doCloseSound: false);
                if (holdAssault != null)
                {
                    holdAssault.town.GetComponent<CompSettlementLife>().mapGarrison = -1f; // a fixture raid: no aftermath charge on the
                    // fixture town
                    TributaryChecks.Leave(holdAssault);
                    holdAssault = null;
                    Find.TickManager.CurTimeSpeed = holdSpeed;
                }
                if (holdWar != null)
                {
                    Diplomacy.EndWar(holdWar, null);
                    holdWar = null;
                }
                if (holdRelation.HasValue && Find.FactionManager.AllFactionsListForReading.Exists(f => f.loadID == holdRelation.Value.factionId))
                {
                    (int factionId, FactionRelationKind kind, int goodwill) = holdRelation.Value;
                    Faction old = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == factionId);
                    // As the tests put a relation back: both sides' goodwill and kind, each side told of its kind changing, no letter.
                    Faction player = Faction.OfPlayer;
                    FactionRelation ab = old.RelationWith(player), ba = player.RelationWith(old);
                    FactionRelationKind wasA = ab.kind, wasB = ba.kind;
                    ab.baseGoodwill = ba.baseGoodwill = goodwill;
                    ab.kind = ba.kind = kind;
                    if (wasA != kind) old.Notify_RelationKindChanged(player, wasA, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
                    if (wasB != kind) player.Notify_RelationKindChanged(old, wasB, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
                }
                holdRelation = null;
                holdTown = null;
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour hold clean-up failed: {e}");
            }
        }

        /// <summary>Every dialog and float menu the order steps open goes (letter dialogs subclass Dialog_NodeTree, so
        /// TryRemove(typeof) would miss them), and the made-up Rim War, its letter and the save's acknowledgment go back.</summary>
        private static void CleanUpConflict()
        {
            if (!IncompatibleMods.TestActive.Remove("rimwar")) return;
            CloseDialogs();
            Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), doCloseSound: false);
            if (conflictLetter != null)
            {
                if (Find.LetterStack.LettersListForReading.Contains(conflictLetter)) Find.LetterStack.RemoveLetter(conflictLetter);
                Find.Archive.Remove(conflictLetter);
                conflictLetter = null;
            }
            if (LivingWorldComponent.Instance != null) LivingWorldComponent.Instance.conflictAck = conflictLetterWas;
            IncompatibleMods.Invalidate();
        }

        private static void CloseDialogs()
        {
            for (Window w = Find.WindowStack.WindowOfType<FloatMenu>(); w != null; w = Find.WindowStack.WindowOfType<FloatMenu>()) Find.WindowStack.TryRemove(w, doCloseSound: false);
            for (Window w = Find.WindowStack.WindowOfType<Dialog_NodeTree>(); w != null; w = Find.WindowStack.WindowOfType<Dialog_NodeTree>()) Find.WindowStack.TryRemove(w, doCloseSound: false);
            for (Window w = Find.WindowStack.WindowOfType<Dialog_MessageBox>(); w != null; w = Find.WindowStack.WindowOfType<Dialog_MessageBox>()) Find.WindowStack.TryRemove(w, doCloseSound: false);
        }

        /// <summary>The order steps' loose ends, taken back at the start of town-healthy and at the end of the tour.</summary>
        private static void CleanUpOrderSteps()
        {
            CloseDialogs();
            CleanUpMatters();
            CleanUpHostage();
            CleanUpArrival();
            CleanUpRequestQuest();
            CleanUpVisit(ref commission);
            CleanUpVisit(ref purchase);
            CleanUpAid();
            CleanUpAbroad();
            CleanUpBounty();
            CleanUpWarDead();
        }

        // ---- The comms console: military aid and requested traders ----

        private static DiaOption OptionLike(DiaNode root, string label) =>
            root.options.FirstOrDefault(o => BridgeChecks.AidRig.TextOf(o).StartsWith(label, System.StringComparison.Ordinal));

        /// <summary>The faction's own dialog as the console opens it (radio mode), over the colony map.</summary>
        private static Dialog_Negotiation OpenComms(BridgeChecks.AidRig r, DiaNode root)
        {
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryHideWorld();
            var window = new Dialog_Negotiation(r.N, r.A, root, radioMode: true);
            Find.WindowStack.Add(window);
            return window;
        }

        /// <summary>The aid check's first case: an ally with two towns in reach, one sendable, so the option names the town that would send
        /// the fighters.</summary>
        private static void AidCall()
        {
            CloseDialogs(); // the road contract's offer (its record stays, for the open matters shot)
            CleanUpAid();
            Map home = Neighbourhood.Home;
            aidRig = home == null ? null : BridgeChecks.AidRig.Make(home);
            if (aidRig == null)
            {
                Log.Message($"[LivingWorld:ui] aid call: no ally with two towns in reach ({(home == null ? "no colony" : BridgeChecks.AidRig.WhyNot)}), step skipped");
                return;
            }
            aidRig.Garrisons(300f, 2000f);
            ShowAid(expectReady: true);
        }

        /// <summary>The same dialog with no town in reach: the option is greyed with the reason.</summary>
        private static void AidRefused()
        {
            CloseDialogs();
            if (aidRig == null) return;
            aidRig.Garrisons(400f, 400f);
            aidRig.SetReach(aidRig.d1 - 1f);
            ShowAid(expectReady: false);
        }

        private static void ShowAid(bool expectReady)
        {
            string label = "RequestMilitaryAid".Translate(-Faction.OfPlayer.CalculateAdjustedGoodwillChange(aidRig.A, -25)).Resolve();
            DiaNode root = FactionDialogMaker.FactionDialogFor(aidRig.N, aidRig.A);
            DiaOption option = OptionLike(root, label);
            OpenComms(aidRig, root);
            MilitaryAid.AidPlan plan = MilitaryAid.Plan(aidRig.A, aidRig.map);
            Log.Message($"[LivingWorld:ui] aid {(expectReady ? "call" : "refused")}: {aidRig.A.Name}, plan {plan.state} from {plan.source?.Label ?? "nowhere"}; option: " +
                        (option == null ? "missing" : option.disabled ? "disabled (" + option.disabledReason + ")" : BridgeChecks.AidRig.TextOf(option)));
            if (option == null || option.disabled == expectReady || plan.state != (expectReady ? AidState.Ready : AidState.Refused))
                Log.Error($"[LivingWorld] ui tour: the aid option of {aidRig.A.Name} is {(option == null ? "missing" : option.disabled ? "disabled" : "enabled")} with the plan {plan.state}, expected {(expectReady ? "an enabled option naming the town" : "a refusal")}");
        }

        /// <summary>The picker of the Request trader option, as a player gets to it: the option, the kinds node, one kind's list of towns
        /// that could send the caravan.</summary>
        private static void RequestTrader()
        {
            CloseDialogs();
            CleanUpAid();
            Map home = Neighbourhood.Home;
            traderRig = home == null ? null : BridgeChecks.TraderRig(home);
            if (traderRig == null)
            {
                Log.Message($"[LivingWorld:ui] request trader: no ally with two towns that can send a caravan ({(home == null ? "no colony" : BridgeChecks.AidRig.WhyNot)}), step skipped");
                return;
            }
            RequestedTraders.LastKindNode = null;
            DiaNode root = FactionDialogMaker.FactionDialogFor(traderRig.N, traderRig.A);
            DiaOption option = OptionLike(root, "RequestTrader".Translate(-Faction.OfPlayer.CalculateAdjustedGoodwillChange(traderRig.A, -15)).Resolve());
            List<DiaOption> kinds = option == null || option.disabled || option.link == null ? new List<DiaOption>() : BridgeChecks.KindsWithTowns(option.link);
            if (kinds.Count == 0)
            {
                Log.Error($"[LivingWorld] ui tour: the Request trader option of {traderRig.A.Name} is {(option == null ? "missing" : option.disabled ? "disabled: " + option.disabledReason : "without a choice of town")}");
                return;
            }
            Dialog_Negotiation window = OpenComms(traderRig, root);
            window.GotoNode(kinds[0].link);
            Log.Message($"[LivingWorld:ui] request trader: {traderRig.A.Name}, {BridgeChecks.AidRig.TextOf(kinds[0])}: {string.Join(" | ", kinds[0].link.options.Where(o => o.action != null).Select(BridgeChecks.AidRig.TextOf))}");
        }

        /// <summary>The comms steps' dialogs and rigs: the rigs put the factions' relations, towns, tuning and cooldowns back.</summary>
        private static void CleanUpAid()
        {
            if (aidRig == null && traderRig == null) return;
            CloseDialogs();
            foreach (BridgeChecks.AidRig r in new[] { aidRig, traderRig })
            {
                try
                {
                    r?.Dispose();
                }
                catch (System.Exception e)
                {
                    Log.Error($"[LivingWorld] ui tour aid clean-up failed: {e}");
                }
            }
            aidRig = traderRig = null;
        }

        // ---- A visiting merchant: purchase orders and commissions ----

        /// <summary>A merchant of a town of the world, made up for a shot: the town's market and the faction's relation and treasury as
        /// they were are put back by <see cref="End"/>.</summary>
        private sealed class TourVisit
        {
            public CompSettlementLife life;
            public FactionState fs;
            public Figure figure;
            public Caravan caravan;
            public readonly List<System.Action> undo = new List<System.Action>();
            public Settlement Town => life.Settlement;
            public Map Home;

            public void End()
            {
                try
                {
                    Find.Selector.ClearSelection();
                    if (caravan != null)
                    {
                        Find.WorldSelector.ClearSelection();
                        RoadChecks.DisposeCaravan(caravan);
                        caravan = null;
                    }
                    if (figure != null)
                    {
                        figure.ClearCommission(); // no refund: the made-up order never took silver from the treasury
                        LivingWorldComponent.Instance.figures.Remove(figure);
                        Figures.ResetCache();
                        Pawn p = figure.pawn;
                        if (p != null && !p.Discarded)
                        {
                            if (p.Spawned) p.DeSpawn();
                            if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
                            Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                        }
                        figure = null;
                    }
                }
                catch (System.Exception e)
                {
                    Log.Error($"[LivingWorld] ui tour merchant clean-up failed: {e}");
                }
                for (int i = undo.Count - 1; i >= 0; i--) undo[i]();
                undo.Clear();
            }
        }

        private static void CleanUpVisit(ref TourVisit visit)
        {
            visit?.End();
            visit = null;
        }

        /// <summary>A merchant (figure, not on map) of the nearest town having none, reachable, not hostile when an unhostile one exists;
        /// the town is <paramref name="prepare"/>d with its market snapshotted; null if none or registering would prune one.</summary>
        private static TourVisit MakeVisit(Map home, System.Func<CompSettlementLife, bool> prepare)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!LivingWorldMod.Settings.figures || comp.figures.Count >= Figures.MaxFigures) return null;
            IEnumerable<(FactionState fs, CompSettlementLife life)> towns = comp.factionStates
                .Where(x => x.faction != null && !x.faction.defeated && !x.faction.def.permanentEnemy && FactionState.IsSimulated(x.faction))
                .SelectMany(x => x.settlements.Where(s => s.Active && s.Settlement.Faction == x.faction && s.Settlement.Spawned && Figures.FindFor(s.Settlement.ID, FigureRole.Merchant) == null
                                                          && Find.WorldReachability.CanReach(home.Tile, s.Settlement.Tile)).Select(s => (fs: x, life: s)))
                .OrderBy(t => t.fs.faction.HostileTo(Faction.OfPlayer) ? 1 : 0).ThenBy(t => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.life.Settlement.Tile)).ToList();
            foreach ((FactionState fs, CompSettlementLife life) in towns)
            {
                if (life.consumptionPerCapita == null) SettlementEconomy.RecomputeProfile(life);
                var visit = new TourVisit { fs = fs, life = life, Home = home };
                visit.undo.Add(CommissionChecks.Relax(fs.faction));
                var snap = new CommissionChecks.MarketSnap(life);
                float treasury = fs.treasury;
                visit.undo.Add(() =>
                {
                    snap.Restore();
                    fs.treasury = treasury;
                });
                if (!prepare(life))
                {
                    visit.End();
                    continue;
                }
                Pawn p = TestPeople.New(fs.faction.RandomPawnKind(), fs.faction);
                Find.WorldPawns.PassToWorld(p);
                visit.figure = p.Faction == fs.faction ? Figures.Register(p, FigureRole.Merchant, life.Settlement) : null;
                if (visit.figure == null)
                {
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                    visit.End();
                    continue;
                }
                return visit;
            }
            return null;
        }

        /// <summary>The merchant walks onto the colony map (not through the entry that tells their order: the shot is about the
        /// window).</summary>
        private static void PutOnMap(TourVisit visit)
        {
            Pawn p = visit.figure.pawn;
            if (p.Spawned) return;
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(visit.Home.Center, visit.Home, 8), visit.Home);
        }

        /// <summary>Stock for three orders over the reserve of every commodity the town could make for an order (so every option of the
        /// menu is a quote); false when it makes none.</summary>
        private static bool MakeSurplus(CompSettlementLife life)
        {
            TechLevel tech = PurchaseOrders.TechOf(life.Settlement.Faction);
            bool any = false;
            foreach (CommodityDef c in PurchaseOrders.Orderable)
            {
                float was = life.stock[c.index];
                life.stock[c.index] = 1e6f;
                PurchaseQuote q = PurchaseOrders.Quote(life, c, tech);
                life.stock[c.index] = was;
                if (!q.Ok) continue;
                life.stock[c.index] = 1.2f * life.TargetStock(c) + 3f * q.units;
                any = true;
            }
            return any;
        }

        /// <summary>The visiting merchant selected on the colony map, and the menu that "Order goods" opens in their orders menu (the options are
        /// the quotes, or why not).</summary>
        private static void PurchaseMenu()
        {
            CloseDialogs();
            CleanUpAid();
            CleanUpVisit(ref purchase);
            Map home = Neighbourhood.Home;
            if (!PurchaseOrders.Active || home == null)
            {
                Log.Message("[LivingWorld:ui] purchase order: off or no colony, step skipped");
                return;
            }
            purchase = MakeVisit(home, MakeSurplus);
            if (purchase == null)
            {
                Log.Message("[LivingWorld:ui] purchase order: no town with a merchant to make and goods to sell, step skipped");
                return;
            }
            PutOnMap(purchase);
            Pawn p = purchase.figure.pawn;
            CameraJumper.TryHideWorld();
            CameraJumper.TryJumpAndSelect(p);
            Command_Action gizmo = PurchaseOrders.Gizmos(p).OfType<Command_Action>().FirstOrDefault();
            FloatMenuOption line = OpenOrdersMenu(purchase.figure, gizmo, "purchase order");
            CloseDialogs();
            line?.action();
            FloatMenu menu = Find.WindowStack.FloatMenu;
            if (menu != null) menu.vanishIfMouseDistant = false;
            List<FloatMenuOption> options = menu == null ? new List<FloatMenuOption>() : (List<FloatMenuOption>)FloatMenuOptionsField.GetValue(menu);
            Log.Message($"[LivingWorld:ui] purchase order: {purchase.figure.name} of {purchase.Town.LabelCap}, command {(gizmo == null ? "missing" : gizmo.Disabled ? "disabled: " + gizmo.disabledReason : "ready")}; menu: {string.Join(" | ", options.Select(o => o.Label))}");
            if (gizmo == null || gizmo.Disabled || !options.Any(o => !o.Disabled)) Log.Error($"[LivingWorld] ui tour: the purchase order command of {purchase.figure.name} is {(gizmo == null ? "missing" : gizmo.Disabled ? "disabled" : "ready")} and the menu has {options.Count(o => !o.Disabled)} quotes");
        }

        /// <summary>The first quote's confirmation (never confirmed: placing the order would take the goods from the town).</summary>
        private static void PurchaseConfirm()
        {
            orderTip = null;
            CloseDialogs();
            if (purchase == null) return;
            FloatMenuOption quote = PurchaseOrders.MenuOptions(purchase.figure, purchase.Home).FirstOrDefault(o => !o.Disabled);
            if (quote == null)
            {
                Log.Error("[LivingWorld] ui tour: no quote to confirm");
                return;
            }
            quote.action();
            Log.Message($"[LivingWorld:ui] purchase confirm: {quote.Label}, dialog open {Find.WindowStack.WindowOfType<Dialog_MessageBox>() != null}");
            CheckOrderConfirmation();
        }

        /// <summary>An open order of the merchant's: some goods the colony can make, at the price an offer would have asked, due in the
        /// usual time (no silver is set aside: <see cref="TourVisit.End"/> clears it without a refund).</summary>
        private static CommissionGood MakeOrder(Figure f)
        {
            CommissionGood good = Commodities.All.Where(c => !c.commissionGoods.NullOrEmpty()).SelectMany(c => c.commissionGoods).FirstOrDefault(g => g.thing != null);
            if (good == null) return null;
            f.commissionDef = good.thing;
            f.commissionCount = good.count;
            f.commissionPrice = Commissions.RoundPrice(good.thing.BaseMarketValue * good.count * Commissions.PriceFactor);
            f.commissionDue = Find.TickManager.TicksGame + GenDate.TicksPerDay * Commissions.DueDays;
            f.commissionId = LivingWorldComponent.Instance.NextId();
            return good;
        }

        /// <summary> A caravan of the colony at the merchant's town with the goods of their open order, selected, and the real "Hand over
        /// the order" command pressed (its confirmation opens; it is never confirmed, so no goods or silver move). </summary>
        private static void CommissionHandover()
        {
            CloseDialogs();
            CleanUpVisit(ref purchase);
            CleanUpVisit(ref commission);
            Map home = Neighbourhood.Home;
            commission = home == null ? null : MakeVisit(home, _ => true);
            CommissionGood good = commission == null ? null : MakeOrder(commission.figure);
            if (good == null)
            {
                Log.Message("[LivingWorld:ui] commission handover: no town with a merchant to make or no goods to ask for, step skipped");
                return;
            }
            commission.caravan = CommissionChecks.TownCaravan(commission.Town, (good.thing, good.count));
            if (commission.caravan == null)
            {
                Log.Message("[LivingWorld:ui] commission handover: no colonist to send, step skipped");
                return;
            }
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(commission.caravan);
            string label = "LW_Handover_Label".Translate().Resolve();
            Command_Action command = commission.life.GetCaravanGizmos(commission.caravan).OfType<Command_Action>().FirstOrDefault(c => c.defaultLabel != null && c.defaultLabel.StartsWith(label));
            if (command == null || command.Disabled)
            {
                Log.Error($"[LivingWorld] ui tour: the handover command at {commission.Town.LabelCap} is {(command == null ? "missing" : "disabled: " + command.disabledReason)}");
                return;
            }
            command.action();
            CheckOrderConfirmation();
            Log.Message($"[LivingWorld:ui] commission handover: {commission.figure.name} of {commission.Town.LabelCap} wants {good.count} {good.thing.label} for {commission.figure.commissionPrice}, dialog open {Find.WindowStack.WindowOfType<Dialog_MessageBox>() != null}");
            if (Find.WindowStack.WindowOfType<Dialog_MessageBox>() == null) Log.Error("[LivingWorld] ui tour: the handover confirmation did not open");
        }

        // ---- A trade request at a short town ----

        /// <summary>The vanilla trade request quest made the way the quest checks make it, at a town made short of one thing the colony
        /// could be asked for; it is never accepted.</summary>
        private static void TradeRequestQuest()
        {
            CloseDialogs();
            CleanUpVisit(ref commission);
            CleanUpRequestQuest();
            Map home = Neighbourhood.Home;
            QuestScriptDef script = DefDatabase<QuestScriptDef>.GetNamedSilentFail("TradeRequest");
            if (!TradeRequests.Active || home == null || script == null)
            {
                Log.Message("[LivingWorld:ui] trade request: off, no colony or no script, step skipped");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Settlement town = comp.activeSettlements.Select(l => l.Settlement)
                .Where(s => s.Spawned && s.GetComponent<TradeRequestComp>() != null && !s.Faction.def.permanentEnemy && TradeRequests.Feasible(home.Tile, s))
                .OrderBy(s => s.Faction.HostileTo(Faction.OfPlayer) ? 1 : 0).ThenBy(s => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile)).FirstOrDefault();
            CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
            if (life == null)
            {
                Log.Message("[LivingWorld:ui] trade request: no town a request could be made at, step skipped");
                return;
            }
            // The town and the faction's standing as they were, and the quest tags of every settlement (the quest tags the one it names).
            var snap = new CommissionChecks.MarketSnap(life);
            requestUndo.Add(snap.Restore);
            requestUndo.Add(CommissionChecks.Relax(town.Faction));
            foreach (Settlement s in Find.WorldObjects.SettlementBases)
            {
                List<string> tags = s.questTags?.ToList();
                Settlement settlement = s;
                requestUndo.Add(() => settlement.questTags = tags);
                if (s == town || s.GetComponent<TradeRequestComp>() is not TradeRequestComp busy) continue;
                int was = busy.expiration;
                busy.expiration = Find.TickManager.TicksGame + 1000;
                requestUndo.Add(() => busy.expiration = was);
            }
            // Every commodity at ease but one: no stock, no imports and no output of it.
            life.importsDaily = new float[Commodities.Count];
            foreach (CommodityDef c in Commodities.All)
            {
                life.importsDaily[c.index] = 10f * life.DailyConsumption(c);
                if (c.index < life.stock.Length) life.stock[c.index] = 4f * life.TargetStock(c);
            }
            CommodityDef lacking = TradeRequests.Requestable.FirstOrDefault(c => life.DailyConsumption(c) > 0f);
            if (lacking == null)
            {
                Log.Message($"[LivingWorld:ui] trade request: {town.LabelCap} consumes nothing a request could ask for, step skipped");
                CleanUpRequestQuest();
                return;
            }
            life.stock[lacking.index] = 0f;
            life.importsDaily[lacking.index] = 0f;
            if (life.producedDaily != null && lacking.index < life.producedDaily.Length) life.producedDaily[lacking.index] = 0f;
            if (life.productionPerCapita != null && lacking.index < life.productionPerCapita.Length) life.productionPerCapita[lacking.index] = 0f;
            var slate = new Slate();
            slate.Set("map", home);
            if (!script.root.TestRun(slate.DeepCopy()))
            {
                Log.Message($"[LivingWorld:ui] trade request: the script does not run at {town.LabelCap} (short of {lacking.defName}), step skipped");
                CleanUpRequestQuest();
                return;
            }
            requestLetters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            requestQuest = QuestUtility.GenerateQuestAndMakeAvailable(script, slate);
            QuestPart_InitiateTradeRequest part = requestQuest?.PartsListForReading.OfType<QuestPart_InitiateTradeRequest>().FirstOrDefault();
            if (part == null)
            {
                Log.Error("[LivingWorld] ui tour: the TradeRequest quest has no trade request part");
                CleanUpRequestQuest();
                return;
            }
            QuestUtility.SendLetterQuestAvailable(requestQuest);
            Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Quests, playSound: false);
            (MainButtonDefOf.Quests.TabWindow as MainTabWindow_Quests)?.Select(requestQuest);
            Log.Message($"[LivingWorld:ui] trade request: {part.requestedCount} {part.requestedThingDef?.label} at {part.settlement?.LabelCap} (short town {town.LabelCap} of {lacking.defName}), quest '{requestQuest.name}'");
            if (part.settlement != town) Log.Error($"[LivingWorld] ui tour: the trade request names {part.settlement?.LabelCap}, not the short town {town.LabelCap}");
        }

        /// <summary>The trade request step's quest, its letters, and the town's market, tags and the others' requests as they
        /// were.</summary>
        private static void CleanUpRequestQuest()
        {
            if (requestQuest == null && requestUndo.Count == 0) return;
            try
            {
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                if (requestQuest != null)
                {
                    if (requestQuest.State == QuestState.Ongoing) requestQuest.End(QuestEndOutcome.Unknown, sendLetter: false, playSound: false);
                    requestQuest.CleanupQuestParts();
                    Find.QuestManager.Remove(requestQuest);
                }
                foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => requestLetters != null && !requestLetters.Contains(l)).ToList())
                {
                    Find.LetterStack.RemoveLetter(l);
                    Find.Archive.Remove(l);
                }
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour trade request clean-up failed: {e}");
            }
            finally
            {
                for (int i = requestUndo.Count - 1; i >= 0; i--) requestUndo[i]();
                requestUndo.Clear();
                requestQuest = null;
                requestLetters = null;
            }
        }

        // ---- A captured warlord: the offer letter ----

        /// <summary>A warlord of a hostile faction taken captive by the colony as the game does it and the real offer made: its letter
        /// opens over the colony map; the record, figure and pawn go again by <see cref="CleanUpHostage"/> .</summary>
        private static void HostageLetter()
        {
            CloseDialogs();
            CleanUpVisit(ref commission);
            CleanUpRequestQuest(); // the quests tab of the step before closes with it
            CleanUpHostage();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            if (!Hostages.Active || home == null || comp.figures.Count >= Figures.MaxFigures)
            {
                Log.Message("[LivingWorld:ui] hostage letter: hostages are off, no colony or the figure list is full (registering would prune a real figure), step skipped");
                return;
            }
            Settlement town = null;
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (!f.HostileTo(Faction.OfPlayer) || !Diplomacy.Diplomatic(f) || !FactionState.IsSimulated(f) || PlayerDiplomacy.PeaceCapped(f)) continue;
                town = comp.activeSettlements.Select(l => l.Settlement).FirstOrDefault(s => s.Faction == f && Figures.FindFor(s.ID, FigureRole.Warlord) == null);
                if (town != null) break;
            }
            if (town == null)
            {
                Log.Message("[LivingWorld:ui] hostage letter: no hostile faction with goodwill to give and a town without a warlord, step skipped");
                return;
            }
            Faction foe = town.Faction;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(foe.RandomPawnKind(), foe, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                fixedBiologicalAge: 40f, fixedChronologicalAge: 40f));
            Find.WorldPawns.PassToWorld(pawn);
            Figure warlord = pawn.Faction == foe ? Figures.Register(pawn, FigureRole.Warlord, town) : null;
            if (warlord == null)
            {
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                Log.Message("[LivingWorld:ui] hostage letter: the warlord could not be registered, step skipped");
                return;
            }
            hostagePawn = pawn;
            hostageFigure = warlord;
            FactionState fs = comp.StateFor(foe);
            hostageTreasury = (fs, fs.treasury);
            fs.treasury = Mathf.Max(fs.treasury, 5000f); // they can pay: both the silver and the peace are on offer
            Find.WorldPawns.RemovePawn(pawn);
            GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(home.Center, home, 10), home);
            pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            PrisonerRecord record = comp.prisoners.FirstOrDefault(r => r.pawn == pawn);
            Prisoners.TestOfferNow = true;
            try
            {
                Prisoners.DailyCheck(comp);
            }
            finally
            {
                Prisoners.TestOfferNow = false;
            }
            hostageLetter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Ransom>().FirstOrDefault(l => l.prisoner == pawn);
            Messages.Clear(); // the capture's message would hang over the letter
            CameraJumper.TryHideWorld();
            CameraJumper.TryJumpAndSelect(pawn);
            Log.Message($"[LivingWorld:ui] hostage letter: {pawn.LabelShort} of {town.LabelCap} ({foe.Name}), record {(record == null ? "missing" : record.lw_kind.ToString())}, counts {Hostages.CountingFor(foe)?.pawn == pawn}, " +
                        $"letter {(hostageLetter == null ? "missing" : $"'{hostageLetter.Label}' amount {hostageLetter.amount} peace {hostageLetter.peace}")}, inspect: {pawn.GetInspectString().Replace('\n', '/')}");
            if (record == null || hostageLetter == null || !hostageLetter.peace) Log.Error($"[LivingWorld] ui tour: the captured warlord of {town.LabelCap} has {(record == null ? "no record" : hostageLetter == null ? "no offer letter" : "an offer without peace")}");
            hostageLetter?.OpenLetter();
        }

        /// <summary>The captive's letter, record, figure and pawn go (the record without the ending a release would chronicle), and the
        /// faction's treasury is as it was.</summary>
        private static void CleanUpHostage()
        {
            if (hostagePawn == null) return;
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                CloseDialogs();
                Find.Selector.ClearSelection();
                if (hostageLetter != null)
                {
                    if (Find.LetterStack.LettersListForReading.Contains(hostageLetter)) Find.LetterStack.RemoveLetter(hostageLetter);
                    Find.Archive.Remove(hostageLetter);
                }
                comp.prisoners.RemoveAll(r => r.pawn == hostagePawn);
                if (hostageFigure != null) comp.figures.Remove(hostageFigure);
                Figures.ResetCache();
                if (!hostagePawn.Discarded)
                {
                    if (hostagePawn.Spawned) hostagePawn.DeSpawn();
                    if (!Find.WorldPawns.Contains(hostagePawn)) Find.WorldPawns.PassToWorld(hostagePawn);
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(hostagePawn);
                }
                if (hostageTreasury.HasValue) hostageTreasury.Value.fs.treasury = hostageTreasury.Value.treasury;
                Messages.Clear(); // the capture's message would hang over the next shot
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour hostage clean-up failed: {e}");
            }
            finally
            {
                hostagePawn = null;
                hostageFigure = null;
                hostageLetter = null;
                hostageTreasury = null;
            }
        }

        // ---- A merchant party waiting at the colony's door: the prompt ----

        /// <summary>Merchants of one faction reach the colony while its enemies are on the map: the real arrival gate holds them and the
        /// wait-or-send-home letter opens; <see cref="CleanUpArrival"/> takes the party and relations back.</summary>
        private static void ArrivalHoldLetter()
        {
            CloseDialogs();
            CleanUpHostage();
            CleanUpArrival();
            Map home = Neighbourhood.Home;
            if (home == null || !ArrivalHolds.Active || !Bridge.TraderWorkerSwapped)
            {
                Log.Message("[LivingWorld:ui] arrival hold: no colony, holds off or the trader worker not swapped, step skipped");
                return;
            }
            arrivalLetter = BridgeChecks.ArrivalTourFixture(home, out arrivalCleanUp, out string why);
            if (arrivalLetter == null)
            {
                Log.Message($"[LivingWorld:ui] arrival hold: {why}, step skipped");
                return;
            }
            Messages.Clear();
            CameraJumper.TryHideWorld();
            CameraJumper.TryJump(new GlobalTargetInfo(home.Center, home));
            Log.Message($"[LivingWorld:ui] arrival hold: '{arrivalLetter.Label}', options: {string.Join(" / ", arrivalLetter.Choices.Select(BridgeChecks.AidRig.TextOf))}");
            arrivalLetter.OpenLetter();
        }

        // ---- Colonists abroad: the menu and the call home ----

        // What the two steps made of the world (put back by CleanUpAbroad): relations they set, the colonist, their root, the band, the
        // letter.
        private static readonly List<(FactionRelation relation, int goodwill, FactionRelationKind kind)> abroadRelations = new List<(FactionRelation, int, FactionRelationKind)>();
        private static Pawn abroadPawn;
        private static PawnRoot abroadRoot;
        private static WorldParty abroadBand;
        private static ChoiceLetter_CallHome abroadLetter;
        private static bool abroadTouched;

        /// <summary>Sets the stance of a faction towards the colony and another faction, remembering what it was (<see
        /// cref="CleanUpAbroad"/>).</summary>
        private static void AbroadStance(Faction f, Faction enemy)
        {
            void Set(FactionRelation rel, int goodwill, FactionRelationKind kind)
            {
                abroadRelations.Add((rel, rel.baseGoodwill, rel.kind));
                rel.baseGoodwill = goodwill;
                rel.kind = kind;
            }
            Set(f.RelationWith(Faction.OfPlayer), 60, FactionRelationKind.Neutral);
            Set(Faction.OfPlayer.RelationWith(f), 60, FactionRelationKind.Neutral);
            if (enemy == null) return;
            Set(f.RelationWith(enemy), -100, FactionRelationKind.Hostile);
            Set(enemy.RelationWith(f), -100, FactionRelationKind.Hostile);
        }

        /// <summary>The town nearest the colony of a faction that can still learn an age (and, with <paramref name="enemy"/>, has another
        /// faction with a town to be at war with).</summary>
        private static CompSettlementLife AbroadTown(Map home, out Faction enemy, bool needEnemy)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            enemy = null;
            foreach (CompSettlementLife s in comp.activeSettlements.OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Settlement.Tile)))
            {
                Faction f = s.Settlement.Faction;
                if (!s.Active || f == null || f.IsPlayer || f.defeated || !f.HasGoodwill || f.def.permanentEnemy || !KnowHow.Teachable(comp.StateFor(f))
                    || s.Settlement.Tile.Layer != home.Tile.Layer || !Find.WorldReachability.CanReach(home.Tile, s.Settlement.Tile)) continue;
                if (!needEnemy) return s;
                enemy = comp.factionStates.FirstOrDefault(o => o.faction != f && o.faction != null && !o.faction.IsPlayer && FactionState.IsSimulated(o.faction) && o.settlements.Any(t => t.Active))?.faction;
                if (enemy != null) return s;
            }
            return null;
        }

        /// <summary>A town of a faction that knows less than the colony (the colony's age is set one above), selected, with the gizmo's
        /// menu open.</summary>
        private static void AbroadMenu()
        {
            CloseDialogs();
            CleanUpAbroad();
            Map home = Neighbourhood.Home;
            CompSettlementLife life = home == null || !Abroad.Active ? null : AbroadTown(home, out _, needEnemy: false);
            if (life == null)
            {
                Log.Error("[LivingWorld] ui tour: abroad menu: no colony, colonists abroad off, or no town of a faction that can learn (the tour makes its own stance and colonist, so this is a failure, not a skip)");
                return;
            }
            Settlement town = life.Settlement;
            abroadTouched = true;
            AbroadStance(town.Faction, null);
            Abroad.TestColonyTech = (TechLevel)System.Math.Min((int)KnowHow.Effective(town.Faction) + 1, (int)TechLevel.Archotech);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJump(town.Tile);
            Find.WorldSelector.Select(town, playSound: false);
            Command_Action gizmo = Abroad.Gizmos(life).OfType<Command_Action>().FirstOrDefault();
            AbroadOffer offer = Abroad.Offer(town);
            List<FloatMenuOption> options = Abroad.MenuOptions(town);
            Log.Message($"[LivingWorld:ui] abroad menu: {town.LabelCap}, {offer.kind}, {options.Count} options, first '{options.FirstOrDefault()?.Label ?? "-"}'");
            if (gizmo == null || gizmo.Disabled) Log.Error($"[LivingWorld] ui tour: the abroad gizmo of {town.LabelCap} is {(gizmo == null ? "missing" : "disabled: " + gizmo.disabledReason)}");
            else gizmo.action();
        }

        /// <summary>A colonist who grew up in a friendly town, a hostile band launched at it, and the letter that asks whether to let them
        /// go, open over the colony map.</summary>
        private static void CallHomeLetter()
        {
            CloseDialogs();
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            CleanUpAbroad();
            Map home = Neighbourhood.Home;
            Faction foe = null;
            CompSettlementLife life = home == null || !Abroad.Active ? null : AbroadTown(home, out foe, needEnemy: true);
            Settlement from = foe == null ? null : LivingWorldComponent.Instance.StateFor(foe).settlements.FirstOrDefault(t => t.Active)?.Settlement;
            if (life == null || from == null)
            {
                Log.Error("[LivingWorld] ui tour: call home: no colony, colonists abroad off, or no friendly town and a faction to threaten it (the tour makes its own stance and colonist, so this is a failure, not a skip)");
                return;
            }
            Settlement town = life.Settlement;
            abroadTouched = true;
            AbroadStance(town.Faction, foe);
            foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, town.Faction);
            for (int i = 0; i < 40 && abroadPawn == null; i++)
            {
                Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                if (p.skills == null || p.needs?.mood == null || p.WorkTagIsDisabled(WorkTags.Violent) || p.skills.GetSkill(SkillDefOf.Shooting).TotallyDisabled)
                {
                    p.Discard(silentlyRemoveReferences: true);
                    continue;
                }
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(home.Center, home, 10), home);
                if (!Abroad.CanSend(p, true))
                {
                    p.DeSpawn();
                    p.Discard(silentlyRemoveReferences: true);
                    continue;
                }
                abroadPawn = p;
            }
            if (abroadPawn == null)
            {
                Log.Error("[LivingWorld] ui tour: call home: no colonist who can fight could be made (the tour makes its own stance and colonist, so this is a failure, not a skip)");
                return;
            }
            abroadPawn.skills.GetSkill(SkillDefOf.Shooting).Level = System.Math.Max(abroadPawn.skills.GetSkill(SkillDefOf.Shooting).Level, 10);
            abroadRoot = new PawnRoot { pawn = abroadPawn, settlementId = town.ID, settlementName = town.Label, factionId = town.Faction.loadID };
            LivingWorldComponent.Instance.roots.Add(abroadRoot);
            Abroad.TestAlwaysInTime = true;
            abroadBand = WorldParty.Launch(LWPartyDefOf.LW_WarBand, foe, from, town);
            abroadBand.strength = 150f;
            Abroad.Notify_Threat(abroadBand, life);
            abroadLetter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_CallHome>().FirstOrDefault(l => l.pawn == abroadPawn);
            Messages.Clear();
            CameraJumper.TryHideWorld();
            CameraJumper.TryJumpAndSelect(abroadPawn);
            Log.Message($"[LivingWorld:ui] call home: {abroadPawn.LabelShort} of {town.LabelCap}, letter {(abroadLetter == null ? "missing" : "'" + abroadLetter.Label + "'")}, go {(abroadLetter == null ? "-" : Abroad.CannotGo(abroadLetter) ?? "enabled")}");
            if (abroadLetter == null) Log.Error($"[LivingWorld] ui tour: no call home letter for {abroadPawn.LabelShort} of {town.LabelCap}");
            else abroadLetter.OpenLetter();
        }

        /// <summary>The letter (answered first: no resentment), the band, the colonist and their root, and the relations and test switches
        /// the two steps set go.</summary>
        private static void CleanUpAbroad()
        {
            if (!abroadTouched) return;
            try
            {
                CloseDialogs();
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                Find.Selector.ClearSelection();
                Find.WorldSelector.ClearSelection();
                if (abroadLetter != null)
                {
                    abroadLetter.answered = true;
                    if (Find.LetterStack.LettersListForReading.Contains(abroadLetter)) Find.LetterStack.RemoveLetter(abroadLetter);
                    Find.Archive.Remove(abroadLetter);
                }
                if (abroadBand != null && !abroadBand.Destroyed) abroadBand.Disband();
                if (abroadRoot != null) LivingWorldComponent.Instance.roots.Remove(abroadRoot);
                if (abroadPawn != null && !abroadPawn.Discarded)
                {
                    if (abroadPawn.Spawned) abroadPawn.DeSpawn();
                    if (!Find.WorldPawns.Contains(abroadPawn)) Find.WorldPawns.PassToWorld(abroadPawn);
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(abroadPawn);
                }
                foreach ((FactionRelation relation, int goodwill, FactionRelationKind kind) r in abroadRelations.AsEnumerable().Reverse())
                {
                    r.relation.baseGoodwill = r.goodwill;
                    r.relation.kind = r.kind;
                }
                foreach (Map m in Find.Maps)
                    foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                        if (!f.IsPlayer) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, f);
                Abroad.TestAlwaysInTime = false;
                Abroad.TestColonyTech = null;
                Messages.Clear();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour abroad clean-up failed: {e}");
            }
            finally
            {
                abroadRelations.Clear();
                abroadPawn = null;
                abroadRoot = null;
                abroadBand = null;
                abroadLetter = null;
                abroadTouched = false;
            }
        }

        // ---- Bounties: the letter ----

        // What the step made of the world (put back by CleanUpBounty): the relations it set, the war record it made, the warlord and their
        // pawn, the band, the bounties it posted.
        private static readonly List<(FactionRelation relation, int goodwill, FactionRelationKind kind)> bountyRelations = new List<(FactionRelation, int, FactionRelationKind)>();
        private static War bountyWar;
        private static Figure bountyFigure;
        private static WorldParty bountyBand;
        private static List<Bounty> bountiesBefore;
        private static bool bountyTouched;
        // The knobs the step set so the daily check finds its warlord (put back by CleanUpBounty, as the b-cases' fixture does): the range
        // and the chance, the poster's treasury, the town's garrison, the gap's clock.
        private static float bountyRangeBefore, bountyChanceBefore, bountyTreasuryBefore, bountyGarrisonBefore;
        private static int bountyLastBefore;
        private static FactionState bountyPosterState;
        private static CompSettlementLife bountyTown;

        /// <summary>A hostile faction's town with no warlord, a friendly faction at war with it (made-up if need be), renowned warlord for
        /// the town with its own band, and the daily check posting the price: the letter open over the world map, band selected.</summary>
        private static void BountyLetter()
        {
            CloseDialogs();
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            CleanUpAbroad();
            CleanUpBounty();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            if (comp == null || home == null || !Bounties.Active)
            {
                Log.Message("[LivingWorld:ui] bounty letter: no colony, or bounties off, step skipped");
                return;
            }
            CompSettlementLife Town(Faction fac, System.Func<CompSettlementLife, bool> also) =>
                comp.StateFor(fac).settlements.Where(l => l.Active && l.Settlement.Faction == fac && l.Settlement.Tile.Layer == home.Tile.Layer && Find.WorldReachability.CanReach(home.Tile, l.Settlement.Tile) && also(l))
                    .OrderBy(l => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, l.Settlement.Tile)).FirstOrDefault();
            Faction f = null, p = null;
            CompSettlementLife tl = null, ul = null;
            foreach (Faction cand in Find.FactionManager.AllFactionsListForReading.Where(a => FactionState.IsSimulated(a) && !a.defeated && !a.def.permanentEnemy && comp.StateFor(a) != null))
            {
                tl = Town(cand, l => !comp.figures.Any(g => g.homeId == l.Settlement.ID && g.role == FigureRole.Warlord));
                if (tl == null) continue;
                p = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(o => o != cand && FactionState.IsSimulated(o) && o.HasGoodwill && Diplomacy.Diplomatic(o) && !Tributaries.IsClient(o) && comp.StateFor(o) != null && Town(o, _ => true) != null
                    && !comp.bounties.Any(b => b.posterId == o.loadID));
                if (p == null) continue;
                f = cand;
                ul = Town(p, _ => true);
                break;
            }
            if (f == null || p == null || ul == null)
            {
                Log.Message("[LivingWorld:ui] bounty letter: no hostile-able faction with a town without a warlord and a friend to pay, step skipped");
                return;
            }
            bountyTouched = true;
            bountiesBefore = comp.bounties.ToList();
            // As the b-cases' fixture (BFixture): a range that reaches the towns, no chance roll of its own accord, a poster rich enough
            // for the least reward, the gap passed.
            LivingWorldTuningDef tuning = Tuning.T;
            bountyRangeBefore = tuning.bountyRange;
            bountyChanceBefore = tuning.bountyChancePerDay;
            tuning.bountyRange = 1000f;
            tuning.bountyChancePerDay = 0f;
            bountyPosterState = comp.StateFor(p);
            bountyTreasuryBefore = bountyPosterState.treasury;
            bountyPosterState.treasury = System.Math.Max(bountyTreasuryBefore, 20000f);
            bountyLastBefore = comp.lastBountyTick;
            comp.lastBountyTick = FactionState.Never;
            bountyTown = tl;
            bountyGarrisonBefore = tl.garrison;
            void Set(FactionRelation rel, int goodwill, FactionRelationKind kind)
            {
                bountyRelations.Add((rel, rel.baseGoodwill, rel.kind));
                rel.baseGoodwill = goodwill;
                rel.kind = kind;
            }
            Set(f.RelationWith(Faction.OfPlayer), -100, FactionRelationKind.Hostile);
            Set(Faction.OfPlayer.RelationWith(f), -100, FactionRelationKind.Hostile);
            Set(p.RelationWith(Faction.OfPlayer), 60, FactionRelationKind.Neutral);
            Set(Faction.OfPlayer.RelationWith(p), 60, FactionRelationKind.Neutral);
            Set(p.RelationWith(f), -100, FactionRelationKind.Hostile);
            Set(f.RelationWith(p), -100, FactionRelationKind.Hostile);
            foreach (Map m in Find.Maps)
                foreach (Faction changed in new[] { f, p }) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, changed);
            if (Diplomacy.ActiveWar(comp, p, f) == null)
            {
                bountyWar = new War { id = comp.NextId(), factionA = p.loadID, factionB = f.loadID, nameA = p.Name, nameB = f.Name, startTicks = Find.TickManager.TicksGame };
                comp.wars.Add(bountyWar);
            }
            Settlement town = tl.Settlement;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                fixedBiologicalAge: 40f, fixedChronologicalAge: 40f));
            Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            bountyFigure = Figures.Register(pawn, FigureRole.Warlord, town);
            if (bountyFigure == null)
            {
                Log.Error("[LivingWorld] ui tour: bounty letter: the warlord could not be registered (notable people off?)");
                return;
            }
            bountyFigure.visits = Careers.DreadRaids;
            tl.garrison = System.Math.Max(tl.garrison, 400f + Tuning.T.warlordMinPoints);
            bountyBand = Military.LaunchBand(comp, comp.StateFor(f), tl, ul, Mathf.Max(120f, Tuning.T.warlordMinPoints), withRider: true).party;
            if (bountyBand == null || !Riders.Riding(bountyFigure))
            {
                Log.Error($"[LivingWorld] ui tour: bounty letter: no band with the warlord as its rider (band {bountyBand != null})");
                return;
            }
            Bounties.TestPostNow = true;
            Bounties.DailyCheck(comp);
            Bounties.TestPostNow = false;
            Bounty b = Bounties.For(bountyFigure);
            if (b == null)
            {
                // Another warlord ranked first (or the daily check found none): the price on this one is posted as the daily check would
                // have, by the poster chosen above.
                int reward = Bounties.Reward(bountyFigure, p, home);
                if (reward <= 0) reward = Tuning.T.bountyMin;
                b = Bounties.Post(bountyFigure, p, reward);
                Log.Message($"[LivingWorld:ui] bounty letter: the daily check posted nothing on {bountyFigure.name}, posted directly ({reward} silver)");
            }
            ChoiceLetter letter = b == null ? null : Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().LastOrDefault(l => l.Label.Resolve().Contains(b.name));
            Messages.Clear();
            Find.Selector.ClearSelection();
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(bountyBand);
            if (b == null || letter == null)
            {
                Log.Error($"[LivingWorld] ui tour: no bounty letter for {bountyFigure.name} (bounty {(b == null ? "missing" : "posted")})");
                return;
            }
            Log.Message($"[LivingWorld:ui] bounty letter: {b.name} of {town.Label}, poster {b.posterName}, {b.reward} silver, band {bountyBand.Label}, inspect '{Riders.InspectLine(bountyBand)}'");
            letter.OpenLetter();
        }

        /// <summary>The letter (stack and archive), the bounties the step posted (refunded), the band, the warlord and their pawn, the
        /// made-up war and the relations the step set go.</summary>
        private static void CleanUpBounty()
        {
            if (!bountyTouched) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            try
            {
                CloseDialogs();
                Find.WorldSelector.ClearSelection();
                foreach (Bounty b in comp.bounties.Where(x => !bountiesBefore.Contains(x)).ToList()) Bounties.End(b, BountyEnd.Removal);
                // The refunds above went to the posters' treasuries; the poster of this step gets the silver it had.
                if (bountyPosterState != null) bountyPosterState.treasury = bountyTreasuryBefore;
                Tuning.T.bountyRange = bountyRangeBefore;
                Tuning.T.bountyChancePerDay = bountyChanceBefore;
                comp.lastBountyTick = bountyLastBefore;
                if (bountyTown != null) bountyTown.garrison = bountyGarrisonBefore;
                foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => l.Label.Resolve().Contains(bountyFigure?.name ?? "\0")).ToList())
                {
                    Find.LetterStack.RemoveLetter(l);
                    if (l is IArchivable a) Find.Archive.Remove(a);
                }
                if (bountyBand != null && !bountyBand.Destroyed) bountyBand.Disband();
                if (bountyFigure != null)
                {
                    comp.figures.Remove(bountyFigure);
                    if (bountyFigure.pawn != null && !bountyFigure.pawn.Discarded)
                    {
                        if (!Find.WorldPawns.Contains(bountyFigure.pawn)) Find.WorldPawns.PassToWorld(bountyFigure.pawn);
                        Find.WorldPawns.RemoveAndDiscardPawnViaGC(bountyFigure.pawn);
                    }
                    Figures.ResetCache();
                }
                if (bountyWar != null) comp.wars.Remove(bountyWar);
                foreach ((FactionRelation relation, int goodwill, FactionRelationKind kind) r in bountyRelations.AsEnumerable().Reverse())
                {
                    r.relation.baseGoodwill = r.goodwill;
                    r.relation.kind = r.kind;
                }
                foreach (Map m in Find.Maps)
                    foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                        if (!f.IsPlayer) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, f);
                Bounties.TestPostNow = false;
                Messages.Clear();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour bounty clean-up failed: {e}");
            }
            finally
            {
                bountyRelations.Clear();
                bountyWar = null;
                bountyFigure = null;
                bountyBand = null;
                bountiesBefore = null;
                bountyPosterState = null;
                bountyTown = null;
                bountyTouched = false;
            }
        }

        // ---- War dead: the command ----

        private static System.Action warDeadCleanup;

        /// <summary>Show the handover command on the hostile town's tile, with the identified body in the selected caravan.</summary>
        private static void WarDeadStep()
        {
            CleanUpBounty();
            CleanUpWarDead();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            if (comp == null || home == null || !WarDead.Active)
            {
                Log.Message("[LivingWorld:ui] war dead: no colony, or the part is off, step skipped");
                return;
            }
            CompSettlementLife life = comp.activeSettlements
                .Where(l => l.Settlement is { Spawned: true } s && s.Tile.Layer == home.Tile.Layer && s.Faction is { defeated: false } f
                    && FactionState.IsSimulated(f) && !f.def.permanentEnemy)
                .OrderBy(l => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, l.Settlement.Tile)).FirstOrDefault();
            if (life == null)
            {
                Log.Message("[LivingWorld:ui] war dead: no faction with a town, step skipped");
                return;
            }
            SetupWarDeadShot(comp, home, life);
        }

        private static void SetupWarDeadShot(LivingWorldComponent comp, Map home, CompSettlementLife life)
        {
            Settlement town = life.Settlement;
            Faction faction = town.Faction;
            FactionState state = comp.StateFor(faction);
            var grievances = state.grievances.Select(g => (g, g.amount, g.reason)).ToList();
            var relations = new[] { faction.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(faction) }
                .Select(r => (r, r.baseGoodwill, r.kind)).ToList();
            float garrison = life.garrison;
            Pawn leader = faction.leader;
            var deeds = comp.deeds.ToList();
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            TimeSpeed speed = Find.TickManager.CurTimeSpeed;
            bool armed = WarDead.Armed;
            IncidentContext context = Interception.LastContext;
            var lettersBefore = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            var archiveBefore = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            var windowsBefore = new HashSet<Window>(Find.WindowStack.Windows);
            var liveMessages = (List<Message>)AccessTools.Field(typeof(Messages), "liveMessages").GetValue(null);
            var messagesBefore = liveMessages.ToList();
            var letters = new List<Letter>();
            var archive = new List<IArchivable>();
            var pawns = new List<Pawn>();
            var figures = new List<Figure>();
            var requests = new List<WarDeadRecord>();
            Caravan caravan = null;

            warDeadCleanup = () =>
            {
                try
                {
                    foreach (WarDeadRecord r in requests) WarDead.End(r, WarDeadEnd.Removal);
                    if (caravan != null)
                    {
                        if (Find.WorldSelector.IsSelected(caravan)) Find.WorldSelector.Deselect(caravan);
                        RoadChecks.DisposeCaravan(caravan);
                    }
                    foreach (Letter letter in letters)
                        if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
                    foreach (IArchivable item in archive) Find.Archive.Remove(item);
                    foreach (Pawn p in pawns.Concat(figures.Select(f => f.pawn)).Distinct())
                    {
                        if (p == null || p.Discarded) continue;
                        if (p.Corpse is { Destroyed: false } body) body.Destroy();
                        if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                        else if (!p.Dead && !p.Destroyed) p.Destroy();
                    }
                }
                finally
                {
                    Figures.ResetCache();
                    state.grievances.Clear();
                    foreach (var (g, amount, reason) in grievances)
                    {
                        g.amount = amount;
                        g.reason = reason;
                        state.grievances.Add(g);
                    }
                    life.garrison = garrison;
                    faction.leader = leader;
                    comp.deeds.Clear();
                    comp.deeds.AddRange(deeds);
                    comp.chronicle.Restore(chronicle);
                    foreach (var (relation, goodwill, kind) in relations)
                    {
                        relation.baseGoodwill = goodwill;
                        relation.kind = kind;
                    }
                    foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, faction);
                    Find.TickManager.CurTimeSpeed = speed;
                }
            };

            Rand.PushState(0x57445549);
            try
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                WarDead.Armed = true;
                var worldFigures = comp.figures;
                var worldRequests = comp.warDead;
                var worldRevenge = comp.revenge;
                comp.figures = figures;
                comp.warDead = requests;
                comp.revenge = new List<PendingRevenge>();
                Figures.ResetCache();
                WarDeadRecord request;
                try
                {
                    foreach (var (relation, _, _) in relations)
                    {
                        relation.baseGoodwill = -100;
                        relation.kind = FactionRelationKind.Hostile;
                    }
                    foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, faction);
                    IntVec3 Cell() => CellFinder.TryFindRandomCellNear(home.Center, home, 12, c => c.Standable(home), out IntVec3 c) ? c : home.Center;
                    Pawn Generate(PawnKindDef kind, Faction f)
                    {
                        Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                            fixedBiologicalAge: 40f, fixedChronologicalAge: 40f));
                        pawns.Add(p);
                        return p;
                    }
                    Pawn colonist = Generate(PawnKindDefOf.Colonist, Faction.OfPlayer);
                    GenSpawn.Spawn(colonist, Cell(), home);
                    Pawn pawn = Generate(faction.RandomPawnKind(), faction);
                    pawn.equipment?.DestroyAllEquipment();
                    pawn.inventory?.DestroyAll();
                    if (Figures.Register(pawn, FigureRole.Warlord, town) == null) throw new System.InvalidOperationException("The warlord could not be registered.");
                    GenSpawn.Spawn(pawn, Cell(), home);
                    pawn.Kill(new DamageInfo(DamageDefOf.Cut, 999f, instigator: colonist));
                    WarDead.DailyCheck(comp);
                    request = WarDead.For(pawn);
                    if (request?.asked != true || WarDead.BodyOf(request) is not Corpse body) throw new System.InvalidOperationException("The kill left no request with an identified body.");
                    Pawn carrier = Generate(PawnKindDefOf.Colonist, Faction.OfPlayer);
                    caravan = RoadChecks.MakeCaravan(town.Tile, carrier);
                    if (body.Spawned) body.DeSpawn();
                    CaravanInventoryUtility.GiveThing(caravan, body);
                }
                finally
                {
                    comp.figures = worldFigures;
                    comp.warDead = worldRequests;
                    comp.warDead.AddRange(requests);
                    comp.revenge = worldRevenge;
                    WarDead.Armed = armed;
                    Interception.LastContext = context;
                    Figures.ResetCache();
                    letters.AddRange(Find.LetterStack.LettersListForReading.Where(l => !lettersBefore.Contains(l)));
                    archive.AddRange(Find.Archive.ArchivablesListForReading.Where(a => !archiveBefore.Contains(a)));
                    liveMessages.RemoveAll(m => !messagesBefore.Contains(m));
                    liveMessages.InsertRange(0, messagesBefore.Where(m => !liveMessages.Contains(m)).ToList());
                    foreach (Window w in Find.WindowStack.Windows.Where(w => !windowsBefore.Contains(w)).ToList())
                        Find.WindowStack.TryRemove(w, doCloseSound: false);
                }

                Find.Selector.ClearSelection();
                Find.WorldSelector.ClearSelection();
                CameraJumper.TryShowWorld();
                CameraJumper.TryJumpAndSelect(caravan);
                string label = "LW_WarDead_Label".Translate(request.name.Named("NAME")).Resolve();
                Command_Action command = caravan.GetGizmos().OfType<Command_Action>().SingleOrDefault(c => c.defaultLabel == label);
                if (command == null || command.Disabled)
                    throw new System.InvalidOperationException($"The handover command for {request.name} at {town.Label} is {command?.disabledReason ?? "missing"}.");
                Log.Message($"[LivingWorld:ui] war dead: {request.name} of {town.Label}, gizmo '{command.defaultLabel}' enabled {!command.Disabled}");
            }
            catch
            {
                CleanUpWarDead();
                throw;
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static void CleanUpWarDead()
        {
            if (warDeadCleanup == null) return;
            System.Action cleanup = warDeadCleanup;
            warDeadCleanup = null;
            Rand.PushState(0x5744434c);
            try
            {
                cleanup();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour war dead clean-up failed: {e}");
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>The held party, the enemies' lord and its people, the letter (stack and archive) and the relations the step set
        /// go.</summary>
        private static void CleanUpArrival()
        {
            if (arrivalCleanUp == null) return;
            try
            {
                CloseDialogs();
                arrivalCleanUp();
                Messages.Clear();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour arrival clean-up failed: {e}");
            }
            finally
            {
                arrivalCleanUp = null;
                arrivalLetter = null;
            }
        }

        // ---- The Region page's open matters ----

        /// <summary>The Region page with several rows: an aid request, a war request and a commission made up beside whatever the tour
        /// left; made before the page opens, which builds its rows then.</summary>
        private static void OpenMatters(MainButtonDef chronicle)
        {
            CleanUpCourier();
            CloseDialogs(); // the arrival letter's
            CleanUpBounty();
            CleanUpWarDead();
            CleanUpMatters();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            List<Settlement> towns = comp.activeSettlements.Select(l => l.Settlement)
                .OrderBy(s => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile)).Take(20).ToList();
            Settlement a = towns.FirstOrDefault(), b = a == null ? null : towns.FirstOrDefault(s => s.Faction != a.Faction);
            if (a != null && b != null)
            {
                mattersAid = new AidRequest
                {
                    id = comp.NextId(), settlementId = a.ID, settlementName = a.Label, commodity = Commodities.All[0], wanted = 300f, delivered = 100f,
                    deadlineTicks = Find.TickManager.TicksGame + 5 * GenDate.TicksPerDay,
                };
                comp.aidRequests.Add(mattersAid);
                mattersWar = Demands.AddWarRequest(a.Faction, b, 400, 2);
                mattersSeeded += 2;
            }
            mattersOrder = home == null ? null : MakeVisit(home, _ => true);
            if (mattersOrder != null && MakeOrder(mattersOrder.figure) != null) mattersSeeded++;
            else CleanUpVisit(ref mattersOrder);
            Find.WorldSelector.ClearSelection();
            Find.Selector.ClearSelection();
            // Time stands still while the page shows (the captive would otherwise try to escape and say so over it).
            mattersSpeed ??= Find.TickManager.CurTimeSpeed;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Messages.Clear();
            Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
            Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>()?.SelectPage(1);
            NoteMattersOpened();
            Log.Message($"[LivingWorld:ui] open matters: made up {mattersSeeded} (an aid request, a war request, a commission), road contract open {RoadContracts.OpenContract() != null}, hostage held {hostagePawn != null}");
        }

        private static void CleanUpMatters()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (mattersAid != null) comp.aidRequests.Remove(mattersAid);
            if (mattersWar != null) comp.warRequests.Remove(mattersWar);
            mattersAid = null;
            mattersWar = null;
            mattersSeeded = 0;
            CleanUpVisit(ref mattersOrder);
            if (mattersSpeed.HasValue) Find.TickManager.CurTimeSpeed = mattersSpeed.Value;
            mattersSpeed = null;
        }

        /// <summary>At the end the tour hands the world back: a town map still on screen goes, the colony's map is current again.</summary>
        private static void CleanUpTownShots()
        {
            try
            {
                TownShots.Clear();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour town shot clean-up failed: {e}");
            }
        }

        /// <summary>A heatmap on, centred on the colony, or the war fronts on, centred on something that shows them (see <see
        /// cref="WarShotTarget"/>), with how many towns are in each band (or the wars, fronts, battles and lines) logged.</summary>
        private static void OverlayShot(WorldOverlayMode mode, CommodityDef commodity)
        {
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            WorldOverlay.SetMode(mode, commodity);
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            Map home = Find.AnyPlayerHomeMap;
            if (mode == WorldOverlayMode.WarFronts)
            {
                // Wars, battles and marching bands are rarely near the colony: the shot centres on the nearest that has one, at the game's
                // playing zoom (close enough to see a front's band and a marker's halo, which expanded town icons afar would hide).
                PlanetTile at = WarShotTarget(home, out string why);
                if (at.Valid)
                {
                    Find.WorldCameraDriver.ResetAltitude();
                    CameraJumper.TryJump(at);
                }
                Log.Message($"[LivingWorld:ui] war shot centred on: {why}");
            }
            else if (mode == WorldOverlayMode.Trade)
            {
                PlanetTile at = TradeShotTarget(home, out string why);
                if (at.Valid)
                {
                    Find.WorldCameraDriver.ResetAltitude();
                    CameraJumper.TryJump(at);
                }
                Log.Message($"[LivingWorld:ui] trade shot centred on: {why}");
            }
            else if (home != null) CameraJumper.TryJump(home.Tile);
            // Regenerated now, so the towns' bands are worked out and can be logged (the layer would draw them on its next frame anyway).
            var tint = Find.WorldGrid.Surface.GetLayer<WorldDrawLayer_LWBorders>();
            if (mode != WorldOverlayMode.Trade) tint?.RegenerateNow(); // Trade routes draws no tint: a full rebuild is wasted
            if (mode == WorldOverlayMode.WarFronts) WarSummary(tint);
            else if (mode == WorldOverlayMode.Trade) TradeSummary();
            else Log.Message($"[LivingWorld:ui] overlay {WorldOverlay.ModeLabel(mode, commodity)}: usable={WorldOverlay.CannotUse(mode) == null} legend={OverlayLegend.SwatchCount(mode, commodity)} swatches, " +
                        $"bands: {WorldOverlay.HeatSummary() ?? "none"}, tint {tint?.LastVerts ?? 0} vertices full regen {tint?.LastFullRegenMs ?? 0d:F1} ms, legend box {OverlayLegend.BoxRect()}");
        }

        /// <summary>War fronts shot target: a border tile of two factions at war (nearest the newest battle marker, else the colony),
        /// else the newest marker, else a marching band with a line, else the colony; <paramref name="why"/> says which.</summary>
        private static PlanetTile WarShotTarget(Map home, out string why)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var battles = new List<ChronicleEntry>();
            WorldDrawLayer_LWOverlayMarks.ScanBattles(comp?.chronicle, surface, SimClock.TicksAbs, battles, out _, out _);
            // The shot is about the fronts first: the front tile nearest the newest battle marker (so the marker is in the frame when a
            // battle was fought on one), else the one nearest the colony. A marker alone is the fallback for a world with no front.
            ChronicleEntry newest = battles.Count > 0 ? battles[0] : null; // newest first
            TerritorySnapshot snap = Territory.Current;
            if (snap != null && Territory.Ready && WorldOverlay.WarCount > 0)
            {
                PlanetTile reference = newest != null ? newest.tile : home != null ? home.Tile : PlanetTile.Invalid;
                var neighbours = new List<PlanetTile>();
                PlanetTile best = PlanetTile.Invalid;
                float bestDistance = float.MaxValue;
                foreach (int t in snap.Claimed)
                {
                    int own = snap.FactionIdAt(t);
                    surface.GetTileNeighbors(t, neighbours);
                    bool front = false;
                    foreach (PlanetTile nb in neighbours)
                        if (WorldOverlay.AtWar(own, snap.FactionIdAt(nb.tileId))) front = true;
                    if (!front) continue;
                    float d = reference.Valid ? Find.WorldGrid.ApproxDistanceInTiles(reference, new PlanetTile(t, surface)) : 0f;
                    if (d >= bestDistance) continue;
                    bestDistance = d;
                    best = new PlanetTile(t, surface);
                    if (!reference.Valid) break;
                }
                if (best.Valid)
                {
                    why = $"a tile on the border of two factions at war (tile {best.tileId}, {WorldOverlay.WarCount} wars; " +
                          (newest != null ? $"{bestDistance:F1} tiles from the newest battle marker, {battles.Count} in the window)" : "no battle marker in the window)");
                    return best;
                }
            }
            if (newest != null)
            {
                WorldDrawLayer_LWOverlayMarks.TryKindOf(newest, out BattleKind kind);
                why = $"the newest battle marker ({kind}, {(SimClock.TicksAbs - newest.ticksAbs) / (float)GenDate.TicksPerDay:F1} days old, tile {newest.tile.tileId}; {battles.Count} in the window; no front found)";
                return newest.tile;
            }
            WorldParty band = WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_WarBand && x.phase == PartyPhase.Outbound && x.Spawned && x.Tile.Valid && x.Tile.Layer == surface
                                                                 && x.GoalTile.Valid && x.GoalTile.Layer == surface);
            if (band != null)
            {
                why = $"a marching war band (tile {band.Tile.tileId}, to tile {band.GoalTile.tileId})";
                return band.Tile;
            }
            why = home != null ? "the colony (no battle in the window, no front between factions at war, no war band marching)" : "nothing: no colony either";
            return home != null ? home.Tile : PlanetTile.Invalid;
        }

        /// <summary>Trade routes shot target: the colony when a drawn ribbon ends within <see cref="TradeShotTiles"/> tiles of it, else
        /// the town at the nearer ribbon end nearest the colony, else the colony; <paramref name="why"/> names it for the log.</summary>
        private static PlanetTile TradeShotTarget(Map home, out string why)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var pairs = new List<KeyValuePair<long, float>>();
            int n = WorldDrawLayer_LWOverlayMarks.PickPairs(LivingWorldComponent.Instance, surface, pairs);
            PlanetTile best = PlanetTile.Invalid;
            float bestDistance = float.MaxValue;
            if (n > 0 && home != null)
                foreach (KeyValuePair<long, float> kv in pairs)
                {
                    Roads.SplitKey(kv.Key, out int ida, out int idb);
                    foreach (int id in new[] { ida, idb })
                    {
                        if (!(LivingWorldComponent.WorldObjectById(id) is Settlement s)) continue;
                        float d = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
                        if (d >= bestDistance) continue;
                        bestDistance = d;
                        best = s.Tile;
                    }
                }
            if (home != null && best.Valid && bestDistance <= TradeShotTiles)
            {
                why = $"the colony ({n} ribbons drawn, the nearest ends {bestDistance:F1} tiles away)";
                return home.Tile;
            }
            if (best.Valid)
            {
                why = $"the town nearest the colony on a ribbon ({bestDistance:F1} tiles from the colony; {n} ribbons drawn)";
                return best;
            }
            why = home != null ? $"the colony (no ribbons: {(n == 0 ? "no pair has traffic yet" : "the colony is missing")})" : "nothing: no colony either";
            return home != null ? home.Tile : PlanetTile.Invalid;
        }

        /// <summary>What the trade routes shot should show: the ribbons by width band, the busiest pair's traffic, the merchants' lines and
        /// the legend.</summary>
        private static void TradeSummary()
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var marks = surface.GetLayer<WorldDrawLayer_LWOverlayMarks>();
            marks?.RegenerateNow();
            int segments = marks?.DrawLines(false, Tuning.T.overlayLineMaxSegments, LWPartyDefOf.LW_Merchants) ?? 0;
            int merchants = WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_Merchants && p.phase == PartyPhase.Outbound);
            RoadState st = LivingWorldComponent.Instance?.roadState;
            float most = 0f;
            if (st != null)
                foreach (float v in st.traffic.Values) most = Mathf.Max(most, v);
            string bands = marks == null ? "-" : $"thin {marks.WidthCounts[0]}, middle {marks.WidthCounts[1]}, wide {marks.WidthCounts[2]}";
            Log.Message($"[LivingWorld:ui] overlay {WorldOverlay.ModeLabel(WorldOverlayMode.Trade)}: usable={WorldOverlay.CannotUse(WorldOverlayMode.Trade) == null} legend={OverlayLegend.SwatchCount(WorldOverlayMode.Trade, null)} swatches, " +
                        $"{st?.traffic.Count ?? 0} pairs with traffic (busiest {most:F0}), {marks?.Pairs ?? 0} ribbons drawn ({bands}; {marks?.LastVerts ?? 0} vertices, regen {marks?.LastRegenMs ?? 0d:F2} ms), " +
                        $"{merchants} merchants marching, {segments} line segments, roads {(Roads.Active ? "on" : "off")}, legend box {OverlayLegend.BoxRect()}");
        }

        /// <summary>What the war fronts shot should show: the wars, the front bands the tint layer drew, the battle markers by kind and the
        /// war band lines (the party the tour showed earlier is a marching war band when there is one).</summary>
        private static void WarSummary(WorldDrawLayer_LWBorders tint)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var marks = surface.GetLayer<WorldDrawLayer_LWOverlayMarks>();
            marks?.RegenerateNow();
            int segments = marks?.DrawLines(false, Tuning.T.overlayLineMaxSegments) ?? 0;
            int bands = WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_WarBand && p.phase == PartyPhase.Outbound);
            string kinds = marks == null ? "-" : $"repelled {marks.KindCounts[(int)BattleKind.Repelled]}, plundered {marks.KindCounts[(int)BattleKind.Plundered]}, captured {marks.KindCounts[(int)BattleKind.Captured]}, razed {marks.KindCounts[(int)BattleKind.Razed]}";
            Log.Message($"[LivingWorld:ui] overlay {WorldOverlay.ModeLabel(WorldOverlayMode.WarFronts)}: usable={WorldOverlay.CannotUse(WorldOverlayMode.WarFronts) == null} legend={OverlayLegend.SwatchCount(WorldOverlayMode.WarFronts, null)} swatches, " +
                        $"{WorldOverlay.WarCount} wars, {tint?.LastWarEdges ?? 0} front edges on the tint layer ({tint?.LastVerts ?? 0} vertices, full regen {tint?.LastFullRegenMs ?? 0d:F1} ms, territory {(Territory.Ready ? "ready" : "off")}), " +
                        $"{marks?.Battles ?? 0} battle markers of the last {Tuning.T.overlayBattleDays} days ({kinds}), {bands} war bands marching, {segments} line segments, legend box {OverlayLegend.BoxRect()}");
        }

        /// <summary>Stone blocks for this many links, but no more than the colonists can carry; the temporary colonists' meals go, they
        /// only weigh the caravan down.</summary>
        private static void GiveBlocksForLinks(List<Pawn> pawns, int links)
        {
            foreach (Pawn p in pawns) p.inventory.innerContainer.ClearAndDestroyContents();
            int left = Tuning.T.roadStoneBlocksPerEdge * links;
            float mass = ThingDefOf.BlocksGranite.BaseMass;
            foreach (Pawn p in pawns)
            {
                int n = Mathf.Min(left, Mathf.FloorToInt(MassUtility.FreeSpace(p) / mass));
                if (n <= 0) continue;
                RoadChecks.Give(p, ThingDefOf.BlocksGranite, n);
                left -= n;
            }
        }

        /// <summary>A route out of the colony: to the nearest unjoined friendly town within <see cref="TownMaxLinks"/> links, else a bare
        /// stretch of <see cref="BareLinks"/> links away from the colony.</summary>
        private static List<int> RoadSite(PlanetLayer surface, Map home, out Settlement town)
        {
            town = null;
            var route = new List<int>();
            foreach (CompSettlementLife s in LivingWorldComponent.Instance.activeSettlements.OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Settlement.Tile)).Take(12))
            {
                Faction f = s.Settlement.Faction;
                if (!s.Active || f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy || Roads.Connected(home, s.Settlement)) continue;
                if (!Roads.PlanRoute(home.Tile, s.Settlement.Tile, TownMaxLinks, route, out RouteReject _)) continue;
                town = s.Settlement;
                return route;
            }
            route.Add(home.Tile.tileId);
            var around = new List<PlanetTile>();
            while (route.Count <= BareLinks)
            {
                int last = route[route.Count - 1], next = -1;
                float farthest = -1f;
                surface.GetTileNeighbors(last, around);
                foreach (PlanetTile n in around)
                {
                    if (route.Contains(n.tileId) || !Roads.Buildable(surface, last, n.tileId) || Roads.RoadBetween(last, n.tileId) != null) continue;
                    float away = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, n);
                    if (away <= farthest) continue;
                    farthest = away;
                    next = n.tileId;
                }
                if (next < 0) break;
                route.Add(next);
            }
            return route;
        }

        /// <summary>A road contract's offer: towns by the colony made candidates (busy, blocked, payer able to pay the real price at offer
        /// time), offered through the real step, letter opened over the world view, payer town selected; needs no colonists.</summary>
        private static void RoadContractShot()
        {
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            Find.WorldSelector.ClearSelection();
            if (!RoadContracts.Active || RoadContracts.OpenContract() != null)
            {
                Log.Message("[LivingWorld:ui] road contract: off or one already open, step skipped");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            RoadChecks.ContractFixture fx = RoadChecks.FindContractPair(comp, distinctFactions: true, avoidTiles: null);
            if (fx == null)
            {
                Log.Message("[LivingWorld:ui] road contract: no fixture pair, step skipped");
                return;
            }
            tourContract = new RoadChecks.ContractRig(fx, controlled: false);
            tourContract.Block();
            RoadContracts.TestRange = 1000f;
            RoadContracts.TestOnlyPair = fx.pair;
            Faction payer = fx.payer.Settlement.Faction;
            tourContract.SetTreasury(payer, Mathf.Max(comp.ExistingStateFor(payer)?.treasury ?? 0f, 100000f));
            RoadContract rc = RoadContracts.Offer(comp, fx.pair, Find.TickManager.TicksGame);
            tourContract.RestoreTreasuries(); // nothing is escrowed: the payer's own silver is back at once
            if (rc == null)
            {
                Log.Message("[LivingWorld:ui] road contract: offer refused");
                return;
            }
            CameraJumper.TryShowWorld();
            CameraJumper.TryJump(fx.payer.Settlement);
            Find.WorldSelector.Select(fx.payer.Settlement, playSound: false);
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_RoadContract>().FirstOrDefault(l => l.contractId == rc.id)?.OpenLetter();
            Log.Message($"[LivingWorld:ui] road contract: {rc.payerName} pays {rc.amount} for {rc.payerTownName}-{rc.otherTownName} ({rc.gapEdges} links), tab line: {RoadContracts.TabLine(fx.payer.Settlement) ?? "none"}");
        }

        /// <summary>The contract step's offer dialog is closed, the offer declined (its record stays as an ended contract), and the world
        /// is put back as the step found it.</summary>
        private static void CleanUpRoadContract()
        {
            if (tourContract == null) return;
            try
            {
                // The offer is a Dialog_NodeTreeWithFactionInfo: TryRemove(typeof(...)) matches the exact type only and would leave it open
                // over every shot after.
                Window offer = Find.WindowStack.WindowOfType<Dialog_NodeTree>();
                if (offer != null) Find.WindowStack.TryRemove(offer, doCloseSound: false);
                tourContract.Dispose();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour road contract clean-up failed: {e}");
            }
            finally
            {
                tourContract = null;
            }
        }

        /// <summary>At the end of the tour: the road steps' caravan and links are taken away again, the links back to what they
        /// were.</summary>
        private static void CleanUpRoads()
        {
            try
            {
                Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
                Find.WorldSelector.ClearSelection();
                RoadChecks.DisposeCaravan(roadCaravan);
                roadCaravan = null;
                for (int i = roadLinks.Count - 1; i >= 0; i--) Roads.RestoreLink(roadLinks[i].a, roadLinks[i].b, roadLinks[i].was);
                roadLinks.Clear();
            }
            catch (System.Exception e)
            {
                Log.Error($"[LivingWorld] ui tour road clean-up failed: {e}");
            }
        }

        private static bool Marching(WorldParty p)
        {
            PlanetTile goal = p.GoalTile;
            return p.Spawned && goal.Valid && goal != p.Tile;
        }

        private static float TilesToNearestSettlement(WorldParty p)
        {
            float best = float.MaxValue;
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s.Tile.Layer == p.Tile.Layer) best = Mathf.Min(best, Find.WorldGrid.ApproxDistanceInTiles(p.Tile, s.Tile));
            return best;
        }
    }
}
