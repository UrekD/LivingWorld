using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.ExceptionServices;
using RimWorld.Planet;
using Verse.AI.Group;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Hospitality (Continued) visitor groups set out from a real friendly settlement and walk to the colony like other
    /// world parties; all by reflection and a guarded patch, so a missing member disables the integration, never half of it.
    /// </summary>
    public static partial class HospitalityCompat
    {
        public static bool Active { get; private set; }
        private static System.Reflection.MethodInfo planNewVisit;
        public static Type VisitorWorkerType { get; private set; }

        /// <summary>The lord job of that mod's guest groups.</summary>
        public static bool IsGuestJob(Verse.AI.Group.LordJob job) =>
            Active && job != null && job.GetType() == VisitorWorkerType?.Assembly?.GetType("Hospitality.LordJob_VisitColony");

        public static void Init(Harmony harmony)
        {
            if (ModLister.GetActiveModWithIdentifier("Orion.Hospitality", ignorePostfix: true) == null) return;
            try
            {
                VisitorWorkerType = AccessTools.TypeByName("Hospitality.IncidentWorker_VisitorGroup");
                MethodInfo target = TryDeclared(VisitorWorkerType, "TryExecuteWorker", typeof(bool), false, typeof(IncidentParms));
                MethodInfo pool = TryDeclared(VisitorWorkerType?.Assembly.GetType("Hospitality.Utilities.SpawnGroupUtility"),
                    "GetKnownPawns", typeof(IEnumerable<Pawn>), true, typeof(IncidentParms));
                planNewVisit = TryDeclared(VisitorWorkerType?.Assembly.GetType("Hospitality.Utilities.GenericUtility"),
                    "PlanNewVisit", typeof(void), true, typeof(IIncidentTarget), typeof(float), typeof(Faction));
                if (target == null || pool == null || planNewVisit == null)
                {
                    LWLog.Warning("Hospitality's visitor worker, guest pool or scheduler has changed. Guest integration disabled.");
                    return;
                }
                // Ordinary groups use this pool even when invitation handling is unavailable.
                MethodInfo filter = Adapter(nameof(FilterUnavailableGuests));
                harmony.Patch(pool, postfix: new HarmonyMethod(filter));
                try
                {
                    harmony.Patch(target, prefix: new HarmonyMethod(Adapter(nameof(Prefix_TryExecuteWorker))) { priority = Priority.First + 2 });
                }
                catch
                {
                    harmony.Unpatch(pool, filter);
                    throw;
                }
                Active = true;
                LWLog.Message("Hospitality detected: visitor groups travel from their home settlements");
                InitInvitations(target);
            }
            catch (Exception e)
            {
                LWLog.Warning("Hospitality integration failed, disabled: " + e.Message);
                Active = false;
            }
        }

        /// <summary>A visit that never arrived: Hospitality only plans the faction's next one after a visit, so plan it here.</summary>
        public static void Notify_VisitCalledOff(IncidentParms parms)
        {
            if (!Active || planNewVisit == null || parms?.target is not Map map || parms.faction is not { defeated: false }) return;
            try
            {
                planNewVisit.Invoke(null, new object[] { map, Rand.Range(5f, 15f), parms.faction });
            }
            catch (Exception e)
            {
                LWLog.Warning("Hospitality PlanNewVisit failed: " + e.Message);
            }
        }

        /// <summary>Hospitality decided a group visits: send it from a settlement instead (unless this is the arrival).</summary>
        public static bool Prefix_TryExecuteWorker(IncidentWorker __instance, IncidentParms parms, ref bool __result)
        {
            if (__instance == null || parms == null)
            {
                __result = false;
                return false;
            }
            if (Bridge.TryDispatchInvitation(__instance, parms, out bool dispatched))
            {
                __result = dispatched;
                return false;
            }
            try
            {
                if (!Active || !IncidentWorkers.Ready(__instance.def, VisitorWorkerType, __instance)
                    || Bridge.BypassesDispatch(__instance, parms) || !Bridge.TryDispatchVisitors(__instance.def, parms)) return true;
                __result = true;
                return false;
            }
            catch (Exception e)
            {
                LWLog.Error("visitor dispatch: " + e);
                return true;
            }
        }
    }
    internal enum GuestDecisionPhase : byte { Constructing, Waiting, Activating, Consumed, Retired }

    internal sealed class GuestDecisionToken
    {
        internal readonly VisitExecution visit;
        internal readonly Dialog_NodeTree window;
        internal readonly DiaNode root;
        internal readonly Dictionary<DiaOption, (Action action, bool refusal)> options = new Dictionary<DiaOption, (Action, bool)>();
        internal GuestDecisionPhase phase;
        internal bool closed;
        internal GuestDecisionToken(VisitExecution visit, Dialog_NodeTree window, DiaNode root)
        {
            this.visit = visit;
            this.window = window;
            this.root = root;
        }
    }

    internal sealed class GuestSpawnLedger
    {
        internal bool workerEntered, entered, returned, result, created, presentationDeferred, published, pawnTableFault;
        internal List<Pawn> roster;
        internal Pawn[] initialized;
        internal Action<Pawn> initializer;
        internal object[] presentation;
    }

    public static partial class HospitalityCompat
    {
        internal const string InvitationHarmonyId = "urekd.livingworld.hospitality.invitation";
        private static MethodInfo nativeSpawnGroup, nativeSpawnPawns, nativeGenerate, nativeCreateLord, nativeCreateCore, nativeCreateRecovered,
            nativeInitialize, nativeRefresh, nativeValidGuest, nativeSetup, nativeAsk, nativeShow, nativeMaybeRevisit, nativeAllow, nativeRefuse,
            nativeDontAsk, nativeBedOption, nativeGuestRegistered, nativePawnTable;
        private static Type mapComponentType, gameComponentType, guestCompType, guestJobType;
        private static FieldInfo guestLord, guestBed, guestLeaving, mapDefaultArea, mapShoppingArea, mapEntertain, mapMakeFriends, guestFood,
            guestTraderKind, dialogRoot, workerOuter, workerParms, workerMap, bedMap, bedRefuse,
            presentLords, presentGuests, guestArea, shoppingArea, guestEntertain, guestMakeFriends;
        private static readonly Dictionary<WorldParty, GuestDecisionToken> decisions = new Dictionary<WorldParty, GuestDecisionToken>();

        [ThreadStatic] private static VisitExecution spawnOwner;
        [ThreadStatic] private static ActivationFrame activation;
        [ThreadStatic] private static AskFrame askFrame;
        [ThreadStatic] private static WorkerFrame nativeWorker;
        [ThreadStatic] private static CreateTicket createTicket;
        [ThreadStatic] private static CreateFrame nativeCreate;

        private sealed class WorkerFrame
        {
            internal VisitExecution visit;
            internal WorkerFrame previous;
        }

        private sealed class CreateTicket
        {
            internal VisitExecution visit;
            internal Faction faction;
            internal Map map;
            internal List<Pawn> roster;
            internal bool replay, taken, enteredCore;
        }

        private sealed class CreateFrame
        {
            internal CreateTicket ticket;
            internal CreateFrame previous;
        }

        private sealed class AskFrame
        {
            internal VisitExecution visit;
            internal Action allow, refuse, dontAsk;
            internal bool showOpen, exposed;
        }

        private static MethodInfo Adapter(string name) => AccessTools.DeclaredMethod(typeof(HospitalityCompat), name);

        private static MethodInfo Declared(Type type, string name, Type result, bool isStatic, params Type[] args)
        {
            MethodInfo method = type == null ? null : AccessTools.DeclaredMethod(type, name, args);
            if (method?.DeclaringType != type || method == null || method.ReturnType != result || method.IsStatic != isStatic)
                throw new InvalidOperationException($"unrecognized Hospitality member {type?.FullName}.{name}");
            return method;
        }

        /// <summary>The same lookup as <see cref="Declared"/> but for members that may legitimately be absent
        /// (the ≥ 1.1.8 CreateLord split): null instead of a throw.</summary>
        private static MethodInfo TryDeclared(Type type, string name, Type result, bool isStatic, params Type[] args)
        {
            MethodInfo method = type == null ? null : AccessTools.DeclaredMethod(type, name, args);
            return method != null && method.DeclaringType == type && method.ReturnType == result && method.IsStatic == isStatic ? method : null;
        }

        private static FieldInfo Field(Type owner, string name, Type type)
        {
            FieldInfo field = AccessTools.DeclaredField(owner, name);
            if (field == null || field.FieldType != type) throw new InvalidOperationException($"unrecognized Hospitality field {owner}.{name}");
            return field;
        }

        private static MethodInfo Local(MethodInfo method, string name)
        {
            var candidates = method.DeclaringType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                .Where(m => m.Name.StartsWith(name, StringComparison.Ordinal) && m.ReturnType == typeof(void) && m.GetParameters().Length == 0)
                .ToArray();
            if (candidates.Length != 1) throw new InvalidOperationException("unrecognized Hospitality delegate " + name);
            return candidates[0];
        }

        private static void InitInvitations(MethodInfo worker)
        {
            installed = false;
            guestCallSites.Clear();
            requiredHooks.Clear();
            guestInitializer = null;
            verifiedDelegations.Clear();
            var harmony = new Harmony(InvitationHarmonyId);
            try
            {
                Type owner = VisitorWorkerType;
                Assembly assembly = owner.Assembly;
                Type utility = assembly.GetType("Hospitality.Utilities.SpawnGroupUtility", throwOnError: true);
                Type guests = assembly.GetType("Hospitality.Utilities.GuestUtility", throwOnError: true);
                mapComponentType = assembly.GetType("Hospitality.Hospitality_MapComponent", throwOnError: true);
                gameComponentType = assembly.GetType("Hospitality.Hospitality_GameComponent", throwOnError: true);
                guestCompType = assembly.GetType("Hospitality.CompGuest", throwOnError: true);
                guestJobType = assembly.GetType("Hospitality.LordJob_VisitColony", throwOnError: true);
                if (worker != Declared(owner, "TryExecuteWorker", typeof(bool), false, typeof(IncidentParms))) return;
                nativeSpawnGroup = Declared(owner, "SpawnGroup", typeof(bool), false, typeof(IncidentParms), typeof(Map));
                nativeSpawnPawns = Declared(owner, "SpawnPawns", typeof(void), false, typeof(IncidentParms), typeof(List<Pawn>));
                nativeGenerate = Declared(owner, "GenerateNewPawns", typeof(IEnumerable<Pawn>), false, typeof(IncidentParms), typeof(int));
                Type[] createArgs = { typeof(Faction), typeof(IntVec3), typeof(List<Pawn>), typeof(Map), typeof(bool), typeof(bool), typeof(int) };
                nativeCreateLord = Declared(owner, "CreateLord", typeof(void), true, createArgs);
                // Hospitality 1.1.8 moved the guest-lord body behind the public seven-argument entry.
                nativeCreateCore = TryDeclared(owner, "CreateLordCore", typeof(void), true, createArgs.Concat(new[] { typeof(bool) }).ToArray());
                nativeCreateRecovered = TryDeclared(owner, "CreateRecoveredLord", typeof(void), true, createArgs);
                if (nativeCreateCore != null)
                    LWLog.Message("Hospitality CreateLord split detected: hooking wrapper + core" + (nativeCreateRecovered == null ? "" : " + CreateRecoveredLord"));
                nativeInitialize = Declared(owner, "InitializePawnForLord", typeof(void), true, typeof(Pawn), typeof(Lord), mapComponentType);
                nativeAsk = Declared(owner, "AskForSafety", typeof(void), false,
                    typeof(IncidentParms), typeof(Map), typeof(string), typeof(Action), typeof(Action), typeof(Action));
                nativeShow = Declared(owner, "ShowAskMayComeDialog", typeof(void), true,
                    typeof(Faction), typeof(Map), typeof(TaggedString), typeof(Direction8Way), typeof(Action), typeof(Action), typeof(Action));
                nativeMaybeRevisit = Declared(owner, "MaybeRevisit", typeof(void), true, typeof(IncidentParms), typeof(Map), typeof(FloatRange));
                nativeRefresh = Declared(mapComponentType, "RefreshGuestListTotal", typeof(void), false);
                nativeGuestRegistered = Declared(guests, "OnLordSpawned", typeof(void), true, typeof(Lord));
                nativePawnTable = Declared(typeof(MainTabWindowUtility), nameof(MainTabWindowUtility.NotifyAllPawnTables_PawnsChanged), typeof(void), true);
                nativeValidGuest = Declared(utility, "ValidGuest", typeof(bool), true, typeof(Pawn), typeof(Faction));
                nativeSetup = Declared(utility, "SetupAsVisitor", typeof(void), true, typeof(Pawn));
                MethodInfo pool = Declared(utility, "GetKnownPawns", typeof(IEnumerable<Pawn>), true, typeof(IncidentParms));
                Declared(guestCompType, "ResetForGuest", typeof(void), false, typeof(Lord));
                if (planNewVisit != Declared(assembly.GetType("Hospitality.Utilities.GenericUtility"),
                    "PlanNewVisit", typeof(void), true, typeof(IIncidentTarget), typeof(float), typeof(Faction)))
                    throw new InvalidOperationException("unrecognized native visit scheduler");

                nativeAllow = Local(worker, "<TryExecuteWorker>g__Allow|");
                nativeRefuse = Local(worker, "<TryExecuteWorker>g__Refuse|");
                nativeDontAsk = Local(worker, "<TryExecuteWorker>g__DontAskAgain|");
                nativeBedOption = Local(nativeShow, "<ShowAskMayComeDialog>b__");
                workerOuter = Field(nativeAllow.DeclaringType, "<>4__this", owner);
                workerParms = Field(nativeAllow.DeclaringType, "parms", typeof(IncidentParms));
                workerMap = Field(nativeAllow.DeclaringType, "map", typeof(Map));
                bedMap = Field(nativeBedOption.DeclaringType, "map", typeof(Map));
                bedRefuse = Field(nativeBedOption.DeclaringType, "refuse", typeof(Action));
                dialogRoot = Field(typeof(Dialog_NodeTree), "curNode", typeof(DiaNode));
                guestLord = Field(guestCompType, "lord", typeof(Lord));
                guestBed = AccessTools.DeclaredField(guestCompType, "bed") ?? throw new InvalidOperationException("missing Hospitality bed");
                guestArea = Field(guestCompType, "guestArea_int", typeof(Area));
                shoppingArea = Field(guestCompType, "shoppingArea_int", typeof(Area));
                guestEntertain = Field(guestCompType, "entertain", typeof(bool));
                guestMakeFriends = Field(guestCompType, "makeFriends", typeof(bool));
                guestLeaving = Field(guestJobType, "leaving", typeof(bool));
                guestFood = Field(gameComponentType, "defaultFoodRestriction", typeof(FoodPolicy));
                guestTraderKind = Field(guests, "traderKindDef", typeof(TraderKindDef));
                mapDefaultArea = Field(mapComponentType, "defaultAreaRestriction", typeof(Area));
                mapShoppingArea = Field(mapComponentType, "defaultAreaShopping", typeof(Area));
                mapEntertain = Field(mapComponentType, "defaultEntertain", typeof(bool));
                mapMakeFriends = Field(mapComponentType, "defaultMakeFriends", typeof(bool));
                presentLords = Field(mapComponentType, "<PresentLords>k__BackingField", typeof(List<Lord>));
                presentGuests = Field(mapComponentType, "<PresentGuests>k__BackingField", typeof(HashSet<Pawn>));

                var activate = Declared(typeof(DiaOption), "Activate", typeof(void), false);
                var close = Declared(typeof(Dialog_NodeTree), nameof(Dialog_NodeTree.PostClose), typeof(void), false);
                var add = Declared(typeof(WindowStack), nameof(WindowStack.Add), typeof(void), false, typeof(Window));

                Site(worker, nativeSpawnGroup, nameof(SpawnAtNativeSite));
                Site(worker, planNewVisit, nameof(PlanAtNativeSite), required: false);
                Site(worker, nativeMaybeRevisit, nameof(RevisitAtNativeSite), required: false);
                Site(worker, nativeAsk, nameof(AskAtNativeSite));
                Site(nativeAllow, nativeSpawnGroup, nameof(SpawnAtNativeSite));
                Site(nativeDontAsk, nativeSpawnGroup, nameof(SpawnAtNativeSite));
                Site(nativeRefuse, nativeMaybeRevisit, nameof(RevisitAtNativeSite), required: false);
                Site(nativeAsk, nativeShow, nameof(ShowAtNativeSite));
                Site(nativeShow, add, nameof(AddAtNativeSite));
                Site(nativeSpawnGroup, nativeSpawnPawns, nameof(SpawnPawnsAtNativeSite));
                Site(nativeSpawnGroup, nativeCreateLord, nameof(CreateAtNativeSite));
                Site(nativeSpawnGroup, nativeRefresh, nameof(RefreshAtNativeSite), required: false);
                Site(nativeSpawnGroup, planNewVisit, nameof(PlanAtNativeSite), required: false);
                Site(nativeGuestRegistered, nativePawnTable, nameof(NotifyPawnTableAtNativeSite), required: false);
                Site(nativeRefresh, nativePawnTable, nameof(NotifyPawnTableAtNativeSite), required: false);
                MethodInfo select = Declared(owner, "GetPawnsToSpawn", typeof(IEnumerable<Pawn>), false, typeof(IncidentParms));
                Site(select, nativeGenerate, nameof(GenerateAtNativeSite));
                DiagnoseGuestStructure();
                foreach (var (method, rewrite) in guestCallSites)
                    Hook(harmony, method, transpiler: new HarmonyMethod(Adapter(nameof(ReplaceGuestCalls))), required: rewrite.required);
                Hook(harmony, worker, prefix: new HarmonyMethod(Adapter(nameof(EnterNativeWorker))) { priority = Priority.First + 1 },
                    finalizer: new HarmonyMethod(Adapter(nameof(LeaveNativeWorker))));
                guestCallSites.Add(CreationBody, new GuestRewrite { required = true });
                foreach (MethodInfo create in new[] { nativeCreateLord, nativeCreateCore, nativeCreateRecovered }.Where(m => m != null))
                    Hook(harmony, create, prefix: new HarmonyMethod(Adapter(nameof(EnterNativeCreate))) { priority = Priority.First },
                        transpiler: create == CreationBody ? new HarmonyMethod(Adapter(nameof(DeferNativePresentation))) : null,
                        finalizer: new HarmonyMethod(Adapter(nameof(LeaveNativeCreate))));
                Hook(harmony, pool, postfix: new HarmonyMethod(Adapter(nameof(FilterKnownPool))));
                Hook(harmony, activate, prefix: new HarmonyMethod(Adapter(nameof(BeginActivation))) { priority = Priority.First },
                    finalizer: new HarmonyMethod(Adapter(nameof(EndActivation))));
                Hook(harmony, close, postfix: new HarmonyMethod(Adapter(nameof(ObserveGuestClose))));
                VerifyInvitations();
                installed = true;
                string hash = "unknown";
                try
                {
                    if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
                        hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(assembly.Location)));
                }
                catch (Exception e) { LWLog.Warning("Hospitality assembly diagnostic unavailable: " + e.Message); }
                LWLog.Message($"Hospitality invitation adapter active for {assembly.GetName()} SHA256={hash}");
            }
            catch (Exception error) { DisableInvitations(error); }
        }

        private static void DiagnoseGuestStructure()
        {
            try
            {
                MethodInfo mapRegistered = TryDeclared(mapComponentType, "OnLordSpawned", typeof(void), false, typeof(Lord));
                if (mapRegistered == null || PatchProcessor.GetOriginalInstructions(nativeGuestRegistered).Count(i => i.Calls(mapRegistered)) != 1
                    || !VerifiedSpawnHandlers(nativeSpawnGroup.GetMethodBody()?.ExceptionHandlingClauses))
                    LWLog.Warning("Hospitality refresh/teardown structure drifted");
            }
            catch (Exception e) { LWLog.Warning("Hospitality structure diagnostic unavailable: " + e.Message); }
        }

        private static bool VerifiedSpawnHandlers(IList<ExceptionHandlingClause> handlers)
        {
            if (handlers == null || handlers.Count != 2) return false;
            ExceptionHandlingClause teardown = handlers.SingleOrDefault(h => h.Flags == ExceptionHandlingClauseOptions.Clause && h.CatchType == typeof(Exception));
            ExceptionHandlingClause enumeration = handlers.SingleOrDefault(h => h.Flags == ExceptionHandlingClauseOptions.Finally);
            return teardown != null && enumeration != null && enumeration.TryOffset >= teardown.HandlerOffset
                && enumeration.HandlerOffset + enumeration.HandlerLength <= teardown.HandlerOffset + teardown.HandlerLength;
        }

        private static IEnumerable<CodeInstruction> ReplaceGuestCalls(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            GuestRewrite rewrite = guestCallSites[__originalMethod];
            rewrite.Begin();
            var body = instructions.ToList();
            var changes = new List<(CodeInstruction call, MethodInfo replacement)>();
            foreach (var (method, replacement, required) in rewrite.sites)
            {
                CodeInstruction[] matches = body.Where(i => i.Calls(method)).ToArray();
                if (matches.Length != 1 || body.Any(i => i.Calls(replacement)))
                {
                    LWLog.Warning($"Hospitality {__originalMethod.Name} -> {method.Name}: {matches.Length} calls, expected one unreplaced call");
                    if (required) return body;
                    continue;
                }
                changes.Add((matches[0], replacement));
            }
            foreach (var (call, replacement) in changes)
            {
                call.opcode = OpCodes.Call;
                call.operand = replacement;
            }
            rewrite.written = true;
            return body;
        }

        private static IEnumerable<CodeInstruction> DeferNativePresentation(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase __originalMethod)
        {
            GuestRewrite rewrite = guestCallSites[__originalMethod];
            rewrite.Begin();
            var body = instructions.ToList();
            MethodInfo maker = AccessTools.DeclaredMethod(typeof(LordMaker), nameof(LordMaker.MakeNewLord));
            MethodInfo each = typeof(List<Pawn>).GetMethod(nameof(List<Pawn>.ForEach));
            MethodInfo remove = AccessTools.DeclaredMethod(VisitorWorkerType, "RemovePawnsFromMapLords", new[] { typeof(List<Pawn>), typeof(Map) });
            int make = body.FindIndex(i => i.Calls(maker)), init = body.FindIndex(i => i.Calls(each));
            int before = body.FindIndex(i => i.Calls(remove)) - 2;
            int register = body.FindIndex(i => i.Calls(nativeGuestRegistered)) - 2;
            int end = body.Count - 1;
            bool okay = new[] { maker, each, remove, nativeGuestRegistered }.All(m => m != null && body.Count(i => i.Calls(m)) == 1)
                && before == 5 && body[before].opcode == OpCodes.Ldarg_2 && body[before - 1].opcode == OpCodes.Stfld
                && init > make && init >= 2 && body[init - 2].opcode == OpCodes.Ldftn
                && body[init - 2].operand is MethodInfo initializer && initializer.DeclaringType?.DeclaringType == VisitorWorkerType
                && register > init && body[register].opcode == OpCodes.Ldloc_0 && body[register + 1].opcode == OpCodes.Ldfld
                && register + 3 == end && body[end].opcode == OpCodes.Ret
                && body.All(i => i.blocks.Count == 0)
                && body.Skip(init + 1).Take(register - init - 1).Count(i => i.operand is MethodInfo m
                    && m.DeclaringType == typeof(LetterStack) && m.Name == nameof(LetterStack.ReceiveLetter)) == 1
                && body.Skip(init + 1).Take(register - init - 1).Count(i => i.operand is MethodInfo m
                    && m.DeclaringType == typeof(PawnRelationUtility) && m.Name == nameof(PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter)) == 1;
            if (!okay) return body;
            guestInitializer = (MethodInfo)body[init - 2].operand;
            body[make].operand = Adapter(nameof(MakeGuestLordAtNativeSite));
            body[init].opcode = OpCodes.Call;
            body[init].operand = Adapter(nameof(InitializeInviteRoster));
            Label presentation = generator.DefineLabel(), registration = generator.DefineLabel(), finish = generator.DefineLabel();
            body[init + 1].labels.Add(presentation);
            body[register].labels.Add(registration);
            body[end].labels.Add(finish);
            // When the native block is replayed, its existing branch to registration lands on this guard.
            var replayCheck = new CodeInstruction(OpCodes.Ldarg_2);
            replayCheck.labels.AddRange(body[register].labels.Where(l => !l.Equals(registration)));
            body[register].labels.RemoveAll(l => !l.Equals(registration));
            body.InsertRange(register, new[]
            {
                replayCheck, new CodeInstruction(OpCodes.Call, Adapter(nameof(IsPresentationReplay))), new CodeInstruction(OpCodes.Brtrue, finish),
            });
            body.InsertRange(init + 1, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_2), new CodeInstruction(OpCodes.Call, Adapter(nameof(DeferPresentationFor))),
                new CodeInstruction(OpCodes.Brtrue, registration),
            });
            body.InsertRange(before, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_2), new CodeInstruction(OpCodes.Call, Adapter(nameof(IsPresentationReplay))),
                new CodeInstruction(OpCodes.Brtrue, presentation),
            });
            rewrite.written = TakeoverPresent(body);
            return body;
        }

        private static object Invoke(MethodInfo method, object receiver, params object[] args)
        {
            try { return method.Invoke(receiver, args); }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }

        private static bool EnterNativeWorker(IncidentWorker __instance, IncidentParms parms, MethodBase __originalMethod,
            ref bool __result, out WorkerFrame __state)
        {
            __state = null;
            if (!UnityData.IsInMainThread || __originalMethod == null || __instance == null
                || parms == null || __originalMethod.DeclaringType != VisitorWorkerType
                || (Bridge.CurrentVisit == null && nativeWorker == null) || !InvitationAdapterReady) return true;
            VisitExecution visit = Matching(__instance, parms, parms.target as Map);
            var frame = new WorkerFrame { previous = nativeWorker };
            nativeWorker = __state = frame;
            if (visit == null) return true;
            if (!StillOwned(visit) || visit.guest.workerEntered)
            {
                __result = false;
                return false;
            }
            visit.guest.workerEntered = true;
            frame.visit = visit;
            return true;
        }

        private static Exception LeaveNativeWorker(WorkerFrame __state, Exception __exception)
        {
            if (UnityData.IsInMainThread && __state != null && nativeWorker == __state) nativeWorker = __state.previous;
            return __exception;
        }

        // Positions 0/2/3 are the faction, roster and map on every entry, even with renamed parameters.
        private static bool EnterNativeCreate(Faction __0, List<Pawn> __2, Map __3, MethodBase __originalMethod, out CreateFrame __state)
        {
            __state = null;
            if (!UnityData.IsInMainThread
                || (__originalMethod != nativeCreateLord && __originalMethod != nativeCreateCore && __originalMethod != nativeCreateRecovered)
                || (createTicket == null && nativeCreate == null) || !InvitationAdapterReady) return true;
            var frame = new CreateFrame { previous = nativeCreate };
            nativeCreate = __state = frame;
            CreateTicket ticket = createTicket;
            if (ticket == null || ticket.faction != __0 || ticket.map != __3 || ticket.roster != __2) return true;
            if (ticket.taken)
            {
                // Allow one direct wrapper-to-core hop on both initial creation and presentation replay.
                if (__originalMethod == nativeCreateCore && !ticket.enteredCore && frame.previous?.ticket == ticket)
                {
                    ticket.enteredCore = true;
                    frame.ticket = ticket;
                    return true;
                }
                if (!ticket.replay) ticket.visit.ambiguous = true;
                return false;
            }
            if (__originalMethod != nativeCreateLord) return true;
            ticket.taken = true;
            frame.ticket = ticket;
            return true;
        }

        private static Exception LeaveNativeCreate(CreateFrame __state, Exception __exception)
        {
            if (UnityData.IsInMainThread && __state != null && nativeCreate == __state) nativeCreate = __state.previous;
            return __exception;
        }

        private static void InvokeCreate(VisitExecution visit, object[] args, bool replay)
        {
            CreateTicket previous = createTicket;
            createTicket = new CreateTicket { visit = visit, faction = (Faction)args[0], map = (Map)args[3], roster = (List<Pawn>)args[2], replay = replay };
            try { Invoke(nativeCreateLord, null, args); }
            finally { createTicket = previous; }
        }

        private static VisitExecution Matching(IncidentWorker worker, IncidentParms parms, Map map)
        {
            if (!UnityData.IsInMainThread || worker == null || parms == null || map == null || Bridge.CurrentVisit == null || !InvitationAdapterReady) return null;
            VisitExecution visit = Bridge.ExactVisit(worker, parms);
            return visit?.workerType == InviteWorker.Hospitality && map == visit.map ? visit : null;
        }

        private static bool StillOwned(VisitExecution visit) => visit != null && InvitationAdapterReady && UnityData.IsInMainThread
            && visit.game == Current.Game && visit.comp == LivingWorldComponent.Instance && visit.def == IncidentDefOf.VisitorGroup
            && Invitations.WorkerOf(visit.def, visit.worker) == InviteWorker.Hospitality;

        private static bool SpawnAtNativeSite(IncidentWorker worker, IncidentParms parms, Map map)
        {
            VisitExecution visit = Matching(worker, parms, map);
            if (visit == null || nativeWorker?.visit != visit)
            {
                VisitExecution previous = spawnOwner;
                spawnOwner = null;
                try { return Bridge.SpawnGuests(parms, map, () => (bool)Invoke(nativeSpawnGroup, worker, parms, map)); }
                finally { spawnOwner = previous; }
            }
            if (visit.guest.entered) return false;
            GuestSpawnLedger ledger = visit.guest;
            ledger.entered = true;
            VisitExecution old = spawnOwner;
            spawnOwner = visit;
            try
            {
                ledger.result = (bool)Invoke(nativeSpawnGroup, worker, parms, map);
                ledger.returned = true;
                return ledger.result;
            }
            finally { spawnOwner = old; }
        }

        private static void SpawnPawnsAtNativeSite(IncidentWorker worker, IncidentParms parms, List<Pawn> pawns)
        {
            VisitExecution visit = spawnOwner;
            if (Matching(worker, parms, parms?.target as Map) == visit && visit != null && visit.guest.roster == null && pawns != null)
            {
                visit.guest.roster = pawns;
                Bridge.CaptureBeforeVisitSpawn(visit);
                visit.freshGuests = new HashSet<Pawn>();
            }
            Invoke(nativeSpawnPawns, worker, parms, pawns);
        }

        private static IEnumerable<Pawn> GenerateAtNativeSite(IncidentWorker worker, IncidentParms parms, int count)
        {
            var pawns = (IEnumerable<Pawn>)Invoke(nativeGenerate, worker, parms, count);
            VisitExecution visit = spawnOwner;
            return visit == null || Matching(worker, parms, parms?.target as Map) != visit || pawns == null ? pawns : RecordGenerated(visit, pawns);
        }

        private static IEnumerable<Pawn> RecordGenerated(VisitExecution visit, IEnumerable<Pawn> pawns)
        {
            foreach (Pawn pawn in pawns)
            {
                if (spawnOwner == visit && StillOwned(visit) && pawn != null && visit.preSpawnPawns?.Contains(pawn) == false)
                    visit.freshGuests?.Add(pawn);
                yield return pawn;
            }
        }

        private static void CreateAtNativeSite(Faction faction, IntVec3 spot, List<Pawn> pawns, Map map, bool show, bool upset, int duration)
        {
            VisitExecution visit = spawnOwner;
            bool owned = visit != null && visit == Bridge.CurrentVisit && visit.game == Current.Game && visit.map == map && visit.guest.roster == pawns && pawnRosterValid(pawns)
                && visit.party.Faction == faction && !visit.guest.created;
            object[] args = { faction, spot, pawns, map, show, upset, duration };
            if (!owned) { Invoke(nativeCreateLord, null, args); return; }
            visit.guest.created = true;
            visit.roster = pawns;
            visit.originalPawns = pawns.ToArray();
            visit.guest.presentation = args;
            try
            {
                InvokeCreate(visit, args, replay: false);
                Bridge.CaptureSurvivingRoster(visit, lord => lord.LordJob?.GetType() == guestJobType);
            }
            catch
            {
                if (visit.transfer != null) Figures.RollbackInvited(visit.transfer);
                throw;
            }

            static bool pawnRosterValid(List<Pawn> roster) => roster != null && roster.Count > 0;
        }

        private static Lord MakeGuestLordAtNativeSite(Faction faction, LordJob job, Map map, IEnumerable<Pawn> pawns)
        {
            VisitExecution visit = nativeCreate?.ticket?.visit;
            if (visit == null || !ReferenceEquals(visit, spawnOwner) || visit.map != map || visit.roster != pawns || visit.party.Faction != faction
                || visit.job != null) return LordMaker.MakeNewLord(faction, job, map, pawns);
            visit.job = job;
            if (job?.GetType() != guestJobType) visit.ambiguous = true;
            return Bridge.MakeInviteLord(visit, faction, job, map, pawns, InviteWorker.Hospitality);
        }

        private static VisitExecution ExactGuestCreation(List<Pawn> pawns) =>
            UnityData.IsInMainThread && nativeCreate?.ticket is { replay: false } ticket && InvitationAdapterReady
                && ticket.visit.game == Current.Game && ticket.roster == pawns ? ticket.visit : null;

        private static bool DeferPresentationFor(List<Pawn> pawns)
        {
            VisitExecution visit = ExactGuestCreation(pawns);
            if (visit?.LiveGroup() != true) return false;
            visit.guest.presentationDeferred = true;
            return true;
        }

        private static bool IsPresentationReplay(List<Pawn> pawns) => UnityData.IsInMainThread
            && nativeCreate?.ticket is { replay: true } ticket && InvitationAdapterReady && ticket.visit.game == Current.Game && ticket.roster == pawns;

        private static void InitializeInviteRoster(List<Pawn> pawns, Action<Pawn> native)
        {
            VisitExecution visit = ExactGuestCreation(pawns);
            if (visit == null || visit.guest.initialized != null)
            {
                pawns.ForEach(native);
                return;
            }
            GuestSpawnLedger ledger = visit.guest;
            ledger.initializer = native;
            ledger.initialized = new Pawn[pawns.Count];
            if (visit.lord != null && pawns.All(p => GuestComp(p) != null && p.ownership != null && p.mindState != null))
                Bridge.PrepareInviteTransfer(visit, pawns);
            for (int i = 0; i < pawns.Count; ++i)
            {
                Pawn pawn = pawns[i];
                try
                {
                    if (visit.transfer?.parent == pawn) Invoke(nativeSetup, null, pawn);
                    native(pawn);
                    ledger.initialized[i] = pawn;
                }
                catch (Exception error)
                {
                    InviteTransfer handle = visit.transfer;
                    if (handle == null || handle.parent != pawn) throw;
                    Figures.RollbackInvited(handle);
                    Bridge.RecordArrivalFailure(visit, InviteEnd.Failed, InviteFailure.Error);
                    LWLog.Error("invitation Hospitality guest initialization: " + error);
                    if (handle.displacedRestored)
                    {
                        native(handle.displaced);
                        ledger.initialized[i] = handle.displaced;
                    }
                    else i--;
                }
            }
        }

        private static ThingComp GuestComp(Pawn pawn) =>
            pawn?.AllComps.FirstOrDefault(c => c.GetType() == guestCompType);

        private static object GuestMap(Map map) => map?.components.FirstOrDefault(c => c.GetType() == mapComponentType);

        internal static bool Registered(VisitExecution visit)
        {
            if (!visit.LiveGroup() || visit.job?.GetType() != guestJobType || (bool)guestLeaving.GetValue(visit.job)
                || visit.guest.initialized == null || visit.guest.initialized.Length != visit.roster.Count) return false;
            object mapComp = GuestMap(visit.map);
            if (mapComp == null || presentLords.GetValue(mapComp) is not List<Lord> lords || !lords.Contains(visit.lord)
                || presentGuests.GetValue(mapComp) is not HashSet<Pawn> guests) return false;
            for (int i = 0; i < visit.roster.Count; i++)
            {
                Pawn pawn = visit.roster[i];
                ThingComp comp = GuestComp(pawn);
                if (pawn == null || pawn != visit.guest.initialized[i] || !pawn.Spawned || pawn.Map != visit.map || pawn.lord != visit.lord
                    || pawn.Faction != visit.party.Faction || !guests.Contains(pawn) || comp == null || guestLord.GetValue(comp) != visit.lord
                    || !Equals(mapEntertain.GetValue(mapComp), guestEntertain.GetValue(comp))
                    || !Equals(mapMakeFriends.GetValue(mapComp), guestMakeFriends.GetValue(comp))
                    || guestArea.GetValue(comp) != mapDefaultArea.GetValue(mapComp) || shoppingArea.GetValue(comp) != mapShoppingArea.GetValue(mapComp)
                    || pawn.mindState?.wantsToTradeWithColony != true || pawn.trader?.traderKind != (TraderKindDef)guestTraderKind.GetValue(null))
                    return false;
            }
            return true;
        }

        private static void RefreshAtNativeSite(object mapComp)
        {
            VisitExecution visit = spawnOwner;
            if (!StillOwned(visit) || mapComp != GuestMap(visit.map))
            {
                Invoke(nativeRefresh, mapComp);
                return;
            }
            try { Invoke(nativeRefresh, mapComp); }
            catch (Exception error)
            {
                try
                {
                    RebuildGuestRegistration(visit, mapComp);
                    if (!visit.LiveGroup()) throw new InvalidOperationException("the native guest group did not survive refresh");
                }
                catch
                {
                    if (visit.transfer != null) Figures.RollbackInvited(visit.transfer);
                    throw;
                }
                LWLog.Error("invitation recovered Hospitality guest refresh: " + error);
            }
        }

        private static void RebuildGuestRegistration(VisitExecution visit, object mapComp)
        {
            var lords = (List<Lord>)presentLords.GetValue(mapComp);
            var guests = (HashSet<Pawn>)presentGuests.GetValue(mapComp);
            lords.Clear();
            guests.Clear();
            foreach (Lord lord in visit.map.lordManager.lords)
            {
                if (lord?.LordJob == null || !guestJobType.IsInstanceOfType(lord.LordJob) || (bool)guestLeaving.GetValue(lord.LordJob)) continue;
                lords.Add(lord);
                foreach (Pawn pawn in lord.ownedPawns)
                    if (pawn != null) guests.Add(pawn);
            }
        }

        private static void NotifyPawnTableAtNativeSite()
        {
            VisitExecution visit = spawnOwner;
            if (!StillOwned(visit)) { MainTabWindowUtility.NotifyAllPawnTables_PawnsChanged(); return; }
            try { MainTabWindowUtility.NotifyAllPawnTables_PawnsChanged(); }
            catch (Exception error)
            {
                if (visit.guest.pawnTableFault) return;
                visit.guest.pawnTableFault = true;
                LWLog.Error("invitation Hospitality pawn table: " + error);
            }
        }

        private static void PlanAtNativeSite(IIncidentTarget target, float days, Faction faction)
        {
            VisitExecution visit = nativeWorker?.visit;
            if (StillOwned(visit) && visit.map == target && visit.party.Faction == faction) visit.nativeScheduling = true;
            Invoke(planNewVisit, null, target, days, faction);
        }

        private static void RevisitAtNativeSite(IncidentParms parms, Map map, FloatRange days)
        {
            VisitExecution visit = nativeWorker?.visit;
            if (StillOwned(visit) && visit.parms == parms && visit.map == map) visit.nativeScheduling = true;
            Invoke(nativeMaybeRevisit, null, parms, map, days);
        }

        private static void FilterUnavailableGuests(ref IEnumerable<Pawn> __result)
        {
            if (__result != null && UnityData.IsInMainThread && Riders.EntryAllowed && !LivingWorldMod.PreparingForRemoval)
                __result = __result.Where(AvailableGuest);
        }

        // WorldPawns includes caravan members. Riders and couriers can be committed
        // to a party by ID alone. A free former guest can still be a known figure.
        private static bool AvailableGuest(Pawn pawn) =>
            pawn is { holdingOwner: null, teleporting: false } && !pawn.IsPrisoner && !pawn.IsSlave
            && !pawn.IsBorrowedByAnyFaction() && !Invitations.InKidnapCustody(pawn) && Taken.Of(pawn) == null
            && !Wards.IsGuest(pawn) && Homeward.TripOf(pawn) == null && !Couriers.Reserved(pawn)
            && !Riders.Riding(Figures.Of(pawn));

        private static void FilterKnownPool(IncidentParms parms, ref IEnumerable<Pawn> __result)
        {
            if (parms == null || __result == null || !UnityData.IsInMainThread
                || Invitations.Current == null || !Invitations.Active) return;
            IncidentDef def = IncidentDefOf.VisitorGroup;
            if (Invitations.ReadWorker(def)?.GetType() == VisitorWorkerType) __result = WithoutReserved(__result);
        }

        private static IEnumerable<Pawn> WithoutReserved(IEnumerable<Pawn> original)
        {
            Invitation expected = Invitations.Current;
            Pawn parent = expected == null ? null : Invitations.LiveFigure(expected.figureId)?.pawn;
            foreach (Pawn pawn in original)
                if (pawn != parent || parent == null || Invitations.Current != expected || !Invitations.ReservesPawn(pawn)) yield return pawn;
        }

        internal static bool CanPrepareInvitedGuest(Pawn pawn, IncidentParms parms)
        {
            if (!InvitationAdapterReady || pawn == null || parms?.target is not Map map || pawn.Downed || pawn.story == null || pawn.Name == null
                || pawn.ownership == null || pawn.ownership.OwnedBed != null || pawn.workSettings == null || pawn.needs == null || pawn.mindState == null
                || GuestMap(map) == null || GuestComp(pawn) is not ThingComp comp || guestBed.GetValue(comp) != null
                || !Find.WorldPawns.Contains(pawn) || pawn.Spawned || Invitations.QuestReserved(pawn)) return false;
            GameComponent gameComp = Current.Game.GetComponent(gameComponentType);
            return gameComp != null && guestFood.GetValue(gameComp) != null && guestTraderKind.GetValue(null) != null
                && (bool)Invoke(nativeValidGuest, null, pawn, parms.faction);
        }

        internal static bool CaptureInviteGuestState(Pawn pawn, VisitExecution visit, out Action restore)
        {
            restore = null;
            if (!CanPrepareInvitedGuest(pawn, visit.parms)) return false;
            ThingComp comp = GuestComp(pawn);
            var fields = guestCompType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            var scalar = fields.Where(f => !f.IsInitOnly).ToDictionary(f => f, f => f.GetValue(comp));
            if (AccessTools.DeclaredField(guestCompType, "boughtItems")?.GetValue(comp) is not List<int> bought
                || AccessTools.DeclaredField(guestCompType, "failedCharms")?.GetValue(comp) is not Dictionary<Pawn, int> charms)
                return false;
            int[] boughtBefore = bought.ToArray();
            var charmsBefore = charms.ToArray();
            var needs = pawn.needs.AllNeeds.ToArray();
            var levels = needs.Select(n => n.CurLevel).ToArray();
            var work = pawn.workSettings;
            FieldInfo priorities = AccessTools.DeclaredField(typeof(Pawn_WorkSettings), "priorities");
            if (priorities == null) return false;
            object priorWork = priorities.GetValue(work);
            var timetable = pawn.timetable;
            var food = pawn.foodRestriction;
            var foodPolicy = food?.CurrentFoodPolicy;
            var drug = pawn.drugs;
            var drugPolicy = drug?.CurrentPolicy;
            var reading = pawn.reading;
            var trader = pawn.trader;
            var traderKind = trader?.traderKind;
            bool wantsTrade = pawn.mindState.wantsToTradeWithColony;
            restore = () =>
            {
                foreach (var entry in scalar) entry.Key.SetValue(comp, entry.Value);
                bought.Clear();
                bought.AddRange(boughtBefore);
                charms.Clear();
                foreach (var entry in charmsBefore) charms.Add(entry.Key, entry.Value);
                pawn.needs.AllNeeds.Clear();
                pawn.needs.AllNeeds.AddRange(needs);
                pawn.needs.BindDirectNeedFields();
                for (int i = 0; i < needs.Length; i++) needs[i].CurLevel = levels[i];
                pawn.workSettings = work;
                priorities.SetValue(work, priorWork);
                pawn.timetable = timetable;
                pawn.foodRestriction = food;
                if (food != null) food.CurrentFoodPolicy = foodPolicy;
                pawn.drugs = drug;
                if (drug != null) drug.CurrentPolicy = drugPolicy;
                pawn.reading = reading;
                pawn.trader = trader;
                if (trader != null) trader.traderKind = traderKind;
                pawn.mindState.wantsToTradeWithColony = wantsTrade;
            };
            return true;
        }

        internal static void ClearRetiredGuestLord(Pawn pawn, Lord lord)
        {
            if (guestLord == null || lord == null || pawn == null || pawn.Spawned || pawn.GetLord() == lord) return;
            ThingComp comp = GuestComp(pawn);
            if (comp != null && guestLord.GetValue(comp) == lord) guestLord.SetValue(comp, null);
        }

        private static void AskAtNativeSite(IncidentWorker worker, IncidentParms parms, Map map, string reason, Action allow, Action refuse, Action dontAsk)
        {
            VisitExecution visit = Matching(worker, parms, map);
            if (visit == null || nativeWorker?.visit != visit)
            {
                bool delayed = Bridge.RememberGuestQuestion(worker, parms, map);
                void Decline()
                {
                    Bridge.PendingVisitOrigin.Remove(parms);
                    refuse();
                }
                AskFrame prior = askFrame;
                askFrame = null;
                try { Invoke(nativeAsk, worker, parms, map, reason, allow, delayed ? (Action)Decline : refuse, dontAsk); }
                finally { askFrame = prior; }
                return;
            }
            AskFrame previous = askFrame;
            askFrame = new AskFrame { visit = visit, allow = allow, refuse = refuse, dontAsk = dontAsk };
            try
            {
                if (!NativeOption(allow, nativeAllow, visit) || !NativeOption(refuse, nativeRefuse, visit)
                    || !NativeOption(dontAsk, nativeDontAsk, visit))
                {
                    visit.ambiguous = true;
                    return;
                }
                Invoke(nativeAsk, worker, parms, map, reason, allow, refuse, dontAsk);
                if (!askFrame.exposed) visit.ambiguous = true;
            }
            finally { askFrame = previous; }
        }

        private static bool NativeOption(Action action, MethodInfo method, VisitExecution visit) => action != null
            && action.Method == method && action.Target != null && action.Target.GetType() == nativeAllow.DeclaringType
            && workerOuter.GetValue(action.Target) == visit.worker && workerParms.GetValue(action.Target) == visit.parms
            && workerMap.GetValue(action.Target) == visit.map;

        private static void ShowAtNativeSite(Faction faction, Map map, TaggedString reason, Direction8Way direction, Action allow, Action refuse, Action dontAsk)
        {
            AskFrame frame = askFrame;
            if (frame == null)
            {
                Invoke(nativeShow, null, faction, map, reason, direction, allow, refuse, dontAsk);
                return;
            }
            if (!StillOwned(frame.visit) || frame.showOpen || frame.visit.map != map || frame.visit.party.Faction != faction
                || frame.allow != allow || frame.refuse != refuse || frame.dontAsk != dontAsk)
            {
                frame.visit.ambiguous = true;
                return;
            }
            frame.showOpen = true;
            try { Invoke(nativeShow, null, faction, map, reason, direction, allow, refuse, dontAsk); }
            finally { frame.showOpen = false; }
        }

        private static void AddAtNativeSite(WindowStack stack, Window window)
        {
            AskFrame frame = askFrame;
            if (frame?.showOpen != true)
            {
                stack.Add(window);
                return;
            }
            if (!StillOwned(frame.visit) || frame.exposed || stack != Find.WindowStack || window is not Dialog_NodeTree dialog
                || dialogRoot.GetValue(dialog) is not DiaNode root || !BeginDecision(frame, dialog, root))
            {
                frame.visit.ambiguous = true;
                return;
            }
            frame.exposed = true;
            stack.Add(window);
        }

        private static bool BeginDecision(AskFrame frame, Dialog_NodeTree window, DiaNode root)
        {
            VisitExecution visit = frame.visit;
            if (visit.decision != null || root.options.Count is < 3 or > 4 || root.options.Any(o => o == null || !o.resolveTree || o.action == null))
                return false;
            DiaOption allow = root.options[0], refuse = root.options[1], dontAsk = root.options[^1];
            if (allow.action != frame.allow || refuse.action != frame.refuse || dontAsk.action != frame.dontAsk) return false;
            if (root.options.Count == 4)
            {
                Action bed = root.options[2].action;
                if (bed.Method != nativeBedOption || bed.Target == null || bedMap.GetValue(bed.Target) != visit.map
                    || !Equals(bedRefuse.GetValue(bed.Target), frame.refuse)) return false;
            }
            var token = new GuestDecisionToken(visit, window, root);
            foreach (DiaOption option in root.options)
            {
                DiaOption captured = option;
                token.options.Add(captured, (captured.action, captured != allow && captured != dontAsk));
                captured.action = () => ResumeHospitality(token, captured);
            }
            visit.decision = token;
            decisions[visit.party] = token;
            return true;
        }

        private sealed class ActivationFrame
        {
            internal GuestDecisionToken token;
            internal DiaOption option;
            internal ActivationFrame prior;
        }

        private static bool BeginActivation(DiaOption __instance, out ActivationFrame __state)
        {
            __state = null;
            if (!UnityData.IsInMainThread || __instance == null || decisions.Count == 0 || !InvitationAdapterReady) return true;
            GuestDecisionToken token = decisions.Values.FirstOrDefault(d => d.options.ContainsKey(__instance));
            if (token == null) return true;
            if (token.phase != GuestDecisionPhase.Waiting || token.closed || __instance.dialog != token.window
                || dialogRoot.GetValue(token.window) != token.root || !Find.WindowStack.IsOpen(token.window) || !LiveDecision(token)) return false;
            __state = new ActivationFrame { token = token, option = __instance, prior = activation };
            token.phase = GuestDecisionPhase.Activating;
            activation = __state;
            return true;
        }

        private static Exception EndActivation(ActivationFrame __state, Exception __exception)
        {
            if (!UnityData.IsInMainThread || __state == null || activation != __state) return __exception;
            activation = __state.prior;
            if (__state.token.phase == GuestDecisionPhase.Activating)
            {
                __state.token.phase = GuestDecisionPhase.Waiting;
                __state.token.closed = !Find.WindowStack.IsOpen(__state.token.window);
            }
            return __exception;
        }

        private static void ObserveGuestClose(Dialog_NodeTree __instance)
        {
            if (!UnityData.IsInMainThread || __instance == null || decisions.Count == 0 || !InvitationAdapterReady) return;
            GuestDecisionToken token = decisions.Values.FirstOrDefault(d => d.window == __instance);
            if (token != null && activation?.token != token) token.closed = true;
        }

        private static bool LiveDecision(GuestDecisionToken token)
        {
            VisitExecution visit = token.visit;
            return StillOwned(visit) && visit.LiveOwner() && visit.parms == visit.party.deferredParms;
        }

        internal static GuestArrivalOutcome ResumeHospitality(GuestDecisionToken token, DiaOption option)
        {
            if (!UnityData.IsInMainThread || token == null || option == null || activation?.token != token || activation.option != option
                || token.phase != GuestDecisionPhase.Activating
                || token.closed || !token.options.TryGetValue(option, out var selected) || !LiveDecision(token) || selected.action == null)
                return GuestArrivalOutcome.Stale;
            VisitExecution visit = token.visit;
            token.phase = GuestDecisionPhase.Consumed;
            decisions.Remove(visit.party);
            visit.explicitRefusal = selected.refusal;
            GuestArrivalOutcome outcome = GuestArrivalOutcome.Stale;
            Bridge.WithVisit(visit, () =>
            {
                Exception error = null;
                WorkerFrame previous = nativeWorker;
                nativeWorker = new WorkerFrame { visit = visit, previous = previous };
                try { selected.action(); }
                catch (Exception e) { error = e; }
                finally { nativeWorker = previous; }
                outcome = FinishGuestSpawn(visit, error == null, error);
                if (error != null) LWLog.Error("invitation Hospitality decision: " + error);
                return Bridge.FinishVisit(visit, outcome, asynchronous: true);
            });
            return outcome;
        }

        private static void Retire(GuestDecisionToken token, bool close)
        {
            token.phase = GuestDecisionPhase.Retired;
            if (decisions.TryGetValue(token.visit.party, out GuestDecisionToken owner) && owner == token)
                decisions.Remove(token.visit.party);
            if (close && Find.WindowStack?.IsOpen(token.window) == true)
                Find.WindowStack.TryRemove(token.window, doCloseSound: false);
        }

        internal static bool AwaitingDecision(WorldParty party) => party != null && decisions.TryGetValue(party, out GuestDecisionToken token)
            && token.phase == GuestDecisionPhase.Waiting && !token.closed && LiveDecision(token) && Find.WindowStack.IsOpen(token.window);

        internal static bool ResolveClosedDecision(WorldParty party)
        {
            if (!UnityData.IsInMainThread || party == null || !decisions.TryGetValue(party, out GuestDecisionToken token)
                || token.phase != GuestDecisionPhase.Waiting) return false;
            VisitExecution visit = token.visit;
            if (!LiveDecision(token))
            {
                Retire(token, close: true);
                bool liveLeg = visit.LiveOwner();
                if (visit.game == Current.Game && visit.booking == Invitations.Current)
                    Invitations.End(visit.booking, liveLeg ? InviteEnd.Unsupported : InviteEnd.DidNotCome);
                return liveLeg; // let the replacement worker take the preserved parms on the next step
            }
            if (!token.closed && Find.WindowStack.IsOpen(token.window)) return false;
            Retire(token, close: true);
            Bridge.WithVisit(visit, () => Bridge.FinishVisit(visit, GuestArrivalOutcome.NeedsTurnback, asynchronous: true));
            return true;
        }

        internal static void ResolveClosedDecisionsBeforeSave()
        {
            if (decisions.Count == 0) return;
            foreach (WorldParty party in decisions.Keys.ToArray()) ResolveClosedDecision(party);
        }

        internal static void NotifyInvitationPartyRemoved(WorldParty party)
        {
            if (party != null && decisions.TryGetValue(party, out var token)) Retire(token, close: true);
        }

        internal static bool RetireLostDecision(WorldParty party)
        {
            if (party == null || !decisions.TryGetValue(party, out var token)) return false;
            Retire(token, close: true);
            return token.visit.nativeScheduling;
        }

        internal static void ResetInvitationStatics()
        {
            foreach (GuestDecisionToken token in decisions.Values) token.phase = GuestDecisionPhase.Retired;
            decisions.Clear();
            spawnOwner = null;
            activation = null;
            askFrame = null;
            nativeWorker = null;
            nativeCreate = null;
            createTicket = null;
        }

        internal static GuestArrivalOutcome FinishGuestSpawn(VisitExecution visit, bool result, Exception error)
        {
            if (visit == null || visit != Bridge.CurrentVisit || !visit.LiveOwner()) return GuestArrivalOutcome.Stale;
            if (visit.committed) return GuestArrivalOutcome.LiveGroup;
            if (visit.decision is GuestDecisionToken token && token.phase == GuestDecisionPhase.Constructing)
            {
                if (error == null && result && !visit.ambiguous && !token.closed && StillOwned(visit) && visit.party.deferredParms == null
                    && Find.WindowStack.IsOpen(token.window) && !visit.nativeScheduling && !visit.guest.entered)
                {
                    visit.party.deferredParms = visit.parms;
                    token.phase = GuestDecisionPhase.Waiting;
                    return GuestArrivalOutcome.Waiting;
                }
                Retire(token, close: true);
                return GuestArrivalOutcome.NeedsTurnback;
            }

            InviteTransfer handle = visit.transfer;
            if (visit.LiveGroup())
            {
                if (handle != null && !Bridge.SealInviteTransfer(visit))
                {
                    try
                    {
                        RestoreOrdinaryGuests(visit, handle);
                    }
                    catch (Exception recoveryError)
                    {
                        LWLog.Error("invitation Hospitality rollback recovery: " + recoveryError);
                        ReleaseFailedGuests(visit);
                    }
                }
                if (visit.committed || visit.LiveGroup())
                {
                    Bridge.CountInviteVisit(visit);
                    if (visit.context != null)
                    {
                        Invitations.Present(() => VisitorStories.Thank(visit.comp, visit.context));
                        foreach (Pawn pawn in visit.lord.ownedPawns.ToArray())
                            if (pawn != null) Invitations.Present(() => VisitorStories.ApplyArrivalStory(pawn, visit.context.story));
                    }
                    PresentGuestLetter(visit);
                    Bridge.PresentReunion(visit);
                    return GuestArrivalOutcome.LiveGroup;
                }
            }

            if (visit.transfer != null) Figures.RollbackInvited(visit.transfer);
            if (visit.lord != null && visit.roster != null)
                foreach (Pawn pawn in visit.roster)
                    if (pawn != null) Figures.ReconcileVisitPawn(pawn, visit.lord);
            if (visit.context != null) visit.comp.contexts.Remove(visit.context);
            if (visit.explicitRefusal || visit.nativeScheduling) return GuestArrivalOutcome.NativeHandledNoGroup;
            if (handle != null || visit.guest.created) return GuestArrivalOutcome.NeedsTurnback;
            if (visit.guest.entered)
                return visit.guest.returned && visit.guest.result ? GuestArrivalOutcome.NativeHandledNoGroup : GuestArrivalOutcome.NeedsTurnback;
            return visit.decision == null && error == null && result && !visit.ambiguous
                ? GuestArrivalOutcome.NativeHandledNoGroup : GuestArrivalOutcome.NeedsTurnback;
        }

        private static void RestoreOrdinaryGuests(VisitExecution visit, InviteTransfer handle)
        {
            if (!visit.LiveGroup()) return;
            if (handle.displacedRestored && handle.displaced.lord == visit.lord)
                visit.guest.initializer(handle.displaced);
            // Other live guests may have changed policy. Reconcile membership without
            // reinitializing them or checking their preferences against map defaults.
            object mapComp = GuestMap(visit.map);
            RebuildGuestRegistration(visit, mapComp);
            if (presentGuests.GetValue(mapComp) is not HashSet<Pawn> guests
                || visit.lord.ownedPawns.Any(p => p is { Spawned: true } && p.lord == visit.lord
                    && (!guests.Contains(p) || GuestComp(p) is not ThingComp comp || guestLord.GetValue(comp) != visit.lord)))
                throw new InvalidOperationException("the restored guest group did not register");
        }

        private static void ReleaseFailedGuests(VisitExecution visit)
        {
            foreach (Pawn pawn in visit.roster.ToArray())
            {
                if (!Figures.HasSpawnedMapCustody(pawn, visit.map) || pawn.lord != visit.lord || pawn.Faction != visit.party.Faction
                    || pawn.IsPrisoner || pawn.IsSlave) continue;
                Invitations.Present(() =>
                {
                    visit.lord.RemovePawn(pawn);
                    if (Figures.HasSpawnedMapCustody(pawn, visit.map) && pawn.lord == null && pawn.Faction == visit.party.Faction
                        && !pawn.IsPrisoner && !pawn.IsSlave) pawn.DeSpawn();
                });
                Invitations.Present(() => Figures.ReconcileVisitPawn(pawn, visit.lord));
            }
            Invitations.Present(() => RebuildGuestRegistration(visit, GuestMap(visit.map)));
        }

        private static void PresentGuestLetter(VisitExecution visit)
        {
            GuestSpawnLedger ledger = visit.guest;
            if (!InvitationAdapterReady || !ledger.presentationDeferred || ledger.published || ledger.presentation == null || !visit.LiveGroup()) return;
            List<Pawn> live = visit.roster.Where(p => p is { Spawned: true } && p.Map == visit.map && p.lord == visit.lord).ToList();
            if (live.Count == 0) return;
            ledger.published = true;
            object[] args = ledger.presentation;
            if (live.Count != visit.roster.Count)
            {
                args = (object[])args.Clone();
                args[2] = live;
            }
            Invitations.Present(() => InvokeCreate(visit, args, replay: true));
        }
    }
}
