using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    // A separate instance leaves the player's selected tab, filters and scroll positions alone.
    private static T ChronicleShot<T>(TourPage p) where T : ChroniclePage
    {
        var window = new MainTabWindow_Chronicle { def = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle") };
        p.Open(window);
        window.SelectPage<T>();
        return Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>().OfType<T>().Single();
    }

    private static void QuietNewsPage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        ChronicleLog original = comp.chronicle;
        p.Undo(() => comp.chronicle = original);
        var log = comp.chronicle = new ChronicleLog();
        void Add(ChronicleEventDef def, string text)
        {
            log.entries.Add(new ChronicleEntry { id = log.Count + 1, ticksAbs = GenTicks.TicksAbs, def = def, text = text });
            p.Need(text);
        }
        var people = "The Union".Named("FACTION");
        var home = "West Ford".Named("HOME");
        var colony = "High Meadow".Named("COLONY");
        // Long names: the line of a trade caravan must not be cut.
        var merchants = LWChronicleDefOf.LW_MerchantsSetOut;
        Add(merchants, merchants.text.Formatted("Upper Thornbury Hill".Named("ORIGIN"), "The Free Union of Western Hill".Named("FACTION"), "New Blackwater Haven".Named("COLONY"),
            "15th of Decembary, 23h".Named("ETA"), "Bulk goods trader".Named("KIND")).Resolve());
        var visitors = LWChronicleDefOf.LW_VisitorsSetOut;
        Add(visitors, visitors.text.Formatted("West Ford".Named("ORIGIN"), people, colony, "2nd of Aprimay, 6h".Named("ETA")).Resolve());
        var taken = LWChronicleDefOf.LW_PrisonerTaken;
        Add(taken, taken.text.Formatted(colony, "Kit".Named("NAME"), home, people).Resolve() + " " + "LW_PrisonerTaken_Ransom".Translate().Resolve());
        var paid = LWChronicleDefOf.LW_TributeCame;
        Add(paid, paid.text.Formatted("Hill".Named("TOWN"), colony, "LW_Tribute_Silver".Translate(120).Resolve().Named("WHAT")).Resolve());
        log.entries.Add(new ChronicleEntry { id = 5, ticksAbs = GenTicks.TicksAbs, def = LWChronicleDefOf.LW_Unknown, text = "Other news" });
        var page = ChronicleShot<Page_News>(p);
        var filter = AccessTools.Field(typeof(Page_News), "filter");
        filter.SetValue(page, Enum.Parse(filter.FieldType, "Player"));
        p.Need("LW_LabelCount".Translate("LW_NewsChip_Player".Translate().Resolve(), 4).Resolve());
        p.Verify = () => p.Require(!p.Has("Other news") && Traverse.Create(page).Field("shown").GetValue<List<ChronicleEntry>>()
            .SequenceEqual(log.entries.Take(4).Reverse()), "wrong player feed");
    }

    private static void WatchDialog<T>(TourPage p, Action open) where T : Window
    {
        var existing = Find.WindowStack.Windows.ToList();
        p.Undo(() =>
        {
            foreach (var w in Find.WindowStack.Windows.OfType<T>().Where(w => !existing.Contains(w)).ToList())
                Find.WindowStack.TryRemove(w, false);
        });
        open();
        T dialog = Find.WindowStack.Windows.OfType<T>().Single(w => !existing.Contains(w));
        p.Watch = w => w == dialog;
    }

    private static void LetterPage(TourPage p, ChoiceLetter letter)
    {
        WatchDialog<Dialog_NodeTree>(p, letter.OpenLetter);
        p.Need(letter.Text.Resolve());
    }

    private static void WelcomePage(TourPage p)
    {
        var home = Neighbourhood.Home;
        var towns = Find.WorldObjects.Settlements.Where(t => t.GetComponent<CompSettlementLife>()?.Active == true
            && t.Tile.Layer == home.Tile.Layer).OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Tile))
            .ThenBy(t => t.ID).Take(3).ToList();
        if (towns.Count != 3) throw new InvalidOperationException("Need three neighbours");
        var near = "LW_FirstRun_Near".Translate().Resolve();
        foreach (var t in towns)
        {
            int tiles = Mathf.RoundToInt(Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Tile));
            string standing = t.Faction.PlayerRelationKind switch
            {
                FactionRelationKind.Hostile => "LW_FirstRun_Enemies",
                FactionRelationKind.Ally => "LW_FirstRun_Friends",
                _ => "LW_FirstRun_Neither",
            };
            near += "LW_FirstRun_Town".Translate(t.Label.Named("TOWN"), CountLabel.Of("LW_FirstRun_Tiles", tiles).Named("DISTANCE"),
                t.Faction.Name.Named("FACTION"), standing.Translate().Resolve().Named("STANDING")).Resolve();
        }
        var letter = new ChoiceLetter_FirstRun { def = LWLetterDefOf.LW_FirstRun,
            Label = "LW_FirstRun_LetterLabel".Translate(), Text = Traverse.Create(typeof(ChoiceLetter_FirstRun)).Method("Body").GetValue<string>() };
        LetterPage(p, letter);
        p.Need(near, "LW_FirstRun_OpenChronicle".Translate().Resolve(), "LW_FirstRun_OpenWorldMap".Translate().Resolve());
    }
}
