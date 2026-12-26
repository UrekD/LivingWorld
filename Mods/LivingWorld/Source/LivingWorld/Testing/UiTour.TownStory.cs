using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>The story pages of real towns in the world of the landing steps, after thirty years of history: the town with the most
/// events (its top, then its end), the ruin with the most, the colony's nearest town. Each page is logged as text.</summary>
public static partial class UiTour
{
    private const string TownStoryStep = "town-story-";

    private static void AddTownStoryTourSteps()
    {
        AddTraceStep(TownStoryStep + "most", () => TownStoryPage("most", MostToldTown));
        AddTraceStep(TownStoryStep + "most-end", () => TownStoryPage("most-end", MostToldTown, toEnd: true));
        AddTraceStep(TownStoryStep + "ruin", () => TownStoryPage("ruin", MostToldRuin));
        AddTraceStep(TownStoryStep + "near", () => TownStoryPage("near", NearestTown));
        AddTraceStep(TownStoryStep + "seat", () => TownStoryPage("seat", comp => Seat(comp, titled: false)));
        AddTraceStep(TownStoryStep + "seat-titled", () => TownStoryPage("seat-titled", comp => Seat(comp, titled: true)));
    }

    private static void TownStoryPage(string name, Func<LivingWorldComponent, PlanetTile> pick, bool toEnd = false) => InLandingWorld(comp =>
    {
        void Say(string what) => Log.Message($"[LivingWorld:townstory] {name}: {what}");
        CloseDialogs(); // the scenario's opening dialog, right after the landing
        Find.WindowStack.TryRemove(typeof(Dialog_TownStory), doCloseSound: false);
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        CameraJumper.TryHideWorld();
        PlanetTile tile = pick(comp);
        if (!tile.Valid)
        {
            Say("no place in this world fits, step skipped");
            return;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool opened = Dialog_TownStory.Open(tile);
        double ms = clock.Elapsed.TotalMilliseconds;
        if (!opened || Find.WindowStack.WindowOfType<Dialog_TownStory>() is not { } page)
            throw new InvalidOperationException($"town story: no page opened for {name} on tile {tile}");
        HoldTraceFixture(() => Find.WindowStack.TryRemove(page, doCloseSound: false));
        TownStory story = TownStory.Read(comp, tile);
        List<string> text = page.Rendered();
        Say($"{story.Name} on tile {tile}, {story.events.Count} events, {text.Count} lines, built in {ms:F1} ms");
        foreach (string line in text) Say(line);
        nextFrame = WaitLaidOut;

        void WaitLaidOut()
        {
            if (!Find.WindowStack.IsOpen(page)) throw new InvalidOperationException($"town story: the page for {name} closed by itself");
            if (page.ScrollEnd < 0f)
            {
                nextFrame = WaitLaidOut;
                return;
            }
            if (toEnd) page.ScrollY = page.ScrollEnd;
            WaitFrames(3, () =>
            {
                if (toEnd && page.ScrollY < page.ScrollEnd - 1f)
                    throw new InvalidOperationException($"town story: the page stands at {page.ScrollY:F0}, its end is {page.ScrollEnd:F0}");
                Say(page.ScrollEnd <= 0f ? "the whole page fits the window" : $"the page stands at {page.ScrollY:F0} of {page.ScrollEnd:F0}");
            });
        }
    });

    private static PlanetTile MostToldTown(LivingWorldComponent comp) => MostTold(comp, comp.activeSettlements.Select(s => s.Settlement.Tile));

    private static PlanetTile MostToldRuin(LivingWorldComponent comp) => MostTold(comp, Find.WorldObjects.DestroyedSettlements.Select(r => r.Tile));

    /// <summary>The place with the most events, the first tile among equals; invalid when none has any.</summary>
    private static PlanetTile MostTold(LivingWorldComponent comp, IEnumerable<PlanetTile> places)
    {
        PlanetTile best = PlanetTile.Invalid;
        int most = 0;
        foreach (PlanetTile tile in places.OrderBy(t => t.tileId))
        {
            int told = TownStory.Read(comp, tile)?.events.Count ?? 0;
            if (told > most) (best, most) = (tile, told);
        }
        return best;
    }

    /// <summary>The seat of a ruling house with a known heir: of the Empire (its lord has a title), or of the first other people.</summary>
    private static PlanetTile Seat(LivingWorldComponent comp, bool titled)
    {
        Houses.Reconcile(comp);
        foreach (HouseRecord house in comp.lw_houses ?? new List<HouseRecord>())
            if (house.HeirFigure(comp) != null && comp.FactionById(house.factionId) is { } people && HouseRecord.TitleOf(people.leader).NullOrEmpty() != titled
                && LivingWorldComponent.WorldObjectById(house.seatId) is Settlement seat) return seat.Tile;
        return PlanetTile.Invalid;
    }

    private static PlanetTile NearestTown(LivingWorldComponent comp)
    {
        if (Neighbourhood.Home is not { } home) return PlanetTile.Invalid;
        return comp.activeSettlements.Select(s => s.Settlement.Tile).Where(t => t.Layer == home.Tile.Layer)
            .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t)).ThenBy(t => t.tileId).DefaultIfEmpty(PlanetTile.Invalid).First();
    }

    /// <summary>Goes on in the world the landing steps made. A tour that starts after them stands in the test's young world: it
    /// generates that one first, with its thirty years skipped through and no replay, and lands.</summary>
    private static void InLandingWorld(Action<LivingWorldComponent> then)
    {
        if (PreLandingChain.Chain == PreLandingChain.Stage.Landed)
        {
            DeclareTourStepGrace(180f, "the landed world's story page being drawn");
            WaitWorld();
            return;
        }
        DeclareTourStepGrace(1800f, "the world of the landing steps being made for a tour that starts after them");
        PreLandingChainStep();
        AfterWaiting(() =>
        {
            WorldHistory.TestReplayAfterSkip = false;
            WorldHistory.RequestSkip();
            PreLandingLandStep();
            AfterWaiting(WaitWorld);
        });

        void WaitWorld()
        {
            if (TraceContext.Live is { historyDone: true } comp && Find.CurrentMap != null && !LongEventHandler.AnyEventNowOrWaiting) then(comp);
            else nextFrame = WaitWorld;
        }
    }

    /// <summary>Runs this once the waiting a step left in <see cref="nextFrame"/> has come to its end.</summary>
    private static void AfterWaiting(Action then)
    {
        Action pending = nextFrame;
        nextFrame = Go;

        void Go()
        {
            pending();
            pending = nextFrame;
            if (pending == null) then();
            else nextFrame = Go;
        }
    }
}
