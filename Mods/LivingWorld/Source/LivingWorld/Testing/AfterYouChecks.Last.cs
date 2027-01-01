using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "afteryou" with -livingworld-afteryou=last: homes with a map are abandoned through the game's own command. First one of two
    /// homes, then the last one while most of its people are away with a caravan; the caravan settles elsewhere, the game is saved and loaded, and
    /// the ruin of the last home is explored and settled again. The colony stands in a war all the while: giving up the last home says so, once.</summary>
    internal static partial class AfterYouChecks
    {
        private const string SecondName = "Sidehearth";
        private static string lastName, abandonedMapId;
        private static int lastTile = -1, secondTile = -1, entriesOfEnd;

        private static void RegisterLast()
        {
            AutoTest.BeforeSave.Add(() => Case("a side taken", TakeSide));
            AutoTest.BeforeSave.Add(() => Case("one of two homes", OneOfTwo));
            AutoTest.BeforeSave.Add(() => Case("the last home", LastOne));
            AutoTest.BeforeSave.Add(() => Case("an ally's wish on the road", WarRequestOnTheRoad));
            AutoTest.BeforeSave.Add(() => Case("a new home", SettleElsewhere));
            AutoTest.BeforeSave.Add(() => Case("the ally's thanks at the new home", WarRewardAtHome));
            AutoTest.AfterReload.Add(() => Case("the last home, reloaded", () => LastRecords()));
            AutoTest.AfterReload.Add(() => Case("the side, reloaded", SideKept));
            AutoTest.AfterReload.Add(() => Case("archived plea", () =>
            {
                var plea = Find.Archive.ArchivablesListForReading.OfType<ChoiceLetter_VisitorPlea>()
                    .Single(l => l.Text.Resolve().StripTags() == "Meals for Sidehearth");
                Expect(Find.Archive.IsPinned(plea) && plea.map == null, "lost the pinned plea or kept the old home");
                var save = System.Xml.Linq.XDocument.Load(GenFilePaths.FilePathForSavedGame("LivingWorldAutotest"));
                Expect(!save.Descendants("map").Any(m => m.Value == abandonedMapId), "the save references the abandoned map");
            }));
            AutoTest.Checks.Add(RunLast);
        }

        private static IEnumerable<string> RunLast()
        {
            Case("back at the last home", Back);
            Log.Message($"[LivingWorld:test] afteryou last: {cases} cases, {problems.Count} problems");
            return problems;
        }

        /// <summary>What the game does when the player confirms "Abandon".</summary>
        internal static void Abandon(MapParent home) => AccessTools.Method(typeof(SettlementAbandonUtility), "Abandon", new[] { typeof(MapParent) }).Invoke(null, new object[] { home });

        private static PlanetTile SettleTile(PlanetTile near)
        {
            for (int i = 0; i < Find.WorldGrid.TilesCount; i++)
            {
                var tile = new PlanetTile(i, near.Layer);
                if (tile != near && Find.WorldGrid.ApproxDistanceInTiles(tile, near) is > 3f and < 25f && !Find.WorldObjects.AnyWorldObjectAt(tile)
                    && TileFinder.IsValidTileForNewSettlement(tile)) return tile;
            }
            throw new InvalidOperationException("no tile to settle near the colony");
        }

        private static DestroyedSettlement RuinAt(int tile) => Find.WorldObjects.DestroyedSettlements.FirstOrDefault(r => r.Tile.tileId == tile && r.Tile.Layer.IsRootSurface);

        private static LegendRecord RuinRow(int tile) => Comp.legends.LastOrDefault(r => r.kind == LegendKind.Ruin && r.tile == tile && LegendRecords.IsHome(r));

        private static bool Marker(int tile) => Find.WorldObjects.AllWorldObjects.Any(o => o is AbandonedSettlement && o.Tile.tileId == tile && o.Tile.Layer.IsRootSurface);

        private static int sideWar = -1, sideGoodwill, enemyGoodwill, renown;

        /// <summary>The colony stands with a people against another, whom that turns hostile: a raid for the side is pending, and one for another reason.</summary>
        private static void TakeSide()
        {
            Sides.TestRange = float.PositiveInfinity;
            WorldDanger danger = LivingWorldMod.Settings.worldDanger;
            try
            {
                LivingWorldMod.Settings.worldDanger = WorldDanger.Standard;
                var (a, b) = SidesChecks.Pair(Comp, Home, new HashSet<int>());
                Comp.revenge.Clear();
                SidesChecks.ExactGoodwill(a.faction, 10);
                SidesChecks.ExactGoodwill(b.faction, -60);
                War w = Diplomacy.DeclareWar(Comp, a.faction, b.faction, "After you fixture");
                Expect(w != null && Sides.Take(Comp, w, a.faction) && b.faction.HostileTo(Faction.OfPlayer), "no side taken against a hostile people");
                PendingRevenge sent = Comp.revenge.Find(r => r.factionId == b.factionId);
                Expect(sent != null, "the choice called for no raid");
                Comp.revenge.Add(new PendingRevenge { factionId = b.factionId, homeId = sent.homeId, fireTicks = sent.fireTicks, causeId = Comp.chronicle.entries[0].id });
                (sideWar, sideGoodwill, enemyGoodwill, renown) = (w.id, a.faction.PlayerGoodwill, b.faction.PlayerGoodwill, Comp.chronicle.RenownScore());
            }
            finally
            {
                Sides.TestRange = null;
                LivingWorldMod.Settings.worldDanger = danger;
            }
        }

        /// <summary>How many messages name the side and the way out of it.</summary>
        private static int Reminders(Action run)
        {
            Messages.Clear();
            var before = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            string side = Sides.SideName(Sides.Current(Comp));
            run();
            return Find.Archive.ArchivablesListForReading.Where(x => !before.Contains(x)).OfType<Message>().Count(m => m.text.Contains(side) && m.text.Contains("LW_Sides_StepBack".Translate().Resolve()));
        }

        /// <summary>One pledge, both raids pending, and nothing paid or earned.</summary>
        private static void Pledge(string when)
        {
            War w = Sides.Current(Comp);
            Expect(w?.id == sideWar && Comp.wars.Count(Sides.Standing) == 1, $"{when} the colony stands in {Comp.wars.Count(Sides.Standing)} wars");
            if (w == null) return;
            Faction side = Comp.FactionById(w.playerSide), enemy = Sides.Enemy(Comp);
            Expect(side.PlayerGoodwill == sideGoodwill && enemy.PlayerGoodwill == enemyGoodwill, $"{when} the goodwill is {side.PlayerGoodwill} and {enemy.PlayerGoodwill}, it was {sideGoodwill} and {enemyGoodwill}");
            Expect(Comp.chronicle.RenownScore() == renown, $"{when} the renown is {Comp.chronicle.RenownScore()}, it was {renown}");
            Expect(Comp.revenge.Count(r => r.factionId == enemy.loadID) == 2, $"{when} {Comp.revenge.Count(r => r.factionId == enemy.loadID)} raids of the enemy are pending, there were two");
        }

        /// <summary>In the new home after the reload the pledge stands; stepping back calls off the raid for the side and no other.</summary>
        private static void SideKept()
        {
            Pledge("after the reload");
            Expect(Comp.lw_colonyEnds is { Count: 1 }, $"{Comp.lw_colonyEnds?.Count ?? 0} ends of the colony");
            War w = Sides.Current(Comp);
            Faction enemy = Sides.Enemy(Comp);
            Expect(Sides.StepBack(Comp, w), "stepping back was refused");
            List<PendingRevenge> left = Comp.revenge.Where(r => r.factionId == enemy.loadID).ToList();
            Expect(left.Count == 1 && left[0].causeId == Comp.chronicle.entries[0].id, $"after the step back {left.Count} raids are pending, the one for another reason is right");
            Comp.revenge.RemoveAll(left.Contains);
            Diplomacy.EndWar(w, "After you fixture end");
        }

        /// <summary>One of two homes: a ruin with its name, but the colony goes on and has no end.</summary>
        private static void OneOfTwo()
        {
            PlanetTile tile = SettleTile(HomeTown.Tile);
            secondTile = tile.tileId;
            Settlement second = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
            second.Name = SecondName;
            Map map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(75, 1, 75), null);
            LongEventDrain.Drain("afteryou second home");
            GenSpawn.Spawn(TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer), CellFinder.RandomSpawnCellForPawnNear(map.Center, map), map);
            var plea = (ChoiceLetter_VisitorPlea)LetterMaker.MakeLetter(LWLetterDefOf.LW_VisitorPlea);
            plea.kind = PleaKind.BuyFood;
            plea.map = map;
            plea.Label = "Sidehearth meals";
            plea.Text = "Meals for Sidehearth";
            abandonedMapId = map.GetUniqueLoadID();
            Find.LetterStack.ReceiveLetter(plea);
            Find.Archive.Pin(plea);
            Find.LetterStack.RemoveLetter(plea);
            int falls = Comp.legends.Count(r => r.kind == LegendKind.Fall);
            Expect(Reminders(() => Abandon(second)) == 0, "giving up one of two homes reminds of the side");
            Expect(second.Destroyed && !Find.Maps.Contains(map), "the second home is still there");
            Expect(RuinAt(secondTile) != null && !Marker(secondTile), "no ruin of the second home, or the game's marker beside it");
            Expect(RuinRow(secondTile) is { place: SecondName, causeId: -1, detail: nameof(FallCause.Abandoned) }, "the row of the second home's ruin is missing or wrong");
            Expect(Comp.lw_colonyEnds == null && Comp.legends.Count(r => r.kind == LegendKind.Fall) == falls, "the colony ended although it has another home");
        }

        /// <summary>The last home, its people away with a caravan but for one: the game goes on, the colony that was here has ended.</summary>
        private static void LastOne()
        {
            Settlement home = HomeTown;
            Map map = Home;
            lastName = home.Label;
            lastTile = home.Tile.tileId;
            entriesOfEnd = Comp.chronicle.entries.Count(e => e.defName == "LW_ColonyFell");
            List<Pawn> all = map.mapPawns.FreeColonistsSpawned.Where(p => !p.Downed).ToList();
            Expect(all.Count >= 2, $"{all.Count} colonists can walk: too few for a caravan and one who stays");
            string stays = all[0].LabelShort;
            Caravan caravan = CaravanExitMapUtility.ExitMapAndCreateCaravan(all.Skip(1).ToList(), Faction.OfPlayer, home.Tile, home.Tile, PlanetTile.Invalid, sendMessage: false);
            Expect(caravan != null && map.mapPawns.FreeColonistsSpawnedCount >= 1, "no caravan left, or nobody stayed");
            List<Letter> before = Find.LetterStack.LettersListForReading.ToList();
            string side = Sides.SideName(Sides.Current(Comp));
            int reminders = Reminders(() => Abandon(home));
            Expect(reminders == 1, $"giving up the last home reminds of the side {reminders} times, once is right");
            // The game sends its own for the one who stayed.
            List<Letter> sent = Find.LetterStack.LettersListForReading.Except(before).ToList();
            Log.Message($"[LivingWorld:test] afteryou: letters when the last home was given up: {string.Join(" | ", sent.Select(l => l.Label.Resolve()))}");
            Expect(!sent.Any(l => l is ChoiceLetter c && c.Text.Resolve().Contains(side)), "giving up the last home sent a letter about the side");
            Pledge("after the last home was given up");
            Expect(home.Destroyed && !Find.Maps.Contains(map), "the last home is still there");
            Expect(!Find.GameEnder.gameEnding, "the game ends although a caravan is on the road");
            LastRecords(stays);
        }

        /// <summary>The end, its Fall row, its chronicle entry and the ruin linked to them; the same before and after the reload.</summary>
        private static void LastRecords(string stays = null)
        {
            ColonyEnd end = Comp.lw_colonyEnds?.LastOrDefault();
            Expect(Comp.lw_colonyEnds is { Count: 1 } && end.name == lastName && end.tile == lastTile && end.cause == FallCause.Abandoned && end.byFactionId == -1,
                $"the end of the last home is missing or wrong: {Comp.lw_colonyEnds?.Count ?? 0} ends, {end?.name}, {end?.cause}");
            if (end == null) return;
            Expect(end.people >= 1 && (stays == null || end.names.Contains(stays) || end.people > ColonyEnds.MaxNames), $"who stayed is not named: {end.people} people, {end.names.ToCommaList()}");
            LegendRecord fall = Comp.legends.Find(r => r.id == end.legendId);
            Expect(fall is { kind: LegendKind.Fall, detail: nameof(FallCause.Abandoned) } && fall.place == lastName && LegendRecords.IsHome(fall), "the Fall row of the last home is missing or wrong");
            List<ChronicleEntry> told = Comp.chronicle.entries.Where(e => e.defName == "LW_ColonyFell").ToList();
            Expect(told.Count == entriesOfEnd + 1 && told[^1].text.Contains(lastName) && told[^1].text.Contains("Its people left it"), $"{told.Count} chronicle entries of the end, the last: {told.LastOrDefault()?.text}");
            DestroyedSettlement ruin = RuinAt(lastTile);
            Expect(ruin != null && !Marker(lastTile), "no ruin of the last home, or the game's marker beside it");
            Expect(RuinRow(lastTile) is { detail: nameof(FallCause.Abandoned) } row && row.place == lastName && row.causeId == end.legendId, "the row of the ruin is missing or not linked to the end");
            // The Legends page tells it once, by the ruin; it is no fact of a people.
            var page = new LegendView();
            page.Sync(Comp.legends, 1);
            foreach (LegendMode mode in new[] { LegendMode.Timeline, LegendMode.Places, LegendMode.Peoples })
            {
                var own = page.Build(mode, LegendFilter.None).Where(x => !x.IsHeader && LegendRecords.IsHome(x.record) && (x.record.id == end.legendId || x.record.causeId == end.legendId)).Select(x => x.record.kind).ToList();
                Expect(mode == LegendMode.Peoples ? own.Count == 0 : own.Count == 1 && own[0] == LegendKind.Ruin, $"the Legends page ({mode}) tells the end of the last home by {own.Count} rows: {string.Join(", ", own)}");
            }
            if (ruin == null) return;
            Expect(RuinExpeditions.FindRecord(Comp, ruin.ID) != null, "the ruin of the last home cannot be explored");
            TownStory story = TownStory.Read(Comp, ruin.Tile);
            Expect(story is { Ruin: true } && story.Name == lastName, "the page of the last home's ruin is missing or nameless: " + story?.Name);
        }

        private const int WarReward = 120;
        private static Faction thankful;
        private static int thankfulGoodwill;

        private static int WarThanks() => Comp.chronicle.entries.Count(e => e.defName == "LW_WarRequestDone");

        /// <summary>The caravan defeats the town an ally wants gone while the colony has no home: there is nowhere to send the silver yet.</summary>
        private static void WarRequestOnTheRoad()
        {
            Expect(Neighbourhood.Home == null, "the colony has a home, nothing is tested");
            War w = Sides.Current(Comp);
            // In a Core world the two sides can already be the only friendly factions.
            thankful = Comp.FactionById(w.playerSide);
            Faction enemy = Sides.Enemy(Comp);
            Settlement town = Find.WorldObjects.Settlements.First(s => s.Faction == enemy);
            thankfulGoodwill = Sides.After(thankful, 25);
            int thanks = WarThanks();
            Comp.warRequests.Clear();
            Demands.AddWarRequest(thankful, town, WarReward, 1);
            Demands.Notify_SettlementDestroyed(town.ID, town.Faction);
            Demands.Notify_SettlementDestroyed(town.ID, town.Faction);
            Demands.DailyCheck(Comp);
            Expect(thankful.PlayerGoodwill == sideGoodwill && WarThanks() == thanks, "the ally thanks a colony that has no home to send the silver to");
        }

        /// <summary>The reward comes once the colony has a home again, and once only.</summary>
        private static void WarRewardAtHome()
        {
            int thanks = WarThanks();
            Comp.lastWarRequestTick = Comp.lastTributeTick = Find.TickManager.TicksGame;
            for (int i = 0; i < 2; i++)
            {
                Demands.DailyCheck(Comp);
                Expect(WarThanks() == thanks + 1 && thankful.PlayerGoodwill == thankfulGoodwill, $"day {i + 1}: {WarThanks() - thanks} thanks for the town, goodwill {thankful.PlayerGoodwill} of {thankfulGoodwill}");
                var falling = new List<Thing>();
                ThingOwnerUtility.GetAllThingsRecursively(Home, ThingRequest.ForDef(ThingDefOf.Silver), falling);
                int pods = falling.Count(t => !t.Spawned && t.stackCount == WarReward);
                Expect(pods == 1, $"day {i + 1}: {pods} pods with the reward, one is right");
            }
            Expect(Comp.warRequests.Count == 0, "the request stays open after the reward");
            sideGoodwill = thankfulGoodwill; // the pledge must retain this one reward across the reload
            renown = Comp.chronicle.RenownScore();
        }

        /// <summary>The caravan settles on another tile, as the game's command does, so that the run has a map to save.</summary>
        private static void SettleElsewhere()
        {
            Caravan caravan = Find.WorldObjects.Caravans.First(c => c.IsPlayerControlled && c.PawnsListForReading.Any(p => p.IsFreeColonist));
            PlanetTile tile = SettleTile(caravan.Tile);
            caravan.pather.StopDead();
            caravan.Tile = tile;
            Settlement home = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
            Map map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, Find.World.info.initialMapSize, null);
            LongEventDrain.Drain("afteryou new home");
            CaravanEnterMapUtility.Enter(caravan, map, CaravanEnterMode.Center, CaravanDropInventoryMode.DropInstantly);
            home.Notify_MyMapSettled(map);
            Current.Game.CurrentMap = map;
            CameraJumper.TryHideWorld(); // the game shows the world when the last map goes; drawn on the way to the menu it would have none
            Expect(ColonyEnds.EndOf(Comp, home) == null && Comp.lw_colonyEnds is { Count: 1 }, "the new home is found ended");
        }

        /// <summary>A caravan explores the ruin of the last home, finds no goods and settles there: the ruin is gone, what happened stays told.</summary>
        private static void Back()
        {
            LastRecords();
            DestroyedSettlement ruin = RuinAt(lastTile);
            if (ruin == null) return;
            Pawn scout = Home.mapPawns.FreeColonistsSpawned.First(p => !p.Downed);
            Caravan caravan = CaravanExitMapUtility.ExitMapAndCreateCaravan(new[] { scout }, Faction.OfPlayer, Home.Tile, Home.Tile, PlanetTile.Invalid, sendMessage: false);
            caravan.pather.StopDead();
            caravan.Tile = ruin.Tile;
            bool? outlaws = RuinPeople.TestOutlaws;
            RuinPeople.TestOutlaws = false;
            try { RuinExpeditions.Enter(caravan, ruin); }
            finally { RuinPeople.TestOutlaws = outlaws; }
            Expect(ruin.HasMap, "the ruin of the last home cannot be entered");
            if (!ruin.HasMap) return;
            LongEventDrain.Drain("afteryou ruin");
            Map map = ruin.Map;
            Expect(RuinExpeditions.FindRecord(Comp, ruin.ID)?.finds is { Count: 0 }, "the ruin of the last home holds goods");
            Expect(scout.Map == map, "the scout is not on the ruin's map");
            SettleInExistingMapUtility.Settle(map);
            Settlement again = map.Parent as Settlement;
            Expect(again?.Faction is { IsPlayer: true } && ruin.Destroyed && RuinAt(lastTile) == null, "the ruin is still there after settling on it");
            Expect(ColonyEnds.EndOf(Comp, again) == null, "the new home on the old tile is found ended");
            Expect(Comp.lw_colonyEnds is { Count: 1 } && Comp.legends.Exists(r => r.id == Comp.lw_colonyEnds[0].legendId), "the end of the old home was forgotten");
        }
    }
}
