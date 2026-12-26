using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using Verse;
using static LivingWorld.Testing.MovementChecks;

namespace LivingWorld.Testing
{
    /// <summary>Overlay UX prototype: disabled rows keep their reason on the tooltip; the button glyph follows the mode.</summary>
    public static partial class UiTour
    {
        static partial void AddOverlayMenuSteps(List<(string, Action)> steps);

        static partial void AddOverlayMenuSteps(List<(string, Action)> steps)
        {
            steps.Add(("overlay-ux-button-borders", () => OverlayUxButton(WorldOverlayMode.Borders)));
            steps.Add(("overlay-ux-button-trade", () => OverlayUxButton(WorldOverlayMode.Trade)));
            steps.Add(("overlay-ux", OverlayUxMenu));
        }

        private static int overlayUxWarmup, overlayUxSpinFrames, overlayUxHoverFrames, overlayUxTipFrames;
        private static bool savedBorders, savedEconomy, settingsStored;
        private static WorldOverlayMode savedMode;
        private static string overlayUxMenuReason;

        /// <summary>True while the world view is not ready yet; the settings the menu step restores are stored once, here.</summary>
        private static bool OverlayUxNotReady()
        {
            CloseDialogs();
            CameraJumper.TryShowWorld();
            // The world map regenerates its layers behind a "Generating planet.." event; hold until it clears so the picture is the map.
            if (overlayUxWarmup++ < 4 || LongEventHandler.AnyEventNowOrWaiting) return true;
            overlayUxWarmup = 0;
            if (!settingsStored)
            {
                LivingWorldSettings stored = LivingWorldMod.Stored;
                savedBorders = stored.borders;
                savedEconomy = stored.simulateEconomy;
                savedMode = stored.overlayMode;
                settingsStored = true;
                OverlayUxCapture.Reset();
            }
            return false;
        }

        /// <summary>Which save this run loaded and at which tick, for the shot provenance.</summary>
        private static string OverlayUxProvenance() => $"tick={Find.TickManager.TicksGame} save={AutoTest.LoadSaveName ?? "(new game)"}";

        /// <summary>Waits for the real button postfix to draw the mode's glyph, verifies it is that mode's own, then ends the step over the world view.</summary>
        private static void OverlayUxButton(WorldOverlayMode mode)
        {
            if (OverlayUxNotReady()) { nextFrame = () => OverlayUxButton(mode); return; }
            if (!OverlayUxCapture.drawnIcons.TryGetValue(mode, out Texture2D drawn))
            {
                if (overlayUxSpinFrames == 0) WorldOverlay.SetMode(mode);
                if (++overlayUxSpinFrames > 240)
                    throw new InvalidOperationException($"overlay-button-icon: the world-view button never drew a glyph for {mode}");
                nextFrame = () => OverlayUxButton(mode);
                return;
            }
            overlayUxSpinFrames = 0;
            Require(drawn != BaseContent.BadTex && drawn == WorldOverlay.GlyphFor(mode),
                $"overlay-button-icon: the button drew '{drawn.name}' for {mode} instead of its own glyph");
            if (mode == WorldOverlayMode.Trade)
            {
                Require(WorldOverlay.GlyphFor(WorldOverlayMode.Borders) != drawn,
                    "overlay-button-icon: Borders and Trade share one glyph, the button cannot show the active mode");
                if (OverlayUxCapture.drawnIcons.TryGetValue(WorldOverlayMode.Borders, out Texture2D borders))
                    Require(!ReferenceEquals(borders, drawn), "overlay-button-icon: the button drew the same texture for both modes");
            }
            Log.Message($"[LivingWorld:ui] overlay-button-icon: {mode} drew '{drawn.name}' through the real button postfix ({OverlayUxProvenance()})");
        }

