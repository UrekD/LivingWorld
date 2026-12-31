using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using static System.FormattableString;

namespace LivingWorld.Testing;

/// <summary>
/// Plan reeve-odds: what a player gets from The Reeve at 300 landings, the same as in locality-odds. For four states of a colony there it logs the ties, the
/// connectedness and the traders and visitors expected in a year, beside Cassandra alone and Cassandra with the daily check of <see cref="Neighbours"/>. All of
/// it is computed: nothing is rolled, sent or changed, and a state is a changed copy of the towns' terms.
/// </summary>
internal static class ReeveOdds
{
    private const string Tag = "[LivingWorld:reeve-odds]";
    private const double Epsilon = 1e-3;
    private const int MaxProblems = 10;
    private static readonly string[] States = ["landed", "friend", "connected", "war"];

    internal static void Register() => AutoTest.Checks.Add(Measure);

    private readonly record struct Year(double Traders, double Visitors)
    {
        public override string ToString() => Invariant($"{Traders:F2}+{Visitors:F2}");
    }

    private sealed record Row(string State, int InReach, double Factor, Year Reeve, Year Both);

    private static IEnumerable<string> Measure()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        LivingWorldTuningDef t = Tuning.T;
        if (Neighbourhood.Home is not Map home || comp == null || t == null) return ["reeve-odds: missing surface home, component or tuning"];

        // Permits, renown and the share of friendly factions are the real colony's. Only the place and the ties move.
        float friends = StorytellerUtility.AllyIncidentFraction(fullAlliesOnly: false), renown = Neighbours.Renown(comp);
        if (friends <= 0f || renown <= 0f) return [Invariant($"reeve-odds: nothing to compare (friends={friends:F2} renown={renown:F2})")];
        double traders = CassandraRate(IncidentDefOf.TraderCaravanArrival), visitors = CassandraRate(IncidentDefOf.VisitorGroup);
        var cassandra = new Year(friends * traders, friends * visitors);
        // The daily check also waits three days after each of the storyteller's own groups. Their days are taken as independent.
        float open = (float)Math.Pow(1 - (cassandra.Traders + cassandra.Visitors) / GenDate.DaysPerYear, 3);
        Log.Message(Invariant($"{Tag} home={home.Tile} friends={friends:F2} renown={renown:F2} open days={open:F2} Cassandra/year traders+visitors={cassandra}"));

        var most = new Year(t.reeveCommerceMaxTradersPerYear, t.reeveCommerceMaxVisitorsPerYear);

        var problems = new List<string>();
        var rows = new List<Row>();
        int count = 0;
        foreach (PlanetTile tile in LocalityOdds.Landings().Take(LocalityOdds.SampleSize))
        {
            count++;
            float range = Neighbourhood.RadiusNoStore(tile, Neighbours.Range);
            var towns = new List<Reeve.TownTerms>();
            if (!Reeve.TryGather(comp, tile, home, range, _ => false, towns))
            {
                problems.Add($"reeve-odds: tile={tile} has more towns than The Reeve reads");
                continue;
            }
            List<Reeve.TownTerms> cold = Reeve.ColdTowns(comp, tile, home, range);
            // The first friend is the nearest faction that could be one, also when it is cold today.
            Reeve.TownTerms? nearest = towns.Concat(cold).OrderBy(s => s.Distance).ThenBy(s => s.Town.Settlement.ID)
                .Select(s => (Reeve.TownTerms?)s).FirstOrDefault();
            int inReach = towns.Count + cold.Count;
            var line = new List<string> { Invariant($"{Tag} tile={tile} range={range:F2} towns in reach={inReach} counting now={towns.Count} friend={nearest?.FactionId ?? -1}") };
            foreach (string state in States)
            {
                Reeve.Ties ties = Reeve.Ties.Of(Stage(state, towns, cold, nearest), range, renown);
                double factor = ties.Factor(t);
                var reeve = new Year(Reeve.VisitsPerYear(true, ties, friends, t), Reeve.VisitsPerYear(false, ties, friends, t));
                var (moreTraders, moreVisitors) = Neighbours.PerYear(ties, open);
                var both = new Year(cassandra.Traders + moreTraders, cassandra.Visitors + moreVisitors);
                // A war near by keeps traders away under The Reeve alone, but never Cassandra's own.
                if (problems.Count < MaxProblems && (Under(reeve.Traders, ties.warTowns > 0 ? cassandra.Traders : both.Traders, most.Traders) || Under(reeve.Visitors, both.Visitors, most.Visitors)))
                    problems.Add($"reeve-odds: tile={tile} {state}: The Reeve gives {reeve} a year, Cassandra with neighbours {both}");
                rows.Add(new Row(state, inReach, factor, reeve, both));
                line.Add(Invariant($"{state}: towns={ties.towns} roads={ties.roadTowns} wars={ties.warTowns} links={ties.linkFactions} best={ties.bestScore:F3} sum={ties.scoreSum:F3} factor={factor:F3} reeve={reeve} with neighbours={both}"));
            }
            Log.Message(string.Join(" | ", line));
        }

