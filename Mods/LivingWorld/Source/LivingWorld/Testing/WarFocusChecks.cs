using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>War-focus census/features: census is an observer (reads <see cref="LivingWorldComponent.wars"/> and retained chronicle
    /// only, no RNG, no save key), barred at a relevant public case per measure in two of three fixed seeds over 30 live days.</summary>
    internal static class WarFocusChecks
    {
        private const string Tag = "[LivingWorld:census] war-focus";

        /// <summary>Entries that are an attack on a town (the "repeated attacks" measure).</summary>
        private static readonly HashSet<string> Attacks = new()
        {
            "LW_SettlementPlundered", "LW_SettlementCaptured", "LW_SettlementReclaimed", "LW_SettlementRazed", "LW_AttackRepelled",
        };

        private static readonly List<string> problems = new();
        private static int runs;

        internal static void Register()
        {
            if (AutoTest.Plan != "war-focus") return;
            // The protocol asks for 48 h travel limits; the harness pins other plans to 24 h (Testing/AutoTest.cs),
            // so the census restores them here — in memory, before world generation.
            LivingWorldMod.Stored.warBandMaxHours = 48f;
            LivingWorldMod.Stored.merchantMaxHours = 48f;
            AutoTest.OnBegin.Add(AssertSetup);
            AutoTest.Hourly.Add(CensusSample);
            AutoTest.Checks.Add(EndOfRun);
        }

        internal static string Seed => Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") ?? "livingworld";

        private static void Report(string line) => Log.Message($"{Tag} seed={Seed} tick={Find.TickManager.TicksGame} {line}");

        // ---- state ---------------------------------------------------------------------------------

        private static bool setupDone;
        private static string setupProblem;
        private static int lastLiveDay = -1, liveDays;
        private static Counts peak, last;

        internal readonly record struct Counts(int Wars, int Linked2, int Repeats, int TileReuse);

        // ---- setup (the protocol: three fixed seeds, 30 days, Busy, cap 40, 48 h travel) --------------

        private static void AssertSetup()
        {
            if (setupDone) return;
            setupDone = true;
            try
            {
                LivingWorldSettings s = LivingWorldMod.Settings;
                LivingWorldSettings stored = LivingWorldMod.Stored;
                WorldInfo info = Find.World?.info;
                Report($"setup plan={AutoTest.Plan} days={AutoTest.Days} traffic={s.worldTraffic} visitors={(s.npcVisitors ? "on" : "off")} " +
                    $"history={stored.historyYears} coverage={info?.planetCoverage ?? -1f} difficulty={Find.Storyteller?.difficultyDef?.defName} " +
                    $"storyteller={Find.Storyteller?.def?.defName} cap={s.maxParties} warBandMaxHours={stored.warBandMaxHours} merchantMaxHours={stored.merchantMaxHours}");
                List<string> bad = new();
                if (info == null || info.seedString != Seed) bad.Add($"seed {info?.seedString} != {Seed}");
                if (info != null && !Mathf.Approximately(info.planetCoverage, 0.3f)) bad.Add($"coverage {info?.planetCoverage} != 0.3");
                if (Find.Storyteller?.def != StorytellerDefOf.Cassandra || Find.Storyteller?.difficultyDef?.defName != "Rough") bad.Add("storyteller/difficulty not Cassandra/Rough");
                if (stored.historyYears != 2) bad.Add($"history {stored.historyYears} != 2");
                if (s.worldTraffic != WorldTraffic.Busy) bad.Add($"traffic {s.worldTraffic} != Busy");
                if (!s.npcVisitors) bad.Add("visitors off");
                if (s.maxParties != 40) bad.Add($"cap {s.maxParties} != 40");
                if (stored.warBandMaxHours != 48f || stored.merchantMaxHours != 48f) bad.Add($"travel limits {stored.warBandMaxHours}/{stored.merchantMaxHours} != 48/48");
                if (AutoTest.Days != 30) bad.Add($"days {AutoTest.Days} != 30");
                if (bad.Count > 0) setupProblem = "setup: " + string.Join("; ", bad);
            }
            catch (Exception e)
            {
                setupProblem = "setup failed: " + e.Message;
                Log.Error("[LivingWorld:census] war-focus setup failed: " + e);
            }
        }

        // ---- sampling ------------------------------------------------------------------------------

        private static void CensusSample()
        {
            if (SimClock.InHistory) return;
            try
            {
                int day = Find.TickManager.TicksGame / GenDate.TicksPerDay;
                if (day == lastLiveDay) return;
                lastLiveDay = day;
                liveDays++;
                last = Measure(LivingWorldComponent.Instance);
                // Each maximum is tracked independently: the peak of one counter is not the peak of another.
                peak = new Counts(Math.Max(peak.Wars, last.Wars), Math.Max(peak.Linked2, last.Linked2),
                    Math.Max(peak.Repeats, last.Repeats), Math.Max(peak.TileReuse, last.TileReuse));
                if (liveDays % 5 == 0 || liveDays == 1)
                    Report($"day={liveDays} wars={last.Wars} linked2={last.Linked2} repeats={last.Repeats} tileReuse={last.TileReuse}");
            }
            catch (Exception e) { problems.Add("census sample failed: " + e.Message); }
        }

        /// <summary>The four counters over the retained records only (no writes, no RNG, no ids), attributing linked events and
        /// repeats per war and per town, with tile reuse counting two distinct town identities on one tile.</summary>
        internal static Counts Measure(LivingWorldComponent comp)
        {
            if (comp?.wars == null || comp.chronicle?.entries == null) return default;
            var entries = comp.chronicle.entries;
            int linked2 = 0, repeats = 0;
            foreach (War w in comp.wars)
            {
                if (w == null) continue;
                bool joined = FactionProfile.IsJoinWar(comp, w);
                (long from, long to) = WarFocus.Window(w);
                int successorId = WarFocus.SuccessorWarId(comp, w);
                int linked = 0;
                var attacked = new Dictionary<int, int>();
                foreach (ChronicleEntry e in entries)
                {
                    if (!WarFocus.IsOwnRecord(e, w, joined, from, to, successorId)) continue;
                    linked++;
                    if (Attacks.Contains(e.defName) && e.worldObjectId >= 0)
                    {
                        attacked.TryGetValue(e.worldObjectId, out int n);
                        attacked[e.worldObjectId] = n + 1;
                    }
                }
                if (linked >= 2) linked2++;
                foreach (int n in attacked.Values)
                    if (n >= 2) { repeats++; break; }
            }
            var townsByTile = new Dictionary<PlanetTile, HashSet<int>>();
            foreach (ChronicleEntry e in entries)
            {
                if (e == null || e.worldObjectId < 0 || !Attacks.Contains(e.defName) || !e.tile.Valid) continue;
                if (!townsByTile.TryGetValue(e.tile, out var set)) townsByTile[e.tile] = set = new HashSet<int>();
                set.Add(e.worldObjectId);
            }
            return new Counts(comp.wars.Count, linked2, repeats, townsByTile.Values.Count(s => s.Count >= 2));
        }

        private static IEnumerable<string> EndOfRun()
        {
            runs++;
            var comp = TraceContext.Live;
            if (comp == null) problems.Add("war-focus census: no live component at the end of the run");
            else
            {
                Counts now = Measure(comp);
                Report($"when=end wars={now.Wars} linked2={now.Linked2} repeats={now.Repeats} tileReuse={now.TileReuse} " +
                    $"peakWars={peak.Wars} peakLinked2={peak.Linked2} peakRepeats={peak.Repeats} peakTileReuse={peak.TileReuse} liveDays={liveDays} entries={comp.chronicle?.Count ?? -1}");
            }
            if (setupProblem != null) problems.Add(setupProblem);
            if (runs != 1) problems.Add($"war-focus census: expected one read at the end of the run, ran {runs}");
            return problems;
        }
    }
}
namespace LivingWorld.Testing
{
/// <summary>Every fixture is isolated (own chronicle log, credit ledger and war list, swapped in and restored in a
/// finally) and every assertion is an exact outcome; a fixture that cannot establish its precondition says so loudly.</summary>
internal static class WarFocusFeature
{
    private const string Tag = "[LivingWorld:census] war-focus";
    private static readonly List<string> problems = new();
    private static readonly List<string> skips = new();

