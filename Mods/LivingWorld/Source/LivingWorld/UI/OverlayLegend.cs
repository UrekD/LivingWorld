using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A small box at the top centre of the world view, under whatever the game draws there (the dev-mode toolbar, the colonist bar): the mode's
    /// name, then a colour swatch (a drawn box) with a short label for each colour the mode can show. The swatches are the colours as the map shows
    /// them (the wash over terrain), not the opaque palette. Only modes that need explaining get one (not Off and not Borders), and only while the
    /// map really shows them. What is drawn is worked out when the mode, the good, the sim day or the language changes, never per frame.
    /// </summary>
    public static class OverlayLegend
    {
        private const float MinWidth = 260f, Height = 44f, Top = 6f, Pad = 10f, SwatchSize = 11f, Gap = 4f, Between = 10f, TitleHeight = 20f, RowHeight = 16f;

        // DebugWindowsOpener.DevToolStarterOnGUI: the dev-mode toolbar is centred at the top, 25 high, from y = 3.
        private const float DevRowTop = 3f, DevRowHeight = 25f, DevRowGap = 4f;
        // The land of the world map under the wash, for the swatches: a mid brown-green, the average of the terrain colours.
        private static readonly Color Terrain = new Color(0.45f, 0.40f, 0.32f);
        private static readonly Color SwatchOutline = new Color(1f, 1f, 1f, 0.45f);
        private static readonly Color DiamondOutline = new Color(0.85f, 0.85f, 0.85f, 0.9f);

        private static bool built;
        private static WorldOverlayMode cachedMode;
        private static CommodityDef cachedCommodity;
        private static int cachedDay, cachedExtra;
        private static LoadedLanguage cachedLanguage;
        private static string title;
        private static float width = MinWidth;
        private static readonly List<string> names = new List<string>();
        private static readonly List<Color> colours = new List<Color>();
        private static readonly List<Swatch> shapes = new List<Swatch>();

        /// <summary>What a swatch is drawn as (all boxes, no glyphs): the heatmap bands are squares, the war fronts legend tells its items apart by shape as well as colour.</summary>
        private enum Swatch { Square, Strip, Line, Diamond, Ribbon }
        private static readonly List<float> nameWidths = new List<float>();

        /// <summary>The legend shows for this mode: it needs one, this build draws it, and nothing stands in its way.</summary>
        internal static bool Shown(WorldOverlayMode mode) =>
            mode != WorldOverlayMode.Off && mode != WorldOverlayMode.Borders && WorldOverlay.IsImplemented(mode) && WorldOverlay.Blocker(mode) == OverlayBlock.None;

        /// <summary>
        /// The legend is drawn: it is shown for the mode, the surface is the selected layer, and what it explains is really drawn: for a heatmap the tint layer (the
        /// picture is ready); for the war fronts and the trade routes the markers, ribbons and lines, which need no territory.
        /// </summary>
        internal static bool Visible(WorldOverlayMode mode) =>
            Shown(mode) && PlanetLayer.Selected is PlanetLayer layer && (mode == WorldOverlayMode.Movement
                ? WorldOverlay.MovementMode && layer.Visible
                : layer.IsRootSurface && (mode == WorldOverlayMode.WarFronts || mode == WorldOverlayMode.Trade || (WorldOverlay.HeatMode && Territory.Ready)));

        /// <summary>The war fronts legend's items: the key of the text, the colour as the map shows it and the shape (the band along a front, a marker of each kind, the war band line).</summary>
        private static readonly (string key, Color32 colour, Swatch shape)[] WarItems =
        {
            ("LW_Overlay_Legend_Wars", WarPaint.FrontColour, Swatch.Strip),
            ("LW_Overlay_Legend_Repelled", Marker(BattleKind.Repelled), Swatch.Diamond),
            ("LW_Overlay_Legend_Plundered", Marker(BattleKind.Plundered), Swatch.Diamond),
            ("LW_Overlay_Legend_Captured", Marker(BattleKind.Captured), Swatch.Diamond),
            ("LW_Overlay_Legend_Razed", Marker(BattleKind.Razed), Swatch.Diamond),
            ("LW_Overlay_Legend_WarBand", WorldDrawLayer_LWOverlayMarks.WarLineColour, Swatch.Line),
        };

        /// <summary>The trade routes legend's items: a ribbon (the map's width varies with the traffic) and the merchant line. With no traffic the first reads "no trade recorded yet".</summary>
        private static readonly (string key, Color32 colour, Swatch shape)[] TradeItems =
        {
            ("LW_Overlay_Legend_TradeRoute", WorldDrawLayer_LWOverlayMarks.TradeColour, Swatch.Ribbon),
            ("LW_Overlay_Legend_Merchants", WorldDrawLayer_LWOverlayMarks.MerchantLineColour, Swatch.Line),
        };

        private static Color32 Marker(BattleKind kind)
        {
            Color32 c = WorldDrawLayer_LWOverlayMarks.MarkerColour(kind);
            c.a = (byte)Mathf.RoundToInt(WorldDrawLayer_LWOverlayMarks.MarkerAlpha(0, 1) * 255f);
            return c;
        }

        /// <summary>The heat paint a mode lists, null when it lists nothing.</summary>
        private static HeatPaint PaintOf(WorldOverlayMode mode, CommodityDef commodity)
        {
            switch (mode)
            {
                case WorldOverlayMode.Prosperity: return ProsperityPaint.Instance;
                case WorldOverlayMode.Shortage: return ShortagePaint.For(commodity);
                default: return null;
            }
        }

        /// <summary>The bands the legend lists, from <paramref name="first"/> on: all six of the heatmaps, but the blue ones are left out for any good. Shared by what is drawn and the tests.</summary>
        internal static void Bands(WorldOverlayMode mode, CommodityDef commodity, out int first, out int count)
        {
            first = count = 0;
            HeatPaint paint = PaintOf(mode, commodity);
            if (paint == null) return;
            first = mode == WorldOverlayMode.Shortage ? ShortagePaint.FirstBucket(commodity == null) : 0;
            count = paint.BucketCount - first;
        }

        /// <summary>How many colour swatches the mode lists (tests).</summary>
        internal static int SwatchCount(WorldOverlayMode mode, CommodityDef commodity)
        {
            if (mode == WorldOverlayMode.WarFronts) return WarItems.Length;
            if (mode == WorldOverlayMode.Trade) return TradeItems.Length;
            if (mode == WorldOverlayMode.Faiths)
            {
                var top = new List<KeyValuePair<int, int>>();
                FaithPaint.Instance.Top(FaithPaint.MaxLegendFaiths, top);
                return top.Count;
            }
            Bands(mode, commodity, out _, out int count);
            return count;
        }

        /// <summary>
        /// The top of the box: clear of the dev-mode toolbar when that is showing, and under the colonist bar (its lowest row, the portraits and the name
        /// labels below them), which the world view draws in the same place for every player. A pure function of what the game laid out.
        /// </summary>
        internal static float TopFor(bool devMode, IReadOnlyList<Vector2> barLocs, Vector2 barSize, float barScale)
        {
            float top = devMode ? DevRowTop + DevRowHeight + DevRowGap : Top;
            if (barLocs != null && barLocs.Count > 0)
            {
                float lowest = 0f;
                for (int i = 0; i < barLocs.Count; i++) lowest = Mathf.Max(lowest, barLocs[i].y); // several rows with many colonists
                top = Mathf.Max(top, lowest + barSize.y + 18f * barScale + 6f); // the name label under the portrait (GenMapUI.DrawPawnLabel, a Tiny line)
            }
            return top;
        }

        /// <summary>Where the box is drawn now: centred, under the dev-mode toolbar and the colonist bar (WorldInterfaceOnGUI has just laid the bar out). The bar's cached locations allocate nothing.</summary>
        internal static Rect BoxRect()
        {
            ColonistBar bar = Find.ColonistBar;
            float top = TopFor(Prefs.DevMode, bar?.DrawLocs, bar?.Size ?? Vector2.zero, bar?.Scale ?? 1f);
            return new Rect((UI.screenWidth - width) / 2f, top, width, Height);
        }

        /// <summary>A band as the map shows it: its colour at the wash alpha over the land, not the opaque palette colour.</summary>
        internal static Color SwatchColour(Color32 fill) =>
            Color.Lerp(Terrain, new Color(fill.r / 255f, fill.g / 255f, fill.b / 255f, 1f), fill.a / 255f);

        private static void DrawMovement(MovementOverlay snapshot)
        {
            if (snapshot == null) return;
            var gate = snapshot.ReadGate(PlanetLayer.Selected, WorldDrawLayer_LWMovement.ViewActive);
            if (snapshot.Legend.HandleCapture() || !snapshot.Current(gate)) return;
            var bar = Find.ColonistBar;
            snapshot.Legend.Draw(snapshot, TopFor(Prefs.DevMode, bar?.DrawLocs, bar?.Size ?? Vector2.zero, bar?.Scale ?? 1f));
        }

        internal static void Draw(WorldOverlayMode mode)
        {
            if (mode == WorldOverlayMode.Movement)
            {
                using (Testing.UiTour.TimeMovement(gui: true))
                    DrawMovement(WorldDrawLayer_LWMovement.ForCurrentWorld()?.Snapshot);
                return;
            }
            CommodityDef commodity = mode == WorldOverlayMode.Shortage ? WorldOverlay.ShortageCommodity : null;
            int day = SimClock.Now / GenDate.TicksPerDay;
            // The war count changes at the day's first hourly check, a few ticks after the day begins: it is part of what the text depends on. The trade
            // legend depends on whether a ribbon is drawn (1), none is but some pair has traffic (2), or there is no traffic at all (0).
            int extra = mode == WorldOverlayMode.WarFronts ? WorldOverlay.LastWarSetChanges : mode == WorldOverlayMode.Trade ? TradeState() : mode == WorldOverlayMode.Faiths ? FaithPaint.Changes : 0;
            if (!built || mode != cachedMode || commodity != cachedCommodity || day != cachedDay || extra != cachedExtra || !ReferenceEquals(cachedLanguage, LanguageDatabase.activeLanguage))
                Build(mode, commodity, day, extra);
            Rect box = BoxRect();
            Widgets.DrawBoxSolid(box, new Color(0.08f, 0.08f, 0.08f, 0.75f));
            Widgets.DrawBox(box);
            try
            {
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(new Rect(box.x, box.y + 2f, box.width, TitleHeight), title);
                Text.Font = GameFont.Tiny;
                Text.Anchor = TextAnchor.MiddleLeft;
                float x = box.x + Pad, y = box.y + 2f + TitleHeight + 2f;
                for (int i = 0; i < names.Count; i++)
                {
                    var swatch = new Rect(x, y + (RowHeight - SwatchSize) / 2f, SwatchSize, SwatchSize);
                    // Without territory no front band is drawn on the map, and without a ribbon no ribbon is: the label stays, its swatch does not.
                    if ((shapes[i] != Swatch.Strip || Territory.Ready) && (shapes[i] != Swatch.Ribbon || cachedExtra == 1)) DrawSwatch(swatch, shapes[i], colours[i]);
                    x += SwatchSize + Gap;
                    Widgets.Label(new Rect(x, y, nameWidths[i], RowHeight), names[i]);
                    x += nameWidths[i] + Between;
                }
            }
            finally
            {
                Text.Anchor = TextAnchor.UpperLeft;
                Text.Font = GameFont.Small;
            }
        }

        /// <summary>The trade legend's state: 1 a ribbon is drawn, 2 none is but some pair has traffic (all under the minimum, or towns not drawn), 0 no traffic at all.</summary>
        private static int TradeState()
        {
            if (Find.WorldGrid?.Surface?.GetLayer<WorldDrawLayer_LWOverlayMarks>()?.Pairs > 0) return 1;
            return LivingWorldComponent.Instance?.roadState?.traffic.Count > 0 ? 2 : 0;
        }

        private static void DrawSwatch(Rect r, Swatch shape, Color colour)
        {
            switch (shape)
            {
                case Swatch.Line: // a thin bar across the middle
                    Widgets.DrawBoxSolid(new Rect(r.x, r.center.y - 1.5f, r.width, 3f), colour);
                    return;
                case Swatch.Ribbon: // a thick bar, over land so its wash shows as on the map
                    Widgets.DrawBoxSolid(new Rect(r.x, r.y + 2f, r.width, r.height - 4f), Terrain);
                    Widgets.DrawBoxSolid(new Rect(r.x, r.center.y - 2.5f, r.width, 5f), colour);
                    return;
                case Swatch.Strip: // land with a band along its lower edge
                    Widgets.DrawBoxSolid(new Rect(r.x, r.y + 2f, r.width, r.height - 4f), Terrain);
                    Widgets.DrawBoxSolid(new Rect(r.x, r.yMax - 6f, r.width, 4f), colour);
                    return;
                case Swatch.Diamond: // a light rim first, so a near-black marker (razed) shows on the dark box
                    DrawDiamond(r.ContractedBy(-1.5f), DiamondOutline);
                    DrawDiamond(r, colour);
                    return;
                default:
                    Widgets.DrawBoxSolid(r, colour);
                    GUI.color = SwatchOutline; // a near-black swatch must not vanish into the box
                    Widgets.DrawBox(r);
                    GUI.color = Color.white;
                    return;
            }
        }

        /// <summary>Rows that narrow towards the top and bottom (a box cannot be rotated here).</summary>
        private static void DrawDiamond(Rect r, Color colour)
        {
            for (int row = 0; row < 5; row++)
            {
                float w = r.width * (row == 2 ? 1f : row == 1 || row == 3 ? 0.64f : 0.27f), h = r.height / 5f;
                Widgets.DrawBoxSolid(new Rect(r.center.x - w / 2f, r.y + row * h, w, h + 0.5f), colour);
            }
        }

        private static void Build(WorldOverlayMode mode, CommodityDef commodity, int day, int extra)
        {
            names.Clear();
            colours.Clear();
            shapes.Clear();
            nameWidths.Clear();
            if (mode == WorldOverlayMode.WarFronts)
            {
                title = "LW_Overlay_Legend_WarTitle".Translate(Tuning.T.overlayBattleDays).Resolve();
                foreach ((string key, Color32 colour, Swatch shape) in WarItems) Add(key == "LW_Overlay_Legend_Wars" ? key.Translate(WorldOverlay.WarCount).Resolve() : key.Translate().Resolve(), colour, shape);
            }
            else if (mode == WorldOverlayMode.Trade)
            {
                title = WorldOverlay.ModeLabel(mode).CapitalizeFirst();
                foreach ((string key, Color32 colour, Swatch shape) in TradeItems)
                {
                    string text = key == "LW_Overlay_Legend_TradeRoute" && extra != 1 ? (extra == 2 ? "LW_Overlay_Legend_TradeQuiet" : "LW_Overlay_Legend_TradeNone") : key;
                    Add(text.Translate().Resolve(), colour, shape);
                }
            }
            else if (mode == WorldOverlayMode.Faiths)
            {
                // The faiths the map shows, most towns first: a swatch in the colour the land has, the faith's name and how many towns show it.
                title = WorldOverlay.ModeLabel(mode).CapitalizeFirst();
                var top = new List<KeyValuePair<int, int>>();
                FaithPaint.Instance.Top(FaithPaint.MaxLegendFaiths, top);
                foreach (KeyValuePair<int, int> kv in top) Add($"{FaithPaint.Instance.NameOf(kv.Key)} ({kv.Value})", FaithPaint.Instance.FillOf(kv.Key), Swatch.Square);
            }
            else
            {
                title = WorldOverlay.ModeLabel(mode, commodity).CapitalizeFirst();
                HeatPaint paint = PaintOf(mode, commodity);
                Bands(mode, commodity, out int first, out int count);
                for (int i = first; i < first + count; i++) Add(paint.NameOf(i), paint.FillOf(i), Swatch.Square);
            }
            try
            {
                Text.Font = GameFont.Tiny;
                float row = Pad * 2f - Between;
                for (int i = 0; i < names.Count; i++)
                {
                    float w = Mathf.Ceil(Text.CalcSize(names[i]).x) + 4f;
                    nameWidths.Add(w);
                    row += SwatchSize + Gap + w + Between;
                }
                Text.Font = GameFont.Small;
                width = Mathf.Max(MinWidth, row, Mathf.Ceil(Text.CalcSize(title).x) + Pad * 2f);
            }
            finally
            {
                Text.Font = GameFont.Small;
            }
            cachedMode = mode;
            cachedCommodity = commodity;
            cachedDay = day;
            cachedExtra = extra;
            cachedLanguage = LanguageDatabase.activeLanguage;
            built = true;
        }

        private static void Add(string name, Color32 fill, Swatch shape)
        {
            names.Add(name);
            shapes.Add(shape);
            colours.Add(SwatchColour(fill)); // solid, but the colour the wash gives over land
        }
    }

    [HarmonyPatch(typeof(WorldInterface), nameof(WorldInterface.WorldInterfaceOnGUI))]
    public static class Patch_WorldInterface_OnGUI_Legend
    {
        public static void Postfix()
        {
            if (Current.ProgramState != ProgramState.Playing) return;
            try
            {
                WorldOverlayMode mode = WorldOverlay.Mode;
                // World.Render stops on a colony map, but the world GUI still runs.
                // Observe permission loss there even when no sample will be taken.
                if (mode == WorldOverlayMode.Movement && !WorldDrawLayer_LWMovement.ViewActive)
                {
                    WorldDrawLayer_LWMovement.ForCurrentWorld()?.Snapshot.ReadGate(null, false);
                    return;
                }
                if (!WorldRendererUtility.WorldSelected || !OverlayLegend.Visible(mode) ||
                    Find.UIRoot.screenshotMode.FiltersCurrentEvent || !Find.WorldCamera.gameObject.activeInHierarchy) return;
                OverlayLegend.Draw(mode);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce($"overlay legend failed: {e.GetBaseException().Message}", 0x4C57_1E6D);
            }
        }
    }
}

