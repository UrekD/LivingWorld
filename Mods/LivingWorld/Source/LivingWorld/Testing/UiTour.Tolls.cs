using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static void AddTollPages()
    {
        Recent("toll-silver", p => TollQuestionPage(p, false));
        Recent("toll-goods", p => TollQuestionPage(p, true));
        Recent("toll-route", TollRoutePage);
        Recent("toll-packing", TollPackingPage);
        Recent("toll-quote", p =>
        {
            var (camp, caravan, demand) = TollParty(p, false);
            InspectWorld(p, camp, quoteFor: caravan);
            p.Need("LW_Toll_Quote".Translate(caravan.Label.Named("CARAVAN"), demand.Cost.Named("TOLL")).Resolve());
        });
    }

    private static WorldParty TollCamp(TourPage p)
    {
        var settings = LivingWorldMod.Stored;
        var difficulty = Find.Storyteller.difficulty;
        var play = Find.PlaySettings;
        var saved = (settings.banditCampFrequency, settings.worldParties, difficulty.allowBigThreats,
            play.showImportantExpandingIcons, Neighbourhood.TestSettledIn, Tolls.StatPacks);
        p.Undo(() => (settings.banditCampFrequency, settings.worldParties, difficulty.allowBigThreats,
            play.showImportantExpandingIcons, Neighbourhood.TestSettledIn, Tolls.StatPacks) = saved);
        settings.banditCampFrequency = 1f;
        settings.worldParties = difficulty.allowBigThreats = play.showImportantExpandingIcons = Neighbourhood.TestSettledIn = true;
        foreach (string field in new[] { "drawn", "drawnUntil", "StatWarned", "LastWarning" })
        {
            var slot = AccessTools.Field(typeof(TollWarnings), field);
            object value = slot.GetValue(null);
            p.Undo(() => slot.SetValue(null, value));
        }
        var home = Neighbourhood.Home.Tile;
        var tiles = new List<PlanetTile>();
        Territory.PassableWithin(home, 8, tiles);
        var tile = tiles.First(t => Camps.TileOk(t) && Find.WorldGrid.ApproxDistanceInTiles(home, t) >= 2f
            && Find.WorldReachability.CanReach(home, t));
        var origin = LivingWorldComponent.Instance.activeSettlements.First(s => s.Active && Camps.Eligible(s.Settlement.Faction)).Settlement;
        // Already camping. Begin would also ambush passing merchants and announce the camp.
        var band = (WorldParty)WorldObjectMaker.MakeWorldObject(LWPartyDefOf.LW_Party);
        band.kind = LWPartyDefOf.LW_WarBand;
        band.SetFaction(origin.Faction);
        band.originId = origin.ID;
        band.originName = origin.Label;
        band.Tile = band.destinationTile = tile;
        band.cargo = new float[Commodities.Count];
        band.mission = Camps.Camp;
        band.strength = band.strengthPaid = 200f;
        band.campSeenTick = GenTicks.TicksGame;
        band.campUntilTick = GenTicks.TicksGame + 3 * GenDate.TicksPerDay;
        p.Undo(() => { if (band.Spawned) band.Destroy(); });
        Find.WorldObjects.Add(band);
        Tolls.CampSetUp(band);
        AccessTools.Method(typeof(Camps), "InvalidateLive").Invoke(null, null);
        return band;
    }

    private static (WorldParty camp, Caravan caravan, Tolls.Demand demand) TollParty(TourPage p, bool goods)
    {
        var camp = TollCamp(p);
        var adjacent = new List<PlanetTile>();
        camp.Tile.Layer.GetTileNeighbors(camp.Tile, adjacent);
        var at = adjacent.First(t => Sieges.CampOk(t, camp.Tile.Layer) && Find.WorldReachability.CanReach(t, camp.Tile));
        var caravan = TourCaravan(p, at, goods ? ThingDefOf.Gold : ThingDefOf.Silver, goods ? 50 : 700);
        if (Tolls.Judge(caravan.PawnsListForReading, Tolls.Packs(caravan), Camps.Approx(camp.strength), out var demand)
            != Tolls.Verdict.Stopped || (demand.goods.Count > 0) != goods)
            throw new InvalidOperationException("The caravan did not owe the expected toll");
        return (camp, caravan, demand);
    }

    private static Caravan TourCaravan(TourPage p, PlanetTile at, ThingDef cargo, int count)
    {
        var last = AccessTools.Field(typeof(TollWarnings), "lastSelected");
        object saved = last.GetValue(null);
        p.Undo(() => last.SetValue(null, saved));
        var pawn = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
        Caravan caravan = null;
        p.Undo(() =>
        {
            if (caravan != null) RoadChecks.DisposeCaravan(caravan);
            else pawn.Discard(silentlyRemoveReferences: true);
        });
        pawn.inventory.innerContainer.ClearAndDestroyContents();
        RoadChecks.Give(pawn, cargo, count);
        return caravan = RoadChecks.MakeCaravan(at, pawn);
    }

    private static void TollQuestionPage(TourPage p, bool goods)
    {
        var (camp, caravan, demand) = TollParty(p, goods);
        int strength = Camps.Approx(camp.strength);
        // Asking also archives a dialogue. Keep even a full archive untouched by the preview.
        var slot = AccessTools.Field(typeof(Archive), "archivables");
        var archive = Find.Archive;
        object saved = slot.GetValue(archive);
        try
        {
            slot.SetValue(archive, new List<IArchivable>());
            WatchDialog<Dialog_NodeTreeWithFactionInfo>(p, () => AccessTools.Method(typeof(Tolls), "Ask")
                .Invoke(null, new object[] { camp, caravan, demand, strength }));
        }
        finally { slot.SetValue(archive, saved); }
        p.Need("LW_Toll_Title".Translate().Resolve(), caravan.Label, "LW_Toll_Pass".Translate().Resolve(),
            "LW_Toll_Fight".Translate().Resolve(), "LW_Toll_Back".Translate().Resolve());
        if (goods)
        {
            var item = demand.goods.Single();
            p.Need("LW_Toll_PayGoods".Translate().Resolve(), GenLabel.ThingLabel(item.Thing.def, null, item.Count).CapitalizeFirst());
        }
        else p.Need("LW_Toll_Want".Translate(demand.price.Named("TOLL")).Resolve(),
            "LW_Toll_Pay".Translate(demand.silver.Named("TOLL")).Resolve());
    }

    private static void TollRoutePage(TourPage p)
    {
        var (camp, caravan, demand) = TollParty(p, false);
        InspectWorld(p, caravan);
        NoticePage(p, () => TollWarnings.Ordered(caravan, new List<PlanetTile> { camp.Tile }));
        p.Need("LW_Toll_Warn".Translate(caravan.Label.Named("CARAVAN"), Camps.Place(camp.Tile).Named("PLACE")).Resolve().CapitalizeFirst(),
            "LW_Toll_Quote".Translate("LW_Toll_It".Translate().Named("CARAVAN"), demand.Cost.Named("TOLL")).Resolve());
    }

    private static void TollPackingPage(TourPage p)
    {
        var camp = TollCamp(p);
        var home = Neighbourhood.Home;
        var dialog = new Dialog_FormCaravan(home);
        // Reopen at the return from route selection, with real widgets and a selected colonist.
        var fields = Traverse.Create(dialog);
        fields.Field("thisWindowInstanceEverOpened").SetValue(true);
        fields.Field("autoSelectTravelSupplies").SetValue(false);
        fields.Method("CalculateAndRecacheTransferables").GetValue();
        var person = dialog.transferables.First(t => t.AnyThing is Pawn pawn && CaravanUtility.IsOwner(pawn, Faction.OfPlayer));
        person.AdjustTo(1);
        var silver = ThingMaker.MakeThing(ThingDefOf.Silver);
        p.Undo(() => silver.Destroy());
        silver.stackCount = 500;
        var coins = new TransferableOneWay();
        coins.things.Add(silver);
        coins.AdjustTo(500);
        dialog.transferables.Add(coins);
        fields.Method("Notify_TransferablesChanged").GetValue();
        dialog.Notify_ChoseRoute(camp.Tile);
        p.Open(dialog);
        string question = TollWarnings.SendQuestion(dialog, out var stops);
        if (question == null || !stops.Contains(camp)) throw new InvalidOperationException("No warning for the packed route");
        var box = Dialog_MessageBox.CreateConfirmation(question, () => { });
        p.Open(box);
        p.Need(question, "LW_Toll_Warn".Translate("LW_Toll_Packing".Translate().Resolve().Named("CARAVAN"), Camps.Place(stops[0].Tile).Named("PLACE")).Resolve().CapitalizeFirst(), "CaravanAreYouSure".Translate().Resolve(), box.buttonAText, box.buttonBText);
    }
}
