using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>Starts the world history on the site page and owns the borders-layer time-lapse gate for that run.</summary>
    [HarmonyPatch]
    internal static class LandingHistory
    {
        internal static bool SuppressOpaqueWindow;

        /// <summary>The component the hook started history for: the gate only touches a world the hook owns.</summary>
        private static LivingWorldComponent hookedComp;
        private static Page_SelectStartingSite owner;
        private static int previousStartTick;

        [HarmonyPostfix, HarmonyPatch(typeof(Page_SelectStartingSite), nameof(Page_SelectStartingSite.PostOpen))]
        private static void SitePagePostOpen(Page_SelectStartingSite __instance)
        {
            try
            {
                StartIfGuardsPass(__instance);
            }
            catch (System.Exception e)
            {
                LandingHistory.ClearHook(); // a thrown start must not leave the gate owning a flow it did not start
                bool handedBack = HandBackThrownStart(LivingWorldComponent.Instance);
                LWLog.Error($"[LivingWorld:prelanding] the site-page hook failed ({e.GetBaseException().Message}); " +
                    (handedBack ? "the history stays on the first-live-tick path" : "the history does not run again in this world"));
            }
        }

        /// <summary>A start that threw before its first day simulated nothing: its state goes, the clock is the game's own again and
        /// the first live tick may start the history. False when days were simulated: nothing may run over them.</summary>
        internal static bool HandBackThrownStart(LivingWorldComponent comp)
        {
            if (comp == null || !WorldHistory.DropUnstarted()) return false;
            HistoryTimeLapse.ResetRunState();
            SimClock.LeaveLandingBase(0);
            comp.historyDone = false;
            return true;
        }

        /// <summary>The world whose player chose to land although its history failed (null: none did).</summary>
        internal static LivingWorldComponent LandAnyway;

        // Both Next paths gate on CanDoNext: the page never starts the landing over a running history, nor over a failed one before
        // the player said so; a refusal always says why. Vanilla's own refusals come first, with vanilla's messages.
        [HarmonyPostfix, HarmonyPatch(typeof(Page_SelectStartingSite), "CanDoNext")]
        private static void SitePageNoNextWhileHistory(Page_SelectStartingSite __instance, ref bool __result)
        {
            if (!__result) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (WorldHistory.Running)
            {
                __result = false;
                MessageLines.Send("LW_HistoryNextWait".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            if (!WorldHistory.Failed && !(comp?.historyFailed ?? false)) return;
            if (comp != null && ReferenceEquals(LandAnyway, comp)) return;
            __result = false;
            if (Find.WindowStack.WindowOfType<Dialog_HistoryFailed>() == null) Find.WindowStack.Add(new Dialog_HistoryFailed(__instance, comp));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Page_SelectStartingSite), nameof(Page_SelectStartingSite.PostClose))]
        private static void SitePagePostClose(Page_SelectStartingSite __instance)
        {
            if (!ReferenceEquals(owner, __instance) || !Hooked || !WorldHistory.Running) return;
            WorldHistory.ResetAbandoned();
            SimClock.LeaveLandingBase(0);
            Find.TickManager.gameStartAbsTick = previousStartTick;
        }

        private static void StartIfGuardsPass(Page_SelectStartingSite page)
        {
            if (LivingWorldMod.PreparingForRemoval) return;
            if (LivingWorldComponent.TestNoSim) return;
            if (!LivingWorldStartup.SimulationReady) return;
            if (!LivingWorldMod.Settings.historyBeforeLanding) return;
            if (Current.Game == null || Find.World == null || Find.TickManager == null) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || comp.world != Find.World) return;
            if (comp.historyDone || comp.historyFailed) return;
            WorldHistory.ResetStaleRun();
            if (WorldHistory.Running || WorldHistory.Failed) return;
            HistoryTimeLapse.ResetRunState();
            hookedComp = null;
            // The page has just picked a random tile, and the game's clock follows it. The history runs on a clock of its own, so the
            // past of a seed is the same whatever tile was picked; LandingSettle dates it from the landing. The engine's own start
            // tick gets that clock too (readers of TickManager.TicksAbs); the landing sets it again for the chosen tile.
            previousStartTick = Find.TickManager.gameStartAbsTick;
            SimClock.HoldLandingBase();
            Find.TickManager.gameStartAbsTick = SimClock.LandingBaseTicksAbs;
            int requested = LivingWorldMod.Settings.historyYears;
            bool started;
            try
            {
                SuppressOpaqueWindow = HistoryTimeLapse.EffectiveMode != HistoryTimeLapseMode.Off;
                // Own the run before either driver starts: the synchronous driver notifies the layer during the call.
                hookedComp = comp;
                owner = page;
                started = comp.StartHistoryForLanding();
            }
            finally
            {
                SuppressOpaqueWindow = false; // the flag must never leak into another flow's window choice
            }
            if (!started)
            {
                ClearHook(); // the start was refused: the gate must never touch another flow
                SimClock.LeaveLandingBase(0);
                LWLog.Message($"[LivingWorld:prelanding] the history ({requested} years requested) did not start on the site page");
                return;
            }
            LWLog.Message($"[LivingWorld:prelanding] the history ({requested} years requested) started on the site page; time-lapse {HistoryTimeLapse.EffectiveMode}");
        }

        /// <summary>true while the hook owns a pre-landing run of the current world (the gate's entry condition).</summary>
        internal static bool Hooked => hookedComp != null
            && ReferenceEquals(hookedComp, LivingWorldComponent.Instance)
            && ReferenceEquals(hookedComp.world, Find.World);

        /// <summary>Drops the hook: a later flow is never gated by it.</summary>
        internal static void ClearHook()
        {
            hookedComp = null;
            owner = null;
        }

        /// <summary>Test: establishes the ownership the site-page hook establishes before the driver starts.</summary>
        internal static void TestEstablishHook(LivingWorldComponent comp) => hookedComp = comp;
    }

    /// <summary>Next on the site page of a world whose history failed: back to generate another one, or land in this one without
    /// the simulation (the component's failure mark keeps it off).</summary>
    internal sealed class Dialog_HistoryFailed : Dialog_MessageBox
    {
        internal Dialog_HistoryFailed(Page_SelectStartingSite page, LivingWorldComponent comp) : base("LW_HistoryFailedText".Translate(),
            "LW_HistoryFailedBack".Translate(), () => AccessTools.Method(typeof(Page), "DoBack").Invoke(page, null),
            "LW_HistoryFailedLand".Translate(), () => Land(page, comp), "LW_HistoryFailedTitle".Translate())
        {
        }

        private static void Land(Page_SelectStartingSite page, LivingWorldComponent comp)
        {
            LandingHistory.LandAnyway = comp;
            page.OnAcceptKeyPressed(); // Next again, now with the player's word
        }
    }

    /// <summary>The borders-layer time-lapse gate for a hooked pre-landing history: throttled per wall clock, Light
    /// batched per <c>historyTimeLapseYears</c> of history, Off never notifies.</summary>
    internal static class HistoryTimeLapse
    {
        internal const int RedrawEveryMs = 250;

        /// <summary>Light redraws at least this often over a history, however short.</summary>
        private const int LightRedraws = 8;

        private static long lastNotifyMs;
        private static int lastLightBucket = -1;
        private static HistoryTimeLapseMode runMode;

        /// <summary>Gate decisions, allowed notifies and self-throttles of the hooked run.</summary>
        internal static int StatDecisions, StatAllowed, StatDowngrades;

        /// <summary>The mode this run gates by: the stored one while no run is hooked, the run's own (possibly
        /// downgraded) one while it is, so a Full-to-Light self-throttle persists across calls and reaches the replay.</summary>
        internal static HistoryTimeLapseMode EffectiveMode =>
            LandingHistory.Hooked ? runMode : LivingWorldMod.Settings.historyTimeLapse;

        /// <summary>The run's own mode, kept after the run ends (until the next reset).</summary>
        internal static HistoryTimeLapseMode RunMode => runMode;

        internal static void ResetRunState()
        {
            lastNotifyMs = 0;
            lastLightBucket = -1;
            runMode = LivingWorldMod.Settings.historyTimeLapse;
            StatDecisions = 0;
            StatAllowed = 0;
            StatDowngrades = 0;
        }

        /// <summary>The days between two Light redraws: the player's years, or an eighth of a history too short for them.</summary>
        internal static int LightStepDays(int years, int totalDays) =>
            System.Math.Max(1, System.Math.Min(System.Math.Max(1, years) * GenDate.DaysPerYear, totalDays / LightRedraws));

        /// <summary>Whether the borders layer may be told about a newly published picture right now.</summary>
        internal static bool AllowNotify()
        {
            if (!LandingHistory.Hooked) return true;
            if (!WorldHistory.Running) return true; // the run ended: Tail's final picture must pass
            StatDecisions++;
            HistoryTimeLapseMode mode = runMode;
            if (mode == HistoryTimeLapseMode.Off) return false; // zero work: the layer is never dirtied
            if (WorldHistory.Skipping) return false; // the player waits for the end, not for the map
            long now = System.Environment.TickCount64;
            if (mode == HistoryTimeLapseMode.Full)
            {
                WorldDrawLayer_LWBorders layer = Find.World?.grid?.Surface?.GetLayer<WorldDrawLayer_LWBorders>();
                if (layer != null && layer.LastRegenMs > RedrawEveryMs)
                {
                    runMode = HistoryTimeLapseMode.Light;
                    StatDowngrades++;
                    LWLog.Message($"[LivingWorld:prelanding] time-lapse: a redraw cost {layer.LastRegenMs:F0} ms (over the {RedrawEveryMs} ms budget); Full downgraded to Light for this run");
                }
            }
            if (now - lastNotifyMs < RedrawEveryMs) return false;
            if (runMode == HistoryTimeLapseMode.Light)
            {
                int bucket = WorldHistory.ProgressDays / LightStepDays(LivingWorldMod.Settings.historyTimeLapseYears, WorldHistory.ProgressTotalDays);
                if (bucket == lastLightBucket) return false;
                lastLightBucket = bucket;
            }
            lastNotifyMs = now;
            StatAllowed++;
            return true;
        }
    }
}