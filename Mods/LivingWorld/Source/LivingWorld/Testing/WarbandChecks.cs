using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>A band crowns a warlord only when it meets both warlord knobs; a tiny raid from a warlord-less town crowns
    /// nobody.</summary>
    public static class WarbandChecks
    {
        public static void Register()
        {
            AutoTest.Checks.Add(TinyRaidNoCrown);
            AutoTest.Checks.Add(RealWarPartyCrowns);
        }

        private static CompSettlementLife WarlordlessHostileTown(LivingWorldComponent comp) =>
            comp.activeSettlements.FirstOrDefault(x => x.Active && x.Settlement != null &&
                x.Settlement.Faction.HostileTo(Faction.OfPlayer) && Figures.FindFor(x.Settlement.ID, FigureRole.Warlord) == null);

        /// <summary>Send a raid of <paramref name="fighters"/> pawns worth <paramref name="points"/> raid points from
        /// <paramref name="home"/> ; returns new warlords crowned, then undoes everything.</summary>
        private static int SendBand(LivingWorldComponent comp, Settlement home, int fighters, float points, int seed)
        {
            Faction f = home.Faction;
            Map map = Neighbourhood.Home;
            if (map == null) return -1;
            using var random = Rand.Block(seed);
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            var pawns = new List<Pawn>();
            for (int i = 0; i < fighters; i++)
            {
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                if (pawn == null) continue;
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                pawns.Add(pawn);
            }
            if (pawns.Count == 0) return -1;
            Lord lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, pawns);
            // points=1 marks the tiny case so the measurement census (which filters points=1) never counts it.
            var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = home.ID,
                originName = home.Label, factionId = f.loadID, partyId = home.ID, points = points };
            HashSet<int> before = comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID).Select(x => x.id).ToHashSet();
            int crowns;
            try
            {
                Figures.Notify_GroupArrived(lord, ctx);
                // Count the crowns now, before the cleanup removes them, so the check sees what arrived.
                crowns = comp.figures.Count(x => x.role == FigureRole.Warlord && x.homeId == home.ID && !before.Contains(x.id));
            }
            finally
            {
                foreach (Figure crowned in comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID && !before.Contains(x.id)).ToList())
                    comp.figures.Remove(crowned);
                foreach (Pawn p in lord.ownedPawns.ToArray())
                {
                    lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                    p.Destroy();
                }
                if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
            return crowns;
        }

        private static IEnumerable<string> TinyRaidNoCrown()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            CompSettlementLife life = WarlordlessHostileTown(comp);
            if (life == null) { Log.Message("[LivingWorld:test] tiny-raid: no warlord-less hostile town in this world; skipped"); yield break; }
            int crowns = SendBand(comp, life.Settlement, 1, 1f, 4101);
            if (crowns < 0) yield break;
            if (crowns > 0)
                yield return $"tiny-raid: a 1-pawn war band from warlord-less town {life.Settlement.Label} crowned a warlord ({crowns})";
            else
                Log.Message($"[LivingWorld:test] tiny-raid: 1-pawn band from {life.Settlement.Label} crowned nobody (good)");
        }

        private static IEnumerable<string> RealWarPartyCrowns()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            CompSettlementLife life = WarlordlessHostileTown(comp);
            if (life == null) { Log.Message("[LivingWorld:test] war-party: no warlord-less hostile town in this world; skipped"); yield break; }
            // A band that meets both knobs must still crown, so the gate never blocks a legitimate war party.
            int crowns = SendBand(comp, life.Settlement, Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4102);
            if (crowns < 0) yield break;
            if (crowns != 1)
                yield return $"war-party: a {Tuning.T.warlordMinFighters}-fighter / {Tuning.T.warlordMinPoints:F0}-point band from {life.Settlement.Label} crowned {crowns} warlords (expected 1)";
            else
                Log.Message($"[LivingWorld:test] war-party: a real war party from {life.Settlement.Label} crowned its warlord (good)");
        }
    }
}
