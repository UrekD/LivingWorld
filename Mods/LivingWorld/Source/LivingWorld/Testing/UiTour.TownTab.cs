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
        static partial void RegisterTownTabTour() => AddTraceStep("town-tab-summary", TownTabSummary);

        /// <summary>town-tab-summary: the town inspect tab keeps its three summary lines above the scroll view and folds every
        /// body row into the Market and History &amp; people groups, which unfold and fold again from real widget input.</summary>
        private static void TownTabSummary()
        {
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = TownTabSummary;
                return;
            }
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Find.AnyPlayerHomeMap;
            // The town the market-advice step picks when it has one, so the demo's before and after shots show the same town.
            Settlement adviceTown = null;
            try { adviceTown = TownMarketAdviceChecks.Pick()?.Settlement; }
            catch (System.InvalidOperationException) { /* no town with a two-row advice: fall back to the nearest */ }
            Settlement town = adviceTown ?? comp?.activeSettlements.Select(c => c.Settlement)
                .OrderBy(x => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.Tile)).FirstOrDefault();
            if (town == null)
            {
                Log.Message("[LivingWorld:ui] town-tab-summary: no active town, step skipped");
                return;
            }
            CompSettlementLife life = town.GetComponent<CompSettlementLife>();
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(town);
            Log.Message($"[LivingWorld:ui] town-tab-summary: {town.LabelCap}");
            string marketGroup = "LW_Tab_MarketGroup".Translate().Resolve();
            string peopleGroup = "LW_Tab_PeopleGroup".Translate().Resolve();
            string marketHeader = "LW_Tab_MarketHeader".Translate().Resolve();
            string foldedMarket = "+ " + marketGroup + ": " + "LW_Tab_MarketGroupHint".Translate().Resolve();
            string foldedPeople = "+ " + peopleGroup + ": " + "LW_Tab_PeopleGroupHint".Translate().Resolve();
            WITab_SettlementLife tab = null;
            void Draw() => AccessTools.Method(typeof(WITab_SettlementLife), "FillTab").Invoke(tab, null);
            void Require(bool ok, string what)
            {
                if (!ok) throw new System.InvalidOperationException("town-tab-summary: " + what);
            }
            int IndexOf(ProfileGuiSpy spy, string kind, string text)
            {
                int at = spy.Events.FindIndex(e => e.kind == kind && e.text == text);
                if (at < 0) throw new System.InvalidOperationException("town-tab-summary: no " + kind + " labelled '" + text + "'");
                return at;
            }
            void Folded(ProfileGuiSpy spy)
            {
                // Folded, the tab paints the title, the three summary lines and the two folded headers, and nothing else:
                // a body row that escaped its group would show up as a seventh label.
                // The Story button draws its caption as a label of its own.
                var labels = spy.Events.Where(e => e.kind == "label").Select(e => e.text).ToList();
                Require(labels.Remove("LW_TownStory_Button".Translate().Resolve()), "the tab drew no Story button");
                Require(labels.Contains(town.LabelCap), "the tab drew no title");
                Require(labels.Contains(foldedMarket) && labels.Contains(foldedPeople),
                    "a folded group header is missing; painted labels: " + string.Join(" | ", labels));
                Require(labels.Count(t => t != foldedMarket && t != foldedPeople) == 4,
                    $"the folded tab painted {labels.Count(t => t != foldedMarket && t != foldedPeople)} rows besides the two headers, expected the title and the three summary lines");
                Require(!labels.Contains(marketHeader), "the folded market drew its header");
            }

            nextFrame = () =>
            {
                Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
                tab = (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
                tab.marketGroupOpen = false;
                tab.historyGroupOpen = false;
                tab.TradeTourScroll = Vector2.zero;
                nextFrame = StageFolded;
            };

            void StageFolded()
            {
                using var spy = new ProfileGuiSpy();
                spy.Render(Draw);
                Folded(spy);
                Log.Message("[LivingWorld:ui] town-tab-summary header: " +
                    string.Join(" | ", spy.Events.Where(e => e.kind == "label").Take(4).Select(e => e.text)));
                spy.ClickAt(spy.Events[IndexOf(spy, "invisible", foldedMarket)].rect, Draw);
                nextFrame = StageMarket;
            }

            void StageMarket()
            {
                using var spy = new ProfileGuiSpy();
                spy.Render(Draw);
                Require(spy.Events.Any(e => e.kind == "label" && e.text == "- " + marketGroup), "the market toggle did not unfold");
                Require(spy.Events.Any(e => e.kind == "label" && e.text == marketHeader), "the unfolded market drew no header");
                Require(spy.Events.Any(e => e.kind == "invisible" && e.text == foldedPeople), "the history toggle vanished with the market");
                spy.ClickAt(spy.Events[IndexOf(spy, "invisible", foldedPeople)].rect, Draw);
                nextFrame = StageHistory;
            }

            void StageHistory()
            {
                using var spy = new ProfileGuiSpy();
                spy.Render(Draw);
                Require(spy.Events.Any(e => e.kind == "label" && e.text == "- " + peopleGroup), "the history toggle did not unfold");
                List<string> expected = WITab_SettlementLife.HistoryRows(comp.chronicle?.entries, life, null);
                int at = IndexOf(spy, "invisible", "- " + peopleGroup);
                var drawn = spy.Events.Skip(at + 1).Where(e => e.kind == "label" && expected.Contains(e.text)).Select(e => e.text).ToList();
                int cursor = 0;
                foreach (string row in expected)
                    if (cursor < drawn.Count && drawn[cursor] == row) cursor++;
                Require(cursor == drawn.Count, "the history rows are not in the sorted order of HistoryRows");
                Require(expected.Count - drawn.Count <= 1, "the history rows lost more than the trade-memory entry");
                Log.Message($"[LivingWorld:ui] town-tab-summary history: {drawn.Count} of {expected.Count} rows painted in order");
                spy.ClickAt(spy.Events[IndexOf(spy, "invisible", "- " + marketGroup)].rect, Draw);
                spy.ClickAt(spy.Events[IndexOf(spy, "invisible", "- " + peopleGroup)].rect, Draw);
                nextFrame = StageRefolded;
            }

            void StageRefolded()
            {
                using var spy = new ProfileGuiSpy();
                spy.Render(Draw);
                Folded(spy);
                Log.Message("[LivingWorld:ui] town-tab-summary: both groups fold and unfold from real widget input, " +
                    "and the folded tab paints nothing but the summary and the two headers");
                nextFrame = null;
            }
        }
    }
}