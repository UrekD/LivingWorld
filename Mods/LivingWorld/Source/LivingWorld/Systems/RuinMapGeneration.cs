using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>Late map step for a ruin expedition; the record is the only persistent state.</summary>
    public sealed class GenStep_RuinTown : GenStep
    {
        public int ruinId;
        public override int SeedPart => 0x4C575252;
        public override void Generate(Map map, GenStepParams parms) => RuinMapGeneration.Generate(map, ruinId, parms);
    }

    internal static class RuinMapGeneration
    {
        private static readonly IntVec3 MapSize = new IntVec3(120, 1, 120);
        private static readonly Dictionary<int, int> GeneratedMaps = new Dictionary<int, int>();
        /// <summary>In silver, what the finds of a ruin are worth at the least.</summary>
        private const float LeastFinds = 150f;

        /// <summary>Rock, geysers and wild animals the last ruin took with it: must be 0 (the ruins test reads it).</summary>
        internal static int LandLost { get; private set; }
        /// <summary>Of the last ruin: house cells without a roof, and how many of them have something growing.</summary>
        internal static int OpenInHouses { get; private set; }
        internal static int GrownInHouses { get; private set; }
        /// <summary>The house cells of the last ruin; null when it was made another way.</summary>
        internal static List<IntVec3> HouseCells { get; private set; }

        // A legend records the day of the fall, at longitude zero.
        internal static int AgeYears(LegendRecord legend, long now)
        {
            if (legend == null) return 0;
            long fall = (legend.year - 5500L) * GenDate.TicksPerYear + (long)legend.day * GenDate.TicksPerDay;
            return (int)(Math.Max(0L, now - fall) / GenDate.TicksPerYear);
        }

        internal static Map GenerateMap(DestroyedSettlement ruin, RuinExpedition record)
        {
            if (ruin == null || record == null) return null;
            if (record.explored || record.findsSpawned) return Current.Game.FindMap(ruin.Tile);
            HouseCells = null;
            var step = new GenStep_RuinTown { ruinId = record.ruinId };
            var def = new GenStepDef { defName = "LW_RuinTown", order = float.MaxValue, genStep = step };
            return GetOrGenerateMapUtility.GetOrGenerateMap(ruin.Tile, MapSize, null,
                new[] { new GenStepWithParams(def, default) });
        }

        internal static void Generate(Map map, int ruinId, GenStepParams parms)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || map?.Parent is not DestroyedSettlement ruin) return;
            RuinExpedition record = RuinExpeditions.FindRecord(comp, ruinId);
            if (record == null || record.ruinId != ruin.ID) return;
            GeneratedMaps[ruin.ID] = map.uniqueID;
            CleanupProhibited(map);

            LegendRecord legend = RuinExpeditions.FindLegend(comp, ruin, record.legendId);
            Faction former = comp.FactionById(legend?.factionA ?? -1);
            int years = AgeYears(legend, SimClock.TicksAbs);
            bool settlementBuilt = false;
            // Rock, geysers and what else the land had stay as they are: only the town falls.
            var land = map.listerThings.AllThings.Where(t => t is Building || t is Pawn pawn && WildAnimal(pawn)).ToList();
            var before = new HashSet<int>(map.listerThings.AllThings.Select(t => t.thingIDNumber));
            if (former?.def != null)
            {
                var settlement = new GenStep_Settlement
                {
                    generatePawns = false,
                    overrideFaction = former,
                    count = 1,
                    nearMapCenter = true,
                    warnOnFail = false,
                };
                try { settlement.Generate(map, parms); }
                catch (Exception e) { LWLog.Warning("ruin town: " + e.GetBaseException().Message); }
                settlementBuilt = map.listerThings.GetThingsOfType<Building>().Any(b => !before.Contains(b.thingIDNumber));
                // Some peoples put dead slaves on show in their towns: the game makes them fresh, and nobody has kept them so since the town fell.
                // A cage that is destroyed drops its body, so the cages are emptied first.
                foreach (Building_Casket cage in map.listerThings.GetThingsOfType<Building_Casket>().ToList())
                    if (!before.Contains(cage.thingIDNumber)) cage.GetDirectlyHeldThings().ClearAndDestroyContents();
                foreach (Thing body in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).ToList())
                    if (!before.Contains(body.thingIDNumber) && body is Corpse { InnerPawn.RaceProps.Humanlike: true }) body.Destroy();
            }

            if (!settlementBuilt)
            {
                // BaseRuins is abstract; simple monument ruins are the concrete vanilla fallback.
                var ruins = new GenStep_ScatterRuinsSimple
                {
                    count = 12,
                    nearMapCenter = true,
                    minSpacing = 4f,
                    warnOnFail = false,
                };
                ruins.Generate(map, parms);
            }

            List<IntVec3> houseCells = CaptureInteriorCells(map);
            if (houseCells.Count == 0) houseCells = CaptureRoofedCells(map);
            // The stores a living town would have are gone; what is left are the finds.
            foreach (Thing item in map.listerThings.AllThings.Where(t => t.def.category == ThingCategory.Item && !before.Contains(t.thingIDNumber)).ToList())
                if (!item.Destroyed) item.Destroy(DestroyMode.Vanish);
            int kept = land.Count(t => !t.Destroyed);
            List<IntVec3> damaged = RuinTown(map, houseCells, settlementBuilt, before, years);
            foreach (Thing item in map.listerThings.AllThings.Where(t => t.def.category == ThingCategory.Item && !before.Contains(t.thingIDNumber)).ToList())
                if (!item.Destroyed) item.Destroy(DestroyMode.Vanish);
            LandLost = kept - land.Count(t => !t.Destroyed);
            CleanupProhibited(map);

            // Mark before spawning: an exception can never make a second batch on a later visit.
            record.findsSpawned = true;
            SpawnFinds(map, record, houseCells);
            AddDetails(map, houseCells, damaged, years);
            if (legend != null) Overgrow(map, houseCells, damaged, years);
            HouseCells = houseCells;
            RuinPeople.DigGraves(map, comp, legend, former, houseCells);
        }

        internal static void PrepareExistingMap(Map map, RuinExpedition record)
        {
            if (map?.Parent is not DestroyedSettlement ruin || record == null || record.findsSpawned) return;
            GeneratedMaps[ruin.ID] = map.uniqueID;
            CleanupProhibited(map);
            List<IntVec3> houseCells = CaptureInteriorCells(map);
            if (houseCells.Count == 0) houseCells = CaptureRoofedCells(map);
            LegendRecord legend = RuinExpeditions.FindLegend(LivingWorldComponent.Instance, ruin, record.legendId);
            int years = AgeYears(legend, SimClock.TicksAbs);
            List<IntVec3> damaged = RuinTown(map, houseCells, false, null, years);
            CleanupProhibited(map);
            record.findsSpawned = true;
            SpawnFinds(map, record, houseCells);
            AddDetails(map, houseCells, damaged, years);
            if (legend?.Silent == true)
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                RuinPeople.DigGraves(map, comp, legend, comp.FactionById(legend.factionA), houseCells);
            }
        }

        internal static void ForgetMap(DestroyedSettlement ruin)
        {
            if (ruin != null) GeneratedMaps.Remove(ruin.ID);
        }

        internal static void CleanupIfRuin(Map map)
        {
            if (map?.Parent is not DestroyedSettlement ruin) return;
            if (GeneratedMaps.TryGetValue(ruin.ID, out int uniqueID) && uniqueID == map.uniqueID)
                CleanupProhibited(map);
        }

        private static List<IntVec3> CaptureInteriorCells(Map map)
        {
            var cells = new List<IntVec3>();
            var seen = new HashSet<IntVec3>();
            IReadOnlyList<Room> rooms = map.regionGrid.AllRooms;
            if (rooms != null)
                foreach (Room room in rooms)
                {
                    if (room == null || room.PsychologicallyOutdoors) continue;
                    foreach (IntVec3 cell in room.Cells) AddInteriorCell(map, cell, cells, seen);
                }
            return cells;
        }

        private static List<IntVec3> CaptureRoofedCells(Map map)
        {
            var cells = new List<IntVec3>();
            var seen = new HashSet<IntVec3>();
            for (int x = 0; x < map.Size.x; x++)
                for (int z = 0; z < map.Size.z; z++)
                    AddInteriorCell(map, new IntVec3(x, 0, z), cells, seen);
            return cells;
        }

        private static void AddInteriorCell(Map map, IntVec3 cell, List<IntVec3> cells, HashSet<IntVec3> seen)
        {
            if (!cell.InBounds(map) || !cell.Standable(map) || !cell.Roofed(map) || cell.GetEdifice(map) != null) return;
            if (seen.Add(cell)) cells.Add(cell);
        }

        /// <summary>What of a town can still stand in its ruin: walls, doors, cheap furniture. Whatever else ticks, shines or takes power is at
        /// work (fire, cooler, barrel, shuttle, crop).</summary>
        internal static bool CanStay(Thing thing) => (thing is Building_Door || thing.def.tickerType == TickerType.Never)
            && thing.TryGetComp<CompPower>() == null && thing.TryGetComp<CompGlower>() == null && thing.MarketValue < LeastFinds;

        private static bool OfCloth(Thing thing) => thing.Stuff?.stuffProps.categories is { } kinds
            && (kinds.Contains(StuffCategoryDefOf.Fabric) || kinds.Contains(StuffCategoryDefOf.Leathery));

        private static List<IntVec3> RuinTown(Map map, List<IntVec3> houseCells, bool settlementBuilt, HashSet<int> before, int years)
        {
            var damaged = new List<IntVec3>();
            if (!settlementBuilt) return damaged;
            foreach (Plant crop in map.listerThings.GetThingsOfType<Plant>().ToList())
                if (!before.Contains(crop.thingIDNumber) && !CanStay(crop)) crop.Destroy(DestroyMode.Vanish);
            List<Building> buildings = map.listerThings.GetThingsOfType<Building>().ToList();
            foreach (Building building in buildings)
            {
                if (building == null || building.Destroyed || before.Contains(building.thingIDNumber)) continue;
                bool door = building is Building_Door;
                bool wall = building.def == ThingDefOf.Wall;
                float chance = door || wall ? 0.5f : 0.85f;
                if (OfCloth(building)) chance = Math.Max(chance, years / 10f); // sandbags, bedrolls: rotten after ten years
                if (CanStay(building) && Rand.Value > chance) continue;
                IntVec3 position = building.Position;
                building.Destroy(DestroyMode.Vanish);
                if (!damaged.Contains(position)) damaged.Add(position);
            }
            foreach (IntVec3 cell in houseCells)
                if (Rand.Value < 0.8f) map.roofGrid.SetRoof(cell, null);
            return damaged;
        }

        internal static void SpawnFinds(Map map, RuinExpedition record, List<IntVec3> houseCells)
        {
            if (map == null || record?.finds == null || houseCells == null || houseCells.Count == 0) return;
            var ordered = new List<IntVec3>(houseCells);
            ordered.Sort((a, b) =>
            {
                int ah = Gen.HashCombineInt(Gen.HashCombineInt(a.x, a.z), record.ruinId);
                int bh = Gen.HashCombineInt(Gen.HashCombineInt(b.x, b.z), record.ruinId);
                int compare = ah.CompareTo(bh);
                if (compare != 0) return compare;
                compare = a.x.CompareTo(b.x);
                return compare != 0 ? compare : a.z.CompareTo(b.z);
            });
            var used = new HashSet<IntVec3>();
            int findIndex = 0;
            foreach (RuinFind find in record.finds)
            {
                int currentFindIndex = findIndex++;
                if (find == null || find.count <= 0 || find.thingDefName.NullOrEmpty()) continue;
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(find.thingDefName);
                if (def == null) continue;
                int remaining = find.count;
                int stackLimit = def.stackLimit > 0 ? def.stackLimit : 1;
                int start = ordered.Count == 0 ? 0 : (record.ruinId + currentFindIndex * 17) % ordered.Count;
                if (start < 0) start += ordered.Count;
                for (int n = 0; n < ordered.Count && remaining > 0; n++)
                {
                    IntVec3 cell = ordered[(start + n) % ordered.Count];
                    if (used.Contains(cell) || cell.GetThingList(map).Count != 0) continue;
                    if (!cell.Standable(map) || cell.GetEdifice(map) != null
                        || !GenSpawn.CanSpawnAt(def, cell, map, Rot4.North, canWipeEdifices: false)) continue;
                    Thing thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
                    if (thing == null) break;
                    thing.stackCount = Math.Min(remaining, stackLimit);
                    Thing spawned = GenSpawn.Spawn(thing, cell, map, Rot4.North);
                    if (spawned == null) break;
                    Track(find, spawned.thingIDNumber, spawned.stackCount);
                    used.Add(cell);
                    remaining -= spawned.stackCount;
                }
            }
        }

        private static void AddDetails(Map map, List<IntVec3> houseCells, List<IntVec3> damaged, int years)
        {
            var cells = new List<IntVec3>(damaged);
            foreach (IntVec3 cell in houseCells)
                if (!cells.Contains(cell)) cells.Add(cell);
            if (cells.Count == 0) return;
            ThingDef filth = ThingDefOf.Filth_Dirt;
            ThingDef ash = ThingDefOf.Filth_Ash;
            ThingDef plant = ThingDefOf.Plant_Grass;
            int count = Math.Min(80, cells.Count);
            foreach (IntVec3 cell in cells.InRandomOrder().Take(count))
            {
                if (!cell.InBounds(map) || !cell.Standable(map) || cell.GetThingList(map).Count != 0) continue;
                FilthMaker.TryMakeFilth(cell, map, filth, Rand.RangeInclusive(2, 5));
                FilthMaker.TryMakeFilth(cell, map, ash, Rand.RangeInclusive(1, 3));
                if (years >= 2 && Rand.Bool) TryDetail(map, plant, cell, 1);
            }
        }

        /// <summary>The land takes a town back: a few weeds after two years, more than half of the ground after thirty. Floors break up where something grows.</summary>
        private static void Overgrow(Map map, List<IntVec3> houseCells, List<IntVec3> damaged, int years)
        {
            GrownInHouses = 0;
            OpenInHouses = houseCells.Count(c => !c.Roofed(map));
            float share = Math.Min(0.6f, years * 0.02f);
            if (years < 2 || !map.Biome.AllWildPlants.Any()) return;
            var inHouses = new HashSet<IntVec3>(houseCells);
            foreach (IntVec3 cell in houseCells.Concat(damaged).Distinct().ToList())
            {
                if (Rand.Value > share || !cell.InBounds(map) || cell.Roofed(map) || cell.GetEdifice(map) != null || cell.GetFirstItem(map) != null || cell.GetPlant(map) != null) continue;
                ThingDef def = map.Biome.AllWildPlants.RandomElementByWeightWithFallback(p => map.Biome.CommonalityOfPlant(p));
                if (def == null || years < 15 && def.plant.IsTree) continue;
                // The floors of a generated town have no ground recorded under them.
                if (map.terrainGrid.CanRemoveTopLayerAt(cell)) map.terrainGrid.RemoveTopLayer(cell, doLeavings: false);
                if (cell.GetTerrain(map).fertility <= 0f) map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
                if (!def.CanEverPlantAt(cell, map, checkMapTemperature: false)) continue;
                var plant = (Plant)GenSpawn.Spawn(def, cell, map);
                plant.Growth = Rand.Range(0.4f, 1f);
                if (inHouses.Contains(cell)) GrownInHouses++;
            }
        }

        private static void TryDetail(Map map, ThingDef def, IntVec3 cell, int count)
        {
            if (def == null || count <= 0 || !GenSpawn.CanSpawnAt(def, cell, map, Rot4.North, canWipeEdifices: false)) return;
            GenSpawn.Spawn(def, cell, map);
        }

        internal static bool WildAnimal(Pawn pawn) => pawn.RaceProps.Animal && pawn.Faction == null;

        internal static void CleanupProhibited(Map map)
        {
            if (map == null) return;
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
                if (!pawn.Destroyed && !WildAnimal(pawn)) pawn.Destroy(DestroyMode.Vanish);
            foreach (Thing thing in map.listerThings.AllThings.ToList())
            {
                if (thing == null || thing.Destroyed) continue;
                bool powered = thing is ThingWithComps comps && comps.GetComp<CompPower>() != null;
                if (thing is Building_Turret || thing is Building_Trap || powered)
                    thing.Destroy(DestroyMode.Vanish);
            }
        }

        // Only stacks from open ruins are indexed. Keep their share separate from
        // identical goods the caravan brought in, even after the stacks merge.
        private static readonly Dictionary<int, RuinFind> tracked = new();

        internal static void ResetTracking() => tracked.Clear();

        internal static void TrackFinds(RuinExpedition record)
        {
            if (record.finds == null) return;
            foreach (RuinFind find in record.finds)
                if (find?.thingIds != null && find.quantities?.Count == find.thingIds.Count)
                    foreach (int id in find.thingIds) tracked[id] = find;
        }

        internal static void ForgetFinds(RuinExpedition record)
        {
            if (record.finds == null) return;
            foreach (RuinFind find in record.finds)
            {
                if (find?.thingIds == null) continue;
                foreach (int id in find.thingIds) tracked.Remove(id);
                find.thingIds = find.quantities = null;
            }
        }

        private static void Track(RuinFind find, int id, int quantity)
        {
            int index = find.thingIds?.IndexOf(id) ?? -1;
            if (index >= 0) find.quantities[index] += quantity;
            else
            {
                (find.thingIds ??= new()).Add(id);
                (find.quantities ??= new()).Add(quantity);
                tracked[id] = find;
            }
        }

        private static void MoveShare(Thing source, Thing target, int moved)
        {
            if (moved <= 0 || !tracked.TryGetValue(source.thingIDNumber, out RuinFind find)) return;
            int index = find.thingIds.IndexOf(source.thingIDNumber);
            int share = Math.Min(moved, find.quantities[index]);
            find.quantities[index] -= share;
            if (find.quantities[index] == 0)
            {
                tracked.Remove(source.thingIDNumber);
                find.thingIds.RemoveAt(index);
                find.quantities.RemoveAt(index);
            }
            if (target == null) find.taken = Math.Min(find.count, find.taken + share);
            else Track(find, target.thingIDNumber, share);
        }

        internal static void CountDeparture(Caravan caravan, RuinExpedition record)
        {
            if (record.finds == null || tracked.Count == 0) return;
            foreach (Thing item in ThingOwnerUtility.GetAllThingsRecursively(caravan))
                if (tracked.TryGetValue(item.thingIDNumber, out RuinFind find) && record.finds.Contains(find))
                    MoveShare(item, null, item.stackCount);
        }

        [HarmonyPatch(typeof(Thing), nameof(Thing.SplitOff))]
        private static class SplitFind
        {
            public static void Postfix(Thing __instance, Thing __result)
            {
                if (tracked.Count != 0 && __result != null && __result != __instance)
                    MoveShare(__instance, __result, __result.stackCount);
            }
        }

        [HarmonyPatch(typeof(Thing), nameof(Thing.TryAbsorbStack))]
        private static class MergeFind
        {
            public static void Prefix(Thing other, out int __state) => __state = other.stackCount;

            public static void Postfix(Thing __instance, Thing other, int __state)
            {
                if (tracked.Count != 0) MoveShare(other, __instance, __state - other.stackCount);
            }
        }
    }

    [HarmonyPatch(typeof(MapGenerator), nameof(MapGenerator.GenerateMap))]
    public static class RuinMapGenerationCleanupPatch
    {
        public static void Postfix(Map __result) => RuinMapGeneration.CleanupIfRuin(__result);
    }

    [HarmonyPatch(typeof(DestroyedSettlement), nameof(DestroyedSettlement.ShouldRemoveMapNow))] // lint-ok map-removal-hook: the guard that keeps an explored ruin on the world
    public static class RuinMapRetentionPatch
    {
        public static void Postfix(DestroyedSettlement __instance, ref bool alsoRemoveWorldObject)
        {
            if (HookGuard.Asked(typeof(RuinMapRetentionPatch))) return;
            RuinExpedition record = RuinExpeditions.FindRecord(LivingWorldComponent.Instance, __instance.ID);
            if (record == null || (!record.explored && record.State != RuinExpeditionState.Exploring)) return;
            alsoRemoveWorldObject = false;
        }
    }
}
