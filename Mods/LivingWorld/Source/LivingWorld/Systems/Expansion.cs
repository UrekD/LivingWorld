using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Crowded, prosperous settlements send settlers to found new ones (ruins are resettled first).</summary>
    public static class Expansion
    {
        /// <summary>Settlements founded through <see cref="Settle"/>, and arrivals it turned away (border rule, occupied
        /// tile, invalid site).</summary>
        public static int StatSettled, StatSettleRejected;

        /// <summary>A new world: the counters start over (same boundary as <see cref="Territory.Reset"/>).</summary>
        public static void ResetStatics() => StatSettled = StatSettleRejected = 0;

        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            // Frontier off-resolution comes before the expansion gate: an off world must drop its rows even
            // while expansion is off, or re-enabling frontier would revive a pre-OFF report. A never-enabled
            // world has a null list and stays outside the frontier code.
            bool expand = LivingWorldMod.Settings.allowExpansion;
            if (comp.lw_frontierExpeditions != null) Frontier.StepColumns(comp, expand);
            if (!expand) return;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f?.def == null || f.defeated || comp.FactionById(fs.factionId) != f || fs.settlements.Count == 0 || fs.treasury < 600f || Tributaries.IsClient(f)) continue;
                float exp = fs.TraitFactor(t => t.expansion);
                // Room to grow relative to the world's typical faction size.
                if (fs.settlements.Count >= Cap(comp, fs) || PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, f) > 0) continue;
                SplitDisposition policy = Tuning.Inert ? SplitDisposition.None : fs.splitDisposition;
                float factor = policy switch
                {
                    SplitDisposition.Homebound => 0.60f,
                    SplitDisposition.Expansionist => 1.65f,
                    SplitDisposition.Migrants => 0.90f,
                    _ => 1f
                };
                // The ordinary 2% roll: unchanged (one draw per faction, same expression).
                if (Rand.Chance(0.02f * pace * exp * (fs.goal == RulerGoalKind.Expand ? 2f : 1f) * factor))
                {
                    CompSettlementLife origin = Sender(fs, policy);
                    if (origin == null || !TryFindAutonomousSite(fs, origin.Settlement.Tile, out PlanetTile site)) continue;
                    float people = Mathf.Max(Tuning.T.minPopulation, origin.population * 0.12f);
                    bool travel = PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Settlers);
                    if (travel)
                    {
                        WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Settlers, f, origin.Settlement, null, site);
                        if (!p.Spawned || p.Destroyed) continue;
                        p.population = people;
                        p.strength = people;
                    }
                    else if (Settle(comp, f, origin.Settlement, site, people) == null) continue;
                    origin.population -= people;
                    fs.treasury -= 500f;
                    if (Testing.BalanceCounters.On) Testing.BalanceCounters.Silver("founding", -500f);
                }
            }
            // Frontier expeditions: the feature's own ordered pass (loadID order, fresh eligibility checks),
            // after the ordinary loop — a failed ordinary roll or search never skips a faction's frontier attempt.
            // Off -> never reached, zero draws.
            if (Frontier.Enabled) Frontier.DailyPass(comp, pace);
        }

        /// <summary>How many towns a faction may found up to: the world's starting faction size, scaled by its temperament.</summary>
        public static float Cap(LivingWorldComponent comp, FactionState fs) =>
            Mathf.Max(4f, comp.initialAvgSettlements * (0.7f + 0.4f * fs.TraitFactor(t => t.expansion)));

        /// <summary>Anti-snowball: the unrest a town's target gains while its faction holds more towns than <see cref="Cap"/> (<c>overstretchUnrest</c> x towns over the cap, as a share of the cap).</summary>
        internal static float Overstretch(FactionState fs)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (Tuning.Inert || fs == null || comp == null || Tuning.T.overstretchUnrest <= 0f) return 0f;
            float cap = Cap(comp, fs);
            return fs.settlements.Count <= cap ? 0f : Tuning.T.overstretchUnrest * (fs.settlements.Count - cap) / cap;
        }

        /// <summary>Neighbour steps the site search floods: a tile 11 tiles away is at most about 13 steps on the hex grid, more where tiles are small.</summary>
        private const int SiteSearchSteps = 16;

        private static readonly List<PlanetTile> candidates = new List<PlanetTile>();

        private static bool OnSurface(PlanetTile t) =>
            Find.WorldGrid?.Surface is { IsRootSurface: true } surface && Territory.LayerOf(t) == surface;

        internal static CompSettlementLife Sender(FactionState fs, SplitDisposition policy)
        {
            bool outward = policy == SplitDisposition.Migrants && OnSurface(fs.splitOriginTile);
            CompSettlementLife best = null;
            float farthest = -1f;
            foreach (CompSettlementLife s in fs.settlements)
            {
                if (Sickness.Shut(s) || !Rebellion.OwnedTown(s, fs.faction)) continue;
                if (!(s.population > s.populationCapacity * 0.45f && s.prosperity > 0.38f && s.famineDays == 0)) continue;
                if (!outward)
                {
                    if (best == null || s.population > best.population) best = s;
                    continue;
                }
                if (!OnSurface(s.Settlement.Tile)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(fs.splitOriginTile, s.Settlement.Tile);
                if (best == null || d > farthest || d == farthest && (s.population > best.population ||
                    s.population == best.population && s.Settlement.ID < best.Settlement.ID))
                {
                    best = s;
                    farthest = d;
                }
            }
            return best;
        }

        /// <summary>Autonomous settlers only. Rank by geometry first so border and occupancy checks stop at the first legal site.</summary>
        internal static bool TryFindAutonomousSite(FactionState fs, PlanetTile near, out PlanetTile site)
        {
            SplitDisposition policy = fs.splitDisposition;
            if (Tuning.Inert || policy == SplitDisposition.None) return TryFindSite(fs.faction, near, out site);
            site = PlanetTile.Invalid;
            if (!OnSurface(near)) return false;
            var grid = Find.WorldGrid;
            var (steps, min, max) = policy switch
            {
                SplitDisposition.Homebound => (16, 3, 7),
                SplitDisposition.Expansionist => (24, 8, 16),
                _ => (20, 4, 12)
            };
            PlanetTile anchor = OnSurface(fs.splitOriginTile) ? fs.splitOriginTile : near;
            float outward = policy == SplitDisposition.Migrants ? grid.ApproxDistanceInTiles(anchor, near) + 4f : 0f;
            var ruins = new Dictionary<int, DestroyedSettlement>();
            foreach (var ruin in Find.WorldObjects.DestroyedSettlements)
                if (!ruin.HasMap && Territory.LayerOf(ruin.Tile) == grid.Surface) ruins[ruin.Tile.tileId] = ruin;

            Territory.PassableWithin(near, steps, candidates);
            // False (ruin) sorts first. Surface ID is the final tie-break, regardless of flood order.
            // Only scout the best prospects. A crowded frontier can exhaust the
            // shortlist without charging the sender or searching the whole band.
            const int limit = 64;
            var ranked = new List<(bool vacant, float rank, int id)>(limit);
            foreach (PlanetTile t in candidates)
            {
                float distance = grid.ApproxDistanceInTiles(near, t);
                if (distance < min || distance > max) continue;
                float rank = -distance;
                if (policy != SplitDisposition.Expansionist)
                {
                    float fromBirth = anchor == near ? distance : grid.ApproxDistanceInTiles(anchor, t);
                    if (policy == SplitDisposition.Homebound)
                    {
                        if (fromBirth > 8f) continue;
                        rank = fromBirth;
                    }
                    else
                    {
                        if (fromBirth < outward) continue;
                        rank = -fromBirth;
                    }
                }
                var candidate = (!ruins.ContainsKey(t.tileId), rank, t.tileId);
                if (ranked.Count == limit)
                {
                    if (candidate.CompareTo(ranked[^1]) >= 0) continue;
                    ranked.RemoveAt(limit - 1);
                }
                // The flood visits each surface tile once, so the complete key is unique.
                ranked.Insert(~ranked.BinarySearch(candidate), candidate);
            }
            foreach (var (vacant, _, id) in ranked)
            {
                var t = new PlanetTile(id, grid.Surface);
                // Foreign ownership can rule out a whole band. Avoid the vanilla
                // world-object and adjacency scans for each refused tile.
                if (!Territory.CanFound(fs.faction, t)) continue;
                if (vacant)
                {
                    if (Find.WorldObjects.AnyWorldObjectAt(t) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
                        || !TileFinder.IsValidTileForNewSettlement(t)) continue;
                }
                else if (OccupiedByOther(t, ruins[id]) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
                    || !Find.WorldReachability.CanReach(near, t)) continue;
                site = t;
                return true;
            }
            return false;
        }

        /// <summary>A site for a new settlement of the faction near a tile (with borders on: free or its own land, never a colony's reach).</summary>
        public static bool TryFindSite(Faction faction, PlanetTile near, out PlanetTile site)
        {
            // Ruins nearby are the first choice.
            foreach (DestroyedSettlement ruin in Find.WorldObjects.DestroyedSettlements)
            {
                if (ruin.HasMap || ruin.Tile.Layer != near.Layer) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(near, ruin.Tile);
                if (d >= 3f && d <= 12f && Find.WorldReachability.CanReach(near, ruin.Tile) && Territory.CanFound(faction, ruin.Tile)
                    && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(ruin.Tile) && !OccupiedByOther(ruin.Tile, ruin))
                {
                    site = ruin.Tile;
                    return true;
                }
            }
            // Tiles 4 to 11 tiles away, reached over land. Not vanilla's FastTileFinder: its parallel job keeps whichever 50 matches its
            // threads write first, so the same seed would found towns elsewhere each run (and its result list is vanilla's cache).
            Territory.PassableWithin(near, SiteSearchSteps, candidates);
            candidates.RemoveAll(t => { float d = Find.WorldGrid.ApproxDistanceInTiles(near, t); return d < 4f || d > 11f; });
            candidates.Shuffle();
            foreach (PlanetTile t in candidates)
                if (TileFinder.IsValidTileForNewSettlement(t) && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t) && !Find.WorldObjects.AnyWorldObjectAt(t) && Territory.CanFound(faction, t))
                {
                    site = t;
                    return true;
                }
            site = PlanetTile.Invalid;
            return false;
        }

        /// <summary>
        /// Does a map parent other than <paramref name="except"/> sit on the tile (another mod's outpost or camp on a ruin)? World parties and caravans are not
        /// map parents. <paramref name="ignoreSettlements"/>: a settlement is not counted (the caller already handles one).
        /// </summary>
        public static bool OccupiedByOther(PlanetTile tile, WorldObject except, bool ignoreSettlements = false)
        {
            foreach (WorldObject o in Find.WorldObjects.ObjectsAt(tile))
                if (o is MapParent && o != except && !o.Destroyed && !(ignoreSettlements && o is Settlement)) return true;
            return false;
        }

        public static Settlement Settle(LivingWorldComponent comp, Faction f, Settlement origin, PlanetTile site, float people) =>
            Settle(comp, f, origin, site, people, null);

        // A captured town can still be named in the history, but cannot supply faith or culture.
        internal static Settlement Settle(LivingWorldComponent comp, Faction f, Settlement origin, PlanetTile site, float people, string originName) =>
            Settle(comp, f, origin, site, people, originName, false);

        // partyOnSite: an arriving settler party stands on the site; its presence must not block its own founding
        // (Frontier.TileValidForFounding). Callers without a party on the site keep the vanilla check.
        internal static Settlement Settle(LivingWorldComponent comp, Faction f, Settlement origin, PlanetTile site, float people, string originName, bool partyOnSite, bool frontier = false)
        {
            // Land can change hands while settlers walk: check again on arrival, before the ruin is touched.
            if (!site.Valid || !Territory.CanFound(f, site) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(site))
            {
                StatSettleRejected++;
                return null;
            }
            DestroyedSettlement ruin = Find.WorldObjects.DestroyedSettlementAt(site);
            // Something else holds the tile (an outpost on the ruin): settling would stack two map parents. A settlement is left to the check below.
            if (OccupiedByOther(site, ruin != null && !ruin.HasMap ? ruin : null, ignoreSettlements: true))
            {
                StatSettleRejected++;
                return null;
            }
            if (ruin != null && !ruin.HasMap) ruin.Destroy();
            if (ruin == null && !(partyOnSite ? Frontier.TileValidForFounding(site) : TileFinder.IsValidTileForNewSettlement(site)))
            {
                StatSettleRejected++;
                return null;
            }
            Settlement s = SettlementOps.Found(f, site, people);
            StatSettled++;
            if (!SimClock.InHistory) Testing.FrontierYears.Current?.Founded(s, frontier);
            Faiths.Notify_Founded(s.GetComponent<CompSettlementLife>(), origin?.GetComponent<CompSettlementLife>());
            Peoples.Notify_Founded(s.GetComponent<CompSettlementLife>(), origin?.GetComponent<CompSettlementLife>());
            Rulers.Notify_Founded(comp, f);
            ChronicleEventDef def = ruin != null ? LWChronicleDefOf.LW_RuinResettled : LWChronicleDefOf.LW_SettlementFounded;
            string story = def.text.Formatted(f.Name.Named("FACTION"), s.Label.Named("SETTLEMENT"), (origin?.Label ?? originName ?? "?").Named("ORIGIN")).Resolve();
            if (frontier) story = "LW_FrontierNews".Translate().Resolve() + ". " + story;
            comp.chronicle.Record(def, story, f, wo: s);
            return s;
        }
    }

    /// <summary>
    /// The settler worker ("LW_Settlers"), also the two frontier missions: a scout evaluates the site it was sent
    /// to and turns back; a column settles where the scout's report passed. Ordinary settlers: found and join, or turn
    /// back and the people come home.
    /// </summary>
    public class PartyWorker_Settlers : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p)
        {
            if (p.mission == Frontier.ScoutMission) return Frontier.OnScoutArrived(p);
            if (p.mission == Frontier.ColumnMission && Frontier.LostOnArrival(p)) return true;
            if (p.Faction == null || p.Faction.defeated) return true;
            if (p.mission == Frontier.ColumnMission && !Frontier.OnColumnArrival(p)) return false; // off, corrupt or unverified: turned back, no founding
            Settlement s = Expansion.Settle(LivingWorldComponent.Instance, p.Faction, p.OwnedOrigin, p.Tile, p.population, p.originName ?? p.Origin?.Label, true, p.mission == Frontier.ColumnMission);
            if (s != null)
            {
                if (p.mission == Frontier.ColumnMission) Frontier.OnColumnSettled(p);
                return true;
            }
            p.TurnBack(); // the site was taken: go home
            return false;
        }

        public override void ArrivedHome(WorldParty p)
        {
            CompSettlementLife life = p.OwnedOrigin?.GetComponent<CompSettlementLife>();
            if (life != null && life.initialized) life.population += p.population;
            if (p.mission == Frontier.ScoutMission || p.mission == Frontier.ColumnMission) Frontier.OnPartyHome(p);
        }

        public override void DestinationLost(WorldParty p) => p.TurnBack();
    }
}
