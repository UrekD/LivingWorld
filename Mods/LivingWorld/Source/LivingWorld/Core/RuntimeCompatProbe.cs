using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Xml;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>Enabled-only, passive observations. The recorder stores scalar samples and never reads gameplay objects when draining.</summary>
    internal static partial class RuntimeCompatProbe
    {
        internal const string Owner = "urekd.livingworld.runtime-compat";
        private const string PerfOwner = "urekd.livingworld.perflog";
        private const int TrackLimit = 256;
        // The row budgets plus two dedicated PerfLog witnesses and final status total 1,024.
        private const int GeneralLimit = 75;
        private const int DispatcherEvidenceLimit = 48;
        private const int OverlapLimit = 50;
        private const int PriorityOverlapLimit = 20;
        private const int AbnormalLimit = 52;
        private const int PhaseEvidenceLimit = 252; // 42 boundaries × wrapper/body/bypass × owner/worker
        private const int CallbackEvidenceLimit = TrackLimit;
        private const int CoverageLimit = 192;
        private const int PreviewSummaryLimit = 24;
        private const int FinalSummaryLimit = 72;
        private const int ByteLimit = 8 * 1024 * 1024;
        // Each PerfLog witness has at most three variable 256-character fields. Leave room
        // for both in UTF-8 even if they arrive late, and keep the final status independent.
        private const int TerminalReserveBytes = 8 * 1024;
        private const int StatusReserveBytes = 512;
        private const int FrameBatch = 32;
        private const int PairLifetime = 8192;
        private const string UnknownTarget = "unknown-target";
        private const string Header = "event,epoch,speed,window,tick,tick_source,tick_age_ms,callback,target,role,phase,thread,main,other_callback,other_target,other_role,other_phase,other_thread,other_main,arguments,pair,def,declared_type,live_type,reason,count,evidence,other_evidence,registered_target,dispatcher,other_dispatcher\n";

        private static volatile Session session;
        [ThreadStatic] private static Span localPhase;
        [ThreadStatic] private static Span localCallback;
        [ThreadStatic] private static SaveWrite localWrite;

        private static MethodInfo ProbeMethod(string name) => AccessTools.DeclaredMethod(typeof(RuntimeCompatProbe), name);
        private static MethodInfo PerfPrefix => AccessTools.DeclaredMethod(typeof(PerfLog), "Prefix");
        private static MethodInfo PerfPostfix => AccessTools.DeclaredMethod(typeof(PerfLog), "Postfix");
        private static MethodInfo DailyMethod => Exact(typeof(LivingWorldComponent), nameof(LivingWorldComponent.DailyStep));
        private static MethodInfo TickMethod => Exact(typeof(TickManager), nameof(TickManager.DoSingleTick));
        private static MethodInfo Exact(Type type, string name, params Type[] args) =>
            AccessTools.DeclaredMethod(type, name, args);
        internal static string Folder => Path.Combine(GenFilePaths.SaveDataFolderPath, "LivingWorld");
        internal static string FilePath => session?.Path;
        internal static string SinkStatus => session?.SinkStatus ?? "Unavailable";
        internal static string InstallStatus => session?.PerfStatus ?? "Unavailable";
        internal static string SaveStatus => session?.SaveStatus ?? "Unobserved";
        internal static bool SawWorldAcrossDay => session?.SawWorldAcrossDay == true;
        internal static string Progress(bool maximum) => session?.Progress(maximum) ?? "0 ticks / 0 days";

        internal static void RegisterWithRuntimeTrace(bool enabled, Type[] types, Action register, Action<Type[]> prepare, Action install)
        {
            if (enabled) prepare(types);
            register();
            if (enabled) install();
        }

        internal static void Prepare(Type[] types)
        {
            try
            {
                var started = new Session(new Harmony(Owner));
                Prepare(started, types, Folder);
            }
            catch { session?.Lose(); }
        }

        private static void Prepare(Session started, Type[] types, string folder)
        {
            session = started;
            if (folder != null) started.Open(folder);
            if (!started.CanRecord) return;
            foreach (Type type in types)
            {
                if (type == null || type.Namespace?.StartsWith("LivingWorld.Testing", StringComparison.Ordinal) == true) continue;
                try
                {
                    bool attributed = type.IsDefined(typeof(HarmonyPatch), false);
                    bool hospitality = type == typeof(HospitalityCompat) || type.DeclaringType == typeof(HospitalityCompat);
                    if (!attributed && !hospitality) continue;
                    foreach (MethodInfo method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        string role = CallbackRole(method) ?? (hospitality ? HospitalityRole(method.Name) : null);
                        if (role != null) started.BindCallback(method, role);
                    }
                }
                catch { started.Binding("callback-discovery", type.FullName, false); }
            }
            started.BindCallback(PerfPrefix, "prefix");
            started.BindCallback(PerfPostfix, "postfix");
            started.Binding("worker-getter", nameof(IncidentDef.Worker), started.Install(
                AccessTools.DeclaredPropertyGetter(typeof(IncidentDef), nameof(IncidentDef.Worker)), postfix: nameof(ObserveWorkerGetter)));
            started.Declaration(nameof(IncidentDefOf.RaidEnemy), IncidentDefOf.RaidEnemy);
            started.Declaration(nameof(IncidentDefOf.TraderCaravanArrival), IncidentDefOf.TraderCaravanArrival);
            started.Declaration(nameof(IncidentDefOf.VisitorGroup), IncidentDefOf.VisitorGroup);
            started.Declaration(nameof(IncidentDefOf.RaidFriendly), IncidentDefOf.RaidFriendly);
        }

        private static string HospitalityRole(string method) => method switch
        {
            "Prefix_TryExecuteWorker" or "EnterNativeWorker" or "EnterNativeCreate" or "BeginActivation" => "prefix",
            "FilterUnavailableGuests" or "FilterKnownPool" or "ObserveGuestClose" => "postfix",
            "LeaveNativeWorker" or "LeaveNativeCreate" or "EndActivation" => "finalizer",
            _ => null,
        };

        private static string CallbackRole(MethodInfo method)
        {
            if (method.Name == "Prefix" || method.IsDefined(typeof(HarmonyPrefix), false)) return "prefix";
            if (method.Name == "Postfix" || method.IsDefined(typeof(HarmonyPostfix), false)) return "postfix";
            if (method.Name == "Finalizer" || method.IsDefined(typeof(HarmonyFinalizer), false)) return "finalizer";
            return null;
        }

        internal static void Install()
        {
            try
            {
                if (session is { CanRecord: true } current) InstallBindings(current);
            }
            catch { session?.Lose(); }
        }

        private static void InstallBindings(Session current)
        {
            void Phase(Type type, string method, string name, params Type[] args)
            {
                try { current.BindPhase(Exact(type, method, args), name); }
                catch { current.Binding("boundary", name, false); }
            }

            current.DailyTarget = DailyMethod;
            current.DailyWorkField = AccessTools.DeclaredField(typeof(LivingWorldComponent), nameof(LivingWorldComponent.lastDailyMs));
            Phase(typeof(Root_Play), nameof(Root_Play.Update), "frame");
            Phase(typeof(TickManager), nameof(TickManager.TickManagerUpdate), "driver");
            Phase(typeof(TickManager), nameof(TickManager.DoSingleTick), "single-tick");
            Phase(typeof(World), nameof(World.WorldTick), "world");
            Phase(typeof(LivingWorldComponent), nameof(LivingWorldComponent.WorldComponentTick), "component");
            Phase(typeof(LivingWorldComponent), nameof(LivingWorldComponent.DailyStep), "daily");
            Phase(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add), "object-add", typeof(WorldObject));
            Phase(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Remove), "object-remove", typeof(WorldObject));
            Phase(typeof(WorldParty), "TickInterval", "party-tick", typeof(int));
            Phase(typeof(CompRoadBuilder), nameof(CompRoadBuilder.CompTickInterval), "road-tick", typeof(int));
            Phase(typeof(CompRoadBuilder), "Commit", "road-edge", typeof(Caravan), typeof(RoadDef));
            Phase(typeof(WorldPawnGC), "GetCriticalPawnReason", "pawn-gc", typeof(Pawn));
            Phase(typeof(PawnGenerator), "IsValidCandidateToRedress", "redress", typeof(Pawn), typeof(PawnGenerationRequest));
            Phase(typeof(JobGiver_AIFightEnemy), "UpdateEnemyTarget", "target", typeof(Pawn));
            Phase(typeof(Pawn), nameof(Pawn.Kill), "death", typeof(DamageInfo?), typeof(Hediff));
            Phase(typeof(Pawn), nameof(Pawn.SetFaction), "faction", typeof(Faction), typeof(Pawn));
            Phase(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.SetGuestStatus), "guest", typeof(Faction), typeof(GuestStatus));
            Phase(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), "pawn-generate", typeof(PawnGenerationRequest));
            Phase(typeof(PawnGenerator), nameof(PawnGenerator.XenotypesAvailableFor), "xenotypes", typeof(PawnKindDef), typeof(FactionDef), typeof(Faction));
            Phase(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute), "incident", typeof(IncidentParms));
            Phase(typeof(Bridge), "ExecuteWorkerDirect", "direct-incident", typeof(IncidentWorker), typeof(IncidentParms));
            Phase(typeof(Bridge), nameof(Bridge.ExecuteDeferred), "deferred", typeof(WorldParty), typeof(ContextKind),
                typeof(IncidentWorker), typeof(DeferredOutcome).MakeByRefType(), typeof(bool).MakeByRefType());
            Phase(typeof(Bridge), "TryRaidOnce", "raid-attempt", typeof(WorldParty), typeof(IncidentWorker_RaidEnemy_LW), typeof(IncidentParms));
            Phase(typeof(Bridge), "ExecuteVisit", "invited-visit", typeof(WorldParty), typeof(IncidentWorker), typeof(Invitation));
            Phase(typeof(IncidentWorker_TraderCaravanArrival_LW), "ExecuteNow", "direct-trader", typeof(IncidentParms));
            Phase(typeof(IncidentWorker_VisitorGroup_LW), "ExecuteNow", "direct-visitor", typeof(IncidentParms));
            Phase(typeof(IncidentWorker_RaidEnemy_LW), "ExecuteNow", "direct-raid", typeof(IncidentParms));
            Phase(typeof(IncidentWorker_VisitorGroup_LW), "TryExecuteWorker", "regular-visitor", typeof(IncidentParms));
            BindExtra("regular-visitor-receiver", () => current.Install(
                Exact(typeof(IncidentWorker_VisitorGroup_LW), "TryExecuteWorker", typeof(IncidentParms)), prefix: nameof(ObserveWorkerReceiver)));
            OptionalPhase("hospitality-visitor", typeof(HospitalityCompat), nameof(HospitalityCompat.Prefix_TryExecuteWorker),
                target => BindExtra("hospitality-receiver", () => current.Install(target, prefix: nameof(ObserveWorkerReceiver))));
            Phase(typeof(LordMaker), nameof(LordMaker.MakeNewLord), "lord-create", typeof(Faction), typeof(LordJob), typeof(Map), typeof(IEnumerable<Pawn>));
            Phase(typeof(Lord), nameof(Lord.Notify_PawnLost), "lord-loss", typeof(Pawn), typeof(PawnLostCondition), typeof(DamageInfo?));
            Phase(typeof(Lord), nameof(Lord.RemovePawn), "lord-unlink", typeof(Pawn));
            Phase(typeof(LordManager), nameof(LordManager.RemoveLord), "lord-remove", typeof(Lord));
            Phase(typeof(MapGenerator), nameof(MapGenerator.GenerateMap), "map-generate", typeof(IntVec3), typeof(MapParent),
                typeof(MapGeneratorDef), typeof(IEnumerable<GenStepWithParams>), typeof(Action<Map>), typeof(bool), typeof(bool));
            Phase(typeof(GenStep_Settlement), "ScatterAt", "scatter", typeof(IntVec3), typeof(Map), typeof(GenStepParams), typeof(int));
            OptionalPhase("kcsg-scatter", typeof(Patch_KcsgGenStep_ScatterAt), "Prefix");
            Phase(typeof(WorldRenderer), nameof(WorldRenderer.DrawWorldLayers), "world-draw");
            Phase(typeof(WorldDrawLayer_LWOverlayMarks), nameof(WorldDrawLayer_LWOverlayMarks.Render), "marks-draw");
            Phase(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame), "save", typeof(string));
            Phase(typeof(LivingWorldComponent), nameof(LivingWorldComponent.FinalizeInit), "world-ready", typeof(bool));
            Phase(typeof(World), nameof(World.Dispose), "world-dispose");
            Phase(typeof(Root), nameof(Root.Shutdown), "quit");
            BindExtra("live-daily-call", () => InstallDailyCall(current) && current.DailyBodyBound
                && current.Phase(current.DailyTarget)?.Attached == true
                && current.Phase(Exact(typeof(LivingWorldComponent), nameof(LivingWorldComponent.WorldComponentTick)))?.Attached == true);
            BindExtra("save-serializer", () => current.Install(SerializerMethod, transpiler: nameof(SerializerBody)) && current.SerializerBound);
            BindExtra("save-body", () => InstallSaver(current));
            BindExtra("save-call", () => InstallSaveCall(current, Exact(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame), typeof(string))));
            BindExtra("incident-receiver", () => current.Install(Exact(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute), typeof(IncidentParms)),
                prefix: nameof(ObserveWorkerReceiver)));
            InstallButterPlusPlus(current);
            current.Inventory();
            current.RequestDrain();

            void OptionalPhase(string phase, Type callbackType, string prefix, Action<MethodBase> alsoBind = null)
            {
                try
                {
                    var method = AccessTools.DeclaredMethod(callbackType, prefix);
                    var targets = Harmony.GetAllPatchedMethods().Where(target => Harmony.GetPatchInfo(target)?.Prefixes
                        .Any(patch => patch.owner == LivingWorldStartup.HarmonyId && patch.PatchMethod == method) == true).ToArray();
                    if (targets.Length != 1) current.Binding("boundary", phase, false, disabled: targets.Length == 0);
                    else
                    {
                        current.BindPhase(targets[0], phase);
                        alsoBind?.Invoke(targets[0]);
                    }
                }
                catch { current.Binding("boundary", phase, false); }
            }

            void BindExtra(string name, Func<bool> install)
            {
                bool installed = false;
                try { installed = install(); }
                catch { }
                current.Binding("boundary", name, installed);
            }
        }

        private static MethodInfo SaverMethod => AccessTools.DeclaredMethod(typeof(SafeSaver), nameof(SafeSaver.Save),
            new[] { typeof(string), typeof(string), typeof(Action), typeof(bool) });

        private static MethodInfo SerializerMethod => Exact(typeof(ScribeSaver), nameof(ScribeSaver.FinalizeSaving));

        private static bool InstallDailyCall(Session current) =>
            current.Install(Exact(typeof(LivingWorldComponent), nameof(LivingWorldComponent.RunDailyStep),
                typeof(LivingWorldComponent), typeof(int)), transpiler: nameof(ObserveDailyCall)) && current.DailyCallBound;

        private static bool InstallSaver(Session current) =>
            current.Install(SaverMethod, prefix: nameof(EnterSaveWrite), finalizer: nameof(LeaveSaveWrite), transpiler: nameof(SaverBody))
            && current.SaverBodyBound;

        private static bool InstallSaveCall(Session current, MethodInfo target) =>
            current.Install(target, transpiler: nameof(SaveTranspiler)) && current.SaveCallBound;

        private static bool FirstPrefix(MethodBase target, string hook)
        {
            var patches = Harmony.GetPatchInfo(target);
            return patches != null && PatchProcessor.GetSortedPatchMethods(target, patches.Prefixes.ToArray()).FirstOrDefault()
                == ProbeMethod(hook);
        }

        // The reference saver returns after DoSave on creation or SafeMove of the new file on overwrite.
        // A rewritten saver or a patched commit helper cannot establish that contract.
        private static bool StandardSaver()
        {
            try
            {
                var patches = Harmony.GetPatchInfo(SaverMethod);
                return patches != null && patches.Prefixes.Count == 1 && patches.Finalizers.Count == 1
                    && patches.Transpilers.Count == 1 && patches.Postfixes.Count == 0
                    && patches.Prefixes[0].PatchMethod == ProbeMethod(nameof(EnterSaveWrite))
                    && patches.Finalizers[0].PatchMethod == ProbeMethod(nameof(LeaveSaveWrite))
                    && patches.Transpilers[0].PatchMethod == ProbeMethod(nameof(SaverBody))
                    && Unpatched(Exact(typeof(SafeSaver), "DoSave", typeof(string), typeof(string), typeof(Action)))
                    && Unpatched(Exact(typeof(SafeSaver), "SafeMove", typeof(string), typeof(string)))
                    && Unpatched(Exact(typeof(ScribeSaver), nameof(ScribeSaver.InitSaving), typeof(string), typeof(string)))
                    && Harmony.GetPatchInfo(SerializerMethod) is { } serializer
                    && serializer.Prefixes.Count == 0 && serializer.Postfixes.Count == 0 && serializer.Finalizers.Count == 0
                    && serializer.Transpilers.Count == 1 && serializer.Transpilers[0].PatchMethod == ProbeMethod(nameof(SerializerBody));
            }
            catch { return false; }

            static bool Unpatched(MethodBase method) => method != null && Harmony.GetPatchInfo(method)?.Owners.Count is null or 0;
        }

        private static IEnumerable<CodeInstruction> SaveTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            MethodInfo save = SaverMethod;
            int at = code.FindIndex(instruction => instruction.Calls(save));
            bool bound = at >= 0 && code.FindLastIndex(instruction => instruction.Calls(save)) == at;
            if (bound) code[at].operand = ProbeMethod(nameof(ObserveSaveWrite));
            if (session is { } current) current.SaveCallBound = bound;
            return code;
        }

        private static IEnumerable<CodeInstruction> SaverBody(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            bool bound = MarkReturns(code, nameof(MarkSaverReturned));
            if (session is { } current) current.SaverBodyBound = bound;
            return code;
        }

        private static IEnumerable<CodeInstruction> SerializerBody(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var writerClose = Exact(typeof(XmlWriter), nameof(XmlWriter.Close));
            var fileClose = Exact(typeof(Stream), nameof(Stream.Close));
            var streamField = AccessTools.DeclaredField(typeof(ScribeSaver), "saveStream");
            if (writerClose == null || fileClose == null || streamField == null) return code;
            int writer = code.FindIndex(i => i.Calls(writerClose));
            int stream = code.FindIndex(i => i.Calls(fileClose));
            bool bound = writer >= 0 && stream > writer && code[stream - 1].LoadsField(streamField)
                && code[writer].blocks.Count == 0 && code[stream].blocks.Count == 0;
            if (bound)
            {
                InsertCloseMarker(stream, nameof(MarkSaveStreamClosed));
                InsertCloseMarker(writer, nameof(MarkSaveXmlClosed));
            }
            if (session is { } current) current.SerializerBound = bound;
            return code;

            void InsertCloseMarker(int after, string marker) => code.InsertRange(after + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, ProbeMethod(marker)),
            });
        }

        private static void MarkSaveXmlClosed(ScribeSaver saver)
        {
            if (localWrite is { Depth: 1, Claimed: true } write && ReferenceEquals(saver, Scribe.saver)) write.XmlClosed = true;
        }

        private static void MarkSaveStreamClosed(ScribeSaver saver)
        {
            if (localWrite is { Depth: 1, Claimed: true, XmlClosed: true } write && ReferenceEquals(saver, Scribe.saver))
                write.StreamClosed = true;
        }

        private static void ObserveSaveWrite(string path, string element, Action action, bool oldFile)
        {
            SaveWrite previous = localWrite;
            long id = localPhase.Probe?.Phase == "save" && localPhase.Body ? localPhase.Id : 0;
            SaveWrite write = id != 0 && localPhase.Session.SerializerBound && StandardSaver() ? new SaveWrite(path, element, action, oldFile) : null;
            localWrite = write;
            try
            {
                SafeSaver.Save(path, element, action, oldFile);
                if (id != 0 && localPhase.Id == id)
                    localPhase.SaveOutcome = write is { Returned: true, StreamClosed: true } && StandardSaver() ? "Written" : "SaverReturned";
            }
            finally { localWrite = previous; }
        }

        private sealed class SaveWrite(string path, string element, Action action, bool oldFile)
        {
            internal int Depth;
            internal bool Claimed, Returned, XmlClosed, StreamClosed;

            internal bool Matches(string actualPath, string actualElement, Action actualAction, bool actualOldFile) =>
                path == actualPath && element == actualElement && ReferenceEquals(action, actualAction) && oldFile == actualOldFile;
        }

        private static void EnterSaveWrite(string path, string documentElementName, Action saveAction, bool leaveOldFile, out SaveWrite __state)
        {
            __state = localWrite;
            if (__state == null) return;
            if (__state.Depth == 0) __state.Claimed = __state.Matches(path, documentElementName, saveAction, leaveOldFile);
            __state.Depth++;
        }

        private static void MarkSaverReturned()
        {
            if (localWrite is { Depth: 1, Claimed: true } write) write.Returned = true;
        }

        private static void LeaveSaveWrite(SaveWrite __state)
        {
            if (__state != null) __state.Depth--;
        }

        private static void ObserveWorkerGetter(IncidentDef __instance, IncidentWorker __result)
        {
            try { session?.Worker(__instance, __result); }
            catch { session?.Lose(); }
        }

        private static void ObserveWorkerReceiver(IncidentWorker __instance)
        {
            try { session?.Worker(__instance?.def, __instance); }
            catch { session?.Lose(); }
        }

        // The callback detour's own state only restores the thread-local span on exit. The
        // first instruction in the callback body supplies evidence that the callback really ran.
        private static void BeginCallback(out Span __state) => __state = localCallback;

        private static IEnumerable<CodeInstruction> ObserveCallbackBody(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = instructions.ToList();
            Registration reg = session?.Callback(__originalMethod);
            if (reg == null || code.Count == 0 || !__originalMethod.IsStatic || reg.Parameters.Length > 64) return code;
            var opening = new List<CodeInstruction> { new CodeInstruction(OpCodes.Ldc_I4, reg.Index) };
            if (__originalMethod.Equals(PerfPostfix))
            {
                opening.Add(new CodeInstruction(OpCodes.Ldarg_0));
                opening.Add(new CodeInstruction(OpCodes.Ldarg_1));
                opening.Add(new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(ObservePerfPostfix))));
            }
            else
            {
                EmitNullMask(opening, reg);
                if (reg.Role != "prefix" && reg.OwnedState) LoadArgument(opening, reg.Parameters[reg.StateIndex], reg.StateIndex);
                else opening.Add(new CodeInstruction(OpCodes.Ldnull));
                if (reg.OriginalIndex >= 0) LoadArgument(opening, reg.Parameters[reg.OriginalIndex], reg.OriginalIndex);
                else opening.Add(new CodeInstruction(OpCodes.Ldnull));
                opening.Add(new CodeInstruction(OpCodes.Ldc_I4_0));
                opening.Add(new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(ObserveEntry))));
            }
            if (reg.Role == "prefix" && reg.OwnedState)
            {
                var capture = new List<CodeInstruction> { new CodeInstruction(OpCodes.Ldc_I4, reg.Index) };
                LoadArgument(capture, reg.Parameters[reg.StateIndex], reg.StateIndex);
                capture.Add(new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(ObservePrefixState))));
                if (!MarkReturns(code, capture)) return code;
            }
            reg.BodyExitBound = MarkReturns(code, nameof(MarkCallbackBodyExited));
            code.InsertRange(0, opening);
            reg.BodyBound = true;
            return code;
        }

        private static void EmitNullMask(List<CodeInstruction> code, Registration reg)
        {
            code.Add(new CodeInstruction(OpCodes.Ldc_I8, 0L));
            for (int i = 0; i < reg.Parameters.Length; i++)
            {
                if (reg.Classifications[i] == null || reg.Parameters[i].IsOut) continue;
                ParameterInfo parameter = reg.Parameters[i];
                Type type = LoadArgument(code, parameter, i);
                if (type.IsValueType)
                    code.Add(new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(IsDefault)).MakeGenericMethod(type)));
                else
                {
                    code.Add(new CodeInstruction(OpCodes.Ldnull));
                    code.Add(new CodeInstruction(OpCodes.Ceq));
                }
                code.Add(new CodeInstruction(OpCodes.Conv_U8));
                code.Add(new CodeInstruction(OpCodes.Ldc_I4, i));
                code.Add(new CodeInstruction(OpCodes.Shl));
                code.Add(new CodeInstruction(OpCodes.Or));
            }
        }

        private static bool IsDefault<T>(T value) => EqualityComparer<T>.Default.Equals(value, default);

        private static Type LoadArgument(List<CodeInstruction> code, ParameterInfo parameter, int index)
        {
            Type type = parameter.ParameterType;
            code.Add(new CodeInstruction(OpCodes.Ldarg, (short)index));
            if (type.IsByRef)
            {
                type = type.GetElementType();
                code.Add(type.IsValueType ? new CodeInstruction(OpCodes.Ldobj, type) : new CodeInstruction(OpCodes.Ldind_Ref));
            }
            return type;
        }

        private static bool MarkReturns(List<CodeInstruction> body, string marker) =>
            MarkReturns(body, new[] { new CodeInstruction(OpCodes.Call, ProbeMethod(marker)) });

        private static bool MarkReturns(List<CodeInstruction> body, IReadOnlyList<CodeInstruction> marker)
        {
            // A marker goes only on normal body returns. An exception swallowed by a foreign
            // finalizer cannot reach it. Decline the unusual tail-call/ret or EH-boundary shape.
            var returns = body.Where(i => i.opcode == OpCodes.Ret).ToArray();
            if (returns.Length == 0 || returns.Any(i => i.blocks.Count != 0) || body.Any(i => i.opcode == OpCodes.Tailcall)) return false;
            foreach (CodeInstruction ret in returns)
            {
                var added = marker.Select(i => new CodeInstruction(i.opcode, i.operand)).ToArray();
                added[0].labels.AddRange(ret.labels);
                ret.labels.Clear();
                body.InsertRange(body.IndexOf(ret), added);
            }
            return true;
        }

        private static void ObservePerfPostfix(int id, long state, MethodBase original)
        {
            try
            {
                if (session is not { } current) return;
                if (original == null) current.KnownMissing(id, state == 0);
                ObserveEntry(id, (original == null ? 2UL : 0) | (state == 0 ? 1UL : 0), null, original, state > 0 && state <= System.Diagnostics.Stopwatch.GetTimestamp());
            }
            catch { session?.Lose(); }
        }

        private static void ObserveEntry(int id, ulong mask, object token, MethodBase original, bool plausiblePerfState = false)
        {
            try
            {
                if (session is { } current && current.ByIndex(id) is { } reg)
                    localCallback = current.Enter(reg, false, mask, token, original, plausiblePerfState);
            }
            catch { session?.Lose(); }
        }

        private static void ObservePrefixState(int id, object token)
        {
            try
            {
                if (localCallback.Probe?.Index == id) localCallback.Session.PrefixReturned(localCallback, token);
            }
            catch { session?.Lose(); }
        }

        private static void LeaveCallback(Span __state)
        {
            Span span = localCallback;
            localCallback = __state;
            try { if (span.Id != __state.Id) span.Session?.Leave(span, true); }
            catch { session?.Lose(); }
        }

        private static void MarkCallbackBodyExited() => localCallback.Session?.EndBody(localCallback);

        private static void EnterPhase(MethodBase __originalMethod, out Scope __state)
        {
            __state = default;
            try
            {
                if (session is not { } current || current.Phase(__originalMethod) is not { } reg) return;
                __state.Session = current;
                __state.Registration = reg;
                bool armedDay = reg.Phase == "daily" && localPhase.DailyArmed;
                if (armedDay) localPhase.DailyArmed = false;
                bool liveDay = armedDay && !SimClock.InHistory;
                int callerEpoch = localPhase.Sample.Epoch;
                __state.Previous = localPhase;
                if (reg.Phase == "save") __state.SaveAttempt = current.BeginSave();
                localPhase = current.Enter(reg, true, 0, null, null);
                localPhase.LiveDay = liveDay && localPhase.Id != 0 && callerEpoch == localPhase.Sample.Epoch;
            }
            catch { session?.Lose(); }
        }

        private static IEnumerable<CodeInstruction> ObserveDailyCall(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            if (session is not { } current) return code;
            var sites = code.Where(i => current.DailyTarget != null && i.Calls(current.DailyTarget)).ToArray();
            bool bound = sites.Length == 1 && sites[0].blocks.Count == 0;
            if (bound)
            {
                var marker = new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(ArmDailyCall)));
                marker.labels.AddRange(sites[0].labels);
                sites[0].labels.Clear();
                code.Insert(code.IndexOf(sites[0]), marker);
                code.Insert(code.IndexOf(sites[0]) + 1, new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(DisarmDailyCall))));
            }
            current.DailyCallBound = bound;
            return code;
        }

        private static IEnumerable<CodeInstruction> ObservePhaseBody(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = instructions.ToList();
            if (code.Count == 0 || session is not { } current || current.Phase(__originalMethod) is not { } reg) return code;
            if (reg.Phase == "daily")
            {
                var stores = code.Where(i => current.DailyWorkField != null && i.StoresField(current.DailyWorkField)).ToArray();
                bool bound = stores.Length == 1 && stores[0].blocks.Count == 0 && MarkReturns(code, nameof(MarkDailyReturned));
                if (bound)
                    code.Insert(code.IndexOf(stores[0]) + 1, new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(MarkDailyWork))));
                current.DailyBodyBound = bound;
            }
            reg.BodyExitBound = MarkReturns(code, new[]
            {
                new CodeInstruction(OpCodes.Ldc_I4, reg.Index),
                new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(MarkPhaseBodyExited))),
            });
            code.InsertRange(0, new[] { new CodeInstruction(OpCodes.Ldc_I4, reg.Index),
                new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(MarkPhaseBody))) });
            reg.BodyBound = true;
            return code;
        }

        private static void MarkPhaseBodyExited(int id)
        {
            if (localPhase.Probe?.Index == id) localPhase.Session.EndBody(localPhase);
        }

        private static void MarkPhaseBody(int id)
        {
            try
            {
                if (session is not { } current || current.ByIndex(id) is not { } reg) return;
                if (localPhase.Probe?.Index == id)
                {
                    localPhase.Body = true;
                    current.Publish(ref localPhase);
                }
                else if (reg.Phase == "frame") current.SampleFrame();
                if (reg.Phase == "quit" && current.OnOwner) current.Finish();
            }
            catch { session?.Lose(); }
        }

        private static void ArmDailyCall()
        {
            try
            {
                if (localPhase.Probe?.Phase == "component" && localPhase.Body && !SimClock.InHistory)
                {
                    Session current = localPhase.Session;
                    localPhase.DailyArmed = current.DailyBodyBound && FirstPrefix(current.DailyTarget, nameof(EnterPhase));
                    if (!localPhase.DailyArmed) current.Lose(localPhase.Probe);
                }
            }
            catch { session?.Lose(); }
        }

        private static void DisarmDailyCall() => localPhase.DailyArmed = false;

        private static void MarkDailyWork()
        {
            if (localPhase.LiveDay && localPhase.Probe?.Phase == "daily") localPhase.DailyWork = true;
        }

        private static void MarkDailyReturned()
        {
            if (localPhase.Probe?.Phase == "daily" && localPhase.LiveDay && localPhase.DailyWork) localPhase.Completed = true;
        }

        private static void LeavePhase(MethodBase __originalMethod, Scope __state, bool __runOriginal, Exception __exception)
        {
            if (__state.Session == null)
            {
                // A foreign prefix can veto this wrapper before our prefix supplies state.
                // Record what this finalizer actually sees and leave an enclosing save alone.
                try
                {
                    if (session is { CanRecord: true } current && current.Phase(__originalMethod) is { Phase: "save" } save)
                        current.ObserveUnenteredSave(save, __runOriginal, __exception);
                }
                catch { session?.Lose(); }
                return;
            }
            Span span = localPhase;
            localPhase = __state.Previous;
            try
            {
                if (__state.SaveAttempt != 0) __state.Session.EndSave(__state.SaveAttempt, span, __runOriginal, __exception);
                if (span.Id != __state.Previous.Id) span.Session?.Leave(span, __runOriginal);
                if (__state.Registration.Phase is "frame" or "world-dispose" && __state.Session.OnOwner)
                    __state.Session.RequestDrain();
            }
            catch { session?.Lose(); }
        }

        // The compat plan uses an isolated owner and stream. Player collection has its own process and reserved witness.
        internal sealed class FixtureToken { }

        internal sealed class Fixture : IDisposable
        {
            private readonly Session recorder;
            private readonly Harmony harmony;
            private readonly string folder;

            private MethodBase controlTarget;

            internal Fixture(Stream sink, int byteLimit = ByteLimit, Func<long> timestamp = null, string folder = null, bool backgroundWriter = false)
            {
                if (session != null) throw new InvalidOperationException("run trace controls in a process with player collection off");
                this.folder = folder;
                harmony = new Harmony(Owner + ".fixture");
                recorder = new Session(harmony, byteLimit, timestamp, backgroundWriter);
                session = recorder;
                if (folder == null) recorder.UseFixtureSink(sink);

            }

            internal void Bind(MethodInfo method, string role)
            {
                recorder.BindCallback(method, role);
            }

            internal void AttachPerfControl(MethodBase target, MethodBase skipped, MethodInfo skip, MethodInfo skippedPrefix)
            {
                controlTarget = target;
                Bind(PerfPrefix, "prefix");
                Bind(PerfPostfix, "postfix");
                harmony.Patch(target, prefix: new HarmonyMethod(PerfPrefix), postfix: new HarmonyMethod(PerfPostfix));
                Bind(skippedPrefix, "prefix");
                harmony.Patch(skipped, prefix: new HarmonyMethod(skip) { priority = Priority.First });
                harmony.Patch(skipped, prefix: new HarmonyMethod(skippedPrefix));
                harmony.Patch(skipped, prefix: new HarmonyMethod(PerfPrefix), postfix: new HarmonyMethod(PerfPostfix));
            }

            internal void Inventory() => recorder.Inventory(harmony.Id, controlTarget);
            internal void Clock(int tick, int epoch, int speed = 1) => recorder.FixtureClock(tick, epoch, speed);
            internal void Mark(string reason) => recorder.Mark("fixture", Short(reason));
            internal void FailedBinding() => recorder.BindPhase(null, "fixture-missing-boundary");
            internal string ControlStatus => recorder.PerfStatus;
            // Whether the PerfLog.Postfix observer (the PerfLog witness) actually attached. PerfStatus conflates the prefix+postfix
            // pair, so a case that binds only the postfix reads Unavailable on every host; this is the per-witness signal.
            internal bool PerfPostfixBound => recorder.Callback(PerfPostfix)?.Attached == true;
            internal string FilePath => recorder.Path;
            internal void Launch(bool enabled, Type[] types, Action register) =>
                RegisterWithRuntimeTrace(enabled, types, register, selected => Prepare(recorder, selected, folder), Install);

            internal void BindDispatchers(Type fixtureAssemblyRoot, MethodInfo worldCall) =>
                InstallDispatchers(recorder, fixtureAssemblyRoot.Assembly, fixtureAssemblyRoot.FullName + "+", new[] { worldCall });

            internal void BindPhase(MethodInfo target, string phase, MethodInfo dailyCaller = null)
            {
                recorder.BindPhase(target, phase);
                if (phase == "component") recorder.Install(dailyCaller ?? target, transpiler: nameof(ObserveDailyCall));
            }

            internal void UseFrameClock(Func<(int Tick, int Speed)> clock) => recorder.FixtureFrameClock = clock;

            internal void UseFrames(Func<(int Tick, int Speed)> clock, MethodInfo daily, FieldInfo workField)
            {
                UseFrameClock(clock);
                recorder.DailyTarget = daily;
                recorder.DailyWorkField = workField;
            }

            internal bool BindDailyCall()
            {
                recorder.DailyTarget = DailyMethod;
                return InstallDailyCall(recorder);
            }

            internal bool BindSave(MethodInfo target)
            {
                BindPhase(target, "save");
                return recorder.Install(SerializerMethod, transpiler: nameof(SerializerBody)) && recorder.SerializerBound
                    && InstallSaver(recorder) && InstallSaveCall(recorder, target);
            }

            internal string SaveResult => recorder.SaveStatus;
            internal bool WaitForWriter() => recorder.WaitForWriter();
            internal void WithRecordingGate(Action action) => recorder.WithRecordingGate(action);

            internal bool HasWitness => recorder.HasWitness;
            internal string Status => recorder.SinkStatus;
            internal void Flush() => recorder.FlushWindow();
            internal void Finish() => recorder.Finish();

            public void Dispose()
            {
                try { recorder.Finish(); }
                finally
                {
                    try { harmony.UnpatchAll(harmony.Id); }
                    finally { session = null; }
                }
            }
        }

    }
}
