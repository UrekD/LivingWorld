using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static System.FormattableString;

namespace LivingWorld.Testing;

/// <summary>
/// The numbers of specs/town-threats.md, part of the plan threats-world: how often threats come in 3,000 years (12 stretches of 250: a thousand years of ticks do not fit an int) at four steps of the player's slider, by the live game's own rolls
/// (<see cref="TownThreats.RollDay"/>) on towns that have only land, riches and a day of their last threat, and how many fights are lost. Nothing of the world changes.
/// </summary>
internal static class ThreatBench
{
    private const string T = "[LivingWorld:threats] ";
    private const int Years = 250, Worlds = 12, Fights = 100_000;
    private static readonly int[] Sizes = [110, 900], NearTowns = [1, 2, 3, 6];
    private static readonly float[] Steps = [1f, 0.5f, 2f, 4f];
    private static readonly TownThreatKind[] Kinds = [TownThreatKind.Manhunters, TownThreatKind.Insects, TownThreatKind.Mechanoids];

    internal static List<string> Run()
    {
        var problems = new List<string>();
        try
        {
            Rates(problems);
            Shares(problems);
        }
        catch (Exception e)
        {
            problems.Add($"bench: threw {e.GetType().Name}: {e.Message}");
            Log.Message($"{T}bench: threw {e}");
        }
        finally
        {
            AutoTest.EndCase();
        }
        return problems;
    }

    /// <summary>Towns with the land and the riches of the real ones, taken in turn; the first few are the colony's neighbours.</summary>
    private sealed class Field : ThreatField
    {
        internal int now;
        internal readonly int[] started = new int[2], byKind = new int[3];
        internal readonly SortedDictionary<string, int> refused = new SortedDictionary<string, int>(StringComparer.Ordinal);
        private readonly int near;
        private readonly float often;
        private readonly int[] last;
        private readonly float[][] weights;
        private readonly List<(int town, int end)> open = new List<(int, int)>();

        internal Field(int towns, int near, float often, List<float[]> land)
        {
            this.near = near;
            this.often = often;
            last = new int[towns];
            weights = new float[towns][];
            for (int i = 0; i < towns; i++) (last[i], weights[i]) = (-1, land[i % land.Count]);
        }

        internal void Day(int day, int world)
        {
            now = day * GenDate.TicksPerDay;
            open.RemoveAll(o => o.end <= now);
            TownThreats.RollDay(this, day, world, 1f, often);
        }

        internal override int Towns => last.Length;
        internal override int Open => open.Count;
        internal override int OpenFar => open.Count(o => o.town >= near);
        internal override int Id(int town) => 1000 + town;
        internal override bool Near(int town) => town < near;
        internal override string Blocked(int town) => TownThreats.Rested(last[town], now, often) ? null : "rest";
        internal override float Weight(int town, TownThreatKind kind) => weights[town][(int)kind];

        internal override bool Start(int town, TownThreatKind kind, bool isNear)
        {
            TownThreatTuning t = TownThreats.TuningOf(kind);
            open.Add((town, now + Mathf.RoundToInt((t.warnHours + t.fightHours) * GenDate.TicksPerHour)));
            last[town] = now;
            started[isNear ? 0 : 1]++;
            byKind[(int)kind]++;
            return true;
        }

        internal override void Refused(bool isNear, string why)
        {
            string key = (isNear ? "near " : "far ") + why;
            refused[key] = refused.GetValueOrDefault(key) + 1;
        }
    }

