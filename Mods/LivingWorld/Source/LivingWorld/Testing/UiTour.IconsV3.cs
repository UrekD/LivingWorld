using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.MovementChecks;

namespace LivingWorld.Testing;

/// <summary>
/// The v3 icon steps (focused or full): every step stages its own scene and asserts the production icons before the shot.
/// "icons-v3-assets" checks the installed set, the overlay menu glyphs, the legend headers and the handover default without
/// staging; the town, overlay-menu, movement-legend and stranded-party steps stage their surface, assert it and leave it for
/// the screenshot. The held-town fixture is released by the framework when the stranded step begins (full runs).
/// </summary>
public static partial class UiTour
{
    private static WorldParty strandedParty;

    static partial void AddIconsV3Steps(List<(string, Action)> steps);

    static partial void AddIconsV3Steps(List<(string, Action)> steps)
    {
        steps.Add(("icons-v3-assets", IconsV3AssetsStep));
        steps.Add(("icons-v3-town-gizmos", IconsV3TownStep));
        steps.Add(("icons-v3-overlay-menu", IconsV3OverlayMenuStep));
        steps.Add(("icons-v3-movement-legend", IconsV3MovementLegendStep));
        steps.Add(("icons-v3-stranded-party", IconsV3StrandedStep));
    }

    private const string IconsV3Tag = "[LivingWorld:ui] icons-v3: ";

    private static void IconsV3AssetsStep()
    {
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
        IconsV3Checks.AssertAssetSet();
        IconsV3Checks.AssertHandoverDefault();
        IconsV3Checks.AssertOverlayMenuIcons();
        IconsV3Checks.AssertLegendHeaderIcons();
        Log.Message(IconsV3Tag + "assets step done");
    }

    /// <summary>The town row: hold the nearest eligible town the way the hold-dialog and tributary-tab steps do (assault, Hold
    /// option, transfer ticks), then select it so the gizmo row and the selection-dependent commands are live for the shot.</summary>
    private static void IconsV3TownStep()
    {
        if (LongEventHandler.AnyEventNowOrWaiting)
        {
            nextFrame = () => IconsV3TownStep();
            return;
        }
        TownShots.Clear();
        CleanUpHold();
        Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
        Find.WorldSelector.ClearSelection();
        CameraJumper.TryHideWorld();
        Map home = Find.AnyPlayerHomeMap;
        CompSettlementLife pick = HoldTarget(home);
        if (pick == null)
        {
            Log.Message(IconsV3Tag + "town: no town the colony could hold, step skipped (the icon assertions did not run)");
            return;
        }
        Settlement s = pick.Settlement;
        Faction owner = s.Faction;
        FactionRelation relation = owner.RelationWith(Faction.OfPlayer);
        holdRelation = (owner.loadID, relation.kind, relation.baseGoodwill);
        holdSpeed = Find.TickManager.CurTimeSpeed;
        holdTown = s;
        holdAssault = TributaryChecks.Attack(s);
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        Tributaries.TestChoice = null;
        Current.Game.CurrentMap = holdAssault.map;
        SettlementDefeatUtility.CheckDefeated(s);
        DiaOption hold = Tributaries.BuildHoldNode(s).options[(int)HoldChoice.Hold];
        Require(!hold.disabled, $"the hold option for {s.LabelCap} is disabled: {hold.disabledReason}");
        hold.action();
        holdAssault.town.GetComponent<CompSettlementLife>().mapGarrison = -1f;
        TributaryChecks.Leave(holdAssault);
        holdAssault = null;
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        TributaryRecord r = Tributaries.RecordFor(s.ID);
        for (int i = 0; r != null && i < 6 && r.state == TributaryState.Yielded; i++) Tributaries.Tick(comp, r);
        Find.TickManager.CurTimeSpeed = holdSpeed;
        Require(r != null && r.state == TributaryState.Held, $"{s.LabelCap} is {(r == null ? "not held (no record)" : r.state.ToString())} after the transfer");
        if (traceCleanup == null) HoldTraceFixture(CleanUpHold, "icons-v3-stranded-party");
        Find.WorldSelector.ClearSelection();
        CameraJumper.TryShowWorld();
        CameraJumper.TryJumpAndSelect(s);
        IconsV3Checks.AssertHeldTownIcons(s);
        IconsV3Checks.AssertCrosshairPair();
        Log.Message(IconsV3Tag + $"town: {s.LabelCap} of {owner.Name} held for the shot; the row and the crosshair pair asserted");
    }

