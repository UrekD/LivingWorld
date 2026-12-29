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
    /// <summary>Plan "bridge": what the colony does comes back to it. A raid's end is told at its town, and travellers who pass by come from one.</summary>
    internal static class AnswerChecks
    {
        private static readonly List<string> problems = new();

        internal static void Register()
        {
            if (AutoTest.Plan != "bridge") return;
            AutoTest.Checks.Add(() =>
            {
                Case("raid cost", RaidCost);
                Case("travellers", Travellers);
                Log.Message($"[LivingWorld:test] answers: {problems.Count} problems");
                return problems;
            });
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add("answers: " + message);
        }

        private static void Case(string name, Action<LivingWorldComponent, Map> body)
        {
            try { body(LivingWorldComponent.Instance, Neighbourhood.Home ?? throw new InvalidOperationException("no colony map")); }
            catch (Exception e) { problems.Add($"answers {name}: {e}"); }
        }

        private static List<string> Messages(Action run)
        {
            Verse.Messages.Clear(); // the game takes no message whose words still stand on the screen
            var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            run();
            return Find.Archive.ArchivablesListForReading.Where(a => !before.Contains(a)).OfType<Message>().Select(m => m.text).ToList();
        }

        private static List<Pawn> Spawn(Faction f, int count, Map map)
        {
            var pawns = new List<Pawn>();
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            for (int i = 0; i < count; i++)
            {
                Pawn p = TestPeople.New(kind, f);
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 12), map);
                pawns.Add(p);
            }
            return pawns;
        }

        // ---- the end of a raid ----

        /// <summary>A raid of two groups: nothing is told while one still stands, then one message has the loss of both, the garrison that is left, and the days
        /// a trial of the town's own daily step takes. A raid that did not march has no town to tell of.</summary>
        private static void RaidCost(LivingWorldComponent comp, Map map)
        {
            int Recovery(float early, float late) => SettlementEconomy.DaysWeaker(200f, 400f, 20f, 100f,
                new List<(int, float)> { (5 * GenDate.TicksPerDay, late), (GenDate.TicksPerDay, early) });
            Expect(Recovery(180f, 20f) == 1, "the town waited for a late group after reaching full strength");
            Expect(Recovery(20f, 180f) == 5, "the town counted a late group before it got home");
            Expect(Recovery(140f, 60f) == 3, "the town missed regrowth between returning groups");

            using WarbandChecks.HostileTown fixture = WarbandChecks.HostileTown.Take("raid cost", comp, reachable: true);
            if (fixture == null)
            {
                Expect(false, "SKIP no town to raid from");
                return;
            }
            CompSettlementLife life = fixture.life;
            Settlement town = life.Settlement;
            Faction f = town.Faction;
            BridgeChecks.Isolation isolation = BridgeChecks.Isolation.Take(map, new[] { f });
            int returns = Bridge.StatReturns, band = comp.NextId();
            var before = new HashSet<WorldParty>(WorldParty.All);
            Lord Group(int partyId, out IncidentContext ctx, int count = 3)
            {
                Lord lord = Interception.MakeEncounterLord(f, map, Spawn(f, count, map), new IncidentContext
                {
                    kind = ContextKind.Raid, originId = town.ID, originName = town.Label, factionId = f.loadID, partyId = partyId, points = 150f,
                    strengthPaid = partyId < 0 ? 0f : 150f, raidShareAssigned = partyId >= 0, createdTicks = Find.TickManager.TicksGame, mapLabel = map.Parent.Label,
                });
                ctx = Bridge.ContextOf(lord) ?? throw new InvalidOperationException("the raiders have no context");
                return lord;
            }
            bool AboutTown(string text) => text.Contains(town.Label) && text.Contains("garrison");
            string noEstimate = "LW_RaidCost_NoWeaker".Translate(town.Label.Named("ORIGIN"), 12.Named("LOST"), 25.Named("NOW")).Resolve();
            Expect(noEstimate.Contains("12 of its garrison strength") && noEstimate.Contains("25") && !noEstimate.Contains("as many"), "a raid without a recovery estimate: " + noEstimate);
            string estimate = "LW_RaidCost".Translate(town.Label.Named("ORIGIN"), 12.Named("LOST"), 25.Named("NOW"), "2 days".Named("TIME")).Resolve();
            Expect(estimate.StartsWith(noEstimate), $"two wordings for the cost of a raid: {noEstimate} / {estimate}");
            void Fall(Lord lord)
            {
                foreach (Pawn p in lord.ownedPawns.ToList()) p.Destroy();
                if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
            try
            {
                life.garrison = 0f; // all who could march did
                Lord first = Group(band, out _), second = Group(band, out IncidentContext last);
                List<string> told = Messages(() => Fall(first));
                Expect(!told.Any(AboutTown), "the raid was called over while a group of it stood: " + string.Join(" | ", told));
                told = Messages(() =>
                {
                    second.ownedPawns[0].Destroy();
                    foreach (Pawn p in second.ownedPawns.ToList()) p.ExitMap(false, Rot4.Invalid);
                    if (map.lordManager.lords.Contains(second)) map.lordManager.RemoveLord(second);
                }).Where(AboutTown).ToList();
                float home = MilitaryAid.ReturnStrength(last);
                Expect(home > 1f && home < 149f, $"{home:F0} of 150 went home: the case proves nothing");
                WorldParty walking = WorldParty.All.FirstOrDefault(p => !before.Contains(p) && p.originId == town.ID && p.phase == PartyPhase.Returning);
                string expected = "LW_RaidCost".Translate(town.Label.Named("ORIGIN"), Mathf.RoundToInt(300f - home).Named("LOST"), 0.Named("NOW"), "|".Named("TIME")).Resolve();
                string[] parts = expected.Split('|');
                if (told.Count != 1 || parts.Length != 2 || !told[0].StartsWith(parts[0]) || !told[0].EndsWith(parts[1]))
                    Expect(false, $"want once \"{expected}\", got {told.Count}: " + string.Join(" | ", told));
                else
                {
                    string time = told[0].Substring(parts[0].Length, told[0].Length - parts[0].Length - parts[1].Length);
                    int days = DaysOfTrial(comp, life, home, walking?.TicksToArrive() ?? 0);
                    // The trial's people grow and starve from day to day, which can move its goal by a day.
                    Expect(Enumerable.Range(days - 1, 3).Any(d => Period(d).StripTags() == time.StripTags()), $"the town is said to be weaker for {time}, a trial of its days gives {days}");
                }

                life.garrison = 500f;
                Lord unknown = Group(-1, out _);
                told = Messages(() => Fall(unknown));
                Expect(life.garrison < 499f, "the raid that did not march cost its town nothing: the case proves nothing");
                Expect(!told.Any(AboutTown), "a raid of unknown origin was told of at a town: " + string.Join(" | ", told));

                string Ended() => comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_RaidEnded)?.text?.StripTags() ?? "";
                Fall(Group(comp.NextId(), out _, 1));
                Expect(Ended().Contains("A warrior of ") && Ended().EndsWith(" and did not come back."), "one raider who fell: " + Ended());
                Lord alone = Group(comp.NextId(), out _, 1);
                foreach (Pawn p in alone.ownedPawns.ToList()) p.ExitMap(false, Rot4.Invalid);
                if (map.lordManager.lords.Contains(alone)) map.lordManager.RemoveLord(alone);
                Expect(Ended().Contains("A warrior of ") && Ended().EndsWith(" and got away."), "one raider who left: " + Ended());
                Fall(Group(comp.NextId(), out _));
                Expect(Ended().StartsWith("3 warriors of "), "three raiders who fell: " + Ended());
            }
            finally
            {
                foreach (Lord lord in map.lordManager.lords.Where(l => l.faction == f && Bridge.ContextOf(l) is { kind: ContextKind.Raid }).ToList()) Fall(lord);
                foreach (WorldParty p in WorldParty.All.Where(p => !before.Contains(p)).ToList()) p.Disband();
                Bridge.StatReturns = returns;
                if (isolation.Restore() is { } touched) Expect(false, "the raid case left traces: " + touched);
            }
        }

        // ---- travellers passing by ----

        /// <summary>The game's travellers have a home town: the pane names it, they bring its news and the traveller known from there. They ask for nothing, send no
        /// group home and cost the town nothing. The town a guest group of the same people was sent from stays reserved for it, and a quest's people are left alone.</summary>
        private static void Travellers(LivingWorldComponent comp, Map map)
        {
            Settlement home = null;
            Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => FactionState.IsSimulated(x) && !x.defeated && !x.def.permanentEnemy && x.HasGoodwill
                && (home = Bridge.NearestSettlement(x, map.Tile))?.GetComponent<CompSettlementLife>()?.Active == true);
            if (f == null || !LivingWorldMod.Settings.figures)
            {
                Expect(false, "SKIP no people that can pass by, or the known people are off");
                return;
            }
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            var standing = new CommissionChecks.Standing(f);
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            List<Figure> parked = comp.figures.Where(x => x.role == FigureRole.Traveller && x.homeId == home.ID).ToList();
            var before = new HashSet<WorldParty>(WorldParty.All);
            var people = new List<Pawn>();
            bool always = VisitorPleas.TestAlways;
            Figure known = null;
            Quest quest = null;
            Lord Pass(List<Pawn> group)
            {
                people.AddRange(group);
                return LordMaker.MakeNewLord(f, new LordJob_TravelAndExit(CellFinder.RandomEdgeCell(map)), map, group);
            }
            var question = new IncidentParms { faction = f, target = map };
            try
            {
                standing.Force(FactionRelationKind.Neutral, 0);
                foreach (Figure x in parked) x.homeId = -1;
                Pawn friend = TestPeople.New(f.def.basicMemberKind ?? f.RandomPawnKind(), f);
                Find.WorldPawns.PassToWorld(friend);
                people.Add(friend);
                known = Figures.Register(friend, FigureRole.Traveller, home);
                known.visits = 1;
                const string news = "Answers test: the wells of the town ran dry.";
                comp.chronicle.Record(LWChronicleDefOf.LW_Famine, news, f, wo: home, silent: true);
                Bridge.PendingVisitOrigin.Add(question, new(map, new IncidentContext { originId = home.ID }));
                float garrison = life.garrison, fame = life.fame;

                List<Pawn> group = Spawn(f, 3, map);
                Pawn first = group[0];
                Lord lord = null;
                List<string> told = Messages(() => lord = Pass(group));
                IncidentContext ctx = Bridge.ContextOf(lord);
                Expect(ctx?.originId == home.ID && ctx.partyId < 0, $"travellers of {f.Name} come from {ctx?.originName ?? "nowhere"}, not from {home.Label}");
                if (ctx == null) return;
                string from = "LW_Inspect_From".Translate(home.Label, f.Name).Resolve(), pane = PawnInspect.ExtraLines(first);
                Expect(pane?.Contains(from) == true, $"the pane lacks \"{from}\": {pane}");
                // Since 0.12 a group tells its news in conversation (VisitorStories.TellNews), not in a message.
                Expect(!told.Any(t => t.Contains(news)), "the travellers announced the news of their town in a message: " + string.Join(" | ", told));
                Expect(friend.Spawned && lord.ownedPawns.Contains(friend) && group.Contains(friend) && known.visits == 2, "the traveller known from the town is not one of them");
                Expect(first.Spawned && group[0] == first, "the one the game's message shows was replaced");
                Expect(Bridge.PendingVisitOrigin.TryGetValue(question, out _), "they took the town that waits for a guest group");

                ctx.story = (byte)HomeStory.War;
                ctx.createdTicks -= GenDate.TicksPerHour * 4;
                VisitorPleas.TestAlways = true;
                int letters = Find.LetterStack.LettersListForReading.Count;
                VisitorPleas.TryPlea(comp, ctx, lord);
                Expect(Find.LetterStack.LettersListForReading.Count == letters, "people who only pass by asked the colony for something");

                foreach (Pawn p in lord.ownedPawns.ToList()) p.ExitMap(false, Rot4.Invalid);
                Expect(!comp.contexts.Contains(ctx), "they are gone and still counted as a group");
                Expect(!WorldParty.All.Any(p => !before.Contains(p) && p.originId == home.ID), "a group walks home although nobody set out for the colony");
                Expect(Mathf.Abs(life.garrison - garrison) <= 0.01f && Mathf.Abs(life.fame - fame) <= 0.01f, $"passing by moved the garrison {garrison:F1} to {life.garrison:F1}, the fame {fame:F2} to {life.fame:F2}");

                List<Pawn> sent = Spawn(f, 2, map);
                quest = new Quest { id = Find.UniqueIDsManager.GetNextQuestID(), appearanceTick = Find.TickManager.TicksGame };
                quest.AddPart(new QuestPart_ReservePawns { pawns = new List<Pawn> { sent[1] } });
                Find.QuestManager.Add(quest);
                Expect(Bridge.ContextOf(Pass(sent)) == null, "people a quest sends across the map were given a town");
            }
            finally
            {
                VisitorPleas.TestAlways = always;
                Bridge.PendingVisitOrigin.Remove(question);
                if (quest != null) Find.QuestManager.Remove(quest);
                foreach (Pawn p in people)
                    if (p.Spawned) p.Destroy();
                if (known != null) comp.figures.Remove(known);
                foreach (Figure x in parked) x.homeId = home.ID;
                Figures.ResetCache();
                comp.chronicle.Restore(chronicle);
                standing.Restore();
            }
        }

        private static string Period(int days) => (days * GenDate.TicksPerDay).ToStringTicksToPeriod(allowSeconds: false, canUseDecimals: false);

        private static int DaysOfTrial(LivingWorldComponent comp, CompSettlementLife life, float back, int backTicks)
        {
            FactionState fs = comp.StateFor(life.Settlement.Faction);
            bool atWar = comp.AtWar(fs), home = false;
            float full = Mathf.Min(SettlementEconomy.RegrowthTarget(life, fs, atWar), 300f);
            CompSettlementLife trial = life.Trial();
            for (int day = 0; ; day++)
            {
                if (!home && day * GenDate.TicksPerDay >= backTicks)
                {
                    trial.garrison += back;
                    home = true;
                }
                if (trial.garrison >= full - 0.5f || day > 200) return day;
                SettlementEconomy.DailyStep(trial, fs, LivingWorldMod.Settings.pace, atWar);
            }
        }
    }
}
