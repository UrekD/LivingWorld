using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "followups" (specs/v04-plan.md §4 A2 and §6 D; specs/followups.md): A03 the quiet famine recovery in a town's
    /// history (and, with D, the robbery memory of followed towns). Like the other plans it builds its own fixture (test
    /// towns on tiles near the colony) and gives back what it changed; the shared scenario registrations are bypassed for
    /// this plan (P0.1). The halfway save and reload carry the state across (a recovery list must survive the round trip).
    /// </summary>
    internal static partial class FollowupChecks
    {
        private const string T = "[LivingWorld:test] followups ";
        private static readonly List<string> problems = new List<string>();
        private static readonly List<string> skipNotes = new List<string>();
        private static int cases;
        private static bool ran;

        private sealed class Skip : Exception
        {
            internal Skip(string why) : base(why) { }
        }

        private static void Expect(string id, bool ok, string message)
        {
            if (!ok) problems.Add($"{id}: {message}");
        }

        private static void SkipNote(string line)
        {
            skipNotes.Add(line.Replace(T, ""));
            Log.Message(line);
        }

        private static int Now => Find.TickManager.TicksGame;

        internal static void Register()
        {
            if (AutoTest.Plan != "followups") return;
            // v0.4 N1 (review 09): G02's variant prepare hook is NOT registered here. It is added at the end of Run
            // (below), after every staging hook, so no stager runs after the preparation and nothing restages the
            // four cleared families before the save.
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(Mark);
            AutoTest.BeforeSave.Add(StageDynasty); // §11 lane A: the pending dynasty episode rides the halfway save (A02)
            AutoTest.BeforeSave.Add(G01StageBeforeSave); // v0.4 G lane B: G01 stages real production-shaped records immediately BeforeSave (§11); skipped in the variant
            // v0.4 round 2 lane F: G01's exact reload reads run FIRST (default plan only) — R1's clear-twice check records a
            // recovery onto the marker list (review 25) and ConsumeDynasty consumes the staged succession names, so a later
            // read would compare mid-flight state. The variant keeps its order (R1 requires the prepared clear there).
            if (!RemovalVariant) AutoTest.AfterReload.Add(G01AfterReload); // v0.4 G lane B: G01's reload reads
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.AfterReload.Add(ConsumeDynasty);
            if (RemovalVariant) AutoTest.AfterReload.Add(PreparedReloadChecks); // v0.4 G lane B: the prepared reload (variant); the default G01 reads are added first above (round 2 lane F)
            AutoTest.AfterReload.Add(RemovalVariant ? (Action)D01VariantSkip : D01AfterReload); // v0.4 review 25: the D01 reload reads are wired; v0.4 N1: the variant prepares before the save, so D01 has nothing left to read — loud SKIP
            AutoTest.Checks.Add(G02Checks); // G02's in-memory checks run last-but-one in the default suite (§11 G2); Finish returns the shared problems list
            AutoTest.Checks.Add(Finish);
        }

        // ---- The fixture -----------------------------------------------------------------------------------------

        private sealed class F
        {
            internal LivingWorldComponent comp;
            internal Map map;
            internal Faction facA, facB;
            internal readonly List<CompSettlementLife> towns = new List<CompSettlementLife>();
            internal readonly List<WorldParty> made = new List<WorldParty>();
            internal readonly List<FollowKey> followed = new List<FollowKey>();
            internal ChronicleLog.State chronicle;
            internal HashSet<Letter> lettersBefore;
            internal HashSet<WorldParty> partiesBefore;
            internal int followMax;
        }

        private static readonly FieldInfo MessagesField = AccessTools.Field(typeof(Messages), "liveMessages");

        private static int MessageCount() => ((List<Message>)MessagesField.GetValue(null)).Count;

        /// <summary>The fixture: two simulated non-player factions and enough passable tiles within the camp radius of the colony.</summary>
        private static F Fixture(out string why)
        {
            why = null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null)
            {
                why = "no component or no colony map";
                return null;
            }
            var f = new F { comp = comp, map = map, followMax = Tuning.T.followMax };
            foreach (FactionState fs in comp.factionStates)
            {
                Faction fac = fs?.faction;
                if (fac == null || fac.IsPlayer || fac.defeated || fac.loadID < 0 || fac.def.permanentEnemy) continue;
                if (!FactionState.IsSimulated(fac)) continue;
                if (f.facA == null) f.facA = fac;
                else if (f.facB == null) { f.facB = fac; break; }
            }
            if (f.facA == null || f.facB == null)
            {
                why = "the world has fewer than two simulated factions";
                return null;
            }
            f.partiesBefore = new HashSet<WorldParty>(WorldParty.All);
            f.lettersBefore = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            f.chronicle = comp.chronicle.Snapshot();
            return f;
        }

        /// <summary>A tile within the camp radius of the colony (the robbery scope), passable and camp-ok.</summary>
        private static List<PlanetTile> TilesNear(F f, int count)
        {
            PlanetTile home = f.map.Tile;
            float radius = Tuning.T.banditNearRadius;
            var pool = new List<PlanetTile>();
            Territory.PassableWithin(home, 24, pool);
            pool.RemoveAll(t => t == home || !Camps.TileOk(t));
            pool.RemoveAll(t => Find.WorldGrid.ApproxDistanceInTiles(home, t) > radius - 8f);
            pool.SortBy(t => Find.WorldGrid.ApproxDistanceInTiles(home, t));
            return pool.Take(count).ToList();
        }

        private static CompSettlementLife Town(F f, Faction fac, PlanetTile tile, string name)
        {
            var st = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
            st.Tile = tile;
            st.SetFaction(fac);
            st.Name = name;
            CompSettlementLife life = st.GetComponent<CompSettlementLife>();
            if (life == null) throw new Skip("the test town has no settlement life component");
            Find.WorldObjects.Add(st);
            Rand.PushState(0x464f4c4c); // "FOLL"
            try { SettlementEconomy.Seed(life); }
            finally { Rand.PopState(); }
            f.comp.activeSettlements.Add(life);
            f.comp.StateFor(fac).settlements.Add(life);
            f.towns.Add(life);
            return life;
        }

        private static FollowKey Follow(F f, CompSettlementLife life)
        {
            if (!Follows.Toggle(FollowKind.Town, life.Settlement.ID, life.Settlement.Label))
                throw new Skip($"the follow list is full ({f.followMax})");
            FollowKey key = f.comp.followed.Find(k => k.kind == FollowKind.Town && k.id == life.Settlement.ID);
            f.followed.Add(key);
            return key;
        }

        /// <summary>An NPC merchant party of <paramref name="fac"/> from <paramref name="origin"/> to <paramref name="dest"/>, loaded enough to be worth robbing (the CampChecks pattern).</summary>
        private static WorldParty Merchants(F f, CompSettlementLife origin, CompSettlementLife dest, Faction fac)
        {
            WorldParty m = WorldParty.Launch(LWPartyDefOf.LW_Merchants, fac, origin.Settlement, dest.Settlement);
            f.made.Add(m);
            m.silver = 500f;
            m.strength = 40f;
            m.cargo[0] = 60f;
            return m;
        }

        /// <summary>Travellers between two towns (the flag of NpcVisits), robbable like the CampChecks visitors.</summary>
        private static WorldParty Visitors(F f, CompSettlementLife origin, CompSettlementLife dest)
        {
            WorldParty v = WorldParty.Launch(LWPartyDefOf.LW_Visitors, origin.Settlement.Faction, origin.Settlement, dest.Settlement);
            f.made.Add(v);
            v.lw_npcVisit = true;
            v.strength = NpcVisits.People;
            return v;
        }

        /// <summary>A camp of the pirate faction standing on the tile, set up through the real arrival code (the CampChecks pattern).</summary>
        private static WorldParty Camp(F f, Faction fac, CompSettlementLife origin, PlanetTile tile)
        {
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_WarBand, fac, origin.Settlement, null, tile);
            f.made.Add(p);
            p.mission = Camps.Camp;
            p.strength = 100f;
            p.strengthPaid = 100f;
            p.Tile = tile;
            Camps.Begin(p);
            if (!p.Camping) throw new Skip($"precondition: the camp on tile {tile.tileId} did not set up");
            return p;
        }

        /// <summary>Announces a famine on the town (the daily step's announce branch).</summary>
        private static void Announce(CompSettlementLife s)
        {
            s.famineDays = 5;
            s.hunger = 0.5f;
            Narrative.SettlementDay(s, 0);
        }

        /// <summary>Clears the famine (the daily step's first zero) and runs it.</summary>
        private static void Clear(CompSettlementLife s)
        {
            s.famineDays = 0;
            Narrative.SettlementDay(s, 0);
        }

        /// <summary>
        /// Runs <paramref name="body"/> with the game clock moved on by <paramref name="ticks"/>, then puts it back (the pattern of
        /// PrisonerChecks.Hostages.HAdvance: a young game cannot be back-dated). Each famine cycle of a case gets its own day, so
        /// the recorded recovery ticks are the distinct ones real clears would produce.
        /// </summary>
        private static void Advance(int ticks, Action body)
        {
            int was = Find.TickManager.TicksGame;
            Find.TickManager.DebugSetTicksGame(was + ticks);
            try
            {
                body();
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(was);
            }
        }

        private static void Clean(F f)
        {
            Camps.TestRoll = null;
            Camps.ResetStatics();
            Sieges.ResetStatics();
            LivingWorldMod.Settings.banditCampFrequency = 1f;
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (!f.partiesBefore.Contains(p) && !p.Destroyed) p.Destroy();
            foreach (FollowKey k in f.followed)
                if (Follows.Is(k.kind, k.id)) Follows.Toggle(k.kind, k.id, k.label);
            f.followed.Clear();
            foreach (CompSettlementLife life in f.towns)
            {
                Settlement st = life.Settlement;
                if (st == null) continue;
                f.comp.activeSettlements.Remove(life);
                if (st.Faction != null) f.comp.StateFor(st.Faction).settlements.Remove(life);
                if (st.Spawned) st.Destroy();
            }
            f.towns.Clear();
            foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                if (!f.lettersBefore.Contains(l)) Find.LetterStack.RemoveLetter(l);
            if (MessagesField.GetValue(null) is List<Message> live) live.Clear();
            f.comp.chronicle.Restore(f.chronicle);
        }

        // ---- The cases -----------------------------------------------------------------------------------------------

        private static void Run()
        {
            ran = true;
            // v0.4 X (user decision 2026-12-18): the three followup displays ship OFF by default and gate their own
            // reads; this plan's cases read those lines, so the plan turns the three on for its checks and Finish puts
            // them back. Recording is never touched here: the saves are identical either way.
            wasShowRobbery = LivingWorldMod.Stored.showRobberyReports;
            wasShowRoad = LivingWorldMod.Stored.showRoadHistory;
            wasShowVisitor = LivingWorldMod.Stored.showVisitorRecalls;
            LivingWorldMod.Stored.showRobberyReports = true;
            LivingWorldMod.Stored.showRoadHistory = true;
            LivingWorldMod.Stored.showVisitorRecalls = true;
            F f = Fixture(out string why);
            if (f == null)
            {
                problems.Add($"followups: no fixture, nothing was exercised ({why})");
                return;
            }
            Case(f, "A1", AidThenClears);
            Case(f, "A2", Eviction);
            Case(f, "A3", Prehistory);
            Case(f, "A4", Capture);
            Case(f, "A5", Raze);
            Case(f, "A6", NoSideEffects);
            Case(f, "A7", HistoryOrder);
            Case(f, "A8", QuietSuppression);
            Case(f, "A9", WrappedHeights);
            Case(f, "A10", CachedLines);
            Case(f, "N1", FiguresSaved);
            Case(f, "D1", RobberyMemory);
            Case(f, "D2", RobberyCallSite);
            Case(f, "D02", RobberyPaceMatrix);
            Case(f, "D3", RobberyDisplayGate); // v0.4 X: OFF hides the robbery line, ON shows it
            // §11 lane A (specs/v04-plan.md): the A/B/C followup instances — A01–A03, B01, C01, C02.
            Case(f, "A01", RiseDetail);
            Case(f, "A02", DynastyPendingLive);
            Case(f, "A03", QuietRecovery);
            Case(f, "B01", SplitProduction);
            Case(f, "B02", SettlerArrival); // the arriving ordinary settler founds; taken sites refuse and count
            Case(f, "C01", SiegeEmphasisLogic);
            Case(f, "C02", CourierRows);
            Case(f, "D01", D01Aggregate); // v0.4 G lane B: the D01 row — constituent gates (D1/D2) plus the raze control (§11)
            Case(f, "G01", G01Seeded); // v0.4 G lane B: seed each landed detail, exact repeated reads, invariants, malformed collections
            Clean(f);
            RunE1(); // v0.4 4.7 E1: visitors remember a credited return (its own fixture; partial in FollowupChecks.E1.cs)
            E01Aggregate(); // v0.4 G lane B: the E01 row over the landed visitor-return suite (E01a-E01r)
            try { E02Addendum(); }
            catch (Skip s) { SkipNote($"E02: SKIP ({s.Message})"); } // v0.4 G lane B: the addendum row is not landed — loud SKIP, rerun when it lands
            RunFRoadHistory(); // v0.4 G lane B: the F01/F02 rows over the landed road-history suite (reflection-driven, ids remapped)
            Case(f, "F03", RoadDisplayGate); // v0.4 X: OFF hides the road rows, ON shows them, recording runs either way
            // The marker town for the halfway save (A03 "reload and clear twice"): created here, so the day's step initializes it
            // and the round-trip digest sees it on both sides; nothing gives it back — it is the point of the save.
            List<PlanetTile> markerTiles = TilesNear(f, 1);
            if (markerTiles.Count == 0) SkipNote("marker: SKIP (no passable tile within the camp radius)");
            else
            {
                markerTown = Town(f, f.facA, markerTiles[0], "Marker town");
                Follow(f, markerTown);
            }
            G01PrepareDest(f); // v0.4 G lane B: the destination town of G01's staged road pair (the save carries it)
            // v0.4 N1 (review 09): the variant's preparation is registered LAST, after RunE1 added EMark above and after
            // every other stager, so Mark/StageDynasty/G01Stage/EMark all run before it and nothing runs after it.
            // The finally keeps that promise even when a case above throws: the variant's reload hooks are chosen from
            // RemovalVariant alone, so the preparation must be registered whatever happened here.
            try { G02Populate(); } // v0.4 G lane B: G02 populates the four pre-cleanup details for the rest of the suite
            finally { if (RemovalVariant) AutoTest.BeforeSave.Add(G02VariantPrepare); }
        }

        /// <summary>v0.4 N1: the removal variant prepares before the save, so D01's reload reads have no staged memory
        /// left. Loud SKIP instead of a silent pass.</summary>
        private static void D01VariantSkip() =>
            SkipNote("D01 reload: SKIP (the removal variant prepared the world before the save; the staged robbery memory is gone)");

        // v0.4 review 26: per-case witnesses, tracked before any aggregate is reported.
        private static readonly HashSet<string> executedCases = new HashSet<string>();
        private static readonly HashSet<string> skippedCases = new HashSet<string>();
        private static readonly HashSet<string> failedCases = new HashSet<string>();

        // v0.4 X: the three experimental display settings as they were before the plan turned them on (Run) / restored (Finish).
        private static bool wasShowRobbery, wasShowRoad, wasShowVisitor;

        private static void Case(F f, string id, Action<F> body)
        {
            cases++;
            executedCases.Add(id);
            int before = problems.Count;
            f.chronicle = f.comp.chronicle.Snapshot();
            try
            {
                body(f);
                int added = problems.Count - before; // Expect persists immediately, so the delta is this case's own failures
                if (added == 0) Log.Message($"{T}{id}: ok");
                else { failedCases.Add(id); Log.Message($"{T}{id}: FAILED ({added} new problem(s))"); }
            }
            catch (Skip s)
            {
                skippedCases.Add(id);
                SkipNote($"{id}: SKIP ({s.Message})");
            }
            catch (Exception e)
            {
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}{id}: threw {e}");
            }
            finally
            {
                try { Clean(f); }
                catch (Exception e) { problems.Add($"{id}: the clean-up threw {e.GetType().Name}: {e.Message}"); }
            }
        }

        /// <summary>A1: aid completed while still hungry changes nothing; the first live zero records one recovery, a repeated zero none, and a second real famine a second recovery.</summary>
        private static void AidThenClears(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 1);
            if (tiles.Count == 0) throw new Skip("no passable tile within the camp radius");
            CompSettlementLife s = Town(f, f.facA, tiles[0], "Aid town");
            Announce(s);
            Expect("A1", s.famineAnnounced, "the famine did not announce");
            Expect("A1", s.recoveryTicks?.Count == 0, $"an announcement alone recorded {s.recoveryTicks?.Count ?? 0} recoveries");
            // Complete the town's aid while it is still hungry: the delivery must not clear the flag nor record anything.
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
            Expect("A1", request.done, "the aid did not complete");
            Expect("A1", s.famineAnnounced, "completing the aid cleared the announcement");
            Expect("A1", s.recoveryTicks?.Count == 0, $"completing the aid recorded {s.recoveryTicks?.Count ?? 0} recoveries");
            Narrative.SettlementDay(s, 0); // still hungry, still flagged: nothing
            Expect("A1", s.recoveryTicks?.Count == 0, "a day with the famine still running recorded a recovery");
            Clear(s);
            Expect("A1", !s.famineAnnounced, "the first zero did not consume the announcement");
            Expect("A1", s.recoveryTicks is { Count: 1 }, $"the first zero recorded {s.recoveryTicks?.Count ?? 0} recoveries");
            int first = s.recoveryTicks[0];
            Advance(1, () => Clear(s)); // a later zero with the flag consumed: no second recovery from one clear
            Expect("A1", s.recoveryTicks is { Count: 1 } && s.recoveryTicks[0] == first, "a repeated zero recorded another recovery");
            Advance(2, () => Announce(s)); // a second real famine, on its own day
            Advance(2, () => Clear(s));
            Expect("A1", s.recoveryTicks is { Count: 2 }, $"the second famine recorded {s.recoveryTicks?.Count ?? 0} recoveries");
            if (s.recoveryTicks is { Count: 2 })
                Expect("A1", s.recoveryTicks[1] > first, "the second recovery is not newer");
        }

        /// <summary>A2: five real clears on one town keep the four newest unique ticks, oldest evicted.</summary>
        private static void Eviction(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 1);
            if (tiles.Count == 0) throw new Skip("no passable tile within the camp radius");
            CompSettlementLife s = Town(f, f.facA, tiles[0], "Eviction town");
            int was = Find.TickManager.TicksGame;
            try
            {
                // One real clear per day, each on its own tick (the clock keeps moving across the cycles; Advance would reset it).
                for (int i = 0; i < 5; i++)
                {
                    Find.TickManager.DebugSetTicksGame(was + (i + 1) * GenDate.TicksPerDay);
                    Announce(s);
                    Clear(s);
                }
            }
            finally
            {
                Find.TickManager.DebugSetTicksGame(was);
            }
            List<int> ticks = s.recoveryTicks;
            Expect("A2", ticks is { Count: 4 }, $"five clears kept {ticks?.Count ?? 0} recoveries");
            if (ticks == null || ticks.Count != 4) return;
            Expect("A2", ticks.Distinct().Count() == 4, "the kept recoveries are not unique");
            bool asc = true;
            for (int i = 1; i < ticks.Count; i++)
                if (ticks[i] <= ticks[i - 1]) asc = false;
            Expect("A2", asc, "the kept recoveries are not ascending");
            Expect("A2", ticks[3] >= SimClock.TicksAbs - GenDate.TicksPerDay, "the newest kept recovery is not today");
        }

        /// <summary>A3: an announcement carried from prehistory counts on its first live clear; a famine announced and cleared inside prehistory leaves nothing to record.</summary>
        private static void Prehistory(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) throw new Skip("not two passable tiles within the camp radius");
            // Carried: announced in prehistory, still flagged at landing, cleared live once.
            CompSettlementLife carried = Town(f, f.facA, tiles[0], "Carried town");
            using (SimClock.History(-GenDate.TicksPerDay * 30))
            {
                Announce(carried);
                Expect("A3", carried.famineAnnounced, "the prehistory famine did not announce");
                Expect("A3", carried.recoveryTicks?.Count == 0, "prehistory recorded a recovery");
            }
            Expect("A3", carried.famineAnnounced, "the prehistory reset cleared the carried announcement");
            Narrative.SettlementDay(carried, 0); // still flagged, no zero: nothing
            Expect("A3", carried.recoveryTicks?.Count == 0, "a flagged town without a zero recorded a recovery");
            Clear(carried);
            Expect("A3", carried.recoveryTicks is { Count: 1 }, $"the first live clear of the carried announcement recorded {carried.recoveryTicks?.Count ?? 0} recoveries");
            // Nothing carried: announced and cleared inside prehistory, the flag is consumed there with no record.
            CompSettlementLife local = Town(f, f.facA, tiles[1], "Local town");
            using (SimClock.History(-GenDate.TicksPerDay * 30))
            {
                Announce(local);
                Clear(local);
                Expect("A3", !local.famineAnnounced, "the prehistory clear did not consume the announcement");
            }
            Expect("A3", local.recoveryTicks?.Count == 0, $"the prehistory famine recorded {local.recoveryTicks?.Count ?? 0} recoveries");
            Narrative.SettlementDay(local, 0);
            Expect("A3", local.recoveryTicks?.Count == 0, "the landing after a prehistory famine recorded a recovery");
        }

        /// <summary>A4: a town taken in occupation is still standing: its clear records a recovery.</summary>
        private static void Capture(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 1);
            if (tiles.Count == 0) throw new Skip("no passable tile within the camp radius");
            CompSettlementLife s = Town(f, f.facA, tiles[0], "Captured town");
            Announce(s);
            s.Settlement.SetFaction(f.facB);
            Expect("A4", s.Occupied, "the town is not occupied after the capture");
            Expect("A4", s.Active, "the captured town is no longer active");
            Clear(s);
            Expect("A4", s.recoveryTicks is { Count: 1 }, $"the capture clear recorded {s.recoveryTicks?.Count ?? 0} recoveries");
        }

        /// <summary>A5: razing a hungry town triggers nothing — no consumption, no record; the announcement stays until a zero, which never comes.</summary>
        private static void Raze(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 1);
            if (tiles.Count == 0) throw new Skip("no passable tile within the camp radius");
            CompSettlementLife s = Town(f, f.facA, tiles[0], "Razed town");
            Announce(s);
            s.Settlement.Destroy();
            Expect("A5", !s.Active, "the razed town is still active");
            Narrative.SettlementDay(s, 0); // the razed town is no longer simulated; if anything calls it, razing still triggers nothing
            Expect("A5", s.famineAnnounced, "the razing consumed the announcement");
            Expect("A5", s.recoveryTicks?.Count == 0, $"the razing recorded {s.recoveryTicks?.Count ?? 0} recoveries");
        }

        /// <summary>A6: a clear records nothing else: no letter, no message, no follow quota, no chronicle entry, and the town's aid request is untouched by it.</summary>
        private static void NoSideEffects(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 1);
            if (tiles.Count == 0) throw new Skip("no passable tile within the camp radius");
            CompSettlementLife s = Town(f, f.facA, tiles[0], "Quiet town");
            var request = new AidRequest
            {
                settlementId = s.Settlement.ID,
                issuerFactionId = s.Settlement.Faction.loadID,
                commodity = LWDefOf.LW_Food,
                wanted = 100f,
                delivered = 40f,
                deadlineTicks = Now + GenDate.TicksPerDay * 10,
            };
            f.comp.aidRequests.Add(request);
            Announce(s);
            int letters = Find.LetterStack.LettersListForReading.Count;
            int messages = MessageCount();
            int revision = Follows.Revision;
            int entries = f.comp.chronicle.entries.Count;
            Clear(s);
            Expect("A6", s.recoveryTicks is { Count: 1 }, "the clear did not record the recovery");
            Expect("A6", Find.LetterStack.LettersListForReading.Count == letters, "the clear added a letter");
            Expect("A6", MessageCount() == messages, "the clear added a message");
            Expect("A6", Follows.Revision == revision, "the clear moved the follow list");
            Expect("A6", f.comp.chronicle.entries.Count == entries, "the clear added a chronicle entry");
            Expect("A6", request.delivered == 40f && !request.done && !request.renewed, "the clear touched the town's aid request");
            f.comp.aidRequests.Remove(request);
        }

        /// <summary>A7: the history rows merge the town's chronicle entries with its recoveries, newest first, Chronicle first on ties, excluding the memory's own entry.</summary>
        private static void HistoryOrder(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 1);
            if (tiles.Count == 0) throw new Skip("no passable tile within the camp radius");
            CompSettlementLife s = Town(f, f.facA, tiles[0], "Ordered town");
            Settlement st = s.Settlement;
            s.recoveryTicks = new List<int> { 400, 500 };
            var mine = new List<ChronicleEntry>();
            for (int i = 0; i < 10; i++)
                mine.Add(new ChronicleEntry { id = i + 1, ticksAbs = (i + 10) * 100, worldObjectId = st.ID, defName = "LW_Famine", text = $"entry {i + 1}", tile = st.Tile });
            mine[1].ticksAbs = 500; // tie with the second recovery: the chronicle entry comes first
            var other = new ChronicleEntry { id = 100, ticksAbs = 450, worldObjectId = -5, defName = "LW_Famine", text = "elsewhere", tile = st.Tile };
            var history = new List<ChronicleEntry>(mine) { other };
            List<string> rows = WITab_SettlementLife.HistoryRows(history, s, null);
            Expect("A7", rows.Count == 12, $"the merged history has {rows.Count} rows, want 12");
            if (rows.Count != 12) return;
            Expect("A7", rows[0].Contains("entry 10") || rows[0].Contains("recovered"), "the newest row is not the newest entry");
            // The tie at 500: the chronicle entry (id 2) before the recovery at the same tick; then the recovery at 500, then the one at 400.
            int at500 = rows.FindIndex(r => r.EndsWith(": entry 2")); // lint-ok colon-capital: the entry is written by this test and drawn as it is
            int rec500 = rows.FindIndex(r => r.Contains("recovered from famine") && r.Contains(GenDate.DateFullStringAt(500, Longitude(st))));
            Expect("A7", at500 >= 0 && rec500 == at500 + 1, $"the tie at tick 500 is not chronicle-then-recovery (rows {at500}, {rec500})");
            // Excluding the memory's own entry.
            rows = WITab_SettlementLife.HistoryRows(history, s, mine[0].id);
            Expect("A7", !rows.Any(r => r.Contains("entry 1:")), "the memory's own entry is in the history");
            // Formatted at the town's longitude.
            rows = WITab_SettlementLife.HistoryRows(new List<ChronicleEntry>(), s, null);
            Expect("A7", rows.Count == 2, $"a town with two recoveries has {rows.Count} history rows");
            if (rows.Count == 2)
            {
                Vector2 ll = Longitude(st);
                string expected = "LW_Followup_Recovered".Translate(GenDate.DateFullStringAt(500, ll).Named("DATE"), st.Label.Named("TOWN")).Resolve();
                Expect("A7", rows[0] == expected, $"the recovery row is not formatted at the town's longitude ({rows[0]})");
                // The spec string pinned literally (v04-plan.md §4/§13): "{DATE} — {TOWN} recovered from famine." — an em dash,
                // not a colon (review 57af43c5092c F4).
                string literal = GenDate.DateFullStringAt(500, ll) + " — " + st.Label + " recovered from famine.";
                Expect("A7", expected == literal, $"the recovery key drifted from the spec string: \"{expected}\"");
                string zero = "LW_Followup_Recovered".Translate(GenDate.DateFullStringAt(500, Vector2.zero).Named("DATE"), st.Label.Named("TOWN")).Resolve();
                if (GenDate.DateFullStringAt(500, ll) != GenDate.DateFullStringAt(500, Vector2.zero))
                    Expect("A7", rows[0] != zero, "the recovery row ignores the town's longitude");
            }
        }

        /// <summary>
        /// A8 (review 57af43c5092c F1): the quiet "no news yet" label stands only when nothing is attached under the row —
        /// a robbery line or an attached quiet recovery suppresses it (specs/v04-plan.md §4: "Suppress
        /// LW_Region_FollowedQuiet when either summary exists"; specs/followups.md §A2). The row keeps its 46-point base and
        /// each attached summary adds its wrapped height.
        /// </summary>
        private static void QuietSuppression(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 3);
            if (tiles.Count < 3) throw new Skip("need three passable tiles within the camp radius");
            CompSettlementLife quiet = Town(f, f.facA, tiles[0], "Quiet town");
            CompSettlementLife robbed = Town(f, f.facA, tiles[1], "Robbed summary");
            CompSettlementLife healed = Town(f, f.facA, tiles[2], "Recovered summary");
            Follow(f, quiet);
            Follow(f, robbed);
            Follow(f, healed);
            Follows.NoteRobbery(Merchants(f, robbed, quiet, f.facA), SimClock.TicksAbs);
            healed.recoveryTicks = new List<int> { SimClock.TicksAbs };
            var page = new Page_Region();
            page.Rebuild(f.comp.chronicle);
            Text.Font = GameFont.Small;
            const float width = 500f;
            page.BuildRobberies(width);
            page.BuildRecoveries(width);
            Page_Region.FollowRow RowOf(CompSettlementLife t) => page.followRows.FirstOrDefault(r => r.key.kind == FollowKind.Town && r.key.id == t.Settlement.ID);
            Page_Region.FollowRow rq = RowOf(quiet), rr = RowOf(robbed), rh = RowOf(healed);
            Expect("A8", rq != null && rr != null && rh != null && rq.newest == null && rr.newest == null && rh.newest == null, "the three followed towns have no quiet row (a news entry leaked in)");
            if (rq == null || rr == null || rh == null) return;
            Expect("A8", !page.HasAttachedSummary(rq), "a row with no summary reports an attached summary (its quiet label would be wrongly suppressed)");
            Expect("A8", page.HasAttachedSummary(rr), "the robbery summary does not suppress the quiet label");
            Expect("A8", page.HasAttachedSummary(rh), "the recovery summary does not suppress the quiet label");
            Expect("A8", page.FollowRowHeight(rq, width) == 46f, $"the bare quiet row lost its base height: {page.FollowRowHeight(rq, width)}");
            Expect("A8", page.FollowRowHeight(rr, width) > 46f && page.FollowRowHeight(rh, width) > 46f, "the attached summaries did not add their wrapped heights");
        }

        /// <summary>
        /// A10: the cached robbery and recovery lines are those of the rows that stand now. Every rebuild makes new rows, so
        /// the lines of earlier ones are never read again; a draw without a rebuild still reads its lines from the cache.
        /// </summary>
        private static void CachedLines(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) throw new Skip("need two passable tiles within the camp radius");
            CompSettlementLife town = Town(f, f.facA, tiles[0], "Cached town");
            CompSettlementLife dest = Town(f, f.facB, tiles[1], "Cached dest");
            FollowKey key = Follow(f, town);
            Follows.NoteRobbery(Merchants(f, town, dest, f.facA), SimClock.TicksAbs);
            town.recoveryTicks = new List<int> { SimClock.TicksAbs };
            var page = new Page_Region();
            Text.Font = GameFont.Small;
            const float width = 500f;
            float Draw(bool rebuild)
            {
                if (rebuild) page.Rebuild(f.comp.chronicle);
                page.BuildRecoveries(width);
                page.BuildRobberies(width);
                Page_Region.FollowRow row = page.followRows.FirstOrDefault(r => r.key == key);
                return row == null ? 0f : page.FollowRowHeight(row, width);
            }
            float height = Draw(true);
            int lines = page.CachedLineCount, other = 0;
            Expect("A10", height > 46f && lines > 0, $"the town has no summary lines (height {height}, {lines} cached)");
            for (int i = 0; i < 100; i++)
                if (Draw(true) != height) other++;
            int after = page.CachedLineCount;
            for (int i = 0; i < 100; i++)
                if (Draw(false) != height) other++;
            Log.Message($"{T}A10: {lines} cached lines after one rebuild, {after} after 101, {page.CachedLineCount} after 100 more draws, {other} heights differ");
            Expect("A10", other == 0, $"{other} of 200 draws gave the row another height");
            Expect("A10", after == lines, $"{after} lines are held after 101 rebuilds, {lines} after one");
            Expect("A10", page.CachedLineCount == after, "a draw without a rebuild added lines");
        }

        /// <summary>N1: news that name nobody save no figures node, and a save with the old empty node reads the same.</summary>
        private static void FiguresSaved(F f)
        {
            var news = new List<ChronicleEntry>
            {
                new ChronicleEntry { id = 1, defName = "LW_Plague", text = "Nobody." },
                new ChronicleEntry { id = 2, defName = "LW_Plague", text = "None.", figures = new List<int>() },
                new ChronicleEntry { id = 3, defName = "LW_Plague", text = "Two.", figures = new List<int> { 7, 9 } },
            };
            string Told(List<ChronicleEntry> list) => string.Join("; ", list.Select(e => $"{e.id} {e.defName} {e.text} {(e.figures == null ? "null" : "[" + string.Join(",", e.figures) + "]")}"));
            string path = Path.Combine(Path.GetTempPath(), "lw-followups-" + Guid.NewGuid().ToString("N") + ".xml");
            List<ChronicleEntry> Load()
            {
                List<ChronicleEntry> loaded = null;
                Scribe.loader.InitLoading(path);
                try { Scribe_Collections.Look(ref loaded, "news", LookMode.Deep); }
                finally { Scribe.loader.FinalizeLoading(); }
                return loaded;
            }
            try
            {
                string told = Told(news);
                Scribe.saver.InitSaving(path, "Block");
                try { Scribe_Collections.Look(ref news, "news", LookMode.Deep); }
                finally { Scribe.saver.FinalizeSaving(); }
                string xml = File.ReadAllText(path), read = Told(Load());
                int nodes = xml.Split(new[] { "<figures" }, StringSplitOptions.None).Length - 1;
                const string nobody = "<text>Nobody.</text>", emptyNode = "<figures IsNull=\"True\" />";
                if (!xml.Contains(emptyNode)) File.WriteAllText(path, xml.Replace(nobody, nobody + emptyNode));
                string readOld = Told(Load());
                Log.Message($"{T}N1: {nodes} figures nodes saved for 3 news, one of them without a list; read back: {read}");
                Expect("N1", read == told, $"the news changed on a save: {told} -> {read}");
                Expect("N1", readOld == told, $"news with the empty node read differently: {told} -> {readOld}");
                Expect("N1", nodes == 2, $"{nodes} figures nodes were saved for the 2 news that hold a list");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        /// <summary>
        /// A9 (review 57af43c5092c F2): the robbery/recovery labels are measured with word wrap forced on and the player's
        /// setting restored around the measure, so the draw pass — which keeps the forced wrap through the followed section —
        /// draws them under the same wrap state their cached height was measured at. With the player's word wrap off, a long
        /// robbery line must keep its wrapped height instead of collapsing to one line inside a multi-line rect (the clip).
        /// </summary>
        private static void WrappedHeights(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) throw new Skip("need two passable tiles within the camp radius");
            CompSettlementLife town = Town(f, f.facA, tiles[0], "Wrap town");
            CompSettlementLife dest = Town(f, f.facB, tiles[1], "Wrap dest");
            FollowKey key = Follow(f, town);
            Follows.NoteRobbery(Merchants(f, town, dest, f.facA), SimClock.TicksAbs);
            town.recoveryTicks = new List<int> { SimClock.TicksAbs };
            var page = new Page_Region();
            page.Rebuild(f.comp.chronicle);
            Page_Region.FollowRow row = page.followRows.FirstOrDefault(r => r.key.kind == FollowKind.Town && r.key.id == town.Settlement.ID);
            string line = Follows.RobberyLine(key, SimClock.TicksAbs);
            Expect("A9", row != null && row.newest == null && line != null, "no quiet followed row with a robbery line to measure");
            if (row == null || line == null) return;
            const float width = 500f;
            bool wrapWas = Text.WordWrap;
            Text.Font = GameFont.Small;
            Text.WordWrap = false; // the player setting: off
            try
            {
                float oneLine = Text.CalcHeight(line, width - 250f) + 4f; // what an unwrapped measure caches
                page.BuildRobberies(width);
                page.BuildRecoveries(width);
                Expect("A9", !Text.WordWrap, "the build passes did not restore the player's word-wrap setting");
                Text.WordWrap = true;
                float robH = Text.CalcHeight(line, width - 250f) + 4f;
                string recText = "LW_Followup_Recovered".Translate(GenDate.DateFullStringAt(SimClock.TicksAbs, Longitude(town.Settlement)).Named("DATE"), town.Settlement.Label.Named("TOWN")).Resolve();
                float recH = Text.CalcHeight(recText, width - 250f) + 4f;
                Expect("A9", robH > oneLine, $"the test width {width} does not wrap the robbery line ({robH} vs {oneLine})");
                float h = page.FollowRowHeight(row, width);
                Expect("A9", h >= 46f + robH + recH - 0.5f, $"with word wrap off the followed row kept {h - 46f} points of summary height, want the wrapped {robH + recH}");
            }
            finally { Text.WordWrap = wrapWas; }
        }

        /// <summary>
        /// D1: the robbery memory merges by world day, saturates its counts, keeps today plus the six previous days (oldest pair
        /// evicted on write), hides expired pairs on read, and lives only on the followed key: unfollow deletes it, refollow starts
        /// empty, and a note for an origin that is not followed records nothing anywhere.
        /// </summary>
        private static void RobberyMemory(F f)
        {
            // Eight days on the clock first: the game may be younger than a day, and back-dating across zero
            // would truncate onto the wrong day (C# division truncates toward zero).
            Advance(8 * GenDate.TicksPerDay, () => RobberyMemoryDays(f));
        }

        private static void RobberyMemoryDays(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 3);
            if (tiles.Count < 3) throw new Skip("need three passable tiles within the camp radius");
            CompSettlementLife t1 = Town(f, f.facA, tiles[0], "Robbery town");
            CompSettlementLife t2 = Town(f, f.facA, tiles[1], "Cap town");
            CompSettlementLife t3 = Town(f, f.facB, tiles[2], "Expiry town");
            FollowKey k1 = Follow(f, t1);
            FollowKey k2 = Follow(f, t2);
            FollowKey k3 = Follow(f, t3);
            WorldParty m1 = Merchants(f, t1, t2, f.facA);
            WorldParty m2 = Merchants(f, t2, t1, f.facA);
            WorldParty m3 = Merchants(f, t3, t1, f.facB);
            int now = SimClock.TicksAbs;
            int today = now / GenDate.TicksPerDay;
            Expect("D1", k1.robberyDays?.Count == 0 && k1.robberyCounts?.Count == 0, $"a fresh follow starts with {k1.robberyDays?.Count ?? -1} robbery pairs");
            int v0 = k1.robberyVersion;
            Follows.NoteRobbery(m1, now);
            Follows.NoteRobbery(m1, now); // the same world day: merged into one pair, not appended
            Expect("D1", k1.robberyDays is { Count: 1 } && k1.robberyDays[0] == today && k1.robberyCounts is { Count: 1 } && k1.robberyCounts[0] == 2,
                $"two robberies the same day did not merge into one pair: [{string.Join(",", k1.robberyDays ?? new List<int>())}] x [{string.Join(",", k1.robberyCounts ?? new List<int>())}]");
            Expect("D1", k1.robberyVersion == v0 + 2, "the robbery version did not move with each note");
            string line = Follows.RobberyLine(k1, now);
            Expect("D1", line != null && line.StartsWith("Robberies ") && line.Contains(t1.Settlement.Label) && line.Contains("2"),
                $"the line does not tell the plural count and the town: {line}");
            for (int i = 7; i >= 0; i--) Follows.NoteRobbery(m2, now - i * GenDate.TicksPerDay); // eight distinct days: the oldest pair is evicted on write
            Expect("D1", k2.robberyDays is { Count: 7 } && k2.robberyCounts is { Count: 7 } && k2.robberyDays[0] == today - 6 && k2.robberyDays[6] == today,
                $"the cap did not keep the newest seven days: [{string.Join(",", k2.robberyDays ?? new List<int>())}]");
            for (int i = 1; i < k2.robberyDays.Count; i++)
                Expect("D1", k2.robberyDays[i - 1] < k2.robberyDays[i], "the kept pairs are not ascending by day");
            Follows.NoteRobbery(m3, now - 7 * GenDate.TicksPerDay); // seven days back: remembered but hidden on read
            Expect("D1", Follows.RobberyLine(k3, now) == null, $"a robbery seven days back is still shown: days=[{string.Join(",", k3.robberyDays ?? new List<int>())}] now={now} today={today}");
            Follows.NoteRobbery(m3, now - 6 * GenDate.TicksPerDay); // six days back: the oldest visible day
            string line3 = Follows.RobberyLine(k3, now);
            Expect("D1", line3 != null && line3.StartsWith("Robbery ") && line3.Contains(t3.Settlement.Label),
                $"the singular line is missing or wrong: {line3} days=[{string.Join(",", k3.robberyDays ?? new List<int>())}] x [{string.Join(",", k3.robberyCounts ?? new List<int>())}] today={today}");
            k1.robberyCounts[0] = int.MaxValue; // saturation: one more note must not overflow
            Follows.NoteRobbery(m1, now);
            Expect("D1", k1.robberyCounts[0] == int.MaxValue, "the count overflowed past saturation");
            Follows.Toggle(FollowKind.Town, t1.Settlement.ID, t1.Settlement.Label); // unfollow: the history goes with it
            Expect("D1", !Follows.Is(FollowKind.Town, t1.Settlement.ID), "the unfollow left the key");
            FollowKey again = Follow(f, t1); // refollow: a fresh key, empty history
            Expect("D1", again != k1 && again.robberyDays?.Count == 0 && Follows.RobberyLine(again, now) == null,
                "the refollow started with the old robbery history");
            Follows.Toggle(FollowKind.Town, t3.Settlement.ID, t3.Settlement.Label);
            Follows.NoteRobbery(m3, now); // an origin that is not followed records nothing anywhere
            Expect("D1", !Follows.Is(FollowKind.Town, t3.Settlement.ID), "a note for an unfollowed origin created a follow key");
        }

        /// <summary>
        /// D02 (specs/v04-plan.md §6, review 57af43c5092c F3): the robbery memory is identical at every bandit-camp frequency
        /// the slider allows — one standing local camp shared by the paces, a fresh followed origin per pace, a forced eligible
        /// loss: StatRobbed +1, summary count +1, dated text at each of 0.25×/1×/3×, and the pair expires on read seven days on.
        /// Recording runs in the ambush path, which the frequency slider does not touch (it scales camp spawning only).
        /// </summary>
        private static void RobberyPaceMatrix(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 5);
            if (tiles.Count < 5) throw new Skip("need five passable tiles within the camp radius");
            CompSettlementLife dest = Town(f, f.facB, tiles[1], "Pace dest");
            Camp(f, f.facB, dest, tiles[0]); // one standing camp, identical at every pace
            float frequency = LivingWorldMod.Settings.banditCampFrequency;
            Camps.TestRoll = 0f; // every eligible loss is robbed
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    float pace = i == 0 ? 0.25f : i == 1 ? 1f : 3f; // at 0 there are no camps
                    LivingWorldMod.Settings.banditCampFrequency = pace;
                    CompSettlementLife origin = Town(f, f.facA, tiles[2 + i], $"Pace {pace:0.##} origin");
                    FollowKey key = Follow(f, origin);
                    int robbed = Camps.StatRobbed;
                    WorldParty party = Merchants(f, origin, dest, f.facA);
                    party.Tile = tiles[0];
                    Expect("D02", Camps.TryAmbush(party) && Camps.StatRobbed == robbed + 1, $"the {pace:0.##}x pace did not rob the forced loss (StatRobbed {robbed} -> {Camps.StatRobbed})");
                    Expect("D02", key.robberyDays is { Count: 1 } && key.robberyCounts is { Count: 1 } && key.robberyCounts[0] == 1, $"the {pace:0.##}x pace noted {key.robberyCounts?.Count ?? 0} robbery pairs, want 1");
                    string line = Follows.RobberyLine(key, SimClock.TicksAbs);
                    int mid = (int)((long)(SimClock.TicksAbs / GenDate.TicksPerDay) * GenDate.TicksPerDay + GenDate.TicksPerDay / 2);
                    Expect("D02", line != null && line.Contains(origin.Settlement.Label) && line.Contains(GenDate.DateFullStringAt(mid, Vector2.zero)), $"the {pace:0.##}x pace has no dated summary line: {line}");
                    Expect("D02", Follows.RobberyLine(key, SimClock.TicksAbs + 7 * GenDate.TicksPerDay) == null, $"the {pace:0.##}x pace summary did not expire seven days on");
                }
            }
            finally
            {
                LivingWorldMod.Settings.banditCampFrequency = frequency;
                Camps.TestRoll = null;
            }
        }

        /// <summary>
        /// D2: the call site. A real robbery near the colony through TryAmbush notes the followed origin (merchant and travellers),
        /// the second robbery of the day is remembered even though its message is suppressed, escapes note nothing, and an origin
        /// that is not followed (or not owned by the victim's faction) notes nothing.
        /// </summary>
        private static void RobberyCallSite(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 3);
            if (tiles.Count < 3) throw new Skip("need three passable tiles within the camp radius");
            CompSettlementLife town = Town(f, f.facA, tiles[0], "Site town");
            CompSettlementLife dest = Town(f, f.facB, tiles[1], "Site dest");
            CompSettlementLife free = Town(f, f.facA, tiles[2], "Site free");
            FollowKey key = Follow(f, town);
            PlanetTile campTile = TilesNear(f, 1)[0];
            Camp(f, f.facB, dest, campTile);
            Camps.TestRoll = 0f; // every roll robs
            WorldParty m = Merchants(f, town, dest, f.facA);
            m.Tile = campTile;
            int robbed = Camps.StatRobbed, escaped = Camps.StatEscaped;
            int msgs = MessageCount();
            // The camp's own sighting message already took today's camp-message slot, so this robbery is remembered but sends
            // no popup - the spec's "even when the message is suppressed" case for free.
            Expect("D2", Camps.TryAmbush(m), "the merchant was not robbed");
            Expect("D2", Camps.StatRobbed == robbed + 1 && key.robberyDays is { Count: 1 } && key.robberyCounts is { Count: 1 } && key.robberyCounts[0] == 1,
                $"the first robbery did not note the followed origin: [{string.Join(",", key.robberyCounts ?? new List<int>())}]");
            Expect("D2", MessageCount() == msgs, $"the suppressed robbery of the day sent {MessageCount() - msgs} popups, expected 0");
            Sieges.ResetStatics(); // free the day's camp-message slot so the next robbery does announce
            msgs = MessageCount();
            WorldParty v = Visitors(f, town, dest);
            v.Tile = campTile;
            Expect("D2", Camps.TryAmbush(v), "the travellers were not robbed");
            Expect("D2", key.robberyCounts is { Count: 1 } && key.robberyCounts[0] == 2, "the travellers' robbery did not merge into today's pair");
            Expect("D2", MessageCount() == msgs + 1, $"the robbery with a free slot sent {MessageCount() - msgs} popups, expected 1");
            Camps.TestRoll = 0.999f; // above the clamp: the camp misses
            WorldParty m2 = Merchants(f, town, dest, f.facA);
            m2.Tile = campTile;
            Expect("D2", Camps.TryAmbush(m2) && Camps.StatEscaped == escaped + 1, "the missed merchant was not turned back");
            Expect("D2", key.robberyCounts is { Count: 1 } && key.robberyCounts[0] == 2, "an escape noted a robbery");
            Camps.TestRoll = 0f;
            WorldParty m3 = Merchants(f, free, town, f.facA);
            m3.Tile = campTile;
            Expect("D2", Camps.TryAmbush(m3) && Camps.StatRobbed == robbed + 3, "the free town's merchant was not robbed");
            Expect("D2", !Follows.Is(FollowKind.Town, free.Settlement.ID), "an unfollowed origin grew a follow key");
            WorldParty m4 = Merchants(f, town, dest, f.facA);
            m4.originId = dest.Settlement.ID; // the faction does not own this origin: nothing may be noted
            m4.Tile = campTile;
            Expect("D2", Camps.TryAmbush(m4) && Camps.StatRobbed == robbed + 4, "the mismatched merchant was not robbed");
            Expect("D2", !Follows.Is(FollowKind.Town, dest.Settlement.ID), "a mismatched origin grew a follow key");
            string line = Follows.RobberyLine(key, SimClock.TicksAbs);
            Expect("D2", line != null && !line.Contains(campTile.tileId.ToString()) && !line.Contains("tile"),
                $"the line carries a coordinate or a route: {line}");
        }

        private static Vector2 Longitude(Settlement st) => Territory.LayerOf(st.Tile) != null ? Find.WorldGrid.LongLatOf(st.Tile) : Vector2.zero;

        // ---- The halfway save and the reload ------------------------------------------------------------------------

        private static CompSettlementLife markerTown;
        private static List<int> markerRecoveries;
        private static List<int> markerRobberyDays, markerRobberyCounts;

        /// <summary>Gives the marker town its four recoveries and its robbery memory (the save carries them; the reload proves it).</summary>
        private static void Mark()
        {
            if (markerTown == null)
            {
                SkipNote("mark: SKIP (no marker town)");
                return;
            }
            int now = SimClock.TicksAbs;
            int q = System.Math.Max(1, now / 5); // fifths of the current tick back: every tick stays positive in a young game
            markerRecoveries = new List<int> { now - 4 * q, now - 3 * q, now - 2 * q, now - q }; // v0.4 review 25: all four strictly before the staged tick, so the post-reload clear's tick is distinct from every staged value (no tautology)
            markerTown.recoveryTicks = new List<int>(markerRecoveries);
            int today = now / GenDate.TicksPerDay;
            markerRobberyDays = new List<int> { System.Math.Max(0, today - 1), today }; // two visible days, or one when the game is younger than a day
            markerRobberyCounts = new List<int> { 2, 3 };
            FollowKey mk = LivingWorldComponent.Instance.followed.Find(k => k.kind == FollowKind.Town && k.id == markerTown.Settlement.ID);
            if (mk == null)
            {
                markerRobberyDays = null; // the reload check skips with it
                return;
            }
            mk.robberyDays = new List<int>(markerRobberyDays);
            mk.robberyCounts = new List<int>(markerRobberyCounts);
        }

        private static void AfterReload()
        {
            if (markerTown == null || markerRecoveries == null) return;
            cases++;
            try
            {
                CompSettlementLife s = LivingWorldComponent.WorldObjectById(markerTown.Settlement.ID)?.GetComponent<CompSettlementLife>();
                Expect("R1", s != null, "the marker town did not survive the reload");
                if (s == null) return;
                // v0.4 review 09: in the removal variant the preparation deliberately cleared the staged follow — R1 requires
                // that cleared follow (and the cleared recoveries and robbery memory) instead of their survival.
                if (RemovalVariant)
                {
                    Expect("R1", !Follows.Is(FollowKind.Town, markerTown.Settlement.ID), "the preparation did not clear the staged follow");
                    Expect("R1", s.recoveryTicks == null || s.recoveryTicks.Count == 0, "the marker town's recoveries survived the prepared reload");
                    FollowKey mkVariant = LivingWorldComponent.Instance.followed.Find(k => k != null && k.kind == FollowKind.Town && k.id == markerTown.Settlement.ID);
                    Expect("R1", mkVariant == null, "the staged follow key survived the prepared reload");
                    Log.Message($"{T}R1: ok (variant: the preparation cleared the staged follow, recoveries and robbery memory)");
                    return;
                }
                Expect("R1", Follows.Is(FollowKind.Town, markerTown.Settlement.ID), "the marker town is not followed after the reload");
                Expect("R1", s.recoveryTicks != null && markerRecoveries.SequenceEqual(s.recoveryTicks),
                    $"the recovery list did not survive: [{string.Join(",", s.recoveryTicks ?? new List<int>())}]");
                // A03: clear twice after the reload — the first clear records onto the surviving list (evicting its oldest), the repeat records nothing.
                // v0.4 review 25: the expected tick is derived BEFORE the clear (SimClock.TicksAbs cannot move inside it), never read off the result.
                int expectTick = SimClock.TicksAbs;
                Announce(s);
                Clear(s);
                List<int> want = new List<int> { markerRecoveries[1], markerRecoveries[2], markerRecoveries[3], expectTick };
                Expect("R1", s.recoveryTicks is { Count: 4 } && s.recoveryTicks.SequenceEqual(want),
                    $"the post-reload clear did not record onto the surviving list: [{string.Join(",", s.recoveryTicks)}] (expected tick {expectTick})");
                Clear(s);
                Expect("R1", s.recoveryTicks is { Count: 4 } && s.recoveryTicks.SequenceEqual(want),
                    $"the repeated zero after the reload recorded another recovery: [{string.Join(",", s.recoveryTicks)}]");
                // D on the reload: the robbery memory survived the round trip (merged onto one pair when the game is younger than a day).
                FollowKey mk = LivingWorldComponent.Instance.followed.Find(k => k.kind == FollowKind.Town && k.id == markerTown.Settlement.ID);
                if (mk != null && markerRobberyDays != null)
                {
                    List<int> wantDays = markerRobberyDays[0] == markerRobberyDays[1] ? new List<int> { markerRobberyDays[0] } : markerRobberyDays;
                    List<int> wantCounts = markerRobberyDays[0] == markerRobberyDays[1] ? new List<int> { 5 } : markerRobberyCounts;
                    Expect("R1", mk.robberyDays != null && mk.robberyDays.SequenceEqual(wantDays) && mk.robberyCounts.SequenceEqual(wantCounts),
                        $"the robbery memory did not survive: [{string.Join(",", mk.robberyDays ?? new List<int>())}] x [{string.Join(",", mk.robberyCounts ?? new List<int>())}]");
                    string rline = Follows.RobberyLine(mk, SimClock.TicksAbs);
                    Expect("R1", rline != null && rline.Contains("5"), $"the survived memory does not tell the count: {rline}");
                }
                Log.Message($"{T}R1: ok");
            }
            catch (Exception e)
            {
                problems.Add($"R1: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}R1: threw {e}");
            }
        }

        private static IEnumerable<string> Finish()
        {
            if (ran)
            {
                LivingWorldMod.Stored.showRobberyReports = wasShowRobbery;
                LivingWorldMod.Stored.showRoadHistory = wasShowRoad;
                LivingWorldMod.Stored.showVisitorRecalls = wasShowVisitor;
            }
            if (!ran) return problems;
            Log.Message($"{T}cases={cases}, parts or cases not run: {skipNotes.Count}{(skipNotes.Count == 0 ? "" : " [" + string.Join(" | ", skipNotes) + "]")}");
            return problems;
        }
    }
}