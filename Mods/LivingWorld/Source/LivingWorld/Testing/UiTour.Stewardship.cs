using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        private static Dialog_MessageBox stewardshipShot;

        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class StewardshipTour
        {
            private static bool Prepare() =>
                (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                    ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            private static void Postfix(bool __runOriginal)
            {
                if (!__runOriginal || steps is not { Count: > 0 } || steps[0].name != "map"
                    || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
                steps.Insert(endTraceStep++, ("stewardship", ShowStewardship));
            }
        }

        private static void ShowStewardship()
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Stewardship needs a live world");
            var town = Find.WorldObjects.Settlements.First(s => s.Faction is { IsPlayer: false } && Tributaries.LiveClientOwns(s.Faction, s));
            var selected = Find.WorldSelector.SelectedObjects.ToArray();
            bool worldShown = WorldRendererUtility.WorldSelected;
            var speed = Find.TickManager.CurTimeSpeed;
            var harmony = new Harmony("urekd.livingworld.test.uitour.stewardship");
            var draw = AccessTools.Method(typeof(Dialog_MessageBox), nameof(Dialog_MessageBox.DoWindowContents));
            HoldTraceFixture(() =>
            {
                harmony.Unpatch(draw, HarmonyPatchType.Postfix, harmony.Id);
                stewardshipShot?.Close();
                stewardshipShot = null;
                if (worldShown) CameraJumper.TryShowWorld();
                else CameraJumper.TryHideWorld();
                Find.WorldSelector.ClearSelection();
                foreach (var obj in selected.Where(o => o.Spawned)) Find.WorldSelector.Select(obj, playSound: false);
                Find.TickManager.CurTimeSpeed = speed;
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            CameraJumper.TryJumpAndSelect(town);
            int now = SimClock.Now;
            var record = new TributaryRecord { id = int.MaxValue, settlementId = town.ID, clientFactionId = town.Faction.loadID,
                state = TributaryState.Held, heldSinceTicks = 0, rate = TributeRate.Light, payments = 2, paidTotal = 380f,
                missed = 1, lastPaymentTick = now, lastShortTick = now, lastGiftTick = now };
            comp.tributaries.Insert(0, record);
            try { town.GetGizmos().OfType<Command_Action>().Single(g => g.defaultLabel == "LW_Stewardship".Translate()).action(); }
            finally { comp.tributaries.Remove(record); }
            stewardshipShot = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Single(w => w.title == "LW_Stewardship_Title".Translate(town.Label));
            harmony.Patch(draw, postfix: new HarmonyMethod(typeof(UiTour), nameof(ObserveStewardship)));
            string date = GenDate.DateFullStringAt(SimClock.TicksAbs, Vector2.zero);
            ExpectTraceRepaint(stewardshipShot, rows => rows.Single().Contains("Configured levy: Light")
                && rows[0].Contains("Tribute payments (including accepted pods) during this tenure: 2")
                && rows[0].Contains("Last tribute payment: " + date) && rows[0].Contains("Cycles short on silver: 1")
                && rows[0].Contains("Last short cycle: " + date) && rows[0].Contains("Sent a gift on " + date));
        }

        private static void ObserveStewardship(Dialog_MessageBox __instance, Rect inRect, bool __runOriginal)
        {
            if (__runOriginal && __instance != null && ReferenceEquals(__instance, stewardshipShot) && ExpectsTraceRepaint(__instance)
                && Event.current?.type == EventType.Repaint && Text.CalcHeight(__instance.text, inRect.width - 16f) <= inRect.height - inRect.y - 82f)
                TraceRepaint(__instance, new[] { __instance.text.Resolve() });
        }
    }
}
