using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace LivingWorld
{
    public static partial class HospitalityCompat
    {
        private sealed class GuestRewrite
        {
            internal readonly List<(MethodInfo original, MethodInfo replacement, bool required)> sites = new();
            internal bool required;
            internal volatile bool written, dirty;

            internal void Begin()
            {
                written = false;
                dirty = true;
            }
        }

        private static readonly Dictionary<MethodBase, GuestRewrite> guestCallSites = new();
        private static readonly List<(MethodBase method, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer)> requiredHooks = new();
        private static bool installed, verifying;
        private static MethodInfo guestInitializer;
        private static readonly HashSet<MethodInfo> verifiedDelegations = new();
        private static MethodInfo CreationBody => nativeCreateCore ?? nativeCreateLord;

        private static void Site(MethodBase method, MethodInfo called, string replacement, bool required = true)
        {
            if (!guestCallSites.TryGetValue(method, out var rewrite)) guestCallSites.Add(method, rewrite = new GuestRewrite());
            rewrite.sites.Add((called, Adapter(replacement), required));
            rewrite.required |= required;
        }

        private static void Hook(Harmony harmony, MethodBase method, HarmonyMethod prefix = null, HarmonyMethod postfix = null,
            HarmonyMethod transpiler = null, HarmonyMethod finalizer = null, bool required = true)
        {
            try { harmony.Patch(method, prefix, postfix, transpiler, finalizer); }
            catch (Exception e) when (!required)
            {
                LWLog.Warning($"Optional Hospitality hook on {method.Name} unavailable: {e.Message}");
                return;
            }
            if (required) requiredHooks.Add((method, prefix?.method, postfix?.method, transpiler?.method, finalizer?.method));
        }

        // Harmony publishes the new method AFTER the transpilers return. Never unpatch from inside
        // a transpiler (the outer rebuild would put the hooks back). Check the completed chain at
        // installation and before use, including rewrites ordered after ours and removed hooks.
        internal static bool InvitationAdapterReady
        {
            get
            {
                if (!installed || verifying) return false;
                try
                {
                    VerifyInvitations();
                    return true;
                }
                catch (Exception error)
                {
                    DisableInvitations(error);
                    return false;
                }
            }
        }

        private static void DisableInvitations(Exception error)
        {
            installed = false;
            try { new Harmony(InvitationHarmonyId).UnpatchAll(InvitationHarmonyId); }
            catch (Exception cleanup) { LWLog.Warning("Hospitality invitation hook cleanup: " + cleanup.Message); }
            LWLog.Warning("Hospitality invitation adapter unavailable: " + error.Message);
        }

        private static void VerifyInvitations()
        {
            verifying = true;
            try
            {
                foreach (var (method, prefix, postfix, transpiler, finalizer) in requiredHooks)
                {
                    Patches info = Harmony.GetPatchInfo(method);
                    if (info == null || !Present(info.Prefixes, prefix) || !Present(info.Postfixes, postfix)
                        || !Present(info.Transpilers, transpiler) || !Present(info.Finalizers, finalizer))
                        throw new InvalidOperationException("missing Hospitality hook on " + method.Name);
                    if (transpiler == null) continue;
                    GuestRewrite rewrite = guestCallSites[method];
                    if (!rewrite.written) throw new InvalidOperationException("incomplete Hospitality rewrite of " + method.Name);
                    if (!rewrite.dirty) continue;
                    if (info.Transpilers.Count > 1)
                    {
                        var body = PatchProcessor.GetCurrentInstructions(method);
                        if (!rewrite.written || (method == CreationBody ? !TakeoverPresent(body)
                            : rewrite.sites.Any(s => s.required && (body.Count(i => i.Calls(s.replacement)) != 1 || body.Any(i => i.Calls(s.original))))))
                            throw new InvalidOperationException("lost Hospitality interception in " + method.Name);
                    }
                    rewrite.dirty = false;
                }
                // Neither the forwarding wrapper nor the initializer needs a transpiler of our own.
                if (nativeCreateCore != null) VerifyDelegation(nativeCreateLord, nativeCreateCore);
                VerifyDelegation(guestInitializer, nativeInitialize);
            }
            finally { verifying = false; }

            static bool Present(IEnumerable<Patch> patches, MethodInfo expected) =>
                expected == null || patches.Count(p => p.owner == InvitationHarmonyId && p.PatchMethod == expected) == 1;
        }

        private static void VerifyDelegation(MethodInfo from, MethodInfo to)
        {
            // Only cache an unmodified method. A foreign transpiler can change its output on any rebuild.
            bool native = from != null && !(Harmony.GetPatchInfo(from)?.Transpilers.Count > 0);
            if (native && verifiedDelegations.Contains(from)) return;
            if (from == null || PatchProcessor.GetCurrentInstructions(from).Count(i => i.Calls(to)) != 1)
                throw new InvalidOperationException($"unrecognized Hospitality delegation {from?.Name} to {to.Name}");
            if (native) verifiedDelegations.Add(from);
        }

        private static bool TakeoverPresent(List<CodeInstruction> body)
        {
            MethodInfo replay = Adapter(nameof(IsPresentationReplay)), defer = Adapter(nameof(DeferPresentationFor));
            MethodInfo maker = Adapter(nameof(MakeGuestLordAtNativeSite)), initialize = Adapter(nameof(InitializeInviteRoster));
            int make = body.FindIndex(i => i.Calls(maker)), init = body.FindIndex(i => i.Calls(initialize));
            int register = body.FindIndex(i => i.Calls(nativeGuestRegistered)) - 2;
            return make > 7 && init > make && register > init + 6 && register + 3 == body.Count - 1
                && body[init - 2].opcode == OpCodes.Ldftn && Equals(body[init - 2].operand, guestInitializer)
                && body.Count(i => i.Calls(maker)) == 1 && body.Count(i => i.Calls(initialize)) == 1
                && body.Count(i => i.Calls(replay)) == 2 && body.Count(i => i.Calls(defer)) == 1
                && Guard(5, replay, init + 4) && Guard(init + 1, defer, register) && Guard(register - 3, replay, body.Count - 1);

            bool Guard(int index, MethodInfo condition, int target) =>
                body[index].opcode == OpCodes.Ldarg_2 && body[index + 1].Calls(condition)
                && body[index + 2].opcode == OpCodes.Brtrue && body[index + 2].operand is Label label
                && body[target].labels.Contains(label);
        }
    }
}
