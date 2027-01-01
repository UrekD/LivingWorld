using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "credits": the world's lines under the text of an ending, from fixtures and through the game's own method.</summary>
    internal static class EndCreditsChecks
    {
        private const string Heading = "The world, on this day", GoesOn = "The world goes on without you.", Stays = "The world goes on, and you are in it.";
        private static readonly List<string> problems = new();
        private static int cases;

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        internal static void Register()
        {
            if (AutoTest.Plan == "credits") AutoTest.Checks.Add(Run);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add("credits: " + message);
        }

        private static void Case(string name, Action body)
        {
            cases++;
            try { body(); }
            catch (Exception e) { problems.Add($"credits {name}: {e.GetType().Name}: {e.Message}"); }
        }

        private static IEnumerable<string> Run()
        {
            Case("nothing to say", Nothing);
            Case("each line", EachLine);
            Case("everything at once", Everything);
            Case("falls", Falls);
            Case("ruin", Ruin);
            Case("this world", ThisWorld);
            Case("what this world holds", Gathered);
            Case("captive and settled", Lost);
            Case("eight endings", EightEndings);
            Case("removal", Removal);
            Log.Message($"[LivingWorld:test] credits: {cases} cases, {problems.Count} problems");
            return problems;
        }

        // ---- fixtures ----

        private static LegendRecord Rec(LegendKind kind, int year, int faction = 1, int day = 0, string place = null) =>
            new LegendRecord { id = year, kind = kind, year = year, day = (byte)day, factionA = faction, place = place };

        private static EndInput Colony() => new EndInput { colony = "Testcolony", stood = "3 years", startYear = 5500, startDay = 10 };

        private static List<string> Lines(EndInput input, params LegendRecord[] records) => EndCredits.Lines(records, input).Select(l => l.StripTags()).ToList(); // the game colours every span of time

        private static string Show(List<string> lines) => "[" + string.Join(" | ", lines) + "]";

        private static void Is(EndInput input, string expected, params LegendRecord[] records)
        {
            if (input.renownTier == 0) input.renownTier = 1; // a second fact: one alone says nothing
            List<string> lines = Lines(input, records);
            Expect(lines.Count == 3 && lines.Contains(expected), $"expected \"{expected}\", got {Show(lines)}");
        }

        private static void Nothing()
        {
            Expect(Lines(new EndInput()).Count == 0 && EndCredits.Lines(null, new EndInput()).Count == 0, "lines without any data");
            EndInput one = Colony();
            one.friends = 4;
            Expect(Lines(one).Count == 0, "one fact alone has lines: " + Show(Lines(one)));
            Expect(EndCredits.Append("You won.\n", Lines(one)) == "You won.\n" && EndCredits.Append(null, Lines(one)) == null, "the game's text changed although there is nothing to say");
            one.renownTier = 1;
            Expect(Lines(one).Count == 3 && EndCredits.Append("You won.\n", Lines(one)).StartsWith("You won.\n\n" + Heading + "\n\n"), "two facts have no lines under the game's text: " + Show(Lines(one)));
        }

        private static void EachLine()
        {
            Is(Colony(), "Testcolony stood for 3 years in a world whose record begins in year 5480.", Rec(LegendKind.Founding, 5480), Rec(LegendKind.War, 5490));
            Expect(Lines(Colony(), Rec(LegendKind.Founding, 5500, day: 12)).Count == 0, "a world without a past has a line about its record");
            string[] known = { "was known to its neighbours.", "was known across the region.", "was renowned.", "was a legend in its own time." };
            for (int tier = 1; tier <= known.Length; tier++)
            {
                EndInput renowned = Colony();
                (renowned.renownTier, renowned.friends) = (tier, 1);
                List<string> lines = Lines(renowned);
                Expect(lines.Count == 3 && lines[0] == "Testcolony " + known[tier - 1] && lines[1] == "1 person of the towns called you friend.", $"renown {tier}: {Show(lines)}");
            }

            EndInput input = Colony();
            input.homes.Add(new EndPerson("Ann", "Oakham", "Hale Realm"));
            Is(input, "Oakham, where Ann came from, still stands under Hale Realm.");
            input = Colony();
            input.homes.Add(new EndPerson("Bob", "Ashford", null, 5502));
            Is(input, "Ashford, where Bob came from, has been a ruin since year 5502.");
            input = Colony();
            input.captive = new EndPerson("Cat", "Vane Hold", null);
            Is(input, "Cat is still held in Vane Hold.");
            input = Colony();
            input.settled = new EndPerson("Dan", "Vane Hold", "Hale Realm");
            Is(input, "Dan lives in Vane Hold, as one of Hale Realm.");
            input = Colony();
            input.friends = 6;
            Is(input, "6 people of the towns called you friend.");
            input = Colony();
            input.towns.AddRange(new[] { "Oakham", "Ashford" });
            Is(input, "You held Oakham and Ashford.");
            input.towns.AddRange(new[] { "Brook", "Dale", "Fen" });
            Is(input, "You held Oakham, Ashford, Brook and 2 more.");
            input = Colony();
            input.ruins = 1;
            Is(input, "1 town lies in ruins by your hand.");
            input.ruins = 2;
            Is(input, "2 towns lie in ruins by your hand.");
            input = Colony();
            input.feud = "Hale Realm";
            Is(input, "The feud with Hale Realm was never settled.");
            input = Colony();
            (input.warA, input.warB) = ("Hale Realm", "Vane");
            Is(input, "Hale Realm and Vane are at war.");
        }

        private static EndInput Full()
        {
            EndInput input = Colony();
            (input.renownTier, input.friends, input.ruins, input.feud, input.warA, input.warB) = (4, 9, 3, "Hale", "Hale", "Vane");
            foreach (string town in new[] { "First", "Second", "Third" }) input.homes.Add(new EndPerson("Ann", town, "Hale"));
            input.captive = new EndPerson("Cat", "Vane Hold", null);
            input.settled = new EndPerson("Dan", "Vane Hold", "Vane");
            input.towns.Add("Oakham");
            return input;
        }

        private static void Everything()
        {
            LegendRecord[] records = { Rec(LegendKind.Fall, 5300, 7), Rec(LegendKind.Fall, 5502, 8) };
            EndInput input = Full();
            List<string> lines = Lines(input, records);
            Expect(lines.Count == EndCredits.MaxLines && EndCredits.MaxLines == 12, $"everything at once has {lines.Count} lines: {Show(lines)}");
            Expect(lines[^1] == Stays && lines[^2].StartsWith("Peoples that fell"), "the last fact or the last line was cut: " + Show(lines));
            Expect(lines.Any(l => l.StartsWith("First,")) && !lines.Any(l => l.StartsWith("Second,")), "not the second home made room: " + Show(lines));
            input.captive = null;
            input.leaves = true;
            lines = Lines(input, records);
            Expect(lines.Count == 12 && lines.Any(l => l.StartsWith("Second,")) && !lines.Any(l => l.StartsWith("Third,")) && lines[^1] == GoesOn, "two homes, and the line for an ending that takes the colony away: " + Show(lines));
        }

        private static void Falls()
        {
            // The day decides within the colony's first year, and a people that fell twice in one time is one people.
            Is(Colony(), "Peoples that fell in your years: 2. Before you came: 1.",
                Rec(LegendKind.Fall, 5500, 1, day: 9), Rec(LegendKind.Fall, 5500, 2, day: 10), Rec(LegendKind.Fall, 5503, 3), Rec(LegendKind.Fall, 5504, 3), Rec(LegendKind.War, 5504, 4));
        }

        private static PlanetTile EmptyTile(int start = 0)
        {
            for (int i = start; i < Find.WorldGrid.TilesCount; i++)
                if (!Find.WorldObjects.AnyWorldObjectAt(new PlanetTile(i))) return new PlanetTile(i);
            throw new InvalidOperationException("no empty tile");
        }

        private static void Ruin()
        {
            LegendRecord[] records = { Rec(LegendKind.Ruin, 5300, place: "Oakham"), Rec(LegendKind.Ruin, 5501, place: "Oakham"), Rec(LegendKind.Ruin, 5503, place: "Oakham"), Rec(LegendKind.War, 5504, place: "Oakham") };
            records[1].tile = records[2].tile = EmptyTile().tileId;
            Expect(EndCredits.RuinYear(records, "Oakham", 5500) == 5503, "not the last year at this site");
            records[2].tile = EmptyTile(records[1].tile + 1).tileId;
            Expect(EndCredits.RuinYear(records, "Oakham", 5500) == null, "another ruin of the same name supplied the year");
            Expect(EndCredits.RuinYear(records, "Oakham", 5504) == null, "an older ruin of the same name counts");
            Expect(EndCredits.RuinYear(records, "Ashford", 5500) == null && EndCredits.RuinYear(records, null, 5500) == null, "a ruin nobody told of has a year");
        }

        // ---- the live world ----

        private static void ThisWorld()
        {
            Rand.PushState(4711);
            try
            {
                List<string> lines = EndCredits.Lines(Comp.legends, EndCredits.Gather(Comp));
                Expect(lines.Count <= EndCredits.MaxLines, $"this world has {lines.Count} lines");
                foreach (string line in lines) Expect(!line.Contains("LW_") && !line.Contains("{"), "a line without its words: " + line);
                int after = Rand.Int;
                Rand.PopState();
                Rand.PushState(4711);
                Expect(after == Rand.Int, "reading the world drew from the game's random numbers");
            }
            finally { Rand.PopState(); }
        }

        private static void Gathered()
        {
            FactionState fs = Comp.livingStates.First(s => FactionNews.IsLive(Comp, s.faction) && s.settlements.Any(t => t.Active));
            Settlement town = fs.settlements.First(t => t.Active).Settlement;
            Pawn a = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer), b = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer), c = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            var saved = (Comp.roots, Comp.legends, Comp.figures, Comp.wars, Comp.tributaries, Comp.chronicle);
            List<TakenRecord> taken = Comp.lw_taken;
            DestroyedSettlement ruin = null;
            try
            {
                Comp.lw_taken = null;
                int year = LegendRecords.YearNow();
                Comp.roots = new List<PawnRoot>
                {
                    new PawnRoot { pawn = a, settlementId = town.ID, settlementName = "Old name", factionId = fs.factionId },
                    new PawnRoot { pawn = b, settlementId = town.ID, settlementName = "Old name", factionId = fs.factionId },
                    new PawnRoot { pawn = c, settlementId = int.MaxValue - 5, settlementName = "Ashford", factionId = fs.factionId },
                };
                Comp.legends = new List<LegendRecord> { Rec(LegendKind.Ruin, year, place: "Ashford") };
                Comp.figures = new List<Figure>
                {
                    new Figure { id = 1, status = FigureStatus.Active, factionId = fs.factionId, friends = { 1 } },
                    new Figure { id = 2, status = FigureStatus.Joined, factionId = fs.factionId, friends = { 1 } },
                    new Figure { id = 3, status = FigureStatus.Active, factionId = fs.factionId },
                };
                Comp.wars = new List<War>();
                Comp.tributaries = new List<TributaryRecord>
                {
                    new TributaryRecord { id = 1, settlementId = town.ID, townName = "Old name", state = TributaryState.Held },
                    new TributaryRecord { id = 2, townName = "Lost town", state = TributaryState.Lost },
                };
                Comp.chronicle = new ChronicleLog();
                PlanetTile empty = EmptyTile();
                ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(empty.LayerDef.DestroyedSettlementWorldObjectDef);
                ruin.Tile = empty;
                ruin.SetFaction(fs.faction);
                Find.WorldObjects.Add(ruin);
                Comp.legends[0].tile = empty.tileId;
                Comp.legends[0].factionA = fs.factionId;
                Comp.legends[0].factionB = Faction.OfPlayer.loadID;
                foreach (PlanetTile tile in new[] { empty, empty, town.Tile })
                    Comp.chronicle.entries.Add(new ChronicleEntry { defName = "LW_PlayerDestroyedSettlement", text = "x", tile = tile, factionB = fs.factionId, involvesPlayer = true });

                EndInput input = EndCredits.Gather(Comp);
                Expect(input.homes.Count == 2 && input.homes[0] == new EndPerson(a.LabelShort, town.Label, town.Faction.Name) && input.homes[1] == new EndPerson(c.LabelShort, "Ashford", null, year),
                    "the homes are " + string.Join(" | ", input.homes));
                Expect(input.friends == 1, $"{input.friends} friends in the towns, not the one who is no colonist");
                Expect(input.towns.Count == 1 && input.towns[0] == town.Label, "held towns: " + string.Join(", ", input.towns));
                Expect(input.ruins == 1, $"{input.ruins} ruins: one place twice, or a town that stands again, was counted");
                Expect(input.feud == null && input.warA == null && input.captive == null && input.settled == null, "a feud, a war or a lost colonist nobody recorded");

                Comp.chronicle.entries.Add(new ChronicleEntry { defName = "LW_TownSilent", tile = empty });
                Expect(EndCredits.Gather(Comp).ruins == 0, "a later plague ruin blamed on the colony");
                Comp.chronicle.entries.RemoveAt(Comp.chronicle.entries.Count - 1);
                Comp.legends[0].detail = nameof(FallCause.Silent);
                Comp.legends[0].factionB = -1;
                Expect(EndCredits.Gather(Comp).ruins == 0, "a pruned plague ruin blamed on the colony");
                Comp.legends[0].tile = town.Tile.tileId;
                Expect(EndCredits.Gather(Comp).homes.Count == 1, "the credits call a settled place a ruin");
                Comp.legends[0].tile = empty.tileId;
                Comp.roots.RemoveAt(1);
                a.SetFaction(fs.faction);
                Expect(EndCredits.Gather(Comp).homes.All(h => h.Town == "Ashford"), "somebody who left the colony is named as one of its people");
            }
            finally
            {
                if (ruin?.Spawned == true) ruin.Destroy();
                (Comp.roots, Comp.legends, Comp.figures, Comp.wars, Comp.tributaries, Comp.chronicle) = saved;
                Comp.lw_taken = taken;
                Figures.ResetCache();
                foreach (Pawn p in new[] { a, b, c })
                    if (!p.Destroyed) p.Destroy();
            }
        }

        /// <summary>Lines 4 and 5 from the records themselves: the first of each that still holds true.</summary>
        private static void Lost()
        {
            FactionState fs = Comp.livingStates.First(s => s.faction.HostileTo(Faction.OfPlayer) && FactionNews.IsLive(Comp, s.faction) && s.settlements.Any(t => t.Active));
            Settlement town = fs.settlements.First(t => t.Active).Settlement;
            Faction people = fs.faction;
            Pawn[] made = Enumerable.Range(0, 5).Select(_ => TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer)).ToArray();
            (Pawn free, Pawn held, Pawn second, Pawn home, Pawn moved) = (made[0], made[1], made[2], made[3], made[4]);
            var saved = (Comp.lw_taken, Comp.figures);
            try
            {
                foreach (Pawn p in new[] { held, second }) people.kidnapped.Kidnap(p, null);
                Comp.lw_taken = new[] { free, held, second }.Select(p => new TakenRecord { pawn = p, factionId = fs.factionId, townId = town.ID, townName = town.Label }).ToList();
                foreach (Pawn p in new[] { home, moved })
                {
                    p.SetFaction(people);
                    Find.WorldPawns.PassToWorld(p);
                }
                Comp.figures = new List<Figure>();
                Figures.ResetCache();
                Figure gone = Figures.RegisterFormer(moved, town), stays = Figures.RegisterFormer(home, town);
                if (gone == null || stays == null) throw new InvalidOperationException("nobody can be registered");
                gone.homeId = int.MaxValue - 5; // a town that is no more

                EndInput input = EndCredits.Gather(Comp);
                Expect(input.captive == new EndPerson(held.LabelShort, town.Label, null), $"held: {input.captive}, not the first who still is");
                Expect(input.settled == new EndPerson(home.LabelShort, town.Label, people.Name), $"settled: {input.settled}, not the first whose town still stands");
                stays.status = FigureStatus.Joined;
                Comp.lw_taken = null;
                input = EndCredits.Gather(Comp);
                Expect(input.captive == null && input.settled == null, "whoever came back is still told of as lost");
            }
            finally
            {
                foreach (Pawn p in new[] { held, second })
                    if (people.kidnapped.KidnappedPawnsListForReading.Contains(p)) people.kidnapped.RemoveKidnappedPawn(p);
                (Comp.lw_taken, Comp.figures) = saved;
                Figures.ResetCache();
                foreach (Pawn p in made)
                {
                    if (!p.Destroyed) p.Destroy();
                    if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
                    if (!p.Discarded) p.Discard(silentlyRemoveReferences: true);
                }
            }
        }

        /// <summary>What the credits show under the game's own method, which every ending calls.</summary>
        private static string Shown(string text, SongDef song)
        {
            GameVictoryUtility.ShowCredits(text, song);
            Screen_Credits window = Find.WindowStack.WindowOfType<Screen_Credits>() ?? throw new InvalidOperationException("no credits opened");
            try
            {
                var entries = (List<CreditsEntry>)AccessTools.Field(typeof(Screen_Credits), "creds").GetValue(window);
                return entries.OfType<CreditRecord_Text>().First().text;
            }
            finally { Find.WindowStack.TryRemove(window, doCloseSound: false); }
        }

        private static int Count(string text, string part) => text.Split(new[] { part }, StringSplitOptions.None).Length - 1;

        /// <summary>Two facts of an older world, so that every ending has something to say.</summary>
        private static void WithPast(Action body)
        {
            List<LegendRecord> saved = Comp.legends;
            try
            {
                Comp.legends = new List<LegendRecord> { Rec(LegendKind.Fall, 5000, 7) };
                body();
            }
            finally { Comp.legends = saved; }
        }

        private static void EightEndings() => WithPast(() =>
        {
            var endings = new List<(string name, SongDef song, bool leaves)>
            {
                ("ship", SongDefOf.EndCreditsSong, true), ("ship by a quest", SongDefOf.EndCreditsSong, true), ("ship without people", SongDefOf.EndCreditsSong, true),
                ("void embraced", null, false), ("void closed", null, false),
            };
            if (ModsConfig.IdeologyActive) endings.Add(("Archonexus", SongDefOf.ArchonexusVictorySong, true));
            if (ModsConfig.OdysseyActive)
            {
                endings.Add(("mechhive scavenged", SongDefOf.OdysseyCreditsSong, false));
                endings.Add(("mechhive destroyed", SongDefOf.OdysseyCreditsSong, false));
            }
            void All(bool stay)
            {
                foreach ((string name, SongDef song, bool leaves) in endings)
                {
                    string shown = Shown($"The end of {name}.", song);
                    Expect(shown.StartsWith($"The end of {name}.") && Count(shown, Heading) == 1, $"{name}: the heading stands {Count(shown, Heading)} times: {shown}");
                    Expect(shown.TrimEnd().EndsWith(leaves && !(stay && song == SongDefOf.EndCreditsSong) ? GoesOn : Stays), $"{name}, {(stay ? "colonists still here" : "nobody left behind")}: the last line is wrong: {shown}");
                }
            }
            // A ship that leaves colonists behind takes no colony away.
            List<Pawn> people = PawnsFinder.AllMaps_FreeColonistsSpawned.ToList();
            Expect(people.Count > 0, "fixture: no colonists on the map");
            All(stay: true);
            var places = people.Select(p => (pawn: p, map: p.Map, cell: p.Position)).ToList();
            try
            {
                foreach (Pawn p in people) p.DeSpawn();
                Expect(GameVictoryUtility.PawnsLeftBehind().NullOrEmpty(), "fixture: somebody is still left behind: " + GameVictoryUtility.PawnsLeftBehind());
                All(stay: false);
            }
            finally { foreach (var (pawn, map, cell) in places) GenSpawn.Spawn(pawn, cell, map); }
            int prefixes = Harmony.GetPatchInfo(AccessTools.Method(typeof(GameVictoryUtility), nameof(GameVictoryUtility.ShowCredits)))?.Prefixes.Count(p => p.owner == LivingWorldStartup.HarmonyId) ?? 0;
            Expect(prefixes == 1, $"{prefixes} prefixes of ours on the credits");
        });

        private static void Removal() => WithPast(() =>
        {
            Comp.preparedForRemoval = true;
            try { Expect(Shown("The end.", SongDefOf.EndCreditsSong) == "The end.", "a save prepared for removal has the world's lines"); }
            finally { Comp.preparedForRemoval = false; }
        });
    }
}
