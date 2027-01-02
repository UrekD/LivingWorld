using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

public static partial class RoadChecks
{
    private static IEnumerable<DropPodIncoming> IncomingPods() =>
        Find.Maps.SelectMany(m => m.listerThings.AllThings.OfType<DropPodIncoming>());

    private static void CheckPod(List<string> bad, string id, HashSet<DropPodIncoming> before, Map expected, int quote)
    {
        var pods = IncomingPods().Except(before).ToList();
        int silver = pods.Sum(p => p.Contents.innerContainer.Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount));
        Chk(bad, id, pods.Count == 1 && pods[0].Map == expected && quote > 0 && silver == quote,
            $"{pods.Count} new pods with {silver} silver, expected {quote} at {expected.Parent.Label}");
    }

    private static void ContractPod(List<string> bad, LivingWorldComponent c, ContractFixture fx)
    {
        const string id = "R-T3e";
        Settlement payer = fx.payer.Settlement;
        PlanetTile at = payer.Tile;
        Map first = Find.Maps.Single(m => m.IsPlayerHome);
        var near = new List<PlanetTile>();
        at.Layer.GetTileNeighbors(at, near);
        PlanetTile tile = near.First(t => !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t)
            && Find.WorldReachability.CanReach(at, t)
            && Find.WorldGrid.ApproxDistanceInTiles(at, t) < Find.WorldGrid.ApproxDistanceInTiles(at, first.Tile));
        var parent = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
        parent.Tile = tile;
        parent.SetFaction(Faction.OfPlayer);
        parent.Name = "Road builders";
        Find.WorldObjects.Add(parent);
        try
        {
            Map second = MapGenerator.GenerateMap(new IntVec3(80, 1, 80), parent, new MapGeneratorDef { genSteps = new List<GenStepDef>() },
                extraInitBeforeContentGen: map =>
                {
                    foreach (IntVec3 cell in map.AllCells) map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
                });
            LongEventDrain.Drain("roads");
            Chk(bad, id, second.IsPlayerHome && first.IsPlayerHome, "two homes needed");
            using var rig = ContractSetup(c, fx);
            List<int> plan = PlanFor(fx);
            int gap = NecessaryGapLink(rig, plan);
            if (gap < 0) { bad.Add("roads R-T3e: no essential gap"); return; }
            for (int i = 0; i + 1 < plan.Count; i++)
                if (i != gap && Roads.RoadBetween(plan[i], plan[i + 1]) == null)
                    rig.Lay(plan[i], plan[i + 1], LWRoadDefOf.DirtRoad, player: false);
            int now = Find.TickManager.TicksGame;
            var contract = RoadContracts.Offer(c, fx.pair, now);
            if (contract == null || contract.gapEdges != 1 || contract.payerTownId != payer.ID)
            {
                bad.Add("roads R-T3e: no one-gap offer from the expected town");
                return;
            }
            int quote = contract.amount, has = quote / 2, paid = RoadContracts.StatPaid; // the payer gives what it has
            var before = IncomingPods().ToHashSet();
            var agree = ContractLetters(contract.id).Single().Choices.First();
            Chk(bad, id, OptionText(agree) == "LW_RoadContract_Agree".Translate().Resolve(), "no agreement option");
            agree.action();
            rig.SetTreasury(payer.Faction, has);
            PlanetTile start = new(plan[gap], at.Layer), end = new(plan[gap + 1], at.Layer);
            rig.Record(plan[gap], plan[gap + 1]);
            using var cars = new Rig();
            var car = cars.Make(start, 2, walksAtNight: true);
            if (car == null || !cars.Job(car, start, end, false, out var job) || !job.Test_CompleteLinkNow())
            {
                bad.Add("roads R-T3e: the caravan could not build the last link");
                return;
            }
            RoadContracts.TickCheck(c);
            Chk(bad, id, contract.phase == RoadContractPhase.Done && contract.paid && contract.edgeCaravans.Single() == car.ID
                && TreasuryOf(c, payer.Faction) == 0 && RoadContracts.StatPaid == paid + 1, "wrong builder, payment or debit");
            CheckPod(bad, id, before, second, has);
            var arrival = IncomingPods().Except(before).Single();
            RoadContracts.Notify_PlayerNewEdge(car, Roads.EdgeKey(plan[gap], plan[gap + 1]));
            RoadContracts.Judge(c, contract, now);
            RoadContracts.TickCheck(c);
            Chk(bad, id, TreasuryOf(c, payer.Faction) == 0 && RoadContracts.StatPaid == paid + 1 && arrival.Spawned, "completion repeated");
            CheckPod(bad, id, before, second, has);
            contractCases++;
        }
        finally
        {
            if (parent.HasMap) Current.Game.DeinitAndRemoveMap(parent.Map, notifyPlayer: false);
            if (parent.Spawned) parent.Destroy();
        }
    }
}
