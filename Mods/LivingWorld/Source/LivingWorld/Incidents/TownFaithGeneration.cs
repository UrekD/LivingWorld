using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// People generated for a town carry the town's faiths: a group brought from the town (<see cref="Bridge.Scope"/>) and the defenders of the town's own
    /// map (<see cref="TownMixScope.MapTown"/>). Only faiths the faction holds are drawn, so everything vanilla checks about a pawn's faith stays true.
    /// Ideology only.
    /// </summary>
    [HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), typeof(PawnGenerationRequest))]
    public static class Patch_PawnGenerator_TownFaith
    {
        /// <summary>Requests this patch gave a faith (stats and tests; reset with the world).</summary>
        internal static int Applied;

        private static bool failureLogged;
        // The faction the draw is for (the predicate is made once, so a draw allocates nothing).
        private static Faction drawFor;
        private static readonly Predicate<string> Held = key => Faiths.Resolve(key) is { } ideo && drawFor.ideos.Has(ideo);

        static bool Prepare() => ModsConfig.IdeologyActive;

        [HarmonyPriority(Priority.Low)]
        internal static void Prefix(ref PawnGenerationRequest request)
        {
            if (!Dlc.Faiths) return;
            try
            {
                Faction faction = request.Faction;
                CompSettlementLife town = TownMixScope.For(faction);
                if (town == null || town.faithKeys == null || faction.ideos == null) return;
                PawnKindDef kind = request.KindDef;
                if (kind == null || kind.RaceProps == null || !kind.RaceProps.Humanlike || request.Context != PawnGenerationContext.NonPlayer) return;
                if (request.FixedIdeo != null || request.ForceNoIdeo || kind.preventIdeo || request.AllowedDevelopmentalStages.Newborn() || request.AllowedDevelopmentalStages.Baby()) return;
                drawFor = faction;
                Ideo ideo = Faiths.Resolve(TownMix.Sample(town.faithKeys, town.faithShares, Held));
                drawFor = null;
                if (ideo == null) return;
                request.FixedIdeo = ideo;
                Applied++;
            }
            catch (Exception e)
            {
                // The request was not changed (the faith is the last thing set): the pawn is generated the vanilla way.
                drawFor = null;
                if (failureLogged) return;
                failureLogged = true;
                LWLog.Error($"town faith generation: {e}");
            }
        }
    }
}
