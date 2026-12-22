using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>What the crew working a road job is doing right now; the vocabulary of the LW_Traces_RoadCrew_* keys.</summary>
    internal enum RoadCrewPhase : byte { None = 0, Rest, Travel, Work, Wait }

    /// <summary>The live state of one link, from the claims eligible right now with the same eligibility as RoadSupport; a
    /// link this mod never recorded does not wear, a caravan-laid link is held up by construction.</summary>
    internal enum UpkeepCategory : byte
    {
        /// <summary>No ledger entry for this link: a world road, so it does not wear and nobody claims it.</summary>
        World = 0,
        /// <summary>A recorded link no eligible route claims and nothing is wearing it down.</summary>
        Unclaimed = 1,
        Claimed = 2,
        Shared = 3,
        Mixed = 4,
        /// <summary>Something is wearing this down and no eligible route holds it up (a route gone quiet or abandoned).</summary>
        Decaying = 5,
        /// <summary>The recorded order names a different road than the one standing here now; its claims are stale with it.</summary>
        Replaced = 6,
        /// <summary>A player caravan laid this link: construction holds it up and it does not wear.</summary>
        Player = 7,
    }

    /// <summary>The upkeep facts of one selected road stretch, read fresh from live state on every read: no cache, timer,
    /// RNG, mutation, path search or layer refresh; nothing here is saved.</summary>
    internal readonly record struct RoadUpkeep(RoadDef def, bool playerBuilt, UpkeepCategory category, int crewPhase, string contractA, string contractB);

    public partial class WITab_LocalTraces
    {
        /// <summary>The upkeep facts of the link between two surface tiles, null when they share no unique reciprocal road
        /// link; every fact is derived from live state, and the read is pure: no writes, RNG, path search or cache.</summary>
        internal static RoadUpkeep? ReadUpkeep(LivingWorldComponent comp, int tileA, int tileB)
        {
            if (comp == null || !Roads.Active || comp.roadState == null || tileA == tileB) return null;
            PlanetLayer surface = Roads.Surface();
            if (surface == null || (uint)tileA >= (uint)surface.TilesCount || (uint)tileB >= (uint)surface.TilesCount
                || !surface.IsNeighbor(tileA, tileB)) return null;
            if (surface.Tiles[tileA] is not SurfaceTile a || a.PrimaryBiome == null || a.Roads == null) return null;
            if (surface.Tiles[tileB] is not SurfaceTile b || b.PrimaryBiome == null || b.Roads == null) return null;
            RoadDef def = UniqueRoad(a.Roads, surface, tileB);
            if (def == null || UniqueRoad(b.Roads, surface, tileA) != def) return null;

            RoadState ledger = comp.roadState;
            long key = Roads.EdgeKey(tileA, tileB);
            RoadEdge edge = ledger.Edge(key);
            // A recorded order whose written road is not the one standing here now is not about this stretch, and the
            // mismatch itself is reported as the category, never an invented actor.
            bool replaced = edge != null && edge.WrittenDef != null && edge.WrittenDef != def;
            bool unresolved = edge != null && edge.WrittenDef == null;
            if (replaced || unresolved) edge = null;

            // The maintainer category: the claims eligible right now, with the same eligibility as RoadSupport. One
            // exclusive builder reads claimed; several distinct builders read shared; a declining claim reads mixed.
            UpkeepCategory category;
            if (replaced) category = UpkeepCategory.Replaced;
            else if (unresolved) category = UpkeepCategory.Unclaimed; // the record is unreadable, not a maintainer fact
            else if (edge == null) category = UpkeepCategory.World;
            else
            {
                // Two locals instead of a sorted set — "shared" needs only more than one distinct builder; later ids change nothing.
                int firstBuilder = int.MinValue, secondBuilder = int.MinValue;
                bool declining = false;
                if (edge.claims != null)
                {
                    foreach (int id in edge.claims)
                    {
                        RoadRoute route = ledger.Route(id);
                        if (route == null || route.claimed == null || !route.claimed.Contains(edge.key)) continue;
                        if (route.Building || (route.state == RouteState.Finished && !route.decaying))
                        {
                            if (firstBuilder == int.MinValue) firstBuilder = route.builderId;
                            else if (route.builderId != firstBuilder && secondBuilder == int.MinValue) secondBuilder = route.builderId;
                        }
                        else if (route.decaying || route.state == RouteState.Abandoned) declining = true;
                    }
                }

                if (secondBuilder != int.MinValue) category = declining ? UpkeepCategory.Mixed : UpkeepCategory.Shared;
                else if (firstBuilder != int.MinValue) category = declining ? UpkeepCategory.Mixed : UpkeepCategory.Claimed;
                else if (edge.player) category = UpkeepCategory.Player; // held up by construction: never degraded
                else category = declining ? UpkeepCategory.Decaying : UpkeepCategory.Unclaimed;
            }

            // The crew's activity on this exact segment, from the caravan job's current index; only a live, spawned,
            // player-controlled caravan counts, and satisfied work reads none.
            int crewPhase = (int)RoadCrewPhase.None;
            if (Find.WorldObjects?.Caravans != null)
            {
                foreach (Caravan caravan in Find.WorldObjects.Caravans)
                {
                    CompRoadBuilder comp2 = caravan?.GetComponent<CompRoadBuilder>();
                    if (comp2 == null || !comp2.HasJob || caravan.Destroyed || !caravan.Spawned || !caravan.IsPlayerControlled) continue;
                    IReadOnlyList<int> tiles = comp2.JobTiles;
                    int index = comp2.JobIndex;
                    if (tiles == null || index < 0 || index + 1 >= tiles.Count) continue;
                    if (!((tiles[index] == tileA && tiles[index + 1] == tileB) || (tiles[index] == tileB && tiles[index + 1] == tileA))) continue;
                    crewPhase = CrewPhaseOn(comp2, caravan, surface, tiles, index);
                    if (crewPhase != (int)RoadCrewPhase.None) break;
                }
            }

            // The endpoints named by a contract that actually names this link; withdrawn, void and declined contracts
            // never read as a recorded relationship.
            string endsA = null, endsB = null;
            int endsTick = int.MinValue;
            foreach (RoadContract contract in ledger.contracts)
            {
                if (contract == null || contract.edges == null || !contract.edges.Contains(key)) continue;
                if (contract.Open)
                {
                    endsA = contract.payerTownName;
                    endsB = contract.otherTownName;
                    break; // normalisation keeps at most one open; the first named one stands
                }
                if (contract.phase is RoadContractPhase.Done or RoadContractPhase.Lapsed && contract.endedTick > endsTick)
                {
                    endsA = contract.payerTownName;
                    endsB = contract.otherTownName;
                    endsTick = contract.endedTick;
                }
            }

            return new RoadUpkeep(def, edge != null && edge.player, category, crewPhase, endsA, endsB);
        }

        /// <summary>True when the upkeep carries a fact the link line itself does not: a shared, mixed, worn, rewritten or
        /// never-wearing link, a crew on this segment, or a contract this stretch was recorded under.</summary>
        internal static bool DistinctFact(RoadUpkeep upkeep) =>
            upkeep.category is UpkeepCategory.Shared or UpkeepCategory.Mixed or UpkeepCategory.Decaying
            or UpkeepCategory.Replaced or UpkeepCategory.Player
            || upkeep.crewPhase != (int)RoadCrewPhase.None || upkeep.contractA != null || upkeep.contractB != null;

        /// <summary>The crew activity on the segment the job's current index is on; both stationary phases require a valid
        /// order that still Needs this segment, and work with nobody capable left reads none.</summary>
        private static int CrewPhaseOn(CompRoadBuilder comp, Caravan caravan, PlanetLayer surface, IReadOnlyList<int> tiles, int index)
        {
            RoadPhase phase = comp.Phase;
            if (phase != RoadPhase.Working && phase != RoadPhase.WaitingForMaterials) return CrewPhase(comp);
            if (Roads.SurfaceId(surface, caravan.Tile) != tiles[index]) return (int)RoadCrewPhase.None; // the crew is not on its segment
            RoadDef jobDef = comp.JobDef;
            if (jobDef == null) return (int)RoadCrewPhase.None; // no valid order: nothing is being done here
            if (Roads.Need(tiles[index], tiles[index + 1], jobDef) != EdgeNeed.Needs) return (int)RoadCrewPhase.None; // not needed here
            if (phase == RoadPhase.WaitingForMaterials) return (int)RoadCrewPhase.Wait;
            if (!CompRoadBuilder.HasWorker(caravan)) return (int)RoadCrewPhase.None; // no capable pawn: nothing is being built here
            return caravan.NightResting ? (int)RoadCrewPhase.Rest : (int)RoadCrewPhase.Work;
        }

        /// <summary>The phase of the crew working a road job, from the existing job on <see cref="CompRoadBuilder"/>; a
        /// caravan merge destroying the comp reads as <see cref="RoadCrewPhase.None"/>.</summary>
        internal static int CrewPhase(CompRoadBuilder comp)
        {
            if (comp == null || !comp.HasJob) return (int)RoadCrewPhase.None;
            return comp.Phase switch
            {
                RoadPhase.Working => (int)RoadCrewPhase.Work,
                RoadPhase.Travelling => (int)RoadCrewPhase.Travel,
                RoadPhase.WaitingForMaterials => (int)RoadCrewPhase.Wait,
                _ => (int)RoadCrewPhase.None,
            };
        }

        /// <summary>One display line for a stretch from the live facts alone, carrying only the facts the link line does
        /// not; null when there is nothing to add.</summary>
        internal static string UpkeepText(RoadUpkeep upkeep)
        {
            if (!DistinctFact(upkeep)) return null;
            // Joined with locals — no temporary formatting collections per draw.
            string text = upkeep.category switch
            {
                UpkeepCategory.Shared => "LW_Traces_RoadUpkeep_Shared".Translate(),
                UpkeepCategory.Mixed => "LW_Traces_RoadUpkeep_Mixed".Translate(),
                UpkeepCategory.Decaying => "LW_Traces_RoadUpkeep_Decaying".Translate(),
                UpkeepCategory.Replaced => "LW_Traces_RoadUpkeep_Replaced".Translate(),
                UpkeepCategory.Player => "LW_Traces_RoadUpkeep_Player".Translate(),
                _ => null,
            };
            string crew = CrewText(upkeep.crewPhase);
            if (text == null) text = crew;
            else if (crew != null) text = text + " — " + crew;
            if (upkeep.contractA != null || upkeep.contractB != null)
            {
                string contract = "LW_Traces_RoadContract_Recorded".Translate(upkeep.contractA ?? "?", upkeep.contractB ?? "?");
                text = text == null ? contract : text + " — " + contract;
            }
            return string.IsNullOrEmpty(text) ? null : text;
        }

        private static string CrewText(int phase) => (RoadCrewPhase)phase switch
        {
            RoadCrewPhase.Rest => "LW_Traces_RoadCrew_Rest".Translate(),
            RoadCrewPhase.Travel => "LW_Traces_RoadCrew_Travel".Translate(),
            RoadCrewPhase.Work => "LW_Traces_RoadCrew_Work".Translate(),
            RoadCrewPhase.Wait => "LW_Traces_RoadCrew_Wait".Translate(),
            _ => null, // None: no crew line
        };

        /// <summary>The upkeep line for one visible link of the selected tile, null when the link is not a unique reciprocal
        /// stretch; no production fact attributes a finished job to this link.</summary>
        internal static string RoadUpkeepLine(LivingWorldComponent comp, int tile, int neighbor)
        {
            if (ReadUpkeep(comp, tile, neighbor) is not RoadUpkeep upkeep) return null;
            string text = UpkeepText(upkeep);
            return string.IsNullOrEmpty(text) ? null : text;
        }
    }
}