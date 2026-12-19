using System.Collections.Generic;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>World inspect tab for NPC settlements: their people, market, notable people and history.</summary>
    public partial class WITab_SettlementLife : WITab
    {
        private Vector2 scroll;
        internal Vector2 TradeTourScroll { get => scroll; set => scroll = value; }
        private float lastHeight = 600f;
        // Whether the town may send visitors is worked out once per town and game hour (vanilla's own checks allocate), not on every frame the tab is drawn.
        private int visitsTownId = -1, visitsHour = -1;
        private bool visitsVerdict;
        internal int visitsChecks;

        // v0.4 followups F: the rendered road-history lines, cached by state, mutation version, day and selection. v0.4 16 adds
        // what the cached text was painted from: the selected rows and the endpoint labels they named, so a razing, a rename,
        // an inactive endpoint or a language change on the same day rebuilds the text.
        private RoadState roadHistState;
        private int roadHistVersion = -1;
        private int roadHistDay = int.MinValue;
        private int roadHistTownId = int.MinValue;
        private List<RoadDay> roadHistRows;
        private List<(string first, string second)> roadHistLabels;
        private List<string> roadHistText;
        private LoadedLanguage roadHistLanguage;
        private bool roadHistDisplay; // v0.4 X: the display switch the cached text was read under; a switch rebuilds it
        // v0.4 17: the town's history rows, rebuilt only when the town, its log and revision, the excluded entry, the recovery
        // list, the label, the longitude or the language changed; a rebuild selects twelve before it formats any.
        private CompSettlementLife histTown;
        private ChronicleLog histLog;
        private int histRevision = -1, histExclude = int.MinValue, histCount = -1, histLastTick;
        private string histLabel;
        private Vector2 histLongitude;
        private LoadedLanguage histLanguage;
        private List<string> histRows = new List<string>();

        public WITab_SettlementLife()
        {
            size = new Vector2(520f, 560f);
            labelKey = "LW_Tab_SettlementLife";
        }

        private CompSettlementLife Life => (SelObject as Settlement)?.GetComponent<CompSettlementLife>();

        public override bool IsVisible => Life != null && Life.Active;

        protected override void UpdateSize() => size.y = Mathf.Clamp(PaneTopY - 38f, 140f, 560f);

        protected override void FillTab()
        {
            CompSettlementLife s = Life;
            if (s == null) return;
            Rect outer = new Rect(0f, 0f, size.x, size.y).ContractedBy(10f);
            outer.yMin += 14f;
            var view = new Rect(0f, 0f, outer.width - 16f, lastHeight);
            Widgets.BeginScrollView(outer, ref scroll, view);
            float y = 0f;
            Settlement st = s.Settlement;
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, y, view.width - 32f, 30f), st.LabelCap);
            FollowButton.Draw(new Rect(view.width - 28f, y + 3f, 24f, 24f), FollowKind.Town, st.ID, st.LabelCap);
            y += 30f;
            Text.Font = GameFont.Small;
            Line(ref y, view.width, "LW_Inspect_Settlement".Translate(s.Tier.LabelCap, Mathf.RoundToInt(s.population), CompSettlementLife.ProsperityLabel(s.prosperity)));
            Line(ref y, view.width, "LW_Tab_Garrison".Translate(Mathf.RoundToInt(s.garrison), s.unrest.ToStringPercent()));
            int territory = Territory.TileCount(st);
            if (territory > 0) Line(ref y, view.width, CountLabel.Of("LW_Inspect_Territory", territory));
            if (Roads.InspectLine(st) is string road) Line(ref y, view.width, road);
            DrawRoadHistory(st, view.width, outer, ref y);
            if (s.specialty != null) Line(ref y, view.width, "LW_Tab_KnownFor".Translate(s.specialty.specialtyLabel));
            if (s.growthState != GrowthState.Unknown) Line(ref y, view.width, ("LW_Tab_Growth_" + s.growthState).Translate()); // known after the first day
            float season = s.SeasonFactor(LWDefOf.LW_Food, s.TwelfthNow);
            float eat = s.DailyConsumption(LWDefOf.LW_Food);
            int reserve = eat <= 0f ? 0 : Mathf.RoundToInt(s.Stock(LWDefOf.LW_Food) / eat);
            if (Mathf.Abs(season - 1f) >= 0.15f)
                Line(ref y, view.width, (season > 1f ? "LW_Tab_Harvest" : "LW_Tab_LeanSeason").Translate(season.ToString("F2"), CountLabel.Days(reserve)));
            else Line(ref y, view.width, "LW_Tab_FoodReserve".Translate(CountLabel.Days(reserve)));
            if (s.HoldsFairs) Line(ref y, view.width, "LW_Tab_YearlyFair".Translate(s.FairTwelfth.GetQuadrum().Label()));
            if (Fame.Line(s, s.fame > 0f && LivingWorldMod.Settings.worldParties ? MayVisitThisHour(s, Find.TickManager.TicksGame) : null) is string fame) Line(ref y, view.width, fame);
            if (ArmsTrade.TabLine(s) is string arms) Line(ref y, view.width, arms);
            if (Sieges.TownLine(s) is string siege) Line(ref y, view.width, siege);
            AidRequest aid = AidRequests.ActiveFor(st.ID);
            if (aid != null) Line(ref y, view.width, "LW_Inspect_Aid".Translate(aid.commodity.label, Mathf.RoundToInt(aid.wanted - aid.delivered), (aid.deadlineTicks - Find.TickManager.TicksGame).ToStringTicksToPeriod()));
            if (RoadContracts.TabLine(st) is string rc) Line(ref y, view.width, rc);
            if (Tributaries.HeldFor(st) is TributaryRecord held) TributaryBlock(ref y, view.width, held, st);
            y += 8f;
            DrawFaiths(s, view.width, ref y);
            DrawPeoples(s, view.width, ref y);
            // Market: stock against what the town wants, and the price it pays.
            bool traceRepaint = Testing.UiTour.ExpectsTraceRepaint(this);
            // v0.4 G lane C (specs/followups.md §G3): the followup steps trace their own rows; bypass trade tracing and auto-scroll.
            if (Testing.UiTour.WatchingFollowups(this)) traceRepaint = false;
            bool marketRepaint = traceRepaint && Testing.UiTour.IsMarketAdviceStep;
            bool memoryRepaint = traceRepaint && Testing.UiTour.IsTownMemoryStep;
            float marketTop = y;
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, y, view.width, 18f), "LW_Tab_MarketHeader".Translate());
            if (!LivingWorldMod.Settings.marketPrices)
            {
                y += 18f;
                Widgets.Label(new Rect(0f, y, view.width, 18f), "LW_Audit_OffPrices".Translate());
            }
            GUI.color = Color.white;
            y += 18f;
            List<string> visibleTradeRows = traceRepaint && !marketRepaint ? new List<string>() : null;
            float tradeTop = y, tradeBottom = y;
            (int? entryId, string row) memory = default;
            if (TraceContext.Live != null && s.LastTrade != null)
            {
                Text.Font = GameFont.Small;
                foreach (string row in SettlementTradeMemory.Lines(s))
                {
                    float top = y;
                    Line(ref y, view.width, row);
                    if (top >= scroll.y && y <= scroll.y + outer.height) visibleTradeRows?.Add(row);
                }
                tradeBottom = y;
                memory = ReadTownMemory(s);
                if (memory.row != null)
                {
                    float top = y;
                    Line(ref y, view.width, memory.row);
                    if (memoryRepaint && top >= scroll.y && y <= scroll.y + outer.height) visibleTradeRows?.Add(memory.row);
                }
                if (memoryRepaint) tradeBottom = y;
                Text.Font = GameFont.Tiny;
                y += 4f;
            }
            DrawMarketAdvice(s, view.width, ref y);
            foreach (CommodityDef c in Commodities.All)
            {
                float target = s.TargetStock(c);
                float fill = target <= 0f ? 1f : Mathf.Clamp01(s.Stock(c) / (target * 2f));
                float f = s.PriceFactor(c);
                Widgets.Label(new Rect(0f, y, 110f, 18f), c.LabelCap);
                var bar = new Rect(115f, y + 3f, 200f, 12f);
                Widgets.DrawBoxSolid(bar, new Color(0.15f, 0.15f, 0.15f));
                Widgets.DrawBoxSolid(bar.LeftPart(fill), c.color * 0.8f);
                Widgets.DrawBoxSolid(new Rect(bar.x + bar.width * 0.5f, bar.y - 2f, 1f, bar.height + 4f), Color.white * 0.6f); // target
                GUI.color = f > 1.15f ? new Color(1f, 0.5f, 0.4f) : f < 0.87f ? new Color(0.5f, 1f, 0.5f) : Color.white;
                Widgets.Label(new Rect(325f, y, 80f, 18f), "×" + f.ToString("F2"));
                GUI.color = Color.white;
                y += 18f;
            }
            if (marketRepaint) (tradeTop, tradeBottom) = (marketTop, y);
            Text.Font = GameFont.Small;
            y += 8f;
            // Notable people from here.
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (Figure fig in comp.figures)
            {
                if (fig.homeId != st.ID) continue;
                Line(ref y, view.width, $"{fig.name}, {fig.RoleLabel} ({("LW_People_Status_" + fig.status).Translate()})");
                if (fig.FeudOpen && fig.Alive)
                {
                    GUI.color = ColorLibrary.RedReadable;
                    Line(ref y, view.width, "   " + "LW_Inspect_Sworn".Translate(fig.nemesisName, fig.avenges ?? "?"));
                    GUI.color = Color.white;
                }
            }
            y += 4f;
            // Recent history of the town: chronicle entries and quiet recoveries from famine, newest first (v0.4 4.4 A2).
            Text.Font = GameFont.Tiny;
            foreach (string text in HistoryRowsFor(s, memory.entryId))
            {
                float h = Text.CalcHeight(text, view.width);
                var rowRect = new Rect(0f, y, view.width, h);
                Widgets.Label(rowRect, text);
                // v0.4 G lane C (specs/followups.md §G3): the scoped tour observer sees every painted history row.
                if (Testing.UiTour.WatchingFollowups(this))
                    Testing.UiTour.ObserveFollowup(this, "recovery", s.Settlement.ID, text, rowRect, outer, ref scroll);
                y += h + 2f;
            }
            Text.Font = GameFont.Small;
            lastHeight = y + 10f;
            Widgets.EndScrollView();
            if (traceRepaint)
            {
                if (tradeTop < scroll.y || tradeBottom > scroll.y + outer.height)
                    scroll.y = Mathf.Max(0f, tradeTop - (marketRepaint ? 8f : 30f));
                else
                    Testing.UiTour.TraceRepaint(this, marketRepaint ? MarketAdvice : visibleTradeRows);
            }
        }

        /// <summary>
        /// <see cref="HistoryRows"/> for this tab, cached: the rows are re-read only when the town, its chronicle and its
        /// revision, the excluded entry, the recovery list, the town's label, its longitude or the language changed (v0.4 17).
        /// </summary>
        private List<string> HistoryRowsFor(CompSettlementLife s, int? excludeEntryId)
        {
            ChronicleLog log = LivingWorldComponent.Instance?.chronicle;
            Vector2 ll = Territory.LayerOf(s.Settlement.Tile) != null ? Find.WorldGrid.LongLatOf(s.Settlement.Tile) : Vector2.zero;
            int count = s.recoveryTicks?.Count ?? 0;
            int last = count > 0 ? s.recoveryTicks[count - 1] : 0;
            int revision = log?.Revision ?? -1;
            if (ReferenceEquals(histTown, s) && ReferenceEquals(histLog, log) && histRevision == revision
                && histExclude == (excludeEntryId ?? int.MinValue) && histCount == count && histLastTick == last
                && histLabel == s.Settlement.Label && histLongitude.Equals(ll)
                && ReferenceEquals(histLanguage, LanguageDatabase.activeLanguage))
                return histRows;
            histRows = HistoryRows(log?.entries, s, excludeEntryId);
            histTown = s;
            histLog = log;
            histRevision = revision;
            histExclude = excludeEntryId ?? int.MinValue;
            histCount = count;
            histLastTick = last;
            histLabel = s.Settlement.Label;
            histLongitude = ll;
            histLanguage = LanguageDatabase.activeLanguage;
            return histRows;
        }

        /// <summary>
        /// Rows of the town's recent history: its chronicle entries and its quiet recoveries from famine (v0.4 4.4 A2), newest
        /// first, at most 12, the town's own memory entry excluded. On equal absolute ticks the chronicle entry comes first, then
        /// the recovery, then descending entry id. Dates are formatted at the town's longitude. The twelve are selected before
        /// any of them is formatted (v0.4 17).
        /// </summary>
        internal static List<string> HistoryRows(List<ChronicleEntry> history, CompSettlementLife s, int? excludeEntryId)
        {
            var rows = new List<(int ticksAbs, int kind, int id, ChronicleEntry entry)>();
            if (history != null)
            {
                foreach (ChronicleEntry e in history)
                {
                    if (e == null || e.worldObjectId != s.Settlement.ID || e.id == excludeEntryId) continue;
                    rows.Add((e.ticksAbs, 0, e.id, e));
                }
            }
            if (s.recoveryTicks != null)
            {
                foreach (int tick in s.recoveryTicks)
                    rows.Add((tick, 1, 0, null));
            }
            rows.Sort((a, b) =>
            {
                int byTick = b.ticksAbs.CompareTo(a.ticksAbs);
                if (byTick != 0) return byTick;
                int byKind = a.kind.CompareTo(b.kind); // the chronicle entry first on a tie
                if (byKind != 0) return byKind;
                return b.id.CompareTo(a.id); // then descending entry id
            });
            if (rows.Count > 12) rows.RemoveRange(12, rows.Count - 12); // only the twelve that are shown are formatted
            Vector2 ll = Territory.LayerOf(s.Settlement.Tile) != null ? Find.WorldGrid.LongLatOf(s.Settlement.Tile) : Vector2.zero;
            var text = new List<string>(rows.Count);
            foreach ((int ticksAbs, int kind, int id, ChronicleEntry entry) row in rows)
            {
                text.Add(row.kind == 0
                    ? $"{GenDate.DateFullStringAt(row.ticksAbs, ll)}: {row.entry.text}"
                    : "LW_Followup_Recovered".Translate(GenDate.DateFullStringAt(row.ticksAbs, ll).Named("DATE"), s.Settlement.Label.Named("TOWN")).Resolve());
            }
            return text;
        }

        /// <summary><see cref="Fame.MayVisit"/> for this town, asked again only when the town or the game hour changed.</summary>
        internal bool MayVisitThisHour(CompSettlementLife s, int now)
        {
            int hour = now / GenDate.TicksPerHour;
            if (visitsTownId != s.Settlement.ID || visitsHour != hour)
            {
                visitsVerdict = Fame.MayVisit(s);
                visitsTownId = s.Settlement.ID;
                visitsHour = hour;
                visitsChecks++;
            }
            return visitsVerdict;
        }

        /// <summary>The town's faiths (Ideology): a bar in each faith's colour, and a row of name and share under it. Nothing when the part is inert.</summary>
        private static void DrawFaiths(CompSettlementLife s, float width, ref float y)
        {
            if (!Dlc.Faiths || s.faithKeys == null || s.faithShares == null || s.faithKeys.Count == 0) return;
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, y, width, 18f), "LW_Tab_FaithHeader".Translate());
            GUI.color = Color.white;
            y += 18f;
            var bar = new Rect(0f, y + 2f, 315f, 12f);
            Widgets.DrawBoxSolid(bar, new Color(0.15f, 0.15f, 0.15f));
            float x = bar.x;
            for (int i = 0; i < s.faithKeys.Count && i < s.faithShares.Count; i++)
            {
                float w = bar.width * s.faithShares[i];
                Widgets.DrawBoxSolid(new Rect(x, bar.y, w, bar.height), Faiths.Resolve(s.faithKeys[i])?.Color ?? Color.gray);
                x += w;
            }
            string[] rows = Faiths.TabRows(s, out int[] index, out string tip);
            TooltipHandler.TipRegion(bar, tip);
            y += 18f;
            for (int i = 0; i < rows.Length; i++)
            {
                Widgets.DrawBoxSolid(new Rect(0f, y + 4f, 10f, 10f), Faiths.Resolve(s.faithKeys[index[i]])?.Color ?? Color.gray);
                Widgets.Label(new Rect(16f, y, width - 16f, 18f), rows[i]);
                y += 18f;
            }
            Text.Font = GameFont.Small;
            y += 8f;
        }

        private static readonly Color[] PeoplesPalette =
        {
            new Color(0.80f, 0.60f, 0.35f), new Color(0.45f, 0.65f, 0.85f), new Color(0.55f, 0.80f, 0.50f), new Color(0.85f, 0.45f, 0.45f), new Color(0.70f, 0.55f, 0.85f),
            new Color(0.85f, 0.80f, 0.40f), new Color(0.40f, 0.80f, 0.80f), new Color(0.85f, 0.55f, 0.75f), new Color(0.60f, 0.60f, 0.45f), new Color(0.55f, 0.55f, 0.75f),
        };

        /// <summary>The town's peoples (Biotech): a bar with a segment per people shown (one grey segment for the rest), and a row with the xenotype's icon, name and share under it. Nothing when the part is inert.</summary>
        private static void DrawPeoples(CompSettlementLife s, float width, ref float y)
        {
            string[] rows = Peoples.TabRows(s, out int[] index, out string tip);
            if (rows == null || rows.Length == 0) return;
            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, y, width, 18f), "LW_Tab_PeoplesHeader".Translate());
            GUI.color = Color.white;
            y += 18f;
            var bar = new Rect(0f, y + 2f, 315f, 12f);
            Widgets.DrawBoxSolid(bar, new Color(0.45f, 0.45f, 0.45f));
            float x = bar.x;
            for (int i = 0; i < rows.Length; i++)
            {
                if (index[i] < 0) continue;
                float w = bar.width * s.xenoShares[index[i]];
                Widgets.DrawBoxSolid(new Rect(x, bar.y, w, bar.height), PeoplesPalette[i % PeoplesPalette.Length]);
                x += w;
            }
            TooltipHandler.TipRegion(bar, tip);
            y += 18f;
            for (int i = 0; i < rows.Length; i++)
            {
                Widgets.DrawBoxSolid(new Rect(0f, y + 7f, 4f, 4f), index[i] < 0 ? new Color(0.45f, 0.45f, 0.45f) : PeoplesPalette[i % PeoplesPalette.Length]);
                Texture2D icon = index[i] < 0 ? null : Peoples.Resolve(s.xenoKeys[index[i]])?.Icon;
                if (icon != null)
                {
                    GUI.color = XenotypeDef.IconColor;
                    GUI.DrawTexture(new Rect(8f, y + 1f, 16f, 16f), icon);
                    GUI.color = Color.white;
                }
                Widgets.Label(new Rect(28f, y, width - 28f, 18f), rows[i]);
                y += 18f;
            }
            Text.Font = GameFont.Small;
            y += 8f;
        }

        /// <summary>A town the colony holds: since when, how its faction stands with the colony, and the war its old masters wage for it.</summary>
        private static void TributaryBlock(ref float y, float width, TributaryRecord held, Settlement st)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            y += 6f;
            GUI.color = new Color(0.75f, 0.9f, 1f);
            Line(ref y, width, "LW_Tab_Tributary".Translate(Tributaries.ColonyLabel(st)));
            GUI.color = Color.white;
            Line(ref y, width, "LW_Tab_Tributary_Since".Translate((SimClock.Now - held.heldSinceTicks).ToStringTicksToPeriod(allowSeconds: false)));
            Faction client = comp.FactionById(held.clientFactionId);
            if (client != null) Line(ref y, width, "LW_Faction_PlayerRelation".Translate(client.PlayerRelationKind.GetLabelCap(), client.PlayerGoodwill.ToStringWithSign()));
            foreach (War w in comp.wars)
                if (w.Active && w.id == held.reconquestWarId)
                    Line(ref y, width, "LW_Tab_Tributary_War".Translate(held.oldFactionName));
            if (!Tributaries.Enabled) return;
            CompSettlementLife life = st.GetComponent<CompSettlementLife>();
            Line(ref y, width, "LW_Tab_Tribute_Rate".Translate(Tributaries.RateLabel(held.rate), Tributaries.Share(held.rate).ToStringPercent()));
            if (held.rate == TributeRate.Suspended) Line(ref y, width, "LW_Tab_Tribute_Suspended".Translate());
            else if (!Tributaries.Demanded(held, st)) Line(ref y, width, "LW_Tab_Tribute_NoColony".Translate());
            else Line(ref y, width, "LW_Tab_Tribute_Accrued".Translate(Mathf.RoundToInt(held.accruedSilver)));
            foreach (string goodsLine in Tributaries.GoodsLines(held, st)) Line(ref y, width, goodsLine);
            if (held.payments > 0 || held.missed > 0) Line(ref y, width, "LW_Tab_Tribute_Paid".Translate(Mathf.RoundToInt(held.paidTotal), held.payments, held.missed));
            int now = SimClock.Now;
            if (held.protectedUntilTick > now) Line(ref y, width, "LW_Tab_Tributary_Protected".Translate((held.protectedUntilTick - now).ToStringTicksToPeriod()));
            if (held.abandonedUntilTick > now) Line(ref y, width, "LW_Tab_Tributary_Abandoned".Translate((held.abandonedUntilTick - now).ToStringTicksToPeriod()));
            if (life != null && life.unrest >= Tuning.T.tributaryWarnUnrest) Line(ref y, width, "LW_Tab_Tribute_Restless".Translate(life.unrest.ToStringPercent()));
        }

        /// <summary>
        /// v0.4 followups F: the three most recent retained pair-days of the dated road history, Small font with a local
        /// wrap. The rows are re-read only when the state, its mutation version, the day or the selection changed, or when
        /// what the cached text was painted from no longer holds (v0.4 16: an endpoint razed, renamed or gone inactive, or
        /// another language); a zero-arrival row is an instant delivery, and no path is ever drawn.
        /// </summary>
        private void DrawRoadHistory(Settlement town, float width, Rect viewport, ref float y)
        {
            RoadState st = Roads.State;
            if (st == null) return;
            int ticksAbs = SimClock.TicksAbs;
            int day = ticksAbs / GenDate.TicksPerDay;
            if (roadHistState != st || roadHistVersion != st.historyVersion || roadHistDay != day || roadHistTownId != town.ID
                || !ReferenceEquals(roadHistLanguage, LanguageDatabase.activeLanguage) || roadHistDisplay != LivingWorldMod.Settings.showRoadHistory
                || !EndpointsAsPainted())
            {
                roadHistState = st;
                roadHistVersion = st.historyVersion;
                roadHistDay = day;
                roadHistTownId = town.ID;
                roadHistLanguage = LanguageDatabase.activeLanguage;
                roadHistDisplay = LivingWorldMod.Settings.showRoadHistory; // v0.4 X
                roadHistRows = RoadHistory.Selected(st, town, ticksAbs);
                roadHistLabels = new List<(string, string)>(roadHistRows.Count);
                roadHistText = new List<string>();
                foreach (RoadDay row in roadHistRows)
                {
                    Roads.SplitKey(row.pair, out int a, out int b);
                    roadHistLabels.Add((LivingWorldComponent.WorldObjectById(a)?.Label, LivingWorldComponent.WorldObjectById(b)?.Label));
                    roadHistText.AddRange(RoadHistory.LineTexts(row));
                }
            }
            if (roadHistText == null) return;
            foreach (string text in roadHistText)
            {
                float h = Text.CalcHeight(text, width);
                var rowRect = new Rect(0f, y, width, h);
                Widgets.Label(rowRect, text);
                // v0.4 G lane C (specs/followups.md §G3): the scoped tour observer sees every painted road row.
                if (Testing.UiTour.WatchingFollowups(this))
                    Testing.UiTour.ObserveFollowup(this, "road", town.ID, text, rowRect, viewport, ref scroll);
                y += h + 2f;
            }
        }

        /// <summary>
        /// v0.4 16: every row the cached text was painted from still names the very towns it named, and both of them are still
        /// registered, active settlements. One razing, rename or inactivity on the same day rebuilds the text instead of
        /// painting a town that is no longer there.
        /// </summary>
        private bool EndpointsAsPainted()
        {
            if (roadHistRows == null || roadHistLabels == null || roadHistRows.Count != roadHistLabels.Count) return false;
            for (int i = 0; i < roadHistRows.Count; i++)
            {
                Roads.SplitKey(roadHistRows[i].pair, out int a, out int b);
                if (!(LivingWorldComponent.WorldObjectById(a) is Settlement first) || !(LivingWorldComponent.WorldObjectById(b) is Settlement second)) return false;
                if (first.Label != roadHistLabels[i].first || second.Label != roadHistLabels[i].second) return false;
                if (first.GetComponent<CompSettlementLife>() is not { Active: true } || second.GetComponent<CompSettlementLife>() is not { Active: true }) return false;
            }
            return true;
        }

        private static void Line(ref float y, float width, string text)
        {
            float h = Text.CalcHeight(text, width);
            Widgets.Label(new Rect(0f, y, width, h), text);
            y += h;
        }
    }
}
