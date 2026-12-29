using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>The visitor command, read through the selected pawn's live group.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    internal static class KnownVoices
    {
        internal sealed class VisitorCommand : Command_Action { }

        internal readonly record struct Visit(Game Game, World World, Map Map, Pawn Pawn, Figure Figure, Lord Lord,
            IncidentContext Context, Faction Faction, Settlement Town, int RemovalRevision);

        private readonly record struct Report(Visit Visit, string StoryKey, int CreatedTicks);

        internal static void Postfix(Pawn __instance, ref IEnumerable<Gizmo> __result)
        {
            if (__result == null || !CanRead(out _) || !IsSelectedVisitor(__instance)) return;
            __result = WithVisitorCommand(__result, __instance, Current.Game);
        }

        private static IEnumerable<Gizmo> WithVisitorCommand(IEnumerable<Gizmo> original, Pawn pawn, Game game)
        {
            bool hasReport = false;
            foreach (Gizmo gizmo in original)
            {
                hasReport |= gizmo is VisitorCommand;
                yield return gizmo;
            }

            if (!hasReport && CanRead(out _) && IsSelectedVisitor(pawn) && TryResolve(pawn, game, out Visit visit)
                && TryReadReport(visit, out Report report)) yield return MakeCommand(report);
        }

        internal static bool CanRead(out LivingWorldComponent comp)
        {
            comp = null;
            if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing
                || !LivingWorldStartup.SimulationReady || SimClock.InHistory || LivingWorldMod.PreparingForRemoval
                || Current.Game?.World is not World world
                || LivingWorldComponent.Instance is not { historyDone: true, preparedForRemoval: false } current
                || current.world != world || LivingWorldMod.Settings?.figures != true) return false;
            comp = current;
            return true;
        }

        private static Pawn SelectedPawn => (Find.UIRoot as UIRoot_Play)?.mapUI?.selector?.SingleSelectedObject as Pawn;

        private static bool IsSelectedVisitor(Pawn pawn) => SelectedPawn == pawn && IsVisitorOnHomeMap(pawn);

        private static bool IsVisitorOnHomeMap(Pawn pawn) =>
            pawn is { Spawned: true, Faction: { IsPlayer: false } }
            && pawn.Map is { IsPlayerHome: true, Parent: not null } map && map == Find.CurrentMap;

        internal static bool TryResolve(Pawn pawn, Game game, out Visit visit)
        {
            visit = default;
            if (!CanRead(out LivingWorldComponent comp) || Current.Game != game || !IsVisitorOnHomeMap(pawn)
                || pawn.RaceProps?.Humanlike != true || pawn.Name == null) return false;

            Map map = pawn.Map;
            Faction faction = pawn.Faction;
            PlanetLayer layer = Territory.LayerOf(map.Tile);
            if (layer?.IsRootSurface != true || pawn.GetLord() is not Lord lord || lord.faction != faction
                || lord.lordManager != map.lordManager || !map.lordManager.lords.Contains(lord) || !lord.ownedPawns.Contains(pawn)
                || Bridge.ContextOf(lord) is not IncidentContext context || context.factionId != faction.loadID
                || Figures.Of(pawn) is not { Alive: true } figure || figure.pawn != pawn
                || figure.name.NullOrEmpty() || figure.factionId != context.factionId || figure.homeId != context.originId
                || comp.FactionById(context.factionId) != faction) return false;

            if (figure.role == FigureRole.Merchant ? context.kind != ContextKind.Trade
                : figure.role != FigureRole.Traveller || context.kind != ContextKind.Visit) return false;

            if (VerifiedTown(figure.homeId, faction, layer) is not Settlement town) return false;
            visit = new Visit(game, comp.world, map, pawn, figure, lord, context, faction, town, LivingWorldMod.RemovalRevision);
            return true;
        }

        private static bool TryReadReport(Visit visit, out Report report)
        {
            report = default;
            Pawn pawn = visit.Pawn;
            if (visit.Figure.visits != 1 || pawn.Dead || pawn.Downed || pawn.GetPosture() != PawnPosture.Standing
                || pawn.InMentalState || pawn.IsPrisoner || pawn.IsSlave || Faction.OfPlayer is not Faction player
                || pawn.HostileTo(player) || !SocialInteractionUtility.CanInitiateInteraction(pawn)) return false;

            IncidentContext context = visit.Context;
            string story = context.createdTicks >= 0 && context.createdTicks <= Find.TickManager.TicksGame
                ? StoryKey(VisitorStories.VisibleStory((HomeStory)context.story)) : null;
            report = new Report(visit, story, context.createdTicks);
            return true;
        }

        // The future desk can use this town check with its validated call faction and map layer. It can rank
        // active visited figures by visits descending and ID ascending, then re-resolve by ID before a jump.
        private static Settlement VerifiedTown(int townId, Faction faction, PlanetLayer layer) =>
            LivingWorldComponent.WorldObjectById(townId) is Settlement town && town.Faction == faction
            && town.GetComponent<CompSettlementLife>()?.Active == true && Territory.LayerOf(town.Tile) == layer ? town : null;

        internal static bool IsCurrentSelection(Visit expected) => CanRead(out _) && Current.Game == expected.Game
            && IsSelectedVisitor(expected.Pawn) && TryResolve(expected.Pawn, expected.Game, out Visit live) && live == expected;

        private static VisitorCommand MakeCommand(Report report)
        {
            return new VisitorCommand
            {
                defaultLabel = (report.StoryKey != null ? "LW_KnownVoices_AskReport" : "LW_KnownVoices_AskHome").Translate(),
                defaultDesc = "LW_KnownVoices_AskDesc".Translate(report.Visit.Figure.name),
                icon = LWIcons.AskHome,
                groupable = false,
                action = () => OpenReport(report.Visit),
            };
        }

        private static void OpenReport(Visit visit)
        {
            if (!IsCurrentSelection(visit) || !TryReadReport(visit, out Report report) || Find.WindowStack is not WindowStack stack) return;
            TaggedString text = "LW_KnownVoices_Home".Translate(visit.Figure.name, visit.Town.Label);
            if (report.StoryKey != null)
            {
                TickManager clock = Find.TickManager;
                long arrival = (long)clock.TicksAbs - clock.TicksGame + report.CreatedTicks;
                string date = GenDate.DateFullStringAt(arrival, Find.WorldGrid.LongLatOf(Find.CurrentMap.Tile));
                text += "\n\n" + "LW_KnownVoices_Report".Translate(date, report.StoryKey.Translate()).Resolve();
            }

            var dialog = new Dialog_MessageBox(text, buttonBText: "LW_KnownVoices_ShowTown".Translate())
            {
                closeOnAccept = true,
                closeOnCancel = true,
            };
            dialog.buttonBAction = () =>
            {
                if (IsCurrentSelection(visit) && TryReadReport(visit, out _) && Find.WindowStack == stack && stack.IsOpen(dialog))
                    CameraJumper.TryJumpAndSelect(visit.Town);
            };
            stack.Add(dialog);
        }

        private static string StoryKey(HomeStory story) => story switch
        {
            HomeStory.Sacked => "LW_KnownVoices_StorySacked",
            HomeStory.Starving => "LW_KnownVoices_StoryStarving",
            HomeStory.War => "LW_KnownVoices_StoryWar",
            HomeStory.Fair => "LW_KnownVoices_StoryFair",
            HomeStory.Thriving => "LW_KnownVoices_StoryThriving",
            HomeStory.KinReleased => "LW_KnownVoices_StoryKinReleased",
            HomeStory.KinExecuted => "LW_KnownVoices_StoryKinExecuted",
            HomeStory.ColonyRaided => "LW_KnownVoices_StoryColonyRaided",
            HomeStory.Hooked => "LW_KnownVoices_StoryHooked",
            HomeStory.Sick => "LW_KnownVoices_StorySick",
            HomeStory.SilentNeighbour => "LW_KnownVoices_StorySilentNeighbour",
            HomeStory.PeopleAtWar => "LW_KnownVoices_StoryPeopleAtWar",
            HomeStory.ColonyHelped => "LW_KnownVoices_StoryColonyHelped",
            HomeStory.KinCastOut => "LW_KnownVoices_StoryKinCastOut",
            _ => null,
        };
    }
}
