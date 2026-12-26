using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The pre-landing progress panel: keeps the evolving world map visible and clickable; Skip ends the wait.</summary>
    public class HistoryLapsePanel : Window
    {
        internal const float PanelWidth = 420f, PanelHeight = 190f;
        private const float EdgeMargin = 16f;
        // Bottom-right, clear of the main button bar and the site page's button strip, which has two rows on a narrow screen.
        private const float BottomGap = 144f;
        private const float SkipW = 104f, SkipH = 32f;

        public HistoryLapsePanel()
        {
            layer = WindowLayer.GameUI;
            absorbInputAroundWindow = false; // the map and the site page stay clickable through it
            forcePause = true; // the engine's hold on the clock where the startup pause is refused (as in HistoryProgressWindow)
            preventCameraMotion = false;
            doCloseX = false;
            doCloseButton = false;
            closeOnAccept = false;
            closeOnCancel = false;
            shadowAlpha = 0f; // see-through: the map behind is the point
        }

        internal static Rect PanelRect => new Rect(UI.screenWidth - PanelWidth - EdgeMargin, UI.screenHeight - PanelHeight - BottomGap, PanelWidth, PanelHeight);

        /// <summary>True once a real click hit the Skip button (the tour asserts the delivery).</summary>
        internal bool SkipHit { get; private set; }

        /// <summary>The Skip button's centre in the space the host feeds queued clicks: physical pixels, bottom-left
        /// origin (GlfwInputBridge.ToUnityMousePosition), GUI space scaled by Prefs.UIScale.</summary>
        internal Vector2 SkipScreenCenter { get; private set; }

        internal static Vector2 ToSkipScreen(Vector2 centerUi) =>
            new Vector2(centerUi.x * Prefs.UIScale, Screen.height - centerUi.y * Prefs.UIScale);

        protected override void SetInitialSizeAndPosition() => windowRect = PanelRect;

        public override void DoWindowContents(Rect inRect)
        {
            if (Current.ProgramState == ProgramState.Entry && Find.WindowStack.WindowOfType<Page>() == null)
                WorldHistory.ResetAbandoned(); // back at the main menu: no page is left to land from
            if (Current.Game == null || !WorldHistory.Running)
            {
                Close(false);
                return;
            }
            int totalYears = WorldHistory.ProgressTotalDays / GenDate.DaysPerYear;
            int year = System.Math.Min(WorldHistory.RunYear + 1, System.Math.Max(1, totalYears));
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(inRect.x + 12f, inRect.y + 10f, inRect.width - 24f, 30f), "LW_HistoryProgress".Translate());
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(inRect.x + 12f, inRect.y + 42f, inRect.width - 24f, 26f), "LW_HistoryProgressYear".Translate(year, totalYears));
            string eta = HistoryProgressWindow.EtaText();
            if (eta.Length > 0)
            {
                Widgets.Label(new Rect(inRect.x + 12f, inRect.y + 68f, inRect.width - 24f, 26f), eta);
            }
            float percent = WorldHistory.ProgressTotalDays > 0
                ? (float)WorldHistory.ProgressDays / WorldHistory.ProgressTotalDays
                : 0f;
            Widgets.FillableBar(new Rect(inRect.x + 12f, inRect.y + 98f, inRect.width - 24f, 22f), percent);
            Rect skipRect = new Rect(inRect.width - SkipW, inRect.height - SkipH, SkipW, SkipH); // zero-based inside the content
            SkipScreenCenter = ToSkipScreen(windowRect.ContractedBy(Margin).position + skipRect.center);
            if (Widgets.ButtonText(skipRect, "LW_HistorySkip".Translate()))
            {
                SkipHit = true;
                WorldHistory.RequestSkip();
            }
        }
    }
}