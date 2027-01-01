using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.BaseGen;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Headless plan "ruins": refusal, actual map/cargo, deterministic fallback, reload, and removal preparation.</summary>
    internal static class RuinChecks
    {
        private sealed class Fixture
        {
            internal DestroyedSettlement ruin;
            internal RuinExpedition record;
            internal Map map;
            internal Caravan caravan;
        }

        private static readonly List<string> problems = new List<string>();
        private static Fixture fixture, removalFixture;
        private static bool ran, reloadPending, reloadChecked, removalChecked;
        private static int savedRuinId, savedCaravanId, savedThingCount;
        private static int savedRemovalRuinId, savedRemovalCaravanId;
        private static int savedRoadRuinId = -1, savedRoadCaravanId = -1;

        internal static void Register()
        {
            if (AutoTest.Plan != "ruins") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Finish);
        }

        private static void Run()
        {
            ran = true;
            Case("R1", R1);
            Case("R2", R2);
            Case("dead slaves", DeadSlaves);
            Case("existing map", ExistingMap);
            Case("R3", R3);
            Case("R6", R6);
            Case("R7", R7);
            Case("R8", R8);
            Case("R9", R9);
            Case("R10", R10);
            Case("ambushed order", AmbushedOrder);
            Case("entry recovery", EntryRecovery);
            Case("split goods", SplitGoods);
            Case("R11", R11);
            Case("R12", R12);
            Case("R13", R13);
            Case("retained orders", RetainedOrders);
            Case("R14", R14);
            Case("R15", R15);
            Case("R16", R16);
            Case("R17", R17);
        }

        private static void Case(string id, Action body)
        {
            int before = problems.Count;
            try
            {
                body();
                Log.Message(problems.Count == before ? $"[LivingWorld:test] ruins {id}: PASS" : $"[LivingWorld:test] ruins {id}: FAIL");
            }
            catch (Exception e)
            {
                problems.Add($"{id}: {e.GetBaseException().Message}");
                Log.Message($"[LivingWorld:test] ruins {id}: FAIL {e.GetBaseException().Message}");
            }
        }

        private static void Expect(string id, bool ok, string message)
        {
            if (!ok) problems.Add($"{id}: {message}");
        }

        private sealed class VehicleFixture
        {
            public VehicleFixture vehiclePather;
            public CaravanArrivalAction ArrivalAction { get; set; }
            public int stops;
            public void StopDead() { stops++; ArrivalAction = null; }
        }

        private static void R1()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            int before = comp.lw_ruinExpeditions?.Count ?? 0;
            var vehicle = new VehicleFixture { vehiclePather = new VehicleFixture { ArrivalAction = new RuinCaravanArrivalAction() } };
            VehiclesCompat.StopRuinOrder(vehicle);
            VehiclesCompat.StopRuinOrder(vehicle);
            Expect("R1", vehicle.vehiclePather.stops == 1 && vehicle.vehiclePather.ArrivalAction == null, "vehicle order was not cleared exactly once");
            Expect("R1", !RuinExpeditions.CanVisit(null, null), "null caravan/ruin was accepted");
            Expect("R1", !RuinExpeditions.Options(null, null).Any(), "null component offered an action");
            Expect("R1", (comp.lw_ruinExpeditions?.Count ?? 0) == before, "refusal changed expedition records");

            string path = System.IO.Path.Combine(GenFilePaths.ConfigFolderPath, $"lw-find-{Guid.NewGuid():N}.xml");
            try
            {
                var find = new RuinFind { thingDefName = "Steel", count = 5 };
                Scribe.saver.InitSaving(path, "Find");
                try { find.ExposeData(); }
                finally { Scribe.saver.FinalizeSaving(); }
                string xml = System.IO.File.ReadAllText(path);
                Expect("R1", xml.Contains("<thing>Steel</thing>") && !xml.Contains("<things") && !xml.Contains("<quantities"),
                    "inactive find wrote empty tracking lists");
            }
            finally { System.IO.File.Delete(path); }
        }

        private static void ExistingMap()
        {
            Fixture f = MakeFixture();
            try
            {
                Map map = f.map;
                ThingDef lamp = DefDatabase<ThingDef>.GetNamed("StandingLamp");
                IntVec3 cell = map.AllCells.First(c => c.Standable(map) && c.GetThingList(map).Count == 0
                    && GenSpawn.CanSpawnAt(lamp, c, map, Rot4.North, canWipeEdifices: false));
                Thing building = GenSpawn.Spawn(lamp, cell, map);
                Pawn pawn = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(cell, map, 5), map);
                RuinMapGeneration.PrepareExistingMap(map, new RuinExpedition { ruinId = f.ruin.ID });
                Expect("existing map", pawn.Spawned && building.Spawned, "a prior occupant or powered building vanished");
            }
            finally { CleanupFixture(f); }
        }

        // Give the game's display step one outdoor spot and a certain draw, regardless of the town's ideology.
        private static Pawn displayCandidate;

        private static void PickCandidate(ref PawnGenerationRequest __0)
        {
            if (__0.KindDef != PawnKindDefOf.Slave) return;
            __0.Faction = displayCandidate.Faction;
            __0.MinChanceToRedressWorldPawn = 1f;
            __0.RedressValidator = p => p == displayCandidate;
        }

        private static void DeadSlaves()
        {
            if (!ModsConfig.IdeologyActive) return;
            Map map = fixture.map;
            IntVec3 spot = map.AllCells.First(c => c.Standable(map) && !c.Roofed(map) && !c.CloseToEdge(map, 2)
                && GenAdj.AdjacentCellsAndInside.All(offset => (c + offset).GetEdifice(map) == null));
            Faction faction = Find.FactionManager.GetFactions(allowNonHumanlike: false).First(f => !f.IsPlayer);
            Pawn former = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            former.records.RecordsTickMothballed(GenDate.TicksPerDay);
            former.SetFaction(faction);
            Pawn relative = TestPeople.New(PawnKindDefOf.Colonist, faction);
            relative.relations.AddDirectRelation(PawnRelationDefOf.Parent, fixture.caravan.PawnsListForReading.First());
            var target = AccessTools.Method(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) });
            var rig = new Harmony(LivingWorldStartup.HarmonyId + ".ruin");
            Map previous = BaseGen.globalSettings.map;
            int before = BaseGen.symbolStack.Count;
            try
            {
                BaseGen.globalSettings.map = map;
                rig.Patch(target, prefix: new HarmonyMethod(typeof(RuinChecks), nameof(PickCandidate)));
                foreach (Pawn p in new[] { former, relative })
                {
                    Find.WorldPawns.PassToWorld(p);
                    displayCandidate = p;
                    string who = p == former ? "former colonist" : "colonist's relative";
                    Expect("dead slaves", PawnUtility.EverBeenColonistOrTameAnimal(p) == (p == former)
                        && !Figures.ShouldKeep(p) && Find.WorldPawns.GetSituation(p) == WorldPawnSituation.Free, $"no free {who}");
                    new SymbolResolver_TerrorBuildings().Resolve(new ResolveParams
                        { rect = CellRect.SingleCell(spot), faction = faction, settlementDontGeneratePawns = true });
                    Expect("dead slaves", !p.Dead && Find.WorldPawns.Contains(p), $"the ruin took the {who}");
                }
                Expect("dead slaves", BaseGen.symbolStack.Count == before, "the ruin ordered a corpse for display");
            }
            finally
            {
                rig.Unpatch(target, HarmonyPatchType.Prefix, rig.Id);
                displayCandidate = null;
                BaseGen.globalSettings.map = previous;
                while (BaseGen.symbolStack.Count > before) BaseGen.symbolStack.Pop().resolveParams.singleThingToSpawn?.Destroy();
                foreach (Pawn p in new[] { former, relative })
                    if (!p.Destroyed) p.Destroy();
            }
        }

        private static void R2()
        {
            fixture = MakeFixture();
            Map map = fixture.map;
            RuinExpedition record = fixture.record;
            Expect("R2", map.Size.x == 120 && map.Size.z == 120, "map is not 120x120");
            Expect("R2", map.listerThings.ThingsOfDef(ThingDefOf.Wall).Count > 0, "no walls remain");
            Expect("R2", RuinMapGeneration.LandLost == 0, $"the ruin destroyed {RuinMapGeneration.LandLost} rocks, geysers or animals that were there before the town: RuinTown may only touch what is not in its `before` set");
            Expect("R2", record.findsSpawned && record.finds.Any(f => f.thingIds?.Count > 0), "no finds were spawned");
            Expect("R2", map.mapPawns.AllPawnsSpawned.All(RuinMapGeneration.WildAnimal), "people remain on the ruin map");
            Expect("R2", !map.listerThings.AllThings.Any(Prohibited), "turret, trap, or power content remains");
            string place = RuinExpeditions.KnownPlace(LivingWorldComponent.Instance, fixture.ruin);
            Expect("R2", !place.NullOrEmpty(), "a razed town left no name for its ruin: the inspect pane cannot say whose ruins these are");
            LivingWorldComponent world = LivingWorldComponent.Instance;
            var cached = world.ruinInspection;
            Expect("R2", fixture.ruin.GetInspectString().Contains(place), $"the ruin's inspect pane does not show the town's name ({place}): look at Patch_WorldObject_GetInspectString_RuinName");

            Expect("R2", ReferenceEquals(cached, world.ruinInspection), "a second inspection searched the legends again");
            int binding = record.legendId;
            try
            {
                record.legendId = int.MaxValue;
                Expect("R2", RuinExpeditions.KnownPlace(world, fixture.ruin) == null, "kept the old name after rebinding");
                cached = world.ruinInspection;
                Expect("R2", RuinExpeditions.KnownPlace(world, fixture.ruin) == null && ReferenceEquals(cached, world.ruinInspection), "did not cache a missing legend");
            }
            finally { record.legendId = binding; }
            Expect("R2", RuinExpeditions.KnownPlace(world, fixture.ruin) == place, "kept a miss after restoring the binding");

            var finds = new HashSet<int>(record.finds.Where(f => f.thingIds != null).SelectMany(f => f.thingIds));
            Expect("R2", !map.listerThings.AllThings.Any(t => t.def == ThingDefOf.Silver && !finds.Contains(t.thingIDNumber)), "the town's own silver is still there");
            RuinFind planned = record.finds.First(f => f.thingIds?.Count > 0);
            Thing carried = map.listerThings.AllThings.First(t => t.thingIDNumber == planned.thingIds[0]);
            carried.DeSpawn();
            CaravanInventoryUtility.GiveThing(fixture.caravan, carried);
            Expect("R2", CaravanInventoryUtility.AllInventoryItems(fixture.caravan).Any(t => t.thingIDNumber == carried.thingIDNumber),
                "the test caravan did not receive the find");
            removalFixture = MakeFixture();
            // Somebody stays inside: the game closes a map nobody is on.
            foreach (Fixture f in new[] { fixture, removalFixture })
                CaravanEnterMapUtility.Enter(MakeCaravan(f.ruin), f.map, CaravanEnterMode.Edge, CaravanDropInventoryMode.DoNotDrop, draftColonists: false);
        }

        /// <summary>A town that fell sixty years ago is overgrown inside its houses, and no field stands in rows.</summary>
        private static void R6()
        {
            var fall = new LegendRecord { year = 5500, day = 59 };
            foreach (int years in new[] { 2, 5, 15 })
            {
                long anniversary = (long)years * GenDate.TicksPerYear + fall.day * GenDate.TicksPerDay;
                Expect("R6", RuinMapGeneration.AgeYears(fall, anniversary - 1) == years - 1
                    && RuinMapGeneration.AgeYears(fall, anniversary) == years, "the ruin aged before the anniversary of its fall");
            }
            DestroyedSettlement old = EnterRuin(60);
            if (old == null) throw new InvalidOperationException("no old ruin could be entered");
            int open = RuinMapGeneration.OpenInHouses, grown = RuinMapGeneration.GrownInHouses;
            Log.Message($"[LivingWorld:test] ruins R6: {old.Map.Biome.label}, {open} house cells under the sky, {grown} overgrown");
            Expect("R6", open >= 20, $"only {open} house cells are open to the sky: RuinTown should take most roofs");
            Expect("R6", grown >= Math.Max(3, open / 10), $"only {grown} of {open} open house cells are overgrown after 60 years: look at Overgrow, the ground there (fertility, soil under the floor) or the plants of the {old.Map.Biome.label}");
        }

        /// <summary>The town's dead lie in real graves, one under the name of a ruler who fell there; nobody whose body is elsewhere; nothing stays when the map closes.</summary>
        private static void R7()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            const string ruler = "Aldric 'Al' Thorne", elsewhere = "Berta 'Bee' Vance", before = "Osric 'Oz' Penn", kin = "Cora 'Coo' Lund";
            Expect("R7", fixture != null && Graves(fixture.map).Count >= 3 && Graves(fixture.map).All(g => g.HasCorpse), "a town razed today has fewer than three graves, or one of them is open already (R2's map)");
            var entries = new List<int>();
            var people = new List<Pawn>();
            DestroyedSettlement old = null;
            Figure parent = null;
            List<Pawn> colony = PawnsFinder.AllMaps_FreeColonists.ToList();
            int thoughts = Memories(colony);
            try
            {
                old = EnterRuin(60, before: (ruin, fall) =>
                {
                    Faction f = comp.FactionById(fall.factionA);
                    ChronicleEntry Note(ChronicleEventDef def, string text, PlanetTile tile, string place, int tick)
                    {
                        ChronicleEntry e = comp.chronicle.Record(def, text, f, tile: tile, silent: true);
                        e.placeName = place;
                        e.ticksAbs = tick;
                        entries.Add(e.id);
                        return e;
                    }
                    void Fell(string name, PlanetTile tile, string place) => Note(LWChronicleDefOf.LW_RulerFell, LWChronicleDefOf.LW_RulerFell.text.Formatted(name.Named("NAME"), "elder".Named("TITLE"),
                        fall.nameA.Named("FACTION"), place.Named("SETTLEMENT"), "The Red Hand".Named("CONQUEROR")).Resolve(), tile, place, SimClock.TicksAbs - 60 * GenDate.TicksPerYear);

                    int now = SimClock.TicksAbs;
                    parent = new Figure { id = comp.NextId(), role = FigureRole.Kin, status = FigureStatus.Dead, factionId = fall.factionA, homeName = fall.place, name = kin };
                    comp.figures.Add(parent);
                    Note(LWChronicleDefOf.LW_SettlementRazed, "razed", ruin.Tile, fall.place, now);
                    ChronicleEntry death = Note(LWChronicleDefOf.LW_FigureDied, "died", ruin.Tile, fall.place, now - GenDate.TicksPerDay);
                    death.figures = new List<int> { parent.id };
                    Expect("R7", RuinPeople.NamedDead(comp, ruin.Tile, fall) == null, "a parent who died the day before the town was razed is taken for one of its dead: the entry only names the home town");
                    death.ticksAbs = now;
                    Expect("R7", RuinPeople.NamedDead(comp, ruin.Tile, fall)?.name == kin, "a parent killed when the town was razed is not found");
                    Pawn body = TestPeople.New(PawnKindDefOf.Colonist, f);
                    people.Add(body);
                    body.Kill(null);
                    parent.pawn = body;
                    Expect("R7", body.Corpse != null && RuinPeople.NamedDead(comp, ruin.Tile, fall) == null, "somebody whose body still lies elsewhere is taken for one of the town's dead");
                    parent.pawn = null;
                    body.Corpse?.Destroy();

                    Fell(ruler, ruin.Tile, fall.place);
                    Fell(elsewhere, PlanetTile.Invalid, fall.place);
                    Fell(before, ruin.Tile, fall.place + " Minor");
                });
                if (old == null) throw new InvalidOperationException("no old ruin could be entered");
                List<Building_Grave> graves = Graves(old.Map);
                List<Corpse> dead = graves.Where(g => g.HasCorpse).Select(g => g.Corpse).ToList();
                people.AddRange(dead.Select(b => b.InnerPawn));
                Log.Message($"[LivingWorld:test] ruins R7: {graves.Count} graves, {dead.Count} full: {string.Join(", ", dead.Select(b => b.InnerPawn.Name.ToStringFull))}");
                Expect("R7", graves.Count >= 3 && graves.Count <= 6, $"{graves.Count} graves, want 3 to 6: look at RuinPeople.Plot and the ground of the {old.Map.Biome.label}");
                Expect("R7", dead.Count >= 2 && dead.Count < graves.Count, $"{dead.Count} of {graves.Count} graves are full after 60 years: some must be open, not all");
                Expect("R7", dead.All(b => b.InnerPawn.Faction == old.Faction && !b.InnerPawn.Faction.IsPlayer), "somebody in the graves is not of the fallen people");
                Expect("R7", dead.All(b => b.GetRotStage() == RotStage.Dessicated), "after 60 years a body is not a skeleton");
                Expect("R7", dead.All(b => GenDate.Year(GenDate.TickGameToAbs(b.timeOfDeath), 0f) <= LegendRecords.YearNow() - 60), "a stone gives a date after the fall of the town");
                Expect("R7", graves.Where(g => g.HasCorpse).All(g => !g.GetInspectString().Contains("UnknownLower".Translate().CapitalizeFirst().Resolve())), "a grave does not say who lies in it");
                List<Corpse> open = old.Map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().Where(b => b.InnerPawn?.RaceProps.Humanlike == true && b.ParentHolder is not Building_Grave).ToList();
                Expect("R7", open.Count == 0, "bodies lie in the open: " + string.Join(", ", open.Select(b => $"{b.InnerPawn.Name?.ToStringFull} ({b.InnerPawn.kindDef?.defName}, {b.InnerPawn.Faction?.Name ?? "no people"}, {b.GetRotStage()}) at {b.PositionHeld} spawned={b.Spawned} in {b.ParentHolder?.GetType().Name}")));
                List<string> names = dead.Select(b => b.InnerPawn.Name.ToStringFull).ToList();
                Expect("R7", names.Count(n => n == ruler) == 1, $"the ruler who fell here has {names.Count(n => n == ruler)} graves, want 1");
                Expect("R7", !names.Contains(elsewhere) && !names.Contains(before) && !names.Contains(kin), "a second named person lies here, or one who died in another town");
                Expect("R7", !Strangers(old.Map).Any(), "people live in a ruin that should be empty");
                Expect("R7", Memories(colony) == thoughts, "the graves gave the colony's people a thought");
                Close(old);
                Expect("R7", !old.HasMap, "the ruin's map did not close");
                Expect("R7", Kept(people) == "", $"the world keeps the dead of a closed map: {Kept(people)}");
            }
            finally
            {
                comp.chronicle.RemoveEntries(entries);
                if (parent != null) comp.figures.Remove(parent);
                Close(old);
                Discard(people);
            }
        }

        /// <summary>One ruin of four has outlaws: fewer than the visitors, more for a rich caravan, at home in a house they defend, and the message names them.</summary>
        private static void R8()
        {
            int share = Enumerable.Range(1, 4000).Count(RuinPeople.Inhabited);
            Expect("R8", share >= 800 && share <= 1200, $"{share} of 4000 ruins have outlaws, want about 1000");
            var archive = new HashSet<IArchivable>(Find.Archive.ArchivablesListForReading);
            var people = new List<Pawn>();
            DestroyedSettlement ruin = null;
            Caravan rich = null;
            try
            {
                ruin = EnterRuin(people: 2, outlaws: true);
                if (ruin == null) throw new InvalidOperationException("no ruin could be entered");
                List<Pawn> found = Strangers(ruin.Map);
                people.AddRange(found);
                Expect("R8", found.Count == 1, $"two visitors met {found.Count} outlaws, want 1 (0: no outlaw faction, no house cell, or the clean-up after the map generation took them)");
                foreach (Pawn pawn in found)
                {
                    Lord lord = pawn.GetLord();
                    Expect("R8", pawn.HostileTo(Faction.OfPlayer) && pawn.Faction != ruin.Faction, $"{pawn.Faction?.Name} is friendly or the town's own people");
                    Expect("R8", lord?.LordJob is LordJob_DefendPoint, $"the outlaws have no house to defend: {lord?.LordJob?.GetType().Name ?? "no lord"}");
                    Expect("R8", lord != null && RuinMapGeneration.HouseCells.Contains(lord.CurLordToil.FlagLoc) && pawn.Position.InHorDistOf(lord.CurLordToil.FlagLoc, 8f), "the outlaws are not at a house of the ruin");
                    string line = "LW_Ruin_Outlaws".Translate(pawn.Faction.Name.Named("FACTION")).Resolve();
                    Expect("R8", Find.Archive.ArchivablesListForReading.Any(a => !archive.Contains(a) && a is Message m && m.text.Contains(line)), "the entry message does not say who lives here");
                }

                foreach (Pawn pawn in found) pawn.Destroy(DestroyMode.Vanish);
                rich = CaravanMaker.MakeCaravan(Enumerable.Range(0, 6).Select(_ => Visitor()).ToList(), Faction.OfPlayer, ruin.Tile, addToWorldPawnsIfNotAlready: true);
                foreach (Pawn pawn in rich.PawnsListForReading)
                    for (int i = 0; i < 10; i++)
                    {
                        Thing gold = ThingMaker.MakeThing(ThingDefOf.Gold);
                        gold.stackCount = gold.def.stackLimit;
                        pawn.inventory.innerContainer.TryAdd(gold);
                    }
                RuinPeople.TestOutlaws = false;
                Expect("R8", RuinPeople.Settle(ruin.Map, ruin.ID, rich) == null && !Strangers(ruin.Map).Any(), "outlaws came although the switch is off");
                RuinPeople.TestOutlaws = true;
                RuinPeople.Settle(ruin.Map, ruin.ID, rich);
                found = Strangers(ruin.Map);
                people.AddRange(found);
                Log.Message($"[LivingWorld:test] ruins R8: {found.Count} outlaws against six fighters with gold");
                Expect("R8", found.Count >= 2 && found.Count <= 5, $"{found.Count} outlaws against six rich fighters: want more than the one of the poor caravan, and fewer than the fighters");
                Close(ruin);
                Expect("R8", !ruin.HasMap, "the ruin's map did not close");
                Expect("R8", Kept(people) == "", $"the world keeps the outlaws of a closed map: {Kept(people)}");
            }
            finally
            {
                RuinPeople.TestOutlaws = null;
                Close(ruin);
                if (rich != null)
                {
                    people.AddRange(rich.PawnsListForReading);
                    rich.RemoveAllPawns();
                    if (!rich.Destroyed) rich.Destroy();
                }
                Discard(people);
                foreach (IArchivable a in Find.Archive.ArchivablesListForReading.Where(a => !archive.Contains(a)).ToList()) Find.Archive.Remove(a);
            }
        }

        /// <summary>Nothing of a town is still at work in its ruin: the rule for what stays, then the ruins of a people with torches and of the Empire with its braziers.</summary>
        private static void R9()
        {
            foreach (string name in new[] { "TorchLamp", "Campfire", "StandingLamp", "PassiveCooler", "Heater", "FermentingBarrel", "FirefoamPopper", "Battery", "WoodFiredGenerator",
                "SolarGenerator", "Turret_MiniTurret", "Plant_Potato", "Plant_Devilstrand", "Brazier", "Drape", "ShipLandingBeacon", "GibbetCage" })
                Expect("R9", Sample(name) is not { } thing || !RuinMapGeneration.CanStay(thing), $"{name} may stay in a ruin: look at RuinMapGeneration.CanStay");
            foreach (string name in new[] { "Wall", "Door", "Sandbags", "Table2x2c", "DiningChair", "Bed", "Bedroll", "SleepingSpot" })
                Expect("R9", Sample(name) is { } thing && RuinMapGeneration.CanStay(thing), $"{name} may not stay in a ruin, or the game has no such thing: look at RuinMapGeneration.CanStay");

            int seen = 0;
            foreach (Predicate<Faction> people in new Predicate<Faction>[] { f => f.def.techLevel < TechLevel.Industrial, f => f == Faction.OfEmpire })
            {
                DestroyedSettlement ruin = null;
                try
                {
                    ruin = EnterRuin(60, of: people);
                    if (ruin == null) continue;
                    seen++;
                    List<Thing> town = ruin.Map.listerThings.AllThings.Where(t => t is Building && t.Faction != null && t.Faction == ruin.Faction).ToList();
                    List<Thing> burning = town.Where(t => t.TryGetComp<CompRefuelable>()?.HasFuel == true || t.TryGetComp<CompGlower>()?.Glows == true).ToList();
                    Log.Message($"[LivingWorld:test] ruins R9: {ruin.Faction?.Name}, {town.Count} things of the town still stand");
                    Expect("R9", town.Count > 0, $"nothing of the town of {ruin.Faction?.Name} stands, so this proves nothing");
                    Expect("R9", burning.Count == 0, $"after 60 years something still burns or has fuel in the ruin of {ruin.Faction?.Name}: {Names(burning)}");
                    List<Thing> bags = town.Where(t => t.def == ThingDefOf.Sandbags).ToList();
                    Expect("R9", bags.Count == 0, $"{bags.Count} sandbags of cloth outlived 60 years: look at OfCloth in RuinMapGeneration");
                    List<Thing> wrong = town.Where(t => !RuinMapGeneration.CanStay(t)).ToList();
                    Expect("R9", wrong.Count == 0, $"left in the ruin of {ruin.Faction?.Name} against the rule: {Names(wrong)}");
                }
                finally { Close(ruin); }
            }
            Expect("R9", seen > 0, "no ruin of a people without electricity, or of the Empire, could be entered");
        }

        private static string Names(List<Thing> things) => string.Join(", ", things.Select(t => $"{t.def.defName} at {t.Position}"));

        /// <summary>One of these, not on any map; null when its expansion is not there.</summary>
        private static Thing Sample(string name)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
            return def == null ? null : ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        }

        /// <summary>A colonist who can fight: the number of outlaws goes by those.</summary>
        private static Pawn Visitor() => PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
            canGeneratePawnRelations: false, mustBeCapableOfViolence: true));

        private static List<Building_Grave> Graves(Map map) => map.listerThings.ThingsOfDef(ThingDefOf.Grave).OfType<Building_Grave>().ToList();

        private static List<Pawn> Strangers(Map map) => map.mapPawns.AllPawnsSpawned.Where(p => !RuinMapGeneration.WildAnimal(p) && p.Faction != Faction.OfPlayer).ToList();

        private static int Memories(List<Pawn> pawns) => pawns.Sum(p => p.needs?.mood?.thoughts.memories.Memories.Count ?? 0);

        /// <summary>The visitors are gone and the game closes the map by its own rule.</summary>
        private static void Close(DestroyedSettlement ruin)
        {
            if (ruin == null || !ruin.HasMap) return;
            List<Pawn> visitors = ruin.Map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == Faction.OfPlayer).ToList();
            foreach (Pawn pawn in visitors) pawn.Destroy(DestroyMode.Vanish);
            ruin.CheckRemoveMapNow();
            Discard(visitors);
        }

        /// <summary>Whom the game's next clean-up of the world's people would keep, and why; the ten it spares by lot do not count.</summary>
        private static string Kept(List<Pawn> pawns)
        {
            Dictionary<Pawn, string> reasons = Find.WorldPawns.gc.AccumulatePawnGCDataImmediate();
            return string.Join(", ", pawns.Where(p => reasons.TryGetValue(p, out string why) && why != "RandomlyKept").Select(p => $"{p.LabelShort} ({reasons[p]})"));
        }

        private static void Discard(List<Pawn> pawns)
        {
            foreach (Pawn pawn in pawns.Distinct())
            {
                if (pawn.Discarded) continue;
                if (pawn.Spawned) pawn.Destroy(DestroyMode.Vanish);
                if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
            }
        }

        private static bool Prohibited(Thing thing)
        {
            if (thing is Building_Turret || thing is Building_Trap) return true;
            return thing is ThingWithComps comps && comps.GetComp<CompPower>() != null;
        }

        /// <summary>Colonists walk into the ruin of a town razed for it, through the caravan's own arrival; null when no town will do.
        /// <paramref name="before"/> can add to the past of the ruin first; <paramref name="of"/> says whose town, else any with electricity.</summary>
        internal static DestroyedSettlement EnterRuin(int yearsAgo = 0, int people = 3, bool outlaws = false, Action<DestroyedSettlement, LegendRecord> before = null, Predicate<Faction> of = null)
        {
            RuinPeople.TestOutlaws = outlaws;
            try { return EnterFirstRuin(yearsAgo, people, before, of ?? (f => f.def.techLevel >= TechLevel.Industrial)); }
            finally { RuinPeople.TestOutlaws = null; }
        }

        private static DestroyedSettlement EnterFirstRuin(int yearsAgo, int people, Action<DestroyedSettlement, LegendRecord> before, Predicate<Faction> of)
        {
            foreach (Settlement town in Find.WorldObjects.Settlements.ToList())
            {
                if (town.Faction == null || town.Faction.IsPlayer || !of(town.Faction) || town.GetComponent<CompSettlementLife>()?.stock == null) continue;
                if (RuinPeople.TestOutlaws == true && town.Faction.def.permanentEnemy) continue; // the outlaws must be somebody else
                PlanetTile tile = town.Tile;
                SettlementOps.Raze(town, Faction.OfPlayer);
                if (Find.WorldObjects.DestroyedSettlementAt(tile) is not DestroyedSettlement ruin) continue;
                if (RuinExpeditions.FindLegend(LivingWorldComponent.Instance, ruin, -1) is { } legend)
                {
                    legend.year -= yearsAgo;
                    before?.Invoke(ruin, legend);
                }
                Caravan caravan = CaravanMaker.MakeCaravan(Enumerable.Range(0, people).Select(_ => Visitor()).ToList(),
                    Faction.OfPlayer, tile, addToWorldPawnsIfNotAlready: true);
                if (RuinPeople.TestOutlaws == true)
                    Expect("R8", RuinExpeditions.Options(ruin.GetComponent<RuinExpeditionComp>(), caravan).Any(o => o.Label.Contains("may be defended")),
                        "no warning before entering the outlaw ruin");
                RuinExpeditions.Enter(caravan, ruin);
                if (ruin.HasMap) return ruin;
                Log.Message($"[LivingWorld:test] ruins: {ruin.Label} could not be entered (visit allowed: {RuinExpeditions.CanVisit(caravan, ruin)})");
            }
            return null;
        }

        private static Fixture MakeFixture(bool generate = true)
        {
            Settlement town = null;
            foreach (Settlement candidate in Find.WorldObjects.Settlements)
            {
                CompSettlementLife life = candidate.GetComponent<CompSettlementLife>();
                if (candidate.Faction == null || candidate.Faction.IsPlayer || life?.stock == null || !life.stock.Any(v => v > 0f)) continue;
                town = candidate;
                break;
            }
            if (town == null) throw new InvalidOperationException("no stocked NPC settlement for the ruin fixture");
            PlanetTile tile = town.Tile;
            SettlementOps.Raze(town, Faction.OfPlayer);
            var ruin = Find.WorldObjects.DestroyedSettlementAt(tile) as DestroyedSettlement;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            RuinExpedition record = RuinExpeditions.FindRecord(comp, ruin.ID);
            if (record == null) throw new InvalidOperationException("raze did not create an expedition record");
            if (record.finds == null || record.finds.Count == 0)
            {
                record.snapshot = true;
                record.finds = new List<RuinFind> { new RuinFind { thingDefName = "WoodLog", count = 4, commodityIndex = -1 } };
            }
            record.State = RuinExpeditionState.Exploring;
            record.caravanId = -1;
            record.findsSpawned = false;
            record.explored = false;
            record.exploredYear = -1;
            record.chronicleWritten = false;
            Map map = null;
            Caravan caravan = null;
            if (generate)
            {
                map = RuinMapGeneration.GenerateMap(ruin, record);
                if (map == null) throw new InvalidOperationException("ruin map generation returned null");
                caravan = MakeCaravan(ruin);
            }
            return new Fixture { ruin = ruin, record = record, map = map, caravan = caravan };
        }

        private static Fixture MakeUnopenedFixture()
        {
            Fixture f = MakeFixture(generate: false);
            f.record.State = RuinExpeditionState.Known;
            f.record.caravanId = -1;
            f.record.findsSpawned = false;
            f.record.explored = false;
            f.record.exploredYear = -1;
            f.record.chronicleWritten = false;
            return f;
        }

        internal static Caravan MakeCaravan(DestroyedSettlement ruin, int people = 1)
        {
            List<Pawn> pawns = Enumerable.Range(0, people).Select(_ => TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer)).ToList();
            if (pawns.Contains(null)) throw new InvalidOperationException("could not generate a test colonist");
            return CaravanMaker.MakeCaravan(pawns, Faction.OfPlayer, ruin.Tile, addToWorldPawnsIfNotAlready: true);
        }

        private static void ForceOutbound(Caravan caravan, DestroyedSettlement ruin)
        {
            AccessTools.Field(typeof(Caravan_PathFollower), "moving").SetValue(caravan.pather, true);
            AccessTools.Field(typeof(Caravan_PathFollower), "destTile").SetValue(caravan.pather, ruin.Tile);
            AccessTools.Field(typeof(Caravan_PathFollower), "arrivalAction").SetValue(caravan.pather, new RuinCaravanArrivalAction(ruin));
        }

        internal static void CleanupCaravan(Caravan caravan)
        {
            if (caravan == null) return;
            if (caravan.pather != null && caravan.pather.Moving) caravan.pather.StopDead();
            if (!caravan.Destroyed) caravan.Destroy();
            foreach (Pawn pawn in caravan.PawnsListForReading.ToList())
                if (!pawn.Destroyed) pawn.Destroy(DestroyMode.Vanish);
        }

        private static void CleanupFixture(Fixture f)
        {
            if (f == null) return;
            CleanupCaravan(f.caravan);
            if (f.ruin == null) return;
            Map map = f.map;
            if (map == null && !f.ruin.Destroyed) map = f.ruin.Map;
            if (map != null && !f.ruin.Destroyed && f.ruin.HasMap)
            {
                foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
                    if (!pawn.Destroyed && !RuinMapGeneration.WildAnimal(pawn)) pawn.Destroy(DestroyMode.Vanish);
                foreach (Building building in map.listerThings.GetThingsOfType<Building>().Where(b => b.def.destroyable && b is not Building_Grave).ToList())
                    if (!building.Destroyed) building.Destroy(DestroyMode.Vanish);
                f.ruin.CheckRemoveMapNow();
            }
            if (!f.ruin.Destroyed) f.ruin.Destroy();
            RuinExpeditions.RemoveRuin(LivingWorldComponent.Instance, f.ruin);
        }

        private static void SplitGoods()
        {
            Fixture f = MakeUnopenedFixture();
            Caravan second = null;
            try
            {
                var steel = new RuinFind { thingDefName = ThingDefOf.Steel.defName, count = 12 };
                f.record.finds = new List<RuinFind> { steel };
                f.record.State = RuinExpeditionState.Exploring;
                f.map = RuinMapGeneration.GenerateMap(f.ruin, f.record);
                f.caravan = MakeCaravan(f.ruin);
                second = MakeCaravan(f.ruin);
                Thing source = f.map.listerThings.ThingsOfDef(ThingDefOf.Steel).First(t => steel.thingIds.Contains(t.thingIDNumber));
                Thing brought = ThingMaker.MakeThing(ThingDefOf.Steel);
                brought.stackCount = 20;
                brought.TryAbsorbStack(source.SplitOff(5), true);
                CaravanInventoryUtility.GiveThing(f.caravan, brought);
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                RuinExpeditions.CaravanFormed(comp, f.ruin, f.caravan);
                RuinExpeditions.CaravanFormed(comp, f.ruin, f.caravan);
                CaravanInventoryUtility.GiveThing(second, source.SplitOff(3));
                RuinExpeditions.CaravanFormed(comp, f.ruin, second);
                RuinExpeditions.MapRemoved(comp, f.ruin);
                Expect("split goods", f.record.finds.Count == 1 && f.record.finds[0].count == 8,
                    "the Chronicle missed a split, counted earlier cargo or repeated a departure");
            }
            finally
            {
                CleanupCaravan(second);
                CleanupFixture(f);
            }
        }

        private static void EntryRecovery()
        {
            Fixture f = MakeUnopenedFixture();
            try
            {
                f.caravan = MakeCaravan(f.ruin, 2);
                var passengers = f.caravan.PawnsListForReading.ToList();
                string stock = Signature(f.record.finds);
                foreach (bool partial in new[] { false, true })
                {
                    f.record.State = RuinExpeditionState.Exploring;
                    Map map = RuinMapGeneration.GenerateMap(f.ruin, f.record);
                    Building_PassengerShuttle shuttle = null;
                    ThingOwner inventory = passengers[0].inventory.innerContainer;
                    if (partial)
                    {
                        if (ModsConfig.OdysseyActive) shuttle = (Building_PassengerShuttle)ThingMaker.MakeThing(ThingDefOf.PassengerShuttle);
                        GenSpawn.Spawn(passengers[0], CellFinder.RandomClosewalkCellNear(map.Center, map, 20), map);
                        f.caravan.RemovePawn(passengers[1]);
                    }
                    RuinExpeditions.RecoverEntry(f.ruin, f.record, f.caravan, passengers, shuttle, inventory);
                    Expect("entry recovery", !f.ruin.HasMap && !f.record.explored && !f.record.findsSpawned && !f.record.chronicleWritten
                        && stock == Signature(f.record.finds) && RuinExpeditions.CanVisit(f.caravan, f.ruin), "failed entry consumed the visit"
                        + $" (partial {partial}, map {f.ruin.HasMap}, explored {f.record.explored}, finds {f.record.findsSpawned}, told {f.record.chronicleWritten}, stock {stock == Signature(f.record.finds)}, caravan {f.caravan.PawnsListForReading.Count} destroyed {f.caravan.Destroyed})");
                    Expect("entry recovery", passengers.All(p => f.caravan.ContainsPawn(p) && Find.WorldPawns.Contains(p) && !p.Spawned)
                        && (shuttle == null || inventory.Contains(shuttle)), "failed entry stranded passengers or shuttle"
                        + $" (partial {partial}: {string.Join("; ", passengers.Select(p => $"in caravan {f.caravan.ContainsPawn(p)}, world {Find.WorldPawns.Contains(p)}, spawned {p.Spawned}, dead {p.Dead}, holder {p.ParentHolder}"))}; shuttle {shuttle?.ParentHolder})");
                }
            }
            finally { CleanupFixture(f); }
        }

        /// <summary>A second caravan finds the ruin taken: one refusal with a reason and one disabled line, and no people lost.</summary>
        private static void R10()
        {
            Fixture f = null;
            Caravan first = null, second = null;
            int errors = AutoTest.ErrorCount;
            try
            {
                f = MakeUnopenedFixture();
                first = MakeCaravan(f.ruin);
                second = MakeCaravan(f.ruin);
                var active = AccessTools.Field(typeof(VehiclesCompat), "active");
                var type = AccessTools.Field(typeof(VehiclesCompat), "caravanType");
                object wasActive = active.GetValue(null), wasType = type.GetValue(null);
                try
                {
                    active.SetValue(null, true);
                    type.SetValue(null, first.GetType());
                    Expect("R10", RuinExpeditions.Begin(first, f.ruin) == null, "vehicle caravan reserved a ruin");
                    List<FloatMenuOption> refused = RuinExpeditions.Options(f.ruin.AllComps.OfType<RuinExpeditionComp>().FirstOrDefault(), first).ToList();
                    Expect("R10", refused.Count == 1 && refused[0].Disabled && refused[0].Label == "LW_Ruin_Vehicle".Translate().Resolve(),
                        "a vehicle caravan is not told why it cannot explore the ruin");
                }
                finally
                {
                    active.SetValue(null, wasActive);
                    type.SetValue(null, wasType);
                }
                int people = second.PawnsListForReading.Count;
                RuinExpedition order = RuinExpeditions.Begin(first, f.ruin);
                Expect("R10", order != null && order.State == RuinExpeditionState.Outbound, "the first caravan did not get the order");
                if (order == null) return;
                ForceOutbound(first, f.ruin);
                FloatMenuAcceptanceReport report = new RuinCaravanArrivalAction(f.ruin).StillValid(second, f.ruin.Tile);
                Expect("R10", !report.Accepted && !report.FailReason.NullOrEmpty(), "the second caravan was refused without a reason");
                RuinExpeditionComp component = f.ruin.AllComps.OfType<RuinExpeditionComp>().FirstOrDefault();
                List<FloatMenuOption> movingOptions = RuinExpeditions.Options(component, first).ToList();
                Expect("R10", movingOptions.Count == 1 && !movingOptions[0].Disabled
                    && movingOptions[0].Label == (RuinPeople.MayDefend(f.ruin, first) ? "LW_Ruin_Defended" : "LW_Ruin_Explore").Translate().Resolve(),
                    "a caravan already moving toward the ruin did not get the explore option");
                List<FloatMenuOption> options = RuinExpeditions.Options(component, second).ToList();
                Expect("R10", options.Count == 1 && options[0].Disabled && options[0].Label == "LW_Ruin_Busy".Translate().Resolve(),
                    "the second caravan did not get one disabled busy line");
                RuinExpeditions.Enter(second, f.ruin);
                Expect("R10", second.Spawned && !second.Destroyed && second.PawnsListForReading.Count == people
                    && !f.ruin.HasMap && order.State == RuinExpeditionState.Outbound && order.caravanId == first.ID,
                    "the refused caravan lost people or took the order");
                Fixture other = MakeUnopenedFixture();
                try
                {
                    Expect("R10", RuinExpeditions.Begin(first, other.ruin) != null && RuinExpeditions.CanVisit(second, f.ruin),
                        "redirecting a caravan kept the old ruin busy");
                    ForceOutbound(first, other.ruin);
                    order.State = RuinExpeditionState.Outbound; // a stale reservation in a save
                    order.caravanId = first.ID;
                    RuinExpeditions.RemoveRuin(LivingWorldComponent.Instance, f.ruin);
                    Expect("R10", first.pather.Moving && first.pather.Destination == other.ruin.Tile,
                        "removing the old ruin stopped travel to the new one");
                }
                finally { CleanupFixture(other); }
            }
            finally
            {
                CleanupCaravan(first);
                CleanupCaravan(second);
                CleanupFixture(f);
                Expect("R10", AutoTest.ErrorCount == errors, "the two-caravan case logged an error");
            }
        }

        /// <summary>An ambush ends the caravan; the group that leaves the map is a new one, and explores the ruin it set out for.</summary>
        private static void AmbushedOrder()
        {
            Fixture f = null;
            Caravan first = null, other = null, formed = null;
            int errors = AutoTest.ErrorCount;
            try
            {
                f = MakeUnopenedFixture();
                var around = new List<PlanetTile>();
                Find.WorldGrid.GetTileNeighbors(f.ruin.Tile, around);
                PlanetTile beside = around.First(t => !Find.World.Impassable(t) && Find.WorldReachability.CanReach(t, f.ruin.Tile));
                Caravan LeavesMap()
                {
                    Caravan caravan = MakeCaravan(f.ruin);
                    caravan.Tile = beside;
                    var kept = new RetainedCaravanData(Neighbourhood.Home) { destinationTile = f.ruin.Tile };
                    AccessTools.FieldRefAccess<RetainedCaravanData, CaravanArrivalAction>("arrivalAction")(kept) = new RuinCaravanArrivalAction(f.ruin);
                    kept.Notify_CaravanFormed(caravan);
                    return caravan;
                }
                first = MakeCaravan(f.ruin);
                RuinExpedition order = RuinExpeditions.Begin(first, f.ruin);
                other = LeavesMap();
                Expect("ambushed order", order != null && order.caravanId == first.ID && !RuinExpeditions.CanVisit(other, f.ruin),
                    "the order passed on while its caravan still exists");
                CleanupCaravan(first);
                formed = LeavesMap();
                Expect("ambushed order", order.State == RuinExpeditionState.Outbound && order.caravanId == formed.ID
                    && formed.pather is { Moving: true, ArrivalAction: RuinCaravanArrivalAction action } && action.StillValid(formed, f.ruin.Tile).Accepted,
                    $"the group lost its order in an ambush (order {order.State} of {order.caravanId}, group {formed.ID}, moving {formed.pather.Moving})");
                Expect("ambushed order", !RuinExpeditions.CanVisit(other, f.ruin), "the ruin was open to another caravan while the group is on its way");
            }
            finally
            {
                CleanupCaravan(first);
                CleanupCaravan(other);
                CleanupCaravan(formed);
                CleanupFixture(f);
                Expect("ambushed order", AutoTest.ErrorCount == errors, "the ambush case logged an error");
            }
        }

        /// <summary>One of two colonists dies in the ruin: the map stays open with the body; when both are gone it closes and the ruin stays.</summary>
        private static void R11()
        {
            Fixture f = null;
            Caravan entering = null, revisit = null;
            List<Pawn> people = new List<Pawn>();
            int errors = AutoTest.ErrorCount;
            try
            {
                f = MakeUnopenedFixture();
                entering = MakeCaravan(f.ruin, people: 2);
                people.AddRange(entering.PawnsListForReading);
                RuinExpeditions.Enter(entering, f.ruin);
                Expect("R11", f.ruin.HasMap && f.record.explored && f.record.findsSpawned, "the caravan did not enter the ruin");
                Pawn first = people.FirstOrDefault(), second = people.Skip(1).FirstOrDefault();
                if (first == null || second == null) throw new InvalidOperationException("the entering caravan brought fewer than two people, so two cannot die in it");
                first.Kill(null);
                f.ruin.CheckRemoveMapNow();
                Expect("R11", f.ruin.HasMap && first.Corpse != null && !first.Corpse.Destroyed,
                    $"one dead colonist closed the map or took the body with it (map open: {f.ruin.HasMap}): the living one keeps the map open, and nothing may clear the body away");
                second.Kill(null);
                f.ruin.CheckRemoveMapNow();
                Expect("R11", !f.ruin.HasMap && f.ruin.Spawned && !f.ruin.Destroyed && f.record.State == RuinExpeditionState.Known,
                    $"two dead colonists did not close the map while keeping the ruin (map open: {f.ruin.HasMap}, destroyed: {f.ruin.Destroyed}, state: {f.record.State})");
                revisit = MakeCaravan(f.ruin);
                Expect("R11", !RuinExpeditions.CanVisit(revisit, f.ruin), "an explored ruin was explored again");
                RuinExpeditionComp component = f.ruin.AllComps.OfType<RuinExpeditionComp>().FirstOrDefault();
                List<FloatMenuOption> options = RuinExpeditions.Options(component, revisit).ToList();
                Expect("R11", options.Count == 1 && options[0].Disabled && options[0].Label.Contains("Already explored"),
                    "the explored ruin did not offer one disabled dated line");
            }
            finally
            {
                CleanupCaravan(entering);
                CleanupCaravan(revisit);
                Discard(people);
                CleanupFixture(f);
                Expect("R11", AutoTest.ErrorCount == errors, "the death case logged an error");
            }
        }

        /// <summary>A town rises on the ruin's tile: the order ends, the caravan stays where it was, and the ruin leaves the world.</summary>
        private static void R12()
        {
            Fixture f = null;
            Caravan caravan = null;
            WorldParty party = null;
            Settlement rebuilt = null;
            int errors = AutoTest.ErrorCount;
            bool borders = LivingWorldMod.Settings.borders;
            try
            {
                f = MakeUnopenedFixture();
                caravan = MakeCaravan(f.ruin);
                f.caravan = caravan;
                int people = caravan.PawnsListForReading.Count;
                PlanetTile before = caravan.Tile;
                RuinExpedition order = RuinExpeditions.Begin(caravan, f.ruin);
                Expect("R12", order != null && order.State == RuinExpeditionState.Outbound, "the caravan did not get an outbound order");
                if (order == null) return;
                ForceOutbound(caravan, f.ruin);
                Faction other = Find.FactionManager.AllFactions.FirstOrDefault(x => x != null && x != Faction.OfPlayer && !x.defeated
                    && x != f.ruin.Faction && FactionState.IsSimulated(x));
                if (other == null) throw new InvalidOperationException("no other simulated faction for the settler case");
                LivingWorldMod.Settings.borders = false;
                party = WorldParty.Launch(LWPartyDefOf.LW_Settlers, other, null, null, f.ruin.Tile);
                party.population = 30f;
                party.Tile = f.ruin.Tile;
                bool arrived = new PartyWorker_Settlers().ArrivedAtDestination(party);
                rebuilt = Find.WorldObjects.SettlementBaseAt(f.ruin.Tile) as Settlement;
                Expect("R12", arrived && f.ruin.Destroyed && rebuilt != null && rebuilt.Faction == other,
                    "the other faction did not rebuild the ruin");
                Expect("R12", RuinExpeditions.FindRecord(LivingWorldComponent.Instance, f.ruin.ID) == null
                    && !caravan.pather.Moving && caravan.Spawned && !caravan.Destroyed
                    && caravan.Tile == before && caravan.PawnsListForReading.Count == people,
                    "the ended order did not leave the caravan where it was");
            }
            finally
            {
                LivingWorldMod.Settings.borders = borders;
                if (party != null && !party.Destroyed) party.Disband();
                if (rebuilt != null && !rebuilt.Destroyed) rebuilt.Destroy();
                CleanupFixture(f);
                Expect("R12", AutoTest.ErrorCount == errors, "the rebuilt-ruin case logged an error");
            }
        }

        /// <summary>Preparation leaves a vanilla ruin and remembers the visit if the save is re-enabled.</summary>
        private static void R13()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            List<RuinExpedition> savedRecords = comp.lw_ruinExpeditions;
            bool savedPrepared = comp.preparedForRemoval;
            Fixture f = null;
            int errors = AutoTest.ErrorCount;
            try
            {
                f = MakeFixture();
                f.record.State = RuinExpeditionState.Known;
                f.record.caravanId = -1;
                f.record.explored = true;
                f.record.exploredYear = 0;
                f.record.chronicleWritten = true;
                f.ruin.CheckRemoveMapNow();
                Expect("R13", !f.ruin.HasMap && f.ruin.Spawned && !f.ruin.Destroyed, "the explored ruin did not remain on the world");
                RuinExpeditions.Notify_PreparedForRemoval(comp);
                comp.preparedForRemoval = true;
                Expect("R13", f.ruin.Spawned && !f.ruin.Destroyed && f.ruin.def == WorldObjectDefOf.DestroyedSettlement,
                    "the explored ruin is not a plain vanilla DestroyedSettlement");
                RuinExpeditionComp component = f.ruin.AllComps.OfType<RuinExpeditionComp>().FirstOrDefault();
                Expect("R13", !RuinExpeditions.Options(component, f.caravan).Any(), "the prepared ruin still offers a mod action");
                comp.preparedForRemoval = false;
                RuinExpeditions.ReconcileLoadedWorld(comp);
                Expect("R13", RuinExpeditions.FindRecord(comp, f.ruin.ID)?.explored == true && !RuinExpeditions.CanVisit(f.caravan, f.ruin),
                    "the ruin was restocked when the save was re-enabled");
            }
            finally
            {
                comp.lw_ruinExpeditions = savedRecords;
                comp.preparedForRemoval = savedPrepared;
                CleanupFixture(f);
                comp.lw_ruinExpeditions = savedRecords;
                comp.preparedForRemoval = savedPrepared;
                Expect("R13", AutoTest.ErrorCount == errors, "the removal case logged an error");
            }
        }

        private static void RetainedOrders()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var records = comp.lw_ruinExpeditions;
            Map encounter = fixture.map, other = removalFixture.map;
            PlanetTile next = Neighbourhood.Home.Tile;
            var saved = encounter.retainedCaravanData;
            var savedOther = other.retainedCaravanData;
            var arrival = AccessTools.FieldRefAccess<RetainedCaravanData, CaravanArrivalAction>("arrivalAction");
            var passStory = AccessTools.FieldRefAccess<RetainedCaravanData, bool>("shouldPassStoryState");
            var visit = new CaravanArrivalAction_VisitSettlement();
            try
            {
                comp.lw_ruinExpeditions = null; // An order can outlive its record.
                var route = encounter.retainedCaravanData = new RetainedCaravanData(encounter)
                    { destinationTile = other.Tile, nextTile = next };
                arrival(route) = new RuinCaravanArrivalAction(removalFixture.ruin);
                passStory(route) = true;
                var vanilla = other.retainedCaravanData = new RetainedCaravanData(other)
                    { destinationTile = encounter.Tile, nextTile = next };
                arrival(vanilla) = visit;

                RuinExpeditions.Notify_PreparedForRemoval(comp);
                Expect("retained orders", encounter.retainedCaravanData == route && passStory(route)
                    && arrival(route) == null && !route.HasDestinationTile && !route.nextTile.Valid,
                    "the encounter kept a ruin order or lost its story state");
                Expect("retained orders", other.retainedCaravanData == vanilla && arrival(vanilla) == visit
                    && vanilla.destinationTile == encounter.Tile && vanilla.nextTile == next, "a different route changed");
            }
            finally
            {
                encounter.retainedCaravanData = saved;
                other.retainedCaravanData = savedOther;
                comp.lw_ruinExpeditions = records;
            }
        }

        private static void R14()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            List<RuinExpedition> saved = comp.lw_ruinExpeditions;
            Fixture f = null;
            Settlement nearby = null;
            try
            {
                f = MakeFixture();
                f.record.State = RuinExpeditionState.Known;
                f.record.caravanId = -1;
                f.record.explored = true;
                f.record.exploredYear = LegendRecords.YearNow();
                f.record.chronicleWritten = true;
                f.ruin.CheckRemoveMapNow();
                Expect("R14", !f.ruin.HasMap, "the explored fixture did not close its map");
                comp.lw_ruinExpeditions = new List<RuinExpedition> { f.record };
                var neighbours = new List<PlanetTile>();
                Find.WorldGrid.GetTileNeighbors(f.ruin.Tile, neighbours);
                PlanetTile site = neighbours.FirstOrDefault(t => t.Valid && TileFinder.IsValidTileForNewSettlement(t)
                    && !Find.WorldObjects.AnyWorldObjectAt(t));
                if (!site.Valid) throw new InvalidOperationException("no empty neighbouring tile for the settlement");
                Faction other = Find.FactionManager.AllFactions.FirstOrDefault(x => x != null && x != Faction.OfPlayer
                    && !x.defeated && x != f.ruin.Faction && FactionState.IsSimulated(x));
                if (other == null) throw new InvalidOperationException("no simulated faction for the neighbouring settlement");
                nearby = SettlementOps.Found(other, site, 30f);
                string finds = Signature(f.record.finds);
                RuinExpeditions.DailyStep(comp);
                Expect("R14", RuinExpeditions.FindRecord(comp, f.ruin.ID) == f.record && f.record.explored
                    && Signature(f.record.finds) == finds, "an adjacent settlement erased the explored record or its finds");
                f.record.caravanId = f.caravan.ID;
                f.record.chronicleWritten = false;
                RuinExpeditions.DailyStep(comp);
                Expect("R14", f.record.chronicleWritten && f.record.caravanId == -1, "a new neighbour blocked map closure");
                finds = Signature(f.record.finds);
                nearby.Destroy();
                nearby = null;
                RuinExpeditions.DailyStep(comp);
                Expect("R14", RuinExpeditions.FindRecord(comp, f.ruin.ID) == f.record && f.record.explored
                    && Signature(f.record.finds) == finds, "the explored record did not survive the neighbour leaving");
            }
            finally
            {
                comp.lw_ruinExpeditions = saved;
                if (nearby != null && !nearby.Destroyed) nearby.Destroy();
                CleanupFixture(f);
            }
        }

        private static void R15()
        {
            Fixture f = null;
            var rig = new Harmony("urekd.livingworld.test.ruin-town-failure");
            try
            {
                f = MakeUnopenedFixture();
                rig.Patch(AccessTools.DeclaredMethod(typeof(GenStep_Scatterer), nameof(GenStep_Scatterer.Generate)),
                    postfix: new HarmonyMethod(typeof(RuinChecks), nameof(ThrowAfterSettlementGenerate)));
                Map map = RuinMapGeneration.GenerateMap(f.ruin, f.record);
                Expect("R15", map != null && f.record.findsSpawned, "a throwing town build stopped the rest of the ruin generation");
                if (map == null) return;
                var spawned = new HashSet<int>(f.record.finds.Where(x => x.thingIds != null).SelectMany(x => x.thingIds));
                List<Thing> stock = map.listerThings.AllThings.Where(t => t.def.category == ThingCategory.Item && !spawned.Contains(t.thingIDNumber)
                    && !t.def.IsWithinCategory(ThingCategoryDefOf.Chunks)).ToList(); // rocks lie about on every map
                Expect("R15", stock.Count == 0, $"a throwing town build left stock in the ruin: {Names(stock)}");
            }
            finally
            {
                rig.UnpatchAll(rig.Id);
                CleanupFixture(f);
            }
        }

        private static void ThrowAfterSettlementGenerate(GenStep_Scatterer __instance)
        {
            if (__instance is GenStep_Settlement) throw new InvalidOperationException("fixture town build");
        }

        private static void R16()
        {
            Fixture f = MakeFixture();
            try
            {
                FloatMenuAcceptanceReport report = new RuinCaravanArrivalAction(f.ruin).StillValid(f.caravan, f.ruin.Tile);
                Expect("R16", report.Accepted, "the per-tick check ran the full visit test instead of deferring it to arrival");
            }
            finally
            {
                CleanupFixture(f);
            }
        }

        /// <summary>The goods a caravan carried away are counted as the game does, with no plural of a stuff.</summary>
        private static void R17()
        {
            var record = new RuinExpedition { finds = new List<RuinFind>
            {
                new() { thingDefName = ThingDefOf.Steel.defName, count = 12 },
                new() { thingDefName = ThingDefOf.Gold.defName, count = 5 },
                new() { thingDefName = ThingDefOf.ComponentIndustrial.defName, count = 1 },
            } };
            string goods = RuinExpeditions.GoodsText(record);
            Expect("R17", !goods.Contains("steels") && !goods.Contains("golds"), "the goods have a wrong plural: " + goods);
            Expect("R17", goods == $"{ThingDefOf.Steel.label} x12, {ThingDefOf.Gold.label} x5, {ThingDefOf.ComponentIndustrial.label}", "the goods are not counted as the game does: " + goods);
        }

        private static void R3()
        {
            if (fixture?.record == null) throw new InvalidOperationException("R2 fixture is unavailable");
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            LegendRecord legend = RuinExpeditions.FindLegend(comp, fixture.ruin, fixture.record.legendId);
            int tile = fixture.ruin.Tile.tileId;
            int layer = Find.WorldGrid.PlanetLayers.Values.FirstOrDefault(l => !l.IsRootSurface && l.TilesCount > tile)?.LayerID ?? int.MaxValue;
            var elsewhere = new PlanetTile(tile, layer);
            var other = new DestroyedSettlement { def = fixture.ruin.def };
            AccessTools.Field(typeof(WorldObject), "tile").SetValue(other, elsewhere);
            other.SetFaction(fixture.ruin.Faction);
            Expect("R3", legend != null && RuinExpeditions.FindLegend(comp, other, legend.id) == null
                && RuinExpeditions.KnownPlace(comp, other) == null, "another layer inherited the town");
            var fall = new ChronicleEntry { tile = elsewhere, defName = "LW_SettlementRazed", ticksAbs = int.MaxValue };
            comp.chronicle.entries.Add(fall);
            try
            {
                Expect("R3", RuinExpeditions.FindLegend(comp, fixture.ruin, -1) == legend, "a fall off the surface hid the town");
            }
            finally { comp.chronicle.entries.Remove(fall); }
            List<RuinFind> first = RuinExpeditions.FallbackFinds(comp, legend, fixture.ruin.ID);
            List<RuinFind> second = RuinExpeditions.FallbackFinds(comp, legend, fixture.ruin.ID);
            Expect("R3", Signature(first) == Signature(second), "same ruin id produced different fallback finds");
            Expect("R3", first.Count <= 4, "fallback produced more than four goods");
            foreach (TechLevel tech in Enum.GetValues(typeof(TechLevel)))
                foreach (string name in RuinExpeditions.FallbackNames(tech))
                    Expect("R3", DefDatabase<ThingDef>.GetNamedSilentFail(name) != null, $"no item is called {name} (finds of a {tech} town): the ruin silently gives less. Take the defName from Data/Core/Defs, not the label");
            float value = first.Sum(f =>
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(f.thingDefName);
                return def == null ? 0f : RuinExpeditions.UnitSilver(def) * f.count;
            });
            Expect("R3", value >= 150f && value <= 400f, $"fallback value {value:0.##} is outside 150-400 silver");
            LegendRecord old = new() { kind = LegendKind.Ruin, factionA = legend?.factionA ?? -1, nameB = "The first destroyers", year = 5490 };
            LegendRecord later = new() { kind = LegendKind.Fall, factionA = old.factionA, nameB = "The last destroyers", year = 5501,
                detail = FallCause.Razed.ToString() };
            comp.legends.Add(old);
            comp.legends.Add(later);
            try
            {
                (string destroyer, int year) = RuinExpeditions.FallInfo(comp, old);
                Expect("R3", destroyer == old.nameB && year == old.year, "an old ruin legend lost its own destroyer to a newer fall");
                old.nameB = null;
                Expect("R3", RuinExpeditions.FallInfo(comp, old).year == old.year, "an unknown destroyer erased the date");
                int savedId = fixture.record.legendId;
                try
                {
                    fixture.record.legendId = int.MaxValue;
                    RuinExpeditions.ReconcileLoadedWorld(comp);
                    Expect("R3", fixture.record.legendId == int.MaxValue, "a different legend replaced the missing saved legend");
                }
                finally { fixture.record.legendId = savedId; }
            }
            finally
            {
                comp.legends.Remove(old);
                comp.legends.Remove(later);
            }
        }

        private static string Signature(IEnumerable<RuinFind> finds) => string.Join(";", finds.Select(f => $"{f.thingDefName}:{f.count}:{f.commodityIndex}"));

        private static int ThingCount(IEnumerable<RuinFind> finds) => finds.Sum(f => f.thingIds?.Count ?? 0);

        private static void BeforeSave()
        {
            if (fixture?.record == null && removalFixture?.record == null) return;
            reloadPending = true;
            if (fixture?.record != null)
            {
                savedRuinId = fixture.record.ruinId;
                savedCaravanId = fixture.caravan.ID;
                savedThingCount = ThingCount(fixture.record.finds);
            }
            if (removalFixture?.record != null)
            {
                savedRemovalRuinId = removalFixture.record.ruinId;
                savedRemovalCaravanId = removalFixture.caravan.ID;
            }
            // A caravan really on the road: it stands on a tile beside a closed ruin and has set out for it.
            Fixture road = MakeUnopenedFixture();
            Caravan walking = MakeCaravan(road.ruin);
            var beside = new List<PlanetTile>();
            Find.WorldGrid.GetTileNeighbors(road.ruin.Tile, beside);
            walking.Tile = beside.First(t => !Find.World.Impassable(t) && Find.WorldReachability.CanReach(t, road.ruin.Tile));
            RuinExpedition order = RuinExpeditions.Begin(walking, road.ruin);
            Expect("R5", order != null && walking.pather.StartPath(road.ruin.Tile, new RuinCaravanArrivalAction(road.ruin), repathImmediately: true),
                "the caravan beside the ruin could not set out");
            savedRoadRuinId = road.ruin.ID;
            savedRoadCaravanId = walking.ID;
        }

        private static void AfterReload()
        {
            if (!reloadPending) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var ruin = LivingWorldComponent.WorldObjectById(savedRuinId) as DestroyedSettlement;
            RuinExpedition record = RuinExpeditions.FindRecord(comp, savedRuinId);
            Caravan caravan = LivingWorldComponent.WorldObjectById(savedCaravanId) as Caravan;
            var removalRuin = LivingWorldComponent.WorldObjectById(savedRemovalRuinId) as DestroyedSettlement;
            RuinExpedition removalRecord = RuinExpeditions.FindRecord(comp, savedRemovalRuinId);
            Caravan removalCaravan = LivingWorldComponent.WorldObjectById(savedRemovalCaravanId) as Caravan;
            Expect("R4", ruin != null && record != null && caravan != null, "ruin, record, or caravan missing after reload");
            reloadChecked = true;
            if (ruin == null || record == null || caravan == null) return;
            Expect("R4", record.State == RuinExpeditionState.Exploring && record.findsSpawned, "mid-exploration state was not retained");
            Expect("R4", ThingCount(record.finds) == savedThingCount, "spawned thing IDs changed across reload");
            Expect("R4", record.finds.All(f => f.thingIds?.Count == f.quantities?.Count), "open ruin lost the quantities paired with its IDs");

            int before = ChronicleCount(comp, ruin.ID);
            RuinExpeditions.CaravanFormed(comp, ruin, caravan);
            Expect("R2", ChronicleCount(comp, ruin.ID) == before && record.caravanId == caravan.ID && !record.chronicleWritten,
                "caravan exit wrote the entry or lost the caravan before the map was removed");
            RuinExpeditions.MapRemoved(comp, ruin);
            Expect("R2", ChronicleCount(comp, ruin.ID) == before + 1, "map removal did not write exactly one Chronicle entry");
            Expect("R2", record.explored && record.chronicleWritten && record.finds.Count == 1, "carried find was not persisted");

            if (ruin.HasMap)
            {
                foreach (Building building in ruin.Map.listerThings.GetThingsOfType<Building>().Where(b => b.def.destroyable).ToList()) building.Destroy(DestroyMode.Vanish);
                foreach (Pawn pawn in ruin.Map.mapPawns.AllPawnsSpawned.ToList()) pawn.Destroy(DestroyMode.Vanish);
                ruin.CheckRemoveMapNow();
            }
            Expect("R2", !ruin.HasMap && !ruin.Destroyed, $"closing the map took the ruin off the world (map open: {ruin.HasMap}, destroyed: {ruin.Destroyed}). It is kept by RuinMapRetentionPatch: look for SILENT HOOK DestroyedSettlement.ShouldRemoveMapNow in the log (HookGuard.AskRuin puts it back), else for who else destroys it");
            if (ruin.Destroyed) return;
            bool alsoRemove = true;
            RuinMapRetentionPatch.Postfix(ruin, ref alsoRemove);
            Expect("R2", !alsoRemove, "the explored ruin was allowed to remove its world object");
            RuinExpeditionComp component = ruin.AllComps.OfType<RuinExpeditionComp>().FirstOrDefault();
            List<FloatMenuOption> options = RuinExpeditions.Options(component, caravan).ToList();
            Expect("R2", options.Count == 1 && options[0].Disabled && options[0].Label.Contains("Already explored"),
                "explored ruin did not offer one disabled dated line");

            Expect("R5", removalRuin != null && removalRecord != null && removalCaravan != null, "second ruin fixture missing after reload");
            if (removalRuin == null || removalRecord == null || removalCaravan == null) return;
            var roadRuin = LivingWorldComponent.WorldObjectById(savedRoadRuinId) as DestroyedSettlement;
            var walking = LivingWorldComponent.WorldObjectById(savedRoadCaravanId) as Caravan;
            RuinExpedition order = RuinExpeditions.FindRecord(comp, savedRoadRuinId);
            Expect("R5", roadRuin != null && walking?.pather is { Moving: true, ArrivalAction: RuinCaravanArrivalAction } && walking.pather.Destination == roadRuin.Tile
                && order is { State: RuinExpeditionState.Outbound } && order.caravanId == walking.ID,
                $"a caravan on its way to a ruin lost its order over the reload (ruin {roadRuin != null}, caravan {walking != null}, moving {walking?.pather?.Moving}, action {walking?.pather?.ArrivalAction?.GetType().Name ?? "none"}, order {order?.State.ToString() ?? "none"})");
            CleanupCaravan(walking);
            roadRuin?.Destroy();
            removalRecord.State = RuinExpeditionState.Outbound;
            removalRecord.caravanId = removalCaravan.ID;
            ForceOutbound(removalCaravan, removalRuin);
            if (removalRuin.HasMap)
            {
                Caravan inside = MakeCaravan(removalRuin);
                CaravanEnterMapUtility.Enter(inside, removalRuin.Map, CaravanEnterMode.Edge, CaravanDropInventoryMode.DoNotDrop, draftColonists: false);
            }
            Expect("R5", removalRuin.HasMap, "map disappeared while a caravan was inside");
            RuinExpeditions.Notify_PreparedForRemoval(comp);
            Expect("R5", RuinExpeditions.FindRecord(comp, removalRuin.ID) == removalRecord
                && removalRecord.State == RuinExpeditionState.Known && removalRecord.caravanId == -1, "the cancelled order lost its record or kept its caravan");
            Expect("R5", !removalCaravan.pather.Moving, "on-way custom arrival action was not stopped");
            Expect("R5", removalRuin.HasMap, "removal preparation removed the map with a caravan inside");
            removalChecked = true;
        }

        private static int ChronicleCount(LivingWorldComponent comp, int ruinId) => comp.chronicle.entries.Count(e =>
            e.def == LWChronicleDefOf.LW_RuinExplored && e.worldObjectId == ruinId);

        private static IEnumerable<string> Finish()
        {
            if (!ran) return problems;
            Expect("R4", reloadChecked, "save/reload while exploring did not run");
            Expect("R5", removalChecked, "removal preparation checks did not run");
            return problems;
        }
    }
}