        if (count != LocalityOdds.SampleSize) problems.Add($"reeve-odds: only {count} valid landings");
        foreach (string state in States)
        {
            Row[] of = rows.Where(r => r.State == state).ToArray();
            Summary(state, "all", of, cassandra);
            Summary(state, "0", of.Where(r => r.InReach == 0).ToArray(), cassandra);
            Summary(state, "1", of.Where(r => r.InReach == 1).ToArray(), cassandra);
            Summary(state, "2-3", of.Where(r => r.InReach is 2 or 3).ToArray(), cassandra);
            Summary(state, "4+", of.Where(r => r.InReach >= 4).ToArray(), cassandra);
        }
        return problems;
    }

    /// <summary>Less than it must be at least, with room left below the ceiling.</summary>
    private static bool Under(double reeve, double both, double ceiling) => reeve < Math.Min(both, ceiling) - Epsilon;

    private static double CassandraRate(IncidentDef incident) => StorytellerDefOf.Cassandra.comps.OfType<StorytellerCompProperties_FactionInteraction>()
        .Single(c => c.incident == incident).baseIncidentsPerYear;

    /// <summary>The towns that count in a state of the colony, each with its terms there.</summary>
    private static List<Reeve.TownTerms> Stage(string state, List<Reeve.TownTerms> towns, List<Reeve.TownTerms> cold, Reeve.TownTerms? nearest)
    {
        // Just landed: today's goodwill, no name and no pact yet.
        List<Reeve.TownTerms> landed = towns.Select(s => s with { Fame = 0f, Pact = false }).ToList();
        if (state == "landed" || nearest is not { } first) return landed;
        landed.AddRange(cold.Where(s => s.FactionId == first.FactionId));
        return landed.Select(s => s.FactionId != first.FactionId ? s
            : state == "friend" ? s with { Goodwill = 40, Fame = 0.3f, Pact = false }
            : s with { Goodwill = 60, Fame = 0.5f, Pact = true, Road = s.Town == first.Town, War = s.War || state == "war" }).ToList();
    }

    private static void Summary(string state, string group, Row[] rows, Year cassandra)
    {
        string header = $"{Tag} summary {state} towns in reach={group} n={rows.Length}";
        if (rows.Length == 0) { Log.Message(header); return; }

        string Quartiles(Func<Row, double> metric) => LocalityOdds.QuartilesOf(rows.Select(metric));
        string Mean(Func<Row, Year> metric) => new Year(rows.Average(r => metric(r).Traders), rows.Average(r => metric(r).Visitors)).ToString();
        Log.Message($"{header} q1/median/q3 factor={Quartiles(r => r.Factor)} traders={Quartiles(r => r.Reeve.Traders)} (with neighbours {Quartiles(r => r.Both.Traders)}) " +
            $"visitors={Quartiles(r => r.Reeve.Visitors)} (with neighbours {Quartiles(r => r.Both.Visitors)}) " +
            $"mean traders+visitors: Cassandra={cassandra} with neighbours={Mean(r => r.Both)} The Reeve={Mean(r => r.Reeve)}");
    }
}