namespace LivingWorld
{
    // One instance per Surface. Input uses only the last painted rectangles and handles.
    internal sealed class MovementLegend
    {
        private const float Line = 23f;
        private readonly record struct Item(string Text, MovementKind Kind, int Index, bool Debug, bool Header, bool Jump, bool Icon = false, bool Group = false);
        private readonly List<Item> items = new();
        private readonly List<string> tooltips = new();
        private readonly List<(Rect Box, Item Row, MovementClick Click)> hits = new();
        private readonly Dictionary<(MovementKind, int, MovementStatus), string> labels = new();
        private readonly Dictionary<(MovementKind, int), string> headers = new();
        private readonly Dictionary<MovementEntry, string[]> details = new();
        private LoadedLanguage language;
        private string title, toggle, hint, key, empty, jump, debugJump, source;
        private MovementKind? expanded;
        private bool dev;
        // A13: collapse is offered only for measured clipping, never saved, and cleared by every Reset.
        private bool collapsed, collapseButton;
        private Rect collapseRect;
        private int capturedButtons;
        private long revision = -1;
        internal long PaintedRevision => revision;
        private int limit;
        internal int Offset { get; private set; }
        internal int PaintedFrame { get; private set; } = -1;
        internal Rect Panel { get; private set; }
        internal Rect Toggle { get; private set; }
        internal readonly List<string> VisibleRows = new();