    // The staged peoples and wars (ids far above any live loadID, so no collision can ever reach a genuine record).
    private const int FA = 910001, FB = 910002, FC = 910003, FD = 910004, FE = 910005;
    private const int WMain = 920001, WEnded = 920002, WJoin = 920003, WSilent = 920004, WCause = 920005, WClaim = 920006, WQuiet = 920007, WRaze = 920009;
    // The rematch pair shares one cause with the war before it: production allocates war and chronicle ids from one
    // counter, so the boundary records sit in id order — old war < peace < rematch < attack.
    private const int WBefore = 920008, WAfter = 930100;
    private const int F1 = 950001, F2 = 950002, F3 = 950003, F4 = 950004, F5 = 950005, F6 = 950006, F7 = 950007, F8 = 950008, F9 = 950009;

    internal static void Register()
    {
        if (AutoTest.Plan != "war-focus") return;
        AutoTest.Checks.Add(delegate
        {
            var comp = LivingWorldComponent.Instance;
            if (comp == null) { problems.Add("WF: no component at end of run."); return problems; }
            StagedFixture fx;
            try { fx = StagedFixture.Build(comp); }
            catch (Exception e) { problems.Add($"WF: fixture could not be staged: {e.Message}"); return problems; }
            try
            {
                fx.Use(comp);
                TimelineIsTheCauseJoin(fx);
                RepeatedAttacksAndCauseTown(fx);
                ReliefSitsBesideTheGap(fx, comp);
                ReliefDeedsAreRetainedAfterPruning(fx, comp);
                ReliefDeedsNeedTheirOwnWarEvidence(fx, comp);
                DeedStaysSuppressedAfterJoinPrune(fx, comp);
                ClaimIsReadLiveAndNotTheOwner(fx, comp);
                ReliefFollowsTheLedgerWithoutResets(fx, comp);
                JoinAndPeaceAreLabelled(fx);
                EndingGatesOnEndedAndGapCounts(fx);
                RematchBoundaryIsTiedById(fx);
                EqualTickRowsAreOrderedById(fx);
                ClickTimeTargetsAreRevalidated(fx, comp);
                ReadingDrawsNothing(fx, comp);
                CensusAttributesPerWar(fx, comp);
                RazedCauseTownDropsTheCachedHolder(fx, comp);
                ArmsChainsAreExactAndCached(fx, comp);
            }
            catch (Exception e) { problems.Add($"WF: a check threw: {e}"); }
            finally { fx.Dispose(comp); }
            foreach (string p in problems) Log.Error($"{Tag} {p}");
            Log.Message($"{Tag} feature-checks problems={problems.Count} skipped={skips.Count}");
            return problems;
        });
    }

    private static void Check(bool condition, string message) { if (!condition) problems.Add(message); }
    private static void Skip(string reason) { skips.Add(reason); Log.Message($"{Tag} SKIP: {reason}"); }

    /// <summary>The staged wars and log for the UI tour (its preview page draws them; nothing is staged into the live world).</summary>
    internal static WarFocusFixture Fixture()
    {
        var comp = LivingWorldComponent.Instance ?? throw new InvalidOperationException("SKIP war focus: no live world");
        var fx = StagedFixture.Build(comp);
        // The tour clicks the gone town's repeated row: its recorded place and the tile the records place it on.
        return new WarFocusFixture(fx.Wars, fx.Log, fx.Credits, fx.RealTown, 930015, fx.RealTown.ID + 900007, fx.ReplTile);
    }

    /// <summary>The isolated fixture: live towns, staged wars, a sorted chronicle log and a credit ledger — none of
    /// them a live collection; reads swap the fixture in and restore it (see Use/Dispose).</summary>
    private sealed class StagedFixture
    {
        internal List<War> Wars = new();
        internal ChronicleLog Log = new();
        internal List<SiegeCredit> Credits = new();
        internal Settlement RealTown, ClaimTown;
        internal PlanetTile ReplTile = PlanetTile.Invalid;
        internal bool ClaimTownUsable;
        internal int NowTicks => (int)SimClock.Now;
        internal long Offset => SimClock.TicksAbs - SimClock.Now;
        internal int At(int daysAgo) => (int)(Offset + SimClock.Now - daysAgo * GenDate.TicksPerDay);

