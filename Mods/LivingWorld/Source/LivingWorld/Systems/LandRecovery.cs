using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The land recovers from pollution (Biotech; specs/waste.md part A). Each day one fifteenth of the surface tiles, as one block of
    /// tile ids, loses a fixed share of what lies above a floor; the share comes from the tile's own rain and warmth. Nothing is saved: the
    /// pollution is the game's own data, and the date picks the block. No random numbers. The map is told only when a tile's level changes.</summary>
    internal static class LandRecovery
    {
        /// <summary>The tiles are stepped in this many blocks, one a day; each step gives a tile a quarter of a year's recovery.</summary>
        internal const int Blocks = 15;
        internal const float YearsPerStep = 0.25f;
        /// <summary>Nothing is taken below the floor. Land meant to be dirty has the higher one, or its biome's own offset where that is more.</summary>
        internal const float Floor = 0.10f, DirtyFloor = 0.20f;
        /// <summary>Half-life in years = Base / (rain × warmth), between the two bounds.</summary>
        internal const float BaseHalfLife = 4f, MinHalfLife = 2f, MaxHalfLife = 16f;

        /// <summary>The Steam id of World Pollution Decay, which recovers the land itself: with it active this steps back wholly.</summary>
        internal const string OtherModFileId = "3750520702";
        private const string OtherModName = "World Pollution Decay";
        /// <summary>Test stand-in for that mod: the name the row shows, or null.</summary>
        internal static string TestOtherMod;

        /// <summary>How often the map was told of a level change (tests).</summary>
        internal static int Redraws;

        private static string otherMod;
        private static bool otherModLooked;
        private static readonly HashSet<int> spared = new HashSet<int>();
        private static readonly List<PlanetTile> neighbours = new List<PlanetTile>();

        /// <summary>The name of the active mod that recovers the land itself, or null. Its package id was never read: it is known by its
        /// Steam id (the folder of a Workshop mod), its name or a package id that carries its name.</summary>
        internal static string OtherMod
        {
            get
            {
                if (TestOtherMod != null) return TestOtherMod;
                if (otherModLooked) return otherMod;
                otherModLooked = true;
                foreach (ModMetaData m in ModsConfig.ActiveModsInLoadOrder)
                {
                    if (m == null) continue;
                    bool match = m.Name == OtherModName || m.FolderName == OtherModFileId
                        || (m.PackageId?.ToLowerInvariant().Replace(" ", "").Contains("worldpollutiondecay") ?? false);
                    if (match) return otherMod = m.Name;
                }
                return null;
            }
        }

        /// <summary>Biotech, the setting, and no other mod doing it.</summary>
        internal static bool On => ModsConfig.BiotechActive && LivingWorldMod.Settings.landRecovers && OtherMod == null;

        /// <summary>Rain: 0.4 at 0 mm, 1 at 1,000 mm, 1.6 from 2,000 mm.</summary>
        internal static float RainFactor(float rainfall) =>
            rainfall <= 1000f ? Mathf.Lerp(0.4f, 1f, Mathf.Clamp01(rainfall / 1000f)) : Mathf.Lerp(1f, 1.6f, Mathf.Clamp01((rainfall - 1000f) / 1000f));

        /// <summary>Warmth: 0.25 at -15 °C, 0.6 at 0, 1 at 15, 1.25 from 25.</summary>
        internal static float WarmthFactor(float temperature)
        {
            if (temperature <= 0f) return Mathf.Lerp(0.25f, 0.6f, Mathf.Clamp01((temperature + 15f) / 15f));
            if (temperature <= 15f) return Mathf.Lerp(0.6f, 1f, temperature / 15f);
            return Mathf.Lerp(1f, 1.25f, Mathf.Clamp01((temperature - 15f) / 10f));
        }

        internal static float HalfLifeYears(float rainfall, float temperature) =>
            Mathf.Clamp(BaseHalfLife / (RainFactor(rainfall) * WarmthFactor(temperature)), MinHalfLife, MaxHalfLife);

        /// <summary>Meant to be dirty: a biome with a pollution offset of its own (the Scarlands), and a tile with the game's increased pollution
        /// (a toxic lake, an ancient tox vent, now and then another landmark).</summary>
        internal static float FloorOf(Tile tile)
        {
            float offset = tile.PrimaryBiome?.pollutionOffset ?? 0f;
            return offset > 0f || IncreasedPollution(tile) ? Mathf.Max(DirtyFloor, offset) : Floor;
        }

        private static bool IncreasedPollution(Tile tile)
        {
            List<TileMutatorDef> mutators = tile.mutatorsNullable;
            if (mutators == null) return false;
            for (int i = 0; i < mutators.Count; i++)
                if (mutators[i]?.Worker is TileMutatorWorker_IncreasedPollution) return true;
            return false;
        }

        /// <summary>The value after so many years of recovery; nothing at or below the floor moves.</summary>
        internal static float After(float pollution, float floor, float halfLife, float years) =>
            pollution <= floor ? pollution : floor + (pollution - floor) * Mathf.Pow(0.5f, years / halfLife);

        /// <summary>The ids of the block of the day: [first, last).</summary>
        internal static void BlockRange(int block, int tiles, out int first, out int last)
        {
            first = (int)((long)tiles * block / Blocks);
            last = (int)((long)tiles * (block + 1) / Blocks);
        }

        /// <summary>Daily in live play, never in the generated history (the daily step calls this outside it).</summary>
        internal static void DailyStep(LivingWorldComponent comp)
        {
            if (!On) return;
            StepBlock(comp, GenDate.DaysPassed % Blocks);
        }

        /// <summary>Steps one block of the surface. Returns how many tiles moved.</summary>
        internal static int StepBlock(LivingWorldComponent comp, int block)
        {
            World world = Find.World;
            PlanetLayer surface = world?.grid?.Surface;
            if (surface == null) return 0;
            List<Tile> tiles = surface.Tiles;
            CollectSpared(comp, world, surface);
            BlockRange(block, tiles.Count, out int first, out int last);
            int moved = 0;
            for (int i = first; i < last; i++)
            {
                Tile tile = tiles[i];
                float was = tile.pollution;
                if (was <= Floor || spared.Contains(i)) continue;
                float floor = FloorOf(tile);
                float now = After(was, floor, HalfLifeYears(tile.rainfall, tile.temperature), YearsPerStep);
                if (now >= was) continue;
                PollutionLevel level = tile.PollutionLevel();
                tile.pollution = now;
                moved++;
                if (tile.PollutionLevel() != level) Redraw(world, tile);
            }
            return moved;
        }

        private static void Redraw(World world, Tile tile)
        {
            Redraws++;
            world.renderer?.Notify_TilePollutionChanged(tile.tile);
        }

        /// <summary>Left alone: every tile with a map on it, and the tile of a town with a waster majority with those next to it.</summary>
        private static void CollectSpared(LivingWorldComponent comp, World world, PlanetLayer surface)
        {
            spared.Clear();
            List<Map> maps = Current.Game?.Maps;
            if (maps != null)
                foreach (Map map in maps)
                    if (map?.Tile is { Valid: true } at && at.Layer == surface) spared.Add(at.tileId);
            if (comp == null) return;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (!(s.Settlement?.Tile is { Valid: true } at) || at.Layer != surface || !Pollution.Spared(s)) continue;
                spared.Add(at.tileId);
                neighbours.Clear();
                surface.GetTileNeighbors(at, neighbours);
                foreach (PlanetTile n in neighbours) spared.Add(n.tileId);
            }
        }
    }
}
