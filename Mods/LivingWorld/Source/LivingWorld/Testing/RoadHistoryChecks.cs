using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>The dated road history: F01 drives the recording rules through real deliveries, F02 the storage side, Organic reads the
    /// evidence the run itself produced.</summary>
    internal static class RoadHistoryChecks
    {
        private const string T = "[LivingWorld:test] roadshist ";
        private static readonly List<string> problems = new List<string>();
        private static readonly List<string> skipNotes = new List<string>();
        private static int cases;
        private static bool ran;

        // End-of-run checks may discard the history on purpose (PrepareForRemoval, the window), so the last daily reading is the record
        // Organic judges.
        private static int seenRows, seenArrivals;
        private static double seenUnits;
        private static bool seenAny;

        private static LivingWorldComponent comp;
        private static Faction facA, facB;
        private static readonly List<CompSettlementLife> towns = new List<CompSettlementLife>();
        private static HashSet<WorldParty> partiesBefore;
        private static HashSet<Letter> lettersBefore;
        private static ChronicleLog.State chronicle;
        private static int wasMaxParties, wasRoads, wasWorldParties;
        private static float wasBanditCamps;

        private sealed class Skip : Exception
        {
            internal Skip(string why) : base(why) { }
        }

        private static void Expect(List<string> bad, string id, bool ok, string message)
        {
            // Both sinks: the shared list is the record for the Case runner and Finish; the Organic consumer reads the returned list
            // alone.
            if (!ok) { problems.Add($"{id}: {message}"); bad.Add($"{id}: {message}"); }
        }

        private static void SkipNote(string line)
        {
            skipNotes.Add(line.Replace(T, ""));
            Log.Message(line);
        }

        internal static void Register()
        {
            if (AutoTest.Plan != "normal") return;
            if (Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1") return;
            AutoTest.DailyMetrics.Add(() =>
            {
                RoadState st = Roads.State;
                if (st == null) return "";
                double units = 0;
                int arrivals = 0;
                foreach (RoadDay d in st.history)
                {
                    if (d == null) continue;
                    units += d.units;
                    arrivals += d.arrivals;
                }
                seenRows = st.history.Count(d => d != null); // the last live reading of the run's own evidence
                seenUnits = units;
                seenArrivals = arrivals;
                seenAny = true;
                return $"roads history: rows={st.history.Count} units={units:F0} arrivals={arrivals}";
            });
            AutoTest.OnBegin.Add(Run);
            AutoTest.Checks.Add(Organic);
            AutoTest.Checks.Add(Finish);
        }

        private static IEnumerable<string> Finish()
        {
            return problems;
        }

        private static List<PlanetTile> Pool(int count)
        {
            Map map = Neighbourhood.Home;
            PlanetTile home = map.Tile;
            float radius = Tuning.T.banditNearRadius;
            var pool = new List<PlanetTile>();
            Territory.PassableWithin(home, 24, pool);
            pool.RemoveAll(t => t == home || !Camps.TileOk(t));
            pool.RemoveAll(t => Find.WorldGrid.ApproxDistanceInTiles(home, t) > radius - 8f);
            pool.SortBy(t => Find.WorldGrid.ApproxDistanceInTiles(home, t));
            return pool.Take(count).ToList();
        }

        private static CompSettlementLife Town(PlanetTile tile, Faction fac, string name)
        {
            var st = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
            st.Tile = tile;
            st.SetFaction(fac);
            st.Name = name;
            CompSettlementLife life = st.GetComponent<CompSettlementLife>();
            if (life == null) throw new Skip("the test town has no settlement life component");
            Find.WorldObjects.Add(st);
            Rand.PushState(0x52485354); // "RHST"
            try { SettlementEconomy.Seed(life); }
            finally { Rand.PopState(); }
            comp.activeSettlements.Add(life);
            comp.StateFor(fac).settlements.Add(life);
            towns.Add(life);
            return life;
        }

        private static WorldParty Merchants(Settlement origin, Settlement dest, Faction fac)
        {
            WorldParty m = WorldParty.Launch(LWPartyDefOf.LW_Merchants, fac, origin, dest);
            m.silver = 500f;
            m.strength = 40f;
            return m;
        }

        private static bool Reach(CompSettlementLife a, CompSettlementLife b) =>
            Find.WorldReachability.CanReach(a.Settlement.Tile, b.Settlement.Tile);

        /// <summary>Makes the fixture town smaller than its faction's largest other town, so it is no capital (a faction with no other town: left as it is).</summary>
        private static void BelowCapital(CompSettlementLife life)
        {
            Faction f = life.Settlement.Faction;
            float largest = 0f;
            foreach (CompSettlementLife s in comp.StateFor(f).settlements)
                if (s != life && s.Active && s.Settlement.Faction == f) largest = Math.Max(largest, s.population);
            if (largest > 0f && life.population >= largest) life.population = largest * 0.9f;
        }

        /// <summary>Steps <paramref name="p"/> until it stands on <paramref name="tile"/> (the CourierChecks march). A step stands for a tick, so a path
        /// search on it has that tick's budget: the game is paused here, and what other parties searched on this tick number would else hold it up for good.</summary>
        private static bool March(WorldParty p, PlanetTile tile)
        {
            for (int i = 0; p.Tile != tile && i < 35000; i++) p.StepForTest(freshPathBudget: p.NeedsPathForTest);
            return p.Tile == tile;
        }

        private static RoadDay RowAt(RoadState st, long pair, int day)
        {
            foreach (RoadDay d in st.history)
                if (d != null && d.pair == pair && d.day == day) return d;
            return null;
        }

        private static void AddRow(RoadState st, long pair, int day, double units, int arrivals) =>
            st.history.Add(new RoadDay { pair = pair, day = day, units = units, arrivals = arrivals });

        private static List<RoadDay> CopyRows(RoadState st) =>
            st.history.Select(d => new RoadDay { pair = d.pair, day = d.day, units = d.units, arrivals = d.arrivals }).ToList();

        private static void SetRows(RoadState st, List<RoadDay> rows)
        {
            st.history.Clear();
            st.history.AddRange(rows);
            st.RebuildHistoryIndex();
        }

        private static void Run()
        {
            ran = true;
            comp = LivingWorldComponent.Instance;
            if (comp == null)
            {
                problems.Add("roadshist: no component, nothing was exercised");
                return;
            }
            foreach (FactionState fs in comp.factionStates)
            {
                Faction fac = fs?.faction;
                if (fac == null || fac.IsPlayer || fac.defeated || fac.loadID < 0 || fac.def.permanentEnemy) continue;
                if (!FactionState.IsSimulated(fac)) continue;
                if (facA == null) facA = fac;
                else if (facB == null) { facB = fac; break; }
            }
            if (facA == null || facB == null)
            {
                problems.Add("roadshist: the world has fewer than two simulated factions");
                return;
            }
            partiesBefore = new HashSet<WorldParty>(WorldParty.All);
            lettersBefore = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            LivingWorldSettings s = LivingWorldMod.Settings;
            wasMaxParties = s.maxParties;
            wasRoads = s.roads ? 1 : 0;
            wasBanditCamps = s.banditCampFrequency;
            wasWorldParties = s.worldParties ? 1 : 0;
            Case("F01", F01);
            Case("F02", F02);
            foreach (string note in skipNotes) Log.Message($"{T}skip: {note}");
            foreach (string problem in problems) Log.Message($"{T}problem: {problem}");
            Log.Message($"{T}cases done: {cases}, skipped: {casesSkipped}, failed: {casesFailed}, problems: {problems.Count}");
        }

        private static int casesSkipped, casesFailed;

        private static void Case(string id, Func<List<string>> body)
        {
            cases++;
            int before = problems.Count;
            chronicle = comp.chronicle.Snapshot();
            try
            {
                body();
                int added = problems.Count - before; // Expect persists immediately, so the delta is this case's own failures
                if (added == 0) Log.Message($"{T}{id}: ok");
                else { casesFailed++; Log.Message($"{T}{id}: FAILED ({added} new problem(s))"); }
            }
            catch (Skip ex)
            {
                casesSkipped++;
                SkipNote($"{id}: SKIP ({ex.Message})");
            }
            catch (Exception e)
            {
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}{id}: threw {e}");
            }
            finally
            {
                try { Clean(); }
                catch (Exception e) { problems.Add($"{id}: the clean-up threw {e.GetType().Name}: {e.Message}"); }
            }
        }

        private static void Clean()
        {
            Camps.TestRoll = null;
            Camps.ResetStatics();
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (!partiesBefore.Contains(p) && !p.Destroyed) p.Destroy();
            foreach (CompSettlementLife life in towns)
            {
                Settlement st = life.Settlement;
                if (st == null) continue;
                comp.activeSettlements.Remove(life);
                if (st.Faction != null) comp.StateFor(st.Faction).settlements.Remove(life);
                if (st.Spawned) st.Destroy();
            }
            towns.Clear();
            LivingWorldSettings s = LivingWorldMod.Settings;
            s.maxParties = wasMaxParties;
            s.roads = wasRoads == 1;
            s.banditCampFrequency = wasBanditCamps;
            s.worldParties = wasWorldParties == 1;
            if (chronicle != null) comp.chronicle.Restore(chronicle);
            foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                if (!lettersBefore.Contains(l)) Find.LetterStack.RemoveLetter(l);
            if (MessagesField?.GetValue(null) is List<Message> live) live.Clear();
        }

        private static readonly FieldInfo MessagesField = AccessTools.Field(typeof(Messages), "liveMessages");

        private static List<string> F01()
        {
            var bad = new List<string>();
            List<PlanetTile> tiles = Pool(5);
            if (tiles.Count < 4) throw new Skip("not four passable tiles within the camp radius");
            LivingWorldSettings s = LivingWorldMod.Settings;
            if (!s.simulateEconomy) throw new Skip("the economy is not simulated");
            s.worldParties = true;
            s.banditCampFrequency = 0f;

            // The buyer must be at peace with the seller: a hostile buyer turns every moving merchant back
            // (ArrivedAtDestination unloads only a non-hostile destination), so no moving delivery would record.
            Faction buyer = facB;
            if (facA.HostileTo(facB))
            {
                buyer = null;
                foreach (FactionState fs in comp.factionStates)
                {
                    Faction f = fs?.faction;
                    if (f == null || f == facA || f.IsPlayer || f.defeated || f.loadID < 0 || f.def.permanentEnemy) continue;
                    if (!FactionState.IsSimulated(f) || facA.HostileTo(f)) continue;
                    buyer = f;
                    break;
                }
                if (buyer == null) throw new Skip("no simulated faction is at peace with the fixture seller");
            }

            CompSettlementLife a = Town(tiles[0], facA, "Hist town A");
            CompSettlementLife b = Town(tiles[1], buyer, "Hist town B");
            CompSettlementLife a2 = Town(tiles[2], facA, "Hist town A2"); // insurance: capturing A must not defeat facA
            if (!Reach(a, b)) throw new Skip("the two towns cannot reach each other");
            BelowCapital(a);
            BelowCapital(b);
            if (SettlementOps.CapitalOf(facA) == a.Settlement || SettlementOps.CapitalOf(buyer) == b.Settlement)
                throw new Skip("a fixture town is a capital");

            RoadState st = Roads.State;
            if (st == null) throw new Skip("no road state");
            CommodityDef good = Commodities.All[0];
            CommodityDef good2 = Commodities.All[1];
            long pair = Roads.PairKey(a.Settlement.ID, b.Settlement.ID);
            int today = RoadHistory.DayOf(SimClock.TicksAbs);

            List<RoadDay> rowsBefore = CopyRows(st);
            int versionBefore = st.historyVersion;
            float trafficBefore = st.traffic.TryGetValue(pair, out float t0) ? t0 : 0f;
            float[] stockA = (float[])a.stock.Clone(), stockB = (float[])b.stock.Clone();
            float recentA = a.recentTrade, recentB = b.recentTrade;
            float treasuryA = comp.StateFor(facA).treasury, treasuryB = comp.StateFor(buyer).treasury;
            int routesBefore = st.routes.Count, backoffBefore = st.backoff.Count;
            int robbedBefore = Camps.StatRobbed;

            RoadDay Row() => RowAt(st, pair, today);
            void StockBack()
            {
                Array.Copy(stockA, a.stock, a.stock.Length);
                Array.Copy(stockB, b.stock, b.stock.Length);
                a.recentTrade = recentA;
                b.recentTrade = recentB;
                comp.StateFor(facA).treasury = treasuryA;
                comp.StateFor(buyer).treasury = treasuryB;
            }

            try
            {
                s.maxParties = 0; // the ceiling is at or below zero: Send delivers at once whatever the live count
                a.stock[good.index] += 50f;
                RoadDay before = Row();
                Trade.Send(comp, a, b, good, 7f);
                RoadDay after = Row();
                Expect(bad, "F01", after != null && before == null, $"the instant delivery did not open the pair-day row ({before != null})");
                if (after != null)
                {
                    Expect(bad, "F01", Math.Abs(after.units - 7d) < 1e-4, $"the instant delivery recorded {after.units} units, not 7");
                    Expect(bad, "F01", after.arrivals == 0, $"the instant delivery recorded {after.arrivals} arrivals");
                }
                Expect(bad, "F01", Math.Abs((st.traffic.TryGetValue(pair, out float t1) ? t1 : 0f) - (trafficBefore + 7f)) < 1e-3f, "the instant delivery changed the traffic");
                StockBack();

                s.maxParties = WorldParty.All.Count + 30; // the ceiling is above the live count: Send launches
                a.stock[good.index] += 50f;
                RoadDay preMoving = Row();
                double preUnits = preMoving != null ? preMoving.units : double.NaN;
                int preArrivals = preMoving != null ? preMoving.arrivals : -1;
                var live = new HashSet<WorldParty>(WorldParty.All);
                Trade.Send(comp, a, b, good, 7f);
                List<WorldParty> launched = WorldParty.All.Where(p => !live.Contains(p)).ToList();
                Expect(bad, "F01", launched.Count == 1, $"the moving send launched {launched.Count} parties, not 1");
                if (launched.Count != 1) return bad;
                WorldParty p = launched[0];
                p.cargo[good2.index] = 3f;
                if (!March(p, b.Settlement.Tile)) throw new Skip("the merchant could not march to the buyer");
                today = RoadHistory.DayOf(SimClock.TicksAbs); // the march may have crossed midnight
                Expect(bad, "F01", p.phase == PartyPhase.Returning, $"the arrived merchant is {p.phase}, not Returning");
                Expect(bad, "F01", p.cargo.All(c => c <= 0f), "the arrived merchant still carries cargo");
                RoadDay moving = Row();
                Expect(bad, "F01", moving != null && !double.IsNaN(preUnits) && Math.Abs(moving.units - (preUnits + 10d)) < 1e-4, $"the moving delivery recorded {moving?.units.ToString() ?? "none"} units, not {preUnits.ToString()} + 10");
                Expect(bad, "F01", moving != null && moving.arrivals == preArrivals + 1, $"the unload recorded {moving?.arrivals.ToString() ?? "none"} arrivals, not {preArrivals} + 1");
                p.Destroy();

                // A seller lost in transit: the merchant leaves under the prior owner and the town is captured before
                // it unloads, so the pair gains no units and no arrival for it, though the goods reach the buyer.
                FactionState fsB = comp.StateFor(buyer);
                float techProgress = fsB.techProgress;
                int techBonus = fsB.techBonus, goalProgress = fsB.goalProgress;
                var pending = new List<int>(comp.pendingSplits ?? new List<int>());
                CompSettlementLife lifeA = a;
                float unrest = lifeA.unrest, prosperity = lifeA.prosperity, population = lifeA.population;
                int originalFactionId = lifeA.originalFactionId;
                int occupiedSinceTicks = lifeA.occupiedSinceTicks;
                int idA = a.Settlement.ID;
                WorldParty p3 = Merchants(a.Settlement, b.Settlement, facA); // dispatched under the prior owner, before the capture
                p3.cargo[good.index] = 5f;
                SettlementOps.Capture(a.Settlement, buyer);
                Expect(bad, "F01", a.Settlement.ID == idA, "the capture changed the town's id");
                Expect(bad, "F01", a.Settlement.Faction == buyer, "the capture did not change the owner");
                Expect(bad, "F01", !facA.defeated, "the capture defeated the fixture faction");
                RoadDay capBefore = Row();
                double capBeforeUnits = capBefore != null ? capBefore.units : double.NaN;
                int capBeforeArrivals = capBefore != null ? capBefore.arrivals : -1;
                if (!March(p3, b.Settlement.Tile)) throw new Skip("the merchant lost in transit could not march to the buyer");
                today = RoadHistory.DayOf(SimClock.TicksAbs); // the march may have crossed midnight
                // No "Returning": a merchant whose origin changed hands has no home to turn back to, so it disbands at the buyer.
                Expect(bad, "F01", p3.OwnedOrigin == null, "the merchant still owns an origin after the capture");
                Expect(bad, "F01", p3.cargo.All(c => c <= 0f), "the merchant lost in transit still carries cargo");
                RoadDay capAfter = Row();
                Expect(bad, "F01", capAfter != null && capBefore != null
                    && Math.Abs(capAfter.units - capBeforeUnits) < 1e-4 && capAfter.arrivals == capBeforeArrivals,
                    $"a seller lost in transit still counted against the pair ({capBeforeUnits.ToString()}->{capAfter?.units.ToString() ?? "none"}, {capBeforeArrivals}->{capAfter?.arrivals.ToString() ?? "none"})");
                Expect(bad, "F01", Math.Abs(b.stock[good.index] - (stockB[good.index] + 7f + 5f)) < 1e-3f, "the delivery of the lost seller did not reach the buyer's stock");
                if (!p3.Destroyed) p3.Destroy();

                s.maxParties = WorldParty.All.Count + 8; // pinned: the send delivers at once regardless of the live count
                a.stock[good.index] += 50f;
                RoadDay capSendBefore = Row();
                double capSendUnits = capSendBefore != null ? capSendBefore.units : double.NaN;
                int capSendArrivals = capSendBefore != null ? capSendBefore.arrivals : -1;
                Trade.Send(comp, a, b, good, 4f);
                RoadDay capSendAfter = Row();
                Expect(bad, "F01", capSendAfter != null && capSendBefore != null
                    && Math.Abs(capSendAfter.units - (capSendUnits + 4d)) < 1e-4 && capSendAfter.arrivals == capSendArrivals,
                    "the captured-town send did not count once against the unchanged pair");
                a.Settlement.SetFaction(facA);
                lifeA.unrest = unrest;
                lifeA.prosperity = prosperity;
                lifeA.population = population;
                lifeA.originalFactionId = originalFactionId;
                lifeA.occupiedSinceTicks = occupiedSinceTicks;
                fsB.techProgress = techProgress;
                fsB.techBonus = techBonus;
                fsB.goalProgress = goalProgress;
                comp.pendingSplits = pending;
                foreach (CompSettlementLife life in fsB.settlements) SettlementEconomy.RecomputeProfile(life);
                StockBack();

                // p4 marches while the camps are still off (the setting gates TryAmbush); then the camp sets up.
                WorldParty p4 = Merchants(a.Settlement, b.Settlement, facA);
                p4.cargo[good.index] = 7f;
                if (!March(p4, b.Settlement.Tile)) throw new Skip("the merchant could not march to the buyer");
                today = RoadHistory.DayOf(SimClock.TicksAbs);
                RoadDay delivered = Row();
                Expect(bad, "F01", delivered != null && delivered.arrivals >= 1, "the returning-leg merchant never delivered");
                s.banditCampFrequency = 1f;
                PlanetTile campTile = tiles[3];
                WorldParty camp = WorldParty.Launch(LWPartyDefOf.LW_WarBand, buyer, a.Settlement, null, campTile);
                camp.mission = Camps.Camp;
                camp.strength = 100f;
                camp.strengthPaid = 100f;
                camp.Tile = campTile;
                Camps.Begin(camp);
                Expect(bad, "F01", camp.Camping, "the camp did not set up");

                WorldParty p2 = Merchants(a.Settlement, b.Settlement, facA);
                p2.cargo[good.index] = 7f;
                Expect(bad, "F01", Camps.IsVictim(p2, buyer), "precondition: the outbound merchant is not a victim");
                RoadDay robBefore = Row();
                double robUnits = robBefore != null ? robBefore.units : double.NaN;
                int robArrivals = robBefore != null ? robBefore.arrivals : -1;
                p2.Tile = campTile;
                Camps.TestRoll = 0f;
                bool robbed = Camps.TryAmbush(p2);
                Camps.TestRoll = null;
                Expect(bad, "F01", robbed, "the forced roll did not rob the outbound merchant");
                Expect(bad, "F01", Camps.StatRobbed == robbedBefore + 1, $"the robbery was not counted ({Camps.StatRobbed} vs {robbedBefore + 1})");
                Expect(bad, "F01", p2.Destroyed, "the robbed outbound merchant was not disbanded");
                RoadDay robAfter = Row();
                Expect(bad, "F01", robAfter != null && robBefore != null
                    && Math.Abs(robAfter.units - robUnits) < 1e-6 && robAfter.arrivals == robArrivals,
                    "the outbound robbery changed the history");

                p4.silver = 500f;
                RoadDay robbedRow = Row();
                double robbedUnits = robbedRow != null ? robbedRow.units : double.NaN;
                int robbedArrivals = robbedRow != null ? robbedRow.arrivals : -1;
                p4.Tile = campTile;
                Camps.TestRoll = 0f;
                bool walked = Camps.TryAmbush(p4);
                Camps.TestRoll = null;
                Expect(bad, "F01", !walked, "the robbed returning merchant did not walk on");
                Expect(bad, "F01", !p4.Destroyed && p4.phase == PartyPhase.Returning, "the robbed returning merchant did not walk on");
                Expect(bad, "F01", Camps.StatRobbed == robbedBefore + 2, $"the returning robbery was not counted ({Camps.StatRobbed})");
                RoadDay afterRob = Row();
                Expect(bad, "F01", afterRob != null && robbedRow != null
                    && Math.Abs(afterRob.units - robbedUnits) < 1e-6 && afterRob.arrivals == robbedArrivals,
                    "the returning robbery undid the delivery");
                p4.Destroy();
                camp.Destroy();
                s.banditCampFrequency = 0f;

                s.maxParties = 0; // pinned: the instant path reaches the guard directly
                RoadDay histBefore = Row();
                double histUnits = histBefore != null ? histBefore.units : double.NaN;
                int histArrivals = histBefore != null ? histBefore.arrivals : -1;
                using (SimClock.History(-GenDate.TicksPerDay))
                {
                    a.stock[good.index] += 50f;
                    Trade.Send(comp, a, b, good, 2f);
                }
                RoadDay histAfter = Row();
                Expect(bad, "F01", histAfter != null && histBefore != null
                    && Math.Abs(histAfter.units - histUnits) < 1e-6 && histAfter.arrivals == histArrivals,
                    "a history generation recorded a delivery");
                StockBack();

                s.roads = false;
                s.maxParties = 0; // pinned: the send delivers at once whatever the live count
                a.stock[good.index] += 50f;
                RoadDay offBefore = Row();
                double offUnits = offBefore != null ? offBefore.units : double.NaN;
                Trade.Send(comp, a, b, good, 4f);
                RoadDay offAfter = Row();
                Expect(bad, "F01", offAfter != null && offBefore != null
                    && Math.Abs(offAfter.units - (offUnits + 4d)) < 1e-4,
                    "the roads switch suppressed the history");
                s.roads = true;
                StockBack();

                Expect(bad, "F01", st.routes.Count == routesBefore, $"the recording claimed {st.routes.Count - routesBefore} route(s)");
                Expect(bad, "F01", st.backoff.Count == backoffBefore, $"the recording claimed {st.backoff.Count - backoffBefore} backoff(s)");
            }
            finally
            {
                SetRows(st, rowsBefore);
                st.historyVersion = versionBefore;
                if (Math.Abs(trafficBefore) < 1e-6) st.traffic.Remove(pair);
                else st.traffic[pair] = trafficBefore;
                StockBack();
                s.maxParties = wasMaxParties;
                s.roads = wasRoads == 1;
                s.banditCampFrequency = wasBanditCamps;
                Camps.TestRoll = null;
            }
            return bad;
        }

        private static List<string> F02()
        {
            var bad = new List<string>();
            List<PlanetTile> tiles = Pool(4);
            if (tiles.Count < 4) throw new Skip("not four passable tiles within the camp radius");
            RoadState st = Roads.State;
            if (st == null) throw new Skip("no road state");
            // The reader is display-gated (off by default): this case turns the display on.
            // The assignment sits inside the try, so a staging throw leaves the switch at its found value.
            LivingWorldSettings s = LivingWorldMod.Settings;
            bool wasShowRoad = s.showRoadHistory;
            CompSettlementLife a = Town(tiles[0], facA, "Hist store A");
            CompSettlementLife b = Town(tiles[1], facB, "Hist store B");
            CompSettlementLife c = Town(tiles[2], facA, "Hist store C");
            long pairAB = Roads.PairKey(a.Settlement.ID, b.Settlement.ID);
            long pairAC = Roads.PairKey(a.Settlement.ID, c.Settlement.ID);
            int today = RoadHistory.DayOf(SimClock.TicksAbs);
            int ticks = SimClock.TicksAbs;
            List<RoadDay> rowsBefore = CopyRows(st);
            int routesBefore = st.routes.Count;

            try
            {
                s.showRoadHistory = true;
                SetRows(st, new List<RoadDay>
                {
                    new RoadDay { pair = pairAB, day = today, units = 5, arrivals = 0 },
                    new RoadDay { pair = pairAC, day = today, units = 3, arrivals = 2 },
                    new RoadDay { pair = pairAC, day = today - 1, units = 9, arrivals = 1 },
                });
                List<string> lines = RoadHistory.Lines(st, a.Settlement, ticks).ToList();
                string hint = "LW_Followup_RoadHint".Translate().Resolve();
                string yestDate = GenDate.DateFullStringAt((long)(today - 1) * GenDate.TicksPerDay + GenDate.TicksPerDay / 2, Vector2.zero);
                Expect(bad, "L1", lines.Count == 4, $"Lines returned {lines.Count} rows, expected 3 plus the hint");
                if (lines.Count == 4)
                {
                    bool bFirst = pairAB < pairAC; // ties by pair: the smaller key first
                    int hintIdx = bFirst ? 1 : 2; // the hint follows the zero-arrival row
                    Expect(bad, "L1", lines[0].Contains(bFirst ? b.Settlement.Label : c.Settlement.Label), $"the newest row is not the smaller-pair pair-day: {lines[0]}");
                    Expect(bad, "L1", lines[bFirst ? 2 : 1].Contains(bFirst ? c.Settlement.Label : b.Settlement.Label), $"the second row is not the other same-day pair-day: {lines[bFirst ? 2 : 1]}");
                    Expect(bad, "L1", lines[hintIdx] == hint, $"the zero-arrival hint is misplaced: {lines[hintIdx]}");
                    Expect(bad, "L1", lines[hintIdx - 1].Contains(b.Settlement.Label), $"the hint does not follow the zero-arrival row: {lines[hintIdx - 1]}");
                    Expect(bad, "L1", lines[3].Contains(c.Settlement.Label) && lines[3].Contains(yestDate), $"the third row is not yesterday's pair-day with C: {lines[3]}");
                }
                List<string> fromB = RoadHistory.Lines(st, b.Settlement, ticks).ToList();
                Expect(bad, "L1", fromB.Count == 2, $"Lines from B returned {fromB.Count} rows, expected 2");

                // An arrival-only row (zero units, which NormalizeHistory keeps) reads "0 units of goods", never "0.0000 units of goods".
                SetRows(st, new List<RoadDay> { new RoadDay { pair = pairAB, day = today, units = 0, arrivals = 1 } });
                lines = RoadHistory.Lines(st, a.Settlement, ticks).ToList();
                Expect(bad, "L1b", lines.Count == 1 && lines[0].Contains("— 0 units of goods") && !lines[0].Contains("0.0000"),
                    $"the arrival-only row does not read plain zero: [{string.Join(" | ", lines)}]");

                SetRows(st, new List<RoadDay>
                {
                    new RoadDay { pair = pairAB, day = today - 6, units = 4, arrivals = 1 },
                    new RoadDay { pair = pairAB, day = today - 7, units = 4, arrivals = 1 },
                });
                lines = RoadHistory.Lines(st, a.Settlement, ticks).ToList();
                Expect(bad, "L2", lines.Count == 1 && lines[0].Contains(b.Settlement.Label), $"the window edge is wrong: {lines.Count} row(s)");

                CompSettlementLife r1 = Town(tiles[3], facA, "Hist lost R1");
                SetRows(st, new List<RoadDay> { new RoadDay { pair = Roads.PairKey(a.Settlement.ID, r1.Settlement.ID), day = today, units = 6, arrivals = 0 } });
                lines = RoadHistory.Lines(st, a.Settlement, ticks).ToList();
                Expect(bad, "L3", lines.Count == 2 && lines[1] == "LW_Followup_RoadHint".Translate().Resolve(), $"a live endpoint row is missing: {lines.Count}");
                int lostId = r1.Settlement.ID;
                r1.Settlement.Destroy();
                lines = RoadHistory.Lines(st, a.Settlement, ticks).ToList();
                Expect(bad, "L3", lines.Count == 0, $"a lost endpoint row survived: {lines.Count}");
                var r2 = (Settlement)WorldObjectMaker.MakeWorldObject(tiles[3].LayerDef.SettlementWorldObjectDef);
                r2.Tile = tiles[3];
                r2.SetFaction(facA);
                r2.Name = "Hist lost R2";
                Find.WorldObjects.Add(r2);
                Expect(bad, "L3", r2.ID != lostId, "the resettled town reused the lost id");
                lines = RoadHistory.Lines(st, a.Settlement, ticks).ToList();
                Expect(bad, "L3", lines.Count == 0, $"a resettled town carried the lost row over: {lines.Count}");
                if (r2.Spawned) r2.Destroy();

                SetRows(st, new List<RoadDay> { new RoadDay { pair = pairAB, day = today, units = 5, arrivals = 1 } });
                int withRoads = RoadHistory.Lines(st, a.Settlement, ticks).Count();
                LivingWorldMod.Settings.roads = false;
                int withoutRoads = RoadHistory.Lines(st, a.Settlement, ticks).Count();
                LivingWorldMod.Settings.roads = true;
                Expect(bad, "L4", withRoads == withoutRoads && withRoads == 1, $"the roads switch changed Lines ({withRoads} vs {withoutRoads})");

                SetRows(st, new List<RoadDay> { new RoadDay { pair = pairAB, day = today, units = 5, arrivals = 0 } });
                for (int i = 0; i < RoadHistory.PairsPerDay - 1; i++)
                    AddRow(st, Roads.PairKey(a.Settlement.ID, 900000 + i), today, 1, 0);
                st.RebuildHistoryIndex();
                RoadHistory.Note(st, pairAB, ticks, 3d, 0);
                RoadDay cont = RowAt(st, pairAB, today);
                Expect(bad, "L5", cont != null && Math.Abs(cont.units - 8d) < 1e-6, $"an admitted pair did not continue: {cont?.units.ToString() ?? "none"}");
                int countBefore = st.history.Count;
                RoadHistory.Note(st, Roads.PairKey(a.Settlement.ID, 900500), ticks, 2d, 1);
                Expect(bad, "L5", st.history.Count == countBefore, $"a pair past the cap was admitted ({st.history.Count} vs {countBefore})");
                RoadHistory.Note(st, pairAC, ticks - 7 * GenDate.TicksPerDay, 1d, 1);
                Expect(bad, "L5", RowAt(st, pairAC, today - 7) == null, "a write did not prune the window");
                RoadHistory.Note(st, pairAC, (today - 6) * GenDate.TicksPerDay + 10, 1d, 1);
                Expect(bad, "L5", RowAt(st, pairAC, today - 6) != null, "the window edge was pruned");

                string dir = Path.Combine(Path.GetTempPath(), "lw-roadhistory-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.Append("<lw_roadHistory>");
                var order = new List<(int day, long pair, double units, int arrivals)>();
                for (int d = 0; d < RoadHistory.WindowDays; d++)
                    for (int i = 0; i < RoadHistory.PairsPerDay; i++)
                        order.Add((today - 6 + d, 700000L + d * 128 + i, 1 + (d * 128 + i) % 9, (d + i) % 3));
                foreach ((int day, long pair, double units, int arrivals) row in order.Shuffle())
                    sb.Append($"<li Class=\"LivingWorld.RoadDay\"><pair>{row.pair}</pair><day>{row.day}</day><units>{row.units.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}</units><arrivals>{row.arrivals}</arrivals></li>");
                sb.Append($"<li Class=\"LivingWorld.RoadDay\"><pair>700900</pair><day>{today}</day><units>5</units><arrivals>1</arrivals></li>");
                // duplicate of the last valid pair-day
                sb.Append($"<li Class=\"LivingWorld.RoadDay\"><pair>700895</pair><day>{today}</day><units>7</units><arrivals>2</arrivals></li>");
                // future
                sb.Append($"<li Class=\"LivingWorld.RoadDay\"><pair>700999</pair><day>{today + 1}</day><units>5</units><arrivals>1</arrivals></li>");
                sb.Append($"<li Class=\"LivingWorld.RoadDay\"><pair>700998</pair><day>-1</day><units>5</units><arrivals>1</arrivals></li>");
                // invalid day
                // invalid pair
                sb.Append($"<li Class=\"LivingWorld.RoadDay\"><pair>-1</pair><day>{today}</day><units>5</units><arrivals>1</arrivals></li>");
                // zero units and arrivals
                sb.Append($"<li Class=\"LivingWorld.RoadDay\"><pair>700997</pair><day>{today - 3}</day><units>0</units><arrivals>0</arrivals></li>");
                sb.Append("</lw_roadHistory>");
                RoadState loaded = LoadNode<RoadState>(dir, sb.ToString());
                Expect(bad, "L6", loaded != null && loaded.history != null, "the history did not load");
                if (loaded?.history != null)
                {
                    Expect(bad, "L6", loaded.history.Count == RoadHistory.MaxRecords, $"the load kept {loaded.history.Count} rows, expected {RoadHistory.MaxRecords}");
                    bool sorted = true;
                    foreach (RoadDay d in loaded.history)
                        if (d.pair <= 0 || d.day < today - 6 || d.day > today || d.arrivals < 0 || !double.IsFinite(d.units) || (d.units <= 0 && d.arrivals <= 0))
                            sorted = false;
                    for (int i = 1; i < loaded.history.Count; i++)
                    {
                        RoadDay prev = loaded.history[i - 1], cur = loaded.history[i];
                        if (cur.day < prev.day || (cur.day == prev.day && cur.pair <= prev.pair)) sorted = false;
                    }
                    Expect(bad, "L6", sorted, "the loaded history is not sorted or carries invalid rows");
                    Expect(bad, "L6", loaded.historyIndex != null && loaded.historyIndex.Count == loaded.history.Count, "the index was not rebuilt");
                    Expect(bad, "L6", RowAt(loaded, 700900, today) == null, "a pair past the cap survived the load");
                    Expect(bad, "L6", RowAt(loaded, 700999, today + 1) == null, "a future row survived the load");
                    Expect(bad, "L6", RowAt(loaded, 700997, today - 3) == null, "a zero row survived the load");
                    Expect(bad, "L6", loaded.historyVersion == 0, $"the loaded version is {loaded.historyVersion}, expected 0");
                    int dup = loaded.history.Count(d => d.pair == 700895 && d.day == today);
                    Expect(bad, "L6", dup == 1, $"the duplicate pair-day loaded {dup} times");
                }
                LivingWorldMod.Settings.roads = false;
                RoadState loadedOff = LoadNode<RoadState>(dir, sb.ToString());
                LivingWorldMod.Settings.roads = true;
                bool same = loaded != null && loadedOff != null && loaded.history.Count == loadedOff.history.Count;
                if (same)
                    for (int i = 0; i < loaded.history.Count; i++)
                        if (loaded.history[i].pair != loadedOff.history[i].pair || loaded.history[i].day != loadedOff.history[i].day
                            || loaded.history[i].units != loadedOff.history[i].units || loaded.history[i].arrivals != loadedOff.history[i].arrivals)
                        {
                            same = false;
                            break;
                        }
                Expect(bad, "L6", same, "the reload with the roads switch off differs");
                RoadState old = LoadNode<RoadState>(dir, "<unusedNote>5</unusedNote>");
                Expect(bad, "L6", old != null && old.history != null && old.history.Count == 0 && (old.historyIndex?.Count ?? -1) == 0, "an old save did not load an empty history");

                RoadState st2 = new RoadState();
                RoadHistory.Note(st2, pairAB, ticks, double.MaxValue, 1);
                RoadHistory.Note(st2, pairAB, ticks, double.MaxValue, 2);
                RoadDay sat = RowAt(st2, pairAB, today);
                Expect(bad, "L7", sat != null && sat.units == double.MaxValue, $"the saturated units are {sat?.units.ToString() ?? "none"}");
                Expect(bad, "L7", sat != null && sat.arrivals == 3, $"the saturated arrivals are {sat?.arrivals.ToString() ?? "none"}");
                RoadHistory.Note(st2, pairAB, ticks, -5d, 0);
                Expect(bad, "L7", sat != null && Math.Abs(sat.units - double.MaxValue) < 1e-6 && sat.arrivals == 3, "a negative delivery was recorded");
                RoadHistory.Note(st2, -1, ticks, 5d, 1);
                Expect(bad, "L7", st2.history.Count == 1, $"an invalid pair was recorded ({st2.history.Count} rows)");
                RoadHistory.Note(st2, pairAB, ticks + 2 * GenDate.TicksPerDay, 5d, 1);
                Expect(bad, "L7", st2.history.Count == 1, $"a future delivery was recorded ({st2.history.Count} rows)");

                Expect(bad, "L8", st.routes.Count == routesBefore, $"the storage cases claimed {st.routes.Count - routesBefore} route(s)");
            }
            finally
            {
                SetRows(st, rowsBefore);
                LivingWorldMod.Settings.roads = true;
                LivingWorldMod.Settings.showRoadHistory = wasShowRoad;
            }
            return bad;
        }

        private static List<string> Organic()
        {
            var bad = new List<string>();
            RoadState st = Roads.State;
            if (st == null || !ran)
            {
                bad.Add("organic: no road state (the cases did not run)");
                return bad;
            }
            int rows = st.history.Count(d => d != null);
            double units = st.history.Where(d => d != null).Sum(d => d.units);
            int arrivals = st.history.Where(d => d != null).Sum(d => d.arrivals);
            if (rows <= 0 && seenAny)
            {
                Log.Message($"{T}organic: the live history is empty at the end of the run (rows {rows}, units {units:F0}, "
                    + $"arrivals {arrivals}); judging the last daily reading of the run's own evidence "
                    + $"(rows {seenRows}, units {seenUnits:F0}, arrivals {seenArrivals})");
                rows = seenRows;
                units = seenUnits;
                arrivals = seenArrivals;
            }
            Log.Message($"{T}organic: rows={rows} units={units:F0} arrivals={arrivals}");
            // Write to the returned list only: Finish would report the shared problems again.
            if (rows <= 0) bad.Add("organic: the run left no road-history rows");
            if (units <= 0) bad.Add("organic: the run left no positive attributed volume");
            if (arrivals < 1) bad.Add("organic: the run left no actual arrival on a pair-day");
            return bad;
        }

        /// <summary>A scribe node read from a hand-written file (the RoadChecks R-T10 pattern).</summary>
        private static T LoadNode<T>(string dir, string body) where T : class, IExposable
        {
            string file = Path.Combine(dir, "node.xml");
            File.WriteAllText(file, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Block><rec Class=\"" + typeof(T).FullName + "\">" + body + "</rec></Block>");
            T loaded = null;
            Scribe.loader.InitLoading(file);
            try
            {
                Scribe_Deep.Look(ref loaded, "rec");
            }
            finally
            {
                Scribe.loader.FinalizeLoading();
            }
            return loaded;
        }
    }

    internal static class RoadHistoryShuffle
    {
        internal static List<T> Shuffle<T>(this List<T> list)
        {
            var copy = new List<T>(list);
            for (int i = copy.Count - 1; i > 0; i--)
            {
                int j = Rand.Range(0, i + 1);
                (copy[i], copy[j]) = (copy[j], copy[i]);
            }
            return copy;
        }
    }
}
