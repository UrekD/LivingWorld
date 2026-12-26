using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Does a Harmony hook survive the runtime's recompilations? Many small methods, each with one prefix, are called in rounds with quiet
    /// pauses, so all of them cross the tier steps; the bodies count for themselves, independent of any hook. Inert without LIVINGWORLD_TIER_PROBE=1.
    /// </summary>
    internal static class TierProbe
    {
        private static readonly string Mode = Environment.GetEnvironmentVariable("LIVINGWORLD_TIER_PROBE");
        internal static readonly bool Enabled = Mode is "1" or "race";

        private const string Tag = "[LivingWorld:test] tier-probe";
        private const int Rounds = 14, CallsPerRound = 10, QuietMs = 1500;
        private const int Statics = 200, Virtuals = 50, Inlinable = 50, Total = Statics + Virtuals + Inlinable;

        private static readonly int[] body = new int[Total], hook = new int[Total];
        private static readonly Dictionary<MethodBase, int> index = new Dictionary<MethodBase, int>();
        private static bool ran;
        private static int recompilations; // rounds in which at least as many methods as the probe's were compiled again

        internal static void Register()
        {
            if (!Enabled || !AutoTest.Active) return;
            AutoTest.OnBegin.Add(Mode == "race" ? Race : Run);
            AutoTest.Checks.Add(Mode == "race" ? FrameTotal : Final);
            if (Mode == "race") HookFrames();
        }

        private static void Count(MethodBase __originalMethod) => hook[index[__originalMethod]]++;

        // LIVINGWORLD_TIER_PROBE=race: patches hot methods while the runtime recompiles them (silent hooks, 2026-12-24).
        private static readonly string[] Groups = { "cold", "step1", "step2", "settled" };

        private static void Race()
        {
            int.TryParse(Environment.GetEnvironmentVariable("LIVINGWORLD_TIER_PROBE_DELAY"), out int delay);
            var harmony = new Harmony("urekd.livingworld.tierprobe");
            var prefix = new HarmonyMethod(typeof(TierProbe), nameof(Count));
            var receiver = new Virtual();
            var targets = new MethodInfo[Total];
            var direct = new Action[Total];
            for (int i = 0; i < Total; i++)
            {
                targets[i] = AccessTools.Method(Kind(i) == 'V' ? typeof(Virtual) : typeof(TierProbe), $"{Kind(i)}{i:000}");
                index[targets[i]] = i;
                direct[i] = (Action)(Kind(i) == 'V' ? Delegate.CreateDelegate(typeof(Action), receiver, targets[i])
                    : Delegate.CreateDelegate(typeof(Action), targets[i]));
            }
            Log.Message($"{Tag}: race cpus={Environment.ProcessorCount} runtime={Environment.Version} delay={delay} tiered={Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "(unset)"} game targets={FrameSlot}");
            using CompiledNames names = Environment.GetEnvironmentVariable("LIVINGWORLD_TIER_PROBE_NAMES") == "0" ? null : new CompiledNames();
            var reported = new HashSet<MethodBase>();
            string lastRound = "none";
            HashSet<string> lastNames = null;

            long mark = System.Runtime.JitInfo.GetCompiledMethodCount();
            void Direct(int calls) { for (int c = 0; c < calls; c++) for (int i = 0; i < Total; i++) direct[i](); }
            void Settle(string at)
            {
                Thread.Sleep(QuietMs);
                long now = System.Runtime.JitInfo.GetCompiledMethodCount();
                Log.Message($"{Tag}: race {at} methods compiled: {now - mark}");
                lastRound = $"{at} ({now - mark} compiled)";
                mark = now;
                if (names == null) return;
                List<string> compiled = names.Take();
                lastNames = new HashSet<string>(compiled.Select(n => n.Substring(0, n.LastIndexOf(' '))));
                Log.Message($"{Tag}: race {at} compiled names ({compiled.Count}): {string.Join(", ", compiled.Take(MaxNames))}{(compiled.Count > MaxNames ? ", ..." : "")}");
            }
            // The first loss of a method: its history, the round before it, and whether a call by reflection still meets the hook (then only a call site lost it).
            void Detail(MethodInfo target, int calls, int runs, Func<int> hooks, object instance, object[] args)
            {
                if (!reported.Add(target)) return;
                int had = hooks();
                target.Invoke(instance, args);
                string own = lastNames == null || lastNames.Count == 0 ? "unknown (no names)" : lastNames.Contains(Id(target)) ? "yes" : "no";
                Log.Message($"{Tag}: race FIRST LOSS {Id(target)}: before this pass called {calls} times, hook ran {runs} times; last round {lastRound}, compiled in it: {own}; reached by reflection: {hooks() != had}");
            }
            // Spins instead of sleeping: the main thread of a running game is busy too.
            void Patch(int group)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < delay) { }
                for (int i = group; i < Total; i += Groups.Length) harmony.Patch(targets[i], prefix: prefix);
                Log.Message($"{Tag}: race patched {Groups[group]} in {clock.ElapsedMilliseconds} ms");
            }
            // Only patched methods count; every method of the caller is called once per pass.
            void Judge(string at, string caller, int patchedGroups, int from, int to, int passes, Action call)
            {
                var b = (int[])body.Clone();
                var h = (int[])hook.Clone();
                for (int p = 0; p < passes; p++) call();
                for (int i = from; i < to; i++)
                {
                    int missed = body[i] - b[i] - (hook[i] - h[i]);
                    if (i % Groups.Length >= patchedGroups || missed == 0) continue;
                    Log.Message($"{Tag}: race LOST at={at} caller={caller} group={Groups[i % Groups.Length]} {Kind(i)}{i:000} missed {missed} of {passes}");
                    int slot = i;
                    Detail(targets[i], b[i], h[i], () => hook[slot], Kind(i) == 'V' ? receiver : null, null);
                }
            }
            void JudgeGame(string at, int passes)
            {
                var b = (int[])gameCalls.Clone();
                var h = (int[])gameHook.Clone();
                for (int p = 0; p < passes; p++) for (int i = 0; i < FrameSlot; i++) CallGame(i);
                for (int i = 0; i < FrameSlot; i++)
                {
                    int missed = passes - (gameHook[i] - h[i]);
                    if (missed == 0) continue;
                    Log.Message($"{Tag}: race LOST at={at} caller=delegate group=game {Id(game[i].method)} missed {missed} of {passes}");
                    int slot = i;
                    gameCalling = i + 1;
                    try { Detail(game[i].method, b[i], h[i], () => gameHook[slot], null, game[i].args); }
                    finally { gameCalling = 0; }
                }
            }
            void JudgeAll(string at, int patchedGroups)
            {
                Judge(at, "direct", patchedGroups, 0, Total, 1, () => Direct(1));
                Judge(at, "hot", patchedGroups, 250, 260, 1, HotI);
                Judge(at, "cold", patchedGroups, 250, 260, 1, ColdI);
                JudgeGame(at, 1);
            }

            Patch(0);
            var gamePrefix = new HarmonyMethod(typeof(TierProbe), nameof(CountGame));
            for (int i = 0; i < FrameSlot; i++) harmony.Patch(game[i].method, prefix: gamePrefix); // before their first call here, like "cold"
            Direct(1); HotI(); ColdI();          // ColdI, like ArriveKin: compiled before the patch, called a few times
            JudgeGame("first", 1);
            Settle("start");                     // call counting starts after the quiet time
            Direct(31); for (int c = 0; c < 31; c++) HotI();
            JudgeGame("start", 31);
            Patch(1);                            // races the first recompile
            JudgeAll("step1", 2);
            Settle("step1");
            Direct(31); for (int c = 0; c < 31; c++) HotI();
            JudgeGame("step1", 31);
            Patch(2);                            // races the second recompile
            JudgeAll("step2", 3);
            Settle("step2");
            Direct(31); for (int c = 0; c < 31; c++) HotI();
            JudgeGame("step2", 31);
            Settle("quiet");
            Patch(3);                            // nothing left to race
            JudgeAll("settled", 4);
            for (int round = 0; round < 6; round++)
            {
                Judge("late" + round, "direct", 4, 0, Total, 31, () => Direct(1));
                JudgeGame("late" + round, 31);
                Settle("late" + round);
                JudgeAll("late" + round, 4);
            }
            // Does taking the hook off and putting it on again cure a real loss? The runner's and the players' guard rely on it.
            for (int i = 0; i < Total; i++)
            {
                bool Runs() { int b = body[i], h = hook[i]; direct[i](); return hook[i] - h == body[i] - b; }
                if (Runs()) continue;
                harmony.Unpatch(targets[i], prefix.method);
                harmony.Patch(targets[i], prefix: prefix);
                Log.Message($"{Tag}: race HEAL {Id(targets[i])}: hook runs again: {Runs()}");
            }
            for (int i = 0; i < FrameSlot; i++)
                if (!CallGame(i)) Log.Message($"{Tag}: race HEAL {Id(game[i].method)}: hook runs again: {Heal(harmony, i)}");
            Log.Message($"{Tag}: race done, patched=[{string.Join(", ", Groups)}] x {Total / Groups.Length}");
        }

        // Pure methods of the game itself, so a loss cannot be blamed on our own assembly. Only the probe's calls count: the game calls some of them too.
        private const int MaxNames = 200, FrameRepairAfter = 100;
        private static readonly (MethodInfo method, Action call, object[] args)[] game = Mode == "race" ? GameTargets() : null;
        private static readonly int FrameSlot = game == null ? 0 : game.Length - 1; // the last one belongs to the frame hook
        private static readonly int[] gameCalls = new int[FrameSlot + 1], gameHook = new int[FrameSlot + 1];
        private static readonly Dictionary<MethodBase, int> gameIndex = new Dictionary<MethodBase, int>();
        [ThreadStatic] private static int gameCalling; // slot + 1 of the probe's own call

        private static (MethodInfo, Action, object[]) G<A, R>(Func<A, R> f, A a) => (f.Method, () => f(a), new object[] { a });
        private static (MethodInfo, Action, object[]) G<A, B, R>(Func<A, B, R> f, A a, B b) => (f.Method, () => f(a, b), new object[] { a, b });
        private static (MethodInfo, Action, object[]) G<A, B, C, R>(Func<A, B, C, R> f, A a, B b, C c) => (f.Method, () => f(a, b, c), new object[] { a, b, c });
        private static (MethodInfo, Action, object[]) G<A, B, C, D, R>(Func<A, B, C, D, R> f, A a, B b, C c, D d) => (f.Method, () => f(a, b, c, d), new object[] { a, b, c, d });
        private static (MethodInfo, Action, object[]) G5(Func<float, float, float, float, float, float> f, float a, float b, float c, float d, float e) =>
            (f.Method, () => f(a, b, c, d, e), new object[] { a, b, c, d, e });

        private static (MethodInfo, Action, object[])[] GameTargets() => new[]
        {
            G(GenMath.RoundedHundredth, 1.234f), G(GenMath.RoundTo, 17, 5), G(GenMath.RoundTo, 1.7f, 0.5f), G(GenMath.ChanceEitherHappens, 0.2f, 0.3f),
            G(GenMath.WeightedAverage, 1f, 2f, 3f, 4f), G(GenMath.Sqrt, 2f), G5(GenMath.LerpDouble, 0f, 1f, 2f, 3f, 0.5f), G5(GenMath.LerpDoubleClamped, 0f, 1f, 2f, 3f, 0.5f),
            G(GenMath.Reflection, 1f, 2f), G5(GenMath.GetFactorInInterval, 0f, 1f, 2f, 1f, 0.5f), G5(GenMath.FlatHill, 0f, 1f, 2f, 3f, 0.5f), G(GenMath.OctileDistance, 3, 4, 10, 14),
            G(GenMath.UnboundedValueToFactor, 0.5f), G(GenMath.Min, 1f, 2f, 3f), G(GenMath.Max, 1, 2, 3), G(GenMath.PositiveMod, -3, 5),
            G(GenMath.PositiveMod, -3L, 5L), G(GenMath.PositiveMod, -3f, 5f), G(GenMath.PositiveModRemap, -30L, 7, 5), G(GenMath.AnyIntegerInRange, 0.5f, 1.5f),
            G(GenMath.InverseLerp, 0f, 2f, 1f), G(GenMath.InverseParabola, 0.5f), G(GenMath.Sign, -2f), G5(GenMath.Remap, 0.5f, 0f, 1f, 2f, 3f),
            G5(GenMath.RemapClamped, 0.5f, 0f, 1f, 2f, 3f), G(GenMath.SmoothMin, 1f, 2f, 0.5f), G(GenMath.SmoothMin, 1.0, 2.0, 0.5),
            G(GenDate.DaysPassedAt, 123456), G(GenDate.TwelfthsPassedAt, 1234567), G(GenDate.YearsPassedAt, 12345678), G(GenDate.LocalTicksOffsetFromLongitude, 30f),
            G(GenDate.HourOfDay, 123456L, 30f), G(GenDate.TicksToDays, 123456), G(GenDate.DaysToTicks, 1.5f), G(GenDate.TimeZoneAt, 30f), G(GenDate.TimeZoneFloatAt, 30f),
            G(GenTicks.TicksToSeconds, 600), G(GenTicks.SecondsToTicks, 1.5f), G(GenGeo.AngleDifferenceBetween, 10f, 350f),
            G(GenMath.SmootherStep, 0f, 1f, 0.3f), // the frame hook's
        };

        private static string Id(MethodBase m) => m.DeclaringType.FullName + "." + m.Name;

        private static void CountGame(MethodBase __originalMethod)
        {
            if (gameCalling != 0 && gameIndex.TryGetValue(__originalMethod, out int i) && gameCalling == i + 1) gameHook[i]++;
        }

        /// <summary>Calls one game method once and says whether its hook ran.</summary>
        private static bool CallGame(int i)
        {
            int had = gameHook[i];
            gameCalls[i]++;
            gameCalling = i + 1;
            try { game[i].call(); }
            finally { gameCalling = 0; }
            return gameHook[i] != had;
        }

        private static bool Heal(Harmony harmony, int i)
        {
            var prefix = new HarmonyMethod(typeof(TierProbe), nameof(CountGame));
            harmony.Unpatch(game[i].method, prefix.method);
            harmony.Patch(game[i].method, prefix: prefix);
            return CallGame(i);
        }

        // One hook put on at start-up and called in every frame of the run, like the runner's own on Root.Update.
        private static bool frameHooked;
        private static int frameSilent, frameLosses;
        private static long frameCompiled;

        private static void HookFrames()
        {
            for (int i = 0; i <= FrameSlot; i++) gameIndex[game[i].method] = i;
            new Harmony("urekd.livingworld.tierprobe").Patch(game[FrameSlot].method, prefix: new HarmonyMethod(typeof(TierProbe), nameof(CountGame)));
            frameHooked = true;
        }

        internal static void Frame()
        {
            if (!frameHooked) return;
            int calls = gameCalls[FrameSlot], runs = gameHook[FrameSlot];
            bool ran = CallGame(FrameSlot);
            long compiled = System.Runtime.JitInfo.GetCompiledMethodCount();
            if (ran && frameSilent > 0)
            {
                Log.Message($"{Tag}: frame hook runs again by itself after {frameSilent} silent frames");
                frameSilent = 0;
            }
            else if (!ran && ++frameSilent == 1)
            {
                frameLosses++;
                Log.Message($"{Tag}: frame LOST {Id(game[FrameSlot].method)}: called {calls} times before, hook ran {runs} times; methods compiled since the last frame: {compiled - frameCompiled}");
            }
            else if (!ran && frameSilent == FrameRepairAfter)
            {
                bool healed = Heal(new Harmony("urekd.livingworld.tierprobe"), FrameSlot);
                Log.Message($"{Tag}: frame HEAL after {FrameRepairAfter} silent frames: hook runs again: {healed}");
                if (healed) frameSilent = 0;
            }
            frameCompiled = compiled;
        }

        /// <summary>Reports the frame hook's measurement; a loss is a finding, not a failed plan.</summary>
        private static IEnumerable<string> FrameTotal()
        {
            Log.Message($"{Tag}: frame hook calls={gameCalls[FrameSlot]} runs={gameHook[FrameSlot]} losses={frameLosses}");
            return Array.Empty<string>();
        }

        /// <summary>
        /// Names of the methods the runtime compiles, from its own events. They arrive from another thread a little later, so a name can fall into the next round;
        /// "t3" = tier 0, "t4" = tier 1. The listener costs time itself: LIVINGWORLD_TIER_PROBE_NAMES=0 runs without it.
        /// </summary>
        private sealed class CompiledNames : EventListener
        {
            private const EventKeywords Jit = (EventKeywords)0x10;
            // Static: the base constructor already reports event sources, before this class's own fields would exist.
            private static readonly List<string> seen = new List<string>();

            protected override void OnEventSourceCreated(EventSource source)
            {
                if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Informational, Jit);
            }

            protected override void OnEventWritten(EventWrittenEventArgs e)
            {
                if (e.EventName?.StartsWith("MethodLoadVerbose", StringComparison.Ordinal) != true || e.PayloadNames == null) return;
                object Field(string name) { int at = e.PayloadNames.IndexOf(name); return at < 0 ? null : e.Payload[at]; }
                string tier = Field("MethodFlags") is uint flags ? "t" + ((flags >> 7) & 7) : "t?";
                string text = $"{Field("MethodNamespace")}.{Field("MethodName")} {tier}";
                lock (seen) seen.Add(text);
            }

            internal List<string> Take()
            {
                lock (seen)
                {
                    var taken = new List<string>(seen);
                    seen.Clear();
                    return taken;
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HotI() { I250(); I251(); I252(); I253(); I254(); I255(); I256(); I257(); I258(); I259(); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ColdI() { I250(); I251(); I252(); I253(); I254(); I255(); I256(); I257(); I258(); I259(); }

        private static void Run()
        {
            var harmony = new Harmony("urekd.livingworld.tierprobe");
            var prefix = new HarmonyMethod(typeof(TierProbe), nameof(Count));
            for (int i = 0; i < Total; i++)
            {
                string name = i < Statics ? $"S{i:000}" : i < Statics + Virtuals ? $"V{i:000}" : $"I{i:000}";
                MethodInfo target = AccessTools.Method(name[0] == 'V' ? typeof(Virtual) : typeof(TierProbe), name);
                index[target] = i;
                harmony.Patch(target, prefix: prefix);
            }
            foreach (string key in new[] { "DOTNET_TieredCompilation", "DOTNET_TieredPGO", "MONOMOD_LogToFile" })
                Log.Message($"{Tag}: {key}={Environment.GetEnvironmentVariable(key) ?? "(unset)"}");
            Log.Message($"{Tag}: cpus={Environment.ProcessorCount} runtime={Environment.Version} methods={Total} rounds={Rounds}x{CallsPerRound}");
            var lost = new int[Total]; // calls the hook has missed so far
            var receiver = new Virtual();
            for (int round = 0; round < Rounds; round++)
            {
                long compiled = System.Runtime.JitInfo.GetCompiledMethodCount();
                for (int c = 0; c < CallsPerRound; c++) CallAll(receiver);
                for (int i = 0; i < Total; i++)
                {
                    int missed = body[i] - hook[i];
                    if (missed == lost[i]) continue;
                    Log.Message($"{Tag}: r{round} {Kind(i)}{i:000} missed {missed - lost[i]} of {CallsPerRound} (total {missed} of {body[i]})");
                    lost[i] = missed;
                }
                Thread.Sleep(QuietMs); // the runtime recompiles in the background once no new code shows up
                compiled = System.Runtime.JitInfo.GetCompiledMethodCount() - compiled;
                if (round > 0 && compiled >= Total) recompilations++;
                Log.Message($"{Tag}: r{round} methods compiled: {compiled}");
            }
            ran = true;
        }

        private static char Kind(int i) => i < Statics ? 'S' : i < Statics + Virtuals ? 'V' : 'I';

        /// <summary>Reports the measurement; only a probe that did not run fails the plan.</summary>
        private static IEnumerable<string> Final()
        {
            if (!ran)
            {
                yield return $"{Tag}: the probe did not run";
                yield break;
            }
            // Without a recompilation the count of lost hooks says nothing.
            if (recompilations == 0 && Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
                yield return $"{Tag}: the methods were never recompiled, the probe saw nothing";
            foreach (char kind in "SVI")
            {
                int count = 0, silent = 0, calls = 0;
                var lengths = new SortedDictionary<int, int>();
                for (int i = 0; i < Total; i++)
                {
                    if (Kind(i) != kind) continue;
                    count++;
                    calls += body[i];
                    int missed = body[i] - hook[i];
                    if (missed == 0) continue;
                    silent++;
                    lengths[missed] = lengths.TryGetValue(missed, out int n) ? n + 1 : 1;
                }
                Log.Message($"{Tag}: kind={kind} methods={count} calls={calls} lost={silent} missed-calls=[{string.Join(", ", lengths)}]");
            }
        }

        private static void CallAll(Virtual v)
        {
            S000(); S001(); S002(); S003(); S004(); S005(); S006(); S007(); S008(); S009();
            S010(); S011(); S012(); S013(); S014(); S015(); S016(); S017(); S018(); S019();
            S020(); S021(); S022(); S023(); S024(); S025(); S026(); S027(); S028(); S029();
            S030(); S031(); S032(); S033(); S034(); S035(); S036(); S037(); S038(); S039();
            S040(); S041(); S042(); S043(); S044(); S045(); S046(); S047(); S048(); S049();
            S050(); S051(); S052(); S053(); S054(); S055(); S056(); S057(); S058(); S059();
            S060(); S061(); S062(); S063(); S064(); S065(); S066(); S067(); S068(); S069();
            S070(); S071(); S072(); S073(); S074(); S075(); S076(); S077(); S078(); S079();
            S080(); S081(); S082(); S083(); S084(); S085(); S086(); S087(); S088(); S089();
            S090(); S091(); S092(); S093(); S094(); S095(); S096(); S097(); S098(); S099();
            S100(); S101(); S102(); S103(); S104(); S105(); S106(); S107(); S108(); S109();
            S110(); S111(); S112(); S113(); S114(); S115(); S116(); S117(); S118(); S119();
            S120(); S121(); S122(); S123(); S124(); S125(); S126(); S127(); S128(); S129();
            S130(); S131(); S132(); S133(); S134(); S135(); S136(); S137(); S138(); S139();
            S140(); S141(); S142(); S143(); S144(); S145(); S146(); S147(); S148(); S149();
            S150(); S151(); S152(); S153(); S154(); S155(); S156(); S157(); S158(); S159();
            S160(); S161(); S162(); S163(); S164(); S165(); S166(); S167(); S168(); S169();
            S170(); S171(); S172(); S173(); S174(); S175(); S176(); S177(); S178(); S179();
            S180(); S181(); S182(); S183(); S184(); S185(); S186(); S187(); S188(); S189();
            S190(); S191(); S192(); S193(); S194(); S195(); S196(); S197(); S198(); S199();
            v.V200(); v.V201(); v.V202(); v.V203(); v.V204(); v.V205(); v.V206(); v.V207(); v.V208(); v.V209();
            v.V210(); v.V211(); v.V212(); v.V213(); v.V214(); v.V215(); v.V216(); v.V217(); v.V218(); v.V219();
            v.V220(); v.V221(); v.V222(); v.V223(); v.V224(); v.V225(); v.V226(); v.V227(); v.V228(); v.V229();
            v.V230(); v.V231(); v.V232(); v.V233(); v.V234(); v.V235(); v.V236(); v.V237(); v.V238(); v.V239();
            v.V240(); v.V241(); v.V242(); v.V243(); v.V244(); v.V245(); v.V246(); v.V247(); v.V248(); v.V249();
            I250(); I251(); I252(); I253(); I254(); I255(); I256(); I257(); I258(); I259();
            I260(); I261(); I262(); I263(); I264(); I265(); I266(); I267(); I268(); I269();
            I270(); I271(); I272(); I273(); I274(); I275(); I276(); I277(); I278(); I279();
            I280(); I281(); I282(); I283(); I284(); I285(); I286(); I287(); I288(); I289();
            I290(); I291(); I292(); I293(); I294(); I295(); I296(); I297(); I298(); I299();
        }

        [MethodImpl(MethodImplOptions.NoInlining)] private static void S000() => body[0]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S001() => body[1]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S002() => body[2]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S003() => body[3]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S004() => body[4]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S005() => body[5]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S006() => body[6]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S007() => body[7]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S008() => body[8]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S009() => body[9]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S010() => body[10]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S011() => body[11]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S012() => body[12]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S013() => body[13]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S014() => body[14]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S015() => body[15]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S016() => body[16]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S017() => body[17]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S018() => body[18]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S019() => body[19]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S020() => body[20]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S021() => body[21]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S022() => body[22]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S023() => body[23]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S024() => body[24]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S025() => body[25]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S026() => body[26]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S027() => body[27]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S028() => body[28]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S029() => body[29]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S030() => body[30]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S031() => body[31]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S032() => body[32]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S033() => body[33]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S034() => body[34]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S035() => body[35]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S036() => body[36]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S037() => body[37]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S038() => body[38]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S039() => body[39]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S040() => body[40]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S041() => body[41]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S042() => body[42]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S043() => body[43]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S044() => body[44]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S045() => body[45]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S046() => body[46]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S047() => body[47]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S048() => body[48]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S049() => body[49]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S050() => body[50]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S051() => body[51]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S052() => body[52]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S053() => body[53]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S054() => body[54]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S055() => body[55]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S056() => body[56]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S057() => body[57]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S058() => body[58]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S059() => body[59]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S060() => body[60]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S061() => body[61]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S062() => body[62]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S063() => body[63]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S064() => body[64]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S065() => body[65]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S066() => body[66]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S067() => body[67]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S068() => body[68]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S069() => body[69]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S070() => body[70]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S071() => body[71]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S072() => body[72]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S073() => body[73]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S074() => body[74]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S075() => body[75]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S076() => body[76]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S077() => body[77]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S078() => body[78]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S079() => body[79]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S080() => body[80]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S081() => body[81]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S082() => body[82]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S083() => body[83]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S084() => body[84]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S085() => body[85]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S086() => body[86]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S087() => body[87]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S088() => body[88]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S089() => body[89]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S090() => body[90]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S091() => body[91]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S092() => body[92]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S093() => body[93]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S094() => body[94]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S095() => body[95]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S096() => body[96]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S097() => body[97]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S098() => body[98]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S099() => body[99]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S100() => body[100]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S101() => body[101]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S102() => body[102]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S103() => body[103]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S104() => body[104]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S105() => body[105]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S106() => body[106]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S107() => body[107]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S108() => body[108]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S109() => body[109]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S110() => body[110]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S111() => body[111]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S112() => body[112]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S113() => body[113]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S114() => body[114]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S115() => body[115]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S116() => body[116]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S117() => body[117]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S118() => body[118]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S119() => body[119]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S120() => body[120]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S121() => body[121]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S122() => body[122]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S123() => body[123]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S124() => body[124]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S125() => body[125]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S126() => body[126]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S127() => body[127]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S128() => body[128]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S129() => body[129]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S130() => body[130]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S131() => body[131]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S132() => body[132]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S133() => body[133]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S134() => body[134]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S135() => body[135]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S136() => body[136]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S137() => body[137]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S138() => body[138]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S139() => body[139]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S140() => body[140]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S141() => body[141]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S142() => body[142]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S143() => body[143]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S144() => body[144]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S145() => body[145]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S146() => body[146]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S147() => body[147]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S148() => body[148]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S149() => body[149]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S150() => body[150]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S151() => body[151]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S152() => body[152]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S153() => body[153]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S154() => body[154]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S155() => body[155]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S156() => body[156]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S157() => body[157]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S158() => body[158]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S159() => body[159]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S160() => body[160]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S161() => body[161]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S162() => body[162]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S163() => body[163]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S164() => body[164]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S165() => body[165]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S166() => body[166]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S167() => body[167]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S168() => body[168]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S169() => body[169]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S170() => body[170]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S171() => body[171]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S172() => body[172]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S173() => body[173]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S174() => body[174]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S175() => body[175]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S176() => body[176]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S177() => body[177]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S178() => body[178]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S179() => body[179]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S180() => body[180]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S181() => body[181]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S182() => body[182]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S183() => body[183]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S184() => body[184]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S185() => body[185]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S186() => body[186]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S187() => body[187]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S188() => body[188]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S189() => body[189]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S190() => body[190]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S191() => body[191]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S192() => body[192]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S193() => body[193]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S194() => body[194]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S195() => body[195]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S196() => body[196]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S197() => body[197]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S198() => body[198]++;
        [MethodImpl(MethodImplOptions.NoInlining)] private static void S199() => body[199]++;

        // Without the attribute: a loss only here would mean the caller inlined the unpatched body.
        private static void I250() => body[250]++;
        private static void I251() => body[251]++;
        private static void I252() => body[252]++;
        private static void I253() => body[253]++;
        private static void I254() => body[254]++;
        private static void I255() => body[255]++;
        private static void I256() => body[256]++;
        private static void I257() => body[257]++;
        private static void I258() => body[258]++;
        private static void I259() => body[259]++;
        private static void I260() => body[260]++;
        private static void I261() => body[261]++;
        private static void I262() => body[262]++;
        private static void I263() => body[263]++;
        private static void I264() => body[264]++;
        private static void I265() => body[265]++;
        private static void I266() => body[266]++;
        private static void I267() => body[267]++;
        private static void I268() => body[268]++;
        private static void I269() => body[269]++;
        private static void I270() => body[270]++;
        private static void I271() => body[271]++;
        private static void I272() => body[272]++;
        private static void I273() => body[273]++;
        private static void I274() => body[274]++;
        private static void I275() => body[275]++;
        private static void I276() => body[276]++;
        private static void I277() => body[277]++;
        private static void I278() => body[278]++;
        private static void I279() => body[279]++;
        private static void I280() => body[280]++;
        private static void I281() => body[281]++;
        private static void I282() => body[282]++;
        private static void I283() => body[283]++;
        private static void I284() => body[284]++;
        private static void I285() => body[285]++;
        private static void I286() => body[286]++;
        private static void I287() => body[287]++;
        private static void I288() => body[288]++;
        private static void I289() => body[289]++;
        private static void I290() => body[290]++;
        private static void I291() => body[291]++;
        private static void I292() => body[292]++;
        private static void I293() => body[293]++;
        private static void I294() => body[294]++;
        private static void I295() => body[295]++;
        private static void I296() => body[296]++;
        private static void I297() => body[297]++;
        private static void I298() => body[298]++;
        private static void I299() => body[299]++;

        private class Virtual
        {
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V200() => body[200]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V201() => body[201]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V202() => body[202]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V203() => body[203]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V204() => body[204]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V205() => body[205]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V206() => body[206]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V207() => body[207]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V208() => body[208]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V209() => body[209]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V210() => body[210]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V211() => body[211]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V212() => body[212]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V213() => body[213]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V214() => body[214]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V215() => body[215]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V216() => body[216]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V217() => body[217]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V218() => body[218]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V219() => body[219]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V220() => body[220]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V221() => body[221]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V222() => body[222]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V223() => body[223]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V224() => body[224]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V225() => body[225]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V226() => body[226]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V227() => body[227]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V228() => body[228]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V229() => body[229]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V230() => body[230]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V231() => body[231]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V232() => body[232]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V233() => body[233]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V234() => body[234]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V235() => body[235]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V236() => body[236]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V237() => body[237]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V238() => body[238]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V239() => body[239]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V240() => body[240]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V241() => body[241]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V242() => body[242]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V243() => body[243]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V244() => body[244]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V245() => body[245]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V246() => body[246]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V247() => body[247]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V248() => body[248]++;
            [MethodImpl(MethodImplOptions.NoInlining)] public virtual void V249() => body[249]++;
        }
    }
}
