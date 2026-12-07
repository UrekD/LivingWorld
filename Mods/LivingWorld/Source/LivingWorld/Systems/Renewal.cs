using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The world refills: when it has fewer peoples than it started with (wars, the colony's doing), or a whole band of
    /// ages is missing (no tribes left, or nobody industrial or beyond), a new people arrives from beyond the known lands
    /// and settles empty land. At most one arrival a year, so the change is slow and noticeable.
    /// </summary>
    public static class Renewal
    {
        public const int GapTicks = GenDate.TicksPerYear;
        public static int StatArrivals;

        private static bool Simple(Faction f) => KnowHow.Effective(f) <= TechLevel.Medieval;
        private static bool Advanced(Faction f) => KnowHow.Effective(f) >= TechLevel.Industrial;

        /// <summary>The gap since the last renewal has passed (a renewal that never happened counts as long ago, at any clock).</summary>
        public static bool GapOpen(LivingWorldComponent comp) => FactionState.Since(SimClock.Now, comp.lastRenewalTick) >= GapTicks;

        public static void DailyStep(LivingWorldComponent comp)
        {
            if (!LivingWorldMod.Settings.allowExpansion || !GapOpen(comp)) return;
            Census(comp, out int alive, out bool simple, out bool advanced);
            if (comp.initialFactionCount <= 0) comp.initialFactionCount = alive;
            bool fewer = alive < comp.initialFactionCount;
            if (!fewer && simple && advanced) return;
            // Whatever band is missing comes first; otherwise anyone.
            FactionDef def = PickKind(need: !simple ? 1 : !advanced ? 2 : 0);
            if (def != null) Arrive(comp, def);
        }

        /// <summary>
        /// The peoples of the world: factions with towns, and whether any is simple (up to medieval) or advanced (industrial and beyond). Free towns the
        /// colony made are not peoples of the world: renewal acts as if the colony had made none.
        /// </summary>
        internal static void Census(LivingWorldComponent comp, out int alive, out bool simple, out bool advanced)
        {
            alive = 0;
            simple = advanced = false;
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null || f.defeated || fs.settlements.Count == 0 || Tributaries.WasClient(f)) continue;
                alive++;
                if (f.def.permanentEnemy) continue; // pirates do not stand for a band of ages
                simple |= Simple(f);
                advanced |= Advanced(f);
            }
        }

        /// <summary>A kind of people to arrive: need 1 = simple (up to medieval), 2 = advanced (industrial+), 0 = any.</summary>
        internal static FactionDef PickKind(int need)
        {
            var kinds = new List<FactionDef>();
            foreach (FactionDef d in DefDatabase<FactionDef>.AllDefsListForReading)
            {
                if (!Rebellion.CanSplit(d) || d.permanentEnemy || d.pawnGroupMakers.NullOrEmpty()) continue;
                if (d.techLevel > WtlCompat.Cap(d)) continue; // a world capped below the kind (World Tech Level) has no such people
                if (need == 1 && d.techLevel > TechLevel.Medieval) continue;
                if (need == 2 && d.techLevel < TechLevel.Industrial) continue;
                kinds.Add(d);
            }
            return kinds.TryRandomElementByWeight(d => d.settlementGenerationWeight, out FactionDef pick) ? pick : null;
        }

        public static Faction Arrive(LivingWorldComponent comp, FactionDef def)
        {
            comp.lastRenewalTick = SimClock.Now;
            Faction f = Rebellion.CreateFaction(def);
            // Empty land, away from everyone (and from the colony).
            Map home = Neighbourhood.Home;
            PlanetTile tile = TileFinder.RandomSettlementTileFor(f, mustBeAutoChoosable: false, t =>
                (home == null || Find.WorldGrid.ApproxDistanceInTiles(t, home.Tile) > 12f) && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t) && Territory.CanFound(f, t));
            // The finder returns tile 0 (not "invalid") when it gives up: check the site for real.
            bool ok = tile.Valid && TileFinder.IsValidTileForNewSettlement(tile) && !Find.WorldObjects.AnyWorldObjectAt(tile)
                      && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(tile) && (home == null || Find.WorldGrid.ApproxDistanceInTiles(tile, home.Tile) > 12f)
                      && Territory.CanFound(f, tile);
            if (!ok)
            {
                // Nowhere to go: they never come (the faction stays without towns and is ignored).
                f.defeated = true;
                return null;
            }
            float people = def.techLevel <= TechLevel.Neolithic ? 70f : 140f;
            Settlement first = SettlementOps.Found(f, tile, people);
            // The second town through the settlers' path (it clears a ruin it settles on).
            if (Expansion.TryFindSite(f, tile, out PlanetTile second)) Expansion.Settle(comp, f, first, second, people * 0.6f);
            // Strangers: wary of everyone, neither friend nor enemy at first (a natural enemy's −80 needs 0 to stop
            // being hostile, then −10 stays neutral). Permanent enemies stay enemies.
            foreach (Faction other in Find.FactionManager.AllFactionsListForReading)
            {
                if (other == f || other.def.hidden || other.def.permanentEnemy || f.RelationWith(other, allowNull: true) == null) continue;
                if (f.HostileTo(other)) f.TryAffectGoodwillWith(other, -f.BaseGoodwillWith(other), canSendMessage: false, canSendHostilityLetter: false);
                int delta = -10 - f.BaseGoodwillWith(other);
                if (delta != 0) f.TryAffectGoodwillWith(other, delta, canSendMessage: false, canSendHostilityLetter: false);
            }
            comp.RebuildIndexes(seedMissing: true);
            Rulers.InitNewFaction(comp, f);
            StatArrivals++;
            ChronicleEventDef ce = LWChronicleDefOf.LW_NewPeopleArrive;
            comp.chronicle.Record(ce, ce.text.Formatted(f.Name.Named("FACTION"), def.techLevel.ToStringHuman().Named("TECH"), first.Label.Named("SETTLEMENT")).Resolve(), f, wo: first);
            LegendRecords.Add(comp, LegendKind.Rise, f, null, tile.tileId, first.Label, "arrival");
            LWLog.Message($"renewal: {f.Name} ({def.defName}) arrived at {first.Label}");
            return f;
        }
    }
}
