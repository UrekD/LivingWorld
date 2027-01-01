using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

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
        /// <summary>Every injected fault the plan reaches: three in CulledAndGapped, one in Perf, four in NowState (which a world without a live faction, town and second faction cannot reach: a problem in deephistory) and five in FollowupDetails (wrong kind, wrong faction, future, absent and ambiguous cause).</summary>
        private const int ExpectedFaults = 13;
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
            "LW_Legends_Mode_Ages", "LW_Legends_Filters", "LW_Legends_Filter_Show", "LW_Legends_Filter_Eras", "LW_Legends_Filter_Peoples", "LW_Legends_Filter_Wars", "LW_Legends_Filter_Places", "LW_Legends_Filter_Rulers",
            "LW_Legends_Filter_Faction", "LW_Legends_Filter_AnyFaction", "LW_Legends_Filter_Fallen", "LW_Legends_Filter_Years", "LW_Legends_Filter_Major", "LW_Legends_MajorTip", "LW_Legends_Empty",
            "LW_Legends_Ages_Empty", "LW_Legends_Ages_Until", "LW_Legends_Ages_DarkAge", "LW_Legends_Peoples_Header", "LW_Legends_Peoples_HeaderFell",
            "LW_Legends_Peoples_Unattributed", "LW_Legends_House_Until", "LW_Legends_LinkTip", "LW_Legends_ShowRuin", "LW_Legends_ShowRuinTip", "LW_Legends_Now_Heading",
            "LW_Legends_Now_War", "LW_Legends_Now_Held", "LW_Legends_Now_HeldFell", "LW_Legends_Now_Site", "LW_Legends_Now_SiteLeft", "LW_Legends_Now_Grudge", "LW_Legends_Now_GrudgeSee",
        };

        internal static void Register()
        {
            if (AutoTest.Plan == "deephistory")
            {
                AutoTest.OnBegin.Add(Run);
                AutoTest.BeforeSave.Insert(0, StagePending); // first, so the staged episode stands in both world signatures
                AutoTest.BeforeSave.Add(() => before = WorldSignature());
                AutoTest.AfterReload.Add(AfterReload);
                AutoTest.AfterReload.Add(ConsumePending); // last, so the consumed episode never reaches a signature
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
                ColonyDeedLines();
                SliderDrag();
                Links(comp);
                FollowupDetails();
                DynastyNames();
                // v0.4 fix round 1, lane C (findings 07, 10, 11, 12, 13, 30): each case is wrapped so one throwing fixture cannot hide the rest.
                foreach ((string name, Action step) in new (string, Action)[]
                         {
                             ("two changes", TwoChangesBeforeDailyStep), ("detail sync", DetailSyncGuards), ("signatures", SignaturesKept),
                             ("legacy lines", LegacyLines), ("stale state", StaleStateLookup), ("visit gates", VisitContextGates),
                         })
                {
                    try { step(); }
                    catch (Exception e) { problems.Add($"legend view: {name} threw {e.GetType().Name}: {e.Message}"); }
                }
                Wording();
                Reopen();
            }
            catch (Exception e)
            {
                problems.Add("legend view: a case threw " + e);
            }
        }

        private static LegendRecord Rec(int id, int year, LegendKind kind, int a = -1, int b = -1, string nameA = null, string nameB = null, string place = null,
            string detail = null, int weight = -1, int cause = -1, int tile = -1, int day = 0, string outgoingRuler = null, string incomingRuler = null) => new LegendRecord
        {
            id = id, year = year, day = (byte)day, kind = kind, factionA = a, factionB = b, nameA = nameA, nameB = nameB, place = place, detail = detail, causeId = cause, tile = tile,
            weight = weight >= 0 ? weight : LegendRecords.WeightOf(kind), outgoingRuler = outgoingRuler, incomingRuler = incomingRuler,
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
            ruin.detail = nameof(FallCause.Silent);
            input.siteDistance = r => r.id == 3 ? 1.2f : -1f;
            Expect(LegendNow.Lines(records, input).Contains("Ashford fell silent in 5521. Its ruins lie 1 tile from Testcolony."), "a silent town one tile away has the wrong distance");
            (ruin.factionA, ruin.factionB, ruin.nameB, ruin.detail) = (Faction.OfPlayer.loadID, -1, null, nameof(FallCause.Abandoned));
            string left = LegendNow.Lines(records, input).FirstOrDefault(l => l.StartsWith("Ashford") && l.Contains("the site is")) ?? "";
            Expect(left == "Ashford, your home, was abandoned in year 5521; the site is 1 tile from Testcolony.", "a home that was left reads: " + left);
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

        private static void ColonyDeedLines()
        {
            // The colony and eight participants each have the same 200 deeds, below the places section.
            const float start = 180f, stride = 34f + 200 * 18f + 4f;
            foreach (float top in new[] { 0f, start, start + 80 * 18f, start + 4 * stride + 123.5f, start + 8 * stride + 3599f })
            {
                float bottom = top + 360f;
                for (int row = 0; row < 9; row++)
                {
                    float y = start + row * stride;
                    var (first, end) = Page_Legends.VisibleDeeds(y, 200, top, bottom);
                    var visible = Enumerable.Range(0, 200).Where(i => y + i * 18f < bottom && y + (i + 1) * 18f > top);
                    Expect(Enumerable.Range(first, end - first).SequenceEqual(visible), $"colony deed lines at {top}, row {row}: {first}..{end}");
                }
            }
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
            Expect(newKeys.Distinct().Count() == newKeys.Length && newKeys.Where(k => k.StartsWith("LW_Legends_Now_")).Count() == 8, "the enumerated keys are not what the XML adds");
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

        // ---- A1 (specs/followups.md A01/A02): restoration detail and dynasty names ----

        private static int stagedId = -1, stagedNextLegendId = -1;
        private static string stagedOut, stagedIn;
        private static (int rulerThingId, int lastLeaderThingId, string lastLeaderName, int houseLeaderId, string house, int houseGenerations, bool pendingNewHouse,
            string pendingOldHouse, int pendingOldGenerations, string pendingOutgoing, string pendingIncoming, RulerGoalKind goal, int goalSince) savedFs;

        /// <summary>
        /// A01: the fall a restored Rise names by its cause id alone. Same-name and same-year Falls decoy, one is filtered out of the rows yet still backs the text; the
        /// expansion shows in both modes, one detail at a time, on fresh rows that measure taller; folds, links, counts and the duplicate-to-unique transition hold.
        /// </summary>
        private static void FollowupDetails()
        {
            var list = new List<LegendRecord>
            {
                Rec(1, 5500, LegendKind.Rise, 10, 20, "Reborn Realm", "Old Realm", detail: "restored", cause: 2),
                Rec(2, 5498, LegendKind.Fall, 20, 10, "Old Realm", "Usurpers", detail: "Razed", day: 41),
                Rec(3, 5498, LegendKind.Fall, 21, 10, "Old Realm", "Usurpers", detail: "Razed"), // same name and year, another people: a decoy
                Rec(4, 5499, LegendKind.Rise, 11, 20, "Reborn Again", "Old Realm", detail: "restored", cause: 2),
                Rec(5, 5505, LegendKind.Fall, 20, 10, "Old Realm", "Later Rebels", detail: "Conquered"),
                Rec(6, 5500, LegendKind.Rise, 10, 20, "Wrong Cause", "Old Realm", detail: "restored", cause: 16), // v0.4 item 24: the people (10/20) and the year (5500) are the match's; only the cause's kind deviates (a Rise, not the Fall)
                Rec(7, 5485, LegendKind.Rise, 13, 22, "Wrong People", "Old Realm", detail: "restored", cause: 2), // the Fall is of 20, the Rise of 22: wrong faction
                Rec(8, 5486, LegendKind.Rise, 14, 20, "Culled Cause", "Old Realm", detail: "restored", cause: 99), // the cause is absent from the list
                Rec(9, 5490, LegendKind.Fall, 20, 10, "Old Realm", "Quiet Reckoning", detail: "Razed", day: 0),
                Rec(10, 5491, LegendKind.Rise, 15, 20, "First Day", "Old Realm", detail: "restored", cause: 9),
                Rec(11, 5480, LegendKind.Dynasty, 10, nameA: "Reborn Realm", detail: "Vane", outgoingRuler: "Reginald Vane", incomingRuler: "Edmund Haleworth"),
                Rec(12, 5470, LegendKind.Dynasty, 10, nameA: "Old Realm", detail: "Ealding", outgoingRuler: "Cwenburg"),
                Rec(13, 5460, LegendKind.Dynasty, 10, nameA: "Old Realm", detail: "Haleworth", incomingRuler: "Aelnoth"),
                Rec(14, 5450, LegendKind.Dynasty, 10, nameA: "Old Realm", detail: "None", outgoingRuler: "?", incomingRuler: "  "),
                Rec(15, 5480, LegendKind.Rise, 16, 20, "Too Late", "Old Realm", detail: "restored", cause: 2), // the Fall is newer than the Rise: future
                // v0.4 item 24: the wrong-kind control's cause - the same people (factionA 20) and the same year (5498, older
                // than the 5500 Rise) as the match's Fall cause (Rec 2), a Rise instead: the control deviates in kind alone.
                Rec(16, 5498, LegendKind.Rise, 20, 10, "Old Realm", "Usurpers"),
            };
            var view = new LegendView();
            view.Sync(list, 1);
            LegendRecord rise = list[0], fall = list[1];
            string detail = view.DetailFor(rise);
            Expect(detail != null && detail.Contains("Day 42") && detail.Contains(view.TextOf(fall)), $"the exact cause does not expand with its dated text: [{detail}]");
            Expect(view.DetailFor(list[3]) != null, "a second Rise on the same Fall has no detail");
            Expect(view.DetailFor(list[9]) != null && view.DetailFor(list[9]).Contains("Day 1"), "a day of year 0 does not expand as day 1");
            // v0.4 item 24: each control counts as fired only when its rejection actually observed — an unconditional
            // increment let a control that never fire still count toward ExpectedFaults.
            bool wrongKind = view.DetailFor(list[5]) == null;
            Expect(wrongKind, "a cause that is not a Fall backs its text");
            if (wrongKind) fired++;
            bool wrongPeople = view.DetailFor(list[6]) == null;
            Expect(wrongPeople, "a Fall of another people backs its text");
            if (wrongPeople) fired++;
            bool absentCause = view.DetailFor(list[7]) == null;
            Expect(absentCause, "an absent cause backs its text");
            if (absentCause) fired++;
            bool futureFall = view.DetailFor(list[14]) == null;
            Expect(futureFall, "a Fall newer than the Rise backs its text");
            if (futureFall) fired++;
            int pairs = list.Count(r => r.kind == LegendKind.Rise && r.detail == "restored" && view.DetailFor(r) != null);
            Expect(pairs == 3, $"{pairs} linked pairs, the plan says 3");
            // One of the same-name Falls is filtered out of the rows, yet the index was built before the filter: the text stays.
            IReadOnlyList<LegendRow> filtered = view.Build(LegendMode.Timeline, LegendFilter.None with { YearMin = 5499 });
            Expect(!EntryIds(filtered).Contains(fall.id) && EntryIds(filtered).Contains(rise.id), "the year filter does not drop the decoy Fall while keeping the Rise");
            Expect(view.DetailFor(rise) == detail, "a Fall filtered out of the rows stops backing the Rise's text");
            // The dynasty detail: both names, one name, none.
            Expect(view.DetailFor(list[10])?.Contains("Outgoing Reginald Vane") == true && view.DetailFor(list[10]).Contains("Incoming Edmund Haleworth"),
                $"the two-name dynasty detail is wrong: [{view.DetailFor(list[10])}]");
            string oneOut = view.DetailFor(list[11]);
            Expect(oneOut != null && oneOut.Contains("Outgoing Cwenburg") && !oneOut.Contains("Incoming"), $"the outgoing-only detail is wrong: [{oneOut}]");
            string oneIn = view.DetailFor(list[12]);
            Expect(oneIn != null && oneIn.Contains("Incoming Aelnoth") && !oneIn.Contains("Outgoing"), $"the incoming-only detail is wrong: [{oneIn}]");
            Expect(view.DetailFor(list[13]) == null, "a dynasty with no known name carries a detail");
            // Both modes append the open detail; one detail at a time; fresh rows; the open row measures taller.
            Expect(!view.Build(LegendMode.Peoples, LegendFilter.None).First(r => r.record?.id == rise.id).text.Contains("Day 42"), "a closed detail shows in Peoples");
            view.ToggleDetail(rise.id);
            Expect(view.DetailOpen(rise.id), "ToggleDetail does not open");
            string timelineText = view.Build(LegendMode.Timeline, LegendFilter.None).First(r => r.record?.id == rise.id).text;
            string peoplesText = view.Build(LegendMode.Peoples, LegendFilter.None).First(r => r.record?.id == rise.id).text;
            Expect(timelineText.Contains("Day 42") && peoplesText.Contains("Day 42"), "the open detail is not appended in both modes");
            view.ToggleDetail(list[3].id);
            Expect(!view.DetailOpen(rise.id) && view.DetailOpen(list[3].id), "two details stay open at once");
            Expect(!view.Build(LegendMode.Timeline, LegendFilter.None).First(r => r.record?.id == rise.id).text.Contains("Day 42"), "the closed detail still shows");
            view.ToggleDetail(list[3].id);
            Expect(!view.DetailOpen(list[3].id), "ToggleDetail does not close");
            var layout = new LegendsList();
            Func<string, float, float> calc = (text, width) => 18f * (1 + text.Length / Math.Max(1f, width / 6f));
            IReadOnlyList<LegendRow> closedRows = view.Build(LegendMode.Timeline, LegendFilter.None);
            layout.Measure(closedRows, 400f, calc);
            var heights = (Dictionary<(int id, int indent, string text), float>)AccessTools.Field(typeof(LegendsList), "heights").GetValue(layout);
            float closedHeight = heights[(rise.id, 0, closedRows.First(r => r.record?.id == rise.id).text)];
            view.ToggleDetail(rise.id);
            IReadOnlyList<LegendRow> openRows = view.Build(LegendMode.Timeline, LegendFilter.None);
            Expect(!ReferenceEquals(closedRows, openRows), "the toggle reuses the closed rows");
            string openText = openRows.First(r => r.record?.id == rise.id).text;
            Expect(openText.Contains("Day 42"), "the opened row does not carry the detail");
            layout.Measure(openRows, 400f, calc);
            Expect(heights[(rise.id, 0, openText)] > closedHeight, "the opened row does not measure taller than the closed one");
            // Folds, counts and links survive the detail.
            var peoples = view.Build(LegendMode.Peoples, LegendFilter.None);
            bool countsOk = true;
            for (int i = 0; i < peoples.Count; i++)
            {
                if (!peoples[i].IsHeader) continue;
                int n = 0;
                for (int j = i + 1; j < peoples.Count && !peoples[j].IsHeader; j++) n++;
                if (peoples[i].count != n) countsOk = false;
            }
            Expect(countsOk, "a Peoples header counts other rows than it holds");
            view.ToggleCollapsed("p10");
            IReadOnlyList<LegendRow> folded = view.Build(LegendMode.Peoples, LegendFilter.None);
            Expect(!folded.Any(r => !r.IsHeader && list[r.record.id - 1].factionA == 10), "a folded header still shows its rows");
            Expect(folded.Count(r => r.IsHeader) == peoples.Count(r => r.IsHeader), "folding changes the header count");
            view.ToggleCollapsed("p10");
            Expect(EntryIds(view.Build(LegendMode.Peoples, LegendFilter.None)).Count() == EntryIds(peoples).Count(), "unfolding does not bring the rows back");
            var linked = new LegendView(id => id == 10);
            linked.Sync(list, 1);
            Expect(linked.LinkFor(linked.Build(LegendMode.Timeline, LegendFilter.None).First(r => r.record?.id == rise.id)) == 10, "the record's faction link is lost");
            linked.ToggleDetail(rise.id);
            Expect(linked.LinkFor(linked.Build(LegendMode.Timeline, LegendFilter.None).First(r => r.record?.id == rise.id)) == 10, "the detail loses the record's faction link");
            // Astra 09: the text cache keys by the record, so a removed duplicate cannot supply the survivor's text.
            var dup = new List<LegendRecord> { Rec(7, 5500, LegendKind.War, 1, 2, "A-one", "B"), Rec(7, 5501, LegendKind.War, 3, 4, "A-two", "D") };
            var v2 = new LegendView();
            v2.Sync(dup, 1);
            string textA = v2.TextOf(dup[0]);
            dup.RemoveAt(0);
            v2.Sync(dup, 1);
            string textB = v2.TextOf(dup[0]);
            Expect(!textA.Equals(textB) && textB.Contains("A-two"), $"a removed duplicate still supplies the survivor's text: [{textB}]");
            // An ambiguous cause matches nothing.
            var amb = new List<LegendRecord>
            {
                Rec(2, 5498, LegendKind.Fall, 20, 10, "X", "Y", detail: "Razed"), Rec(2, 5497, LegendKind.Fall, 20, 10, "X", "Y", detail: "Razed"),
                Rec(1, 5500, LegendKind.Rise, 10, 20, "R", "Old Realm", detail: "restored", cause: 2),
            };
            var v3 = new LegendView();
            v3.Sync(amb, 1);
            Expect(v3.DetailFor(amb[2]) == null, "an ambiguous cause id matched");
            fired++;
            // The open id clears when the record leaves the list.
            view.Sync(list, 1);
            view.ToggleDetail(rise.id);
            var shrunk = list.Where(r => r.id != rise.id).ToList();
            view.Sync(shrunk, 1);
            Expect(!view.DetailOpen(rise.id), "the open id survives the record leaving the list");
        }

        /// <summary>
        /// A02: the dynasty pair is captured when the day's last ruler is the predecessor and consumed onto the record by FactionDay. Forced succession with knownBefore
        /// bypasses the 65% rename; the save and reload carry the pending episode (StagePending/ConsumePending); no record comes from Succeed, none is retained twice.
        /// </summary>
        private static void DynastyNames()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int legends = comp.legends.Count;
            Pawn heir = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            heir.Name = new NameTriple("Edmund", "Edmund", "Haleworth");
            Pawn third = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            third.Name = new NameTriple("Aelnoth", "Aelnoth", "Cwenburg");
            var fs = new FactionState { house = "Ealding", houseGenerations = 3, houseLeaderId = 101, lastLeaderThingId = 101, lastLeaderName = "Reginald Vane" };
            Rulers.Succeed(fs, heir, succession: true, knownBefore: true);
            Expect(fs.pendingNewHouse && fs.pendingOutgoing == "Reginald Vane" && fs.pendingIncoming == "Edmund Haleworth" && fs.house == "Haleworth" && fs.pendingOldHouse == "Ealding",
                $"the succession does not capture the pair: out [{fs.pendingOutgoing}] in [{fs.pendingIncoming}]");
            Expect(comp.legends.Count == legends, "Succeed adds a legend record");
            var same = new FactionState { house = "Haleworth", houseGenerations = 2, houseLeaderId = 101, lastLeaderThingId = 101, lastLeaderName = "Edmund Haleworth" };
            Rulers.Succeed(same, heir, succession: true, knownBefore: true);
            Expect(same.houseGenerations == 3 && !same.pendingNewHouse && same.pendingOutgoing == null, "a same-house successor raises a pending episode");
            var mismatch = new FactionState { house = "Ealding", houseLeaderId = 101, lastLeaderThingId = 102, lastLeaderName = "Someone Else" };
            Rulers.Succeed(mismatch, heir, succession: true, knownBefore: true);
            Expect(mismatch.pendingNewHouse && mismatch.pendingOutgoing == null && mismatch.pendingIncoming == null, "a skipped predecessor is named");
            fs.lastLeaderThingId = heir.thingIDNumber;
            fs.lastLeaderName = heir.Name.ToStringFull;
            Rulers.Succeed(fs, third, succession: true, knownBefore: true);
            Expect(fs.pendingOutgoing == "Edmund Haleworth" && fs.pendingIncoming == "Aelnoth Cwenburg" && fs.house == "Cwenburg",
                $"the pair is not replaced on the next succession: out [{fs.pendingOutgoing}] in [{fs.pendingIncoming}]");
            var unnamed = new FactionState { house = "Ealding", houseLeaderId = 101, lastLeaderThingId = 101 };
            Rulers.Succeed(unnamed, heir, succession: true, knownBefore: true);
            Expect(unnamed.pendingOutgoing == null && unnamed.pendingIncoming == "Edmund Haleworth", "an unnamed predecessor invents a name");
            var placeholder = new FactionState { house = "Ealding", houseLeaderId = 101, lastLeaderThingId = 101, lastLeaderName = "?" };
            Rulers.Succeed(placeholder, heir, succession: true, knownBefore: true);
            Expect(placeholder.pendingOutgoing == null, "a placeholder name is kept");
            string long200 = new string('x', 200), surrogate = new string('x', 127) + Char.ConvertFromUtf32(0x1F600);
            Expect(LegendRecords.SnapName(long200).Length == 128 && LegendRecords.SnapName(new string('x', 128)).Length == 128
                && LegendRecords.SnapName(null) == null && LegendRecords.SnapName("?") == null && LegendRecords.SnapName(surrogate).Length == 127,
                "SnapName does not cap, reject or cut a surrogate pair");
            // The pair rides the record (strings only: no pawn is retained) and the fixture leaves nothing behind.
            LegendRecord rec = LegendRecords.AddRulers(comp, LegendKind.Dynasty, outgoingRuler: "Reginald Vane", incomingRuler: "Edmund Haleworth");
            Expect(rec != null && rec.kind == LegendKind.Dynasty && rec.outgoingRuler == "Reginald Vane" && rec.incomingRuler == "Edmund Haleworth", "Add does not carry the pair");
            if (rec != null) comp.legends.Remove(rec);
            Expect(comp.legends.Count == legends, "the DynastyNames fixture leaves a record behind");
        }

        /// <summary>Stages a pending dynasty episode on a live faction before the save, so the save and reload carry it (the pending fields have their own keys).</summary>
        private static void StagePending()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.factionStates.FirstOrDefault(s => s != null && s.faction != null && s.faction.leader != null && !s.faction.leader.Dead
                && FactionState.IsSimulated(s.faction) && s.rulerThingId == s.faction.leader.thingIDNumber && !s.pendingNewHouse && s.house != null);
            if (fs == null) { Skip("the pending dynasty episode: no live simulated faction with a ruler in this world"); return; }
            stagedId = fs.faction.loadID;
            stagedNextLegendId = LivingWorldComponent.Instance.nextLegendId;
            stagedOut = "Reginald Vane";
            stagedIn = "Edmund Haleworth";
            savedFs = (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.house, fs.houseGenerations, fs.pendingNewHouse, fs.pendingOldHouse,
                fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming, fs.goal, fs.goalSince);
            fs.houseLeaderId = fs.faction.leader.thingIDNumber; // the day's Succeed takes the same-ruler path: no rename, no second episode
            fs.lastLeaderThingId = fs.faction.leader.thingIDNumber; // no succession entry: only the episode is consumed
            fs.goal = RulerGoalKind.Hold;
            fs.goalSince = SimClock.Now;
            fs.rulerRollTick = SimClock.Now; // AgeStep finds nothing due; the save carries this value and ConsumePending leaves it be (the round trip compares it)
            fs.pendingNewHouse = true;
            fs.pendingOutgoing = stagedOut;
            fs.pendingIncoming = stagedIn;
        }

        /// <summary>Consumes the staged episode through FactionDay after the reload: the record carries the pair, the episode clears, and the world is put back.</summary>
        private static void ConsumePending()
        {
            if (stagedId < 0) { Skip("save and reload: the pending dynasty episode was not staged"); return; }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.factionStates.FirstOrDefault(s => s != null && s.faction?.loadID == stagedId);
            if (fs == null) { problems.Add("legend view: the staged faction is gone after the reload"); stagedId = -1; return; }
            Expect(fs.pendingNewHouse && fs.pendingOutgoing == stagedOut && fs.pendingIncoming == stagedIn, "the staged episode did not survive the save and reload");
            int legends = comp.legends.Count, chronicle = comp.chronicle.entries.Count;
            Rand.PushState(72341);
            try
            {
                Narrative.FactionDay(fs);
            }
            finally
            {
                Rand.PopState();
            }
            LegendRecord rec = comp.legends.Count > legends ? comp.legends[comp.legends.Count - 1] : null;
            Expect(rec != null && rec.kind == LegendKind.Dynasty && rec.factionA == stagedId && rec.detail == fs.house
                && rec.outgoingRuler == stagedOut && rec.incomingRuler == stagedIn, "FactionDay did not consume the episode onto a Dynasty record");
            Expect(!fs.pendingNewHouse && fs.pendingOutgoing == null && fs.pendingIncoming == null, "the episode is not cleared after consumption");
            if (rec != null) comp.legends.Remove(rec);
            while (comp.chronicle.entries.Count > chronicle) comp.chronicle.entries.RemoveAt(comp.chronicle.entries.Count - 1);
            (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.house, fs.houseGenerations, fs.pendingNewHouse, fs.pendingOldHouse,
                fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming, fs.goal, fs.goalSince) = savedFs;
            // The episode's record is gone again, so the id it took goes back too (the legends round trip compares the counter).
            if (stagedNextLegendId >= 0) LivingWorldComponent.Instance.nextLegendId = stagedNextLegendId;
            stagedId = -1;
            stagedNextLegendId = -1;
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
                Page_Legends.majorOnly = Page_Legends.nowOpen = Page_Legends.filtersOpen = true;
                Page_Legends.years = new IntRange(5500, 5510);
            }
            bool Default() => Page_Legends.pane == Page_Legends.LegendsPane.Colony && Page_Legends.mode == LegendMode.Timeline && Page_Legends.chips == LegendChip.None
                && Page_Legends.factionFilter == -1 && !Page_Legends.majorOnly && !Page_Legends.nowOpen && !Page_Legends.filtersOpen && Page_Legends.years == null;
            var page = new Page_Legends();
            Set();
            page.OnWindowOpen();
            Expect(Default(), "OnWindowOpen leaves the switch, mode or filters set");
            Set();
            page.OnOpen();
            Expect(Page_Legends.pane == Page_Legends.LegendsPane.World && Page_Legends.mode == LegendMode.Wars && Page_Legends.factionFilter == 1234 && Page_Legends.filtersOpen, "a page switch (OnOpen) clears the browse");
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

        // ---- v0.4 fix round 1, lane C: findings 07, 10, 11, 12, 13, 30 -------------------------------------------------

        /// <summary>
        /// 11: two house changes before one daily step. The second change replaces the pending house, and when it cannot confirm its own
        /// predecessor it must start a clean episode: the first pair of names never rides the later dynasty.
        /// </summary>
        private static void TwoChangesBeforeDailyStep()
        {
            Pawn heir = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            heir.Name = new NameTriple("Edmund", "Edmund", "Haleworth");
            Pawn third = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            third.Name = new NameTriple("Aelnoth", "Aelnoth", "Cwenburg");
            var fs = new FactionState { house = "Ealding", houseGenerations = 3, houseLeaderId = 101, lastLeaderThingId = 101, lastLeaderName = "Reginald Vane" };
            Rulers.Succeed(fs, heir, succession: true, knownBefore: true); // the first change: the day's last ruler is the predecessor, the pair is captured
            Expect(fs.pendingNewHouse && fs.pendingOutgoing == "Reginald Vane" && fs.pendingIncoming == "Edmund Haleworth",
                $"the first change does not capture the pair: out [{fs.pendingOutgoing}] in [{fs.pendingIncoming}]");
            // The daily step has not run: the second change sees a predecessor it cannot confirm (lastLeaderThingId still points further back).
            Rulers.Succeed(fs, third, succession: true, knownBefore: true);
            Expect(fs.pendingNewHouse && fs.pendingOldHouse == "Haleworth" && fs.house == "Cwenburg",
                $"the second change does not replace the pending house: old [{fs.pendingOldHouse}] now [{fs.house}]");
            Expect(fs.pendingOutgoing == null && fs.pendingIncoming == null,
                $"the first episode's pair survives the second house change: out [{fs.pendingOutgoing}] in [{fs.pendingIncoming}]");
        }

        /// <summary>
        /// 13: sync invalidates before it validates (the new list, not the previous cause index), an open id held by two records expands
        /// neither, and a sync clears the open id once its evidence is gone.
        /// </summary>
        private static void DetailSyncGuards()
        {
            // Two records share an id: the open id must not expand both, and the next sync must clear it.
            var shared = new List<LegendRecord>
            {
                Rec(5, 5500, LegendKind.Dynasty, 10, nameA: "One", detail: "Vane", outgoingRuler: "A", incomingRuler: "B"),
                Rec(5, 5499, LegendKind.Dynasty, 11, nameA: "Two", detail: "Hale", outgoingRuler: "C", incomingRuler: "D"),
            };
            var view = new LegendView();
            view.Sync(shared, 1);
            view.ToggleDetail(5);
            int expanded = view.Build(LegendMode.Timeline, LegendFilter.None).Count(r => !r.IsHeader && r.text.Contains("Outgoing"));
            Expect(expanded == 0, $"both records of a shared id expand the open detail ({expanded} rows)");
            view.Sync(shared, 2); // the same list, a moved stamp: the ambiguous open id must clear
            Expect(!view.DetailOpen(5), "the open id survives a sync over two parents sharing it");
            // Validation reads the new list: a record duplicated under the open record's cause id is evidence loss even though the open record stands.
            var list = new List<LegendRecord>
            {
                Rec(1, 5500, LegendKind.Rise, 10, 20, "R", "Old Realm", detail: "restored", cause: 2),
                Rec(2, 5498, LegendKind.Fall, 20, 10, "Old Realm", "Usurpers", detail: "Razed"),
            };
            var v2 = new LegendView();
            v2.Sync(list, 1);
            v2.ToggleDetail(1);
            Expect(v2.DetailOpen(1), "the precondition: the open detail stands");
            v2.Build(LegendMode.Timeline, LegendFilter.None); // cache the derived index while the cause is still unique
            list.Add(Rec(2, 5497, LegendKind.Fall, 21, 10, "Other Realm", "Rebels", detail: "Razed")); // a second record under the cause id
            v2.Sync(list, 2);
            Expect(!v2.DetailOpen(1), "the open detail survived a sync that duplicated its cause");
        }

        /// <summary>
        /// 30: the public CLR signatures of v0.3.1 still exist (previously compiled callers bind them); the inputs v0.4 added ride
        /// separate helpers, checked by name through reflection so this case compiles against both branches.
        /// </summary>
        private static void SignaturesKept()
        {
            MethodInfo record9 = typeof(ChronicleLog).GetMethod("Record", BindingFlags.Public | BindingFlags.Instance, null,
                new[] { typeof(ChronicleEventDef), typeof(string), typeof(Faction), typeof(Faction), typeof(WorldObject), typeof(PlanetTile?), typeof(bool), typeof(bool), typeof(int) }, null);
            Expect(record9 != null, "the public Record lost its v0.3.1 signature (an optional parameter replaced it)");
            MethodInfo add11 = typeof(LegendRecords).GetMethod("Add", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(LivingWorldComponent), typeof(LegendKind), typeof(Faction), typeof(Faction), typeof(int), typeof(string), typeof(string), typeof(int), typeof(int), typeof(string), typeof(string) }, null);
            Expect(add11 != null, "the public Add lost its v0.3.1 signature (an optional parameter replaced it)");
            MethodInfo dated = Type.GetType("LivingWorld.ChronicleLogRecords", throwOnError: false)
                ?.GetMethod("Record", BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(ChronicleLog), typeof(ChronicleEventDef), typeof(string), typeof(Faction), typeof(Faction), typeof(WorldObject), typeof(PlanetTile?), typeof(bool), typeof(bool), typeof(int), typeof(int?) }, null);
            Expect(dated != null, "the dated-record helper (ticksAbs) is missing");
            MethodInfo rulers = typeof(LegendRecords).GetMethod("AddRulers", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null,
                new[] { typeof(LivingWorldComponent), typeof(LegendKind), typeof(Faction), typeof(Faction), typeof(int), typeof(string), typeof(string), typeof(int), typeof(int), typeof(string), typeof(string), typeof(string), typeof(string) }, null);
            Expect(rulers != null, "the ruler-name record helper is missing");
        }

        /// <summary>
        /// 12: the legacy line ranks the retained completions by (ticksAbs, id) with no window, rejects a pre-birth match by date and
        /// order, and requires a place on the winner: an unnamed earliest completion shows nothing, never a later named town.
        /// </summary>
        private static void LegacyLines()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction child = comp.livingStates.FirstOrDefault(s => s != null && s.faction != null && !s.faction.defeated && FactionState.IsSimulated(s.faction)
                && !comp.chronicle.entries.Any(e => e != null && e.factionA == s.faction.loadID
                    && e.defName is "LW_Rebellion" or "LW_FactionRestored" or "LW_SettlementFounded" or "LW_RuinResettled"))?.faction;
            if (child == null) { Skip("legacy lines: no live faction free of birth and completion records in this world"); return; }
            int now = SimClock.TicksAbs;
            var staged = new List<ChronicleEntry>();
            var stagedLegends = new List<LegendRecord>();
            var stagedStates = new List<FactionState>();
            ChronicleEntry Entry(string place, int ticks, string defName)
            {
                var e = new ChronicleEntry { id = comp.NextId(), ticksAbs = ticks, defName = defName, text = "lane C", factionA = child.loadID, involvesPlayer = true, placeName = place };
                comp.chronicle.entries.Add(e);
                staged.Add(e);
                return e;
            }
            FactionState State() => stagedStates.Count == 0 ? AddState() : stagedStates[0];
            FactionState AddState()
            {
                var fs = new FactionState { factionId = -12345, faction = child, splitDisposition = SplitDisposition.Migrants };
                comp.factionStates.Add(fs);
                stagedStates.Add(fs);
                return fs;
            }
            void Clean()
            {
                foreach (ChronicleEntry e in staged) comp.chronicle.entries.Remove(e);
                foreach (LegendRecord r in stagedLegends) comp.legends.Remove(r);
                foreach (FactionState fs in stagedStates) comp.factionStates.Remove(fs);
                staged.Clear();
                stagedLegends.Clear();
                stagedStates.Clear();
                comp.chronicle.Revision++;
            }
            try
            {
                // (a) no cutoff: a completion far past any 360-day window is the child's example.
                Entry("Oldmere", now - 500 * GenDate.TicksPerDay, "LW_Rebellion");
                Entry("Farstop", now - 60 * GenDate.TicksPerDay, "LW_SettlementFounded");
                string lineA = new Page_Factions().LegacyLine(comp, State());
                Expect(lineA != null && lineA.Contains("Farstop"), $"a completion past 360 days is suppressed: [{lineA}]");
                Clean();
                // (b) a same-tick match ordered before the birth is not the child's: the later valid completion wins.
                Entry("Prebirth", now - 300 * GenDate.TicksPerDay, "LW_SettlementFounded"); // created first: its id precedes the birth's at the same tick
                Entry("Halewick", now - 300 * GenDate.TicksPerDay, "LW_Rebellion");
                Entry("Validstop", now - 300 * GenDate.TicksPerDay + GenDate.TicksPerDay, "LW_SettlementFounded");
                string lineB = new Page_Factions().LegacyLine(comp, State());
                Expect(lineB != null && lineB.Contains("Validstop") && !lineB.Contains("Prebirth"), $"a same-tick pre-birth id won the ranking: [{lineB}]");
                Clean();
                // (c) the winner without a place shows nothing: a later named town is never the example.
                Entry(null, now - 200 * GenDate.TicksPerDay, "LW_Rebellion");
                Entry(null, now - 190 * GenDate.TicksPerDay, "LW_SettlementFounded");
                Entry("Later", now - 180 * GenDate.TicksPerDay, "LW_SettlementFounded");
                string lineC = new Page_Factions().LegacyLine(comp, State());
                Expect(lineC == null, $"an unnamed earliest completion fell back to a later town: [{lineC}]");
                Clean();
                // (d) the Rise-only clock has no cutoff either.
                int riseTicks = now - 400 * GenDate.TicksPerDay;
                var rise = new LegendRecord
                {
                    id = comp.nextLegendId++, kind = LegendKind.Rise, factionA = child.loadID, detail = "split", place = "Risehold",
                    year = GenDate.Year(riseTicks, 0f), day = (byte)Math.Max(0, Math.Min(255, GenDate.DayOfYear(riseTicks, 0f))),
                };
                comp.legends.Add(rise);
                stagedLegends.Add(rise);
                Entry("Latecomer", now, "LW_SettlementFounded");
                string lineD = new Page_Factions().LegacyLine(comp, State());
                Expect(lineD != null && lineD.Contains("Latecomer"), $"a Rise-only completion past 360 days is suppressed: [{lineD}]");
            }
            finally { Clean(); }
        }

        /// <summary>07a: the state lookup by ID rejects a stale faction object (the same loadID on an instance nobody registered).</summary>
        private static void StaleStateLookup()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.livingStates.FirstOrDefault(s => s != null && s.faction != null && !s.faction.defeated && FactionState.IsSimulated(s.faction));
            if (fs == null) { Skip("stale state lookup: no live simulated faction in this world"); return; }
            Faction live = fs.faction;
            Expect(comp.ExistingStateFor(live) == fs, "the live faction lost its state");
            Faction stale;
            Rand.PushState(48123);
            try { stale = new Faction { loadID = live.loadID }; }
            finally { Rand.PopState(); }
            Expect(comp.ExistingStateFor(stale) == null, "the state lookup accepted a stale faction object");
        }

        /// <summary>
        /// 07b/10: the mention's context gates. A context whose faction is not the visitor's own never credits an account (07b: a stale
        /// context after the town changed hands), and the cached account is keyed per visitor, so a second pawn of the same lord is named
        /// itself, not the first (10). One fixture: a visit lord on the home map, a credited return under the context's faction.
        /// </summary>
        private static void VisitContextGates()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            FactionState host = comp.livingStates.FirstOrDefault(s => s != null && s.faction != null && !s.faction.defeated && FactionState.IsSimulated(s.faction)
                && s.settlements.Any(t => t != null && t.Active && t.Settlement != null && t.Settlement.Spawned && t.Settlement.Faction == s.faction));
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != host?.faction && !f.IsPlayer && !f.defeated);
            if (map == null || host?.faction == null || other == null) { Skip("visit gates: no home map, no faction with a spawned town, or no second faction"); return; }
            bool wasFigures = LivingWorldMod.Stored.figures, wasWarDead = LivingWorldMod.Stored.warDead, wasArmed = WarDead.Armed;
            bool wasRecalls = LivingWorldMod.Stored.showVisitorRecalls; // v0.4 X: the recall display gate is off by default; this case reads the mention
            LivingWorldMod.Stored.figures = true;
            LivingWorldMod.Stored.warDead = true;
            WarDead.Armed = true;
            LivingWorldMod.Stored.showVisitorRecalls = true;
            var stagedEntries = new List<ChronicleEntry>();
            var pawns = new List<Pawn>();
            Lord lord = null;
            IncidentContext ctx = null;
            WorldParty party = null;
            bool partyDestroyed = false;
            try
            {
                if (!WarDead.Active) { Skip("visit gates: WarDead is not active at begin (history still running?)"); return; }
                Faction faction = host.faction;
                Settlement town = host.settlements.First(t => t.Active && t.Settlement.Spawned && t.Settlement.Faction == faction).Settlement;
                IntVec3 cell = CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 found) ? found : map.Center;
                party = WorldParty.Launch(LWPartyDefOf.LW_Visitors, faction, town, map.Parent);
                Pawn visitor = FreshVisitor(faction, cell, map, pawns);
                Pawn twin = FreshVisitor(faction, cell, map, pawns);
                Bridge.Scope = new IncidentContext
                {
                    kind = ContextKind.Visit, originId = town.ID, originName = town.Label, factionId = other.loadID,
                    partyId = party.ID, createdTicks = Find.TickManager.TicksGame, mapLabel = map.Parent?.Label,
                };
                lord = LordMaker.MakeNewLord(faction, new LordJob_VisitColony(faction, cell), map, new List<Pawn> { visitor });
                Bridge.Scope = null;
                party.Destroy();
                partyDestroyed = true;
                ctx = Bridge.ContextOf(lord);
                if (ctx == null || ctx.kind != ContextKind.Visit || ctx.partyId < 0) { Skip("visit gates: the visit lord got no context"); return; }
                // The credited account: the colony returned a body to this town, dated within the window, ordered before the visit.
                ChronicleEntry credit = new ChronicleEntry
                {
                    id = ctx.id - 1, ticksAbs = SimClock.TicksAbs - GenDate.TicksPerDay / 2, defName = LWChronicleDefOf.LW_WarDeadReturned.defName,
                    text = "A credited return.", factionA = Faction.OfPlayer.loadID, factionB = other.loadID, worldObjectId = town.ID, involvesPlayer = true,
                };
                comp.chronicle.entries.Add(credit);
                stagedEntries.Add(credit);
                comp.chronicle.Revision++;
                // 07b: the context names another faction than the visitor's own — its account must never be credited.
                string wrong = VisitorStories.ReturnMention(comp, visitor, SimClock.TicksAbs);
                Expect(wrong == null, $"a context of another faction credits its account to this visitor: [{wrong}]");
                // 10: with the context's own faction, the account is credited per visitor: the twin is named itself, not the first pawn.
                ctx.factionId = faction.loadID;
                credit.factionB = faction.loadID;
                comp.chronicle.Revision++;
                string first = VisitorStories.ReturnMention(comp, visitor, SimClock.TicksAbs);
                Expect(first != null && first.Contains(visitor.Name.ToStringShort), $"the first visitor is not named: [{first}]");
                lord.AddPawn(twin); // the vanilla join (ownedPawns + pawn.lord): a bare list add leaves GetLord() null, so the read bails before the per-pawn cache
                Expect(twin.GetLord() == lord && lord.ownedPawns.Contains(twin), "the twin never joined the lord: the visit-gate fixture precondition is broken");
                string second = VisitorStories.ReturnMention(comp, twin, SimClock.TicksAbs);
                Expect(second != null && second.Contains(twin.Name.ToStringShort), $"the second pawn of the lord carries the first pawn's name: [{second}]");
            }
            finally
            {
                try
                {
                    Bridge.Scope = null;
                    if (!partyDestroyed) party?.Destroy();
                    if (ctx != null && lord != null) comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
                    if (lord != null)
                    {
                        if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                        else map.lordManager.lords.Remove(lord);
                    }
                    foreach (Pawn p in pawns)
                    {
                        if (p == null) continue;
                        if (p.Spawned) p.DeSpawn();
                        if (!p.Discarded && !Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Discard);
                    }
                    comp.figures.RemoveAll(f => pawns.Contains(f.pawn));
                    Figures.ResetCache();
                    foreach (ChronicleEntry e in stagedEntries) comp.chronicle.entries.Remove(e);
                    comp.chronicle.Revision++;
                }
                catch (Exception e) { problems.Add("legend view: the visit-gate fixture threw while cleaning up: " + e.Message); }
                LivingWorldMod.Stored.figures = wasFigures;
                LivingWorldMod.Stored.warDead = wasWarDead;
                WarDead.Armed = wasArmed;
                LivingWorldMod.Stored.showVisitorRecalls = wasRecalls; // v0.4 X
            }
        }

        private static Pawn FreshVisitor(Faction f, IntVec3 cell, Map map, List<Pawn> tracked)
        {
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            GenSpawn.Spawn(p, cell, map);
            tracked.Add(p);
            return p;
        }
    }
}
