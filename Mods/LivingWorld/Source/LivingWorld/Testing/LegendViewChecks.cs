using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The Legends page's world view (specs/legends-page.md §4). Plan "deephistory": the view on synthetic and injected lists (every kind and its places, filters as a property,
    /// no RNG, empty and inert, culled and gapped records, 20 000 records, links, the exact lines of the "now" panel, the words of the new keys, a save and reload). Plan
    /// "history-long": the view of the 300-year world (peoples, falls, ages, wars, causeless rows, build time). Reads draw no RNG; every injected fault counts that it fired.
    /// </summary>
    internal static class LegendViewChecks
    {
        private static readonly List<string> problems = new List<string>();
        private static string before;
        private static int cases, fired, skipped;
        /// <summary>Every injected fault the plan reaches: three in CulledAndGapped, one in Perf, four in NowState (which a world without a live faction, town and second faction cannot reach: a problem in deephistory).</summary>
        private const int ExpectedFaults = 8;
        /// <summary>The 10× budget of the spec: a build of 20 000 records in 250 ms, and the 300-year world's build, fail only far above it (Wine and a software GPU make timing noisy).</summary>
        private const long BudgetMs = 250, FailMs = 10 * BudgetMs;

        // Where each kind is shown, as the spec's §2 table spells it (a literal copy: LegendView.Placed and ChipsOf are checked against it).
        private static readonly Dictionary<LegendMode, LegendKind[]> placeTable = new Dictionary<LegendMode, LegendKind[]>
        {
            [LegendMode.Peoples] = new[] { LegendKind.Rise, LegendKind.Dynasty, LegendKind.Collapse, LegendKind.DarkAge, LegendKind.Fall },
            [LegendMode.Wars] = new[] { LegendKind.War },
            [LegendMode.Places] = new[] { LegendKind.Ruin, LegendKind.Fall },
            [LegendMode.Ages] = new[] { LegendKind.Era, LegendKind.DarkAge },
        };

        private static readonly Dictionary<LegendChip, LegendKind[]> chipTable = new Dictionary<LegendChip, LegendKind[]>
        {
            [LegendChip.Eras] = new[] { LegendKind.Era, LegendKind.DarkAge, LegendKind.Collapse },
            [LegendChip.Peoples] = new[] { LegendKind.Rise, LegendKind.Dynasty, LegendKind.Fall },
            [LegendChip.Wars] = new[] { LegendKind.War },
            [LegendChip.Places] = new[] { LegendKind.Ruin, LegendKind.Fall },
            [LegendChip.Rulers] = new[] { LegendKind.Dynasty },
        };

        /// <summary>The keys this step adds (the "now" lines and the view's); the words test reads these only, not the older <c>LW_Legends_</c> keys.</summary>
        private static readonly string[] newKeys =
        {
            "LW_Legends_View_Colony", "LW_Legends_View_World", "LW_Legends_Mode_Timeline", "LW_Legends_Mode_Peoples", "LW_Legends_Mode_Wars", "LW_Legends_Mode_Places",
            "LW_Legends_Mode_Ages", "LW_Legends_Filter_Show", "LW_Legends_Filter_Eras", "LW_Legends_Filter_Peoples", "LW_Legends_Filter_Wars", "LW_Legends_Filter_Places", "LW_Legends_Filter_Rulers",
            "LW_Legends_Filter_Faction", "LW_Legends_Filter_AnyFaction", "LW_Legends_Filter_Fallen", "LW_Legends_Filter_Years", "LW_Legends_Filter_Major", "LW_Legends_Empty",
            "LW_Legends_Ages_Empty", "LW_Legends_Ages_Until", "LW_Legends_Ages_DarkAge", "LW_Legends_Peoples_Header", "LW_Legends_Peoples_HeaderFell",
            "LW_Legends_Peoples_Unattributed", "LW_Legends_House_Until", "LW_Legends_LinkTip", "LW_Legends_ShowRuin", "LW_Legends_ShowRuinTip", "LW_Legends_Now_Heading",
            "LW_Legends_Now_War", "LW_Legends_Now_Held", "LW_Legends_Now_HeldFell", "LW_Legends_Now_Site", "LW_Legends_Now_Grudge", "LW_Legends_Now_GrudgeSee",
        };

        internal static void Register()
        {
            if (AutoTest.Plan == "deephistory")
            {
                AutoTest.OnBegin.Add(Run);
                AutoTest.BeforeSave.Add(() => before = WorldSignature());
                AutoTest.AfterReload.Add(AfterReload);
                AutoTest.Checks.Add(Finish);
            }
            else if (AutoTest.Plan == "history-long") AutoTest.Checks.Add(LongHistory);
        }

        private static void Expect(bool ok, string message)
        {
            cases++;
            if (!ok) problems.Add("legend view: " + message);
        }

        private static void Skip(string what)
        {
            skipped++;
            Log.Message("[LivingWorld:test] legend view: SKIPPED " + what);
        }

        private static IEnumerable<string> Finish()
        {
            Log.Message($"[LivingWorld:test] legend view: {cases} cases, {fired} of {ExpectedFaults} injected-fault branches reached, {skipped} skipped, {problems.Count} problems");
            return fired >= ExpectedFaults ? problems : problems.Append($"legend view: only {fired} of {ExpectedFaults} injected-fault branches reached (see the SKIPPED lines)");
        }

        private static void Run()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            try
            {
                var every = OfEveryKind();
                EveryKind(every);
                var random = RandomList();
                Properties(random);
                NoRandom(comp, every, random);
                Empty(comp);
                NowFixtures();
                NowState(comp);
                CulledAndGapped();
                Perf();
                SliderDrag();
                Links(comp);
                Wording();
                Reopen();
            }
            catch (Exception e)
            {
                problems.Add("legend view: a case threw " + e);
            }
        }

        private static LegendRecord Rec(int id, int year, LegendKind kind, int a = -1, int b = -1, string nameA = null, string nameB = null, string place = null,
            string detail = null, int weight = -1, int cause = -1, int tile = -1, int day = 0) => new LegendRecord
        {
            id = id, year = year, day = (byte)day, kind = kind, factionA = a, factionB = b, nameA = nameA, nameB = nameB, place = place, detail = detail, causeId = cause, tile = tile,
            weight = weight >= 0 ? weight : LegendRecords.WeightOf(kind),
        };

        private static string DetailFor(LegendKind kind) => kind switch
        {
            LegendKind.Era => "dark", LegendKind.DarkAge => "years:20", LegendKind.War => "towns:2", LegendKind.Dynasty => "Vane", LegendKind.Rise => "restored",
            LegendKind.Fall => "Razed", LegendKind.Collapse => "capital", LegendKind.Relic => "a banner was lost", _ => null,
        };

        /// <summary>One record of each of the ten kinds and one of a kind byte nothing knows.</summary>
        private static List<LegendRecord> OfEveryKind()
        {
            var list = new List<LegendRecord>();
            int id = 1;
            foreach (LegendKind kind in Enum.GetValues(typeof(LegendKind)).Cast<LegendKind>().Append((LegendKind)200))
                list.Add(Rec(id, 5500 + 3 * id++, kind, 1, 2, "Hale Realm", "Vane Hold", "Ashford", DetailFor(kind), tile: 3));
            return list;
        }

        private static (uint seed, uint iterations, int stack) ReadRand()
        {
            Type rand = typeof(Rand);
            return ((uint)AccessTools.Field(rand, "seed").GetValue(null), (uint)AccessTools.Field(rand, "iterations").GetValue(null),
                ((ICollection)AccessTools.Field(rand, "stateStack").GetValue(null)).Count);
        }

        private static IEnumerable<int> EntryIds(IReadOnlyList<LegendRow> rows) => rows.Where(r => !r.IsHeader).Select(r => r.record.id);

        private static void EveryKind(List<LegendRecord> list)
        {
            var view = new LegendView();
            view.Sync(list, 1);
            var ids = list.Select(r => r.id).OrderBy(i => i).ToArray();
            foreach (LegendMode mode in Enum.GetValues(typeof(LegendMode)))
            {
                IReadOnlyList<LegendRow> rows = view.Build(mode, LegendFilter.None);
                int[] expected = mode == LegendMode.Timeline ? ids : list.Where(r => placeTable[mode].Contains(r.kind)).Select(r => r.id).OrderBy(i => i).ToArray();
                Expect(EntryIds(rows).OrderBy(i => i).SequenceEqual(expected), $"{mode} shows records {string.Join(",", EntryIds(rows).OrderBy(i => i))}, the table says {string.Join(",", expected)}");
                Expect(rows.Where(r => !r.IsHeader).All(r => !r.text.NullOrEmpty()), $"{mode} has a row with no text");
            }
            Expect(EntryIds(view.Build(LegendMode.Timeline, LegendFilter.None)).Contains(list[^1].id), "Timeline dropped the record of an unknown kind");
            foreach (LegendKind kind in list.Select(r => r.kind))
            {
                bool placedAnywhere = Enum.GetValues(typeof(LegendMode)).Cast<LegendMode>().Where(m => m != LegendMode.Timeline).Any(m => LegendView.Placed(m, kind));
                if (kind == LegendKind.Founding || kind == LegendKind.Relic || kind == (LegendKind)200)
                    Expect(!placedAnywhere && LegendView.ChipsOf(kind) == LegendChip.None, $"{kind} is placed outside the Timeline or answers to a chip");
            }
            foreach (var kv in chipTable)
            {
                var rows = view.Build(LegendMode.Timeline, LegendFilter.None with { Chips = kv.Key });
                Expect(EntryIds(rows).OrderBy(i => i).SequenceEqual(list.Where(r => kv.Value.Contains(r.kind)).Select(r => r.id).OrderBy(i => i)), $"chip {kv.Key} selects other kinds than the table says");
            }
        }

        private static List<LegendRecord> RandomList()
        {
            var list = new List<LegendRecord>();
            var kinds = Enum.GetValues(typeof(LegendKind)).Cast<LegendKind>().Append((LegendKind)200).ToArray();
            Rand.PushState(0x4C564331);
            try
            {
                for (int i = 1; i <= 300; i++)
                {
                    LegendKind kind = kinds[Rand.Range(0, kinds.Length)];
                    list.Add(Rec(i, 5500 + Rand.Range(0, 300), kind, Rand.Range(1, 6), Rand.Chance(0.8f) ? Rand.Range(1, 6) : -1, "F" + i, "G" + i, "P" + i, DetailFor(kind),
                        weight: Rand.Chance(0.5f) ? -1 : Rand.Range(0, 101), day: Rand.Range(0, 60)));
                }
            }
            finally { Rand.PopState(); }
            return list;
        }

        /// <summary>Every mode × chip set × faction × range × major: the rows are exactly the records the filter and the table pass, once each.</summary>
        private static void Properties(List<LegendRecord> list)
        {
            var view = new LegendView();
            view.Sync(list, 1);
            var chipSets = new[] { LegendChip.None, LegendChip.Eras, LegendChip.Peoples | LegendChip.Wars, LegendChip.Places, LegendChip.Rulers,
                LegendChip.Eras | LegendChip.Peoples | LegendChip.Wars | LegendChip.Places | LegendChip.Rulers };
            var ranges = new[] { (int.MinValue, int.MaxValue), (5600, 5700), (5650, 5650) };
            int builds = 0, bad = 0;
            foreach (LegendMode mode in Enum.GetValues(typeof(LegendMode)))
                foreach (LegendChip chips in chipSets)
                    foreach (int faction in new[] { -1, 2, 5 })
                        foreach (var (min, max) in ranges)
                            foreach (bool major in new[] { false, true })
                            {
                                var filter = new LegendFilter(chips, faction, min, max, major);
                                var expected = list.Where(r => (mode == LegendMode.Timeline || placeTable[mode].Contains(r.kind))
                                    && (chips == LegendChip.None || chipTable.Any(kv => (chips & kv.Key) != 0 && kv.Value.Contains(r.kind)))
                                    && (faction < 0 || r.factionA == faction || r.factionB == faction) && r.year >= min && r.year <= max && (!major || r.weight >= 50))
                                    .Select(r => r.id).OrderBy(i => i).ToArray();
                                var actual = EntryIds(view.Build(mode, filter)).OrderBy(i => i).ToArray();
                                builds++;
                                if (!actual.SequenceEqual(expected) && ++bad <= 3)
                                    problems.Add($"legend view: {mode} chips {chips} faction {faction} years {min}-{max} major {major} returned {actual.Length} records, expected {expected.Length}");
                            }
            Expect(bad == 0, $"{bad} of {builds} filter combinations returned the wrong records");
            Expect(builds == 5 * 6 * 3 * 3 * 2, "the property loop did not run every combination");
        }

        private static void NoRandom(LivingWorldComponent comp, List<LegendRecord> every, List<LegendRecord> random)
        {
            var view = new LegendView(id => id == 1);
            var before = ReadRand();
            view.Sync(random, 1);
            foreach (LegendMode mode in Enum.GetValues(typeof(LegendMode))) view.Build(mode, LegendFilter.None);
            foreach (LegendRecord r in every) LegendRecords.Render(r);
            NowInput input = LegendNow.Gather(comp, every);
            input.siteDistance(every.First(r => r.kind == LegendKind.Ruin));
            LegendNow.Lines(every, input);
            foreach (LegendRow row in view.Build(LegendMode.Timeline, LegendFilter.None)) view.LinkFor(row);
            foreach (LegendRecord r in every) LegendsList.RuinAt(r);
            Page_Factions.pendingFocus = 5; // the link's focus: set, read, cleared again, no draw needed
            Page_Factions.pendingFocus = -1;
            Expect(before == ReadRand(), "building the modes, rendering, measuring or the link logic changed the Rand state");

            var checkView = new LegendView();
            checkView.Sync(every, 1);
            Expect(checkView.Build(LegendMode.Timeline, LegendFilter.None).Where(r => !r.IsHeader).All(r => r.text == LegendRecords.Render(r.record)), "a row's text is not the record's Render text");
        }

        private static void Empty(LivingWorldComponent comp)
        {
            var view = new LegendView();
            view.Sync(new List<LegendRecord>(), 1);
            foreach (LegendMode mode in Enum.GetValues(typeof(LegendMode)))
                Expect(view.Build(mode, LegendFilter.None).Count == 0, $"{mode} has rows with no records");
            Expect("LW_Legends_Empty".TryTranslate(out TaggedString empty) && !empty.RawText.NullOrEmpty(), "the empty text has no translation");
            Expect(view.YearBounds == (0, 0) && view.Factions.Count == 0 && !view.HasEra, "an empty view reports years, factions or an era");
            Expect(LegendNow.Lines(new List<LegendRecord>(), new NowInput()).Count == 0, "the panel has lines with no records, no town and no grievance");
            if (Tuning.Inert)
            {
                var inert = new LegendView();
                inert.Sync(comp.legends, comp.nextLegendId);
                Expect(comp.legends.Count == 0 && Enum.GetValues(typeof(LegendMode)).Cast<LegendMode>().All(m => inert.Build(m, LegendFilter.None).Count == 0), "legend records exist or show in the inert run");
            }
            else Skip("the inert half (no legend records when Tuning.Inert): runs only with LIVINGWORLD_P1_INERT=1 in the environment, which no gate sets");
        }

        private static void NowFixtures()
        {
            var records = new List<LegendRecord>();
            var input = new NowInput { colony = "Testcolony", playerId = 900, isLive = id => id == 10 || id == 11 };
            Expect(LegendNow.Lines(records, input).Count == 0, "the panel shows lines for no fixture");
            input.holdings.Add(new NowHolding("Ashford", "Vane Hold", 7, "Hale Realm", 5512, 4f));
            input.grudges.Add(new NowGrudge(8, "Hale", 12f, 5520, "raided a caravan"));
            List<string> lines = LegendNow.Lines(records, input);
            Expect(lines.Count == 2 && lines[0] == "Ashford was formerly held by Vane Hold. Hale Realm has held it since year 5512."
                && lines[1] == "Hale's grievance against Testcolony dates from year 5520; most recent entry: Raided a caravan.", "the lines with no records are [" + string.Join(" | ", lines) + "]");

            var war = Rec(1, 5530, LegendKind.War, 10, 11, "Hale Realm", "Vane Hold", detail: "towns:2");
            var fall = Rec(2, 5528, LegendKind.Fall, 7, 10, "Vane Hold", "Hale Realm", detail: "Conquered");
            var ruin = Rec(3, 5521, LegendKind.Ruin, 8, 11, "Hale", "Vane Hold", "Ashford", tile: 5);
            var pairWar = Rec(4, 5519, LegendKind.War, 8, 900, "Hale", "Testcolony", detail: "years:4");
            records.AddRange(new[] { war, fall, ruin, pairWar });
            input.siteDistance = r => r.id == 3 ? 12.4f : -1f;
            lines = LegendNow.Lines(records, input);
            Expect(lines.Count == 4, $"the lines with four records are {lines.Count}, expected 4");
            Expect(lines.Contains("A war between Hale Realm and Vane Hold ended in year 5530 (2 recorded town events)."), "the war line is not 'ended in year Y (detail)': " + string.Join(" | ", lines));
            Expect(lines.Contains("Ashford was formerly held by Vane Hold. Hale Realm has held it since year 5512. Vane Hold fell in year 5528 and was conquered by Hale Realm."), "the fall line: " + string.Join(" | ", lines));
            Expect(lines.Contains("Ashford was razed by Vane Hold in year 5521; the site is 12 tiles from Testcolony."), "the ruin line is not past tense with a measured distance: " + string.Join(" | ", lines));
            Expect(lines.Contains("Hale's grievance against Testcolony dates from year 5520; most recent entry: Raided a caravan (see year 5519)."), "the grievance line with a war of the pair: " + string.Join(" | ", lines));
            Expect(LegendRecords.Render(war).StripTags().Contains(LegendNow.WarDetail(war).StripTags()) && LegendRecords.Render(fall).StripTags().Contains(LegendNow.FallCause(fall).StripTags()), "the panel's war detail or fall cause differs from the record's own text");
            Expect(LegendRecords.Render(Rec(5, 5530, LegendKind.War, 10, 11, "A", "B", detail: "years:4")).StripTags().Contains(LegendNow.WarDetail(Rec(5, 5530, LegendKind.War, detail: "years:4")).StripTags()), "the years detail of a war differs from the record's text");
            input.isLive = _ => false;
            Expect(!LegendNow.Lines(records, input).Any(l => l.StartsWith("A war")), "a war of peoples that are gone is in the panel");
            input.isLive = id => true;
            for (int i = 0; i < 6; i++) input.grudges.Add(new NowGrudge(20 + i, "G" + i, 10f + i, 5500, "x"));
            for (int i = 0; i < 4; i++) input.holdings.Add(new NowHolding("T" + i, "O", 99, "W", 5500, i));
            Expect(LegendNow.Lines(records, input).Count <= LegendNow.MaxLines, "the panel has more than six lines");
            // The Factions page's gate: below 5 is no line, and a grievance with no amount gate would show a paid-off one.
            var small = new NowInput { colony = "C", playerId = 900 };
            small.grudges.Add(new NowGrudge(8, "Hale", 4.9f, 5520, "paid blood price"));
            Expect(LegendNow.Lines(new List<LegendRecord>(), small).Count == 0, "a grievance below the Factions page's gate has a line");
            small.grudges[0] = small.grudges[0] with { Amount = 5f };
            Expect(LegendNow.Lines(new List<LegendRecord>(), small).Count == 1, "a grievance at the Factions page's gate has no line");
        }

        /// <summary>The panel on the live game: a town held by others since a history stamp, and a grievance updated with negative amounts (the real <c>AddGrudge</c>), put back after.</summary>
        private static void NowState(LivingWorldComponent comp)
        {
            Faction player = Faction.OfPlayer;
            FactionState fs = comp.factionStates.FirstOrDefault(s => s?.faction != null && FactionNews.IsLive(comp, s.faction));
            CompSettlementLife life = ChroniclePage.LiveSettlements().FirstOrDefault(l => l.Settlement.Faction is { IsPlayer: false } && l.Settlement.Faction == fs?.faction)
                ?? ChroniclePage.LiveSettlements().FirstOrDefault(l => l.Settlement.Faction is { IsPlayer: false });
            Faction other = comp.factionStates.Select(s => s?.faction).FirstOrDefault(f => f != null && f != life?.Settlement.Faction && FactionNews.IsLive(comp, f));
            if (fs == null || life == null || other == null || player == null)
            {
                // deephistory always has factions and towns: the skip would leave the real AddGrudge fixtures unrun.
                Skip("the live 'now' panel: no live faction, town and second faction in this world");
                problems.Add("legend view: the live 'now' panel was skipped: deephistory has no live faction, town and second faction");
                return;
            }

            var saved = fs.grievances.Select(g => new Grievance { otherFactionId = g.otherFactionId, amount = g.amount, reason = g.reason, sinceTicks = g.sinceTicks }).ToList();
            var (was, wasSince) = (life.originalFactionId, life.occupiedSinceTicks);
            var empty = new List<LegendRecord>();
            // Only the fixture's own town and grievance go to the panel's lines: the live world may hold others that fill the six.
            NowInput Only(NowInput all)
            {
                var only = new NowInput { colony = all.colony, playerId = all.playerId, isLive = all.isLive };
                only.grudges.AddRange(all.grudges.Where(g => g.FactionId == fs.faction.loadID));
                only.holdings.AddRange(all.holdings.Where(h => h.Town == life.Settlement.Label));
                return only;
            }
            try
            {
                fs.grievances.RemoveAll(g => g.otherFactionId == player.loadID);
                var none = LegendNow.GrudgeStamp(comp);
                // No prior grievance: a negative amount makes a new one, below the gate: no line.
                Diplomacy.AddGrudge(fs, player, -15f, "paid blood price");
                fired++;
                Expect(fs.grievances.Any(g => g.otherFactionId == player.loadID && g.amount < 0f), "AddGrudge with a negative amount no longer creates a grievance (the premise of the line's gate)");
                Expect(LegendNow.Lines(empty, Only(LegendNow.Gather(comp, empty))).Count == 0, "a negative new grievance has a line");
                // Held at 20, then lowered to 12 by a conciliatory entry: the first date and the latest reason, as two facts.
                fs.grievances.RemoveAll(g => g.otherFactionId == player.loadID);
                Diplomacy.AddGrudge(fs, player, 20f, "raided a caravan");
                Expect(LegendNow.GrudgeStamp(comp) != none, "the panel key does not see a new grievance");
                int since = fs.grievances.First(g => g.otherFactionId == player.loadID).sinceTicks - 2 * GenDate.TicksPerYear;
                fs.grievances.First(g => g.otherFactionId == player.loadID).sinceTicks = since;
                Diplomacy.AddGrudge(fs, player, -8f, "returned a prisoner");
                fired++;
                int year = GenDate.Year(LegendsExport.SimToAbs(since), 0f);
                List<string> lines = LegendNow.Lines(empty, Only(LegendNow.Gather(comp, empty)));
                Expect(lines.Count == 1 && lines[0] == $"{fs.faction.Name}'s grievance against {player.Name} dates from year {year}; most recent entry: Returned a prisoner.",
                    "the updated grievance line is: " + string.Join(" | ", lines));
                // Lowered under the gate by another negative update: no line.
                Diplomacy.AddGrudge(fs, player, -9f, "paid blood price");
                fired++;
                Expect(LegendNow.Lines(empty, Only(LegendNow.Gather(comp, empty))).Count == 0, "a grievance pushed under the gate still has a line");

                // The town: -1 is not occupied; a negative history stamp is a date.
                life.originalFactionId = other.loadID;
                life.occupiedSinceTicks = -1;
                Expect(life.Occupied, "the fixture town is not occupied");
                Expect(!LegendNow.Gather(comp, empty).holdings.Any(h => h.Town == life.Settlement.Label), "a town with the not-occupied stamp has a holding");
                life.occupiedSinceTicks = -5 * GenDate.TicksPerYear;
                int heldYear = GenDate.Year(LegendsExport.SimToAbs(life.occupiedSinceTicks), 0f);
                lines = LegendNow.Lines(empty, Only(LegendNow.Gather(comp, empty)));
                fired++;
                Expect(lines.Count == 1 && lines[0] == $"{life.Settlement.Label} was formerly held by {other.Name}. {life.Settlement.Faction.Name} has held it since year {heldYear}.",
                    "a town held since a negative stamp: " + string.Join(" | ", lines));
            }
            finally
            {
                fs.grievances.Clear();
                fs.grievances.AddRange(saved);
                (life.originalFactionId, life.occupiedSinceTicks) = (was, wasSince);
            }
        }

        private static void CulledAndGapped()
        {
            var list = new List<LegendRecord>();
            for (int i = 0; i < 50; i++)
                list.Add(Rec(100 + i, 5500 + i, LegendKind.War, 1, 2, "A", "B", detail: "years:3", weight: 1 + i % 5, cause: i % 10 == 9 ? 100 + i - 1 : -1));
            list.Add(Rec(200, 5560, LegendKind.Fall, 1, 2, "A", "B", detail: "Razed", cause: 9999));
            fired++; // a cause that does not exist
            var view = new LegendView();
            view.Sync(list, 1);
            Expect(view.Build(LegendMode.Timeline, LegendFilter.None).Count == 51 && view.Build(LegendMode.Places, LegendFilter.None).Count == 1, "a record with a missing cause changed the rows");
            Expect(view.Build(LegendMode.Timeline, LegendFilter.None).All(r => r.indent == 0), "a row is indented by a cause");
            LegendRecords.Cull(list, 40);
            fired++;
            Expect(list.Count < 51, "the cull did not drop records");
            Expect(view.Sync(list, 1) && view.Build(LegendMode.Timeline, LegendFilter.None).Count == list.Count, "after Cull the view does not show what is left");

            // Dynasty: A to B (year 10), B to C (50, culled), C to D (90): no span from 10 to 90.
            var r1 = Rec(1, 5510, LegendKind.Dynasty, 1, nameA: "Hale Realm", nameB: "A", detail: "B");
            var r2 = Rec(2, 5550, LegendKind.Dynasty, 1, nameA: "Hale Realm", nameB: "B", detail: "C");
            var r3 = Rec(3, 5590, LegendKind.Dynasty, 1, nameA: "Hale Realm", nameB: "C", detail: "D");
            var gapped = new List<LegendRecord> { r1, r3 };
            fired++;
            var dynasty = new LegendView();
            dynasty.Sync(gapped, 1);
            string[] texts = dynasty.Build(LegendMode.Peoples, LegendFilter.None).Where(r => !r.IsHeader).Select(r => r.text).ToArray();
            Expect(texts.Length == 2 && !texts.Any(t => t.Contains("held the rule until")), "a gap in the houses was closed over: " + string.Join(" | ", texts));
            Expect(texts.Length == 2 && texts[1].Contains("took the rule") && texts[1].Contains("5590"), "the last house does not say it took the rule in its year: " + string.Join(" | ", texts));
            dynasty.Sync(new List<LegendRecord> { r1, r2, r3 }, 1);
            texts = dynasty.Build(LegendMode.Peoples, LegendFilter.None).Where(r => !r.IsHeader).Select(r => r.text).ToArray();
            Expect(texts.Length == 3 && texts[0].EndsWith("(House B held the rule until year 5550.)") && texts[1].EndsWith("(House C held the rule until year 5590.)") && !texts[2].Contains("until"),
                "a continuous line of houses has the wrong spans: " + string.Join(" | ", texts));

            // Ages: an era strip with its span as "until", a dark age as a plan; a view with a dark age and no era says so.
            var eras = new List<LegendRecord>
            {
                Rec(1, 5500, LegendKind.Era, nameA: "Iron", detail: "shift"), Rec(2, 5540, LegendKind.Era, nameA: "Dusk", detail: "dark"),
                Rec(3, 5545, LegendKind.DarkAge, 1, nameA: "Hale Realm", detail: "years:20"),
            };
            var ages = new LegendView();
            ages.Sync(eras, 1);
            var strip = ages.Build(LegendMode.Ages, LegendFilter.None);
            Expect(strip.Count == 3 && strip[0].text.EndsWith("(until year 5540)") && !strip[1].text.Contains("until") && strip[2].indent == 1
                && strip[2].text.StripTags() == "Hale Realm: Dark age from year 5545, set for 20 years", "the ages strip is: " + string.Join(" | ", strip.Select(r => r.text)));
            ages.Sync(new List<LegendRecord> { eras[2] }, 1);
            Expect(!ages.HasEra && ages.Build(LegendMode.Ages, LegendFilter.None).Count == 1 && "LW_Legends_Ages_Empty".CanTranslate(), "dark age without an era is not handled");
        }

        private static void Perf()
        {
            var list = new List<LegendRecord>(20000);
            var kinds = Enum.GetValues(typeof(LegendKind)).Cast<LegendKind>().ToArray();
            for (int i = 1; i <= 20000; i++)
            {
                LegendKind kind = kinds[i % kinds.Length];
                list.Add(Rec(i, 5500 + i % 300, kind, 1 + i % 40, 1 + (i * 7) % 40, "Faction " + i % 40, "Other " + i % 41, "Place " + i, DetailFor(kind), day: i % 60));
            }
            var view = new LegendView();
            var watch = Stopwatch.StartNew();
            view.Sync(list, 1);
            IReadOnlyList<LegendRow> all = view.Build(LegendMode.Timeline, LegendFilter.None);
            long ms = watch.ElapsedMilliseconds;
            Log.Message($"[LivingWorld:test] legend view: built {all.Count} rows in {ms} ms (20 000 records; budget {BudgetMs} ms, fails above {FailMs} ms)");
            Expect(all.Count == 20000 && ms <= FailMs, $"building 20 000 records took {ms} ms (fails above {FailMs} ms)");
            int rendered = view.RenderCalls;
            Expect(rendered == 20000, $"the first build rendered {rendered} records, expected 20000");
            var wars = view.Build(LegendMode.Timeline, LegendFilter.None with { Chips = LegendChip.Wars });
            var ranged = view.Build(LegendMode.Peoples, LegendFilter.None with { YearMin = 5550, YearMax = 5600 });
            fired++;
            Expect(wars.Count < all.Count && ranged.Count != all.Count && view.RenderCalls == rendered, $"a chip click or a range change called Render {view.RenderCalls - rendered} times");
            var rebuilt = view.Build(LegendMode.Timeline, LegendFilter.None);
            Expect(ReferenceEquals(rebuilt, view.Build(LegendMode.Timeline, LegendFilter.None)) && !ReferenceEquals(rebuilt, wars), "the rows list is rebuilt while nothing changed");

            const float rowH = 30f, viewH = 500f;
            var offsets = new float[all.Count + 1];
            for (int i = 0; i <= all.Count; i++) offsets[i] = i * rowH;
            int maxRows = (int)Math.Ceiling(viewH / rowH) + 2;
            foreach (float scroll in new[] { 0f, 123.4f, offsets[all.Count] / 2f, offsets[all.Count] - viewH, offsets[all.Count] + 100f })
            {
                var (first, last) = LegendView.VisibleRange(offsets, scroll, viewH);
                bool inRange = scroll > offsets[all.Count] || (first >= 0 && last <= all.Count && offsets[first] <= scroll && (last == all.Count || offsets[last] >= scroll + viewH));
                Expect(last - first <= maxRows && inRange, $"VisibleRange at {scroll} is {first}..{last}");
            }
            Expect(LegendView.VisibleRange(new float[] { 0f }, 10f, 100f) == (0, 0) && LegendView.VisibleRange(null, 0f, 10f) == (0, 0), "VisibleRange with no rows is not empty");
        }

        /// <summary>The year slider's frame: a new filter on 3000 records (the cap) re-selects and lays out, and must not render or measure a row it knows.</summary>
        private static void SliderDrag()
        {
            var list = new List<LegendRecord>(3001);
            var kinds = Enum.GetValues(typeof(LegendKind)).Cast<LegendKind>().ToArray();
            for (int i = 1; i <= 3000; i++)
            {
                LegendKind kind = kinds[i % kinds.Length];
                list.Add(Rec(i, 5500 + i % 300, kind, 1 + i % 40, 1 + (i * 7) % 40, "Faction " + i % 40, "Other " + i % 41, "Place " + i, DetailFor(kind), day: i % 60));
            }
            // The font's own height where the plan can call it (it needs the GUI); a stand-in otherwise, so the cache is checked either way.
            bool real = true;
            try
            {
                Text.Font = GameFont.Small;
                Text.CalcHeight("probe", 300f);
            }
            catch (Exception)
            {
                real = false;
            }
            Func<string, float, float> calc = real ? (Func<string, float, float>)Text.CalcHeight : (text, width) => 18f * (1 + text.Length / Math.Max(1f, width / 6f));
            if (!real) Skip("the font's text height in the slider timing: the stand-in measures it (layout cost only)");
            var view = new LegendView();
            var layout = new LegendsList();
            var watch = Stopwatch.StartNew();
            view.Sync(list, 1);
            IReadOnlyList<LegendRow> rows = view.Build(LegendMode.Timeline, LegendFilter.None);
            layout.Measure(rows, 900f, calc);
            long cold = watch.ElapsedMilliseconds;
            int measured = layout.Measured, rendered = view.RenderCalls;
            Expect(rows.Count == 3000 && measured == 3000 && rendered == 3000, $"the first build of 3000 records measured {measured} and rendered {rendered} rows");
            watch.Restart();
            const int frames = 30;
            for (int f = 0; f < frames; f++)
            {
                rows = view.Build(LegendMode.Timeline, LegendFilter.None with { YearMin = 5500 + f, YearMax = 5800 - f });
                layout.Measure(rows, 900f, calc);
            }
            double perFrame = watch.ElapsedMilliseconds / (double)frames;
            Log.Message($"[LivingWorld:test] legend view: 3000 records: Build + Measure {cold} ms cold ({(real ? "font" : "stand-in")} heights), {perFrame:0.0} ms per slider frame over {frames} frames, {layout.Measured - measured} rows re-measured, {view.RenderCalls - rendered} re-rendered");
            Expect(layout.Measured == measured && view.RenderCalls == rendered, $"a slider drag measured {layout.Measured - measured} and rendered {view.RenderCalls - rendered} rows it already knew");
            Expect(cold <= FailMs && perFrame <= FailMs, $"3000 records took {cold} ms cold and {perFrame:0.0} ms per slider frame (fails above {FailMs} ms)");
            // A new record renders alone and measures alone; the cached texts stay while the list is the same one.
            list.Add(Rec(3001, 5800, LegendKind.War, 1, 2, "Faction 1", "Other 2", detail: "towns:3"));
            view.Sync(list, 2);
            rows = view.Build(LegendMode.Timeline, LegendFilter.None);
            layout.Measure(rows, 900f, calc);
            Expect(rows.Count == 3001 && view.RenderCalls == rendered + 1 && layout.Measured == measured + 1, $"a new record rendered {view.RenderCalls - rendered} and measured {layout.Measured - measured} rows");
            layout.Measure(rows, 700f, calc);
            Expect(layout.Measured == measured + 1 + 3001, "another width does not measure again");
            // The same record and text at another indent is another height: Timeline (indent 0) against an indented mode.
            var timeline = rows.Where(r => !r.IsHeader).ToDictionary(r => r.record.id);
            LegendRow[] indented = Enum.GetValues(typeof(LegendMode)).Cast<LegendMode>().Where(m => m != LegendMode.Timeline)
                .SelectMany(m => view.Build(m, LegendFilter.None)).Where(r => !r.IsHeader && r.indent > 0 && timeline.TryGetValue(r.record.id, out LegendRow t) && t.indent == 0 && t.text == r.text).ToArray();
            Expect(indented.Length > 0, "no record shows with the same text at indent 0 in Timeline and indented in another mode");
            var cacheLayout = new LegendsList();
            cacheLayout.Measure(rows, 900f, calc);
            int before = cacheLayout.Measured;
            cacheLayout.Measure(indented, 900f, calc);
            Expect(cacheLayout.Measured - before == indented.Length, $"{indented.Length} indented rows measured {cacheLayout.Measured - before} times, they share a height with the Timeline rows at indent 0");
        }

        private static void Links(LivingWorldComponent comp)
        {
            var records = new List<LegendRecord>
            {
                Rec(1, 5500, LegendKind.Rise, 1, nameA: "Living"), Rec(2, 5501, LegendKind.Fall, 2, 1, "Fallen", "Living", detail: "Conquered"), Rec(3, 5502, LegendKind.Era, nameA: "Iron", detail: "shift"),
            };
            bool alive = true;
            var view = new LegendView(id => alive && id == 1);
            view.Sync(records, 1);
            var rows = view.Build(LegendMode.Timeline, LegendFilter.None);
            Expect(rows.Single(r => r.record.id == 1).faction == 1 && view.LinkFor(rows.Single(r => r.record.id == 1)) == 1, "a living faction's row has no link");
            Expect(view.LinkFor(rows.Single(r => r.record.id == 2)) == -1, "a fallen faction's row has a link");
            Expect(view.LinkFor(rows.Single(r => r.record.id == 3)) == -1 && view.LinkFor(LegendRow.Header("k", "h", 0, false)) == -1, "an era or a header of no people has a link");
            // Peoples: the link sits on the header of a living people, its rows carry none.
            var peoples = view.Build(LegendMode.Peoples, LegendFilter.None);
            Expect(peoples.Where(r => r.IsHeader).Any(r => view.LinkFor(r) == 1 && r.linkName == "Living") && peoples.Where(r => !r.IsHeader).All(r => view.LinkFor(r) == -1),
                "in Peoples the link is not on the living people's header alone");
            Expect(peoples.Where(r => r.IsHeader && r.faction == 2).All(r => view.LinkFor(r) == -1), "a fallen people's header has a link");
            Expect(view.Factions.Any(x => x.id == 1 && x.live), "M6: live faction missing before reopening");
            alive = false;
            view.ForgetLive();
            Expect(view.Factions.Any(x => x.id == 1 && !x.live), "M6: stale menu after defeat");
            var live = comp.factionStates.Select(s => s?.faction).FirstOrDefault(f => f != null && FactionNews.IsLive(comp, f));
            if (live == null) Skip("links to a real living faction: none in this world");
            else
            {
                var real = new LegendView(id => FactionNews.IsLive(comp, comp.FactionById(id)));
                real.Sync(new List<LegendRecord> { Rec(1, 5500, LegendKind.Rise, live.loadID, nameA: live.Name), Rec(2, 5501, LegendKind.Fall, 987654, nameA: "Gone") }, 1);
                var rr = real.Build(LegendMode.Timeline, LegendFilter.None);
                Expect(real.LinkFor(rr.Single(r => r.record.id == 1)) == live.loadID && real.LinkFor(rr.Single(r => r.record.id == 2)) == -1, "the real faction predicate links a fallen or unknown id");
            }

            // The ruin button needs a destroyed settlement at the tile.
            WorldObjectsHolder objects = Find.WorldObjects;
            DestroyedSettlement ruin = objects.DestroyedSettlements.FirstOrDefault(r => r.Spawned && r.Tile.Layer.IsRootSurface);
            int clear = Enumerable.Range(0, Math.Min(Find.WorldGrid.TilesCount, 5000)).First(t => !objects.AnyDestroyedSettlementAt(new PlanetTile(t)));
            Expect(LegendsList.RuinAt(Rec(1, 5500, LegendKind.Ruin, tile: clear)) == null && LegendsList.RuinAt(Rec(1, 5500, LegendKind.Ruin)) == null
                && LegendsList.RuinAt(Rec(1, 5500, LegendKind.Fall, tile: clear)) == null, "a ruin button is offered with no destroyed settlement at the tile");
            if (ruin == null) Skip("the ruin button with a standing ruin: this world has no destroyed settlement");
            else
            {
                int owner = ruin.Faction?.loadID ?? -1;
                if (owner < 0) Skip("the ruin button for a ruin of a people: the standing ruin has no faction");
                else
                {
                    Expect(LegendsList.RuinAt(Rec(1, 5500, LegendKind.Ruin, owner, tile: ruin.Tile.tileId)) == ruin, "no ruin button for a record whose tile holds a destroyed settlement of its people");
                    Expect(LegendsList.RuinAt(Rec(1, 5500, LegendKind.Ruin, owner + 1000, tile: ruin.Tile.tileId)) == null, "a ruin button for another people's ruin on the same tile");
                }
                Expect(LegendsList.RuinAt(Rec(1, 5500, LegendKind.Ruin, tile: ruin.Tile.tileId)) == null, "a ruin button for a record that names no people");
                Expect(LegendsList.RuinAt(Rec(1, 5500, LegendKind.Fall, ruin.Faction?.loadID ?? 1, tile: ruin.Tile.tileId)) == null, "a Fall record is offered a ruin button");
            }
        }

        private static void Wording()
        {
            var forbidden = new Regex(@"\b(can|may|will|eligible|open|route|safe|claim|reclaim)\b", RegexOptions.IgnoreCase);
            foreach (string key in newKeys)
            {
                bool found = key.TryTranslate(out TaggedString text);
                Expect(found && !text.RawText.NullOrEmpty(), $"the key {key} has no text");
                if (found)
                    Expect(!forbidden.IsMatch(text.RawText), $"the key {key} uses a word the truth rule bars: {forbidden.Match(text.RawText).Value}");
            }
            Expect(newKeys.Distinct().Count() == newKeys.Length && newKeys.Where(k => k.StartsWith("LW_Legends_Now_")).Count() == 7, "the enumerated keys are not what the XML adds");
            // The keys the language really holds under the prefix, less the ones that were there before this step: a key added later and not listed fails here.
            var oldKeys = new HashSet<string>
            {
                "LW_Legends_Renown", "LW_Legends_RenownTip", "LW_Legends_None", "LW_Legends_Dead", "LW_Legends_NoDeeds", "LW_Legends_Export", "LW_Legends_ExportTip",
                "LW_Legends_OpenFolder", "LW_Legends_OpenFolderTip", "LW_Legends_ShowFolder", "LW_Legends_ShowFolderTip", "LW_Legends_Section",
            };
            string[] held = LanguageDatabase.activeLanguage.keyedReplacements.Keys.Where(k => k.StartsWith("LW_Legends_") && !oldKeys.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            string[] listed = newKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
            Expect(held.SequenceEqual(listed), "the LW_Legends_ keys of the language and the enumerated list differ: " + string.Join(", ", held.Except(listed).Concat(listed.Except(held))));
            Expect("LW_Legends_OpenFolder".TryTranslate(out _) && forbidden.IsMatch("Open folder"), "the whole-word test misses the existing Open folder key (it is outside the enumerated keys by design)");
        }

        /// <summary>The window opens on the colony with the switch, mode and filters at their defaults; a page switch keeps them (the faction link and the way back), and another save starts over.</summary>
        private static void Reopen()
        {
            void Set()
            {
                Page_Legends.pane = Page_Legends.LegendsPane.World;
                Page_Legends.mode = LegendMode.Wars;
                Page_Legends.chips = LegendChip.Wars | LegendChip.Rulers;
                Page_Legends.factionFilter = 1234;
                Page_Legends.majorOnly = Page_Legends.nowOpen = true;
                Page_Legends.years = new IntRange(5500, 5510);
            }
            bool Default() => Page_Legends.pane == Page_Legends.LegendsPane.Colony && Page_Legends.mode == LegendMode.Timeline && Page_Legends.chips == LegendChip.None
                && Page_Legends.factionFilter == -1 && !Page_Legends.majorOnly && !Page_Legends.nowOpen && Page_Legends.years == null;
            var page = new Page_Legends();
            Set();
            page.OnWindowOpen();
            Expect(Default(), "OnWindowOpen leaves the switch, mode or filters set");
            Set();
            page.OnOpen();
            Expect(Page_Legends.pane == Page_Legends.LegendsPane.World && Page_Legends.mode == LegendMode.Wars && Page_Legends.factionFilter == 1234, "a page switch (OnOpen) clears the browse");
            Expect(page.CurrentFilter().Chips == LegendChip.None, "a chip set in the Timeline filters Wars mode");
            Page_Legends.mode = LegendMode.Timeline;
            Expect(page.CurrentFilter().Chips == (LegendChip.Wars | LegendChip.Rulers), "the Timeline ignores its chips");
            Set();
            Expect(!page.ResetFor(LivingWorldComponent.Instance) && Page_Legends.factionFilter == 1234, "the same component resets the page");
            Expect(page.ResetFor(new object()) && Default(), "another component does not reset the page");
        }

        /// <summary>What the view shows of the world's own records, every mode: equal after the save and reload.</summary>
        private static string WorldSignature()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var view = new LegendView();
            // Without the records LegendChecks adds and takes out again, so the order of the two registrations does not matter.
            view.Sync(comp.legends.Where(r => r.place != "Testford").ToList(), comp.nextLegendId);
            var sb = new StringBuilder();
            foreach (LegendMode mode in Enum.GetValues(typeof(LegendMode)))
                foreach (LegendRow row in view.Build(mode, LegendFilter.None))
                    sb.Append(mode).Append(row.IsHeader ? "#" : "|").Append(row.indent).Append(' ').Append(row.IsHeader ? row.label : row.text).Append('\n');
            return sb.ToString();
        }

        private static void AfterReload()
        {
            if (before == null) { Skip("save and reload: nothing captured before the save"); return; }
            string after = WorldSignature();
            string[] a = before.Split('\n'), b = after.Split('\n');
            int i = 0;
            while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
            Expect(after == before, $"the view's rows changed over the save and reload (row {i}: [{(i < a.Length ? a[i] : "-")}] became [{(i < b.Length ? b[i] : "-")}])");
            if (after == before) Log.Message($"[LivingWorld:test] legend view: round trip ok ({after.Count(c => c == '\n')} rows)");
        }

        private static IEnumerable<string> LongHistory()
        {
            var bad = new List<string>();
            void Fail(string message) => bad.Add("legend view: " + message);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            IReadOnlyList<LegendRecord> list = comp.legends;
            if (list.Count == 0) { Fail("no legend records in the long history"); return bad; }
            var view = new LegendView(id => FactionNews.IsLive(comp, comp.FactionById(id)));
            var watch = Stopwatch.StartNew();
            view.Sync(list, comp.nextLegendId);
            var built = new Dictionary<LegendMode, IReadOnlyList<LegendRow>>();
            foreach (LegendMode mode in Enum.GetValues(typeof(LegendMode))) built[mode] = view.Build(mode, LegendFilter.None);
            long ms = watch.ElapsedMilliseconds;
            Log.Message($"[LivingWorld:test] legend-view built {built.Values.Sum(r => r.Count)} rows in {ms} ms");
            if (ms > FailMs) Fail($"building the view of {list.Count} records took {ms} ms (fails above {FailMs} ms)");

            // Peoples: grouped by factionA of the Peoples-kind records; every such faction has a header with at least one row, and a Fall is under its faction.
            var peoples = built[LegendMode.Peoples];
            var counts = new Dictionary<string, int>();
            string header = null;
            foreach (LegendRow row in peoples)
            {
                if (row.IsHeader) { header = row.key; counts[header] = 0; continue; }
                if (header == null) { Fail("a Peoples row has no header above it"); break; }
                counts[header]++;
                if (row.record.kind == LegendKind.Fall && header != "p" + row.record.factionA) Fail($"the Fall of faction {row.record.factionA} sits under {header}");
            }
            foreach (int id in list.Where(r => LegendView.Placed(LegendMode.Peoples, r.kind) && r.factionA >= 0).Select(r => r.factionA).Distinct())
                if (!counts.TryGetValue("p" + id, out int n) || n < 1) Fail($"faction {id} has Peoples records and no header with a row");
            foreach (LegendRow row in peoples.Where(r => r.IsHeader))
                if (row.count != counts[row.key]) Fail($"header {row.key} says {row.count} rows and has {counts[row.key]}");

            // The words of a war's detail and a fall's cause in the panel are the record's own (RenderDetail): every one of the long history, and each cause once.
            foreach (LegendRecord r in list.Where(r => r.kind is LegendKind.War or LegendKind.Fall))
            {
                string text = LegendRecords.Render(r).StripTags(), detail = (r.kind == LegendKind.War ? LegendNow.WarDetail(r) : LegendNow.FallCause(r)).StripTags();
                if (!text.Contains(detail)) Fail($"record {r.id} ({r.kind}): the panel's detail [{detail}] is not in its text [{text}]");
            }
            foreach (string cause in Enum.GetNames(typeof(FallCause)))
            {
                var fall = Rec(1, 5500, LegendKind.Fall, 1, 2, "A", "B", detail: cause);
                if (!LegendRecords.Render(fall).StripTags().Contains(LegendNow.FallCause(fall).StripTags())) Fail($"the fall cause {cause} differs between the panel and the record's text");
            }
            int[] eraYears = built[LegendMode.Ages].Where(r => !r.IsHeader && r.record.kind == LegendKind.Era).Select(r => r.record.year).ToArray();
            if (eraYears.Length < 2) Skip($"era order ({eraYears.Length} Era records in the long history; the synthetic two-era case covers the logic)");
            for (int i = 1; i < eraYears.Length; i++)
                if (eraYears[i] <= eraYears[i - 1]) Fail($"era years do not increase strictly: {eraYears[i - 1]}, {eraYears[i]}");
            if (built[LegendMode.Wars].Any(r => !r.IsHeader && r.record.kind != LegendKind.War)) Fail("Wars lists a record that is not a war");
            if (built[LegendMode.Wars].Count != list.Count(r => r.kind == LegendKind.War)) Fail("Wars does not list every war record");
            int causeless = built[LegendMode.Places].Count(r => !r.IsHeader && r.record.causeId == -1 && r.record.kind is LegendKind.Fall or LegendKind.Ruin);
            Log.Message($"[LivingWorld:test] legend view: {list.Count} records, {eraYears.Length} eras, {built[LegendMode.Wars].Count} wars, {counts.Count} peoples, {causeless} Fall/Ruin rows without a cause");
            if (causeless == 0) Fail("no Fall or Ruin row is without a cause (every one has none today: the count must be above zero)");
            foreach (var kv in built)
                for (int i = 0; i < kv.Value.Count; i++)
                    if (kv.Value[i].indent > 0 && (i == 0 || !(kv.Value[i - 1].IsHeader || kv.Value[i - 1].indent > 0 || kv.Value[i - 1].record.kind == LegendKind.Era)))
                        Fail($"{kv.Key} row {i} is indented under nothing");
            Log.Message($"[LivingWorld:test] legend view: long-history cases checked, {bad.Count} problems");
            return bad;
        }
    }
}
