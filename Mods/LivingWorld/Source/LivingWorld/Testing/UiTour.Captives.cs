using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static void AddCaptivePages()
    {
        Recent("taken-inspect", p =>
        {
            var (town, r) = CaptivePage(p);
            InspectWorld(p, town);
            p.Need("LW_Taken_Town".Translate(r.pawn.LabelShort).Resolve());
        });
        Recent("taken-price", p => RansomPage(p, TakenTold.Price));
        Recent("taken-last-word", p => RansomPage(p, TakenTold.LastWord));
        Recent("taken-matter", p =>
        {
            var (_, r) = CaptivePage(p, TakenTold.LastWord);
            var region = ChronicleShot<Page_Region>(p);
            var item = Taken.Matters(GenTicks.TicksGame).Single(m => m.sortId == r.pawn.thingIDNumber);
            string pay = "LW_Taken_MatterPay".Translate().Resolve();
            p.Need(item.what, item.due, pay);
            p.Verify = () => p.Require(p.Buttons.Contains(pay) && region.matters.Any(m => m.kind == MatterKind.Taken
                && m.sortId == item.sortId && m.actLabel == pay && m.act != null), "missing Pay action on the captive");
        });
        Recent("colonist-home", ColonistHomePage);
        Recent("people-former", FormerPage);
        Recent("people-captives", CaptivesPage);
    }

    private static (Settlement town, TakenRecord record) CaptivePage(TourPage p, TakenTold told = TakenTold.Nothing)
    {
        var comp = LivingWorldComponent.Instance;
        var town = comp.activeSettlements.First(s => s.Active && !Sickness.Shut(s)
            && s.Settlement.Spawned && s.Settlement.Faction.HostileTo(Faction.OfPlayer)).Settlement;
        Pawn captive = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
        p.Undo(() =>
        {
            if (!captive.Destroyed) captive.Destroy();
            if (Find.WorldPawns.Contains(captive)) Find.WorldPawns.RemovePawn(captive);
            if (!captive.Discarded) captive.Discard(silentlyRemoveReferences: true);
        });
        var held = town.Faction.kidnapped.KidnappedPawnsListForReading;
        p.Undo(() => held.Remove(captive));
        held.Add(captive);
        int now = GenTicks.TicksGame;
        var r = new TakenRecord { pawn = captive, townId = town.ID, townName = town.Label, factionId = town.Faction.loadID,
            tile = Neighbourhood.Home.Tile, found = true, sinceTick = now, told = told, price = told == TakenTold.Nothing ? 0 : 450,
            end = now + (told == TakenTold.LastWord ? GenDate.TicksPerHour * 18 : Taken.PayDays * GenDate.TicksPerDay) };
        var original = comp.lw_taken;
        p.Undo(() => comp.lw_taken = original);
        comp.lw_taken = new List<TakenRecord> { r };
        return (town, r);
    }

    private static void RansomPage(TourPage p, TakenTold told)
    {
        var (town, r) = CaptivePage(p, told);
        var letter = (ChoiceLetter_TakenRansom)LetterMaker.MakeLetter(LWLetterDefOf.LW_TakenRansom);
        letter.captive = r.pawn;
        letter.since = r.sinceTick;
        letter.relatedFaction = town.Faction;
        letter.lookTargets = town;
        letter.Label = (told == TakenTold.Price ? "LW_Taken_PriceLabel" : "LW_Taken_LastWordLabel").Translate(r.pawn.Named("PAWN"));
        // Live membership enables the choices. OpenLetter must supply the current deadline itself.
        var stack = Find.LetterStack.LettersListForReading;
        p.Undo(() => stack.Remove(letter));
        stack.Add(letter);
        LetterPage(p, letter);
        p.Need(town.Label, "LW_Taken_Pay".Translate(r.price).Resolve(), "LW_Taken_Later".Translate().Resolve(),
            LivingWorld.OpenMatters.Left(r.end - GenTicks.TicksGame));
    }

    private static void SaveMapView(TourPage p)
    {
        var map = Find.CurrentMap;
        var camera = Find.CameraDriver;
        var position = camera.MyCamera.transform.position;
        var size = camera.RootSize;
        p.Undo(() =>
        {
            if (map != null && map != Find.CurrentMap) Current.Game.CurrentMap = map;
            camera.SetRootPosAndSize(position, size);
        });
    }

    private static void ColonistHomePage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        var town = Outbreak(p, false).Settlement;
        var pawn = Neighbourhood.Home.mapPawns.FreeColonistsSpawned.First(c => Wards.PawnLine(comp, c) == null);
        var root = new PawnRoot { pawn = pawn, settlementId = town.ID, settlementName = town.Label, factionId = town.Faction.loadID };
        p.Undo(() => comp.roots.Remove(root));
        comp.roots.Insert(0, root);
        var selection = Find.Selector.SelectedObjects.ToList();
        p.Undo(() =>
        {
            Find.Selector.ClearSelection();
            foreach (var obj in selection) Find.Selector.Select(obj, false);
        });
        Find.Selector.ClearSelection();
        SaveMapView(p);
        CameraJumper.TryHideWorld();
        CameraJumper.TryJumpAndSelect(pawn, CameraJumper.MovementMode.Cut);
        p.Watch = w => w is MainTabWindow_Inspect;
        p.Need("LW_Inspect_From".Translate(town.Label, town.Faction.Name).Resolve());
        p.Need(PawnInspect.ExtraLines(pawn));
    }

    private static void FormerPage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        var saved = comp.figures;
        p.Undo(() => { comp.figures = saved; Figures.ResetCache(); });
        comp.figures = new List<Figure>();
        Figures.ResetCache();
        var towns = comp.activeSettlements.Where(s => s.Active && !s.Settlement.Faction.IsPlayer)
            .Select(s => s.Settlement).OrderBy(t => t.Label.Length + t.Faction.Name.Length).Take(2).ToList();
        foreach (string name in new[] { "Jo Park", "Kit Reed" })
        {
            var town = towns[comp.figures.Count];
            var former = new Figure { id = 11091 + comp.figures.Count, name = name, role = FigureRole.FormerColonist,
                status = FigureStatus.Active, homeId = town.ID, homeName = town.Label, factionId = town.Faction.loadID };
            comp.figures.Add(former);
            p.Need(name, "LW_FigureRole_FormerColonist".Translate(town.Label).Resolve().CapitalizeFirst() + $" ({town.Faction.Name})");
        }
        ChronicleShot<Page_People>(p);
    }

    /// <summary>The colony's former prisoners: how they left, when, and how they were treated.</summary>
    private static void CaptivesPage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        var saved = comp.figures;
        p.Undo(() => { comp.figures = saved; Figures.ResetCache(); });
        comp.figures = new List<Figure>();
        Figures.ResetCache();
        var town = comp.activeSettlements.Where(s => s.Active && !s.Settlement.Faction.IsPlayer)
            .Select(s => s.Settlement).OrderBy(t => t.Label.Length + t.Faction.Name.Length).First();
        foreach (var (name, role, silver, treated) in new[] { ("Jo Park", FigureRole.Ransomed, 110f, Treatment.Well),
                     ("Kit Reed", FigureRole.Returned, 0f, Treatment.Unknown), ("Sam Hale", FigureRole.Escaped, 0f, Treatment.Badly) })
        {
            var held = new Figure { id = 11191 + comp.figures.Count, name = name, role = role, status = FigureStatus.Active, homeId = town.ID, homeName = town.Label,
                factionId = town.Faction.loadID, sinceTicks = SimClock.Now, visits = 1, tradedSilver = silver, treated = treated };
            comp.figures.Add(held);
            p.Need(name, ("LW_FigureRole_" + role).Translate(town.Label).Resolve().CapitalizeFirst() + $" ({town.Faction.Name})", Figures.HeldLine(held));
        }
        ChronicleShot<Page_People>(p);
    }
}
