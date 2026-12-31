using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class AuditMarkets
    {
        private static bool Prepare() => AuditSettings.Prepare();

        private static void Postfix()
        {
            // In the tour's first world, whose home is always the same. The landing picks its site at random, and from some sites no market that needs a title can be reached.
            steps.Insert(steps.FindIndex(s => s.name == "prelanding-chain"), ("audit-market", () =>
            {
                CloseDialogs();
                Find.MainTabsRoot.EscapeCurrentTab(false);
                Display(new MarketPreview { tip = new ActiveTip(new TipSignal(AgencyChecks.AuditMarketTip())) });
            }));
            // Here for the same reason: from some sites every friendly town is too far away to send word of its fair.
            steps.Insert(steps.FindIndex(s => s.name == "prelanding-chain"), ("audit-fair-off", () =>
            {
                CloseDialogs();
                Find.MainTabsRoot.EscapeCurrentTab(false);
                ChoiceLetter opening = null;
                NoticesChecks.FairReceipts(letter => opening = letter);
                HoldTraceFixture(() => CloseDialogs());
                opening.OpenLetter();
            }));
            steps.Add(("audit-stock-off", () => ShowPage(6)));
            steps.Add(("audit-orbit", () =>
            {
                if (!ModsConfig.OdysseyActive)
                {
                    Log.Message("[LivingWorld:ui] M3 SKIP Odyssey unavailable");
                    return;
                }
                CloseDialogs();
                Find.MainTabsRoot.EscapeCurrentTab(false);
                Display(new MarketPreview { orbital = AuditMChecks.OrbitalHome() });
            }));
            steps.Add(("audit-private", SelectParties));
        }

        private static void Display(MarketPreview preview)
        {
            HoldTraceFixture(() =>
            {
                preview.Close(false);
                if (!preview.painted) throw new InvalidOperationException("M1/M3 missing market repaint");
            });
            Find.WindowStack.Add(preview);
        }

        private sealed class MarketPreview : Window
        {
            internal Map orbital;
            internal ActiveTip tip;
            internal bool painted;
            public override Vector2 InitialSize => new(1080f, 740f);
            public override void DoWindowContents(Rect rect)
            {
                if (Event.current.type != EventType.Repaint) return;
                if (tip != null)
                {
                    if (tip.DrawTooltip(new Vector2(40, 40)) <= 0) throw new InvalidOperationException("M1 empty tooltip");
                }
                else
                {
                    var previous = Page_Markets.View;
                    try
                    {
                        Page_Markets.View = Page_Markets.MarketsView.Prices;
                        AuditMChecks.CheckDistances(orbital, home =>
                        {
                            float h = rect.height / 4;
                            float y = home == null ? 0 : h * 2;
                            Paint(new Page_Settlements(), new Rect(0, y, rect.width, h), home);
                            Paint(new Page_Markets(), new Rect(0, y + h, rect.width, h), home);
                        });
                    }
                    finally { Page_Markets.View = previous; }
                }
                painted = true;
            }

            private static void Paint(ChroniclePage page, Rect rect, Map home)
            {
                DistanceCells.count = 0;
                DistanceCells.expected = home;
                DistanceCells.drawing = true;
                try { page.Draw(rect); }
                finally { DistanceCells.drawing = false; DistanceCells.expected = null; }
                if (DistanceCells.count == 0) throw new InvalidOperationException("M3 no distances drawn on " + page.Label);
            }
        }

        [HarmonyPatch(typeof(Page_Settlements), nameof(Page_Settlements.DistanceText))]
        private static class DistanceCells
        {
            private static bool Prepare() => AuditSettings.Prepare();
            internal static Map expected;
            internal static bool drawing;
            internal static int count;
            private static void Postfix(Map home, Settlement town, string __result)
            {
                if (!drawing) return;
                if (home != expected || __result != (expected == null ? "—" : Find.WorldGrid.ApproxDistanceInTiles(expected.Tile, town.Tile).ToString("F0")))
                    throw new InvalidOperationException("M3 distance mismatch");
                count++;
            }
        }

        private static void ShowPage(int index)
        {
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(false);
            bool enabled = LivingWorldMod.Stored.marketPrices;
            var old = Page_Markets.View;
            HoldTraceFixture(() =>
            {
                LivingWorldMod.Stored.marketPrices = enabled;
                Page_Markets.View = old;
                Find.MainTabsRoot.EscapeCurrentTab(false);
            });
            LivingWorldMod.Stored.marketPrices = false;
            Page_Markets.View = Page_Markets.MarketsView.Prices;
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>().SelectPage(index);
        }

        internal static WorldParty watched;
        internal static int lines, observed;
        private static void SelectParties()
        {
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(false);
            var home = (Settlement)Neighbourhood.Home.Parent;
            var origin = LivingWorldComponent.Instance.activeSettlements.First(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer)
                && Find.WorldReachability.CanReach(x.Settlement.Tile, home.Tile)).Settlement;
            var old = (Prefs.DevMode, Find.TickManager.CurTimeSpeed);
            var parties = new List<WorldParty>();
            observed = 0;
            HoldTraceFixture(() =>
            {
                watched = null;
                Find.WorldSelector.ClearSelection();
                (Prefs.DevMode, Find.TickManager.CurTimeSpeed) = old;
                foreach (var p in parties) p.Disband();
                if (observed != 4) throw new InvalidOperationException($"M4 observed {observed} of four selection paths");
            });
            Prefs.DevMode = false;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            foreach (var kind in new[] { LWPartyDefOf.LW_Settlers, LWPartyDefOf.LW_WarBand, LWPartyDefOf.LW_WarBand, LWPartyDefOf.LW_WarBand })
            {
                var p = WorldParty.Launch(kind, origin.Faction, origin, home);
                parties.Add(p);
                if (parties.Count == 2) p.mission = Camps.Camp;
                if (parties.Count == 3) p.mission = Camps.ClearCamp;
                if (parties.Count == 4) p.DiscloseMarch(home);
                p.StepForTest();
                if (Traverse.Create(p).Field("path").GetValue<List<PlanetTile>>() is not { Count: > 0 })
                    throw new InvalidOperationException("M4 missing fixture path");
            }
            void SelectNext()
            {
                if (observed == 4) return;
                if (watched != parties[observed])
                {
                    watched = parties[observed];
                    Find.WorldSelector.ClearSelection();
                    CameraJumper.TryJumpAndSelect(watched);
                }
                nextFrame = SelectNext;
            }
            SelectNext();
        }
    }

    [HarmonyPatch(typeof(WorldParty), nameof(WorldParty.DrawExtraSelectionOverlays))]
    private static class AuditSelection
    {
        private static bool Prepare() => AuditSettings.Prepare();
        internal static bool counting;
        private static void Prefix(WorldParty __instance)
        {
            counting = __instance == AuditMarkets.watched && AuditMarkets.observed < 4;
            AuditMarkets.lines = 0;
        }

        private static void Finalizer(WorldParty __instance)
        {
            if (!counting) return;
            counting = false;
            int index = AuditMarkets.observed;
            bool expected = index == 3;
            if (__instance.PublicGoal != expected || (AuditMarkets.lines > 0) != expected)
                throw new InvalidOperationException($"M4 selection {index}, lines={AuditMarkets.lines}");
            // Isolate this party in the real renderer, including its material overload of DrawWorldLineBetween.
            var marks = Find.WorldGrid.Surface.GetLayer<WorldDrawLayer_LWOverlayMarks>();
            int segments;
            AuditOverlay.counting = true;
            AuditOverlay.subject = __instance;
            AuditOverlay.lines = 0;
            try { segments = marks.DrawLines(true, 10000, __instance.kind); }
            finally { AuditOverlay.counting = false; AuditOverlay.subject = null; }
            if ((segments > 0) != expected || AuditOverlay.lines != segments)
                throw new InvalidOperationException($"M4 overlay {index}, segments={segments}, calls={AuditOverlay.lines}");
            Log.Message($"[LivingWorld:ui] M4 selection {index}, lines={AuditMarkets.lines} overlay={segments}");
            AuditMarkets.observed++;
            AuditMarkets.watched = null;
        }
    }

    [HarmonyPatch(typeof(GenDraw), nameof(GenDraw.DrawWorldLineBetween), typeof(Vector3), typeof(Vector3), typeof(float))]
    private static class AuditLines
    {
        private static bool Prepare() => AuditSettings.Prepare();
        private static void Prefix()
        {
            if (AuditSelection.counting) AuditMarkets.lines++;
        }
    }

    [HarmonyPatch(typeof(WorldDrawLayer_LWOverlayMarks), "WantsLine")]
    private static class AuditOverlay
    {
        private static bool Prepare() => AuditSettings.Prepare();
        internal static bool counting;
        internal static WorldParty subject;
        internal static int lines;
        private static bool Prefix(WorldParty p) => !counting || p == subject;
    }

    [HarmonyPatch(typeof(GenDraw), nameof(GenDraw.DrawWorldLineBetween), typeof(Vector3), typeof(Vector3), typeof(Material), typeof(float))]
    private static class AuditOverlayCalls
    {
        private static bool Prepare() => AuditSettings.Prepare();
        private static void Prefix()
        {
            if (AuditOverlay.counting) AuditOverlay.lines++;
        }
    }
}
