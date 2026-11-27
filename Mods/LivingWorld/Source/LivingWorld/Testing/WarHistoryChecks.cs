using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    internal static class WarHistoryChecks
    {
        private const string Cause = "Disputed passage through the northern pass";
        private static readonly List<string> problems = new();
        private static readonly Page_Wars page = new();
        private static int runs;

        internal static void Register()
        {
            if (AutoTest.Plan != "diplomacy") return;
            AutoTest.OnBegin.Insert(0, Check);
            AutoTest.AfterReload.Add(Check);
            AutoTest.Checks.Add(() => runs == 2 ? problems : problems.Append($"war history: expected a read at landing and after reload, ran {runs}"));
        }

        internal static (War previous, War current, War silent, ChronicleEntry peace) Fixture()
        {
            const int a = 11001, b = 11002, cause = 11010;
            var previous = new War { id = 11011, factionA = a, factionB = b, nameA = "Hill League", nameB = "River Compact",
                chronicleId = cause, startTicks = -2 * GenDate.TicksPerDay, endTicks = -GenDate.TicksPerDay, ended = true, cause = "Border raids" };
            var current = new War { id = 11025, factionA = b, factionB = a, nameA = previous.nameB, nameB = previous.nameA,
                chronicleId = cause, startTicks = previous.endTicks, cause = Cause, battles = 2 };
            var silent = new War { id = 11030, factionA = b, factionB = b + 1, nameA = previous.nameB, nameB = "Coastal Union",
                startTicks = previous.startTicks, endTicks = previous.endTicks + GenDate.TicksPerDay / 2, ended = true, cause = "Raids near the river" };
            var peace = new ChronicleEntry { id = 11013, factionA = b, factionB = a, defName = "LW_PeaceMade", causeId = cause,
                ticksAbs = SimClock.TicksAbs - SimClock.Now + previous.endTicks, text = "River Compact and Hill League made peace." };
            return (previous, current, silent, peace);
        }

        internal static Func<bool> CaptureReadState(LivingWorldComponent comp)
        {
            var rand = Traverse.Create(typeof(Rand));
            object Stamp() => (rand.Property("StateCompressed").GetValue<ulong>(),
                string.Join(",", rand.Field("stateStack").GetValue<Stack<ulong>>()), comp.IdHighWater,
                comp.chronicle, comp.chronicle?.Revision, comp.chronicle?.Count, comp.factionStates.Count, comp.wars, comp.wars.Count, comp.preparedForRemoval,
                Find.WorldSelector.SelectedTile);
            var objects = Find.WorldSelector.SelectedObjects.ToArray();
            var mapObjects = Find.Selector.SelectedObjectsListForReading.ToArray();
            var letters = Find.LetterStack.LettersListForReading.ToArray();
            var pending = comp.chronicle?.PendingDigest.ToArray();
            var candidates = comp.chronicle?.FollowCandidates.ToArray();
            var stamp = Stamp();
            return () => Equals(stamp, Stamp()) && objects.SequenceEqual(Find.WorldSelector.SelectedObjects)
                && mapObjects.SequenceEqual(Find.Selector.SelectedObjectsListForReading)
                && letters.SequenceEqual(Find.LetterStack.LettersListForReading)
                && (pending == null || pending.SequenceEqual(comp.chronicle.PendingDigest))
                && (candidates == null || candidates.SequenceEqual(comp.chronicle.FollowCandidates));
        }

        private static void Check()
        {
            var comp = TraceContext.Live;
            if (comp == null) return;
            int before = problems.Count;
            void Expect(bool ok, string message) { if (!ok) problems.Add("war history: " + message); }
            var saved = (comp.wars, comp.chronicle, Find.TickManager.CurTimeSpeed);
            var (previous, current, _, peace) = Fixture();
            long landingOffset = (long)SimClock.TicksAbs - SimClock.Now;
            Expect(landingOffset != 0, "prelanding case needs a nonzero absolute offset");
            string date = GenDate.DateFullStringAt(landingOffset + previous.endTicks, Vector2.zero);
            string expected = "LW_WarHistory_PreviousAccount".Translate(date, peace.text).Resolve();
            string fallback = "LW_WarHistory_PreviousDate".Translate(date).Resolve();
            ChronicleEntry Entry(int id, string text, int? pair = null, int? link = null, int delta = 0, string def = "LW_PeaceMade") =>
                new() { id = id, factionA = peace.factionA, factionB = pair ?? peace.factionB, causeId = link ?? peace.causeId,
                    ticksAbs = peace.ticksAbs + delta, defName = def, text = text };
            var earlier = Entry(11012, "Earlier account", def: "LW_WarEnded");
            var log = new ChronicleLog { entries = new() { earlier, peace, Entry(11014, "Other pair", pair: peace.factionA + 1),
                Entry(11015, "Unlinked peace", link: -1), Entry(11016, "Wrong tick", delta: -1), Entry(11017, " "),
                Entry(11018, "Unrelated event", def: "LW_WarDeclared"), Entry(11019, "Other cause", link: peace.causeId + 1),
                Entry(current.id, "At rematch ID"), Entry(current.id + 1, "After rematch ID") } };
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            try
            {
                comp.chronicle = log;
                comp.wars = new() { current, previous };
                // Put the prior conflict outside the recent list. These pairs cannot match the rematch.
                for (int i = 0; i < 15; i++)
                    comp.wars.Add(new War { id = 11030 + i, factionA = 12000 + i, factionB = 12100,
                        startTicks = -GenDate.TicksPerDay, endTicks = previous.endTicks + i + 1, ended = true });

                var unchanged = CaptureReadState(comp);
                for (int i = 0; i < 2; i++)
                {
                    Expect(page.EndingLine(current).text == expected, "rematch lost the peace for its exact pair, date, cause and ID interval");
                    Expect(Page_Wars.CauseText(current) == Cause, "rematch lost its saved cause");
                }
                Expect(unchanged(), "reads changed live state");

                // Put the lower-ID tie first and the higher-ID, earlier ending last.
                War Rival(int id, int endTicks) => new() { id = id, factionA = current.factionA, factionB = current.factionB,
                    startTicks = previous.startTicks, endTicks = endTicks, ended = true };
                comp.wars.Insert(0, Rival(previous.id - 1, previous.endTicks));
                comp.wars.Add(Rival(11020, previous.endTicks - 1));
                Expect(page.ReadEnding(current).war == previous, "competing same-pair closures ignored end tick or war ID order");
                comp.wars.RemoveAt(comp.wars.Count - 1);
                comp.wars.RemoveAt(0);

                comp.chronicle = new ChronicleLog { entries = new() { Entry(previous.id, "At war ID") } };
                Expect(page.EndingLine(current).text == fallback, "sole account at the war ID suppressed the date fallback");
                comp.chronicle = new ChronicleLog { entries = new() { earlier } };
                Expect(page.ReadEnding(current).account == earlier, "same-revision replacement did not show the WarEnded account");
                comp.chronicle.entries.Clear();
                comp.chronicle.Revision++;
                Expect(page.EndingLine(current).text == fallback, "pruned account did not yield saved-date fallback");
                previous.ended = false;
                Expect(page.EndingLine(current).text == null && Page_Wars.CauseText(current) == Cause, "quiet war showed history or lost its cause");
                previous.ended = true;
                Expect(page.EndingLine(current).text == fallback, "silent closure was missed at the same revision");
                previous.chronicleId = -1;
                comp.chronicle = log;
                Expect(page.EndingLine(current).text == fallback, "legacy closure without a linked cause lost its date");
                comp.wars.Remove(previous);
                Expect(page.EndingLine(current).text == null, "pruned war supplied a rematch interval");
                current.cause = " ";
                Expect(Page_Wars.CauseText(current) == "LW_WarCause_Unknown".Translate().Resolve().CapitalizeFirst(), "blank cause lost its label");
            }
            finally { (comp.wars, comp.chronicle, Find.TickManager.CurTimeSpeed) = saved; }
            runs++;
            Log.Message($"[LivingWorld:war-history] read {runs}: {(problems.Count == before ? "PASS" : "FAIL")} {string.Join(" | ", problems.Skip(before).Distinct())}");
        }
    }
}
