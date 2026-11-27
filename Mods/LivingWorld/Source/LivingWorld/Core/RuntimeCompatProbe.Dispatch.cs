using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    internal static partial class RuntimeCompatProbe
    {
        private const string UnknownDispatcher = "unknown dispatcher";
        private const int DispatcherBindingLimit = 8;
        [ThreadStatic] private static DispatchBinding localDispatcher;

        private sealed class DispatchBinding(Session owner, int index, MethodInfo target, MethodInfo[] worldCalls, MethodBase replayCallback)
        {
            internal readonly Session Owner = owner;
            internal readonly int Index = index;
            internal readonly string Name = "ButterPlusPlus: " + Signature(target);
            internal readonly MethodInfo[] WorldCalls = worldCalls;
            internal readonly MethodBase ReplayCallback = replayCallback;
            internal bool BodyBound;
        }

        private static void InstallButterPlusPlus(Session current)
        {
            try
            {
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => a.GetName().Name == "ButterPlusPlus").Take(2).ToArray();
                if (assemblies.Length != 1)
                {
                    current.Binding("dispatcher", "ButterPlusPlus", false, disabled: assemblies.Length == 0);
                    return;
                }
                InstallDispatchers(current, assemblies[0], "ButterPlusPlus.", new[]
                {
                    Exact(typeof(World), nameof(World.WorldTick)),
                    Exact(typeof(WorldComponentUtility), nameof(WorldComponentUtility.WorldComponentTick), typeof(World)),
                    Exact(typeof(WorldComponent), nameof(WorldComponent.WorldComponentTick)),
                });
            }
            catch { current.Binding("dispatcher", "ButterPlusPlus", false); }
        }

        private static void InstallDispatchers(Session current, Assembly assembly, string typePrefix, MethodInfo[] worldCalls)
        {
            var tickPatch = assembly.GetType(typePrefix + "TickManagerPatch", throwOnError: false);
            var compat = assembly.GetType(typePrefix + "DoSingleTickCompat", throwOnError: false);
            var replay = compat == null ? null : Exact(compat, "InvokePostfixes", typeof(TickManager));
            if (replay?.DeclaringType?.Assembly == assembly && replay.IsStatic && replay.ReturnType == typeof(void))
                current.BindDispatcher(replay, worldCalls: null);
            else current.Binding("dispatcher", "ButterPlusPlus.DoSingleTickCompat.InvokePostfixes", false);
            BindWorldDispatch(current, tickPatch?.Assembly == assembly ? tickPatch : null, worldCalls);
        }

        private static void BindWorldDispatch(Session current, Type tickPatch, MethodInfo[] worldCalls)
        {
            // Scan only the tick patch and its compiler-generated work delegates. A method must
            // contain a call to the world tick entry. A scheduler that only queues work gives no evidence.
            var matches = new List<MethodInfo>();
            if (tickPatch != null)
            {
                var nested = tickPatch.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(t => t.IsDefined(typeof(CompilerGeneratedAttribute), false));
                foreach (var type in nested.Prepend(tickPatch))
                {
                    foreach (var method in AccessTools.GetDeclaredMethods(type))
                    {
                        if (method.ContainsGenericParameters || method.GetMethodBody() == null) continue;
                        if (!PatchProcessor.GetOriginalInstructions(method).Any(i => CallsWorld(i, worldCalls))) continue;
                        matches.Add(method);
                        if (matches.Count > DispatcherBindingLimit)
                        {
                            current.Binding("dispatcher", "ButterPlusPlus world dispatch limit", false);
                            return;
                        }
                    }
                }
            }
            if (matches.Count == 0) current.Binding("dispatcher", "ButterPlusPlus world dispatch", false);
            foreach (var method in matches) current.BindDispatcher(method, worldCalls);
        }

        private static bool CallsWorld(CodeInstruction instruction, MethodInfo[] worldCalls) =>
            worldCalls.Any(method => method != null && instruction.Calls(method));

        private static IEnumerable<CodeInstruction> DispatchBody(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = instructions.ToList();
            if (session?.Dispatcher(__originalMethod) is not { } binding) return code;
            binding.BodyBound = false;
            if (binding.WorldCalls == null)
            {
                var invoke = Exact(typeof(MethodBase), nameof(MethodBase.Invoke), typeof(object), typeof(object[]));
                if (invoke == null || binding.ReplayCallback == null) return code;
                int site = code.FindIndex(i => i.Calls(invoke));
                if (site < 0 || code.FindLastIndex(i => i.Calls(invoke)) != site || code[site].blocks.Count != 0
                    || (site > 0 && code[site - 1].opcode.OpCodeType == OpCodeType.Prefix)) return code;

                var index = new CodeInstruction(OpCodes.Ldc_I4, binding.Index);
                index.labels.AddRange(code[site].labels);
                code[site] = new CodeInstruction(OpCodes.Call, ProbeMethod(nameof(InvokeReplay)));
                code.Insert(site, index);
            }
            else
            {
                if (code.Any(i => i.blocks.Count != 0 || i.opcode.OpCodeType == OpCodeType.Prefix)) return code;
                int site = code.FindIndex(i => CallsWorld(i, binding.WorldCalls));
                if (site < 0 || code.FindLastIndex(i => CallsWorld(i, binding.WorldCalls)) != site) return code;
                var call = code[site];
                var wrapper = ScopedWorldCall(call, binding.Index);
                if (wrapper == null) return code;
                call.opcode = OpCodes.Call;
                call.operand = wrapper;
            }
            binding.BodyBound = true;
            return code;
        }

        private static DynamicMethod ScopedWorldCall(CodeInstruction call, int index)
        {
            var target = (MethodInfo)call.operand;
            var parameters = target.GetParameters();
            Type argument = target.IsStatic
                ? parameters.Length == 1 ? parameters[0].ParameterType : null
                : parameters.Length == 0 ? target.DeclaringType : null;
            if (target.ReturnType != typeof(void) || argument?.IsClass != true) return null;

            // Keep the original stack signature and call opcode, including virtual dispatch.
            var wrapper = new DynamicMethod("LivingWorldScopedWorldCall", typeof(void), new[] { argument },
                typeof(RuntimeCompatProbe), skipVisibility: true);
            ILGenerator il = wrapper.GetILGenerator();
            var previous = il.DeclareLocal(typeof(DispatchBinding));
            il.Emit(OpCodes.Ldc_I4, index);
            il.Emit(OpCodes.Call, ProbeMethod(nameof(EnterDispatch)));
            il.Emit(OpCodes.Stloc, previous);
            il.BeginExceptionBlock();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(call.opcode, target);
            il.BeginFinallyBlock();
            il.Emit(OpCodes.Ldloc, previous);
            il.Emit(OpCodes.Call, ProbeMethod(nameof(RestoreDispatch)));
            il.EndExceptionBlock();
            il.Emit(OpCodes.Ret);
            return wrapper;
        }

        private static object InvokeReplay(MethodBase callback, object instance, object[] arguments, int index)
        {
            var binding = session?.Dispatcher(index);
            if (binding?.ReplayCallback?.Equals(callback) != true) return callback.Invoke(instance, arguments);

            var previous = localDispatcher;
            localDispatcher = binding;
            try { return callback.Invoke(instance, arguments); }
            finally { RestoreDispatch(previous); }
        }

        private static DispatchBinding EnterDispatch(int index)
        {
            var previous = localDispatcher;
            localDispatcher = session?.Dispatcher(index);
            return previous;
        }

        private static void RestoreDispatch(DispatchBinding previous) => localDispatcher = previous;

        private static string DispatcherName(Session current) => localDispatcher?.Owner == current ? localDispatcher.Name : UnknownDispatcher;

        private sealed partial class Session
        {
            private readonly ConcurrentDictionary<MethodBase, DispatchBinding> dispatchers = new();
            private readonly DispatchBinding[] dispatchSlots = new DispatchBinding[DispatcherBindingLimit + 1];

            internal DispatchBinding Dispatcher(MethodBase method) => dispatchers.TryGetValue(method, out var binding) ? binding : null;
            internal DispatchBinding Dispatcher(int index) => Volatile.Read(ref dispatchSlots[index]);

            internal void BindDispatcher(MethodInfo target, MethodInfo[] worldCalls)
            {
                var binding = new DispatchBinding(this, dispatchers.Count, target, worldCalls, worldCalls == null ? perfPostfix : null);
                if (!dispatchers.TryAdd(target, binding)) return;
                bool bound = Install(target, transpiler: nameof(DispatchBody)) && binding.BodyBound;
                if (bound) Volatile.Write(ref dispatchSlots[binding.Index], binding);
                Binding("dispatcher", binding.Name, bound);
            }
        }
    }
}
