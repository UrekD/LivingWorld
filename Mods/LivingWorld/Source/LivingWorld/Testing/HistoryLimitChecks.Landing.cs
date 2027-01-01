using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

// The history on the site page: its replay on the map, its clock and what the landing settles.
internal static partial class HistoryLimitChecks
{
    private static int stepDelayMs; // slows every simulated day, so that a frame budget shows on any machine

    // A step stays long enough for a slow reader whatever the number of events, back and forward meet the same steps, and each names its weightiest event.
    private static void ReplayPlans()
    {
        foreach ((int years, int total, int step) in new[] { (10, 60, 7), (1, 6000, 60), (10, 1800, 225), (0, 6000, 60), (10, 4, 1) })
            Expect(HistoryTimeLapse.LightStepDays(years, total) == step,
                $"Light redraws every {HistoryTimeLapse.LightStepDays(years, total)} days of {total} at {years} years, expected {step}");
        var minor = new ChronicleEventDef { defName = "LWTest_Replay" };
        List<ChronicleEntry> Told(int events, int words) => Enumerable.Range(0, events)
            .Select(_ => new ChronicleEntry { def = minor, tile = PlanetTile.Invalid, text = string.Join(" ", Enumerable.Repeat("word", words)) }).ToList();
        foreach ((int events, int perStep) in new[] { (1, 1), (2, 1), (21, 1), (22, 2), (41, 2), (42, 3) })
        {
            int light = WorldHistory.ReplayEventsPerStep(Told(events, 10), HistoryTimeLapseMode.Light);
            Expect(light == perStep, $"{events} key events play {light} a step, expected {perStep}");
        }
        // Ten words stay 5 seconds: sixty such events fill the five minutes.
        foreach ((int events, int words, int perStep) in new[] { (1, 10, 1), (60, 10, 1), (61, 10, 2), (119, 10, 2), (120, 10, 3), (300, 10, 6), (4000, 10, 68), (75, 1, 1), (76, 1, 2), (60, 20, 2) })
        {
            List<ChronicleEntry> told = Told(events, words);
            int full = WorldHistory.ReplayEventsPerStep(told, HistoryTimeLapseMode.Full);
            float seconds = WorldHistory.ReplayTotalSeconds(told, full);
            Expect(full == perStep && seconds <= 300f, $"{events} recorded events of {words} words play {full} a step for {seconds:F0} s, expected {perStep} a step and at most 300 s");
        }
        foreach ((int words, float seconds) in new[] { (0, 4f), (1, 4f), (7, 4f), (10, 5f), (20, 8.5f), (40, 15.5f) })
        {
            float stays = WorldHistory.ReplaySeconds(string.Join(" ", Enumerable.Repeat("word", words)));
            Expect(Math.Abs(stays - seconds) < 0.01f, $"a text of {words} words stays {stays:F2} s, expected {seconds:F2}");
        }
        for (int n = 1; n <= 200; n++)
        {
            int perStep = WorldHistory.ReplayEventsPerStep(Told(n, 1), HistoryTimeLapseMode.Light), steps = 1;
            var stops = new List<int> { 0 };
            while (stops[^1] < n - 1 && steps++ <= n) stops.Add(WorldHistory.ReplayNext(stops[^1], perStep, n));
            bool same = WorldHistory.ReplayNext(n - 1, perStep, n) == n - 1 && WorldHistory.ReplayPrevious(0, perStep) == 0 && stops.Count <= 21;
            for (int i = 1; i < stops.Count; i++) same &= WorldHistory.ReplayPrevious(stops[i], perStep) == stops[i - 1];
            if (same && stops[^1] == n - 1) continue;
            Expect(false, $"back does not meet the steps of a replay of {n} events ({string.Join(", ", stops)})");
            break;
        }
        // English fits the smallest row; a longer label widens its own button and the row, and no button covers the next.
        float[] small = HistoryReplayPanel.ButtonWidths(_ => 60f), wide = HistoryReplayPanel.ButtonWidths(label => label == "LW_HistoryReplayPlay".Translate() ? 140.2f : 60f);
        Expect(small.All(w => w == 82f) && HistoryReplayPanel.RowWidth(small) == 434f, $"short labels make a row of {HistoryReplayPanel.RowWidth(small)}");
        Expect(wide[1] == 157f && HistoryReplayPanel.RowWidth(wide) == 509f, $"a label of 140 has a button of {wide[1]} in a row of {HistoryReplayPanel.RowWidth(wide)}");
        var content = new Rect(0f, 0f, 600f, 200f);
        for (int i = 0; i < wide.Length; i++)
        {
            Rect button = HistoryReplayPanel.ButtonRect(content, i, wide);
            float next = i + 1 < wide.Length ? HistoryReplayPanel.ButtonRect(content, i + 1, wide).x - 6f : content.width;
            Expect(button.width == wide[i] && Math.Abs(button.xMax - next) < 0.01f, $"button {i} ends at {button.xMax}, the next place begins at {next}");
        }
        ChronicleEventDef Weight(ChronicleImportance importance) => new() { defName = "LWTest_" + importance, importance = importance };
        PlanetTile place = Find.WorldObjects.Settlements[0].Tile;
        ChronicleEntry Entry(ChronicleImportance importance, bool placed) => new() { def = Weight(importance), tile = placed ? place : PlanetTile.Invalid };
        var list = new List<ChronicleEntry>
        {
            Entry(ChronicleImportance.Minor, true), Entry(ChronicleImportance.Notable, false), Entry(ChronicleImportance.Notable, true),
            Entry(ChronicleImportance.Notable, false), Entry(ChronicleImportance.Minor, true), Entry(ChronicleImportance.Notable, true),
        };
        foreach ((int from, int to, int named) in new[] { (0, 0, 0), (0, 1, 1), (0, 4, 2), (3, 4, 3), (0, 5, 5) })
            Expect(WorldHistory.ReplayHeadline(list, from, to) == named,
                $"the step over events {from} to {to} names event {WorldHistory.ReplayHeadline(list, from, to)}, expected {named}");
        // The last step ends the history, also over a capture as weighty that has a place.
        var closing = new List<ChronicleEntry> { Entry(LWChronicleDefOf.LW_StoryBegins.importance, true), Entry(LWChronicleDefOf.LW_StoryBegins.importance, true),
            Entry(ChronicleImportance.Major, true), new() { def = LWChronicleDefOf.LW_StoryBegins, tile = PlanetTile.Invalid } };
        for (int perStep = 1; perStep <= 3; perStep++)
        {
            int from = (closing.Count - 2) / perStep * perStep + 1, named = WorldHistory.ReplayHeadline(closing, from, closing.Count - 1);
            Expect(named == closing.Count - 1, $"the last step of {perStep} events names event {named}, not the end of the history");
        }
    }

