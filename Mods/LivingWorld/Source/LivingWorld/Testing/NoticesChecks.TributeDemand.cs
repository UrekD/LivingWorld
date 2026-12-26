using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static partial class NoticesChecks
{
    [HarmonyPatch(typeof(NoticesChecks), nameof(Register))]
    private static class TributeDemandChecks
    {
        private static void Postfix()
        {
            if (AutoTest.Plan != "notices") return;
            string[] problems = { "notices tribute: the midpoint reload did not run the checks" };
            AutoTest.AfterReload.Add(() => problems = CheckTributeDemand());
            AutoTest.Checks.Add(() => problems);
        }
    }

    internal static Settlement TributeFixtureTown() => Find.WorldObjects.Settlements.FirstOrDefault(t =>
        t.Faction is { defeated: false } f && FactionState.IsSimulated(f) && f.HostileTo(Faction.OfPlayer));

    internal static Action SnapshotTributePresentation()
    {
        var stack = Find.LetterStack;
        var letters = stack.LettersListForReading;
        var originalLetters = letters.ToArray();
        var archive = Find.Archive.ArchivablesListForReading;
        var archived = archive.ToArray();
        var ids = Find.UniqueIDsManager;
        var nextLetterId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextLetterID");
        var mouseover = AccessTools.FieldRefAccess<LetterStack, int>("mouseoverLetterIndex");
        var ticks = Find.TickManager;
        var prePause = AccessTools.FieldRefAccess<TickManager, TimeSpeed>("prePauseTimeSpeed");
        var old = (nextLetterId(ids), mouseover(stack), ticks.CurTimeSpeed, prePause(ticks));
        return () =>
        {
            letters.Clear();
            letters.AddRange(originalLetters);
            archive.Clear();
            archive.AddRange(archived);
            (nextLetterId(ids), mouseover(stack), ticks.CurTimeSpeed, prePause(ticks)) = old;
        };
    }

    private static string[] CheckTributeDemand()
    {
        var problems = new List<string>();
        void Expect(bool ok, string what) { if (!ok) problems.Add("notices tribute: " + what); }
        using var random = Rand.Block(0);
        var comp = LivingWorldComponent.Instance;
        var town = TributeFixtureTown();
        if (town == null)
        {
            Log.Warning("[LivingWorld:test] notices tribute SKIP: no simulated hostile town");
            return Array.Empty<string>();
        }
        var home = Neighbourhood.Home;
        if (home == null)
        {
            Log.Warning("[LivingWorld:test] notices tribute SKIP: no surface home");
            return Array.Empty<string>();
        }
        bool canQueueReprisal = IncidentWorkers.Read(IncidentDefOf.RaidEnemy) != null;
        if (!canQueueReprisal)
            Log.Warning("[LivingWorld:test] notices tribute reprisal queue SKIP: RaidEnemy worker unavailable");

        var f = town.Faction;
        var ticks = Find.TickManager;
        var story = home.StoryState;
        var lastThreat = AccessTools.FieldRefAccess<StoryState, int>("lastThreatBigTick");
        ref var queue = ref AccessTools.FieldRefAccess<IncidentQueue, List<QueuedIncident>>("queuedIncidents")(Find.Storyteller.incidentQueue);
        var old = (tick: ticks.TicksGame, threat: lastThreat(story), home.wealthWatcher, comp.revenge, queue);
        var restoreLetters = SnapshotTributePresentation();
        const int day = GenDate.TicksPerDay;
        const string truce = "Pay, and they send no raids of their own for 15 days.";
        try
        {
            comp.revenge = new List<PendingRevenge>();
            queue = new List<QueuedIncident>();
            home.wealthWatcher = new WealthWatcher(home); // Reprisal points read wealth at the simulated future ticks.
            lastThreat(story) = old.tick - 8 * day;
            var timed = Demands.SendTributeDemand(f, town, 200, timed: true);
            string text = timed.Text.Resolve().StripTags();
            Log.Message("[LivingWorld:test] notices tribute receipt: " + text.Replace('\n', ' '));
            Expect(Lead(text) == TimedDemand(town, f), "the issuer, amount, messenger town and deadline must lead the timed letter");
            Expect(text.Contains(truce), "timed receipt must say what paying brings");
            Expect(text.EndsWith("Refuse, or give no answer, and they may raid you, 5 days after that at the earliest.", StringComparison.Ordinal), "missing silence rule or conditional five-day floor");
            var choices = timed.Choices.ToArray();
            Expect(timed.def == LWLetterDefOf.LW_TributeDemand && timed.relatedFaction == f && timed.lookTargets?.PrimaryTarget.WorldObject == town
                && timed.disappearAtTick == old.tick + 5 * day && choices.Length > 0
                && AccessTools.FieldRefAccess<DiaOption, string>("text")(choices[0]) == "Pay 200 silver",
                "timed receipt lost its def, faction, target, timeout or pay amount");

            Expect(choices.Length > 1 && choices[1].action != null, "timed receipt lost its refusal action");
            if (choices.Length > 1 && choices[1].action is Action refuse)
            {
                using (Rand.Block(7)) refuse();
                CheckTributeReprisal(comp, f, town, queue, old.tick, canQueueReprisal, Expect);
                comp.revenge.Clear();
                queue.Clear();
                ticks.DebugSetTicksGame(old.tick);
            }

            var untimed = Demands.ForceTribute(f, town, 300);
            text = untimed.Text.Resolve().StripTags();
            Expect(!untimed.TimeoutActive && !untimed.CanDismissWithRightClick && untimed.lookTargets == null && untimed.relatedFaction == null
                && Lead(text) == $"{f.Name} demand 300 silver. Their messenger came from {town.Label}.".CapitalizeFirst() && !text.Contains("no answer")
                && text.EndsWith("Refuse, and they may raid you, 5 days after that at the earliest.", StringComparison.Ordinal), "forced letter advertised a deadline or changed native metadata");
            Expect(text.Contains(truce), "forced receipt must say what paying brings");

            var expiring = Demands.SendTributeDemand(f, town, 200, timed: true);
            Find.LetterStack.LettersListForReading.RemoveAll(l => l != expiring);
            ticks.DebugSetTicksGame(expiring.disappearAtTick - 1);
            Find.LetterStack.LetterStackUpdate();
            Expect(!expiring.ArchivedOnly && !expiring.answered && comp.revenge.Count == 0, "the timed letter expired early");
            int goodwill = f.PlayerGoodwill;
            ticks.DebugSetTicksGame(expiring.disappearAtTick);
            using (Rand.Block(7)) Find.LetterStack.LetterStackUpdate();
            Expect(expiring.ArchivedOnly && expiring.answered, "stack update did not expire the unanswered letter");
            Expect(f.PlayerGoodwill == goodwill, $"silence cost goodwill the letter does not announce: {goodwill} -> {f.PlayerGoodwill}");
            CheckTributeReprisal(comp, f, town, queue, expiring.disappearAtTick, canQueueReprisal, Expect);
            comp.revenge.Clear();
            queue.Clear();
            ticks.DebugSetTicksGame(old.tick);
            CheckStaleTributeDemand(town, comp, Expect);
        }
        finally
        {
            ticks.DebugSetTicksGame(old.tick);
            (lastThreat(story), home.wealthWatcher, comp.revenge, queue) = (old.threat, old.wealthWatcher, old.revenge, old.queue);
            restoreLetters();
        }
        Log.Message($"[LivingWorld:test] notices tribute: {problems.Count} problems after midpoint reload");
        return problems.ToArray();
    }

    private static string TimedDemand(Settlement town, Faction f) =>
        $"{f.Name} demand 200 silver. Their messenger from {town.Label} waits 5 days for your answer.".CapitalizeFirst();

    private static void CheckStaleTributeDemand(Settlement town, LivingWorldComponent comp, Action<bool, string> expect)
    {
        var issuer = town.Faction;
        int originId = town.ID;
        var demand = Demands.SendTributeDemand(issuer, town, 200, timed: true);
        bool defeated = issuer.defeated;
        try
        {
            town.SetFaction(Faction.OfPlayer);
            issuer.defeated = true; // Model the loss of the last town without running faction-wide conquest effects.
            expect(!demand.ArchivedOnly && !demand.answered && demand.homeId == originId
                && demand.faction == issuer && demand.lookTargets?.PrimaryTarget.WorldObject == town,
                "a pending demand lost its recorded origin or issuer after the town changed hands");
            expect(Lead(demand.Text.Resolve().StripTags()) == TimedDemand(town, issuer),
                "a stale demand must still name its issuer and messenger town after the issuer loses its town");
            demand.Refuse();
            expect(demand.answered && comp.revenge.Count == 0, "a defeated issuer scheduled a reprisal");
        }
        finally
        {
            town.SetFaction(issuer);
            issuer.defeated = defeated;
        }
    }

    private static void CheckTributeReprisal(LivingWorldComponent comp, Faction f, Settlement town, List<QueuedIncident> queue,
        int refusedAt, bool canQueueReprisal, Action<bool, string> expect)
    {
        int pendingCount = comp.revenge.Count;
        expect(pendingCount == 1, $"expected one pending reprisal after refusal or expiry, found {pendingCount}");
        if (pendingCount != 1) return;
        var pending = comp.revenge[0];
        int delay;
        using (Rand.Block(7)) delay = (int)(GenDate.TicksPerDay * Rand.Range(5f, 12f));
        expect(pending.factionId == f.loadID && pending.homeId == town.ID && pending.fireTicks == refusedAt + delay,
            "the original delay must start at refusal or expiry");
        if (!canQueueReprisal) return;
        Find.TickManager.DebugSetTicksGame(pending.fireTicks - 1);
        Revenge.DailyCheck(comp);
        expect(queue.Count == 0 && !pending.queued, "reprisal queued before its scheduled threshold");
        Find.TickManager.DebugSetTicksGame(pending.fireTicks);
        Revenge.DailyCheck(comp);
        expect(pending.queued && queue.Count == 1 && queue[0].FireTick == refusedAt + delay + 10
            && queue[0].FiringIncident.parms.questTag == Revenge.QuestTag, "reprisal did not queue with its original ten-tick delay");
    }
}
