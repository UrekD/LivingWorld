using System;
using System.Collections.Generic;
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
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class NoticesMattersTour
        {
            private static bool Prepare()
            {
                if (!GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) || plan.NullOrEmpty())
                    plan = Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");
                return plan == "uitour";
            }

            private static void Postfix()
            {
                steps.Insert(endTraceStep, ("notices-matters", () => ShowNoticesMatters(settingsOff: false)));
                steps.Insert(endTraceStep + 1, ("notices-matters-unavailable", () => ShowNoticesMatters(settingsOff: true)));
                steps.Add(("notices-matters-overflow", ShowNoticesMattersOverflow));
            }
        }

        private static void ShowNoticesMatters(bool settingsOff)
        {
            // The focused tour advances the opening incidents even while paused. Let those finish before caching the rows.
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = () => ShowNoticesMatters(settingsOff);
                return;
            }
            CloseDialogs();
            CameraJumper.TryHideWorld();
            TimeSpeed speed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                Find.TickManager.CurTimeSpeed = speed;
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            var window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() ?? throw new InvalidOperationException("Chronicle did not open");
            window.SelectPage(1);
            var page = (Page_Region)Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[1];
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            const int id = NoticesChecks.MattersFixture.Id;
            // The paused page retains its resolved rows. Release the live records before returning to the game loop.
            using (var fixture = new NoticesChecks.MattersFixture())
            {
                fixture.Aid.renewed = true;
                if (settingsOff) LivingWorldMod.Stored.marketPrices = LivingWorldMod.Stored.figures = false;
                page.Refresh(comp.chronicle, Find.TickManager.TicksGame, UnityEngine.Time.realtimeSinceStartup);
            }
            if (comp.aidRequests.Any(r => r.id == id) || comp.figures.Any(f => f.id == id))
                throw new InvalidOperationException("Synthetic notices matters remain in the world");
            Matter sale = page.matters.Find(m => m.kind == MatterKind.Aid && m.sortId == id && m.groupHeader != null);
            Matter handover = sale?.groupedAfter.Find(m => m.kind == MatterKind.Commission && m.sortId == id);
            if (handover == null)
                throw new InvalidOperationException("The notices tour did not group the Region actions");
            Log.Message($"[LivingWorld:ui] notices matters (live fixture absent): {sale.groupHeader} | {sale.what} | {handover.what}");
        }

        /// <summary>The Region tab's open-matters badge with the Chronicle open on another page, then Show all revealing the tail.
        /// The staged matters stay until the fixture is released, so the step's shot shows the uncapped list.</summary>
        private static void ShowNoticesMattersOverflow()
        {
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = ShowNoticesMattersOverflow;
                return;
            }
            CloseDialogs();
            CameraJumper.TryHideWorld();
            TimeSpeed speed = Find.TickManager.CurTimeSpeed;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int now = Find.TickManager.TicksGame;
            var fixture = new NoticesChecks.MattersFixture();
            int target = Tuning.T.regionMattersMax + 5;
            var staged = new List<AidRequest>();
            // Requests of one town for one good are one matter on the page, so every extra needs a pair of its own.
            var pairs = new Queue<(Settlement town, CommodityDef good)>(
                from good in Commodities.All
                where good != Commodities.Of(ThingDefOf.MealSimple)
                from life in comp.activeSettlements
                where life.Active && life.Settlement.Spawned && life.Settlement.Faction != null && !life.Settlement.Faction.HostileTo(Faction.OfPlayer)
                select (life.Settlement, good));
            bool held = false;
            try
            {
                // Every extra differs in town or commodity, amount and deadline, so the shot shows distinct matters.
                for (int round = 0; round < 3; round++)
                {
                    int missing = target - LivingWorld.OpenMatters.BuildRegionUnits(now).Count;
                    if (missing <= 0) break;
                    for (int k = 0; k < missing; k++)
                    {
                        if (!pairs.TryDequeue(out var pair))
                            throw new InvalidOperationException($"No town and good left for the overflow fixture after {staged.Count} requests");
                        int n = staged.Count;
                        var extra = new AidRequest { id = -2000 - round * 100 - k, settlementId = pair.town.ID,
                            issuerFactionId = pair.town.Faction.loadID, settlementName = "Overflow cue fixture",
                            commodity = pair.good, wanted = 120 + 45 * n, delivered = 0,
                            deadlineTicks = now + GenDate.TicksPerDay * (1 + n % 6) };
                        comp.aidRequests.Add(extra);
                        staged.Add(extra);
                    }
                }
                int units = LivingWorld.OpenMatters.BuildRegionUnits(now).Count;
                if (units <= Mathf.Max(1, Tuning.T.regionMattersMax))
                    throw new InvalidOperationException($"The overflow fixture left only {units} matters for a cap of {Tuning.T.regionMattersMax}");
                Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
                var window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() ?? throw new InvalidOperationException("Chronicle did not open");
                window.SelectPage(0); // the badge must be fresh while the Region page is not the one shown
                var page = (Page_Region)Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[1];
                Traverse.Create(window).Field("badgeAt").SetValue(-999f); // the window's own throttle may still hold a pre-staging count
                string expected = page.Label + " (" + units + ")";
                using (var tabs = new TabLabelSpy())
                {
                    tabs.Run(() => window.DoWindowContents(new Rect(0f, 0f, 1010f, 684f)));
                    if (!tabs.Labels.Contains(expected))
                        throw new InvalidOperationException($"The strip drew {string.Join(" | ", tabs.Labels)}; expected the Region tab \"{expected}\"");
                }
                window.SelectPage(1);
                var body = new Rect(0f, 0f, 930f, 620f);
                using var spy = new ProfileGuiSpy();
                spy.Render(() => page.Draw(body));
                int capped = page.matters.Count;
                if (capped >= units) throw new InvalidOperationException($"The Region page started uncapped ({capped} of {units})");
                // Walk to the final page through the pager's own buttons: it carries no "more", yet Show all must
                // still offer there (the earlier pages' rows stay hidden until it is used).
                for (int guard = 0; page.mattersMore > 0; guard++)
                {
                    if (guard >= 16) throw new InvalidOperationException("Turning through the matters pages never arrived");
                    var next = spy.Events.FirstOrDefault(e => e.kind == "button" && e.text != null && e.text.StartsWith("Show more", StringComparison.Ordinal));
                    if (next.text == null) throw new InvalidOperationException("The Region page drew no Show more button mid-list");
                    spy.ClickAt(next.rect, () => page.Draw(body));
                }
                var showAll = spy.Events.FirstOrDefault(e => e.kind == "button" && e.text != null && e.text.StartsWith("Show all", StringComparison.Ordinal));
                if (showAll.text == null) throw new InvalidOperationException("The final matters page hid the Show all button with earlier rows still hidden");
                spy.ClickAt(showAll.rect, () => page.Draw(body));
                if (page.matters.Count != units || page.mattersMore != 0)
                    throw new InvalidOperationException($"Show all left {page.matters.Count} of {units} rows (more {page.mattersMore})");
                HoldTraceFixture(() =>
                {
                    foreach (AidRequest r in staged) comp.aidRequests.Remove(r);
                    fixture.Dispose();
                    Find.TickManager.CurTimeSpeed = speed;
                });
                held = true;
                Log.Message($"[LivingWorld:ui] notices matters overflow: {units} matters over a cap of {Tuning.T.regionMattersMax}; badge \"{expected}\"; show-all {capped} -> {page.matters.Count}");
            }
            finally
            {
                if (!held) // a failed assertion must not leak the fixture into the live world
                {
                    foreach (AidRequest r in staged) comp.aidRequests.Remove(r);
                    fixture.Dispose();
                    Find.TickManager.CurTimeSpeed = speed;
                }
            }
        }

        /// <summary>Records the tab labels a headless strip draw constructs.</summary>
        internal sealed class TabLabelSpy : IDisposable
        {
            private readonly Harmony hook = new("urekd.livingworld.test.tablabels");
            private static TabLabelSpy observing;
            internal readonly List<string> Labels = new();

            internal TabLabelSpy() =>
                hook.Patch(AccessTools.Constructor(typeof(TabRecord), new[] { typeof(string), typeof(Action), typeof(bool) }),
                    postfix: new HarmonyMethod(typeof(TabLabelSpy), nameof(Ctor)));

            private static void Ctor(string label, Action clickedAction, bool selected)
            {
                if (observing != null) observing.Labels.Add(label);
            }

            internal void Run(Action draw)
            {
                var saved = Event.current;
                observing = this;
                Labels.Clear();
                try
                {
                    Event.current = new Event { rawType = EventType.Repaint, type = EventType.Repaint, mousePosition = new Vector2(-1f, -1f) };
                    draw();
                }
                finally
                {
                    observing = null;
                    Event.current = saved;
                }
            }

            public void Dispose()
            {
                observing = null;
                hook.UnpatchAll(hook.Id);
            }
        }
    }
}
