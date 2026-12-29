using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// One gate per DLC part. Every part is inert while its gate is false: it reads no DLC def, draws no RNG, writes no state and
    /// adds no line to the metrics.
    /// </summary>
    public static class Dlc
    {
        /// <summary>The faith mechanism: Ideology is active and the game is not in classic mode (every faction would share the player's ideoligion).</summary>
        public static bool FaithMechanics => ModsConfig.IdeologyActive && Current.Game?.World?.ideoManager is { classicMode: false };

        /// <summary>Faiths: the mechanism and the setting on, in a save that is not prepared for removal (the setting is off there).</summary>
        public static bool Faiths => FaithMechanics && LivingWorldMod.Settings.faiths;

        /// <summary>People carry the colony's ideoligion home: <see cref="Faiths"/> and its own setting on.</summary>
        public static bool FaithSpread => Faiths && LivingWorldMod.Settings.faithSpread;

        /// <summary>Peoples: Biotech is active and the setting is on (the setting is off in a save prepared for removal).</summary>
        public static bool Xenotypes => ModsConfig.BiotechActive && LivingWorldMod.Settings.xenotypes;

        /// <summary>Any gate is on: the dlc timing section and the dlc metrics lines are printed.</summary>
        public static bool Any => Faiths || Xenotypes;
    }
}