    // An event is shown with the picture published after it: a founding with its town, while the opening picture lacks it.
    private static void ReplayPictureAfterEvent()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        WorldHistory.ReplayStop();
        TerritorySource[] full = (TerritorySource[])Territory.Current?.sources.Clone();
        int town = full == null ? -1 : Array.FindIndex(full, s => s.obj is Settlement && !s.player);
        if (comp == null || town < 0) { Expect(false, "the picture case: no component or no town in the territory picture"); return; }
        int id = full[town].objectId;
        try
        {
            Expect(Territory.ReplayPublish(full.Where((_, i) => i != town).ToArray()), "the picture case: the day's picture was refused");
            var founding = new ChronicleEntry { def = LWChronicleDefOf.LW_StoryBegins, worldObjectId = id, tile = full[town].obj.Tile };
            AccessTools.Method(typeof(WorldHistory), "ReplayRecordAt").Invoke(null, new object[] { founding, HistoryTimeLapseMode.Full });
            Expect(Territory.ReplayPublish(full), "the picture case: the next day's picture was refused");
            AccessTools.Method(typeof(WorldHistory), "ReplayAttachPicture").Invoke(null, new object[] { 1 });
            bool shown = WorldHistory.ReplayEvents.Count == 1 && WorldHistory.ReplayPictureOf(0) >= 0
                && WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(0)).Any(s => s.objectId == id);
            Expect(shown, "a founding's own picture does not have its town");
            var opening = (TerritorySource[])AccessTools.Field(typeof(WorldHistory), "replayBefore").GetValue(null);
            Expect(opening != null && opening.All(s => s.objectId != id), "the picture before the first event already has the town it founds");

