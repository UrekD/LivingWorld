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
    /// <summary>The News page's repulse grouping: same-day repulses of one faction draw as one counted row, spanning
    /// entries between them, that opens into its own lines under the header.</summary>
    public static partial class UiTour
    {
        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class RepelledGroupsTour
        {
            private static bool Prepare()
            {
                if (!GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) || plan.NullOrEmpty())
                    plan = Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");
                return plan == "uitour";
            }

            private static void Postfix()
            {
                steps.Add(("chronicle-news-repelled-group", ShowRepelledGroup));
                steps.Add(("chronicle-news-repelled-lines", ShowRepelledLines));
            }
        }

        // The fixture is held until the next injection takes its exact ids back (the shots are taken after the step
        // returns); unrelated entries recorded at Normal speed in between must survive the swap and the tour cleanup.
        private static readonly List<int> repelledFixtureIds = new List<int>();
        private static int repelledSentinelId = int.MinValue;
        private const string SentinelText = "LivingWorld tour sentinel entry";

        private static ChronicleEntry RecordFixture(ChronicleLog log, ChronicleEventDef def, string text, Faction defender, Faction attacker)
        {
            ChronicleEntry e = log.Record(def, text, defender, attacker, silent: true);
            if (e == null) throw new InvalidOperationException("The chronicle issued no id for the tour fixture");
            return e;
        }

        private static (string faction, string[] texts, string interloper) InjectRepelledFixture()
        {
            ChronicleLog log = LivingWorldComponent.Instance.chronicle;
            if (repelledFixtureIds.Count > 0) log.RemoveEntries(repelledFixtureIds);
            repelledFixtureIds.Clear();
            if (repelledSentinelId != int.MinValue && !log.entries.Any(e => e.id == repelledSentinelId))
                throw new InvalidOperationException("The tour sentinel entry did not survive the fixture swap");
            List<Faction> factions = Find.FactionManager.AllFactions
                .Where(f => f != null && !f.IsPlayer && !string.IsNullOrEmpty(f.Name)).ToList();
            if (factions.Count < 2) throw new InvalidOperationException("The world has no two named non-player factions");
            Faction attacker = factions[0], defender = factions[1];
            ChronicleEventDef def = LWChronicleDefOf.LW_AttackRepelled;
            string[] places = { "Northgate", "Midhome", "Southpost" };
            var texts = new string[3];
            string interloper = "an unrelated entry between the repulses";
            // The sentinel is an unrelated entry of our own: the tour cleanup must find it still in the log.
            if (repelledSentinelId == int.MinValue)
                repelledSentinelId = RecordFixture(log, LWChronicleDefOf.LW_LeaderChanged, SentinelText, defender, attacker).id;
            for (int k = 0; k < 3; k++)
            {
                texts[k] = def.text.Formatted(defender.Name.Named("DEFENDER"), places[k].Named("SETTLEMENT"),
                    attacker.Name.Named("ATTACKER")).Resolve();
                repelledFixtureIds.Add(RecordFixture(log, def, texts[k], defender, attacker).id);
                // One unrelated entry after the first repulse: the group must span it.
                if (k == 0) repelledFixtureIds.Add(RecordFixture(log, LWChronicleDefOf.LW_LeaderChanged, interloper, defender, attacker).id);
            }
            return (attacker.Name, texts, interloper);
        }

        private static void CleanUpRepelledFixture()
        {
            ChronicleLog log = LivingWorldComponent.Instance?.chronicle;
            if (log == null || (repelledFixtureIds.Count == 0 && repelledSentinelId == int.MinValue)) return;
            if (repelledSentinelId != int.MinValue && !log.entries.Any(e => e.id == repelledSentinelId))
                Log.Error("[LivingWorld:ui] the tour sentinel entry did not survive the tour");
            var all = new List<int>(repelledFixtureIds);
            if (repelledSentinelId != int.MinValue) all.Add(repelledSentinelId);
            log.RemoveEntries(all);
            repelledFixtureIds.Clear();
            repelledSentinelId = int.MinValue;
        }

        private static void OpenNewsPage(out MainTabWindow_Chronicle window, out ChroniclePage page)
        {
            CloseDialogs();
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() ?? throw new InvalidOperationException("Chronicle did not open");
            window.SelectPage(0);
            page = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[0];
        }

        private static (string text, Rect rect) EverythingChip(ProfileGuiSpy spy, ChroniclePage page, Rect body)
        {
            string word = "LW_NewsChip_All".Translate().Resolve();
            spy.Render(() => page.Draw(body));
            var chip = spy.Events.FirstOrDefault(e => e.kind == "button" && e.text != null && e.text.StartsWith(word + " (", StringComparison.Ordinal));
            if (chip.text == null) throw new InvalidOperationException("The News page drew no Everything chip");
            return (chip.text, chip.rect);
        }

        private static int ChipCount(string chipText)
        {
            int open = chipText.IndexOf('('), close = chipText.LastIndexOf(')');
            if (open < 0 || close <= open) throw new InvalidOperationException($"The Everything chip carries no count: {chipText}");
            return int.Parse(chipText[(open + 1)..close], CultureInfo.InvariantCulture);
        }

        private static void ShowRepelledGroup()
        {
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = ShowRepelledGroup;
                return;
            }
            OpenNewsPage(out _, out ChroniclePage page);
            var body = new Rect(0f, 0f, 930f, 620f);
            using var spy = new ProfileGuiSpy();
            var (chipText, chipRect) = EverythingChip(spy, page, body);
            int before = ChipCount(chipText);
            spy.ClickAt(chipRect, () => page.Draw(body));
            var fixture = InjectRepelledFixture();
            string expected = "LW_NewsRepelledGroup".Translate(3.Named("COUNT"), fixture.faction.Named("FACTION")).Resolve();
            spy.Render(() => page.Draw(body));
            if (spy.Events.Count(e => e.kind == "label" && e.text == expected) != 1)
                throw new InvalidOperationException($"The three same-day repulses did not draw as exactly one counted row: {expected}");
            foreach (string member in fixture.texts)
                if (spy.Events.Any(e => e.kind == "label" && e.text == member))
                    throw new InvalidOperationException("A grouped repulse still draws its own line");
            if (spy.Events.Count(e => e.kind == "label" && e.text == fixture.interloper) != 1)
                throw new InvalidOperationException("The entry between the repulses did not keep exactly one row");
            // The chips count entries, not rows: the count must have grown by exactly the five injected ones
            // (three repulses, the interloper and the sentinel).
            string allText = spy.Events.First(e => e.kind == "button" && e.text != null && e.text.StartsWith("LW_NewsChip_All".Translate().Resolve() + " (", StringComparison.Ordinal)).text;
            List<ChronicleEntry> shown = Traverse.Create(page).Field("shown").GetValue<List<ChronicleEntry>>();
            if (ChipCount(allText) != before + 5 || shown.Count != before + 5)
                throw new InvalidOperationException($"The Everything chip counts {ChipCount(allText)}, the list holds {shown.Count}, expected {before + 5}");
            Log.Message($"[LivingWorld:ui] repelled groups: three same-day repulses of {fixture.faction} span an unrelated entry and draw as one row, chip counts {before + 5}");
        }

        private static void ShowRepelledLines()
        {
            if (!AutoTest.BridgeFiredForTour)
            {
                nextFrame = ShowRepelledLines;
                return;
            }
            OpenNewsPage(out _, out ChroniclePage page);
            var body = new Rect(0f, 0f, 930f, 620f);
            using var spy = new ProfileGuiSpy();
            var (_, chipRect) = EverythingChip(spy, page, body);
            spy.ClickAt(chipRect, () => page.Draw(body));
            var fixture = InjectRepelledFixture();
            string expected = "LW_NewsRepelledGroup".Translate(3.Named("COUNT"), fixture.faction.Named("FACTION")).Resolve();
            spy.Render(() => page.Draw(body));
            var headers = spy.Events.Where(e => e.kind == "label" && e.text == expected).ToList();
            if (headers.Count != 1)
                throw new InvalidOperationException($"The counted group row is missing or duplicated ({headers.Count} of them): {expected}");
            if (spy.Events.Any(e => e.kind == "label" && fixture.texts.Contains(e.text)))
                throw new InvalidOperationException("The closed group drew its member lines");
            spy.ClickAt(headers[0].rect, () => page.Draw(body));
            foreach (string member in fixture.texts)
                if (spy.Events.Count(e => e.kind == "label" && e.text == member) != 1)
                    throw new InvalidOperationException($"Opening the counted group row did not show exactly one line of: {member}");
            if (spy.Events.Count(e => e.kind == "label" && e.text == expected) != 1)
                throw new InvalidOperationException("The counted group row did not stay as the single header of its lines");
            Log.Message($"[LivingWorld:ui] repelled lines: the counted group row of {fixture.faction} opens into its three lines, one header and one line each");
        }
    }
}