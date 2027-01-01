using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LivingWorld.Testing
{
    /// <summary>Plan "homeward" (specs/homeward.md): people the colony releases, ransoms, frees or banishes walk home as a party with the
    /// person in its stock; the town's part (garrison, faith, news, the figure, the Chronicle) is dated at the arrival; shut gates and a
    /// home that is gone; never refused by the limit of groups; the instant way where nobody can walk; across a save; custody after every
    /// case. Every case fails without Story/Homeward.cs: the pawn would be in the world's list the tick they leave.</summary>
    internal static partial class HomewardChecks
    {
        private static readonly List<string> problems = new();
        private static int cases;
        private static string running;
        /// <summary>The people of the case under way; the next case takes them out of the game.</summary>
        private static readonly List<Pawn> mine = new();
        private static int walkerId = -1, partyId = -1, knownId = -1, takenId = -1, ownerId = -1;
        private static bool reloaded;
        private static int leavingId, leavingTown, heldId, fallenId, paidSilver, paidGoodwill;
        private static string leavingLine;

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static Map Home => Neighbourhood.Home ?? throw new InvalidOperationException("no colony map");

        internal static void Register()
        {
            if (AutoTest.Plan != "homeward") return;
            AutoTest.OnBegin.Add(Begin);
            AutoTest.AfterReload.Add(mine.Clear); // these are people of the game that was left
            RegisterGates();
            AutoTest.BeforeSave.Add(() =>
            {
                Case("before the save", Stage, clear: false);
                Case("saved leaving the cell", StageLeaving, clear: false);
                Case("before the save, home taken on the way", StageKnown, clear: false);
            });
            AutoTest.AfterReload.Add(() =>
            {
                if (RecognitionRun) Case("remembered after ransom and peace", ReloadPaid);
                Case("reload", Reloaded);
                Case("reload, home taken on the way", ReloadedKnown);
                Case("reload leaving the cell", ReloadedLeaving);
            });
            RegisterRecognition();
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add($"homeward {running}: {message}");
        }

        private static void Case(string name, Action body, bool clear = true)
        {
            cases++;
            running = name;
            try { body(); }
            catch (Exception e) { problems.Add($"homeward {name}: {e.GetType().Name}: {e.Message}"); }
            foreach (Pawn p in mine) Custody(p);
            if (!clear) return;
            foreach (Pawn p in mine) Forget(p);
            Figures.ResetCache();
            mine.Clear();
        }

        /// <summary>Each person is in exactly one place: a map, a party's stock, or the world's list.</summary>
        private static void Custody(Pawn p)
        {
            if (p == null || p.Destroyed || p.Discarded) return;
            int places = (p.Spawned ? 1 : 0) + (p.holdingOwner?.Owner is WorldParty ? 1 : 0) + (Find.WorldPawns.Contains(p) ? 1 : 0);
            Expect(places == 1, $"pawn {p.thingIDNumber} is in {places} places: spawned {p.Spawned}, stock {p.holdingOwner?.Owner is WorldParty}, world {Find.WorldPawns.Contains(p)}");
        }

        /// <summary>Out of the game without a trace: the trip first (so the party's removal tells the town nothing), then the party, the records, the pawn.</summary>
        internal static void Forget(Pawn p)
        {
            if (Homeward.TripOf(p) is { } trip)
            {
                WorldParty party = Homeward.PartyOf(trip);
                Comp.lw_homeward.Remove(trip);
                if (party != null && !party.Destroyed) party.Disband();
            }
            Comp.figures.RemoveAll(f => f.pawn == p);
            Comp.roots.RemoveAll(r => r.pawn == p);
            Comp.prisoners.RemoveAll(r => r.pawn == p);
            if (p.Destroyed || p.Discarded) return;
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            else if (p.Spawned) p.Destroy();
            else if (p.holdingOwner != null) { p.holdingOwner.Remove(p); p.Destroy(); }
        }

        private static void Begin()
        {
            Case("the kind and its words", Words);
            Case("released prisoner", Released);
            Case("safe return to pirates", () => SafeReturn(pirates: true, below: 0));
            Case("safe return at natural goodwill", () => SafeReturn(pirates: false, below: 0));
            Case("safe return below natural goodwill", () => SafeReturn(pirates: false, below: 10));
            Case("ransomed prisoner", Ransomed);
            Case("ransomed by another town", RansomedByAnother);
            Case("cell with and without a door", Cell);
            Case("too ill to walk", Unfit);
            Case("taken back to the cell", HeldAgain);
            Case("captured after falling", FellLeaving);
            Case("captured after losing guest status", CapturedAgain);
            Case("killed leaving the cell", DiedLeaving);
            Case("colony map closed", ClosedMap);
            Case("a fault in the arrival", FaultyArrival);
            Case("banished colonist", Banished);
            Case("colonist who gave up", GaveUp);
            Case("shut gates, then open", ShutThenOpen);
            Case("shut gates too long", ShutTooLong);
            Case("a day of twenty before one gate", GateCost);
            Case("home gone on the way", HomeGone);
            Case("home gone, no road to the nearest refuge", RefugeBehindWater);
            Case("known captives, home taken on the way", KnownHomeTaken);
            Case("known captive, home taken, notable people off at the arrival", KnownHomeTakenFiguresOff);
            Case("kept in the world for ever", Pinned);
            Case("the party kind is missing", KindMissing);
            Case("full map", FullMap);
            Case("the colony's own at a full map", OwnAtFullMap);
            Case("hard stop", HardStop);
            Case("parties off", PartiesOff);
            Case("changed sides at the edge", ChangedSides);
            Case("a leaver changed sides at the edge", LeaverChangedSides);
            Case("escape is no walk", Escaped);
            Case("released and carried out", CarriedOut);
            Case("released before eighteen", Minor);
            Case("prepared for removal", Removal);
            OnceHeldCases();
        }

        private static IEnumerable<string> Finish()
        {
            running = "reload";
            Expect(reloaded, "the reload case did not run");
            Log.Message($"[LivingWorld:test] homeward: {cases} cases, {problems.Count} problems, {Homeward.StatLaunched} walks, {Homeward.StatInstant} instant");
            return problems;
        }

        // ---- fixtures ----

        private static bool Reachable(Settlement town) => town != null && town.Tile.Valid && town.Tile != Home.Tile && Territory.LayerOf(Home.Tile) == town.Tile.Layer
            && Find.WorldReachability.CanReach(Home.Tile, town.Tile);

        /// <summary>A live people whose nearest town to the colony is theirs, open and reachable: the town a captured raider of theirs is booked to.</summary>
        private static (Faction people, Settlement town) People(bool hostile)
        {
            foreach (FactionState s in Comp.livingStates)
            {
                Faction f = s.faction;
                if (f == null || !FactionNews.IsLive(Comp, f) || f.def.permanentEnemy || f.HostileTo(Faction.OfPlayer) != hostile) continue;
                Settlement town = Bridge.NearestSettlement(f, Home.Tile);
                if (town != null && Commissions.IssuerTown(town.ID, f) == town && Reachable(town) && !Sickness.Shut(Life(town))) return (f, town);
            }
            foreach (FactionState s in Comp.livingStates)
            {
                Faction f = s.faction;
                if (f == null || !FactionNews.IsLive(Comp, f) || f.def.permanentEnemy) continue;
                Settlement town = Bridge.NearestSettlement(f, Home.Tile);
                if (town != null && Commissions.IssuerTown(town.ID, f) == town && Reachable(town) && !Sickness.Shut(Life(town))) return (f, town);
            }
            throw new InvalidOperationException("no people with a reachable town");
        }

        private static CompSettlementLife Life(Settlement town) => town.GetComponent<CompSettlementLife>();

        /// <summary>A live people with a home town like <see cref="People"/>'s and a second open one a road leads to from there, and another people that could take the first.</summary>
        private static (Faction people, Settlement home, Faction taker) TwoTowns(Faction not = null)
        {
            foreach (Faction f in Comp.livingStates.Select(s => s.faction).Where(f => f != null && f != not && FactionNews.IsLive(Comp, f) && !f.def.permanentEnemy)
                         .OrderByDescending(f => f.HostileTo(Faction.OfPlayer)))
            {
                Settlement home = Bridge.NearestSettlement(f, Home.Tile);
                if (home == null || Commissions.IssuerTown(home.ID, f) != home || !Reachable(home) || Sickness.Shut(Life(home))) continue;
                if (Kin.NearestOwnTown(home.Tile, Territory.LayerOf(home.Tile), home.ID, f, reachable: true) == null) continue;
                Faction taker = Comp.livingStates.Select(s => s.faction).FirstOrDefault(x => x != null && x != f && FactionNews.IsLive(Comp, x) && !x.def.permanentEnemy);
                if (taker != null) return (f, home, taker);
            }
            throw new InvalidOperationException("no people with a second town in reach, or nobody to take the first");
        }

        /// <summary>The town in the hands of another people, and the lists with it.</summary>
        private static void Hand(Settlement town, Faction to)
        {
            town.SetFaction(to);
            Comp.RebuildIndexes(seedMissing: false);
        }

        /// <summary>A captive of this people in the colony's cells, with a record that names their nearest town, or the town they are known in as a merchant.</summary>
        private static Pawn Captive(Faction f, Settlement known = null, float? age = null, Ideo faith = null, FigureRole role = FigureRole.Merchant, IntVec3? at = null,
            PawnKindDef kind = null)
        {
            Pawn p = TestPeople.New(kind ?? f.RandomPawnKind(), f, age);
            p.health.RemoveAllHediffs(); // the cases that need medical rest give it to them
            mine.Add(p);
            if (faith != null) p.ideo.SetIdeo(faith);
            if (known != null) Figures.Register(p, role, known);
            IntVec3 cell = at ?? Home.Center;
            if (at == null && !CellFinder.TryFindRandomCellNear(Home.Center, Home, 10, c => c.Standable(Home)
                    && Home.reachability.CanReachMapEdge(c, TraverseParms.For(TraverseMode.PassDoors)), out cell)) cell = Home.Center;
            GenSpawn.Spawn(p, cell, Home);
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            if (Prisoners.RecordOf(p) == null) throw new InvalidOperationException("the capture made no record");
            return p;
        }

        /// <summary>A colonist on the colony's map, from this town.</summary>
        private static Pawn Colonist(Settlement from)
        {
            Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            mine.Add(p);
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(Home.Center, Home, 20), Home);
            Comp.roots.Add(new PawnRoot { pawn = p, settlementId = from.ID, settlementName = from.Label, factionId = from.Faction.loadID });
            return p;
        }

        private static void WalkOff(Pawn p) => p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);

        private static void ReleaseAndWalkOff(Pawn p)
        {
            p.guest.Released = true;
            WalkOff(p);
        }

        private static List<string> Messages(Action run)
        {
            Verse.Messages.Clear(); // the game takes no message that already stands on the screen with the same words
            var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            run();
            return Find.Archive.ArchivablesListForReading.Where(a => !before.Contains(a)).OfType<Message>().Select(m => m.text).ToList();
        }

        private static string Text(string key, Pawn p, Settlement town) => key.Translate(p.Named("PAWN"), town.Label.Named("TOWN")).Resolve().CapitalizeFirst();

        private static int Count(ChronicleEventDef def) => Comp.chronicle.entries.Count(e => e.def == def);

        /// <summary>How many lines of the town's page tell this entry.</summary>
        private static int OnPage(Settlement town, ChronicleEntry e) =>
            TownTale.Sections(Comp, TownStory.Read(Comp, town.Tile)).Sum(s => s.lines.Count(l => e != null && l.text.Contains(e.text)));

        private static void ClearNews(Settlement town) => (Life(town).captiveNews, Life(town).captiveNewsTick) = (CaptiveNews.None, FactionState.Never);

        /// <summary>The walk under way for this person, played to its end (the party gone, or the trip over) or, with <paramref name="toGate"/>,
        /// to the tile of its destination. False: nobody walks. Other plans use it after a release or a banishing to see the town's part.</summary>
        internal static bool Walk(Pawn p, bool toGate = false)
        {
            if (Homeward.TripOf(p) is { Leaving: true }) ToEdge(p);
            HomewardTrip trip = Homeward.TripOf(p);
            if (trip == null) return false;
            WorldParty party = Homeward.PartyOf(trip) ?? throw new InvalidOperationException($"the trip of pawn {p.thingIDNumber} has no party");
            party.speedFactor = Mathf.Max(party.speedFactor, 50f); // a tile in a few dozen steps instead of thousands
            for (int step = 0; step < 300_000; step++)
            {
                if (party.Destroyed || Homeward.TripOf(p) != trip || trip.done) return true;
                if (toGate && party.Destination is { } goal && party.Tile == goal.Tile) return true;
                if (step % 20_000 == 19_999) AutoTest.Heartbeat("homeward walk");
                party.StepForTest();
            }
            throw new InvalidOperationException($"the walk of pawn {p.thingIDNumber} did not end: {party.GetInspectString()}");
        }

        /// <summary>The walk under way for this person dropped: the trip forgotten, the party disbanded, the person in the world's list as
        /// before the walk existed. For plans about something else, whose fixture must find the world as it left it.</summary>
        internal static void Abandon(Pawn p)
        {
            if (Homeward.TripOf(p) is { Leaving: true }) ToEdge(p);
            HomewardTrip trip = Homeward.TripOf(p);
            if (trip == null) return;
            WorldParty party = Homeward.PartyOf(trip);
            LivingWorldComponent.Instance.lw_homeward.Remove(trip);
            if (party != null && !party.Destroyed) party.Disband();
        }

        /// <summary>A party just launched: the person is in its stock and nowhere else, nothing is told yet.</summary>
        private static WorldParty Launched(Pawn p, Settlement town, HomewardReason reason)
        {
            HomewardTrip trip = Homeward.TripOf(p);
            Expect(trip != null, "no trip");
            if (trip == null) return null;
            WorldParty party = Homeward.PartyOf(trip);
            Expect(party != null && party.kind == LWPartyDefOf.LW_Homeward && party.Faction == town.Faction && party.Destination == town && party.Tile == Home.Tile,
                $"the party is {party?.kind?.defName ?? "none"} of {party?.Faction?.Name ?? "nobody"} to {party?.Destination?.Label ?? "nowhere"}");
            Expect(trip.reason == reason && trip.townId == town.ID && trip.factionId == town.Faction.loadID, $"the trip says {trip.reason} to town {trip.townId}");
            Expect(party != null && party.Passengers.Contains(p) && !p.Spawned && !Find.WorldPawns.Contains(p), "the person is not in the party's stock alone");
            Expect(p.Faction == town.Faction, $"of {p.Faction?.Name ?? "nobody"}, not of {town.Faction.Name}");
            Expect(party != null && party.Label == "LW_Homeward_Label".Translate((p.Name?.ToStringShort ?? p.LabelShort).Named("PAWN")).Resolve() && !party.Label.Contains(town.Label), $"the mark says '{party?.Label}'");
            Expect(party != null && party.GetInspectString().Contains(town.Label), $"the inspect line says '{party?.GetInspectString()}'");
            return party;
        }

        /// <summary>The walk over: a free person of their people in the world's list, the party and the trip gone.</summary>
        private static void BackWithTheirPeople(Pawn p, Faction people, bool kept = false)
        {
            Expect(Find.WorldPawns.Contains(p) && Find.WorldPawns.GetSituation(p) == WorldPawnSituation.Free && !p.Spawned && !p.Dead, "not a free person in the world's list");
            Expect(p.Faction == people, $"of {p.Faction?.Name ?? "nobody"}, not of {people.Name}");
            Expect(Homeward.TripOf(p) == null, "the trip is still there");
            Expect(Find.WorldPawns.ForcefullyKeptPawns.Contains(p) == kept, kept ? "no longer kept in the world for ever" : "kept in the world for ever, which nobody asked for");
        }

        // ---- cases ----

        private static void Words()
        {
            Expect(LWPartyDefOf.LW_Homeward != null && LWPartyDefOf.LW_Homeward.UsableWorker && LWPartyDefOf.LW_Homeward.workerClass == typeof(PartyWorker_Homeward), "no usable party kind");
            foreach (string key in new[] { "LW_Homeward_Label", "LW_Homeward_Inspect", "LW_Homeward_InspectWaiting", "LW_Homeward_Arrived", "LW_Homeward_ArrivedBanished",
                         "LW_Homeward_ArrivedThanks", "LW_Homeward_Refuge", "LW_Homeward_Lost", "LW_Homeward_ShutRefuge", "LW_Homeward_ShutLost" })
                Expect(key.CanTranslate(), $"no words for {key}");
            Expect(PartyBudget.PlayerCap(40) == 200 && PartyBudget.PlayerCap(int.MaxValue) == int.MaxValue - 1, "the hard stop is not five times the cap");
        }

        private static void Released()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn p = Captive(f);
            PrisonerRecord r = Prisoners.RecordOf(p);
            Expect(r.homeId == town.ID, $"precondition: the record names town {r.homeId}, not {town.ID}");
            ClearNews(town);
            CompSettlementLife life = Life(town);
            float fame = life.fame, grudge = Diplomacy.GrudgeAgainst(Comp.StateFor(f), Faction.OfPlayer);
            int released = Count(LWChronicleDefOf.LW_PrisonerReleased);
            List<string> told = Messages(() => ReleaseAndWalkOff(p));
            Launched(p, town, HomewardReason.Released);
            Expect(Prisoners.RecordOf(p) == null, "the record did not end at the edge");
            Expect(Count(LWChronicleDefOf.LW_PrisonerReleased) == released + 1, "the colony's release is not in the Chronicle the day it happened");
            Expect(Diplomacy.GrudgeAgainst(Comp.StateFor(f), Faction.OfPlayer) <= grudge, "the grudge did not ease at the release");
            Expect(life.captiveNews == CaptiveNews.None && Mathf.Abs(life.fame - fame) < 0.001f && Figures.Of(p) == null, "the town heard of them before they arrived");
            Expect(!told.Any(t => t.Contains(town.Label)), "told of the town before the arrival: " + string.Join(" | ", told));

            int expected = Sides.After(f, 3);
            told = Messages(() => Walk(p));
            BackWithTheirPeople(p, f);
            Expect(life.captiveNews == CaptiveNews.Released, $"the town heard {life.captiveNews}");
            Expect(Mathf.Abs(life.fame - Mathf.Clamp(fame + 0.2f, -1f, 1f)) < 0.001f, $"fame {fame} -> {life.fame}");
            Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.Freed, Available: true }, $"remembered as {Figures.Of(p)?.role.ToString() ?? "nobody"}");
            Expect(f.PlayerGoodwill == expected, $"goodwill {f.PlayerGoodwill}, expected {expected} for the safe return");
            string thanks = "LW_Homeward_ArrivedThanks".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), f.Name.Named("FACTION")).Resolve().CapitalizeFirst();
            Expect(told.Count(t => t == thanks) == 1, "the arrival was not told once in the right words: " + string.Join(" | ", told));
            Expect(Count(LWChronicleDefOf.LW_PrisonerReleased) == released + 1, "the release was chronicled twice");
            Expect(OnPage(town, Comp.chronicle.entries.FindLast(e => e.def == LWChronicleDefOf.LW_PrisonerReleased)) == 1, "the town's page does not tell once of the release");
        }

        private static void SafeReturn(bool pirates, int below)
        {
            Faction f = Comp.livingStates.Select(s => s.faction).First(f =>
                (pirates ? f.def.permanentEnemy && f.def.defName.StartsWith("Pirate")
                    : f.CanChangeGoodwillFor(Faction.OfPlayer, 3) && f.NaturalGoodwill >= -60 && f.NaturalGoodwill + 4 <= Find.GoodwillSituationManager.GetMaxGoodwill(f))
                && Bridge.NearestSettlement(f, Home.Tile) is Settlement t && Reachable(t) && !Sickness.Shut(Life(t)));
            Settlement town = Bridge.NearestSettlement(f, Home.Tile);
            var standing = new CommissionChecks.Standing(f);
            try
            {
                Pawn p = Captive(f);
                ReleaseAndWalkOff(p);
                Launched(p, town, HomewardReason.Released);
                if (!pirates) standing.Force(FactionRelationKind.Neutral, f.NaturalGoodwill - below);
                int before = f.PlayerGoodwill;
                List<string> told = Messages(() => Walk(p));
                BackWithTheirPeople(p, f);
                string thanks = "LW_Homeward_ArrivedThanks".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), f.Name.Named("FACTION")).Resolve().CapitalizeFirst();
                Expect(told.Count(t => t == thanks) == 1, "expected one arrival: " + string.Join(" | ", told));
                int gain = f.PlayerGoodwill - before;
                int expected = pirates ? 0 : below == 0 ? 3 : 4;
                Expect(gain == expected, $"safe return gave {gain} goodwill, expected {expected}");
            }
            finally { standing.Restore(); }
        }

        /// <summary>Run the actual Goto driver and pathfinder, including its call to ExitMap. Leave the other pawns and the world clock alone.</summary>
        private static void ToEdge(Pawn p, bool firstStep = false)
        {
            if (!p.Spawned) return;
            Map map = p.Map;
            IntVec3 start = p.Position, last = start;
            int now = Find.TickManager.TicksGame;
            try
            {
                for (int i = 1; i <= 30000 && p.Spawned; i++)
                {
                    Find.TickManager.DebugSetTicksGame(now + i);
                    // The rest of the map is paused. Any door on the route needs its own ticks to finish opening.
                    IntVec3 next = p.pather.nextCell;
                    if (next.InBounds(map)) next.GetDoor(map)?.DoTick();
                    map.pathFinder.PathFinderTick();
                    p.pather.PatherTick();
                    last = p.Position;
                    if (!p.Spawned) break;
                    if (firstStep && last != start) return;
                    p.stances.StanceTrackerTick();
                    p.jobs.JobTrackerTick();
                }
            }
            finally { Find.TickManager.DebugSetTicksGame(now); }
            if (firstStep || p.Spawned || !(last.OnEdge(map) || map.exitMapGrid.IsExitCell(last)))
            {
                IntVec3 next = p.pather.nextCell;
                Building_Door door = next.InBounds(map) ? next.GetDoor(map) : null;
                throw new InvalidOperationException($"expected {(firstStep ? "one step" : "an exit at the edge")}, from {start} last seen at {last}, spawned {p.Spawned}, job {p.CurJob?.def}, " +
                    $"next {next}, door {door?.def} opening ticks left {door?.TicksTillFullyOpened}, collision {p.pather.WillCollideNextCell}, stance {p.stances.curStance}");
            }
        }

        private static void Leaving(Pawn p)
        {
            Expect(p.Spawned && p.guest.Released && p.CurJob?.exitMapOnArrival == true && !p.HostileTo(Faction.OfPlayer),
                $"no protected walk from the cell: spawned {p.Spawned}, released {p.guest.Released}, job {p.CurJob?.def}");
            Expect(Prisoners.RecordOf(p) == null && !Find.WorldPawns.Contains(p) && Homeward.PartyOf(Homeward.TripOf(p)) == null,
                "still offered for ransom or already off the map");
        }

        private static void Notices(Pawn p, string key, int expected = 1)
        {
            string text = key.Translate(p.Named("PAWN")).Resolve().CapitalizeFirst();
            var found = Find.Archive.ArchivablesListForReading.OfType<Message>()
                .Where(m => m.lookTargets?.PrimaryTarget.Thing == p && m.text == text).ToList();
            Expect(found.Count == expected, $"{key} for pawn {p.thingIDNumber} appeared {found.Count} times, expected {expected}");
            if (key == "LW_Homeward_Leaving")
                Expect(found.All(m => m.def == MessageTypeDefOf.NeutralEvent), "the walk was not announced as neutral");
        }

        private static void Ransomed()
        {
            (Faction f, Settlement town) = People(hostile: true);
            FactionState fs = Comp.StateFor(f);
            fs.treasury = Math.Max(fs.treasury, 5000f);
            Pawn p = Captive(f);
            PrisonerRecord r = Prisoners.RecordOf(p);
            ClearNews(town);
            CompSettlementLife life = Life(town);
            float garrison = life.garrison;
            int silver = Demands.ColonySilver(Home), atPayment = Sides.After(f, 5);
            int releases = Count(LWChronicleDefOf.LW_PrisonerReleased), launches = Homeward.StatLaunched;
            float treasury = fs.treasury;
            OfferResult result = Prisoners.TryAcceptRansom(p, 100, r.capturedTick);
            Expect(result == OfferResult.Done, $"the ransom was {result}");
            Expect(Demands.ColonySilver(Home) == silver + 100, "the silver was not paid at once");
            Expect(f.PlayerGoodwill == atPayment, $"goodwill {f.PlayerGoodwill}, expected {atPayment} at payment");
            Remembered(p, FigureRole.Ransomed, town, 100, Treatment.Unknown, LWChronicleDefOf.LW_PrisonerRansomed);
            Leaving(p);
            Notices(p, "LW_Homeward_Leaving");
            ToEdge(p, firstStep: true);
            Leaving(p);
            Expect(Prisoners.TryAcceptRansom(p, 100, r.capturedTick) == OfferResult.Moot, "accepted again while walking out");
            Verse.Messages.Clear();
            ToEdge(p);
            Notices(p, "LW_Homeward_Leaving");
            Notices(p, "LW_Homeward_HeldAgain", 0);
            Launched(p, town, HomewardReason.Ransomed);
            Expect(Homeward.StatLaunched == launches + 1 && Comp.lw_homeward?.Count(t => t.pawn == p) == 1, "expected exactly one traveller");
            Expect(f.PlayerGoodwill == atPayment, "a second goodwill reward at the edge");
            Expect(Count(LWChronicleDefOf.LW_PrisonerReleased) == releases, "a paid release was also booked as a free release");
            Expect(Prisoners.RecordOf(p) == null && !p.IsPrisonerOfColony, "still the colony's prisoner");
            Expect(Mathf.Abs(life.garrison - garrison) < 0.01f, $"the garrison grew before they arrived: {garrison} -> {life.garrison}");
            Expect(life.captiveNews == CaptiveNews.None, $"the town heard {life.captiveNews} before they arrived");

            int expected = Sides.After(f, 3);
            Walk(p);
            BackWithTheirPeople(p, f);
            Expect(Demands.ColonySilver(Home) == silver + 100 && fs.treasury == treasury - 100, "expected exactly one payment");
            Expect(Mathf.Abs(life.garrison - garrison - 10f) < 0.01f, $"garrison {garrison} -> {life.garrison}, expected +10 at the arrival");
            Expect(life.captiveNews == CaptiveNews.Ransomed, $"the town heard {life.captiveNews}");
            Expect(f.PlayerGoodwill == expected, $"goodwill {f.PlayerGoodwill}, expected {expected} for the safe return");
            Figure home = Remembered(p, FigureRole.Ransomed, town, 100, Treatment.Unknown, LWChronicleDefOf.LW_PrisonerRansomed);
            Expect(home?.Available == true && !FriendsInside.InsideOf(town).Contains(home), "not free to come back, or a friend inside their town");
        }

        private static Pawn Paid(Faction f)
        {
            Comp.StateFor(f).treasury = 5000;
            Pawn p = Captive(f);
            Prisoners.AcceptRansom(p, 100, Prisoners.RecordOf(p).capturedTick);
            Leaving(p);
            return p;
        }

        private static void Cell()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Comp.StateFor(f).treasury = 5000;
            Map map = Home;
            var center = map.AllCells.OrderBy(c => c.DistanceToSquared(map.Center)).First(c =>
                CellRect.CenteredOn(c, 2).Cells.All(x => x.InBounds(map) && x.Standable(map) && !x.Fogged(map) && x.GetThingList(map).All(t => t.def.category is ThingCategory.Plant or ThingCategory.Filth))
                && map.reachability.CanReachMapEdge(c, TraverseParms.For(TraverseMode.PassDoors)));
            var walls = new List<Thing>();
            Thing Build(ThingDef def, IntVec3 cell)
            {
                Thing part = GenSpawn.Spawn(ThingMaker.MakeThing(def, ThingDefOf.WoodLog), cell, map);
                walls.Add(part);
                part.SetFaction(Faction.OfPlayer);
                return part;
            }
            try
            {
                foreach (IntVec3 x in CellRect.CenteredOn(center, 1).EdgeCells) Build(ThingDefOf.Wall, x);
                Pawn trapped = Captive(f, at: center);
                var told = Messages(() => Prisoners.AcceptRansom(trapped, 100, Prisoners.RecordOf(trapped).capturedTick));
                Notices(trapped, "LW_Homeward_Leaving", 0);
                BackWithTheirPeople(trapped, f);
                string why = "LW_Homeward_NoExit".Translate(trapped.Named("PAWN"), f.Name.Named("FACTION")).Resolve().CapitalizeFirst();
                Expect(told.Contains(why), "no explanation for the sealed cell");
                IntVec3 entrance = center + IntVec3.South;
                walls.Single(w => w.Position == entrance).Destroy();
                Build(ThingDefOf.Door, entrance);
                Pawn p = Captive(f, at: center);
                Prisoners.AcceptRansom(p, 100, Prisoners.RecordOf(p).capturedTick);
                Leaving(p);
                ToEdge(p, firstStep: true);
                Expect(p.Position == entrance, "did not walk through the colony's door");
                ToEdge(p);
                Launched(p, town, HomewardReason.Ransomed);
            }
            finally { foreach (Thing w in walls) if (!w.Destroyed) w.Destroy(); }
        }

        private static void Unfit()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Comp.StateFor(f).treasury = 5000;
            Pawn p = Captive(f);
            p.health.AddHediff(HediffDefOf.Anesthetic);
            Expect(p.Downed, "the anaesthetic did not put them down");
            float before = Life(town).garrison;
            int launches = Homeward.StatLaunched;
            var told = Messages(() => Prisoners.AcceptRansom(p, 100, Prisoners.RecordOf(p).capturedTick));
            Notices(p, "LW_Homeward_Leaving", 0);
            Notices(p, "LW_Homeward_Fell", 0);
            BackWithTheirPeople(p, f);
            Expect(Homeward.StatLaunched == launches && Mathf.Abs(Life(town).garrison - before - 10) < 0.01f, "no immediate return");
            string why = "LW_Homeward_Unfit".Translate(p.Named("PAWN"), f.Name.Named("FACTION")).Resolve().CapitalizeFirst();
            Expect(told.Count(t => t == why) == 1, "no explanation for the immediate return: " + string.Join(" | ", told));
        }

        private static void HeldAgain()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn p = Paid(f);
            float before = Life(town).garrison;
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner); // even another arrest in the tick of payment
            Notices(p, "LW_Homeward_HeldAgain");
            Verse.Messages.Clear(); // a duplicate would otherwise just flash the first message
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Prisoners.Notify_Captured(p);
            Homeward.DailyCheck(Comp);
            Notices(p, "LW_Homeward_HeldAgain");
            Expect(!p.guest.Released && Prisoners.RecordOf(p) == null && Prisoners.TryAcceptRansom(p, 100) == OfferResult.Moot
                && Comp.StateFor(f).treasury == 4900 && Life(town).garrison == before, "the second arrest earned another payment or credited an arrival");
            GenGuest.PrisonerRelease(p);
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Notices(p, "LW_Homeward_HeldAgain", 2);
            GenGuest.PrisonerRelease(p);
            Notices(p, "LW_Homeward_Leaving");
            ToEdge(p);
            Launched(p, town, HomewardReason.Ransomed);
        }

        private static void FellLeaving()
        {
            Pawn p = Paid(People(hostile: true).people);
            ToEdge(p, firstStep: true);
            p.health.AddHediff(HediffDefOf.Anesthetic);
            Expect(p.Downed && p.guest.Released, "did not fall while released");
            Notices(p, "LW_Homeward_Fell");
            Notices(p, "LW_Homeward_HeldAgain", 0);
            // The game's capture job clears Released directly for a prisoner it already holds.
            var driver = new JobDriver_TakeToBed { job = JobMaker.MakeJob(JobDefOf.Capture, p) };
            AccessTools.Method(typeof(JobDriver_TakeToBed), "CheckMakeTakeePrisoner").Invoke(driver, null);
            Expect(!p.guest.Released && Prisoners.RecordOf(p) == null, "capture did not keep the paid trip");
            Notices(p, "LW_Homeward_HeldAgain");
            Verse.Messages.Clear();
            Homeward.DailyCheck(Comp);
            Notices(p, "LW_Homeward_Fell");
            Notices(p, "LW_Homeward_HeldAgain");
        }

        private static void CapturedAgain()
        {
            Pawn p = Paid(People(hostile: true).people);
            p.guest.SetGuestStatus(null);
            p.guest.CapturedBy(Faction.OfPlayer);
            Notices(p, "LW_Homeward_HeldAgain");
            Expect(Prisoners.RecordOf(p) == null && Homeward.TripOf(p) is { Leaving: true }, "capture reopened a paid ransom");
        }

        private static void DiedLeaving()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn p = Paid(f);
            float before = Life(town).garrison;
            ClearNews(town);
            p.Kill(null);
            Homeward.DailyCheck(Comp);
            Expect(Homeward.TripOf(p) == null && Life(town).garrison == before && Life(town).captiveNews == CaptiveNews.None,
                "a dead pawn came home");
            p.Corpse?.Destroy();
        }

        private static void ClosedMap()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn p = Paid(f);
            float before = Life(town).garrison;
            // MapDeiniter passes them to the world without calling ExitMap.
            p.DeSpawn();
            p.guest.SetGuestStatus(null);
            Find.WorldPawns.PassToWorld(p);
            Homeward.DailyCheck(Comp);
            Homeward.DailyCheck(Comp);
            BackWithTheirPeople(p, f);
            Expect(!p.guest.Released && Mathf.Abs(Life(town).garrison - before - 10) < 0.01f, "closing the map lost or doubled the return");
        }

        /// <summary>A hostage whose own town fell is paid for by another town of their people: they walk to that one.</summary>
        private static void RansomedByAnother()
        {
            (Faction f, Settlement town) = People(hostile: true);
            FactionState fs = Comp.StateFor(f);
            Settlement payer = fs.settlements.Select(s => s.Settlement).FirstOrDefault(s => s != town && Commissions.IssuerTown(s.ID, f) == s && Reachable(s) && !Sickness.Shut(Life(s)));
            if (payer == null) throw new InvalidOperationException("no second town of that people");
            fs.treasury = Math.Max(fs.treasury, 5000f);
            Pawn p = Captive(f);
            PrisonerRecord r = Prisoners.RecordOf(p);
            r.homeId = -1; // their old home no longer exists
            r.lw_ransomTown = payer.ID; // as the offer's letter leaves it
            ClearNews(payer);
            (float home, float paying) = (Life(town).garrison, Life(payer).garrison);
            OfferResult result = Prisoners.TryAcceptRansom(p, 100, r.capturedTick);
            Expect(result == OfferResult.Done, $"the ransom was {result}");
            Remembered(p, FigureRole.Ransomed, payer, 100, Treatment.Unknown, LWChronicleDefOf.LW_PrisonerRansomed);
            ToEdge(p);
            Launched(p, payer, HomewardReason.Ransomed);
            Walk(p);
            BackWithTheirPeople(p, f);
            Expect(Mathf.Abs(Life(payer).garrison - paying - 10f) < 0.01f && Mathf.Abs(Life(town).garrison - home) < 0.01f,
                $"garrison of the town that paid {paying} -> {Life(payer).garrison}, of the old home {home} -> {Life(town).garrison}");
            Expect(Life(payer).captiveNews == CaptiveNews.Ransomed, $"the town that paid heard {Life(payer).captiveNews}");
        }

        /// <summary>Another mod's error while the town takes them in: the party tries a failed arrival again, yet the garrison grows once, and what
        /// comes after the fault (news, goodwill) is not lost.</summary>
        private static void FaultyArrival()
        {
            (Faction f, Settlement town) = People(hostile: true);
            FactionState fs = Comp.StateFor(f);
            fs.treasury = Math.Max(fs.treasury, 5000f);
            Pawn p = Captive(f);
            ClearNews(town);
            CompSettlementLife life = Life(town);
            float garrison = life.garrison;
            OfferResult result = Prisoners.TryAcceptRansom(p, 100, Prisoners.RecordOf(p).capturedTick);
            Expect(result == OfferResult.Done, $"the ransom was {result}");
            ToEdge(p);
            WorldParty party = Launched(p, town, HomewardReason.Ransomed);
            int expected = Sides.After(f, 3);
            faults = 0;
            WithPatch(AccessTools.Method(typeof(FaithSpread), nameof(FaithSpread.CameHome)), nameof(FailingPrefix), null, () =>
            {
                Walk(p, toGate: true);
                for (int i = 0; i < 3 && party is { Destroyed: false }; i++)
                {
                    party.RetryNowForTest();
                    party.StepForTest();
                }
            });
            Expect(faults > 0, "precondition: nothing failed at the arrival");
            BackWithTheirPeople(p, f);
            Expect(Mathf.Abs(life.garrison - garrison - 10f) < 0.01f, $"garrison {garrison} -> {life.garrison}, expected +10 once");
            Expect(life.captiveNews == CaptiveNews.Ransomed, $"the town heard {life.captiveNews}");
            Expect(f.PlayerGoodwill == expected, $"goodwill {f.PlayerGoodwill}, expected {expected} once");
        }

        private static int faults;

        private static void FailingPrefix()
        {
            faults++;
            throw new InvalidOperationException("homeward test fault");
        }

        /// <summary>The body with one of this class's methods patched into the target, and out of it again.</summary>
        private static void WithPatch(MethodBase target, string prefix, string postfix, Action body)
        {
            var harmony = new Harmony("LivingWorld.Testing.Homeward");
            MethodInfo Own(string name) => name == null ? null : AccessTools.Method(typeof(HomewardChecks), name);
            try
            {
                harmony.Patch(target, prefix: prefix == null ? null : new HarmonyMethod(Own(prefix)), postfix: postfix == null ? null : new HarmonyMethod(Own(postfix)));
                body();
            }
            finally
            {
                if (prefix != null) harmony.Unpatch(target, Own(prefix));
                if (postfix != null) harmony.Unpatch(target, Own(postfix));
            }
        }

        /// <summary>What must hold of a colonist who walked home, banished or not.</summary>
        private static void Leaver(bool banished)
        {
            (Faction f, Settlement town) = People(hostile: false);
            Pawn p = Colonist(town);
            ClearNews(town);
            int entries = Count(LWChronicleDefOf.LW_ColonistWentHome);
            if (banished) PawnBanishUtility.Banish(p, giveThoughts: false);
            List<string> told = Messages(() => WalkOff(p));
            Launched(p, town, banished ? HomewardReason.Banished : HomewardReason.Home);
            Expect(Figures.Of(p) == null && Count(LWChronicleDefOf.LW_ColonistWentHome) == entries && Life(town).captiveNews == CaptiveNews.None, "the town took them in before they arrived");
            Expect(!told.Any(t => t.Contains(town.Label)), "told of the town before the arrival: " + string.Join(" | ", told));
            Expect(Roots.Of(p) is { waiting: false, castOut: false }, "the root still waits or the banishing still stands");

            told = Messages(() => Walk(p));
            BackWithTheirPeople(p, f);
            string words = Text(banished ? "LW_Homeward_ArrivedBanished" : "LW_Homeward_Arrived", p, town);
            Expect(told.Count(t => t == words) == 1, "not told once in the right words: " + string.Join(" | ", told));
            Expect(Life(town).captiveNews == (banished ? CaptiveNews.CastOut : CaptiveNews.None), $"the town heard {Life(town).captiveNews}");
            Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.FormerColonist, status: FigureStatus.Active, Available: true }, $"remembered as {Figures.Of(p)?.role.ToString() ?? "nobody"}");
            Expect(Count(LWChronicleDefOf.LW_ColonistWentHome) == entries + 1, $"{Count(LWChronicleDefOf.LW_ColonistWentHome) - entries} lines in the Chronicle, not one");
            Expect(OnPage(town, Comp.chronicle.entries.FindLast(e => e.def == LWChronicleDefOf.LW_ColonistWentHome)) == 1, "the town's page does not tell once that they came home");
        }

        private static void Banished() => Leaver(banished: true);

        private static void GaveUp() => Leaver(banished: false);

        private static void Shut(Settlement town, bool shut)
        {
            CompSettlementLife life = Life(town);
            if (shut) (life.sickKind, life.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
            else Sickness.Clear(life);
        }

        /// <summary>Shut gates are still the destination: they wait before them, in the party's stock, and go in when the gates open.</summary>
        private static void ShutThenOpen()
        {
            (Faction f, Settlement town) = People(hostile: false);
            Pawn p = Colonist(town);
            Shut(town, true);
            try
            {
                WalkOff(p);
                WorldParty party = Launched(p, town, HomewardReason.Home);
                Expect(Roots.Of(p) is { waiting: false }, "the root waits although the party carries them");
                Walk(p, toGate: true);
                if (party != null) party.StepForTest(); // at the gate: the first look at the shut town
                HomewardTrip trip = Homeward.TripOf(p);
                Expect(trip != null && trip.waitingSince >= 0 && party is { Destroyed: false } && party.Passengers.Contains(p), "not waiting before the gates in the party's stock");
                Expect(Figures.Of(p) == null, "taken in behind shut gates");
                Expect(party != null && party.GetInspectString().Contains("LW_Homeward_InspectWaiting".Translate((p.Name?.ToStringShort ?? p.LabelShort).Named("PAWN"), town.Label.Named("TOWN")).Resolve()),
                    $"the inspect line does not say they wait: '{party?.GetInspectString()}'");
            }
            finally { Shut(town, false); }
            Walk(p);
            BackWithTheirPeople(p, f);
            Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.FormerColonist }, "not taken in once the gates opened");
        }

        /// <summary>Five days before shut gates: the nearest open town of their people, or their own way.</summary>
        private static void ShutTooLong()
        {
            (Faction f, Settlement town) = People(hostile: false);
            Pawn p = Colonist(town);
            Shut(town, true);
            try
            {
                WalkOff(p);
                WorldParty party = Launched(p, town, HomewardReason.Home);
                Walk(p, toGate: true);
                party?.StepForTest();
                HomewardTrip trip = Homeward.TripOf(p);
                if (trip == null || party == null) return;
                Expect(trip.waitingSince >= 0, "not waiting before the gates");
                Settlement refuge = Kin.NearestOwnTown(party.Tile, Territory.LayerOf(party.Tile), town.ID, f, reachable: true);
                // The clock stands still in a test: the wait is over by the switch, not by days.
                Homeward.TestWaitTicks = 0;
                List<string> told;
                try { told = Messages(() => party.StepForTest()); }
                finally { Homeward.TestWaitTicks = null; }
                if (refuge != null)
                {
                    Expect(!party.Destroyed && party.Destination == refuge && trip.townId == refuge.ID && trip.retargets == 1 && trip.waitingSince < 0,
                        $"not turned to {refuge.Label}: destination {party.Destination?.Label}, trip town {trip.townId}");
                    Expect(told.Count(t => t.Contains(refuge.Label)) == 1, "the new way was not told: " + string.Join(" | ", told));
                    Expect(party.Passengers.Contains(p), "the person is not aboard for the new way");
                    Walk(p);
                    BackWithTheirPeople(p, f);
                    Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.FormerColonist } fig && fig.homeId == refuge.ID, "not taken in at the refuge");
                }
                else
                {
                    Expect(party.Destroyed && Homeward.TripOf(p) == null, "the party stayed although there is no refuge");
                    BackWithTheirPeople(p, f);
                    Expect(told.Count(t => t.Contains(town.Label)) == 1, "going their own way was not told: " + string.Join(" | ", told));
                    Expect(Figures.Of(p) == null, "a known person of a town they never reached");
                }
            }
            finally { Shut(town, false); }
        }

        /// <summary>What a day before shut gates costs for twenty at once, looking at the gate on every tick and on every 250th (the group's own
        /// waiting time holds it on the others). Measured and logged, not judged: a slow machine is no fault.</summary>
        private static void GateCost()
        {
            const int people = 20, look = 250;
            (Faction f, Settlement town) = People(hostile: false);
            Shut(town, true);
            try
            {
                var parties = new List<WorldParty>();
                for (int i = 0; i < people; i++)
                {
                    Pawn p = Colonist(town);
                    WalkOff(p);
                    Walk(p, toGate: true);
                    if (Homeward.PartyOf(Homeward.TripOf(p)) is { } party) parties.Add(party);
                }
                AccessTools.FieldRef<WorldParty, int> retryAt = AccessTools.FieldRefAccess<WorldParty, int>("tickRetryAt");
                double Day(int every)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (int tick = 0; tick < GenDate.TicksPerDay; tick++)
                        foreach (WorldParty party in parties)
                        {
                            retryAt(party) = tick % every == 0 ? -1 : int.MaxValue;
                            party.StepForTest();
                        }
                    clock.Stop();
                    AutoTest.Heartbeat("homeward gate");
                    return clock.Elapsed.TotalMilliseconds;
                }
                Day(1); // the first day is the compiler's
                (double always, double seldom) = (Day(1), Day(look));
                foreach (WorldParty party in parties) party.RetryNowForTest();
                Log.Message($"[LivingWorld:test] homeward: a day of {parties.Count} groups before shut gates: {always:F0} ms looking on every tick ({always * 1000 / GenDate.TicksPerDay:F2} us a tick), "
                    + $"{seldom:F0} ms on every {look}th ({seldom * 1000 / GenDate.TicksPerDay:F2} us a tick)");
                Expect(parties.Count == people && parties.All(x => !x.Destroyed && Homeward.TripOf(x) is { waitingSince: >= 0 }), $"{parties.Count} groups, not {people} waiting before the gates");
            }
            finally { Shut(town, false); }
        }

        /// <summary>The home town is gone when they get there (its record points at nothing): the nearest town of their people takes them.</summary>
        private static void HomeGone()
        {
            (Faction f, Settlement town) = People(hostile: false);
            Pawn p = Colonist(town);
            WalkOff(p);
            WorldParty party = Launched(p, town, HomewardReason.Home);
            HomewardTrip trip = Homeward.TripOf(p);
            if (trip == null || party == null) return;
            trip.townId = int.MaxValue - 7;
            List<string> told = Messages(() => Walk(p, toGate: true)); // the first look at the town finds it is not theirs: the nearest of their people is this very one
            Settlement refuge = party.Destination as Settlement;
            Expect(!party.Destroyed && refuge != null && trip.townId == refuge.ID && refuge.Faction == f && trip.retargets == 1, $"no refuge: destination {party.Destination?.Label ?? "none"}, trip town {trip.townId}");
            Expect(refuge != null && told.Count(t => t.Contains(refuge.Label)) == 1, "the new way was not told once: " + string.Join(" | ", told));
            Walk(p);
            BackWithTheirPeople(p, f);
            Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.FormerColonist } fig && fig.homeId == refuge?.ID, "not taken in at the refuge");
        }

        /// <summary>The walk under way for this person until it turns away from <paramref name="from"/>: the town it goes to now.</summary>
        private static Settlement Turned(Pawn p, Settlement from)
        {
            HomewardTrip trip = Homeward.TripOf(p) ?? throw new InvalidOperationException("nobody walks");
            WorldParty party = Homeward.PartyOf(trip);
            party.speedFactor = Mathf.Max(party.speedFactor, 50f);
            for (int step = 0; step < 300_000 && !party.Destroyed; step++)
            {
                if (trip.townId != from.ID) return LivingWorldComponent.WorldObjectById(trip.townId) as Settlement;
                if (step % 20_000 == 19_999) AutoTest.Heartbeat("homeward turn");
                party.StepForTest();
            }
            throw new InvalidOperationException($"the walk of pawn {p.thingIDNumber} did not turn");
        }

        /// <summary>A known merchant walks to the refuge: they live there now, once, still the merchant they were, and its page names them.</summary>
        private static void AtRefuge(Pawn p, Faction f, Settlement refuge, bool ransomed)
        {
            ClearNews(refuge);
            CompSettlementLife life = Life(refuge);
            (float garrison, float fame, int expected) = (life.garrison, life.fame, Sides.After(f, 3));
            List<string> told = Messages(() => Walk(p));
            BackWithTheirPeople(p, f);
            string who = ransomed ? "the ransomed one" : "the released one";
            Expect(Mathf.Abs(life.garrison - garrison - (ransomed ? 10f : 0f)) < 0.01f, $"{who}: garrison of the refuge {garrison} -> {life.garrison}");
            if (!ransomed) Expect(Mathf.Abs(life.fame - Mathf.Clamp(fame + 0.2f, -1f, 1f)) < 0.001f, $"{who}: fame of the refuge {fame} -> {life.fame}");
            Expect(life.captiveNews == (ransomed ? CaptiveNews.Ransomed : CaptiveNews.Released), $"{who}: the refuge heard {life.captiveNews}");
            Expect(f.PlayerGoodwill == expected, $"{who}: goodwill {f.PlayerGoodwill}, expected {expected} once");
            Expect(told.Count(t => t.Contains(refuge.Label)) == 1, $"{who}: the arrival was not told once: " + string.Join(" | ", told));
            if (!LivingWorldMod.Settings.figures) return;
            List<Figure> known = Comp.figures.Where(x => x.pawn == p).ToList();
            Expect(known.Count == 1 && known[0] is { role: FigureRole.Merchant, status: FigureStatus.Active }, $"{who}: known {known.Count} times, as {known.FirstOrDefault()?.role} {known.FirstOrDefault()?.status}");
            Expect(known.All(x => x.homeId == refuge.ID && x.homeName == refuge.Label), $"{who}: known in {known.FirstOrDefault()?.homeName} ({known.FirstOrDefault()?.homeId}), not in the refuge {refuge.Label} ({refuge.ID})");
            Expect(TownStory.Read(Comp, refuge.Tile).figures.Count(x => x.pawn == p) == 1, $"{who}: the refuge's page does not name them once");
        }

        /// <summary>Two known captives, one released, one ransomed; another people takes their town while they walk, and the colony stands against
        /// their own people: both live in the refuge from then on, and its gates stay shut to trade.</summary>
        private static void KnownHomeTaken()
        {
            (Faction f, Settlement home, Faction taker) = TwoTowns();
            FactionState fs = Comp.StateFor(f);
            fs.treasury = Math.Max(fs.treasury, 5000f);
            Pawn freed = Captive(f, home), paid = Captive(f, home);
            foreach (Pawn p in new[] { freed, paid }) Expect(Prisoners.RecordOf(p).homeId == home.ID, $"precondition: the record names town {Prisoners.RecordOf(p).homeId}, not {home.ID}");
            ReleaseAndWalkOff(freed);
            Launched(freed, home, HomewardReason.Released);
            OfferResult result = Prisoners.TryAcceptRansom(paid, 100, Prisoners.RecordOf(paid).capturedTick);
            Expect(result == OfferResult.Done, $"the ransom was {result}");
            ToEdge(paid);
            Launched(paid, home, HomewardReason.Ransomed);
            var war = new War
            {
                id = Comp.NextId(), factionA = taker.loadID, factionB = f.loadID, nameA = taker.Name, nameB = f.Name, startTicks = SimClock.Now, cause = "",
                playerSide = taker.loadID, playerSideSince = SimClock.Now,
            };
            Comp.wars.Add(war);
            try
            {
                Hand(home, taker);
                Expect(Sides.ShutTo(f), "precondition: the colony does not stand against their people");
                AtRefuge(freed, f, Turned(freed, home), ransomed: false);
                AtRefuge(paid, f, Turned(paid, home), ransomed: true);
                Expect(Sides.ShutTo(f), "the homecoming opened the towns of the people the colony stands against");
            }
            finally
            {
                Comp.wars.Remove(war);
                Hand(home, f);
            }
        }

        /// <summary>Notable people are switched off while a known captive walks to a refuge, and on again after the arrival: the record they always had names
        /// the refuge as their home, not the town that is lost.</summary>
        private static void KnownHomeTakenFiguresOff()
        {
            (Faction f, Settlement home, Faction taker) = TwoTowns();
            Pawn p = Captive(f, home);
            bool figures = LivingWorldMod.Stored.figures;
            if (!figures) throw new InvalidOperationException("the plan runs with notable people on");
            ReleaseAndWalkOff(p);
            Launched(p, home, HomewardReason.Released);
            try
            {
                Hand(home, taker);
                Settlement refuge = Turned(p, home);
                LivingWorldMod.Stored.figures = false;
                Walk(p);
                LivingWorldMod.Stored.figures = true;
                BackWithTheirPeople(p, f);
                Figure known = Figures.Of(p);
                Expect(known is { role: FigureRole.Merchant } && known.homeId == refuge.ID && known.homeName == refuge.Label,
                    $"known in {known?.homeName ?? "no town"} as {known?.role.ToString() ?? "nobody"}, not in the refuge {refuge.Label}");
            }
            finally
            {
                LivingWorldMod.Stored.figures = figures;
                Hand(home, f);
            }
        }

        private static PlanetTile noRoadTo;

        private static void NoRoadPostfix(PlanetTile destTile, ref bool __result) => __result &= destTile != noRoadTo;

        /// <summary>No road leads to the nearest town of their people: they go to the next one, not their own way.</summary>
        private static void RefugeBehindWater()
        {
            MethodInfo canReach = AccessTools.Method(typeof(WorldReachability), nameof(WorldReachability.CanReach), new[] { typeof(PlanetTile), typeof(PlanetTile) });
            foreach (FactionState s in Comp.livingStates)
            {
                Faction f = s.faction;
                if (f == null || !FactionNews.IsLive(Comp, f) || f.def.permanentEnemy) continue;
                Settlement home = Bridge.NearestSettlement(f, Home.Tile);
                if (home == null || Commissions.IssuerTown(home.ID, f) != home || !Reachable(home) || Sickness.Shut(Life(home))) continue;
                PlanetLayer layer = Territory.LayerOf(Home.Tile);
                Settlement near = Kin.NearestOwnTown(Home.Tile, layer, home.ID, f);
                if (near == null) continue;
                noRoadTo = near.Tile;
                Settlement next = null;
                WithPatch(canReach, null, nameof(NoRoadPostfix), () => next = Kin.NearestOwnTown(Home.Tile, layer, home.ID, f, reachable: true));
                if (next == null) continue;
                Expect(next != near, "precondition: the test did not close the road");
                Pawn p = Colonist(home);
                WalkOff(p);
                WorldParty party = Launched(p, home, HomewardReason.Home);
                WithPatch(canReach, null, nameof(NoRoadPostfix), () => Homeward.HomeGone(party, shut: false));
                Expect(party is { Destroyed: false } && party.Destination == next && Homeward.TripOf(p)?.townId == next.ID,
                    $"on the way to {party?.Destination?.Label ?? "nowhere"}, not to {next.Label}, the nearest with a road");
                Walk(p);
                BackWithTheirPeople(p, f);
                return;
            }
            throw new InvalidOperationException("no people with three towns in reach");
        }

        private static void PinPostfix(Pawn __instance) => Find.WorldPawns.ForcefullyKeptPawns.Add(__instance);

        /// <summary>Another mod told the world to keep them for ever before they set out: so it stands after the walk, at the town or on their own way.</summary>
        private static void Pinned()
        {
            (Faction f, Settlement town) = People(hostile: false);
            foreach (bool lost in new[] { false, true })
            {
                Pawn p = Colonist(town);
                WithPatch(AccessTools.Method(typeof(Pawn), nameof(Pawn.ExitMap)), null, nameof(PinPostfix), () => WalkOff(p));
                WorldParty party = Launched(p, town, HomewardReason.Home);
                HomewardTrip trip = Homeward.TripOf(p);
                if (trip == null) return;
                Expect(!Find.WorldPawns.ForcefullyKeptPawns.Contains(p), "in the world's list of the kept while aboard");
                if (lost)
                {
                    trip.retargets = Homeward.MaxRetargets;
                    Homeward.HomeGone(party, shut: false);
                }
                else Walk(p);
                BackWithTheirPeople(p, f, kept: true);
            }
        }

        /// <summary>A save on the road loaded without the party's kind: nobody is stranded aboard, the town's part is done the instant way, and
        /// nothing stands in the way of preparing the save for removal.</summary>
        private static void KindMissing()
        {
            (Faction f, Settlement town) = People(hostile: false);
            Pawn p = Colonist(town);
            WalkOff(p);
            WorldParty party = Launched(p, town, HomewardReason.Home);
            party.kind = null;
            AccessTools.Field(typeof(WorldParty), "unresolvedKindName").SetValue(party, "LW_Homeward");
            Expect(!party.BlocksPreparation, "the walker stands in the way of preparing for removal");
            List<string> told = Messages(() => party.StepForTest());
            Expect(party.Destroyed, "still held on the road");
            BackWithTheirPeople(p, f);
            Expect(told.Count(t => t == Text("LW_Left_Home", p, town)) == 1, "not told the instant way: " + string.Join(" | ", told));
            Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.FormerColonist }, "not taken in at once");
        }

        /// <summary>The ordinary limit of groups never refuses them, nor raids, traders and visitors coming to the colony: the first walker
        /// fills the map to the cap, the second still sets out.</summary>
        private static void FullMap()
        {
            (Faction f, Settlement town) = People(hostile: false);
            int cap = LivingWorldMod.Settings.maxParties;
            LivingWorldMod.Settings.maxParties = Math.Max(1, WorldParty.All.Count);
            try
            {
                Pawn first = Colonist(town);
                WalkOff(first);
                Launched(first, town, HomewardReason.Home);
                Expect(WorldParty.All.Count >= LivingWorldMod.Settings.maxParties, "precondition: the map is not full");
                Expect(Bridge.PartiesAllowed(f), "a full map refuses groups that concern the player");
                Expect(!PartyBudget.CanLaunchNpc() && !PartyBudget.CanLaunchPeaceful(), "a full map still launches traffic between towns");
                Pawn second = Colonist(town);
                WalkOff(second);
                Launched(second, town, HomewardReason.Home);
                Walk(first);
                Walk(second);
                BackWithTheirPeople(first, f);
                BackWithTheirPeople(second, f);
            }
            finally { LivingWorldMod.Settings.maxParties = cap; }
        }

        /// <summary>The ordinary limit never refuses the colony's envoys, mercenaries and colonists abroad either; the hard stop does.</summary>
        private static void OwnAtFullMap()
        {
            (Faction f, Settlement town) = People(hostile: false);
            FactionState fs = Comp.StateFor(f);
            (int cap, int envoyTick) = (LivingWorldMod.Settings.maxParties, fs.lastPlayerEnvoyTick);
            Pawn fighter = null;
            for (int i = 0; i < 12 && !(Mercenaries.CanGo(fighter) && Abroad.CanSend(fighter, true)); i++) fighter = Colonist(town);
            var senders = new (string what, Func<WorldParty> send)[]
            {
                ("an envoy", () => PlayerDiplomacy.Send(f, EnvoyMission.PlayerPeace, dest: town)),
                ("a mercenary", () => Mercenaries.Hire(fighter, f, town, 250)),
                ("a colonist abroad", () => Abroad.Send(fighter, town, EnvoyMission.PlayerHomeguard)),
            };
            try
            {
                foreach ((string what, Func<WorldParty> send) in senders)
                    foreach (bool stop in new[] { true, false })
                    {
                        fs.lastPlayerEnvoyTick = FactionState.Never;
                        LivingWorldMod.Settings.maxParties = stop ? 0 : Math.Max(1, WorldParty.All.Count);
                        Expect(PartyBudget.PlayerBlocker() == null != stop, $"{what}: the desk says '{PartyBudget.PlayerBlocker()}' at {WorldParty.All.Count} groups of {LivingWorldMod.Settings.maxParties}");
                        WorldParty party = send();
                        Expect(party == null == stop, stop ? $"{what} past the hard stop" : $"a full map refused {what}");
                        LivingWorldMod.Settings.maxParties = cap;
                        party?.RecoverPassengers(Home);
                        Expect(fighter.Spawned, $"the colonist is not back from {what}");
                    }
            }
            finally { (LivingWorldMod.Settings.maxParties, fs.lastPlayerEnvoyTick) = (cap, envoyTick); }
        }

        /// <summary>Five times the cap: the instant way of before, and the town's part at once.</summary>
        private static void HardStop()
        {
            (Faction f, Settlement town) = People(hostile: false);
            int cap = LivingWorldMod.Settings.maxParties;
            LivingWorldMod.Settings.maxParties = 0;
            try
            {
                Expect(!Bridge.PartiesAllowed(f), "the hard stop lets groups through");
                Pawn p = Colonist(town);
                ClearNews(town);
                List<string> told = Messages(() => WalkOff(p));
                Expect(Homeward.TripOf(p) == null, "a trip past the hard stop");
                BackWithTheirPeople(p, f);
                Expect(told.Count(t => t == Text("LW_Left_Home", p, town)) == 1, "not told the instant way: " + string.Join(" | ", told));
                Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.FormerColonist }, "not taken in at once");
            }
            finally { LivingWorldMod.Settings.maxParties = cap; }
        }

        private static void PartiesOff()
        {
            (Faction f, Settlement town) = People(hostile: true);
            bool on = LivingWorldMod.Settings.worldParties;
            LivingWorldMod.Settings.worldParties = false;
            try
            {
                Pawn p = Captive(f);
                ClearNews(town);
                int released = Count(LWChronicleDefOf.LW_PrisonerReleased);
                ReleaseAndWalkOff(p);
                Expect(Homeward.TripOf(p) == null, "a trip with parties off");
                Expect(Prisoners.RecordOf(p) == null && Count(LWChronicleDefOf.LW_PrisonerReleased) == released + 1, "the release was not booked at the edge");
                BackWithTheirPeople(p, f);
                Expect(Life(town).captiveNews == CaptiveNews.Released, $"the town heard {Life(town).captiveNews}, not of the release at once");
                Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.Freed }, "not remembered as freed at once");
                Pawn paid = Paid(f);
                ToEdge(paid);
                BackWithTheirPeople(paid, f);
                Expect(Life(town).captiveNews == CaptiveNews.Ransomed, "no return at the edge with marches off");
            }
            finally { LivingWorldMod.Settings.worldParties = on; }
        }

        /// <summary>Another mod (They Remember) gives a released person a new people at the map's edge: the release is still booked against the
        /// record's own people, they are no figure of a town they are not of, and nobody walks for them.</summary>
        private static void ChangedSides()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Faction other = Comp.livingStates.Select(s => s.faction).FirstOrDefault(x => x != null && x != f && FactionNews.IsLive(Comp, x) && !x.def.permanentEnemy);
            if (other == null) throw new InvalidOperationException("no second people");
            Pawn p = Captive(f);
            ClearNews(town);
            int released = Count(LWChronicleDefOf.LW_PrisonerReleased);
            float grudge = Diplomacy.GrudgeAgainst(Comp.StateFor(f), Faction.OfPlayer);
            p.guest.Released = true;
            Patch_Pawn_ExitMap_Homeward.Prefix(p, out bool state);
            Expect(state, "the exit did not see a released prisoner");
            // What the game does in ExitMap, with the side change of that mod at the edge.
            p.DeSpawn();
            p.guest.SetGuestStatus(null);
            p.guest.Released = false;
            p.SetFaction(other);
            Find.WorldPawns.PassToWorld(p);
            Patch_Pawn_ExitMap_Homeward.Postfix(p, state);
            Patch_Pawn_ExitMap_Homeward.Finalizer(p);
            Expect(Homeward.TripOf(p) == null, "a walk for someone who changed sides");
            Expect(Prisoners.RecordOf(p) == null, "the record survived the edge");
            Expect(Count(LWChronicleDefOf.LW_PrisonerReleased) == released + 1, "the release was not booked");
            Expect(Diplomacy.GrudgeAgainst(Comp.StateFor(f), Faction.OfPlayer) <= grudge, "the grudge did not ease");
            Expect(Life(town).captiveNews == CaptiveNews.Released, $"the town heard {Life(town).captiveNews}");
            Expect(Figures.Of(p) == null, "a known person of a town whose people they are not");
            Expect(p.Faction == other && Find.WorldPawns.Contains(p), "the side change was undone");
            Prisoners.DailyCheck(Comp);
            Expect(Count(LWChronicleDefOf.LW_PrisonerReleased) == released + 1, "the daily step booked the release again");

            Pawn paid = Paid(f);
            ClearNews(town);
            float before = Life(town).garrison;
            sideAtEdge = other;
            try { WithPatch(AccessTools.Method(typeof(Pawn), nameof(Pawn.ExitMap)), null, nameof(SideChangePostfix), () => ToEdge(paid)); }
            finally { sideAtEdge = null; }
            Expect(paid.Faction == other && Find.WorldPawns.Contains(paid) && Homeward.TripOf(paid) == null
                && Life(town).captiveNews == CaptiveNews.None && Life(town).garrison == before, "the paying town claimed someone who changed sides");
            Expect(Figures.Of(paid) is { role: FigureRole.Ransomed, status: FigureStatus.Gone }, $"still one of the paying town's people: {Figures.Of(paid)?.status.ToString() ?? "nobody"}");
        }

        private static Faction sideAtEdge;

        private static void SideChangePostfix(Pawn __instance)
        {
            if (sideAtEdge != null && __instance.Faction != sideAtEdge) __instance.SetFaction(sideAtEdge);
        }

        /// <summary>The same for a colonist who gave up, in the real exit with another mod's patch on it: of another people when the exit is over,
        /// they neither walk for the old town nor are told of there.</summary>
        private static void LeaverChangedSides()
        {
            (Faction f, Settlement town) = People(hostile: false);
            Faction other = Comp.livingStates.Select(s => s.faction).FirstOrDefault(x => x != null && x != f && FactionNews.IsLive(Comp, x) && !x.def.permanentEnemy);
            if (other == null) throw new InvalidOperationException("no second people");
            Pawn p = Colonist(town);
            ClearNews(town);
            int entries = Count(LWChronicleDefOf.LW_ColonistWentHome);
            sideAtEdge = other;
            List<string> told = null;
            try { WithPatch(AccessTools.Method(typeof(Pawn), nameof(Pawn.ExitMap)), null, nameof(SideChangePostfix), () => told = Messages(() => WalkOff(p))); }
            finally { sideAtEdge = null; }
            Expect(p.Faction == other && Find.WorldPawns.Contains(p), $"the side change was undone: of {p.Faction?.Name ?? "nobody"}");
            Expect(Homeward.TripOf(p) == null, "a walk for the people they left");
            Expect(told != null && !told.Any(t => t.Contains(town.Label)), "the old town was told of: " + string.Join(" | ", told ?? new List<string>()));
            Expect(Figures.Of(p) == null && Count(LWChronicleDefOf.LW_ColonistWentHome) == entries && Life(town).captiveNews == CaptiveNews.None, "taken in by the town of the people they left");
        }

        /// <summary>A prisoner who breaks out walks off unreleased: an escape, as before, and no party (slice 2).</summary>
        private static void Escaped()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn p = Captive(f);
            int released = Count(LWChronicleDefOf.LW_PrisonerReleased);
            WalkOff(p);
            Expect(Homeward.TripOf(p) == null && !WorldParty.All.Any(x => Homeward.Is(x) && x.Passengers.Contains(p)), "an escape became a walk home");
            Expect(Prisoners.RecordOf(p) == null && Count(LWChronicleDefOf.LW_PrisonerReleased) == released, "an escape was credited as a release");
            Expect(Find.WorldPawns.Contains(p), "not in the world's list");
            Remembered(p, FigureRole.Escaped, town, 0, Treatment.Unknown, null);
        }

        /// <summary>Released, but carried over the edge by one of their own: they stand on no map then, so nobody walks, and the release is booked all the same.</summary>
        private static void CarriedOut()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn p = Captive(f);
            ClearNews(town);
            int released = Count(LWChronicleDefOf.LW_PrisonerReleased);
            p.guest.Released = true;
            p.DeSpawn();
            WalkOff(p);
            Expect(Homeward.TripOf(p) == null && Find.WorldPawns.Contains(p), "a walk for someone who left no map");
            Expect(Prisoners.RecordOf(p) == null && Count(LWChronicleDefOf.LW_PrisonerReleased) == released + 1, "the release was not booked at the edge");
            Expect(Life(town).captiveNews == CaptiveNews.Released, $"the town heard {Life(town).captiveNews}");
        }

        /// <summary>Someone of fifteen walks home like anyone, and is a freed captive there: never a hostage on the way, never a warlord at home.</summary>
        private static void Minor()
        {
            (Faction f, Settlement town) = People(hostile: true);
            Pawn p = Captive(f, age: 15f);
            Expect(Prisoners.RecordOf(p).lw_kind == HostageKind.None, $"a hostage of fifteen ({Prisoners.RecordOf(p).lw_kind})");
            ReleaseAndWalkOff(p);
            Launched(p, town, HomewardReason.Released);
            Walk(p);
            BackWithTheirPeople(p, f);
            Expect(!LivingWorldMod.Settings.figures || Figures.Of(p)?.role == FigureRole.Freed, $"at home as {Figures.Of(p)?.role.ToString() ?? "nobody"}");
            Comp.figures.RemoveAll(x => x.pawn == p);
            Figures.ResetCache();
            Expect(Figures.Register(p, FigureRole.Warlord, town) == null, "a warlord of fifteen in the town they came back to");
        }

        /// <summary>A save prepared for removing the mod: nothing of ours, as before.</summary>
        private static void Removal()
        {
            (Faction f, Settlement town) = People(hostile: false);
            Pawn p = Colonist(town);
            Comp.preparedForRemoval = true;
            try
            {
                List<string> told = Messages(() => WalkOff(p));
                Expect(Homeward.TripOf(p) == null && Find.WorldPawns.Contains(p) && p.Faction is { IsPlayer: false }, $"not what the game does: of {p.Faction?.Name ?? "nobody"}");
                Expect(!told.Any(t => t.Contains(town.Label)) && Figures.Of(p) == null, "a word or a known person of ours");
            }
            finally { Comp.preparedForRemoval = false; }
        }

        /// <summary>Plan agencyremoval: someone is on the road when the save is prepared for removing the mod. The result, called after the preparation,
        /// tells what is wrong with them; <paramref name="info"/> names them to tools/removal-probe, which looks for them in the game without the mod.
        /// Not of the held town's peoples: the probe makes that town's defenders, and the game may take them from the world's people.</summary>
        internal static Func<IEnumerable<string>> RemovalWalker(List<string> bad, out string info, params Faction[] notOf)
        {
            info = "";
            Settlement town = Comp.livingStates.Select(s => s.faction).Where(f => f != null && !notOf.Contains(f) && FactionNews.IsLive(Comp, f) && !f.def.permanentEnemy)
                .Select(f => Bridge.NearestSettlement(f, Home.Tile)).FirstOrDefault(t => t != null && Commissions.IssuerTown(t.ID, t.Faction) == t && Reachable(t) && !Sickness.Shut(Life(t)));
            Pawn p = town == null ? null : Colonist(town);
            if (p != null)
            {
                // The game keeps whoever ever was a colonist by this record; without a day in it, it clears them out like any stranger.
                p.records.RecordsTickMothballed(GenDate.TicksPerDay);
                if (!PawnUtility.EverBeenColonistOrTameAnimal(p)) bad.Add("removal: the walker has no time as a colonist");
                WalkOff(p);
            }
            WorldParty party = Homeward.PartyOf(Homeward.TripOf(p));
            if (party == null || !party.Passengers.Contains(p))
            {
                bad.Add("removal: nobody walks home when the save is prepared");
                return () => Enumerable.Empty<string>();
            }
            (int id, string name) = (p.thingIDNumber, p.Name.ToStringFull);
            info = $"\nwalkerPawn={id}\n";
            return () =>
            {
                var wrong = new List<string>();
                List<Pawn> found = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Where(x => x.thingIDNumber == id).ToList();
                if (found.Count != 1 || found[0] != p || p.Dead || p.Discarded || p.Name.ToStringFull != name || !Find.WorldPawns.Contains(p))
                    wrong.Add($"removal: the walker {name} is {found.Count} times among the game's people after the preparation (dead {p.Dead}, discarded {p.Discarded}, in the world's list {Find.WorldPawns.Contains(p)})");
                if (!party.Destroyed || Homeward.TripOf(p) != null) wrong.Add("removal: the walk is still there after the preparation");
                return wrong;
            };
        }

        // ---- the save ----

        private static void StageLeaving()
        {
            (Faction f, Settlement town) = People(hostile: false);
            Pawn p = Paid(f);
            (leavingId, leavingTown) = (p.thingIDNumber, town.ID);
            ToEdge(p, firstStep: true);
            Leaving(p);
            Pawn held = Paid(f), fallen = Paid(f);
            held.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            fallen.health.AddHediff(HediffDefOf.Anesthetic);
            (heldId, fallenId) = (held.thingIDNumber, fallen.thingIDNumber);
            Notices(held, "LW_Homeward_HeldAgain");
            Notices(fallen, "LW_Homeward_Fell");
            (paidSilver, paidGoodwill) = (Demands.ColonySilver(Home), f.GoodwillWith(Faction.OfPlayer));
            Figures.Of(p).treated = Treatment.Badly;
            leavingLine = Figures.HeldLine(Figures.Of(p));
        }

        private static void ReloadedLeaving()
        {
            Pawn p = Home.mapPawns.AllPawnsSpawned.Single(x => x.thingIDNumber == leavingId);
            mine.Add(p);
            Pawn held = Home.mapPawns.AllPawnsSpawned.Single(x => x.thingIDNumber == heldId);
            Pawn fallen = Home.mapPawns.AllPawnsSpawned.Single(x => x.thingIDNumber == fallenId);
            mine.Add(held);
            mine.Add(fallen);
            Homeward.DailyCheck(Comp);
            Expect(!held.guest.Released && fallen.Downed && fallen.guest.Released, "the interruption changed on reload");
            Notices(p, "LW_Homeward_Leaving");
            Notices(held, "LW_Homeward_HeldAgain");
            Notices(fallen, "LW_Homeward_Fell");
            var town = (Settlement)LivingWorldComponent.WorldObjectById(leavingTown);
            Leaving(p);
            ToEdge(p);
            Launched(p, town, HomewardReason.Ransomed);
            Expect(Demands.ColonySilver(Home) == paidSilver && town.Faction.GoodwillWith(Faction.OfPlayer) == paidGoodwill, "paid again on reload or exit");
            Expect(Figures.Of(p) is { role: FigureRole.Ransomed, treated: Treatment.Badly } known && known.homeId == town.ID && Figures.HeldLine(known) == leavingLine,
                $"remembered as '{(Figures.Of(p) is { } other ? Figures.HeldLine(other) : null)}', before the save as '{leavingLine}'");
            Walk(p);
            BackWithTheirPeople(p, town.Faction);
        }

        private static void Stage()
        {
            (Faction f, Settlement town) = People(hostile: false);
            Pawn p = Colonist(town);
            WalkOff(p);
            WorldParty party = Launched(p, town, HomewardReason.Home);
            (walkerId, partyId) = (p.thingIDNumber, party?.ID ?? -1);
            FriendsOfTheirs()?.Add(walkerId);
        }

        /// <summary>A known captive over the save, already turned away from a home another people holds.</summary>
        private static void StageKnown()
        {
            (Faction f, Settlement home, Faction taker) = TwoTowns(not: People(hostile: false).people);
            Pawn p = Captive(f, home);
            knownId = p.thingIDNumber;
            ReleaseAndWalkOff(p);
            Launched(p, home, HomewardReason.Released);
            (takenId, ownerId) = (home.ID, f.loadID);
            Hand(home, taker);
            Expect(Turned(p, home)?.Faction == f, "no refuge before the save");
        }

        /// <summary>The way to the refuge goes on after the load, and they are known there.</summary>
        private static void ReloadedKnown()
        {
            Faction f = Comp.FactionById(ownerId);
            var home = LivingWorldComponent.WorldObjectById(takenId) as Settlement;
            try
            {
                HomewardTrip trip = Comp.lw_homeward?.Find(t => t.pawn?.thingIDNumber == knownId) ?? throw new InvalidOperationException("the trip is gone after the reload");
                mine.Add(trip.pawn);
                Expect(home != null && home.Faction != f && trip.townId != takenId && trip.retargets == 1, $"the trip goes to town {trip.townId} after {trip.retargets} turns");
                AtRefuge(trip.pawn, f, LivingWorldComponent.WorldObjectById(trip.townId) as Settlement, ransomed: false);
            }
            finally { if (home != null && f != null) Hand(home, f); }
        }

        /// <summary>Whom They Remember knows as freed and a friend of the colony; null without that mod.</summary>
        private static HashSet<int> FriendsOfTheirs()
        {
            if (ModLister.GetActiveModWithIdentifier(TheyRememberCompat.PackageId, ignorePostfix: true) == null) return null;
            object memory = AccessTools.PropertyGetter("TheyRemember.Memory:Get").Invoke(null, null);
            return (HashSet<int>)AccessTools.Field(memory.GetType(), "freedAsFriend").GetValue(memory);
        }

        /// <summary>Saved on the road: the same party with the same person aboard after the load, and the arrival as if nothing had happened.</summary>
        private static void Reloaded()
        {
            reloaded = true;
            HomewardTrip trip = Comp.lw_homeward?.Find(t => t.pawn?.thingIDNumber == walkerId);
            if (trip == null) throw new InvalidOperationException("the trip is gone after the reload");
            Pawn p = trip.pawn;
            mine.Add(p);
            WorldParty party = Homeward.PartyOf(trip);
            Expect(party != null && party.ID == partyId && party.Passengers.Contains(p) && !Find.WorldPawns.Contains(p), "the party or the person aboard is not the same after the reload");
            Expect(trip.reason == HomewardReason.Home && LivingWorldComponent.WorldObjectById(trip.townId) is Settlement, "the trip lost its words");
            Expect(FriendsOfTheirs()?.Contains(walkerId) != false, "They Remember forgot the friend on the road with the load");
            Settlement town = LivingWorldComponent.WorldObjectById(trip.townId) as Settlement;
            if (town == null) return;
            ClearNews(town);
            List<string> told = Messages(() => Walk(p));
            BackWithTheirPeople(p, town.Faction, kept: FriendsOfTheirs() != null); // They Remember keeps its friends in the world for ever
            Expect(told.Count(t => t == Text("LW_Homeward_Arrived", p, town)) == 1, "not told once after the reload: " + string.Join(" | ", told));
            Expect(!LivingWorldMod.Settings.figures || Figures.Of(p) is { role: FigureRole.FormerColonist, Available: true }, "not taken in after the reload");
            Expect(FriendsOfTheirs()?.Contains(walkerId) != false, "They Remember forgot the friend on arrival");
            if (FriendsOfTheirs() != null) Log.Message($"[LivingWorld:test] homeward: They Remember still knows walker {walkerId} as a friend: {FriendsOfTheirs().Contains(walkerId)}");
        }
    }
}
