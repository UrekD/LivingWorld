using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public static partial class PlayerDiplomacy
    {
        private static readonly System.Reflection.FieldInfo CachedGoodwill =
            AccessTools.Field(typeof(GoodwillSituationManager), "cachedData");

        internal static int? PreviewGoodwillCap(Faction faction)
        {
            var manager = Find.World?.factionManager?.goodwillSituationManager;
            if (manager == null || CachedGoodwill?.GetValue(manager) is not Dictionary<Faction, List<GoodwillSituationManager.CachedSituation>> cache
                || !cache.TryGetValue(faction, out var situations) || situations == null) return null;
            int cap = 100;
            foreach (var situation in situations) cap = Mathf.Min(cap, situation.maxGoodwill);
            return cap;
        }

        public static int SuggestedGift() => SuggestedGift(Neighbourhood.Home);

        internal static int SuggestedGift(Map home)
        {
            float wealth = home?.wealthWatcher.WealthTotal ?? 0f;
            return Mathf.RoundToInt(Mathf.Clamp(200f + wealth * 0.01f, 300f, 2500f) / 50f) * 50;
        }

        public static float PeaceChance(Faction f, int gift)
        {
            FactionState fs = LivingWorldComponent.Instance.StateFor(f);
            if (fs == null || !f.HostileTo(Faction.OfPlayer) || PeaceCapped(f)) return 0f;
            Map home = Neighbourhood.Home;
            return PeaceChance(fs, home, gift, gift > 0 ? SuggestedGift(home) : 0);
        }

        internal static float PeaceChance(FactionState fs, Map home, int gift, int suggested)
        {
            float grudge = Mathf.Min(0.4f, Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer) / 150f);
            float mightier = Mathf.Clamp((fs.strength / ColonyPoints(home) - 3f) / 20f, 0f, 0.25f);
            float giftBonus = gift <= 0 ? 0f : 0.45f * gift / (gift + suggested);
            float temper = (fs.TraitFactor(t => t.treatyKeeping) - 1f) * 0.3f + (fs.TraitFactor(t => t.playerTolerance) - 1f) * 0.3f;
            return Mathf.Clamp(0.1f + 0.5f * fs.warWeariness + giftBonus - grudge - mightier + temper, 0.05f, 0.9f);
        }
    }
}
