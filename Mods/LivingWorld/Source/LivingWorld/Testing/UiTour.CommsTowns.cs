using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using UnityEngine.InputSystem;
using Verse;
using static LivingWorld.Testing.CommsAccessDealingsChecks;
using static LivingWorld.Testing.CommsHubChecks;
using static LivingWorld.Testing.CommsTownsChecks;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private const string TownsListStep = TownsPlan + "-list", TownsPinnedStep = TownsPlan + "-pinned";
    private enum TownsPaint { Desk, List, Pin, Pinned }
    private static DealingsFixture townsFixture;
    private static Dialog_Diplomacy townsDesk;
    private static TownsPaint townsPaint;
    private static (Vector2 Position, bool Press)? townsClick;
    private static readonly Dictionary<string, Rect> TownsButtons = new();
    private static readonly List<Rect> TownsImages = new();
    private static bool watchingTowns;
    private static Rect townsBounds;
    private static int townsFirstId;

    [HarmonyPatch]
    private static class TownsTourHooks
    {
        private static bool Prepare() =>
            (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        [HarmonyPostfix, HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static void Register(bool __runOriginal)
        {
            if (!__runOriginal || steps.Count == 0 || steps[0].name != "map"
                || firstTraceStep < 0 || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
            steps.Insert(endTraceStep++, (TownsListStep, ShowTowns));
            steps.Insert(endTraceStep++, (TownsPinnedStep, PinTown));
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static void Focus(Exception __exception)
        {
            if (__exception != null || Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_COMMS_TOWNS_ONLY") != "1"
                || !steps.Any(s => s.name == TownsListStep)) return;
            steps.RemoveAll(s => s.name != TownsListStep && s.name != TownsPinnedStep);
            (firstTraceStep, endTraceStep) = (0, steps.Count);
        }

        [HarmonyPrefix, HarmonyPatch("RimWorldWaylith.Imgui.ImguiDispatch", "DispatchInput", MethodType.Normal)]
        private static void SendInput()
        {
            if (townsClick is not { } click) return;
            InputSystem.QueueMouseButton(0, click.Press, click.Position);
            townsClick = click.Press ? (click.Position, false) : null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Dialog_Diplomacy), nameof(Dialog_Diplomacy.DoWindowContents))]
        private static void BeginRepaint(Dialog_Diplomacy __instance, Rect inRect)
        {
            if (townsDesk == null || __instance != townsDesk || !waitingForRepaint || Event.current?.type != EventType.Repaint) return;
            TownsButtons.Clear();
            TownsImages.Clear();
            townsBounds = ToScreen(inRect);
            watchingTowns = true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonText),
            typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?))]
        private static void ReadButton(Rect rect, string label, bool active)
        {
            if (watchingTowns && active) TownsButtons[label] = ToScreen(rect);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonImage),
            typeof(Rect), typeof(Texture2D), typeof(Color), typeof(Color), typeof(bool), typeof(string))]
        private static void ReadImage(Rect butRect)
        {
            if (watchingTowns) TownsImages.Add(ToScreen(butRect));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Dialog_Diplomacy), nameof(Dialog_Diplomacy.DoWindowContents))]
        private static void EndRepaint(Dialog_Diplomacy __instance)
        {
            if (!watchingTowns || __instance != townsDesk) return;
            watchingTowns = false;
            if (townsClick != null || nextFrame != null || Find.WindowStack.WindowOfType<Dialog_Diplomacy>() != townsDesk
                || !Find.WindowStack.GetsInput(townsDesk)) return;
            switch (townsPaint)
            {
                case TownsPaint.Desk:
                    if (Visible(TownsButtons.GetValueOrDefault(TownsLabel), out Rect towns)) QueueTownsClick(towns, TownsPaint.List);
                    return;
                case TownsPaint.List:
                    // The first image is the close X; the row pins follow it.
                    if (TownsImages.Count < 2 || !Visible(TownsImages[1], out _) || !TownsButtons.ContainsKey("Back to Regional desk")) return;
                    Log.Message($"[LivingWorld:test] {TownsPlan} tour list rows={TownsImages.Count - 1} nothing pinned={(!Follows.Is(FollowKind.Town, townsFirstId) ? 1 : 0)}");
                    MarkReady();
                    return;
                case TownsPaint.Pin:
                    if (TownsImages.Count < 2 || !Visible(TownsImages[1], out Rect pin)) return;
                    QueueTownsClick(pin, TownsPaint.Pinned);
                    return;
                default:
                    if (!Follows.Is(FollowKind.Town, townsFirstId)) return;
                    Log.Message($"[LivingWorld:test] {TownsPlan} tour first row pinned id={townsFirstId}; Back not pressed");
                    MarkReady();
                    return;
            }
        }

        private static Rect ToScreen(Rect rect)
        {
            Vector2 min = GUIUtility.GUIToScreenPoint(rect.min), max = GUIUtility.GUIToScreenPoint(rect.max);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static bool Visible(Rect rect, out Rect shown)
        {
            shown = rect;
            return rect.width > 0f && rect.xMin >= Math.Max(0f, townsBounds.xMin) && rect.yMin >= Math.Max(0f, townsBounds.yMin)
                && rect.xMax <= Math.Min(Screen.width, townsBounds.xMax) && rect.yMax <= Math.Min(Screen.height, townsBounds.yMax);
        }
    }

    private static void QueueTownsClick(Rect rectangle, TownsPaint after)
    {
        townsClick = (new Vector2(rectangle.center.x, Screen.height - rectangle.center.y), true);
        townsPaint = after;
    }

    private static void ShowTowns()
    {
        if (!AutoTest.BridgeFiredForTour)
        {
            nextFrame = ShowTowns;
            return;
        }
        CloseDialogs();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        CameraJumper.TryHideWorld();
        var clock = Find.TickManager;
        TimeSpeed speed = clock.CurTimeSpeed;
        Vector3 mouse = Input.mousePosition;
        int followRevision = Follows.Revision;
        var followed = LivingWorldComponent.Instance?.followed.ToList();
        townsFixture = new DealingsFixture();
        HoldTraceFixture(() =>
        {
            watchingTowns = false;
            if (townsClick is { Press: false } click) InputSystem.QueueMouseButton(0, false, click.Position);
            townsClick = null;
            InputSystem.QueueMouseMove(mouse);
            townsDesk?.Close(doCloseSound: false);
            townsDesk = null;
            try { townsFixture.Dispose(); }
            finally
            {
                townsFixture = null;
                if (followed != null)
                {
                    LivingWorldComponent.Instance.followed.Clear();
                    LivingWorldComponent.Instance.followed.AddRange(followed);
                }
                Follows.Revision = followRevision;
                clock.CurTimeSpeed = speed;
            }
        }, TownsPinnedStep);

        try
        {
            if (LivingWorldComponent.Instance == null) throw new InvalidOperationException("SKIP no live simulation");
            clock.CurTimeSpeed = TimeSpeed.Paused;
            townsFixture.SetUp();
            Map home = PlayerDiplomacy.DeskHome() ?? throw new InvalidOperationException("SKIP no home colony");
            var rows = Dialog_Diplomacy.BuildTownRows(townsFixture.Faction, LivingWorldComponent.Instance.ExistingStateFor(townsFixture.Faction), home, out _);
            if (rows.Count == 0) throw new InvalidOperationException("SKIP the faction has no active Surface town");
            townsFirstId = rows[0].Id;
            if (Follows.Is(FollowKind.Town, townsFirstId)) Follows.Toggle(FollowKind.Town, townsFirstId, rows[0].Label);
            townsDesk = townsFixture.OpenDesk();
        }
        catch (InvalidOperationException e) when (e.Message.StartsWith("SKIP ", StringComparison.Ordinal))
        {
            Log.Message($"[LivingWorld:ui] {TownsPlan} {TownsListStep} {e.Message}");
            nextFrame = () => FinishTour(failed: true);
            return;
        }
        townsPaint = TownsPaint.Desk;
    }

    private static void PinTown()
    {
        Expect(townsDesk?.IsOpen == true && townsPaint == TownsPaint.List, "the list did not survive the first capture hold");
        townsPaint = TownsPaint.Pin;
    }
}
