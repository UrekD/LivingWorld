using System;
using HarmonyLib;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.CommsAccessCallChecks;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private const string PickerStep = "comms-access-call-picker";
    private const string DisabledStep = "comms-access-call-disabled";
    private static CallFixture callTour;

    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class CommsAccessCallTour
    {
        private static bool Prepare() => RequestedPlan == "uitour";

        private static void Postfix(bool __runOriginal)
        {
            if (!__runOriginal || steps is not { Count: > 0 } || steps[0].name != "map" || firstTraceStep < 0
                || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
            steps.Insert(endTraceStep++, (PickerStep, ShowCallPicker));
            steps.Insert(endTraceStep++, (DisabledStep, ShowCallDisabled));
        }

        private static void Finalizer(Exception __exception)
        {
            if (__exception != null || !GenCommandLine.TryGetCommandLineArg("livingworld-tour-group", out string group)
                || group != CommsAccessCallChecks.Plan) return;
            steps.RemoveAll(entry => entry.name != PickerStep && entry.name != DisabledStep);
            (firstTraceStep, endTraceStep) = (0, steps.Count);
        }
    }

    private static void ShowCallPicker()
    {
        CloseDialogs();
        callTour = new CallFixture();
        HoldTraceFixture(() =>
        {
            callTour.Dispose();
            callTour = null;
        }, DisabledStep);
        try { callTour.SetUp(); }
        catch (InvalidOperationException error) when (error.Message.StartsWith("SKIP ", StringComparison.Ordinal))
        {
            Log.Message($"[LivingWorld:ui] {CommsAccessCallChecks.Plan} {PickerStep} {error.Message}");
            nextFrame = () => FinishTour(failed: true);
            return;
        }

        WaitForCallPaint(() => callTour.CardPainted, () =>
        {
            callTour.AssertEnabledAction();
            callTour.Click(callTour.CardAt);
            WaitForCallPaint(() => callTour.PickerReady && !callTour.ClickPending, () =>
            {
                callTour.AssertPicker();
                MarkReady();
            });
        });
    }

    private static void ShowCallDisabled()
    {
        if (callTour == null)
        {
            Log.Message($"[LivingWorld:ui] {CommsAccessCallChecks.Plan} {DisabledStep} SKIP no held picker fixture");
            nextFrame = () => FinishTour(failed: true);
            return;
        }
        callTour.AssertPicker();
        callTour.Click(callTour.CallerAt.Value);
        WaitForCallPaint(() => !callTour.ClickPending, () =>
        {
            callTour.AssertOrderAndGreeting();
            callTour.Power.PowerOn = false;
            callTour.Count("disabled");
            WaitForCallPaint(() => callTour.DisabledPowerPainted, MarkReady);
        });
    }

    private static void WaitForCallPaint(Func<bool> ready, Action proceed)
    {
        nextFrame = () =>
        {
            if (ready()) proceed();
            else if (Time.realtimeSinceStartup < nextAt) WaitForCallPaint(ready, proceed);
        };
    }
}