        internal Rect Header(MovementKind kind)
        {
            foreach (var hit in hits) if (hit.Row.Header && hit.Row.Kind == kind) return hit.Box;
            return default;
        }

        internal Rect Jump(int index, bool debug = false)
        {
            foreach (var hit in hits) if (hit.Row.Jump && hit.Row.Debug == debug && hit.Row.Index == index) return hit.Box;
            return default;
        }

        internal void Reset(bool releaseCapture = true)
        {
            expanded = null;
            collapsed = false;
            collapseButton = false;
            Offset = 0;
            hits.Clear();
            items.Clear();
            details.Clear();
            VisibleRows.Clear();
            revision = PaintedFrame = -1;
            if (releaseCapture) capturedButtons = 0;
            tooltips.Clear();
            Panel = Toggle = default;
        }

        private static string Label(string suffix) => ("LW_Movement_" + suffix).Translate().Resolve();
        private static string Tagged(string text) => "LW_Movement_DebugDetail".Translate(text).Resolve();
        private void Language()
        {
            language = LanguageDatabase.activeLanguage;
            title = WorldOverlay.ModeLabel(WorldOverlayMode.Movement).CapitalizeFirst();
            toggle = Label("DebugToggle");
            hint = Label("DestinationHint");
            key = Label("DebugKey");
            empty = Label("Empty");
            jump = Label("Jump");
            debugJump = Tagged(jump);
            source = Tagged(Label("JumpSource"));
            headers.Clear();
            labels.Clear();
            details.Clear();
            revision = -1;
        }

