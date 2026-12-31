using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using static System.FormattableString;

namespace LivingWorld.Testing;

/// <summary>Plan locality-odds measures the choice of sender, conditional on an open incident.</summary>
internal static class LocalityOdds
{
    internal const int SampleSize = 300;
    private const int Seed = 1901;
    private const string Tag = "[LivingWorld:locality-odds]";
    private const double Epsilon = 1e-10;

    internal static void Register() => AutoTest.Checks.Add(Measure);

    // Partial shuffle without replacement, over the whole surface including islands.
    internal static IEnumerable<PlanetTile> Landings()
    {
        var random = new System.Random(Seed);
        PlanetLayer surface = Find.WorldGrid.Surface;
        int[] ids = Enumerable.Range(0, surface.TilesCount).ToArray();
        for (int left = ids.Length; left > 0; left--)
        {
            int index = random.Next(left);
            var tile = new PlanetTile(ids[index], surface);
            ids[index] = ids[left - 1];
            if (!tile.Tile.WaterCovered && TileFinder.IsValidTileForNewSettlement(tile)) yield return tile;
        }
    }

    private sealed record Pool(string Kind, List<Faction> Candidates, double BaseRate, double Rate);

    private static Pool Cassandra(string kind, IncidentDef incident, List<Faction> candidates)
    {
        var comp = StorytellerDefOf.Cassandra.comps.OfType<StorytellerCompProperties_FactionInteraction>()
            .Single(c => c.incident == incident);
        double fraction = Math.Clamp(StorytellerUtility.AllyIncidentFraction(comp.fullAlliesOnly), 0f, 1f);
        return new Pool(kind, candidates, comp.baseIncidentsPerYear, comp.baseIncidentsPerYear * fraction);
    }

    private readonly record struct Odds(double Off, double On)
    {
        public static Odds operator +(Odds a, Odds b) => new(a.Off + b.Off, a.On + b.On);
        public static Odds operator *(Odds odds, double scale) => new(odds.Off * scale, odds.On * scale);
        public override string ToString() => Invariant($"{Off:F5}->{On:F5}");
    }

    private sealed record Row(string Kind, string Scenario, int Neighbours, Odds Share, Odds Best, Odds BaseYear, Odds Year);

    private static IEnumerable<string> Measure()
    {
        if (Neighbourhood.Home is not Map home) return ["locality-odds: missing surface home"];
        if (IncidentDefOf.TraderCaravanArrival.Worker is not IncidentWorker_TraderCaravanArrival_LW worker)
            return ["locality-odds: missing trader worker"];

        // Keep the real colony's temperature, permits and other map conditions fixed. Only locality moves.
        var visitors = Cassandra("visitors", IncidentDefOf.VisitorGroup, Bridge.VisitorCandidates());
        var traders = Cassandra("traders", IncidentDefOf.TraderCaravanArrival, worker.TraderCandidates(new IncidentParms { target = home }));
        if (visitors.Candidates.Count == 0 || traders.Candidates.Count == 0)
            return [$"locality-odds: empty pool visitors={visitors.Candidates.Count} traders={traders.Candidates.Count}"];
        var both = new Pool("combined", visitors.Candidates.Union(traders.Candidates).ToList(),
            visitors.BaseRate + traders.BaseRate, visitors.Rate + traders.Rate);
        if (both.Rate <= 0) return ["locality-odds: no Cassandra faction interactions"];

        var problems = new List<string>();
        var rows = new List<Row>();
        Log.Message(Invariant($"{Tag} seed={Seed} home={home.Tile} Cassandra base/year visitors={visitors.BaseRate} traders={traders.BaseRate} adjusted/year visitors={visitors.Rate:F4} traders={traders.Rate:F4}"));
        int count = 0;
        foreach (PlanetTile tile in Landings().Take(SampleSize))
        {
            count++;
            float range = Neighbourhood.RadiusNoStore(tile, Neighbours.Range);
            var senders = both.Candidates.ToDictionary(f => f, f => Locality.Inspect(f, tile, range, _ => false));
            // One pact and one road per landing, even when the candidate lists differ. Change only the value copy.
            Faction nearest = both.Candidates.Where(f => senders[f].Qualifies(range))
                .OrderBy(f => senders[f].Distance).ThenBy(f => f.loadID).FirstOrDefault();
            var line = new List<string> { Invariant($"{Tag} tile={tile} range={range:F2} pactFaction={nearest?.loadID ?? -1}") };
            foreach (string scenario in new[] { "current", "earned", "joined" })
            {
                if (scenario == "earned" && nearest != null)
                    senders[nearest] = senders[nearest] with { Goodwill = 50, Fame = 0.5f, Pact = true };
                if (scenario == "joined" && nearest != null) senders[nearest] = senders[nearest] with { Road = true };

                var visit = Chances(visitors, senders, range);
                var trade = Chances(traders, senders, range);
                // Combine by incident frequency. A faction in both pools counts as one neighbour.
                var combined = both.Candidates.ToDictionary(f => f, f =>
                    (visit.GetValueOrDefault(f) * visitors.Rate + trade.GetValueOrDefault(f) * traders.Rate) * (1 / both.Rate));
                line.Add(scenario);
                Record(visitors, visit);
                Record(traders, trade);
                Record(both, combined);

                void Record(Pool pool, Dictionary<Faction, Odds> chances)
                {
                    bool none = !pool.Candidates.Any(f => senders[f].Qualifies(range));
                    Check(chances, none, $"locality-odds: tile={tile} {pool.Kind} {scenario}", problems);

                    // Geography includes a non-hostile sender with negative goodwill, even though its score is zero.
                    Odds share = default, best = default;
                    int neighbours = 0;
                    foreach (var (f, odds) in chances)
                    {
                        if (senders[f].Distance > range) continue;
                        neighbours++;
                        share += odds;
                        if (odds.On > best.On) best = odds;
                    }
                    var row = new Row(pool.Kind, scenario, neighbours, share, best, share * pool.BaseRate, share * pool.Rate);
                    rows.Add(row);
                    line.Add($"{pool.Kind} candidates={chances.Count} neighbours={neighbours} share={share} best={best} year={row.Year}");
                }
            }
            Log.Message(string.Join(" ", line));
        }

        if (count != SampleSize) problems.Add($"locality-odds: only {count} valid landings");
        foreach (var group in rows.GroupBy(r => (r.Kind, r.Scenario)))
        {
            Summary(group.Key.Kind, group.Key.Scenario, "all", group.ToArray());
            Summary(group.Key.Kind, group.Key.Scenario, "0", group.Where(r => r.Neighbours == 0).ToArray());
            Summary(group.Key.Kind, group.Key.Scenario, "1", group.Where(r => r.Neighbours == 1).ToArray());
            Summary(group.Key.Kind, group.Key.Scenario, "2-3", group.Where(r => r.Neighbours is 2 or 3).ToArray());
            Summary(group.Key.Kind, group.Key.Scenario, "4+", group.Where(r => r.Neighbours >= 4).ToArray());
        }
        return problems;
    }

