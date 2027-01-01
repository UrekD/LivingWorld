using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using UnityEngine.InputSystem;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    static partial void AddGlossaryTourSteps()
    {
        steps.Add(("glossary", ShowGlossary));
        steps.Add(("diplomacy-tooltip", ShowDiplomacyTooltip));
        steps.Add(("diplomacy-strength", ShowDiplomacyStrengthTooltip));
        steps.Add(("relations-tooltip", ShowRelationsTooltip));
    }

    // The settings window's Glossary button, clicked through the real widget path; the shot shows the glossary over the settings.
    private static void ShowGlossary()
    {
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        CameraJumper.TryHideWorld();
        Find.WindowStack.TryRemove(typeof(Dialog_Glossary), doCloseSound: false);
        Find.WindowStack.Add(new Dialog_ModSettings(LoadedModManager.GetMod<LivingWorldMod>()));
        nextFrame = ClickGlossaryButton;
    }

    private static void ClickGlossaryButton()
    {
        Dialog_ModSettings dialog = Find.WindowStack.WindowOfType<Dialog_ModSettings>();
        if (dialog == null) throw new InvalidOperationException("glossary step: the settings window is not open");
        dialog.windowRect = new Rect(0f, 0f, 620f, 640f);
        var saved = (Event.current, Find.WindowStack.currentlyDrawnWindow);
        using var spy = new ProfileGuiSpy();
        try
        {
            Find.WindowStack.currentlyDrawnWindow = dialog;
            spy.Render(() => dialog.DoWindowContents(dialog.windowRect.ContractedBy(Window.StandardMargin).AtZero()));
        }
        finally { (Event.current, Find.WindowStack.currentlyDrawnWindow) = saved; }
        Rect? rect = spy.ButtonOnly("LW_Settings_Glossary".Translate().Resolve());
        if (rect == null) throw new InvalidOperationException("glossary step: the settings window drew no Glossary button");
        try
        {
            Find.WindowStack.currentlyDrawnWindow = dialog;
            spy.ClickAt(rect.Value, () => dialog.DoWindowContents(dialog.windowRect.ContractedBy(Window.StandardMargin).AtZero()));
        }
        finally { (Event.current, Find.WindowStack.currentlyDrawnWindow) = saved; }
        Vector2 mouse = UI.MousePositionOnUIInverted;
        string state = $"button {rect.Value}, real mouse {mouse} on {Find.WindowStack.GetWindowAt(mouse)?.GetType().Name ?? "no window"}, " +
            $"host reports it over a window: {UnityStubs.Gui.GuiBackend.Current?.InlineControlsObscured}, UI scale {Prefs.UIScale}";
        int opened = Find.WindowStack.Windows.OfType<Dialog_Glossary>().Count();
        if (opened != 1)
            throw new InvalidOperationException($"glossary step: the Glossary button opened {opened} glossary windows, expected 1; {state}, " +
                $"windows: {string.Join(", ", Find.WindowStack.Windows.Select(w => w.GetType().Name))}");
        Log.Message($"[LivingWorld:ui] glossary: the settings button opened the glossary window; {state}");
    }

    // Hover machinery for the tooltip steps: arm the strings, queue the real mouse over the matching region, and let
    // the host's tooltip delay and drawing run; a hook disarms after the first paint.
    internal static string tooltipTip, tooltipContains;
    internal static int tooltipHovered, tooltipPainted, tooltipRegistered;
    private static bool tooltipLocked;
    private static string tooltipHeld; // stays on the screen after its first paint, until the page is closed
    private static string tooltipPointer, tooltipOther; // where the mouse was at the last draw, and what was painted instead
    private const float TooltipWaitSeconds = 30f;
    private static float tooltipArmedAt;

    private static void AwaitTooltip()
    {
        if (tooltipPainted != 0) { nextFrame = null; return; }
        if (tooltipRegistered == 0) tourPendingReason = $"no drawn cell carried the awaited tip '{tooltipContains ?? tooltipTip}'";
        else tourPendingReason = $"the awaited tip registered {tooltipRegistered}x and was hovered {tooltipHovered}x but never painted; {tooltipPointer}; painted instead: {tooltipOther ?? "nothing"}";
        if (Time.realtimeSinceStartup - tooltipArmedAt < TooltipWaitSeconds) { nextFrame = AwaitTooltip; return; }
        throw new TimeoutException($"tooltip: {tourPendingReason} (somebody at the mouse or another window in front does this too)");
    }

    private static void CloseGlossaryWindows()
    {
        Find.WindowStack.TryRemove(typeof(Dialog_Glossary), doCloseSound: false);
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), doCloseSound: false);
    }

    private static void ShowDiplomacyTooltip()
    {
        CloseGlossaryWindows();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.WindowStack.TryRemove(typeof(Dialog_Diplomacy), doCloseSound: false);
        Find.WorldSelector.ClearSelection();
        Faction f = Find.FactionManager.AllFactionsListForReading
            .FirstOrDefault(x => PlayerDiplomacy.CannotSend(x) == null && x.HostileTo(Faction.OfPlayer))
            ?? Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => PlayerDiplomacy.CannotSend(x) == null);
        if (f == null) throw new InvalidOperationException("diplomacy-tooltip step: no faction to talk to");
        Find.WindowStack.Add(new Dialog_Diplomacy(f));
        Dialog_Diplomacy dialog = Find.WindowStack.Windows.OfType<Dialog_Diplomacy>().Last();
        if (Traverse.Create(dialog).Field("intro").GetValue<string>() == null)
            throw new InvalidOperationException($"diplomacy-tooltip step: {f.Name} has no envoy route, so no goodwill line to hover");
        tooltipTip = "LW_Glossary_Tip_Goodwill".Translate().Resolve();
        tooltipContains = null;
        tooltipHovered = tooltipPainted = tooltipRegistered = 0;
        tooltipArmedAt = Time.realtimeSinceStartup;
        nextFrame = AwaitTooltip;
    }

    private static void ShowRelationsTooltip()
    {
        CloseGlossaryWindows(); // they would lie over the table, and a covered cell shows no tooltip
        Find.WindowStack.TryRemove(typeof(Dialog_Diplomacy), doCloseSound: false);
        MainButtonDef chronicle = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
        MainTabWindow_Chronicle window = (MainTabWindow_Chronicle)chronicle.TabWindow;
        System.Collections.Generic.List<ChroniclePage> pages = Traverse.Create(window).Field("pages").GetValue<System.Collections.Generic.List<ChroniclePage>>();
        int index = pages.FindIndex(p => p is Page_Relations);
        if (index < 0) throw new InvalidOperationException("relations-tooltip step: the chronicle has no Relations page");
        // As the cell shows it: filling in a text also capitalises its sentences, so the bare key can differ from the drawn line.
        string cell = "LW_Tab_Relations_Tip".Translate("A".Named("FROM"), "B".Named("TO"), "C".Named("RELATION"), "0".Named("GOODWILL"),
            "LW_Glossary_Tip_RelationsScale".Translate().Resolve().Named("SCALE")).Resolve();
        tooltipContains = cell.Substring(cell.IndexOf('\n') + 1);
        tooltipLocked = false;
        tooltipTip = null;
        tooltipHovered = tooltipPainted = tooltipRegistered = 0;
        tooltipArmedAt = Time.realtimeSinceStartup;
        Find.MainTabsRoot.SetCurrentTab(chronicle, playSound: false);
        window.SelectPage(index);
        nextFrame = AwaitTooltip;
    }

    // The strength tooltip rides on a hire row, so open a faction this world can really hire from.
    private static void ShowDiplomacyStrengthTooltip()
    {
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.WindowStack.TryRemove(typeof(Dialog_Diplomacy), doCloseSound: false);
        Find.WorldSelector.ClearSelection();
        Faction hirer = FindHirer();
        if (hirer == null) throw new InvalidOperationException("strength-tooltip step: no faction here can hire a war band");
        Find.WindowStack.Add(new Dialog_Diplomacy(hirer));
        tooltipTip = "LW_Glossary_Tip_Strength".Translate().Resolve();
        tooltipContains = null;
        tooltipHovered = tooltipPainted = tooltipRegistered = 0;
        tooltipArmedAt = Time.realtimeSinceStartup;
        nextFrame = AwaitTooltip;
    }

    // Mirrors the dialog's offer path so the step only opens a faction whose dialog lists a hire row.
    private static Faction FindHirer()
    {
        Map home = PlayerDiplomacy.DeskHome();
        if (home == null) { Log.Message("[LivingWorld:ui] strength-tooltip: no colony to hire from"); return null; }
        string why = null;
        foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
        {
            if (f == null || f.IsPlayer || f.defeated) continue;
            if (f.HostileTo(Faction.OfPlayer)) { why = f.Name + ": hostile to the colony"; continue; }
            string send = PlayerDiplomacy.CannotSend(f);
            if (send != null) { why = f.Name + ": " + send; continue; }
            FactionRelation relation = f.RelationWith(Faction.OfPlayer, allowNull: true);
            int? cap = PlayerDiplomacy.PreviewGoodwillCap(f);
            if (relation == null || !cap.HasValue) { why = f.Name + ": no goodwill cap"; continue; }
            foreach (HireOffer offer in HiredBands.Offers(f, Math.Min(cap.Value, relation.baseGoodwill), home, null))
                if (offer.source != null && offer.target != null)
                {
                    Log.Message($"[LivingWorld:ui] strength-tooltip: hiring from {f.Name} against {offer.enemy?.Name}");
                    return f;
                }
            why = f.Name + ": no offer with a source and target";
        }
        Log.Message($"[LivingWorld:ui] strength-tooltip: no hireable faction (last checked: {why})");
        return null;
    }

    [HarmonyPatch]
    private static class TooltipHoverHooks
    {
        private static bool Matches(string text)
        {
            string tip = tooltipTip;
            return tip != null ? text == tip : tooltipContains != null && text != null && text.Contains(tooltipContains);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(TooltipHandler), nameof(TooltipHandler.TipRegion), typeof(Rect), typeof(TipSignal))]
        private static void Hover(Rect rect, TipSignal tip)
        {
            if (Event.current.type != EventType.Repaint || tooltipTip == null && tooltipContains == null) return;
            string text = tip.text.NullOrEmpty() ? tip.textGetter?.Invoke() : tip.text;
            if (!Matches(text)) return;
            tooltipRegistered++;
            // Every cell of a table carries the awaited text: stay on the first one, or they drag the mouse to and fro and no tooltip delay ever ends.
            if (tooltipTip == null && !tooltipLocked)
            {
                tooltipLocked = true;
                tooltipContains = text.Split('\n')[0].Split('(')[0]; // without the goodwill, which may move meanwhile
                Log.Message($"[LivingWorld:ui] tooltip: hovering \"{tooltipContains}\"");
            }
            tooltipHovered++;
            bool over = Verse.Mouse.IsOver(rect);
            tooltipPointer = over ? "the mouse is on it" : OffRegion(rect);
            if (over) return;
            Vector2 at = GUIUtility.GUIToScreenPoint(rect.center);
            InputSystem.QueueMouseMove(new Vector2(at.x, Screen.height - at.y));
        }

        private static string OffRegion(Rect rect)
        {
            WindowStack windows = Find.WindowStack;
            Vector2 mouse = Event.current.mousePosition;
            return $"the mouse at {mouse} (input {Input.mousePosition}) is off {rect}: inside {rect.Contains(mouse)}, drawn by {windows.currentlyDrawnWindow?.GetType().Name ?? "no window"}, "
                + $"on top there {windows.GetWindowAt(UI.MousePosUIInvertedUseEventIfCan)?.GetType().Name ?? "no window"}, gets input {windows.CurrentWindowGetsInput}, "
                + $"scroll views {string.Join("/", Widgets.mouseOverScrollViewStack)}, windows {string.Join(" ", windows.Windows.Select(w => w.GetType().Name + w.windowRect))}";
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ActiveTip), "DrawInner")]
        private static void Painted(Rect bgRect, string label)
        {
            if (Event.current.type != EventType.Repaint || tooltipTip == null && tooltipContains == null) return;
            if (!Matches(label)) tooltipOther = label;
            if (tooltipHovered == 0 || !Matches(label)) return;
            if (++tooltipPainted != 1) return;
            var min = GUIUtility.GUIToScreenPoint(bgRect.min);
            var max = GUIUtility.GUIToScreenPoint(bgRect.max);
            Log.Message($"[LivingWorld:ui] tooltip {min} to {max} {label}");
            if (min.x < 0 || min.y < 0 || max.x > Screen.width || max.y > Screen.height
                || Text.CalcHeight(label, bgRect.width - 8f) > bgRect.height - 8f)
                nextFrame = () => throw new InvalidOperationException("tooltip does not fit on screen");
            else if (waitingForRepaint && tourPage == null) MarkReady(); // a page checks its texts first
            tooltipTip = tooltipContains = null;
            tooltipLocked = false;
        }
    }
}