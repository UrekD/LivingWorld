using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

/// <summary>End-of-run checks for arrivals and normal. Leave the live random stream untouched.</summary>
internal static class LocalityChecks
{
    internal static void Register() => AutoTest.Checks.Add(Checks);

    private static IEnumerable<string> Checks()
    {
        var problems = new List<string>();
        Rand.PushState(1901);
        try
        {
            double far = Locality.Score(21, 20, 1, true, true);
            double near = Locality.Score(10, 20, 0, false, false);
            double famous = Locality.Score(10, 20, 1, false, false);
            double pact = Locality.Score(10, 20, 0, true, false);
            double road = Locality.Score(10, 20, 0, false, true);
            double roadless = Locality.Score(0, 20, 1, true, false);
            double best = Locality.Score(0, 20, 1, true, true);
            if (far != 0 || near <= far || famous <= near || pact <= near || road <= near || roadless <= Math.Max(famous, pact) || best <= roadless)
                problems.Add("locality: reach, fame, pact or road did not affect the score as expected");

            CheckDraw([], true, problems);
            CheckDraw([best], true, problems);
            CheckDraw([far, far, far], true, problems);
            CheckDraw([near, near], true, problems);
            CheckDraw([far, near, famous, pact, road, roadless, best], false, problems);
            // Without a road the odds are those of 0.19: the best score is 1 at most.
            CheckDraw([far, near, famous, pact, roadless], false, problems);
            // Raw weights clipped before normalization fail on these two lopsided pools.
            CheckDraw([best, .. Enumerable.Repeat(far, 15)], false, problems);
            CheckDraw([far, .. Enumerable.Repeat(best, 15)], false, problems);
            CheckDraw([best, far], true, problems, uniform: true);

            if (Neighbourhood.Home is Map home) CheckWorld(home, problems);
            else problems.Add("locality: missing surface home");
        }
        finally { Rand.PopState(); }
        Log.Message($"[LivingWorld:test] locality: draw and sender checks, {problems.Count} problems");
        return problems;
    }

    private static void CheckDraw(double[] scores, bool unchanged, List<string> problems, bool uniform = false)
    {
        int[] pool = Enumerable.Range(0, scores.Length).ToArray();
        var seen = new HashSet<int>();
        for (int seed = 0; seed < 512; seed++)
        {
            Rand.Seed = seed;
            if (!pool.TryRandomElement(out int old)) old = -1;
            int next = Rand.Int;
            Rand.Seed = seed;
            double[] weights = (double[])scores.Clone();
            int pick = Locality.Draw(weights, uniform);
            if (Rand.Int != next || unchanged && pick != old || (pool.Length == 0 ? pick != -1 : !pool.Contains(pick)))
            {
                problems.Add($"locality: wrong pick or Rand count for {pool.Length} candidates, seed {seed}");
                return;
            }
            if (pick >= 0) seen.Add(pick);
            if (seed != 0 || pool.Length == 0) continue;
            double mean = weights.Average();
            if (weights.Any(w => !(w / mean >= 0.5 - 1e-10 && w / mean <= 1.5 + 1e-10))
                || unchanged && weights.Any(w => w != 1)
                || !unchanged && weights[Array.IndexOf(scores, scores.Max())] <= weights[Array.IndexOf(scores, scores.Min())])
                problems.Add($"locality: wrong normalized probabilities for {pool.Length} candidates");
        }
        if (seen.Count != pool.Length) problems.Add($"locality: only {seen.Count} of {pool.Length} senders were drawn");
    }

    private static void CheckWorld(Map home, List<string> problems)
    {
        var parms = new IncidentParms { target = home };
        var comp = LivingWorldComponent.Instance;
        var visitors = Bridge.VisitorCandidates();
        if (visitors.Any(f => !Bridge.CanSendVisitors(f) || f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy
            || !(comp.ExistingStateFor(f)?.settlements.Count > 0)))
            problems.Add("locality: ineligible visitor faction");
        CheckPool(visitors, home, parms, ContextKind.Visit, problems, f => Bridge.WorkerAccepts(IncidentDefOf.VisitorGroup, f, parms));
        if (IncidentDefOf.VisitorGroup.Worker is IncidentWorker_VisitorGroup_LW) CheckRefused(visitors, home, parms, problems);
        CheckTowns(home, problems);

        if (IncidentDefOf.TraderCaravanArrival.Worker is IncidentWorker_TraderCaravanArrival_LW worker)
        {
            var traders = worker.TraderCandidates(parms);
            var expected = Find.FactionManager.AllFactions.Where(f => worker.FactionCanBeGroupSource(f, parms)).ToList();
            if (expected.Count == 0)
                expected.AddRange(Find.FactionManager.AllFactions.Where(f => worker.FactionCanBeGroupSource(f, parms, desperate: true)));
            if (!traders.SequenceEqual(expected)) problems.Add("locality: trader candidates differ from the worker's legal pool");
            CheckPool(traders, home, parms, ContextKind.Trade, problems);
        }
        if (Locality.OpenChoice(new IncidentParms { target = home, faction = Faction.OfPlayer }, LWPartyDefOf.LW_Visitors)
            || Locality.OpenChoice(new IncidentParms { target = home, forced = true }, LWPartyDefOf.LW_Merchants)
            || Locality.OpenChoice(new IncidentParms { target = home, questTag = "quest" }, LWPartyDefOf.LW_Merchants))
            problems.Add("locality: attempted to redraw an assigned, forced or quest sender");
    }