    private static Dictionary<Faction, Odds> Chances(Pool pool, Dictionary<Faction, Locality.Sender> senders, float range)
    {
        double[] weights = pool.Candidates.Select(f => senders[f].ScoreAt(range)).ToArray();
        Locality.ApplyWeights(weights, uniform: false);
        var chances = new Dictionary<Faction, Odds>();
        for (int i = 0; i < weights.Length; i++)
            chances.Add(pool.Candidates[i], new Odds(1d / weights.Length, weights[i] / weights.Length));
        return chances;
    }

    private static void Check(Dictionary<Faction, Odds> chances, bool none, string context, List<string> problems)
    {
        Odds sum = default;
        foreach (var (f, odds) in chances)
        {
            if (!(odds.On >= 0.5 * odds.Off - Epsilon && odds.On <= 1.5 * odds.Off + Epsilon)
                || none && odds.On != odds.Off)
                problems.Add($"{context} invalid chance faction={f.loadID} odds={odds} noNeighbour={none}");
            sum += odds;
        }
        if (!(Math.Abs(sum.Off - 1) <= Epsilon && Math.Abs(sum.On - 1) <= Epsilon))
            problems.Add($"{context} sum={sum}");
    }

    private static void Summary(string kind, string scenario, string group, Row[] rows)
    {
        string header = $"{Tag} summary {kind} {scenario} neighbours={group} n={rows.Length}";
        if (rows.Length == 0) { Log.Message(header); return; }

        string Quartiles(Func<Row, Odds> metric)
        {
            var values = rows.Select(metric).ToArray();
            return $"{QuartilesOf(values.Select(v => v.Off))}->{QuartilesOf(values.Select(v => v.On))}";
        }

        var meanYear = new Odds(rows.Average(r => r.Year.Off), rows.Average(r => r.Year.On));
        Log.Message($"{header} q1/median/q3 share={Quartiles(r => r.Share)} best={Quartiles(r => r.Best)} " +
            $"baseYear={Quartiles(r => r.BaseYear)} year={Quartiles(r => r.Year)} meanYear={meanYear}");
    }

    internal static string QuartilesOf(IEnumerable<double> values)
    {
        double[] sorted = values.OrderBy(x => x).ToArray();
        double At(double p)
        {
            double index = (sorted.Length - 1) * p;
            int lo = (int)index;
            return sorted[lo] + (sorted[(int)Math.Ceiling(index)] - sorted[lo]) * (index - lo);
        }
        return Invariant($"{At(0.25):F5}/{At(0.5):F5}/{At(0.75):F5}");
    }
}
