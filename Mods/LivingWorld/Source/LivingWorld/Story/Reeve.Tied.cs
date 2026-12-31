using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Whom an added visit comes from. Cassandra's own dates draw their sender like everybody's; what the ties add is sent by the best tied town, and the letter says which of its
    /// ties decided that. A tie is what the player made: a road, a trade pact, a good name in the town. With no tied town the sender is drawn as ever and the letter is the game's.
    /// </summary>
    public static partial class Reeve
    {
        [Flags]
        internal enum Tie { None = 0, Road = 1, Pact = 2, Name = 4 }

        private static readonly Tie[] AllTies = { Tie.Road, Tie.Pact, Tie.Name };

        /// <summary>What an added visit remembers from its date to its arrival: the town it was given to, and why.</summary>
        private sealed class AddedVisit
        {
            internal int townId = -1;
            internal Tie why;
        }

        /// <summary>By the request itself, which the party on the road carries. Not saved: after a load on the way the letter is the game's own. The forecast asks for dates too, and what
        /// it asked for goes with its request.</summary>
        private static readonly ConditionalWeakTable<IncidentParms, AddedVisit> addedVisits = new ConditionalWeakTable<IncidentParms, AddedVisit>();

        /// <summary>The ties brought this visit, not one of Cassandra's dates.</summary>
        internal static void MarkAdded(IncidentParms parms) => addedVisits.GetOrCreateValue(parms);

        /// <summary>The ties of a town that the player made. A name counts from where the game shows it (<see cref="Fame.Shown"/>).</summary>
        internal static Tie TiesOf(TownTerms town) => (town.Road ? Tie.Road : Tie.None) | (town.Pact ? Tie.Pact : Tie.None) | (town.Fame >= Fame.ShownFrom ? Tie.Name : Tie.None);

        /// <summary>
        /// The tied town with the best score, by its place in the list; -1 when none is tied. <paramref name="why"/> names the ties that decided it: without one of them the visit would have
        /// gone to another town, or to none. Where no single one did, all of them did it together. Of <paramref name="traders"/> a town at war sends fewer, so another may come first.
        /// </summary>
        internal static int BestTied(List<TownTerms> towns, float range, bool traders, out Tie why)
        {
            why = Tie.None;
            int best = BestTied(towns, range, traders);
            if (best < 0) return best;
            TownTerms town = towns[best];
            Tie has = TiesOf(town);
            foreach (Tie tie in AllTies)
            {
                if ((has & tie) == 0) continue;
                var without = new List<TownTerms>(towns)
                {
                    [best] = tie switch
                    {
                        Tie.Road => town with { Road = false },
                        Tie.Pact => town with { Pact = false },
                        _ => town with { Fame = 0f }
                    }
                };
                if (BestTied(without, range, traders) != best) why |= tie;
            }
            if (why == Tie.None) why = has;
            return best;
        }

        private static int BestTied(List<TownTerms> towns, float range, bool traders)
        {
            int best = -1;
            float bestScore = -1f;
            for (int i = 0; i < towns.Count; i++)
            {
                if (TiesOf(towns[i]) == Tie.None) continue;
                float score = traders ? towns[i].TradeScore(range) : towns[i].Score(range);
                if (score <= bestScore) continue;
                bestScore = score;
                best = i;
            }
            return best;
        }

        /// <summary>The town an added visit sets out from, null for every other visit and without a tied town that can send it (<paramref name="sends"/>). No RNG.</summary>
        internal static Settlement TiedTown(IncidentParms parms, Map home, bool traders, Predicate<Settlement> sends)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!addedVisits.TryGetValue(parms, out AddedVisit visit) || !OwnsCommerce(comp) || !Neighbourhood.OnSurface(home)) return null;
            float range = Neighbourhood.RadiusNoStore(home.Tile, Neighbours.Range);
            var towns = new List<TownTerms>();
            if (!TryGather(comp, home.Tile, home, range, s => Roads.Connected(home, s), towns)) return null;
            towns.RemoveAll(s => TiesOf(s) == Tie.None || !WorldParty.Owned(s.Town.Settlement, s.Town.Settlement.Faction)
                || !Find.WorldReachability.CanReach(s.Town.Settlement.Tile, home.Tile) || !sends(s.Town.Settlement));
            int best = BestTied(towns, range, traders, out Tie why);
            if (best < 0) return null;
            Settlement town = towns[best].Town.Settlement;
            (visit.townId, visit.why) = (town.ID, why);
            return town;
        }

        /// <summary>The line for the letter of a group that walked here from <paramref name="originId"/>; null unless its ties chose that very town.</summary>
        internal static string SentBecause(IncidentParms parms, int originId, string town)
        {
            if (originId < 0 || town.NullOrEmpty() || !addedVisits.TryGetValue(parms, out AddedVisit visit) || visit.townId != originId) return null;
            var reasons = new List<string>();
            foreach (Tie tie in AllTies)
                if ((visit.why & tie) != 0) reasons.Add(("LW_Reeve_Sent_" + tie).Translate().Resolve());
            return "LW_Reeve_Sent".Translate(town.Named("TOWN"), reasons.ToCommaList(useAnd: true).Named("REASONS")).Resolve();
        }
    }
}
