using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class BridgeChecks
{
    internal static void RoundsInvitedRelative()
    {
        var setup = new InviteCaseResult();
        int returns = Bridge.StatReturns;
        using var returnCounter = new ReturnCounterGuard();
        RoundsChecks.StopFixture stopFixture = null;
        try
        {
            using (var f = new InviteFixture())
            {
            if (!f.SetUp(setup))
            {
                string why = string.Join("; ", setup.errors.Concat(setup.missing));
                if (setup.errors.Count > 0)
                    throw new InvalidOperationException("invited-relative fixture setup failed: " + why);
                throw new InvalidOperationException("SKIP invited-relative fixture: " + why);
            }
            stopFixture = new RoundsChecks.StopFixture(f.map, f.town);
            LivingWorldMod.Settings.npcVisitors = true;
            void Check(bool condition, string message)
            {
                if (!condition) throw new InvalidOperationException(message);
            }

            WorldParty dispatched = f.DispatchFixture();
            Check(dispatched != null, "the real invitation did not dispatch a party");
            f.ClearFireCaches();
            dispatched.deferredParms.storeGeneratedNeutralPawns = new List<Pawn> { f.child };
            int came = Invitations.StatCame, arrived = Bridge.StatVisitsArrived, kinVisits = Kin.StatVisits;
            RunVisit(dispatched);
            Check(Invitations.Current == null, "the real invitation is still open after its arrival");
            Check(f.parent != null && f.parent.Spawned && f.parent.Map == f.child.Map,
                "the invited relative did not arrive at the colonist's map");
            Lord lord = f.parent.GetLord();
            Check(lord != null && lord.ownedPawns.Contains(f.parent), "the invited relative is not in the real visit lord");
            Check(dispatched.Destroyed, "the dispatched invitation party did not finish its arrival");
            Check(Invitations.StatCame == came + 1 && Kin.StatVisits == kinVisits + 1
                && Bridge.StatVisitsArrived == arrived + 1,
                $"the real invitation did not pay off exactly once (came {came} -> {Invitations.StatCame}, kin {kinVisits} -> {Kin.StatVisits}, arrivals {arrived} -> {Bridge.StatVisitsArrived})");

            IncidentContext visitContext = Bridge.ContextOf(lord);
            Check(visitContext != null, "the real invitation lord has no visit context");
            List<Pawn> roster = lord.ownedPawns.ToList();
            var launches = new List<(IncidentContext context, WorldParty party)>();
            var observer = Bridge.ObserveVisitReturn;
            Bridge.ObserveVisitReturn = (ctx, party) => launches.Add((ctx, party));
            int kinAfter = Kin.StatVisits, cameAfter = Invitations.StatCame;
            int figureVisits = f.figure.visits;
            RoundsChecks.StopCounts stopCounts = RoundsChecks.StopCountsNow();
            try
            {
                foreach (Pawn pawn in roster)
                    pawn.ExitMap(false, Rot4.Invalid);
            }
            finally
            {
                Bridge.ObserveVisitReturn = observer;
            }

            Check(!f.parent.Spawned && Find.WorldPawns.Contains(f.parent) && f.parent.GetLord() == null,
                "the invited relative did not leave the map into world custody");
            Check(visitContext.pawnsExited == roster.Count && !f.comp.contexts.Contains(visitContext),
                $"the real visit did not exit its whole group once ({visitContext.pawnsExited} of {roster.Count})");
            Check(Bridge.StatReturns == returns + 1,
                $"the relative's group did not settle exactly once ({returns} -> {Bridge.StatReturns})");
            Check(Kin.StatVisits == kinAfter && Invitations.StatCame == cameAfter && f.figure.visits == figureVisits,
                "leaving the map paid the invited reunion a second time");
            Check(launches.Count == 1 && launches[0].context == visitContext
                && launches[0].context.partyId == dispatched.ID,
                "the invited relative's return did not reuse the real invitation context");

            WorldParty returned = launches.Count == 1 ? launches[0].party : null;
            Check(returned != null && returned.kind == LWPartyDefOf.LW_Visitors && returned.Origin == f.town.Settlement,
                "the relative's return did not produce one visitor party from the real invitation");
            Check(!returned.NpcVisitStop && returned.lw_stopsLeft == 0 && returned.phase == PartyPhase.Returning
                && RoundsChecks.StopCountsNow() == stopCounts, "the invited group took or rolled for an extra stop");
            returned.Tile = f.town.Settlement.Tile;
            for (int i = 0; i < 12 && !returned.Destroyed; i++) returned.StepForTest();
            Check(returned.Destroyed, "the relative's return party never came home");
            Check(Bridge.StatReturns == returns + 1 && Kin.StatVisits == kinAfter
                && Invitations.StatCame == cameAfter && f.figure.visits == figureVisits
                && !f.parent.Spawned && Find.WorldPawns.Contains(f.parent),
                "the relative was counted or moved a second time on the way home");
            }
        }
        finally { stopFixture?.Dispose(); }
    }

    private sealed class ReturnCounterGuard : IDisposable
    {
        private readonly int value = Bridge.StatReturns;

        public void Dispose() => Bridge.StatReturns = value;
    }
}
