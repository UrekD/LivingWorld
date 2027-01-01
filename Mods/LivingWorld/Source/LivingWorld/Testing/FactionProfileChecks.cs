using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The faction card and the readable war reasons (specs/faction-card.md). Plan "faction-profile": every case builds a named fixture (a synthetic chronicle, legends and war
    /// records on real factions, swapped in and out of the live component) and asserts its own preconditions; one that cannot be met is a loud SKIP, never a pass. Reads draw no RNG.
    /// </summary>
    internal static class FactionProfileChecks
    {
        private static readonly List<string> problems = new();
        private static int cases, skipped, fixtures;
        private static Dictionary<int, List<string>> beforeSave;
        private static readonly HashSet<string> completed = new();
        private static readonly string[] FixtureNames = { "Origins", "Leaders", "Enemies", "WarList", "LegendRows", "KnownPeople", "Purity", "Orbital", "RemovedFaction", "CauseRegression", "UiFlow" };
        private static bool reloadCompared;
        private const int Id0 = 20000;
        /// <summary>Fewer cases than this means a fixture was skipped or a case did not run.</summary>
        private const int MinimumCases = 120;

        internal static void Register()
        {
            if (AutoTest.Plan != "faction-profile") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(() => beforeSave = Cards());
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(bool ok, string message)
        {
            cases++;
            if (!ok) problems.Add("faction profile: " + message);
        }

        /// <summary>A precondition of a fixture: false is a loud SKIP of the case that fails the run (review 09: a required fixture may not vanish quietly), never a pass.</summary>
        private static bool Precondition(bool ok, string what)
        {
            if (ok) return true;
            skipped++;
            Log.Message("[LivingWorld:test] faction profile: SKIPPED " + what);
            problems.Add("faction profile: SKIPPED (required): " + what);
            return false;
        }

        private static IEnumerable<string> Finish()
        {
            Log.Message($"[LivingWorld:test] faction profile: {cases} cases, {fixtures} fixtures, {skipped} skipped, {problems.Count} problems");
            if (cases < MinimumCases) problems.Add($"faction profile: only {cases} of at least {MinimumCases} cases ran ({skipped} skipped: see the SKIPPED lines)");
            // Every group and the save round trip must have run: a silent skip or a missing reload comparison fails the plan.
            foreach (string name in FixtureNames)
                Expect(completed.Contains(name), $"the {name} fixture did not complete");
            Expect(reloadCompared, "the save and reload comparison never ran on a nonempty set of cards");
            return problems;
        }

        private static List<Faction> Live(LivingWorldComponent comp) =>
            comp.livingStates.Where(s => FactionNews.IsLive(comp, s.faction)).Select(s => s.faction).OrderBy(f => f.loadID).ToList();

        private static Dictionary<int, List<string>> Cards()
        {
            var comp = TraceContext.Live;
            var cards = new Dictionary<int, List<string>>();
            foreach (Faction f in Live(comp)) cards[f.loadID] = FactionProfile.Build(comp, f).Rendered();
            return cards;
        }

        private static void AfterReload()
        {
            var comp = TraceContext.Live;
            if (beforeSave == null || comp == null)
            {
                problems.Add("faction profile: no cards were taken before the save");
                return;
            }
            var after = Cards();
            reloadCompared = beforeSave.Count > 0;
            Expect(beforeSave.Count > 0, "the world had no live faction to take a card of before the save");
            Expect(beforeSave.Keys.OrderBy(k => k).SequenceEqual(after.Keys.OrderBy(k => k)), "the live factions changed over the save and reload");
            foreach (var pair in beforeSave)
                Expect(after.TryGetValue(pair.Key, out var lines) && lines.SequenceEqual(pair.Value),
                    $"the card of faction {pair.Key} differs after the save and reload:\n{string.Join("\n", pair.Value)}\n--\n{(after.TryGetValue(pair.Key, out var l) ? string.Join("\n", l) : "(none)")}");
        }

        private static void Run()
        {
            var comp = TraceContext.Live;
            if (comp == null)
            {
                problems.Add("faction profile: no world");
                return;
            }
            var live = Live(comp);
            if (!Precondition(live.Count >= 3, $"the world has {live.Count} live factions, the fixtures need 3")) return;
            var saved = (comp.chronicle, comp.wars, comp.legends, comp.nextLegendId, comp.tributaries, comp.clientFactionIds);
            var savedFigures = comp.figures;
            var fs = comp.ExistingStateFor(live[0]);
            var savedGrievances = fs?.grievances.ToList();
            try
            {
                RealWorld(comp, live);
                Faction s = live[0], b = live[1], c = live[2];
                foreach (Action<LivingWorldComponent, Faction, Faction, Faction> fixture in new Action<LivingWorldComponent, Faction, Faction, Faction>[]
                    { Origins, Leaders, Enemies, WarList, LegendRows, KnownPeople, Purity, Orbital, RemovedFaction, CauseRegression, UiFlow })
                {
                    fixtures++;
                    comp.chronicle = new ChronicleLog();
                    comp.wars = new List<War>();
                    comp.legends = new List<LegendRecord>();
                    comp.tributaries = new List<TributaryRecord>();
                    comp.clientFactionIds = new List<int>();
                    comp.figures = new List<Figure>();
                    fs?.grievances.Clear();
                    try
                    {
                        fixture(comp, s, b, c);
                        completed.Add(fixture.Method.Name);
                    }
                    catch (Exception e)
                    {
                        problems.Add($"faction profile: {fixture.Method.Name} threw {e}");
                    }
                }
            }
            finally
            {
                (comp.chronicle, comp.wars, comp.legends, comp.nextLegendId, comp.tributaries, comp.clientFactionIds) = saved;
                comp.figures = savedFigures;
                if (fs != null)
                {
                    fs.grievances.Clear();
                    fs.grievances.AddRange(savedGrievances);
                }
                comp.chronicle.Revision++;
            }
        }

        /// <summary>One headless repaint of a card dialog (the NewsGui pattern), at the body rect.</summary>
        private static void PaintDialog(Dialog_FactionProfile dialog)
        {
            var stack = Find.WindowStack;
            var saved = (Event.current, stack.currentlyDrawnWindow, dialog.windowRect);
            try
            {
                dialog.windowRect = new Rect(0f, 0f, 640f, 660f);
                stack.currentlyDrawnWindow = dialog;
                Event.current = new Event { type = EventType.Repaint, mousePosition = new Vector2(-1f, -1f) };
                dialog.DoWindowContents(dialog.windowRect.ContractedBy(Window.StandardMargin).AtZero());
            }
            finally { (Event.current, stack.currentlyDrawnWindow, dialog.windowRect) = saved; }
        }

        // ---- fixtures -----------------------------------------------------------------------------

        private static int Base => SimClock.TicksAbs - 100 * GenDate.TicksPerDay;

        /// <summary>The tick <paramref name="days"/> after <see cref="Base"/> (100 days before now).</summary>
        private static int At(float days) => Base + (int)(days * GenDate.TicksPerDay);

        private static ChronicleEntry E(int n, string def, Faction a, Faction b, string text, float days, int cause = -1, string place = null, int? tick = null) =>
            new() { id = Id0 + n, defName = def, factionA = a?.loadID ?? -1, factionB = b?.loadID ?? -1, text = text, ticksAbs = tick ?? At(days), causeId = cause, placeName = place };

        /// <summary>Legends are only ever added (which moves the count and the next id): a test that edits the list says so the same way.</summary>
        private static void AddLegend(LivingWorldComponent comp, LegendRecord record)
        {
            comp.legends.Add(record);
            comp.nextLegendId++;
        }

        private static void ClearLegends(LivingWorldComponent comp)
        {
            comp.legends.Clear();
            comp.nextLegendId++;
        }

        private static LegendRecord Legend(int n, LegendKind kind, int year, int day, Faction a, Faction b = null, string place = null, string detail = null) => new()
        {
            id = 900 + n, kind = kind, year = year, day = (byte)day, factionA = a?.loadID ?? -1, factionB = b?.loadID ?? -1, nameA = a?.Name, nameB = b?.Name, place = place, detail = detail,
        };

        private static (int year, int day) YearDay(int tick) => (GenDate.Year(tick, 0f), GenDate.DayOfYear(tick, 0f));

        private static void Log_(ChronicleLog log, params ChronicleEntry[] entries)
        {
            log.entries.AddRange(entries);
            log.Revision++;
        }

        private static FactionProfile Card(LivingWorldComponent comp, Faction f) => FactionProfile.Build(comp, f);

        private static War WarOf(int n, Faction a, Faction b, int chronicleId, int battles = 0, bool ended = false, float endedDaysAgo = 0f, float startedDaysAgo = 10f, string cause = "a test cause", bool ancient = false) => new()
        {
            id = Id0 + 500 + n, factionA = a.loadID, factionB = b.loadID, nameA = a.Name, nameB = b.Name, chronicleId = chronicleId, battles = battles, cause = cause, ancient = ancient,
            startTicks = SimClock.Now - (int)(startedDaysAgo * GenDate.TicksPerDay), ended = ended, endTicks = ended ? SimClock.Now - (int)(endedDaysAgo * GenDate.TicksPerDay) : 0,
        };

        /// <summary>The cards of the running world: nothing throws, the founding row leads, the origin is never empty and never claims the world's beginning.</summary>
        private static void RealWorld(LivingWorldComponent comp, List<Faction> live)
        {
            foreach (Faction f in live)
            {
                var p = Card(comp, f);
                Expect(p.Origin?.text.NullOrEmpty() == false, $"{f.Name}: the card has no origin line");
                Expect(p.Leaders.Count >= 1 && p.Leaders[0].text == "LW_Profile_FoundingRuler".Translate().Resolve(), $"{f.Name}: the founding-ruler row is not first");
                Expect(p.Present.Count >= 2, $"{f.Name}: the live section is missing");
                Expect(!p.Rendered().Any(l => l.Contains("with the world")), $"{f.Name}: a line says the faction began with the world");
            }
        }

        private static void Origins(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            string none = "LW_Profile_OriginNone".Translate().Resolve();
            // No evidence at all, and the landing entry (it names no faction and is dated at the landing): not recorded.
            Log_(comp.chronicle, E(1, "LW_StoryBegins", null, null, "The story begins.", 99));
            Expect(Card(comp, s).Origin.text == none, "a chronicle with only the landing entry gave an origin");
            Expect(Card(comp, s).Origin.source == ProfileSource.Live, "the not-recorded origin claims a source");

            // Breaking away.
            var split = E(2, "LW_Rebellion", s, b, "Ashford rose up against its masters.", 60);
            Log_(comp.chronicle, split);
            string line = Card(comp, s).Origin.text;
            Expect(line == "LW_Profile_OriginSplit".Translate(b.Name, split.DateString, split.text).Resolve(), $"rebellion origin reads '{line}'");
            Expect(line.StartsWith("Broke away from " + b.Name), $"rebellion origin does not start with 'Broke away from {b.Name}': '{line}'");
            Expect(Card(comp, b).Origin.text == none, "the parent's card took the rebellion as its own origin");

            // Arrival.
            comp.chronicle = new ChronicleLog();
            var arrival = E(3, "LW_NewPeopleArrive", s, null, "Foo, a people of the industrial age, has settled at Ashford.", 70);
            Log_(comp.chronicle, arrival);
            line = Card(comp, s).Origin.text;
            Expect(line.StartsWith("Arrived as a new people on " + arrival.DateString), $"arrival origin reads '{line}'");

            // Restored: the second faction is the occupier, not the parent.
            comp.chronicle = new ChronicleLog();
            var restored = E(4, "LW_FactionRestored", s, b, "Ashford, held by B, rose and restored S.", 50);
            Log_(comp.chronicle, restored);
            line = Card(comp, s).Origin.text;
            Expect(line.StartsWith("Restored after " + b.Name + " held it") && !line.Contains("Broke away"), $"restored origin reads '{line}'");

            // A client: with its record (dated) and with only its id (undated).
            comp.chronicle = new ChronicleLog();
            comp.clientFactionIds.Add(s.loadID);
            string master = Faction.OfPlayer.Name;
            Expect(Card(comp, s).Origin.text == "LW_Profile_OriginClient".Translate(master).Resolve(), $"a client with no record reads '{Card(comp, s).Origin.text}'");
            int held = Math.Max(1, SimClock.Now); // a client is made in game time, which a landing-time test must stage
            comp.tributaries.Add(new TributaryRecord { clientFactionId = s.loadID, heldSinceTicks = held });
            line = Card(comp, s).Origin.text;
            Expect(line == "LW_Profile_OriginClientOn".Translate(master, FactionProfile.DateAt(held)).Resolve(), $"a client with its record reads '{line}'");
            comp.tributaries[0].heldSinceTicks = -1;
            Expect(Card(comp, s).Origin.text == "LW_Profile_OriginClient".Translate(master).Resolve(), "a record without a held-since date was dated");
            comp.clientFactionIds.Clear();
            comp.tributaries.Clear();

            // A resubmission is not a founding: only an original creation record carries the date.
            comp.clientFactionIds.Add(s.loadID);
            comp.tributaries.Add(new TributaryRecord { clientFactionId = s.loadID, resubmit = true, heldSinceTicks = Math.Max(1, SimClock.Now) });
            Expect(Card(comp, s).Origin.text == "LW_Profile_OriginClient".Translate(master).Resolve(), $"a resubmission dated the client's origin: '{Card(comp, s).Origin.text}'");
            comp.clientFactionIds.Clear();
            comp.tributaries.Clear();

            // Priority: a rebellion beats a restored entry beats a legend; never any claim to the beginning.
            var (y, d) = YearDay(At(60));
            var rise = Legend(1, LegendKind.Rise, y, d, s, b, "Ashford", "split");
            AddLegend(comp, rise);
            Expect(Precondition(LegendRecords.Render(rise).StartsWith("Year " + y + ":"), "Render no longer starts with the year"), "legend render precondition");
            comp.chronicle = new ChronicleLog();
            Expect(Card(comp, s).Origin.text == LegendRecords.Render(rise), "a Rise legend alone does not give the origin its text");
            Expect(Card(comp, s).Origin.source == ProfileSource.Legend, "a legend origin is not marked as a legend");
            Log_(comp.chronicle, split);
            var both = Card(comp, s);
            Expect(both.Origin.text.StartsWith("Broke away"), "the chronicle row did not win over the legend of the same day");
            Expect(!both.Rendered().Contains(LegendRecords.Render(rise)), "the Rise legend of a day the chronicle tells of is shown twice");
            // A Rise legend on another day is not the same fact: the chronicle origin still wins, the legend is not an origin row of its own.
            comp.legends[0] = Legend(1, LegendKind.Rise, y + 1, d, s, b, "Ashford", "split");
            comp.nextLegendId++;
            Expect(Card(comp, s).Origin.text.StartsWith("Broke away"), "a legend of another day displaced the chronicle origin");

            // The town founding is not a faction's origin (nothing writes it, and it names a town).
            comp.chronicle = new ChronicleLog();
            ClearLegends(comp);
            AddLegend(comp, Legend(2, LegendKind.Founding, y, d, s, null, "Ashford"));
            Expect(Card(comp, s).Origin.text == none, "a Founding legend gave an origin");
            Expect(Card(comp, s).Rendered().All(l => !l.Contains("founded by")), "a Founding legend appears on the card");
        }

        private static void Leaders(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            string founding = "LW_Profile_FoundingRuler".Translate().Resolve();
            // Nothing recorded: the founding row alone.
            Expect(Card(comp, s).Leaders.Select(l => l.text).SequenceEqual(new[] { founding }), "an empty chronicle gave other leader rows than the founding one");

            // Order by (ticks, id), the same-tick pair by id whatever the list order.
            var first = E(1, "LW_LeaderChanged", s, null, "S has a new leader: Mara succeeds Old.", 30);
            var tieLow = E(2, "LW_LeaderChanged", s, null, "S has a new leader: Tomas succeeds Mara.", 20);
            var tieHigh = E(3, "LW_LeaderChanged", s, null, "S has a new leader: Ines succeeds Tomas.", 20);
            var other = E(4, "LW_LeaderChanged", b, null, "B has a new leader: Wren succeeds Old.", 25);
            Expect(Precondition(tieLow.ticksAbs == tieHigh.ticksAbs && tieLow.id < tieHigh.id, "same-tick pair does not share a tick"), "same-tick precondition");
            Log_(comp.chronicle, first, tieHigh, null, other, tieLow, E(5, "LW_LeaderChanged", s, null, " ", 10));
            var rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 4, $"{rows.Count} leader rows for 3 successions and the founding row (the blank-text entry must not count, the other faction's must not appear)");
            Expect(rows.Count == 4 && rows[0] == founding && rows[1].Contains("Tomas") && rows[2].Contains("Ines") && rows[3].Contains("Mara"), $"leader rows are out of order: {string.Join(" | ", rows)}");
            Expect(rows.Skip(1).All(r => r.Contains(tieLow.DateString) || r.Contains(first.DateString)), "a leader row lost its date");
            Expect(Card(comp, b).Leaders.Count == 2, "the other faction's leader row is missing");

            // The triple: a fall, a new house and the succession are one row with its how.
            comp.chronicle = new ChronicleLog();
            var fell = E(10, "LW_RulerFell", s, c, "Old, ruler of S, died when C took Ashford.", 39.5f, place: "Ashford");
            var house = E(11, "LW_NewHouse", s, null, "House Vane seizes the rule of S.", 40);
            var succession = E(12, "LW_LeaderChanged", s, null, "S has a new leader: Mara of House Vane succeeds Old.", 40);
            Expect(Precondition(house.ticksAbs == succession.ticksAbs && succession.ticksAbs - fell.ticksAbs <= GenDate.TicksPerDay, "triple: the new house and the succession do not share a tick, or the fall is more than a day older"), "triple precondition");
            Log_(comp.chronicle, fell, house, succession);
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 2, $"the triple made {rows.Count - 1} rows");
            Expect(rows.Count == 2 && rows[1].StartsWith(succession.DateString + ": " + succession.text) && rows[1].Contains("new house") && rows[1].Contains("after the fall of Ashford"), $"the triple row reads '{(rows.Count > 1 ? rows[1] : "")}'");
            Expect(rows.Count == 2 && !rows[1].Contains("died"), "the row asserts a death the fall entry only implies");

            // A fall two days before is not attached; a death in office is.
            fell.ticksAbs = At(37);
            comp.chronicle.Revision++;
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 2 && !rows[1].Contains("after the fall"), "a fall more than a day earlier was attached");
            comp.chronicle = new ChronicleLog();
            Log_(comp.chronicle, E(13, "LW_RulerDied", s, null, "Old, ruler of S, died aged 61.", 39.5f), succession);
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 2 && rows[1].Contains("previous ruler's death") && !rows[1].Contains("new house"), $"a death in office reads '{(rows.Count > 1 ? rows[1] : "")}'");

            // Same-tick evidence follows the event ids: the earlier succession takes nothing, the later one takes the death.
            comp.chronicle = new ChronicleLog();
            var lcA = E(20, "LW_LeaderChanged", s, null, "S has a new leader: A succeeds B.", 30, tick: At(30));
            var sameDied = E(21, "LW_RulerDied", s, null, "B, ruler of S, died.", 30, tick: At(30));
            var lcB = E(22, "LW_LeaderChanged", s, null, "S has a new leader: C succeeds B.", 30, tick: At(30));
            Expect(Precondition(lcA.id < sameDied.id && sameDied.id < lcB.id && lcA.ticksAbs == sameDied.ticksAbs && sameDied.ticksAbs == lcB.ticksAbs, "the same-tick trio is not in id order"), "same-tick trio precondition");
            Log_(comp.chronicle, lcA, sameDied, lcB);
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 3 && !rows[1].Contains("death") && !rows[1].Contains("fall"), $"the earlier succession consumed later same-tick evidence: '{(rows.Count > 1 ? rows[1] : "")}'");
            Expect(rows.Count == 3 && rows[2].Contains("previous ruler's death"), $"the later succession did not take the death that precedes it: '{(rows.Count > 2 ? rows[2] : "")}'");
            // Two deaths before one succession: ambiguous, so no how.
            comp.chronicle = new ChronicleLog();
            Log_(comp.chronicle, E(30, "LW_RulerDied", s, null, "A, ruler of S, died.", 30, tick: At(30)), E(31, "LW_RulerDied", s, null, "B, ruler of S, died.", 30, tick: At(30)),
                E(32, "LW_LeaderChanged", s, null, "S has a new leader: C succeeds B.", 30, tick: At(30)));
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 2 && !rows[1].Contains("death"), $"ambiguous evidence was attached: '{(rows.Count > 1 ? rows[1] : "")}'");
            // A house change of a later id on the succession's tick comes after it.
            comp.chronicle = new ChronicleLog();
            Log_(comp.chronicle, E(40, "LW_LeaderChanged", s, null, "S has a new leader: C succeeds B.", 30, tick: At(30)),
                E(41, "LW_NewHouse", s, null, "House Vane seizes the rule of S.", 30, tick: At(30)));
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 3 && !rows[1].Contains("new house") && rows[2].Contains("House Vane"), $"a later-id house change was attached to the earlier succession: '{string.Join(" | ", rows)}'");

            // Pruned: the succession kept, its new-house and fall entries gone: "succeeded" only.
            comp.chronicle = new ChronicleLog();
            Log_(comp.chronicle, succession);
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 2 && rows[1] == succession.DateString + ": " + succession.text, $"an unattached succession reads '{(rows.Count > 1 ? rows[1] : "")}'");

            // Legends: a Dynasty legend of the day of a succession whose new-house entry is gone is its "new house".
            var (y, d) = YearDay(succession.ticksAbs);
            AddLegend(comp, Legend(1, LegendKind.Dynasty, y, d, s, null, detail: "Vane"));
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 2 && rows[1].Contains("new house"), "a Dynasty legend of the day of the succession did not attach as its new house");
            // With the new-house entry present, the legend of the same day collapses to it: still one row, one "new house".
            Log_(comp.chronicle, house);
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 2 && rows[1].Split(new[] { "new house" }, StringSplitOptions.None).Length == 2, "the legend and the chronicle entry of one house change were both shown");
            // A Dynasty legend with no succession entry at all is a row of its own, from the legend text.
            comp.chronicle = new ChronicleLog();
            rows = Card(comp, s).Leaders.Select(l => l.text).ToList();
            Expect(rows.Count == 2 && rows[1] == LegendRecords.Render(comp.legends[0]), "a lone Dynasty legend is not a row of its own with its legend text");
            Expect(Card(comp, b).Leaders.Count == 1, "another faction's Dynasty legend leaked into this card");
        }

        private static void Enemies(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            const int declB = Id0 + 100, declC = Id0 + 101;
            string window = "active, or ended within three years";
            Expect(Card(comp, s).Enemy?.text == "No wars on record", "no war records did not give 'No wars on record'");

            // B: two wars (3 + 0 battles), two towns (one captured, one reclaimed, both of the war's cause). C: one war, 5 battles, one razed town. B wins on towns, not on battles.
            comp.wars.AddRange(new[]
            {
                WarOf(1, s, c, declC, battles: 5), WarOf(2, b, s, declB, battles: 3), WarOf(3, s, b, declB + 2, battles: 0, ended: true, endedDaysAgo: 30, startedDaysAgo: 40), WarOf(10, s, c, -1, battles: 50, ended: true, endedDaysAgo: 200, startedDaysAgo: 220),
            });
            Log_(comp.chronicle,
                E(1, "LW_SettlementCaptured", b, s, "B captured Ashford from S.", 20, declB), E(2, "LW_SettlementReclaimed", b, s, "B reclaimed Dunmoor from S.", 19, declB),
                E(3, "LW_SettlementRazed", c, s, "C razed Pell.", 18, declC));
            string text = Card(comp, s).Enemy?.text;
            Expect(text.Contains(b.Name) && text.Contains("fought 3 battles in 2 wars and lost 2 towns"), $"enemy line reads '{text}'");
            Expect(text.Contains(window), "the enemy line does not state its window");
            Expect(!text.Contains("Grudge") && !text.Contains("grudge"), "a grudge appeared with no live grievance");
            Expect(Card(comp, s).Towns == "LW_Profile_TownsLost".Translate("3 towns", "0 towns").Resolve(), $"towns measure reads '{Card(comp, s).Towns}'");
            Expect(!text.Contains("50 battles"), "a war that ended outside the window counted in the enemy line");

            // Razed counts for C: with towns equal, the battles decide.
            Log_(comp.chronicle, E(4, "LW_SettlementRazed", c, s, "C razed Quay.", 17, declC));
            text = Card(comp, s).Enemy?.text;
            Expect(text.Contains(c.Name) && text.Contains("fought 5 battles in 1 war and lost 2 towns"), $"B and C tied on towns (2 each), C has more battles, but the enemy line reads '{text}'");
            Log_(comp.chronicle, E(5, "LW_SettlementRazed", c, s, "C razed Ford.", 16, declC));
            text = Card(comp, s).Enemy?.text;
            Expect(text.Contains(c.Name) && text.Contains("fought 5 battles in 1 war and lost 3 towns"), $"three razed towns of C did not make it the enemy: '{text}'");

            // A war-less capture (cause -1) and a war with no declaration (-1, an ancient feud) must not match each other.
            comp.chronicle = new ChronicleLog();
            comp.wars.Clear();
            comp.wars.Add(WarOf(4, s, b, -1, battles: 1, ancient: true));
            Log_(comp.chronicle, E(6, "LW_SettlementCaptured", c, s, "C captured Ashford (no war on record).", 20, -1));
            text = Card(comp, s).Enemy?.text;
            Expect(text.Contains(b.Name) && text.Contains("fought 1 battle in 1 war and lost 0 towns"), $"a causeless capture was counted for a war without a declaration: '{text}'");
            Expect(Card(comp, s).Towns?.Contains("1 town") == true, "the causeless capture is missing from the towns-on-record measure");

            // A town the colony took is lost to its people; a town that submits to the colony once more is no new loss.
            List<TributaryRecord> records = comp.tributaries;
            try
            {
                comp.tributaries = new List<TributaryRecord> { new() { id = -1, resubmit = true, chronicleId = Id0 + 31 } };
                comp.chronicle = new ChronicleLog();
                comp.wars.Clear();
                Log_(comp.chronicle, E(30, "LW_PlayerTookTown", Faction.OfPlayer, s, "The colony took Ashford from S.", 20), E(31, "LW_PlayerTookTown", Faction.OfPlayer, s, "The colony took Dunmoor again.", 19));
                Expect(Card(comp, s).Towns == "LW_Profile_TownsLost".Translate("1 town", "0 towns").Resolve(), $"with one town taken by the colony and one taken again the towns measure reads '{Card(comp, s).Towns}'");
            }
            finally { comp.tributaries = records; }

            // An alliance-join war shares the declaration of the war it joined: one entry, one town.
            comp.chronicle = new ChronicleLog();
            comp.wars.Clear();
            comp.wars.AddRange(new[] { WarOf(5, b, s, declB, battles: 2), WarOf(6, c, s, declB, battles: 0, cause: "An alliance with B") });
            Log_(comp.chronicle, E(7, "LW_SettlementCaptured", b, s, "B captured Ashford from S.", 20, declB));
            text = Card(comp, s).Enemy?.text;
            Expect(text.Contains(b.Name) && text.Contains("lost 1 town."), $"a join war doubled the count of a town: '{text}'");
            Expect(FactionProfile.IsJoinWar(comp, comp.wars[1]) && !FactionProfile.IsJoinWar(comp, comp.wars[0]), "the join war is not told from the main war");

            // Tie-break: equal towns, battles and wars: the lowest id, whatever the order of the records.
            comp.chronicle = new ChronicleLog();
            foreach (var order in new[] { new[] { 0, 1 }, new[] { 1, 0 } })
            {
                comp.wars.Clear();
                var pair = new[] { WarOf(7, s, c, -1, battles: 2), WarOf(8, s, b, -1, battles: 2) };
                foreach (int i in order) comp.wars.Add(pair[i]);
                Expect(Card(comp, s).Enemy?.text.Contains("enemy: " + (b.loadID < c.loadID ? b : c).Name) == true, $"the tie-break is not the lowest id (order {order[0]}{order[1]}): '{Card(comp, s).Enemy?.text}'");
            }

            // A loss against an opponent whose war the card omits does not make a foremost enemy, whatever the shared declaration.
            comp.chronicle = new ChronicleLog();
            comp.wars.Clear();
            comp.wars.AddRange(new[] { WarOf(20, s, b, declB, battles: 1, ended: true, endedDaysAgo: 400, startedDaysAgo: 460), WarOf(21, s, c, declB, battles: 2) });
            Log_(comp.chronicle, E(20, "LW_SettlementCaptured", b, s, "B captured Ashford from S.", 20, declB));
            text = Card(comp, s).Enemy?.text;
            Expect(text.Contains(c.Name) && text.Contains("lost 0 towns"), $"a retained loss against a pruned opponent made an enemy of its side: '{text}'");
            // An unrelated rematch does not lend its presence to the pruned pair's declaration either.
            comp.wars.Clear();
            comp.wars.AddRange(new[] { WarOf(22, s, b, declB + 50, battles: 1), WarOf(23, s, c, declB, battles: 2) });
            Log_(comp.chronicle, E(21, "LW_SettlementCaptured", b, s, "B captured Ashford from S.", 20, declB));
            text = Card(comp, s).Enemy?.text;
            Expect(text.Contains("lost 0 towns"), $"a rematch made the pruned pair's loss count: '{text}'");
            // A same-pair capture without a declaration counts for no war.
            comp.wars.Clear();
            comp.wars.AddRange(new[] { WarOf(24, s, b, -1, battles: 1, ancient: true), WarOf(25, s, c, declC, battles: 1) });
            Log_(comp.chronicle, E(22, "LW_SettlementCaptured", b, s, "B captured Ashford in the old feud.", 20, -1));
            text = Card(comp, s).Enemy?.text;
            Expect(text.Contains("lost 0 towns"), $"a causeless same-pair capture was counted: '{text}'");

            // "Now" only for a grudge of 5 or more, with its reason.
            var fs = comp.ExistingStateFor(s);
            if (!Precondition(fs != null, "the subject faction has no state")) return;
            comp.wars.Clear();
            comp.wars.Add(WarOf(9, s, b, -1, battles: 1));
            var grievance = new Grievance { otherFactionId = b.loadID, amount = 4.9f, reason = "plundered Oakhold", sinceTicks = SimClock.Now };
            fs.grievances.Add(grievance);
            Expect(Card(comp, s).Enemy?.text.Contains("Oakhold") != true, "a grudge below 5 was shown");
            grievance.amount = 5f;
            Expect(Card(comp, s).Enemy?.text.EndsWith("Now it holds a grudge against " + b.Name + " (plundered Oakhold).") == true, $"a grudge of 5 reads '{Card(comp, s).Enemy?.text}'");
            fs.grievances.Clear();
        }

        private static void WarList(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            const int decl = Id0 + 120;
            comp.wars.AddRange(new[]
            {
                WarOf(1, s, b, decl, battles: 1, cause: "Reasons of its own"), WarOf(2, c, s, decl, battles: 0, cause: "An alliance with B"),
                WarOf(3, s, c, -1, ancient: true, battles: 4, startedDaysAgo: 30, cause: "An old feud"),
                WarOf(4, s, b, -1, ended: true, endedDaysAgo: 120, startedDaysAgo: 180, cause: "Past border raids"),
                WarOf(5, s, c, -1, ended: true, endedDaysAgo: 240, startedDaysAgo: 300, cause: "Beyond the window"),
                WarOf(6, b, c, -1, cause: "Someone else's war"),
            });
            Expect(Precondition(comp.wars[3].endTicks > comp.wars[4].endTicks && SimClock.Now - comp.wars[4].endTicks > GenDate.TicksPerYear * 3 && SimClock.Now - comp.wars[3].endTicks < GenDate.TicksPerYear * 3, "the ended wars are not on either side of the window"), "window precondition");
            var lines = Card(comp, s).Wars.Select(l => l.text).ToList();
            var active = comp.wars.Where(w => w.Active && w.Involves(s.loadID)).ToList();
            Expect(lines.Count == active.Count + 1, $"{lines.Count} war lines for {active.Count} active wars and one ended inside the window");
            Expect(lines.Count(l => l.Contains("Past border raids")) == 1 && !lines.Any(l => l.Contains("Beyond the window")) && !lines.Any(l => l.Contains("Someone else's")), "ended wars are not listed by the window, or another pair's war is");
            Expect(lines.Take(active.Count).All(l => !l.Contains("Past border raids")), "an ended war is listed before the active ones");
            string ancient = lines.Find(l => l.Contains("An old feud")) ?? "";
            Expect(ancient.Contains("since before the record") && ancient.Contains("4 battles"), $"the ancient war reads '{ancient}'");
            // The alliance war (c against s under s's declaration) is recorded as StartWar(ally, aggressor): the joiner's
            // card says it joined, the side it joined against says an ally joined against it. Neither reads the other's line.
            string joinedAgainst = "LW_Profile_War_JoinedAgainst".Translate().Resolve();
            string joined = lines.Find(l => l.Contains("An alliance with B")) ?? "";
            string joinerLine = Card(comp, c).Wars.Find(l => l.text.Contains(s.Name))?.text ?? "";
            Expect(joined.Contains(joinedAgainst) && !joined.Contains("joined as an ally"), $"the side joined against reads '{joined}'");
            Expect(joinerLine.Contains("joined as an ally"), $"the joiner's own card reads '{joinerLine}'");
            Expect(!(lines.Find(l => l.Contains("Reasons of its own")) ?? "").Contains(joinedAgainst) && !(lines.Find(l => l.Contains("Reasons of its own")) ?? "").Contains("joined as an ally"), "the main war is labelled as joined");
            string ended = lines.Find(l => l.Contains("Past border raids")) ?? "";
            Expect(ended.Contains(" to ") && ended.Contains(FactionProfile.DateAt(comp.wars[3].endTicks)), $"the ended war reads '{ended}'");
            // Favours by the score (A is the first of the record).
            comp.wars[0].score = 100f;
            Expect((Card(comp, s).Wars.Find(l => l.text.Contains("Reasons of its own"))?.text ?? "").Contains("favours " + s.Name), "a positive score for A did not favour A (the subject)");
            comp.wars[0].score = -100f;
            Expect((Card(comp, s).Wars.Find(l => l.text.Contains("Reasons of its own"))?.text ?? "").Contains("favours " + b.Name), "a negative score did not favour the other side");
            comp.wars[0].score = 0f;
            Expect((Card(comp, s).Wars.Find(l => l.text.Contains("Reasons of its own"))?.text ?? "").Contains("neither side ahead"), "an even score favours a side");
            // The Wars page tooltip: cause, when it started, joined, the recorded declaration, grudges; never a declarer.
            string tip = Page_Wars.WarTip(comp, comp.wars[0]);
            string StartedOf(War w) => "LW_WarTip_Started".Translate(FactionProfile.DateAt(w.startTicks)).Resolve();
            Expect(tip.Contains("Cause: Reasons of its own") && tip.Contains(StartedOf(comp.wars[0])) && !tip.Contains("declared by"), $"a war without a recorded declaration reads '{tip}'");
            Expect(Page_Wars.WarTip(comp, comp.wars[1]).Contains("Joined as an ally") && Page_Wars.WarTip(comp, comp.wars[2]).Contains("older than the record"), "the tooltip does not say joined and ancient");
            var declared = E(30, "LW_WarDeclared", s, b, "S declared war on B over reasons of its own.", 10);
            declared.id = decl;
            Log_(comp.chronicle, declared);
            Expect(Page_Wars.WarTip(comp, comp.wars[0]).Contains("In the chronicle: " + declared.text) && Page_Wars.WarTip(comp, comp.wars[0]).Contains("Declared: "), "the tooltip does not quote the declaration found by its id");
            Expect(!Page_Wars.WarTip(comp, comp.wars[1]).Contains("In the chronicle"), "the declaration of the joined war's main war was quoted for the join war");
            var fs = comp.ExistingStateFor(s);
            if (fs != null)
            {
                fs.grievances.Add(new Grievance { otherFactionId = b.loadID, amount = 12f, reason = "plundered Oakhold", sinceTicks = SimClock.Now });
                tip = Page_Wars.WarTip(comp, comp.wars[0]);
                Expect(tip.Contains(s.Name + " now holds a grudge against " + b.Name + " (plundered Oakhold)"), $"the tooltip lacks the grudge, labelled now: '{tip}'");
                fs.grievances.Clear();
            }
            // A start under another pair's declaration is this war's own ambiguity: "Started", never that pair's quote.
            var foreign = E(31, "LW_WarDeclared", b, c, "B declared war on C over its own reasons.", 10);
            foreign.id = decl + 1;
            Log_(comp.chronicle, foreign);
            comp.wars.Add(WarOf(7, s, b, decl + 1, battles: 0));
            string borrowed = Page_Wars.WarTip(comp, comp.wars[^1]);
            Expect(borrowed.Contains(StartedOf(comp.wars[^1])) && !borrowed.Contains("Declared:") && !borrowed.Contains("In the chronicle"), $"another pair's declaration was carried onto the war: '{borrowed}'");
            // A neutral start is this war's own record too: quoted, and still read as "Started" and never as a declaration.
            var began = E(36, "LW_WarBegan", s, b, "War began between S and B (drifting relations).", 9);
            began.id = decl + 2;
            Log_(comp.chronicle, began);
            comp.wars.Add(WarOf(9, s, b, decl + 2, battles: 0));
            string neutral = Page_Wars.WarTip(comp, comp.wars[^1]);
            Expect(neutral.Contains(StartedOf(comp.wars[^1])) && neutral.Contains("In the chronicle: " + began.text) && !neutral.Contains("Declared:"), $"a neutral start lost its quote or read as declared: '{neutral}'");
            // The main war pruned: the join survives on its retained evidence, and each card reads it its own way.
            comp.chronicle = new ChronicleLog();
            var declAB = E(32, "LW_WarDeclared", s, b, "S declared war on B.", 100);
            declAB.id = Id0 + 140;
            var joinEntry = E(33, "LW_JoinedWar", c, s, "C joined B against S.", 99, Id0 + 140);
            Log_(comp.chronicle, declAB, joinEntry);
            comp.wars.Clear();
            comp.wars.Add(WarOf(8, c, s, Id0 + 140, battles: 1, cause: "An alliance with B"));
            Expect(FactionProfile.IsJoinWar(comp, comp.wars[0]), "the join war lost its join status when the main war was pruned");
            string joinTip = Page_Wars.WarTip(comp, comp.wars[0]);
            Expect(joinTip.Contains("Joined as an ally") && !joinTip.Contains("In the chronicle") && !joinTip.Contains("Declared:"), $"the pruned join war's tooltip quotes another pair's declaration: '{joinTip}'");
            string allyRow = Card(comp, c).Wars.Find(l => l.text.Contains(s.Name))?.text ?? "";
            string foeRow = Card(comp, s).Wars.Find(l => l.text.Contains(c.Name))?.text ?? "";
            Expect(allyRow.Contains("joined as an ally"), $"the ally's card does not say it joined: '{allyRow}'");
            Expect(foeRow.Contains(joinedAgainst) && !foeRow.Contains("joined as an ally"), $"the attacked side's card reads the join backwards: '{foeRow}'");
            // The join entry pruned while its war lives: the war's own order still tells the two cards apart.
            comp.chronicle = new ChronicleLog();
            var declKeep = E(34, "LW_WarDeclared", s, b, "S declared war on B.", 100);
            declKeep.id = Id0 + 141;
            Log_(comp.chronicle, declKeep);
            comp.wars.Clear();
            comp.wars.AddRange(new[] { WarOf(9, s, b, Id0 + 141, battles: 1), WarOf(10, c, s, Id0 + 141, battles: 0, cause: "An alliance with B") });
            Expect(Precondition(FactionProfile.IsJoinWar(comp, comp.wars[1]) && !FactionProfile.IsJoinWar(comp, comp.wars[0]) && FactionProfile.FindJoinEntry(comp, comp.wars[1]) == null, "the join entry is gone while the main war is kept"), "pruned-join precondition");
            string allyKept = Card(comp, c).Wars.Find(l => l.text.Contains(s.Name))?.text ?? "";
            string foeKept = Card(comp, s).Wars.Find(l => l.text.Contains(c.Name))?.text ?? "";
            Expect(allyKept.Contains("joined as an ally"), $"the ally's card does not say it joined: '{allyKept}'");
            Expect(foeKept.Contains(joinedAgainst) && !foeKept.Contains("joined as an ally"), $"the aggressor's card reads the pruned join backwards: '{foeKept}'");
            // A reversed-pair rematch after peace (the WarHistoryChecks fixture, cause 11010): the same cause with a lower
            // war ID is no join — without a join entry only a distinct pair from the same start involving the aggressor is,
            // and a rematch is neither. No card and no tooltip may claim one.
            var (previous, current, _, peace) = WarHistoryChecks.Fixture();
            comp.chronicle = new ChronicleLog { entries = new() { peace } };
            comp.wars.Clear();
            comp.wars.AddRange(new[] { previous, current });
            Expect(!FactionProfile.IsJoinWar(comp, current) && !FactionProfile.IsJoinWar(comp, previous), "the rematch after peace was told as a join");
            string rematchTip = Page_Wars.WarTip(comp, current);
            Expect(!rematchTip.Contains("Joined as an ally") && !rematchTip.Contains(joinedAgainst), $"the rematch's tooltip claims a join: '{rematchTip}'");
            foreach (int side in new[] { previous.factionA, previous.factionB })
                foreach (string line in Card(comp, new Faction { loadID = side }).Wars.Select(l => l.text))
                    Expect(!line.Contains("joined as an ally") && !line.Contains(joinedAgainst), $"a rematch card claims a join: '{line}'");
        }

        private static void LegendRows(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            long offset = (long)SimClock.TicksAbs - SimClock.Now;
            int endTick = SimClock.Now - 100 * GenDate.TicksPerDay;
            int year = GenDate.Year((int)(endTick + offset), 0f);
            var war = WarOf(1, s, b, -1, ended: true, endedDaysAgo: 100, startedDaysAgo: 160);
            var legendWar = Legend(1, LegendKind.War, year, (byte)GenDate.DayOfYear((int)(endTick + offset), 0f), b, s, detail: "years:12");
            AddLegend(comp, legendWar);
            string rendered = LegendRecords.Render(legendWar);
            // The war record is gone: the legend is shown, with its own text, once.
            var lines = Card(comp, s).Legends.Select(l => l.text).ToList();
            Expect(lines.Count == 1 && lines[0] == rendered, "a War legend with no war record is not shown with its Render text");
            Expect(lines.Count == 1 && lines[0].StartsWith("Year " + year + ":") && lines[0].IndexOf("Year ", 1, StringComparison.Ordinal) < 0, "a legend row carries a date of its own");
            Expect(Card(comp, c).Legends.Count == 0, "a war legend of two others shows on a third's card");
            // The war record is kept (same pair either way round, the year it ended): the legend is dropped, whatever the declared date.
            comp.wars.Add(war);
            Expect(Precondition(GenDate.Year((int)(war.endTicks + offset), 0f) == year, "the war and its legend are not in the same year"), "war year precondition");
            Expect(Card(comp, s).Legends.Count == 0 && Card(comp, b).Legends.Count == 0, "a War legend with its war record kept was shown");
            // Another year: another war.
            legendWar.year = year - 2;
            comp.nextLegendId++;
            Expect(Card(comp, s).Legends.Count == 1, "a War legend of another year was taken for the kept war");
            legendWar.year = year;
            comp.nextLegendId++;
            // The record is pruned (a signature change, no revision): the legend comes back.
            Expect(Card(comp, s).Legends.Count == 0, "precondition: the kept war hides the legend");
            comp.wars.Clear();
            Expect(Card(comp, s).Legends.Count == 1, "a pruned war did not bring its legend back (stale cache)");

            // A war the card omits (ended beyond the window) hides no legend, whatever its pair and year.
            ClearLegends(comp);
            long off2 = (long)SimClock.TicksAbs - SimClock.Now;
            int omittedEnd = SimClock.Now - 400 * GenDate.TicksPerDay;
            var omitted = Legend(10, LegendKind.War, GenDate.Year((int)(omittedEnd + off2), 0f), 3, b, s, detail: "years:2");
            AddLegend(comp, omitted);
            comp.wars.Add(WarOf(11, s, b, -1, ended: true, endedDaysAgo: 400, startedDaysAgo: 460));
            var omittedLines = Card(comp, s).Legends.Select(l => l.text).ToList();
            Expect(omittedLines.Count == 1 && omittedLines[0] == LegendRecords.Render(omitted), $"a war outside the card's window hid its legend: '{string.Join(" | ", omittedLines)}'");
            // Two wars of one pair ending on one day: the legend of that day is ambiguous and stays.
            comp.wars.Clear();
            comp.wars.AddRange(new[] { WarOf(12, s, b, -1, ended: true, endedDaysAgo: 100, startedDaysAgo: 160), WarOf(13, s, b, -1, ended: true, endedDaysAgo: 100, startedDaysAgo: 140) });
            int sharedEnd = SimClock.Now - 100 * GenDate.TicksPerDay;
            var ambiguous = Legend(11, LegendKind.War, GenDate.Year((int)(sharedEnd + off2), 0f), (byte)GenDate.DayOfYear((int)(sharedEnd + off2), 0f), s, b, detail: "years:1");
            AddLegend(comp, ambiguous);
            Expect(Card(comp, s).Legends.Select(l => l.text).Contains(LegendRecords.Render(ambiguous)), "a legend of a day two kept wars end on was dropped as unambiguous");
            // Two wars of one pair ending in one year on different days: only the kept war's own legend is hidden.
            ClearLegends(comp);
            comp.wars.Clear();
            long off3 = (long)SimClock.TicksAbs - SimClock.Now;
            // The latest pair of ends 40 days apart that falls inside one year (and inside the card's window).
            int lateEnd = 0, earlyEnd = 0;
            for (int back = 40; back <= 900 && lateEnd == 0; back += 10)
            {
                int l = SimClock.Now - back * GenDate.TicksPerDay, e = l - 40 * GenDate.TicksPerDay;
                if (GenDate.Year((int)(l + off3), 0f) == GenDate.Year((int)(e + off3), 0f)
                    && GenDate.DayOfYear((int)(l + off3), 0f) != GenDate.DayOfYear((int)(e + off3), 0f)) (lateEnd, earlyEnd) = (l, e);
            }
            Expect(Precondition(lateEnd != 0, "no pair of ends 40 days apart falls in one year on different days"), "same-year precondition");
            var kept2 = WarOf(15, s, b, -1, ended: true, endedDaysAgo: (SimClock.Now - lateEnd) / (float)GenDate.TicksPerDay, startedDaysAgo: (SimClock.Now - lateEnd) / (float)GenDate.TicksPerDay + 60);
            var early2 = Legend(13, LegendKind.War, GenDate.Year((int)(earlyEnd + off3), 0f), (byte)GenDate.DayOfYear((int)(earlyEnd + off3), 0f), s, b, detail: "years:1");
            var late2 = Legend(14, LegendKind.War, GenDate.Year((int)(lateEnd + off3), 0f), (byte)GenDate.DayOfYear((int)(lateEnd + off3), 0f), s, b, detail: "years:2");
            AddLegend(comp, early2);
            AddLegend(comp, late2);
            comp.wars.Add(kept2); // the earlier war's record is pruned
            var twoLines = Card(comp, s).Legends.Select(l => l.text).ToList();
            Expect(twoLines.SequenceEqual(new[] { LegendRecords.Render(early2) }), $"the earlier legend was lost to a kept war of another day: '{string.Join(" | ", twoLines)}'");
            // Crossing the window without a log revision brings the legend back.
            ClearLegends(comp);
            var clock = SimClock.Save();
            try
            {
                comp.wars.Clear();
                comp.wars.Add(WarOf(14, s, b, -1, ended: true, endedDaysAgo: 100, startedDaysAgo: 160));
                int crossEnd = SimClock.Now - 100 * GenDate.TicksPerDay;
                var crossing = Legend(12, LegendKind.War, GenDate.Year((int)(crossEnd + off2), 0f), (byte)GenDate.DayOfYear((int)(crossEnd + off2), 0f), s, b, detail: "years:1");
                AddLegend(comp, crossing);
                Expect(Precondition(Card(comp, s).Legends.Count == 0, "precondition: the kept war hides the legend"), "kept-war precondition");
                SimClock.Restore(new SimClock.State(clock.InHistory, clock.Offset + 90 * GenDate.TicksPerDay));
                Expect(Card(comp, s).Legends.Count == 1, "crossing the window did not bring the legend back");
            }
            finally { SimClock.Restore(clock); }

            // Ruins: counted as their own measure, a razed town the chronicle tells of once.
            comp.wars.Clear();
            ClearLegends(comp);
            var (y, d) = YearDay(At(30));
            AddLegend(comp, Legend(2, LegendKind.Ruin, y, d, s, b, "Ashford"));
            AddLegend(comp, Legend(3, LegendKind.Ruin, y - 1, 5, s, c, "Pell"));
            Expect(Card(comp, s).Towns == "LW_Profile_TownsLost".Translate("0 towns", "2 towns").Resolve(), $"two ruins read '{Card(comp, s).Towns}'");
            Log_(comp.chronicle, E(1, "LW_SettlementRazed", b, s, "B razed Ashford.", 30, place: "Ashford"));
            Expect(Card(comp, s).Towns == "LW_Profile_TownsLost".Translate("1 town", "1 town").Resolve(), $"a ruin the chronicle also tells of was counted twice: '{Card(comp, s).Towns}'");
            Expect(Card(comp, s).Enemy?.text == "LW_Profile_NoWars".Translate().Resolve(), "ruins made an enemy");
            Expect(Card(comp, s).Legends.Count == 0, "a ruin is a legend row of its own");

            // A fall is shown.
            AddLegend(comp, Legend(4, LegendKind.Fall, y, d, s, b, detail: "Conquered"));
            Expect(Card(comp, s).Legends.Select(l => l.text).SequenceEqual(new[] { LegendRecords.Render(comp.legends.Last()) }), "a Fall legend is not shown with its Render text");
            // A record the card does not read is ignored.
            AddLegend(comp, Legend(5, LegendKind.Era, y, d, s));
            AddLegend(comp, Legend(6, LegendKind.Collapse, y, d, s));
            Expect(Card(comp, s).Legends.Count == 1, "a legend of a kind the card does not read was shown");
        }

        private static void KnownPeople(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            Expect(Card(comp, s).People.Count == 0, "an empty figure list gave known people");
            Pawn rulerPawn = s.leader;
            if (!Precondition(rulerPawn != null && rulerPawn.Faction == s && !rulerPawn.Dead && !rulerPawn.Destroyed, "the subject faction has no living ruler pawn")) return;
            // Alive needs a live pawn; a generated one is kept off the random state by its own generation.
            var live = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, s, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            if (!Precondition(live != null && !live.Dead && !live.Destroyed, "the generated pawn is not alive")) return;
            Figure Made(string name, int id, FigureRole role, int lastVisit = -1, int visits = 0, bool renowned = false,
                FigureStatus status = FigureStatus.Active, Pawn pawn = null)
            {
                var f = new Figure { id = id, name = name, role = role, factionId = s.loadID, status = status,
                    homeName = "Hollowfall", lastColonyVisitAbs = lastVisit, visits = visits, pawn = pawn };
                comp.figures.Add(f);
                return f;
            }
            var roster = comp.figures;
            var unchanged = WarHistoryChecks.CaptureReadState(comp);
            int revision = comp.chronicle.Revision;
            try
            {
                comp.figures = new List<Figure>();
                // The ruler is never listed again, whoever holds the pawn; a foreigner and the gone are not the faction's.
                Made(rulerPawn.Name.ToStringFull, Id0 + 900, FigureRole.Traveller, pawn: rulerPawn);
                var foreign = Made("Someone Else", Id0 + 901, FigureRole.Merchant, 100); foreign.factionId = b.loadID;
                Made("Gone Away", Id0 + 902, FigureRole.Traveller, 60, status: FigureStatus.Gone);
                Expect(Card(comp, s).People.Count == 0, "the ruler, a foreigner or the gone were listed");

                // Colony visitors first (most recently first), then the renowned; at most six plus a count line.
                Made("Old Trader", Id0 + 910, FigureRole.Merchant, At(99f), visits: 1, pawn: live);
                var newTrader = Made("New Trader", Id0 + 911, FigureRole.Merchant, At(99.5f), visits: 3, pawn: live);
                var famous = Made("Famous One", Id0 + 912, FigureRole.Warlord, -1, renowned: true, pawn: live);
                Made("Plain Guy", Id0 + 913, FigureRole.Traveller, -1, pawn: live);
                var p = Card(comp, s);
                var names = p.People.Select(l => l.targetName).ToList();
                Expect(names.SequenceEqual(new[] { "New Trader", "Old Trader", "Famous One", "Plain Guy" }),
                    $"known people are out of order: {string.Join(" | ", names)}");
                Expect(p.People.All(l => l.target == ProfileTargetKind.Person) && p.People.All(l => l.source == ProfileSource.Live),
                    "a known-people line lost its link target or source");
                Expect(p.People.Select(l => l.targetId).SequenceEqual(new[] { Id0 + 911, Id0 + 910, Id0 + 912, Id0 + 913 }),
                    "a known-people line points at another figure");
                string visit = ", " + "LW_Profile_Known_Visit".Translate(GenDate.DateFullStringAt(newTrader.lastColonyVisitAbs, Vector2.zero)).Resolve();
                Expect(p.People[0].text == "LW_Profile_Known".Translate("New Trader", newTrader.RoleLabel.CapitalizeFirst(), visit).Resolve(),
                    $"a visited figure reads '{p.People[0].text}'");
                Expect(p.People[2].text == "LW_Profile_Known".Translate("Famous One", famous.RoleLabel.CapitalizeFirst(), "").Resolve(),
                    $"an unvisited figure reads '{p.People[2].text}'");
                Expect(p.Rendered().Contains(p.People[0].text) && Dialog_FactionProfile.Sections(p).Any(x => x.head == "LW_Profile_Head_KnownPeople".Translate().Resolve()),
                    "the known-people section is missing from the card");

                // Six at most, then "and {0} more"; a single person reads as one and says nothing more.
                for (int i = 0; i < 8; i++) Made("Person " + i, Id0 + 920 + i, FigureRole.Traveller, At(i), visits: 1, pawn: live);
                p = Card(comp, s);
                Expect(p.People.Count == 7 && p.People.Take(6).All(l => l.target == ProfileTargetKind.Person),
                    $"more than six known people were listed ({p.People.Count} lines)");
                Expect(p.People[6].text == "LW_Profile_Known_More".Translate(6).Resolve() && p.People[6].target == ProfileTargetKind.None,
                    $"the more line reads '{(p.People.Count > 6 ? p.People[6].text : "")}'");
                comp.figures.Clear();
                Made("Only One", Id0 + 930, FigureRole.Merchant, At(1), pawn: live);
                p = Card(comp, s);
                Expect(p.People.Count == 1 && !p.Rendered().Contains("more"), $"one known person reads '{string.Join(" | ", p.People.Select(l => l.text))}'");

                // The card closes the section when the figures go.
                comp.figures.Clear();
                Expect(Card(comp, s).People.Count == 0 && !Dialog_FactionProfile.Sections(Card(comp, s)).Any(x => x.head == "LW_Profile_Head_KnownPeople".Translate().Resolve()),
                    "the known-people section stayed with nobody left");
            }
            finally
            {
                comp.figures = roster;
                Expect(comp.figures.Count == roster.Count, "the figure roster was not restored");
            }
            Expect(unchanged(), "reading the known people changed live state");
            Expect(comp.chronicle.Revision == revision, "reading the known people moved the chronicle revision");
        }

        private static void Purity(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            var (y, d) = YearDay(At(40));
            Log_(comp.chronicle, E(1, "LW_Rebellion", s, b, "Ashford rose up.", 40), E(2, "LW_LeaderChanged", s, null, "S has a new leader: Mara succeeds Old.", 30),
                E(3, "LW_SettlementCaptured", b, s, "B captured Dunmoor.", 20, Id0 + 150));
            AddLegend(comp, Legend(1, LegendKind.Fall, y, d, s, b, detail: "Conquered"));
            comp.wars.Add(WarOf(1, s, b, Id0 + 150, battles: 2));
            var unchanged = WarHistoryChecks.CaptureReadState(comp);
            int ids = comp.IdHighWater, revision = comp.chronicle.Revision, legends = comp.legends.Count, nextLegend = comp.nextLegendId;
            var first = Card(comp, s).Rendered();
            for (int i = 0; i < 3; i++) Expect(Card(comp, s).Rendered().SequenceEqual(first), "two reads of the same state differ");
            Dialog_FactionProfile.Sections(Card(comp, s));
            Page_Wars.WarTip(comp, comp.wars[0]);
            Expect(unchanged(), "a read changed live state (random state, ids, chronicle, wars, selection, letters or digest)");
            Expect(comp.IdHighWater == ids && comp.chronicle.Revision == revision && comp.legends.Count == legends && comp.nextLegendId == nextLegend, "a read issued an id or changed the log");

            // The derived layer is cached: repeated reads build it once, a revision or a log swap builds it again.
            int builds = FactionProfile.DerivedBuilds;
            Card(comp, s);
            Card(comp, s);
            Expect(FactionProfile.DerivedBuilds == builds, "the derived layer was rebuilt with nothing changed");
            // The live layer is not: a battle and a grudge show on the next read with no revision bump.
            string before = string.Join("\n", Card(comp, s).Wars.Select(l => l.text));
            comp.wars[0].AddScore(b.loadID, 400f);
            string afterBattle = string.Join("\n", Card(comp, s).Wars.Select(l => l.text));
            Expect(afterBattle != before && afterBattle.Contains("3 battles") && afterBattle.Contains("favours " + b.Name), "a battle did not show on the next read");
            var fs = comp.ExistingStateFor(s);
            if (fs != null)
            {
                string enemyBefore = Card(comp, s).Enemy?.text;
                fs.grievances.Add(new Grievance { otherFactionId = b.loadID, amount = 9f, reason = "plundered Oakhold", sinceTicks = SimClock.Now });
                Expect(Card(comp, s).Enemy?.text != enemyBefore && Card(comp, s).Enemy?.text.Contains("Oakhold") == true, "a grievance did not show on the next read");
                fs.grievances.Clear();
            }
            Expect(FactionProfile.DerivedBuilds == builds, "the live layer rebuilt the derived one");
            Expect(comp.chronicle.Revision == revision, "the live reads changed the revision");
            comp.chronicle.Revision++;
            Card(comp, s);
            Expect(FactionProfile.DerivedBuilds == builds + 1, "a revision change did not rebuild the derived layer");
            string origin = Card(comp, s).Origin.text;
            var swapped = new ChronicleLog();
            swapped.Revision = comp.chronicle.Revision;
            comp.chronicle = swapped;
            Expect(Card(comp, s).Origin.text != origin && Card(comp, s).Origin.text == "LW_Profile_OriginNone".Translate().Resolve(), "a log swap with the same revision kept the old derived layer");
            // A legend added is a change too.
            AddLegend(comp, Legend(2, LegendKind.Rise, y, d, s, b, "Ashford", "split"));
            Expect(Card(comp, s).Origin.source == ProfileSource.Legend, "a new legend did not reach the card");
            // An equal-count legend replacement is a change too (the list's identity, not its count).
            var risen = Legend(20, LegendKind.Rise, y + 2, d, s, b, "Ashford", "split");
            comp.legends = new List<LegendRecord> { risen };
            Expect(Card(comp, s).Origin.text == LegendRecords.Render(risen), $"an equal-count legend replacement kept the old derived layer: '{Card(comp, s).Origin.text}'");
            // Holdings move without a revision bump: the Now section follows the next read.
            CompSettlementLife held = null;
            foreach (CompSettlementLife town in ChroniclePage.LiveSettlements())
                if (town.Settlement?.Faction != null && Live(comp).Contains(town.Settlement.Faction)) { held = town; break; }
            if (Precondition(held != null, "no live faction holds a town to stage a holding change"))
            {
                float savedPop = held.population;
                string nowBefore = string.Join("\n", Card(comp, held.Settlement.Faction).Present.Select(l => l.text));
                held.population += 137f;
                string nowAfter = string.Join("\n", Card(comp, held.Settlement.Faction).Present.Select(l => l.text));
                held.population = savedPop;
                Expect(nowAfter != nowBefore, "a holding change did not show on the next read");
            }
            // A repaint refreshes the live data even on the same tick (a paused dialog).
            var stale = new Dialog_FactionProfile(s);
            PaintDialog(stale);
            string warBefore = string.Join("\n", stale.Shown.Wars.Select(l => l.text));
            comp.wars[0].AddScore(b.loadID, 100f);
            PaintDialog(stale);
            string warAfter = string.Join("\n", stale.Shown.Wars.Select(l => l.text));
            Expect(warAfter != warBefore && warAfter.Contains("favours " + b.Name), $"a same-tick battle did not reach a repaint of the open card: '{warBefore}' -- '{warAfter}'");
            // A warmed card reuses the same model across input and unchanged painting passes.
            var warmed = new Dialog_FactionProfile(s);
            PaintDialog(warmed);
            int built = FactionProfile.Builds;
            var stack2 = Find.WindowStack;
            var saved2 = (Event.current, stack2.currentlyDrawnWindow, warmed.windowRect);
            try
            {
                warmed.windowRect = new Rect(0f, 0f, 640f, 660f);
                stack2.currentlyDrawnWindow = warmed;
                foreach (EventType type in new[] { EventType.Layout, EventType.MouseDown, EventType.MouseUp, EventType.MouseDrag, EventType.Ignore, EventType.KeyDown })
                {
                    Event.current = new Event { type = type, mousePosition = new Vector2(320f, 300f) };
                    warmed.DoWindowContents(warmed.windowRect.ContractedBy(Window.StandardMargin).AtZero());
                }
                Expect(FactionProfile.Builds == built, $"a non-painting pass rebuilt the card ({FactionProfile.Builds - built} builds for 6 passes)");
                Event.current = new Event { type = EventType.Repaint, mousePosition = new Vector2(-1f, -1f) };
                warmed.DoWindowContents(warmed.windowRect.ContractedBy(Window.StandardMargin).AtZero());
                Expect(FactionProfile.Builds == built, $"an unchanged repaint rebuilt the card ({FactionProfile.Builds - built} builds)");
                comp.chronicle.Revision++;
                warmed.DoWindowContents(warmed.windowRect.ContractedBy(Window.StandardMargin).AtZero());
                Expect(FactionProfile.Builds == built + 1, "a new chronicle revision did not refresh the open card");
            }
            finally { (Event.current, stack2.currentlyDrawnWindow, warmed.windowRect) = saved2; }
        }

        /// <summary>A faction with settlements in orbit only: the card counts them and does not call its people and strength zero; a town on the surface brings the numbers back.</summary>
        private static void Orbital(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            if (Find.WorldGrid.Orbit is not { } orbit)
            {
                Log.Message("[LivingWorld:test] faction profile: no orbit in this world, the orbital holdings are not checked");
                return;
            }
            string Now() => string.Join("\n", Card(comp, c).Present.Select(l => l.text));
            List<Settlement> all = Find.WorldObjects.Settlements;
            var towns = ChroniclePage.LiveSettlements().Where(t => t.Settlement.Faction == c).ToList();
            if (!Precondition(towns.Count > 0, $"{c.Name} holds no town on the surface")) return;
            string unknown = "LW_Faction_StrengthUnknown".Translate().Resolve(), before = Now();
            var orbital = new List<Settlement>();
            try
            {
                foreach (int tile in new[] { 0, 1 })
                {
                    var town = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
                    town.SetFaction(c);
                    town.Tile = new PlanetTile(tile, orbit);
                    orbital.Add(town);
                }
                all.Add(orbital[0]);
                Expect(Now() == before, $"a settlement in orbit changed the numbers of a faction with towns: '{Now()}'");
                foreach (CompSettlementLife town in towns) town.initialized = false;
                Expect(Now().Contains("1 settlement in orbit") && Now().Contains(unknown), $"the card of a faction in orbit reads '{Now()}'");
                all.Add(orbital[1]);
                Expect(Now().Contains("2 settlements in orbit") && !Now().Contains("0 people") && !Now().Contains("LW_Faction_Strength".Translate(0).Resolve()),
                    $"the card of a faction in orbit reads '{Now()}'");
                all.RemoveAll(orbital.Contains);
                Expect(Now().Contains("0 settlements, 0 people") && !Now().Contains(unknown), $"the card of a faction without any settlement reads '{Now()}'");
            }
            finally
            {
                foreach (CompSettlementLife town in towns) town.initialized = true;
                all.RemoveAll(orbital.Contains);
            }
            Expect(Now() == before, "the card did not come back");
        }

        /// <summary>A faction another mod took out of the game, while a settlement and our state still name it: Relations has no row for it, whose click its card would refuse.</summary>
        private static void RemovedFaction(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            var gone = new Faction { def = c.def, loadID = Id0 + 900, Name = "The Removed" };
            var state = new FactionState { factionId = gone.loadID, faction = gone };
            var town = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            town.SetFaction(gone);
            List<Settlement> all = Find.WorldObjects.Settlements;
            List<Faction> before = Page_Relations.Roster(comp);
            Expect(before.Contains(s) && before.Contains(b) && before.Contains(c), "Relations has no row for a living faction");
            try
            {
                all.Add(town);
                comp.factionStates.Add(state);
                Expect(Page_Relations.Roster(comp).SequenceEqual(before), "Relations has a row for a faction that is no longer in the game");
            }
            finally
            {
                comp.factionStates.Remove(state);
                all.Remove(town);
            }
        }

        private static void CauseRegression(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            // An aggressor without a ruler vow against the target and without a claim on its towns (the order of CauseFor), then grudge > 20.
            FactionState agg = null, def = null;
            foreach (FactionState x in comp.livingStates)
                foreach (FactionState y in comp.livingStates)
                    if (agg == null && x != y && x.faction != null && y.faction != null && !x.GoalAgainst(y.faction) && !Claims.Against(x, y.faction)) (agg, def) = (x, y);
            if (!Precondition(agg != null, "no pair without a ruler vow or claim to stage a grudge cause")) return;
            var saved = agg.grievances.ToList();
            try
            {
                agg.grievances.Clear();
                string plain = "LW_WarCause_Grudge".Translate(def.faction.Name).Resolve();
                string Cause() => Diplomacy.CauseFor(comp, agg, def, out _);
                var wars = comp.wars.Count;
                var unchanged = WarHistoryChecks.CaptureReadState(comp);

                // Staged through AddGrudge with the real translated text, as Military does.
                string plunder = "LW_Grudge_Plundered".Translate("Oakhold").Resolve();
                Diplomacy.AddGrudge(agg, def.faction, 25f, plunder);
                Expect(Precondition(Diplomacy.GrudgeAgainst(agg, def.faction) > 20f, "the staged grudge is not above 20"), "grudge precondition");
                string cause = Cause();
                Expect(cause == "LW_WarCause_GrudgeBecause".Translate(def.faction.Name, plunder).Resolve() && cause.Contains("plundered Oakhold") && cause.Contains("most recently"),
                    $"a plunder grudge gives the cause '{cause}'");
                Expect(!cause.Contains(FactionProfile.DateAt(agg.grievances[0].sinceTicks)), "the reason was paired with the date the grudge began");

                // The reason is the latest one (AddGrudge overwrites it).
                Diplomacy.AddGrudge(agg, def.faction, 1f, "LW_Grudge_Plundered".Translate("Pell").Resolve());
                Expect(Cause().Contains("plundered Pell") && !Cause().Contains("Oakhold"), "the cause did not carry the latest reason");

                // First person: kept as the old label. The grudge of the target is held about "us".
                agg.grievances.Clear();
                Diplomacy.AddGrudge(agg, def.faction, 25f, "LW_Grudge_DeclaredWar".Translate().Resolve());
                Expect(Cause() == plain, $"a first-person reason gave '{Cause()}'");
                // Blank, and a reason of no known shape (another language, another key): the old label.
                foreach (string reason in new[] { "", null, "killed our warlord Mara", "plunder of Oakhold", "plundered" })
                {
                    agg.grievances.Clear();
                    Diplomacy.AddGrudge(agg, def.faction, 25f, reason);
                    Expect(Cause() == plain, $"the reason '{reason}' gave '{Cause()}' instead of the old label");
                }
                // The match itself (R2): the translated first-person declaration is rejected first even when it opens
                // with the plunder's own words; a town-first template matches on its fixed side; a reason missing a fixed
                // side, and a template with no fixed side at all, fall back to the old label.
                const string Mark = "\u0001";
                string Declared = "LW_Grudge_DeclaredWar".Translate().Resolve();
                Expect(!Diplomacy.IsThirdPersonReason("plundered and declared war on us", "plundered " + Mark, "plundered and declared war on us"),
                    "a translated first-person declaration sharing the plunder's opening words was read as a plunder");
                Expect(Diplomacy.IsThirdPersonReason("Harrow Falls was plundered by enemies", Mark + " was plundered by enemies", Declared),
                    "a town-first plunder template always fell back");
                Expect(!Diplomacy.IsThirdPersonReason("plundered Oakhold", "plundered " + Mark + " and burned the hall", Declared),
                    "a reason missing the template's fixed side was read as a plunder");
                Expect(!Diplomacy.IsThirdPersonReason("anything at all", Mark, Declared), "a template with no fixed side matched every reason");
                // Below the threshold: no grudge cause at all.
                agg.grievances.Clear();
                Diplomacy.AddGrudge(agg, def.faction, 15f, plunder);
                Expect(!Cause().Contains("old grudge"), "a grudge of 15 gave a grudge cause");
                Expect(comp.wars.Count == wars && unchanged(), "CauseFor changed state or drew random numbers");
            }
            finally
            {
                agg.grievances.Clear();
                agg.grievances.AddRange(saved);
            }
        }

        private static void UiFlow(LivingWorldComponent comp, Faction s, Faction b, Faction c)
        {
            // Review 03 disputed under the operating rule of 2026-11-26: the stock close X's hover sound is a vanilla
            // widget behaviour and accepted; our own sounds stay silent, the X stays clickable, and OUR reads draw no RNG.
            var hover = new Dialog_FactionProfile(s);
            Expect(hover.doCloseX && hover.soundAppear == null && hover.soundClose == null, "the card lost its close X or kept a sound of its own");
            var unchangedHover = WarHistoryChecks.CaptureReadState(comp);
            var hoverStack = Find.WindowStack;
            var savedHover = (Event.current, hoverStack.currentlyDrawnWindow, hover.windowRect);
            try
            {
                hover.windowRect = new Rect(200f, 200f, 640f, 660f);
                hoverStack.currentlyDrawnWindow = hover;
                Event.current = new Event { type = EventType.Repaint, mousePosition = new Vector2(hover.windowRect.xMax - 13f, hover.windowRect.y + 13f) };
                hover.WindowOnGUI();
                Verse.Sound.MouseoverSounds.ResolveFrame();
            }
            finally { (Event.current, hoverStack.currentlyDrawnWindow, hover.windowRect) = savedHover; }
            Card(comp, s);
            Expect(unchangedHover(), "reading the card advanced the random state");

            // The strip under a row's details, for every combination of the two buttons: nothing overlaps the relations text or the other button.
            var inner = new Rect(6f, 6f, 930f, 90f);
            float rx = 626f;
            foreach (bool diplomacy in new[] { false, true })
                foreach (bool profile in new[] { false, true })
                    foreach (float details in new[] { 96f, 112f, 128f })
                    {
                        Page_Factions.StripRects(inner, rx, details, diplomacy, profile, out Rect rel, out Rect dip, out Rect prof);
                        string what = $"diplomacy {diplomacy}, profile {profile}, details {details}";
                        if (diplomacy || profile) Expect(rel.yMax <= Mathf.Min(diplomacy ? dip.y : float.MaxValue, profile ? prof.y : float.MaxValue), $"the relations text reaches the button strip ({what})");
                        else Expect(rel.yMax == details, $"the strip was kept with no button ({what})");
                        if (diplomacy && profile) Expect(!dip.Overlaps(prof) && prof.xMax <= dip.x && prof.x >= rx, $"the buttons overlap or leave the column ({what})");
                        if (profile && !diplomacy) Expect(prof == dip, $"the Profile button alone does not take Diplomacy's place ({what})");
                        foreach (Rect r in new[] { dip, prof }) Expect(r.xMax <= inner.xMax && r.x >= rx, $"a button leaves the column ({what})");
                    }

            // The real controls lead here: the Factions row's Profile button, the desk header's link, the Wars names.
            var tabButton = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var tab = (MainTabWindow_Chronicle)tabButton?.TabWindow;
            var pages = tab == null ? null : HarmonyLib.Traverse.Create(tab).Field("pages").GetValue<List<ChroniclePage>>();
            var factionsPage = pages?.OfType<Page_Factions>().FirstOrDefault();
            var warsPage = pages?.OfType<Page_Wars>().FirstOrDefault();
            if (!Precondition(tab != null && factionsPage != null && warsPage != null, "the chronicle tab has no Factions or Wars page")) return;
            var allCards = new Rect(0f, 0f, 930f, 100000f); // the page draws only the cards in view
            comp.wars.Add(WarOf(60, s, b, -1, battles: 1));
            string profileLabel = "LW_Profile_Button".Translate().Resolve();
            using (var spy = new UiTour.ProfileGuiSpy())
            {
                spy.Render(() => factionsPage.Draw(allCards));
                Rect? profRect = spy.ButtonAfter(profileLabel, s.Name);
                if (!Precondition(profRect != null, "the Factions row drew no Profile button for the subject")) return;
                // The relation text and the DLC rows still lay out around the buttons: no multi-line row text overlaps a button.
                foreach (var e in spy.Events)
                    if (e.kind == "button")
                        foreach (var l in spy.Events)
                            if (l.kind == "label" && l.text != null && l.text.Contains('\n') && l.rect.Overlaps(e.rect))
                                Expect(false, "the relations text overlaps a button");
                foreach (FactionState fs in comp.factionStates)
                {
                    if (fs?.faction == null || !FactionNews.IsLive(comp, fs.faction)) continue;
                    if (Dlc.Faiths && Faiths.FactionLine(fs) is string faith)
                        Expect(spy.Events.Any(e => e.kind == "label" && e.text == faith), "the faiths row is missing from the Factions page");
                    if (Dlc.Xenotypes && Peoples.FactionLine(fs) is string peoples)
                        Expect(spy.Events.Any(e => e.kind == "label" && e.text == peoples), "the peoples row is missing from the Factions page");
                }
                spy.ClickAt(profRect.Value, () => factionsPage.Draw(allCards));
                var opened = Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().ToList();
                Expect(opened.Count == 1, $"{opened.Count} cards opened by the row's Profile button");
                // The opened card is the subject's: defeating the faction closes the open card on the next repaint.
                if (opened.Count == 1)
                {
                    s.defeated = true;
                    try { PaintDialog(opened[0]); Expect(!Find.WindowStack.Windows.Contains(opened[0]), "the defeated faction's card stayed open"); }
                    finally { s.defeated = false; }
                }
                // Diplomacy off: its button is gone, the Profile button stays.
                bool savedDip = LivingWorldMod.Settings.simulateDiplomacy;
                try
                {
                    LivingWorldMod.Settings.simulateDiplomacy = false;
                    spy.Render(() => factionsPage.Draw(allCards));
                    string dipLabel = "LW_Dipl_Button".Translate().Resolve();
                    Expect(spy.Events.All(e => e.kind != "button" || e.text != dipLabel), "the Diplomacy button showed with the diplomacy off");
                    Expect(spy.ButtonAfter(profileLabel, s.Name) != null, "the Profile button vanished with the diplomacy off");
                }
                finally { LivingWorldMod.Settings.simulateDiplomacy = savedDip; }
            }
            // The desk header's link opens the card too.
            using (var spy = new UiTour.ProfileGuiSpy())
            {
                var desk = new Dialog_Diplomacy(s, () => true);
                void DrawDesk()
                {
                    desk.windowRect = new Rect(0f, 0f, desk.InitialSize.x, desk.InitialSize.y);
                    desk.DoWindowContents(new Rect(0f, 0f, desk.InitialSize.x - 30f, desk.InitialSize.y - 30f));
                }
                spy.Render(DrawDesk);
                Rect? dipProf = spy.ButtonOnly(profileLabel);
                if (!Precondition(dipProf != null, "the desk header drew no Profile button")) return;
                spy.ClickAt(dipProf.Value, DrawDesk);
                Expect(Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().Count() == 1, "the desk header's link did not open the card");
                foreach (var w in Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().ToList()) Find.WindowStack.TryRemove(w, doCloseSound: false);
            }
            // The Wars row's live names open the card; a defeated one stays inert.
            using (var spy = new UiTour.ProfileGuiSpy())
            {
                var body2 = new Rect(0f, 0f, 930f, 620f);
                spy.Render(() => warsPage.Draw(body2));
                Rect? nameRect = spy.InvisibleAfter(s.Name);
                if (!Precondition(nameRect != null, "the Wars row drew no name button for the subject")) return;
                spy.ClickAt(nameRect.Value, () => warsPage.Draw(body2));
                var openedByName = Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().ToList();
                Expect(openedByName.Count == 1, "the Wars name did not open the card");
                Expect(openedByName.Count == 1 && openedByName[0].Subject == s, $"the Wars name opened {openedByName.Count} card(s), not the subject's");
                foreach (var w in Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().ToList()) Find.WindowStack.TryRemove(w, doCloseSound: false);
                // A defeated side first in its row (A inert, B live): the control fails on A even though B's button responds.
                comp.wars.Add(WarOf(61, b, s, -1, battles: 1));
                b.defeated = true;
                try
                {
                    spy.Render(() => warsPage.Draw(body2));
                    Expect(spy.InvisibleAfter(b.Name) == null, "an inert faction's name stayed clickable or borrowed its row-mate's button");
                    Expect(spy.InvisibleAfter(s.Name) != null, "the live name lost its button beside an inert row-mate");
                }
                finally { b.defeated = false; }
            }
            comp.wars.Clear();

            // The spy matches a control only inside its own row: a name of another row never lends its button.
            using (var spy = new UiTour.ProfileGuiSpy())
            {
                var rowA = new Rect(0f, 0f, 400f, 60f);
                var rowB = new Rect(0f, 64f, 400f, 60f);
                var rowC = new Rect(0f, 128f, 400f, 60f);
                var rowD = new Rect(0f, 192f, 400f, 60f);
                var pRect = new Rect(300f, 88f, 90f, 26f);
                var cRect = new Rect(0f, 128f, 200f, 22f);
                var dRect = new Rect(0f, 192f, 200f, 22f);
                spy.Events.Add(("section", rowA, null));
                spy.Events.Add(("label", new Rect(0f, 0f, 200f, 22f), "Twin"));
                spy.Events.Add(("section", rowB, null));
                spy.Events.Add(("label", new Rect(0f, 64f, 200f, 22f), "Other"));
                spy.Events.Add(("button", pRect, "P"));
                spy.Events.Add(("section", rowC, null));
                spy.Events.Add(("invisible", cRect, null));
                spy.Events.Add(("section", rowD, null));
                spy.Events.Add(("label", dRect, "Solo"));
                spy.Events.Add(("invisible", dRect, null));
                Expect(spy.ButtonAfter("P", "Other") == pRect, "the row's own button was not found");
                Expect(spy.ButtonAfter("P", "Twin") == null, "a button was matched to a name of another row");
                Expect(spy.InvisibleAfter("Solo") == dRect, "the row's own invisible button was not found");
                Expect(spy.InvisibleAfter("Other") == null && spy.InvisibleAfter("Twin") == null, "an invisible button was matched to a name of another row");
                // An inert name never borrows its row-mate's live button (N6): A defeated, B live in the same row.
                var rowE = new Rect(0f, 256f, 400f, 60f);
                var inertName = new Rect(0f, 256f, 100f, 22f);
                var liveName = new Rect(120f, 256f, 100f, 22f);
                var liveButton = new Rect(120f, 256f, 80f, 22f);
                spy.Events.Add(("section", rowE, null));
                spy.Events.Add(("label", inertName, "Inert"));
                spy.Events.Add(("label", liveName, "Live"));
                spy.Events.Add(("invisible", liveButton, null));
                Expect(spy.InvisibleAfter("Inert") == null, "an inert name was matched to its row-mate's live button");
                Expect(spy.InvisibleAfter("Live") == liveButton, "the live name lost its own button");
            }
            // The largest town's name opens its story, one page however often it is asked.
            ProfileLine seat = null;
            foreach (Faction f in Live(comp))
                seat ??= Card(comp, f).Present.Find(l => l.target == ProfileTargetKind.Settlement);
            if (Precondition(seat != null, "no live faction holds a town to link to"))
            {
                bool opened = Dialog_FactionProfile.Activate(seat) && Dialog_FactionProfile.Activate(seat);
                var stories = Find.WindowStack.Windows.OfType<Dialog_TownStory>().ToList();
                Expect(opened && stories.Count == 1 && stories[0].Tile == LivingWorldComponent.WorldObjectById(seat.targetId)?.Tile, $"the town's name opened {stories.Count} stories, not its own");
                foreach (var w in stories) Find.WindowStack.TryRemove(w, doCloseSound: false);
                Expect(!Dialog_FactionProfile.Activate(new ProfileLine { text = "gone", target = ProfileTargetKind.Settlement, targetId = int.MaxValue }), "a town that is gone still opened something");
            }
            // The button opens the card; a faction that is not live gets none.
            Expect(Dialog_FactionProfile.Open(s), "Open refused a live faction");
            var open = Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().ToList();
            Expect(open.Count == 1, $"{open.Count} cards open after one Open");
            Expect(Dialog_FactionProfile.Open(s) && Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().Count() == 1, "opening the same card twice stacked two");
            foreach (var w in open) Find.WindowStack.TryRemove(w, doCloseSound: false);
            // Its own guard: the live faction, a ghost of another registry, a defeated one.
            var dialog = new Dialog_FactionProfile(s);
            Expect(dialog.StillLive(), "the card of a live faction is not live");
            var ghost = new Faction { def = s.def, loadID = 987654 };
            Expect(!Dialog_FactionProfile.Open(ghost) && !new Dialog_FactionProfile(ghost).StillLive(), "a faction that is not on the registry got a card");
            Expect(Find.WindowStack.Windows.OfType<Dialog_FactionProfile>().Count() == 0, "a refused card was opened");
            s.defeated = true;
            try { Expect(!dialog.StillLive() && !Dialog_FactionProfile.Open(s), "the card of a defeated faction stayed open"); }
            finally { s.defeated = false; }
            Expect(dialog.StillLive(), "the guard did not come back with the faction");
            // The sections the dialog draws: the headings in order, none empty.
            var sections = Dialog_FactionProfile.Sections(Card(comp, s));
            Expect(sections.Count >= 3 && sections.All(x => x.lines.Count > 0 && x.lines.All(l => !l.text.NullOrEmpty())), "the card has an empty section or line");
            Expect(sections[0].head == "Origin" && sections[1].head == "Rulers on record", $"the card starts with '{sections[0].head}', '{sections[1].head}'");
        }
    }
}