        private static string[] DebugLines(MovementEntry e)
        {
            var lines = new List<string>();
            string kind = Label("Kind_" + e.Kind);
            if (e.RecordTick >= 0)
            {
                string suffix = e.Status switch
                {
                    MovementStatus.PendingCheck => "CheckTick", MovementStatus.HandedOff => "HandoffTick",
                    MovementStatus.Created => "CreatedTick", _ => "QuestTick"
                };
                lines.Add(Tagged(kind));
                lines.Add(Tagged(("LW_Movement_" + suffix).Translate(e.RecordTick).Resolve()));
                if (!e.RecordedSource.NullOrEmpty()) lines.Add(Tagged("LW_Movement_RecordedSource".Translate(e.RecordedSource).Resolve()));
            }
            else lines.Add(Tagged(kind + " · " + Label("Status_" + e.Status)));
            for (int bit = 1; bit <= 64; bit <<= 1)
                if (((int)e.Detail & bit) != 0) lines.Add(Tagged(Label("Detail_" + (MovementDetail)bit)));
            if (e.Destination.Valid) lines.Add("LW_Movement_IntentTile".Translate(e.Destination.tileId).Resolve());
            return lines.ToArray();
        }

        private void Compose(MovementOverlay snapshot)
        {
            items.Clear();
            revision = snapshot.Revision;
            if (snapshot.Entries.Count == 0) items.Add(new(empty, default, -1, false, false, false));
            for (int start = 0; start < snapshot.Entries.Count;)
            {
                MovementKind kind = snapshot.Entries[start].Kind;
                int count = 1;
                while (start + count < snapshot.Entries.Count && snapshot.Entries[start + count].Kind == kind) count++;
                if (!headers.TryGetValue((kind, count), out string text))
                    headers[(kind, count)] = text = "LW_Movement_Count".Translate(Label("Kind_" + kind), count).Resolve();
                items.Add(new(text, kind, -1, false, true, false));
                if (expanded == kind)
                    for (int j = 0; j < count; j++)
                    {
                        var status = snapshot.Entries[start+j].Status;
                        if (!labels.TryGetValue((kind, j, status), out string row))
                            labels[(kind,j,status)] = row = "LW_Movement_Row".Translate(Label("Kind_" + kind), j+1, Label("Status_" + status)).Resolve();
                        items.Add(new(row, kind, start+j, false, false, true));
                    }
                start += count;
            }
            if (snapshot.ShowDebug)
            {
                items.Add(new(key, default, -1, true, false, false));
                // Pending sources first, anonymous unlocated records in their own final section.
                if (details.Count > 2 * snapshot.DebugEntries.Count + 64) details.Clear();
                for (int group = 0; group < 3; group++)
                {
                    bool heading = false;
                    for (int i = 0; i < snapshot.DebugEntries.Count; i++)
                    {
                        var e = snapshot.DebugEntries[i];
                        if (group != (!e.Anchor.Valid ? 1 : e.Kind >= MovementKind.PendingRevenge ? 0 : 2)) continue;
                        if (group == 1 && !heading)
                        {
                            items.Add(new(Tagged(Label("Unlocated")), default, -1, true, false, false));
                            heading = true;
                        }
                        var display = e with { Position = default, Anchor = PlanetTile.Invalid };
                        if (!details.TryGetValue(display, out var lines)) details[display] = lines = DebugLines(display);
                        for (int j = 0; j < lines.Length; j++) items.Add(new(lines[j], e.Kind, i, true, false, j == 0 && e.Anchor.Valid));
                    }
                }
                // No key while the diagnostics show: the window holds only ~15-19 rows at 1280x720, so 24 key rows
                // above these push them off-window at offset 0, and below them they take the scrolled tail that
                // UiTour.Movement's movement-debug/audit-debug steps assert. The key explains the marks to players,
                // who run without the debug toggle; it is composed last, after everything else, when they do not.
                return;
            }
            // The single key (v0.4 4.1 M2): one section explaining the map's marks, composed from public state only.
            void AddKey(string key, MovementKind icon = default, bool hasIcon = false, bool group = false) =>
                items.Add(new(key.Translate().Resolve(), icon, -1, false, false, false, hasIcon, group));
            AddKey("LW_Movement_Key_GStop", group: true);
            AddKey("LW_Movement_Key_StopWar", MovementKind.WarBand, true);
            AddKey("LW_Movement_Key_StopMerchant", MovementKind.Merchants, true);
            AddKey("LW_Movement_Key_StopTribute", MovementKind.Tribute, true);
            AddKey("LW_Movement_Key_StopKin", MovementKind.Visitors, true);
            AddKey("LW_Movement_Key_StopOther");
            AddKey("LW_Movement_Key_GOrders", group: true);
            AddKey("LW_Movement_Key_OrderOut");
            AddKey("LW_Movement_Key_OrderIn");
            AddKey("LW_Movement_Key_GMarks", group: true);
            AddKey("LW_Movement_Key_Ribbon");
            AddKey("LW_Movement_Key_OldBattle");
            AddKey("LW_Movement_Key_GRelations", group: true);
            AddKey("LW_Movement_Key_Contrast");
            AddKey("LW_Movement_Key_Pennant");
            AddKey("LW_Movement_Key_Labels");
            AddKey("LW_Movement_Key_Scar");
            AddKey("LW_Movement_Key_Outpost");
            AddKey("LW_Movement_Key_PodReceipt");
            AddKey("LW_Movement_Key_Meeting");
            AddKey("LW_Movement_Key_GExamples", group: true);
            AddKey("LW_Movement_Key_Example");
            AddKey("LW_Movement_Key_GTracks", group: true);
            AddKey("LW_Movement_Key_Track");
        }

