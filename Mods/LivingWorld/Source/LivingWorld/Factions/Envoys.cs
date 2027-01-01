using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>NPC missions, then the colony's own (<see cref="PlayerDiplomacy"/>).</summary>
    public enum EnvoyMission : byte { Peace, Alliance, PlayerPeace, PlayerCallToArms, PlayerTribute, PlayerMercenary, PlayerWeregild, PlayerHireBand, PlayerTeach, PlayerLearn, PlayerHomeguard, PlayerBackRising, PlayerAnimals }

    /// <summary>Diplomacy travels: an envoy party carries a peace offer or alliance; it takes effect on arrival.</summary>
    public static class Envoys
    {
        public static void Send(LivingWorldComponent comp, FactionState from, FactionState to, EnvoyMission mission)
        {
            foreach (WorldParty p in WorldParty.All)
                if (p.kind == LWPartyDefOf.LW_Envoy && p.Faction == from.faction && p.targetFactionId == to.factionId) return;
            Settlement origin = null, dest = null;
            float best = float.MaxValue;
            foreach (CompSettlementLife s in from.settlements)
                foreach (CompSettlementLife t in to.settlements)
                {
                    float d = Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, t.Settlement.Tile);
                    if (d < best && Find.WorldReachability.CanReach(s.Settlement.Tile, t.Settlement.Tile))
                    {
                        best = d;
                        origin = s.Settlement;
                        dest = t.Settlement;
                    }
                }
            if (origin == null || !PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Envoy))
            {
                Apply(comp, from.faction, to.faction, mission);
                return;
            }
            WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Envoy, from.faction, origin, dest);
            party.targetFactionId = to.factionId;
            party.mission = (byte)mission;
            party.strength = 30f;
        }

        public static void Apply(LivingWorldComponent comp, Faction from, Faction to, EnvoyMission mission, bool byEnvoy = false)
        {
            if (from == null || to == null || from.defeated || to.defeated) return;
            if (mission == EnvoyMission.Peace)
            {
                if (from.HostileTo(to)) Diplomacy.MakePeace(comp, from, to, Diplomacy.ActiveWar(comp, from, to), byEnvoy);
            }
            else if (!from.HostileTo(to)) Diplomacy.MakeAlliance(comp, from, to);
        }
    }

    public class PartyWorker_Envoy : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p)
        {
            if (AnimalsHome.Is(p))
            {
                p.TurnBack(); // they only ever walk home
                return p.Destroyed;
            }
            if (Abroad.Is(p)) return Abroad.Arrived(p);
            if (PlayerDiplomacy.IsPlayerMission((EnvoyMission)p.mission))
            {
                PlayerDiplomacy.Answer(p);
                return p.Destroyed;
            }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            // The town may have changed hands while they walked: its new owner signs nothing for the people they were sent to.
            Faction recipient = comp.FactionById(p.targetFactionId);
            if (p.Destination is Settlement town && WorldParty.Owned(town, recipient))
                Envoys.Apply(comp, p.Faction, recipient, (EnvoyMission)p.mission, byEnvoy: true);
            p.TurnBack();
            return false;
        }

        public override void DestinationLost(WorldParty p)
        {
            if (Abroad.Is(p))
            {
                Abroad.DestinationLost(p);
                return;
            }
            if ((EnvoyMission)p.mission == EnvoyMission.PlayerMercenary) Mercenaries.TellTurnedBack(p, "LW_Merc_TownLost");
            p.TurnBack();
        }

        public override void ArrivedHome(WorldParty p)
        {
            if (AnimalsHome.Is(p))
            {
                AnimalsHome.Home(p);
                return;
            }
            if (Abroad.Is(p))
            {
                Abroad.Home(p);
                return;
            }
            if (PlayerDiplomacy.IsPlayerMission((EnvoyMission)p.mission)) PlayerDiplomacy.Notify_Home(p);
            else base.ArrivedHome(p);
        }

        public override string InspectExtra(WorldParty p)
        {
            if (AnimalsHome.Is(p)) return "LW_Envoy_Mission_PlayerAnimals".Translate(AnimalsHome.Who(p.Passengers, capital: true), AnimalsHome.Town(p).Named("TOWN")).Resolve();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Faction target = comp.FactionById(p.targetFactionId);
            if (target == null) return null;
            string s = ("LW_Envoy_Mission_" + (EnvoyMission)p.mission).Translate(target.Name, comp.FactionById(p.secondFactionId)?.Name ?? "?").Resolve();
            if (p.silver >= 1f) s += "\n" + "LW_Envoy_Silver".Translate(Mathf.RoundToInt(p.silver)).Resolve();
            return s;
        }
    }
}
