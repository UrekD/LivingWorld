using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Earned war names: a milestone war — a town changed hands in it, or it ended after at least legendWarYears — earns a
    /// title from recorded facts and its start year ("The War for Silverbrook (5495)", "The Five Years' War (5494)"); brief
    /// skirmishes, ancient feuds, wars whose facts were pruned and wars that ended without a battle stay plain (truth
    /// rule). The legends export's war blocks carry the earned title as their heading, the Wars page rows lead with it
    /// and the faction card's war rows lead with it too. Wars that would share a title show their sides, also after one of
    /// them left the war list; the export reads the year where it reads its dates. Fixture:
    /// fabricated wars and chronicle entries, put in and taken out again (the WarHistoryChecks pattern); the document is
    /// built in memory, no files are written, and the reads must leave live state untouched.
    /// </summary>
    internal static class WarTitleChecks
    {
        private const string Tag = "[LivingWorld:war-titles] ";
        private static readonly List<string> problems = new();
        private static int runs;
        private static ChronicleLog indexedAtSave;

        internal static void Register()
        {
            if (AutoTest.Plan is not ("war-focus" or "diplomacy" or "history")) return;
            AutoTest.OnBegin.Insert(0, Check);
            AutoTest.BeforeSave.Add(IndexLive);
            AutoTest.AfterReload.Add(Check);
            AutoTest.Checks.Add(() => runs == 2 ? problems : problems.Append($"war titles: expected a read at landing and after reload, ran {runs}"));
        }

        /// <summary>Leaves the index on the chronicle of the game about to be replaced: the reload must let go of it.</summary>
        private static void IndexLive()
        {
            var comp = TraceContext.Live;
            if (comp?.chronicle?.entries == null) return;
            WarTitles.RecordedTowns(comp, new War { chronicleId = 0 });
            indexedAtSave = comp.chronicle;
            if (!WarTitles.Indexes(indexedAtSave)) problems.Add("war titles: fixture: the index does not hold the chronicle it just read");
        }

        private static void Check()
        {
            var comp = TraceContext.Live;
            if (comp == null) return;
            int before = problems.Count;
            void Expect(bool ok, string message) { if (!ok) problems.Add("war titles: " + message); }
            Expect(indexedAtSave == null || !WarTitles.Indexes(indexedAtSave), "the index still holds the chronicle of the game before the reload");
            indexedAtSave = null;
            var saved = (comp.wars, comp.chronicle, Find.TickManager.CurTimeSpeed);
            // The fixture wars: a town-taker, a five-year war, a skirmish, a second taker of the same town, two four-year
            // wars, the 2/3-year milestone boundary, an ancient feud with a town entry, a town fact without a name, a war
            // that ended without a battle (the quiet peace) and a five-year war still being fought.
            const int a = 13001, b = 13002, c = 13003, d = 13004, e = 13005, f = 13006, g = 13007, h = 13008;
            const int i = 13009, j = 13010, k = 13028, l = 13029, m = 13034, n = 13035, o = 13036, p = 13037, q = 13038, r = 13039;
            int y = GenDate.TicksPerYear;
            War W(int id, int fa, int fb, string na, string nb, int cause, int startYears, int endTicks, int battles = 0) =>
                new() { id = id, factionA = fa, factionB = fb, nameA = na, nameB = nb, chronicleId = cause, battles = battles,
                    startTicks = -startYears * y, endTicks = endTicks, ended = true };
            var townWar = W(13011, a, b, "Vale League", "River Compact", 13020, 5, -4 * y, 4);
            var longWar = W(13012, c, d, "Ash Coast", "Dun Marrow", 13022, 6, -1 * y, 7);
            var skirmish = W(13013, c + 1, d + 1, "Skirmish Vale", "Saltmere", -1, 0, -GenDate.TicksPerDay / 2);
            skirmish.startTicks = -GenDate.TicksPerDay;
            var secondTownWar = W(13014, b, c, "River Compact", "Ash Coast", 13024, 2, -1 * y, 2);
            var fourA = W(13015, e, f, "Eastfen", "Westmarch", -1, 4, 0, 3);
            var fourB = W(13016, g, h, "Greenaway", "Redstone", -1, 5, -1 * y, 3);
            var boundary2 = W(13017, i, j, "Two Years", "Short End", -1, 2, 0, 1);
            var boundary3 = W(13018, k, l, "Three Years", "Long End", -1, 3, 0, 2);
            var ancientTown = W(13019, m, n, "Old League", "Old Compact", 13027, 50, -45 * y, 5);
            ancientTown.ancient = true;
            var nameless = W(13030, o, p, "Nameless Vale", "Grey Watch", 13032, 1, 0, 1);
            var quietPeace = W(13031, q, r, "Quiet Vale", "Calm Reach", 13038, 5, -1 * y, 0);
            var stillFought = W(13042, a, d, "Vale League", "Dun Marrow", -1, 5, 0, 6);
            stillFought.ended = false;
            ChronicleEntry Cap(int id, int fa, int fb, int cause, string place) =>
                new() { id = id, factionA = fa, factionB = fb, defName = "LW_SettlementCaptured", causeId = cause, ticksAbs = 0, placeName = place };
            long landingOffset = (long)SimClock.TicksAbs - SimClock.Now;
            // The pages read a year at longitude 0, the export where its dates are: at the colony.
            float homeLon = Neighbourhood.Home is Map home ? Find.WorldGrid.LongLatOf(home.Tile).x : 0f;
            int YearOf(War war, float longitude = 0f) => GenDate.Year(landingOffset + war.startTicks, longitude);
            string TownTitle(War war, string town, float longitude = 0f) => $"The War for {town} ({YearOf(war, longitude)})";
            string YearsTitle(War war, string word, float longitude = 0f) => $"The {word} Years' War ({YearOf(war, longitude)})";
            string townTitle = TownTitle(townWar, "Silverbrook"), secondTitle = TownTitle(secondTownWar, "Silverbrook");
            Faction real = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != null && !f.IsPlayer);
            var cardWar = new War { id = 13040, factionA = real?.loadID ?? -777, factionB = b, nameA = real?.Name ?? "Hidden League",
                nameB = "River Compact", chronicleId = 13040, battles = 3, startTicks = -y, ended = false };
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            try
            {
                comp.chronicle = new ChronicleLog { entries = new()
                {
                    Cap(13021, a, b, 13020, "Silverbrook"), Cap(13025, b, c, 13024, "Silverbrook"),
                    Cap(13026, m, n, 13027, "Oldhold"), Cap(13033, o, p, 13032, null),
                    Cap(13039, q, r, 13038, "Quiet vale"), Cap(13041, cardWar.factionA, b, 13040, "Greyhold"),
                } };
                comp.wars = new() { townWar, longWar, skirmish, secondTownWar, fourA, fourB, boundary2, boundary3, ancientTown, nameless, quietPeace, stillFought, cardWar };
                var unchanged = WarHistoryChecks.CaptureReadState(comp);
                var titles = WarTitles.TitlesFor(comp);
                Expect(unchanged(), "deriving the titles changed live state");
                Expect(titles[townWar] == townTitle, $"the war that took Silverbrook is titled '{titles.GetValueOrDefault(townWar)}', expected '{townTitle}'");
                Expect(titles[longWar] == YearsTitle(longWar, "Five"), $"the five-year war is titled '{titles.GetValueOrDefault(longWar)}', expected '{YearsTitle(longWar, "Five")}'");
                Expect(!titles.ContainsKey(skirmish), "the one-day skirmish earned a title, it must stay plain");
                Expect(titles[secondTownWar] == secondTitle, $"the second war for Silverbrook is titled '{titles.GetValueOrDefault(secondTownWar)}', expected '{secondTitle}'");
                Expect(titles[fourA] == YearsTitle(fourA, "Four"), $"the first four-year war is titled '{titles.GetValueOrDefault(fourA)}', expected '{YearsTitle(fourA, "Four")}'");
                Expect(titles[fourB] == YearsTitle(fourB, "Four"), $"the second four-year war is titled '{titles.GetValueOrDefault(fourB)}', expected '{YearsTitle(fourB, "Four")}'");
                Expect(!titles.ContainsKey(boundary2), "a two-year war earned a title (the milestone is three years)");
                Expect(titles[boundary3] == YearsTitle(boundary3, "Three"), $"the three-year war is titled '{titles.GetValueOrDefault(boundary3)}', expected '{YearsTitle(boundary3, "Three")}'");
                Expect(!titles.ContainsKey(ancientTown), "an ancient feud earned a title, its facts predate the record");
                Expect(!titles.ContainsKey(nameless), "a town fact without a name earned a title, the truth rule forbids it");
                Expect(!titles.ContainsKey(quietPeace), "a war that ended without a battle earned a title, the quiet peace earns none");
                Expect(!titles.ContainsKey(stillFought), "a war still being fought earned a title for its length, which is not settled yet");
                Expect(Page_Wars.WarMetadata(townWar, titles).StartsWith(townTitle + " · "), "the Wars page row does not lead with the earned title");
                Expect(Page_Wars.WarMetadata(skirmish, titles).StartsWith(Page_Wars.CauseText(skirmish)), "the Wars page row of a plain war changed shape");
                // The export surface: the earned title heads the block, the participants stay named.
                var doc = LegendsExport.Build(comp);
                Expect(unchanged(), "building the export changed live state");
                var wars = doc.sections.FirstOrDefault(s => s.id == "wars");
                Expect(wars != null, "the export has no wars section");
                if (wars != null)
                {
                    LegendBlock ByLine(string exact) => wars.blocks.FirstOrDefault(b => b.lines.Contains(exact));
                    LegendBlock ByHeading(string exact) => wars.blocks.FirstOrDefault(b => b.heading == exact);
                    var townBlock = ByHeading(TownTitle(townWar, "Silverbrook", homeLon));
                    Expect(townBlock != null, "the export titles no block with the town war's earned title");
                    Expect(ByLine("Vale League against River Compact") != null, "the export lost the participants of the titled war");
                    var longBlock = ByLine("Ash Coast against Dun Marrow");
                    Expect(longBlock != null && longBlock.heading == YearsTitle(longWar, "Five", homeLon), $"the export titles the long war '{longBlock?.heading}', expected '{YearsTitle(longWar, "Five", homeLon)}'");
                    var skirmishBlock = ByHeading("LW_Export_WarTitle".Translate("Skirmish Vale", "Saltmere").Resolve());
                    Expect(skirmishBlock != null && !skirmishBlock.lines.Any(l => l.Contains("The ")), "the export earned the skirmish a title, it must stay plain");
                }
                // The faction card surface: the war row of a people in the town war leads with the earned title.
                Expect(real != null, "no NPC faction to build a card for");
                if (real != null)
                {
                    var card = FactionProfile.Build(comp, real);
                    string cardTitle = TownTitle(cardWar, "Greyhold");
                    Expect(card.Wars.Any(l => l.text != null && l.text.StartsWith(cardTitle + " · ", StringComparison.Ordinal)),
                        $"the faction card does not lead a war row with the earned title: {string.Join(" | ", card.Wars.Select(l => l.text))}");
                }
                // The older wars are pruned: the later ones keep their names.
                comp.wars.Remove(townWar);
                comp.wars.Remove(fourA);
                var later = WarTitles.TitlesFor(comp);
                Expect(later.GetValueOrDefault(secondTownWar) == secondTitle, $"the second war for Silverbrook became '{later.GetValueOrDefault(secondTownWar)}' when the first was pruned");
                Expect(later.GetValueOrDefault(fourB) == YearsTitle(fourB, "Four"), $"the second four-year war became '{later.GetValueOrDefault(fourB)}' when the first was pruned");
                // A translated template is what the player reads.
                var template = LanguageDatabase.activeLanguage.keyedReplacements["LW_WarTitle_Town"];
                string english = template.value;
                try
                {
                    template.value = "Guerre de {0} ({1})";
                    string translated = WarTitles.TitlesFor(comp).GetValueOrDefault(secondTownWar), wanted = $"Guerre de Silverbrook ({YearOf(secondTownWar)})";
                    Expect(translated == wanted, $"with a translated template the title is '{translated}', expected '{wanted}'");
                }
                finally { template.value = english; }
                // Twins: two wars that took Silverbrook and two five-year wars, each pair begun in one year. All four show their sides.
                ChronicleEntry Told(int id, string defName, War war, int cause, int sim) =>
                    new() { id = id, factionA = war.factionA, factionB = war.factionB, defName = defName, causeId = cause, ticksAbs = (int)(landingOffset + sim) };
                string Sides(string title, War war) => $"{title}, {war.nameA} against {war.nameB}";
                void Titled(War war, string wanted, string when)
                {
                    string title = WarTitles.TitlesFor(comp).GetValueOrDefault(war);
                    Expect(title == wanted, $"{when}: war {war.id} is titled '{title ?? "none"}', expected '{wanted ?? "none"}'");
                }
                var townA = W(13050, a, b, "Vale League", "River Compact", 13060, 5, -4 * y, 4);
                var townB = W(13051, c, d, "Ash Coast", "Dun Marrow", 13061, 5, -4 * y, 2);
                var yearsA = W(13052, e, f, "Eastfen", "Westmarch", 13062, 6, -1 * y, 3);
                var yearsB = W(13053, g, h, "Greenaway", "Redstone", 13063, 6, -1 * y, 5);
                comp.chronicle = new ChronicleLog { entries = new()
                {
                    Told(13060, "LW_WarDeclared", townA, -1, townA.startTicks), Told(13061, "LW_WarDeclared", townB, -1, townB.startTicks),
                    Told(13062, "LW_WarDeclared", yearsA, -1, yearsA.startTicks), Told(13063, "LW_WarDeclared", yearsB, -1, yearsB.startTicks),
                    Cap(13064, a, b, 13060, "Silverbrook"), Cap(13065, c, d, 13061, "Silverbrook"),
                    Told(13066, "LW_PeaceMade", yearsA, 13062, yearsA.endTicks), Told(13067, "LW_PeaceMade", yearsB, 13063, yearsB.endTicks),
                } };
                comp.wars = new() { townA, townB, yearsA, yearsB };
                Titled(townA, Sides(TownTitle(townA, "Silverbrook"), townA), "two wars for one town");
                Titled(townB, Sides(TownTitle(townB, "Silverbrook"), townB), "two wars for one town");
                Titled(yearsA, Sides(YearsTitle(yearsA, "Five"), yearsA), "two wars of one length");
                Titled(yearsB, Sides(YearsTitle(yearsB, "Five"), yearsB), "two wars of one length");
                comp.wars.Remove(townA);
                comp.wars.Remove(yearsA);
                Titled(townB, Sides(TownTitle(townB, "Silverbrook"), townB), "the other war left the war list");
                Titled(yearsB, Sides(YearsTitle(yearsB, "Five"), yearsB), "the other war left the war list");
                comp.chronicle.entries.RemoveAll(x => x.id is 13060 or 13062 || x.causeId is 13060 or 13062);
                Titled(townB, TownTitle(townB, "Silverbrook"), "the chronicle forgot the other war");
                Titled(yearsB, YearsTitle(yearsB, "Five"), "the chronicle forgot the other war");
                // One pair, one town, one year, twice: the sides tell nothing apart, both stay plain.
                var again = W(13054, c, d, "Ash Coast", "Dun Marrow", 13068, 5, -4 * y, 1);
                comp.wars.Add(again);
                comp.chronicle.entries.Add(Cap(13069, c, d, 13068, "Silverbrook"));
                Titled(townB, null, "the same sides fought twice for one town in one year");
                Titled(again, null, "the same sides fought twice for one town in one year");
                // The name follows the facts still recorded: the first town, the next one, the length.
                comp.wars = new() { yearsB };
                comp.chronicle = new ChronicleLog { entries = new() { Cap(13070, g, h, 13063, "Silverbrook"), Cap(13071, g, h, 13063, "Greyhold") } };
                Titled(yearsB, TownTitle(yearsB, "Silverbrook"), "both towns recorded");
                comp.chronicle.entries.RemoveAt(0);
                Titled(yearsB, TownTitle(yearsB, "Greyhold"), "the first town forgotten");
                // The Wars page keeps its titles until a war or the chronicle changes.
                var shown = WarTitles.Shown(comp);
                Expect(shown.GetValueOrDefault(yearsB) == TownTitle(yearsB, "Greyhold"), "the Wars page titles differ from the derived ones");
                Expect(ReferenceEquals(shown, WarTitles.Shown(comp)), "the Wars page derives its titles again although nothing changed");
                comp.chronicle.entries.Clear();
                Expect(WarTitles.Shown(comp).GetValueOrDefault(yearsB) == YearsTitle(yearsB, "Five"), "the Wars page kept a title after the chronicle forgot the town");
                yearsB.battles = 0;
                Expect(!WarTitles.Shown(comp).ContainsKey(yearsB), "the Wars page kept a title after the war's state changed");
                // A war joined for an ally has the declaration of the other: the export tells a capture under the war of its two sides only.
                var led = W(13056, a, b, "Vale League", "River Compact", 13064, 2, -1 * y, 1);
                var joined = W(13057, c, b, "Ash Coast", "River Compact", 13064, 2, -1 * y, 1);
                ChronicleEntry taken = Cap(13065, c, b, 13064, "Saltford");
                (taken.text, taken.ticksAbs) = ("Ash Coast captured Saltford.", (int)(landingOffset - y * 3 / 2));
                comp.chronicle = new ChronicleLog { entries = new() { taken } };
                comp.wars = new() { led, joined };
                var telling = LegendsExport.Build(comp).sections.First(s => s.id == "wars").blocks.Where(bl => bl.items.Any(i => i.text.Contains("captured Saltford"))).ToList();
                Expect(telling.Count == 1 && telling[0].lines.Any(l => l.Contains("Ash Coast")) && !telling[0].lines.Any(l => l.Contains("Vale League")) && !telling[0].heading.Contains("Vale League"),
                    $"the capture of Saltford stands under {telling.Count} wars: {string.Join(" | ", telling.Select(bl => bl.heading))}");
                // A war declared in the hours between New Year at longitude 0 and at the colony: the export's title and date name one year.
                long hours = GenDate.LocalTicksOffsetFromLongitude(homeLon);
                if (hours == 0) Log.Message(Tag + "the colony lies in the time zone of longitude 0, no New Year case for the export");
                else
                {
                    long newYear = (GenDate.Year(landingOffset, 0f) - 5500 - 6) * (long)y;
                    var newYearWar = W(13055, a, b, "Vale League", "River Compact", -1, 0, 0, 3);
                    newYearWar.startTicks = (int)(newYear - hours / 2 - landingOffset);
                    newYearWar.endTicks = newYearWar.startTicks + 5 * y;
                    comp.wars = new() { newYearWar };
                    Expect(YearOf(newYearWar) != YearOf(newYearWar, homeLon), "fixture: the New Year war begins in one year at both longitudes, it proves nothing");
                    string heading = LegendsExport.Build(comp).sections.FirstOrDefault(s => s.id == "wars")?.blocks.LastOrDefault()?.heading; // the overview block comes first
                    Expect(heading == YearsTitle(newYearWar, "Five", homeLon), $"the export titles the New Year war '{heading}', expected '{YearsTitle(newYearWar, "Five", homeLon)}'");
                }
            }
            finally { (comp.wars, comp.chronicle, Find.TickManager.CurTimeSpeed) = saved; }
            runs++;
            Log.Message(Tag + $"read {runs}: {(problems.Count == before ? "PASS" : "FAIL")} {string.Join(" | ", problems.Skip(before).Distinct())}");
        }
    }
}