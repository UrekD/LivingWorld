using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Pictures of the five parts of 0.22: the Why? button and its window, a side taken in a war, land that recovers, people who walk home,
/// and the world after the colony's last home.</summary>
public static partial class UiTour
{
    // Close enough for the marks of single tiles.
    private const float NearAltitude = 165f, LandAltitude = 130f;

    private static void AddV22Pages()
    {
        Recent("why-letter", p => { SideWar(p, out War w); DeclarationLetter(p, w); });
        Recent("why-letter-answer", WhyAnswerPage);
        Recent("why-window", WhyWindowPage);
        Recent("why-news", WhyNewsPage);
        Recent("sides-ask", SidesAskPage);
        Recent("sides-taken", SidesTakenPage);
        Recent("sides-wars", SidesWarsPage);
        Recent("sides-step-back", SidesStepBackPage);
        Recent("sides-town", SidesTownPage);
        if (ModsConfig.BiotechActive)
        {
            Recent("land-town", LandTownPage);
            Recent("land-before", p => LandPage(p, years: 0));
            Recent("land-after", p => LandPage(p, years: 10));
            Recent("settings-land", p =>
            {
                var settings = LivingWorldMod.Stored;
                bool was = settings.landRecovers;
                p.Undo(() => settings.landRecovers = was);
                settings.landRecovers = true;
                SettingPage(p, "LW_Settings_LandRecovers");
            });
        }
        Recent("homeward-home", HomewardHomePage); // not last: its message is still drawn for a frame of the next page, and the page after these has one too
        Recent("homeward-map", HomewardMapPage);
        Recent("homeward-waiting", HomewardWaitingPage);
        foreach (string name in new[] { "sides-town", "land-town", "land-before", "land-after", "homeward-map", "homeward-waiting", "homeward-home" })
            DeclareSettle(name, WorldJumpSettle);
    }

    /// <summary>The very last steps: the colony's last home is given up for real, and nothing after it is put back.</summary>
    private static void AddLastHomeTourSteps()
    {
        LastHome("last-home-ask", LastHomeAskPage);
        LastHome("last-home-gone", LastHomeGonePage);
        LastHome("last-home-ruin", p =>
        {
            InspectWorld(p, LastHomeRuin());
            Near(p);
            p.Need(lastHomeName);
        });
        LastHome("last-home-story", p => WatchDialog<Dialog_TownStory>(p, () => Dialog_TownStory.Open(LastHomeRuin().Tile)));
        LastHome("last-home-town", LastHomeTownPage);
        LastHome("last-home-news", p =>
        {
            ChronicleShot<Page_News>(p);
            p.Need("LW_ColonyFell_Left".Translate(lastHomeName.Named("COLONY")).Resolve());
        });
        LastHome("last-home-legends", p =>
        {
            Page_Legends.LegendsPane pane = Page_Legends.pane;
            p.Undo(() => Page_Legends.pane = pane);
            ChronicleShot<Page_Legends>(p);
            Page_Legends.pane = Page_Legends.LegendsPane.World;
            p.Verify = () => p.Require(p.Has(lastHomeName), "the Legends page does not name the last home");
        });
        LastHome("last-home-region", p => ChronicleShot<Page_Region>(p));
        foreach (string name in new[] { "last-home-gone", "last-home-ruin" }) DeclareSettle(name, WorldJumpSettle);
    }

