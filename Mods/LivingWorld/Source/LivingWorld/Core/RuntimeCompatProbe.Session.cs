using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    internal static partial class RuntimeCompatProbe
    {
        private sealed class Registration
        {
            internal MethodBase Method;
            internal string Name, Role, Phase;
            internal int Index;
            internal bool Attached, BodyBound, BodyExitBound, TickTarget, HasFinalizer;
            internal int Wrappers, Bodies, Bypasses, DispatchBodies, DispatchDays;
            internal int DispatchWrappers, DispatchBypasses;
            internal int StateIndex = -1, OriginalIndex = -1;
            internal ParameterInfo[] Parameters;
            internal string[] Classifications;
            internal ulong Outputs, Abnormal, SeenOwnerArgs, SeenWorkerArgs;
            internal long Loss;
            internal Sample FirstWorker;
            internal Point FirstWorkerPoint;
            internal bool SawWorker;
            internal bool OwnedState, PairedRole, Split;
            internal EventKey LastEntry;
            internal string SingleTarget;
            internal Dictionary<MethodBase, string> Targets = new Dictionary<MethodBase, string>();
            internal readonly Dictionary<ulong, string> Masks = new Dictionary<ulong, string>();

            internal string Target(MethodBase original) => original != null
                && Volatile.Read(ref Targets).TryGetValue(original, out string name) ? name : UnknownTarget;

            internal string Mask(ulong flags)
            {
                flags |= Outputs;
                if (flags == 0) return "";
                if (Masks.TryGetValue(flags, out string mask)) return mask;
                if (Masks.Count >= 16) return "mask-limit";
                var text = new StringBuilder();
                for (int i = 0; i < Classifications.Length; i++)
                {
                    if ((flags & (1UL << i)) == 0) continue;
                    if (text.Length > 0) text.Append('|');
                    text.Append(Num(i)).Append(':').Append(Classifications[i]);
                }
                mask = Short(text.ToString());
                Masks.Add(flags, mask);
                return mask;
            }
        }

        private struct Span
        {
            internal Session Session;
            internal Registration Probe;
            internal Sample Sample;
            internal Point Point;
            internal long Id;
            internal int Slot, Window;
            internal bool IsPhase, LiveDay, DailyArmed, DailyWork, Body, Completed;
            internal string SaveOutcome;
        }

        private struct Scope
        {
            internal Span Previous;
            internal Session Session;
            internal Registration Registration;
            internal long SaveAttempt;
        }

        private readonly record struct Sample(int Epoch, string Speed, int Window, int Tick, string Source, long Age, string Phase, int Thread, bool Main);
        private readonly record struct Point(string Callback, string Target, string Role, string Phase, int Thread, bool Main,
            string Evidence = null, string Dispatcher = null);
        private readonly record struct EventKey(string Event, Point One, Point Two, string Arguments, string Pair, string Def, string Declared, string Live, string Reason, string RegisteredTarget = null);

        private sealed record Row(EventKey Key, Sample Sample, long Count)
        {
            internal string Csv()
            {
                var key = Key;
                var sample = Sample;
                return string.Join(",", CsvText(key.Event), Num(sample.Epoch), CsvText(sample.Speed), Num(sample.Window), Num(sample.Tick),
                    CsvText(sample.Source), Num(sample.Age), CsvText(key.One.Callback), CsvText(key.One.Target), CsvText(key.One.Role),
                    CsvText(key.One.Phase), Num(key.One.Thread), key.One.Main ? "1" : "0", CsvText(key.Two.Callback), CsvText(key.Two.Target),
                    CsvText(key.Two.Role), CsvText(key.Two.Phase), Num(key.Two.Thread), key.Two.Main ? "1" : "0",
                    CsvText(key.Arguments), CsvText(key.Pair), CsvText(key.Def), CsvText(key.Declared), CsvText(key.Live),
                    CsvText(key.Reason), Num(Count), CsvText(key.One.Evidence), CsvText(key.Two.Evidence), CsvText(key.RegisteredTarget),
                    CsvText(key.One.Dispatcher), CsvText(key.Two.Dispatcher)) + "\n";
            }
        }

        private static string Num(long number) => number.ToString(CultureInfo.InvariantCulture);
        private static string Short(string value) => value?.Length > 256 ? value.Substring(0, 256) : value;

        internal static string CsvText(string value)
        {
            value = Short(value) ?? "";
            var builder = new StringBuilder(value.Length + 3);
            builder.Append('"');
            int leading = 0;
            while (leading < value.Length && (char.IsWhiteSpace(value[leading]) || UnsafeCharacter(value[leading]))) leading++;
            if (leading < value.Length && "=+-@".IndexOf(value[leading]) >= 0) builder.Append('\'');
            foreach (char ch in value)
            {
                if (UnsafeCharacter(ch)) builder.Append(' ');
                else if (ch == '"') builder.Append("\"\"");
                else builder.Append(ch);
            }
            return builder.Append('"').ToString();
        }

        private static bool UnsafeCharacter(char value) => char.IsControl(value) || char.GetUnicodeCategory(value) == UnicodeCategory.Format;

        private static string Signature(MethodBase method) => Short(method.DeclaringType?.FullName + "." + method.Name
            + "(" + string.Join(",", method.GetParameters().Select(parameter => parameter.ParameterType.FullName ?? parameter.ParameterType.Name)) + ")");

        private const int WindowLimit = 12;

        private sealed class Window
        {
            internal readonly long[] OwnerCounts = new long[TrackLimit], WorkerCounts = new long[TrackLimit];
            internal long Ticks, Days, Gap, Loss, Bounded, Expired;
            internal int First = -1, Last = -1, Speed, Epoch;
            internal bool DriverBody, TickBody;
        }

        private readonly record struct Link(Registration Registration, Sample Sample, Point Point, long Expires);

        private sealed class IdentityComparer : IEqualityComparer<object>
        {
            internal static readonly IdentityComparer Instance = new IdentityComparer();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object key) => RuntimeHelpers.GetHashCode(key);
        }

        private sealed partial class Session
        {
            private readonly Harmony harmony;
            private readonly object gate = new object();
            private readonly ConcurrentDictionary<MethodBase, Registration> callbacks = new ConcurrentDictionary<MethodBase, Registration>();
            private readonly ConcurrentDictionary<MethodBase, Registration> phases = new ConcurrentDictionary<MethodBase, Registration>();
            private readonly Registration[] tracked = new Registration[TrackLimit];
            private readonly Span[] open = new Span[TrackLimit];
            private readonly long[] openIds = new long[TrackLimit];
            private readonly long[] bodyIds = new long[TrackLimit];
            private readonly List<int> active = new List<int>(TrackLimit);
            private readonly Stack<int> free = new Stack<int>(TrackLimit);
            private readonly Dictionary<object, Link> links = new Dictionary<object, Link>(TrackLimit, IdentityComparer.Instance);
            private readonly List<object> staleLinks = new List<object>(TrackLimit);
            private readonly HashSet<EventKey> seen = new HashSet<EventKey>();
            private readonly Queue<Row> pendingDetail = new Queue<Row>();
            private readonly Queue<Row> pendingEvidence = new Queue<Row>();
            private readonly Queue<Row> pendingDispatch = new Queue<Row>();
            private readonly Queue<Row> pendingSummaries = new Queue<Row>();
            private readonly Window[] windows = Enumerable.Range(0, WindowLimit).Select(_ => new Window()).ToArray();
            private readonly string[] speedNames = { "paused", "normal", "maximum", "other" };
            private readonly long[] speedTicks = new long[4], speedDays = new long[4], speedGaps = new long[4];
            private readonly Encoding utf8 = new UTF8Encoding(false);
            private readonly int fixtureThread;
            private readonly int byteLimit;
            private readonly Func<long> timestamp;
            private int trackCount, generalRows, overlapRows, priorityOverlapRows, abnormalRows, coverageRows, phaseEvidenceRows, previewRows, finalSummaryRows, bytes, epoch, frame;
            private int drawFrame = -2, dayFrame = -1, dayThreads;
            private int dispatcherRows, otherDispatcherRows;
            internal volatile bool SawWorldAcrossDay;
            private long order, losses, expired, bounded, pendingLosses, saveAttempts;
            private sealed record SaveAttempt(long Id, string Status);
            private SaveAttempt latestSave;
            private int lastFrameTick = -1, lastFrame = -1;
            private int clockTick = -1, speedIndex = 3, speedSeen, clockVersion, windowId = -1, windowCount;
            private long clockStamp;
            private string clockSource = "unknown";
            private volatile bool finishing, perfEntered;
            private bool wroteFinal, perfInstalled, perfBound, perfRegistered;
            private int summariesWritten;
            private readonly MethodBase perfPostfix, tickMethod;
            private volatile Stream sink;
            private readonly bool backgroundWriter;
            private readonly AutoResetEvent wakeWriter = new AutoResetEvent(false);
            private readonly ManualResetEventSlim writerDone = new ManualResetEventSlim();
            private readonly Row[] witnesses = new Row[2];
            private readonly int[] witnessesWritten = new int[2];
            internal bool SerializerBound, SaverBodyBound, SaveCallBound, DailyCallBound, DailyBodyBound;
            internal MethodInfo DailyTarget;
            internal FieldInfo DailyWorkField;
            internal Func<(int Tick, int Speed)> FixtureFrameClock;
            internal string Path { get; private set; }
            internal bool CanRecord => sink != null && !finishing;
            internal volatile string SinkStatus = "Unavailable";
            internal string SaveStatus => Volatile.Read(ref latestSave)?.Status ?? "Unobserved";
            internal string PerfStatus => perfInstalled ? (perfEntered ? "Observed" : "Installed")
                : perfRegistered && !perfBound ? "BindFailed" : "Unavailable";

            internal Session(Harmony harmony, int byteLimit = ByteLimit, Func<long> timestamp = null, bool backgroundWriter = false)
            {
                this.harmony = harmony;
                this.backgroundWriter = backgroundWriter || harmony.Id == Owner;
                if (harmony.Id != Owner) fixtureThread = Environment.CurrentManagedThreadId;
                this.byteLimit = byteLimit;
                this.timestamp = timestamp ?? Stopwatch.GetTimestamp;
                perfPostfix = PerfPostfix;
                tickMethod = TickMethod;
                for (int i = TrackLimit - 1; i >= 0; i--) free.Push(i);
            }

            internal void Lose(Registration reg = null)
            {
                if (reg != null) Interlocked.Increment(ref reg.Loss);
                Interlocked.Increment(ref losses);
                int window = Volatile.Read(ref windowId);
                if (window >= 0) Interlocked.Increment(ref windows[window].Loss);
                else Interlocked.Increment(ref pendingLosses);
            }

            private void Bound(Registration reg = null)
            {
                if (reg != null) Interlocked.Increment(ref reg.Loss);
                bounded++;
                if (windowId >= 0) windows[windowId].Bounded++;
            }

            internal string Progress(bool max)
            {
                int index = max ? 2 : 1;
                return $"{Interlocked.Read(ref speedTicks[index])} ticks / {Interlocked.Read(ref speedDays[index])} days";
            }

            private Registration Track(MethodBase method, string role, string phase)
            {
                if (trackCount >= TrackLimit) { Lose(); return null; }
                var reg = new Registration
                {
                    Method = method, Name = method == null ? phase : Signature(method), Role = role, Phase = phase,
                    Index = trackCount, Parameters = method?.GetParameters() ?? Array.Empty<ParameterInfo>(),
                };
                reg.Classifications = new string[reg.Parameters.Length];
                for (int i = 0; i < reg.Parameters.Length && i < 64; i++)
                {
                    ParameterInfo parameter = reg.Parameters[i];
                    Type type = parameter.ParameterType;
                    if (type.IsByRef) type = type.GetElementType();
                    string name = parameter.Name;
                    if (name == "__state")
                    {
                        reg.StateIndex = i;
                        reg.OwnedState = OwnedState(type);
                    }
                    if (name == "__originalMethod") reg.OriginalIndex = i;
                    if (parameter.IsOut)
                    {
                        reg.Classifications[i] = "output";
                        reg.Outputs |= 1UL << i;
                    }
                    else if (!type.IsPointer && !type.GetCustomAttributesData().Any(attribute =>
                        attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute"))
                    {
                        string kind = Classify(method, parameter, type);
                        reg.Classifications[i] = kind;
                        if (kind == "missing") reg.Abnormal |= 1UL << i;
                    }
                }
                Volatile.Write(ref tracked[trackCount++], reg);
                return reg;
            }

            private static string Classify(MethodBase method, ParameterInfo parameter, Type type)
            {
                string name = parameter.Name;
                if (name == "__state")
                {
                    // These snapshots and scalar sentinels can legitimately be default after a veto or an inactive prefix.
                    return !type.IsValueType || type.IsPrimitive
                        || method.DeclaringType == typeof(Patch_Pawn_SetFaction_Roots)
                        || method.DeclaringType == typeof(Patch_GuestTracker_SetGuestStatus_Prisoners)
                        ? "default-unknown" : null;
                }
                if (Nullable.GetUnderlyingType(type) != null) return "optional-null";
                if (type.IsValueType) return null;
                if (parameter.IsOptional || name is "__exception" or "exactCulprit" or "newHost" or "newFaction"
                    or "___stock" or "startingPawns") return "optional-null";
                if (name == "__result") return "null-result";
                if (name is "__instance" or "__originalMethod" or "___pawn" or "pawn" or "parms" or "map") return "missing";
                return "null-unclassified";
            }

            // Only per-call reference states with an owning production prefix can prove a pair.
            // A bool, timestamp, Pawn, IncidentParms, or a reused collection cannot.
            private static bool OwnedState(Type type) => type == typeof(FixtureToken)
                || type == typeof(Patch_SettlementDefeatUtility_CheckDefeated.DefeatState)
                || (type.DeclaringType == typeof(Bridge) && type.Name == "ExecuteWrapper")
                || (type.DeclaringType == typeof(HospitalityCompat) && type.Name is "WorkerFrame" or "CreateFrame" or "ActivationFrame");

            internal Registration ByIndex(int index) => Volatile.Read(ref tracked[index]);
            internal Registration Phase(MethodBase method) => method != null && phases.TryGetValue(method, out var phase) ? phase : null;

            internal bool Install(MethodBase target, string prefix = null, string postfix = null, string finalizer = null,
                string transpiler = null, int finalizerPriority = Priority.Last)
            {
                if (target == null) return false;
                HarmonyMethod Hook(string name, int priority) =>
                    name == null ? null : new HarmonyMethod(ProbeMethod(name)) { priority = priority };
                try
                {
                    harmony.Patch(target, prefix: Hook(prefix, Priority.First), postfix: Hook(postfix, Priority.Last),
                        transpiler: Hook(transpiler, Priority.Last), finalizer: Hook(finalizer, finalizerPriority));
                    var info = Harmony.GetPatchInfo(target);
                    bool Has(IEnumerable<Patch> list, string name) => name == null || list.Any(p => p.owner == harmony.Id && p.PatchMethod == ProbeMethod(name));
                    return info != null && Has(info.Prefixes, prefix) && Has(info.Postfixes, postfix)
                        && Has(info.Finalizers, finalizer) && Has(info.Transpilers, transpiler);
                }
                catch
                {
                    Lose();
                    foreach (string hook in new[] { prefix, postfix, finalizer, transpiler })
                    {
                        if (hook == null) continue;
                        try { harmony.Unpatch(target, ProbeMethod(hook)); }
                        catch { }
                    }
                    return false;
                }
            }

            internal Registration Callback(MethodBase method) => callbacks.TryGetValue(method, out var callback) ? callback : null;

            internal void BindCallback(MethodInfo method, string role)
            {
                if (method == null) { Binding("callback", role, false); return; }
                if (callbacks.ContainsKey(method)) return;
                var registration = Track(method, role, null);
                if (registration == null) return;
                callbacks.TryAdd(method, registration);
                registration.Attached = Install(method, prefix: nameof(BeginCallback), finalizer: nameof(LeaveCallback),
                    transpiler: nameof(ObserveCallbackBody), finalizerPriority: Priority.First) && registration.BodyBound;
            }

            internal void BindPhase(MethodBase method, string name)
            {
                if (method != null && phases.ContainsKey(method)) return;
                var registration = Track(method, "boundary", name);
                if (registration == null) return;
                if (method != null) phases.TryAdd(method, registration);
                registration.Attached = Install(method, prefix: nameof(EnterPhase), finalizer: nameof(LeavePhase),
                    transpiler: nameof(ObservePhaseBody), finalizerPriority: Priority.First) && registration.BodyBound;
                if (!registration.Attached) Lose();
                registration.SingleTarget = method == null ? UnknownTarget : registration.Name;
            }

            internal void Binding(string role, string name, bool installed, bool disabled = false)
            {
                if (!installed && !disabled) Lose();
                lock (gate)
                {
                    var point = new Point(Short(name), UnknownTarget, role, null, 0, false);
                    QueueCoverage(point, ReadSample(null), installed ? "installed" : disabled ? "disabled" : "bind-failed", 0);
                }
            }

            internal void Inventory(string fixtureOwner = null, MethodBase fixtureTick = null)
            {
                var targets = new Dictionary<Registration, Dictionary<MethodBase, string>>();
                MethodBase expectedTick = fixtureTick ?? tickMethod;
                foreach (MethodBase target in Harmony.GetAllPatchedMethods())
                {
                    var info = Harmony.GetPatchInfo(target);
                    if (info == null) continue;
                    Add(info.Prefixes, "prefix");
                    Add(info.Postfixes, "postfix");
                    Add(info.Finalizers, "finalizer");

                    void Add(IEnumerable<Patch> patches, string role)
                    {
                        foreach (Patch patch in patches)
                        {
                            if (patch.owner != LivingWorldStartup.HarmonyId && patch.owner != PerfOwner
                                && patch.owner != HospitalityCompat.InvitationHarmonyId && patch.owner != fixtureOwner) continue;
                            if (!callbacks.TryGetValue(patch.PatchMethod, out var reg) || reg.Role != role)
                            {
                                if (patch.PatchMethod.DeclaringType?.Assembly == typeof(RuntimeCompatProbe).Assembly
                                    && patch.PatchMethod.DeclaringType.Namespace?.StartsWith("LivingWorld.Testing", StringComparison.Ordinal) != true)
                                    Binding("inventory", Signature(patch.PatchMethod), false);
                                continue;
                            }
                            if (!targets.TryGetValue(reg, out var bindings)) targets.Add(reg, bindings = new Dictionary<MethodBase, string>());
                            if (bindings.Count >= TrackLimit) { Lose(); continue; }
                            bindings[target] = Signature(target);
                            if (target.Equals(expectedTick) && (patch.owner == PerfOwner || patch.owner == fixtureOwner)) reg.TickTarget = true;
                        }
                    }
                }

                lock (gate)
                {
                    Sample sample = ReadSample(null);
                    foreach (Registration reg in tracked.Take(trackCount))
                    {
                        if (targets.TryGetValue(reg, out var bindings)) Volatile.Write(ref reg.Targets, bindings);
                        reg.SingleTarget ??= reg.Targets.Count == 1 ? reg.Targets.Values.First() : UnknownTarget;
                        if (reg.OwnedState)
                        {
                            var stateType = reg.Parameters[reg.StateIndex].ParameterType;
                            if (stateType.IsByRef) stateType = stateType.GetElementType();
                            Registration[] siblings = callbacks.Values.Where(other => other.OwnedState && other.Role != reg.Role
                                && other.Method.DeclaringType == reg.Method.DeclaringType && other.StateIndex >= 0
                                && (other.Parameters[other.StateIndex].ParameterType == stateType
                                    || other.Parameters[other.StateIndex].ParameterType.GetElementType() == stateType)).ToArray();
                            reg.PairedRole = siblings.Any(other => (other.Role == "prefix") != (reg.Role == "prefix"));
                            reg.HasFinalizer = siblings.Any(other => other.Role == "finalizer");
                        }

                        if (reg.Phase != null || reg.Targets.Count == 0)
                            Cover(reg, sample, "prepared|" + (!reg.Attached ? "bind-failed" : reg.Phase != null ? "installed" : "disabled") + "|unobserved");
                        foreach (var target in reg.Targets)
                            Cover(reg, sample, "prepared|installed|" + (reg.Attached ? "observer-bound" : "bind-failed") + "|unobserved"
                                + (reg.TickTarget && target.Key.Equals(expectedTick) ? "|exact-perflog-tick" : ""), target.Value);
                        if (!reg.Attached && reg.Targets.Count > 0) Lose();
                    }
                    var prefix = Callback(PerfPrefix);
                    var postfix = Callback(PerfPostfix);
                    perfRegistered = prefix?.TickTarget == true && postfix?.TickTarget == true;
                    perfBound = prefix?.Attached == true && postfix?.Attached == true;
                    perfInstalled = perfRegistered && perfBound;
                    AddGeneral(new EventKey("control", default, default, "", "", "", "", "", perfInstalled
                        ? "perflog-tick-pair-installed;host-entry-controls-required" : "perflog-tick-pair-unavailable"), sample);
                }
            }

            private void Cover(Registration reg, Sample sample, string reason, string target = null)
            {
                var point = new Point(reg.Name, target ?? reg.SingleTarget ?? UnknownTarget, reg.Role, reg.Phase, 0, false);
                QueueCoverage(point, sample, reason + "|slot=" + Num(reg.Index), reg.Targets.Count);
            }

            private void QueueCoverage(Point point, Sample sample, string reason, long count) =>
                QueueCoverage(new EventKey("coverage", point, default, "", "", "", "", "", reason), sample, count);

            private void QueueCoverage(EventKey key, Sample sample, long count, Registration reg = null)
            {
                if (coverageRows >= CoverageLimit) { Bound(reg); return; }
                coverageRows++;
                pendingEvidence.Enqueue(new Row(key, sample, count));
            }

            internal Span Enter(Registration reg, bool phase, ulong flags, object token, MethodBase original, bool plausiblePerfState = false)
            {
                if (finishing || !Monitor.TryEnter(gate))
                {
                    if (!finishing) Lose(reg);
                    return default;
                }
                try
                {
                    Sample sample = ReadSample(phase ? reg.Phase : localPhase.Probe?.Phase);
                    Point point = new Point(reg.Name, phase ? reg.Name : reg.Target(original), reg.Role, sample.Phase,
                        sample.Thread, sample.Main, phase ? "wrapper" : "callback-body", DispatcherName(this));
                    var span = new Span
                    {
                        Session = this, Probe = reg, Sample = sample, Point = point, IsPhase = phase,
                        Window = windowId, Id = ++order, Slot = -1,
                    };
                    int thread = ThreadBit(sample);
                    if (phase)
                        PhaseEvidence(ref reg.Wrappers, ref reg.DispatchWrappers, thread, span, "wrapper-entry");
                    else
                    {
                        string pair = Pair(reg, sample, token, point, out Point prefix);
                        var key = new EventKey("entry", point, prefix, reg.Mask(flags), pair, "", "", "", "entry-confirmed", reg.SingleTarget);
                        ref ulong seenArgs = ref (sample.Main ? ref reg.SeenOwnerArgs : ref reg.SeenWorkerArgs);
                        bool newMissing = ((flags & reg.Abnormal) & ~seenArgs) != 0;
                        seenArgs |= flags;
                        bool firstWorker = !sample.Main && !reg.SawWorker;
                        if (firstWorker)
                        {
                            reg.SawWorker = true;
                            reg.FirstWorker = sample;
                            reg.FirstWorkerPoint = point;
                        }
                        bool abnormal = firstWorker || newMissing || (pair == "split" && !reg.Split);
                        reg.Split |= pair == "split";
                        CountBody(span);
                        if (reg.Method.Equals(perfPostfix) && original != null && point.Target != UnknownTarget && reg.TickTarget
                            && sample.Main && plausiblePerfState)
                            perfEntered |= original.Equals(tickMethod) || (harmony.Id != Owner && reg.Targets.ContainsKey(original));
                        bool reserved = DispatcherEvidence(ref reg.DispatchBodies, span, key);
                        if (reserved) seen.Add(key);
                        else if (abnormal || key != reg.LastEntry)
                        {
                            AddGeneral(key, sample, abnormal, reg);
                        }
                        reg.LastEntry = key;
                    }

                    Span parent = phase ? localPhase : localCallback;
                    if (generalRows < GeneralLimit && parent.Id != 0 && parent.Sample.Epoch == sample.Epoch)
                        AddGeneral(new EventKey("nesting", point, parent.Point, "", "", "", "", "", ""), sample);
                    ObserveOverlaps(span, reclaim: true);
                    if (active.Count + links.Count >= TrackLimit) { Bound(reg); return span; }
                    span.Slot = free.Pop();
                    open[span.Slot] = span;
                    Volatile.Write(ref bodyIds[span.Slot], !phase && reg.BodyExitBound ? span.Id : 0);
                    Volatile.Write(ref openIds[span.Slot], span.Id);
                    active.Add(span.Slot);
                    return span;
                }
                finally { Monitor.Exit(gate); }
            }

            private static int ThreadBit(Sample sample) => sample.Main ? 1 : 2;

            private void PhaseEvidence(ref int threads, ref int dispatchThreads, int thread, Span span, string reason)
            {
                bool dispatched = span.Point.Dispatcher != UnknownDispatcher;
                if (((dispatched ? dispatchThreads : threads) & thread) != 0) return;
                var key = new EventKey("phase", span.Point, default, "", "", "", "", "", reason + "|slot=" + Num(span.Probe.Index));
                if (dispatched)
                {
                    DispatcherEvidence(ref dispatchThreads, span, key);
                    return;
                }
                threads |= thread;
                if (phaseEvidenceRows >= PhaseEvidenceLimit) { Bound(span.Probe); return; }
                phaseEvidenceRows++;
                pendingEvidence.Enqueue(new Row(key, span.Sample, 1));
            }

            private bool DispatcherEvidence(ref int threads, Span span, EventKey key)
            {
                if (span.Point.Dispatcher == UnknownDispatcher) return false;
                int thread = ThreadBit(span.Sample);
                if ((threads & thread) != 0) return false;
                threads |= thread;
                if (dispatcherRows >= DispatcherEvidenceLimit) { Bound(span.Probe); return false; }
                // 22 slots cover the three world/component/daily phase observations, a live day
                // return and PerfLog's callback, each on the owner and on a worker.
                if (!(span.IsPhase && span.Probe.Phase is "world" or "component" or "daily") && !span.Probe.Method.Equals(perfPostfix))
                {
                    if (otherDispatcherRows >= DispatcherEvidenceLimit - 22) { Bound(span.Probe); return false; }
                    otherDispatcherRows++;
                }
                dispatcherRows++;
                pendingDispatch.Enqueue(new Row(key, span.Sample, 1));
                return true;
            }

            private void CountBody(Span span)
            {
                if (windowId < 0) return;
                Window window = windows[windowId];
                (span.Sample.Main ? window.OwnerCounts : window.WorkerCounts)[span.Probe.Index]++;
            }

            private void ObserveOverlaps(Span span, bool reclaim)
            {
                if (!reclaim && overlapRows >= OverlapLimit - PriorityOverlapLimit && priorityOverlapRows >= PriorityOverlapLimit) return;
                for (int i = active.Count - 1; i >= 0; i--)
                {
                    int slot = active[i];
                    Span other = open[slot];
                    if (Volatile.Read(ref openIds[slot]) != other.Id || other.Sample.Epoch != span.Sample.Epoch || order - other.Id >= PairLifetime)
                    {
                        if (!reclaim) continue;
                        if (Interlocked.Exchange(ref openIds[slot], 0) != 0) RecordExpiry();
                        open[slot] = default;
                        active[i] = active[active.Count - 1];
                        active.RemoveAt(active.Count - 1);
                        free.Push(slot);
                        continue;
                    }
                    if (other.Sample.Thread == span.Sample.Thread) continue;
                    Point one = OverlapPoint(span);
                    Point two = OverlapPoint(other);
                    bool priority = IsSensitiveBody(one) && (IsSensitiveBody(two) || two.Evidence == "callback-body")
                        || IsSensitiveBody(two) && one.Evidence == "callback-body";
                    // Deduplicate by endpoint and owner status. The row retains the actual threads of the first overlap.
                    var key = new EventKey("overlap", one, two, "", "", "", "", "", priority ? "named-body-overlap" : "concurrent-spans");
                    var identity = key with { One = key.One with { Thread = 0 }, Two = key.Two with { Thread = 0 } };
                    AddGeneral(key, span.Sample, reg: span.Probe, priorityOverlap: priority, identity: identity);
                }
            }

            private Point OverlapPoint(Span span)
            {
                if (span.Point.Evidence is not ("body" or "callback-body")) return span.Point;
                if (!span.Probe.BodyExitBound) return span.Point with { Evidence = "body-exit-unobserved" };
                bool activeBody = span.Slot < 0 || Volatile.Read(ref bodyIds[span.Slot]) == span.Id;
                return activeBody ? span.Point : span.Point with { Evidence = "body-returned" };
            }

            internal void EndBody(Span span)
            {
                if (span.Id != 0 && span.Slot >= 0) Interlocked.CompareExchange(ref bodyIds[span.Slot], 0, span.Id);
            }

            private static bool IsSensitiveBody(Point point) => point.Evidence == "body"
                && point.Phase is "world" or "component" or "daily" or "save" or "pawn-gc" or "redress" or "pawn-generate"
                    or "death" or "faction" or "guest" or "road-tick" or "road-edge" or "party-tick" or "object-add" or "object-remove";

            private void RecordExpiry()
            {
                expired++;
                if (windowId >= 0) windows[windowId].Expired++;
            }

            private string Pair(Registration reg, Sample sample, object token, Point target, out Point prefix)
            {
                prefix = default;
                if (links.Count > 0 && order % 256 == 0)
                {
                    foreach (var candidate in links)
                        if (candidate.Value.Expires <= order) staleLinks.Add(candidate.Key);
                    foreach (object stale in staleLinks) { links.Remove(stale); RecordExpiry(); }
                    staleLinks.Clear();
                }
                if (!reg.PairedRole) return reg.StateIndex >= 0 && reg.Role != "prefix" ? "unknown-pair" : "none";
                if (reg.Role == "prefix" || !reg.OwnedState) return "unknown-pair";
                if (token == null) return "unpaired";
                if (!links.TryGetValue(token, out Link link) || link.Registration.Method.DeclaringType != reg.Method.DeclaringType
                    || link.Expires <= order || link.Sample.Epoch != sample.Epoch
                    || (link.Point.Target != UnknownTarget && target.Target != UnknownTarget && link.Point.Target != target.Target))
                    return "unknown-pair";
                if (reg.Role == "finalizer" || !reg.HasFinalizer) links.Remove(token);
                prefix = link.Point;
                return link.Sample.Thread == sample.Thread ? "paired" : "split";
            }

            internal void PrefixReturned(Span span, object token)
            {
                if (!span.Probe.PairedRole || token == null) return;
                if (!Monitor.TryEnter(gate)) { Lose(); return; }
                try
                {
                    if (span.Sample.Epoch != epoch) return;
                    if (links.Count + active.Count >= TrackLimit) { Bound(); return; }
                    if (!links.ContainsKey(token)) links.Add(token, new Link(span.Probe, span.Sample, span.Point, order + PairLifetime));
                }
                finally { Monitor.Exit(gate); }
            }

            internal void KnownMissing(int id, bool defaultState)
            {
                string dispatch = DispatcherName(this);
                int slot = dispatch == UnknownDispatcher ? 0 : 1;
                if (finishing || Volatile.Read(ref witnesses[slot]) != null) return;
                Sample sample = ReadSample(localPhase.Probe?.Phase);
                var point = new Point(ByIndex(id)?.Name ?? "PerfLog.Postfix(Int64,MethodBase)", UnknownTarget,
                    "postfix", sample.Phase, sample.Thread, sample.Main, "callback-body", dispatch);
                string arguments = defaultState ? "0:default-unknown|1:missing" : "1:missing";
                var key = new EventKey("perflog-missing-input", point, default, arguments, "unknown-pair", "", "", "", "missing-original-method");
                Interlocked.CompareExchange(ref witnesses[slot], new Row(key, sample, 1), null);
            }

            internal void Mark(string name, string reason)
            {
                if (!Monitor.TryEnter(gate)) { Lose(); return; }
                try { AddGeneral(new EventKey(name, default, default, "", "", "", "", "", reason), ReadSample(localPhase.Probe?.Phase)); }
                finally { Monitor.Exit(gate); }
            }

            internal void Declaration(string name, IncidentDef def)
            {
                if (def != null) Worker(def, null);
                else if (Monitor.TryEnter(gate))
                {
                    try { AddGeneral(new EventKey("worker", default, default, "", "", name, "", "", "def-missing"), ReadSample(null), abnormal: true); }
                    finally { Monitor.Exit(gate); }
                }
                else Lose();
            }

            internal void Worker(IncidentDef def, IncidentWorker worker)
            {
                if (finishing || def == null || (def != IncidentDefOf.RaidEnemy && def != IncidentDefOf.TraderCaravanArrival
                    && def != IncidentDefOf.VisitorGroup && def != IncidentDefOf.RaidFriendly)) return;
                if (!Monitor.TryEnter(gate)) { Lose(); return; }
                try
                {
                    string reason = worker == null ? "live-unobserved" : "live-observed";
                    Sample sample = ReadSample(localPhase.Probe?.Phase);
                    Point point = worker == null ? default : new Point(null, null, null, sample.Phase, sample.Thread, sample.Main,
                        Dispatcher: DispatcherName(this));
                    var key = new EventKey("worker", point, default, "", "", Short(def.defName), Short(def.workerClass?.FullName),
                        Short(worker?.GetType().FullName), reason);
                    AddGeneral(key, sample, abnormal: true, identity: key with { One = point with { Thread = 0 } });
                }
                finally { Monitor.Exit(gate); }
            }

            internal long BeginSave()
            {
                long id = Interlocked.Increment(ref saveAttempts);
                UpdateSave(id, "Pending");
                return id;
            }

            private void UpdateSave(long id, string status)
            {
                var next = new SaveAttempt(id, status);
                SaveAttempt previous;
                do
                {
                    previous = Volatile.Read(ref latestSave);
                    if (previous != null && previous.Id > id) return;
                }
                while (Interlocked.CompareExchange(ref latestSave, next, previous) != previous);
            }

            internal void EndSave(long id, Span span, bool ran, Exception error)
            {
                string outcome = span.Id == 0 ? "ObservationLost"
                    : span.SaveOutcome ?? (!ran && !span.Body && error == null ? "Skipped" : "Unconfirmed");
                UpdateSave(id, outcome);
                if (span.Id == 0 || finishing) return;
                RecordSave(id, span.Probe, span.Point, span.Sample, outcome);
            }

            internal void ObserveUnenteredSave(Registration reg, bool ran, Exception error)
            {
                long id = Interlocked.Increment(ref saveAttempts);
                string outcome = !ran && error == null ? "Skipped" : "ObservationLost";
                UpdateSave(id, outcome);
                Sample sample = ReadSample("save");
                var point = new Point(reg.Name, reg.Name, reg.Role, sample.Phase, sample.Thread, sample.Main,
                    "finalizer-only", DispatcherName(this));
                RecordSave(id, reg, point, sample, outcome);
            }

            private void RecordSave(long id, Registration reg, Point point, Sample sample, string outcome)
            {
                if (!Monitor.TryEnter(gate)) { Lose(reg); return; }
                try
                {
                    AddGeneral(new EventKey("save", point, default, "", "", "", "", "",
                        outcome + "|attempt=" + Num(id)), sample, abnormal: true, reg: reg);
                }
                finally { Monitor.Exit(gate); }
            }

            internal void Leave(Span span, bool ran)
            {
                if (span.Slot >= 0) Interlocked.CompareExchange(ref openIds[span.Slot], 0, span.Id);
                if (!span.IsPhase || finishing || (ran && !span.Completed && span.Probe.Phase != "world-draw")) return;
                if (!Monitor.TryEnter(gate)) { Lose(span.Probe); return; }
                try
                {
                    string phase = span.Probe.Phase;
                    int thread = ThreadBit(span.Sample);
                    if (!ran && !span.Body)
                        PhaseEvidence(ref span.Probe.Bypasses, ref span.Probe.DispatchBypasses, thread,
                            span with { Point = span.Point with { Evidence = "bypass" } }, "original-skipped");
                    if (span.Sample.Epoch != epoch) return;
                    if (span.LiveDay && span.Completed)
                    {
                        if (span.Window >= 0) windows[span.Window].Days++;
                        int speed = Array.IndexOf(speedNames, span.Sample.Speed);
                        if (speed >= 0) speedDays[speed]++;
                        if (drawFrame == frame - 1 || drawFrame == frame) dayFrame = frame;
                        var key = new EventKey("day", span.Point, default, "", "", "", "", "", "live-body-returned");
                        if (span.Point.Dispatcher != UnknownDispatcher) DispatcherEvidence(ref span.Probe.DispatchDays, span, key);
                        else if ((dayThreads & thread) == 0)
                        {
                            dayThreads |= thread;
                            QueueCoverage(key, span.Sample, 1, span.Probe);
                        }
                        else AddGeneral(key, span.Sample, reg: span.Probe);
                    }
                    if (phase == "world-draw" && span.Sample.Main && span.Body)
                    {
                        drawFrame = frame;
                        if (dayFrame >= 0 && frame >= dayFrame && frame <= dayFrame + 1 && !SawWorldAcrossDay)
                        {
                            SawWorldAcrossDay = true;
                            QueueCoverage(new EventKey("world-view", span.Point, default, "", "", "", "", "",
                                "draw-across-live-day"), span.Sample, 1, span.Probe);
                        }
                    }
                }
                finally { Monitor.Exit(gate); }
            }

            internal bool OnOwner => IsOwner;

            private bool IsOwner => fixtureThread == 0 ? UnityData.IsInMainThread : Environment.CurrentManagedThreadId == fixtureThread;

            internal void SampleFrame()
            {
                if (!IsOwner || finishing) return;
                frame++;
                if (!Monitor.TryEnter(gate)) { Lose(); return; }
                try { ReadOwnerFrame(); }
                finally { Monitor.Exit(gate); }
            }

            internal void Publish(ref Span span)
            {
                string phase = span.Probe.Phase;
                if (finishing) return;
                if (span.Sample.Main && phase == "frame") frame++;
                span.Point = span.Point with { Evidence = "body", Dispatcher = DispatcherName(this) };
                if (!Monitor.TryEnter(gate)) { Lose(span.Probe); return; }
                try
                {
                    if (phase == "world-ready") ResetEpoch(epoch + 1);
                    if (span.Sample.Main)
                    {
                        if (phase == "frame") ReadOwnerFrame();
                        else if (phase is "single-tick" or "world" or "component") PublishOwnerTick(phase);
                    }
                    if (span.LiveDay && span.Sample.Epoch != epoch) span.LiveDay = false;
                    span.Sample = ReadSample(phase);
                    span.Window = windowId;
                    PhaseEvidence(ref span.Probe.Bodies, ref span.Probe.DispatchBodies, ThreadBit(span.Sample), span, "body-entry");
                    CountBody(span);
                    if (windowId >= 0)
                    {
                        Window window = windows[windowId];
                        if (phase == "driver") window.DriverBody = true;
                        if (phase == "single-tick") window.TickBody = true;
                    }
                    if (span.Slot >= 0 && Volatile.Read(ref openIds[span.Slot]) == span.Id)
                    {
                        open[span.Slot] = span;
                        if (span.Probe.BodyExitBound) Volatile.Write(ref bodyIds[span.Slot], span.Id);
                    }
                    ObserveOverlaps(span, reclaim: false);
                }
                finally { Monitor.Exit(gate); }
            }

            private void ReadOwnerFrame()
            {
                if (FixtureFrameClock != null)
                {
                    var (tick, speed) = FixtureFrameClock();
                    PublishFrame(tick, speed, "frame");
                    return;
                }
                TickManager manager = Current.Game == null ? null : Find.TickManager;
                if (manager == null || SimClock.InHistory)
                {
                    PublishFrame(-1, 3, "unknown");
                    return;
                }
                TimeSpeed speedSetting = manager.ForcePaused ? TimeSpeed.Paused : manager.CurTimeSpeed;
                int index = speedSetting == TimeSpeed.Paused ? 0 : speedSetting == TimeSpeed.Normal ? 1 : speedSetting >= TimeSpeed.Superfast ? 2 : 3;
                PublishFrame(manager.TicksGame, index, "frame");
            }

            private void PublishOwnerTick(string phase)
            {
                TickManager manager = FixtureFrameClock == null && Current.Game != null ? Find.TickManager : null;
                if (manager == null || SimClock.InHistory) return;
                Interlocked.Increment(ref clockVersion);
                try { SetClock(manager.TicksGame, phase); }
                finally { Interlocked.Increment(ref clockVersion); }
            }

            private void SetClock(int tick, string source)
            {
                clockTick = tick;
                clockSource = source;
                clockStamp = timestamp();
            }

            private void ResetEpoch(int world)
            {
                Interlocked.Increment(ref clockVersion);
                epoch = world;
                links.Clear();
                windowId = -1;
                speedIndex = 3;
                lastFrameTick = -1;
                lastFrame = -1;
                drawFrame = -2;
                dayFrame = -1;
                SetClock(-1, "unknown");
                Interlocked.Increment(ref clockVersion);
            }

            private void PublishFrame(int tick, int index, string source)
            {
                Interlocked.Increment(ref clockVersion);
                try
                {
                    bool requested = index is 1 or 2;
                    bool sameSegment = index == speedIndex && lastFrameTick >= 0 && tick >= lastFrameTick
                        && (source == "fixture" || frame == lastFrame + 1);
                    if (!requested || tick < 0) windowId = -1;
                    else if (!sameSegment)
                    {
                        if (windowCount < WindowLimit)
                        {
                            Window started = windows[windowCount];
                            started.Epoch = epoch;
                            started.Speed = index;
                            windowId = windowCount++;
                        }
                        else { windowId = -1; Bound(); }
                    }
                    if (requested && tick >= 0)
                    {
                        int delta = sameSegment ? tick - lastFrameTick : 0;
                        int gap = Math.Max(0, delta - 1);
                        speedTicks[index] += delta;
                        speedGaps[index] += gap;
                        if (windowId >= 0)
                        {
                            Window window = windows[windowId];
                            if (window.First < 0) window.First = tick;
                            window.Last = tick;
                            window.Ticks += delta;
                            window.Gap += gap;
                        }
                    }
                    speedIndex = index;
                    lastFrameTick = tick;
                    lastFrame = frame;
                    SetClock(tick, source);
                }
                finally { Interlocked.Increment(ref clockVersion); }

                int speedBit = 1 << index;
                if (tick >= 0 && (speedSeen & speedBit) == 0)
                {
                    speedSeen |= speedBit;
                    Sample sample = ReadSample(source);
                    var point = new Point("", "", "", sample.Phase, sample.Thread, sample.Main);
                    AddGeneral(new EventKey("speed", point, default, "", "", "", "", "", "owner-speed-observed"), sample, abnormal: true);
                }
            }

            private Sample ReadSample(string phase, bool? main = null)
            {
                int version = Volatile.Read(ref clockVersion);
                int tick = Volatile.Read(ref clockTick);
                long stamp = Volatile.Read(ref clockStamp);
                string source = Volatile.Read(ref clockSource);
                int speed = Volatile.Read(ref speedIndex);
                int world = Volatile.Read(ref epoch);
                int window = Volatile.Read(ref windowId);
                if ((version & 1) != 0 || version != Volatile.Read(ref clockVersion))
                {
                    tick = -1;
                    source = "unknown";
                    window = -1;
                }
                long age = tick < 0 ? -1 : Math.Max(0, (long)((timestamp() - stamp) * (1000.0 / Stopwatch.Frequency)));
                return new Sample(world, window >= 0 ? windows[window].Speed == 1 ? "normal" : "maximum" : speedNames[speed],
                    window + 1, tick, source, age, phase ?? "outside", Environment.CurrentManagedThreadId, main ?? IsOwner);
            }

            private void AddGeneral(EventKey key, Sample sample, bool abnormal = false, Registration reg = null,
                bool priorityOverlap = false, EventKey? identity = null)
            {
                EventKey dedup = identity ?? key;
                if (seen.Contains(dedup)) return;
                if (abnormal)
                {
                    if (abnormalRows >= AbnormalLimit) { Bound(reg); return; }
                    abnormalRows++;
                }
                else if (priorityOverlap)
                {
                    if (priorityOverlapRows >= PriorityOverlapLimit) { Bound(reg); return; }
                    priorityOverlapRows++;
                }
                else if (key.Event == "overlap")
                {
                    if (overlapRows >= OverlapLimit - PriorityOverlapLimit) { Bound(reg); return; }
                    overlapRows++;
                }
                else
                {
                    if (generalRows >= GeneralLimit) { Bound(reg); return; }
                    generalRows++;
                }
                seen.Add(dedup);
                var queue = abnormal || priorityOverlap ? pendingEvidence : pendingDetail;
                queue.Enqueue(new Row(key, sample, 1));
            }

            internal bool HasWitness => Volatile.Read(ref witnesses[0]) != null || Volatile.Read(ref witnesses[1]) != null;

            internal void UseFixtureSink(Stream stream)
            {
                try
                {
                    sink = stream;
                    StartSink();
                }
                catch { FailSink(); }
            }

            private void StartSink()
            {
                if (!Write(Header, byteLimit)) throw new IOException("Trace header exceeds byte budget.");
                sink.Flush();
                SinkStatus = "Recording";
                if (backgroundWriter)
                    new Thread(WriteLoop) { IsBackground = true, Name = "Living World trace writer" }.Start();
            }

            private void WriteLoop()
            {
                try
                {
                    while (sink != null)
                    {
                        wakeWriter.WaitOne();
                        if (finishing)
                        {
                            WriteFinal();
                            break;
                        }
                        Drain(FrameBatch);
                        UpdatePreviewStatus();
                    }
                }
                catch { FailSink(); }
                finally { writerDone.Set(); }
            }

            internal void RequestDrain()
            {
                if (sink == null || finishing || PendingCount() == 0) return;
                if (backgroundWriter) wakeWriter.Set();
                else
                {
                    Drain(FrameBatch);
                    UpdatePreviewStatus();
                }
            }

            internal bool WaitForWriter() => writerDone.Wait(TimeSpan.FromSeconds(3));
            internal void WithRecordingGate(Action action) { lock (gate) action(); }

            internal void FixtureClock(int tick, int world, int speed = 1)
            {
                lock (gate)
                {
                    if (world != epoch) ResetEpoch(world);
                    PublishFrame(tick, speed, "fixture");
                }
            }

            internal void Open(string folder)
            {
                if (sink != null || Path != null) return;
                try
                {
                    Directory.CreateDirectory(folder);
                    string stem = "runtime-compat-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                    for (int i = 0; i < 8; i++)
                    {
                        string path = System.IO.Path.Combine(folder, stem + (i == 0 ? "" : "-" + Num(i)) + ".csv");
                        try
                        {
                            sink = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                            Path = path;
                            StartSink();
                            return;
                        }
                        catch (IOException) when (sink == null && File.Exists(path)) { }
                    }
                }
                catch { FailSink(); }
            }

            private bool Write(string line, int limit)
            {
                byte[] buffer = utf8.GetBytes(line);
                if (buffer.Length > limit - bytes) { Lose(); return false; }
                sink.Write(buffer);
                bytes += buffer.Length;
                return true;
            }

            private void Drain(int limit)
            {
                if (sink == null) return;
                try
                {
                    bool any = false;
                    // Limit earlier detail writes so evidence queued later still has room.
                    int evidenceLimit = byteLimit - TerminalReserveBytes;
                    int detailLimit = evidenceLimit / 2;
                    for (int slot = 0; slot < witnesses.Length && limit > 0; slot++)
                    {
                        if (Volatile.Read(ref witnesses[slot]) is not { } known || Volatile.Read(ref witnessesWritten[slot]) != 0) continue;
                        Write(known.Csv(), byteLimit - StatusReserveBytes);
                        Volatile.Write(ref witnessesWritten[slot], 1);
                        limit--;
                        any = true;
                    }
                    while (limit-- > 0 && Monitor.TryEnter(gate))
                    {
                        Row next;
                        int ceiling = evidenceLimit;
                        try
                        {
                            if (pendingDispatch.Count > 0) next = pendingDispatch.Dequeue();
                            else if (pendingSummaries.Count > 0) next = pendingSummaries.Dequeue();
                            else if (pendingEvidence.Count > 0) next = pendingEvidence.Dequeue();
                            else if (pendingDetail.Count > 0)
                            {
                                next = pendingDetail.Dequeue();
                                ceiling = detailLimit;
                            }
                            else break;
                        }
                        finally { Monitor.Exit(gate); }
                        Write(next.Csv(), ceiling);
                        any = true;
                    }
                    if (any) sink.Flush();
                }
                catch { FailSink(); }
            }

            private void Summaries(bool final)
            {
                if (!Monitor.TryEnter(gate)) { Lose(); return; }
                try
                {
                    if (final)
                    {
                        for (int speed = 1; speed <= 2; speed++)
                        {
                            Sample sample = ReadSample(null, main: false) with { Speed = speedNames[speed], Window = 0, Source = "frame", Age = -1 };
                            Summary(sample, $"speed-total|frame-unsampled-ticks={speedGaps[speed]}|days={speedDays[speed]}", speedTicks[speed], final: true);
                        }
                    }
                    for (int i = final ? 0 : summariesWritten; i < windowCount; i++)
                    {
                        var window = windows[i];
                        Sample at = ReadSample(null, main: false) with
                        {
                            Epoch = window.Epoch, Speed = speedNames[window.Speed], Window = i + 1, Tick = window.Last,
                            Source = "frame", Age = -1,
                        };
                        string totals = $"first={window.First}|frame-unsampled-ticks={window.Gap}|days={window.Days}|lost={Interlocked.Read(ref window.Loss)}"
                            + $"|bounded={window.Bounded}|expired={window.Expired}";
                        Summary(at, totals, window.Ticks, final);
                        string coverage = "driver=" + Delivery(window.DriverBody) + "|single-tick=" + Delivery(window.TickBody);
                        Summary(at, coverage, 0, final);
                    }
                    // Emit totals for every window before detailed counts compete for the remaining rows.
                    for (int i = final ? 0 : summariesWritten; i < windowCount; i++)
                    {
                        var window = windows[i];
                        Sample at = ReadSample(null, main: false) with { Epoch = window.Epoch, Speed = speedNames[window.Speed], Window = i + 1,
                            Tick = window.Last, Source = "frame", Age = -1 };
                        var counts = new StringBuilder();
                        foreach (Registration reg in tracked.Take(trackCount))
                        {
                            long owner = window.OwnerCounts[reg.Index], worker = window.WorkerCounts[reg.Index];
                            if (owner == 0 && worker == 0) continue;
                            string part = Num(reg.Index) + "=" + Num(owner) + "/" + Num(worker) + "|";
                            if (counts.Length + part.Length > 216)
                            {
                                Summary(at, "body-counts-by-slot(owner/worker)|" + counts, 0, final);
                                counts.Clear();
                            }
                            counts.Append(part);
                        }
                        if (counts.Length > 0) Summary(at, "body-counts-by-slot(owner/worker)|" + counts, 0, final);
                    }
                    if (!final) summariesWritten = Math.Max(0, windowCount - 1);
                }
                finally { Monitor.Exit(gate); }

                static string Delivery(bool observed) => observed ? "body-observed" : "body-unobserved-or-bypassed";
            }

            private void Summary(Sample at, string reason, long count, bool final)
            {
                ref int rows = ref (final ? ref finalSummaryRows : ref previewRows);
                if (rows >= (final ? FinalSummaryLimit : PreviewSummaryLimit)) { Bound(); return; }
                rows++;
                pendingSummaries.Enqueue(new Row(new EventKey("summary", default, default, "", "", "", "", "", reason), at, count));
            }

            private void CallbackEvidence()
            {
                if (!Monitor.TryEnter(gate)) { Lose(); return; }
                try
                {
                    for (int i = 0; i < Math.Min(trackCount, CallbackEvidenceLimit); i++)
                    {
                        Registration reg = tracked[i];
                        long lost = Interlocked.Read(ref reg.Loss);
                        if (!reg.SawWorker && reg.SeenOwnerArgs == 0 && reg.SeenWorkerArgs == 0 && lost == 0) continue;
                        var point = reg.SawWorker ? reg.FirstWorkerPoint : new Point(reg.Name, null, reg.Role, reg.Phase, 0, false);
                        var sample = reg.SawWorker ? reg.FirstWorker : new Sample(0, null, 0, -1, null, -1, null, 0, false);
                        string reason = $"slot={i}|lost={lost}|point={(reg.SawWorker ? "first-worker" : "none")}"
                            + "|argument-union=launch-all-targets(hex-owner/worker)";
                        var key = new EventKey("callback-coverage", point, default, ArgumentEvidence(reg), "", "", "", "", reason, reg.SingleTarget);
                        pendingSummaries.Enqueue(new Row(key, sample, lost));
                    }
                }
                finally { Monitor.Exit(gate); }
            }

            private static string ArgumentEvidence(Registration reg)
            {
                ulong all = reg.SeenOwnerArgs | reg.SeenWorkerArgs;
                if (all == 0) return "";
                var text = new StringBuilder();
                foreach (string kind in new[] { "missing", "default-unknown", "optional-null", "null-result", "null-unclassified" })
                {
                    ulong slots = 0;
                    for (int i = 0; i < reg.Classifications.Length && i < 64; i++)
                        if (reg.Classifications[i] == kind) slots |= 1UL << i;
                    ulong owner = slots & reg.SeenOwnerArgs, worker = slots & reg.SeenWorkerArgs;
                    if ((owner | worker) != 0) text.Append(kind).Append(':').Append(owner.ToString("X", CultureInfo.InvariantCulture))
                        .Append('/').Append(worker.ToString("X", CultureInfo.InvariantCulture)).Append('|');
                }
                return text.ToString();
            }

            private int PendingCount()
            {
                if (!Monitor.TryEnter(gate)) return -1;
                try
                {
                    return pendingDetail.Count + pendingEvidence.Count + pendingDispatch.Count + pendingSummaries.Count
                        + (Volatile.Read(ref witnesses[0]) != null && Volatile.Read(ref witnessesWritten[0]) == 0 ? 1 : 0)
                        + (Volatile.Read(ref witnesses[1]) != null && Volatile.Read(ref witnessesWritten[1]) == 0 ? 1 : 0);
                }
                finally { Monitor.Exit(gate); }
            }

            private bool HasLoss => Interlocked.Read(ref losses) != 0 || Interlocked.Read(ref bounded) != 0 || Interlocked.Read(ref expired) != 0;

            private void UpdatePreviewStatus()
            {
                if (sink == null || finishing) return;
                SinkStatus = HasLoss ? "Partial" : PendingCount() == 0 ? "Preview" : "Recording";
            }

            internal void FlushWindow()
            {
                if (backgroundWriter) { RequestDrain(); return; }
                Summaries(final: false);
                Drain(TrackLimit);
                UpdatePreviewStatus();
            }

            internal void Finish()
            {
                if (sink == null || finishing) return;
                finishing = true;
                if (!backgroundWriter) { WriteFinal(); return; }
                wakeWriter.Set();
                // A stalled diagnostic disk may outlive the game. Give it a short chance to finish.
                if (!writerDone.Wait(TimeSpan.FromMilliseconds(100)) && SinkStatus != "Unavailable")
                    SinkStatus = "Partial";
            }

            private void WriteFinal()
            {
                if (wroteFinal || sink == null) return;
                wroteFinal = true;
                Summaries(final: true);
                CallbackEvidence();
                Drain(1_023);
                if (sink == null) return;
                try
                {
                    int remaining = PendingCount();
                    long dropped = Interlocked.Read(ref losses);
                    SaveAttempt save = Volatile.Read(ref latestSave);
                    string reason = $"queued={remaining}|bounded={bounded}|expired={expired}|outside-window-loss={pendingLosses}"
                        + $"|perflog={PerfStatus}|save={save?.Status ?? "Unobserved"}|attempt={save?.Id ?? 0}|world-view={SawWorldAcrossDay}";
                    string result = remaining == 0 && !HasLoss ? "Finalized" : "Partial";
                    var key = new EventKey("status", default, default, "", "", "", "", "", result + "|" + reason);
                    if (!Write(new Row(key, ReadSample(null, main: false), dropped).Csv(), byteLimit)) { FailSink(); return; }
                    sink.Flush();
                    sink.Dispose();
                    sink = null;
                    SinkStatus = result;
                }
                catch { FailSink(); }
            }

            private void FailSink()
            {
                Stream failed = sink;
                sink = null;
                SinkStatus = "Unavailable";
                finishing = true;
                try { failed?.Dispose(); }
                catch { }
            }
        }
    }
}
