using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>A vendetta against the player: a raid from a specific settlement, some days after the offence.</summary>
    public class PendingRevenge : IExposable
    {
        public int factionId = -1;
        public int homeId = -1;
        public int fireTicks;
        public int causeId = -1;
        /// <summary>A blood feud's return raid: the avenger's figure id (cancelled when the feud ends); -1 otherwise.</summary>
        public int figureId = -1;
        /// <summary>Handed to the storyteller's queue; the war band dispatch picks up the home settlement.</summary>
        public bool queued;
        /// <summary>A hostage's rescue (Story/Hostages.cs): the hostage's thingIDNumber; -1 otherwise.</summary>
        public int lw_rescuePawn = -1;

        public void ExposeData()
        {
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref homeId, "home", -1);
            Scribe_Values.Look(ref fireTicks, "fire");
            Scribe_Values.Look(ref causeId, "cause", -1);
            Scribe_Values.Look(ref figureId, "figure", -1);
            Scribe_Values.Look(ref queued, "queued");
            Scribe_Values.Look(ref lw_rescuePawn, "lw_rescue", -1);
        }
    }

    /// <summary>
    /// Sim-native raids at the player come only from causes (a killed warlord, a razed town). They go through the
    /// storyteller's incident queue as RaidEnemy, so they count against its threat pacing like any raid.
    /// </summary>
    public static class Revenge
    {
        public const string QuestTag = "LW_Revenge";
        internal const int MinDelayDays = 5;
        private const int MinGapTicks = GenDate.TicksPerDay * 8;
        public const int MaxPending = 2;
        public const float PointsFactor = 1.1f;

        public static bool Schedule(Faction f, int homeId, int causeId, int figureId = -1)
        {
            if (f == null || f.def.permanentEnemy && !f.HostileTo(Faction.OfPlayer)) return false;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp.revenge.Count >= MaxPending) return false; // a young colony should not face every grudge at once
            foreach (PendingRevenge r in comp.revenge)
                if (r.factionId == f.loadID) return false; // one vendetta per faction at a time
            comp.revenge.Add(new PendingRevenge
            {
                factionId = f.loadID,
                homeId = homeId,
                fireTicks = Find.TickManager.TicksGame + (int)(GenDate.TicksPerDay * Rand.Range((float)MinDelayDays, 12f)),
                causeId = causeId,
                figureId = figureId,
            });
            return true;
        }

        /// <summary>A blood feud ended: its pending return raid is called off, also one already handed to the storyteller.</summary>
        public static void CancelFor(LivingWorldComponent comp, Figure avenger)
        {
            for (int i = comp.revenge.Count - 1; i >= 0; i--)
            {
                PendingRevenge r = comp.revenge[i];
                if (r.figureId != avenger.id) continue;
                comp.revenge.RemoveAt(i);
                if (!r.queued) continue;
                var queue = (List<QueuedIncident>)QueueField.GetValue(Find.Storyteller.incidentQueue);
                // One vendetta per faction at a time (Schedule), so the faction's queued LW_Revenge raid is this one.
                queue.RemoveAll(q => q.FiringIncident?.parms?.questTag == QuestTag && q.FiringIncident.parms.faction?.loadID == r.factionId);
            }
        }

        private static readonly System.Reflection.FieldInfo QueueField = HarmonyLib.AccessTools.Field(typeof(IncidentQueue), "queuedIncidents");

        /// <summary>The home settlement of the faction's queued vendetta (and forget it), or -1.</summary>
        public static int TakeQueuedHome(Faction f) => TakeQueued(f)?.homeId ?? -1;

        /// <summary>A hostage's people come for them (Story/Hostages.cs): a vendetta like any other, tagged with the hostage's pawn id. False when Revenge's caps refuse it.</summary>
        public static bool ScheduleRescue(Faction f, int homeId, int pawnId)
        {
            if (!Schedule(f, homeId, -1)) return false;
            List<PendingRevenge> list = LivingWorldComponent.Instance.revenge;
            list[list.Count - 1].lw_rescuePawn = pawnId; // Schedule appended it
            return true;
        }

        /// <summary>The hostage is gone (or no longer counts): every rescue of theirs is called off, pending or already handed to the storyteller.</summary>
        public static void CancelRescue(LivingWorldComponent comp, int pawnId)
        {
            for (int i = comp.revenge.Count - 1; i >= 0; i--)
            {
                PendingRevenge r = comp.revenge[i];
                if (r.lw_rescuePawn != pawnId) continue;
                comp.revenge.RemoveAt(i);
                if (r.queued) RemoveQueuedRaid(r.factionId);
            }
        }

        /// <summary>The kill that sparked a vendetta was answered: every entry of the faction with this cause is called off, pending or queued (a feud's return or a hostage's rescue is not this).</summary>
        public static bool CancelCause(LivingWorldComponent comp, int factionId, int causeId)
        {
            if (causeId < 0) return false;
            bool any = false;
            for (int i = comp.revenge.Count - 1; i >= 0; i--)
            {
                PendingRevenge r = comp.revenge[i];
                if (r.causeId != causeId || r.factionId != factionId || r.figureId >= 0 || r.lw_rescuePawn >= 0) continue;
                comp.revenge.RemoveAt(i);
                any = true;
                if (r.queued) RemoveQueuedRaid(r.factionId);
            }
            return any;
        }

        /// <summary>Peace: every vendetta of the faction against the colony is called off, pending or queued (a queued raid whose entry is gone too: a failed dispatch is tried again later).</summary>
        public static void CancelAllFor(LivingWorldComponent comp, Faction f)
        {
            comp.revenge.RemoveAll(r => r.factionId == f.loadID);
            RemoveQueuedRaid(f.loadID);
        }

        /// <summary>One vendetta per faction at a time (Schedule), so the faction's queued LW_Revenge raid is the one of the entry just removed.</summary>
        private static void RemoveQueuedRaid(int factionId)
        {
            var queue = (List<QueuedIncident>)QueueField.GetValue(Find.Storyteller.incidentQueue);
            queue.RemoveAll(q => q.FiringIncident?.parms?.questTag == QuestTag && q.FiringIncident.parms.faction?.loadID == factionId);
        }

        /// <summary>The faction's queued vendetta (the war band dispatch reads where from), or null. The entry stays until the raid is consumed (<see cref="Forget"/>): a dispatch that fails leaves the raid in the storyteller's queue to be tried again, and release or peace must still find it.</summary>
        public static PendingRevenge PeekQueued(Faction f)
        {
            foreach (PendingRevenge r in LivingWorldComponent.Instance.revenge)
                if (r.queued && r.factionId == f.loadID) return r;
            return null;
        }

        /// <summary>The queued vendetta's raid was consumed (a war band set out, or vanilla ran it): its entry is spent.</summary>
        public static void Forget(PendingRevenge q)
        {
            if (q != null) LivingWorldComponent.Instance.revenge.Remove(q);
        }

        /// <summary>The faction's queued vendetta, forgotten, or null.</summary>
        public static PendingRevenge TakeQueued(Faction f)
        {
            PendingRevenge q = PeekQueued(f);
            Forget(q);
            return q;
        }

        /// <summary>Vanilla ran a storyteller raid itself (no war band took it): a vendetta's entry is spent with it.</summary>
        public static void Notify_RaidFiredByVanilla(IncidentParms parms, Faction asked)
        {
            if (parms.questTag == QuestTag && asked != null) TakeQueued(asked);
        }

        public static void DailyCheck(LivingWorldComponent comp)
        {
            int now = Find.TickManager.TicksGame;
            for (int i = comp.revenge.Count - 1; i >= 0; i--)
            {
                PendingRevenge r = comp.revenge[i];
                if (r.queued)
                {
                    // The queued raid never came (retry window passed): forget it.
                    if (now - r.fireTicks > GenDate.TicksPerDay * 2) comp.revenge.RemoveAt(i);
                    continue;
                }
                if (now < r.fireTicks || IncidentWorkers.Read(IncidentDefOf.RaidEnemy) == null) continue;
                comp.revenge.RemoveAt(i);
                // A feud's return whose feud has ended meanwhile does not come.
                if (r.figureId >= 0 && Figures.ById(r.figureId) is not { FeudOpen: true }) continue;
                Faction f = comp.FactionById(r.factionId);
                Map map = Neighbourhood.Home;
                // A hostage's rescue goes where the hostage is: dropped when they no longer count, put off while they are on the road.
                if (r.lw_rescuePawn >= 0)
                {
                    int verdict = Hostages.RescueCheck(r, out Map hostageMap);
                    if (verdict < 0) continue;
                    if (verdict == 0)
                    {
                        r.fireTicks = now + GenDate.TicksPerDay * 3;
                        comp.revenge.Add(r);
                        continue;
                    }
                    map = hostageMap;
                }
                if (f == null || f.defeated || map == null || !f.HostileTo(Faction.OfPlayer)) continue;
                // Not on the heels of another big threat.
                if (now - map.StoryState.LastThreatBigTick < MinGapTicks)
                {
                    r.fireTicks = now + GenDate.TicksPerDay * 3;
                    comp.revenge.Add(r);
                    continue;
                }
                IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                parms.faction = f;
                parms.points *= PointsFactor;
                parms.questTag = QuestTag;
                r.queued = true;
                r.fireTicks = now;
                comp.revenge.Add(r);
                Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, now + 10, parms, retryDurationTicks: GenDate.TicksPerDay);
                if (r.lw_rescuePawn >= 0) Hostages.Notify_RescueQueued(r.lw_rescuePawn);
            }
        }
    }
}
