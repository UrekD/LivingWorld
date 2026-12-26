using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    internal static class VisitorIntroductions
    {
        internal const int MaxAcquaintances = 8;
        internal sealed class IntroductionCommand : Command_Action { }

        private static readonly System.Reflection.FieldInfo LoggedInteractionDef =
            AccessTools.Field(typeof(PlayLogEntry_Interaction), "intDef");

        internal static InteractionDef Greeting => DefDatabase<InteractionDef>.GetNamedSilentFail("LW_VisitorIntroduction");

        internal static IntroductionCommand MakeCommand(KnownVoices.Visit visit)
        {
            InteractionDef greeting = Greeting;
            if (!CanGreetVisitor(visit, greeting)) return null;
            var command = new IntroductionCommand
            {
                defaultLabel = "LW_Introduction_Command".Translate(),
                defaultDesc = "LW_Introduction_Description".Translate(visit.Pawn.LabelShort),
                icon = LWIcons.Introduce,
                groupable = false,
                action = () => Open(visit),
            };
            if (!HasRoom(visit.Figure)) command.Disable("LW_Introduction_Full".Translate());
            else if (!visit.Map.mapPawns.FreeColonistsSpawned.Any(p => CanGreet(p, visit, greeting)))
                command.Disable("LW_Introduction_NoColonist".Translate());
            return command;
        }

        private static bool CanGreetVisitor(KnownVoices.Visit visit, InteractionDef greeting) => greeting != null
            && LoggedInteractionDef != null && visit.Pawn?.interactions != null && !DebugSettings.alwaysSocialFight
            && visit.Context is { Fights: false } && IsPeaceful(visit.Pawn)
            && Faction.OfPlayer is Faction player && visit.Faction is Faction faction
            && !visit.Pawn.HostileTo(player) && !player.HostileTo(faction)
            && visit.Lord?.CurLordToil is not (null or LordToil_ExitMapTraderFighting or LordToil_ExitMapFighting or LordToil_DefendSelf)
            && SocialInteractionUtility.CanReceiveInteraction(visit.Pawn, greeting);

        private static bool IsPeaceful(Pawn pawn) => pawn is
            { Spawned: true, Dead: false, Downed: false, Drafted: false, InMentalState: false, IsPrisoner: false, IsSlave: false }
            && pawn.Awake() && pawn.CurJobDef != JobDefOf.AttackMelee && pawn.CurJobDef != JobDefOf.AttackStatic
            && (pawn.CurJobDef != JobDefOf.Wait_Combat || (pawn.mindState?.enemyTarget is not { Spawned: true }
                && pawn.stances?.curStance is not Stance_Busy { focusTarg.Thing: { Spawned: true } }));

        private static bool HasRoom(Figure figure) => figure.friends is { Count: < MaxAcquaintances };

        private static bool CanGreet(Pawn colonist, KnownVoices.Visit visit, InteractionDef greeting) => HasRoom(visit.Figure)
            && IsPeaceful(colonist) && colonist is { IsFreeColonist: true, Name: not null } && colonist.RaceProps.Humanlike
            && colonist.Map == visit.Map && !colonist.HostileTo(visit.Pawn) && !visit.Pawn.HostileTo(colonist)
            && !visit.Figure.friends.Contains(colonist.thingIDNumber)
            && colonist.Position.InHorDistOf(visit.Pawn.Position, SocialInteractionUtility.MaxInteractRange)
            && colonist.interactions?.CanInteractNowWith(visit.Pawn, greeting) == true;

        private static void Open(KnownVoices.Visit visit)
        {
            if (!SameMapUi(visit) || Find.WindowStack is not WindowStack stack) return;
            InteractionDef greeting = Greeting;
            if (!KnownVoices.IsCurrentSelection(visit) || !CanGreetVisitor(visit, greeting))
            {
                Reject(visit);
                return;
            }

            FloatMenu menu = null;
            var choices = visit.Map.mapPawns.FreeColonistsSpawned.Where(p => CanGreet(p, visit, greeting))
                .OrderBy(p => p.LabelShort, StringComparer.CurrentCulture).ThenBy(p => p.thingIDNumber)
                .Select(p =>
                {
                    int id = p.thingIDNumber;
                    return new FloatMenuOption(p.LabelShort, () =>
                    {
                        if (SameMapUi(visit) && Find.WindowStack == stack && stack.IsOpen(menu)) Introduce(visit, id);
                    });
                }).ToList();
            if (choices.Count == 0)
            {
                Reject(visit, HasRoom(visit.Figure) ? "LW_Introduction_NoColonist" : "LW_Introduction_Full");
                return;
            }
            menu = new FloatMenu(choices);
            stack.Add(menu);
        }

        private static void Introduce(KnownVoices.Visit visit, int colonistId)
        {
            InteractionDef greeting = Greeting;
            if (!KnownVoices.IsCurrentSelection(visit) || !CanGreetVisitor(visit, greeting)
                || visit.Map.mapPawns.FreeColonistsSpawned.Find(p => p.thingIDNumber == colonistId) is not Pawn colonist
                || !CanGreet(colonist, visit, greeting) || !GreetAndVerify(visit, colonist, greeting))
            {
                Reject(visit);
                return;
            }

            if (!SameMapUi(visit) || !KnownVoices.IsCurrentSelection(visit) || !CanGreetVisitor(visit, greeting)
                || !colonist.IsFreeColonist || colonist.Map != visit.Map || !HasRoom(visit.Figure)
                || visit.Figure.friends.Contains(colonistId)) return;
            Figures.Befriend(visit.Figure, colonist);
            MessageLines.Send("LW_Introduction_Met".Translate(colonist.LabelShort, visit.Pawn.LabelShort), MessageTypeDefOf.SilentInput, historical: false);
        }

        private static bool GreetAndVerify(KnownVoices.Visit visit, Pawn colonist, InteractionDef greeting)
        {
            PlayLog log = Find.PlayLog;
            if (log?.AllEntries is not { } entries) return false;
            var before = entries.ToHashSet();
            // Inspect the native result after the call and all of its patches have returned.
            return colonist.interactions?.TryInteractWith(visit.Pawn, greeting) == true
                && SameMapUi(visit) && Find.PlayLog == log
                && log.AllEntries.OfType<PlayLogEntry_Interaction>().Any(entry => !before.Contains(entry)
                    && LoggedInteractionDef.GetValue(entry) == greeting
                    && entry.GetConcerns().SequenceEqual(new Thing[] { colonist, visit.Pawn }));
        }

        private static bool SameMapUi(KnownVoices.Visit visit) => UnityData.IsInMainThread
            && Current.ProgramState == ProgramState.Playing && Current.Game == visit.Game && Current.Game?.World == visit.World
            && LivingWorldMod.RemovalRevision == visit.RemovalRevision && !LivingWorldMod.PreparingForRemoval
            && Find.CurrentMap == visit.Map && (Find.UIRoot as UIRoot_Play)?.mapUI?.selector != null && WorldRendererUtility.DrawingMap;

        private static void Reject(KnownVoices.Visit visit, string key = "LW_Introduction_TooLate")
        {
            if (SameMapUi(visit)) MessageLines.Send(key.Translate(), MessageTypeDefOf.RejectInput, historical: false);
        }
    }
}