        internal ChronicleEntry Entry(int id, int causeId, string def, int fa, int fb, int ticksAbs, int wo = -1,
            PlanetTile tile = default, string place = null, string text = null)
        {
            // An unplaced entry must not land on world tile 0 (default is a real tile): give it the invalid tile.
            if (tile.Equals(default)) tile = PlanetTile.Invalid;
            var e = new ChronicleEntry { id = id, causeId = causeId, defName = def, factionA = fa, factionB = fb,
                ticksAbs = ticksAbs, worldObjectId = wo, tile = tile, placeName = place, text = text ?? $"{def} at {place ?? "#" + id}" };
            Log.entries.Add(e);
            return e;
        }

        internal War War(int id, int a, int b, string na, string nb, int startDaysAgo, int chronicleId, int battles,
            bool ended = false, int endDaysAgo = 0) => new()
        {
            id = id, factionA = a, factionB = b, nameA = na, nameB = nb, chronicleId = chronicleId, battles = battles,
            startTicks = NowTicks - startDaysAgo * GenDate.TicksPerDay, ended = ended,
            endTicks = ended ? NowTicks - endDaysAgo * GenDate.TicksPerDay : 0,
        };

        internal static StagedFixture Build(LivingWorldComponent comp)
        {
            var fx = new StagedFixture();
            var active = comp.activeSettlements?.Where(t => t != null && t.Active && t.Settlement != null && t.Settlement.Faction != null).ToList();
            if (active == null || active.Count == 0) throw new InvalidOperationException("no active settlement for the fixture");
            fx.RealTown = active[0].Settlement;
            fx.ClaimTown = active.Select(t => t.Settlement).FirstOrDefault(s => s != fx.RealTown
                && s.GetComponent<CompSettlementLife>() is { Active: true } l && Claims.ClaimantOf(l) >= 0);
            fx.ClaimTownUsable = fx.ClaimTown != null;
            var other = active.Select(t => t.Settlement).FirstOrDefault(s => s != fx.RealTown && s.Tile != fx.RealTown.Tile);
            fx.ReplTile = other?.Tile ?? fx.RealTown.Tile;
            // An id no live object can carry: the click-time cases need a town that is certainly gone.
            int Gone(int n) => fx.RealTown.ID + 900000 + n;

            fx.Wars.Add(fx.War(WMain, FA, FB, "Hill League", "River Compact", 40, 930010, 6));
            fx.Wars.Add(fx.War(WEnded, FB, FD, "River Compact", "Coastal Union", 60, 930050, 1, ended: true, endDaysAgo: 10));
            // The joiner joins on the declaration's own tick, as production does (Diplomacy.cs:440-449).
            fx.Wars.Add(fx.War(WJoin, FC, FA, "Ember Confederation", "Hill League", 40, 930010, 1));
            fx.Wars.Add(fx.War(WSilent, FB, FE, "River Compact", "Ashen Reach", 50, 930060, 0, ended: true, endDaysAgo: 20));
            fx.Wars.Add(fx.War(WCause, FA, FB, "Hill League", "River Compact", 15, 930032, 1));
            fx.Wars.Add(fx.War(WQuiet, FA, FB, "Hill League", "River Compact", 3, 930080, 2));
            if (fx.ClaimTownUsable) fx.Wars.Add(fx.War(WClaim, FA, FB, "Hill League", "River Compact", 5, 930070, 0));

            // The declaration of the main war, and the ally's join under the same declaration on the same tick.
            fx.Entry(930010, -1, "LW_WarDeclared", FA, FB, fx.At(40), text: "Hill League and River Compact declared war.");
            fx.Entry(930012, 930010, "LW_JoinedWar", FC, FA, fx.At(40), text: "Ember Confederation joined the war against Hill League.");
            // Two attacks on the real town (the repeated place); the log keeps its appended-id order (ChronicleLog.Get
            // binary-searches it) and the ticks fall out of that order so the timeline sort has real work to do.
            fx.Entry(930015, 930010, "LW_SettlementCaptured", FA, FB, fx.At(30), wo: fx.RealTown.ID, tile: fx.RealTown.Tile, place: fx.RealTown.Label);
            fx.Entry(930018, 930010, "LW_SettlementPlundered", FA, FB, fx.At(20), wo: fx.RealTown.ID, tile: fx.RealTown.Tile, place: fx.RealTown.Label);
            fx.Entry(930020, 930010, "LW_AttackRepelled", FA, FB, fx.At(20), wo: Gone(7), place: "Ashen Ford");
            // The ally's own capture (shared cause, other pair), a wrong cause, an outside-window row.
            fx.Entry(930022, 930010, "LW_SettlementCaptured", FC, FA, fx.At(25), wo: F2, place: "Ember Watch");
            fx.Entry(930025, 930099, "LW_SettlementPlundered", FA, FB, fx.At(28), wo: F3, place: "False Cause");
            fx.Entry(930028, 930010, "LW_SettlementRazed", FA, FB, fx.At(100), wo: F4, place: "Before The War");
            // The reconquest war: a first attack at F5, then the recorded cause town F6, then a cross-war repeat of F1.
            fx.Entry(930030, 930032, "LW_AttackRepelled", FA, FB, fx.At(14), wo: F5, place: "First Attack");
            fx.Entry(930032, -1, "LW_PlayerTookTown", -1, FD, fx.At(12), wo: F6, place: "Recorded Cause", text: "The Colony took Recorded Cause from Coastal Union.");
            fx.Entry(930034, 930032, "LW_SettlementPlundered", FA, FB, fx.At(11), wo: F1, place: "Ashen Ford");
            fx.Entry(930036, 930032, "LW_SettlementReclaimed", FA, FB, fx.At(9), wo: F6, place: "Recorded Cause");
            // A razed town and its replacement on one tile: two identities, never one repeated attack.
            fx.Entry(930040, 930010, "LW_SettlementRazed", FA, FB, fx.At(18), wo: Gone(7), tile: fx.ReplTile, place: "Old Ford");
            fx.Entry(930041, 930010, "LW_SettlementPlundered", FA, FB, fx.At(8), wo: F8, tile: fx.ReplTile, place: "New Ford");
            // The ended war and its retained peace; the silent ended war with no account at all.
            fx.Entry(930050, -1, "LW_WarDeclared", FB, FD, fx.At(60), text: "River Compact and Coastal Union declared war.");
            fx.Entry(930052, 930050, "LW_PeaceMade", FB, FD, fx.At(10), text: "River Compact and Coastal Union made peace.");
            fx.Entry(930060, -1, "LW_WarDeclared", FB, FE, fx.At(50), text: "River Compact and Ashen Reach declared war.");
            if (fx.ClaimTownUsable)
                fx.Entry(930070, -1, "LW_PlayerTookTown", -1, fx.ClaimTown.Faction.loadID, fx.At(5), wo: fx.ClaimTown.ID, tile: fx.ClaimTown.Tile,
                    place: fx.ClaimTown.Label, text: $"The Colony took {fx.ClaimTown.Label}.");
            // The quiet war: two counted attacks (no gap) and the colony's siege-breaking deed under a cause no other war shares.
            fx.Entry(930080, -1, "LW_WarDeclared", FA, FB, fx.At(3), text: "Hill League and River Compact declared war again.");
            fx.Entry(930082, 930080, "LW_AttackRepelled", FA, FB, fx.At(2), wo: F9, place: "Quiet Field");
            fx.Entry(930084, 930080, "LW_AttackRepelled", FA, FB, fx.At(1), wo: F1, place: "Ashen Ford");
            fx.Entry(930094, 930080, "LW_ColonyBrokeSiege", -1, FA, fx.At(2), place: "Quiet Field",
                text: "The Colony broke the siege of Quiet Field.");
            // A rematch on one shared cause: the first war closes on the tick the second opens, so only the entry id
            // tells the boundary rows apart.
            fx.Wars.Add(fx.War(WBefore, FA, FB, "Hill League", "River Compact", 20, 930090, 1, ended: true, endDaysAgo: 10));
            fx.Wars.Add(fx.War(WAfter, FA, FB, "River Compact", "Hill League", 10, 930090, 1));
            fx.Entry(930090, -1, "LW_WarDeclared", FA, FB, fx.At(20), text: "Hill League and River Compact declared war over the pass.");
            fx.Entry(930092, 930090, "LW_PeaceMade", FA, FB, fx.At(10), text: "Hill League and River Compact made peace.");
            fx.Entry(930101, 930090, "LW_AttackRepelled", FA, FB, fx.At(10), wo: Gone(2), place: "Rematch Strike");
            // The colony's deed under a cause two wars share: ambiguous, so it must never become a row of either.
            fx.Entry(930096, 930010, "LW_ColonyBrokeSiege", -1, FA, fx.At(21), place: "Broken Camp",
                text: "The Colony broke the siege of the pass.");

            fx.Credits.Add(new SiegeCredit { warId = WMain, attackerId = FA, defenderId = FB, count = 2, lastTick = SimClock.Now });
            fx.Credits.Add(new SiegeCredit { warId = WEnded, attackerId = FB, defenderId = FD, count = 1, lastTick = SimClock.Now });
            fx.Credits.Add(new SiegeCredit { warId = WQuiet, attackerId = FA, defenderId = FB, count = 1, lastTick = SimClock.Now });
            fx.OrigWars = comp.wars;
            fx.OrigLog = comp.chronicle;
            fx.OrigCredits = comp.siegeCredits;
            return fx;
        }

        internal List<War> OrigWars;
        internal ChronicleLog OrigLog;
        internal List<SiegeCredit> OrigCredits;

        /// <summary>The fixture replaces the component's records for the reads that follow; Dispose restores them.</summary>
        internal void Use(LivingWorldComponent comp)
        {
            comp.wars = Wars;
            comp.chronicle = Log;
            comp.siegeCredits = Credits;
        }

        internal void Dispose(LivingWorldComponent comp)
        {
            comp.wars = OrigWars;
            comp.chronicle = OrigLog;
            comp.siegeCredits = OrigCredits;
            WarFocus.ResetCacheForTests();
        }
    }

    // ---- The timeline is exactly this war's own records, in (tick, id) order ----
    private static void TimelineIsTheCauseJoin(StagedFixture fx)
    {
        var comp = LivingWorldComponent.Instance;
        WarFocus.ResetCacheForTests();
        var focus = WarFocus.Build(comp, fx.Wars[0]);
        if (focus == null) { problems.Add("WF1: no focus built for the staged war."); return; }
        int[] expected = { 930010, 930015, 930018, 930020, 930040, 930041 };
        Check(focus.Timeline.Select(e => e.chronicleId).SequenceEqual(expected),
            $"WF1: timeline ids [{string.Join(",", focus.Timeline.Select(e => e.chronicleId))}] != [{string.Join(",", expected)}] " +
            "(an ally's shared-cause entry, a wrong cause and an outside-window row must all be absent).");
        for (int i = 1; i < focus.Timeline.Count; i++)
            Check(focus.Timeline[i - 1].ticksAbs <= focus.Timeline[i].ticksAbs, "WF1: the timeline is not in tick order.");
    }

