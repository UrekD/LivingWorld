using System.Collections.Generic;
using System.Linq;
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
        internal bool rescueCounted;
        /// <summary>A hostage's rescue (Story/Hostages.cs): the hostage's thingIDNumber; -1 otherwise.</summary>
        public int lw_rescuePawn = -1;
        /// <summary>The reprisal for a tribute that was not paid (Story/Demands.cs).</summary>
        public bool lw_tribute;
        // The Why? of the raid (Story/Why.cs), kept here from the moment it was decided until a band carries it: when it was scheduled, for when,
        // how often a truce or the storyteller's pacing put it off, and the ruler's vow it serves (the ruler's name then, and since when).
        public int lw_scheduledTick = -1, lw_firstFire = -1, lw_deferTruce, lw_deferPacing, lw_vowSince = -1;
        public string lw_vowRuler;

        public void ExposeData()
        {
            Scribe_Values.Look(ref lw_scheduledTick, "lw_whyAt", -1);
            Scribe_Values.Look(ref lw_firstFire, "lw_whyFire", -1);
            Scribe_Values.Look(ref lw_deferTruce, "lw_whyTruce", 0);
            Scribe_Values.Look(ref lw_deferPacing, "lw_whyPacing", 0);
            Scribe_Values.Look(ref lw_vowSince, "lw_whyVow", -1);
            Scribe_Values.Look(ref lw_vowRuler, "lw_whyRuler");
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref homeId, "home", -1);
            Scribe_Values.Look(ref fireTicks, "fire");
            Scribe_Values.Look(ref causeId, "cause", -1);
            Scribe_Values.Look(ref figureId, "figure", -1);
            Scribe_Values.Look(ref queued, "queued");
            Scribe_Values.Look(ref lw_rescuePawn, "lw_rescue", -1);
            Scribe_Values.Look(ref rescueCounted, "lw_rescueCounted", false);
            Scribe_Values.Look(ref lw_tribute, "lw_tribute", false);
        }
    }

    /// <summary>
    /// Sim-native raids at the player come only from causes (a killed warlord, a razed town). They go through the
    /// storyteller's incident queue as RaidEnemy, so they count against its threat pacing like any raid.
    /// </summary>
    public static class Revenge
    {
        public const string QuestTag = "LW_Revenge";
        /// <summary>The tag of a marching raid that is a feud's return: the avenger's figure id follows. Vanilla saves it with the raid; it is taken off before the raid runs.</summary>
        private const string ReturnTag = QuestTag + ":";
        private const string RescueTag = QuestTag + "/rescue/";
        internal const int MinDelayDays = 5;
        private const int MinGapTicks = GenDate.TicksPerDay * 8;
        public const int MaxPending = 2;
        public const float PointsFactor = 1.1f;

        internal static bool Live => LivingWorldComponent.Instance is { CanAllocate: true, preparedForRemoval: false, historyFailed: false }
            && !LivingWorldMod.PreparingForRemoval;

        /// <summary>The world may send raids of its own (setting "Danger from the world").</summary>
        internal static bool Allowed => LivingWorldMod.Settings.AddsDanger && Find.Storyteller.difficulty.allowBigThreats;

        internal static void DangerChanged()
        {
            if (Current.ProgramState == ProgramState.Playing && Live) ReconcileDanger(LivingWorldComponent.Instance);
        }

        private static bool Tagged(QueuedIncident q) => q?.FiringIncident?.def == IncidentDefOf.RaidEnemy
            && q?.FiringIncident?.parms?.questTag == QuestTag;

        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (Find.Storyteller?.incidentQueue is { } queue)
                ((List<QueuedIncident>)QueueField.GetValue(queue)).RemoveAll(Tagged);
            comp.revenge.Clear();
            foreach (var prisoner in comp.prisoners) prisoner.lw_rescueDue = -1;
            Feuds.Hunters.Clear();
        }

        private static readonly HarmonyLib.AccessTools.FieldRef<LivingWorldComponent, Dictionary<int, int>> Truces =
            HarmonyLib.AccessTools.FieldRefAccess<LivingWorldComponent, Dictionary<int, int>>("tributeTruces");

        internal static void ReconcileTruces(LivingWorldComponent comp)
        {
            if (!Live || comp != LivingWorldComponent.Instance) return;
            foreach (var pair in Truces(comp))
                if (pair.Value > Find.TickManager.TicksGame) DeferForTruce(comp, comp.FactionById(pair.Key), pair.Value);
        }

        internal static void DeferForTruce(LivingWorldComponent comp, Faction f, int until)
        {
            if (!Live || comp != LivingWorldComponent.Instance || f == null || until <= Find.TickManager.TicksGame) return;
            WithdrawQueued(comp, f.loadID);
            foreach (var r in comp.revenge)
            {
                if (r.factionId != f.loadID) continue;
                r.queued = false;
                if (until > r.fireTicks) r.lw_deferTruce++;
                r.fireTicks = System.Math.Max(until, r.fireTicks);
            }
        }

        private static void WithdrawQueued(LivingWorldComponent comp, int factionId)
        {
            int withdrawn = RemoveQueuedRaid(factionId);
            int queued = comp.revenge.Count(r => r.factionId == factionId && r.queued);
            foreach (var r in comp.revenge)
            {
                if (r.factionId == factionId && r.queued && r.lw_rescuePawn >= 0)
                {
                    var records = comp.prisoners.Where(x => x.pawn?.thingIDNumber == r.lw_rescuePawn && x.factionId == r.factionId).ToList();
                    if (withdrawn == 1 && queued == 1 && records.Count == 1 && !r.rescueCounted
                        && records[0].lw_rescues > 0 && records[0].lw_rescueDue == r.fireTicks && r.fireTicks >= 0)
                    {
                        records[0].lw_rescues--;
                        records[0].lw_rescueDue = -1;
                    }
                    else r.rescueCounted = true;
                }
            }
        }

        internal static bool CanSchedule(Faction f)
        {
            if (!Live || !Allowed || f == null || f.def.permanentEnemy && !f.HostileTo(Faction.OfPlayer)) return false;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp.revenge.Count >= MaxPending) return false; // a young colony should not face every grudge at once
            foreach (PendingRevenge r in comp.revenge)
                if (r.factionId == f.loadID) return false; // one vendetta per faction at a time
            return true;
        }

        public static bool Schedule(Faction f, int homeId, int causeId, int figureId = -1)
        {
            if (!CanSchedule(f)) return false;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int now = Find.TickManager.TicksGame;
            var pending = new PendingRevenge
            {
                factionId = f.loadID,
                homeId = homeId,
                fireTicks = now + (int)(GenDate.TicksPerDay * Rand.Range((float)MinDelayDays, 12f)),
                causeId = causeId,
                figureId = figureId,
            };
            // The Why? facts of the raid, set after the draw: the decision's moment and the date it gave (Story/Why.cs).
            pending.lw_scheduledTick = now;
            pending.lw_firstFire = pending.fireTicks;
            comp.revenge.Add(pending);
            Demands.WithdrawTribute(onlyUnbacked: true);
            return true;
        }

        /// <summary>The vendetta just scheduled (Rulers.DailyCheck) serves the ruler's vow against the colony: the Why? names the vow, its date and the ruler.</summary>
        internal static void MarkVow(int vowSince, string ruler)
        {
            List<PendingRevenge> list = LivingWorldComponent.Instance.revenge;
            if (list.Count == 0) return;
            PendingRevenge last = list[list.Count - 1]; // Schedule appended it
            last.lw_vowSince = vowSince;
            last.lw_vowRuler = ruler;
        }

        /// <summary>
        /// The Why? of the band that carries this vendetta, from what <see cref="Schedule"/> and the deferrals kept on it (never from the day's
        /// state): the deed it answers, the vow, rescue or tribute it serves, its avenger, the town, when it was decided and for when, the deferrals.
        /// In order of weight: the cap keeps the first ones.
        /// </summary>
        internal static void Explain(WhyDraft why, PendingRevenge q, bool led)
        {
            if (q.causeId >= 0) why.Add(WhyKind.Cause, q.causeId);
            if (q.lw_vowSince != -1) why.Add(WhyKind.Vow, Faction.OfPlayer.loadID, q.lw_vowSince, (byte)RulerGoalKind.Avenge, q.lw_vowRuler);
            else if (q.lw_rescuePawn >= 0) why.Add(WhyKind.Rescue, name: Hostages.NameOf(q));
            else if (q.lw_tribute) why.Add(WhyKind.Tribute);
            if (led && q.figureId >= 0 && Figures.ById(q.figureId) is Figure avenger) why.Add(WhyKind.Avenger, avenger.id, name: avenger.name);
            if (q.lw_scheduledTick != -1 && q.lw_firstFire != -1)
                why.Add(WhyKind.Scheduled, b: q.lw_scheduledTick, v: (q.lw_firstFire - q.lw_scheduledTick) / (float)GenDate.TicksPerDay);
            if (q.lw_deferTruce > 0) why.Add(WhyKind.Deferred, 1, v: q.lw_deferTruce);
            if (q.lw_deferPacing > 0) why.Add(WhyKind.Deferred, 2, v: q.lw_deferPacing);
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
                queue.RemoveAll(q => Tagged(q) && q.FiringIncident.parms.faction?.loadID == r.factionId);
            }
            // A band already on the road marches on, but it has no return to give back any more.
            foreach (WorldParty p in WorldParty.All)
                if (p.deferredParms?.questTag == ReturnTag + avenger.id) p.deferredParms.questTag = QuestTag;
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

        /// <summary>The reprisal for a refused tribute: a vendetta like any other, but its letter names the tribute. False when Revenge's caps refuse it.</summary>
        internal static bool ScheduleReprisal(Faction f, int homeId)
        {
            if (!Schedule(f, homeId, -1)) return false;
            List<PendingRevenge> list = LivingWorldComponent.Instance.revenge;
            list[list.Count - 1].lw_tribute = true; // Schedule appended it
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
            for (int i = comp.revenge.Count - 1; i >= 0; i--)
            {
                PendingRevenge r = comp.revenge[i];
                if (r.factionId != f.loadID) continue;
                comp.revenge.RemoveAt(i);
                ReturnUnspent(r.figureId); // the oath outlives the peace
            }
            RemoveQueuedRaid(f.loadID);
        }

        /// <summary>Danger was set to "as vanilla": every raid of the world's own that has not set out is called off. A band on the road marches on.</summary>
        internal static void ReconcileDanger(LivingWorldComponent comp)
        {
            if (Allowed) return;
            Demands.WithdrawTribute();
            foreach (var r in comp.revenge)
                if (r.queued && r.lw_rescuePawn >= 0) WithdrawQueued(comp, r.factionId);
            var queue = (List<QueuedIncident>)QueueField.GetValue(Find.Storyteller.incidentQueue);
            queue.RemoveAll(Tagged);
            for (int i = comp.revenge.Count - 1; i >= 0; i--)
            {
                PendingRevenge r = comp.revenge[i];
                comp.revenge.RemoveAt(i);
                ReturnUnspent(r.figureId);
            }
        }

        /// <summary>One vendetta per faction at a time (Schedule), so the faction's queued LW_Revenge raid is the one of the entry just removed.</summary>
        private static int RemoveQueuedRaid(int factionId)
        {
            var queue = (List<QueuedIncident>)QueueField.GetValue(Find.Storyteller.incidentQueue);
            return queue.RemoveAll(q => Tagged(q) && q.FiringIncident.parms.faction?.loadID == factionId);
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

        /// <summary>Vanilla ran a storyteller raid itself (no war band took it): it cannot have brought the avenger. Returns the chronicle entry the vendetta answered, or -1.</summary>
        public static int Notify_RaidFiredByVanilla(IncidentParms parms, Faction asked)
        {
            if (parms.questTag != QuestTag || asked == null || TakeQueued(asked) is not PendingRevenge r) return -1;
            SettleReturn(r.figureId, null);
            return r.causeId;
        }

        /// <summary>The queued vendetta's band set out. A feud's return is marked on its raid until it is settled (<see cref="TakeReturn"/>); one that left without the avenger is given back at once.</summary>
        internal static void Notify_BandLeft(PendingRevenge q, IncidentParms parms, bool avengerAboard)
        {
            if (Hostages.IsRescueFor(q)) parms.questTag = RescueTag + q.lw_rescuePawn;
            if (q == null || q.figureId < 0 || !LivingWorldMod.Settings.figures) return;
            if (avengerAboard) parms.questTag = ReturnTag + q.figureId;
            else ReturnUnspent(q.figureId);
        }

        internal static int TakeRescue(IncidentParms parms)
        {
            if (parms.questTag?.StartsWith(RescueTag, System.StringComparison.Ordinal) != true) return -1;
            string id = parms.questTag.Substring(RescueTag.Length);
            parms.questTag = QuestTag;
            return int.TryParse(id, out int pawnId) ? pawnId : -1;
        }

        /// <summary>Whose return this raid is (figure id), or -1. The mark comes off, so a return is settled once.</summary>
        internal static int TakeReturn(IncidentParms parms)
        {
            if (parms?.questTag == null || !parms.questTag.StartsWith(ReturnTag, System.StringComparison.Ordinal)) return -1;
            string id = parms.questTag.Substring(ReturnTag.Length);
            parms.questTag = QuestTag;
            return int.TryParse(id, out int figureId) ? figureId : -1;
        }

        /// <summary>A feud's return is over: spent if the avenger stands on the raid's map, else given back (too few fighters, no raid, called off: map null). With notable people off nobody ever leads, so
        /// the return counts as it is.</summary>
        internal static void SettleReturn(int figureId, Map map)
        {
            if (figureId < 0 || !LivingWorldMod.Settings.figures) return;
            if (Figures.ById(figureId)?.pawn is { Spawned: true } pawn && pawn.Map == map) return;
            ReturnUnspent(figureId);
        }

        /// <summary>Tests: the points a vendetta's raid gets, instead of the colony's.</summary>
        internal static float? TestPoints;

        private static float RaidPoints(Map map, Faction f) => TestPoints
            ?? System.Math.Max(StorytellerUtility.DefaultThreatPointsNow(map) * PointsFactor, f.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat));

        /// <summary>A feud's return that did not set out is not spent.</summary>
        private static void GiveBack(PendingRevenge r)
        {
            if (r.figureId >= 0 && Figures.ById(r.figureId) is { FeudOpen: true, feudReturns: > 0 } avenger) avenger.feudReturns--;
        }

        /// <summary>As <see cref="GiveBack"/>, for a return that was already with the storyteller or on the road: the next one is <see cref="Feuds.ReturnDays"/> days from now, so raids do not follow each other. An avenger
        /// who cannot come at all spends it: a feud must not send raids for ever that the player can never end.</summary>
        private static void ReturnUnspent(int figureId)
        {
            if (figureId < 0 || Figures.ById(figureId) is not { FeudOpen: true, feudReturns: > 0 } avenger || !CanCome(avenger)) return;
            avenger.feudReturns--;
            avenger.swornTick = Find.TickManager.TicksGame - GenDate.TicksPerDay * Feuds.ReturnDays * avenger.feudReturns;
        }

        /// <summary>Whether the avenger could lead a band here: bands march, and their own town stands and has a way to the colony (as <see cref="Bridge.TryDispatchRaid"/> asks).</summary>
        private static bool CanCome(Figure avenger) =>
            LivingWorldMod.Settings.raidsAsWarBands && LivingWorldMod.Settings.worldParties
            && LivingWorldComponent.WorldObjectById(avenger.homeId) is Settlement home && home.Faction?.loadID == avenger.factionId
            && home.GetComponent<CompSettlementLife>()?.Active == true
            && (Neighbourhood.Home is not Map map || Find.WorldReachability.CanReach(home.Tile, map.Tile));

        /// <summary>A raid on the colony would now be big enough for a warlord to lead it.</summary>
        internal static bool WarlordSized(Faction f) => Neighbourhood.Home is Map map && RaidPoints(map, f) >= Tuning.T.warlordMinPoints;

        public static void DailyCheck(LivingWorldComponent comp)
        {
            if (!Live) return;
            if (!Allowed)
            {
                ReconcileDanger(comp);
                return;
            }
            ReconcileTruces(comp);
            int now = Find.TickManager.TicksGame;
            for (int i = comp.revenge.Count - 1; i >= 0; i--)
            {
                PendingRevenge r = comp.revenge[i];
                if (r.queued)
                {
                    // The queued raid never came (retry window passed): forget it.
                    if (now - r.fireTicks > GenDate.TicksPerDay * 2)
                    {
                        comp.revenge.RemoveAt(i);
                        ReturnUnspent(r.figureId);
                    }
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
                if (f == null || f.defeated || map == null || !f.HostileTo(Faction.OfPlayer))
                {
                    GiveBack(r);
                    continue;
                }
                float points = RaidPoints(map, f);
                // An avenger leads no small raid: the return is given back and waits for a proper war band.
                if (r.figureId >= 0 && points < Tuning.T.warlordMinPoints)
                {
                    GiveBack(r);
                    continue;
                }
                // The storyteller records the gap only on success. Its queue holds the home until then or retry expiry.
                var queue = (List<QueuedIncident>)QueueField.GetValue(Find.Storyteller.incidentQueue);
                if (now - map.StoryState.LastThreatBigTick < MinGapTicks
                    || queue.Any(q => Tagged(q) && q.FiringIncident.parms.target == map))
                {
                    r.fireTicks = now + GenDate.TicksPerDay * 3;
                    r.lw_deferPacing++;
                    comp.revenge.Add(r);
                    continue;
                }
                IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                parms.faction = f;
                parms.points = points;
                parms.questTag = QuestTag;
                r.queued = true;
                r.fireTicks = now;
                comp.revenge.Add(r);
                Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, now + 10, parms, retryDurationTicks: GenDate.TicksPerDay);
                if (r.lw_rescuePawn >= 0 && !r.rescueCounted) Hostages.Notify_RescueQueued(r.lw_rescuePawn);
            }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Page_SelectStorytellerInGame), nameof(Page_SelectStorytellerInGame.PreClose))]
    internal static class Patch_StorytellerDanger
    {
        private static void Postfix() => Revenge.DangerChanged();
    }
}
