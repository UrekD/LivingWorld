using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// The runtime can recompile a patched method without its hook (seen 2026-12-24: one plain method, for good, with no error). For four
    /// hooks that does lasting damage: figures discarded by the world pawn clean-up, figures reused as strangers, groups never settled, survivors
    /// written off. Each is re-applied only on a sign that it stayed silent: the first is asked before and at the start of every clean-up pass, the second
    /// every few minutes of game time, the third is judged by the hourly sweep, the fourth by a second witness (<see cref="Bridge.SeeExit"/>).
    /// The Reeve's two (<see cref="StorytellerSave"/>, <see cref="StorytellerValue"/>) are judged by the component in the same save: either of them alone keeps that file right.
    /// The two that keep a town from ruin while the colony helps it (<see cref="HelpCheck"/>, <see cref="HelpVerdict"/>) are asked when that map opens and every few minutes.
    /// Those of <see cref="Past"/> do no damage, but a seed would give another history: they are asked before every person history makes.
    /// </summary>
    internal static class HookGuard
    {
        internal sealed class Hook
        {
            private readonly Type type, patch;
            private readonly string method;
            private readonly bool prefix;
            internal int repairs;
            /// <summary>Questions in a row that ended in an error before our turn; an answer sets it back to 0.</summary>
            internal int failures;
            /// <summary>The error the last question ended in (tests).</summary>
            internal Exception lastError;

            internal Hook(Type type, string method, Type patch, bool prefix = false, bool finalizer = false)
            {
                this.type = type;
                this.method = method;
                this.patch = patch;
                this.prefix = prefix;
                if (finalizer) Finalizer = AccessTools.DeclaredMethod(patch, "Finalizer") ?? throw new MissingMethodException(patch.Name, "Finalizer");
            }

            internal string Name => type.Name + "." + method;
            internal bool Is(Type candidate) => patch == candidate;
            internal MethodInfo Target => AccessTools.DeclaredMethod(type, method);
            internal MethodInfo Ours => AccessTools.DeclaredMethod(patch, prefix ? "Prefix" : "Postfix");

            internal readonly MethodInfo Finalizer;
            internal bool HasFinalizer => Harmony.GetPatchInfo(Target)?.Finalizers.Any(p => p.PatchMethod == Finalizer) == true;

            internal void TakeOff(Harmony harmony)
            {
                harmony.Unpatch(Target, Ours);
                if (Finalizer != null) harmony.Unpatch(Target, Finalizer);
            }

            internal void PutOn(Harmony harmony)
            {
                var ours = new HarmonyMethod(Ours);
                harmony.Patch(Target, prefix: prefix ? ours : null, postfix: prefix ? null : ours, finalizer: Finalizer == null ? null : new HarmonyMethod(Finalizer));
            }
        }

        // A clean-up pass falls due at every multiple of this; the world pawns tick before the world components.
        private const int CleanupInterval = 15000;
        private const int RedressInterval = 250; // a pawn can be picked for reuse at any time, not only around a pass
        private const int MaxRepairs = 3; // per hook and process: a repair that does not hold must not be repeated for ever
        private const int MaxFailures = 3; // in a row, each with another pawn: one broken pawn must not end the watch

        internal static readonly Hook Keep = new Hook(typeof(WorldPawnGC), "GetCriticalPawnReason", typeof(Patch_WorldPawnGC_GetCriticalPawnReason));
        internal static readonly Hook Redress = new Hook(typeof(PawnGenerator), "IsValidCandidateToRedress", typeof(Patch_PawnGenerator_IsValidCandidateToRedress_Figures));
        internal static readonly Hook LordGone = new Hook(typeof(LordManager), nameof(LordManager.RemoveLord), typeof(Patch_LordManager_RemoveLord));
        internal static readonly Hook PawnLost = new Hook(typeof(Lord), nameof(Lord.Notify_PawnLost), typeof(Patch_Lord_Notify_PawnLost), prefix: true);
        internal static readonly Hook RaidLord = new Hook(typeof(LordMaker), nameof(LordMaker.MakeNewLord), typeof(Patch_LordMaker_MakeNewLord));

        /// <summary>Without it the game's dice can make a captive one of the captors before the day the player was told.</summary>
        internal static readonly Hook CaptiveRoll = new Hook(typeof(KidnappedPawnsTracker), nameof(KidnappedPawnsTracker.KidnappedPawnsTrackerTick), typeof(Patch_KidnappedPawnsTracker_KidnappedPawnsTrackerTick_Taken), prefix: true, finalizer: true);

        /// <summary>Without it the game takes an explored ruin off the world for good when its map closes.</summary>
        internal static readonly Hook RuinStays = new Hook(typeof(DestroyedSettlement), nameof(DestroyedSettlement.ShouldRemoveMapNow), typeof(RuinMapRetentionPatch));

        /// <summary>Without both of these the game makes a ruin of the town the colony is helping (<see cref="HelpMaps.Protects(Settlement)"/>); each alone prevents it.</summary>
        internal static readonly Hook HelpCheck = new Hook(typeof(SettlementDefeatUtility), nameof(SettlementDefeatUtility.CheckDefeated), typeof(Patch_SettlementDefeatUtility_CheckDefeated), prefix: true);
        internal static readonly Hook HelpVerdict = new Hook(typeof(SettlementDefeatUtility), nameof(SettlementDefeatUtility.IsDefeated), typeof(Patch_SettlementDefeatUtility_IsDefeated), prefix: true);

        /// <summary>Without these two a save under The Reeve names a storyteller that a game without the mod does not have.</summary>
        internal static readonly Hook StorytellerSave = new Hook(typeof(Storyteller), nameof(Storyteller.ExposeData), typeof(Patch_Storyteller_ExposeData_Reeve), prefix: true, finalizer: true);
        internal static readonly Hook StorytellerValue = new Hook(typeof(ScribeSaver), nameof(ScribeSaver.WriteElement), typeof(Patch_ScribeSaver_WriteElement_Reeve), prefix: true, finalizer: true);

        /// <summary>What the people of history are made by (<see cref="HistoryPeople"/>), with arguments for the question; the prefixes keep the game's method from running then.</summary>
        internal static readonly (Hook hook, Func<Pawn, object[]> args)[] Past =
        {
            (new Hook(typeof(PawnsFinder), "get_" + nameof(PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead), typeof(Patch_PawnsFinder_HistoryPeople)), _ => Array.Empty<object>()),
            (new Hook(typeof(PawnBioAndNameGenerator), nameof(PawnBioAndNameGenerator.TryGetRandomUnusedSolidName), typeof(Patch_PawnBioAndNameGenerator_HistoryPeople), prefix: true), _ => new object[] { Gender.Male, null, false }),
            (new Hook(typeof(PawnApparelGenerator), "ApparelWarmthNeededNow", typeof(Patch_PawnApparelGenerator_HistoryPeople), prefix: true),
                p => p == null ? null : new object[] { p, new PawnGenerationRequest(p.kindDef, p.Faction, allowDowned: true), 0f }),
            (new Hook(typeof(JobDriver_Scarify), nameof(JobDriver_Scarify.AvailableOnNow), typeof(Patch_JobDriver_Scarify_HistoryPeople), prefix: true),
                p => p == null ? null : new object[] { p, null }),
        };

        /// <summary>Every hook the guard watches (<see cref="ReportFile"/>).</summary>
        internal static IEnumerable<Hook> All => new[] { Keep, Redress, LordGone, PawnLost, RaidLord, CaptiveRoll, RuinStays, HelpCheck, HelpVerdict, StorytellerSave, StorytellerValue }.Concat(Past.Select(p => p.hook));

        /// <summary>Asks the hooks of <see cref="Past"/> and puts a silent one on again.</summary>
        internal static void AskPast()
        {
            try
            {
                // Earlier prefixes can read the pawn before we answer. Skip pawn questions until a leader is available.
                Pawn subject = null;
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                    if (f?.leader is { kindDef: not null, def: not null, health: not null, Discarded: false, Dead: false } leader && leader.RaceProps?.Humanlike == true)
                    {
                        subject = leader;
                        break;
                    }
                foreach (var (hook, args) in Past)
                    if (args(subject) is object[] question) Check(hook, null, question);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("hook guard: " + e, 0x4c570d03);
            }
        }

        /// <summary>Another game: its pawns get their own questions. The repairs stay counted for the process.</summary>
        internal static void NewGame()
        {
            Keep.failures = Redress.failures = 0;
            LordMadeHeard = false;
            foreach (var (hook, _) in Past) hook.failures = 0;
        }

        /// <summary>Hooks re-applied this session; a run in which none went silent keeps it at 0 (the test contract).</summary>
        internal static int Repairs;

        // Per thread: a question on the main thread must not switch the hook off for a pawn generated on another one.
        [ThreadStatic] private static Hook asking;
        [ThreadStatic] private static bool answered, finalized;

        internal static void RollFinished()
        {
            if (asking == CaptiveRoll) finalized = true;
        }

        /// <summary>First line of the hooks that can be asked: true when only the guard asks, and then the hook has nothing else to do.</summary>
        internal static bool Asked(Type patch)
        {
            if (asking == null || !asking.Is(patch)) return false; // the game's method asked about may pass another hook on its way
            answered = true;
            return true;
        }

        private static AccessTools.FieldRef<WorldPawnGC, IEnumerator> activePass;
        private static bool passUnreadable;
        private static IEnumerator passSeen;

        internal static void Tick(LivingWorldComponent comp, int ticks)
        {
            if (exitsUnheard > 0) ExitsUnheard();
            if (PassStarted(Find.WorldPawns.gc) || ticks % CleanupInterval == CleanupInterval - 1) AskKeep(comp);
            if (ticks % RedressInterval == RedressInterval - 1)
            {
                AskRedress(comp);
                RuinExpeditions.AskHook(comp);
                if (comp.lw_taken != null) AskCaptiveRoll();
                if (comp.lw_helpMaps != null && !AskHelpMap())
                    LWLog.ErrorOnce("hook guard: neither of the two hooks that keep a helped town from ruin runs any more; nobody else goes in", 0x4c570d07);
            }
        }

        /// <summary>
        /// The game has begun a clean-up pass since the last call. Every pawn that comes to or leaves the world cancels a running pass, and the next
        /// one asks for all pawns again, so a hook that was fine before the first start can be gone at the last. Discards come only at a pass's end.
        /// </summary>
        private static bool PassStarted(WorldPawnGC gc)
        {
            if (passUnreadable) return false;
            IEnumerator pass;
            try
            {
                activePass ??= AccessTools.FieldRefAccess<WorldPawnGC, IEnumerator>("activeGCProcess");
                pass = activePass(gc);
            }
            catch (Exception e)
            {
                passUnreadable = true;
                LWLog.Warning($"hook guard: the running world pawn clean-up cannot be seen; the keep hook is asked only before a pass falls due: {e.Message}");
                return false;
            }
            if (pass == passSeen) return false;
            passSeen = pass;
            return pass != null;
        }

        /// <summary>Asks both figure hooks about a world pawn and re-applies a silent one; false when there is no pawn to ask about.</summary>
        internal static bool CheckFigureHooks(LivingWorldComponent comp) => AskKeep(comp) & AskRedress(comp);

        private static bool AskKeep(LivingWorldComponent comp)
        {
            try
            {
                Pawn pawn = Subject(comp, Keep.failures);
                if (pawn == null) return false;
                WorldPawnGC gc = Find.WorldPawns.gc;
                // A pass that began without the hook has the figures on its discard list already: it starts over.
                if (Check(Keep, gc, pawn)) gc.CancelGCPass();
                return true;
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("hook guard: " + e, 0x4c570d01);
                return false;
            }
        }

        private static bool AskRedress(LivingWorldComponent comp)
        {
            try
            {
                Pawn pawn = Subject(comp, Redress.failures);
                if (pawn == null) return false;
                // Another race than the pawn's: the game's method says no at its first line.
                PawnKindDef other = pawn.def == PawnKindDefOf.Muffalo.race ? PawnKindDefOf.Colonist : PawnKindDefOf.Muffalo;
                Check(Redress, null, pawn, new PawnGenerationRequest(other));
                return true;
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("hook guard: " + e, 0x4c570d02);
                return false;
            }
        }

        /// <summary>Asks whether an open ruin's map may close: a plain question of the game, it changes nothing.</summary>
        internal static void AskRuin(DestroyedSettlement ruin)
        {
            if (ruin is not { HasMap: true }) return;
            try
            {
                Check(RuinStays, ruin, new object[] { false });
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("hook guard: " + e, 0x4c570d04);
            }
        }

        /// <summary>Asks with a list of nobody's captives, on which a roll does nothing.</summary>
        internal static void AskCaptiveRoll()
        {
            try
            {
                Check(CaptiveRoll, new KidnappedPawnsTracker(null));
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("hook guard: " + e, 0x4c570d05);
            }
        }

        /// <summary>
        /// Asks both hooks that keep a helped town from ruin, and says whether one of them runs, which is enough. Never about the helped town itself: with both silent the question would be
        /// its end. The verdict is asked about the colony, where the game only counts, and the check about a town without a map, where the game has nothing to do.
        /// </summary>
        internal static bool AskHelpMap()
        {
            bool runs = false;
            try
            {
                if ((Find.CurrentMap ?? Find.Maps.FirstOrDefault()) is { } map) runs = Answers(HelpVerdict, null, map, Faction.OfPlayer);
                if (Find.WorldObjects.Settlements.FirstOrDefault(s => !s.HasMap) is { } town) runs |= Answers(HelpCheck, null, town);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("hook guard: " + e, 0x4c570d06);
            }
            return runs;
        }

        /// <summary>The hook runs now, if need be after a repair.</summary>
        private static bool Answers(Hook hook, object instance, params object[] args)
        {
            Check(hook, instance, args);
            return Runs(hook, instance, args) == true;
        }

        /// <summary>A figure among the world pawns, or any world pawn: the hooks answer for each. Passes over the first <paramref name="skip"/>, with which the question failed.</summary>
        private static Pawn Subject(LivingWorldComponent comp, int skip)
        {
            Pawn first = null;
            foreach (Figure f in comp.figures)
            {
                if (f.pawn == null || f.pawn.Discarded || !Find.WorldPawns.Contains(f.pawn)) continue;
                if (skip-- <= 0) return f.pawn;
                first ??= f.pawn;
            }
            foreach (Pawn p in Find.WorldPawns.AllPawnsAlive)
            {
                if (p.Discarded) continue;
                if (skip-- <= 0) return p;
                first ??= p;
            }
            return first;
        }

        /// <summary>True when the hook was silent and a repair was tried.</summary>
        private static bool Check(Hook hook, object instance, params object[] args)
        {
            if (hook.repairs >= MaxRepairs || hook.failures >= MaxFailures || Runs(hook, instance, args) != false) return false;
            string outcome = Reapply(hook) ?? Runs(hook, instance, args) switch
            {
                true => "re-applied, it runs again",
                false => "re-applied, but it is still silent",
                null => "re-applied, but it could not be asked again",
            };
            LWLog.Warning($"SILENT HOOK {hook.Name}: our hook did not run when asked; {outcome}");
            return true;
        }

        /// <summary>Calls the game's method and sees whether our postfix ran. An error from the game or another mod before our turn proves nothing (null); after several in a row the hook is left alone.</summary>
        private static bool? Runs(Hook hook, object instance, object[] args)
        {
            answered = finalized = false;
            asking = hook;
            try
            {
                hook.Target.Invoke(instance, args);
            }
            catch (Exception e)
            {
                hook.lastError = e.InnerException ?? e;
                if (!answered)
                {
                    if (++hook.failures == MaxFailures)
                        LWLog.Warning($"hook guard: {hook.Name} could not be asked {MaxFailures} times in a row and is no longer watched: {e.InnerException ?? e}");
                    return null;
                }
            }
            finally
            {
                asking = null;
            }
            hook.failures = 0;
            return answered && (hook.Finalizer == null || finalized && hook.HasFinalizer);
        }

        /// <summary>Takes only this hook off and puts it on again; null when that went through.</summary>
        private static string Reapply(Hook hook)
        {
            hook.repairs++;
            Repairs++;
            try
            {
                var harmony = new Harmony(LivingWorldStartup.HarmonyId);
                hook.TakeOff(harmony);
                hook.PutOn(harmony);
                return null;
            }
            catch (Exception e)
            {
                return "it could not be re-applied: " + e;
            }
        }

        /// <summary>The storyteller was saved under The Reeve, and one of the two hooks (or a part of it) never ran.</summary>
        internal static void StorytellerSaved(Hook hook, string what)
        {
            if (hook.repairs >= MaxRepairs) return;
            LWLog.Warning($"SILENT HOOK {hook.Name}: {what}; {Reapply(hook) ?? "re-applied"}");
        }

        private static int exitsUnheard;

        /// <summary>A pawn left its group through Pawn.ExitMap and Notify_PawnLost's prefix never ran. The repair waits for the next tick: that method can still be on the stack.</summary>
        internal static void ExitUnheard() => exitsUnheard++;

        private static void ExitsUnheard()
        {
            int exits = exitsUnheard;
            exitsUnheard = 0;
            if (PawnLost.repairs >= MaxRepairs) return;
            LWLog.Warning($"SILENT HOOK {PawnLost.Name}: {exits} pawn(s) left the map without our prefix and were counted by the second witness; {Reapply(PawnLost) ?? "re-applied"}");
        }

        /// <summary>The RemoveLord postfix ran since the last sweep.</summary>
        internal static bool LordHeard { get; private set; }

        internal static void LordRemoved() => LordHeard = true;

        /// <summary>The MakeNewLord postfix ran since the last raid began: for any lord, also of a people we don't simulate (mechanoids).</summary>
        internal static bool LordMadeHeard { get; private set; }

        internal static void LordMade() => LordMadeHeard = true;

        /// <summary>Before a raid's own worker: forgets the lords made earlier. Returns the lords on the map, for <see cref="AfterRaid"/>.</summary>
        internal static int BeforeRaid(Map map)
        {
            LordMadeHeard = false;
            return map?.lordManager.lords.Count ?? 0;
        }

        /// <summary>After a raid's own worker: the map has a lord more, but the postfix stayed silent. A raid that made no lord proves nothing.</summary>
        internal static void AfterRaid(Map map, int lordsBefore)
        {
            if (LordMadeHeard || map == null || map.lordManager.lords.Count <= lordsBefore || RaidLord.repairs >= MaxRepairs) return;
            LWLog.Warning($"SILENT HOOK {RaidLord.Name}: a raid arrived without our postfix (hook silent, or an error during MakeNewLord); {Reapply(RaidLord) ?? "re-applied"}");
        }

        /// <summary>After every orphan sweep: groups we saw on a map this session left (<paramref name="unheard"/>) and RemoveLord's postfix never ran in that time.</summary>
        internal static void AfterSweep(int unheard)
        {
            bool heard = LordHeard;
            LordHeard = false;
            if (unheard == 0 || heard || LordGone.repairs >= MaxRepairs) return;
            LWLog.Warning($"SILENT HOOK {LordGone.Name}: {unheard} group(s) left without our postfix (hook silent, or an error during RemoveLord); {Reapply(LordGone) ?? "re-applied"}");
        }
    }
}
