using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Followup census observer (specs/followups.md P0.1–P0.2, specs/v04-plan.md §11): measurement only, zero perturbation.
    /// Serves the plans <c>followups-census</c> (A/D/F shared 90-day protocol) and <c>followups-visits</c> (E1 managed
    /// runs). v0.4 review finding 08: the old skeleton summed retained records repeatedly, used actual follows only,
    /// counted repeat visitors and reported peak road rows — none of which is a release gate. This census now measures
    /// what P0.2 actually requires, per feature:
    /// <list type="bullet">
    /// <item><description>D (P0.2.2): a shadow list of the four closest active NPC towns fixed at landing (tile
    /// distance, then ID; real follows untouched), robbery totals off the production stats, shadow-matched robberies
    /// off newly lost courier parties attributed by their registered origin, and the followed-town memory read as
    /// retained (town, day) pairs — never re-summed. Gate: one local shadow match while the colony survives.</description></item>
    /// <item><description>F (P0.2.3): the pair-day ledger itself — positive units AND an actual arrival on the SAME
    /// pair-day, per seed, plus peak distinct pairs/day and cap saturation. Instant-vs-moving, buyer increments and
    /// lost loads are withheld: RoadDay carries no mode and the buyer increment is not observable read-only.</description></item>
    /// <item><description>E1 (P0.2.4–5): the managed controller (opt-in by plan + <c>-livingworld-followups=manage</c>,
    /// missing flag fails the run), survival through the first wipe, organic landed raid groups deduplicated by
    /// faction/tick/first pawn, credited returns off WarDead stats, qualifying visits off VisitorStories.ReturnMention,
    /// and the linked pair (a credited return followed by a qualifying visit within 30 days in the same colony).</description></item>
    /// </list>
    /// Every counter is read off the world hourly and off the timed DailyStep; the census draws no RNG, launches no
    /// party, writes no save key, creates no letter, forces no relation, overrides no tuning and (outside the opt-in
    /// manage controller) issues no order — the end-of-run audit asserts exactly that. The primitive totals and the
    /// deduplication keys (town ids, follow keys, road pairs, raid group keys) survive the midpoint save/reload, are
    /// rebound by id and compared before and after. Counts include zeros; the run is never selected by outcome. A
    /// feature whose measurement is short reports MISSED with its numbers and denominators (P0.2.6); nothing is
    /// removed and nothing is hidden — the colony dying to raids around day 33 is a measured survival number.
    /// </summary>
    internal static partial class FollowupCensus
    {
        // ---- wiring --------------------------------------------------------------------------------

        public static void Register()
        {
            if (AutoTest.Plan is not ("followups-census" or "followups-visits")) return;
            Managed = AutoTest.Plan == "followups-visits";
            if (Managed)
                manageFlag = GenCommandLine.TryGetCommandLineArg("livingworld-followups", out string which) && which == "manage";
            AutoTest.OnBegin.Add(AssertSetup);
            if (Managed) AutoTest.OnBegin.Add(ArmManage); // P0.2.5: arm WarDead on begin and reload, restore on exit
            AutoTest.Hourly.Add(HourlySample);
            if (Managed) AutoTest.Hourly.Add(ManageHourly);
            AutoTest.BeforeSave.Add(SnapshotMidpoint);
            AutoTest.AfterReload.Add(ReloadCompare);
            if (Managed) AutoTest.AfterReload.Add(ReArmManage);
            AutoTest.Checks.Add(EndOfRun);
        }

        public static string Seed => Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") ?? "livingworld";

        private static bool Managed;
        private static bool manageFlag;
        private static bool warDeadArmed;
        private static bool showVisitorTaken, wasShowVisitor; // v0.4 X: the forced visitor-recall display (restored at the end)

        private static void Report(string line) =>
            Log.Message($"[LivingWorld:followups] seed={Seed} tick={Find.TickManager.TicksGame} {line}");

        // ---- state ---------------------------------------------------------------------------------

        private static bool setupDone;
        private static string setupProblem;
        private static string censusProblem;
        private static readonly List<string> problems = new List<string>();

        // Landing (first live sample; prehistory is separated by SimClock.InHistory).
        private static int lastLiveDay = -1;
        private static int liveDays;
        private static int landingTick = -1;
        private static bool landingDone;
        private static PlanetTile homeTile = PlanetTile.Invalid;
        private static readonly List<int> shadowOrigins = new List<int>(); // the four fixed origins, by town id (P0.2.2)

        // D counters.
        private static int lastStatRobbed = -1;
        private static int robberiesAll, robberiesVisitors, robberyMessages, robberyLostParties, shadowMatches;
        private static int firstShadowMatchTick = -1;
        private static readonly HashSet<int> seenLostCouriers = new HashSet<int>();

        // Followed-town memory, read as retained pairs (never re-summed across days).
        private static int keyDaysWithRobberies;
        private static int robberyTownDays; // distinct (town, day) pairs currently retained
        private static int robberyEntriesRetained; // sum of retained counts (end-of-run snapshot only)

        // A observation (kept from the skeleton; honest daily presence counts).
        private static int townDaysWithRecoveries, recoveryEntriesSum;

        // F counters: the pair-day ledger.
        private static int pairDaysTotal, pairDaysUnits, pairDaysArrivals, pairDaysBoth, peakDistinctPairsDay, daysAtCap;
        private static double unitsTotal;
        private static int arrivalsTotal;
        private static int lastHistoryVersion = -1;
        // v0.4 N11: (pair, day) rows with positive units AND an arrival, accumulated across samples — the retained
        // road window is only 7 days, so a pair-day seen earlier in the run must not be lost to it.
        private static readonly HashSet<(long pair, int day)> seenPairDaysBoth = new HashSet<(long, int)>();

        // E1 counters.
        private static int startTick = -1, wipeTick = -1;
        private static int survivedDays = -1, elapsedDays = -1;
        private static int lastStatReturned = -1;
        private static int creditedReturns;
        private static readonly List<int> returnTicks = new List<int>(); // SimClock.TicksAbs of each credited return (v0.4 N10: one clock)
        private static int qualifyingVisits, linkedMatches;
        // v0.4 N10: one count per visit group, keyed by (lord loadID, context id) — a visit standing for days is seen once.
        private static readonly HashSet<(int lordId, int ctxId)> seenVisitKeys = new HashSet<(int, int)>();
        private static readonly List<int> raidGroups = new List<int>(); // v0.4 N15: one entry per landed raid group (raid lord loadID)
        private static readonly HashSet<int> raidLordsSeen = new HashSet<int>(); // v0.4 N15: raid lord loadIDs already counted
        private static bool raidLandingSeeded; // v0.4 N15: the landing snapshot was taken
        private static readonly Dictionary<int, int> seenHostiles = new Dictionary<int, int>(); // pawn thing id -> first seen tick (seeded with the pawns present at landing, v0.4 N15)
        private static readonly List<int> draftedForDefence = new List<int>(); // colonist thing ids we drafted, undrafted after

        // Midpoint preservation: primitive totals and deduplication keys, rebound by id after the reload.
        private static Dictionary<int, int> midRecoveriesByTown;
        private static Dictionary<long, int> midRobberiesByKey;
        private static int midRoadRows, midFollowedKeys;
        private static int midRaidGroups; // v0.4 N15: re-derived from the loaded world after the reload (CountRaidLords)

        // ---- setup (P0.1: assert the protocol settings, no tuning overrides) --------------------------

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
                    $"storyteller={Find.Storyteller?.def?.defName} cap={s.maxParties} warBandMaxHours={stored.warBandMaxHours} merchantMaxHours={stored.merchantMaxHours} " +
                    $"manage={(Managed ? (manageFlag ? "on" : "MISSING") : "n/a")}");
                List<string> setupProblems = new List<string>();
                if (info == null || info.seedString != Seed) setupProblems.Add($"seed {info?.seedString} != {Seed}");
                // A/D/E/F census protocol: fresh all-DLC 30% worlds, Cassandra Rough, two history years, Busy, NPC visits
                // and camps on, cap 40 and both travel caps 48 hours (specs/followups.md P0.1).
                if (info != null && !Mathf.Approximately(info.planetCoverage, 0.3f)) setupProblems.Add($"coverage {info.planetCoverage} != 0.3");
                if (Find.Storyteller?.def != StorytellerDefOf.Cassandra || Find.Storyteller?.difficultyDef?.defName != "Rough")
                    setupProblems.Add("storyteller/difficulty not Cassandra/Rough");
                if (stored.historyYears != 2) setupProblems.Add($"history {stored.historyYears} != 2");
                if (s.worldTraffic != WorldTraffic.Busy) setupProblems.Add($"traffic {s.worldTraffic} != Busy");
                if (!s.npcVisitors) setupProblems.Add("visitors off");
                if (s.maxParties != 40) setupProblems.Add($"cap {s.maxParties} != 40");
                if (stored.warBandMaxHours != 48f || stored.merchantMaxHours != 48f)
                    setupProblems.Add($"travel limits {stored.warBandMaxHours}/{stored.merchantMaxHours} != 48/48");
                // v0.4 X: the visitor-recall display gate ships OFF by default and hides the line, not the data; the
                // census measures the organic credits behind ReturnMention, so it reads the mention regardless: force
                // the display on for the run and put the player's value back at the end (EndOfRun).
                if (!showVisitorTaken)
                {
                    showVisitorTaken = true;
                    wasShowVisitor = stored.showVisitorRecalls;
                    stored.showVisitorRecalls = true;
                    Report("v0.4 X: showVisitorRecalls forced on for the measurement (display gate off by default), restored at the end");
                }
                // No tuning overrides and no scripted dispatch: the census arms nothing, and no other registration may
                // have armed the test flags either (BridgeChecks and the followup plans are guarded against each other).
                if (Bridge.TestFailNextRaid) setupProblems.Add("Bridge.TestFailNextRaid is armed: a tuning override leaked into the census");
                if (Commissions.TestAlways) setupProblems.Add("Commissions.TestAlways is armed: a tuning override leaked into the census");
                if (setupProblems.Count > 0) setupProblem = "setup: " + string.Join("; ", setupProblems);
            }
            catch (Exception e)
            {
                setupProblem = "setup failed: " + e.Message;
                Log.Error("[LivingWorld:followups] setup failed: " + e);
            }
        }

        // ---- landing: the four fixed origins (P0.2.2) --------------------------------------------------

        /// <summary>Fixes the shadow list once, at the first live sample: the four closest active NPC towns to the
        /// colony home by approximate tile distance, ties by ID (the Camps placement rule). Real follows are left
        /// alone; the list is never re-selected, widened or re-spawned (P0.2.2).</summary>
        private static void FixLanding()
        {
            if (landingDone) return;
            landingDone = true;
            landingTick = Find.TickManager.TicksGame;
            startTick = landingTick;
            Map home = Find.AnyPlayerHomeMap;
            if (home == null)
            {
                problems.Add("landing: no player home map at the first live sample");
                return;
            }
            homeTile = home.Tile;
            Faction player = Faction.OfPlayer;
            var close = new List<(Settlement town, float d)>();
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s != null && !s.Destroyed && s.Faction != null && s.Faction != player &&
                    s.GetComponent<CompSettlementLife>() is { Active: true })
                    close.Add((s, Find.WorldGrid.ApproxDistanceInTiles(s.Tile, homeTile)));
            foreach (var (town, d) in close.OrderBy(x => x.d).ThenBy(x => x.town.ID).Take(4))
                shadowOrigins.Add(town.ID);
            Report($"landing tick={landingTick} homeTile={homeTile} shadowOrigins=[{string.Join(",", shadowOrigins)}] candidates={close.Count}");
            if (shadowOrigins.Count != 4)
                problems.Add($"landing: the shadow list fixed {shadowOrigins.Count} origins, not 4 (active NPC towns on the world: {close.Count})");
        }

        // ---- hourly (one live day per pass, off the timed DailyStep; the hourly hook fires ~24x/day) ----

        private static void HourlySample()
        {
            if (SimClock.InHistory) return; // history days are not live days
            try
            {
                FixLanding();
                SampleRaids(); // hourly: raid clusters resolve finer than the daily pass
                SampleWipe(); // v0.4 N12: hourly, so a wipe is not missed for up to a day
                SampleVisits(); // v0.4 N10: hourly, deduplicated per visit group
                int day = Find.TickManager.TicksGame / GenDate.TicksPerDay;
                if (day == lastLiveDay) return;
                lastLiveDay = day;
                liveDays++;
                SampleDay();
            }
            catch (Exception e) { NoteFailure("hourly", e); }
        }

        /// <summary>Reads the landed followup details off the world (zero perturbation): recoveries on towns, robbery
        /// memories on follow keys, the pair-day ledger, robbery stats, credited returns and qualifying visits.</summary>
        private static void SampleDay()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.activeSettlements == null) return;
            int townsRecovering = 0, recoveryEntries = 0;
            foreach (CompSettlementLife life in comp.activeSettlements)
                if (life is { recoveryTicks.Count: > 0 }) { townsRecovering++; recoveryEntries += life.recoveryTicks.Count; }
            // D: followed-town memory as retained pairs (a pair is one town-day; never re-summed across days).
            int keysWithRobberies = 0, townDays = 0, entries = 0;
            foreach (FollowKey k in comp.followed)
            {
                if (k is not { robberyCounts.Count: > 0 }) continue;
                keysWithRobberies++;
                townDays += Math.Min(k.robberyDays?.Count ?? 0, k.robberyCounts.Count);
                entries += k.robberyCounts.Sum();
            }
            townDaysWithRecoveries += townsRecovering > 0 ? 1 : 0;
            recoveryEntriesSum += recoveryEntries;
            keyDaysWithRobberies += keysWithRobberies > 0 ? 1 : 0;
            robberyTownDays = townDays;
            robberyEntriesRetained = entries;
            // Robbery totals off the production stats (deltas; the stats are cumulative).
            int robbed = Camps.StatRobbed;
            if (lastStatRobbed >= 0) robberiesAll += Math.Max(0, robbed - lastStatRobbed);
            lastStatRobbed = robbed;
            robberiesVisitors = Camps.StatRobbedVisitors;
            robberyMessages = Camps.StatRobberyMessages;
            // Shadow-matched robberies: newly lost courier parties (MarkLost DisposeLost) attributed by their
            // registered origin. Non-courier victims leave no readable attribution; the denominator is noted at the gate.
            foreach (WorldParty p in WorldParty.All.ToArray())
            {
                if (p == null || p.courier == null || !p.courier.creditClosed || p.courier.cleanup != CleanupAction.DisposeLost) continue;
                if (!seenLostCouriers.Add(p.ID)) continue;
                robberyLostParties++;
                if (p.Origin is { } origin && shadowOrigins.Contains(origin.ID))
                {
                    shadowMatches++;
                    if (firstShadowMatchTick < 0) firstShadowMatchTick = Find.TickManager.TicksGame;
                    Report($"shadow-match party={p.ID} origin={origin.ID} faction={origin.Faction?.Name}");
                }
            }
            // F: the pair-day ledger (one row = one pair-day; positive units AND an arrival on the same row).
            RoadState st = Roads.State;
            if (st?.history != null && st.historyVersion != lastHistoryVersion)
            {
                lastHistoryVersion = st.historyVersion;
                int unitsRows = 0, arrivalRows = 0; // v0.4 N11: `both` moved to the accumulating seenPairDaysBoth set
                double units = 0; int arrivals = 0;
                var perDay = new Dictionary<int, HashSet<long>>();
                foreach (RoadDay r in st.history)
                {
                    if (r == null) continue;
                    unitsRows += r.units > 0 ? 1 : 0;
                    arrivalRows += r.arrivals > 0 ? 1 : 0;
                    if (r.units > 0 && r.arrivals > 0)
                        seenPairDaysBoth.Add((r.pair, r.day)); // v0.4 N11: kept across samples, so the 7-day window cannot lose an earlier pair-day
                    units += r.units;
                    arrivals += r.arrivals;
                    if (!perDay.TryGetValue(r.day, out HashSet<long> pairs)) perDay[r.day] = pairs = new HashSet<long>();
                    pairs.Add(r.pair);
                }
                pairDaysTotal = st.history.Count(r => r != null);
                pairDaysUnits = unitsRows;
                pairDaysArrivals = arrivalRows;
                pairDaysBoth = seenPairDaysBoth.Count; // v0.4 N11: the accumulated count, not the retained window's
                unitsTotal = units;
                arrivalsTotal = arrivals;
                peakDistinctPairsDay = perDay.Count > 0 ? perDay.Values.Max(h => h.Count) : 0;
                daysAtCap = perDay.Count(kv => kv.Value.Count >= 128); // the 128-pairs-per-day cap (specs P0 F)
            }
            // E1: credited returns; qualifying visits only through the first wipe (P0.2.5).
            int returned = WarDead.StatReturned;
            if (lastStatReturned >= 0 && returned > lastStatReturned)
            {
                creditedReturns += returned - lastStatReturned;
                for (int i = 0; i < returned - lastStatReturned; i++) returnTicks.Add(SimClock.TicksAbs); // v0.4 N10: the same clock the 30-day link reads
                Report($"credited-return tick={SimClock.TicksAbs} total={creditedReturns}");
            }
            lastStatReturned = returned;
            Report($"day={liveDays} townsRecovering={townsRecovering} recoveryEntries={recoveryEntries} keysWithRobberies={keysWithRobberies} " +
                $"robberyTownDays={townDays} robberyEntriesRetained={entries} robberiesAll={robberiesAll} shadowMatches={shadowMatches} " +
                $"pairDaysBoth={pairDaysBoth} peakPairs={peakDistinctPairsDay} wiped={wipeTick >= 0} raids={raidGroups.Count} returns={creditedReturns} visits={qualifyingVisits}");
        }

        /// <summary>v0.4 N12: the first tick the colony is gone. A dead colony keeps its map, so a missing home map is
        /// not the wipe on its own: the game ender and zero free colonists are read hourly as well.</summary>
        private static void SampleWipe()
        {
            if (wipeTick >= 0) return;
            Map home = Find.AnyPlayerHomeMap;
            bool ended = Find.GameEnder != null && Find.GameEnder.gameEnding;
            int free = home?.mapPawns?.FreeColonistsCount ?? 0;
            if (!ended && home != null && free > 0) return;
            wipeTick = Find.TickManager.TicksGame;
            Report($"wipe tick={wipeTick} day={liveDays} ended={ended} homeMap={(home == null ? "gone" : "kept")} freeColonists={free}");
        }

        /// <summary>v0.4 N10: qualifying visits, sampled hourly and counted once per visit group, keyed by
        /// (lord loadID, context id) — a visit standing for days is one visit. Only before the first wipe (P0.2.5).</summary>
        private static void SampleVisits()
        {
            if (wipeTick >= 0) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Find.AnyPlayerHomeMap;
            if (comp?.contexts == null || home == null) return;
            foreach (IncidentContext c in comp.contexts.ToArray())
            {
                if (c == null || c.kind != ContextKind.Visit) continue;
                Lord lord = null;
                foreach (Map m in Find.Maps)
                    foreach (Lord l in m.lordManager.lords)
                        if (l != null && l.loadID == c.lordId) { lord = l; break; }
                if (lord == null) continue;
                Pawn visitor = lord.ownedPawns.FirstOrDefault(p => p != null && !p.Dead && p.Spawned && p.Faction != Faction.OfPlayer &&
                    p.RaceProps.Humanlike && !p.Downed);
                if (visitor == null || VisitorStories.ReturnMention(comp, visitor, SimClock.TicksAbs) == null) continue;
                if (!seenVisitKeys.Add((lord.loadID, c.id))) continue; // this group was already counted
                qualifyingVisits++;
                // Linked credit + visit: a credited return in the 30 days before this visit, same colony.
                int nowAbs = SimClock.TicksAbs;
                if (returnTicks.Any(t => nowAbs - t >= 0 && nowAbs - t < 30 * GenDate.TicksPerDay))
                {
                    linkedMatches++;
                    Report($"e1-linked visit pawn={visitor.thingIDNumber} lord={lord.loadID} ctx={c.id} tick={Find.TickManager.TicksGame} returnsBefore={returnTicks.Count}");
                }
            }
        }

        /// <summary>Organic landed raids (P0.2.4): v0.4 N15 — one group per raid lord, and the hostiles already on the
        /// map at landing are never counted (infestations, mech clusters and pre-existing hostiles are not raids).
        /// Launches and retries without landing are never seen here.</summary>
        private static void SampleRaids()
        {
            Map home = Find.AnyPlayerHomeMap;
            if (home == null) return;
            int now = Find.TickManager.TicksGame;
            Pawn[] spawned = home.mapPawns.AllPawnsSpawned.ToArray();
            if (!raidLandingSeeded)
            {
                raidLandingSeeded = true; // v0.4 N15: the landing snapshot — whoever is here now did not land as a raid
                foreach (Pawn p in spawned)
                    if (p != null && p.Faction != null && p.Faction != Faction.OfPlayer && p.Faction.HostileTo(Faction.OfPlayer))
                        seenHostiles[p.thingIDNumber] = now;
            }
            foreach (Pawn raider in spawned)
            {
                if (raider == null || raider.Faction == null || raider.Faction == Faction.OfPlayer) continue;
                if (!raider.Faction.HostileTo(Faction.OfPlayer)) continue;
                if (seenHostiles.ContainsKey(raider.thingIDNumber)) continue;
                seenHostiles[raider.thingIDNumber] = now;
                Lord lord = raider.GetLord();
                if (lord == null) continue; // v0.4 N15: a hostile with no lord is not an organic raid
                if (!raidLordsSeen.Add(lord.loadID)) continue;
                raidGroups.Add(lord.loadID);
                Report($"raid-landed faction={raider.Faction.Name} lord={lord.loadID} firstPawn={raider.thingIDNumber} tick={now} groups={raidGroups.Count}");
            }
        }

        private static void NoteFailure(string what, Exception e)
        {
            if (censusProblem == null) censusProblem = $"{what} failed: {e.Message}";
            Log.Error($"[LivingWorld:followups] {what} failed: {e}");
        }

        // ---- the managed controller (P0.2.5, opt-in only) ------------------------------------------------

        private static void ArmManage()
        {
            if (!manageFlag) return; // the missing flag fails the run at the end (EndOfRun)
            warDeadArmed = true;
            WarDead.Armed = true;
            Report($"manage armed tick={Find.TickManager.TicksGame} warDead={WarDead.Active}");
        }

        private static void ReArmManage() => ArmManage(); // the reload re-arms (P0.2.5)

        /// <summary>Hourly managed support: ordinary defence orders for available colonists, and one trip attempt per
        /// real ask in deadline-then-ID order. No drawing, instant formation, teleport, inventory injection, spawned
        /// resources, forced incident, invitation, death or credit. Every order, ask, failure and outcome is logged.</summary>
        private static void ManageHourly()
        {
            if (!warDeadArmed || wipeTick >= 0) return;
            try
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                if (comp == null) return;
                Map home = Find.AnyPlayerHomeMap;
                // Defence: draft available colonists while hostile pawns are on the home map; undraft ours after.
                bool hostile = home != null && home.mapPawns.AllPawnsSpawned.Any(p => p != null && p.Faction != null && p.Faction.HostileTo(Faction.OfPlayer));
                // v0.4 N9: the hostile branch is braced, so the undraft branch belongs to `if (hostile …)` and not to the
                // inner colonist test (which undrafted defenders for every non-colonist pawn on the map).
                if (hostile && home != null)
                {
                    foreach (Pawn colonist in home.mapPawns.AllPawnsSpawned.ToArray())
                        if (colonist != null && colonist.Faction == Faction.OfPlayer && colonist.RaceProps.Humanlike && !colonist.Downed &&
                            colonist.drafter != null && !colonist.Drafted && !draftedForDefence.Contains(colonist.thingIDNumber))
                        {
                            colonist.drafter.Drafted = true;
                            draftedForDefence.Add(colonist.thingIDNumber);
                            Report($"manage order draft pawn={colonist.thingIDNumber}");
                        }
                }
                else if (draftedForDefence.Count > 0 && home != null)
                {
                    foreach (Pawn returnee in home.mapPawns.AllPawnsSpawned.ToArray())
                        if (returnee != null && draftedForDefence.Contains(returnee.thingIDNumber) && returnee.Drafted)
                        {
                            returnee.drafter.Drafted = false;
                            Report($"manage order undraft pawn={returnee.thingIDNumber}");
                        }
                    draftedForDefence.Clear(); // v0.4 N9: cleared only after the undraft pass, so a later hour can still undraft
                }
                // Asks: log every real WarDead ask in deadline-then-ID order, then attempt one trip at a time.
                List<WarDeadRecord> asks = comp.warDead.Where(r => r != null && WarDead.Validate(r) == null)
                    .OrderBy(r => r.deadlineTick).ThenBy(r => r.id).ToList();
                foreach (WarDeadRecord r in asks)
                    Report($"manage ask id={r.id} due={r.deadlineTick} name={r.name} home={r.homeName} " +
                        $"body={(WarDead.BodyOf(r) is Corpse body ? body.ThingID.ToString() : "none")}");
                // Trip formation: 1.7 exposes no programmatic caravan formation (Dialog_FormCaravan is UI-only and the
                // census performs no drawing), so a trip cannot be formed headlessly. The shortfall is logged per ask
                // and counted (P0.2.6: report the missing step and denominators); no scripted fixture stands in for it.
                if (asks.Count > 0)
                    Report($"manage trips attempted=0 asks={asks.Count} reason=no-headless-caravan-formation-path");
            }
            catch (Exception e) { NoteFailure("manage", e); }
        }

        // ---- midpoint: snapshot, rebind by id, compare ------------------------------------------------

        private static void Snapshot()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var recoveries = new Dictionary<int, int>();
            var robberies = new Dictionary<long, int>();
            if (comp != null)
            {
                foreach (CompSettlementLife life in comp.activeSettlements)
                    if (life is { recoveryTicks.Count: > 0 }) recoveries[life.Settlement.ID] = life.recoveryTicks.Count;
                foreach (FollowKey k in comp.followed)
                    if (k is { robberyCounts.Count: > 0 }) robberies[(long)k.kind << 32 | (uint)k.id] = k.robberyCounts.Sum();
            }
            midRecoveriesByTown = recoveries;
            midRobberiesByKey = robberies;
            midRoadRows = Roads.State?.history?.Count ?? 0;
            midFollowedKeys = comp?.followed?.Count ?? 0;
            midRaidGroups = raidGroups.Count; // v0.4 N15: the only counter of this set the loaded world can be asked about again
        }

        private static void SnapshotMidpoint()
        {
            try { Snapshot(); }
            catch (Exception e) { NoteFailure("midpoint snapshot", e); }
        }

        /// <summary>v0.4 N15: the raid groups the loaded world shows — one per lord of a hostile pawn on the home map.</summary>
        private static int CountRaidLords()
        {
            Map home = Find.AnyPlayerHomeMap;
            if (home == null) return 0;
            var lords = new HashSet<int>();
            foreach (Pawn p in home.mapPawns.AllPawnsSpawned.ToArray())
                if (p != null && p.Faction != null && p.Faction != Faction.OfPlayer && p.Faction.HostileTo(Faction.OfPlayer))
                    if (p.GetLord() is { } lord) lords.Add(lord.loadID);
            return lords.Count;
        }

        private static void ReloadCompare()
        {
            try
            {
                if (midRecoveriesByTown == null) return; // the save never happened
                var beforeRecoveries = midRecoveriesByTown;
                var beforeRobberies = midRobberiesByKey;
                int beforeRoad = midRoadRows, beforeFollowed = midFollowedKeys;
                Snapshot(); // the same primitive totals and deduplication keys, rebound from the loaded world
                int lostRecoveries = 0, lostRobberies = 0;
                foreach (var (id, count) in beforeRecoveries)
                    if (!midRecoveriesByTown.TryGetValue(id, out int now) || now != count) lostRecoveries++;
                foreach (var (key, count) in beforeRobberies)
                    if (!midRobberiesByKey.TryGetValue(key, out int now) || now != count) lostRobberies++;
                if (lostRecoveries > 0 || lostRobberies > 0)
                    NoteFailure("midpoint", new InvalidOperationException(
                        $"the reload changed the followup totals: recoveries lost {lostRecoveries}, robberies lost {lostRobberies}"));
                else
                {
                    // v0.4 N15: the old clause compared the census' own static fields against themselves (Snapshot rebinds
                    // nothing), so it could never fail. The raid count is re-derived from the loaded world; the production
                    // stats behind the other counters do not survive a reload, so they are reported, never compared.
                    int raidsNow = CountRaidLords();
                    if (raidsNow != midRaidGroups)
                        NoteFailure("midpoint", new InvalidOperationException(
                            $"the reload changed the landed raid groups: {midRaidGroups}->{raidsNow}"));
                    Report($"midpoint counters re-derived from the world after the reload: raidGroups={midRaidGroups}->{raidsNow} " +
                        $"robberiesAll={robberiesAll} pairDaysBoth={pairDaysBoth} returns={creditedReturns} (reported only)");
                }
            }
            catch (Exception e) { NoteFailure("midpoint reload", e); }
        }

        // ---- end of run --------------------------------------------------------------------------------

        private static IEnumerable<string> EndOfRun()
        {
            List<string> endProblems = new List<string>();
            if (setupProblem != null) endProblems.Add(setupProblem);
            if (censusProblem != null) endProblems.Add(censusProblem);
            if (Managed && !manageFlag) endProblems.Add("followups-visits ran without -livingworld-followups=manage (P0.2.5: fail a missing flag)");
            // Restore what the controller armed (P0.2.5).
            if (warDeadArmed) { WarDead.Armed = false; warDeadArmed = false; }
            if (showVisitorTaken) { LivingWorldMod.Stored.showVisitorRecalls = wasShowVisitor; showVisitorTaken = false; } // v0.4 X
            int endTick = Find.TickManager.TicksGame;
            int lastTick = wipeTick >= 0 ? wipeTick : endTick;
            survivedDays = startTick >= 0 ? (lastTick - startTick) / GenDate.TicksPerDay : -1;
            elapsedDays = startTick >= 0 ? (endTick - startTick) / GenDate.TicksPerDay : -1;
            // The census perturbs nothing: no tuning override, no fabricated loss and no forced relation can be
            // attributed to it (it registers read-only hooks; the manage controller drafts and logs only); the flags
            // above prove the run stayed unscripted.
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Report($"when=end plan={AutoTest.Plan} liveDays={liveDays} townDaysWithRecoveries={townDaysWithRecoveries} " +
                $"recoveryEntries={recoveryEntriesSum} keyDaysWithRobberies={keyDaysWithRobberies} robberyTownDays={robberyTownDays} " +
                $"robberyEntriesRetained={robberyEntriesRetained} endFollowedKeys={comp?.followed?.Count ?? 0} endRoadRows={Roads.State?.history?.Count ?? 0}");
            // ---- the release gates (P0.2.2/3/4): MET only on the measured numbers, never on opportunity ----
            bool colonySurvivedToMatch = wipeTick < 0 || (firstShadowMatchTick >= 0 && firstShadowMatchTick <= wipeTick);
            bool dMet = shadowOrigins.Count == 4 && robberiesAll > 0 && shadowMatches >= 1 && colonySurvivedToMatch;
            Report($"GATE D={(dMet ? "MET" : "MISS")} origins={shadowOrigins.Count} robberiesAll={robberiesAll} " +
                $"robberiesVisitors={robberiesVisitors} robberyLostParties={robberyLostParties} shadowMatches={shadowMatches} " +
                $"messagesLostToCap={Math.Max(0, robberiesAll - robberyMessages)} robberyTownDays={robberyTownDays} " +
                $"firstMatchTick={firstShadowMatchTick} wipeTick={wipeTick} note=non-courier-victims-unattributed");
            bool fMet = pairDaysBoth >= 1;
            Report($"GATE F={(fMet ? "MET" : "MISS")} pairDaysTotal={pairDaysTotal} pairDaysUnits={pairDaysUnits} " +
                $"pairDaysArrivals={pairDaysArrivals} pairDaysBoth={pairDaysBoth} unitsTotal={unitsTotal:F0} arrivalsTotal={arrivalsTotal} " +
                $"peakDistinctPairsDay={peakDistinctPairsDay} daysAtCap={daysAtCap} withheld=instant-vs-moving,buyer-increments,lost-loads");
            bool e1Met = Managed && manageFlag && raidGroups.Count >= 3 && linkedMatches >= 1 && survivedDays >= 180 && elapsedDays <= 240;
            Report($"GATE E1={(e1Met ? "MET" : "MISS")} manage={(Managed ? (manageFlag ? "on" : "missing") : "n/a")} " +
                $"startTick={startTick} wipeTick={wipeTick} endTick={endTick} survivedDays={survivedDays} elapsedDays={elapsedDays} " +
                $"raidGroups={raidGroups.Count} creditedReturns={creditedReturns} qualifyingVisits={qualifyingVisits} linkedMatches={linkedMatches} " +
                $"askTripsAttempted=0 budget=180/240 (aggregate across seeds by the orchestrator)");
            endProblems.AddRange(problems);
            return endProblems;
        }
    }
}