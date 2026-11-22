using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Whose people are being generated: the town a group of pawns comes from, so that a generation hook can give them the town's faiths (and, later, peoples)
    /// instead of the faction's. A group on the colony's map is tied to its home town by <see cref="Bridge.Scope"/> (the origin of the deferred incident); a
    /// town's own map is generated with <see cref="MapTown"/> set (<see cref="Patch_GenStep_Settlement_ScatterAt"/>). Neither is saved. Scaffolding shared by
    /// the faith and the xenotype parts; it reads nothing of either.
    /// </summary>
    internal static class TownMixScope
    {
        /// <summary>Set while a town's own map is generated (whatever the town maps setting says); cleared when generation ends, also when it throws.</summary>
        internal static CompSettlementLife MapTown;

        // The town of the scope's origin, worked out once per scope (the same instance is the same group's context).
        private static IncidentContext cachedContext;
        private static CompSettlementLife cachedTown;

        /// <summary>
        /// The town whose people are being generated for faction <paramref name="f"/>, or null: the origin of <see cref="Bridge.Scope"/> first, else
        /// <see cref="MapTown"/>. Only an active town that <paramref name="f"/> owns counts (the generation may be for another faction's pawns, or the town
        /// may have changed hands). One null check when no scope is set.
        /// </summary>
        internal static CompSettlementLife For(Faction f)
        {
            IncidentContext ctx = Bridge.Scope;
            if (ctx == null && MapTown == null) return null;
            CompSettlementLife town = null;
            if (ctx != null)
            {
                if (!ReferenceEquals(ctx, cachedContext))
                {
                    cachedContext = ctx;
                    cachedTown = (LivingWorldComponent.WorldObjectById(ctx.originId) as Settlement)?.GetComponent<CompSettlementLife>();
                }
                town = cachedTown;
            }
            town ??= MapTown;
            return f != null && town != null && town.Active && town.Settlement.Faction == f ? town : null;
        }

        /// <summary>A new world: no scope from the previous one survives.</summary>
        internal static void ResetStatics()
        {
            MapTown = null;
            cachedContext = null;
            cachedTown = null;
        }
    }
}
