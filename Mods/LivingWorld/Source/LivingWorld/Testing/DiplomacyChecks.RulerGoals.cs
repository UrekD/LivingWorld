using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.CommsHubChecks;

namespace LivingWorld.Testing;

public static partial class DiplomacyChecks
{
    private static void RegisterRulerGoals() => AutoTest.Checks.Add(() =>
        new[]
        {
            Run("Factions keeps the acting ruler's dated outcome", CheckRulerGoals, "ruler-goals"),
            Run("Factions shows a long ruler's goal in full", CheckRulerRoom, "ruler-goals"),
            Run("the choice of a goal does not read the chronicle", CheckGoalChoice, "ruler-goals"),
            Run("a ruler does not take up the goal they just gave up", CheckGoalGivenUp, "ruler-goals"),
        }.Where(result => result != null));

    private static void CheckRulerGoals()
    {
        var comp = TraceContext.Live;
        var state = comp.factionStates.First(s => FactionNews.IsLive(comp, s.faction)
            && s.faction.leader?.Name != null && s.rulerTraits.Count > 0);
        int actor = state.faction.loadID;
        var factions = comp.factionStates.Where(s => FactionNews.IsLive(comp, s.faction)).Select(s => s.faction).ToArray();
        var other = factions.First(f => f != state.faction);
        var headings = factions.Select(f => f.Name).ToHashSet();
        var (original, rulerId, goal, goalTarget, prepared) = (comp.chronicle, state.rulerThingId, state.goal, state.goalTargetId, comp.preparedForRemoval);
        var window = (MainTabWindow_Chronicle)DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle").TabWindow;
        var labels = AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) });
        var observer = new Harmony("urekd.livingworld.test.rulergoals");
        ChronicleEntry Entry(int id, int tick, string kind, string body, int a, int b = -1) =>
            new() { id = id, ticksAbs = SimClock.TicksAbs - GenDate.TicksPerDay + tick, defName = kind, text = body, factionA = a, factionB = b };
        string History(ChronicleEntry entry) => $"Last recorded ruler goal · {entry.DateString}\n{entry.text}";
        string Former(ChronicleEntry entry) => $"Last recorded goal of a former ruler · {entry.DateString}\n{entry.text}";
        string Succession(ChronicleEntry entry) => $"Last recorded succession · {entry.DateString}\n{entry.text}";
        string News(ChronicleEntry entry) => "LW_FactionNews_Latest".Translate(entry.DateString).Resolve() + "\n" + entry.text;
        string[] Card(string[] rows, Faction faction) =>
            rows.SkipWhile(row => row != faction.Name).Skip(1).TakeWhile(row => !headings.Contains(row)).ToArray();
        string[] Paint()
        {
            NewsLabels.Clear();
            NewsGui(window);
            return NewsLabels.ToArray();
        }
        object Stamp() => (Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>(),
            comp.chronicle, comp.chronicle.Revision, comp.chronicle.Count, string.Join(",", comp.chronicle.PendingDigest),
            string.Join(",", comp.chronicle.FollowCandidates), original.Revision, original.Count, string.Join(",", original.PendingDigest),
            string.Join(",", original.FollowCandidates), comp.IdHighWater, comp.factionStates.Count, Find.LetterStack.LettersListForReading.Count,
            Follows.Revision, SimClock.TicksAbs, Find.TickManager.TicksGame);
        observer.Patch(labels, postfix: new HarmonyMethod(typeof(DiplomacyChecks), nameof(RecordNewsLabel)));
        try
        {
            var log = comp.chronicle = new ChronicleLog();
            var achieved = Entry(3, 20, "LW_RulerGoalDone", "Old Ruler founded a town.", actor);
            var rival = Entry(4, 80, "LW_RulerGoalDone", "A rival fulfilled their aim.", other.loadID, actor);
            var succession = Entry(2, 110, "LW_LeaderChanged", "A successor took office.", actor);
            var abandoned = Entry(6, 40, "LW_RulerGoalAbandoned", "Old Ruler gave up founding towns.", actor);
            var headline = Entry(9, 130, "LW_Famine", "A later famine was recorded.", actor);
            log.entries.AddRange(new[] { abandoned, achieved, Entry(5, 40, "LW_RulerGoalDone", "Lower ID at the same tick.", actor), rival,
                Entry(7, 100, "LW_RulerNewGoal", "The ruler changed plans.", actor),
                Entry(1, 110, "LW_LeaderChanged", "An older succession at the same tick.", actor),
                succession, Entry(8, 120, "LW_RulerGoalDone", " ", actor), headline });
            window.SelectPage(2);
            state.rulerThingId = state.faction.leader.thingIDNumber;
            state.goal = RulerGoalKind.Hold;
            string ruler = Rulers.Line(comp, state);
            object before = Stamp();
            var rows = Paint();
            var actorCard = Card(rows, state.faction);
            Expect(actorCard.Contains(Former(abandoned)) && actorCard.Contains(ruler) && Card(rows, other).Contains(History(rival))
                && rows.Count(row => row.StartsWith("Last recorded ruler goal")) == 1
                && rows.Count(row => row.StartsWith("Last recorded goal of a former ruler")) == 1
                && actorCard.Contains(Succession(succession)) && actorCard.Contains(News(headline)),
                "Factions did not paint both acting rulers' dated outcomes, the current aim and a separate dated succession beside later news");
            Expect(rows.SequenceEqual(Paint()) && Equals(before, Stamp()), "repainting ruler goals changed simulation state");
            comp.preparedForRemoval = true;
            actorCard = Card(Paint(), state.faction);
            Expect(actorCard.Contains(ruler) && actorCard.Contains(News(headline))
                && !actorCard.Any(row => row.Contains(abandoned.text)) && !actorCard.Contains(Succession(succession)),
                "preparing for removal hid the existing card or left ruler history visible");
            comp.preparedForRemoval = prepared;
            state.rulerThingId = -1;
            rows = Paint();
            Expect(rows.Contains(Former(abandoned)) && !rows.Contains(ruler)
                && rows.Contains($"{state.faction.LeaderTitle.CapitalizeFirst()}: {state.faction.leader.Name.ToStringFull}"),
                "the live ruler inherited a predecessor's aim or lost the recorded outcome");
            log.RollbackAfter(4);
            Expect(Card(Paint(), state.faction).Contains(Former(achieved)), "pruning did not expose the retained outcome");
            log.RollbackAfter(2);
            actorCard = Card(Paint(), state.faction);
            Expect(actorCard.Contains(Succession(succession)) && actorCard.Count(row => row.Contains(succession.text)) == 1
                && !actorCard.Any(row => row.StartsWith("Last recorded ruler goal") || row.StartsWith("Last recorded goal")),
                "pruning the last outcome did not leave a single dated succession with its duplicate headline suppressed");
            comp.chronicle = new ChronicleLog { Revision = log.Revision };
            comp.chronicle.entries.Add(achieved);
            rows = Paint();
            Expect(rows.Count(row => row.Contains(achieved.text)) == 1 && rows.Contains(Former(achieved))
                && !rows.Contains(Succession(succession)) && Card(rows, other).Contains(FactionNews.Quiet),
                "replacement log kept stale history or repeated the general report");
            comp.chronicle = new ChronicleLog();
            comp.chronicle.entries.Add(abandoned);
            rows = Paint();
            actorCard = Card(rows, state.faction);
            Expect(actorCard.Contains(Former(abandoned)) && !actorCard.Contains(FactionNews.Quiet)
                && Card(rows, other).Contains(FactionNews.Quiet), "an abandonment-only card painted empty news or hid its outcome");
            comp.chronicle = new ChronicleLog();
            comp.chronicle.entries.AddRange(new[] { Entry(1, 10, "LW_LeaderChanged", succession.text, actor), abandoned });
            actorCard = Card(Paint(), state.faction);
            Expect(actorCard.All(row => !row.StartsWith("Last recorded succession")),
                "a succession predating the retained outcome appeared in its history");
            // The present aim and the news that it was given up never stand on one card.
            (state.rulerThingId, state.goal, state.goalTargetId) = (state.faction.leader.thingIDNumber, RulerGoalKind.Expand, -1);
            comp.chronicle = new ChronicleLog();
            var dropped = Entry(1, 10, "LW_RulerGoalAbandoned", "Old Ruler has given up trying to found new towns.", actor);
            comp.chronicle.entries.Add(dropped);
            actorCard = Card(Paint(), state.faction);
            Expect(actorCard.Contains(Rulers.Line(comp, state)) && !actorCard.Any(row => row.Contains(dropped.text)),
                "a card says the ruler wants what it says they gave up");
            state.goal = RulerGoalKind.Prosper;
            Expect(Card(Paint(), state.faction).Contains(History(dropped)), "another aim hides what the ruler gave up");
            // A successor who wants the same is another ruler: the predecessor's outcome stays, and is not told as the successor's.
            state.goal = RulerGoalKind.Expand;
            var heir = Entry(2, 10, "LW_LeaderChanged", "A successor took office.", actor);
            comp.chronicle.entries.Add(heir);
            comp.chronicle.Revision++;
            actorCard = Card(Paint(), state.faction);
            Expect(actorCard.Contains(Former(dropped)) && actorCard.Contains(Succession(heir)) && actorCard.Contains(Rulers.Line(comp, state))
                && !actorCard.Contains(History(dropped)), "a successor's same aim hides what the former ruler gave up, or takes it for the successor's");
        }
        finally
        {
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            (comp.chronicle, state.rulerThingId, state.goal, state.goalTargetId, comp.preparedForRemoval) = (original, rulerId, goal, goalTarget, prepared);
            window.SelectPage(2);
            observer.Unpatch(labels, HarmonyPatchType.Postfix, observer.Id);
            NewsLabels.Clear();
        }
    }

    private static readonly List<(Rect rect, string text, float needs)> DrawnLines = new();

    private static void RecordLine(Rect rect, string label)
    {
        if (Event.current?.type == EventType.Repaint && Text.Font == GameFont.Tiny) DrawnLines.Add((rect, label, Text.CalcHeight(label, rect.width)));
    }

    /// <summary>A ruler's name, temperament and goal that take more than two lines: the line has the room, and nothing of the card lies over it.</summary>
    private static void CheckRulerRoom()
    {
        var comp = TraceContext.Live;
        var state = comp.factionStates.First(s => FactionNews.IsLive(comp, s.faction) && s.faction.leader?.Name != null && s.rulerTraits.Count > 0);
        Pawn leader = state.faction.leader;
        var (name, rulerId) = (leader.Name, state.rulerThingId);
        var window = (MainTabWindow_Chronicle)DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle").TabWindow;
        var labels = AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) });
        var observer = new Harmony("urekd.livingworld.test.rulerroom");
        observer.Patch(labels, postfix: new HarmonyMethod(typeof(DiplomacyChecks), nameof(RecordLine)));
        try
        {
            state.rulerThingId = leader.thingIDNumber;
            window.SelectPage(2);
            foreach (bool longer in new[] { false, true })
            {
                if (longer) leader.Name = new NameTriple("Maximiliana Konstantina", "Wilhelmina the Far-travelled", "Featherstonehaugh of the Outer Marches");
                string ruler = Rulers.Line(comp, state);
                DrawnLines.Clear();
                NewsGui(window);
                int at = DrawnLines.FindIndex(l => l.text == ruler);
                Expect(at >= 0, $"the card does not show '{ruler}'");
                if (at < 0) continue;
                var (rect, _, needs) = DrawnLines[at];
                float two;
                GameFont font = Text.Font;
                Text.Font = GameFont.Tiny;
                try { two = Text.CalcHeight("A\nA", rect.width); }
                finally { Text.Font = font; }
                if (longer) Expect(needs > two, $"precondition: {needs:F0} high, the line is not longer than two");
                Expect(rect.height >= needs, $"'{ruler}' needs {needs:F0} and has {rect.height:F0}");
                // The faith and the peoples of the card stand under it, as close as under two lines.
                var under = DrawnLines.Skip(at + 1).TakeWhile(l => l.rect.x >= rect.x).Where(l => l.rect.x == rect.x && l.rect.y > rect.y).ToList();
                Expect(under.All(l => l.rect.y >= rect.y + 34f + needs - two), $"a line of the card lies over the goal: {string.Join(", ", under.Select(l => $"{l.text} at {l.rect.y - rect.y:F0}"))}, the goal needs {needs:F0}");
            }
        }
        finally
        {
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            (leader.Name, state.rulerThingId) = (name, rulerId);
            observer.Unpatch(labels, HarmonyPatchType.Postfix, observer.Id);
            DrawnLines.Clear();
        }
    }

    /// <summary>What the chronicle tells of former goals, in whatever words, changes no choice and no draw, in play or in history.</summary>
    private static void CheckGoalChoice()
    {
        const int Draws = 300;
        var comp = TraceContext.Live;
        var state = comp.factionStates.First(s => FactionNews.IsLive(comp, s.faction) && s.faction.leader?.Name != null);
        var (original, goal, since, progress, target, claims) =
            (comp.chronicle, state.goal, state.goalSince, state.goalProgress, state.goalTargetId, Claims.StatGoals);
        var clock = SimClock.Save();
        (RulerGoalKind goal, int target, ulong rand)[] Choose() => Enumerable.Range(0, Draws).Select(seed =>
        {
            state.goal = RulerGoalKind.Hold;
            Rand.PushState(seed);
            try
            {
                Rulers.ChooseGoal(comp, state);
                return (state.goal, state.goalTargetId, Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>());
            }
            finally { Rand.PopState(); }
        }).ToArray();
        void Told(ChronicleEventDef def, RulerGoalKind kind, int targetId, string words = null)
        {
            (state.goal, state.goalTargetId) = (kind, targetId);
            comp.chronicle = new ChronicleLog();
            comp.chronicle.entries.Add(new ChronicleEntry { id = 1, ticksAbs = SimClock.TicksAbs, defName = def.defName, factionA = state.faction.loadID,
                factionB = targetId, text = words ?? def.text.Formatted("Mara".Named("NAME"), state.faction.LeaderTitle.Named("TITLE"),
                    state.faction.Name.Named("FACTION"), Rulers.GoalLabel(comp, state).Named("GOAL")).Resolve() });
        }
        try
        {
            comp.chronicle = new ChronicleLog();
            var free = Choose();
            var kinds = free.Where(x => x.goal != RulerGoalKind.Hold).Select(x => (x.goal, x.target)).Distinct().ToArray();
            Expect(kinds.Length >= 2, $"{Draws} draws gave only {kinds.Length} goals beside holding");
            foreach (var (kind, targetId) in kinds)
            {
                Told(LWChronicleDefOf.LW_RulerGoalAbandoned, kind, targetId);
                Expect(Choose().SequenceEqual(free), $"{kind}: a goal given up changed the choice");
                SimClock.Restore(new SimClock.State(true, clock.Offset));
                try { Expect(Choose().SequenceEqual(free), $"{kind}: a goal given up changed a choice in history"); }
                finally { SimClock.Restore(clock); }
                Told(LWChronicleDefOf.LW_RulerGoalAbandoned, kind, targetId, "The words of another translation.");
                Expect(Choose().SequenceEqual(free), $"{kind}: the words of the chronicle changed the choice");
                Told(LWChronicleDefOf.LW_RulerGoalDone, kind, targetId);
                Expect(Choose().SequenceEqual(free), $"{kind}: a goal reached changed the choice");
            }
        }
        finally
        {
            (comp.chronicle, state.goal, state.goalSince, state.goalProgress, state.goalTargetId, Claims.StatGoals) =
                (original, goal, since, progress, target, claims);
        }
    }

    /// <summary>The daily check gives up every goal the ruler could have: the next is never the same one, and any other draw stays as it was.
    /// (The check above covers a successor: they choose from Hold.)</summary>
    private static void CheckGoalGivenUp()
    {
        const int Draws = 150;
        var comp = TraceContext.Live;
        var state = comp.factionStates.First(s => FactionNews.IsLive(comp, s.faction) && s.faction.leader?.Name != null);
        var (original, goal, since, progress, target, claims, weariness) =
            (comp.chronicle, state.goal, state.goalSince, state.goalProgress, state.goalTargetId, Claims.StatGoals, state.warWeariness);
        (RulerGoalKind goal, int target) Seeded(int seed, RulerGoalKind kind, int targetId, System.Action choose)
        {
            (state.goal, state.goalTargetId, state.goalProgress) = (kind, targetId, 0);
            state.goalSince = SimClock.Now - GenDate.TicksPerYear * Rulers.GoalYears - 1;
            Rand.PushState(seed);
            try { choose(); }
            finally { Rand.PopState(); }
            return (state.goal, state.goalTargetId);
        }
        void Choose() => Rulers.ChooseGoal(comp, state);
        try
        {
            var kinds = Enumerable.Range(0, 300).Select(seed => Seeded(seed, RulerGoalKind.Hold, -1, Choose))
                .Where(x => x.goal != RulerGoalKind.Hold && x.target != Faction.OfPlayer.loadID).Distinct().ToArray();
            int givenUp = 0, again = 0, other = 0, checkedKinds = 0;
            foreach (var (kind, targetId) in kinds)
            {
                int before = givenUp;
                for (int seed = 0; seed < Draws; seed++)
                {
                    var plain = Seeded(seed, kind, targetId, Choose);
                    comp.chronicle = new ChronicleLog();
                    var next = Seeded(seed, kind, targetId, () => Rulers.DailyCheck(comp, state));
                    if (comp.chronicle.entries.FirstOrDefault()?.defName != "LW_RulerGoalAbandoned") continue; // reached, not given up
                    givenUp++;
                    if (next == (kind, targetId)) again++;
                    if (plain != (kind, targetId) && next != plain) other++;
                }
                if (givenUp > before) checkedKinds++;
            }
            Log.Message($"[LivingWorld:test] ruler goals: {checkedKinds} of {kinds.Length} goals given up {givenUp} times, taken up again {again}, other choices changed {other}");
            Expect(checkedKinds >= 2, $"only {checkedKinds} goals could be given up");
            Expect(again == 0, $"{again} of {givenUp} rulers took up the goal they had just given up");
            Expect(other == 0, $"{other} choices of another goal changed");
        }
        finally
        {
            (comp.chronicle, state.goal, state.goalSince, state.goalProgress, state.goalTargetId, Claims.StatGoals, state.warWeariness) =
                (original, goal, since, progress, target, claims, weariness);
        }
    }
}
