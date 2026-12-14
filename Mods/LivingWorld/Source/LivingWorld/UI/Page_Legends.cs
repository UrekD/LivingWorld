using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The Legends page: a switch between the colony's legend (renown and deeds, the default) and the world's (<see cref="LegendView"/>: peoples, wars, places and ages).
    /// Buttons export the whole world's legends to a file and open the folder.
    /// </summary>
    public partial class Page_Legends : ChroniclePage
    {
        public override string Label => "LW_Tab_Legends".Translate();

        /// <summary>A page switch lands on the colony's list at the top; the switch, mode and filters stay, so a faction link and the way back keep the browse.</summary>
        public override void OnOpen() => scroll = Vector2.zero;

        /// <summary>The window opens: the switch, mode and filters are not saved, so they start over (and again for another save, see <see cref="Draw"/>).</summary>
        public override void OnWindowOpen() => ResetWorld();

        public override void Draw(Rect rect)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            ResetFor(comp);
            Text.Font = GameFont.Medium;
            int renown = Legends.Renown(comp), tier = Legends.Tier(renown);
            const float buttonW = 150f;
            float headW = rect.width - 2f * buttonW - 12f;
            Widgets.Label(new Rect(rect.x, rect.y, headW, 32f), "LW_Legends_Renown".Translate(Faction.OfPlayer.Name, renown, ("LW_Renown_" + tier).Translate()));
            if (tier > 0)
            {
                Rect hint = new Rect(rect.x, rect.y, headW, 32f);
                TooltipHandler.TipRegion(hint, "LW_Legends_RenownTip".Translate(Mathf.RoundToInt((Legends.RenownFactor(renown) - 1f) * 100f)));
            }
            Text.Font = GameFont.Small;
            var export = new Rect(rect.xMax - 2f * buttonW - 6f, rect.y, buttonW, 30f);
            if (Widgets.ButtonText(export, "LW_Legends_Export".Translate())) Export();
            TooltipHandler.TipRegion(export, "LW_Legends_ExportTip".Translate());
            var folder = new Rect(rect.xMax - buttonW, rect.y, buttonW, 30f);
            bool canOpen = LegendsExport.CanOpenFolder;
            if (Widgets.ButtonText(folder, (canOpen ? "LW_Legends_OpenFolder" : "LW_Legends_ShowFolder").Translate())) OpenFolder();
            TooltipHandler.TipRegion(folder, (canOpen ? "LW_Legends_OpenFolderTip" : "LW_Legends_ShowFolderTip").Translate(LegendsExport.FolderPath));
            DrawSwitch(new Rect(rect.x, rect.y + 36f, 2f * SwitchW + 4f, 28f));
            var outer = new Rect(rect.x, rect.y + 70f, rect.width, rect.height - 70f);
            if (pane == LegendsPane.World) DrawWorld(comp, outer);
            else DrawColony(comp, outer);
        }

        private const float SwitchW = 140f;

        private static void DrawSwitch(Rect rect)
        {
            for (int i = 0; i < 2; i++)
            {
                var pick = (LegendsPane)i;
                var button = new Rect(rect.x + i * (SwitchW + 4f), rect.y, SwitchW, rect.height);
                if (Widgets.ButtonText(button, ("LW_Legends_View_" + pick).Translate(), doMouseoverSound: false)) pane = pick;
                if (pane == pick) Widgets.DrawHighlightSelected(button);
            }
        }


        internal static bool TryShowDeedTown(LivingWorldComponent comp, ChronicleLog log, ChronicleEntry entry)
        {
            if (comp == null || comp != TraceContext.Live || log == null || comp.chronicle != log
                || Find.UIRoot is not UIRoot_Play { mainButtonsRoot.tabs: { } tabs } || Find.WindowStack == null
                || tabs.OpenTab?.tabWindowClass != typeof(MainTabWindow_Chronicle)
                || comp.world.UI?.selector is not WorldSelector selector || comp.world.UI.inspectPane == null
                || comp.world.renderer is not { } renderer || Find.WorldCameraDriver is not { } camera
                || WorldComponent_GravshipController.CutsceneInProgress)
                return false;

            Settlement town = DeedPlaces.ResolveLatestTown(comp, entry);
            if (town == null) return false;

            // CameraJumper's world transition plays TabOpen, which can advance the simulation RNG.
            using var random = Rand.Block(0);
            tabs.EscapeCurrentTab(playSound: false);
            if (!WorldRendererUtility.WorldSelected)
            {
                AmbientSoundManager.EnsureWorldAmbientSoundCreated();
                renderer.wantedMode = WorldRenderMode.Planet;
            }
            camera.JumpTo(town.Tile);
            selector.ClearSelection();
            selector.Select(town, playSound: false);
            return true;
        }

        /// <summary>
        /// Writes the legends (page and text) behind a "writing" screen, since a long chronicle takes a moment, and says where they went;
        /// a failure is a message, not an exception in the window.
        /// </summary>
        private static void Export()
        {
            LongEventHandler.QueueLongEvent(DoExport, "LW_Export_Writing", doAsynchronously: false, exceptionHandler: null);
        }

        private static void DoExport()
        {
            try
            {
                LegendsExport.Result r = LegendsExport.Export();
                Messages.Message("LW_Export_Done".Translate(Path.GetFileName(r.htmlPath), Path.GetFileName(r.textPath)), MessageTypeDefOf.TaskCompletion, historical: false);
                LWLog.Message($"legends written: {r.htmlPath}, {r.textPath} (gathered in {r.buildMs} ms, written in {r.writeMs} ms)");
            }
            catch (System.Exception e)
            {
                LWLog.Error("legends export: " + e);
                Messages.Message("LW_Export_Failed".Translate(e.Message), MessageTypeDefOf.RejectInput, historical: false);
            }
        }

        /// <summary>As vanilla's options dialog: the file browser on Windows, the folder's full path in a message box elsewhere.</summary>
        private static void OpenFolder()
        {
            try
            {
                if (LegendsExport.CanOpenFolder) LegendsExport.OpenFolder();
                else Find.WindowStack.Add(new Dialog_MessageBox(LegendsExport.FullFolderPath));
            }
            catch (System.Exception e)
            {
                LWLog.Error("legends folder: " + e);
                Messages.Message("LW_Export_Failed".Translate(e.Message), MessageTypeDefOf.RejectInput, historical: false);
            }
        }
    }
}
