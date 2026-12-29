using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LivingWorld;

public partial class Page_Factions
{
    private const float RadioStripHeight = 34f;
    private const string NoRadioHome = "LW_Radio_NoHome";
    private const string StaleRadioChoice = "LW_Radio_StaleChoice";
    private RadioSample radioPreview;
    private float radioSampleTime;
    private int radioOpening;

    private readonly record struct RadioContext(Game Game, World World, int RemovalRevision, Map Map, MapParent Home)
    {
        internal static RadioContext Capture()
        {
            if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing) return default;
            Game game = Current.Game;
            Map map = game?.CurrentMap;
            return new(game, game?.World, LivingWorldMod.RemovalRevision, map, map?.info?.parent);
        }
        internal bool HasHome => LivingWorldStartup.SimulationReady && !LivingWorldMod.PreparingForRemoval
            && TraceContext.Live is { historyDone: true } component && component.world == World
            && Map is { uniqueID: >= 0, IsPlayerHome: true } && Find.Maps?.Contains(Map) == true
            && Home is { ID: >= 0, Spawned: true, Destroyed: false } && Home.Faction == Faction.OfPlayer
            && Territory.LayerOf(Map.Tile) is { IsRootSurface: true };
    }
    private sealed record RadioSample(RadioContext Context, string Reason, int Stock = 0, int Powered = 0,
        Building_CommsConsole Console = null, Pawn[] Pawns = null);
    private RadioSample PreviewRadio()
    {
        var context = RadioContext.Capture();
        float now = Time.realtimeSinceStartup;
        if (radioPreview != null && radioPreview.Context == context && now < radioSampleTime + 0.5f)
            return radioPreview;
        radioSampleTime = now;
        return radioPreview = BuildRadioSample(context);
    }
    private static RadioSample SampleRadio() => BuildRadioSample(RadioContext.Capture());
    private static RadioSample BuildRadioSample(RadioContext context)
    {
        if (!context.HasHome) return new(context, NoRadioHome);
        Map map = context.Map;
        int stock = 0, powered = 0;
        Building_CommsConsole selected = null;
        Pawn[] operators = null, choices = null;
        var consoles = map.listerBuildings?.AllBuildingsColonistOfDef(ThingDefOf.CommsConsole) ?? [];
        foreach (var console in consoles.OfType<Building_CommsConsole>().OrderBy(c => c.thingIDNumber))
        {
            if (!StockRadioConsole(console, map)) continue;
            stock++;
            if (!RadioPowered(console)) continue;
            powered++;
            if (selected != null || !RadioInteractionCell(console, map)) continue;
            operators ??= map.mapPawns?.FreeColonistsSpawned.Where(p => RadioOperator(p, map))
                .OrderBy(p => p.LabelShortCap, StringComparer.CurrentCulture).ThenBy(p => p.thingIDNumber).ToArray()
                ?? Array.Empty<Pawn>();
            var viable = operators.Where(p => RadioPair(p, console)).ToArray();
            if (viable.Length == 0) continue;
            selected = console;
            choices = viable;
        }
        string reason = selected != null ? null : stock == 0 ? "LW_Radio_NoConsole"
            : powered == 0 ? "LW_Radio_NoPower" : "LW_Radio_NoPair";
        return new(context, reason, stock, powered, selected, choices);
    }
    private static bool StockRadioConsole(Building_CommsConsole console, Map map) =>
        console is { Spawned: true, Destroyed: false, thingIDNumber: >= 0 }
        && console.GetType() == typeof(Building_CommsConsole) && console.def == ThingDefOf.CommsConsole
        && console.Faction == Faction.OfPlayer && console.Map == map
        && console.OccupiedRect().Any(cell => cell.InBounds(map) && !cell.Fogged(map));
    private static bool RadioPowered(Building_CommsConsole console) =>
        console.GetComp<CompPowerTrader>()?.PowerOn == true && console.CanUseCommsNow;
    private static bool RadioInteractionCell(Building_CommsConsole console, Map map) =>
        console.InteractionCell is var cell && cell.InBounds(map) && cell.Standable(map);
    // The stock FromThing provider reads a global currentProvider. Apply its single-pawn gates locally.
    private static bool RadioOperator(Pawn pawn, Map map)
    {
        if (pawn is not { Spawned: true, Destroyed: false, Dead: false, Downed: false, InMentalState: false, jobs: not null }
            || pawn.Map != map || pawn.Faction != Faction.OfPlayer || !pawn.IsFreeColonist
            || !pawn.IsColonistPlayerControlled || !pawn.Awake() || pawn.RaceProps is { IsMechanoid: true } or { doesntMove: true }
            || pawn.health?.capacities is not { } capacities || !capacities.CapableOf(PawnCapacityDefOf.Moving)
            || !capacities.CapableOf(PawnCapacityDefOf.Talking)) return false;
        var providers = pawn.mutant?.Def?.whitelistedFloatMenuProviders;
        return (providers == null || providers.Contains(typeof(FloatMenuOptionProvider_FromThing)))
            && FloatMenuMakerMap.ShouldGenerateFloatMenuForPawn(pawn).Accepted;
    }
    private static bool RadioPair(Pawn pawn, Building_CommsConsole console) =>
        !console.IsForbidden(pawn) && pawn.CanReach(console, PathEndMode.InteractionCell, Danger.Some)
        && pawn.CanReserve(console, maxPawns: 1, ignoreOtherReservations: false);

    private static string RadioFactionBlocker(Faction faction)
    {
        if (!FactionNews.IsLive(TraceContext.Live, faction) || faction.Hidden || faction.temporary)
            return "LW_Radio_UnavailableFaction";
        if (faction.leader is not { Dead: false, Name: { IsValid: true } name } leader
            || string.IsNullOrWhiteSpace(name.ToStringFull)
            || (leader.Spawned && (leader.Downed || leader.IsPrisoner || !leader.Awake() || leader.InMentalState)))
            return "LW_Radio_UnavailableLeader";
        return null;
    }
    private void DrawRadio(Rect rect, Faction faction, RadioSample preview)
    {
        string reason = RadioFactionBlocker(faction) ?? preview.Reason;
        TooltipHandler.TipRegion(rect, "LW_Radio_StripTip".Translate(faction.Name.Named("FACTION")).Resolve());
        if (reason != null)
        {
            GUI.color = Color.gray;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(rect, reason.Translate().Resolve());
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Color.white;
            return;
        }
        if (!Widgets.ButtonText(rect, "LW_Radio_Action".Translate(), doMouseoverSound: false)) return;
        var stack = Find.WindowStack;
        if (stack?.currentlyDrawnWindow is not MainTabWindow_Chronicle host || !ChronicleOwnsRadio(stack, host, host.ID, radioOpening))
            return;
        int hostId = host.ID, opening = radioOpening;
        RadioSample sample = SampleRadio();
        if (!ChronicleOwnsRadio(stack, host, hostId, opening) || sample.Context != RadioContext.Capture()) return;
        reason = RadioFactionBlocker(faction) ?? sample.Reason;
        if (reason != null) RejectRadio(reason);
        else stack.Add(new RadioPicker(this, stack, host, faction, sample));
    }
    private static void RejectRadio(string reason) =>
        MessageLines.Send(reason.Translate(), MessageTypeDefOf.RejectInput, historical: false);
    private bool ChronicleOwnsRadio(WindowStack stack, MainTabWindow_Chronicle host, int hostId, int opening) =>
        UnityData.IsInMainThread && Find.WindowStack == stack && host.ID == hostId && stack.IsOpen(host)
        && host.IsShowing(this) && radioOpening == opening && stack.GetsInput(host);
    private sealed class RadioPicker(Page_Factions page, WindowStack stack, MainTabWindow_Chronicle host, Faction faction, RadioSample sample) : Window
    {
        private readonly int hostId = host.ID, pageOpening = page.radioOpening;
        private readonly string title = "LW_Radio_CallerTitle".Translate(faction.Name.Named("FACTION"),
            sample.Context.Home.LabelCap.Named("HOME")).Resolve();
        private readonly (Pawn pawn, string label)[] choices = LabelsFor(sample.Pawns);
        private Vector2 scroll;
        private int? pickerId;
        private bool consumed;
        public override Vector2 InitialSize => new(Mathf.Min(460f, UI.screenWidth), Mathf.Min(100f + 34f * choices.Length, 420f, UI.screenHeight));
        public override void PreOpen()
        {
            pickerId ??= ID;
            doCloseX = closeOnClickedOutside = true;
            base.PreOpen();
        }
        public override void WindowUpdate()
        {
            base.WindowUpdate();
            if (consumed && Find.WindowStack == stack && ID == pickerId && stack.GetsInput(this)) Close(false);
        }
        private static (Pawn, string)[] LabelsFor(Pawn[] pawns)
        {
            var names = pawns.Select(p => p.LabelShortCap).ToArray();
            var counts = names.GroupBy(n => n, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            return pawns.Select((pawn, index) => (pawn, counts[names[index]] == 1
                ? "LW_Radio_Caller".Translate(names[index].Named("PAWN")).Resolve()
                : "LW_Radio_CallerDuplicate".Translate(names[index].Named("PAWN"), pawn.thingIDNumber.Named("ID")).Resolve())).ToArray();
        }
        public override void DoWindowContents(Rect rect)
        {
            Text.Font = GameFont.Small;
            var bar = GUI.skin.verticalScrollbar;
            float width = Mathf.Max(1f, rect.width - Mathf.Max(16f, bar.fixedWidth + bar.margin.left));
            float titleWidth = Mathf.Max(1f, width - 20f);
            float titleHeight = Mathf.Max(28f, Text.CalcHeight(title, titleWidth));
            float top = titleHeight + 6f;
            var heights = choices.Select(choice => Text.CalcSize(choice.label).x <= width ? 30f
                : Mathf.Max(30f, 2f * Text.LineHeight, Text.CalcHeight(choice.label, width))).ToArray();
            Widgets.BeginScrollView(rect, ref scroll, new Rect(0f, 0f, width, top + heights.Sum() + choices.Length * 4f));
            Widgets.Label(new Rect(0f, 0f, titleWidth, titleHeight), title);
            for (int i = 0; i < choices.Length; i++)
            {
                if (Widgets.ButtonText(new Rect(0f, top, width, heights[i]), choices[i].label)) Choose(choices[i].pawn);
                top += heights[i] + 4f;
            }
            Widgets.EndScrollView();
        }
        private bool OwnsInput() => page.ChronicleOwnsRadio(stack, host, hostId, pageOpening)
            && ID == pickerId && stack.IsOpen(this) && stack.GetsInput(this);
        private string ProblemFor(Pawn pawn)
        {
            var console = sample.Console;
            RadioContext current = RadioContext.Capture();
            // Count exhausts the native sequence before checking state that its callbacks can change.
            bool targetFound = current == sample.Context && pawn.Map == current.Map && console.Map == current.Map
                && console.GetCommTargets(pawn)?.Count(target => ReferenceEquals(target, faction)) > 0;
            string reason = RadioFactionBlocker(faction);
            if (reason != null) return reason;
            current = RadioContext.Capture();
            if (!current.HasHome) return NoRadioHome;
            if (current != sample.Context) return StaleRadioChoice;
            if (!StockRadioConsole(console, current.Map) || !RadioPowered(console)
                || !RadioInteractionCell(console, current.Map) || !RadioOperator(pawn, current.Map) || !RadioPair(pawn, console))
                return SampleRadio().Reason ?? StaleRadioChoice;
            return targetFound ? null : "LW_Radio_UnavailableFaction";
        }
        private void Choose(Pawn pawn)
        {
            if (consumed || !OwnsInput()) return;
            consumed = true;
            string reason = ProblemFor(pawn);
            if (!OwnsInput()) return;
            if (reason == null)
            {
                FloatMenuOption option = faction.CommFloatMenuOption(sample.Console, pawn);
                if (!OwnsInput()) return;
                reason = ProblemFor(pawn);
                if (option is not { Disabled: false, action: not null, revalidateWorldClickTarget: null }
                    || (option.revalidateClickTarget != null && option.revalidateClickTarget != sample.Console))
                    reason ??= "LW_Radio_NativeVeto";
                if (!OwnsInput()) return;
                if (reason == null) option.Chosen(true, null);
            }
            if (OwnsInput() && reason != null) RejectRadio(reason);
            if (Find.WindowStack == stack && ID == pickerId && stack.IsOpen(this)) Close(doCloseSound: false);
        }
    }
}
