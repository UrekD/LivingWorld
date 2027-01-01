using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>How many parties may be on the map: NPC-to-NPC traffic leaves room for parties heading to the player.</summary>
    public static class PartyBudget
    {
        public const int ReservedForPlayer = 6;

        /// <summary>What comes to the colony, leaves it or concerns it (raids, traders, visitors, people walking home, the colony's envoys, couriers and
        /// mercenaries) is never refused by the limit on the map; this many times the limit is the hard stop, for safety only.</summary>
        internal const int PlayerCapFactor = 5;

        internal static int PlayerCap(int cap) => (int)System.Math.Min(int.MaxValue - 1L, (long)cap * PlayerCapFactor);

        internal static bool RoomForPlayer => WorldParty.All.Count < PlayerCap(LivingWorldMod.Settings.maxParties);

        private static bool BaseReady => LWPartyDefOf.LW_Party?.worldObjectClass == typeof(WorldParty);

        internal static bool CanMake(PartyKindDef kind) => BaseReady && LivingWorldComponent.Instance?.CanAllocate == true && kind?.UsableWorker == true;

        internal static bool CanLaunchPlayer(PartyKindDef kind) => CanMake(kind) && !LivingWorldMod.PreparingForRemoval
            && LivingWorldMod.Settings.worldParties && RoomForPlayer;

        internal static string PlayerBlocker()
        {
            if (!LivingWorldMod.Settings.worldParties) return "LW_Audit_Off".Translate().Resolve();
            if (!CanMake(LWPartyDefOf.LW_Envoy) || LivingWorldMod.PreparingForRemoval) return "LW_Party_WorkerUnavailable".Translate().Resolve();
            return CanLaunchPlayer(LWPartyDefOf.LW_Envoy) ? null : "LW_Audit_Full".Translate().Resolve();
        }

        internal static void VerifyDefs()
        {
            if (!BaseReady) LWLog.Warning("LW_Party missing or has the wrong world object class; world parties unavailable");
            void Check(PartyKindDef kind, string name)
            {
                if (kind == null) LWLog.Warning($"{name} missing; this party kind cannot travel");
            }
            Check(LWPartyDefOf.LW_Merchants, nameof(LWPartyDefOf.LW_Merchants));
            Check(LWPartyDefOf.LW_WarBand, nameof(LWPartyDefOf.LW_WarBand));
            Check(LWPartyDefOf.LW_RaidingParty, nameof(LWPartyDefOf.LW_RaidingParty));
            Check(LWPartyDefOf.LW_Raiders, nameof(LWPartyDefOf.LW_Raiders));
            Check(LWPartyDefOf.LW_KinCollection, nameof(LWPartyDefOf.LW_KinCollection));
            Check(LWPartyDefOf.LW_Visitors, nameof(LWPartyDefOf.LW_Visitors));
            Check(LWPartyDefOf.LW_Survivors, nameof(LWPartyDefOf.LW_Survivors));
            Check(LWPartyDefOf.LW_HeirRiders, nameof(LWPartyDefOf.LW_HeirRiders));
            Check(LWPartyDefOf.LW_Envoy, nameof(LWPartyDefOf.LW_Envoy));
            Check(LWPartyDefOf.LW_Settlers, nameof(LWPartyDefOf.LW_Settlers));
            Check(LWPartyDefOf.LW_Tribute, nameof(LWPartyDefOf.LW_Tribute));
            Check(LWPartyDefOf.LW_Homeward, nameof(LWPartyDefOf.LW_Homeward));
        }

        internal static bool CanLaunchNpc(PartyKindDef kind) => CanMake(kind) && CanLaunchNpc();

        public static bool CanLaunchNpc()
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            return !SimClock.InHistory && s.worldParties && WorldParty.All.Count < s.maxParties - ReservedForPlayer;
        }

        /// <summary>The parties of the kind and faction whose <see cref="WorldParty.mission"/> is this one (a faction's bandit camps).</summary>
        public static int CountOf(PartyKindDef kind, RimWorld.Faction faction, byte mission)
        {
            int n = 0;
            foreach (WorldParty p in WorldParty.All)
                if (p.kind == kind && p.Faction == faction && p.mission == mission) n++;
            return n;
        }

        /// <summary>
        /// Peaceful launches (merchants, NPC travellers) stop <see cref="PeacefulReserve"/> slots earlier than <see cref="CanLaunchNpc()"/>, so a busy road never fills the map
        /// before a war band, a settler party or an envoy can leave (a full map resolves those instantly, which changes outcomes). Tribute and the colony's own parties
        /// (Tributaries.Dispatch, Bridge) are game-time only and have <see cref="PlayerCap"/>; they are not peaceful traffic and not held back by this.
        /// </summary>
        internal static bool CanLaunchPeaceful(PartyKindDef kind) => CanMake(kind) && CanLaunchPeaceful();

        /// <summary>
        /// Measurement: peaceful budget CHECKS PASSED, counted where the predicate runs — not launches: a gated caller
        /// rechecks, and a camp probe counts too. The predicate itself is the invariant — it returns false at the ceiling
        /// — so an admission at or above the ceiling is impossible by construction; the census reports these checks and
        /// total occupancy instead of counting every party.
        /// </summary>
        internal static int StatPeacefulChecks;

        /// <summary>A new world: the counter starts over (same boundary as <see cref="Expansion.ResetStatics"/>).</summary>
        public static void ResetStatics() => StatPeacefulChecks = 0;

        public static bool CanLaunchPeaceful()
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            if (SimClock.InHistory || !s.worldParties || WorldParty.All.Count >= PeacefulCeiling(s.maxParties)) return false;
            StatPeacefulChecks++;
            return true;
        }

        /// <summary>Slots kept for war bands, settlers and envoys: the tuning's reservedForPolitics, or a quarter of the cap if that is smaller.</summary>
        public static int PeacefulReserve(int cap) => Mathf.Min(Tuning.T.reservedForPolitics, cap / 4);

        /// <summary>Peaceful launches happen below this many live parties (the cap minus the player's slots minus the politics reserve).</summary>
        public static int PeacefulCeiling(int cap) => cap - ReservedForPlayer - PeacefulReserve(cap);

        /// <summary>Factor on the peaceful launch chances for a traffic level.</summary>
        public static float TrafficFactor(WorldTraffic level) => level switch
        {
            WorldTraffic.Quiet => 0.5f,
            WorldTraffic.Busy => 2f,
            WorldTraffic.Bustling => 3f,
            _ => 1f,
        };

        /// <summary>The setting's factor, exactly 1 while history is generated (history draws and results are untouched) and at Normal.</summary>
        public static float TrafficFactor() => SimClock.InHistory ? 1f : TrafficFactor(LivingWorldMod.Settings.worldTraffic);

        /// <summary>Tiles added to the merchants' reach between towns joined by a finished road: Busy and above, live only (0 in history and at Quiet/Normal, so those draws and results stay as they were).</summary>
        public static float RoadRangeBonus() => SimClock.InHistory || LivingWorldMod.Settings.worldTraffic < WorldTraffic.Busy ? 0f : Tuning.T.npcRoadRangeBonus;

        public static int CountOf(PartyKindDef kind, RimWorld.Faction faction)
        {
            int n = 0;
            foreach (WorldParty p in WorldParty.All)
                if (p.kind == kind && p.Faction == faction) n++;
            return n;
        }
    }
}
