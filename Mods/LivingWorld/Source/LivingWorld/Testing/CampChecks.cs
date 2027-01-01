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
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "bandits" (specs/bandits.md): c1 spawn, c2 ambush, c3 who is not a victim, c4 towns clearing camps, c5 the colony's attack, c6 faults, c7 reload (before and after the halfway save), c8 the
    /// truth rule, c9 message spam, c10 the RNG, c11 removal (the run's last check). Every case builds its own fixture from the world (a pirate town, two towns of one faction whose merchants' path
    /// crosses a tile a camp may stand on) and gives back what it changed, or SKIPs loudly with the reason; the real hooks are driven (a party's own TickInterval walks it through the camp's tile).
    /// Plan "banditsaccept" is the tuning acceptance run (30 days; the colony is kept alive and the world's own camps are counted).
    /// </summary>
    internal static partial class CampChecks
    {
        private const string T = "[LivingWorld:test] camps ";
        private const int Expected = 16;
        private static readonly List<string> problems = new List<string>();
        private static int cases;
        private static bool ran;

        private sealed class Skip : Exception
        {
            internal Skip(string why) : base(why) { }
        }

        internal static void Register()
        {
            AutoTest.DailyMetrics.Add(Camps.MetricsLine);
            if (AutoTest.Plan == "banditsaccept")
            {
                RegisterAcceptance();
                return;
            }
            if (AutoTest.Plan == "agencyremoval") AutoTest.OnBegin.Add(RemovalFixture);
            if (AutoTest.Plan != "bandits") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(string id, bool ok, string message)
        {
            if (!ok) problems.Add($"{id}: {message}");
        }

        private static int Now => Find.TickManager.TicksGame;

        /// <summary>Every case or part that did not run for want of a precondition: logged where it happens, listed again in the plan's last line (a skipped part is never a silent pass).</summary>
        private static readonly List<string> skipNotes = new List<string>();

        private static void SkipNote(string line)
        {
            skipNotes.Add(line.Replace(T, ""));
            Log.Message(line);
        }

        // ---- The fixture -----------------------------------------------------------------------------------------

        private sealed class X
        {
            internal LivingWorldComponent comp;
            internal Map map;
            internal Faction pirate, npc;
            internal FactionState pirateState, npcState;
            internal CompSettlementLife pirateTown, h, d;
            /// <summary>A tile on the path h to d (and, when <see cref="returns"/>, back) a camp may stand on.</summary>
            internal PlanetTile cross = PlanetTile.Invalid;
            internal bool returns;
            internal readonly List<WorldParty> made = new List<WorldParty>();
            internal readonly List<Caravan> caravans = new List<Caravan>();
            internal readonly List<Thing> things = new List<Thing>();
            internal readonly List<Pawn> pawns = new List<Pawn>();
            internal readonly List<Site> sites = new List<Site>();
            internal HashSet<WorldParty> partiesBefore;
            internal HashSet<Letter> lettersBefore;
            internal ChronicleLog.State chronicle;
            internal List<Deed> deedsBefore;
            internal List<IncidentContext> contextsBefore;
            internal readonly Dictionary<CompSettlementLife, float> garrisons = new Dictionary<CompSettlementLife, float>();
            internal bool campEver;
            internal int clock, maxParties;
            internal LivingWorldTuningDef tuning;
            internal float chanceNear, chanceFar, clearChance;
            internal int maxCamps, maxWorld;
            internal readonly Dictionary<FactionState, float> treasuries = new Dictionary<FactionState, float>();
            internal float[] hStock, dStock;
            internal readonly Dictionary<CompSettlementLife, float[]> stocks = new Dictionary<CompSettlementLife, float[]>();
        }

        private static readonly FieldInfo MessagesField = AccessTools.Field(typeof(Messages), "liveMessages");
        private static readonly MethodInfo TickInterval = AccessTools.Method(typeof(WorldParty), "TickInterval", new[] { typeof(int) });

        private static int MessageCount() => ((List<Message>)MessagesField.GetValue(null)).Count;

        private static (ulong state, int stack) RandState()
        {
            Traverse rand = Traverse.Create(typeof(Rand));
            return (rand.Property("StateCompressed").GetValue<ulong>(), rand.Field("stateStack").GetValue<Stack<ulong>>().Count);
        }

        private static List<CompSettlementLife> TownsOf(FactionState fs, PlanetLayer layer) =>
            fs.settlements.Where(s => s.Active && s.Settlement != null && s.Settlement.Spawned && s.Settlement.Faction == fs.faction && s.Settlement.Tile.Layer == layer).ToList();

        /// <summary>The fixture: null (the case SKIPs) when the world has no pirate town or no two towns of a faction whose way crosses a tile a camp may stand on.</summary>
        private static X Fixture(LivingWorldComponent comp, Map map, out string why, PlanetTile? only = null)
        {
            why = null;
            comp.RebuildIndexes(seedMissing: true);
            PlanetLayer layer = map.Tile.Layer;
            var x = new X { comp = comp, map = map, tuning = Tuning.T };
            foreach (FactionState fs in comp.factionStates)
            {
                if (fs.faction == null || !Camps.Eligible(fs.faction)) continue;
                CompSettlementLife best = TownsOf(fs, layer).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, map.Tile)).FirstOrDefault();
                if (best == null) continue;
                if (x.pirateTown == null || Find.WorldGrid.ApproxDistanceInTiles(best.Settlement.Tile, map.Tile) < Find.WorldGrid.ApproxDistanceInTiles(x.pirateTown.Settlement.Tile, map.Tile))
                    (x.pirate, x.pirateState, x.pirateTown) = (fs.faction, fs, best);
            }
            if (x.pirateTown == null)
            {
                why = "no pirate faction with a town on the colony's layer";
                return null;
            }
            var pairs = new List<(FactionState fs, CompSettlementLife a, CompSettlementLife b, float d)>();
            foreach (FactionState fs in comp.factionStates)
            {
                if (fs.faction == null || fs.faction.defeated || fs.faction.IsPlayer || fs.faction.def.permanentEnemy || !FactionState.IsSimulated(fs.faction)) continue;
                List<CompSettlementLife> towns = TownsOf(fs, layer);
                for (int i = 0; i < towns.Count; i++)
                    for (int j = i + 1; j < towns.Count; j++)
                    {
                        float d = Find.WorldGrid.ApproxDistanceInTiles(towns[i].Settlement.Tile, towns[j].Settlement.Tile);
                        if (d >= 7f && d <= 30f) pairs.Add((fs, towns[i], towns[j], d));
                    }
            }
            foreach (var pair in pairs.OrderBy(p => Find.WorldGrid.ApproxDistanceInTiles(p.a.Settlement.Tile, map.Tile)).Take(14))
            {
                if (!Find.WorldReachability.CanReach(pair.a.Settlement.Tile, pair.b.Settlement.Tile)) continue;
                if (!TryCrossing(x, pair.fs, pair.a, pair.b, only)) continue;
                x.npc = pair.fs.faction;
                x.npcState = pair.fs;
                x.h = pair.a;
                x.d = pair.b;
                break;
            }
            if (x.d == null)
            {
                why = "no two towns of one faction whose road between them crosses a tile a camp may stand on";
                return null;
            }
            Take(x);
            return x;
        }

        /// <summary>The path of a probe merchant party h to d, and the first tile on it (at least two steps in) a camp may stand on; <see cref="X.returns"/> when the way back crosses it too.</summary>
        private static bool TryCrossing(X x, FactionState fs, CompSettlementLife a, CompSettlementLife b, PlanetTile? only)
        {
            WorldParty probe = WorldParty.Launch(LWPartyDefOf.LW_Merchants, fs.faction, a.Settlement, b.Settlement);
            WorldParty back = null;
            try
            {
                probe.LimitTravelTime(int.MaxValue);
                List<PlanetTile> way = PathOf(probe);
                back = WorldParty.Launch(LWPartyDefOf.LW_Merchants, fs.faction, a.Settlement, b.Settlement);
                back.Tile = b.Settlement.Tile;
                back.TurnBack();
                back.LimitTravelTime(int.MaxValue);
                for (int i = 2; i < way.Count - 2; i++)
                {
                    if (only.HasValue ? way[i] != only.Value : !Camps.TileOk(way[i]) || way[i] == probe.Tile) continue;
                    x.cross = way[i];
                    x.returns = back.PathAheadHas(way[i]);
                    return true;
                }
                return false;
            }
            finally
            {
                if (!probe.Destroyed) probe.Destroy();
                if (back != null && !back.Destroyed) back.Destroy();
            }
        }

        private static List<PlanetTile> PathOf(WorldParty p)
        {
            var way = new List<PlanetTile>();
            PlanetTile goal = p.GoalTile;
            for (int k = 0; k < 400; k++)
            {
                PlanetTile t = p.PeekPath(k);
                if (way.Count > 0 && way[way.Count - 1] == t) break;
                way.Add(t);
                if (t == goal) break;
            }
            return way;
        }

        private static void Take(X x)
        {
            x.partiesBefore = new HashSet<WorldParty>(WorldParty.All);
            x.lettersBefore = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            x.chronicle = x.comp.chronicle.Snapshot();
            x.deedsBefore = x.comp.deeds.ToList();
            x.contextsBefore = x.comp.contexts.ToList();
            x.campEver = x.comp.campEver;
            x.clock = x.comp.campClockStartTick;
            x.maxParties = LivingWorldMod.Stored.maxParties;
            LivingWorldTuningDef t = x.tuning;
            x.chanceNear = t.banditSpawnChanceNear;
            x.chanceFar = t.banditSpawnChanceFar;
            x.clearChance = t.banditClearChance;
            x.maxCamps = t.banditMaxCamps;
            x.maxWorld = t.banditMaxWorld;
            x.treasuries.Clear();
            foreach (FactionState state in x.comp.factionStates) x.treasuries[state] = state.treasury;
            x.hStock = (float[])x.h.stock.Clone();
            x.dStock = (float[])x.d.stock.Clone();
            x.garrisons.Clear();
            x.stocks.Clear();
            foreach (FactionState fs in x.comp.factionStates)
                foreach (CompSettlementLife s in fs.settlements)
                {
                    x.garrisons[s] = s.garrison;
                    x.stocks[s] = (float[])s.stock.Clone();
                }
        }

        /// <summary>Gives back what a case made and changed.</summary>
        private static void Clean(X x)
        {
            CloseQuestions();
            Camps.TestRoll = null;
            Camps.TestNoColony = false;
            Camps.TestRefusedTiles.Clear();
            Interception.TestNoMap = false;
            LivingWorldMod.Stored.banditCampFrequency = 1f;
            LivingWorldMod.Stored.maxParties = x.maxParties;
            LivingWorldTuningDef t = x.tuning;
            t.banditSpawnChanceNear = x.chanceNear;
            t.banditSpawnChanceFar = x.chanceFar;
            t.banditClearChance = x.clearChance;
            t.banditMaxCamps = x.maxCamps;
            t.banditMaxWorld = x.maxWorld;
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (!x.partiesBefore.Contains(p) && !p.Destroyed) p.Destroy();
            foreach (Caravan c in x.caravans) RoadChecks.DisposeCaravan(c);
            x.caravans.Clear();
            foreach (Thing th in x.things)
                if (!th.Destroyed) th.Destroy();
            x.things.Clear();
            foreach (Pawn pawn in x.pawns)
            {
                if (pawn.Corpse is { Destroyed: false } corpse) corpse.Destroy();
                if (pawn.Spawned) pawn.DeSpawn();
                if (!pawn.Discarded) pawn.Discard(silentlyRemoveReferences: true);
            }
            x.pawns.Clear();
            foreach (Site s in x.sites)
                if (!s.Destroyed) s.Destroy();
            x.sites.Clear();
            foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                if (!x.lettersBefore.Contains(l)) Find.LetterStack.RemoveLetter(l);
            x.comp.chronicle.Restore(x.chronicle);
            x.comp.deeds.Clear();
            x.comp.deeds.AddRange(x.deedsBefore);
            x.comp.contexts.Clear();
            x.comp.contexts.AddRange(x.contextsBefore);
            x.comp.campEver = x.campEver;
            x.comp.campClockStartTick = x.clock;
            foreach (var kv in x.garrisons) kv.Key.garrison = kv.Value;
            foreach (var kv in x.treasuries) kv.Key.treasury = kv.Value;
            Array.Copy(x.hStock, x.h.stock, x.hStock.Length);
            Array.Copy(x.dStock, x.d.stock, x.dStock.Length);
            foreach (var kv in x.stocks) Array.Copy(kv.Value, kv.Key.stock, kv.Value.Length);
            Camps.ClearTraffic();
            Sieges.ResetStatics();
            Camps.ResetStatics();
            Messages.Clear();
        }

        private static void Case(X x, string id, Action body)
        {
            Clean(x);
            try
            {
                body();
                cases++;
            }
            catch (Skip s)
            {
                cases++;
                SkipNote($"{T}{id}: SKIP ({s.Message})");
            }
            catch (Exception e)
            {
                cases++;
                problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}{id}: threw {e}");
            }
            finally
            {
                try
                {
                    Clean(x);
                }
                catch (Exception e)
                {
                    problems.Add($"{id}: the clean-up threw {e.GetType().Name}: {e.Message}");
                }
            }
        }

        // ---- Pieces ----------------------------------------------------------------------------------------------

        /// <summary>A camp of the pirate faction standing on the tile, set up through the real arrival code.</summary>
        private static WorldParty Camp(X x, PlanetTile tile, float strength = 100f)
        {
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, tile);
            x.made.Add(p);
            p.mission = Camps.Camp;
            p.strength = strength;
            p.strengthPaid = strength;
            p.Tile = tile;
            Camps.Begin(p);
            if (!p.Camping) throw new InvalidOperationException($"precondition: the camp on tile {tile.tileId} did not set up");
            return p;
        }

        private static WorldParty Merchants(X x, float silver = 500f, float units = 60f, float strength = 40f, bool returning = false)
        {
            WorldParty m = WorldParty.Launch(LWPartyDefOf.LW_Merchants, x.npc, x.h.Settlement, x.d.Settlement);
            x.made.Add(m);
            m.silver = silver;
            m.strength = strength;
            m.cargo[0] = units;
            if (returning)
            {
                m.Tile = x.d.Settlement.Tile;
                m.TurnBack();
            }
            m.LimitTravelTime(int.MaxValue); // makes the path
            return m;
        }

        /// <summary>Travellers between the fixture's two towns (the flag of <see cref="NpcVisits"/>), their path made.</summary>
        private static WorldParty Visitors(X x, bool returning = false)
        {
            WorldParty v = WorldParty.Launch(LWPartyDefOf.LW_Visitors, x.npc, x.h.Settlement, x.d.Settlement);
            x.made.Add(v);
            v.lw_npcVisit = true;
            v.strength = NpcVisits.People;
            if (returning)
            {
                v.Tile = x.d.Settlement.Tile;
                v.TurnBack();
            }
            v.LimitTravelTime(int.MaxValue); // makes the path
            return v;
        }

        private static void Drive(WorldParty p)
        {
            try
            {
                TickInterval.Invoke(p, new object[] { 20_000_000 });
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
        }

        /// <summary>Takes silver off the map (what a test put there and the game merged into a stack of the colony's).</summary>
        private static void RemoveSilver(Map map, int count)
        {
            foreach (Thing silver in map.listerThings.ThingsOfDef(ThingDefOf.Silver).ToList())
            {
                if (count <= 0) break;
                int take = Math.Min(count, silver.stackCount);
                silver.SplitOff(take).Destroy();
                count -= take;
            }
        }

        private static float Treasure(WorldParty p) => p.silver + p.cargo.Sum();

        private static IEnumerable<PlanetTile> OkTilesNear(PlanetTile around, int steps, int max)
        {
            var pool = new List<PlanetTile>();
            Territory.PassableWithin(around, steps, pool);
            return pool.Where(t => t != around && Camps.TileOk(t)).Take(max).ToList();
        }

        private static string Words(X x, WorldParty camp) => $"{camp.Label} | {Camps.InspectLine(camp)} | {Camps.Place(camp.Tile)}";

        // ---- Cases -----------------------------------------------------------------------------------------------

        private static void Run()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null)
            {
                problems.Add("bandits: no component or no colony map");
                return;
            }
            X x = Fixture(comp, map, out string why);
            ran = true;
            if (x == null)
            {
                // Nothing to build the cases on: the plan does not pass (its regression world has a pirate town and a crossing pair; a world without them is not what this plan proves anything about).
                problems.Add($"bandits: no fixture, nothing was exercised ({why})");
                Log.Message($"{T}fixture: FAIL ({why}); c1-c10 not run");
                return;
            }
            Log.Message($"{T}fixture: pirates {x.pirate.Name} ({x.pirateTown.Settlement.Label}), merchants of {x.npc.Name} {x.h.Settlement.Label} to {x.d.Settlement.Label}, camp tile {x.cross.tileId}, way back crosses it: {x.returns}");
            Case(x, "c1", () => C1(x));
            Case(x, "c2", () => C2(x));
            Case(x, "c3", () => C3(x));
            Case(x, "c4", () => C4(x));
            Case(x, "c5", () => C5(x));
            Case(x, "c6", () => C6(x));
            Case(x, "c8", () => C8(x));
            Case(x, "c9", () => C9(x));
            Case(x, "c10", () => C10(x));
            Case(x, "c12", () => C12(x));
            Case(x, "c13", () => C13(x));
            bool settled = Neighbourhood.TestSettledIn;
            try
            {
                Neighbourhood.TestSettledIn = true;
                Case(x, "c14", () => C14(x));
                Case(x, "c15", () => C15(x));
                Case(x, "c16", () => C16(x));
            }
            finally { Neighbourhood.TestSettledIn = settled; }
            Log.Message($"{T}cases={cases}/{Expected} (c11 is the last check, c7 counts across the reload, c12 is traffic placement and the purse, c13 one deed per event, c14 the toll, c15 a toll in goods and what becomes of it, c16 what is told of the toll beforehand)");
        }

        /// <summary>c1: spawn, pity, the first days, the caps, the budget, and what refuses a tile.</summary>
        private static void C1(X x)
        {
            LivingWorldTuningDef t = x.tuning;
            LivingWorldComponent comp = x.comp;
            // What a camp may not stand on.
            Expect("c1", !Camps.TileOk(x.pirateTown.Settlement.Tile), "a settlement's tile was accepted");
            Expect("c1", !Camps.TileOk(x.map.Tile), "the colony's tile was accepted");
            Expect("c1", Camps.TileOk(x.cross), "the fixture's own tile was refused");
            PlanetTile near = OkTilesNear(x.cross, 3, 6).FirstOrDefault(c => c != x.cross && Find.WorldGrid.ApproxDistanceInTiles(c, x.cross) >= 4f);
            if (near.Valid)
            {
                Pawn colonist = RoadChecks.TempColonist();
                Caravan caravan = RoadChecks.MakeCaravan(near, colonist);
                x.caravans.Add(caravan);
                Expect("c1", !Camps.TileOk(near), "a tile with a caravan of the colony on it was accepted");
            }
            else SkipNote($"{T}c1: SKIP (player-object tile: no second free tile near the fixture's)");
            PlanetTile siteTile = OkTilesNear(x.cross, 4, 12).FirstOrDefault(c => c != x.cross);
            Site site = null;
            if (siteTile.Valid)
            {
                try
                {
                    site = (Site)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Site);
                    site.Tile = siteTile;
                    Find.WorldObjects.Add(site);
                    x.sites.Add(site);
                }
                catch (Exception e)
                {
                    site = null;
                    SkipNote($"{T}c1: SKIP (site: it could not be made: {e.GetType().Name} {e.Message})");
                }
            }
            if (site != null)
            {
                Expect("c1", !Camps.TileOk(siteTile), "a site's tile was accepted");
                var around = new List<PlanetTile>();
                siteTile.Layer.GetTileNeighbors(siteTile, around);
                PlanetTile beside = around.FirstOrDefault(c => !Find.WorldObjects.AnyWorldObjectAt(c));
                if (beside.Valid) Expect("c1", !Camps.TileOk(new PlanetTile(beside.tileId, siteTile.Layer)), "a tile beside a site was accepted");
                site.Destroy();
                x.sites.Clear();
            }
            else if (!siteTile.Valid) SkipNote($"{T}c1: SKIP (site: no free tile near the fixture's)");
            // Which loaded defs are bandits: the predicate is listed so a modlist's new factions show up in the log.
            var qualifying = DefDatabase<FactionDef>.AllDefs.Where(Camps.QualifiesDef).Select(d => $"{d.defName}({d.techLevel})").ToList();
            Log.Message($"{T}c1: faction defs that qualify as bandits: {string.Join(", ", qualifying)}");
            Expect("c1", Camps.QualifiesDef(FactionDefOf.Pirate) && Camps.QualifiesDef(x.pirate.def) && qualifying.Count >= 1, "the pirates do not qualify as bandits");
            Expect("c1", DefDatabase<FactionDef>.AllDefs.All(d => !Camps.QualifiesDef(d) || d.permanentEnemy && d.humanlikeFaction && !d.hidden), "a def qualifies without being a humanlike permanent enemy");
            // Spawn: the pirate town has men to spare, the first days are over, a camp comes at once.
            int now = Now;
            x.pirateTown.garrison = Math.Max(x.pirateTown.garrison, 600f);
            foreach (FactionState fs in comp.factionStates)
                if (fs.faction != null && Camps.Eligible(fs.faction))
                    foreach (CompSettlementLife s in fs.settlements) s.stock[0] = Math.Max(s.stock[0], 1000f); // goods for the purse
            var stocksBefore = comp.factionStates.SelectMany(fs => fs.settlements).Distinct().ToDictionary(s => s, s => s.stock.Sum());
            t.banditSpawnChanceNear = t.banditSpawnChanceFar = 1f;
            comp.campEver = true; // no pity in this part
            Camps.TestColonyDays = 1;
            var before = RandState();
            int spawned = Camps.StatSpawned, parties = WorldParty.All.Count;
            Camps.DailyStep(comp);
            Expect("c1", Camps.StatSpawned == spawned && WorldParty.All.Count == parties, $"a camp came on colony day 1 (spawned {spawned} -> {Camps.StatSpawned})");
            Expect("c1", RandState() == before, "the daily step on colony day 1 left the random state changed");
            Camps.TestColonyDays = 10;
            Camps.DailyStep(comp);
            if (Camps.StatSpawned == spawned)
            {
                bool tile = Camps.PickTile(x.pirateTown.Settlement.Tile, PlanetTile.Invalid, x.pirate, true, true, out PlanetTile picked);
                Expect("c1", false, $"required day-10 launch missing: {x.pirate.Name}'s {x.pirateTown.Settlement.Label} has surplus {Military.HasSurplus(x.pirateTown, x.pirateState)} (garrison {x.pirateTown.garrison:F0}), tile {(tile ? picked.tileId.ToString() : "none")}, "
                    + $"budget {PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_WarBand)}, bands {Camps.CountBands()}, eligible {Camps.Eligible(x.pirate)}, {Find.WorldGrid.ApproxDistanceInTiles(x.pirateTown.Settlement.Tile, x.map.Tile):F0} tiles from the colony");
            }
            WorldParty band = WorldParty.All.FirstOrDefault(p => !x.partiesBefore.Contains(p) && Camps.IsCamp(p));
            Expect("c1", Camps.StatSpawned == spawned + 1 && band != null, $"StatSpawned {spawned} -> {Camps.StatSpawned}, band {(band == null ? "missing" : "there")}");
            if (band != null)
            {
                Expect("c1", band.strength >= t.banditStrengthMin - 0.01f && band.strength <= t.banditStrengthMax + 0.01f, $"strength {band.strength} outside {t.banditStrengthMin}..{t.banditStrengthMax}");
                Expect("c1", band.phase == PartyPhase.Outbound && !band.Camping && band.destinationId < 0 && band.destinationTile.Valid && Camps.TileOk(band.destinationTile, band), "the band does not march to a free bare tile");
                Expect("c1", Camps.Eligible(band.Faction) && band.Origin != null && band.Origin.Faction == band.Faction, "the band is not a pirate town's");
                float paid = x.garrisons[band.Origin.GetComponent<CompSettlementLife>()] - band.Origin.GetComponent<CompSettlementLife>().garrison;
                Expect("c1", Mathf.Abs(paid - band.strength) < 0.01f && Mathf.Abs(band.strengthPaid - band.strength) < 0.01f, $"the town paid {paid}, the band is {band.strength} (paid {band.strengthPaid})");
                Expect("c1", Camps.CountBands() == 1, $"{Camps.CountBands()} camp bands after one spawn");
                Expect("c1", band.CargoValue > 0f && band.CargoValue <= t.banditPurseValue + 0.5f && band.silver == 0f, $"the new camp's purse: goods worth {band.CargoValue:F0}, silver {band.silver} (at most {t.banditPurseValue})");
                CompSettlementLife originLife = band.Origin.GetComponent<CompSettlementLife>();
                float taken = stocksBefore[originLife] - originLife.stock.Sum();
                Expect("c1", Mathf.Abs(taken - band.cargo.Sum()) < 0.01f, $"the purse came from the town's stock: stock fell by {taken}, the band carries {band.cargo.Sum()}");
            }
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (!x.partiesBefore.Contains(p)) p.Destroy();
            // The caps: no near camp wanted, no far chance: nothing comes; and a budget with no room: nothing comes.
            Camps.TestColonyDays = 10;
            t.banditMaxCamps = 0;
            t.banditSpawnChanceFar = 0f;
            spawned = Camps.StatSpawned;
            Camps.DailyStep(comp);
            Expect("c1", Camps.StatSpawned == spawned, "a camp came with no room near the colony and no far chance");
            t.banditMaxCamps = x.maxCamps;
            t.banditSpawnChanceNear = t.banditSpawnChanceFar = 1f;
            LivingWorldMod.Stored.maxParties = WorldParty.All.Count + PartyBudget.ReservedForPlayer;
            before = RandState();
            Camps.DailyStep(comp);
            Expect("c1", Camps.StatSpawned == spawned, "a camp came with the party budget full");
            Expect("c1", RandState() == before, "the daily step with a full budget left the random state changed");
            LivingWorldMod.Stored.maxParties = x.maxParties;
            t.banditMaxWorld = 0;
            Camps.DailyStep(comp);
            Expect("c1", Camps.StatSpawned == spawned, "a camp came past the world cap");
            t.banditMaxWorld = x.maxWorld;
            // Pity: no camp yet, the day has come, a pirate town within reach of the colony and no chance of its own: the one camp comes, once.
            t.banditSpawnChanceNear = t.banditSpawnChanceFar = 0f;
            comp.campEver = false;
            Camps.TestColonyDays = t.banditPityDay + 1;
            int pity = Camps.StatPity;
            x.pirateTown.garrison = Math.Max(x.pirateTown.garrison, 600f);
            Camps.DailyStep(comp);
            if (Camps.StatPity == pity)
                Expect("c1", false, $"required pity control failed (no pirate town with men to spare and a tile within {t.banditNearRadius} tiles of the colony; nearest pirate town {Find.WorldGrid.ApproxDistanceInTiles(x.pirateTown.Settlement.Tile, x.map.Tile):F0} tiles away)");
            else
            {
                Expect("c1", Camps.StatPity == pity + 1 && comp.campEver, $"pity {pity} -> {Camps.StatPity}, campEver {comp.campEver}");
                spawned = Camps.StatSpawned;
                foreach (WorldParty p in WorldParty.All.ToArray())
                    if (!x.partiesBefore.Contains(p)) p.Destroy();
                Camps.DailyStep(comp);
                Expect("c1", Camps.StatSpawned == spawned, "a second pity camp came");

                // Reuse the proven near source with both optional chances still zero.
                x.pirateTown.garrison = Math.Max(x.pirateTown.garrison, 600f);
                comp.campEver = false;
                pity = Camps.StatPity;
                try
                {
                    var reserves = stocksBefore.Keys.ToDictionary(s => s, s => (s.garrison, stock: s.stock.ToArray()));
                    void RefuseAtCap(int cap)
                    {
                        int count = WorldParty.All.Count;
                        Expect("c1", count == cap, $"expected exactly {cap} parties at cap, got {count}");
                        LivingWorldMod.Stored.maxParties = cap;
                        Camps.DailyStep(comp);
                        Expect("c1", !comp.campEver && Camps.StatPity == pity && WorldParty.All.Count == count &&
                            reserves.All(r => r.Key.garrison == r.Value.garrison && r.Key.stock.SequenceEqual(r.Value.stock)),
                            $"due pity spent men, stock or a party at {count}/{cap}");
                        Log.Message($"{T}c1: due pity at {count}/{cap}, parties after={WorldParty.All.Count}");
                    }

                    // Hide ambient traffic from the budget only for this synchronous step.
                    var ambient = WorldParty.All.ToArray();
                    WorldParty.All.Clear();
                    try { RefuseAtCap(0); }
                    finally { WorldParty.All.InsertRange(0, ambient); }

                    var merchant = WorldParty.Launch(LWPartyDefOf.LW_Merchants, x.npc, x.h.Settlement, x.d.Settlement);
                    Expect("c1", merchant != null && WorldParty.All.Contains(merchant), "missing merchant for full cap");
                    parties = ambient.Length + 1;
                    RefuseAtCap(parties);
                    LivingWorldMod.Stored.maxParties = parties + 1;
                    Expect("c1", !PartyBudget.CanLaunchPeaceful(), "the peaceful budget was not full");
                    before = RandState();
                    Camps.DailyStep(comp);
                    Expect("c1", Camps.StatPity == pity + 1 && comp.campEver && WorldParty.All.Count == parties + 1,
                        $"pity camp with one slot free: pity {pity} -> {Camps.StatPity}, campEver {comp.campEver}");
                    Log.Message($"{T}c1: due pity at {parties}/{parties + 1}, parties after={WorldParty.All.Count}, pity {pity} -> {Camps.StatPity}");
                    Expect("c1", RandState() == before, "pity launch changed the random state");
                }
                finally { LivingWorldMod.Stored.maxParties = x.maxParties; }
            }
            // A pending pity never blocks a far camp: pity is due, no pirate town is near a colony (none stands), a far chance of 1: the far camp still comes, and it is not a pity camp.
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (!x.partiesBefore.Contains(p) && !p.Destroyed) p.Destroy();
            x.pirateTown.garrison = Math.Max(x.pirateTown.garrison, 600f);
            comp.campEver = false;
            Camps.TestColonyDays = t.banditPityDay + 1;
            Camps.TestNoColony = true;
            t.banditSpawnChanceNear = 0f;
            t.banditSpawnChanceFar = 1f;
            pity = Camps.StatPity;
            spawned = Camps.StatSpawned;
            Camps.DailyStep(comp);
            Camps.TestNoColony = false;
            Expect("c1", Camps.StatSpawned == spawned + 1 && Camps.StatPity == pity && !comp.campEver, $"pity due with no near town: spawned {spawned} -> {Camps.StatSpawned}, pity {pity} -> {Camps.StatPity}, campEver {comp.campEver}");
            Expect("c1", !UpgradeChecks.PityLaunched(0, Camps.StatPity - pity, comp.campEver),
                "upgrade credited a real far camp as the overdue near launch");
        }

        /// <summary>c2: the ambush, through the party's own steps (the hook after the interception), with the same merchants and the setting on and off.</summary>
        private static void C2(X x)
        {
            LivingWorldTuningDef t = x.tuning;
            WorldParty camp = Camp(x, x.cross, 100f);
            // Robbed: the camp's roll is forced.
            WorldParty m = Merchants(x);
            Expect("c2", m.PathAheadHas(x.cross), "the merchants' path does not cross the camp's tile");
            float silverBefore = camp.silver, strengthBefore = camp.strength;
            int ambushed = Camps.StatAmbushed, robbed = Camps.StatRobbed, escaped = Camps.StatEscaped;
            Camps.TestRoll = 0f;
            Drive(m);
            Expect("c2", Camps.StatAmbushed == ambushed + 1 && Camps.StatRobbed == robbed + 1 && Camps.StatEscaped == escaped, $"counters ambushed {ambushed}->{Camps.StatAmbushed}, robbed {robbed}->{Camps.StatRobbed}, escaped {escaped}->{Camps.StatEscaped}");
            Expect("c2", m.Destroyed && m.Tile == x.cross, $"robbed merchants: destroyed {m.Destroyed}, stopped at the camp's tile {m.Tile == x.cross} (the step went on after the ambush)");
            Expect("c2", Treasure(m) == 0f, $"the robbed party still carries {Treasure(m)}");
            Expect("c2", Mathf.Abs(camp.silver - (silverBefore + 500f)) < 0.01f && Mathf.Abs(camp.cargo[0] - 60f) < 0.01f, $"the camp holds {camp.silver} silver and {camp.cargo[0]} of the good (wanted {silverBefore + 500f} and 60)");
            Expect("c2", Mathf.Abs(camp.strength - strengthBefore) < 0.01f, $"a robbery changed the camp's strength by {camp.strength - strengthBefore} (it grows by nothing: nothing paid for it)");
            Expect("c2", camp.Camping && !camp.Destroyed, "the camp did not stand after a robbery");
            // Escaped, going out: turned back with the cargo, through the worker's own turn-back.
            m = Merchants(x);
            escaped = Camps.StatEscaped;
            Camps.TestRoll = 0.999f;
            Drive(m);
            Expect("c2", Camps.StatEscaped == escaped + 1, $"escaped {escaped} -> {Camps.StatEscaped}");
            Expect("c2", !m.Destroyed && m.phase == PartyPhase.Returning && m.Tile == x.cross && m.silver == 500f && Mathf.Abs(m.cargo[0] - 60f) < 0.01f && m.deferredParms == null,
                $"escaped merchants: destroyed {m.Destroyed}, phase {m.phase}, at the camp {m.Tile == x.cross}, silver {m.silver}, cargo {m.cargo[0]}");
            // Escaped, going home: nothing happens, it walks on and arrives with what it carries.
            if (x.returns)
            {
                m = Merchants(x, returning: true);
                Expect("c2", m.PathAheadHas(x.cross), "the way home does not cross the camp's tile");
                float stock = x.h.stock[0];
                escaped = Camps.StatEscaped;
                Camps.TestRoll = 0.999f;
                Drive(m);
                Expect("c2", Camps.StatEscaped == escaped + 1, $"returning: escaped {escaped} -> {Camps.StatEscaped}");
                Expect("c2", m.Destroyed && m.silver == 500f && x.h.stock[0] >= stock + 59f, $"returning escaped merchants: destroyed {m.Destroyed} (arrived), silver {m.silver}, home stock {stock} -> {x.h.stock[0]}");
                // Robbed, going home: it carries on empty-handed (never disbanded on the road).
                m = Merchants(x, returning: true);
                Camps.TestRoll = 0f;
                robbed = Camps.StatRobbed;
                float campSilver = camp.silver;
                Drive(m);
                Expect("c2", Camps.StatRobbed == robbed + 1 && camp.silver >= campSilver + 499f, $"returning robbed: robbed {robbed} -> {Camps.StatRobbed}, camp silver {campSilver} -> {camp.silver}");
                Expect("c2", m.Destroyed && Treasure(m) == 0f, "the robbed returning party did not arrive empty-handed");
            }
            else SkipNote($"{T}c2: SKIP (returning: the way back does not cross the tile the way out does)");
            // Settlers: turned back, nothing taken, never removed.
            WorldParty settlers = WorldParty.Launch(LWPartyDefOf.LW_Settlers, x.npc, x.h.Settlement, null, x.d.Settlement.Tile);
            x.made.Add(settlers);
            settlers.population = 30f;
            settlers.strength = 30f;
            settlers.LimitTravelTime(int.MaxValue);
            if (settlers.PathAheadHas(x.cross))
            {
                int turned = Camps.StatSettlersTurned;
                Camps.TestRoll = 0f;
                Drive(settlers);
                Expect("c2", Camps.StatSettlersTurned == turned + 1, $"settlers turned {turned} -> {Camps.StatSettlersTurned}");
                Expect("c2", !settlers.Destroyed && settlers.phase == PartyPhase.Returning && settlers.population == 30f && settlers.Tile == x.cross, "the settlers were removed, kept going or lost people");
            }
            else SkipNote($"{T}c2: SKIP (settlers: their path to the second town's tile does not cross the camp)");
            // Travellers between two towns: robbed going out the trip is over (they turn home, nothing taken, nothing credited); through, they walk on; coming home, never stopped.
            WorldParty visitors = Visitors(x);
            if (visitors.PathAheadHas(x.cross))
            {
                float campSilver2 = camp.silver, campGoods = camp.cargo.Sum();
                int robbedBefore = Camps.StatRobbed, visitorsRobbed = Camps.StatRobbedVisitors, ambushedBefore = Camps.StatAmbushed;
                Camps.TestRoll = 0f;
                Drive(visitors);
                Expect("c2", Camps.StatAmbushed == ambushedBefore + 1 && Camps.StatRobbed == robbedBefore + 1 && Camps.StatRobbedVisitors == visitorsRobbed + 1,
                    $"visitors: ambushed {ambushedBefore} -> {Camps.StatAmbushed}, robbed {robbedBefore} -> {Camps.StatRobbed}, visitors robbed {visitorsRobbed} -> {Camps.StatRobbedVisitors}");
                Expect("c2", !visitors.Destroyed && visitors.phase == PartyPhase.Returning && visitors.Tile == x.cross && visitors.lw_npcVisit, $"robbed visitors: destroyed {visitors.Destroyed}, phase {visitors.phase}, at the camp {visitors.Tile == x.cross}");
                Expect("c2", camp.silver == campSilver2 && Math.Abs(camp.cargo.Sum() - campGoods) < 0.01f, "the camp took something from travellers (they carry nothing that counts)");
                WorldParty through = Visitors(x);
                through.Tile = x.cross;
                int escapedBefore = Camps.StatEscaped;
                Camps.TestRoll = 0.999f;
                Expect("c2", !Camps.TryAmbush(through) && Camps.StatEscaped == escapedBefore + 1 && through.phase == PartyPhase.Outbound && !through.Destroyed, "visitors that got through were stopped or turned back");
                WorldParty home = Visitors(x, returning: true);
                home.Tile = x.cross;
                ambushedBefore = Camps.StatAmbushed;
                Camps.TestRoll = 0f;
                Expect("c2", !Camps.TryAmbush(home) && Camps.StatAmbushed == ambushedBefore, "visitors on their way home were stopped");
            }
            else SkipNote($"{T}c2: SKIP (visitors: their path does not cross the camp)");
            // The setting off: the same merchants walk through and arrive.
            LivingWorldMod.Stored.banditCampFrequency = 0f;
            m = Merchants(x, units: 0f);
            ambushed = Camps.StatAmbushed;
            Camps.TestRoll = 0f;
            Drive(m);
            Expect("c2", Camps.StatAmbushed == ambushed, "a camp stopped merchants with the setting off");
            Expect("c2", !m.Destroyed && m.Tile == x.d.Settlement.Tile && m.phase == PartyPhase.Returning, $"with the setting off the merchants did not arrive (destroyed {m.Destroyed}, phase {m.phase})");
            // Setting back on: with no camp live the hook returns at once (nothing counted), and the fixed chance is the formula's.
            LivingWorldMod.Stored.banditCampFrequency = 1f;
            WorldParty strong = Merchants(x, strength: 400f);
            Expect("c2", Mathf.Abs(Camps.RobChance(strong, camp) - Mathf.Clamp(camp.strength / (camp.strength + 400f), 0.15f, 0.9f)) < 1e-5f, "the chance is not strength over strength plus escort");
            WorldParty weak = Merchants(x, strength: 1f);
            Expect("c2", Mathf.Abs(Camps.RobChance(weak, camp) - camp.strength / (camp.strength + t.banditEscortFloor)) < 1e-5f, "the escort floor does not hold");
        }

        /// <summary>c3: who is not caught, and what an ambush tells the colony (nothing: v1 stops no party the colony expects).</summary>
        private static void C3(X x)
        {
            WorldParty camp = Camp(x, x.cross, 100f);
            WorldParty m = Merchants(x);
            Expect("c3", Camps.Victim(m, camp), "an ordinary merchant party is not a victim");
            m.deferredParms = new IncidentParms { target = x.map, forced = true };
            Expect("c3", !Camps.Victim(m, camp), "a party bound for the colony (a deferred incident) is a victim");
            m.deferredParms = null;
            m.recordId = 5;
            Expect("c3", !Camps.Victim(m, camp), "a party that works for a record is a victim");
            m.recordId = -1;
            Expect("c3", Camps.Victim(m, camp), "the party is no longer a victim after the record is cleared");
            m.silver = 1f;
            Array.Clear(m.cargo, 0, m.cargo.Length);
            Expect("c3", !Camps.Victim(m, camp), "a party with nothing to take is a victim");
            WorldParty own = WorldParty.Launch(LWPartyDefOf.LW_Merchants, x.pirate, x.pirateTown.Settlement, x.h.Settlement);
            x.made.Add(own);
            own.silver = 500f;
            Expect("c3", !Camps.Victim(own, camp), "a party of the camp's own faction is a victim");
            // Travellers between two towns are victims on their way out; visitors of any other kind (the colony's invitations, an incident's guests) never.
            WorldParty trav = Visitors(x);
            Expect("c3", Camps.Victim(trav, camp), "travellers between two towns are not a victim");
            trav.deferredParms = new IncidentParms { target = x.map, forced = true };
            Expect("c3", !Camps.Victim(trav, camp), "travellers bound for the colony are a victim");
            trav.deferredParms = null;
            trav.lw_figureId = 3;
            Expect("c3", !Camps.Victim(trav, camp), "travellers with a figure are a victim");
            trav.lw_figureId = -1;
            trav.lw_abroadSince = 5;
            Expect("c3", !Camps.Victim(trav, camp), "a party with a colonist abroad is a victim");
            trav.lw_abroadSince = -1;
            trav.lw_npcVisit = false;
            Expect("c3", !Camps.Victim(trav, camp), "visitors that are no NPC visit are a victim");
            WorldParty homeward = Visitors(x, returning: true);
            Expect("c3", !Camps.Victim(homeward, camp), "travellers on their way home are a victim");
            WorldParty colonyBound = Merchants(x);
            colonyBound.deferredParms = new IncidentParms { target = x.map, forced = true };
            Expect("c3", !Camps.IsVictim(colonyBound, x.pirate), "the victim rule without a camp stops a colony-bound party");
            Expect("c3", Camps.IsVictim(Merchants(x), x.pirate) && !Camps.IsVictim(Merchants(x), x.npc), "the victim rule without a camp does not follow the camp's faction");
            // Not the kinds: envoys, tribute, war bands, and visitors that are no NPC visit are not stopped (the hook returns before looking).
            foreach (PartyKindDef kind in new[] { LWPartyDefOf.LW_Envoy, LWPartyDefOf.LW_Tribute, LWPartyDefOf.LW_WarBand, LWPartyDefOf.LW_Visitors })
            {
                WorldParty other = WorldParty.Launch(kind, x.npc, x.h.Settlement, x.d.Settlement);
                x.made.Add(other);
                other.silver = 500f;
                other.Tile = x.cross;
                int ambushed = Camps.StatAmbushed;
                bool stopped = Camps.TryAmbush(other);
                Expect("c3", !stopped && Camps.StatAmbushed == ambushed && !other.Destroyed && other.phase == PartyPhase.Outbound, $"{kind.defName} was stopped");
            }
            // A robbery is told only when the camp stands within the radius of a colony, and then once, as a message: never a letter or a chronicle line. With no colony nothing is said.
            WorldParty victim = Merchants(x);
            Camps.TestNoColony = true;
            int messages = MessageCount(), letters = Find.LetterStack.LettersListForReading.Count, chronicle = x.comp.chronicle.Count;
            Camps.TestRoll = 0f;
            Drive(victim);
            Camps.TestNoColony = false;
            Expect("c3", Camps.StatRobbed > 0 && victim.Destroyed, "the unexpected victim was not robbed");
            Expect("c3", MessageCount() == messages && Find.LetterStack.LettersListForReading.Count == letters && x.comp.chronicle.Count == chronicle,
                $"a robbery far from every colony wrote something down: messages {messages} -> {MessageCount()}, letters {letters} -> {Find.LetterStack.LettersListForReading.Count}, chronicle {chronicle} -> {x.comp.chronicle.Count}");
            if (Camps.NearColony(x.cross))
            {
                Sieges.ResetStatics(); // the camp's own message of the day took the shared slot
                victim = Merchants(x);
                Camps.TestRoll = 0f;
                int told = Camps.StatRobberyMessages;
                Drive(victim);
                Expect("c3", Camps.StatRobberyMessages == told + 1 && MessageCount() == messages + 1 && Find.LetterStack.LettersListForReading.Count == letters && x.comp.chronicle.Count == chronicle,
                    $"a robbery near the colony: robbery messages {told} -> {Camps.StatRobberyMessages}, messages {messages} -> {MessageCount()}, letters {letters} -> {Find.LetterStack.LettersListForReading.Count}");
            }
            else SkipNote($"{T}c3: SKIP (the fixture's camp tile is not within {x.tuning.banditNearRadius} tiles of the colony; the told robbery is in c9)");
        }

        /// <summary>c4: towns clearing camps: the launch, the call-off of a camp that moved, the fight, and what the colony's counters stay at.</summary>
        private static void C4(X x)
        {
            LivingWorldTuningDef t = x.tuning;
            LivingWorldComponent comp = x.comp;
            // A town of a faction at peace with men to spare: not the fixture's merchants' faction when that one is at war.
            CompSettlementLife town = null;
            FactionState townState = null;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || f.IsPlayer || f.def.permanentEnemy || !FactionState.IsSimulated(f) || comp.AtWar(fs) || Tributaries.IsClient(f)) continue;
                CompSettlementLife best = TownsOf(fs, x.map.Tile.Layer).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, x.map.Tile)).FirstOrDefault(s => OkTilesNear(s.Settlement.Tile, 3, 6).Any(c => Find.WorldGrid.ApproxDistanceInTiles(c, s.Settlement.Tile) >= 2f));
                if (best == null) continue;
                (town, townState) = (best, fs);
                break;
            }
            if (town == null) throw new Skip("no faction at peace has a town with a tile a camp may stand on within three tiles");
            Faction npc = townState.faction;
            PlanetTile spot = OkTilesNear(town.Settlement.Tile, 3, 12).First(c => c != x.cross && Find.WorldGrid.ApproxDistanceInTiles(c, town.Settlement.Tile) >= 2f);
            WorldParty camp = Camp(x, spot, 100f);
            camp.silver = 300f;
            town.garrison = Math.Max(town.garrison, 700f);
            t.banditClearChance = 1f;
            comp.campEver = true;
            Camps.TestColonyDays = 1; // the first days: nothing spawns, the clearing step runs
            int battles = HistoryTotals.Battles;
            Camps.DailyStep(comp);
            WorldParty clearer = WorldParty.All.FirstOrDefault(p => !x.partiesBefore.Contains(p) && Camps.IsClearing(p));
            if (clearer == null) throw new Skip("no town of a faction at peace with men to spare could reach the camp (the clearing band was not launched)");
            Expect("c4", clearer.destinationTile == camp.Tile && clearer.destinationId < 0 && clearer.strength > 0f && Mathf.Abs(clearer.strengthPaid - clearer.strength) < 0.01f,
                $"the clearing band's destination {clearer.destinationTile.tileId}, the camp {camp.Tile.tileId}, strength {clearer.strength} paid {clearer.strengthPaid}");
            Expect("c4", !clearer.Faction.def.permanentEnemy && Find.WorldGrid.ApproxDistanceInTiles(clearer.Origin.Tile, camp.Tile) <= t.banditClearRadius + 0.01f, "the clearing band is a pirate's or came from beyond the radius");
            int launched = WorldParty.All.Count(p => Camps.IsClearing(p));
            Camps.DailyStep(comp);
            Expect("c4", WorldParty.All.Count(p => Camps.IsClearing(p)) == launched, "a second band was sent against the same camp");
            // The camp moved before they arrived: they are called off, their strength comes back, no battle was fought.
            PlanetTile moved = OkTilesNear(spot, 3, 8).FirstOrDefault(c => c != spot);
            if (!moved.Valid) throw new Skip("no second tile for the camp to move to");
            int called = Camps.StatCalledOff;
            camp.Tile = moved;
            clearer.Tile = clearer.destinationTile;
            clearer.strength *= 0.5f; // what a fight would have cost: a call-off brings back what was paid
            Expect("c4", !clearer.kind.Worker.ArrivedAtDestination(clearer), "the clearing party was done on arrival at an empty tile");
            Expect("c4", Camps.StatCalledOff == called + 1 && clearer.phase == PartyPhase.Returning && Mathf.Abs(clearer.strength - clearer.strengthPaid) < 0.01f, $"call-off {called} -> {Camps.StatCalledOff}, phase {clearer.phase}, strength {clearer.strength}/{clearer.strengthPaid}");
            Expect("c4", HistoryTotals.Battles == battles, "the clearing party fought through Battle.Resolve");
            float garrison = town.garrison;
            clearer.kind.Worker.ArrivedHome(clearer);
            Expect("c4", Mathf.Abs(town.garrison - garrison - clearer.strengthPaid) < 0.01f || clearer.Origin != town.Settlement, "the strength did not come home with the band");
            clearer.Destroy();
            // The fight: strength on the clearing side wins on a forced roll; the camp shrinks past the line, breaks and goes home, the town's faction gets a line.
            camp.Tile = spot;
            WorldParty strong = WorldParty.Launch(LWPartyDefOf.LW_WarBand, npc, town.Settlement, null, spot);
            x.made.Add(strong);
            strong.mission = Camps.ClearCamp;
            strong.strength = strong.strengthPaid = 150f;
            strong.Tile = spot;
            int cleared = Camps.StatClearedByNpc, chronicle = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_BanditCampBroken);
            Camps.TestRoll = 0f;
            bool done = strong.kind.Worker.ArrivedAtDestination(strong);
            Expect("c4", Camps.StatClearedByNpc == cleared + 1, $"cleared {cleared} -> {Camps.StatClearedByNpc}");
            Expect("c4", camp.Destroyed || (!camp.Camping && camp.phase == PartyPhase.Returning), "the broken camp stands");
            Expect("c4", !done && strong.phase == PartyPhase.Returning && strong.silver >= 299f, $"the clearing band: done {done}, phase {strong.phase}, took {strong.silver} silver");
            ChronicleEntry line = comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_BanditCampBroken);
            Expect("c4", comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_BanditCampBroken) == chronicle + 1 && line != null && !line.involvesPlayer && line.factionA == npc.loadID,
                $"the chronicle line: {(line == null ? "missing" : "involvesPlayer " + line.involvesPlayer + ", faction " + line.factionA)}");
            Expect("c4", HistoryTotals.Battles == battles, "the clearing band fought through Battle.Resolve");
            // A camp that lost people in a clearing it survives (or not) is paid for only what is left: a later call-off must not bring the dead back.
            if (!camp.Destroyed) camp.Destroy();
            WorldParty camp2 = Camp(x, spot, 100f);
            WorldParty weak = WorldParty.Launch(LWPartyDefOf.LW_WarBand, npc, town.Settlement, null, spot);
            x.made.Add(weak);
            weak.mission = Camps.ClearCamp;
            weak.strength = weak.strengthPaid = 100f;
            weak.Tile = spot;
            Camps.TestRoll = 0f;
            weak.kind.Worker.ArrivedAtDestination(weak);
            Expect("c4", camp2.strength < 100f - 1f && camp2.strengthPaid <= camp2.strength + 0.01f, $"after losing people the camp is still paid for {camp2.strengthPaid} of {camp2.strength}");
        }

        /// <summary>c5: the colony's attack: both outcomes, the loot on the map, the real lord's end through the bridge, and one fight at a time on a tile.</summary>
        private static void C5(X x)
        {
            LivingWorldTuningDef t = x.tuning;
            LivingWorldComponent comp = x.comp;
            // Loot: worth less than the cap lies on the map whole, worth more is scaled to the cap.
            WorldParty camp = Camp(x, x.cross, 100f);
            camp.silver = 400f;
            camp.cargo[0] = 2f;
            Camps.LootPlan plan = Camps.PlanLoot(camp);
            Expect("c5", plan.silver == 400 && Mathf.Abs(plan.units[0] - 2f) < 1e-3f, $"the plan for a small purse: silver {plan.silver}, units {plan.units[0]}");
            float silverOnMap = x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount);
            List<Thing> placed = Camps.MoveLootToMap(camp, x.map, x.map.Center);
            x.things.AddRange(placed);
            float after = x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount);
            // Goods lie there in whole pieces, and the rest of their worth as silver.
            float goodsWorth = plan.units[0] * Commodities.All[0].silverPerUnit;
            int coins = plan.silver + Mathf.FloorToInt(goodsWorth - TributeGoods.Plan(Commodities.All[0], goodsWorth, KnowHow.Effective(camp.Faction)).madeValue + 0.001f);
            Expect("c5", Mathf.Abs(after - silverOnMap - coins) < 0.5f, $"silver on the map {silverOnMap} -> {after}, expected {coins} (the plan {plan.silver} and what is left of goods worth {goodsWorth})");
            foreach (Thing th in placed.ToArray())
                if (!th.Destroyed) th.Destroy();
            x.things.Clear();
            RemoveSilver(x.map, Mathf.RoundToInt(x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount) - silverOnMap)); // what merged into a stack of the colony's
            camp.silver = 10000f;
            camp.cargo[0] = 0f;
            plan = Camps.PlanLoot(camp);
            Expect("c5", plan.silver == Mathf.FloorToInt(t.banditLootMax) && plan.value <= t.banditLootMax + 1f, $"a big purse: plan silver {plan.silver} (cap {t.banditLootMax})");
            camp.silver = 400f;
            camp.cargo[0] = 0f;
            // A camp's loot exists once: when the attack's map is made it leaves the ledger for the map (or stays in the ledger when nothing could be placed).
            float startSilver = x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount);
            void Reclaim(List<Thing> things)
            {
                foreach (Thing th in things.ToArray())
                    if (!th.Destroyed) th.Destroy();
                RemoveSilver(x.map, Mathf.RoundToInt(x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount) - startSilver));
            }
            Pawn colonist = RoadChecks.TempColonist();
            x.pawns.Add(colonist);
            var colonists = new List<Pawn> { colonist };
            int parties = WorldParty.All.Count(p => !p.Destroyed), broken = Camps.StatBroken, deeds = comp.deeds.Count;
            int chronicle = comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_BanditCampBroken), raidEnded = comp.chronicle.entries.Count(e => e.defName == "LW_RaidEnded");
            var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, campPartyId = camp.ID, partyId = camp.ID, factionId = camp.Faction.loadID, generatedPower = 100f, exitedPower = 0f };
            camp.campEngagedTick = Now;
            List<Thing> lootOnMap = Camps.MoveLootToMap(camp, x.map, x.map.Center);
            float onMap = x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount) - startSilver;
            Expect("c5", Mathf.Abs(onMap - 400f) < 0.5f && camp.silver < 0.5f, $"the loot moved to the map: {lootOnMap.Count} things, {onMap} silver on the map, {camp.silver} left in the ledger");
            Camps.EndAttack(camp, ctx, heldPower: 20f, colonists, routed: false);
            Reclaim(lootOnMap);
            Expect("c5", Camps.StatBroken == broken + 1, $"broken {broken} -> {Camps.StatBroken}");
            Expect("c5", camp.Destroyed || (!camp.Camping && camp.phase == PartyPhase.Returning && camp.campEngagedTick < 0), "the broken camp still stands");
            Expect("c5", Mathf.Abs(camp.silver) < 0.5f || camp.Destroyed, $"the broken camp keeps {camp.silver} silver that lay on the map");
            Expect("c5", comp.deeds.Count == deeds + 1, $"deeds {deeds} -> {comp.deeds.Count}");
            ChronicleEntry line = comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_BanditCampBroken);
            Expect("c5", comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_BanditCampBroken) == chronicle + 1 && line != null && line.involvesPlayer, "the chronicle line is missing or does not involve the player");
            Expect("c5", WorldParty.All.Count(p => !p.Destroyed) <= parties, $"parties {parties} -> {WorldParty.All.Count(p => !p.Destroyed)}: a second band was made");
            Expect("c5", comp.chronicle.entries.Count(e => e.defName == "LW_RaidEnded") == raidEnded, "a raid-ended line was written for a camp attack");
            // Holds: the survivors stay above the line; the camp stays, with its loot.
            camp = Camp(x, x.cross, 100f);
            camp.silver = 400f;
            camp.campEngagedTick = Now;
            int held = Camps.StatHeld;
            lootOnMap = Camps.MoveLootToMap(camp, x.map, x.map.Center);
            Expect("c5", camp.silver < 0.5f && x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount) == startSilver + 400f, $"the held camp's loot did not leave its ledger: {camp.silver}");
            ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, campPartyId = camp.ID, partyId = camp.ID, factionId = camp.Faction.loadID, generatedPower = 100f, exitedPower = 30f, exitedSilver = 50f };
            // With nobody left on the map, the list for deeds can include a bystander on the same tile.
            camp.tollPaid = new List<int> { colonist.thingIDNumber };
            Camps.EndAttack(camp, ctx, heldPower: 50f, colonists, routed: false);
            Expect("c5", Tolls.HasPaid(camp, colonists), "a bystander lost their pass when the camp held");
            Expect("c5", Camps.StatHeld == held + 1 && camp.Camping && !camp.Destroyed && camp.campEngagedTick < 0 && Mathf.Abs(camp.silver - 50f) < 0.5f && Mathf.Abs(camp.strength - 80f) < 0.01f,
                $"held {held} -> {Camps.StatHeld}, camping {camp.Camping}, silver {camp.silver} (the 50 raiders carried off, not the 400 on the map), strength {camp.strength}");
            // The second attack on a held camp finds only what its ledger holds now (the 50 carried off), never the 400 that lay on the map before.
            Reclaim(lootOnMap);
            lootOnMap = Camps.MoveLootToMap(camp, x.map, x.map.Center);
            onMap = x.map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount) - startSilver;
            Expect("c5", Mathf.Abs(onMap - 50f) < 0.5f && camp.silver < 0.5f, $"a held camp's second attack: {onMap} silver on the map (wanted the 50 in its ledger, not 400 again), ledger {camp.silver}");
            Reclaim(lootOnMap);
            // Put to flight beats the line.
            camp.strength = 100f;
            camp.campEngagedTick = Now;
            broken = Camps.StatBroken;
            Camps.EndAttack(camp, ctx, heldPower: 100f, colonists, routed: true);
            Expect("c5", Camps.StatBroken == broken + 1, "a band put to flight did not break the camp");
            // The real lord's end through the bridge: a camp attack's lord ends with every pawn dead, and the camp branch (not the raid branch) handles it.
            camp = Camp(x, x.cross, 100f);
            camp.silver = 400f;
            camp.campEngagedTick = Now;
            var enemies = new List<Pawn>();
            for (int i = 0; i < 3; i++)
            {
                Pawn e = PawnGenerator.GeneratePawn(new PawnGenerationRequest(x.pirate.RandomPawnKind(), x.pirate, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(x.map) && !c.Fogged(x.map), x.map, CellFinder.EdgeRoadChance_Ignore, out IntVec3 cell);
                GenSpawn.Spawn(e, cell.IsValid ? cell : x.map.Center, x.map);
                x.pawns.Add(e);
                enemies.Add(e);
            }
            var lordCtx = new IncidentContext { kind = ContextKind.Raid, originId = camp.originId, factionId = x.pirate.loadID, partyId = camp.ID, campPartyId = camp.ID, points = 100f, createdTicks = Now, mapLabel = "test" };
            Lord lord = Interception.MakeEncounterLord(x.pirate, x.map, enemies, lordCtx);
            IncidentContext made = Bridge.ContextOf(lord);
            if (made == null) throw new Skip("the pirate lord got no context (Bridge.Notify_LordMade did not attribute it)");
            Expect("c5", made.campPartyId == camp.ID && made.generatedPower > 0f, $"the lord's context: camp party {made.campPartyId}, power {made.generatedPower}");
            camp.tollPaid = new List<int> { colonist.thingIDNumber };
            GenSpawn.Spawn(colonist, CellFinder.RandomSpawnCellForPawnNear(x.map.Center, x.map), x.map);
            Expect("c5", !Tolls.HasPaid(camp, colonists), "a reinforcement kept their pass on entering the camp fight");
            colonist.DeSpawn();
            broken = Camps.StatBroken;
            int returns = Bridge.StatReturns;
            raidEnded = comp.chronicle.entries.Count(e => e.defName == "LW_RaidEnded");
            int allParties = WorldParty.All.Count(p => !p.Destroyed);
            foreach (Pawn e in enemies) e.Kill(null);
            if (x.map.lordManager.lords.Contains(lord)) x.map.lordManager.RemoveLord(lord);
            Expect("c5", Camps.StatBroken == broken + 1, $"the lord's end: broken {broken} -> {Camps.StatBroken}");
            Expect("c5", Bridge.StatReturns == returns && comp.chronicle.entries.Count(e => e.defName == "LW_RaidEnded") == raidEnded && WorldParty.All.Count(p => !p.Destroyed) <= allParties,
                "the survivors launched a second band or wrote a raid-ended line");
            Expect("c5", !comp.contexts.Contains(made), "the camp attack's context was left in the list");
            // One fight per tile: a siege camp and a bandit camp on the caravan's tile.
            camp = Camp(x, x.cross, 100f);
            Pawn c1 = RoadChecks.TempColonist();
            Caravan caravan = RoadChecks.MakeCaravan(x.cross, c1);
            x.caravans.Add(caravan);
            WorldParty siege = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, x.h.Settlement);
            x.made.Add(siege);
            siege.Tile = x.cross;
            siege.siegeUntilTick = Now + GenDate.TicksPerDay;
            siege.siegeFactionId = x.h.Settlement.Faction.loadID;
            siege.strength = 100f;
            List<Command_Action> gizmos = caravan.GetComponent<CompSiegeRelief>()?.GetGizmos().OfType<Command_Action>().ToList() ?? new List<Command_Action>();
            if (gizmos.Count == 0) throw new Skip("the caravan has no attack commands (the comp is not injected yet)");
            Expect("c5", gizmos.Count == 2 && gizmos[0].defaultLabel == "LW_Siege_Gizmo".Translate(x.h.Settlement.Label).Resolve() && gizmos[1].defaultLabel == "LW_Camp_Gizmo".Translate().Resolve(),
                $"the commands: {string.Join(" | ", gizmos.Select(g => g.defaultLabel))}");
            siege.siegeEngagedTick = Now;
            gizmos = caravan.GetComponent<CompSiegeRelief>().GetGizmos().OfType<Command_Action>().ToList();
            Expect("c5", gizmos.Count == 2 && gizmos.All(g => g.Disabled), "a siege fight on the tile did not disable both commands");
            siege.siegeEngagedTick = -1;
            camp.campEngagedTick = Now;
            gizmos = caravan.GetComponent<CompSiegeRelief>().GetGizmos().OfType<Command_Action>().ToList();
            Expect("c5", gizmos.Count == 2 && gizmos.All(g => g.Disabled), "a camp fight on the tile did not disable both commands");
            camp.campEngagedTick = -1;
            // The warlord still rides with the camp, but a sighting does not identify the rider.
            camp.Destroy();
            Pawn leader = PawnGenerator.GeneratePawn(new PawnGenerationRequest(x.pirate.RandomPawnKind(), x.pirate, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Find.WorldPawns.PassToWorld(leader, PawnDiscardDecideMode.KeepForever);
            var figure = new Figure
            {
                id = comp.NextId(), pawn = leader, role = FigureRole.Warlord, status = FigureStatus.Active, factionId = x.pirate.loadID, homeId = x.pirateTown.Settlement.ID,
                homeName = x.pirateTown.Settlement.Label, name = leader.Name.ToStringFull, sinceTicks = SimClock.Now,
            };
            comp.figures.Add(figure);
            Figures.ResetCache();
            try
            {
                if (!Riders.Active) throw new Skip("warlord: notable people are off in this game");
                camp = Camp(x, x.cross, Tuning.T.warlordMinPoints);
                bool assigned = Riders.Assign(camp, x.pirateTown.Settlement);
                Expect("c5", assigned && camp.lw_figureId == figure.id && Riders.PartyOf(figure) == camp, $"the warlord does not ride with the camp (assigned {assigned}, figure {camp.lw_figureId}/{figure.id})");
                string inspect = camp.GetInspectString();
                Expect("c5", inspect.Contains(Camps.InspectLine(camp)), "the camp's inspect string lost the public sighting");
                Expect("c5", !inspect.Contains(figure.name, StringComparison.OrdinalIgnoreCase), "the camp's inspect string disclosed the band's leader");
                SkipNote($"{T}c5: NOT TESTED (warlord kill: the existing figure paths (revenge, grudge, feud) run from the lord's context and are not driven from a camp's band here)");
            }
            finally
            {
                Riders.Release(figure);
                comp.figures.Remove(figure);
                Figures.ResetCache();
                Find.WorldPawns.RemovePawn(leader);
                leader.Discard(silentlyRemoveReferences: true);
            }
        }

        /// <summary>c13: one colony deed per camp break, naming every colonist who took part and listed in each one's record.</summary>
        private static void C13(X x)
        {
            LivingWorldComponent comp = x.comp;
            var talkDeeds = AccessTools.Method(typeof(InteractionWorker_WorldTalk), "Relevant");
            void BreakWith(int n)
            {
                WorldParty band = Camp(x, x.cross, 100f);
                var colonists = new List<Pawn>();
                for (int i = 0; i < n; i++)
                {
                    Pawn p = RoadChecks.TempColonist();
                    x.pawns.Add(p);
                    colonists.Add(p);
                }
                int before = comp.deeds.Count;
                PlayerDeeds.Notify_BanditCampBroken(band, "a quiet place", colonists);
                int made = comp.deeds.Count - before;
                Expect("c13", made == 1, $"a camp broken with {n} colonists made {made} deeds, expected 1");
                Deed d = comp.deeds.LastOrDefault();
                if (d == null) return;
                Expect("c13", d.pawn == null && d.name == Legends.ColonyDeedName,
                    $"the deed for a {n}-colonist break hangs on {d.pawn?.LabelShort ?? "no pawn"} (name {d.name}), expected a colony deed");
                foreach (Pawn p in colonists)
                {
                    Expect("c13", d.text.Contains(p.Name?.ToStringShort ?? p.LabelShort), $"the deed for a {n}-colonist break does not name {p.LabelShort}: \"{d.text}\"");
                    Expect("c13", Legends.Of(comp, p).Contains(d), $"the deed for a {n}-colonist break is missing from {p.LabelShort}'s record");
                    // The shared deed must not cost the participants the old Deeds interaction: relevance is participant-aware.
                    Expect("c13", (bool)talkDeeds.Invoke(null, new object[] { comp, TalkTopic.Deeds, p }),
                        $"{p.LabelShort} lost the Deeds talk after taking part in the {n}-colonist camp break");
                }
                // The guard against an always-relevant check: a colonist with no deed of their own gets no topic.
                Pawn outsider = RoadChecks.TempColonist();
                x.pawns.Add(outsider);
                if (outsider != null && Legends.Of(comp, outsider).Count == 0)
                    Expect("c13", !(bool)talkDeeds.Invoke(null, new object[] { comp, TalkTopic.Deeds, outsider }),
                        $"{outsider.LabelShort} has no deed of their own but can still talk about the Deeds topic");
            }
            BreakWith(2);
            BreakWith(4);
            C13SavedName(x);
            C13DiscardedRow(x);
            C13NameMatch(x);
        }

        /// <summary>c13 continued: after a save/load, a discarded participant keeps the shared deed under the saved name.</summary>
        private static void C13SavedName(X x)
        {
            if (Scribe.mode != LoadSaveMode.Inactive)
            {
                SkipNote($"{T}c13: NOT TESTED (saved-name lookup: a Scribe session is open)");
                return;
            }
            LivingWorldComponent comp = x.comp;
            Pawn a = RoadChecks.TempColonist(), b = RoadChecks.TempColonist();
            if (a == null || b == null)
            {
                SkipNote($"{T}c13: NOT TESTED (saved-name lookup: no temp colonist)");
                return;
            }
            x.pawns.Add(a);
            x.pawns.Add(b);
            string aName = a.Name?.ToStringShort ?? a.LabelShort, bName = b.Name?.ToStringShort ?? b.LabelShort;
            Legends.Add(a, "a solo feat before the camp");
            Deed solo = comp.deeds.LastOrDefault();
            WorldParty band = Camp(x, x.cross, 100f);
            int before = comp.deeds.Count;
            PlayerDeeds.Notify_BanditCampBroken(band, "a quiet place", new List<Pawn> { a, b });
            Deed shared = comp.deeds.Count == before + 1 ? comp.deeds[before] : null;
            if (shared == null || solo == null)
            {
                Expect("c13", false, $"the saved-name break made {comp.deeds.Count - before} deeds, expected the solo deed plus one shared deed");
                return;
            }
            if (!Forget(a)) return;
            string dir = Path.Combine(Path.GetTempPath(), "lw-c13-" + Guid.NewGuid().ToString("N"));
            List<Deed> real = comp.deeds;
            try
            {
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "deeds.xml");
                var written = new List<Deed> { solo, shared };
                Scribe.saver.InitSaving(file, "Block");
                try { Scribe_Collections.Look(ref written, "deeds", LookMode.Deep); }
                finally { Scribe.saver.FinalizeSaving(); }
                List<Deed> loaded = null;
                Scribe.loader.InitLoading(file);
                foreach (Pawn known in shared.people)
                    if (known is { Discarded: false }) RegisterLoaded(known); // the file holds deeds only: the living must be found by their reference
                try { Scribe_Collections.Look(ref loaded, "deeds", LookMode.Deep); }
                finally { Scribe.loader.FinalizeLoading(); }
                Expect("c13", loaded != null && loaded.Count == 2, $"the deed round-trip read back {loaded?.Count ?? 0} deeds, expected 2");
                if (loaded == null || loaded.Count != 2) return;
                comp.deeds = loaded;
                Expect("c13", Legends.Of(comp, null, aName).Any(d => d.name == Legends.ColonyDeedName && d.text == shared.text),
                    $"the pawnless record of the discarded {a.LabelShort} loses the shared deed");
                Expect("c13", Legends.Of(comp, null, bName).Any(d => d.name == Legends.ColonyDeedName && d.text == shared.text),
                    $"the pawnless record of {b.LabelShort} loses the shared deed");
                Expect("c13", Legends.Of(comp, null, aName).Any(d => d.text == solo.text),
                    $"the discarded {a.LabelShort} loses their own saved deed from the pawnless record");
            }
            finally
            {
                comp.deeds = real;
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        /// <summary>Takes a temp colonist out of the game for good: only a destroyed pawn the world no longer keeps can be discarded.</summary>
        private static bool Forget(Pawn p)
        {
            if (!p.Destroyed) p.Destroy();
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
            p.Discard(silentlyRemoveReferences: true);
            Expect("c13", p.Discarded, $"the fixture could not discard {p.LabelShort}");
            return p.Discarded;
        }

        /// <summary>c13 continued: the page's rows keep a discarded participant who has no deed of their own.</summary>
        private static void C13DiscardedRow(X x)
        {
            if (Scribe.mode != LoadSaveMode.Inactive)
            {
                SkipNote($"{T}c13: NOT TESTED (page rows: a Scribe session is open)");
                return;
            }
            LivingWorldComponent comp = x.comp;
            Pawn gone = RoadChecks.TempColonist(), live = RoadChecks.TempColonist();
            if (gone == null || live == null)
            {
                SkipNote($"{T}c13: NOT TESTED (page rows: no temp colonist)");
                return;
            }
            x.pawns.Add(gone);
            x.pawns.Add(live);
            string goneName = gone.Name?.ToStringShort ?? gone.LabelShort;
            WorldParty band = Camp(x, x.cross, 100f);
            int before = comp.deeds.Count;
            PlayerDeeds.Notify_BanditCampBroken(band, "a quiet place", new List<Pawn> { gone, live });
            Deed shared = comp.deeds.Count == before + 1 ? comp.deeds[before] : null;
            if (shared == null)
            {
                Expect("c13", false, $"the page-row break made {comp.deeds.Count - before} deeds, expected 1 shared deed");
                return;
            }
            if (!Forget(gone)) return;
            string dir = Path.Combine(Path.GetTempPath(), "lw-c13-" + Guid.NewGuid().ToString("N"));
            List<Deed> real = comp.deeds;
            try
            {
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "deeds.xml");
                var written = new List<Deed> { shared };
                Scribe.saver.InitSaving(file, "Block");
                try { Scribe_Collections.Look(ref written, "deeds", LookMode.Deep); }
                finally { Scribe.saver.FinalizeSaving(); }
                List<Deed> loaded = null;
                Scribe.loader.InitLoading(file);
                foreach (Pawn known in shared.people)
                    if (known is { Discarded: false }) RegisterLoaded(known); // the file holds deeds only: the living must be found by their reference
                try { Scribe_Collections.Look(ref loaded, "deeds", LookMode.Deep); }
                finally { Scribe.loader.FinalizeLoading(); }
                Expect("c13", loaded != null && loaded.Count == 1, $"the deed round-trip read back {loaded?.Count ?? 0} deeds, expected 1");
                if (loaded == null || loaded.Count != 1) return;
                comp.deeds = loaded;
                var page = new Page_Legends();
                AccessTools.Method(typeof(Page_Legends), "Rebuild").Invoke(page, new object[] { comp, new List<Pawn> { live } });
                var rows = (List<(Pawn pawn, string name, List<Deed> deeds)>)AccessTools.Field(typeof(Page_Legends), "rows").GetValue(page);
                Expect("c13", rows.Any(r => r.pawn == null && r.name == goneName && r.deeds.Any(d => d.text == shared.text)),
                    $"after discard/save/load the page's rows lose {gone.LabelShort}, named by a shared deed with none of their own");
                Expect("c13", rows.Count(r => r.pawn == live) == 1 && !rows.Any(r => r.pawn == null && r.name == (live.Name?.ToStringShort ?? live.LabelShort)),
                    $"a living participant of a shared deed gets more than one row");
            }
            finally
            {
                comp.deeds = real;
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        private static void RegisterLoaded(Pawn p) =>
            ((LoadedObjectDirectory)AccessTools.Field(typeof(CrossRefHandler), "loadedObjectDirectory").GetValue(Scribe.loader.crossRefs)).RegisterLoaded(p);

        /// <summary>c13 continued: a shared deed belongs to its participants, whatever they are called then or later.</summary>
        private static void C13NameMatch(X x)
        {
            LivingWorldComponent comp = x.comp;
            Pawn twinA = RoadChecks.TempColonist(), twinB = RoadChecks.TempColonist();
            Pawn odd = RoadChecks.TempColonist(), clean = RoadChecks.TempColonist(), renamed = RoadChecks.TempColonist();
            if (twinA == null || twinB == null || odd == null || clean == null || renamed == null)
            {
                SkipNote($"{T}c13: NOT TESTED (name match: no temp colonist)");
                return;
            }
            x.pawns.AddRange(new[] { twinA, twinB, odd, clean, renamed });
            twinA.Name = twinB.Name = new NameSingle("Twin");
            odd.Name = new NameSingle("Odd, Name");
            clean.Name = new NameSingle("Clean Name"); // a generated name can be that of somebody dead in an earlier deed
            renamed.Name = new NameSingle("Before Rename");
            WorldParty band = Camp(x, x.cross, 100f);
            int before = comp.deeds.Count;
            PlayerDeeds.Notify_BanditCampBroken(band, "a quiet place", new List<Pawn> { twinA, twinB, odd, clean, renamed });
            Deed d = comp.deeds.Count == before + 1 ? comp.deeds[before] : null;
            if (d == null)
            {
                Expect("c13", false, $"the name-match break made {comp.deeds.Count - before} deeds, expected 1");
                return;
            }
            Expect("c13", Legends.Of(comp, twinA).Contains(d) && Legends.Of(comp, twinB).Contains(d), "duplicate short names: a twin lost the shared deed");
            Expect("c13", d.text.Contains("Odd, Name"), $"the deed truncated a participant name holding a comma: \"{d.text}\"");
            Expect("c13", Legends.Of(comp, clean).Contains(d), "a comma inside one participant's name strays the clean participant's record");
            Expect("c13", Legends.Of(comp, odd).Contains(d), "a participant whose name holds a comma lost the shared deed");
            renamed.Name = new NameSingle("After Rename");
            Expect("c13", Legends.Of(comp, renamed).Contains(d), "a participant renamed after the deed lost it");
            // None of them is on a home map's roster, as on the way back from the camp: they are alive all the same.
            var away = Page_Legends.BuildRows(comp, new List<Pawn>());
            Expect("c13", !away.Any(r => r.pawn == null && r.name != Legends.ColonyDeedName && d.names.Contains(r.name)), $"a living participant away from home has a row of the dead: {string.Join(", ", away.Where(r => r.pawn == null).Select(r => r.name))}");
            Expect("c13", d.people.All(q => away.Count(r => r.pawn == q) == 1), "a living participant away from home has no row, or two");
            Expect("c13", Legends.Of(comp, clean).Contains(d), "renaming one participant strays another's record");
        }

        /// <summary>c6: faults, each with the proof that it fired.</summary>
        private static void C6(X x)
        {
            LivingWorldComponent comp = x.comp;
            // The way to the camp's tile cannot be found: an unreachable tile (water) makes the arrival code's destination-lost path run.
            PlanetLayer layer = x.map.Tile.Layer;
            PlanetTile water = PlanetTile.Invalid;
            for (int i = 0; i < layer.TilesCount && !water.Valid; i++)
            {
                var c = new PlanetTile(i, layer);
                if (c.Tile.WaterCovered && !Find.WorldReachability.CanReach(x.pirateTown.Settlement.Tile, c)) water = c;
            }
            if (water.Valid)
            {
                WorldParty lost = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, water);
                x.made.Add(lost);
                lost.mission = Camps.Camp;
                lost.strength = lost.strengthPaid = 100f;
                Expect("c6", lost.phase == PartyPhase.Outbound, "the lost band did not start outbound");
                Drive(lost);
                Expect("c6", lost.phase == PartyPhase.Returning && !lost.Camping && Mathf.Abs(lost.strength - 100f) < 0.01f, $"no path: phase {lost.phase}, camping {lost.Camping}, strength {lost.strength}");
            }
            else SkipNote($"{T}c6: SKIP (path request: the world has no unreachable water tile)");
            // No encounter map on the camp's tile: it is re-picked among its neighbours; with none left the band goes home.
            WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
            x.made.Add(band);
            band.mission = Camps.Camp;
            band.strength = band.strengthPaid = 100f;
            band.Tile = x.cross;
            Camps.TestRefusedTiles.Add(x.cross.tileId);
            int repicked = Camps.StatRepicked;
            Camps.Begin(band);
            Expect("c6", Camps.StatRepicked == repicked + 1 && band.Camping && band.Tile != x.cross && Find.WorldGrid.ApproxDistanceInTiles(band.Tile, x.cross) < 2.5f, $"re-pick: {repicked} -> {Camps.StatRepicked}, camping {band.Camping}, tile {band.Tile.tileId} (was {x.cross.tileId})");
            band.Destroy();
            band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
            x.made.Add(band);
            band.mission = Camps.Camp;
            band.strength = band.strengthPaid = 100f;
            band.Tile = x.cross;
            var around = new List<PlanetTile>();
            layer.GetTileNeighbors(x.cross, around);
            foreach (PlanetTile n in around) Camps.TestRefusedTiles.Add(n.tileId);
            int noTile = Camps.StatNoTile;
            Camps.Begin(band);
            Expect("c6", Camps.StatNoTile == noTile + 1 && !band.Camping && band.phase == PartyPhase.Returning, $"no tile: {noTile} -> {Camps.StatNoTile}, camping {band.Camping}, phase {band.phase}");
            Camps.TestRefusedTiles.Clear();
            band.Destroy();
            // The world cap holds with the budget there: counted bands at the cap spawn nothing and draw nothing (also c1); the colony wiped mid-camp: no colony, a camp goes on and says nothing.
            WorldParty camp = Camp(x, x.cross, 100f);
            Camps.TestNoColony = true;
            int messages = Camps.StatMessages;
            Expect("c6", !Camps.Relevant(camp), "a camp was relevant with no colony and no followed town");
            camp.campMsgTick = -1;
            Camps.Announce(camp, Now + 5 * GenDate.TicksPerDay);
            Expect("c6", Camps.StatMessages == messages, "a camp was announced with no colony");
            camp.campUntilTick = Now;
            Camps.Step(camp, Now);
            Expect("c6", !camp.Camping, "the camp did not end its dwell with no colony");
            Camps.TestNoColony = false;
            camp.Destroy();
            // The origin town gone mid-camp: the band that ends its dwell has no home to turn back to and is removed, without error.
            camp = Camp(x, x.cross, 100f);
            camp.originId = -1;
            camp.campUntilTick = Now;
            Camps.TestRoll = null;
            Camps.Step(camp, Now);
            Expect("c6", camp.Destroyed || camp.phase == PartyPhase.Outbound && !camp.Camping, $"origin gone: destroyed {camp.Destroyed}, phase {camp.phase}");
            // The band's people are defeated: a band on its way does not set up, and a camp at the end of its dwell moves on no more (the same dwells do while they stand).
            band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
            x.made.Add(band);
            band.mission = Camps.Camp;
            band.strength = band.strengthPaid = 100f;
            band.Tile = x.cross;
            bool Roams(bool defeated)
            {
                for (int i = 0; i < 25; i++)
                {
                    WorldParty c = Camp(x, x.cross, 100f);
                    c.campUntilTick = Now;
                    int roams = Camps.StatRoams;
                    x.pirate.defeated = defeated;
                    try { Camps.Step(c, Now); }
                    finally { x.pirate.defeated = false; }
                    bool roamed = Camps.StatRoams > roams;
                    if (!c.Destroyed) c.Destroy();
                    if (roamed) return true;
                }
                return false;
            }
            x.pirate.defeated = true;
            try { Camps.Begin(band); }
            finally { x.pirate.defeated = false; }
            Expect("c6", !band.Camping && (band.Destroyed || band.phase == PartyPhase.Returning), $"a band of a defeated people set up its camp: camping {band.Camping}, destroyed {band.Destroyed}, phase {band.phase}");
            if (!band.Destroyed) band.Destroy();
            Expect("c6", Roams(defeated: false), "precondition: none of 25 camps moved on");
            Expect("c6", !Roams(defeated: true), "a camp of a defeated people moved on to another tile");
            // The setting turned off with camps live: the camped band goes home with everything, a marching one is called off on arrival; none vanishes.
            WorldParty live = Camp(x, x.cross, 120f);
            live.silver = 200f;
            WorldParty marching = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
            x.made.Add(marching);
            marching.mission = Camps.Camp;
            marching.strength = marching.strengthPaid = 90f;
            LivingWorldMod.Stored.banditCampFrequency = 0f;
            int released = Camps.StatReleased, called = Camps.StatCalledOff;
            Drive(live); // its own step: the dwell branch
            Expect("c6", Camps.StatReleased == released + 1 && !live.Camping && live.phase == PartyPhase.Returning && live.silver == 200f && Mathf.Abs(live.strength - 120f) < 0.01f, $"released {released} -> {Camps.StatReleased}, phase {live.phase}, silver {live.silver}, strength {live.strength}");
            marching.Tile = x.cross;
            Expect("c6", !marching.kind.Worker.ArrivedAtDestination(marching) && Camps.StatCalledOff == called + 1 && marching.phase == PartyPhase.Returning && Mathf.Abs(marching.strength - 90f) < 0.01f, $"called off {called} -> {Camps.StatCalledOff}, phase {marching.phase}, strength {marching.strength}");
            float garrison = x.pirateTown.garrison;
            live.kind.Worker.ArrivedHome(live);
            Expect("c6", Mathf.Abs(x.pirateTown.garrison - garrison - 120f) < 0.01f, "the released band's strength did not come home");
            LivingWorldMod.Stored.banditCampFrequency = 1f;
            // The setting turned off in the middle of a fight: the band is not turned back under it (the fight ends through its lord), and the survivors of a broken camp go home with what they have.
            Pawn fighter = RoadChecks.TempColonist();
            x.pawns.Add(fighter);
            var fighters = new List<Pawn> { fighter };
            WorldParty fight = Camp(x, x.cross, 100f);
            fight.silver = 100f;
            fight.campEngagedTick = Now;
            var fightCtx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, campPartyId = fight.ID, partyId = fight.ID, factionId = x.pirate.loadID, generatedPower = 100f, createdTicks = Now };
            comp.contexts.Add(fightCtx);
            LivingWorldMod.Stored.banditCampFrequency = 0f;
            released = Camps.StatReleased;
            Camps.Step(fight, Now + 100);
            Expect("c6", Camps.StatReleased == released && fight.Camping && fight.phase == PartyPhase.Outbound && fight.campEngagedTick >= 0, $"a camp in a fight was released by the setting going off: released {released} -> {Camps.StatReleased}, phase {fight.phase}, engaged {fight.campEngagedTick}");
            Camps.EndAttack(fight, fightCtx, heldPower: 10f, fighters, routed: true);
            Expect("c6", !fight.Destroyed && fight.phase == PartyPhase.Returning && Mathf.Abs(fight.silver - 100f) < 0.01f, $"the survivors of a camp broken with the setting off: destroyed {fight.Destroyed}, phase {fight.phase}, silver {fight.silver}");
            LivingWorldMod.Stored.banditCampFrequency = 1f;
            // A band already walking home when its fight ends broken (turned back by something else) is not removed by the end of the camp.
            WorldParty homeBound = Camp(x, x.cross, 100f);
            homeBound.silver = 77f;
            homeBound.campEngagedTick = Now;
            homeBound.TurnBack();
            homeBound.campUntilTick = -1;
            Camps.EndAttack(homeBound, new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, campPartyId = homeBound.ID, partyId = homeBound.ID, factionId = x.pirate.loadID, generatedPower = 100f }, heldPower: 10f, fighters, routed: true);
            Expect("c6", !homeBound.Destroyed && homeBound.phase == PartyPhase.Returning && Mathf.Abs(homeBound.silver - 77f) < 0.01f, $"a band walking home was removed when its fight ended: destroyed {homeBound.Destroyed}, silver {homeBound.silver}");
        }

        /// <summary>c8: the truth rule: no forbidden wording in the keyed strings, the chronicle texts, or what the colony reads (inspect, Region row, message, gizmo); never a tile or an exact count.</summary>
        private static readonly string[] Forbidden = { "blocked", "road is", "trade has stopped", "can trade", "cannot trade", "merchants avoid", "siege camp" };

        private static void C8(X x)
        {
            string path = Path.Combine(LoadedModManager.GetMod<LivingWorldMod>().Content.RootDir, "Languages", "English", "Keyed", "Camps.xml");
            string xml = File.ReadAllText(path);
            foreach (string bad in Forbidden)
                Expect("c8", xml.IndexOf(bad, StringComparison.OrdinalIgnoreCase) < 0, $"Camps.xml says \"{bad}\"");
            foreach (ChronicleEventDef def in new[] { LWChronicleDefOf.LW_BanditCamp, LWChronicleDefOf.LW_BanditCampBroken })
                foreach (string bad in Forbidden)
                    Expect("c8", def.text.IndexOf(bad, StringComparison.OrdinalIgnoreCase) < 0, $"{def.defName} says \"{bad}\"");
            // What the colony reads.
            WorldParty camp = Camp(x, x.cross, 117f);
            var seen = new List<string> { Camps.InspectLine(camp), camp.GetInspectString(), camp.Label, Camps.Place(camp.Tile) };
            camp.campMsgTick = -1;
            Camps.Announce(camp, Now + 3 * GenDate.TicksPerDay);
            if (Camps.LastMessage != null) seen.Add(Camps.LastMessage);
            else Log.Message($"{T}c8: no camp message was made (the camp is not near the colony: {Camps.Relevant(camp)})");
            camp.campEngagedTick = -1;
            Row(x, camp, seen);
            Pawn colonist = RoadChecks.TempColonist();
            Caravan caravan = RoadChecks.MakeCaravan(x.cross, colonist);
            x.caravans.Add(caravan);
            foreach (Command_Action g in (caravan.GetComponent<CompSiegeRelief>()?.GetGizmos() ?? Array.Empty<Gizmo>()).OfType<Command_Action>()) seen.Add(g.defaultLabel + " " + g.defaultDesc);
            WorldParty roaming = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
            x.made.Add(roaming);
            roaming.mission = Camps.Camp;
            roaming.strength = 64f;
            seen.Add(roaming.GetInspectString());
            roaming.TurnBack();
            seen.Add(roaming.GetInspectString());
            foreach (string s in seen)
            {
                Expect("c8", !s.NullOrEmpty(), "an empty camp line");
                foreach (string bad in Forbidden)
                    Expect("c8", s.IndexOf(bad, StringComparison.OrdinalIgnoreCase) < 0, $"\"{s}\" says \"{bad}\"");
                Expect("c8", !s.Contains(x.cross.tileId.ToString()), $"\"{s}\" names the camp's tile");
                Expect("c8", !s.Contains("117"), $"\"{s}\" gives the camp's exact strength");
            }
            Expect("c8", Camps.InspectLine(camp).Contains(BandSize.Word(117f)) && !Camps.InspectLine(camp).Contains(Camps.Approx(117f).ToString()), $"the inspect line does not say in words how strong: {Camps.InspectLine(camp)}");
            // Raid points are a strength, never a head count; the date is the game's own form, not a day number.
            foreach (string s in seen)
            {
                Expect("c8", s.IndexOf("fighters", StringComparison.OrdinalIgnoreCase) < 0, $"\"{s}\" counts heads");
                Expect("c8", !s.Contains("since day"), $"\"{s}\" gives a day number");
            }
            Expect("c8", Camps.InspectLine(camp).Contains(Camps.DateOf(camp.campSeenTick)), $"the inspect line does not say the date: {Camps.InspectLine(camp)}");
            Expect("c8", !xml.Contains("fighters") && !xml.Contains("strength about") && !xml.Contains("{DAY}"), "Camps.xml still counts fighters, raid points or a day number");
            Expect("c8", xml.Contains("robbed travellers from {ORIGIN} near {COLONY}"), "the robbery text is not the plain one");
            foreach (string s in seen.Take(2)) Expect("c8", !s.Contains("Heading to") && !s.Contains("ETA"), $"\"{s}\" has the party's heading or ETA");
            // The Region page: a camp near the colony has a row; with the setting off, or far from every colony, none.
            Expect("c8", (RowOf(camp) != null) == Camps.Relevant(camp), "the Region row and the camp's relevance disagree");
            Camps.TestNoColony = true;
            Expect("c8", RowOf(camp) == null, "a camp far from every colony has a Region row");
            Camps.TestNoColony = false;
            LivingWorldMod.Stored.banditCampFrequency = 0f;
            Expect("c8", RowOf(camp) == null, "a Region row is listed with the setting off");
            LivingWorldMod.Stored.banditCampFrequency = 1f;
        }

        private static Matter RowOf(WorldParty camp) => OpenMatters.Build(Now).Find(m => m.kind == MatterKind.BanditCamp && m.target.HasWorldObject && m.target.WorldObject == camp);

        private static void Row(X x, WorldParty camp, List<string> seen)
        {
            Matter row = RowOf(camp);
            if (row != null)
            {
                seen.Add(row.what);
                seen.Add(row.due);
            }
            else Log.Message($"{T}c8: no Region row for the camp (it is not within {x.tuning.banditNearRadius} tiles of the colony or of a followed town)");
        }

        /// <summary>c9: message spam: six camps over sixty days, at most two messages each, at most one a day, and the shared cap of the day's alerts.</summary>
        private static void C9(X x)
        {
            LivingWorldTuningDef t = x.tuning;
            var tiles = OkTilesNear(x.map.Tile, 24, 40).Where(c => Camps.NearColony(c)).ToList();
            var camps = new List<WorldParty>();
            foreach (PlanetTile c in tiles)
            {
                if (camps.Count >= 6) break;
                if (!Camps.TileOk(c)) continue;
                camps.Add(Camp(x, c, 80f));
            }
            if (camps.Count < 6) throw new Skip($"only {camps.Count} tiles near the colony could take a camp");
            int start = Now + 1000 * GenDate.TicksPerDay; // days no live message has used
            var perCamp = new int[camps.Count];
            int perDayMax = 0, total = 0;
            foreach (WorldParty c in camps) c.campMsgTick = -1;
            for (int day = 0; day < 60; day++)
            {
                int today = 0;
                for (int i = 0; i < camps.Count; i++)
                {
                    int before = Camps.StatMessages;
                    Camps.Announce(camps[i], start + day * GenDate.TicksPerDay + i * 100);
                    int made = Camps.StatMessages - before;
                    perCamp[i] += made;
                    today += made;
                }
                perDayMax = Math.Max(perDayMax, today);
                total += today;
            }
            Expect("c9", perDayMax <= 1, $"{perDayMax} camp messages in one day");
            Expect("c9", perCamp.All(n => n <= 2), $"messages per camp over 60 days: {string.Join(",", perCamp)}");
            Expect("c9", total >= 3, $"only {total} camp messages in 60 days (the counter must fire)");
            // The shared cap: a day whose alerts are used up takes no camp message; one camp message takes one of the day's alerts.
            foreach (WorldParty c in camps) c.campMsgTick = -1;
            int cap = t.siegeAlertMaxPerDay;
            t.siegeAlertMaxPerDay = 0;
            int msgs = Camps.StatMessages;
            Camps.Announce(camps[0], start + 100 * GenDate.TicksPerDay);
            Expect("c9", Camps.StatMessages == msgs, "a camp message came on a day with the alerts used up");
            t.siegeAlertMaxPerDay = cap;
            Sieges.ResetStatics();
            Camps.Announce(camps[0], start + 101 * GenDate.TicksPerDay);
            Camps.Announce(camps[1], start + 101 * GenDate.TicksPerDay + 5);
            Expect("c9", Camps.StatMessages == msgs + 1, $"two camp messages in a day: {Camps.StatMessages - msgs}");
            // A robbery near the colony: one message from the same daily cap, then none that day; with no colony none at all.
            foreach (WorldParty c in camps) c.campMsgTick = Now;
            Sieges.ResetStatics();
            WorldParty victim1 = Merchants(x);
            msgs = Camps.StatMessages;
            int told = Camps.StatRobberyMessages;
            Camps.AnnounceRobbery(victim1, camps[0]);
            Expect("c9", Camps.StatMessages == msgs + 1 && Camps.StatRobberyMessages == told + 1 && Camps.LastMessage != null && Camps.LastMessage.Contains(x.h.Settlement.Label), $"the robbery near the colony: messages {msgs} -> {Camps.StatMessages}, text {Camps.LastMessage}");
            Camps.AnnounceRobbery(victim1, camps[1]);
            Expect("c9", Camps.StatMessages == msgs + 1, "a second robbery message in one day");
            Camps.Announce(camps[2], Now + 1);
            Expect("c9", Camps.StatMessages == msgs + 1, "a camp message after the robbery message in one day (the cap is shared)");
            Sieges.ResetStatics();
            Camps.TestNoColony = true;
            Camps.AnnounceRobbery(victim1, camps[0]);
            Camps.TestNoColony = false;
            Expect("c9", Camps.StatMessages == msgs + 1, "a robbery far from every colony was told");
            // The first camp seen near the colony is the only one in the chronicle.
            Expect("c9", x.comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_BanditCamp) <= 1, "more than one camp reached the chronicle");
        }

        /// <summary>c12: camps meet travellers: a tile travellers were seen on is picked (and one near a colony only when the cap allows), the victim rule scores a path, and the purse comes from the town's stock and goes back with the band.</summary>
        private static void C12(X x)
        {
            LivingWorldTuningDef t = x.tuning;
            // Steps are observed: merchants and travellers walk the way, the tiles they crossed are remembered, a control party the camps never stop is not.
            Camps.ClearTraffic();
            WorldParty m = Merchants(x);
            WorldParty poor = Merchants(x, silver: 1f, units: 0f); // below the least loot worth a stop: never a victim
            int noted = Camps.StatTrafficNoted;
            Drive(poor);
            Expect("c12", Camps.StatTrafficNoted == noted && Camps.TrafficTiles == 0, $"a party camps never stop counted as traffic: noted {noted} -> {Camps.StatTrafficNoted}");
            Drive(m);
            Expect("c12", Camps.StatTrafficNoted > noted && Camps.TrafficAt(x.cross) >= 1, $"the way's tiles were not remembered: noted {noted} -> {Camps.StatTrafficNoted}, steps at the crossing {Camps.TrafficAt(x.cross)}");
            PlanetTile from = x.h.Settlement.Tile;
            int picks = Camps.StatTrafficPicks;
            bool found = Camps.PickTile(from, PlanetTile.Invalid, x.pirate, false, true, out PlanetTile onTraffic);
            Expect("c12", found && Camps.TrafficAt(onTraffic) > 0 && Camps.StatTrafficPicks == picks + 1, $"the camp's tile was not one travellers crossed: tile {(found ? onTraffic.tileId.ToString() : "none")}, steps there {(found ? Camps.TrafficAt(onTraffic) : 0)}");
            // The same pick with nothing observed is the corridor's, and counts no traffic pick.
            Camps.ClearTraffic();
            picks = Camps.StatTrafficPicks;
            Camps.PickTile(from, PlanetTile.Invalid, x.pirate, false, true, out PlanetTile bare);
            Expect("c12", Camps.StatTrafficPicks == picks, "a pick with no traffic seen counted as a traffic pick");
            // Traffic is forgotten after the window (a window of -1 days: everything seen is already old).
            Drive(Merchants(x));
            Expect("c12", Camps.TrafficTiles > 0 && Camps.TrafficAt(x.cross) >= 1, "no traffic was seen for the forgetting check");
            int days = t.banditTrafficDays;
            t.banditTrafficDays = -1;
            try
            {
                Expect("c12", Camps.TrafficAt(x.cross) == 0, "traffic seen before the window was still counted");
            }
            finally
            {
                t.banditTrafficDays = days;
            }
            // The cap near a colony: a pick that may not stand near the colony never does.
            if (Camps.PickTile(from, PlanetTile.Invalid, x.pirate, true, false, out PlanetTile far)) Expect("c12", !Camps.NearColony(far), $"a camp was placed near the colony ({far.tileId}) with the cap full");
            else SkipNote($"{T}c12: SKIP (cap: no tile outside the colony's radius within reach of {x.h.Settlement.Label})");
            // A launch meant to be near never camps outside the colony's radius, whatever traffic far from it scores: the tile is near or there is none, and a full cap leaves none.
            // The radius is narrowed to just inside the crossing, so the traffic the merchants leave there is "far" and outscores the near corridor.
            Camps.ClearTraffic();
            Drive(Merchants(x));
            float crossDistance = Camps.DistanceToColony(x.cross);
            float radius = t.banditNearRadius;
            if (Camps.TrafficTiles == 0 || crossDistance < 4f) SkipNote($"{T}c12: SKIP (near launch with far traffic only: the observed traffic is {(Camps.TrafficTiles == 0 ? "empty" : $"{crossDistance:F1} tiles from the colony, too close to stand outside a narrowed radius")})");
            else
            {
                t.banditNearRadius = crossDistance - 1f;
                try
                {
                    bool nearFound = Camps.PickTile(from, PlanetTile.Invalid, x.pirate, true, true, out PlanetTile nearTile, mustNear: true);
                    Expect("c12", Camps.TrafficAt(x.cross) > 0 && !Camps.NearColony(x.cross), "the far traffic the check needs is not far");
                    Expect("c12", !nearFound || Camps.NearColony(nearTile), $"a near pick landed outside the colony's radius: tile {nearTile.tileId}, {Camps.DistanceToColony(nearTile):F1} tiles from it (radius {t.banditNearRadius:F1})");
                }
                finally
                {
                    t.banditNearRadius = radius;
                }
            }
            Expect("c12", !Camps.PickTile(from, PlanetTile.Invalid, x.pirate, true, false, out PlanetTile capped, mustNear: true), $"a near pick with the cap full found tile {capped.tileId}");
            // The pity launch with the cap full: no camp stands near, so no pity camp is counted and the pity is kept.
            if (Find.WorldGrid.ApproxDistanceInTiles(x.pirateTown.Settlement.Tile, x.map.Tile) > t.banditNearRadius) SkipNote($"{T}c12: SKIP (pity with the cap full: the pirate town is outside the colony's radius)");
            else
            {
                LivingWorldComponent comp = x.comp;
                float near = t.banditSpawnChanceNear, farChance = t.banditSpawnChanceFar;
                int maxCamps = t.banditMaxCamps;
                int spawned = Camps.StatSpawned, pity = Camps.StatPity;
                bool ever = comp.campEver;
                try
                {
                    t.banditSpawnChanceNear = t.banditSpawnChanceFar = 0f;
                    comp.campEver = false;
                    Camps.TestColonyDays = t.banditPityDay + 1;
                    x.pirateTown.garrison = Math.Max(x.pirateTown.garrison, 600f);
                    Camps.DailyStep(comp); // with room, the pity launch happens (the precondition of the part below)
                    bool launches = Camps.StatPity == pity + 1;
                    foreach (WorldParty p in WorldParty.All.ToArray())
                        if (!x.partiesBefore.Contains(p) && !x.made.Contains(p) && !p.Destroyed && Camps.IsCamp(p)) p.Destroy();
                    if (!launches) SkipNote($"{T}c12: SKIP (pity with the cap full: no pity camp comes even with room near the colony)");
                    pity = Camps.StatPity;
                    t.banditMaxCamps = 0;
                    comp.campEver = false;
                    x.pirateTown.garrison = Math.Max(x.pirateTown.garrison, 600f);
                    Camps.DailyStep(comp);
                    Expect("c12", !launches || (Camps.StatPity == pity && !comp.campEver), $"a pity camp was counted with no room near the colony: pity {pity} -> {Camps.StatPity}, campEver {comp.campEver}, spawned {spawned} -> {Camps.StatSpawned}");
                }
                finally
                {
                    t.banditSpawnChanceNear = near;
                    t.banditSpawnChanceFar = farChance;
                    t.banditMaxCamps = maxCamps;
                    comp.campEver = ever;
                    Camps.TestColonyDays = null;
                    foreach (WorldParty p in WorldParty.All.ToArray())
                        if (!x.partiesBefore.Contains(p) && !x.made.Contains(p) && !p.Destroyed && Camps.IsCamp(p)) p.Destroy();
                }
            }
            // The purse: goods from the town's stock, at most the tuned value, at most a tenth of one stock, no silver; they come home with the band.
            CompSettlementLife town = x.pirateTown;
            for (int i = 0; i < town.stock.Length; i++) town.stock[i] = 0f;
            town.stock[0] = 1000f;
            float stockBefore = town.stock.Sum();
            WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
            x.made.Add(band);
            band.mission = Camps.Camp;
            Camps.SeedPurse(band, town);
            float value = band.CargoValue;
            Expect("c12", value > 0f && value <= t.banditPurseValue + 0.5f && band.silver == 0f && band.cargo[0] <= 100.01f, $"the purse: worth {value:F0}, silver {band.silver}, goods {band.cargo[0]} of 1000 (cap {t.banditPurseValue}, a tenth of one stock)");
            Expect("c12", Mathf.Abs(stockBefore - town.stock.Sum() - band.cargo.Sum()) < 0.01f, $"the stock fell by {stockBefore - town.stock.Sum()}, the band carries {band.cargo.Sum()}");
            band.strength = band.strengthPaid = 0f;
            band.kind.Worker.ArrivedHome(band);
            Expect("c12", Mathf.Abs(town.stock.Sum() - stockBefore) < 0.01f, $"the purse did not come home with the band: stock {stockBefore} -> {town.stock.Sum()}");
            // A town with no stock gives nothing, and the setting of 0 gives nothing.
            for (int i = 0; i < town.stock.Length; i++) town.stock[i] = 0f;
            WorldParty empty = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
            x.made.Add(empty);
            Camps.SeedPurse(empty, town);
            Expect("c12", empty.cargo.Sum() == 0f, "a town with nothing in stock gave goods");
            town.stock[0] = 1000f;
            float purse = t.banditPurseValue;
            t.banditPurseValue = 0f;
            Camps.SeedPurse(empty, town);
            t.banditPurseValue = purse;
            Expect("c12", empty.cargo.Sum() == 0f && town.stock[0] == 1000f, "a purse tuned to 0 took goods");
        }

        /// <summary>c10: the random state: the daily step leaves it as it was in history, with the setting off, and with nothing eligible.</summary>
        private static void C10(X x)
        {
            LivingWorldComponent comp = x.comp;
            LivingWorldTuningDef t = x.tuning;
            t.banditSpawnChanceNear = t.banditSpawnChanceFar = 1f;
            Camps.TestColonyDays = 20;
            x.pirateTown.garrison = Math.Max(x.pirateTown.garrison, 600f);
            var before = RandState();
            int spawned = Camps.StatSpawned;
            using (SimClock.History(-GenDate.TicksPerDay))
                Camps.DailyStep(comp);
            Expect("c10", RandState() == before && Camps.StatSpawned == spawned, "the daily step in history changed the random state or made a camp");
            LivingWorldMod.Stored.banditCampFrequency = 0f;
            Camps.DailyStep(comp);
            Expect("c10", RandState() == before && Camps.StatSpawned == spawned, "the daily step with the setting off changed the random state or made a camp");
            LivingWorldMod.Stored.banditCampFrequency = 1f;
            foreach (CompSettlementLife s in x.garrisons.Keys) s.garrison = 0f; // nothing with men to spare
            Camps.DailyStep(comp);
            Expect("c10", RandState() == before && Camps.StatSpawned == spawned, "the daily step with nothing eligible changed the random state or made a camp");
            // The scopes are salted by the world: the same day and ids roll differently under another seed text, the same under one (a save loads the same).
            WorldInfo info = Find.World.info;
            string seedText = info.seedString;
            before = RandState();
            try
            {
                float[] first = { Camps.Roll(3, 4, 1), Camps.Roll(5, 6, 2), Camps.Roll(7, 8, 3), Camps.Roll(9, 10, 4) };
                int saltA = Camps.Salted(0x4c570ba1);
                float[] again = { Camps.Roll(3, 4, 1), Camps.Roll(5, 6, 2), Camps.Roll(7, 8, 3), Camps.Roll(9, 10, 4) };
                info.seedString = seedText + "-other";
                float[] other = { Camps.Roll(3, 4, 1), Camps.Roll(5, 6, 2), Camps.Roll(7, 8, 3), Camps.Roll(9, 10, 4) };
                Expect("c10", first.SequenceEqual(again), "the same seed text rolled differently on the same tick");
                Expect("c10", !first.SequenceEqual(other) && Camps.Salted(0x4c570ba1) != saltA, "another world seed text gave the same rolls: the scopes are not salted by the world");
            }
            finally
            {
                info.seedString = seedText;
            }
            Expect("c10", RandState() == before, "the salted rolls changed the random state");
            // The reads draw nothing either: inspect, the Region rows, the relevance.
            WorldParty camp = Camp(x, x.cross, 100f);
            before = RandState();
            camp.GetInspectString();
            Camps.InspectLine(camp);
            OpenMatters.Build(Now);
            Camps.Relevant(camp);
            Camps.Place(camp.Tile);
            Expect("c10", RandState() == before, "reading a camp changed the random state");
        }

        // ---- Across the halfway save -----------------------------------------------------------------------------

        private static int saveTile = -1, savePirateTown = -1, saveH = -1, saveD = -1, saveFaction = -1, saveNpc = -1, saveCamp = -1, saveOrphan = -1, saveContext = -1;
        private static readonly Dictionary<string, string> saved = new Dictionary<string, string>();

        private static string Describe(WorldParty p) =>
            $"{p.campUntilTick}/{p.campEngagedTick}/{p.campSeenTick}/{p.campMsgTick}/{p.strength:F2}/{p.silver:F2}/{p.cargo[0]:F2}/{p.mission}/{p.phase}/{p.Tile.tileId}/{p.originId}/{p.lw_figureId}/{(p.tollPasses == null ? "none" : string.Join(",", p.tollPasses.Select(k => k.Key + ":" + k.Value)))}/{(p.tollPaid == null ? "none" : string.Join(",", p.tollPaid))}/{p.tollSilver:F2}/{p.tollCargo?[0] ?? 0f:F2}";

        private static int poolCalls;
        private static void CountPoolCall() => poolCalls++;

        private static void CheckIcons(WorldParty camp, WorldParty travelling, string when)
        {
            // Same kind and faction, so neither the def nor the faction tint can explain a difference.
            var band = new WorldParty { def = camp.def, kind = LWPartyDefOf.LW_WarBand };
            band.SetFaction(camp.Faction);
            var swords = PartyIcons.Icon(PartyIcons.SetFor(camp.Faction), PartyIcons.WarIconRole.WarBand); // the war band of these people
            var mask = PartyIconChecks.Expected("LivingWorld/World/Bandits");
            Expect("c7", mask != swords && PartyIconChecks.Matches(band, swords), $"{when}: ordinary war band needs the icon of its people");
            Expect("c7", PartyIconChecks.Matches(camp, mask), $"{when}: camp needs the bandit mask");
            Expect("c7", PartyIconChecks.Matches(travelling, mask), $"{when}: travelling bandits need the mask");

            // Equal requests return the same pooled material even if the party never caches it.
            // Count at the common pool entry point only during these synchronous reads.
            var probe = new Harmony(LivingWorldStartup.HarmonyId + ".c7");
            var pool = AccessTools.Method(typeof(MaterialPool), nameof(MaterialPool.MatFrom), new[] { typeof(MaterialRequest) });
            probe.Patch(pool, prefix: new HarmonyMethod(typeof(CampChecks), nameof(CountPoolCall)));
            try
            {
                poolCalls = 0;
                for (int i = 0; i < 3; i++)
                {
                    _ = band.Material;
                    _ = camp.Material;
                    _ = travelling.Material;
                }
                band.mission = Camps.ClearCamp;
                Expect("c7", PartyIconChecks.Matches(band, swords), $"{when}: clearing band lost the icon of its people");
                int warm = poolCalls;
                Expect("c7", warm == 0, $"{when}: warm reads made {warm} pool calls");

                poolCalls = 0;
                band.mission = Camps.Camp;
                Expect("c7", PartyIconChecks.Matches(band, mask), $"{when}: stale mission material");
                int changed = poolCalls;
                Expect("c7", changed == 1, $"{when}: texture change made {changed} pool calls, expected one");

                poolCalls = 0;
                Expect("c7", PartyIconChecks.Matches(band, mask), $"{when}: changed icon did not stick");
                Expect("c7", poolCalls == 0, $"{when}: reread made {poolCalls} pool calls");
                Log.Message($"{T}c7 {when} icons: war={swords.name} bandit={mask.name} pool warm={warm} change={changed} reread={poolCalls}");
            }
            finally { probe.UnpatchAll(probe.Id); }
        }

        private static void BeforeSave()
        {
            if (!ran) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            X x = null;
            try
            {
                x = map == null ? null : Fixture(comp, map, out _);
                if (x == null)
                {
                    problems.Add("c7: no fixture to save a camp for");
                    Log.Message($"{T}c7: FAIL (no fixture to save a camp for)");
                    return;
                }
                WorldParty camp = Camp(x, x.cross, 90f);
                camp.silver = 321f;
                camp.cargo[0] = 12f;
                camp.campEngagedTick = Now; // a fight open
                camp.tollPasses[987654321] = x.cross.tileId;
                camp.tollPaid = new List<int> { 987654321 }; // who paid keeps the pass over the load
                camp.tollSilver = 120f;
                camp.tollCargo = new float[camp.cargo.Length];
                camp.tollCargo[0] = 4f;
                var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, campPartyId = camp.ID, partyId = camp.ID, factionId = x.pirate.loadID, generatedPower = 75f };
                comp.contexts.Add(ctx);
                WorldParty orphan = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
                orphan.mission = Camps.Camp;
                orphan.strength = 50f;
                orphan.originId = -1; // its town is gone
                saveTile = x.cross.tileId;
                savePirateTown = x.pirateTown.Settlement.ID;
                saveH = x.h.Settlement.ID;
                saveD = x.d.Settlement.ID;
                saveFaction = x.pirate.loadID;
                saveNpc = x.npc.loadID;
                saveCamp = camp.ID;
                saveOrphan = orphan.ID;
                saveContext = ctx.id;
                comp.chronicle.Restore(x.chronicle); // the camp's first sighting is not part of the world the round trip compares
                CheckIcons(camp, orphan, "before save");
                saved["camp"] = Describe(camp);
                saved["orphan"] = Describe(orphan);
                saved["ever"] = $"{comp.campEver}/{comp.campClockStartTick}";
                // The saved camp is left standing for the load; the fixture's own clean-up is not run.
            }
            catch (Exception e)
            {
                problems.Add($"c7: the fixture threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}c7: the fixture threw {e}");
                saveCamp = -1;
            }
        }

        private static void AfterReload()
        {
            if (!ran) return;
            if (saveCamp < 0)
            {
                problems.Add("c7: nothing was saved before the reload");
                SkipNote($"{T}c7: SKIP (nothing was saved)");
                return;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            WorldParty camp = WorldParty.All.FirstOrDefault(p => p.ID == saveCamp), orphan = WorldParty.All.FirstOrDefault(p => p.ID == saveOrphan);
            X x = null;
            try
            {
                Expect("c7", camp != null && Describe(camp) == saved["camp"], $"the camp after the load: {(camp == null ? "missing" : Describe(camp))} / {saved["camp"]}");
                Expect("c7", orphan != null && Describe(orphan) == saved["orphan"], $"the camp without a town after the load: {(orphan == null ? "missing" : Describe(orphan))} / {saved["orphan"]}");
                if (camp != null && orphan != null) CheckIcons(camp, orphan, "after reload");
                Expect("c7", $"{comp.campEver}/{comp.campClockStartTick}" == saved["ever"], $"campEver and the clock: {comp.campEver}/{comp.campClockStartTick} / {saved["ever"]}");
                IncidentContext ctx = comp.contexts.FirstOrDefault(c => c.id == saveContext);
                Expect("c7", ctx != null && ctx.campPartyId == saveCamp && Mathf.Abs(ctx.generatedPower - 75f) < 0.01f, "the camp attack's context did not survive the load");
                Expect("c7", camp != null && camp.Camping && Camps.Live >= 1 && Camps.IsCamp(camp), $"Live after the load: {Camps.Live} (derived from the bands)");
                string file = Path.Combine(GenFilePaths.SavedGamesFolderPath, "LivingWorldAutotest.rws");
                if (File.Exists(file))
                {
                    string text = File.ReadAllText(file);
                    Expect("c7", !text.Contains("lw_camps") && text.Contains("campUntil") && (comp.campClockStartTick < 0 || text.Contains("lw_campClockStart")), "the save has a camp ledger or lacks the camp fields");
                }
                else SkipNote($"{T}c7: SKIP (the save file {file} is not where the harness writes it; the ledger check is not made)");
                if (camp == null) return;
                // The fight's marker: kept while its context stands, timed out once it does not.
                int engaged = camp.campEngagedTick;
                int timeouts = Camps.StatEngagedTimeouts;
                camp.campUntilTick = Now + 5 * GenDate.TicksPerDay;
                Camps.Step(camp, Now + 5000);
                Expect("c7", camp.campEngagedTick == engaged && Camps.StatEngagedTimeouts == timeouts, "the fight's marker was dropped while its context stood");
                comp.contexts.Remove(ctx);
                Camps.Step(camp, engaged + x_timeout() + 1);
                Expect("c7", camp.campEngagedTick < 0 && Camps.StatEngagedTimeouts == timeouts + 1, "the fight's marker was not timed out without a context");
                // An ambush after the reload: the live count is read from the parties, so the hook is not asleep.
                x = Fixture(comp, Neighbourhood.Home, out string why, new PlanetTile(saveTile, Neighbourhood.Home.Tile.Layer));
                if (x == null)
                {
                    SkipNote($"{T}c7: SKIP (ambush after the reload: {why})");
                    return;
                }
                WorldParty m = Merchants(x);
                Expect("c7", m.PathAheadHas(x.cross), "the merchants' path does not cross the saved camp's tile");
                int ambushed = Camps.StatAmbushed;
                Camps.TestRoll = 0f;
                Drive(m);
                Expect("c7", Camps.StatAmbushed == ambushed + 1 && m.Destroyed, $"after the reload ambushed {ambushed} -> {Camps.StatAmbushed}, destroyed {m.Destroyed}");
                // The band without a town ends its dwell and is removed, with no error.
                if (orphan != null && !orphan.Destroyed)
                {
                    orphan.campUntilTick = Now;
                    Camps.Step(orphan, Now);
                    Expect("c7", orphan.Destroyed || !orphan.Camping, "the band without a town stayed camped past its dwell");
                }
            }
            catch (Exception e)
            {
                problems.Add($"c7: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}c7: threw {e}");
            }
            finally
            {
                foreach (WorldParty p in WorldParty.All.ToArray())
                    if ((Camps.IsCamp(p) || Camps.IsClearing(p)) && !p.Destroyed) p.Destroy();
                Camps.TestRoll = null;
                comp.contexts.RemoveAll(c => c.id == saveContext);
                if (x != null) Clean(x);
                cases++;
            }
        }

        private static int x_timeout() => Tuning.T.siegeEngagedTimeoutTicks;

        // ---- The last check: removal -----------------------------------------------------------------------------

        private static IEnumerable<string> Finish()
        {
            if (!ran) return problems;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            int before = problems.Count;
            X x = null;
            try
            {
                x = map == null ? null : Fixture(comp, map, out _);
                if (x == null)
                {
                    problems.Add("c11: no fixture for the removal case");
                    Log.Message($"{T}c11: FAIL (no fixture for the removal case)");
                }
                else
                {
                    WorldParty camp = Camp(x, x.cross, 100f);
                    camp.campEngagedTick = Now; // mid-fight
                    var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, campPartyId = camp.ID, partyId = camp.ID, factionId = x.pirate.loadID, generatedPower = 50f };
                    comp.contexts.Add(ctx);
                    WorldParty marching = WorldParty.Launch(LWPartyDefOf.LW_WarBand, x.pirate, x.pirateTown.Settlement, null, x.cross);
                    marching.mission = Camps.Camp;
                    Expect("c11", Camps.Live >= 1 && Camps.Enabled, "no live camp before the removal");
                    LivingWorldMod.PrepareForRemoval();
                    Expect("c11", WorldParty.All.Count == 0 && camp.Destroyed && marching.Destroyed, $"parties left after the preparation: {WorldParty.All.Count}");
                    Expect("c11", Camps.Live == 0 && !Camps.Enabled, $"Live {Camps.Live}, enabled {Camps.Enabled} in a prepared world");
                    Expect("c11", !Find.LetterStack.LettersListForReading.Any(l => l.GetType().Assembly == typeof(LivingWorldMod).Assembly), "a letter of the mod is left");
                    Expect("c11", OpenMatters.Build(Now).Count == 0, "the Region page lists matters of a prepared world");
                    comp.contexts.Remove(ctx);
                    comp.preparedForRemoval = false;
                }
            }
            catch (Exception e)
            {
                problems.Add($"c11: threw {e.GetType().Name}: {e.Message}");
                Log.Message($"{T}c11: threw {e}");
            }
            finally
            {
                comp.preparedForRemoval = false;
                cases++;
            }
            Log.Message($"{T}cases={cases}/{Expected}, parts or cases not run: {skipNotes.Count}{(skipNotes.Count == 0 ? "" : " [" + string.Join(" | ", skipNotes) + "]")}");
            if (cases != Expected) problems.Add($"bandits cases={cases}/{Expected}");
            return problems;
        }

        /// <summary>
        /// Plan agencyremoval (tools/removal-check.sh): a camp stands with a fight open (its context is saved with the world) when the run's saves are made, so the saves the removal probe loads without
        /// the mod carry the camp's fight record; the preparation (and, for the unprepared saves, the run's own removal of every party) takes the band itself.
        /// </summary>
        private static void RemovalFixture()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            X x = map == null ? null : Fixture(comp, map, out _);
            if (x == null)
            {
                Log.Message($"{T}removal: SKIP (no fixture for a camp with a fight open)");
                return;
            }
            WorldParty camp = Camp(x, x.cross, 100f);
            camp.campEngagedTick = Now;
            // createdTicks is set: a context with none is older than a day to the daily prune and would be dropped before the run's saves are made.
            var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, campPartyId = camp.ID, partyId = camp.ID, factionId = x.pirate.loadID, generatedPower = 50f, createdTicks = Now };
            comp.contexts.Add(ctx);
            comp.chronicle.Restore(x.chronicle);
            Log.Message($"{T}removal: a camp with a fight open stands on tile {x.cross.tileId} for the saves");
        }

        // ---- The tuning acceptance run ---------------------------------------------------------------------------

        private static int accFirstNear = -1, accPityAtFirst = -1, accMaxNear, accMaxWorld, accMaxMsgDay, accMsgs30, accSamples, accLastMsgs, accLastDay = -1, accMsgToday, accStartDay = -1;

        private static void RegisterAcceptance()
        {
            AutoTest.OnBegin.Add(() =>
            {
                // The headless colony is killed by raids within 20 days: for this run it is kept alive, so a colony stands for the whole of the 30 days.
                var harmony = new Harmony("urekd.livingworld.camps.accept");
                MethodInfo kill = AccessTools.Method(typeof(Pawn), nameof(Pawn.Kill));
                harmony.Patch(kill, prefix: new HarmonyMethod(typeof(CampChecks), nameof(KeepColonistAlive)));
                accStartDay = GenDate.DaysPassed;
            });
            AutoTest.DailyMetrics.Add(SampleAcceptance);
            AutoTest.Checks.Add(FinishAcceptance);
        }

        private static bool KeepColonistAlive(Pawn __instance) => !(__instance.Faction == Faction.OfPlayer && __instance.RaceProps.Humanlike);

        private static string SampleAcceptance()
        {
            if (SimClock.InHistory) return "camps acceptance: history";
            int day = GenDate.DaysPassed;
            accSamples++;
            int near = Camps.CountNear(), world = Camps.CountBands();
            accMaxNear = Math.Max(accMaxNear, near);
            accMaxWorld = Math.Max(accMaxWorld, world);
            if (accFirstNear < 0 && Camps.Live > 0 && Camps.Camped().Any(c => Camps.NearColony(c.Tile)))
            {
                accFirstNear = day - accStartDay;
                accPityAtFirst = Camps.StatPity;
            }
            if (day != accLastDay)
            {
                accLastDay = day;
                accMsgToday = 0;
            }
            accMsgToday += Camps.StatMessages - accLastMsgs;
            accLastMsgs = Camps.StatMessages;
            accMaxMsgDay = Math.Max(accMaxMsgDay, accMsgToday);
            accMsgs30 = Camps.StatMessages;
            return $"camps acceptance: day {day - accStartDay} first-near={accFirstNear} pity={Camps.StatPity} spawned={Camps.StatSpawned} max-near={accMaxNear} max-world={accMaxWorld} msgs={Camps.StatMessages}";
        }

        private static IEnumerable<string> FinishAcceptance()
        {
            var bad = new List<string>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            string seed = Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") ?? "default";
            Map home = Neighbourhood.Home;
            int pirateTowns = home == null ? 0 : comp.factionStates.Where(fs => fs.faction != null && Camps.Eligible(fs.faction)).Sum(fs => TownsOf(fs, home.Tile.Layer).Count(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, home.Tile) <= Tuning.T.banditNearRadius));
            Log.Message($"[LivingWorld:camps] acceptance seed={seed}: pirate towns within {Tuning.T.banditNearRadius:F0} tiles of the colony={pirateTowns}, first near camp day={accFirstNear}, pity at first={accPityAtFirst}, spawned={Camps.StatSpawned}, pity camps={Camps.StatPity}, "
                + $"max near={accMaxNear}, max world={accMaxWorld}, most camp messages in a day={accMaxMsgDay}, camp messages={Camps.StatMessages}, ambushed={Camps.StatAmbushed}, robbed={Camps.StatRobbed} (travellers {Camps.StatRobbedVisitors}), robbery messages={Camps.StatRobberyMessages}, escaped={Camps.StatEscaped}, "
                + $"cleared by towns={Camps.StatClearedByNpc}, camps on traffic={Camps.StatTrafficPicks}/{Camps.StatSpawned}, purses={Camps.StatPursed}, traffic={LivingWorldMod.Settings.worldTraffic} visitors={LivingWorldMod.Settings.npcVisitors}, samples={accSamples}");
            Log.Message($"[LivingWorld:camps] acceptance seed={seed}: robbery target (at least 1 in the run): {(Camps.StatRobbed >= 1 ? "met" : "MISSED")} ({Camps.StatRobbed})");
            if (pirateTowns > 0 && Camps.StatRobbed < 1) bad.Add($"acceptance seed {seed}: no robbery in the run (wanted 1 or more)");
            if (pirateTowns == 0)
            {
                Log.Message($"[LivingWorld:camps] acceptance seed={seed}: SKIP (no pirate town within {Tuning.T.banditNearRadius:F0} tiles of the colony: this seed cannot show a camp near it; the thin-seed case is not claimed)");
            }
            else if (accFirstNear < 0 || accFirstNear > 20) bad.Add($"acceptance seed {seed}: the first camp near the colony came on day {accFirstNear} (wanted 20 or earlier)");
            if (accMaxNear > Tuning.T.banditMaxCamps) bad.Add($"acceptance seed {seed}: {accMaxNear} camps near the colony at once (cap {Tuning.T.banditMaxCamps})");
            if (accMaxWorld > Tuning.T.banditMaxWorld) bad.Add($"acceptance seed {seed}: {accMaxWorld} camp bands in the world at once (cap {Tuning.T.banditMaxWorld})");
            if (accMaxMsgDay > 1) bad.Add($"acceptance seed {seed}: {accMaxMsgDay} camp messages in a day");
            // The messages that say a camp was seen are bounded per 30 days; the told robberies (a message each, from the same daily cap) are counted apart and bounded by the day.
            if (accMsgs30 - Camps.StatRobberyMessages > 4) bad.Add($"acceptance seed {seed}: {accMsgs30 - Camps.StatRobberyMessages} messages that a camp was seen in 30 days (wanted 4 or fewer)");
            return bad;
        }
    }
}
