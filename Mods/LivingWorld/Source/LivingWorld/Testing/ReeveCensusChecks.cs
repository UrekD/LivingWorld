using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>What <see cref="ReeveCensus"/> counts, checked in the plan "reeve": the census itself judges nothing, so a wrong counter would not show in its own run.</summary>
internal static class ReeveCensusChecks
{
    internal static void Register()
    {
        AutoTest.Checks.Add(Exposure);
        AutoTest.Checks.Add(Arrivals);
        AutoTest.Checks.Add(Travelling);
    }

    private static int questions;

    /// <summary>A date the worker refuses is counted although nothing is fired, the choice of a sender is seen where it is made, and the daily reading of the ties asks no incident worker.</summary>
    private static IEnumerable<string> Exposure()
    {
        var bad = new List<string>();
        if (Neighbourhood.Home is not { } home || Find.Storyteller.storytellerComps.FirstOrDefault(c => c is StorytellerComp_LW_Commerce or StorytellerComp_FactionInteraction) is not { } comp)
        {
            bad.Add("reeve census: no colony, or a storyteller without a trader slot (the setup)");
            return bad;
        }
        IncidentDef traders = IncidentDefOf.TraderCaravanArrival;
        var counter = new Harmony(LivingWorldStartup.HarmonyId + ".test.census");
        Rand.PushState(17);
        try
        {
            ReeveCensus.Ledger ledger = ReeveCensus.During(() =>
            {
                // The world is no place for a caravan of traders: the worker says no before anything is fired.
                foreach (IIncidentTarget target in new IIncidentTarget[] { Find.World, home })
                    foreach (FiringIncident _ in ReeveCensus.Slot(new[] { target }.Where(t => traders.Worker.CanFireNow(StorytellerUtility.DefaultParmsNow(traders.category, t)))
                        .Select(t => new FiringIncident(traders, comp, new IncidentParms { target = t })))) { }
                traders.Worker.CanFireNow(StorytellerUtility.DefaultParmsNow(traders.category, home)); // asked by nobody's slot
            });
            if (ledger.Of("traders.slots") != 2 || ledger.Of("traders.barred") is not (1 or 2)) bad.Add($"reeve census: two dates, one of them impossible, count as {ledger.Of("traders.slots")} with {ledger.Of("traders.barred")} barred");

            counter.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_TraderCaravanArrival), nameof(IncidentWorker_PawnsArrive.FactionCanBeGroupSource)), postfix: new HarmonyMethod(typeof(ReeveCensusChecks), nameof(Question)));
            Reeve.TiesOfDay(home);
            questions = 0;
            ReeveCensus.During(() => ReeveCensus.ReadTies());
            if (questions != 0) bad.Add($"reeve census: the daily reading asked the trader worker {questions} times");
            Reeve.GatherTies(LivingWorldComponent.Instance, home, Neighbourhood.RadiusNoStore(home.Tile, Neighbours.Range));
            if (questions == 0) Log.Message("[LivingWorld:test] reeve census: no town in reach has a faction to ask about, so the reading had nothing to ask");

            var all = Find.FactionManager.AllFactionsVisible.Where(f => !f.IsPlayer).ToList();
            int asked = 0;
            Predicate<Faction> watched = ReeveCensus.Choosing(all.Count, f => ++asked % 2 == 0);
            foreach (Faction f in all) watched(f);
            if (asked != all.Count || ReeveCensus.LastChoice != (all.Count, all.Count / 2)) bad.Add($"reeve census: of {all.Count} factions, asked {asked} times, it saw {ReeveCensus.LastChoice}");
        }
        catch (Exception e)
        {
            bad.Add($"reeve census: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            counter.UnpatchAll(counter.Id);
            Rand.PopState();
        }
        return bad;
    }

    private static void Question() => questions++;

    /// <summary>Variety counts the traders that came, not visitors and not a caravan lost on the way; a raid counts with the points it came with, and only the storyteller's are hers.</summary>
    private static IEnumerable<string> Arrivals()
    {
        var bad = new List<string>();
        void Expect(bool ok, string what)
        {
            if (!ok) bad.Add("reeve census: " + what);
        }
        var ledger = new ReeveCensus.Ledger();
        ledger.Sent("traders", "storyteller", party: 1, faction: 11, points: 0f);
        ledger.Sent("traders", "storyteller", party: 2, faction: 12, points: 0f);
        ledger.Sent("visitors", "neighbours", party: 3, faction: 13, points: 0f);
        ledger.Sent("raids", "storyteller", party: 4, faction: 14, points: 100f);
        ledger.Sent("raids", "quest", party: 5, faction: 14, points: 300f);
        ledger.Sent("raids", "storyteller", party: null, faction: 14, points: 80f);
        ledger.Sent("traders", "storyteller", party: null, faction: -1, points: 0f, nobody: true);
        Expect(ledger.merchants.Count == 0 && ledger.guests.Count == 0, "a group on the road counts as one that came");
        ledger.Arrived(1, 11, 0f);
        ledger.Arrived(3, 13, 0f);
        ledger.Arrived(4, 14, 70f);
        ledger.Arrived(5, 14, 210f);
        Expect(ledger.Arrived(9, 19, 0f) == null, "a party nobody counted out is counted in");
        ledger.Close(new HashSet<int>());
        Expect(ledger.merchants.SetEquals(new[] { 11 }), $"traders came from the factions {string.Join(",", ledger.merchants)}, not from 11 alone");
        Expect(ledger.guests.SetEquals(new[] { 13 }), $"visitors came from the factions {string.Join(",", ledger.guests)}, not from 13 alone");
        Expect(ledger.raids.SequenceEqual(new[] { 80f, 70f }), $"the storyteller's raids came with {string.Join(",", ledger.raids)} points, not 80 and 70");
        Expect(ledger.otherRaids.SequenceEqual(new[] { 210f }), $"the other raids came with {string.Join(",", ledger.otherRaids)} points, not 210");
        Expect(ledger.Of("traders.arrived") == 1 && ledger.Of("traders.lost") == 1 && ledger.Of("traders.nobody") == 1 && ledger.Of("traders.direct") == 0,
            $"of three caravans {ledger.Of("traders.arrived")} came, {ledger.Of("traders.lost")} was lost and {ledger.Of("traders.nobody")} was nobody");
        return bad;
    }

    /// <summary>Everybody leaves with a caravan for a moment: the colony is not lost, and the census must not stop there.</summary>
    private static IEnumerable<string> Travelling()
    {
        var bad = new List<string>();
        if (Neighbourhood.Home is not { } home)
        {
            bad.Add("reeve census: no colony to travel from");
            return bad;
        }
        Pawn guest = null;
        Caravan caravan = null;
        int before = 0;
        try
        {
            // The test colony starves within days; somebody has to be there to leave.
            if (home.mapPawns.FreeColonistsSpawnedCount == 0)
            {
                guest = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                GenSpawn.Spawn(guest, CellFinder.RandomClosewalkCellNear(home.Center, home, 8), home);
            }
            before = ReeveCensus.Colonists();
            var people = home.mapPawns.FreeColonistsSpawned.ToList();
            foreach (Pawn p in people) p.DeSpawn();
            caravan = CaravanMaker.MakeCaravan(people, Faction.OfPlayer, home.Tile, addToWorldPawnsIfNotAlready: true);
            if (home.mapPawns.FreeColonistsSpawnedCount != 0) bad.Add("reeve census: somebody stayed on the map (the setup)");
            int away = ReeveCensus.Colonists();
            if (away != before) bad.Add($"reeve census: {before} colonists at home and {away} while they travel");
        }
        catch (Exception e)
        {
            bad.Add($"reeve census: {e.GetType().Name} while everybody travels: {e.Message}");
        }
        finally
        {
            if (caravan != null) CaravanEnterMapUtility.Enter(caravan, home, CaravanEnterMode.Edge);
        }
        if (ReeveCensus.Colonists() != before) bad.Add($"reeve census: {ReeveCensus.Colonists()} of {before} colonists are back");
        guest?.Destroy();
        return bad;
    }
}
