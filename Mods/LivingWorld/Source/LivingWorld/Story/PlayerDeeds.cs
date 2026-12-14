using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// What the colony does to the world is remembered: destroying a settlement (vanilla assault) is chronicled, grieved
    /// by colonists from there and avenged by its faction. Visitors bring news of their region.
    /// </summary>
    public static class PlayerDeeds
    {
        public static void Notify_SettlementDestroyedByPlayer(Settlement s, Faction victim, string name, PlanetTile tile)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.CanAllocate != true || victim == null) return;
            ChronicleEventDef def = LWChronicleDefOf.LW_PlayerDestroyedSettlement;
            ChronicleEntry e = comp.chronicle.Record(def, def.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), name.Named("SETTLEMENT"), victim.Name.Named("FACTION")).Resolve(),
                Faction.OfPlayer, victim, tile: tile, silent: true);
            // The scope tells FriendsInside that a kin's death in this call is the colony's doing (an NPC raze has none).
            int raze = FriendsInside.EnterPlayerRaze(s.ID);
            try
            {
                Roots.Notify(s, HomeNews.Razed);
            }
            finally
            {
                FriendsInside.ExitPlayerRaze(raze);
            }
            try
            {
                Demands.Notify_SettlementDestroyed(s.ID, victim);
            }
            catch (System.InvalidOperationException ex) when (comp.IdHighWater == int.MaxValue
                && ex.TargetSite?.DeclaringType == typeof(LivingWorldComponent) && ex.TargetSite.Name == nameof(LivingWorldComponent.NextId))
            {
                // Demands records its news after paying. Never retry a paid request when the deed used the last ID.
                comp.ReportIdFailure();
            }
            FactionState fs = SettlementOps.StateAtDefeat(comp, victim) ?? comp.StateFor(victim);
            Diplomacy.AddGrudge(fs, Faction.OfPlayer, 50f, "LW_Grudge_DestroyedTown".Translate(name).Resolve());
            Settlement avenger = Bridge.NearestSettlement(victim, tile);
            if (avenger != null && avenger != s) Revenge.Schedule(victim, avenger.ID, e.id);
        }

        /// <summary>
        /// The colony kept a town it took (it is a free town now): chronicled, felt by colonists from there, counted for an ally's war request, and
        /// resented by the old masters, who send someone to take it back. A town that submits again is none of that (its people are not enemies of
        /// the colony any more), and a faction left with no other town has nobody to avenge it.
        /// </summary>
        public static ChronicleEntry Notify_SettlementTakenByPlayer(Settlement s, Faction old, string name, PlanetTile tile, bool resubmit)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.CanAllocate != true) return null;
            ChronicleEventDef def = LWChronicleDefOf.LW_PlayerTookTown;
            string text = resubmit ? "LW_PlayerTookTownAgain".Translate(Faction.OfPlayer.Name.Named("COLONY"), name.Named("SETTLEMENT")).Resolve()
                : def.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), name.Named("SETTLEMENT"), (old?.Name ?? "?").Named("FACTION")).Resolve();
            ChronicleEntry e = comp.chronicle.Record(def, text, Faction.OfPlayer, old, wo: s, tile: tile, involvesPlayer: true, silent: true);
            Roots.Notify(s, HomeNews.Conquered);
            if (old == null) return e;
            Demands.Notify_SettlementDestroyed(s.ID, old);
            if (resubmit) return e;
            Diplomacy.AddGrudge(comp.StateFor(old), Faction.OfPlayer, 50f, "LW_Grudge_TookTown".Translate(name).Resolve());
            Settlement avenger = Bridge.NearestSettlement(old, tile);
            if (avenger != null && avenger != s) Revenge.Schedule(old, avenger.ID, e.id);
            return e;
        }

        /// <summary>
        /// The colony broke a bandit camp (Parties/Camps.cs): chronicled (it involves the player) and a deed for each of the people who fought. The loot lay on the map, the survivors went home;
        /// a leader the band carried goes through the figure paths unchanged (Notify_LordRemoved's rider rules), nothing is posted or paid for them.
        /// </summary>
        public static void Notify_BanditCampBroken(WorldParty band, string place, IEnumerable<Pawn> colonists)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.CanAllocate != true || band == null) return;
            ChronicleEventDef def = LWChronicleDefOf.LW_BanditCampBroken;
            comp.chronicle.Record(def, def.text.Formatted(Faction.OfPlayer.Name.Named("BREAKER"), (band.Faction?.Name ?? "?").Named("FACTION"), place.Named("PLACE")).Resolve(),
                Faction.OfPlayer, band.Faction, tile: band.Tile, involvesPlayer: true, silent: true);
            if (colonists == null) return;
            string text = "LW_Camp_Deed".Translate(place.Named("PLACE")).Resolve();
            foreach (Pawn p in colonists) Legends.Add(p, text);
        }

        /// <summary>A group from a settlement arrived: they tell what happened lately around their home.</summary>
        public static void TellNews(IncidentContext ctx)
        {
            if (ctx.Fights || LivingWorldComponent.WorldObjectById(ctx.originId) is not Settlement home) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int now = SimClock.TicksAbs;
            PlanetLayer layer = Territory.LayerOf(home.Tile);
            if (layer == null) return;
            var news = new List<string>();
            for (int i = comp.chronicle.entries.Count - 1; i >= 0 && news.Count < 1; i--)
            {
                ChronicleEntry e = comp.chronicle.entries[i];
                if ((long)now - e.ticksAbs > GenDate.TicksPerDay * 20) break;
                if (e.involvesPlayer || e.def.importance == ChronicleImportance.Minor || Territory.LayerOf(e.tile) != layer) continue;
                if (Find.WorldGrid.ApproxDistanceInTiles(e.tile, home.Tile) > 25f) continue;
                news.Add(e.text);
            }
            if (news.Count == 0) return;
            // One line: the message stack does not make room for multi-line messages.
            Messages.Message("LW_NewsFromVisitors".Translate(home.Label).Resolve() + " " + news[0], home, MessageTypeDefOf.NeutralEvent);
        }
    }

    [HarmonyPatch(typeof(SettlementDefeatUtility), nameof(SettlementDefeatUtility.CheckDefeated))]
    public static class Patch_SettlementDefeatUtility_CheckDefeated
    {
        public sealed class DefeatState
        {
            internal Settlement town;
            internal Faction faction;
            internal bool wasDefeated;
            internal string label;
            internal PlanetTile tile;
            // Nested completed checks can have different snapshots of the same live town.
            private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Settlement, object> credited = new();
            private static readonly object marker = new();

            internal bool Claim(Settlement receiver, bool ran) =>
                ran && receiver != null && receiver == town && receiver.Destroyed && credited.TryAdd(receiver, marker);
        }

        public static bool Prefix(Settlement factionBase, out DefeatState __state)
        {
            __state = null;
            if (LivingWorldMod.PreparingForRemoval || LivingWorldComponent.Instance?.preparedForRemoval == true
                || factionBase == null || factionBase.Destroyed || !factionBase.HasMap) return true;
            try
            {
                Faction faction = factionBase.Faction;
                if (faction != null && !faction.IsPlayer && LivingWorldComponent.Instance?.CanAllocate == true)
                    __state = new DefeatState { town = factionBase, faction = faction, wasDefeated = faction.defeated, label = factionBase.Label, tile = factionBase.Tile };
                return Tributaries.BeforeDefeatCheck(factionBase);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("hold offer: " + e, 0x4c570a31);
                return true;
            }
        }

        public static void Postfix(Settlement factionBase, DefeatState __state, bool __runOriginal)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (LivingWorldMod.PreparingForRemoval || comp?.CanAllocate != true || comp.preparedForRemoval
                || __state?.Claim(factionBase, __runOriginal) != true) return;
            try
            {
                Faction loser = __state.faction;
                if (!Tuning.Inert && Territory.LayerOf(__state.tile)?.IsRootSurface == true)
                    LegendRecords.Add(comp, LegendKind.Ruin, loser, Faction.OfPlayer, __state.tile.tileId, __state.label);
                // Give the original deed and its callbacks first use of any remaining Chronicle IDs.
                bool fell = !__state.wasDefeated && loser.defeated;
                try
                {
                    PlayerDeeds.Notify_SettlementDestroyedByPlayer(factionBase, loser, __state.label, __state.tile);
                }
                finally
                {
                    if (fell) SettlementOps.RecordFall(loser, Faction.OfPlayer, FallCause.Razed);
                }
            }
            catch (System.Exception e)
            {
                LWLog.Error("player deed: " + e);
            }
        }
    }
}
