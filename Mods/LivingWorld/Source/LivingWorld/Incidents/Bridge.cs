using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>Why a deferred incident did (not) happen at the colony, from the step that failed.</summary>
    public enum DeferredOutcome
    {
        Done,
        /// <summary>Nothing was run (no stored incident, the map is no longer a home), a trade/visit that did not happen, or a raid that failed
        /// before the arrival and group steps (its faction was replaced, or is no longer hostile): not retried, the band turns back.</summary>
        NotApplicable,
        /// <summary>The arrival mode could not resolve a spawn spot (walled in by rock or water).</summary>
        NoWayIn,
        /// <summary>The arrival resolved, but generation produced nobody (see <see cref="Bridge.ExecuteDeferred(WorldParty, ContextKind, out DeferredOutcome)"/>).</summary>
        NoPawns,
        Threw,
    }

    /// <summary>
    /// The storyteller bridge: raids and trade caravans set out from real settlements and travel to the colony as
    /// world parties; groups on the colony map are tied to their home settlement and go home afterwards.
    /// </summary>
    public static partial class Bridge
    {
        /// <summary>Set while a deferred incident executes: the lords it makes get this context.</summary>
        public static IncidentContext Scope;
        private sealed record DeferredWorker(IncidentWorker Worker, IncidentParms Parms, DeferredWorker Previous);
        [ThreadStatic] private static DeferredWorker deferredWorker;

        internal static bool BypassesDispatch(IncidentWorker worker, IncidentParms parms)
        {
            for (DeferredWorker frame = deferredWorker; frame != null; frame = frame.Previous)
                if (ReferenceEquals(frame.Worker, worker) && ReferenceEquals(frame.Parms, parms)) return true;
            return ExactVisit(worker, parms) != null;
        }

        internal static Action<IncidentContext, WorldParty> ObserveVisitReturn;

        public static bool RaidWorkerSwapped, TraderWorkerSwapped, VisitorWorkerSwapped;

        /// <summary>Test hooks: faction loadID → settlement the next war band / trade caravan comes from (not saved).
        /// Revenge raids use the saved PendingRevenge instead.</summary>
        public static readonly Dictionary<int, int> PreferredSource = new Dictionary<int, int>();
        public static readonly Dictionary<int, int> PreferredTradeSource = new Dictionary<int, int>();
        public static readonly Dictionary<int, int> PreferredVisitSource = new Dictionary<int, int>();
        /// <summary>Test hook: the first attempt of the next war band raid fails as "no way in" (exercises the retry).</summary>
        public static bool TestFailNextRaid;
        /// <summary>Test hook: the next trade caravan's arrival fails before the incident runs (exercises the hand-back of a requested caravan).</summary>
        internal static bool TestFailNextTrade;
        /// <summary>Test hook: the next raid attempts of war bands fail with these outcomes, one each, instead of reaching vanilla
        /// (NoPawns: after the arrival's spawn spot resolved, so generation was the step that came up empty).</summary>
        public static readonly Queue<DeferredOutcome> TestRaidFaults = new Queue<DeferredOutcome>();
        public static int StatRaidRetries, StatRaidNoWayIn, StatRaidNoPawns, StatWarBandsTurnedBack;
        /// <summary>Turn-back messages sent, by message key (tests hook letters only).</summary>
        public static readonly Dictionary<string, int> StatTurnBackMessages = new Dictionary<string, int>();
        /// <summary>One raid attempt of a deferred war band (autotests only): what vanilla was given and how it ended.</summary>
        public struct RaidAttempt
        {
            public float points, pointsAfter;
            public string arrival;
            public int? seed;
            public DeferredOutcome result;
        }
        public static readonly List<RaidAttempt> RaidAttempts = new List<RaidAttempt>();
        /// <summary>A failed raid attempt is tried again at most this many times with a fresh group (cleared seed).</summary>
        public const int MaxGroupRerolls = 2;

        // Only Hospitality's safety question can defer this spawn. A dismissed dialog must not keep the map alive.
        internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IncidentParms, GuestQuestion> PendingVisitOrigin = new();

        internal sealed record GuestQuestion(Map Map, IncidentContext Visit);

        internal static bool RememberGuestQuestion(IncidentWorker worker, IncidentParms parms, Map map)
        {
            if (deferredWorker == null || deferredWorker.Worker != worker || deferredWorker.Parms != parms || parms?.target != map
                || Scope is not { kind: ContextKind.Visit } visit || visit.factionId != parms.faction?.loadID) return false;
            PendingVisitOrigin.AddOrUpdate(parms, new GuestQuestion(map, visit));
            return true;
        }

        internal static bool SpawnGuests(IncidentParms parms, Map map, Func<bool> spawn)
        {
            if (parms == null || !PendingVisitOrigin.TryGetValue(parms, out GuestQuestion question)) return spawn();
            PendingVisitOrigin.Remove(parms);
            IncidentContext visit = question.Visit;
            if (question.Map != map || parms.target != map || parms.faction?.loadID != visit.factionId) return spawn();
            IncidentContext previous = Scope;
            Scope = visit;
            try { return spawn(); }
            finally { Scope = previous; }
        }

        /// <summary>Counters for the autotest (not saved).</summary>
        public static int StatWarBands, StatMerchants, StatVisitors, StatRaidsArrived, StatTradesArrived, StatVisitsArrived, StatReturns, StatVisitLords;
        /// <summary>Of the dispatched raid parties, how many marched as a raiding party.</summary>
        public static int StatRaidingParties;

        /// <summary>Startup edits declarations without constructing a worker or changing a cached worker.</summary>
        public static void SwapWorkers()
        {
            IncidentWorkers.Swap(IncidentDefOf.RaidEnemy, nameof(IncidentDefOf.RaidEnemy), typeof(IncidentWorker_RaidEnemy), typeof(IncidentWorker_RaidEnemy_LW));
            IncidentWorkers.Swap(IncidentDefOf.TraderCaravanArrival, nameof(IncidentDefOf.TraderCaravanArrival),
                typeof(IncidentWorker_TraderCaravanArrival), typeof(IncidentWorker_TraderCaravanArrival_LW));
            IncidentWorkers.Swap(IncidentDefOf.VisitorGroup, nameof(IncidentDefOf.VisitorGroup), typeof(IncidentWorker_VisitorGroup), typeof(IncidentWorker_VisitorGroup_LW));
        }

        internal static void VerifyWorkers()
        {
            RaidWorkerSwapped = IncidentWorkers.Ready(IncidentDefOf.RaidEnemy, typeof(IncidentWorker_RaidEnemy_LW));
            TraderWorkerSwapped = IncidentWorkers.Ready(IncidentDefOf.TraderCaravanArrival, typeof(IncidentWorker_TraderCaravanArrival_LW));
            VisitorWorkerSwapped = (!HospitalityCompat.Active || IncidentDefOf.VisitorGroup?.workerClass != HospitalityCompat.VisitorWorkerType)
                && IncidentWorkers.Ready(IncidentDefOf.VisitorGroup, typeof(IncidentWorker_VisitorGroup_LW));
        }

        /// <summary>The colony map a world party can walk to (surface home map), or null.</summary>
        public static Map TravelTarget(IncidentParms parms) => parms?.target is Map m ? TravelTarget(m) : null;

        public static Map TravelTarget(Map map)
        {
            if (map == null || map.Parent == null || Territory.LayerOf(map.Tile)?.IsRootSurface != true || !map.IsPlayerHome) return null;
            return map;
        }

        /// <summary>A settlement of the faction that can send a party to the tile: near ones weighted by strength.</summary>
        public static Settlement PickSource(Faction faction, PlanetTile target, bool needStrength) => PickSource(faction, target, needStrength, float.MaxValue, null);

        /// <summary>As above, from towns within <paramref name="maxTiles"/> that pass <paramref name="ok"/>: both cut the candidates before the 5 nearest are kept.</summary>
        /// <param name="raids">Towns that raided lately and how often: each time makes the next one less likely.</param>
        public static Settlement PickSource(Faction faction, PlanetTile target, bool needStrength, float maxTiles, System.Predicate<CompSettlementLife> ok = null,
            Dictionary<int, int> raids = null)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.StateFor(faction);
            if (fs == null) return null;
            if (fs.settlements.Count == 0)
            {
                // A people born today is not in the daily lists yet; one that truly has no town costs no rebuild.
                if (comp.indexesBuilt && !Find.WorldObjects.Settlements.Any(s => s.Faction == faction)) return null;
                comp.RebuildIndexes(seedMissing: true);
            }
            var near = new List<(CompSettlementLife s, float d)>();
            foreach (CompSettlementLife s in fs.settlements)
            {
                if (Sickness.Shut(s) || !WorldParty.Owned(s.Settlement, faction) || (ok != null && !ok(s)) || !Find.WorldReachability.CanReach(s.Settlement.Tile, target)) continue;
                float dist = Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, target);
                if (dist > maxTiles) continue;
                near.Add((s, dist));
            }
            if (near.Count == 0) return null;
            near.SortBy(x => x.d);
            if (near.Count > 5) near.RemoveRange(5, near.Count - 5);
            (CompSettlementLife s, float d) pick = near.RandomElementByWeight(x => (needStrength ? x.s.garrison + 50f : 100f) / Mathf.Pow(x.d + 5f, 2f)
                * (raids != null && raids.TryGetValue(x.s.Settlement.ID, out int n) ? Mathf.Pow(Tuning.T.raidSourceRepeatFactor, n) : 1f));
            return pick.s.Settlement;
        }

        /// <summary>The towns whose raids set out for the colony within the last <c>raidSourceMemoryDays</c>, and how many: read from the chronicle, nothing of it is saved.</summary>
        internal static Dictionary<int, int> RecentRaidSources()
        {
            var towns = new Dictionary<int, int>();
            List<ChronicleEntry> entries = LivingWorldComponent.Instance.chronicle.entries;
            long since = SimClock.TicksAbs - (long)Tuning.T.raidSourceMemoryDays * GenDate.TicksPerDay;
            for (int i = entries.Count - 1; i >= 0 && entries[i].ticksAbs >= since; i--)
            {
                ChronicleEntry e = entries[i];
                if (e.worldObjectId < 0 || !e.involvesPlayer || (e.def != LWChronicleDefOf.LW_WarBandMarches && e.def != LWChronicleDefOf.LW_RaidingPartyMarches)) continue;
                towns[e.worldObjectId] = towns.TryGetValue(e.worldObjectId, out int n) ? n + 1 : 1;
            }
            return towns;
        }

        /// <summary>The town a war band at the colony sets out from: <see cref="PickSource"/>, but not the town of a hostage the colony holds (Story/Hostages.cs) while another can send it, and rather not the town that sent the last ones.</summary>
        internal static Settlement RaidSource(Faction f, PlanetTile target)
        {
            int shield = Hostages.ShieldedHome(f);
            Dictionary<int, int> raids = RecentRaidSources();
            if (shield < 0) return PickSource(f, target, true, float.MaxValue, null, raids);
            Hostages.StatShieldedRaids++;
            // The second pick runs only when no other town qualifies: at most one draw.
            return PickSource(f, target, true, float.MaxValue, s => s.Settlement.ID != shield, raids) ?? PickSource(f, target, true, float.MaxValue, null, raids);
        }

        /// <summary>A party of this people can set out to the colony or home from it: a full map does not refuse it (<see cref="PartyBudget.PlayerCap"/>).</summary>
        public static bool PartiesAllowed(Faction faction)
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            return s.worldParties && PartyBudget.RoomForPlayer && faction != null && FactionState.IsSimulated(faction);
        }

        /// <summary>Points per fighter the dispatch-time estimate assumes: the 300-points / 3-fighters gate ratio.</summary>
        internal const float PointsPerFighter = 100f;

        /// <summary>The approximate humanlike fighters this many points brings; the group is drawn at arrival.</summary>
        internal static int EstimatedFighters(float points) => points <= 0f ? 0 : Mathf.Max(1, Mathf.RoundToInt(points / PointsPerFighter));

        /// <summary>The kind a raid of this many points and fighters marches as: below either presentation bar, a raiding
        /// party; null when that def is gone, so the march is refused rather than called a war band.</summary>
        internal static PartyKindDef RaidKindFor(float points, int fighters)
        {
            float pointBar = Tuning.T?.smallRaidMaxPoints ?? 0f;
            int fighterBar = Tuning.T?.smallRaidMaxFighters ?? 0;
            bool below = (pointBar > 0f && points < pointBar) || (fighterBar > 0 && fighters < fighterBar);
            return below ? LWPartyDefOf.LW_RaidingParty : LWPartyDefOf.LW_WarBand;
        }

        /// <summary>Why a vendetta's band comes. A raid with no deed and no feud behind it is the ruler's own vengeance: its letter names the ruler below
        /// (LW_WarBandRulerVengeance), and nobody fell, so there is nothing to say here (null).</summary>
        internal static TaggedString? RevengeIntro(PendingRevenge q, Faction f, Settlement source)
        {
            if (q != null && Hostages.IsRescueFor(q))
                return "LW_HostageRescueIntro".Translate(f.NameColored, Hostages.NameOf(q).Named("NAME"), source.Label.Named("ORIGIN"));
            if (q?.lw_tribute == true) return "LW_TributeRaidIntro".Translate(f.NameColored);
            if (q != null && q.causeId < 0 && q.figureId < 0) return null;
            return "LW_RevengeIntro".Translate(f.NameColored, source.Label.Named("ORIGIN"));
        }

        /// <summary>Raid: a war band sets out instead of the raid appearing at once. False = fire it the vanilla way.</summary>
        public static bool TryDispatchRaid(IncidentDef def, IncidentParms parms) => TryDispatchRaid(def, parms, hired: false);

        /// <summary>The raid of a squad the people of the parms paid for (Compat/MercenariesCompat.cs): it leaves from their town like a war band, but no warlord of theirs leads it.</summary>
        internal static bool TryDispatchHiredRaid(IncidentDef def, IncidentParms parms) => TryDispatchRaid(def, parms, hired: true);

        /// <summary>What can be told before the people, the strategy and the way in are drawn.</summary>
        internal static bool MayMarch(IncidentParms parms)
        {
            if (!LivingWorldMod.Settings.raidsAsWarBands || !LivingWorldMod.Settings.worldParties) return UnmarchedRaids.Refuse(RaidRefusal.SettingOff);
            if (parms.quest != null || (!parms.questTag.NullOrEmpty() && parms.questTag != Revenge.QuestTag)) return UnmarchedRaids.Refuse(RaidRefusal.Quest);
            if (parms.forced) return UnmarchedRaids.Refuse(RaidRefusal.Forced);
            return TravelTarget(parms) != null || UnmarchedRaids.Refuse(RaidRefusal.NoHomeMap);
        }

        private static bool TryDispatchRaid(IncidentDef def, IncidentParms parms, bool hired)
        {
            bool revenge = parms.questTag == Revenge.QuestTag;
            if (!MayMarch(parms)) return false;
            Map map = TravelTarget(parms);
            if (parms.raidArrivalMode == null || !parms.raidArrivalMode.walkIn) return UnmarchedRaids.Refuse(RaidRefusal.NotOnFoot);
            if (parms.faction == null || !FactionState.IsSimulated(parms.faction)) return UnmarchedRaids.Refuse(RaidRefusal.NoPeople);
            if (!PartiesAllowed(parms.faction)) return UnmarchedRaids.Refuse(RaidRefusal.PartyCap);
            Settlement source = null;
            PendingRevenge q = revenge ? Revenge.PeekQueued(parms.faction) : null; // forgotten once the band is out: a failed dispatch leaves the raid queued, and its entry with it
            int prefId = q?.homeId ?? -1;
            bool prefFromQueue = prefId >= 0;
            if (prefId < 0 && PreferredSource.TryGetValue(parms.faction.loadID, out int testPref)) prefId = testPref;
            PreferredSource.Remove(parms.faction.loadID);
            if (LivingWorldComponent.WorldObjectById(prefId) is Settlement pref && pref.Faction == parms.faction
                && !Sickness.Shut(pref.GetComponent<CompSettlementLife>()) && pref.GetComponent<CompSettlementLife>()?.Active == true && Find.WorldReachability.CanReach(pref.Tile, map.Tile)
                && !Hostages.Diverts(parms.faction, pref, prefFromQueue ? q : null))
                source = pref;
            source ??= RaidSource(parms.faction, map.Tile);
            if (!WorldParty.Owned(source, parms.faction)) return UnmarchedRaids.Refuse(RaidRefusal.NoTown);
            // A dread warlord at its head draws more to the band. The bonus lifts the points before the kind is chosen,
            // so the band launches as the kind those points earn; a kind that is gone refuses the march.
            int requested = q?.figureId ?? -1;
            Figure warlord = !hired && LivingWorldMod.Settings.figures && Figures.RaidLeader(source.ID, parms.faction.loadID, requested) is Figure w
                && w.Available && !Riders.RidesElsewhere(w, -1) ? w : null;
            // Leave an unavailable avenger's return to the ordinary no-march settlement.
            if (requested >= 0 && LivingWorldMod.Settings.figures && (warlord == null || source.ID != q.homeId)) return UnmarchedRaids.Refuse(RaidRefusal.AvengerAway);
            float basePoints = parms.points;
            // The fighter count is only known on arrival: at dispatch the points bar decides who rides, is named and earns the bonus.
            bool rides = warlord != null && basePoints >= Tuning.T.warlordMinPoints;
            // Not on top of a revenge raid's own bonus (the larger one counts), and never past vanilla's threat cap (a raid asked for above it keeps its points).
            bool bonus = rides && warlord.Renowned && LivingWorldMod.Settings.AddsDanger;
            float points = bonus
                ? Mathf.Max(basePoints, Mathf.Min(basePoints * (revenge ? Careers.DreadWarlordPoints / Revenge.PointsFactor : Careers.DreadWarlordPoints), 10000f))
                : basePoints;
            PartyKindDef raidKind = RaidKindFor(points, EstimatedFighters(points));
            if (!PartyBudget.CanMake(raidKind)) return UnmarchedRaids.Refuse(RaidRefusal.NoPartyKind);
            CompSettlementLife life = source.GetComponent<CompSettlementLife>();
            float paid = Mathf.Min(life.garrison, basePoints); // the levy is charged on the request: the bonus does not cost the town more
            WorldParty p = WorldParty.Launch(raidKind, parms.faction, source, map.Parent);
            p.strength = points;
            p.strengthPaid = paid;
            p.deferredDef = def;
            p.deferredParms = parms;
            LivingWorldSettings st = LivingWorldMod.Settings;
            p.LimitTravelTime(Mathf.RoundToInt(st.warBandMaxHours * GenDate.TicksPerHour));
            if (!WorldParty.Owned(source, parms.faction) || p.Destroyed || p.phase != PartyPhase.Outbound || p.deferredParms == null)
            {
                // No way there after all: the storyteller's raid happens the vanilla way.
                if (!p.Destroyed) p.Disband();
                return UnmarchedRaids.Refuse(RaidRefusal.NoRoute);
            }
            parms.spawnCenter = IntVec3.Invalid;
            life.garrison -= paid;
            Revenge.Forget(q);
            if (rides && Riders.Active) p.lw_figureId = warlord.id;
            Revenge.Notify_BandLeft(q, parms, rides && warlord.id == q?.figureId);
            // The bonus lands only on a raid that actually set out: a refused march leaves the vanilla request whole.
            if (bonus) parms.points = points;
            bool small = raidKind == LWPartyDefOf.LW_RaidingParty;
            int eta = p.TicksToArrive();
            TaggedString text = (hired ? "LW_HiredSquadSpottedText" : small ? "LW_RaidingPartySpottedText" : "LW_WarBandSpottedText").Translate(parms.faction.NameColored, source.Label.Named("ORIGIN"), map.Parent.Label.Named("COLONY"),
                eta.ToStringTicksToPeriod().Named("ETA"), (hired ? MercenariesCompat.Strength(parms.points) : BandSize.Word(parms.points)).Named("STRENGTH"));
            if (revenge && RevengeIntro(q, parms.faction, source) is { } intro) text = intro + "\n\n" + text;
            FactionState raiders = LivingWorldComponent.Instance.StateFor(parms.faction);
            if (raiders != null && raiders.goal == RulerGoalKind.Avenge && raiders.GoalAgainst(Faction.OfPlayer) && parms.faction.leader != null)
                text += "\n\n" + "LW_WarBandRulerVengeance".Translate(Rulers.DisplayName(parms.faction.leader).Named("NAME"));
            // A known warlord at its head: say so now, not with a second letter when they arrive.
            if (rides)
                text += "\n\n" + (warlord.FeudOpen
                    ? "LW_WarBandAvenger".Translate(warlord.pawn.Named("PAWN"), (warlord.avenges ?? "?").Named("FALLEN"), warlord.nemesisName.Named("SLAYER"), source.Label.Named("HOME"), Tuning.T.warlordMinFighters.Named("FIGHTERS"))
                    : "LW_WarBandLedBy".Translate(warlord.pawn.Named("PAWN"), source.Label.Named("HOME"), (warlord.visits + 1).Named("VISITS")));
            Letter spotted = LetterMaker.MakeLetter((hired ? "LW_HiredSquadSpottedLabel" : small ? "LW_RaidingPartySpottedLabel" : "LW_WarBandSpottedLabel").Translate(parms.faction.Name), text,
                LetterDefOf.ThreatSmall, new LookTargets(p), parms.faction);
            Find.LetterStack.ReceiveLetter(spotted);
            p.DiscloseMarch(map.Parent);
            // The Why? of the march (Story/Why.cs): a vendetta's facts as Schedule kept them, or the storyteller's ask; then the town. A caller we do not know gets no record. Written after every roll above.
            WhyDraft why = Why.Begin();
            if (q != null) Revenge.Explain(why, q, led: rides && warlord.id == q.figureId);
            else if (Why.StorytellerAsked(parms)) why.Add(WhyKind.Storyteller);
            if (revenge && why.Facts.Count == 0) why.Add(WhyKind.NotKept);
            if (why.Facts.Count > 0) why.Add(WhyKind.Home, source.ID, name: source.Label);
            why.link = p.ID; // the letter of the arrival finds the record by the band
            // The chronicle says what marched: a raiding party is not a war band, so it gets its own entry (truth rule).
            ChronicleEventDef ce = small ? LWChronicleDefOf.LW_RaidingPartyMarches : LWChronicleDefOf.LW_WarBandMarches;
            ChronicleEntry marched = LivingWorldComponent.Instance.chronicle.Record(ce, ce.text.Formatted(parms.faction.Name.Named("FACTION"), source.Label.Named("ORIGIN"),
                map.Parent.Label.Named("COLONY")).Resolve(), parms.faction, Faction.OfPlayer, source, silent: true);
            if (why.Commit(marched) != null) Why.LinkLetter(spotted, marched.id);
            // StatWarBands counts every dispatched raid party (the compat/tour checks read it as "a raid marched");
            // StatRaidingParties separates the small ones.
            StatWarBands++;
            if (small) StatRaidingParties++;
            return true;
        }

        /// <summary>Trade caravan: merchants set out from a friendly settlement. False = arrive the vanilla way.</summary>
        public static bool TryDispatchTraders(IncidentDef def, IncidentParms parms)
        {
            if (parms.forced || parms.quest != null) return Refused("traders", "forced/quest");
            Map map = TravelTarget(parms);
            if (!PartyBudget.CanMake(LWPartyDefOf.LW_Merchants) || map == null || !PartiesAllowed(parms.faction) || parms.faction.HostileTo(Faction.OfPlayer)) return Refused("traders", $"map {map != null}, parties allowed {PartiesAllowed(parms.faction)}");
            // A refused dispatch passes the original hint to the synchronous worker.
            // Only a genuinely absent hint permits order or distance based selection.
            var hint = TradeHint(def, parms);
            Settlement source;
            if (hint == null)
                source = PurchaseOrders.OriginFor(parms.faction, map) ?? PickSource(parms.faction, map.Tile, needStrength: false);
            else
            {
                source = Seller(hint);
                if (source == null)
                {
                    hint.rejected = true;
                    return Refused("traders", "preferred seller unavailable");
                }
                TakeSeller(hint);
            }
            if (!WorldParty.Owned(source, parms.faction)) return Refused("traders", "no source settlement");
            WorldParty p = LaunchTraders(def, parms, map, source);
            parms.spawnCenter = IntVec3.Invalid;
            AnnounceDeparture(def, p, source, parms, map, Awaited(source));
            StatMerchants++;
            return true;
        }

        /// <summary>The colony has an open deal with a merchant of this town: goods to hand over or goods ordered.</summary>
        private static bool Awaited(Settlement town)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            return comp.figures.Any(f => f.commissionDef != null && f.homeId == town.ID && Commissions.CanCollect(f))
                || PurchaseOrders.Active && comp.purchaseOrders?.Any(o => o.townId == town.ID && o.ownerFactionId == town.Faction?.loadID
                    && PurchaseOrders.Validate(o, Find.TickManager.TicksGame) == null) == true;
        }

        /// <summary>Merchants set out from <paramref name="source"/> carrying the incident, to arrive in the time the walk takes (capped by the setting).</summary>
        internal static WorldParty LaunchTraders(IncidentDef def, IncidentParms parms, Map map, Settlement source)
        {
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Merchants, parms.faction, source, map.Parent);
            try
            {
                p.strength = parms.points > 0f ? parms.points : 300f;
                p.deferredDef = def;
                p.deferredParms = parms;
                if (parms.traderKind != null) p.SetTraderKind(parms.traderKind); // the caravan met on the road trades what was asked for
                if (RequestedTraders.TestLaunchThrows) throw new System.InvalidOperationException("test: the launch throws");
                p.LimitTravelTime(Mathf.RoundToInt(LivingWorldMod.Settings.merchantMaxHours * GenDate.TicksPerHour));
            }
            catch
            {
                // A party that was not launched owns nothing: the caller's request goes on (to the queue) with one owner.
                p.deferredParms = null;
                p.Disband();
                throw;
            }
            return p;
        }

        /// <summary>
        /// The colony asked a town for a caravan (Request trader, <see cref="RequestedTraders"/>): the merchants walk from that town. False = the request goes to
        /// vanilla's queue as it was made (the town is no longer fit, no party could be made, or the walk had no route).
        /// </summary>
        public static bool TryDispatchRequestedTraders(IncidentDef def, IncidentParms parms, Settlement source)
        {
            Map map = TravelTarget(parms);
            if (!RequestedTraders.Active || map == null || !WorldParty.Owned(source, parms.faction) || parms.faction == null || parms.faction.HostileTo(Faction.OfPlayer) || !PartiesAllowed(parms.faction) || !RequestedTraders.TownOk(parms.faction, source, map))
                return false;
            WorldParty p;
            // A route that fails inside the launch is the launch's failure: the request goes to the queue below, not back to it from the party.
            bool previousLaunch = RequestedTraders.Launching;
            RequestedTraders.Launching = true;
            try
            {
                p = LaunchTraders(def, parms, map, source);
                p.lw_stopsLeft = 0;
                if (RequestedTraders.TestLaunchFails && !p.Destroyed) p.kind.Worker.DestinationLost(p);
            }
            finally
            {
                RequestedTraders.Launching = previousLaunch;
            }
            if (p.Destroyed || p.phase != PartyPhase.Outbound || p.deferredParms == null)
            {
                if (!p.Destroyed) p.Disband();
                return false;
            }
            parms.spawnCenter = IntVec3.Invalid;
            StatMerchants++;
            RequestedTraders.StatLaunched++;
            AnnounceDeparture(def, p, source, parms, map, awaited: true);
            return true;
        }

        /// <summary>A group sets out for the colony. Merchants the colony waits for (<paramref name="awaited"/>) give a message when they are six hours away or more; every other group is a
        /// silent entry in the Chronicle. The entry does not count as the colony's own: renown counts those.</summary>
        private static void AnnounceDeparture(IncidentDef def, WorldParty p, Settlement source, IncidentParms parms, Map map, bool awaited)
        {
            try
            {
                if (p == null || p.Destroyed || !p.Spawned || p.phase != PartyPhase.Outbound
                    || p.deferredParms != parms || p.deferredDef != def) return;
                NamedArgument origin = source.Label.Named("ORIGIN"), faction = parms.faction.Name.Named("FACTION"), colony = map.Parent.Label.Named("COLONY"),
                    trader = TraderKinds.Name(parms.traderKind).Named("KIND");
                int eta = p.TicksToArrive();
                if (Testing.StorytellerACensus.Enabled) Testing.StorytellerACensus.Departed(parms, p, source, map, eta);
                if (awaited && eta >= 6 * GenDate.TicksPerHour)
                {
                    var notice = new Message("LW_MerchantsOnTheWay".Translate(origin, faction, colony, eta.ToStringTicksToPeriod().Named("ETA"), trader), MessageTypeDefOf.NeutralEvent, new LookTargets(p));
                    MessageLines.Send(notice);
                    if (Messages.IsLive(notice)) p.DiscloseMarch(map.Parent);
                    return;
                }
                ChronicleEventDef told = p.kind == LWPartyDefOf.LW_Visitors ? LWChronicleDefOf.LW_VisitorsSetOut : LWChronicleDefOf.LW_MerchantsSetOut;
                string arrival = ArrivalDate((long)GenTicks.TicksAbs + eta, Find.WorldGrid.LongLatOf(map.Tile).x);
                if (LivingWorldComponent.Instance.chronicle.RecordIfAvailable(told, told.text.Formatted(origin, faction, colony, arrival.Named("ETA"), TraderKinds.Head(parms.traderKind).Named("KIND")).Resolve(),
                    parms.faction, tile: source.Tile, silent: true) != null)
                    p.DiscloseMarch(map.Parent);
            }
            catch (System.Exception e)
            {
                IncidentWorkers.Warn(def, $"departure notice failed: {e.GetBaseException().Message}");
            }
        }

        /// <summary>Day and hour of an arrival, "13th of Aprimay, 9h". The year is left out: the entry has its own date, and with the year a caravan's line is cut.</summary>
        internal static string ArrivalDate(long absTicks, float longitude) =>
            GenDate.QuadrumDateStringAt(absTicks, longitude) + ", " + GenDate.HourInteger(absTicks, longitude) + "LetterHour".Translate();

        /// <summary>The faction has peaceful groups (visitors) to send.</summary>
        public static bool CanSendVisitors(Faction f) =>
            f?.def.pawnGroupMakers != null && f.def.pawnGroupMakers.Any(m => m.kindDef == PawnGroupKindDefOf.Peaceful);

        private static bool Refused(string what, string why)
        {
            if (Testing.AutoTest.Active) LWLog.Message($"[bridge] {what} not dispatched: {why}");
            return false;
        }

        /// <summary>A settlement asked for by the caller (neighbourly visits, tests), if it can still send the group.</summary>
        internal static float InterceptionCredit(WorldParty band)
        {
            if (band.deferredParms != null || band.contextId >= 0) return Mathf.Max(0f, band.strengthPaid);
            return Mathf.Max(0f, Mathf.Min(band.strengthPaid, band.strength));
        }

        // A declined dispatch can execute synchronously while its preferred town is still in scope.
        private static PreferredVisitFrame TradeHint(IncidentDef def, IncidentParms parms)
        {
            if (parms?.faction == null || parms.target is not Map map) return null;
            if (preferredFrame is { } hint && hint.def == def && ReferenceEquals(hint.parms, parms)
                && hint.faction == parms.faction && hint.target == map) return hint.townId >= 0 ? hint : null;
            return PreferredTradeSource.TryGetValue(parms.faction.loadID, out int id) && id >= 0
                ? new PreferredVisitFrame { faction = parms.faction, target = map, townId = id } : null;
        }

        private static Settlement Seller(PreferredVisitFrame hint) =>
            !hint.rejected && LivingWorldComponent.WorldObjectById(hint.townId) is Settlement town
            && !Sickness.Shut(town.GetComponent<CompSettlementLife>()) && WorldParty.Owned(town, hint.faction) && Find.WorldReachability.CanReach(town.Tile, hint.target.Tile) ? town : null;

        private static void TakeSeller(PreferredVisitFrame hint)
        {
            if (hint == preferredFrame) hint.townId = -1;
            else PreferredTradeSource.Remove(hint.faction.loadID);
        }

        [ThreadStatic] private static PreferredVisitFrame directTrade;
        internal static bool RunDirectTrade(IncidentDef def, IncidentParms parms, Func<bool> run)
        {
            var outer = directTrade;
            directTrade = null;
            try
            {
                if (TradeHint(def, parms) is { } hint)
                {
                    int id = hint.townId;
                    var source = Seller(hint);
                    TakeSeller(hint);
                    directTrade = new PreferredVisitFrame { target = hint.target, faction = hint.faction,
                        townId = id, def = def, parms = source == null ? null : parms };
                }
                return run();
            }
            finally { directTrade = outer; }
        }

        internal static Settlement TakePreferred(Dictionary<int, int> preferred, Faction faction, Map map, IncidentDef def, IncidentParms parms)
        {
            int id;
            if (preferredFrame is PreferredVisitFrame frame && ReferenceEquals(frame.parms, parms) && frame.def == def && frame.faction == faction && frame.target == map)
            {
                id = frame.townId;
                frame.townId = -1;
            }
            else if (!preferred.Remove(faction.loadID, out id)) return null;
            return LivingWorldComponent.WorldObjectById(id) is Settlement s && s.Faction == faction
                && !Sickness.Shut(s.GetComponent<CompSettlementLife>()) && s.GetComponent<CompSettlementLife>()?.Active == true && Find.WorldReachability.CanReach(s.Tile, map.Tile) ? s : null;
        }

        private static readonly Dictionary<System.Type, System.Reflection.MethodInfo> workerMethods = new Dictionary<System.Type, System.Reflection.MethodInfo>();

        private static bool ExecuteWorkerDirect(IncidentWorker worker, IncidentParms parms)
        {
            System.Type t = worker.GetType();
            if (!workerMethods.TryGetValue(t, out System.Reflection.MethodInfo m))
                workerMethods[t] = m = HarmonyLib.AccessTools.Method(t, "TryExecuteWorker", new[] { typeof(IncidentParms) });
            return m != null ? (bool)m.Invoke(worker, new object[] { parms }) : worker.TryExecute(parms);
        }

        internal static List<Faction> VisitorCandidates()
        {
            var candidates = new List<Faction>();
            foreach (FactionState fs in LivingWorldComponent.Instance.factionStates)
                if (fs.faction != null && fs.settlements.Count > 0 && !fs.faction.HostileTo(Faction.OfPlayer) && !fs.faction.def.permanentEnemy
                    && CanSendVisitors(fs.faction))
                    candidates.Add(fs.faction);
            return candidates;
        }

        /// <summary><see cref="VisitorCandidates"/> is wider than the worker's own choice, which also reads the temperature and the enemies on the map.</summary>
        internal static bool WorkerAccepts(IncidentDef def, Faction f, IncidentParms parms) =>
            (def.Worker as IncidentWorker_PawnsArrive)?.FactionCanBeGroupSource(f, parms) != false;

        /// <summary>Visitors: a group sets out from a friendly settlement. False = arrive the vanilla (or Hospitality) way.</summary>
        public static bool TryDispatchVisitors(IncidentDef def, IncidentParms parms)
        {
            if (parms == null || parms.forced || parms.quest != null) return false;
            Map map = TravelTarget(parms);
            if (map == null || !PartyBudget.CanMake(LWPartyDefOf.LW_Visitors)) return false;
            // The group's faction may not be chosen yet: pick a friendly simulated faction with a settlement in reach.
            Faction faction = parms.faction;
            Settlement tied = null;
            if (faction == null)
            {
                var candidates = VisitorCandidates();
                // Hospitality also calls this bridge. Only our own visitor worker opts into locality.
                if (def == IncidentDefOf.VisitorGroup && !HospitalityCompat.Active && def?.workerClass == typeof(IncidentWorker_VisitorGroup_LW)
                    && Locality.OpenChoice(parms, LWPartyDefOf.LW_Visitors))
                {
                    tied = Reeve.TiedTown(parms, map, traders: false, s => candidates.Contains(s.Faction) && WorkerAccepts(def, s.Faction, parms));
                    if (tied != null)
                    {
                        if (Testing.ReeveCensus.Enabled) Testing.ReeveCensus.Choosing(candidates.Count, null);
                        faction = tied.Faction;
                    }
                    else if (!Locality.TryPick(candidates, map, parms, ContextKind.Visit, out faction, f => WorkerAccepts(def, f, parms))) return false;
                }
                else if (!candidates.TryRandomElement(out faction)) return false;
            }
            // A faction without peaceful groups (the Empire) cannot walk in as visitors at all: leave it to vanilla.
            if (!CanSendVisitors(faction)) return Refused("visitors", "no peaceful group makers");
            // Spaceports flies Hospitality guests in by shuttle (only those): leave them to it.
            if (!PartiesAllowed(faction) || faction.HostileTo(Faction.OfPlayer) || (HospitalityCompat.Active && SpaceportsCompat.WouldFly(map, faction))) return false;
            Settlement source = tied ?? TakePreferred(PreferredVisitSource, faction, map, def, parms) ?? PickSource(faction, map.Tile, needStrength: false);
            if (!WorldParty.Owned(source, faction)) return false;
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Visitors, faction, source, map.Parent);
            parms.faction = faction;
            p.strength = parms.points > 0f ? parms.points : 80f;
            p.deferredDef = def;
            p.deferredParms = parms;
            parms.spawnCenter = IntVec3.Invalid;
            p.LimitTravelTime(Mathf.RoundToInt(LivingWorldMod.Settings.merchantMaxHours * GenDate.TicksPerHour));
            AnnounceDeparture(def, p, source, parms, map, awaited: false);
            StatVisitors++;
            return true;
        }

        /// <summary>A war band turns back at the colony: the message says why (by key), and the test counter for that key goes up.</summary>
        public static void SendTurnBackMessage(WorldParty p, string key)
        {
            StatTurnBackMessages[key] = (StatTurnBackMessages.TryGetValue(key, out int n) ? n : 0) + 1;
            TaggedString text = key == "LW_WarBandHeldBack"
                ? key.Translate(p.Label.Named("BAND"), (p.Destination?.Label ?? "?").Named("COLONY"))
                : key.Translate(p.Label);
            MessageLines.Send(text, new LookTargets(p), MessageTypeDefOf.NeutralEvent);
        }

        /// <summary>Runs a party's stored incident at the colony, with its context in scope. True if it happened.</summary>
        public static bool ExecuteDeferred(WorldParty p, ContextKind kind) => ExecuteDeferred(p, kind, out _);

        /// <summary>
        /// As above, and says why a war band's raid did not come. A failed raid is tried again from the request as it was made: no way in → another
        /// walk-in arrival, once; nobody generated → a fresh group with the seed cleared, up to <see cref="MaxGroupRerolls"/> more times.
        /// </summary>
        public static bool ExecuteDeferred(WorldParty p, ContextKind kind, out DeferredOutcome outcome) =>
            ExecuteDeferred(p, kind, p?.deferredParms == null ? null : IncidentWorkers.ReadDeferred(p.deferredDef), out outcome, out _);

        internal static bool ExecuteDeferred(WorldParty p, ContextKind kind, IncidentWorker worker, out DeferredOutcome outcome, out bool visitOwned)
        {
            visitOwned = kind == ContextKind.Visit && (IsExecutingVisit(p) || IsDispatchingParty(p));
            outcome = DeferredOutcome.NotApplicable;
            IncidentParms parms = p?.deferredParms;
            if (visitOwned || parms == null || worker == null || p.deferredDef != worker.def) return false;
            if (parms.target is not Map map || map.Parent == null || !map.IsPlayerHome || !Find.Maps.Contains(map)) return false;
            if (kind == ContextKind.Visit && BookingForVisit(p, worker) is Invitation booking)
            {
                visitOwned = true;
                bool visited = ExecuteVisit(p, worker, booking);
                outcome = visited ? DeferredOutcome.Done : DeferredOutcome.NotApplicable;
                return visited;
            }
            if (ModRaids.Changed(worker) || (ModRaids.Handles(worker) && (p.Faction == null || parms.faction != p.Faction))) return false;
            // Consumed now: an incident that throws must not fire again on the next tick.
            p.deferredParms = null;
            int avengerId = Revenge.TakeReturn(parms);
            if (TestFailNextTrade && kind == ContextKind.Trade)
            {
                TestFailNextTrade = false;
                return false;
            }
            IncidentContext previousScope = Scope;
            DeferredWorker previousWorker = deferredWorker;
            ArrivalNotice previousNotice = arrivalNotice;
            var context = new IncidentContext
            {
                kind = kind,
                originId = p.originId,
                originName = p.originName,
                factionId = p.Faction?.loadID ?? -1,
                partyId = p.ID,
                sickDue = PlagueTravel.Marked(p) ? 0 : -1,
                // A requested caravan already on the road in an older save may still have a stop.
                mayStop = p.lw_stopsLeft == 1 && !(kind == ContextKind.Trade && parms.forced),
                strengthPaid = p.strengthPaid,
                points = parms.points,
                createdTicks = Find.TickManager.TicksGame,
                mapLabel = map.Parent.Label,
                lw_figureId = p.lw_figureId,
                avengerId = avengerId,
                rescuePawn = kind == ContextKind.Raid ? Revenge.TakeRescue(parms) : -1,
            };
            if (kind == ContextKind.Raid) context.raidLords = new();
            Scope = context;
            deferredWorker = new DeferredWorker(worker, parms, previousWorker);
            try
            {
                arrivalNotice = TrackArrival(p, kind, worker, parms, map);
                parms.spawnCenter = IntVec3.Invalid;
                bool ok;
                int lettersBefore = Find.LetterStack?.LettersListForReading?.Count ?? 0;
                if (kind == ContextKind.Raid && worker is IncidentWorker_RaidEnemy_LW raid && raid.GetType() == typeof(IncidentWorker_RaidEnemy_LW))
                {
                    outcome = ExecuteRaid(p, raid, parms);
                    ok = outcome == DeferredOutcome.Done;
                    // No way in: the colony cannot be entered from the map's edge (walled in by rock or water); the war band turns back
                    // (PartyWorker_WarBand), as a vanilla raid with nowhere to enter would not happen.
                    if (outcome == DeferredOutcome.NoWayIn) StatRaidNoWayIn++;
                    if (outcome == DeferredOutcome.NoPawns) StatRaidNoPawns++;
                }
                else
                {
                    try
                    {
                        ok = worker switch
                        {
                            IncidentWorker_TraderCaravanArrival_LW trade when trade.GetType() == typeof(IncidentWorker_TraderCaravanArrival_LW) => trade.ExecuteNow(parms),
                            IncidentWorker_VisitorGroup_LW visit when visit.GetType() == typeof(IncidentWorker_VisitorGroup_LW) => visit.ExecuteNow(parms),
                            _ when ModRaids.Handles(worker) => ExecuteModRaid(worker, parms),
                            // Other workers (Hospitality's): run the worker itself, not TryExecute (the storyteller counted it at dispatch).
                            _ => ExecuteWorkerDirect(worker, parms),
                        };
                        outcome = ok ? DeferredOutcome.Done : DeferredOutcome.NotApplicable;
                    }
                    catch (System.Exception e)
                    {
                        LWLog.Error($"deferred {p.deferredDef.defName} from {p.Label} failed: {e}");
                        ok = false;
                        outcome = DeferredOutcome.Threw;
                    }
                }
                if (ok && kind == ContextKind.Raid)
                {
                    if (worker.GetType() == typeof(IncidentWorker_RaidEnemy_LW) || ModRaids.Handles(worker))
                        Why.LinkBandLetters(lettersBefore, p.ID, parms); // the raid letter answers Why? with the march's record
                    AssignRaidShares(context);
                    StatRaidsArrived++;
                }
                if (ok && kind == ContextKind.Trade) StatTradesArrived++;
                if (ok && kind == ContextKind.Visit) StatVisitsArrived++;
                if (ok && kind != ContextKind.Raid && Testing.StorytellerACensus.Enabled) Testing.StorytellerACensus.Arrived(p);
                if (ok && Testing.ReeveCensus.Enabled) Testing.ReeveCensus.Arrived(p, parms.points);
                if (Testing.AutoTest.Active) LWLog.Message($"[bridge] {p.Label} arrived: {kind} executed={ok} ({outcome})");
                if (ok) NameArrival(arrivalNotice, p, context);
                return ok;
            }
            finally
            {
                arrivalNotice = previousNotice;
                deferredWorker = previousWorker;
                Scope = previousScope;
                Revenge.SettleReturn(avengerId, map);
            }
        }

        /// <summary>Both supported workers fail only before spawning. Retry with the same people, strength and way in.</summary>
        private static bool ExecuteModRaid(IncidentWorker worker, IncidentParms parms)
        {
            IncidentParms asked = parms.ShallowCopy();
            for (int rerolls = 0; !ExecuteWorkerDirect(worker, parms); rerolls++)
            {
                if (rerolls == MaxGroupRerolls || Scope.raidLords?.Count > 0) return false;
                parms.faction = asked.faction;
                parms.points = asked.points;
                parms.raidStrategy = asked.raidStrategy;
                parms.raidArrivalMode = asked.raidArrivalMode;
                parms.pawnGroupMakerSeed = null;
                parms.spawnCenter = IntVec3.Invalid;
                StatRaidRetries++;
            }
            return true;
        }

        /// <summary>The war band's raid: attempts until one brings the raid or the way to retry is used up.</summary>
        private static DeferredOutcome ExecuteRaid(WorldParty p, IncidentWorker_RaidEnemy_LW worker, IncidentParms parms)
        {
            // The request as it was made. Vanilla adjusts the points in place and may resolve an arrival, age restriction or spawn spot
            // of its own, so every attempt starts from here (a retry from the leftovers would compound the points).
            float points = parms.points;
            RaidStrategyDef strategy = parms.raidStrategy;
            RaidAgeRestrictionDef age = parms.raidAgeRestriction;
            PawnsArrivalModeDef arrival = parms.raidArrivalMode;
            int? seed = parms.pawnGroupMakerSeed;
            // Of a specified group (quest and aid raids; vanilla's SpawnThreats reads both): the request, not scratch.
            int count = parms.pawnCount;
            PawnKindDef kind = parms.pawnKind;
            bool repicked = false;
            int rerolls = 0;
            while (true)
            {
                Restore();
                DeferredOutcome result = TryRaidOnce(p, worker, parms);
                if (result == DeferredOutcome.Done || result == DeferredOutcome.Threw) return result;
                string failedArrival = arrival?.defName, why;
                if (result == DeferredOutcome.NoWayIn && !repicked)
                {
                    // The band walked there: another way in on foot, same strategy.
                    Restore();
                    PawnsArrivalModeDef next = PickWalkInArrival(parms, arrival);
                    if (next == null) return result;
                    repicked = true;
                    arrival = next;
                    why = $"another walk-in arrival ({next.defName})";
                }
                else if (result == DeferredOutcome.NoPawns && rerolls < MaxGroupRerolls)
                {
                    rerolls++;
                    seed = null;
                    why = $"a fresh group ({rerolls}/{MaxGroupRerolls})";
                }
                else return result;
                if (Testing.AutoTest.Active)
                    LWLog.Message($"[bridge] raid of {parms.faction?.Name} failed: {result} hostile={parms.faction?.HostileTo(Faction.OfPlayer)} arrival={failedArrival} " +
                                  $"strategy={strategy?.defName} points={points:F0}; retrying with {why}");
                StatRaidRetries++;
            }

            void Restore()
            {
                parms.points = points;
                parms.raidStrategy = strategy;
                parms.raidAgeRestriction = age;
                parms.raidArrivalMode = arrival;
                parms.pawnGroupMakerSeed = seed;
                parms.spawnCenter = IntVec3.Invalid;
                parms.pawnCount = count;
                parms.pawnKind = kind;
            }
        }

        /// <summary>One try at the raid, from the parms as they stand. Which step failed is told by asking the arrival mode for its spawn
        /// spot again (without drawing from the game's random stream), not by the spot left in the parms (modes that need none cannot fail
        /// there). A failure with the faction replaced or no longer hostile is neither: vanilla stopped before the arrival and group steps
        /// (or another mod's patch refused, Combat Extended's embargo among them), so it is NotApplicable and not retried.</summary>
        private static DeferredOutcome TryRaidOnce(WorldParty p, IncidentWorker_RaidEnemy_LW worker, IncidentParms parms)
        {
            var entry = new RaidAttempt { points = parms.points, arrival = parms.raidArrivalMode?.defName, seed = parms.pawnGroupMakerSeed };
            Faction faction = parms.faction;
            DeferredOutcome result;
            if (TestFailNextRaid)
            {
                TestFailNextRaid = false;
                result = DeferredOutcome.NoWayIn;
            }
            else if (TestRaidFaults.Count > 0)
            {
                result = TestRaidFaults.Dequeue();
                if (result == DeferredOutcome.NoPawns && !SpawnSpotResolves(parms)) result = DeferredOutcome.NoWayIn;
            }
            else
            {
                try
                {
                    result = worker.ExecuteNow(parms) ? DeferredOutcome.Done
                        : parms.faction != faction || parms.faction == null || !parms.faction.HostileTo(Faction.OfPlayer) || !CeCompat.CanRaid(faction) ? DeferredOutcome.NotApplicable
                        : SpawnSpotResolves(parms) ? DeferredOutcome.NoPawns : DeferredOutcome.NoWayIn;
                    // Combat Extended's prefix refused the raid (the faction was broken after the band set out): nothing to reroll.
                    if (result == DeferredOutcome.NotApplicable && faction != null && !CeCompat.CanRaid(faction) && Testing.AutoTest.Active)
                        LWLog.Message($"[bridge] raid of {faction.Name}: CE embargo, the band's raid is not made");
                }
                catch (System.Exception e)
                {
                    LWLog.Error($"deferred {p.deferredDef.defName} from {p.Label} failed: {e}");
                    result = DeferredOutcome.Threw;
                }
            }
            if (Testing.AutoTest.Active)
            {
                entry.pointsAfter = parms.points;
                entry.result = result;
                RaidAttempts.Add(entry);
            }
            return result;
        }

        private static readonly System.Reflection.FieldInfo MapEdgeCellsField = AccessTools.Field(typeof(CellFinder), "mapEdgeCells");
        private static readonly System.Reflection.FieldInfo MapEdgeCellsSizeField = AccessTools.Field(typeof(CellFinder), "mapEdgeCellsSize");

        /// <summary>The raid's arrival mode finds its spawn spot (asked on a copy: the parms of the real attempt stay as they are). The resolvers draw from
        /// the random stream and the edge search shuffles <c>CellFinder</c>'s cached list of edge cells in place, so both are put back: the probe must not
        /// change what the game rolls. Only walk-in modes get here.</summary>
        private static bool SpawnSpotResolves(IncidentParms parms)
        {
            if (parms.raidArrivalMode == null) return false;
            IncidentParms probe = parms.ShallowCopy();
            probe.spawnCenter = IntVec3.Invalid;
            Rand.PushState();
            try
            {
                return KeepingEdgeCells(() => probe.raidArrivalMode.Worker.TryResolveRaidSpawnCenter(probe));
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>Runs <paramref name="body"/> and leaves <c>CellFinder</c>'s edge cell cache as it was, on every exit: the list the game
        /// had (same reference, same order), or none if the body was the first to need one, and the map size the list was built for (the
        /// game rebuilds the list when the size differs, so a list put back under another map's size would pass for that map's edge).</summary>
        internal static T KeepingEdgeCells<T>(System.Func<T> body)
        {
            if (MapEdgeCellsField == null || MapEdgeCellsSizeField == null) return body();
            var edgeCells = MapEdgeCellsField.GetValue(null) as List<IntVec3>;
            object size = MapEdgeCellsSizeField.GetValue(null);
            List<IntVec3> order = edgeCells?.ToList();
            try
            {
                return body();
            }
            finally
            {
                MapEdgeCellsField.SetValue(null, edgeCells);
                MapEdgeCellsSizeField.SetValue(null, size);
                if (edgeCells != null)
                {
                    edgeCells.Clear();
                    edgeCells.AddRange(order);
                }
            }
        }

        /// <summary>A walk-in arrival of the raid's strategy that fits the colony map, by vanilla's weights; the one that just failed
        /// only if it is the only one.</summary>
        private static PawnsArrivalModeDef PickWalkInArrival(IncidentParms parms, PawnsArrivalModeDef failed)
        {
            if (parms.raidStrategy?.arriveModes == null) return null;
            List<PawnsArrivalModeDef> modes = parms.raidStrategy.arriveModes.Where(m => m.walkIn && m.Worker.CanUseWith(parms) && m.Worker.GetSelectionWeight(parms) > 0f).ToList();
            if (modes.Count > 1) modes.Remove(failed);
            return modes.TryRandomElementByWeight(m => m.Worker.GetSelectionWeight(parms), out PawnsArrivalModeDef pick) ? pick : null;
        }

        // Keep removed lords in the denominator. Their allocation must never pass to another lord.
        internal static void AssignRaidShares(IncidentContext scope)
        {
            float total = 0f;
            foreach (var (ctx, lord) in scope.raidLords)
            {
                if (ctx.raidShareAssigned) return;
                // Include later additions, but never shrink the denominator when a pawn was lost.
                ctx.generatedPower = Mathf.Max(ctx.generatedPower, GroupPower(lord, ctx));
                total += ctx.generatedPower;
            }
            float remaining = Mathf.Max(0f, scope.strengthPaid);
            foreach (var (ctx, _) in scope.raidLords)
            {
                float fraction = total > 0f ? ctx.generatedPower / total : 1f / scope.raidLords.Count;
                ctx.strengthPaid = Mathf.Min(remaining, Mathf.Max(0f, scope.strengthPaid * fraction));
                remaining -= ctx.strengthPaid;
                ctx.raidShareAssigned = true;
                ctx.awaitingRaidShare = false;
            }
            foreach (var (ctx, lord) in scope.raidLords)
            {
                if (!ctx.removedBeforeShare) continue;
                ctx.removedBeforeShare = false;
                SettleLord(lord, lord.faction, ctx, LivingWorldComponent.Instance);
            }
        }

        internal static float GroupPower(Lord lord, IncidentContext ctx)
        {
            float power = ctx.exitedPower;
            foreach (Pawn pawn in lord.ownedPawns) power += pawn.kindDef?.combatPower ?? 40f;
            return power;
        }

        private static bool Attributing(LivingWorldComponent comp) =>
            comp is { CanAllocate: true, preparedForRemoval: false, historyFailed: false } && !LivingWorldMod.PreparingForRemoval;

        // Only mutation paths may retire a broken link. UI queries simply reject stale provenance.
        internal static bool Linked(IncidentContext ctx, Faction sender) => !ctx.originUnlinked
            && sender != null && ctx.factionId == sender.loadID
            && WorldParty.Owned(LivingWorldComponent.WorldObjectById(ctx.originId) as Settlement, sender);

        private static bool CheckLink(IncidentContext ctx, Lord lord) => CheckLink(ctx, lord?.faction);

        private static bool CheckLink(IncidentContext ctx, Faction f)
        {
            if (ctx.campPartyId >= 0 || ctx.defendedTownId >= 0 || Linked(ctx, f)) return true;
            ctx.originUnlinked = true;
            return false;
        }

        // ---- Groups on the colony map ----

        // A visit already on the map continues under its existing lord. Drop the bookkeeping that could send a Living World return party.
        internal static void Notify_VisitsPreparedForRemoval(LivingWorldComponent comp)
        {
            comp.contexts.Clear();
            PendingVisitOrigin.Clear();
        }

        /// <summary>A new lord on a player home map: tie it to its home settlement.</summary>
        public static void Notify_LordMade(Lord lord, Map map) => Notify_LordMade(lord, map, null);

        public static void Notify_LordMade(Lord lord, Map map, IEnumerable<Pawn> startingPawns)
        {
            if (lord == null || map == null || lord.faction == null || !FactionState.IsSimulated(lord.faction) || Mourners.Making(lord) || MercenariesCompat.Answering) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!Attributing(comp) || !map.lordManager.lords.Contains(lord) || ContextOf(lord) != null) return;
            if (!ShouldAttributeOrdinaryLord(lord, map, startingPawns)) return;
            IncidentContext ctx = null;
            if (Scope != null && Scope != visitExecution?.template)
            {
                if (Scope.kind == ContextKind.Visit && comp.preparedForRemoval) return;
                ctx = Scope.CloneForLord(lord.loadID);
                ctx.lordRef = lord;
            }
            else if (map.IsPlayerHome && map.Tile.Valid)
            {
                ContextKind? kind = KindOf(lord);
                if (kind == null || (kind == ContextKind.Visit && comp.preparedForRemoval)) return;
                Settlement origin = null;
                // A vanilla caravan (parties off or full, or one that came without a dispatch) also brings an open order's merchant: the ordering town, no draw.
                if (kind == ContextKind.Trade && directTrade is { townId: >= 0 } direct
                    && direct.faction == lord.faction && direct.target == map)
                {
                    int supplied = direct.townId;
                    direct.townId = -1;
                    origin = LivingWorldComponent.WorldObjectById(supplied) as Settlement;
                    if (direct.parms == null || !WorldParty.Owned(origin, lord.faction))
                    {
                        comp.contexts.Add(new IncidentContext { id = comp.NextId(), kind = ContextKind.Trade,
                            factionId = lord.faction.loadID, lordId = lord.loadID, lordRef = lord, originId = supplied,
                            originName = origin?.Label, originUnlinked = true, createdTicks = Find.TickManager.TicksGame });
                        return;
                    }
                }
                if (kind == ContextKind.Trade) origin ??= PurchaseOrders.OriginFor(lord.faction, map);
                origin ??= NearestSettlement(lord.faction, map.Tile);
                if (origin == null) return;
                ctx = new IncidentContext
                {
                    id = comp.NextId(),
                    kind = kind.Value,
                    mayStop = kind is ContextKind.Trade or ContextKind.Visit,
                    originId = origin.ID,
                    originName = origin?.Label,
                    factionId = lord.faction.loadID,
                    lordId = lord.loadID,
                    lordRef = lord,
                    createdTicks = Find.TickManager.TicksGame,
                    mapLabel = map.Parent?.Label,
                };
            }
            if (ctx == null) return;
            ctx.questGroup = (ctx.kind == ContextKind.Trade || ctx.kind == ContextKind.Visit)
                && (lord.ownedPawns.Count == 0 || lord.ownedPawns.Any(pawn => pawn != null && Invitations.QuestReserved(pawn)));
            if (ctx.questGroup) ctx.mayStop = false;
            ctx.goodwillAtStart = lord.faction.HasGoodwill ? lord.faction.PlayerGoodwill : 0;
            bool roadWares = ctx.kind == ContextKind.Trade && ctx.partyId >= 0 && WorldParty.All.Find(p => p.ID == ctx.partyId)?.HandOverStock(lord) == true;
            foreach (Pawn p in lord.ownedPawns) ctx.silverAtStart += SilverOf(p);
            if (ctx.kind == ContextKind.Visit) StatVisitLords++;
            comp.contexts.Add(ctx);
            PlagueTravel.Register(comp, ctx);
            if (Scope?.raidLords != null && ctx.kind == ContextKind.Raid && ctx.partyId == Scope.partyId
                && lord.faction.loadID == Scope.factionId && !ctx.raidShareAssigned)
            {
                ctx.awaitingRaidShare = true;
                Scope.raidLords.Add((ctx, lord));
            }
            bool linked = CheckLink(ctx, lord);
            if (linked)
            {
                // Clan pillagers can bring or become their town's warlord. Hired squads keep only the levy and party link.
                if (ctx.kind != ContextKind.Raid || !MercenariesCompat.Handles(deferredWorker?.Worker))
                    Figures.Notify_GroupArrived(lord, ctx);
                if (ctx.kind is ContextKind.Visit or ContextKind.Passing) FollowSwap(lord, startingPawns as List<Pawn>);
            }
            if (ctx.awaitingRaidShare) ctx.generatedPower = GroupPower(lord, ctx);
            if (!linked) return;
            RememberFaiths(lord, ctx);
            if (map.IsPlayerHome)
            {
                VisitorStories.Notify_GroupArrived(lord, ctx, thank: true);
                if (ctx.kind == ContextKind.Raid)
                {
                    RaidMorale.Notify_RaidLordMade(lord, ctx);
                    RaidGear.Notify_RaidLordMade(lord);
                    Hostages.Notify_RaidLordMade(lord, map, Hostages.DirectRescue ?? ctx.rescuePawn);
                }
            }
            // Trade caravans carry what their home market can spare (wares shown on the road were measured there).
            if (ctx.kind == ContextKind.Trade && !roadWares && LivingWorldComponent.WorldObjectById(ctx.originId) is Settlement home)
            {
                CompSettlementLife life = home.GetComponent<CompSettlementLife>();
                if (life != null && life.Active)
                    foreach (Pawn p in lord.ownedPawns)
                        if (p.inventory != null) MarketTrade.BiasStock(p.inventory.innerContainer, life);
            }
        }

        /// <summary>
        /// Vanilla's visitor worker goes on with its own list after the lord is made: it picks the small trader from it and names the leader
        /// it finds there. A figure who took a visitor's place takes their slot in that list too. Returns the slot, -1 when nobody was
        /// replaced (or when it is not plain who replaced whom).
        /// </summary>
        internal static int FollowSwap(Lord lord, List<Pawn> group)
        {
            if (lord == null || group == null) return -1;
            int slot = -1;
            for (int i = 0; i < group.Count; i++)
            {
                if (group[i] == null || group[i].lord == lord) continue;
                if (slot >= 0) return -1;
                slot = i;
            }
            if (slot < 0) return -1;
            Pawn figure = null;
            foreach (Pawn p in lord.ownedPawns)
            {
                if (!p.RaceProps.Humanlike || group.Contains(p)) continue;
                if (figure != null) return -1;
                figure = p;
            }
            if (figure == null) return -1;
            group[slot] = figure;
            return slot;
        }

        private static ContextKind? KindOf(Lord lord)
        {
            if (lord.faction.HostileTo(Faction.OfPlayer)) return lord.LordJob is LordJob_AssaultColony or LordJob_StageThenAttack or LordJob_Siege ? ContextKind.Raid : null;
            if (lord.LordJob is LordJob_TradeWithColony) return ContextKind.Trade;
            // Vanilla's and Hospitality's visit lord jobs share a name; Spaceports adds shuttle variants of both.
            string job = lord.LordJob?.GetType().Name;
            if (job == "LordJob_VisitColony" || job == "LordJob_ShuttleVisitColony") return ContextKind.Visit;
            if (job == "LordJob_ShuttleTradeWithColony") return ContextKind.Trade;
            // Travellers passing by; a quest that sends people across the map says itself who they are.
            if (lord.LordJob is LordJob_TravelAndExit && lord.ownedPawns.Count > 0 && !lord.ownedPawns.Any(Invitations.QuestReserved)) return ContextKind.Passing;
            return null;
        }

        public static Settlement NearestSettlement(Faction f, PlanetTile tile)
        {
            PlanetLayer layer = Territory.LayerOf(tile);
            if (layer == null) return null;
            Settlement best = null;
            float bestD = float.MaxValue;
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (s == null || s.Faction != f || Territory.LayerOf(s.Tile) != layer || Sickness.Shut(s.GetComponent<CompSettlementLife>())) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(s.Tile, tile);
                if (d < bestD)
                {
                    bestD = d;
                    best = s;
                }
            }
            return best;
        }

        public static IncidentContext ContextOf(Lord lord)
        {
            if (lord == null) return null;
            List<IncidentContext> list = LivingWorldComponent.Instance?.contexts;
            if (list == null) return null;
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i].lordId == lord.loadID) return list[i];
            return null;
        }

        public static void Notify_PawnExited(Pawn pawn, Lord lord)
        {
            Couriers.Exited(pawn,lord);
            IncidentContext ctx = ContextOf(lord);
            if (ctx == null || !Attributing(LivingWorldComponent.Instance) || !CheckLink(ctx, lord)) return;
            CountExit(ctx, pawn.kindDef?.combatPower ?? 40f, SilverOf(pawn));
        }

        private static void CountExit(IncidentContext ctx, float power, int silver)
        {
            ctx.pawnsExited++;
            ctx.exitedPower += power;
            ctx.exitedSilver += silver;
        }

        // The count above hangs on one hook the runtime can drop without a word, and a group of which nobody was seen leaving is written off as
        // fallen. So Pawn.ExitMap, which tells the lord, is a second witness: it counts only what the hook did not hear.

        /// <summary>A pawn of one of our groups inside Pawn.ExitMap, with what they carry at that moment.</summary>
        internal sealed class SeenExit
        {
            internal Pawn pawn;
            internal Lord lord;
            internal IncidentContext ctx;
            internal float power;
            internal int silver;
            /// <summary>The hook ran for this pawn, or the exit is counted already.</summary>
            internal bool done;
            /// <summary>The exit this one happens in (a pawn carried off the map by another).</summary>
            internal SeenExit outer;
        }

        private static SeenExit exiting;

        /// <summary>Before Pawn.ExitMap; null for a pawn without one of our groups, and for one that joins a caravan (the lord is not told of an exit then).</summary>
        internal static SeenExit SeeExit(Pawn pawn, bool mayJoinCaravan)
        {
            Lord lord = pawn.GetLord();
            IncidentContext ctx = ContextOf(lord);
            if (ctx == null || mayJoinCaravan && CaravanExitMapUtility.CanExitMapAndJoinOrCreateCaravanNow(pawn)) return null;
            return exiting = new SeenExit { pawn = pawn, lord = lord, ctx = ctx, power = pawn.kindDef?.combatPower ?? 40f, silver = SilverOf(pawn), outer = exiting };
        }

        /// <summary>The group of a pawn that is leaving the map right now, also when the lord is gone with its last pawn; null for one of no group of ours.</summary>
        internal static IncidentContext ExitingContext(Pawn pawn)
        {
            for (SeenExit e = exiting; e != null; e = e.outer)
                if (e.pawn == pawn) return e.ctx;
            return null;
        }

        /// <summary>The lord's hook ran for this pawn, whatever the reason they were lost for.</summary>
        internal static void HearExit(Pawn pawn)
        {
            for (SeenExit e = exiting; e != null; e = e.outer)
                if (e.pawn == pawn) e.done = true;
        }

        /// <summary>After Pawn.ExitMap, also when it threw: then it is not <paramref name="completed"/>, and they may still stand on the map.</summary>
        internal static void EndExit(SeenExit exit, bool completed)
        {
            exiting = exit.outer;
            CountUnheard(exit);
            if (!completed || exit.pawn.Spawned || exit.pawn.GetLord() != null) return;
            // A guest on the way home, not one who was recruited, arrested or carried off. Travellers passing by go on, not home.
            if (exit.ctx.kind is ContextKind.Visit or ContextKind.Trade && exit.pawn is { Dead: false, IsPrisoner: false, Faction: { } people } && Linked(exit.ctx, people))
                FaithSpread.CameHome(exit.pawn, Commissions.IssuerTown(exit.ctx.originId, people), exit.ctx.createdTicks, exit.ctx.lw_faiths?.GetValueOrDefault(exit.pawn.thingIDNumber));
        }

        // Still in the group: the game never got to tell the lord, or the lord keeps those who leave. No sign.
        private static void CountUnheard(SeenExit exit)
        {
            if (exit.done || exit.pawn.GetLord() == exit.lord) return;
            exit.done = true;
            HookGuard.ExitUnheard();
            if (Attributing(LivingWorldComponent.Instance) && CheckLink(exit.ctx, exit.lord)) CountExit(exit.ctx, exit.power, exit.silver);
        }

        internal static int SilverOf(Pawn pawn)
        {
            int n = 0;
            if (pawn.inventory != null)
                foreach (Thing t in pawn.inventory.innerContainer)
                    if (t.def == ThingDefOf.Silver) n += t.stackCount;
            return n;
        }

        /// <summary>The group is gone from the map: send survivors home, charge the losses, write it down.</summary>
        public static void Notify_LordRemoved(Lord lord)
        {
            if (lord?.LordJob is LordJob_KinCollection) { Couriers.TakeDeparture(lord,null); return; }
            IncidentContext ctx = ContextOf(lord);
            if (ctx == null) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (!comp.CanAllocate) return;
            // The last pawn's exit removes the lord from inside Pawn.ExitMap: count them before the group is settled.
            for (SeenExit e = exiting; e != null; e = e.outer)
                if (e.ctx == ctx) CountUnheard(e);
            comp.contexts.Remove(ctx);
            if (ctx.kind == ContextKind.Trade && Couriers.TakeDeparture(lord,ctx)) return;
            if (SuppressProvisionalReturn(ctx)) return;
            if (ctx.awaitingRaidShare)
            {
                ctx.removedBeforeShare = Attributing(comp) && CheckLink(ctx, lord);
                return;
            }
            SettleLord(lord, lord.faction, ctx, comp);
        }

        // The game's RemoveLord can run without our postfix reaching it (a patched body the JIT recompiles without the
        // detour), which would leave every group context of that lord alive for ever. The sweep below must not depend on
        // the cause: it settles what the hook missed, once per context.

        /// <summary>Contexts the sweep settled this session; a run with the hook working keeps it at 0 (the test contract).</summary>
        internal static int OrphanSettled;
        private static bool silentHookWarned;

        internal static int SweepOrphanedContexts()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !comp.CanAllocate || LivingWorldMod.PreparingForRemoval) return 0;
            List<IncidentContext> list = comp.contexts;
            int settled = 0, unheard = 0;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                IncidentContext ctx = list[i];
                if (FindLord(ctx.lordId) is Lord live)
                {
                    if (ctx.lordRef == null) RaidMorale.Restore(live, ctx);
                    ctx.lordRef = live; // not saved: linked again after a load, so a group that leaves unheard is still settled with its map and numbers
                    continue;
                }
                if (ctx.lordRef != null) unheard++; // seen on a map this session, so the hook should have told us; a context loaded without its group proves nothing
                try
                {
                    SettleOrphaned(ctx, comp);
                    settled++;
                }
                catch (System.Exception e)
                {
                    LWLog.Error("orphan sweep: " + e);
                }
            }
            HookGuard.AfterSweep(unheard);
            if (settled == 0) return 0;
            OrphanSettled += settled;
            if (!silentHookWarned)
            {
                silentHookWarned = true;
                LWLog.Warning($"the RemoveLord hook stayed silent: {settled} group context(s) had no lord on any map and were settled by the sweep");
            }
            return settled;
        }

        private static void SettleOrphaned(IncidentContext ctx, LivingWorldComponent comp)
        {
            Lord lord = ctx.lordRef;
            if (lord != null && lord.LordJob is LordJob_KinCollection) { Couriers.TakeDeparture(lord, null); return; }
            comp.contexts.Remove(ctx);
            Faction f = lord?.faction ?? comp.FactionById(ctx.factionId);
            if (f == null) return; // the faction is gone too: nothing is left to charge or to send home
            if (ctx.kind == ContextKind.Trade && lord != null && Couriers.TakeDeparture(lord, ctx)) return;
            if (SuppressProvisionalReturn(ctx)) return;
            if (ctx.awaitingRaidShare)
            {
                ctx.removedBeforeShare = Attributing(comp) && CheckLink(ctx, f);
                return;
            }
            SettleLord(lord, f, ctx, comp);
        }

        private static Lord FindLord(int lordId)
        {
            foreach (Map map in Find.Maps)
            {
                LordManager managers = map?.lordManager;
                if (managers == null) continue;
                foreach (Lord lord in managers.lords)
                    if (lord.loadID == lordId) return lord;
            }
            return null;
        }

        private static void SettleLord(Lord lord, Faction f, IncidentContext ctx, LivingWorldComponent comp)
        {
            if (!Attributing(comp) || !CheckLink(ctx, f)) return;
            SettleGroup(lord, f, ctx, comp);
            if (ctx.lw_raidLost > 0f) TellRaidCost(ctx, comp);
        }

        /// <summary>
        /// The last group of a raid that marched from a town is settled: one message says what the raid cost the town, and for how long it is weaker. A raid the
        /// bridge did not send only guesses its town, so nothing is told of it.
        /// </summary>
        private static void TellRaidCost(IncidentContext ctx, LivingWorldComponent comp)
        {
            if (comp.contexts.Find(c => c != ctx && c.kind == ContextKind.Raid && c.partyId == ctx.partyId && c.originId == ctx.originId) is { } standing)
            {
                standing.lw_raidLost += ctx.lw_raidLost;
                return;
            }
            int lost = Mathf.RoundToInt(ctx.lw_raidLost);
            if (lost < 1 || LivingWorldComponent.WorldObjectById(ctx.originId) is not Settlement town
                || town.GetComponent<CompSettlementLife>() is not { Active: true } life) return;
            var returning = new List<(int ticks, float strength)>();
            foreach (WorldParty p in WorldParty.All)
            {
                if (p.Destroyed || p.kind != LWPartyDefOf.LW_Raiders || p.phase != PartyPhase.Returning || p.originId != town.ID || p.contextId < 0) continue;
                returning.Add((p.TicksToArrive(), p.strengthPaid));
            }
            FactionState fs = comp.ExistingStateFor(town.Faction);
            float target = SettlementEconomy.RegrowthTarget(life, fs, comp.AtWar(fs));
            float perDay = SettlementEconomy.GarrisonPerDay(target, LivingWorldMod.Settings.pace);
            int days = SettlementEconomy.DaysWeaker(life.garrison, target, perDay, ctx.lw_raidLost, returning);
            MessageLines.Send((days > 0 ? "LW_RaidCost" : "LW_RaidCost_NoWeaker").Translate(town.Label.Named("ORIGIN"), lost.Named("LOST"), Mathf.RoundToInt(life.garrison).Named("NOW"),
                (days * GenDate.TicksPerDay).ToStringTicksToPeriod(allowSeconds: false, canUseDecimals: false).Named("TIME")).Resolve(), town, MessageTypeDefOf.NeutralEvent);
        }

        private static void SettleGroup(Lord lord, Faction f, IncidentContext ctx, LivingWorldComponent comp)
        {
            if (ctx.campPartyId >= 0)
            {
                if (lord != null) Camps.Notify_AttackEnded(ctx, lord); // a colony caravan's attack on a bandit camp: before the generic raid branch, the survivors are still the camp
                return;
            }
            if (ctx.defendedTownId >= 0)
            {
                if (lord != null) Sieges.Notify_ReliefEnded(ctx, lord); // a colony caravan's attack on a siege camp: the survivors are still the camped band
                return;
            }
            int start = Mathf.Max(lord?.numPawnsEverGained ?? 0, ctx.pawnsExited);
            int fallen = start - ctx.pawnsExited;
            var origin = LivingWorldComponent.WorldObjectById(ctx.originId) as Settlement;
            CompSettlementLife life = origin?.GetComponent<CompSettlementLife>();
            // Without the lord nobody knows how many came or when they left: no losses, no fame and no record of it.
            if (ctx.kind == ContextKind.Raid && start > 0 && lord != null)
            {
                // A raid that did not travel was not paid for at departure: charge the losses now.
                if (ctx.partyId < 0 && life != null && life.initialized)
                {
                    float avg = ctx.points > 0f ? ctx.points / start : 60f;
                    life.garrison = Mathf.Max(0f, life.garrison - fallen * avg);
                }
                if (ctx.raidShareAssigned) ctx.lw_raidLost += Mathf.Max(0f, ctx.strengthPaid - MilitaryAid.ReturnStrength(ctx));
                ChronicleEventDef def = LWChronicleDefOf.LW_RaidEnded;
                TaggedString told = start > 1 ? def.text : (fallen > 0 ? "LW_RaidEnded_OneLost" : "LW_RaidEnded_OneHome").TranslateSimple();
                comp.chronicle.Record(def, told.Formatted(f.Name.Named("FACTION"), (ctx.originName ?? "?").Named("ORIGIN"), (ctx.mapLabel ?? "?").Named("COLONY"),
                    start.Named("COUNT"), fallen.Named("FALLEN")).Resolve(), f, Faction.OfPlayer, origin, silent: true);
            }
            if (ctx.kind == ContextKind.Aid && start > 0 && lord != null) MilitaryAid.Notify_AidEnded(ctx, f, start, fallen, origin);
            if (ctx.kind == ContextKind.Visit && lord != null && life != null && life.initialized && f.HasGoodwill) Fame.Notify_VisitEnded(ctx, life, f.PlayerGoodwill - ctx.goodwillAtStart);
            if (ctx.pawnsExited == 0 || origin == null || !origin.Spawned || origin.Faction != f) return;
            if (ctx.kind == ContextKind.Passing) return; // they go on, not home
            PartyKindDef kind = ctx.kind switch
            {
                // The marching kind is not saved, so a return cannot recover it: survivors of any raid size go home as one neutral kind.
                ContextKind.Raid => LWPartyDefOf.LW_Raiders,
                ContextKind.Aid => LWPartyDefOf.LW_WarBand,
                ContextKind.Trade => LWPartyDefOf.LW_Merchants,
                _ => LWPartyDefOf.LW_Visitors,
            };
            Map map = lord?.Map;
            if (lord != null && (map == null || !map.Tile.Valid)) return;
            // Allies who came to aid bring home the share of what their town paid, not the points they were made with.
            float power = ctx.kind == ContextKind.Aid ? MilitaryAid.ReturnStrength(ctx) : ctx.exitedPower;
            if (ctx.kind == ContextKind.Aid && power <= 0f) return;
            float credit = power;
            if (ctx.kind == ContextKind.Raid)
            {
                credit = ctx.raidShareAssigned ? MilitaryAid.ReturnStrength(ctx) : 0f;
                if (ctx.partyId >= 0 && !ctx.raidShareAssigned && Scope?.raidLords == null)
                    LWLog.Warning("LW_Audit_Unassigned".Translate().Resolve());
            }
            if (map == null || !PartyBudget.CanMake(kind) || !PartiesAllowed(f) || (ctx.kind == ContextKind.Raid && !LivingWorldMod.Settings.raidsAsWarBands))
            {
                // No room on the map for another party, or nobody knows where they left from: they are home at once.
                PartyWorker worker = kind?.Worker ?? (ctx.kind switch
                {
                    ContextKind.Raid or ContextKind.Aid => new PartyWorker_WarBand(),
                    ContextKind.Trade => new PartyWorker_Merchants(),
                    _ => null,
                });
                worker?.ArrivedHomeInstant(origin, credit, Mathf.Max(0f, ctx.exitedSilver - ctx.silverAtStart));
                if (ctx.lw_food > 0f && life is { initialized: true }) life.stock[LWDefOf.LW_Food.index] += ctx.lw_food;
                return;
            }
            WorldParty p = WorldParty.Launch(kind, f, origin, null, map.Tile);
            p.Tile = map.Tile;
            p.strength = power;
            p.cargo[LWDefOf.LW_Food.index] += ctx.lw_food;
            // Food for a hungry town goes straight home: a stop would sell it on the way.
            if (!ctx.mayStop || ctx.questGroup || ctx.lw_food > 0f) p.lw_stopsLeft = 0;
            if ((ctx.kind == ContextKind.Trade || ctx.kind == ContextKind.Visit) && ctx.campPartyId < 0 && ctx.defendedTownId < 0
                && NextStop.OwnCause(p) && Rand.Chance(NextStop.Chance) && NextStop.TryGo(p, life))
                p.phase = PartyPhase.Outbound;
            else p.phase = PartyPhase.Returning;
            if (ctx.kind == ContextKind.Raid)
            {
                p.contextId = ctx.id;
                p.strengthPaid = credit;
            }
            // Only what they earned here counts as profit, not the purse they arrived with.
            p.silver = Mathf.Max(0f, ctx.exitedSilver - ctx.silverAtStart);
            StatReturns++;
            ObserveVisitReturn?.Invoke(ctx, p);
            if (Testing.AutoTest.Active) LWLog.Message($"[bridge] {p.Label} heads home: {ctx.pawnsExited} pawns, power {power:F0}, silver {ctx.exitedSilver:F0}");
        }
    }

    [HarmonyPatch(typeof(LordMaker), nameof(LordMaker.MakeNewLord))]
    public static class Patch_LordMaker_MakeNewLord
    {
        public static void Postfix(Lord __result, Map map, IEnumerable<Pawn> startingPawns)
        {
            HookGuard.LordMade();
            try
            {
                Bridge.Notify_LordMade(__result, map, startingPawns);
            }
            catch (System.Exception e)
            {
                LWLog.Error("lord context: " + e);
            }
        }
    }

    /// <summary>Counts pawns leaving the map while their lord still exists (it may remove itself right after), and keeps the town of those who go down.</summary>
    [HarmonyPatch(typeof(Lord), nameof(Lord.Notify_PawnLost))]
    public static class Patch_Lord_Notify_PawnLost
    {
        public static void Prefix(Lord __instance, Pawn pawn, PawnLostCondition cond)
        {
            Bridge.HearExit(pawn);
            if (pawn == null || cond is not (PawnLostCondition.ExitedMap or PawnLostCondition.Incapped or PawnLostCondition.InMentalState)) return;
            try
            {
                if (cond == PawnLostCondition.ExitedMap) Bridge.Notify_PawnExited(pawn, __instance);
                else Prisoners.Notify_LeftBehind(pawn, __instance);
            }
            catch (System.Exception e)
            {
                LWLog.Error("pawn lost to their group: " + e);
            }
        }
    }

    /// <summary>The second witness of the count above (<see cref="Bridge.SeeExit"/>). Last, because a courier can be taken off their group by an earlier prefix.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap))]
    internal static class Patch_Pawn_ExitMap_Witness
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Pawn __instance, bool allowedToJoinOrCreateCaravan, bool __runOriginal, out Bridge.SeenExit __state)
        {
            __state = null;
            if (!__runOriginal) return;
            try
            {
                __state = Bridge.SeeExit(__instance, allowedToJoinOrCreateCaravan);
            }
            catch (System.Exception e)
            {
                LWLog.Error("exit witness: " + e);
            }
        }

        private static void Finalizer(Bridge.SeenExit __state, System.Exception __exception)
        {
            if (__state == null) return;
            try
            {
                Bridge.EndExit(__state, completed: __exception == null);
            }
            catch (System.Exception e)
            {
                LWLog.Error("exit witness: " + e);
            }
        }
    }

    [HarmonyPatch(typeof(LordManager), nameof(LordManager.RemoveLord))]
    public static class Patch_LordManager_RemoveLord
    {
        public static void Postfix(Lord oldLord)
        {
            if (Testing.SilentLordHook.Enabled) return; // test-only: simulate the hook staying silent
            HookGuard.LordRemoved();
            try
            {
                Bridge.Notify_LordRemoved(oldLord);
            }
            catch (System.Exception e)
            {
                LWLog.Error("lord removed: " + e);
            }
        }
    }
    internal enum InviteLaunchPhase : byte { Checking, Armed, Entered, Staged, Committed }

    internal sealed class InviteLaunch
    {
        internal readonly Game game = Current.Game;
        internal readonly LivingWorldComponent comp = LivingWorldComponent.Instance;
        internal readonly Invitation booking;
        internal readonly IncidentDef def;
        internal readonly IncidentWorker worker;
        internal readonly InviteWorker workerType;
        internal readonly IncidentParms parms;
        internal readonly CompSettlementLife town;
        internal readonly Settlement source;
        internal readonly Map ordinaryHome, home;
        internal readonly MapParent ordinaryParent, homeParent;
        internal readonly Faction faction;
        internal readonly int childId, parentId, gapBefore;
        internal readonly int? traderStamp;
        internal readonly IntVec3 spawnCenter;
        internal InviteLaunchPhase phase;
        internal InviteLaunch previous;
        internal WorldParty stage;
        internal bool started, wrapperTaken, workerTicket, storytellerAttempted, comingAttempted;

        internal InviteLaunch(Invitation booking, IncidentDef def, IncidentWorker worker, IncidentParms parms,
            CompSettlementLife town, Map ordinaryHome, Map home, Pawn parent, int gapBefore, int? traderStamp)
        {
            this.booking = booking;
            this.def = def;
            this.worker = worker;
            workerType = Invitations.WorkerOf(def, worker);
            this.parms = parms;
            this.town = town;
            source = town.Settlement;
            faction = source.Faction;
            this.ordinaryHome = ordinaryHome;
            this.home = home;
            ordinaryParent = ordinaryHome.Parent;
            homeParent = home.Parent;
            childId = booking.childId;
            parentId = parent.thingIDNumber;
            this.gapBefore = gapBefore;
            this.traderStamp = traderStamp;
            spawnCenter = parms.spawnCenter;
        }
    }

    public static partial class Bridge
    {
        private sealed class PreferredVisitFrame
        {
            internal IncidentDef def;
            internal IncidentParms parms;
            internal Faction faction;
            internal int townId;
            internal bool rejected;
            internal Map target;
        }

        private sealed class ExecuteWrapper
        {
            internal ExecuteWrapper previous;
            internal InviteLaunch launch;
        }

        [ThreadStatic] private static PreferredVisitFrame preferredFrame;
        private static volatile InviteLaunch inviteLaunch;
        [ThreadStatic] private static InviteLaunch fireCheck;
        [ThreadStatic] private static ExecuteWrapper executeWrapper;
        private static bool fireCacheVerified, workerCallVerified, coreMakerVerified;

        internal static bool InviteDispatchReady => fireCacheVerified && workerCallVerified;
        internal static bool CoreInviteReady => coreMakerVerified;

        internal static void ResetInvitationStatics()
        {
            inviteLaunch = null;
            fireCheck = null;
            executeWrapper = null;
            preferredFrame = null;
            visitExecution = null;
            finishingVisit = null;
            deferredWorker = null;
            ObserveVisitReturn = null;
            deferredInviteSaves.Clear();
        }

        internal static T WithPreferred<T>(Dictionary<int, int> fallbacks, IncidentDef def, IncidentParms parms, Faction faction, int townId, Func<T> body)
        {
            PreferredVisitFrame previous = preferredFrame;
            bool had = fallbacks.Remove(faction.loadID, out int old);
            preferredFrame = new PreferredVisitFrame { def = def, parms = parms, faction = faction, townId = townId, target = parms?.target as Map };
            try { return body(); }
            finally
            {
                preferredFrame = previous;
                if (had) fallbacks[faction.loadID] = old;
                else fallbacks.Remove(faction.loadID);
            }
        }

        internal static InviteLaunch NewInviteLaunch(Invitation booking, IncidentDef def, IncidentWorker worker, IncidentParms parms,
            CompSettlementLife from, Map ordinaryHome, Map childHome, int gapBefore, int? traderStamp)
        {
            if (!UnityData.IsInMainThread || booking == null || booking != Invitations.Current || booking.state != InviteState.Pending
                || parms == null || worker == null || from == null || parms.target != childHome || parms.faction != from.Settlement.Faction
                || parms.forced || parms.quest != null || !parms.questTag.NullOrEmpty() || !Invitations.GoodHome(ordinaryHome) || !Invitations.GoodHome(childHome)
                || !PartyBudget.CanMake(LWPartyDefOf.LW_Visitors) || !Invitations.CanBindWorker(def, worker, childHome, parms.faction)) return null;
            Figure figure = Invitations.LiveFigure(booking.figureId);
            return figure?.pawn == null ? null : new InviteLaunch(booking, def, worker, parms, from, ordinaryHome, childHome, figure.pawn, gapBefore, traderStamp);
        }

        internal static InviteSend ExecuteInvitation(InviteLaunch request, Action<InviteLaunch> announce)
        {
            if (!UnityData.IsInMainThread || request == null || request.started || request.game != Current.Game || request.booking != Invitations.Current
                || !InviteDispatchReady || request.phase != InviteLaunchPhase.Checking
                || (request.workerType == InviteWorker.Hospitality && !HospitalityCompat.InvitationAdapterReady)) return InviteSend.Declined;
            request.started = true;
            request.previous = inviteLaunch;
            inviteLaunch = request;
            try
            {
                return WithPreferred(PreferredVisitSource, request.def, request.parms, request.faction, -1, () =>
                {
                    bool unbound = false;
                    Exception error = null;
                    try
                    {
                        InviteLaunch old = fireCheck;
                        fireCheck = request;
                        bool allowed;
                        try { allowed = request.worker.CanFireNow(request.parms); }
                        finally { fireCheck = old; }
                        if (allowed && (request.workerType != InviteWorker.Hospitality || HospitalityCompat.InvitationAdapterReady))
                        {
                            request.phase = InviteLaunchPhase.Armed;
                            unbound = request.worker.TryExecute(request.parms) && request.phase != InviteLaunchPhase.Committed;
                        }
                    }
                    catch (Exception e) { error = e; }
                    finally
                    {
                        if (request.phase != InviteLaunchPhase.Committed)
                        {
                            try { RollbackStaged(request); }
                            catch (Exception e) { error ??= e; }
                        }
                    }
                    if (request.phase == InviteLaunchPhase.Committed)
                    {
                        if (error != null) LWLog.Error("committed invitation worker: " + error);
                        if (announce != null) Invitations.Present(() => announce(request));
                        return InviteSend.Committed;
                    }
                    if (!unbound && error == null) return InviteSend.Declined;
                    Invitations.StatUnbound++;
                    LWLog.Warning($"invitation departure did not bind: {error?.ToString() ?? "the worker returned true without a party"}");
                    return InviteSend.Unbound;
                });
            }
            finally
            {
                inviteLaunch = request.previous;
                request.previous = null;
                FlushInviteSaves();
            }
        }

        internal static bool IsDispatchingParty(WorldParty party)
        {
            if (party == null) return false;
            for (InviteLaunch launch = inviteLaunch; launch != null; launch = launch.previous)
                if (launch.stage == party && launch.game == Current.Game) return true;
            return false;
        }

        internal static bool IsStagedInvitation(WorldParty party)
        {
            if (!IsDispatchingParty(party)) return false;
            for (InviteLaunch launch = inviteLaunch; launch != null; launch = launch.previous)
                if (launch.stage == party) return launch.phase != InviteLaunchPhase.Committed;
            return false;
        }

        internal static bool TryDispatchInvitation(IncidentWorker worker, IncidentParms parms, out bool ran)
        {
            ran = false;
            InviteLaunch request = inviteLaunch;
            while (request != null && (!ReferenceEquals(request.parms, parms) || !ReferenceEquals(request.worker, worker))) request = request.previous;
            if (request == null) return false;
            if (!UnityData.IsInMainThread) return true;
            if (request != inviteLaunch || request.phase != InviteLaunchPhase.Armed || !request.workerTicket || executeWrapper?.launch != request)
                return true;
            request.workerTicket = false;
            request.phase = InviteLaunchPhase.Entered;
            if (!CheckLaunch(request, null)) return true;
            WorldParty stage = WorldParty.Launch(LWPartyDefOf.LW_Visitors, request.faction, request.source, request.homeParent, null, party =>
            {
                request.stage = party;
                party.lw_stopsLeft = 0;
                request.phase = InviteLaunchPhase.Staged;
                party.deferredDef = request.def;
                party.deferredParms = parms;
                party.strength = parms.points > 0f ? parms.points : 80f;
                parms.spawnCenter = IntVec3.Invalid;
            });
            if (stage.Spawned && stage.phase == PartyPhase.Outbound)
                stage.LimitTravelTime(Mathf.RoundToInt(LivingWorldMod.Settings.merchantMaxHours * GenDate.TicksPerHour));
            ran = TryBindInvitation(request, stage);
            return true;
        }

        private static bool CheckLaunch(InviteLaunch r, WorldParty stage)
        {
            if (!LaunchIdentity(r, stage)) return false;
            PlanetTile from = r.source.Tile, home = r.home.Tile, ordinary = r.ordinaryHome.Tile;
            int now = Invitations.Now;
            if ((long)now - r.gapBefore < Neighbours.MinGapTicks || !InviteSpacing(r.home, r, now) || !InviteSpacing(r.ordinaryHome, r, now)
                || !InviteConditions(r.home) || !InviteConditions(r.ordinaryHome)
                || (r.worker is IncidentWorker_PawnsArrive worker
                    && (!worker.FactionCanBeGroupSource(r.faction, r.parms)
                        || (r.home != r.ordinaryHome && !worker.FactionCanBeGroupSource(r.faction,
                            new IncidentParms { target = r.ordinaryHome, faction = r.faction }))))
                || !Invitations.ProbeLaunchPeople(r, out Pawn parent, out Pawn child)
                || Invitations.CheckWalking(r.town, r.ordinaryHome, null, stage, checkWorker: false) != InviteBlock.None
                || (r.home != r.ordinaryHome && Invitations.CheckWalking(r.town, r.home, null, stage, checkWorker: false) != InviteBlock.None)
                || !Invitations.CanBindWorker(r.def, r.worker, r.home, r.faction))
                return false;
            return LaunchIdentity(r, stage) && Invitations.TryTile(r.source.Tile, out _) && from == r.source.Tile
                && home == r.home.Tile && ordinary == r.ordinaryHome.Tile
                && !r.faction.defeated && !r.faction.HostileTo(Faction.OfPlayer) && r.faction.PlayerGoodwill >= 0
                && InviteConditions(r.home) && InviteConditions(r.ordinaryHome)
                && InviteSpacing(r.home, r, Invitations.Now) && InviteSpacing(r.ordinaryHome, r, Invitations.Now)
                && Invitations.FinalLaunchPeople(r, parent, child);
        }

        private static bool InviteConditions(Map map) => !map.GameConditionManager.ActiveConditions
            .Any(c => c.def.preventIncidents || c.def.preventNeutralVisitors);

        private static bool InviteSpacing(Map map, InviteLaunch r, int now) => Invitations.GoodHome(map)
            && !Neighbours.RecentVanilla(map, IncidentDefOf.VisitorGroup, now)
            && (!Neighbours.RecentVanilla(map, IncidentDefOf.TraderCaravanArrival, now)
                || (map == r.ordinaryHome && r.traderStamp.HasValue && map.StoryState.lastFireTicks[IncidentDefOf.TraderCaravanArrival] == r.traderStamp.Value));

        private static bool LaunchIdentity(InviteLaunch r, WorldParty stage)
        {
            if (r == null || !PartyBudget.CanMake(LWPartyDefOf.LW_Visitors) || r != inviteLaunch || !Invitations.Active || !Invitations.Ready || Current.Game != r.game
                || LivingWorldComponent.Instance != r.comp || r.booking != Invitations.Current || r.booking.state != InviteState.Pending
                || Invitations.Now >= r.booking.expiresTick || r.comp.lastNeighbourVisitTick != (r.traderStamp ?? r.gapBefore)
                || r.parms.target != r.home || r.parms.faction != r.faction || r.parms.forced || r.parms.quest != null || !r.parms.questTag.NullOrEmpty()
                || Invitations.WorkerOf(r.def, r.worker) != r.workerType || r.workerType == InviteWorker.None
                || !Invitations.GoodHome(r.home) || !Invitations.GoodHome(r.ordinaryHome) || r.home.Parent != r.homeParent
                || r.ordinaryHome.Parent != r.ordinaryParent || Sickness.Shut(r.town) || !r.town.Active || r.source != r.town.Settlement
                || r.source.Faction != r.faction || Invitations.LiveTown(r.booking.townId) != r.town) return false;
            if (stage == null) return PartyBudget.RoomForPlayer;
            return stage == r.stage && stage.Spawned && !stage.Destroyed && Find.WorldObjects.Contains(stage)
                && WorldParty.All.Count <= PartyBudget.PlayerCap(LivingWorldMod.Settings.maxParties) && WorldParty.All.Count(p => p == stage) == 1
                && stage.kind == LWPartyDefOf.LW_Visitors && stage.originId == r.source.ID && stage.Faction == r.faction
                && ReferenceEquals(stage.deferredParms, r.parms) && stage.deferredDef == r.def && stage.HasOutboundPathTo(r.homeParent)
                && Invitations.TrySurfaceTile(r.source.Tile, out _) && stage.Tile == r.source.Tile;
        }

        internal static bool TryBindInvitation(InviteLaunch request, WorldParty party) =>
            party != null && request?.phase == InviteLaunchPhase.Staged && CheckLaunch(request, party) && Invitations.CommitDeparture(request, party);

        internal static void RollbackStaged(InviteLaunch request)
        {
            WorldParty stage = request?.stage;
            if (stage == null || request.phase == InviteLaunchPhase.Committed) return;
            try
            {
                if (Find.WorldObjects.Contains(stage)) Find.WorldObjects.Remove(stage);
            }
            catch
            {
                if (Find.WorldObjects.Contains(stage)) Find.WorldObjects.Remove(stage);
                throw;
            }
            finally
            {
                try
                {
                    if (!Find.WorldObjects.Contains(stage) && !stage.RemovalCleaned) stage.CleanupRemoval();
                }
                finally
                {
                    if (stage.deferredParms == request.parms) stage.deferredParms = null;
                    if (stage.deferredDef == request.def) stage.deferredDef = null;
                    if (request.parms.spawnCenter == IntVec3.Invalid) request.parms.spawnCenter = request.spawnCenter;
                }
            }
            if (Find.WorldObjects.Contains(stage) || WorldParty.All.Contains(stage))
                throw new InvalidOperationException("staged visitor party remained registered after rollback");
        }

        private static bool IsFirstPrefix(MethodBase target, MethodInfo prefix)
        {
            var patches = Harmony.GetPatchInfo(target);
            return patches != null && PatchProcessor.GetSortedPatchMethods(target, patches.Prefixes.ToArray()).FirstOrDefault() == prefix;
        }

        [HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
        private static class InviteWorkerCall
        {
            [HarmonyPriority(Priority.First + 1)]
            private static void Prefix(IncidentWorker __instance, IncidentParms parms, MethodBase __originalMethod, out ExecuteWrapper __state)
            {
                __state = null;
                if (!UnityData.IsInMainThread || inviteLaunch == null) return;
                var frame = new ExecuteWrapper { previous = executeWrapper };
                if (inviteLaunch.phase == InviteLaunchPhase.Armed && !inviteLaunch.wrapperTaken
                    && inviteLaunch.worker == __instance && ReferenceEquals(inviteLaunch.parms, parms)
                    && IsFirstPrefix(__originalMethod, AccessTools.DeclaredMethod(typeof(InviteWorkerCall), nameof(Prefix))))
                {
                    inviteLaunch.wrapperTaken = true;
                    frame.launch = inviteLaunch;
                }
                executeWrapper = __state = frame;
            }

            private static Exception Finalizer(ExecuteWrapper __state, Exception __exception)
            {
                if (__state != null && executeWrapper == __state)
                {
                    if (__state.launch != null) __state.launch.workerTicket = false;
                    executeWrapper = __state.previous;
                }
                return __exception;
            }

            private static void OpenTicket()
            {
                if (executeWrapper?.launch is not InviteLaunch launch || launch != inviteLaunch || launch.phase != InviteLaunchPhase.Armed)
                    return;
                MethodInfo entry = AccessTools.DeclaredMethod(launch.worker.GetType(), "TryExecuteWorker", new[] { typeof(IncidentParms) });
                MethodInfo gate = launch.workerType == InviteWorker.Core ? Patch_CoreInvitationWorker.Gate
                    : AccessTools.DeclaredMethod(typeof(HospitalityCompat), nameof(HospitalityCompat.Prefix_TryExecuteWorker));
                // An earlier foreign prefix could recurse before the claimed entry has begun.
                launch.workerTicket = entry != null && IsFirstPrefix(entry, gate);
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var body = instructions.ToList();
                MethodInfo worker = AccessTools.DeclaredMethod(typeof(IncidentWorker), "TryExecuteWorker", new[] { typeof(IncidentParms) });
                var sites = body.Where(i => i.opcode == OpCodes.Callvirt && Equals(i.operand, worker)).ToArray();
                workerCallVerified = sites.Length == 1 && sites[0].blocks.Count == 0;
                if (!workerCallVerified) return body;
                CodeInstruction site = sites[0];
                var open = new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(InviteWorkerCall), nameof(OpenTicket)));
                open.labels.AddRange(site.labels);
                site.labels.Clear();
                body.Insert(body.IndexOf(site), open);
                return body;
            }
        }

        [HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.CanFireNow))]
        private static class InviteFireCache
        {
            private static bool IsSpecial(IncidentWorker worker) => fireCheck?.worker == worker && fireCheck.game == Current.Game;

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
            {
                var body = instructions.ToList();
                FieldInfo tick = AccessTools.DeclaredField(typeof(IncidentWorker), "lastCheckCanRunTick");
                FieldInfo result = AccessTools.DeclaredField(typeof(IncidentWorker), "lastCanRunResult");
                fireCacheVerified = tick?.FieldType == typeof(int) && result?.FieldType == typeof(bool)
                    && Count(body, tick, OpCodes.Ldfld) == 1 && Count(body, tick, OpCodes.Stfld) == 1
                    && Count(body, result, OpCodes.Ldfld) == 2 && Count(body, result, OpCodes.Stfld) == 2
                    && body.Where(i => Equals(i.operand, tick) || Equals(i.operand, result))
                        .All(i => i.blocks.Count == 0 && (i.opcode == OpCodes.Ldfld || i.opcode == OpCodes.Stfld));
                if (!fireCacheVerified) return body;
                LocalBuilder special = generator.DeclareLocal(typeof(bool));
                LocalBuilder localTick = generator.DeclareLocal(typeof(int));
                LocalBuilder localResult = generator.DeclareLocal(typeof(bool));
                var edited = new List<CodeInstruction>
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(InviteFireCache), nameof(IsSpecial))),
                    new CodeInstruction(OpCodes.Stloc, special),
                    new CodeInstruction(OpCodes.Ldc_I4_M1),
                    new CodeInstruction(OpCodes.Stloc, localTick),
                };
                foreach (CodeInstruction instruction in body)
                {
                    LocalBuilder local = Equals(instruction.operand, tick) ? localTick : Equals(instruction.operand, result) ? localResult : null;
                    if (local == null) { edited.Add(instruction); continue; }
                    bool write = instruction.opcode == OpCodes.Stfld;
                    Label native = generator.DefineLabel(), done = generator.DefineLabel();
                    var useLocal = new CodeInstruction(OpCodes.Ldloc, special);
                    useLocal.labels.AddRange(instruction.labels);
                    instruction.labels.Clear();
                    instruction.labels.Add(native);
                    edited.Add(useLocal);
                    edited.Add(new CodeInstruction(OpCodes.Brfalse, native));
                    if (write) edited.Add(new CodeInstruction(OpCodes.Stloc, local));
                    edited.Add(new CodeInstruction(OpCodes.Pop));
                    if (!write) edited.Add(new CodeInstruction(OpCodes.Ldloc, local));
                    edited.Add(new CodeInstruction(OpCodes.Br, done));
                    edited.Add(instruction);
                    var end = new CodeInstruction(OpCodes.Nop);
                    end.labels.Add(done);
                    edited.Add(end);
                }
                return edited;
            }

            private static int Count(List<CodeInstruction> body, FieldInfo field, OpCode opcode) =>
                body.Count(i => i.opcode == opcode && Equals(i.operand, field));
        }
    }
    internal enum GuestArrivalOutcome : byte { Waiting, LiveGroup, NativeHandledNoGroup, NeedsTurnback, Stale }

    internal sealed class VisitExecution
    {
        internal readonly Game game = Current.Game;
        internal readonly LivingWorldComponent comp = LivingWorldComponent.Instance;
        internal readonly WorldParty party;
        internal readonly IncidentDef def;
        internal readonly IncidentWorker worker;
        internal readonly InviteWorker workerType;
        internal readonly IncidentParms parms;
        internal readonly Map map;
        internal readonly Invitation booking;
        internal readonly IncidentContext template;
        internal readonly HashSet<Lord> seen = new HashSet<Lord>();
        internal VisitExecution previous, previousFinish;
        internal LordJob job;
        internal Lord lord, makerResult;
        internal List<Pawn> roster, neutralStore;
        internal Pawn[] originalPawns, neutralPrefix;
        internal HashSet<Pawn> preSpawnPawns, freshGuests;
        internal Action<int, Pawn, string> observeReplacement;
        internal string transferRefusal;
        internal Dictionary<Pawn, int> initialSilverByPawn;
        internal IncidentContext context;
        internal InviteTransfer transfer;
        internal Pawn reunionParent;
        internal Pawn reunionChild;
        internal Settlement reunionTown;
        internal InviteEnd? failureEnd;
        internal InviteFailure failureReason;
        internal bool makerOpen, ambiguous, transferTaken, letterTaken, committed, counted, payoffTaken, finishTaken, nativeScheduling, explicitRefusal;
        internal GuestDecisionToken decision;
        internal readonly GuestSpawnLedger guest = new GuestSpawnLedger();

        internal VisitExecution(WorldParty party, IncidentWorker worker, Invitation booking)
        {
            this.party = party;
            def = party.deferredDef;
            this.worker = worker;
            workerType = booking.worker;
            parms = party.deferredParms;
            map = (Map)parms.target;
            this.booking = booking;
            template = new IncidentContext
            {
                kind = ContextKind.Visit, originId = party.originId, originName = party.originName, factionId = party.Faction.loadID,
                sickDue = PlagueTravel.Marked(party) ? 0 : -1,
                partyId = party.ID, strengthPaid = party.strengthPaid, points = parms.points, createdTicks = Invitations.Now,
                mapLabel = map.Parent.Label, lw_figureId = party.lw_figureId,
            };
        }

        internal bool LiveOwner() => game == Current.Game && comp == LivingWorldComponent.Instance && party.Spawned && !party.Destroyed
            && WorldParty.All.Contains(party) && party.phase == PartyPhase.Outbound && party.kind == LWPartyDefOf.LW_Visitors
            && party.deferredDef == def && Invitations.GoodHome(map) && party.destinationId == map.Parent.ID
            && Invitations.ValidPartyTiles(party) && party.destinationTile == map.Tile && party.Tile == map.Tile && parms.target == map && parms.faction == party.Faction;

        internal bool LiveGroup() => lord != null && lord.Map == map && map.lordManager.lords.Contains(lord)
            && lord.ownedPawns.Any(p => p is { Spawned: true } && p.Map == map && p.lord == lord)
            && (originalPawns?.Any(p => p is { Spawned: true } && p.Map == map && p.lord == lord) == true
                || transfer?.parent is { Spawned: true } parent && parent.Map == map && parent.lord == lord);
    }

    public static partial class Bridge
    {
        [ThreadStatic] private static VisitExecution visitExecution, finishingVisit;
        [ThreadStatic] internal static WorldParty ArrivingParty;
        private static readonly List<(Game game, string name)> deferredInviteSaves = new List<(Game, string)>();

        private static Invitation BookingForVisit(WorldParty party, IncidentWorker worker)
        {
            if (!UnityData.IsInMainThread || party?.deferredDef == null || party.deferredParms?.target is not Map map
                || !Invitations.GoodHome(map) || !Invitations.ValidPartyTiles(party) || party.Tile != map.Tile) return null;
            if (Invitations.Current is not { state: InviteState.Dispatched } inv || inv.partyId != party.ID || !Invitations.EnsureReady()
                || !Invitations.Active || inv.expectedWorker != worker || Invitations.WorkerOf(party.deferredDef, worker) != inv.worker
                || inv != Invitations.Current) return null;
            return inv;
        }

        internal static bool IsExecutingVisit(WorldParty party)
        {
            if (party == null) return false;
            for (VisitExecution visit = visitExecution; visit != null; visit = visit.previous)
                if (visit.party == party && visit.game == Current.Game) return true;
            for (VisitExecution visit = finishingVisit; visit != null; visit = visit.previousFinish)
                if (visit.party == party && visit.game == Current.Game) return true;
            return false;
        }

        internal static VisitExecution ExactVisit(IncidentWorker worker, IncidentParms parms)
        {
            if (!UnityData.IsInMainThread || worker == null || parms == null) return null;
            VisitExecution visit = visitExecution;
            return visit != null && visit.game == Current.Game && visit.worker == worker && ReferenceEquals(visit.parms, parms)
                ? visit : null;
        }

        internal static VisitExecution CurrentVisit => UnityData.IsInMainThread ? visitExecution : null;

        private static bool ExecuteVisit(WorldParty party, IncidentWorker worker, Invitation booking)
        {
            var visit = new VisitExecution(party, worker, booking);
            return WithVisit(visit, () =>
            {
                bool ran = false;
                Exception error = null;
                try
                {
                    visit.parms.spawnCenter = IntVec3.Invalid;
                    if (visit.workerType == InviteWorker.Core)
                        ran = ((IncidentWorker_VisitorGroup_LW)visit.worker).ExecuteNow(visit.parms);
                    else if (HospitalityCompat.InvitationAdapterReady) ran = ExecuteWorkerDirect(visit.worker, visit.parms);
                }
                catch (Exception e) { error = e; }
                if (visit.workerType == InviteWorker.Core)
                    CaptureSurvivingRoster(visit, lord => lord.LordJob is LordJob_VisitColony);
                GuestArrivalOutcome outcome = visit.workerType == InviteWorker.Hospitality
                    ? HospitalityCompat.FinishGuestSpawn(visit, ran, error)
                    : visit.committed || visit.LiveGroup() || (ran && visit.lord == null)
                        ? GuestArrivalOutcome.LiveGroup : GuestArrivalOutcome.NeedsTurnback;
                if (error != null) LWLog.Error("invited visitor execution: " + error);
                return FinishVisit(visit, outcome, asynchronous: false);
            });
        }

        internal static T WithVisit<T>(VisitExecution visit, Func<T> body)
        {
            if (!UnityData.IsInMainThread || visit == null || visit.game != Current.Game || body == null || IsExecutingVisit(visit.party)) return default;
            IncidentContext oldScope = Scope;
            visit.previous = visitExecution;
            visitExecution = visit;
            Scope = visit.template;
            try
            {
                if (visit.party.deferredParms != visit.parms) return default;
                visit.party.deferredParms = null;
                return body();
            }
            finally
            {
                try
                {
                    if (visit.transfer?.committed == true) Invitations.Present(() => Figures.ReconcileCommittedTransfer(visit.transfer));
                    else if (visit.transfer != null) Invitations.Present(() => Figures.RollbackInvited(visit.transfer));
                }
                finally
                {
                    Scope = oldScope;
                    visitExecution = visit.previous;
                    visit.previous = null;
                    FlushInviteSaves();
                }
            }
        }

        internal static bool FinishVisit(VisitExecution visit, GuestArrivalOutcome outcome, bool asynchronous)
        {
            if (visit == null || visit != visitExecution || visit.finishTaken || !visit.LiveOwner()) return false;
            if (outcome == GuestArrivalOutcome.LiveGroup)
            {
                CountInviteVisit(visit, nativeSucceeded: true);
                // A thank-you publishes its speaker as a message target. Wait until the invitation has had its pick.
                if (visit.workerType == InviteWorker.Core && visit.context is { } ctx && Attributing(visit.comp) && Linked(ctx, visit.lord.faction))
                    Invitations.Present(() => VisitorStories.Thank(visit.comp, ctx));
                if (!visit.committed)
                {
                    bool supported = Invitations.WorkerOf(visit.def, visit.worker) == visit.workerType;
                    Invitations.FinishArrival(visit, supported ? visit.failureEnd ?? InviteEnd.Failed : InviteEnd.Unsupported,
                        supported && visit.failureEnd.HasValue ? visit.failureReason : InviteFailure.Group);
                }
            }
            else if (outcome is GuestArrivalOutcome.NativeHandledNoGroup or GuestArrivalOutcome.NeedsTurnback)
                Invitations.FinishArrival(visit, visit.failureEnd is InviteEnd.Off or InviteEnd.Unsupported or InviteEnd.TownLost
                    ? visit.failureEnd.Value : InviteEnd.DidNotCome);
            bool disband = PartyWorker_Visitors.CompleteVisit(visit, outcome);
            if (!disband) return false;
            if (asynchronous)
            {
                visit.party.Disband();
                return true;
            }
            if (ArrivingParty == visit.party)
            {
                visit.previousFinish = finishingVisit;
                finishingVisit = visit;
            }
            return true;
        }

        internal static void ReleaseVisitFinish(WorldParty party)
        {
            if (finishingVisit?.party != party) return;
            finishingVisit = finishingVisit.previousFinish;
            FlushInviteSaves();
        }

        internal static void CaptureCoreJob(IncidentWorker worker, IncidentParms parms, LordJob job, List<Pawn> pawns)
        {
            VisitExecution visit = ExactVisit(worker, parms);
            if (visit == null || visit.workerType != InviteWorker.Core) return;
            if (visit.job != null || job == null || pawns == null)
            {
                visit.ambiguous = true;
                return;
            }
            visit.job = job;
            visit.roster = pawns;
            visit.originalPawns = pawns.ToArray();
        }

        internal static void CaptureBeforeVisitSpawn(VisitExecution visit)
        {
            visit.preSpawnPawns = new HashSet<Pawn>(PawnsFinder.All_AliveOrDead);
            visit.neutralStore = visit.parms.storeGeneratedNeutralPawns;
            visit.neutralPrefix = visit.neutralStore?.ToArray();
        }

        private static void CaptureCoreBeforeSpawn(IncidentWorker_VisitorGroup worker, IncidentParms parms)
        {
            VisitExecution visit = ExactVisit(worker, parms);
            if (visit != null && visit.workerType == InviteWorker.Core) CaptureBeforeVisitSpawn(visit);
        }

        private static Lord MakeCoreVisitorLord(Faction faction, LordJob job, Map map, IEnumerable<Pawn> pawns) =>
            MakeInviteLord(visitExecution, faction, job, map, pawns, InviteWorker.Core);

        internal static Lord MakeInviteLord(VisitExecution visit, Faction faction, LordJob job, Map map, IEnumerable<Pawn> pawns, InviteWorker kind)
        {
            if (visit == null || visit != visitExecution || visit.workerType != kind || visit.job != job || visit.roster != pawns
                || map != visit.map || faction != visit.party.Faction || visit.makerOpen || visit.lord != null)
                return LordMaker.MakeNewLord(faction, job, map, pawns);
            visit.makerOpen = true;
            try
            {
                Lord lord = LordMaker.MakeNewLord(faction, job, map, pawns);
                if (lord == null || !map.lordManager.lords.Contains(lord) || lord.LordJob != job || lord.Map != map || lord.faction != faction)
                {
                    visit.ambiguous = true;
                    return lord;
                }
                if (visit.makerResult != lord || !visit.roster.All(p => p?.lord == lord)) visit.ambiguous = true;
                CaptureVisitRoster(visit, lord);
                return lord;
            }
            finally { visit.makerOpen = false; }
        }

        private static bool ShouldAttributeOrdinaryLord(Lord lord, Map map, IEnumerable<Pawn> startingPawns)
        {
            VisitExecution visit = visitExecution;
            if (visit == null || visit.game != Current.Game || visit.map != map) return true;
            if (!visit.seen.Add(lord)) return false;
            if (Scope != null && Scope != visit.template && (visit.roster == null || !lord.ownedPawns.Any(visit.roster.Contains)))
                return true;
            if (visit.roster != null && startingPawns != null && !ReferenceEquals(startingPawns, visit.roster)
                && !startingPawns.Any(visit.roster.Contains) && !lord.ownedPawns.Any(visit.roster.Contains)) return true;
            if (!visit.makerOpen || !ReferenceEquals(startingPawns, visit.roster) || lord.LordJob != visit.job || visit.makerResult != null)
                visit.ambiguous = true;
            else visit.makerResult = lord;
            return false;
        }

        internal static void CaptureSurvivingRoster(VisitExecution visit, Predicate<Lord> acceptsLord)
        {
            if (visit.lord != null || visit.originalPawns == null) return;
            Lord actual = null;
            foreach (Pawn pawn in visit.originalPawns)
            {
                if (pawn is not { Spawned: true, lord: not null } || pawn.Map != visit.map) continue;
                Lord lord = pawn.lord;
                if (lord.Map != visit.map || lord.faction != visit.party.Faction || !visit.map.lordManager.lords.Contains(lord)
                    || !lord.ownedPawns.Contains(pawn) || !acceptsLord(lord)) continue;
                if (actual != null && actual != lord) return;
                actual = lord;
            }
            if (actual == null) return;
            visit.ambiguous = true;
            visit.job = actual.LordJob;
            Invitations.Present(() => CaptureVisitRoster(visit, actual));
        }

        internal static void CaptureVisitRoster(VisitExecution visit, Lord lord)
        {
            visit.lord = lord;
            visit.seen.Add(lord);
            if (visit.comp != LivingWorldComponent.Instance || !Attributing(visit.comp) || ContextOf(lord) != null) return;
            IncidentContext ctx = visit.template.CloneForLord(lord.loadID);
            ctx.lordRef = lord;
            ctx.questGroup = lord.ownedPawns.Any(pawn => pawn != null && Invitations.QuestReserved(pawn));
            visit.context = ctx;
            visit.initialSilverByPawn = new Dictionary<Pawn, int>();
            foreach (Pawn pawn in lord.ownedPawns)
            {
                if (pawn == null) continue;
                int silver = SilverOf(pawn);
                visit.initialSilverByPawn[pawn] = silver;
                ctx.silverAtStart += silver;
            }
            if (ctx.questGroup) ctx.mayStop = false;
            ctx.goodwillAtStart = lord.faction.HasGoodwill ? lord.faction.PlayerGoodwill : 0;
            visit.comp.contexts.Add(ctx);
            PlagueTravel.Register(visit.comp, ctx);
            if (!CheckLink(ctx, lord)) return;
            if (visit.workerType == InviteWorker.Hospitality)
            {
                ctx.story = (byte)VisitorStories.StoryOf(visit.comp, Invitations.LiveTown(ctx.originId)?.Settlement);
                DrugTrade.Notify_GroupArrived(lord, ctx);
                GreyHosts.Arriving(lord, ctx);
                RememberFaiths(lord, ctx);
                return;
            }
            Figures.Notify_GroupArrived(lord, ctx, suppressVisitFigures: Invitations.Expects(visit, lord, visit.roster));
            int slot = FollowSwap(lord, visit.roster);
            if (slot >= 0 && slot < visit.originalPawns.Length)
            {
                // The invitation compares these with the worker's list, and the group counts as alive through them.
                Pawn replaced = visit.originalPawns[slot], figure = visit.roster[slot];
                visit.originalPawns[slot] = figure;
                int stored = visit.neutralStore?.IndexOf(replaced) ?? -1;
                if (stored >= 0) visit.neutralStore[stored] = figure;
            }
            RememberFaiths(lord, ctx);
            VisitorStories.Notify_GroupArrived(lord, ctx);
        }

        /// <summary>What guests and traders follow when they come (FaithSpread), once a known figure has taken their place in the group.</summary>
        private static void RememberFaiths(Lord lord, IncidentContext ctx)
        {
            if (ctx.kind is not (ContextKind.Visit or ContextKind.Trade)) return;
            foreach (Pawn p in lord.ownedPawns)
                if (Faiths.KeyOf(p?.Ideo) is { } faith) (ctx.lw_faiths ??= new Dictionary<int, string>())[p.thingIDNumber] = faith;
        }

        private static bool SuppressProvisionalReturn(IncidentContext context)
        {
            for (VisitExecution visit = visitExecution; visit != null; visit = visit.previous)
                if (visit.context == context) return !visit.counted;
            return false;
        }

        internal static void CountInviteVisit(VisitExecution visit, bool nativeSucceeded = false)
        {
            if (visit.counted || !(nativeSucceeded || visit.committed || visit.LiveGroup())) return;
            visit.counted = true;
            StatVisitsArrived++;
            if (visit.context != null) StatVisitLords++;
            if (Testing.ReeveCensus.Enabled) Testing.ReeveCensus.Arrived(visit.party, 0f);
        }

        internal static void TryInviteIntoRoster(VisitExecution visit, List<Pawn> pawns)
        {
            if (visit == null || visit.committed) return;
            PrepareInviteTransfer(visit, pawns);
            if (visit.transfer != null) SealInviteTransfer(visit);
            if (visit.LiveGroup())
            {
                CountInviteVisit(visit);
            }
        }

        internal static void PrepareInviteTransfer(VisitExecution visit, List<Pawn> pawns)
        {
            if (visit?.booking == null || visit.booking != Invitations.Current) return;
            try
            {
                InviteEnd? end = Invitations.ValidateArrival(visit, visit.lord, pawns, out Figure figure, out _, out InviteFailure failure);
                if (end.HasValue) { RecordArrivalFailure(visit, end.Value, failure); return; }
                if (visit.workerType == InviteWorker.Hospitality && !HospitalityCompat.CanPrepareInvitedGuest(figure.pawn, visit.parms))
                {
                    RecordArrivalFailure(visit, InviteEnd.Failed, InviteFailure.NotFree);
                    return;
                }
                int slot = Figures.FindInviteReplacement(visit);
                if (slot < 0)
                {
                    RecordArrivalFailure(visit, InviteEnd.Failed, InviteFailure.NoPlace);
                    return;
                }
                InviteSwap result = Figures.TrySwapInvited(visit, visit.lord, pawns, slot, figure.pawn, out _);
                if (result != InviteSwap.Prepared)
                    RecordArrivalFailure(visit, InviteEnd.Failed, result == InviteSwap.RecoveredError ? InviteFailure.Error : InviteFailure.NoPlace);
            }
            catch (Exception error)
            {
                if (visit.transfer != null) Figures.RollbackInvited(visit.transfer);
                RecordArrivalFailure(visit, InviteEnd.Failed, InviteFailure.Error);
                LWLog.Error("invitation prepare: " + error);
            }
        }

        internal static bool SealInviteTransfer(VisitExecution visit)
        {
            InviteTransfer handle = visit?.transfer;
            if (handle == null || handle.committed) return false;
            try
            {
                Pawn knownChild = Invitations.KnownChild(visit.booking.childId);
                bool rosterProof = Figures.ProbePreparedRoster(handle);
                handle.silverDelta = SilverOf(handle.parent) - handle.silverBefore;
                bool reserved = Invitations.QuestReserved(handle.parent);
                bool borrowed = handle.parent.IsBorrowedByAnyFaction();
                bool standIn = Figures.CanReplacePublishedPawn(visit, handle.displaced);
                bool registered = visit.workerType != InviteWorker.Hospitality || HospitalityCompat.Registered(visit);
                // The quest and native probes above can reenter. Read current direct ownership and
                // attribution again after them before changing the record or applying any payoff.
                InviteEnd? end = Invitations.ReadArrival(visit, visit.lord, visit.roster, handle.parent, knownChild,
                    reserved, borrowed, out Figure figure, out Pawn child, out CompSettlementLife town, out InviteFailure failure);
                if (end == null && figure == handle.figure && town == handle.town && rosterProof && standIn && registered
                    && Figures.RetainsStandIn(handle) && Figures.MatchesPreparedOwnership(handle)
                    && Invitations.CommitReunion(visit, figure, child, town))
                {
                    visit.reunionParent = handle.parent;
                    visit.reunionChild = child;
                    visit.reunionTown = town.Settlement;
                    Invitations.Present(() => Figures.ReleaseCommittedTransfer(handle));
                    Invitations.Present(() => visit.lord.CurLordToil?.UpdateAllDuties());
                    if (visit.workerType == InviteWorker.Core)
                        Invitations.Present(() => VisitorStories.ApplyArrivalStory(handle.parent, visit.context.story));
                    return true;
                }
                RecordArrivalFailure(visit, end ?? InviteEnd.Failed, end.HasValue ? failure : InviteFailure.Group);
            }
            catch (Exception error)
            {
                RecordArrivalFailure(visit, InviteEnd.Failed, InviteFailure.Error);
                LWLog.Error("invitation seal: " + error);
            }
            Figures.RollbackInvited(handle);
            return false;
        }

        internal static void RecordArrivalFailure(VisitExecution visit, InviteEnd end, InviteFailure failure)
        {
            visit.failureEnd = end;
            visit.failureReason = failure;
        }

        internal static void PresentReunion(VisitExecution visit)
        {
            if (!visit.committed || visit.payoffTaken || visit.comp.preparedForRemoval) return;
            visit.payoffTaken = true;
            Kin.Reunite(visit.reunionParent, visit.reunionChild, visit.reunionTown, invited: true);
        }

        private static void FlushInviteSaves()
        {
            if (visitExecution != null || inviteLaunch != null || finishingVisit != null || deferredInviteSaves.Count == 0) return;
            var saves = deferredInviteSaves.ToArray();
            deferredInviteSaves.Clear();
            foreach (var save in saves)
                if (save.game == Current.Game) Invitations.Present(() => GameDataSaveLoader.SaveGame(save.name));
        }

        [HarmonyPatch(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame), typeof(string))]
        private static class SaveInvitation
        {
            private static bool Prefix(string fileName)
            {
                if (!UnityData.IsInMainThread) return true;
                if (visitExecution != null || inviteLaunch != null || finishingVisit != null)
                {
                    var save = (Current.Game, fileName);
                    if (!deferredInviteSaves.Contains(save)) deferredInviteSaves.Add(save);
                    return false;
                }
                HospitalityCompat.ResolveClosedDecisionsBeforeSave();
                return true;
            }
        }

        [HarmonyPatch(typeof(IncidentWorker_VisitorGroup), "TryExecuteWorker")]
        private static class InviteCoreMaker
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var body = instructions.ToList();
                MethodInfo make = AccessTools.DeclaredMethod(typeof(LordMaker), nameof(LordMaker.MakeNewLord));
                MethodInfo spawn = AccessTools.DeclaredMethod(typeof(IncidentWorker_NeutralGroup), "SpawnPawns");
                CodeInstruction[] makers = body.Where(i => i.opcode == OpCodes.Call && Equals(i.operand, make)).ToArray();
                CodeInstruction[] spawns = body.Where(i => i.Calls(spawn)).ToArray();
                coreMakerVerified = makers.Length == 1 && spawns.Length == 1 && spawns[0].blocks.Count == 0;
                if (!coreMakerVerified) return body;
                makers[0].operand = AccessTools.DeclaredMethod(typeof(Bridge), nameof(MakeCoreVisitorLord));
                CodeInstruction call = spawns[0];
                var receiver = new CodeInstruction(OpCodes.Ldarg_0);
                receiver.labels.AddRange(call.labels);
                call.labels.Clear();
                body.InsertRange(body.IndexOf(call), new[]
                {
                    receiver, new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(Bridge), nameof(CaptureCoreBeforeSpawn))),
                });
                return body;
            }
        }
    }
}
