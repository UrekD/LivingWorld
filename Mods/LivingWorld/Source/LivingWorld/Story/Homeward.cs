using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>Why someone walks home. Saved by name on the trip and as the party's mission byte.</summary>
    public enum HomewardReason : byte { None, Released, Ransomed, Home, Banished, Peace }

    /// <summary>One person on the road home (specs/homeward.md): the party that carries them, the town they go to, and what the town is
    /// told when they arrive. Until launch, the released prisoner is still on the map. Then the party carries them in its stock.</summary>
    public class HomewardTrip : IExposable
    {
        public Pawn pawn;
        public int partyId = -1, townId = -1, factionId = -1;
        public string townName, name;
        public HomewardReason reason;
        public int launched = -1;
        // A disbanded party also has no partyId, but it has a launch tick.
        internal bool Leaving => launched < 0 && partyId < 0 && reason is HomewardReason.Ransomed or HomewardReason.Peace;
        /// <summary>What the arrival needs: the capture (-1: none) and the faith they had then (Faiths.KeyOf).</summary>
        public int capturedTick = -1;
        public string faith;
        /// <summary>Since when they stand before shut gates (-1: not waiting), and how often the way was changed because a home was gone.</summary>
        public int waitingSince = -1, retargets;
        /// <summary>The town's part is done or nobody owes one any more: the party only has to let them go.</summary>
        public bool done;
        /// <summary>The world was told to keep them for ever when they set out (a known person, another mod): so it is again when they are back in its list.</summary>
        public bool kept;

        public void ExposeData()
        {
            Scribe_References.Look(ref pawn, "pawn");
            Scribe_Values.Look(ref partyId, "party", -1);
            Scribe_Values.Look(ref townId, "town", -1);
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref townName, "townName");
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref reason, "reason");
            Scribe_Values.Look(ref launched, "launched", -1);
            Scribe_Values.Look(ref capturedTick, "captured", -1);
            Scribe_Values.Look(ref faith, "faith");
            Scribe_Values.Look(ref waitingSince, "waitingSince", -1);
            Scribe_Values.Look(ref retargets, "retargets");
            Scribe_Values.Look(ref done, "done");
            Scribe_Values.Look(ref kept, "kept");
        }
    }

    /// <summary>People who leave the colony walk home over the world map (specs/homeward.md, slice 1): a released or ransomed prisoner,
    /// a freed slave, a banished colonist or one who gave up, each with a home town of their people. They ride in the stock of an
    /// <c>LW_Homeward</c> party, so they are in no map, no world list and nobody else's raid or visit until they arrive; what the town
    /// learns from their coming (garrison, faith, news, the figure, the chronicle) is dated at the arrival. Whoever cannot walk (no home
    /// town, no path, parties off, the mod being removed) goes the instant way of before. Never refused by the limit of groups: only the hard
    /// stop far above it (PartyBudget.PlayerCap) falls back, with a line in the log.</summary>
    public static class Homeward
    {
        /// <summary>Days before shut gates, then the nearest open town of their people; how often that may happen on one trip.</summary>
        public const int WaitDays = 5, MaxRetargets = 2;
        public static int StatLaunched, StatInstant;
        /// <summary>Tests: how long they wait before shut gates, in ticks (the game's clock stands still in a test).</summary>
        internal static int? TestWaitTicks;

        // Map exits under way, by pawn (a carried pawn leaves inside its carrier's exit), and the leavers whose walk waits for the exit to end.
        private static readonly Dictionary<Pawn, PlanetTile> exits = new(ReferenceEqualityComparer.Instance);
        private static readonly Dictionary<Pawn, HomewardTrip> planned = new(ReferenceEqualityComparer.Instance);

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        internal static bool Is(WorldParty p) => p?.kind != null && LWPartyDefOf.LW_Homeward != null && p.kind == LWPartyDefOf.LW_Homeward;

        private static List<HomewardTrip> Trips(LivingWorldComponent comp, bool create = false) =>
            create ? comp.lw_homeward ??= new List<HomewardTrip>() : comp.lw_homeward;

        internal static HomewardTrip TripOf(Pawn p)
        {
            if (p == null || Comp?.lw_homeward is not { } trips) return null;
            foreach (HomewardTrip t in trips)
                if (t?.pawn == p) return t;
            return null;
        }

        internal static HomewardTrip TripOf(WorldParty party)
        {
            if (party == null || Comp?.lw_homeward is not { } trips) return null;
            foreach (HomewardTrip t in trips)
                if (t != null && t.partyId == party.ID) return t;
            return null;
        }

        internal static WorldParty PartyOf(HomewardTrip t)
        {
            if (t == null || t.partyId < 0) return null;
            foreach (WorldParty p in WorldParty.All)
                if (p.ID == t.partyId && !p.Destroyed) return p;
            return null;
        }

        private static string NameOf(HomewardTrip t) => t.pawn?.Name?.ToStringShort ?? t.pawn?.LabelShort ?? t.name ?? "?";

        /// <summary>Free in the world's list. A ruler can also be bought back. GetSituation reports the title ahead of other claims.</summary>
        private static bool Loose(HomewardTrip trip)
        {
            Pawn p = trip.pawn;
            if (p is not { Spawned: false, Dead: false, Discarded: false, holdingOwner: null } || p.teleporting) return false;
            WorldPawnSituation situation = Find.WorldPawns.GetSituation(p);
            if (situation == WorldPawnSituation.Free) return true;
            return situation == WorldPawnSituation.FactionLeader && trip.reason is HomewardReason.Ransomed or HomewardReason.Peace
                && !PawnUtility.IsKidnappedPawn(p) && !p.IsCaravanMember() && !p.IsBorrowedByAnyFaction()
                && !PawnUtility.IsTravelingInTransportPodWorldObject(p) && !QuestUtility.IsReservedByQuestOrQuestBeingGenerated(p);
        }

        // ---- the map's edge ----

        /// <summary>Pawn.ExitMap begins: remember where they leave from (whoever is carried out stands on no map), and whether this is a prisoner
        /// the colony released.</summary>
        internal static bool BeginExit(Pawn p)
        {
            if (p == null || !Hostages.EntryAllowed || p.RaceProps?.Humanlike != true) return false;
            if (TripOf(p) is { Leaving: true })
            {
                // Keep vanilla's prisoner protection and door access until ExitMap clears the guest status.
                // The bargain already settled goodwill. Skip vanilla's healthy-release bonus for this exit only.
                if (p.IsPrisonerOfColony && p.guest.Released && !p.teleporting)
                {
                    p.mindState.SetNoAidRelationsGainUntilTick(Find.TickManager.TicksGame + 1);
                    // Carried or taken off without walking to an exit: no traveller.
                    exits[p] = p.Spawned && (p.Position.OnEdge(p.Map) || p.Map.exitMapGrid.IsExitCell(p.Position))
                        ? p.Map.Tile : PlanetTile.Invalid;
                }
                return false;
            }
            if (p.Spawned && p.Map != null) exits[p] = p.Map.Tile;
            return p.IsPrisonerOfColony && p.guest?.Released == true && Prisoners.RecordOf(p) != null;
        }

        /// <summary>Pawn.ExitMap is over, the pawn is in the world's hands: the released prisoner is booked, and whoever planned to walk sets out.</summary>
        internal static void EndExit(Pawn p, bool released)
        {
            if (p == null) return;
            if (!exits.TryGetValue(p, out PlanetTile from)) from = PlanetTile.Invalid; // carried out: no walk, but booked all the same
            if (Hostages.EntryAllowed && TripOf(p) is { Leaving: true } leaving)
            {
                if (p.Spawned || p.teleporting) return;
                Comp.lw_homeward.Remove(leaving);
                if (!StillTheirs(leaving) && Figures.Of(p) is { OnceHeld: true, status: FigureStatus.Active or FigureStatus.Captured } known) known.status = FigureStatus.Gone;
                if (!exits.ContainsKey(p) || !StillTheirs(leaving) || p.IsPrisoner || !Loose(leaving)) return;
                Settlement town = Commissions.IssuerTown(leaving.townId, p.Faction);
                if (!CanWalk(p, town, from) || !Launch(leaving, from)) Complete(leaving, walked: false);
            }
            else if (released) ReleasedAtEdge(p, from);
            else if (planned.Remove(p, out HomewardTrip trip) && StillTheirs(trip) && !Launch(trip, from)) Complete(trip, walked: false);
        }

        /// <summary>After everything, also after an exit that failed: a planned walk that never set out ends the instant way.</summary>
        internal static void ClearExit(Pawn p)
        {
            if (p == null) return;
            exits.Remove(p);
            if (planned.Remove(p, out HomewardTrip trip) && StillTheirs(trip)) Complete(trip, walked: false);
        }

        /// <summary>Another mod may change sides at the edge after the walk was planned: whoever is of another people then is none of the old
        /// town's, and nobody there hears of them.</summary>
        private static bool StillTheirs(HomewardTrip trip) => trip.pawn.Faction?.loadID == trip.factionId;

        /// <summary>A prisoner the colony released has left the map: booked here, against the record's own people, whatever another mod made of
        /// their faction at the edge (They Remember changes sides there). They walk when they are still of their people and the road is open;
        /// else the town hears at once, as before.</summary>
        private static void ReleasedAtEdge(Pawn p, PlanetTile from)
        {
            LivingWorldComponent comp = Comp;
            PrisonerRecord r = Prisoners.RecordOf(p);
            if (r == null || p.Dead || p.Discarded || p.Spawned || p.IsPrisonerOfColony) return;
            if (comp.FactionById(r.factionId) is not { } f) return; // the daily step books them as lost, as before
            Settlement town = Commissions.IssuerTown(r.homeId, f);
            bool walking = false;
            if (town != null && p.Faction == f && CanWalk(p, town, from))
                walking = Launch(new HomewardTrip
                {
                    pawn = p, townId = town.ID, townName = town.Label, factionId = f.loadID, reason = HomewardReason.Released,
                    capturedTick = r.capturedTick, faith = r.lw_faith, name = r.name,
                }, from);
            Prisoners.ReleasedAtEdge(comp, r, f, walking);
        }

        // ---- who may walk ----

        /// <summary>The road is open for this person: a home town of their people on the same layer, reachable, parties on, the mod staying, and
        /// fewer groups than the hard stop (the ordinary limit never refuses what concerns the player).</summary>
        internal static bool CanWalk(Pawn p, Settlement town, PlanetTile from)
        {
            if (p is not { Dead: false, Discarded: false } || p.RaceProps?.Humanlike != true || town == null || !from.Valid || !town.Tile.Valid || from == town.Tile) return false;
            if (!Hostages.EntryAllowed || LivingWorldMod.PreparingForRemoval || !LivingWorldMod.Settings.worldParties || LWPartyDefOf.LW_Homeward == null) return false;
            if (!PartyBudget.CanLaunchPlayer(LWPartyDefOf.LW_Homeward))
            {
                if (PartyBudget.CanMake(LWPartyDefOf.LW_Homeward))
                    LWLog.Warning($"homeward: {WorldParty.All.Count} groups on the map, the hard stop is {PartyBudget.PlayerCap(LivingWorldMod.Settings.maxParties)}; pawn {p.thingIDNumber} is home at once");
                return false;
            }
            return Territory.LayerOf(from) == town.Tile.Layer && Find.WorldReachability.CanReach(from, town.Tile);
        }

        /// <summary>Leavers.GoHome, while the game passes a colonist to the world at the map's edge: the walk takes over when it can. The
        /// root's capture data moves to the trip; shut gates are a destination like any other (they wait before them).</summary>
        internal static bool TryPlan(Pawn p, PawnRoot root, Settlement town, bool banished)
        {
            if (p == null || root == null || !exits.TryGetValue(p, out PlanetTile from) || !CanWalk(p, town, from)) return false;
            planned[p] = new HomewardTrip
            {
                pawn = p, townId = town.ID, townName = town.Label, factionId = town.Faction.loadID,
                reason = banished ? HomewardReason.Banished : HomewardReason.Home,
                capturedTick = root.capturedTick, faith = root.arrivalFaith, name = p.Name?.ToStringFull ?? p.LabelShort,
            };
            root.arrivalFaith = null;
            root.capturedTick = -1;
            return true;
        }

        /// <summary>The bargain is settled. Save the destination with the trip before the game starts the exit job, which can
        /// finish immediately at the edge. The vanilla Released think tree retries an interrupted walk.</summary>
        internal static void SendOff(PrisonerRecord r, Faction f, Settlement town, HomewardReason reason)
        {
            Pawn p = r.pawn;
            var trip = new HomewardTrip
            {
                pawn = p, townId = town?.ID ?? -1, townName = town?.Label ?? r.homeName, factionId = f.loadID, reason = reason,
                capturedTick = r.capturedTick, faith = r.lw_faith, name = r.name,
            };
            if (p.Spawned)
            {
                bool fit = !p.Downed && !p.DevelopmentalStage.Baby() && !p.InMentalState && !p.Deathresting
                    && p.health.capacities.CapableOf(PawnCapacityDefOf.Moving) && !HealthAIUtility.ShouldSeekMedicalRest(p);
                if (fit)
                {
                    p.guest.Released = true; // test the route with permission to open the cell door
                    if (p.Map.CanEverExit && p.CanReachMapEdge())
                    {
                        Trips(Comp, create: true).Add(trip);
                        GenGuest.PrisonerRelease(p);
                        if (reason == HomewardReason.Ransomed)
                            MessageLines.Send("LW_Homeward_Leaving".Translate(p.Named("PAWN")).Resolve(), p, MessageTypeDefOf.NeutralEvent);
                        return;
                    }
                    p.guest.Released = false;
                }
                string key = fit ? "LW_Homeward_NoExit" : "LW_Homeward_Unfit";
                MessageLines.Send(key.Translate(p.Named("PAWN"), f.Name.Named("FACTION")).Resolve(), MessageTypeDefOf.NeutralEvent);
            }
            p.guest.SetGuestStatus(null);
            if (p.Spawned) p.DeSpawn();
            if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
            Complete(trip, walked: false);
        }

        // Only the change of custody or the fall calls this. Loading an interrupted trip doesn't repeat the event.
        internal static void Notify_Interrupted(Pawn p, bool fell)
        {
            if (Current.ProgramState != ProgramState.Playing || p is not { IsPrisonerOfColony: true, Dead: false }
                || !Hostages.EntryAllowed || TripOf(p) is not { Leaving: true, reason: HomewardReason.Ransomed } trip || !StillTheirs(trip)) return;
            string key = fell ? "LW_Homeward_Fell" : "LW_Homeward_HeldAgain";
            MessageLines.Send(key.Translate(p.Named("PAWN")).Resolve(), p, fell ? MessageTypeDefOf.NegativeEvent : MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>The party sets out from the exit tile. Failed boarding leaves the person in the world's list.</summary>
        private static bool Launch(HomewardTrip trip, PlanetTile from)
        {
            LivingWorldComponent comp = Comp;
            Pawn p = trip.pawn;
            Faction people = comp?.FactionById(trip.factionId);
            Settlement town = Commissions.IssuerTown(trip.townId, people);
            if (people == null || town == null || p == null || !Loose(trip)) return false;
            WorldParty party;
            try
            {
                party = WorldParty.Launch(LWPartyDefOf.LW_Homeward, people, null, town, from, x => x.mission = (byte)trip.reason);
            }
            catch (Exception e)
            {
                LWLog.Warning($"homeward: no party for pawn {p.thingIDNumber}: {e.GetBaseException().Message}");
                return false;
            }
            bool boarded = false;
            try
            {
                trip.kept = Find.WorldPawns.ForcefullyKeptPawns.Contains(p); // the list forgets it with the person
                if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
                boarded = party.Board(p);
            }
            catch (Exception e)
            {
                LWLog.Warning($"homeward: pawn {p.thingIDNumber} did not board: {e.GetBaseException().Message}");
            }
            if (!boarded)
            {
                // Boarding put them back itself, or never took them: the world's list has them again when nobody else does.
                if (!p.Spawned && !p.Dead && p.holdingOwner == null && !Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
                if (trip.kept && Find.WorldPawns.Contains(p)) Find.WorldPawns.ForcefullyKeptPawns.Add(p);
                try { party.Disband(); }
                catch (Exception e) { LWLog.Warning($"homeward: an empty party stayed: {e.GetBaseException().Message}"); }
                return false;
            }
            trip.partyId = party.ID;
            trip.launched = Find.TickManager.TicksGame;
            Trips(comp, create: true).Add(trip);
            StatLaunched++;
            return true;
        }

        // ---- the road ----

        /// <summary>The party stands on its destination's tile. True: the town's part is done and the party may go (its removal lets the person
        /// into the world's list). False: they wait before shut gates, or the way was changed.</summary>
        internal static bool Arrived(WorldParty party)
        {
            HomewardTrip trip = TripOf(party);
            if (trip == null || trip.done) return true; // nobody is remembered: the removal lets whoever is aboard go free
            LivingWorldComponent comp = Comp;
            Faction people = comp.FactionById(trip.factionId);
            if (party.Destination is not Settlement town || town.ID != trip.townId || people == null || Commissions.IssuerTown(trip.townId, people) != town)
            {
                HomeGone(party, shut: false);
                return party.Destroyed;
            }
            if (Sickness.Shut(town.GetComponent<CompSettlementLife>()))
            {
                int now = Find.TickManager.TicksGame;
                if (trip.waitingSince < 0) trip.waitingSince = now;
                if (now - trip.waitingSince < (TestWaitTicks ?? WaitDays * GenDate.TicksPerDay)) return false;
                HomeGone(party, shut: true);
                return party.Destroyed;
            }
            trip.waitingSince = -1;
            party.SnapshotArrival();
            Complete(trip, walked: true, town, people);
            return true;
        }

        /// <summary>The home is gone (razed, in other hands, no road) or shut too long: the nearest open town of their people they can reach, at most
        /// <see cref="MaxRetargets"/> times; none, and they go their own way into the world's list.</summary>
        internal static void HomeGone(WorldParty party, bool shut)
        {
            if (party == null || party.Destroyed) return;
            LivingWorldComponent comp = Comp;
            HomewardTrip trip = TripOf(party);
            if (trip == null)
            {
                party.Disband();
                return;
            }
            Faction people = comp.FactionById(trip.factionId);
            Settlement refuge = trip.retargets < MaxRetargets && people != null && party.Tile.Valid
                ? Kin.NearestOwnTown(party.Tile, Territory.LayerOf(party.Tile), trip.townId, people, reachable: true) : null;
            if (refuge != null)
            {
                Tell(shut ? "LW_Homeward_ShutRefuge" : "LW_Homeward_Refuge", trip, party, refuge.Label);
                trip.townId = refuge.ID;
                trip.townName = refuge.Label;
                trip.waitingSince = -1;
                trip.retargets++;
                party.Retarget(refuge);
                return;
            }
            Tell(shut ? "LW_Homeward_ShutLost" : "LW_Homeward_Lost", trip, party, null);
            trip.done = true;
            StatInstant++;
            party.Disband(); // its removal passes them to the world's list, free people of their own, and forgets the trip
        }

        private static void Tell(string key, HomewardTrip trip, WorldParty party, string refuge)
        {
            NamedArgument pawn = trip.pawn != null ? trip.pawn.Named("PAWN") : NameOf(trip).Named("PAWN");
            TaggedString text = refuge == null ? key.Translate(pawn, trip.townName.Named("TOWN")) : key.Translate(pawn, trip.townName.Named("TOWN"), refuge.Named("REFUGE"));
            MessageLines.Send(text.Resolve(), new LookTargets(party), MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>The town's part, the day the person is there (walked) or at once when they could not walk. Released and ransomed people bring
        /// their people's thanks for the safe return when they walked. Once per trip, whatever fails in it: the party tries a failed arrival
        /// again, and nothing may be given twice.</summary>
        private static void Complete(HomewardTrip trip, bool walked, Settlement town = null, Faction people = null)
        {
            LivingWorldComponent comp = Comp;
            Pawn p = trip.pawn;
            if (comp == null || trip.done || p is not { Dead: false, Discarded: false }) return;
            trip.done = true;
            people ??= comp.FactionById(trip.factionId);
            town ??= Commissions.IssuerTown(trip.townId, people);
            if (!walked) StatInstant++;
            if (town == null || people == null) return; // nothing is left to tell
            switch (trip.reason)
            {
                case HomewardReason.Released:
                    Prisoners.WelcomedHome(p, town, people, trip.capturedTick, trip.faith);
                    break;
                case HomewardReason.Peace:
                case HomewardReason.Ransomed:
                    if (town.GetComponent<CompSettlementLife>() is { } home) home.garrison += 10f;
                    Part("faith", () => FaithSpread.CameHome(p, town, trip.capturedTick, trip.faith));
                    Part("news", () => Prisoners.SetNews(town.ID, people, trip.reason == HomewardReason.Peace ? CaptiveNews.Released : CaptiveNews.Ransomed));
                    break;
                case HomewardReason.Home:
                case HomewardReason.Banished:
                    Leavers.ArrivedHome(p, town, trip.reason == HomewardReason.Banished, trip.capturedTick < 0 ? null : trip.capturedTick, trip.faith, fled: false, walked);
                    return;
            }
            Part("known person", () => Figures.HomeLost(p, town));
            if (!walked || trip.reason == HomewardReason.Peace) return;
            Part("goodwill", () => people.TryAffectGoodwillWith(Faction.OfPlayer, 3, canSendMessage: false, canSendHostilityLetter: false));
            Part("message", () => MessageLines.Send("LW_Homeward_ArrivedThanks".Translate(p.Named("PAWN"), town.Label.Named("TOWN"), people.Name.Named("FACTION")).Resolve(), town, MessageTypeDefOf.PositiveEvent));
        }

        /// <summary>One thing a homecoming brings: when it fails (another mod's patch in it), the others still count.</summary>
        internal static void Part(string what, Action give)
        {
            try { give(); }
            catch (Exception e) { LWLog.Warning($"homeward: the {what} of a homecoming failed: {e}"); }
        }

        /// <summary>A party is being removed (arrived, disbanded, the mod being prepared for removal): its passengers are in the world's list
        /// now. A trip whose town's part is still owed gets it at once when the person is free there, else on a later day.</summary>
        internal static void Notify_PartyRemoved(WorldParty party)
        {
            LivingWorldComponent comp = Comp;
            if (party == null || comp?.lw_homeward is not { } trips) return;
            for (int i = trips.Count - 1; i >= 0; i--)
            {
                HomewardTrip trip = trips[i];
                if (trip == null || trip.partyId != party.ID) continue;
                trip.partyId = -1;
                if (trip.done || LivingWorldMod.PreparingForRemoval || comp.preparedForRemoval)
                {
                    trips.RemoveAt(i);
                    continue;
                }
                if (Loose(trip))
                {
                    Complete(trip, walked: false);
                    trips.RemoveAt(i);
                }
            }
            if (trips.Count == 0) comp.lw_homeward = null;
        }

        /// <summary>Daily: trips whose party is gone without the town's part (an older save, a removal that failed) finish the instant way once
        /// the person is free in the world's list; a dead or discarded person is forgotten.</summary>
        internal static void DailyCheck(LivingWorldComponent comp)
        {
            if (comp?.lw_homeward is not { } trips) return;
            for (int i = trips.Count - 1; i >= 0; i--)
            {
                HomewardTrip trip = trips[i];
                Pawn p = trip?.pawn;
                if (p is not { Dead: false, Discarded: false })
                {
                    trips.RemoveAt(i);
                    continue;
                }
                if (trip.Leaving)
                {
                    // Arrest or obstruction delays the same paid return. No new offer. A closed map can
                    // pass them straight to the world. Never award a homecoming for a sale or a kidnapping.
                    if (StillTheirs(trip) && p.IsPrisonerOfColony && !PawnUtility.IsKidnappedPawn(p)) continue;
                    trips.RemoveAt(i);
                    if (StillTheirs(trip) && p.guest.Released && Loose(trip))
                    {
                        p.guest.Released = false;
                        Complete(trip, walked: false);
                    }
                    continue;
                }
                WorldParty party = PartyOf(trip);
                if (party != null)
                {
                    bool aboard = false;
                    foreach (Pawn x in party.Passengers)
                        if (x == p) aboard = true;
                    if (aboard) continue;
                }
                if (!Loose(trip)) continue; // on a map or in someone's hands: they are no longer ours to deliver, and come free later or never
                Complete(trip, walked: false);
                trips.RemoveAt(i);
            }
            if (trips.Count == 0) comp.lw_homeward = null;
        }

        // ---- what the player sees ----

        internal static string LabelOf(WorldParty party)
        {
            HomewardTrip trip = TripOf(party);
            if (trip == null) return party.kind.label;
            return "LW_Homeward_Label".Translate(NameOf(trip).Named("PAWN")).Resolve();
        }

        internal static string InspectLine(WorldParty party)
        {
            HomewardTrip trip = TripOf(party);
            if (trip == null) return null;
            NamedArgument name = NameOf(trip).Named("PAWN"), town = (trip.townName ?? "?").Named("TOWN");
            if (trip.waitingSince >= 0) return "LW_Homeward_InspectWaiting".Translate(name, town).Resolve();
            return "LW_Homeward_Inspect".Translate(name, town, party.TicksToArrive().ToStringTicksToPeriod().Named("ETA")).Resolve();
        }
    }

    /// <summary>The party of one person walking home: no trade, no fight, no stops.</summary>
    public class PartyWorker_Homeward : PartyWorker
    {
        public override bool ArrivedAtDestination(WorldParty p) => Homeward.Arrived(p);

        public override void DestinationLost(WorldParty p) => Homeward.HomeGone(p, shut: false);

        public override string InspectExtra(WorldParty p) => Homeward.InspectLine(p);
    }

    // Arrest and capture can put a released prisoner back in a cell without calling SetGuestStatus.
    // A new prisoner goes through SetGuestStatus instead. Never report the same capture from both hooks.
    [HarmonyPatch(typeof(JobDriver_TakeToBed), "CheckMakeTakeePrisoner")]
    public static class Patch_TakeToBed_Homeward
    {
        public static void Prefix(JobDriver_TakeToBed __instance, out Pawn __state)
        {
            __state = __instance.job.def.makeTargetPrisoner && __instance.job.targetA.Pawn is { IsPrisonerOfColony: true, guest.Released: true } p ? p : null;
        }

        public static void Postfix(Pawn __state)
        {
            if (__state != null && !__state.guest.Released) Homeward.Notify_Interrupted(__state, fell: false);
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Notify_Downed))]
    public static class Patch_Pawn_Notify_Downed_Homeward
    {
        public static void Postfix(Pawn __instance)
        {
            if (__instance.Downed && __instance.guest?.Released == true) Homeward.Notify_Interrupted(__instance, fell: true);
        }
    }

    /// <summary>The map's edge: where a leaver sets out from, and the release of a prisoner booked the moment they are gone (Story/Prisoners.cs
    /// keeps the escape in its own patch of the same method).</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap))]
    public static class Patch_Pawn_ExitMap_Homeward
    {
        public static void Prefix(Pawn __instance, out bool __state)
        {
            __state = false;
            try { __state = Homeward.BeginExit(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("homeward, leaving the map: " + e, 0x4c570f40); }
        }

        /// <summary>After every other mod's: their side changes at the edge decide who walks for whom.</summary>
        [HarmonyPriority(Priority.Last)]
        public static void Postfix(Pawn __instance, bool __state)
        {
            try { Homeward.EndExit(__instance, __state); }
            catch (Exception e) { LWLog.ErrorOnce("homeward, setting out: " + e, 0x4c570f41); }
        }

        public static void Finalizer(Pawn __instance)
        {
            try { Homeward.ClearExit(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("homeward, after the exit: " + e, 0x4c570f42); }
        }
    }
}