    private static void Rates(List<string> problems)
    {
        var land = new List<float[]>();
        foreach (CompSettlementLife s in LivingWorldComponent.Instance.activeSettlements)
        {
            PlanetTile at = s.Settlement.Tile;
            Tile tile = at.Tile;
            float[] w = Kinds.Select(k => TownThreats.Weight(k, tile.PrimaryBiome?.animalDensity ?? 0f, tile.hilliness, s.prosperity, s.Tier.order)).ToArray();
            if (Find.World.tileTemperatures.GetOutdoorTemp(at) < -17f) w[(int)TownThreatKind.Insects] = 0f;
            land.Add(w);
        }

        var nearRate = new Dictionary<(float often, int size, int near), float>();
        foreach (float often in Steps)
            foreach (int size in Sizes)
                foreach (int near in NearTowns)
                {
                    int[] started = new int[2], byKind = new int[3];
                    var refused = new SortedDictionary<string, int>(StringComparer.Ordinal);
                    for (int world = 1; world <= Worlds; world++)
                    {
                        AutoTest.Heartbeat(Invariant($"threats bench at {often}x, {size} towns, {near} near, world {world}"));
                        var field = new Field(size, near, often, land);
                        for (int day = 0; day < Years * GenDate.DaysPerYear; day++) field.Day(day, world);
                        for (int i = 0; i < 2; i++) started[i] += field.started[i];
                        for (int i = 0; i < 3; i++) byKind[i] += field.byKind[i];
                        foreach (var (why, n) in field.refused) refused[why] = refused.GetValueOrDefault(why) + n;
                    }
                    const float all = Years * Worlds;
                    float nearYear = nearRate[(often, size, near)] = started[0] / all, farYear = started[1] / all, told = TownThreats.NearAYear(near, often);
                    Log.Message(Invariant($"{T}rates at {often}x towns={size} near={near}: near {nearYear:F2} a year, far {farYear:F1}; ")
                        + string.Join(" ", Kinds.Select(k => Invariant($"{k}={byKind[(int)k] / all:F2}")))
                        + "; refused a year: " + (refused.Count == 0 ? "none" : string.Join(", ", refused.Select(r => Invariant($"{r.Key} {r.Value / all:F2}")))));
                    if (Mathf.Abs(nearYear - told) > 0.03f + 0.05f * told) problems.Add(Invariant($"bench: at {often}x {near} near towns of {size} have {nearYear:F2} threats a year, the settings window says {told:F2}"));
                    if (often != 1f)
                    {
                        // Far away only the direction is promised: the two open threats there are the limit.
                        float usual = nearRate[(1f, size, near)], times = nearYear / usual;
                        if (often == 4f && times is < 3.6f or > 4.4f) problems.Add(Invariant($"bench: at 4x {near} near towns of {size} have {times:F2} times as many threats as at 1x"));
                        if (often > 1f != nearYear > usual) problems.Add(Invariant($"bench: at {often}x {near} near towns of {size} have {nearYear:F2} threats a year, at 1x {usual:F2}"));
                        continue;
                    }
                    if (near >= 3 && nearYear is < 1.5f or > 2f) problems.Add(Invariant($"bench: {near} near towns of {size} have {nearYear:F2} threats a year, not 1.5 to 2.0"));
                    var (low, high) = size == 110 ? (6f, 14f) : (25f, 45f);
                    if (farYear < low || farYear > high) problems.Add(Invariant($"bench: {size} towns have {farYear:F1} far threats a year, not {low:F0} to {high:F0}"));
                }
        foreach (float often in Steps)
            foreach (int near in NearTowns)
            {
                float small = nearRate[(often, Sizes[0], near)], big = nearRate[(often, Sizes[1], near)];
                if (Mathf.Abs(small - big) > 0.1f * Mathf.Max(1f, often)) problems.Add(Invariant($"bench: at {often}x {near} near towns have {small:F2} threats a year in the small world and {big:F2} in the big one"));
            }
    }

    /// <summary>The share of lost fights for a town that wants so many soldiers and has a part of them.</summary>
    private static float Lost(float goal, float garrison, int fights = Fights)
    {
        int lost = 0;
        for (int i = 0; i < fights; i++)
        {
            (float a, float d) = TownThreats.Rolls(Camps.Salted(i));
            (float attack, float defence) = TownThreats.Sides(goal, garrison, 1f, a, d);
            if (attack > defence) lost++;
        }
        return lost / (float)fights;
    }

    private static void Shares(List<string> problems)
    {
        AutoTest.Heartbeat("threats bench, lost fights");
        foreach ((float goal, float half) in new[] { (18f, 0.74f), (80f, 0.90f), (720f, 0.95f) })
        {
            float full = Lost(goal, goal), halved = Lost(goal, goal / 2f);
            Log.Message(Invariant($"{T}lost fights, garrison goal {goal:F0}: full {full:P1}, at 0.6 {Lost(goal, goal * 0.6f):P1}, half {halved:P1}"));
            if (Mathf.Abs(full - 0.29f) > 0.01f) problems.Add(Invariant($"bench: a full garrison of {goal:F0} loses {full:P1}, not 29 %"));
            if (Mathf.Abs(halved - half) > 0.02f) problems.Add(Invariant($"bench: half a garrison of {goal:F0} loses {halved:P1}, not {half:P0}"));
        }

        // The towns of this world as they stand. An empty treasury keeps only 0.6 of the soldiers, so those towns are told apart; no bound on either.
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        foreach (bool unpaid in new[] { false, true })
        {
            List<CompSettlementLife> towns = comp.activeSettlements.Where(s => comp.ExistingStateFor(s.Settlement.Faction) is { } fs && fs.treasury <= 1f == unpaid).ToList();
            string name = unpaid ? "unpaid" : "paid";
            if (towns.Count == 0)
            {
                Log.Message($"{T}lost fights, {name} towns: there are none");
                continue;
            }
            AutoTest.Heartbeat($"threats bench, {name} towns");
            float lost = towns.Average(s => Lost(TownMaps.GarrisonGoal(s), Mathf.Max(0f, s.garrison), 2000)), part = towns.Average(s => s.garrison / Mathf.Max(1f, TownMaps.GarrisonGoal(s)));
            Log.Message(Invariant($"{T}lost fights, {towns.Count} {name} towns: {lost:P1} with {part:P0} of the full garrison"));
        }
    }
}
