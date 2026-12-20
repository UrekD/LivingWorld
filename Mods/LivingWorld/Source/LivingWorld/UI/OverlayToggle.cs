using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The world view's button row gets the world overlay button (the mode is saved in the mod's settings). A click opens a menu of the modes
    /// plus Map detail (<see cref="WorldOverlay.WorldMapMenuOptions"/>); the tooltip names the mode showing, and the button is lit while any mode but Off does.
    /// </summary>
    [HarmonyPatch(typeof(PlaySettings), nameof(PlaySettings.DoPlaySettingsGlobalControls))]
    public static class Patch_PlaySettings_OverlayButton
    {
        private static readonly Color OnBackground = new Color(1f, 1f, 1f, 0.25f);
        private static Texture2D icon;
        private static Texture2D marksIcon;
        private static readonly Dictionary<(RelationMarkStyle, string), string> ToggleTips = new();

        public static void Postfix(WidgetRow row, bool worldView)
        {
            if (!worldView || Current.ProgramState != ProgramState.Playing) return;
            DrawRelationMarksButton(row);
            if (!WorldOverlay.ButtonVisible) return;
            LivingWorldSettings stored = LivingWorldMod.Stored; // not Settings: that may be the shared all-off set
            WorldOverlayMode mode = stored.overlayMode;
            icon ??= ContentFinder<Texture2D>.Get("LivingWorld/UI/Borders", reportFailure: true) ?? BaseContent.BadTex;
            string tip = WorldOverlay.ModeTooltip(mode, mode == WorldOverlayMode.Shortage ? WorldOverlay.ShortageCommodity : null);
            Color? on = mode != WorldOverlayMode.Off ? OnBackground : (Color?)null; // the button shows that an overlay is on, not only its tooltip
            if (row.ButtonIcon(icon, tip, backgroundColor: on)) Find.WindowStack.Add(new FloatMenu(WorldOverlay.WorldMapMenuOptions()));
        }

        /// <summary>
        /// v0.5 relation markers: a one-click toggle beside the overlay picker. It cycles Off &lt;-&gt; the last style
        /// (<see cref="LivingWorldSettings.ToggleRelationMarks"/>) and edits the same stored setting as the settings
        /// row; a click saves at once through WriteSettings (review N5: every other world-map control does, and
        /// RimWorld persists mod settings only when the settings dialog closes). The button shows and answers to
        /// <see cref="RelationMarks.Style"/>'s gate, so in a prepared or component-less save it goes dark and stops
        /// responding. It is drawn before the overlay picker's visibility guard, so it works in orbit too.
        /// </summary>
        private static void DrawRelationMarksButton(WidgetRow row)
        {
            if (LivingWorldMod.Stored == null) return;
            marksIcon ??= ContentFinder<Texture2D>.Get("LivingWorld/UI/RelationMarksButton", reportFailure: true) ?? BaseContent.BadTex;
            RelationMarkStyle style = RelationMarks.Style; // the gate, not the raw stored value (N12)
            string tip = MarksToggleTooltip(style);
            Color? on = style != RelationMarkStyle.Off ? OnBackground : (Color?)null;
            if (row.ButtonIcon(marksIcon, tip, backgroundColor: on)) ClickMarksButton();
        }

        /// <summary>What a click on the marks button does: toggles the stored style and saves it at once (review N5).
        /// Does nothing where the gate forces the button off (review N12). Internal so the checks drive the very
        /// path the button does.</summary>
        internal static bool ClickMarksButton()
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            if (stored == null || !RelationMarks.Live) return false;
            stored.ToggleRelationMarks();
            LoadedModManager.GetMod<LivingWorldMod>().WriteSettings();
            return true;
        }

        /// <summary>The toggle tooltip, cached per (style, language): the button draws on every GUI event and used to
        /// rebuild about three strings each time (review N11).</summary>
        private static string MarksToggleTooltip(RelationMarkStyle style)
        {
            string language = LanguageDatabase.activeLanguage?.folderName ?? "";
            if (ToggleTips.TryGetValue((style, language), out string tip)) return tip;
            tip = "LW_RelationMarks_Toggle".Translate(("LW_RelationMarks_" + style).Translate().Resolve()).Resolve();
            ToggleTips[(style, language)] = tip;
            return tip;
        }
    }
}
