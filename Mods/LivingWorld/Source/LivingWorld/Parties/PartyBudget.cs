namespace LivingWorld
{
    /// <summary>How many parties may be on the map: NPC-to-NPC traffic leaves room for parties heading to the player.</summary>
    public static class PartyBudget
    {
        public const int ReservedForPlayer = 6;

        private static bool BaseReady => LWPartyDefOf.LW_Party?.worldObjectClass == typeof(WorldParty);

        internal static bool CanMake(PartyKindDef kind) => BaseReady && LivingWorldComponent.Instance?.CanAllocate == true && kind?.UsableWorker == true;

        internal static void VerifyDefs()
        {
            if (!BaseReady) LWLog.Warning("LW_Party missing or has the wrong world object class; world parties unavailable");
            void Check(PartyKindDef kind, string name)
            {
                if (kind == null) LWLog.Warning($"{name} missing; this party kind cannot travel");
            }
            Check(LWPartyDefOf.LW_Merchants, nameof(LWPartyDefOf.LW_Merchants));
            Check(LWPartyDefOf.LW_WarBand, nameof(LWPartyDefOf.LW_WarBand));
            Check(LWPartyDefOf.LW_Visitors, nameof(LWPartyDefOf.LW_Visitors));
            Check(LWPartyDefOf.LW_Envoy, nameof(LWPartyDefOf.LW_Envoy));
            Check(LWPartyDefOf.LW_Settlers, nameof(LWPartyDefOf.LW_Settlers));
            Check(LWPartyDefOf.LW_Tribute, nameof(LWPartyDefOf.LW_Tribute));
        }

        internal static bool CanLaunchNpc(PartyKindDef kind) => CanMake(kind) && CanLaunchNpc();

        public static bool CanLaunchNpc()
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            return !SimClock.InHistory && s.worldParties && WorldParty.All.Count < s.maxParties - ReservedForPlayer;
        }

        public static int CountOf(PartyKindDef kind, RimWorld.Faction faction)
        {
            int n = 0;
            foreach (WorldParty p in WorldParty.All)
                if (p.kind == kind && p.Faction == faction) n++;
            return n;
        }
    }
}