    private static void IconsV3OverlayMenuStep()
    {
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
        Find.WorldSelector.ClearSelection();
        CameraJumper.TryShowWorld();
        Find.WindowStack.Add(new FloatMenu(WorldOverlay.MenuOptions()));
        Log.Message(IconsV3Tag + $"overlay menu: {string.Join(" | ", WorldOverlay.MenuEntries().Select(e => e.label + (e.ticked ? " [current]" : "")))}");
    }

    private static void IconsV3MovementLegendStep()
    {
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
        Find.WorldSelector.ClearSelection();
        WorldOverlay.SetMode(WorldOverlayMode.Movement);
        CameraJumper.TryShowWorld();
        Log.Message(IconsV3Tag + $"movement legend: mode {WorldOverlayMode.Movement}, layer {(PlanetLayer.Selected is PlanetLayer l ? l.ToString() : "none")}, legend shown {OverlayLegend.Visible(WorldOverlayMode.Movement)}");
    }

    /// <summary>A player envoy that cannot travel and carries a passenger: the recover-passengers command (BringHome) is the
    /// only way to get them home. Staged by hand (launch, a generated pawn into the stock, the arrival worker marked done),
    /// paused for the shot; the framework never saves the tour, so the party stays.</summary>
    private static void IconsV3StrandedStep()
    {
        if (LongEventHandler.AnyEventNowOrWaiting)
        {
            nextFrame = () => IconsV3StrandedStep();
            return;
        }
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
        Map home = Find.AnyPlayerHomeMap;
        Require(home != null, "no colony map for the stranded party");
        Settlement origin = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Tile == home.Tile && x.Spawned && !x.Destroyed);
        Settlement destination = Find.WorldObjects.Settlements
            .Where(x => x != origin && x.Spawned && !x.Destroyed && x.Tile.Valid && x.Faction is { Hidden: false, defeated: false })
            .OrderBy(x => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Tile)).FirstOrDefault();
        Require(destination != null, "no destination town for the stranded party");
        WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, origin, destination);
        strandedParty = party;
        Pawn passenger = PawnGenerator.GeneratePawn(new PawnGenerationRequest(Faction.OfPlayer.RandomPawnKind(), Faction.OfPlayer));
        Find.WorldPawns.PassToWorld(passenger);
        MethodInfo ensureStock = AccessTools.Method(typeof(WorldParty), "EnsureStock");
        Require(ensureStock != null, "WorldParty.EnsureStock not found (engine drift): the passenger has no stock to join");
        ensureStock.Invoke(party, null);
        ThingOwner<Thing> stock = party.GetDirectlyHeldThings() as ThingOwner<Thing>;
        Require(stock != null, "the party has no stock owner after EnsureStock");
        Require(stock.TryAdd(passenger), "the passenger could not be added to the party's stock");
        AccessTools.Field(typeof(WorldParty), "retryRemovalAt").SetValue(party, Find.TickManager.TicksGame + 60000 * 3650);
        IconsV3Checks.AssertStrandedPartyIcon(party);
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        Find.WorldSelector.ClearSelection();
        CameraJumper.TryShowWorld();
        CameraJumper.TryJumpAndSelect(party);
        Log.Message(IconsV3Tag + $"stranded: {party.Label} ({party.kind?.defName}) carrying {passenger.Name.ToStringFull} on tile {party.Tile}, destination {destination.LabelCap}; paused for the shot");
    }
}