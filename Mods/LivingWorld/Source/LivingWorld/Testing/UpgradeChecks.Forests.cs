using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static partial class UpgradeChecks
{
    private static readonly Dictionary<int, float> expectedPollution = new();
    private static readonly HashSet<int> rotations = new();
    private static int forestHome, forestReloads;

    private static void ReadForests(XElement game)
    {
        XElement layer = game.Descendants("tilePollutionDeflate").Single();
        ushort[] file = DataSerializeUtility.DeserializeUshort(CompressUtility.Decompress(Convert.FromBase64String(layer.Value)));
        var h = new Harmony("urekd.livingworld.test.upgrade.forests");
        h.Patch(AccessTools.Method(typeof(TilePollutionComp), "DoPollutionReduction"),
            prefix: new HarmonyMethod(typeof(UpgradeChecks), nameof(DisableRandomCleaning)));
        h.Patch(AccessTools.Method(typeof(LandRecovery), nameof(LandRecovery.DailyStep)),
            prefix: new HarmonyMethod(typeof(UpgradeChecks), nameof(BeforeRecovery)),
            postfix: new HarmonyMethod(typeof(UpgradeChecks), nameof(AfterRecovery)));
        AutoTest.OnBegin.Add(() =>
        {
            var surface = Find.World.grid.Surface;
            var tiles = surface.Tiles;
            forestHome = Neighbourhood.Home.Tile.tileId;
            Case("absent-keys", settingsXml != null && settingsXml.Element("worldTraffic") == null && settingsXml.Element("landRecovers") == null
                && ModsConfig.BiotechActive && LivingWorldMod.Settings.worldTraffic == WorldTraffic.Busy && LandRecovery.On,
                $"traffic {LivingWorldMod.Settings.worldTraffic}, recovery {LandRecovery.On}");
            Case("no-catch-up", file.Length == tiles.Count && tiles.All(t => t.pollution == file[t.tile.tileId] / 65535f)
                && file[forestHome] > 13107 && inputTick > GenDate.TicksPerYear, $"home {tiles[forestHome].pollution}, age {inputTick}");
            expectedPollution[forestHome] = file[forestHome] / 65535f;
            var spared = LandRecoveryChecks.Protected(LivingWorldComponent.Instance, surface);
            var forests = tiles.Where(t => t.PrimaryBiome.defName == "TemperateForest" && file[t.tile.tileId] > 19661
                && !spared.Contains(t.tile.tileId) && t.mutatorsNullable.NullOrEmpty()).GroupBy(t => ForestBlock(t.tile.tileId, tiles.Count));
            foreach (var group in forests.Take(2))
            {
                int id = group.First().tile.tileId;
                expectedPollution.Add(id, file[id] / 65535f);
            }
            Case("two-forests", expectedPollution.Count == 3, $"watching {string.Join(",", expectedPollution.Keys)}");
        });
        AutoTest.AfterReload.Add(() =>
        {
            DefaultsAndPollution("reload");
            if (rotations.Count is > 0 and < 15) forestReloads++;
        });
        AutoTest.Checks.Add(() =>
        {
            DefaultsAndPollution("end");
            Case("forests01", rotations.Count == 15 && forestReloads == 1 && expectedPollution.Count == 3,
                $"{rotations.Count} blocks, {forestReloads} midway reloads");
            return Array.Empty<string>();
        });
    }

    private static bool DisableRandomCleaning() => false;

    private static int ForestBlock(int id, int count) => (int)((15L * (id + 1) - 1) / count);

    private static void DefaultsAndPollution(string when)
    {
        if (LivingWorldMod.Settings.worldTraffic != WorldTraffic.Busy || !LandRecovery.On) Fail("defaults", when);
        foreach (var pair in expectedPollution)
        {
            float actual = Find.World.grid.Surface.Tiles[pair.Key].pollution;
            // World pollution round-trips as an unsigned short.
            if (!(Math.Abs(actual - pair.Value) <= 0.00002f)) Fail("pollution", $"{when} tile {pair.Key}: {actual}, expected {pair.Value}");
        }
    }

    private static void BeforeRecovery() => DefaultsAndPollution("before day " + GenDate.DaysPassed);

    private static void AfterRecovery()
    {
        int block = GenDate.DaysPassed % 15;
        if (!rotations.Add(block)) Fail("rotation", $"duplicate block {block}");
        var tiles = Find.World.grid.Surface.Tiles;
        foreach (int id in expectedPollution.Keys.ToArray())
        {
            if (id == forestHome || ForestBlock(id, tiles.Count) != block) continue;
            Tile tile = tiles[id];
            double rain = Math.Clamp(0.4 + 0.0006 * tile.rainfall, 0.4, 1.6);
            double t = Math.Clamp(tile.temperature, -15, 25);
            double warmth = t <= 0 ? 0.6 + t * 0.35 / 15 : t <= 15 ? 0.6 + t * 0.4 / 15 : 1 + (t - 15) / 40;
            double years = Math.Clamp(4 / (rain * warmth), 2, 16);
            expectedPollution[id] = (float)(0.1 + (expectedPollution[id] - 0.1) * Math.Pow(0.5, 0.25 / years));
        }
        DefaultsAndPollution("after block " + block);
    }
}
