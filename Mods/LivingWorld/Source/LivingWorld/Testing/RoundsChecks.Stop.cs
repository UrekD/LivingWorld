using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static partial class RoundsChecks
{
    /// <summary>A real town for a round-stop fixture, with any goodwill changes and new town removed afterwards.</summary>
    internal sealed class StopFixture : IDisposable
    {
        private readonly record struct RelationSave(int A, int B, FactionRelationKind Kind, int Goodwill);

        private readonly LivingWorldComponent comp;
        private readonly Map map;
        private readonly bool differentFaction;
        private readonly List<RelationSave> relations = new();
        private int createdId = -1;

        internal CompSettlementLife Home { get; private set; }
        internal Faction Faction => Home?.Settlement.Faction;
        internal CompSettlementLife Candidate { get; private set; }

        internal StopFixture(Map map, CompSettlementLife home = null, bool differentFaction = false)
        {
            this.map = map;
            comp = LivingWorldComponent.Instance;
            this.differentFaction = differentFaction;
            try
            {
                if (map == null || comp == null) throw new InvalidOperationException("SKIP no colony map or component");
                if (home != null)
                {
                    Home = home;
                    if (!PrepareHome()) throw new InvalidOperationException("SKIP no friendly town in range of the colony");
                }
                else if (!SelectHome()) throw new InvalidOperationException("SKIP no people and place with a friendly town in range of the colony");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private bool SelectHome()
        {
            List<CompSettlementLife> homes = comp.activeSettlements.Where(s => s?.Settlement != null)
                .OrderByDescending(s => Find.WorldGrid.ApproxDistanceInTiles(map.Tile, s.Settlement.Tile))
                .ThenBy(s => s.Settlement.ID).ToList();
            foreach (CompSettlementLife home in homes)
            {
                if (!UsableHome(home)) continue;
                Home = home;
                if (PrepareHome()) return true;
                ClearPreparation();
                Home = null;
            }
            return false;
        }

        private bool UsableHome(CompSettlementLife home)
        {
            Settlement town = home?.Settlement;
            Faction f = town?.Faction;
            return home != null && home.Active && town != null && town.HasName && town != map.Parent
                && f != null && !f.defeated && !f.def.permanentEnemy && !f.HostileTo(Faction.OfPlayer)
                && WorldParty.Owned(town, f) && Find.WorldGrid.ApproxDistanceInTiles(map.Tile, town.Tile) > 0f;
        }

        private bool PrepareHome()
        {
            if (!UsableHome(Home)) return false;
            if (TryExisting(out CompSettlementLife candidate) || TryCreate(out candidate))
            {
                Candidate = candidate;
                return true;
            }
            return false;
        }

        private bool TryExisting(out CompSettlementLife candidate)
        {
            candidate = null;
            float homeDistance = Find.WorldGrid.ApproxDistanceInTiles(map.Tile, Home.Settlement.Tile);
            foreach (CompSettlementLife to in comp.activeSettlements)
            {
                if (to == null || !to.Active || to.Settlement == null || !to.Settlement.HasName || to.Settlement.Faction == null) continue;
                if (to.Settlement == Home.Settlement || to.Settlement == map.Parent) continue;
                if (differentFaction && to.Settlement.Faction == Faction) continue;
                if (Find.WorldGrid.ApproxDistanceInTiles(map.Tile, to.Settlement.Tile) > Tuning.T.npcVisitorRange) continue;
                if (NpcVisits.PairFull(comp, Faction, to.Settlement.Faction)) continue;
                if (SettlementOps.Protected(to.Settlement) || !Find.WorldReachability.CanReach(map.Tile, to.Settlement.Tile)) continue;
                if (Find.WorldGrid.ApproxDistanceInTiles(to.Settlement.Tile, Home.Settlement.Tile) > homeDistance * 2f) continue;
                int mark = relations.Count;
                if (!PutFriendly(Faction, to.Settlement.Faction)) { RollbackRelations(mark); continue; }
                candidate = to;
                return true;
            }
            return false;
        }

        private bool TryCreate(out CompSettlementLife candidate)
        {
            candidate = null;
            var tiles = new List<PlanetTile>();
            Territory.PassableWithin(map.Tile, 24, tiles);
            float homeDistance = Find.WorldGrid.ApproxDistanceInTiles(map.Tile, Home.Settlement.Tile);
            foreach (PlanetTile tile in tiles)
            {
                if (!TileCandidate(tile, homeDistance)) continue;
                foreach (Faction other in CandidateFactions())
                {
                    int mark = relations.Count;
                    if (!PutFriendly(Faction, other)) { RollbackRelations(mark); continue; }
                    if (NpcVisits.PairFull(comp, Faction, other)) { RollbackRelations(mark); continue; }
                    Rand.PushState(0x4c575354);
                    Settlement settlement = null;
                    try { settlement = SettlementOps.Found(other, tile, 100f); }
                    finally { Rand.PopState(); }
                    if (settlement != null) createdId = settlement.ID;
                    comp.RebuildIndexes(seedMissing: false);
                    CompSettlementLife life = settlement?.GetComponent<CompSettlementLife>();
                    if (life != null && life.Active && life.Settlement.HasName && !SettlementOps.Protected(settlement)
                        && NpcVisits.Friendly(comp, Faction, other) && !NpcVisits.PairFull(comp, Faction, other)
                        && Find.WorldReachability.CanReach(map.Tile, tile))
                    {
                        candidate = life;
                        return true;
                    }
                    if (createdId >= 0)
                    {
                        DestroyById(createdId);
                        createdId = -1;
                        comp.RebuildIndexes(seedMissing: false);
                    }
                    RollbackRelations(mark);
                }
            }
            return false;
        }

        private bool TileCandidate(PlanetTile tile, float homeDistance)
        {
            float distance = Find.WorldGrid.ApproxDistanceInTiles(map.Tile, tile);
            if (distance < 3f || distance > Tuning.T.npcVisitorRange || tile == map.Tile || tile == Home.Settlement.Tile) return false;
            if (Find.WorldObjects.AnyWorldObjectAt(tile) || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(tile)) return false;
            return TileFinder.IsValidTileForNewSettlement(tile) && Find.WorldReachability.CanReach(map.Tile, tile)
                && Find.WorldGrid.ApproxDistanceInTiles(tile, Home.Settlement.Tile) <= homeDistance * 2f;
        }

        private IEnumerable<Faction> CandidateFactions()
        {
            List<Faction> choices = comp.factionStates.Select(fs => fs.faction)
                .Where(f => f != null && f != Faction && FactionState.IsSimulated(f) && !f.defeated && !f.def.permanentEnemy).ToList();
            if (!differentFaction) choices.Add(Faction);
            return choices;
        }

        private bool PutFriendly(Faction a, Faction b)
        {
            if (a == b) return true;
            if (a.defeated || b.defeated || a.def.permanentEnemy || b.def.permanentEnemy || Diplomacy.ActiveWar(comp, a, b) != null) return false;
            FactionRelation ab = a.RelationWith(b, allowNull: true), ba = b.RelationWith(a, allowNull: true);
            if (ab == null || ba == null) return false;
            if (NpcVisits.Friendly(comp, a, b)) return true;
            int mark = relations.Count;
            Remember(a, b, ab);
            Remember(b, a, ba);
            ab.kind = ba.kind = FactionRelationKind.Neutral;
            int goodwill = Math.Max(50, Tuning.T.npcVisitorMinGoodwill);
            ab.baseGoodwill = ba.baseGoodwill = goodwill;
            if (NpcVisits.Friendly(comp, a, b)) return true;
            RollbackRelations(mark);
            return false;
        }

        private void Remember(Faction a, Faction b, FactionRelation relation) =>
            relations.Add(new RelationSave(a.loadID, b.loadID, relation.kind, relation.baseGoodwill));

        private void RollbackRelations(int mark)
        {
            for (int i = relations.Count - 1; i >= mark; i--)
            {
                Restore(relations[i]);
                relations.RemoveAt(i);
            }
        }

        private static void Restore(RelationSave save)
        {
            Faction a = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == save.A);
            Faction b = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == save.B);
            if (a == null || b == null) return;
            FactionRelation relation = a.RelationWith(b, allowNull: true);
            if (relation == null) return;
            relation.kind = save.Kind;
            relation.baseGoodwill = save.Goodwill;
        }

        private static void DestroyById(int id)
        {
            if (id < 0 || Find.WorldObjects == null) return;
            Settlement town = Find.WorldObjects.Settlements.FirstOrDefault(s => s.ID == id);
            if (town != null && !town.Destroyed) town.Destroy();
        }

        private void ClearPreparation()
        {
            bool changed = createdId >= 0;
            DestroyById(createdId);
            createdId = -1;
            Candidate = null;
            RollbackRelations(0);
            if (changed && LivingWorldComponent.Instance != null) LivingWorldComponent.Instance.RebuildIndexes(seedMissing: false);
        }

        public void Dispose() => ClearPreparation();
    }
}