    // ---- Repeats are counted per war and per town; the cause town comes from the recorded cause ----
    private static void RepeatedAttacksAndCauseTown(StagedFixture fx)
    {
        var comp = LivingWorldComponent.Instance;
        WarFocus.ResetCacheForTests();
        var focus = WarFocus.Build(comp, fx.Wars[0]);
        if (focus == null) return;
        // The live town's own repeat and the gone town's repeat (the tour clicks the latter), exact and ordered.
        int gone = fx.RealTown.ID + 900007;
        Check(focus.RepeatedAttacks.Count == 2
                && focus.RepeatedAttacks[0].townId == fx.RealTown.ID && focus.RepeatedAttacks[0].count == 2
                && focus.RepeatedAttacks[1].townId == gone && focus.RepeatedAttacks[1].count == 2
                && focus.RepeatedAttacks[1].placeName == "Ashen Ford" && focus.RepeatedAttacks[1].tile == fx.ReplTile,
            $"WF2: expected {fx.RealTown.Label} x2 then the gone town x2 at {fx.ReplTile}, got [{string.Join(", ", focus.RepeatedAttacks.Select(r => $"{r.townId}:{r.placeName}x{r.count}"))}].");
        Check(focus.CauseTownId == -1, $"WF2: the main war's cause town was invented ({focus.CauseTownId}); its declaration names no town.");
        WarFocus.ResetCacheForTests();
        var causeWar = fx.Wars.First(x => x.id == WCause);
        var cf = WarFocus.Build(comp, causeWar);
        Check(cf != null && cf.CauseTownId == F6, $"WF2: the cause town is not the recorded one ({cf?.CauseTownId}); a first attack is not a cause.");
        Check(cf != null && cf.RepeatedAttacks.Count == 0, "WF2: a town attacked once per war is a repeat of no war (cross-war F1).");
        // The cross-war case stages one absent town in two wars — precondition asserted — and neither war repeats what it saw once.
        Check(fx.Log.entries.First(e => e != null && e.id == 930034).worldObjectId == F1
                && fx.Log.entries.First(e => e != null && e.id == 930084).worldObjectId == F1,
            "N10 precondition: the cross-war town is not the same absent id in both wars.");
        WarFocus.ResetCacheForTests();
        var qf = WarFocus.Build(comp, fx.Wars.First(x => x.id == WQuiet));
        Check(qf != null && qf.Timeline.Select(e => e.chronicleId).SequenceEqual(new[] { 930080, 930082, 930084 }),
            $"N10: the quiet war's timeline [{string.Join(",", qf?.Timeline.Select(e => e.chronicleId))}] != [930080,930082,930084].");
        Check(qf != null && qf.RepeatedAttacks.All(r => r.townId != F1), "N10: the cross-war F1 became a repeat of the quiet war.");
    }

    // ---- The relief deed is shown only when uniquely attributable, survives a ledger prune as a dated row,
    // and no summary claims it once the ledger forgets it ----
    private static void ReliefDeedsAreRetainedAfterPruning(StagedFixture fx, LivingWorldComponent comp)
    {
        var page = new Page_Wars();
        var quiet = fx.Wars.First(x => x.id == WQuiet);
        string deed = "The Colony broke the siege of Quiet Field.";
        string summary = "LW_WarFocus_Relief".Translate(CountLabel.Of("LW_WarFocus_Sieges", 1)).Resolve();
        WarFocus.ResetCacheForTests();
        var lines = page.FocusLines(comp, quiet);
        Check(lines.Any(l => l.text.Contains(deed)), $"N9: the uniquely attributable deed is not shown: {string.Join(" | ", lines.Select(l => l.text))}.");
        Check(lines.Any(l => l.text == summary), "N9: the ledger summary beside the deed is missing.");
        // A deed under a cause two wars share (the joined war carries the main declaration) belongs to no war.
        WarFocus.ResetCacheForTests();
        var mainLines = page.FocusLines(comp, fx.Wars[0]);
        Check(!mainLines.Any(l => l.text.Contains("The Colony broke the siege of the pass.")),
            "N9: a deed under a cause two wars share became a row.");
        WarFocus.ResetCacheForTests();
        var joinLines = page.FocusLines(comp, fx.Wars.First(x => x.id == WJoin));
        Check(!joinLines.Any(l => l.text.Contains("The Colony broke the siege of the pass.")),
            "N9: the joined war showed a deed its shared cause leaves ambiguous.");
        // Prune the ledger: the deed outlives the summary, and nothing claims the pruned credit.
        fx.Credits.RemoveAll(c => c != null && c.warId == WQuiet);
        WarFocus.ResetCacheForTests();
        var afterPrune = page.FocusLines(comp, quiet);
        Check(afterPrune.Any(l => l.text.Contains(deed)), "N9: the retained deed did not outlive the credit prune.");
        Check(!afterPrune.Any(l => l.text.Contains(" in this war.")),
            $"N9: a summary claims the pruned ledger: {string.Join(" | ", afterPrune.Select(l => l.text))}.");
    }

    // ---- A relief deed belongs to this war only on positive evidence of its own (its attacker is one of the
    // war's peoples, its tick inside the war's window); pruning a shared-cause partner never moves a deed ----
    private static void ReliefDeedsNeedTheirOwnWarEvidence(StagedFixture fx, LivingWorldComponent comp)
    {
        var page = new Page_Wars();
        War main = fx.Wars.First(x => x.id == WMain), join = fx.Wars.First(x => x.id == WJoin);
        War before = fx.Wars.First(x => x.id == WBefore), after = fx.Wars.First(x => x.id == WAfter);
        // The joined war's own attacker under the shared declaration: FC is one of the join pair, so the deed is
        // evidence for the joined war alone; the rematch cause's deed sits inside the earlier war's window only.
        string allyDeed = "The Colony broke the siege of the pass camp.";
        string oldDeed = "The Colony broke the siege of the old pass.";
        fx.Entry(930110, 930010, "LW_ColonyBrokeSiege", -1, FC, fx.At(35), place: "Pass Camp", text: allyDeed);
        fx.Entry(930112, 930090, "LW_ColonyBrokeSiege", -1, FA, fx.At(15), place: "Old Pass", text: oldDeed);
        Check(main.Between(FA, FB) && join.Between(FC, FA) && before.Between(FA, FB) && after.Between(FA, FB)
                && main.chronicleId == 930010 && join.chronicleId == 930010 && before.chronicleId == 930090 && after.chronicleId == 930090,
            "R6 precondition: the staged wars do not carry the staged causes and pairs.");
        WarFocus.ResetCacheForTests();
        var joinLines = page.FocusLines(comp, join);
        Check(joinLines.Any(l => l.text.Contains(allyDeed)),
            $"R6: the deed of the joined war's own attacker is not its row: {string.Join(" | ", joinLines.Select(l => l.text))}.");
        WarFocus.ResetCacheForTests();
        var mainLines = page.FocusLines(comp, main);
        Check(!mainLines.Any(l => l.text.Contains(allyDeed)),
            $"R6: the main war took a deed whose attacker is the joined war's: {string.Join(" | ", mainLines.Select(l => l.text))}.");
        WarFocus.ResetCacheForTests();
        var beforeLines = page.FocusLines(comp, before);
        Check(beforeLines.Any(l => l.text.Contains(oldDeed)),
            $"R6: the earlier war does not keep the deed dated inside its own window: {string.Join(" | ", beforeLines.Select(l => l.text))}.");
        WarFocus.ResetCacheForTests();
        var afterLines = page.FocusLines(comp, after);
        Check(!afterLines.Any(l => l.text.Contains(oldDeed)),
            $"R6: the rematch took a deed dated before it opened: {string.Join(" | ", afterLines.Select(l => l.text))}.");
        // Prune the deed's own partner (the joined war): the survivor must not gain the deed — the count of
        // remaining wars alone would hand it over.
        int joinIndex = fx.Wars.IndexOf(join);
        fx.Wars.RemoveAt(joinIndex);
        WarFocus.ResetCacheForTests();
        mainLines = page.FocusLines(comp, main);
        Check(!mainLines.Any(l => l.text.Contains(allyDeed)),
            $"R6: pruning the joined war moved its deed to the survivor: {string.Join(" | ", mainLines.Select(l => l.text))}.");
        fx.Wars.Insert(joinIndex, join);
        int mainIndex = fx.Wars.IndexOf(main);
        fx.Wars.RemoveAt(mainIndex);
        WarFocus.ResetCacheForTests();
        joinLines = page.FocusLines(comp, join);
        Check(joinLines.Count(l => l.text.Contains(allyDeed)) == 1,
            $"R6: pruning the main war changed the joined war's deed rows: {string.Join(" | ", joinLines.Select(l => l.text))}.");
        fx.Wars.Insert(mainIndex, main);
        int beforeIndex = fx.Wars.IndexOf(before);
        fx.Wars.RemoveAt(beforeIndex);
        WarFocus.ResetCacheForTests();
        afterLines = page.FocusLines(comp, after);
        Check(!afterLines.Any(l => l.text.Contains(oldDeed)),
            $"R6: pruning the earlier war moved its dated deed to the rematch: {string.Join(" | ", afterLines.Select(l => l.text))}.");
        fx.Wars.Insert(beforeIndex, before);
        WarFocus.ResetCacheForTests();
    }

