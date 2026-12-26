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
    /// <summary>The town tab's garrison summary under the siege and aid flags, and the notable-person row of a populated town.</summary>
    public static partial class UiTour
    {
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class TownGarrisonTour
        {
            private static bool Prepare()
            {
                if (!GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) || plan.NullOrEmpty())
                    plan = Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");
                return plan == "uitour";
            }

            private static void Postfix() => steps.Add(("town-tab-garrison", TownTabGarrison));
        }

        private static void TownTabGarrison()
        {
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = TownTabGarrison;
                return;
            }
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            TimeSpeed speed = Find.TickManager.CurTimeSpeed;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            NoticesChecks.MattersFixture fixture;
            try
            {
                fixture = new NoticesChecks.MattersFixture();
            }
            catch (InvalidOperationException)
            {
                Find.TickManager.CurTimeSpeed = speed;
                Log.Message("[LivingWorld:ui] town-tab-garrison: no market town for the fixture, step skipped");
                return;
            }
            Settlement town = fixture.Town;
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            int now = Find.TickManager.TicksGame;
            // A camp before the town: a warband stood on its tile and besieging, so the garrison summary folds in the siege flag.
            WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, town.Faction, town, town, town.Tile);
            band.siegeUntilTick = now + GenDate.TicksPerDay * 30;
            band.siegeFactionId = town.Faction.loadID;
            if (Sieges.TownLine(life) == null)
            {
                band.Destroy();
                fixture.Dispose();
                Find.TickManager.CurTimeSpeed = speed;
                Log.Message($"[LivingWorld:ui] town-tab-garrison: the staged camp before {town.LabelCap} drew no siege line, step skipped");
                return;
            }
            HoldTraceFixture(() =>
            {
                try { if (band != null && !band.Destroyed) band.Destroy(); }
                catch (Exception e) { Log.Message("[LivingWorld:ui] town-tab-garrison: camp clean-up: " + e.Message); }
                fixture.Dispose();
                Find.TickManager.CurTimeSpeed = speed;
            });
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(town);
            Log.Message($"[LivingWorld:ui] town-tab-garrison: {town.LabelCap}, a camp and an aid request and a notable of its own");
            string siegeExpected = GarrisonExpected(life, 1);
            string aidExpected = GarrisonExpected(life, 2);
            string bothExpected = GarrisonExpected(life, 3);
            string personExpected = PersonExpected(fixture.Order);
            WITab_SettlementLife tab = null;
            void Draw() => AccessTools.Method(typeof(WITab_SettlementLife), "FillTab").Invoke(tab, null);
            void Require(bool ok, string what)
            {
                if (!ok) throw new InvalidOperationException("town-tab-garrison: " + what);
            }
            bool DrewLabel(ProfileGuiSpy spy, string text) => spy.Events.Any(e => e.kind == "label" && e.text == text);

            nextFrame = () =>
            {
                Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
                tab = (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
                tab.marketGroupOpen = false;
                tab.historyGroupOpen = true;
                tab.TradeTourScroll = Vector2.zero;
                CameraJumper.TryJumpAndSelect(town);
                using (var spy = new ProfileGuiSpy())
                {
                    spy.Render(Draw);
                    Require(DrewLabel(spy, bothExpected), $"the besieged, aided town drew no siege+aid garrison summary; painted: {string.Join(" | ", spy.Events.Where(e => e.kind == "label").Select(e => e.text))}");
                    Require(DrewLabel(spy, personExpected), "the town drew no notable-person row");
                }
                // Siege alone: the aid request lifted, the camp still before the town.
                LivingWorldComponent.Instance.aidRequests.Remove(fixture.Aid);
                using (var spy = new ProfileGuiSpy())
                {
                    spy.Render(Draw);
                    Require(DrewLabel(spy, siegeExpected), "the besieged town drew no siege-only garrison summary");
                }
                LivingWorldComponent.Instance.aidRequests.Add(fixture.Aid);
                // Aid alone: the camp withdrawn, the request still open.
                band.siegeUntilTick = -1;
                using (var spy = new ProfileGuiSpy())
                {
                    spy.Render(Draw);
                    Require(DrewLabel(spy, aidExpected), "the aided town drew no aid-only garrison summary");
                }
                band.siegeUntilTick = now + GenDate.TicksPerDay * 30;
                // Scroll the notable row up to the top of the body so the shot shows it beside the summary.
                using (var spy = new ProfileGuiSpy())
                {
                    spy.Render(Draw);
                    var person = spy.Events.FirstOrDefault(e => e.kind == "label" && e.text == personExpected);
                    if (person.text != null) tab.TradeTourScroll = new Vector2(0f, Mathf.Max(0f, person.rect.y - 40f));
                }
                Log.Message("[LivingWorld:ui] town-tab-garrison: the garrison summary takes the siege, the aid and both flags, and a resident notable paints a row");
                nextFrame = null;
            };
        }

        private static string GarrisonExpected(CompSettlementLife s, int flags)
        {
            int garrisonNow = Mathf.RoundToInt(s.garrison);
            string unrest = s.unrest.ToStringPercent();
            string siegeWord = "LW_Tab_Summary_Siege".Translate().Resolve();
            string aidWord = "LW_Tab_Summary_Aid".Translate().Resolve();
            return flags switch
            {
                1 => "LW_Tab_Garrison_Siege".Translate(garrisonNow.Named("GARRISON"), unrest.Named("UNREST"), siegeWord.Named("SIEGE")).Resolve(),
                2 => "LW_Tab_Garrison_Aid".Translate(garrisonNow.Named("GARRISON"), unrest.Named("UNREST"), aidWord.Named("AID")).Resolve(),
                3 => "LW_Tab_Garrison_SiegeAid".Translate(garrisonNow.Named("GARRISON"), unrest.Named("UNREST"), siegeWord.Named("SIEGE"), aidWord.Named("AID")).Resolve(),
                _ => "LW_Tab_Garrison".Translate(garrisonNow, unrest),
            };
        }

        private static string PersonExpected(Figure fig) => "LW_Inspect_Person".Translate(
            fig.name.Named("NAME"), fig.RoleLabel.Named("ROLE"),
            ("LW_People_Status_" + fig.status).Translate().Resolve().Named("STATUS")).Resolve();
    }
}