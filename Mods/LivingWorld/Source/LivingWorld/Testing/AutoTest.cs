using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Unattended gameplay test: start the game with <c>-livingworld-test[=days]</c> (or env LIVINGWORLD_TEST=days) and
    /// optionally <c>-livingworld-plan=name</c>. From the main menu it starts a quick game (fixed seed, small map), runs the
    /// given number of days as fast as the machine allows, saves and reloads the game halfway (so every ExposeData is
    /// exercised), logs daily metrics (<c>[LivingWorld:metrics]</c>) and every letter, checks invariants, prints
    /// <c>[LivingWorld:test] PASS|FAIL</c> and quits.
    /// </summary>
    public static class AutoTest
    {
        private enum Phase { Off, WaitMenu, PreLanding, Starting, Settle, Running, ToMenu, Reloading, NextWorld, Done }

        private const string SaveName = "LivingWorldAutotest";

        private static volatile Phase phaseValue = Phase.Off;
        private static long phaseSinceMs;
        /// <summary>The run's phase; every change stamps the time, for the watchdog.</summary>
        private static Phase phase
        {
            get => phaseValue;
            set
            {
                phaseValue = value;
                Interlocked.Exchange(ref phaseSinceMs, watchClock.ElapsedMilliseconds);
            }
        }
        private static int days = 10;
        private static int settleFrames;
        private static int lastDay = -1;
        private static int lastHour = -1;
        private static int startTick;
        /// <summary>The game tick the run's own clock started at (the halfway save is at half of the run's days after it).</summary>
        internal static int StartTick => startTick;
        private static bool reloaded;
        /// <summary>Plan history-twice: the first world's history is done, and the same seed is generated again in this process.</summary>
        private static bool secondWorld;
        private static PlanetTile firstHistoryTile = PlanetTile.Invalid;
        private static float firstHistoryTemperature;
        private static bool startingTileLegal;
        private static readonly Stopwatch wall = new Stopwatch();
        public static int ErrorCount, UpstreamErrorCount;
        /// <summary>Upstream errors by reason (the narrow filters of <see cref="UpstreamReason"/>); <see cref="UpstreamErrorCount"/> stays the total of all upstream filters.</summary>
        internal static readonly Dictionary<string, int> UpstreamBy = new Dictionary<string, int>();
        /// <summary>The run has seen Combat Extended's texture readback fail ("CE headless texture readback"): no GPU, so CE's bounds cache stays empty. Set by the counting postfix, never reset; tests set and restore it.</summary>
        internal static volatile bool CeHeadless;
        /// <summary>Guards the counters, <see cref="UpstreamBy"/> and <see cref="FirstErrors"/>: Log.Error holds its own lock only in its body, and Combat Extended logs from pool threads.</summary>
        internal static readonly object CountLock = new object();

        /// <summary>
        /// Whether an error line is a known fault of another mod or of vanilla's start-up, by its text and the stack it was logged from: "vanilla start-up spouse check",
        /// "KCSG room generation", "vanilla projectile past the map edge", or null (ours until proven otherwise).
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex KcsgSpawnsDef =
            new System.Text.RegularExpressions.Regex(@"GenSpawn\.Spawn\(ThingDef[^\r\n]*\r?\n\s*at KCSG\.SymbolUtils\.Generate\(", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>BaseGen's "Error while resolving symbol" text for one of KCSG's symbols (the room generation, the settlement).</summary>
        internal static bool KcsgSymbolError(string text) => text.Contains("resolving symbol \"kcsg_");

        /// <summary>
        /// The null reference's top frame: Pawn.get_Dead (the fault itself), or Vehicle Framework's spawn prefix, which throws the same null reference when it runs first.
        /// A null reference from anywhere else under the spawn of a def is not this fault.
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex KcsgTopFrame =
            new System.Text.RegularExpressions.Regex(@"NullReferenceException[^\r\n]*\r?\n(\s*\[Ref [^\r\n]*\r?\n)?\s*at (Verse\.Pawn\.get_Dead\(\)|Vehicles\.Patch_Construction\.RegisterThingSpawned\()", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// A line naming us that this fault's text may carry: Harmony's patch list under a patched frame ("- PREFIX owner: target &lt;- patch") for one of our two KCSG hooks.
        /// A stack frame ("at LivingWorld.Patch_KcsgSettlement_Resolve.Prefix(...)") is never allowed: it would hide a fault in the hook itself.
        /// </summary>
        private static bool HookPatchLine(string line)
        {
            string t = line.TrimStart();
            // The exact patch methods (both are prefixes): a longer name ("Patch_KcsgSettlement_ResolveOther") or another method of the class is not ours to allow.
            return t.StartsWith("- PREFIX ", StringComparison.Ordinal)
                && (t.Contains(" LivingWorld.Patch_KcsgSettlement_Resolve:Prefix(") || t.Contains(" LivingWorld.Patch_KcsgGenStep_ScatterAt:Prefix("));
        }

        private static bool OursBesidesKcsgHooks(string text) =>
            text.Split('\n').Any(l => !HookPatchLine(l) && l.IndexOf("livingworld", StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>
        /// The only frames of ours the start-up spouse check's stack may hold: the counting postfix that reads the stack, and the harness chain that starts the game
        /// (Root.Update postfix → AutoTest.Update → AutoTest.StartGame). Any other frame of ours (a gameplay patch under the divorce or the tale) would make the error ours.
        /// </summary>
        private static readonly string[] StartupOwnFrames =
        {
            "LivingWorld.Testing.Patch_Log_Error_Count.Postfix(", "LivingWorld.Testing.AutoTest.StartGame(", "LivingWorld.Testing.AutoTest.Update(", "LivingWorld.Testing.Patch_Root_Update_AutoTest.Postfix(",
        };

        /// <summary>Frames only ("at ..."): Environment.StackTrace also prints Harmony's patch list under a patched frame ("- PREFIX UrekD.LivingWorld: ..."), which names patches that ran beside it, not frames in it.</summary>
        private static bool OnlyOwnFrames(string stack, string[] allowed) =>
            stack.Split('\n').Select(l => l.TrimStart()).Where(l => l.StartsWith("at ", StringComparison.Ordinal))
                .All(l => l.IndexOf("livingworld", StringComparison.OrdinalIgnoreCase) < 0 || allowed.Any(f => l.Contains(f)));

        private static bool OnlyStartupOwnFrames(string stack) => OnlyOwnFrames(stack, StartupOwnFrames);

        /// <summary>
        /// The only frames of ours a projectile's map-edge fault may sit under: the counting postfix and the harness's tick driver (TickFrame → the game's tick → the tick lists →
        /// Projectile.TickInterval, none of it ours). Any other frame of ours (a gameplay patch or system anywhere in the stack) would make the error ours.
        /// </summary>
        private static readonly string[] TickOwnFrames =
        {
            "LivingWorld.Testing.Patch_Log_Error_Count.Postfix(", "LivingWorld.Testing.AutoTest.TickFrame(", "LivingWorld.Testing.AutoTest.Update(", "LivingWorld.Testing.Patch_Root_Update_AutoTest.Postfix(",
        };

        // Vanilla 1.7, Projectile.TickInterval: a projectile that flew past the map edge is given the cell it is over (out of bounds) as its Position, and Destroy()ed. The position setter
        // registers it in the ThingGrid, which warns "tried to register out of bounds ... Destroying." and destroys it itself; that destroy de-registers a thing that was never
        // registered (error), asks the region grid for the cell (error), and the setter then reads the map the destroy cleared (null reference, "Exception ticking <Bullet>").
        // Any shot that misses toward an edge in a fight can do it; nothing of ours touches projectiles or the thing grid.
        private static readonly System.Text.RegularExpressions.Regex DeregisterOutOfBounds =
            new System.Text.RegularExpressions.Regex(@"^\S+ tried to de-register out of bounds at \(-?\d+, -?\d+, -?\d+\)$", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex RegionOutOfBounds =
            new System.Text.RegularExpressions.Regex(@"^Tried to get valid region out of bounds at \(-?\d+, -?\d+, -?\d+\)$", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex ProjectileSetPositionNull =
            new System.Text.RegularExpressions.Regex(@"^Exception ticking \S+: System\.NullReferenceException[^\r\n]*\r?\n(\s*\[Ref [^\r\n]*\r?\n)?\s*at Verse\.Thing\.set_Position\(IntVec3 value\)\r?\n\s*at Verse\.Projectile\.TickInterval\(", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>An error text of the projectile edge fault's three kinds (the stack is read after this, by <see cref="UpstreamReason"/>).</summary>
        internal static bool ProjectileEdgeText(string text) =>
            DeregisterOutOfBounds.IsMatch(text) || RegionOutOfBounds.IsMatch(text) || ProjectileSetPositionNull.IsMatch(text);

        /// <summary>The two errors logged below the destroy: Projectile.TickInterval → Thing.set_Position → ThingGrid.Register, in that order (top frame first in the stack).</summary>
        private static bool UnderProjectileRegister(string stack)
        {
            int register = stack.IndexOf("Verse.ThingGrid.Register(", StringComparison.Ordinal);
            int setter = register < 0 ? -1 : stack.IndexOf("Verse.Thing.set_Position(", register, StringComparison.Ordinal);
            return setter >= 0 && stack.IndexOf("Verse.Projectile.TickInterval(", setter, StringComparison.Ordinal) >= 0;
        }

        // Combat Extended (specs/compat-wave-d.md, decision 1) without a GPU: every texture readback fails, its bounds cache stays empty, and each BoundMap(graphic) throws
        // "Texture '<x>' was not cached". Vanilla's catchers (ParallelForEach at start-up on pool threads, the think tree's job package, a bullet's tick) log it, so the text names
        // them. Nothing of ours may be in the text but the postfix line our own Feuds patch adds under a patched frame; the stack is read per catcher.
        internal const string CeReadbackReason = "CE headless texture readback", CeBoundsReason = "CE bounds cache (headless)", KcsgRoadReason = "KCSG link road (too few doors)";

        private static readonly System.Text.RegularExpressions.Regex CeReadbackText =
            new System.Text.RegularExpressions.Regex(@"^Combat Extended :: AsyncGPUReadback failed for [^\r\n]+$", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex CeNotCached =
            new System.Text.RegularExpressions.Regex(@"System\.Exception: Combat Extended :: Texture '[^'\r\n]*' was not cached\.", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex CeCatcherParallel =
            new System.Text.RegularExpressions.Regex(@"^Error in ParallelForEach\(\): System\.Exception: ", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex CeCatcherJob =
            new System.Text.RegularExpressions.Regex(@"^Exception in Verse\.AI\.ThinkNode_Priority TryIssueJobPackage: System\.Exception: BoundMap\(,\)", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex CeCatcherTick =
            new System.Text.RegularExpressions.Regex(@"^Exception ticking \S+ \(at \(-?\d+, -?\d+, -?\d+\)\): System\.Exception: BoundMap\(,\)", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>A text the Combat Extended filters may judge (the counting postfix reads the stack only for these).</summary>
        internal static bool CeText(string text) =>
            text.StartsWith("Combat Extended :: AsyncGPUReadback failed", StringComparison.Ordinal) || text.Contains("System.Exception: BoundMap(,)");

        private static IEnumerable<string> FrameLines(string stack) =>
            stack.Split('\n').Select(l => l.TrimStart()).Where(l => l.StartsWith("at ", StringComparison.Ordinal));

        private const string CountingPostfixFrame = "LivingWorld.Testing.Patch_Log_Error_Count.Postfix(";

        // Vehicle Framework logs a failed worker on the Unity thread. Check the original throw site
        // in the message as well as the logger's stack; the task wrapper alone can report any error.
        private static readonly System.Text.RegularExpressions.Regex VehiclePathTask =
            new System.Text.RegularExpressions.Regex(@"^Exception thrown executing task\.\r?\nSystem\.NullReferenceException:[^\r\n]*\r?\n(?:\[Ref [^\r\n]+\]\r?\n)?\s*at Vehicles\.World\.WorldVehiclePathGrid\.<RecalculateAllPathCostsAsync>b__\d+_\d+\(\)");

        internal static bool VehiclePathText(string text) => VehiclePathTask.IsMatch(text)
            && text.Contains("at CoreLib.Performance.TaskManager.<Run>g__ForgetAwaited|")
            && text.IndexOf("livingworld", StringComparison.OrdinalIgnoreCase) < 0;

        /// <summary>The counting postfix and the harness's tick driver (RunTicks included): the only frames of ours a bullet's tick may be logged under.</summary>
        private static readonly string[] CeTickOwnFrames = TickOwnFrames.Concat(new[] { "LivingWorld.Testing.AutoTest.RunTicks(" }).ToArray();

        /// <summary>Where the failed readback was requested: a BoundsInjector frame of its Inject closure above AsyncGPUReadback.Request, and no frame of ours but the counting postfix.</summary>
        private static bool CeReadbackStack(string stack)
        {
            if (stack == null || !OnlyOwnFrames(stack, new[] { CountingPostfixFrame })) return false;
            List<string> frames = FrameLines(stack).ToList();
            int inject = frames.FindIndex(l => l.Contains("CombatExtended.BoundsInjector") && l.Contains("<Inject>"));
            int request = frames.FindIndex(l => l.Contains("UnityEngine.Rendering.AsyncGPUReadback.Request("));
            return inject >= 0 && request > inject;
        }

        /// <summary>The innermost exception of a bounds failure: the last "---&gt; " line says the texture was not cached, and the next frame is BoundsInjector.ExtractBounds.</summary>
        private static bool CeInnermost(string text)
        {
            string[] lines = text.Split('\n');
            int last = Array.FindLastIndex(lines, l => l.TrimStart().StartsWith("--->", StringComparison.Ordinal));
            if (last < 0 || !CeNotCached.IsMatch(lines[last])) return false;
            string next = lines.Skip(last + 1).Select(l => l.TrimStart()).FirstOrDefault(l => l.StartsWith("at ", StringComparison.Ordinal));
            return next != null && next.StartsWith("at CombatExtended.BoundsInjector.ExtractBounds(", StringComparison.Ordinal);
        }

        /// <summary>A line naming us that Harmony prints under a patched frame ("- POSTFIX UrekD.LivingWorld: ..."): only a postfix is allowed (our Feuds postfix, on the job giver the failing call sits under).</summary>
        private static bool CePatchLine(string line) => line.TrimStart().StartsWith("- POSTFIX ", StringComparison.Ordinal);

        /// <summary>No frame of ours in the exception text ("at ..."), and no other line naming us that is not a postfix patch line.</summary>
        private static bool CeTextOursFree(string text)
        {
            foreach (string l in text.Split('\n'))
            {
                if (l.IndexOf("livingworld", StringComparison.OrdinalIgnoreCase) < 0) continue;
                bool frame = l.TrimStart().StartsWith("at ", StringComparison.Ordinal);
                if (!frame && !CePatchLine(l)) return false;
                if (frame) return false;
            }
            return true;
        }

        /// <summary>In a headless fight the wait job can hit the missing CE texture while choosing a target.
        /// Require that exact check and the game's job recovery caller, in addition to the CE cause and stack checks.</summary>
        private static bool CeWaitCombat(string text, string stack) =>
            text.StartsWith("Exception in JobDriver tick for pawn ", StringComparison.Ordinal)
            && text.Contains(" driver=JobDriver_Wait (toilIndex=0) driver.job=(Wait_Combat ")
            && FrameLines(text).Any(l => l.StartsWith("at Verse.AI.JobDriver_Wait.CheckForAutoAttack(", StringComparison.Ordinal))
            && stack != null && OnlyOwnFrames(stack, CeTickOwnFrames)
            && FrameLines(stack).Any(l => l.StartsWith("at Verse.AI.JobUtility.TryStartErrorRecoverJob(", StringComparison.Ordinal));

        /// <summary>One rule per catcher for the stack the error was logged from.</summary>
        private static bool CeCatcherStack(System.Text.RegularExpressions.Regex catcher, string stack)
        {
            if (stack == null) return false;
            if (catcher == CeCatcherParallel) return OnlyOwnFrames(stack, new[] { CountingPostfixFrame }); // a pool thread: nothing of ours
            if (catcher == CeCatcherTick) return OnlyOwnFrames(stack, CeTickOwnFrames);                    // the harness's tick driver only
            return true;                                                                                   // the job package: callers above the catch may be ours (UpstreamCaller names one)
        }

        /// <summary>The first frame of ours the error was logged under that is not the counting postfix or the harness's own chain (null when there is none).</summary>
        internal static string UpstreamCaller(string stack)
        {
            if (stack == null) return null;
            foreach (string l in FrameLines(stack))
            {
                if (!l.StartsWith("at LivingWorld.", StringComparison.Ordinal) || StartupOwnFrames.Concat(CeTickOwnFrames).Any(f => l.Contains(f))) continue;
                int paren = l.IndexOf('(');
                return paren < 0 ? l.Substring(3) : l.Substring(3, paren - 3);
            }
            return null;
        }

        /// <summary>
        /// KCSG's link road with fewer than three doors: <c>new Delaunay(doors)</c> allocates by the door count and overflows for one or two. The cause, the throw site and the caller are
        /// exact (the shape of <see cref="KcsgTopFrame"/>); no line of ours may be in the text, not even our two hooks' patch lines, as none sits on this path.
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex KcsgRoadOverflow =
            new System.Text.RegularExpressions.Regex(@"System\.OverflowException[^\r\n]*\r?\n(\s*\[Ref [^\r\n]*\r?\n)?\s*at KCSG\.SettlementGenUtils\.Delaunay\.\.ctor\([^\r\n]*\r?\n\s*at KCSG\.SymbolResolver_GenerateRoad\.Resolve\(", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>Text shapes of the prelanding transition faults (the stack is read only for these).</summary>
        internal static bool TransitionText(string text) =>
            ((text.StartsWith("Root level exception in Update()", StringComparison.Ordinal)
              || text.StartsWith("Root level exception in OnGUI()", StringComparison.Ordinal)
              || text.StartsWith("Exception in UIRootUpdate:", StringComparison.Ordinal)) && text.Contains("NullReferenceException"))
            || (text.StartsWith("Thing ", StringComparison.Ordinal) && text.Contains(" is associated with invalid map index", StringComparison.Ordinal))
            || text.StartsWith("System.InvalidOperationException: Sequence contains no elements", StringComparison.Ordinal);

        internal const string TransitionReasonText = "prelanding transition (the host's playing roots tick the map-less game)";

        /// <summary>The chain replaces the game under the host's persistent Root_Play/UIRoot_Play: they tick the
        /// map-less game until it exists; any Living World frame in the stack makes the fault ours.</summary>
        internal static string TransitionReason(string text, string stack)
        {
            if (!PreLandingChain.Active || stack == null || !TransitionText(text)) return null;
            if (text.StartsWith("Thing ", StringComparison.Ordinal) && !stack.Contains("at Verse.PawnTextureAtlas.GC(", StringComparison.Ordinal)) return null;
            if (text.StartsWith("System.InvalidOperationException: Sequence contains no elements", StringComparison.Ordinal) && !stack.Contains("at Verse.TickManager.DoSingleTick(", StringComparison.Ordinal)) return null;
            return OnlyOwnFrames(stack, new[] { CountingPostfixFrame }) ? TransitionReasonText : null;
        }

        internal static bool RitualNameText(string text) => text.StartsWith("Grammar unresolvable. Root 'r_ritualName'", StringComparison.Ordinal);

        internal const string RitualNameReasonText = "vanilla ritual name (this world's culture lacks the namer's concepts)";

        /// <summary>The failing frames are vanilla's own chain (PostOpen → GenerateClassicIdeo → AddPrecept →
        /// GenerateNewName → GenerateNameRaw); whoever opened the page sits below them and is irrelevant.</summary>
        internal static bool RitualNameReason(string stack) =>
            stack != null
            && stack.Contains("at RimWorld.Precept_Ritual.GenerateNameRaw(", StringComparison.Ordinal)
            && stack.Contains("at RimWorld.IdeoGenerator.GenerateClassicIdeo(", StringComparison.Ordinal)
            && stack.Contains("at RimWorld.Page_ChooseIdeoPreset.PostOpen(", StringComparison.Ordinal);

        /// <summary>Vanilla HediffSet.RemoveRoamMtb tests its cached value and then reads it; a pathfinding job loses the value in between when the main thread clears the cache.</summary>
        internal static bool RoamRaceText(string text) => text.StartsWith("Job ", StringComparison.Ordinal)
            && text.Contains("faulted with exception: System.InvalidOperationException: Nullable object must have a value.", StringComparison.Ordinal)
            && text.Contains("at Verse.HediffSet.get_RemoveRoamMtb()", StringComparison.Ordinal)
            && text.Contains("at Waylith.Jobs.WaylithJobRuntime.", StringComparison.Ordinal)
            && text.IndexOf("livingworld", StringComparison.OrdinalIgnoreCase) < 0;

        internal static string UpstreamReason(string text, string stack)
        {
            string transition = TransitionReason(text, stack);
            if (transition != null) return transition;
            if (RitualNameText(text) && RitualNameReason(stack)) return RitualNameReasonText;
            if (RoamRaceText(text)) return "vanilla roamer check in a pathfinding job";
            if (stack != null && VehiclePathText(text)
                && stack.Contains("at SmashTools.ProjectSetup+RimWorldLogger+")
                && stack.Contains("at CoreLib.Performance.UnityThread.Update()")
                && OnlyOwnFrames(stack, new[] { CountingPostfixFrame }))
                return "Vehicle Framework path grid";
            // Vanilla's game start: the start-up pawn's ideo forbids the spouse the scenario gave it, and the divorce records a tale before the game clock is set.
            // No frame of ours but the counting postfix and the harness's start may be in the stack: a gameplay patch of ours under the divorce would be a fault of ours.
            if (text.StartsWith("Accessing TicksAbs", StringComparison.Ordinal) && stack != null && stack.Contains("RimWorld.Scenario.PostIdeoChosen") && stack.Contains("SpouseRelationUtility.DoDivorce") && OnlyStartupOwnFrames(stack))
                return "vanilla start-up spouse check";
            // KCSG spawns a thing by def in a room layout (a pawn def, which has no pawn to spawn): the null reference is thrown below its own GenSpawn.Spawn(ThingDef) call, whichever
            // frame is on top (Pawn.get_Dead, or a prefix of another mod such as Vehicle Framework's), and BaseGen embeds the exception in the message. Nothing of ours may be in
            // it, not a frame and not a patch line.
            // The same fault surfaces through the settlement symbol too (its building placement generates the same layouts). Our own two KCSG hooks sit on that symbol's and the step's
            // stacks and so print as patch lines in every such text: those lines are ours by design; any other line of ours (a frame, another patch) is not allowed.
            if (KcsgSymbolError(text) && KcsgTopFrame.IsMatch(text) && KcsgSpawnsDef.IsMatch(text) && !OursBesidesKcsgHooks(text))
                return "KCSG room generation";
            // A projectile past the map edge (see ProjectileEdgeText): its two errors must be logged below Projectile.TickInterval's position change, its null reference names that
            // frame itself, and the stack must hold no frame of ours but the harness's tick driver. The text of the null reference is the exception's, with no frame of ours either.
            if (stack != null && ProjectileEdgeText(text) && OnlyOwnFrames(stack, TickOwnFrames) && text.IndexOf("livingworld", StringComparison.OrdinalIgnoreCase) < 0
                && (ProjectileSetPositionNull.IsMatch(text) || UnderProjectileRegister(stack)))
                return "vanilla projectile past the map edge";
            // Combat Extended with no GPU (the helpers above): the failed readback itself, then the bounds failures the catchers log once the run has seen one.
            if (CeReadbackText.IsMatch(text) && CeReadbackStack(stack))
                return CeReadbackReason;
            if (CeHeadless && text.Contains("System.Exception: BoundMap(,)") && CeInnermost(text) && CeTextOursFree(text))
            {
                System.Text.RegularExpressions.Regex catcher = new[] { CeCatcherParallel, CeCatcherJob, CeCatcherTick }.FirstOrDefault(c => c.IsMatch(text));
                if (catcher != null && CeCatcherStack(catcher, stack)) return CeBoundsReason;
                if (CeWaitCombat(text, stack)) return CeBoundsReason;
            }
            // KCSG's link road with fewer than three doors: text only, as the room generation's (no stack rule).
            if (text.StartsWith("Error while resolving symbol \"kcsg_generateroad\"", StringComparison.Ordinal) && KcsgRoadOverflow.IsMatch(text)
                && text.IndexOf("livingworld", StringComparison.OrdinalIgnoreCase) < 0)
                return KcsgRoadReason;
            return null;
        }
        public static readonly List<string> FirstErrors = new List<string>();

        // Watchdog: an unattended run must fail with a reason instead of idling until the harness timeout. While the run is ticking it
        // looks at two stamps the main thread writes: the last frame (Update ran) and the last game tick. In every other phase except
        // Off and Done (menu, start, reload: stuck scene changes) it limits the time spent in the phase.
        private const long NoFrameMs = 180_000, NoTickMs = 240_000, PhaseMs = 600_000, CaseMs = 600_000;
        private static readonly Stopwatch watchClock = Stopwatch.StartNew();
        private static long lastFrameMs, lastTickMs;
        private static volatile string activeCase;
        private static long caseSinceMs;
        private static int lastChunkDay = -1;
        // Fix round 3 04: the hold is verified from the first sample in both modes - the game clock must not move at
        // all while a history runs (no budget, no warn-only path); any TicksGame change fails the run.
        private static int chunkBaseTicks = -1;
        private static int chunkBeatCount;
        // Test-only: sample the clock without enforcing the pause (the panel-hold fixture proves the window's own hold).
        internal static bool ChunkBeatNoPauseEnforce;

        /// <summary>The chunked history pauses the game and advances between frames: keep the watchdog's tick stamp fresh
        /// while days actually advance (a stuck chunk loop must still trip it), and never tick through it.</summary>
        private static void ChunkBeat()
        {
            stage = "history-chunks";
            int day = WorldHistory.ProgressDays;
            if (day != lastChunkDay)
            {
                lastChunkDay = day;
                Interlocked.Exchange(ref lastTickMs, watchClock.ElapsedMilliseconds);
            }
            TickManager tm = Find.TickManager;
            if (tm == null) return; // a menu frame before the game: nothing to judge yet
            if (chunkBaseTicks < 0) chunkBaseTicks = tm.TicksGame;
            chunkBeatCount++;
            // Fix round 3 04: vanilla may not pass a tick Living World skips - any movement of the game clock while
            // the history runs means the clock was not held from the first slice, and the run fails at once.
            if (tm.TicksGame != chunkBaseTicks)
                Finish(false, $"TicksGame moved {chunkBaseTicks} -> {tm.TicksGame} while the history ran: the clock was not held from the first slice");
            // The fade may have ended: PlayerCanControl allows it now, so every beat re-pauses.
            if (!tm.Paused && !ChunkBeatNoPauseEnforce) tm.CurTimeSpeed = TimeSpeed.Paused;
        }

        /// <summary>Reports the verified hold of the history that just ended: one line per run, the frozen clock and the
        /// number of samples that saw it.</summary>
        private static void ChunkHistoryEnded()
        {
            if (lastChunkDay < 0) return;
            LWLog.Message($"[LivingWorld:test] history clock hold verified: TicksGame frozen at {chunkBaseTicks} across {chunkBeatCount} samples");
            lastChunkDay = -1;
            chunkBaseTicks = -1;
            chunkBeatCount = 0;
        }
        private static volatile string stage = "start";
        private static volatile int lastTickSeen;
        private static Timer watchdog;

        /// <summary>Dresses the wounds of the home's colonists: nobody plays the colony, so a scratch would bleed
        /// them to death. Names each one and what hurt them.</summary>
        internal static void TendColonists(Map home)
        {
            if (home == null) return;
            foreach (Pawn p in home.mapPawns.FreeColonistsSpawned.ToList())
            {
                if (!p.health.HasHediffsNeedingTend()) continue;
                float bleeding = p.health.hediffSet.BleedRateTotal;
                string wounds = string.Join(", ", p.health.hediffSet.hediffs.Where(h => h.TendableNow())
                    .Select(h => h.def.defName + (h.sourceLabel.NullOrEmpty() ? "" : $" by {h.sourceLabel}")));
                // Without medicine one call dresses one wound.
                for (int i = 0; i < 50 && p.health.HasHediffsNeedingTend(); i++) TendUtility.DoTend(null, p, null);
                Log.Message($"[LivingWorld:test] tended {p.LabelShort} (bleeding {bleeding:P0} a day, downed={p.Downed}): {wounds}");
            }
        }

        public static bool Active => phase != Phase.Off;
        /// <summary>Validated input to load from the main menu instead of starting a new game.</summary>
        internal static string LoadSaveName { get; private set; }
        internal static bool NamedHistory => Plan == "history-start" && LoadSaveName != null;
        /// <summary>Opt-in second load: a check class names a slot it saved in BeforeSave; the harness loads it after
        /// the first reload's hooks, runs <see cref="AfterSecondLoad" />, then loads the main save again. Null: off.</summary>
        internal static string SecondLoadName { get; set; }
        /// <summary>0: no second load, 1: the named slot loaded and its hooks ran, 2: the main save restored.</summary>
        private static int secondLoadStep;
        /// <summary>The run's length in days (the halfway save is at half of it).</summary>
        internal static int Days => days;
        /// <summary>Between the halfway save and the reload, or between the two worlds of history-twice: the old game is being torn down for the main menu.</summary>
        internal static bool TearingDown => phase is Phase.ToMenu or Phase.NextWorld;

        /// <summary>normal (default) | quiet (no extra checks) — plans add scenario setup and checks.</summary>
        public static string Plan = "normal";

        /// <summary>Systems register daily metric lines and end-of-run invariant checks here.</summary>
        public static readonly List<Func<string>> DailyMetrics = new List<Func<string>>();
        public static readonly List<Action> Hourly = new List<Action>();
        public static readonly List<Func<IEnumerable<string>>> Checks = new List<Func<IEnumerable<string>>>();
        /// <summary>Runs once the game is up, before the first tick (plan setup).</summary>
        public static readonly List<Action> OnBegin = new List<Action>();
        /// <summary>
        /// Runs when a new world's components are initialised, before the first tick (and so before the pre-landing history, which the first tick starts):
        /// what a test must set up for the world as it is generated. Not run for a loaded save.
        /// </summary>
        public static readonly List<Action<World>> OnWorldReady = new List<Action<World>>();
        /// <summary>Runs right before the halfway save, and once the reloaded game is up (round-trip checks).</summary>
        public static readonly List<Action> BeforeSave = new List<Action>();
        /// <summary>Runs after every <see cref="BeforeSave"/> hook and immediately before the serialize: the round-trip
        /// baseline hooks go here, so a fixture's own pre-save staging is part of the state being checked, not a false diff.</summary>
        public static readonly List<Action> BeforeSaveSerialize = new List<Action>();
        public static readonly List<Action> AfterReload = new List<Action>();
        /// <summary>Runs after the harness loads the opt-in <see cref="SecondLoadName"/> slot, before the main save
        /// loads again. Hooks that observe the second load register here; <see cref="AfterReload"/> stays one call per run.</summary>
        public static readonly List<Action> AfterSecondLoad = new List<Action>();

        /// <summary>
        /// A save finished loading (before any tick): the test keeps the game paused, so nothing moves between loading and
        /// the round-trip check (the loaded game otherwise runs a few ticks at the saved speed first).
        /// </summary>
        public static void Notify_Loaded()
        {
            if (Active && (reloaded || LoadSaveName != null)) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        }

        public static void Notify_WorldReady(World world)
        {
            if (!Active) return;
            foreach (Action<World> a in OnWorldReady) a(world);
        }

        public static void CheckCommandLine()
        {
            string arg = null;
            if (GenCommandLine.TryGetCommandLineArg("livingworld-test", out string v)) arg = v ?? "";
            else if (Environment.GetEnvironmentVariable("LIVINGWORLD_TEST") is { } env) arg = env;
            if (arg == null) return;
            if (int.TryParse(arg, out int d) && d > 0) days = d;
            if (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()) Plan = plan;
            else if (Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN") is { Length: > 0 } envPlan) Plan = envPlan;
            // GenCommandLine silently drops values containing '='. Preserve the entire name
            // and keep bare, empty or repeated options distinct from a fresh start.
            var saves = Environment.GetCommandLineArgs().Select(a => a.Split('=', 2))
                .Where(a => a[0].Equals("-livingworld-loadsave", StringComparison.OrdinalIgnoreCase) ||
                    a[0].Equals("livingworld-loadsave", StringComparison.OrdinalIgnoreCase))
                .Select(a => a.Length == 2 ? a[1] : "").ToArray();
            bool movementTour = Plan == "uitour" && GenCommandLine.TryGetCommandLineArg("livingworld-tour-focus", out string focus)
                && (focus is "movement-upgrade" or "movement-reopen" or "movement-prepared"
                    || focus == "audit-debug" && saves.Length != 0);
            bool oldCourier = Plan == "courier" && GenCommandLine.TryGetCommandLineArg("livingworld-courier", out string which) && which == "c09:old";
            bool historyLoad = Plan == "history-start" && saves.Length != 0;
            bool roundsLoad = Plan == "rounds" && saves.Length != 0;
            bool survivorsLoad = Plan == "survivors" && saves.Length != 0;
            bool mournersLoad = Plan == "mourners" && saves.Length != 0;
            if (movementTour || oldCourier || historyLoad || roundsLoad || survivorsLoad || mournersLoad || Plan == "reeveremoval" && saves.Length != 0
                || Plan is "upgrade" or "locality-census" or "reeve-census" or "splits-legacy" or "splits-removal")
            {
                if (saves.Length != 1 || string.IsNullOrWhiteSpace(saves[0])
                    || (historyLoad || Plan is "locality-census" or "reeve-census") && (saves[0].Equals(SaveName, StringComparison.OrdinalIgnoreCase) ||
                        System.IO.Path.GetFileName(saves[0]) != saves[0])
                    || !System.IO.File.Exists(GenFilePaths.FilePathForSavedGame(saves[0])))
                {
                    Finish(false, "Invalid -livingworld-loadsave or missing save file");
                    return;
                }
                LoadSaveName = saves[0];
            }
            if (movementTour)
            {
                ArmWatchdog();
                return;
            }
            // The plans were written for a young world of 2 years. LIVINGWORLD_HISTORY_YEARS=30 runs any of them in the world a player gets.
            if (LoadSaveName == null && LivingWorldMod.Stored.historyYears == LivingWorldSettings.DefaultHistoryYears) LivingWorldMod.Stored.historyYears = 2;
            if (Plan == "history") LivingWorldMod.Stored.historyYears = 10;
            if (Plan == "history-twice") LivingWorldMod.Stored.historyYears = 50; // long enough for rulers to die: in 10 years often none does
            if (Plan == "stress") LivingWorldMod.Stored.historyYears = 5;
            if (Plan == "landrecovers") LivingWorldMod.Stored.historyYears = 1; // a full planet: one year of history is enough, the checks step the years themselves
            if (Plan == "history-limit") LivingWorldMod.Stored.historyYears = 1;
            if (Plan == "deephistory") LivingWorldMod.Stored.historyYears = 3;
            // history-long: the long history of deep history P1 (300 years); LIVINGWORLD_HISTORY_YEARS sets another length for any plan (balance lines at 10, 100, 300 years).
            if (Plan == "history-long") LivingWorldMod.Stored.historyYears = 300;
            if (int.TryParse(Environment.GetEnvironmentVariable("LIVINGWORLD_HISTORY_YEARS"), out int historyYears) && historyYears >= 0)
                LivingWorldMod.Stored.historyYears = historyYears;
            // World traffic (specs/traffic.md §4): every plan runs with the pre-traffic behaviour (Normal, no NPC visits, no road bonus), so no other plan sees the new draws, parties or goodwill.
            // The plans `traffic` and `banditsaccept` (the camps' acceptance runs at the shipping default: Busy, visitors on), `war-focus` (the v0.5 5.2 census, which supplies its own
            // 30-day Busy/visitors config below, R9) and a run that sets LIVINGWORLD_TRAFFIC or LIVINGWORLD_NPCVISITORS (the census, the stress measurement) opt out. The history golden has nothing live to
            // change, so its pin is harmless there; it also shows that history is inert (TrafficFactor 1, bonus 0, no visits, `Send` instant).
            bool trafficRun = Plan is "locality-census" or "reeve-census" or "threats-census" or "coherence-census" || Plan == "courier-census" || Plan == "traffic" || Plan == "upgrade" || Plan == "banditsaccept" || Plan is "followups-census" or "followups-visits" || Plan == "war-focus" || Environment.GetEnvironmentVariable("LIVINGWORLD_TRAFFIC") is { Length: > 0 } || Environment.GetEnvironmentVariable("LIVINGWORLD_NPCVISITORS") is { Length: > 0 };
            if (!trafficRun) (LivingWorldMod.Stored.worldTraffic, LivingWorldMod.Stored.npcVisitors) = (WorldTraffic.Normal, false);
            // LIVINGWORLD_TRAFFIC=quiet|normal|busy|bustling: the level for this run (in memory only), for the census and the stress measurement.
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_TRAFFIC") is { Length: > 0 } level && Enum.TryParse(level, true, out WorldTraffic parsed)) LivingWorldMod.Stored.worldTraffic = parsed;
            // Experimental caps above 300 are never run by the tests (specs/traffic.md): the harness refuses them.
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_MAXPARTIES") is { Length: > 0 } cap && int.TryParse(cap, out int maxParties))
            {
                if (maxParties > LivingWorldMod.CapSliderMax)
                {
                    Log.Message($"[LivingWorld:test] FAIL plan={Plan} LIVINGWORLD_MAXPARTIES={maxParties} is above {LivingWorldMod.CapSliderMax}; the harness never runs a game above it");
                    Root.Shutdown();
                    return;
                }
                LivingWorldMod.Stored.maxParties = maxParties;
            }
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_NPCVISITORS") is { Length: > 0 } visitors) LivingWorldMod.Stored.npcVisitors = visitors != "0";
            // war-focus (v0.5 5.2 census, review R9): the plan supplies its own protocol config — 30 live days at Busy
            // traffic with NPC visitors on, exactly what WarFocusChecks.AssertSetup asserts — so the harness pin above
            // cannot starve it and tools/regression.sh can schedule it without census env vars.
            if (Plan == "war-focus") { days = 30; LivingWorldMod.Stored.worldTraffic = WorldTraffic.Busy; LivingWorldMod.Stored.npcVisitors = true; }
            // LIVINGWORLD_COALITION=<drift>[,<relative>]: the coalition's daily drift (and relative limit) for this run (in memory only), for the politics balance table.
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_COALITION") is { Length: > 0 } coalition)
            {
                string[] parts = coalition.Split(',');
                if (float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float drift)) Tuning.T.coalitionDrift = drift;
                if (parts.Length > 1 && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float relative)) Tuning.T.coalitionRelative = relative;
            }
            // LIVINGWORLD_BORDERS=0: the same run with territory off (in memory only), to compare against the old behaviour.
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_BORDERS") == "0") LivingWorldMod.Stored.borders = false;
            // LIVINGWORLD_ROADS=0: the same run with roads off (in memory only), the baseline for the roads balance comparison.
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_ROADS") == "0") LivingWorldMod.Stored.roads = false;
            // LIVINGWORLD_SETTINGS_OFF=a,b: the named bool settings off for this run (in memory only), read here so they hold from world generation
            // and history on. The inert proof compares such a run with the golden of a build without the feature (tools/history-golden.sh compare).
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_SETTINGS_OFF") is { Length: > 0 } off && !ApplySettingsOff(off)) return;
            // Short tests: parties reach the colony within a day (in memory only, settings are not saved).
            // The upgrade plan plays the settings an old release's file gave, so it pins nothing.
            if (Plan != "upgrade" && Plan is not ("locality-census" or "reeve-census" or "threats-census" or "coherence-census") && Plan != "courier-census" && Plan is not ("followups-census" or "followups-visits") &&
                Environment.GetEnvironmentVariable("LIVINGWORLD_FRONTIER_CENSUS") != "1" && !FrontierYears.Requested)
            {
                LivingWorldMod.Stored.warBandMaxHours = 24f;
                LivingWorldMod.Stored.merchantMaxHours = 24f;
            }
            if (Plan == "load") FactionStateLoadChecks.Register();
            ArmWatchdog();
        }

        private static void ArmWatchdog()
        {
            phase = Phase.WaitMenu;
            watchdog = new Timer(_ => WatchdogCheck(), null, 30_000, 15_000);
            LWLog.Message($"autotest armed: {days} days, plan {Plan}");
        }

        /// <summary>A long-running case calls this between its own steps: while a case is active the frame watchdog gives way
        /// to an absolute per-case limit, so a working case is never killed and a hung one fails by name.</summary>
        public static void Heartbeat(string caseName)
        {
            Interlocked.Exchange(ref caseSinceMs, watchClock.ElapsedMilliseconds);
            activeCase = caseName;
        }

        /// <summary>Ends the active case (the caller's finally): the frame clock restarts, so the limits apply to what runs next.</summary>
        public static void EndCase()
        {
            long now = watchClock.ElapsedMilliseconds;
            Interlocked.Exchange(ref lastFrameMs, now);
            Interlocked.Exchange(ref lastTickMs, now);
            activeCase = null;
        }

        /// <summary>Sets the named bool fields of the stored settings to false. An unknown or non-bool name fails the run (nothing is armed).</summary>
        private static bool ApplySettingsOff(string list)
        {
            var applied = new List<string>();
            foreach (string raw in list.Split(','))
            {
                string name = raw.Trim();
                if (name.Length == 0) continue;
                System.Reflection.FieldInfo field = typeof(LivingWorldSettings).GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (field == null || field.FieldType != typeof(bool))
                {
                    Log.Message($"[LivingWorld:test] FAIL plan={Plan} LIVINGWORLD_SETTINGS_OFF: '{name}' is not a bool setting");
                    Root.Shutdown();
                    return false;
                }
                field.SetValue(LivingWorldMod.Stored, false);
                applied.Add(name);
            }
            LWLog.Message($"autotest settings off: {string.Join(",", applied)}");
            return true;
        }

        /// <summary>For a check that ticks the game itself for longer than the watchdog waits: it is at work, not hung.</summary>
        internal static void StillAtWork()
        {
            long now = watchClock.ElapsedMilliseconds;
            Interlocked.Exchange(ref lastFrameMs, now);
            Interlocked.Exchange(ref lastTickMs, now);
        }

        /// <summary>Runs on a timer thread: reads the stamps and some game statics racily (the long event handler), writes nothing.</summary>
        private static void WatchdogCheck()
        {
            Phase current = phase;
            if (current == Phase.Off || current == Phase.Done) return;
            long now = watchClock.ElapsedMilliseconds;
            // The long history plan generates its centuries inside one frame: the limits are ten times longer. The windowed
            // tour on a deep-history world (the UI-cost measurement profile) chunks its history across frames for the same
            // reason: ten times longer.
            long scale = Plan is "history-long" or "history-start" or "history-twice" ? 10
                : Plan == "uitour" && LivingWorldMod.Stored != null && LivingWorldMod.Stored.historyYears >= WorldHistory.NormalHistoryYears ? 10
                : 1;
            long noFrame = NoFrameMs * scale, noTick = NoTickMs * scale, phaseLimit = PhaseMs * scale;
            string why;
            if (current == Phase.Running)
            {
                string active = activeCase;
                if (active != null)
                {
                    long caseAge = now - Interlocked.Read(ref caseSinceMs);
                    why = caseAge > CaseMs ? $"case '{active}' ran for {caseAge / 1000} s, over the {CaseMs / 1000} s per-case limit (hung inside the case?)" : null;
                }
                else
                {
                    long frameAge = now - Interlocked.Read(ref lastFrameMs), tickAge = now - Interlocked.Read(ref lastTickMs);
                    why = frameAge > noFrame ? $"the main thread produced no frame for {frameAge / 1000} s (blocked inside a tick or a hook?)"
                        : Plan != "uitour" && tickAge > noTick ? $"the game did not tick for {tickAge / 1000} s while frames ran (long event pending: {LongEventHandler.AnyEventNowOrWaiting} {PendingEventKey()})"
                        : null;
                }
            }
            else
            {
                long inPhase = now - Interlocked.Read(ref phaseSinceMs);
                why = inPhase > phaseLimit ? $"stuck in phase {current} for {inPhase / 1000} s (long event pending: {LongEventHandler.AnyEventNowOrWaiting} {PendingEventKey()})" : null;
            }
            if (why == null) return;
            string evidence = FrameEvidence();
            // Written like a log line (time, level) so the harness's summary keeps it.
            Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss}  INFO [LivingWorld:test] FAIL plan={Plan} watchdog: {why}; last tick {lastTickSeen} ({(now - Interlocked.Read(ref lastTickMs)) / 1000} s ago), stage '{stage}'; {evidence}");
            Process.GetCurrentProcess().Kill();
        }

        // Silent hooks (2026-12-24): the runtime can recompile Root.Update without the jump to our postfix; the game then runs on
        // while the test driver never wakes up. RealTime.Update runs once in every frame, inside Root.Update, and has a hook of its own.
        private const int SilentFrames = 100, MaxRepairs = 5;
        private static volatile int witnessFrames, framesUnanswered, silentHooks;

        /// <summary>Called every frame (RealTime.Update postfix), before Root.Update's postfix: names and re-applies that one when it stays away.</summary>
        internal static void WitnessFrame()
        {
            if (phase is Phase.Off or Phase.Done) return;
            witnessFrames++;
            if (++framesUnanswered <= SilentFrames || silentHooks >= MaxRepairs) return;
            int missed = framesUnanswered - 1; // this frame's own postfix is still to come
            framesUnanswered = 0;
            silentHooks++;
            string outcome;
            try
            {
                var harmony = new Harmony(LivingWorldStartup.HarmonyId);
                System.Reflection.MethodInfo target = AccessTools.DeclaredMethod(typeof(Root), nameof(Root.Update));
                System.Reflection.MethodInfo postfix = AccessTools.DeclaredMethod(typeof(Patch_Root_Update_AutoTest), nameof(Patch_Root_Update_AutoTest.Postfix));
                harmony.Unpatch(target, postfix);
                harmony.Patch(target, postfix: new HarmonyMethod(postfix));
                outcome = "re-applied";
            }
            catch (Exception e)
            {
                outcome = "could not be re-applied: " + e;
            }
            LWLog.Warning($"[LivingWorld:test] SILENT HOOK Root.Update: the runner's postfix missed {missed} frames (frame {UnityEngine.Time.frameCount}, {(watchClock.ElapsedMilliseconds - Interlocked.Read(ref lastFrameMs)) / 1000.0:F1} s), last tick {lastTickSeen}, stage '{stage}'; {outcome} ({silentHooks} of at most {MaxRepairs})");
        }

        /// <summary>Two looks five seconds apart, on the watchdog's thread: frames go on = a lost hook; only the CPU time = a loop; neither = a wait.</summary>
        private static string FrameEvidence()
        {
            try
            {
                int seen = witnessFrames, frame = UnityEngine.Time.frameCount;
                double cpu = CpuSeconds(out string whose);
                Thread.Sleep(5000);
                return $"in 5 s: engine frames +{UnityEngine.Time.frameCount - frame}, RealTime.Update hook +{witnessFrames - seen}, {whose} CPU +{CpuSeconds(out _) - cpu:F2} s; Root.Update hook silent for {framesUnanswered} frames, re-applied {silentHooks} times";
            }
            catch (Exception e)
            {
                return $"no frame evidence ({e.GetType().Name})";
            }
        }

        /// <summary>CPU time of the main thread on Linux (its thread id is the process id, 100 clock ticks a second), elsewhere of the whole process.</summary>
        private static double CpuSeconds(out string whose)
        {
            string stat = $"/proc/self/task/{Environment.ProcessId}/stat";
            if (OperatingSystem.IsLinux() && System.IO.File.Exists(stat))
            {
                whose = "main thread";
                string text = System.IO.File.ReadAllText(stat);
                string[] fields = text.Substring(text.LastIndexOf(')') + 2).Split(' '); // starts at field 3; 14 and 15 are user and system time
                return (long.Parse(fields[11]) + long.Parse(fields[12])) / 100.0;
            }
            whose = "process";
            using Process self = Process.GetCurrentProcess();
            return self.TotalProcessorTime.TotalSeconds;
        }

        /// <summary>The current long event's text key, who queued it and whether it waits to be drawn (which never happens under -headless), for the watchdog line (a racy read off the main thread; diagnostics only).</summary>
        private static string PendingEventKey()
        {
            try
            {
                object ev = HarmonyLib.AccessTools.Field(typeof(LongEventHandler), "currentEvent")?.GetValue(null);
                return ev == null ? "(none current)" : "'" + HarmonyLib.Traverse.Create(ev).Field("eventTextKey").GetValue<string>() + "' " + HugsProbe.Describe(ev);
            }
            catch (Exception e)
            {
                return "(" + e.GetType().Name + ")";
            }
        }

        /// <summary>Called every frame (Root.Update postfix).</summary>
        public static void Update()
        {
            Interlocked.Exchange(ref lastFrameMs, watchClock.ElapsedMilliseconds);
            framesUnanswered = 0;
            try
            {
                TierProbe.Frame(); // inert unless LIVINGWORLD_TIER_PROBE=race
                // Fix round 2 04: verify the clock hold while any phase steps a running history - the pump starts on the
                // first tick, which can land before the Settle phase sees it.
                if (WorldHistory.Running && phase is Phase.PreLanding or Phase.Starting or Phase.Settle or Phase.Running) ChunkBeat();
                switch (phase)
                {
                    case Phase.WaitMenu:
                        if (Current.ProgramState == ProgramState.Entry && !LongEventHandler.AnyEventNowOrWaiting)
                        {
                            // drive the real page chain instead of building the game directly.
                            if (Plan == "history-prelanding")
                            {
                                PreLandingChain.AutoLand = true;
                                PreLandingChain.Begin();
                                phase = Phase.PreLanding;
                                break;
                            }
                            phase = Phase.Starting;
                            // "load": continue the last autotest save in a fresh process (isolates save/load problems).
                            if (Plan == "load")
                            {
                                reloaded = true;
                                GameDataSaveLoader.LoadGame(SaveName);
                            }
                            else if (LoadSaveName != null) GameDataSaveLoader.LoadGame(LoadSaveName);
                            else StartGame();
                        }
                        break;
                    case Phase.PreLanding:
                    {
                        PreLandingChain.Stage stageNow = PreLandingChain.StepUpdate();
                        if (stageNow == PreLandingChain.Stage.Failed) Finish(false, "pre-landing chain: " + PreLandingChain.Failure);
                        else if (stageNow == PreLandingChain.Stage.Landed && Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null)
                        {
                            LivingWorldComponent comp = LivingWorldComponent.Instance;
                            if (comp == null || !comp.historyDone || comp.historyFailed || WorldHistory.Failed)
                                Finish(false, "pre-landing chain: the landed world has no history");
                            else
                            {
                                phase = Phase.Settle;
                                settleFrames = 0;
                            }
                        }
                        break;
                    }
                    case Phase.ToMenu:
                        // Play→Play scene reloads never finish under the headless engine; go through the main menu.
                        if (Current.ProgramState == ProgramState.Entry && !LongEventHandler.AnyEventNowOrWaiting)
                        {
                            phase = Phase.Reloading;
                            GameDataSaveLoader.LoadGame(secondLoadStep == 1 ? SecondLoadName : SaveName);
                        }
                        break;
                    case Phase.NextWorld:
                        if (Current.ProgramState == ProgramState.Entry && !LongEventHandler.AnyEventNowOrWaiting)
                        {
                            phase = Phase.Starting;
                            StartGame();
                        }
                        break;
                    case Phase.Starting:
                    case Phase.Reloading:
                        if (Current.ProgramState == ProgramState.Playing && Find.CurrentMap != null && !LongEventHandler.AnyEventNowOrWaiting)
                        {
                            if (phase == Phase.Reloading)
                                LWLog.Message(secondLoadStep == 1 ? "[LivingWorld:test] reloaded save (second load)"
                                    : secondLoadStep == 2 ? "[LivingWorld:test] reloaded save (main save restored)"
                                    : "[LivingWorld:test] reloaded save");
                            phase = Phase.Settle;
                            settleFrames = 0;
                        }
                        break;
                    case Phase.Settle:
                        // A running history owns the world: no fixtures, no clock hand-over and no BeginRun until its last
                        // day is done (review 04 - the harness used to start the run 30 frames into the generation).
                        if (WorldHistory.Running) { ChunkBeat(); break; }
                        ChunkHistoryEnded();
                        if (Plan == "history-twice" && !secondWorld && LivingWorldComponent.Instance is { historyDone: true })
                        {
                            secondWorld = true;
                            LWLog.Message("[LivingWorld:test] the first history is done; the same seed again");
                            phase = Phase.NextWorld;
                            GenScene.GoToMainMenu();
                            break;
                        }
                        if (Plan == "uitour" && LoadSaveName != null || ++settleFrames >= 30) BeginRun();
                        break;
                    case Phase.Running:
                        if (Plan == "uitour")
                        {
                            UiTour.Update();
                            if (LoadSaveName == null && !BridgeFiredForTour && !TownShots.Held && !PreLandingChain.Active) RunTicksFor(GenDate.TicksPerHour * 3);
                        }
                        else RunTicks();
                        break;
                }
            }
            catch (Exception e)
            {
                LWLog.Error("autotest crashed: " + e);
                Finish(false, "exception: " + e.Message);
            }
        }

        private static void StartGame()
        {
            // Vanilla's quick test setup with a fixed seed and a small map; the scene change runs InitNewGame.
            Current.ProgramState = ProgramState.Entry;
            if (Testing.BalanceCounters.On) Testing.BalanceCounters.ResetStatics();
            if (Plan == "history-start") HistoryLimitChecks.PrepareStart();
            Game.ClearCaches();
            // Seeded: the Game's UniqueIDsManager starts the thing-id counter at Rand.Range(0, 1000) from the clock-seeded stream, so every
            // thing id (world-gen leaders included) was shifted by a per-run constant, and vanilla seeds pawn generation from thing ids.
            // The second world of history-twice starts elsewhere on purpose, as a player's games do.
            Rand.PushState(secondWorld ? 20261224 : 20261029);
            try
            {
                Current.Game = new Game();
            }
            finally
            {
                Rand.PopState();
            }
            Current.Game.InitData = new GameInitData();
            Current.Game.Scenario = ScenarioDefOf.Crashlanded.scenario;
            Find.Scenario.PreConfigure();
            // "life": no threats, so the colony lives long enough for visitors, orders and contracts to come on their own. The campaign's colony must be there for 120 days to be paid.
            // "reeve": the A/B (specs/storyteller-reeve.md section 9) measures commerce over 30 days in both arms; an
            // unattended Rough colony wipes within days, so the plan keeps the colony alive on Peaceful like "life" does.
            DifficultyDef difficulty = Plan is "life" or "agencycampaign" or "reeve" ? DefDatabase<DifficultyDef>.GetNamed("Peaceful") : DifficultyDefOf.Rough;
            // LIVINGWORLD_STORYTELLER: the storyteller def for this run (in memory only), for the Reeve A/B (specs/storyteller-reeve.md section 9):
            // the control arm names Cassandra, the test arm LW_Reeve; an unknown name fails the run instead of starting a dead storyteller.
            // Only the plan of the A/B and the census of a young colony read it: a variable left in the shell must not change the other plans, which were written for Cassandra.
            string storytellerEnv = Plan is "reeve" or "coherence-census" ? Environment.GetEnvironmentVariable("LIVINGWORLD_STORYTELLER") : null;
            StorytellerDef storytellerDef = StorytellerDefOf.Cassandra;
            if (storytellerEnv is { Length: > 0 })
            {
                storytellerDef = DefDatabase<StorytellerDef>.GetNamedSilentFail(storytellerEnv);
                if (storytellerDef == null)
                {
                    Log.Message($"[LivingWorld:test] FAIL plan={Plan} LIVINGWORLD_STORYTELLER={storytellerEnv} names no StorytellerDef");
                    Root.Shutdown();
                    return;
                }
            }
            Current.Game.storyteller = new Storyteller(storytellerDef, difficulty);
            // The unattended colony of these plans cannot defend itself from a hive generated beside the crash site.
            if (Plan is "normal" or "courier") Current.Game.storyteller.difficulty.allowCaveHives = false;
            // stress: a full planet (about three times the settlements). threats-world and threats-census play both sizes: LIVINGWORLD_THREATS_WORLD=big.
            bool fullPlanet = Plan is "stress" or "landrecovers" || Plan is "threats-world" or "threats-census" && Environment.GetEnvironmentVariable("LIVINGWORLD_THREATS_WORLD") == "big";
            float coverage = fullPlanet ? 1f : 0.3f;
            // LIVINGWORLD_SEED: another world for balance runs over several seeds (the goldens and every plan use the default).
            string seed = Environment.GetEnvironmentVariable("LIVINGWORLD_SEED");
            // Quick games omit optional factions. Include the rough clan as the normal new-game page does.
            FactionDef clan = Plan == "compat" && PillageCompat.Active ? DefDatabase<FactionDef>.GetNamedSilentFail("VFEM2_ClanRough") : null;
            int required = clan?.requiredCountAtGameStart ?? 0;
            try
            {
                if (clan != null) clan.requiredCountAtGameStart = Math.Max(1, required);
                Current.Game.World = WorldGenerator.GenerateWorld(coverage, string.IsNullOrEmpty(seed) ? "livingworld" : seed, OverallRainfall.Normal, OverallTemperature.Normal,
                    fullPlanet ? OverallPopulation.High : OverallPopulation.Normal, LandmarkDensity.Normal,
                    pollution: Plan == "landrecovers" ? 0.05f : 0f); // landrecovers: the stains of a new game; every other plan keeps its clean planet
            }
            finally
            {
                if (clan != null) clan.requiredCountAtGameStart = required;
            }
            // And its colonists and its map get other thing ids, as the varying map of another process gives them: history must not notice.
            if (secondWorld)
                for (int i = 0; i < 137; i++) Find.UniqueIDsManager.GetNextThingID();
            if (!ChooseStartingTile()) return;
            Find.GameInitData.mapSize = 100;
            ChooseClassicIdeo();
            if (!ChooseHistoryTwiceFaith()) return;
            // The same colonists every run (seeded like the start tile): they and the relatives the generator gives them are world pawns
            // and thing ids that history's leader generation reads (redress pool, relations, ids), so a clock-seeded pick made history differ.
            Rand.PushState(20261028);
            try
            {
                Find.Scenario.PostIdeoChosen();
            }
            finally
            {
                Rand.PopState();
            }
            if (Plan == "history-twice") HistoryChunkChecks.CaptureStart(startingTileLegal);
            PageUtility.InitGameStart();
        }

        /// <summary>
        /// LIVINGWORLD_IDEO_CLASSIC=1: the "Play classic" choice of vanilla's ideoligion page (Page_ChooseIdeoPreset), made where that page comes: after the world
        /// is generated (the player's faction exists, the factions have their own ideoligions) and before the ideoligion is chosen (PostIdeoChosen). The classic
        /// ideo is made and becomes the player's, then classic mode is switched on and every faction takes it, as the page's DoNext/DoClassic do.
        /// </summary>
        private static void ChooseClassicIdeo()
        {
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_IDEO_CLASSIC") != "1" || !ModsConfig.IdeologyActive) return;
            Rand.PushState(20261030);
            try
            {
                Faction player = Faction.OfPlayer;
                var genParms = new IdeoGenerationParms(player.def);
                if (!DefDatabase<CultureDef>.AllDefs.Where(x => player.def.allowedCultures.Contains(x)).TryRandomElement(out CultureDef culture))
                    culture = DefDatabase<CultureDef>.AllDefs.RandomElement();
                Ideo classic = IdeoGenerator.GenerateClassicIdeo(culture, genParms, noExpansionIdeo: false);
                // Page_ChooseIdeoPreset.PostOpen: the factions that came without memes choose again (classic mode is still off), the classic ideo is the player's.
                foreach (Faction f in Find.FactionManager.AllFactions)
                {
                    if (f == player || f.ideos == null || !f.ideos.PrimaryIdeo.memes.NullOrEmpty()) continue;
                    FactionDef def = f.def;
                    if (def.fixedIdeo)
                        f.ideos.ChooseOrGenerateIdeo(new IdeoGenerationParms(def, forceNoExpansionIdeo: false, null, null, name: def.ideoName, styles: def.styles, deities: def.deityPresets,
                            hidden: def.hiddenIdeo, description: def.ideoDescription, forcedMemes: def.forcedMemes, classicExtra: false, forceNoWeaponPreference: false,
                            forNewFluidIdeo: false, fixedIdeo: true, requiredPreceptsOnly: def.requiredPreceptsOnly));
                    else f.ideos.ChooseOrGenerateIdeo(new IdeoGenerationParms(def));
                }
                player.ideos.SetPrimary(classic);
                foreach (Ideo i in Find.IdeoManager.IdeosListForReading) i.initialPlayerIdeo = false;
                classic.initialPlayerIdeo = true;
                Find.IdeoManager.Add(classic);
                Find.IdeoManager.RemoveUnusedStartingIdeos();
                // DoNext and DoClassic: classic mode on, and every faction (the player's too) holds the classic ideo alone.
                Find.IdeoManager.classicMode = true;
                foreach (Faction f in Find.FactionManager.AllFactions)
                {
                    if (f.ideos == null) continue;
                    f.ideos.RemoveAll();
                    f.ideos.SetPrimary(classic);
                }
                Find.IdeoManager.RemoveUnusedStartingIdeos();
                LWLog.Message("[LivingWorld:test] classic mode: every faction holds the classic ideo, as after the ideoligion page's \"Play classic\"");
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>Make the scar precept the only faith difference; without Ideology there is nothing to change.</summary>
        private static bool ChooseHistoryTwiceFaith()
        {
            if (Plan != "history-twice" || !ModsConfig.IdeologyActive) return true;
            Rand.PushState(20261031);
            try
            {
                Ideo ideo = Faction.OfPlayer?.ideos?.PrimaryIdeo;
                PreceptDef scar = DefDatabase<PreceptDef>.AllDefsListForReading
                    .FirstOrDefault(d => d.defName == "Scarification_Minor" && d.requiredScars > 0);
                if (ideo == null || scar == null)
                {
                    Finish(false, "history-twice: the player's primary faith or Scarification_Minor is missing, so the scar precondition cannot be built");
                    return false;
                }
                if (!scar.requiredMemes.NullOrEmpty())
                    foreach (MemeDef required in scar.requiredMemes)
                        if (required != null && !ideo.HasMeme(required)) ideo.memes.Add(required);
                foreach (Precept p in ideo.PreceptsListForReading.Where(p => p != null && p.def != null && p.def.requiredScars > 0).ToList())
                    if (ideo.PreceptsListForReading.Contains(p)) ideo.RemovePrecept(p, replacing: true);
                if (secondWorld) ideo.AddPrecept(PreceptMaker.MakePrecept(scar), init: true);
                ideo.RecachePrecepts();
                int scars = ideo.RequiredScars;
                if (secondWorld ? scars <= 0 : scars != 0)
                {
                    Finish(false, $"history-twice: could not make exactly one primary faith demand scars (this world has {scars})");
                    return false;
                }
                return true;
            }
            catch (System.Exception e)
            {
                Finish(false, "history-twice: could not build the scar precondition: " + e.Message);
                return false;
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>LIVINGWORLD_TWICE_OTHER_SITE=1: the second world of history-twice lands in another climate. Not the default: with the colony's map there, new towns
        /// and peoples keep away from it, so the pasts are the same only until one of them would have settled near one of the two sites.</summary>
        internal static bool OtherSite => Environment.GetEnvironmentVariable("LIVINGWORLD_TWICE_OTHER_SITE") == "1";

        /// <summary>The seeded site with reachable neighbours; with <see cref="OtherSite"/> history-twice's second world instead needs
        /// a legal tile at least 15 degrees from the first.</summary>
        private static bool ChooseStartingTile()
        {
            bool twice = Plan == "history-twice";
            bool differentClimate = twice && secondWorld && OtherSite;
            startingTileLegal = false;
            Rand.PushState(20261017);
            try
            {
                for (int attempt = 0; attempt < 60; attempt++)
                {
                    if (differentClimate)
                        Find.GameInitData.startingTile = TileFinder.RandomSettlementTileFor(Faction.OfPlayer, mustBeAutoChoosable: true,
                            extraValidator: candidate => candidate != firstHistoryTile &&
                                System.Math.Abs(Find.WorldGrid[candidate].temperature - firstHistoryTemperature) >= 15.0);
                    else
                        Find.GameInitData.ChooseRandomStartingTile();
                    PlanetTile tile = Find.GameInitData.startingTile;
                    if (!tile.Valid || (twice && !TileFinder.IsValidTileForNewSettlement(tile))) continue;
                    float temperature = Find.WorldGrid[tile].temperature;
                    if (differentClimate && (tile == firstHistoryTile || System.Math.Abs(temperature - firstHistoryTemperature) < 15.0)) continue;
                    int towns = 0, friendly = 0;
                    var factions = new HashSet<Faction>();
                    foreach (RimWorld.Planet.Settlement s in Find.WorldObjects.Settlements)
                    {
                        if (s.Faction == null || s.Faction.IsPlayer || Find.WorldGrid.ApproxDistanceInTiles(tile, s.Tile) > 25f || !Find.WorldReachability.CanReach(tile, s.Tile)) continue;
                        towns++;
                        factions.Add(s.Faction);
                        // Not just non-hostile: able to send someone (the Empire needs a permit for traders and sends no visitors).
                        if (!s.Faction.HostileTo(Faction.OfPlayer) && (Bridge.CanSendVisitors(s.Faction) || !s.Faction.def.caravanTraderKinds.NullOrEmpty())) friendly++;
                    }
                    // "life" watches visits from the neighbourhood: some of the towns must be willing to come.
                    if (towns >= 4 && factions.Count >= 2 && (Plan != "life" || friendly >= 2))
                    {
                        startingTileLegal = true;
                        if (twice && !secondWorld)
                        {
                            firstHistoryTile = tile;
                            firstHistoryTemperature = temperature;
                        }
                        LWLog.Message($"autotest start tile {tile} after {attempt + 1} tries: {towns} towns of {factions.Count} factions in reach");
                        return true;
                    }
                }
                if (twice)
                {
                    Finish(false, differentClimate
                        ? $"history-twice: no legal starting tile at least 15 degrees from {firstHistoryTile} ({firstHistoryTemperature:F2} °C)"
                        : "history-twice: no legal starting tile with reachable neighbours");
                    return false;
                }
                LWLog.Warning("autotest: no starting tile with reachable neighbours found; using the last one");
                return true;
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static void BeginRun()
        {
            if (Plan != "history-start") Prefs.DevMode = true;
            Prefs.AutosaveIntervalDays = 1000f;
            if (reloaded && Plan != "load" && secondLoadStep == 0)
            {
                LogLeaders("after the reload");
                foreach (Action a in AfterReload) a();
            }
            if (reloaded && Plan != "load" && secondLoadStep == 1)
                foreach (Action a in AfterSecondLoad) a();
            if (reloaded && Plan != "load" && secondLoadStep == 0 && SecondLoadName != null)
            {
                string slotPath = GenFilePaths.FilePathForSavedGame(SecondLoadName);
                if (SecondLoadName.Equals(SaveName, StringComparison.OrdinalIgnoreCase) || System.IO.Path.GetFileName(SecondLoadName) != SecondLoadName || !System.IO.File.Exists(slotPath))
                {
                    Finish(false, $"Invalid second load slot '{SecondLoadName}'");
                    return;
                }
                // The main save is re-saved with the state the first reload's hooks staged, so loading it again
                // restores the world the later checks expect (a fixture's post-reload staging lives in memory only).
                GameDataSaveLoader.SaveGame(SaveName);
                LWLog.Message("[LivingWorld:test] main save re-saved with the reloaded state");
                secondLoadStep = 1;
                LWLog.Message($"[LivingWorld:test] second load: slot '{SecondLoadName}'");
                phase = Phase.ToMenu;
                GenScene.GoToMainMenu();
                return;
            }
            if (secondLoadStep == 1)
            {
                secondLoadStep = 2;
                LWLog.Message("[LivingWorld:test] second load done: the main save loads again");
                phase = Phase.ToMenu;
                GenScene.GoToMainMenu();
                return;
            }
            if (Plan == "reeveremoval" && LoadSaveName != null)
            {
                var errors = ReeveChecks.ReturnLoad(LoadSaveName);
                Finish(errors.Count == 0 && ErrorCount == 0, $"return {LoadSaveName}, errors={ErrorCount} " + string.Join(", ", errors));
                return;
            }
            if (!reloaded || (Plan == "load" && startTick == 0))
            {
                // Like a player's colony: a painted home area (some mods, e.g. Hospitality, use it for guests).
                Map m = Find.CurrentMap;
                Pawn anyColonist = m.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                // A loaded old save (plan upgrade) is played as it was saved: no painted home area.
                if (anyColonist != null && LoadSaveName == null)
                    foreach (IntVec3 c in CellRect.CenteredOn(anyColonist.Position, 12))
                        if (c.InBounds(m)) m.areaManager.Home[c] = true;
                // In Crashlanded a player unforbids the starting rations. The headless colony needs the same setup.
                if (Plan == "normal")
                    foreach (Thing meal in m.listerThings.ThingsOfDef(ThingDefOf.MealSurvivalPack))
                        meal.SetForbidden(false, warnOnFail: false);
                if (Plan == "load") RoadChecks.ExemptSavedCaravans();
                foreach (Action a in OnBegin) a();
                startTick = Find.TickManager.TicksGame;
                wall.Restart();
                LWLog.Message($"[LivingWorld:test] start: tick {startTick}, factions {Find.FactionManager.AllFactionsListForReading.Count}, settlements {Find.WorldObjects.SettlementBases.Count}");
            }
            Find.TickManager.CurTimeSpeed = Plan == "uitour" && LoadSaveName == null ? TimeSpeed.Normal : TimeSpeed.Paused;
            lastDay = GenDate.DaysPassed;
            Interlocked.Exchange(ref lastTickMs, watchClock.ElapsedMilliseconds);
            stage = "running";
            phase = Phase.Running;
        }

        private static void RunTicks()
        {
            // Never tick through a long event (autosave, loading): vanilla doesn't, and tearing the world down while
            // one is pending kills the headless game.
            if (LongEventHandler.AnyEventNowOrWaiting) return;
            if (WorldHistory.Running) { ChunkBeat(); return; }
            try
            {
                TickFrame();
            }
            finally
            {
                if (stage is "tick" or "hourly hooks" or "daily metrics") stage = "between frames"; // the watchdog must not blame a tick that ended
                KeepUiClosed();
            }
        }

        private static void TickFrame()
        {
            TickManager tm = Find.TickManager;
            tm.CurTimeSpeed = TimeSpeed.Paused;
            var frame = Stopwatch.StartNew();
            while (frame.ElapsedMilliseconds < 80)
            {
                stage = "tick";
                tm.DoSingleTick();
                lastTickSeen = tm.TicksGame;
                Interlocked.Exchange(ref lastTickMs, watchClock.ElapsedMilliseconds);
                if (LongEventHandler.AnyEventNowOrWaiting) return;
                if (WorldHistory.Running) return; // the chunked history owns the frame; it resumes ticking itself when done
                int hour = tm.TicksGame / GenDate.TicksPerHour;
                if (hour != lastHour)
                {
                    lastHour = hour;
                    stage = "hourly hooks";
                    foreach (Action a in Hourly) a();
                }
                if (GenDate.DaysPassed != lastDay)
                {
                    lastDay = GenDate.DaysPassed;
                    stage = "daily metrics";
                    Metrics();
                }
                int elapsed = tm.TicksGame - startTick;
                FrontierYears.Current?.Observe(elapsed);
                if (Plan == "homeward") HomewardChecks.GateStep(elapsed);
                bool courierSave = Plan == "courier" && CourierChecks.Step(elapsed);
                bool mournerSave = Plan == "mourners" && MournerChecks.Step(elapsed);
                bool upgradeSave = Plan == "upgrade" && UpgradeChecks.Step(elapsed);
                bool helpPlan = Plan is ThreatMapChecks.MapPlan or ThreatMapChecks.JoinPlan, helpSave = helpPlan && ThreatMapChecks.Step(elapsed);
                if (helpPlan && ThreatMapChecks.Done)
                {
                    Evaluate();
                    return;
                }
                if (Plan == "courier" && CourierChecks.Failed || Plan == "mourners" && MournerChecks.Failed)
                {
                    // A broken fixture can still have a fault armed. Never serialize it.
                    Evaluate();
                    return;
                }
                // The mourners plan saves twice: on the road and at the grave. So does the upgrade plan with 20 days: in the free days before the first town threat. The plans on a help map save in their scenes only.
                if (mournerSave || upgradeSave || helpSave || !helpPlan && !reloaded && (courierSave || elapsed >= days * GenDate.TicksPerDay / 2))
                {
                    SaveAndReload();
                    return;
                }
                if (elapsed >= days * GenDate.TicksPerDay)
                {
                    Evaluate();
                    return;
                }
            }
        }

        private static readonly HashSet<string> reportedUi = new HashSet<string>();

        /// <summary>
        /// Defence in depth (not the cure of the normal plan's hang, which was a war band's interception generating an encounter map).
        /// An unattended run has no use for windows or the world view, and cannot take either (a storyteller incident on a caravan opens a
        /// dialog and jumps the camera to the world; drawing the planet then waits in a long event the headless engine never finishes). A
        /// window is reported once, the world view is closed again at once, so the tick loop is never held up behind them.
        /// </summary>
        private static void KeepUiClosed()
        {
            if (Plan == "uitour" || phase != Phase.Running) return;
            WindowStack stack = Find.WindowStack;
            if (stack != null)
                foreach (Window w in stack.Windows)
                    if (reportedUi.Add(w.GetType().Name)) LWLog.Warning($"[LivingWorld:test] a window is open in a headless run: {w.GetType().Name}");
            WorldRenderer renderer = Find.World?.renderer;
            if (renderer != null && renderer.wantedMode != WorldRenderMode.None)
            {
                if (reportedUi.Add("world view")) LWLog.Warning("[LivingWorld:test] the world view was opened in a headless run; closing it");
                renderer.wantedMode = WorldRenderMode.None;
            }
        }

        public static bool BridgeFiredForTour => Bridge.StatWarBands > 0 || Find.TickManager.TicksGame - startTick > GenDate.TicksPerHour * 3;

        /// <summary>uitour: tick quickly through the first hours (history, bridge test incidents), then play normally.</summary>
        private static void RunTicksFor(int ticks)
        {
            if (LongEventHandler.AnyEventNowOrWaiting) return;
            if (WorldHistory.Running) { ChunkBeat(); return; }
            TickManager tm = Find.TickManager;
            var frame = Stopwatch.StartNew();
            while (frame.ElapsedMilliseconds < 80 && tm.TicksGame - startTick < ticks)
            {
                tm.DoSingleTick();
                if (WorldHistory.Running) { ChunkBeat(); return; } // history started on this tick: stop fast-forwarding
                int hour = tm.TicksGame / GenDate.TicksPerHour;
                if (hour != lastHour)
                {
                    lastHour = hour;
                    foreach (Action a in Hourly) a();
                }
            }
        }

        private static void SaveAndReload()
        {
            reloaded = true;
            // v0.4 s13 round2: the burst before the save queues long events (HugsLib's per-map OnMapLoaded); pump them
            // before the snapshot hooks read the world, so the save boundary starts from a drained state.
            LongEventDrain.Drain("save");
            foreach (Action a in BeforeSave) a();
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_STRIP") == "parties")
                foreach (WorldParty p in WorldParty.All.ToArray()) p.Destroy();
            // v0.4 s13 round3: the last hooks before the serialize read the state that is actually saved (see BeforeSaveSerialize).
            foreach (Action a in BeforeSaveSerialize) a();
            LogLeaders("before the save", lostLeaders);
            LWLog.Message($"[LivingWorld:test] saving at day {GenDate.DaysPassed}");
            double gSum = 0; int nS = 0;
            foreach (Settlement st in Find.WorldObjects.Settlements)
            {
                CompSettlementLife s = st.GetComponent<CompSettlementLife>();
                if (s != null && s.initialized) { gSum += s.garrison; nS++; }
            }
            Log.Message($"[LW-PROBE] at serialize: settlements={nS} garrisonSum={gSum:F1} tick={Find.TickManager.TicksGame}");
            GameDataSaveLoader.SaveGame(SaveName);
            if (Plan == "compat") CompatChecks.DiscardedWorldTransitions(); // capture/recruit only in the world about to be discarded
            // Pawn trades allocate vanilla tale IDs. Run them in the world that the reload will discard.
            if (Plan == "markettraces") AgencyChecks.CheckPawnTradeAfterSave();
            if (Plan == "normal") BridgeChecks.EndNormalRaidTracking(finished: false);
            phase = Phase.ToMenu;
            GenScene.GoToMainMenu();
        }

        /// <summary>The leaders the halfway save lost: each fails the run (the load gives the faction another, so nothing after it shows the loss).</summary>
        private static readonly List<string> lostLeaders = new List<string>();

        /// <summary>One line naming every faction that should have a leader and whose leader is missing, dead, destroyed, discarded or in no
        /// pawn list (the save loses such a leader). A leader the load repaired is named by the repair's own line. <paramref name="gone"/> gets
        /// those a save would lose: destroyed, discarded or in no pawn list.</summary>
        internal static void LogLeaders(string moment, List<string> gone = null)
        {
            var lost = new List<string>();
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (f.IsPlayer || f.Hidden || f.temporary || !f.def.humanlikeFaction) continue;
                Pawn p = f.leader;
                string state = p == null ? "none"
                    : p.Discarded ? "discarded"
                    : p.Destroyed ? "destroyed"
                    : p.Dead ? "dead"
                    : !p.Spawned && p.ParentHolder == null && !Find.WorldPawns.Contains(p) ? "in no pawn list"
                    : null;
                if (state == null) continue;
                string who = p == null ? "" : $" ({p.LabelShort}, id {p.thingIDNumber})";
                string line = $"{f.Name}{(f.defeated ? " (defeated)" : "")} {state}{who}";
                lost.Add(line);
                if (state is "discarded" or "destroyed" or "in no pawn list") gone?.Add(line);
            }
            LWLog.Message($"[LivingWorld:test] leaders {moment}: {(lost.Count == 0 ? "all there" : string.Join(", ", lost))}");
        }

        private static void Metrics()
        {
            double tps = (Find.TickManager.TicksGame - startTick) / Math.Max(0.001, wall.Elapsed.TotalSeconds);
            Log.Message($"[LivingWorld:metrics] day={GenDate.DaysPassed} errors={ErrorCount} tps={tps:F0}");
            foreach (Func<string> m in DailyMetrics)
            {
                string line = m();
                if (!line.NullOrEmpty()) Log.Message("[LivingWorld:metrics] " + line);
            }
        }

        private static void Evaluate()
        {
            var problems = new List<string>();
            if (ErrorCount > 0) problems.Add($"{ErrorCount} errors logged (first: {string.Join(" | ", FirstErrors)})");
            if (lostLeaders.Count > 0) problems.Add($"leaders lost before the save: {string.Join(", ", lostLeaders)}. First look for \"Tried to discard a world pawn <name>\" in the log: a test that did not make its people with TestPeople.New got the leader and destroyed them. Without that line the mod lost them: see Figures and Bridge");
            problems.AddRange(MessageWidth.Problems());
            problems.AddRange(NestedTags.Problems());
            // The checks run after the error count was read above: an error one of them logs (a case that catches, logs and carries on) must still fail the run.
            int errorsBeforeChecks = ErrorCount;
            foreach (Func<IEnumerable<string>> check in Checks)
                foreach (string p in check())
                    problems.Add(p);
            if (ErrorCount > errorsBeforeChecks) problems.Add($"{ErrorCount - errorsBeforeChecks} errors logged while the end-of-run checks ran (first: {string.Join(" | ", FirstErrors)})");
            string summary = $"days={days} errors={ErrorCount}{(UpstreamErrorCount > 0 ? $" upstreamErrors={UpstreamErrorCount}" : "")}{(UpstreamBy.Count > 0 ? $" ({string.Join(", ", UpstreamBy.Select(kv => $"{kv.Key} {kv.Value}"))})" : "")} wall={wall.Elapsed.TotalSeconds:F0}s{(silentHooks > 0 ? $" silentHooks={silentHooks}" : "")} hookRepairs={HookGuard.Repairs}";
            Finish(problems.Count == 0, summary + (problems.Count > 0 ? " PROBLEMS: " + string.Join("; ", problems) : ""));
        }

        /// <summary>Fix round 3 N34: the history-abort scenario latches this false when one of its assertions fails.
        /// Complete is that scenario's forced-pass exit; it must never pass over a recorded abort failure, so an
        /// unchanged daily tick alone can never force a PASS (a leaked static flag included).</summary>
        internal static bool AbortAssertionsPassed = true;

        /// <summary>Fix round 3 N24: a scenario whose evidence is complete ends the run here with a pass. The
        /// deliberately broken world must not be judged by the ordinary end-of-run checks. Gated on the abort
        /// assertions having passed (N34): a failed assertion downgrades this to a FAIL instead of forcing a pass.</summary>
        internal static void Complete(string evidence) => Finish(AbortAssertionsPassed, evidence);

        private static void Finish(bool pass, string summary)
        {
            if (Testing.BalanceCounters.On) Testing.BalanceCounters.LogTest();
            phase = Phase.Done;
            if (Plan == "history-start") HistoryLimitChecks.RestoreStart();
            if (Plan == "normal") BridgeChecks.EndNormalRaidTracking(finished: true);
            Log.Message($"[LivingWorld:test] {(pass ? "PASS" : "FAIL")} plan={Plan} {summary}");
            Root.Shutdown();
        }
    }

    [HarmonyPatch(typeof(Root), nameof(Root.Update))]
    public static class Patch_Root_Update_AutoTest
    {
        public static void Postfix()
        {
            if (AutoTest.Active) AutoTest.Update();
        }
    }

    /// <summary>The second sign of a frame: tells the runner when its own hook on Root.Update went silent.</summary>
    [HarmonyPatch(typeof(RealTime), nameof(RealTime.Update))]
    public static class Patch_RealTime_Update_FrameWitness
    {
        public static void Postfix()
        {
            if (AutoTest.Active) AutoTest.WitnessFrame();
        }
    }

    /// <summary>Autotest: every letter goes to the log, so a run reads like the story it told.</summary>
    [HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
    public static class Patch_LetterStack_ReceiveLetter_Log
    {
        public static void Postfix(Letter let)
        {
            if (!AutoTest.Active || let == null) return;
            string text = let is ChoiceLetter cl ? cl.Text.Resolve() : "";
            NestedTags.LookLetter(let);
            string line = $"[LivingWorld:letter] day={GenDate.DaysPassed} {let.Label.Resolve()}: {text.Replace("\n", " ").Replace("\r", "")}";
            Log.Message(line.Length > 500 ? line.Substring(0, 500) : line);
        }
    }

    [HarmonyPatch(typeof(Log), nameof(Log.Error), typeof(string))]
    public static class Patch_Log_Error_Count
    {
        public static void Postfix(string text)
        {
            if (!AutoTest.Active || text == null || text.StartsWith("Resolution too small")) return;
            // The test's in-process reload: vanilla can still update the old game's TickManager in a frame after the game
            // was torn down for the main menu (TimeSlower reads Find.TickManager). Harness noise, not gameplay.
            // The counters and lists are written under AutoTest.CountLock (Combat Extended logs from pool threads; a torn Dictionary could throw out of Log.Error); Log.Message stays outside it.
            if (AutoTest.TearingDown && text.StartsWith("Root level exception in Update()"))
            {
                lock (AutoTest.CountLock) AutoTest.UpstreamErrorCount++;
                Log.Message("[LivingWorld:test] teardown noise during the reload: " + text);
                return;
            }
            // Known bugs of other mods, not ours: logged and counted apart, so they don't fail the run.
            if (text.StartsWith("Tried to destroy non-destroyable thing") && System.Environment.StackTrace.Contains("Hospitality.IncidentWorker_VisitorGroup.GiveItems"))
            {
                lock (AutoTest.CountLock) AutoTest.UpstreamErrorCount++;
                Log.Message("[LivingWorld:test] upstream (Hospitality GiveItems destroys an indestructible item): " + text);
                return;
            }
            // Vanilla food loop: a pawn keeps starting an Ingest job for the same food (beer, pemmican) within one tick;
            // BeerJoyLoop matches the exact shape, with no Living World frame of ours inside.
            if (Patch_Log_Error_Count.BeerJoyLoop(text))
            {
                lock (AutoTest.CountLock) AutoTest.UpstreamErrorCount++;
                Log.Message("[LivingWorld:test] upstream (vanilla food loop re-tries the same food): " + (text.Length > 160 ? text.Substring(0, 160) : text));
                return;
            }
            // Vanilla backstory gaps: some pawn kinds have no shuffled backstory for their faction; vanilla picks a random one.
            if (text.StartsWith("No shuffled Adulthood found") || text.StartsWith("No shuffled Childhood found"))
            {
                lock (AutoTest.CountLock) AutoTest.UpstreamErrorCount++;
                Log.Message("[LivingWorld:test] upstream (vanilla backstory gap): " + text);
                return;
            }
            // Vanilla 1.7 (Biotech fire spew, beam weapons): the line of sight runs past the map edge and
            // GenGrid.CanBeSeenOverFast indexes outside its grid. Small test maps put pawns near edges often.
            if (text.Contains("IndexOutOfRangeException") && text.Contains("CanBeSeenOverFast")
                && (text.Contains("CompAbilityEffect_Burner") || text.Contains("Verb_ShootBeam.BurstingTick")))
            {
                lock (AutoTest.CountLock) AutoTest.UpstreamErrorCount++;
                Log.Message("[LivingWorld:test] upstream (vanilla fire spew or beam past the map edge): " + (text.Length > 120 ? text.Substring(0, 120) : text));
                return;
            }
            // Narrow filters (AutoTest.UpstreamReason): the text names it, the stack is read only then.
            if (text.StartsWith("Accessing TicksAbs", StringComparison.Ordinal) || AutoTest.KcsgSymbolError(text) || AutoTest.ProjectileEdgeText(text)
                || AutoTest.CeText(text) || AutoTest.VehiclePathText(text) || AutoTest.TransitionText(text) || AutoTest.RitualNameText(text) || AutoTest.RoamRaceText(text))
            {
                string stack = System.Environment.StackTrace;
                string reason = AutoTest.UpstreamReason(text, stack);
                if (reason != null)
                {
                    lock (AutoTest.CountLock)
                    {
                        AutoTest.UpstreamErrorCount++;
                        AutoTest.UpstreamBy.TryGetValue(reason, out int n);
                        AutoTest.UpstreamBy[reason] = n + 1;
                        if (reason == AutoTest.CeReadbackReason) AutoTest.CeHeadless = true;
                    }
                    // A bounds failure under a job package may come from a call of ours (a lord or a job made by a raid): say which, the reason stays one string.
                    string caller = reason == AutoTest.CeBoundsReason ? AutoTest.UpstreamCaller(stack) : null;
                    Log.Message($"[LivingWorld:test] upstream ({reason}): " + (text.Length > 160 ? text.Substring(0, 160) : text) + (caller == null ? "" : " under " + caller));
                    return;
                }
            }
            lock (AutoTest.CountLock)
            {
                AutoTest.ErrorCount++;
                if (AutoTest.FirstErrors.Count < 5) AutoTest.FirstErrors.Add(text.Length > 300 ? text.Substring(0, 300) : text);
            }
        }

        private static readonly System.Text.RegularExpressions.Regex BeerJoyLoopHead = new(@"^.* started 10 jobs in one tick\. newJob=Ingest \(Job_(\d+)\) A = Thing_(\w+?)(\d+) jobGiver=RimWorld\.JobGiver_(?:IdleJoy|GetJoy\w*|GetFood) jobList=", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex BeerJoyLoopList = new(@"^[\s]*(?:\(Ingest \(Job_\d+\) A = Thing_\w+\d+\)[\s]*)+$", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex BeerJoyLoopEntry = new(@"\(Ingest \(Job_(\d+)\) A = Thing_(\w+?)(\d+)\)", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>The food joy loop and nothing else: one kind of thing across newJob and the whole list, and the vanilla overflow path below the harness frames.</summary>
        internal static bool BeerJoyLoop(string text) => BeerJoyLoop(text, System.Environment.StackTrace);

        // The stack is a parameter so the classifier can be checked offline against logged evidence stacks.
        internal static bool BeerJoyLoop(string text, string stack)
        {
            int cut = text.IndexOf("jobList=", StringComparison.Ordinal);
            if (cut < 0) return false;
            System.Text.RegularExpressions.Match head = BeerJoyLoopHead.Match(text.Substring(0, cut + 8));
            if (!head.Success) return false;
            string list = text.Substring(cut + 8);
            if (!BeerJoyLoopList.IsMatch(list)) return false;
            System.Text.RegularExpressions.MatchCollection entries = BeerJoyLoopEntry.Matches(list);
            // The overflow log lists every job given this tick: the ten before the overflowing one plus it, all on one kind of thing.
            if (entries.Count != 11) return false;
            string thingDef = head.Groups[2].Value;
            foreach (System.Text.RegularExpressions.Match e in entries) if (e.Groups[2].Value != thingDef) return false;
            System.Text.RegularExpressions.Match last = entries[entries.Count - 1];
            if (last.Groups[1].Value != head.Groups[1].Value) return false; // vanilla appends the overflowing job, so it is the last listed
            return BeerJoyLoopStack(stack);
        }

        private static bool BeerJoyLoopStack(string stack)
        {
            List<string> vanilla = new List<string>();
            foreach (string line in stack.Split('\n'))
            {
                string l = line.TrimStart();
                if (!l.StartsWith("at ", StringComparison.Ordinal)) continue;
                // Harness frames only: anything in the autotest namespace (counting postfix, tick driver, the checks) and the
                // Harmony wrapper of the test-only StartJob finalizer; any other Living World frame makes the loop ours.
                if (l.Contains("LivingWorld.Testing.") || l.Contains("Pawn_JobTracker.StartJob_Patch")) continue;
                if (l.IndexOf("livingworld", StringComparison.OrdinalIgnoreCase) >= 0) return false; // a gameplay frame of ours inside the loop
                int open = l.IndexOf('(');
                int dot = l.LastIndexOf('.', open < 0 ? l.Length : open);
                vanilla.Add(l.Substring(dot + 1, (open < 0 ? l.Length : open) - dot - 1));
            }
            int start = vanilla.IndexOf("TryStartErrorRecoverJob");
            // The overflow fired from a job search that had just ended the current job: the vanilla shape of both logged loops.
            return start >= 0 && start + 2 < vanilla.Count && vanilla[start + 1] == "TryFindAndStartJob" && vanilla[start + 2] == "EndCurrentJob";
        }
    }
}

namespace LivingWorld.Testing
{
    /// <summary>
    /// Autotest diagnostics: when StartJob throws, say whose job it was (pawn, lord, current and new job, rope state),
    /// which vanilla's "Exception ticking" line leaves out. The exception still propagates. Patched only in autotests.
    /// </summary>
    public static class Patch_StartJob_Diagnostics
    {
        public static void Apply(HarmonyLib.Harmony harmony) =>
            harmony.Patch(HarmonyLib.AccessTools.Method(typeof(Verse.AI.Pawn_JobTracker), nameof(Verse.AI.Pawn_JobTracker.StartJob)),
                finalizer: new HarmonyLib.HarmonyMethod(typeof(Patch_StartJob_Diagnostics), nameof(Finalizer)));

        public static System.Exception Finalizer(System.Exception __exception, Verse.AI.Pawn_JobTracker __instance, Verse.AI.Job newJob, Pawn ___pawn)
        {
            if (__exception != null && AutoTest.Active)
            {
                // Each field on its own: a null here must not hide the original exception again.
                string Safe(System.Func<string> get)
                {
                    try { return get() ?? "null"; }
                    catch { return "?"; }
                }
                Pawn p = ___pawn;
                Log.Message($"[LivingWorld:test] StartJob threw for {Safe(() => p.LabelShort)} ({Safe(() => p.def.defName)}): " +
                            $"lord={Safe(() => Verse.AI.Group.LordUtility.GetLord(p).LordJob.GetType().Name)} toil={Safe(() => Verse.AI.Group.LordUtility.GetLord(p).CurLordToil.GetType().Name)} " +
                            $"curJob={Safe(() => __instance.curJob.def.defName)} newJob={Safe(() => newJob.def.defName)} newTarget={Safe(() => newJob.targetA.ToString())} " +
                            $"targetDestroyed={Safe(() => newJob.targetA.Thing.Destroyed.ToString())} duty={Safe(() => p.mindState.duty.def.defName)} dutyFocus={Safe(() => p.mindState.duty.focus.ToString())} " +
                            $"ropedBy={Safe(() => p.roping.RopedByPawn.LabelShort)}\n{__exception}");
            }
            return __exception;
        }
    }
}
