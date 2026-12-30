using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>A band's strength is told in words, and the words hold for what the game draws from that strength.</summary>
    internal static partial class NoticesChecks
    {
        static partial void RegisterBandWords()
        {
            AutoTest.Checks.Add(BandWords);
            AutoTest.Checks.Add(BandHeads);
        }

        /// <summary>Every word has its limit and its text, and no text about a band tells its points.</summary>
        private static IEnumerable<string> BandWords()
        {
            float[] strengths = { 0f, 84f, 99.4f, 100f, 299f, 300f, 799f, 1999f, 4999f, 5000f };
            string[] keys = { "OneOrTwo", "OneOrTwo", "OneOrTwo", "Handful", "Handful", "Strong", "Strong", "Large", "SmallArmy", "Army" };
            for (int i = 0; i < strengths.Length; i++)
            {
                if (BandSize.KeyOf(strengths[i]) != "LW_BandSize_" + keys[i]) yield return $"band words: {strengths[i]} is {BandSize.KeyOf(strengths[i])}, expected {keys[i]}";
                if (!BandSize.KeyOf(strengths[i]).CanTranslate()) yield return $"band words: {BandSize.KeyOf(strengths[i])} has no text";
            }
            foreach (string key in new[] { "LW_RaidingPartySpottedText", "LW_WarBandSpottedText" })
            {
                string raid = key.Translate("F", "O".Named("ORIGIN"), "C".Named("COLONY"), "1".Named("ETA"), BandSize.Word(84f).Named("STRENGTH")).Resolve();
                if (!raid.Contains(BandSize.Word(84f)) || raid.Contains("{") || raid.Contains("84")) yield return $"band words: {key} reads \"{raid}\"";
            }
        }

        /// <summary>What the game itself draws for each people: "one or two people" are never three, "a handful" never more than ten.</summary>
        private static IEnumerable<string> BandHeads()
        {
            using var random = Rand.Block(0);
            foreach ((float points, int most) in new[] { (99f, 2), (299f, 10) })
            {
                int drawn = 0, highest = 0;
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                {
                    if (f.IsPlayer || f.Hidden || !f.def.humanlikeFaction || f.def.pawnGroupMakers.NullOrEmpty()) continue;
                    var parms = new PawnGroupMakerParms { groupKind = PawnGroupKindDefOf.Combat, faction = f, points = points, raidStrategy = RaidStrategyDefOf.ImmediateAttack,
                        generateFightersOnly = true };
                    if (!f.def.pawnGroupMakers.Any(g => g.kindDef == parms.groupKind && g.CanGenerateFrom(parms))) continue;
                    int heads = Enumerable.Range(0, 200).Max(_ => PawnGroupMakerUtility.GeneratePawnKindsExample(parms).Count());
                    drawn++;
                    highest = Mathf.Max(highest, heads);
                    if (heads > most) yield return $"band words: {heads} people of {f.Name} ({f.def.defName}) come as \"{BandSize.Word(points)}\"";
                }
                if (drawn == 0) yield return $"band words: no people could send a band of {points}";
                Log.Message($"[LivingWorld:test] band words: {points} points, at most {highest} people of {drawn} peoples: {BandSize.Word(points)}");
            }
        }
    }
}