    // ---- C6 (r2-opus residual): the joined war's record pruned while its join entry survives — a deed whose
    // attacker the joined war could also claim stays suppressed for the survivor instead of sliding to it. The
    // deed records player + attacker only (Sieges.Credit), and the chronicle protects player deeds after a war
    // expires (Chronicle.Prune), so the survivor's match alone is not positive evidence that the deed was its
    // (the cause stays shared while a join entry exists; display only — the deed never moves).
    private static void DeedStaysSuppressedAfterJoinPrune(StagedFixture fx, LivingWorldComponent comp)
    {
        var page = new Page_Wars();
        War main = fx.Wars.First(x => x.id == WMain), join = fx.Wars.First(x => x.id == WJoin);
        string deed = "The Colony broke the siege of the pass.";
        ChronicleEntry joinEntry = fx.Log.entries.First(e => e != null && e.id == 930012);
        Check(main.chronicleId == 930010 && join.chronicleId == 930010 && joinEntry.causeId == 930010
                && joinEntry.defName == "LW_JoinedWar" && main.Between(FA, FB) && join.Between(FC, FA) && FA != FC,
            "C6 precondition: the staged wars and join entry do not carry the shared cause and pairs.");
        // While both wars live the deed is suppressed for both (N9 asserts the main side); the prune below must
        // not be what starts the suppression.
        WarFocus.ResetCacheForTests();
        Check(!page.FocusLines(comp, main).Any(l => l.text.Contains(deed)),
            "C6 precondition: the ambiguous deed is not suppressed while both wars live.");
        // Prune the joined war's record; the join entry outlives it (Chronicle.Prune protects player deeds, not joins).
        int joinIndex = fx.Wars.IndexOf(join);
        fx.Wars.RemoveAt(joinIndex);
        WarFocus.ResetCacheForTests();
        var mainLines = page.FocusLines(comp, main);
        Check(!mainLines.Any(l => l.text.Contains(deed)),
            $"C6: pruning the joined war moved its ambiguous deed to the survivor: {string.Join(" | ", mainLines.Select(l => l.text))}.");
        fx.Wars.Insert(joinIndex, join);
        WarFocus.ResetCacheForTests();
    }

    // ---- WF-R3: the credited relief is painted beside the two counters, and neither claims an absence ----
    // Read before the ledger check below, which mutates the fixture's credits on purpose.
    private static void ReliefSitsBesideTheGap(StagedFixture fx, LivingWorldComponent comp)
    {
        WarFocus.ResetCacheForTests();
        var lines = new Page_Wars().FocusLines(comp, fx.Wars[0]);
        Check(lines.Any(l => l.text.Contains("credited for breaking 2 sieges")), $"WF-R3: the credited relief is not shown beside the gap: {string.Join(" | ", lines.Select(l => l.text))}");
        Check(lines.Any(l => l.text.Contains("had 6 battles") && l.text.Contains("still tells of 5 settlement attacks")),
            $"WF-R3: the gap does not describe the two counters: {string.Join(" | ", lines.Select(l => l.text))}");
        Check(lines.Count(l => l.text.EndsWith(": 2 recorded attacks.")) == 2 && lines.Any(l => l.text == "Ashen Ford, which is gone now: 2 recorded attacks."),
            $"WF-R3: the towns attacked more than once are not told as records: {string.Join(" | ", lines.Select(l => l.text))}");
        Check(!lines.Any(l => l.text.Contains("does not show")),
            $"WF-R3: the panel claims what the record does not show: {string.Join(" | ", lines.Select(l => l.text))}");
    }

    // ---- Claim and owner are read live, separately, and never without a recorded cause town ----
    private static void ClaimIsReadLiveAndNotTheOwner(StagedFixture fx, LivingWorldComponent comp)
    {
        var mainLines = new Page_Wars().FocusLines(comp, fx.Wars[0]);
        // The claim needs the recorded cause town; the live holder may also be shown for a town the records date a
        // change of hands on (the main war's RealTown capture).
        Check(mainLines.All(l => !l.text.Contains("wants")), "WF3: a claim line printed with no recorded cause town.");
        Check(mainLines.Where(l => l.text.Contains("holds")).All(l => l.text.Contains(fx.RealTown.Label)),
            $"WF3: an owner line for a town that is neither the cause nor a dated capture: {string.Join(" | ", mainLines.Select(l => l.text))}.");
        if (!fx.ClaimTownUsable) { Skip("no settlement with a documented claim for the claim/owner case"); return; }
        var wClaim = fx.Wars.First(x => x.id == WClaim);
        CompSettlementLife life = fx.ClaimTown.GetComponent<CompSettlementLife>();
        int expectedClaimant = Claims.ClaimantOf(life);
        WarFocus.ResetCacheForTests();
        var focus = WarFocus.Build(comp, wClaim);
        Check(focus != null && focus.CauseTownId == fx.ClaimTown.ID, $"WF3: the cause town is not the documented one ({focus?.CauseTownId}).");
        Check(focus.OwnerId == fx.ClaimTown.Faction.loadID, $"WF3: the owner is not the live holder ({focus?.OwnerId}).");
        Check(focus.ClaimantId == expectedClaimant, $"WF3: the claim is not the documented one ({focus?.ClaimantId} != {expectedClaimant}).");
        bool was = LivingWorldMod.Settings.reclaimWars;
        try
        {
            LivingWorldMod.Settings.reclaimWars = false;
            var off = WarFocus.Build(comp, wClaim); // no reset: live inputs must be read fresh
            Check(off.ClaimantId == -1 && off.OwnerId == fx.ClaimTown.Faction.loadID,
                $"WF3: the claim did not follow the setting ({off.ClaimantId}).");
        }
        finally { LivingWorldMod.Settings.reclaimWars = was; }
        var on = WarFocus.Build(comp, wClaim);
        Check(on.ClaimantId == expectedClaimant, "WF3: the claim did not come back with the setting.");
        var lines = new Page_Wars().FocusLines(comp, wClaim);
        if (expectedClaimant >= 0 && comp.FactionById(expectedClaimant) is Faction claimant)
            Check(lines.Any(l => l.text.Contains(claimant.Name) && l.text.Contains("wants")), "WF3: the claim line is missing.");
        if (comp.FactionById(focus.OwnerId) is Faction owner)
            Check(lines.Any(l => l.text.Contains(owner.Name) && l.text.Contains("holds")), "WF3: the owner line is missing.");
    }

