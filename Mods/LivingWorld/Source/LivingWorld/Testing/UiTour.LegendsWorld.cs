using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The Legends page's world view on the tour (specs/legends-page.md §5): peoples, ages with major only, a link to a faction's card, and the "now" panel. The fixture is an
    /// injected list (the world's own records are never touched; the end of the tour checks that) and, for the last step, a seeded town and grievance put back afterwards.
    /// </summary>
    public static partial class UiTour
    {
        private const string LegendsStep = "chronicle-legends-world", LegendsAgesStep = LegendsStep + "-ages", LegendsLinkStep = LegendsStep + "-link", LegendsNowStep = LegendsStep + "-now", LegendsDetailStep = LegendsStep + "-detail";

        // What the steps share: the live peoples the fixture names, the injected records, and what puts the seeded state back.
        private static List<Faction> legendsPeoples;
        private static List<LegendRecord> legendsRecords;
        private static readonly List<Action> legendsUndo = new List<Action>();

        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class LegendsWorldTour
        {
            internal static bool PrepareForTour() =>
                (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                    ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            private static bool Prepare() => PrepareForTour();

            private static void Postfix(bool __runOriginal)
            {
                if (!__runOriginal || steps.Count == 0 || steps[0].name != "map" || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
                steps.Insert(endTraceStep++, (LegendsStep, ShowLegendsWorld));
                steps.Insert(endTraceStep++, (LegendsAgesStep, ShowLegendsAges));
                steps.Insert(endTraceStep++, (LegendsLinkStep, ClickLegendsLink));
                steps.Insert(endTraceStep++, (LegendsNowStep, ShowLegendsNow));
                steps.Insert(endTraceStep++, (LegendsDetailStep, ShowLegendsDetail));
            }
        }

        /// <summary>
        /// LIVINGWORLD_TOUR_LEGENDS_ONLY=1: the tour is the map step and these four (the full tour is an hour on a loaded box, and a step before them that times out hides them).
        /// Runs after every other tour's Build postfix, so the ranges they moved are the ones trimmed.
        /// </summary>
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class LegendsOnlyTour
        {
            private static bool Prepare() => Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_LEGENDS_ONLY") == "1" && LegendsWorldTour.PrepareForTour();

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(bool __runOriginal)
            {
                if (!__runOriginal || steps.Count == 0 || steps[0].name != "map") return;
                steps.RemoveAll(s => s.name != "map" && !s.name.StartsWith(LegendsStep, StringComparison.Ordinal));
                (firstTraceStep, endTraceStep) = (1, steps.Count);
            }
        }

        private static int legendsRepaints;

        /// <summary>True from the second matching repaint on: the first can still be on its way to the screen when the shot is taken, the second is after a frame that showed it whole.</summary>
        private static bool SecondRepaint() => ++legendsRepaints >= 2;

        private static (MainTabWindow_Chronicle window, Page_Legends page) LegendsPage()
        {
            var window = (MainTabWindow_Chronicle)DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle").TabWindow;
            var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            return (window, pages.OfType<Page_Legends>().Single());
        }

        /// <summary>About fourteen records over three hundred years on real peoples (so links draw) and two fallen ones (so they do not).</summary>
        private static List<LegendRecord> LegendsFixture(List<Faction> p, int now)
        {
            const int goneA = 900001, goneB = 900002;
            LegendRecord R(int id, int ago, LegendKind kind, int a, int b, string nameA, string nameB, string detail = null, string place = null) => new LegendRecord
            {
                id = id, year = now - ago, day = (byte)(id * 7 % 60), kind = kind, factionA = a, factionB = b, nameA = nameA, nameB = nameB, detail = detail, place = place,
                weight = LegendRecords.WeightOf(kind),
            };
            var records = new List<LegendRecord>
            {
                R(1, 300, LegendKind.Rise, p[0].loadID, -1, p[0].Name, null, "arrival"),
                R(2, 290, LegendKind.Era, -1, -1, "Age of Iron", null, "shift"),
                R(3, 270, LegendKind.Dynasty, p[0].loadID, -1, p[0].Name, "Hale", "Vane"),
                R(4, 250, LegendKind.Rise, p[1].loadID, p[0].loadID, p[1].Name, p[0].Name, "split"),
                R(5, 230, LegendKind.War, p[0].loadID, p[1].loadID, p[0].Name, p[1].Name, "towns:2"),
                R(6, 215, LegendKind.Collapse, goneA, -1, "Old Marrow", null, "towns:3"),
                R(7, 210, LegendKind.DarkAge, goneA, -1, "Old Marrow", null, "years:30"),
                R(8, 190, LegendKind.Fall, goneA, p[0].loadID, "Old Marrow", p[0].Name, "Conquered"),
                R(9, 170, LegendKind.Era, -1, -1, "Age of Ash", null, "dark"),
                R(10, 150, LegendKind.Dynasty, p[0].loadID, -1, p[0].Name, "Vane", "Orrin"),
                R(11, 120, LegendKind.War, p[2].loadID, p[1].loadID, p[2].Name, p[1].Name, "years:7"),
                R(12, 100, LegendKind.Era, -1, -1, "Age of Grain", null, "golden"),
                R(13, 80, LegendKind.Fall, goneB, p[2].loadID, "Westmark", p[2].Name, "Razed"),
                R(14, 40, LegendKind.Dynasty, p[1].loadID, -1, p[1].Name, "Corvane", "Ashby"),
                R(15, 10, LegendKind.Era, -1, -1, "Age of Rails", null, "shift"),
            };
            // The detail step expands this record's named pair (the row's button does the same through the view).
            LegendRecord pair = records.First(r => r.id == 10);
            pair.outgoingRuler = "Reginald Vane";
            pair.incomingRuler = "Edmund Haleworth";
            return records;
        }

        private static void ShowLegendsWorld()
        {
            legendsRepaints = 0;
            // The focused tour can start while the harness is still driving early ticks.
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = ShowLegendsWorld;
                return;
            }
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Legends tour requires a live world");
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            legendsPeoples = comp.factionStates.Select(s => s?.faction).Where(f => f != null && FactionNews.IsLive(comp, f)).Take(3).ToList();
            if (legendsPeoples.Count < 3) throw new InvalidOperationException("Legends tour SKIP: fewer than three living peoples");
            legendsRecords = LegendsFixture(legendsPeoples, LegendRecords.YearNow());
            var (window, page) = LegendsPage();
            var saved = (count: comp.legends.Count, next: comp.nextLegendId, sig: string.Join(";", comp.legends.Select(r => r.id + ":" + r.year + ":" + r.kind)));
            var speed = Find.TickManager.CurTimeSpeed;
            legendsUndo.Clear();
            HoldTraceFixture(() =>
            {
                try { Find.MainTabsRoot.EscapeCurrentTab(playSound: false); }
                finally
                {
                    Page_Legends.injected = null;
                    page.OnWindowOpen();
                    for (int i = legendsUndo.Count - 1; i >= 0; i--) legendsUndo[i]();
                    legendsUndo.Clear();
                    Find.TickManager.CurTimeSpeed = speed;
                }
                if (comp.legends.Count != saved.count || comp.nextLegendId != saved.next
                    || string.Join(";", comp.legends.Select(r => r.id + ":" + r.year + ":" + r.kind)) != saved.sig)
                    throw new InvalidOperationException("The legends tour changed the world's legend records");
            }, throughStep: LegendsAgesStep);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            window.SelectPage<Page_Legends>();
            Page_Legends.pane = Page_Legends.LegendsPane.World;
            Page_Legends.mode = LegendMode.Peoples;
            Page_Legends.injected = legendsRecords;

            var expected = new LegendView(id => legendsPeoples.Any(f => f.loadID == id));
            expected.Sync(legendsRecords, 0);
            var rows = expected.Build(LegendMode.Peoples, LegendFilter.None);
            string header = rows[0].label, first = rows[1].text;
            if (!rows.Any(r => expected.LinkFor(r) >= 0)) throw new InvalidOperationException("Legends tour: no row of the fixture links to a living faction");
            ExpectTraceRepaint(page, shown => shown.Contains("mode:Peoples") && shown.Contains(header) && shown.Contains(first)
                && shown.FirstOrDefault(r => r.StartsWith("drawn:")) is { } drawn && int.Parse(drawn.Substring(6)) is > 0 and <= 40 && SecondRepaint());
        }

        private static void ShowLegendsAges()
        {
            legendsRepaints = 0;
            keepTraceThrough = LegendsLinkStep;
            var (window, page) = LegendsPage();
            if (!window.IsShowing(page) || Page_Legends.injected != legendsRecords) throw new InvalidOperationException("Legends tour: the world view is gone");
            Page_Legends.mode = LegendMode.Ages;
            Page_Legends.majorOnly = true;
            var expected = new LegendView();
            expected.Sync(legendsRecords, 0);
            var rows = expected.Build(LegendMode.Ages, LegendFilter.None with { Major = true });
            string era = rows[0].text;
            ExpectTraceRepaint(page, shown => shown.Contains("mode:Ages") && shown.Contains(era) && shown.Any(r => r.EndsWith("(until year " + (legendsRecords.First(x => x.id == 9).year) + ")"))
                && !shown.Any(r => r.Contains("ark age from year")) && SecondRepaint());
        }

        private static void ClickLegendsLink()
        {
            legendsRepaints = 0;
            keepTraceThrough = LegendsNowStep;
            var (window, page) = LegendsPage();
            var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            Faction faction = legendsPeoples[0];
            var factions = pages.OfType<Page_Factions>().Single();
            factions.focusedFaction = -1;
            // The same call the row's button makes.
            if (!Page_Legends.FollowFactionLink(faction.loadID) || !window.IsShowing(factions)) throw new InvalidOperationException("Legends tour: the link did not open the Factions page");
            ExpectTraceRepaint(factions, shown => shown.Contains("focus:" + faction.loadID) && Page_Factions.pendingFocus == -1 && SecondRepaint());
        }

        private static void ShowLegendsNow()
        {
            legendsRepaints = 0;
            // The detail step checks the view this step re-establishes: hold the fixture through it, or the release at the
            // detail step's dispatch (EscapeCurrentTab + injected = null + OnWindowOpen) runs before its precondition.
            keepTraceThrough = LegendsDetailStep;
            var comp = TraceContext.Live ?? throw new InvalidOperationException("Legends tour requires a live world");
            var (window, page) = LegendsPage();
            Faction player = Faction.OfPlayer;
            Map home = Find.AnyPlayerHomeMap ?? throw new InvalidOperationException("Legends tour SKIP: no colony map");
            // The nearest town of another people is the one the panel's two holdings and one ruin measure first.
            CompSettlementLife life = comp.activeSettlements.Where(l => l.Active && l.Settlement.Faction is { IsPlayer: false } && l.Settlement.Tile.Layer == home.Tile.Layer)
                .OrderBy(l => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, l.Settlement.Tile)).FirstOrDefault()
                ?? throw new InvalidOperationException("Legends tour SKIP: no town to hold");
            Faction orig = legendsPeoples.FirstOrDefault(f => f != life.Settlement.Faction) ?? throw new InvalidOperationException("Legends tour SKIP: no second people");
            FactionState fs = comp.StateFor(legendsPeoples.FirstOrDefault(f => f != orig) ?? life.Settlement.Faction);
            var (was, wasSince) = (life.originalFactionId, life.occupiedSinceTicks);
            var grievances = fs.grievances.Select(g => new Grievance { otherFactionId = g.otherFactionId, amount = g.amount, reason = g.reason, sinceTicks = g.sinceTicks }).ToList();
            legendsUndo.Add(() =>
            {
                (life.originalFactionId, life.occupiedSinceTicks) = (was, wasSince);
                fs.grievances.Clear();
                fs.grievances.AddRange(grievances);
            });
            life.originalFactionId = orig.loadID;
            life.occupiedSinceTicks = SimClock.Now - 3 * GenDate.TicksPerYear;
            fs.grievances.RemoveAll(g => g.otherFactionId == player.loadID);
            Diplomacy.AddGrudge(fs, player, 60f, "raided a caravan");
            fs.grievances.First(g => g.otherFactionId == player.loadID).sinceTicks = SimClock.Now - 2 * GenDate.TicksPerYear;
            // A ruin record (no destroyed settlement stands at the tile: the page offers no map jump), at the town's tile for a measured distance.
            legendsRecords = new List<LegendRecord>(legendsRecords)
            {
                new LegendRecord { id = 16, year = LegendRecords.YearNow() - 5, kind = LegendKind.Ruin, factionA = orig.loadID, factionB = legendsPeoples[2].loadID, nameA = orig.Name,
                    nameB = legendsPeoples[2].Name, place = "Ashford", tile = life.Settlement.Tile.tileId, weight = LegendRecords.WeightOf(LegendKind.Ruin) },
            };
            window.SelectPage<Page_Legends>();
            Page_Legends.pane = Page_Legends.LegendsPane.World;
            Page_Legends.mode = LegendMode.Timeline;
            Page_Legends.majorOnly = false; // a page switch keeps the browse: the Ages step's filter is cleared here
            Page_Legends.chips = LegendChip.None;
            Page_Legends.nowOpen = true;
            Page_Legends.injected = legendsRecords;
            List<string> lines = LegendNow.Lines(legendsRecords, LegendNow.Gather(comp, legendsRecords));
            if (!lines.Any(l => l.Contains("grievance against")) || !lines.Any(l => l.Contains("was formerly held by")) || !lines.Any(l => l.Contains("was razed by")))
                throw new InvalidOperationException("Legends tour: the panel lacks a grievance, holding or site line: " + string.Join(" | ", lines));
            ExpectTraceRepaint(page, shown => shown.Contains("mode:Timeline") && lines.All(shown.Contains) && SecondRepaint());
        }
        private static void ShowLegendsDetail()
        {
            legendsRepaints = 0;
            var (window, page) = LegendsPage();
            if (!window.IsShowing(page) || Page_Legends.injected != legendsRecords) throw new InvalidOperationException("Legends tour: the world view is gone");
            Page_Legends.mode = LegendMode.Timeline;
            Page_Legends.majorOnly = false;
            Page_Legends.nowOpen = false;
            Page_Legends.chips = LegendChip.None;
            Page_Legends.years = null;
            // The dynasty record the fixture names a pair on, toggled the way the row's button does: the pair rides the row's own text.
            LegendRecord dynasty = legendsRecords.FirstOrDefault(r => r.id == 10 && r.outgoingRuler == "Reginald Vane" && r.incomingRuler == "Edmund Haleworth");
            if (dynasty == null) throw new InvalidOperationException("Legends tour SKIP: the fixture lost the dynasty pair");
            page.View.ToggleDetail(dynasty.id);
            string detail = "Outgoing Reginald Vane. Incoming Edmund Haleworth.";
            bool closed = false;
            ExpectTraceRepaint(page, shown =>
            {
                bool match = shown.Contains("mode:Timeline") && shown.Any(t => t.Contains(detail)) && SecondRepaint();
                // Close only once the matching repaint has been seen: closing it in this same call would mean the
                // awaited repaint can never contain the detail (the step then times out). With the close here, the
                // next step - and the end-of-tour check - still sees the untouched browse.
                if (match && !closed) { closed = true; page.View.ToggleDetail(dynasty.id); }
                return match;
            });
        }
    }
}
