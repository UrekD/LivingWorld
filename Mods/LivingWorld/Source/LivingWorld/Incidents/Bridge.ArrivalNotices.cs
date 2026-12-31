using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public static partial class Bridge
    {
        [ThreadStatic] private static ArrivalNotice arrivalNotice;

        private sealed class ArrivalNotice(IncidentWorker worker, IncidentParms parms)
        {
            internal readonly IncidentWorker Worker = worker;
            internal readonly IncidentParms Parms = parms;
            internal readonly Game Game = Current.Game;
            internal readonly int RemovalRevision = LivingWorldMod.RemovalRevision;
            internal TraderKindDef Kind;
            internal bool Armed, Entered, Received;
            internal StandardLetter Receipt;
            internal string Text;
            internal LookTargets Targets;
        }

        private static ArrivalNotice TrackArrival(WorldParty party, ContextKind kind, IncidentWorker worker, IncidentParms parms, Map map)
        {
            if (kind != ContextKind.Trade || worker.GetType() != typeof(IncidentWorker_TraderCaravanArrival_LW)
                || party.kind != LWPartyDefOf.LW_Merchants || worker.def != IncidentDefOf.TraderCaravanArrival
                || !UnityData.IsInMainThread || Current.Game == null || SimClock.InHistory || !ArrivalWorldLive()
                || !party.Spawned || party.originId < 0 || party.Destination != map.Parent || party.Faction == null || party.Faction != parms.faction
                || parms.silent || !parms.sendLetter || parms.quest != null || !parms.questTag.NullOrEmpty()
                || parms.customLetterDef != null || !parms.customLetterLabel.NullOrEmpty() || !parms.customLetterText.NullOrEmpty()) return null;
            try { return ArrivalProducer.Verified() ? new ArrivalNotice(worker, parms) : null; }
            catch (Exception e) { LWLog.Warning("arrival letter retained: " + e.Message); return null; }
        }

        private static void NameArrival(ArrivalNotice notice, WorldParty party, IncidentContext origin)
        {
            if (notice is not { Received: true } || notice.Game != Current.Game || !ArrivalWorldLive()
                || notice.RemovalRevision != LivingWorldMod.RemovalRevision || !party.Spawned || party.ID != origin.partyId
                || party.Faction is not { } faction || faction.loadID != origin.factionId || faction != notice.Parms.faction) return;
            try
            {
                var letter = notice.Receipt;
                if (letter.GetType() != typeof(StandardLetter) || letter.Text.RawText != notice.Text
                    || letter.lookTargets != notice.Targets || letter.relatedFaction != faction
                    || letter.def != LetterDefOf.PositiveEvent || letter.quest != null || !Find.LetterStack.LettersListForReading.Contains(letter)
                    || !Find.Archive.Contains(letter)) return;
                string town = LivingWorldComponent.WorldObjectById(origin.originId) is Settlement home && home.Faction == faction
                    ? home.Label : origin.originName;
                if (town.NullOrEmpty()) return;
                string lead = "LetterTraderCaravanArrival".Translate(faction.NameColored, notice.Kind.label).CapitalizeFirst().RawText;
                if (lead.NullOrEmpty() || !notice.Text.StartsWith(lead + "\n\n", StringComparison.Ordinal)) return;
                letter.Text = "LW_ArrivalCaravanTown".Translate(town.Named("TOWN"), faction.NameColored.Named("FACTION"),
                    notice.Kind.label.Named("KIND")).RawText + notice.Text[lead.Length..]
                    + (Reeve.SentBecause(notice.Parms, origin.originId, town) is { } why ? "\n\n" + why : "");
            }
            catch (Exception e) { LWLog.Warning("arrival letter retained: " + e.Message); }
        }

        private static bool ArrivalWorldLive() => LivingWorldComponent.Instance is { CanAllocate: true, preparedForRemoval: false } comp
            && comp.world == Find.World;

        private static void ArmArrival(IncidentWorker worker, IncidentParms parms, TraderKindDef kind)
        {
            if (arrivalNotice is { Kind: null } notice && notice.Worker == worker && notice.Parms == parms && kind != null)
                (notice.Kind, notice.Armed) = (kind, true);
        }

        private static ArrivalNotice TakeArrival(IncidentParms parms, IncidentDef def)
        {
            if (arrivalNotice is not { Armed: true } notice) return null;
            notice.Armed = false;
            return notice.Parms == parms && notice.Worker.def == def ? notice : null;
        }

        private static void ObserveArrival(Letter letter, ArrivalNotice notice)
        {
            if (notice != null && letter is StandardLetter standard)
                (notice.Receipt, notice.Text, notice.Targets) = (standard, standard.Text.RawText, standard.lookTargets);
        }

        [HarmonyPatch]
        private static class ArrivalProducer
        {
            private static readonly Type Caravan = typeof(IncidentWorker_TraderCaravanArrival);
            private static readonly MethodInfo Worker = AccessTools.DeclaredMethod(Caravan, "TryExecuteWorker");
            private static readonly MethodInfo Send = AccessTools.DeclaredMethod(Caravan, "SendLetter");
            private static readonly MethodInfo Standard = AccessTools.DeclaredMethod(typeof(IncidentWorker), "SendStandardLetter",
                new[] { typeof(TaggedString), typeof(TaggedString), typeof(LetterDef), typeof(IncidentParms), typeof(LookTargets), typeof(NamedArgument[]) });
            private static readonly MethodInfo Incident = AccessTools.DeclaredMethod(typeof(IncidentWorker), nameof(IncidentWorker.SendIncidentLetter));
            internal static readonly MethodInfo Receive = AccessTools.DeclaredMethod(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
                new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) });
            private static readonly HashSet<MethodBase> Seen = new();

            internal static bool Verified() => Seen.Count == 3 && Unpatched(Worker) && Unpatched(Send) && Unpatched(Standard) && Uncut(Incident)
                && Unpatched(AccessTools.PropertyGetter(typeof(ChoiceLetter), nameof(ChoiceLetter.Text)))
                && Unpatched(AccessTools.PropertySetter(typeof(ChoiceLetter), nameof(ChoiceLetter.Text)))
                && AccessTools.GetDeclaredMethods(typeof(LetterMaker)).Where(m => m.Name == nameof(LetterMaker.MakeLetter)).All(Unpatched);
            private static bool Unpatched(MethodBase method) => method != null
                && (Harmony.GetPatchInfo(method)?.Owners.All(id => id == LivingWorldStartup.HarmonyId) ?? true);
            /// <summary>Another mod may write into this letter before or after it (They Remember adds a line): NameArrival leaves every letter alone
            /// that no longer begins with the game's own sentence. Only the way through the method must be the one we know.</summary>
            private static bool Uncut(MethodBase method) => method != null && (Harmony.GetPatchInfo(method) is not { } patches
                || new[] { patches.Transpilers, patches.Finalizers, patches.InnerPrefixes, patches.InnerPostfixes, patches.InnerFinalizers }
                    .All(kind => kind.All(p => p.owner == LivingWorldStartup.HarmonyId)));
            private static IEnumerable<MethodBase> TargetMethods() => new[] { Send, Standard, Incident }.Where(m => m != null);

            [HarmonyPriority(Priority.Last)]
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod, ILGenerator generator)
            {
                var body = instructions.ToList();
                Seen.Remove(__originalMethod);
                MethodInfo callee = __originalMethod == Send ? Standard : __originalMethod == Standard ? Incident : Receive;
                int call = body.FindIndex(i => i.Calls(callee));
                if (call < 0 || body.FindLastIndex(i => i.Calls(callee)) != call || body[call].labels.Count != 0 || body[call].blocks.Count != 0) return body;
                if (__originalMethod == Send)
                    body.InsertRange(call, new[] { CodeInstruction.LoadArgument(0), CodeInstruction.LoadArgument(1),
                        CodeInstruction.LoadArgument(3), CodeInstruction.Call(typeof(Bridge), nameof(ArmArrival)) });
                else if (__originalMethod == Standard)
                {
                    // The arm can cross only the native forwarding method, which has no other calls or branches.
                    if (body.Take(call).Any(i => !i.IsLdarg() && i.opcode != OpCodes.Ldfld) || call != body.Count - 2
                        || body[^1].opcode != OpCodes.Ret) return body;
                }
                else
                {
                    int load = call - 4;
                    if (load < 0 || !body[load].IsLdloc()
                        || body[load + 1].opcode != OpCodes.Ldnull || body[load + 2].opcode != OpCodes.Ldc_I4_0
                        || body[load + 3].opcode != OpCodes.Ldc_I4_1 || body[load + 1].labels.Count != 0 || body[load + 1].blocks.Count != 0) return body;
                    // Own the producer invocation in an IL local so nested incident letters cannot take its receipt.
                    var owner = generator.DeclareLocal(typeof(ArrivalNotice));
                    body.InsertRange(load + 1, new[] { new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Ldloc, owner),
                        CodeInstruction.Call(typeof(Bridge), nameof(ObserveArrival)) });
                    body.InsertRange(0, new[] { CodeInstruction.LoadArgument(3), CodeInstruction.LoadArgument(5),
                        CodeInstruction.Call(typeof(Bridge), nameof(TakeArrival)), new CodeInstruction(OpCodes.Stloc, owner) });
                }
                Seen.Add(__originalMethod);
                return body;
            }
        }

        [HarmonyPatch]
        private static class ArrivalStack
        {
            private static bool Prepare() => ArrivalProducer.Receive != null;
            private static MethodBase TargetMethod() => ArrivalProducer.Receive;

            [HarmonyPriority(Priority.First)]
            private static void Prefix(Letter let, out ArrivalNotice __state)
            {
                __state = null;
                if (arrivalNotice is not { } notice || let == null || !ReferenceEquals(let, notice.Receipt)) return;
                if (!notice.Entered) __state = notice;
                notice.Entered = true;
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(Letter let, int delayTicks, bool __runOriginal, ArrivalNotice __state)
            {
                if (__state != null) __state.Received = __runOriginal && delayTicks == 0 && ReferenceEquals(let, __state.Receipt);
            }
        }
    }
}
