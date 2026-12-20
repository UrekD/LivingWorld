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
        /// <summary>The window opens, on this page or not: a page that keeps state across page switches clears it here (after <see cref="OnOpen"/> of the page shown).</summary>
        public virtual void OnWindowOpen() { }

        internal static IEnumerable<CompSettlementLife> LiveSettlements()
        {
            if (Find.World?.worldObjects?.Settlements is not { } towns) yield break;
            foreach (var town in towns)
                if (town?.GetComponent<CompSettlementLife>() is { Active: true } life) yield return life;
        }
    }

    /// <summary>The "Chronicle" main tab: the living world at a glance (news, factions, settlements).</summary>
    public class MainTabWindow_Chronicle : MainTabWindow
    {
        private readonly List<ChroniclePage> pages = new List<ChroniclePage> { new Page_News(), new Page_Region(), new Page_Factions(), new Page_Relations(), new Page_Wars(), new Page_Settlements(), new Page_Markets(), new Page_People(), new Page_Legends() };
        private int current;

        public MainTabWindow_Chronicle() => soundClose = null;

        public override Vector2 RequestedTabSize => new Vector2(1010f, 684f);

        internal bool IsShowing(ChroniclePage page) => ReferenceEquals(pages[current], page);

        /// <summary>v0.4 4.6 C1: the Chronicle tab a jump originated from, for the Region page's matter rows; null when it is not open.</summary>
        internal static MainTabWindow_Chronicle CaptureSourceTab() => Find.WindowStack?.WindowOfType<MainTabWindow_Chronicle>();

        /// <summary>Closes the captured tab only while that same Chronicle is still open; never closes another tab.</summary>
        internal static void EscapeSourceTab(MainTabWindow_Chronicle src)
        {
            if (src != null && Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() == src)
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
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
            for (int i = 0; i < pages.Count; i++)
                if (i != current) new TabRecord(pages[i].Label, null, false).Draw(TabRect(i));
            new TabRecord(pages[current].Label, null, true).Draw(TabRect(current));
            Text.Anchor = TextAnchor.UpperLeft;
            Rect body = inRect;
            body.yMin += TabDrawer.TabHeight;
            pages[current].Draw(body.ContractedBy(6f));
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
        private ChronicleLog builtLog;
        private int builtRevision = -1;
        private Filter builtFilter;

        public override string Label => "LW_Tab_News".Translate();

        public override void OnOpen() => builtLog = null;

        public override void Draw(Rect rect)
        {
            ChronicleLog log = LivingWorldComponent.Instance.chronicle;
            Rect top = rect.TopPartPixels(30f);
            if (Widgets.ButtonText(top.LeftPartPixels(220f), ("LW_NewsFilter_" + filter).Translate(), doMouseoverSound: false))
            {
                filter = (Filter)(((int)filter + 1) % 3);
                builtLog = null;
            }
            Text.Anchor = TextAnchor.MiddleRight;
            Widgets.Label(top.RightPartPixels(300f), CountLabel.Of("LW_NewsCount", log.Count));
            Text.Anchor = TextAnchor.UpperLeft;
            if (builtLog != log || builtRevision != log.Revision || builtFilter != filter) Rebuild(log);
            Rect list = rect;
            list.yMin += 36f;
            const float rowH = 46f;
            var view = new Rect(0f, 0f, list.width - 16f, shown.Count * rowH);
            Widgets.BeginScrollView(list, ref scroll, view);
            int first = Mathf.Max(0, (int)(scroll.y / rowH) - 1);
            int last = Mathf.Min(shown.Count, first + (int)(list.height / rowH) + 3);
            for (int i = first; i < last; i++)
            {
                DrawEntry(new Rect(0f, i * rowH, view.width, rowH - 2f), shown[i], i);
            }
            Widgets.EndScrollView();
        }

        /// <summary>One row of the feed (also the Region page's): date, text, a bar for major or your own events, a click jumps to where it happened.</summary>
        internal static void DrawEntry(Rect row, ChronicleEntry e, int i, bool fullText = false, GlobalTargetInfo? jumpTarget = null)
        {
            if (i % 2 == 0) Widgets.DrawLightHighlight(row);
            if (e.def.importance == ChronicleImportance.Major) Widgets.DrawBoxSolid(row.LeftPartPixels(4f), new Color(0.9f, 0.6f, 0.2f));
            else if (e.involvesPlayer) Widgets.DrawBoxSolid(row.LeftPartPixels(4f), new Color(0.3f, 0.7f, 1f));
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(row.x + 10f, row.y, 220f, 18f), e.DateString);
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            float textWidth = row.width - 20f;
            Widgets.Label(new Rect(row.x + 10f, row.y + 16f, textWidth, row.height - 14f), fullText ? e.text : e.text.Truncate(textWidth));
            if (Mouse.IsOver(row))
            {
                Widgets.DrawHighlight(row);
                TooltipHandler.TipRegion(row, e.text);
            }
            if (Widgets.ButtonInvisible(row, doMouseoverSound: false) && (jumpTarget ?? e.Target) is { IsValid: true } target)
                CameraJumper.TryJumpAndSelect(target);
        }

        internal static bool PassesNotableFilter(ChronicleEntry entry) =>
            entry?.def is ChronicleEventDef def && (def.importance != ChronicleImportance.Minor || entry.involvesPlayer);

        private void Rebuild(ChronicleLog log)
        {
            shown.Clear();
            for (int i = log.entries.Count - 1; i >= 0; i--)
            {
                ChronicleEntry e = log.entries[i];
                if (e == null || (filter == Filter.Notable && !PassesNotableFilter(e))) continue;
                if (filter == Filter.Player && !e.involvesPlayer) continue;
                shown.Add(e);
            }
            builtLog = log;
            builtRevision = log.Revision;
            builtFilter = filter;
        }
    }

    public partial class Page_Factions : ChroniclePage
    {
        private Vector2 scroll;
        private readonly List<Faction> bordering = new List<Faction>();

        /// <summary>The loadID of a faction whose card the next draw scrolls into view (set by a link from the Legends page, cleared by the draw).</summary>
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

        /// <summary>
        /// The right-hand column of a row: the relations text above, the buttons on the strip under it (Diplomacy at the right end, the Profile button left of it; alone, Profile takes
        /// Diplomacy's place). The strip is kept while either button shows.
        /// </summary>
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
                string news, float newsHeight, string split, float splitHeight, string legacy, float legacyHeight, float cardHeight)[states.Count];
            bool traceSplits = Testing.UiTour.ExpectsTraceRepaint(this);
            long splitTicks = 0;
            int painted = -1;
            float focusTop = -1f;
            Text.Font = GameFont.Small;
            float Height(string label) => label == null ? 0f : Text.CalcHeight(label, width - 12f);
            for (int i = 0; i < states.Count; i++)
            {
                string report = NewsFor(comp, states[i].faction);
                var (outcome, succession) = RulerHistoryLabels(states[i].faction.loadID, ref report);
                long started = traceSplits ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                string split = SplitDispositionLine(states[i]);
                string legacy = split == null ? null : LegacyLine(comp, states[i]);
                float splitHeight = Height(split), legacyHeight = Height(legacy);
                if (traceSplits) splitTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
                float outcomeHeight = Height(outcome), successionHeight = Height(succession), newsHeight = Height(report);
                float cardHeight = detailsHeight + RadioStripHeight + outcomeHeight + successionHeight + newsHeight + splitHeight + legacyHeight + 10f;
                reports[i] = (outcome, outcomeHeight, succession, successionHeight, report, newsHeight, split, splitHeight, legacy, legacyHeight, cardHeight);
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
                var (outcome, outcomeHeight, succession, successionHeight, report, reportHeight, split, splitHeight, legacy, legacyHeight, rowHeight) = reports[i];
                var row = new Rect(0f, y, view.width, rowHeight - 4f);
                y += rowHeight;
                Widgets.DrawMenuSection(row);
                Rect inner = row.ContractedBy(6f);
                var icon = new Rect(inner.x, inner.y, 42f, 42f);
                GUI.color = f.Color;
                if (f.def.FactionIcon != null) GUI.DrawTexture(icon, f.def.FactionIcon);
                GUI.color = Color.white;
                float x = icon.xMax + 8f;
                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(x, inner.y - 2f, nameW - 30f, 30f), f.Name);
                if (f.loadID == focusedFaction && Testing.UiTour.ExpectsTraceRepaint(this) && row.y >= scroll.y && row.yMax <= scroll.y + rect.height)
                    Testing.UiTour.TraceRepaint(this, new[] { "focus:" + f.loadID });
                Text.Font = GameFont.Small;
                FollowButton.Draw(new Rect(x + nameW - 26f, inner.y, 24f, 24f), FollowKind.Faction, f.loadID, f.Name, doMouseoverSound: false);
                var traits = new List<string>();
                foreach (FactionTraitDef t in fs.traits) traits.Add(t.label);
                GUI.color = new Color(0.8f, 0.8f, 0.8f);
                Widgets.Label(new Rect(x, inner.y + 26f, nameW, 22f), $"{KnowHow.Label(fs)} · {string.Join(", ", traits)}");
                if (CurrentRulerLine(comp, fs) is string ruler)
                {
                    // Two lines for the ruler (name and temperament, then the goal); the full text in the tooltip.
                    var rulerRect = new Rect(x, inner.y + 46f, nameW, 40f);
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(rulerRect, ruler);
                    Text.Font = GameFont.Small;
                    TooltipHandler.TipRegion(rulerRect, ruler);
                }
                GUI.color = Color.white;
                float cx = x + nameW + 10f;
                var total = totals.GetValueOrDefault(f);
                Widgets.Label(new Rect(cx, inner.y, statsW, 22f), "LW_Faction_Settlements".Translate(CountLabel.Of("LW_Count_Settlements", total.towns), CountLabel.Of("LW_Count_People", Mathf.RoundToInt(total.population))));
                Widgets.Label(new Rect(cx, inner.y + 20f, statsW, 22f), "LW_Faction_Strength".Translate(Mathf.RoundToInt(total.strength)));
                Widgets.Label(new Rect(cx, inner.y + 40f, statsW, 22f), "LW_Faction_Treasury".Translate(Mathf.RoundToInt(fs.treasury)));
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
                    string line = names.Count == 0 ? "LW_Faction_BordersNone".Translate().Resolve() : "LW_Faction_Borders".Translate(string.Join(", ", names)).Resolve();
                    var borderRect = new Rect(cx, inner.y + 60f, statsW, 22f);
                    Widgets.Label(borderRect, line.Truncate(statsW));
                    if (names.Count > 0) TooltipHandler.TipRegion(borderRect, string.Join("\n", detail));
                }
                // The live rows can open before the simulation's settlement lists are available.
                bool mixAvailable = total.towns == 0 || fs.settlements.Count > 0;
                if (mixAvailable && Faiths.FactionLine(fs) is string faith)
                {
                    var faithRect = new Rect(x, inner.y + 80f, nameW + statsW + 10f, 18f);
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(faithRect, faith.Truncate(faithRect.width));
                    Text.Font = GameFont.Small;
                    TooltipHandler.TipRegion(faithRect, faith);
                }
                if (mixAvailable && Peoples.FactionLine(fs) is string peoples)
                {
                    var peoplesRect = new Rect(x, inner.y + 80f + (Dlc.Faiths ? 16f : 0f), nameW + statsW + 10f, 18f);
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
                string rel = f.def.permanentEnemy ? "LW_Faction_HostileToAll".Translate().Resolve() : enemies.Count == 0 ? "LW_Faction_AtPeace".Translate().Resolve() : "LW_Faction_HostileTo".Translate(string.Join(", ", enemies)).Resolve();
                float detailsBottom = row.y + detailsHeight;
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
                TooltipHandler.TipRegion(relRect, relText);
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
                        // The breakaway's earliest recorded settlement wraps beside the disposition (a retained example, never a live split).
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

        internal static string DistanceText(Map home, Settlement town)
        {
            float tiles = Distance(home, town);
            return float.IsInfinity(tiles) ? "—" : tiles.ToString("F0");
        }

        private Vector2 scroll;
        private SortBy sort = SortBy.Population;
        private bool descending = true;
        private readonly List<CompSettlementLife> rows = new List<CompSettlementLife>();

        public override string Label => "LW_Tab_Settlements".Translate();

        public override void OnOpen() => scroll = Vector2.zero;

        public override void Draw(Rect rect)
        {
            rows.Clear();
            rows.AddRange(LiveSettlements());
            Map home = Neighbourhood.Home;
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
            for (int i = 0; i < rows.Count; i++)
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
                    Widgets.Label(new Rect(cx, row.y, cols[c], rowH), vals[c].Truncate(cols[c] - 4f));
                    GUI.color = Color.white;
                    cx += cols[c];
                }
                if (s.HasEconomyProfile)
                    Widgets.Label(new Rect(cx, row.y, row.width - cx, rowH), NeedsSummary(s).Truncate(row.width - cx));
                if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                if (Widgets.ButtonInvisible(row, doMouseoverSound: false)) CameraJumper.TryJumpAndSelect(s.Settlement);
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
