using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The pin that follows or unfollows a faction, a town or a person (vanilla's own pin textures: filled when followed).</summary>
    internal static class FollowButton
    {
        private static readonly Color Off = new Color(0.6f, 0.6f, 0.6f, 0.8f);
        private static Texture2D pin, outline;

        /// <summary>Draws the pin in <paramref name="r"/> (draw it before the row's own invisible button, so its click comes first). True when it was clicked and the list changed.</summary>
        internal static bool Draw(Rect r, FollowKind kind, int id, string label, bool doMouseoverSound = true)
        {
            bool on = Follows.Is(kind, id);
            pin ??= ContentFinder<Texture2D>.Get("UI/Icons/Pin");
            outline ??= ContentFinder<Texture2D>.Get("UI/Icons/Pin-Outline");
            TooltipHandler.TipRegion(r, (on ? "LW_Unfollow" : "LW_Follow").Translate());
            return Widgets.ButtonImage(r, on ? pin : outline, on ? Color.white : Off, Color.white, doMouseoverSound) && Follows.Toggle(kind, id, label);
        }
    }

    /// <summary>The Region page: the news of what the player follows, and what happened near the colony lately.</summary>
    public partial class Page_Region : ChroniclePage
    {
        /// <summary>One followed key with its newest matching entry (null: none) and whether its target is still in the world.</summary>
        internal sealed class FollowRow
        {
            internal FollowKey key;
            internal ChronicleEntry newest;
            internal bool exists;
        }

        private const float RebuildSeconds = 0.5f;

        private Vector2 scroll;
        internal readonly List<FollowRow> followRows = new List<FollowRow>();
        internal readonly List<ChronicleEntry> near = new List<ChronicleEntry>();
        // The newest entry that matches each followed key: found by one pass over the chronicle, then extended from the last id looked at.
        private readonly Dictionary<(FollowKind, int), int> newestId = new Dictionary<(FollowKind, int), int>();
        private int scannedId;
        private int newestFollowRevision = -1;
        private ChronicleLog newestLog;
        // What the lists were built from; they are rebuilt when it changes, at most twice a second.
        private ChronicleLog builtLog;
        private NewsRelevance.Context builtContext;
        private int builtRevision = -1, builtFollowRevision = -1, builtDay = -1;
        private float builtAt;
        private const float HeaderHeight = 30f, HintHeight = 26f;
        /// <summary>The open matters (capped at <see cref="LivingWorldTuningDef.regionMattersMax"/>), how many more there were, and how often they were built.</summary>
        internal readonly List<Matter> matters = new List<Matter>();
        internal int mattersMore, mattersBuilds;
        private List<Matter> matterUnits = new List<Matter>();
        private int mattersPage;
        private int mattersHour = -1, mattersRevision = -1;
        private float mattersAt;
        private bool mattersBuilt;
        private bool aidPricing, figuresEnabled;
        private readonly List<(int id, int town, float left, int deadline, CommodityDef good)> aidRows = new();

        private readonly List<(int figure, int order, int town, OpenMatters.Collection route)> collectionRows = new();

        private readonly List<(int band, int goal, int contract, int owner)> marches = new();

        private readonly List<(WorldParty party, TripStage stage, int destination, bool visible, int collector)> trips = new();

        private bool MattersChanged(int now, bool record)
        {
            if (record) marches.Clear();
            int seen = 0;
            foreach (var band in WorldParty.All)
            {
                if (!OpenMatters.ShowMarch(band)) continue;
                var key = (band.ID, band.destinationId, band.recordId, band.Destination.Faction.loadID);
                if (record) marches.Add(key);
                else if (seen >= marches.Count || marches[seen] != key) return true;
                seen++;
            }
            if (seen != marches.Count) return true;
            if (record) trips.Clear();
            seen = 0;
            foreach (var party in Couriers.Trips)
            {
                var load = party.courier;
                if (load.stage == TripStage.Homeward) continue;
                var key = (party, load.stage, party.destinationId, party.PublicGoal, load.collectorId);
                if (record) trips.Add(key);
                else if (seen >= trips.Count || trips[seen] != key) return true;
                seen++;
            }
            if (seen != trips.Count) return true;
            var settings = LivingWorldMod.Settings;
            if (record)
            {
                aidPricing = settings.marketPrices;
                figuresEnabled = settings.figures;
                aidRows.Clear();
                collectionRows.Clear();
            }
            else if (aidPricing != settings.marketPrices || figuresEnabled != settings.figures) return true;
            int index = 0;
            foreach (var request in LivingWorldComponent.Instance.aidRequests)
            {
                if (!AidRequests.IsCurrent(request, now)) continue;
                var row = (request.id, request.settlementId, request.wanted - request.delivered, request.deadlineTicks, request.commodity);
                if (record) aidRows.Add(row);
                else if (index >= aidRows.Count || aidRows[index] != row) return true;
                index++;
            }
            if (index != aidRows.Count) return true;
            index = 0;
            foreach (var figure in LivingWorldComponent.Instance.figures)
            {
                if (figure.commissionDef == null) continue;
                var town = LivingWorldComponent.WorldObjectById(figure.homeId) as Settlement;
                var row = (figure.id, figure.commissionId, figure.homeId, OpenMatters.RouteFor(figure, town));
                if (record) collectionRows.Add(row);
                else if (index >= collectionRows.Count || collectionRows[index] != row) return true;
                index++;
            }
            return index != collectionRows.Count;
        }

        public override string Label => "LW_Tab_Region".Translate();

        public override void OnOpen()
        {
            scroll = Vector2.zero;
            builtLog = null;
            newestLog = null; // no hold on the log of a game that has been left
            anniversaryLog = null;
            anniversary = default;
            mattersBuilt = false;
            mattersPage = 0;
        }

        public override void Draw(Rect rect)
        {
            if (LivingWorldComponent.Instance?.chronicle is not { } log) return;
            Refresh(log, Find.TickManager.TicksGame, Time.realtimeSinceStartup);
            const float rowH = 46f;
            float width = rect.width - 16f;
            bool wrap = Text.WordWrap;
            Text.WordWrap = true;
            Text.Font = GameFont.Small;
            float height = HeaderHeight * 3 + MattersHeight(width)
                           + (followRows.Count == 0 ? HintHeight : followRows.Count * rowH)
                           + (near.Count == 0 ? HintHeight : near.Count * rowH) + AnniversaryHeight(rowH);
            var view = new Rect(0f, 0f, width, height);
            Widgets.BeginScrollView(rect, ref scroll, view);
            float y = 0f;
            Header(ref y, view.width, "LW_Region_Matters".Translate());
            if (matters.Count == 0) Hint(ref y, view.width, "LW_Region_MattersNone".Translate());
            for (int i = 0; i < matters.Count; i++)
            {
                Matter unit = matters[i];
                if (unit.groupedAfter == null)
                {
                    DrawMatter(ref y, 0f, width, unit, i);
                    continue;
                }

                float heading = TradeHeaderHeight(unit, width);
                Widgets.Label(new Rect(8f, y + 2f, width - 16f, heading - 4f), unit.groupHeader);
                y += heading;
                DrawMatter(ref y, TradeIndent, width - TradeIndent, unit, i);
                foreach (Matter action in unit.groupedAfter)
                    DrawMatter(ref y, TradeIndent, width - TradeIndent, action, i);
            }
            DrawMattersPager(ref y, width);
            Text.WordWrap = wrap;
            DrawAnniversary(ref y, view.width, rowH, rect.height);
            Header(ref y, view.width, "LW_Region_Followed".Translate());
            if (followRows.Count == 0) Hint(ref y, view.width, "LW_Region_FollowedNone".Translate());
            for (int i = 0; i < followRows.Count; i++)
            {
                DrawFollowed(new Rect(0f, y, view.width, rowH - 2f), followRows[i], i);
                y += rowH;
            }
            Header(ref y, view.width, "LW_Region_Near".Translate(Tuning.T.regionNearDays));
            if (near.Count == 0) Hint(ref y, view.width, "LW_Region_NearNone".Translate());
            for (int i = 0; i < near.Count; i++)
            {
                Page_News.DrawEntry(new Rect(0f, y, view.width, rowH - 2f), near[i], i);
                y += rowH;
            }
            Widgets.EndScrollView();
        }

        /// <summary>What <see cref="Draw"/> does before it draws: rebuilds what the log, the follow list, the day or the hour have made stale (the lists and the matters each on their own stamps).</summary>
        internal void Refresh(ChronicleLog log, int now, float realNow, int? ticksAbs = null)
        {
            PlanetTile home = Neighbourhood.Home?.Tile ?? PlanetTile.Invalid;
            bool changed = builtLog != log || builtFollowRevision != Follows.Revision;
            if (changed || builtContext?.home != home
                || ((builtRevision != log.Revision || builtDay != GenDate.DaysPassed) && realNow - builtAt >= RebuildSeconds))
                Rebuild(log, NewsRelevance.Build(home));
            RefreshMatters(now, realNow, force: changed, log.Revision);
            RefreshAnniversary(TraceContext.Live == null ? null : log, now, ticksAbs ?? SimClock.TicksAbs, realNow, builtContext);
        }

        private static void Header(ref float y, float width, string text)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, y, width, HeaderHeight), text);
            Text.Font = GameFont.Small;
            y += HeaderHeight;
        }

        private static void Hint(ref float y, float width, string text)
        {
            GUI.color = Color.gray;
            Widgets.Label(new Rect(8f, y, width - 8f, HintHeight), text);
            GUI.color = Color.white;
            y += HintHeight;
        }

        private const float TradeIndent = 12f;
        private const float PagerHeight = 30f;

        private bool HasMattersPager => mattersPage > 0 || mattersMore > 0;

        private float MattersHeight(float width)
        {
            float height = HasMattersPager ? PagerHeight : 0f;
            if (matters.Count == 0) return height + HintHeight;
            foreach (Matter unit in matters)
            {
                if (unit.groupedAfter == null)
                {
                    height += MatterHeight(unit, width);
                    continue;
                }

                height += TradeHeaderHeight(unit, width) + MatterHeight(unit, width - TradeIndent);
                foreach (Matter action in unit.groupedAfter) height += MatterHeight(action, width - TradeIndent);
            }
            return height;
        }

        private static float TradeHeaderHeight(Matter m, float width) => Text.CalcHeight(m.groupHeader, width - 16f) + 4f;

        private static bool WrapMatter(Matter m) => m.kind is MatterKind.Aid or MatterKind.Commission or MatterKind.WarDead;

        private static (float action, float due) MatterTextHeight(Matter m, float width)
        {
            if (!WrapMatter(m)) return (22f, 18f);
            float action = Text.CalcHeight(m.what, width - 16f);
            if (m.due == null) return (action, 0f);
            Text.Font = GameFont.Tiny;
            float due = Text.CalcHeight(m.due, width - 16f);
            Text.Font = GameFont.Small;
            return (action, due);
        }

        private static float MatterHeight(Matter m, float width)
        {
            var (action, due) = MatterTextHeight(m, width);
            return action + due + 6f;
        }

        private void DrawMattersPager(ref float y, float width)
        {
            if (!HasMattersPager) return;
            float buttonWidth = (width - 8f) / 2f;
            if (mattersPage > 0 && Widgets.ButtonText(new Rect(0f, y, buttonWidth, PagerHeight - 4f), "LW_Notices2_MattersPrevious".Translate()))
                TurnMattersPage(-1);
            else if (mattersMore > 0 && Widgets.ButtonText(new Rect(buttonWidth + 8f, y, buttonWidth, PagerHeight - 4f), "LW_Notices2_MattersNext".Translate(mattersMore)))
                TurnMattersPage(1);
            y += PagerHeight;
        }

        private void DrawMatter(ref float y, float x, float width, Matter m, int i)
        {
            if (m.target.WorldObject is WorldParty band && m.kind is MatterKind.Siege or MatterKind.Hire
                && !OpenMatters.ShowMarch(band)) return;
            var (action, due) = MatterTextHeight(m, width);
            var row = new Rect(x, y, width, action + due + 4f);
            y += row.height + 2f;
            if (i % 2 == 0) Widgets.DrawLightHighlight(row);
            x += 8f;
            float w = width - 16f;
            bool wrap = WrapMatter(m);
            Text.Anchor = TextAnchor.UpperLeft;
            Widgets.Label(new Rect(x, row.y + 2f, w, action), wrap ? m.what : m.what.Truncate(w));
            if (m.due != null)
            {
                Text.Font = GameFont.Tiny;
                GUI.color = m.urgent ? ColorLibrary.RedReadable : Color.gray;
                Widgets.Label(new Rect(x, row.y + 2f + action, w, due), wrap ? m.due : m.due.Truncate(w));
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
            }
            if (Mouse.IsOver(row))
            {
                Widgets.DrawHighlight(row);
                TooltipHandler.TipRegion(row, m.due == null ? m.what : m.what + "\n" + m.due);
            }
            if (Widgets.ButtonInvisible(row))
            {
                int now = Find.TickManager.TicksGame;
                if (MattersChanged(now, false))
                    RefreshMatters(now, Time.realtimeSinceStartup, true, LivingWorldComponent.Instance.chronicle.Revision);
                else if (OpenMatters.Alive(m.target)) CameraJumper.TryJumpAndSelect(m.target);
            }
        }

        private static void DrawFollowed(Rect row, FollowRow r, int i)
        {
            if (i % 2 == 0) Widgets.DrawLightHighlight(row);
            FollowButton.Draw(new Rect(row.x + 8f, row.y + 11f, 24f, 24f), r.key.kind, r.key.id, r.key.label);
            // A target that is gone stays on the list dimmed (and cannot be jumped to).
            GUI.color = r.exists ? Color.white : Color.gray;
            Text.Anchor = TextAnchor.MiddleLeft;
            string label = r.exists ? r.key.label : "LW_Region_Gone".Translate(r.key.label).Resolve();
            Widgets.Label(new Rect(row.x + 40f, row.y, 190f, row.height), label.Truncate(190f));
            Text.Anchor = TextAnchor.UpperLeft;
            float x = row.x + 240f, w = row.width - 250f;
            if (r.newest != null)
            {
                Text.Font = GameFont.Tiny;
                GUI.color = Color.gray;
                Widgets.Label(new Rect(x, row.y, w, 18f), r.newest.DateString);
                GUI.color = r.exists ? Color.white : Color.gray;
                Text.Font = GameFont.Small;
                Widgets.Label(new Rect(x, row.y + 16f, w, row.height - 16f), r.newest.text.Truncate(w));
            }
            else
            {
                GUI.color = Color.gray;
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(x, row.y, w, row.height), "LW_Region_FollowedQuiet".Translate());
                Text.Anchor = TextAnchor.UpperLeft;
            }
            GUI.color = Color.white;
            if (Mouse.IsOver(row))
            {
                Widgets.DrawHighlight(row);
                if (r.newest != null) TooltipHandler.TipRegion(row, r.newest.text);
            }
            if (Widgets.ButtonInvisible(row) && r.exists)
            {
                GlobalTargetInfo target = r.newest != null && r.newest.Target.IsValid ? r.newest.Target : Follows.FallbackTarget(r.key);
                if (target.IsValid) CameraJumper.TryJumpAndSelect(target);
            }
        }

        /// <summary>
        /// Rebuilds the open matters when asked to (<paramref name="force"/>: the log or the follow list is another one), after the page was opened, or when the game hour or the
        /// chronicle's <paramref name="revision"/> (a delivery, a completed request, a siege's outcome) is not the one they were built at and half a second has passed since the last
        /// build (real time, as for the other lists). True when it rebuilt. The only matters call in <see cref="Refresh"/>.
        /// </summary>
        internal bool RefreshMatters(int now, float realNow, bool force, int revision)
        {
            int hour = now / GenDate.TicksPerHour;
            if (!force && mattersBuilt && !MattersChanged(now, false) && ((hour == mattersHour && revision == mattersRevision) || realNow - mattersAt < RebuildSeconds)) return false;
            MattersChanged(now, true);
            matterUnits = OpenMatters.BuildRegionUnits(now);
            TurnMattersPage(0);
            mattersHour = hour;
            mattersRevision = revision;
            mattersAt = realNow;
            mattersBuilt = true;
            mattersBuilds++;
            return true;
        }

        internal void TurnMattersPage(int direction)
        {
            int max = Mathf.Max(1, Tuning.T.regionMattersMax);
            int lastPage = Mathf.Max(0, matterUnits.Count - 1) / max;
            mattersPage = Mathf.Clamp(mattersPage + direction, 0, lastPage);
            int start = mattersPage * max;
            int end = Mathf.Min(start + max, matterUnits.Count);
            matters.Clear();
            for (int i = start; i < end; i++) matters.Add(matterUnits[i]);
            mattersMore = matterUnits.Count - end;
        }

        /// <summary>Rebuilds both lists: no drawing, no path search; one pass back over the last days of the chronicle and one over what is new for the followed keys.</summary>
        internal void Rebuild(ChronicleLog log, NewsRelevance.Context context = null)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            UpdateNewest(log, comp.followed);
            followRows.Clear();
            foreach (FollowKey k in comp.followed)
                followRows.Add(new FollowRow { key = k, newest = newestId.TryGetValue((k.kind, k.id), out int id) && id >= 0 ? log.Get(id) : null, exists = Follows.Exists(k) });
            context ??= NewsRelevance.Build();
            near.Clear();
            int since = SimClock.TicksAbs - Tuning.T.regionNearDays * GenDate.TicksPerDay;
            for (int i = log.entries.Count - 1; i >= 0; i--)
            {
                ChronicleEntry e = log.entries[i];
                if (e.ticksAbs < since) break;
                if (e.def.importance >= ChronicleImportance.Notable || NewsRelevance.Touches(e, context)) near.Add(e);
            }
            NewsRelevance.Sort(near, context);
            if (near.Count > Tuning.T.regionMaxRows) near.RemoveRange(Tuning.T.regionMaxRows, near.Count - Tuning.T.regionMaxRows);
            builtLog = log;
            builtContext = context;
            builtRevision = log.Revision;
            builtFollowRevision = Follows.Revision;
            builtDay = GenDate.DaysPassed;
            builtAt = Time.realtimeSinceStartup;
        }

        /// <summary>
        /// The newest matching entry of every followed key (an old one counts: a followed town's last news may be months old). A full pass when the
        /// list of keys changed, the chronicle is another one or was cut back, or a newest entry was pruned; else only the entries since the last pass.
        /// </summary>
        private void UpdateNewest(ChronicleLog log, List<FollowKey> followed)
        {
            List<ChronicleEntry> entries = log.entries;
            int lastId = entries.Count > 0 ? entries[entries.Count - 1].id : 0;
            bool full = newestLog != log || newestFollowRevision != Follows.Revision || scannedId > lastId;
            if (!full)
                foreach (int id in newestId.Values)
                    if (id >= 0 && log.Get(id) == null)
                    {
                        full = true;
                        break;
                    }
            if (full)
            {
                newestId.Clear();
                foreach (FollowKey k in followed) newestId[(k.kind, k.id)] = -1;
                scannedId = 0;
                newestLog = log;
                newestFollowRevision = Follows.Revision;
            }
            if (scannedId >= lastId) return;
            int start = entries.Count;
            while (start > 0 && entries[start - 1].id > scannedId) start--;
            for (int i = start; i < entries.Count; i++)
                foreach (FollowKey k in followed)
                    if (Follows.Matches(entries[i], k)) newestId[(k.kind, k.id)] = entries[i].id; // oldest first: the newest is the last to match
            scannedId = lastId;
        }
    }
}
