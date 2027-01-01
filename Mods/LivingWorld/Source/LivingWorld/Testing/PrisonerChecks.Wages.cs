using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

public static partial class PrisonerChecks
{
    // Use the town of the War plea, with a separate spare adult for each outcome.
    private static void Wages(Map map, Faction friend, int homeId, int outcome)
    {
        const int pay = 200;
        var town = (Settlement)LivingWorldComponent.WorldObjectById(homeId);
        Pawn fighter = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            forceGenerateNewPawn: true, canGeneratePawnRelations: false, fixedBiologicalAge: 25f, mustBeCapableOfViolence: true));
        GenSpawn.Spawn(fighter, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
        int silver = Demands.ColonySilver(map), fights = Mercenaries.StatFights, forced = Mercenaries.TestOutcome;
        var old = fighter.health.hediffSet.hediffs.OfType<Hediff_Injury>().ToList();
        WorldParty party = null;
        void Require(bool ok, string detail)
        {
            if (!ok) problems.Add($"fighter outcome {outcome}: {detail}");
        }
        try
        {
            var offer = new ChoiceLetter_VisitorPlea
            {
                kind = PleaKind.Mercenary, map = map, faction = friend, homeId = homeId, asker = fighter, silver = pay
            };
            var accepted = VisitorPleas.TryAccept(offer);
            party = WorldParty.All.SingleOrDefault(p => p.Passengers.Contains(fighter));
            Require(accepted == OfferResult.Done && party != null && party.pay == pay && !fighter.Spawned, $"offer was {accepted}");
            if (party == null) return;
            var arrive = AccessTools.DeclaredMethod(typeof(WorldParty), "Arrive");
            Mercenaries.TestOutcome = outcome;
            party.Tile = town.Tile;
            arrive.Invoke(party, null);
            float due = party.silver;
            Require(party.phase == PartyPhase.Returning && Mercenaries.StatFights == fights + 1
                && Demands.ColonySilver(map) == silver, "missing battle, early payment or no return");
            Require(outcome == 0 ? due >= 300 && due <= 600 && due % 10 == 0 : due == (outcome == 1 ? 200 : 100), $"travelling with {due}");
            Corpse body = fighter.Corpse;
            if (outcome == 2) Require(fighter.Dead && body != null && party.GetDirectlyHeldThings().Contains(body), "body missing from returning party");
            party.Tile = map.Tile;
            arrive.Invoke(party, null);
            bool Settled() => party.silver == 0 && Demands.ColonySilver(map) == silver + due && Mercenaries.StatFights == fights + 1;
            Require(Settled() && party.Destroyed, $"home with {Demands.ColonySilver(map) - silver} of {due}");
            PlayerDiplomacy.Notify_Home(party);
            Require(Settled(), "retry changed the settlement");
            if (outcome == 2)
                Require(body != null && body.InnerPawn == fighter && body.Spawned && body.Map == map, "wrong or missing body at home");
            else
            {
                var injuries = fighter.health.hediffSet.hediffs.OfType<Hediff_Injury>().Except(old).ToList();
                Require(!fighter.Dead && fighter.Spawned && fighter.Map == map, "fighter missing");
                Require(outcome == 0 ? injuries.Count == 0 : injuries.Count > 0 && injuries.All(h => h.IsTended()), $"new injuries {injuries.Count}, expected treated wounds only for outcome 1");
            }
        }
        finally
        {
            Mercenaries.TestOutcome = forced;
            party?.Disband();
            if (fighter.Spawned) fighter.Destroy();
            if (fighter.Corpse is { Spawned: true } corpse) corpse.Destroy();
        }
    }
}
