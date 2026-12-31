using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// How strong a band is, on the road or one that could be sent, in words. Its strength is raid points, which say nothing to a reader ("strength about 84" was one raider),
    /// and it is no head count either: who comes is drawn when they meet. So every text about a band uses the same few words; numbers stay with towns and factions, which are listed side by side, and with what a town lacks for aid.
    /// The limits come from what the game draws from the points (table in specs/bandits.md): below 100 at most two people of any faction, below 300 at most eight.
    /// </summary>
    internal static class BandSize
    {
        private static readonly (float below, string key)[] Words =
        {
            (100f, "LW_BandSize_OneOrTwo"), (300f, "LW_BandSize_Handful"), (800f, "LW_BandSize_Strong"), (2000f, "LW_BandSize_Large"), (5000f, "LW_BandSize_SmallArmy"),
        };

        internal static string KeyOf(float strength)
        {
            foreach (var (below, key) in Words)
                if (Mathf.RoundToInt(strength) < below) return key;
            return "LW_BandSize_Army";
        }

        internal static string Word(float strength) => KeyOf(strength).Translate().Resolve();

        /// <summary>A part of a band, for the texts of a fight: "40%".</summary>
        internal static string Share(float part, float whole) => (whole <= 0f ? 0f : Mathf.Clamp01(part / whole)).ToStringPercent();
    }
}
