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
        new[] { Run("Factions keeps the acting ruler's dated outcome", CheckRulerGoals, "ruler-goals") }.Where(result => result != null));

    private static void CheckRulerGoals()
    {
        var comp = TraceContext.Live;
        var state = comp.factionStates.First(s => FactionNews.IsLive(comp, s.faction)
            && s.faction.leader?.Name != null && s.rulerTraits.Count > 0);
        int actor = state.faction.loadID;
        var factions = comp.factionStates.Where(s => FactionNews.IsLive(comp, s.faction)).Select(s => s.faction).ToArray();
        var other = factions.First(f => f != state.faction);
        var headings = factions.Select(f => f.Name).ToHashSet();
        var (original, rulerId, goal, prepared) = (comp.chronicle, state.rulerThingId, state.goal, comp.preparedForRemoval);
        var window = (MainTabWindow_Chronicle)DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle").TabWindow;
        var labels = AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) });
        var observer = new Harmony("urekd.livingworld.test.rulergoals");
        ChronicleEntry Entry(int id, int tick, string kind, string body, int a, int b = -1) =>
            new() { id = id, ticksAbs = SimClock.TicksAbs - GenDate.TicksPerDay + tick, defName = kind, text = body, factionA = a, factionB = b };
        string History(ChronicleEntry entry) => $"Last recorded ruler goal · {entry.DateString}\n{entry.text}";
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
            Expect(actorCard.Contains(History(abandoned)) && actorCard.Contains(ruler) && Card(rows, other).Contains(History(rival))
                && rows.Count(row => row.StartsWith("Last recorded ruler goal")) == 2
                && actorCard.Contains(Succession(succession)) && actorCard.Contains(News(headline)),
                "Factions did not paint both acting rulers' dated outcomes, the current aim and a separate dated succession beside later news");
            Expect(rows.SequenceEqual(Paint()) && Equals(before, Stamp()), "repainting ruler goals changed simulation state");
            comp.preparedForRemoval = true;
            actorCard = Card(Paint(), state.faction);
            Expect(actorCard.Contains(ruler) && actorCard.Contains(News(headline))
                && !actorCard.Contains(History(abandoned)) && !actorCard.Contains(Succession(succession)),
                "preparing for removal hid the existing card or left ruler history visible");
            comp.preparedForRemoval = prepared;
            state.rulerThingId = -1;
            rows = Paint();
            Expect(rows.Contains(History(abandoned)) && !rows.Contains(ruler)
                && rows.Contains($"{state.faction.LeaderTitle.CapitalizeFirst()}: {state.faction.leader.Name.ToStringFull}"),
                "the live ruler inherited a predecessor's aim or lost the recorded outcome");
            log.RollbackAfter(4);
            Expect(Card(Paint(), state.faction).Contains(History(achieved)), "pruning did not expose the retained outcome");
            log.RollbackAfter(2);
            actorCard = Card(Paint(), state.faction);
            Expect(actorCard.Contains(Succession(succession)) && actorCard.Count(row => row.Contains(succession.text)) == 1
                && !actorCard.Any(row => row.StartsWith("Last recorded ruler goal")),
                "pruning the last outcome did not leave a single dated succession with its duplicate headline suppressed");
            comp.chronicle = new ChronicleLog { Revision = log.Revision };
            comp.chronicle.entries.Add(achieved);
            rows = Paint();
            Expect(rows.Count(row => row.Contains(achieved.text)) == 1 && rows.Contains(History(achieved))
                && !rows.Contains(Succession(succession)) && Card(rows, other).Contains(FactionNews.Quiet),
                "replacement log kept stale history or repeated the general report");
            comp.chronicle = new ChronicleLog();
            comp.chronicle.entries.Add(abandoned);
            rows = Paint();
            actorCard = Card(rows, state.faction);
            Expect(actorCard.Contains(History(abandoned)) && !actorCard.Contains(FactionNews.Quiet)
                && Card(rows, other).Contains(FactionNews.Quiet), "an abandonment-only card painted empty news or hid its outcome");
            comp.chronicle = new ChronicleLog();
            comp.chronicle.entries.AddRange(new[] { Entry(1, 10, "LW_LeaderChanged", succession.text, actor), abandoned });
            actorCard = Card(Paint(), state.faction);
            Expect(actorCard.All(row => !row.StartsWith("Last recorded succession")),
                "a succession predating the retained outcome appeared in its history");
        }
        finally
        {
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            (comp.chronicle, state.rulerThingId, state.goal, comp.preparedForRemoval) = (original, rulerId, goal, prepared);
            window.SelectPage(2);
            observer.Unpatch(labels, HarmonyPatchType.Postfix, observer.Id);
            NewsLabels.Clear();
        }
    }
}
