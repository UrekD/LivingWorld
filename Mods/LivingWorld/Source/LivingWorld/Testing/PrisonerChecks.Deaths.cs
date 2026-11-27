using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class PrisonerChecks
    {
        private static void DeathCase(DX x, string id, Action body)
        {
            deathCaseResults[id] = false;
            int renown = Careers.StatRenowned, avenged = Feuds.StatAvenged;
            try
            {
                deathCaseResults[id] = DCase(x, id, body);
            }
            finally
            {
                Careers.StatRenowned = renown;
                Feuds.StatAvenged = avenged;
                Log.Message($"{DT}{id} {(deathCaseResults[id] ? "passed" : "failed")}");
            }
        }

        private static Action beforeDeathBody;
        private static Pawn deathTestPawn;
        private static Action beforeDeathObserver;
        private static bool cancelDeath;
        private static Hediff replaceTerminalCulprit;
        private static Figure replaceObservedBody;
        private static Pawn laterSlayer;
        private static Corpse observedBody;

        private static MethodInfo KillTarget() =>
            AccessTools.DeclaredMethod(typeof(Pawn), nameof(Pawn.Kill), new[] { typeof(DamageInfo?), typeof(Hediff) });

        private static DamageInfo DeathBlow(Pawn killer) => new DamageInfo(DamageDefOf.Cut, 999f, instigator: killer);

        private static void ReplayDeath(Pawn victim) => Patch_Pawn_Kill_Figures.Postfix(victim, null, null, null);

        private static void InterceptDeath(Pawn victim, Action terminal, bool cancel, Action body, Action prefix = null, Hediff replaceCulprit = null)
        {
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".deathrig");
            MethodInfo target = KillTarget();
            deathTestPawn = victim;
            beforeDeathObserver = terminal;
            beforeDeathBody = prefix;
            cancelDeath = cancel;
            replaceTerminalCulprit = replaceCulprit;
            try
            {
                harmony.Patch(target,
                    prefix: new HarmonyMethod(typeof(PrisonerChecks), nameof(DeathTestPrefix)),
                    postfix: new HarmonyMethod(typeof(PrisonerChecks), nameof(DeathTestPostfix)) { priority = Priority.First });
                body();
            }
            finally
            {
                deathTestPawn = null;
                beforeDeathBody = null;
                beforeDeathObserver = null;
                cancelDeath = false;
                replaceTerminalCulprit = null;
                harmony.Unpatch(target, HarmonyPatchType.All, harmony.Id);
            }
        }

        private static bool DeathTestPrefix(Pawn __instance)
        {
            if (__instance != deathTestPawn) return true;
            Action run = beforeDeathBody;
            beforeDeathBody = null;
            run?.Invoke();
            return !cancelDeath;
        }

        private static void DeathTestPostfix(Pawn __instance, ref Hediff exactCulprit)
        {
            if (__instance != deathTestPawn || beforeDeathObserver == null) return;
            Action run = beforeDeathObserver;
            beforeDeathObserver = null;
            run();
            if (replaceTerminalCulprit != null) exactCulprit = replaceTerminalCulprit;
        }

        // The two patched Kill invocations overlap, each with its own instigator.
        private static void DeathNestedCredit(DX x)
        {
            Figure outerKiller = DW(x), innerKiller = DW(x);
            outerKiller.kills = Careers.DreadKills - 2;
            innerKiller.kills = Careers.DreadKills - 1;
            Pawn outer = DColonist(x), inner = DColonist(x);
            int renown = Careers.StatRenowned;
            InterceptDeath(outer, () =>
            {
                DExpect("d17", outer.Dead && !inner.Dead, "the outer death did not reach the nested boundary");
                inner.Kill(DeathBlow(innerKiller.pawn));
            }, cancel: false, () => outer.Kill(DeathBlow(outerKiller.pawn)));

            DExpect("d17", outer.Dead && inner.Dead, "both real Kill invocations must leave dead victims");
            DExpect("d17", outerKiller.kills == Careers.DreadKills - 1 && innerKiller.kills == Careers.DreadKills,
                $"the two instigators received {outerKiller.kills} and {innerKiller.kills} total kills");
            DExpect("d17", !outerKiller.renownTold && innerKiller.renownTold && Careers.StatRenowned == renown + 1
                && innerKiller.deeds.Count(id => x.comp.chronicle.Get(id)?.defName == LWChronicleDefOf.LW_FigureRenowned.defName) == 1,
                "exactly the inner killer should cross the dread threshold with a Chronicle deed");
        }

        private static void DeathResurrection(DX x)
        {
            Figure first = DW(x), second = DW(x);
            Pawn victim = DColonist(x);
            int tick = DNow;
            victim.Kill(DeathBlow(first.pawn));
            Corpse oldBody = victim.Corpse;
            DExpect("d18", victim.Dead && oldBody != null && first.kills == 1 && second.kills == 0,
                "the first observed death lost its body or credit");

            ReviveDeathTestPawn(victim);
            victim.Kill(DeathBlow(second.pawn));
            DExpect("d18", victim.Dead && victim.Corpse != null && victim.Corpse != oldBody && DNow == tick
                && first.kills == 1 && second.kills == 1, $"same-tick re-kill left credit {first.kills}/{second.kills}");
        }

        private static void DeathCaptivityAndPublication(DX x)
        {
            Pawn slayer = DColonist(x);
            Figure fallen = DW(x, FigureRole.Warlord, 50f);
            Figure captive = DW(x, FigureRole.Traveller);
            captive.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            PrisonerRecord prisoner = Prisoners.RecordOf(captive.pawn);
            if (prisoner == null || captive.status != FigureStatus.Captured)
                throw new InvalidOperationException("the figure was not captured");
            InterceptDeath(captive.pawn, null, cancel: true, () => captive.pawn.Kill(null));
            DExpect("d19", !captive.pawn.Dead && !prisoner.diedCaptive && WarDead.For(captive.pawn) == null,
                "a cancelled Kill changed the surviving captive's record");

            float grudge = Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer);
            int recorded = WarDead.StatRecorded;
            InterceptDeath(fallen.pawn, () => captive.pawn.Kill(DeathBlow(fallen.pawn)),
                cancel: false, () => fallen.pawn.Kill(DeathBlow(slayer)));

            WarDeadRecord request = WarDead.For(fallen.pawn), captiveRequest = WarDead.For(captive.pawn);
            PendingRevenge vendetta = x.comp.revenge.SingleOrDefault(v => v.factionId == x.f.loadID && v.figureId < 0 && v.lw_rescuePawn < 0);
            DExpect("d19", captive.pawn.Dead && prisoner.diedCaptive && captiveRequest is { captive: true, eases: true }
                && WarDead.BodyOf(captiveRequest) == captive.pawn.Corpse, "the actual captive death lost its bit, request or corpse");
            DExpect("d19", fallen.status == FigureStatus.Dead && Diplomacy.GrudgeAgainst(x.fs, Faction.OfPlayer) == grudge + 25f
                && x.comp.figures.Count(f => f.avenges == fallen.name && f.nemesis == slayer) == 1,
                "the fallen warlord did not produce one grudge and a feud against the real slayer");
            DExpect("d19", request is { captive: false, byColony: true, eases: true } && WarDead.BodyOf(request) == fallen.pawn.Corpse
                && request.vendettaCause >= 0 && request.vendettaCause == vendetta?.causeId
                && x.comp.chronicle.Get(request.vendettaCause)?.defName == LWChronicleDefOf.LW_WarlordFell.defName,
                "the warlord's request did not carry the exact body, death grudge and vendetta cause");
            ReplayDeath(fallen.pawn);
            DExpect("d19", request != null && captiveRequest != null && WarDead.StatRecorded == recorded + 2
                && x.comp.warDead.Count(r => r.pawn == fallen.pawn) == 1 && x.comp.warDead.Count(r => r.pawn == captive.pawn) == 1,
                "nested Kill and replay must publish exactly one request for each body");
        }

        private static void DeathPatchRegistration(DX x)
        {
            const string owner = LivingWorldStartup.HarmonyId;
            Patches patches = Harmony.GetPatchInfo(KillTarget());
            DExpect("d20", patches != null
                && patches.Prefixes.Count(p => p.owner == owner) == 1
                && patches.Postfixes.Count(p => p.owner == owner) == 1
                && patches.Prefixes.Any(p => p.owner == owner && p.PatchMethod.DeclaringType == typeof(Patch_Pawn_Kill_Figures)
                    && p.PatchMethod.Name == nameof(Patch_Pawn_Kill_Figures.Prefix))
                && patches.Postfixes.Any(p => p.owner == owner && p.PatchMethod.DeclaringType == typeof(Patch_Pawn_Kill_Figures)
                    && p.PatchMethod.Name == nameof(Patch_Pawn_Kill_Figures.Postfix))
                && !patches.Transpilers.Any(p => p.owner == owner) && !patches.Finalizers.Any(p => p.owner == owner),
                "Kill should bind one conventional Living World prefix and postfix");

            Figure victim = DW(x, FigureRole.Traveller);
            victim.pawn.Kill(null);
            DExpect("d20", victim.status == FigureStatus.Dead && victim.pawn.Corpse != null
                && WarDead.BodyOf(WarDead.For(victim.pawn)) == victim.pawn.Corpse,
                "the installed observer did not register the death and its body");
        }

        private static void DeathUnwind(DX x)
        {
            Figure captive = DW(x, FigureRole.Traveller);
            captive.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            PrisonerRecord record = Prisoners.RecordOf(captive.pawn);
            if (record == null) throw new InvalidOperationException("no captive record");

            InterceptDeath(captive.pawn, () => ReviveDeathTestPawn(captive.pawn), cancel: false, () => captive.pawn.Kill(null));
            DExpect("d21", !captive.pawn.Dead && !record.diedCaptive && WarDead.For(captive.pawn) == null,
                "a reversed death changed the captive bit or registered a body");

            if (!captive.pawn.IsPrisonerOfColony) captive.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Pawn outer = DColonist(x);
            Figure killer = DW(x);
            var fault = new InvalidOperationException("d21 injected foreign postfix failure");
            bool unwound = false;
            InterceptDeath(outer, () =>
            {
                deathTestPawn = captive.pawn;
                beforeDeathObserver = () =>
                {
                    DExpect("d21", captive.pawn.Dead && !record.diedCaptive, "the captive write preceded observation");
                    ReviveDeathTestPawn(captive.pawn);
                    throw fault;
                };
                try { captive.pawn.Kill(null); }
                catch (InvalidOperationException e) when (e == fault) { unwound = true; }
            }, cancel: false, () => outer.Kill(DeathBlow(killer.pawn)));
            DExpect("d21", unwound && killer.kills == 1 && !captive.pawn.Dead && !record.diedCaptive && WarDead.For(captive.pawn) == null,
                "the faulted inner call left a captive mark, a request or a lost outer credit");

            if (!captive.pawn.IsPrisonerOfColony) captive.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            int recorded = WarDead.StatRecorded;
            captive.pawn.Kill(null);
            DExpect("d21", record.diedCaptive && WarDead.For(captive.pawn) is { captive: true }
                && WarDead.StatRecorded == recorded + 1, "the next captive death did not publish after the fault");
        }

        private static void ReviveDeathTestPawn(Pawn pawn)
        {
            if (!ResurrectionUtility.TryResurrect(pawn, new ResurrectionParams { noLord = true }))
                throw new InvalidOperationException("could not revive the death fixture pawn");
        }

        private static void DeathPrefixReentry(DX x)
        {
            Pawn victim = DColonist(x);
            Figure outerKiller = DW(x), innerKiller = DW(x);
            bool revivedInner = false;
            InterceptDeath(victim, () =>
            {
                ReviveDeathTestPawn(victim);
                revivedInner = !victim.Dead;
            }, false, () => victim.Kill(DeathBlow(outerKiller.pawn)), prefix: () => victim.Kill(DeathBlow(innerKiller.pawn)));
            DExpect("d23", revivedInner, "the inner death was not reversed before its observer");
            DExpect("d23", victim.Dead && outerKiller.kills == 1 && innerKiller.kills == 0,
                $"after reentry dead={victim.Dead}, outer credit={outerKiller.kills}, inner credit={innerKiller.kills}");
        }

        private static void DeathEligibility(DX x)
        {
            Figure freed = DW(x, FigureRole.Traveller);
            freed.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            PrisonerRecord record = Prisoners.RecordOf(freed.pawn);
            InterceptDeath(freed.pawn, null, false, () => freed.pawn.Kill(null),
                prefix: () => freed.pawn.guest.SetGuestStatus(null));
            DExpect("d24", record is { diedCaptive: false } && freed.pawn.Dead, "a released pawn died marked captive");

            Figure late = DW(x, FigureRole.Traveller);
            x.comp.figures.Remove(late);
            Figures.ResetCache();
            InterceptDeath(late.pawn, null, false, () => late.pawn.Kill(null), prefix: () =>
            {
                x.comp.figures.Add(late);
                Figures.ResetCache();
            });
            DExpect("d24", late.status == FigureStatus.Dead && WarDead.BodyOf(WarDead.For(late.pawn)) == late.pawn.Corpse
                && late.pawn.Corpse != null, "the figure registered by a later prefix lost its death or request");

            Pawn joined = DSpawn(x, DFresh(x, x.f));
            Figure killer = DW(x);
            InterceptDeath(joined, null, false, () => joined.Kill(DeathBlow(killer.pawn)),
                prefix: () => joined.SetFaction(Faction.OfPlayer));
            DExpect("d24", joined.Dead && killer.kills == 1, "a colonist who joined during Kill lost killer credit");

            Pawn hunted = DColonist(x);
            killer.nemesis = hunted;
            killer.avenges = "fixture";
            killer.nemesisName = hunted.LabelShort;
            killer.nemesisDownedTick = DNow;
            int avenged = Feuds.StatAvenged;
            InterceptDeath(hunted, () => DExpect("d24", hunted.Dead, "the culprit substitution missed the terminal"),
                false, () => hunted.Kill(null), replaceCulprit: HediffMaker.MakeHediff(HediffDefOf.BloodLoss, hunted));
            DExpect("d24", hunted.Dead && !killer.FeudOpen && Feuds.StatAvenged == avenged + 1,
                "the observer did not use the postfix blood-loss culprit");
        }

        private static void DeathPublicationReentry(DX x)
        {
            Figure fallen = DW(x, FigureRole.Warlord, 50f);
            Pawn slayer = DColonist(x);
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".deathpublish");
            MethodInfo target = AccessTools.DeclaredMethod(typeof(WarDead), nameof(WarDead.ByColony));
            int recorded = WarDead.StatRecorded;
            try
            {
                replaceObservedBody = fallen;
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(PrisonerChecks), nameof(ReplacePublishingBody)));
                fallen.pawn.Kill(DeathBlow(slayer));
                WarDeadRecord r = WarDead.For(fallen.pawn);
                DExpect("d26", observedBody is { Destroyed: true } && fallen.pawn.Corpse != null
                    && r is { vendettaCause: -1 } && WarDead.BodyOf(r) == fallen.pawn.Corpse
                    && x.comp.warDead.Count(request => request.pawn == fallen.pawn) == 1 && WarDead.StatRecorded == recorded + 1,
                    "publication overwrote or duplicated the second body's request");
            }
            finally
            {
                replaceObservedBody = null;
                observedBody = null;
                harmony.Unpatch(target, HarmonyPatchType.All, harmony.Id);
            }
        }

        private static void ReplacePublishingBody(Figure f)
        {
            if (f != replaceObservedBody || f == null) return;
            replaceObservedBody = null;
            observedBody = f.pawn.Corpse;
            ReviveDeathTestPawn(f.pawn);
            f.pawn.Kill(null);
        }

        private static void DeathBodyReplacedDuringObservation(DX x)
        {
            Figure fallen = DW(x, FigureRole.Warlord, 50f);
            Pawn initialSlayer = DColonist(x);
            laterSlayer = DColonist(x);
            replaceObservedBody = fallen;
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".deathbody");
            MethodInfo target = AccessTools.DeclaredMethod(typeof(Feuds), nameof(Feuds.Notify_WarlordSlain));
            int recorded = WarDead.StatRecorded;
            try
            {
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(PrisonerChecks), nameof(ReplaceObservedBody)));
                fallen.pawn.Kill(DeathBlow(initialSlayer));
                DExpect("d22", observedBody != null && observedBody.Destroyed && fallen.pawn.Corpse != null
                    && fallen.pawn.Corpse != observedBody, "the observer callback did not replace the original body");
                DExpect("d22", x.comp.figures.Any(f => f.avenges == fallen.name && f.nemesis == initialSlayer)
                    && x.comp.revenge.Any(v => v.factionId == fallen.factionId),
                    "the first death did not enter the real figure, feud and vendetta flow");
                DExpect("d22", WarDead.StatRecorded == recorded && WarDead.For(fallen.pawn) == null,
                    "the first death published its cause against the second death's body");
            }
            finally
            {
                replaceObservedBody = null;
                observedBody = null;
                laterSlayer = null;
                harmony.Unpatch(target, HarmonyPatchType.All, harmony.Id);
            }
        }

        private static void ReplaceObservedBody(Figure fallen)
        {
            if (fallen == null || fallen != replaceObservedBody) return;
            replaceObservedBody = null;
            observedBody = fallen.pawn.Corpse;
            if (!ResurrectionUtility.TryResurrect(fallen.pawn, new ResurrectionParams { noLord = true }))
                throw new InvalidOperationException("could not resurrect the observed figure");
            bool armed = WarDead.Armed;
            try
            {
                WarDead.Armed = false; // expose a stale publication even when the new death made no request
                fallen.pawn.Kill(DeathBlow(laterSlayer));
            }
            finally
            {
                WarDead.Armed = armed;
            }
        }
    }
}
