using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public partial class Page_Region
    {
        /// <summary>Counting the ties asks every town in the world: not at every rebuild of the page.</summary>
        private const float ReeveSeconds = 2f;
        private const int MaxReeveHelps = 3;

        private ChronicleLog reeveLog;
        private float reeveAt;
        internal readonly List<string> reeveLines = new List<string>();

        /// <summary>Only under The Reeve: how well the colony is tied to its neighbours, what that makes of the trade, and what would improve it. Empty under every other
        /// storyteller. No RNG and nothing written.</summary>
        internal void RefreshReeve(ChronicleLog log, float realNow)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Neighbourhood.Home;
            if (comp == null || home == null || Tuning.T == null || !Reeve.Is(Find.Storyteller?.def))
            {
                reeveLog = null;
                reeveLines.Clear();
                return;
            }
            if (reeveLog == log && realNow - reeveAt < ReeveSeconds) return;
            reeveLog = log;
            reeveAt = realNow;
            reeveLines.Clear();
            ReeveLines(comp, home, Tuning.T, reeveLines);
        }

        /// <summary>The lines, from the ties as they are now. The storyteller goes by those it counted today (<see cref="Reeve.TiesOfDay"/>), so the page gives a forecast from the next
        /// day on and says so. It must not count them for the storyteller: then looking at the page would change who comes today.</summary>
        internal static void ReeveLines(LivingWorldComponent comp, Map home, LivingWorldTuningDef t, List<string> lines)
        {
            if (!Reeve.OwnsCommerce(comp))
            {
                lines.Add("LW_Reeve_Off".Translate(StorytellerDefOf.Cassandra.LabelCap).Resolve());
                return;
            }
            float range = Neighbourhood.RadiusNoStore(home.Tile, Neighbours.Range);
            var towns = new List<Reeve.TownTerms>();
            Reeve.Ties ties = Reeve.GatherTies(comp, home, range, towns, out bool overflow);
            float factor = ties.Factor(t);
            // The game thins every storyteller's traders and visitors while few factions are friendly.
            float friends = Mathf.Max(0f, StorytellerUtility.AllyIncidentFraction(fullAlliesOnly: false));
            lines.Add("LW_Reeve_Page".Translate(home.Parent?.LabelCap ?? "?", LevelKey(factor).Translate(),
                PerYear(true, ties, friends, t), PerYear(false, ties, friends, t)).Resolve());
            if (overflow)
            {
                // Nothing would help: the ties are not read at all.
                lines.Add("LW_Reeve_TooMany".Translate(StorytellerDefOf.Cassandra.LabelCap).Resolve());
                return;
            }
            if (ties.towns == 0) lines.Add("LW_Reeve_NoTowns".Translate().Resolve());
            else lines.Add("LW_Reeve_Ties".Translate(ties.towns, ties.roadTowns, Pacts(towns)).Resolve());
            if (ties.warTowns > 0) WarLine(comp, home, range, towns, ties, friends, t, lines);
            if (factor >= 1f) return;
            List<Reeve.TownTerms> cold = Reeve.ColdTowns(comp, home.Tile, home, range);
            if (!towns.Exists(Friend))
            {
                (StepKind kind, Reeve.TownTerms town, float gain) = FirstStep(towns, cold, range, Neighbours.Renown(comp), friends, s => Reeve.FriendsIf(s.Town.Settlement.Faction), Roads.Active,
                    s => comp.contexts.Exists(c => c?.kind == ContextKind.Visit && c.originId == s.Town.Settlement.ID && c.lordRef?.Map == home), t);
                if (kind != StepKind.None)
                {
                    lines.Add(("LW_Reeve_First_" + kind).Translate(town.Town.Settlement.LabelCap, town.Town.Settlement.Faction.Name,
                        gain.ToString("0.#"), StepGoodwill, town.Goodwill).Resolve());
                    return;
                }
            }
            List<string> helps = Helps(comp, towns, cold);
            if (helps.Count > 0) lines.Add("LW_Reeve_Helps".Translate(string.Join(", ", helps)).Resolve());
        }

        /// <summary>The wars that keep traders away, each with both its sides, and how many: the same towns at peace against what comes now. Nothing for less than half a caravan a year.</summary>
        private static void WarLine(LivingWorldComponent comp, Map home, float range, List<Reeve.TownTerms> towns, Reeve.Ties ties, float friends, LivingWorldTuningDef t, List<string> lines)
        {
            Reeve.Ties peace = Reeve.Ties.Of(towns.ConvertAll(s => s with { War = false }), range, ties.renown);
            float lost = Reeve.VisitsPerYear(true, peace, friends, t) - Reeve.VisitsPerYear(true, ties, friends, t);
            if (lost < ShownWarLoss || !Reeve.TryReach(comp, home.Tile, range, out List<CompSettlementLife> reach)) return;
            IEnumerable<string> wars = Reeve.WarsInReach(comp.wars, reach).Where(w => towns.Exists(s => w.Involves(s.FactionId)))
                .Select(w => "LW_Reeve_War_Between".Translate(w.nameA, w.nameB).Resolve());
            lines.Add("LW_Reeve_War".Translate(lost.ToString("0.#"), string.Join(", ", wars)).Resolve());
        }

        /// <summary>With one decimal: a gift or a road often adds less than one visit a year, and that must show.</summary>
        private static string PerYear(bool traders, Reeve.Ties ties, float friends, LivingWorldTuningDef t) =>
            Reeve.VisitsPerYear(traders, ties, friends, t).ToString("0.#");

        internal static string LevelKey(float factor) => factor <= 0f ? "LW_Reeve_Level_None"
            : factor < 0.34f ? "LW_Reeve_Level_Loose"
            : factor < 0.67f ? "LW_Reeve_Level_Fair"
            : factor < 1f ? "LW_Reeve_Level_Well"
            : "LW_Reeve_Level_Full";

        private static int Pacts(List<Reeve.TownTerms> towns)
        {
            var seen = new HashSet<int>();
            foreach (Reeve.TownTerms town in towns)
                if (town.Pact) seen.Add(town.FactionId);
            return seen.Count;
        }

        /// <summary>What the player can do to raise the number, the nearest town of each kind, the heaviest term first. Only what the formula really reads.</summary>
        private static List<string> Helps(LivingWorldComponent comp, List<Reeve.TownTerms> towns, List<Reeve.TownTerms> cold)
        {
            var helps = new List<string>();
            CompSettlementLife roadless = Roads.Active ? Nearest(towns, town => !town.Road) : null;
            if (roadless != null) helps.Add("LW_Reeve_Help_Road".Translate(roadless.Settlement.LabelCap).Resolve());
            CompSettlementLife pact = Nearest(towns, town => !town.Pact
                && comp.ExistingStateFor(town.Town.Settlement.Faction)?.goal == RulerGoalKind.Prosper);
            if (pact != null) helps.Add("LW_Reeve_Help_Pact".Translate(pact.Settlement.Faction.Name).Resolve());
            CompSettlementLife thaw = Nearest(cold, _ => true);
            if (thaw != null) helps.Add("LW_Reeve_Help_Relations".Translate(thaw.Settlement.Faction.Name).Resolve());
            if (helps.Count > MaxReeveHelps) helps.RemoveRange(MaxReeveHelps, helps.Count - MaxReeveHelps);
            return helps;
        }

        // ---- The first step ----------------------------------------------------------------------

        /// <summary>What a colony without a friend can do soon. The names end the keys LW_Reeve_First_*.</summary>
        internal enum StepKind { None, Gift, Guests, Road, Thaw }

        /// <summary>The gift weighed as a step, and what guests who were well looked after are worth at least.</summary>
        private const int StepGoodwill = 10, GuestGoodwill = 4;
        /// <summary>A road that a first caravan can build soon.</summary>
        private const float StepRoadTiles = 4f;
        /// <summary>The least the page can show, with one decimal. What brings less is no step.</summary>
        private const float ShownGain = 0.05f;
        /// <summary>The caravans a year from which the page names a war.</summary>
        private const float ShownWarLoss = 0.5f;

        /// <summary>A town with a tie of its own; with one, the page names all that would help.</summary>
        private static bool Friend(Reeve.TownTerms town) => town.Goodwill >= 40 || town.Pact || town.Road;

        /// <summary>
        /// The one thing that brings the most visits soon, from the terms of the rate itself: each step is tried on a copy of the towns. A gift reaches all towns of
        /// a faction, guests (<paramref name="guests"/>: a group of that town is here now) carry their praise home, a road counts only where it is short. A faction
        /// that is only cold (<paramref name="cold"/>) starts to count at goodwill 0. It is a first step when one gift is enough, or when no other is left.
        /// An enemy less also raises the game's own share of friendly factions, from <paramref name="friends"/> to <paramref name="thawedFriends"/>: with enemies only nobody
        /// comes at all, and the first peace brings Cassandra's visits back too.
        /// </summary>
        internal static (StepKind Kind, Reeve.TownTerms Town, float Gain) FirstStep(List<Reeve.TownTerms> towns, List<Reeve.TownTerms> cold, float range, float renown,
            float friends, System.Func<Reeve.TownTerms, float> thawedFriends, bool roads, System.Predicate<Reeve.TownTerms> guests, LivingWorldTuningDef t)
        {
            float Visits(IEnumerable<Reeve.TownTerms> of, float share)
            {
                Reeve.Ties ties = Reeve.Ties.Of(new List<Reeve.TownTerms>(of), range, renown);
                return Reeve.VisitsPerYear(true, ties, share, t) + Reeve.VisitsPerYear(false, ties, share, t);
            }
            float now = Visits(towns, friends);
            (StepKind Kind, Reeve.TownTerms Town, float Gain) best = default;
            void Try(StepKind kind, Reeve.TownTerms town, IEnumerable<Reeve.TownTerms> then, float share)
            {
                float gain = Visits(then, share) - now;
                if (gain >= ShownGain && gain > best.Gain) best = (kind, town, gain);
            }

            foreach (Reeve.TownTerms town in towns.OrderBy(s => s.Distance))
            {
                bool Same(Reeve.TownTerms s) => s.FactionId == town.FactionId;
                Try(StepKind.Gift, town, towns.Select(s => Same(s) ? s with { Goodwill = Mathf.Min(100, s.Goodwill + StepGoodwill) } : s), friends);
                // The praise is worth as much in the town's fame as in Fame.Notify_VisitEnded.
                if (guests(town)) Try(StepKind.Guests, town, towns.Select(s => !Same(s) ? s
                    : s with { Goodwill = Mathf.Min(100, s.Goodwill + GuestGoodwill), Fame = s == town ? Mathf.Min(1f, s.Fame + GuestGoodwill / 60f) : s.Fame }), friends);
                if (roads && !town.Road && town.Distance <= StepRoadTiles) Try(StepKind.Road, town, towns.Select(s => s == town ? s with { Road = true } : s), friends);
            }
            foreach (Reeve.TownTerms town in cold.OrderBy(s => s.Distance))
                if (town.Goodwill + StepGoodwill >= 0) Try(StepKind.Thaw, town, Thawed(town), thawedFriends(town));
            if (best.Kind != StepKind.None || cold.Count == 0) return best;
            Reeve.TownTerms warmest = cold.OrderByDescending(s => s.Goodwill).ThenBy(s => s.Distance).First();
            Try(StepKind.Thaw, warmest, Thawed(warmest), thawedFriends(warmest));
            return best;

            IEnumerable<Reeve.TownTerms> Thawed(Reeve.TownTerms town) =>
                towns.Concat(cold.Where(s => s.FactionId == town.FactionId).Select(s => s with { Goodwill = 0 }));
        }

        private static CompSettlementLife Nearest(List<Reeve.TownTerms> towns, System.Predicate<Reeve.TownTerms> wanted)
        {
            CompSettlementLife best = null;
            float bestD = float.MaxValue;
            foreach (Reeve.TownTerms town in towns)
            {
                if (town.Distance >= bestD || !wanted(town)) continue;
                bestD = town.Distance;
                best = town.Town;
            }
            return best;
        }

        private float ReeveHeight(float width)
        {
            float height = 0f;
            foreach (string line in reeveLines) height += Text.CalcHeight(line, width - 8f) + 4f;
            return height;
        }

        private void DrawReeve(ref float y, float width)
        {
            foreach (string line in reeveLines)
            {
                float height = Text.CalcHeight(line, width - 8f);
                Widgets.Label(new Rect(8f, y, width - 8f, height), line);
                y += height + 4f;
            }
        }
    }
}
