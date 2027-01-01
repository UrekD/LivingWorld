using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What the colony does to the world is remembered: destroying a settlement (vanilla assault) is chronicled,
    /// grieved by colonists from there and avenged by its faction.</summary>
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

        /// <summary>The colony kept a town it took (now free): chronicled, felt by colonists from there, counted for an ally's war
        /// request, resented by the old masters unless it submits again; a faction with no other town has nobody to avenge it.</summary>
        public static ChronicleEntry Notify_SettlementTakenByPlayer(Settlement s, Faction old, string name, PlanetTile tile, bool resubmit)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.CanAllocate != true) return null;
            ChronicleEventDef def = LWChronicleDefOf.LW_PlayerTookTown;
            string text = resubmit ? "LW_PlayerTookTownAgain".Translate(Faction.OfPlayer.Name.Named("COLONY"), name.Named("SETTLEMENT")).Resolve()
                : old?.defeated == true ? "LW_PlayerTookLastTown".Translate(Faction.OfPlayer.Name.Named("COLONY"), name.Named("SETTLEMENT"), old.Name.Named("FACTION")).Resolve()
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

        /// <summary>The colony broke a bandit camp (Parties/Camps.cs): chronicled, and one deed naming the fighters.</summary>
        public static void Notify_BanditCampBroken(WorldParty band, string place, IEnumerable<Pawn> colonists)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.CanAllocate != true || band == null) return;
            ChronicleEventDef def = LWChronicleDefOf.LW_BanditCampBroken;
            comp.chronicle.Record(def, def.text.Formatted(Faction.OfPlayer.Name.Named("BREAKER"), (band.Faction?.Name ?? "?").Named("FACTION"), place.Named("PLACE")).Resolve(),
                Faction.OfPlayer, band.Faction, tile: band.Tile, involvesPlayer: true, silent: true);
            if (colonists == null) return;
            string text = "LW_Camp_Deed".Translate(place.Named("PLACE")).Resolve();
            Legends.AddEvent(colonists, text);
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

        // Empire skips the initial check and calls back once the player chooses. Release captives on that call.
        [HarmonyAfter("com.Matathias.Empire")]
        public static bool Prefix(Settlement factionBase, out DefeatState __state)
        {
            __state = null;
            // First of all, so that nothing else can keep it from the town the colony is helping (HelpMaps).
            if (HookGuard.Asked(typeof(Patch_SettlementDefeatUtility_CheckDefeated)) || HelpMaps.Protects(factionBase)) return false;
            if (LivingWorldMod.PreparingForRemoval || LivingWorldComponent.Instance?.preparedForRemoval == true
                || factionBase == null || factionBase.Destroyed || !factionBase.HasMap) return true;
            try { Taken.Notify_DefendersFell(factionBase); }
            catch (System.Exception e) { LWLog.ErrorOnce("captives of a fallen town: " + e, 0x4c570f06); }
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

        // Captives freed by the prefix stand on the map as free colonists: the game would count them among the raiders and could tell
        // the assault as theirs.
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var colonists = new[] { AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.FreeColonistsSpawned)), AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.FreeColonists)) };
            foreach (CodeInstruction i in instructions)
            {
                yield return i;
                if (colonists.Any(i.Calls)) yield return CodeInstruction.Call(typeof(Patch_SettlementDefeatUtility_CheckDefeated), nameof(Attackers));
            }
        }

        /// <summary>Without whom they freed there; the game's own list when that leaves nobody.</summary>
        private static List<Pawn> Attackers(List<Pawn> colonists)
        {
            if (!colonists.Any(p => Taken.Of(p) is { found: true })) return colonists;
            List<Pawn> attackers = colonists.FindAll(p => Taken.Of(p) is not { found: true });
            return attackers.Count > 0 ? attackers : colonists;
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
                {
                    LegendRecord legend = LegendRecords.Add(comp, LegendKind.Ruin, loser, Faction.OfPlayer, __state.tile.tileId, __state.label);
                    RuinExpeditions.RecordRaze(comp, Find.WorldObjects.DestroyedSettlementAt(__state.tile), legend, null);
                }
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