        /// <summary>Opens the menu over the colony with both switches off and hovers a disabled row until its reason is raised.</summary>
        private static void OverlayUxMenu()
        {
            if (OverlayUxNotReady()) { nextFrame = OverlayUxMenu; return; }
            LivingWorldSettings stored = LivingWorldMod.Stored;
            stored.borders = false;
            stored.simulateEconomy = false;
            CameraJumper.TryHideWorld();
            List<FloatMenuOption> options = WorldOverlay.MenuOptions();
            List<WorldOverlay.MenuEntry> entries = WorldOverlay.MenuEntries();
            Require(options.Count == entries.Count, $"overlay-menu-reasons: {options.Count} options for {entries.Count} entries");
            int disabled = 0, ticked = entries.FindIndex(e => e.ticked);
            for (int i = 0; i < entries.Count; i++)
            {
                if (!entries[i].Disabled) continue;
                disabled++;
                Require(!options[i].Label.Contains("("), $"overlay-menu-reasons: disabled label '{options[i].Label}' still carries the reason in parentheses");
                Require(options[i].tooltip.HasValue && options[i].tooltip.Value.text == entries[i].tooltip,
                    $"overlay-menu-reasons: disabled '{options[i].Label}' carries no reason on its tooltip");
            }
            Require(disabled >= 2, $"overlay-menu-reasons: expected several disabled modes with both switches off, found {disabled}");
            Require(ticked >= 0 && entries[ticked].Disabled && options[ticked].tooltip.HasValue,
                "overlay-menu-reasons: the current mode row is not a disabled row carrying a tooltip (the ticked menu branch)");
            int hover = entries.FindIndex(e => e.Disabled && e.tooltip == WorldOverlay.CannotUse(WorldOverlayMode.Trade));
            Require(hover >= 0, "overlay-menu-reasons: the trade row is not disabled with the economy off");
            overlayUxMenuReason = entries[hover].tooltip;
            OverlayUxCapture.Arm(overlayUxMenuReason);
            Find.WindowStack.Add(new FloatMenu(options) { vanishIfMouseDistant = false });
            Log.Message($"[LivingWorld:ui] overlay-menu-reasons: menu open, {disabled} disabled rows carry their reason on the tooltip; hovering '{options[hover].Label}' ({OverlayUxProvenance()})");
            nextFrame = OverlayUxHover;
        }

        private static void OverlayUxHover()
        {
            if (!OverlayUxCapture.menuRaised)
            {
                if (++overlayUxHoverFrames > 240)
                    throw new InvalidOperationException("overlay-menu-reasons: the menu never registered the reason's tooltip region");
                nextFrame = OverlayUxHover;
                return;
            }
            if (!OverlayUxCapture.moved)
            {
                InputSystem.QueueMouseMove(OverlayUxCapture.menuPoint);
                OverlayUxCapture.moved = true;
            }
            if (!OverlayUxCapture.tipDrawn)
            {
                if (++overlayUxTipFrames > 600)
                    throw new InvalidOperationException($"overlay-menu-reasons: hovering never raised '{overlayUxMenuReason}'");
                nextFrame = OverlayUxHover;
                return;
            }
            Log.Message($"[LivingWorld:ui] overlay-menu-reasons: hovering the row raised the tooltip '{overlayUxMenuReason}', left open for the shot ({OverlayUxProvenance()})");
            LivingWorldSettings stored = LivingWorldMod.Stored;
            stored.borders = savedBorders;
            stored.simulateEconomy = savedEconomy;
            stored.overlayMode = savedMode;
            LoadedModManager.GetMod<LivingWorldMod>().WriteSettings();
        }

        /// <summary>What the real button postfix draws per mode and when the armed menu tooltip is raised, for the steps above.</summary>
        [HarmonyPatch]
        private static class OverlayUxCapture
        {
            private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            public static readonly Dictionary<WorldOverlayMode, Texture2D> drawnIcons = new Dictionary<WorldOverlayMode, Texture2D>();
            public static bool menuArmed, menuRaised, moved, tipDrawn;
            public static string menuReason;
            public static Vector2 menuPoint;

            internal static void Reset()
            {
                drawnIcons.Clear();
                menuArmed = menuRaised = moved = tipDrawn = false;
                menuReason = null;
            }

            internal static void Arm(string reason)
            {
                menuArmed = true;
                menuRaised = moved = tipDrawn = false;
                menuReason = reason;
            }

            [HarmonyPostfix, HarmonyPatch(typeof(WidgetRow), nameof(WidgetRow.ButtonIcon))]
            private static void ButtonIcon(Texture2D tex, string tooltip)
            {
                LivingWorldSettings stored = LivingWorldMod.Stored;
                if (stored == null || tooltip == null) return;
                WorldOverlayMode mode = stored.overlayMode;
                if (tooltip != WorldOverlay.ModeTooltip(mode, mode == WorldOverlayMode.Shortage ? WorldOverlay.ShortageCommodity : null)) return;
                drawnIcons[mode] = tex;
            }

            [HarmonyPostfix, HarmonyPatch(typeof(TooltipHandler), nameof(TooltipHandler.TipRegion), typeof(Rect), typeof(TipSignal))]
            private static void TipRegion(Rect rect, TipSignal tip)
            {
                if (!menuArmed || menuRaised || tip.text != menuReason || Event.current.type != EventType.Repaint) return;
                Vector2 at = GUIUtility.GUIToScreenPoint(rect.center);
                menuPoint = new Vector2(at.x, Screen.height - at.y);
                menuRaised = true;
            }

            [HarmonyPostfix, HarmonyPatch(typeof(ActiveTip), "DrawInner")]
            private static void Drawn(Rect bgRect, string label)
            {
                if (menuArmed && label == menuReason) tipDrawn = true;
            }
        }
    }
}