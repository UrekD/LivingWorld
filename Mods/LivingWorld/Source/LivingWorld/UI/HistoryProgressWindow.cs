using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The chunked world history's progress overlay: drawn by the mod, covering the screen and absorbing input
    /// while the history runs; the year counter and the bar read the loop state WorldHistory exposes.</summary>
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
            // which holds even where the CurTimeSpeed setter is refused at world start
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
            string eta = EtaText();
            if (eta.Length > 0)
            {
                Widgets.Label(new Rect(panel.x, panel.y + 132f, panel.width, 26f), eta);
            }
            Text.Anchor = TextAnchor.UpperLeft;
        }

        /// <summary>The estimated-time-remaining line: the measured recent-window rate, never a fake bar; "" when off
        /// or nothing is left to estimate.</summary>
        internal static string EtaText()
        {
            if (!LivingWorldMod.Settings.historyEta) return "";
            if (WorldHistory.ProgressDays <= 0 || WorldHistory.ProgressDays >= WorldHistory.ProgressTotalDays) return "";
            if (WorldHistory.AlmostDone) return "LW_HistoryAlmostDone".Translate();
            long ms = WorldHistory.EstimateRemainingMs(out bool rough);
            string clock = $"{ms / 60000}:{ms / 1000 % 60:00}";
            return (rough ? "LW_HistoryEtaRough" : "LW_HistoryEta").Translate(clock);
        }
    }
}
