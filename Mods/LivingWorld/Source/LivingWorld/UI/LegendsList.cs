using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The scrolling list of <see cref="LegendRow"/>s: a row's height measured once per record and width bucket, only
    /// the rows in view drawn, and clicks come back as a result the page acts on after the scroll view ends.</summary>
    internal sealed class LegendsList
    {
        internal struct Result
        {
            public int faction;
            public DestroyedSettlement ruin;
            public string toggle;
            /// <summary>The record whose detail the row's button toggled (-1: none pressed).</summary>
            public int detailId = -1;
            /// <summary>The surface tile whose story page the row's button asked for (-1: none pressed).</summary>
            public int storyTile = -1;

            public Result() { detailId = storyTile = -1; }
        }

        /// <summary>How many rows the last frame drew (read by the tour only).</summary>
        internal static int RowsDrawn;

        /// <summary>How many people links the last frame drew (read by the tour only).</summary>
        internal static int LinksDrawn;

        private const float HeaderHeight = 28f, EntryPad = 4f, LinkWidth = 140f, StoryWidth = 100f, IndentWidth = 22f, Gutter = 8f, LinkIcon = 20f;
        private static Texture2D fallbackCrest;
        private IReadOnlyList<LegendRow> measuredFor;
        private int measuredBucket = -1;
        private float[] offsets = System.Array.Empty<float>();
        private readonly Dictionary<(int id, int indent, string text), float> heights = new Dictionary<(int, int, string), float>();
        private int heightsBucket = -1;
        private const int HeightsCap = 20000;

        /// <summary>How many row heights were measured with the font (a re-select of rows already measured must not raise it).</summary>
        internal int Measured { get; private set; }

        /// <summary>The ruin to jump to for a Ruin record: only while a destroyed settlement still stands on its tile and belongs
        /// to the record's people (a razed town's ruin takes the loser's faction).</summary>
        internal static DestroyedSettlement RuinAt(LegendRecord r) =>
            r != null && r.kind == LegendKind.Ruin && r.tile >= 0 && Find.WorldObjects?.DestroyedSettlementAt(new PlanetTile(r.tile)) is { Spawned: true } ruin
            && r.factionA >= 0 && ruin.Faction?.loadID == r.factionA ? ruin : null;

        /// <summary>The row names a place whose story can be read (the button has a column of its own, left of the row's other one).</summary>
        private static bool HasStory(LegendRecord r) => r is { kind: LegendKind.Ruin, tile: >= 0 };

        private static float TextWidth(float width, LegendRow row) => width - Gutter * 2f - row.indent * IndentWidth - (LinkWidth + 4f) - (LinkIcon + 4f)
            - (HasStory(row.record) ? StoryWidth + 4f : 0f);

        /// <summary>A row's people link as an icon: the people's own crest, drawn in their colour the way the Factions page draws
        /// one. A people without a crest of its own falls back to the installed Factions glyph, so no row loses its link.</summary>
        private static Texture2D LinkCrest(int loadId, out Color tint)
        {
            Faction people = LivingWorldComponent.Instance?.FactionById(loadId);
            tint = people?.Color ?? Color.white;
            if (people?.def.FactionIcon is Texture2D crest && crest != BaseContent.BadTex) return crest;
            if (fallbackCrest == null)
            {
                try { fallbackCrest = ContentFinder<Texture2D>.Get("UI/Buttons/MainButtons/Factions", reportFailure: true) ?? BaseContent.BadTex; }
                catch (System.Exception e)
                {
                    Log.Warning($"LivingWorld: the Factions glyph could not be loaded: {e.Message}");
                    fallbackCrest = BaseContent.BadTex;
                }
            }
            return fallbackCrest;
        }

        /// <summary>Lays the rows out for the width. <paramref name="calc"/> replaces the font's text height (the checks').</summary>
        internal void Measure(IReadOnlyList<LegendRow> rows, float width, System.Func<string, float, float> calc = null)
        {
            int bucket = Mathf.RoundToInt(width / 4f);
            if (ReferenceEquals(rows, measuredFor) && bucket == measuredBucket) return;
            measuredFor = rows;
            measuredBucket = bucket;
            if (bucket != heightsBucket || heights.Count > HeightsCap)
            {
                heights.Clear();
                heightsBucket = bucket;
            }
            calc ??= Text.CalcHeight;
            offsets = new float[rows.Count + 1];
            bool wrap = Text.WordWrap;
            GameFont font = Text.Font;
            Text.Font = GameFont.Small;
            Text.WordWrap = true;
            float y = 0f;
            for (int i = 0; i < rows.Count; i++)
            {
                offsets[i] = y;
                LegendRow row = rows[i];
                if (row.IsHeader) y += HeaderHeight;
                else
                {
                    var key = (row.record.id, row.indent, row.text);
                    if (!heights.TryGetValue(key, out float h))
                    {
                        Measured++;
                        heights[key] = h = Mathf.Max(24f, calc(row.text, TextWidth(width, row))) + EntryPad;
                    }
                    y += h;
                }
            }
            offsets[rows.Count] = y;
            Text.WordWrap = wrap;
            Text.Font = font;
        }

        /// <summary>Draws the rows in view. <paramref name="sink"/> (the tour) collects the text of every row drawn.</summary>
        internal Result Draw(Rect outer, LegendView view, IReadOnlyList<LegendRow> rows, ref Vector2 scroll, List<string> sink = null)
        {
            var result = new Result { faction = -1 };
            float width = outer.width - 16f;
            Measure(rows, width);
            float total = offsets[rows.Count];
            scroll.y = Mathf.Clamp(scroll.y, 0f, Mathf.Max(0f, total - outer.height));
            Widgets.BeginScrollView(outer, ref scroll, new Rect(0f, 0f, width, total));
            var (first, last) = LegendView.VisibleRange(offsets, scroll.y, outer.height);
            RowsDrawn = last - first;
            LinksDrawn = 0;
            bool wrap = Text.WordWrap;
            Text.WordWrap = true;
            for (int i = first; i < last; i++)
            {
                LegendRow row = rows[i];
                var rect = new Rect(0f, offsets[i], width, offsets[i + 1] - offsets[i]);
                if (row.IsHeader)
                {
                    Widgets.DrawHighlight(rect.ContractedBy(1f));
                    string label = (row.collapsed ? "+ " : "- ") + row.label + $"  ({row.count})";
                    Text.Anchor = TextAnchor.MiddleLeft;
                    Widgets.Label(new Rect(rect.x + Gutter, rect.y, rect.width - Gutter, rect.height), label);
                    Text.Anchor = TextAnchor.UpperLeft;
                    // A people's header carries its link; the click on the rest of the header folds it.
                    var fold = rect;
                    int headLink = view.LinkFor(row);
                    if (headLink >= 0)
                    {
                        fold.xMax -= LinkWidth + 2f * Gutter;
                        var button = new Rect(rect.xMax - Gutter - LinkWidth, rect.y + 1f, LinkWidth, rect.height - 2f);
                        string name = row.linkName.NullOrEmpty() ? "?" : row.linkName;
                        if (Widgets.ButtonText(button, name.Truncate(LinkWidth - 12f), doMouseoverSound: false)) result.faction = headLink;
                        TooltipHandler.TipRegion(button, "LW_Legends_LinkTip".Translate(name));
                    }
                    if (Widgets.ButtonInvisible(fold, doMouseoverSound: false)) result.toggle = row.key;
                    sink?.Add(row.label);
                    continue;
                }
                if (i % 2 == 0) Widgets.DrawLightHighlight(rect);
                float x = Gutter + row.indent * IndentWidth;
                Widgets.Label(new Rect(x, rect.y + 2f, TextWidth(width, row) + Gutter, rect.height - 2f), row.text);
                sink?.Add(row.text);
                float right = rect.xMax - Gutter;
                int link = view.LinkFor(row);
                if (link >= 0)
                {
                    // The people a row names, as the icon the Factions page shows them by: the row's own text says the name.
                    var button = new Rect(right - LinkIcon, rect.y + 1f, LinkIcon, Mathf.Min(LinkIcon, rect.height - 2f));
                    string name = row.record.nameA.NullOrEmpty() ? "?" : row.record.nameA;
                    if (Widgets.ButtonImage(button, LinkCrest(link, out Color tint), tint, doMouseoverSound: false)) result.faction = link;
                    TooltipHandler.TipRegion(button, "LW_Legends_LinkTip".Translate(name));
                    LinksDrawn++;
                }
                right -= LinkIcon + 4f;
                if (HasStory(row.record))
                {
                    var button = new Rect(right - LinkWidth - 4f - StoryWidth, rect.y + 1f, StoryWidth, Mathf.Min(26f, rect.height - 2f));
                    if (Widgets.ButtonText(button, "LW_TownStory_Button".Translate(), doMouseoverSound: false)) result.storyTile = row.record.tile;
                    TooltipHandler.TipRegion(button, "LW_TownStory_ButtonTip".Translate(row.record.place.NullOrEmpty() ? "?" : row.record.place));
                }
                if (row.record.kind == LegendKind.Ruin && RuinAt(row.record) is DestroyedSettlement ruin)
                {
                    var button = new Rect(right - LinkWidth, rect.y + 1f, LinkWidth, Mathf.Min(26f, rect.height - 2f));
                    string place = row.record.place.NullOrEmpty() ? "?" : row.record.place;
                    if (Widgets.ButtonText(button, "LW_Legends_ShowRuin".Translate(), doMouseoverSound: false)) result.ruin = ruin;
                    TooltipHandler.TipRegion(button, "LW_Legends_ShowRuinTip".Translate(place));
                }
                else if (row.detail != null)
                {
                    var button = new Rect(right - LinkWidth, rect.y + 1f, LinkWidth, Mathf.Min(26f, rect.height - 2f));
                    string label = view.DetailOpen(row.record.id) ? "LW_Followup_Hide".Translate()
                        : row.record.kind == LegendKind.Dynasty ? "LW_Followup_ShowRulers".Translate() : "LW_Followup_ShowFall".Translate();
                    if (Widgets.ButtonText(button, label.Truncate(LinkWidth - 12f), doMouseoverSound: false)) result.detailId = row.record.id;
                }
            }
            Text.WordWrap = wrap;
            Widgets.EndScrollView();
            return result;
        }
    }
}