    /// <summary>A sender the visitor worker refuses keeps its place in the pool and loses only the bonus.</summary>
    private static void CheckRefused(List<Faction> pool, Map home, IncidentParms parms, List<string> problems)
    {
        // Any distance counts here: a test world need not have a friendly town in the neighbourhood.
        double[] Scores() => pool.Select(f => Locality.ScoreFor(f, Locality.Inspect(f, home.Tile, float.MaxValue, s => Roads.Connected(home, s)), float.MaxValue,
            x => Bridge.WorkerAccepts(IncidentDefOf.VisitorGroup, x, parms))).ToArray();
        double[] before = Scores();
        int at = Array.FindIndex(before, s => s > 0);
        if (at < 0) Log.Message("[LivingWorld:test] locality: no visitor faction with a bonus, a refused sender is not checked");
        else
        {
            FactionDef def = pool[at].def;
            FloatRange allowed = def.allowedArrivalTemperatureRange;
            try
            {
                def.allowedArrivalTemperatureRange = new FloatRange(998f, 999f);
                double[] after = Scores();
                if (!Bridge.VisitorCandidates().SequenceEqual(pool)) problems.Add("locality: the temperature changed the visitor pool");
                for (int i = 0; i < pool.Count; i++)
                    if (after[i] != (pool[i].def == def ? 0 : before[i]))
                        problems.Add($"locality: with {def.defName} kept away by the temperature, {pool[i].Name} scores {after[i]}, before {before[i]}");
            }
            finally { def.allowedArrivalTemperatureRange = allowed; }
        }
        for (int seed = 0; seed < 32; seed++)
        {
            Rand.Seed = seed;
            pool.TryRandomElement(out Faction even);
            int next = Rand.Int;
            Rand.Seed = seed;
            Locality.TryPick(pool, home, parms, ContextKind.Visit, out Faction picked, _ => false);
            if (picked == even && Rand.Int == next) continue;
            problems.Add($"locality: with every sender refused the draw is no longer even, seed {seed}");
            return;
        }
    }

    private static void CheckTowns(Map home, List<string> problems)
    {
        var comp = LivingWorldComponent.Instance;
        var town = comp.activeSettlements.FirstOrDefault(s => !Sickness.Shut(s) && WorldParty.Owned(s.Settlement, s.Settlement.Faction)
            && s.Settlement.Tile.Layer == home.Tile.Layer && Find.WorldReachability.CanReach(s.Settlement.Tile, home.Tile));
        if (town == null)
        {
            problems.Add("locality: missing reachable town for the ownership check");
            return;
        }
        // A stale daily list after a capture, without transferring a real town.
        var state = new FactionState { faction = town.Settlement.Faction, settlements = { town } };
        if (Locality.Nearest(state, home.Tile, float.MaxValue, out _) != town)
            problems.Add("locality: open town ignored");
        state.faction = comp.factionStates.FirstOrDefault(s => s.faction != null && s.faction != town.Settlement.Faction)?.faction;
        if (state.faction == null || Locality.Nearest(state, home.Tile, float.MaxValue, out _) != null)
            problems.Add("locality: former owner still credited for a captured town");
        if (!Sickness.On) return;
        state.faction = town.Settlement.Faction;
        var before = (town.sickKind, town.sickSince);
        try
        {
            town.sickKind = SickKind.Plague;
            town.sickSince = SimClock.Now - 4 * GenDate.TicksPerDay;
            if (Locality.Nearest(state, home.Tile, float.MaxValue, out _) != null)
                problems.Add("locality: town with shut gates still credited");
        }
        finally { (town.sickKind, town.sickSince) = before; }
    }

    private static void CheckPool(List<Faction> pool, Map home, IncidentParms parms, ContextKind kind, List<string> problems, Predicate<Faction> accepts = null)
    {
        Rand.Seed = 1901;
        bool any = pool.TryRandomElement(out _);
        int next = Rand.Int;
        Rand.Seed = 1901;
        bool picked = Locality.TryPick(pool, home, parms, kind, out Faction faction, accepts);
        if (Rand.Int != next || picked != any || (picked ? !pool.Contains(faction) : faction != null))
            problems.Add($"locality: {kind} changed the random stream or picked outside its eligible factions");
    }
}
