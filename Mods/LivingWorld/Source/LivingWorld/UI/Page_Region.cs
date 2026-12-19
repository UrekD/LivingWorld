using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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

        /// <summary>
        /// A followed town's quiet recovery from famine (v0.4 4.4 A2): its resolved row text, its wrapped height at the row's
        /// width (minus the label column, plus padding), and whether it hangs under the town's row (newer than its newest news)
        /// or stands alone. Rebuilt every draw; the text and height are cached per row (see <see cref="RecoveryKey"/>).
        /// </summary>
        private sealed class RecoveryView
        {
            internal FollowRow row;
            internal string text;
            internal float height;
            internal bool attached;
        }

        /// <summary>
        /// What a cached recovery row was built from: the row instance, the follow list's revision, the world day, the town's
        /// identity and liveness, the saved label, the newest entry, the newest recovery tick, the robbery memory's version
        /// (v0.4 4.4 D), the width, the font and the language. Any change rebuilds the text and the height.
        /// </summary>
        private struct RecoveryKey : IEquatable<RecoveryKey>
        {
            internal FollowRow row;
            internal int followRevision, robberyVersion, day, townId, newestId, tick;
            internal bool exists;
            internal string label;
            internal float width;
            internal GameFont font;
            internal LoadedLanguage language;

            public bool Equals(RecoveryKey o) =>
                ReferenceEquals(row, o.row) && followRevision == o.followRevision && robberyVersion == o.robberyVersion && day == o.day && townId == o.townId &&
                newestId == o.newestId && tick == o.tick && exists == o.exists &&
                label == o.label && width.Equals(o.width) && font == o.font && ReferenceEquals(language, o.language);

            public override int GetHashCode()
            {
                var h = new HashCode();
                h.Add(RuntimeHelpers.GetHashCode(row));
                h.Add(followRevision);
                h.Add(robberyVersion);
                h.Add(day);
                h.Add(townId);
                h.Add(newestId);
                h.Add(tick);
                h.Add(exists);
                h.Add(label);
                h.Add(width);
                h.Add(font);
                h.Add(language);
                return h.ToHashCode();
            }
        }

        /// <summary>A followed town's robbery line (v0.4 4.4 D): its resolved text and its wrapped height at the row's width, attached under the town's row while the memory lives.</summary>
        private sealed class RobberyView
        {
            internal FollowRow row;
            internal string text;
            internal float height;
        }

        /// <summary>
        /// What a cached robbery line was built from (v0.4 4.4 D): the row instance, the follow list's revision, the robbery
        /// memory's version, the world day, the town's identity, the saved label, the width, the font, the language and the
        /// v0.4 X display switch. Any change rebuilds the text and the height.
        /// </summary>
        private struct RobberyKey : IEquatable<RobberyKey>
        {
            internal FollowRow row;
            internal int followRevision, robberyVersion, day, townId;
            internal string label;
            internal float width;
            internal GameFont font;
            internal LoadedLanguage language;
            internal bool display;

            public bool Equals(RobberyKey o) =>
                ReferenceEquals(row, o.row) && followRevision == o.followRevision && robberyVersion == o.robberyVersion &&
                day == o.day && townId == o.townId && label == o.label && width.Equals(o.width) && font == o.font && ReferenceEquals(language, o.language) &&
                display == o.display;

            public override int GetHashCode()
            {
                var h = new HashCode();
                h.Add(RuntimeHelpers.GetHashCode(row));
                h.Add(followRevision);
                h.Add(robberyVersion);
                h.Add(day);
                h.Add(townId);
                h.Add(label);
                h.Add(width);
                h.Add(font);
                h.Add(language);
                h.Add(display);
                return h.ToHashCode();
            }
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
        private readonly List<RecoveryView> recoveries = new List<RecoveryView>();
        private readonly Dictionary<RecoveryKey, (string text, float height)> recoveryCache = new Dictionary<RecoveryKey, (string, float)>();
        // The robbery lines of the followed towns (v0.4 4.4 D): one wrapped cached line per matching live town, no separate target.
        private readonly List<RobberyView> robberies = new List<RobberyView>();
        private readonly Dictionary<RobberyKey, (string text, float height)> robberyCache = new Dictionary<RobberyKey, (string, float)>();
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
            recoveries.Clear();
            recoveryCache.Clear();
            robberies.Clear();
            robberyCache.Clear();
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
            BuildRecoveries(width); // every draw, even when the log has not moved (v0.4 4.4 A2)
            BuildRobberies(width); // and the robbery lines of the followed towns (v0.4 4.4 D)
            float followHeight = 0f;
            foreach (FollowRow r in followRows) followHeight += FollowRowHeight(r, width);
            float height = HeaderHeight * 3 + MattersHeight(width)
                           + (followRows.Count == 0 ? HintHeight : followHeight)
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
            DrawAnniversary(ref y, view.width, rowH, rect.height);
            Header(ref y, view.width, "LW_Region_Followed".Translate());
            if (followRows.Count == 0) Hint(ref y, view.width, "LW_Region_FollowedNone".Translate());
            for (int i = 0; i < followRows.Count; i++)
            {
                FollowRow r = followRows[i];
                float h = FollowRowHeight(r, width);
                // v0.4 19: the base row keeps its own rectangle - its highlight, tooltip and jump - and the summaries under it
                // are drawn outside it, so a click on a robbery or a recovery no longer jumps to the row's news target.
                DrawFollowed(new Rect(0f, y, view.width, 44f), r, i, HasAttachedSummary(r));
                float ry = y + 44f;
                if (RobberyOf(r) is { } robbery)
                {
                    var robberyRect = new Rect(240f, ry, view.width - 250f, robbery.height);
                    Widgets.Label(robberyRect, robbery.text);
                    // v0.4 G lane C (specs/followups.md §G3): the scoped tour observer sees every painted followup row.
                    if (Testing.UiTour.WatchingFollowups(this))
                        Testing.UiTour.ObserveFollowup(this, "robbery", r.key.id, robbery.text, robberyRect, rect, ref scroll);
                    ry += robbery.height;
                }
                if (RecoveryOf(r) is { attached: true } recovery)
                {
                    var recoveryRect = new Rect(240f, ry, view.width - 250f, y + h - ry);
                    Widgets.Label(recoveryRect, recovery.text);
                    if (Testing.UiTour.WatchingFollowups(this))
                        Testing.UiTour.ObserveFollowup(this, "recovery", r.key.id, recovery.text, recoveryRect, rect, ref scroll);
                }
                y += h;
            }
            // v0.4 19: a recovery older than the town's newest news is not shown at all - it stands under neither the news nor
            // the followed section (specs/followups.md §A2: alone or newer than the news).
            // The player's word wrap comes back before the near rows: the anniversary and followed sections above (robbery and
            // attached recovery included) draw under the same forced wrap their labels were measured at
            // (review 57af43c5092c F2; specs/followups.md §A2).
            Text.WordWrap = wrap;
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
            if (builtLog != log && builtLog != null)
            {
                recoveries.Clear(); // a game that has been left or replaced: the cached rows belonged to it
                recoveryCache.Clear();
                robberies.Clear();
                robberyCache.Clear();
            }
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
                else if (OpenMatters.Alive(m.target))
                    ClickMatterTarget(m, now);
            }
        }

        /// <summary>v0.4 N31: the row-click body, extracted verbatim from <see cref="DrawMatter"/>'s invisible button so the
        /// regression checks and the tour drive the real handler instead of replaying it. No behaviour change.</summary>
        internal void ClickMatterTarget(Matter m, int now)
        {
            // v0.4 4.6 C1: a Movement siege row briefly emphasises the live band it jumps to; unrelated rows jump as before.
            var jumpBand = MovementOverlay.SiegeRowCurrent(m, now);
            // v0.4 20: the deadline starts at the click, before the jump, not after it.
            double real = Time.realtimeSinceStartupAsDouble;
            var snapshot = WorldDrawLayer_LWMovement.ForCurrentWorld()?.Snapshot;
            // v0.4 20 (round 3): a siege row whose band is no longer a current siege row is stale - jumping to it
            // would select a band that is not sieging, so the click is refused before anything moves; the refusal
            // clears an old focus like every other click that does not arm a fresh one.
            if (m.kind == MatterKind.Siege && m.target.WorldObject is WorldParty && jumpBand == null)
            {
                snapshot?.Highlight(null, real);
                return;
            }
            // v0.4 20 (round 3): the source tab is escaped only where the emphasis is actually drawn (the
            // Movement overlay on); outside it a siege click is a plain jump and keeps the page it came from.
            var source = jumpBand != null && WorldOverlay.MovementMode ? MainTabWindow_Chronicle.CaptureSourceTab() : null;
            CameraJumper.TryJumpAndSelect(m.target);
            if (jumpBand != null)
            {
                if (MovementOverlay.ArmSelected(jumpBand, jumpBand.ID, real, real + MovementOverlay.HighlightSeconds)
                    && MovementOverlay.SiegeRowCurrent(m, now) == jumpBand)
                    snapshot?.Highlight(jumpBand, real);
                else snapshot?.Highlight(null, real); // v0.4 20 (round 3): a failed arm clears the old focus
                if (source != null) MainTabWindow_Chronicle.EscapeSourceTab(source);
            }
            else snapshot?.Highlight(null, real); // v0.4 20 (round 3): an unrelated row clears the old focus too
        }

        /// <summary>
        /// True when a robbery line or an attached quiet recovery hangs under the row (v0.4 4.4 A2/D). The quiet "no news yet"
        /// label is suppressed whenever one of them exists (specs/v04-plan.md §4: "Suppress LW_Region_FollowedQuiet when either
        /// summary exists"; specs/followups.md §A2): a followed town can carry a summary without a chronicle entry of its own.
        /// </summary>
        internal bool HasAttachedSummary(FollowRow r) => RobberyOf(r) != null || RecoveryOf(r) is { attached: true };

        private static void DrawFollowed(Rect row, FollowRow r, int i, bool summary)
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
            else if (!summary)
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

        /// <summary>
        /// The followed town of a row (null: not a town, gone, or no longer taking part in the simulation), and its quiet
        /// recovery rows for this draw (v0.4 4.4 A2): one per followed live town with recoveries, attached under the town's row
        /// when newer than its newest news (v0.4 19: an older one is not shown at all). The text and the measured height come
        /// from the cache and one view per follow is reused rather than reallocated every draw (v0.4 18).
        /// </summary>
        internal void BuildRecoveries(float width)
        {
            int index = 0;
            foreach (FollowRow r in followRows)
            {
                CompSettlementLife town = FollowedTown(r);
                List<int> ticks = town?.recoveryTicks;
                if (ticks == null || ticks.Count == 0) continue;
                int tick = ticks[ticks.Count - 1];
                bool attached = r.newest == null || tick > r.newest.ticksAbs;
                var key = new RecoveryKey
                {
                    row = r,
                    followRevision = Follows.Revision,
                    day = GenDate.DaysPassed,
                    townId = town.Settlement.ID,
                    newestId = r.newest?.id ?? -1,
                    tick = tick,
                    exists = r.exists,
                    label = r.key.label,
                    robberyVersion = r.key.robberyVersion,
                    width = width,
                    font = Text.Font,
                    language = LanguageDatabase.activeLanguage,
                };
                if (!recoveryCache.TryGetValue(key, out (string text, float height) cached))
                {
                    Vector2 ll = Territory.LayerOf(town.Settlement.Tile) != null ? Find.WorldGrid.LongLatOf(town.Settlement.Tile) : Vector2.zero;
                    string text = "LW_Followup_Recovered".Translate(GenDate.DateFullStringAt(tick, ll).Named("DATE"), r.key.label.Named("TOWN")).Resolve();
                    cached = (text, WrappedLabelHeight(text, width - 250f));
                    recoveryCache[key] = cached;
                }
                if (recoveries.Count <= index) recoveries.Add(new RecoveryView());
                RecoveryView view = recoveries[index];
                view.row = r;
                view.text = cached.text;
                view.height = cached.height;
                view.attached = attached;
                index++;
            }
            if (recoveries.Count > index) recoveries.RemoveRange(index, recoveries.Count - index);
        }

        private RecoveryView RecoveryOf(FollowRow r)
        {
            foreach (RecoveryView v in recoveries)
                if (ReferenceEquals(v.row, r)) return v;
            return null;
        }

        /// <summary>
        /// The robbery line of each followed live town whose memory still reaches today and the six previous days (v0.4 4.4 D):
        /// one wrapped cached line per town, attached under the town's row. Rebuilt every draw like the recoveries; razing or
        /// capture ends it (the town is no longer live), unfollowing deletes the memory itself. v0.4 18: the cache is keyed on
        /// the same absolute day the line expires on and is asked before anything is formatted, and one view per follow is
        /// reused instead of a new one every draw.
        /// </summary>
        internal void BuildRobberies(float width)
        {
            int index = 0;
            int today = SimClock.TicksAbs / GenDate.TicksPerDay;
            foreach (FollowRow r in followRows)
            {
                if (FollowedTown(r) == null) continue;
                var key = new RobberyKey
                {
                    row = r,
                    followRevision = Follows.Revision,
                    robberyVersion = r.key.robberyVersion,
                    day = today,
                    townId = r.key.id,
                    label = r.key.label,
                    width = width,
                    font = Text.Font,
                    language = LanguageDatabase.activeLanguage,
                    display = LivingWorldMod.Settings.showRobberyReports, // v0.4 X: a switch of the display invalidates the cached line
                };
                if (!robberyCache.TryGetValue(key, out (string text, float height) cached))
                {
                    string line = Follows.RobberyLine(r.key, SimClock.TicksAbs); // formatted only on a miss
                    cached = line == null ? (null, 0f) : (line, WrappedLabelHeight(line, width - 250f));
                    robberyCache[key] = cached;
                }
                if (cached.text == null) continue; // nothing within the window: this town carries no line
                if (robberies.Count <= index) robberies.Add(new RobberyView());
                RobberyView view = robberies[index];
                view.row = r;
                view.text = cached.text;
                view.height = cached.height;
                index++;
            }
            if (robberies.Count > index) robberies.RemoveRange(index, robberies.Count - index);
        }

        /// <summary>
        /// The wrapped height of a followed-section label at <paramref name="width"/> (v0.4 4.4 A2/D): word wrap is forced on
        /// for the measure and the player's setting restored after, so the cached height always matches the wrap state the
        /// draw pass draws under (specs/followups.md §A2: local word wrap, restoring the setting; review 57af43c5092c F2).
        /// </summary>
        private static float WrappedLabelHeight(string text, float width)
        {
            bool wrap = Text.WordWrap;
            Text.WordWrap = true;
            try { return Text.CalcHeight(text, width) + 4f; }
            finally { Text.WordWrap = wrap; }
        }

        private RobberyView RobberyOf(FollowRow r)
        {
            foreach (RobberyView v in robberies)
                if (ReferenceEquals(v.row, r)) return v;
            return null;
        }

        /// <summary>
        /// The height of a followed row (v0.4 4.4 A2, D): the 46-point base, plus the robbery line and the wrapped quiet recovery
        /// attached under it when one is newer than the row's newest news. Shared by the summing and the drawing pass, so the two
        /// always agree.
        /// </summary>
        internal float FollowRowHeight(FollowRow r, float width)
        {
            float height = 46f;
            if (RobberyOf(r) is { } robbery) height += robbery.height;
            if (RecoveryOf(r) is { attached: true } recovery) height += recovery.height;
            return height;
        }

        private static CompSettlementLife FollowedTown(FollowRow r)
        {
            if (r.key.kind != FollowKind.Town || !r.exists) return null;
            return LivingWorldComponent.WorldObjectById(r.key.id) as Settlement is { } st && st.GetComponent<CompSettlementLife>() is { Active: true } comp ? comp : null;
        }

        /// <summary>
        /// Rebuilds both lists: no drawing, no path search; one pass back over the last days of the chronicle and one over what is new for the followed keys.
        /// </summary>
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