            var next = (TerritorySource[])full.Clone();
            next[town].factionId++;
            next[town].reach++;
            for (int i = 0; i < next.Length; i++) next[i].priority = i + 0.125f;
            Array.Reverse(next);
            AccessTools.Method(typeof(WorldHistory), "ReplayRecordAt").Invoke(null, new object[] { founding, HistoryTimeLapseMode.Full });
            Expect(Territory.ReplayPublish(next), "the changed picture was refused");
            AccessTools.Method(typeof(WorldHistory), "ReplayAttachPicture").Invoke(null, new object[] { 2 });
            Expect(PreLandingChain.SamePicture(full, WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(0)), out string firstWhy),
                $"the first picture changed after the second was recorded: {firstWhy}");
            Expect(PreLandingChain.SamePicture(next, WorldHistory.ReplayPicture(WorldHistory.ReplayPictureOf(1)), out string nextWhy),
                $"the second picture lost a source or its priority: {nextWhy}");
            var stored = AccessTools.Field(typeof(WorldHistory), "replaySources")?.GetValue(null) as List<TerritorySource>;
            Expect(stored?.Count == full.Length + 1, $"two pictures with one changed town kept {stored?.Count} full sources, expected {full.Length + 1}");
        }
        finally
        {
            WorldHistory.ForgetReplay();
            Territory.Rebuild(comp);
            WorldOverlay.InvalidateAll();
        }
    }

    // What a step marks on the map (a town that appeared, fell, changed hands), and where the view turns.
    private static void ReplayMarksChanges()
    {
        TerritorySource[] towns = Territory.Current?.sources.Where(s => s.obj is Settlement).Take(4).ToArray();
        if (towns is not { Length: 4 }) { Expect(false, "the marks case: fewer than 4 towns in the territory picture"); return; }
        TerritorySource taken = towns[1];
        taken.factionId++;
        var changes = new Dictionary<int, TownChange>();
        var former = new Dictionary<int, TerritorySource>();
        HistoryReplayMap.CollectChanges(new[] { towns[0], towns[1], towns[2] }, new[] { taken, towns[2], towns[3] }, changes, former);
        TownChange At(int i) => changes.TryGetValue(towns[i].tile, out TownChange change) ? change : TownChange.None;
        Expect(At(0) == TownChange.Fell && At(1) == TownChange.ChangedHands && At(2) == TownChange.None && At(3) == TownChange.Appeared,
            $"the marks read {At(0)}, {At(1)}, {At(2)}, {At(3)}, expected Fell, ChangedHands, None, Appeared");
        Expect(former.Count == 2 && former.ContainsKey(towns[0].tile) && former.TryGetValue(towns[1].tile, out TerritorySource old) && old.factionId == towns[1].factionId,
            "the fallen and the taken town are not kept as they were");
        HistoryReplayMap.CollectChanges(null, towns, changes, former);
        Expect(changes.Count == 0 && former.Count == 0, "a step with nothing before it marks towns");

        Expect(!AccessTools.GetDeclaredFields(typeof(HistoryReplayMap)).Any(f => f.IsStatic
            && f.FieldType == typeof(AccessTools.FieldRef<WorldCameraDriver, float>) && f.GetValue(null) != null),
            "replay cleanup bound the private camera field before the first zoom");
        var side = new Vector3(0.6f, 0.8f, 0f);
        Expect((HistoryReplayMap.LookTarget(side * 100f) - side).magnitude < 1e-4f, "the view does not turn to an event off the poles");
        foreach (Vector3 pole in new[] { new Vector3(0f, 100f, 0f), new Vector3(10f, -100f, 0f) })
        {
            Vector3 look = HistoryReplayMap.LookTarget(pole);
            Expect(Mathf.Abs(look.y) <= 0.9661f && look.y * pole.y > 0f && Mathf.Abs(look.magnitude - 1f) < 1e-3f, $"the view turns to {look} for an event at the pole {pole}");
        }
    }

    // The site page's clock: the game's own follows whatever tile was picked, the history's does not.
    private static void LandingBaseClock()
    {
        const int day = GenDate.TicksPerDay, start = SimClock.LandingBaseTicksAbs;
        Expect(SimClock.LandingBase == null && SimClock.TicksAbs == GenTicks.TicksAbs, "a landed game is not on its own clock");
        try
        {
            SimClock.HoldLandingBase();
            Expect(SimClock.TicksAbs == start, $"the held clock reads {SimClock.TicksAbs}, expected {start}");
            using (SimClock.History(-day))
            {
                Expect(SimClock.TicksAbs == start - day, "a history on the site page does not run from the held clock");
                SimClock.LeaveLandingBase(700);
                Expect(SimClock.TicksAbs == start + 700 - day, "a history that still runs did not move with the landing");
            }
            Expect(SimClock.LandingBase == null && SimClock.TicksAbs == GenTicks.TicksAbs, "the landing did not give the clock back");
        }
        finally
        {
            SimClock.LeaveLandingBase(0);
        }
    }

    /// <summary>Runs the body over a component without a past of its own, on the site page's clock; everything is put back.</summary>
    internal static void WithOwnPast(Action<LivingWorldComponent> body)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp == null) { Expect(false, "the landing cases: no component"); return; }
        var saved = (comp.chronicle, comp.wars, comp.legends, comp.factionStates, LandingSettle.LastShift, Find.IdeoManager.classicMode);
        try
        {
            comp.chronicle = new ChronicleLog();
            comp.wars = new List<War>();
            comp.legends = new List<LegendRecord>();
            comp.factionStates = new List<FactionState>();
            Find.IdeoManager.classicMode = false;
            SimClock.HoldLandingBase();
            body(comp);
        }
        finally
        {
            SimClock.LeaveLandingBase(0);
            (comp.chronicle, comp.wars, comp.legends, comp.factionStates, LandingSettle.LastShift, Find.IdeoManager.classicMode) = saved;
        }
    }

    // The landing moves every date of the past by the same ticks, a fallen faction's year with its record.
    private static void LandingMovesDates() => WithOwnPast(comp =>
    {
        const int start = SimClock.LandingBaseTicksAbs, shift = 8 * GenDate.TicksPerTwelfth;
        var fall = new LegendRecord { kind = LegendKind.Fall, factionA = 11001 };
        fall.SetDate(start - 5L * GenDate.TicksPerDay);
        Expect(fall.year == 5499 && fall.day == 55, $"five days before the held clock is {fall.year}, day {fall.day}, expected 5499, day 55");
        var fallen = new FactionState { factionId = 11001, retiredYear = fall.year };
        var living = new FactionState { factionId = 11002 };
        int never = living.retiredYear;
        var tale = new ChronicleEntry { id = 1, def = LWChronicleDefOf.LW_StoryBegins, ticksAbs = start - GenDate.TicksPerDay };
        comp.legends.Add(fall);
        comp.factionStates.Add(fallen);
        comp.factionStates.Add(living);
        comp.chronicle.entries.Add(tale);
        LandingSettle.Settle(comp, start + shift);
        Expect(LandingSettle.LastShift == shift && SimClock.LandingBase == null, "the landing did not settle the clock");
        Expect(tale.ticksAbs == start - GenDate.TicksPerDay + shift, "the chronicle did not move with the landing");
        Expect(fall.year == 5500 && fall.day == 35, $"the legend moved to {fall.year}, day {fall.day}, expected 5500, day 35");
        Expect(fallen.retiredYear == 5500 && living.retiredYear == never, "the fallen faction's year did not follow its record");
    });

    // A rematch finds the peace before it by its date: the entry moves with the clock the war's game ticks are read by.
    private static void LandingMovesWars() => WithOwnPast(comp =>
    {
        var (previous, current, _, peace) = WarHistoryChecks.Fixture();
        comp.wars = new List<War> { current, previous };
        comp.chronicle = new ChronicleLog { entries = new List<ChronicleEntry> { peace } };
        LandingSettle.Settle(comp, GenTicks.TicksAbs);
        Expect(LandingSettle.LastShift != 0, "the colony's clock is the held one: the war case proves nothing");
        Expect(new Page_Wars().ReadEnding(current).account == peace, "after the landing a war no longer finds the peace that ended the one before it");
    });

    // The classic mode chosen after the history: the game has deleted the ideoligions, so no key, share or tale of them stays.
    private static void ClassicModeForgetsFaiths() => WithFaithPast(LivingFaith ?? "LWTest_Faith", (comp, town, state) =>
    {
        LandingSettle.Settle(comp, SimClock.LandingBaseTicksAbs);
        Expect(town.faithKeys != null && state.addedMinors.Count == 1 && comp.chronicle.entries.Count == 3, "a landing with ideoligions lost the faiths of the past");
        if (ModsConfig.IdeologyActive)
        {
            Find.IdeoManager.classicMode = true;
            LandingSettle.Settle(comp, SimClock.LandingBaseTicksAbs);
        }
        else Faiths.ForgetHistory(comp); // the setting needs the expansion, the clearing does not
        ExpectFaithsForgotten(comp, town, state, "in the classic mode");
    });

    // The classic mode chosen after the history and left again: the game made new ideoligions, and the past still names the deleted ones.
    private static void LostFaithsForgotten() => WithFaithPast("LWTest_Faith", (comp, town, state) =>
    {
        Expect(Faiths.AllGone(comp), "a past whose only faith is gone counts as one with living faiths");
        if (LivingFaith is { } living)
        {
            state.faithKeys.Add(living);
            Expect(!Faiths.AllGone(comp), "a past with one living faith counts as one whose faiths are gone");
            state.faithKeys.Remove(living);
        }
        if (ModsConfig.IdeologyActive)
        {
            LandingSettle.Settle(comp, SimClock.LandingBaseTicksAbs);
            ExpectFaithsForgotten(comp, town, state, "that the game has deleted");
        }
        else Faiths.ForgetHistory(comp);
        Expect(!Faiths.AllGone(comp), "a past without faiths counts as one whose faiths are gone");
    });

    // The key of an ideoligion of this game (null: none, the expansion is off).
    private static string LivingFaith => ModsConfig.IdeologyActive && Find.IdeoManager.IdeosListForReading.Count > 0 ? Faiths.KeyOf(Find.IdeoManager.IdeosListForReading[0]) : null;

    /// <summary>Runs the body over a past with one faith: a town and a faction that hold this key, and two tales of three about it. No other town holds any.</summary>
    private static void WithFaithPast(string key, Action<LivingWorldComponent, CompSettlementLife, FactionState> body)
    {
        var towns = Find.WorldObjects.Settlements.Select(t => t.GetComponent<CompSettlementLife>()).Where(s => s != null)
            .Select(s => (s, s.faithKeys, s.faithShares, s.faithMajority, s.faithTradeUsed)).ToList();
        if (towns.Count == 0) { Expect(false, "the faith cases: no town"); return; }
        try
        {
            WithOwnPast(comp =>
            {
                foreach (var t in towns) t.s.faithKeys = null;
                CompSettlementLife town = towns[0].s;
                town.faithKeys = new List<string> { key };
                town.faithShares = new List<float> { 1f };
                town.faithMajority = key;
                town.faithTradeUsed = 0.5f;
                var state = new FactionState { factionId = 11001, faithKeys = new List<string> { key }, faithShares = new List<float> { 1f } };
                state.addedMinors.Add(key);
                state.minorDropStreak.Add(key);
                state.colonyHeldMinors.Add(key);
                comp.factionStates.Add(state);
                ChronicleEventDef[] tales = { LWChronicleDefOf.LW_FaithTookRoot, LWChronicleDefOf.LW_FaithTolerated, LWChronicleDefOf.LW_StoryBegins };
                for (int i = 0; i < tales.Length; i++) comp.chronicle.entries.Add(new ChronicleEntry { id = i + 1, def = tales[i] });
                body(comp, town, state);
            });
        }
        finally
        {
            foreach (var (s, keys, shares, majority, used) in towns)
            {
                s.faithKeys = keys;
                s.faithShares = shares;
                s.faithMajority = majority;
                s.faithTradeUsed = used;
            }
        }
    }

    private static void ExpectFaithsForgotten(LivingWorldComponent comp, CompSettlementLife town, FactionState state, string when)
    {
        Expect(town.faithKeys == null && town.faithShares == null && town.faithMajority == null && town.faithTradeUsed == 0f, $"a town keeps its faiths {when}");
        Expect(state.faithKeys == null && state.faithShares == null && state.addedMinors.Count == 0 && state.minorDropStreak.Count == 0 && state.colonyHeldMinors.Count == 0,
            $"a faction keeps its faiths {when}");
        Expect(comp.chronicle.entries.Count == 1 && comp.chronicle.entries[0].def == LWChronicleDefOf.LW_StoryBegins, $"the chronicle tells of faiths {when}");
    }

    // A start that threw goes back to the first live tick only while no day was simulated: never a second history over a first.
    private static void ThrownStartHandsBack()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp == null) { Expect(false, "the thrown-start case: no component"); return; }
        bool done = comp.historyDone;
        FieldInfo runDay = AccessTools.Field(typeof(WorldHistory), "runDay");
        try
        {
            Expect(WorldHistory.Generate(comp, 1) && WorldHistory.Landed, "the thrown-start case: the history did not land");
            comp.lastDailyTick = Find.TickManager.TicksAbs;
            Expect(!LandingHistory.HandBackThrownStart(comp) && comp.historyDone, "a finished history was handed back to run again");

            WorldHistory.ResetFailed(); // a new world: nothing has run in it
            SimClock.HoldLandingBase();
            Expect(LandingHistory.HandBackThrownStart(comp) && !comp.historyDone && SimClock.LandingBase == null, "a start that threw before the run was not handed back");

            Expect((bool)AccessTools.Method(typeof(WorldHistory), "Begin").Invoke(null, new object[] { comp, 1 }) && WorldHistory.Running, "the half-armed run did not begin");
            comp.historyDone = true;
            runDay.SetValue(null, 0);
            Expect(!LandingHistory.HandBackThrownStart(comp) && comp.historyDone && WorldHistory.Running, "a run with a simulated day was handed back");
            runDay.SetValue(null, -1);
            Expect(LandingHistory.HandBackThrownStart(comp) && !comp.historyDone && !WorldHistory.Running, "a half-armed run was not dropped and handed back");
        }
        finally
        {
            if (WorldHistory.Running) WorldHistory.ResetAbandoned();
            SimClock.LeaveLandingBase(0);
            comp.historyDone = done;
        }
    }

    // Skip leaves out the map and the replay (no event is recorded), not the frames: a slice ends within its budget and the window goes on answering.
    private static void SkipKeepsFrames()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        WorldHistory.HistoryPump pump = Current.Game?.GetComponent<WorldHistory.HistoryPump>();
        if (comp == null || pump == null) { Expect(false, "the skip case: no component or pump"); return; }
        const int delay = 15;
        int lapse = LivingWorldMod.Settings.historyTimeLapseRaw;
        try
        {
            LivingWorldMod.Settings.historyTimeLapse = HistoryTimeLapseMode.Full;
            LandingHistory.TestEstablishHook(comp);
            HistoryTimeLapse.ResetRunState();
            Expect(WorldHistory.GenerateChunked(comp, 1), "the skipped run did not start");
            WorldHistory.RequestSkip();
            stepDelayMs = delay;
            int frames = 0, most = 0, first = stepCalls;
            while (WorldHistory.Running && frames++ < 1000)
            {
                int before = stepCalls;
                pump.GameComponentUpdate();
                most = Math.Max(most, stepCalls - before);
            }
            Log.Message($"[LivingWorld:test] skip: {stepCalls - first} days in {frames} frames, at most {most} days in one");
            Expect(WorldHistory.Landed && stepCalls - first == GenDate.DaysPerYear, $"the skipped run did not simulate its year ({stepCalls - first} days, landed {WorldHistory.Landed})");
            Expect(most <= WorldHistory.HistoryPump.SkipChunkMs / delay + 2, $"a skipped run simulated {most} days of {delay} ms in one frame (budget {WorldHistory.HistoryPump.SkipChunkMs} ms)");
            Expect(HistoryTimeLapse.StatDecisions > 0 && HistoryTimeLapse.StatAllowed == 0, $"a skipped run redrew the map {HistoryTimeLapse.StatAllowed} times ({HistoryTimeLapse.StatDecisions} asked)");
            Expect(WorldHistory.ReplayRecorded == 0 && !WorldHistory.ReplayPlaying, $"a skipped run still keeps a replay ({WorldHistory.ReplayRecorded} events, playing {WorldHistory.ReplayPlaying})");
            comp.lastDailyTick = Find.TickManager.TicksAbs;
        }
        finally
        {
            stepDelayMs = 0;
            int drain = 0;
            while (WorldHistory.Running && drain++ < 50000) pump.GameComponentUpdate();
            LivingWorldMod.Settings.historyTimeLapseRaw = lapse;
            LandingHistory.ClearHook();
        }
    }
}
