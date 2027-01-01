using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Arrivals that wait out a quarrel (specs/arrivals.md), cases A1-A12 and A14-A18 (plan arrivals; A13 in hospitality; R in agencyremoval). Each case builds its own pair of
    /// factions (F arriving, B the blocker) and parties, runs in <see cref="ArrivalCase"/> inside one <see cref="Isolation"/>, and puts back what it touched (relations,
    /// settings, counters, the trader queue); what it spawned goes (<see cref="AidMark"/>). A12 straddles the halfway reload and keeps everything by id and value.
    /// </summary>
    public static partial class BridgeChecks
    {
        private const string ArrivalTag = "[LivingWorld:test] arrivals ";
        private static bool arrivalStarted;
        private static int arrivalRan, arrivalFailed;
        private static readonly List<string> arrivalProblems = new List<string>();
        private static readonly List<string> arrivalSkips = new List<string>();
        private static List<string> arrNow;
        private static string arrSkipNow;
        private static HashSet<int> arrLordsBefore = new HashSet<int>();
        private static readonly List<Action> arrUndo = new List<Action>();

        /// <summary>A relation's two fields as they were before a case changed them (by faction load id: good across a reload).</summary>
        private readonly struct ArrRel
        {
            public readonly int a, b, goodwill;
            public readonly FactionRelationKind kind;

            public ArrRel(int a, int b, int goodwill, FactionRelationKind kind)
            {
                this.a = a;
                this.b = b;
                this.goodwill = goodwill;
                this.kind = kind;
            }
        }

        private static readonly List<ArrRel> arrRelations = new List<ArrRel>();

        private static readonly MethodInfo ArrArriveMethod = AccessTools.Method(typeof(WorldParty), "Arrive");
        private static readonly MethodInfo ArrIntervalMethod = AccessTools.Method(typeof(WorldParty), "TickInterval");
        private static readonly AccessTools.FieldRef<WorldParty, bool> ArrNeedsPath = AccessTools.FieldRefAccess<WorldParty, bool>("needsPath");
        private static readonly FieldInfo ArrRandSeed = typeof(Rand).GetField("seed", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo ArrRandIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        private static int ArrivalExpected => AutoTest.Plan == "arrivals" ? 17 : 1;

        private static int ArrTick => Find.TickManager.TicksGame;

        private static void ArrOk(bool ok, string what)
        {
            if (!ok) arrNow.Add(what);
        }

        /// <summary>A precondition the case names (not a failure): <c>a lord already blocks F</c>, <c>worker not swapped</c>, <c>no Hospitality</c>.</summary>
        private static void ArrSkip(string why) => arrSkipNow = why;

        // ---- Registration, the driver ----

        private static void ArrivalRegister()
        {
            AutoTest.DailyMetrics.Add(() => ArrivalHolds.Summary());
            if (AutoTest.Plan != "arrivals" && AutoTest.Plan != "hospitality") return;
            AutoTest.Hourly.Add(ArrivalHourly);
            AutoTest.Checks.Add(ArrivalChecks);
            if (AutoTest.Plan != "arrivals") return;
            AutoTest.BeforeSave.Insert(0, ArrivalBeforeSave);
            AutoTest.AfterReload.Add(ArrivalAfterReload);
        }

        private static void ArrivalHourly()
        {
            if (arrivalStarted || ArrTick <= GenDate.TicksPerHour * 4 || AidComp.lastDailyTick < 0) return;
            Map map = Find.AnyPlayerHomeMap;
            if (map == null) return;
            arrivalStarted = true;
            var factions = new List<Faction>();
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                if (FactionState.IsSimulated(f)) factions.Add(f);
            BridgeStats stats = BridgeStats.Take();
            Isolation isolation = Isolation.Take(map, factions);
            try
            {
                if (AutoTest.Plan == "arrivals")
                {
                    ArrivalCase(map, "A1", () => A1Predicate(map));
                    ArrivalCase(map, "A2", () => A2Begins(map));
                    ArrivalCase(map, "A2 ask", () => A2Ask(map));
                    ArrivalCase(map, "A3", () => A3Idempotent(map));
                    ArrivalCase(map, "A4", () => A4WayClears(map));
                    ArrivalCase(map, "A5", () => A5RunsOut(map));
                    ArrivalCase(map, "A6", () => A6SendHome(map));
                    ArrivalCase(map, "A7", () => A7Guards(map));
                    ArrivalCase(map, "A8", () => A8Visitors(map));
                    ArrivalCase(map, "A9", () => A9PartyGoes(map));
                    ArrivalCase(map, "A10", () => A10ColonyMoved(map));
                    ArrivalCase(map, "A11", () => A11Legibility(map));
                    ArrivalCase(map, "A14", () => A14KeptAway(map));
                    ArrivalCase(map, "A15", () => A15WalledPocket(map));
                    ArrivalCase(map, "A16", () => A16GoodwillSpent(map));
                    ArrivalCase(map, "A17", () => A17Defeated(map));
                    ArrivalCase(map, "A18", () => A18HeldRuler(map));
                }
                else ArrivalCase(map, "A13", () => A13Hospitality(map));
            }
            finally
            {
                string touched = isolation.Restore();
                if (touched != null) arrivalProblems.Add("arrivals isolation: " + touched);
                CloseCounters(stats, arrivalProblems, "arrivals");
            }
        }

        /// <summary>One case: a throw is that case's failure; relations, settings and counters go back, what it spawned goes, the trader queue is as it was.</summary>
        private static void ArrivalCase(Map map, string name, Action run)
        {
            var mark = AidMark.Take(map);
            List<QueuedIncident> queue = QueueList.ToList();
            arrLordsBefore = new HashSet<int>(map.lordManager.lords.Select(l => l.loadID));
            arrNow = new List<string>();
            arrSkipNow = null;
            arrUndo.Clear();
            ArrUndoStatics();
            try
            {
                run();
            }
            catch (Exception e)
            {
                arrNow.Add("threw " + (e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e));
            }
            ArrFinish(map, name, mark, queue);
        }

        /// <summary>The counters and statics a case moves, put back by the undo list: the arrival counters, the visit counters, the failure switch.</summary>
        private static void ArrUndoStatics()
        {
            (int held, int entered, int gaveUp, int sentHome, int lost) = (ArrivalHolds.StatHeld, ArrivalHolds.StatEntered, ArrivalHolds.StatGaveUp, ArrivalHolds.StatSentHome, ArrivalHolds.StatLost);
            (int visits, int lords) = (Bridge.StatVisitsArrived, Bridge.StatVisitLords);
            bool setting = LivingWorldMod.Settings.arrivalHolds, figures = LivingWorldMod.Settings.figures;
            arrUndo.Add(() =>
            {
                (ArrivalHolds.StatHeld, ArrivalHolds.StatEntered, ArrivalHolds.StatGaveUp, ArrivalHolds.StatSentHome, ArrivalHolds.StatLost) = (held, entered, gaveUp, sentHome, lost);
                (Bridge.StatVisitsArrived, Bridge.StatVisitLords) = (visits, lords);
                LivingWorldMod.Settings.arrivalHolds = setting;
                LivingWorldMod.Settings.figures = figures;
                Bridge.TestFailNextTrade = false;
            });
        }

        private static void ArrFinish(Map map, string name, AidMark mark, List<QueuedIncident> queue)
        {
            try
            {
                mark.Cleanup(map);
                List<QueuedIncident> list = QueueList;
                list.Clear();
                list.AddRange(queue);
            }
            catch (Exception e)
            {
                arrNow.Add("cleanup threw " + e.Message);
            }
            for (int i = arrUndo.Count - 1; i >= 0; i--)
            {
                try
                {
                    arrUndo[i]();
                }
                catch (Exception e)
                {
                    arrNow.Add("undo threw " + e.Message);
                }
            }
            arrUndo.Clear();
            ArrRestoreRelations();
            ArrDone(name, arrNow, arrSkipNow);
        }

        private static void ArrDone(string name, List<string> problems, string skip)
        {
            arrivalRan++;
            if (problems.Count > 0)
            {
                arrivalFailed++;
                string text = string.Join("; ", problems);
                arrivalProblems.Add($"arrivals {name}: {text}");
                Log.Message($"{ArrivalTag}{name}: FAIL {text}");
            }
            else if (skip != null)
            {
                arrivalSkips.Add($"{name} ({skip})");
                Log.Message($"{ArrivalTag}{name}: SKIP {skip}");
            }
            else Log.Message($"{ArrivalTag}{name}: PASS");
        }

        private static IEnumerable<string> ArrivalChecks()
        {
            if (AutoTest.Plan != "arrivals" && AutoTest.Plan != "hospitality") yield break;
            int expected = ArrivalExpected;
            Log.Message($"[LivingWorld:test] arrivals cases={arrivalRan}/{expected}, {arrivalProblems.Count} problems");
            if (arrivalRan < expected) yield return $"arrivals cases={arrivalRan}/{expected}" + (arrivalStarted ? "" : " (they never ran)");
            foreach (string p in arrivalProblems) yield return p;
            foreach (string s in arrivalSkips)
                if (!s.Contains("(a lord already blocks F)") && !s.Contains("(worker not swapped)") && !s.Contains("(no Hospitality)")) yield return "arrivals " + s + ": skipped";
        }

        // ---- Relations (by faction load id) ----

        private static Faction ArrFaction(int loadId) => Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == loadId);

        /// <summary>Both directions of a relation set to <paramref name="kind"/> and <paramref name="goodwill"/>, fields only (nothing is announced); the values before are kept for <see cref="ArrRestoreRelations"/>.</summary>
        private static void ArrSetRelation(Faction a, Faction b, FactionRelationKind kind, int goodwill)
        {
            foreach ((Faction x, Faction y) in new[] { (a, b), (b, a) })
                arrRelations.Add(new ArrRel(x.loadID, y.loadID, x.RelationWith(y).baseGoodwill, x.RelationWith(y).kind));
            FactionRelation ab = a.RelationWith(b), ba = b.RelationWith(a);
            ab.baseGoodwill = ba.baseGoodwill = goodwill;
            ab.kind = ba.kind = kind;
        }

        /// <summary>The relations as they were before the first change, last change first.</summary>
        private static void ArrRestoreRelations() => ArrUndoRelations(0);

        // ---- Fixtures ----

        private sealed class ArrPair
        {
            public Map map;
            public Faction F, B;
            public Settlement FTown;
            public TraderKindDef kind;
        }

        /// <summary>F (arriving) and B (the blocker): simulated, not defeated, not permanent enemies, each with an active town; F sends caravans (a kind without a permit, not a slaver's) and visitors.
        /// Both neutral to the colony, enemies of each other. Null: no pair (a problem), or <paramref name="blocked"/> (a lord already blocks F: the case's SKIP).</summary>
        private static ArrPair ArrMakePair(Map map, out bool blocked)
        {
            blocked = false;
            LivingWorldComponent comp = AidComp;
            List<Faction> usable = comp.factionStates
                .Where(s => s.faction != null && !s.faction.defeated && !s.faction.IsPlayer && !s.faction.Hidden && !s.faction.def.permanentEnemy && FactionState.IsSimulated(s.faction) && s.settlements.Any(t => t.Active))
                .Select(s => s.faction).OrderBy(f => f.loadID).ToList();
            bool tried = false;
            foreach (Faction f in usable)
            {
                TraderKindDef kind = f.def.caravanTraderKinds?.FirstOrDefault(k => k.permitRequiredForTrading == null && k.TitleRequiredToTrade == null && k.category != "Slaver" && (k.faction == null || k.faction == f.def));
                if (kind == null || !Bridge.CanSendVisitors(f)) continue;
                // A lord that already blocks F (a natural visit of B at this hour, say) spoils only that pair: the next B, the next F get their turn, relations put back between tries.
                foreach (Faction b in usable.Where(x => x != f))
                {
                    tried = true;
                    int mark = arrRelations.Count;
                    ArrSetRelation(f, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
                    ArrSetRelation(b, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
                    ArrSetRelation(f, b, FactionRelationKind.Hostile, -80);
                    if (NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, f))
                    {
                        blocked = true;
                        ArrUndoRelations(mark);
                        continue;
                    }
                    blocked = false;
                    Settlement town = comp.StateFor(f).settlements.First(t => t.Active).Settlement;
                    return new ArrPair { map = map, F = f, B = b, FTown = town, kind = kind };
                }
            }
            if (blocked) ArrSkip("a lord already blocks F");
            else if (!tried) arrNow.Add($"no pair of simulated factions with a town each, F with a caravan kind and visitors ({usable.Count} usable)");
            return null;
        }

        /// <summary>The relations changed since the record had <paramref name="mark"/> entries, put back (last change first) and forgotten.</summary>
        private static void ArrUndoRelations(int mark)
        {
            for (int i = arrRelations.Count - 1; i >= mark; i--)
            {
                ArrRel r = arrRelations[i];
                Faction x = ArrFaction(r.a), y = ArrFaction(r.b);
                if (x == null || y == null) continue;
                FactionRelation rel = x.RelationWith(y);
                rel.baseGoodwill = r.goodwill;
                rel.kind = r.kind;
            }
            arrRelations.RemoveRange(mark, arrRelations.Count - mark);
        }

        private static Faction ArrThird(ArrPair pair)
        {
            Faction c = Find.FactionManager.AllFactionsListForReading
                .Where(x => !x.IsPlayer && !x.Hidden && x != pair.F && x != pair.B && x.def.humanlikeFaction && !x.def.permanentEnemy)
                .OrderBy(x => x.loadID).FirstOrDefault();
            if (c == null) arrNow.Add("no third faction in the world");
            return c;
        }

        /// <summary>A lord of <paramref name="x"/> on the map as a visit would make it: one pawn, a fixed duration (no draw), figures off and fresh unrelated pawns for the call.</summary>
        private static Lord ArrLord(Map map, Faction x)
        {
            bool figures = LivingWorldMod.Settings.figures, fresh = Patch_PawnGenerator_FreshUnrelated.On;
            LivingWorldMod.Settings.figures = false;
            if (!fresh) Patch_PawnGenerator_FreshUnrelated.Enable();
            try
            {
                Pawn pawn = TestPeople.New(x.RandomPawnKind(), x);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                return LordMaker.MakeNewLord(x, new LordJob_VisitColony(x, map.Center, 60000), map, new List<Pawn> { pawn });
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
                if (!fresh) Patch_PawnGenerator_FreshUnrelated.Disable();
            }
        }

        /// <summary>The lord's people gone: nothing of it blocks <paramref name="f"/> any more (asserted).</summary>
        private static void ArrClear(Map map, Lord lord, Faction f)
        {
            foreach (Pawn p in lord.ownedPawns.ToList())
                if (!p.Destroyed) p.Destroy();
            ArrOk(!NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, f), "a lord still blocks the faction after its people were removed");
        }

        private static WorldParty ArrMerchants(ArrPair pair, bool forced = false, bool onColony = true)
        {
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Merchants, pair.F, pair.FTown, pair.map.Parent);
            p.deferredDef = IncidentDefOf.TraderCaravanArrival;
            p.deferredParms = new IncidentParms { target = pair.map, faction = pair.F, traderKind = pair.kind, points = 300f, forced = forced };
            if (onColony) p.Tile = pair.map.Tile;
            return p;
        }

        private static WorldParty ArrVisitors(ArrPair pair)
        {
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Visitors, pair.F, pair.FTown, pair.map.Parent);
            p.deferredDef = IncidentDefOf.VisitorGroup;
            p.deferredParms = new IncidentParms { target = pair.map, faction = pair.F, points = 80f };
            p.Tile = pair.map.Tile;
            return p;
        }

        /// <summary>B's lord (unless <paramref name="lord"/> is false), the party, one Arrive, asserted Waiting. Null (and a problem) when it did not wait.</summary>
        private static WorldParty ArrHeld(ArrPair pair, bool visitors = false, bool forced = false, bool lord = true)
        {
            if (lord) ArrLord(pair.map, pair.B);
            WorldParty p = visitors ? ArrVisitors(pair) : ArrMerchants(pair, forced);
            ArrArrive(p);
            if (p.Destroyed || p.holdState != ArrivalHold.Waiting)
            {
                arrNow.Add($"the party did not wait at the colony ({(p.Destroyed ? "destroyed" : p.holdState.ToString())})");
                return null;
            }
            return p;
        }

        private static void ArrArrive(WorldParty p)
        {
            bool figures = LivingWorldMod.Settings.figures;
            LivingWorldMod.Settings.figures = false;
            try
            {
                ArrArriveMethod.Invoke(p, null);
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
            }
        }

        /// <summary>One <c>TickInterval</c>. <paramref name="delta"/> 1 cannot finish a tile's cost (a path is planned with a full one), so a party that should not move needs a delta of a day or more for its "did not step" assert to be able to fail.</summary>
        private static void ArrInterval(WorldParty p, int delta = 1)
        {
            bool figures = LivingWorldMod.Settings.figures;
            LivingWorldMod.Settings.figures = false;
            try
            {
                ArrIntervalMethod.Invoke(p, new object[] { delta });
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
            }
        }

        private static List<ChoiceLetter_ArrivalHold> ArrLetters(WorldParty p) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_ArrivalHold>().Where(l => l.partyId == p.ID).ToList();

        private static List<Lord> ArrFLords(Map map, Faction f) => map.lordManager.lords.Where(l => l.faction == f && !arrLordsBefore.Contains(l.loadID)).ToList();

        private static List<Message> ArrLive => (List<Message>)LiveMessagesField.GetValue(null);

        private static HashSet<Message> ArrMessageMark() => new HashSet<Message>(ArrLive);

        private static List<string> ArrMessagesSince(HashSet<Message> mark) => ArrLive.Where(m => !mark.Contains(m)).Select(m => m.text).ToList();

        private static string ArrText(string key, Map map, string label) =>
            key.Translate(label.Named("GROUP"), (map.Parent?.Label ?? "?").Named("COLONY")).Resolve().CapitalizeFirst();

        /// <summary>Every pawn of every lord of B that the case made is gone (the way is clear: asserted).</summary>
        private static void ArrClearAll(Map map, ArrPair pair)
        {
            foreach (Lord lord in ArrFLords(map, pair.B))
                foreach (Pawn p in lord.ownedPawns.ToList())
                    if (!p.Destroyed) p.Destroy();
            ArrOk(!NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, pair.F), "a lord still blocks the faction after the blocker's people were removed");
        }

        private static bool ArrCloseOnly(IEnumerable<DiaOption> options)
        {
            List<DiaOption> list = options.ToList();
            return list.Count == 1 && AidRig.TextOf(list[0]) == "Close".Translate().Resolve();
        }

        private static DiaOption ArrOption(ChoiceLetter_ArrivalHold letter, string key) =>
            letter.Choices.FirstOrDefault(o => AidRig.TextOf(o) == key.Translate().Resolve());

        private static bool ArrSameParms(IncidentParms a, IncidentParms b, Faction faction, Map map, TraderKindDef kind, float points) =>
            ReferenceEquals(a, b) && a != null && a.faction == faction && a.target == map && a.traderKind == kind && a.points == points;

        private static (long seed, long iterations) ArrRand() => (Convert.ToInt64(ArrRandSeed.GetValue(null)), Convert.ToInt64(ArrRandIterations.GetValue(null)));

        // ---- A1 the predicate ----

        private static void A1Predicate(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            Faction C = ArrThird(pair);
            if (C == null) return;
            // (a) no lord of B.
            bool vanilla = NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, pair.F);
            bool blocked = ArrivalHolds.Blocked(map, pair.F, out Faction who);
            ArrOk(!blocked && who == null && blocked == vanilla, $"A1a: with no lord of B, Blocked is {blocked} (blocker {who?.Name}), vanilla {vanilla}");
            // (b) a lord of C first (neutral to F and the colony: it does not block), then B's.
            ArrSetRelation(C, pair.F, FactionRelationKind.Neutral, 0);
            ArrSetRelation(C, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
            ArrLord(map, C);
            ArrLord(map, pair.B);
            blocked = ArrivalHolds.Blocked(map, pair.F, out who);
            ArrOk(blocked && who == pair.B && NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, pair.F), $"A1b: Blocked {blocked}, blocker {who?.Name} (want {pair.B.Name}, not {C.Name})");
            var hospital = new IncidentParms { target = map };
            ArrOk(Patch_Hospital_MassCasualty.Filter(new() { pair.F }, hospital).Count == 0,
                "A1b: Hospital sent patients among their enemies");
            PatientPeace(map, pair);
            // (c) the three things that stop B from blocking, each put back.
            FactionRelation fb = pair.F.RelationWith(pair.B);
            (FactionRelationKind kind, int goodwill) = (fb.kind, fb.baseGoodwill);
            ArrSetRelation(pair.F, pair.B, FactionRelationKind.Neutral, 0);
            A1Same("B not hostile to F", map, pair);
            ArrOk(Patch_Hospital_MassCasualty.Filter(new() { pair.F }, hospital).Single() == pair.F,
                "A1c: Hospital lost a peaceful choice");
            ArrSetRelation(pair.F, pair.B, kind, goodwill);
            ArrSetRelation(pair.B, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
            A1Same("B hostile to the colony", map, pair);
            ArrSetRelation(pair.B, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
            Pawn pawnB = ArrFLords(map, pair.B).First().ownedPawns.First();
            pawnB.mindState.Active = false;
            A1Same("B's pawn inactive", map, pair);
            pawnB.mindState.Active = true;
            ArrOk(ArrivalHolds.Blocked(map, pair.F, out _), "A1c: B no longer blocks after the changes were put back");
            A1dNoRand(map, pair);
        }

        private static void PatientPeace(Map map, ArrPair pair)
        {
            if (HospitalRoster.Component != null) return;
            var hooks = new Harmony("LivingWorld.Test.PatientPeace");
            var hospital = new FakeHospital(map);
            Pawn patient = ArrFLords(map, pair.B).First().ownedPawns.First();
            Pawn visitor = TestPeople.New(pair.F.RandomPawnKind(), pair.F);
            int mark = arrRelations.Count;
            try
            {
                GenSpawn.Spawn(visitor, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                HospitalRoster.Init(hooks, FakeHospital.Resolve);
                hospital.PatientArrived(patient, new());
                ArrOk(!patient.HostileTo(visitor) && !visitor.HostileTo(patient) && !patient.HostileTo(pair.F),
                    "A1: a patient and a visitor still fight");
                hospital.DismissPatient(patient);
                ArrOk(!ArrivalHolds.Blocked(map, pair.F, out _) && !NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, pair.F)
                    && !visitor.HostileTo(patient), "A1: a dismissed patient blocked a visit");
                ArrSetRelation(pair.F, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
                ArrOk(visitor.HostileTo(patient) && patient.HostileTo(visitor) && patient.HostileTo(pair.F),
                    "A1: a raider lost hostility");
                ArrUndoRelations(mark);
                var state = AccessTools.Field(typeof(Verse.AI.MentalStateHandler), "curStateInt");
                var handler = visitor.mindState.mentalStateHandler;
                state.SetValue(handler, new Verse.AI.MentalState_Manhunter { pawn = visitor, def = MentalStateDefOf.Manhunter });
                try
                {
                    ArrOk(visitor.HostileTo(patient) && patient.HostileTo(visitor), "A1: a manhunter lost hostility");
                }
                finally { state.SetValue(handler, null); }
                hospital.PatientLeftTheMap(patient);
                ArrOk(visitor.HostileTo(patient) && ArrivalHolds.Blocked(map, pair.F, out _), "A1: patient protection outlived exit");

                hospital.PatientArrived(visitor, new());
                hospital.DismissPatient(visitor);
                visitor.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                Pawn guard = map.mapPawns.FreeColonistsSpawned.First();
                ArrOk(!visitor.HostileTo(guard) && !visitor.HostileTo(Faction.OfPlayer), "A1: a prisoner became hostile before escaping");
                LordMaker.MakeNewLord(pair.F, new LordJob_PrisonBreak(visitor.Position, map.Center, -1), map, new[] { visitor });
                ArrOk(guard.HostileTo(visitor) && visitor.HostileTo(guard) && visitor.HostileTo(Faction.OfPlayer),
                    "A1: a dismissed patient lost prison break hostility");
            }
            finally
            {
                ArrUndoRelations(mark);
                hooks.UnpatchAll(hooks.Id);
                HospitalRoster.Init(hooks, _ => null);
                visitor.Destroy();
            }
        }

        private static void A1Same(string what, Map map, ArrPair pair)
        {
            bool blocked = ArrivalHolds.Blocked(map, pair.F, out _), vanilla = NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, pair.F);
            ArrOk(!blocked && blocked == vanilla, $"A1c: {what}: Blocked {blocked}, vanilla {vanilla} (want false, equal)");
        }

        // A1d is its own held party: no number is drawn by the reads.
        private static void A1dNoRand(Map map, ArrPair pair)
        {
            WorldParty p = ArrHeld(pair, lord: false);
            if (p == null) return;
            (long seed, long iterations) before = ArrRand();
            ArrivalHolds.Blocked(map, pair.F, out _);
            p.holdCheckTick = ArrTick;
            ArrArrive(p); // a due recheck that stays Wait
            ArrivalHolds.InspectLine(p);
            p.GetInspectString();
            OpenMatters.Build(ArrTick);
            ArrOk(ArrRand() == before, $"A1d: the random stream moved: {before} -> {ArrRand()}");
            ArrOk(p.holdState == ArrivalHold.Waiting, "A1d: the party did not stay Waiting at the due recheck");
        }

        // ---- A2 the hold begins ----

        private static void A2Begins(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            ArrLord(map, pair.B);
            WorldParty p = ArrMerchants(pair);
            IncidentParms parms = p.deferredParms;
            PlanetTile tile = p.Tile;
            int now = ArrTick, arrived = Bridge.StatTradesArrived;
            ArrArrive(p);
            ArrOk(!p.Destroyed && p.phase == PartyPhase.Outbound && p.Tile == tile, $"A2: the party {(p.Destroyed ? "was destroyed" : $"is {p.phase} at tile {p.Tile}")}");
            ArrOk(ArrSameParms(p.deferredParms, parms, pair.F, map, pair.kind, 300f), "A2: the parms were touched");
            ArrOk(p.holdState == ArrivalHold.Waiting && p.holdUntilTick == now + ArrivalHolds.WaitTicks && p.holdCheckTick == now + ArrivalHolds.CheckTicks && p.holdBlockerId == pair.B.loadID,
                $"A2: hold {p.holdState}, until {p.holdUntilTick - now}, check {p.holdCheckTick - now}, blocker {p.holdBlockerId} (want {pair.B.loadID})");
            ArrOk(ArrFLords(map, pair.F).Count == 0, "A2: a lord of F came in");
            ArrOk(Bridge.StatTradesArrived == arrived, "A2: the trade was counted as arrived");
            List<ChoiceLetter_ArrivalHold> letters = ArrLetters(p);
            ArrOk(letters.Count == 1, $"A2: {letters.Count} letters");
            if (letters.Count == 1)
            {
                ArrOk(letters[0].Text.ToString().Contains(pair.B.Name), "A2: the letter does not name the blocking faction");
                ArrOk(letters[0].Text.ToString().Contains($"({pair.F.Name})"), "A2: the letter does not name the people of the group");
                ArrOk(!letters[0].Text.ToString().Contains("You can ask"), "A2: the letter says that the game's plain visitors can be asked to leave");
                ArrOk(letters[0].disappearAtTick == p.holdUntilTick, $"A2: the letter's timeout is {letters[0].disappearAtTick}, the deadline {p.holdUntilTick}");
                ArrOk(!letters[0].CanDismissWithRightClick, "A2: a right-click dismisses the letter (and with it the only way to send the group home)");
                // Vanilla opens a letter with a timeout by itself on the last tick before it ends: the boundary is where the override shows.
                int timeout = letters[0].disappearAtTick;
                try
                {
                    letters[0].disappearAtTick = ArrTick + 1;
                    ArrOk(!letters[0].ShouldAutomaticallyOpenLetter, "A2: the letter opens itself on the last tick before its timeout");
                    letters[0].disappearAtTick = ArrTick;
                    ArrOk(!letters[0].ShouldAutomaticallyOpenLetter, "A2: the letter opens itself at its timeout");
                }
                finally
                {
                    letters[0].disappearAtTick = timeout;
                }
                ArrOk(!letters[0].ShouldAutomaticallyOpenLetter, "A2: the letter opens itself");
            }
        }

        /// <summary>Blocked by a trade caravan: the letter says how to send it away, with the game's own words. The guests of Hospitality have a button of that mod.</summary>
        private static void A2Ask(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            Lord visit = ArrLord(map, pair.B);
            Pawn trader = visit.ownedPawns[0];
            map.lordManager.RemoveLord(visit);
            trader.kindDef = DefDatabase<PawnKindDef>.AllDefs.First(k => k.trader);
            LordMaker.MakeNewLord(pair.B, new LordJob_TradeWithColony(pair.B, map.Center), map, new List<Pawn> { trader });
            WorldParty p = ArrHeld(pair, lord: false);
            if (p == null) return;
            string text = ArrLetters(p).FirstOrDefault()?.Text.ToString() ?? "";
            ArrOk(text.Contains($"You can ask the people of {pair.B.Name} to leave") && text.Contains("DismissTrader".Translate()), "A2: the letter does not say how to send the caravan away: " + text);
            Type guests = HospitalityCompat.Active ? HospitalityCompat.VisitorWorkerType?.Assembly?.GetType("Hospitality.LordJob_VisitColony") : null;
            if (guests == null) return;
            text = ArrivalHolds.AskText((LordJob)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(guests), null, "X");
            Log.Message("[LivingWorld:test] arrivals guests asked to leave:" + text);
            ArrOk(text.Contains("SendAway".Translate()), "A2: the letter does not say how to send Hospitality's guests away");
        }

        // ---- A3 idempotent ----

        private static void A3Idempotent(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            int held = ArrivalHolds.StatHeld;
            WorldParty p = ArrHeld(pair);
            if (p == null) return;
            IncidentParms parms = p.deferredParms;
            int until = p.holdUntilTick;
            ChoiceLetter_ArrivalHold letter = ArrLetters(p).FirstOrDefault();
            DiaOption wait = letter == null ? null : ArrOption(letter, "LW_Arrival_Wait");
            ArrOk(wait != null, "A3a: no Let them wait option");
            wait?.action?.Invoke();
            ArrOk(letter != null && ArrLetters(p).Count == 1, "A3a: the letter left the stack when waiting was chosen");
            for (int i = 0; i < 3; i++) ArrArrive(p);
            p.holdCheckTick = ArrTick;
            int now = ArrTick;
            for (int i = 0; i < 2; i++) ArrArrive(p);
            ArrOk(ArrLetters(p).Count == 1, $"A3a: {ArrLetters(p).Count} letters after repeated arrivals");
            ArrOk(ArrFLords(map, pair.F).Count == 0, "A3a: a lord of F came in");
            ArrOk(p.holdUntilTick == until, $"A3a: the deadline moved by {p.holdUntilTick - until}");
            ArrOk(p.holdCheckTick == now + ArrivalHolds.CheckTicks, $"A3a: the next check is in {p.holdCheckTick - now}");
            ArrOk(ArrSameParms(p.deferredParms, parms, pair.F, map, pair.kind, 300f), "A3a: the parms were touched");
            ArrOk(ArrivalHolds.StatHeld == held + 1, $"A3a: {ArrivalHolds.StatHeld - held} holds counted");
            ArrOk(p.holdState == ArrivalHold.Waiting, $"A3a: the party is {p.holdState}");
            // (b) the blocker is replaced by another enemy.
            Faction C = ArrThird(pair);
            if (C == null) return;
            ArrSetRelation(C, pair.F, FactionRelationKind.Hostile, -80);
            ArrSetRelation(C, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
            ArrClearAll(map, pair);
            ArrLord(map, C);
            p.holdCheckTick = ArrTick;
            ArrArrive(p);
            ArrOk(p.holdState == ArrivalHold.Waiting && p.holdBlockerId == C.loadID, $"A3b: {p.holdState}, blocker {p.holdBlockerId} (want {C.loadID})");
            ArrOk(ArrLetters(p).Count == 1 && p.holdUntilTick == until, $"A3b: {ArrLetters(p).Count} letters, the deadline moved by {p.holdUntilTick - until}");
        }

        // ---- A4 the way clears: in, once ----

        private static void A4WayClears(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            // (a)
            WorldParty p = ArrHeld(pair);
            if (p == null) return;
            int arrived = Bridge.StatTradesArrived, entered = ArrivalHolds.StatEntered;
            ArrClearAll(map, pair);
            p.holdCheckTick = ArrTick;
            ArrArrive(p);
            List<Lord> lords = ArrFLords(map, pair.F);
            ArrOk(p.Destroyed, "A4a: the party is still there");
            ArrOk(lords.Count == 1 && lords[0].LordJob is LordJob_TradeWithColony, $"A4a: {lords.Count} lords of F ({string.Join(", ", lords.Select(l => l.LordJob?.GetType().Name))})");
            IncidentContext ctx = lords.Count == 1 ? AidComp.contexts.FirstOrDefault(c => c.lordId == lords[0].loadID) : null;
            var traders = lords.SelectMany(l => l.ownedPawns).Select(x => x.TraderKind).Where(k => k != null).ToList();
            ArrOk(traders.Count == 1 && traders[0] == pair.kind, $"A4a: a {pair.kind.label} was announced, {string.Join(", ", traders.Select(k => k.label))} came in");
            ArrOk(ctx != null && ctx.originId == p.originId, $"A4a: the lord's context comes from {ctx?.originId} (the party's {p.originId})");
            ArrOk(Bridge.StatTradesArrived == arrived + 1 && ArrivalHolds.StatEntered == entered + 1, $"A4a: arrived +{Bridge.StatTradesArrived - arrived}, entered +{ArrivalHolds.StatEntered - entered}");
            ArrOk(ArrLetters(p).Count == 0, "A4a: the letter is still in the stack");
            // (b) the incident fails on entering.
            WorldParty q = ArrHeld(pair);
            if (q == null) return;
            string label = q.Label;
            ArrClearAll(map, pair);
            q.holdCheckTick = ArrTick;
            Bridge.TestFailNextTrade = true;
            HashSet<Message> seen = ArrMessageMark();
            ArrArrive(q);
            string expected = "LW_MerchantsTurnedBack".Translate(label).Resolve().CapitalizeFirst();
            ArrOk(!q.Destroyed && q.phase == PartyPhase.Returning && q.holdState == ArrivalHold.Used && ArrLetters(q).Count == 0,
                $"A4b: {(q.Destroyed ? "destroyed" : q.phase.ToString())}, hold {q.holdState}, {ArrLetters(q).Count} letters");
            ArrOk(ArrMessagesSince(seen).Count(t => t == expected) == 1, $"A4b: not exactly one '{expected}' message ({string.Join(" | ", ArrMessagesSince(seen))})");
            // (c) cleared exactly at the deadline.
            WorldParty r = ArrHeld(pair);
            if (r == null) return;
            ArrClearAll(map, pair);
            r.holdUntilTick = r.holdCheckTick = ArrTick;
            ArrArrive(r);
            ArrOk(r.Destroyed && ArrFLords(map, pair.F).Count == 2, $"A4c: at the deadline with the way clear the party {(r.Destroyed ? "came in" : "did not come in")} ({ArrFLords(map, pair.F).Count} lords of F in all)");
        }

        // ---- A17 their people fell while they walked: nobody comes in ----

        private static void A17Defeated(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            var groups = new (string what, WorldParty party)[] { ("merchants", ArrMerchants(pair)), ("requested merchants", ArrMerchants(pair, forced: true)), ("visitors", ArrVisitors(pair)) };
            int queued = CaravansQueued(pair.F).Count;
            pair.F.defeated = true;
            try
            {
                foreach ((string what, WorldParty p) in groups)
                {
                    int lords = ArrFLords(map, pair.F).Count;
                    ArrArrive(p);
                    ArrOk(ArrFLords(map, pair.F).Count == lords, $"A17: {what} of a defeated people came in");
                    ArrOk(p.Destroyed || p.phase == PartyPhase.Returning, $"A17: {what} of a defeated people are {p.phase}");
                }
            }
            finally
            {
                pair.F.defeated = false;
            }
            ArrOk(CaravansQueued(pair.F).Count == queued, $"A17: {CaravansQueued(pair.F).Count - queued} requests of a defeated people were handed back");
        }

        // ---- A18 a ruler held in a caravan does not come along with a visit ----

        private static void A18HeldRuler(Map map)
        {
            Faction f = AidComp.factionStates.Select(s => s.faction).FirstOrDefault(x => x != null && !x.defeated && !x.IsPlayer && !x.def.permanentEnemy && x.HasGoodwill && FactionState.IsSimulated(x)
                && SettlementOps.CapitalOf(x) != null && x.leader is { Dead: false, Spawned: false } r && Find.WorldPawns.Contains(r) && !r.IsCaravanMember() && !Find.QuestManager.IsReservedByAnyQuest(r));
            if (f == null)
            {
                ArrSkip("no faction with a ruler at home");
                return;
            }
            Pawn ruler = f.leader;
            FactionState fs = AidComp.StateFor(f);
            (int last, bool force, bool evaluated) = (fs.lastRulerVisitTick, Figures.TestForceRulerVisit, Figures.TestRulerVisitEvaluated);
            ArrSetRelation(f, Faction.OfPlayer, FactionRelationKind.Neutral, 70);
            Caravan car = null;
            try
            {
                Lord lord = ArrLord(map, f);
                fs.lastRulerVisitTick = FactionState.Never;
                Figures.TestForceRulerVisit = true;
                // The proof that only the caravan stands in the way: free, the rules allow the visit (the group's one pawn is its trader, so nobody makes room).
                Pawn stand = lord.ownedPawns[0];
                stand.mindState.wantsToTradeWithColony = true;
                Figures.TestRulerVisitEvaluated = false;
                ArrOk(!Figures.RulerVisits(lord, SettlementOps.CapitalOf(f)) && Figures.TestRulerVisitEvaluated, "A18: precondition: the rules refuse the free ruler's visit");
                stand.mindState.wantsToTradeWithColony = false;
                car = RoadChecks.MakeCaravan(map.Tile, RoadChecks.TempColonist());
                car.pawns.TryAdd(ruler); // not AddPawn: that captures them, and their people's goodwill falls below what a visit asks
                ArrOk(ruler.IsCaravanMember(), "A18: precondition: the ruler is not in the caravan");
                ArrOk(!Figures.RulerVisits(lord, SettlementOps.CapitalOf(f)), "A18: a ruler held in a caravan came with a visit");
                ArrOk(ruler.GetCaravan() == car && !ruler.Spawned, "A18: the ruler left the caravan");
            }
            finally
            {
                if (ruler.Spawned)
                {
                    ruler.GetLord()?.RemovePawn(ruler);
                    ruler.DeSpawn();
                }
                if (car != null && ruler.GetCaravan() == car) car.RemovePawn(ruler);
                if (!Find.WorldPawns.Contains(ruler)) Find.WorldPawns.PassToWorld(ruler);
                RoadChecks.DisposeCaravan(car);
                (fs.lastRulerVisitTick, Figures.TestForceRulerVisit, Figures.TestRulerVisitEvaluated) = (last, force, evaluated);
            }
        }

        // ---- A5 the wait runs out: home ----

        private static void A5RunsOut(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            WorldParty p = ArrHeld(pair);
            if (p == null) return;
            int gaveUp = ArrivalHolds.StatGaveUp;
            HashSet<Message> seen = ArrMessageMark();
            p.holdUntilTick = ArrTick; // the deadline; the next recheck is still ahead
            ArrArrive(p);
            List<string> said = ArrMessagesSince(seen);
            ArrOk(!p.Destroyed && p.phase == PartyPhase.Returning && p.deferredParms == null && p.holdState == ArrivalHold.Used,
                $"A5a: {(p.Destroyed ? "destroyed" : p.phase.ToString())}, parms {(p.deferredParms == null ? "gone" : "kept")}, hold {p.holdState}");
            ArrOk(ArrFLords(map, pair.F).Count == 0, "A5a: a lord of F came in");
            ArrOk(ArrLetters(p).Count == 0, "A5a: the letter is still in the stack");
            ArrOk(ArrivalHolds.StatGaveUp == gaveUp + 1, $"A5a: gave up +{ArrivalHolds.StatGaveUp - gaveUp}");
            ArrOk(said.Count(t => t.Contains(pair.B.Name)) == 1, $"A5a: not exactly one message naming {pair.B.Name} ({string.Join(" | ", said)})");
            // (b) a forced request goes back to vanilla's queue.
            WorldParty q = ArrHeld(pair, forced: true, lord: false);
            if (q == null) return;
            int queued = CaravansQueued(pair.F).Count;
            q.holdUntilTick = ArrTick;
            ArrArrive(q);
            ArrOk(CaravansQueued(pair.F).Count == queued + 1, $"A5b: {CaravansQueued(pair.F).Count - queued} requests were handed back, expected 1");
        }

        // ---- A6 send home ----

        private static void A6SendHome(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            WorldParty p1 = ArrHeld(pair);
            WorldParty p2 = p1 == null ? null : ArrHeld(pair, forced: true, lord: false);
            if (p1 == null || p2 == null) return;
            ChoiceLetter_ArrivalHold letter1 = ArrLetters(p1).FirstOrDefault();
            List<DiaOption> options = letter1?.Choices.ToList() ?? new List<DiaOption>();
            ArrOk(options.Count == 2, $"A6: the letter offers {options.Count} options");
            DiaOption send = letter1 == null ? null : ArrOption(letter1, "LW_Arrival_SendHome");
            if (send?.action == null)
            {
                arrNow.Add("A6: no Send them home action");
                return;
            }
            send.action();
            ArrOk(p1.holdState == ArrivalHold.SendHome && ArrLetters(p1).Count == 0 && p1.phase == PartyPhase.Outbound && !p1.Destroyed,
                $"A6: after the click P1 is {p1.holdState} ({p1.phase}), {ArrLetters(p1).Count} letters");
            ArrOk(p2.holdState == ArrivalHold.Waiting && ArrLetters(p2).Count == 1, $"A6: P2 is {p2.holdState} with {ArrLetters(p2).Count} letters");
            int sentHome = ArrivalHolds.StatSentHome;
            HashSet<Message> seen = ArrMessageMark();
            string label1 = p1.Label;
            ArrArrive(p1);
            ArrOk(!p1.Destroyed && p1.phase == PartyPhase.Returning && p1.deferredParms == null && ArrFLords(map, pair.F).Count == 0, $"A6: P1 after Arrive: {(p1.Destroyed ? "destroyed" : p1.phase.ToString())}, parms {(p1.deferredParms == null ? "gone" : "kept")}, {ArrFLords(map, pair.F).Count} lords of F");
            ArrOk(ArrivalHolds.StatSentHome == sentHome + 1, $"A6: sent home +{ArrivalHolds.StatSentHome - sentHome}");
            string sentHomeText = ArrText("LW_Arrival_SentHome", map, label1);
            ArrOk(ArrMessagesSince(seen).Count(t => t == sentHomeText) == 1, $"A6: messages {string.Join(" | ", ArrMessagesSince(seen))} (want '{sentHomeText}')");
            ArrOk(letter1 != null && ArrCloseOnly(letter1.Choices), "A6: P1's letter still offers more than Close");
            ArrOk(!ArrivalHolds.SendHome(p1.ID), "A6: Send home worked twice");
            int queued = CaravansQueued(pair.F).Count;
            ArrOk(ArrivalHolds.SendHome(p2.ID), "A6: Send home refused for P2");
            ArrArrive(p2);
            ArrOk(CaravansQueued(pair.F).Count == queued + 1, $"A6: {CaravansQueued(pair.F).Count - queued} requests were handed back for P2, expected 1");
        }

        // ---- A7 guards ----

        private static void A7Guards(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            // (a) no blocker.
            WorldParty p = ArrMerchants(pair);
            ArrArrive(p);
            ArrOk(p.Destroyed && ArrFLords(map, pair.F).Count == 1 && ArrLetters(p).Count == 0 && p.holdState == ArrivalHold.None, $"A7a: {(p.Destroyed ? "came in" : "stayed")}, {ArrFLords(map, pair.F).Count} lords, {ArrLetters(p).Count} letters, hold {p.holdState}");
            // (b) the setting off.
            Lord blocker = ArrLord(map, pair.B);
            LivingWorldMod.Settings.arrivalHolds = false;
            WorldParty q = ArrMerchants(pair);
            ArrArrive(q);
            ArrOk(q.Destroyed && ArrFLords(map, pair.F).Count == 2 && ArrLetters(q).Count == 0, $"A7b: with the setting off the party {(q.Destroyed ? "came in" : "stayed")}, {ArrLetters(q).Count} letters");
            LivingWorldMod.Settings.arrivalHolds = true;
            // (c) a held party, the setting turned off.
            WorldParty r = ArrHeld(pair, lord: false);
            if (r == null) return;
            ChoiceLetter_ArrivalHold letterR = ArrLetters(r).FirstOrDefault();
            LivingWorldMod.Settings.arrivalHolds = false;
            ArrOk(letterR != null && ArrCloseOnly(letterR.Choices), "A7c: with the setting off the letter still offers more than Close");
            ArrArrive(r);
            ArrOk(r.Destroyed && ArrFLords(map, pair.F).Count == 3 && ArrLetters(r).Count == 0, $"A7c: {(r.Destroyed ? "came in" : "stayed")}, {ArrFLords(map, pair.F).Count} lords, {ArrLetters(r).Count} letters");
            LivingWorldMod.Settings.arrivalHolds = true;
            // (d) a held party, F turned hostile to the colony.
            WorldParty s = ArrHeld(pair, lord: false);
            if (s == null) return;
            int lordsNow = ArrFLords(map, pair.F).Count;
            ArrSetRelation(pair.F, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
            ArrArrive(s);
            ArrOk(!s.Destroyed && s.phase == PartyPhase.Returning && ArrLetters(s).Count == 0 && ArrFLords(map, pair.F).Count == lordsNow, $"A7d: {(s.Destroyed ? "destroyed" : s.phase.ToString())}, {ArrLetters(s).Count} letters, {ArrFLords(map, pair.F).Count - lordsNow} new lords");
            ArrSetRelation(pair.F, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
            // (e) a party left on its town's tile (as the trader cases leave theirs) is never held.
            WorldParty t = ArrMerchants(pair, onColony: false);
            lordsNow = ArrFLords(map, pair.F).Count;
            ArrArrive(t);
            ArrOk(t.Destroyed && ArrFLords(map, pair.F).Count == lordsNow + 1 && ArrLetters(t).Count == 0 && t.holdState == ArrivalHold.None, $"A7e: {(t.Destroyed ? "came in" : "stayed")}, {ArrLetters(t).Count} letters, hold {t.holdState}");
            // (f) a held party, sent home, the setting turned off: it still goes home.
            WorldParty u = ArrHeld(pair, lord: false);
            if (u == null) return;
            lordsNow = ArrFLords(map, pair.F).Count;
            ArrOk(ArrivalHolds.SendHome(u.ID), "A7f: Send home refused");
            LivingWorldMod.Settings.arrivalHolds = false;
            ArrArrive(u);
            ArrOk(!u.Destroyed && u.phase == PartyPhase.Returning && ArrFLords(map, pair.F).Count == lordsNow, $"A7f: {(u.Destroyed ? "destroyed" : u.phase.ToString())}, {ArrFLords(map, pair.F).Count - lordsNow} new lords");
            LivingWorldMod.Settings.arrivalHolds = true;
            ArrOk(blocker.ownedPawns.Count > 0, "A7: B's lord was lost on the way");
        }

        // ---- A8 visitors ----

        private static void A8Visitors(Map map)
        {
            if (!Bridge.VisitorWorkerSwapped)
            {
                ArrSkip("worker not swapped");
                return;
            }
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            // (a)
            WorldParty p = ArrHeld(pair, visitors: true);
            if (p == null) return;
            ArrOk(ArrFLords(map, pair.F).Count == 0 && ArrLetters(p).Count == 1, $"A8a: {ArrFLords(map, pair.F).Count} lords of F, {ArrLetters(p).Count} letters while held");
            int visits = Bridge.StatVisitsArrived;
            ArrClearAll(map, pair);
            p.holdCheckTick = ArrTick;
            ArrArrive(p);
            List<Lord> lords = ArrFLords(map, pair.F);
            ArrOk(lords.Count == 1 && lords[0].LordJob is LordJob_VisitColony && Bridge.StatVisitsArrived == visits + 1, $"A8a: {lords.Count} lords of F ({string.Join(", ", lords.Select(l => l.LordJob?.GetType().Name))}), visits +{Bridge.StatVisitsArrived - visits}");
            // (b) sent home.
            WorldParty q = ArrHeld(pair, visitors: true);
            if (q == null) return;
            string label = q.Label;
            ArrOk(ArrivalHolds.SendHome(q.ID), "A8b: Send home refused");
            HashSet<Message> seen = ArrMessageMark();
            ArrArrive(q);
            string sentHome = ArrText("LW_Arrival_SentHome", map, label);
            ArrOk(!q.Destroyed && q.phase == PartyPhase.Returning && ArrMessagesSince(seen).Count(t => t == sentHome) == 1, $"A8b: {(q.Destroyed ? "destroyed" : q.phase.ToString())}, messages {string.Join(" | ", ArrMessagesSince(seen))} (want '{sentHome}')");
            // (c) the wait ran out.
            WorldParty r = ArrHeld(pair, visitors: true, lord: false);
            if (r == null) return;
            label = r.Label;
            string blockerLabel = "LW_Arrival_People".Translate(pair.B.Name).Resolve();
            seen = ArrMessageMark();
            r.holdUntilTick = ArrTick;
            ArrArrive(r);
            string gaveUp = "LW_Arrival_GaveUp".Translate(label.Named("GROUP"), (map.Parent?.Label ?? "?").Named("COLONY"), blockerLabel.Named("BLOCKER")).Resolve().CapitalizeFirst();
            ArrOk(!r.Destroyed && r.phase == PartyPhase.Returning && ArrMessagesSince(seen).Count(t => t == gaveUp) == 1, $"A8c: {(r.Destroyed ? "destroyed" : r.phase.ToString())}, messages {string.Join(" | ", ArrMessagesSince(seen))} (want '{gaveUp}')");
        }

        // ---- A9 the party goes ----

        private static void A9PartyGoes(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            WorldParty p = ArrHeld(pair);
            if (p == null) return;
            ChoiceLetter_ArrivalHold letter = ArrLetters(p).FirstOrDefault();
            p.Disband();
            ArrOk(ArrLetters(p).Count == 0, "A9: the letter is still in the stack after the party was removed");
            ArrOk(letter != null && ArrCloseOnly(letter.Choices), "A9: the letter of a party that is gone offers more than Close");
        }

        // ---- A10 the colony moved ----

        private static void A10ColonyMoved(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            WorldParty p = ArrHeld(pair);
            if (p == null) return;
            var neighbours = new List<PlanetTile>();
            map.Tile.Layer.GetTileNeighbors(map.Tile, neighbours);
            if (neighbours.Count == 0)
            {
                arrNow.Add("A10: the colony's tile has no neighbour");
                return;
            }
            PlanetTile next = new PlanetTile(neighbours[0].tileId, map.Tile.Layer);
            p.Tile = next;
            ArrNeedsPath(p) = true; // what a load sets
            int lost = ArrivalHolds.StatLost;
            ArrInterval(p, GenDate.TicksPerDay);
            ArrOk(p.Tile == next, $"A10a: the party stepped to {p.Tile}");
            ArrOk(!p.Destroyed && p.phase == PartyPhase.Returning && p.deferredParms == null && ArrFLords(map, pair.F).Count == 0 && ArrLetters(p).Count == 0,
                $"A10a: {(p.Destroyed ? "destroyed" : p.phase.ToString())}, parms {(p.deferredParms == null ? "gone" : "kept")}, {ArrFLords(map, pair.F).Count} lords, {ArrLetters(p).Count} letters");
            ArrOk(ArrivalHolds.StatLost == lost + 1, $"A10a: lost +{ArrivalHolds.StatLost - lost}");
            // (b) the way lost while a forced request waits.
            WorldParty q = ArrHeld(pair, forced: true, lord: false);
            if (q == null) return;
            int queued = CaravansQueued(pair.F).Count;
            q.kind.Worker.DestinationLost(q);
            ArrOk(ArrLetters(q).Count == 0 && q.holdState == ArrivalHold.Used && q.phase == PartyPhase.Returning, $"A10b: {ArrLetters(q).Count} letters, hold {q.holdState}, {q.phase}");
            ArrOk(CaravansQueued(pair.F).Count == queued + 1, $"A10b: {CaravansQueued(pair.F).Count - queued} requests were handed back, expected 1");
        }

        // ---- A11 legibility ----

        private static void A11Legibility(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            WorldParty p = ArrHeld(pair);
            if (p == null) return;
            string inspect = p.GetInspectString();
            ArrOk(inspect.Contains("Waiting outside") && inspect.Contains(pair.B.Name) && !inspect.Contains("Estimated travel left"), $"A11: the inspect string is '{inspect.Replace("\n", " / ")}'");
            ArrOk(!p.PublicGoal && !inspect.Contains("Heading to") && !inspect.Contains("Strength: "), "A11: a hold disclosed a private route or showed zero strength");
            p.strength = p.deferredParms.points;
            ArrOk(p.GetInspectString().Contains("LW_Party_Strength".Translate(BandSize.Word(300f)).Resolve()), "A11: missing positive strength");
            List<Matter> rows = OpenMatters.Build(ArrTick).Where(m => m.kind == MatterKind.Arrival).ToList();
            ArrOk(rows.Count == 1, $"A11: {rows.Count} arrival rows");
            if (rows.Count == 1)
            {
                ArrOk(rows[0].dueTick == p.holdUntilTick && rows[0].target.WorldObject == p && rows[0].what.Contains(p.Label.CapitalizeFirst()),
                    $"A11: the row is due {rows[0].dueTick} (deadline {p.holdUntilTick}), targets {rows[0].target}, says '{rows[0].what}'");
            }
            A11TraderKind(pair, p);
            ArrivalHolds.Release(p);
            ArrOk(!OpenMatters.Build(ArrTick).Any(m => m.kind == MatterKind.Arrival), "A11: a row is left after the hold ended");
            ArrOk(!p.GetInspectString().Contains("Waiting outside"), "A11: the inspect string still says it waits after the hold ended");
        }

        /// <summary>Every text about waiting merchants says what kind of trader they are; without a kind, that nobody knows yet, although <see cref="WorldParty.TraderKind"/> would pick one.
        /// The game writes a capital after the colon.</summary>
        private static void A11TraderKind(ArrPair pair, WorldParty p)
        {
            string Row() => OpenMatters.Build(ArrTick).FirstOrDefault(m => m.kind == MatterKind.Arrival)?.what ?? "";
            string label = pair.kind.label;
            string letter = ArrLetters(p).FirstOrDefault()?.Text.ToString() ?? "";
            ArrOk(letter.Contains($"Kind of trader: {label}.", StringComparison.OrdinalIgnoreCase), $"A11: the letter does not name the kind ({label}): '{letter}'");
            ArrOk(!(TraderKinds.KnownKey + pair.kind.defName).TryTranslate(out TaggedString known) || letter.Contains(known.Resolve()), $"A11: the letter does not say what a {label} brings");
            ArrOk(p.GetInspectString().Contains($"Kind of trader: {label}", StringComparison.OrdinalIgnoreCase), $"A11: the inspect string does not name the kind: '{p.GetInspectString()}'");
            ArrOk(Row().Contains($"({label})"), $"A11: the row does not name the kind: '{Row()}'");
            string door = PlagueTravel.Door(p, prompt: true);
            ArrOk(door.Contains($"Kind of trader: {label}.", StringComparison.OrdinalIgnoreCase), $"A11: the question at the door does not name the kind: '{door}'");
            p.deferredParms.traderKind = null;
            string[] unknown = { p.GetInspectString(), Row(), PlagueTravel.Door(p, prompt: true) };
            ArrOk(unknown.All(t => t.Contains("not known yet", StringComparison.OrdinalIgnoreCase)), "A11: a group without a kind does not say so: " + string.Join(" / ", unknown));
            ArrOk(!pair.F.def.caravanTraderKinds.Any(k => unknown.Any(t => t.Contains(k.label, StringComparison.OrdinalIgnoreCase))), "A11: a group without a kind names one: " + string.Join(" / ", unknown));
            p.deferredParms.traderKind = pair.kind;
        }

        // ---- A14 a condition that keeps visitors away began on the way ----

        private static void A14KeptAway(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            List<GameCondition> active = map.GameConditionManager.ActiveConditions;
            var condition = new GameCondition { def = new GameConditionDef { defName = "LW_TestKeepsAway", label = "test", preventNeutralVisitors = true } };
            arrUndo.Add(() => active.Remove(condition));
            active.Add(condition);
            int queued = CaravansQueued(pair.F).Count;
            WorldParty p = ArrMerchants(pair, forced: true);
            ArrArrive(p);
            ArrOk(ArrFLords(map, pair.F).Count == 0 && !p.Destroyed && p.phase == PartyPhase.Returning, $"A14a: {ArrFLords(map, pair.F).Count} lords of F, the party {(p.Destroyed ? "destroyed" : p.phase.ToString())}, expected none and a way home");
            ArrOk(CaravansQueued(pair.F).Count == queued + 1, $"A14a: {CaravansQueued(pair.F).Count - queued} requests were handed back, expected 1");
            WorldParty q = ArrVisitors(pair);
            ArrArrive(q);
            ArrOk(ArrFLords(map, pair.F).Count == 0 && !q.Destroyed && q.phase == PartyPhase.Returning, $"A14b: {ArrFLords(map, pair.F).Count} lords of F, the visitors {(q.Destroyed ? "destroyed" : q.phase.ToString())}, expected none and a way home");
            // (c) the condition over: the next ones come in.
            active.Remove(condition);
            ArrArrive(ArrMerchants(pair));
            ArrOk(ArrFLords(map, pair.F).Count == 1, $"A14c: {ArrFLords(map, pair.F).Count} lords of F after the condition ended, expected 1");
        }

        // ---- A15 a walled pocket at the edge ----

        private const int PocketWidth = 9, PocketDepth = 4;
        private static IntVec3 arrPocket = IntVec3.Invalid;

        private static void A15WalledPocket(Map map)
        {
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            if (!ArrBuildPocket(map, out string blocked))
            {
                arrNow.Add($"A15: no free strip at the edge for the pocket ({blocked})");
                return;
            }
            ArrOk(arrPocket.GetDistrict(map) is { CellCount: PocketWidth * PocketDepth, TouchesMapEdge: true }, $"A15: the pocket is not closed ({arrPocket.GetDistrict(map)?.CellCount} cells)");
            var harmony = new Harmony("livingworld.test.pocket");
            MethodInfo entry = AccessTools.Method(typeof(RCellFinder), nameof(RCellFinder.TryFindRandomPawnEntryCell));
            arrUndo.Add(() => harmony.Unpatch(entry, HarmonyPatchType.Postfix, harmony.Id));
            harmony.Patch(entry, postfix: new HarmonyMethod(typeof(BridgeChecks), nameof(ArrPocketFirst)));
            int queued = CaravansQueued(pair.F).Count;
            ArrArrive(ArrMerchants(pair, forced: true));
            List<Lord> lords = ArrFLords(map, pair.F);
            int strays = map.mapPawns.AllPawnsSpawned.Count(x => x.Faction == pair.F && x.GetLord() == null);
            ArrOk(lords.Count == 1 && strays == 0, $"A15: {lords.Count} lords of F and {strays} of its people without one, expected 1 and 0");
            ArrOk(CaravansQueued(pair.F).Count == queued, $"A15: {CaravansQueued(pair.F).Count - queued} requests were handed back, expected none");
        }

        /// <summary>The search offers the pocket before any other cell, as a draw may.</summary>
        private static void ArrPocketFirst(ref IntVec3 result, Predicate<IntVec3> extraValidator, ref bool __result)
        {
            if (!arrPocket.IsValid || extraValidator != null && !extraValidator(arrPocket)) return;
            result = arrPocket;
            __result = true;
        }

        /// <summary>A strip of free cells at the edge behind the colony's own walls and a door (so the colony can be reached from it, as the game asks of an entry).</summary>
        private static bool ArrBuildPocket(Map map, out string blocked)
        {
            // Trees and chunks are cleared away: a forest has no strip without them.
            static bool Clearable(Thing t) => t is Plant or Filth || t.def.IsWithinCategory(ThingCategoryDefOf.Chunks);
            var blocks = new Dictionary<string, int>();
            blocked = null;
            for (int side = 0; side < 4; side++)
            {
                bool alongX = side < 2, far = side % 2 == 1;
                int length = alongX ? map.Size.x : map.Size.z, last = (alongX ? map.Size.z : map.Size.x) - 1;
                for (int start = 10; start + PocketWidth + 10 < length; start++)
                {
                    IntVec3 At(int along, int depth)
                    {
                        int d = far ? last - depth : depth;
                        return alongX ? new IntVec3(start + along, 0, d) : new IntVec3(d, 0, start + along);
                    }
                    bool free = true;
                    for (int along = -1; along <= PocketWidth && free; along++)
                        for (int depth = 0; depth <= PocketDepth && free; depth++)
                        {
                            IntVec3 c = At(along, depth);
                            string block = !c.GetTerrain(map).affordances.Contains(TerrainAffordanceDefOf.Heavy) ? "terrain" : c.Fogged(map) ? "fog" : c.Roofed(map) ? "roof"
                                : c.GetThingList(map).FirstOrDefault(t => !Clearable(t))?.def.defName;
                            free = block == null;
                            if (!free) blocks[block] = blocks.GetValueOrDefault(block) + 1;
                        }
                    if (!free) continue;
                    for (int along = -1; along <= PocketWidth; along++)
                        for (int depth = 0; depth <= PocketDepth; depth++)
                            foreach (Thing t in At(along, depth).GetThingList(map).ToList())
                                t.Destroy();
                    var built = new List<Thing>();
                    arrUndo.Add(() =>
                    {
                        arrPocket = IntVec3.Invalid;
                        foreach (Thing t in built)
                            if (!t.Destroyed) t.Destroy();
                    });
                    for (int along = -1; along <= PocketWidth; along++)
                        for (int depth = 0; depth <= PocketDepth; depth++)
                        {
                            if (along >= 0 && along < PocketWidth && depth < PocketDepth) continue;
                            Thing wall = ThingMaker.MakeThing(along == PocketWidth / 2 ? ThingDefOf.Door : ThingDefOf.Wall, ThingDefOf.Steel);
                            wall.SetFaction(Faction.OfPlayer);
                            built.Add(GenSpawn.Spawn(wall, At(along, depth), map));
                        }
                    arrPocket = At(PocketWidth / 2, 1);
                    return true;
                }
            }
            blocked = string.Join(", ", blocks.Select(b => $"{b.Key} {b.Value}"));
            return false;
        }

        // ---- A16 goodwill the colony pays while guests are here ----

        private static void A16GoodwillSpent(Map map)
        {
            if (!Bridge.VisitorWorkerSwapped)
            {
                ArrSkip("worker not swapped");
                return;
            }
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            var before = new HashSet<int>(AidComp.contexts.Select(c => c.id));
            ArrArrive(ArrVisitors(pair));
            Lord lord = ArrFLords(map, pair.F).FirstOrDefault();
            IncidentContext ctx = AidComp.contexts.FirstOrDefault(c => !before.Contains(c.id) && c.kind == ContextKind.Visit && c.factionId == pair.F.loadID);
            CompSettlementLife town = (LivingWorldComponent.WorldObjectById(ctx?.originId ?? -1) as Settlement)?.GetComponent<CompSettlementLife>();
            if (lord == null || town == null)
            {
                arrNow.Add($"A16: no visit to end (lord {lord != null}, context {ctx != null}, town {town != null})");
                return;
            }
            float fame = town.fame;
            arrUndo.Add(() => town.fame = fame);
            town.fame = 0f;
            MethodInfo settle = AccessTools.Method(typeof(Bridge), "SettleGroup");
            float Ended()
            {
                town.fame = 0f;
                settle.Invoke(null, new object[] { lord, pair.F, ctx, AidComp });
                return town.fame;
            }
            int start = pair.F.PlayerGoodwill;
            Faction.OfPlayer.TryAffectGoodwillWith(pair.F, -15, canSendMessage: false, canSendHostilityLetter: false, HistoryEventDefOf.RequestedTrader);
            int paid = pair.F.PlayerGoodwill;
            ArrOk(paid < start, "A16: the request cost no goodwill");
            float asked = Ended();
            ArrOk(asked == 0f, $"A16: a caravan asked for during the visit ({paid - start} goodwill) moved the guests' opinion to {asked:F3}, expected 0");
            // What happens to the guests still counts.
            Faction.OfPlayer.TryAffectGoodwillWith(pair.F, -3, canSendMessage: false, canSendHostilityLetter: false);
            int lost = pair.F.PlayerGoodwill - paid;
            float told = Ended();
            ArrOk(lost < 0 && Math.Abs(told - lost / 60f) < 0.001f, $"A16: {lost} goodwill lost for another reason moved their opinion to {told:F3}, expected {lost / 60f:F3}");
        }

        // ---- A12 across the save ----

        private sealed class ArrAcross
        {
            public AidMark mark;
            public List<ArrRel> relations;
            public List<string> problems;
            public int mapId, factionF, factionB, lordId, partyOne, partyTwo, lettersOne, tile1, tile2;
            public (ArrivalHold state, int until, int check, int blocker, string name) holdOne, holdTwo;
            public int parmsFaction, parmsMap, points;
            public string kind;
            public int goodwill;
            public FactionRelationKind relationKind;
            public int letterParty;
        }

        private static ArrAcross arrAcross;

        private static (ArrivalHold, int, int, int, string) ArrHold(WorldParty p) => (p.holdState, p.holdUntilTick, p.holdCheckTick, p.holdBlockerId, p.holdBlockerName);

        private static void ArrivalBeforeSave()
        {
            arrAcross = null;
            Map map = Find.AnyPlayerHomeMap;
            if (map == null) return;
            arrNow = new List<string>();
            arrSkipNow = null;
            arrRelations.Clear();
            bool figures = LivingWorldMod.Settings.figures;
            List<Figure> figuresBefore = AidComp.figures.ToList();
            (int held, int entered, int gaveUp, int sentHome, int lost) = (ArrivalHolds.StatHeld, ArrivalHolds.StatEntered, ArrivalHolds.StatGaveUp, ArrivalHolds.StatSentHome, ArrivalHolds.StatLost);
            BridgeStats stats = BridgeStats.Take();
            AidMark mark = AidMark.Take(map);
            LivingWorldMod.Settings.figures = false;
            Patch_PawnGenerator_FreshUnrelated.Enable();
            Rand.PushState(0x41525256);
            ArrAcross a = null;
            try
            {
                arrLordsBefore = new HashSet<int>(map.lordManager.lords.Select(l => l.loadID));
                ArrPair pair = ArrMakePair(map, out bool blocked);
                if (pair == null)
                {
                    if (blocked) arrNow.Add("A12: a lord already blocks F"); // a skip is not enough for the half that carries the reload: say so
                    return;
                }
                Lord lord = ArrLord(map, pair.B);
                WorldParty p1 = ArrHeld(pair, lord: false), p2 = p1 == null ? null : ArrHeld(pair, lord: false);
                if (p1 == null || p2 == null) return;
                ArrOk(ArrivalHolds.SendHome(p2.ID), "A12: Send home refused for P2");
                FactionRelation fb = pair.F.RelationWith(pair.B);
                a = new ArrAcross
                {
                    mark = mark, relations = arrRelations.ToList(), problems = arrNow, mapId = map.uniqueID, factionF = pair.F.loadID, factionB = pair.B.loadID, lordId = lord.loadID,
                    partyOne = p1.ID, partyTwo = p2.ID, holdOne = ArrHold(p1), holdTwo = ArrHold(p2), parmsFaction = p1.deferredParms.faction.loadID, parmsMap = ((Map)p1.deferredParms.target).uniqueID,
                    points = (int)p1.deferredParms.points, kind = p1.deferredParms.traderKind.defName, goodwill = fb.baseGoodwill, relationKind = fb.kind,
                    letterParty = ArrLetters(p1).FirstOrDefault()?.partyId ?? -1, lettersOne = ArrLetters(p1).Count, tile1 = p1.Tile.tileId, tile2 = p2.Tile.tileId,
                };
                ArrOk(a.lettersOne == 1 && a.letterParty == p1.ID, $"A12: P1 has {a.lettersOne} letters (party {a.letterParty})");
                ArrOk(ArrLetters(p2).Count == 0, "A12: P2 still has a letter after Send home");
                arrAcross = a;
            }
            catch (Exception e)
            {
                arrNow.Add("A12: threw " + e);
            }
            finally
            {
                Rand.PopState();
                Patch_PawnGenerator_FreshUnrelated.Disable();
                LivingWorldMod.Settings.figures = figures;
                if (!AidComp.figures.SequenceEqual(figuresBefore)) arrNow.Add("A12: the fixture changed the registered figures");
                if (arrAcross == null)
                {
                    try
                    {
                        mark.Cleanup(map);
                    }
                    catch (Exception e)
                    {
                        arrNow.Add("cleanup threw " + e.Message);
                    }
                    ArrRestoreRelations();
                    (ArrivalHolds.StatHeld, ArrivalHolds.StatEntered, ArrivalHolds.StatGaveUp, ArrivalHolds.StatSentHome, ArrivalHolds.StatLost) = (held, entered, gaveUp, sentHome, lost);
                    CloseCounters(stats, arrNow, "A12 before the save");
                    ArrDone("A12", arrNow, null);
                }
                else
                {
                    // The counters of the fixture are the world's no more than the rest of the cases'.
                    (ArrivalHolds.StatHeld, ArrivalHolds.StatEntered, ArrivalHolds.StatGaveUp, ArrivalHolds.StatSentHome, ArrivalHolds.StatLost) = (held, entered, gaveUp, sentHome, lost);
                    CloseCounters(stats, arrNow, "A12 before the save");
                }
            }
        }

        private static void ArrivalAfterReload()
        {
            ArrAcross a = arrAcross;
            if (a == null) return;
            arrAcross = null;
            arrNow = a.problems;
            arrSkipNow = null;
            Map map = Find.Maps.FirstOrDefault(m => m.uniqueID == a.mapId);
            if (map == null)
            {
                arrNow.Add("A12: the colony map is not there after the reload");
                ArrDone("A12", arrNow, null);
                return;
            }
            var factions = new List<Faction>();
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                if (FactionState.IsSimulated(f)) factions.Add(f);
            BridgeStats stats = BridgeStats.Take();
            List<QueuedIncident> queue = QueueList.ToList();
            (int held, int entered, int gaveUp, int sentHome, int lost) = (ArrivalHolds.StatHeld, ArrivalHolds.StatEntered, ArrivalHolds.StatGaveUp, ArrivalHolds.StatSentHome, ArrivalHolds.StatLost);
            (int visits, int lords) = (Bridge.StatVisitsArrived, Bridge.StatVisitLords);
            Isolation isolation = Isolation.Take(map, factions);
            arrLordsBefore = new HashSet<int>(map.lordManager.lords.Select(l => l.loadID));
            bool Ours(object l) => l is ChoiceLetter_ArrivalHold h && (h.partyId == a.partyOne || h.partyId == a.partyTwo);
            try
            {
                WorldParty p1 = WorldParty.All.FirstOrDefault(p => p.ID == a.partyOne), p2 = WorldParty.All.FirstOrDefault(p => p.ID == a.partyTwo);
                Faction F = ArrFaction(a.factionF), B = ArrFaction(a.factionB);
                if (p1 == null || p2 == null || F == null || B == null)
                {
                    arrNow.Add($"A12: after the reload P1 {p1 != null}, P2 {p2 != null}, F {F != null}, B {B != null}");
                    return;
                }
                ArrOk(ArrHold(p1).Equals(a.holdOne) && ArrHold(p2).Equals(a.holdTwo), $"A12: the hold fields changed across the save: P1 {ArrHold(p1)} / {a.holdOne}, P2 {ArrHold(p2)} / {a.holdTwo}");
                foreach (WorldParty p in new[] { p1, p2 })
                {
                    IncidentParms parms = p.deferredParms;
                    ArrOk(parms != null && parms.faction?.loadID == a.parmsFaction && (parms.target as Map)?.uniqueID == a.parmsMap && parms.traderKind?.defName == a.kind && (int)parms.points == a.points,
                        $"A12: the parms of party {p.ID} changed across the save: faction {parms?.faction?.loadID}/{a.parmsFaction}, map {(parms?.target as Map)?.uniqueID}/{a.parmsMap}, kind {parms?.traderKind?.defName}/{a.kind}, points {parms?.points}/{a.points}");
                }
                ArrOk(p1.GetInspectString().Contains("Waiting outside") && p2.GetInspectString().Contains("Turning back from"),
                    "A12: the wait or turn-back status was lost on reload");
                ArrOk(ArrLetters(p1).Count == 1 && ArrLetters(p1)[0].partyId == a.letterParty, $"A12: P1 has {ArrLetters(p1).Count} letters after the reload");
                FactionRelation fb = F.RelationWith(B);
                ArrOk(fb.baseGoodwill == a.goodwill && fb.kind == a.relationKind, $"A12: the relation changed across the save: {fb.kind} {fb.baseGoodwill} (was {a.relationKind} {a.goodwill})");
                PlanetTile tile1 = p1.Tile, tile2 = p2.Tile;
                ArrInterval(p2);
                ArrOk(!p2.Destroyed && p2.phase == PartyPhase.Returning && ArrFLords(map, F).Count == 0 && p2.Tile == tile2, $"A12: P2 after its interval: {(p2.Destroyed ? "destroyed" : p2.phase.ToString())}, {ArrFLords(map, F).Count} lords of F, tile {p2.Tile}/{tile2}");
                ArrInterval(p1, GenDate.TicksPerDay);
                ArrInterval(p1, GenDate.TicksPerDay);
                ArrOk(!p1.Destroyed && p1.holdState == ArrivalHold.Waiting && ArrLetters(p1).Count == 1 && p1.Tile == tile1 && ArrFLords(map, F).Count == 0,
                    $"A12: P1 after two intervals: {(p1.Destroyed ? "destroyed" : p1.holdState.ToString())}, {ArrLetters(p1).Count} letters, tile {p1.Tile}/{tile1}, {ArrFLords(map, F).Count} lords of F");
                Lord lordB = map.lordManager.lords.FirstOrDefault(l => l.loadID == a.lordId);
                if (lordB == null)
                {
                    arrNow.Add("A12: B's lord is not there after the reload");
                    return;
                }
                ArrClear(map, lordB, F);
                p1.holdCheckTick = ArrTick;
                ArrInterval(p1);
                ArrOk(p1.Destroyed && ArrFLords(map, F).Count == 1, $"A12: P1 after the way cleared: {(p1.Destroyed ? "gone" : "still there")}, {ArrFLords(map, F).Count} lords of F");
            }
            catch (Exception e)
            {
                arrNow.Add("A12: threw " + (e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e));
            }
            finally
            {
                try
                {
                    a.mark.Cleanup(map);
                    List<QueuedIncident> list = QueueList;
                    list.Clear();
                    list.AddRange(queue);
                }
                catch (Exception e)
                {
                    arrNow.Add("cleanup threw " + e.Message);
                }
                arrRelations.Clear();
                arrRelations.AddRange(a.relations);
                ArrRestoreRelations();
                string touched = isolation.Restore();
                if (touched != null) arrNow.Add("isolation: " + touched);
                // After the restore, not before: the isolation was taken with the reloaded letters (and their archived copies) in place, so its restore puts them back.
                try
                {
                    foreach (Letter l in Find.LetterStack.LettersListForReading.Where(Ours).ToList()) Find.LetterStack.RemoveLetter(l);
                    foreach (IArchivable l in Find.Archive.ArchivablesListForReading.Where(Ours).ToList()) Find.Archive.Remove(l);
                }
                catch (Exception e)
                {
                    arrNow.Add("letter clean-up threw " + e.Message);
                }
                (ArrivalHolds.StatHeld, ArrivalHolds.StatEntered, ArrivalHolds.StatGaveUp, ArrivalHolds.StatSentHome, ArrivalHolds.StatLost) = (held, entered, gaveUp, sentHome, lost);
                (Bridge.StatVisitsArrived, Bridge.StatVisitLords) = (visits, lords);
                CloseCounters(stats, arrNow, "A12 after the reload");
                ArrOk(!Find.LetterStack.LettersListForReading.Any(Ours) && !Find.Archive.ArchivablesListForReading.Any(Ours), "A12: a letter of the fixture is left in the stack or the archive");
                ArrDone("A12", arrNow, null);
            }
        }

        // ---- A13 Hospitality's visitors are not held ----

        private const string ArrKnownGuestsPatchId = "urekd.livingworld.test.arrknownguests";

        /// <summary>Prefix of Hospitality's <c>SpawnGroupUtility.GetKnownPawns</c> while A13 runs: no world pawn is a known guest, so the real worker generates its people and takes nobody's from the world.</summary>
        private static bool ArrNoKnownGuests(ref IEnumerable<Pawn> __result)
        {
            __result = Enumerable.Empty<Pawn>();
            return false;
        }

        private static void A13Hospitality(Map map)
        {
            if (!HospitalityCompat.Active)
            {
                ArrSkip("no Hospitality");
                return;
            }
            ArrPair pair = ArrMakePair(map, out _);
            if (pair == null) return;
            System.Type componentType = AccessTools.TypeByName("Hospitality.Hospitality_MapComponent");
            MapComponent component = componentType == null ? null : map.GetComponent(componentType);
            if (component == null)
            {
                arrNow.Add("A13: no Hospitality map component");
                return;
            }
            // Hospitality's worker reuses world pawns of the faction as guests (spawns them, which the case's clean-up then destroys): shut that source off for the call.
            MethodBase known = AccessTools.Method("Hospitality.Utilities.SpawnGroupUtility:GetKnownPawns");
            if (known == null)
            {
                arrNow.Add("A13: Hospitality's GetKnownPawns is not there; its reuse of world pawns cannot be shut off, so the worker is not run");
                return;
            }
            Traverse t = Traverse.Create(component);
            bool ask = t.Field("askForSafety").GetValue<bool>();
            IncidentQueue hospitalityQueue = t.Field("incidentQueue").GetValue<IncidentQueue>();
            List<QueuedIncident> inner = hospitalityQueue == null ? null : (List<QueuedIncident>)QueueField.GetValue(hospitalityQueue);
            List<QueuedIncident> queued = inner?.ToList();
            var harmony = new Harmony(ArrKnownGuestsPatchId);
            var guests = new List<Pawn>();
            // Hospitality registers every candidate it generates in the world pool before picking the ones it spawns: everything the case adds
            // to the pool (planted or generated, used or not) is the fixture's, and goes at the end.
            var poolBefore = new HashSet<Pawn>(Find.WorldPawns.AllPawnsAliveOrDead);
            try
            {
                harmony.Patch(known, prefix: new HarmonyMethod(typeof(BridgeChecks), nameof(ArrNoKnownGuests)));
                // Guests the worker would take if it could: fresh pawns of F (the fixture's own), eligible by Hospitality's rules, in the world pool.
                for (int i = 0; i < 12 && guests.Count < 6; i++)
                {
                    Pawn guest = PawnGenerator.GeneratePawn(new PawnGenerationRequest(pair.F.RandomPawnKind(), pair.F, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                    Find.WorldPawns.PassToWorld(guest, PawnDiscardDecideMode.KeepForever);
                    if (guest.RaceProps.Humanlike && !guest.Downed && guest.DevelopmentalStage.Adult() && guest != pair.F.leader) guests.Add(guest);
                }
                if (guests.Count == 0)
                {
                    ArrSkip("no pawn of F to plant as a guest");
                    return;
                }
                var worldBefore = new HashSet<Pawn>(Find.WorldPawns.AllPawnsAlive);
                t.Field("askForSafety").SetValue(false);
                ArrLord(map, pair.B);
                WorldParty p = ArrVisitors(pair);
                ArrArrive(p);
                ArrOk(ArrLetters(p).Count == 0 && p.holdState == ArrivalHold.None && p.deferredParms == null, $"A13: {ArrLetters(p).Count} letters, hold {p.holdState}, parms {(p.deferredParms == null ? "consumed" : "kept")}");
                Pawn taken = map.mapPawns.AllPawnsSpawned.FirstOrDefault(x => worldBefore.Contains(x));
                ArrOk(taken == null && guests.All(g => !g.Destroyed && !g.Spawned && Find.WorldPawns.Contains(g) && g.Faction == pair.F),
                    $"A13: the worker took a world pawn from before ({taken?.LabelShort ?? guests.FirstOrDefault(g => g.Destroyed || g.Spawned || !Find.WorldPawns.Contains(g))?.LabelShort}) as a guest");
            }
            finally
            {
                harmony.Unpatch(known, HarmonyPatchType.Prefix, ArrKnownGuestsPatchId);
                t.Field("askForSafety").SetValue(ask);
                if (inner != null)
                {
                    inner.Clear();
                    inner.AddRange(queued);
                }
                // The guests are the fixture's own: spawned or in the pool, they go.
                foreach (Pawn guest in guests)
                {
                    if (guest.Spawned) guest.Destroy();
                    if (Find.WorldPawns.Contains(guest)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(guest);
                    else if (!guest.Destroyed) guest.Destroy();
                }
                foreach (Pawn added in Find.WorldPawns.AllPawnsAliveOrDead.Where(x => !poolBefore.Contains(x) && !x.Spawned).ToList())
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(added);
                Pawn left = Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(x => !poolBefore.Contains(x) && !x.Spawned);
                ArrOk(left == null, $"A13: a pawn the case added to the world pool is left after the clean-up ({left?.LabelShort})");
            }
        }

        // ---- The UI tour's party ----

        /// <summary>
        /// For the UI tour: a pair of factions at odds, a lord of the blocker on the colony map and a merchant party of the other held at the door, as the real gate does it. Returns the party's
        /// letter (null: no pair, holds off, no hold), and in <paramref name="cleanUp"/> what takes the party, the lord, the letter (stack and archive) and the relations away again.
        /// </summary>
        public static ChoiceLetter_ArrivalHold ArrivalTourFixture(Map map, out Action cleanUp, out string why)
        {
            cleanUp = null;
            why = null;
            arrNow = new List<string>();
            arrSkipNow = null;
            arrRelations.Clear();
            AidMark mark = AidMark.Take(map);
            arrLordsBefore = new HashSet<int>(map.lordManager.lords.Select(l => l.loadID));
            WorldParty p = null;
            ArrPair pair = ArrMakePair(map, out bool blocked);
            if (pair != null) p = ArrHeld(pair);
            if (p == null) why = (pair == null ? (blocked ? "every pair of factions has a lord that already blocks F" : "no pair") : "the gate did not hold the party") + (arrNow.Count > 0 ? ": " + string.Join("; ", arrNow) : "");
            ChoiceLetter_ArrivalHold letter = p == null ? null : ArrLetters(p).FirstOrDefault();
            if (p != null && letter == null) why = "the party waits but sent no letter";
            int partyId = p?.ID ?? -1;
            cleanUp = () =>
            {
                foreach (Letter l in Find.LetterStack.LettersListForReading.ToList())
                    if (l is ChoiceLetter_ArrivalHold h && h.partyId == partyId) Find.LetterStack.RemoveLetter(l);
                foreach (IArchivable a in Find.Archive.ArchivablesListForReading.ToList())
                    if (a is ChoiceLetter_ArrivalHold h && h.partyId == partyId) Find.Archive.Remove(a);
                mark.Cleanup(map);
                ArrRestoreRelations();
            };
            if (letter == null)
            {
                cleanUp();
                cleanUp = null;
            }
            return letter;
        }

        // ---- R the mod removed while a party waits ----

        /// <summary>
        /// Before the real preparation for removal: a held merchant party with its letter in the stack and in the archive. The returned check runs after it: no party with that id, no letter of the
        /// class in stack or archive, Send home refuses; the fixture's own pawns and relations go.
        /// </summary>
        public static Func<IEnumerable<string>> ArrivalRemovalFixture(List<string> bad)
        {
            Map map = Find.AnyPlayerHomeMap;
            arrNow = new List<string>();
            arrSkipNow = null;
            arrRelations.Clear();
            AidMark mark = null;
            int id = -1;
            try
            {
                if (map == null || !ArrivalHolds.Active || !Bridge.TraderWorkerSwapped) return () => new[] { "arrivals R: fixture: no colony map, or holds off, or the trader worker not swapped" };
                mark = AidMark.Take(map);
                arrLordsBefore = new HashSet<int>(map.lordManager.lords.Select(l => l.loadID));
                ArrPair pair = ArrMakePair(map, out bool blocked);
                if (pair == null) return () => new[] { "arrivals R: fixture: " + (blocked ? "a lord already blocks F" : string.Join("; ", arrNow)) };
                WorldParty p = ArrHeld(pair);
                if (p == null) return () => new[] { "arrivals R: fixture: " + string.Join("; ", arrNow) };
                id = p.ID;
                ChoiceLetter_ArrivalHold letter = ArrLetters(p).FirstOrDefault();
                if (letter == null || !Find.Archive.Contains(letter)) bad.Add($"arrivals R: fixture: the letter is {(letter == null ? "not in the stack" : "not in the archive")}");
                Log.Message("[LivingWorld:test] arrivals R: fixture ready (a held merchant party, its letter in the stack and the archive)");
            }
            catch (Exception e)
            {
                bad.Add($"arrivals R: fixture: {e.GetType().Name}: {e.Message}");
            }
            return () =>
            {
                var problemsR = new List<string>();
                try
                {
                    if (id >= 0)
                    {
                        if (WorldParty.All.Any(p => p.ID == id) || Find.WorldObjects.AllWorldObjects.Any(o => o.ID == id)) problemsR.Add("arrivals R: the waiting party is still in the world after the preparation");
                        if (Find.LetterStack.LettersListForReading.Any(l => l is ChoiceLetter_ArrivalHold)) problemsR.Add("arrivals R: an arrival letter is still in the stack");
                        if (Find.Archive.ArchivablesListForReading.Any(l => l is ChoiceLetter_ArrivalHold)) problemsR.Add("arrivals R: an arrival letter is still in the archive");
                        if (ArrivalHolds.SendHome(id)) problemsR.Add("arrivals R: Send home worked after the preparation");
                    }
                    mark?.Cleanup(map);
                }
                catch (Exception e)
                {
                    problemsR.Add($"arrivals R: {e.GetType().Name}: {e.Message}");
                }
                ArrRestoreRelations();
                Log.Message($"[LivingWorld:test] arrivals R: checked after the preparation, {problemsR.Count} problems");
                return problemsR;
            };
        }
    }
}
