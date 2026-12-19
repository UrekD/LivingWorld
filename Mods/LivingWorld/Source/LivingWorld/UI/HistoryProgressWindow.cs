using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The chunked world history's progress overlay: drawn by the mod (not the long-event spinner), covering the screen and
    /// absorbing input while the history runs. The year counter and the bar read the loop state WorldHistory exposes
    /// (ProgressDays/ProgressTotalDays, the same runDay/runYears the day loop advances); the title is the LW_HistoryProgress
    /// keyed string. Closed by WorldHistory when the history ends.
    /// </summary>
    public class HistoryProgressWindow : Window
    {
        public HistoryProgressWindow()
        {
            layer = WindowLayer.Super;
            absorbInputAroundWindow = true;
            doCloseX = false;
            doCloseButton = false;
            closeOnAccept = false;
            closeOnCancel = false;
            forcePause = true; // the engine's own hold on the clock: WindowStack.WindowsForcePause -> TickManager.ForcePaused,
            // which holds even where the CurTimeSpeed setter is refused at world start (review 04)
        }

        protected override void SetInitialSizeAndPosition()
        {
            windowRect = new Rect(0f, 0f, UI.screenWidth, UI.screenHeight);
        }

        public override void DoWindowContents(Rect inRect)
        {
            const float w = 640f, h = 170f;
            var panel = new Rect((inRect.width - w) / 2f, (inRect.height - h) / 2f, w, h);
            int totalYears = WorldHistory.ProgressTotalDays / GenDate.DaysPerYear;
            int year = System.Math.Min(WorldHistory.RunYear + 1, System.Math.Max(1, totalYears));
            Text.Font = GameFont.Medium;
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(new Rect(panel.x, panel.y + 24f, panel.width, 36f), "LW_HistoryProgress".Translate());
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(panel.x, panel.y + 64f, panel.width, 30f), "LW_HistoryProgressYear".Translate(year, totalYears));
            float percent = WorldHistory.ProgressTotalDays > 0
                ? (float)WorldHistory.ProgressDays / WorldHistory.ProgressTotalDays
                : 0f;
            Widgets.FillableBar(new Rect(panel.x + 48f, panel.y + 104f, panel.width - 96f, 24f), percent);
            Text.Anchor = TextAnchor.UpperLeft;
        }
    }
}
