using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Plan "afteryou" (specs/v22.md part B, slice 1): what stays of a colony that ended. The hooks are on the game's own methods;
    /// the cases call what the hooks call, on the live colony and on fixtures, and leave the world as they found it. The record itself
    /// goes through the plan's save and reload.</summary>
    internal static partial class AfterYouChecks
    {
        private static readonly List<string> problems = new();
        private static int cases;
        private static string running = "";
        private const string SavedName = "Testhearth, saved";

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static Map Home => Neighbourhood.Home ?? throw new InvalidOperationException("no colony map");
        private static Settlement HomeTown => Home.Parent as Settlement ?? throw new InvalidOperationException("the colony map is no settlement");

        internal static void Register()
        {
            if (AutoTest.Plan != "afteryou") return;
            if (GenCommandLine.TryGetCommandLineArg("livingworld-afteryou", out string mode) && mode == "last")
            {
                RegisterLast();
                return;
            }
            AutoTest.BeforeSave.Add(() => Case("before the save", Stage));
            AutoTest.AfterReload.Add(() => Case("reload", Reloaded));
            AutoTest.Checks.Add(Run);
        }

        private static void Expect(bool ok, string message)
        {
            if (!ok) problems.Add($"afteryou {running}: {message}");
        }

        private static void Case(string name, Action body)
        {
            cases++;
            running = name;
            try { body(); }
            catch (Exception e) { problems.Add($"afteryou {name}: {e.GetType().Name}: {e.Message}"); }
        }

        private static IEnumerable<string> Run()
        {
            Case("hooks", Hooks);
            Case("a colony that lives", Lives);
            Case("the end", TheEnd);
            Case("a colony that moves", Moves);
            Case("the end by a sack", Sacked);
            Case("new wanderers after the end", Wanderers);
            Case("enemies who hold nothing", Harmless);
            Case("the people taken and buried", TakenAndBuried);
            Case("the ruin of a home left", Left);
            Case("the goods of a home left", LeftGoods);
            Case("the ruin of a home sacked", LeftAfterSack);
            Case("a home left after its end", LeftLater);
            Case("a home left as soon as it ended", EndedAndLeft);
            Case("a tile that is no ruin of ours", NoRuin);
            Case("a gravship that flies on", Gravship);
            Case("the peoples that fell", Credits);
            Case("the mod leaving", Removal);
            Log.Message($"[LivingWorld:test] afteryou: {cases} cases, {problems.Count} problems");
            return problems;
        }

        // ---- the save round trip ----

        private static void Stage()
        {
            Expect(Comp.lw_colonyEnds == null, "a record of an end before any colony ended");
            Comp.lw_colonyEnds = new List<ColonyEnd>
            {
                new ColonyEnd { name = SavedName, tile = HomeTown.Tile.tileId, ticks = SimClock.Now, byFactionId = int.MaxValue, byName = "The Gone", cause = FallCause.Razed, people = 3, names = { "Ada", "Bo", "Cy" }, legendId = 77 },
            };
        }

        private static void Reloaded()
        {
            ColonyEnd e = Comp.lw_colonyEnds?.FirstOrDefault(x => x.name == SavedName);
            Expect(e != null, "the record did not come back from the save");
            if (e == null) return;
            Expect(e.tile == HomeTown.Tile.tileId && e.cause == FallCause.Razed && e.people == 3 && e.legendId == 77 && e.byFactionId == int.MaxValue && e.byName == "The Gone", "the record came back changed");
            Expect(e.names.SequenceEqual(new[] { "Ada", "Bo", "Cy" }), "the names came back changed: " + e.names.ToCommaList());
            Comp.lw_colonyEnds.Remove(e);
            if (Comp.lw_colonyEnds.Count == 0) Comp.lw_colonyEnds = null;
        }

        // ---- the cases ----

        private static void Hooks()
        {
            Patches ending = Harmony.GetPatchInfo(AccessTools.Method(typeof(GameEnder), nameof(GameEnder.CheckOrUpdateGameOver)));
            Expect(ending != null && ending.Prefixes.Any(p => p.PatchMethod.DeclaringType == typeof(Patch_GameEnder_ColonyEnds))
                && ending.Postfixes.Any(p => p.PatchMethod.DeclaringType == typeof(Patch_GameEnder_ColonyEnds)), "the end of the game is not watched");
            Patches abandon = Harmony.GetPatchInfo(AccessTools.Method(typeof(Settlement), nameof(Settlement.Abandon)));
            Expect(abandon != null && abandon.Prefixes.Any(p => p.PatchMethod.DeclaringType == typeof(Patch_Settlement_Abandon))
                && abandon.Postfixes.Any(p => p.PatchMethod.DeclaringType == typeof(Patch_Settlement_Abandon)), "the abandoning of a home is not watched");
        }

        private static void Lives()
        {
            int legends = Comp.legends.Count, entries = Comp.chronicle.entries.Count;
            Find.GameEnder.CheckOrUpdateGameOver();
            Expect(!Find.GameEnder.gameEnding, "the game ends with the colony alive");
            Expect(Comp.lw_colonyEnds == null, "a living colony has a record of its end");
            Expect(ColonyEnds.EndOf(Comp, HomeTown) == null, "a living colony is found ended");
            Expect(Comp.legends.Count == legends && Comp.chronicle.entries.Count == entries, "the check of a living colony wrote something");
            Expect(ColonyEnds.Attacker(Home) == null, "an attacker holds a quiet colony");
        }

        /// <summary>The colony's end with nobody on the map but its own: nobody did it, every colonist is named, written once.</summary>
        private static void TheEnd()
        {
            Settlement home = HomeTown;
            int legends = Comp.legends.Count, entries = Comp.chronicle.entries.Count, renown = Legends.Renown(Comp);
            ColonyEnd end = null;
            LegendRecord fall = null;
            try
            {
                end = ColonyEnds.End(Comp, home, Home);
                Expect(Legends.Renown(Comp) == renown, $"the colony is famed for its own end: renown {renown}, then {Legends.Renown(Comp)}");
                Expect(end != null, "nothing was written");
                if (end == null) return;
                Expect(Comp.lw_colonyEnds is { Count: 1 } && Comp.lw_colonyEnds[0] == end, "the record is not in the list, or not alone");
                Expect(end.name == home.Label && end.tile == home.Tile.tileId && end.ticks == SimClock.Now, $"the record names {end.name} at {end.tile}");
                Expect(end.cause == FallCause.Collapsed && end.byFactionId == -1, $"nobody was there, yet the cause is {end.cause} by {end.byFactionId}");
                int colonists = Home.mapPawns.FreeColonistsSpawnedCount;
                Expect(end.people >= colonists, $"{end.people} people found, {colonists} colonists live here");
                Expect(end.names.Count == Math.Min(end.people, ColonyEnds.MaxNames), $"{end.names.Count} names for {end.people} people");
                Expect(end.names.SequenceEqual(end.names.OrderBy(n => n, StringComparer.Ordinal)), "the names are not sorted");
                Expect(end.names.All(n => Home.mapPawns.AllPawns.Any(p => p.LabelShort == n)), "a name of nobody here: " + end.names.ToCommaList());
                fall = Comp.legends.Find(r => r.id == end.legendId);
                Expect(fall != null && fall.kind == LegendKind.Fall && fall.factionA == Faction.OfPlayer.loadID && fall.factionB == -1 && fall.place == end.name
                    && fall.nameA == end.name && fall.tile == end.tile && fall.detail == nameof(FallCause.Collapsed), "the Fall row is missing or wrong");
                string row = fall == null ? "" : LegendRecords.Render(fall).StripTags();
                Expect(row.Contains(end.name) && row.Contains("collapsed") && !row.Contains("LW_"), "the Fall row reads: " + row);
                ChronicleEntry entry = Comp.chronicle.entries.LastOrDefault(e => e.defName == "LW_ColonyFell");
                Expect(entry != null && entry.involvesPlayer && entry.tile == home.Tile && entry.factionA == Faction.OfPlayer.loadID && entry.text.Contains(end.name)
                    && entry.text.Contains("Nobody of it was left"), "the chronicle entry is missing or wrong: " + entry?.text);
                Expect(Comp.chronicle.entries.Count == entries + 1 && Comp.legends.Count == legends + 1, "more than one entry and one row were written");

                // Once: the same home, found ended again, changes nothing.
                Expect(ColonyEnds.EndOf(Comp, home) == end, "the record of this home is not found again");
                Expect(ColonyEnds.End(Comp, home, Home) == null, "a second end was written");
                ColonyEnds.Notify_GameEnding();
                Expect(Comp.lw_colonyEnds.Count == 1 && Comp.chronicle.entries.Count == entries + 1 && Comp.legends.Count == legends + 1, "the game's own call wrote the end again");

                // The towns near the colony know of it; those far away do not.
                int near = 0, far = 0;
                foreach (Settlement town in Find.WorldObjects.Settlements)
                {
                    if (town.Faction == null || town.Faction.IsPlayer || Territory.LayerOf(town.Tile)?.IsRootSurface != true) continue;
                    float d = Find.WorldGrid.ApproxDistanceInTiles(town.Tile, home.Tile);
                    if (d > ColonyEnds.NearTiles + 1 && far < 2) far++;
                    else if (d <= ColonyEnds.NearTiles && near < 2) near++;
                    else continue;
                    TownStory story = TownStory.Read(Comp, town.Tile);
                    bool knows = story?.events.Any(e => e.defName == "LW_ColonyFell" && e.text.Contains(end.name) && e.player) == true;
                    Expect(knows == d <= ColonyEnds.NearTiles, $"{town.Label} at {d:0} tiles {(knows ? "knows" : "does not know")} of the end");
                    if (!knows || story == null) continue;
                    foreach ((string head, List<ProfileLine> lines) in TownTale.Sections(Comp, story))
                        foreach (ProfileLine line in lines)
                            Expect(!line.text.Contains("LW_") && !line.text.Contains("{"), $"a line of {town.Label} without its words: {line.text}");
                }
                Expect(near > 0, "no town within reach of the colony to remember it");
            }
            finally
            {
                Comp.lw_colonyEnds = null;
                if (fall != null) Comp.legends.Remove(fall);
                Comp.chronicle.entries.RemoveAll(e => e.defName == "LW_ColonyFell");
                Comp.chronicle.Revision++;
            }
        }

        /// <summary>The archonexus takes the colony to another tile: for a while its people are in no map and the game finds nobody. That is no
        /// end, unless there is still nobody once the new map stands.</summary>
        private static void Moves()
        {
            int legends = Comp.legends.Count;
            var ender = new GameEnder { gameEnding = true };
            System.Reflection.MethodInfo moving = AccessTools.PropertySetter(typeof(QuestPart_NewColony), nameof(QuestPart_NewColony.IsGeneratingNewColony));
            try
            {
                moving.Invoke(null, new object[] { true });
                Patch_GameEnder_ColonyEnds.Postfix(ender, false);
                Patch_GameEnder_ColonyEnds.Postfix(ender, true);
                Expect(Comp.lw_colonyEnds == null && Comp.legends.Count == legends, "a colony that moves is recorded as ended");
                moving.Invoke(null, new object[] { false });
                ender.gameEnding = false;
                Patch_GameEnder_ColonyEnds.Postfix(ender, true);
                ender.gameEnding = true;
                Patch_GameEnder_ColonyEnds.Postfix(ender, true);
                Expect(Comp.lw_colonyEnds == null, "a colony that arrived is recorded as ended");

                moving.Invoke(null, new object[] { true });
                Patch_GameEnder_ColonyEnds.Postfix(ender, false);
                moving.Invoke(null, new object[] { false });
                Patch_GameEnder_ColonyEnds.Postfix(ender, true);
                Expect(Comp.lw_colonyEnds is { Count: 1 }, "a colony that nobody reached is not recorded");
            }
            finally
            {
                moving.Invoke(null, new object[] { false });
                ForgetEnds(legends);
            }
        }

        /// <summary>Enemies on the map at the end: the end is a sack by the people with the most of them there.</summary>
        private static void Sacked()
        {
            Faction foe = Foe();
            var raiders = new List<Pawn>();
            LegendRecord fall = null;
            try
            {
                for (int i = 0; i < 2; i++) raiders.Add(Raider(foe, armed: true));
                Expect(ColonyEnds.Attacker(Home) == foe, "the raiders are not seen as holding the map");
                ColonyEnd end = ColonyEnds.End(Comp, HomeTown, Home);
                Expect(end != null && end.cause == FallCause.Razed && end.byFactionId == foe.loadID, $"the sack is {end?.cause} by {end?.byFactionId}, not {foe.Name}");
                if (end == null) return;
                Expect(end.names.All(n => raiders.All(p => p.LabelShort != n)), "a raider is named among the colony's people");
                fall = Comp.legends.Find(r => r.id == end.legendId);
                string row = fall == null ? "" : LegendRecords.Render(fall).StripTags();
                Expect(fall != null && fall.factionB == foe.loadID && fall.detail == nameof(FallCause.Razed) && row.Contains("razed by " + foe.Name), "the Fall row of a sack reads: " + row);
                ChronicleEntry entry = Comp.chronicle.entries.LastOrDefault(e => e.defName == "LW_ColonyFell");
                Expect(entry != null && entry.factionB == foe.loadID && entry.text.Contains("fell to " + foe.Name), "the chronicle entry of a sack reads: " + entry?.text);
            }
            finally
            {
                foreach (Pawn p in raiders)
                    if (!p.Destroyed) p.Destroy();
                Comp.lw_colonyEnds = null;
                if (fall != null) Comp.legends.Remove(fall);
                Comp.chronicle.entries.RemoveAll(e => e.defName == "LW_ColonyFell");
                Comp.chronicle.Revision++;
            }
        }

        /// <summary>The home was sacked and the player goes on with new wanderers, by the game's own incident: when they end as well, nobody did
        /// it, and the home has an end of theirs.</summary>
        private static void Wanderers()
        {
            int legends = Comp.legends.Count;
            Pawn raider = null, wanderer = null;
            GameInitData init = Current.Game.InitData;
            try
            {
                raider = Raider(Foe(), armed: true);
                ColonyEnd first = ColonyEnds.End(Comp, HomeTown, Home);
                Expect(first?.cause == FallCause.Razed, $"the first end is {first?.cause}");
                raider.Destroy();
                wanderer = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                Current.Game.InitData = new GameInitData();
                Find.GameInitData.startingAndOptionalPawns.Add(wanderer);
                Find.GameInitData.startingPossessions[wanderer] = new List<ThingDefCount>();
                Expect(IncidentDefOf.GameEndedWanderersJoin.Worker.TryExecute(new IncidentParms { target = Home, forced = true }) && wanderer.Map == Home, "no wanderer came");
                Expect(ColonyEnds.EndOf(Comp, HomeTown) == null, "the wanderers' home is found ended");
                ColonyEnd second = ColonyEnds.End(Comp, HomeTown, Home);
                Expect(second != null && second != first && second.cause == FallCause.Collapsed && second.byFactionId == -1, $"the wanderers' end is {second?.cause} by {second?.byName}");
                Expect(ColonyEnds.EndOf(Comp, HomeTown) == second && ColonyEnds.End(Comp, HomeTown, Home) == null, "the wanderers' end is not the one found, or was written twice");
            }
            finally
            {
                Current.Game.InitData = init;
                if (raider is { Destroyed: false }) raider.Destroy();
                if (wanderer is { Destroyed: false }) wanderer.Destroy();
                ForgetEnds(legends);
            }
        }

        /// <summary>A prisoner of hostile people and an enemy without a weapon did not sack the colony.</summary>
        private static void Harmless()
        {
            Faction foe = Foe();
            Pawn held = null, unarmed = null;
            try
            {
                held = Raider(foe, armed: false);
                held.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                Expect(ColonyEnds.Attacker(Home) == null, "a prisoner holds the colony");
                unarmed = Raider(foe, armed: false);
                Expect(ColonyEnds.Attacker(Home) == null, "an enemy without a weapon holds the colony");
            }
            finally
            {
                held?.Destroy();
                unarmed?.Destroy();
            }
        }

        /// <summary>Whom raiders took and who lies in a grave were people of the colony as well; two homes that end together count nobody twice.</summary>
        private static void TakenAndBuried()
        {
            Faction foe = Foe();
            Pawn taken = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer), dead = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            Corpse corpse = null;
            var grave = (Building_Grave)ThingMaker.MakeThing(ThingDefOf.Grave);
            try
            {
                int before = ColonyEnds.People(Home, new List<string>());
                foe.kidnapped.KidnappedPawnsListForReading.Add(taken);
                Expect(ColonyEnds.People(Home, new List<string>()) == before + 1, "a colonist held by raiders is not counted");

                GenSpawn.Spawn(grave, CellFinder.RandomSpawnCellForPawnNear(Home.Center, Home), Home);
                dead.health.SetDead();
                corpse = dead.MakeCorpse(null, null);
                Expect(grave.TryAcceptThing(corpse), "the grave does not take the corpse");
                Expect(ColonyEnds.People(Home, new List<string>()) == before + 2, "a buried colonist is not counted");

                var seen = new HashSet<int>();
                ColonyEnds.People(Home, new List<string>(), seen);
                Expect(ColonyEnds.People(null, new List<string>(), seen) == 0, "a second home counts the people taken again");
            }
            finally
            {
                foe.kidnapped.KidnappedPawnsListForReading.Remove(taken);
                taken.Destroy();
                corpse?.Destroy();
                if (!dead.Destroyed) dead.Destroy();
                if (grave.Spawned) grave.Destroy();
            }
        }

        /// <summary>A home the player walks away from: the game's nameless marker becomes a ruin with the home's name, abandoned.</summary>
        private static void Left() => WithFixture("Oldhearth", null, (state, ruin, legend) =>
        {
            Expect(legend.detail == nameof(FallCause.Abandoned) && legend.factionB == -1 && legend.causeId == -1, $"the ruin's row says {legend.detail} by {legend.factionB}, cause {legend.causeId}");
            string row = LegendRecords.Render(legend).StripTags();
            Expect(row.Contains("Oldhearth, your home, was abandoned"), "the ruin's row reads: " + row);
            TownStory story = TownStory.Read(Comp, ruin.Tile);
            Expect(story is { Ruin: true } && story.Name == "Oldhearth", "the ruin's page is missing or nameless: " + story?.Name);
            if (story == null) return;
            string opening = TownTale.Sections(Comp, story).FirstOrDefault().lines?.Select(l => l.text).FirstOrDefault() ?? "";
            Expect(opening.Contains("Its people left it"), "the ruin's page opens with: " + opening);
            Expect(TownTale.Sections(Comp, story).All(s => s.lines.All(l => !l.text.Contains("LW_") && !l.text.Contains("{"))), "a line of the ruin's page without its words");
            var told = TownTale.Sections(Comp, story).SelectMany(s => s.lines).Select(l => l.text.StripTags()).ToList();
            Expect(told.Any(t => t.Contains("Oldhearth, your home, was abandoned")) && !told.Any(t => t.Contains("Year " + legend.year)), "the ruin's page tells the year twice: " + string.Join(" | ", told));
            Expect(!told.Contains("LW_TownStory_NoFounder".Translate().Resolve().StripTags()), "nobody remembers who settled the player's own home");
            var places = LegendsExport.Build(Comp).sections.First(s => s.id == "settlements").blocks;
            Expect(places.Any(b => b.heading.Contains("Oldhearth")), "the exported chronicle does not name the ruin of the home among its places");
        });

        /// <summary>A home left holds no goods for a caravan, not even the ones a ruin gets when nobody knows what was in it: settling, leaving
        /// and exploring again would never end.</summary>
        private static void LeftGoods() => WithFixture("Barehearth", null, (state, ruin, legend) =>
        {
            Caravan caravan = RuinChecks.MakeCaravan(ruin);
            try
            {
                RuinExpedition record = RuinExpeditions.Begin(caravan, ruin);
                Expect(record != null, "a caravan cannot explore the ruin of a home");
                Expect(record?.finds is { Count: 0 } && record.snapshot, $"the ruin of a home holds goods: {(record == null ? "" : RuinExpeditions.GoodsText(record))}");
                Expect(RuinExpeditions.FallbackFinds(Comp, legend, ruin.ID).Count == 0, "a ruin of a home without a record gets goods");
            }
            finally { RuinChecks.CleanupCaravan(caravan); }
        });

        /// <summary>A home abandoned after its people fell: the ruin is razed by the people who held it, and its row names the end's row as its cause.</summary>
        private static void LeftAfterSack()
        {
            Faction foe = Find.FactionManager.AllFactionsVisible.Where(f => f.def.humanlikeFaction && !f.IsPlayer).OrderBy(f => f.loadID).FirstOrDefault();
            if (foe == null)
            {
                problems.Add("afteryou the ruin of a home sacked: no other people in the world");
                return;
            }
            WithFixture("Losthearth", foe, (state, ruin, legend) =>
            {
                Expect(legend.detail == nameof(FallCause.Razed) && legend.factionB == foe.loadID && legend.nameB == foe.Name, $"the ruin's row says {legend.detail} by {legend.nameB}");
                Expect(legend.causeId == 4242, $"the ruin's row has cause {legend.causeId}, not the end's row");
                string row = LegendRecords.Render(legend).StripTags();
                Expect(row.Contains("Losthearth, your home, was razed by " + foe.Name), "the ruin's row reads: " + row);
                TownStory story = TownStory.Read(Comp, ruin.Tile);
                string opening = story == null ? "" : TownTale.Sections(Comp, story).FirstOrDefault().lines?.Select(l => l.text).FirstOrDefault() ?? "";
                Expect(opening.Contains("razed") && opening.Contains(foe.Name), "the ruin's page opens with: " + opening);
            }, home => new ColonyEnd { name = home.Label, tile = home.Tile.tileId, ticks = SimClock.Now, byFactionId = foe.loadID, byName = foe.Name, cause = FallCause.Razed, legendId = 4242 });
        }

        /// <summary>The home is abandoned after those who sacked it left its map, and their people are no more: the ruin and the towns near it still
        /// know them from the record of the end. A home whose end nobody caused was left by its people.</summary>
        private static void LeftLater()
        {
            WithFixture("Latehearth", null, (state, ruin, legend) =>
            {
                Expect(legend.detail == nameof(FallCause.Razed) && legend.factionB == int.MaxValue && legend.nameB == "The Gone" && legend.causeId == 4242,
                    $"the ruin's row says {legend.detail} by {legend.nameB}, cause {legend.causeId}");
                Expect(LegendRecords.Render(legend).StripTags().Contains("Latehearth, your home, was razed by The Gone"), "the ruin's row reads: " + LegendRecords.Render(legend).StripTags());
                Expect(ColonyEnds.Text(Comp.lw_colonyEnds[0]).StripTags().Contains("fell to The Gone"), "a town tells: " + ColonyEnds.Text(Comp.lw_colonyEnds[0]).StripTags());
            }, home => new ColonyEnd { name = home.Label, tile = home.Tile.tileId, ticks = SimClock.Now, byFactionId = int.MaxValue, byName = "The Gone", cause = FallCause.Razed, legendId = 4242 });
            WithFixture("Emptyhearth", null, (state, ruin, legend) =>
                    Expect(legend.detail == nameof(FallCause.Abandoned) && legend.factionB == -1 && legend.causeId == 4242, $"the ruin's row says {legend.detail} by {legend.nameB}, cause {legend.causeId}"),
                home => new ColonyEnd { name = home.Label, tile = home.Tile.tileId, ticks = SimClock.Now, cause = FallCause.Collapsed, legendId = 4242 });
        }

        /// <summary>A home abandoned as soon as its colony ended: the chronicle's entry of the end does not take the opening from the ruin's page.</summary>
        private static void EndedAndLeft()
        {
            Opens("Coldhearth", null, FallCause.Collapsed, "Its people left it");
            Opens("Ashhearth", "The Gone", FallCause.Razed, "The Gone razed it");
        }

        private static void Opens(string name, string byName, FallCause cause, string words) => WithFixture(name, null, (state, ruin, legend) =>
        {
            int entries = Comp.chronicle.entries.Count;
            try
            {
                Comp.chronicle.Record(LWChronicleDefOf.LW_ColonyFell, ColonyEnds.Text(Comp.lw_colonyEnds[0]), Faction.OfPlayer, tile: ruin.Tile, involvesPlayer: true, silent: true);
                Expect(Comp.chronicle.entries.Count == entries + 1, "the end is not in the chronicle");
                TownStory story = TownStory.Read(Comp, ruin.Tile);
                string opening = story == null ? "" : TownTale.Sections(Comp, story).FirstOrDefault().lines?.Select(l => l.text).FirstOrDefault() ?? "";
                Expect(opening.Contains(words), $"the page of a home that ended ({cause}) and was left opens with: {opening}");
            }
            finally { if (Comp.chronicle.entries.Count > entries) Comp.chronicle.entries.RemoveAt(Comp.chronicle.entries.Count - 1); }
        }, home => new ColonyEnd { name = home.Label, tile = home.Tile.tileId, ticks = SimClock.Now, byFactionId = byName == null ? -1 : int.MaxValue, byName = byName, cause = cause, legendId = 4242 });

        /// <summary>No ruin where the game left no marker of the home, where something else holds the tile, or when another mod's ruin cannot be
        /// explored: whatever stands on the tile stays as it is.</summary>
        private static void NoRuin()
        {
            int legends = Comp.legends.Count;
            NoRuinCase("no marker of the game", marker: false, null);
            PlanetTile other = PlanetTile.Invalid;
            NoRuinCase("a camp of another mod on the tile", marker: true, tile =>
            {
                WorldObject camp = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Camp);
                camp.Tile = other = tile;
                camp.SetFaction(Faction.OfPlayer);
                Find.WorldObjects.Add(camp);
                return () => Expect(camp.Spawned && Find.WorldObjects.MapParentAt(other) == camp, "the camp on the tile is gone");
            });
            System.Reflection.FieldInfo def = AccessTools.Field(typeof(PlanetLayerDef), "destroyedSettlementWorldObjectDef");
            PlanetLayerDef layer = HomeTown.Tile.LayerDef;
            object before = def.GetValue(layer);
            try { NoRuinCase("a ruin def of another mod", marker: true, tile => { def.SetValue(layer, WorldObjectDefOf.Camp); return null; }); }
            finally { def.SetValue(layer, before); }
            Expect(Comp.legends.Count == legends, "a ruin's row was written without a ruin");
        }

        private static void NoRuinCase(string what, bool marker, Func<PlanetTile, Action> prepare)
        {
            Settlement fixture = Fixture("Strangehearth", out PlanetTile tile);
            try
            {
                ColonyEnds.AbandonState state = ColonyEnds.BeforeAbandon(fixture, false);
                fixture.Destroy();
                WorldObject left = marker ? AddMarker(tile) : null;
                Action after = prepare?.Invoke(tile);
                DestroyedSettlement ruin = null;
                try { ruin = ColonyEnds.AfterAbandon(state); }
                catch (Exception e) { Expect(false, $"{what}: {e.GetType().Name}: {e.Message}"); }
                Expect(ruin == null && Find.WorldObjects.DestroyedSettlementAt(tile) == null, what + ": a ruin was made");
                Expect(left == null || left.Spawned, what + ": the game's marker is gone");
                after?.Invoke();
            }
            finally { ClearTile(tile); }
        }

        private static void Gravship()
        {
            Settlement fixture = Fixture("Flyinghearth", out PlanetTile tile);
            try
            {
                Expect(ColonyEnds.BeforeAbandon(fixture, wasGravshipLaunch: true) == null, "a gravship launch would leave a ruin");
                Expect(ColonyEnds.BeforeAbandon(fixture, wasGravshipLaunch: false) != null, "a plain abandoning leaves nothing");
            }
            finally { fixture.Destroy(); }
        }

        /// <summary>The end credits count the peoples that fell in your years; a home you left is none of them.</summary>
        private static void Credits()
        {
            var input = new EndInput { colony = "Testcolony", stood = "3 years", startYear = 5500, renownTier = 1, friends = 4 };
            var town = new LegendRecord { kind = LegendKind.Fall, year = 5502, factionA = int.MaxValue };
            var home = new LegendRecord { kind = LegendKind.Fall, year = 5502, factionA = Faction.OfPlayer.loadID, place = "Oldhearth", detail = nameof(FallCause.Abandoned) };
            List<string> without = EndCredits.Lines(new[] { town }, input), with = EndCredits.Lines(new[] { town, home }, input);
            Expect(without.Count > 0 && with.SequenceEqual(without), "a home left counts among the peoples that fell: " + string.Join(" | ", with).StripTags());
        }

        private static void Removal()
        {
            Settlement fixture = Fixture("Goneheart", out PlanetTile tile);
            Comp.preparedForRemoval = true;
            try
            {
                Expect(ColonyEnds.End(Comp, HomeTown, Home) == null && Comp.lw_colonyEnds == null, "a save prepared for removal records an end");
                Expect(ColonyEnds.BeforeAbandon(fixture, false) == null, "a save prepared for removal watches an abandoning");
            }
            finally
            {
                Comp.preparedForRemoval = false;
                fixture.Destroy();
            }
        }

        // ---- fixtures ----

        private static Faction Foe() => Find.FactionManager.AllFactionsVisible.Where(f => f.def.humanlikeFaction && !f.defeated && !f.temporary && !f.IsPlayer && f.HostileTo(Faction.OfPlayer))
            .OrderBy(f => f.loadID).FirstOrDefault() ?? throw new InvalidOperationException("no hostile people in the world");

        /// <summary>One of these people at the edge of the colony's map, with a knife or with nothing in hand.</summary>
        private static Pawn Raider(Faction foe, bool armed)
        {
            Pawn p = TestPeople.New(foe.RandomPawnKind(), foe);
            p.equipment.DestroyAllEquipment();
            if (armed) p.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(ThingDefOf.MeleeWeapon_Knife, ThingDefOf.Steel));
            if (!CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(Home) && !c.Fogged(Home), Home, 0f, out IntVec3 cell)) throw new InvalidOperationException("no edge cell");
            GenSpawn.Spawn(p, cell, Home);
            return p;
        }

        /// <summary>Takes the ends a case wrote away again, with their rows and chronicle entries.</summary>
        private static void ForgetEnds(int legends)
        {
            Comp.lw_colonyEnds = null;
            Comp.legends.RemoveRange(legends, Comp.legends.Count - legends);
            Comp.chronicle.entries.RemoveAll(e => e.defName == "LW_ColonyFell");
            Comp.chronicle.Revision++;
        }

        private static PlanetTile EmptyTile()
        {
            PlanetTile home = HomeTown.Tile;
            for (int i = 0; i < Find.WorldGrid.TilesCount; i++)
            {
                var tile = new PlanetTile(i, home.Layer);
                if (!Find.WorldObjects.AnyWorldObjectAt(tile) && Find.WorldGrid.ApproxDistanceInTiles(tile, home) is > 3f and < 20f && !Find.World.Impassable(tile)
                    && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(tile)) return tile;
            }
            throw new InvalidOperationException("no empty tile near the colony");
        }

        private static Settlement Fixture(string name, out PlanetTile tile)
        {
            tile = EmptyTile();
            var s = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            s.Tile = tile;
            s.SetFaction(Faction.OfPlayer);
            s.Name = name;
            Find.WorldObjects.Add(s);
            return s;
        }

        /// <summary>The nameless marker the game leaves where a home was abandoned.</summary>
        private static WorldObject AddMarker(PlanetTile tile)
        {
            WorldObject marker = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.AbandonedSettlement);
            marker.Tile = tile;
            marker.SetFaction(Faction.OfPlayer);
            Find.WorldObjects.Add(marker);
            return marker;
        }

        private static void ClearTile(PlanetTile tile)
        {
            foreach (WorldObject o in Find.WorldObjects.AllWorldObjects.Where(o => o.Tile == tile && o.Faction is { IsPlayer: true }).ToList())
                if (!o.Destroyed) o.Destroy();
        }

        /// <summary>A home of the player on an empty tile is abandoned as the game does it (destroyed, its marker left), with our hooks
        /// around it; <paramref name="by"/> holds the map at the end. The ruin and its row are handed to the body and taken away after.</summary>
        private static void WithFixture(string name, Faction by, Action<ColonyEnds.AbandonState, DestroyedSettlement, LegendRecord> body, Func<Settlement, ColonyEnd> endBefore = null)
        {
            Settlement fixture = Fixture(name, out PlanetTile tile);
            DestroyedSettlement ruin = null;
            LegendRecord legend = null;
            int legends = Comp.legends.Count;
            try
            {
                ColonyEnds.AbandonState state = ColonyEnds.BeforeAbandon(fixture, false);
                Expect(state != null && state.label == name && state.tile == tile, "the home's name and tile were not taken before the abandoning");
                if (state == null) return;
                state.by = by;
                if (endBefore != null) Comp.lw_colonyEnds = new List<ColonyEnd> { endBefore(fixture) };
                // What the game does in Settlement.Abandon.
                fixture.Destroy();
                AddMarker(tile);

                ruin = ColonyEnds.AfterAbandon(state);
                Expect(ruin != null && ruin.Tile == tile && ruin.Spawned && Find.WorldObjects.DestroyedSettlementAt(tile) == ruin, "no ruin on the home's tile");
                Expect(!Find.WorldObjects.AllWorldObjects.Any(o => o is AbandonedSettlement && o.Tile == tile), "the game's nameless marker is still there");
                Expect(ruin?.GetComponent<RuinExpeditionComp>() != null, "the ruin cannot be explored");
                legend = Comp.legends.Count > legends ? Comp.legends[^1] : null;
                Expect(legend is { kind: LegendKind.Ruin } && legend.place == name && legend.nameA == Faction.OfPlayer.Name && legend.factionA == Faction.OfPlayer.loadID && legend.tile == tile.tileId
                    && LegendRecords.IsHome(legend), "the ruin's row is missing or wrong");
                if (ruin == null || legend == null) return;
                RuinExpedition record = RuinExpeditions.FindRecord(Comp, ruin.ID);
                Expect(record != null && record.legendId == legend.id, "the ruin has no record to explore it by");
                string here = record == null ? "" : RuinExpeditions.StoryText(Comp, ruin, record, includeGoods: false).StripTags();
                Expect(here.Contains($"the ruins of {name}, once a town of {Faction.OfPlayer.Name}"), "a caravan at the ruin reads: " + here);
                Expect(ColonyEnds.AfterAbandon(state) == null && Comp.legends.Count == legends + 1, "a second ruin on the same tile");
                body(state, ruin, legend);
            }
            finally
            {
                if (ruin is { Destroyed: false }) ruin.Destroy();
                ClearTile(tile);
                if (legend != null) Comp.legends.Remove(legend);
                Comp.lw_colonyEnds = null;
            }
        }
    }
}
