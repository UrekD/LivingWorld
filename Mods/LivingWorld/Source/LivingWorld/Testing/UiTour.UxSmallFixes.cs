using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

// Focused shots for the v0.6.1 UX small fixes: the invite confirmation text, the relations cell click, the two glossary
// tips on the town tab, the radio strip tip and the settlements distance dash.
public static partial class UiTour
{
    static partial void AddUxSmallFixesTour()
    {
        steps.Add(("invite-desc", InviteDescShot));
        steps.Add(("relations-click", RelationsClickShot));
        steps.Add(("town-tab-tips", TownTabTipsShot));
        steps.Add(("radio-tip", RadioTipShot));
        steps.Add(("distance-tip", DistanceTipShot));
    }

    private static int PageIndex(MainTabWindow_Chronicle window, System.Type page)
    {
        List<ChroniclePage> pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
        int index = pages.FindIndex(p => p.GetType() == page);
        if (index < 0) throw new InvalidOperationException($"ux-small-fixes step: the chronicle has no {page.Name} page");
        return index;
    }

    // ---- invite-desc: the confirmation dialog over the trimmed LW_Invite_Desc, left open for the shot. ----

    private static void InviteDescShot()
    {
        CleanUpInvite();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
        CameraJumper.TryHideWorld();
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Map map = Neighbourhood.Home;
        Pawn child = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.IsQuestLodger() && !p.IsSlave);
        if (child == null)
        {
            Log.Message("[LivingWorld:ui] invite-desc: no eligible child on the home map, step skipped");
            return;
        }
        CompSettlementLife town = comp?.activeSettlements
            .Where(t => t.Active && Bridge.PartiesAllowed(t.Settlement.Faction)
                && Invitations.CheckWalking(t, map, null) == InviteBlock.None)
            .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(t.Settlement.Tile, map.Tile)).FirstOrDefault();
        if (town == null)
        {
            Log.Message("[LivingWorld:ui] invite-desc: no eligible invitation town, step skipped");
            return;
        }
        Invitation old = comp.invitation;
        bool oldFigures = LivingWorldMod.Settings.figures, oldParties = LivingWorldMod.Settings.worldParties;
        TimeSpeed oldSpeed = Find.TickManager.CurTimeSpeed;
        var windows = new HashSet<Window>(Find.WindowStack.Windows);
        Pawn parent = null;
        Figure figure = null;
        LivingWorldMod.Settings.figures = LivingWorldMod.Settings.worldParties = true;
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        comp.invitation = null;
        Rand.PushState(0x494E5654);
        try
        {
            Faction faction = town.Settlement.Faction;
            parent = PawnGenerator.GeneratePawn(new PawnGenerationRequest(faction.RandomPawnKind(), faction,
                PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Find.WorldPawns.PassToWorld(parent, PawnDiscardDecideMode.KeepForever);
            figure = Figures.Register(parent, FigureRole.Kin, town.Settlement);
            figure.kinOfId = child.thingIDNumber;
            child.relations.AddDirectRelation(PawnRelationDefOf.Parent, parent);
        }
        finally { Rand.PopState(); }
        inviteCleanup = () =>
        {
            foreach (Dialog_MessageBox dialog in Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Where(w => !windows.Contains(w)).ToArray())
                Find.WindowStack.TryRemove(dialog, doCloseSound: false);
            comp.invitation = old;
            if (figure != null) comp.figures.Remove(figure);
            if (parent != null)
            {
                child.relations.RemoveDirectRelation(PawnRelationDefOf.Parent, parent);
                if (Find.WorldPawns.Contains(parent)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(parent);
            }
            Figures.ResetCache();
            LivingWorldMod.Settings.figures = oldFigures;
            LivingWorldMod.Settings.worldParties = oldParties;
            Find.TickManager.CurTimeSpeed = oldSpeed;
        };
        Page_People.ConfirmInvite(figure.id);
        Dialog_MessageBox dialog = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault(w => !windows.Contains(w));
        if (dialog?.buttonAAction == null)
            Log.Error("[LivingWorld] ui tour: invite-desc: no confirmation dialog opened");
        else
            Log.Message($"[LivingWorld:ui] invite-desc: confirmation open for {parent.LabelShort} of {town.Settlement.Label}");
    }

    // ---- relations-click: the click line paints on hover, then a real mouse click on a cell opens the row's card. ----

    [HarmonyPatch]
    private static class UxRelationsRecorder
    {
        internal static bool armed;
        /// <summary>Each drawn tip's text and the centre of its region on screen, y up as the input system takes it.</summary>
        internal static readonly Dictionary<string, Vector2> tips = new();

        [HarmonyPostfix, HarmonyPatch(typeof(TooltipHandler), nameof(TooltipHandler.TipRegion), typeof(Rect), typeof(TipSignal))]
        private static void Tip(Rect rect, TipSignal tip)
        {
            if (armed && Event.current.type == EventType.Repaint && tip.text != null)
            {
                Vector2 at = GUIUtility.GUIToScreenPoint(rect.center);
                tips[tip.text] = new Vector2(at.x, Screen.height - at.y);
            }
        }
    }

    private static float relationsArmedAt;
    private static int relationsPhase, relationsFrame;
    private static Vector2 relationsPoint;
    private static Faction relationsRow;

    private static void RelationsClickShot()
    {
        CleanUpInvite(); // its confirmation would take the click
        CloseDialogs();
        Find.WindowStack.TryRemove(typeof(Dialog_Diplomacy), doCloseSound: false);
        Find.WindowStack.TryRemove(typeof(Dialog_FactionProfile), doCloseSound: false);
        MainButtonDef chronicle = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
        MainTabWindow_Chronicle window = (MainTabWindow_Chronicle)chronicle.TabWindow;
        int index = PageIndex(window, typeof(Page_Relations));
        UxRelationsRecorder.tips.Clear();
        UxRelationsRecorder.armed = true;
        relationsArmedAt = Time.realtimeSinceStartup;
        relationsPhase = 0;
        relationsFrame = Time.frameCount;
        relationsRow = null;
        DeclareTourStepGrace(300f, "a relation cell drawn, then two mouse clicks");
        Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
        window.SelectPage(index);
        nextFrame = RelationsClickPhase;
    }

    private static void RelationsClickPhase()
    {
        nextFrame = RelationsClickPhase;
        Dialog_FactionProfile card = Find.WindowStack.WindowOfType<Dialog_FactionProfile>();
        // Both limits: a software renderer draws one frame in five seconds.
        if (Time.realtimeSinceStartup - relationsArmedAt > 30f && Time.frameCount - relationsFrame > 30)
        {
            UxRelationsRecorder.armed = false;
            throw new TimeoutException($"relations-click step: phase {relationsPhase}, {UxRelationsRecorder.tips.Count} tips drawn, the click on {relationsRow?.Name ?? "no cell"} at {relationsPoint} "
                + $"opened no card; mouse {Input.mousePosition}, hot control {GUIUtility.hotControl}, GUI enabled {GUI.enabled}, windows {string.Join(", ", Find.WindowStack.Windows.Select(w => w.GetType().Name))}");
        }
        if (pendingClick != null || Time.frameCount - relationsFrame < 2) return; // every input gets its own drawn frames
        switch (relationsPhase)
        {
            case 0: // the player's own row: a cell without the click line
            {
                string own = Faction.OfPlayer.Name + " → ";
                string line = UxRelationsRecorder.tips.Keys.FirstOrDefault(t => t.StartsWith(own, StringComparison.Ordinal));
                if (line == null) return;
                relationsPoint = UxRelationsRecorder.tips[line];
                break;
            }
            case 3:
            {
                if (card != null) throw new InvalidOperationException("relations-click step: the player's own row opened a card");
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                {
                    string click = "LW_Tab_Relations_ClickTip".Translate(f.Name.Named("FACTION")).Resolve();
                    string line = UxRelationsRecorder.tips.Keys.FirstOrDefault(t => t.Contains(click));
                    if (line == null) continue;
                    relationsRow = f;
                    relationsPoint = UxRelationsRecorder.tips[line];
                    break;
                }
                if (relationsRow == null) throw new InvalidOperationException("relations-click step: no drawn cell carries the click line");
                break;
            }
            case 1: case 4: UnityEngine.InputSystem.InputSystem.QueueMouseMove(relationsPoint); break;
            case 2: case 5: QueueClick(relationsPoint); break;
            default:
                if (card == null) return;
                UxRelationsRecorder.armed = false;
                if (card.Subject != relationsRow) throw new InvalidOperationException($"relations-click step: the card of {card.Subject?.Name} opened, the click line named {relationsRow.Name}");
                Log.Message($"[LivingWorld:ui] relations-click: a mouse click opened {relationsRow.Name}'s card; the player's row opened nothing");
                nextFrame = null;
                return;
        }
        relationsPhase++;
        relationsFrame = Time.frameCount;
    }

    // ---- town-tab-tips: the market group open, the price-factor tip painted over the ×factor rows. ----

    private static int townTabTipsWait;

    private static void TownTabTipsShot()
    {
        if (!AutoTest.BridgeFiredForTour) { nextFrame = TownTabTipsShot; return; }
        CloseDialogs();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Map home = Find.AnyPlayerHomeMap;
        Settlement town = comp?.activeSettlements.Where(t => t.Active)
            .OrderBy(t => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Settlement.Tile))
            .FirstOrDefault()?.Settlement;
        if (town == null) { Log.Message("[LivingWorld:ui] town-tab-tips: no active town, step skipped"); return; }
        Find.WorldSelector.ClearSelection();
        CameraJumper.TryShowWorld();
        CameraJumper.TryJumpAndSelect(town);
        Log.Message($"[LivingWorld:ui] town-tab-tips: {town.LabelCap}");
        nextFrame = () =>
        {
            Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            WITab_SettlementLife tab = (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
            tab.marketGroupOpen = true;
            tab.historyGroupOpen = false;
            tab.TradeTourScroll = Vector2.zero;
            tooltipContains = "LW_Glossary_Tip_PriceFactor".Translate().Resolve();
            tooltipTip = null;
            tooltipHovered = tooltipPainted = tooltipRegistered = 0;
            tooltipArmedAt = Time.realtimeSinceStartup;
            townTabTipsWait = 0;
            nextFrame = TownTabTipsPhase;
        };
    }

    private static void TownTabTipsPhase()
    {
        if (tooltipPainted != 0) { nextFrame = null; return; }
        if (++townTabTipsWait < 600) { nextFrame = TownTabTipsPhase; return; }
        Log.Message("[LivingWorld:ui] town-tab-tips: the price-factor tip never painted, step skipped");
        nextFrame = null;
    }

    // ---- radio-tip: the strip tip painted over the first faction's radio button. ----

    private static float radioTipArmedAt, radioTipPaintedAt;

    [HarmonyPatch]
    private static class UxRadioTipRecorder
    {
        internal static bool armed;
        internal static string stripText;
        internal static readonly HashSet<string> awaited = new();

        [HarmonyPostfix, HarmonyPatch(typeof(TooltipHandler), nameof(TooltipHandler.TipRegion), typeof(Rect), typeof(TipSignal))]
        private static void Tip(Rect rect, TipSignal tip)
        {
            if (!armed || stripText != null || tip.text == null) return;
            if (awaited.Contains(tip.text)) stripText = tip.text;
        }
    }

    private static void RadioTipShot()
    {
        if (!AutoTest.BridgeFiredForTour) { nextFrame = RadioTipShot; return; }
        Find.WindowStack.TryRemove(typeof(Dialog_Diplomacy), doCloseSound: false);
        MainButtonDef chronicle = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
        MainTabWindow_Chronicle window = (MainTabWindow_Chronicle)chronicle.TabWindow;
        int index = PageIndex(window, typeof(Page_Factions));
        UxRadioTipRecorder.armed = true;
        UxRadioTipRecorder.stripText = null;
        UxRadioTipRecorder.awaited.Clear();
        foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            if (f.Name != null) UxRadioTipRecorder.awaited.Add("LW_Radio_StripTip".Translate(f.Name.Named("FACTION")).Resolve());
        // An earlier step can leave the page scrolled, with the first row's strip above the view.
        ChroniclePage factions = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[index];
        Traverse.Create(factions).Field("scroll").SetValue(Vector2.zero);
        tooltipContains = null;
        Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
        window.SelectPage(index);
        radioTipArmedAt = Time.realtimeSinceStartup;
        nextFrame = RadioTipScrollPhase;
    }

    private static void RadioTipScrollPhase()
    {
        if (UxRadioTipRecorder.stripText == null)
        {
            tourPendingReason = $"no drawn Factions row carried the radio strip tip, such as '{UxRadioTipRecorder.awaited.FirstOrDefault()}'";
            if (Time.realtimeSinceStartup - radioTipArmedAt < 240f)
            {
                if ((Time.frameCount & 15) == 0)
                {
                    MainButtonDef retry = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
                    Find.MainTabsRoot.SetCurrentTab(retry, playSound: false);
                    ((MainTabWindow_Chronicle)retry.TabWindow).SelectPage(PageIndex((MainTabWindow_Chronicle)retry.TabWindow, typeof(Page_Factions)));
                }
                nextFrame = RadioTipScrollPhase;
                return;
            }
            UxRadioTipRecorder.armed = false;
            Log.Message("[LivingWorld:ui] radio-tip: no drawn row carried the strip tip in 240 s, step skipped");
            nextFrame = null;
            return;
        }
        UxRadioTipRecorder.armed = false;
        Log.Message($"[LivingWorld:ui] radio-tip: strip tip '{UxRadioTipRecorder.stripText}'");
        tooltipTip = UxRadioTipRecorder.stripText;
        tooltipContains = null;
        tooltipHovered = tooltipPainted = tooltipRegistered = 0;
        tooltipArmedAt = Time.realtimeSinceStartup;
        radioTipPaintedAt = float.MaxValue;
        radioTipArmedAt = Time.realtimeSinceStartup;
        nextFrame = RadioTipPhase;
    }

    private static void RadioTipPhase()
    {
        if (tooltipPainted != 0) { nextFrame = null; return; }
        if (tooltipHovered == 0)
        {
            tourPendingReason = $"the radio strip tip '{UxRadioTipRecorder.stripText}' never registered on a drawn row";
            if (Time.realtimeSinceStartup - radioTipArmedAt < 30f) { nextFrame = RadioTipPhase; return; }
            Log.Message("[LivingWorld:ui] radio-tip: the strip tip never registered on a drawn row, step skipped");
            nextFrame = null;
            return;
        }
        if (radioTipPaintedAt == float.MaxValue) radioTipPaintedAt = Time.realtimeSinceStartup;
        tourPendingReason = $"the radio strip tip registered {tooltipRegistered}x and was hovered {tooltipHovered}x but never painted";
        if (Time.realtimeSinceStartup - radioTipPaintedAt < 60f) { nextFrame = RadioTipPhase; return; }
        Log.Message("[LivingWorld:ui] radio-tip: the strip tip registered but never painted a bubble; shot without it");
        nextFrame = null;
    }

    // ---- distance-tip: the settlements table scrolled to a dash row, its tip painted. ----

    private static float distanceTipArmedAt, distanceTipPaintedAt;

    private static void DistanceTipShot()
    {
        Find.WindowStack.TryRemove(typeof(Dialog_Diplomacy), doCloseSound: false);
        Map home = Neighbourhood.Home;
        var rows = new List<CompSettlementLife>(ChroniclePage.LiveSettlements());
        rows.SortBy(s => s.population);
        rows.Reverse();
        int dash = rows.FindIndex(s => float.IsInfinity(Page_Settlements.Distance(home, s.Settlement)));
        if (dash < 0)
        {
            Log.Message("[LivingWorld:ui] distance-tip: no settlement beyond the colony's layer, step skipped");
            return;
        }
        MainButtonDef chronicle = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
        MainTabWindow_Chronicle window = (MainTabWindow_Chronicle)chronicle.TabWindow;
        int index = PageIndex(window, typeof(Page_Settlements));
        ChroniclePage page = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[index];
        Traverse.Create(page).Field("scroll").SetValue(new Vector2(0f, Mathf.Max(0f, dash * 24f - 100f)));
        window.windowRect = new Rect(40f, 40f, 1200f, 640f);
        tooltipContains = "LW_Col_DistanceTip".Translate().Resolve();
        tooltipTip = null;
        tooltipHovered = tooltipPainted = tooltipRegistered = 0;
        tooltipArmedAt = Time.realtimeSinceStartup;
        Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
        window.SelectPage(index);
        distanceTipArmedAt = Time.realtimeSinceStartup;
        distanceTipPaintedAt = float.MaxValue;
        nextFrame = DistanceTipPhase;
    }

    private static void DistanceTipPhase()
    {
        if (tooltipPainted != 0) { nextFrame = null; return; }
        if (tooltipHovered == 0)
        {
            if (Time.realtimeSinceStartup - distanceTipArmedAt < 30f) { nextFrame = DistanceTipPhase; return; }
            Log.Message("[LivingWorld:ui] distance-tip: the dash tip never registered on a drawn row, step skipped");
            nextFrame = null;
            return;
        }
        if (distanceTipPaintedAt == float.MaxValue) distanceTipPaintedAt = Time.realtimeSinceStartup;
        if (Time.realtimeSinceStartup - distanceTipPaintedAt < 60f) { nextFrame = DistanceTipPhase; return; }
        Log.Message("[LivingWorld:ui] distance-tip: the dash tip registered but never painted a bubble; shot without it");
        nextFrame = null;
    }
}