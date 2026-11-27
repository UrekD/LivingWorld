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

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private const string DealingsDetailsStep = DealingsPlan + "-details";
    private const string DealingsBackStep = DealingsPlan + "-back";
    private enum DealingsPaint { Desk, Details, Back, Returned }
    private static DealingsFixture dealingsFixture;
    private static Dialog_Diplomacy dealingsDesk;
    private static DealingsPaint dealingsPaint;
    private static (Vector2 News, Vector2 Offers) dealingsDeskScroll;
    private static string dealingsNews;
    private static string[] dealingsRows;
    private static (Vector2 Position, bool Press)? dealingsClick;
    private static Vector2? dealingsScrollInput;
    private static readonly Dictionary<string, Rect> DealingsLabels = new();
    private static readonly Dictionary<string, Rect> DealingsButtons = new();
    private static readonly List<Rect> DealingsScrollViews = new();
    private static Rect dealingsBounds;
    private static bool watchingDealings;

    [HarmonyPatch]
    private static class DealingsTourHooks
    {
        private static bool Prepare() =>
            (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        [HarmonyPostfix, HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static void Register(bool __runOriginal)
        {
            if (!__runOriginal || steps.Count == 0 || steps[0].name != "map"
                || firstTraceStep < 0 || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
            steps.Insert(endTraceStep++, (DealingsDetailsStep, ShowDealings));
            steps.Insert(endTraceStep++, (DealingsBackStep, ReturnFromDealings));
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static void Focus(Exception __exception)
        {
            if (__exception != null || Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_COMMS_ACCESS_DEALINGS_ONLY") != "1"
                || !steps.Any(s => s.name == DealingsDetailsStep)) return;
            steps.RemoveAll(s => s.name != DealingsDetailsStep && s.name != DealingsBackStep);
            (firstTraceStep, endTraceStep) = (0, steps.Count);
        }

        [HarmonyPrefix, HarmonyPatch("RimWorldWaylith.Imgui.ImguiDispatch", "DispatchInput", MethodType.Normal)]
        private static void SendInput()
        {
            if (dealingsScrollInput is Vector2 position)
            {
                InputSystem.QueueMouseMove(position);
                InputSystem.QueueMouseScroll(new Vector2(0f, -1f), position);
                dealingsScrollInput = null;
            }
            if (dealingsClick is not { } click) return;
            InputSystem.QueueMouseButton(0, click.Press, click.Position);
            dealingsClick = click.Press ? (click.Position, false) : null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Dialog_Diplomacy), nameof(Dialog_Diplomacy.DoWindowContents))]
        private static void BeginRepaint(Dialog_Diplomacy __instance, Rect inRect)
        {
            if (dealingsDesk == null || __instance != dealingsDesk || !waitingForRepaint
                || Event.current?.type != EventType.Repaint) return;
            DealingsLabels.Clear();
            DealingsButtons.Clear();
            DealingsScrollViews.Clear();
            dealingsBounds = ToScreen(inRect);
            watchingDealings = true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Widgets), nameof(Widgets.Label), typeof(Rect), typeof(string))]
        private static void ReadLabel(Rect rect, string label)
        {
            if (watchingDealings && label != null) DealingsLabels[label] = ToScreen(rect);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonText),
            typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?))]
        private static void ReadButton(Rect rect, string label, bool active)
        {
            if (watchingDealings && active) DealingsButtons[label] = ToScreen(rect);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.BeginScrollView))]
        private static void ReadScrollView(Rect outRect, Rect viewRect)
        {
            if (watchingDealings && viewRect.height > outRect.height) DealingsScrollViews.Add(ToScreen(outRect));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Dialog_Diplomacy), nameof(Dialog_Diplomacy.DoWindowContents))]
        private static void EndRepaint(Dialog_Diplomacy __instance)
        {
            if (!watchingDealings || __instance != dealingsDesk) return;
            watchingDealings = false;
            if (dealingsClick != null || dealingsScrollInput != null || nextFrame != null
                || Find.WindowStack.WindowOfType<Dialog_Diplomacy>() != dealingsDesk
                || !Find.WindowStack.GetsInput(dealingsDesk)) return;
            if (dealingsPaint is DealingsPaint.Desk or DealingsPaint.Returned)
            {
                string title = "LW_Dipl_Title".Translate(dealingsFixture.Faction.Name).Resolve();
                if (!Visible(DealingsLabels, title, out _) || !Visible(DealingsButtons, ActionLabel, out Rect action)
                    || !DealingsLabels.ContainsKey(dealingsNews)) return;
                if (dealingsPaint == DealingsPaint.Desk)
                {
                    if (DealingsScrollViews.Count != 2)
                    {
                        nextFrame = () => throw new InvalidOperationException("fixture did not provide scrollable desk news and offers");
                        return;
                    }
                    var offsets = ReadDeskScroll();
                    if (offsets.News.y <= 0f || offsets.Offers.y <= 0f)
                    {
                        // The desk draws news first and offers second.
                        dealingsScrollInput = DealingsInputPoint(DealingsScrollViews[offsets.News.y <= 0f ? 0 : 1]);
                        return;
                    }
                    dealingsDeskScroll = offsets;
                    Witness($"tour before details newsScroll={offsets.News} offersScroll={offsets.Offers}");
                    QueueDealingsClick(action, DealingsPaint.Details);
                    return;
                }
                if (ReadDeskScroll() != dealingsDeskScroll || DealingsButtons.ContainsKey(BackLabel))
                {
                    nextFrame = () => throw new InvalidOperationException("Back changed the desk's news or offer scroll");
                    return;
                }
                Witness($"tour Back repainted same desk={dealingsDesk.ID} and news; newsScroll={dealingsDeskScroll.News} offersScroll={dealingsDeskScroll.Offers}");
                MarkReady();
                return;
            }

            string detailTitle = $"Recent dealings with {dealingsFixture.Faction.Name}";
            if (!Visible(DealingsButtons, BackLabel, out Rect back)) return;
            if (dealingsPaint == DealingsPaint.Back)
            {
                QueueDealingsClick(back, DealingsPaint.Returned);
                return;
            }
            if (!Visible(DealingsLabels, detailTitle, out _) || !Visible(DealingsLabels, Scope, out _)
                || !Visible(DealingsLabels, dealingsRows[0], out Rect negative) || !Visible(DealingsLabels, dealingsRows[1], out Rect positive)
                || negative.yMax > positive.yMin || positive.yMax > back.yMin) return;
            bool warm = DealingsLabels.Keys.Any(l => l.StartsWith("Current standing is ", StringComparison.Ordinal));
            bool cold = DealingsLabels.Keys.Any(l => l.StartsWith("Current relation is ", StringComparison.Ordinal));
            Witness($"tour exact faction={dealingsFixture.Faction.loadID} matching=2 displayed=2 quiet=0 warm={(warm ? 1 : 0)} cold={(cold ? 1 : 0)} detailsOpened=1");
            MarkReady();
        }

        private static Rect ToScreen(Rect rect)
        {
            Vector2 min = GUIUtility.GUIToScreenPoint(rect.min), max = GUIUtility.GUIToScreenPoint(rect.max);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static bool Visible(Dictionary<string, Rect> drawn, string label, out Rect rect) =>
            drawn.TryGetValue(label, out rect) && rect.xMin >= Math.Max(0f, dealingsBounds.xMin)
            && rect.yMin >= Math.Max(0f, dealingsBounds.yMin)
            && rect.xMax <= Math.Min(Screen.width, dealingsBounds.xMax) && rect.yMax <= Math.Min(Screen.height, dealingsBounds.yMax);
    }

    private static void QueueDealingsClick(Rect rectangle, DealingsPaint after)
    {
        dealingsClick = (DealingsInputPoint(rectangle), true);
        dealingsPaint = after;
    }

    private static Vector2 DealingsInputPoint(Rect rect) => new(rect.center.x, Screen.height - rect.center.y);

    private static (Vector2 News, Vector2 Offers) ReadDeskScroll() =>
        (Field<Vector2>(dealingsDesk, "newsScroll"), Field<Vector2>(dealingsDesk, "scroll"));

    private static void ShowDealings()
    {
        if (!AutoTest.BridgeFiredForTour)
        {
            nextFrame = ShowDealings;
            return;
        }
        CloseDialogs();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        CameraJumper.TryHideWorld();
        var comp = TraceContext.Live;
        var clock = Find.TickManager;
        TimeSpeed speed = clock.CurTimeSpeed;
        Vector3 mouse = Input.mousePosition;
        ChronicleLog original = comp?.chronicle;
        dealingsFixture = new DealingsFixture();
        HoldTraceFixture(() =>
        {
            watchingDealings = false;
            if (dealingsClick is { Press: false } click) InputSystem.QueueMouseButton(0, false, click.Position);
            dealingsClick = null;
            dealingsScrollInput = null;
            InputSystem.QueueMouseMove(mouse);
            dealingsDesk?.Close(doCloseSound: false);
            dealingsDesk = null;
            try { dealingsFixture.Dispose(); }
            finally
            {
                dealingsFixture = null;
                if (comp != null) comp.chronicle = original;
                clock.CurTimeSpeed = speed;
            }
        }, DealingsBackStep);

        try
        {
            if (comp == null) throw new InvalidOperationException("SKIP no live simulation");
            clock.CurTimeSpeed = TimeSpeed.Paused;
            dealingsFixture.SetUp();
            Faction faction = dealingsFixture.Faction;
            comp.chronicle = new ChronicleLog
            {
                entries =
                {
                    new ChronicleEntry
                    {
                        id = 1, factionA = faction.loadID, ticksAbs = clock.TicksAbs,
                        defName = "LW_Famine",
                        text = $"Famine has reached several towns of {faction.Name}. Merchants report rising food prices. "
                            + "The worst shortages are in the southern towns, where the last harvest yielded little grain. "
                            + "Caravans bringing food to market have faced long queues outside the gates. "
                            + "Town stewards have opened their storehouses and asked nearby villages for help. "
                            + "Some households are sharing meals while they wait for another shipment. "
                            + "Merchants expect the next wagons at the end of the week, weather permitting. "
                            + "Until then, the smaller markets are opening only in the morning."
                    }
                }
            };
            dealingsFixture.SetCap(11);
            dealingsDesk = dealingsFixture.OpenDesk();
        }
        catch (InvalidOperationException e) when (e.Message.StartsWith("SKIP ", StringComparison.Ordinal))
        {
            Log.Message($"[LivingWorld:ui] {DealingsPlan} {DealingsDetailsStep} {e.Message}");
            nextFrame = () => FinishTour(failed: true);
            return;
        }

        // Use a shorter viewport so the stock offers have room to scroll.
        Rect window = dealingsDesk.windowRect;
        dealingsDesk.windowRect = new Rect(window.x, window.y + 40f, window.width, window.height - 80f);
        dealingsNews = Field<string>(dealingsDesk, "newsReport");
        Expect(dealingsNews != null && dealingsNews.Contains("Famine has reached", StringComparison.Ordinal), "tour desk lacks its exact news fixture");
        dealingsRows = new[]
        {
            dealingsFixture.Row(dealingsFixture.Negative, dealingsFixture.Now - dealingsFixture.Today, -9),
            dealingsFixture.Row(dealingsFixture.Positive, dealingsFixture.Now - 2 * dealingsFixture.Today, 17)
        };
        dealingsPaint = DealingsPaint.Desk;
    }

    private static void ReturnFromDealings()
    {
        Expect(dealingsDesk?.IsOpen == true && dealingsPaint == DealingsPaint.Details, "details did not survive the first capture hold");
        dealingsPaint = DealingsPaint.Back;
    }
}
