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
        /// <summary>A new world: its day and counters can equal those of the last one, so the text is written again.</summary>
        internal static void Forget() => built = false;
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

        // The marks hint: one row of the current style's own mark glyphs and their words, in the two modes the
        // swatch legend never shows; composed once per language, like the swatch rows.
        private const float HintHeight = 20f, HintGlyph = 14f, HintClose = 14f;
        private static bool hintBuilt;
        private static LoadedLanguage hintLanguage;
        private static readonly List<string> hintRows = new List<string>();
        private static readonly List<float> hintWordWidths = new List<float>();
        private static string hintTip;
        private static float hintWidth = MinWidth;
        private static bool hintDismissed; // the x hides the strip for this session only
        private static Texture2D hintAtlas;
        internal static bool MarksHintDrawn;
        internal static WorldOverlayMode MarksHintMode;
        /// <summary>The style the last probe evaluated (tests pin a mode/style pair).</summary>
        internal static RelationMarkStyle MarksHintStyle;
        internal static IReadOnlyList<string> MarksHintRows => hintRows;
        // The mark atlas cells per style (Badges, Signs, Underlines), mirroring RelationMarks' private Cells.
        internal static readonly (int Friendly, int Enemy)[] MarkCells = { (0, 1), (2, 1), (4, 5) };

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

        /// <summary>v0.5: where the box is really drawn — the saved offset (boxDX/boxDY) from today's anchor, clamped to the screen.</summary>
        internal static Rect DrawnRect()
        {
            LivingWorldSettings s = LivingWorldMod.Stored;
            Rect r = BoxRect();
            r.position += new Vector2(s.boxDX, s.boxDY);
            return ClampToScreen(r);
        }

        /// <summary>Keeps a legend rect on-screen: clamped every frame, so a resolution change can never leave it off-screen.</summary>
        internal static Rect ClampToScreen(Rect r)
        {
            r.width = Mathf.Min(r.width, UI.screenWidth);
            r.height = Mathf.Min(r.height, UI.screenHeight);
            r.x = Mathf.Clamp(r.x, 0f, Mathf.Max(0f, UI.screenWidth - r.width));
            r.y = Mathf.Clamp(r.y, 0f, Mathf.Max(0f, UI.screenHeight - r.height));
            return r;
        }

        // v0.5: the box is dragged by its title row only — the rest of the box is click-through, as in v0.4,
        // so a click on a swatch row belongs to the world view underneath (N14). The placement lives in the
        // settings (boxDX/boxDY); a drag that started on the title row is consumed here — the postfix runs
        // before the world view's low-priority input, so the map never receives it.
        private static int capturedBoxButton = -1;
        private static bool sawBoxPhysical;
        private static Vector2 boxGrabMouse;
        private static float boxGrabDX, boxGrabDY;

        /// <summary>A3: only pointer events belong to a captured gesture — the host leaves KeyDown/KeyUp at
        /// button zero, so a left-button capture must never consume them (probe 3 returned Used for both).</summary>
        internal static bool IsPointerEvent(EventType type) =>
            type is EventType.MouseDown or EventType.MouseUp or EventType.MouseDrag or EventType.MouseMove or EventType.ScrollWheel;

        /// <summary>A drag whose legend is no longer drawn ends here; it never leaks to the world view.</summary>
        internal static void CancelBoxDrag()
        {
            if (capturedBoxButton >= 0)
            {
                capturedBoxButton = -1;
                sawBoxPhysical = false;
                SaveBoxPlacementIfChanged(); // a cancelled drag keeps what it moved (N5), and only writes if it moved (A3)
            }
        }

        /// <summary>The box's title row — the only part that drags (N14). Matches the drawn title label.</summary>
        private static Rect TitleRow(Rect box) => new Rect(box.x, box.y + 2f, box.width, TitleHeight);

        /// <summary>N5: the placement is saved at once when a gesture ends, like WorldOverlay.SetMode — RimWorld
        /// otherwise writes mod settings only when the mod-settings dialog closes. A3: only when it changed.</summary>
        internal static void SaveLegendPlacement() => LoadedModManager.GetMod<LivingWorldMod>().WriteSettings();

        /// <summary>A3: WriteSettings only when the box placement actually moved from what the gesture grabbed.</summary>
        private static bool SaveBoxPlacementIfChanged()
        {
            LivingWorldSettings s = LivingWorldMod.Stored;
            if (s.boxDX == boxGrabDX && s.boxDY == boxGrabDY) return false;
            SaveLegendPlacement();
            return true;
        }

        private static bool BoxCovered(Vector2 pos) =>
            Find.WindowStack.GetWindowAt(UI.MousePositionOnUIInverted) != null || Find.WindowStack.GetWindowAt(pos) != null;

        private static void HandleBoxInput()
        {
            var e = Event.current;
            // N1: a release whose MouseUp never arrives (alt-tab mid-drag) must not leave the box glued to
            // the cursor — the physical button is sampled on every event, Repaint and Layout included.
            // The physical state is only trusted once it has been seen held: injected test events carry no
            // physical state, and those gestures stay event-driven.
            // A3: a queued MouseUp owns the release — while the host still owes this button's MouseUp pass
            // (GetMouseButtonUp is true on the release frame), the cleanup waits for the event instead of
            // ending the capture before the MouseUp arrives.
            if (capturedBoxButton >= 0)
            {
                int b = capturedBoxButton;
                if (Input.GetMouseButton(b)) sawBoxPhysical = true;
                else if (sawBoxPhysical && !Input.GetMouseButtonUp(b))
                {
                    capturedBoxButton = -1;
                    sawBoxPhysical = false;
                    SaveBoxPlacementIfChanged(); // N5: the placement saved at once on gesture end
                }
            }
            // N1: a Repaint/Layout frame is never consumed and never captured — during a held press the box
            // keeps painting and everything after WorldInterfaceOnGUI (main buttons, alerts, windows) too.
            if (e.type is EventType.Repaint or EventType.Layout) return;
            // A3: only pointer events are captured; keyboard and other events pass through to the world view.
            if (!IsPointerEvent(e.type)) return;
            if (capturedBoxButton >= 0)
            {
                if (e.button != capturedBoxButton) return;
                if (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp) { capturedBoxButton = -1; sawBoxPhysical = false; SaveBoxPlacementIfChanged(); }
                // v0.5: same as the movement legend — the Linux headless host re-emits a held drag as mouseDown.
                else
                {
                    LivingWorldSettings s = LivingWorldMod.Stored;
                    float dx = boxGrabDX + e.mousePosition.x - boxGrabMouse.x;
                    float dy = boxGrabDY + e.mousePosition.y - boxGrabMouse.y;
                    if (float.IsFinite(dx)) s.boxDX = dx;
                    if (float.IsFinite(dy)) s.boxDY = dy;
                }
                if (e.type != EventType.Used && !BoxCovered(e.mousePosition)) e.Use();
                return;
            }
            if (e.type == EventType.MouseDown && e.button == 0 && !BoxCovered(e.mousePosition) && TitleRow(DrawnRect()).Contains(e.mousePosition))
            {
                capturedBoxButton = 0;
                boxGrabMouse = e.mousePosition;
                LivingWorldSettings s = LivingWorldMod.Stored;
                boxGrabDX = s.boxDX;
                boxGrabDY = s.boxDY;
                e.Use();
            }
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
            HandleBoxInput();
            int day = SimClock.Now / GenDate.TicksPerDay;
            // The war count changes at the day's first hourly check, a few ticks after the day begins: it is part of what the text depends on. The trade
            // legend depends on whether a ribbon is drawn (1), none is but some pair has traffic (2), or there is no traffic at all (0).
            int extra = mode == WorldOverlayMode.WarFronts ? WorldOverlay.LastWarSetChanges : mode == WorldOverlayMode.Trade ? TradeState() : mode == WorldOverlayMode.Faiths ? FaithPaint.Changes : 0;
            if (!built || mode != cachedMode || commodity != cachedCommodity || day != cachedDay || extra != cachedExtra || !ReferenceEquals(cachedLanguage, LanguageDatabase.activeLanguage))
                Build(mode, commodity, day, extra);
            Rect box = DrawnRect();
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

        /// <summary>The marks hint stands in for the legend in the two modes it never shows: while marks are on and
        /// marked groups are on the screen.</summary>
        internal static void DrawMarksHintIfShown(WorldOverlayMode mode)
        {
            RelationMarkStyle style = RelationMarks.Style;
            MarksHintStyle = style;
            // RelationMarks.Marks counts the last repaint pass's marks, and a mark is drawn only on screen.
            MarksHintDrawn = !hintDismissed && style != RelationMarkStyle.Off && RelationMarks.Marks > 0
                && WorldRendererUtility.WorldSelected && !Find.UIRoot.screenshotMode.FiltersCurrentEvent
                && Find.WorldCamera.gameObject.activeInHierarchy;
            MarksHintMode = MarksHintDrawn ? mode : WorldOverlayMode.Off;
            MarksHintInput();
            if (MarksHintDrawn) DrawMarksHint(style);
        }

        internal static void MarksHintInput()
        {
            var e = Event.current;
            if (e.type != EventType.MouseDown || e.button != 0 || hintDismissed || !MarksHintDrawn) return;
            if (HintCloseRect(HintRect()).Contains(e.mousePosition) && !BoxCovered(e.mousePosition))
            {
                hintDismissed = true;
                e.Use();
            }
        }

        /// <summary>The x's painted rect (tests press it).</summary>
        internal static Rect MarksHintClose => HintCloseRect(HintRect());

        // Test hook: the headless GUI backend drops synthetic presses aimed at world HUD widgets, so the tour
        // drives the strip's own handler with a real Unity event.
        internal static void MarksHintResetSession() => hintDismissed = false;

        private static Rect HintRect()
        {
            ColonistBar bar = Find.ColonistBar;
            float top = TopFor(Prefs.DevMode, bar?.DrawLocs, bar?.Size ?? Vector2.zero, bar?.Scale ?? 1f);
            LivingWorldSettings s = LivingWorldMod.Stored;
            return ClampToScreen(new Rect((UI.screenWidth - hintWidth) / 2f + s.boxDX, top + s.boxDY, hintWidth, HintHeight));
        }

        private static Rect HintCloseRect(Rect box) => new Rect(box.xMax - HintClose - 3f, box.center.y - HintClose / 2f, HintClose, HintClose);

        // The same atlas RelationMarks draws its marks from.
        internal static Texture2D MarkAtlas() => hintAtlas ??= ContentFinder<Texture2D>.Get("LivingWorld/UI/RelationMarks", reportFailure: true);

        private static void BuildMarksHint()
        {
            hintRows.Clear();
            hintWordWidths.Clear();
            hintRows.Add("LW_Movement_Key_MarkFriendly".Translate().Resolve());
            hintRows.Add("LW_Movement_Key_MarkEnemy".Translate().Resolve());
            hintTip = "LW_Overlay_MarksHintTip".Translate().Resolve();
            var font = Text.Font;
            try
            {
                Text.Font = GameFont.Tiny;
                for (int i = 0; i < hintRows.Count; i++) hintWordWidths.Add(Mathf.Ceil(Text.CalcSize(hintRows[i]).x));
                hintWidth = Mathf.Min(Pad * 2f + (HintGlyph + Gap) * 2f + Gap * 4f + HintClose + 3f
                    + hintWordWidths[0] + hintWordWidths[1], UI.screenWidth);
            }
            finally { Text.Font = font; }
            hintLanguage = LanguageDatabase.activeLanguage;
            hintBuilt = true;
        }

        private static void DrawMarksHint(RelationMarkStyle style)
        {
            if (!hintBuilt || !ReferenceEquals(hintLanguage, LanguageDatabase.activeLanguage)) BuildMarksHint();
            Rect box = HintRect();
            Widgets.DrawBoxSolid(box, new Color(0.08f, 0.08f, 0.08f, 0.75f));
            Widgets.DrawBox(box);
            TooltipHandler.TipRegion(box, hintTip);
            var old = (Text.Font, Text.Anchor);
            try
            {
                Text.Font = GameFont.Tiny;
                Text.Anchor = TextAnchor.MiddleLeft;
                var cells = MarkCells[(int)style];
                Texture2D tex = MarkAtlas();
                float x = box.x + Pad, gy = box.center.y - HintGlyph / 2f;
                for (int i = 0; i < hintRows.Count; i++)
                {
                    if (tex != null)
                        GUI.DrawTextureWithTexCoords(new Rect(x, gy, HintGlyph, HintGlyph), tex,
                            RelationMarks.CellRect(i == 0 ? cells.Friendly : cells.Enemy));
                    Widgets.Label(new Rect(x + HintGlyph + Gap, box.y, hintWordWidths[i], HintHeight), hintRows[i]);
                    x += HintGlyph + Gap + hintWordWidths[i];
                    x += i == 0 ? Gap * 2f : Gap;
                }
                Rect close = HintCloseRect(box);
                Widgets.DrawBoxSolid(close, new Color(.3f, .4f, .48f, close.Contains(Event.current.mousePosition) ? .7f : .35f));
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(close, "×");
            }
            finally { (Text.Font, Text.Anchor) = old; }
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
                OverlayLegend.MarksHintDrawn = false;
                WorldOverlayMode mode = WorldOverlay.Mode;
                // World.Render stops on a colony map, but the world GUI still runs.
                // Observe permission loss there even when no sample will be taken.
                if (mode == WorldOverlayMode.Movement && !WorldDrawLayer_LWMovement.ViewActive)
                {
                    WorldDrawLayer_LWMovement.ForCurrentWorld()?.Snapshot.ReadGate(null, false);
                    return;
                }
                // The swatch legend never shows in these two modes; while marks are on the hint strip stands in.
                if (mode is WorldOverlayMode.Off or WorldOverlayMode.Borders)
                {
                    OverlayLegend.DrawMarksHintIfShown(mode);
                    OverlayLegend.CancelBoxDrag(); // a drag whose legend is gone ends here
                    return;
                }
                if (!WorldRendererUtility.WorldSelected || !OverlayLegend.Visible(mode) ||
                    Find.UIRoot.screenshotMode.FiltersCurrentEvent || !Find.WorldCamera.gameObject.activeInHierarchy)
                {
                    OverlayLegend.CancelBoxDrag(); // a drag whose legend is gone ends here
                    return;
                }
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
        // v0.5: the drag handle (the title row), the resize grip (the bottom-right corner) and the size bounds.
        private const float GripSize = 14f, MinWidth = 220f;
        // Mark: which mark glyph the row paints (1 friendly, 2 enemy); 0 leaves the row to its kind's icon.
        private readonly record struct Item(string Text, MovementKind Kind, int Index, bool Debug, bool Header, bool Jump, bool Icon = false, bool Group = false, bool Cycle = false, int Mark = 0);
        private readonly List<Item> items = new();
        private readonly List<string> tooltips = new();
        private readonly List<(Rect Box, Item Row, MovementClick Click)> hits = new();
        private readonly Dictionary<(MovementKind, int, MovementStatus), string> labels = new();
        private readonly Dictionary<(MovementKind, int), string> headers = new();
        private readonly Dictionary<MovementEntry, string[]> details = new();
        private LoadedLanguage language;
        private string title, toggle, hint, key, empty, jump, debugJump, source, keyToggle, keyToggleCollapsed, keyToggleExpanded;
        private MovementKind? expanded;
        private bool dev;
        // A13: collapse is offered only for measured clipping, never saved, and cleared by every Reset.
        private bool collapsed, collapseButton;
        private Rect collapseRect;
        // v0.5: a live drag (title row) or resize (corner grip); the placement lives in the settings while it moves.
        private bool dragging, resizing;
        private Vector2 grabMouse;
        private float grabDX, grabDY, grabW, grabH;
        // A3: the settings values the gesture grabbed — the release writes only if they differ from these.
        private int grabSetW, grabSetH;
        private int capturedButtons;
        // N1: per-button mask of the physical buttons seen held during the capture — the release detector
        // trusts the physical state only from then on (injected test events carry none). A3: each button is
        // tracked independently, so one button's release never touches another button's capture.
        private int sawPhysicalButtons;
        // A3: the button the live drag/resize gesture was started with; only its release ends the gesture.
        private int gestureButton = -1;
        private long revision = -1;
        internal long PaintedRevision => revision;
        // v0.5 5.3 R1: the selection the current composition was built for; a change recomposes.
        private int selection = -1;
        // v0.5 5.3 N2: the selected row's tile and membership the composition was built for (a crossing, a
        // join or a leave recomposes even when the sample revision did not move).
        private PlanetTile anchoredTile;
        private int anchoredCount;
        // v0.5 N12: the relation-mark style the composition was built for; a change recomposes the key rows.
        private RelationMarkStyle composedMarks;
        // The two-tier key: session-only, the title-row toggle reveals the rest of the key past the collapsed rows.
        private bool keyExpanded;
        // The rows the collapsed panel paints: every row above the key, then the two mark rows. Empty with no key.
        private readonly List<int> collapsedIndex = new();
        private int limit;
        internal int Offset { get; private set; }
        internal int PaintedFrame { get; private set; } = -1;
        /// <summary>v0.5: true while a drag/resize gesture is live (tests).</summary>
        internal bool GestureActive => dragging || resizing;
        internal Rect Panel { get; private set; }
        internal Rect Toggle { get; private set; }
        /// <summary>The key toggle's painted rect on the title row (tests press it); empty while no key is composed.</summary>
        internal Rect KeyToggle { get; private set; }
        /// <summary>Whether the title-row toggle stands open (tests read it).</summary>
        internal bool KeyExpanded => keyExpanded;
        /// <summary>v0.5: the title row drags the panel; the corner grip resizes it. Last painted rects.</summary>
        internal Rect DragHandle { get; private set; }
        internal Rect ResizeGrip { get; private set; }
        /// <summary>The rows scrolled out of view above the window (tests).</summary>
        internal int Limit => limit;
        internal readonly List<string> VisibleRows = new();
        /// <summary>Every composed row's wrapped text height against its row and its room width (tests: no row clipped).</summary>
        internal readonly List<(string Text, float Height, float Room, float Width)> RowFits = new();
        private readonly List<float> rowHeights = new();
        private float measuredWidth = -1f;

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

        // v0.5 5.3 R1/R9: the painted cycle control's hit box, for the tour's real-click check.
        internal Rect CycleRow()
        {
            foreach (var hit in hits) if (hit.Row.Cycle) return hit.Box;
            return default;
        }

        // v0.5 5.3 R1/N1/N11: the cycle control moves the ordinary selection to the next group on the shared
        // tile — any row kind the legend counts — through the overlay's public path, then recomposes so count
        // and hint follow the new group. N11: the PAINTED hit handle is passed through (a refresh between paint
        // and input must never cycle a different selection or revision), and the overlay checks the live single
        // selection and the painted anchor before replacing it.
        internal void CycleRow(MovementOverlay snapshot, MovementClick painted)
        {
            WorldObject next = snapshot.CyclePainted(painted);
            if (next == null) return;
            // Cycling moves the ordinary selection: replace it, never stack (a stack leaves SingleSelectedObject null).
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(next, playSound: false);
            revision = -1;
        }

        internal void Reset(bool releaseCapture = true)
        {
            expanded = null;
            collapsed = false;
            collapseButton = false;
            keyExpanded = false;
            Offset = 0;
            hits.Clear();
            items.Clear();
            collapsedIndex.Clear();
            details.Clear();
            VisibleRows.Clear();
            revision = PaintedFrame = -1;
            selection = -1;
            anchoredTile = PlanetTile.Invalid;
            anchoredCount = 0;
            composedMarks = RelationMarkStyle.Off;
            if (releaseCapture) { capturedButtons = 0; sawPhysicalButtons = 0; }
            EndGesture(); // A3/N5: a reset mid-gesture keeps what it moved — and only writes if it moved
            tooltips.Clear();
            Panel = Toggle = KeyToggle = default;
            DragHandle = ResizeGrip = default;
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
            keyToggle = Label("KeyToggle");
            keyToggleCollapsed = keyToggle + " +";
            keyToggleExpanded = keyToggle + " −";
            empty = Label("Empty");
            jump = Label("Jump");
            debugJump = Tagged(jump);
            source = Tagged(Label("JumpSource"));
            headers.Clear();
            labels.Clear();
            details.Clear();
            measuredWidth = -1f;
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
            collapsedIndex.Clear();
            measuredWidth = -1f;
            revision = snapshot.Revision;
            selection = snapshot.SelectedIndex;
            anchoredTile = PlanetTile.Invalid;
            anchoredCount = 0;
            // N12: the style this composition was built for — Draw's staleness key includes it, so a toggle
            // while paused recomposes the key rows. Recorded on every path (the debug path returns below).
            composedMarks = LivingWorldMod.Stored?.relationMarks ?? RelationMarkStyle.Off;
            // v0.5 5.3 R1/N2: the shared-tile section — the selected group's tile count and cycle control while
            // the tile is shared. Public state only; composed with the debug legend off as well.
            if (snapshot.SelectedIndex >= 0 && (uint)snapshot.SelectedIndex < snapshot.Entries.Count)
            {
                var entry = snapshot.Entries[snapshot.SelectedIndex];
                anchoredTile = entry.Anchor;
                anchoredCount = snapshot.CountAt(anchoredTile);
                if (anchoredCount >= 2)
                {
                    items.Add(new("LW_Group_Tile_Count".Translate(anchoredCount).Resolve(), entry.Kind, -1, false, false, false, false, true));
                    items.Add(new("LW_Group_Tile_Cycle".Translate().Resolve(), entry.Kind, snapshot.SelectedIndex, false, false, false, false, false, true));
                }
            }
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
            // Everything above it (the group list) stays painted while the key is collapsed; the toggle keeps the
            // two mark rows beside it and reveals the rest of the key in place.
            for (int i = 0; i < items.Count; i++) collapsedIndex.Add(i);
            void AddKey(string key, MovementKind icon = default, bool hasIcon = false, bool group = false, int mark = 0, bool keep = false)
            {
                items.Add(new(key.Translate().Resolve(), icon, -1, false, false, false, hasIcon, group, false, mark));
                if (keep) collapsedIndex.Add(items.Count - 1);
            }
            AddKey("LW_Movement_Key_GOrders", group: true);
            AddKey("LW_Movement_Key_OrderOut");
            AddKey("LW_Movement_Key_OrderIn");
            // v0.5 relation markers: the v0.4 shape hints (the stopped-group square rings, the pennant and the rim
            // hues) are retired with the public rings — RelationMarks' mark pair replaces them, so they are not composed.
            // The mark pair carries the map's own glyphs, only while a style is on; the explanations follow.
            if (composedMarks != RelationMarkStyle.Off)
            {
                AddKey("LW_Movement_Key_GRelations", group: true);
                AddKey("LW_Movement_Key_MarkFriendly", mark: 1, keep: true);
                AddKey("LW_Movement_Key_MarkFriendlyInfo");
                AddKey("LW_Movement_Key_MarkEnemy", mark: 2, keep: true);
                AddKey("LW_Movement_Key_MarkEnemyInfo");
                AddKey("LW_Movement_Key_MarkUnknown");
            }
            AddKey("LW_Movement_Key_GMarks", group: true);
            AddKey("LW_Movement_Key_Ribbon");
            AddKey("LW_Movement_Key_OldBattle");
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
        // v0.5: a legend drag/resize rides the same capture — the settings carry the placement while it moves.
        // N1: Repaint/Layout frames are never consumed and never captured (below), and only the drag/resize
        // gestures capture the button — an ordinary click never tracks it, as in v0.4.
        internal bool HandleCapture()
        {
            var e = Event.current;
            // N1: a release whose MouseUp never reaches us (alt-tab mid-drag) must not leave the gesture
            // running: the physical button is sampled on every event — Repaint and Layout included — and the
            // capture ends when it is gone. Reading the state consumes nothing; a held drag keeps it true
            // (the Linux headless host re-emits it as mouseDown: UnityGUIBugsFixer.MouseDrag reads the
            // physical button, not the event type), so the gesture still follows every re-emitted event.
            // The physical state is only trusted once it has been seen held: injected test events carry no
            // physical state, and those gestures stay event-driven.
            // A3: each captured button is tracked independently (sawPhysicalButtons), and the cleanup waits
            // for a queued MouseUp instead of ending the capture before the event arrives.
            if (capturedButtons != 0)
                for (int b = 0; b < 3; b++)
                {
                    if ((capturedButtons & (1 << b)) == 0) continue;
                    if (UnityEngine.Input.GetMouseButton(b)) { sawPhysicalButtons |= 1 << b; continue; }
                    if ((sawPhysicalButtons & (1 << b)) == 0) continue;
                    // A3: a queued MouseUp owns the release — while the host still owes this button's MouseUp
                    // pass (GetMouseButtonUp is true on the release frame), the cleanup waits for the event.
                    if (UnityEngine.Input.GetMouseButtonUp(b)) continue;
                    ReleaseCapturedButton(b);
                }
            // N1: a Repaint/Layout frame is never consumed and never captured — during a held press the legend
            // keeps painting (DrawMovement draws after this call), and everything after WorldInterfaceOnGUI in
            // UIRoot_Play.UIRootOnGUI (main buttons, alerts, WindowStackOnGUI) keeps drawing too.
            if (e.type is EventType.Repaint or EventType.Layout) return false;
            // A3: only pointer events belong to a captured gesture — KeyDown/KeyUp (which the host leaves at
            // button zero) and every other event pass through to the world view untouched.
            if (!OverlayLegend.IsPointerEvent(e.type)) return false;
            if (LivingWorld.Testing.AutoTest.BridgeFiredForTour && capturedButtons != 0)
                Log.Message($"[LivingWorld:legend] capture: type={e.type} raw={e.rawType} pos={e.mousePosition} used={(e.type == EventType.Used)}");
            int button = 1 << e.button;
            if ((capturedButtons & button) == 0) return false;
            if (e.type == EventType.MouseUp || e.rawType == EventType.MouseUp) ReleaseCapturedButton(e.button);
            // v0.5: the Linux headless host re-emits a held drag as mouseDown, so a captured gesture follows
            // any event while the button is held; ApplyGesture is position-based, hence idempotent across the
            // host's re-emissions.
            else if (dragging || resizing) ApplyGesture(e.mousePosition);
            if (e.type != EventType.Used && !Covered(e.mousePosition)) e.Use();
            return true;
        }

        /// <summary>A3: one captured button's release — clears only that button's capture and physical
        /// tracking; the drag/resize gesture ends (and its placement is saved, only if it moved) with the
        /// button it was started with, so another button's release never ends someone else's drag.</summary>
        private void ReleaseCapturedButton(int b)
        {
            capturedButtons &= ~(1 << b);
            sawPhysicalButtons &= ~(1 << b);
            if (b == gestureButton) EndGesture();
        }

        /// <summary>N5: the placement saved at once on gesture end — A3: only when it actually changed from
        /// what the gesture grabbed (a stationary press or a plain row click writes nothing).</summary>
        private void EndGesture()
        {
            if (dragging || resizing)
            {
                dragging = resizing = false;
                LivingWorldSettings s = LivingWorldMod.Stored;
                if (s.legendDX != grabDX || s.legendDY != grabDY || s.legendW != grabSetW || s.legendH != grabSetH)
                    OverlayLegend.SaveLegendPlacement();
            }
            gestureButton = -1;
        }

        /// <summary>The live drag/resize: the settings hold the placement while the cursor moves, so the next repaint
        /// follows it. Sizes are clamped to the sensible range; only finite values are kept.</summary>
        private void ApplyGesture(Vector2 pos)
        {
            LivingWorldSettings s = LivingWorldMod.Stored;
            if (dragging)
            {
                float dx = grabDX + pos.x - grabMouse.x, dy = grabDY + pos.y - grabMouse.y;
                if (float.IsFinite(dx)) s.legendDX = dx;
                if (float.IsFinite(dy)) s.legendDY = dy;
            }
            if (resizing)
            {
                float w = Mathf.Clamp(grabW + pos.x - grabMouse.x, MinWidth, MaxWidth());
                float h = Mathf.Clamp(grabH + pos.y - grabMouse.y, MinHeight(), UI.screenHeight);
                if (float.IsFinite(w))
                {
                    s.legendW = Mathf.RoundToInt(w);
                    // N7: the grip is the panel's bottom-right corner, and the panel's right edge is anchored
                    // (x = screenWidth - width - right + dx), so widening alone grew the panel leftwards and
                    // the grip stayed put while the cursor left it. Anchor the left edge instead: the saved
                    // offset rides the width change, so the dragged corner grows toward the cursor.
                    float dw = w - grabW;
                    if (float.IsFinite(grabDX + dw)) s.legendDX = grabDX + dw;
                }
                if (float.IsFinite(h)) s.legendH = Mathf.RoundToInt(h);
            }
        }

        private void BeginGesture(bool resize, Vector2 pos, int button)
        {
            dragging = !resize;
            resizing = resize;
            gestureButton = button; // A3: only this button's release ends the gesture
            grabMouse = pos;
            LivingWorldSettings s = LivingWorldMod.Stored;
            grabDX = s.legendDX;
            grabDY = s.legendDY;
            grabW = Panel.width;
            grabH = Panel.height;
            grabSetW = s.legendW; // A3: the change check compares the settings the gesture grabbed
            grabSetH = s.legendH;
        }

        private static float MaxWidth() => Mathf.Max(MinWidth, UI.screenWidth - (Alert.Width + 12f) - 24f);

        /// <summary>The default panel width: the screen-share cap, half the screen less the alerts column and a margin.</summary>
        internal float DefaultWidth(float right) =>
            Mathf.Min(MaxWidth(), Mathf.Min(350f, UI.screenWidth * .5f - right - 48f));

        /// <summary>The painted height of every composed row at a panel width: one line unless the text wraps taller.</summary>
        private void MeasureRows(float width)
        {
            if (measuredWidth == width && rowHeights.Count == items.Count) return;
            var font = Text.Font;
            var wrap = Text.WordWrap;
            try
            {
                Text.Font = GameFont.Tiny;
                Text.WordWrap = true; // CalcHeight honours the current flag; the rows paint wrapped
                rowHeights.Clear();
                RowFits.Clear();
                foreach (var item in items)
                {
                    float inset = item.Header || item.Jump || item.Icon || item.Mark != 0 ? 26 : 5;
                    float room = width - 20f - inset - 14f;
                    float height = Text.CalcHeight(item.Text, room);
                    float rowH = Mathf.Max(Line, Mathf.Ceil(height));
                    rowHeights.Add(rowH);
                    RowFits.Add((item.Text, height, rowH, room));
                }
            }
            finally { (Text.Font, Text.WordWrap) = (font, wrap); }
            measuredWidth = width;
        }

        /// <summary>The smallest sensible panel: the fixed rows (title, hint, the dev toggle), the collapse row and three item rows.</summary>
        private float MinHeight() => ((dev ? 3 : 2) + 4) * Line + 16f;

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
                // v0.5: the corner grip resizes, the title row drags; both end on the release (HandleCapture).
                // N1: HandleCapture never Uses Repaint/Layout any more, so an ordinary held click no longer
                // blanks the HUD, and the physical-button sampling ends a gesture whose MouseUp never arrives.
                // Any consumed press still tracks its button (as v0.4/v0.5 did), so a toggle's or row click's
                // release stays consumed; only the gestures move the panel.
                if (e.button == 0)
                {
                    if (ResizeGrip.Contains(pos)) BeginGesture(true, pos, e.button);
                    // The toggle wins over the drag handle: it lives inside the title row, and only while a key shows.
                    else if (collapsedIndex.Count > 0 && KeyToggle.Contains(pos)) { keyExpanded = !keyExpanded; Offset = 0; }
                    else if (DragHandle.Contains(pos)) BeginGesture(false, pos, e.button);
                    else if (Prefs.DevMode && Toggle.Contains(pos)) snapshot.SetDebug(!snapshot.ShowDebug);
                    else if (collapseButton && collapseRect.Contains(pos)) { collapsed = !collapsed; Offset = 0; }
                    else foreach (var hit in hits)
                    {
                        if (!hit.Box.Contains(pos)) continue;
                        if (hit.Row.Header)
                        {
                            expanded = expanded == hit.Row.Kind ? null : hit.Row.Kind;
                            revision = -1;
                        }
                        else if (hit.Row.Cycle) CycleRow(snapshot, hit.Click);
                        else if (hit.Row.Jump) snapshot.TryJump(hit.Click);
                        break;
                    }
                }
                capturedButtons |= 1 << e.button;
            }
            e.Use();
        }

        internal void Draw(MovementOverlay snapshot, float top)
        {
            if (Event.current.type != EventType.Repaint) { Input(snapshot); return; }
            if (language != LanguageDatabase.activeLanguage || title == null) Language();
            // N2: recompose when the composition's inputs moved on — a new sample, a new selection, or the
            // selected row's tile membership (a crossing, a join, a leave — the sample revision deliberately
            // ignores tile crossings). N12: the relation-mark style is part of the key too, so its key rows
            // recompose on a toggle while paused.
            bool stale = revision != snapshot.Revision || selection != snapshot.SelectedIndex
                || composedMarks != (LivingWorldMod.Stored?.relationMarks ?? RelationMarkStyle.Off);
            if (!stale && selection >= 0 && (uint)selection < snapshot.Entries.Count)
            {
                var anchor = snapshot.Entries[selection].Anchor;
                stale = anchor != anchoredTile || snapshot.CountAt(anchor) != anchoredCount;
            }
            if (stale) Compose(snapshot);
            dev = Prefs.DevMode;
            // WorldGlobalControls handles letters and the route planner before this
            // postfix. Keep the entire conditions/letters/alerts column clear.
            const float right = Alert.Width + 12f, bottom = 164f, padding = 16f;
            LivingWorldSettings s = LivingWorldMod.Stored;
            // A player-set height replaces the reserved column's fit; the collapse rule below is unchanged.
            int userH = s.legendH > 0 ? Mathf.Clamp(s.legendH, Mathf.CeilToInt(MinHeight()), UI.screenHeight) : 0;
            float width = s.legendW > 0 ? Mathf.Clamp(s.legendW, MinWidth, MaxWidth()) : DefaultWidth(right);
            // ClampToScreen narrows the panel below the screen width; measure the rows under that painted width.
            MeasureRows(Mathf.Min(width, UI.screenWidth));
            float availH = (userH > 0 ? userH : UI.screenHeight - top - bottom) - padding;
            int fixedRows = dev ? 3 : 2;
            float totalH = 0f;
            for (int v = 0; v < VisualCount; v++) totalH += rowHeights[ItemAt(v)];
            // The collapse is offered only while the composed rows measurably exceed the reserved column, and a
            // collapse that no longer clips clears itself.
            collapseButton = totalH > availH - fixedRows * Line;
            if (!collapseButton) collapsed = false;
            float budget = availH - (fixedRows + (collapseButton ? 1 : 0)) * Line;
            (int visible, float paintedH) = PaintWindow(budget);
            float fit = (fixedRows + (collapseButton ? 1 : 0)) * Line + paintedH + padding;
            // A saved height cannot clip the painted rows: one that alone exceeds the budget grows the panel past it.
            float height = userH > 0 ? Mathf.Max(userH, fit) : fit;
            // v0.5: the saved offset moves the panel off its default anchor, clamped to the screen every frame.
            Panel = OverlayLegend.ClampToScreen(new Rect(UI.screenWidth - width - right + s.legendDX, top + s.legendDY, width, height));
            DragHandle = new Rect(Panel.x, Panel.y, Panel.width, Line);
            ResizeGrip = new Rect(Panel.xMax - GripSize, Panel.yMax - GripSize, GripSize, GripSize);
            VisibleRows.Clear();
            hits.Clear();
            tooltips.Clear();
            PaintWidgets(snapshot, visible, false);
        }

        /// <summary>The count-based collapse seam pinned by the in-game legend-shrink case; Draw's pixel walk
        /// owns the live collapse decision.</summary>
        internal int Layout(int itemCount, int space)
        {
            collapseButton = itemCount > space;
            if (!collapseButton) collapsed = false;
            int rowSpace = collapseButton ? space - 1 : space;
            return collapsed ? 0 : Mathf.Min(itemCount, rowSpace);
        }

        // The painted row order: the whole list expanded; the collapsed index otherwise. No key (debug list): all.
        internal int VisualCount => keyExpanded || collapsedIndex.Count == 0 ? items.Count : collapsedIndex.Count;
        internal int ItemAt(int v) => keyExpanded || collapsedIndex.Count == 0 ? v : collapsedIndex[v];

        /// <summary>The pixel walk: rows painted from Offset within budget; only an overflowing list scrolls, and
        /// the largest offset keeps every row from it to the end inside the budget.</summary>
        internal (int Visible, float PaintedH) PaintWindow(float budget)
        {
            int visible = 0;
            float paintedH = 0f;
            int count = VisualCount;
            // Offset clamps before the walk, so the painted rows, the panel fit and the scrollbar read one window.
            int last = count;
            float tail = 0f;
            while (last > 0 && tail + rowHeights[ItemAt(last - 1)] <= budget) { tail += rowHeights[ItemAt(--last)]; }
            limit = count > 0 ? Mathf.Min(last, count - 1) : 0;
            Offset = Mathf.Clamp(Offset, 0, limit);
            if (!collapsed)
                for (int v = Offset; v < count && paintedH + rowHeights[ItemAt(v)] <= budget; v++)
                {
                    paintedH += rowHeights[ItemAt(v)];
                    visible++;
                }
            // One row shows even when it alone exceeds the budget, rather than an empty panel with only the collapse row.
            if (!collapsed && visible == 0 && count > 0) { visible = 1; paintedH = rowHeights[ItemAt(Offset)]; }
            return (visible, paintedH);
        }

        // The performance tour repeats the same widget calls with the already composed rows.
        internal void RepeatWidgets(MovementOverlay snapshot) => PaintWidgets(snapshot, hits.Count, true);

        private static Texture2D PartyIcon(MovementKind kind) => kind switch
        {
            MovementKind.Bandits => PartyIcons.Bandits,
            MovementKind.WarBand or MovementKind.Siege => LWPartyDefOf.LW_WarBand?.Icon,
            MovementKind.RaidingParty => LWPartyDefOf.LW_RaidingParty?.Icon ?? LWPartyDefOf.LW_WarBand?.Icon,
            MovementKind.Raiders => LWPartyDefOf.LW_Raiders?.Icon ?? LWPartyDefOf.LW_WarBand?.Icon,
            MovementKind.Merchants => LWPartyDefOf.LW_Merchants?.Icon,
            MovementKind.Visitors or MovementKind.Travellers => LWPartyDefOf.LW_Visitors?.Icon,
            MovementKind.Envoy => LWPartyDefOf.LW_Envoy?.Icon,
            MovementKind.Settlers => LWPartyDefOf.LW_Settlers?.Icon,
            MovementKind.Tribute => LWPartyDefOf.LW_Tribute?.Icon,
            MovementKind.PlayerCaravan => LWIcons.PlayerCaravan,
            MovementKind.NpcCaravan => LWIcons.NpcCaravan,
            MovementKind.Pods => LWIcons.Pods,
            MovementKind.ImperialShuttle => LWIcons.ImperialShuttle,
            MovementKind.PassengerShuttle => LWIcons.PassengerShuttle,
            MovementKind.Gravship => LWIcons.Gravship,
            MovementKind.OtherFlight => LWIcons.OtherFlight,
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
                // The key toggle rides the title row's right edge; the rest of the row stays the drag handle.
                if (collapsedIndex.Count == 0) KeyToggle = default;
                else
                {
                    KeyToggle = new Rect(rect.xMax - 46f, rect.y + 2f, 42f, Line - 4f);
                    Widgets.DrawBoxSolid(KeyToggle, new Color(.3f, .4f, .48f, KeyToggle.Contains(Event.current.mousePosition) ? .7f : .35f));
                    Text.Font = GameFont.Tiny;
                    Text.Anchor = TextAnchor.MiddleCenter;
                    Widgets.Label(KeyToggle, keyExpanded ? keyToggleExpanded : keyToggleCollapsed);
                    Text.Anchor = TextAnchor.MiddleLeft;
                }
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
                    var box = new Rect(rect.x, rect.y + 2f, rect.width, Line - 4f);
                    Widgets.DrawBoxSolid(box, new Color(.3f, .4f, .48f, collapseRect.Contains(Event.current.mousePosition) ? .7f : .35f));
                    Text.Anchor = TextAnchor.MiddleCenter;
                    Widgets.Label(box, collapsed ? Label("ExpandLegend") : Label("CollapseLegend"));
                    Text.Anchor = TextAnchor.MiddleLeft;
                    rect.y += Line;
                }
                float start = rect.y;
                Text.WordWrap = true; // only the item rows wrap; the fixed rows above stay single-line
                for (int v = Offset; v < Offset + visible; v++)
                {
                    int i = ItemAt(v);
                    var item = items[i];
                    float rowH = rowHeights[i];
                    rect.height = rowH;
                    if (!repeat)
                    {
                        string tip = !item.Jump ? null : !item.Debug ? jump :
                            item.Kind >= MovementKind.PendingRevenge ? source : debugJump;
                        if (item.Jump && snapshot.StopText(item.Index, item.Debug) is { } stop)
                            tip = tip == null ? stop : tip + "\n" + stop;
                        tooltips.Add(tip);
                        VisibleRows.Add(item.Text);
                        hits.Add((rect, item, snapshot.ClickAt(item.Debug, item.Index)));
                    }
                    bool hover = rect.Contains(Event.current.mousePosition);
                    if (item.Header || item.Group || item.Cycle || (item.Jump && hover)) Widgets.DrawBoxSolid(rect, new Color(.3f, .4f, .48f, hover ? .7f : .28f));
                    if (item.Mark != 0)
                    {
                        var cells = OverlayLegend.MarkCells[(int)composedMarks];
                        Texture2D mark = OverlayLegend.MarkAtlas();
                        if (mark != null)
                            GUI.DrawTextureWithTexCoords(new Rect(rect.x, rect.y, Line, Line), mark,
                                RelationMarks.CellRect(item.Mark == 1 ? cells.Friendly : cells.Enemy));
                    }
                    else if (item.Header || item.Icon)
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
                    float inset = item.Header || item.Jump || item.Icon || item.Mark != 0 ? 26 : 5;
                    float room = rect.width - inset - 14;
                    Widgets.Label(new Rect(rect.x + inset, rect.y, room, rowH), item.Text);
                    if (item.Header || item.Jump || item.Cycle)
                        Widgets.Label(new Rect(rect.xMax - 14, rect.y, 14, rowH), item.Header ? expanded == item.Kind ? "−" : "+" : "›");
                    if (item.Jump && hover) TooltipHandler.TipRegion(rect, tooltips[v - Offset]);
                    GUI.color = Color.white;
                    rect.y += rowH;
                }
                if (limit > 0)
                {
                    float totalH = 0f, offsetPx = 0f, visH = 0f;
                    int count = VisualCount;
                    for (int v = 0; v < count; v++) totalH += rowHeights[ItemAt(v)];
                    for (int v = 0; v < Offset; v++) offsetPx += rowHeights[ItemAt(v)];
                    for (int v = Offset; v < Offset + visible; v++) visH += rowHeights[ItemAt(v)];
                    float scale = totalH > 0f ? (Panel.yMax - start - GripSize) / totalH : 0f;
                    Widgets.DrawBoxSolid(new Rect(Panel.xMax - 6, start + offsetPx * scale, 3, visH * scale), Color.gray);
                }
                // v0.5: the affordances — a corner bracket to resize and dots beside the title to move.
                var grip = new Color(1f, 1f, 1f, .4f);
                Widgets.DrawBoxSolid(new Rect(Panel.xMax - 9f, Panel.yMax - 3f, 6f, 1.5f), grip);
                Widgets.DrawBoxSolid(new Rect(Panel.xMax - 3f, Panel.yMax - 9f, 1.5f, 6f), grip);
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 2; j++)
                        Widgets.DrawBoxSolid(new Rect(Panel.x + 3.5f + j * 3f, Panel.y + 7.5f + i * 4f, 2f, 2f), grip);
                PaintedFrame = Time.frameCount;
            }
            finally { (Text.Font, Text.Anchor, Text.WordWrap, GUI.color) = old; }
        }
    }
}
