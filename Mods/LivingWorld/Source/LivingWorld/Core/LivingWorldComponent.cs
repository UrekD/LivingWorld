using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Root of the world simulation, saved with the world. Owns faction states, the chronicle and the id counter, and
    /// runs the systems on the sim clock (hourly tick, daily step). Settlement state lives in the settlements' comps;
    /// the lists here are derived indexes rebuilt each day.
    /// </summary>
    public partial class LivingWorldComponent : WorldComponent
    {
        public const int Schema = 1;

        public static LivingWorldComponent Instance { get; private set; }

        private int schemaVersion = Schema;
        private int nextId = 1;
        public List<FactionState> factionStates = new List<FactionState>();
        // Earlier copies of a duplicated save row are evidence only, never simulation inputs.
        private List<FactionState> displacedFactionStates = new();
        internal List<int> pendingSplits = new();
        public ChronicleLog chronicle = new ChronicleLog();
        /// <summary>Groups on player maps and where they came from (see <see cref="Bridge"/>).</summary>
        public List<IncidentContext> contexts = new List<IncidentContext>();
        [Unsaved] internal readonly List<(Verse.AI.Group.Lord lord, IncidentContext ctx)> drugArrivals = new();
        internal readonly List<IncidentContext> greyArrivals = new();
        internal readonly List<IncidentContext> exposedGroups = new();
        internal List<TownPatient> townPatients = new();
        internal List<SilentSwarm> silentSwarms = new();
        public List<War> wars = new List<War>();
        [Unsaved] internal Page_Wars.BornCache bornEnemies;
        public List<PairValue> tradeLinks = new List<PairValue>();
        /// <summary>NPC visits per pair of factions this quarter (Parties/NpcVisits.cs), and the quarter's count of Chronicle entries they wrote.</summary>
        public List<NpcVisitPair> npcVisits = new List<NpcVisitPair>();
        public int npcVisitChronicleQuarter = -1, npcVisitChronicleCount;
        /// <summary>Roads: the edge ledger, NPC routes, trade traffic and backoff, joined towns (empty in a pre-roads save).</summary>
        public RoadState roadState = new RoadState();
        public bool warsSeeded;
        /// <summary>Settlements per faction when the simulation began: the yardstick for expansion.</summary>
        public float initialAvgSettlements;
        public List<Figure> figures = new List<Figure>();
        internal Invitation invitation;
        internal Dictionary<int, int> inviteCooldowns = new Dictionary<int, int>();
        public List<PendingRevenge> revenge = new List<PendingRevenge>();
        /// <summary>The Why? records and the letters that point at them (Story/Why.cs); null only in a world saved before 0.22, until it is loaded.</summary>
        public WhyStore lw_why;
        public List<AidRequest> aidRequests = new List<AidRequest>();
        public List<PawnRoot> roots = new List<PawnRoot>();
        /// <summary>What the player follows (Story/Follows.cs).</summary>
        public List<FollowKey> followed = new List<FollowKey>();
        /// <summary>Deep history: the milestones of the world (Story/LegendRecords.cs), their own id counter, and the world's era (the band of its mean know-how, the year it began, the year of its last change).</summary>
        public List<LegendRecord> legends = new List<LegendRecord>();
        public int nextLegendId = 1;
        public int eraBand = -1;
        public int eraSinceYear = int.MinValue;
        public float eraReference = -1f;
        public int eraReferenceYear = int.MinValue;
        public int rebellions;
        public int lastRebellionTick = FactionState.Never;
        /// <summary>Renewal: the last arrival of a new people, and how many peoples the world started with.</summary>
        public int lastRenewalTick = FactionState.Never;
        public int initialFactionCount;
        public List<PendingRefugees> refugees = new List<PendingRefugees>();
        public List<WarRequest> warRequests = new List<WarRequest>();
        public List<PrisonerRecord> prisoners = new List<PrisonerRecord>();
        public List<Deed> deeds = new List<Deed>();
        /// <summary>Conquered towns the colony holds or held (Story/Tributaries.cs), the factions made for them (by loadID), and how many were ever made.</summary>
        public List<TributaryRecord> tributaries = new List<TributaryRecord>();
        public List<int> clientFactionIds = new List<int>();
        public int clientFactionsCreated;
        /// <summary>The colony's contracts with factions to send a war band (Story/HiredBands.cs).</summary>
        public List<HireContract> hires = new List<HireContract>();
        /// <summary>Reliefs of sieges the colony was credited for, per war (or per attacker and defender without a war record): the cap (Parties/Sieges.cs).</summary>
        public List<SiegeCredit> siegeCredits = new List<SiegeCredit>();
        /// <summary>Cumulative arms memory for born-enemy pairs; lazily allocated, and absent means no records (Economy/ArmsPairLedger.cs).</summary>
        public List<ArmsPairLedger> lw_armsDeals;
        /// <summary>Goods the colony ordered from a merchant's town, set aside from its stores until the merchant brings them (People/PurchaseOrders.cs).</summary>
        public List<PurchaseOrder> purchaseOrders = new List<PurchaseOrder>();
        /// <summary>Prices on named warlords (Story/Bounties.cs) and when the last one was posted.</summary>
        public List<Bounty> bounties = new List<Bounty>();
        public int lastBountyTick = FactionState.Never;
        /// <summary>Open requests for the body of a fallen figure (Story/WarDead.cs).</summary>
        public List<WarDeadRecord> warDead = new List<WarDeadRecord>();
        /// <summary>Deaths awaiting burial and the mourning visits made from them (Story/Mourners.cs).</summary>
        public List<MourningRecord> lw_mournings = new List<MourningRecord>();
        /// <summary>The ruling houses (Factions/Houses.cs): one record per named house, made once in live play. Additive key,
        /// absent means empty; an old save gets its records from the house names it already has.</summary>
        public List<HouseRecord> lw_houses;
        /// <summary>Colonists sworn to or friends of a ruling house (Factions/Oaths.cs). Additive key; null means never looked: the first look tells nothing.</summary>
        public List<HouseTie> lw_ties;
        /// <summary>The heir of a ruling house who lives with the colony for a season (Factions/Wards.cs), one at a time. Additive key, absent means none.</summary>
        public List<WardRecord> lw_ward;
        /// <summary>Kidnapped colonists and the towns that hold them (Story/Taken.cs). Additive key, absent means none.</summary>
        public List<TakenRecord> lw_taken;
        /// <summary>Since which tick a preparation for removal waits for a kidnapped colonist on the way home (Story/Taken.cs), by pawn. Additive key, absent means none.</summary>
        internal Dictionary<int, int> lw_removalWaits;
        /// <summary>People who carried the colony's ideoligion home (Factions/FaithSpread.cs). Additive key, absent means none.</summary>
        public List<PreacherRecord> lw_preachers;
        /// <summary>What rulers answered to it within a year (Factions/FaithSpread.cs). Additive key, absent means nothing.</summary>
        public List<FaithAnswer> lw_faithAnswers;
        /// <summary>The home towns of people who went down on a map and were not captured yet (Story/Prisoners.cs). Additive key, absent means none.</summary>
        public List<DownedRecord> lw_downed;
        /// <summary>Towns under attack by animals, insects or mechanoids (Systems/TownThreats.cs). Additive key, absent means none.</summary>
        public List<TownThreat> lw_townThreats;
        /// <summary>The town map on which the colony helps against such a threat (Systems/HelpMaps.cs): it protects the town until that map is gone. Additive key, absent means none.</summary>
        public List<HelpMap> lw_helpMaps;
        /// <summary>When a faction thanked the colony for help against a threat (<see cref="HelpMaps.Thank"/>); null while nothing of it counts.</summary>
        public List<ThreatCredit> lw_threatCredits;
        /// <summary>The IDs of training shots in the air over a town's map (<see cref="HelpMaps.Notify_Launched"/>); null while there are none.</summary>
        public List<int> lw_trainingShots;
        /// <summary>People walking home over the world map (Story/Homeward.cs). Additive key, absent means none.</summary>
        public List<HomewardTrip> lw_homeward;
        // A world added to an existing save never gets the new-game default.
        internal bool frontierEnabled;
        /// <summary>Frontier expeditions in flight (Systems/Frontier.cs): additive key, missing = inert. Lazily
        /// allocated — a world that never enabled the feature keeps it null and writes no key.</summary>
        public List<FrontierExpedition> lw_frontierExpeditions;
        /// <summary>Ruin caravan expeditions (Systems/Ruins.cs): nullable additive key, missing = inert.</summary>
        public List<RuinExpedition> lw_ruinExpeditions;
        /// <summary>The colonies of the player that ended (Story/ColonyEnds.cs): absent until the first end, never written empty.</summary>
        public List<ColonyEnd> lw_colonyEnds;
        [Unsaved] internal RuinExpeditions.Inspection ruinInspection;
        public int lastWarRequestTick = FactionState.Never, lastTributeTick = FactionState.Never, lastNeighbourVisitTick = FactionState.Never;
        /// <summary>"Prepare this save for removing the mod" was used: the simulation is off in this save.</summary>
        public bool preparedForRemoval;
        /// <summary>The Reeve is the chosen storyteller; the game's own field says Cassandra in a file (Story/Reeve.cs). Additive key, written only when true. Set when saving.</summary>
        public bool lw_reeve;
        /// <summary>Faction loadID → tick until which its raids go elsewhere (tribute paid).</summary>
        private Dictionary<int, int> tributeTruces = new Dictionary<int, int>();
        /// <summary>Settlement id → tick a blood feud of that town with the colony last ended (any way): Feuds cooldown.</summary>
        public Dictionary<int, int> feudEnded = new Dictionary<int, int>();

        public bool TributeTruce(Faction f) => Revenge.Live && this == Instance && f != null && tributeTruces.TryGetValue(f.loadID, out int until) && Find.TickManager.TicksGame < until;

        public void SetTributeTruce(Faction f, int until)
        {
            if (f == null || !Revenge.Live || this != Instance) return;
            tributeTruces[f.loadID] = until;
            Revenge.DeferForTruce(this, f, until);
        }
        public int lastRefugeesTick = FactionState.Never;
        public int lastAidRequestTick = FactionState.Never;
        /// <summary>Bandit camps (Parties/Camps.cs): a camp has stood near a colony (the pity camp is done), and the tick of the first live day this version ran on the save (-1: not yet; the clock of the first days and the pity camp).</summary>
        public bool campEver;
        public int campClockStartTick = -1;
        /// <summary>The first live day this save ran with town threats (-1: not yet): the first days after it are free (Systems/TownThreats.cs).</summary>
        public int threatClockStartTick = -1;
        /// <summary>The day's alerts (Parties/Sieges.cs): the day they are counted for, how many were sent, and the days of the last camp message and the last threat letter. Additive keys, absent means none.</summary>
        public int alertDay = -1, alertsToday, campMessageDay = -1, threatLetterDay = -1;
        public int lastDailyTick = -1;
        public bool historyDone;
        /// <summary>A history of this game aborted half way: the per-game marker of the session-wide
        /// <see cref="WorldHistory.Failed"/> static, saved so a loaded game keeps blocking its own partial history.</summary>
        public bool historyFailed;
        /// <summary>The generated history is partial: the towns and peoples an error left out for a day of it, by name with their mod
        /// (null: none; the first <see cref="MaxSkipped"/>). For the report, also after a load.</summary>
        internal List<string> lw_historySkipped;
        internal const int MaxSkipped = 20;
        /// <summary>The one-time first-run orientation letter was sent for this world (additive key, default false).</summary>
        public bool firstRunLetterSent;
        /// <summary>This component was made for a new world, not loaded from a save (not saved): the first-run letter
        /// goes only to a new world, never to a loaded one whose history still has to run.</summary>
        [Unsaved] internal bool bornNew;
        // A reload on the same day must not grant two more attempts.
        internal int heirDay = int.MinValue, heirAttempts, nextHeirIndex;
        /// <summary>The conflict set the player acknowledged (a normalized, sorted join of the conflict tokens, never a
        /// hash - string.GetHashCode differs per process); null when nothing was acknowledged yet.</summary>
        public string conflictAck;

        // The archive covers reloads. This also covers a live recap culled from a full archive.
        [Unsaved] internal int lastJourneyNewsDay = -1;

        // Derived indexes (not saved).
        private readonly Dictionary<int, FactionState> stateById = new Dictionary<int, FactionState>();
        internal long nextOutbreakCheck = long.MaxValue;
        internal int checkedSignatures;
        internal readonly List<CompSettlementLife> greyTowns = new();
        internal readonly List<CompSettlementLife> sickTowns = new();
        [Unsaved] internal WorldParty survivorParty;
        private readonly List<WorldParty> destinationParties = new();
        private int inspectedDestination = -1, destinationTick;
        internal int DestinationScans;

        internal void PartyChanged(WorldParty party, bool removed = false)
        {
            inspectedDestination = -1;
            destinationParties.Clear();
            if (removed)
            {
                if (survivorParty == party) survivorParty = null;
            }
            else if (Survivors.Is(party)) survivorParty = party;
        }

        // Cache only candidates. Phase, siege, ownership and hostility are checked by the reader.
        internal List<WorldParty> PartiesFor(int townId, int now)
        {
            if (townId != inspectedDestination || now < destinationTick || now - destinationTick >= 30)
            {
                DestinationScans++;
                destinationParties.Clear();
                foreach (WorldParty p in WorldParty.All)
                    if (p.destinationId == townId) destinationParties.Add(p);
                inspectedDestination = townId;
                destinationTick = now;
            }
            return destinationParties;
        }
        public readonly List<CompSettlementLife> activeSettlements = new List<CompSettlementLife>();
        /// <summary>The factions' states that had not fallen when the indexes were last built (state order), plus those made since: for the scans over every pair of factions. A faction that falls today is still in it until tomorrow, so loops check <c>defeated</c> as before.</summary>
        public readonly List<FactionState> livingStates = new List<FactionState>();
        private readonly Dictionary<int, Faction> factionByLoadId = new Dictionary<int, Faction>();
        private int factionByLoadIdCount = -1;
        public readonly SpatialIndex spatial = new SpatialIndex();
        private static readonly Dictionary<int, WorldObject> objectById = new Dictionary<int, WorldObject>();
        /// <summary>Ids looked for in vain since the world's objects last changed.</summary>
        private static readonly HashSet<int> lostIds = new HashSet<int>();
        private static int objectIndexTick = -1;
        private static World objectIndexWorld;
        private static int objectIndexCount = -1;
        private static bool objectIndexDirty;

        /// <summary>Wall-clock cost of the last daily step (ms), for the autotest's performance budget.</summary>
        public double lastDailyMs;
        /// <summary>The same for the last days in play, newest last (<see cref="ReportFile"/>); not saved.</summary>
        internal readonly List<double> recentDailyMs = new List<double>();
        /// <summary>Milliseconds the last daily step spent in the trade section (trade, NPC visits, faiths, peoples): the traffic metrics line.</summary>
        public double LastTradeSectionMs => sectionMs[3];

        public LivingWorldComponent(World world) : base(world)
        {
            Instance = this;
            // A new world (new game or load): nothing from the previous one may leak through statics.
            HospitalRoster.Clear();
            SimClock.Reset();
            WorldHistory.ForgetReplay();
            Faults.Clear();
            Invitations.ResetStatics();
            HospitalityCompat.ResetInvitationStatics();
            WorldParty.All.Clear();
            RuinMapGeneration.ResetTracking();
            Bridge.PreferredSource.Clear();
            Bridge.PreferredTradeSource.Clear();
            Bridge.PreferredVisitSource.Clear();
            Bridge.PendingVisitOrigin.Clear();
            Diplomacy.ResetStatics();
            WarTitles.ResetStatics();
            Figures.ResetCache();
            Neighbourhood.Reset();
            Territory.Reset();
            WorldOverlay.Reset();
            Roads.Reset();
            CompRoadBuilder.ResetDepartureAnnouncement();
            RaidMorale.Reset();
            TradePlanner.Reset();
            Expansion.ResetStatics();
            NpcVisits.ResetStatics();
            PartyBudget.ResetStatics();
            Tributaries.ResetStatics();
            FriendsInside.ResetStatics();
            Sieges.ResetStatics();
            Camps.ResetStatics();
            TownThreats.ResetStatics();
            HelpMaps.ResetStatics();
            Claims.ResetStatics();
            HistoryTotals.ResetStatics();
            DeepTotals.ResetStatics();
            KnowHow.ResetStatics();
            Faiths.ResetStatics();
            Peoples.ResetStatics();
            MilitaryAid.ResetStatics();
            RequestedTraders.ResetStatics();
            Feuds.Hunters.Clear();
            Hostages.ResetStatics();
            FaithSpread.ResetStatics();
            Abroad.ResetStatics();
            Bounties.ResetStatics();
            WarDead.ResetStatics();
            Couriers.Reset();
            Mourners.ResetStatics();
            Reeve.ResetStatics();
            objectIndexTick = -1;
            objectIndexDirty = true;
        }

        private bool idValidationPending, idConflictsWithRecords, reportedIdFailure;
        internal int IdHighWater => nextId;
        internal bool CanAllocate => HasIds(1);
        internal bool HasIds(int count) => nextId > 0 && nextId <= int.MaxValue - count
            && !idValidationPending && !idConflictsWithRecords && schemaVersion <= Schema;

        internal void ReportIdFailure()
        {
            if (idValidationPending || reportedIdFailure) return;
            reportedIdFailure = true;
            string reason = schemaVersion > Schema ? "LW_NewerSchema".Translate(schemaVersion, Schema).Resolve()
                : "LW_IdUnavailable".Translate(nextId).Resolve();
            LWLog.Warning(reason);
            LongEventHandler.ExecuteWhenFinished(() =>
            {
                if (Instance != this) return;
                string label = "LW_WorldPausedLabel".Translate();
                // The letter of an earlier load may still wait on the stack.
                if (!Find.LetterStack.LettersListForReading.Exists(l => l.Label.Resolve() == label)) Find.LetterStack.ReceiveLetter(label, reason, LetterDefOf.NegativeEvent);
            });
        }

        public int NextId()
        {
            int id = nextId;
            if (id == int.MaxValue) throw new InvalidOperationException("Living World ID high-water is exhausted.");
            if (!CanAllocate) throw new InvalidOperationException($"Living World ID allocation unavailable at {id}.");
            nextId = id + 1;
            return id;
        }

        public override void FinalizeInit(bool fromLoad)
        {
            Instance = this;
            bornNew = !fromLoad;
            if (bornNew) frontierEnabled = LivingWorldMod.Stored.frontierExpeditions;
            // The abort marker is per game: clear the session static on every game init, so loading any other save
            // after one abort does not inherit the blocked simulation.
            WorldHistory.ResetFailed();
            HookGuard.NewGame();
            // FillComponents can add LW to a save that never scribed a component. Validate
            // its external references at the same point as a component loaded from XML.
            if (fromLoad && !idValidationPending && Scribe.mode == LoadSaveMode.LoadingVars)
            {
                // The player has already landed, even if the colony was saved on its first day.
                historyDone = true;
                idValidationPending = true;
                Scribe.loader.initer.RegisterForPostLoadInit(this);
            }
            WorldOverlay.ForgetWarSet();
            PerfLog.ResetClock();
            if (fromLoad)
            {
                // This runs before PostLoadInit. Paused and prepared worlds can show the Chronicle before the first tick.
                RepairFactionStates();
                Why.Notify_Loaded(this);
                // A load can carry contexts whose lord vanished while the RemoveLord hook stayed silent: settle them on the first tick.
                sweepAfterLoad = true;
                Testing.AutoTest.Notify_Loaded();
                if (!LivingWorldStartup.SimulationReady)
                    LongEventHandler.ExecuteWhenFinished(() =>
                    {
                        if (Instance == this && CanAllocate) RoadContracts.Notify_SwitchedOff();
                    });
            }
            else
            {
                Why.Notify_NewWorld(this); // nothing told in this world is older than its Why? records
                Testing.AutoTest.Notify_WorldReady(world);
            }
            // Borders need resolved references and the settlements' sim state: build them once the load or generation is over.
            Territory.ScheduleInitial(this, world);
        }

        /// <summary>The first tick of this session built the daily lists (and did what else a load needs).</summary>
        [Unsaved] internal bool indexesBuilt;
        /// <summary>The next try to build the lists, or to settle the visitors of a load, after one that failed.</summary>
        [Unsaved] private int listsDue;
        [Unsaved] private bool sweepAfterLoad;
        [Unsaved] private int sweepDue;

        internal static readonly bool TestNoSim = System.Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1";

        public override void WorldComponentTick()
        {
            if (!CanAllocate)
            {
                ReportIdFailure();
                return;
            }
            if (TestNoSim || preparedForRemoval) return;
            if (historyFailed)
            {
                // A loaded courier may need to wait for a safe place to put their cargo.
                if (Find.TickManager.TicksGame % 250 == 0)
                    Guard("couriers of a stopped world", static (c, _) => { if (Couriers.Trips.Any()) Couriers.PrepareForRemoval(c); }, 0);
                return;
            }
            // Every part below goes through Guard: one that fails must not stop the others, nor the clocks further down.
            int ticks = Find.TickManager.TicksGame;
            if (Tuning.T != null) Guard("road drawing", static (_, _) => Roads.FlushRedraw(), ticks);
            if (!LivingWorldStartup.SimulationReady) return;
            if (!indexesBuilt && ticks >= listsDue)
            {
                // Derived lists are empty after a load until rebuilt.
                indexesBuilt = Guard("town lists", static (c, _) => c.RebuildIndexes(seedMissing: false), ticks);
                if (!indexesBuilt) listsDue = ticks + GenDate.TicksPerHour;
                Guard("avengers", static (c, _) => Feuds.RebuildHunters(c), ticks); // not saved: avengers on a map with their nemesis hunt again after a load
            }
            if (!historyDone)
            {
                // The past is made from the lists, and nothing may touch the world before it. After the first day there is none to wait for.
                if (!indexesBuilt && ticks <= GenDate.TicksPerDay) return;
                Guard("history", static (c, t) => c.StartHistory(t), ticks);
            }
            // The chunked history owns the world until it finishes: nothing else may touch it this tick or any tick
            // until the pump ends — a pre-day-0 change would desync it from the synchronous driver.
            if (SimClock.InHistory) return;
            if (WorldHistory.Failed || historyFailed) return; // an aborted history left the world half generated: never simulate it (the per-game marker survives a load)
            if (sweepAfterLoad && ticks >= sweepDue)
            {
                sweepAfterLoad = false; // a part that fails sets it again
                sweepDue = ticks + GenDate.TicksPerHour;
                if (!Guard("sickness after a load", static (_, _) =>
                    {
                        if (!Sickness.On) Sickness.Reset();
                        else if (!TaintedFood.On) TaintedFood.Reset();
                    }, ticks)) sweepAfterLoad = true;
                if (!Guard("visitors after a load", static (c, _) => c.RegisterVisitors(), ticks)) sweepAfterLoad = true;
                if (!Guard("lost visitors after a load", static (_, _) => Bridge.SweepOrphanedContexts(), ticks)) sweepAfterLoad = true;
            }
            Guard("hook watch", static (c, t) => HookGuard.Tick(c, t), ticks);
            if (lw_helpMaps != null && ticks % HelpMaps.CountInterval == 11) Guard("help maps", static (c, t) => HelpMaps.Tick(c, t), ticks);
            Guard("couriers", static (c, _) => Couriers.Tick(c), ticks);
            Guard("mourners", static (c, _) => Mourners.Tick(c), ticks);
            Guard("drug trade", static (c, _) => DrugTrade.Tick(c), ticks);
            if (greyArrivals.Count > 0) Guard("hosts among arrivals", static (c, _) => GreyHosts.Tick(c, SimClock.Now), ticks);
            if (silentSwarms.Count > 0 && (ticks >= silentSwarms[0].due || !SilentDead.Allowed))
                Guard("silent town swarm", static (c, _) => SilentSwarm.Tick(c, SimClock.Now), ticks);
            if (nextOutbreakCheck != long.MaxValue) Guard("outbreaks", static (c, t) => c.TickOutbreaks(t), ticks);
            if (sickTowns.Count > 0) Guard("end of a plague", static (c, _) => Sickness.TickEnd(c), ticks);
            if (exposedGroups.Count > 0) Guard("exposed visitors", static (c, t) => PlagueTravel.Tick(c, t), ticks);
            Guard("road contracts", static (c, _) => RoadContracts.TickCheck(c), ticks); // a link the player laid for an open road contract is judged at once
            if (ticks % 250 == 0)
            {
                Tributaries.TickSafe(this); // yielded towns whose maps are gone, and the held ones' identity
                Guard("taken people", static (c, _) => Taken.TickCheck(c), ticks); // after it: whose town changed hands is known by then
            }
            if (ticks % GenDate.TicksPerHour != 7) return;
            Guard("borders", static (c, _) => { if (Territory.PlayerHomesChanged()) Territory.Rebuild(c); }, ticks); // a colony landed, left or moved
            if (!SimClock.InHistory)
            {
                Guard("lost visitors", static (_, _) => Bridge.SweepOrphanedContexts(), ticks);
                Guard("invitations", static (c, _) => Invitations.HourlyTick(c), ticks);
                Guard("visitor stories", static (c, _) => VisitorStories.HourlyTick(c), ticks);
                Guard("people abroad", static (c, _) => Abroad.HourlyTick(c), ticks);
                if (lw_townThreats != null) Guard("town threats by hour", static (c, _) => TownThreats.HourlyStep(c), ticks);
                Guard("followed news", static (c, _) => c.chronicle.FollowTick(), ticks); // before the daily step, whose digest may take the entries
            }
            if (lastDailyTick < 0 || ticks - lastDailyTick >= GenDate.TicksPerDay)
            {
                lastDailyTick = ticks;
                Guard("daily step", RunDailyStep, ticks);
            }
        }

        // A separate call site lets the recorder distinguish scheduled days from history and direct calls.
        internal static void RunDailyStep(LivingWorldComponent component, int ticks) => component.DailyStep();

        /// <summary>
        /// One part of the tick. A part that fails is logged once for each cause, the parts after it go on, and it runs again
        /// at its next turn. Give it a static lambda: this runs every tick and must not allocate.
        /// </summary>
        /// <returns>False when the part failed.</returns>
        private bool Guard(string part, Action<LivingWorldComponent, int> step, int ticks)
        {
            try
            {
                TestFault(part);
                step(this, ticks);
                return true;
            }
            catch (Exception e)
            {
                LogFault($"the part \"{part}\" failed, the others go on and it is tried again at its next turn", e);
                return false;
            }
        }

        /// <summary>A test names the parts that throw here; null in play.</summary>
        internal static HashSet<string> TestFaults;

        private static void TestFault(string part)
        {
            if (TestFaults != null && TestFaults.Contains(part)) throw new InvalidOperationException($"test fault in {part}");
        }

        /// <summary>How often each part failed since this game was started or loaded, for the report: the log has one line for all of them.</summary>
        internal static readonly Dictionary<string, int> Faults = new Dictionary<string, int>();

        /// <summary>One line for each part and cause: a part that fails at every tick must not flood the log.</summary>
        private static void LogFault(string what, Exception e)
        {
            string part = what.Split(',')[0];
            Faults[part] = Faults.GetValueOrDefault(part) + 1;
            // The cause is the kind of exception. Its message can name another object each time, and its stack changes for the same fault once
            // the runtime has inlined the methods on it.
            LWLog.ErrorOnce($"{what}: {e}", Gen.HashCombineInt(Gen.HashCombineInt(0x4c570e05, GenText.StableStringHash(what)),
                GenText.StableStringHash(e.GetType().FullName)));
        }

        /// <summary>What a load does not save about the visitors on the maps. It can run twice.</summary>
        private void RegisterVisitors()
        {
            foreach (IncidentContext ctx in contexts)
                try
                {
                    if (ctx.drugPending)
                    {
                        var lord = VisitorStories.FindLord(ctx.lordId);
                        if (lord == null) ctx.drugPending = false;
                        else if (!drugArrivals.Contains((lord, ctx))) drugArrivals.Add((lord, ctx));
                    }
                    PlagueTravel.Register(this, ctx);
                    if (ctx.greyDue >= 0 && !greyArrivals.Contains(ctx)) greyArrivals.Add(ctx);
                }
                catch (Exception e)
                {
                    LogFault("a visiting group could not be registered after the load, the others go on and it is tried again in an hour", e);
                    sweepAfterLoad = true;
                }
        }

        internal void TickOutbreaks(int ticks)
        {
            // Vanilla adds a signature at emergence, which can fall after the last daily pass.
            if (ticks >= nextOutbreakCheck || greyTowns.Count > 0 && TaintedFood.On
                && Find.Anomaly.emergedBiosignatures.Count > checkedSignatures)
                GreyOutbreak.CheckDue(this);
        }

        /// <summary>A new game: generate the world's past first, developer mode up to <see cref="WorldHistory.MaxYears"/> years.</summary>
        private bool StartHistory(int ticks) => StartHistory(ticks, liveTickFallback: false);

        /// <summary>The pre-landing path: the history started from the site page.</summary>
        internal bool StartHistoryForLanding() => StartHistory(Find.TickManager.TicksGame, liveTickFallback: true);

        private bool StartHistory(int ticks, bool liveTickFallback)
        {
            bool foreignLandingPage = !liveTickFallback && bornNew && !historyDone && !WorldHistory.Landed
                && SimClock.LandingBase == null && LivingWorldMod.Settings.historyBeforeLanding
                && LivingWorldMod.Settings.historyYears > 0;
            if (foreignLandingPage)
            {
                string outcome = ticks > GenDate.TicksPerDay || lastDailyTick >= 0 ? "no history" : "history after the landing";
                LWLog.Message($"[LivingWorld:prelanding] the landing page was not the game's own; {outcome}");
            }
            WorldHistory.ClearBeginRefusedUnsafe(); // the session-wide refusal marker belongs to this game's attempt alone
            historyDone = true; // set either way: no caller may retry this game
            bool dev = Prefs.DevMode || (Testing.AutoTest.Active && Testing.AutoTest.Plan is "history" or "history-long");
            int stored = LivingWorldMod.Settings.historyYears;
            int years = WorldHistory.EffectiveHistoryYears(stored, dev);
            if (!dev && stored > years) LWLog.Message($"history limited to {years} years for this new world (developer mode reaches {WorldHistory.MaxYears}); the stored {stored} stays dormant");
            if (ticks > GenDate.TicksPerDay || lastDailyTick >= 0) return false; // a loaded or late-joining save gets no history
            if (years <= 0)
            {
                ChoiceLetter_FirstRun.SendOnce(this); // no history years: the letter only, the world stays as generated
                return false;
            }
            // LW_CHUNK_PHASE=sync runs the synchronous path for the equivalence checks (chunked is the default; the
            // autotest harness never ticks while the chunked generator runs).
            // On a colony's first tick too the past runs on the fixed clock: the landing's season would decide the first harvests. LandingSettle dates it afterwards.
            if (!liveTickFallback) SimClock.HoldLandingBase();
            bool started = false;
            try
            {
                started = Testing.HistoryChunkChecks.ForceSync ? WorldHistory.Generate(this, years) : WorldHistory.GenerateChunked(this, years);
            }
            finally
            {
                if (!started && !liveTickFallback) SimClock.LeaveLandingBase(0); // also when the start threw
            }
            // The driver armed nothing and decided nothing: hand historyDone back so the first-live-tick fallback can start it.
            if (!started && liveTickFallback && !WorldHistory.BeginRefusedUnsafe && !WorldHistory.Running && !WorldHistory.Failed) historyDone = false;
            return started;
        }

        /// <summary>One simulated day for the whole world.</summary>
        [Unsaved] private readonly double[] sectionMs = new double[11];
        private static readonly string[] SectionNames = { "index", "territory", "economy", "trade", "expand", "shocks", "diplomacy", "military", "rest", "roads", "dlc" };
        /// <summary>The parts of the "rest" section in the last daily step, in call order (history days skip most of them).</summary>
        [Unsaved] private readonly List<(string name, double ms)> restParts = new List<(string name, double ms)>();
        /// <summary>Time spent in the DLC parts today (their daily steps, plus the effects they have in other systems: unrest, pair drift, deliveries), a sub-total also counted in the section that calls them (printed only while a DLC part is on).</summary>
        [Unsaved] private readonly Stopwatch dlcWatch = new Stopwatch();
        /// <summary>Wall-clock cost of the DLC parts in the last daily step (ms).</summary>
        public double lastDlcMs;

        private void Mark(Stopwatch sw, int section, ref double last)
        {
            double now = sw.Elapsed.TotalMilliseconds;
            sectionMs[section] = now - last;
            last = now;
        }

        private void MarkRest(Stopwatch sw, string part, ref double last)
        {
            double now = sw.Elapsed.TotalMilliseconds;
            restParts.Add((part, now - last));
            last = now;
        }

        /// <summary>One part of the day. Live, a part that fails is logged once for each cause and the others go on; in the generated history the error still stops the run.</summary>
        /// <returns>False when the part failed.</returns>
        internal static bool RunStep(string name, Action step, bool history, string then = "the rest of the day goes on")
        {
            if (history)
            {
                step();
                return true;
            }
            try
            {
                TestFault(name);
                step();
                return true;
            }
            catch (Exception e)
            {
                LogFault($"the daily step {name} failed, {then}", e);
                return false;
            }
        }

        /// <summary>The land's part of a live day. The land recovers first, then the towns take it as it is: the other way round a town would know
        /// its land's new low only a day later, and waste dumped in between would count too little.</summary>
        internal void LandDaySafe()
        {
            RunStep("land recovers", () => LandRecovery.DailyStep(this), false);
            RunStep("pollution", () => Pollution.DailyStep(this), false);
        }

        public void DailyStep()
        {
            if (!CanAllocate || !LivingWorldStartup.SimulationReady) return;
            bool history = SimClock.InHistory;
            void Run(string name, Action step) => RunStep(name, step, history);
            bool diagnose = Testing.AutoTest.Active && !SimClock.InHistory;
            TimeSpan jitBefore = diagnose ? System.Runtime.JitInfo.GetCompilationTime(currentThread: true) : default;
            TimeSpan gcBefore = diagnose ? GC.GetTotalPauseDuration() : default;
            var sw = Stopwatch.StartNew();
            double last = 0;
            dlcWatch.Reset();
            restParts.Clear();
            LivingWorldSettings settings = LivingWorldMod.Settings;
            float pace = settings.pace;
            // Every part after this one reads the lists: without them the day is skipped as a whole. All the others work on the saved
            // records, so a part that fails takes no later one with it (without new borders, those of yesterday stay).
            if (!RunStep("daily lists", () => RebuildIndexes(seedMissing: true), history, "the rest of this day is skipped and the lists are built again in an hour"))
            {
                indexesBuilt = false;
                listsDue = Find.TickManager.TicksGame + GenDate.TicksPerHour;
                return;
            }
            Tributaries.ReconcileSafe(this); // identity first, before anything economic or military acts on a town
            if (initialAvgSettlements <= 0f) Run("average size", () => initialAvgSettlements = Mathf.Max(3f, AverageSettlementsPerFaction()));
            Mark(sw, 0, ref last);
            Run("territory", () => Territory.Rebuild(this)); // before anything that reads territory
            Mark(sw, 1, ref last);
            if (settings.simulateEconomy)
            {
                Run("towns", () => TownsDay(pace));
                Run("faction economies", () => FactionEconomiesDay(pace));
                Run("know-how", () => KnowHow.DailyStep(this, pace));
                Mark(sw, 2, ref last);
                Run("trade", () => Trade.DailyStep(this, pace));
                Run("npc visits", () => NpcVisits.DailyStep(this, pace));
                dlcWatch.Start();
                Run("faiths", () => Faiths.DailyStep(this, pace));
                Run("peoples", () => Peoples.DailyStep(this, pace));
                dlcWatch.Stop();
                Mark(sw, 3, ref last);
                Run("expansion", () => Expansion.DailyStep(this, pace));
                Mark(sw, 4, ref last);
                Run("shocks", () => Shocks.DailyStep(this, pace));
                Mark(sw, 5, ref last);
            }
            else if (!history && lw_frontierExpeditions is { Count: > 0 })
                Run("frontier", () => Frontier.StepColumns(this, canLaunch: false));
            Run("roads", () => Roads.DailyStep(this, pace));
            Mark(sw, 9, ref last);
            Run("diplomacy", () => Diplomacy.DailyStep(this, pace));
            Mark(sw, 6, ref last);
            Run("military", () => Military.DailyStep(this, pace));
            Mark(sw, 7, ref last);
            double restLast = last;
            Run("rebellion", () => Rebellion.DailyStep(this, pace));
            MarkRest(sw, "rebellion", ref restLast);
            if (!SimClock.InHistory) Tributaries.DailyStepSafe(this, pace); // tribute accrues and is paid, a held town may rise (game time only)
            MarkRest(sw, "tributaries", ref restLast);
            if (!SimClock.InHistory) Run("overlay", () => WorldOverlay.Notify_DayDone(this));
            MarkRest(sw, "overlay", ref restLast);
            Run("wars", PruneWars);
            MarkRest(sw, "wars", ref restLast);
            Run("rulers", RulersDay);
            MarkRest(sw, "rulers", ref restLast);
            Run("splits", () => KnowHow.ProcessSplits(this));
            MarkRest(sw, "splits", ref restLast);
            Run("renewal", () => Renewal.DailyStep(this));
            MarkRest(sw, "renewal", ref restLast);
            Run("ruins", () => RuinExpeditions.DailyStep(this));
            MarkRest(sw, "ruins", ref restLast);
            if (!SimClock.InHistory)
            {
                Run("revenge", () => Revenge.DailyCheck(this));
                MarkRest(sw, "revenge", ref restLast);
                Run("feuds", () => Feuds.DailyCheck(this));
                MarkRest(sw, "feuds", ref restLast);
                Run("careers", () => Careers.DailyCheck(this));
                MarkRest(sw, "careers", ref restLast);
                Run("aid", () => AidRequests.DailyCheck(this));
                MarkRest(sw, "aid", ref restLast);
                Run("arms", () => ArmsTrade.DailyStep(this, pace));
                MarkRest(sw, "arms", ref restLast);
                if (sickTowns.Count > 0) Run("sickness", () => Sickness.DailyStep(this));
                if (greyTowns.Count > 0) Run("infected meals", () => GreyOutbreak.DailyStep(this));
                Run("drugs", () => DrugTrade.DailyStep(this, pace));
                MarkRest(sw, "drugs", ref restLast);
                Run("refugees", () => Refugees.DailyCheck(this));
                MarkRest(sw, "refugees", ref restLast);
                Run("demands", () => Demands.DailyCheck(this));
                MarkRest(sw, "demands", ref restLast);
                Run("prisoners", () => Prisoners.DailyCheck(this));
                MarkRest(sw, "prisoners", ref restLast);
                Run("bounties", () => Bounties.DailyCheck(this));
                MarkRest(sw, "bounties", ref restLast);
                Run("wardead", () => WarDead.DailyCheck(this));
                MarkRest(sw, "wardead", ref restLast);
                Run("commissions", () => Commissions.DailyCheck(this));
                MarkRest(sw, "commissions", ref restLast);
                Run("purchases", () => PurchaseOrders.DailyCheck(this));
                MarkRest(sw, "purchases", ref restLast);
                Run("contracts", () => RoadContracts.DailyCheck(this));
                MarkRest(sw, "contracts", ref restLast);
                Run("sieges", () => Sieges.DailyCheck(this));
                MarkRest(sw, "sieges", ref restLast);
                LandDaySafe();
                MarkRest(sw, "pollution", ref restLast);
                Run("seats", () => Houses.Reconcile(this)); // the town page's seat line; no draw in it, and never in the generated history
                MarkRest(sw, "seats", ref restLast);
                Run("oaths", () => Oaths.Reconcile(this)); // after the seats, whose records it reads
                MarkRest(sw, "oaths", ref restLast);
                Run("wards", () => Wards.DailyStep(this));
                MarkRest(sw, "wards", ref restLast);
                Run("taken", () => Taken.DailyCheck(this));
                Run("homes", () => Leavers.RetryHomes(this));
                Run("homeward", () => Homeward.DailyCheck(this));
                MarkRest(sw, "taken", ref restLast);
                if (lw_preachers != null) Run("faith spread", () => FaithSpread.DailyStep(this)); // after everyone who came home today
                MarkRest(sw, "faith spread", ref restLast);
                Run("neighbours", () => Neighbours.DailyCheck(this));
                MarkRest(sw, "neighbours", ref restLast);
                Run("contexts", PruneContexts);
                MarkRest(sw, "contexts", ref restLast);
                Run("hired", () => HiredBands.Prune(this));
                MarkRest(sw, "hired", ref restLast);
                Run("digest", () => chronicle.DigestTick());
                MarkRest(sw, "digest", ref restLast);
                Run("camps", () => Camps.DailyStep(this)); // near the end: its rolls sit in their own scope, so nothing before it shifts
                MarkRest(sw, "camps", ref restLast);
                Run("town threats", () => TownThreats.DailyStep(this, pace)); // last: every roll is seeded, so the game's own numbers do not move
                MarkRest(sw, "town threats", ref restLast);
            }
            Mark(sw, 8, ref last);
            lastDailyMs = sw.Elapsed.TotalMilliseconds;
            if (!SimClock.InHistory) Run("cost report", () => ReportFile.KeepCost(recentDailyMs, lastDailyMs));
            double jitMs = diagnose ? (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - jitBefore).TotalMilliseconds : 0;
            double gcMs = diagnose ? (GC.GetTotalPauseDuration() - gcBefore).TotalMilliseconds : 0;
            lastDlcMs = dlcWatch.Elapsed.TotalMilliseconds + Faiths.TakeEffectMs() + Peoples.TakeEffectMs();
            sectionMs[10] = lastDlcMs;
            if (!SimClock.InHistory) Run("performance log", () => PerfLog.Notify_Day(this));
            if (lastDailyMs > 15 && diagnose)
            {
                var parts = new System.Text.StringBuilder();
                int shown = Dlc.Any ? sectionMs.Length : sectionMs.Length - 1; // the dlc sub-total only while a DLC part is on
                for (int i = 0; i < shown; i++) parts.Append($" {SectionNames[i]}={sectionMs[i]:F1}");
                // Sub-totals: what is in rest, then code compiled on first use and collector pauses, wherever in the step they fell.
                parts.Append(" | rest:");
                foreach ((string name, double ms) in restParts)
                    if (ms >= 0.1) parts.Append($" {name}={ms:F1}");
                parts.Append($" | jit={jitMs:F1} gc={gcMs:F1}");
                LWLog.Message($"slow daily step {lastDailyMs:F1} ms:{parts}");
            }
            if (Testing.BalanceCounters.On) Run("balance counters", () => Testing.BalanceCounters.Day(this));
        }

        // One town or people with broken data (another mod's, say) must not end the day of all the others, nor the generated history.
        private void TownsDay(float pace)
        {
            foreach (CompSettlementLife s in activeSettlements)
                try
                {
                    FactionState fs = StateFor(s.Settlement.Faction);
                    int tierChange = SettlementEconomy.DailyStep(s, fs, pace, AtWar(fs));
                    Narrative.SettlementDay(s, tierChange);
                }
                catch (Exception e)
                {
                    LeftOut("the day of a town failed", s.parent, s.parent?.Faction, Gen.HashCombineInt(0x4c570e01, s.parent?.ID ?? 0), e);
                }
        }

        private void FactionEconomiesDay(float pace)
        {
            foreach (FactionState fs in factionStates)
                try
                {
                    if (fs.faction != null) FactionEconomy.DailyStep(fs, pace);
                }
                catch (Exception e)
                {
                    LeftOut("the economy of a people failed", null, fs.faction, Gen.HashCombineInt(0x4c570e02, fs.factionId), e);
                }
        }

        private void RulersDay()
        {
            // By index: a contested succession can create a rebel faction (and its state) during this loop.
            for (int i = 0; i < factionStates.Count; i++)
                try
                {
                    if (factionStates[i].faction != null) Narrative.FactionDay(factionStates[i]);
                }
                catch (Exception e)
                {
                    LeftOut("the day of a ruler failed", null, factionStates[i].faction, Gen.HashCombineInt(0x4c570e03, factionStates[i].factionId), e);
                }
        }

        /// <summary>One town (or, with <paramref name="town"/> null, one people) is left out of a part and the others go on: counted for the report, named once in
        /// the log with the mod it comes from, and a generated history without it is marked as partial.</summary>
        private void LeftOut(string what, WorldObject town, Faction people, int key, Exception e)
        {
            Faults[what] = Faults.GetValueOrDefault(what) + 1;
            string name = NameOf(town, people);
            if (SimClock.InHistory)
            {
                lw_historySkipped ??= new List<string>();
                if (lw_historySkipped.Count < MaxSkipped && !lw_historySkipped.Contains(name)) lw_historySkipped.Add(name);
            }
            LWLog.ErrorOnce($"{what}, the others go on: {name}: {e}", key);
        }

        private static string NameOf(WorldObject town, Faction people)
        {
            string mod = "?";
            try
            {
                // A town of an ordinary kind comes from the mod of its people.
                ModContentPack pack = town?.def?.modContentPack is { IsOfficialMod: false } own ? own : people?.def?.modContentPack;
                mod = ReportFile.PackageId(pack?.PackageIdPlayerFacing);
                return (town == null ? people.Name : $"{town.Label}, {people.Name}") + $" ({mod})";
            }
            catch (Exception) // the name is broken too
            {
                return (town == null ? $"people {people?.loadID ?? -1}" : $"town {town.ID}") + $" ({mod})";
            }
        }

        /// <summary>
        /// At war: in an active war (raiders who are everyone's enemy always are). Standing hostility with raiders does
        /// not count, or every faction would always be at war.
        /// </summary>
        public bool AtWar(FactionState fs)
        {
            if (fs?.faction == null) return false;
            if (fs.faction.def.permanentEnemy) return true;
            foreach (War w in wars)
                if (w.Active && w.Involves(fs.factionId)) return true;
            return false;
        }

        public float AverageSettlementsPerFaction()
        {
            int n = 0, total = 0;
            foreach (FactionState fs in factionStates)
                if (fs.faction != null && !fs.faction.defeated && fs.settlements.Count > 0)
                {
                    n++;
                    total += fs.settlements.Count;
                }
            return n == 0 ? 0f : total / (float)n;
        }

        /// <summary>A vanilla faction by its load id (the player's, hidden and new ones too): a dictionary over the faction list, rebuilt when the list's size changes and with the indexes, a miss scans the list.</summary>
        public Faction FactionById(int loadId)
        {
            if (loadId < 0) return null;
            List<Faction> all = Find.FactionManager.AllFactionsListForReading;
            if (factionByLoadIdCount != all.Count) RebuildFactionIndex(all);
            if (factionByLoadId.TryGetValue(loadId, out Faction hit) && hit?.def != null) return hit;
            foreach (Faction f in all)
                if (f?.def != null && f.loadID == loadId)
                {
                    factionByLoadId[loadId] = f;
                    return f;
                }
            return null;
        }

        private void RebuildFactionIndex(List<Faction> all)
        {
            factionByLoadId.Clear();
            foreach (Faction f in all)
                if (f?.def != null) factionByLoadId[f.loadID] = f;
            factionByLoadIdCount = all.Count;
        }

        /// <summary>Keeps ended wars for history, but not forever.</summary>
        private void PruneWars()
        {
            int now = SimClock.Now;
            wars.RemoveAll(w => !w.Active && (long)now - w.endTicks > GenDate.TicksPerYear * 3);
        }

        /// <summary>The faction's state if it has one; never creates (safe inside loops over factionStates). A detached
        /// copy sharing the loadID is not the registered faction: it gets null, and Empire Refactored's PColony never is.</summary>
        public FactionState ExistingStateFor(Faction f) => f?.def != null && !EmpireCompat.IsForeignFaction(f) && stateById.TryGetValue(f.loadID, out FactionState fs) && ReferenceEquals(fs.faction, f) ? fs : null;

        public FactionState StateFor(Faction f)
        {
            // A foreign faction never gets a state, and a row saved by an older build for one stays unreachable.
            if (f?.def == null || EmpireCompat.IsForeignFaction(f)) return null;
            if (stateById.TryGetValue(f.loadID, out FactionState fs)) return fs;
            // A load callback can run after LoadingVars but before FinalizeInit builds the index.
            if (!indexesBuilt && factionStates != null)
            {
                for (int i = factionStates.Count - 1; i >= 0; i--)
                {
                    FactionState saved = factionStates[i];
                    if (saved?.factionId != f.loadID) continue;
                    saved.faction = f;
                    return stateById[f.loadID] = saved;
                }
            }
            if (!FactionState.IsSimulated(f)) return null;
            fs = new FactionState { factionId = f.loadID, faction = f };
            fs.RollTraits(f);
            // Seeded per faction like the traits: states are made at the first tick before history pushes its seed (RebuildIndexes in
            // WorldComponentTick), where the shared stream is seeded from the clock at startup.
            fs.treasury = 500f + Rand.RangeSeeded(0f, 1500f, Gen.HashCombineInt(f.loadID * 7919 + f.randomKey, 0x4C575452));
            factionStates.Add(fs);
            stateById[f.loadID] = fs;
            if (!f.defeated) livingStates.Add(fs);
            return fs;
        }

        // RebuildIndexes always made the last row spendable: preserve that whole row and its position among
        // the survivors; no part of a reserve belongs to a particular copy.
        private void RepairFactionStates()
        {
            factionStates ??= new();
            displacedFactionStates ??= new();
            displacedFactionStates.RemoveAll(x => x == null);
            pendingSplits ??= new();
            // Bind before judging, so a saved row's faction is known here as it is after the load. Empire
            // Refactored's PColony rows are never LW's and leave the simulation indexes here (kept as history only).
            ResolveFactionReferences();
            for (int i = factionStates.Count - 1; i >= 0; i--)
            {
                if (factionStates[i] is { factionId: >= 0 } fs && EmpireCompat.IsForeignFaction(fs.faction))
                {
                    if (!displacedFactionStates.Contains(fs)) displacedFactionStates.Add(fs);
                    factionStates.RemoveAt(i);
                }
            }
            var groups = new Dictionary<int, (int last, int count)>();
            for (int i = 0; i < factionStates.Count; i++)
            {
                if (factionStates[i] is not { factionId: >= 0 } fs) continue;
                groups.TryGetValue(fs.factionId, out var group);
                groups[fs.factionId] = (i, group.count + 1);
            }
            int kept = 0;
            stateById.Clear();
            for (int i = 0; i < factionStates.Count; i++)
            {
                FactionState fs = factionStates[i];
                if (fs == null) continue;
                if (fs.factionId >= 0)
                {
                    var group = groups[fs.factionId];
                    if (i != group.last)
                    {
                        displacedFactionStates.Add(fs);
                        continue;
                    }
                    if (group.count > 1)
                        LWLog.Warning("LW_Audit_DuplicateState".Translate(fs.factionId.Named("ID"), (group.count - 1).Named("COUNT")).Resolve()
                            + $" (factionStates[{i}])");
                    stateById[fs.factionId] = fs;
                }
                factionStates[kept++] = fs;
            }
            factionStates.RemoveRange(kept, factionStates.Count - kept);
        }

        // Storyteller, maps, pawns and road indexes must all be available. The settlement
        // indexes and missing states still wait for the first simulation tick.
        internal void ReconcileLoadedWorld()
        {
            HospitalRoster.Refresh();
            if (preparedForRemoval) RuinExpeditions.Notify_PreparedForRemoval(this);
            else RuinExpeditions.ReconcileLoadedWorld(this);
            foreach (WorldParty party in WorldParty.All) party.CheckPassengerIds();
            if (preparedForRemoval)
            {
                Bridge.Notify_VisitsPreparedForRemoval(this);
                pendingSplits.Clear();
                Revenge.Notify_PreparedForRemoval(this);
                TownThreats.Notify_PreparedForRemoval(this);
                return;
            }
            if (!CanAllocate) return;
            Taken.SettleReturns(this);
            if (historyFailed)
            {
                // Older saves could take orders even though the expiry checks would never run.
                PurchaseOrders.Notify_PreparedForRemoval(this);
                Commissions.Notify_PreparedForRemoval(this);
                RoadContracts.Notify_PreparedForRemoval(this);
                Bounties.Notify_PreparedForRemoval(this);
                Invitations.Notify_PreparedForRemoval(this);
                Bridge.Notify_VisitsPreparedForRemoval(this);
                if (Couriers.Trips.Any()) Couriers.PrepareForRemoval(this);
                TownThreats.Notify_PreparedForRemoval(this);
                return;
            }
            // An OFF load with no outstanding rows needs no cleanup.
            if (lw_frontierExpeditions != null) Frontier.ResolveOutstanding(this); // an OFF world loaded with outstanding expeditions resolves them now
            Figures.RepairLoadedLinks(this);
            Rulers.RepairMissingLeaders(this);
            Roads.ReconcileClaims(roadState);
            Revenge.ReconcileDanger(this);
            Revenge.ReconcileTruces(this);
            HelpMaps.ReconcileLoadedWorld(this);
            TownThreats.ReconcileLoadedWorld(this);
        }

        private void ResolveFactionReferences()
        {
            var factionsById = new Dictionary<int, Faction>();
            if (world?.factionManager?.AllFactionsListForReading is { } factions)
                foreach (Faction f in factions)
                {
                    if (f?.def != null) factionsById[f.loadID] = f;
                    else Log.WarningOnce($"[LivingWorld] Skipping faction {f?.loadID ?? -1} with missing data.", Gen.HashCombineInt(0x4c570e06, f?.loadID ?? -1));
                }
            factionStates.RemoveAll(fs => fs == null);
            foreach (FactionState fs in factionStates) fs.faction = factionsById.GetValueOrDefault(fs.factionId);
        }

        /// <summary>Resolves faction states, seeds uninitialized settlements and rebuilds the per-faction lists.</summary>
        public void RebuildIndexes(bool seedMissing)
        {
            stateById.Clear();
            ResolveFactionReferences();
            foreach (FactionState fs in factionStates)
            {
                fs.settlements.Clear();
                fs.strength = 0f;
                fs.population = 0f;
                // Belt: a foreign row that slipped past the load repair stays out of the lookup index.
                if (fs.faction != null && !EmpireCompat.IsForeignFaction(fs.faction)) stateById[fs.factionId] = fs;
            }
            livingStates.Clear();
            foreach (FactionState fs in factionStates)
                // Empire Refactored's PColony faction is never LW's: a state saved by an older build must not re-enter.
                if (fs.faction != null && !fs.faction.defeated && !EmpireCompat.IsForeignFaction(fs.faction)) livingStates.Add(fs);
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                try
                {
                    if (f?.def != null && !EmpireCompat.IsForeignFaction(f)) StateFor(f);
                }
                catch (Exception e) // a broken people is left out, the others keep their lists
                {
                    LeftOut("a people could not be listed", null, f, Gen.HashCombineInt(0x4c570e0e, f.loadID), e);
                }
            RebuildFactionIndex(Find.FactionManager.AllFactionsListForReading);
            activeSettlements.Clear();
            sickTowns.Clear();
            greyTowns.Clear();
            nextOutbreakCheck = long.MaxValue;
            foreach (Settlement st in Find.WorldObjects.Settlements)
            {
                CompSettlementLife s = null;
                try
                {
                    s = st?.GetComponent<CompSettlementLife>();
                    if (s == null || !CompSettlementLife.IsSimulatable(st)) continue;
                    if (!s.initialized)
                    {
                        if (!seedMissing) continue;
                        SettlementEconomy.Seed(s);
                    }
                    else if (s.productionPerCapita == null || s.populationCapacity <= 0f) SettlementEconomy.RecomputeProfile(s);
                    activeSettlements.Add(s);
                    if (s.sickKind != SickKind.None || s.greyUntil > 0) sickTowns.Add(s);
                    if (s.grey > 0 || s.foodBanUntil > 0) greyTowns.Add(s);
                    if (s.grey > 0 || s.greyUntil > 0) GreyOutbreak.Schedule(this, s);
                    FactionState fs = StateFor(st.Faction);
                    if (fs == null) continue;
                    fs.settlements.Add(s);
                    fs.strength += s.garrison;
                    fs.population += s.population;
                }
                catch (Exception e) // a broken town is left out, the others keep their lists
                {
                    LeftOut("a town could not be listed", st, st?.Faction, Gen.HashCombineInt(0x4c570e0f, st?.ID ?? -1), e);
                    if (s == null) continue;
                    activeSettlements.Remove(s);
                    sickTowns.Remove(s);
                    greyTowns.Remove(s);
                }
            }
            spatial.Rebuild(activeSettlements);
        }

        /// <summary>Drops contexts whose lord no longer exists (map removed, lost track) after a grace period.</summary>
        private void PruneContexts()
        {
            int now = Find.TickManager.TicksGame;
            var live = new HashSet<int>();
            foreach (Map m in Find.Maps)
                foreach (Verse.AI.Group.Lord l in m.lordManager.lords) live.Add(l.loadID);
            contexts.RemoveAll(c => !live.Contains(c.lordId) && now - c.createdTicks > GenDate.TicksPerDay);
        }

        /// <summary>An object was added to or removed from the world: the id index no longer matches (see <see cref="Patch_WorldObjects_Membership"/>).</summary>
        internal static void Notify_WorldObjectsChanged()
        {
            objectIndexDirty = true;
            Territory.Notify_OutpostsMayHaveChanged();
        }

        /// <summary>
        /// World object by id. The index is rebuilt when the world changes, when any object comes or goes (the count alone
        /// misses a ruin replaced in the same tick, and history never advances the tick), or when a lookup misses (once per
        /// lost id: what came from a fallen home asks for it for years).
        /// </summary>
        public static WorldObject WorldObjectById(int id) => LookupObject(id, retryMiss: true);

        // A fallen home is a normal inspect result. Membership notifications invalidate misses too.
        internal static WorldObject InspectObjectById(int id) => LookupObject(id, retryMiss: false);

        private static WorldObject LookupObject(int id, bool retryMiss)
        {
            if (id < 0) return null;
            List<WorldObject> all = Find.WorldObjects.AllWorldObjects;
            int now = Find.TickManager.TicksGame;
            if (objectIndexWorld != Find.World || objectIndexCount != all.Count || objectIndexDirty)
            {
                lostIds.Clear();
                RebuildObjectIndex(all, now);
            }
            if (objectById.TryGetValue(id, out WorldObject o) && !o.Destroyed) return o;
            if (!retryMiss || objectIndexTick == now || !lostIds.Add(id)) return null;
            RebuildObjectIndex(all, now);
            return objectById.TryGetValue(id, out o) && !o.Destroyed ? o : null;
        }

        internal static int ObjectIndexBuilds;
        private static void RebuildObjectIndex(List<WorldObject> all, int now)
        {
            ObjectIndexBuilds++;
            objectById.Clear();
            foreach (WorldObject wo in all) objectById[wo.ID] = wo;
            objectIndexTick = now;
            objectIndexCount = all.Count;
            objectIndexWorld = Find.World;
            objectIndexDirty = false;
        }

        internal static void ScribeNextId(ref int value) => Scribe_Values.Look(ref value, "nextId", 1);

        internal static void ScribeFrontierChoice(ref bool enabled, bool legacyOptIn) =>
            Scribe_Values.Look(ref enabled, "lw_frontierEnabled", legacyOptIn, forceSave: true);

        internal void ExposeFrontier()
        {
            // Saving a null list would write an empty element: only the loaded/allocated list is ever saved. A save
            // made while the setting is off never carries the key at all (while off: absent, not empty).
            if ((lw_frontierExpeditions != null && frontierEnabled && !preparedForRemoval) || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_frontierExpeditions, "lw_frontierExpeditions", LookMode.Deep);
            // Before the per-world switch the mod's setting held for every world, and it was off until the player chose otherwise. A missing
            // list does not mean off: it came with the first expedition.
            LivingWorldSettings settings = LivingWorldMod.Stored;
            ScribeFrontierChoice(ref frontierEnabled, settings.frontierExpeditions && (!settings.frontierByDefault || lw_frontierExpeditions != null));
        }

        public override void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.LoadingVars) idValidationPending = true;
            base.ExposeData();
            Scribe_Values.Look(ref schemaVersion, "schema");
            ScribeNextId(ref nextId);
            Scribe_Values.Look(ref lastDailyTick, "lastDailyTick", -1);
            Scribe_Values.Look(ref historyDone, "historyDone");
            Scribe_Values.Look(ref historyFailed, "historyFailed");
            Scribe_Values.Look(ref firstRunLetterSent, "lw_firstRunLetterSent");
            Scribe_Values.Look(ref conflictAck, "lw_conflictAck");
            Scribe_Collections.Look(ref factionStates, "factionStates", LookMode.Deep);
            Scribe_Collections.Look(ref displacedFactionStates, "lw_displacedFactionStates", LookMode.Deep);
            // This list was added with shared claims and is always written, even empty; preserve its absence across
            // a prepared re-save until live reconciliation succeeds. Never suppress a queued decision.
            if (Scribe.mode != LoadSaveMode.Saving || roadState?.migrateClaims != true || pendingSplits.Count != 0)
                Scribe_Collections.Look(ref pendingSplits, "lw_pendingSplits", LookMode.Value);
            Scribe_Deep.Look(ref chronicle, "chronicle");
            Scribe_Collections.Look(ref contexts, "contexts", LookMode.Deep);
            // A patient can outstay their lord. Save only exposures whose visit has already
            // been settled, so loading never settles it again or duplicates a live context.
            List<IncidentContext> patients = Scribe.mode == LoadSaveMode.Saving
                ? exposedGroups.FindAll(c => c.sickDue > 0 && !contexts.Contains(c)) : null;
            Scribe_Collections.Look(ref patients, "lw_sickPatients", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.LoadingVars && patients != null) exposedGroups.AddRange(patients);
            if (Scribe.mode != LoadSaveMode.Saving || townPatients.Count > 0)
                Scribe_Collections.Look(ref townPatients, "lw_townPatients", LookMode.Deep);
            townPatients ??= new();
            if (Scribe.mode != LoadSaveMode.Saving || silentSwarms.Count > 0 && !preparedForRemoval)
                Scribe_Collections.Look(ref silentSwarms, "lw_silentSwarm", LookMode.Deep);
            silentSwarms ??= new();
            Scribe_Collections.Look(ref wars, "wars", LookMode.Deep);
            Scribe_Collections.Look(ref tradeLinks, "tradeLinks", LookMode.Deep);
            Diplomacy.ExposeCarry();
            Scribe_Collections.Look(ref npcVisits, "lw_npcVisits", LookMode.Deep);
            Scribe_Values.Look(ref npcVisitChronicleQuarter, "lw_npcVisitChronQuarter", -1);
            Scribe_Values.Look(ref npcVisitChronicleCount, "lw_npcVisitChronCount");
            Scribe_Deep.Look(ref roadState, "roadState");
            // Capture the incoming format before FinalizeInit normalizes the missing list.
            if (Scribe.mode == LoadSaveMode.LoadingVars && roadState != null)
                roadState.migrateClaims = schemaVersion <= Schema && pendingSplits == null;
            Scribe_Values.Look(ref warsSeeded, "warsSeeded");
            Scribe_Values.Look(ref initialAvgSettlements, "initialAvgSettlements");
            Scribe_Collections.Look(ref figures, "figures", LookMode.Deep);
            Scribe_Deep.Look(ref invitation, "lw_invitation");
            Scribe_Collections.Look(ref inviteCooldowns, "lw_inviteCooldowns", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref revenge, "revenge", LookMode.Deep);
            if (Scribe.mode != LoadSaveMode.Saving || lw_why is { IsEmpty: false })
                Scribe_Deep.Look(ref lw_why, "lw_why");
            Scribe_Collections.Look(ref aidRequests, "aidRequests", LookMode.Deep);
            Scribe_Collections.Look(ref roots, "roots", LookMode.Deep);
            Scribe_Collections.Look(ref followed, "followed", LookMode.Deep);
            Scribe_Values.Look(ref rebellions, "rebellions");
            Scribe_Values.Look(ref lastRebellionTick, "lastRebellion", FactionState.Never);
            Scribe_Values.Look(ref lastRenewalTick, "lastRenewal", FactionState.Never);
            Scribe_Values.Look(ref initialFactionCount, "initialFactionCount");
            Scribe_Collections.Look(ref refugees, "refugees", LookMode.Deep);
            Scribe_Values.Look(ref lastRefugeesTick, "lastRefugeesTick", FactionState.Never);
            Scribe_Collections.Look(ref warRequests, "warRequests", LookMode.Deep);
            Scribe_Collections.Look(ref prisoners, "prisoners", LookMode.Deep);
            Scribe_Collections.Look(ref deeds, "deeds", LookMode.Deep);
            Scribe_Collections.Look(ref tributaries, "tributaries", LookMode.Deep);
            Scribe_Collections.Look(ref clientFactionIds, "lw_clientFactions", LookMode.Value);
            Scribe_Values.Look(ref clientFactionsCreated, "lw_clientFactionsCreated");
            Scribe_Collections.Look(ref hires, "hires", LookMode.Deep);
            Scribe_Collections.Look(ref siegeCredits, "siegeCredits", LookMode.Deep);
            // A missing key is an empty ledger, not an allocation during an old save's load.
            if (lw_armsDeals != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_armsDeals, "lw_armsDeals", LookMode.Deep);
            Scribe_Collections.Look(ref purchaseOrders, "purchaseOrders", LookMode.Deep);
            Scribe_Collections.Look(ref bounties, "lw_bounties", LookMode.Deep);
            Scribe_Values.Look(ref lastBountyTick, "lw_lastBounty", FactionState.Never);
            Scribe_Collections.Look(ref warDead, "lw_warDead", LookMode.Deep);
            if (lw_mournings != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_mournings, "lw_mournings", LookMode.Deep);
            Scribe_Values.Look(ref heirDay, "lw_heirDay", int.MinValue);
            Scribe_Values.Look(ref heirAttempts, "lw_heirAttempts");
            Scribe_Values.Look(ref nextHeirIndex, "lw_nextHeirIndex");
            if (lw_houses != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_houses, "lw_houses", LookMode.Deep);
            if (lw_ties != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_ties, "lw_ties", LookMode.Deep);
            if (lw_ward != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_ward, "lw_ward", LookMode.Deep);
            if (lw_historySkipped != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_historySkipped, "lw_historySkipped", LookMode.Value);
            if (lw_taken != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_taken, "lw_taken", LookMode.Deep);
            if (lw_removalWaits != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_removalWaits, "lw_removalWaits", LookMode.Value, LookMode.Value);
            if (lw_preachers != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_preachers, "lw_preachers", LookMode.Deep);
            if (lw_faithAnswers != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_faithAnswers, "lw_faithAnswers", LookMode.Deep);
            if (lw_downed != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_downed, "lw_downed", LookMode.Deep);
            if (lw_townThreats != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_townThreats, "lw_townThreats", LookMode.Deep);
            if (lw_helpMaps != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_helpMaps, "lw_helpMaps", LookMode.Deep);
            if (lw_threatCredits != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_threatCredits, "lw_threatCredits", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.Saving) HelpMaps.DropLostShots(this);
            if (lw_trainingShots != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_trainingShots, "lw_trainingShots", LookMode.Value);
            ExposeFrontier();
            if (lw_homeward != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_homeward, "lw_homeward", LookMode.Deep);
            if (lw_ruinExpeditions != null || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_ruinExpeditions, "lw_ruinExpeditions", LookMode.Deep);
            if (lw_colonyEnds is { Count: > 0 } || Scribe.mode != LoadSaveMode.Saving)
                Scribe_Collections.Look(ref lw_colonyEnds, "lw_colonyEnds", LookMode.Deep);
            Scribe_Values.Look(ref lastWarRequestTick, "lastWarRequestTick", FactionState.Never);
            Scribe_Values.Look(ref lastTributeTick, "lastTributeTick", FactionState.Never);
            Scribe_Values.Look(ref lastNeighbourVisitTick, "lastNeighbourVisitTick", FactionState.Never);
            Scribe_Values.Look(ref preparedForRemoval, "preparedForRemoval");
            if (Scribe.mode == LoadSaveMode.Saving) Reeve.Notify_Saving(this);
            Scribe_Values.Look(ref lw_reeve, "lw_reeve");
            Scribe_Collections.Look(ref tributeTruces, "tributeTruces", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref feudEnded, "feudEnded", LookMode.Value, LookMode.Value);
            Scribe_Values.Look(ref lastAidRequestTick, "lastAidRequestTick", FactionState.Never);
            Scribe_Values.Look(ref campEver, "lw_campEver");
            Scribe_Values.Look(ref campClockStartTick, "lw_campClockStart", -1);
            Scribe_Values.Look(ref threatClockStartTick, "lw_threatClockStart", -1);
            Scribe_Values.Look(ref alertDay, "lw_alertDay", -1);
            Scribe_Values.Look(ref alertsToday, "lw_alertsToday");
            Scribe_Values.Look(ref campMessageDay, "lw_campMessageDay", -1);
            Scribe_Values.Look(ref threatLetterDay, "lw_threatLetterDay", -1);
            Scribe_Collections.Look(ref legends, "legends", LookMode.Deep);
            Scribe_Values.Look(ref nextLegendId, "nextLegendId", 1);
            Scribe_Values.Look(ref eraBand, "eraBand", -1);
            Scribe_Values.Look(ref eraSinceYear, "eraSinceYear", int.MinValue);
            Scribe_Values.Look(ref eraReference, "eraReference", -1f);
            Scribe_Values.Look(ref eraReferenceYear, "eraReferenceYear", int.MinValue);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                RepairFactionStates();
                legends ??= new List<LegendRecord>();
                legends.RemoveAll(r => r == null);
                if (nextLegendId < 1) nextLegendId = 1;
                foreach (LegendRecord r in legends)
                    if (r.id >= nextLegendId) nextLegendId = r.id + 1;
                Invitations.Normalize(this);
                idConflictsWithRecords = nextId > 0 && HasConflictingIds();
                chronicle ??= new ChronicleLog();
                contexts ??= new List<IncidentContext>();
                wars ??= new List<War>();
                tradeLinks ??= new List<PairValue>();
                npcVisits ??= new List<NpcVisitPair>();
                npcVisits.RemoveAll(v => v == null);
                roadState ??= new RoadState();
                figures ??= new List<Figure>();
                revenge ??= new List<PendingRevenge>();
                Why.Cull(this);
                aidRequests ??= new List<AidRequest>();
                roots ??= new List<PawnRoot>();
                followed ??= new List<FollowKey>();
                followed.RemoveAll(k => k == null || k.kind > FollowKind.Figure);
                refugees ??= new List<PendingRefugees>();
                warRequests ??= new List<WarRequest>();
                prisoners ??= new List<PrisonerRecord>();
                deeds ??= new List<Deed>();
                tributaries ??= new List<TributaryRecord>();
                tributaries.RemoveAll(r => r == null);
                clientFactionIds ??= new List<int>();
                hires ??= new List<HireContract>();
                hires.RemoveAll(h => h == null);
                siegeCredits ??= new List<SiegeCredit>();
                siegeCredits.RemoveAll(c => c == null);
                lw_armsDeals?.RemoveAll(d => d == null || d.factionA < 0 || d.factionB < 0 || d.factionA == d.factionB);
                PurchaseOrders.Normalize(this);
                prisoners.RemoveAll(r => r?.pawn == null);
                bounties ??= new List<Bounty>();
                bounties.RemoveAll(b => b == null);
                warDead ??= new List<WarDeadRecord>();
                lw_houses?.RemoveAll(r => r == null);
                lw_ties?.RemoveAll(t => t == null);
                lw_ward?.RemoveAll(w =>
                {
                    if (w?.pawn != null) return false;
                    Wards.FreeSeat(this, w);
                    return true;
                });
                lw_taken?.RemoveAll(r => r?.pawn == null);
                if (lw_taken is { Count: 0 }) lw_taken = null;
                lw_preachers?.RemoveAll(r => r == null || r.pawnId < 0 || r.faith == null);
                if (lw_preachers is { Count: 0 }) lw_preachers = null;
                // Earlier saves can have a ban in a town the colony already holds.
                if (lw_preachers != null)
                    foreach (TributaryRecord r in tributaries)
                        if (r.state == TributaryState.Held) FaithSpread.Notify_Held(this, r.settlementId);
                lw_faithAnswers?.RemoveAll(a => a == null || a.factionId < 0);
                if (lw_faithAnswers is { Count: 0 }) lw_faithAnswers = null;
                lw_downed?.RemoveAll(d => d == null || d.pawnId < 0 || d.townId < 0);
                if (lw_downed is { Count: 0 }) lw_downed = null;
                lw_townThreats?.RemoveAll(r => r == null || r.id < 0 || r.townId < 0);
                if (lw_townThreats is { Count: 0 }) lw_townThreats = null;
                lw_helpMaps?.RemoveAll(r => r == null || r.mapId < 0 && r.townId < 0); // one ID is enough to protect a town; HelpMaps.ReconcileLoadedWorld mends the rest
                if (lw_helpMaps is { Count: 0 }) lw_helpMaps = null;
                lw_threatCredits?.RemoveAll(c => c == null || c.factionId < 0);
                if (lw_threatCredits is { Count: 0 }) lw_threatCredits = null;
                if (lw_trainingShots is { Count: 0 }) lw_trainingShots = null;
                lw_frontierExpeditions?.RemoveAll(r => r == null); // no allocation: a missing key stays missing
                lw_ruinExpeditions?.RemoveAll(r => r == null || r.ruinId < 0);
                lw_colonyEnds?.RemoveAll(e => e == null || e.name == null);
                if (lw_colonyEnds is { Count: 0 }) lw_colonyEnds = null;
                warDead.RemoveAll(r => r?.pawn == null);
                lw_mournings ??= new List<MourningRecord>();
                lw_mournings.RemoveAll(r => r == null);
                tributeTruces ??= new Dictionary<int, int>();
                feudEnded ??= new Dictionary<int, int>();
                roots.RemoveAll(r => r?.pawn == null);
                aidRequests.RemoveAll(r => r?.commodity == null);
                idValidationPending = false;
                if (schemaVersion < Schema) schemaVersion = Schema;
                if (!CanAllocate) ReportIdFailure();
                objectIndexTick = -1;
                lostIds.Clear();
                SplitFactions.MigrateLegacy(this);
            }
        }
    }

    /// <summary>Any world object coming or going invalidates the component's object-id index (see <see cref="LivingWorldComponent.WorldObjectById"/>).</summary>
    public sealed class InvitationLoadComponent : GameComponent
    {
        private readonly Game game;

        public InvitationLoadComponent(Game game) => this.game = game;

        public override void LoadedGame()
        {
            LivingWorldComponent comp = game == Current.Game && LivingWorldComponent.Instance is { } live && live.world == Find.World ? live : null;
            if (comp != null) Reeve.Notify_Loaded(comp);
            Invitations.Notify_MapsFinalized(game);
            comp?.ReconcileLoadedWorld();
        }
    }

    [HarmonyPatch]
    public static class Patch_WorldObjects_Membership
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add));
            yield return AccessTools.Method(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Remove));
        }

        public static void Postfix() => LivingWorldComponent.Notify_WorldObjectsChanged();
    }
}
