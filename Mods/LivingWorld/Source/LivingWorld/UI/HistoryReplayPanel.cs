using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The post-generation time-lapse replay on the world map: each step publishes the territory after its events and names
    /// the weightiest of them; Skip ends it at any time, leaving the site pick to the player.</summary>
    public class HistoryReplayPanel : Window
    {
        // Top right: a tile picked during the replay opens its pane and tabs down the whole left side.
        private const float PanelWidth = 470f, EdgeMargin = 16f, TopGap = 60f, BottomGap = 90f;
        private const float SkipW = 104f, SkipH = 32f;
        private const float TextX = 12f, TextY = 94f, TextGap = 8f;

        private readonly List<ChronicleEntry> events;
        private readonly int perStep;
        private readonly float stepS;
        private float nextAt;
        private bool sized;

        public HistoryReplayPanel(List<ChronicleEntry> events, HistoryTimeLapseMode mode)
        {
            this.events = events;
            layer = WindowLayer.GameUI;
            absorbInputAroundWindow = false; // the map and the site page stay clickable through it
            preventCameraMotion = false;
            doCloseX = false;
            doCloseButton = false;
            closeOnAccept = false;
            closeOnCancel = false;
            shadowAlpha = 0f;
            perStep = WorldHistory.ReplayEventsPerStep(events.Count);
            stepS = WorldHistory.ReplayStepSeconds(events.Count);
            nextAt = Time.realtimeSinceStartup + stepS;
            ModeLabel = mode == HistoryTimeLapseMode.Full ? "LW_HistoryReplayFull".Translate() : "LW_HistoryReplayLight".Translate();
        }

        internal string ModeLabel { get; }

        /// <summary>True once a real click hit the Skip button (the tour asserts the delivery).</summary>
        internal bool SkipHit { get; private set; }

        /// <summary>The Skip button's centre in the space the host feeds queued clicks (see
        /// <see cref="HistoryLapsePanel.ToSkipScreen"/>).</summary>
        internal Vector2 SkipScreenCenter { get; private set; }

        /// <summary>Test-only: the timer stands still, so that the tour can frame one step.</summary>
        internal static bool TestHold;

        /// <summary>The height the shown event's text needs and the height it has (the checks compare them).</summary>
        internal float TextNeeds { get; private set; }
        internal float TextHas { get; private set; }

        // Also after a change of the screen or the UI scale: the texts are measured anew.
        protected override void SetInitialSizeAndPosition()
        {
            sized = false;
            windowRect = new Rect(UI.screenWidth - PanelWidth - EdgeMargin, TopGap, PanelWidth, HeightFor(Text.LineHeightOf(GameFont.Small)));
        }

        private float HeightFor(float text) => System.Math.Min(TextY + text + TextGap + SkipH + 2f * Margin, UI.screenHeight - TopGap - BottomGap);

        /// <summary>The height of the longest text this replay will show, so that nothing is cut and Skip stays where it is.</summary>
        private float LongestText(float width)
        {
            float longest = Text.CalcHeight(events[0].text, width);
            for (int from = 1; from < events.Count; from += perStep)
            {
                int named = WorldHistory.ReplayHeadline(events, from, System.Math.Min(from + perStep, events.Count) - 1);
                longest = System.Math.Max(longest, Text.CalcHeight(events[named].text, width));
            }
            return longest;
        }

        public override void DoWindowContents(Rect inRect)
        {
            if (Find.WindowStack == null || Find.WindowStack.WindowOfType<Page_SelectStartingSite>() == null)
            {
                WorldHistory.ReplayStop(); // the player left the world map: the replay is over
                return;
            }
            if (!ReferenceEquals(WorldHistory.ReplayPanel, this))
            {
                Close(false); // its replay was forgotten with its world
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (now >= nextAt && !TestHold)
            {
                WorldHistory.ReplayStep(perStep);
                nextAt = now + stepS;
            }
            ChronicleEntry e = WorldHistory.ReplayShown;
            if (e == null) return; // that was the last step
            GameFont prevFont = Text.Font;
            bool prevWrap = Text.WordWrap;
            try
            {
                float textWidth = inRect.width - 2f * TextX;
                if (!sized)
                {
                    sized = true;
                    Text.Font = GameFont.Small;
                    Text.WordWrap = true;
                    windowRect.height = HeightFor(LongestText(textWidth));
                    return; // inRect is still the old size
                }
                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(inRect.x + 12f, inRect.y + 10f, inRect.width - 24f, 30f), "LW_HistoryReplay".Translate());
                Text.Font = GameFont.Small;
                Widgets.Label(new Rect(inRect.x + 12f, inRect.y + 42f, inRect.width - 24f, 24f),
                    "LW_HistoryReplayEvent".Translate(WorldHistory.ReplayCursor + 1, events.Count).Resolve() + "  ·  " + ModeLabel);
                Widgets.Label(new Rect(inRect.x + 12f, inRect.y + 68f, inRect.width - 24f, 24f),
                    "LW_HistoryProgressYear".Translate(WorldHistory.ReplayYearOf(e), WorldHistory.LastYearsUsed));
                Text.WordWrap = true;
                var textRect = new Rect(inRect.x + TextX, inRect.y + TextY, textWidth, inRect.height - TextY - TextGap - SkipH);
                TextNeeds = Text.CalcHeight(e.text, textWidth);
                TextHas = textRect.height;
                Widgets.Label(textRect, e.text);
                Text.WordWrap = false;
                Rect skipRect = new Rect(inRect.width - SkipW, inRect.height - SkipH, SkipW, SkipH); // zero-based inside the content
                SkipScreenCenter = HistoryLapsePanel.ToSkipScreen(windowRect.ContractedBy(Margin).position + skipRect.center);
                if (Widgets.ButtonText(skipRect, "LW_HistorySkip".Translate()))
                {
                    SkipHit = true;
                    WorldHistory.ReplayStop();
                }
            }
            finally
            {
                Text.Font = prevFont;
                Text.WordWrap = prevWrap; // Verse.Text.StartOfOnGUI errors on a WordWrap left false
            }
        }
    }
}
