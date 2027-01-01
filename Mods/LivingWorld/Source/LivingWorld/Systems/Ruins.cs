using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public enum RuinExpeditionState : byte { Known = 0, Outbound = 1, Exploring = 2 }

    /// <summary>One bounded find from a ruin. Names are deliberate so old saves never need a ThingDef reference.</summary>
    public class RuinFind : IExposable
    {
        public string thingDefName;
        public int count;
        public int commodityIndex = -1;
        public List<int> thingIds;
        internal List<int> quantities;
        internal int taken;

        public void ExposeData()
        {
            Scribe_Values.Look(ref thingDefName, "thing");
            Scribe_Values.Look(ref count, "count", 0);
            Scribe_Values.Look(ref commodityIndex, "commodity", -1);
            if (thingIds != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref thingIds, "things", LookMode.Value);
            if (quantities != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref quantities, "quantities", LookMode.Value);
            Scribe_Values.Look(ref taken, "taken", 0);
        }
    }

    /// <summary>A known ruin, or one player expedition at it. A missing list/key means inert; loading draws no RNG.</summary>
    public class RuinExpedition : IExposable
    {
        public int ruinId = -1;
        public int caravanId = -1;
        public int legendId = -1;
        public byte state;
        public bool snapshot;
        public bool findsSpawned;
        public bool explored;
        public int exploredYear = -1;
        public bool chronicleWritten;
        public List<RuinFind> finds = new List<RuinFind>();

        public RuinExpeditionState State
        {
            get => (RuinExpeditionState)state;
            set => state = (byte)value;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref ruinId, "ruin", -1);
            Scribe_Values.Look(ref caravanId, "caravan", -1);
            Scribe_Values.Look(ref legendId, "legend", -1);
            Scribe_Values.Look(ref state, "state", (byte)RuinExpeditionState.Known);
            Scribe_Values.Look(ref snapshot, "snapshot", false);
            Scribe_Values.Look(ref findsSpawned, "findsSpawned", false);
            Scribe_Values.Look(ref explored, "explored", false);
            Scribe_Values.Look(ref exploredYear, "exploredYear", -1);
            Scribe_Values.Look(ref chronicleWritten, "chronicleWritten", false);
            Scribe_Collections.Look(ref finds, "finds", LookMode.Deep);
        }
    }

    /// <summary>The caravan-facing half of a DestroyedSettlement. Menu reads draw no random numbers.</summary>
    public class RuinExpeditionComp : WorldObjectComp
    {
        internal Dictionary<int, IntVec3> houses;
        internal List<HiddenWalker> hidden;

        public override void PostExposeData()
        {
            if (houses != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref houses, "lw_walkerPosts", LookMode.Value, LookMode.Value);
            if (hidden != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref hidden, "lw_hiddenWalkers", LookMode.Deep);
        }

        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Caravan caravan) => RuinExpeditions.Options(this, caravan);
        public override void PostCaravanFormed(Caravan caravan) => RuinExpeditions.CaravanFormed(LivingWorldComponent.Instance, parent as DestroyedSettlement, caravan);

        public override void CompTickInterval(int delta)
        {
            if (!parent.IsHashIntervalTick(30, delta) || parent is not DestroyedSettlement { Map: { } map } ruin) return;
            SilentDead.Reveal(map, this);
            if (!ModsConfig.AnomalyActive || map.mapPawns.SpawnedShamblers.Count == 0) return;
            if (houses == null)
            {
                var world = LivingWorldComponent.Instance;
                var record = RuinExpeditions.FindRecord(world, ruin.ID);
                if (record?.explored != true || RuinExpeditions.FindLegend(world, ruin, record.legendId)?.Silent != true) return;
                // Older saves did not record the starting cells.
                houses = new();
                foreach (Pawn pawn in map.mapPawns.SpawnedShamblers)
                    houses[pawn.thingIDNumber] = pawn.Position;
            }
            SilentDead.StopPursuit(map, houses);
        }

        public override void PostMyMapRemoved()
        {
            hidden = null;
            houses = null;
            RuinExpeditions.MapRemoved(LivingWorldComponent.Instance, parent as DestroyedSettlement);
        }
        public override void PostPostRemove() => RuinExpeditions.RemoveRuin(LivingWorldComponent.Instance, parent as DestroyedSettlement);
    }

    public static class RuinCompInjector
    {
        internal static readonly WorldCompSetup Setup = new(typeof(DestroyedSettlement), typeof(RuinExpeditionComp));
        public static void Inject() => Setup.Inject(DefDatabase<WorldObjectDef>.AllDefsListForReading);
    }

    /// <summary>A saved arrival action; removal preparation stops it before the mod is absent.</summary>
    public class RuinCaravanArrivalAction : CaravanArrivalAction
    {
        private DestroyedSettlement ruin;
        internal int RuinId => ruin?.ID ?? -1;

        public override string Label => "LW_Ruin_Explore".Translate().Resolve();
        public override string ReportString => "LW_Ruin_Approaching".Translate().Resolve();

        public RuinCaravanArrivalAction() { }
        public RuinCaravanArrivalAction(DestroyedSettlement ruin) => this.ruin = ruin;

        public override FloatMenuAcceptanceReport StillValid(Caravan caravan, PlanetTile destinationTile)
        {
            if (ruin == null || caravan == null || ruin.Tile != destinationTile)
                return FloatMenuAcceptanceReport.WithFailReason("LW_Ruin_Unavailable".Translate().Resolve());
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            RuinExpedition record = RuinExpeditions.FindRecord(comp, ruin.ID);
            if (record != null && record.State == RuinExpeditionState.Outbound && record.caravanId != caravan.ID)
                return FloatMenuAcceptanceReport.WithFailReason("LW_Ruin_Busy".Translate().Resolve());
            if (comp == null || comp.preparedForRemoval || LivingWorldMod.PreparingForRemoval)
                return FloatMenuAcceptanceReport.WithFailReason("LW_Ruin_Unavailable".Translate().Resolve());
            // This runs every caravan tick; Enter performs the full visit check on arrival.
            return FloatMenuAcceptanceReport.WasAccepted;
        }

        public override void Arrived(Caravan caravan) => RuinExpeditions.Enter(caravan, ruin);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref ruin, "ruin");
        }
    }

    /// <summary>The game gives the order kept on an ambush map to the caravan formed there, which the ruin must know by then.</summary>
    [HarmonyPatch(typeof(RetainedCaravanData), nameof(RetainedCaravanData.Notify_CaravanFormed))]
    public static class Patch_RetainedCaravanData_RuinOrder
    {
        public static void Prefix(Caravan caravan, CaravanArrivalAction ___arrivalAction)
        {
            if (caravan != null && ___arrivalAction is RuinCaravanArrivalAction order) RuinExpeditions.OrderPassesOn(order, caravan);
        }
    }

    public static class RuinExpeditions
    {
        private static ThingDef[] Candidates() => new[]
        {
            ThingDefOf.WoodLog, ThingDefOf.Steel, ThingDefOf.ComponentIndustrial, ThingDefOf.Cloth,
            ThingDefOf.MedicineHerbal, ThingDefOf.MealSurvivalPack, ThingDefOf.Gold,
        };

        internal static IEnumerable<FloatMenuOption> Options(RuinExpeditionComp comp, Caravan caravan)
        {
            if (comp?.parent is not DestroyedSettlement ruin || caravan?.pather == null) yield break;
            if (LivingWorldComponent.Instance is { preparedForRemoval: true } || LivingWorldMod.PreparingForRemoval) yield break;
            RuinExpedition existing = FindRecord(LivingWorldComponent.Instance, ruin.ID);
            if (existing?.explored == true)
            {
                yield return new FloatMenuOption(ExploreLabel(existing), null);
                yield break;
            }
            if (existing != null && existing.State == RuinExpeditionState.Outbound && existing.caravanId != caravan.ID)
            {
                yield return new FloatMenuOption("LW_Ruin_Busy".Translate().Resolve(), null);
                yield break;
            }
            if (VehiclesCompat.IsVehicleCaravan(caravan))
            {
                if (OpenTo(caravan, ruin)) yield return new FloatMenuOption("LW_Ruin_Vehicle".Translate().Resolve(), null);
                yield break;
            }
            if (!CanOffer(caravan, ruin)) yield break;
            LegendRecord legend = FindLegend(LivingWorldComponent.Instance, ruin, existing?.legendId ?? -1);
            bool risk = RuinPeople.MayDefend(ruin, caravan) && legend?.Silent != true;
            bool walkers = legend?.Silent == true && SilentDead.Allowed
                && RuinMapGeneration.AgeYears(legend, SimClock.TicksAbs) < SilentDead.MaxAge;
            FloatMenuOption option = new FloatMenuOption((risk || walkers ? "LW_Ruin_Defended" : "LW_Ruin_Explore").Translate().Resolve(), () =>
            {
                RuinExpedition record = Begin(caravan, ruin);
                if (record == null) return;
                if (!caravan.pather.StartPath(ruin.Tile, new RuinCaravanArrivalAction(ruin), repathImmediately: true))
                {
                    record.State = RuinExpeditionState.Known;
                    record.caravanId = -1;
                }
            });
            yield return option;
        }

        internal static bool CanVisit(Caravan caravan, DestroyedSettlement ruin) => OpenTo(caravan, ruin) && !VehiclesCompat.IsVehicleCaravan(caravan);

        /// <summary><see cref="CanVisit"/>, but for vehicles, which cannot enter a ruin.</summary>
        private static bool OpenTo(Caravan caravan, DestroyedSettlement ruin)
        {
            if (Find.WorldObjects == null || caravan == null || ruin == null || !caravan.IsPlayerControlled
                || !caravan.Spawned || caravan.Destroyed || !caravan.Tile.Valid || !ruin.Spawned || ruin.Destroyed || !ruin.Tile.Valid || ruin.HasMap
                || Current.Game.FindMap(ruin.Tile) != null) return false;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!CanUseRuin(comp, ruin, out RuinExpedition record)) return false;
            if (record?.explored == true || (record?.findsSpawned == true && record.State != RuinExpeditionState.Exploring)) return false;
            return record == null || (record.State != RuinExpeditionState.Exploring
                && (record.State != RuinExpeditionState.Outbound || record.caravanId == caravan.ID));
        }

        private static bool CanOffer(Caravan caravan, DestroyedSettlement ruin) =>
            CanVisit(caravan, ruin) && caravan.CanReach(ruin.Tile);

        private static bool CanUseRuin(LivingWorldComponent comp, DestroyedSettlement ruin, out RuinExpedition record)
        {
            record = null;
            if (comp == null || comp.preparedForRemoval || LivingWorldMod.PreparingForRemoval || SimClock.InHistory || !LivingWorldStartup.SimulationReady
                || Find.WorldObjects == null || !ruin.Tile.Valid) return false;
            if (Find.WorldObjects.DestroyedSettlementAt(ruin.Tile) != ruin
                || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(ruin.Tile)
                || Expansion.OccupiedByOther(ruin.Tile, ruin)) return false;
            MapParent other = Find.WorldObjects.MapParentAt(ruin.Tile);
            if (other != null && other != ruin) return false;
            if (!ruin.questTags.NullOrEmpty() && SettlementOps.QuestRelated(ruin.questTags, QuestLive)) return false;
            record = FindRecord(comp, ruin.ID);
            return FindLegend(comp, ruin, record?.legendId ?? -1) != null;
        }

        internal static bool Reserved(DestroyedSettlement ruin) =>
            FindRecord(LivingWorldComponent.Instance, ruin.ID)?.State is RuinExpeditionState.Outbound or RuinExpeditionState.Exploring
            || (!ruin.questTags.NullOrEmpty() && SettlementOps.QuestRelated(ruin.questTags, QuestLive));

        private static bool? QuestLive(int id)
        {
            QuestManager manager = Find.QuestManager;
            if (manager == null) return null;
            foreach (Quest quest in manager.QuestsListForReading)
                if (quest.id == id) return !quest.Historical;
            return false;
        }

        internal static RuinExpedition Begin(Caravan caravan, DestroyedSettlement ruin)
        {
            if (caravan?.pather == null || !CanVisit(caravan, ruin)) return null;
            RuinExpedition record = EnsureRecord(LivingWorldComponent.Instance, ruin);
            if (record == null) return null;
            foreach (RuinExpedition previous in LivingWorldComponent.Instance.lw_ruinExpeditions)
                if (previous != record && previous?.State == RuinExpeditionState.Outbound && previous.caravanId == caravan.ID)
                {
                    previous.State = RuinExpeditionState.Known;
                    previous.caravanId = -1;
                }
            record.State = RuinExpeditionState.Outbound;
            record.caravanId = caravan.ID;
            return record;
        }

        /// <summary>After an ambush the group goes on as a new caravan, and the order kept for it goes to that one. A caravan that still exists keeps its order.</summary>
        internal static void OrderPassesOn(RuinCaravanArrivalAction order, Caravan formed)
        {
            RuinExpedition record = FindRecord(LivingWorldComponent.Instance, order.RuinId);
            if (record?.State == RuinExpeditionState.Outbound && LivingWorldComponent.WorldObjectById(record.caravanId) is not Caravan { Destroyed: false })
                record.caravanId = formed.ID;
        }

        internal static void Enter(Caravan caravan, DestroyedSettlement ruin)
        {
            if (caravan == null || ruin == null || caravan.Tile != ruin.Tile) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            RuinExpedition record = FindRecord(comp, ruin.ID);
            if (record?.explored == true || record?.findsSpawned == true) return;
            if (!CanVisit(caravan, ruin)) return;
            if (record == null || record.caravanId != caravan.ID) record = EnsureRecord(comp, ruin);
            if (record == null || record.State == RuinExpeditionState.Exploring) return;
            var passengers = new List<Pawn>(caravan.PawnsListForReading);
            Building_PassengerShuttle shuttle = caravan.Shuttle;
            ThingOwner owner = shuttle?.holdingOwner;
            record.State = RuinExpeditionState.Exploring;
            record.caravanId = caravan.ID;
            try
            {
                Map map = RuinMapGeneration.GenerateMap(ruin, record);
                if (map == null) throw new InvalidOperationException("No map returned for the ruin.");
                if (map.Parent != ruin) throw new InvalidOperationException("The ruin map parent changed.");
                if (!record.findsSpawned) RuinMapGeneration.PrepareExistingMap(map, record);
                LegendRecord legend = FindLegend(comp, ruin, record.legendId);
                Faction defenders = RuinPeople.Settle(map, record.ruinId, caravan, legend);
                if (defenders != null) Find.TickManager.Notify_GeneratedPotentiallyHostileMap();
                CaravanEnterMapUtility.Enter(caravan, map, CaravanEnterMode.Edge, CaravanDropInventoryMode.DoNotDrop, draftColonists: false);
                if (passengers.Exists(p => p.Map != map) || shuttle != null && !shuttle.Spawned)
                    throw new InvalidOperationException("Incomplete ruin transfer.");
                MarkExplored(record);
                string message = EntryText(comp, ruin, record, defenders);
                if (!message.NullOrEmpty()) MessageLines.Send(message, ruin, MessageTypeDefOf.NeutralEvent);
            }
            catch (Exception e)
            {
                LWLog.Error("ruin expedition entry: " + e);
                if (!record.explored) RecoverEntry(ruin, record, caravan, passengers, shuttle, owner);
            }
        }

        // Generation registers a map before finalization. Vanilla removes the shuttle first,
        // then each pawn as they spawn, and destroys the caravan only after the last spawn.
        internal static void RecoverEntry(DestroyedSettlement ruin, RuinExpedition record, Caravan caravan,
            List<Pawn> passengers, Building_PassengerShuttle shuttle, ThingOwner owner)
        {
            Map map = ruin.Map;
            if (BringBack(caravan, map, passengers, shuttle, owner))
            {
                MarkExplored(record);
                return;
            }
            if (map != null && map.Parent == ruin && !map.mapPawns.AnyPawnBlockingMapRemoval && shuttle?.Spawned != true)
                Current.Game.DeinitAndRemoveMap(map, notifyPlayer: false);
            if (!ruin.HasMap) ResetEntry(record, ruin);
        }

        /// <summary>
        /// A caravan's way onto a map broke off: the shuttle goes back to who carried it. True when everybody stands on the map all the same, and the caravan is done with; else
        /// everybody is back in the caravan. One who cannot be brought back does not keep the others from it.
        /// </summary>
        internal static bool BringBack(Caravan caravan, Map map, List<Pawn> passengers, Building_PassengerShuttle shuttle, ThingOwner owner)
        {
            if (shuttle is { Spawned: false, Destroyed: false, holdingOwner: null } && owner?.TryAdd(shuttle) != true)
                LWLog.Error("caravan entry: could not return the shuttle to its inventory");
            if (map != null && passengers.TrueForAll(p => p.Map == map))
            {
                if (!caravan.Destroyed) caravan.Destroy();
                return true;
            }
            foreach (Pawn pawn in passengers)
            {
                if (pawn.Destroyed || pawn.Dead || caravan.ContainsPawn(pawn)) continue;
                try
                {
                    if (!caravan.Destroyed && (pawn.Spawned ? pawn.Map == map : pawn.holdingOwner == null)) // the map itself holds those who stand on it
                        caravan.AddPawn(pawn, addCarriedPawnToWorldPawnsIfAny: true);
                    if (caravan.ContainsPawn(pawn) && !Find.WorldPawns.Contains(pawn)) Find.WorldPawns.PassToWorld(pawn);
                }
                catch (Exception e)
                {
                    LWLog.Error($"caravan entry: could not bring pawn {pawn.thingIDNumber} back: {e}");
                }
            }
            return false;
        }

        private static void ResetEntry(RuinExpedition record, DestroyedSettlement ruin)
        {
            record.State = RuinExpeditionState.Known;
            record.caravanId = -1;
            record.findsSpawned = false;
            RuinMapGeneration.ForgetFinds(record);
        }

        private static RuinExpedition EnsureRecord(LivingWorldComponent comp, DestroyedSettlement ruin)
        {
            if (comp == null || ruin == null) return null;
            RuinExpedition record = FindRecord(comp, ruin.ID);
            if (record?.explored == true || record?.findsSpawned == true) return record;
            LegendRecord legend = FindLegend(comp, ruin, record?.legendId ?? -1);
            if (legend == null) return null;
            if (record == null)
            {
                record = new RuinExpedition { ruinId = ruin.ID };
                (comp.lw_ruinExpeditions ??= new List<RuinExpedition>()).Add(record);
            }
            record.legendId = legend.id;
            if (!record.snapshot || record.finds == null)
            {
                record.finds = FallbackFinds(comp, legend, ruin.ID);
                record.snapshot = true;
            }
            return record;
        }

        internal static void RecordRaze(LivingWorldComponent comp, DestroyedSettlement ruin, LegendRecord legend, List<RuinFind> finds)
        {
            if (comp == null || ruin == null || legend == null) return;
            RuinExpedition record = FindRecord(comp, ruin.ID);
            if (record == null)
            {
                record = new RuinExpedition { ruinId = ruin.ID };
                (comp.lw_ruinExpeditions ??= new List<RuinExpedition>()).Add(record);
            }
            record.legendId = legend.id;
            record.State = RuinExpeditionState.Known;
            record.caravanId = -1;
            record.snapshot = finds != null;
            record.findsSpawned = false;
            record.explored = false;
            record.exploredYear = -1;
            record.chronicleWritten = false;
            record.finds = finds ?? new List<RuinFind>();
        }

        /// <summary>Called before SettlementOps.Raze destroys the town; this is a read-only stock snapshot.</summary>
        internal static List<RuinFind> CaptureGoods(Settlement town)
        {
            CompSettlementLife life = town?.GetComponent<CompSettlementLife>();
            if (life?.stock == null) return null;
            var representatives = new Dictionary<int, ThingDef>();
            foreach (ThingDef def in Candidates())
            {
                CommodityDef commodity = Commodities.Of(def);
                if (commodity != null && !representatives.ContainsKey(commodity.index)) representatives.Add(commodity.index, def);
            }
            var finds = new List<RuinFind>(4);
            float spent = 0f;
            for (int i = 0; i < life.stock.Length && finds.Count < 4; i++)
            {
                if (life.stock[i] <= 0f || !representatives.TryGetValue(i, out ThingDef def)) continue;
                CommodityDef commodity = Commodities.Of(def);
                float unitValue = def.BaseMarketValue;
                if (commodity == null || unitValue <= 0f) continue;
                float silver = life.stock[i] * commodity.silverPerUnit;
                int count = Mathf.Clamp(Mathf.CeilToInt(silver / unitValue), 1, 12);
                int affordable = Mathf.Max(0, Mathf.FloorToInt((600f - spent) / unitValue));
                count = Math.Min(count, affordable);
                if (count <= 0) continue;
                finds.Add(new RuinFind { thingDefName = def.defName, count = count, commodityIndex = i });
                spent += count * unitValue;
            }
            return finds;
        }

        internal static List<RuinFind> FallbackFinds(LivingWorldComponent comp, LegendRecord legend, int ruinId)
        {
            var finds = new List<RuinFind>(4);
            // A home of yours has no stock the world knew of: whatever was there you took, or it went with the map.
            if (comp == null || legend == null || LegendRecords.IsHome(legend)) return finds;
            TechLevel tech = TechLevel.Undefined;
            Faction former = comp.FactionById(legend.factionA);
            if (former?.def != null) tech = former.def.techLevel;
            ThingDef[] table = FallbackTable(tech);
            if (table.Length == 0) return finds;
            int target = 150 + RuinHash(ruinId, 0x52494646) % 251;
            int rows = Math.Min(4, table.Length);
            var used = new HashSet<int>();
            float spent = 0f;
            for (int row = 0; row < rows && spent < target && used.Count < table.Length; row++)
            {
                int index = RuinHash(ruinId, 0x52490000 + row) % table.Length;
                while (used.Contains(index)) index = (index + 1) % table.Length;
                used.Add(index);
                ThingDef def = table[index];
                float unit = UnitSilver(def);
                int left = Math.Max(1, rows - finds.Count);
                float desired = Math.Max(unit, (target - spent) / left);
                int count = Math.Max(1, Mathf.CeilToInt(desired / unit));
                int affordable = Mathf.Max(0, Mathf.FloorToInt((400f - spent) / unit));
                count = Math.Min(count, affordable);
                if (count <= 0) continue;
                CommodityDef commodity = Commodities.Of(def);
                finds.Add(new RuinFind
                {
                    thingDefName = def.defName,
                    count = count,
                    commodityIndex = commodity?.index ?? -1,
                });
                spent += count * unit;
            }
            if (spent < 150f)
                foreach (RuinFind find in finds)
                {
                    ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(find.thingDefName);
                    if (def == null) continue;
                    float unit = UnitSilver(def);
                    int additional = Mathf.CeilToInt((150f - spent) / unit);
                    int affordable = Mathf.Max(0, Mathf.FloorToInt((400f - spent) / unit));
                    additional = Math.Min(additional, affordable);
                    if (additional <= 0) continue;
                    find.count += additional;
                    spent += additional * unit;
                    if (spent >= 150f) break;
                }
            return finds;
        }

        private static ThingDef[] FallbackTable(TechLevel tech)
        {
            string[] names = FallbackNames(tech);
            var table = new List<ThingDef>(names.Length);
            foreach (string name in names)
            {
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name);
                if (def != null) table.Add(def);
            }
            return table.ToArray();
        }

        internal static string[] FallbackNames(TechLevel tech)
        {
            if (tech <= TechLevel.Neolithic) return new[] { "Leather_Plain", "WoodLog", "MedicineHerbal", "Pemmican", "MeleeWeapon_Spear" };
            if (tech == TechLevel.Medieval) return new[] { "Cloth", "Steel", "Silver" };
            if (tech == TechLevel.Industrial) return new[] { "ComponentIndustrial", "Steel", "MedicineIndustrial", "MealSurvivalPack" };
            return new[] { "ComponentIndustrial", "Plasteel", "Silver", "MedicineIndustrial" };
        }

        internal static float UnitSilver(ThingDef def)
        {
            if (def == null) return 1f;
            if (def.BaseMarketValue > 0f) return def.BaseMarketValue;
            CommodityDef commodity = Commodities.Of(def);
            return commodity != null && commodity.silverPerUnit > 0f ? commodity.silverPerUnit : 1f;
        }

        private static int RuinHash(int ruinId, int salt) => Gen.HashCombineInt(ruinId, salt) & int.MaxValue;

        /// <summary>While a ruin is open: the hook that keeps it on the world must be there when its map closes.</summary>
        internal static void AskHook(LivingWorldComponent comp)
        {
            if (comp.lw_ruinExpeditions == null) return;
            foreach (RuinExpedition record in comp.lw_ruinExpeditions)
                if (record is { findsSpawned: true } && LivingWorldComponent.WorldObjectById(record.ruinId) is DestroyedSettlement { HasMap: true } ruin) HookGuard.AskRuin(ruin);
        }

        internal static void CaravanFormed(LivingWorldComponent comp, DestroyedSettlement ruin, Caravan caravan)
        {
            HookGuard.AskRuin(ruin); // the map can close in this very tick
            RuinExpedition record = FindRecord(comp, ruin?.ID ?? -1);
            if (caravan == null || record == null || !record.findsSpawned || record.chronicleWritten) return;
            if (record.State != RuinExpeditionState.Exploring && record.State != RuinExpeditionState.Known) return;
            MarkExplored(record);
            record.State = RuinExpeditionState.Known;
            record.caravanId = caravan.ID;
            RuinMapGeneration.CountDeparture(caravan, record);
        }

        private static void MarkExplored(RuinExpedition record)
        {
            if (record.explored) return;
            record.explored = true;
            record.exploredYear = LegendRecords.YearNow();
        }

        private static string ExploreLabel(RuinExpedition record) => record.exploredYear >= 0
            ? "LW_Ruin_Explored".Translate(record.exploredYear.Named("YEAR")).Resolve()
            : "LW_Ruin_ExploredUnknown".Translate().Resolve();

        internal static string EntryText(LivingWorldComponent comp, DestroyedSettlement ruin, RuinExpedition record, Faction defenders)
        {
            string text = StoryText(comp, ruin, record, includeGoods: false);
            if (defenders == null) return text;
            return text + " " + (FindLegend(comp, ruin, record.legendId)?.Silent == true
                ? "LW_Ruin_Walkers".Translate().Resolve()
                : "LW_Ruin_Outlaws".Translate(defenders.Name.Named("FACTION")).Resolve());
        }

        private static void WriteChronicleSafely(LivingWorldComponent comp, DestroyedSettlement ruin, RuinExpedition record)
        {
            try { WriteChronicle(comp, ruin, record); }
            catch (Exception e) { LWLog.Error("ruin expedition chronicle: " + e.GetBaseException().Message); }
        }

        private static void WriteChronicle(LivingWorldComponent comp, DestroyedSettlement ruin, RuinExpedition record)
        {
            if (comp?.chronicle == null || ruin == null || record == null || record.chronicleWritten) return;
            LegendRecord legend = FindLegend(comp, ruin, record.legendId);
            if (legend == null) return;
            record.chronicleWritten = true;
            string text = StoryText(comp, ruin, record, includeGoods: true);
            Faction former = comp.FactionById(legend.factionA);
            comp.chronicle.Record(LWChronicleDefOf.LW_RuinExplored, text, former, Faction.OfPlayer, wo: ruin,
                tile: ruin.Tile, involvesPlayer: true);
        }

        internal static string StoryText(LivingWorldComponent comp, DestroyedSettlement ruin, RuinExpedition record, bool includeGoods)
        {
            LegendRecord legend = FindLegend(comp, ruin, record.legendId);
            if (legend == null) return "";
            Faction former = comp.FactionById(legend.factionA);
            string place = !legend.place.NullOrEmpty() ? legend.place : ruin.Label;
            string people = !legend.nameA.NullOrEmpty() ? legend.nameA : former?.Name;
            if (place.NullOrEmpty()) place = "LW_Ruin_Unknown".Translate().Resolve();
            if (people.NullOrEmpty()) people = "LW_Ruin_Unknown".Translate().Resolve();
            string text = (includeGoods ? "LW_Ruin_Story" : "LW_Ruin_Here").Translate(place.Named("PLACE"), people.Named("FACTION")).Resolve();
            (string destroyer, int year) = FallInfo(comp, legend);
            if (legend.Silent)
                text += " " + "LW_Ruin_FallSilent".Translate(year.Named("YEAR")).Resolve();
            else if (!destroyer.NullOrEmpty() && year >= 0)
                text += " " + "LW_Ruin_Fall".Translate(destroyer.Named("DESTROYER"), year.Named("YEAR")).Resolve();
            else if (year >= 0)
                text += " " + "LW_Ruin_FallYear".Translate(year.Named("YEAR")).Resolve();
            else if (!includeGoods)
                text += " " + "LW_Ruin_FallUnknown".Translate().Resolve();
            if (includeGoods)
            {
                string goods = GoodsText(record);
                if (!goods.NullOrEmpty()) text += " " + "LW_Ruin_Carried".Translate(goods.Named("GOODS")).Resolve();
            }
            return text;
        }

        internal static (string destroyer, int year) FallInfo(LivingWorldComponent comp, LegendRecord legend)
        {
            if (legend == null || comp?.legends == null) return (null, -1);
            return (legend.nameB, legend.year);
        }

        internal static string GoodsText(RuinExpedition record)
        {
            if (record?.finds == null || record.finds.Count == 0) return "";
            var parts = new List<string>(record.finds.Count);
            foreach (RuinFind find in record.finds)
            {
                if (find == null || find.count <= 0 || find.thingDefName.NullOrEmpty()) continue;
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(find.thingDefName);
                if (def != null) parts.Add(GenLabel.ThingLabel(def, null, find.count)); // "steel x12": the pluraliser makes "12 steels"
            }
            return string.Join(", ", parts);
        }

        internal static void MapRemoved(LivingWorldComponent comp, DestroyedSettlement ruin)
        {
            RuinExpedition record = FindRecord(comp, ruin?.ID ?? -1);
            if (record == null || record.State == RuinExpeditionState.Outbound) return;
            if (!record.explored)
            {
                ResetEntry(record, ruin);
                return;
            }
            RuinMapGeneration.ForgetFinds(record);
            if (!record.chronicleWritten && record.State == RuinExpeditionState.Known && record.caravanId >= 0)
            {
                record.finds ??= new List<RuinFind>();
                record.finds.RemoveAll(f => f == null || f.taken == 0);
                foreach (RuinFind find in record.finds) find.count = find.taken;
                WriteChronicleSafely(comp, ruin, record);
            }
            record.State = RuinExpeditionState.Known;
            record.caravanId = -1;
        }

        private static void StopOutbound(RuinExpedition record)
        {
            if (record == null || record.State != RuinExpeditionState.Outbound || Find.WorldObjects == null) return;
            Caravan caravan = LivingWorldComponent.WorldObjectById(record.caravanId) as Caravan;
            if (caravan?.pather == null || !caravan.pather.Moving
                || caravan.pather.ArrivalAction is not RuinCaravanArrivalAction action || action.RuinId != record.ruinId) return;
            caravan.pather.StopDead();
        }

        internal static void RemoveRuin(LivingWorldComponent comp, DestroyedSettlement ruin)
        {
            if (comp?.lw_ruinExpeditions == null || ruin == null) return;
            foreach (RuinExpedition record in comp.lw_ruinExpeditions)
                if (record != null && record.ruinId == ruin.ID)
                {
                    StopOutbound(record);
                    RuinMapGeneration.ForgetFinds(record);
                }
            comp.lw_ruinExpeditions.RemoveAll(r => r != null && r.ruinId == ruin.ID);
            comp.ruinInspection = null;
        }

        internal static void DailyStep(LivingWorldComponent comp)
        {
            if (comp?.lw_ruinExpeditions == null || comp.preparedForRemoval || SimClock.InHistory) return;
            for (int i = comp.lw_ruinExpeditions.Count - 1; i >= 0; i--)
            {
                RuinExpedition record = comp.lw_ruinExpeditions[i];
                if (record == null)
                {
                    comp.lw_ruinExpeditions.RemoveAt(i);
                    continue;
                }
                DestroyedSettlement ruin = LivingWorldComponent.WorldObjectById(record.ruinId) as DestroyedSettlement;
                if (ruin == null)
                {
                    StopOutbound(record);
                    RuinMapGeneration.ForgetFinds(record);
                    comp.lw_ruinExpeditions.RemoveAt(i);
                    comp.ruinInspection = null;
                    continue;
                }
                // Only a journey needs a destination check. A neighbouring settlement
                // cannot invalidate an open map or a departure awaiting its closure.
                if (record.State != RuinExpeditionState.Outbound)
                {
                    if ((record.State == RuinExpeditionState.Exploring || record.caravanId >= 0) && !ruin.HasMap)
                        MapRemoved(comp, ruin);
                    continue;
                }
                if (!CanUseRuin(comp, ruin, out _))
                {
                    StopOutbound(record);
                    record.State = RuinExpeditionState.Known;
                    record.caravanId = -1;
                    continue;
                }
                Caravan caravan = LivingWorldComponent.WorldObjectById(record.caravanId) as Caravan;
                if (caravan == null || caravan.Destroyed || caravan.pather == null || !caravan.pather.Moving
                    || caravan.pather.ArrivalAction is not RuinCaravanArrivalAction action || action.RuinId != record.ruinId
                    || caravan.pather.Destination != ruin.Tile)
                {
                    record.State = RuinExpeditionState.Known;
                    record.caravanId = -1;
                }
            }
        }

        internal static void ReconcileLoadedWorld(LivingWorldComponent comp)
        {
            if (comp == null || Find.WorldObjects == null) return;
            var bound = new HashSet<int>();
            comp.lw_ruinExpeditions?.RemoveAll(r => r == null || r.ruinId < 0);
            if (comp.lw_ruinExpeditions != null)
                foreach (RuinExpedition record in comp.lw_ruinExpeditions)
                {
                    record.finds?.RemoveAll(f => f == null || f.count <= 0 || f.thingDefName.NullOrEmpty());
                    if (record.findsSpawned && !record.chronicleWritten) RuinMapGeneration.TrackFinds(record);
                    // A missing saved ID is not permission to borrow an older town's history.
                    bound.Add(record.ruinId);
                    if (record.legendId < 0 && LivingWorldComponent.WorldObjectById(record.ruinId) is DestroyedSettlement site
                        && FindLegend(comp, site, -1) is LegendRecord match) record.legendId = match.id;
                }
            foreach (DestroyedSettlement ruin in Find.WorldObjects.DestroyedSettlements)
                if (!bound.Contains(ruin.ID) && FindLegend(comp, ruin, -1) is LegendRecord legend)
                    RecordRaze(comp, ruin, legend, null);
        }

        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp == null) return;
            if (Find.WorldObjects != null)
                foreach (WorldObject worldObject in Find.WorldObjects.AllWorldObjects)
                    if (worldObject is Caravan caravan)
                    {
                        if (VehiclesCompat.IsVehicleCaravan(caravan)) VehiclesCompat.StopRuinOrder(caravan);
                        if (caravan.pather?.ArrivalAction is RuinCaravanArrivalAction) caravan.pather.StopDead();
                    }
            // An ambush keeps a copy of the order on the map after the caravan is gone.
            var arrival = AccessTools.FieldRefAccess<RetainedCaravanData, CaravanArrivalAction>("arrivalAction");
            foreach (Map map in Find.Maps)
            {
                if (map.retainedCaravanData is not { } route || arrival(route) is not RuinCaravanArrivalAction) continue;
                arrival(route) = null;
                route.destinationTile = route.nextTile = PlanetTile.Invalid;
            }
            // Re-enabling this save must not restock a ruin or discard its original stock.
            if (comp.lw_ruinExpeditions == null) return;
            foreach (RuinExpedition record in comp.lw_ruinExpeditions)
            {
                if (record?.State == RuinExpeditionState.Outbound)
                {
                    record.State = RuinExpeditionState.Known;
                    record.caravanId = -1;
                }
                if (record is { findsSpawned: true, chronicleWritten: false }) RuinMapGeneration.TrackFinds(record);
            }
        }

        internal static RuinExpedition FindRecord(LivingWorldComponent comp, int ruinId)
        {
            if (comp?.lw_ruinExpeditions == null || ruinId < 0) return null;
            foreach (RuinExpedition record in comp.lw_ruinExpeditions)
                if (record != null && record.ruinId == ruinId) return record;
            return null;
        }

        internal static LegendRecord FindLegend(LivingWorldComponent comp, DestroyedSettlement ruin, int legendId)
        {
            // Legends store surface tile numbers only. A matching number on another layer has no claim on the town.
            if (comp?.legends == null || ruin == null || Territory.LayerOf(ruin.Tile)?.IsRootSurface != true) return null;
            if (legendId >= 0)
            {
                foreach (LegendRecord legend in comp.legends)
                    if (legend != null && legend.id == legendId && legend.kind == LegendKind.Ruin && legend.tile == ruin.Tile.tileId) return legend;
                return null;
            }
            for (int i = comp.legends.Count - 1; i >= 0; i--)
            {
                LegendRecord legend = comp.legends[i];
                if (legend == null || legend.kind != LegendKind.Ruin || legend.tile != ruin.Tile.tileId) continue;
                if (legend.factionA != ruin.Faction?.loadID) return null;
                // An older save can have lost the latest legend but kept the deed of the fall.
                ChronicleEntry fall = comp.chronicle?.entries.FindLast(e => e.defName is ("LW_SettlementRazed" or "LW_PlayerDestroyedSettlement" or "LW_TownSilent")
                    && Territory.LayerOf(e.tile) != null && e.tile == ruin.Tile);
                if (fall != null)
                {
                    long day = (legend.year - 5500L) * GenDate.DaysPerYear + legend.day;
                    long fell = (long)Math.Floor((double)fall.ticksAbs / GenDate.TicksPerDay);
                    if (fell > day || fell == day && !fall.placeName.NullOrEmpty() && fall.placeName != legend.place) return null;
                }
                return legend;
            }
            return null;
        }

        internal readonly record struct SiteKey(DestroyedSettlement Site, int Id, PlanetTile Tile, Faction Owner,
            List<RuinExpedition> Records, int RecordsCount, List<LegendRecord> Legends, int LegendCount, int NextLegend,
            ChronicleLog Log, int Revision, int Entries);

        internal sealed record Inspection(SiteKey Key, RuinExpedition Record, int Binding, LegendRecord Legend);

        /// <summary>The town's name a legend kept for this ruin, else null; a read, no random.</summary>
        internal static string KnownPlace(LivingWorldComponent comp, DestroyedSettlement ruin)
        {
            if (comp == null || ruin == null) return null;
            Inspection cached = comp.ruinInspection;
            ChronicleLog log = comp.chronicle;
            var key = new SiteKey(ruin, ruin.ID, ruin.Tile, ruin.Faction, comp.lw_ruinExpeditions, comp.lw_ruinExpeditions?.Count ?? 0,
                comp.legends, comp.legends?.Count ?? 0, comp.nextLegendId, log, log?.Revision ?? 0, log?.Count ?? 0);
            if (cached == null || cached.Key != key || cached.Binding != (cached.Record?.legendId ?? -1))
            {
                RuinExpedition record = FindRecord(comp, ruin.ID);
                int binding = record?.legendId ?? -1;
                comp.ruinInspection = cached = new Inspection(key, record, binding, FindLegend(comp, ruin, binding));
            }
            return cached.Legend?.place.NullOrEmpty() == false ? cached.Legend.place : null;
        }
    }

    /// <summary>The world map calls a ruin only "destroyed settlement"; when a legend knows the town's name, the inspect pane says so.</summary>
    [HarmonyPatch(typeof(WorldObject), nameof(WorldObject.GetInspectString))]
    public static class Patch_WorldObject_GetInspectString_RuinName
    {
        public static void Postfix(WorldObject __instance, ref string __result)
        {
            if (__instance is not DestroyedSettlement ruin) return;
            string place = RuinExpeditions.KnownPlace(LivingWorldComponent.Instance, ruin);
            if (place.NullOrEmpty()) return;
            string line = "LW_Ruin_Inspect".Translate(place.Named("NAME")).Resolve();
            __result = __result.NullOrEmpty() ? line : line + "\n" + __result;
        }
    }
}
