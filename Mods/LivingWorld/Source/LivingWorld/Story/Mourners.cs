using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>A mourning visit stage; records begin at death and parties only after burial.</summary>
    public enum MourningState : byte { AwaitingBurial, Outbound, AtGrave, Done }

    /// <summary>
    /// The durable identity of a mourning visit. Only the death, burial and road-party identity is saved here;
    /// the colony-map visit belongs to the game's own <see cref="LordJob_VisitColony"/>.
    /// </summary>
    public sealed class MourningRecord : IExposable
    {
        public int id = -1, pawnId = -1, factionId = -1, homeId = -1, diedTick = -1;
        public int bodyId = -1, graveId = -1, partyId = -1;
        /// <summary>Ticks spent by the grave so far; -1 before they step onto the map.</summary>
        public int visitStartedTick = -1;
        /// <summary>Who came to the grave, for the log when the group is gone.</summary>
        [Unsaved] internal List<Pawn> people;
        public Pawn pawn;
        public string name, townName;
        public IntVec3 graveCell = IntVec3.Invalid;
        public MourningState state;
        public bool effectsDone;

        public void ExposeData()
        {
            // Every key is additive and prefixed: an old save has no mourning records at all.
            if (Scribe.mode == LoadSaveMode.Saving && pawn?.Discarded == true)
            {
                Pawn discarded = null;
                Scribe_References.Look(ref discarded, "lw_pawn", saveDestroyedThings: true);
            }
            else Scribe_References.Look(ref pawn, "lw_pawn", saveDestroyedThings: true);
            Scribe_Values.Look(ref id, "lw_id", -1);
            Scribe_Values.Look(ref pawnId, "lw_pawnId", -1);
            Scribe_Values.Look(ref factionId, "lw_factionId", -1);
            Scribe_Values.Look(ref homeId, "lw_homeId", -1);
            Scribe_Values.Look(ref diedTick, "lw_diedTick", -1);
            Scribe_Values.Look(ref bodyId, "lw_bodyId", -1);
            Scribe_Values.Look(ref graveId, "lw_graveId", -1);
            Scribe_Values.Look(ref partyId, "lw_partyId", -1);
            Scribe_Values.Look(ref visitStartedTick, "lw_visitStartedTick", -1);
            Scribe_Values.Look(ref name, "lw_name");
            Scribe_Values.Look(ref townName, "lw_townName");
            Scribe_Values.Look(ref graveCell, "lw_graveCell", IntVec3.Invalid);
            Scribe_Values.Look(ref state, "lw_state", MourningState.AwaitingBurial);
            Scribe_Values.Look(ref effectsDone, "lw_effectsDone", false);
        }
    }

    /// <summary>
    /// Two people of the dead colonist's home town walk to the grave, stay near it for two hours and leave jade.
    /// The road leg is a funeral party; on the colony's map they are ordinary visitors (<see cref="LordJob_VisitColony"/>)
    /// with an empty gift list, and no visiting group of their town (<see cref="Making"/>): only the road party goes home.
    /// Nothing is told before they step onto the map, and nothing at all if they never do.
    /// </summary>
    internal static class Mourners
    {
        private const int MaxRecords = 80, CheckTicks = 250;
        private const int VisitTicks = 2 * GenDate.TicksPerHour, StayTicks = 3 * GenDate.TicksPerHour;
        private const int LateTicks = 15 * GenDate.TicksPerDay;
        private const float MaxTiles = 40f, StandRadius = 3.5f, WanderRadius = 3f, NearGrave = 6f;
        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static int Now => Find.TickManager.TicksGame;

        internal static int StatRecorded, StatLaunched, StatVisited;

        private static LordJob making;

        /// <summary>This group is being made for a visit to a grave right now: <see cref="Bridge"/> gives it no context.</summary>
        internal static bool Making(Lord lord) => making != null && lord.LordJob == making;

        /// <summary>Off with its settings: no death record, party or local visit is made.</summary>
        internal static bool Active => LivingWorldMod.Settings is { } s && s.worldParties && s.figures && s.warDead
            && Riders.EntryAllowed && !LivingWorldMod.PreparingForRemoval && !SimClock.InHistory && Comp?.CanAllocate == true;

        internal static void ResetStatics() => StatRecorded = StatLaunched = StatVisited = 0;

        private static void Log(string what, MourningRecord r)
        {
            if (Testing.AutoTest.Active) LWLog.Message($"[mourners] {what}: {r.name} of {r.townName}, {r.state}");
        }

        /// <summary>A party is ours only when its kind, courier state and both IDs agree with the record.</summary>
        internal static MourningRecord Record(WorldParty party)
        {
            if (party == null || Comp?.lw_mournings == null || party.recordId < 0
                || LWPartyDefOf.LW_KinCollection == null || party.kind != LWPartyDefOf.LW_KinCollection
                || party.courier != null) return null;
            foreach (MourningRecord r in Comp.lw_mournings)
                if (r != null && r.id == party.recordId && r.partyId == party.ID) return r;
            return null;
        }

        internal static bool Is(WorldParty party) => Record(party) != null;

        private static WorldParty PartyOf(MourningRecord r)
        {
            if (r.partyId < 0) return null;
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && p.ID == r.partyId && Record(p) == r) return p;
            return null;
        }

        // TurnBack on an already-returning party would disband it; only start the return leg once.
        private static void TurnHome(WorldParty party)
        {
            if (party == null || party.Destroyed) return;
            ArrivalHolds.Release(party);
            if (party.phase == PartyPhase.Outbound) party.TurnBack();
        }

        private static Faction FactionOf(MourningRecord r)
        {
            foreach (Faction candidate in Find.FactionManager.AllFactionsListForReading)
                if (candidate.loadID == r.factionId) return candidate;
            return null;
        }

        /// <summary>The dead colonist's living parent, if free to go; once the party has left, only one from the town it left.</summary>
        private static Figure KinFor(MourningRecord r)
        {
            Faction faction = FactionOf(r);
            if (Comp?.figures == null || faction == null) return null;
            foreach (Figure f in Comp.figures)
            {
                if (f?.role != FigureRole.Kin || f.kinOfId != r.pawnId || !f.Available || f.pawn.Downed || f.pawn.Faction != faction
                    || r.partyId >= 0 && f.homeId != r.homeId || Invitations.Reserves(f)) continue;
                if (LivingWorldComponent.WorldObjectById(f.homeId) is Settlement source && WorldParty.Owned(source, faction)) return f;
            }
            return null;
        }

        private static Settlement HomeOf(MourningRecord r) => LivingWorldComponent.WorldObjectById(r.homeId) as Settlement;

        // A parent may lead the visit from another town only if it too is within reach.
        private static Settlement VisitHome(MourningRecord r)
        {
            if (r.partyId < 0 && KinFor(r) is Figure kin && LivingWorldComponent.WorldObjectById(kin.homeId) is Settlement town
                && GraveAt(r)?.Map is Map map && town.Tile.Layer == map.Tile.Layer
                && Find.WorldGrid.ApproxDistanceInTiles(town.Tile, map.Tile) <= MaxTiles) return town;
            return HomeOf(r);
        }

        // A saved grave ID on a waiting record means the burial met the deadline.
        private static bool IsLate(MourningRecord r) => r.graveId < 0 && r.diedTick >= 0 && Now - r.diedTick > LateTicks;

        /// <summary>Why nobody can come (any more), as the key of the message for a visit already seen; null: they can.</summary>
        private static string HomeProblem(MourningRecord r)
        {
            if (r.pawn?.Discarded == true) return "LW_Mourner_GraveGone";
            if (r.pawn != null && !r.pawn.Dead) return "LW_Mourner_Resurrected";
            Faction faction = FactionOf(r), player = Faction.OfPlayer;
            if (faction == null || faction.IsPlayer || !WorldParty.Owned(VisitHome(r), faction)) return "LW_Mourner_HomeRazed";
            if (faction.def.permanentEnemy || faction.HostileTo(player) || player.HostileTo(faction)) return "LW_Mourner_Relations";
            return null;
        }

        private static bool UsableMap(Map map) => map != null && map.IsPlayerHome
            && map.Parent is { Spawned: true } parent && parent.Map == map && parent.Tile == map.Tile
            && Find.Maps.Contains(map) && Bridge.TravelTarget(map) == map;

        /// <summary>The recorded grave, only while it stands where it stood and still holds the recorded body.</summary>
        private static Building_Grave GraveAt(MourningRecord r)
        {
            if (r.bodyId < 0 || r.graveId < 0) return null;
            foreach (Map map in Find.Maps)
                foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Grave))
                    if (thing.thingIDNumber == r.graveId)
                        return thing is Building_Grave { Spawned: true } grave && grave.Position == r.graveCell && UsableMap(map)
                            && grave.Corpse is Corpse body && body.thingIDNumber == r.bodyId
                            && body.InnerPawn is { Discarded: false, Dead: true } dead && dead.thingIDNumber == r.pawnId ? grave : null;
            return null;
        }

        private static bool TrySetGrave(MourningRecord r, Building_Grave grave)
        {
            if (grave is not { Spawned: true } || grave.Corpse is not Corpse body || !UsableMap(grave.Map)) return false;
            r.pawn = body.InnerPawn;
            r.bodyId = body.thingIDNumber;
            r.graveId = grave.thingIDNumber;
            r.graveCell = grave.Position;
            return true;
        }

        /// <summary>A saved pending record may find its burial after a reload. It never invents a record for an old death.</summary>
        private static bool FindBuried(MourningRecord r)
        {
            foreach (Map map in Find.Maps)
                foreach (Thing thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Grave))
                    if (thing is Building_Grave grave && grave.Corpse?.InnerPawn?.thingIDNumber == r.pawnId) return TrySetGrave(r, grave);
            return false;
        }

        /// <summary>Capture the death only. Burial is a separate event, so an unburied body never sends anybody.</summary>
        internal static void Notify_Died(Pawn pawn)
        {
            if (!Active || pawn == null || pawn.health?.Dead != true || pawn.Discarded || pawn.IsSlave
                || pawn.Faction?.IsPlayer != true || pawn.RaceProps?.Humanlike != true) return;
            LivingWorldComponent comp = Comp;
            if (comp?.lw_mournings == null) return;
            PawnRoot root = Roots.Of(pawn);
            if (root == null || root.settlementId < 0 || root.factionId < 0) return;

            // A resurrection followed by another death starts a new visit; an older open visit is closed first.
            foreach (MourningRecord old in comp.lw_mournings)
                if (old.pawnId == pawn.thingIDNumber) Cancel(old, "LW_Mourner_Resurrected");
            string fullName = pawn.Name?.ToStringFull;
            if (fullName.NullOrEmpty()) fullName = pawn.LabelShort;
            comp.lw_mournings.Add(new MourningRecord
            {
                id = comp.NextId(), pawn = pawn, pawnId = pawn.thingIDNumber, name = fullName.NullOrEmpty() ? "?" : fullName,
                factionId = root.factionId, homeId = root.settlementId, townName = root.settlementName,
                diedTick = Now, state = MourningState.AwaitingBurial,
            });
            StatRecorded++;
            Trim(comp);
        }

        /// <summary>After a grave accepts a corpse: only now may the recorded death become a world party.</summary>
        internal static void Notify_Buried(Building_Grave grave, Corpse body)
        {
            try
            {
                if (!Active || grave == null || body?.InnerPawn is not Pawn pawn || grave.Corpse != body) return;
                MourningRecord r = Comp.lw_mournings?.LastOrDefault(x => x.pawnId == pawn.thingIDNumber && x.state == MourningState.AwaitingBurial);
                if (r == null) return;
                if (IsLate(r)) Cancel(r, "late");
                else if (TrySetGrave(r, grave)) Launch(r);
            }
            catch (Exception e) { LWLog.ErrorOnce("mourner burial: " + e, 0x4c574d02); }
        }

        /// <summary>Sends the party for a body in its grave. One visit at a time and a full map only delay it: the burial date has already qualified.</summary>
        private static void Launch(MourningRecord r)
        {
            Map map = GraveAt(r)?.Map;
            string problem = map == null ? "LW_Mourner_GraveGone" : HomeProblem(r);
            Settlement home = problem == null ? VisitHome(r) : null;
            if (home != null && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, map.Tile) > MaxTiles) problem = "far";
            if (problem != null)
            {
                Cancel(r, problem);
                return;
            }
            if (Comp.lw_mournings.Any(x => x.state is MourningState.Outbound or MourningState.AtGrave)
                || !PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_KinCollection)) return;
            try
            {
                // The callback runs before the party is added: a same-tile arrival must already see both IDs.
                WorldParty.Launch(LWPartyDefOf.LW_KinCollection, home.Faction, home, map.Parent, null, p =>
                {
                    p.recordId = r.id;
                    r.partyId = p.ID;
                    r.homeId = home.ID;
                    r.townName = home.Label;
                    r.state = MourningState.Outbound;
                });
                StatLaunched++;
                Log("launched", r);
            }
            catch (Exception e)
            {
                LWLog.Warning("mourner launch: " + e);
                WorldParty made = PartyOf(r);
                r.state = MourningState.Done;
                made?.Disband();
            }
        }

        /// <summary>Nobody walks into a fight: vanilla's rule for visitors sees only enemies of theirs that are no enemies of the colony.</summary>
        private static bool Fighting(Map map, Faction faction, out Faction blocker)
        {
            if (ArrivalHolds.Blocked(map, faction, out blocker)) return true;
            if (!GenHostility.AnyHostileActiveThreatTo(map, Faction.OfPlayer, out IAttackTarget threat)
                && !GenHostility.AnyHostileActiveThreatTo(map, faction, out threat)) return false;
            blocker = threat.Thing.Faction;
            return true;
        }

        /// <summary>At the door they wait for a day at most and look once an hour; no letter, for a visit that may never happen.</summary>
        private static ArrivalGate DoorGate(WorldParty party, Map map)
        {
            if (party.holdState == ArrivalHold.SendHome) return ArrivalGate.SentHome;
            bool waiting = party.holdState == ArrivalHold.Waiting;
            if (!Fighting(map, party.Faction, out Faction blocker)) return ArrivalGate.Enter;
            if (waiting && Now >= party.holdUntilTick) return ArrivalGate.GaveUp;
            if (!waiting) party.holdUntilTick = Now + ArrivalHolds.WaitTicks;
            party.holdState = ArrivalHold.Waiting;
            party.holdCheckTick = Now + ArrivalHolds.CheckTicks;
            party.holdBlockerId = blocker?.loadID ?? -1;
            party.holdBlockerName = blocker?.Name;
            return ArrivalGate.Wait;
        }

        /// <summary>The ordinary party ticker does the walking; a party whose visit ended elsewhere turns round here.</summary>
        internal static bool BeforeMove(WorldParty party)
        {
            MourningRecord r = Record(party);
            if (r == null) return true;
            if (party.phase == PartyPhase.Returning)
            {
                if (r.state == MourningState.Outbound) r.state = MourningState.Done;
                return true;
            }
            if (r.state == MourningState.Outbound) return true;
            TurnHome(party);
            return false;
        }

        /// <summary>Always false: the party itself is never done here, it waits or goes home.</summary>
        internal static bool ArrivedAtDestination(WorldParty party)
        {
            // A waiting party asks on every tick; the graves and the enemies are looked at once an hour.
            if (party.holdState == ArrivalHold.Waiting && Now < party.holdCheckTick && Now < party.holdUntilTick) return false;
            MourningRecord r = Record(party);
            Building_Grave grave = GraveAt(r);
            string problem = !Active ? "off" : grave == null || grave.Map.Tile != party.Tile ? "LW_Mourner_GraveGone" : HomeProblem(r);
            if (problem == null)
            {
                ArrivalGate gate = DoorGate(party, grave.Map);
                if (gate == ArrivalGate.Wait) return false;
                if (gate != ArrivalGate.Enter) problem = "a fight at the door";
                else if (!BeginLocal(r, party, grave)) problem = "no way in";
            }
            if (problem != null) Cancel(r, problem);
            return false;
        }

        internal static void DestinationLost(WorldParty party) => Cancel(Record(party), "destination lost");

        /// <summary>Where they gather: the nearest free cell that can be walked to, inside the grave's own room before any other.</summary>
        private static IntVec3 StandNear(Building_Grave grave)
        {
            Map map = grave.Map;
            Room room = grave.GetRoom();
            CellRect own = grave.OccupiedRect();
            TraverseParms walk = TraverseParms.For(TraverseMode.PassDoors, Danger.Some);
            foreach (IntVec3 c in GenRadial.RadialCellsAround(grave.Position, StandRadius, useCenter: false)
                .Where(c => c.InBounds(map) && !own.Contains(c) && c.Standable(map) && !c.Fogged(map))
                .OrderBy(c => c.GetRoom(map) == room ? 0 : 1).ThenBy(c => c.DistanceToSquared(grave.Position)))
                if (map.reachability.CanReachMapEdge(c, walk)) return c;
            return IntVec3.Invalid;
        }

        /// <summary>Our visitors: the newest visiting group of the town's people that gathers by the grave with an empty gift list (vanilla's own has none).</summary>
        internal static Lord LordOf(MourningRecord r, Map map)
        {
            Lord found = null;
            foreach (Lord lord in map.lordManager.lords)
                if (lord.faction?.loadID == r.factionId && lord.LordJob is LordJob_VisitColony { gifts: { Count: 0 } }
                    && lord.Graph?.StartingToil is { } start && start.FlagLoc.InHorDistOf(r.graveCell, StandRadius)
                    && (found == null || lord.loadID > found.loadID)) found = lord;
            return found;
        }

        private static bool BeginLocal(MourningRecord r, WorldParty party, Building_Grave grave)
        {
            Map map = grave.Map;
            Faction faction = party.Faction;
            IntVec3 stand = StandNear(grave);
            PawnKindDef kind = Couriers.MemberKind(faction.def);
            if (!stand.IsValid || kind == null || !RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 cell, map, 0f, false, x => Couriers.Edge(map, x)
                && map.reachability.CanReach(x, stand, PathEndMode.OnCell, TraverseMode.PassDoors, Danger.Some))) return false;
            var people = new List<Pawn>(3);
            Figure kin = null;
            bool entered = false;
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction,
                        forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                    people.Add(pawn);
                    GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(cell, map, 3), map);
                }
                Lord lord;
                making = new LordJob_VisitColony(faction, stand, StayTicks) { gifts = new List<Thing>() };
                try { lord = LordMaker.MakeNewLord(faction, making, map, people); }
                finally { making = null; }
                // Vanilla visitors stroll up to eight cells away; these stay by the grave.
                foreach (LordToil toil in lord.Graph.lordToils)
                    if (toil.data is LordToilData_DefendPoint here && here.defendPoint == stand) here.wanderRadius = WanderRadius;
                kin = KinFor(r);
                if (kin != null)
                {
                    people.Add(kin.pawn);
                    if (Figures.Swap(lord, people[0], kin.pawn, asTrader: false)) people.RemoveAt(0);
                    else
                    {
                        people.Remove(kin.pawn);
                        kin = null;
                    }
                }
                if (people.Any(p => !p.CanReach(stand, PathEndMode.OnCell, Danger.Some))) return false;
                foreach (Pawn p in people)
                {
                    // They ate and slept on the road; tired visitors would sleep through the visit.
                    if (p.needs?.food is { } food) food.CurLevel = food.MaxLevel;
                    if (p.needs?.rest is { } rest) rest.CurLevel = rest.MaxLevel;
                }
                r.state = MourningState.AtGrave;
                r.visitStartedTick = 0;
                entered = true;
            }
            catch (Exception e) { LWLog.Warning("mourner local visit: " + e); }
            finally
            {
                if (!entered) CleanupLocal(map, people);
            }
            if (!entered) return false;
            TurnHome(party);
            Log("arrived", r);
            try { SendArrivalLetter(r, kin?.pawn, grave, faction); }
            catch (Exception e) { LWLog.Warning("mourner arrival letter: " + e); }
            return true;
        }

        private static void CleanupLocal(Map map, List<Pawn> people)
        {
            try
            {
                if (people.Select(p => p.GetLord()).FirstOrDefault(l => l != null) is Lord lord) map.lordManager.RemoveLord(lord);
            }
            catch (Exception e) { LWLog.Warning("mourner local cleanup: " + e); }
            foreach (Pawn pawn in people)
                try
                {
                    if (pawn.Destroyed) continue;
                    if (pawn.Spawned) pawn.DeSpawn();
                    if (!Find.WorldPawns.Contains(pawn)) Find.WorldPawns.PassToWorld(pawn);
                }
                catch (Exception e) { LWLog.Warning("mourner local cleanup: " + e); }
        }

        private static void SendArrivalLetter(MourningRecord r, Pawn parent, Building_Grave grave, Faction faction)
        {
            string home = HomeOf(r)?.Label ?? r.townName ?? "?";
            TaggedString text = parent != null
                ? "LW_Mourner_ArrivalKinText".Translate(grave.Corpse.InnerPawn.Named("CHILD"), parent.Named("PARENT"), home.Named("HOME"))
                : "LW_Mourner_ArrivalText".Translate(r.name.Named("NAME"), home.Named("HOME"));
            Find.LetterStack.ReceiveLetter("LW_Mourner_ArrivalLabel".Translate(r.name.Named("NAME")), text, LetterDefOf.PositiveEvent,
                new LookTargets(grave), faction);
        }

        private static bool Leaving(Lord lord) => lord.CurLordToil is LordToil_ExitMap or LordToil_PanicFlee
            || lord.LordJob is LordJob_VisitColony { exitSubgraph: { } exit } && exit.lordToils.Contains(lord.CurLordToil);

        // One of the two is enough: a wound or the loss of the other does not end the visit, vanilla decides when they must go.
        private static bool Able(Pawn p) => p is { Spawned: true, Dead: false, Downed: false, IsPrisoner: false };

        /// <summary>For the log: what became of a mourner.</summary>
        private static string State(Pawn p) => $"{p.LabelShort} dead {p.Dead}, downed {p.Downed}, on the map {p.Spawned}, of {p.Faction?.Name ?? "nobody"}, mind {p.MentalStateDef?.defName ?? "calm"}, "
            + $"job {p.CurJobDef?.defName ?? "none"}, {(p.Spawned ? p.AmbientTemperature.ToString("0") : "-")} C, " + string.Join(", ", p.health.hediffSet.hediffs.Select(h => h.sourceLabel.NullOrEmpty() ? h.def.defName : h.def.defName + " by " + h.sourceLabel).Distinct());

        private static void VisitTick(MourningRecord r)
        {
            string problem = HomeProblem(r);
            Building_Grave grave = GraveAt(r);
            if (problem == null && grave == null) problem = "LW_Mourner_GraveGone";
            Lord lord = grave == null ? null : LordOf(r, grave.Map);
            if (problem == null && (lord == null || Leaving(lord) || !lord.ownedPawns.Any(Able)))
            {
                problem = "LW_Mourner_TurnedBack";
                LWLog.Message($"[mourners] turned back after {r.visitStartedTick} ticks at the grave, group {lord?.CurLordToil?.GetType().Name ?? "gone"}: "
                    + string.Join("; ", (r.people ?? lord?.ownedPawns ?? new List<Pawn>()).Select(State))
                    + (grave == null ? "" : ". Near the grave: " + string.Join("; ", grave.Map.mapPawns.AllPawnsSpawned.Where(p => p.Position.InHorDistOf(grave.Position, 20f))
                        .Select(p => $"{p.LabelShort} ({p.kindDef.defName}, {p.Faction?.Name ?? "wild"}, {p.MentalStateDef?.defName ?? p.CurJobDef?.defName})"))));
            }
            if (problem != null)
            {
                if (problem == "LW_Mourner_TurnedBack" && r.visitStartedTick >= VisitTicks) problem = "LW_Mourner_NoRoom";
                Cancel(r, problem);
                return;
            }
            r.people = lord.ownedPawns.Union(r.people ?? new List<Pawn>()).ToList();
            if (!lord.ownedPawns.Any(p => Able(p) && p.Awake() && !p.InMentalState && p.Position.InHorDistOf(grave.Position, NearGrave))) return;
            r.visitStartedTick = Math.Max(0, r.visitStartedTick) + CheckTicks;
            if (r.visitStartedTick >= VisitTicks) CompleteVisit(r, grave);
        }

        internal static void CompleteVisit(MourningRecord r, Building_Grave grave)
        {
            // A full cemetery can clear before they leave. Retry on the next visit tick.
            if (r.effectsDone || !PlaceGift(grave)) return;
            r.effectsDone = true;
            r.state = MourningState.Done;
            StatVisited++;
            ApplyEffects(r);
            Log("completed", r);
        }

        private static bool PlaceGift(Building_Grave grave)
        {
            Map map = grave.Map;
            Thing jade = ThingMaker.MakeThing(ThingDefOf.Jade);
            jade.stackCount = Mathf.Clamp(Mathf.RoundToInt(100f / Math.Max(1f, jade.def.BaseMarketValue)), 1, jade.def.stackLimit);
            CellRect own = grave.OccupiedRect();
            return GenPlace.TryPlaceThing(jade, grave.Position, map, ThingPlaceMode.Near,
                extraValidator: c => !own.Contains(c) && c.Standable(map) && c.GetFirstItem(map) == null);
        }

        private static void ApplyEffects(MourningRecord r)
        {
            Settlement home = HomeOf(r);
            Faction faction = FactionOf(r), player = Faction.OfPlayer;
            if (faction.HasGoodwill) faction.TryAffectGoodwillWith(player, 10, canSendMessage: false, canSendHostilityLetter: false);
            if (home?.GetComponent<CompSettlementLife>() is { initialized: true } life) life.fame = Mathf.Clamp(life.fame + 0.2f, -1f, 1f);
            ChronicleEventDef def = LWChronicleDefOf.LW_MournerVisited;
            if (Comp.chronicle == null || def == null) return;
            string text = def.text.Formatted(r.name.Named("NAME"), (home?.Label ?? r.townName ?? "?").Named("TOWN")).Resolve();
            Comp.chronicle.RecordIfAvailable(def, text, faction, player, home, silent: true);
        }

        /// <summary>Ends an open visit without a gift. Only people already seen on the map leave a message, and for them the reason is its key.</summary>
        private static void Cancel(MourningRecord r, string reason)
        {
            if (r == null || r.state == MourningState.Done) return;
            bool seen = r.state == MourningState.AtGrave;
            r.state = MourningState.Done;
            Log("ended, " + reason, r);
            TurnHome(PartyOf(r));
            if (!seen) return;
            Settlement home = HomeOf(r);
            string text = reason.Translate(r.name.Named("NAME"), (home?.Label ?? r.townName ?? "?").Named("TOWN")).Resolve();
            LookTargets target = GraveAt(r) is Building_Grave grave ? new LookTargets(grave) : home != null ? new LookTargets(home) : null;
            if (target != null) MessageLines.Send(text, target, MessageTypeDefOf.NeutralEvent);
            else MessageLines.Send(text, MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>Read-only grave inspection: only a completed visit leaves a line, and only while that body lies there.</summary>
        internal static string GraveLine(Building_Grave grave)
        {
            if (grave?.Corpse is not Corpse body || Comp?.lw_mournings == null) return null;
            foreach (MourningRecord r in Comp.lw_mournings)
                if (r.effectsDone && r.graveId == grave.thingIDNumber && r.bodyId == body.thingIDNumber)
                    return "LW_Mourner_GraveLine".Translate(r.name.Named("NAME"), (HomeOf(r)?.Label ?? r.townName ?? "?").Named("TOWN")).Resolve();
            return null;
        }

        internal static void Tick(LivingWorldComponent comp)
        {
            if (Now % CheckTicks == 0) Step(comp);
        }

        /// <summary>The check of every 250 ticks: burials found late, visits waiting their turn, the road and the stay at the grave.</summary>
        internal static void Step(LivingWorldComponent comp)
        {
            if (comp?.lw_mournings == null || comp.lw_mournings.Count == 0 || SimClock.InHistory) return;
            if (!Active)
            {
                Notify_SettingChanged(comp);
                return;
            }
            foreach (MourningRecord r in comp.lw_mournings.ToArray())
                try
                {
                    switch (r.state)
                    {
                        case MourningState.AwaitingBurial:
                            if (IsLate(r)) Cancel(r, "late");
                            else if (r.graveId >= 0 || FindBuried(r)) Launch(r);
                            break;
                        case MourningState.Outbound:
                            string problem = PartyOf(r) == null ? "party lost" : GraveAt(r) == null ? "LW_Mourner_GraveGone" : HomeProblem(r);
                            if (problem != null) Cancel(r, problem);
                            break;
                        case MourningState.AtGrave:
                            VisitTick(r);
                            break;
                    }
                }
                catch (Exception e) { LWLog.ErrorOnce("mourner tick: " + e, 0x4c574d03); }
        }

        // The oldest finished visits go first; the others keep the line on their graves.
        private static void Trim(LivingWorldComponent comp)
        {
            while (comp.lw_mournings.Count > MaxRecords && comp.lw_mournings.Find(x => x.state == MourningState.Done) is { } old)
                comp.lw_mournings.Remove(old);
        }

        /// <summary>Removal clears only our records and road parties; a vanilla lord may finish its own visit.</summary>
        internal static bool PrepareForRemoval(LivingWorldComponent comp)
        {
            if (comp?.lw_mournings == null) return true;
            foreach (MourningRecord r in comp.lw_mournings)
            {
                WorldParty party = PartyOf(r);
                r.state = MourningState.Done;
                try { party?.Disband(); }
                catch (Exception e)
                {
                    LWLog.Warning("mourner removal: " + e);
                    return false;
                }
            }
            comp.lw_mournings.Clear();
            return true;
        }

        /// <summary>The road party is gone. People already at the grave stay: their party is often home before they leave.</summary>
        internal static void Notify_PartyRemoved(WorldParty party)
        {
            if (Record(party) is { state: MourningState.Outbound } r) r.state = MourningState.Done;
        }

        internal static void Notify_SettingChanged(LivingWorldComponent comp)
        {
            if (comp?.lw_mournings == null || SimClock.InHistory || Active) return;
            foreach (MourningRecord r in comp.lw_mournings) Cancel(r, "LW_Mourner_Off");
        }
    }

    [HarmonyPatch(typeof(Building_Grave), nameof(Building_Grave.TryAcceptThing))]
    internal static class Patch_Grave_TryAccept_Mourners
    {
        private static void Postfix(Building_Grave __instance, Thing thing, bool __result)
        {
            if (__result && thing is Corpse body) Mourners.Notify_Buried(__instance, body);
        }
    }

    [HarmonyPatch(typeof(Building_Grave), nameof(Building_Grave.Notify_HauledTo))]
    internal static class Patch_Grave_Hauled_Mourners
    {
        private static void Postfix(Building_Grave __instance, Thing thing)
        {
            if (thing is Corpse body) Mourners.Notify_Buried(__instance, body);
        }
    }

    [HarmonyPatch(typeof(Building_Grave), nameof(Building_Grave.GetInspectString))]
    internal static class Patch_Grave_Inspect_Mourners
    {
        private static void Postfix(Building_Grave __instance, ref string __result)
        {
            try
            {
                if (Mourners.GraveLine(__instance) is string line)
                    __result = __result.NullOrEmpty() ? line : __result + "\n" + line;
            }
            catch (Exception e) { LWLog.ErrorOnce("mourner grave inspection: " + e, 0x4c574d04); }
        }
    }
}