    private static void Expect(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    // Without a map there is only the world to look at, and a page puts back the view it found.
    private static void LastHome(string name, Action<TourPage> show)
    {
        Recent(name, show);
        Action begin = steps[^1].action;
        steps[^1] = (name, () =>
        {
            CameraJumper.TryShowWorld();
            begin();
        });
    }

    /// <summary>Puts back what a staged event leaves behind: wars, relations, grudges, news, legends, letters and planned raids.</summary>
    private static void Rewind(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        int lastId = comp.chronicle.entries.Count > 0 ? comp.chronicle.entries.Max(e => e.id) : 0;
        var wars = comp.wars.ToList();
        var legends = comp.legends.ToList();
        var revenge = comp.revenge.ToList();
        var grudges = comp.factionStates.ToDictionary(s => s, s => s.grievances.Select(g => (g, g.amount, g.reason, g.sinceTicks)).ToList());
        var letters = Find.LetterStack.LettersListForReading.ToList();
        var archive = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
        var relations = new List<(FactionRelation relation, int goodwill, FactionRelationKind kind)>();
        List<Faction> all = Find.FactionManager.AllFactionsListForReading;
        foreach (Faction a in all)
            foreach (Faction b in all)
                if (a != b && a.RelationWith(b, allowNull: true) is { } relation) relations.Add((relation, relation.baseGoodwill, relation.kind));
        p.Undo(() =>
        {
            foreach (War w in comp.wars.Where(w => w.Active && !wars.Contains(w)).ToList()) Diplomacy.EndWar(w, "the tour's war is over");
            comp.wars.RemoveAll(w => !wars.Contains(w));
            foreach (var (relation, goodwill, kind) in relations) (relation.baseGoodwill, relation.kind) = (goodwill, kind);
            foreach (var (state, was) in grudges)
            {
                state.grievances.Clear();
                foreach (var (grudge, amount, reason, since) in was)
                {
                    (grudge.amount, grudge.reason, grudge.sinceTicks) = (amount, reason, since);
                    state.grievances.Add(grudge);
                }
            }
            comp.revenge.Clear();
            comp.revenge.AddRange(revenge);
            comp.legends.Clear();
            comp.legends.AddRange(legends);
            comp.chronicle.RollbackAfter(lastId);
            foreach (Letter letter in Find.LetterStack.LettersListForReading.Except(letters).ToList()) Find.LetterStack.RemoveLetter(letter);
            foreach (IArchivable told in Find.Archive.ArchivablesListForReading.Where(x => !archive.Contains(x)).ToList()) Find.Archive.Remove(told);
        });
    }

    /// <summary>Two peoples the colony is on fair terms with go to war over an old grudge, as the simulation would have them do it.</summary>
    private static void SideWar(TourPage p, out War w, bool taken = false, bool keep = false)
    {
        var comp = LivingWorldComponent.Instance;
        if (!keep) Rewind(p);
        var settings = LivingWorldMod.Stored;
        var was = (settings.letterPolicy, settings.worldDanger);
        p.Undo(() => (settings.letterPolicy, settings.worldDanger) = was);
        (settings.letterPolicy, settings.worldDanger) = (LetterPolicy.Digest, WorldDanger.Standard);
        Sides.TestRange = float.PositiveInfinity;
        p.Undo(() => Sides.TestRange = null);
        var (a, b) = SidesChecks.Pair(comp, Neighbourhood.Home, new HashSet<int>());
        Expect(a != null, "no two peoples at peace with each other and the colony");
        SidesChecks.ExactGoodwill(a.faction, 25);
        SidesChecks.ExactGoodwill(b.faction, 10);
        Diplomacy.AddGrudge(a, b.faction, 45f, "LW_Grudge_Plundered".Translate(a.settlements[0].Settlement.Label).Resolve());
        a.grievances.First(g => g.otherFactionId == b.faction.loadID).sinceTicks = SimClock.Now - 40 * GenDate.TicksPerDay;
        w = Diplomacy.DeclareWar(comp, a.faction, b.faction, Diplomacy.CauseFor(comp, a, b, out _));
        Expect(w != null && (taken || w.sideLetterId >= 0), "no war, or its declaration offers no choice");
        if (taken) Expect(Sides.Take(comp, w, a.faction), "the side was not taken");
    }

    private static StandardLetter LetterOf(War w) => Find.LetterStack.LettersListForReading.OfType<StandardLetter>().First(l => l.ID == w.sideLetterId);

    private static string StandWith(int faction) => "LW_Sides_Stand".Translate(LivingWorldComponent.Instance.FactionById(faction).Name).Resolve();

    private static void DeclarationLetter(TourPage p, War w)
    {
        LetterPage(p, LetterOf(w));
        p.Need(StandWith(w.factionA), StandWith(w.factionB), "LW_Why_Button".Translate().Resolve());
    }

    // The page behind one choice of the open declaration letter.
    private static void Behind(TourPage p, War w, string choice)
    {
        StandardLetter letter = LetterOf(w);
        WatchDialog<Dialog_NodeTree>(p, letter.OpenLetter);
        DiaNode node = letter.Choices.First(o => Traverse.Create(o).Field("text").GetValue<string>() == choice).link;
        Find.WindowStack.Windows.OfType<Dialog_NodeTree>().Last().GotoNode(node);
        p.Need(node.text.Resolve());
    }

    private static void WhyAnswerPage(TourPage p)
    {
        SideWar(p, out War w);
        Behind(p, w, "LW_Why_Button".Translate().Resolve());
    }

    private static void WhyWindowPage(TourPage p)
    {
        SideWar(p, out War w);
        ChronicleEntry told = LivingWorldComponent.Instance.chronicle.Get(w.chronicleId);
        WatchDialog<Dialog_Why>(p, () => Dialog_Why.Open(told));
        p.Need("LW_Why_Title".Translate().Resolve(), Why.Answer(told));
    }

    private static void WhyNewsPage(TourPage p)
    {
        SideWar(p, out War w);
        ChronicleEntry told = LivingWorldComponent.Instance.chronicle.Get(w.chronicleId);
        ChronicleShot<Page_News>(p);
        p.Need(told.text);
        p.Verify = () => p.Require(p.Buttons.Contains("LW_Why_Button".Translate().Resolve()), "no Why? button");
    }

    private static void SidesAskPage(TourPage p)
    {
        SideWar(p, out War w);
        Behind(p, w, StandWith(w.factionA));
        p.Need("LW_Sides_Back".Translate().Resolve());
    }

    private static void SidesTakenPage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        SideWar(p, out War w);
        Faction side = comp.FactionById(w.factionA);
        InspectWorld(p, comp.StateFor(comp.FactionById(w.factionB)).settlements[0].Settlement);
        NoticePage(p, () => Expect(Sides.Take(comp, w, side), "the side was not taken"));
    }