        private static bool Covered(Vector2 pos) => Find.WindowStack.GetWindowAt(UI.MousePositionOnUIInverted) != null ||
            Find.WindowStack.GetWindowAt(pos) != null;

        // A toggle invalidates the sampled gate immediately. Its drag/release still
        // belongs to the original button until release, even over another window.
        internal bool HandleCapture()
        {
            var e = Event.current;
            int button = 1 << e.button;
            if ((capturedButtons & button) == 0) return false;
            if (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp) capturedButtons &= ~button;
            else if (e.type != EventType.MouseDrag) return false;
            if (e.type != EventType.Used && !Covered(e.mousePosition)) e.Use();
            return true;
        }

        private void Input(MovementOverlay snapshot)
        {
            var e = Event.current;
            if (e.type is not (EventType.MouseDown or EventType.ScrollWheel)) return;
            var pos = e.mousePosition;
            if (Covered(pos)) return;
            if (!Panel.Contains(pos)) return;
            if (e.type == EventType.ScrollWheel)
            {
                if (!collapsed) Offset = Mathf.Clamp(Offset + Mathf.RoundToInt(e.delta.y), 0, limit);
            }
            else
            {
                if (e.button == 0)
                {
                    if (Prefs.DevMode && Toggle.Contains(pos)) snapshot.SetDebug(!snapshot.ShowDebug);
                    else if (collapseButton && collapseRect.Contains(pos)) { collapsed = !collapsed; Offset = 0; }
                    else foreach (var hit in hits)
                    {
                        if (!hit.Box.Contains(pos)) continue;
                        if (hit.Row.Header)
                        {
                            expanded = expanded == hit.Row.Kind ? null : hit.Row.Kind;
                            revision = -1;
                        }
                        else if (hit.Row.Jump) snapshot.TryJump(hit.Click);
                        break;
                    }
                }
                // A toggle resets the list. Keep the corresponding drag/up captured.
                capturedButtons |= 1 << e.button;
            }
            e.Use();
        }

