using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public partial class Page_Region
    {
        internal (int year, ChronicleEntry colony, ChronicleEntry nearby, ChronicleEntry world) anniversary;
        private ChronicleLog anniversaryLog;
        private int anniversaryRevision;
        private PlanetTile anniversaryHome;
        private float anniversaryRadius;
        private long anniversaryLanding;
        private float anniversaryAt;

        internal static (int year, ChronicleEntry colony, ChronicleEntry nearby, ChronicleEntry world) SelectAnniversary(
            ChronicleLog log, int ticksGame, int ticksAbs, NewsRelevance.Context context)
        {
            int year = ticksGame / GenDate.TicksPerYear;
            if (log == null || year < 1) return default;
            long end = (long)ticksAbs - ticksGame + (long)year * GenDate.TicksPerYear;
            long start = end - GenDate.TicksPerYear;
            var homeLayer = context == null ? null : Territory.LayerOf(context.home);
            (ChronicleImportance, int, int) colonyRank = default, nearbyRank = default, worldRank = default;
            ChronicleEntry colony = null, nearby = null, world = null;
            foreach (ChronicleEntry entry in log.entries)
            {
                if (entry == null || entry.ticksAbs < start || entry.ticksAbs >= end
                    || string.IsNullOrWhiteSpace(entry.text) || string.IsNullOrEmpty(entry.defName)) continue;
                var def = DefDatabase<ChronicleEventDef>.GetNamedSilentFail(entry.defName);
                if (def == null || def == LWChronicleDefOf.LW_Unknown) continue;
                var rank = (def.importance, entry.ticksAbs, entry.id);
                if (entry.involvesPlayer) Keep(ref colony, ref colonyRank);
                else if (homeLayer?.IsRootSurface == true && Territory.LayerOf(entry.tile) == homeLayer
                    && homeLayer.ApproxDistanceInTiles(context.home, entry.tile) <= context.radius) Keep(ref nearby, ref nearbyRank);
                else Keep(ref world, ref worldRank);

                void Keep(ref ChronicleEntry best, ref (ChronicleImportance, int, int) bestRank)
                {
                    if (best != null && rank.CompareTo(bestRank) <= 0) return;
                    best = entry;
                    bestRank = rank;
                }
            }
            return (year, colony, nearby, world);
        }

        internal void RefreshAnniversary(ChronicleLog log, int now, int ticksAbs, float realNow, NewsRelevance.Context context)
        {
            int year = now / GenDate.TicksPerYear;
            if (log == null || year < 1)
            {
                anniversaryLog = null;
                anniversary = default;
                return;
            }
            long landing = (long)ticksAbs - now;
            if (anniversaryLog == log && year == anniversary.year && anniversaryHome == context.home
                && anniversaryRadius == context.radius && anniversaryLanding == landing
                && (anniversaryRevision == log.Revision || realNow - anniversaryAt < RebuildSeconds)) return;
            anniversary = SelectAnniversary(log, now, ticksAbs, context);
            (anniversaryLog, anniversaryRevision, anniversaryHome, anniversaryRadius, anniversaryLanding, anniversaryAt)
                = (log, log.Revision, context.home, context.radius, landing, realNow);
        }

        private int AnniversaryRows => (anniversary.colony != null ? 1 : 0) + (anniversary.nearby != null ? 1 : 0) + (anniversary.world != null ? 1 : 0);
        private float AnniversaryHeight(float rowH) => anniversary.year == 0 ? 0f : HeaderHeight + (AnniversaryRows == 0 ? HintHeight : AnniversaryRows * rowH);

        private void DrawAnniversary(ref float y, float width, float rowH, float visibleHeight)
        {
            if (anniversary.year == 0) return;
            string title = "LW_Region_Anniversary".Translate(anniversary.year);
            var painted = Testing.UiTour.ExpectsTraceRepaint(this) ? new List<string>(4) : null;
            bool Visible(float top, float height) => top >= scroll.y && top + height <= scroll.y + visibleHeight;
            if (painted != null && Visible(y, HeaderHeight)) painted.Add(title);
            Header(ref y, width, title);
            if (AnniversaryRows == 0) Hint(ref y, width, "LW_Region_AnniversaryNone".Translate());
            int index = 0;
            DrawRow(anniversary.colony, ref y);
            DrawRow(anniversary.nearby, ref y);
            DrawRow(anniversary.world, ref y);
            if (painted != null) Testing.UiTour.TraceRepaint(this, painted);

            void DrawRow(ChronicleEntry entry, ref float top)
            {
                if (entry == null) return;
                Page_News.DrawEntry(new Rect(0f, top, width, rowH - 2f), entry, index++);
                if (painted != null && Visible(top, rowH - 2f)) painted.Add(entry.DateString + " | " + entry.text);
                top += rowH;
            }
        }
    }
}
