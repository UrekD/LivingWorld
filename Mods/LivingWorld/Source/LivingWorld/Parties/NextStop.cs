using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The one friendly town a group walks on to before it goes home: travellers between two towns (<see cref="NpcVisits"/>) and a group
    /// that leaves the colony on its own. The shared picker in <see cref="NpcVisits.PickDestination"/> supplies near enough, active,
    /// friendly, reachable candidates, weighted by distance and a finished road. Never its own town, the colony or the town it came from.
    /// </summary>
    public static class NextStop
    {
        public static int StatTries, StatPicked, StatInRange, StatColonyTries, StatColonyPicked;
        public static int StatRejectedInactive, StatRejectedOwnHome, StatRejectedCameFrom, StatRejectedFriend;
        public static int StatRejectedFull, StatRejectedProtected, StatRejectedReach, StatRejectedFar;

        public static void ResetStatics()
        {
            StatTries = StatPicked = StatInRange = StatColonyTries = StatColonyPicked = 0;
            StatRejectedInactive = StatRejectedOwnHome = StatRejectedCameFrom = StatRejectedFriend = 0;
            StatRejectedFull = StatRejectedProtected = StatRejectedReach = StatRejectedFar = 0;
        }

        /// <summary>Nearby stops belong to the NPC visitor setting.</summary>
        internal static bool Enabled => LivingWorldMod.Settings.npcVisitors;
        /// <summary>The chance a group that left the colony walks on to a town (<see cref="LivingWorldTuningDef.nextStopChance"/>).</summary>
        internal static float Chance => !Enabled || Tuning.T == null ? 0f : Mathf.Clamp01(Tuning.T.nextStopChance);

        /// <summary>Whether a visit between two towns (NpcVisits) may walk on to one more town.</summary>
        internal static bool NpcVisit(WorldParty p) => Enabled && p != null && NpcVisits.Is(p) && p.lw_stopsLeft == 1 && !p.Destroyed;

        /// <summary>
        /// Whether a group that left the colony may walk on to a town: not hostile, no courier, aid, raid or quest group, and one of the
        /// two peaceful kinds. A dispatched invitation is still open; SettleLord calls this after it ends.
        /// </summary>
        internal static bool OwnCause(WorldParty p)
        {
            if (!Enabled || p == null || p.Destroyed || p.lw_stopsLeft != 1 || p.courier != null || p.lw_figureId >= 0 || p.lw_abroadSince >= 0 || p.lw_abroadSkill != null
                || p.Besieging || p.Camping || p.Holding || p.recordId >= 0) return false;
            if (p.Faction == null || p.Faction.defeated || p.Faction.HostileTo(Faction.OfPlayer)) return false;
            if (p.kind != LWPartyDefOf.LW_Merchants && p.kind != LWPartyDefOf.LW_Visitors) return false;
            if (p.deferredParms != null) return false; // a courier, a requested caravan or an incident group: it goes home as today
            if (Invitations.Current is { state: InviteState.Dispatched } inv && inv.partyId == p.ID) return false;
            return true;
        }

        /// <summary>
        /// The town the group walks on to from where it stands (never its own, the colony or <paramref name="cameFrom"/>), or null when
        /// none is near, friendly, reachable and worth the walk. The caller draws the chance first; the shared picker draws once.
        /// </summary>
        internal static CompSettlementLife Pick(WorldParty p, CompSettlementLife cameFrom) => Pick(p, cameFrom, true);

        internal static CompSettlementLife Pick(WorldParty p, CompSettlementLife cameFrom, bool requireVisitorsSetting, Faction requiredFaction = null)
        {
            if (requireVisitorsSetting && !Enabled) return null;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction f = p?.Faction;
            if (comp == null || f == null || !p.Spawned || Tuning.T == null) return null;
            StatTries++;
            bool fromColony = !NpcVisits.Is(p);
            if (fromColony) StatColonyTries++;
            PlanetTile tile = p.Tile;
            Settlement home = Survivors.Is(p) ? null : p.Origin; // a captured town still stands, but it is no home to stay near
            Settlement owned = p.OwnedOrigin;
            RoadState st = Roads.Active ? Roads.State : null;
            float homeDistance = home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(tile, home.Tile);
            CompSettlementLife stop;
            bool found = NpcVisits.PickDestination(comp, tile,
                to =>
                {
                    StatInRange++;
                    if (to == null || !to.Active || Sickness.Shut(to) || !to.Settlement.HasName) { StatRejectedInactive++; return false; }
                    if (to.Settlement == owned || home != null && to.Settlement == home) { StatRejectedOwnHome++; return false; }
                    if (to.Settlement == cameFrom?.Settlement) { StatRejectedCameFrom++; return false; }
                    if (requiredFaction != null && to.Settlement.Faction != requiredFaction) { StatRejectedFriend++; return false; }
                    if (!NpcVisits.Friendly(comp, f, to.Settlement.Faction)) { StatRejectedFriend++; return false; }
                    if (NpcVisits.PairFull(comp, f, to.Settlement.Faction)) { StatRejectedFull++; return false; }
                    if (SettlementOps.Protected(to.Settlement)) { StatRejectedProtected++; return false; }
                    if (!Find.WorldReachability.CanReach(tile, to.Settlement.Tile)) { StatRejectedReach++; return false; }
                    if (home != null)
                    {
                        float stopHome = Find.WorldGrid.ApproxDistanceInTiles(to.Settlement.Tile, home.Tile);
                        if (stopHome > homeDistance * 2f) { StatRejectedFar++; return false; }
                    }
                    return true;
                },
                to =>
                {
                    float d = Find.WorldGrid.ApproxDistanceInTiles(tile, to.Settlement.Tile);
                    float w = 1f / (d + 4f);
                    if (home != null)
                    {
                        float stopHome = Find.WorldGrid.ApproxDistanceInTiles(to.Settlement.Tile, home.Tile);
                        if (stopHome < homeDistance) w *= 2f;
                        else if (stopHome > homeDistance) w *= 0.5f;
                    }
                    if (cameFrom != null)
                    {
                        RoadRoute r = st?.RouteFor(Roads.PairKey(cameFrom.Settlement.ID, to.Settlement.ID));
                        if (r != null && r.state == RouteState.Finished && !r.decaying) w *= 2f;
                    }
                    return w;
                }, out stop);
            if (found) StatPicked++;
            if (found && fromColony) StatColonyPicked++;
            return found ? stop : null;
        }

        /// <summary>
        /// Sends the group on to one extra town. A new trip has lw_stopsLeft == 1; a successful pick changes it to -1, which also
        /// derives NpcVisitStop after a save. Zero is an old save's default: no stop. False when there is no town to walk to.
        /// </summary>
        internal static bool TryGo(WorldParty p, CompSettlementLife cameFrom)
        {
            if (!Enabled || p == null || p.Destroyed || p.lw_stopsLeft != 1) return false;
            CompSettlementLife stop = Pick(p, cameFrom);
            if (stop == null) return false;
            p.lw_stopsLeft = -1;
            if (NpcVisits.Is(p)) PlagueTravel.Depart(p, cameFrom);
            p.Retarget(stop.Settlement);
            p.phase = PartyPhase.Outbound;
            return true;
        }

        /// <summary>The town the party says it walks on to on its way home, for the label and the inspect line, or null. Survivors
        /// have no home to go to after their refuge.</summary>
        internal static Settlement StopTown(WorldParty p) =>
            p != null && p.NpcVisitStop && !Survivors.Is(p) && p.phase == PartyPhase.Outbound
            && p.Destination is Settlement s && s.Spawned && s.HasName && !SettlementOps.Protected(s)
            && s.GetComponent<CompSettlementLife>()?.Active == true ? s : null;

        /// <summary>The inspect line of the onward stop, or null when the party has none.</summary>
        internal static string InspectLine(WorldParty p)
        {
            Settlement stop = StopTown(p);
            return stop == null ? null : "LW_Party_StopOnWay".Translate(stop.Label).Resolve();
        }

        /// <summary>The label's onward-stop suffix of a party, or null.</summary>
        internal static string LabelSuffix(WorldParty p)
        {
            Settlement stop = StopTown(p);
            return stop == null ? null : "LW_Party_StopSuffix".Translate(stop.Label).Resolve();
        }
    }
}
