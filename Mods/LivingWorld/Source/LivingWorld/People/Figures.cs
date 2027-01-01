using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>FormerColonist: once of the colony, now one of a town's people. They do not come to visit; when their town is attacked and the colony comes to help, they stand among its defenders (HelpMaps).
    /// Ransomed, Returned, Escaped: prisoners of the colony sent home for silver or for peace, or who got away (FiguresOnceHeld.cs). Saved by name, append only.</summary>
    public enum FigureRole : byte { Merchant, Warlord, Traveller, Freed, Kin, Heir, FormerColonist, Ransomed, Returned, Escaped }

    /// <summary>Gone: sold or taken away (a hostage sold to slavers, a captive kidnapped).</summary>
    public enum FigureStatus : byte { Active, Dead, Captured, Joined, Retired, Gone }

    /// <summary>
    /// A notable person of the world: a real world pawn the simulation keeps alive and brings back (the merchant who
    /// trades with you every season, the warlord who keeps raiding you). Name and deeds are snapshotted.
    /// </summary>
    public class Figure : IExposable
    {
        public int id;
        public Pawn pawn;
        public FigureRole role;
        public FigureStatus status;
        public int factionId = -1;
        public int homeId = -1;
        internal PlanetTile waitingFrom = PlanetTile.Invalid;
        public string homeName;
        public string name;
        public int sinceTicks;
        public int visits;
        public int firstColonyVisitAbs = -1, lastColonyVisitAbs = -1;
        /// <summary>What they traded with the colony; for <see cref="FigureRole.Ransomed"/> the ransom their people paid.</summary>
        public float tradedSilver;
        /// <summary>Of those who were held (<see cref="OnceHeld"/>): how the colony treated them.</summary>
        internal Treatment treated;
        public int kills;
        public List<int> deeds = new List<int>();
        /// <summary>Colonists (thingIDNumber) this figure has dealt with: traded with, told news to, greeted.</summary>
        public List<int> friends = new List<int>();
        /// <summary>An open order the colony agreed to fill (Commissions): what, how many, for how much, due when.</summary>
        public ThingDef commissionDef;
        /// <summary>Kin figures: the colonist (thingIDNumber) whose parent this is.</summary>
        public int kinOfId = -1;
        /// <summary>Avengers (Feuds): the colonist they are sworn to kill (null when none or done), whom they avenge.</summary>
        public Pawn nemesis;
        public string nemesisName, avenges;
        public bool heirOfFallen;
        public int swornTick, feudReturns;
        /// <summary>When the avenger's people last downed the nemesis (-1: not now): dying of it counts as their revenge.</summary>
        public int nemesisDownedTick = -1;
        /// <summary>The colonist who last downed this figure (credited if they die of it later).</summary>
        public Pawn downedBy;

        /// <summary>Once the colony's prisoner, and not set free by it.</summary>
        internal bool OnceHeld => role is FigureRole.Ransomed or FigureRole.Returned or FigureRole.Escaped;
        /// <summary>The silver of their trade with the colony: a ransom is none.</summary>
        internal float Traded => OnceHeld ? 0f : tradedSilver;

        public bool FeudOpen => nemesis != null && avenges != null;
        /// <summary>Careers: the rise to merchant prince / dread warlord was told; the figure this one took over from.</summary>
        public bool renownTold;
        public int successorOf = -1;
        public int commissionCount, commissionPrice, commissionDue, commissionSummoned = FactionState.Never;
        /// <summary>Which order the open commission is (from <c>NextId()</c> when the colony accepts it; -1: none, or one open before orders had ids). The delivery letter carries it.</summary>
        public int commissionId = -1;

        public void ClearCommission()
        {
            commissionDef = null;
            commissionCount = commissionPrice = 0;
            commissionId = -1;
        }

        public bool Alive => status == FigureStatus.Active && pawn != null && !pawn.Dead && !pawn.Discarded;

        /// <summary>Free to appear somewhere: alive, off-map, still with its faction.</summary>
        public bool Available => Alive && !Couriers.Reserved(pawn) && !pawn.Spawned && pawn.Faction != null && pawn.Faction.loadID == factionId && Find.WorldPawns.Contains(pawn)
                                 && Find.WorldPawns.GetSituation(pawn) == WorldPawnSituation.Free;

        public string RoleLabel => RoleAt(homeName ?? "?");

        internal string RoleAt(string home)
        {
            if (role == FigureRole.Heir)
            {
                string house = pawn?.Name is NameTriple nt && nt.IsValid ? nt.Last : null;
                return (status == FigureStatus.Retired ? "LW_FigureRole_HeirRetired" : "LW_FigureRole_Heir").Translate(house ?? home);
            }
            return ("LW_FigureRole_" + role + (Renowned ? "_Renowned" : "")).Translate(home);
        }

        /// <summary>A career made: a merchant prince (5+ visits), a dread warlord (3+ raids or 5+ kills). See Careers.</summary>
        public bool Renowned => role == FigureRole.Merchant ? visits >= Careers.PrinceVisits : role == FigureRole.Warlord && (visits >= Careers.DreadRaids || kills >= Careers.DreadKills);

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_References.Look(ref pawn, "pawn", saveDestroyedThings: Scribe.mode == LoadSaveMode.Saving &&
                pawn is { Discarded: false, Dead: true } && (WarDead.For(pawn) != null || Prisoners.RecordOf(pawn) != null));
            Scribe_Values.Look(ref role, "role");
            Scribe_Values.Look(ref status, "status");
            Scribe_Values.Look(ref factionId, "faction", -1);
            Scribe_Values.Look(ref homeId, "home", -1);
            Scribe_Values.Look(ref waitingFrom, "lw_waitingFrom", PlanetTile.Invalid);
            Scribe_Values.Look(ref homeName, "homeName");
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref sinceTicks, "since");
            Scribe_Values.Look(ref visits, "visits");
            Scribe_Values.Look(ref firstColonyVisitAbs, "firstColonyVisitAbs", -1);
            Scribe_Values.Look(ref lastColonyVisitAbs, "lastColonyVisitAbs", -1);
            Scribe_Values.Look(ref tradedSilver, "traded");
            Scribe_Values.Look(ref treated, "lw_treated");
            Scribe_Values.Look(ref kills, "kills");
            Scribe_Collections.Look(ref deeds, "deeds", LookMode.Value);
            Scribe_Collections.Look(ref friends, "friends", LookMode.Value);
            Scribe_Defs.Look(ref commissionDef, "commissionDef");
            Scribe_Values.Look(ref kinOfId, "kinOf", -1);
            Scribe_References.Look(ref nemesis, "nemesis");
            Scribe_References.Look(ref downedBy, "downedBy");
            Scribe_Values.Look(ref swornTick, "swornTick");
            Scribe_Values.Look(ref feudReturns, "feudReturns");
            Scribe_Values.Look(ref nemesisDownedTick, "nemesisDowned", -1);
            Scribe_Values.Look(ref renownTold, "renownTold");
            Scribe_Values.Look(ref successorOf, "successorOf", -1);
            Scribe_Values.Look(ref nemesisName, "nemesisName");
            Scribe_Values.Look(ref avenges, "avenges");
            Scribe_Values.Look(ref heirOfFallen, "heirOfFallen");
            Scribe_Values.Look(ref commissionCount, "commissionCount");
            Scribe_Values.Look(ref commissionPrice, "commissionPrice");
            Scribe_Values.Look(ref commissionDue, "commissionDue");
            Scribe_Values.Look(ref commissionSummoned, "commissionSummoned", FactionState.Never);
            Scribe_Values.Look(ref commissionId, "commissionId", -1);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                deeds ??= new List<int>();
                friends ??= new List<int>();
            }
        }
    }

    /// <summary>Creates, finds and brings back figures; reacts to their fate.</summary>
    public static partial class Figures
    {
        public const int MaxFigures = 60;
        /// <summary>A figure pruning must leave alone for now (a retiree while their heir is registered).</summary>
        internal static int PruneProtectId = -1;
        private static readonly HashSet<Pawn> keep = new HashSet<Pawn>();
        private static int keepBuiltTick = -1;

        private static List<Figure> List => LivingWorldComponent.Instance.figures;

        public static void ResetCache()
        {
            keep.Clear();
            keepBuiltTick = -1;
        }

        /// <summary>After cross references resolve, repair only identities the loaded world can prove.</summary>
        internal static void RepairLoadedLinks(LivingWorldComponent comp)
        {
            if (comp == null || comp != LivingWorldComponent.Instance || comp.world != Find.World ||
                comp.preparedForRemoval || LivingWorldMod.PreparingForRemoval) return;
            foreach (Figure f in comp.figures)
            {
                if (f.status == FigureStatus.Captured)
                {
                    if (f.pawn == null || f.pawn.Discarded) f.status = FigureStatus.Gone;
                    else if (f.pawn.Dead) f.status = FigureStatus.Dead;
                }
                // A label alone cannot tell us where to look for a refuge.
                if (f.role == FigureRole.Kin && f.status != FigureStatus.Joined && f.homeId >= 0 &&
                    LivingWorldComponent.WorldObjectById(f.homeId) is not Settlement { Spawned: true })
                    f.homeId = -1;
            }
            ResetCache();
        }

        public static Figure ById(int id)
        {
            foreach (Figure f in LivingWorldComponent.Instance.figures)
                if (f.id == id) return f;
            return null;
        }

        public static Figure Of(Pawn p)
        {
            if (p == null || LivingWorldComponent.Instance?.CanAllocate != true) return null;
            foreach (Figure f in List)
                if (f.pawn == p) return f;
            return null;
        }

        /// <summary>An heir the colony never had to do with: no visit, trade, fight or deed with it, not followed, never its captive or guest
        /// or on a map with it. Reads only.</summary>
        internal static bool UnmetHeir(LivingWorldComponent comp, Figure f)
        {
            if (f.role != FigureRole.Heir || f.status is FigureStatus.Captured or FigureStatus.Joined or FigureStatus.Gone
                || f.visits > 0 || f.firstColonyVisitAbs >= 0 || f.lastColonyVisitAbs >= 0 || f.tradedSilver > 0f || f.kills > 0
                || f.friends.Count > 0 || f.avenges != null || Follows.Is(FollowKind.Figure, f.id)) return false;
            foreach (int id in f.deeds)
                if (comp.chronicle.Get(id) is { involvesPlayer: true }) return false;
            if (f.pawn is not { } pawn) return true;
            if (pawn.MapHeld != null || pawn.HostFaction == Faction.OfPlayer || pawn.Faction == Faction.OfPlayer) return false;
            // The game marks whoever stood on a map as seen, but also every leader it picks: the mark tells nothing of an heir who came to rule.
            if (pawn.Faction?.leader == pawn) return comp.ExistingStateFor(pawn.Faction) is not { } fs
                || fs.rulerThingId != pawn.thingIDNumber || fs.rulerFriends.Count == 0;
            return f.status != FigureStatus.Active || pawn.relations?.everSeenByPlayer != true;
        }

        public static Figure FindFor(int homeId, FigureRole role)
        {
            // A captured town can have living visitors from more than one tenure.
            if (role is FigureRole.Merchant or FigureRole.Traveller
                && LivingWorldComponent.WorldObjectById(homeId) is Settlement { Faction: { } owner }
                && FindFor(homeId, role, owner.loadID) is Figure current) return current;
            return FindFor(homeId, role, null);
        }

        internal static Figure FindFor(int homeId, FigureRole role, int? factionId)
        {
            foreach (Figure f in List)
                if (f.homeId == homeId && f.role == role && (factionId == null || f.factionId == factionId) && f.Alive) return f;
            return null;
        }

        /// <summary>Who leads the raids of the town's present owner: a sworn avenger free to ride comes before the town's own warlord,
        /// and one left from another owner does not count.</summary>
        internal static Figure RaidLeader(int homeId, int factionId, int avengerId = -1, int partyId = -1, Lord lord = null)
        {
            if (avengerId >= 0)
            {
                Figure a = ById(avengerId);
                return a is { role: FigureRole.Warlord, FeudOpen: true } && a.homeId == homeId && a.factionId == factionId
                    && (InGroup(lord, a) || a.Available && !Riders.RidesElsewhere(a, partyId)) ? a : null;
            }
            foreach (Figure f in List)
                if (f.homeId == homeId && f.role == FigureRole.Warlord && f.factionId == factionId && f.FeudOpen && (InGroup(lord, f) || f.Available && !Riders.Riding(f))) return f;
            return FindFor(homeId, FigureRole.Warlord, factionId);
        }

        /// <summary>They came with the group already: another mod may bring a living person of the world along (They Remember).</summary>
        private static bool InGroup(Lord lord, Figure f) => lord != null && f?.pawn != null && lord.ownedPawns.Contains(f.pawn);

        /// <summary>For the world pawn GC: pawns the simulation still needs.</summary>
        public static bool ShouldKeep(Pawn p)
        {
            if (Couriers.Reserved(p)) return true;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) return false;
            // A corpse can disappear in the same tick as the death, after the figure cache was built.
            if (p is { Dead: true, Discarded: false } && Prisoners.RecordOf(p)?.diedCaptive == true) return true;
            int now = Verse.Find.TickManager.TicksGame;
            if (keepBuiltTick != now)
            {
                keep.Clear();
                foreach (PawnRoot root in comp.roots)
                    if (root.waiting && root.pawn != null) keep.Add(root.pawn);
                foreach (Figure f in comp.figures)
                    if (f.Alive || f.status == FigureStatus.Retired && f.pawn != null && !f.pawn.Dead && !f.pawn.Destroyed && !f.pawn.Discarded || HeldCaptive(f)) keep.Add(f.pawn); // retired: their heir's parent
                keepBuiltTick = now;
            }
            return keep.Contains(p);
        }

        private static int CapCount(LivingWorldComponent comp)
        {
            int count = 0;
            foreach (Figure f in comp.figures)
                if (!(f.role == FigureRole.Heir && f.status == FigureStatus.Active) && !f.OnceHeld && !NeededParent(comp, f)) count++;
            return count;
        }

        public static Figure Register(Pawn p, FigureRole role, Settlement home)
        {
            if (!LivingWorldMod.Settings.figures || p == null || Of(p) != null || home == null) return null;
            if (role == FigureRole.Warlord && !Grown(p)) return null; // whoever crowns them: a band, an oath or a parent who retires
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            // A new parent, like an active heir, starts outside the recurring cast.
            if (role is FigureRole.Ransomed or FigureRole.Returned or FigureRole.Escaped) PruneOnceHeld(comp); // they have places of their own
            else if (role is not (FigureRole.Heir or FigureRole.Kin) && comp.figures.Count >= MaxFigures && CapCount(comp) >= MaxFigures)
                PruneOld(comp);
            var f = new Figure
            {
                id = comp.NextId(),
                pawn = p,
                role = role,
                factionId = p.Faction?.loadID ?? -1,
                homeId = home.ID,
                homeName = home.Label,
                name = p.Name?.ToStringFull ?? p.LabelShort,
                sinceTicks = SimClock.Now,
            };
            comp.figures.Add(f);
            keepBuiltTick = -1;
            return f;
        }

        /// <summary>A captive of the colony whose pawn lives: kept (not pruned, not reused) while held; their record and the colony's captives bound the set.</summary>
        private static bool HeldCaptive(Figure f) => f.status == FigureStatus.Captured && f.pawn != null && !f.pawn.Dead && !f.pawn.Destroyed && !f.pawn.Discarded;

        private static bool FollowedAlive(Figure f) =>
            f.pawn is { Dead: false, Discarded: false } && Follows.Is(FollowKind.Figure, f.id);

        private static bool JoinedParent(Figure f) =>
            f is { role: FigureRole.Kin, status: FigureStatus.Joined, pawn: { Dead: false, Destroyed: false, Discarded: false } }
            && PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.Exists(p => p.thingIDNumber == f.kinOfId);

        private static bool NeededParent(LivingWorldComponent comp, Figure f)
        {
            if (f.role != FigureRole.Kin || !f.Alive) return false;
            if (f.kinOfId < 0 || comp.invitation?.figureId == f.id || f.waitingFrom.Valid) return true;
            // A visit can close on resurrection. Only a matching pawn can confirm death.
            Pawn child = null;
            foreach (MourningRecord r in comp.lw_mournings)
            {
                if (r.pawnId != f.kinOfId) continue;
                if (r.state != MourningState.Done || r.partyId >= 0 && WorldParty.All.Any(p => !p.Destroyed && p.ID == r.partyId)) return true;
                if (r.pawn?.thingIDNumber == f.kinOfId) child = r.pawn;
            }
            child ??= comp.roots.Find(r => r.pawn?.thingIDNumber == f.kinOfId)?.pawn;
            child ??= f.pawn.relations?.Children.FirstOrDefault(p => p.thingIDNumber == f.kinOfId);
            return child is not { Dead: true, Discarded: false };
        }

        private static bool Pending(Figure f) =>
            f.commissionDef != null || f.commissionPrice > 0 || Bounties.For(f) != null || f.pawn != null && Prisoners.RecordOf(f.pawn) != null
            || f.pawn is { Dead: false, Destroyed: false } && WorldParty.All.Any(p => Survivors.Is(p) && !p.Destroyed && p.Passengers.Contains(f.pawn));

        private static void PruneOld(LivingWorldComponent comp)
        {
            // Forget the dead first, then the least remarkable.
            // (A retiree whose heir carries on stays: they are the heir's parent.)
            comp.figures.RemoveAll(f => f.status != FigureStatus.Active && !f.OnceHeld && f.deeds.Count < 2 && f.id != PruneProtectId && !FollowedAlive(f)
                && (f.role == FigureRole.Heir || !HasLivingSuccessor(comp, f)) && !HeldCaptive(f) && !JoinedParent(f) && !Pending(f));
            while (CapCount(comp) >= MaxFigures)
            {
                Figure least = null;
                foreach (Figure f in comp.figures)
                {
                    if (f.OnceHeld || f.Alive && (f.FeudOpen || f.role == FigureRole.Heir)) continue;
                    if (f.role == FigureRole.Kin && f.Alive && (NeededParent(comp, f) || !f.Available
                        || f.pawn.holdingOwner != null || f.pawn.GetLord() != null || f.pawn.IsPrisoner || f.pawn.IsSlave || Taken.Of(f.pawn) != null)) continue;
                    if (f.id == PruneProtectId || f.status == FigureStatus.Retired && f.role != FigureRole.Heir && HasLivingSuccessor(comp, f)
                        || FollowedAlive(f) || HeldCaptive(f) || JoinedParent(f) || Riders.Riding(f) || Pending(f)) continue;
                    if (least == null || f.visits + f.deeds.Count < least.visits + least.deeds.Count) least = f;
                }
                if (least == null) break;
                Forget(comp, least);
            }
        }

        private static void Forget(LivingWorldComponent comp, Figure f)
        {
            Commissions.End(f); // forgotten: the silver set aside for their order goes back
            PurchaseOrders.Notify_FigureFate(f);
            comp.figures.Remove(f);
        }

        private static bool HasLivingSuccessor(LivingWorldComponent comp, Figure f)
        {
            foreach (Figure o in comp.figures)
                if (o.successorOf == f.id && o.Alive) return true;
            return false;
        }

        public static void AddDeed(Figure f, ChronicleEntry e)
        {
            if (f == null || e == null) return;
            f.deeds.Add(e.id);
            e.figures ??= new List<int>();
            e.figures.Add(f.id);
        }

        /// <summary>A group from a settlement just arrived on the player's map: bring back its known people, or remember new ones.</summary>
        public static void Notify_GroupArrived(Lord lord, IncidentContext ctx) => Notify_GroupArrived(lord, ctx, false);

        public static void Notify_GroupArrived(Lord lord, IncidentContext ctx, bool suppressVisitFigures)
        {
            if (!LivingWorldMod.Settings.figures || ctx.originId < 0) return;
            if (LivingWorldComponent.WorldObjectById(ctx.originId) is not Settlement home) return;
            if (ctx.kind == ContextKind.Trade) MerchantArrived(lord, home);
            else if (ctx.kind == ContextKind.Raid && ctx.partyId >= 0)
            {
                WarbandArrived(lord, home, ctx);
                OnceHeldRides(lord, home);
            }
            // Hospitality sets up its guests itself: only vanilla visitor groups get recurring travellers.
            else if (ctx.kind == ContextKind.Visit && !suppressVisitFigures && lord.LordJob is LordJob_VisitColony && !RulerVisits(lord, home) && !FreedReturns(lord, home) && !Kin.Visits(lord, home) && !OnceHeldVisits(lord, home)) TravellerArrived(lord, home);
            else if (ctx.kind == ContextKind.Passing) TravellerPasses(lord, home);
        }

        private static void MerchantArrived(Lord lord, Settlement home)
        {
            Pawn trader = TraderCaravanUtility.FindTrader(lord);
            if (trader == null) return;
            Figure f = FindFor(home.ID, FigureRole.Merchant, trader.Faction?.loadID ?? -1);
            if (f == null)
            {
                f = Register(trader, FigureRole.Merchant, home);
                if (f != null)
                {
                    f.visits = 1;
                    RecordColonyVisit(f, lord);
                    Commissions.Notify_MerchantOnMap(f, home, lord.Map);
                }
                return;
            }
            if (!f.Available || !Swap(lord, trader, f.pawn, asTrader: true)) return;
            TaggedString? succession = MerchantSuccessionMessage(f, home, lord.Map);
            f.visits++;
            RecordColonyVisit(f, lord);
            Careers.Notify_Led(f);
            MessageLines.Send(succession ?? "LW_MerchantReturns".Translate(f.pawn.Named("PAWN"), home.Label.Named("HOME"), f.visits.Named("VISITS")), f.pawn, MessageTypeDefOf.PositiveEvent);
            Commissions.Notify_MerchantOnMap(f, home, lord.Map);
            PurchaseOrders.Notify_MerchantOnMap(f, home, lord.Map);
        }

        internal static TaggedString? MerchantSuccessionMessage(Figure heir, Settlement home, Map map)
        {
            if (TraceContext.Live == null || heir?.pawn == null || heir.role != FigureRole.Merchant
                || heir.visits != 0 || heir.successorOf < 0 || home == null || heir.homeId != home.ID
                || map == null || !Find.Maps.Contains(map) || !map.IsPlayerHome) return null;

            Figure predecessor = ById(heir.successorOf);
            if (predecessor == null || predecessor.id == heir.id || predecessor.role != FigureRole.Merchant
                || predecessor.homeId != heir.homeId || string.IsNullOrWhiteSpace(predecessor.name)) return null;

            var pawn = heir.pawn.Named("PAWN");
            var former = predecessor.name.Named("PREDECESSOR");
            var town = home.Label.Named("HOME");
            ThingDef good = heir.commissionDef;
            if (good != null && heir.commissionCount > 0 && !string.IsNullOrWhiteSpace(good.label)
                && Find.TickManager.TicksGame <= (long)heir.commissionDue + GenDate.TicksPerDay * Commissions.DueDays)
                return "LW_MerchantSuccessionOrder".Translate(pawn, former, town, heir.commissionCount.Named("COUNT"), good.label.Named("THING"));

            return "LW_MerchantSuccession".Translate(pawn, former, town);
        }

        // Tiny-raid census (LIVINGWORLD_WARLORD_CENSUS=1): count warlord crowns per arriving band and their size, to
        // measure the effect of crowning only real war parties. Measurement only, never saved.
        internal static int StatWarlordArrivals, StatWarlordCrowns;
        private static bool? warlordCensus;
        private static bool WarlordCensus => warlordCensus ??= Environment.GetEnvironmentVariable("LIVINGWORLD_WARLORD_CENSUS") == "1";

        /// <summary>A grown person, in whole years (the game's fraction rounds up): nobody younger is crowned, a hostage or asked for by us. The game's own adults (and its raiders) start at thirteen.</summary>
        internal static bool Grown(Pawn p) => p?.ageTracker != null && p.ageTracker.AgeBiologicalYears >= 18 && p.DevelopmentalStage.Adult();

        private static void WarbandArrived(Lord lord, Settlement home, IncidentContext ctx)
        {
            Figure rider = Riders.RiderOf(ctx);
            Figure f = ctx.avengerId >= 0
                ? RaidLeader(home.ID, lord.faction?.loadID ?? -1, ctx.avengerId, ctx.partyId, lord)
                : rider ?? RaidLeader(home.ID, lord.faction?.loadID ?? -1, lord: lord);
            if (ctx.avengerId >= 0 && f == null) return;
            bool here = InGroup(lord, f); // no swap, and no band too small for who already came
            if (rider == null && f != null && !here && Riders.Active && (ctx.partyId >= 0 || Riders.RidesElsewhere(f, -1))) return; // a warlord on the road with a band is that band's: nobody else's swap
            // The raid letter already said that the faction's own leader is with the raiders: they stay and fight, and the place is another
            // raider's. Only a band without anyone else gives up its leader.
            Pawn strongest = null, leader = null;
            int fighters = 0;
            foreach (Pawn p in lord.ownedPawns)
                if (p.RaceProps.Humanlike)
                {
                    fighters++;
                    if (f != null && RememberMeCompat.Returned(p)) continue; // they fight on; another makes room
                    if (p.Faction?.leader == p) leader = p;
                    else if (strongest == null || p.kindDef.combatPower > strongest.kindDef.combatPower) strongest = p;
                }
            strongest ??= leader;
            // Only a real war party gets a figure: a band below the bar neither crowns a first warlord nor brings the town's own.
            // A marching group without a points estimate can bring an existing warlord on its fighters' power.
            float points = ctx.points == 0f && f != null ? Bridge.GroupPower(lord, ctx) : ctx.points;
            bool pointsShort = points < Tuning.T.warlordMinPoints;
            if (!here && (strongest == null || fighters < Tuning.T.warlordMinFighters || pointsShort))
            {
                if (rider != null) Riders.Release(rider); // the band never got led: the rider goes home as he was
                if (WarlordCensus) { StatWarlordArrivals++; Log.Message($"[LivingWorld:warlord-census] band={fighters} points={ctx.points:F0} hadWarlord={f != null} crowned=no"); }
                return;
            }
            if (f == null)
            {
                if (home.Faction != lord.faction) return; // the town fell while its band was on the road: it is not theirs to lead
                if (!Grown(strongest))
                {
                    strongest = null; // the strongest grown one of the band; a band of minors crowns nobody
                    foreach (Pawn p in lord.ownedPawns)
                        if (p.RaceProps.Humanlike && p != leader && Grown(p) && (strongest == null || p.kindDef.combatPower > strongest.kindDef.combatPower)) strongest = p;
                }
                f = Register(strongest, FigureRole.Warlord, home);
                if (WarlordCensus) { StatWarlordArrivals++; if (f != null) StatWarlordCrowns++; Log.Message($"[LivingWorld:warlord-census] band={fighters} points={ctx.points:F0} hadWarlord=False crowned={(f != null ? "yes" : "no")}"); }
                if (f != null)
                {
                    f.visits = 1;
                    RecordColonyVisit(f, lord);
                }
                return;
            }
            if (WarlordCensus) { StatWarlordArrivals++; Log.Message($"[LivingWorld:warlord-census] band={fighters} points={ctx.points:F0} hadWarlord=True crowned=no"); }
            if (!here && (!f.Available || !Swap(lord, strongest, f.pawn, asTrader: false))) return;
            f.visits++;
            RecordColonyVisit(f, lord);
            Careers.Notify_Led(f);
            if (rider != null) Riders.StatSwapped++;
            bool told = Bounties.Notify_TargetOnMap(f, lord.Map);
            told |= Feuds.Notify_AvengerArrived(f, lord);
            // The war band letter already named them: a message is enough next to the raid letter, and none after the bounty's or the avenger's own.
            if (!told) MessageLines.Send("LW_WarlordReturns".Translate(f.pawn.Named("PAWN"), home.Label.Named("HOME"), f.visits.Named("VISITS")), f.pawn, MessageTypeDefOf.ThreatSmall);
        }

        /// <summary>
        /// A friendly faction's ruler may come along with a visit (high goodwill, now and then): the vanilla leader pawn
        /// takes a generated visitor's place. Nothing else changes; if the colony harms them, vanilla handles a dead or
        /// captured leader.
        /// </summary>
        public static int StatRulerVisits;
        /// <summary>Tests: the next possible ruler visit happens (no chance roll).</summary>
        public static bool TestForceRulerVisit;
        public static bool TestRulerVisitEvaluated;

        internal static bool RulerVisits(Lord lord, Settlement home)
        {
            Faction f = lord.faction;
            Pawn ruler = f?.leader;
            string refused = ruler == null ? "no leader" : ruler.Dead ? "leader dead" : ruler.Spawned ? "leader on a map" : !f.HasGoodwill ? "no goodwill"
                : f.PlayerGoodwill < 60 ? $"goodwill {f.PlayerGoodwill}" : !Find.WorldPawns.Contains(ruler) ? "leader not a world pawn"
                : ruler.IsPrisonerOfColony || ruler.IsCaravanMember() || PawnUtility.IsKidnappedPawn(ruler) || PawnUtility.IsTravelingInTransportPodWorldObject(ruler) ? "leader held or on the road"
                : Find.QuestManager.IsReservedByAnyQuest(ruler) ? "leader reserved by a quest" : null;
            FactionState fs = LivingWorldComponent.Instance.StateFor(f);
            if (refused == null && fs != null && FactionState.Since(Find.TickManager.TicksGame, fs.lastRulerVisitTick) < GenDate.TicksPerYear) refused = "visited this year";
            if (refused == null && home != SettlementOps.CapitalOf(f) && Neighbourhood.Home is Map m
                && Find.WorldGrid.ApproxDistanceInTiles(m.Tile, home.Tile) > Neighbourhood.Radius(m.Tile, Neighbours.Range)) refused = "too far from the capital and the colony";
            if (TestForceRulerVisit && Testing.AutoTest.Active)
            {
                // The test only expects a visit when the rules allow one.
                if (refused == null) TestRulerVisitEvaluated = true;
                LWLog.Message($"[figures] ruler visit for {f?.Name}: {refused ?? "possible"}");
            }
            if (refused != null || !(TestForceRulerVisit || Rand.Chance(0.3f))) return false;
            if (!Swap(lord, GivesWay(lord), ruler, asTrader: false)) return false;
            StatRulerVisits++;
            if (fs != null) fs.lastRulerVisitTick = Find.TickManager.TicksGame;
            RulerAudience.Open(ruler, f, home); // the visit comes with a proposal shaped by the ruler's goal
            ChronicleEventDef def = LWChronicleDefOf.LW_RulerVisited;
            LivingWorldComponent.Instance.chronicle.Record(def, def.text.Formatted(Rulers.DisplayName(ruler).Named("NAME"), f.LeaderTitle.Named("TITLE"), f.Name.Named("FACTION"),
                Faction.OfPlayer.Name.Named("COLONY")).Resolve(), f, Faction.OfPlayer, silent: true);
            return true;
        }

        public static int StatFreedReturns;
        /// <summary>Tests: a freed captive always comes along when possible.</summary>
        public static bool TestForceFreed;

        /// <summary>A captive the colony set free becomes a figure of their town, remembering the colonists they liked.</summary>
        public static Figure RegisterFreed(Pawn p, Settlement home, Map map)
        {
            Figure f;
            if (LivingWorldMod.Settings.figures && home != null && Of(p) is { OnceHeld: true } held)
            {
                // Held again and set free this time.
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                if (CapCount(comp) >= MaxFigures) PruneOld(comp);
                f = held;
                f.role = FigureRole.Freed;
                f.sinceTicks = SimClock.Now;
                f.tradedSilver = 0f;
                f.treated = Treatment.Unknown;
                HomeLost(p, home);
            }
            else
            {
                f = Register(p, FigureRole.Freed, home);
                if (f == null) return null;
                f.visits = 1;
            }
            // A freed prisoner has usually left the map by now.
            foreach (Pawn c in LikedColonists(p, map)) Befriend(f, c);
            return f;
        }

        /// <summary>One of the colony now lives in this town, as one of its people: a captive nobody paid for, or somebody who went home. Whoever was known
        /// before they joined the colony keeps their record, and a colonist's parent stays that. Null when nobody is remembered.</summary>
        internal static Figure RegisterFormer(Pawn p, Settlement home)
        {
            if (!LivingWorldMod.Settings.figures || p?.Faction == null || home == null) return null;
            Figure f = Of(p) ?? Register(p, FigureRole.FormerColonist, home);
            if (f == null) return null;
            if (f.role != FigureRole.Kin) f.role = FigureRole.FormerColonist;
            f.status = FigureStatus.Active;
            f.factionId = p.Faction.loadID;
            f.homeId = home.ID;
            f.homeName = home.Label;
            f.name = p.Name?.ToStringFull ?? f.name;
            ResetCache();
            return f;
        }

        /// <summary>Somebody known already came back to this town of their people: it is their home now when their own is gone or in other hands.
        /// Their role, deeds and visits stay. Also with notable people switched off: the record is there, and true when they are switched on again.</summary>
        internal static void HomeLost(Pawn p, Settlement home)
        {
            if (p?.Faction == null || home?.Faction != p.Faction || Of(p) is not Figure f) return;
            if (f.factionId != p.Faction.loadID || f.homeId == home.ID || Commissions.IssuerTown(f.homeId, p.Faction) != null) return;
            f.homeId = home.ID;
            f.homeName = home.Label;
            f.waitingFrom = PlanetTile.Invalid;
            ResetCache();
        }

        /// <summary>The people who once were of the colony and live in this town as its people now.</summary>
        internal static List<Pawn> FormersOf(Settlement home)
        {
            var formers = new List<Pawn>();
            if (!LivingWorldMod.Settings.figures || home?.Faction == null) return formers;
            foreach (Figure f in List)
                if (f.role == FigureRole.FormerColonist && f.homeId == home.ID && f.factionId == home.Faction.loadID && f.Available) formers.Add(f.pawn);
            return formers;
        }

        /// <summary>The freed captive comes along with a visit from their town, with a small gift for the colony.</summary>
        private static bool FreedReturns(Lord lord, Settlement home)
        {
            if (Commissions.IssuerTown(home.ID, lord.faction) != home) return false;
            Figure f = FindFor(home.ID, FigureRole.Freed, lord.faction.loadID);
            if (f == null || !f.Available || !(TestForceFreed || Rand.Chance(0.5f))) return false;
            if (!Swap(lord, GivesWay(lord, youngest: true), f.pawn, asTrader: false)) return false;
            f.visits++;
            StatFreedReturns++;
            int gift = Mathf.RoundToInt(Rand.Range(60f, 160f) / 10f) * 10;
            TaggedString text = Commissions.PaySilver(lord.Map, gift)
                ? "LW_FreedReturnsText".Translate(f.pawn.Named("PAWN"), home.Label.Named("HOME"), gift.Named("SILVER"))
                : "LW_Audit_Visit".Translate(f.pawn.Named("PAWN"));
            Find.LetterStack.ReceiveLetter("LW_FreedReturnsLabel".Translate(f.pawn.LabelShort), text, LetterDefOf.PositiveEvent, f.pawn, f.pawn.Faction);
            return true;
        }

        private static void TravellerArrived(Lord lord, Settlement home)
        {
            Pawn guest = null;
            foreach (Pawn p in lord.ownedPawns)
                if (p.RaceProps.Humanlike && p.Spawned && !p.mindState.wantsToTradeWithColony // not the group's small trader
                    && (guest == null || p.ageTracker.AgeBiologicalYears > guest.ageTracker.AgeBiologicalYears)) guest = p;
            if (guest == null) return;
            Figure f = FindFor(home.ID, FigureRole.Traveller, guest.Faction?.loadID ?? -1);
            if (f == null)
            {
                f = Register(guest, FigureRole.Traveller, home);
                if (f != null)
                {
                    f.visits = 1;
                    RecordColonyVisit(f, lord);
                }
                return;
            }
            if (!f.Available || !Swap(lord, GivesWay(lord), f.pawn, asTrader: false)) return;
            f.visits++;
            RecordColonyVisit(f, lord);
            MessageLines.Send("LW_TravellerReturns".Translate(f.pawn.Named("PAWN"), home.Label.Named("HOME"), f.visits.Named("VISITS")), f.pawn, MessageTypeDefOf.PositiveEvent);
        }

        /// <summary>
        /// Travellers who only pass by: the traveller you know from their town may be one of them. Nobody new is remembered, nobody brings a gift, and no message
        /// is added. The game has shown the first of the group by name already, so that one stays.
        /// </summary>
        private static void TravellerPasses(Lord lord, Settlement home)
        {
            Figure f = FindFor(home.ID, FigureRole.Traveller, lord.faction.loadID);
            if (f == null || !f.Available || Invitations.Reserves(f)) return;
            Pawn guest = null;
            for (int i = 1; i < lord.ownedPawns.Count; i++)
                if (lord.ownedPawns[i] is { Spawned: true, RaceProps.Humanlike: true } p && !RememberMeCompat.Returned(p)
                    && (guest == null || p.ageTracker.AgeBiologicalYears > guest.ageTracker.AgeBiologicalYears)) guest = p;
            if (guest == null || !Swap(lord, guest, f.pawn, asTrader: false)) return;
            f.visits++;
            RecordColonyVisit(f, lord);
        }

        // The stamp witnesses this pawn at the colony. The group's town attribution is independent.
        private static void RecordColonyVisit(Figure figure, Lord lord)
        {
            if (!KnownVoices.CanRead(out _) || lord?.Map is not { IsPlayerHome: true } map
                || figure?.pawn is not { Spawned: true } pawn || pawn.Map != map || !Find.Maps.Contains(map)
                || lord.ownedPawns?.Contains(pawn) != true) return;
            int now = SimClock.TicksAbs;
            if (figure.visits == 1) figure.firstColonyVisitAbs = now;
            figure.lastColonyVisitAbs = now;
        }

        /// <summary>The oldest or the youngest of a group: they make room for somebody we know. Never the group's small trader, nor a colonist another mod brought back.</summary>
        internal static Pawn GivesWay(Lord lord, bool youngest = false)
        {
            Pawn stand = null;
            foreach (Pawn p in lord.ownedPawns)
                if (p.RaceProps.Humanlike && p.Spawned && !p.mindState.wantsToTradeWithColony && !RememberMeCompat.Returned(p)
                    && (stand == null || (youngest ? p.ageTracker.AgeBiologicalYears < stand.ageTracker.AgeBiologicalYears
                        : p.ageTracker.AgeBiologicalYears > stand.ageTracker.AgeBiologicalYears))) stand = p;
            return stand;
        }

        /// <summary>Puts a world pawn in the place of a freshly generated one (same spot, same lord, same goods).</summary>
        internal static bool Swap(Lord lord, Pawn generated, Pawn figure, bool asTrader)
        {
            Map map = lord?.Map;
            if (map == null || generated?.Spawned != true || figure == null || figure.Faction != generated.Faction || RememberMeCompat.Returned(generated) || !lord.CanAddPawn(figure)) return false;
            if (!GiddyUpCompat.TryPrepare(lord, generated, figure, out var mountHandoff)) return false;
            IntVec3 cell = generated.Position;
            // A mounted rider keeps its jobs until the lord accepts the replacement.
            if (mountHandoff == null)
            {
                generated.jobs?.StopAll();
                map.reservationManager.ReleaseAllClaimedBy(generated);
            }
            if (Find.WorldPawns.Contains(figure)) Find.WorldPawns.RemovePawn(figure);
            // Vanilla may have made them the small trader of an earlier visit, and that mark goes home with them.
            if (!asTrader) figure.mindState.wantsToTradeWithColony = false;
            GenSpawn.Spawn(figure, cell, map);
            figure.jobs?.StopAll();
            figure.jobs?.ClearQueuedJobs();
            int originalCount = lord.numPawnsEverGained;
            lord.AddPawn(figure);
            if (figure.GetLord() != lord || mountHandoff?.TryTransfer(generated, figure) == false)
            {
                bool staged = figure.GetLord() == lord;
                if (staged) lord.RemovePawn(figure);
                lord.numPawnsEverGained = originalCount;
                figure.DeSpawn();
                Find.WorldPawns.PassToWorld(figure);
                if (staged) lord.CurLordToil?.UpdateAllDuties();
                return false;
            }
            if (mountHandoff != null)
            {
                generated.jobs?.StopAll();
                map.reservationManager.ReleaseAllClaimedBy(generated);
            }
            if (asTrader)
            {
                // The merchant takes over the generated trader's goods and trade; a warlord keeps their own kit.
                if (figure.inventory != null && generated.inventory != null)
                {
                    figure.inventory.innerContainer.ClearAndDestroyContents();
                    generated.inventory.innerContainer.TryTransferAllToContainer(figure.inventory.innerContainer);
                }
                figure.mindState.wantsToTradeWithColony = true;
                PawnComponentsUtility.AddAndRemoveDynamicComponents(figure, actAsIfSpawned: true);
                if (figure.trader != null) figure.trader.traderKind = generated.trader?.traderKind;
            }
            // Animals the generated pawn was leading on a rope follow the figure instead (their jobs pointed at the old pawn).
            if (generated.roping != null && figure.roping != null)
                foreach (Pawn ropee in new List<Pawn>(generated.roping.Ropees))
                {
                    // Drop first: RopePawn does not take the animal off the old holder's list, and destroying the
                    // generated pawn would then cut the new rope while the figure still counts the animal as led.
                    generated.roping.DropRope(ropee);
                    figure.roping.RopePawn(ropee);
                    ropee.jobs?.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
                }
            lord.RemovePawn(generated);
            lord.numPawnsEverGained--; // AddPawn counted the figure; the generated pawn it replaced must not count too (flee threshold)
            // A placeholder the generator made is destroyed; a pawn someone knows (a figure, a former colonist, anyone with a relation to a living
            // or dead person) goes back to the world. So does the faction's leader, whom vanilla may draw for any pawn of a leader kind.
            if (generated.Faction?.leader == generated || ShouldKeep(generated) || Of(generated) != null || PawnUtility.EverBeenColonistOrTameAnimal(generated)
                || generated.relations?.RelatedToAnyoneOrAnyoneRelatedToMe == true)
            {
                generated.DeSpawn();
                if (!Find.WorldPawns.Contains(generated)) Find.WorldPawns.PassToWorld(generated);
            }
            else generated.Destroy();
            // Duties (animals following a caravan member, guards around the trader) may point at the pawn just replaced.
            lord.CurLordToil?.UpdateAllDuties();
            return true;
        }

        /// <summary>A figure died (anywhere); a colonist's death may settle a feud.</summary>
        public static void Notify_Died(Pawn p, DamageInfo? dinfo, Hediff exactCulprit = null)
        {
            if (LivingWorldComponent.Instance is not { preparedForRemoval: false } || LivingWorldMod.PreparingForRemoval) return;
            Corpse body = p.Corpse;
            if (p.Faction == Faction.OfPlayer && p.RaceProps.Humanlike)
            {
                Feuds.Notify_ColonistDied(LivingWorldComponent.Instance, p, dinfo, exactCulprit);
                // A figure's kill: a warlord who takes enough colonists' lives becomes dread.
                if (dinfo?.Instigator is Pawn killer && Of(killer) is Figure kf && kf.Alive)
                {
                    kf.kills++;
                    Careers.TellRenown(kf);
                }
            }
            Figure f = Of(p);
            if (f == null || Wards.Notify_Died(p, f, dinfo, exactCulprit)) return;
            bool deathGrudge = false;
            int vendettaCause = -1;
            try
            {
                if (f.role == FigureRole.Heir && f.status == FigureStatus.Retired) f.status = FigureStatus.Dead;
                if (f.status != FigureStatus.Active) return;
                f.status = FigureStatus.Dead;
                Commissions.EndGone(f);
                PurchaseOrders.Notify_FigureFate(f);
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                Faction faction = comp.FactionById(f.factionId);
                Settlement home = Commissions.IssuerTown(f.homeId, faction);
                // The colony's doing: its blow, its home, or a colonist downed them and they died of it (anywhere: a caravan's fight too).
                Pawn slayer = Feuds.SlayerOf(f, dinfo);
                // A death on the colony's map is deliberately credited to the colony even without a player instigator.
                // A player can therefore read a natural death there as the colony's doing.
                bool byPlayer = dinfo?.Instigator?.Faction == Faction.OfPlayer || (p.MapHeld != null && p.MapHeld.IsPlayerHome) || slayer != null;
                ChronicleEventDef def = f.role == FigureRole.Warlord ? LWChronicleDefOf.LW_WarlordFell : LWChronicleDefOf.LW_FigureDied;
                string where = p.MapHeld?.Parent?.Label ?? "LW_Figure_FarAway".Translate().Resolve();
                bool warlordByPlayer = f.role == FigureRole.Warlord && byPlayer;
                // The fall is recorded before the feud it causes, so the chronicle keeps cause ahead of effect; a warlord
                // the colony slew holds its letter back until the feud outcome is known (one letter per feud).
                ChronicleEntry e = comp.chronicle.Record(def, def.text.Formatted(f.name.Named("NAME"), f.RoleLabel.Named("ROLE"), where.Named("PLACE"),
                    (faction?.Name ?? "?").Named("FACTION")).Resolve(), faction, byPlayer ? Faction.OfPlayer : null, home, silent: warlordByPlayer);
                AddDeed(f, e);
                Bounties.Notify_TargetDied(f, byPlayer);
                if (slayer != null)
                    Legends.Add(slayer, "LW_Deed_SlewFigure".Translate(f.name, f.RoleLabel).Resolve());
                if (warlordByPlayer)
                {
                    // The home town is weakened and its people swear revenge.
                    if (home?.GetComponent<CompSettlementLife>() is { initialized: true } life)
                        life.garrison *= 0.85f;
                    FactionState fs = comp.StateFor(faction);
                    Diplomacy.AddGrudge(fs, Faction.OfPlayer, 25f, "LW_Grudge_KilledWarlord".Translate(f.name).Resolve());
                    deathGrudge = fs != null;
                    // Slaying a sworn avenger closes it and calls off its return raid, which would block this one.
                    if (Feuds.Notify_WarlordSlain(comp, f, slayer, home) == FeudOutcome.None) comp.chronicle.Announce(e);
                    if (faction is { defeated: false } && Revenge.Schedule(faction, home?.ID ?? -1, e.id)) vendettaCause = e.id;
                }
                else if (f.FeudOpen) Feuds.Close(comp, f, null); // an avenger dead by other hands: the oath dies with them
                FriendsInside.Notify_FigureDied(f, p);
            }
            finally
            {
                // Registering the avenger can prune f. Keep the reference and the effects of this particular death.
                try { WarDead.Notify_Died(p, body, dinfo, f, deathGrudge, vendettaCause); }
                catch (System.Exception e) { LWLog.ErrorOnce("war dead death: " + e, 0x4c570c04); }
                finally
                {
                    // The body request needs the capture status. The prisoner sweep may be a day away.
                    if (f.status == FigureStatus.Captured && p.Dead)
                    {
                        f.status = FigureStatus.Dead;
                        ResetCache();
                    }
                }
            }
        }

        /// <summary>A figure became the player's prisoner or joined the player.</summary>
        public static void Notify_FactionOrGuestChanged(Pawn p)
        {
            if (LivingWorldComponent.Instance is not { preparedForRemoval: false } || LivingWorldMod.PreparingForRemoval) return;
            Invitations.Notify_FactionOrGuestChanged(p);
            if (Wards.IsGuest(p)) return; // he joins for a season and goes home again: his figure stays the active heir
            Figure f = Of(p);
            if (f == null) return;
            if (f.status == FigureStatus.Captured && p.Faction != null && p.Faction.loadID == f.factionId && !p.IsPrisoner)
            {
                f.status = FigureStatus.Active; // released or escaped: back to their people
                return;
            }
            // Raised from the dead, then captured or recruited: the record follows the living.
            if (f.status == FigureStatus.Dead && !p.Dead && (p.Faction == Faction.OfPlayer || p.IsPrisonerOfColony)) f.status = FigureStatus.Active;
            if (f.status != FigureStatus.Active) return;
            if (p.Faction == Faction.OfPlayer) f.status = FigureStatus.Joined;
            else if (p.IsPrisonerOfColony) f.status = FigureStatus.Captured;
            else return;
            Commissions.EndGone(f); // they cannot deliver now (joined the colony or in its cells)
            PurchaseOrders.Notify_FigureFate(f);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            bool feudJoin = f.FeudOpen;
            ChronicleEventDef def = f.status == FigureStatus.Joined ? LWChronicleDefOf.LW_FigureJoined : LWChronicleDefOf.LW_FigureCaptured;
            ChronicleEntry e = comp.chronicle.Record(def, def.text.Formatted(f.name.Named("NAME"), f.RoleLabel.Named("ROLE")).Resolve(),
                comp.FactionById(f.factionId), Faction.OfPlayer, silent: feudJoin);
            AddDeed(f, e);
            // The sworn avenger in the colony's hands: the feud is broken.
            if (feudJoin) Feuds.Close(comp, f, LWChronicleDefOf.LW_FeudBroken);
        }

        /// <summary>A completed deal with a visiting merchant figure: remember the silver that settled and make the
        /// negotiator a friend. Gated on the effective figures setting and on removal preparation: a world with figures
        /// switched off, or a save prepared for removing the mod, writes nothing new.</summary>
        public static void Notify_Traded(Pawn trader, Pawn negotiator, float silver)
        {
            if (!LivingWorldMod.Settings.figures || LivingWorldMod.PreparingForRemoval) return;
            if (trader == null || Of(trader) is not Figure f) return;
            if (!f.OnceHeld) f.tradedSilver += silver;
            if (negotiator != null) Befriend(f, negotiator);
        }

        /// <summary>The colonists a figure remembers at most (the oldest goes first).</summary>
        internal const int MaxFriends = 8;

        /// <summary>The figure now knows this colonist (they will greet them on a later visit).</summary>
        public static void Befriend(Figure f, Pawn colonist)
        {
            if (f == null || colonist == null || f.friends.Contains(colonist.thingIDNumber)) return;
            f.friends.Add(colonist.thingIDNumber);
            if (f.friends.Count > MaxFriends) f.friends.RemoveAt(0);
        }
    }

    [HarmonyPatch(typeof(WorldPawnGC), "GetCriticalPawnReason")]
    public static class Patch_WorldPawnGC_GetCriticalPawnReason
    {
        public static void Postfix(Pawn pawn, ref string __result)
        {
            if (HookGuard.Asked(typeof(Patch_WorldPawnGC_GetCriticalPawnReason))) return;
            if (__result == null && Figures.ShouldKeep(pawn)) __result = "LivingWorldFigure";
        }
    }

    /// <summary>Vanilla must not reuse a figure (active or retired) as a random pawn of some group: the mod brings them back itself.</summary>
    [HarmonyPatch(typeof(PawnGenerator), "IsValidCandidateToRedress")]
    public static class Patch_PawnGenerator_IsValidCandidateToRedress_Figures
    {
        public static void Postfix(Pawn pawn, ref bool __result)
        {
            if (HookGuard.Asked(typeof(Patch_PawnGenerator_IsValidCandidateToRedress_Figures))) return;
            if (__result && LivingWorldComponent.Instance != null && Figures.ShouldKeep(pawn)) __result = false;
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill), typeof(DamageInfo?), typeof(Hediff))]
    public static class Patch_Pawn_Kill_Figures
    {
        internal static void Prefix(Pawn __instance, out PrisonerRecord __state)
        {
            __state = null;
            try { __state = Prisoners.DeathRecordAtEntry(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("prisoner death: " + e, 0x4c570c05); }
            try { Wards.Notify_Falling(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("guest heir death: " + e, 0x4c570e0b); }
        }

        internal static void Postfix(Pawn __instance, DamageInfo? dinfo, Hediff exactCulprit, PrisonerRecord __state)
        {
            if (__instance?.health?.Dead != true) return;

            // Defer the captive write until observation. A cancelled, reversed or unwound call
            // can drop its wrapper-local snapshot without restoring a record or releasing ancestry.
            if (__state != null)
            {
                try { Prisoners.MarkDeathInCaptivity(__instance, __state); }
                catch (Exception e) { LWLog.ErrorOnce("prisoner death: " + e, 0x4c570c05); }
            }

            // Whoever preached at home need not be a figure.
            try { FaithSpread.StopPreaching(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("preacher death: " + e, 0x4c570c13); }

            try { Figures.Notify_Died(__instance, dinfo, exactCulprit); }
            catch (Exception e) { LWLog.ErrorOnce("figure death: " + e, 0x4c570c06); }

            try { Mourners.Notify_Died(__instance); }
            catch (Exception e) { LWLog.ErrorOnce("mourner death: " + e, 0x4c574d01); }
        }
    }

    [HarmonyPatch(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.SetGuestStatus))]
    public static class Patch_GuestTracker_SetGuestStatus_Figures
    {
        public static void Postfix(Pawn ___pawn)
        {
            if (___pawn != null && LivingWorldComponent.Instance != null) Figures.Notify_FactionOrGuestChanged(___pawn);
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.SetFaction))]
    public static class Patch_Pawn_SetFaction_Figures
    {
        public static void Postfix(Pawn __instance)
        {
            if (LivingWorldComponent.Instance != null && Current.ProgramState == ProgramState.Playing) Figures.Notify_FactionOrGuestChanged(__instance);
        }
    }
    internal enum InviteSwap : byte { Refused, RecoveredError, Prepared }

    internal sealed class InviteTransfer : IThingHolder
    {
        internal readonly VisitExecution visit;
        internal readonly Pawn parent, displaced;
        internal readonly Lord lord;
        internal readonly Figure figure;
        internal readonly CompSettlementLife town;
        internal readonly int slot, lordSlot, everGained, silverBefore;
        internal readonly bool retainedInWorld;
        internal readonly IntVec3 cell;
        internal readonly ThingOwner<Pawn> held;
        internal int silverDelta;
        internal bool committed, rollingBack, rolledBack, detachStarted, slotsWritten, slotsRestored, displacedRestored, guestRestored;
        internal int pawnCredits;
        internal Action restoreGuest;

        internal InviteTransfer(VisitExecution visit, Lord lord, int slot, Pawn parent)
        {
            this.visit = visit;
            this.lord = lord;
            this.slot = slot;
            this.parent = parent;
            figure = Invitations.LiveFigure(visit.booking.figureId);
            town = Invitations.LiveTown(visit.booking.townId);
            displaced = visit.roster[slot];
            lordSlot = lord.ownedPawns.IndexOf(displaced);
            everGained = lord.numPawnsEverGained;
            cell = displaced.Position;
            silverBefore = visit.initialSilverByPawn[displaced];
            retainedInWorld = Figures.WasRetainedInWorld(parent);
            held = new ThingOwner<Pawn>(this, oneStackOnly: true);
        }

        public IThingHolder ParentHolder => null;
        public ThingOwner GetDirectlyHeldThings() => held;
        public void GetChildHolders(List<IThingHolder> children) => ThingOwnerUtility.AppendThingHoldersFromThings(children, held);

        internal bool OwnsParent(Pawn pawn) => pawn == parent && Figures.HasSpawnedMapCustody(parent, visit.map) && parent.lord == lord
            && !Figures.HasWorldCustody(parent) && lord.ownedPawns.Count(p => p == parent) == 1;
    }

    public static partial class Figures
    {
        private static readonly FieldInfo InviteLetterQueue = AccessTools.DeclaredField(typeof(LetterStack), "letterQueue");
        private static readonly FieldInfo InviteLiveMessages = AccessTools.DeclaredField(typeof(Messages), "liveMessages");
        private static readonly AccessTools.FieldRef<WorldPawns, HashSet<Pawn>> AliveWorldPawns =
            AccessTools.FieldRefAccess<WorldPawns, HashSet<Pawn>>("pawnsAlive");
        private static readonly AccessTools.FieldRef<WorldPawns, HashSet<Pawn>> MothballedWorldPawns =
            AccessTools.FieldRefAccess<WorldPawns, HashSet<Pawn>>("pawnsMothballed");
        private static readonly AccessTools.FieldRef<WorldPawns, HashSet<Pawn>> DeadWorldPawns =
            AccessTools.FieldRefAccess<WorldPawns, HashSet<Pawn>>("pawnsDead");

        // SpawnSetup adds the pawn to the map's ThingOwner. DeSpawn removes it.
        internal static bool HasSpawnedMapCustody(Pawn pawn, Map map) =>
            pawn is { Spawned: true, holdingOwner: not null } && map != null && pawn.Map == map && pawn.holdingOwner == map.spawnedThings;

        internal static bool HasWorldCustody(Pawn pawn)
        {
            WorldPawns world = Find.WorldPawns;
            return AliveWorldPawns(world).Contains(pawn) || MothballedWorldPawns(world).Contains(pawn) || DeadWorldPawns(world).Contains(pawn);
        }

        internal static bool WasRetainedInWorld(Pawn pawn) => Find.WorldPawns.ForcefullyKeptPawns.Contains(pawn);

        internal static bool CanReplacePublishedPawn(VisitExecution visit, Pawn pawn) =>
            PublicationExclusion(visit, pawn) == null;

        private static string PublicationExclusion(VisitExecution visit, Pawn pawn)
        {
            if (pawn == null) return "missing pawn";
            if (Invitations.QuestReserved(pawn)) return "quest reservation";
            if (pawn.IsBorrowedByAnyFaction()) return "borrowed by a faction";
            if (PawnUtility.IsKidnappedPawn(pawn)) return "kidnapped";
            if (QuestPublishesPawn(pawn)) return "quest look target or unreadable quest manager";
            return PublishedTargetExclusion(pawn) ?? StandInExclusion(visit, pawn);
        }

        private static string StandInExclusion(VisitExecution visit, Pawn pawn)
        {
            if (visit?.preSpawnPawns == null) return "missing pre-spawn ownership snapshot";
            if (visit.preSpawnPawns.Contains(pawn)) return "pre-existing pawn in ownership snapshot";
            if (visit.workerType == InviteWorker.Hospitality && visit.freshGuests?.Contains(pawn) != true) return "no fresh guest provenance";
            if (pawn.Faction?.leader == pawn) return "faction leader";
            if (Of(pawn) != null) return "registered figure";
            if (RememberMeCompat.Returned(pawn)) return "returned colonist";
            if (PawnUtility.EverBeenColonistOrTameAnimal(pawn)) return "former colonist or colony animal";
            if (pawn.IsPrisoner || pawn.IsSlave || pawn.teleporting) return "captive or teleporting";
            if (Invitations.InBorrowedCustody(pawn)) return "borrowed custody";
            if (pawn.relations?.RelatedToAnyoneOrAnyoneRelatedToMe != false) return "existing relations or missing relation tracker";
            if (pawn.roping?.HasAnyRope == true) return "roped";
            if (Invitations.InKidnapCustody(pawn)) return "kidnap custody";
            if (Invitations.HasDirectQuestReservation(pawn)) return "direct quest reservation";
            return null;
        }

        private static bool TargetsPawn(LookTargets targets, Pawn pawn) =>
            targets?.targets?.Any(t => ReferenceEquals(t.Thing, pawn)) == true;

        private static bool QuestPublishesPawn(Pawn pawn) => Find.QuestManager == null
            || Find.QuestManager.QuestsListForReading.Any(q => q.QuestLookTargets.Any(t => ReferenceEquals(t.Thing, pawn)));

        private static string PublishedTargetExclusion(Pawn pawn)
        {
            LetterStack stack = Find.LetterStack;
            if (stack == null || Find.Archive == null
                || InviteLetterQueue?.GetValue(stack) is not List<Letter> queued
                || InviteLiveMessages?.GetValue(null) is not List<Message> messages) return "unreadable letter, archive or message sources";
            if (Find.Archive.ArchivablesListForReading.Any(a => TargetsPawn(a.LookTargets, pawn))) return "archive look target";
            if (stack.LettersListForReading.Any(l => TargetsPawn(l?.lookTargets, pawn))) return "active letter look target";
            if (queued.Any(l => TargetsPawn(l?.lookTargets, pawn))) return "queued letter look target";
            if (messages.Any(m => TargetsPawn(m?.lookTargets, pawn))) return "live message look target";
            return null;
        }

        internal static bool NeutralRosterMatches(VisitExecution visit, Pawn displaced = null, Pawn parent = null, int slot = -1)
        {
            List<Pawn> stored = visit.parms.storeGeneratedNeutralPawns;
            if (!ReferenceEquals(stored, visit.neutralStore)) return false;
            if (stored == null) return true;
            if (visit.neutralPrefix == null || visit.originalPawns == null || stored.Count != visit.neutralPrefix.Length + visit.originalPawns.Length) return false;
            int offset = visit.neutralPrefix.Length;
            for (int i = 0; i < offset; ++i)
                if (!ReferenceEquals(stored[i], visit.neutralPrefix[i])) return false;
            for (int i = 0; i < visit.originalPawns.Length; ++i)
                if (!ReferenceEquals(stored[offset + i], i == slot ? parent : visit.originalPawns[i])) return false;
            return displaced == null || stored.Count(p => p == displaced) == (slot < 0 ? 1 : 0);
        }

        internal static int FindInviteReplacement(VisitExecution visit)
        {
            if (visit?.roster == null || visit.lord == null) return -1;
            if (!NeutralRosterMatches(visit))
            {
                visit.observeReplacement?.Invoke(-1, null, "storeGeneratedNeutralPawns reference, prefix or appended roster changed");
                return -1;
            }
            int index = -1;
            Pawn best = null;
            for (int i = 0; i < visit.roster.Count; ++i)
            {
                Pawn pawn = visit.roster[i];
                string exclusion = ReplacementExclusion(visit, i, pawn);
                visit.observeReplacement?.Invoke(i, pawn, exclusion);
                if (exclusion != null) continue;
                if (best == null || pawn.ageTracker.AgeBiologicalTicks > best.ageTracker.AgeBiologicalTicks
                    || (pawn.ageTracker.AgeBiologicalTicks == best.ageTracker.AgeBiologicalTicks && pawn.thingIDNumber < best.thingIDNumber))
                {
                    best = pawn;
                    index = i;
                }
            }
            return index;
        }

        private static bool ReplaceableMember(VisitExecution visit, int i, Pawn pawn) =>
            ReplacementExclusion(visit, i, pawn) == null;

        private static string ReplacementExclusion(VisitExecution visit, int i, Pawn pawn)
        {
            if (pawn == null) return "missing pawn";
            if (pawn.GetLord() != visit.lord) return "different lord on ownership query";
            if (Find.WorldPawns.Contains(pawn)) return "still in WorldPawns";
            return PublicationExclusion(visit, pawn) ?? MemberExclusion(visit, i, pawn);
        }

        private static bool MatchesReplaceableMember(VisitExecution visit, int i, Pawn pawn) =>
            MemberExclusion(visit, i, pawn) == null;

        private static string MemberExclusion(VisitExecution visit, int i, Pawn pawn)
        {
            if (pawn is not { Dead: false, Destroyed: false, Discarded: false }) return "not a live pawn";
            if (!HasSpawnedMapCustody(pawn, visit.map)) return "not spawned under the visit map's owner";
            if (pawn.mindState == null || pawn.ageTracker == null || pawn.story == null || pawn.Name == null || !pawn.RaceProps.Humanlike)
                return "non-humanlike or missing visitor trackers";
            if (pawn.Faction != visit.lord.faction || pawn.lord != visit.lord
                || visit.lord.ownedPawns.Count(p => p == pawn) != 1 || HasWorldCustody(pawn)) return "faction, lord or world custody mismatch";
            if (pawn.mindState.wantsToTradeWithColony || pawn.trader?.traderKind != null) return "active trader";
            if (visit.originalPawns == null || i >= visit.originalPawns.Length || visit.originalPawns[i] != pawn
                || i >= visit.roster.Count || visit.roster[i] != pawn || visit.roster.Count(p => p == pawn) != 1
                || !visit.initialSilverByPawn.ContainsKey(pawn)) return "original roster slot or membership changed";
            if (visit.neutralStore != null && visit.neutralStore.Count(p => p == pawn) != 1) return "duplicate or missing stored neutral pawn";
            return StandInExclusion(visit, pawn);
        }

        internal static InviteSwap TrySwapInvited(VisitExecution visit, Lord lord, List<Pawn> original, int index, Pawn parent, out InviteTransfer transfer)
        {
            transfer = null;
            if (visit == null || visit.transferTaken || lord == null || lord != visit.lord || original == null || original != visit.roster
                || index < 0 || index >= original.Count)
                return RefuseTransfer(visit, "transfer entry or roster mismatch");
            if (parent?.story == null || parent.Name == null || parent.mindState == null)
                return RefuseTransfer(visit, "parent is missing story, name or mind state");
            if (parent.Faction != lord.faction || !Find.WorldPawns.Contains(parent) || parent.Spawned || parent.holdingOwner != null)
                return RefuseTransfer(visit, "parent faction or world ownership changed");
            visit.transferTaken = true;
            InviteTransfer handle = null;
            try
            {
                Pawn displaced = original[index];
                if (!lord.CanAddPawn(parent)) return RefuseTransfer(visit, "visiting lord refused parent");
                string exclusion = MemberExclusion(visit, index, displaced);
                if (exclusion != null) return RefuseTransfer(visit, exclusion);
                handle = new InviteTransfer(visit, lord, index, parent);
                if (visit.workerType == InviteWorker.Hospitality && !HospitalityCompat.CaptureInviteGuestState(parent, visit, out handle.restoreGuest))
                    return RefuseTransfer(visit, "guest state could not be captured");
                if (Invitations.QuestReserved(parent)) return RefuseTransfer(visit, "parent became quest reserved");
                exclusion = ReplacementExclusion(visit, index, displaced);
                if (exclusion != null) return RefuseTransfer(visit, exclusion);
                if (!FreeTransferParent(handle) || !LivingUnowned(parent) || parent.lord != null || !HasWorldCustody(parent))
                    return RefuseTransfer(visit, "parent is no longer free in WorldPawns");
                if (!UnchangedTransferLists(handle)) return RefuseTransfer(visit, "roster or stored neutral list changed during preparation");
                visit.transfer = handle;
                Find.WorldPawns.RemovePawn(parent);
                if (!FreeTransferParent(handle) || !LivingUnowned(parent) || parent.lord != null || HasWorldCustody(parent))
                    return RefuseTransfer(visit, "parent custody changed during world removal", handle);
                GenSpawn.Spawn(parent, handle.cell, visit.map);
                if (parent.GetLord() != null || !lord.CanAddPawn(parent) || !DetachedOnVisitMap(handle, parent) || !FreeTransferParent(handle))
                    return RefuseTransfer(visit, "parent custody or lord acceptance changed during spawn", handle);
                AddTransferPawn(handle, parent);
                if (!MatchesReplaceableMember(visit, index, displaced) || !PreparedParent(handle) || !UnchangedTransferLists(handle))
                    return RefuseTransfer(visit, "ownership or roster changed during AddPawn", handle);
                displaced.jobs?.StopAll();
                visit.map.reservationManager.ReleaseAllClaimedBy(displaced);
                if (!ReplaceableMember(visit, index, displaced) || !PreparedParent(handle)
                    || !UnchangedTransferLists(handle)) return RefuseTransfer(visit, "ownership or roster changed while releasing reservations", handle);
                handle.detachStarted = true;
                lord.RemovePawn(displaced);
                if (!ProbeRestorable(displaced) || !DetachedOnVisitMap(handle, displaced) || !Restorable(displaced, lord)
                    || !PreparedParent(handle)) return RefuseTransfer(visit, "ownership changed during stand-in lord removal", handle);
                displaced.DeSpawn();
                if (!LivingUnowned(displaced) || displaced.lord != null || !Restorable(displaced, lord)
                    || !PreparedParent(handle)) return RefuseTransfer(visit, "ownership changed during stand-in despawn", handle);
                if (!handle.held.TryAdd(displaced, canMergeWithExistingStacks: false))
                    return RefuseTransfer(visit, "could not hold the displaced pawn", handle);
                if (!HeldStandIn(handle) || !PreparedParent(handle) || !UnchangedTransferLists(handle)
                    || handle.lordSlot < 0 || handle.lordSlot >= lord.ownedPawns.Count)
                    return RefuseTransfer(visit, "ownership or roster changed before writing the slots", handle);
                RemoveTransferCredits(handle);
                int actualIndex = lord.ownedPawns.IndexOf(parent);
                lord.ownedPawns.RemoveAt(actualIndex);
                lord.ownedPawns.Insert(handle.lordSlot, parent);
                original[index] = parent;
                if (visit.neutralStore != null) visit.neutralStore[visit.neutralPrefix.Length + index] = parent;
                handle.slotsWritten = true;
                transfer = handle;
                return InviteSwap.Prepared;
            }
            catch (Exception error)
            {
                if (handle != null && visit.transfer == handle) RollbackInvited(handle);
                LWLog.Error("invitation pawn transfer: " + error);
                return InviteSwap.RecoveredError;
            }
        }

        private static InviteSwap RefuseTransfer(VisitExecution visit, string reason, InviteTransfer handle = null)
        {
            if (visit != null) visit.transferRefusal = reason;
            if (handle != null) RollbackInvited(handle);
            return InviteSwap.Refused;
        }

        // Collect extensible evidence before reading the fields used by the seal.
        internal static bool ProbePreparedRoster(InviteTransfer handle)
        {
            foreach (Pawn pawn in handle.visit.roster.ToArray())
                if (pawn == null || pawn.GetLord() != handle.lord || Find.WorldPawns.Contains(pawn)) return false;
            return true;
        }

        internal static bool MatchesPreparedOwnership(InviteTransfer handle)
        {
            if (handle == null || handle.rollingBack || handle.slotsRestored || handle.committed) return false;
            VisitExecution visit = handle.visit;
            Pawn parent = handle.parent, displaced = handle.displaced;
            if (handle.lord.LordJob != visit.job || !PreparedParent(handle) || !HeldStandIn(handle)
                || handle.lord.numPawnsEverGained != handle.everGained
                || visit.roster.Count != visit.originalPawns.Length || visit.roster.Count(p => p == parent) != 1
                || !NeutralRosterMatches(visit, displaced, parent, handle.slot))
                return false;
            for (int i = 0; i < visit.roster.Count; ++i)
            {
                Pawn pawn = visit.roster[i];
                if (pawn != (i == handle.slot ? parent : visit.originalPawns[i]) || !HasSpawnedMapCustody(pawn, visit.map)
                    || pawn.lord != handle.lord || pawn.Faction != visit.party.Faction
                    || handle.lord.ownedPawns.Count(p => p == pawn) != 1 || HasWorldCustody(pawn)) return false;
            }
            return true;
        }

        internal static bool RetainsStandIn(InviteTransfer handle) => StandInExclusion(handle.visit, handle.displaced) == null;

        private static bool UnchangedTransferLists(InviteTransfer handle) => handle.slot < handle.visit.roster.Count
            && handle.visit.roster[handle.slot] == handle.displaced && !handle.visit.roster.Any(p => ReferenceEquals(p, handle.parent))
            && handle.visit.neutralStore?.Any(p => ReferenceEquals(p, handle.parent)) != true && NeutralRosterMatches(handle.visit);

        private static bool DetachedOnVisitMap(InviteTransfer handle, Pawn pawn) =>
            HasSpawnedMapCustody(pawn, handle.visit.map) && pawn.lord == null && !HasWorldCustody(pawn);

        private static bool ProbeRestorable(Pawn pawn) => !Invitations.QuestReserved(pawn)
            && !pawn.IsBorrowedByAnyFaction() && !PawnUtility.IsKidnappedPawn(pawn) && !pawn.IsQuestLodger();

        private static bool FreeTransferParent(InviteTransfer handle) => SafeCustody(handle.parent, handle.lord)
            && handle.parent.Faction.leader != handle.parent && !Invitations.HasDirectQuestReservation(handle.parent);

        private static bool PreparedParent(InviteTransfer handle) => handle.OwnsParent(handle.parent)
            && SafeCustody(handle.parent, handle.lord) && !Invitations.HasDirectQuestReservation(handle.parent);

        private static bool HeldStandIn(InviteTransfer handle) => handle.displaced.holdingOwner == handle.held
            && !handle.displaced.Spawned && handle.displaced.lord == null && Restorable(handle.displaced, handle.lord);

        private static bool Restorable(Pawn pawn, Lord lord) => SafeCustody(pawn, lord)
            && !HasWorldCustody(pawn) && !Invitations.HasDirectQuestReservation(pawn);

        private static bool SafeCustody(Pawn pawn, Lord lord) =>
            !pawn.Dead && !pawn.Destroyed && !pawn.Discarded && pawn.Faction == lord.faction
            && !pawn.IsQuestLodger() && !pawn.IsPrisoner && !pawn.IsSlave && !pawn.teleporting
            && !Invitations.InKidnapCustody(pawn) && !Invitations.InBorrowedCustody(pawn);

        private static void AddTransferPawn(InviteTransfer handle, Pawn pawn)
        {
            int count = handle.lord.numPawnsEverGained;
            try { handle.lord.AddPawn(pawn); }
            finally
            {
                if (handle.lord.numPawnsEverGained > count && pawn.lord == handle.lord) handle.pawnCredits++;
            }
        }

        private static void RemoveTransferCredits(InviteTransfer handle)
        {
            handle.lord.numPawnsEverGained -= handle.pawnCredits;
            handle.pawnCredits = 0;
        }

        internal static void RollbackInvited(InviteTransfer handle)
        {
            if (handle == null || handle.committed || handle.rolledBack || handle.rollingBack) return;
            handle.rollingBack = true;
            try { RollbackOwnedTransfer(handle); }
            finally { handle.rollingBack = false; }
        }

        private static void RollbackOwnedTransfer(InviteTransfer handle)
        {
            // Native setup and publication consume these lists. Settle their owned entries before
            // releasing either pawn. A transient spawn/AddPawn fault gets an immediate retry.
            if (!handle.slotsRestored)
            {
                bool liveGroup = handle.visit.LiveGroup();
                if (liveGroup) RetryTransferCleanup(() => RestoreDisplaced(handle));
                handle.displacedRestored = IsRestored(handle);
                bool restoreSlot = handle.displacedRestored || (!liveGroup && !handle.displaced.Spawned
                    && !handle.displaced.Dead && !handle.displaced.Destroyed && !handle.displaced.Discarded);
                RepairTransferSlot(handle, handle.visit.roster, restoreSlot);
                RepairTransferSlot(handle, handle.visit.neutralStore, restoreSlot);
                handle.slotsRestored = true;
            }

            bool parentReleased = RetryTransferCleanup(() => RestoreInvitedParent(handle));
            bool displacedReleased = RetryTransferCleanup(() =>
            {
                if (handle.held.Contains(handle.displaced)) handle.held.Remove(handle.displaced);
                ReleaseInvitedPawn(handle.displaced, null);
            });
            RemoveTransferCredits(handle);
            handle.rolledBack = parentReleased && displacedReleased;
            if (handle.rolledBack && handle.visit.transfer == handle) handle.visit.transfer = null;
        }

        private static bool RetryTransferCleanup(Action cleanup)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try { cleanup(); return true; }
                catch (Exception error) { LWLog.Error("invitation rollback: " + error); }
            }
            return false;
        }

        private static bool IsRestored(InviteTransfer handle)
        {
            Pawn pawn = handle.displaced;
            return HasSpawnedMapCustody(pawn, handle.visit.map) && pawn.lord == handle.lord && handle.lord.ownedPawns.Contains(pawn)
                && handle.visit.map.lordManager.lords.Contains(handle.lord) && SafeCustody(pawn, handle.lord) && !HasWorldCustody(pawn);
        }

        private static void RestoreDisplaced(InviteTransfer handle)
        {
            Pawn pawn = handle.displaced;
            Lord lord = handle.lord;
            Map map = handle.visit.map;
            if (!handle.detachStarted || !map.lordManager.lords.Contains(lord)) return;
            if (handle.held.Contains(pawn)) handle.held.Remove(pawn);
            if (pawn.lord == null && ProbeRestorable(pawn) && Restorable(pawn, lord) && pawn.lord == null
                && (LivingUnowned(pawn) || HasSpawnedMapCustody(pawn, map)))
            {
                if (!pawn.Spawned) GenSpawn.Spawn(pawn, handle.cell, map);
                if (lord.CanAddPawn(pawn) && ProbeRestorable(pawn) && Restorable(pawn, lord)
                    && DetachedOnVisitMap(handle, pawn) && map.lordManager.lords.Contains(lord)) AddTransferPawn(handle, pawn);
            }
            if (IsRestored(handle) && lord.ownedPawns.Remove(pawn))
                lord.ownedPawns.Insert(Math.Min(handle.lordSlot, lord.ownedPawns.Count), pawn);
        }

        private static void RepairTransferSlot(InviteTransfer handle, List<Pawn> roster, bool restoreSlot)
        {
            if (roster == null) return;
            if (handle.slotsWritten)
            {
                int slot = roster.FindIndex(pawn => ReferenceEquals(pawn, handle.parent));
                if (slot >= 0 && restoreSlot && !roster.Any(pawn => ReferenceEquals(pawn, handle.displaced)))
                    roster[slot] = handle.displaced;
                roster.RemoveAll(pawn => ReferenceEquals(pawn, handle.parent));
            }
            if (handle.detachStarted && !restoreSlot) roster.RemoveAll(pawn => ReferenceEquals(pawn, handle.displaced));
        }

        private static void RestoreInvitedParent(InviteTransfer handle)
        {
            Pawn parent = handle.parent;
            Lord lord = handle.lord;
            if (PawnUtility.IsKidnappedPawn(parent) || !SafeCustody(parent, lord)) return;
            if (HasSpawnedMapCustody(parent, handle.visit.map) && (parent.lord == lord || parent.lord == null))
            {
                if (parent.lord == lord) lord.RemovePawn(parent);
                if (DetachedOnVisitMap(handle, parent) && SafeCustody(parent, lord))
                    parent.DeSpawn();
            }
            if (!LivingUnowned(parent) || parent.lord != null || !SafeCustody(parent, lord)) return;
            if (!handle.guestRestored)
            {
                handle.restoreGuest?.Invoke();
                handle.guestRestored = true;
            }
            if (SafeCustody(parent, lord)) ReleaseInvitedPawn(parent, null, handle.retainedInWorld);
        }

        internal static void ReleaseCommittedTransfer(InviteTransfer handle)
        {
            if (handle == null || !handle.committed) return;
            if (handle.held.Contains(handle.displaced))
            {
                handle.held.Remove(handle.displaced);
                ReleaseInvitedPawn(handle.displaced, handle.lord);
            }
        }

        internal static void ReconcileCommittedTransfer(InviteTransfer handle)
        {
            if (handle?.committed != true) return;
            ReleaseCommittedTransfer(handle);
            ReconcileVisitPawn(handle.parent, handle.lord);
            ReleaseInvitedPawn(handle.displaced, handle.lord);
        }

        internal static void ReconcileVisitPawn(Pawn pawn, Lord lord)
        {
            ReleaseInvitedPawn(pawn, lord);
            if (LivingUnowned(pawn)) HospitalityCompat.ClearRetiredGuestLord(pawn, lord);
        }

        private static bool LivingUnowned(Pawn pawn) => pawn is { Spawned: false, Destroyed: false, Dead: false, Discarded: false, holdingOwner: null };

        private static void ReleaseInvitedPawn(Pawn pawn, Lord oldLord, bool retain = false)
        {
            if (!LivingUnowned(pawn) || PawnUtility.IsKidnappedPawn(pawn)) return;
            Lord reportedLord = pawn.GetLord();
            if (!LivingUnowned(pawn) || pawn.IsPrisoner || pawn.IsSlave || pawn.teleporting
                || Invitations.InKidnapCustody(pawn) || Invitations.InBorrowedCustody(pawn)) return;
            if (oldLord != null && reportedLord == oldLord && pawn.lord == oldLord)
            {
                oldLord.ownedPawns.Remove(pawn);
                pawn.lord = null;
                if (pawn.mindState != null) pawn.mindState.duty = null;
            }
            else if (reportedLord != null || pawn.lord != null) return;
            if (!HasWorldCustody(pawn))
                Find.WorldPawns.PassToWorld(pawn, retain ? PawnDiscardDecideMode.KeepForever : PawnDiscardDecideMode.Decide);
            else if (retain) Find.WorldPawns.ForcefullyKeptPawns.Add(pawn);
        }
    }
}
