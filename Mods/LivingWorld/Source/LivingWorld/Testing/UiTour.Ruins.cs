using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.CommsHubChecks;

namespace LivingWorld.Testing;

/// <summary>Pictures of an explored ruin: the whole map, the town close up, and the ruin on the world map afterwards. Only the steps of the last home (UiTour.V22.cs) come after them, for -livingworld-tour-from=ruin-map.</summary>
public static partial class UiTour
{
    private static DestroyedSettlement tourRuin;

    static partial void AddRuinTourSteps()
    {
        steps.Add(("ruin-map", () => EnterRuinStep(0)));
        steps.Add(("ruin-town", () => ShowRuin(24f)));
        steps.Add(("ruin-old", () => EnterRuinStep(60)));
        steps.Add(("ruin-old-town", () => ShowRuin(24f)));
        steps.Add(("ruin-world-draw", RuinWorldStep));
        steps.Add(("ruin-world", RuinWorldStep));
    }

    private static void EnterRuinStep(int yearsAgo)
    {
        CloseTourWindows();
        tourRuin = RuinChecks.EnterRuin(yearsAgo);
        Expect(tourRuin?.HasMap == true, "no ruin could be entered");
        tourRuin.Map.fogGrid.ClearAllFog();
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + (36 - GenLocalDate.HourInteger(tourRuin.Map)) % 24 * GenDate.TicksPerHour); // noon
        ShowRuin(60f);
    }

    private static void ShowRuin(float size)
    {
        Expect(tourRuin?.HasMap == true, "the ruin's map is gone");
        CameraJumper.TryHideWorld();
        Current.Game.CurrentMap = tourRuin.Map;
        Find.CameraDriver.SetRootPosAndSize(tourRuin.Map.Center.ToVector3Shifted(), size);
    }

    private static void RuinWorldStep()
    {
        CameraJumper.TryShowWorld();
        CameraJumper.TryJumpAndSelect(tourRuin);
    }
}
