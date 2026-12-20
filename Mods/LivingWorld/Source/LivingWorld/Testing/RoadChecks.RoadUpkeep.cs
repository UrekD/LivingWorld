using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Roadmap 5.4 (inspect one road stretch), plan <c>roads</c>: the RI0–RI9 cases (v05-plan 5.4, Tests; round-1 review
    /// fixes 01–05, 08–13). Rules: a case whose precondition cannot be staged logs a loud SKIP (with the reason) and is
    /// counted as skipped, never as run; an injected fault must be asserted to have fired before the case's own checks
    /// mean anything; no test def is ever created (only <see cref="LWRoadDefOf"/>'s vanilla roads) and no letter or
    /// chronicle entry is allowed to reach the save. Every row assertion goes through the rendered rows (the same path
    /// FillTab draws: TraceRows/AppendRoads + RoadUpkeepLine), never through a re-derived expectation of the reader
    /// under test: the upkeep line must be a positive witness (a null line fails), and the adjacent link line is compared
    /// exactly. Coverage (review 13): completed, skipped and failed cases are tracked separately and the required set is
    /// asserted at the end; a skip is a coverage failure on the plans that must run every case.
    /// Nothing here writes save data: the reloads go through a temp file that is deleted, and every fixture link is
    /// restored (and the swapped ledger/stats/drawing fields put back) in a finally.
    /// </summary>
    public static partial class RoadChecks
    {
        private enum UpkeepCaseState { Pending, Ran, Skipped }

        private static readonly Dictionary<string, UpkeepCaseState> upkeepStates = new Dictionary<string, UpkeepCaseState>();
        private static readonly string[] upkeepRequired = { "RI0", "RI1", "RI2", "RI3", "RI4", "RI5", "RI6", "RI7", "RI8", "RI9" };

        private static void ChkU(List<string> bad, string id, bool ok, string why)
        {
            if (!ok) bad.Add($"roads (road upkeep {id}): {why}");
        }

        private static void UpkeepSkip(string caseId, string need)
        {
            upkeepStates[caseId] = UpkeepCaseState.Skipped;
            Log.Message($"{Tag}road upkeep {caseId}: SKIP — {need}");
        }

        private static void UpkeepDone(string caseId)
        {
            upkeepStates[caseId] = UpkeepCaseState.Ran;
            Log.Message($"{Tag}road upkeep {caseId}: ran");
        }

        internal static void RoadUpkeepCases(List<string> bad)
        {
            foreach (string id in upkeepRequired) upkeepStates[id] = UpkeepCaseState.Pending;
            int failures0 = bad.Count;
            RunUpkeepCase(bad, "RI0", RI0_OrphanedCrossing);
            RunUpkeepCase(bad, "RI1", RI1_Census);
            RunUpkeepCase(bad, "RI2", RI2_EditAndInterruptedJob);
            RunUpkeepCase(bad, "RI3", RI3_MergeSplitCrewPhase);
            RunUpkeepCase(bad, "RI4", RI4_ReloadMidJob);
            RunUpkeepCase(bad, "RI5", RI5_DlcGate);
            RunUpkeepCase(bad, "RI6", RI6_HiddenInfrastructure);
            RunUpkeepCase(bad, "RI7", RI7_HideShowNoOrphans);
            RunUpkeepCase(bad, "RI8", RI8_SelectionCost);
            RunUpkeepCase(bad, "RI9", RI9_LiveReadTransitions);
            int ran = upkeepStates.Count(kv => kv.Value == UpkeepCaseState.Ran);
            int skipped = upkeepStates.Count(kv => kv.Value == UpkeepCaseState.Skipped);
            int failed = bad.Count - failures0;
            Log.Message($"{Tag}road upkeep: ran={ran} skipped={skipped} failed={failed} of {upkeepRequired.Length}");
            foreach (string id in upkeepRequired)
                if (upkeepStates[id] != UpkeepCaseState.Ran)
                    bad.Add($"roads (road upkeep): {id} did not run to its end (state {upkeepStates[id]}); every case is required on these plans");
        }

        private static void RunUpkeepCase(List<string> bad, string id, Action<List<string>> body)
        {
            int before = bad.Count;
            Guard(bad, "road upkeep " + id, () => body(bad));
            if (bad.Count > before && upkeepStates[id] == UpkeepCaseState.Pending)
                Log.Message($"{Tag}road upkeep {id}: checks failed ({bad.Count - before})");
        }

        // ---- Row witnesses (the rendered rows, the same path FillTab draws) ----

        /// <summary>The roads section of the rendered rows for a tile selection (TraceRows' road part), or null when the
        /// selection or the pane is not available. Read-only: no ledger, version or RNG change (RI8 measures this).</summary>
        private static List<string> TraceRoadRows(TraceSelection selection)
        {
            if (selection.Component?.world?.UI == null) return null;
            List<string> rows = WITab_LocalTraces.TraceRows(selection);
            int header = rows.IndexOf("LW_Traces_Roads".Translate());
            return header < 0 ? new List<string>() : rows.GetRange(header, rows.Count - header);
        }

        /// <summary>Selects a tile through the real selector and reads its rows; restores the previous selection. Null when
        /// the live pane cannot take the selection (a loud per-case skip, never a silent pass).</summary>
        private static List<string> SelectTileRows(LivingWorldComponent comp, int tileIndex, out TraceSelection selection)
        {
            selection = default;
            WorldInterface ui = comp?.world?.UI;
            PlanetLayer surface = Roads.Surface();
            if (ui?.selector == null || surface == null || (uint)tileIndex >= (uint)surface.TilesCount) return null;
            Action restore = RoadChecks.PreserveRoadSelection(ui);
            try
            {
                ui.selector.ClearSelection();
                ui.selector.SelectedLayer = surface;
                ui.selector.SelectedTile = new PlanetTile(tileIndex, surface);
                if (!TraceSelection.TryGet(out selection) || selection.Object != null || selection.TileIndex != tileIndex) return null;
                return TraceRoadRows(selection);
            }
            finally { restore(); }
        }

        /// <summary>The upkeep line a stretch renders right now (read fresh from live state, the way the pane draws it),
        /// null when the stretch carries no distinct fact or has no pane.</summary>
        private static string UpkeepRow(LivingWorldComponent comp, int tileIndex, int neighbor) =>
            WITab_LocalTraces.RoadUpkeepLine(comp, tileIndex, neighbor);

        /// <summary>The category words the upkeep line must carry for the expected classification, from the keyed strings
        /// themselves (the rows are compared as whole strings elsewhere; here the category is the witness).</summary>
        private static string CategoryText(string key) => key.Translate();

        // ---- Fixtures shared by the cases ----

        /// <summary>A staged open contract naming the pair, with the given recorded edges; no letter, no chronicle.</summary>
        private static RoadContract StageContract(RoadState st, int id, RoadContractPhase phase, int payer, int other, List<long> edges)
        {
            var c = new RoadContract
            {
                id = id, phase = phase, payerTownId = payer, otherTownId = other,
                payerFactionId = -1, otherFactionId = -1,
                payerTownName = "FixturePayer", otherTownName = "FixtureOther",
                amount = 100, deadlineTick = SimClock.Now + GenDate.TicksPerDay,
            };
            if (phase != RoadContractPhase.Open) c.endedTick = SimClock.Now - 100;
            foreach (long key in edges) { c.edges.Add(key); c.edgeCaravans.Add(-1); }
            st.contracts.Add(c);
            return c;
        }

        /// <summary>
        /// RI0 — the 0.3.1 repro in the task's wording (specs/orphan-road-fix.md), as one combined sequence (review 11):
        /// an unpaid sole claimant times out on one pair, and a free completion on a different crossing pair must not
        /// orphan either. Route A lays the first link of pair P1 alone, blocks unpaid on the last and times out: it must
        /// stay on as that link's decay owner. A crosser then free-completes over existing links of pair P2 (different
        /// tiles, no link shared with P1) where it is the last claim on each: it must stay on as their decay owner too,
        /// and every crossed link must still wear back to its baseline. RED if either retention is reverted (a dropped
        /// free-completed route leaves its links unclaimed and they never wear); green on the current base means the
        /// defect does not reproduce.
        /// </summary>
        private static void RI0_OrphanedCrossing(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || !Roads.Active || c.roadState == null)
            {
                UpkeepSkip("RI0", "no roads ledger in this world");
                return;
            }
            var pair = c.activeSettlements.Where(t => t.Active).GroupBy(t => t.Settlement.Faction).FirstOrDefault(g => g.Count() >= 2);
            if (pair == null || !FindChain(surface, 3, out List<int> p1) || !FindChain(surface, 3, out List<int> p2, skip: 1)
                || p1.Any(t => p2.Contains(t)))
            {
                UpkeepSkip("RI0", "needs two towns of one faction and two disjoint bare three-tile chains");
                return;
            }
            FactionState fs = c.ExistingStateFor(pair.Key);
            if (fs == null)
            {
                UpkeepSkip("RI0", "no faction state for the town pair");
                return;
            }
            RoadDef dirt = LWRoadDefOf.DirtRoad;
            long e1 = Roads.EdgeKey(p1[0], p1[1]);          // the timed-out owner's link (pair P1)
            long e2 = Roads.EdgeKey(p2[0], p2[1]);          // the free-completed crosser's first link (pair P2)
            long e3 = Roads.EdgeKey(p2[1], p2[2]);          // the crosser's second link
            var prior = (c.roadState, c.chronicle, fs.treasury,
                         Roads.StatEdgesLaid, Roads.StatEdgesDegraded, Roads.StatRoutesFinished, Roads.StatRoutesAbandoned, Roads.StatPlayerEdges);
            var drawing = new[] { "<Version>k__BackingField", "redrawPending", "redrawUrgent" }
                .Select(name => AccessTools.Field(typeof(Roads), name)).ToDictionary(field => field, field => field.GetValue(null));
            int wore = 0;
            Rand.PushState();
            try
            {
                c.roadState = new RoadState(); // isolated: the wear loop must not touch the run's own ledger
                c.chronicle = new ChronicleLog(); // nothing this case does can be recorded
                RoadState st = c.roadState;
                fs.treasury = 10_000f;
                // --- P1: the unpaid sole claimant times out and is kept as the decay owner ---
                var owner = new RoadRoute
                {
                    id = 21,
                    builderId = pair.First().Settlement.ID,
                    otherId = pair.Last().Settlement.ID,
                    factionId = fs.factionId,
                    def = dirt.defName,
                    tiles = new List<int> { p1[0], p1[1], p1[2] },
                };
                st.Add(owner);
                Roads.StepOneRoute(c, owner); // lays the first link: the sole claim on it
                ChkU(bad, "RI0", owner.changed == 1 && st.Edge(e1) is RoadEdge held && held.claims.SequenceEqual(new[] { 21 }),
                    "the owner did not lay the first link as its sole claim");
                fs.treasury = Tuning.T.roadTreasuryReserve; // the last link is unpaid
                Roads.StepOneRoute(c, owner);
                ChkU(bad, "RI0", owner.state == RouteState.Blocked && owner.changed == 1, "the owner did not block unpaid on the last link");
                owner.blockedSince = SimClock.Now - Tuning.T.roadBlockedDaysToAbandon * GenDate.TicksPerDay;
                Roads.StepOneRoute(c, owner); // the sole blocked claimant times out
                ChkU(bad, "RI0", st.Route(21) is RoadRoute kept && kept.state == RouteState.Abandoned && kept.decaying
                    && st.Edge(e1) != null && st.Edge(e1).claims.SequenceEqual(new[] { 21 }),
                    "the timed-out sole claimant was forgotten instead of kept as the decay owner");
                // --- P2 (a different pair): pre-lay both links, then free-complete across them ---
                if (Roads.LaySegment(p2[0], p2[1], dirt) != LayResult.Changed || Roads.LaySegment(p2[1], p2[2], dirt) != LayResult.Changed)
                {
                    ChkU(bad, "RI0", false, "could not pre-lay the crossing pair's links");
                    return;
                }
                var crosser = new RoadRoute
                {
                    id = 22,
                    builderId = pair.First().Settlement.ID,
                    otherId = pair.Last().Settlement.ID,
                    factionId = fs.factionId,
                    def = dirt.defName,
                    tiles = new List<int> { p2[0], p2[1], p2[2] },
                };
                st.Add(crosser);
                Roads.StepOneRoute(c, crosser); // free completion on the existing edges: both links satisfied, changed == 0
                ChkU(bad, "RI0", crosser.changed == 0 && !crosser.Building, "the crosser did not finish for free");
                ChkU(bad, "RI0", st.Route(22) is RoadRoute keptCross && keptCross.state == RouteState.Abandoned && keptCross.decaying
                    && st.Edge(e2)?.claims.SequenceEqual(new[] { 22 }) == true && st.Edge(e3)?.claims.SequenceEqual(new[] { 22 }) == true,
                    "the free-completed sole claimant was dropped instead of kept as the decay owner of its crossings");
                // --- both pairs wear back to their baselines through the retained claimants ---
                while ((st.Edge(e1) != null || st.Edge(e2) != null) && wore++ < 80) Roads.Degrade(c, st, Tuning.T);
                ChkU(bad, "RI0", Roads.RoadBetween(p1[0], p1[1]) == null, "the timed-out owner's link never returned to its baseline");
                ChkU(bad, "RI0", Roads.RoadBetween(p2[0], p2[1]) == null, "free completion orphaned the crossed link: it never returned to its baseline");
                ChkU(bad, "RI0", Roads.RoadBetween(p2[1], p2[2]) == null, "the crosser's second link never returned to its baseline");
                ChkU(bad, "RI0", st.Route(21) == null && st.Route(22) == null, "a retained decay owner was never forgotten after the wear");
                Log.Message($"{Tag}road upkeep RI0: ran ({wore} wear checks, pairs P1={p1[0]}-{p1[1]} P2={p2[0]}-{p2[1]})");
            }
            finally
            {
                (c.roadState, c.chronicle, fs.treasury, Roads.StatEdgesLaid, Roads.StatEdgesDegraded, Roads.StatRoutesFinished, Roads.StatRoutesAbandoned, Roads.StatPlayerEdges) = prior;
                foreach (KeyValuePair<FieldInfo, object> kv in drawing) kv.Key.SetValue(null, kv.Value);
                Roads.RestoreLink(p1[0], p1[1], null);
                Roads.RestoreLink(p1[1], p1[2], null);
                Roads.RestoreLink(p2[0], p2[1], null);
                Roads.RestoreLink(p2[1], p2[2], null);
                Rand.PopState();
            }
            UpkeepDone("RI0");
        }

        /// <summary>
        /// RI1 — the roadmap gate census, per run (review 10): the visible reciprocal surface pairs are enumerated
        /// independently of the reader under test (own walk of the surface, own reciprocity rules), and the reader's
        /// accepted keys and counts are compared against that independent set both ways. A zero reported deliberately is
        /// evidence, a missing count is not; the set must not be empty while the ledger holds any entry (positive
        /// witness). Categories come from the ledger with the RoadSupport eligibility (a building or kept-up route
        /// supports; a decaying finished route declines; an abandoned one never reads as maintained), and the four
        /// categories partition every link.
        /// </summary>
        private static void RI1_Census(List<string> bad)
        {
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || !Roads.Active || c.roadState == null)
            {
                UpkeepSkip("RI1", "no roads ledger in this world");
                return;
            }
            PlanetLayer surface = Find.WorldGrid.Surface;
            RoadState ledger = c.roadState;
            // The independent walk: every canonical pair with a unique reciprocal visible link, classified from the ledger.
            var expected = IndependentCensus(ledger);
            // The reader's own view of the same stretch must agree key for key AND category for category (review 10: the
            // logged categories are the reader's own, and the walk's classification is checked against them, not swapped for it).
            var walkCounts = new SortedDictionary<string, int>();
            var readerCounts = new SortedDictionary<string, int>();
            int reads = 0, mismatched = 0;
            var tried = new HashSet<long>();
            var accepted = new HashSet<long>();
            for (int t = 0; t < surface.TilesCount; t++)
            {
                if (TileOf(surface, t) is not SurfaceTile tile || tile.Roads == null) continue;
                foreach (SurfaceTile.RoadLink link in tile.Roads)
                {
                    int n = link.neighbor.tileId;
                    if (n <= t || link.road == null) continue;
                    long key = Roads.EdgeKey(t, n);
                    if (!tried.Add(key)) continue;
                    if (WITab_LocalTraces.ReadUpkeep(c, t, n) is not RoadUpkeep u) continue;
                    accepted.Add(key);
                    reads++;
                    string walked = expected.TryGetValue(key, out string cat) ? cat : "<none>";
                    string read = CategoryName(u.category);
                    Count(walkCounts, walked);
                    Count(readerCounts, read);
                    if (walked == "<none>" || u.def != link.road)
                    {
                        ChkU(bad, "RI1", false, $"link {t}-{n}: the reader accepted a key or def the independent walk does not have");
                        continue;
                    }

                    if (walked != read)
                    {
                        mismatched++;
                        ChkU(bad, "RI1", false, $"link {t}-{n}: the walk reads {walked}, the reader reads {read}");
                    }
                }
            }

            foreach (KeyValuePair<long, string> kv in expected)
                if (!accepted.Contains(kv.Key)) ChkU(bad, "RI1", false, $"link {kv.Key}: the independent walk sees a link the reader dropped");
            Log.Message($"{Tag}road upkeep RI1 census: links={expected.Count} read={reads} reader[" + string.Join(" ", readerCounts.Select(kv => $"{kv.Key}={kv.Value}")) + $"] walk[" + string.Join(" ", walkCounts.Select(kv => $"{kv.Key}={kv.Value}")) + $"] mismatched={mismatched}");
            int total = readerCounts.Values.Sum();
            ChkU(bad, "RI1", expected.Count == total && readerCounts.Count > 0,
                $"the reader's own categories do not partition the links ({expected.Count} vs {total} over {readerCounts.Count} categories)");
            ChkU(bad, "RI1", mismatched == 0, $"{mismatched} links where the reader's category is not the walk's");
            ChkU(bad, "RI1", expected.Count == 0 || (reads > 0 && reads == expected.Count),
                $"the reader accepted {reads} of {expected.Count} independently enumerated links (zero reads with a non-empty ledger is not a witness)");
            UpkeepDone("RI1");
        }

        private static void Count(SortedDictionary<string, int> into, string key) =>
            into[key] = into.TryGetValue(key, out int n) ? n + 1 : 1;

        /// <summary>The reader's category in the census vocabulary (the same words the independent walk uses).</summary>
        private static string CategoryName(UpkeepCategory category) => category switch
        {
            UpkeepCategory.World => "world",
            UpkeepCategory.Unclaimed => "unknown",
            UpkeepCategory.Claimed => "supported",
            UpkeepCategory.Shared => "shared",
            UpkeepCategory.Mixed => "mixed",
            UpkeepCategory.Decaying => "decaying",
            UpkeepCategory.Replaced => "replaced",
            UpkeepCategory.Player => "player",
            _ => "?",
        };

        /// <summary>The independent census walk (RI1/RI5): every canonical pair with a unique reciprocal visible link,
        /// classified from the ledger with the same eligibility the pane uses — a building or kept-up route maintains,
        /// a route gone quiet or abandoned declines, a player caravan's link is held up by construction and never
        /// wears, an entry whose written road is not the one standing here differs from the record (and an unresolved
        /// written def reads unknown: the record says nothing), and a pair with
        /// no entry at all is a world road nobody recorded. Keys are canonical edge keys.</summary>
        private static Dictionary<long, string> IndependentCensus(RoadState ledger)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            var expected = new Dictionary<long, string>();
            for (int t = 0; t < surface.TilesCount; t++)
            {
                if (TileOf(surface, t) is not SurfaceTile tile || tile.Roads == null) continue;
                foreach (SurfaceTile.RoadLink link in tile.Roads)
                {
                    int n = link.neighbor.tileId;
                    if (n <= t || link.road == null) continue; // canonical pair, counted once
                    if (!ReciprocalUnique(surface, t, n, link.road)) continue;
                    long key = Roads.EdgeKey(t, n);
                    RoadEdge e = ledger.Edge(key);
                    string category;
                    if (e != null && e.WrittenDef == null) category = "unknown"; // an unresolved written def is quiet, like an unclaimed link (review F2)
                    else if (e != null && e.WrittenDef != link.road) category = "replaced";
                    else if (e == null) category = "world";
                    else
                    {
                        var active = new SortedSet<int>();
                        bool declining = false;
                        foreach (int id in e.claims)
                        {
                            RoadRoute r = ledger.Route(id);
                            if (r == null || r.claimed == null || !r.claimed.Contains(e.key)) continue;
                            if (r.Building || (r.state == RouteState.Finished && !r.decaying)) active.Add(r.builderId);
                            else if (r.decaying || r.state == RouteState.Abandoned) declining = true;
                        }

                        if (active.Count > 0) category = declining ? "mixed" : active.Count > 1 ? "shared" : "supported";
                        else if (e.player) category = "player";
                        else if (declining) category = "decaying";
                        else category = "unknown";
                    }

                    expected[key] = category;
                }
            }

            return expected;
        }

        /// <summary>The independent reciprocity rule: one unique link each way, both tiles with a biome, neighbours.</summary>
        private static bool ReciprocalUnique(PlanetLayer surface, int a, int b, RoadDef def)
        {
            if (!surface.IsNeighbor(a, b)) return false;
            SurfaceTile ta = TileOf(surface, a), tb = TileOf(surface, b);
            if (ta == null || tb == null || ta.PrimaryBiome == null || tb.PrimaryBiome == null) return false;
            return UniqueTo(ta, surface, b) == def && UniqueTo(tb, surface, a) == def;
        }

        private static RoadDef UniqueTo(SurfaceTile tile, PlanetLayer surface, int target)
        {
            if (tile.Roads == null) return null;
            RoadDef found = null;
            foreach (SurfaceTile.RoadLink link in tile.Roads)
            {
                if (link.neighbor.tileId != target) continue;
                if (found != null || link.road == null) return null;
                found = link.road;
            }
            return found;
        }

        /// <summary>
        /// RI2 — F5 reflected through the rendered rows (review 08): an external link change and an interrupted player
        /// job are asserted as whole rows (the adjacent link line and the upkeep line) through the roads section of
        /// TraceRows, before and after each mutation, read fresh from live state every time (there is no cache: a
        /// replacement road may not inherit the previous maintainer). A stale ledger entry (its written def no longer
        /// matches the visible link) reports the rewrite and none of the stale claims; an interrupted crew's link reads
        /// as player construction that does not wear, never as maintenance.
        /// </summary>
        private static void RI2_EditAndInterruptedJob(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || !Roads.Active || c.roadState == null)
            {
                UpkeepSkip("RI2", "no roads ledger in this world");
                return;
            }
            if (c.world?.UI?.selector == null)
            {
                UpkeepSkip("RI2", "no live inspect pane for the row witnesses");
                return;
            }
            if (!FindChain(surface, 2, out List<int> t) || !FindJobSites(surface, 3, 6, null, out PlanetTile start, out PlanetTile dest))
            {
                UpkeepSkip("RI2", "needs a bare two-tile chain and a pair of job sites");
                return;
            }
            RoadState st = c.roadState;
            RoadDef dirt = LWRoadDefOf.DirtRoad, stone = LWRoadDefOf.StoneRoad;
            // Review F1/F2: the recorded-claims wording is asserted verbatim — the old lines asserted states
            // that were never recorded ("Partly maintained, part decaying", "Rewritten by someone else").
            string shared = "Multiple maintainers", replaced = "Road differs from the record";
            // Two reciprocal route claims: the row says several routes share this stretch (a fact line 1 lacks), so a
            // replacement that dropped the claims would have to change the row.
            var keeperA = new RoadRoute { id = int.MaxValue - 1, builderId = -2, otherId = -3, def = dirt.defName, state = RouteState.Finished };
            var keeperB = new RoadRoute { id = int.MaxValue - 2, builderId = -4, otherId = -5, def = dirt.defName, state = RouteState.Finished };
            long linkKey = Roads.EdgeKey(t[0], t[1]);
            keeperA.claimed.Add(linkKey);
            keeperB.claimed.Add(linkKey);
            st.Add(keeperA);
            st.Add(keeperB);
            try
            {
                if (Roads.LaySegment(t[0], t[1], dirt, keeperA.id) != LayResult.Changed)
                {
                    ChkU(bad, "RI2", false, "could not lay the link for the third-party edit");
                    return;
                }

                st.Edge(linkKey).claims.Add(keeperB.id);
                string before = UpkeepRow(c, t[0], t[1]);
                ChkU(bad, "RI2", before == shared,
                    $"the shared link does not read as shared before the edit (row: {before ?? "null"})");
                // Third-party edit: the link changes underneath the ledger entry, without any ledger write (no version bump).
                Find.WorldGrid.OverlayRoad(new PlanetTile(t[0], surface), new PlanetTile(t[1], surface), stone);
                ChkU(bad, "RI2", Raw(surface, t[0], t[1]) == stone && Raw(surface, t[1], t[0]) == stone
                    && st.Edge(linkKey) is RoadEdge stale && stale.written == dirt.defName,
                    "the external edit did not desync the ledger entry from the visible link");
                string after = UpkeepRow(c, t[0], t[1]); // read fresh: the stale entry's claims must not leak into it
                ChkU(bad, "RI2", after == replaced,
                    $"the stale entry's claims leaked into the row after the replacement (row: {after ?? "null"}; the rewrite, not the recorded order, must be reported)");
                List<string> rows = SelectTileRows(c, t[0], out TraceSelection selection);
                ChkU(bad, "RI2", rows != null && rows.Any(r => r.Contains(stone.LabelCap.ToString()))
                    && rows.Any(r => r == replaced),
                    "the rendered rows do not show the replaced link and its rewritten upkeep line");
                // Review F2: an unresolved written def stays quiet — the record names a def that no longer
                // resolves, so nothing about this stretch may be asserted from it (no line, no invented actor).
                st.Edge(linkKey).written = "LW_MissingRoadUpkeepDef";
                ChkU(bad, "RI2", st.Edge(linkKey)?.WrittenDef == null, "the unresolved-def fault did not fire");
                string unresolved = UpkeepRow(c, t[0], t[1]);
                ChkU(bad, "RI2", unresolved == null,
                    $"an unresolved written def rendered a line instead of staying quiet (row: {unresolved ?? "null"})");
                Roads.RestoreLink(t[0], t[1], null);
            }
            finally
            {
                st.Drop(keeperA);
                st.Drop(keeperB);
            }
            // Interrupted job: the crew's first link is laid, then an external order ends the job. Construction is not
            // maintenance: the row must say what was recorded (laid by the crew), never a maintained stretch.
            using (var rig = new Rig())
            {
                // Stage the job working at its start tile, make sure its first link is bare (a pre-existing grade
                // would satisfy the order and the job would skip laying it), lay it through the job's own commit, then
                // interrupt: construction is not maintenance, so the row must say the link does not wear.
                Caravan car = rig.Make(start, 1);
                if (car == null)
                {
                    UpkeepSkip("RI2", "no construction-capable temporary colonist");
                    return;
                }
                if (!rig.Job(car, start, dest, false, out CompRoadBuilder comp))
                {
                    UpkeepSkip("RI2", "could not put the job into its working phase");
                    return;
                }
                int a = comp.JobTiles[0], b = comp.JobTiles[1];
                if (Roads.RoadBetween(a, b) != null) Roads.RestoreLink(a, b, null);
                if (Roads.Need(a, b, comp.JobDef) == EdgeNeed.Satisfied)
                {
                    UpkeepSkip("RI2", "the job's first link still satisfies the order after restoring the baseline");
                    return;
                }
                if (!comp.Test_CompleteLinkNow())
                {
                    UpkeepSkip("RI2", "the job could not commit its first link");
                    return;
                }
                ChkU(bad, "RI2", comp.Phase == RoadPhase.Travelling && Roads.RoadBetween(a, b) != null,
                    "the job did not lay its first link (the interruption had nothing to interrupt)");
                comp.Notify_ExternalOrder();
                ChkU(bad, "RI2", !comp.HasJob, "the interrupted job survived the external order");
                string row = UpkeepRow(c, a, b);
                string playerBuilt = CategoryText("LW_Traces_RoadUpkeep_Player");
                string maintained = CategoryText("LW_Traces_RoadUpkeep_Mixed") + CategoryText("LW_Traces_RoadCrew_Work");
                ChkU(bad, "RI2", row == playerBuilt,
                    $"the interrupted job's link does not read as player construction that does not wear (row: {row ?? "null"}; expected {playerBuilt}; no maintenance word: {maintained})");
            }
            Log.Message($"{Tag}road upkeep RI2: ran (third-party edit + interrupted job, rows through the live path)");
            UpkeepDone("RI2");
        }

        /// <summary>
        /// RI3 — caravan split/merge with live job rows (review 09): the crew line is asserted on the rendered rows of
        /// the segment the job is on, before and after a real merge (the destroyed caravan's comp must stop reading as
        /// crew activity) and a split (the fresh caravan starts jobless, the old one keeps its job and its line). The
        /// CrewPhase(null) witness stays as the destroyed-comp control.
        /// </summary>
        private static void RI3_MergeSplitCrewPhase(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c?.world?.UI?.selector == null)
            {
                UpkeepSkip("RI3", "no live inspect pane for the row witnesses");
                return;
            }
            if (!FindJobSites(surface, 3, 6, null, out PlanetTile start, out PlanetTile dest))
            {
                UpkeepSkip("RI3", "no job sites for the merge case");
                return;
            }
            MethodInfo merge = AccessTools.Method(typeof(CaravanMergeUtility), "MergeCaravans");
            if (merge == null)
            {
                ChkU(bad, "RI3", false, "the game's merge entry point (CaravanMergeUtility.MergeCaravans) was not found");
                return;
            }
            using (var rig = new Rig())
            {
                Caravan big = rig.Make(start, 2), small = rig.Make(start, 1);
                if (big == null || small == null)
                {
                    UpkeepSkip("RI3", "no construction-capable temporary colonists");
                    return;
                }
                // The job rides the caravan the merge destroys: its crew line must go with it. The jobs lay their
                // first link and travel (a visible stretch to read the crew line on). Only the doomed caravan holds a
                // job, so its segment is the witness: after the merge no caravan may read crew activity on it.
                if (!rig.Job(small, start, dest, travelling: true, out CompRoadBuilder cs))
                {
                    UpkeepSkip("RI3", "could not start the job");
                    return;
                }
                int a = cs.JobTiles[0], b = cs.JobTiles[1];
                string travel = CategoryText("LW_Traces_RoadCrew_Travel");
                string beforeRow = UpkeepRow(c, a, b);
                ChkU(bad, "RI3", beforeRow != null && beforeRow.Contains(travel),
                    $"the live job's segment does not read as crew travelling (row: {beforeRow ?? "null"})");
                merge.Invoke(null, new object[] { new List<Caravan> { big, small } });
                // The fault must fire: the merge destroyed the smaller caravan and its comp lost the job.
                ChkU(bad, "RI3", small.Destroyed && !big.Destroyed && !cs.HasJob,
                    "the merge did not destroy the smaller caravan's comp");
                string afterRow = UpkeepRow(c, a, b);
                ChkU(bad, "RI3", afterRow == null || !afterRow.Contains(travel),
                    $"the destroyed comp's crew still reads as working on its segment (row: {afterRow ?? "null"})");
                ChkU(bad, "RI3", WITab_LocalTraces.CrewPhase(null) == (int)RoadCrewPhase.None,
                    "the destroyed comp's crew phase does not read None");
                // Split, the way the split dialog does it (the dialog itself needs a window): the fresh caravan starts
                // jobless, the old one keeps its job and its crew line.
                Caravan whole = rig.Make(start, 2);
                if (whole == null || !rig.Job(whole, start, dest, travelling: true, out CompRoadBuilder cw))
                {
                    ChkU(bad, "RI3", false, "could not set up the split case");
                    return;
                }
                int wa = cw.JobTiles[0], wb = cw.JobTiles[1];
                string splitBefore = UpkeepRow(c, wa, wb);
                Pawn leaving = whole.PawnsListForReading[1];
                var leaves = new List<Pawn> { leaving };
                CaravanInventoryUtility.MoveAllInventoryToSomeoneElse(leaving, whole.PawnsListForReading, leaves);
                whole.RemovePawn(leaving);
                Caravan fresh = CaravanMaker.MakeCaravan(leaves, whole.Faction, whole.Tile, addToWorldPawnsIfNotAlready: true);
                rig.caravans.Add(fresh);
                if (fresh.GetComponent<CompRoadBuilder>() is not CompRoadBuilder cf) ChkU(bad, "RI3", false, "the new caravan has no road builder comp");
                else ChkU(bad, "RI3", !cf.HasJob, "the new caravan started with a job");
                cw.CompTickInterval(250);
                string splitAfter = UpkeepRow(c, wa, wb);
                ChkU(bad, "RI3", cw.HasJob && splitBefore != null && splitBefore.Contains(travel)
                    && splitAfter != null && splitAfter.Contains(travel),
                    "the old caravan lost its own facts or its crew line in the split");
                Log.Message($"{Tag}road upkeep RI3: ran (merge destroyed the job comp; split halves kept their facts)");
                UpkeepDone("RI3");
            }
        }

        /// <summary>
        /// RI4 — reload mid-job with a live player crew (review 09, partial; F5): a caravan holds a real job whose CURRENT
        /// segment is the inspected stretch (working phase, held; a stone order over the dirt link, so the crew genuinely
        /// works it and the rows witness the crew text before and after), the ledger holds a half-built route and an open
        /// contract record on that same stretch; the rows come back unchanged across a Scribe round trip of the ledger,
        /// and the job's own saved fields come back unchanged through their own Scribe round trip. RoadUpkeep is
        /// transient (save impact: none). No letter or chronicle entry may be issued on the way (the letter count and
        /// the chronicle are asserted).
        /// </summary>
        private static void RI4_ReloadMidJob(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || !Roads.Active || c.roadState == null || Scribe.mode != LoadSaveMode.Inactive || c.world?.UI?.selector == null)
            {
                UpkeepSkip("RI4", "needs a roads ledger, an inactive Scribe and a live pane");
                return;
            }

            var pair = c.activeSettlements.Where(t => t.Active).GroupBy(t => t.Settlement.Faction).FirstOrDefault(g => g.Count() >= 2);
            // r3-astra A5: the mid-job fixture lays DIRT on the job's first segment and requires LaySegment Changed,
            // so the route must be one whose ACTUAL first edge still needs dirt: a route that already carries a road
            // of dirt's grade or better answers AlreadySatisfied and fails the fixture before the reload it tests.
            if (pair == null || !FindJobSites(surface, 3, 6, null, out PlanetTile start, out PlanetTile dest, requireDirtFirst: true))
            {
                UpkeepSkip("RI4", "needs two towns of one faction and a job route whose first edge needs dirt");
                return;
            }
            FactionState fs = c.ExistingStateFor(pair.Key);
            if (fs == null)
            {
                UpkeepSkip("RI4", "no faction state for the town pair");
                return;
            }
            RoadDef dirt = LWRoadDefOf.DirtRoad;
            long shared = 0;
            int a0 = -1, a1 = -1; // the job's own current segment: the inspected stretch, filled once the job exists
            RoadDef priorLink = null; // review F7: what stood on the job's segment before the fixture, restored exactly
            var prior = (c.roadState, c.chronicle, Roads.StatEdgesLaid, Roads.StatPlayerEdges);
            int priorCheck = c.roadState.lastCheckTick;
            var drawing = new[] { "<Version>k__BackingField", "redrawPending", "redrawUrgent" }
                .Select(name => AccessTools.Field(typeof(Roads), name)).ToDictionary(field => field, field => field.GetValue(null));
            int letters = Find.LetterStack?.LettersListForReading?.Count ?? -1;
            try
            {
            using (var rig = new Rig())
            {
                // Review F5: walksAtNight keeps the rest need away, so the held job reads as working at any clock.
                Caravan car = rig.Make(start, 1, walksAtNight: true);
                if (car == null)
                {
                    UpkeepSkip("RI4", "no construction-capable temporary colonist");
                    return;
                }
                // Review F5: a stone order over a dirt link — the order still Needs the segment, so the crew
                // genuinely works it (a dirt order over dirt would be satisfied and suppress the crew line).
                if (!rig.Job(car, start, dest, false, out CompRoadBuilder live, LWRoadDefOf.StoneRoad))
                {
                    UpkeepSkip("RI4", "could not start the player job");
                    return;
                }
                live.TestHold = true; // the job stays in its working phase for the whole case
                a0 = live.JobTiles[0];
                a1 = live.JobTiles[1]; // the inspected stretch IS the job's current segment
                shared = Roads.EdgeKey(a0, a1);
                priorLink = Roads.RoadBetween(a0, a1);
                try
                {
                    c.roadState = new RoadState(); // isolated: the reload file holds this fixture and nothing of the run's
                    c.chronicle = new ChronicleLog();
                    RoadState st = c.roadState;
                    st.lastCheckTick = SimClock.Now;
                    var mid = new RoadRoute
                    {
                        id = 13,
                        builderId = pair.First().Settlement.ID,
                        otherId = pair.Last().Settlement.ID,
                        factionId = fs.factionId,
                        def = dirt.defName,
                        tiles = new List<int> { a0, a1 },
                        next = 1, // mid-job: the first link is done, the second is not
                        condition = 0.8f,
                    };
                    st.Add(mid);
                    // r3-astra A5: log the prior link and the actual LaySegment result, so a setup failure names the
                    // edge's former road and the enum value instead of only "could not lay".
                    LayResult laid = Roads.LaySegment(a0, a1, dirt, mid.id);
                    Log.Message($"{Tag}road upkeep RI4: first edge {a0}->{a1}, prior link {(priorLink?.defName ?? "none")}, LaySegment result {laid}");
                    if (laid != LayResult.Changed)
                    {
                        ChkU(bad, "RI4", false, $"could not lay the link for the mid-job fixture (prior link {priorLink?.defName ?? "none"}, result {laid})");
                        return;
                    }

                    StageContract(st, 14, RoadContractPhase.Open, mid.builderId, mid.otherId, new List<long> { shared });
                    string working = CategoryText("LW_Traces_RoadCrew_Work");
                    string before = UpkeepRow(c, a0, a1);
                    List<string> rowsBefore = SelectTileRows(c, a0, out _);
                    ChkU(bad, "RI4", before != null && rowsBefore != null
                        && rowsBefore.Any(r => r.Contains(dirt.LabelCap.ToString()) && r.Contains(a1.ToString())),
                        "the mid-job stretch rendered no link row before the reload");
                    ChkU(bad, "RI4", before != null && before.Contains(working),
                        $"the stone order over the dirt link does not read as crew working before the reload (row: {before ?? "null"})");
                    RoadState loaded = ReloadRoadState(st);
                    ChkU(bad, "RI4", !ReferenceEquals(loaded, st), "the reload returned the same instance (nothing was actually reloaded)");
                    c.roadState = loaded;
                    string after = UpkeepRow(c, a0, a1);
                    List<string> rowsAfter = SelectTileRows(c, a0, out _);
                    ChkU(bad, "RI4", after != null && after == before && rowsAfter != null && rowsBefore != null
                        && rowsAfter.SequenceEqual(rowsBefore),
                        $"the stretch's rows changed across the reload (before: {before ?? "null"}, after: {after ?? "null"})");
                    // Review F5: the live job (untouched by the ledger reload and the detached round trip below)
                    // must still read as working its segment after the reload.
                    ChkU(bad, "RI4", after != null && after.Contains(working),
                        $"the live job's crew line did not survive the reload and the detached job round trip (row: {after ?? "null"})");
                    ChkU(bad, "RI4", loaded.Route(13) is RoadRoute reloaded && reloaded.tiles.SequenceEqual(mid.tiles)
                        && reloaded.next == mid.next && reloaded.state == RouteState.Open
                        && Math.Abs(reloaded.condition - mid.condition) < 0.001f && reloaded.claimed.Contains(shared),
                        "the mid-job route did not come back from the save");
                    ChkU(bad, "RI4", loaded.contracts.Any(k => k.id == 14 && k.Open && k.edges.Contains(shared)),
                        "the open contract naming the link did not come back from the save");
                    // The job's own saved fields through their own Scribe round trip (the fields the caravan save holds).
                    CompRoadBuilder reloadedJob = RoundTripJob(live);
                    ChkU(bad, "RI4", reloadedJob != null && reloadedJob.Phase == live.Phase && reloadedJob.JobIndex == live.JobIndex
                        && reloadedJob.JobId == live.JobId && reloadedJob.JobTiles != null && live.JobTiles != null
                        && reloadedJob.JobTiles.SequenceEqual(live.JobTiles) && reloadedJob.JobDef == live.JobDef
                        && Math.Abs(reloadedJob.JobWork - live.JobWork) < 0.001f && reloadedJob.JobChanged == live.JobChanged,
                        "the player job's saved fields did not come back from the save");
                    ChkU(bad, "RI4", (Find.LetterStack?.LettersListForReading?.Count ?? -1) == letters, "the reload case issued a letter");
                    ChkU(bad, "RI4", c.chronicle.entries.Count == 0, "the reload case recorded a chronicle entry");
                    Log.Message($"{Tag}road upkeep RI4: ran (rows identical across the reload, job fields round-tripped, no letter, no chronicle entry)");
                    UpkeepDone("RI4");
                }
                finally { live.TestHold = false; }
            }
            }
            finally
            {
                (c.roadState, c.chronicle, Roads.StatEdgesLaid, Roads.StatPlayerEdges) = prior;
                c.roadState.lastCheckTick = priorCheck;
                foreach (KeyValuePair<FieldInfo, object> kv in drawing) kv.Key.SetValue(null, kv.Value);
                if (a0 >= 0) Roads.RestoreLink(a0, a1, priorLink); // review F7: restore exactly what stood on the job's segment — blanking a pre-existing road is never cleanup
            }
        }

        /// <summary>A Scribe round trip of one comp's own saved fields through its production PostExposeData (the
        /// namespaced fields the caravan save holds), into a detached instance; null when the round trip could not run.
        /// (WorldObjectComp is not IExposable — the game saves comps through PostExposeData inside the object's node,
        /// which is what this mirrors.)</summary>
        private static CompRoadBuilder RoundTripJob(CompRoadBuilder live)
        {
            string path = Path.GetTempFileName();
            try
            {
                Scribe.saver.InitSaving(path, "Block");
                try { live.PostExposeData(); }
                finally { Scribe.saver.FinalizeSaving(); }
                Scribe.loader.InitLoading(path);
                try
                {
                    var loaded = new CompRoadBuilder();
                    loaded.PostExposeData();
                    return loaded;
                }
                finally { Scribe.loader.FinalizeLoading(); }
            }
            finally { File.Delete(path); }
        }

        /// <summary>
        /// RI4's ledger reload: the same Scribe round trip the auditR cases use (temp file, deleted afterwards; no save
        /// data is written), plus the post-load reconciliation a real load runs (twice: it must be idempotent).
        /// </summary>
        private static RoadState ReloadRoadState(RoadState state)
        {
            string path = Path.GetTempFileName();
            try
            {
                Scribe.saver.InitSaving(path, "Block");
                try { Scribe_Deep.Look(ref state, "roads"); }
                finally { Scribe.saver.FinalizeSaving(); }
                RoadState loaded = null;
                Scribe.loader.InitLoading(path);
                try { Scribe_Deep.Look(ref loaded, "roads"); }
                finally { Scribe.loader.FinalizeLoading(); }
                Roads.ReconcileClaims(loaded);
                Roads.ReconcileClaims(loaded);
                return loaded;
            }
            finally { File.Delete(path); }
        }

        /// <summary>
        /// RI5 — the DLC gate (review 10, F8): zero reads of absent defs, on both profiles of the pair run. Every census
        /// link is read through the live path, every row the distinct-fact rule requires is counted (all categories,
        /// both contract names checked), and every def name any read could
        /// surface (the link's def, every ledger entry's written and baseline, every route's def) must resolve in the
        /// DefDatabase — absent-def access is counted and must be zero. A zero-link run reports that deliberately; a run
        /// with ledger entries must read at least one link (positive witness).
        /// </summary>
        private static void RI5_DlcGate(List<string> bad)
        {
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || !Roads.Active || c.roadState == null)
            {
                UpkeepSkip("RI5", "no roads ledger in this world");
                return;
            }
            Log.Message($"{Tag}road upkeep RI5: DLC profile Faiths={Dlc.Faiths} Xenotypes={Dlc.Xenotypes} Ideology={ModsConfig.IdeologyActive} Biotech={ModsConfig.BiotechActive} Royalty={ModsConfig.RoyaltyActive} (the sibling profile is the other run of this pair)");
            RoadState ledger = c.roadState;
            var expected = IndependentCensus(ledger);
            int reads = 0, absent = 0, rendered = 0;
            foreach (KeyValuePair<long, string> kv in expected)
            {
                Roads.SplitKey(kv.Key, out int a, out int b);
                if (WITab_LocalTraces.ReadUpkeep(c, a, b) is not RoadUpkeep u) continue;
                reads++;
                if (DefDatabase<RoadDef>.GetNamedSilentFail(u.def.defName) != u.def)
                {
                    absent++;
                    ChkU(bad, "RI5", false, $"a census link read an unresolvable def ({u.def.defName})");
                }

                // The rendering rule (review 5.4 N3a, F8): a line appears exactly when the upkeep carries a
                // fact line 1 does not — every category counts (the quiet rule needs explicit grouping: an
                // `and` binds tighter than the `or`s), both contract endpoints gate the fact, and every row
                // that must appear is counted and checked for both contract names.
                string text = WITab_LocalTraces.UpkeepText(u);
                bool quiet = (u.category is UpkeepCategory.World or UpkeepCategory.Unclaimed or UpkeepCategory.Claimed)
                    && u.crewPhase == (int)RoadCrewPhase.None && u.contractA == null && u.contractB == null;
                if (quiet)
                {
                    if (text != null) { rendered++; ChkU(bad, "RI5", false, $"a stretch line 1 already states got a second line ({text})"); }
                }
                else
                {
                    rendered++;
                    if (text == null) ChkU(bad, "RI5", false, "a distinct fact rendered no upkeep row");
                    else if (u.contractA != null || u.contractB != null)
                    {
                        string wantA = u.contractA ?? "?", wantB = u.contractB ?? "?";
                        if (!text.Contains(wantA) || !text.Contains(wantB))
                            ChkU(bad, "RI5", false, $"the contract row does not name both contract endpoints (row: {text}; wanted {wantA} and {wantB})");
                    }
                }
                if (text != null && text.Length == 0) ChkU(bad, "RI5", false, "an upkeep row rendered empty");
            }
            foreach (RoadEdge e in ledger.edges)
            {
                if (e.WrittenDef == null) { absent++; ChkU(bad, "RI5", false, $"ledger entry {e.key} carries an unresolvable written def"); }
                if (e.baseline != null && e.BaselineDef == null) { absent++; ChkU(bad, "RI5", false, $"ledger entry {e.key} carries an unresolvable baseline def"); }
            }
            foreach (RoadRoute r in ledger.routes)
                if (r.Def == null) { absent++; ChkU(bad, "RI5", false, $"route {r.id} carries an unresolvable def"); }
            ChkU(bad, "RI5", expected.Count == 0 || reads > 0,
                $"the DLC gate read {reads} of {expected.Count} census links with a non-empty ledger (zero reads is not a witness)");
            Log.Message($"{Tag}road upkeep RI5: {reads} links read, {rendered} upkeep rows counted, {absent} absent-def reads");
            UpkeepDone("RI5");
        }

        /// <summary>
        /// RI6 — hidden infrastructure respected (the VisibleRoadLinks rules ReadUpkeep encodes), now also as rendered
        /// rows (review 09): a link hidden on one side, a pair whose two sides disagree, and a duplicated link entry all
        /// yield no upkeep facts and no rows — what Map Mode Framework and friends leave behind must never surface as a
        /// maintained stretch.
        /// </summary>
        private static void RI6_HiddenInfrastructure(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || !Roads.Active || c.roadState == null || c.world?.UI?.selector == null)
            {
                UpkeepSkip("RI6", "no roads ledger or no live pane in this world");
                return;
            }
            if (!FindChain(surface, 3, out List<int> t))
            {
                UpkeepSkip("RI6", "needs a bare three-tile chain");
                return;
            }
            RoadDef dirt = LWRoadDefOf.DirtRoad, stone = LWRoadDefOf.StoneRoad;
            try
            {
                // Hidden reverse: the forward link survives, the reverse is gone (what a hider leaves behind).
                if (Roads.LaySegment(t[0], t[1], dirt) != LayResult.Changed) { ChkU(bad, "RI6", false, "could not lay the first link"); return; }
                TileOf(surface, t[1]).potentialRoads.RemoveAll(rl => rl.neighbor.tileId == t[0]);
                ChkU(bad, "RI6", Raw(surface, t[0], t[1]) == dirt && Raw(surface, t[1], t[0]) == null,
                    "the hidden-reverse fault did not fire (the link is not one-way dirt/null)");
                ChkU(bad, "RI6", WITab_LocalTraces.ReadUpkeep(c, t[0], t[1]) == null && WITab_LocalTraces.ReadUpkeep(c, t[1], t[0]) == null,
                    "a one-way link yielded upkeep facts");
                List<string> rows = SelectTileRows(c, t[0], out _);
                ChkU(bad, "RI6", rows == null || !rows.Any(r => r.Contains(t[1].ToString())),
                    "a one-way link still rendered a row for its stretch");
                Roads.RestoreLink(t[0], t[1], null);
                // Disagreeing sides: the same pair reads as two different defs.
                if (Roads.LaySegment(t[1], t[2], dirt) != LayResult.Changed) { ChkU(bad, "RI6", false, "could not lay the second link"); return; }
                List<SurfaceTile.RoadLink> links = TileOf(surface, t[2]).potentialRoads;
                for (int i = 0; i < links.Count; i++)
                    if (links[i].neighbor.tileId == t[1]) { SurfaceTile.RoadLink rl = links[i]; rl.road = stone; links[i] = rl; break; }
                ChkU(bad, "RI6", Raw(surface, t[1], t[2]) == dirt && Raw(surface, t[2], t[1]) == stone,
                    "the disagreeing-sides fault did not fire");
                ChkU(bad, "RI6", WITab_LocalTraces.ReadUpkeep(c, t[1], t[2]) == null && WITab_LocalTraces.ReadUpkeep(c, t[2], t[1]) == null,
                    "a disagreeing pair yielded upkeep facts");
                Roads.RestoreLink(t[1], t[2], null);
                // Duplicated entry: two links to the same neighbour on one side.
                if (Roads.LaySegment(t[0], t[1], dirt) != LayResult.Changed) { ChkU(bad, "RI6", false, "could not lay the link for the duplicate"); return; }
                TileOf(surface, t[0]).potentialRoads.Add(new SurfaceTile.RoadLink { neighbor = new PlanetTile(t[1], surface), road = dirt });
                ChkU(bad, "RI6", TileOf(surface, t[0]).potentialRoads.Count(rl => rl.neighbor.tileId == t[1]) == 2,
                    "the duplicate-entry fault did not fire");
                ChkU(bad, "RI6", WITab_LocalTraces.ReadUpkeep(c, t[0], t[1]) == null && WITab_LocalTraces.ReadUpkeep(c, t[1], t[0]) == null,
                    "a duplicated link yielded upkeep facts");
            }
            finally
            {
                Roads.RestoreLink(t[0], t[1], null);
                Roads.RestoreLink(t[1], t[2], null);
            }
            Log.Message($"{Tag}road upkeep RI6: ran (hidden reverse, disagreeing sides, duplicate entry; rows omit the malformed stretches)");
            UpkeepDone("RI6");
        }

        /// <summary>
        /// RI7 — mesh regeneration across a hidden and a shown view (regeneration check, review F6; relabeled from
        /// "no orphan marks after hide/show"): a hide/show of an INTACT link — the surface and the ledger are never
        /// touched, only the world-view flag — so the rows must keep the stretch throughout and the mesh must come
        /// back exactly as it was (vertices return to the with-link count, so nothing of the hidden state is left).
        /// The flags only steer the redraw throttle and both rebuilds are forced here, so this proves REGENERATION,
        /// not the game's own visibility path: I7 (an actual disappear + return through the real world view) stays
        /// OPEN — listed in the run notes.
        /// </summary>
        private static void RI7_HideShowNoOrphans(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            var layer = surface?.GetLayer<WorldDrawLayer_Roads>();
            if (layer == null || c?.world?.UI?.selector == null)
            {
                UpkeepSkip("RI7", "no roads draw layer or no live pane in the world");
                return;
            }
            if (!FindChain(surface, 2, out List<int> chain))
            {
                UpkeepSkip("RI7", "no bare two-tile chain");
                return;
            }
            var centres = chain.Select(t0 => surface.GetTileCenter(t0)).ToList();
            try
            {
                Roads.WorldRenderedOverride = true; // the world view is open
                Roads.ResetRedrawThrottle();
                layer.RegenerateNow();
                CountVerts(layer, surface, centres, out int before, out int nearBefore);
                ChkU(bad, "RI7", !layer.Dirty, "the roads layer is dirty right after it was rebuilt");
                int redraws = Roads.StatRedraws;
                if (Roads.LaySegment(chain[0], chain[1], LWRoadDefOf.StoneRoad, player: true) != LayResult.Changed)
                {
                    ChkU(bad, "RI7", false, "the player's link was not laid");
                    return;
                }
                string rowBefore = UpkeepRow(c, chain[0], chain[1]);
                ChkU(bad, "RI7", rowBefore == CategoryText("LW_Traces_RoadUpkeep_Player"),
                    $"the laid player link did not render its construction row (row: {rowBefore ?? "null"})");
                Roads.FlushRedraw(); // the player's link is urgent: it flushes at once
                ChkU(bad, "RI7", Roads.StatRedraws == redraws + 1 && layer.Dirty, "the player's link did not mark the layer for rebuild");
                layer.RegenerateNow();
                CountVerts(layer, surface, centres, out int after, out int nearAfter);
                ChkU(bad, "RI7", after > before && nearAfter > nearBefore,
                    $"the laid link added no geometry ({before} → {after} vertices overall, {nearBefore} → {nearAfter} near the tiles)");
                // Hide the view with the link still in place, then show it again: the link and its row stay, and the
                // mesh comes back exactly as it was — no orphan marks, no lost geometry.
                Roads.WorldRenderedOverride = false;
                Roads.ResetRedrawThrottle();
                layer.RegenerateNow();
                CountVerts(layer, surface, centres, out int hidden, out _);
                string rowIntact = UpkeepRow(c, chain[0], chain[1]);
                ChkU(bad, "RI7", Raw(surface, chain[0], chain[1]) != null && rowIntact == rowBefore,
                    $"hiding the view disturbed the intact link or its row (row: {rowIntact ?? "null"})");
                Roads.WorldRenderedOverride = true;
                layer.RegenerateNow(); // nothing changed between hide and show, so the rebuild is forced here: the mesh
                // must come back exactly as the intact link left it, with no mark of the hidden state left behind.
                CountVerts(layer, surface, centres, out int shown, out int nearShown);
                ChkU(bad, "RI7", shown == after && nearShown == nearAfter,
                    $"showing did not restore the intact link's geometry exactly ({shown} vertices vs {after} with the link drawn, {hidden} while hidden; {nearShown} vs {nearAfter} near the tiles)");
                Log.Message($"{Tag}road upkeep RI7: ran (regeneration check — layer vertices {before} → {after} → {hidden} hidden → {shown} shown; the link stayed intact throughout; real-view visibility I7 open)");
                UpkeepDone("RI7");
            }
            finally
            {
                Roads.RestoreLink(chain[0], chain[1], null);
                Roads.WorldRenderedOverride = false; // the view is "hidden": the layer is marked at once, so the next rebuild drops the fixture
                Roads.FlushRedraw();
                Roads.WorldRenderedOverride = null;
                Roads.ResetRedrawThrottle();
            }
        }

        /// <summary>
        /// RI8 — selection cost (review 08, F3/F8): the whole read including formatting (RoadUpkeepLine, the live path
        /// the pane draws) repeated over selected stretches must not move StatRedraws, the ledger version, the ledger
        /// counts or the RNG state, every rendered row must be non-empty, the warmed fact reads must allocate nothing
        /// (F3: the read tracks its builders with locals), and a second pass over the same links must return the same
        /// rows — nulls included (F8): re-reading live state is stable, not merely unmeasured.
        /// </summary>
        private static void RI8_SelectionCost(List<string> bad)
        {
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || !Roads.Active || c.roadState == null)
            {
                UpkeepSkip("RI8", "no roads ledger in this world");
                return;
            }
            var expected = IndependentCensus(c.roadState);
            if (expected.Count == 0)
            {
                UpkeepSkip("RI8", "no visible reciprocal links to select");
                return;
            }
            var sample = expected.Keys.ToList();
            // Prefer stretches that carry a distinct fact (the ones that must render a line), then fill from the census.
            var distinct = sample.Where(k =>
            {
                Roads.SplitKey(k, out int x, out int y);
                return WITab_LocalTraces.ReadUpkeep(c, x, y) is RoadUpkeep u && WITab_LocalTraces.DistinctFact(u);
            }).Take(4).ToList();
            int distinctLinks = distinct.Count;
            foreach (long k in sample)
            {
                if (distinct.Count >= 8) break;
                if (!distinct.Contains(k)) distinct.Add(k);
            }

            sample = distinct;
            // Warmed fact-read allocation measurement (review F3): the read's per-link work lives on recorded
            // links (their claims are read there), so the measurement targets one when the census has it, else
            // the sample; one warm read puts JIT and any lazy def resolution out of the way, then N reads must
            // allocate nothing on this thread.
            long allocTarget = -1;
            foreach (KeyValuePair<long, string> kv in expected) if (c.roadState.Edge(kv.Key) != null) { allocTarget = kv.Key; break; }
            Roads.SplitKey(allocTarget >= 0 ? allocTarget : sample[0], out int wa, out int wb);
            WITab_LocalTraces.ReadUpkeep(c, wa, wb);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                Roads.SplitKey(allocTarget >= 0 ? allocTarget : sample[i % sample.Count], out int aa, out int ab);
                if (i % 2 == 1) (aa, ab) = (ab, aa);
                WITab_LocalTraces.ReadUpkeep(c, aa, ab);
            }
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            ChkU(bad, "RI8", allocDelta == 0, $"the warmed fact read allocated {allocDelta} bytes over 200 reads (there must be none)");
            int redraws = Roads.StatRedraws, version = Roads.Version;
            int edges = c.roadState.edges.Count, routes = c.roadState.routes.Count;
            string rand = RandState();
            int nonNull = 0;
            var firstPass = new Dictionary<long, string>();
            for (int i = 0; i < 50; i++)
            {
                long key = sample[i % sample.Count];
                Roads.SplitKey(key, out int a, out int b);
                if (i % 2 == 1) (a, b) = (b, a); // alternating order: a read must not depend on the selection direction
                string line = WITab_LocalTraces.RoadUpkeepLine(c, a, b);
                if (line != null)
                {
                    nonNull++;
                    if (line.Length == 0) ChkU(bad, "RI8", false, "the row rendered empty");
                }
                firstPass.TryAdd(key, line); // nulls are recorded too: the warm pass compares them (review F8)
            }
            int secondPassChanged = 0;
            foreach (KeyValuePair<long, string> kv in firstPass)
            {
                Roads.SplitKey(kv.Key, out int a, out int b);
                if (WITab_LocalTraces.RoadUpkeepLine(c, a, b) != kv.Value) secondPassChanged++;
            }
            ChkU(bad, "RI8", nonNull > 0 || distinctLinks == 0,
                $"no selection returned an upkeep row although {distinctLinks} of the sampled links carry a distinct fact");
            ChkU(bad, "RI8", secondPassChanged == 0, $"{secondPassChanged} rows changed on the warm second pass");
            ChkU(bad, "RI8", Roads.StatRedraws == redraws, $"{Roads.StatRedraws - redraws} layer refreshes for 50 selections (there must be none)");
            ChkU(bad, "RI8", Roads.Version == version, "the ledger version moved during selections");
            ChkU(bad, "RI8", c.roadState.edges.Count == edges && c.roadState.routes.Count == routes, "the ledger changed during selections");
            ChkU(bad, "RI8", RandState() == rand, "a selection drew RNG");
            Log.Message($"{Tag}road upkeep RI8: ran (50 whole reads over {sample.Count} links, {distinctLinks} with distinct facts, {nonNull} with rows, {Roads.StatRedraws - redraws} redraws, {secondPassChanged} warm-pass changes, warmed-read allocation {allocDelta} bytes on {(allocTarget >= 0 ? "a recorded" : "an unrecorded")} target)");
            UpkeepDone("RI8");
        }

        /// <summary>
        /// RI9 — every transition read fresh (review 01, 5.4 N9: there is no cache, so nothing has to be warmed): a read
        /// reflects the visible grade and the ledger identity at this moment — a replacement road may not inherit the
        /// previous maintainer, decay AND abandonment must both read as a link wearing down with nobody holding it up
        /// (5.4 N1), mixed claims state the recorded claims only, with and without player protection (F1), and a
        /// cancelled job and a contract change must show on the next read without any unrelated road write. The crew
        /// line belongs to the segment the job is on only (review 05), and every crew assertion is on a row that exists
        /// independently of the crew (review 5.4 N6): the fixture links carry a decaying claim, so a dropped crew line
        /// cannot hide behind a null row.
        /// </summary>
        private static void RI9_LiveReadTransitions(List<string> bad)
        {
            PlanetLayer surface = Find.WorldGrid.Surface;
            LivingWorldComponent c = LivingWorldComponent.Instance;
            if (c == null || !Roads.Active || c.roadState == null)
            {
                UpkeepSkip("RI9", "no roads ledger in this world");
                return;
            }

            if (c.world?.UI?.selector == null)
            {
                UpkeepSkip("RI9", "no live inspect pane for the row witnesses");
                return;
            }

            if (!FindChain(surface, 2, out List<int> t) || !FindJobSites(surface, 3, 6, null, out PlanetTile start, out PlanetTile dest))
            {
                UpkeepSkip("RI9", "needs a bare two-tile chain and a pair of job sites");
                return;
            }

            RoadState st = c.roadState;
            RoadDef dirt = LWRoadDefOf.DirtRoad, stone = LWRoadDefOf.StoneRoad;
            string replaced = CategoryText("LW_Traces_RoadUpkeep_Replaced"), decaying = CategoryText("LW_Traces_RoadUpkeep_Decaying");
            long key = Roads.EdgeKey(t[0], t[1]);
            var keeper = new RoadRoute { id = int.MaxValue - 2, builderId = -2, otherId = -3, def = dirt.defName, state = RouteState.Finished };
            keeper.claimed.Add(key);
            st.Add(keeper);
            try
            {
                // --- replacement: an external overlay without any ledger write (no version bump) ---
                if (Roads.LaySegment(t[0], t[1], dirt, keeper.id) != LayResult.Changed)
                {
                    ChkU(bad, "RI9", false, "could not lay the link for the replacement case");
                    return;
                }

                string before = WITab_LocalTraces.RoadUpkeepLine(c, t[0], t[1]); // one route maintains it: line 1 says so, so no second line
                ChkU(bad, "RI9", before == null, $"a stretch line 1 already states got a second upkeep line (row: {before})");
                Find.WorldGrid.OverlayRoad(new PlanetTile(t[0], surface), new PlanetTile(t[1], surface), stone);
                ChkU(bad, "RI9", Raw(surface, t[0], t[1]) == stone && st.Edge(key)?.written == dirt.defName,
                    "the replacement fault did not fire (no desync between the visible link and the ledger)");
                string afterReplacement = WITab_LocalTraces.RoadUpkeepLine(c, t[0], t[1]);
                ChkU(bad, "RI9", afterReplacement == replaced,
                    $"the replacement road inherited the previous maintainer (row: {afterReplacement ?? "null"}; expected the rewrite {replaced})");
                Roads.RestoreLink(t[0], t[1], null);
                // --- decay and abandonment: a route gone quiet, then a route whose crew is gone, both hold nothing ---
                if (Roads.LaySegment(t[0], t[1], dirt, keeper.id) != LayResult.Changed)
                {
                    ChkU(bad, "RI9", false, "could not lay the link for the decay case");
                    return;
                }

                keeper.decaying = true;
                string decayed = WITab_LocalTraces.RoadUpkeepLine(c, t[0], t[1]);
                ChkU(bad, "RI9", decayed == decaying, $"the decay did not reach the read (row: {decayed ?? "null"})");
                // Abandoned with the decay flag cleared (a wiped-out crew): it holds nothing either and its links are
                // wearing down — reading them as unclaimed (5.4 N1) would say nobody is on them and nothing is wrong.
                keeper.decaying = false;
                keeper.state = RouteState.Abandoned;
                string abandoned = WITab_LocalTraces.RoadUpkeepLine(c, t[0], t[1]);
                ChkU(bad, "RI9", abandoned == decaying,
                    $"an abandoned route's links read as nothing wearing them (row: {abandoned ?? "null"}; expected {decaying})");
                // Mixed claims (review F1): an eligible claimant beside an inactive one. The line states the
                // recorded claims only — never "partly maintained, part decaying": one active claimant (or
                // player protection) prevents any downgrade, so the inactive claim is the only fact worth stating.
                keeper.state = RouteState.Finished;
                keeper.decaying = false;
                var lapsed = new RoadRoute { id = int.MaxValue - 3, builderId = -4, otherId = -5, def = dirt.defName, state = RouteState.Finished, decaying = true };
                lapsed.claimed.Add(key);
                st.Add(lapsed);
                try
                {
                    st.Edge(key)?.claims.Add(lapsed.id);
                    string mixed = WITab_LocalTraces.RoadUpkeepLine(c, t[0], t[1]);
                    ChkU(bad, "RI9", mixed == "Some maintenance claims are inactive",
                        $"mixed claims do not read as the recorded inactive claims (row: {mixed ?? "null"})");
                    // Player protection beside the inactive claim: still the recorded claims — never a
                    // downgrade the protection would prevent.
                    if (st.Edge(key) != null) st.Edge(key).player = true;
                    string protectedRow = WITab_LocalTraces.RoadUpkeepLine(c, t[0], t[1]);
                    ChkU(bad, "RI9", protectedRow == "Some maintenance claims are inactive",
                        $"player protection changed the recorded-claims line (row: {protectedRow ?? "null"})");
                    if (st.Edge(key) != null) st.Edge(key).player = false;
                }
                finally { st.Drop(lapsed); }
                keeper.state = RouteState.Finished;
                Roads.RestoreLink(t[0], t[1], null);
                // --- cancellation and segment matching: a live job on a multi-link itinerary ---
                // A stone order over a dirt link: the job works the visible current segment (the order still needs it),
                // a future itinerary segment stays crew-free, an upgraded link reads satisfied, a cancelled job reads none.
                using (var rig = new Rig())
                {
                    Caravan car = rig.Make(start, 1, walksAtNight: true);
                    if (car == null)
                    {
                        UpkeepSkip("RI9", "no construction-capable temporary colonist");
                        return;
                    }

                    CompRoadBuilder comp = car.GetComponent<CompRoadBuilder>();
                    if (comp == null || !comp.OnTargetChosen(LWRoadDefOf.StoneRoad, start, new GlobalTargetInfo(dest)) || !comp.HasJob
                        || comp.Phase != RoadPhase.Working)
                    {
                        UpkeepSkip("RI9", "could not start the stone job through the click path");
                        return;
                    }

                    IReadOnlyList<int> jobTiles = comp.JobTiles;
                    if (jobTiles.Count < 4)
                    {
                        ChkU(bad, "RI9", false, "the job's itinerary is shorter than four tiles (no future segment to check)");
                        return;
                    }

                    comp.TestHold = true;
                    string working = CategoryText("LW_Traces_RoadCrew_Work");
                    int a0 = jobTiles[0], a1 = jobTiles[1], a2 = jobTiles[2], a3 = jobTiles[3];
                    // The current segment: visible (dirt) and still below the stone order, so the crew genuinely works
                    // it. Both checked segments carry a decaying claim, so each row exists on its own: a crew line that
                    // went missing would leave the row null instead of merely losing its crew part (review 5.4 N6).
                    var wear = new RoadRoute { id = int.MaxValue - 4, builderId = -5, otherId = -6, def = dirt.defName, state = RouteState.Finished, decaying = true };
                    long currentKey = Roads.EdgeKey(a0, a1), futureKey = Roads.EdgeKey(a2, a3);
                    wear.claimed.Add(currentKey);
                    wear.claimed.Add(futureKey);
                    st.Add(wear);
                    // Review F7: the planned path may follow an existing road — never blank it as cleanup: record
                    // what stood on both checked segments and restore exactly that.
                    RoadDef priorCurrent = Roads.RoadBetween(a0, a1), priorFuture = Roads.RoadBetween(a2, a3);
                    try
                    {
                        if (priorCurrent != null) Roads.RestoreLink(a0, a1, null); // staging: the order must still need the segment
                        LayResult currentLay = Roads.LaySegment(a0, a1, dirt);
                        if (currentLay != LayResult.Changed && currentLay != LayResult.AlreadySatisfied)
                        {
                            ChkU(bad, "RI9", false, "could not lay the job's current segment");
                            return;
                        }

                        st.Edge(currentKey)?.claims.Add(wear.id);
                        string current = WITab_LocalTraces.RoadUpkeepLine(c, a0, a1);
                        ChkU(bad, "RI9", current != null && current.Contains(decaying) && current.Contains(working),
                            $"the job's own segment does not read as crew working on a wearing link (row: {current ?? "null"})");
                        // A future segment of the same itinerary: visible and worn too, so the only thing that could put
                        // crew activity on it is a match that ignores the job's current index.
                        LayResult futureLay = Roads.LaySegment(a2, a3, dirt);
                        if (futureLay != LayResult.Changed && futureLay != LayResult.AlreadySatisfied)
                        {
                            ChkU(bad, "RI9", false, "could not lay the future segment's link");
                            return;
                        }

                        st.Edge(futureKey)?.claims.Add(wear.id);
                        string future = WITab_LocalTraces.RoadUpkeepLine(c, a2, a3);
                        ChkU(bad, "RI9", future != null && future.Contains(decaying) && !future.Contains(working),
                            $"a future segment of the itinerary reads the crew's current activity (row: {future ?? "null"})");
                        // Externally satisfied work: someone else upgrades the current link to the order's grade; the crew
                        // must not read as working on it any more — while the row itself stays (the link still wears).
                        LayResult upgrade = Roads.LaySegment(a0, a1, stone);
                        if (upgrade != LayResult.Changed && upgrade != LayResult.AlreadySatisfied)
                        {
                            ChkU(bad, "RI9", false, "could not upgrade the job's current link");
                            return;
                        }

                        string satisfied = WITab_LocalTraces.RoadUpkeepLine(c, a0, a1);
                        ChkU(bad, "RI9", satisfied != null && satisfied.Contains(decaying) && !satisfied.Contains(working),
                            $"externally satisfied work still reads as crew activity, or lost its row (row: {satisfied ?? "null"})");
                        // Cancellation: an external order ends the job; the next read must drop the crew line, keep the row.
                        comp.Notify_ExternalOrder();
                        ChkU(bad, "RI9", !comp.HasJob, "the job survived the external order");
                        string cancelled = WITab_LocalTraces.RoadUpkeepLine(c, a0, a1);
                        ChkU(bad, "RI9", cancelled != null && cancelled.Contains(decaying) && !cancelled.Contains(working),
                            $"the cancelled job's crew still reads as working, or the row was dropped (row: {cancelled ?? "null"})");
                    }
                    finally
                    {
                        comp.TestHold = false;
                        st.Drop(wear);
                        Roads.RestoreLink(a0, a1, priorCurrent);
                        Roads.RestoreLink(a2, a3, priorFuture);
                    }
                }

                // --- the two quiet phases (review 5.4 N4): resting at the hour set for rest, then waiting for materials ---
                QuietPhases(c, start, dest, bad);

                // --- contract: the recorded relation only for the links the contract names; withdrawn never looks open ---
                if (!ContractTransitions(c, st, bad)) return;
            }
            finally
            {
                st.Drop(keeper);
                Roads.RestoreLink(t[0], t[1], null);
            }

            Log.Message($"{Tag}road upkeep RI9: ran (replacement, decay, abandonment, cancellation, segment matching, contract)");
            UpkeepDone("RI9");
        }

        /// <summary>
        /// The two crew phases that are not "working" (review 5.4 N4): a caravan resting at the hour the game sets for
        /// rest, and a job that has the work done but not the stone. Both are read on the segment the job is on, and
        /// both must show on the row instead of the working line. An order completed by someone else while the job
        /// waits must drop the waiting line (review F4). The clock is moved into the rest window and put back
        /// exactly where it was; the fixture caravan and its job are disposed with the rig.
        /// </summary>
        private static void QuietPhases(LivingWorldComponent c, PlanetTile start, PlanetTile dest, List<string> bad)
        {
            using var rig = new Rig();
            Caravan car = rig.Make(start, 1); // walks at night: the pawns keep their rest need, so rest is reachable
            if (car == null)
            {
                ChkU(bad, "RI9", false, "no construction-capable temporary colonist for the rest/wait checks");
                return;
            }

            CompRoadBuilder comp = car.GetComponent<CompRoadBuilder>();
            if (comp == null || !comp.OnTargetChosen(LWRoadDefOf.StoneRoad, start, new GlobalTargetInfo(dest)) || !comp.HasJob
                || comp.Phase != RoadPhase.Working)
            {
                ChkU(bad, "RI9", false, "could not start the stone job for the rest/wait checks");
                return;
            }

            comp.TestHold = true;
            int a0 = comp.JobTiles[0], a1 = comp.JobTiles[1];
            RoadDef dirt = LWRoadDefOf.DirtRoad;
            // Review F7: never blank a pre-existing road — record what stood here and restore exactly that.
            RoadDef priorLink = Roads.RoadBetween(a0, a1);
            if (priorLink != null) Roads.RestoreLink(a0, a1, null); // staging: the order must still need the segment
            if (Roads.LaySegment(a0, a1, dirt) != LayResult.Changed)
            {
                ChkU(bad, "RI9", false, "could not lay the segment for the rest/wait checks");
                comp.TestHold = false;
                Roads.RestoreLink(a0, a1, priorLink);
                return;
            }

            // Review F4/N6 witness: a decaying claim keeps the row alive on its own, so the crew part going
            // missing is witnessed by a surviving row, not by a null.
            RoadState st = c.roadState;
            var wear = new RoadRoute { id = int.MaxValue - 6, builderId = -7, otherId = -8, def = dirt.defName, state = RouteState.Finished, decaying = true };
            long waitKey = Roads.EdgeKey(a0, a1);
            wear.claimed.Add(waitKey);
            st.Add(wear);
            st.Edge(waitKey)?.claims.Add(wear.id);

            string working = CategoryText("LW_Traces_RoadCrew_Work"), resting = CategoryText("LW_Traces_RoadCrew_Rest"),
                waiting = CategoryText("LW_Traces_RoadCrew_Wait");
            try
            {
                // Rest: move the clock into the window the game itself sets for caravan rest (22:00–06:00 at the tile).
                long clock = Find.TickManager.TicksGame;
                try
                {
                    bool atNight = false;
                    for (int step = 1; step <= 8 && !atNight; step++)
                    {
                        Find.TickManager.DebugSetTicksGame((int)(clock + step * GenDate.TicksPerDay / 8));
                        atNight = car.NightResting;
                    }

                    ChkU(bad, "RI9", atNight, "the clock could not be moved into the caravan's rest window in a whole day of steps");
                    string nightRow = WITab_LocalTraces.RoadUpkeepLine(c, a0, a1);
                    ChkU(bad, "RI9", nightRow != null && nightRow.Contains(resting) && !nightRow.Contains(working),
                        $"a resting crew does not read as resting on its segment (row: {nightRow ?? "null"}; expected {resting}, not {working})");
                }
                finally { Find.TickManager.DebugSetTicksGame((int)clock); }

                // Waiting for materials: the work is done, the stone is not. The job commits into the wait phase.
                int blocks = Tuning.T.roadStoneBlocksPerEdge;
                int owned = CompRoadBuilder.StoneBlocksOwned(car);
                ChkU(bad, "RI9", owned < blocks, $"the fixture caravan carries the whole order ({owned} of {blocks} blocks): the wait case cannot be staged");
                comp.Test_CompleteLinkNow();
                ChkU(bad, "RI9", comp.Phase == RoadPhase.WaitingForMaterials, "the job did not go on waiting for materials");
                string waitRow = WITab_LocalTraces.RoadUpkeepLine(c, a0, a1);
                ChkU(bad, "RI9", waitRow != null && waitRow.Contains(waiting) && !waitRow.Contains(working) && !waitRow.Contains(resting),
                    $"a job waiting for materials does not read as waiting on its segment (row: {waitRow ?? "null"}; expected {waiting})");
                // External completion during the wait (review F4): someone else upgrades the link while the job
                // waits for materials. Both stationary phases require a valid order that still Needs the
                // segment, so the read drops the waiting line — the job's own step commits or walks on at its
                // next tick. The row itself stays, on the decaying claim (N6).
                LayResult external = Roads.LaySegment(a0, a1, LWRoadDefOf.StoneRoad);
                ChkU(bad, "RI9", external == LayResult.Changed, $"the external completion did not upgrade the waiting segment ({external})");
                string afterExternal = WITab_LocalTraces.RoadUpkeepLine(c, a0, a1);
                ChkU(bad, "RI9", afterExternal != null && !afterExternal.Contains(waiting) && !afterExternal.Contains(working),
                    $"a job whose order another builder completed still reads as crew activity during the wait (row: {afterExternal ?? "null"})");
            }
            finally
            {
                comp.TestHold = false;
                st.Drop(wear);
                Roads.RestoreLink(a0, a1, priorLink);
            }
        }

        /// <summary>
        /// RI9's contract part, on a fixture link so every transition is staged rather than skipped (review 5.4 partial
        /// 13): a recorded link the contract names, and a recorded link beside it that the contract does NOT name (the
        /// spur case, review N3 — the line states the recorded relation, never ownership of a stretch the contract is
        /// not about). Both carry a decaying claim, so their rows exist independently of the contract (N6). Between two
        /// ended records the newest by end tick is the record shown, whatever order they were staged in (N5). False (with
        /// a loud skip) when the fixture cannot be staged: the caller then leaves RI9 marked skipped, never run.
        /// </summary>
        private static bool ContractTransitions(LivingWorldComponent c, RoadState st, List<string> bad)
        {
            PlanetLayer surface = Roads.Surface();
            if (surface == null || !FindChain(surface, 3, out List<int> q))
            {
                Log.Message($"{Tag}road upkeep RI9 contract: SKIP — no bare three-tile chain for the fixture links");
                UpkeepSkip("RI9", "no bare three-tile chain for the contract fixture");
                return false;
            }

            RoadDef dirt = LWRoadDefOf.DirtRoad;
            long named = Roads.EdgeKey(q[0], q[1]), spur = Roads.EdgeKey(q[1], q[2]);
            // Review F7: cleanup restores these segments to the bare state they were found in, so the fixture
            // requires them unrecorded — erasing a pre-existing ledger entry is never cleanup.
            if (st.Edge(named) != null || st.Edge(spur) != null)
            {
                Log.Message($"{Tag}road upkeep RI9 contract: SKIP — the fixture segments are already recorded (cleanup must never erase pre-existing claims)");
                UpkeepSkip("RI9", "the contract fixture segments are already recorded");
                return false;
            }
            var wear = new RoadRoute { id = int.MaxValue - 7, builderId = -8, otherId = -9, def = dirt.defName, state = RouteState.Finished, decaying = true };
            wear.claimed.Add(named);
            wear.claimed.Add(spur);
            st.Add(wear);
            List<Settlement> towns = c.activeSettlements.Where(s => s.Active && s.Settlement != null).Select(s => s.Settlement).Take(2).ToList();
            int payer = towns.Count > 0 ? towns[0].ID : -1, other = towns.Count > 1 ? towns[1].ID : -1;
            string decaying = CategoryText("LW_Traces_RoadUpkeep_Decaying");
            var priorContracts = st.contracts.ToList();
            try
            {
                if (Roads.LaySegment(q[0], q[1], dirt, wear.id) != LayResult.Changed || Roads.LaySegment(q[1], q[2], dirt, wear.id) != LayResult.Changed)
                {
                    Log.Message($"{Tag}road upkeep RI9 contract: SKIP — the fixture links could not be laid");
                    UpkeepSkip("RI9", "the contract fixture links could not be laid");
                    return false;
                }

                st.contracts.Clear();
                StageContract(st, 91, RoadContractPhase.Open, payer, other, new List<long> { named });
                st.contracts[^1].payerTownName = "BridgePayer";
                st.contracts[^1].otherTownName = "BridgeOther";
                string recorded = "LW_Traces_RoadContract_Recorded".Translate("BridgePayer", "BridgeOther");
                string open = WITab_LocalTraces.RoadUpkeepLine(c, q[0], q[1]);
                ChkU(bad, "RI9", open != null && open.Contains(recorded) && open.Contains(decaying),
                    $"the open contract naming the recorded link did not show its recorded relation (row: {open ?? "null"}; expected it to contain {recorded})");
                string spurRow = WITab_LocalTraces.RoadUpkeepLine(c, q[1], q[2]);
                ChkU(bad, "RI9", spurRow != null && spurRow.Contains(decaying) && !spurRow.Contains("BridgePayer") && !spurRow.Contains("BridgeOther"),
                    $"a recorded link the contract does not name showed the contract's towns (row: {spurRow ?? "null"})");
                st.contracts[0].phase = RoadContractPhase.Withdrawn;
                st.contracts[0].endedTick = SimClock.Now;
                string withdrawn = WITab_LocalTraces.RoadUpkeepLine(c, q[0], q[1]);
                ChkU(bad, "RI9", withdrawn == decaying,
                    $"a withdrawn contract still looks open on its recorded link (row: {withdrawn ?? "null"}; expected only {decaying})");
                // Two ended records, the NEWER one first in the list: the choice must follow the end tick, not the order.
                st.contracts.Clear();
                StageContract(st, 92, RoadContractPhase.Lapsed, payer, other, new List<long> { named });
                st.contracts[^1].payerTownName = "NewPayer";
                st.contracts[^1].endedTick = SimClock.Now - 100;
                StageContract(st, 93, RoadContractPhase.Lapsed, payer, other, new List<long> { named });
                st.contracts[^1].payerTownName = "OldPayer";
                st.contracts[^1].endedTick = SimClock.Now - 5000;
                string ended = WITab_LocalTraces.RoadUpkeepLine(c, q[0], q[1]);
                ChkU(bad, "RI9", ended != null && ended.Contains("NewPayer") && !ended.Contains("OldPayer"),
                    $"the ended record chosen was not the newest by end tick (row: {ended ?? "null"})");
                Log.Message($"{Tag}road upkeep RI9 contract: ran (fixture links {q[0]}-{q[1]} named, {q[1]}-{q[2]} not)");
            }
            finally
            {
                st.contracts.Clear();
                st.contracts.AddRange(priorContracts);
                st.Drop(wear);
                Roads.RestoreLink(q[0], q[1], null);
                Roads.RestoreLink(q[1], q[2], null);
            }

            return true;
        }
    }
}
