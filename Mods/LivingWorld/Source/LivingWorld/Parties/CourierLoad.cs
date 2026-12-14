using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    internal enum ReturnMode : byte { Personal, Kin, Courier }
    internal enum TripStage : byte { None, Approaching, Collecting, Gathering, Delivering, BringingBack, Homeward, Stopping }
    internal enum CleanupAction : byte { None, ReleaseLocal, Unload, DisposeLost, RetryDelivery, HandOverUncredited, Retire }

    // One world object owns the booking, even while parked, after the request expires and on the merchant's empty return.
    internal sealed class CourierLoad : IExposable, IThingHolder
    {
        public IThingHolder ParentHolder { get; }
        internal ThingOwner<Thing> contents;
        internal bool Kin => mode == ReturnMode.Kin;
        internal bool Local => stage is TripStage.Approaching or TripStage.Collecting or TripStage.Gathering;
        internal bool OnRoad => stage is TripStage.Delivering or TripStage.BringingBack;
        internal bool Departed => OnRoad || stage == TripStage.Stopping && cleanup is CleanupAction.Unload or CleanupAction.RetryDelivery or CleanupAction.HandOverUncredited or CleanupAction.DisposeLost;

        public CourierLoad(WorldParty parent)
        {
            ParentHolder = parent;
            contents = new ThingOwner<Thing>(this, oneStackOnly: true);
        }

        public ThingOwner GetDirectlyHeldThings() => contents;
        public void GetChildHolders(List<IThingHolder> outChildren) => ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, contents);

        internal ReturnMode mode;
        internal TripStage stage;
        internal CleanupAction cleanup;
        internal int corpseId = -1, pawnId = -1, diedTick = -1, deadlineTick = -1, requesterId = -1, originalHomeId = -1;
        internal int townId = -1, carrierFactionId = -1, mapParentId = -1, mapId = -1, lordId = -1, traderId = -1;
        internal int collectorId = -1, companionId = -1, jobId = -1, companionJobId = -1, bookedTick = -1, visitUntil = -1;
        internal int silverAtRefusal = -1;
        internal bool returningBody;
        internal int fee, edges, travelTicks, approachTicks;
        internal float massKg, exitedFreeKg;
        internal string name, townName, requesterName, traderName, carrierName, mapName;
        internal string reasonKey, kindName;
        internal bool dismissed, lordEnded, requesterHostileAtDeparture, debitAttempted, paid, creditClosed;
        internal bool resultSent, profitSettled;
        internal PlanetTile homeTile = PlanetTile.Invalid;
        internal IntVec3 pickupCell = IntVec3.Invalid, exitCell = IntVec3.Invalid, companionCell = IntVec3.Invalid;
        [Unsaved] internal readonly Couriers.Display display = new();
        [Unsaved] internal readonly Dictionary<int,Pawn> departing = new();
        internal List<int> roster = new(), exited = new(), failedTownIds = new();

        public void ExposeData()
        {
            Scribe_Values.Look(ref mode, "mode");
            Scribe_Values.Look(ref stage, "stage");
            Scribe_Values.Look(ref cleanup, "cleanup");
            Scribe_Values.Look(ref corpseId, "corpseId", -1);
            Scribe_Values.Look(ref pawnId, "pawnId", -1);
            Scribe_Values.Look(ref diedTick, "diedTick", -1);
            Scribe_Values.Look(ref deadlineTick, "deadlineTick", -1);
            Scribe_Values.Look(ref requesterId, "requesterId", -1);
            Scribe_Values.Look(ref originalHomeId, "originalHomeId", -1);
            Scribe_Values.Look(ref townId, "townId", -1);
            Scribe_Values.Look(ref carrierFactionId, "carrierFactionId", -1);
            Scribe_Values.Look(ref mapParentId, "mapParentId", -1);
            Scribe_Values.Look(ref mapId, "mapId", -1);
            Scribe_Values.Look(ref lordId, "lordId", -1);
            Scribe_Values.Look(ref traderId, "traderId", -1);
            Scribe_Values.Look(ref collectorId, "collectorId", -1);
            Scribe_Values.Look(ref companionId, "companionId", -1);
            Scribe_Values.Look(ref jobId, "jobId", -1);
            Scribe_Values.Look(ref companionJobId, "companionJobId", -1);
            Scribe_Values.Look(ref bookedTick, "bookedTick", -1);
            Scribe_Values.Look(ref visitUntil, "visitUntil", -1);
            Scribe_Values.Look(ref fee, "fee");
            Scribe_Values.Look(ref silverAtRefusal, "silverAtRefusal", -1);
            Scribe_Values.Look(ref returningBody, "returningBody");
            Scribe_Values.Look(ref edges, "edges");
            Scribe_Values.Look(ref travelTicks, "travelTicks");
            Scribe_Values.Look(ref approachTicks, "approachTicks");
            Scribe_Values.Look(ref massKg, "massKg");
            Scribe_Values.Look(ref exitedFreeKg, "exitedFreeKg");
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref townName, "townName");
            Scribe_Values.Look(ref requesterName, "requesterName");
            Scribe_Values.Look(ref traderName, "traderName");
            Scribe_Values.Look(ref carrierName, "carrierName");
            Scribe_Values.Look(ref mapName, "mapName");
            Scribe_Values.Look(ref reasonKey, "reasonKey");
            Scribe_Values.Look(ref kindName, "kindName");
            Scribe_Values.Look(ref dismissed, "dismissed");
            Scribe_Values.Look(ref lordEnded, "lordEnded");
            Scribe_Values.Look(ref requesterHostileAtDeparture, "requesterHostileAtDeparture");
            Scribe_Values.Look(ref debitAttempted, "debitAttempted");
            Scribe_Values.Look(ref paid, "paid");
            Scribe_Values.Look(ref creditClosed, "creditClosed");
            Scribe_Values.Look(ref resultSent, "resultSent");
            Scribe_Values.Look(ref profitSettled, "profitSettled");
            Scribe_Values.Look(ref homeTile, "homeTile", PlanetTile.Invalid);
            Scribe_Values.Look(ref pickupCell, "pickupCell", IntVec3.Invalid);
            Scribe_Values.Look(ref exitCell, "exitCell", IntVec3.Invalid);
            Scribe_Values.Look(ref companionCell, "companionCell", IntVec3.Invalid);
            Scribe_Collections.Look(ref roster, "roster", LookMode.Value);
            Scribe_Collections.Look(ref exited, "exited", LookMode.Value);
            Scribe_Collections.Look(ref failedTownIds, "failedTownIds", LookMode.Value);
            Scribe_Deep.Look(ref contents, "contents", this);
        }
    }

    internal static partial class Couriers
    {
        private static readonly List<WorldParty> bound = new();
        private static readonly Dictionary<int,WorldParty> members = new();
        private static readonly HashSet<WorldParty> working = new();
        private static bool reconcile;
        private static int Now => Find.TickManager.TicksGame;
        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        internal static IEnumerable<WorldParty> Trips => bound;
        internal static void Reset()
        {
            ResetDisplay();
            bound.Clear();
            members.Clear();
            working.Clear();
            exits.Clear();
            closing.Clear();
            pending = null;
            consent = null;
            booking = false;
            reconcile = true;
        }

        internal static void Track(WorldParty p)
        {
            if (p.courier is not CourierLoad c) return;
            if (!bound.Contains(p)) bound.Add(p);
            // Vanilla may reuse an escort on a later visit. Only the collectors remain
            // reserved once the old group has finished its verified local departure.
            foreach (int id in c.roster)
                if (c.Local || c.cleanup == CleanupAction.ReleaseLocal || id == c.collectorId || id == c.companionId)
                    members[id] = p;
                else if (members.TryGetValue(id,out WorldParty owner) && owner == p)
                    members.Remove(id);
        }

        internal static void Untrack(WorldParty p)
        {
            if (p.courier == null || !bound.Remove(p)) return;
            foreach (int id in p.courier.roster)
                if (members.TryGetValue(id, out WorldParty owner) && owner == p) members.Remove(id);
        }

        private static WorldParty Member(Pawn pawn) => members.Count != 0 && pawn != null && members.TryGetValue(pawn.thingIDNumber, out var p) ? p : null;
        // While exits are split, even an ordinary escort must survive the next world
        // pawn collection pass. Track releases escorts as soon as the load departs.
        internal static bool Reserved(Pawn pawn) => Member(pawn)?.courier is CourierLoad c &&
            (c.Local || pawn.thingIDNumber == c.collectorId || pawn.thingIDNumber == c.companionId);

        internal static WorldParty For(int recordId)
        {
            foreach (WorldParty p in bound)
                if (p.recordId == recordId && p.courier.stage != TripStage.Homeward) return p;
            return null;
        }

        private static bool Live(WorldParty p) => p is { Destroyed: false, Spawned: true, courier: not null } &&
            bound.Contains(p) && LivingWorldComponent.WorldObjectById(p.ID) == p;

        private static Map Colony(CourierLoad c) =>
            LivingWorldComponent.WorldObjectById(c.mapParentId) is MapParent { Spawned: true, Map: { IsPlayerHome: true } m } parent
                && m.Parent == parent && m.uniqueID == c.mapId && !closing.Contains(m.uniqueID) && m.Tile == c.homeTile && Find.Maps.Contains(m) ? m : null;

        private static WarDeadRecord Record(WorldParty p)
        {
            CourierLoad c = p.courier;
            foreach (WarDeadRecord r in Comp.warDead)
                if (r.id == p.recordId && r.pawn?.thingIDNumber == c.pawnId && r.corpseId == c.corpseId && r.diedTick == c.diedTick
                    && r.homeId == c.originalHomeId && r.factionId == c.requesterId) return r;
            return null;
        }

        private static bool Exact(CourierLoad c, Corpse b) => b is { Destroyed: false, InnerPawn: { Dead: true, Discarded: false } pawn }
            && b.thingIDNumber == c.corpseId && pawn.thingIDNumber == c.pawnId && pawn.Corpse == b;
        private static bool Owned(ThingOwner holder, Corpse body) => holder != null && body != null && !body.Spawned && body.holdingOwner == holder && holder.IndexOf(body) >= 0;
        internal static Corpse Cargo(CourierLoad c) =>
            c.contents.Count == 1 && c.contents[0] is Corpse b && Exact(c,b) && Owned(c.contents,b) ? b : null;

        private static Pawn LocalPawn(Map map, int id)
        {
            if (map == null || id < 0) return null;
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
                if (pawn.thingIDNumber == id) return pawn;
            return null;
        }

        internal static Pawn Collector(CourierLoad c) => LocalPawn(Colony(c), c.collectorId);
        private static Lord LocalLord(CourierLoad c)
        {
            if (c.lordId < 0 || Colony(c) is not Map map) return null;
            foreach (Lord lord in map.lordManager.lords)
                if (lord.loadID == c.lordId) return lord;
            return null;
        }
    }
}
