using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan "upgrade", the free days of an old save before its first town threat (specs/town-threats.md): the clock starts once and stands through two reloads, nothing starts before it
/// is over although every day's roll is made to hit, and then one attack starts, once. Needs --days 20.</summary>
internal static partial class UpgradeChecks
{
    private static readonly List<string> threatsRefused = new();
    private static bool watchThreats;
    private static int clockInSave = -1, clock = -1, reloads, startedAtLoad, startedNearAtLoad, firstThreatTick = -1;
    private static (float chance, float range) threatTuning;

    private static void ReadThreats(XElement component) => clockInSave = (int?)component.Element("lw_threatClockStart") ?? -1;

    private static void ThreatsAtLoad(LivingWorldComponent comp)
    {
        if (clockInSave >= 0)
        {
            Info("threats", $"the save was played with town threats before: its free days began at tick {clockInSave}");
            return;
        }
        Case("threats-load", comp.threatClockStartTick == -1 && comp.lw_townThreats == null, $"clock {comp.threatClockStartTick}, open threats {comp.lw_townThreats?.Count ?? 0}");
        LivingWorldTuningDef t = Tuning.T;
        if (AutoTest.Days < t.threatFreeDays + 5)
        {
            Info("threats", $"the first attack is not judged in {AutoTest.Days} days, it needs --days {t.threatFreeDays + 5}");
            return;
        }
        watchThreats = true;
        (startedAtLoad, startedNearAtLoad) = (TownThreats.StatStarted, TownThreats.StatStartedNear);
        threatTuning = (t.threatNearChance, t.threatNearRange);
        (t.threatNearChance, t.threatNearRange) = (100f, 5000f); // every day hits, whatever the pace, and every town is near
    }

    private static void WatchThreats()
    {
        if (!watchThreats) return;
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        TownThreats.TestRefused ??= (_, why) => threatsRefused.Add(why); // cleared with every new component
        if (clock < 0) clock = comp.threatClockStartTick;
        if (firstThreatTick >= 0 || TownThreats.StatStarted == startedAtLoad) return;
        firstThreatTick = comp.lw_townThreats?[0].startTick ?? Find.TickManager.TicksGame;
        Tuning.T.threatNearChance = 0f; // one hit is enough: whatever starts from here on is one too many
    }

    /// <summary>True when the runner must save now: both reloads come while the days are still free.</summary>
    internal static bool Step(int elapsed) =>
        watchThreats && reloads < 2 && elapsed >= (Tuning.T.threatFreeDays - (reloads == 0 ? 5 : 2)) * GenDate.TicksPerDay;

    private static void ThreatsAfterReload()
    {
        reloads++;
        if (!watchThreats) return;
        int now = LivingWorldComponent.Instance.threatClockStartTick, started = TownThreats.StatStarted - startedAtLoad;
        Case($"threats-reload-{reloads}", clock >= startTick && now == clock && started == 0, $"the free days began at tick {clock}, after the reload at {now}; attacks so far {started}");
    }

    private static void ThreatsAtEnd(LivingWorldComponent comp)
    {
        if (!watchThreats) return;
        // A long-played save may have no big threats, or no colony on the ground. The save this script makes has both.
        bool able = Enum.GetValues<TownThreatKind>().Any(TownThreats.GateOpen) && comp.activeSettlements.Any(s => TownThreats.NearColony(s.Settlement.Tile));
        (Tuning.T.threatNearChance, Tuning.T.threatNearRange) = threatTuning;
        int started = TownThreats.StatStarted - startedAtLoad, near = TownThreats.StatStartedNear - startedNearAtLoad, free = clock + Tuning.T.threatFreeDays * GenDate.TicksPerDay;
        string facts = $"reloads {reloads}, free days from tick {clock} to {free}, first attack at {firstThreatTick}, attacks {started} (near {near}), refused before it [{string.Join(", ", threatsRefused)}]";
        if (started == 0 && !able && AutoTest.LoadSaveName != "LivingWorldAutotest")
        {
            Info("threats-first", "this game lets no attack come: " + facts);
            return;
        }
        bool onTime = firstThreatTick >= free && (firstThreatTick < free + GenDate.TicksPerDay || threatsRefused.Count > 0);
        Case("threats-first", reloads == 2 && clock >= startTick && comp.threatClockStartTick == clock && started == 1 && near == 1 && onTime, facts);
    }
}
