using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Where a guest heir stands. Saved by name, append only.</summary>
    public enum WardState : byte { Offered, Coming, Staying, GoingHome }

    /// <summary>The heir of a ruling house who lives with the colony for a season. It goes when he is home again, or no longer the colony's or the house's.</summary>
    public class WardRecord : IExposable
    {
        public int id = -1;
        /// <summary>The house: its record, its surname (the record goes when the house falls) and the people it rules.</summary>
        public int houseId = -1;
        public string house;
        public int factionId = -1;
        public int figureId = -1;
        public Pawn pawn;
        public WardState state;
        /// <summary>The group on the road for him; -1: none.</summary>
        public int partyId = -1;
        /// <summary>Offered: when the letter lapses. Staying: when riders set out for him.</summary>
        public int untilTick = -1;
        /// <summary>The ruler is gone and he is to follow: another holds the seat until he is home.</summary>
        public bool called;
        /// <summary>As he was when he fell: the game clears both before it says that he died.</summary>
        [Unsaved] internal bool raging, held;
        internal int downingInjuryId = -1;
        /// <summary>He broke out of the colony's prison or chains: nobody sent him home.</summary>
        internal bool fled;
        /// <summary>The faith he came with (<see cref="Faiths.KeyOf"/>), or has while he is only asked for; null in an older save.</summary>
        internal string faith;
        [Unsaved] internal int warnedOutpost = -1;
        /// <summary>The colony was told that no riders can come for now; cleared when some set out.</summary>
        internal bool warnedRiders;

        /// <summary>He is on the road or with the colony, alive and its own while he stays, or of his own people again until the daily step sees it: his house counts him although he is not at home. What an expansion made of him it does not.</summary>
        internal bool Away => state != WardState.Offered && pawn is { Dead: false, Discarded: false, Destroyed: false }
            && !pawn.IsMutant && (state != WardState.Staying || pawn.Faction is { } owner && (owner.IsPlayer || owner.loadID == factionId));

        internal bool MayTravel => Away && (state == WardState.Coming
            ? !called && pawn.Faction?.loadID == factionId
            : state == WardState.Staying && pawn.Faction == Faction.OfPlayer);

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id", -1);
            Scribe_Values.Look(ref houseId, "houseId", -1);
            Scribe_Values.Look(ref house, "house");
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref figureId, "figure", -1);
            Scribe_References.Look(ref pawn, "pawn");
            Scribe_Values.Look(ref state, "state");
            Scribe_Values.Look(ref partyId, "party", -1);
            Scribe_Values.Look(ref untilTick, "until", -1);
            Scribe_Values.Look(ref called, "called");
            Scribe_Values.Look(ref downingInjuryId, "downingInjuryId", -1);
            Scribe_Values.Look(ref fled, "lw_fled");
            Scribe_Values.Look(ref faith, "lw_faith");
            Scribe_Values.Look(ref warnedRiders, "warnedRiders");
        }
    }

    /// <summary>
    /// The guest heir: an ordinary colonist while he stays, and still the heir of his house. His figure stays Active all the while, so he is
    /// neither pruned nor replaced, and nothing of the colony's rules for foreign figures touches him.
    /// A group of his people (<see cref="LWPartyDefOf.LW_HeirRiders"/>) brings him, waits at the door while there is danger, and comes for him when the season is over.
    /// </summary>
    public static class Wards
    {
        /// <summary>A season.</summary>
        internal const int StayTicks = GenDate.TicksPerQuadrum;
        private const int AnswerTicks = 3 * GenDate.TicksPerDay, RetryTicks = 5 * GenDate.TicksPerDay;
        private const int FirstDay = 30, MinGoodwill = 40, MaxGift = 300, MinGift = 50;
        private const float MaxTiles = 40f, GiftShare = 0.2f;
        internal const int BlameGoodwill = -50;
        internal const float BlameGrudge = 40f;
        private const int AskSeed = 0x4c575744;

        private static int Now => Find.TickManager.TicksGame;

        /// <summary>A house may ask. Off with the known people or the world's groups: an open offer is withdrawn, whatever is under way runs to its end.</summary>
        internal static bool Active => LivingWorldMod.Settings is { figures: true, worldParties: true } && Hostages.EntryAllowed;

        internal static bool Is(WorldParty p) => p?.kind != null && p.kind == LWPartyDefOf.LW_HeirRiders;

        private static WardRecord RecordOf(WorldParty p) =>
            Is(p) ? LivingWorldComponent.Instance?.lw_ward?.Find(w => w.id == p.recordId && w.partyId == p.ID) : null;

        private static WorldParty PartyOf(WardRecord w)
        {
            if (w.partyId < 0) return null;
            foreach (WorldParty p in WorldParty.All)
                if (!p.Destroyed && p.ID == w.partyId && Is(p)) return p;
            return null;
        }

        private static WardRecord Of(LivingWorldComponent comp, Pawn p)
        {
            if (p == null || comp?.lw_ward == null) return null;
            foreach (WardRecord ward in comp.lw_ward)
                if (ward.pawn == p) return ward;
            return null;
        }

        /// <summary>The guest heir on the road or with the colony. What happens to him is this record's matter, not that of a foreign figure.</summary>
        internal static bool IsGuest(Pawn p) => Of(LivingWorldComponent.Instance, p) is { state: not WardState.Offered };

        internal static bool IsHeirOf(LivingWorldComponent comp, Pawn p, HouseRecord house) =>
            Of(comp, p) is { state: not WardState.Offered } w && w.houseId == house.id;

        /// <summary>The heir of this house is on the road or with the colony; he stays the heir, of whatever people or surname he is meanwhile.</summary>
        internal static bool HeirAway(LivingWorldComponent comp, HouseRecord house) =>
            comp?.lw_ward?.Exists(w => w.houseId == house.id && w.figureId == house.heirId && w.Away) == true;

        /// <summary>As <see cref="HeirAway"/>, and he lives with the colony now.</summary>
        internal static bool HeirStays(LivingWorldComponent comp, HouseRecord house) =>
            comp?.lw_ward?.Exists(w => w.houseId == house.id && w.figureId == house.heirId && w.Away && w.state == WardState.Staying) == true;

        internal static void DailyStep(LivingWorldComponent comp)
        {
            if (comp == null || comp.preparedForRemoval || SimClock.InHistory || Tuning.Inert || !LivingWorldStartup.SimulationReady) return;
            if (comp.lw_ward != null)
                foreach (WardRecord w in comp.lw_ward.ToArray()) Step(comp, w);
            TryAsk(comp);
        }

        private static void Step(LivingWorldComponent comp, WardRecord w)
        {
            HouseRecord house = Houses.ById(comp, w.houseId, deposed: true); // a house deposed today may split away tomorrow, and he with it
            if (house?.heirId != w.figureId) house = null;
            WorldParty party = PartyOf(w);
            switch (w.state)
            {
                case WardState.Offered:
                    if (Now >= w.untilTick || OfferHome(comp, w) == null) Withdraw(comp, w);
                    return;
                case WardState.Coming:
                    if (party == null) End(comp, w);
                    else if (house == null || !w.MayTravel || party.Faction.HostileTo(Faction.OfPlayer)) CannotGoOn(party);
                    return;
                case WardState.GoingHome:
                    if (party != null) return;
                    if (w.called) Rule(comp, w);
                    else End(comp, w);
                    return;
            }
            if (w.pawn is not { Dead: false, Discarded: false, Destroyed: false })
            {
                if (party != null) TurnHome(party);
                End(comp, w);
                return;
            }
            if (house != null)
            {
                w.factionId = house.factionId;
                if (Figures.ById(w.figureId) is { } heir) heir.factionId = house.factionId;
            }
            Faction captor = Captor(w.pawn);
            if (!w.pawn.IsMutant && house != null && comp.FactionById(w.factionId) is { } people && (w.pawn.Faction == people || captor == people || captor == null && RanOff(w.pawn)))
                CameBack(comp, w, house, people);
            else if (!w.MayTravel)
            {
                if (party != null) TurnHome(party);
                Lose(comp, w);
            }
            else if (house == null) StayForGood(comp, w, captor == null);
            else if (captor != null)
            {
                if (w.called) Lose(comp, w); // a house without a ruler does not wait for a captive
                else if (party != null) CannotGoOn(party);
            }
            else if (party == null && Now >= w.untilTick) SendRiders(comp, w, house);
        }

        // ---- The offer ----

        /// <summary>One day a year, the same for the same world, a friendly house in reach may ask; nobody asks in the colony's first weeks.</summary>
        private static void TryAsk(LivingWorldComponent comp)
        {
            if (!Active || comp.lw_ward is { Count: > 0 } || !comp.HasIds(2) || LWLetterDefOf.LW_WardOffer == null) return;
            int day = GenDate.DaysPassed, seed = Gen.HashCombineInt(Gen.HashCombineInt(Find.World.info.Seed, AskSeed), day / GenDate.DaysPerYear);
            if (day < FirstDay || day % GenDate.DaysPerYear != Rand.RangeSeeded(0, GenDate.DaysPerYear, seed)) return;
            var houses = new List<HouseRecord>();
            foreach (FactionState fs in comp.factionStates)
                if (Houses.For(fs) is { } house && CanAsk(comp, house) && fs.faction.PlayerGoodwill >= MinGoodwill) houses.Add(house);
            if (houses.Count > 0) Ask(comp, houses[Rand.RangeSeeded(0, houses.Count, seed ^ day)]);
        }

        /// <summary>The house rules a people at peace with the colony, from a town in reach, has its heir at home, and has not sent one here before.</summary>
        internal static bool CanAsk(LivingWorldComponent comp, HouseRecord house) => HostHome(comp, house) != null;

        private static Map HostHome(LivingWorldComponent comp, HouseRecord house)
        {
            if (!house.Alive(comp) || !PartyBudget.CanMake(LWPartyDefOf.LW_HeirRiders)) return null;
            Faction people = comp.FactionById(house.factionId);
            if (people.leader == null || people.def.permanentEnemy || !people.HasGoodwill || people.HostileTo(Faction.OfPlayer)
                || comp.ExistingStateFor(people) is not { pendingNewHouse: false }) return null;
            if (comp.lw_ties?.Exists(t => t.kind == HouseTieKind.Raised && t.houseId == house.id) == true) return null;
            if (!Houses.HeirAlive(comp, house) || house.HeirFigure(comp) is not { Available: true, pawn: { Downed: false } heir }
                || heir == people.leader || !heir.DevelopmentalStage.Adult() || Invitations.QuestReserved(heir)) return null;
            return Neighbourhood.SettlementHome(home => SeatInReach(comp, house, home.Tile) is { } seat
                && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, seat.Tile) <= MaxTiles);
        }

        private static Settlement SeatInReach(LivingWorldComponent comp, HouseRecord house, PlanetTile from) =>
            Houses.SeatTown(comp, house) is { } seat && WorldParty.Owned(seat, seat.Faction) && seat.Tile.Layer == from.Layer
            && !Sickness.Shut(seat.GetComponent<CompSettlementLife>())
            && Find.WorldReachability.CanReach(from, seat.Tile) ? seat : null;

        internal static WardRecord Ask(LivingWorldComponent comp, HouseRecord house)
        {
            Figure heir = house.HeirFigure(comp);
            var w = new WardRecord
            {
                id = comp.NextId(), houseId = house.id, house = house.house, factionId = house.factionId, figureId = heir.id, pawn = heir.pawn, untilTick = Now + AnswerTicks,
                faith = Faiths.KeyOf(heir.pawn.Ideo),
            };
            comp.lw_ward ??= new List<WardRecord>();
            comp.lw_ward.Add(w);
            var letter = (ChoiceLetter_WardOffer)LetterMaker.MakeLetter(LWLetterDefOf.LW_WardOffer);
            letter.wardId = w.id;
            letter.Label = "LW_Ward_OfferLabel".Translate(w.house.Named("HOUSE"));
            letter.Text = "LW_Ward_OfferText".Translate(house.Lord(comp).Named("LORD"), heir.pawn.Name.ToStringFull.Named("FULL"), heir.pawn.LabelShort.Named("HEIR"),
                (Houses.SeatTown(comp, house)?.Label ?? "?").Named("SEAT"));
            letter.lookTargets = Houses.SeatTown(comp, house) is { } seat ? new LookTargets(seat) : LookTargets.Invalid;
            letter.relatedFaction = comp.FactionById(house.factionId);
            letter.StartTimeout(AnswerTicks);
            Find.LetterStack.ReceiveLetter(letter);
            return w;
        }

        /// <summary>The offer with this id while it waits for an answer.</summary>
        internal static WardRecord OfferOf(int id) => LivingWorldComponent.Instance?.lw_ward?.Find(w => w.id == id && w.state == WardState.Offered);

        private static Map OfferHome(LivingWorldComponent comp, WardRecord w) =>
            Active && Houses.ById(comp, w.houseId) is { } house && house.heirId == w.figureId ? HostHome(comp, house) : null;

        internal static void Accept(int id)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (OfferOf(id) is not { } w) return;
            if (OfferHome(comp, w) is Map home && SetOut(comp, w, home)) RemoveLetter(w);
            else
            {
                Withdraw(comp, w);
                MessageLines.Send("LW_Audit_Moot".Translate(), MessageTypeDefOf.RejectInput, historical: false);
            }
        }

        internal static void Decline(int id)
        {
            if (OfferOf(id) is { } w) Withdraw(LivingWorldComponent.Instance, w);
        }

        private static void Withdraw(LivingWorldComponent comp, WardRecord w)
        {
            End(comp, w);
            RemoveLetter(w);
        }

        private static void RemoveLetter(WardRecord w)
        {
            foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                if (l is ChoiceLetter_WardOffer offer && offer.wardId == w.id) Find.LetterStack.RemoveLetter(l);
        }

        // ---- The road ----

        private static NamedArgument HeirArg(WardRecord w) => w.pawn.LabelShort.Named("HEIR");

        /// <summary>The seat of the house today: the town the riders came from may have changed hands since.</summary>
        private static string TownOf(WorldParty p) =>
            (LivingWorldComponent.Instance is { } comp && RecordOf(p) is { } w && Houses.ById(comp, w.houseId) is { } house ? Houses.SeatTown(comp, house)?.Label : null)
            ?? p.Origin?.Label ?? p.originName ?? "?";

        private static void Tell(string key, WardRecord w, string seat, LookTargets at, MessageTypeDef type) =>
            MessageLines.Send(key.Translate(HeirArg(w), w.house.Named("HOUSE"), seat.Named("SEAT")).Resolve(), at, type);

        /// <summary>A group of the house for this record, from its seat; with <paramref name="homeward"/> it starts there, on the way back to the seat.</summary>
        private static WorldParty Launch(WardRecord w, Settlement seat, WorldObject goal, PlanetTile? homeward = null) =>
            WorldParty.Launch(LWPartyDefOf.LW_HeirRiders, seat.Faction, seat, goal, null, p =>
            {
                p.recordId = w.id;
                w.partyId = p.ID;
                if (homeward is not { } tile) return;
                p.Tile = tile;
                p.phase = PartyPhase.Returning;
            });

        private static bool SetOut(LivingWorldComponent comp, WardRecord w, Map home)
        {
            WorldParty party = null;
            try
            {
                Settlement seat = Houses.SeatTown(comp, Houses.ById(comp, w.houseId));
                party = Launch(w, seat, home.Parent);
                Find.WorldPawns.RemovePawn(w.pawn);
                if (party.Board(w.pawn))
                {
                    w.state = WardState.Coming;
                    Tell("LW_Ward_SetOut", w, seat.Label, party, MessageTypeDefOf.PositiveEvent);
                    return true;
                }
            }
            catch (Exception e) { LWLog.Warning("guest heir sets out: " + e); }
            party?.Disband();
            if (w.pawn is { Spawned: false, Dead: false, Discarded: false, holdingOwner: null } && !Find.WorldPawns.Contains(w.pawn)) Find.WorldPawns.PassToWorld(w.pawn);
            return false;
        }

        private static void SendRiders(LivingWorldComponent comp, WardRecord w, HouseRecord house)
        {
            if (w.pawn.MapHeld == null && OutpostsCompat.Holding(w.pawn) is { } outpost)
            {
                if (w.warnedOutpost != outpost.ID)
                {
                    Tell("LW_Ward_AtOutpost", w, outpost.Label, outpost, MessageTypeDefOf.NeutralEvent);
                    w.warnedOutpost = outpost.ID;
                }
                return;
            }
            w.warnedOutpost = -1;
            // Away with a caravan, at war or without a road there is nobody to fetch now: asked again tomorrow.
            if (w.pawn.MapHeld is not { } map || !Neighbourhood.OnSurface(map)) return;
            if (comp.FactionById(w.factionId).HostileTo(Faction.OfPlayer) || SeatInReach(comp, house, map.Tile) is not { } seat)
            {
                if (!w.warnedRiders) Tell("LW_Ward_NoRiders", w, "", w.pawn, MessageTypeDefOf.NeutralEvent);
                w.warnedRiders = true;
                return;
            }
            if (!PartyBudget.CanMake(LWPartyDefOf.LW_HeirRiders)) return;
            w.warnedRiders = false;
            WorldParty riders = Launch(w, seat, map.Parent);
            Tell(w.called ? "LW_Ward_Called" : "LW_Ward_RidersOut", w, seat.Label, new LookTargets(w.pawn, riders), MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>Asked on every tick at the colony's door; looks once an hour. The group itself is never done here: it waits or goes home.</summary>
        internal static void AtDoor(WorldParty p)
        {
            if (p.holdState == ArrivalHold.Waiting && Now < p.holdCheckTick) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            WardRecord w = RecordOf(p);
            Map map = Survivors.DoorMap(p);
            if (w == null || map == null || p.Faction.HostileTo(Faction.OfPlayer)
                || w.state == WardState.Coming && !w.MayTravel) CannotGoOn(p);
            else if (w.state == WardState.Coming) Enter(comp, w, p, map);
            else if (w.state == WardState.Staying && !w.MayTravel) Step(comp, w);
            else if (w.state == WardState.Staying) Fetch(comp, w, p, map);
            else TurnHome(p);
        }

        private static bool Danger(Map map, Faction people) => GenHostility.AnyHostileActiveThreatToPlayer(map) || people != null && ArrivalHolds.Blocked(map, people, out _);

        private static void Wait(WorldParty p)
        {
            if (p.holdState != ArrivalHold.Waiting)
            {
                p.holdState = ArrivalHold.Waiting;
                p.holdUntilTick = Now + ArrivalHolds.WaitTicks;
            }
            p.holdCheckTick = Now + ArrivalHolds.CheckTicks;
        }

        private static void Enter(LivingWorldComponent comp, WardRecord w, WorldParty p, Map map)
        {
            if (Danger(map, p.Faction))
            {
                Wait(p);
                return;
            }
            p.SnapshotArrival();
            p.Disembark(map, new[] { w.pawn });
            if (!w.pawn.Spawned || w.pawn.Map != map || !Join(w))
            {
                if (!p.Passengers.Contains(w.pawn)) p.Board(w.pawn);
                Wait(p);
                return;
            }
            Tell("LW_Ward_Arrived", w, TownOf(p), w.pawn, MessageTypeDefOf.PositiveEvent);
            TurnHome(p);
        }

        /// <summary>Riders take him along when he is there and fit and no enemy is about, also out of a cell or from slavery, and then without a gift. Else they wait a day, go home and come again later; nothing is lost.</summary>
        private static void Fetch(LivingWorldComponent comp, WardRecord w, WorldParty p, Map map)
        {
            if (Sickness.Shut(p.OwnedOrigin?.GetComponent<CompSettlementLife>())) { TurnHome(p); return; }
            bool held = w.pawn.IsPrisoner || w.pawn.IsSlave;
            bool canBoard = Unfit(w.pawn, map) == null && !Danger(map, p.Faction);
            if (canBoard) p.SnapshotArrival();
            if (canBoard && p.Board(w.pawn))
            {
                HandBack(comp, w);
                int silver = held ? 0 : Gift(comp, w, map);
                MessageLines.Send((held ? "LW_Ward_HomeHeld" : silver > 0 ? "LW_Ward_Home" : "LW_Ward_HomeNoGift").Translate(HeirArg(w), w.house.Named("HOUSE"), TownOf(p).Named("SEAT"), silver.Named("SILVER")).Resolve(),
                    p, MessageTypeDefOf.PositiveEvent);
                TurnHome(p);
                return;
            }
            if (p.holdState != ArrivalHold.Waiting) Tell("LW_Ward_Waiting", w, TownOf(p), new LookTargets(w.pawn, p), MessageTypeDefOf.NeutralEvent);
            else if (Now >= p.holdUntilTick)
            {
                Tell("LW_Ward_GaveUp", w, TownOf(p), p, MessageTypeDefOf.NeutralEvent);
                CannotGoOn(p);
                return;
            }
            Wait(p);
        }

        /// <summary>From the people's own treasury, as much as it can spare; none when the colony has no room for it.</summary>
        private static int Gift(LivingWorldComponent comp, WardRecord w, Map map)
        {
            if (comp.ExistingStateFor(comp.FactionById(w.factionId)) is not { } fs) return 0;
            int silver = Mathf.RoundToInt(Mathf.Min(MaxGift, fs.treasury * GiftShare) / 10f) * 10;
            if (silver < MinGift || !Commissions.PaySilver(map, silver)) return 0;
            fs.treasury -= silver;
            return silver;
        }

        /// <summary>The group cannot do what it set out for. An heir on the way goes back with it; riders come again after some days.</summary>
        internal static void CannotGoOn(WorldParty p)
        {
            WardRecord w = RecordOf(p);
            if (w?.state == WardState.Coming)
            {
                w.state = WardState.GoingHome;
                Tell("LW_Ward_TurnedBack", w, TownOf(p), p, MessageTypeDefOf.NeutralEvent);
            }
            else if (w?.state == WardState.Staying)
            {
                w.partyId = -1;
                w.untilTick = Now + RetryTicks;
            }
            TurnHome(p);
        }

        // TurnBack on a group already on its way home would disband it where it stands.
        private static void TurnHome(WorldParty p)
        {
            ArrivalHolds.Release(p);
            if (!p.Destroyed && p.phase == PartyPhase.Outbound) p.TurnBack();
        }

        /// <summary>The group is gone and whoever it carried is among the world's people again: he is home. Riders that never came are sent again.</summary>
        internal static void Notify_PartyRemoved(WorldParty p)
        {
            if (RecordOf(p) is not { } w) return;
            if (w.state != WardState.Staying && !w.called)
            {
                if (w.state == WardState.GoingHome) Preach(LivingWorldComponent.Instance, w);
                End(LivingWorldComponent.Instance, w);
                return;
            }
            w.partyId = -1;
            if (w.state != WardState.Staying) w.state = WardState.GoingHome; // home, and he takes the seat with the next daily step
        }

        // ---- Home early ----

        /// <summary>Why he cannot set out from this map now (a key), or null.</summary>
        private static string Unfit(Pawn p, Map map)
        {
            if (!p.Spawned || p.Map != map || !Neighbourhood.OnSurface(map)) return "LW_Ward_NotHere";
            if (p.Downed || p.InMentalState || p.Deathresting || InLabour(p) || Invitations.QuestReserved(p)) return "LW_Ward_NotFit";
            return PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.Any(c => c != p) ? null : "LW_Ward_Alone"; // the colony would end with him
        }

        private static bool InLabour(Pawn p) => ModsConfig.BiotechActive
            && (p.health.hediffSet.HasHediff(HediffDefOf.PregnancyLabor) || p.health.hediffSet.HasHediff(HediffDefOf.PregnancyLaborPushing));

        /// <summary>The player sends him home before the season is over: he sets out at once, with the riders if they are at the door. It costs nothing.</summary>
        internal static void SendHome(WardRecord w)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.lw_ward?.Contains(w) != true || w.state != WardState.Staying || !w.MayTravel) return;
            Pawn p = w.pawn;
            Map map = p.Map;
            Settlement seat = null;
            string why = Unfit(p, map);
            if (why == null && Danger(map, comp.FactionById(w.factionId))) why = "LW_Ward_Danger";
            if (why == null)
            {
                seat = Houses.ById(comp, w.houseId, deposed: true) is { } house ? SeatInReach(comp, house, map.Tile) : null;
                if (seat == null || !PartyBudget.CanMake(LWPartyDefOf.LW_HeirRiders)) why = "LW_Ward_NoWay";
            }
            WorldParty riders = PartyOf(w), party = null;
            if (why == null)
            {
                bool here = riders is { Holding: true } && riders.Tile == map.Tile;
                party = here ? riders : Launch(w, seat, seat, map.Tile);
                if (!party.Board(p))
                {
                    if (!here) party.Disband();
                    w.partyId = riders?.ID ?? -1;
                    why = "LW_Ward_NotFit";
                }
            }
            if (why != null)
            {
                MessageLines.Send(why.Translate(HeirArg(w)).Resolve(), p, MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            HandBack(comp, w);
            Tell("LW_Ward_SentHome", w, TownOf(party), party, MessageTypeDefOf.NeutralEvent);
            if (riders != null) TurnHome(riders);
        }

        /// <summary>The command on the guest heir; null for anyone else.</summary>
        internal static Command Button(Pawn p)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.lw_ward is not { Count: > 0 } || comp.preparedForRemoval || Of(comp, p) is not { state: WardState.Staying } w) return null;
            return new Command_Action
            {
                defaultLabel = "LW_Ward_Send".Translate(HeirArg(w)),
                defaultDesc = "LW_Ward_SendDesc".Translate(HeirArg(w)),
                icon = LWIcons.BringHome,
                action = () => Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("LW_Ward_SendConfirm".Translate(HeirArg(w)), () => SendHome(w))),
            };
        }

        // ---- What is said of him ----

        /// <summary>The line on the guest heir, null for anyone else.</summary>
        internal static string PawnLine(LivingWorldComponent comp, Pawn p)
        {
            if (Of(comp, p) is not { state: WardState.Staying } w || Houses.ById(comp, w.houseId) is not { } house || Houses.SeatTown(comp, house) is not { } seat) return null;
            return "LW_Ward_Pawn".Translate(HeirArg(w), w.house.Named("HOUSE"), seat.Label.Named("SEAT")).Resolve();
        }

        /// <summary>What the group waits for at the colony's door; null when it does not wait.</summary>
        internal static string DoorLine(WorldParty p)
        {
            if (p.holdState != ArrivalHold.Waiting || RecordOf(p) is not { } w) return null;
            return (w.state == WardState.Coming ? "LW_Ward_DoorComing" : "LW_Ward_Waiting").Translate(HeirArg(w), w.house.Named("HOUSE"), TownOf(p).Named("SEAT")).Resolve();
        }

        /// <summary>When a waiting group goes home; -1 when it waits as long as it must.</summary>
        internal static int DoorUntil(WorldParty p) => RecordOf(p)?.state == WardState.Staying ? p.holdUntilTick : -1;

        internal static string InspectLine(WorldParty p)
        {
            if (DoorLine(p) is { } door) return door;
            if (RecordOf(p) is not { } w) return null;
            string key = w.state switch
            {
                WardState.Coming => "LW_Ward_RoadComing",
                WardState.Staying => "LW_Ward_RoadFetch",
                _ => "LW_Ward_RoadHome",
            };
            return key.Translate(HeirArg(w), w.house.Named("HOUSE"), TownOf(p).Named("SEAT")).Resolve();
        }

        // ---- The stay ----

        /// <summary>He stands on the colony's map and becomes one of its own for the season. False when the game did not let him join.</summary>
        internal static bool Join(WardRecord w)
        {
            WardState before = w.state;
            string faith = Faiths.KeyOf(w.pawn.Ideo);
            w.state = WardState.Staying; // first: the hooks on his change of people ask the record
            if (w.pawn.Faction != Faction.OfPlayer) Roots.RecruitSurvivor(w.pawn); // as for a survivor, no home town is guessed and no parent made
            if (w.pawn.Faction != Faction.OfPlayer)
            {
                w.state = before;
                return false;
            }
            w.partyId = -1;
            w.untilTick = w.called ? Now : Now + StayTicks;
            w.faith = faith;
            return true;
        }

        /// <summary>He leaves the colony and is of his own people again, an active heir as before, and the house remembers where he lived.</summary>
        internal static void HandBack(LivingWorldComponent comp, WardRecord w)
        {
            Pawn p = w.pawn;
            Faction people = comp.FactionById(w.factionId);
            w.state = WardState.GoingHome;
            p.ownership?.UnclaimAll();
            if (people != null && p.Faction != people) p.SetFaction(people);
            if (people?.leader?.kindDef is { } kind) p.ChangeKind(kind); // joining made him the colony's kind; an heir is of the ruler's
            if (p.Name is NameTriple { IsValid: true } name && name.Last != w.house) // married here, perhaps
            {
                string nick = name.Nick == name.Last ? w.house : name.Nick == name.First ? null : name.Nick;
                p.Name = new NameTriple(name.First, nick, w.house);
            }
            if (Figures.ById(w.figureId) is { } heir)
            {
                heir.status = FigureStatus.Active;
                heir.factionId = w.factionId;
                heir.name = p.Name?.ToStringFull ?? heir.name;
                heir.visits++;
                heir.lastColonyVisitAbs = SimClock.TicksAbs;
                if (heir.firstColonyVisitAbs < 0) heir.firstColonyVisitAbs = heir.lastColonyVisitAbs;
                Figures.ResetCache();
            }
            if (Houses.ById(comp, w.houseId, deposed: true) is { } house) Oaths.Raise(comp, p, house);
        }

        /// <summary>The house has no seat any more: there is nobody to go back to, and he is a colonist like any other. Nothing is said while raiders hold him.</summary>
        private static void StayForGood(LivingWorldComponent comp, WardRecord w, bool here)
        {
            if (Figures.ById(w.figureId) is { } heir) heir.status = FigureStatus.Joined;
            End(comp, w);
            if (here) MessageLines.Send("LW_Ward_HouseGone".Translate(w.house.Named("HOUSE"), w.pawn.LabelShort.Named("HEIR")).Resolve(), w.pawn, MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>The record is over. Whoever held the seat for him keeps it, and the succession that waited is decided now.</summary>
        internal static void End(LivingWorldComponent comp, WardRecord w)
        {
            comp.lw_ward?.Remove(w);
            if (!w.called) return;
            w.called = false;
            if (Houses.ById(comp, w.houseId) is not { } house || comp.ExistingStateFor(comp.FactionById(house.factionId)) is not { faction: { leader: { } steward } } fs) return;
            fs.houseLeaderId = -1;
            Rulers.Succeed(fs, steward, succession: true, knownBefore: true);
        }

        // ---- Lost, or home by another way ----

        /// <summary>The people whose raiders carried him off, or null.</summary>
        private static Faction Captor(Pawn p) => Find.FactionManager.AllFactionsListForReading.Find(f => f.kidnapped.KidnappedPawnsListForReading.Contains(p));

        /// <summary>Still the colony's by name, but in no group or map of it any more. Whoever walks off the map is seen earlier, by <see cref="Notify_PassingToWorld"/>.</summary>
        private static bool RanOff(Pawn p) => p.Faction == Faction.OfPlayer && p.IsWorldPawn() && !p.IsCaravanMember()
            && !PawnUtility.IsTravelingInTransportPodWorldObject(p) && !p.teleporting && !p.IsBorrowedByAnyFaction() && !Invitations.QuestReserved(p);

        /// <summary>The colony's guest is about to be nobody's in the world: escaped, run away, or left behind on a map that closed. The game gives such a colonist
        /// a random people at once; he goes to his own, and the daily step tells of it.</summary>
        internal static void Notify_PassingToWorld(Pawn p)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (Of(comp, p) is not { state: WardState.Staying, Away: true } w || p.Faction != Faction.OfPlayer || Find.WorldPawns.GetSituation(p) != WorldPawnSituation.Free
                || Houses.ById(comp, w.houseId, deposed: true) is not { } house || house.heirId != w.figureId || comp.FactionById(house.factionId) is not { } people) return;
            w.factionId = house.factionId;
            w.fled = Leavers.Held(p);
            p.SetFaction(people);
        }

        /// <summary>Home without the riders: he ran off, was handed to his own people, or they carried him off themselves.</summary>
        private static void CameBack(LivingWorldComponent comp, WardRecord w, HouseRecord house, Faction people)
        {
            if (people.kidnapped.KidnappedPawnsListForReading.Contains(w.pawn)) people.kidnapped.RemoveKidnappedPawn(w.pawn);
            WorldParty riders = PartyOf(w);
            w.fled |= RanOff(w.pawn) && Leavers.Held(w.pawn);
            HandBack(comp, w);
            w.partyId = -1;
            if (riders != null) TurnHome(riders);
            Tell("LW_Ward_Back", w, Houses.SeatTown(comp, house)?.Label ?? people.Name, LookTargets.Invalid, MessageTypeDefOf.NeutralEvent);
            if (w.called) return; // counted as the ruler, by Rule
            Preach(comp, w);
            End(comp, w);
        }

        /// <summary>Home at the seat of the house, perhaps with the colony's ideoligion.</summary>
        private static void Preach(LivingWorldComponent comp, WardRecord w)
        {
            if (!w.fled && Houses.ById(comp, w.houseId, deposed: true) is { } house && w.pawn is { } heir && heir.Faction?.loadID == house.factionId)
                FaithSpread.CameHome(heir, Houses.SeatTown(comp, house), since: 0, w.faith);
        }

        /// <summary>The colony sells or gives him away to others: the house blames it as for a deliberate killing.</summary>
        internal static void Notify_Sold(Pawn p, Faction buyer)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (Of(comp, p) is not { state: WardState.Staying } w || comp.FactionById(w.factionId) is not { defeated: false } people || buyer == people) return;
            Withdraw(comp, w);
            people.TryAffectGoodwillWith(Faction.OfPlayer, BlameGoodwill, reason: LWHistoryDefOf.LW_SoldOurHeir);
            Diplomacy.AddGrudge(comp.StateFor(people), Faction.OfPlayer, BlameGrudge, "LW_Grudge_SoldHeir".Translate(p.LabelShort, w.house).Resolve());
            Tell("LW_Ward_Sold", w, "", LookTargets.Invalid, MessageTypeDefOf.NegativeEvent);
        }

        /// <summary>Banished, of another people now, or no longer human: the house takes another heir. It costs nothing.</summary>
        private static void Lose(LivingWorldComponent comp, WardRecord w)
        {
            bool rules = Houses.ById(comp, w.houseId, deposed: true) != null;
            End(comp, w);
            if (rules) Tell("LW_Ward_Lost", w, "", w.pawn, MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>Raiders carried him off. The game tells of it; this says what the house makes of it. The record stays: he may be ransomed.</summary>
        internal static void Notify_Kidnapped(Pawn p, Faction captor)
        {
            if (Of(LivingWorldComponent.Instance, p) is { state: WardState.Staying } w && captor != null && captor.loadID != w.factionId && Captor(p) == captor)
                Tell("LW_Ward_Taken", w, "", LookTargets.Invalid, MessageTypeDefOf.NeutralEvent);
        }

        // ---- The ruler is gone ----

        /// <summary>The game chose a new leader while the heir is away: that one only holds the seat, and the heir is called home. False when no heir can be called.</summary>
        internal static bool HoldSeat(FactionState fs)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.lw_ward is not { Count: > 0 } || fs.faction?.leader is not { } steward || Houses.For(fs) is not { } house
                || comp.lw_ward.Find(r => r.houseId == house.id && r.figureId == house.heirId && r.Away) is not { } w) return false;
            if (w.state == WardState.Staying && Captor(w.pawn) != null)
            {
                Lose(comp, w);
                return false;
            }
            if (RememberMeCompat.Returned(steward)) // they rule in their own right
            {
                w.called = false;
                return false;
            }
            w.called = true;
            if (w.state == WardState.Staying) w.untilTick = Now;
            fs.houseLeaderId = steward.thingIDNumber; // else the daily look at the rulers takes this for the succession
            return true;
        }

        /// <summary>The heir for whom another holds the seat of this people, or null.</summary>
        internal static Pawn CalledHeir(FactionState fs) => LivingWorldComponent.Instance?.lw_ward?.Find(w => w.called && w.houseId == fs.lw_houseId)?.pawn;

        /// <summary>He is home, and the seat is his. One succession, told here: the daily look at the rulers finds nothing new and no second split can follow.</summary>
        private static void Rule(LivingWorldComponent comp, WardRecord w)
        {
            if (Houses.ById(comp, w.houseId) is { } house && comp.FactionById(house.factionId) is { } people && w.Away && w.pawn is { } heir
                && heir.Faction == people && comp.ExistingStateFor(people) is { } fs)
            {
                Pawn steward = people.leader;
                // Royal Ascent replaces the leader only until acceptance. Retry after the visit.
                if (steward != null && steward != heir && steward.IsQuestLodger()) return;
                w.called = false;
                Houses.Crown(people, heir);
                if (steward != null && steward != heir)
                    QuestUtility.SendQuestTargetSignals(steward.questTags, "NoLongerFactionLeader", steward.Named("SUBJECT"), heir.Named("NEWFACTIONLEADER"));
                Rulers.Succeed(fs, heir, succession: true);
                fs.lastLeaderThingId = heir.thingIDNumber;
                fs.lastLeaderName = heir.Name?.ToStringFull;
                Preach(comp, w);
                Record(comp, LWChronicleDefOf.LW_GuestHeirRules, w, people, silent: true);
                Tell("LW_Ward_Rules", w, Houses.SeatTown(comp, house)?.Label ?? people.Name, LookTargets.Invalid, MessageTypeDefOf.PositiveEvent);
            }
            End(comp, w);
        }

        /// <summary>A new ruler, found by the daily look at the rulers. An heir who once lived here and followed from home is told of here; one called home by <see cref="Rule"/>.</summary>
        internal static void Notify_Succession(LivingWorldComponent comp, FactionState fs)
        {
            if (!Oaths.RaisedRuler(comp, fs)) return;
            Settlement seat = SettlementOps.CapitalOf(fs.faction);
            MessageLines.Send("LW_Ward_RulesLater".Translate(fs.faction.leader.LabelShort.Named("HEIR"), fs.faction.Name.Named("FACTION")).Resolve(),
                seat != null ? new LookTargets(seat) : LookTargets.Invalid, MessageTypeDefOf.PositiveEvent);
        }

        // ---- His death ----

        private static void Record(LivingWorldComponent comp, ChronicleEventDef def, WardRecord w, Faction people, bool silent)
        {
            ChronicleEntry e = comp.chronicle.Record(def, def.text.Formatted((w.pawn.Name?.ToStringFull ?? w.pawn.LabelShort).Named("NAME"), w.house.Named("HOUSE"),
                people.Name.Named("FACTION")).Resolve(), people, Faction.OfPlayer, silent: silent);
            Figures.AddDeed(Figures.ById(w.figureId), e);
        }

        /// <summary>He is about to die or to be downed: what the game forgets on the way.</summary>
        internal static void Notify_Falling(Pawn p, int? downingInjuryId = null)
        {
            if (Of(LivingWorldComponent.Instance, p) is not { } w) return;
            if (downingInjuryId.HasValue) w.downingInjuryId = downingInjuryId.Value;
            w.raging = p.InAggroMentalState;
            w.held = p.IsPrisonerOfColony || p.IsSlaveOfColony;
        }

        /// <summary>The surgeon takes a healthy part of him: if he dies of that now, it is the colony's doing.</summary>
        internal static Pawn Harvested;

        /// <summary>One of the colony struck him on purpose. Not: a shot meant for another, an explosion, a blow in a rage or a brawl, or one against him while he raged. True for anyone who is no guest.</summary>
        internal static bool Struck(Pawn p, DamageInfo? dinfo)
        {
            if (Of(LivingWorldComponent.Instance, p) is not { state: WardState.Staying } w) return true;
            if (dinfo is not { } blow || blow.Instigator is not { } by || by == p || by.Faction != Faction.OfPlayer || w.raging || by is Pawn { InMentalState: true }) return false;
            if (blow.IntendedTarget != null) return blow.IntendedTarget == p;
            // A blow in melee names no target.
            return by is Pawn && !blow.Def.isRanged && !blow.Def.isExplosive && (blow.Tool != null || blow.Weapon?.IsRangedWeapon != true);
        }

        /// <summary>He died by the player's own hand: an execution of any kind, a harvested part, a blow meant for him or the wounds it left, hunger in a cell or in slavery. Nothing else counts.</summary>
        private static bool ByHand(WardRecord w, Figure heir, DamageInfo? dinfo, Hediff culprit)
        {
            if (Harvested == w.pawn || dinfo?.Def == DamageDefOf.ExecutionCut) return true;
            if (dinfo?.Instigator != null) return Struck(w.pawn, dinfo);
            if (w.held && culprit?.def == HediffDefOf.Malnutrition) return true;
            if (culprit != null && culprit.def != HediffDefOf.BloodLoss
                && (w.downingInjuryId < 0 || culprit.loadID != w.downingInjuryId)) return false;
            return heir.downedBy is { } slayer && slayer.Faction == Faction.OfPlayer; // kept only for a blow that was meant for him
        }

        /// <summary>The heir died. True when he was with the colony: he died as a colonist, and the rules for the death of a foreign figure do not apply.</summary>
        internal static bool Notify_Died(Pawn p, Figure heir, DamageInfo? dinfo, Hediff culprit)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (Of(comp, p) is not { } w) return false;
            bool byHand = w.state == WardState.Staying && ByHand(w, heir, dinfo, culprit);
            Withdraw(comp, w);
            if (w.state != WardState.Staying) return false;
            heir.status = FigureStatus.Dead;
            if (comp.FactionById(w.factionId) is not { defeated: false } people) return true;
            if (byHand)
            {
                people.TryAffectGoodwillWith(Faction.OfPlayer, BlameGoodwill, reason: LWHistoryDefOf.LW_KilledOurHeir);
                Diplomacy.AddGrudge(comp.StateFor(people), Faction.OfPlayer, BlameGrudge, "LW_Grudge_KilledHeir".Translate(p.LabelShort, w.house).Resolve());
                Record(comp, LWChronicleDefOf.LW_GuestHeirKilled, w, people, silent: false);
            }
            else
            {
                Record(comp, LWChronicleDefOf.LW_GuestHeirDied, w, people, silent: true);
                Tell("LW_Ward_Mourned", w, "", p, MessageTypeDefOf.NeutralEvent);
            }
            return true;
        }

        /// <summary>The save goes on without the mod: he stays where and whose he is.</summary>
        internal static void Notify_PreparedForRemoval(LivingWorldComponent comp)
        {
            if (comp?.lw_ward == null) return;
            foreach (WardRecord w in comp.lw_ward) FreeSeat(comp, w);
            comp.lw_ward = null;
        }

        /// <summary>The record goes without its end: the one who held the seat for the heir is looked at as a new ruler, should the mod go on.</summary>
        internal static void FreeSeat(LivingWorldComponent comp, WardRecord w)
        {
            if (w is { called: true } && comp.factionStates.Find(s => s.lw_houseId == w.houseId) is { } fs) fs.houseLeaderId = -1;
        }
    }

    /// <summary>The riders of a house: they bring its heir, and come for him when the season is over.</summary>
    public class PartyWorker_HeirRiders : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p)
        {
            Wards.AtDoor(p);
            return false;
        }

        public override void DestinationLost(WorldParty p) => Wards.CannotGoOn(p);

        public override string InspectExtra(WorldParty p) => Wards.InspectLine(p);
    }

    /// <summary>A house asks whether its heir may live with the colony. No answer means no.</summary>
    public class ChoiceLetter_WardOffer : ChoiceLetter
    {
        public int wardId = -1;

        /// <summary>A right-click would archive the letter, and the archived copy cannot be answered.</summary>
        public override bool CanDismissWithRightClick => false;

        public override IEnumerable<DiaOption> Choices
        {
            get
            {
                if (ArchivedOnly || TimeoutPassed || !Hostages.EntryAllowed || Wards.OfferOf(wardId) is not { } offer)
                {
                    yield return Option_Close;
                    yield break;
                }
                yield return new DiaOption("LW_Ward_Accept".Translate(offer.pawn.LabelShort.Named("HEIR"))) { action = () => Wards.Accept(wardId), resolveTree = true };
                yield return new DiaOption("LW_Ward_Decline".Translate()) { action = () => Wards.Decline(wardId), resolveTree = true };
                yield return Option_Postpone;
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref wardId, "ward", -1);
        }
    }

    /// <summary>Before the game picks a random people for a colonist who left for the world: the guest heir first, then anyone with a home town (People/Leavers.cs).</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Notify_PassedToWorld))]
    public static class Patch_Pawn_Notify_PassedToWorld_Wards
    {
        public static void Prefix(Pawn __instance)
        {
            try { Wards.Notify_PassingToWorld(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("guest heir leaves the map: " + e, 0x4c570e0d); }
            try { Leavers.Notify_PassingToWorld(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("colonist leaves for home: " + e, 0x4c570f13); }
        }
    }

    /// <summary>Whether a part is healthy can be seen only before it is taken.</summary>
    [HarmonyPatch(typeof(Recipe_RemoveBodyPart), nameof(Recipe_RemoveBodyPart.ApplyOnPawn))]
    public static class Patch_Recipe_RemoveBodyPart_ApplyOnPawn_Wards
    {
        public static void Prefix(Pawn pawn, BodyPartRecord part)
        {
            try { Wards.Harvested = Wards.IsGuest(pawn) && HealthUtility.PartRemovalIntent(pawn, part) == BodyPartRemovalIntent.Harvest ? pawn : null; }
            catch (Exception e) { LWLog.ErrorOnce("guest heir surgery: " + e, 0x4c570e0a); }
        }

        public static void Finalizer() => Wards.Harvested = null;
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class Patch_Pawn_GetGizmos_Wards
    {
        public static void Postfix(Pawn __instance, ref IEnumerable<Gizmo> __result)
        {
            try
            {
                if (__result != null && __instance?.Faction is { IsPlayer: true } && Wards.Button(__instance) is { } button) __result = __result.Append(button);
            }
            catch (Exception e) { LWLog.ErrorOnce("guest heir button: " + e, 0x4c570e08); }
        }
    }
}
