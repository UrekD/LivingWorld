using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// v0.4 Part G (§11 lane B): G01 and G02.
    ///
    /// G01 seeds each landed detail (recovery ticks, the robbery memory, pending succession names, dated road rows and
    /// their index), requires exact nonempty results before repeated reads, compares RNG state, next IDs and a world
    /// signature across the reads, and loads missing and malformed collections through the real Scribe path to verify
    /// defaults and caps with no cross-world state. On the default suite its staging half rides the halfway save:
    /// real production-shaped records staged immediately BeforeSave, rebound by ID AfterReload.
    ///
    /// G02 populates pending names, recovery, pinned robberies and road rows/index before cleanup; the in-memory checks
    /// run last in the default suite (prepare twice, assert cleared fields and retained historical facts after each).
    /// Only the isolated `-livingworld-followups=removal` variant prepares before the midpoint save, reloads prepared
    /// and verifies inactivity over the rest of the run (§11 G2).
    /// </summary>
    internal static partial class FollowupChecks
    {
        // ---- The removal variant -------------------------------------------------------------------------------------

        /// <summary>Only G02 uses this flag (§11 G2): the run prepares before the midpoint save, reloads prepared and checks inactivity.</summary>
        internal static bool RemovalVariant =>
            AutoTest.Plan == "followups" && GenCommandLine.TryGetCommandLineArg("livingworld-followups", out string which) && which == "removal";

        // ---- G01: seeded details, exact repeated reads, no side effects, malformed collections ------------------------

        private static void G01Seeded(F f)
        {
            // Eight days on the clock first, as D1's RobberyMemory does: the suite runs its cases on a world younger
            // than a day, and the staged older pair-day and the nine past robbery days would collapse onto today
            // (C# division truncates toward zero). Advance restores the clock in its finally, so later cases are unaffected.
            Advance(8 * GenDate.TicksPerDay, () => G01SeededDays(f));
        }

        private static void G01SeededDays(F f)
        {
            LivingWorldComponent comp = f.comp;
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) throw new Skip("need two passable tiles within the camp radius");
            CompSettlementLife town = Town(f, f.facA, tiles[0], "G01 town");
            CompSettlementLife dest = Town(f, f.facB, tiles[1], "G01 dest");
            FollowKey key = Follow(f, town);
            gFacALoadId = f.facA.loadID;
            gFacBLoadId = f.facB.loadID;
            int now = SimClock.TicksAbs;
            int today = now / GenDate.TicksPerDay;
            int q = System.Math.Max(1, now / 4);
            // Seed each landed detail: the robbery memory, the recovery list, the pending succession names, the road rows.
            key.robberyDays = new List<int> { System.Math.Max(0, today - 1), today };
            key.robberyCounts = new List<int> { 2, 3 };
            town.recoveryTicks = new List<int> { now - 3 * q, now - 2 * q, now - q, now };
            FactionState fsB = comp.StateFor(f.facB);
            bool pn = fsB.pendingNewHouse; string poh = fsB.pendingOldHouse; int pog = fsB.pendingOldGenerations;
            string po = fsB.pendingOutgoing, pi = fsB.pendingIncoming;
            RoadState st = Roads.State;
            if (st == null) throw new Skip("no road state");
            long pair = Roads.PairKey(town.Settlement.ID, dest.Settlement.ID);
            List<RoadDay> savedRows = st.history.ToList();
            try
            {
                fsB.pendingNewHouse = true;
                fsB.pendingOldHouse = "G01 old house";
                fsB.pendingOldGenerations = 2;
                fsB.pendingOutgoing = "G01 outgoing";
                fsB.pendingIncoming = "G01 incoming";
                RoadHistory.Note(st, pair, now, 7d, 1);
                RoadHistory.Note(st, pair, System.Math.Max(0, today - 1) * GenDate.TicksPerDay + 10, 3d, 0);

                // Exact nonempty results before repeated reads: every read below is taken twice and must agree exactly.
                int noon = today * GenDate.TicksPerDay + GenDate.TicksPerDay / 2;
                string line1 = Follows.RobberyLine(key, noon);
                string line2 = Follows.RobberyLine(key, noon);
                Expect("G01", line1 != null && line1.Length > 0 && line1 == line2 && line1.Contains("5") && line1.Contains(town.Settlement.Label),
                    $"the robbery line is not exact and nonempty at noon: [{line1}] vs [{line2}]");
                RoadDay row1 = st.HistoryAt(pair, today), row2 = st.HistoryAt(pair, today);
                Expect("G01", row1 != null && row2 != null && row1 == row2 && row1.units == 7d && row1.arrivals == 1,
                    $"the road row is not exact: [{row1?.units.ToString() ?? "none"}] vs [{row2?.units.ToString() ?? "none"}]");
                RoadDay older = st.HistoryAt(pair, System.Math.Max(0, today - 1));
                Expect("G01", older != null && older.units == 3d && older.arrivals == 0, $"the older road row is missing or wrong: {older?.units.ToString() ?? "none"}");
                List<string> lines1 = RoadHistory.Lines(st, town.Settlement, now).ToList();
                List<string> lines2 = RoadHistory.Lines(st, town.Settlement, now).ToList();
                Expect("G01", lines1.Count > 0 && lines1.SequenceEqual(lines2), "the town's road lines are empty or not stable across reads");
                Expect("G01", town.recoveryTicks.Count == 4 && town.recoveryTicks.SequenceEqual(new List<int> { now - 3 * q, now - 2 * q, now - q, now }),
                    $"the recovery list is not exact: [{string.Join(",", town.recoveryTicks)}]");
                Expect("G01", fsB.pendingNewHouse && fsB.pendingOldHouse == "G01 old house" && fsB.pendingOldGenerations == 2
                    && fsB.pendingOutgoing == "G01 outgoing" && fsB.pendingIncoming == "G01 incoming",
                    "the pending succession names are not readable");

                // RNG, next IDs and the world signature are untouched by the reads. The RNG proof compares the first draw
                // after the reads against the first draw of the same pushed seed with no reads between.
                int hw0 = comp.IdHighWater, lg0 = comp.nextLegendId, rev0 = comp.chronicle.Revision, leg0 = comp.legends.Count;
                string sig0 = Signature();
                Rand.PushState(0x61117); float r1 = Rand.Value; Rand.PopState();
                Rand.PushState(0x61117);
                // v0.4 review 25: every headless reader of the landed details is bracketed on BOTH paths — cold (first
                // call, fills the caches) then warm (second call, cache hit). Readers needing a UI context or a live
                // visitor (ReturnMention, DetailFor, LegacyLine) belong to their own suites (E01, A01, B01).
                Follows.RobberyLine(key, noon);
                Follows.RobberyLine(key, noon);
                st.HistoryAt(pair, today);
                st.HistoryAt(pair, today);
                RoadHistory.Lines(st, town.Settlement, now).ToList();
                RoadHistory.Lines(st, town.Settlement, now).ToList();
                float r2 = Rand.Value;
                Rand.PopState();
                Expect("G01", r1.Equals(r2), $"the reads consumed RNG ({r1} -> {r2})");
                Expect("G01", comp.IdHighWater == hw0 && comp.nextLegendId == lg0 && comp.chronicle.Revision == rev0 && comp.legends.Count == leg0,
                    "the reads moved a next ID or a revision");
                Expect("G01", Signature() == sig0, "the reads changed the world signature");

                // Missing collections through the real Scribe path: defaults, no crash, nothing invented.
                int followed0 = comp.followed.Count, rev1 = Follows.Revision, rows0 = st.history.Count;
                FollowKey missing = LoadFollowKey("<kind>1</kind><id>7</id><label>G01 missing</label>");
                Expect("G01", missing != null && missing.robberyDays != null && missing.robberyDays.Count == 0
                    && missing.robberyCounts != null && missing.robberyCounts.Count == 0 && Follows.RobberyLine(missing, noon) == null,
                    "a key without robbery lists did not coalesce to empty defaults");
                // Malformed collections: a pair list that lost its counts, invalid pairs, an overflow past the cap.
                FollowKey mismatch = LoadFollowKey($"<kind>1</kind><id>8</id><label>G01 mismatch</label><lw_robberyDays><li>{today}</li><li>{System.Math.Max(0, today - 1)}</li></lw_robberyDays><lw_robberyCounts><li>5</li></lw_robberyCounts>");
                Expect("G01", mismatch != null && mismatch.robberyDays.Count == 0 && mismatch.robberyCounts.Count == 0,
                    "a pair list that lost its counts was not discarded");
                FollowKey invalid = LoadFollowKey($"<kind>1</kind><id>9</id><label>G01 invalid</label><lw_robberyDays><li>-1</li><li>{today}</li></lw_robberyDays><lw_robberyCounts><li>0</li><li>4</li></lw_robberyCounts>");
                Expect("G01", invalid != null && invalid.robberyDays.SequenceEqual(new[] { today }) && invalid.robberyCounts.SequenceEqual(new[] { 4 }),
                    $"invalid pairs were not dropped: [{string.Join(",", invalid?.robberyDays ?? new List<int>())}] x [{string.Join(",", invalid?.robberyCounts ?? new List<int>())}]");
                var manyDays = new StringBuilder();
                var manyCounts = new StringBuilder();
                for (int i = 0; i < 9; i++)
                {
                    manyDays.Append($"<li>{System.Math.Max(0, today - 8 + i)}</li>");
                    manyCounts.Append($"<li>{i + 1}</li>");
                }
                FollowKey capped = LoadFollowKey($"<kind>1</kind><id>10</id><label>G01 capped</label><lw_robberyDays>{manyDays}</lw_robberyDays><lw_robberyCounts>{manyCounts}</lw_robberyCounts>");
                Expect("G01", capped != null && capped.robberyDays.Count == 7 && capped.robberyDays[0] == System.Math.Max(0, today - 6),
                    $"nine pairs were not capped to the newest seven: [{string.Join(",", capped?.robberyDays ?? new List<int>())}]");
                // Fix round 2 (14): the load path filters against the clock before the cap — seven real pairs plus two
                // ahead of it: the future pairs may not crowd real history out of the seven the memory keeps.
                var aheadDays = new StringBuilder();
                var aheadCounts = new StringBuilder();
                for (int i = 0; i < 7; i++)
                {
                    aheadDays.Append($"<li>{System.Math.Max(0, today - 6 + i)}</li>");
                    aheadCounts.Append($"<li>{i + 1}</li>");
                }
                aheadDays.Append($"<li>{today + 1}</li><li>{today + 2}</li>");
                aheadCounts.Append("<li>1</li><li>1</li>");
                FollowKey ahead = LoadFollowKey($"<kind>1</kind><id>11</id><label>G01 ahead</label><lw_robberyDays>{aheadDays}</lw_robberyDays><lw_robberyCounts>{aheadCounts}</lw_robberyCounts>");
                Expect("G01", ahead != null && ahead.robberyDays.Count == 7 && ahead.robberyDays[0] == System.Math.Max(0, today - 6)
                    && ahead.robberyDays[6] == today,
                    $"pairs ahead of the clock crowded real history out of the load cap: [{string.Join(",", ahead?.robberyDays ?? new List<int>())}]");
                // No cross-world state: the synthetic loads touched nothing of the live world.
                Expect("G01", comp.followed.Count == followed0 && Follows.Revision == rev1 && st.history.Count == rows0,
                    "the synthetic loads touched the live world (cross-world state)");
                Log.Message($"{T}G01 seeded reads: ok");
            }
            finally
            {
                st.history.Clear();
                st.history.AddRange(savedRows);
                st.RebuildHistoryIndex();
                fsB.pendingNewHouse = pn;
                fsB.pendingOldHouse = poh;
                fsB.pendingOldGenerations = pog;
                fsB.pendingOutgoing = po;
                fsB.pendingIncoming = pi;
            }
        }

        /// <summary>A detached FollowKey loaded through the real Scribe path (the RoadHistoryChecks LoadNode pattern); null on failure.</summary>
        private static FollowKey LoadFollowKey(string body)
        {
            string dir = Path.Combine(Path.GetTempPath(), "lw-followups-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return LoadNode<FollowKey>(dir, body);
        }

        private static T LoadNode<T>(string dir, string body) where T : class, IExposable
        {
            string file = Path.Combine(dir, "node.xml");
            File.WriteAllText(file, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Block><rec Class=\"" + typeof(T).FullName + "\">" + body + "</rec></Block>");
            T loaded = null;
            Scribe.loader.InitLoading(file);
            try { Scribe_Deep.Look(ref loaded, "rec"); }
            finally { Scribe.loader.FinalizeLoading(); }
            return loaded;
        }

        // ---- G01 on the halfway save: staged BeforeSave, rebound by ID AfterReload ------------------------------------

        private static int gTownId = -1, gFacALoadId = -1, gFacBLoadId = -1, gDestId = -1;
        private static List<int> gRecovery, gRobberyDays, gRobberyCounts;
        private static string gOldHouse, gOutgoing, gIncoming;
        private static int gOldGenerations;
        private static long gPair;
        private static readonly List<(int day, double units, int arrivals)> gRows = new List<(int, double, int)>();

        /// <summary>The destination town of G01's staged road pair, created with the marker town so the save carries both.</summary>
        private static void G01PrepareDest(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) { SkipNote("G01 stage: SKIP (no second passable tile within the camp radius)"); return; }
            CompSettlementLife dest = Town(f, f.facB, tiles[1], "G01 stage dest");
            gDestId = dest.Settlement.ID;
        }

        /// <summary>
        /// G01's staging half, immediately BeforeSave (§11): the marker town's robbery memory and recovery list (staged by
        /// Mark just before this hook) are re-read as they stand, the pending succession names are set on the fixture
        /// faction's state and dated road rows are noted on the marker pair; everything expected after the reload is
        /// captured here. Deliberately not restored — the save carries it. Skipped in the removal variant (it prepares
        /// instead, §11 G2).
        /// </summary>
        private static void G01StageBeforeSave()
        {
            if (RemovalVariant) return;
            if (gFacBLoadId < 0 || gDestId < 0 || markerTown == null || markerRecoveries == null)
            {
                SkipNote("G01 stage: SKIP (no fixture factions, destination or marker town at the save)");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction facB = Find.FactionManager.AllFactions.FirstOrDefault(x => x.loadID == gFacBLoadId);
            if (facB == null) { SkipNote("G01 stage: SKIP (the fixture faction is gone at the save)"); return; }
            FollowKey key = comp.followed.Find(k => k.kind == FollowKind.Town && k.id == markerTown.Settlement.ID);
            if (key == null) { SkipNote("G01 stage: SKIP (the marker town is not followed at the save)"); return; }
            // v0.4 N27: check the young-world precondition BEFORE mutating state — the old order overwrote the
            // pending succession names and then skipped, leaving the overwritten names on the save.
            int now = SimClock.TicksAbs;
            int today = now / GenDate.TicksPerDay;
            if (today < 2) { SkipNote("G01 stage: SKIP (the world is too young for frozen past-day rows)"); return; }
            FactionState fs = comp.StateFor(facB);
            fs.pendingNewHouse = true;
            fs.pendingOldHouse = "G01 saved old house";
            fs.pendingOldGenerations = 3;
            fs.pendingOutgoing = "G01 saved outgoing";
            fs.pendingIncoming = "G01 saved incoming";
            gOldHouse = fs.pendingOldHouse;
            gOldGenerations = fs.pendingOldGenerations;
            gOutgoing = fs.pendingOutgoing;
            gIncoming = fs.pendingIncoming;
            RoadState st = Roads.State;
            gPair = Roads.PairKey(markerTown.Settlement.ID, gDestId);
            // Only past-day rows: Note merges into the current day's row, and real traffic can still merge into it
            // between this hook and the snapshot; a past day is frozen, so the reload comparison stays exact.
            RoadHistory.Note(st, gPair, (today - 1) * GenDate.TicksPerDay + 10, 4d, 0);
            RoadHistory.Note(st, gPair, (today - 2) * GenDate.TicksPerDay + 20, 6d, 1);
            gTownId = markerTown.Settlement.ID;
            gRecovery = new List<int>(markerTown.recoveryTicks ?? new List<int>());
            gRobberyDays = new List<int>(key.robberyDays ?? new List<int>());
            gRobberyCounts = new List<int>(key.robberyCounts ?? new List<int>());
            gRows.Clear();
            foreach (RoadDay d in st.history)
                if (d != null && d.pair == gPair && d.day < today) gRows.Add((d.day, d.units, d.arrivals));
            Log.Message($"{T}G01 stage: town {gTownId}, rows {gRows.Count}, recovery {gRecovery.Count}, robbery {gRobberyDays.Count} pairs");
        }

        /// <summary>G01 on the reload half: every staged fact re-bound by ID and compared exactly with what was staged.</summary>
        private static void G01AfterReload()
        {
            if (gTownId < 0 || gRecovery == null) return; // staging skipped; its note says why
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            CompSettlementLife town = LivingWorldComponent.WorldObjectById(gTownId)?.GetComponent<CompSettlementLife>();
            Expect("G01", town != null, "the staged marker town did not survive the reload");
            if (town == null) return;
            Expect("G01", town.recoveryTicks != null && town.recoveryTicks.SequenceEqual(gRecovery),
                $"the staged recovery list did not survive: staged [{string.Join(",", gRecovery)}] vs [{string.Join(",", town.recoveryTicks ?? new List<int>())}]");
            FollowKey key = comp.followed.Find(k => k.kind == FollowKind.Town && k.id == gTownId);
            Expect("G01", key != null, "the staged follow key did not survive the reload");
            if (key != null)
            {
                Expect("G01", key.robberyDays != null && key.robberyDays.SequenceEqual(gRobberyDays) && key.robberyCounts.SequenceEqual(gRobberyCounts),
                    $"the staged robbery memory did not survive: [{string.Join(",", key.robberyDays ?? new List<int>())}] x [{string.Join(",", key.robberyCounts ?? new List<int>())}]");
                if (gRobberyDays.Count > 0)
                {
                    int noon = gRobberyDays[^1] * GenDate.TicksPerDay + GenDate.TicksPerDay / 2;
                    string line = Follows.RobberyLine(key, noon);
                    long total = 0;
                    for (int i = 0; i < gRobberyDays.Count; i++)
                        if (gRobberyDays[i] >= gRobberyDays[^1] - 6) total += gRobberyCounts[i];
                    Expect("G01", line != null && line.Contains(total.ToString()),
                        $"the survived memory does not tell the count {total} at noon of its newest day: {line}");
                }
            }
            Faction facB = Find.FactionManager.AllFactions.FirstOrDefault(x => x.loadID == gFacBLoadId);
            Expect("G01", facB != null, "the fixture faction did not survive the reload");
            if (facB != null)
            {
                FactionState fs = comp.StateFor(facB);
                Expect("G01", fs.pendingNewHouse && fs.pendingOldHouse == gOldHouse && fs.pendingOldGenerations == gOldGenerations
                    && fs.pendingOutgoing == gOutgoing && fs.pendingIncoming == gIncoming,
                    $"the staged pending succession names did not survive: {fs.pendingOldHouse}/{fs.pendingOutgoing}->{fs.pendingIncoming}");
            }
            RoadState st = Roads.State;
            Expect("G01", st != null, "no road state after the reload");
            if (st != null)
            {
                Expect("G01", gRows.Count > 0, "the staging recorded no road rows");
                foreach ((int day, double units, int arrivals) row in gRows)
                {
                    RoadDay d = st.HistoryAt(gPair, row.day);
                    Expect("G01", d != null && d.units == row.units && d.arrivals == row.arrivals,
                        $"the staged road row ({gPair},{row.day}) did not survive: {(d == null ? "none" : $"{d.units}/{d.arrivals}")}");
                }
                Expect("G01", st.historyIndex != null && st.historyIndex.Count >= gRows.Count, "the road index did not survive");
            }
            Log.Message($"{T}G01 reload: ok");
        }

        /// <summary>A deterministic world signature over everything the G rows touch (the reads must never move it).</summary>
        private static string Signature()
        {
            LivingWorldComponent c = LivingWorldComponent.Instance;
            var sb = new StringBuilder();
            foreach (FollowKey k in c.followed.OrderBy(k => (int)k.kind).ThenBy(k => k.id))
                sb.Append($"k{k.kind},{k.id},{k.label},[{string.Join("|", k.robberyDays ?? new List<int>())}]x[{string.Join("|", k.robberyCounts ?? new List<int>())}]");
            RoadState st = Roads.State;
            if (st?.history != null)
                foreach (RoadDay d in st.history.Where(d => d != null).OrderBy(d => d.day).ThenBy(d => d.pair))
                    sb.Append($";r{d.pair},{d.day},{d.units.ToString("R", CultureInfo.InvariantCulture)},{d.arrivals}");
            sb.Append($"!s{c.activeSettlements.Count},l{c.nextLegendId},n{c.IdHighWater},c{c.chronicle.Revision},f{c.legends.Count}");
            foreach (FactionState fs in c.factionStates.Where(fs => fs != null).OrderBy(fs => fs.factionId))
                sb.Append($"|p{fs.factionId},{fs.pendingNewHouse},{fs.pendingOldHouse},{fs.pendingOldGenerations},{fs.pendingOutgoing},{fs.pendingIncoming}");
            return sb.ToString();
        }

        // ---- G02: populated before cleanup, prepared twice, reload prepared, inactivity --------------------------------

        private static int g2TownId = -1, g2DestId = -1, g2FacBLoadId = -1;
        private static readonly List<int> g2Recovery = new List<int>();
        private static readonly List<int> g2RobberyDays = new List<int>(), g2RobberyCounts = new List<int>();
        private static long g2Pair;
        private static readonly List<(int day, double units, int arrivals)> g2Rows = new List<(int, double, int)>();
        private static string g2OldHouse, g2Outgoing, g2Incoming;
        private static int g2OldGenerations;

        /// <summary>Populates the four pre-cleanup details (§11 G02): pending succession names, recovery ticks, a pinned
        /// robbery on a followed town, and dated road rows with their index. Runs at the start of the suite, so the
        /// records are production-shaped and ride the halfway save naturally.</summary>
        internal static void G02Populate()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { SkipNote("G02: SKIP (no component)"); return; }
            if (!PickTwo(out Faction facA, out Faction facB)) { SkipNote("G02: SKIP (the world has fewer than two simulated factions)"); return; }
            List<PlanetTile> tiles = PoolG(2);
            if (tiles.Count < 2) { SkipNote("G02: SKIP (not two passable tiles within the camp radius)"); return; }
            CompSettlementLife town = MakeTown(facA, tiles[0], "G02 town");
            CompSettlementLife dest = MakeTown(facB, tiles[1], "G02 dest");
            g2TownId = town.Settlement.ID;
            g2DestId = dest.Settlement.ID;
            g2FacBLoadId = facB.loadID;
            if (!Follows.Toggle(FollowKind.Town, g2TownId, town.Settlement.Label))
            {
                SkipNote("G02: SKIP (the follow list is full)");
                return;
            }
            FollowKey key = comp.followed.Find(k => k.kind == FollowKind.Town && k.id == g2TownId);
            int now = SimClock.TicksAbs;
            int today = now / GenDate.TicksPerDay;
            int q = System.Math.Max(1, now / 4);
            town.recoveryTicks = new List<int> { now - 3 * q, now - 2 * q, now - q, now };
            g2Recovery.AddRange(town.recoveryTicks);
            key.robberyDays = new List<int> { System.Math.Max(0, today - 1), today };
            key.robberyCounts = new List<int> { 2, 3 };
            g2RobberyDays.AddRange(key.robberyDays);
            g2RobberyCounts.AddRange(key.robberyCounts);
            bool pending = StagePendingG2(); // v0.4 N1: its result joins the witness gate below
            RoadState st = Roads.State;
            g2Pair = Roads.PairKey(g2TownId, g2DestId);
            RoadHistory.Note(st, g2Pair, now, 9d, 1);
            RoadHistory.Note(st, g2Pair, System.Math.Max(0, today - 1) * GenDate.TicksPerDay + 10, 2d, 0);
            g2Rows.Clear();
            foreach (RoadDay d in st.history)
                if (d != null && d.pair == g2Pair) g2Rows.Add((d.day, d.units, d.arrivals));
            Log.Message($"{T}G02 populated: town {g2TownId}, rows {g2Rows.Count}, recovery {g2Recovery.Count}, robbery {g2RobberyDays.Count} pairs");
            g2Populated = pending && g2Rows.Count > 0 && g2Recovery.Count > 0 && g2RobberyDays.Count > 0; // v0.4 N1: the variant's raw witness only asserts when this fixture really staged all four
        }

        /// <summary>v0.4 N1: true once G02Populate staged all four pre-cleanup families (recovery, robbery memory, road
        /// rows, pending names). The removal variant's raw witness asserts against it.</summary>
        internal static bool g2Populated;

        /// <summary>Sets the pending succession names on the fixture faction (§11 G02). Gameplay consumes them when a
        /// succession resolves, so the prepare pass re-stages them right before preparing instead of trusting the
        /// suite-start staging. False (loud SKIP) when the faction is gone.</summary>
        private static bool StagePendingG2()
        {
            Faction facB = Find.FactionManager.AllFactions.FirstOrDefault(x => x.loadID == g2FacBLoadId);
            if (facB == null) return false;
            FactionState fs = LivingWorldComponent.Instance.StateFor(facB);
            fs.pendingNewHouse = true;
            fs.pendingOldHouse = "G02 old house";
            fs.pendingOldGenerations = 2;
            fs.pendingOutgoing = "G02 outgoing";
            fs.pendingIncoming = "G02 incoming";
            g2OldHouse = fs.pendingOldHouse;
            g2OldGenerations = fs.pendingOldGenerations;
            g2Outgoing = fs.pendingOutgoing;
            g2Incoming = fs.pendingIncoming;
            return true;
        }

        /// <summary>Creates a town the way the fixture does, without registering it with any fixture (G02's towns outlive the case).</summary>
        private static CompSettlementLife MakeTown(Faction fac, PlanetTile tile, string name)
        {
            var st = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
            st.Tile = tile;
            st.SetFaction(fac);
            st.Name = name;
            CompSettlementLife life = st.GetComponent<CompSettlementLife>();
            if (life == null) throw new Skip("the test town has no settlement life component");
            Find.WorldObjects.Add(st);
            Rand.PushState(0x4732); // "G02"
            try { SettlementEconomy.Seed(life); }
            finally { Rand.PopState(); }
            LivingWorldComponent.Instance.activeSettlements.Add(life);
            LivingWorldComponent.Instance.StateFor(fac).settlements.Add(life);
            return life;
        }

        private static bool PickTwo(out Faction a, out Faction b)
        {
            a = null; b = null;
            foreach (FactionState fs in LivingWorldComponent.Instance.factionStates)
            {
                Faction fac = fs?.faction;
                if (fac == null || fac.IsPlayer || fac.defeated || fac.loadID < 0 || fac.def.permanentEnemy) continue;
                if (!FactionState.IsSimulated(fac)) continue;
                if (a == null) a = fac;
                else if (b == null) { b = fac; return true; }
            }
            return false;
        }

        private static List<PlanetTile> PoolG(int count)
        {
            Map map = Neighbourhood.Home;
            PlanetTile home = map.Tile;
            float radius = Tuning.T.banditNearRadius;
            var pool = new List<PlanetTile>();
            Territory.PassableWithin(home, 24, pool);
            pool.RemoveAll(t => t == home || !Camps.TileOk(t));
            pool.RemoveAll(t => Find.WorldGrid.ApproxDistanceInTiles(home, t) > radius - 8f);
            pool.SortBy(t => Find.WorldGrid.ApproxDistanceInTiles(home, t));
            return pool.Take(count).ToList();
        }

        /// <summary>The precondition of the prepare passes (§11 G02): all four details populated before cleanup.</summary>
        private static void RequireG2Populated()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Expect("G02", g2TownId >= 0 && comp.activeSettlements.Any(s => s != null && s.Settlement.ID == g2TownId
                && s.recoveryTicks != null && s.recoveryTicks.Count > 0), "no town carries recoveries before cleanup");
            Expect("G02", comp.followed.Any(k => k != null && k.kind == FollowKind.Town && k.id == g2TownId
                && k.robberyCounts != null && k.robberyCounts.Count > 0), "no followed town carries a pinned robbery before cleanup");
            Faction facB = Find.FactionManager.AllFactions.FirstOrDefault(x => x.loadID == g2FacBLoadId);
            Expect("G02", facB != null && comp.StateFor(facB).pendingNewHouse && comp.StateFor(facB).pendingOutgoing == g2Outgoing
                && comp.StateFor(facB).pendingIncoming == g2Incoming, "no faction carries the pending succession before cleanup");
            RoadState st = Roads.State;
            Expect("G02", st != null && g2Rows.Count > 0 && st.HistoryAt(g2Pair, g2Rows[0].day) != null && st.historyIndex != null && st.historyIndex.Count > 0,
                "no road rows or index before cleanup");
        }

        /// <summary>Prepare twice; after each pass assert the cleared fields and the retained historical facts (§11 G02).</summary>
        private static void PrepareTwiceAssert(string where)
        {
            if (!StagePendingG2()) { SkipNote($"{where}: SKIP (the faction is gone before cleanup)"); return; }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            RequireG2Populated(); // v0.4 N1: this is the raw witness for all four families (exact staged values, before the preparation)
            for (int pass = 1; pass <= 2; pass++)
            {
                int legends = comp.legends.Count, nextLegend = comp.nextLegendId, rev = comp.chronicle.Revision, settlements = comp.activeSettlements.Count;
                LivingWorldMod.PrepareForRemoval();
                AssertCleared($"{where} pass {pass}", legends);
                AssertRetained($"{where} pass {pass}", legends, nextLegend, rev, settlements);
            }
            Log.Message($"{T}{where}: prepared twice, cleared fields and retained facts ok");
        }

        /// <summary>The cleared fields (§11 G02): recovery, last trade, pinned robberies, pending succession, road rows and index.</summary>
        private static void AssertCleared(string where, int legends)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Expect("G02", comp.preparedForRemoval, $"{where}: the component is not marked prepared for removal");
            foreach (CompSettlementLife life in comp.activeSettlements)
            {
                if (life == null) continue;
                if (life.recoveryTicks != null && life.recoveryTicks.Count > 0)
                {
                    Expect("G02", false, $"{where}: {life.Settlement.Label} still carries {life.recoveryTicks.Count} recovery ticks");
                    break;
                }
                if (life.LastTrade != null)
                {
                    Expect("G02", false, $"{where}: {life.Settlement.Label} still carries a last trade");
                    break;
                }
            }
            Expect("G02", !comp.followed.Any(k => k != null && k.robberyCounts != null && k.robberyCounts.Count > 0),
                $"{where}: pinned robberies survived the preparation");
            foreach (FactionState fs in comp.factionStates)
            {
                if (fs == null) continue;
                if (fs.pendingNewHouse || fs.pendingOldHouse != null || fs.pendingOutgoing != null || fs.pendingIncoming != null || fs.pendingOldGenerations != 0)
                {
                    Expect("G02", false, $"{where}: faction {fs.factionId} still carries pending succession state");
                    break;
                }
            }
            RoadState st = Roads.State;
            Expect("G02", st == null || st.history.Count == 0, $"{where}: {st?.history.Count ?? -1} road history rows survived the preparation");
            Expect("G02", st == null || st.historyIndex == null || st.historyIndex.Count == 0, $"{where}: the road index survived the preparation");
        }

        /// <summary>The retained historical facts (§11 G02): legends, next legend id, chronicle revision and the settlements themselves.</summary>
        private static void AssertRetained(string where, int legends, int nextLegend, int rev, int settlements)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Expect("G02", comp.legends.Count == legends, $"{where}: the legends moved ({legends} -> {comp.legends.Count})");
            Expect("G02", comp.nextLegendId == nextLegend, $"{where}: nextLegendId moved ({nextLegend} -> {comp.nextLegendId})");
            Expect("G02", comp.chronicle.Revision == rev, $"{where}: the chronicle revision moved ({rev} -> {comp.chronicle.Revision})");
            Expect("G02", comp.activeSettlements.Count == settlements, $"{where}: the settlements moved ({settlements} -> {comp.activeSettlements.Count})");
        }

        /// <summary>G02's end-of-run hook: the in-memory checks run last in the default suite (§11 G2); the variant checks inactivity instead.
        /// Returns nothing — Expect records into the shared problems list that Finish carries, and returning it here would double-count.</summary>
        internal static IEnumerable<string> G02Checks()
        {
            if (RemovalVariant) PreparedInactivity();
            else PrepareTwiceAssert("G02");
            return Enumerable.Empty<string>();
        }

        /// <summary>The variant's before-save hook, registered LAST (at the end of Run): prepare twice before the midpoint
        /// save, assert after each pass. Once only — the run may save more than once, and a second pass would re-assert
        /// the same cleared fields.</summary>
        private static bool g2VariantPrepared;

        private static void G02VariantPrepare()
        {
            if (g2VariantPrepared) return;
            g2VariantPrepared = true;
            try
            {
                // v0.4 N1 (review 09): the raw witness is an Expect, taken here — after every staging hook has run, this
                // hook being the last BeforeSave hook. When G02Populate staged its four families they must all still be
                // populated at this point; an empty one means a stager ran out of order or restaged cleared data.
                LivingWorldComponent vcomp = LivingWorldComponent.Instance;
                int vRecoveries = vcomp?.activeSettlements?.Count(l => l != null && l.recoveryTicks != null && l.recoveryTicks.Count > 0) ?? 0;
                int vRobberyPairs = vcomp?.followed?.Count(k => k != null && k.robberyCounts != null && k.robberyCounts.Count > 0) ?? 0; // v0.4 N1: the field every cleared-state assertion reads
                int vRoadRows = Roads.State?.history?.Count ?? 0;
                int vPendingNames = vcomp?.factionStates?.Count(fs => fs != null &&
                    (fs.pendingNewHouse || fs.pendingOldHouse != null || fs.pendingOutgoing != null || fs.pendingIncoming != null)) ?? 0;
                Log.Message($"{T}G02 variant: pre-prepare families recoveries={vRecoveries} robberyPairs={vRobberyPairs} roadRows={vRoadRows} pendingNames={vPendingNames}");
                if (g2Populated)
                {
                    Expect("G02", vRecoveries > 0, "no recovery was staged before the variant prepared (the cleared-state proof is vacuous)");
                    Expect("G02", vRobberyPairs > 0, "no robbery memory was staged before the variant prepared (the cleared-state proof is vacuous)");
                    Expect("G02", vRoadRows > 0, "no road history row existed before the variant prepared (the cleared-state proof is vacuous)");
                }
                // The pending names may legitimately be empty here: gameplay consumes them between this hook and the
                // preparation, and RequireG2Populated witnesses the re-staged exact values immediately before it.
                else SkipNote("G02 variant: the witness is weak — G02Populate did not stage its four families (its SKIP above says why)");
                PrepareTwiceAssert("G02 variant");
            }
            catch (Skip ex) { SkipNote($"G02 variant: SKIP ({ex.Message})"); }
            catch (Exception e) { problems.Add($"G02 variant: threw {e.GetType().Name}: {e.Message}"); Log.Message($"{T}G02 variant: threw {e}"); }
        }

        private static int vLegends, vNextLegendId, vPartyCount, vErrors;

        /// <summary>The prepared save reloaded: the preparation survived, the mod runs with everything off, the baseline is recorded.</summary>
        private static void PreparedReloadChecks()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            // v0.4 N1: the variant's reload reads only mean something if the preparation ran before the save; a Run that
            // never reached its last line would leave these assertions checking an unprepared world.
            Expect("G02", g2VariantPrepared, "the variant never prepared before the save (Run did not reach its last line)");
            Expect("G02", comp != null && comp.preparedForRemoval, "the prepared flag did not survive the reload");
            if (comp == null || !comp.preparedForRemoval) return;
            Expect("G02", !LivingWorldMod.Settings.simulateEconomy, "the reloaded prepared world still simulates the economy");
            Expect("G02", !LivingWorldMod.Settings.simulateDiplomacy && !LivingWorldMod.Settings.worldParties, "the reloaded prepared world still runs subsystems");
            Expect("G02", !comp.followed.Any(k => k != null && k.id == g2TownId), "the G02 follow key survived the prepared reload");
            // v0.4 review 09: all four cleared families on the reloaded prepared save — the pending succession strings,
            // the marker town's recoveries, the pinned robbery memory and the dated road history with its index.
            Expect("G02", !comp.factionStates.Any(fs => fs != null &&
                (fs.pendingNewHouse || fs.pendingOldHouse != null || fs.pendingOutgoing != null || fs.pendingIncoming != null)),
                "a pending succession name survived the prepared reload");
            if (markerTown != null)
            {
                CompSettlementLife marker = LivingWorldComponent.WorldObjectById(markerTown.Settlement.ID)?.GetComponent<CompSettlementLife>();
                Expect("G02", marker == null || marker.recoveryTicks == null || marker.recoveryTicks.Count == 0,
                    "the marker town's recoveries survived the prepared reload");
                Expect("G02", !comp.followed.Any(k => k != null && k.kind == FollowKind.Town && k.id == markerTown.Settlement.ID &&
                    k.robberyCounts != null && k.robberyCounts.Count > 0),
                    "the pinned robbery memory survived the prepared reload");
            }
            Expect("G02", Roads.State == null || Roads.State.history.Count == 0, "road history rows survived the prepared reload");
            Expect("G02", Roads.State == null || Roads.State.historyIndex == null || Roads.State.historyIndex.Count == 0,
                "the road history index survived the prepared reload");
            vLegends = comp.legends.Count;
            vNextLegendId = comp.nextLegendId;
            vPartyCount = WorldParty.All.Count;
            vErrors = AutoTest.ErrorCount;
            Log.Message($"{T}G02 variant: prepared reload ok, inactivity baseline recorded (parties {vPartyCount})");
        }

        /// <summary>Inactivity over the rest of the run: the dormant world records nothing, spawns nobody, logs nothing.</summary>
        private static void PreparedInactivity()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Expect("G02", comp.preparedForRemoval, "the prepared flag was lost after the reload");
            Expect("G02", comp.legends.Count == vLegends, $"the dormant world kept writing legends ({vLegends} -> {comp.legends.Count})");
            Expect("G02", comp.nextLegendId == vNextLegendId, $"the dormant world kept issuing legend ids ({vNextLegendId} -> {comp.nextLegendId})");
            Expect("G02", WorldParty.All.Count == vPartyCount, $"the dormant world spawned parties ({vPartyCount} -> {WorldParty.All.Count})");
            Expect("G02", AutoTest.ErrorCount == vErrors, $"{AutoTest.ErrorCount - vErrors} errors logged by the dormant world");
        }

        // ---- G2 removal fixtures (§11 G2) -------------------------------------------------------------------------------

        /// <summary>Clears the optional followup data so the removal control pair (LW-baseline-raw/LW-baseline) carries no
        /// followup fixtures, naturally accumulated history included (§11 G2). Called at the start of the removal saves,
        /// before the first save of the control pair.</summary>
        internal static void ClearFollowupData(LivingWorldComponent comp)
        {
            foreach (CompSettlementLife life in comp.activeSettlements)
                if (life != null) life.recoveryTicks?.Clear();
            foreach (Settlement town in Find.WorldObjects.Settlements)
                if (town.GetComponent<CompSettlementLife>() is { } life) life.LastTrade = null;
            foreach (FactionState fs in comp.factionStates)
                if (fs != null)
                {
                    fs.pendingNewHouse = false;
                    fs.pendingOldHouse = null;
                    fs.pendingOldGenerations = 0;
                    fs.pendingOutgoing = null;
                    fs.pendingIncoming = null;
                }
            comp.followed.Clear();
            Follows.Revision++;
            if (Roads.State is { } st)
            {
                st.history.Clear();
                st.historyIndex?.Clear();
                st.historyVersion++;
            }
        }

        /// <summary>Stages the four populated details immediately before LW-removal-raw (§11 G2): recovery ticks on a town,
        /// a pinned robbery on its follow key, the pending succession names on a simulated faction and dated road rows with
        /// their index on the pair between the two towns. Asserts the positive passive values; throws when a detail cannot
        /// be staged, so the removal gate fails loudly instead of passing without the fixtures.</summary>
        internal static void SeedRemoval(LivingWorldComponent comp)
        {
            List<CompSettlementLife> towns = comp.activeSettlements.Where(s => s != null && s.Settlement != null).Take(2).ToList();
            if (towns.Count < 2) throw new InvalidOperationException("SeedRemoval: fewer than two active settlements to stage on");
            CompSettlementLife townA = towns[0], townB = towns[1];
            int now = SimClock.TicksAbs;
            int today = now / GenDate.TicksPerDay;
            int q = System.Math.Max(1, now / 4);
            townA.recoveryTicks = new List<int> { now - 3 * q, now - 2 * q, now - q, now };
            if (!Follows.Is(FollowKind.Town, townA.Settlement.ID) && !Follows.Toggle(FollowKind.Town, townA.Settlement.ID, townA.Settlement.Label))
                throw new InvalidOperationException("SeedRemoval: the follow list is full");
            FollowKey key = comp.followed.Find(k => k != null && k.kind == FollowKind.Town && k.id == townA.Settlement.ID);
            if (key == null) throw new InvalidOperationException("SeedRemoval: the follow key did not stage");
            key.robberyDays = new List<int> { System.Math.Max(0, today - 1), today };
            key.robberyCounts = new List<int> { 2, 3 };
            Faction fac = null;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs?.faction;
                if (f == null || f.IsPlayer || f.defeated || f.loadID < 0 || f.def.permanentEnemy) continue;
                if (!FactionState.IsSimulated(f)) continue;
                fac = f;
                break;
            }
            if (fac == null) throw new InvalidOperationException("SeedRemoval: the world has no simulated faction for the pending names");
            FactionState state = comp.StateFor(fac);
            state.pendingNewHouse = true;
            state.pendingOldHouse = "Removal old house";
            state.pendingOldGenerations = 2;
            state.pendingOutgoing = "Removal outgoing";
            state.pendingIncoming = "Removal incoming";
            RoadState st = Roads.State;
            if (st == null) throw new InvalidOperationException("SeedRemoval: no road state");
            long pair = Roads.PairKey(townA.Settlement.ID, townB.Settlement.ID);
            RoadHistory.Note(st, pair, now, 9d, 1);
            RoadHistory.Note(st, pair, System.Math.Max(0, today - 1) * GenDate.TicksPerDay + 10, 2d, 0);
            // Positive passive values: every staged detail reads back as staged.
            if (townA.recoveryTicks == null || townA.recoveryTicks.Count != 4) throw new InvalidOperationException("SeedRemoval: the recovery ticks did not stage");
            if (key.robberyCounts == null || key.robberyCounts.Count != 2) throw new InvalidOperationException("SeedRemoval: the pinned robbery did not stage");
            if (!state.pendingNewHouse || state.pendingOutgoing != "Removal outgoing" || state.pendingIncoming != "Removal incoming")
                throw new InvalidOperationException("SeedRemoval: the pending succession names did not stage");
            if (st.HistoryAt(pair, RoadHistory.DayOf(now)) == null || st.historyIndex == null || st.historyIndex.Count == 0)
                throw new InvalidOperationException("SeedRemoval: the road rows or the index did not stage");
            Log.Message($"{T}SeedRemoval: staged recovery/robbery/pending/road on towns {townA.Settlement.ID}/{townB.Settlement.ID}, faction {fac.loadID}");
        }
    }
}