        internal void Draw(MovementOverlay snapshot, float top)
        {
            if (Event.current.type != EventType.Repaint) { Input(snapshot); return; }
            if (language != LanguageDatabase.activeLanguage || title == null) Language();
            if (revision != snapshot.Revision) Compose(snapshot);
            dev = Prefs.DevMode;
            // WorldGlobalControls handles letters and the route planner before this
            // postfix. Keep the entire conditions/letters/alerts column clear.
            const float right = Alert.Width + 12f, bottom = 164f, padding = 16f;
            int space = Mathf.Max(1, Mathf.FloorToInt((UI.screenHeight - top - bottom - padding) / Line) - (dev ? 3 : 2));
            // A13 + fix 31: the collapse is offered only while composed rows measurably exceed the reserved column,
            // and a collapse that no longer clips clears itself — the expand control can never vanish with zero rows.
            int visible = Layout(items.Count, space);
            limit = Mathf.Max(0, items.Count - visible);
            Offset = Mathf.Clamp(Offset, 0, limit);
            float width = Mathf.Min(350f, UI.screenWidth * .5f - right - 48f);
            Panel = new Rect(UI.screenWidth - width - right, top, width,
                (visible + (dev ? 3 : 2) + (collapseButton ? 1 : 0)) * Line + padding);
            VisibleRows.Clear();
            hits.Clear();
            tooltips.Clear();
            PaintWidgets(snapshot, visible, false);
        }

