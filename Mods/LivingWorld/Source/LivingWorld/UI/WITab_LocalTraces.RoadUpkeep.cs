using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>What the crew working a road job is doing right now (map F4); the vocabulary of the LW_Traces_RoadCrew_* keys.</summary>
    internal enum RoadCrewPhase : byte { None = 0, Rest, Travel, Work, Wait }

    /// <summary>
    /// The live state of one link, from the claims that are eligible right now (the same eligibility as
    /// <see cref="WITab_LocalTraces.RoadSupport"/>: a building route or a finished, non-decaying one maintains; a
    /// declining one — finished and gone quiet, or abandoned — does not). A link this mod never recorded is not
    /// anybody's recorded business and does not wear; a link a player caravan laid is held up by construction; a
    /// ledger entry whose written road is no longer what stands here differs from the record (and a written def
    /// that no longer resolves says nothing at all: the link stays quiet).
    /// </summary>
    internal enum UpkeepCategory : byte
    {
        /// <summary>No ledger entry for this link: a world road. Not recorded, so it does not wear and nobody claims it.</summary>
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

    /// <summary>
    /// The upkeep facts of one selected road stretch (roadmap 5.4), read fresh from live state on every read: no cache,
    /// no global timer, no RNG, no ids, no mutation, no path search and no layer refresh per selection. Save impact:
    /// none — nothing here is saved.
    /// </summary>
    /// <param name="def">The road def both tiles uniquely and reciprocally hold for this link.</param>
    /// <param name="playerBuilt">A player caravan laid the link (a construction record; never read as maintenance).</param>
    /// <param name="category">The live maintainer category (exclusive, shared and mixed support kept apart; a
    /// written def that no longer resolves reads unclaimed — the record says nothing, not a maintainer).</param>
    /// <param name="crewPhase">A <see cref="RoadCrewPhase"/> code for the crew activity on this exact segment; None when no crew works it.</param>
    /// <param name="contractA">The payer town name saved by the contract that names this link (gated phases only), null when none does.</param>
    /// <param name="contractB">The other town name of that contract, null when none does.</param>
    internal readonly record struct RoadUpkeep(RoadDef def, bool playerBuilt, UpkeepCategory category, int crewPhase, string contractA, string contractB);

    public partial class WITab_LocalTraces
    {
        /// <summary>
        /// The upkeep facts of the link between two surface tiles, null when they share no unique reciprocal road link
        /// (the <see cref="VisibleRoadLinks"/> rules: both tiles on the root surface with a biome, neighbouring, exactly
        /// one link to each other on each side, the same def both ways). Every fact is derived from live state at this
        /// moment: an entry whose written def no longer matches the visible link is not about this stretch (its claims
        /// are not reported), and a written def that no longer resolves says nothing at all (the link stays quiet),
        /// a claim counts only while its route still lists the link back, a decaying route declines,
        /// and the crew line belongs to the one segment the job's current index is on. Pure read: no ledger writes, no
        /// <c>Rand</c>, no path search, no layer invalidation, and no retained component (review 07: no static cache).
        /// </summary>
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
            // A recorded order whose written road is not the one standing here now is not about this stretch: its
            // claims belonged to a road that is gone, so they are never reported as who maintains what is here. The
            // known mismatch itself is reported as the category — "road differs from the record", never an invented
            // actor (review F2). A written def that no longer resolves says nothing: the link stays quiet.
            bool replaced = edge != null && edge.WrittenDef != null && edge.WrittenDef != def;
            bool unresolved = edge != null && edge.WrittenDef == null;
            if (replaced || unresolved) edge = null;

            // The maintainer category (F8, review 04): the claims eligible right now, with the same eligibility as
            // RoadSupport. One exclusive builder reads claimed; several distinct builders read shared; a declining
            // claim alongside an eligible one reads mixed; declining alone reads decaying. Declining is a route gone
            // quiet OR abandoned: an abandoned crew holds nothing either, and its last links are wearing down -
            // reading them as unclaimed (5.4 N1) would say nobody is on them while they are being worn away.
            UpkeepCategory category;
            if (replaced) category = UpkeepCategory.Replaced;
            else if (unresolved) category = UpkeepCategory.Unclaimed; // the record is unreadable, not a maintainer fact: quiet (review F2)
            else if (edge == null) category = UpkeepCategory.World;
            else
            {
                // Review F3: two locals instead of a sorted set — "shared" needs only more than one distinct
                // builder, so a third and any later distinct id change nothing and are not collected.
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
                else if (edge.player) category = UpkeepCategory.Player; // held up by construction: never degraded (5.4 N2)
                else category = declining ? UpkeepCategory.Decaying : UpkeepCategory.Unclaimed;
            }

            // F4 (review 05): the crew's activity on this exact segment, from the caravan job's current index. Only a
            // live, spawned, player-controlled caravan counts; only the segment (tiles[index], tiles[index + 1]) the job
            // is on reads the activity; working whose grade already satisfies the order (someone else laid it) reads none.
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

            // F7 (review 02, 06): the endpoints named by a contract that actually names this link. Withdrawn, void and
            // declined contracts never read as a recorded relationship; among ended records the newest by end tick wins.
            // The names are the contract's own saved ones (no object-index rebuild from the GUI), with an unknown fallback.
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

        /// <summary>
        /// True when the upkeep carries a fact the link line itself does not: a shared, mixed, worn, rewritten or
        /// never-wearing link, a crew on this segment, or a contract this stretch was recorded under. Everything else
        /// (a world road, a recorded link nobody claims, one route maintaining it) line 1 already says, and a second
        /// line repeating it only doubles the pane (5.4 N3a).
        /// </summary>
        internal static bool DistinctFact(RoadUpkeep upkeep) =>
            upkeep.category is UpkeepCategory.Shared or UpkeepCategory.Mixed or UpkeepCategory.Decaying
            or UpkeepCategory.Replaced or UpkeepCategory.Player
            || upkeep.crewPhase != (int)RoadCrewPhase.None || upkeep.contractA != null || upkeep.contractB != null;

        /// <summary>
        /// The crew activity on the segment the job's current index is on. Both stationary phases (working, waiting
        /// for materials) require a valid order that still Needs this segment (review F4): a missing def, an order
        /// another builder completed, or an invalid link reads none. Working with nobody capable left reads none (the
        /// comp works nothing without a worker - review 5.4 N7); working past the hour set for rest reads rest; the
        /// travelling phase maps as before.
        /// </summary>
        private static int CrewPhaseOn(CompRoadBuilder comp, Caravan caravan, PlanetLayer surface, IReadOnlyList<int> tiles, int index)
        {
            RoadPhase phase = comp.Phase;
            if (phase != RoadPhase.Working && phase != RoadPhase.WaitingForMaterials) return CrewPhase(comp);
            if (Roads.SurfaceId(surface, caravan.Tile) != tiles[index]) return (int)RoadCrewPhase.None; // the crew is not on its segment
            RoadDef jobDef = comp.JobDef;
            if (jobDef == null) return (int)RoadCrewPhase.None; // no valid order: nothing is being done here
            if (Roads.Need(tiles[index], tiles[index + 1], jobDef) != EdgeNeed.Needs) return (int)RoadCrewPhase.None; // satisfied or invalid: the order does not need this segment
            if (phase == RoadPhase.WaitingForMaterials) return (int)RoadCrewPhase.Wait;
            if (!CompRoadBuilder.HasWorker(caravan)) return (int)RoadCrewPhase.None; // no capable pawn: nothing is being built here
            return caravan.NightResting ? (int)RoadCrewPhase.Rest : (int)RoadCrewPhase.Work;
        }

        /// <summary>
        /// F4: the phase of the crew working a road job, from the existing job on <see cref="CompRoadBuilder"/> (the plan's
        /// <c>CrewPhase(Job j)</c>: a pawn's generic job carries no road phase, the road job lives on the comp, and a
        /// caravan merge destroying the comp reads as <see cref="RoadCrewPhase.None"/>). Working → work, travelling →
        /// travel, waiting for materials → wait; resting is reported by the segment read above, never by the bare phase.
        /// </summary>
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

        /// <summary>One display line for a stretch (R1), from the live facts alone: no clock-dependent line (review 03 —
        /// nothing dates a check of this specific link). Only the facts the link line does not carry (review 5.4 N3a):
        /// null when there is nothing to add, so a stretch whose maintainer line 1 already states gets one line.</summary>
        internal static string UpkeepText(RoadUpkeep upkeep)
        {
            if (!DistinctFact(upkeep)) return null;
            // Review F3: joined with locals — no temporary formatting collections per draw.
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

        /// <summary>
        /// The upkeep line for one visible link of the selected tile (the R1 call site), null when the link is not a unique
        /// reciprocal stretch. R3: "completed" stays off — <see cref="Roads.FinishedJobs"/> is filled only under the test
        /// harness and no per-edge job record exists, so no production fact attributes a finished job to this link.
        /// </summary>
        internal static string RoadUpkeepLine(LivingWorldComponent comp, int tile, int neighbor)
        {
            if (ReadUpkeep(comp, tile, neighbor) is not RoadUpkeep upkeep) return null;
            string text = UpkeepText(upkeep);
            return string.IsNullOrEmpty(text) ? null : text;
        }
    }
}