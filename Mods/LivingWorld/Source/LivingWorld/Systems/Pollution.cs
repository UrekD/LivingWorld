using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What pollution brought to a town's land after its people settled there does to them (Biotech). They are used to what was
    /// there before: a world with polluted land lives as without this. No random numbers, and nothing in the generated history.</summary>
    internal static class Pollution
    {
        /// <summary>The pollution added to the town's tile since its people know it, 0 to 1.</summary>
        internal static float TileValue(CompSettlementLife s) =>
            !Dlc.Xenotypes || SimClock.InHistory || s == null || s.knownPollution < 0f ? 0f : Mathf.Max(0f, OnTile(s) - s.knownPollution);

        private static float OnTile(CompSettlementLife s) =>
            s.Settlement?.Tile is { Valid: true } at && at.Layer != null && at.Tile is { } tile ? Mathf.Clamp01(tile.pollution) : 0f;

        /// <summary>Daily in live play: a town seen for the first time (a new world, an old save, a new town) takes its land as it is. While the
        /// land recovers, a town's memory follows it down: new waste on recovered land must hurt again.</summary>
        internal static void DailyStep(LivingWorldComponent comp)
        {
            if (!Dlc.Xenotypes) return;
            bool follow = LandRecovery.On;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (s.knownPollution < 0f) s.knownPollution = OnTile(s);
                else if (follow && s.knownPollution > OnTile(s)) s.knownPollution = OnTile(s);
            }
        }

        /// <summary>Waster majority: Waster is the dominant people at a share of at least half.</summary>
        internal static bool Spared(CompSettlementLife s)
        {
            if (!Peoples.Dominant(s, out var def, out float share)) return false;
            return def.defName == "Waster" && share >= 0.5f;
        }

        private static float Factor(CompSettlementLife s, float pollution, float full)
        {
            if (!Dlc.Xenotypes) return 1f;
            float floor = Tuning.T.pollutionFloor;
            if (pollution <= floor || Spared(s)) return 1f;
            float progress = Mathf.Clamp01((pollution - floor) / (1f - floor));
            return Mathf.Lerp(1f, full, progress);
        }

        internal static float FoodFactor(CompSettlementLife s) =>
            Factor(s, TileValue(s), Tuning.T.pollutionFoodFactor);

        internal static float PlagueFactor(CompSettlementLife s, float pollution) =>
            Factor(s, pollution, Tuning.T.pollutionPlagueFactor);

        internal static string InspectLine(CompSettlementLife s)
        {
            if (!LivingWorldMod.Settings.simulateEconomy) return null; // no food and no plague to change
            float factor = FoodFactor(s);
            if (factor >= 1f) return null;
            int loss = Mathf.Max(1, Mathf.CeilToInt((1f - factor) * 100f));
            return "LW_Pollution_Inspect".Translate(loss.ToString().Named("LOSS")).Resolve();
        }
    }
}