    // ---- Relief follows the ledger without any cache reset (in-place counts, pruning, other wars) ----
    private static void ReliefFollowsTheLedgerWithoutResets(StagedFixture fx, LivingWorldComponent comp)
    {
        WarFocus.ResetCacheForTests();
        var focus = WarFocus.Build(comp, fx.Wars[0]);
        Check(focus.Reliefs.SequenceEqual(new[] { 2 }), $"WF4: expected the ledger's [2], got [{string.Join(",", focus.Reliefs)}].");
        fx.Credits[0].count = 3;
        var grown = WarFocus.Build(comp, fx.Wars[0]);
        Check(grown.Reliefs.SequenceEqual(new[] { 3 }), $"WF4: the in-place credit change was not read ({string.Join(",", grown.Reliefs)}).");
        fx.Credits.Add(new SiegeCredit { warId = WEnded, attackerId = FB, defenderId = FD, count = 7, lastTick = SimClock.Now });
        Check(WarFocus.Build(comp, fx.Wars[0]).Reliefs.SequenceEqual(new[] { 3 }), "WF4: another war's credit leaked in.");
        Check(WarFocus.Build(comp, fx.Wars.First(x => x.id == WEnded)).Reliefs.Contains(7), "WF4: the other war's own credit is missing.");
        fx.Credits.RemoveAll(c => c != null && c.warId == WMain);
        Check(WarFocus.Build(comp, fx.Wars[0]).Reliefs.Count == 0, "WF4: the removed credit outlived its removal.");
    }

    // ---- A joined war shows its own join and attacks; a retained peace is the ending, once ----
    private static void JoinAndPeaceAreLabelled(StagedFixture fx)
    {
        var comp = LivingWorldComponent.Instance;
        WarFocus.ResetCacheForTests();
        var jf = WarFocus.Build(comp, fx.Wars.First(x => x.id == WJoin));
        int[] jExpected = { 930012, 930022 };
        Check(jf != null && jf.Timeline.Select(e => e.chronicleId).SequenceEqual(jExpected),
            $"WF5: join timeline [{string.Join(",", jf?.Timeline.Select(e => e.chronicleId))}] != [{string.Join(",", jExpected)}] " +
            "(the joined war shows its own join and attacks, never the main war's declaration).");
        var ended = fx.Wars.First(x => x.id == WEnded);
        var page = new Page_Wars();
        var (ending, hasAccount) = page.EndingLine(ended);
        Check(hasAccount && ending.Contains("made peace"), "WF5: the retained peace is not the ending line.");
        // Asserted on the rule itself, so dropping the join gate cannot pass.
        var impostor = new War { id = 929999, factionA = FA, factionB = FB, nameA = "Hill League", nameB = "River Compact",
            chronicleId = 930010, startTicks = fx.NowTicks - 40 * GenDate.TicksPerDay };
        ChronicleEntry declared = fx.Log.entries.First(e => e.id == 930010);
        (long jFrom, long jTo) = WarFocus.Window(impostor);
        Check(!WarFocus.IsOwnRecord(declared, impostor, true, jFrom, jTo),
            "WF5: a joined war took the declaration of the war it joined (the join gate is not load-bearing).");
        WarFocus.ResetCacheForTests();
        var ef = WarFocus.Build(comp, ended);
        Check(ef.HasEndAccount, "WF5: an ended war with a retained peace has no end account.");
        var elines = page.FocusLines(comp, ended);
        Check(elines.Count(l => l.text.StartsWith("Ended: ", StringComparison.Ordinal)) == 1, "WF5: the ending is not shown exactly once.");
        Check(elines.Count(l => l.text.Contains("made peace")) == 1,
            $"WF5/N4: the retained peace is printed twice ({string.Join(" | ", elines.Select(l => l.text))}): the account shown as the ending is not repeated as a row.");
    }

    // ---- A rematch opening on its predecessor's closing tick is told apart by entry id at the shared boundary,
    // and the split survives pruning the old war ----
    private static void RematchBoundaryIsTiedById(StagedFixture fx)
    {
        var comp = LivingWorldComponent.Instance;
        War before = fx.Wars.First(x => x.id == WBefore), after = fx.Wars.First(x => x.id == WAfter);
        Check(WarFocus.BoundaryClosedByEarlierWar(comp, after), "WF-R1: the rematch's opening tick is not recognised as the earlier war's close.");
        Check(!WarFocus.BoundaryClosedByEarlierWar(comp, before), "WF-R1: the earlier war's own opening tick was called a boundary.");
        // Production allocates war and chronicle ids from one counter, so the boundary records sit in id order —
        // old war < peace < rematch < attack.
        Check(before.id < 930092 && 930092 < after.id && after.id < 930101,
            "N8 precondition: the shared-boundary records are not in production id order.");
        Check(WarFocus.SuccessorWarId(comp, before) == after.id, "N8: the old war sees no successor opening at its closing tick.");
        Check(WarFocus.SuccessorWarId(comp, after) == -1, "N8: the rematch has a successor that is not there.");
        WarFocus.ResetCacheForTests();
        var bf = WarFocus.Build(comp, before);
        Check(bf != null && bf.Timeline.Select(e => e.chronicleId).SequenceEqual(new[] { 930090, 930092 }),
            $"N8: the old war's timeline [{string.Join(",", bf?.Timeline.Select(e => e.chronicleId))}] != [930090,930092] (it kept the rematch's attack or lost its peace).");
        WarFocus.ResetCacheForTests();
        var af = WarFocus.Build(comp, after);
        Check(af != null && af.Timeline.Select(e => e.chronicleId).SequenceEqual(new[] { 930101 }),
            $"N8: the rematch's timeline [{string.Join(",", af?.Timeline.Select(e => e.chronicleId))}] != [930101] (it inherited the old peace or lost its attack).");
        var (ending, hasAccount) = new Page_Wars().EndingLine(before);
        Check(hasAccount && ending.Contains("made peace"), "N8: the old war's retained peace is rejected by the ending index.");
        int beforeIndex = fx.Wars.IndexOf(before);
        fx.Wars.RemoveAt(beforeIndex);
        WarFocus.ResetCacheForTests();
        Check(!WarFocus.BoundaryClosedByEarlierWar(comp, after), "N8 precondition: the pruned old war still bounds the rematch.");
        var pruned = WarFocus.Build(comp, after);
        Check(pruned != null && pruned.Timeline.Select(e => e.chronicleId).SequenceEqual(new[] { 930101 }),
            $"N8: after pruning the old war the rematch reads [{string.Join(",", pruned?.Timeline.Select(e => e.chronicleId))}] (expected [930101]).");
        fx.Wars.Insert(beforeIndex, before);
        WarFocus.ResetCacheForTests();
    }

