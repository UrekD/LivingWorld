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
        /// <summary>Settlements founded through <see cref="Settle"/>, and arrivals turned away by the border rule or an occupied tile (history logs).</summary>
        public static int StatSettled, StatSettleRejected;

        /// <summary>A new world: the counters start over (same boundary as <see cref="Territory.Reset"/>).</summary>
        public static void ResetStatics() => StatSettled = StatSettleRejected = 0;

        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!LivingWorldMod.Settings.allowExpansion) return;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || fs.settlements.Count == 0 || fs.treasury < 600f || Tributaries.IsClient(f)) continue;
                float exp = fs.TraitFactor(t => t.expansion);
                // Room to grow relative to the world's typical faction size.
                if (fs.settlements.Count >= Cap(comp, fs) || PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, f) > 0) continue;
                if (!Rand.Chance(0.02f * pace * exp * (fs.goal == RulerGoalKind.Expand ? 2f : 1f))) continue;
                CompSettlementLife origin = null;
                foreach (CompSettlementLife s in fs.settlements)
                    if (s.population > s.populationCapacity * 0.45f && s.prosperity > 0.38f && s.famineDays == 0 && (origin == null || s.population > origin.population)) origin = s;
                if (origin == null || !TryFindSite(f, origin.Settlement.Tile, out PlanetTile site)) continue;
                float people = Mathf.Max(Tuning.T.minPopulation, origin.population * 0.12f);
                bool travel = PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Settlers);
                origin.population -= people;
                fs.treasury -= 500f;
                if (travel)
                {
                    WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Settlers, f, origin.Settlement, null, site);
                    p.population = people;
                    p.strength = people;
                }
                else Settle(comp, f, origin.Settlement, site, people);
            }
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

        /// <summary>A site for a new settlement of the faction near a tile (with borders on: free or its own land, never a colony's reach).</summary>
        public static bool TryFindSite(Faction faction, PlanetTile near, out PlanetTile site)
        {
            // Ruins nearby are the first choice.
            foreach (DestroyedSettlement ruin in Find.WorldObjects.DestroyedSettlements)
            {
                if (ruin.HasMap || ruin.Tile.Layer != near.Layer) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(near, ruin.Tile);
                if (d >= 3f && d <= 12f && Find.WorldReachability.CanReach(near, ruin.Tile) && Territory.CanFound(faction, ruin.Tile) && !OccupiedByOther(ruin.Tile, ruin))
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

        public static Settlement Settle(LivingWorldComponent comp, Faction f, Settlement origin, PlanetTile site, float people)
        {
            // Land can change hands while settlers walk: check again on arrival, before the ruin is touched.
            if (!Territory.CanFound(f, site))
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
            if (Find.WorldObjects.AnySettlementBaseAtOrAdjacent(site) || (!TileFinder.IsValidTileForNewSettlement(site) && ruin == null)) return null;
            Settlement s = SettlementOps.Found(f, site, people);
            StatSettled++;
            Faiths.Notify_Founded(s.GetComponent<CompSettlementLife>(), origin?.GetComponent<CompSettlementLife>());
            Peoples.Notify_Founded(s.GetComponent<CompSettlementLife>(), origin?.GetComponent<CompSettlementLife>());
            Rulers.Notify_Founded(comp, f);
            ChronicleEventDef def = ruin != null ? LWChronicleDefOf.LW_RuinResettled : LWChronicleDefOf.LW_SettlementFounded;
            comp.chronicle.Record(def, def.text.Formatted(f.Name.Named("FACTION"), s.Label.Named("SETTLEMENT"), (origin?.Label ?? "?").Named("ORIGIN")).Resolve(), f, wo: s);
            return s;
        }
    }

    public class PartyWorker_Settlers : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p)
        {
            if (p.Faction == null || p.Faction.defeated) return true;
            Settlement s = Expansion.Settle(LivingWorldComponent.Instance, p.Faction, p.Origin, p.Tile, p.population);
            if (s != null) return true;
            p.TurnBack(); // the site was taken: go home
            return false;
        }

        public override void ArrivedHome(WorldParty p)
        {
            CompSettlementLife life = p.Origin?.GetComponent<CompSettlementLife>();
            if (life != null && life.initialized) life.population += p.population;
        }

        public override void DestinationLost(WorldParty p) => p.TurnBack();
    }
}
