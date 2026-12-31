using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse.AI.Group;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    public enum InviteState : byte { Pending, Dispatched }
    internal enum InviteWorker : byte { None, Core, Hospitality }
    internal enum InviteBlock : byte { None, Off, NotKin, Invited, OtherOpen, Quest, NotFree, Cooldown, NoChild, TownGone, Hostile, Cold, NoVisitors, Far, NoRoute, Parties, Unknown }
    internal enum InviteEnd : byte { Came, Expired, Withdrawn, Unavailable, TownLost, Failed, DidNotCome, Off, Unsupported, Removal }
    internal enum InviteFailure : byte { None, Quest, NotFree, NotHome, NoPlace, Group, Error }
    internal enum InviteSend : byte { Declined, Unbound, Committed }

    public sealed class Invitation : IExposable
    {
        public int figureId = -1, childId = -1, townId = -1, factionId = -1, mapParentId = -1, partyId = -1;
        public int createdTick, expiresTick, dispatchedTick = -1;
        public InviteState state;
        internal InviteWorker worker;
        internal IncidentWorker expectedWorker;
        public string parentName, childName, townName;

        public void ExposeData()
        {
            Scribe_Values.Look(ref figureId, "figure", -1);
            Scribe_Values.Look(ref childId, "child", -1);
            Scribe_Values.Look(ref townId, "town", -1);
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref mapParentId, "mapParent", -1);
            Scribe_Values.Look(ref partyId, "party", -1);
            Scribe_Values.Look(ref createdTick, "created");
            Scribe_Values.Look(ref expiresTick, "expires");
            Scribe_Values.Look(ref dispatchedTick, "dispatched", -1);
            Scribe_Values.Look(ref parentName, "parentName");
            Scribe_Values.Look(ref childName, "childName");
            Scribe_Values.Look(ref townName, "townName");
            string stateName = state.ToString(), workerName = worker.ToString();
            Scribe_Values.Look(ref stateName, "state", nameof(InviteState.Pending));
            Scribe_Values.Look(ref workerName, "worker", nameof(InviteWorker.None));
            if (Scribe.mode != LoadSaveMode.LoadingVars) return;
            state = stateName switch
            {
                nameof(InviteState.Pending) => InviteState.Pending,
                nameof(InviteState.Dispatched) => InviteState.Dispatched,
                _ => (InviteState)byte.MaxValue,
            };
            worker = workerName switch
            {
                nameof(InviteWorker.None) => InviteWorker.None,
                nameof(InviteWorker.Core) => InviteWorker.Core,
                nameof(InviteWorker.Hospitality) => InviteWorker.Hospitality,
                _ => (InviteWorker)byte.MaxValue,
            };
        }
    }

    internal static class Invitations
    {
        internal const int LapseDays = 15, CooldownDays = 20;
        internal static int StatInvited, StatDispatched, StatCame, StatEnded, StatUnbound;
        private static LivingWorldComponent awaitingMaps;
        private static Game mapsFinalized;
        private static readonly AccessTools.StructFieldRef<PlanetTile, int> LayerId =
            AccessTools.StructFieldRefAccess<PlanetTile, int>("layerId");

        internal static Invitation Current => LivingWorldComponent.Instance?.invitation;
        internal static bool Active => CurrentGame && LivingWorldMod.Settings.figures && LivingWorldMod.Settings.worldParties;
        private static bool CurrentGame => Verse.Current.ProgramState == ProgramState.Playing && !SimClock.InHistory
            && LivingWorldComponent.Instance is { preparedForRemoval: false };
        internal static bool Ready => awaitingMaps == null;
        internal static int Now => Find.TickManager.TicksGame;

        internal static void ResetStatics()
        {
            awaitingMaps = null;
            mapsFinalized = null;
            StatInvited = StatDispatched = StatCame = StatEnded = StatUnbound = 0;
            Bridge.ResetInvitationStatics();
        }

        internal static void Normalize(LivingWorldComponent comp)
        {
            comp.inviteCooldowns ??= new Dictionary<int, int>();
            foreach (int key in comp.inviteCooldowns.Where(e => e.Key < 0 || e.Value <= 0).Select(e => e.Key).ToArray())
                comp.inviteCooldowns.Remove(key);
            Invitation inv = comp.invitation;
            if (inv != null && (comp.preparedForRemoval || inv.figureId < 0 || inv.childId < 0 || inv.townId < 0
                || inv.factionId < 0 || inv.createdTick < 0 || (long)inv.expiresTick - inv.createdTick != LapseDays * GenDate.TicksPerDay
                || !ValidShape(inv)))
                comp.invitation = null;
            if (comp.preparedForRemoval) comp.inviteCooldowns.Clear();
            awaitingMaps = comp.invitation == null ? null : comp;
        }

        private static bool ValidShape(Invitation inv) => inv.state switch
        {
            InviteState.Pending => inv.partyId == -1 && inv.mapParentId == -1 && inv.worker == InviteWorker.None && inv.dispatchedTick == -1,
            InviteState.Dispatched => inv.partyId >= 0 && inv.mapParentId >= 0 && inv.worker is InviteWorker.Core or InviteWorker.Hospitality
                && inv.dispatchedTick >= inv.createdTick && inv.dispatchedTick < inv.expiresTick,
            _ => false,
        };

        internal static void Notify_MapsFinalized(Game game)
        {
            mapsFinalized = game;
            if (UnityData.IsInMainThread) ReconcileLoaded(game);
            else LongEventHandler.ExecuteWhenFinished(() => ReconcileLoaded(game));
        }

        internal static bool EnsureReady()
        {
            if (!Ready && mapsFinalized != null && UnityData.IsInMainThread) ReconcileLoaded(mapsFinalized);
            return Ready;
        }

        internal static void ReconcileLoaded(Game game)
        {
            if (!ReferenceEquals(game, Verse.Current.Game) || awaitingMaps != LivingWorldComponent.Instance) return;
            LivingWorldComponent comp = awaitingMaps;
            awaitingMaps = null;
            if (comp?.invitation is not Invitation inv) return;
            if (inv.state == InviteState.Dispatched)
            {
                IncidentDef def = IncidentDefOf.VisitorGroup;
                IncidentWorker worker = ReadWorker(def);
                if (WorkerOf(def, worker) == inv.worker) inv.expectedWorker = worker;
            }
            HourlyTick(comp);
        }

        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp == null) return;
            if (comp.invitation is Invitation invitation) invitation.expectedWorker = null;
            comp.invitation = null;
            comp.inviteCooldowns.Clear();
            if (awaitingMaps == comp) awaitingMaps = null;
        }

        internal static IncidentWorker ReadWorker(IncidentDef def)
        {
            if (def == null || def != IncidentDefOf.VisitorGroup || def.category == null) return null;
            Type declared = def.workerClass;
            if (declared != typeof(IncidentWorker_VisitorGroup_LW) && (declared == null || !HospitalityCompat.Active
                || !HospitalityCompat.InvitationAdapterReady || declared != HospitalityCompat.VisitorWorkerType)) return null;
            return IncidentWorkers.ReadReady(def, declared);
        }

        internal static InviteWorker WorkerOf(IncidentDef def, IncidentWorker worker)
        {
            if (worker == null || !ReferenceEquals(ReadWorker(def), worker)) return InviteWorker.None;
            return worker.GetType() == typeof(IncidentWorker_VisitorGroup_LW) ? InviteWorker.Core : InviteWorker.Hospitality;
        }

        internal static bool CanBindWorker(IncidentDef def, IncidentWorker worker, Map home, Faction faction) =>
            WorkerOf(def, worker) switch
            {
                InviteWorker.Core => Bridge.InviteDispatchReady && Bridge.CoreInviteReady,
                InviteWorker.Hospitality => Bridge.InviteDispatchReady && home != null && !SpaceportsCompat.WouldFly(home, faction),
                _ => false,
            };

        private static bool WorkerMatches(Invitation inv)
        {
            IncidentDef def = IncidentDefOf.VisitorGroup;
            return inv.expectedWorker != null && inv.worker != InviteWorker.None && WorkerOf(def, inv.expectedWorker) == inv.worker;
        }

        internal static void ObserveSettings()
        {
            if (Current is Invitation inv && !Active) End(inv, InviteEnd.Off);
        }

        internal static void Notify_FactionOrGuestChanged(Pawn pawn)
        {
            if (Current is not Invitation inv || pawn == null || !UnityData.IsInMainThread || !EnsureReady() || inv != Current) return;
            Figure figure = LiveFigure(inv.figureId);
            if (figure?.pawn != pawn && (inv.state != InviteState.Pending || pawn.thingIDNumber != inv.childId)) return;
            if (ValidateIdentity(inv, Now, out _, out _) is InviteEnd end) End(inv, end);
        }

        internal static void HourlyTick(LivingWorldComponent comp)
        {
            if (comp == null || comp != LivingWorldComponent.Instance || SimClock.InHistory || !EnsureReady()) return;
            if (comp.invitation == null && comp.inviteCooldowns.Count == 0) return;
            int now = Now;
            foreach (int key in comp.inviteCooldowns.Where(e => e.Value <= now).Select(e => e.Key).ToArray())
                comp.inviteCooldowns.Remove(key);
            Invitation inv = comp.invitation;
            if (inv == null) return;
            InviteEnd? end = inv.state == InviteState.Dispatched
                ? ValidateTransit(inv, LiveParty(inv.partyId), alreadyListed: true)
                : ValidateIdentity(inv, now, out _, out _);
            if (end == null && inv.state == InviteState.Pending && now >= inv.expiresTick)
            {
                Figure figure = LiveFigure(inv.figureId);
                ChildOf(figure, out Map map);
                IncidentDef def = IncidentDefOf.VisitorGroup;
                end = CanBindWorker(def, ReadWorker(def), map ?? Neighbourhood.Home, figure?.pawn?.Faction)
                    ? InviteEnd.Expired : InviteEnd.Unsupported;
            }
            if (end.HasValue) End(inv, end.Value);
        }

        internal static bool End(Invitation expected, InviteEnd end, InviteFailure failure = InviteFailure.None)
        {
            if (expected == null || expected != Current || end == InviteEnd.Came) return false;
            LivingWorldComponent.Instance.invitation = null;
            expected.expectedWorker = null;
            if (end == InviteEnd.Removal) return true;
            StatEnded++;
            if (end is InviteEnd.Off or InviteEnd.Unsupported) return true;
            Present(() =>
            {
                Settlement town = LiveTown(expected.townId)?.Settlement;
                Figure figure = LiveFigure(expected.figureId);
                Pawn child = SpawnedChild(expected.childId, out _);
                string why = failure == InviteFailure.None ? "" : Copy("LW_Invite_Fail_" + failure, expected, figure, child, town);
                GlobalTargetInfo target = town != null ? new GlobalTargetInfo(town) : child != null ? new GlobalTargetInfo(child) : GlobalTargetInfo.Invalid;
                MessageLines.Send(Copy("LW_Invite_End_" + end, expected, figure, child, town, reason: why), target, MessageTypeDefOf.NeutralEvent);
            });
            return true;
        }

        internal static void Present(Action action)
        {
            try { action(); }
            catch (Exception error) { LWLog.Error("invitation presentation: " + error); }
        }

        internal static bool Withdraw(Invitation expected)
        {
            if (expected == null || expected != Current) return false;
            return End(expected, Active ? InviteEnd.Withdrawn : InviteEnd.Off);
        }

        internal static Figure LiveFigure(int id) => LivingWorldComponent.Instance?.figures.Find(f => f?.id == id);
        internal static CompSettlementLife LiveTown(int id) => Find.WorldObjects?.Settlements.Find(s => s.ID == id)?.GetComponent<CompSettlementLife>();
        internal static WorldParty LiveParty(int id) => WorldParty.All.Find(p => p.ID == id);
        internal static bool GoodHome(Map home) => home != null && home.Parent is { Spawned: true, Destroyed: false } parent
            && parent.Faction == Faction.OfPlayer && parent.Map == home && home.IsPlayerHome && Find.Maps.Contains(home)
            && TrySurfaceTile(home.Tile, out _);

        internal static bool TryTile(PlanetTile tile, out PlanetLayer layer)
        {
            layer = null;
            if (!tile.Valid || Find.WorldGrid == null) return false;
            int id = LayerId(ref tile);
            if (id < 0) layer = Find.WorldGrid.Surface;
            else if (!Find.WorldGrid.PlanetLayers.TryGetValue(id, out layer)) return false;
            return layer != null && tile.tileId < layer.TilesCount;
        }

        internal static bool TrySurfaceTile(PlanetTile tile, out PlanetLayer layer) => TryTile(tile, out layer) && layer.IsRootSurface;

        internal static bool EligibleChild(Pawn child, Map map) => child is { Spawned: true, Dead: false, Destroyed: false, Discarded: false }
            && child.Map == map && child.Faction == Faction.OfPlayer && !child.IsSlave && !child.IsPrisoner && !child.IsQuestLodger();

        internal static Pawn SpawnedChild(int id, out Map home)
        {
            foreach (Map map in Find.Maps)
            {
                if (!GoodHome(map)) continue;
                foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
                {
                    if (pawn.thingIDNumber != id || !EligibleChild(pawn, map)) continue;
                    home = map;
                    return pawn;
                }
            }
            home = null;
            return null;
        }

        private static bool Related(Pawn child, Pawn parent) =>
            child?.relations?.DirectRelationExists(PawnRelationDefOf.Parent, parent) == true;

        internal static Pawn ChildOf(Figure figure, out Map map)
        {
            map = null;
            if (figure == null) return null;
            Pawn child = SpawnedChild(figure.kinOfId, out map);
            if (Related(child, figure.pawn)) return child;
            map = null;
            return null;
        }

        private static bool KinIdentity(Figure figure) => figure is { role: FigureRole.Kin, status: FigureStatus.Active, kinOfId: >= 0 }
            && figure.pawn is { Dead: false, Destroyed: false, Discarded: false } pawn && pawn.RaceProps.Humanlike
            && pawn.Faction != null && !pawn.Faction.IsPlayer && pawn.Faction.loadID == figure.factionId;

        private static bool Captive(Pawn pawn) => pawn.IsPrisoner || pawn.IsSlave || InKidnapCustody(pawn);
        internal static bool QuestReserved(Pawn pawn) => Find.QuestManager != null && QuestUtility.IsReservedByQuestOrQuestBeingGenerated(pawn);

        // QuestReserves calls virtual parts. Read the native reservation lists after those callbacks
        // so a part can neither hide a new reservation on the other pawn nor trigger another callback here.
        internal static bool HasDirectQuestReservation(Pawn pawn) => Find.QuestManager is QuestManager manager
            && (manager.ActiveQuestsListForReading.Any(q => HasReservePawns(q, pawn))
                || HasReservePawns(RimWorld.QuestGen.QuestGen.quest, pawn)
                || RimWorld.QuestGen.QuestGen.WasGeneratedForQuestBeingGenerated(pawn));

        private static bool HasReservePawns(Quest quest, Pawn pawn) => quest is { Historical: false }
            && quest.PartsListForReading.Any(part => part is QuestPart_ReservePawns reserve && reserve.pawns.Contains(pawn));

        internal static bool InKidnapCustody(Pawn pawn) => Find.FactionManager.AllFactionsListForReading
            .Any(f => f.kidnapped.KidnappedPawnsListForReading.Contains(pawn));
        internal static bool InBorrowedCustody(Pawn pawn) => Find.QuestManager.ActiveQuestsListForReading.Any(q => q.State == QuestState.Ongoing
            && q.PartsListForReading.Any(part => part is QuestPart_LendColonistsToFaction lend && lend.LentColonistsListForReading.Contains(pawn)));

        private static bool Free(Figure figure) => !Captive(figure.pawn) && figure.pawn.Faction.leader != figure.pawn
            && figure.pawn.holdingOwner == null && figure.pawn.GetLord() == null && figure.Available;

        private static bool LiveFaction(Faction faction, int id) => faction != null && faction.loadID == id
            && Find.FactionManager.AllFactionsListForReading.Contains(faction);

        private static bool TownIdentity(CompSettlementLife town, int factionId) =>
            town is { Active: true } && town.Settlement is { Destroyed: false, Spawned: true } && LiveFaction(town.Settlement.Faction, factionId);

        private static bool Peaceful(Faction faction) => !faction.defeated && !faction.def.permanentEnemy && !faction.HostileTo(Faction.OfPlayer);

        private static InviteBlock BookingBlock(Figure figure, InviteReadSnapshot snapshot, out Map map, out Pawn child, out CompSettlementLife town)
        {
            map = null;
            child = null;
            town = null;
            if (!Active) return InviteBlock.Off;
            if (!(snapshot == null ? EnsureReady() : Ready)) return InviteBlock.Unknown;
            if (!KinIdentity(figure) || (snapshot == null ? LiveFigure(figure.id) : snapshot.FigureById(figure.id)) != figure)
                return InviteBlock.NotKin;
            if (Current != null) return Current.figureId == figure.id ? InviteBlock.Invited : InviteBlock.OtherOpen;
            if (QuestReserved(figure.pawn)) return InviteBlock.Quest;
            if (!Free(figure)) return InviteBlock.NotFree;
            if (CooldownLeft(figure.pawn) > 0) return InviteBlock.Cooldown;
            child = snapshot == null ? ChildOf(figure, out map) : snapshot.SpawnedChild(figure.kinOfId, out map);
            if (!Related(child, figure.pawn)) return InviteBlock.NoChild;
            return TownBlock(figure, map, snapshot, out town);
        }

        internal static InviteBlock CannotInvite(Figure figure, InviteReadSnapshot snapshot, out string reason)
        {
            InviteBlock block = BookingBlock(figure, snapshot, out Map map, out Pawn child, out CompSettlementLife town);
            reason = block switch
            {
                InviteBlock.None => null,
                InviteBlock.Unknown => "LW_Invite_StateUnavailable".Translate().Resolve(),
                _ => Copy("LW_Invite_Why_" + block, null, figure, child, town?.Settlement, map,
                    time: Time(CooldownLeft(figure?.pawn))),
            };
            return block;
        }

        internal static InviteBlock TownBlock(Figure figure, Map map, InviteReadSnapshot snapshot, out CompSettlementLife town)
        {
            town = snapshot == null ? LiveTown(figure.homeId) : snapshot.TownById(figure.homeId);
            if (Sickness.Shut(town) || !TownIdentity(town, figure.factionId) || town.Settlement.Faction != figure.pawn.Faction) return InviteBlock.TownGone;
            return snapshot != null ? snapshot.WalkingBlock(town, map) : CheckWalking(town, map, null);
        }

        internal static InviteBlock CheckWalking(CompSettlementLife town, Map map, InviteReadSnapshot snapshot,
            WorldParty stage = null, bool checkWorker = true)
        {
            Faction faction = town.Settlement.Faction;
            if (snapshot == null)
            {
                if (!Peaceful(faction)) return InviteBlock.Hostile;
                if (faction.PlayerGoodwill < 0) return InviteBlock.Cold;
            }
            else
            {
                FactionRelation relation = faction.RelationWith(Faction.OfPlayer, allowNull: true);
                if (faction.defeated || faction.def.permanentEnemy || relation?.kind == FactionRelationKind.Hostile) return InviteBlock.Hostile;
                if (!snapshot.TryGoodwill(faction, relation, out int goodwill)) return InviteBlock.Unknown;
                if (goodwill < 0) return InviteBlock.Cold;
            }
            if (!Bridge.CanSendVisitors(faction)) return InviteBlock.NoVisitors;
            if (!GoodHome(map)) return InviteBlock.NoRoute;
            IncidentDef def = IncidentDefOf.VisitorGroup;
            IncidentWorker worker = ReadWorker(def);
            InviteWorker type = WorkerOf(def, worker);
            if (snapshot == null)
            {
                if (checkWorker && type != InviteWorker.None && worker is IncidentWorker_PawnsArrive visitor
                    && !visitor.FactionCanBeGroupSource(faction, new IncidentParms { target = map, faction = faction })) return InviteBlock.NoVisitors;
            }
            else if (type != InviteWorker.None && !snapshot.CanSend(faction, map, type)) return InviteBlock.NoVisitors;
            if (!TryTile(town.Settlement.Tile, out PlanetLayer from) || !TrySurfaceTile(map.Tile, out PlanetLayer to))
                return snapshot == null ? InviteBlock.NoRoute : InviteBlock.Unknown;
            if (from != to) return InviteBlock.NoRoute;
            if (!(snapshot ?? InviteReadSnapshot.Capture(LivingWorldComponent.Instance)).TryRadius(map, out float radius)) return InviteBlock.Unknown;
            if (Find.WorldGrid.ApproxDistanceInTiles(town.Settlement.Tile, map.Tile) > radius) return InviteBlock.Far;
            if (Find.WorldReachability == null) return snapshot == null ? InviteBlock.NoRoute : InviteBlock.Unknown;
            if (!Find.WorldReachability.CanReach(town.Settlement.Tile, map.Tile)) return InviteBlock.NoRoute;
            if (WorldParty.All.Count >= PartyBudget.PlayerCap(LivingWorldMod.Settings.maxParties) + (stage == null ? 0 : 1)) return InviteBlock.Parties;
            return InviteBlock.None;
        }

        private static int CooldownLeft(Pawn pawn) => pawn != null && LivingWorldComponent.Instance?.inviteCooldowns.TryGetValue(pawn.thingIDNumber, out int due) == true
            ? Math.Max(0, due - Now) : 0;

        internal static string Description(int figureId)
        {
            Figure figure = LiveFigure(figureId);
            if (BookingBlock(figure, null, out Map map, out Pawn child, out CompSettlementLife town) != InviteBlock.None) return null;
            string text = Copy("LW_Invite_Desc", null, figure, child, town.Settlement, map);
            IncidentDef def = IncidentDefOf.VisitorGroup;
            return CanBindWorker(def, ReadWorker(def), map, town.Settlement.Faction) ? text : text + "\n\n" + "LW_Invite_WaitUnsupported".Translate().Resolve();
        }

        internal static bool Invite(int figureId)
        {
            ObserveSettings();
            Figure figure = LiveFigure(figureId);
            InviteBlock block = BookingBlock(figure, null, out Map map, out Pawn child, out CompSettlementLife town);
            if (block != InviteBlock.None || Current != null)
            {
                CannotInvite(figure, null, out string reason);
                if (reason != null)
                {
                    GlobalTargetInfo target = figure?.pawn is { Spawned: true } pawn ? new GlobalTargetInfo(pawn)
                        : (town ?? (figure == null ? null : LiveTown(figure.homeId)))?.Settlement is Settlement home
                            ? new GlobalTargetInfo(home) : GlobalTargetInfo.Invalid;
                    Present(() => MessageLines.Send(reason, target, MessageTypeDefOf.RejectInput, historical: false));
                }
                return false;
            }
            int now = Now;
            Settlement settlement = town.Settlement;
            var inv = new Invitation
            {
                figureId = figureId, childId = child.thingIDNumber, townId = settlement.ID, factionId = settlement.Faction.loadID,
                parentName = figure.pawn.LabelShort, childName = child.LabelShort, townName = settlement.Label,
                createdTick = now, expiresTick = now + LapseDays * GenDate.TicksPerDay,
            };
            LivingWorldComponent.Instance.invitation = inv;
            StatInvited++;
            Present(() => MessageLines.Send(Copy("LW_Invite_Sent", inv, figure, child, settlement, map), settlement, MessageTypeDefOf.NeutralEvent));
            return true;
        }

        internal static InviteEnd? ValidateIdentity(Invitation inv, int now, out Figure figure, out CompSettlementLife town) =>
            CheckIdentity(inv, false, out figure, out town);

        private static InviteEnd? CheckIdentity(Invitation inv, bool atArrival, out Figure figure, out CompSettlementLife town)
        {
            figure = null;
            town = null;
            if (inv == null || inv != Current || !Ready) return null;
            if (!Active) return InviteEnd.Off;
            if (!ValidShape(inv)) return InviteEnd.Unavailable;
            if (inv.state == InviteState.Dispatched && !WorkerMatches(inv)) return InviteEnd.Unsupported;
            town = LiveTown(inv.townId);
            if (inv.state == InviteState.Pending && Sickness.Shut(town) || !TownIdentity(town, inv.factionId) || !Peaceful(town.Settlement.Faction)) return InviteEnd.TownLost;
            figure = LiveFigure(inv.figureId);
            if (!KinIdentity(figure) || figure.homeId != inv.townId || figure.factionId != inv.factionId
                || figure.kinOfId != inv.childId || figure.pawn.Faction != town.Settlement.Faction || Captive(figure.pawn)
                || (!figure.pawn.Spawned && figure.pawn.Faction.leader == figure.pawn)) return InviteEnd.Unavailable;
            if (!atArrival && QuestReserved(figure.pawn)) return InviteEnd.Unavailable;
            if (inv.state == InviteState.Pending && LostChild(KnownChild(inv.childId), figure.pawn)) return InviteEnd.Unavailable;
            return null;
        }

        internal static Pawn KnownChild(int id) => SpawnedChild(id, out _) ?? PawnsFinder.All_AliveOrDead.Find(p => p.thingIDNumber == id);

        private static bool LostChild(Pawn child, Pawn parent) => child != null
            && (child.Dead || child.Destroyed || child.Discarded || child.Faction != Faction.OfPlayer || !Related(child, parent));

        internal static bool ValidPartyTiles(WorldParty party) => TrySurfaceTile(party.Tile, out PlanetLayer layer)
            && TrySurfaceTile(party.destinationTile, out PlanetLayer destination) && destination == layer;

        internal static bool HasLeg(Invitation inv, WorldParty party, IncidentParms parms, out Map map, bool alreadyListed = false)
        {
            map = parms?.target as Map;
            return party != null && party.ID == inv.partyId && party.Spawned && !party.Destroyed
                && (alreadyListed || WorldParty.All.Contains(party))
                && party.phase == PartyPhase.Outbound && party.kind == LWPartyDefOf.LW_Visitors && party.originId == inv.townId
                && LiveFaction(party.Faction, inv.factionId) && party.deferredDef == IncidentDefOf.VisitorGroup
                && GoodHome(map) && ValidPartyTiles(party) && map.Parent.ID == inv.mapParentId && party.destinationId == inv.mapParentId
                && party.destinationTile == map.Tile && parms.faction == party.Faction;
        }

        internal static InviteEnd? ValidateTransit(Invitation inv, WorldParty party, bool alreadyListed = false)
        {
            if (inv == null || inv != Current || !EnsureReady() || inv != Current || Bridge.IsExecutingVisit(party)) return null;
            if (!Active) return InviteEnd.Off;
            if (inv.state != InviteState.Dispatched) return ValidateIdentity(inv, Now, out _, out _);
            if (!WorkerMatches(inv)) return InviteEnd.Unsupported;
            if (!HasLeg(inv, party, party?.deferredParms, out _, alreadyListed)) return InviteEnd.DidNotCome;
            return ValidateIdentity(inv, Now, out _, out _);
        }

        internal static InviteEnd? ValidateLegAtDoor(Invitation inv, WorldParty party)
        {
            if (inv == null || inv != Current || !Ready) return null;
            if (!Active) return InviteEnd.Off;
            if (!WorkerMatches(inv)) return InviteEnd.Unsupported;
            if (!HasLeg(inv, party, party?.deferredParms, out _)) return InviteEnd.DidNotCome;
            CompSettlementLife town = LiveTown(inv.townId);
            if (!TownIdentity(town, inv.factionId) || !Peaceful(town.Settlement.Faction)) return InviteEnd.TownLost;
            return null;
        }

        internal static InviteEnd? ValidateArrival(VisitExecution visit, Lord lord, List<Pawn> original,
            out Figure figure, out Pawn child, out InviteFailure failure)
        {
            Invitation inv = visit?.booking;
            Pawn parent = inv == null ? null : LiveFigure(inv.figureId)?.pawn;
            Pawn knownChild = inv == null ? null : KnownChild(inv.childId);
            bool reserved = parent != null && QuestReserved(parent);
            bool borrowed = parent != null && parent.IsBorrowedByAnyFaction();
            return ReadArrival(visit, lord, original, parent, knownChild, reserved, borrowed,
                out figure, out child, out _, out failure);
        }

        internal static InviteEnd? ReadArrival(VisitExecution visit, Lord lord, List<Pawn> original,
            Pawn parent, Pawn knownChild, bool reserved, bool borrowed, out Figure figure, out Pawn child,
            out CompSettlementLife town, out InviteFailure failure)
        {
            figure = null;
            child = null;
            town = null;
            failure = InviteFailure.None;
            Invitation inv = visit?.booking;
            if (inv == null || inv != Current) return InviteEnd.Unsupported;
            if (!Active) return InviteEnd.Off;
            if (!WorkerMatches(inv) || inv.expectedWorker != visit.worker) return InviteEnd.Unsupported;
            if (visit.game != Verse.Current.Game || visit.comp != LivingWorldComponent.Instance || !Bridge.IsExecutingVisit(visit.party)
                || !HasLeg(inv, visit.party, visit.parms, out Map home) || home != visit.map || visit.party.Tile != home.Tile)
                return InviteEnd.DidNotCome;
            InviteEnd? identity = CheckIdentity(inv, true, out figure, out town);
            if (identity != null) return identity;
            if (figure == null || figure.pawn != parent || Captive(parent)) return InviteEnd.Unavailable;
            if (reserved || HasDirectQuestReservation(parent)) failure = InviteFailure.Quest;
            else if (borrowed || InBorrowedCustody(parent) || parent.teleporting || parent.Faction.leader == parent
                || (visit.transfer == null ? !Free(figure) : !visit.transfer.OwnsParent(parent))) failure = InviteFailure.NotFree;
            if (failure != InviteFailure.None) return InviteEnd.Failed;
            if (LostChild(knownChild, parent)) return InviteEnd.Unavailable;
            child = knownChild;
            if (child?.thingIDNumber != inv.childId || !EligibleChild(child, home)) failure = InviteFailure.NotHome;
            else if (visit.ambiguous || visit.context == null || original == null || original != visit.roster || lord == null || lord != visit.lord
                || lord.Map != home || lord.LordJob != visit.job || lord.faction != visit.party.Faction
                || !home.lordManager.lords.Contains(lord)) failure = InviteFailure.Group;
            return failure == InviteFailure.None ? null : InviteEnd.Failed;
        }

        internal static bool Reserves(Figure figure)
        {
            Invitation inv = Current;
            if (inv == null || figure == null || inv.figureId != figure.id || !UnityData.IsInMainThread || !EnsureReady() || inv != Current) return false;
            if (!Active)
            {
                End(inv, InviteEnd.Off);
                return false;
            }
            if (inv.state == InviteState.Dispatched && !WorkerMatches(inv))
            {
                End(inv, InviteEnd.Unsupported);
                return false;
            }
            if (inv.state == InviteState.Pending && (Now >= inv.expiresTick
                || ReadWorker(IncidentDefOf.VisitorGroup) == null)) return false;
            bool atArrival = inv.state == InviteState.Dispatched && Bridge.IsExecutingVisit(LiveParty(inv.partyId));
            InviteEnd? end = CheckIdentity(inv, atArrival, out Figure live, out _);
            if (end.HasValue)
            {
                End(inv, end.Value);
                return false;
            }
            return live == figure && Current == inv;
        }

        internal static bool ReservesPawn(Pawn pawn) => pawn != null && Current is Invitation inv && LiveFigure(inv.figureId) is Figure figure
            && ReferenceEquals(figure.pawn, pawn) && Reserves(figure);

        internal static bool Expects(VisitExecution visit, Lord lord, IEnumerable<Pawn> startingPawns) =>
            visit?.booking != null && visit.booking == Current && Active && WorkerMatches(visit.booking)
            && lord != null && lord == visit.lord && ReferenceEquals(startingPawns, visit.roster);

        internal static bool TryGetSlot(CompSettlementLife selectedTown, Map ordinaryHome, int now, out Invitation inv, out Map home)
        {
            inv = Current;
            home = null;
            if (inv == null || !UnityData.IsInMainThread || !EnsureReady() || inv != Current) return false;
            if (!Active)
            {
                End(inv, InviteEnd.Off);
                return false;
            }
            if (inv.state != InviteState.Pending || inv.expiresTick <= now || selectedTown?.Settlement.ID != inv.townId) return false;
            InviteEnd? end = ValidateIdentity(inv, now, out Figure figure, out CompSettlementLife town);
            if (end.HasValue)
            {
                End(inv, end.Value);
                return false;
            }
            if (town != selectedTown || !Free(figure) || ChildOf(figure, out home) == null) return false;
            IncidentDef def = IncidentDefOf.VisitorGroup;
            return CanBindWorker(def, ReadWorker(def), home, town.Settlement.Faction) && NoRecent(ordinaryHome, now)
                && NoRecent(home, now) && CheckWalking(town, home, null) == InviteBlock.None && inv == Current;
        }

        internal static bool NoRecent(Map map, int now) => GoodHome(map) && !Neighbours.RecentVanilla(map, IncidentDefOf.VisitorGroup, now)
            && !Neighbours.RecentVanilla(map, IncidentDefOf.TraderCaravanArrival, now);

        internal static bool ProbeLaunchPeople(InviteLaunch launch, out Pawn parent, out Pawn child)
        {
            parent = LiveFigure(launch.booking.figureId)?.pawn;
            child = SpawnedChild(launch.childId, out _);
            return parent?.thingIDNumber == launch.parentId && !QuestReserved(parent) && !parent.IsBorrowedByAnyFaction()
                && LiveFigure(launch.booking.figureId) is Figure figure && figure.pawn == parent && Free(figure);
        }

        internal static bool FinalLaunchPeople(InviteLaunch launch, Pawn parent, Pawn child)
        {
            Invitation booking = launch.booking;
            Figure figure = LiveFigure(booking.figureId);
            return KinIdentity(figure) && figure.pawn == parent && figure.homeId == booking.townId
                && figure.kinOfId == launch.childId && figure.factionId == booking.factionId && parent.Faction == launch.faction
                && !Captive(parent) && !InBorrowedCustody(parent) && parent.Faction.leader != parent && !parent.teleporting
                && !parent.Spawned && parent.holdingOwner == null && parent.lord == null && Figures.HasWorldCustody(parent)
                && EligibleChild(child, launch.home) && Related(child, parent);
        }

        internal static bool CommitDeparture(InviteLaunch launch, WorldParty party)
        {
            if (launch == null || party == null || !Active || launch.booking != Current || launch.phase != InviteLaunchPhase.Staged || party != launch.stage
                || launch.comp != LivingWorldComponent.Instance || !Bridge.IsStagedInvitation(party)) return false;
            Invitation inv = launch.booking;
            int now = Now;
            inv.partyId = party.ID;
            inv.mapParentId = launch.homeParent.ID;
            inv.worker = launch.workerType;
            inv.expectedWorker = launch.worker;
            inv.dispatchedTick = now;
            inv.state = InviteState.Dispatched;
            ExtendCooldown(launch.comp, launch.parentId, now);
            launch.comp.lastNeighbourVisitTick = launch.traderStamp ?? now;
            Neighbours.StatSent++;
            Bridge.StatVisitors++;
            StatDispatched++;
            launch.phase = InviteLaunchPhase.Committed;
            return true;
        }

        internal static bool CommitReunion(VisitExecution visit, Figure figure, Pawn child, CompSettlementLife town)
        {
            if (visit?.booking == null || visit != Bridge.CurrentVisit || visit.booking != Current || visit.committed || !Active || !WorkerMatches(visit.booking)
                || visit.comp != LivingWorldComponent.Instance || visit.transfer == null || visit.context == null || figure == null || child == null || town == null)
                return false;
            visit.committed = true;
            visit.transfer.committed = true;
            visit.comp.invitation = null;
            visit.booking.expectedWorker = null;
            StatCame++;
            figure.visits++;
            Kin.StatVisits++;
            ExtendCooldown(visit.comp, figure.pawn.thingIDNumber, Now);
            visit.context.silverAtStart += visit.transfer.silverDelta;
            Bridge.CountInviteVisit(visit);
            return true;
        }

        private static void ExtendCooldown(LivingWorldComponent comp, int pawnId, int now)
        {
            comp.inviteCooldowns.TryGetValue(pawnId, out int old);
            comp.inviteCooldowns[pawnId] = Math.Max(old, now + CooldownDays * GenDate.TicksPerDay);
        }

        internal static void FinishArrival(VisitExecution visit, InviteEnd end, InviteFailure failure = InviteFailure.None)
        {
            if (visit?.booking != null && !visit.committed) End(visit.booking, end, failure);
        }

        internal static void Coming(InviteLaunch launch)
        {
            Invitation inv = launch.booking;
            WorldParty p = launch.stage;
            GlobalTargetInfo target = p is { Spawned: true, Destroyed: false } ? new GlobalTargetInfo(p) : GlobalTargetInfo.Invalid;
            MessageLines.Send(Copy("LW_Invite_Coming", inv, LiveFigure(inv.figureId), SpawnedChild(inv.childId, out _), LiveTown(inv.townId)?.Settlement),
                target, MessageTypeDefOf.NeutralEvent);
        }

        private static string Time(int ticks) => Math.Max(0, ticks).ToStringTicksToPeriod(allowSeconds: false);

        private static string Label(string live, string stored = null) => !live.NullOrEmpty() ? live
            : !stored.NullOrEmpty() ? stored : "LW_Invite_Unknown".Translate().Resolve();

        private static string Copy(string key, Invitation inv, Figure figure, Pawn child, Settlement town, Map map = null, string time = "", string reason = "")
        {
            string parent = Label(figure?.pawn?.LabelShort, inv?.parentName ?? figure?.name);
            string home = Label(town?.Label, inv?.townName ?? figure?.homeName);
            string childName = Label(child?.LabelShort, inv?.childName);
            string faction = Label((town?.Faction ?? figure?.pawn?.Faction)?.Name);
            return key.Translate(time, parent.Named("PARENT"), childName.Named("CHILD"), home.Named("HOME"),
                Label(map?.Parent?.Label).Named("COLONY"), faction.Named("FACTION"), Label(Current?.parentName).Named("OTHER"),
                LapseDays.ToString().Named("DAYS"), CooldownDays.ToString().Named("COOLDOWN"), reason.Named("REASON")).Resolve();
        }

        internal static string RowState(Figure figure, InviteReadSnapshot snapshot, int now, out InviteBlock block, out string reason)
        {
            block = CannotInvite(figure, snapshot, out reason);
            Invitation inv = Current;
            if (!Ready || block == InviteBlock.Unknown) return "LW_Invite_StateUnavailable".Translate().Resolve();
            if (inv == null || figure?.id != inv.figureId || !Active)
                return block == InviteBlock.None ? null : "LW_Invite_StateCannot".Translate().Resolve();
            if (inv.state == InviteState.Pending)
            {
                if (inv.expiresTick < now) return "LW_Matter_Overdue".Translate().Resolve();
                (snapshot ?? InviteReadSnapshot.Capture(LivingWorldComponent.Instance)).SpawnedChild(inv.childId, out Map map);
                IncidentDef def = IncidentDefOf.VisitorGroup;
                if (!CanBindWorker(def, ReadWorker(def), map ?? Neighbourhood.Home, figure.pawn?.Faction))
                    return "LW_Invite_StateUnsupported".Translate().Resolve();
                return "LW_Invite_StatePending".Translate(Time(inv.expiresTick - now)).Resolve();
            }
            WorldParty party = LiveParty(inv.partyId);
            if (HospitalityCompat.AwaitingDecision(party)) return "LW_Invite_StateGuestDecision".Translate().Resolve();
            if (party?.Holding != true) return "LW_Invite_StateRoad".Translate().Resolve();
            return party.holdUntilTick < now ? "LW_Matter_Overdue".Translate().Resolve()
                : "LW_Invite_StateHeld".Translate(Time(party.holdUntilTick - now)).Resolve();
        }

        internal static Matter MatterAt(int now)
        {
            Invitation inv = Current;
            if (inv == null || !Active || !Ready) return null;
            InviteReadSnapshot snapshot = InviteReadSnapshot.Capture(LivingWorldComponent.Instance);
            Settlement town = snapshot.TownById(inv.townId)?.Settlement;
            WorldParty party = inv.state == InviteState.Dispatched ? LiveParty(inv.partyId) : null;
            bool liveLeg = HasLeg(inv, party, party?.deferredParms, out Map home, alreadyListed: true);
            MapParent parent = liveLeg ? home.Parent : null;
            bool held = liveLeg && party.Holding;
            bool decision = liveLeg && HospitalityCompat.AwaitingDecision(party);
            int due;
            string key, detail;
            if (inv.state == InviteState.Pending)
            {
                key = "LW_Matter_Invite";
                due = inv.expiresTick;
                detail = due < now ? "LW_Matter_Overdue".Translate().Resolve() : "LW_Matter_InviteLapses".Translate(Time(due - now)).Resolve();
            }
            else if (decision)
            {
                key = "LW_Matter_InviteGuestDecision";
                due = -1;
                detail = null;
            }
            else if (held)
            {
                key = "LW_Matter_InviteHeld";
                due = party.holdUntilTick;
                detail = due < now ? "LW_Matter_Overdue".Translate().Resolve() : "LW_Matter_ArrivalLeft".Translate(Time(due - now)).Resolve();
            }
            else
            {
                key = "LW_Matter_InviteRoad";
                due = liveLeg && snapshot.TryEta(party, parent, out int eta) ? now + eta : -1;
                detail = due < 0 ? "LW_Matter_InviteNoEta".Translate().Resolve() : "LW_Matter_Arrives".Translate(Time(due - now)).Resolve();
            }
            GlobalTargetInfo target = liveLeg ? new GlobalTargetInfo(party)
                : town is { Spawned: true, Destroyed: false } ? new GlobalTargetInfo(town) : GlobalTargetInfo.Invalid;
            return new Matter
            {
                kind = MatterKind.Invite, sortId = inv.figureId, dueTick = due,
                what = Copy(key, inv, snapshot.FigureById(inv.figureId), snapshot.SpawnedChild(inv.childId, out _), town),
                due = detail, urgent = held || decision || (due >= 0 && due - now < GenDate.TicksPerDay),
                target = OpenMatters.Alive(target) ? target : GlobalTargetInfo.Invalid,
            };
        }

        internal static bool OwnsHeldMatter(WorldParty party) => Current is { state: InviteState.Dispatched } inv && Active && Ready
            && party?.Holding == true && HasLeg(inv, party, party.deferredParms, out _);
    }

    internal sealed class InviteReadSnapshot
    {
        private static readonly FieldInfo CachedGoodwill = AccessTools.Field(typeof(GoodwillSituationManager), "cachedData");
        private readonly LivingWorldComponent comp;
        private Dictionary<int, Figure> figures;
        private Dictionary<int, CompSettlementLife> towns;
        private Dictionary<int, (Pawn pawn, Map map)> children;
        private readonly Dictionary<Map, float?> radii = new Dictionary<Map, float?>();
        private readonly Dictionary<(CompSettlementLife, Map), InviteBlock> walking = new Dictionary<(CompSettlementLife, Map), InviteBlock>();
        private readonly Dictionary<(Faction, Map), bool> sources = new Dictionary<(Faction, Map), bool>();
        private readonly Dictionary<Faction, int?> goodwill = new Dictionary<Faction, int?>();

        private InviteReadSnapshot(LivingWorldComponent comp) => this.comp = comp;
        internal static InviteReadSnapshot Capture(LivingWorldComponent comp) => new InviteReadSnapshot(comp);

        internal Figure FigureById(int id)
        {
            if (figures == null)
            {
                figures = new Dictionary<int, Figure>();
                if (comp != null)
                    foreach (Figure f in comp.figures)
                        if (f != null) figures.TryAdd(f.id, f);
            }
            return figures.GetValueOrDefault(id);
        }

        internal CompSettlementLife TownById(int id)
        {
            if (towns == null)
            {
                towns = new Dictionary<int, CompSettlementLife>();
                foreach (Settlement town in Find.WorldObjects.Settlements)
                    towns.TryAdd(town.ID, town.GetComponent<CompSettlementLife>());
            }
            return towns.GetValueOrDefault(id);
        }

        internal Pawn SpawnedChild(int id, out Map map)
        {
            if (children == null)
            {
                children = new Dictionary<int, (Pawn, Map)>();
                foreach (Map m in Find.Maps)
                {
                    if (!Invitations.GoodHome(m)) continue;
                    foreach (Pawn pawn in m.mapPawns.FreeColonistsSpawned)
                        if (Invitations.EligibleChild(pawn, m)) children.TryAdd(pawn.thingIDNumber, (pawn, m));
                }
            }
            (Pawn child, map) = children.GetValueOrDefault(id);
            return child;
        }

        internal bool TryRadius(Map map, out float radius)
        {
            if (!radii.TryGetValue(map, out float? result)) radii.Add(map, result = Radius(map));
            radius = result.GetValueOrDefault();
            return result.HasValue;
        }

        private static float? Radius(Map map)
        {
            if (!Invitations.TrySurfaceTile(map.Tile, out PlanetLayer layer)) return null;
            if (Neighbourhood.TryCachedReach(map.Tile, out float reach))
                return Mathf.Clamp(reach, Neighbours.Range, Neighbourhood.MaxRadius);
            var distances = new List<float>();
            foreach (Settlement town in Find.WorldObjects.Settlements)
            {
                if (town.Faction == null || town.Faction.IsPlayer || EmpireCompat.IsForeignManagedColony(town)) continue;
                if (!Invitations.TryTile(town.Tile, out PlanetLayer other)) return null;
                if (other == layer) distances.Add(Find.WorldGrid.ApproxDistanceInTiles(map.Tile, town.Tile));
            }
            distances.Sort();
            reach = distances.Count == 0 ? 0f : distances[Math.Min(3, distances.Count - 1)] * 1.05f;
            return Mathf.Clamp(reach, Neighbours.Range, Neighbourhood.MaxRadius);
        }

        internal InviteBlock WalkingBlock(CompSettlementLife town, Map map)
        {
            var key = (town, map);
            if (!walking.TryGetValue(key, out InviteBlock block)) walking.Add(key, block = Invitations.CheckWalking(town, map, this));
            return block;
        }

        internal bool TryGoodwill(Faction faction, FactionRelation relation, out int value)
        {
            if (!goodwill.TryGetValue(faction, out int? result))
            {
                if (!faction.HasGoodwill) result = 0;
                else if (relation != null && CachedGoodwill?.GetValue(Find.GoodwillSituationManager)
                    is Dictionary<Faction, List<GoodwillSituationManager.CachedSituation>> cached && cached.TryGetValue(faction, out var situations))
                {
                    result = relation.baseGoodwill;
                    foreach (var situation in situations) result = Math.Min(result.Value, situation.maxGoodwill);
                }
                goodwill.Add(faction, result);
            }
            value = result.GetValueOrDefault();
            return result.HasValue;
        }

        internal bool CanSend(Faction faction, Map map, InviteWorker worker)
        {
            var key = (faction, map);
            if (sources.TryGetValue(key, out bool result)) return result;
            FactionDef def = faction.def;
            if (worker == InviteWorker.Hospitality)
            {
                string biome = map.Biome?.defName;
                result = !def.hidden && !faction.defeated && !faction.IsPlayer && biome != null
                    && (!(biome is "Space" or "OuterSpaceBiome") || def.techLevel > TechLevel.Medieval);
                sources.Add(key, result);
                return result;
            }
            PlanetLayerDef layer = map.Tile.LayerDef;
            result = !faction.Hidden && !faction.temporary && !faction.defeated && !faction.IsPlayer
                && def.allowedArrivalTemperatureRange.Includes(map.mapTemperature.OutdoorTemp)
                && def.allowedArrivalTemperatureRange.Includes(map.mapTemperature.SeasonalTemp)
                && (def.arrivalLayerWhitelist.NullOrEmpty() ? !layer.onlyAllowWhitelistedArrivals : def.arrivalLayerWhitelist.Contains(layer))
                && (def.arrivalLayerBlacklist.NullOrEmpty() || !def.arrivalLayerBlacklist.Contains(layer))
                && (def.neutralArrivalLayerWhitelist.NullOrEmpty() || def.neutralArrivalLayerWhitelist.Contains(layer))
                && (def.neutralArrivalLayerBlacklist.NullOrEmpty() || !def.neutralArrivalLayerBlacklist.Contains(layer))
                && !NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, faction);
            sources.Add(key, result);
            return result;
        }

        internal bool TryEta(WorldParty party, MapParent dest, out int eta)
        {
            eta = party != null && dest != null && Invitations.GoodHome(dest.Map) && party.destinationId == dest.ID
                ? party.EstimateArrivalForKnownDestination(dest.Tile) : -1;
            return eta >= 0;
        }
    }
}
