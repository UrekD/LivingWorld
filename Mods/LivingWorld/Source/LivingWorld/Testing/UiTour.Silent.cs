using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static void AddSilentPages()
    {
        Recent("silent-letter", p =>
        {
            var (ruin, name) = SilentSite(p);
            LetterPage(p, LetterMaker.MakeLetter("LW_Silent_Label".Translate(name.Named("TOWN")),
                "LW_Silent_Text".Translate(name.Named("TOWN"), ruin.Faction.NameColored.Named("FACTION")),
                LetterDefOf.NegativeEvent, ruin, ruin.Faction));
            p.Need(name, ruin.Faction.Name);
        });
        Recent("silent-inspect", p =>
        {
            var (ruin, name) = SilentSite(p);
            InspectWorld(p, ruin);
            p.Need("LW_Ruin_Inspect".Translate(name.Named("NAME")).Resolve());
        });
        Recent("silent-order", p =>
        {
            var (ruin, _) = SilentSite(p);
            var caravan = TourCaravan(p, Neighbourhood.Home.Tile, ThingDefOf.MealSimple, 10);
            InspectWorld(p, caravan);
            var options = ruin.GetFloatMenuOptions(caravan).ToList();
            if (options.Count == 0) throw new InvalidOperationException("No ruin orders");
            var menu = new FloatMenu(options) { vanishIfMouseDistant = false };
            p.Open(menu);
            menu.windowRect.position = new Vector2((UI.screenWidth - menu.windowRect.width) / 2f, UI.screenHeight / 3f);
            bool walkers = SilentDead.Allowed; // SilentSite's fall is younger than SilentDead.MaxAge.
            string label = (walkers ? "LW_Ruin_Defended" : "LW_Ruin_Explore").Translate().Resolve();
            p.Need(label);
            p.Verify = () => p.Require(options.Any(o => o.Label == label && !o.Disabled)
                && (walkers || !p.Has("LW_Ruin_Defended".Translate().Resolve())), "silent ruin order or walkers warning missing");
        });
        Recent("silent-entry", p =>
        {
            var (ruin, name) = SilentSite(p);
            var record = new RuinExpedition { ruinId = ruin.ID, legendId = int.MaxValue - 1 };
            Faction walkers = SilentDead.Allowed ? Faction.OfEntities : null;
            string text = RuinExpeditions.EntryText(LivingWorldComponent.Instance, ruin, record, walkers);
            p.Open(new Dialog_MessageBox(text));
            p.Need(name, "LW_Ruin_FallSilent".Translate((LegendRecords.YearNow() - 1).Named("YEAR")).Resolve());
            if (walkers != null) p.Need("LW_Ruin_Walkers".Translate().Resolve());
            p.Verify = () => p.Require(!text.ToLowerInvariant().Contains("shambler"), "named the dead before sight");
        });
        Recent("silent-story", p =>
        {
            var (ruin, name) = SilentSite(p);
            WatchDialog<Dialog_TownStory>(p, () => Dialog_TownStory.Open(ruin.Tile));
            p.Need("LW_Silent_Place".Translate(name.Named("TOWN")).Resolve());
        });
    }

    // Give an empty tile a recorded fall. Razing a real town would remove its people and territory.
    private static (DestroyedSettlement ruin, string name) SilentSite(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        var home = Neighbourhood.Home.Tile;
        var pool = new List<PlanetTile>();
        Territory.PassableWithin(home, 10, pool);
        var tile = pool.First(t => !Find.WorldObjects.AnyWorldObjectAt(t) && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
            && !comp.legends.Any(l => l.tile == t.tileId) && Find.WorldReachability.CanReach(home, t));
        var owner = comp.activeSettlements.First(s => s.Active && !s.Settlement.Faction.IsPlayer).Settlement.Faction;
        var ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.DestroyedSettlement);
        ruin.Tile = tile;
        ruin.SetFaction(owner);
        var prior = comp.ruinInspection;
        p.Undo(() => comp.ruinInspection = prior);
        p.Undo(() => { if (ruin.Spawned) ruin.Destroy(); });
        Find.WorldObjects.Add(ruin);
        var fall = new LegendRecord { id = int.MaxValue - 1, kind = LegendKind.Ruin, detail = nameof(FallCause.Silent),
            place = "Ashford", factionA = owner.loadID, nameA = owner.Name, year = LegendRecords.YearNow() - 1, tile = tile.tileId };
        p.Undo(() => comp.legends.Remove(fall));
        comp.legends.Add(fall);
        return (ruin, fall.place);
    }
}
