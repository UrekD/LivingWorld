using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>The News page's filter chips: each is clicked through a headless paint; its count must equal the shown list.</summary>
    public static partial class UiTour
    {
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class ChronicleNewsTour
        {
            private static bool Prepare()
            {
                if (!GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) || plan.NullOrEmpty())
                    plan = Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");
                return plan == "uitour";
            }

            private static void Postfix() => steps.Add(("chronicle-news-chips", ShowNewsChips));
        }

        private static void ShowNewsChips()
        {
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = ShowNewsChips;
                return;
            }
            CloseDialogs();
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            var window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() ?? throw new InvalidOperationException("Chronicle did not open");
            // A window of its own: the player's keeps the page an earlier step opened.
            int initialPage = Traverse.Create(new MainTabWindow_Chronicle()).Field("current").GetValue<int>();
            if (initialPage != 1) throw new InvalidOperationException($"Chronicle opened on page {initialPage}, expected Region (1)");
            window.SelectPage(0);
            var page = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[0];
            var body = new Rect(0f, 0f, 930f, 620f);
            var counts = new List<int>();
            var lists = new List<List<int>>();
            using var spy = new ProfileGuiSpy();
            foreach (string chip in new[] { "LW_NewsChip_All", "LW_NewsChip_Notable", "LW_NewsChip_Player" })
            {
                string word = chip.Translate().Resolve();
                spy.Render(() => page.Draw(body));
                var button = spy.Events.FirstOrDefault(e => e.kind == "button" && e.text != null && e.text.StartsWith(word, StringComparison.Ordinal));
                if (button.text == null) throw new InvalidOperationException($"The News page drew no {word} chip");
                int open = button.text.IndexOf('('), close = button.text.LastIndexOf(')');
                if (open < 0 || close <= open) throw new InvalidOperationException($"The {word} chip carries no count: {button.text}");
                int chipCount = int.Parse(button.text[(open + 1)..close], CultureInfo.InvariantCulture);
                spy.ClickAt(button.rect, () => page.Draw(body));
                List<ChronicleEntry> shown = Traverse.Create(page).Field("shown").GetValue<List<ChronicleEntry>>();
                if (shown.Count != chipCount)
                    throw new InvalidOperationException($"The {word} chip shows {chipCount} but the list holds {shown.Count}");
                counts.Add(chipCount);
                lists.Add(shown.Select(e => e.id).ToList());
            }
            if (!(counts[0] >= counts[1] && counts[1] >= counts[2]))
                throw new InvalidOperationException($"Chip counts are not nested: {string.Join(", ", counts)}");
            if (!lists[1].All(lists[0].Contains) || !lists[2].All(lists[1].Contains))
                throw new InvalidOperationException("A chip's list holds an entry the wider filter does not");
            if (counts[0] == counts[2])
                Log.Message($"[LivingWorld:ui] news chips: this world has no minor events; all three lists coincide ({counts[0]} entries)");
            else if (lists[0].SequenceEqual(lists[1]) || lists[1].SequenceEqual(lists[2]))
                throw new InvalidOperationException("Two chips with different counts show the same list");
            // End on the widest filter: the shot then shows the full feed under the chips, matching the before pair.
            string allWord = "LW_NewsChip_All".Translate().Resolve();
            spy.Render(() => page.Draw(body));
            var all = spy.Events.FirstOrDefault(e => e.kind == "button" && e.text != null && e.text.StartsWith(allWord + " (", StringComparison.Ordinal));
            if (all.text == null) throw new InvalidOperationException("The News page drew no Everything chip at the end");
            spy.ClickAt(all.rect, () => page.Draw(body));
            List<ChronicleEntry> allShown = Traverse.Create(page).Field("shown").GetValue<List<ChronicleEntry>>();
            if (allShown.Count != counts[0])
                throw new InvalidOperationException($"Back on Everything the list holds {allShown.Count} of {counts[0]}");
            Log.Message($"[LivingWorld:ui] news chips: everything {counts[0]}, notable {counts[1]}, involving you {counts[2]}");
        }
    }
}