    private static void SidesWarsPage(TourPage p)
    {
        SideWar(p, out War w, taken: true);
        ChronicleShot<Page_Wars>(p);
        p.Verify = () =>
        {
            p.Require(p.Has(Sides.RowText(w)), "the row does not say whom the colony stands with");
            p.Require(p.Buttons.Contains("LW_Sides_StepBack".Translate().Resolve()), "no Step back button");
        };
    }

    private static void SidesStepBackPage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        SideWar(p, out War w, taken: true);
        WatchDialog<Dialog_MessageBox>(p, () => Sides.AskStepBack(comp, w));
        p.Need(Sides.StepBackText(comp, w));
    }

    private static void SidesTownPage(TourPage p)
    {
        SideWar(p, out War w, taken: true);
        Settlement town = LivingWorldComponent.Instance.StateFor(Sides.Enemy(LivingWorldComponent.Instance)).settlements[0].Settlement;
        InspectWorld(p, town);
        p.Need(Sides.InspectLine(town));
    }

    // The nearest town of another people that has no map and is not left out by the rule. A quiet and free one if there is any: a full pane leaves the land to the tab.
    private static CompSettlementLife LandTown()
    {
        Map home = Neighbourhood.Home;
        return LivingWorldComponent.Instance.activeSettlements.Where(s => s.Active && s.Settlement is { Spawned: true, HasMap: false } town && town.Tile.Layer == home.Tile.Layer
                && !town.Faction.IsPlayer && !Pollution.Spared(s))
            .OrderBy(s => Tributaries.HeldFor(s.Settlement) != null || s.unrest >= 0.3f || s.Occupied || s.famineDays > 0)
            .ThenBy(s => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile)).First();
    }

    /// <summary>Puts back the pollution of every tile, and the map where a level changed.</summary>
    private static void KeepLand(TourPage p)
    {
        List<Tile> tiles = Find.WorldGrid.Surface.Tiles;
        float[] saved = tiles.Select(t => t.pollution).ToArray();
        p.Undo(() =>
        {
            for (int i = 0; i < saved.Length; i++) Pollute(tiles[i], saved[i]);
        });
    }

    private static void Pollute(Tile tile, float pollution)
    {
        if (tile.pollution == pollution) return;
        PollutionLevel level = tile.PollutionLevel();
        tile.pollution = pollution;
        if (tile.PollutionLevel() != level) Find.World.renderer.Notify_TilePollutionChanged(tile.tile);
    }

    private static void LandTownPage(TourPage p)
    {
        KeepLand(p);
        CompSettlementLife life = LandTown();
        var settings = LivingWorldMod.Stored;
        var was = (life.knownPollution, settings.simulateEconomy);
        p.Undo(() => (life.knownPollution, settings.simulateEconomy) = was);
        (life.knownPollution, settings.simulateEconomy) = (0f, true);
        Pollute(Find.WorldGrid.Surface.Tiles[life.Settlement.Tile.tileId], 0.9f);
        InspectWorld(p, life.Settlement, tab: true); // the Town tab has the line too, under the food reserve
        p.Need(Pollution.InspectLine(life));
    }

    /// <summary>Dirty land around a town, worst in the middle, and the same land after some years without new waste.</summary>
    private static void LandPage(TourPage p, int years)
    {
        KeepLand(p);
        PlanetLayer surface = Find.WorldGrid.Surface;
        PlanetTile middle = LandTown().Settlement.Tile;
        var ring = new List<PlanetTile> { middle };
        var seen = new HashSet<int> { middle.tileId };
        var next = new List<PlanetTile>();
        PlanetTile shown = PlanetTile.Invalid;
        for (int far = 0; far < 7; far++)
        {
            var outer = new List<PlanetTile>();
            foreach (PlanetTile at in ring)
            {
                Tile tile = surface.Tiles[at.tileId];
                if (!tile.WaterCovered)
                {
                    Pollute(tile, far < 3 ? 0.95f : far < 5 ? 0.65f : 0.35f);
                    if (far == 1 && !shown.Valid) shown = at;
                }
                surface.GetTileNeighbors(at, next);
                outer.AddRange(next.Where(n => seen.Add(n.tileId)));
            }
            ring = outer;
        }
        Expect(shown.Valid, "no land beside the town");
        for (int step = 0; step < years * 4 * LandRecovery.Blocks; step++) LandRecovery.StepBlock(LivingWorldComponent.Instance, step % LandRecovery.Blocks);
        InspectWorld(p, LandTown().Settlement);
        Near(p, LandAltitude);
        bool night = Find.PlaySettings.usePlanetDayNightSystem;
        p.Undo(() => Find.PlaySettings.usePlanetDayNightSystem = night);
        Find.PlaySettings.usePlanetDayNightSystem = false; // the marks are faint, in the dark they cannot be seen
        Find.WorldSelector.ClearSelection();
        Find.WorldSelector.SelectedTile = shown;
        p.Need(surface.Tiles[shown.tileId].pollution.ToStringPercent());
    }

    private static void Near(TourPage p, float altitude = NearAltitude)
    {
        var camera = Find.WorldCameraDriver;
        var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
        var was = (camera.altitude, desired.GetValue(camera));
        p.Undo(() =>
        {
            camera.altitude = was.altitude;
            desired.SetValue(camera, was.Item2);
        });
        camera.altitude = altitude;
        desired.SetValue(camera, altitude);
    }

    /// <summary>A prisoner set free walks off the colony's map toward their town.</summary>
    private static Pawn Walker(TourPage p, out Settlement town)
    {
        var comp = LivingWorldComponent.Instance;
        Map home = Neighbourhood.Home;
        Rewind(p);
        CompSettlementLife life = comp.activeSettlements.Where(s => s.Active && s.Settlement.Spawned && !s.Settlement.Faction.IsPlayer && !s.Settlement.Faction.def.permanentEnemy
                && s.Settlement.Tile.Layer == home.Tile.Layer && !Sickness.Shut(s) && Bridge.NearestSettlement(s.Settlement.Faction, home.Tile) == s.Settlement
                && Find.WorldReachability.CanReach(home.Tile, s.Settlement.Tile))
            .OrderByDescending(s => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile) > 6f).ThenBy(s => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile)).First();
        town = life.Settlement;
        var news = (life.captiveNews, life.captiveNewsTick, life.garrison);
        p.Undo(() => (life.captiveNews, life.captiveNewsTick, life.garrison) = news);
        Pawn pawn = TestPeople.New(town.Faction.RandomPawnKind(), town.Faction);
        p.Undo(() => HomewardChecks.Forget(pawn));
        GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(home.Center, home, 10), home);
        pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        pawn.guest.Released = true;
        pawn.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
        Expect(Homeward.TripOf(pawn) != null, "the freed prisoner does not walk home");
        town = Find.WorldObjects.Settlements.First(s => s.ID == Homeward.TripOf(pawn).townId);
        return pawn;
    }

    private static void HomewardMapPage(TourPage p)
    {
        Pawn pawn = Walker(p, out _);
        WorldParty party = Homeward.PartyOf(Homeward.TripOf(pawn));
        PlanetTile start = party.Tile;
        float pace = party.speedFactor;
        party.speedFactor = 50f;
        for (int i = 0; i < 20_000 && Find.WorldGrid.ApproxDistanceInTiles(start, party.Tile) < 3f; i++) party.StepForTest();
        party.speedFactor = pace;
        Expect(!party.Destroyed && party.Tile != start, "the walker did not get on");
        InspectWorld(p, party);
        Near(p);
        p.Need(party.Label, Homeward.InspectLine(party));
    }

    private static void HomewardWaitingPage(TourPage p)
    {
        Pawn pawn = Walker(p, out Settlement town);
        Outbreak(p, shut: true, town.GetComponent<CompSettlementLife>());
        HomewardChecks.Walk(pawn, toGate: true);
        HomewardTrip trip = Homeward.TripOf(pawn);
        WorldParty party = Homeward.PartyOf(trip);
        Expect(party is { Destroyed: false }, "the walker is not before the gates");
        trip.waitingSince = Find.TickManager.TicksGame;
        InspectWorld(p, party);
        Near(p);
        p.Need(Homeward.InspectLine(party));
    }

    private static void HomewardHomePage(TourPage p)
    {
        Pawn pawn = Walker(p, out Settlement town);
        InspectWorld(p, town);
        Near(p);
        NoticePage(p, () => HomewardChecks.Walk(pawn));
        p.Need(town.Label);
    }

    private static string lastHomeName;
    private static PlanetTile lastHomeTile;

    private static DestroyedSettlement LastHomeRuin() => Find.WorldObjects.DestroyedSettlementAt(lastHomeTile) ?? throw new InvalidOperationException("no ruin of the last home");

    private static void LastHomeAskPage(TourPage p)
    {
        Map map = Neighbourhood.Home;
        var home = (Settlement)map.Parent;
        (lastHomeName, lastHomeTile) = (home.Label, home.Tile);
        SideWar(p, out _, taken: true, keep: true);
        while (map.mapPawns.FreeColonistsSpawned.Count(c => !c.Downed) < 2)
            GenSpawn.Spawn(TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer), CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
        CaravanExitMapUtility.ExitMapAndCreateCaravan(map.mapPawns.FreeColonistsSpawned.Where(c => !c.Downed).Skip(1).ToList(), Faction.OfPlayer, home.Tile, home.Tile,
            PlanetTile.Invalid, sendMessage: false);
        InspectWorld(p, home);
        WatchDialog<Dialog_MessageBox>(p, () => SettlementAbandonUtility.TryAbandonViaInterface(home));
    }

    private static void LastHomeGonePage(TourPage p)
    {
        var home = (Settlement)Neighbourhood.Home.Parent;
        string side = Sides.SideName(Sides.Current(LivingWorldComponent.Instance));
        InspectWorld(p, home);
        Near(p);
        NoticePage(p, () => AfterYouChecks.Abandon(home));
        p.Need("LW_Sides_LastHome".Translate(side).Resolve());
        p.Require(LastHomeRuin() != null, "no ruin");
    }

    private static void LastHomeTownPage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        foreach (Settlement town in Find.WorldObjects.Settlements.Where(s => !s.Faction.IsPlayer && s.Tile.Layer == lastHomeTile.Layer)
            .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(lastHomeTile, s.Tile)))
        {
            if (TownStory.Read(comp, town.Tile) is not { } story) continue;
            string line = TownTale.Sections(comp, story).SelectMany(s => s.lines).Select(l => l.text).LastOrDefault(t => t?.Contains(lastHomeName) == true);
            if (line == null) continue;
            WatchDialog<Dialog_TownStory>(p, () => Dialog_TownStory.Open(town.Tile));
            Log.Message($"[LivingWorld:ui] last-home-town: {town.Label} tells '{line}'");
            var page = Find.WindowStack.Windows.OfType<Dialog_TownStory>().Last();
            void ToEnd()
            {
                if (page.ScrollEnd < 0f) nextFrame = ToEnd;
                else page.ScrollY = page.ScrollEnd;
            }
            nextFrame = ToEnd;
            return;
        }
        throw new InvalidOperationException("no town tells of the last home");
    }
}