        /// <summary>The collapse decision of Draw, extracted so the shrink-to-fit rule is testable (fix 31): offer
        /// the button only while composed rows exceed the reserved column; clear a collapse that no longer clips, so
        /// the expand control cannot disappear while visible rows remain zero.</summary>
        internal int Layout(int itemCount, int space)
        {
            collapseButton = itemCount > space;
            if (!collapseButton) collapsed = false;
            int rowSpace = collapseButton ? space - 1 : space;
            return collapsed ? 0 : Mathf.Min(itemCount, rowSpace);
        }

        // The performance tour repeats the same widget calls with the already composed rows.
        internal void RepeatWidgets(MovementOverlay snapshot) => PaintWidgets(snapshot, hits.Count, true);

        private static Texture2D PartyIcon(MovementKind kind) => kind switch
        {
            MovementKind.Bandits => PartyIcons.Bandits,
            MovementKind.WarBand or MovementKind.Siege => LWPartyDefOf.LW_WarBand?.Icon,
            MovementKind.Merchants => LWPartyDefOf.LW_Merchants?.Icon,
            MovementKind.Visitors or MovementKind.Travellers => LWPartyDefOf.LW_Visitors?.Icon,
            MovementKind.Envoy => LWPartyDefOf.LW_Envoy?.Icon,
            MovementKind.Settlers => LWPartyDefOf.LW_Settlers?.Icon,
            MovementKind.Tribute => LWPartyDefOf.LW_Tribute?.Icon,
            _ => null
        };

