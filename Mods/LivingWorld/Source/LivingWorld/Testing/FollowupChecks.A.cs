using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "followups", specs/v04-plan.md §11 lane A: A01 the Rise detail (exact cause, decoys, both modes, one open
    /// detail, fresh rows, cull, links) and A02 the pending dynasty pair (capture rules on a live faction state, the
    /// FactionDay consumption, and the pair surviving a halfway save). The deephistory plan carries the same production
    /// APIs under its own IDs (LegendViewChecks.FollowupDetails/DynastyNames); these are the followups instances the
    /// split asked for, so each case's log shows its setup ran under this plan.
    /// </summary>
    internal static partial class FollowupChecks
    {
        // ---- A01 ---------------------------------------------------------------------------------------------

        private static LegendRecord Rec(int id, int year, LegendKind kind, int a = -1, int b = -1, int day = 0,
            string nameA = null, string detail = null, int cause = -1) => new LegendRecord
        {
            id = id, year = year, day = (byte)day, kind = kind, factionA = a, factionB = b,
            nameA = nameA, detail = detail, causeId = cause, weight = LegendRecords.WeightOf(kind),
        };

        /// <summary>
        /// A01: the Rise detail expands only through a nonnegative causeId onto a distinct earlier Fall of the Rise's
        /// factionB, never by place, name, year or Chronicle ID; the exact text (day + 1, zero-based) shows in both
        /// modes, one detail at a time, fresh rows after a toggle (detailVersion in the cache key), and a culled or
        /// ambiguous cause backs its text.
        /// </summary>
        private static void RiseDetail(F f)
        {
            var list = new List<LegendRecord>
            {
                Rec(1, 5500, LegendKind.Rise, a: 10, b: 20, day: 50, nameA: "Reborn Realm", detail: "restored", cause: 2),
                Rec(2, 5498, LegendKind.Fall, a: 20, b: 5, day: 41, nameA: "Old Realm", detail: "Razed"), // the cause: earlier, same people
                Rec(3, 5498, LegendKind.Fall, a: 21, b: 5, day: 30, nameA: "Old Realm", detail: "Razed"), // same name and year, another day and people: a decoy
                Rec(4, 5501, LegendKind.Rise, a: 10, b: 20, day: 10, nameA: "Later Rise", detail: "restored", cause: 2), // the Fall is older still: allowed
                Rec(5, 5480, LegendKind.Rise, a: 11, b: 20, day: 1, nameA: "Wrong Cause", detail: "restored", cause: 6), // the cause is a Rise: wrong kind
                Rec(6, 5479, LegendKind.Fall, a: 21, b: 5, day: 3, nameA: "Old Realm", detail: "Razed"),
                Rec(7, 5490, LegendKind.Rise, a: 12, b: 20, day: 2, nameA: "Future Cause", detail: "restored", cause: 2), // v0.4 review 24: the cause Fall is of a LATER year, same people — the single deviated predicate (chronology)
                Rec(8, 5482, LegendKind.Rise, a: 13, b: 20, day: 3, nameA: "Culled Cause", detail: "restored", cause: 99), // the cause is absent
                Rec(9, 5502, LegendKind.Fall, a: 20, b: 5, day: 60, nameA: "Future Fall", detail: "Razed"), // newer than every Rise above
                Rec(10, 5483, LegendKind.Rise, a: 14, b: 20, day: 4, nameA: "First Day", detail: "restored", cause: 11),
                Rec(11, 5483, LegendKind.Fall, a: 20, b: 5, day: 0, nameA: "Old Realm", detail: "Razed"), // day of year 0: shows as day 1
                Rec(12, 5500, LegendKind.Rise, a: 15, b: 20, day: 5, nameA: "Ambiguous", detail: "restored", cause: 13),
                Rec(13, 5499, LegendKind.Fall, a: 20, b: 5, day: 5, nameA: "Twin", detail: "Razed"), // two records share the id: ambiguous, never matched
                Rec(13, 5499, LegendKind.Fall, a: 20, b: 5, day: 5, nameA: "Twin", detail: "Razed"),
                Rec(14, 5495, LegendKind.Rise, a: 10, b: 20, day: 6, nameA: "Wrong Kind", detail: "restored", cause: 15), // v0.4 review 24: the cause is a Rise, not a Fall
                Rec(15, 5494, LegendKind.Rise, a: 20, b: 20, day: 1, nameA: "Kind Cause", detail: "restored"), // an earlier Rise of the same people (v0.4 item 24: factionA now matches the referrer's factionB — the control deviates in kind only)
                Rec(16, 5500, LegendKind.Rise, a: 10, b: 20, day: 7, nameA: "Future Fall Referrer", detail: "restored", cause: 9), // the fixture's future Fall now has a referring Rise
            };
            var view = new LegendView();
            view.Sync(list, 1);
            LegendRecord rise = list[0];
            // Positive first: the exact cause expands with its dated text, in both modes.
            // v0.4 25: DetailFor is an RNG-free read - bracketed cold (first call fills the cache) then warm (cache hit).
            Rand.PushState(72341); float dR1 = Rand.Value; Rand.PopState();
            Rand.PushState(72341);
            string detail = view.DetailFor(rise);
            string detailWarm = view.DetailFor(rise);
            float dR2 = Rand.Value;
            Rand.PopState();
            Expect("A01", dR1.Equals(dR2), $"DetailFor consumed RNG ({dR1} -> {dR2})");
            Expect("A01", detailWarm == detail, "the cached DetailFor differs");
            Expect("A01", detail != null && detail.Contains("Day 42") && detail.Contains(view.TextOf(list[1])),
                $"the exact cause does not expand with its dated text: [{detail}]");
            Expect("A01", view.DetailFor(list[3]) != null, "a second Rise on the same Fall has no detail");
            Expect("A01", view.DetailFor(list[9]) != null && view.DetailFor(list[9]).Contains("Day 1"),
                "a day of year 0 does not expand as day 1");
            // The decoy shares name and year but not day or people: the join is by ID, so the Rise still finds its own cause.
            Expect("A01", detail != null && detail.Contains("Day 42") && !detail.Contains("Day 31"),
                $"the decoy Fall supplied the text: [{detail}]");
            // Negative controls (v0.4 review 24): each deviates from the passing pair above in exactly ONE predicate,
            // and each asserts the injected condition fired AND the observed rejection — a fixture typo can no longer
            // pass vacuously, and no control is masked by a second fault (chronology included).
            // Wrong people: the cause Fall is of another people, chronology intact.
            Expect("A01", list[5].kind == LegendKind.Fall && list[5].factionA == 21 && list[4].factionB == 20 && list[5].year < list[4].year,
                "the wrong-people control no longer injects a same-chronology Fall of another people");
            Expect("A01", view.DetailFor(list[4]) == null, "a Fall of another people backs its text");
            // Future cause: the cause Fall is of a later year, same people.
            Expect("A01", list[1].factionA == list[6].factionB && list[1].year > list[6].year,
                "the future-cause control no longer injects a later-year Fall of the same people");
            Expect("A01", view.DetailFor(list[6]) == null, "a future Fall backs its text");
            // Wrong kind: the cause is a Rise, not a Fall (v0.4 item 24: the same people and chronology hold — kind is the only deviation).
            Expect("A01", list[14].causeId == 15 && list[15].kind == LegendKind.Rise && list[15].year < list[14].year
                && list[15].factionA == list[14].factionB,
                "the wrong-kind control no longer injects an earlier Rise of the same people as the cause");
            Expect("A01", view.DetailFor(list[14]) == null, "a cause that is not a Fall backs its text");
            // The fixture's future Fall, referred to by a Rise of the same people.
            Expect("A01", list[8].kind == LegendKind.Fall && list[8].year > list[16].year && list[8].factionA == list[16].factionB,
                "the future-Fall referrer no longer points at a later-year Fall of the same people");
            Expect("A01", view.DetailFor(list[16]) == null, "a Rise whose cause is a future Fall backs its text");
            // Absent cause: no record carries the id.
            Expect("A01", !list.Any(r => r.id == 99), "the absent-cause control's id exists in the fixture");
            Expect("A01", view.DetailFor(list[7]) == null, "an absent cause backs its text");
            // Ambiguous cause: two records share the id.
            Expect("A01", list.Count(r => r.id == 13) == 2, "the ambiguous-cause control no longer shares an id twice");
            Expect("A01", view.DetailFor(list[11]) == null, "an ambiguous cause id matched");
            // One open detail per view; both modes append it; fresh rows after the toggle (the cache key carries detailVersion).
            IReadOnlyList<LegendRow> closed = view.Build(LegendMode.Timeline, LegendFilter.None);
            view.ToggleDetail(rise.id);
            Expect("A01", view.DetailOpen(rise.id), "ToggleDetail does not open");
            IReadOnlyList<LegendRow> open = view.Build(LegendMode.Timeline, LegendFilter.None);
            Expect("A01", !ReferenceEquals(closed, open), "the toggle reused the cached rows (detailVersion is not in the cache key)");
            string openText = open.First(r => r.record?.id == rise.id).text;
            Expect("A01", openText.Contains("Day 42"), $"the open detail is not appended in Timeline: [{openText}]");
            string peoplesText = view.Build(LegendMode.Peoples, LegendFilter.None).First(r => r.record?.id == rise.id).text;
            Expect("A01", peoplesText.Contains("Day 42"), "the open detail is not appended in Peoples");
            view.ToggleDetail(list[3].id);
            Expect("A01", !view.DetailOpen(rise.id) && view.DetailOpen(list[3].id), "two details stay open at once");
            view.ToggleDetail(list[3].id);
            Expect("A01", !view.DetailOpen(list[3].id), "ToggleDetail does not close");
            // The synthetic Measure: the open row measures taller than the closed one (heights keyed by id, indent and text).
            var layout = new LegendsList();
            Func<string, float, float> calc = (text, width) => 18f * (1 + text.Length / Math.Max(1f, width / 6f));
            layout.Measure(closed, 400f, calc);
            var heights = (Dictionary<(int id, int indent, string text), float>)AccessTools.Field(typeof(LegendsList), "heights").GetValue(layout);
            float closedHeight = heights[(rise.id, 0, closed.First(r => r.record?.id == rise.id).text)];
            view.ToggleDetail(rise.id);
            IReadOnlyList<LegendRow> reopened = view.Build(LegendMode.Timeline, LegendFilter.None);
            layout.Measure(reopened, 400f, calc);
            Expect("A01", heights[(rise.id, 0, reopened.First(r => r.record?.id == rise.id).text)] > closedHeight,
                "the opened row does not measure taller than the closed one");
            // The faction link survives the open detail.
            var linked = new LegendView(id => id == 10);
            linked.Sync(list, 1);
            Expect("A01", linked.LinkFor(linked.Build(LegendMode.Timeline, LegendFilter.None).First(r => r.record?.id == rise.id)) == 10,
                "the record's faction link is lost");
            linked.ToggleDetail(rise.id);
            Expect("A01", linked.LinkFor(linked.Build(LegendMode.Timeline, LegendFilter.None).First(r => r.record?.id == rise.id)) == 10,
                "the detail loses the record's faction link");
            // Cull: the cause leaves the retained list, the detail backs its text and the open id clears on the next sync.
            view.Sync(list, 1);
            view.ToggleDetail(rise.id);
            list.RemoveAt(1);
            view.Sync(list, 2);
            Expect("A01", view.DetailFor(rise) == null, "a culled cause still backs the detail");
            Expect("A01", !view.DetailOpen(rise.id), "the open id survives the cause leaving the list");
        }

        // ---- A02 ---------------------------------------------------------------------------------------------

        /// <summary>The live-faction capture: a forced succession with knownBefore captures the pair only while the day's
        /// last ruler is the predecessor itself; a mismatched predecessor is never guessed; a same-house successor raises
        /// no episode. Everything the case touches on the real faction state is restored.</summary>
        private static void DynastyPendingLive(F f)
        {
            LivingWorldComponent comp = f.comp;
            FactionState fs = comp.factionStates.FirstOrDefault(s => s != null && s.faction != null && s.faction.leader != null
                && !s.faction.leader.Dead && FactionState.IsSimulated(s.faction));
            if (fs == null) throw new Skip("no live simulated faction with a ruler");
            Pawn heir = EFreshColonist();
            heir.Name = new NameTriple("Edmund", "Edmund", "Haleworth");
            Pawn third = EFreshColonist();
            third.Name = new NameTriple("Aelnoth", "Aelnoth", "Cwenburg");
            int legends = comp.legends.Count;
            int nextId = comp.nextLegendId;
            var saved = (fs.house, fs.houseGenerations, fs.houseLeaderId, fs.lastLeaderThingId, fs.lastLeaderName,
                fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming);
            try
            {
                fs.house = "Ealding";
                fs.houseLeaderId = fs.faction.leader.thingIDNumber;
                fs.lastLeaderThingId = fs.faction.leader.thingIDNumber;
                fs.lastLeaderName = "Reginald Vane";
                Rulers.Succeed(fs, heir, succession: true, knownBefore: true); // the 65% rename bypassed
                Expect("A02", fs.pendingNewHouse && fs.pendingOutgoing == "Reginald Vane" && fs.pendingIncoming == "Edmund Haleworth"
                    && fs.house == "Haleworth" && fs.pendingOldHouse == "Ealding",
                    $"the succession does not capture the pair: out [{fs.pendingOutgoing}] in [{fs.pendingIncoming}] house [{fs.house}]");
                Expect("A02", comp.legends.Count == legends, "Succeed adds a legend record");
                // The same house again: a generation, no episode.
                var same = new FactionState { house = "Haleworth", houseGenerations = 2, houseLeaderId = 101, lastLeaderThingId = 101, lastLeaderName = "Edmund Haleworth" };
                Rulers.Succeed(same, heir, succession: true, knownBefore: true);
                Expect("A02", same.houseGenerations == 3 && !same.pendingNewHouse && same.pendingOutgoing == null,
                    "a same-house successor raises a pending episode");
                // A skipped predecessor: the ledger names nobody, never a guess.
                var mismatch = new FactionState { house = "Ealding", houseLeaderId = 101, lastLeaderThingId = 102, lastLeaderName = "Someone Else" };
                Rulers.Succeed(mismatch, heir, succession: true, knownBefore: true);
                Expect("A02", mismatch.pendingNewHouse && mismatch.pendingOutgoing == null && mismatch.pendingIncoming == null,
                    "a skipped predecessor is named");
                // Another new house replaces the pair.
                fs.lastLeaderThingId = heir.thingIDNumber;
                fs.lastLeaderName = heir.Name.ToStringFull;
                Rulers.Succeed(fs, third, succession: true, knownBefore: true);
                Expect("A02", fs.pendingOutgoing == "Edmund Haleworth" && fs.pendingIncoming == "Aelnoth Cwenburg" && fs.house == "Cwenburg",
                    $"the pair is not replaced on the next succession: out [{fs.pendingOutgoing}] in [{fs.pendingIncoming}]");
                // An unnamed or placeholder predecessor snapshots to null.
                var unnamed = new FactionState { house = "Ealding", houseLeaderId = 101, lastLeaderThingId = 101 };
                Rulers.Succeed(unnamed, heir, succession: true, knownBefore: true);
                Expect("A02", unnamed.pendingOutgoing == null && unnamed.pendingIncoming == "Edmund Haleworth", "an unnamed predecessor invents a name");
                string long200 = new string('x', 200);
                Expect("A02", LegendRecords.SnapName(long200).Length == 128 && LegendRecords.SnapName(null) == null
                    && LegendRecords.SnapName("?") == null, "SnapName does not cap or reject");
            }
            finally
            {
                (fs.house, fs.houseGenerations, fs.houseLeaderId, fs.lastLeaderThingId, fs.lastLeaderName,
                    fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming) = saved;
                Expect("A02", comp.legends.Count == legends && comp.nextLegendId == nextId, "the capture fixture left a record or an id behind");
            }
        }

        /// <summary>Stages a pending dynasty episode on a live faction before the halfway save (strings only: no pawn is
        /// retained across it). Runs after Mark; the reload consumes it.</summary>
        private static int dynastyFsId = -1;
        private static int dynastyNextLegendId = -1;
        private const string DynastyOut = "Reginald Vane";
        private const string DynastyIn = "Edmund Haleworth";

        private static void StageDynasty()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            // v0.4 N27: reserve G01's fixture faction — staging the episode on it too would have G01 overwrite the
            // pending names before the save (two successions on one faction), and the young-world skip path would
            // still carry the overwritten names.
            FactionState fs = comp.factionStates.FirstOrDefault(s => s != null && s.faction != null && s.faction.leader != null
                && !s.faction.leader.Dead && FactionState.IsSimulated(s.faction) && !s.pendingNewHouse
                && s.faction.loadID != gFacBLoadId);
            if (fs == null)
            {
                SkipNote("A02 reload: SKIP (no live simulated faction with a ruler other than G01's fixture to stage the episode on)");
                return;
            }
            dynastyFsId = fs.faction.loadID;
            dynastyNextLegendId = comp.nextLegendId;
            fs.houseLeaderId = fs.faction.leader.thingIDNumber; // the day's own ruler: no second episode, only the staged one is consumed
            fs.lastLeaderThingId = fs.faction.leader.thingIDNumber;
            fs.goal = RulerGoalKind.Hold;
            fs.goalSince = SimClock.Now;
            fs.rulerRollTick = SimClock.Now;
            fs.pendingNewHouse = true;
            fs.pendingOutgoing = DynastyOut;
            fs.pendingIncoming = DynastyIn;
        }

        /// <summary>Consumes the staged episode through FactionDay after the reload: the record carries the pair, the
        /// episode clears, the chronicle and the legend counter go back, and the faction state is restored.</summary>
        private static void ConsumeDynasty()
        {
            if (dynastyFsId < 0) return;
            // v0.4 N1 (review 09): in the removal variant the preparation cleared the staged episode before the save, so
            // there is nothing to consume — loud SKIP instead of a failure on the deliberately cleared state.
            if (RemovalVariant) { SkipNote("A02 reload: SKIP (the removal variant prepared the world before the save; the staged episode is gone)"); dynastyFsId = -1; return; }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.factionStates.FirstOrDefault(s => s?.faction?.loadID == dynastyFsId);
            if (fs == null)
            {
                problems.Add("A02 reload: the staged faction is gone after the reload");
                dynastyFsId = -1;
                return;
            }
            Expect("A02", fs.pendingNewHouse && fs.pendingOutgoing == DynastyOut && fs.pendingIncoming == DynastyIn,
                "the staged episode did not survive the save and reload");
            var saved = (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.house, fs.houseGenerations,
                fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming,
                fs.goal, fs.goalSince, fs.rulerRollTick);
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
            Expect("A02", rec != null && rec.kind == LegendKind.Dynasty && rec.factionA == dynastyFsId
                && rec.outgoingRuler == DynastyOut && rec.incomingRuler == DynastyIn,
                "FactionDay did not consume the episode onto a Dynasty record");
            Expect("A02", !fs.pendingNewHouse && fs.pendingOutgoing == null && fs.pendingIncoming == null,
                "the episode is not cleared after consumption");
            if (rec != null) comp.legends.Remove(rec);
            while (comp.chronicle.entries.Count > chronicle) comp.chronicle.entries.RemoveAt(comp.chronicle.entries.Count - 1);
            (fs.rulerThingId, fs.lastLeaderThingId, fs.lastLeaderName, fs.houseLeaderId, fs.house, fs.houseGenerations,
                fs.pendingNewHouse, fs.pendingOldHouse, fs.pendingOldGenerations, fs.pendingOutgoing, fs.pendingIncoming,
                fs.goal, fs.goalSince, fs.rulerRollTick) = saved;
            if (dynastyNextLegendId >= 0) comp.nextLegendId = dynastyNextLegendId; // the record's id goes back with the record
            dynastyFsId = -1;
            dynastyNextLegendId = -1;
            Log.Message($"{T}A02 reload: the staged dynasty pair survived the halfway save and was consumed once");
        }

        // ---- A03 ---------------------------------------------------------------------------------------------

        /// <summary>
        /// A03, the compact followups instance of §4's chain: a famine announces, aid completed while the town is still
        /// hungry changes nothing, the first live zero records exactly one recovery at the current absolute tick, a
        /// repeated zero records none, and none of it sends a letter, message or chronicle entry. The reload leg ("reload
        /// and clear twice") is the marker town's round trip (R1); the eviction, prehistory, capture and raze legs are
        /// cases A1–A5 above.
        /// </summary>
        private static void QuietRecovery(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 1);
            if (tiles.Count == 0) throw new Skip("no passable tile within the camp radius");
            CompSettlementLife s = Town(f, f.facA, tiles[0], "Quiet town");
            Announce(s);
            Expect("A03", s.famineAnnounced, "the famine did not announce");
            Expect("A03", s.recoveryTicks?.Count == 0, $"an announcement alone recorded {s.recoveryTicks?.Count ?? 0} recoveries");
            var request = new AidRequest
            {
                settlementId = s.Settlement.ID,
                issuerFactionId = s.Settlement.Faction.loadID,
                commodity = LWDefOf.LW_Food,
                wanted = 100f,
                delivered = 0f,
                deadlineTicks = Now + GenDate.TicksPerDay * 10,
            };
            f.comp.aidRequests.Add(request);
            if (LivingWorldMod.Settings.marketPrices) AidRequests.Notify_Sold(s, LWDefOf.LW_Food, 100f);
            else request.done = true;
            Expect("A03", request.done, "the aid did not complete");
            Narrative.SettlementDay(s, 0); // still hungry, still flagged: nothing
            Expect("A03", s.recoveryTicks?.Count == 0, "a day with the famine still running recorded a recovery");
            // The quiet chain starts once the aid is done: delivery carries its own legitimate message and chronicle.
            int letters = Find.LetterStack.LettersListForReading.Count;
            int messages = MessageCount();
            int chronicleEntries = f.comp.chronicle.entries.Count;
            int tick = SimClock.TicksAbs;
            Clear(s);
            Expect("A03", s.recoveryTicks is { Count: 1 } && s.recoveryTicks[0] == tick,
                $"the first zero recorded [{string.Join(",", s.recoveryTicks ?? new List<int>())}], want one at {tick}");
            Advance(1, () => Clear(s)); // a later zero with the flag consumed: no second recovery from one clear
            Expect("A03", s.recoveryTicks is { Count: 1 } && s.recoveryTicks[0] == tick, "a repeated zero recorded another recovery");
            Expect("A03", Find.LetterStack.LettersListForReading.Count == letters, "the recovery sent a letter");
            Expect("A03", MessageCount() == messages, "the recovery sent a message");
            Expect("A03", f.comp.chronicle.entries.Count == chronicleEntries, "the recovery recorded a chronicle entry");
        }
    }
}