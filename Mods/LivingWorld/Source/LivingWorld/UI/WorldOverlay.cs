using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>How the territory tint layer looks in a mode: per source whether its land is drawn, in which colours, and
    /// what the band along a border looks like; pure presentation.</summary>
    internal interface ITerritoryPaint
    {
        /// <summary>False: the source's land is not drawn in this mode; <paramref name="group"/> decides where edge bands appear.</summary>
        bool Paint(int sourceIndex, in TerritorySource src, out int group, out Color32 fill, out Color32 edge, out float edgeWidth);

        /// <summary>The band between a tile and a neighbour of another group: by default the tile's own edge colour and width.</summary>
        Color32 EdgeBetween(int group, Color32 ownEdge, float ownWidth, int neighbourGroup, out float width);
    }

    /// <summary>The territory picture: the faction colour as a translucent fill, a stronger band along each border.</summary>
    internal sealed class BordersPaint : ITerritoryPaint
    {
        public static readonly BordersPaint Instance = new BordersPaint();

        public const float FillAlpha = 0.18f, EdgeAlpha = 0.7f, EdgeWidth = 0.2f;

        public bool Paint(int sourceIndex, in TerritorySource src, out int group, out Color32 fill, out Color32 edge, out float edgeWidth)
        {
            group = src.factionId;
            fill = Tint(src.color, 1f, FillAlpha);
            edge = Tint(src.color, 0.85f, EdgeAlpha);
            edgeWidth = EdgeWidth;
            return true;
        }

        public Color32 EdgeBetween(int group, Color32 ownEdge, float ownWidth, int neighbourGroup, out float width)
        {
            width = ownWidth;
            return ownEdge;
        }

        internal static Color32 Tint(Color c, float shade, float alpha) =>
            new Color32((byte)Mathf.RoundToInt(c.r * shade * 255f), (byte)Mathf.RoundToInt(c.g * shade * 255f), (byte)Mathf.RoundToInt(c.b * shade * 255f), (byte)Mathf.RoundToInt(alpha * 255f));
    }

    /// <summary>War fronts: the faction colours dimmed, and a red band along every border between two factions at war
    /// with each other; settlements of every faction are drawn.</summary>
    internal sealed class WarPaint : ITerritoryPaint
    {
        public static readonly WarPaint Instance = new WarPaint();

        public const float FillAtWarAlpha = 0.14f, FillAlpha = 0.05f, EdgeAlpha = 0.3f, EdgeShade = 0.85f, EdgeWidth = 0.2f, FrontWidth = 0.45f;

        /// <summary>The band along a front: a bright red, opaque, 0.45 of the way to each tile's centre.</summary>
        public static readonly Color32 FrontColour = new Color32(255, 40, 35, 255);

        public bool Paint(int sourceIndex, in TerritorySource src, out int group, out Color32 fill, out Color32 edge, out float edgeWidth)
        {
            group = src.factionId;
            fill = BordersPaint.Tint(src.color, 1f, WorldOverlay.InWar(src.factionId) ? FillAtWarAlpha : FillAlpha);
            edge = BordersPaint.Tint(src.color, EdgeShade, EdgeAlpha);
            edgeWidth = EdgeWidth;
            return true;
        }

        public Color32 EdgeBetween(int group, Color32 ownEdge, float ownWidth, int neighbourGroup, out float width) =>
            EdgeBetween(group, ownEdge, ownWidth, neighbourGroup, out width, out _);

        /// <summary>The band, and whether it is a front (the two groups are at war): what the layer counts, from the one
        /// lookup that decides the band.</summary>
        public Color32 EdgeBetween(int group, Color32 ownEdge, float ownWidth, int neighbourGroup, out float width, out bool front)
        {
            front = WorldOverlay.AtWar(group, neighbourGroup);
            if (front)
            {
                width = FrontWidth;
                return FrontColour;
            }
            width = ownWidth;
            return ownEdge;
        }
    }

    /// <summary>A heatmap: each simulated town's land in the colour of one band of a value, with hysteresis so a town
    /// at a band edge does not flicker; colonies and sites outside the simulation are not drawn.</summary>
    internal abstract class HeatPaint : ITerritoryPaint
    {
        public const float FillAlpha = 0.32f, EdgeAlpha = 0.35f, EdgeShade = 0.85f, EdgeWidth = 0.2f;
        private const float Eps = 1e-5f;

        protected readonly Dictionary<int, int> buckets;

        protected HeatPaint(Dictionary<int, int> buckets) => this.buckets = buckets;

        public abstract int BucketCount { get; }

        public abstract Color32 FillOf(int bucket);

        public abstract string NameOf(int bucket);

        /// <summary>The town's band; <paramref name="previous"/> is the band it showed before, -1 for none (a fresh start).</summary>
        protected abstract int Compute(CompSettlementLife life, int previous);

        /// <summary>The town's band for the value, from the band it had (-1: none); moves up when the value is at least
        /// the margin above an edge, down when at least the margin below one.</summary>
        internal static int Hysteresis(float value, float[] edges, int current, float margin)
        {
            int n = edges.Length, c = current;
            if (c < 0 || c > n)
            {
                c = 0;
                while (c < n && value >= edges[c]) c++;
                return c;
            }
            while (c < n && value >= edges[c] + margin - Eps) c++;
            while (c > 0 && value <= edges[c - 1] - margin + Eps) c--;
            return c;
        }

        public virtual bool Paint(int sourceIndex, in TerritorySource src, out int group, out Color32 fill, out Color32 edge, out float edgeWidth)
        {
            group = src.factionId;
            fill = edge = default;
            edgeWidth = 0f;
            if (src.player || src.obj == null) return false;
            CompSettlementLife life = src.obj.GetComponent<CompSettlementLife>();
            if (life == null || !life.Active) return false;
            int bucket = Remember(src.objectId, life);
            fill = FillOf(bucket);
            edge = BordersPaint.Tint(src.color, EdgeShade, EdgeAlpha);
            edgeWidth = EdgeWidth;
            return true;
        }

        /// <summary>A town's remembered band appeared, changed or went (a mode that counts its changes overrides this).</summary>
        protected virtual void BucketChanged()
        {
        }

        /// <summary>The town's band now, remembered with hysteresis; a negative band means the mode has nothing to show
        /// for the town, and the value is forgotten.</summary>
        protected int Remember(int objectId, CompSettlementLife life)
        {
            bool had = buckets.TryGetValue(objectId, out int previous);
            int bucket = Compute(life, had ? previous : -1);
            if (bucket < 0)
            {
                if (had)
                {
                    buckets.Remove(objectId);
                    BucketChanged();
                    WorldOverlay.NoteBucketChange();
                }
                return bucket;
            }
            if (!had || bucket != previous)
            {
                buckets[objectId] = bucket;
                BucketChanged();
                if (had) WorldOverlay.NoteBucketChange();
                else WorldOverlay.NoteBucketSeed();
            }
            return bucket;
        }

        public Color32 EdgeBetween(int group, Color32 ownEdge, float ownWidth, int neighbourGroup, out float width)
        {
            width = ownWidth;
            return ownEdge;
        }

        /// <summary>How many of the remembered towns are in each band.</summary>
        internal virtual string Histogram()
        {
            var counts = new int[BucketCount];
            foreach (int b in buckets.Values)
                if ((uint)b < (uint)counts.Length) counts[b]++;
            var sb = new StringBuilder();
            for (int i = 0; i < counts.Length; i++) sb.Append(i > 0 ? " " : "").Append(NameOf(i)).Append('=').Append(counts[i]);
            return sb.ToString();
        }
    }

    /// <summary>Prosperity in the five bands of the inspect labels (edges 0.2/0.4/0.6/0.8), and famine as a band of
    /// its own.</summary>
    internal sealed class ProsperityPaint : HeatPaint
    {
        public const int Famine = 5;

        public static readonly float[] Edges = { 0.2f, 0.4f, 0.6f, 0.8f };

        /// <summary>Destitute, poor, modest, prosperous, thriving, famine (opaque here; the fill is drawn at
        /// <see cref="HeatPaint.FillAlpha"/>).</summary>
        public static readonly Color32[] Palette =
        {
            new Color32(140, 25, 25, 255), new Color32(215, 100, 40, 255), new Color32(230, 205, 65, 255),
            new Color32(140, 205, 65, 255), new Color32(40, 180, 75, 255), new Color32(175, 70, 205, 255), // famine: violet
        };

        private static readonly string[] LabelKeys =
        {
            "LW_Prosperity_Destitute", "LW_Prosperity_Poor", "LW_Prosperity_Modest", "LW_Prosperity_Prosperous", "LW_Prosperity_Thriving", "LW_Overlay_Famine",
        };

        public static readonly ProsperityPaint Instance = new ProsperityPaint(WorldOverlay.HeatBuckets);

        internal ProsperityPaint(Dictionary<int, int> buckets) : base(buckets)
        {
        }

        public override int BucketCount => Palette.Length;

        public override Color32 FillOf(int bucket) => new Color32(Palette[bucket].r, Palette[bucket].g, Palette[bucket].b, (byte)Mathf.RoundToInt(FillAlpha * 255f));

        public override string NameOf(int bucket) => LabelKeys[bucket].Translate();

        /// <summary>The band of a town: famine when it has gone hungry, else the prosperity band (leaving famine starts afresh).</summary>
        internal static int BucketOf(float prosperity, int famineDays, int previous, float margin) =>
            famineDays > 0 ? Famine : Hysteresis(prosperity, Edges, previous == Famine ? -1 : previous, margin);

        protected override int Compute(CompSettlementLife life, int previous) =>
            BucketOf(life.prosperity, life.famineDays, previous, Tuning.T.overlayHeatHysteresis);
    }

    /// <summary>The faiths overlay (Ideology): each simulated town's land in the colour of the faith most of its people
    /// follow, with a band along the line where two faiths meet.</summary>
    internal sealed class FaithPaint : HeatPaint
    {
        public static readonly FaithPaint Instance = new FaithPaint(WorldOverlay.HeatBuckets);

        public const float FaintFillAlpha = 0.05f, FaintEdgeAlpha = 0.3f, FaithEdgeShade = 0.7f, StrongEdgeAlpha = 0.55f;
        public const int NotShown = -1, MaxLegendFaiths = 8;
        private const int FaintGroupBase = 0x40000000;

        /// <summary>How many times a shown faith has changed since the world began: the legend is made again when it moves.</summary>
        public static int Changes;

        private static readonly Dictionary<int, int> countScratch = new Dictionary<int, int>();

        internal FaithPaint(Dictionary<int, int> buckets) : base(buckets)
        {
        }

        protected override void BucketChanged() => Changes++;

        public override int BucketCount => 0;

        public override Color32 FillOf(int bucket) => FillFor(Faiths.ResolveId(bucket));

        public override string NameOf(int bucket) => Faiths.ResolveId(bucket)?.name ?? "LW_Faith_Forgotten".Translate().Resolve();

        private static Color32 FillFor(Ideo ideo) => BordersPaint.Tint(ideo?.Color ?? Color.gray, 1f, FillAlpha);

        private static Color32 EdgeFor(Ideo ideo) => BordersPaint.Tint(ideo?.Color ?? Color.gray, FaithEdgeShade, StrongEdgeAlpha);

        /// <summary>The faith the town's land shows now, as an ideo id (NotShown: none): the largest, unless the one shown
        /// before is within the margin of it.</summary>
        internal static int ChooseShown(CompSettlementLife life, int previous, float margin)
        {
            if (!Faiths.Dominant(life, out Ideo dominant, out float share)) return NotShown;
            if (previous >= 0 && previous != dominant.id)
            {
                float held = ShareOf(life, previous);
                if (held > 0f && share - held < margin) return previous;
            }
            return dominant.id;
        }

        private static float ShareOf(CompSettlementLife life, int ideoId)
        {
            for (int i = 0; i < life.faithKeys.Count && i < life.faithShares.Count; i++)
                if (Faiths.Resolve(life.faithKeys[i])?.id == ideoId) return life.faithShares[i];
            return 0f;
        }

        protected override int Compute(CompSettlementLife life, int previous) => ChooseShown(life, previous, Tuning.T.overlayFaithHysteresis);

        public override bool Paint(int sourceIndex, in TerritorySource src, out int group, out Color32 fill, out Color32 edge, out float edgeWidth)
        {
            CompSettlementLife life = !src.player && src.obj != null ? src.obj.GetComponent<CompSettlementLife>() : null;
            if (life != null && life.Active)
            {
                // No faith to show (the town lost its mix, its faiths are gone): it is forgotten and drawn faint from now on.
                int bucket = Remember(src.objectId, life);
                if (bucket != NotShown)
                {
                    Ideo ideo = Faiths.ResolveId(bucket);
                    group = bucket;
                    fill = FillFor(ideo);
                    edge = EdgeFor(ideo);
                    edgeWidth = EdgeWidth;
                    return true;
                }
            }
            // A town that stopped being simulated is drawn faint: the legend must not count it any more.
            if ((life == null || !life.Active) && buckets.Remove(src.objectId))
            {
                BucketChanged();
                WorldOverlay.NoteBucketChange();
            }
            if (src.faction == null)
            {
                group = src.factionId;
                fill = edge = default;
                edgeWidth = 0f;
                return false;
            }
            group = FaintGroupBase + src.factionId;
            fill = BordersPaint.Tint(src.color, 1f, FaintFillAlpha);
            edge = BordersPaint.Tint(src.color, 0.85f, FaintEdgeAlpha);
            edgeWidth = EdgeWidth;
            return true;
        }

        /// <summary>The faiths shown, most towns first, at most <paramref name="max"/>, with their town counts.</summary>
        internal void Top(int max, List<KeyValuePair<int, int>> into)
        {
            into.Clear();
            countScratch.Clear();
            foreach (int id in buckets.Values) countScratch[id] = countScratch.TryGetValue(id, out int n) ? n + 1 : 1;
            foreach (KeyValuePair<int, int> kv in countScratch) into.Add(kv);
            into.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : a.Key.CompareTo(b.Key));
            if (into.Count > max) into.RemoveRange(max, into.Count - max);
        }

        internal override string Histogram()
        {
            var top = new List<KeyValuePair<int, int>>();
            Top(MaxLegendFaiths, top);
            var sb = new StringBuilder();
            foreach (KeyValuePair<int, int> kv in top) sb.Append(sb.Length > 0 ? " " : "").Append(NameOf(kv.Key)).Append('=').Append(kv.Value);
            return sb.ToString();
        }
    }

    /// <summary>The price factor of one good (or, for any good, the consumption-weighted mean over the goods the town
    /// consumes) from surplus blue to desperate red.</summary>
    internal sealed class ShortagePaint : HeatPaint
    {
        public const int Balanced = 2;

        /// <summary>Surplus to 0.7, plenty to 0.9, balanced below 1.15, short below 1.5, scarce below 2.0, desperate from there.</summary>
        public static readonly float[] Edges = { System.MathF.BitIncrement(0.7f), System.MathF.BitIncrement(0.9f), 1.15f, 1.5f, 2.0f };

        /// <summary>Surplus, plenty, balanced (faint), short, scarce, desperate.</summary>
        public static readonly Color32[] Palette =
        {
            new Color32(50, 115, 230, 255), new Color32(115, 180, 240, 255), new Color32(150, 150, 150, 255),
            new Color32(240, 150, 50, 255), new Color32(230, 65, 40, 255), new Color32(140, 15, 25, 255),
        };

        private const float BalancedAlpha = 0.10f;

        private static readonly string[] LabelKeys =
        {
            "LW_Overlay_Surplus", "LW_Overlay_Plenty", "LW_Overlay_Balanced", "LW_Overlay_Short", "LW_Overlay_Scarce", "LW_Overlay_Desperate",
        };

        private static ShortagePaint cached;

        /// <summary>The good, null for any.</summary>
        public readonly CommodityDef commodity;

        internal ShortagePaint(Dictionary<int, int> buckets, CommodityDef commodity) : base(buckets) => this.commodity = commodity;

        /// <summary>The shared paint for a good (null: any), made again when the good changes.</summary>
        public static ShortagePaint For(CommodityDef commodity)
        {
            if (cached == null || cached.commodity != commodity) cached = new ShortagePaint(WorldOverlay.HeatBuckets, commodity);
            return cached;
        }

        public override int BucketCount => Palette.Length;

        public override Color32 FillOf(int bucket) =>
            new Color32(Palette[bucket].r, Palette[bucket].g, Palette[bucket].b, (byte)Mathf.RoundToInt((bucket == Balanced ? BalancedAlpha : FillAlpha) * 255f));

        public override string NameOf(int bucket) => LabelKeys[bucket].Translate();

        /// <summary>The first band the mode can show: any good never shows the blue ones (a town short of nothing is
        /// balanced).</summary>
        internal static int FirstBucket(bool any) => any ? Balanced : 0;

        /// <summary>The price factor of the good for the town; for any good the mean of the price factors of the goods it
        /// consumes, weighted by their share of the town's consumption.</summary>
        internal static float ValueOf(CompSettlementLife life, CommodityDef commodity)
        {
            if (commodity != null) return life.PriceFactor(commodity);
            float total = 0f, weighted = 0f;
            foreach (CommodityDef c in Commodities.All)
            {
                float consumption = life.DailyConsumption(c);
                if (consumption <= 0f) continue;
                total += consumption;
                weighted += consumption * life.PriceFactor(c);
            }
            return total > 0f ? Mathf.Max(1f, weighted / total) : 1f;
        }

        internal static int BucketOf(float priceFactor, int previous, float margin) => Hysteresis(priceFactor, Edges, previous, margin);

        protected override int Compute(CompSettlementLife life, int previous) =>
            Mathf.Max(FirstBucket(commodity == null), BucketOf(ValueOf(life, commodity), previous, Tuning.T.overlayPriceHysteresis));
    }

    /// <summary>The world map overlay's state: which mode is showing, what each mode needs, and how a change reaches
    /// the two draw layers; main thread only.</summary>
    public static class WorldOverlay
    {
        // In the order of the menu: the modes every game has, and those with the faiths mode (Ideology: see Dlc.Faiths).
        private static readonly WorldOverlayMode[] baseModes = { WorldOverlayMode.Off, WorldOverlayMode.Borders, WorldOverlayMode.WarFronts, WorldOverlayMode.Trade, WorldOverlayMode.Prosperity, WorldOverlayMode.Shortage, WorldOverlayMode.Movement };
        private static readonly WorldOverlayMode[] modesWithFaiths = { WorldOverlayMode.Off, WorldOverlayMode.Borders, WorldOverlayMode.WarFronts, WorldOverlayMode.Trade, WorldOverlayMode.Prosperity, WorldOverlayMode.Shortage, WorldOverlayMode.Faiths, WorldOverlayMode.Movement };

        /// <summary>How many draw layers the last mode change or invalidation marked.</summary>
        internal static int LayerCalls;

        /// <summary>The band each town's land showed last in the heat modes, kept for hysteresis; not saved.</summary>
        internal static readonly Dictionary<int, int> HeatBuckets = new Dictionary<int, int>();

        // The same for the prosperity bands while another mode is showing: autotests watch towns change band in a day.
        private static readonly Dictionary<int, int> shadowBuckets = new Dictionary<int, int>();
        private static ProsperityPaint shadowPaint;

        /// <summary>The last counting pass: towns that changed band, towns looked at, seeded towns, and regions
        /// marked for redrawing; the cost of the daily notification (metrics).</summary>
        internal static int LastBucketChanges, LastBucketSources, LastBucketSeeded, LastRegionsMarked, LastRegionCount;
        internal static bool LastRegionsFull;
        internal static double LastNotifyMs;
        private static int bucketChanges, bucketSeeded;

        // The fronts: the factions' pairs at war, and the factions in any of them. Worked out at the end of each
        // simulated day and when a war begins or ends; two sets are swapped so a day's check allocates nothing.
        private static HashSet<long> warPairs = new HashSet<long>(), nextPairs = new HashSet<long>();
        private static HashSet<int> warFactions = new HashSet<int>(), nextFactions = new HashSet<int>();
        private static readonly HashSet<long> forcedPairs = new HashSet<long>();
        private static bool warSetValid;

        /// <summary>How many times the war picture has changed since the world began (tests).</summary>
        internal static int LastWarSetChanges;

        private static readonly Dictionary<(WorldOverlayMode, CommodityDef), string> labels = new Dictionary<(WorldOverlayMode, CommodityDef), string>();
        private static readonly Dictionary<(WorldOverlayMode, CommodityDef), string> tooltips = new Dictionary<(WorldOverlayMode, CommodityDef), string>();
        private static LoadedLanguage labelLanguage;

        /// <summary>The mode in effect: the player's, Off on a save prepared for removing the mod.</summary>
        public static WorldOverlayMode Mode => LivingWorldMod.Settings.overlayMode;

        /// <summary>The commodity the shortage overlay shows, null for any (an unknown defName counts as any).</summary>
        public static CommodityDef ShortageCommodity
        {
            get
            {
                string name = LivingWorldMod.Settings.overlayCommodity;
                return name.NullOrEmpty() ? null : DefDatabase<CommodityDef>.GetNamedSilentFail(name);
            }
        }

        /// <summary>The modes this game can draw: the faiths mode only while the faiths part is on (Ideology, not classic mode).</summary>
        public static IReadOnlyList<WorldOverlayMode> ImplementedModes => Modes;

        private static WorldOverlayMode[] Modes => Dlc.Faiths ? modesWithFaiths : baseModes;

        /// <summary>More than Off and Borders can be chosen: the button opens a menu instead of switching.</summary>
        public static bool UsesMenu => Modes.Length > 2;

        internal static bool IsImplemented(WorldOverlayMode mode) => System.Array.IndexOf(Modes, mode) >= 0;

        /// <summary>A stored mode as this game shows it: one it cannot draw is off, and stays stored for the game that can.</summary>
        internal static WorldOverlayMode AsShown(WorldOverlayMode mode) => IsImplemented(mode) ? mode : WorldOverlayMode.Off;

        /// <summary>How many pairs of factions are at war now (real wars; autotests may add pairs).</summary>
        internal static int WarCount
        {
            get
            {
                EnsureWarSet();
                return warPairs.Count;
            }
        }

        /// <summary>The two factions (by load id) are at war: an active <see cref="War"/> between them; a pirate's
        /// standing hostility is not.</summary>
        internal static bool AtWar(int factionA, int factionB)
        {
            if (factionA == factionB) return false;
            EnsureWarSet();
            return warPairs.Contains(Diplomacy.Key(factionA, factionB));
        }

        /// <summary>The faction is a side in some war now.</summary>
        internal static bool InWar(int factionId)
        {
            EnsureWarSet();
            return warFactions.Contains(factionId);
        }

        /// <summary>Autotests: counts the pair as at war (or not) without touching diplomacy, and redraws the tint layer
        /// when the war picture is the mode showing.</summary>
        internal static void ForceWarPairForTest(int a, int b, bool on)
        {
            long key = Diplomacy.Key(a, b);
            if (on ? !forcedPairs.Add(key) : !forcedPairs.Remove(key)) return;
            if (RefreshWarSet(LivingWorldComponent.Instance) && Mode == WorldOverlayMode.WarFronts) TouchTint();
        }

        private static void EnsureWarSet()
        {
            if (!warSetValid) RefreshWarSet(LivingWorldComponent.Instance);
        }

        /// <summary>Works out the war pairs from the wars; true when they differ from the last time.</summary>
        private static bool RefreshWarSet(LivingWorldComponent comp)
        {
            nextPairs.Clear();
            nextFactions.Clear();
            if (comp != null)
                foreach (War w in comp.wars)
                {
                    if (!w.Active) continue;
                    nextPairs.Add(Diplomacy.Key(w.factionA, w.factionB));
                    nextFactions.Add(w.factionA);
                    nextFactions.Add(w.factionB);
                }
            foreach (long key in forcedPairs)
            {
                nextPairs.Add(key);
                nextFactions.Add((int)(key >> 32));
                nextFactions.Add((int)(uint)key);
            }
            bool changed = !warSetValid || !nextPairs.SetEquals(warPairs);
            (warPairs, nextPairs) = (nextPairs, warPairs);
            (warFactions, nextFactions) = (nextFactions, warFactions);
            warSetValid = comp != null && Scribe.mode == LoadSaveMode.Inactive; // not while a save is being read
            if (changed) LastWarSetChanges++;
            return changed;
        }

        private static bool IsHeat(WorldOverlayMode m) => m == WorldOverlayMode.Prosperity || m == WorldOverlayMode.Shortage || m == WorldOverlayMode.Faiths;

        /// <summary>The territory tint layer draws in the current mode (the layer also needs a territory snapshot).</summary>
        public static bool TintMode
        {
            get
            {
                WorldOverlayMode m = Mode;
                if (!IsImplemented(m)) return false;
                return m == WorldOverlayMode.Borders || m == WorldOverlayMode.WarFronts || (IsHeat(m) && Blocker(m) == OverlayBlock.None);
            }
        }

        /// <summary>The marks layer (markers, ribbons, lines) draws in the current mode.</summary>
        public static bool MarksMode
        {
            get
            {
                WorldOverlayMode m = Mode;
                return IsImplemented(m) && (m == WorldOverlayMode.WarFronts || m == WorldOverlayMode.Trade) && Blocker(m) == OverlayBlock.None;
            }
        }

        internal static bool MovementMode => Mode == WorldOverlayMode.Movement && Blocker(Mode) == OverlayBlock.None;

        /// <summary>A heatmap is showing: the tint layer draws a value of each town.</summary>
        internal static bool HeatMode => IsHeat(Mode) && TintMode;

        /// <summary>The button is shown in a running game: the component exists and a mode other than Off can draw.</summary>
        public static bool ButtonVisible
        {
            get
            {
                if (LivingWorldComponent.Instance == null) return false;
                foreach (WorldOverlayMode m in ImplementedModes)
                    if (m != WorldOverlayMode.Off && Blocker(m) == OverlayBlock.None) return true;
                return false;
            }
        }

        private static void CheckLanguage()
        {
            if (ReferenceEquals(labelLanguage, LanguageDatabase.activeLanguage)) return;
            labels.Clear();
            tooltips.Clear();
            labelLanguage = LanguageDatabase.activeLanguage;
        }

        /// <summary>The mode's name ("shortage of food"); a mode this build cannot draw reads as off, and the result is
        /// cached because the legend and the button ask on every OnGUI event.</summary>
        public static string ModeLabel(WorldOverlayMode mode, CommodityDef commodity = null)
        {
            if (!IsImplemented(mode)) mode = WorldOverlayMode.Off;
            if (mode != WorldOverlayMode.Shortage) commodity = null;
            CheckLanguage();
            if (labels.TryGetValue((mode, commodity), out string label)) return label;
            label = commodity != null ? "LW_Overlay_Mode_ShortageOf".Translate(commodity.label).Resolve() : ("LW_Overlay_Mode_" + mode).Translate().Resolve();
            labels[(mode, commodity)] = label;
            return label;
        }

        /// <summary>The button's tooltip, cached like <see cref="ModeLabel"/>.</summary>
        public static string ModeTooltip(WorldOverlayMode mode, CommodityDef commodity = null)
        {
            if (!IsImplemented(mode)) mode = WorldOverlayMode.Off;
            if (mode != WorldOverlayMode.Shortage) commodity = null;
            string label = ModeLabel(mode, commodity); // also checks the language
            if (tooltips.TryGetValue((mode, commodity), out string tip)) return tip;
            tip = "LW_Overlay_Toggle".Translate(label).Resolve();
            if (mode == WorldOverlayMode.Shortage && commodity == null) tip += "\n\n" + "LW_Overlay_Mode_ShortageAnyTip".Translate().Resolve();
            tooltips[(mode, commodity)] = tip;
            return tip;
        }

        /// <summary>What stands in the way of a mode, without a string (the legend asks on every OnGUI event).</summary>
        internal static OverlayBlock Blocker(WorldOverlayMode mode)
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            if (!ReferenceEquals(s, LivingWorldMod.Stored)) return OverlayBlock.Prepared; // the shared all-off set: every mode is unusable
            if (mode == WorldOverlayMode.Movement && LivingWorldMod.PreparingForRemoval) return OverlayBlock.Prepared;
            switch (mode)
            {
                case WorldOverlayMode.Borders:
                    return s.borders ? OverlayBlock.None : OverlayBlock.NeedsTerritory;
                case WorldOverlayMode.Trade:
                    return s.simulateEconomy ? OverlayBlock.None : OverlayBlock.NeedsEconomy;
                case WorldOverlayMode.Prosperity:
                case WorldOverlayMode.Shortage:
                case WorldOverlayMode.Faiths:
                    if (!s.borders) return OverlayBlock.NeedsTerritory;
                    return s.simulateEconomy ? OverlayBlock.None : OverlayBlock.NeedsEconomy;
                default:
                    return OverlayBlock.None;
            }
        }

        /// <summary>Null when the mode can draw, else the reason (shown on a disabled menu entry).</summary>
        public static string CannotUse(WorldOverlayMode mode)
        {
            switch (Blocker(mode))
            {
                case OverlayBlock.Prepared: return "LW_Overlay_Prepared".Translate();
                case OverlayBlock.NeedsTerritory: return "LW_Overlay_NeedsTerritory".Translate();
                case OverlayBlock.NeedsEconomy: return "LW_Overlay_NeedsEconomy".Translate();
                default: return null;
            }
        }

        /// <summary>The paint for the tint layer in the current mode (the borders picture where a heatmap cannot draw).</summary>
        internal static ITerritoryPaint Paint
        {
            get
            {
                WorldOverlayMode m = Mode;
                if (m == WorldOverlayMode.WarFronts && TintMode) return WarPaint.Instance;
                if (m == WorldOverlayMode.Prosperity && TintMode) return ProsperityPaint.Instance;
                if (m == WorldOverlayMode.Shortage && TintMode) return ShortagePaint.For(ShortageCommodity);
                if (m == WorldOverlayMode.Faiths && TintMode) return FaithPaint.Instance;
                return BordersPaint.Instance;
            }
        }

        /// <summary>Chooses the mode (button, settings window, tour): writes the player's settings, and redraws if the game is
        /// running; safe at the main menu, where only the settings change.</summary>
        public static void SetMode(WorldOverlayMode mode, CommodityDef commodity = null)
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            if (stored == null) return;
            ApplyMode(stored, mode, commodity, Current.ProgramState == ProgramState.Playing);
            LoadedModManager.GetMod<LivingWorldMod>().WriteSettings();
        }

        /// <summary>The part of <see cref="SetMode"/> that tests can run on a scratch settings object: layers are only touched
        /// while playing, and the shortage good is set with the shortage mode only.</summary>
        internal static void ApplyMode(LivingWorldSettings s, WorldOverlayMode mode, CommodityDef commodity, bool playing)
        {
            if (playing && s.overlayMode != mode && (s.overlayMode == WorldOverlayMode.Movement || mode == WorldOverlayMode.Movement))
                WorldDrawLayer_LWMovement.ForCurrentWorld()?.ResetMovement();
            s.overlayMode = mode;
            if (mode == WorldOverlayMode.Shortage) s.overlayCommodity = commodity?.defName ?? "";
            HeatBuckets.Clear();
            if (playing) TouchLayers();
        }

        /// <summary>The war pairs are worked out again when next asked (the world has just been loaded, and what the
        /// load worked out is not to be trusted).</summary>
        internal static void ForgetWarSet() => warSetValid = false;

        /// <summary>Everything is drawn afresh when next visible (a new picture of the whole world).</summary>
        public static void InvalidateAll()
        {
            HeatBuckets.Clear();
            warSetValid = false;
            TouchLayers();
        }

        /// <summary>The end of each simulated day, after the sim: the war pairs are worked out again, and in a heatmap each
        /// town's band is worked out again, the tint layer told about visible changes.</summary>
        public static void Notify_DayDone(LivingWorldComponent comp)
        {
            LastBucketChanges = LastBucketSources = LastBucketSeeded = 0;
            LastRegionsMarked = -1;
            LastRegionCount = 0;
            LastRegionsFull = false;
            LastNotifyMs = 0d;
            var sw = Stopwatch.StartNew();
            if (RefreshWarSet(comp) && Mode == WorldOverlayMode.WarFronts) TouchTint();
            NotifyHeat();
            NotifyMarks(comp);
            LastNotifyMs = sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>A war began or ended: the fronts follow at once, as an envoy may bring peace at any hour.</summary>
        internal static void Notify_WarsChanged()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!RefreshWarSet(comp)) return;
            if (Mode == WorldOverlayMode.WarFronts) TouchTint();
            NotifyMarks(comp);
        }

        private static void NotifyHeat()
        {
            TerritorySnapshot snap = Territory.Current;
            if (snap == null) return;
            bool heat = HeatMode;
            if (!heat && !Testing.AutoTest.Active) return;
            CountPass(snap, heat);
            Dictionary<int, int> table = heat ? HeatBuckets : shadowBuckets;
            Prune(table, snap);
            if (heat && Find.World?.grid?.Surface?.GetLayer<WorldDrawLayer_LWBorders>() is WorldDrawLayer_LWBorders tint)
            {
                if ((bucketChanges > 0 || bucketSeeded > 0) && tint.Notify_Published(snap)) tint.SetDirty();
                LastRegionsMarked = tint.DirtyRegions;
                LastRegionCount = tint.RegionCount;
                LastRegionsFull = tint.NeedsFull;
            }
        }

        private static void NotifyMarks(LivingWorldComponent comp)
        {
            if (!MarksMode) return;
            if (Find.World?.grid?.Surface?.GetLayer<WorldDrawLayer_LWOverlayMarks>() is WorldDrawLayer_LWOverlayMarks marks && marks.ContentChanged(comp)) marks.SetDirty();
        }

        /// <summary>One paint pass over the sources of the picture, counting the towns that changed band, the ones that
        /// got a band for the first time and those drawn.</summary>
        private static void CountPass(TerritorySnapshot snap, bool heat)
        {
            ITerritoryPaint paint = heat ? Paint : (shadowPaint ??= new ProsperityPaint(shadowBuckets));
            bucketChanges = bucketSeeded = 0;
            int drawn = 0;
            TerritorySource[] sources = snap.sources;
            for (int i = 0; i < sources.Length; i++)
                if (sources[i].faction != null && paint.Paint(i, in sources[i], out _, out _, out _, out _)) drawn++;
            LastBucketChanges = bucketChanges;
            LastBucketSeeded = bucketSeeded;
            LastBucketSources = drawn;
        }

        /// <summary>Autotests: gives the prosperity bands that are watched while another mode shows a first value, so the
        /// first day is a real sample; counts nothing.</summary>
        internal static void SeedShadow()
        {
            if (!Testing.AutoTest.Active) return;
            TerritorySnapshot snap = Territory.Current;
            if (snap == null || HeatMode) return;
            CountPass(snap, heat: false);
            LastBucketChanges = LastBucketSources = LastBucketSeeded = 0;
            LastRegionsMarked = -1;
        }

        /// <summary>Forgets the towns that have stopped holding land (razed, gone).</summary>
        private static void Prune(Dictionary<int, int> table, TerritorySnapshot snap)
        {
            var gone = new List<int>();
            foreach (int id in table.Keys)
                if (!snap.indexByObject.ContainsKey(id)) gone.Add(id);
            foreach (int id in gone) table.Remove(id);
            if (gone.Count > 0) FaithPaint.Changes++; // the faiths legend counts towns and is rebuilt only when this moves
        }

        /// <summary>A town changed band (called by a heat paint when it had one before).</summary>
        internal static void NoteBucketChange() => bucketChanges++;

        /// <summary>A town got its first band (called by a heat paint when it had none): a seed, not a change.</summary>
        internal static void NoteBucketSeed() => bucketSeeded++;

        /// <summary>For the tour and the log: how many towns are in each band of the heatmap showing, null when none is.</summary>
        internal static string HeatSummary() => HeatMode ? ((HeatPaint)Paint).Histogram() : null;

        /// <summary>A new world: nothing from the previous one may leak through statics.</summary>
        public static void Reset()
        {
            LayerCalls = 0;
            HeatBuckets.Clear();
            shadowBuckets.Clear();
            warPairs.Clear();
            warFactions.Clear();
            forcedPairs.Clear();
            warSetValid = false;
            LastWarSetChanges = 0;
            LastBucketChanges = LastBucketSources = LastBucketSeeded = 0;
            LastRegionsMarked = -1;
            LastRegionCount = 0;
            LastRegionsFull = false;
            LastNotifyMs = 0d;
            bucketChanges = bucketSeeded = 0;
            FaithPaint.Changes = 0;
            OverlayLegend.Forget();
        }

        /// <summary>One line of a menu: its text, what it does (null: disabled), whether it is current, its glyph, and the
        /// reason a disabled row shows on hover.</summary>
        internal readonly struct MenuEntry
        {
            public readonly string label;
            public readonly System.Action action;
            public readonly bool ticked;
            public readonly Texture2D icon;
            public readonly string tooltip;

            public MenuEntry(string label, System.Action action, bool ticked, Texture2D icon = null, string tooltip = null)
            {
                this.label = label;
                this.action = action;
                this.ticked = ticked;
                this.icon = icon;
                this.tooltip = tooltip;
            }

            public bool Disabled => action == null;
        }

        /// <summary>The menu the settings window's overlay row opens: every implemented mode, the current one ticked, ones
        /// that cannot draw disabled with their reason.</summary>
        internal static List<MenuEntry> MenuEntries()
        {
            var list = new List<MenuEntry>();
            LivingWorldSettings stored = LivingWorldMod.Stored;
            WorldOverlayMode current = AsShown(stored?.overlayMode ?? WorldOverlayMode.Off);
            foreach (WorldOverlayMode mode in ImplementedModes)
            {
                WorldOverlayMode m = mode;
                string label = m == WorldOverlayMode.Shortage ? "LW_Overlay_Menu_Shortage".Translate().Resolve() : ModeLabel(m).CapitalizeFirst();
                bool ticked = m == current;
                Texture2D glyph = MenuGlyph(m);
                if (CannotUse(m) is string why) list.Add(new MenuEntry(label, null, ticked, glyph, why));
                else if (m == WorldOverlayMode.Shortage) list.Add(new MenuEntry(label, () => Find.WindowStack.Add(new FloatMenu(ShortageMenuOptions())), ticked, glyph));
                else list.Add(new MenuEntry(label, () => { if (LivingWorldMod.Stored?.overlayMode != m) SetMode(m); }, ticked, glyph));
            }
            return list;
        }

        /// <summary>The leading glyph of a first-level row; the borders row reuses the installed art, and modes without a
        /// candidate get null.</summary>
        private static Texture2D MenuGlyph(WorldOverlayMode mode) => mode switch
        {
            WorldOverlayMode.Off => LWIcons.Off,
            WorldOverlayMode.Borders => LWIcons.Borders,
            WorldOverlayMode.WarFronts => LWIcons.WarFronts,
            WorldOverlayMode.Trade => LWIcons.TradeRoutes,
            WorldOverlayMode.Prosperity => LWIcons.Prosperity,
            WorldOverlayMode.Shortage => LWIcons.Shortage,
            WorldOverlayMode.Faiths => LWIcons.Faiths,
            WorldOverlayMode.Movement => LWIcons.Movement,
            _ => null,
        };

        /// <summary>The glyph a mode shows on the world-view button and the menu row, falling back to the borders art for a
        /// mode this build has no glyph of its own.</summary>
        internal static Texture2D GlyphFor(WorldOverlayMode mode) => MenuGlyph(mode) ?? LWIcons.Borders;

        /// <summary>The second menu: any good, then one entry per commodity.</summary>
        internal static List<MenuEntry> ShortageMenuEntries()
        {
            var list = new List<MenuEntry>();
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool inShortage = stored != null && stored.overlayMode == WorldOverlayMode.Shortage;
            CommodityDef now = inShortage ? ShortageCommodity : null;
            list.Add(new MenuEntry("LW_Overlay_AnyGood".Translate(), () => ChooseShortage(null), inShortage && now == null));
            foreach (CommodityDef c in Commodities.All)
            {
                CommodityDef good = c;
                list.Add(new MenuEntry(good.LabelCap, () => ChooseShortage(good), inShortage && now == good));
            }
            return list;
        }

        /// <summary>The second menu Map detail opens: the three detail choices in their append-only order, the current one
        /// ticked, then the reset.</summary>
        internal static List<MenuEntry> MapDetailMenuEntries()
        {
            var list = new List<MenuEntry>();
            LivingWorldSettings stored = LivingWorldMod.Stored;
            MapDetailLevel current = stored?.mapDetail ?? MapDetailLevel.Current;
            foreach (MapDetailLevel level in (MapDetailLevel[])System.Enum.GetValues(typeof(MapDetailLevel)))
            {
                MapDetailLevel choice = level;
                list.Add(new MenuEntry(("LW_MapDetail_" + choice).Translate().Resolve().CapitalizeFirst(), () => ChooseMapDetail(choice), current == choice));
            }
            System.Action reset = current == MapDetailLevel.Current ? null : ResetMapDetail;
            list.Add(new MenuEntry("LW_Settings_MapDetailReset".Translate().Resolve(), reset, false));
            return list;
        }

        internal static List<FloatMenuOption> MenuOptions() => ToOptions(MenuEntries());

        internal static List<FloatMenuOption> ShortageMenuOptions() => ToOptions(ShortageMenuEntries());

        internal static List<FloatMenuOption> MapDetailMenuOptions() => ToOptions(MapDetailMenuEntries());

        /// <summary>The world view's button menu: the mode menu plus the Map detail entry, which opens the choices and the
        /// reset.</summary>
        internal static List<FloatMenuOption> WorldMapMenuOptions()
        {
            var options = MenuOptions();
            options.Add(new FloatMenuOption("LW_Overlay_Menu_MapDetail".Translate().Resolve(),
                () => Find.WindowStack.Add(new FloatMenu(MapDetailMenuOptions()))));
            return options;
        }

        private static void ChooseShortage(CommodityDef good)
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            if (stored != null && stored.overlayMode == WorldOverlayMode.Shortage && ShortageCommodity == good) return;
            SetMode(WorldOverlayMode.Shortage, good);
        }

        /// <summary>The world-map counterpart of the settings row's map detail control: the same stored field, saved at
        /// once; display only, read through the movement layer's gate.</summary>
        private static void ChooseMapDetail(MapDetailLevel level)
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            if (stored == null || stored.mapDetail == level) return;
            stored.mapDetail = level;
            LoadedModManager.GetMod<LivingWorldMod>().WriteSettings();
        }

        private static void ResetMapDetail()
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            if (stored == null || stored.mapDetail == MapDetailLevel.Current) return;
            stored.ResetMapDetail();
            LoadedModManager.GetMod<LivingWorldMod>().WriteSettings();
        }

        /// <summary>The entries as menu options, the current one with a drawn check mark, greyed when the entry cannot be used.</summary>
        private static List<FloatMenuOption> ToOptions(List<MenuEntry> entries)
        {
            var list = new List<FloatMenuOption>(entries.Count);
            foreach (MenuEntry e in entries)
            {
                FloatMenuOption option;
                if (!e.ticked)
                {
                    option = new FloatMenuOption(e.label, e.action, e.icon, Color.white);
                }
                else
                {
                    bool disabled = e.Disabled;
                    option = new FloatMenuOption(e.label, e.action, e.icon, Color.white, MenuOptionPriority.Default, null, null, 24f, rect =>
                    {
                        Widgets.CheckboxDraw(rect.x, rect.y + (rect.height - 24f) / 2f, true, disabled);
                        return false;
                    }, null, true, 0, HorizontalJustification.Left, true);
                }
                if (e.tooltip != null) option.tooltip = new TipSignal(e.tooltip);
                list.Add(option);
            }
            return list;
        }

        /// <summary>The tint layer is redrawn in full when next visible (null-safe: no world, no layer).</summary>
        private static void TouchTint()
        {
            WorldDrawLayer_LWBorders tint = Find.World?.grid?.Surface?.GetLayer<WorldDrawLayer_LWBorders>();
            if (tint == null) return;
            tint.Invalidate();
            LayerCalls++;
        }

        private static void TouchLayers()
        {
            PlanetLayer surface = Find.World?.grid?.Surface;
            if (surface == null) return;
            WorldDrawLayer_LWBorders tint = surface.GetLayer<WorldDrawLayer_LWBorders>();
            if (tint != null)
            {
                tint.Invalidate();
                LayerCalls++;
            }
            WorldDrawLayer_LWOverlayMarks marks = surface.GetLayer<WorldDrawLayer_LWOverlayMarks>();
            if (marks != null)
            {
                marks.SetDirty();
                LayerCalls++;
            }
        }
    }

    /// <summary>Why a mode cannot draw (the reason's text is made only when someone shows it).</summary>
    internal enum OverlayBlock : byte { None, Prepared, NeedsTerritory, NeedsEconomy }
}