    // ---- Equal-tick rows come out in id order, whatever order the records were appended in ----
    private static void EqualTickRowsAreOrderedById(StagedFixture fx)
    {
        var comp = LivingWorldComponent.Instance;
        var saved = comp.chronicle;
        War quiet = fx.Wars.First(x => x.id == WQuiet);
        int tick = fx.At(2);
        ChronicleEntry At(int id, string text) => new()
        {
            id = id, causeId = quiet.chronicleId, defName = "LW_AttackRepelled", factionA = FA, factionB = FB,
            ticksAbs = tick, tile = PlanetTile.Invalid, text = text,
        };
        // Appended in descending id at one tick: an insertion that already agreed with the sort would prove nothing.
        var log = new ChronicleLog { entries = new() { At(940002, "later id"), At(940001, "earlier id") } };
        try
        {
            comp.chronicle = log;
            WarFocus.ResetCacheForTests();
            var focus = WarFocus.Build(comp, quiet);
            Check(focus != null && focus.Timeline.Select(e => e.chronicleId).SequenceEqual(new[] { 940001, 940002 }),
                $"WF-R10: equal-tick rows are not ordered by id ([{string.Join(",", focus?.Timeline.Select(e => e.chronicleId))}]).");
        }
        finally
        {
            comp.chronicle = saved;
            WarFocus.ResetCacheForTests();
        }
    }

    // ---- Every click target is revalidated against the world at click time ----
    private static void ClickTimeTargetsAreRevalidated(StagedFixture fx, LivingWorldComponent comp)
    {
        Check(!Page_Wars.EntryTarget(comp, 999991, out _), "L1: a pruned record still had a click target.");
        Check(Page_Wars.EntryTarget(comp, 930015, out GlobalTargetInfo live) && live.HasWorldObject && live.WorldObject == fx.RealTown,
            "L1: the live town was not the click target of its own record.");
        Check(!Page_Wars.EntryTarget(comp, 930020, out _), "L1: a record whose object is gone and which keeps no tile still had a target.");
        Check(Page_Wars.EntryTarget(comp, 930040, out GlobalTargetInfo tile) && !tile.HasWorldObject && tile.Tile == fx.ReplTile,
            "L1: a razed town did not fall back to the tile its record keeps.");
        Check(Page_Wars.TryRepeatedTarget(fx.RealTown.ID, fx.RealTown.Tile, out GlobalTargetInfo rt, out bool liveTown)
            && liveTown && rt.HasWorldObject && rt.WorldObject == fx.RealTown, "WF-R5: a repeated row did not open the live town's place.");
        Page_Wars.OpenTownRecords(fx.RealTown.ID, fx.RealTown.Tile);
        Check(Find.WindowStack.WindowOfType<Dialog_TownStory>()?.Tile == fx.RealTown.Tile, "WF-R5: a repeated row did not open the live town's story.");
        Find.WindowStack.TryRemove(typeof(Dialog_TownStory), doCloseSound: false);
        int gone = fx.RealTown.ID + 900007;
        Check(Page_Wars.TryRepeatedTarget(gone, fx.RealTown.Tile, out GlobalTargetInfo gt, out bool goneTown) && !goneTown && !gt.HasWorldObject
                && gt.Tile == fx.RealTown.Tile,
            $"WF-R5: a repeated row with a gone town ({gone}, live={WarFocus.FindLiveObject(gone) != null}) did not fall back to the recorded tile " +
            $"({fx.RealTown.Tile}, layered={Territory.LayerOf(fx.RealTown.Tile) != null}, got={gt.Tile}).");
        Check(!Page_Wars.TryRepeatedTarget(gone, PlanetTile.Invalid, out _, out _), "WF-R5: a repeated row with nothing left acted anyway.");
    }

    // ---- Endings gate on ended; the gap describes the two counters ----
    private static void EndingGatesOnEndedAndGapCounts(StagedFixture fx)
    {
        var comp = LivingWorldComponent.Instance;
        var page = new Page_Wars();
        WarFocus.ResetCacheForTests();
        var mainLines = page.FocusLines(comp, fx.Wars[0]);
        Check(!mainLines.Any(l => l.text.StartsWith("Ended: ", StringComparison.Ordinal)), "WF6: an active war shows an ending.");
        Check(!mainLines.Any(l => l.text.Contains("no longer known")), "WF6: an active war claims a missing end account.");
        Check(mainLines.Any(l => l.text.Contains("had 6 battles") && l.text.Contains("still tells of 5 settlement attacks")),
            $"WF6: the gap does not describe the two counters: {string.Join(" | ", mainLines.Select(l => l.text))}");
        WarFocus.ResetCacheForTests();
        var silentLines = page.FocusLines(comp, fx.Wars.First(x => x.id == WSilent));
        Check(silentLines.Any(l => l.text.Contains("no longer known")), "WF6: the silent ended war does not say so.");
        WarFocus.ResetCacheForTests();
        var quietLines = page.FocusLines(comp, fx.Wars.First(x => x.id == WQuiet));
        Check(!quietLines.Any(l => l.text.Contains("still tells of")), "WF6: a reconciled war prints a gap.");
    }

    // ---- Reading the focus moves no clock and returns the same records on a warm read ----
    private static void ReadingDrawsNothing(StagedFixture fx, LivingWorldComponent comp)
    {
        var unchanged = WarHistoryChecks.CaptureReadState(comp);
        WarFocus.ResetCacheForTests();
        var cold = WarFocus.Build(comp, fx.Wars[0]);
        new Page_Wars().FocusLines(comp, fx.Wars[0]);
        Check(unchanged(), "WF7: a cold read changed simulation state.");
        var warm = WarFocus.Build(comp, fx.Wars[0]); // no reset: the cached read must be equally pure
        Check(unchanged(), "WF7: a warm read changed simulation state.");
        Check(cold.Timeline.Count == warm.Timeline.Count && cold.RepeatedAttacks.Count == warm.RepeatedAttacks.Count
            && cold.WarBattles == warm.WarBattles && cold.RecordedAttacks == warm.RecordedAttacks && cold.HasEndAccount == warm.HasEndAccount,
            "WF7: the focus changed between two reads of the same records.");
    }

    // ---- The census attributes evidence per war and per town, never globally ----
    private static void CensusAttributesPerWar(StagedFixture fx, LivingWorldComponent comp)
    {
        var counts = WarFocusChecks.Measure(comp);
        Check(counts.Wars == fx.Wars.Count, $"WF9: wars {counts.Wars} != {fx.Wars.Count}.");
        Check(counts.Linked2 == 6, $"WF9: linked2 {counts.Linked2} != 6 (each war is counted by its own eligible evidence).");
        Check(counts.Repeats == 1, $"WF9: repeats {counts.Repeats} != 1 (one war shows a repeated town — the live one and the gone one both sit in the main war; the cross-war F1 repeats neither).");
        Check(counts.TileReuse == 1, $"WF9: tileReuse {counts.TileReuse} != 1.");
    }

