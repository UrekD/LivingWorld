using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class CompatChecks
{
    // Like Simple Warrants, hold a particular target only until TryExecute returns.
    private static class Hunt
    {
        public static bool huntForWarrant;
        internal static Pawn target, pursued;
        internal static int attacks;

        public static void Letter(ref string __result) => __result += " Hunt " + target.ThingID;

        public static void Fighters(List<Pawn> __1)
        {
            if (!__1.Any(p => p.GetLord() != null)) return;
            attacks++;
            pursued = target;
        }
    }

    private static string WarrantHunt()
    {
        Map map = Find.AnyPlayerHomeMap;
        Faction enemy = MfmSender(map);
        Pawn second = map.mapPawns.FreeColonistsSpawned.Skip(1).FirstOrDefault(), made = null;
        IncidentParms Raid() => BridgeChecks.RaidOf(map, enemy, PawnsArrivalModeDefOf.EdgeWalkIn);
        IncidentWorker worker = IncidentDefOf.RaidEnemy.Worker;
        var harmony = new Harmony("urekd.livingworld.test.hunt");
        try
        {
            if (second == null) // an earlier case can leave the colony with one
                GenSpawn.Spawn(second = made = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer), CellFinder.RandomClosewalkCellNear(map.Center, map, 20), map);
            WChk("hunt", !SimpleWarrantsCompat.Bind(typeof(object)) && SimpleWarrantsCompat.Bind(typeof(Hunt)), "hunt flag binding");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_RaidEnemy), "GetLetterText"),
                postfix: new HarmonyMethod(typeof(Hunt), nameof(Hunt.Letter)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(RaidStrategyWorker), "MakeLords"),
                postfix: new HarmonyMethod(typeof(Hunt), nameof(Hunt.Fighters)));
            Hunt.huntForWarrant = true;
            Hunt.target = second;
            Hunt.attacks = 0;
            string text = BridgeChecks.FireAtOnce(map, worker, Raid(), out bool ran);
            WChk("hunt", ran && text?.Contains("Hunt " + second.ThingID) == true && Hunt.attacks == 1 && Hunt.pursued == second,
                "the letter and fighters did not get the second colonist within the hunt");

            Hunt.huntForWarrant = false;
            harmony.UnpatchAll(harmony.Id);
            IncidentParms plain = Raid();
            bool marched = worker.TryExecute(plain);
            var band = RaidBandFor(plain);
            WChk("hunt", marched && band != null, "the next ordinary raid did not march");
            if (band != null) BridgeChecks.RetireBand(map, band);
        }
        finally
        {
            Hunt.huntForWarrant = false;
            Hunt.target = Hunt.pursued = null;
            made?.Destroy();
            harmony.UnpatchAll(harmony.Id);
            SimpleWarrantsCompat.Bind(null);
            SimpleWarrantsCompat.Init();
        }
        return null;
    }
}
