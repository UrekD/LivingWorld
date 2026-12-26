using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    internal enum SplitDisposition : byte { None, Homebound, Expansionist, Migrants }

    /// <summary>A breakaway keeps its founding preference even if its ruler, capital and borders change.</summary>
    internal static class SplitFactions
    {
        private static uint Mix(int id)
        {
            uint product = unchecked((uint)id * 0x9E3779B9u);
            return product ^ (product >> 16);
        }

        internal static SplitDisposition Choose(int factionId) => (SplitDisposition)(1 + Mix(factionId) % 3);

        private static readonly Color[] palette =
        {
            new Color32(0xE8, 0x66, 0x3F, 255), new Color32(0x4A, 0x9D, 0xF4, 255),
            new Color32(0x26, 0xD5, 0x44, 255), new Color32(0xEF, 0xB9, 0x3B, 255),
            new Color32(0xB6, 0x6B, 0xDF, 255), new Color32(0x68, 0xD5, 0xE1, 255)
        };
        // Only for a world whose living peoples already wear the six.
        private static readonly Color[] spares =
        {
            new Color32(0x53, 0x45, 0x99, 255), new Color32(0x83, 0x99, 0x17, 255),
            new Color32(0x8A, 0xFF, 0x73, 255), new Color32(0xBF, 0x1D, 0x89, 255),
            new Color32(0x6E, 0x26, 0xFF, 255), new Color32(0xFF, 0x73, 0xA2, 255),
            new Color32(0x5C, 0x99, 0x70, 255), new Color32(0xFF, 0xFF, 0x73, 255)
        };
        private const float ContrastSquared = 0.35f * 0.35f, CrowdedSquared = 0.2f * 0.2f;

        private static float DistanceSquared(Color a, Color b)
        {
            // Vanilla rounds the saved floats. Never score a byte-identical swatch as different.
            Color32 x = a, y = b;
            if (x.r == y.r && x.g == y.g && x.b == y.b) return 0f;
            float dr = a.r - b.r, dg = a.g - b.g, db = a.b - b.b;
            return dr * dr + dg * dg + db * db;
        }

        internal static Color ChooseColor(Faction child, Faction parent, Faction fallen = null)
        {
            float best = -1f;
            Color result = default;
            Pick(palette, child, parent, fallen, ref best, ref result);
            if (best <= CrowdedSquared) Pick(spares, child, parent, fallen, ref best, ref result);
            return result;
        }

        /// <summary>The swatch farthest from every other living people's colour, when it is farther than <paramref name="best"/>.</summary>
        private static void Pick(Color[] swatches, Faction child, Faction parent, Faction fallen, ref float best, ref Color result)
        {
            int start = (int)(Mix(child.loadID) % (uint)swatches.Length);
            for (int i = 0; i < swatches.Length; i++)
            {
                Color swatch = swatches[(start + i) % swatches.Length];
                // The palette's first three are pairwise over 0.70 apart. Two references cannot exclude all three.
                if (DistanceSquared(swatch, parent.Color) <= ContrastSquared ||
                    fallen != null && DistanceSquared(swatch, fallen.Color) <= ContrastSquared) continue;
                float nearest = float.PositiveInfinity;
                foreach (Faction other in Find.FactionManager.AllFactionsListForReading)
                {
                    if (other.defeated || other.Hidden || other.IsPlayer || other.loadID == child.loadID ||
                        other.loadID == parent.loadID || other.loadID == fallen?.loadID) continue;
                    nearest = Mathf.Min(nearest, DistanceSquared(swatch, other.Color));
                }
                if (nearest <= best) continue;
                best = nearest;
                result = swatch;
            }
        }

        private sealed class Birth
        {
            private int firstEvent = int.MaxValue, firstParent = -1, legendParent = -1, anyParent = -1;
            public int Parent => firstParent >= 0 ? firstParent : legendParent;
            public int fallen = -1;
            public bool conflicting;
            public PlanetTile chronicleTile = PlanetTile.Invalid, legendTile = PlanetTile.Invalid;
            public int eventId = int.MaxValue, legendId = int.MaxValue;

            // The earliest Chronicle is authoritative even when its tile or parent
            // is missing. Later records can contradict it but cannot supply a parent.
            public void Chronicle(ChronicleEntry entry)
            {
                if (entry.id < firstEvent)
                    (firstEvent, firstParent) = (entry.id, entry.factionB);
                else if (entry.id == firstEvent && firstParent != entry.factionB) conflicting = true;
                Observe(ref anyParent, entry.factionB);
            }

            public void Legend(LegendRecord record)
            {
                if (record.detail == "restored") Observe(ref fallen, record.factionB);
                else if (record.factionB >= 0)
                {
                    legendParent = record.factionB;
                    Observe(ref anyParent, legendParent);
                }
            }

            private void Observe(ref int seen, int id)
            {
                if (id < 0) return;
                if (seen >= 0 && seen != id) conflicting = true;
                seen = id;
            }
        }

        /// <summary>Only typed evidence of a birth can fill in missing state. Never reconsider an assigned child.</summary>
        internal static void MigrateLegacy(LivingWorldComponent comp)
        {
            if (Tuning.Inert) return;
            var births = new Dictionary<int, Birth>();
            Birth For(int id)
            {
                if (!births.TryGetValue(id, out Birth birth)) births.Add(id, birth = new Birth());
                return birth;
            }

            var surface = Find.WorldGrid?.Surface;
            if (comp.chronicle?.entries != null)
                foreach (ChronicleEntry e in comp.chronicle.entries)
                {
                    if (e == null || e.factionA < 0 || e.defName is not ("LW_Rebellion" or "LW_FactionRestored")) continue;
                    Birth birth = For(e.factionA);
                    birth.Chronicle(e);
                    if (e.id < birth.eventId && surface is { IsRootSurface: true } && Territory.LayerOf(e.tile) == surface)
                        (birth.eventId, birth.chronicleTile) = (e.id, e.tile);
                }
            foreach (LegendRecord r in comp.legends)
            {
                if (r.kind != LegendKind.Rise || r.factionA < 0 || r.detail is not ("split" or "restored")) continue;
                Birth birth = For(r.factionA);
                // A restoration legend remembers the fallen founders, never the occupier.
                birth.Legend(r);
                if (r.id < birth.legendId && surface is { IsRootSurface: true } && (uint)r.tile < (uint)surface.TilesCount)
                    (birth.legendId, birth.legendTile) = (r.id, new PlanetTile(r.tile, surface));
            }
            if (births.Count == 0) return;

            var changed = new HashSet<int>();
            foreach (FactionState fs in comp.factionStates.OrderBy(s => s.factionId))
            {
                if (fs.splitDisposition != SplitDisposition.None || !FactionState.IsSimulated(fs.faction) ||
                    !births.TryGetValue(fs.factionId, out Birth birth)) continue;
                fs.splitDisposition = Choose(fs.factionId);
                fs.splitOriginTile = birth.chronicleTile.Valid ? birth.chronicleTile : birth.legendTile;
                if (birth.conflicting || birth.Parent == fs.factionId || birth.fallen == fs.factionId || birth.Parent == birth.fallen) continue;
                Faction parent = comp.FactionById(birth.Parent);
                if (parent == null || DistanceSquared(fs.faction.Color, parent.Color) > ContrastSquared) continue;
                fs.faction.color = ChooseColor(fs.faction, parent, comp.FactionById(birth.fallen));
                changed.Add(fs.factionId);
            }
            if (changed.Count > 0)
                foreach (Settlement town in Find.WorldObjects.Settlements)
                    if (town.Faction != null && changed.Contains(town.Faction.loadID)) SettlementOps.ClearTintCaches(town);
        }
    }
}
