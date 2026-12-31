using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public partial class LivingWorldComponent
    {
        // Components and their deep children can receive PostLoadInit in either order.
        // Faction, pawn, map and world-object IDs have independent allocators.
        private bool HasConflictingIds()
        {
            bool Any<T>(List<T> records, Predicate<T> conflicts) where T : class =>
                records?.Exists(r => r != null && conflicts(r)) == true;
            bool Issued(List<int> ids) => ids?.Exists(id => id >= nextId) == true;

            if (chronicle?.ConflictsWith(nextId) == true || invitation?.figureId >= nextId
                || Any(figures, f => f.id >= nextId || f.successorOf >= nextId || f.commissionId >= nextId || Issued(f.deeds))
                || Any(followed, f => f.kind == FollowKind.Figure && f.id >= nextId)
                || Any(contexts, c => c.id >= nextId)
                || Any(wars, w => w.id >= nextId || w.chronicleId >= nextId)
                || Any(revenge, r => r.causeId >= nextId || r.figureId >= nextId)
                || Any(aidRequests, r => r.id >= nextId)
                || Any(tributaries, r => r.id >= nextId || r.reconquestWarId >= nextId || r.chronicleId >= nextId || Issued(r.toldWars))
                || Any(hires, h => h.id >= nextId)
                || Any(siegeCredits, c => c.warId >= nextId)
                || Any(lw_armsDeals, d => d.chronicleId >= nextId)
                || Any(purchaseOrders, o => o.id >= nextId || o.figureId >= nextId)
                || Any(bounties, b => b.id >= nextId || b.figureId >= nextId)
                || Any(warDead, r => r.id >= nextId || r.figureId >= nextId || r.vendettaCause >= nextId)
                || Any(lw_mournings, r => r.id >= nextId)
                || Any(lw_houses, r => r != null && (r.id >= nextId || r.heirId >= nextId))
                || Any(lw_ties, t => t.id >= nextId || t.houseId >= nextId)
                || Any(lw_ward, w => w.id >= nextId || w.houseId >= nextId || w.figureId >= nextId)
                || Any(lw_townThreats, r => r != null && r.id >= nextId)
                || Any(lw_helpMaps, r => r != null && r.id >= nextId)
                || Any(factionStates, fs => fs != null && fs.lw_houseId >= nextId)
                || Any(displacedFactionStates, fs => fs != null && fs.lw_houseId >= nextId)
                || Any(roadState?.edges, e => Issued(e.claims))
                || Any(roadState?.routes, r => r.id >= nextId)
                || Any(roadState?.contracts, c => c.id >= nextId)) return true;

            foreach (var obj in world.worldObjects.AllWorldObjects)
            {
                if (obj is Caravan caravan && caravan.GetComponent<CompRoadBuilder>()?.JobId >= nextId) return true;
                if (obj is not WorldParty p) continue;
                if (p.contextId >= nextId || p.courier != null && p.recordId >= nextId || p.lw_figureId >= nextId
                    || p.kind == LWPartyDefOf.LW_KinCollection && p.courier == null && p.recordId >= nextId
                    || Wards.Is(p) && p.recordId >= nextId) return true;
                // A homeguard envoy stores the attacking band's vanilla world-object ID here, a rising's envoy the town's.
                if (p.recordId >= nextId && p.kind != null && (p.kind == LWPartyDefOf.LW_WarBand || p.kind == LWPartyDefOf.LW_Tribute
                    || p.kind == LWPartyDefOf.LW_Envoy && (EnvoyMission)p.mission == EnvoyMission.PlayerHireBand)) return true;
            }
            // An open letter can outlive the record it names.
            if (world != Find.World) return false;
            bool LetterConflicts(IArchivable l) => l switch
            {
                ChoiceLetter_Commission c => c.figureId >= nextId || c.orderId >= nextId,
                ChoiceLetter_Purchase p => p.figureId >= nextId || p.orderId >= nextId,
                ChoiceLetter_BountyHandOver b => b.bountyId >= nextId,
                ChoiceLetter_RoadContract r => r.contractId >= nextId,
                ChoiceLetter_TributaryWar w => w.recordId >= nextId || w.warId >= nextId,
                ChoiceLetter_TributaryThreat t => t.recordId >= nextId,
                ChoiceLetter_WardOffer o => o.wardId >= nextId,
                _ => false,
            };
            return Find.Archive?.ArchivablesListForReading?.Exists(LetterConflicts) == true
                || Find.LetterStack?.LettersListForReading?.Exists(l => LetterConflicts(l)) == true;
        }
    }
}
