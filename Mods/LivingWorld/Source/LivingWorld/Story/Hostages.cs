using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>What a prisoner's people value in them: the highest kind held in the colony's cells is the one that counts;
    /// saved by name, append only, the order is the rank.</summary>
    public enum HostageKind : byte { Unknown, None, Warlord, RulerKin, Ruler }

    /// <summary>How a prisoner's record ended; never saved.</summary>
    public enum HostageEnd : byte { Died, Escaped, Joined, Enslaved, Released, Ransomed, Peace, Sold, Lost, HandedOver }

    /// <summary>A warlord, a ruler or their close kin in the colony's cells keeps their town's war bands away, renews the ransom
    /// offer higher each time, brings peace for their return, and in time the town sends a rescue band; one counts per faction.</summary>
    public static class Hostages
    {
        /// <summary>The setting is on and the world is played (not prepared for removal, not in history).</summary>
        public static bool Active => LivingWorldMod.Settings.hostages && EntryAllowed;

        /// <summary>The mod runs in this world and the clock is not in history: what the escape and sale patches need
        /// whatever the setting says.</summary>
        internal static bool EntryAllowed => LivingWorldComponent.Instance is { preparedForRemoval: false, CanAllocate: true } && !LivingWorldMod.PreparingForRemoval && !SimClock.InHistory;

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        // ---- Kinds, custody, who counts ----

        /// <summary>What the prisoner is to their people (pure): the faction's ruler, a close relative of the ruler, a warlord
        /// of the town they came with. Never a minor.</summary>
        public static HostageKind Classify(Pawn p, Faction f, Settlement home)
        {
            if (p == null || f == null || !Figures.Grown(p)) return HostageKind.None;
            Pawn leader = f.leader;
            if (leader == p) return HostageKind.Ruler;
            if (leader != null && p.relations != null && leader.relations != null)
                foreach (PawnRelationDef d in p.GetRelations(leader))
                    if (d == PawnRelationDefOf.Parent || d == PawnRelationDefOf.Child || d == PawnRelationDefOf.Sibling || d == PawnRelationDefOf.HalfSibling || d == PawnRelationDefOf.Spouse)
                        return HostageKind.RulerKin;
            // Not FindFor: the figure may already be Captured by the time the record is made.
            if (home != null && home.Faction == f && Figures.Of(p) is { role: FigureRole.Warlord } fig && fig.homeId == home.ID) return HostageKind.Warlord;
            return HostageKind.None;
        }

        /// <summary>The setting is on and the prisoner is of a kind that can count.</summary>
        internal static bool IsHostage(PrisonerRecord r) => Active && Counts(r.lw_kind);

        private static bool Counts(HostageKind k) => k >= HostageKind.Warlord;

        /// <summary>Alive, the colony's prisoner, and somewhere: on a map, in a caravan or in a pod (not
        /// <c>WorldPawns.GetSituation</c>, which says FactionLeader for a ruler).</summary>
        public static bool InCustody(PrisonerRecord r)
        {
            Pawn p = r?.pawn;
            if (p == null || p.Dead || p.Destroyed || p.Discarded || !p.IsPrisonerOfColony) return false;
            return p.MapHeld != null || p.IsCaravanMember() || PawnUtility.IsTravelingInTransportPodWorldObject(p);
        }

        public static bool OnHomeMap(PrisonerRecord r) => InCustody(r) && r.pawn.MapHeld?.IsPlayerHome == true;

        /// <summary>a ranks before b: the higher kind, then the earlier capture, then the lower pawn id.</summary>
        private static bool Outranks(PrisonerRecord a, PrisonerRecord b)
        {
            if (a.lw_kind != b.lw_kind) return a.lw_kind > b.lw_kind;
            if (a.capturedTick != b.capturedTick) return a.capturedTick < b.capturedTick;
            return a.pawn.thingIDNumber < b.pawn.thingIDNumber;
        }

        /// <summary>The first of the faction's records in custody (<paramref name="assume"/> counted as in custody) that is
        /// not None or Unknown.</summary>
        private static PrisonerRecord Best(LivingWorldComponent comp, Faction f, PrisonerRecord assume)
        {
            PrisonerRecord best = null;
            foreach (PrisonerRecord r in comp.prisoners)
            {
                if (r.factionId != f.loadID || r.pawn == null || !Counts(r.lw_kind) || (r != assume && !InCustody(r))) continue;
                if (best == null || Outranks(r, best)) best = r;
            }
            return best;
        }

        /// <summary>The faction's one hostage that counts (read-only); null with the setting off or the faction defeated.</summary>
        public static PrisonerRecord CountingFor(Faction f)
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || f == null || f.defeated || !Active) return null;
            return Best(comp, f, null);
        }

        /// <summary>The counting record of each faction that has one.</summary>
        public static IEnumerable<PrisonerRecord> Counting()
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || !Active) yield break;
            for (int i = 0; i < comp.prisoners.Count; i++)
            {
                PrisonerRecord r = comp.prisoners[i];
                Faction f = comp.FactionById(r.factionId);
                if (f != null && CountingFor(f) == r) yield return r;
            }
        }

        /// <summary>The record counted (or would have, were it still in custody): what an ending asks.</summary>
        internal static bool WasCounting(PrisonerRecord r, Faction f)
        {
            LivingWorldComponent comp = Comp;
            return comp != null && f != null && !f.defeated && r.pawn != null && Counts(r.lw_kind) && Best(comp, f, r) == r;
        }

        // ---- The shield ----

        /// <summary>The town whose war bands are kept away: the counting hostage's own, while they are in the cells at home
        /// and the town is still the faction's; -1 otherwise.</summary>
        public static int ShieldedHome(Faction f)
        {
            PrisonerRecord c = CountingFor(f);
            if (c == null || !OnHomeMap(c)) return -1;
            return LivingWorldComponent.WorldObjectById(c.homeId) is Settlement s && s.Faction == f ? c.homeId : -1;
        }

        /// <summary>Another active town of the faction can send the band (read-only, no random numbers): what the Region page
        /// and the offer may promise.</summary>
        public static bool ShieldWorks(Faction f)
        {
            int shield = ShieldedHome(f);
            if (shield < 0) return false;
            LivingWorldSettings st = LivingWorldMod.Settings;
            if (!st.raidsAsWarBands || !st.worldParties) return false;
            FactionState fs = Comp.StateFor(f);
            Map map = CountingFor(f).pawn.MapHeld;
            if (fs == null || map == null) return false;
            foreach (CompSettlementLife s in fs.settlements)
                if (s.Active && s.Settlement.ID != shield && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile)) return true;
            return false;
        }

        /// <summary>The faction's queued revenge prefers <paramref name="pref"/>, but that is the shielded town, so it comes from
        /// another; not the hostage's own rescue, not a feud's return, never the test's preferred source.</summary>
        public static bool Diverts(Faction f, Settlement pref, PendingRevenge queued)
        {
            if (queued == null || pref == null || IsRescueFor(queued) || queued.figureId >= 0) return false;
            return pref.ID == ShieldedHome(f);
        }

        public static bool IsRescueFor(PendingRevenge q) => q != null && q.lw_rescuePawn >= 0;

        /// <summary>The name of the hostage a rescue is for ("?" when the record is gone).</summary>
        internal static string NameOf(PendingRevenge q) => RecordByPawnId(Comp, q.lw_rescuePawn)?.name ?? "?";

        private static PrisonerRecord RecordByPawnId(LivingWorldComponent comp, int pawnId)
        {
            if (comp == null || pawnId < 0) return null;
            foreach (PrisonerRecord r in comp.prisoners)
                if (r.pawn != null && r.pawn.thingIDNumber == pawnId) return r;
            return null;
        }

        public static string KindLabel(PrisonerRecord r)
        {
            string of = r.lw_kind == HostageKind.Warlord ? r.homeName : Comp?.FactionById(r.factionId)?.Name;
            return ("LW_HostageKind_" + r.lw_kind).Translate(of ?? "?").Resolve();
        }

        // ---- The offer ----

        /// <summary>What a renewed offer asks relative to the first: 1 + growth per offer already made, capped; 1 unless this
        /// is the counting hostage.</summary>
        public static float RansomFactor(PrisonerRecord r)
        {
            Faction f = Comp?.FactionById(r.factionId);
            if (f == null || CountingFor(f) != r) return 1f;
            LivingWorldTuningDef t = Tuning.T;
            return Mathf.Min(t.hostageRansomMaxFactor, 1f + t.hostageRansomGrowth * r.lw_offers);
        }

        /// <summary>The first offer after three days (as every prisoner's); later ones every 30 days at the cap or <c>hostageOfferDays</c> otherwise, only while
        /// they are at war with the colony (no farming at peace).</summary>
        internal static bool OfferDue(PrisonerRecord r, Faction f, int now)
        {
            Pawn p = r.pawn;
            if (f.defeated || !p.SpawnedOrAnyParentSpawned || p.MapHeld?.IsPlayerHome != true) return false;
            if (!r.offered) return Prisoners.TestOfferNow || now - r.capturedTick >= GenDate.TicksPerDay * Prisoners.OfferAfterDays;
            return r.lw_nextOffer >= 0 && now >= r.lw_nextOffer && f.HostileTo(Faction.OfPlayer);
        }

        internal static void Notify_Offered(PrisonerRecord r, int now, bool capped)
        {
            r.lw_offers++;
            r.lw_nextOffer = now + (capped ? 30 : Tuning.T.hostageOfferDays) * GenDate.TicksPerDay;
            StatOffers++;
        }

        /// <summary>"LW_HostageTaken" for the counting hostage's capture (the message that tells the shield), else null.</summary>
        internal static string CaptureMessageKey(PrisonerRecord r)
        {
            Faction f = Comp?.FactionById(r.factionId);
            return f != null && CountingFor(f) == r ? "LW_HostageTaken" : null;
        }

        /// <summary>Why the prisoner cannot be handed over now (a keyed reason), or null: the letter's captivity, the colony's
        /// prisoner, in the cells at home, not carried, in a casket, a caravan or a pod.</summary>
        public static string ReturnBlocked(Pawn prisoner, int captured)
        {
            PrisonerRecord r = prisoner == null ? null : Prisoners.RecordOf(prisoner);
            if (r == null || prisoner.Dead || !prisoner.IsPrisonerOfColony || (captured >= 0 && r.capturedTick != captured)) return "LW_RansomGone";
            if (Comp.FactionById(r.factionId) is not { defeated: false, def: not null } issuer ||
                !Find.FactionManager.AllFactionsListForReading.Contains(issuer)) return "LW_Audit_Gone";
            if (prisoner.Faction != issuer) return "LW_RansomGone";
            if (!prisoner.Spawned || !prisoner.Map.IsPlayerHome) return "LW_RansomNotHere";
            return null;
        }

        /// <summary>The faction can still be made peaceful with (they are hostile, and nothing holds them there); else why not.</summary>
        public static bool PeaceOpen(Faction f, out string reason)
        {
            reason = null;
            if (f == null || !f.HostileTo(Faction.OfPlayer))
            {
                reason = "LW_HostagePeaceMoot".Translate().Resolve();
                return false;
            }
            if (!f.HasGoodwill || f.def.permanentEnemy || PlayerDiplomacy.PeaceCapped(f))
            {
                reason = "LW_HostagePeaceCapped".Translate().Resolve();
                return false;
            }
            return true;
        }

        /// <summary>Peace for the return of the counting hostage: goodwill to peace, every vendetta of the faction against the
        /// colony called off and the hostage goes home; does nothing when any condition has lapsed.</summary>
        public static void AcceptPeace(Pawn prisoner, int captured)
        {
            LivingWorldComponent comp = Comp;
            PrisonerRecord r = prisoner == null ? null : Prisoners.RecordOf(prisoner);
            Faction f = r == null ? null : comp?.FactionById(r.factionId);
            if (f == null || !Active || ReturnBlocked(prisoner, captured) != null || CountingFor(f)?.pawn != prisoner || !PeaceOpen(f, out _)) return;
            if (!PlayerDiplomacy.MakePeace(comp, f, comp.StateFor(f), 0))
            {
                MessageLines.Send("LW_HostagePeaceBlocked".Translate(f.NameColored.Named("FACTION"), prisoner.Named("PAWN")), prisoner, MessageTypeDefOf.NeutralEvent);
                return;
            }
            StatPeace++;
            TheyRememberCompat.Known(prisoner);
            Settlement town = Prisoners.AskingTown(r, f); // the offer named it, perhaps in place of a home that fell
            Prisoners.Drop(comp, r, f, HostageEnd.Peace);
            Homeward.Part("known person", () => Figures.RegisterOnceHeld(r, f, FigureRole.Returned, entry: r.leftEntry, receivingTown: town)); // before they may be home at once
            Homeward.SendOff(r, f, town, HomewardReason.Peace);
            string home = town != null && town.ID != r.homeId ? town.Label : r.homeName;
            MessageLines.Send("LW_HostagePeaceDone".Translate(f.NameColored.Named("FACTION"), prisoner.Named("PAWN"), home.Named("HOME")), prisoner, MessageTypeDefOf.PositiveEvent);
        }

        // ---- Rescue ----

        /// <summary>When the next rescue band is due: the clock runs from when this hostage began to count, one rescue after
        /// another; -1: none (all sent, not counting, or danger is "as vanilla").</summary>
        public static int NextRescueTick(PrisonerRecord r)
        {
            LivingWorldTuningDef t = Tuning.T;
            if (!Revenge.Allowed || r.lw_since < 0 || r.lw_rescues >= t.hostageRescueMax) return -1;
            return r.lw_since + t.hostageRescueDays * GenDate.TicksPerDay * (r.lw_rescues + 1);
        }

        /// <summary>The first tick at which that band can arrive: once it is due, its raid is still <see cref="Revenge.MinDelayDays"/> days away or
        /// more; -1: none.</summary>
        internal static int EarliestRescueTick(PrisonerRecord r)
        {
            int due = NextRescueTick(r);
            return due < 0 ? -1 : Mathf.Max(due, Find.TickManager.TicksGame) + Revenge.MinDelayDays * GenDate.TicksPerDay;
        }

        /// <summary>A rescue of this hostage waits (not yet queued) or is queued with the storyteller.</summary>
        public static bool RescuePending(PrisonerRecord r)
        {
            if (!Revenge.Allowed || r.pawn == null) return false;
            foreach (PendingRevenge e in Comp.revenge)
                if (e.lw_rescuePawn == r.pawn.thingIDNumber) return true;
            return false;
        }

        /// <summary>At fire time: 1 the hostage is counting and at home (fire on their map), 0 counting but away (try again in
        /// three days), -1 call it off.</summary>
        internal static int RescueCheck(PendingRevenge q, out Map map)
        {
            map = null;
            LivingWorldComponent comp = Comp;
            PrisonerRecord r = RecordByPawnId(comp, q.lw_rescuePawn);
            Faction f = comp.FactionById(q.factionId);
            if (r == null || f == null || r.factionId != q.factionId || CountingFor(f) != r) return -1;
            if (!OnHomeMap(r)) return 0;
            map = r.pawn.MapHeld;
            return 1;
        }

        /// <summary>The rescue went to the storyteller: it counts against the quota and its window opens.</summary>
        internal static void Notify_RescueQueued(int pawnId)
        {
            PrisonerRecord r = RecordByPawnId(Comp, pawnId);
            if (r == null) return;
            r.lw_rescues++;
            r.lw_rescueDue = Find.TickManager.TicksGame;
            StatRescues++;
        }

        // A queued rescue can run immediately without a marching party. Only its worker may supply this ID.
        [System.ThreadStatic] internal static int? DirectRescue;

        internal static void Notify_RaidLordMade(Lord lord, Map map, int rescuePawn)
        {
            try
            {
                if (!Active || lord?.faction == null || map == null) return;
                PrisonerRecord r = CountingFor(lord.faction);
                if (r == null || r.lw_rescueDue < 0 || r.pawn?.thingIDNumber != rescuePawn) return;
                Pawn p = r.pawn;
                if (!p.Spawned || p.Map != map || !PrisonBreakUtility.CanParticipateInPrisonBreak(p)) return;
                r.lw_rescueDue = -1;
                if (!TestBreakoutAlways && !Rand.Chance(Tuning.T.hostageBreakoutChance)) return;
                // Vanilla's prison-break lords are made inside the raid's own lord, not the arriving war band's (its scope is set aside).
                IncidentContext scope = Bridge.Scope;
                Bridge.Scope = null;
                List<Pawn> escaped;
                try
                {
                    escaped = (Breakout ?? DefaultBreakout)(p);
                }
                finally
                {
                    Bridge.Scope = scope;
                }
                if (escaped == null || !escaped.Contains(p)) return;
                StatBreakouts++;
                MessageLines.Send("LW_HostageBreakout".Translate(lord.faction.NameColored.Named("FACTION"), p.Named("PAWN")), p, MessageTypeDefOf.ThreatBig);
            }
            catch (System.Exception e)
            {
                LWLog.Error("hostage breakout: " + e);
            }
        }

        private static List<Pawn> DefaultBreakout(Pawn p)
        {
            PrisonBreakUtility.StartPrisonBreak(p, out string text, out string label, out LetterDef def, out List<Pawn> escaping);
            if (!text.NullOrEmpty()) Find.LetterStack.ReceiveLetter(label, text, def, escaping);
            return escaping ?? new List<Pawn>();
        }

        // ---- Daily ----

        /// <summary>After the prisoners' own day: classify (older saves), start and stop the clocks, schedule rescues, call off
        /// the ones whose hostage stops counting.</summary>
        internal static void DailyCheck(LivingWorldComponent comp)
        {
            if (!EntryAllowed) return;
            LivingWorldTuningDef t = Tuning.T;
            int now = Find.TickManager.TicksGame;
            bool setting = LivingWorldMod.Settings.hostages;
            foreach (PrisonerRecord r in comp.prisoners)
            {
                if (r.lw_kind != HostageKind.Unknown || r.pawn == null || r.pawn.Discarded) continue;
                Faction f = comp.FactionById(r.factionId);
                if (f != null) r.lw_kind = Classify(r.pawn, f, LivingWorldComponent.WorldObjectById(r.homeId) as Settlement);
            }
            int lapse = GenDate.TicksPerDay * 2 + Mathf.RoundToInt(LivingWorldMod.Settings.warBandMaxHours * GenDate.TicksPerHour);
            foreach (PrisonerRecord r in comp.prisoners)
            {
                Faction f = comp.FactionById(r.factionId);
                if (f != null && CountingFor(f) == r)
                {
                    if (r.lw_since < 0) r.lw_since = now;
                    // An older save: no burst of offers.
                    if (r.offered && r.lw_nextOffer < 0) r.lw_nextOffer = now + t.hostageOfferDays * GenDate.TicksPerDay;
                    if (r.lw_rescueDue >= 0 && now - r.lw_rescueDue > lapse) r.lw_rescueDue = -1; // the band was intercepted, or never sent
                    continue;
                }
                r.lw_rescueDue = -1;
                if (setting) r.lw_since = -1;
            }
            // A rescue whose hostage stops counting (released, outranked, the setting off) is called off, pending or queued.
            var calledOff = new List<int>();
            foreach (PendingRevenge e in comp.revenge)
            {
                if (e.lw_rescuePawn < 0) continue;
                PrisonerRecord r = RecordByPawnId(comp, e.lw_rescuePawn);
                Faction f = comp.FactionById(e.factionId);
                if (r == null || f == null || r.factionId != e.factionId || CountingFor(f) != r) calledOff.Add(e.lw_rescuePawn);
            }
            foreach (int pawnId in calledOff) Revenge.CancelRescue(comp, pawnId);
            // The clock ran out: their town comes for them (Revenge's caps may refuse: tomorrow).
            for (int i = 0; i < comp.prisoners.Count; i++)
            {
                PrisonerRecord r = comp.prisoners[i];
                Faction f = comp.FactionById(r.factionId);
                if (f == null || CountingFor(f) != r || !OnHomeMap(r) || !f.HostileTo(Faction.OfPlayer) || RescuePending(r)) continue;
                int due = NextRescueTick(r);
                if (due < 0 || now < due) continue;
                Settlement home = LivingWorldComponent.WorldObjectById(r.homeId) as Settlement;
                if (home == null || home.Faction != f) home = Bridge.NearestSettlement(f, r.pawn.MapHeld.Tile);
                if (home != null) Revenge.ScheduleRescue(f, home.ID, r.pawn.thingIDNumber);
            }
        }

        /// <summary>A record ended (before it is removed): every rescue of the hostage is called off; a dead captive's figure is
        /// dead and a sold or taken one is gone, and so is a freed one who has changed sides; the counting hostage's end is a story.</summary>
        internal static void Notify_Ended(LivingWorldComponent comp, PrisonerRecord r, Faction f, HostageEnd end, ChronicleEntry entry)
        {
            Pawn p = r.pawn;
            if (p != null) Revenge.CancelRescue(comp, p.thingIDNumber);
            bool counting = f != null && Active && WasCounting(r, f);
            Figure fig = p == null ? null : Figures.Of(p);
            if (fig != null)
            {
                if (end == HostageEnd.Died && fig.status == FigureStatus.Captured) fig.status = FigureStatus.Dead;
                else if ((end == HostageEnd.Sold || end == HostageEnd.Lost || end == HostageEnd.HandedOver || end == HostageEnd.Released && p.Faction != f) && (fig.status == FigureStatus.Active || fig.status == FigureStatus.Captured)) fig.status = FigureStatus.Gone;
                Figures.ResetCache();
            }
            if (!counting) return;
            switch (end)
            {
                case HostageEnd.Died:
                    if (r.diedCaptive && entry != null && f.HostileTo(Faction.OfPlayer)
                        && Revenge.Schedule(f, Commissions.IssuerTown(r.homeId, f)?.ID ?? -1, entry.id)
                        && WarDead.For(p) is { captive: true } request && request.factionId == f.loadID
                        && WarDead.BodyOf(request) is Corpse body && body.InnerPawn == p)
                    {
                        request.vendettaCause = entry.id;
                        request.captiveCauseVerified = true;
                    }
                    break;
                case HostageEnd.Escaped:
                    r.leftEntry = Prisoners.Record(comp, LWChronicleDefOf.LW_HostageEscaped, r, f, 0);
                    break;
                case HostageEnd.Sold:
                    Prisoners.Record(comp, LWChronicleDefOf.LW_HostageSold, r, f, 0);
                    Diplomacy.AddGrudge(comp.StateFor(f), Faction.OfPlayer, 25f, "LW_Grudge_HostageSold".Translate(r.name).Resolve());
                    break;
                case HostageEnd.Peace:
                    r.leftEntry = Prisoners.Record(comp, LWChronicleDefOf.LW_HostagePeace, r, f, 0);
                    break;
            }
        }

        internal static void ResetStatics()
        {
            Breakout = null;
            TestBreakoutAlways = false;
            StatOffers = StatRescues = StatBreakouts = StatShieldedRaids = StatPeace = 0;
        }

        /// <summary>Tests: what starts the prison break (default: vanilla's, with its letter) and returns the pawns that escape.</summary>
        internal static System.Func<Pawn, List<Pawn>> Breakout;
        internal static bool TestBreakoutAlways;
        internal static int StatOffers, StatRescues, StatBreakouts, StatShieldedRaids, StatPeace;
    }
}
