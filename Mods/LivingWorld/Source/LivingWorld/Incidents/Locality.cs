using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld;

/// <summary>One draw over the incident's existing senders. The source town is still chosen by the bridge.</summary>
internal static class Locality
{
    // Neighbours, invitations and requested caravans already name their faction.
    internal static bool OpenChoice(IncidentParms parms, PartyKindDef kind) =>
        parms is { faction: null, forced: false, quest: null, questScriptDef: null } && parms.questTag.NullOrEmpty()
        && !SimClock.InHistory && PartyBudget.CanLaunchPlayer(kind);

    internal static CompSettlementLife Nearest(FactionState state, PlanetTile home, float limit, out float distance)
    {
        distance = float.PositiveInfinity;
        CompSettlementLife nearest = null;
        if (state == null) return null;
        foreach (CompSettlementLife life in state.settlements)
        {
            Settlement town = life.Settlement;
            if (town == null || !town.Tile.Valid || town.Tile.Layer != home.Layer) continue;
            float d = Find.WorldGrid.ApproxDistanceInTiles(town.Tile, home);
            if (d > limit || d >= distance || Sickness.Shut(life) || !WorldParty.Owned(town, state.faction)
                || !Find.WorldReachability.CanReach(town.Tile, home)) continue;
            distance = d;
            nearest = life;
        }
        return nearest;
    }

    // Half the score for having a friendly neighbour, the rest for proximity, a good name there, a live pact and a road from there to the colony.
    internal static double Score(float distance, float range, float fame, bool pact, bool road) =>
        distance > range ? 0 : 0.5 + 0.1 * (1 - distance / range) + 0.2 * Math.Clamp(fame, 0f, 1f) + (pact ? 0.2 : 0) + (road ? 0.2 : 0);

    internal readonly record struct Sender(float Distance, bool Peaceful, int Goodwill, float Fame, bool Pact, bool Road)
    {
        internal bool Qualifies(float range) => Distance <= range && Peaceful && Goodwill >= 0;
        internal double ScoreAt(float range) => Qualifies(range) ? Score(Distance, range, Fame, Pact, Road) : 0;
    }

    /// <summary>A faction by its nearest town; <paramref name="joined"/> says whether that town has a road to the colony.</summary>
    internal static Sender Inspect(Faction f, PlanetTile home, float range, Func<Settlement, bool> joined, bool includeDistant = false)
    {
        FactionState state = LivingWorldComponent.Instance.ExistingStateFor(f);
        CompSettlementLife town = Nearest(state, home, includeDistant ? float.PositiveInfinity : range, out float distance);
        if (town == null || distance > range || f.def.permanentEnemy) return new Sender(distance, false, 0, 0, false, false);
        return new Sender(distance, !f.HostileTo(Faction.OfPlayer) && !Sides.ShutTo(f), f.PlayerGoodwill,
            town.fame, state.tradePactUntil > Find.TickManager.TicksGame, joined(town.Settlement));
    }

    /// <summary>A sender the incident's worker refuses stays in the pool but gets no bonus. Null: the candidates are the worker's own.</summary>
    internal static double ScoreFor(Faction f, Sender sender, float range, Predicate<Faction> accepts) => accepts?.Invoke(f) == false ? 0 : sender.ScoreAt(range);

    internal static bool TryPick(List<Faction> candidates, Map home, IncidentParms parms, ContextKind kind, out Faction faction, Predicate<Faction> accepts = null)
    {
        faction = null;
        if (candidates.Count == 0) return false;
        if (Testing.ReeveCensus.Enabled) accepts = Testing.ReeveCensus.Choosing(candidates.Count, accepts);
        float range = Neighbourhood.RadiusNoStore(home.Tile, Neighbours.Range);
        var scores = new double[candidates.Count];
        var distances = Testing.StorytellerACensus.Enabled ? new float[candidates.Count] : null;
        for (int i = 0; i < candidates.Count; i++)
        {
            Sender sender = Inspect(candidates[i], home.Tile, range, s => Roads.Connected(home, s), includeDistant: distances != null);
            if (distances != null) distances[i] = sender.Distance;
            scores[i] = ScoreFor(candidates[i], sender, range, accepts);
        }

        int index = Draw(scores, Testing.StorytellerACensus.Uniform);
        faction = candidates[index];
        if (distances != null)
            Testing.StorytellerACensus.Picked(parms, kind, faction, range, scores[index], distances, index);
        return true;
    }

    // Convert scores to multiples of the uniform chance, from 0.5 to 1.5. Centering keeps the sum at N, so
    // normalizing cannot push even one local among many distant factions past the probability bound.
    // A road on top of all the rest scores above 1: then that score is the top, and the bound stays.
    // Returns false when all chances are uniform and Draw can use the original integer pick.
    internal static bool ApplyWeights(double[] scores, bool uniform)
    {
        double sum = 0, top = 1;
        bool equal = true;
        foreach (double score in scores)
        {
            sum += score;
            top = Math.Max(top, score);
            if (score != scores[0]) equal = false;
        }
        if (uniform || equal)
        {
            Array.Fill(scores, 1d);
            return false;
        }

        double mean = sum / scores.Length;
        double scale = 0.5 / Math.Max(mean, top - mean);
        for (int i = 0; i < scores.Length; i++)
            scores[i] = 1 + (scores[i] - mean) * scale;
        return true;
    }

    internal static int Draw(double[] scores, bool uniform)
    {
        if (scores.Length == 0) return -1;
        // Match TryRandomElement exactly, including its one Rand call for a singleton.
        if (!ApplyWeights(scores, uniform)) return Rand.Range(0, scores.Length);
        double roll = (double)Rand.Value * scores.Length;
        for (int i = 0; i < scores.Length - 1; i++)
            if ((roll -= scores[i]) < 0) return i;
        return scores.Length - 1;
    }
}
