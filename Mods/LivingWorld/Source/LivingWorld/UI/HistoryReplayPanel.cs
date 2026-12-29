using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The post-generation time-lapse replay on the world map: each step publishes the territory after its events and names
    /// the weightiest of them, for as long as its text takes to read. The player can step back and forward, which pauses it; Skip ends it
    /// at any time, leaving the site pick to the player.</summary>
    public class HistoryReplayPanel : Window
    {
        // Top right: a tile picked during the replay opens its pane and tabs down the whole left side.
        private const float MinPanelWidth = 470f, EdgeMargin = 16f, TopGap = 60f, BottomGap = 90f;
        private const float MinButtonW = 82f, ButtonPadding = 16f, ButtonGap = 6f, SkipH = 32f;
        private const float TextX = 12f, TextY = 94f, TextGap = 8f;

        private readonly List<ChronicleEntry> events;
        private readonly int perStep;
        private float nextAt;
        private int timed = -1; // the cursor nextAt was set for (-1: set it at the next draw)
        private bool sized;
        private float[] buttonWidths;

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
            perStep = WorldHistory.ReplayEventsPerStep(events, mode);
            ModeLabel = mode == HistoryTimeLapseMode.Full ? "LW_HistoryReplayFull".Translate() : "LW_HistoryReplayLight".Translate();
        }

        internal string ModeLabel { get; }

        /// <summary>true while the replay waits for the player: after Pause, and after any step by hand until Play.</summary>
        internal bool Paused { get; private set; }

        /// <summary>false while a text field has the keyboard.</summary>
        internal static bool TakesKeys => GUIUtility.keyboardControl == 0;

        /// <summary>True once a real click hit the Skip button (the tour asserts the delivery).</summary>
        internal bool SkipHit { get; private set; }

        /// <summary>The Skip button's centre in the space the host feeds queued clicks (see
        /// <see cref="HistoryLapsePanel.ToSkipScreen"/>).</summary>
        internal Vector2 SkipScreenCenter { get; private set; }

        /// <summary>The Back button's centre in the same space.</summary>
        internal Vector2 BackScreenCenter { get; private set; }

        /// <summary>Test-only: the timer stands still, so that the tour can frame one step.</summary>
        internal static bool TestHold;

        /// <summary>The height the shown event's text needs and the height it has (the checks compare them).</summary>
        internal float TextNeeds { get; private set; }
        internal float TextHas { get; private set; }

        // Also after a change of the screen or the UI scale: the texts are measured anew.
        protected override void SetInitialSizeAndPosition()
        {
            sized = false;
            GameFont prevFont = Text.Font;
            Text.Font = GameFont.Small;
            buttonWidths = ButtonWidths(label => Text.CalcSize(label).x);
            Text.Font = prevFont;
            float width = System.Math.Max(MinPanelWidth, RowWidth(buttonWidths) + 2f * Margin);
            windowRect = new Rect(UI.screenWidth - width - EdgeMargin, TopGap, width, HeightFor(Text.LineHeightOf(GameFont.Small)));
        }

        /// <summary>The widths of the buttons in their order, each as wide as its label in the player's language needs; Pause and Play share one.</summary>
        internal static float[] ButtonWidths(System.Func<string, float> measure)
        {
            float For(string key) => System.Math.Max(MinButtonW, (float)System.Math.Ceiling(measure(key.Translate())) + ButtonPadding);
            return new[]
            {
                For("LW_HistoryReplayBack"), System.Math.Max(For("LW_HistoryReplayPause"), For("LW_HistoryReplayPlay")),
                For("LW_HistoryReplayForward"), For("LW_HistoryReplayToEnd"), For("LW_HistorySkip"),
            };
        }

        internal static float RowWidth(float[] widths) => widths.Sum() + (widths.Length - 1) * ButtonGap;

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

        internal void Back() => GoTo(WorldHistory.ReplayPrevious(WorldHistory.ReplayCursor, perStep));

        internal void Forward() => GoTo(WorldHistory.ReplayNext(WorldHistory.ReplayCursor, perStep, events.Count));

        internal void ToEnd() => GoTo(events.Count - 1);

        internal void TogglePause()
        {
            Paused = !Paused;
            timed = -1; // the text shown gets its whole time again
        }

        private void GoTo(int cursor)
        {
            Paused = true;
            timed = -1;
            WorldHistory.ReplayGoTo(cursor, perStep);
        }

        /// <summary>Plays on once the text shown had its time, counted from its first draw.</summary>
        internal void Advance(float now)
        {
            if (Paused || TestHold) { timed = -1; return; }
            if (timed != WorldHistory.ReplayCursor)
            {
                timed = WorldHistory.ReplayCursor;
                nextAt = now + WorldHistory.ReplaySeconds(WorldHistory.ReplayShown?.text);
            }
            else if (now >= nextAt) WorldHistory.ReplayStep(perStep);
        }

        // Before the windows and the world camera see the key.
        public override void ExtraOnGUI()
        {
            if (Event.current.type != EventType.KeyDown || !TakesKeys || !ReferenceEquals(WorldHistory.ReplayPanel, this)) return;
            switch (Event.current.keyCode)
            {
                case KeyCode.LeftArrow: Back(); break;
                case KeyCode.RightArrow: Forward(); break;
                case KeyCode.Space: TogglePause(); break;
                default: return;
            }
            Event.current.Use();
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
            if (sized) Advance(Time.realtimeSinceStartup);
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
                int cursor = WorldHistory.ReplayCursor;
                BackScreenCenter = ScreenCenter(ButtonRect(inRect, 0));
                if (Button(ButtonRect(inRect, 0), "LW_HistoryReplayBack", cursor > 0)) Back();
                if (Button(ButtonRect(inRect, 1), Paused ? "LW_HistoryReplayPlay" : "LW_HistoryReplayPause", true)) TogglePause();
                if (Button(ButtonRect(inRect, 2), "LW_HistoryReplayForward", cursor < events.Count - 1)) Forward();
                if (Button(ButtonRect(inRect, 3), "LW_HistoryReplayToEnd", cursor < events.Count - 1)) ToEnd();
                Rect skipRect = ButtonRect(inRect, 4);
                SkipScreenCenter = ScreenCenter(skipRect);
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
    
        // Zero-based inside the content, the last one at its right edge.
        private Rect ButtonRect(Rect inRect, int place) => ButtonRect(inRect, place, buttonWidths);

        internal static Rect ButtonRect(Rect inRect, int place, float[] widths)
        {
            float x = inRect.width - RowWidth(widths);
            for (int i = 0; i < place; i++) x += widths[i] + ButtonGap;
            return new Rect(x, inRect.height - SkipH, widths[place], SkipH);
        }

        private Vector2 ScreenCenter(Rect button) => HistoryLapsePanel.ToSkipScreen(windowRect.ContractedBy(Margin).position + button.center);

        private static bool Button(Rect rect, string key, bool active)
        {
            TooltipHandler.TipRegion(rect, (key + "Tip").Translate());
            GUI.color = active ? Color.white : Color.gray;
            bool clicked = Widgets.ButtonText(rect, key.Translate(), doMouseoverSound: active, active: active);
            GUI.color = Color.white;
            return clicked;
        }
    }
}
