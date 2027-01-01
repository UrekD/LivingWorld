using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// RaidEnemy worker (swapped in by <see cref="Bridge.SwapWorkers"/>): resolves faction, strategy and arrival as
    /// vanilla does, then lets a war band carry the raid from a real settlement. Returns true at dispatch, so the
    /// storyteller counts the threat once; the raid itself runs later through <see cref="ExecuteNow"/>.
    /// </summary>
    public class IncidentWorker_RaidEnemy_LW : IncidentWorker_RaidEnemy
    {
        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            if (parms.questTag == Revenge.QuestTag && !Revenge.Allowed && !Bridge.BypassesDispatch(this, parms)) return false;
            if (!IncidentWorkers.Ready(def, typeof(IncidentWorker_RaidEnemy_LW), this))
            {
                bool plain = base.TryExecuteWorker(parms);
                if (plain && !Bridge.BypassesDispatch(this, parms)) UnmarchedRaids.Report(this, parms, RaidRefusal.WorkerNotReady);
                return plain;
            }
            if (parms.questTag == Revenge.QuestTag && (!Revenge.Live || LivingWorldComponent.Instance.TributeTruce(parms.faction))) return false;
            Faction asked = parms.faction; // a vendetta's raid names its faction; the tribute truce or vanilla may put another in its place
            // What a failed attempt may have resolved for another faction: strategy, arrival and (scaled) points belong to the faction they were picked for.
            RaidStrategyDef strategy = parms.raidStrategy;
            PawnsArrivalModeDef arrival = parms.raidArrivalMode;
            float points = parms.points;
            bool ran = TryExecuteFor(parms, asked);
            // The storyteller tries a failed incident again with these same parms: a vendetta's raid keeps its faction (the queue's entry, release and peace find it by it),
            // and everything resolved with the faction goes back with it, so a retry never pairs one faction with another's strategy.
            if (!ran && parms.questTag == Revenge.QuestTag)
            {
                parms.faction = asked;
                parms.raidStrategy = strategy;
                parms.raidArrivalMode = arrival;
                parms.points = points;
            }
            return ran;
        }

        private bool TryExecuteFor(IncidentParms parms, Faction asked)
        {
            // Tribute was paid: this faction's raids go to someone else for a while (storyteller raids only).
            if (Revenge.Live && !Bridge.BypassesDispatch(this, parms) && !parms.forced && parms.quest == null && parms.faction != null && LivingWorldComponent.Instance.TributeTruce(parms.faction))
                parms.faction = null;
            if (Bridge.BypassesDispatch(this, parms)) return RunVanilla(parms, asked, RaidRefusal.None);
            if (!LivingWorldMod.Settings.raidsAsWarBands) return RunVanilla(parms, asked, RaidRefusal.SettingOff);
            if (SimpleWarrantsCompat.Hunting) return RunVanilla(parms, asked, RaidRefusal.Warrant);
            if (Bridge.TravelTarget(parms) == null) return RunVanilla(parms, asked, RaidRefusal.NoHomeMap);
            using (CeCompat.KeepPoints()) ResolveRaidPoints(parms); // CE's strength scales the raid once, when it arrives
            if (!TryResolveRaidFaction(parms)) return false;
            ResolveRaidStrategy(parms, parms.pawnGroupKind ?? PawnGroupKindDefOf.Combat);
            if (parms.raidArrivalMode == null && !TryResolveRaidArriveMode(parms)) return false;
            // A defeated faction sends no war bands, but quest/dev raids of it still run the vanilla way.
            // A faction Combat Extended has broken raids with nothing: its prefix refuses the vanilla raid, and no band is sent to be refused on arrival.
            if (parms.faction.defeated) return RunVanilla(parms, asked, RaidRefusal.Defeated);
            if (!CeCompat.CanRaid(parms.faction)) return RunVanilla(parms, asked, RaidRefusal.CombatExtended);
            if (Bridge.TryDispatchRaid(def, parms)) return true;
            return RunVanilla(parms, asked, UnmarchedRaids.Refusal);
        }

        /// <summary>The storyteller's raid runs the vanilla way (no war band took it): a vendetta's entry is spent with it. Not for the war band's own arrival (<see cref="ExecuteNow"/>).</summary>
        private bool RunVanilla(IncidentParms parms, Faction asked, RaidRefusal why)
        {
            int lords = HookGuard.BeforeRaid(parms.target as Map);
            bool direct = !Bridge.BypassesDispatch(this, parms);
            int? previous = Hostages.DirectRescue;
            RaidRefusal running = UnmarchedRaids.Running;
            int lettersBefore = Find.LetterStack?.LettersListForReading?.Count ?? 0;
            bool ran;
            try
            {
                if (direct) Hostages.DirectRescue = parms.questTag == Revenge.QuestTag && asked != null
                    ? Revenge.PeekQueued(asked)?.lw_rescuePawn ?? -1 : -1;
                UnmarchedRaids.Running = why;
                ran = base.TryExecuteWorker(parms);
            }
            finally
            {
                Hostages.DirectRescue = previous;
                UnmarchedRaids.Running = running;
            }
            if (ran && direct) UnmarchedRaids.Report(this, parms, why);
            HookGuard.AfterRaid(parms.target as Map, lords);
            if (ran && direct)
            {
                int cause = Revenge.Notify_RaidFiredByVanilla(parms, asked);
                // The raid letter's Why?: the storyteller's, or the world's without a band. Another people than the one asked for does not come for its cause.
                Why.NoteRaidLetters(lettersBefore, parms, parms.faction == asked ? cause : -1);
            }
            return ran;
        }

        protected override string GetLetterText(IncidentParms parms, List<Pawn> pawns)
        {
            string text = base.GetLetterText(parms, pawns);
            return UnmarchedRaids.Sentence(parms, UnmarchedRaids.Running) is { } sentence ? text + "\n\n" + sentence : text;
        }

        /// <summary>The war band reached the colony: the vanilla raid, without storyteller bookkeeping.</summary>
        public bool ExecuteNow(IncidentParms parms)
        {
            int lords = HookGuard.BeforeRaid(parms.target as Map);
            bool ran = base.TryExecuteWorker(parms);
            HookGuard.AfterRaid(parms.target as Map, lords);
            return ran;
        }

        /// <summary>A faction under a tribute truce is never picked for storyteller raids (if nobody else can come, no raid).</summary>
        public override bool FactionCanBeGroupSource(Faction f, IncidentParms parms, bool desperate = false)
        {
            if (!IncidentWorkers.Ready(def, typeof(IncidentWorker_RaidEnemy_LW), this)) return base.FactionCanBeGroupSource(f, parms, desperate);
            if (!CeCompat.CanRaid(f)) return false; // CE would refuse its raid on arrival: the storyteller picks another faction
            if (Revenge.Live && !parms.forced && parms.quest == null && LivingWorldComponent.Instance.TributeTruce(f)) return false;
            return base.FactionCanBeGroupSource(f, parms, desperate);
        }
    }

    /// <summary>VisitorGroup worker (without Hospitality): visitors walk from a friendly settlement to the colony.</summary>
    public class IncidentWorker_VisitorGroup_LW : IncidentWorker_VisitorGroup
    {
        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            if (parms == null) return false;
            if (!IncidentWorkers.Ready(def, typeof(IncidentWorker_VisitorGroup_LW), this)
                || Bridge.BypassesDispatch(this, parms) || Bridge.TravelTarget(parms) == null) return base.TryExecuteWorker(parms);
            return Bridge.TryDispatchVisitors(def, parms) || base.TryExecuteWorker(parms);
        }

        protected override LordJob_VisitColony CreateLordJob(IncidentParms parms, List<Pawn> pawns)
        {
            LordJob_VisitColony job = base.CreateLordJob(parms, pawns);
            Bridge.CaptureCoreJob(this, parms, job, pawns);
            return job;
        }

        protected override void SendLetter(IncidentParms parms, List<Pawn> pawns, Pawn leader, bool traderExists)
        {
            VisitExecution visit = Bridge.ExactVisit(this, parms);
            if (visit == null)
            {
                Letter last = Find.LetterStack.LettersListForReading.LastOrDefault();
                base.SendLetter(parms, pawns, leader, traderExists);
                if (Bridge.Scope is { kind: ContextKind.Visit } from && Reeve.SentBecause(parms, from.originId, from.originName) is { } why
                    && Find.LetterStack.LettersListForReading.LastOrDefault() is StandardLetter letter && letter != last && letter.relatedFaction == parms.faction)
                    letter.Text += "\n\n" + why;
                return;
            }
            if (visit.letterTaken) return;
            visit.letterTaken = true;
            Bridge.TryInviteIntoRoster(visit, pawns);
            List<Pawn> present = pawns?.Where(p => p != null).ToList();
            if (present?.Count > 0)
                Invitations.Present(() => base.SendLetter(parms, present.Count == pawns.Count ? pawns : present, leader, traderExists));
            Bridge.PresentReunion(visit);
        }

        public bool ExecuteNow(IncidentParms parms) => parms != null && base.TryExecuteWorker(parms);
    }

    [HarmonyPatch(typeof(IncidentWorker_VisitorGroup_LW), "TryExecuteWorker")]
    internal static class Patch_CoreInvitationWorker
    {
        internal static readonly System.Reflection.MethodInfo Gate = AccessTools.DeclaredMethod(typeof(Patch_CoreInvitationWorker), nameof(Prefix));

        [HarmonyPriority(Priority.First)]
        private static bool Prefix(IncidentWorker_VisitorGroup_LW __instance, IncidentParms parms, ref bool __result)
        {
            if (parms == null) return false;
            if (!Bridge.TryDispatchInvitation(__instance, parms, out bool dispatched)) return true;
            __result = dispatched;
            return false;
        }
    }

    /// <summary>TraderCaravanArrival worker: the caravan sets out from a friendly settlement and walks to the colony.</summary>
    public class IncidentWorker_TraderCaravanArrival_LW : IncidentWorker_TraderCaravanArrival
    {
        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            if (parms == null || Sides.ShutTo(parms.faction)) return false; // vanilla asks FactionCanBeGroupSource only when it draws the faction itself
            if (!IncidentWorkers.Ready(def, typeof(IncidentWorker_TraderCaravanArrival_LW), this)
                || Bridge.BypassesDispatch(this, parms) || Bridge.TravelTarget(parms) is not Map home) return base.TryExecuteWorker(parms);
            if (def == IncidentDefOf.TraderCaravanArrival && Locality.OpenChoice(parms, LWPartyDefOf.LW_Merchants))
            {
                // NeutralGroup resolves the entry cell BEFORE drawing a faction. A failed entry costs no
                // faction draw. With both fields filled, vanilla continues with trader kind and points.
                PreferOpenEntry(parms, home);
                if (!parms.spawnCenter.IsValid && !RCellFinder.TryFindRandomPawnEntryCell(out parms.spawnCenter, home, CellFinder.EdgeRoadChance_Neutral))
                    return false;
                List<Faction> candidates = TraderCandidates(parms);
                // A merchant with an open order for the colony is not passed over: such a faction sends from the merchant's own town.
                if (Reeve.TiedTown(parms, home, traders: true, s => candidates.Contains(s.Faction) && (PurchaseOrders.OriginFor(s.Faction, home) ?? s) == s) is { } tied)
                {
                    if (Testing.ReeveCensus.Enabled) Testing.ReeveCensus.Choosing(candidates.Count, null);
                    parms.faction = tied.Faction;
                    return Bridge.WithPreferred(Bridge.PreferredTradeSource, def, parms, tied.Faction, tied.ID, () => Send(parms));
                }
                if (!Locality.TryPick(candidates, home, parms, ContextKind.Trade, out parms.faction)) return false;
            }
            return Send(parms);
        }

        protected override bool TryResolveParmsGeneral(IncidentParms parms)
        {
            if (parms.target is Map map) PreferOpenEntry(parms, map);
            return base.TryResolveParmsGeneral(parms);
        }

        /// <summary>The game also lets a caravan in at a walled pocket of the edge, where the traders find no place to wait: they get no lord and the
        /// caravan counts as not come. An entry on open ground first (60 cells outdoors, its own measure of a place to wait); without one the game's own choice.</summary>
        private static void PreferOpenEntry(IncidentParms parms, Map map)
        {
            if (!parms.spawnCenter.IsValid && RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 cell, map, CellFinder.EdgeRoadChance_Neutral,
                extraValidator: c => c.GetDistrict(map) is { CellCount: >= 60 } district && district.Room.PsychologicallyOutdoors))
                parms.spawnCenter = cell;
        }

        private bool Send(IncidentParms parms) =>
            TryResolveParms(parms) && (Bridge.TryDispatchTraders(def, parms) || Bridge.RunDirectTrade(def, parms, () => base.TryExecuteWorker(parms)));

        internal List<Faction> TraderCandidates(IncidentParms parms)
        {
            var candidates = CandidateFactions(parms).ToList();
            return candidates.Count > 0 ? candidates : CandidateFactions(parms, desperate: true).ToList();
        }

        public bool ExecuteNow(IncidentParms parms) => !Sides.ShutTo(parms?.faction) && base.TryExecuteWorker(parms);
    }
}
