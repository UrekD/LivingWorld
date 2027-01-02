using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>One page of the chronicle window.</summary>
    public abstract class ChroniclePage
    {
        public abstract string Label { get; }
        public abstract void Draw(Rect rect);
        /// <summary>The page is shown (the window opens on it, or a page switch lands on it).</summary>
        public virtual void OnOpen() { }
        /// <summary>The window opens, on this page or not: a page that keeps state across page switches clears it
        /// here (after <see cref="OnOpen"/> of the page shown).</summary>
        public virtual void OnWindowOpen() { }

        internal static IEnumerable<CompSettlementLife> LiveSettlements()
        {
            if (Find.World?.worldObjects?.Settlements is not { } towns) yield break;
            foreach (var town in towns)
                if (town?.GetComponent<CompSettlementLife>() is { Active: true } life) yield return life;
        }

        /// <summary>The two lines about what a faction holds. Settlements in orbit take no part in the simulation: a faction with no others has a number of them, its people and strength nobody knows.</summary>
        internal static (string holdings, string strength) HoldingLines(Faction faction, int towns, float population, float strength)
        {
            int orbital = 0;
            if (towns == 0 && Find.World?.worldObjects?.Settlements is { } all)
                foreach (var town in all)
                    if (town != null && town.Faction == faction && Territory.LayerOf(town.Tile)?.Def.isSpace == true) orbital++;
            return orbital > 0
                ? (CountLabel.Of("LW_Count_SettlementsOrbit", orbital), "LW_Faction_StrengthUnknown".Translate().Resolve())
                : ("LW_Faction_Settlements".Translate(CountLabel.Of("LW_Count_Settlements", towns), CountLabel.Of("LW_Count_People", Mathf.RoundToInt(population))).Resolve(),
                    "LW_Faction_Strength".Translate(Mathf.RoundToInt(strength)).Resolve());
        }

        /// <summary>How many lines <see cref="MeasuredBorders"/> has measured (for the tests).</summary>
        internal static int bordersMeasured;

        private static readonly Dictionary<(string names, float width), string> borders = new Dictionary<(string names, float width), string>();
        private static LoadedLanguage bordersLanguage;

        /// <summary>The neighbours of a faction in one line: as many whole names as fit and how many more there are, or only their number.
        /// Every card asks on every frame, so a line is measured once.</summary>
        internal static string BordersLine(List<string> names, float width)
        {
            if (!ReferenceEquals(bordersLanguage, LanguageDatabase.activeLanguage) || borders.Count > 200)
            {
                bordersLanguage = LanguageDatabase.activeLanguage;
                borders.Clear();
            }
            var key = (string.Join("\n", names), width);
            if (!borders.TryGetValue(key, out string line)) borders[key] = line = MeasuredBorders(names, width);
            return line;
        }

        private static string MeasuredBorders(List<string> names, float width)
        {
            for (int shown = names.Count; shown > 0; shown--)
            {
                string list = string.Join(", ", names.GetRange(0, shown));
                if (shown < names.Count) list = "LW_Inspect_KnowsMore".Translate(list, names.Count - shown).Resolve();
                string line = "LW_Faction_Borders".Translate(list).Resolve();
                bordersMeasured++;
                if (Text.CalcSize(line).x <= width) return line;
            }
            return CountLabel.Of("LW_Faction_BordersCount", names.Count);
        }
    }

    /// <summary>The "Chronicle" main tab: the living world at a glance (news, factions, settlements).</summary>
    public class MainTabWindow_Chronicle : MainTabWindow
    {
        private readonly Page_Region regionPage = new Page_Region();
        private readonly List<ChroniclePage> pages;
        private int current, regionIndex;
        // The Region tab's badge counts the page's cached units at strip-draw time: the page rebuilds them only while it draws.
        private const float BadgeSeconds = 0.5f;
        private int regionBadge = -1;
        private float badgeAt;
        private string regionTabLabel;
        private LoadedLanguage regionTabLanguage;

        public MainTabWindow_Chronicle()
        {
            soundClose = null;
            pages = new List<ChroniclePage> { new Page_News(), regionPage, new Page_Factions(), new Page_Relations(), new Page_Wars(), new Page_Settlements(), new Page_Markets(), new Page_People(), new Page_Legends() };
            regionIndex = pages.IndexOf(regionPage);
            current = regionIndex;
        }

        public override Vector2 RequestedTabSize => new Vector2(1010f, 684f);

        internal bool IsShowing(ChroniclePage page) => ReferenceEquals(pages[current], page);

        /// <summary>The Chronicle tab a jump originated from, for the Region page's matter rows; null when it is not open.</summary>
        internal static MainTabWindow_Chronicle CaptureSourceTab() => Find.WindowStack?.WindowOfType<MainTabWindow_Chronicle>();

        /// <summary>Closes the captured tab only while that same Chronicle is still open; never closes another tab.</summary>
        internal static void EscapeSourceTab(MainTabWindow_Chronicle src)
        {
            if (src != null && Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() == src)
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        }

        /// <summary>A row's jump to the world. The Chronicle closes: the game does that only on the way from a map, and left open it
        /// covers the place and holds back the town's tabs.</summary>
        internal static void Jump(GlobalTargetInfo target)
        {
            if (!target.IsValid) return;
            MainTabWindow_Chronicle source = CaptureSourceTab();
            CameraJumper.TryJumpAndSelect(target);
            EscapeSourceTab(source);
        }

        public void SelectPage(int index)
        {
            current = Mathf.Clamp(index, 0, pages.Count - 1);
            pages[current].OnOpen();
        }

        /// <summary>Opens the page of this type (a link from another page); false when the window has none.</summary>
        internal bool SelectPage<T>() where T : ChroniclePage
        {
            int index = pages.FindIndex(p => p is T);
            if (index < 0) return false;
            SelectPage(index);
            return true;
        }

        public override void PreOpen()
        {
            base.PreOpen();
            pages[current].OnOpen();
            foreach (ChroniclePage page in pages) page.OnWindowOpen();
        }

        public override void DoWindowContents(Rect inRect)
        {
            if (LivingWorldComponent.Instance == null) return;
            RefreshRegionBadge();
            // Use the stock tab graphics without registering the stock delayed hover sounds.
            float width = (inRect.width + (pages.Count - 1) * TabDrawer.TabHoriztonalOverlap) / pages.Count;
            Rect TabRect(int index) => new(inRect.x + index * (width - TabDrawer.TabHoriztonalOverlap), inRect.y + 1f, width, TabDrawer.TabHeight);
            if (!Widgets.ButtonInvisible(TabRect(current), doMouseoverSound: false))
            {
                for (int i = pages.Count - 1; i >= 0; i--)
                {
                    if (i == current || !Widgets.ButtonInvisible(TabRect(i), doMouseoverSound: false)) continue;
                    SelectPage(i);
                    break;
                }
            }
            Text.Anchor = TextAnchor.MiddleCenter;
            Text.Font = GameFont.Small;
            string regionLabel = regionTabLabel ?? pages[regionIndex].Label;
            for (int i = 0; i < pages.Count; i++)
                if (i != current) new TabRecord(i == regionIndex ? regionLabel : pages[i].Label, null, false).Draw(TabRect(i));
            new TabRecord(current == regionIndex ? regionLabel : pages[current].Label, null, true).Draw(TabRect(current));
            Text.Anchor = TextAnchor.UpperLeft;
            Rect body = inRect;
            body.yMin += TabDrawer.TabHeight;
            pages[current].Draw(body.ContractedBy(6f));
        }

        private void RefreshRegionBadge()
        {
            if (!ReferenceEquals(regionTabLanguage, LanguageDatabase.activeLanguage))
            {
                regionTabLanguage = LanguageDatabase.activeLanguage;
                regionTabLabel = null;
                badgeAt = -999f; // a language change retires the cached label: recompute it this frame
            }
            float realNow = Time.realtimeSinceStartup;
            if (realNow - badgeAt < BadgeSeconds) return;
            badgeAt = realNow;
            regionPage.RefreshMatters(Find.TickManager.TicksGame, realNow, force: false, LivingWorldComponent.Instance.chronicle?.Revision ?? -1);
            int total = regionPage.MatterUnitCount;
            if (total == regionBadge) return;
            regionBadge = total;
            regionTabLabel = total > 0 ? "LW_LabelCount".Translate(pages[regionIndex].Label, total).Resolve() : null;
        }
    }

    [HarmonyPatch(typeof(MainTabsRoot), nameof(MainTabsRoot.ToggleTab), typeof(MainButtonDef), typeof(bool))]
    internal static class Patch_ChronicleTabSound
    {
        private static void Prefix(MainTabsRoot __instance, MainButtonDef newTab, ref bool playSound)
        {
            if (newTab?.tabWindowClass == typeof(MainTabWindow_Chronicle)
                || (newTab == null && Find.WindowStack != null && __instance?.OpenTab?.tabWindowClass == typeof(MainTabWindow_Chronicle)))
                playSound = false;
        }
    }

    public class MainButtonWorker_Chronicle : MainButtonWorker_ToggleTab
    {
        public override void DoButton(Rect rect)
        {
            // The main-bar worker registers a separate hover sound from ToggleTab.
            if (Disabled || def.Icon == null)
            {
                base.DoButton(rect);
                return;
            }
            if (Widgets.ButtonTextSubtle(rect, "")) InterfaceTryActivate();
            bool hovered = Mouse.IsOver(rect);
            Vector2 center = rect.center + (hovered ? new Vector2(2f, -2f) : Vector2.zero);
            GUI.DrawTexture(new Rect(center.x - 16f, center.y - 16f, 32f, 32f), def.Icon);
            if (Find.MainTabsRoot.OpenTab != def && !Find.WindowStack.NonImmediateDialogWindowOpen)
                UIHighlighter.HighlightOpportunity(rect, def.cachedHighlightTagClosed);
            if (hovered && !def.description.NullOrEmpty())
                TooltipHandler.TipRegion(rect, def.LabelCap.Colorize(ColorLibrary.Yellow) + "\n\n" + def.description);
        }
    }

    public class Page_News : ChroniclePage
    {
        private enum Filter { All, Notable, Player }

        private Vector2 scroll;
        private Filter filter = Filter.Notable;
        private readonly List<ChronicleEntry> shown = new List<ChronicleEntry>();
        // Grouped rows are a display-only collapse of shown (the chips still count entries); nothing here is saved.
        private readonly List<FeedRow> rows = new List<FeedRow>();
        private readonly HashSet<(int faction, Quadrum quadrum, int dayOfYear, int year)> openedGroups = new HashSet<(int faction, Quadrum quadrum, int dayOfYear, int year)>();
        // The game's own fold glyphs (TexButton.Reveal/Collapse) are drawn 18x18 by Listing_Tree; group members indent by the same.
        private const float FoldIndent = 18f;
        private ChronicleLog builtLog;
        private int builtRevision = -1;
        private Filter builtFilter;
        private int allCount, notableCount, playerCount;
        private static readonly Filter[] chipOrder = { Filter.All, Filter.Notable, Filter.Player };
        // The chip labels and their measured widths are built in Rebuild (the counts change there, and a language
        // change retires them); Draw allocates nothing per frame that is not cached, like the page's neighbours.
        private readonly string[] chipText = new string[chipOrder.Length];
        private readonly float[] chipWidth = new float[chipOrder.Length];
        private LoadedLanguage chipsLanguage;

        public override string Label => "LW_Tab_News".Translate();

        public override void OnOpen() => builtLog = null;

        public override void Draw(Rect rect)
        {
            ChronicleLog log = LivingWorldComponent.Instance.chronicle;
            if (builtLog != log || builtRevision != log.Revision || builtFilter != filter
                || !ReferenceEquals(chipsLanguage, LanguageDatabase.activeLanguage)) Rebuild(log);
            Rect top = rect.TopPartPixels(30f);
            float cx = top.x;
            for (int i = 0; i < chipOrder.Length; i++)
            {
                Filter chip = chipOrder[i];
                string text = chipText[i];
                var button = new Rect(cx, top.y, chipWidth[i], top.height);
                if (Widgets.ButtonText(button, text, doMouseoverSound: false) && filter != chip)
                {
                    filter = chip;
                    builtLog = null;
                }
                if (filter == chip) Widgets.DrawHighlightSelected(button);
                cx = button.xMax + 4f;
            }
            Text.Anchor = TextAnchor.MiddleRight;
            Widgets.Label(top.RightPartPixels(300f), CountLabel.Of("LW_NewsCount", log.Count));
            Text.Anchor = TextAnchor.UpperLeft;
            Rect list = rect;
            list.yMin += 36f;
            const float rowH = 46f;
            var view = new Rect(0f, 0f, list.width - 16f, rows.Count * rowH);
            Widgets.BeginScrollView(list, ref scroll, view);
            int first = Mathf.Max(0, (int)(scroll.y / rowH) - 1);
            int last = Mathf.Min(rows.Count, first + (int)(list.height / rowH) + 3);
            for (int i = first; i < last; i++)
            {
                FeedRow row = rows[i];
                Rect rowRect = new Rect(0f, i * rowH, view.width, rowH - 2f);
                if (row.entry != null) DrawEntry(rowRect, row.entry, i, indent: row.indent);
                else DrawRepelGroup(rowRect, row, i);
            }
            Widgets.EndScrollView();
            // Empty log: what fills it. Filtered to nothing: say so (drawn over the scroll view).
            if (shown.Count == 0)
                Widgets.Label(new Rect(10f, list.y + 8f, list.width - 20f, 30f), log.Count == 0 ? "LW_News_EmptyHint".Translate() : "LW_News_FilterEmpty".Translate());
        }

        /// <summary>One row of the feed (also the Region page's): date, text, a bar for major or your own events, a click jumps
        /// to where it happened. The text is the entry's own plus the home ending of its town, when a colonist came from there.</summary>
        internal static void DrawEntry(Rect row, ChronicleEntry e, int i, bool fullText = false, GlobalTargetInfo? jumpTarget = null, float indent = 0f)
        {
            if (i % 2 == 0) Widgets.DrawLightHighlight(row);
            if (e.def.importance == ChronicleImportance.Major) Widgets.DrawBoxSolid(row.LeftPartPixels(4f), new Color(0.9f, 0.6f, 0.2f));
            else if (e.involvesPlayer) Widgets.DrawBoxSolid(row.LeftPartPixels(4f), new Color(0.3f, 0.7f, 1f));
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(row.x + 10f + indent, row.y, 220f, 18f), e.DateString);
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            float textWidth = row.width - 20f - indent;
            // The Why? button sits at the row's right end, on the date line, when the entry has an answer; the text makes room for it.
            var whyAt = new Rect(row.xMax - Dialog_Why.ButtonWidth - 10f, row.y + 1f, Dialog_Why.ButtonWidth, 20f);
            bool why = Dialog_Why.Button(whyAt, e);
            if (why) textWidth -= Dialog_Why.ButtonWidth + 6f;
            string text = Roots.Display(e);
            Widgets.Label(new Rect(row.x + 10f + indent, row.y + 16f, textWidth, row.height - 14f), fullText ? text : text.Truncate(textWidth));
            if (Mouse.IsOver(row))
            {
                Widgets.DrawHighlight(row);
                if (!why || !Mouse.IsOver(whyAt)) TooltipHandler.TipRegion(row, text); // the button has its own tip
            }
            if (Widgets.ButtonInvisible(row, doMouseoverSound: false) && (jumpTarget ?? e.Target) is { IsValid: true } target)
                MainTabWindow_Chronicle.Jump(target);
        }

        internal static bool PassesNotableFilter(ChronicleEntry entry) =>
            entry?.def is ChronicleEventDef def && (def.importance != ChronicleImportance.Minor || entry.involvesPlayer);

        // Quiet records concern the player without earning renown.
        internal static bool PassesPlayerFilter(ChronicleEntry e) => e.involvesPlayer
            || e.def == LWChronicleDefOf.LW_MerchantsSetOut || e.def == LWChronicleDefOf.LW_VisitorsSetOut
            || e.def == LWChronicleDefOf.LW_PrisonerTaken || e.def == LWChronicleDefOf.LW_TributeCame;

        private int ChipCount(Filter chip) => chip switch { Filter.All => allCount, Filter.Notable => notableCount, _ => playerCount };

        private void Rebuild(ChronicleLog log)
        {
            shown.Clear();
            allCount = notableCount = playerCount = 0;
            for (int i = log.entries.Count - 1; i >= 0; i--)
            {
                ChronicleEntry e = log.entries[i];
                if (e == null) continue;
                allCount++;
                bool notable = PassesNotableFilter(e);
                bool player = PassesPlayerFilter(e);
                if (notable) notableCount++;
                if (player) playerCount++;
                if (filter == Filter.Notable && !notable) continue;
                if (filter == Filter.Player && !player) continue;
                shown.Add(e);
            }
            BuildRows();
            builtLog = log;
            builtRevision = log.Revision;
            builtFilter = filter;
            // The chips carry these counts: build their labels and measure them here, not on every draw.
            chipsLanguage = LanguageDatabase.activeLanguage;
            for (int i = 0; i < chipOrder.Length; i++)
            {
                chipText[i] = "LW_LabelCount".Translate(("LW_NewsChip_" + chipOrder[i]).Translate().Resolve(), ChipCount(chipOrder[i])).Resolve();
                chipWidth[i] = Text.CalcSize(chipText[i]).x + 20f;
            }
        }

        /// <summary>One drawn row: a lone entry, or a counted group of repulses with its members kept for expansion.</summary>
        private sealed class FeedRow
        {
            internal ChronicleEntry entry;
            internal List<ChronicleEntry> repels;
            internal (int faction, Quadrum quadrum, int dayOfYear, int year) key;
            internal bool open;
            internal float indent;
        }

        /// <summary>One counted row per faction and game day across the whole feed;
        /// one group per key keeps the opened set unambiguous.</summary>
        private void BuildRows()
        {
            rows.Clear();
            var keys = new (int faction, Quadrum quadrum, int dayOfYear, int year)[shown.Count];
            var isRepel = new bool[shown.Count];
            var groups = new Dictionary<(int faction, Quadrum quadrum, int dayOfYear, int year), List<ChronicleEntry>>();
            for (int i = 0; i < shown.Count; i++)
            {
                if (!RepelGroupKey(shown[i], out keys[i])) continue;
                isRepel[i] = true;
                if (!groups.TryGetValue(keys[i], out List<ChronicleEntry> members)) groups[keys[i]] = members = new List<ChronicleEntry>();
                members.Add(shown[i]);
            }
            var emitted = new HashSet<(int faction, Quadrum quadrum, int dayOfYear, int year)>();
            for (int i = 0; i < shown.Count; i++)
            {
                ChronicleEntry e = shown[i];
                if (!isRepel[i] || groups[keys[i]].Count == 1)
                {
                    rows.Add(new FeedRow { entry = e });
                    continue;
                }
                if (!emitted.Add(keys[i])) continue; // the group's counted row is emitted once, at its newest member
                bool open = openedGroups.Contains(keys[i]);
                rows.Add(new FeedRow { repels = groups[keys[i]], key = keys[i], open = open });
                if (open)
                    foreach (ChronicleEntry m in groups[keys[i]]) rows.Add(new FeedRow { entry = m, indent = FoldIndent });
            }
        }

        /// <summary>The group key of a repelled attack: its attacker faction and the calendar date its row shows, from the
        /// same GenDate calls DateFullStringAt renders: Year casts to float, so a floored tick day would merge different dates.</summary>
        internal static bool RepelGroupKey(ChronicleEntry e, out (int faction, Quadrum quadrum, int dayOfYear, int year) key)
        {
            key = default;
            if (e == null || e.defName != "LW_AttackRepelled" || e.factionB < 0) return false;
            if (string.IsNullOrEmpty(LivingWorldComponent.Instance?.FactionById(e.factionB)?.Name)) return false;
            Vector2 ll = Territory.LayerOf(e.tile) != null ? Find.WorldGrid.LongLatOf(e.tile) : Vector2.zero;
            key = (e.factionB, GenDate.Quadrum(e.ticksAbs, ll.x), GenDate.DayOfYear(e.ticksAbs, ll.x), GenDate.Year(e.ticksAbs, ll.x));
            return true;
        }

        private void DrawRepelGroup(Rect row, FeedRow g, int i)
        {
            if (i % 2 == 0) Widgets.DrawLightHighlight(row);
            if (g.repels.Exists(e => e.involvesPlayer)) Widgets.DrawBoxSolid(row.LeftPartPixels(4f), new Color(0.3f, 0.7f, 1f));
            GUI.DrawTexture(new Rect(row.x + 8f, row.y + (row.height - FoldIndent) / 2f, FoldIndent, FoldIndent),
                g.open ? TexButton.Collapse : TexButton.Reveal);
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(row.x + 10f + FoldIndent, row.y, 220f, 18f), g.repels[0].DateString);
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            string faction = LivingWorldComponent.Instance.FactionById(g.key.faction)?.Name ?? "";
            string text = "LW_NewsRepelledGroup".Translate(g.repels.Count.Named("COUNT"), faction.Named("FACTION")).Resolve();
            float textWidth = row.width - 20f - FoldIndent;
            Widgets.Label(new Rect(row.x + 10f + FoldIndent, row.y + 16f, textWidth, row.height - 14f), text.Truncate(textWidth));
            if (Mouse.IsOver(row))
            {
                Widgets.DrawHighlight(row);
                TooltipHandler.TipRegion(row, text + "\n\n"
                    + (g.open ? "LW_NewsRepelledClose" : "LW_NewsRepelledOpen").Translate(g.repels.Count.Named("COUNT")).Resolve());
            }
            if (Widgets.ButtonInvisible(row, doMouseoverSound: false))
            {
                if (!openedGroups.Remove(g.key)) openedGroups.Add(g.key);
                builtLog = null;
            }
        }
    }

    public partial class Page_Factions : ChroniclePage
    {
        private Vector2 scroll;
        private readonly List<Faction> bordering = new List<Faction>();

        /// <summary>The loadID of a faction whose card the next draw scrolls into view (set by a link from the Legends page,
        /// cleared by the draw).</summary>
        internal static int pendingFocus = -1;
        /// <summary>The faction the last focus put in view (the tour reads it).</summary>
        internal int focusedFaction = -1;

        private readonly Dictionary<int, string> news = new();
        private ChronicleLog newsLog;
        private int newsRevision = -1;

        public override string Label => "LW_Tab_Factions".Translate();

        internal string NewsFor(LivingWorldComponent comp, Faction faction)
        {
            if (!FactionNews.IsLive(comp, faction)) return FactionNews.Quiet;
            ChronicleLog log = comp.chronicle;
            if (newsLog != log || newsRevision != (log?.Revision ?? -1))
            {
                FactionNews.Rebuild(log, news);
                newsLog = log;
                newsRevision = log?.Revision ?? -1;
            }
            return news.GetValueOrDefault(faction.loadID) ?? FactionNews.Quiet;
        }

        /// <summary>The right-hand column of a row: the relations text above and the buttons on a strip under it (Diplomacy at
        /// the right end, Profile left of it); the strip is kept while either button shows.</summary>
        internal static void StripRects(Rect inner, float rx, float detailsBottom, bool diplomacy, bool profile, out Rect relations, out Rect diplomacyRect, out Rect profileRect)
        {
            relations = new Rect(rx, inner.y, inner.xMax - rx, detailsBottom - inner.y - (diplomacy || profile ? 28f : 0f));
            diplomacyRect = new Rect(inner.xMax - 120f, detailsBottom - 28f, 120f, 26f);
            profileRect = diplomacy ? new Rect(diplomacyRect.x - 4f - 90f, diplomacyRect.y, 90f, 26f) : diplomacyRect;
        }

        internal static string SplitDispositionLine(FactionState fs)
        {
            if (Tuning.Inert || fs == null || fs.splitDisposition == SplitDisposition.None ||
                !FactionState.IsSimulated(fs.faction) || !FactionNews.IsLive(LivingWorldComponent.Instance, fs.faction)) return null;
            return "LW_SplitDisposition_Line".Translate(("LW_SplitDisposition_" + fs.splitDisposition).Translate()).Resolve();
        }

        private static string SplitTooltip(FactionState fs)
        {
            bool sender = fs.splitDisposition != SplitDisposition.Expansionist &&
                (Find.WorldGrid?.Surface is not { IsRootSurface: true } surface || Territory.LayerOf(fs.splitOriginTile) != surface);
            return ("LW_SplitDisposition_" + fs.splitDisposition + (sender ? "SenderDesc" : "Desc")).Translate().Resolve();
        }

        public override void Draw(Rect rect)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            RefreshRulerGoals(TraceContext.Live?.chronicle);
            if (comp?.factionStates == null || comp.world != Find.World) return;
            var states = new List<FactionState>();
            foreach (FactionState fs in comp.factionStates)
                if (FactionNews.IsLive(comp, fs?.faction)) states.Add(fs);
            var totals = new Dictionary<Faction, (int towns, float population, float strength)>();
            foreach (var town in LiveSettlements())
            {
                Faction owner = town.Settlement.Faction;
                var total = totals.GetValueOrDefault(owner);
                totals[owner] = (total.towns + 1, total.population + town.population, total.strength + town.garrison);
            }
            states.SortByDescending(fs => totals.GetValueOrDefault(fs.faction).strength);
            // A line more under each faction while the faiths are on (Ideology): the rows are as they always were otherwise.
            // And one more while the peoples are on (Biotech).
            float detailsHeight = 96f + (Dlc.Faiths ? 16f : 0f) + (Dlc.Xenotypes ? 16f : 0f);
            const float nameW = 360f, statsW = 190f;
            float width = rect.width - 16f, totalHeight = 0f;
            var reports = new (string outcome, float outcomeHeight, string succession, float successionHeight,
                string news, float newsHeight, string split, float splitHeight, string legacy, float legacyHeight, float rulerExtra, float cardHeight)[states.Count];
            bool traceSplits = Testing.UiTour.ExpectsTraceRepaint(this);
            long splitTicks = 0;
            int painted = -1;
            float focusTop = -1f;
            Text.Font = GameFont.Tiny;
            float twoLines = Text.CalcHeight("A\nA", nameW);
            Text.Font = GameFont.Small;
            float Height(string label) => label == null ? 0f : Text.CalcHeight(label, width - 12f);
            // The room a ruler's name, temperament and goal take beyond the two lines every card has.
            float RulerExtra(string label)
            {
                if (label == null) return 0f;
                Text.Font = GameFont.Tiny;
                float extra = Mathf.Max(0f, Text.CalcHeight(label, nameW) - twoLines);
                Text.Font = GameFont.Small;
                return extra;
            }
            for (int i = 0; i < states.Count; i++)
            {
                string report = NewsFor(comp, states[i].faction);
                var (outcome, succession) = RulerHistoryLabels(comp, states[i], ref report);
                long started = traceSplits ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                string split = SplitDispositionLine(states[i]);
                string legacy = split == null ? null : LegacyLine(comp, states[i]);
                float splitHeight = Height(split), legacyHeight = Height(legacy);
                if (traceSplits) splitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
                float outcomeHeight = Height(outcome), successionHeight = Height(succession), newsHeight = Height(report);
                float rulerExtra = RulerExtra(CurrentRulerLine(comp, states[i]));
                float cardHeight = detailsHeight + rulerExtra + RadioStripHeight + outcomeHeight + successionHeight + newsHeight + splitHeight + legacyHeight + 10f;
                reports[i] = (outcome, outcomeHeight, succession, successionHeight, report, newsHeight, split, splitHeight, legacy, legacyHeight, rulerExtra, cardHeight);
                if (states[i].faction.loadID == pendingFocus) focusTop = totalHeight;
                totalHeight += cardHeight;
            }
            if (pendingFocus >= 0)
            {
                // A faction without a card (fallen, or gone) leaves the page where it was.
                if (focusTop >= 0f)
                {
                    scroll.y = Mathf.Clamp(focusTop, 0f, Mathf.Max(0f, totalHeight - rect.height));
                    focusedFaction = pendingFocus;
                }
                pendingFocus = -1;
            }
            var view = new Rect(0f, 0f, width, totalHeight);
            float y = 0f;
            Faction player = Faction.OfPlayer;
            RadioSample radio = PreviewRadio();
            Widgets.BeginScrollView(rect, ref scroll, view);
            for (int i = 0; i < states.Count; i++)
            {
                FactionState fs = states[i];
                Faction f = fs.faction;
                var (outcome, outcomeHeight, succession, successionHeight, report, reportHeight, split, splitHeight, legacy, legacyHeight, rulerExtra, rowHeight) = reports[i];
                var row = new Rect(0f, y, view.width, rowHeight - 4f);
                y += rowHeight;
                if (row.y >= scroll.y + rect.height || row.yMax <= scroll.y) continue; // outside the scroll view
                Widgets.DrawMenuSection(row);
                Rect inner = row.ContractedBy(6f);
                var icon = new Rect(inner.x, inner.y, 42f, 42f);
                GUI.color = f.Color;
                if (f.def.FactionIcon != null) GUI.DrawTexture(icon, f.def.FactionIcon);
                GUI.color = Color.white;
                float x = icon.xMax + 8f;
                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(x, inner.y - 2f, nameW - 30f, 30f), f.Name.Truncate(nameW - 30f));
                if (f.loadID == focusedFaction && Testing.UiTour.ExpectsTraceRepaint(this) && row.y >= scroll.y && row.yMax <= scroll.y + rect.height)
                    Testing.UiTour.TraceRepaint(this, new[] { "focus:" + f.loadID });
                Text.Font = GameFont.Small;
                FollowButton.Draw(new Rect(x + nameW - 26f, inner.y, 24f, 24f), FollowKind.Faction, f.loadID, f.Name, doMouseoverSound: false);
                var traits = new List<string>();
                foreach (FactionTraitDef t in fs.traits) traits.Add(t.label);
                GUI.color = new Color(0.8f, 0.8f, 0.8f);
                var traitRect = new Rect(x, inner.y + 26f, nameW, 22f);
                string character = $"{KnowHow.Label(fs)} · {string.Join(", ", traits)}", characterShown = character.Truncate(nameW);
                Widgets.Label(traitRect, characterShown);
                if (characterShown != character) TooltipHandler.TipRegion(traitRect, character);
                if (CurrentRulerLine(comp, fs) is string ruler)
                {
                    // Two lines for the ruler (name and temperament, then the goal), more when they are long; the full text in the tooltip too.
                    var rulerRect = new Rect(x, inner.y + 46f, nameW, 40f + rulerExtra);
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(rulerRect, ruler);
                    Text.Font = GameFont.Small;
                    TooltipHandler.TipRegion(rulerRect, ruler);
                }
                GUI.color = Color.white;
                float cx = x + nameW + 10f;
                var total = totals.GetValueOrDefault(f);
                var (holdings, strength) = HoldingLines(f, total.towns, total.population, total.strength);
                Widgets.Label(new Rect(cx, inner.y, statsW, 22f), holdings);
                Widgets.Label(new Rect(cx, inner.y + 20f, statsW, 22f), strength);
                var treasuryRect = new Rect(cx, inner.y + 40f, statsW, 22f);
                Widgets.Label(treasuryRect, "LW_Faction_Treasury".Translate(Mathf.RoundToInt(fs.treasury)));
                if (!Tuning.Inert && Tuning.T != null && Tuning.T.courtSpendRate > 0f)
                    TooltipHandler.TipRegion(treasuryRect, "LW_Faction_CourtSpend".Translate().Resolve());
                if (Territory.Ready)
                {
                    // Whose land touches this faction's (the tooltip has the length of each border).
                    Territory.Bordering(f, bordering);
                    var names = new List<string>();
                    var detail = new List<string>();
                    foreach (Faction o in bordering)
                    {
                        names.Add(o.Name);
                        detail.Add($"{o.Name}: {Territory.SharedBorder(f, o)}");
                    }
                    string line = names.Count == 0 ? "LW_Faction_BordersNone".Translate().Resolve() : BordersLine(names, statsW);
                    var borderRect = new Rect(cx, inner.y + 60f, statsW, 22f);
                    Widgets.Label(borderRect, line);
                    if (names.Count > 0) TooltipHandler.TipRegion(borderRect, string.Join("\n", detail));
                }
                // The live rows can open before the simulation's settlement lists are available.
                bool mixAvailable = total.towns == 0 || fs.settlements.Count > 0;
                if (mixAvailable && Faiths.FactionLine(fs) is string faith)
                {
                    var faithRect = new Rect(x, inner.y + 80f + rulerExtra, nameW + statsW + 10f, 18f);
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(faithRect, faith.Truncate(faithRect.width));
                    Text.Font = GameFont.Small;
                    TooltipHandler.TipRegion(faithRect, faith);
                }
                if (mixAvailable && Peoples.FactionLine(fs) is string peoples)
                {
                    var peoplesRect = new Rect(x, inner.y + 80f + rulerExtra + (Dlc.Faiths ? 16f : 0f), nameW + statsW + 10f, 18f);
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(peoplesRect, peoples.Truncate(peoplesRect.width));
                    Text.Font = GameFont.Small;
                    TooltipHandler.TipRegion(peoplesRect, peoples);
                }
                float rx = cx + statsW + 10f;
                bool button = PlayerDiplomacy.Enabled && !f.def.permanentEnemy && f.HasGoodwill;
                // Every listed row has a card; the room under the details is kept for the buttons that show.
                bool profile = FactionNews.IsLive(comp, f);
                var enemies = new List<string>();
                foreach (FactionState o in states)
                    if (o.faction != f && f.RelationWith(o.faction, allowNull: true)?.kind == FactionRelationKind.Hostile) enemies.Add(o.faction.Name);
                string rel;
                if (f.def.permanentEnemy) rel = "LW_Faction_HostileToAll".Translate().Resolve();
                else if (enemies.Count == 0 && Page_Wars.BornEnemyFightWithinYear(comp, f))
                    rel = "LW_Faction_BornEnemyFight".Translate().Resolve();
                else rel = enemies.Count == 0 ? "LW_Faction_AtPeace".Translate().Resolve() : "LW_Faction_HostileTo".Translate(string.Join(", ", enemies)).Resolve();
                float detailsBottom = row.y + detailsHeight + rulerExtra;
                StripRects(inner, rx, detailsBottom, button, profile, out Rect relRect, out Rect dipRect, out Rect profileRect);
                Text.Font = GameFont.Tiny;
                var relation = player == null ? null : f.RelationWith(player, allowNull: true);
                int? cap = relation == null ? null : PlayerDiplomacy.PreviewGoodwillCap(f);
                string mood = relation == null ? "" : cap.HasValue
                    ? "LW_Faction_PlayerRelation".Translate(relation.kind.GetLabelCap(), Mathf.Min(relation.baseGoodwill, cap.Value).ToStringWithSign())
                    : "LW_Faction_PlayerRelationNoGoodwill".Translate(relation.kind.GetLabelCap());
                if (fs.warWeariness >= 0.4f)
                    mood += (mood.Length == 0 ? "" : " · ") + "LW_Faction_WarWeary".Translate(fs.warWeariness.ToStringPercent());
                Grievance worst = null;
                foreach (Grievance g in fs.grievances)
                    if (g.otherFactionId == player?.loadID && g.amount >= 5f && (worst == null || g.amount > worst.amount)) worst = g;
                if (worst != null) mood += "\n" + "LW_Faction_GrudgeVsYou".Translate(worst.reason);
                if (Tributaries.FactionLine(f) is string freeTown) mood += "\n" + freeTown;
                if (PlayerDiplomacy.EnvoyTo(f) is WorldParty envoy) mood += "\n" + PlayerDiplomacy.EnvoyStatus(envoy);
                string relText = rel + "\n" + mood;
                Widgets.Label(relRect, relText);
                Signposts.RelationTip(relRect, relText, f);
                Text.Font = GameFont.Small;
                if (button && Widgets.ButtonText(dipRect, "LW_Dipl_Button".Translate(), doMouseoverSound: false))
                    Find.WindowStack.Add(new Dialog_Diplomacy(f));
                if (profile)
                {
                    if (Widgets.ButtonText(profileRect, "LW_Profile_Button".Translate(), doMouseoverSound: false)) Dialog_FactionProfile.Open(f);
                    TooltipHandler.TipRegion(profileRect, "LW_Profile_ButtonTip".Translate(f.Name));
                }
                if (split != null)
                {
                    long started = traceSplits ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    var label = new Rect(inner.x, detailsBottom, inner.width, splitHeight);
                    Widgets.Label(label, split);
                    TooltipHandler.TipRegion(label, SplitTooltip(fs));
                    if (legacy != null)
                    {
                        // The breakaway's earliest recorded settlement wraps beside the disposition (a retained example, not a live split).
                        var legacyLabel = new Rect(inner.x, detailsBottom + splitHeight, inner.width, legacyHeight);
                        Widgets.Label(legacyLabel, legacy);
                        TooltipHandler.TipRegion(legacyLabel, legacy);
                        detailsBottom += legacyHeight;
                    }
                    if (traceSplits)
                    {
                        splitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
                        if (row.y >= scroll.y && label.yMax <= scroll.y + rect.height) painted = i;
                    }
                    detailsBottom += splitHeight;
                }
                DrawRadio(new Rect(inner.x, detailsBottom, inner.width, 28f), f, radio);
                detailsBottom += RadioStripHeight;
                if (outcome != null)
                {
                    Widgets.Label(new Rect(inner.x, detailsBottom, inner.width, outcomeHeight), outcome);
                    if (Testing.UiTour.ExpectsTraceRepaint(this) && detailsBottom >= scroll.y && detailsBottom + outcomeHeight <= scroll.y + rect.height)
                        Testing.UiTour.TraceRepaint(this, new[] { outcome });
                }
                float successionTop = detailsBottom + outcomeHeight;
                if (succession != null) Widgets.Label(new Rect(inner.x, successionTop, inner.width, successionHeight), succession);
                if (report != null) Widgets.Label(new Rect(inner.x, successionTop + successionHeight, inner.width, reportHeight), report);
            }
            if (painted >= 0)
                Testing.UiTour.TraceRepaint(this, new[] { states[painted].factionId.ToString(), reports[painted].split, splitTicks.ToString(), states.Count.ToString() });
            Widgets.EndScrollView();
        }
    }

    public class Page_Settlements : ChroniclePage
    {
        private enum SortBy { Name, Faction, Population, Prosperity, Garrison, Distance }

        internal static float Distance(Map home, Settlement town) => home == null || home.Tile.Layer != town.Tile.Layer
            ? float.PositiveInfinity : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, town.Tile);

        internal const string NoDistance = "—";

        internal static string DistanceText(Map home, Settlement town)
        {
            float tiles = Distance(home, town);
            return float.IsInfinity(tiles) ? NoDistance : tiles.ToString("F0");
        }

        private Vector2 scroll;
        private SortBy sort = SortBy.Population;
        private bool descending = true;
        private readonly List<CompSettlementLife> rows = new List<CompSettlementLife>();
        // The order is rebuilt only when the sort, its direction, the set of towns, the day, the world or the home map changed.
        private SortBy sortedBy;
        private bool sortedDescending;
        private int sortedCount = -1;
        private int sortedDay = -1;
        private World sortedWorld;
        private Map sortedHome;
        private readonly HashSet<CompSettlementLife> sortedSet = new();
        private readonly List<CompSettlementLife> live = new List<CompSettlementLife>();
        private static LoadedLanguage distTipLanguage;
        private static string distTip;

        public override string Label => "LW_Tab_Settlements".Translate();

        public override void OnOpen() => scroll = Vector2.zero;

        public override void Draw(Rect rect)
        {
            if (!ReferenceEquals(distTipLanguage, LanguageDatabase.activeLanguage))
            {
                distTipLanguage = LanguageDatabase.activeLanguage;
                distTip = "LW_Col_DistanceTip".Translate().Resolve();
            }
            live.Clear();
            foreach (CompSettlementLife s in LiveSettlements()) live.Add(s);
            Map home = Neighbourhood.Home;
            int today = SimClock.Now / GenDate.TicksPerDay;
            bool setUnchanged = live.Count == sortedCount;
            if (setUnchanged)
                foreach (CompSettlementLife s in live)
                    if (!sortedSet.Contains(s)) { setUnchanged = false; break; }
            if (!setUnchanged || sortedBy != sort || sortedDescending != descending || sortedDay != today
                || !ReferenceEquals(sortedWorld, Find.World) || !ReferenceEquals(sortedHome, home))
            {
                rows.Clear();
                rows.AddRange(live);
                float Dist(CompSettlementLife s) => Distance(home, s.Settlement);
                switch (sort)
                {
                    case SortBy.Name: rows.SortBy(s => s.Settlement.Label); break;
                    case SortBy.Faction: rows.SortBy(s => s.Settlement.Faction.Name); break;
                    case SortBy.Population: rows.SortBy(s => s.population); break;
                    case SortBy.Prosperity: rows.SortBy(s => s.prosperity); break;
                    case SortBy.Garrison: rows.SortBy(s => s.garrison); break;
                    case SortBy.Distance: rows.SortBy(Dist); break;
                }
                if (descending) rows.Reverse();
                sortedBy = sort;
                sortedDescending = descending;
                sortedCount = rows.Count;
                sortedDay = today;
                sortedWorld = Find.World;
                sortedHome = home;
                sortedSet.Clear();
                foreach (CompSettlementLife r in rows) sortedSet.Add(r);
            }
            float[] cols = { 190f, 190f, 100f, 90f, 110f, 80f, 70f };
            string[] heads = { "LW_Col_Name", "LW_Col_Faction", "LW_Col_Population", "LW_Col_Prosperity", "LW_Col_Specialty", "LW_Col_Garrison", "LW_Col_Distance" };
            SortBy?[] sorts = { SortBy.Name, SortBy.Faction, SortBy.Population, SortBy.Prosperity, null, SortBy.Garrison, SortBy.Distance };
            float x = rect.x;
            for (int c = 0; c < cols.Length; c++)
            {
                var h = new Rect(x, rect.y, cols[c], 24f);
                Widgets.Label(h, heads[c].Translate());
                if (sorts[c].HasValue && Widgets.ButtonInvisible(h, doMouseoverSound: false))
                {
                    if (sort == sorts[c].Value) descending = !descending;
                    else
                    {
                        sort = sorts[c].Value;
                        descending = true;
                    }
                }
                x += cols[c];
            }
            Widgets.Label(new Rect(x, rect.y, rect.xMax - x, 24f), "LW_Col_Needs".Translate());
            Rect list = rect;
            list.yMin += 26f;
            const float rowH = 24f;
            var view = new Rect(0f, 0f, list.width - 16f, rows.Count * rowH);
            Widgets.BeginScrollView(list, ref scroll, view);
            // The row height is fixed: rows outside the scroll view keep their space but draw nothing.
            int first = Mathf.Clamp(Mathf.FloorToInt(scroll.y / rowH), 0, rows.Count);
            int last = Mathf.Min(rows.Count, Mathf.CeilToInt((scroll.y + list.height) / rowH));
            for (int i = first; i < last; i++)
            {
                CompSettlementLife s = rows[i];
                var row = new Rect(0f, i * rowH, view.width, rowH);
                if (i % 2 == 0) Widgets.DrawLightHighlight(row);
                float cx = 0f;
                string[] vals =
                {
                    s.Settlement.Label, s.Settlement.Faction.Name, $"{s.Tier.label} {Mathf.RoundToInt(s.population)}",
                    s.prosperity.ToStringPercent(), s.HasEconomyProfile ? s.specialty?.specialtyLabel ?? "-" : string.Empty,
                    Mathf.RoundToInt(s.garrison).ToString(),
                    DistanceText(home, s.Settlement),
                };
                for (int c = 0; c < cols.Length; c++)
                {
                    if (c == 1) GUI.color = s.Settlement.Faction.Color;
                    var cell = new Rect(cx, row.y, cols[c], rowH);
                    string shown = vals[c].Truncate(cols[c] - 4f);
                    Widgets.Label(cell, shown);
                    GUI.color = Color.white;
                    if (c == 0) TownLink.Over(cell, shown, s.Settlement);
                    if (c == 6 && vals[c] == NoDistance) TooltipHandler.TipRegion(cell, distTip);
                    cx += cols[c];
                }
                if (s.HasEconomyProfile)
                    Widgets.Label(new Rect(cx, row.y, row.width - cx, rowH), NeedsSummary(s).Truncate(row.width - cx));
                if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                if (Widgets.ButtonInvisible(row, doMouseoverSound: false)) MainTabWindow_Chronicle.Jump(s.Settlement);
            }
            Widgets.EndScrollView();
        }

        private static string NeedsSummary(CompSettlementLife s)
        {
            var parts = new List<string>();
            foreach (CommodityDef c in Commodities.All)
            {
                float f = s.PriceFactor(c);
                if (f >= 1.4f) parts.Add($"{c.label} ×{f:F1}");
            }
            return parts.Count == 0 ? "-" : string.Join(", ", parts);
        }
    }
}
