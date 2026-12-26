using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld
{
    internal readonly record struct CourierQuote(ReturnMode Mode, int RecordId, int CorpseId, int ParentId, int MapId, int SourceId,
        int TownId, int FactionId, int LordId, int ContextId, int TraderId, string KindName, IntVec3 Cell, float Kg, int Edges,
        int ApproachTicks, int TravelTicks, int Fee, int DeadlineTick, int Tick);

    internal static partial class Couriers
    {
        private sealed record Offer(CourierQuote Terms, PlanetTile From, PlanetTile To, int Pace, int Revision, int[] Roster)
        {
            internal bool Matches(Offer other) => other != null && Terms == other.Terms && From == other.From && To == other.To &&
                Pace == other.Pace && Revision == other.Revision && Roster.SequenceEqual(other.Roster);
        }

        private sealed record Calculation(Offer Input, CourierQuote? Accepted, int Start, int Edges, int Travel);
        private static Offer consent;
        private static Calculation pending;
        private static bool booking;
        internal static bool Retrying(int id) => pending is { } retry && retry.Input.Terms.RecordId == id &&
            retry.Input.Revision == LivingWorldMod.RemovalRevision && Now - retry.Start <= 250;

        internal static void Decline() { pending = null; consent = null; }
        internal static string Text(string suffix, params NamedArgument[] args) => ("LW_Courier_" + suffix).Translate(args).Resolve();
        internal static bool Ready => Current.ProgramState == ProgramState.Playing && !LivingWorldMod.PreparingForRemoval &&
            LivingWorldStartup.SimulationReady && Comp?.CanAllocate == true && WarDead.Active && LivingWorldMod.Settings.worldParties;

        private static bool Valid(Faction f) => f is { defeated: false } && FactionState.IsSimulated(f) && Find.FactionManager.AllFactionsListForReading.Contains(f);
        private static bool Peace(Faction a, Faction b) => a != null && b != null && !a.HostileTo(b) && !b.HostileTo(a);
        private static bool Relations(Faction requester, Faction carrier, bool kin) => Valid(requester) && Valid(carrier) && Peace(carrier, Faction.OfPlayer)
            && (kin ? requester == carrier : requester != carrier && !carrier.def.permanentEnemy && Peace(carrier, requester));
        // An offer and a booking want everyone calm. On the way a mental state only delays the group: it ends by
        // itself, and vanilla takes nobody out of a trade or kin lord for one.
        private static bool Mobile(Pawn pawn, Map map) => Fit(pawn,map) && !pawn.InMentalState;
        private static bool Fit(Pawn pawn, Map map) => pawn is { Spawned: true, Dead: false, Downed: false, IsPrisoner: false }
            && pawn.Map == map && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Moving);
        private static bool CanCarry(Pawn p, Corpse body) => p.carryTracker is { CarriedThing: null } hand && hand.AvailableStackSpace(body.def) >= 1;
        private static float Free(Pawn p, Corpse body)
        {
            if (p.GetTraderCaravanRole() == TraderCaravanRole.Chattel) return 0f;
            float kg = MassUtility.Capacity(p) - MassUtility.GearAndInventoryMass(p);
            if (p.carryTracker?.CarriedThing is Thing held && held != body) kg -= held.stackCount * held.GetStatValue(StatDefOf.Mass);
            return kg;
        }

        // Ordinary Core towns define their residents on the Settlement maker, without a basicMemberKind.
        internal static PawnKindDef MemberKind(FactionDef def)
        {
            if (def.basicMemberKind != null) return def.basicMemberKind.RaceProps.Humanlike ? def.basicMemberKind : null;
            if (def.pawnGroupMakers != null)
                foreach (PawnGroupMaker maker in def.pawnGroupMakers)
                    if (maker.kindDef == PawnGroupKindDefOf.Settlement && maker.options != null)
                        foreach (PawnGenOption option in maker.options)
                            if (option.kind?.RaceProps?.Humanlike == true) return option.kind;
            return null;
        }

        internal static bool Edge(Map map, IntVec3 cell) => cell.InBounds(map) && cell.OnEdge(map) && cell.Standable(map) && !cell.Fogged(map)
            && !cell.GetTerrain(map).dangerous && (map.TileInfo.AllowRoofedEdgeWalkIn || !cell.Roofed(map));
        private static bool ExitCells(Map map, Corpse body, Pawn actor, bool pair, out IntVec3 exit, out IntVec3 companion)
        {
            exit = companion = IntVec3.Invalid;
            float best = float.MaxValue;
            foreach (IntVec3 cell in CellRect.WholeMap(map).EdgeCells)
            {
                float distance = cell.DistanceToSquared(body.Position);
                if (distance >= best || !Edge(map,cell) || !map.reachability.CanReachColony(cell) ||
                    !map.reachability.CanReach(cell, body, PathEndMode.Touch, TraverseMode.NoPassClosedDoors, Danger.Some)
                    || actor != null && !actor.CanReach(cell,PathEndMode.OnCell,Danger.Some)) continue;
                if (pair)
                {
                    IntVec3 adjacent = IntVec3.Invalid;
                    foreach (IntVec3 offset in GenAdj.CardinalDirections)
                        if (Edge(map, cell + offset)) { adjacent = cell + offset; break; }
                    if (!adjacent.IsValid) continue;
                    companion = adjacent;
                }
                exit = cell;
                best = distance;
            }
            return exit.IsValid;
        }

        private static string Loose(Corpse body, Map map, Job own = null)
        {
            if (map == null || !map.CanEverExit || !map.Tile.Valid || !map.Tile.Layer.IsRootSurface || !map.IsPlayerHome || !Find.Maps.Contains(map)
                || map.Parent is not { Spawned: true } parent || parent.Map != map || parent.Tile != map.Tile
                || body?.Spawned != true || body.Map != map || body.Position.Fogged(map)) return Text("Loose");
            if (body.IsForbidden(Faction.OfPlayer)) return Text("Forbidden");
            if (map.physicalInteractionReservationManager.IsReserved(body)) return Text("Busy");
            foreach (var reservation in map.reservationManager.ReservationsReadOnly)
                if (reservation.Target.Thing == body && (own == null || reservation.Job != own)) return Text("Busy");
            return null;
        }

        private static Transition Dismissal(Lord lord)
        {
            if (lord?.LordJob is not LordJob_TradeWithColony || lord.Graph.StartingToil is not LordToil_Travel start) return null;
            Transition found = null;
            foreach (Transition t in lord.Graph.transitions)
            {
                if (t.target is not LordToil_ExitMapAndEscortCarriers || t.triggers is not [Trigger_Custom]) continue;
                if (found != null || t.sources.Count != 2 || !t.sources.Contains(start) || !t.sources.Contains(lord.CurLordToil)
                    || t.preActions is not [TransitionAction_Message] || t.postActions is not [TransitionAction_WakeAll, TransitionAction_EndAllJobs]) return null;
                if (!t.sources.Any(s => s.GetType().FullName == "RimWorld.LordToil_DefendTraderCaravan" &&
                    lord.Graph.transitions.Any(a => a.target == s && a.sources.Contains(start) && a.triggers is [Trigger_Memo]))) return null;
                found = t;
            }
            return found;
        }

        private static string InspectOffer(int recordId, int corpseId, int parentId, int traderId, out Offer offer)
        {
            offer = null;
            if (!Ready) return Text("Off");
            WarDeadRecord r = Comp.warDead.Find(a => a.id == recordId);
            if (r?.captive == true && !r.asked) return "LW_WarDead_CaptivePending".Translate().Resolve();
            if (r?.asked != true || WarDead.Validate(r) != null || WarDead.BodyOf(r) is not Corpse body || body.thingIDNumber != corpseId ||
                body.InnerPawn != r.pawn) return "LW_WarDead_Gone".Translate().Resolve();
            if (For(recordId) != null || ForBody(body) != null) return Text("Busy");
            Map map = body.Map;
            if (Loose(body,map) is string refused) return refused;
            if (map.Parent.ID != parentId || LivingWorldComponent.WorldObjectById(parentId) != map.Parent) return Text("Changed");
            bool kin = traderId == -1;
            Faction requester = Comp.FactionById(r.factionId);
            if (!Valid(requester)) return Text("NoTown");
            Settlement town = Find.WorldObjects.Settlements.Where(s => s.Faction == requester && s.Tile.Layer == map.Tile.Layer && WarDead.AcceptsAt(r,s))
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(map.Tile,s.Tile)).ThenBy(s => s.ID).FirstOrDefault();
            if (town == null) return Text("NoTown");
            float kg = body.GetStatValue(StatDefOf.Mass);
            if (!float.IsFinite(kg) || kg <= 0f) return Text("Unsupported");
            Pawn trader = kin ? null : LocalPawn(map,traderId);
            Lord lord = trader?.GetLord();
            IncidentContext ctx = Bridge.ContextOf(lord);
            Faction carrier = kin ? requester : trader?.Faction;
            Settlement origin = kin ? town : LivingWorldComponent.WorldObjectById(ctx?.originId ?? -1) as Settlement;
            if (!kin && (trader == null || lord == null || lord.faction != carrier || lord.Map != map || !map.lordManager.lords.Contains(lord)
                || ctx?.kind != ContextKind.Trade || !Bridge.Linked(ctx, carrier)
                || !Mobile(trader,map) || !trader.RaceProps.Humanlike || !trader.Awake() || !trader.CanTradeNow || trader.mindState.traderDismissed
                || trader.TraderKind?.tradeCurrency != TradeCurrency.Silver || carrier.def.caravanTraderKinds?.Contains(trader.TraderKind) != true
                || TraderCaravanUtility.FindTrader(lord) != trader)) return Text("NoTrader");
            if (!Relations(requester,carrier,kin)) return Text(kin ? "Peace" : "Enemy");
            PartyKindDef kind = kin ? LWPartyDefOf.LW_KinCollection : LWPartyDefOf.LW_Merchants;
            if (!PartyBudget.CanMake(kind) || !Bridge.PartiesAllowed(carrier)) return Text("Cap");
            if (kin)
            {
                if (MemberKind(carrier.def) == null) return Text("Unsupported");
            }
            else
            {
                if (Dismissal(lord) == null) return Text("Unsupported");
                if (!map.mapPawns.FreeColonistsSpawned.Any(p => Mobile(p,map) && p.Awake() && p.skills?.GetSkill(SkillDefOf.Social).TotallyDisabled == false
                    && p.CanReach(trader,PathEndMode.OnCell,Danger.Deadly) && p.CanTradeWith(carrier,trader.TraderKind).Accepted)) return Text("Negotiator");
                if (!CanCarry(trader,body) || !trader.CanReach(body,PathEndMode.Touch,Danger.Some)) return Text("NoPath");
                float free = 0;
                foreach (Pawn member in lord.ownedPawns)
                {
                    if (Member(member) != null || !Mobile(member,map)) return Text("Busy");
                    free += Free(member,body);
                }
                if (!float.IsFinite(free) || free < kg) return Text("NoSpace",kg.ToString("F1").Named("KG"), free.ToString("F1").Named("FREE"));
            }
            if (!ExitCells(map,body,trader,kin,out _,out _)) return Text("NoPath");
            var terms = new CourierQuote(kin ? ReturnMode.Kin : ReturnMode.Courier, recordId,corpseId,parentId,map.uniqueID,origin.ID,town.ID,
                carrier.loadID,lord?.loadID ?? -1,ctx?.id ?? -1,traderId,trader?.TraderKind.defName,body.Position,kg,0,0,0,0,r.deadlineTick,0);
            offer = new Offer(terms,map.Tile,town.Tile,kind.ticksPerTile,LivingWorldMod.RemovalRevision,
                lord == null ? Array.Empty<int>() : lord.ownedPawns.Select(p => p.thingIDNumber).OrderBy(id => id).ToArray());
            return null;
        }

        internal static int Price(int edges, float kg)
        {
            double price = Tuning.T.courierBaseSilver + Math.Ceiling(edges * (double)kg * Tuning.T.courierSilverPerLoadTile / 35);
            return edges > 0 && kg > 0 && price is > 0 and <= int.MaxValue ? (int)price : -1;
        }

        private static string Calculate(Offer input, CourierQuote? accepted, out CourierQuote result)
        {
            result = default;
            CourierQuote q = input.Terms;
            bool kin = q.Mode == ReturnMode.Kin;
            Calculation prior = pending;
            pending = null;
            if (prior != null && (prior.Accepted != accepted || !prior.Input.Matches(input) || Now - prior.Start > 250))
            {
                if (accepted != null && prior.Accepted == accepted) return Text("Changed");
                prior = null;
            }
            int start = prior?.Start ?? Now, edges = prior?.Edges ?? 0, travel = prior?.Travel ?? 0, approach = 0;
            bool deferred;
            if (accepted is CourierQuote same && same.Tick == Now)
            {
                travel = same.TravelTicks;
                approach = same.ApproachTicks;
                edges = same.Edges;
            }
            else if (travel == 0 && !WorldParty.TryQuoteLeg(input.From,input.To,input.Pace,out edges,out travel,out deferred)
                || kin && !WorldParty.TryQuoteLeg(input.To,input.From,input.Pace,out _,out approach,out deferred))
            {
                if (!deferred) return Text("NoPath");
                pending = new Calculation(input,accepted,start,edges,travel);
                return Text("Retry");
            }
            int fee = kin ? 0 : Price(edges,q.Kg);
            if (fee < 0) return Text("Unsupported");
            if ((long)Now + travel + approach > q.DeadlineTick) return Text("NoTime");
            if (!kin)
            {
                int have = Demands.ColonySilver((LivingWorldComponent.WorldObjectById(q.ParentId) as MapParent).Map);
                if (have < fee) return Text("NoSilver",fee.Named("FEE"),have.Named("HAVE"));
            }
            result = q with { Edges = edges, ApproachTicks = approach, TravelTicks = travel, Fee = fee, Tick = Now };
            return null;
        }

        internal static bool TryQuote(int recordId, int corpseId, int mapParentId, int traderId, out CourierQuote quote, out string refusal)
        {
            quote = default;
            if (booking) { refusal = Text("Busy"); return false; }
            // Only a successful new quote can replace a dialog's consent.
            refusal = InspectOffer(recordId,corpseId,mapParentId,traderId,out Offer input);
            if (refusal != null) { pending = null; return false; }
            refusal = Calculate(input,null,out quote);
            if (refusal != null) return false;
            consent = input with { Terms = quote };
            return true;
        }

        internal static bool Confirm(in CourierQuote quote)
        {
            if (booking || consent == null || consent.Terms != quote) return false;
            booking = true;
            try
            {
                string refusal = InspectOffer(quote.RecordId,quote.CorpseId,quote.ParentId,quote.TraderId,out Offer input);
                if (refusal == null && !consent.Matches(input with { Terms = input.Terms with
                    { Tick = quote.Tick, Fee = quote.Fee, TravelTicks = quote.TravelTicks, ApproachTicks = quote.ApproachTicks, Edges = quote.Edges } }))
                    refusal = Text("Changed");
                CourierQuote checkedQuote = default;
                if (refusal == null) refusal = Calculate(input,quote,out checkedQuote);
                if (refusal == null && (checkedQuote with { Tick = quote.Tick }) == quote &&
                    InspectOffer(quote.RecordId,quote.CorpseId,quote.ParentId,quote.TraderId,out Offer last) == null && input.Matches(last))
                {
                    Decline();
                    return Launch(quote,input.Roster);
                }
                if (pending?.Accepted != quote || refusal != Text("Retry")) Decline();
                MessageLines.Send(refusal ?? Text("Changed"),MessageTypeDefOf.RejectInput,historical:false);
                return false;
            }
            finally { booking = false; }
        }

        internal static void Retry(int recordId)
        {
            if (!Retrying(recordId)) { Decline(); return; }
            if (pending.Accepted is CourierQuote approved) Confirm(approved);
            else CourierOffers.Quote(pending.Input.Terms);
        }
    }
}
