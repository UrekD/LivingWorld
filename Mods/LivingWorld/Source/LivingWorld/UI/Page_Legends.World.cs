using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public partial class Page_Legends
    {
        internal enum LegendsPane { Colony, World }

        // Not saved: the page opens on the colony view with these cleared (OnOpen).
        internal static LegendsPane pane;
        internal static LegendMode mode;
        internal static LegendChip chips;
        internal static int factionFilter = -1;
        internal static bool majorOnly, nowOpen, filtersOpen;
        internal static IntRange? years;
        /// <summary>A list shown in place of the world's records (the tour's fixture); null outside the tour.</summary>
        internal static IReadOnlyList<LegendRecord> injected;

        private static readonly LegendChip[] chipOrder = { LegendChip.Eras, LegendChip.Peoples, LegendChip.Wars, LegendChip.Places, LegendChip.Rulers };

        private Vector2 worldScroll;
        /// <summary>The component the state above was last reset for: another save's component starts over (its faction ids are
        /// not this one's).</summary>
        private object shownFor;
        private LegendView view;
        private readonly LegendsList list = new LegendsList();
        private List<string> nowLines = new List<string>();
        private (object comp, IReadOnlyList<LegendRecord> source, int stamp, int count, int revision, int grudges, float amount)? nowKey;
        private readonly List<string> tourRows = new List<string>();

        internal LegendView View => view;
        internal IReadOnlyList<string> NowLines => nowLines;

        private void ResetWorld()
        {
            pane = LegendsPane.Colony;
            mode = LegendMode.Timeline;
            chips = LegendChip.None;
            factionFilter = -1;
            majorOnly = nowOpen = filtersOpen = false;
            years = null;
            worldScroll = Vector2.zero;
            nowKey = null;
            shownFor = LivingWorldComponent.Instance;
            view?.ForgetLive();
        }

        /// <summary>Starts over when the component is not the one the state belongs to (another save: its faction ids are not
        /// this one's); true when it did.</summary>
        internal bool ResetFor(object comp)
        {
            if (ReferenceEquals(comp, shownFor)) return false;
            ResetWorld();
            shownFor = comp;
            return true;
        }

        /// <summary>Chips filter the Timeline only: other modes pick their own kinds, and a chip left set must not empty them.</summary>
        internal LegendFilter CurrentFilter() =>
            new LegendFilter(mode == LegendMode.Timeline ? chips : LegendChip.None, factionFilter, years?.min ?? int.MinValue, years?.max ?? int.MaxValue, majorOnly);

        /// <summary>What the Filters disclosure counts: only what the mode on screen applies, so a chip left set in another mode
        /// is not counted as a filter.</summary>
        private int FilterCount()
        {
            int count = 0;
            if (mode == LegendMode.Timeline)
                foreach (LegendChip chip in chipOrder)
                    if ((chips & chip) != 0) count++;
            if (factionFilter >= 0) count++;
            if (years != null) count++;
            if (majorOnly) count++;
            return count;
        }

        private static bool LiveFaction(int id) =>
            LivingWorldComponent.Instance is { } comp && FactionNews.IsLive(comp, comp.FactionById(id));

        /// <summary>The panel's lines, rebuilt when the records, the chronicle revision or the colony's grievances change (their
        /// changes are not chronicle revisions).</summary>
        private void RefreshNow(LivingWorldComponent comp, IReadOnlyList<LegendRecord> source, int stamp)
        {
            var (grudges, amount) = LegendNow.GrudgeStamp(comp);
            var key = ((object)comp, source, stamp, source.Count, comp.chronicle?.Revision ?? -1, grudges, amount);
            if (nowKey is { } known && known.Equals(key)) return;
            nowKey = key;
            nowLines = LegendNow.Lines(source, LegendNow.Gather(comp, source));
        }

        private void DrawWorld(LivingWorldComponent comp, Rect outer)
        {
            IReadOnlyList<LegendRecord> source = injected ?? comp.legends;
            int stamp = injected != null ? 0 : comp.nextLegendId;
            view ??= new LegendView(LiveFaction);
            view.Sync(source, stamp);
            RefreshNow(comp, source, stamp);
            float y = outer.y;

            // Modes.
            const float modeW = 104f, gap = 4f;
            for (int i = 0; i < 5; i++)
            {
                var pick = (LegendMode)i;
                var button = new Rect(outer.x + i * (modeW + gap), y, modeW, 26f);
                if (Widgets.ButtonText(button, ("LW_Legends_Mode_" + pick).Translate(), doMouseoverSound: false)) mode = pick;
                if (mode == pick) Widgets.DrawHighlightSelected(button);
            }
            y += 30f;

            // Vanilla divides by max - min, and new records can widen the range under a chosen one: pull it back inside the years
            // the source holds whatever the disclosure shows, so a range left over cannot empty the list. No range is the whole.
            var (minYear, maxYear) = view.YearBounds;
            if (years is { } held)
            {
                if (minYear < maxYear)
                {
                    int lo = Mathf.Clamp(held.min, minYear, maxYear), hi = Mathf.Clamp(held.max, minYear, maxYear);
                    years = lo == minYear && hi == maxYear ? null : new IntRange(lo, hi);
                }
                else years = null;
            }

            // Both filter rows behind one disclosure: its count says whether anything is filtered while they are shut, and the
            // button is lit while it counts something, the way the mode buttons and the chips are.
            string filters = "LW_Legends_Filters".Translate(FilterCount()).Resolve();
            var disclosure = new Rect(outer.x, y, Mathf.Max(110f, Text.CalcSize(filters).x + 24f), 26f);
            if (Widgets.ButtonText(disclosure, filters, doMouseoverSound: false)) filtersOpen = !filtersOpen;
            if (FilterCount() > 0) Widgets.DrawHighlightSelected(disclosure);
            y += 30f;

            if (filtersOpen)
            {
                // Kind chips, in the Timeline only: the other modes already pick their kinds.
                if (mode == LegendMode.Timeline)
                {
                    float cx = outer.x;
                    Text.Anchor = TextAnchor.MiddleLeft;
                    string show = "LW_Legends_Filter_Show".Translate();
                    float showW = Text.CalcSize(show).x + 6f;
                    Widgets.Label(new Rect(cx, y, showW, 26f), show);
                    Text.Anchor = TextAnchor.UpperLeft;
                    cx += showW + gap;
                    foreach (LegendChip chip in chipOrder)
                    {
                        string label = "LW_Legends_Filter_" + chip;
                        string text = label.Translate();
                        var button = new Rect(cx, y, Text.CalcSize(text).x + 20f, 26f);
                        if (Widgets.ButtonText(button, text, doMouseoverSound: false)) chips ^= chip;
                        if ((chips & chip) != 0) Widgets.DrawHighlightSelected(button);
                        cx = button.xMax + gap;
                    }
                    y += 30f;
                }

                // Filters: a faction, a year range (only with more than one year to choose from), major only.
                float x = outer.x;
                var factionRect = new Rect(x, y, 170f, 26f);
                string current = "LW_Legends_Filter_AnyFaction".Translate();
                foreach (var (id, name, live) in view.Factions)
                    if (id == factionFilter) current = live ? name : "LW_Legends_Filter_Fallen".Translate(name).Resolve();
                if (Widgets.ButtonText(factionRect, "LW_Legends_Filter_Faction".Translate(current).Resolve().Truncate(factionRect.width - 12f), doMouseoverSound: false)) OpenFactionMenu();
                x = factionRect.xMax + 8f;
                if (minYear < maxYear)
                {
                    // Pulled inside these years above already; the widget shows it and writes a drag back.
                    IntRange range = years ?? new IntRange(minYear, maxYear);
                    range = new IntRange(Mathf.Clamp(range.min, minYear, maxYear), Mathf.Clamp(range.max, minYear, maxYear));
                    var rangeRect = new Rect(x, y - 2f, 200f, 31f);
                    Widgets.IntRange(rangeRect, 0x4C574752, ref range, minYear, maxYear, "LW_Legends_Filter_Years");
                    years = range.min == minYear && range.max == maxYear ? null : range;
                    x = rangeRect.xMax + 8f;
                }
                else years = null;
                string major = "LW_Legends_Filter_Major".Translate();
                var majorRect = new Rect(x, y, Mathf.Min(Mathf.Max(60f, outer.xMax - x), Text.CalcSize(major).x + 24f + 6f), 26f);
                Widgets.CheckboxLabeled(majorRect, major, ref majorOnly);
                // What "major" keeps, in the page's own words: the records the world weighs heaviest.
                TooltipHandler.TipRegion(majorRect, "LW_Legends_MajorTip".Translate());
                y += 32f;
            }

            // What the records and the state say about the colony's neighbourhood now.
            if (nowLines.Count > 0)
            {
                var head = new Rect(outer.x, y, outer.width, 24f);
                Widgets.DrawHighlight(head.ContractedBy(1f));
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(head.x + 6f, head.y, head.width - 6f, head.height), (nowOpen ? "- " : "+ ") + "LW_Legends_Now_Heading".Translate());
                Text.Anchor = TextAnchor.UpperLeft;
                if (Widgets.ButtonInvisible(head, doMouseoverSound: false)) nowOpen = !nowOpen;
                y += 26f;
                if (nowOpen)
                {
                    bool wrap = Text.WordWrap;
                    Text.WordWrap = true;
                    foreach (string line in nowLines)
                    {
                        float h = Text.CalcHeight(line, outer.width - 16f);
                        Widgets.Label(new Rect(outer.x + 8f, y, outer.width - 16f, h), line);
                        y += h + 2f;
                    }
                    Text.WordWrap = wrap;
                    y += 4f;
                }
            }

            var body = new Rect(outer.x, y, outer.width, Mathf.Max(0f, outer.yMax - y));
            IReadOnlyList<LegendRow> rows = view.Build(mode, CurrentFilter());
            if (rows.Count == 0)
            {
                Widgets.Label(body, "LW_Legends_Empty".Translate());
                if (Testing.UiTour.ExpectsTraceRepaint(this)) Testing.UiTour.TraceRepaint(this, new[] { "empty" });
                return;
            }
            if (mode == LegendMode.Ages && !view.HasEra)
            {
                // Dark ages can stand without an era: say why the strip of ages is missing.
                Widgets.Label(new Rect(body.x, body.y, body.width, 24f), "LW_Legends_Ages_Empty".Translate());
                body.yMin += 26f;
            }
            bool tour = Testing.UiTour.ExpectsTraceRepaint(this);
            tourRows.Clear();
            LegendsList.Result result = list.Draw(body, view, rows, ref worldScroll, tour ? tourRows : null);
            if (tour)
            {
                tourRows.Add("mode:" + mode);
                tourRows.Add("filters:" + (filtersOpen ? "open" : "shut") + ":" + FilterCount());
                tourRows.Add("drawn:" + LegendsList.RowsDrawn);
                tourRows.Add("links:" + LegendsList.LinksDrawn);
                tourRows.AddRange(nowLines);
                Testing.UiTour.TraceRepaint(this, tourRows);
            }
            if (result.toggle != null) view.ToggleCollapsed(result.toggle);
            if (result.faction >= 0) FollowFactionLink(result.faction);
            if (result.ruin != null) ShowRuin(result.ruin);
            if (result.storyTile >= 0) Dialog_TownStory.Open(new PlanetTile(result.storyTile));
            if (result.detailId >= 0) view.ToggleDetail(result.detailId);
        }

        private void OpenFactionMenu()
        {
            var options = new List<FloatMenuOption> { new FloatMenuOption("LW_Legends_Filter_AnyFaction".Translate(), () => factionFilter = -1) };
            foreach (var (id, name, live) in view.Factions)
            {
                int pick = id;
                options.Add(new FloatMenuOption(live ? name : "LW_Legends_Filter_Fallen".Translate(name).Resolve(), () => factionFilter = pick));
            }
            Find.WindowStack.Add(new FloatMenu(options));
        }

        /// <summary>A living faction's name in a row: opens the Factions page with that faction's card in view.</summary>
        internal static bool FollowFactionLink(int loadId)
        {
            MainTabWindow_Chronicle window = Find.WindowStack?.WindowOfType<MainTabWindow_Chronicle>();
            if (window == null) return false;
            Page_Factions.pendingFocus = loadId;
            window.SelectPage<Page_Factions>();
            return true;
        }

        /// <summary>Jumps to a ruin on the world map (the camera's world transition plays a sound that can advance the
        /// simulation RNG, so inside a block).</summary>
        internal static bool ShowRuin(DestroyedSettlement ruin)
        {
            if (ruin?.Spawned != true || Find.UIRoot is not UIRoot_Play { mainButtonsRoot.tabs: { } tabs }) return false;
            using var random = Rand.Block(0);
            tabs.EscapeCurrentTab(playSound: false);
            CameraJumper.TryJumpAndSelect(ruin);
            return true;
        }
    }
}
