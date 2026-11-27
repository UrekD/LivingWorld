using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace LivingWorld
{
    [HarmonyPatch]
    internal static class CommsRegionalDesk
    {
        private static readonly Type[] Signature = { typeof(Pawn), typeof(ICommunicable), typeof(DiaNode), typeof(bool) };
        private static readonly FieldInfo Negotiator = AccessTools.DeclaredField(typeof(Dialog_Negotiation), "negotiator");
        private static readonly FieldInfo Target = AccessTools.DeclaredField(typeof(Dialog_Negotiation), "commTarget");
        private static readonly FieldInfo CurrentNode = AccessTools.DeclaredField(typeof(Dialog_NodeTree), "curNode");
        private static readonly FieldInfo OptionText = AccessTools.DeclaredField(typeof(DiaOption), "text");

        private static MethodBase TargetMethod() => AccessTools.Constructor(typeof(Dialog_Negotiation), Signature);

        private static bool Prepare()
        {
            if (TargetMethod() != null && Negotiator?.FieldType == typeof(Pawn) && Target?.FieldType == typeof(ICommunicable)
                && CurrentNode?.FieldType == typeof(DiaNode) && OptionText?.FieldType == typeof(string)) return true;
            LWLog.Warning("Comms negotiation signature or fields unavailable; Regional desk is disabled");
            return false;
        }

        private static void Postfix(Dialog_Negotiation __instance, bool __runOriginal,
            Pawn __0, ICommunicable __1, DiaNode __2, bool __3)
        {
            if (!__runOriginal || !__3 || __instance?.GetType() != typeof(Dialog_Negotiation) || __0 == null
                || __1 is not Faction faction || __2?.GetType() != typeof(DiaNode)
                || !Matches(__instance, __0, faction, __2)) return;

            Pawn pawn = __0;
            Job job = pawn.CurJob;
            JobDriver driver = pawn.jobs?.curDriver;
            if (job == null || job.def != JobDefOf.UseCommsConsole || job.commTarget != faction
                || driver?.GetType() != typeof(JobDriver_UseCommsConsole) || driver.job != job || driver.pawn != pawn
                || driver.CurToilIndex < 0 || !driver.OnLastToil || job.targetA.Thing is not Building_CommsConsole console
                || !SourceIsCurrent(pawn.Map, console, faction) || !pawn.Spawned || pawn.Dead
                || pawn.Position != console.InteractionCell || pawn.health?.capacities?.CapableOf(PawnCapacityDefOf.Talking) != true)
                return;

            Pawn leader = faction.leader;
            if (leader?.Name == null || leader.Dead || (leader.Spawned
                && (leader.Downed || leader.IsPrisoner || !leader.Awake() || leader.InMentalState))) return;
            string leaderName = leader.Name.ToStringFull;
            if (string.IsNullOrEmpty(leaderName)) return;
            string leaderToken = leaderName.Colorize(ColoredText.NameColor);
            if (__2.text.RawText?.Contains(leaderToken, StringComparison.Ordinal) != true) return;

            string disconnect = "(" + "Disconnect".Translate() + ")";
            int anchor = -1;
            if (__2.options == null) return;
            for (int i = 0; i < __2.options.Count; i++)
            {
                DiaOption option = __2.options[i];
                if (option == null || option is RegionalDeskOption) return;
                if ((string)OptionText.GetValue(option) != disconnect) continue;
                if (anchor >= 0 || option.GetType() != typeof(DiaOption) || option.dialog != __instance || option.disabled
                    || !option.resolveTree || option.action != null || option.link != null || option.linkLateBind != null
                    || !option.hyperlink.Equals(default(Dialog_InfoCard.Hyperlink))) return;
                anchor = i;
            }
            // The constructor already bound the native options. Bind only the new option.
            if (anchor >= 0)
                __2.options.Insert(anchor, new RegionalDeskOption(__instance, __2, pawn, faction, console));
        }

        private static bool Matches(Dialog_Negotiation window, Pawn pawn, Faction faction, DiaNode root) =>
            ReferenceEquals(Negotiator.GetValue(window), pawn) && ReferenceEquals(Target.GetValue(window), faction)
            && ReferenceEquals(CurrentNode.GetValue(window), root);

        private static bool SourceIsCurrent(Map map, Building_CommsConsole console, Faction faction)
        {
            if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing || Current.Game == null
                || !LivingWorldStartup.SimulationReady || SimClock.InHistory || LivingWorldMod.PreparingForRemoval
                || LivingWorldMod.Settings is not { simulateDiplomacy: true, worldParties: true }
                || LivingWorldComponent.Instance is not { historyDone: true, preparedForRemoval: false, CanAllocate: true } world
                || world.world == null || world.world != Find.World || map is not { uniqueID: >= 0, IsPlayerHome: true }
                || map.Parent is not { ID: >= 0, Spawned: true, Destroyed: false } home || home.Faction != Faction.OfPlayer
                || Find.Maps?.Contains(map) != true || Territory.LayerOf(map.Tile) is not { IsRootSurface: true } surface
                || console.GetType() != typeof(Building_CommsConsole) || console.def != ThingDefOf.CommsConsole
                || !console.Spawned || console.Destroyed || console.thingIDNumber < 0 || console.Map != map
                || console.GetComp<CompPowerTrader>()?.PowerOn != true || !console.CanUseCommsNow
                || !console.InteractionCell.InBounds(map) || !console.InteractionCell.Standable(map)
                || faction is not { def: { permanentEnemy: false, isPlayer: false }, loadID: >= 0, Hidden: false,
                    temporary: false, defeated: false, HasGoodwill: true }
                || Find.FactionManager == null || world.FactionById(faction.loadID) != faction
                || world.ExistingStateFor(faction) is not { } state || state.faction != faction)
                return false;

            return state.settlements.Any(town => town?.Settlement is { ID: >= 0, Destroyed: false } settlement
                && settlement.Faction == faction && town.Active && Territory.LayerOf(settlement.Tile) == surface);
        }

        private sealed class RegionalDeskOption : DiaOption
        {
            private readonly Game game = Current.Game;
            private readonly World world = Find.World;
            private readonly int removalRevision = LivingWorldMod.RemovalRevision;
            private readonly Dialog_Negotiation window;
            private readonly DiaNode root;
            private readonly Pawn pawn;
            private readonly Faction faction;
            private readonly Building_CommsConsole console;
            private readonly Map map;
            private bool handoffStarted;

            internal RegionalDeskOption(Dialog_Negotiation window, DiaNode root, Pawn pawn, Faction faction, Building_CommsConsole console)
                : base("LW_CommsRegionalDesk_Open".Translate(console.Map.Parent.LabelCap))
            {
                this.window = window;
                this.root = root;
                this.pawn = pawn;
                this.faction = faction;
                this.console = console;
                map = console.Map;
                dialog = window;
                action = Open;
                clickSound = null;
            }

            private bool SourceIsStillCurrent() =>
                Current.Game == game && Find.World == world && LivingWorldMod.RemovalRevision == removalRevision
                && SourceIsCurrent(map, console, faction);

            private bool IsCurrent() => SourceIsStillCurrent()
                && dialog == window && !disabled && action == Open && Matches(window, pawn, faction, root)
                && root.options?.Contains(this) == true;

            private void Open()
            {
                if (!UnityData.IsInMainThread) return;
                WindowStack stack = Find.WindowStack;
                if (handoffStarted || stack?.IsOpen(window) != true || !stack.GetsInput(window) || !IsCurrent()) return;
                handoffStarted = true;
                bool detached = false;
                try
                {
                    // UI sounds can advance the simulation's random stream.
                    detached = stack.TryRemove(window, doCloseSound: false);
                    if (detached && Current.Game == game && Find.WindowStack == stack
                        && !stack.IsOpen(window) && !stack.IsOpen<Dialog_Negotiation>() && !stack.IsOpen<Dialog_Diplomacy>()
                        && IsCurrent())
                        stack.Add(new Dialog_Diplomacy(faction, SourceIsStillCurrent) { soundAppear = null });
                }
                finally { if (!detached) handoffStarted = false; }
            }
        }
    }
}
