using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>Turns daily state changes into chronicle entries (growth, famine, successions).</summary>
    public static class Narrative
    {
        public static ChronicleLog Log => LivingWorldComponent.Instance.chronicle;

        public static void SettlementDay(CompSettlementLife s, int tierChange)
        {
            Settlement st = s.Settlement;
            if (tierChange != 0)
            {
                ChronicleEventDef def = tierChange > 0 ? LWChronicleDefOf.LW_SettlementGrew : LWChronicleDefOf.LW_SettlementShrank;
                Log.Record(def, def.text.Formatted(st.Label.Named("SETTLEMENT"), st.Faction.Name.Named("FACTION"), s.Tier.label.Named("TIER")).Resolve(),
                    st.Faction, wo: st);
            }
            if (s.famineDays >= 3 && s.hunger > 0.25f && !s.famineAnnounced)
            {
                ChronicleEventDef def = LWChronicleDefOf.LW_Famine;
                Log.Record(def, def.text.Formatted(st.Label.Named("SETTLEMENT"), st.Faction.Name.Named("FACTION")).Resolve(), st.Faction, wo: st);
                s.famineAnnounced = true;
                Refugees.Notify_Disaster(st, razed: false);
            }
            if (s.famineDays == 0 && s.famineAnnounced)
        {
            // The first zero of a real famine (v0.4 4.4 A2): consume the announcement (the prehistory reset stays) and, only for a
            // standing active town in play, record a quiet recovery in its history. A repeated zero, a loading, a seeding, a razing
            // and a sale record nothing; no letter, message, follow quota, digest entry or aid attribution.
            s.famineAnnounced = false;
            if (!SimClock.InHistory && s.Active)
            {
                s.recoveryTicks ??= new List<int>();
                int tick = SimClock.TicksAbs;
                if (s.recoveryTicks.Count == 0 || s.recoveryTicks[s.recoveryTicks.Count - 1] != tick)
                {
                    s.recoveryTicks.Add(tick);
                    while (s.recoveryTicks.Count > 4) s.recoveryTicks.RemoveAt(0);
                }
            }
        }
        else if (s.famineDays == 0) s.famineAnnounced = false;
        }

        public static void FactionDay(FactionState fs)
        {
            Faction f = fs.faction;
            Pawn leader = f.leader;
            int id = leader?.thingIDNumber ?? -1;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            // The old ruler's goal is not carried out by the successor: goals are checked only for a known ruler.
            if (leader != null && fs.rulerThingId == id) Rulers.DailyCheck(comp, fs);
            bool succession = fs.lastLeaderThingId >= 0 && leader != null && id != fs.lastLeaderThingId;
            // The house is decided when vanilla picks the leader (TryGenerateNewLeader); here only rulers that came another
            // way, first sight (new factions, old saves) and the chronicle of a new house.
            if (leader != null && fs.houseLeaderId != id) Rulers.Succeed(fs, leader, succession);
            bool newHouse = fs.pendingNewHouse;
            if (newHouse && leader != null)
            {
                fs.pendingNewHouse = false;
                ChronicleEventDef nh = LWChronicleDefOf.LW_NewHouse;
                Log.Record(nh, nh.text.Formatted(fs.house.Named("HOUSE"), f.Name.Named("FACTION"), leader.Name.ToStringFull.Named("NAME"), fs.pendingOldHouse.Named("OLD"),
                    fs.pendingOldGenerations.Named("GENERATIONS")).Resolve(), f);
                LegendRecords.AddRulers(comp, LegendKind.Dynasty, f, detail: fs.house, nameB: fs.pendingOldHouse, outgoingRuler: fs.pendingOutgoing, incomingRuler: fs.pendingIncoming);
                fs.pendingOutgoing = fs.pendingIncoming = null; // the episode is consumed, even when the record came back null (inert, no ids)
            }
            if (succession)
            {
                ChronicleEventDef def = LWChronicleDefOf.LW_LeaderChanged;
                Log.Record(def, def.text.Formatted(f.Name.Named("FACTION"), (fs.lastLeaderName ?? "?").Named("OLD"), leader.Name.ToStringFull.Named("NEW"),
                    f.LeaderTitle.Named("TITLE"), Rulers.HouseLabel(fs).Named("HOUSE")).Resolve(), f, silent: true);
            }
            fs.lastLeaderThingId = id;
            fs.lastLeaderName = leader?.Name?.ToStringFull;
            // A new ruler (or one never seen: old saves, new factions) gets a temperament and a goal, after the succession entry.
            if (leader != null && fs.rulerThingId != id) Rulers.Notify_Leader(comp, fs, leader, succession, newHouse);
            Rulers.AgeStep(comp, fs);
        }
    }
}