        private void PaintWidgets(MovementOverlay snapshot, int visible, bool repeat)
        {
            float width = Panel.width;
            var old = (Text.Font, Text.Anchor, Text.WordWrap, GUI.color);
            try
            {
                Text.Anchor = TextAnchor.MiddleLeft;
                Text.WordWrap = false;
                Widgets.DrawBoxSolid(Panel, new Color(.055f, .069f, .086f, .94f));
                var rect = new Rect(Panel.x + 10, Panel.y + 8, width - 20, Line);
                Text.Font = GameFont.Small;
                Widgets.Label(rect, title);
                if (!repeat) VisibleRows.Add(title);
                Text.Font = GameFont.Tiny;
                rect.y += Line;
                Widgets.Label(rect, hint);
                rect.y += Line;
                Toggle = default;
                if (dev)
                {
                    Toggle = rect;
                    Widgets.DrawBoxSolid(rect, new Color(.34f, .2f, .34f, .6f));
                    Widgets.Label(new Rect(rect.x + 5, rect.y, rect.width - 25, Line), toggle);
                    Widgets.CheckboxDraw(rect.xMax - 20, rect.y + 3, snapshot.ShowDebug, false, 16);
                    if (!repeat) VisibleRows.Add(toggle);
                    rect.y += Line;
                }
                collapseRect = default;
                if (collapseButton)
                {
                    collapseRect = rect;
                    Widgets.Label(rect, collapsed ? Label("ExpandLegend") : Label("CollapseLegend"));
                    rect.y += Line;
                }
                float start = rect.y;
                for (int i = Offset; i < Offset + visible; i++, rect.y += Line)
                {
                    var item = items[i];
                    if (!repeat)
                    {
                        tooltips.Add(!item.Jump ? null : !item.Debug ? jump :
                            item.Kind >= MovementKind.PendingRevenge ? source : debugJump);
                        VisibleRows.Add(item.Text);
                        hits.Add((rect, item, snapshot.ClickAt(item.Debug, item.Index)));
                    }
                    bool hover = rect.Contains(Event.current.mousePosition);
                    if (item.Header || item.Group || (item.Jump && hover)) Widgets.DrawBoxSolid(rect, new Color(.3f, .4f, .48f, hover ? .7f : .28f));
                    if (item.Header || item.Icon)
                    {
                        Color colour = MovementOverlay.Colour(item.Kind);
                        if (PartyIcon(item.Kind) is { } icon)
                        {
                            GUI.color = colour;
                            GUI.DrawTexture(new Rect(rect.x, rect.y, Line, Line), icon);
                        }
                        else Widgets.DrawBoxSolid(new Rect(rect.x + 6, rect.y + 6, 11, 11), colour);
                    }
                    GUI.color = item.Debug ? new Color(1f, .76f, .94f) : Color.white;
                    float inset = item.Header || item.Jump || item.Icon ? 26 : 5;
                    Widgets.Label(new Rect(rect.x + inset, rect.y, rect.width - inset - 14, Line), item.Text);
                    if (item.Header || item.Jump)
                        Widgets.Label(new Rect(rect.xMax - 14, rect.y, 14, Line), item.Header ? expanded == item.Kind ? "−" : "+" : "›");
                    if (item.Jump && hover) TooltipHandler.TipRegion(rect, tooltips[i - Offset]);
                    GUI.color = Color.white;
                }
                if (limit > 0)
                {
                    float ratio = visible * Line / items.Count;
                    Widgets.DrawBoxSolid(new Rect(Panel.xMax - 6, start + Offset * ratio, 3, visible * ratio), Color.gray);
                }
                PaintedFrame = Time.frameCount;
            }
            finally { (Text.Font, Text.Anchor, Text.WordWrap, GUI.color) = old; }
        }
    }
}
