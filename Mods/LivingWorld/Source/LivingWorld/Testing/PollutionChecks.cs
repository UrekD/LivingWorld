using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "pollution": run with Biotech for the effects, and without it for the inert checks.</summary>
    internal static class PollutionChecks
    {
        private const string Tag = "[LivingWorld:test] pollution: ";
        private static readonly FieldInfo RandIterations = typeof(Rand).GetField("iterations", BindingFlags.Static | BindingFlags.NonPublic);

        public static void Register()
        {
            if (AutoTest.Plan != "pollution") return;
            AutoTest.Checks.Add(Controlled);
        }

        private static IEnumerable<string> Controlled()
        {
            var bad = new List<string>();
            LivingWorldComponent c = LivingWorldComponent.Instance;
            CompSettlementLife s = c?.activeSettlements.FirstOrDefault(x => x.Settlement?.Tile.Tile != null);
            if (s == null)
            {
                bad.Add("pollution: no active town with a tile");
                return bad;
            }
            if (RandIterations == null)
            {
                bad.Add("pollution: Rand's iteration count is not readable");
                return bad;
            }
            Tile tile = s.Settlement.Tile.Tile;
            float oldPollution = tile.pollution, oldKnown = s.knownPollution;
            List<string> oldKeys = s.xenoKeys;
            List<float> oldShares = s.xenoShares;
            bool oldSetting = LivingWorldMod.Settings.xenotypes;
            Rand.PushState(0x50474c31); // PGL1
            try
            {
                if (!ModsConfig.BiotechActive)
                {
                    LivingWorldMod.Settings.xenotypes = false;
                    Inert(bad, s, tile);
                    Log.Message(Tag + "without Biotech: no food, plague, text or RNG change");
                    return bad;
                }
                LivingWorldMod.Settings.xenotypes = true;
                if (!Dlc.Xenotypes)
                {
                    bad.Add("pollution: Biotech is active but the xenotypes gate did not turn on");
                    return bad;
                }
                Known(bad, c, s, tile);
                s.knownPollution = 0f;
                Positive(bad, s, tile);
                LivingWorldMod.Settings.xenotypes = false;
                Inert(bad, s, tile);
            }
            catch (Exception e)
            {
                bad.Add($"pollution: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                (tile.pollution, s.knownPollution) = (oldPollution, oldKnown);
                s.xenoKeys = oldKeys;
                s.xenoShares = oldShares;
                LivingWorldMod.Settings.xenotypes = oldSetting;
                Rand.PopState();
            }
            return bad;
        }

        /// <summary>The land a town was settled on is no harm to it, only what comes later.</summary>
        private static void Known(List<string> bad, LivingWorldComponent c, CompSettlementLife s, Tile tile)
        {
            SetMix(s, ("Baseliner", 1f));
            (tile.pollution, s.knownPollution) = (0.6f, -1f);
            Expect(bad, Pollution.TileValue(s) == 0f, "a town nobody looked at yet suffers from its land");
            Pollution.DailyStep(c);
            Expect(bad, Near(s.knownPollution, 0.6f) && Pollution.TileValue(s) == 0f, $"a town on polluted land is not used to it (known {s.knownPollution})");
            tile.pollution = 0.9f;
            Pollution.DailyStep(c);
            Expect(bad, Near(s.knownPollution, 0.6f) && Near(Pollution.TileValue(s), 0.3f), $"waste brought later counts {Pollution.TileValue(s)}, not 0.3 (known {s.knownPollution})");
            Expect(bad, SettlementEconomy.FoodOutput(s, 100f) < 99f, "waste brought later takes no food");
            tile.pollution = 0.4f;
            Expect(bad, Pollution.TileValue(s) == 0f, "cleaned land still harms the town");
        }

        private static void Positive(List<string> bad, CompSettlementLife s, Tile tile)
        {
            long before = Iterations();
            if (DefDatabase<XenotypeDef>.GetNamedSilentFail("Waster") == null
                || DefDatabase<XenotypeDef>.GetNamedSilentFail("Baseliner") == null)
            {
                bad.Add("pollution: the Waster and Baseliner xenotypes are required");
                return;
            }
            SetMix(s, ("Baseliner", 1f));
            tile.pollution = 0f;
            float cleanChance = Shocks.PlagueChance(s, 1f, 0.5f, Pollution.TileValue(s));
            Expect(bad, Near(SettlementEconomy.FoodOutput(s, 100f), 100f), "a clean tile changed food output");
            tile.pollution = Tuning.T.pollutionFloor * 0.5f;
            Expect(bad, Near(SettlementEconomy.FoodOutput(s, 100f), 100f), "below 5% pollution changed food output");
            Expect(bad, Near(Shocks.PlagueChance(s, 1f, 0.5f, Pollution.TileValue(s)), cleanChance), "below 5% pollution changed plague chance");
            tile.pollution = 1f;
            Expect(bad, Near(SettlementEconomy.FoodOutput(s, 100f), 50f), "full pollution did not halve food output");
            Expect(bad, Near(Shocks.PlagueChance(s, 1f, 0.5f, Pollution.TileValue(s)), cleanChance * 4f), "full pollution did not quadruple plague chance");
            string line = Pollution.InspectLine(s);
            Expect(bad, line != null && line.Contains("50% less food"), $"the full-pollution line is {line ?? "null"}");
            Expect(bad, line != null && s.InspectLines().Any(l => l.text == line), "the town tooltip lacks the pollution line");
            string defenders = TownMaps.DefendersLine(s);
            var rows = s.InspectLines().Select(l => l.text).ToList();
            Expect(bad, defenders == null || rows.IndexOf(line) < rows.IndexOf(defenders), "the pollution line stands behind the town's defenders, where a full pane drops it");
            string atThreshold = Shocks.PlagueText(s.Settlement, 2, Tuning.T.pollutionChronicle);
            string belowThreshold = Shocks.PlagueText(s.Settlement, 2, Tuning.T.pollutionChronicle - 0.01f);
            Expect(bad, atThreshold.Contains("has been polluted"), "the chronicle does not name 20% pollution");
            Expect(bad, !belowThreshold.Contains("has been polluted"), "the chronicle names pollution below 20%");

            SetMix(s, ("Waster", 0.6f), ("Baseliner", 0.4f));
            Expect(bad, Pollution.Spared(s), "a Waster majority was not recognised");
            Expect(bad, Near(SettlementEconomy.FoodOutput(s, 100f), 100f), "a Waster majority changed food output");
            Expect(bad, Near(Shocks.PlagueChance(s, 1f, 0.5f, Pollution.TileValue(s)), cleanChance), "a Waster majority changed plague chance");
            Expect(bad, Pollution.InspectLine(s) == null, "a Waster majority still shows the pollution line");
            SetMix(s, ("Waster", 0.4f), ("Baseliner", 0.6f));
            Expect(bad, !Pollution.Spared(s), "Waster without a majority was spared");
            Expect(bad, Near(SettlementEconomy.FoodOutput(s, 100f), 50f), "Waster without a majority escaped the food effect");
            SettlementEconomy.FoodOutput(s, 100f);
            Shocks.PlagueChance(s, 1f, 0.5f, Pollution.TileValue(s));
            Expect(bad, Iterations() == before, "the pollution reads drew random numbers");
        }

        private static void Inert(List<string> bad, CompSettlementLife s, Tile tile)
        {
            SetMix(s, ("Baseliner", 1f));
            tile.pollution = 1f;
            long before = Iterations();
            float chance = Shocks.PlagueChance(s, 1f, 0.5f, Pollution.TileValue(s));
            float expected = 0.00025f * (0.5f + s.Tier.order * 0.5f) * (0.5f + 0.5f);
            Expect(bad, Pollution.TileValue(s) == 0f, "the gate-off tile value is not zero");
            Expect(bad, Near(SettlementEconomy.FoodOutput(s, 100f), 100f), "the gate-off food output changed");
            if (Sickness.On && Sickness.Nearby(s.Settlement)) expected *= 2f;
            Expect(bad, Near(chance, expected), "the gate-off plague chance changed");
            Expect(bad, Pollution.InspectLine(s) == null, "the gate-off pollution line is shown");
            Expect(bad, !Shocks.PlagueText(s.Settlement, 2, 1f).Contains("has been polluted"), "the gate-off plague text names pollution");
            Expect(bad, tile.pollution == 1f, "a pollution read wrote the tile");
            Expect(bad, Iterations() == before, "a gate-off pollution read drew random numbers");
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
            if (!condition) bad.Add("pollution: " + message);
        }
    }
}
