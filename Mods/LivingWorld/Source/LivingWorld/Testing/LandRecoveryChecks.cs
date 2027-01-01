using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "landrecovers" (a full planet with 5% of its land polluted, as a new game has): the table of specs/waste.md part A over 5 and 30
    /// years, the floor, the home and a waster town left alone, the town's memory following the land, the map told only of level changes, no random
    /// numbers, the switch, the stand-in for World Pollution Decay, and the cost of a day. Without Biotech: nothing moves.</summary>
    internal static class LandRecoveryChecks
    {
        private const string Tag = "[LivingWorld:test] landrecovers: ";
        private static readonly FieldInfo RandIterations = typeof(Rand).GetField("iterations", BindingFlags.Static | BindingFlags.NonPublic);

        /// <summary>Land (rain mm, °C): the half-life and the value of a full tile after 5 and 30 years, from the design's table.</summary>
        private static readonly (string land, float rain, float temp, float halfLife, float y5, float y30)[] Table =
        {
            ("rainforest", 2300f, 26f, 2.0f, 0.26f, 0.10f),
            ("temperate forest", 1000f, 15f, 4.0f, 0.48f, 0.10f),
            ("desert", 200f, 27f, 6.2f, 0.61f, 0.13f),
            ("boreal forest", 800f, 1f, 7.3f, 0.66f, 0.15f),
            ("tundra", 450f, -9f, 15.5f, 0.82f, 0.33f),
        };

        public static void Register()
        {
            if (AutoTest.Plan != "landrecovers") return;
            AutoTest.Checks.Add(Controlled);
        }

        private static IEnumerable<string> Controlled()
        {
            var bad = new List<string>();
            LivingWorldComponent c = LivingWorldComponent.Instance;
            PlanetLayer surface = Find.World?.grid?.Surface;
            if (c == null || surface == null || RandIterations == null)
            {
                bad.Add("landrecovers: no component, no surface or Rand's iteration count is not readable");
                return bad;
            }
            List<Tile> tiles = surface.Tiles;
            float[] saved = tiles.Select(t => t.pollution).ToArray();
            int polluted = saved.Count(v => v > 0f);
            LivingWorldSettings s = LivingWorldMod.Settings;
            bool oldOn = s.landRecovers, oldXeno = s.xenotypes;
            var mixes = new List<(CompSettlementLife town, List<string> keys, List<float> shares, float known)>();
            var climate = new List<(Tile tile, float rain, float temp)>();
            Rand.PushState(0x4c414e44); // LAND
            try
            {
                s.landRecovers = true;
                if (!ModsConfig.BiotechActive)
                {
                    Expect(bad, !LandRecovery.On, "without Biotech the land recovers");
                    Expect(bad, LandRecovery.OtherMod == null, "a mod that is not there was found");
                    LandRecovery.DailyStep(c);
                    LandRecovery.StepBlock(c, 0);
                    Expect(bad, Unchanged(tiles, saved), "without Biotech a step moved a tile");
                    Log.Message(Tag + $"without Biotech: nothing moves ({tiles.Count} tiles, {polluted} polluted)");
                    return bad;
                }
                s.xenotypes = true;
                Expect(bad, LandRecovery.On, "Biotech and the setting on, but the land does not recover");
                Formula(bad);
                string tip = "LW_Settings_LandRecoversDesc".Translate(), peoples = "LW_Settings_Xenotypes".Translate();
                Expect(bad, tip.Contains(peoples), $"the tip does not say that sparing waster towns needs \"{peoples}\"");
                World(bad, c, surface, tiles, saved, mixes, climate);
                DirtyLand(bad, c, surface, tiles, saved, climate);
                DayOrder(bad, c, surface, tiles, saved, mixes, climate);
                Redraws(bad, c, tiles, saved);
                Switches(bad, c, tiles, saved);
                Cost(bad, c, tiles, saved, polluted);
            }
            catch (Exception e)
            {
                bad.Add($"landrecovers: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                for (int i = 0; i < tiles.Count; i++) tiles[i].pollution = saved[i];
                foreach ((Tile tile, float rain, float temp) in climate) (tile.rainfall, tile.temperature) = (rain, temp);
                foreach ((CompSettlementLife town, List<string> keys, List<float> shares, float known) in mixes) (town.xenoKeys, town.xenoShares, town.knownPollution) = (keys, shares, known);
                LandRecovery.TestOtherMod = null;
                (s.landRecovers, s.xenotypes) = (oldOn, oldXeno);
                Rand.PopState();
            }
            return bad;
        }

        /// <summary>The pure rule against the design's table: half-lives and the values after 5 and 30 years, within 0.02.</summary>
        private static void Formula(List<string> bad)
        {
            foreach ((string land, float rain, float temp, float halfLife, float y5, float y30) in Table)
            {
                float hl = LandRecovery.HalfLifeYears(rain, temp);
                Expect(bad, Math.Abs(hl - halfLife) <= 0.6f, $"{land}: half-life {hl:F2} years, the table says {halfLife}");
                float a5 = LandRecovery.After(1f, LandRecovery.Floor, hl, 5f), a30 = LandRecovery.After(1f, LandRecovery.Floor, hl, 30f);
                Expect(bad, Math.Abs(a5 - y5) <= 0.02f, $"{land}: {a5:F3} after 5 years, the table says {y5}");
                Expect(bad, Math.Abs(a30 - y30) <= 0.02f, $"{land}: {a30:F3} after 30 years, the table says {y30}");
            }
            Expect(bad, LandRecovery.After(0.1f, 0.1f, 2f, 30f) == 0.1f && LandRecovery.After(0.05f, 0.1f, 2f, 30f) == 0.05f, "a tile at or below the floor moved");
            Expect(bad, Near(LandRecovery.HalfLifeYears(0f, -40f), LandRecovery.MaxHalfLife) && Near(LandRecovery.HalfLifeYears(3000f, 40f), LandRecovery.MinHalfLife), "the half-life is not bounded");
        }

        /// <summary>Five tiles given the table's climates and stepped 5 and 30 years by the daily blocks; the home, a waster town with its
        /// neighbours and the floor left alone; a town's memory following its land. No random number drawn.</summary>
        private static void World(List<string> bad, LivingWorldComponent c, PlanetLayer surface, List<Tile> tiles, float[] saved,
            List<(CompSettlementLife, List<string>, List<float>, float)> mixes, List<(Tile, float, float)> climate)
        {
            if (DefDatabase<XenotypeDef>.GetNamedSilentFail("Waster") == null || DefDatabase<XenotypeDef>.GetNamedSilentFail("Baseliner") == null)
            {
                bad.Add("landrecovers: the Waster and Baseliner xenotypes are required");
                return;
            }
            HashSet<int> busy = Protected(c, surface); // the maps, and the towns of real waster peoples with their neighbours
            var towns = c.activeSettlements.Where(x => x.Settlement?.Tile is { Valid: true } at && at.Layer == surface && !busy.Contains(at.tileId)).Take(4).ToList();
            var neighbours = new List<PlanetTile>();
            if (towns.Count > 0) surface.GetTileNeighbors(towns[0].Settlement.Tile, neighbours);
            CompSettlementLife waster = towns.FirstOrDefault(), plain = towns.Skip(1).FirstOrDefault(x => !neighbours.Contains(x.Settlement.Tile));
            if (waster == null || plain == null || Current.Game.Maps.Count == 0)
            {
                bad.Add("landrecovers: two towns on the surface that are not neighbours, and a map, are required");
                return;
            }
            foreach (CompSettlementLife t in new[] { waster, plain }) mixes.Add((t, t.xenoKeys, t.xenoShares, t.knownPollution));
            SetMix(waster, ("Waster", 0.6f), ("Baseliner", 0.4f));
            SetMix(plain, ("Baseliner", 1f));
            Expect(bad, Pollution.Spared(waster) && !Pollution.Spared(plain), "the waster majority was not recognised");
            LivingWorldMod.Settings.xenotypes = false;
            Expect(bad, !Pollution.Spared(waster), "with the peoples of the towns off a waster town is still spared, the tip says otherwise");
            LivingWorldMod.Settings.xenotypes = true;
            Tile home = tiles[Current.Game.Maps[0].Tile.tileId], wasterTile = tiles[waster.Settlement.Tile.tileId], beside = tiles[neighbours[0].tileId], plainTile = tiles[plain.Settlement.Tile.tileId];
            busy.Add(wasterTile.tile.tileId);
            foreach (PlanetTile n in neighbours) busy.Add(n.tileId);
            busy.Add(plainTile.tile.tileId);
            // Five empty tiles far apart, each given one climate of the table.
            foreach (Tile t in tiles)
            {
                if (climate.Count == Table.Length) break;
                if (t.pollution > 0f || !t.PrimaryBiome.allowPollution || LandRecovery.FloorOf(t) > LandRecovery.Floor || busy.Contains(t.tile.tileId)) continue;
                if (climate.Count > 0 && t.tile.tileId - climate[climate.Count - 1].Item1.tile.tileId < 1000) continue;
                if (Find.WorldObjects.AnyWorldObjectAt(t.tile)) continue;
                climate.Add((t, t.rainfall, t.temperature));
                (t.rainfall, t.temperature) = (Table[climate.Count - 1].rain, Table[climate.Count - 1].temp);
                t.pollution = 1f;
            }
            if (climate.Count < Table.Length)
            {
                bad.Add($"landrecovers: only {climate.Count} empty tiles found for the five climates");
                return;
            }
            Tile atFloor = null, below = null;
            foreach (Tile t in tiles)
            {
                if (t.pollution > 0f || busy.Contains(t.tile.tileId) || climate.Any(x => x.Item1 == t)) continue;
                if (atFloor == null) { atFloor = t; t.pollution = LandRecovery.Floor; }
                else if (below == null) { below = t; t.pollution = LandRecovery.Floor * 0.5f; break; }
            }
            home.pollution = wasterTile.pollution = beside.pollution = 1f;
            plainTile.pollution = 1f;
            plain.knownPollution = 0.8f;
            long before = Iterations();
            int redrawsBefore = LandRecovery.Redraws;
            Years(c, 5);
            Expect(bad, LandRecovery.Redraws > redrawsBefore, "five years of recovery told the map nothing");
            for (int i = 0; i < Table.Length; i++)
            {
                float v = climate[i].Item1.pollution;
                Expect(bad, Math.Abs(v - Table[i].y5) <= 0.02f, $"{Table[i].land} tile at {v:F3} after 5 stepped years, the table says {Table[i].y5}");
            }
            Expect(bad, home.pollution == 1f, $"the home tile recovered to {home.pollution:F3}");
            Expect(bad, wasterTile.pollution == 1f && beside.pollution == 1f, $"the waster town's land recovered ({wasterTile.pollution:F3}, beside it {beside.pollution:F3})");
            Expect(bad, atFloor.pollution == LandRecovery.Floor && below.pollution == LandRecovery.Floor * 0.5f, "a tile at or below the floor moved");
            Expect(bad, plainTile.pollution < 0.8f && Near(plain.knownPollution, plainTile.pollution), $"the town's memory ({plain.knownPollution:F3}) did not follow its land ({plainTile.pollution:F3})");
            plainTile.pollution += 0.1f;
            Expect(bad, Near(Pollution.TileValue(plain), 0.1f), $"new waste on recovered land counts {Pollution.TileValue(plain):F3}, not 0.1");
            Years(c, 25);
            for (int i = 0; i < Table.Length; i++)
            {
                float v = climate[i].Item1.pollution;
                Expect(bad, Math.Abs(v - Table[i].y30) <= 0.02f, $"{Table[i].land} tile at {v:F3} after 30 stepped years, the table says {Table[i].y30}");
            }
            Expect(bad, home.pollution == 1f && wasterTile.pollution == 1f && beside.pollution == 1f, "after 30 years the home or the waster town's land recovered");
            Expect(bad, Iterations() == before, "the recovery drew random numbers");
            int showing = 0, showingBefore = 0;
            for (int i = 0; i < tiles.Count; i++) { if (tiles[i].pollution >= 0.25f) showing++; if (saved[i] >= 0.25f) showingBefore++; }
            Log.Message(Tag + $"30 years: {showingBefore} tiles showed at the start, {showing} show now; " +
                string.Join(", ", Table.Select((row, i) => $"{row.land} {climate[i].Item1.pollution:F3}")));
            for (int i = 0; i < tiles.Count; i++) tiles[i].pollution = saved[i];
        }

        /// <summary>Land meant to be dirty (Odyssey): the Scarlands and a tile with increased pollution stop at 0.20 after 30 years, and what lies
        /// below that is left alone. A biome with a higher offset keeps its own.</summary>
        private static void DirtyLand(List<string> bad, LivingWorldComponent c, PlanetLayer surface, List<Tile> tiles, float[] saved, List<(Tile, float, float)> climate)
        {
            if (!ModsConfig.OdysseyActive)
            {
                Log.Message(Tag + "without Odyssey: no land meant to be dirty");
                return;
            }
            BiomeDef scarlands = DefDatabase<BiomeDef>.GetNamedSilentFail("Scarlands");
            TileMutatorDef increased = DefDatabase<TileMutatorDef>.GetNamedSilentFail("Pollution_Increased");
            HashSet<int> busy = Protected(c, surface);
            List<Tile> picked = tiles.Where(t => LandRecovery.FloorOf(t) == LandRecovery.Floor && !busy.Contains(t.tile.tileId)
                && !Find.WorldObjects.AnyWorldObjectAt(t.tile) && climate.All(x => x.Item1 != t)).Take(4).ToList();
            if (scarlands == null || increased == null || picked.Count < 4)
            {
                bad.Add($"landrecovers: the Scarlands, Pollution_Increased and four plain tiles are required ({picked.Count} tiles)");
                return;
            }
            var before = picked.Select(t => (t.PrimaryBiome, t.mutatorsNullable)).ToList();
            float offset = scarlands.pollutionOffset;
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    Tile t = picked[i];
                    climate.Add((t, t.rainfall, t.temperature));
                    (t.rainfall, t.temperature) = (Table[0].rain, Table[0].temp);
                    if (i < 2) t.PrimaryBiome = scarlands;
                    else t.mutatorsNullable = new List<TileMutatorDef> { increased };
                    t.pollution = i % 2 == 0 ? 0.15f : 0.6f;
                }
                Years(c, 30);
                for (int i = 0; i < 4; i++)
                {
                    string land = i < 2 ? "Scarlands" : "increased pollution";
                    float v = picked[i].pollution;
                    if (i % 2 == 0) Expect(bad, v == 0.15f, $"{land}: a tile at 0.15 went to {v:F3}");
                    else Expect(bad, Math.Abs(v - 0.2f) <= 0.001f, $"{land}: a tile at 0.6 is at {v:F3} after 30 years, not 0.200");
                }
                scarlands.pollutionOffset = 0.3f;
                Expect(bad, LandRecovery.FloorOf(picked[0]) == 0.3f, $"a biome with an offset of 0.3 has its floor at {LandRecovery.FloorOf(picked[0]):F3}");
            }
            finally
            {
                scarlands.pollutionOffset = offset;
                for (int i = 0; i < 4; i++) (picked[i].PrimaryBiome, picked[i].mutatorsNullable) = before[i];
            }
            for (int i = 0; i < tiles.Count; i++) tiles[i].pollution = saved[i];
            Log.Message(Tag + $"land meant to be dirty stops at 0.200; {tiles.Count(t => LandRecovery.FloorOf(t) > LandRecovery.Floor)} such tiles on this planet");
        }

        /// <summary>The live day's own order, on a town whose block is stepped today: waste dumped right after that day counts in full, and still does
        /// after the towns looked again.</summary>
        private static void DayOrder(List<string> bad, LivingWorldComponent c, PlanetLayer surface, List<Tile> tiles, float[] saved,
            List<(CompSettlementLife, List<string>, List<float>, float)> mixes, List<(Tile, float, float)> climate)
        {
            HashSet<int> busy = Protected(c, surface);
            int today = GenDate.DaysPassed;
            LandRecovery.BlockRange(today % LandRecovery.Blocks, tiles.Count, out int first, out int last);
            CompSettlementLife town = c.activeSettlements.FirstOrDefault(x => x.Settlement?.Tile is { Valid: true } at && at.Layer == surface
                && at.tileId >= first && at.tileId < last && !busy.Contains(at.tileId) && mixes.All(m => m.Item1 != x));
            if (town == null)
            {
                bad.Add($"landrecovers: a town in today's block ({first} to {last}) is required");
                return;
            }
            Tile land = tiles[town.Settlement.Tile.tileId];
            mixes.Add((town, town.xenoKeys, town.xenoShares, town.knownPollution));
            climate.Add((land, land.rainfall, land.temperature));
            (land.rainfall, land.temperature) = (Table[0].rain, Table[0].temp); // rainforest: the fastest
            land.pollution = town.knownPollution = 0.8f;
            c.LandDaySafe();
            float low = land.pollution;
            Expect(bad, low < 0.75f, $"today's step left the town's land at {low:F3}");
            land.pollution += 0.1f;
            Expect(bad, Near(Pollution.TileValue(town), 0.1f), $"waste dumped after the day the land fell to {low:F3} counts {Pollution.TileValue(town):F3}, not 0.1");
            Pollution.DailyStep(c);
            Expect(bad, Near(Pollution.TileValue(town), 0.1f), $"a day later that waste counts {Pollution.TileValue(town):F3}, not 0.1");
            Log.Message(Tag + $"a live day: a town's land from 0.800 to {low:F3}, 0.1 dumped after it counts {Pollution.TileValue(town):F3}");
            for (int i = 0; i < tiles.Count; i++) tiles[i].pollution = saved[i];
        }

        /// <summary>The map is told exactly of the tiles whose level changes in a block, worked out here from the rule itself.</summary>
        private static void Redraws(List<string> bad, LivingWorldComponent c, List<Tile> tiles, float[] saved)
        {
            HashSet<int> busy = Protected(c, Find.World.grid.Surface);
            LandRecovery.BlockRange(1, tiles.Count, out int first, out int last);
            int expected = 0, above = 0;
            for (int i = first; i < last; i++)
            {
                Tile t = tiles[i];
                if (t.pollution <= LandRecovery.FloorOf(t) || busy.Contains(i)) continue;
                above++;
                float after = LandRecovery.After(t.pollution, LandRecovery.FloorOf(t), LandRecovery.HalfLifeYears(t.rainfall, t.temperature), LandRecovery.YearsPerStep);
                if (Level(after) != Level(t.pollution)) expected++;
            }
            int before = LandRecovery.Redraws;
            int moved = LandRecovery.StepBlock(c, 1);
            Expect(bad, moved == above, $"block 1 moved {moved} tiles, {above} lie above their floor");
            Expect(bad, LandRecovery.Redraws - before == expected, $"block 1 told the map of {LandRecovery.Redraws - before} tiles, {expected} changed level");
            Log.Message(Tag + $"block 1: {moved} tiles moved, {expected} changed level");
            for (int i = 0; i < tiles.Count; i++) tiles[i].pollution = saved[i];
        }

        /// <summary>Off, and the stand-in for World Pollution Decay: no step, and the row knows the mod.</summary>
        private static void Switches(List<string> bad, LivingWorldComponent c, List<Tile> tiles, float[] saved)
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            s.landRecovers = false;
            Expect(bad, !LandRecovery.On, "switched off, the land still recovers");
            for (int d = 0; d < LandRecovery.Blocks; d++) LandRecovery.DailyStep(c);
            Expect(bad, Unchanged(tiles, saved), "switched off, a day moved a tile");
            s.landRecovers = true;
            LandRecovery.TestOtherMod = "World Pollution Decay (stand-in)";
            Expect(bad, !LandRecovery.On && LandRecovery.OtherMod == "World Pollution Decay (stand-in)", "with the other mod active ours did not step back");
            for (int d = 0; d < LandRecovery.Blocks; d++) LandRecovery.DailyStep(c);
            Expect(bad, Unchanged(tiles, saved), "with the other mod active a day moved a tile");
            LandRecovery.TestOtherMod = null;
            Expect(bad, LandRecovery.On, "after the stand-in left, the land does not recover");
        }

        /// <summary>What a day costs on this planet: one full cycle of blocks, the mean and the worst day.</summary>
        private static void Cost(List<string> bad, LivingWorldComponent c, List<Tile> tiles, float[] saved, int polluted)
        {
            double worst = 0, total = 0;
            var sw = new Stopwatch();
            for (int d = 0; d < LandRecovery.Blocks; d++)
            {
                sw.Restart();
                LandRecovery.StepBlock(c, d);
                double ms = sw.Elapsed.TotalMilliseconds;
                total += ms;
                if (ms > worst) worst = ms;
            }
            for (int i = 0; i < tiles.Count; i++) tiles[i].pollution = saved[i];
            Log.Message(Tag + $"a day costs {total / LandRecovery.Blocks:F2} ms on average, {worst:F2} ms at worst ({tiles.Count} tiles, {polluted} polluted, {c.activeSettlements.Count} towns)");
            Expect(bad, total / LandRecovery.Blocks < 10d, $"a day costs {total / LandRecovery.Blocks:F2} ms (limit 10)");
        }

        private static void Years(LivingWorldComponent c, int years)
        {
            int days = years * LandRecovery.Blocks * 4; // a block is stepped once in 15 days and gets a quarter of a year each time
            for (int d = 0; d < days; d++)
            {
                LandRecovery.StepBlock(c, d % LandRecovery.Blocks);
                if (d % LandRecovery.Blocks == LandRecovery.Blocks - 1) Pollution.DailyStep(c); // the towns' memory follows
            }
        }

        /// <summary>What the rule leaves alone: the maps' tiles, and the tiles of towns with a waster majority with their neighbours.</summary>
        internal static HashSet<int> Protected(LivingWorldComponent c, PlanetLayer surface)
        {
            var set = new HashSet<int>();
            foreach (Map map in Current.Game.Maps) if (map.Tile.Layer == surface) set.Add(map.Tile.tileId);
            var neighbours = new List<PlanetTile>();
            foreach (CompSettlementLife t in c.activeSettlements)
            {
                if (!(t.Settlement?.Tile is { Valid: true } at) || at.Layer != surface || !Pollution.Spared(t)) continue;
                set.Add(at.tileId);
                neighbours.Clear();
                surface.GetTileNeighbors(at, neighbours);
                foreach (PlanetTile n in neighbours) set.Add(n.tileId);
            }
            return set;
        }

        private static int Level(float v) => v < 0.25f ? 0 : v < 0.5f ? 1 : v < 0.75f ? 2 : 3;

        private static bool Unchanged(List<Tile> tiles, float[] saved)
        {
            for (int i = 0; i < tiles.Count; i++) if (tiles[i].pollution != saved[i]) return false;
            return true;
        }

        private static void SetMix(CompSettlementLife s, params (string key, float share)[] entries)
        {
            s.xenoKeys = entries.Select(e => e.key).ToList();
            s.xenoShares = entries.Select(e => e.share).ToList();
        }

        private static long Iterations() => Convert.ToInt64(RandIterations.GetValue(null));

        private static bool Near(float a, float b) => Math.Abs(a - b) <= 0.0001f * Math.Max(1f, Math.Abs(b));

        private static void Expect(List<string> bad, bool condition, string message)
        {
            if (!condition) bad.Add("landrecovers: " + message);
        }
    }
}
