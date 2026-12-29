using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan locality-census plays a named save without forcing incidents or shortening travel.</summary>
internal static class StorytellerACensus
{
    internal static bool Enabled { get; private set; }
    internal static bool Uniform { get; private set; }

    private sealed record Pick(int Number, int FactionId, float Range, string Details);
    private static readonly ConditionalWeakTable<IncidentParms, Pick> picks = new();
    // Party IDs and the departure facts survive the harness's halfway reload without saving any new data.
    private static readonly Dictionary<int, string> travelling = new();
    private static int start, choices, departures, arrivals, misses;

    internal static void Register()
    {
        AutoTest.OnBegin.Add(() =>
        {
            start = Find.TickManager.TicksGame;
            Uniform = Environment.GetEnvironmentVariable("LIVINGWORLD_LOCALITY") == "0";
            Enabled = true;
            Report("start");
        });
        AutoTest.Checks.Add(() =>
        {
            Report($"end picks={choices} departed={departures} arrived={arrivals} geographyMisses={misses}");
            return Array.Empty<string>();
        });
    }

    private static void Report(string line)
    {
        int now = Find.TickManager.TicksGame;
        Log.Message($"[LivingWorld:storyteller-a1] locality={(Uniform ? 0 : 1)} tick={now} day={(now - start) / GenDate.TicksPerDay} {line}");
    }

    private static string Tiles(float distance) => float.IsInfinity(distance) ? "none" : FormattableString.Invariant($"{distance:F2}");

    internal static void Picked(IncidentParms parms, ContextKind kind, Faction f, float range, double weight, float[] distances, int index)
    {
        float closest = distances.Min();
        bool miss = closest <= range && distances[index] > 2 * closest;
        if (miss) misses++;
        string details = FormattableString.Invariant($"kind={kind} faction={f.loadID} name=\"{f.Name}\" weight={weight:F5} nearest={Tiles(distances[index])} range={range:F2} candidates={distances.Length}");
        var pick = new Pick(++choices, f.loadID, range, details);
        picks.AddOrUpdate(parms, pick);
        Report($"pick id={pick.Number} {details} closest={Tiles(closest)} miss={(miss ? 1 : 0)}");
    }

    internal static void Departed(IncidentParms parms, WorldParty party, Settlement source, Map home, int eta)
    {
        if (!picks.TryGetValue(parms, out Pick pick) || pick.FactionId != party.Faction?.loadID) return;
        picks.Remove(parms);
        float distance = Find.WorldGrid.ApproxDistanceInTiles(source.Tile, home.Tile);
        string row = FormattableString.Invariant($"id={pick.Number} party={party.ID} {pick.Details} town=\"{source.Label}\" tiles={distance:F2} local={(distance <= pick.Range ? 1 : 0)} etaTicks={eta}");
        travelling[party.ID] = row;
        departures++;
        Report($"departed {row}");
    }

    internal static void Arrived(WorldParty party)
    {
        if (!travelling.Remove(party.ID, out string row)) return;
        arrivals++;
        Report($"arrived {row}");
    }
}
