using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Wars: who fights whom, why, since when, and who is winning; recent peace treaties below.</summary>
    public partial class Page_Wars : ChroniclePage
    {
        private const float MetadataTop = 26f;
        private Vector2 scroll;

        public override string Label => "LW_Tab_Wars".Translate();

        public override void OnOpen() { scroll = Vector2.zero; focusScroll = Vector2.zero; }

        public override void Draw(Rect rect)
        {
            var comp = LivingWorldComponent.Instance;
            if (comp?.wars == null || comp.world != Current.Game?.World) return;
            var painted = Testing.UiTour.ExpectsTraceRepaint(this) ? new List<string>() : null;
            var unchanged = painted != null ? Testing.WarHistoryChecks.CaptureReadState(comp) : null;
            var active = comp.wars.Where(w => w?.Active == true).ToList();
            var ended = comp.wars.Where(w => w?.ended == true).OrderByDescending(w => w.endTicks).Take(15).ToList();
            var titles = WarTitles.Shown(comp); // earned war names, kept between GUI events
            var bornPairs = BornEnemyPairs(comp);
            const float historyGap = 6f;
            float width = rect.width - 16f;
            float innerWidth = width - 12f;
            Text.Font = GameFont.Small;
            bool wordWrap = Text.WordWrap;
            Text.WordWrap = true;
            var rows = active.Concat(ended).Select(w =>
            {
                var (ending, hasAccount) = EndingLine(w);
                string metadata = WarMetadata(w, titles);
                if (!w.Active && !hasAccount && ending != null)
                {
                    metadata += " · " + ending;
                    ending = null;
                }
                bool standing = Sides.Standing(w);
                float metaWidth = MetadataWidth(innerWidth, standing);
                // The Why? of the declaration stands at the end of the metadata line, which makes room for it.
                ChronicleEntry declared = DeclaredWithReasons(comp, w);
                float metaRoom = declared == null ? metaWidth : metaWidth - Dialog_Why.ButtonWidth - 4f;
                float metadataHeight = Mathf.Max(metaRoom == innerWidth ? 22f : 28f, Text.CalcHeight(metadata, metaRoom));
                float endingHeight = ending == null ? 0f : Text.CalcHeight(ending, innerWidth);
                float height = MetadataTop + metadataHeight + 4f + (ending == null ? 0f : endingHeight + historyGap);
                return (war: w, declared, metadata, metaRoom, metadataHeight, ending, endingHeight, height);
            }).ToArray();
            var bornTokens = BornLayout(comp.bornEnemies, innerWidth);
            float bornHeight = comp.bornEnemies.height;
            float bornGap = bornTokens.Count == 0 ? 0f : 4f;
            float height = 32f + (ended.Count > 0 ? 38f : 0f) + rows.Sum(r => r.height) + bornGap + bornHeight;
            // The focus of one war sits under the rows: it is drawn inside the body, never below the list's floor, and scrolls
            // inside itself when the retained history is longer than the room it gets.
            var focused = FocusOf(comp);
            var focusLines = focused == null ? null : FocusLines(comp, focused);
            float panelHeight = 0f;
            float listHeight = rect.height;
            if (focusLines != null)
            {
                float focusHeight = FocusHeight(focusLines, FocusWidth(rect.width));
                panelHeight = Mathf.Min(focusHeight, rect.height - 120f - 6f);
                listHeight = rect.height - panelHeight - 6f;
            }
            var view = new Rect(0f, 0f, width, height);
            scroll.y = Mathf.Clamp(scroll.y, 0f, Mathf.Max(0f, height - listHeight));
            Widgets.BeginScrollView(new Rect(rect.x, rect.y, rect.width, listHeight), ref scroll, view);
            var viewport = new Rect(scroll.x, scroll.y, width, listHeight);
            void DrawLabel(Rect label, string text)
            {
                Widgets.Label(label, text);
                if (painted != null && viewport.Contains(label.min) && label.xMax <= viewport.xMax && label.yMax <= viewport.yMax)
                    painted.Add(text);
            }

            Text.Font = GameFont.Medium;
            bool bornRecent = bornPairs.Exists(p => p.recent);
            Widgets.Label(new Rect(0f, 0f, width, 30f), active.Count == 0 && !bornRecent ? "LW_Wars_None".Translate().Resolve() : CountLabel.Of("LW_Wars_Active", active.Count));
            Text.Font = GameFont.Small;
            float y = 32f;
            bool bornDrawn = false;
            void DrawBornLine()
            {
                if (bornTokens.Count == 0 || bornDrawn) return;
                bornDrawn = true;
                float bornY = y + bornGap;
                DrawBornEnemyTokens(new Rect(6f, bornY, innerWidth, bornHeight), bornTokens);
                y = bornY + bornHeight;
            }
            for (int i = 0; i < rows.Length; i++)
            {
                if (i == active.Count)
                {
                    DrawBornLine();
                    Text.Font = GameFont.Medium;
                    Widgets.Label(new Rect(0f, y + 6f, width, 30f), "LW_Wars_Ended".Translate());
                    Text.Font = GameFont.Small;
                    y += 38f;
                }
                var (war, declared, metadata, metaRoom, metadataHeight, ending, endingHeight, rowHeight) = rows[i];
                var rowRect = new Rect(0f, y, width, rowHeight - 4f);
                // Only a card the viewport shows whole is traced: a half-shown card can clip its focus button.
                bool visRow = rowRect.y >= viewport.y && rowRect.yMax <= viewport.yMax && rowRect.xMax <= viewport.xMax;
                DrawWar(comp, war, declared, rowRect, painted != null && visRow);
                GUI.color = new Color(0.75f, 0.75f, 0.75f);
                DrawLabel(new Rect(6f, y + MetadataTop, metaRoom, metadataHeight), metadata);
                GUI.color = Color.white;
                if (ending != null) DrawLabel(new Rect(6f, y + MetadataTop + metadataHeight, innerWidth, endingHeight), ending);
                y += rowHeight;
            }
            DrawBornLine();
            Widgets.EndScrollView();
            if (focused != null && focusLines != null)
                DrawFocus(new Rect(rect.x, rect.y + listHeight + 6f, rect.width, panelHeight), comp, focused, focusLines, painted);
            Text.WordWrap = wordWrap;
            if (painted != null)
            {
                if (!unchanged()) throw new System.InvalidOperationException("Wars repaint changed simulation state");
                Testing.UiTour.TraceRepaint(this, painted);
            }
        }

        internal sealed class BornPair(int first, string firstName, int second, string secondName)
        {
            internal readonly int a = first, b = second;
            internal readonly string nameA = firstName, nameB = secondName;
            internal int fights;
            internal bool recent;
        }

        internal readonly record struct BornToken(string text, int factionId, Rect rect = default);

        // Owned by this world. A new pair list also discards its measured tokens.
        internal sealed class BornCache
        {
            internal ChronicleLog log;
            internal int revision, day, entries, states, wars, warChanges;
            internal List<BornPair> pairs;
            internal List<BornToken> tokens;
            internal float width, height;
            internal object language;
        }

        /// <summary>Born-enemy pairs are not saved as wars; their chronicle fights still belong on the Wars page.</summary>
        private static List<BornPair> BornEnemyPairs(LivingWorldComponent comp)
        {
            ChronicleLog log = comp.chronicle;
            int revision = log?.Revision ?? -1;
            int day = SimClock.TicksAbs / GenDate.TicksPerDay;
            BornCache cache = comp.bornEnemies;
            if (cache != null && cache.log == log && cache.revision == revision && cache.day == day
                && cache.entries == log?.Count && cache.states == comp.factionStates.Count
                && cache.wars == comp.wars.Count && cache.warChanges == WorldOverlay.LastWarSetChanges
                && NamesMatch(comp, cache.pairs)) return cache.pairs;

            var pairs = new List<BornPair>();
            var byPair = new Dictionary<long, BornPair>();
            if (log?.entries != null)
            {
                for (int i = 0; i < comp.factionStates.Count; i++)
                {
                    Faction a = comp.factionStates[i].faction;
                    if (!Diplomacy.Diplomatic(a) || !FactionState.IsSimulated(a)) continue;
                    for (int j = i + 1; j < comp.factionStates.Count; j++)
                    {
                        Faction b = comp.factionStates[j].faction;
                        if (!Diplomacy.Diplomatic(b) || !FactionState.IsSimulated(b) || !Diplomacy.BornEnemy(a, b) || !a.HostileTo(b)
                            || Diplomacy.ActiveWar(comp, a, b) != null) continue;
                        var pair = new BornPair(a.loadID, a.Name, b.loadID, b.Name);
                        pairs.Add(pair);
                        byPair.Add(Diplomacy.Key(a.loadID, b.loadID), pair);
                    }
                }
                foreach (ChronicleEntry e in log.entries)
                {
                    if (e == null || !WarFocus.IsAttack(e.defName)) continue;
                    if (!byPair.TryGetValue(Diplomacy.Key(e.factionA, e.factionB), out BornPair pair)) continue;
                    pair.fights++;
                    if ((long)SimClock.TicksAbs - e.ticksAbs <= GenDate.TicksPerYear) pair.recent = true;
                }
            }
            pairs.Sort((x, y) => x.fights != y.fights ? y.fights.CompareTo(x.fights)
                : x.a != y.a ? x.a.CompareTo(y.a) : x.b.CompareTo(y.b));
            comp.bornEnemies = new BornCache { log = log, revision = revision, day = day, pairs = pairs,
                entries = log?.Count ?? 0, states = comp.factionStates.Count, wars = comp.wars.Count, warChanges = WorldOverlay.LastWarSetChanges };
            return pairs;
        }

        private static bool NamesMatch(LivingWorldComponent comp, List<BornPair> pairs)
        {
            for (int i = 0; i < Mathf.Min(6, pairs.Count); i++)
            {
                BornPair pair = pairs[i];
                Faction a = comp.FactionById(pair.a), b = comp.FactionById(pair.b);
                if (!Diplomacy.Diplomatic(a) || !Diplomacy.Diplomatic(b) || a.Name != pair.nameA || b.Name != pair.nameB || !a.HostileTo(b)) return false;
            }
            return true;
        }

        internal static bool BornEnemyFightWithinYear(LivingWorldComponent comp, Faction faction)
        {
            if (comp == null || faction == null) return false;
            foreach (BornPair pair in BornEnemyPairs(comp))
                if (pair.recent && (pair.a == faction.loadID || pair.b == faction.loadID)) return true;
            return false;
        }

        private static List<BornToken> BornEnemyTokens(List<BornPair> pairs)
        {
            var tokens = new List<BornToken>();
            if (pairs.Count == 0) return tokens;
            tokens.Add(new BornToken("LW_Wars_BornEnemies".Translate().Resolve(), -1));
            int shown = Mathf.Min(6, pairs.Count);
            for (int i = 0; i < shown; i++)
            {
                if (i > 0) tokens.Add(new BornToken(", ", -1));
                BornPair pair = pairs[i];
                tokens.Add(new BornToken(pair.nameA, pair.a));
                tokens.Add(new BornToken("LW_Wars_BornEnemyAnd".Translate().Resolve(), -1));
                tokens.Add(new BornToken(pair.nameB, pair.b));
            }
            if (pairs.Count > shown)
                tokens.Add(new BornToken("LW_Wars_BornEnemyMore".Translate(pairs.Count - shown).Resolve(), -1));
            return tokens;
        }

        internal static List<BornToken> BornLayout(BornCache cache, float width)
        {
            if (cache.tokens != null && cache.width == width && ReferenceEquals(cache.language, LanguageDatabase.activeLanguage))
                return cache.tokens;
            var tokens = BornEnemyTokens(cache.pairs);
            float x = 0f, y = 0f;
            for (int i = 0; i < tokens.Count; i++)
            {
                BornToken token = tokens[i];
                string text = token.text.Truncate(width);
                // CalcSize leaves out a space at the end, and the next word would stick to this one.
                float tokenWidth = Text.CalcSize(text + "|").x - Text.CalcSize("|").x;
                if (x > 0f && x + tokenWidth > width) { y += 22f; x = 0f; }
                tokens[i] = new BornToken(text, token.factionId, new Rect(x, y, tokenWidth, 22f));
                x += tokenWidth;
            }
            cache.height = tokens.Count == 0 ? 0f : y + 22f;
            cache.width = width;
            cache.language = LanguageDatabase.activeLanguage;
            return cache.tokens = tokens;
        }

        private static void DrawBornEnemyTokens(Rect rect, List<BornToken> tokens)
        {
            bool oldWrap = Text.WordWrap;
            Text.WordWrap = false;
            foreach (BornToken token in tokens)
            {
                Rect tokenRect = token.rect;
                tokenRect.position += rect.position;
                Widgets.Label(tokenRect, token.text);
                if (token.factionId >= 0)
                {
                    if (Mouse.IsOver(tokenRect)) Widgets.DrawHighlight(tokenRect);
                    if (Widgets.ButtonInvisible(tokenRect, doMouseoverSound: false))
                        Page_Legends.FollowFactionLink(token.factionId);
                }
            }
            Text.WordWrap = oldWrap;
        }

        internal static string WarMetadata(War w, IReadOnlyDictionary<War, string> titles)
        {
            string state = w.Active
                ? w.BeganToday ? "LW_Wars_SinceToday".Translate().Resolve() : "LW_Wars_Since".Translate(w.DurationText(SimClock.Now)).Resolve()
                : "LW_Wars_Lasted".Translate(w.DurationText(w.endTicks)).Resolve();
            string body = $"{CauseText(w)} · {state} · " + CountLabel.Of("LW_Wars_Battles", w.battles);
            if (Sides.RowText(w) is string side) body += " · " + side;
            return titles.TryGetValue(w, out string title) ? title + " · " + body : body;
        }

        /// <summary>The entry of the war's declaration when its Why? has an answer; null for a joined war, which carries its friend's declaration, between another pair. Asked for every card on every draw: one look by id, no scan of the chronicle or the wars.</summary>
        internal static ChronicleEntry DeclaredWithReasons(LivingWorldComponent comp, War w) =>
            w.chronicleId >= 0 && comp.chronicle?.Get(w.chronicleId) is ChronicleEntry e && e.def == LWChronicleDefOf.LW_WarDeclared
            && e.factionA == w.factionA && e.factionB == w.factionB && Why.HasAnswer(e) ? e : null;

        /// <summary>The focus button sits between the names and the bar when the row has room; a narrow row moves it to the metadata line, which gives it
        /// its right end. The page's width alone decides: it stands in the same column on every card.</summary>
        internal static bool FocusBesideNames(float innerWidth) => innerWidth > 878f;

        /// <summary>Step back, in a war the colony stands in, sits beside the focus button when there is room for both, else on the metadata line.</summary>
        private static bool BackBesideNames(float innerWidth) => innerWidth > 978f;

        internal static float MetadataWidth(float innerWidth, bool standing) =>
            innerWidth - (FocusBesideNames(innerWidth) ? 0f : 102f) - (standing && !BackBesideNames(innerWidth) ? 100f : 0f);

        /// <summary>The places of the two buttons and the bar in a card; no Step back without a side.</summary>
        internal static (Rect focus, Rect? back, Rect bar) RowPlaces(Rect inner, bool standing)
        {
            bool wide = FocusBesideNames(inner.width);
            var focus = wide ? new Rect(inner.x + 556f, inner.y, 96f, 22f)
                : new Rect(inner.xMax - 96f, inner.y + MetadataTop + 1f, 96f, 20f);
            Rect? back = !standing ? null : BackBesideNames(inner.width) ? new Rect(focus.xMax + 4f, focus.y, 96f, 22f)
                : new Rect((wide ? inner.xMax : focus.x - 4f) - 96f, inner.y + MetadataTop + 1f, 96f, 20f);
            return (focus, back, new Rect(inner.xMax - 220f, inner.y + 8f, 220f, 18f));
        }

        /// <summary>The Why? of the declaration at the end of the metadata line; the buttons that stand on that line come after it.</summary>
        internal static Rect WhyPlace(Rect inner, bool standing)
        {
            var (focus, back, _) = RowPlaces(inner, standing);
            float right = back is Rect b && b.y > inner.y ? b.xMin - 4f : FocusBesideNames(inner.width) ? inner.xMax : focus.xMin - 4f;
            return new Rect(right - Dialog_Why.ButtonWidth, inner.y + MetadataTop + 1f, Dialog_Why.ButtonWidth, 20f);
        }

        private void DrawWar(LivingWorldComponent comp, War w, ChronicleEntry declared, Rect row, bool trace)
        {
            Widgets.DrawMenuSection(row);
            Rect inner = row.ContractedBy(6f);
            Faction a = comp.FactionById(w.factionA), b = comp.FactionById(w.factionB);
            // A people that is still in the world opens its card from its name.
            void Name(Rect rect, Faction f, string name)
            {
                GUI.color = f?.Color ?? Color.gray;
                Widgets.Label(rect, (name ?? "?").Truncate(rect.width));
                GUI.color = Color.white;
                if (!FactionNews.IsLive(comp, f)) return;
                var hit = new Rect(rect.x, rect.y, Mathf.Min(rect.width, Text.CalcSize(name).x), rect.height);
                Widgets.DrawHighlightIfMouseover(hit);
                if (Widgets.ButtonInvisible(hit, doMouseoverSound: false)) Dialog_FactionProfile.Open(f);
            }
            Name(new Rect(inner.x, inner.y, 260f, 22f), a, w.nameA);
            Widgets.Label(new Rect(inner.x + 262f, inner.y, 30f, 22f), "vs");
            Name(new Rect(inner.x + 292f, inner.y, 260f, 22f), b, w.nameB);
            // The focus button: what the world retains of this war — beside the names when there is room, on the
            // metadata line when the row is narrow.
            var (focusAt, back, bar) = RowPlaces(inner, Sides.Standing(w));
            if (Widgets.ButtonText(focusAt, "LW_WarFocus_Button".Translate())) ToggleFocus(w);
            // The tip belongs to the hover, registered whether or not the button is clicked.
            TooltipHandler.TipRegion(focusAt, "LW_WarFocus_ButtonTip".Translate());
            // The colony stands on a side: it may step back, at the price the button's dialog names (Story/Sides.cs).
            if (back is Rect backAt)
            {
                if (Widgets.ButtonText(backAt, "LW_Sides_StepBack".Translate())) Sides.AskStepBack(comp, w);
                TooltipHandler.TipRegion(backAt, "LW_Sides_StepBackTip".Translate(Sides.SideName(w)));
            }
            Rect whyAt = WhyPlace(inner, Sides.Standing(w));
            if (declared != null) Dialog_Why.Button(whyAt, declared);
            // Only the tour's expected repaints record the button's screen point, and only a painted button the scroll viewport
            // shows; a traced card refuses a button that leaves it, proving the narrow layout by that refusal.
            if (trace)
            {
                if (!row.Contains(focusAt.min) || !row.Contains(focusAt.max))
                    throw new System.InvalidOperationException($"Wars: the focus button leaves its card ({focusAt} in {row})");
                Testing.UiTour.NoteWarFocusButton(w.id, GUIUtility.GUIToScreenPoint(focusAt.center), focusAt.y > inner.y);
            }
            Widgets.DrawBoxSolid(bar, new Color(0.15f, 0.15f, 0.15f));
            float share = Mathf.Clamp01(0.5f + w.score / 4000f);
            Widgets.DrawBoxSolid(bar.LeftPart(share), (a?.Color ?? Color.gray) * 0.8f);
            Widgets.DrawBoxSolid(bar.RightPart(1f - share), (b?.Color ?? Color.gray) * 0.8f);
            TooltipHandler.TipRegion(bar, "LW_Wars_ScoreTip".Translate(w.nameA, w.nameB, Mathf.RoundToInt(w.score)));
            // The rest of the card says why and since when, worked out only while the pointer is over it; the row tip stops
            // before the nearest of the bar's and the buttons' own tips.
            float tipRight = Mathf.Min(bar.xMin, focusAt.xMin, back?.xMin ?? focusAt.xMin);
            if (declared != null) tipRight = Mathf.Min(tipRight, whyAt.xMin);
            TooltipHandler.TipRegion(new Rect(row.x, row.y, tipRight - row.x - 6f, row.height), () => WarTip(comp, w), unchecked(w.id * 7919 + 0x1ACE));
        }
    }

    /// <summary>Markets near the colony: what each settlement pays for each commodity (the Prices view), and where goods fetch
    /// the most and which trips are worth making (the Routes view).</summary>
    public class Page_Markets : ChroniclePage
    {
        internal enum MarketsView : byte { Prices, Routes }

        /// <summary>The view showing (it stays as the player left it; the UI tour switches it).</summary>
        internal static MarketsView View = MarketsView.Prices;

        private static readonly MarketsView[] Views = { MarketsView.Prices, MarketsView.Routes };

        private Vector2 scroll;
        private CommodityDef goodFilter;
        private bool onlyHave;
        private readonly List<CompSettlementLife> rows = new List<CompSettlementLife>();

        public override string Label => "LW_Tab_Markets".Translate();

        public override void OnOpen()
        {
            scroll = Vector2.zero;
            TradePlanner.Invalidate();
        }

        public override void Draw(Rect rect)
        {
            float x = rect.x;
            foreach (MarketsView v in Views)
            {
                var button = new Rect(x, rect.y, 120f, 26f);
                if (Widgets.ButtonText(button, ("LW_Markets_View" + v).Translate()) && View != v)
                {
                    View = v;
                    scroll = Vector2.zero;
                }
                if (View == v) Widgets.DrawHighlightSelected(button);
                x += 126f;
            }
            rect.yMin += 30f;
            if (View == MarketsView.Routes) DrawRoutes(rect);
            else DrawPrices(rect);
        }

        private void DrawPrices(Rect rect)
        {
            Map home = Neighbourhood.Home;
            rows.Clear();
            foreach (CompSettlementLife s in LiveSettlements())
                if (!s.Settlement.Faction.HostileTo(Faction.OfPlayer)) rows.Add(s);
            if (home != null) rows.SortBy(s => Page_Settlements.Distance(home, s.Settlement));
            if (rows.Count > 30) rows.RemoveRange(30, rows.Count - 30);
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(rect.TopPartPixels(20f), "LW_Markets_Help".Translate() + (LivingWorldMod.Settings.marketPrices ? "" : " " + "LW_Audit_OffPrices".Translate().Resolve()));
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            float nameW = 200f, distW = 50f;
            int n = Commodities.Count;
            float colW = Mathf.Max(56f, (rect.width - nameW - distW - 16f) / Mathf.Max(1, n));
            float y0 = rect.y + 22f;
            Text.Anchor = TextAnchor.MiddleCenter;
            for (int i = 0; i < n; i++)
            {
                CommodityDef c = Commodities.All[i];
                var h = new Rect(rect.x + nameW + distW + i * colW, y0, colW, 24f);
                GUI.color = c.color;
                string head = c.LabelCap.Resolve();
                if (Text.CalcSize(head).x > colW) Text.Font = GameFont.Tiny;
                Widgets.Label(h, head.Truncate(colW));
                Text.Font = GameFont.Small;
                TooltipHandler.TipRegion(h, head + "\n\n" + c.description);
            }
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            var list = new Rect(rect.x, y0 + 26f, rect.width, rect.yMax - y0 - 26f);
            const float rowH = 24f;
            var view = new Rect(0f, 0f, list.width - 16f, rows.Count * rowH);
            Widgets.BeginScrollView(list, ref scroll, view);
            for (int r = 0; r < rows.Count; r++)
            {
                CompSettlementLife s = rows[r];
                var row = new Rect(0f, r * rowH, view.width, rowH);
                if (r % 2 == 0) Widgets.DrawLightHighlight(row);
                GUI.color = s.Settlement.Faction.Color;
                string town = s.Settlement.Label.Truncate(nameW - 4f);
                Widgets.Label(new Rect(0f, row.y, nameW, rowH), town);
                GUI.color = Color.white;
                TownLink.Over(new Rect(0f, row.y, nameW, rowH), town, s.Settlement);
                Widgets.Label(new Rect(nameW, row.y, distW, rowH), Page_Settlements.DistanceText(home, s.Settlement));
                if (s.HasEconomyProfile)
                {
                    Text.Anchor = TextAnchor.MiddleCenter;
                    for (int i = 0; i < n; i++)
                    {
                        float f = s.PriceFactor(Commodities.All[i]);
                        var cell = new Rect(nameW + distW + i * colW, row.y, colW, rowH);
                        // Red: they pay a lot (sell to them); green: cheap there (buy from them).
                        GUI.color = f > 1.15f ? Color.Lerp(Color.white, new Color(1f, 0.45f, 0.35f), Mathf.Clamp01((f - 1f) / 1.2f))
                            : f < 0.87f ? Color.Lerp(Color.white, new Color(0.45f, 1f, 0.45f), Mathf.Clamp01((1f - f) / 0.5f)) : Color.white;
                        Widgets.Label(cell, "×" + f.ToString("F1"));
                    }
                    GUI.color = Color.white;
                    Text.Anchor = TextAnchor.UpperLeft;
                }
                if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                if (Widgets.ButtonInvisible(row)) MainTabWindow_Chronicle.Jump(s.Settlement);
            }
            Widgets.EndScrollView();
        }

        private void DrawRoutes(Rect rect)
        {
            TradePlanner.ValidateShown();
            TradePlanner.RebuildIfStale(Neighbourhood.Home, goodFilter, onlyHave);
            TradePlanner.StepPaths();
            float x = rect.x;
            var goodButton = new Rect(x, rect.y, 220f, 26f);
            if (Widgets.ButtonText(goodButton, "LW_Routes_Good".Translate((goodFilter?.LabelCap ?? "LW_Routes_AllGoods".Translate()).Resolve()))) Find.WindowStack.Add(new FloatMenu(GoodOptions()));
            x += 228f;
            var haveBox = new Rect(x, rect.y, 190f, 26f);
            Widgets.CheckboxLabeled(haveBox, "LW_Routes_OnlyHave".Translate(), ref onlyHave);
            TooltipHandler.TipRegion(haveBox, "LW_Routes_OnlyHaveDesc".Translate());
            x += 198f;
            if (Widgets.ButtonText(new Rect(x, rect.y, 100f, 26f), "LW_Routes_Refresh".Translate())) TradePlanner.Invalidate();
            x += 108f;
            var mapButton = new Rect(x, rect.y, 150f, 26f);
            string cannot = WorldOverlay.CannotUse(WorldOverlayMode.Shortage);
            if (Widgets.ButtonText(mapButton, "LW_Routes_ShowOnMap".Translate(), active: cannot == null))
            {
                WorldOverlay.SetMode(WorldOverlayMode.Shortage, goodFilter);
                CameraJumper.TryShowWorld();
            }
            TooltipHandler.TipRegion(mapButton, cannot ?? "LW_Routes_ShowOnMapDesc".Translate().Resolve());
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(rect.x, rect.y + 30f, rect.width, 32f), "LW_Routes_Help".Translate());
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            Rect list = rect;
            list.yMin += 64f;
            string unavailable = TradePlanner.Unavailable;
            if (unavailable != null)
            {
                Widgets.Label(new Rect(list.x, list.y, list.width, 30f), unavailable);
                return;
            }
            IReadOnlyList<SellRow> sell = TradePlanner.Sell;
            IReadOnlyList<RouteRow> routes = TradePlanner.Routes;
            const float rowH = 26f, headH = 50f;
            float height = headH * 2f + (Mathf.Max(1, sell.Count) + Mathf.Max(1, routes.Count)) * rowH;
            var view = new Rect(0f, 0f, list.width - 16f, height);
            Widgets.BeginScrollView(list, ref scroll, view);
            float y = DrawHeader(view.width, 0f, "LW_Routes_SellHeader", "LW_Routes_SellHelp");
            if (sell.Count == 0) y = DrawNote(view.width, y, TradePlanner.Searching ? "LW_Routes_Searching" : "LW_Routes_NoSell");
            for (int i = 0; i < sell.Count; i++) y = DrawSellRow(sell[i], i, view.width, y);
            y = DrawHeader(view.width, y, "LW_Routes_RoutesHeader", "LW_Routes_RoutesHelp");
            if (routes.Count == 0) y = DrawNote(view.width, y, TradePlanner.Searching ? "LW_Routes_Searching" : "LW_Routes_NoRoutes");
            for (int i = 0; i < routes.Count; i++) y = DrawRouteRow(routes[i], i, view.width, y);
            Widgets.EndScrollView();
        }

        private List<FloatMenuOption> GoodOptions()
        {
            var options = new List<FloatMenuOption> { new FloatMenuOption("LW_Routes_AllGoods".Translate(), () => goodFilter = null) };
            foreach (CommodityDef c in Commodities.All)
            {
                // A good no trader can stand for (animals) never has a row.
                if (TradePlanner.RepsOf(c).Count == 0) continue;
                CommodityDef good = c;
                options.Add(new FloatMenuOption(good.LabelCap, () => goodFilter = good));
            }
            return options;
        }

        private static float DrawHeader(float width, float y, string titleKey, string helpKey)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, y, width, 30f), titleKey.Translate());
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, y + 28f, width, 20f), helpKey.Translate());
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            return y + 50f;
        }

        private static float DrawNote(float width, float y, string key)
        {
            GUI.color = Color.gray;
            Widgets.Label(new Rect(6f, y, width - 6f, 26f), key.Translate());
            GUI.color = Color.white;
            return y + 26f;
        }

        private static float DrawSellRow(SellRow r, int index, float width, float y)
        {
            Settlement s = r.town.Settlement;
            string timeKey = r.exact ? "LW_Routes_Days" : TradePlanner.HomeLegFailed(r.town) ? "LW_Routes_DaysApprox" : "LW_Routes_DaysEstimating";
            string time = timeKey.Translate(Days(r.ticks)).Resolve();
            string text = "LW_Routes_SellRow".Translate(s.Label.Named("TOWN"), r.factor.ToString("F2").Named("FACTOR"), r.good.label.Named("GOOD"), time.Named("TIME"),
                (r.road ? "LW_Routes_ByRoad".Translate().Resolve() : "").Named("ROAD"), (r.note.NullOrEmpty() ? "" : " " + r.note).Named("NOTE"),
                (r.have < 0 ? "LW_Routes_NoneCounted".Translate().Resolve() : r.have.ToString()).Named("HAVE")).Resolve();
            return DrawRow(new Rect(0f, y, width, 26f), index, s, text, "LW_Routes_SellTip".Translate().Resolve());
        }

        private static float DrawRouteRow(RouteRow r, int index, float width, float y)
        {
            string leg1Key = TradePlanner.HomeLegExact(r.buyAt) ? "LW_Routes_Leg" : TradePlanner.HomeLegFailed(r.buyAt) ? "LW_Routes_LegApprox" : "LW_Routes_LegEstimating";
            string leg1 = leg1Key.Translate(Days(r.ticksToBuy)).Resolve();
            string leg2 = "LW_Routes_LegApprox".Translate(Days(r.ticksOnward)).Resolve();
            string text = "LW_Routes_RouteRow".Translate(r.rep.LabelCap.Named("REP"), r.buyAt.Settlement.Label.Named("BUY"), r.sellAt.Settlement.Label.Named("SELL"),
                Mathf.RoundToInt((r.estProfit - 1f) * 100f).Named("PROFIT"), r.negotiator.Named("NEGOTIATOR"), leg1.Named("LEG1"), leg2.Named("LEG2")).Resolve();
            return DrawRow(new Rect(0f, y, width, 26f), index, r.buyAt.Settlement, text, "LW_Routes_RouteTip".Translate().Resolve());
        }

        private static float DrawRow(Rect row, int index, Settlement jumpTo, string text, string tip)
        {
            if (index % 2 == 0) Widgets.DrawLightHighlight(row);
            Widgets.DrawBoxSolid(new Rect(row.x + 6f, row.y + 8f, 10f, 10f), jumpTo.Faction.Color);
            Text.Anchor = TextAnchor.MiddleLeft;
            float textWidth = row.width - 26f;
            if (textWidth != truncatedFor || truncated.Count > 200)
            {
                truncated.Clear();
                truncatedFor = textWidth;
            }
            Widgets.Label(new Rect(row.x + 22f, row.y, row.width - 22f, row.height), text.Truncate(textWidth, truncated));
            Text.Anchor = TextAnchor.UpperLeft;
            if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
            // A long row is cut short: the whole of it is in the tooltip.
            TooltipHandler.TipRegion(row, text + "\n\n" + tip);
            if (Widgets.ButtonInvisible(row)) MainTabWindow_Chronicle.Jump(jumpTo);
            return row.yMax;
        }

        /// <summary>Rows cut to the width they were drawn at (cutting measures text once per letter removed, answers kept).</summary>
        private static readonly Dictionary<string, string> truncated = new Dictionary<string, string>();
        private static float truncatedFor = -1f;

        private static string Days(int ticks) => (ticks / (float)GenDate.TicksPerDay).ToString("F1");
    }
}