    // ---- Razing the cause town after seeing its war drops the cached holder, never the stale one ----
    private static void RazedCauseTownDropsTheCachedHolder(StagedFixture fx, LivingWorldComponent comp)
    {
        // An unclaimed live town of a non-player faction: no documented claim, so the holder line is the only
        // live fact about it.
        CompSettlementLife unclaimed = null;
        foreach (CompSettlementLife t in comp.activeSettlements)
            if (t != null && t.Active && t.Settlement is { Spawned: true, Destroyed: false } s
                && s.Faction != null && !s.Faction.IsPlayer && Claims.ClaimantOf(t) < 0)
            { unclaimed = t; break; }
        if (unclaimed == null) { Skip("A4: no unclaimed live town for the raze case"); return; }
        Settlement town = unclaimed.Settlement;
        int ownerId = town.Faction.loadID;
        // The rebellion shape (Systems/Rebellion.cs: the war's own record names the town as its cause).
        War razed = fx.War(WRaze, FA, FB, "Hill League", "River Compact", 2, 930120, 0);
        fx.Wars.Add(razed);
        fx.Entry(930120, -1, "LW_Rebellion", FA, FB, fx.At(2), wo: town.ID, tile: town.Tile, place: town.Label,
            text: $"Rebellion at {town.Label}.");
        var page = new Page_Wars();
        WarFocus.ResetCacheForTests();
        var focus = WarFocus.Build(comp, razed);
        Check(focus != null && focus.CauseTownId == town.ID && focus.OwnerId == ownerId && focus.ClaimantId == -1,
            $"A4 precondition: the cause town or its holder is not read before the raze (cause={focus?.CauseTownId}, owner={focus?.OwnerId}, claim={focus?.ClaimantId}; want {town.ID}/{ownerId}/-1).");
        var lines = page.FocusLines(comp, razed);
        Check(lines.Any(l => l.text.Contains("holds")),
            $"A4 precondition: the holder line is not painted before the raze: {string.Join(" | ", lines.Select(l => l.text))}.");
        // Raze it the production way (Settlements/SettlementOps.cs Raze): the settlement is destroyed and
        // RemovalRevision does not move — it only moves for mod removal (LivingWorldMod.RemovalScope).
        var before = new HashSet<int>(Find.WorldObjects.AllWorldObjects.Select(wo => wo.ID));
        SettlementOps.Raze(town, Faction.OfPlayer);
        foreach (WorldObject wo in Find.WorldObjects.AllWorldObjects.ToArray())
            if (!before.Contains(wo.ID) && !wo.Destroyed) wo.Destroy(); // the ruin the raze left behind
        Check(town.Destroyed, "A4 precondition: the raze did not destroy the town.");
        // Rebuild with NO reset: the cache must not hand back the razed town — the stale holder line dies with it.
        var after = WarFocus.Build(comp, razed);
        Check(after != null && after.OwnerId == -1 && after.ClaimantId == -1,
            $"A4: the razed cause town kept a cached holder (owner={after?.OwnerId}, claim={after?.ClaimantId}; want -1/-1).");
        var afterLines = page.FocusLines(comp, razed);
        Check(!afterLines.Any(l => l.text.Contains("holds")),
            $"A4: the razed cause town still paints a holder line: {string.Join(" | ", afterLines.Select(l => l.text))}.");
    }

    // ---- Arms deals need one exact war, and later outcomes use exact town and faction ids ----
    private static void ArmsChainsAreExactAndCached(StagedFixture fx, LivingWorldComponent comp)
    {
        List<War> savedWars = fx.Wars;
        ChronicleLog savedLog = fx.Log;
        List<SiegeCredit> savedCredits = fx.Credits;
        try
        {
            fx.Wars = new List<War>(savedWars);
            fx.Log = new ChronicleLog { entries = new List<ChronicleEntry>(savedLog.entries) };
            fx.Credits = new List<SiegeCredit>(savedCredits);
            fx.Use(comp);

            War exact = fx.War(960001, FA, FB, "Arms A", "Arms B", 5, 940100, 0);
            War inexact = fx.War(960002, FC, FD, "Arms C", "Arms D", 5, 940300, 0);
            fx.Wars.Add(exact);
            fx.Wars.Add(inexact);
            fx.Entry(940100, -1, "LW_WarDeclared", FA, FB, fx.At(5), text: "Arms declaration.");
            ChronicleEntry deal = fx.Entry(940101, 940100, "LW_ColonyArmedSide", FA, FB, fx.At(3),
                wo: F1, place: "Armed Town", text: "exact arms deal");
            deal.involvesPlayer = true;
            fx.Entry(940102, 940100, "LW_AttackRepelled", FA, FB, fx.At(2), wo: F1, place: "Armed Town");
            fx.Entry(940103, 940100, "LW_AttackRepelled", FA, FB, fx.At(2), wo: F1, place: "Armed Town");
            fx.Entry(940104, 940100, "LW_SettlementPlundered", FA, FB, fx.At(2), wo: F1, place: "Armed Town");
            fx.Entry(940105, 940100, "LW_SettlementCaptured", FA, FB, fx.At(1), wo: F1, place: "Armed Town");
            fx.Entry(940106, 940100, "LW_AttackRepelled", FA, FB, fx.At(4), wo: F1, place: "Armed Town");
            fx.Entry(940107, 940100, "LW_AttackRepelled", FC, FD, fx.At(2), wo: F1, place: "Armed Town");
            fx.Entry(940108, 940100, "LW_AttackRepelled", FA, FB, fx.At(2), wo: F2, place: "Other Town");
            fx.Entry(940300, -1, "LW_WarDeclared", FC, FD, fx.At(5), text: "Inexact declaration.");
            ChronicleEntry missingPlace = fx.Entry(940301, 940300, "LW_ColonyArmedSide", FC, FD, fx.At(4),
                wo: F3, place: null, text: "inexact arms deal");
            missingPlace.involvesPlayer = true;

            var page = new Page_Wars();
            WarFocus.ResetCacheForTests();
            WarFocus exactFocus = WarFocus.Build(comp, exact);
            Check(exactFocus != null && exactFocus.ArmsChains.Count == 1
                && exactFocus.ArmsChains[0].held == 2 && exactFocus.ArmsChains[0].plundered == 1
                && exactFocus.ArmsChains[0].captured == 1,
                $"WF-A1: exact deal counts were wrong: {exactFocus?.ArmsChains.Count} chains.");
            var lines = page.FocusLines(comp, exact);
            int row = lines.FindIndex(l => l.text.Contains("Your colony armed"));
            Check(row >= 0 && row + 3 < lines.Count
                && lines[row].text.Contains("Armed Town")
                && lines[row + 1].text == "Later it drove off 2 attacks."
                && lines[row + 2].text == "Later it was plundered."
                && lines[row + 3].text == "Later it was captured.",
                $"WF-A1: deal and outcome rows were wrong: {string.Join(" | ", lines.Select(l => l.text))}");

            WarFocus.ResetCacheForTests();
            var inexactLines = page.FocusLines(comp, inexact);
            Check(inexactLines.Any(l => l.text.IndexOf("inexact arms deal", StringComparison.OrdinalIgnoreCase) >= 0) && inexactLines.All(l => !l.text.Contains("Your colony armed")),
                $"WF-A2: an inexact deal lost its plain row or got a sentence: {string.Join(" | ", inexactLines.Select(l => l.text))}");

            // Cache the unique focus before adding a second matching war; the next read must not reuse it.
            WarFocus.ResetCacheForTests();
            WarFocus.Build(comp, exact);
            War partner = fx.War(960003, FB, FA, "Arms B", "Arms A", 5, 940100, 0);
            fx.Wars.Add(partner);
            WarFocus ambiguousFocus = WarFocus.Build(comp, exact);
            Check(ambiguousFocus != null && ambiguousFocus.ArmsChains.Count == 0,
                "WF-A3: a deal fitting two wars was not omitted.");
            Check(page.FocusLines(comp, exact).All(l => !l.text.Contains("Your colony armed")),
                "WF-A3: the ambiguous deal line was painted.");
            fx.Wars.Remove(partner);
            WarFocus restoredFocus = WarFocus.Build(comp, exact);
            Check(restoredFocus != null && restoredFocus.ArmsChains.Count == 1,
                "WF-A3: removing the second war did not invalidate the cached focus.");
        }
        finally
        {
            fx.Wars = savedWars;
            fx.Log = savedLog;
            fx.Credits = savedCredits;
            comp.wars = savedWars;
            comp.chronicle = savedLog;
            comp.siegeCredits = savedCredits;
            WarFocus.ResetCacheForTests();
        }
    }
}
}
