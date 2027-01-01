using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Autotest for the storyteller bridge: fires a raid and a trade caravan the way the storyteller does (not forced),
    /// expects them to travel as world parties, arrive, and the survivors to head home.
    /// </summary>
    public static partial class BridgeChecks
    {
        private const string LegacyNormalRaidMarker = "LW_TestNormalRaidLeave";
        private const string NormalRaidOutboundSave = "LivingWorldAutotestOutboundRaid";
        private static Harmony normalRaidHooks;
        private static Harmony poorVisitHooks;
        private static bool normalRaidTracking;
        private static readonly HashSet<int> activeNormalRaidBands = new HashSet<int>();
        private static readonly Dictionary<int, NormalRaidCheck> normalRaidChecks = new Dictionary<int, NormalRaidCheck>();
        // thingIDNumbers of the raiders the tracked bands brought; AddHediff skips them so injuries cannot end the raid before it withdraws.
        private static readonly HashSet<int> normalRaidRaiders = new HashSet<int>();
        private static bool fired, probed, roadTraded, neighboured;
        private static readonly HashSet<int> refired = new HashSet<int>();
        private static bool colonyWiped;
        private static bool stagedRaids;
        private static float peakThreat;
        private static string neighbourResult;
        private static bool rulerVisitAsked, merchantKilled, audienceTested, returnVisitAttempted;
        private static readonly List<int> poorVisitIds = new List<int>();
        private static readonly HashSet<int> poorVisitLetters = new HashSet<int>();
        private static int poorVisitMatched;
        private static int poorVisitsAtSave = -1;
        private static bool deferPoorVisitMatch;
        private static int returnVisitsPassed;
        private static string audienceResult;
        private static string ropeResult;
        private static int merchantKillTick = -1;
        private static Caravan roadCaravan;
        private static string roadTradeResult;
        private static bool normalRaidOutboundSaved;
        private static readonly List<string> probeProblems = new List<string>();
        private static int probeTradeables, probeHours;
        private static bool probeHadHome, probeSawTrader;
        private static bool retryTested;
        private static readonly List<string> retryProblems = new List<string>();
        private static PawnsArrivalModeDef noSpotMode;
        private static bool vanillaAmbushMapOpened;

        private sealed record NormalRaidCheck(int OriginId, int FactionId, string OutboundKind)
        {
            public readonly Dictionary<int, NormalRaidLordCheck> Lords = new Dictionary<int, NormalRaidLordCheck>();
        }

        private sealed record NormalRaidLordCheck(int ContextId)
        {
            public readonly List<PawnLostCondition> Losses = new List<PawnLostCondition>();
            public readonly List<string> Lost = new List<string>();
            public (int PartyId, int Pawns)? Return;
        }

        public static void Register()
        {
            if (System.Environment.GetEnvironmentVariable("LIVINGWORLD_TEST_NOSIM") == "1") return;
            // v0.4 P0.1 (specs/followups.md): the followup plans observe the world only — no Bridge hourly/invite hook,
            // no scripted dispatch, recall or invitation, before any of them is armed.
            // R11 (frontier fix round 1): the frontier plan observes the world only too — its save/reload determinism
            // claims need no forced raid, trade caravan or visitor dispatch before the midpoint save.
            if (AutoTest.Plan is "followups" or "followups-census" or "followups-visits" or "frontier") return;
            if (AutoTest.Plan == "life")
            {
                InviteRegister();
                return; // the invitation observer uses ordinary traffic only
            }
            AutoTest.OnBegin.Add(() =>
            {
                fired = false;
                // normal: the first war band's first attempt fails on purpose; the retry must still bring the raid.
                if (AutoTest.Plan == "normal")
                {
                    NaturalMerchant();
                    CheckNormalRaidLords();
                    BeginNormalRaidTracking();
                    Bridge.TestFailNextRaid = true;
                    Commissions.TestAlways = true; // the first merchant orders something; the test fills it
                }
            });
            AutoTest.Hourly.Add(Hourly);
            // a9 and b6 round-trip the live aid lord and requested caravan across the halfway reload.
            if (AutoTest.Plan == "normal")
            {
                normalRaidHooks = new Harmony(LivingWorldStartup.HarmonyId + ".normalraid");
                normalRaidHooks.Patch(AccessTools.Method(typeof(RaidStrategyWorker), nameof(RaidStrategyWorker.MakeLords)),
                    prefix: new HarmonyMethod(typeof(BridgeChecks), nameof(BeforeNormalRaidLords)),
                    postfix: new HarmonyMethod(typeof(BridgeChecks), nameof(RetreatNormalRaid)));
                normalRaidHooks.Patch(AccessTools.Method(typeof(Lord), nameof(Lord.Notify_PawnLost)),
                    prefix: new HarmonyMethod(typeof(BridgeChecks), nameof(ObserveNormalRaidPawnLoss)));
                // One record per Open call: the next visit overwrites TestLastSkip before the hourly can see it.
                poorVisitHooks = new Harmony(LivingWorldStartup.HarmonyId + ".poorvisit");
                poorVisitHooks.Patch(AccessTools.Method(typeof(RulerAudience), nameof(RulerAudience.Open)),
                    prefix: new HarmonyMethod(typeof(BridgeChecks), nameof(RestageGiftVisit)),
                    postfix: new HarmonyMethod(typeof(BridgeChecks), nameof(RecordRulerOpen)));
                AutoTest.DailyMetrics.Add(() => $"colony freeColonists={Find.AnyPlayerHomeMap?.mapPawns.FreeColonistsSpawnedCount ?? 0}");
                AutoTest.BeforeSave.Insert(0, () =>
                {
                    Action restoreHistory = IsolateFactionHistory();
                    try
                    {
                        if (AutoTest.Plan == "normal")
                        {
                            poorVisitsAtSave = poorVisitIds.Count;
                            Log.Message($"[LivingWorld:test] poor visits recorded before the save: {poorVisitsAtSave}");
                            if (poorVisitIds.Count > 0)
                            {
                                deferPoorVisitMatch = true;
                                poorVisitMatched = 0;
                                poorVisitLetters.Clear();
                                Log.Message($"[LivingWorld:test] deferring {poorVisitIds.Count} poor-visit matches across the save");
                            }
                        }
                        TraderBeforeSave();
                        AidBeforeSave();
                    }
                    finally
                    {
                        restoreHistory();
                    }
                });
                AutoTest.AfterReload.Add(BeginNormalRaidTracking);
                AutoTest.AfterReload.Add(() => deferPoorVisitMatch = false);
                AutoTest.AfterReload.Add(AidAfterReload);
                AutoTest.AfterReload.Add(TraderAfterReload);
                // Run the on-map death only after the halfway save is written, even if cleanup throws.
                AutoTest.AfterReload.Add(RopeSwapTest);
            }
            ArrivalRegister();
            InviteRegister();
            OrphanSweepChecks.Register();
            HookGuardChecks.Register();
            AutoTest.DailyMetrics.Add(() =>
                $"bridge visitLords={Bridge.StatVisitLords} warBands={Bridge.StatWarBands} merchants={Bridge.StatMerchants} visitors={Bridge.StatVisitors} raidsArrived={Bridge.StatRaidsArrived} tradesArrived={Bridge.StatTradesArrived} visitsArrived={Bridge.StatVisitsArrived} returns={Bridge.StatReturns} parties={WorldParty.All.Count} contexts={LivingWorldComponent.Instance.contexts.Count}");
            AutoTest.Checks.Add(Checks);
            if (AutoTest.Plan == "normal") AutoTest.Checks.Add(RulerRolls);
        }

        private static int freshLeaseCount;
        private static bool ownsFreshPatch;

        private static System.IDisposable FreshUnrelatedLease()
        {
            if (freshLeaseCount == 0)
            {
                ownsFreshPatch = !Patch_PawnGenerator_FreshUnrelated.On;
                if (ownsFreshPatch) Patch_PawnGenerator_FreshUnrelated.Enable();
            }
            freshLeaseCount++;
            return new FreshLease();
        }

        private sealed class FreshLease : System.IDisposable
        {
            private bool disposed;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (--freshLeaseCount == 0 && ownsFreshPatch)
                {
                    ownsFreshPatch = false;
                    Patch_PawnGenerator_FreshUnrelated.Disable();
                }
            }
        }

        private static void Hourly()
        {
            if (Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_GameEnded>().Any()) colonyWiped = true;
            if (AutoTest.Plan == "normal") KeepColony(Find.AnyPlayerHomeMap);
            AidHourly();
            ReturningFigureHourly();
            if (AutoTest.Plan == "roadtrade" && roadCaravan != null && !roadTraded) TryRoadTrade();
            // Traders can only trade once they reached their spot: retry hourly for a day.
            if (!probed && Bridge.StatTradesArrived > 0)
            {
                probeHours++;
                List<string> found = MarketProbe().ToList();
                if (found.Count > 0 || probeTradeables > 0 || probeHours > 24)
                {
                    probed = true;
                    probeProblems.AddRange(found);
                }
            }
            if ((AutoTest.Plan == "normal" || AutoTest.Plan == "bridge") && !retryTested && fired && Find.TickManager.TicksGame > GenDate.TicksPerHour * 2) RaidRetryTests();
            if (AutoTest.Plan == "normal" && !returnVisitAttempted && fired && Find.TickManager.TicksGame > GenDate.TicksPerHour * 3)
            {
                returnVisitAttempted = true;
                ReturnVisitTest(dispatch: false);
                ReturnVisitTest(dispatch: true);
            }
            if (AutoTest.Plan == "normal") CommissionStep();
            if (AutoTest.Plan == "normal" && !audienceTested && Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_RulerAudience>().FirstOrDefault() is ChoiceLetter_RulerAudience audience)
                AudienceTest(audience);
            if (AutoTest.Plan == "normal") WatchPoorVisits();
            // normal: the returning merchant (who took over a caravan and its roped animals) dies on the map; the animals must
            // carry on without errors (a rope transfer bug left them pointing at a broken rope).
            if (AutoTest.Plan == "normal" && !merchantKilled)
            {
                // Not the merchant with the colony's order (the commission check needs them alive to deliver).
                Figure m = LivingWorldComponent.Instance.figures.FirstOrDefault(x => x.role == FigureRole.Merchant && x.visits >= 2 && x.pawn != null && x.pawn.Spawned && !x.pawn.Dead
                                                                                    && x.id != commissionFigure && x.commissionDef == null);
                if (m != null && merchantKillTick < 0) merchantKillTick = Find.TickManager.TicksGame + GenDate.TicksPerHour * 2;
                else if (m != null && Find.TickManager.TicksGame >= merchantKillTick)
                {
                    merchantKilled = true;
                    int led = m.pawn.roping?.Ropees.Count ?? 0;
                    m.pawn.Kill(null);
                    Log.Message($"[LivingWorld:test] merchant figure {m.name} killed on the map (was leading {led} animals)");
                }
            }
            // Each figure is called back once, as soon as it is free again (after day 2.5). A recalled party needs about a
            // day to walk home, so on a short normal run the fixed day 2.5 leaves no travel time at all and no figure can
            // come back: call back at half the run there instead. Longer runs and every other plan keep the day 2.5 gate.
            int recallAfter = AutoTest.Plan == "normal" && AutoTest.Days < 5
                ? Math.Max(GenDate.TicksPerDay, AutoTest.Days * GenDate.TicksPerDay / 2)
                : GenDate.TicksPerDay * 5 / 2;
            if (fired && Find.TickManager.TicksGame > recallAfter) FireAgain();
            if (AutoTest.Plan == "normal" && fired && !neighboured && Find.TickManager.TicksGame > GenDate.TicksPerHour * 3) ForceNeighbourVisit();
            // Wait for the first daily step (settlement state seeded), then fire both once.
            if (fired || LivingWorldComponent.Instance.lastDailyTick < 0) return;
            if (AutoTest.Plan == "intercept" && !AuditEChecks.Loaded) return;
            fired = true;
            Map map = Find.AnyPlayerHomeMap;
            Faction enemy = Find.FactionManager.AllFactionsListForReading
                .Where(f => FactionState.IsSimulated(f) && f.HostileTo(Faction.OfPlayer) && LivingWorldComponent.Instance.StateFor(f)?.settlements.Count > 0)
                .OrderBy(f => Bridge.NearestSettlement(f, map.Tile) is Settlement s ? Find.WorldGrid.ApproxDistanceInTiles(s.Tile, map.Tile) : 9999f)
                .FirstOrDefault();
            // Town aftermath, kin and RimHUD checks need a surviving colonist. A forced raid can wipe the unattended colony.
            if (AutoTest.Plan is "townmaps" or "compat") Log.Message($"[LivingWorld:test] {AutoTest.Plan}: no forced bridge raid");
            else if (enemy != null)
            {
                bool ok = FireRaid(map, enemy);
                Log.Message($"[LivingWorld:test] fired raid by {enemy.Name}: {ok}, war bands {Bridge.StatWarBands}");
                if (AutoTest.Plan == "intercept") PlaceCaravanOnRoute(map);
                if (AutoTest.Plan == "ambush") VanillaAmbush();
            }
            else Log.Message("[LivingWorld:test] no hostile simulated faction to raid with");
            Faction friend = Find.FactionManager.AllFactionsListForReading
                .FirstOrDefault(f => FactionState.IsSimulated(f) && !f.HostileTo(Faction.OfPlayer) && !f.def.caravanTraderKinds.NullOrEmpty()
                                     && LivingWorldComponent.Instance.StateFor(f)?.settlements.Count > 0);
            if (friend != null)
            {
                IncidentParms trade = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, map);
                trade.faction = friend;
                bool ok = IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(trade);
                Log.Message($"[LivingWorld:test] fired trade caravan by {friend.Name}: {ok}, merchants {Bridge.StatMerchants}");
                if (AutoTest.Plan == "roadtrade") PlaceTraderCaravanOnRoute(map);
            }
            if (HospitalityCompat.Active)
            {
                // Nobody answers Hospitality's "is it safe to come?" prompt in a headless run.
                System.Type mc = HarmonyLib.AccessTools.TypeByName("Hospitality.Hospitality_MapComponent");
                MapComponent comp = mc == null ? null : map.GetComponent(mc);
                if (comp != null)
                {
                    HarmonyLib.Traverse.Create(comp).Field("askForSafety").SetValue(false);
                    // A fresh test colony has no painted guest area; Hospitality errors on an empty one.
                    HarmonyLib.Traverse.Create(comp).Field("defaultAreaRestriction").SetValue(null);
                }
            }
            IncidentParms visit = StorytellerUtility.DefaultParmsNow(IncidentDefOf.VisitorGroup.category, map);
            visit.points = 120f;
            bool vok = IncidentDefOf.VisitorGroup.Worker.TryExecute(visit);
            Log.Message($"[LivingWorld:test] fired visitor group ({IncidentDefOf.VisitorGroup.workerClass.FullName}, hospitality={HospitalityCompat.Active}): {vok}, visitors {Bridge.StatVisitors}");
        }

        /// <summary>Keeps the unattended colony from bleeding to death, but not while raiders stand on its map:
        /// a raid too big for it must still show.</summary>
        private static void KeepColony(Map home)
        {
            if (home == null) return;
            // The unattended colony has provisions for the five-day regression. In extended runs
            // keep it fed past that point, without changing its wealth, injuries or raid checks.
            if (AutoTest.Days > 5 && Find.TickManager.TicksGame - AutoTest.StartTick > 5 * GenDate.TicksPerDay)
                foreach (Pawn p in home.mapPawns.FreeColonistsSpawned)
                    if (p.needs?.food is { Starving: true } food) food.CurLevelPercentage = 1f;
            SampleThreat(home);
            int raiders = home.mapPawns.AllPawnsSpawned.Count(p => p.Faction != null && p.HostileTo(Faction.OfPlayer) && !p.Downed && !p.IsPrisoner);
            if (raiders == 0) AutoTest.TendColonists(home);
            else if (home.mapPawns.FreeColonistsSpawned.Any(p => p.health.HasHediffsNeedingTend()))
                Log.Message($"[LivingWorld:test] colony: wounded are not tended while {raiders} raiders are on the map");
        }

        // Vanilla's points for this colony carry a random factor: keep the highest seen, without moving the run's own random numbers.
        private static void SampleThreat(Map home)
        {
            Rand.PushState(Find.TickManager.TicksGame);
            try { peakThreat = Math.Max(peakThreat, StorytellerUtility.DefaultThreatPointsNow(home)); }
            finally { Rand.PopState(); }
        }

        /// <summary>A raid the plan did not stage has vanilla's size for this colony: a dread warlord's bonus and half again
        /// of slack, or the faction's smallest group.</summary>
        private static void CheckRaidSize(IncidentParms parms)
        {
            if (parms.target is not Map { IsPlayerHome: true } home || parms.raidStrategy == null || parms.faction?.HostileTo(Faction.OfPlayer) != true) return;
            SampleThreat(home);
            bool staged = stagedRaids || Bridge.Scope is { kind: ContextKind.Raid } scope && activeNormalRaidBands.Contains(scope.partyId);
            float smallest = parms.raidStrategy.Worker.MinimumPoints(parms.faction, parms.pawnGroupKind ?? PawnGroupKindDefOf.Combat) * 1.06f;
            float limit = Math.Max(peakThreat * Careers.DreadWarlordPoints * 1.5f, smallest);
            string size = $"raid of {parms.points:F0} points by {parms.faction.Name}, vanilla's highest for this colony {peakThreat:F0}, limit {limit:F0}";
            Log.Message($"[LivingWorld:test] {size}, staged={staged}");
            if (!staged && parms.points > limit) probeProblems.Add("too big a raid for the colony: " + size);
        }

        /// <summary>Check the caravan's market when its home is still linked, and neutral prices otherwise.</summary>
        private static IEnumerable<string> MarketProbe()
        {
            Map home = Find.AnyPlayerHomeMap;
            if (home == null) yield break;
            probeHadHome = true;
            Pawn negotiator = null;
            var problems = new List<string>();
            int factored = 0, checkedCount = 0, unlinkedCount = 0;
            // A trade caravan on the colony map (settlement trade needs a player caravan).
            foreach (Pawn trader in home.mapPawns.AllPawnsSpawned.ToList())
            {
                if (trader.trader?.traderKind == null || trader.Faction == null || trader.Faction.HostileTo(Faction.OfPlayer) || !trader.CanTradeNow) continue;
                Lord lord = trader.GetLord();
                IncidentContext context = Bridge.ContextOf(lord);
                bool group = context == null ? lord?.LordJob is LordJob_TradeWithColony : context.kind == ContextKind.Trade;
                var origin = MarketTrade.OriginOf(trader);
                // Visitors can barter too. Only a genuine silver trade group supplies a market.
                if (!group || trader.TradeCurrency != TradeCurrency.Silver)
                {
                    if (origin != null) problems.Add("market probe attributed a visitor or non-silver deal to a town");
                    Log.Message($"[LivingWorld:test] market probe non-market control: group={lord?.LordJob?.GetType().Name} currency={trader.TradeCurrency} linked={origin != null}");
                    continue;
                }
                probeSawTrader = true;
                // Agency can take the caravan's town while it travels. Judge provenance independently of OriginOf.
                bool unlinked = context != null && (context.originUnlinked || context.factionId != trader.Faction.loadID
                    || !WorldParty.Owned(LivingWorldComponent.WorldObjectById(context.originId) as Settlement, trader.Faction));
                if (unlinked && origin != null) problems.Add($"market probe redirected unlinked {context.originName} to {origin.Settlement.Label}");
                string s = origin?.Settlement.Label ?? "(no origin)";
                negotiator ??= AgencyChecks.Negotiator(home); // only now: the probe looks every hour
                TradeSession.SetupWith(trader, negotiator, giftMode: false);
                try
                {
                    foreach (Tradeable t in TradeSession.deal.AllTradeables)
                    {
                        if (t.IsCurrency || !t.TraderWillTrade) continue;
                        float f = MarketTrade.PlayerPriceFactor(t.ThingDef, out var market, out _);
                        float p1 = t.GetPriceFor(TradeAction.PlayerBuys), p2 = t.GetPriceFor(TradeAction.PlayerBuys);
                        checkedCount++;
                        if (p1 != p2) problems.Add($"price of {t.ThingDef.defName} changed between reads ({p1} -> {p2})");
                        if (unlinked)
                        {
                            unlinkedCount++;
                            if (market != null || f != 1f) problems.Add($"unlinked {context.originName} priced {t.ThingDef.defName} at factor {f}");
                            continue;
                        }
                        if (System.Math.Abs(f - 1f) > 0.05f)
                        {
                            if (factored++ < 3) Log.Message($"[LivingWorld:test] market {s}: {t.ThingDef.defName} factor {f:F2} buy {p1:F1} tooltip: {t.GetPriceTooltip(TradeAction.PlayerBuys).Replace("\n", " | ")}");
                        }
                    }
                    if (AutoTest.Plan == "agencycore" && context != null) ProbeMarketLink(trader, context, problems);
                }
                finally
                {
                    TradeSession.Close();
                }
                if (factored > 0) break;
            }
            probeTradeables = checkedCount;
            Log.Message($"[LivingWorld:test] market probe: {checkedCount} tradeables checked, {factored} with a market factor, {unlinkedCount} unlinked");
            if (checkedCount > unlinkedCount && factored == 0) problems.Add("no tradeable carried a market factor");
            foreach (string p in problems) yield return p;
        }

        // The real caravan may arrive on either side of the takeover. Hold the town and good fixed and vary only the link.
        private static void ProbeMarketLink(Pawn trader, IncidentContext context, List<string> problems)
        {
            var home = Find.WorldObjects.Settlements.FirstOrDefault(t => WorldParty.Owned(t, trader.Faction)
                && Mathf.Abs(t.GetComponent<CompSettlementLife>().PriceFactor(LWDefOf.LW_Food) - 1f) > 0.1f);
            if (home == null)
            {
                Log.Message("[LivingWorld:test] market link SKIP no owned town with a distinct food price");
                return;
            }
            var saved = (context.originId, context.originUnlinked);
            try
            {
                context.originId = home.ID;
                context.originUnlinked = false;
                float live = MarketTrade.PlayerPriceFactor(ThingDefOf.MealSurvivalPack, out var linked, out _);
                context.originUnlinked = true;
                float stale = MarketTrade.PlayerPriceFactor(ThingDefOf.MealSurvivalPack, out var rejected, out _);
                Log.Message($"[LivingWorld:test] market link {home.Label}: live={live:F2} unlinked={stale:F2}");
                if (linked?.Settlement != home || live == 1f) problems.Add("market probe lost the live town's food price");
                if (rejected != null || stale != 1f) problems.Add("market probe reused a rejected origin");
            }
            finally { (context.originId, context.originUnlinked) = saved; }
        }

        // The daily economy can refill a staged treasury before the visit lands; restage in the tick Open reads it.
        private static void RestageGiftVisit(Faction f)
        {
            if (AutoTest.Plan != "normal" || Environment.GetEnvironmentVariable("LIVINGWORLD_STAGE_GIFT_VISIT") != "1") return;
            if (LivingWorldComponent.Instance?.StateFor(f) is FactionState fs)
            {
                fs.treasury = 0f;
                fs.goal = RulerGoalKind.Hold;
                fs.goalSince = SimClock.Now;
            }
        }

        // Open's skip reason is overwritten by the next visit; record each poor visit while its cause is still set.
        private static void RecordRulerOpen(Pawn ruler, Faction f, Settlement home)
        {
            if (AutoTest.Plan == "normal" && RulerAudience.TestLastSkip == RulerAudience.SkipGiftEmptyTreasury)
                poorVisitIds.Add(f.loadID);
        }

        // A halfway save makes new faction objects: match by loadID so visits recorded before it still find their letters.
        private static void WatchPoorVisits()
        {
            // Hold matches across the save so pre-save records are matched against reloaded objects after the reload.
            if (deferPoorVisitMatch) return;
            while (poorVisitMatched < poorVisitIds.Count)
            {
                int id = poorVisitIds[poorVisitMatched];
                Letter letter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => l is StandardLetter && !poorVisitLetters.Contains(l.ID)
                    && l.relatedFaction != null && l.relatedFaction.loadID == id && l.Label.ToString().EndsWith(" visits"));
                if (letter == null) return;
                poorVisitLetters.Add(letter.ID);
                poorVisitMatched++;
                string name = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x.loadID == id)?.Name ?? ("faction " + id);
                Log.Message($"[LivingWorld:test] poor ruler visit {poorVisitMatched}/{poorVisitIds.Count} ({name}): courtesy letter {letter.ID} seen in the letter stack");
            }
        }

        /// <summary>Send more traffic from the same towns to exercise ruler visits, merchant commissions and the merchant death case.</summary>
        private static void FireAgain()
        {
            Map map = Find.AnyPlayerHomeMap;
            foreach (Figure f in LivingWorldComponent.Instance.figures.OrderByDescending(f => f.id == returnFigureId).ThenByDescending(f => f.id == commissionFigure))
            {
                // Keep a call available for the accepted order even if other figures become free sooner; the
                // designated returning figure is called first so the cap never costs the recurring case.
                if (f.id != commissionFigure && f.id != returnFigureId && refired.Count >= (commissionTaken && commissionPaid <= 0 ? 2 : 3)) continue;
                if (f.role is FigureRole.Freed or FigureRole.Kin or FigureRole.Heir) continue; // these return of their own accord, an heir stays at home
                if (!f.Available || !refired.Add(f.pawn.thingIDNumber)) continue;
                Log.Message($"[LivingWorld:test] figure {f.name} ({f.role}, {f.homeName}) status={f.status} visits={f.visits}: calling back");
                Faction fac = f.pawn.Faction;
                Bridge.PreferredSource[fac.loadID] = f.homeId;
                if (f.role == FigureRole.Merchant)
                {
                    Bridge.PreferredTradeSource[fac.loadID] = f.homeId;
                    IncidentParms trade = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, map);
                    trade.faction = fac;
                    Log.Message($"[LivingWorld:test] second trade caravan from {f.homeName}: {IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(trade)}");
                }
                else if (f.role == FigureRole.Traveller)
                {
                    // normal: this visit brings the faction's ruler along (goodwill raised, chance forced).
                    bool stagedGift = false;
                    if (AutoTest.Plan == "normal" && fac.leader != null)
                    {
                        if (fac.PlayerGoodwill < 70) fac.TryAffectGoodwillWith(Faction.OfPlayer, 70 - fac.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
                        // Red/green fixture (LIVINGWORLD_STAGE_GIFT_VISIT=1): every recalled visit's faction gets a
                        // treasury that cannot pay its gift (< 100) and a Hold goal, so whichever forced ruler visit
                        // happens skips its letter on purpose; the check must read that documented skip, not a bug.
                        if (Environment.GetEnvironmentVariable("LIVINGWORLD_STAGE_GIFT_VISIT") == "1")
                        {
                            FactionState staged = LivingWorldComponent.Instance.StateFor(fac);
                            if (staged == null) Log.Message($"[LivingWorld:test] gift-visit staging skipped: {fac.Name} has no faction state");
                            else
                            {
                                staged.treasury = 0f;
                                staged.goal = RulerGoalKind.Hold;
                                staged.goalSince = SimClock.Now;
                                Log.Message($"[LivingWorld:test] staged gift visit: {fac.Name} treasury 0, goal Hold");
                                stagedGift = true;
                            }
                        }
                        Figures.TestForceRulerVisit = true;
                        rulerVisitAsked = true;
                    }
                    Bridge.PreferredVisitSource[fac.loadID] = f.homeId;
                    IncidentParms visit = StorytellerUtility.DefaultParmsNow(IncidentDefOf.VisitorGroup.category, map);
                    visit.faction = fac;
                    visit.points = 120f;
                    Log.Message($"[LivingWorld:test] second visit from {f.homeName}: {IncidentDefOf.VisitorGroup.Worker.TryExecute(visit)}");
                    // A home that is neither the capital nor inside the neighbourhood radius is refused for a ruler
                    // visit; the staged visit then also walks in from the capital, which always passes the distance rule.
                    if (stagedGift && OutOfRulerRange(f, fac) && SettlementOps.CapitalOf(fac) is Settlement capital)
                    {
                        Bridge.PreferredVisitSource[fac.loadID] = capital.ID;
                        IncidentParms fromCapital = StorytellerUtility.DefaultParmsNow(IncidentDefOf.VisitorGroup.category, map);
                        fromCapital.faction = fac;
                        fromCapital.points = 120f;
                        Log.Message($"[LivingWorld:test] staged visit from the capital {capital.Label} ({f.homeName} is out of ruler range): {IncidentDefOf.VisitorGroup.Worker.TryExecute(fromCapital)}");
                    }
                }
                else
                {
                    Log.Message($"[LivingWorld:test] second raid from {f.homeName}: {FireRaid(map, fac)}");
                }
            }
        }

        // The ruler-visit refusal of Figures.RulerVisits: a home that is neither the capital nor within the radius.
        private static bool OutOfRulerRange(Figure f, Faction fac)
        {
            if (LivingWorldComponent.WorldObjectById(f.homeId) is not Settlement home || home == SettlementOps.CapitalOf(fac)) return false;
            return Neighbourhood.Home is Map m && Find.WorldGrid.ApproxDistanceInTiles(m.Tile, home.Tile) > Neighbourhood.Radius(m.Tile, Neighbours.Range);
        }

        private static bool FireRaid(Map map, Faction faction)
        {
            IncidentParms raid = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            raid.faction = faction;
            raid.points = 150f;
            raid.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            raid.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            bool executed = IncidentDefOf.RaidEnemy.Worker.TryExecute(raid);
            if (AutoTest.Plan == "normal")
            {
                WorldParty band = WorldParty.All.FirstOrDefault(p => p.phase == PartyPhase.Outbound && ReferenceEquals(p.deferredParms, raid));
                if (!executed || band == null)
                    probeProblems.Add("normal fixture raid did not dispatch an outbound raid party");
                else
                {
                    activeNormalRaidBands.Add(band.ID);
                    normalRaidChecks.Add(band.ID, new NormalRaidCheck(band.originId, faction.loadID, band.kind?.defName));
                    if (!normalRaidOutboundSaved) CheckOutboundRaidSave(band.ID);
                }
            }
            return executed;
        }

        private static void CheckOutboundRaidSave(int partyId)
        {
            GameDataSaveLoader.SaveGame(NormalRaidOutboundSave);
            string save = File.ReadAllText(GenFilePaths.FilePathForSavedGame(NormalRaidOutboundSave));
            XElement band = XDocument.Parse(save).Descendants("li").FirstOrDefault(node =>
                (string)node.Attribute("Class") == typeof(WorldParty).FullName && (int?)node.Element("ID") == partyId);
            string savedKind = band == null ? null : (string)band.Element("kind");
            if (band == null || (savedKind != LWPartyDefOf.LW_WarBand.defName && savedKind != LWPartyDefOf.LW_RaidingParty?.defName) ||
                ((string)band.Element("phase") ?? nameof(PartyPhase.Outbound)) != nameof(PartyPhase.Outbound) ||
                (string)band.Element("deferredDef") != IncidentDefOf.RaidEnemy.defName ||
                band.Element("deferredParms")?.HasElements != true)
                throw new InvalidOperationException($"Normal raid save did not contain outbound band {partyId} with deferred parms");
            if (save.Contains(LegacyNormalRaidMarker, StringComparison.Ordinal))
                throw new InvalidOperationException($"Normal raid save contained {LegacyNormalRaidMarker} with outbound band {partyId} present");
            normalRaidOutboundSaved = true;
            Log.Message($"[LivingWorld:test] normal raid save: outbound band {partyId} with deferred parms, marker absent");
        }

        private static void BeginNormalRaidTracking()
        {
            // Rebind only pending bands from this run after the old world has been torn down.
            foreach (WorldParty band in WorldParty.All)
                if (band.phase == PartyPhase.Outbound && band.deferredDef == IncidentDefOf.RaidEnemy && band.deferredParms != null &&
                    normalRaidChecks.TryGetValue(band.ID, out NormalRaidCheck check) && check.Lords.Count == 0 &&
                    band.originId == check.OriginId && band.Faction?.loadID == check.FactionId)
                    activeNormalRaidBands.Add(band.ID);
            Bridge.ObserveVisitReturn += ObserveNormalRaidReturn;
            normalRaidTracking = true;
        }

        internal static void EndNormalRaidTracking(bool finished)
        {
            if (normalRaidHooks == null) return;
            normalRaidTracking = false;
            Bridge.ObserveVisitReturn -= ObserveNormalRaidReturn;
            activeNormalRaidBands.Clear();
            normalRaidRaiders.Clear();
            if (!finished) return;
            normalRaidHooks.UnpatchAll(normalRaidHooks.Id);
            normalRaidHooks = null;
            normalRaidChecks.Clear();
        }

        /// <summary>True while the normal plan tracks a raid whose band brought this pawn, so its injuries are shielded.</summary>
        internal static bool IsNormalRaidRaider(int thingIDNumber) => normalRaidTracking && normalRaidRaiders.Contains(thingIDNumber);

        private static void BeforeNormalRaidLords(IncidentParms parms, out HashSet<Lord> __state)
        {
            CheckRaidSize(parms);
            __state = Bridge.Scope is { kind: ContextKind.Raid } scope && activeNormalRaidBands.Contains(scope.partyId)
                ? new HashSet<Lord>(((Map)parms.target).lordManager.lords)
                : null;
        }

        private static void RetreatNormalRaid(IncidentParms parms, List<Pawn> pawns, HashSet<Lord> __state)
        {
            if (__state == null || Bridge.Scope is not { kind: ContextKind.Raid } scope || !activeNormalRaidBands.Remove(scope.partyId)) return;
            NormalRaidCheck check = normalRaidChecks[scope.partyId];
            foreach (Lord lord in NormalRaidLords(pawns, ((Map)parms.target).lordManager.lords, __state))
            {
                IncidentContext ctx = Bridge.ContextOf(lord);
                if (ctx == null || ctx.kind != ContextKind.Raid || ctx.partyId != scope.partyId || ctx.lordId != lord.loadID ||
                    ctx.originId != check.OriginId || ctx.factionId != check.FactionId || !lord.ownedPawns.Any(p => p.Spawned))
                {
                    string people = string.Join(", ", lord.ownedPawns.Select(p => $"{p.LabelShort} ({p.kindDef.defName}{(p.Dead ? ", dead" : "")}{(p.Destroyed ? ", destroyed" : "")}{(p.Spawned ? "" : ", not on the map")})"));
                    string context = ctx == null ? "no context" : $"{ctx.kind} party {ctx.partyId} lord {ctx.lordId} from {ctx.originId} (band: {check.OriginId}) of {ctx.factionId} (band: {check.FactionId})";
                    probeProblems.Add($"normal raid band {scope.partyId} lord {lord.loadID} did not get its raid context and spawned pawns: {context}; owned {lord.ownedPawns.Count}: {people}; generated {string.Join(", ", pawns.Select(p => $"{p.LabelShort} ({p.kindDef.defName}, lord {p.lord?.loadID ?? -1}{(p.Dead ? ", dead" : "")}{(p.Spawned ? "" : ", not on the map")})"))}");
                    continue;
                }

                if (!pawns.Any(pawn => pawn.lord == lord))
                    Log.Message($"[LivingWorld:test] normal raid band {scope.partyId} lord {lord.loadID}: found by map lord tracking after the generated raiders were replaced");
                check.Lords.Add(lord.loadID, new NormalRaidLordCheck(ctx.id));
                foreach (Pawn pawn in lord.ownedPawns) if (pawn != null) normalRaidRaiders.Add(pawn.thingIDNumber);
                if (!TryRaidTimeout(lord))
                {
                    probeProblems.Add($"normal raid band {scope.partyId} lord {lord.loadID} did not take its assault timeout transition");
                    continue;
                }
                RefreshNormalRaidExitDuties(lord);
                Log.Message($"[LivingWorld:test] normal raid band {scope.partyId} lord {lord.loadID}: {lord.ownedPawns.Count} raiders withdrawing via assault timeout");
            }
        }

        private static List<Lord> NormalRaidLords(IEnumerable<Pawn> pawns, IEnumerable<Lord> mapLords, HashSet<Lord> existingLords)
        {
            // Generated raiders can join a lord already on the map. A returning warlord can also replace
            // the only generated raider, so include new map lords even when they have no generated pawns left.
            return pawns.Select(pawn => pawn.lord).Where(lord => lord != null)
                .Union(mapLords.Where(lord => !existingLords.Contains(lord))).ToList();
        }

        private static void CheckNormalRaidLords()
        {
            var reused = new Lord();
            var unrelated = new Lord();
            var created = new Lord();
            var replacement = new Lord();
            var pawns = new[] { new Pawn { lord = reused }, new Pawn { lord = created }, new Pawn() };
            var existingLords = new HashSet<Lord> { reused, unrelated };
            List<Lord> lords = NormalRaidLords(pawns, new[] { reused, unrelated, created, replacement }, existingLords);
            const string label = "normal raid split lords";
            if (lords.Count != 3 || !lords.Contains(reused) || !lords.Contains(created) || !lords.Contains(replacement))
            {
                string problem = $"{label}: expected the reused, new, and replacement lords once each; got {lords.Count} candidates (reused: {lords.Contains(reused)})";
                probeProblems.Add(problem);
                Log.Message($"[LivingWorld:test] {problem}");
            }
            else
                Log.Message($"[LivingWorld:test] {label} PASS: reused, new, and replacement lords selected once each");
        }

        private static void RefreshNormalRaidExitDuties(Lord lord)
        {
            var exit = (LordToil_ExitMap)lord.CurLordToil;
            List<Pawn> skipped = lord.ownedPawns.Where(pawn => pawn.mindState.duty?.def != exit.ExitDuty).ToList();
            if (skipped.Count == 0) return;

            // An edge pawn can leave synchronously when the timeout interrupts its job, shifting the roster
            // while vanilla assigns duties. Stop jobs without starting new ones before refreshing the exit toil.
            Log.Message($"[LivingWorld:test] normal raid lord {lord.loadID}: refreshing exit duties skipped for {string.Join(", ", skipped.Select(pawn => pawn.LabelShort))}");
            foreach (Pawn pawn in lord.ownedPawns.ToList())
                if (pawn.jobs.curJob != null)
                    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
            exit.UpdateAllDuties();
            if (lord.ownedPawns.Any(pawn => pawn.mindState.duty?.def != exit.ExitDuty))
                probeProblems.Add($"normal raid lord {lord.loadID} still had raiders without an exit duty after the assault timeout");
        }

        private static bool TryRaidTimeout(Lord lord)
        {
            Transition transition = lord.Graph.transitions.FirstOrDefault(t => t.target is LordToil_ExitMap &&
                t.sources.Contains(lord.CurLordToil) && t.triggers.Any(trigger => trigger is Trigger_TicksPassed));
            if (transition?.triggers.OfType<Trigger_TicksPassed>().FirstOrDefault() is not { data: TriggerData_TicksPassed timer } timeout)
                return false;

            // Advance the timer for this check only. Vanilla still evaluates the map-exit filter and executes the transition.
            int elapsed = timer.ticksPassed;
            try
            {
                timer.ticksPassed += timeout.TicksLeft;
                return transition.CheckSignal(lord, TriggerSignal.ForTick) && lord.CurLordToil == transition.target;
            }
            finally
            {
                timer.ticksPassed = elapsed;
            }
        }

        private static void ObserveNormalRaidPawnLoss(Lord __instance, Pawn pawn, PawnLostCondition cond)
        {
            // Read vanilla's loss signal before the last pawn can remove the lord and trigger its return.
            // Keep the observation independent of Bridge's exit accounting and across the halfway reload.
            if (!normalRaidTracking || pawn == null || !__instance.ownedPawns.Contains(pawn)) return;
            foreach (NormalRaidCheck raid in normalRaidChecks.Values)
            {
                if (!raid.Lords.TryGetValue(__instance.loadID, out NormalRaidLordCheck lord)) continue;
                lord.Losses.Add(cond);
                if (cond != PawnLostCondition.ExitedMap)
                    lord.Lost.Add($"{pawn.LabelShort} ({pawn.def.defName}, {cond})");
                return;
            }
        }

        private static void ObserveNormalRaidReturn(IncidentContext ctx, WorldParty party)
        {
            if (!normalRaidChecks.TryGetValue(ctx.partyId, out NormalRaidCheck check) ||
                !check.Lords.TryGetValue(ctx.lordId, out NormalRaidLordCheck lord) || ctx.id != lord.ContextId) return;
            if (party == null || !party.Spawned || !WorldParty.All.Contains(party))
            {
                probeProblems.Add($"normal raid band {ctx.partyId} lord {ctx.lordId} reported a return party that was not registered in the world");
                return;
            }
            string expectedReturn = LWPartyDefOf.LW_Raiders?.defName;
            if (party.kind?.defName != expectedReturn)
            {
                probeProblems.Add($"normal raid band {ctx.partyId} lord {ctx.lordId} returned as {party.kind?.defName ?? "none"}, expected {expectedReturn ?? "none"}: every raid return goes home as the neutral kind (marched as {check.OutboundKind ?? "none"})");
                return;
            }
            if (ctx.kind != ContextKind.Raid || ctx.pawnsExited <= 0 || lord.Return.HasValue ||
                party.phase != PartyPhase.Returning ||
                party.originId != check.OriginId || party.Faction?.loadID != check.FactionId || party.strength != ctx.exitedPower)
            {
                probeProblems.Add($"normal raid band {ctx.partyId} lord {ctx.lordId} had an invalid or duplicate return");
                return;
            }
            lord.Return = (party.ID, ctx.pawnsExited);
        }

        private static IEnumerable<string> NormalRaidReturnProblems()
        {
            bool sawReturn = false;
            // A band the game found no fighters or no way in for goes home without a raid, and says so: no fault, but only as many bands as were counted.
            int heldBack = Bridge.StatRaidNoWayIn + Bridge.StatRaidNoPawns + Bridge.StatWarBandsTurnedBack, excused = 0;
            foreach ((int partyId, NormalRaidCheck raid) in normalRaidChecks)
            {
                if (raid.Lords.Count == 0 && excused < heldBack)
                {
                    excused++;
                    Log.Message($"[LivingWorld:test] normal raid band {partyId} SKIP: went home without a raid (no way in {Bridge.StatRaidNoWayIn}, no pawns {Bridge.StatRaidNoPawns}, turned back {Bridge.StatWarBandsTurnedBack})");
                }
                else if (raid.Lords.Count == 0)
                    yield return $"normal raid band {partyId} never arrived with a retreating raid lord, and no band was counted as held back or turned back";

                foreach ((int lordId, NormalRaidLordCheck observed) in raid.Lords)
                {
                    string label = $"normal raid band {partyId} lord {lordId}";
                    int exited = observed.Losses.Count(cond => cond == PawnLostCondition.ExitedMap);
                    Lord live = Find.Maps.SelectMany(map => map.lordManager.lords).FirstOrDefault(lord => lord.loadID == lordId);
                    if (observed.Return is { } returning)
                    {
                        if (returning.Pawns != exited || live != null)
                            yield return $"{label} recorded a return of {returning.Pawns} pawns after {exited} observed exits (lord still active: {live != null})";
                        else
                        {
                            sawReturn = true;
                            Log.Message($"[LivingWorld:test] {label} PASS: {exited} exited and launched returning party {returning.PartyId} ({raid.OutboundKind}) to settlement {raid.OriginId}");
                        }
                    }
                    else if (live != null)
                    {
                        int spawned = live.ownedPawns.Count(pawn => pawn.Spawned && pawn.Map == live.Map);
                        IncidentContext ctx = Bridge.ContextOf(live);
                        if (spawned == 0)
                            yield return $"{label} was still active at cutoff with no raiders spawned on its map";
                        else if (ctx?.id != observed.ContextId || ctx.pawnsExited != exited)
                            yield return $"{label} had {exited} observed exits but its active context recorded {ctx?.pawnsExited.ToString() ?? "no count"}";
                        else
                            Log.Message($"[LivingWorld:test] {label} SKIP: lord still on the map at cutoff ({spawned} pawns still spawned, {exited} exited, toil={live.CurLordToil?.GetType().Name})");
                    }
                    else if (exited > 0)
                        yield return $"{label} had no recorded return for {exited} observed pawn exits";
                    else if (observed.Losses.Count == 0)
                        yield return $"{label} ended without a recorded return or any observed pawn losses";
                    else
                    {
                        string losses = observed.Lost.Count > 0
                            ? string.Join(", ", observed.Lost)
                            : string.Join(", ", observed.Losses.GroupBy(cond => cond).Select(group => $"{group.Key}={group.Count()}"));
                        Log.Message($"[LivingWorld:test] {label} SKIP: lord ended without a surviving pawn exit ({losses})");
                    }
                }
            }
            if (!sawReturn && (normalRaidChecks.Count == 0 || excused < normalRaidChecks.Count)) yield return "normal raid return SKIP: no fixture lord provided exit and return evidence";
        }

        /// <summary>Check pawn substitution directly and through a pair of ordinary visitor incidents.</summary>
        private static void ReturnVisitTest(bool dispatch)
        {
            Map map = Find.AnyPlayerHomeMap;
            var setAside = new List<(Lord lord, int index)>();
            try
            {
                AidSetAsideHostileLords(map, setAside);
                ReturnVisitTestCore(dispatch);
            }
            catch (Exception e)
            {
                probeProblems.Add("recurring traveller threw " + e);
            }
            finally
            {
                try { AidRestoreLords(map, setAside, text => probeProblems.Add(text)); }
                catch (Exception e) { probeProblems.Add("restoring set-aside lords threw " + e.Message); }
            }
        }

        private static void ReturnVisitTestCore(bool dispatch)
        {
            string tag = $"recurring traveller ({(dispatch ? "incident" : "swap")}):";
            void Report(string outcome, string detail)
            {
                Log.Message($"[LivingWorld:test] {tag} {outcome} {detail}");
                if (outcome == "PASS") returnVisitsPassed++;
                else probeProblems.Add($"{tag} {outcome} {detail}");
            }

            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Find.AnyPlayerHomeMap;
            IncidentDef def = IncidentDefOf.VisitorGroup;
            string unavailable = map == null ? "no home map"
                : !LivingWorldMod.Settings.figures ? "notable people are disabled"
                : comp.figures.Count >= Figures.MaxFigures - (dispatch ? 1 : 0) ? "the figure list is full"
                : dispatch && !LivingWorldMod.Settings.worldParties ? "world parties are disabled"
                : dispatch && WorldParty.All.Count >= LivingWorldMod.Settings.maxParties ? "the world party list is full"
                : dispatch && def.requireColonistsPresent && map.mapPawns.FreeColonistsSpawnedCount == 0 ? "no colonist present for the incident"
                : null;
            if (unavailable != null)
            {
                Report("SKIP", unavailable);
                return;
            }
            // Prefer a distant town with a nearer alternative, so nearest-town attribution cannot satisfy the incident check.
            var (home, kind) = comp.activeSettlements.Where(s => s.Active).Select(s => s.Settlement)
                .Where(s => s.Faction != null && !s.Faction.HostileTo(Faction.OfPlayer) && Bridge.CanSendVisitors(s.Faction)
                    && comp.ExistingStateFor(s.Faction) != null
                    && !comp.figures.Any(f => f.homeId == s.ID && (f.role == FigureRole.Traveller || f.role == FigureRole.Freed || f.role == FigureRole.Kin))
                    && (!dispatch || (Find.WorldReachability.CanReach(s.Tile, map.Tile) && !NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, s.Faction)
                        && Bridge.NearestSettlement(s.Faction, map.Tile) != s)))
                .Select(s => (home: s, kind: s.Faction.def.pawnGroupMakers.Where(m => m.kindDef == PawnGroupKindDefOf.Peaceful && m.options != null)
                    .SelectMany(m => m.options).Select(o => o.kind).FirstOrDefault(k => k?.race == ThingDefOf.Human)))
                .Where(x => x.kind != null)
                .OrderByDescending(x => dispatch ? Find.WorldGrid.ApproxDistanceInTiles(x.home.Tile, map.Tile) : 0f)
                .FirstOrDefault();
            if (home == null)
            {
                Report("SKIP", "no suitable friendly town with human visitors and no competing visitor figure");
                return;
            }

            Faction faction = home.Faction;
            FactionState state = comp.ExistingStateFor(faction);
            int lastRulerVisit = state.lastRulerVisitTick;
            int visitLords = Bridge.StatVisitLords, visitors = Bridge.StatVisitors, arrivals = Bridge.StatVisitsArrived, returns = Bridge.StatReturns;
            bool hadPreferred = Bridge.PreferredVisitSource.TryGetValue(faction.loadID, out int preferred);
            var questTick = AccessTools.Field(typeof(Storyteller), "lastQuestGiverTraderTick");
            object previousQuestTick = questTick.GetValue(Find.Storyteller);
            List<Figure> figures = comp.figures.ToList();
            AidMark mark = AidMark.Take(map, departedPawns: true);
            Isolation isolation = Isolation.Take(map, new[] { faction });
            try
            {
                IntVec3 cell = IntVec3.Invalid;
                if (dispatch ? !RCellFinder.TryFindRandomPawnEntryCell(out _, map, CellFinder.EdgeRoadChance_Neutral)
                    : !CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map) && !c.Fogged(map), out cell))
                {
                    Report("SKIP", dispatch ? "no visitor entry cell" : "no standable map cell");
                    return;
                }
                LivingWorldMod.Settings.figures = true;
                state.lastRulerVisitTick = Find.TickManager.TicksGame; // Leave the guest slot free for the traveller.
                // Simulate the roster left by a town capture while its former traveller is still active.
                Figure former = null;
                if (dispatch)
                {
                    Pawn previous = Find.FactionManager.AllFactionsListForReading
                        .Where(f => f != faction && !f.IsPlayer).Select(f => f.leader)
                        .First(p => p is { Dead: false, Discarded: false, Faction: not null } && p.Faction != faction);
                    former = new Figure { pawn = previous, factionId = previous.Faction.loadID, homeId = home.ID,
                        role = FigureRole.Traveller, visits = 1, firstColonyVisitAbs = 0, lastColonyVisitAbs = 0 };
                    comp.figures.Insert(0, former);
                }

                Lord Visit(int number, List<Pawn> generated)
                {
                    if (!dispatch)
                    {
                        Pawn guest = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction));
                        generated.Add(guest);
                        GenSpawn.Spawn(guest, cell, map);
                        IncidentContext previous = Bridge.Scope;
                        Bridge.Scope = new IncidentContext
                        {
                            kind = ContextKind.Visit, originId = home.ID, originName = home.Label, factionId = faction.loadID,
                            createdTicks = Find.TickManager.TicksGame, mapLabel = map.Parent?.Label,
                        };
                        try
                        {
                            return LordMaker.MakeNewLord(faction, new LordJob_VisitColony(faction, cell), map, generated);
                        }
                        finally
                        {
                            Bridge.Scope = previous;
                        }
                    }

                    IncidentParms visit = StorytellerUtility.DefaultParmsNow(def.category, map);
                    visit.faction = faction;
                    visit.points = 120f;
                    visit.storeGeneratedNeutralPawns = generated;
                    Bridge.PreferredVisitSource[faction.loadID] = home.ID;
                    bool sent = def.Worker.TryExecute(visit);
                    WorldParty party = WorldParty.All.SingleOrDefault(p => p.kind == LWPartyDefOf.LW_Visitors && p.deferredParms == visit);
                    if (!sent || party == null || party.originId != home.ID)
                    {
                        Report("FAIL", $"visit {number}: expected dispatch from {home.Label}, sent={sent}, origin={party?.Origin?.Label ?? "none"}");
                        return null;
                    }
                    int travelTicks = party.TicksToArrive();
                    if (party.Tile == map.Tile || !party.HasOutboundPathTo(map.Parent) || travelTicks <= 0 || ArrIntervalMethod == null)
                    {
                        Report("FAIL", $"visit {number}: the dispatched party has no outbound journey");
                        return null;
                    }
                    ArrIntervalMethod.Invoke(party, new object[] { travelTicks + 1 });
                    if (!party.Destroyed || party.Tile != map.Tile)
                    {
                        Report("FAIL", $"visit {number}: the dispatched visitors did not arrive");
                        return null;
                    }
                    Lord lord = map.lordManager.lords.SingleOrDefault(l => Bridge.ContextOf(l)?.partyId == party.ID);
                    IncidentContext context = lord == null ? null : Bridge.ContextOf(lord);
                    if (context?.kind != ContextKind.Visit || context.originId != home.ID || lord.LordJob is not LordJob_VisitColony)
                    {
                        Report("FAIL", $"visit {number}: the arriving lord has origin {context?.originName ?? "none"}, expected {home.Label}");
                        return null;
                    }
                    return lord;
                }

                var firstRoster = new List<Pawn>();
                Lord first = Visit(1, firstRoster);
                if (first == null) return;
                Figure figure = Figures.FindFor(home.ID, FigureRole.Traveller);
                Pawn traveller = figure?.pawn;
                if (traveller == null || !firstRoster.Contains(traveller) || !first.ownedPawns.Contains(traveller) || figure.visits != 1)
                {
                    Report("FAIL", "the first visit did not register its guest");
                    return;
                }
                int firstVisit = Find.TickManager.TicksAbs;
                if (figure.firstColonyVisitAbs != firstVisit || figure.lastColonyVisitAbs != firstVisit)
                    Report("FAIL", "the first exact arrival did not stamp both dates");
                if (!dispatch) comp.contexts.Remove(Bridge.ContextOf(first));
                foreach (Pawn guest in first.ownedPawns.ToArray()) guest.ExitMap(false, Rot4.Invalid);
                if (!figure.Available)
                {
                    Report("FAIL", "the first guest was unavailable after leaving the map");
                    return;
                }

                var secondRoster = new List<Pawn>();
                figure.lastColonyVisitAbs = -1; // Both visits can arrive on the same tick in this probe.
                Lord second = Visit(2, secondRoster);
                if (second == null) return;
                if (figure.visits != 2 || traveller.Map != map || !second.ownedPawns.Contains(traveller)
                    // The generated visitor they replaced is gone from the lord; the store shows them, or the guest in their slot.
                    || !secondRoster.Any(p => p.RaceProps.Humanlike && !second.ownedPawns.Contains(p)) && !secondRoster.Contains(traveller))
                {
                    Report("FAIL", "the second group did not bring back the first guest in place of a generated visitor");
                    return;
                }
                if (figure.firstColonyVisitAbs != firstVisit || figure.lastColonyVisitAbs != Find.TickManager.TicksAbs)
                {
                    Report("FAIL", "the exact return did not update last seen and retain the first visit");
                    return;
                }
                if (former != null && (!comp.figures.Contains(former) || !former.Alive || former.visits != 1
                    || former.firstColonyVisitAbs != 0 || former.lastColonyVisitAbs != 0))
                {
                    Report("FAIL", "the new owner's visits changed the former traveller's record");
                    return;
                }
                Report("PASS", $"{figure.name} ({traveller.ThingID}) from {home.Label} joined the second group in person");
            }
            catch (System.Exception e)
            {
                Report("FAIL", e.ToString());
            }
            finally
            {
                state.lastRulerVisitTick = lastRulerVisit;
                Bridge.StatVisitLords = visitLords;
                Bridge.StatVisitors = visitors;
                Bridge.StatVisitsArrived = arrivals;
                Bridge.StatReturns = returns;
                if (hadPreferred) Bridge.PreferredVisitSource[faction.loadID] = preferred;
                else Bridge.PreferredVisitSource.Remove(faction.loadID);
                questTick.SetValue(Find.Storyteller, previousQuestTick);
                comp.figures.RemoveAll(f => !figures.Contains(f));
                Figures.ResetCache();
                try
                {
                    mark.Cleanup(map);
                }
                finally
                {
                    string touched = isolation.Restore();
                    if (touched != null) probeProblems.Add(tag + " isolation: " + touched);
                }
            }
        }

        private static bool commissionTaken;
        private static int commissionFigure = -1, commissionPaid = -1;
        private static string inspectText;

        /// <summary>Goods as the colony would have made them, set aside (forbidden) until the merchant comes.</summary>
        internal static void Stock(Map map, ThingDef def, int count)
        {
            while (count > 0)
            {
                Thing t = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
                t.stackCount = Mathf.Min(count, t.def.stackLimit);
                count -= t.stackCount;
                if (GenPlace.TryPlaceThing(t, map.Center, map, ThingPlaceMode.Near, out Thing placed)) placed.SetForbidden(true, warnOnFail: false);
            }
        }

        /// <summary>
        /// The hourly look after an order's goods, so that they are there whenever the merchant comes: wear and rot are undone and twice the order lies
        /// ready. Meals in the open fall below what a merchant takes (90% hit points) in a few hours, colonists eat some, and a merchant who comes
        /// before the next look says "not yet" and gives no letter. With the goods there, no letter or no pay is the mod's fault.
        /// </summary>
        internal static void KeepInStock(Map map, ThingDef def, int count)
        {
            foreach (Thing t in map.listerThings.ThingsOfDef(def))
            {
                if (t.def.useHitPoints) t.HitPoints = t.MaxHitPoints;
                if (t.TryGetComp<CompRottable>() is { } rot) rot.RotProgress = 0f;
            }
            int missing = 2 * count - Commissions.CountOn(map, def);
            if (missing <= 0) return;
            string before = StockReport(map, def);
            Stock(map, def, missing);
            Log.Message($"[LivingWorld:test] commission: stock below twice the order of {count}, topped up: {before} -> {StockReport(map, def)}");
        }

        /// <summary>What counts for an order on the map, and every stack of the goods with what can rule it out (eaten, worn below 90%, stale).</summary>
        internal static string StockReport(Map map, ThingDef def) =>
            $"tick {Find.TickManager.TicksGame} (hour {GenLocalDate.HourOfDay(map)}): {Commissions.CountOn(map, def)} count, stacks [{string.Join(", ", map.listerThings.ThingsOfDef(def).Select(t => $"{t.stackCount} at {t.HitPoints}/{t.MaxHitPoints} hp{(Handover.CanGive(t) ? "" : " no")}{(t.IsForbidden(Faction.OfPlayer) ? "" : " free")}{(t.Position.Fogged(map) ? " fogged" : "")}{(t.Position.Roofed(map) ? " roofed" : "")}"))}]";

        /// <summary>
        /// The end-of-run verdict on the order the run took: the merchant must come back, deliver and be paid. One who was killed on the map
        /// (the run's raids, a berserk pawn or a mad animal fire at whoever is there) cannot deliver: the order must be over (its silver back with the
        /// faction), and the run says it did not judge the delivery.
        /// </summary>
        /// <remarks><paramref name="alive"/> means the pawn is not dead: a merchant who retired, was captured or joined is alive here (their order may be on an heir), so an unpaid return fails.</remarks>
        internal static (string problem, string skip) CommissionVerdict(string name, int visits, bool alive, bool orderOpen, int paid)
        {
            if (visits >= 2 && paid > 0) return (null, null);
            if (alive)
                return (visits < 2 ? $"commission: {name} never came back with the order (visits {visits})"
                    : $"commission: {name} came back but the order was not delivered and paid (paid {paid})", null);
            if (orderOpen) return ($"commission: {name} died and the order is still open", null);
            return (null, $"commission delivery skipped: {name} died before the hand-over");
        }

        /// <summary>A merchant's order: accept it, stock the goods; when they return, hand them over and get paid.</summary>
        private static ThingDef commissionThing;
        private static int commissionCount, commissionPrice;
        private static bool commissionNoTake;

        /// <summary>The merchant's inspect line names the order as the pane words it: what they want to buy, how many, for how much.</summary>
        private static bool InspectNamesOrder(string text)
        {
            if (commissionThing == null) return false;
            string head = "LW_Inspect_Order".Translate(commissionCount, Commissions.LabelFor(commissionThing, commissionCount), "|", commissionPrice).Resolve();
            return text.Contains(head.Substring(0, head.IndexOf('|')));
        }

        private static void CommissionStep()
        {
            Map map = Neighbourhood.Home;
            // Keep the order in stock until the merchant comes, as a colony would.
            if (commissionThing != null && commissionPaid < 0 && map != null) KeepInStock(map, commissionThing, commissionCount);
            ChoiceLetter_Commission l = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Commission>().FirstOrDefault();
            if (l == null) return;
            if (!l.delivery && !commissionTaken)
            {
                // The merchant may stand on the map with the goods in stock: the first choice can then be the sale, so the order is taken by its label.
                string take = "LW_Commission_Accept".Translate(l.price).Resolve();
                DiaOption option = l.Choices.FirstOrDefault(o => !o.disabled && string.Equals(NoticesChecks.DigestChoiceLabel(o), take, StringComparison.OrdinalIgnoreCase));
                if (option == null)
                {
                    if (!commissionNoTake) probeProblems.Add($"commission: the offer letter has no enabled '{take}' choice");
                    commissionNoTake = true;
                    return;
                }
                commissionTaken = true;
                commissionFigure = l.figureId;
                option.action();
                Figure taker = Figures.ById(l.figureId);
                if (taker?.commissionDef != l.thing || taker.commissionCount != l.count || taker.commissionPrice != l.price)
                {
                    probeProblems.Add($"commission: taking the order for {l.count} {l.thing.defName} did not open it");
                    return;
                }
                commissionThing = l.thing;
                commissionCount = l.count;
                commissionPrice = l.price;
                Stock(map, l.thing, l.count);
                Log.Message($"[LivingWorld:test] commission: took the order for {l.count} {l.thing.defName} ({l.price} silver), stocked them");
            }
            else if (l.delivery && commissionPaid < 0)
            {
                // The merchant is on the map: their inspect pane tells their history with the colony.
                if (Figures.ById(l.figureId)?.pawn is Pawn m && m.Spawned)
                {
                    inspectText = m.GetInspectString();
                    Log.Message($"[LivingWorld:test] merchant inspect: {inspectText.Replace("\n", " | ")}");
                }
                int silver = Demands.ColonySilver(map);
                l.Choices.First().action();
                commissionPaid = Demands.ColonySilver(map) - silver;
                Log.Message($"[LivingWorld:test] commission: delivered, paid {commissionPaid} of {l.price}");
            }
        }

        /// <summary>The ruler's audience: accepting the proposal has its effect (pact, war request, new town, gift).</summary>
        private static void AudienceTest(ChoiceLetter_RulerAudience l)
        {
            audienceTested = true;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.StateFor(l.faction);
            Map map = Neighbourhood.Home;
            int requests = comp.warRequests.Count, towns = fs.settlements.Count, silver = Demands.ColonySilver(map);
            l.Choices.First().action();
            comp.RebuildIndexes(seedMissing: false);
            bool ok = l.proposal switch
            {
                AudienceProposal.TradePact => fs.tradePactUntil > Find.TickManager.TicksGame,
                AudienceProposal.MarchWithUs => comp.warRequests.Count > requests,
                AudienceProposal.SettleNearby => fs.settlements.Count > towns,
                _ => Demands.ColonySilver(map) > silver,
            };
            audienceResult = ok ? "ok" : "FAILED";
            Log.Message($"[LivingWorld:test] ruler audience of {l.faction?.Name}: {l.proposal} accepted -> {audienceResult}");
        }

        /// <summary>
        /// A figure takes over a visitor's animal. Vanilla checks both ends of the rope and cleanup on death.
        /// With NPC mounting enabled, check the mounted job, reciprocal reservation and pack stock.
        /// </summary>
        private static void RopeSwapTest()
        {
            ropeResult = CheckRopeSwap();
            Log.Message($"[LivingWorld:test] rope swap: {ropeResult}");
        }

        private static string CheckRopeSwap()
        {
            Map map = Find.AnyPlayerHomeMap;
            if (map == null) return "SKIP: no colony map";
            Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => FactionState.IsSimulated(x) && !x.HostileTo(Faction.OfPlayer) && Bridge.CanSendVisitors(x));
            if (f == null) return "SKIP: no friendly visitor faction";
            bool mounts = ModsConfig.IsActive("memegoddess.giddyup");
            if (mounts)
                mounts = (bool)AccessTools.Field(AccessTools.TypeByName("GiddyUp.ModSettings_GiddyUp"), "caravansEnabled").GetValue(null);
            if (!mounts && Environment.GetEnvironmentVariable("LIVINGWORLD_REQUIRE_GIDDYUP") == "1")
                return "FAILED: Giddy-Up and NPC caravan mounts are required for this profile";
            PawnKindDef chickenKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Chicken");
            if (chickenKind == null) return "SKIP: Chicken pawn kind unavailable";

            AidMark mark = AidMark.Take(map, departedPawns: true);
            Isolation isolation = Isolation.Take(map, new[] { f });
            List<Pawn> mountedFixture = mounts ? new List<Pawn>() : null;
            try
            {
                // ThoughtUtility.Witnessed checks for pawns within 12 cells of the death.
                if (!CellFinder.TryFindRandomCell(map, c => c.Standable(map)
                    && !map.mapPawns.AllPawnsSpawned.Any(p => p.Position.InHorDistOf(c, 12f)), out IntVec3 cell))
                    return "SKIP: no standable cell outside witness range";
                Pawn generated = TestPeople.New(f.RandomPawnKind(), f);
                GenSpawn.Spawn(generated, cell, map);
                if (mounts)
                {
                    mountedFixture.Add(generated);
                    return CheckMountedVisit(map, f, cell, generated, mountedFixture);
                }
                Pawn chicken = TestPeople.New(chickenKind, f);
                GenSpawn.Spawn(chicken, cell, map);
                Lord lord = LordMaker.MakeNewLord(f, new LordJob_VisitColony(f, cell), map, new List<Pawn> { generated, chicken });
                if (generated.roping == null || chicken.roping == null) return "SKIP: visitor or chicken lacks a rope tracker";
                generated.roping.RopePawn(chicken);
                if (chicken.roping.RopedByPawn != generated || !generated.roping.Ropees.Contains(chicken))
                    return "SKIP: the fixture could not rope the chicken to the visitor";
                Pawn figure = TestPeople.New(f.RandomPawnKind(), f);
                // Death can drop gear into existing stacks and mark them forbidden.
                figure.inventory?.DestroyAll();
                figure.equipment?.DestroyAllEquipment();
                Find.WorldPawns.PassToWorld(figure);
                if (!Figures.Swap(lord, generated, figure, asTrader: false)) return "SKIP: swap refused";
                Pawn_RopeTracker replacementRope = figure.roping;
                bool listed = replacementRope?.Ropees.Contains(chicken) == true;
                if (chicken.roping.RopedByPawn != figure || !listed)
                    return $"FAILED (animal held by {chicken.roping.RopedByPawn?.LabelShort ?? "nobody"}, figure lists it: {listed})";

                figure.Kill(null);
                if (!figure.Dead) return "FAILED: the replacement visitor survived the kill";
                Log.Message($"[LivingWorld:test] rope swap: killed fixture pawn {figure.ThingID} (visitor {generated.ThingID}, chicken {chicken.ThingID})");
                if (chicken.Map != map || chicken.Dead || chicken.roping.IsRoped || replacementRope.Ropees.Contains(chicken))
                    return "FAILED: the chicken was not alive, spawned and unroped after the replacement died";
                return "ok";
            }
            finally
            {
                try { mark.Cleanup(map); }
                finally
                {
                    try
                    {
                        if (mountedFixture?.Count > 0) RemoveMountedFixtureData(mountedFixture);
                    }
                    finally
                    {
                        string touched = isolation.Restore();
                        if (touched != null) probeProblems.Add("rope swap isolation: " + touched);
                    }
                }
            }
        }

        private static void RemoveMountedFixtureData(List<Pawn> pawns)
        {
            Type type = AccessTools.TypeByName("GiddyUp.ExtendedDataStorage");
            object storage = AccessTools.Property(type, "Singleton").GetValue(null);
            var store = (IDictionary)AccessTools.Property(type, "ExtendedPawnDataStore").GetValue(storage);
            var mounted = (HashSet<int>)AccessTools.Field(type, "isMounted").GetValue(null);
            foreach (Pawn pawn in pawns)
            {
                store.Remove(pawn.thingIDNumber);
                mounted.Remove(pawn.thingIDNumber);
            }
        }

        private static Pawn_JobTracker deferredMountTracker;
        private static int deferredMountOrders;

        private static bool DeferMountedOrder(Pawn_JobTracker __instance, Job job, JobTag? tag, ref bool __result)
        {
            if (__instance != deferredMountTracker || job.def.defName != "Mounted") return true;
            __instance.jobQueue.EnqueueLast(job, tag);
            deferredMountOrders++;
            __result = true;
            return false;
        }

        private static string CheckMountedVisit(Map map, Faction faction, IntVec3 cell, Pawn generated, List<Pawn> fixture)
        {
            Type utility = AccessTools.TypeByName("GiddyUp.MountUtility");
            object instant = Enum.Parse(utility.GetNestedType("GiveJobMethod"), "Instant");
            var goMount = AccessTools.Method(utility, "GoMount");
            var dismount = AccessTools.Method(utility, "Dismount");
            var getData = AccessTools.Method(AccessTools.TypeByName("GiddyUp.StorageUtility"), "GetExtendedPawnData");
            var isMounted = AccessTools.Method(getData.DeclaringType, "IsMounted", new[] { typeof(Thing) });
            Type data = getData.ReturnType;
            object Data(Pawn pawn) => getData.Invoke(null, new object[] { pawn });
            Pawn Link(Pawn pawn, string name) => (Pawn)AccessTools.Property(data, name).GetValue(Data(pawn));
            void SetLink(Pawn pawn, string name, Pawn value) => AccessTools.Property(data, name).SetValue(Data(pawn), value);
            bool Mounted(Pawn pawn) => (bool)isMounted.Invoke(null, new object[] { pawn });
            void Mount(Pawn rider, Pawn animal) => goMount.Invoke(null, new object[] { rider, animal, instant, null, null });
            Pawn NewPawn(PawnKindDef kind, bool spawn)
            {
                Pawn pawn = TestPeople.New(kind, faction);
                fixture.Add(pawn);
                if (spawn) GenSpawn.Spawn(pawn, cell, map);
                else Find.WorldPawns.PassToWorld(pawn);
                return pawn;
            }

            Pawn mount = NewPawn(DefDatabase<PawnKindDef>.GetNamed("Muffalo"), spawn: true);
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = 37;
            if (!mount.inventory.innerContainer.TryAdd(silver, canMergeWithExistingStacks: false))
                return "FAILED: could not load the visitor's mount";
            Mount(generated, mount);
            Lord lord = LordMaker.MakeNewLord(faction, new LordJob_VisitColony(faction, cell), map, new List<Pawn> { generated, mount });
            bool JobTargets(Pawn pawn) => mount.CurJobDef?.defName == "Mounted" && mount.CurJob.targetA.Pawn == pawn;
            if (!JobTargets(generated) || !Mounted(generated) || Link(generated, "ReservedMount") != mount
                || Link(mount, "ReservedBy") != generated || Link(mount, "Rider") != generated)
                return "FAILED: fixture could not mount the generated visitor";

            Pawn figure = NewPawn(faction.RandomPawnKind(), spawn: false);
            Pawn spare = NewPawn(mount.kindDef, spawn: true);
            SetLink(figure, "ReservedMount", spare);
            SetLink(spare, "ReservedBy", figure);
            int rosterCount = lord.numPawnsEverGained;
            if (Figures.Swap(lord, generated, figure, asTrader: false))
                return "FAILED: swap accepted a replacement with a live reservation";
            if (!Find.WorldPawns.Contains(figure) || lord.numPawnsEverGained != rosterCount || generated.GetLord() != lord
                || !JobTargets(generated) || Link(mount, "ReservedBy") != generated || Link(figure, "ReservedMount") != spare
                || Link(spare, "ReservedBy") != figure)
                return "FAILED: the refused swap changed the roster or the reservations";
            SetLink(figure, "ReservedMount", null);
            SetLink(spare, "ReservedBy", null);

            // Force the ordered job to defer after Giddy-Up has written the new links.
            var order = AccessTools.Method(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.TryTakeOrderedJob));
            var hook = new Harmony("urekd.livingworld.test.mount-defer");
            var defer = new HarmonyMethod(typeof(BridgeChecks), nameof(DeferMountedOrder));
            JobDef waitDef = DefDatabase<JobDef>.GetNamed("WaitForRider");
            Job waitBefore = JobMaker.MakeJob(waitDef, generated);
            Job unrelated = JobMaker.MakeJob(JobDefOf.Wait, 30);
            Job waitAfter = JobMaker.MakeJob(waitDef, generated);
            mount.jobs.jobQueue.EnqueueLast(waitBefore, JobTag.Misc);
            mount.jobs.jobQueue.EnqueueLast(unrelated, JobTag.Idle);
            mount.jobs.jobQueue.EnqueueLast(waitAfter);
            bool deferred;
            try
            {
                hook.Patch(order, prefix: defer);
                deferredMountTracker = mount.jobs;
                deferredMountOrders = 0;
                bool swapped = Figures.Swap(lord, generated, figure, asTrader: false);
                JobQueue queue = mount.jobs.jobQueue;
                deferred = !swapped && deferredMountOrders > 0
                    && generated.Spawned && generated.GetLord() == lord && lord.numPawnsEverGained == rosterCount
                    && !figure.Spawned && Find.WorldPawns.Contains(figure)
                    && JobTargets(generated) && Mounted(generated) && !Mounted(figure)
                    && Link(generated, "Mount") == mount && Link(generated, "ReservedMount") == mount
                    && Link(mount, "Rider") == generated && Link(mount, "ReservedBy") == generated
                    && Link(figure, "Mount") == null && Link(figure, "ReservedMount") == null
                    && mount.inventory.innerContainer.Contains(silver) && silver.stackCount == 37
                    && queue.Count == 3 && queue[0].job == waitBefore && queue[0].tag == JobTag.Misc
                    && queue[1].job == unrelated && queue[1].tag == JobTag.Idle && queue[2].job == waitAfter;
            }
            finally
            {
                deferredMountTracker = null;
                hook.Unpatch(order, HarmonyPatchType.Prefix, hook.Id);
            }
            Log.Message($"[LivingWorld:test] Giddy-Up deferred mounted job: {(deferred ? "ok" : "FAILED")}");

            Pawn queuedRider = NewPawn(faction.RandomPawnKind(), spawn: true);
            Pawn queuedMount = NewPawn(mount.kindDef, spawn: true);
            Pawn queuedFigure = NewPawn(faction.RandomPawnKind(), spawn: false);
            Lord queuedLord = LordMaker.MakeNewLord(faction, new LordJob_VisitColony(faction, cell), map, new List<Pawn> { queuedRider, queuedMount });
            int queuedRoster = queuedLord.numPawnsEverGained;
            var apparel = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Apparel_BasicShirt"), ThingDefOf.Cloth);
            var removal = JobMaker.MakeJob(JobDefOf.RemoveApparel, apparel);
            var pending = JobMaker.MakeJob(DefDatabase<JobDef>.GetNamed("Mounted"), queuedRider);
            bool QueueIntact() => queuedMount.CurJob == removal && queuedMount.jobs.jobQueue.Count == 1
                && queuedMount.jobs.jobQueue[0].job == pending && queuedMount.jobs.jobQueue[0].tag == JobTag.Misc
                && pending.targetA.Pawn == queuedRider;
            bool SwapRefused() => QueueIntact() && !Figures.Swap(queuedLord, queuedRider, queuedFigure, asTrader: false)
                && queuedRider.Spawned && queuedRider.GetLord() == queuedLord && queuedLord.numPawnsEverGained == queuedRoster
                && !queuedFigure.Spawned && Find.WorldPawns.Contains(queuedFigure) && QueueIntact();
            bool queued, outsideRoster;
            var bindings = AccessTools.Field(typeof(GiddyUpCompat), "api");
            object originalBindings = bindings.GetValue(null);
            try
            {
                queuedMount.jobs.StartJob(removal, JobCondition.InterruptForced);
                queuedMount.jobs.jobQueue.EnqueueLast(pending, JobTag.Misc);
                bindings.SetValue(null, null);
                queued = SwapRefused();
                queuedLord.RemovePawn(queuedMount);
                outsideRoster = queued && queuedMount.Map == map && queuedMount.Spawned
                    && !queuedLord.ownedPawns.Contains(queuedMount) && SwapRefused();
            }
            finally
            {
                bindings.SetValue(null, originalBindings);
                if (queuedMount.CurJob == removal) queuedMount.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
                apparel.Destroy();
            }
            Log.Message($"[LivingWorld:test] Giddy-Up Mounted queued behind RemoveApparel with missing bindings: {(queued ? "ok" : "FAILED")}");
            Log.Message($"[LivingWorld:test] Giddy-Up Mounted queued outside the lord with missing bindings: {(outsideRoster ? "ok" : "FAILED")}");

            SetLink(spare, "ReservedBy", generated);
            bool outsideLink = spare.Map == map && spare.Spawned && !lord.ownedPawns.Contains(spare)
                && !Figures.Swap(lord, generated, figure, asTrader: false)
                && generated.Spawned && generated.GetLord() == lord && lord.numPawnsEverGained == rosterCount
                && !figure.Spawned && Find.WorldPawns.Contains(figure) && JobTargets(generated)
                && Link(mount, "ReservedBy") == generated && Link(spare, "ReservedBy") == generated;
            SetLink(spare, "ReservedBy", null);
            Log.Message($"[LivingWorld:test] Giddy-Up reservation targeting the rider from outside the lord: {(outsideLink ? "ok" : "FAILED")}");
            if (!deferred || !queued || !outsideRoster || !outsideLink) return "FAILED: Giddy-Up mount refusal checks";

            if (!Figures.Swap(lord, generated, figure, asTrader: false)) return "FAILED: mounted visitor swap refused";
            if (!JobTargets(figure) || !Mounted(figure) || Mounted(generated)
                || Link(figure, "Mount") != mount || Link(figure, "ReservedMount") != mount
                || Link(mount, "ReservedBy") != figure || Link(mount, "Rider") != figure
                || Link(generated, "Mount") != null || Link(generated, "ReservedMount") != null)
                return $"FAILED: mount still targets {mount.CurJob?.targetA.Pawn?.ThingID ?? "nobody"} after replacing {generated.ThingID} with {figure.ThingID}";
            if (mount.Map != map || mount.GetLord() != lord || !mount.inventory.innerContainer.Contains(silver) || silver.stackCount != 37)
                return "FAILED: the replacement visitor lost the mount or its stock";
            if (mount.jobs.jobQueue.Count != 1 || mount.jobs.jobQueue[0].job != unrelated || mount.jobs.jobQueue[0].tag != JobTag.Idle)
                return "FAILED: the successful swap changed unrelated queued work";
            mount.jobs.ClearQueuedJobs();

            dismount.Invoke(null, new object[] { figure, mount, Data(figure), false, default(IntVec3), false, false });
            mount.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced, startNewJob: false);
            var wait = JobMaker.MakeJob(waitDef, figure);
            mount.jobs.jobQueue.EnqueueLast(wait);
            Pawn next = NewPawn(faction.RandomPawnKind(), spawn: false);
            if (!Figures.Swap(lord, figure, next, asTrader: false) || Link(next, "ReservedMount") != mount
                || Link(mount, "ReservedBy") != next || Link(mount, "Rider") != null
                || Link(figure, "ReservedMount") != null || Mounted(next) || mount.jobs.jobQueue.Count != 0
                || lord.numPawnsEverGained != rosterCount)
                return "FAILED: parked mount reservation or queued job was not handed off";
            dismount.Invoke(null, new object[] { next, mount, Data(next), true, default(IntVec3), false, false });
            Log.Message($"[LivingWorld:test] mounted visitor: {mount.ThingID} and its stock passed from {generated.ThingID} to {figure.ThingID}, then parked for {next.ThingID}");
            return "ok";
        }

        // ---- Raid retry (specs/raid-retry.md, rev 2) ----

        /// <summary>Test arrival mode that never finds a spawn spot, like a colony walled in at the map's edge.</summary>
        public class PawnsArrivalModeWorker_NoSpot : PawnsArrivalModeWorker
        {
            public override void Arrive(List<Pawn> pawns, IncidentParms parms) { }

            public override bool TryResolveRaidSpawnCenter(IncidentParms parms) => false;
        }

        /// <summary>The bridge's counters, put back after a test so its war bands never count for the run's own checks.</summary>
        private readonly struct BridgeStats
        {
            private readonly int bands, arrived, retries, noWayIn, noPawns, turnedBack, merchants, tradesArrived, returns;
            private readonly Dictionary<string, int> messages;

            private BridgeStats(int bands, int arrived, int retries, int noWayIn, int noPawns, int turnedBack, int merchants, int tradesArrived, int returns, Dictionary<string, int> messages)
            {
                this.merchants = merchants;
                this.tradesArrived = tradesArrived;
                this.returns = returns;
                this.bands = bands;
                this.arrived = arrived;
                this.retries = retries;
                this.noWayIn = noWayIn;
                this.noPawns = noPawns;
                this.turnedBack = turnedBack;
                this.messages = messages;
            }

            public static BridgeStats Take() => new BridgeStats(Bridge.StatWarBands, Bridge.StatRaidsArrived, Bridge.StatRaidRetries, Bridge.StatRaidNoWayIn,
                Bridge.StatRaidNoPawns, Bridge.StatWarBandsTurnedBack, Bridge.StatMerchants, Bridge.StatTradesArrived, Bridge.StatReturns, new Dictionary<string, int>(Bridge.StatTurnBackMessages));

            /// <summary>Every counter this restores is what it was when <paramref name="then"/> was taken (after a <see cref="Restore"/>: a counter it forgot shows).</summary>
            public bool Same(BridgeStats then) =>
                bands == then.bands && arrived == then.arrived && retries == then.retries && noWayIn == then.noWayIn && noPawns == then.noPawns && turnedBack == then.turnedBack
                && merchants == then.merchants && tradesArrived == then.tradesArrived && returns == then.returns
                && messages.Count == then.messages.Count && messages.All(m => then.messages.TryGetValue(m.Key, out int n) && n == m.Value);

            public int Arrived => Bridge.StatRaidsArrived - arrived;
            public int Retries => Bridge.StatRaidRetries - retries;
            public int NoWayIn => Bridge.StatRaidNoWayIn - noWayIn;
            public int NoPawns => Bridge.StatRaidNoPawns - noPawns;
            public int Message(string key) => (Bridge.StatTurnBackMessages.TryGetValue(key, out int now) ? now : 0) - (messages.TryGetValue(key, out int then) ? then : 0);

            public void Restore()
            {
                Bridge.StatWarBands = bands;
                Bridge.StatRaidsArrived = arrived;
                Bridge.StatRaidRetries = retries;
                Bridge.StatRaidNoWayIn = noWayIn;
                Bridge.StatRaidNoPawns = noPawns;
                Bridge.StatWarBandsTurnedBack = turnedBack;
                Bridge.StatMerchants = merchants;
                Bridge.StatTradesArrived = tradesArrived;
                Bridge.StatReturns = returns;
                Bridge.StatTurnBackMessages.Clear();
                foreach (KeyValuePair<string, int> m in messages) Bridge.StatTurnBackMessages[m.Key] = m.Value;
            }
        }

        /// <summary>Puts the bridge's counters back to <paramref name="at"/> and says so in <paramref name="problems"/> when one is not (a counter <see cref="BridgeStats.Restore"/> forgot).</summary>
        private static void CloseCounters(BridgeStats at, List<string> problems, string half)
        {
            at.Restore();
            if (!BridgeStats.Take().Same(at)) problems.Add($"{half}: the bridge counters were not all put back");
        }

        /// <summary>What the spec asks of the retry: a failed generation is rolled again this many times (the code's own constant is not
        /// used here, or a code that rolls less would be judged by what it does).</summary>
        private const int SpecRerolls = 2;

        private static readonly System.Reflection.FieldInfo LiveMessagesField = AccessTools.Field(typeof(Messages), "liveMessages");

        // Goodwill changes append to vanilla's history and can evict older records at the per-event cap.
        private static Action IsolateFactionHistory()
        {
            HistoryEventsManager manager = Find.HistoryEventsManager;
            var historyField = AccessTools.DeclaredField(typeof(HistoryEventsManager), "eventsAffectingFaction");
            if (historyField?.GetValue(manager) is not IDictionary history)
                throw new InvalidOperationException("faction goodwill history is unavailable");

            var copy = (IDictionary)Activator.CreateInstance(history.GetType());
            Type mapType = history.GetType().GetGenericArguments()[1];
            Type recordType = mapType.GetGenericArguments()[1];
            var valuesField = AccessTools.DeclaredField(mapType, "values");
            var ticksField = AccessTools.DeclaredField(recordType, "ticksGame");
            var goodwillField = AccessTools.DeclaredField(recordType, "customGoodwill");
            if (valuesField == null || ticksField == null || goodwillField == null)
                throw new InvalidOperationException("faction goodwill history records are unavailable");

            foreach (DictionaryEntry entry in history)
            {
                object map = Activator.CreateInstance(mapType);
                var records = (IList)valuesField.GetValue(entry.Value);
                var cloned = (IList)valuesField.GetValue(map);
                for (int i = 0; i < records.Count; i++)
                {
                    object record = records[i]; // Boxing copies the history record, whose lists need their own copies.
                    if (ticksField.GetValue(record) is List<int> ticks)
                        ticksField.SetValue(record, new List<int>(ticks));
                    if (goodwillField.GetValue(record) is List<int> goodwill)
                        goodwillField.SetValue(record, new List<int>(goodwill));
                    cloned[i] = record;
                }
                copy.Add(entry.Key, map);
            }
            historyField.SetValue(manager, copy);
            return () => historyField.SetValue(manager, history);
        }

        /// <summary>
        /// What the retry tests' war bands and raids touch, and what is put back afterwards: the registered figures (figures are off while
        /// the tests run, so none is registered or swapped into a test band; the list is compared and restored), the chronicle entries,
        /// letters (stack and archive), live messages and their archive entries, raid count, last raid faction and garrisons the tests
        /// added or changed, and the random stream (fixed while they run: the same draws on every run of a world, nothing taken from the
        /// run's own). Pawn generation returns fresh, unrelated pawns meanwhile (<see cref="Patch_PawnGenerator_FreshUnrelated"/>), and
        /// afterwards it is checked that no world pawn that existed before was removed and none gained a relation. Not restored: the
        /// bridge's counters (<see cref="BridgeStats"/> does that) and anything else a test raid's
        /// arrival or lord touches on the map (the raiders themselves are destroyed).
        /// </summary>
        internal sealed class Isolation
        {
            private readonly bool figuresSetting;
            private readonly List<Figure> figures;
            private readonly ChronicleLog.State chronicle;
            private readonly int raids;
            private readonly HashSet<Letter> letters;
            private readonly List<IArchivable> archive;
            private readonly List<Message> messages;
            private readonly Map map;
            private readonly Faction lastRaidFaction;
            private readonly List<(CompSettlementLife life, float garrison)> garrisons = new List<(CompSettlementLife, float)>();
            private readonly Dictionary<Pawn, int> relations = new Dictionary<Pawn, int>();
            private readonly List<Pawn> worldPawns;
            private readonly Action restoreFactionHistory;
            private IDisposable fresh;

            private Isolation(Map map, IEnumerable<Faction> factions)
            {
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                this.map = map;
                figuresSetting = LivingWorldMod.Settings.figures;
                figures = comp.figures.ToList();
                chronicle = comp.chronicle.Snapshot();
                raids = Find.StoryWatcher.statsRecord.numRaidsEnemy;
                lastRaidFaction = map.StoryState.lastRaidFaction;
                letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                archive = Find.Archive.ArchivablesListForReading.ToList();
                messages = (LiveMessagesField?.GetValue(null) as List<Message>)?.ToList();
                foreach (Faction f in factions)
                    foreach (CompSettlementLife s in comp.StateFor(f)?.settlements ?? new List<CompSettlementLife>())
                        garrisons.Add((s, s.garrison));
                worldPawns = Find.WorldPawns.AllPawnsAlive.ToList();
                foreach (Pawn pawn in worldPawns.Concat(map.mapPawns.FreeColonists))
                    if (pawn.relations != null) relations[pawn] = pawn.relations.DirectRelations.Count;
                restoreFactionHistory = IsolateFactionHistory();
            }

            public static Isolation Take(Map map, IEnumerable<Faction> factions)
            {
                var iso = new Isolation(map, factions);
                iso.fresh = FreshUnrelatedLease();
                LivingWorldMod.Settings.figures = false;
                Rand.PushState(0x52414944);
                return iso;
            }

            /// <summary>Puts everything back; says so if a figure, a world pawn or a relation was touched all the same.</summary>
            public string Restore()
            {
                Rand.PopState();
                fresh.Dispose();
                restoreFactionHistory();
                LivingWorldMod.Settings.figures = figuresSetting;
                LivingWorldComponent comp = LivingWorldComponent.Instance;
                var problems = new List<string>();
                if (!comp.figures.SequenceEqual(figures)) problems.Add("the test war bands changed the registered figures");
                comp.figures.Clear();
                comp.figures.AddRange(figures);
                comp.chronicle.Restore(chronicle);
                foreach (Letter l in Find.LetterStack.LettersListForReading.ToList())
                    if (!letters.Contains(l)) Find.LetterStack.RemoveLetter(l);
                // Messages first: a message is exempt from the archive's culling while it is live, so the archive is rebuilt with the live list back.
                if (messages != null && LiveMessagesField.GetValue(null) is List<Message> live)
                {
                    live.Clear();
                    live.AddRange(messages);
                }
                else problems.Add("the live messages could not be restored");
                RestoreArchive();
                Find.StoryWatcher.statsRecord.numRaidsEnemy = raids;
                map.StoryState.lastRaidFaction = lastRaidFaction;
                foreach ((CompSettlementLife life, float garrison) in garrisons) life.garrison = garrison;
                Pawn removed = worldPawns.FirstOrDefault(p => p.Destroyed || !Find.WorldPawns.Contains(p));
                if (removed != null) problems.Add($"a world pawn of before ({removed.LabelShort}) was removed or destroyed");
                Pawn related = relations.Where(r => r.Key.relations != null && r.Key.relations.DirectRelations.Count > r.Value).Select(r => r.Key).FirstOrDefault();
                if (related != null) problems.Add($"{related.LabelShort} gained a relation");
                if (!Find.Archive.ArchivablesListForReading.SequenceEqual(archive)) problems.Add("the archive was not restored as it was");
                if (messages != null && LiveMessagesField.GetValue(null) is List<Message> after && !after.SequenceEqual(messages)) problems.Add("the live messages were not restored as they were");
                return problems.Count == 0 ? null : string.Join("; ", problems);
            }

            /// <summary>The archive as it was: the test's letters and messages out, and whatever their entries culled back in. The snapshot
            /// goes back into the list as it is (<c>Archive.Add</c> would cull again, and the snapshot may be over the limit already).</summary>
            private void RestoreArchive()
            {
                var before = new HashSet<IArchivable>(archive);
                List<IArchivable> list = Find.Archive.ArchivablesListForReading;
                foreach (IArchivable a in list.ToList())
                    if (!before.Contains(a)) Find.Archive.Remove(a);
                list.Clear();
                list.AddRange(archive);
            }
        }

        private static readonly List<WorldParty> testBands = new List<WorldParty>();

        private static void RetryResult(string name, string result)
        {
            Log.Message($"[LivingWorld:test] raid retry, {name}: {result}");
            if (result != "ok" && !result.StartsWith("ok ", StringComparison.Ordinal))
                retryProblems.Add($"raid retry, {name}: {result}");
        }

        /// <summary>One case: a throw is that case's failure (the others still run), and what it queued or left on the map goes.</summary>
        private static void Case(Map map, string name, System.Action run)
        {
            try
            {
                run();
            }
            catch (System.Exception e)
            {
                RetryResult(name, "FAILED, threw " + e);
            }
            finally
            {
                Bridge.TestRaidFaults.Clear();
                foreach (WorldParty band in testBands) RetireBand(map, band);
                testBands.Clear();
            }
        }

        /// <summary>
        /// A war band as the storyteller sends one (not forced), through the bridge's own dispatch: a refusal leaves nothing behind (the
        /// raid must not happen the vanilla way). Null if none set out.
        /// </summary>
        private static WorldParty DispatchBand(Map map, Faction enemy, float points, PawnsArrivalModeDef arrival, int? seed, int? sourceId = null)
        {
            IncidentParms raid = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            raid.faction = enemy;
            raid.points = points;
            raid.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            raid.raidArrivalMode = arrival;
            raid.pawnGroupMakerSeed = seed;
            if (sourceId.HasValue) Bridge.PreferredSource[enemy.loadID] = sourceId.Value;
            bool dispatched = Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, raid);
            Bridge.PreferredSource.Remove(enemy.loadID);
            WorldParty band = dispatched ? WorldParty.All.FirstOrDefault(x => RaidBands.Is(x.kind) && x.deferredParms == raid) : null;
            if (band != null) testBands.Add(band);
            return band;
        }

        /// <summary>The raiders a test band brought leave again at once (they must not decide the colony's fate; they are plain generated
        /// pawns, the figures being off), and its strength goes home. Does nothing for a band already retired.</summary>
        internal static int RetireBand(Map map, WorldParty band)
        {
            if (band.Destroyed) return 0;
            int raiders = 0;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (Lord lord in map.lordManager.lords.ToList())
            {
                if (Bridge.ContextOf(lord)?.partyId != band.ID) continue;
                foreach (Pawn pawn in lord.ownedPawns.ToList())
                {
                    raiders++;
                    pawn.Destroy();
                }
                if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
            comp.contexts.RemoveAll(c => c.partyId == band.ID);
            CompSettlementLife life = band.Origin?.GetComponent<CompSettlementLife>();
            if (life != null && life.initialized) life.garrison += band.strengthPaid;
            band.Disband();
            return raiders;
        }

        private static string Trace(IEnumerable<Bridge.RaidAttempt> attempts) =>
            string.Join(", ", attempts.Select(a => $"{a.arrival} {a.points:F0}->{a.pointsAfter:F0} seed={(a.seed.HasValue ? a.seed.ToString() : "none")} {a.result}"));

        /// <summary>The first seed whose group maker draw yields nobody at the points the raid will have after vanilla adjusted them, or null.</summary>
        private static int? FindEmptyGroupSeed(Map map, Faction enemy, float rawPoints, PawnsArrivalModeDef arrival, out float adjusted)
        {
            adjusted = IncidentWorker_Raid.AdjustedRaidPoints(rawPoints, arrival, RaidStrategyDefOf.ImmediateAttack, enemy, PawnGroupKindDefOf.Combat, map);
            // Vanilla logs an error when no maker can field anyone at all: that is another failure, not this one.
            if (!PawnGroupMakerUtility.CanGenerateAnyNormalGroup(enemy, adjusted)) return null;
            var parms = new IncidentParms { target = map, faction = enemy, points = adjusted, raidStrategy = RaidStrategyDefOf.ImmediateAttack, raidArrivalMode = arrival };
            for (int seed = 1; seed <= 600; seed++)
            {
                parms.pawnGroupMakerSeed = seed;
                PawnGroupMakerParms groupParms = IncidentParmsUtility.GetDefaultPawnGroupMakerParms(PawnGroupKindDefOf.Combat, parms);
                if (!PawnGroupMakerUtility.GeneratePawnKindsExample(groupParms).Any()) return seed;
            }
            return null;
        }

        /// <summary>
        /// The war band's raid retry, case by case (normal, bridge). Each runs synchronously on its own war band(s); the bridge's counters and
        /// everything else the bands touch are put back afterwards (see <see cref="Isolation"/>), so only the run's own raids are judged by the
        /// final checks and the rest of the plan is the plan it would have been. A case that cannot demonstrate coverage reports a skip
        /// with the reason and blocks the plan from passing.
        /// </summary>
        private static void RaidRetryTests()
        {
            retryTested = true;
            Map map = Find.AnyPlayerHomeMap;
            string missing = map == null ? "no colony map"
                : !LivingWorldMod.Settings.raidsAsWarBands ? "war bands are disabled"
                : !Bridge.RaidWorkerSwapped ? "the bridge raid worker is unavailable" : null;
            if (missing != null)
            {
                RetryResult("suite", "SKIP: " + missing);
                return;
            }
            List<Faction> enemies = Find.FactionManager.AllFactionsListForReading
                .Where(f => FactionState.IsSimulated(f) && f.HostileTo(Faction.OfPlayer) && !LivingWorldComponent.Instance.TributeTruce(f) && LivingWorldComponent.Instance.StateFor(f)?.settlements.Any(s => s.Active) == true)
                .OrderBy(f => Bridge.NearestSettlement(f, map.Tile) is Settlement s ? Find.WorldGrid.ApproxDistanceInTiles(s.Tile, map.Tile) : 9999f).ToList();
            if (enemies.Count == 0)
            {
                RetryResult("suite", "SKIP: no hostile faction with an active town");
                return;
            }
            // The run's forced first failure belongs to the run's own first war band, not to these.
            bool forced = Bridge.TestFailNextRaid;
            Bridge.TestFailNextRaid = false;
            BridgeStats stats = BridgeStats.Take();
            Isolation isolation = Isolation.Take(map, enemies);
            stagedRaids = true;
            try
            {
                Case(map, "seeded regression", () => SeededRegression(map, enemies));
                Case(map, "edge cell cache", () => EdgeCellCacheKept(map));
                Settlement source = enemies.Where(Bridge.PartiesAllowed).Select(f => Bridge.PickSource(f, map.Tile, needStrength: true)).FirstOrDefault(s => s != null);
                if (source == null)
                {
                    RetryResult("held back", "SKIP: no war band could set out");
                    RetryResult("no way in", "SKIP: no war band could set out");
                }
                else
                {
                    Case(map, "held back", () => AllRollsFail(map, source));
                    Case(map, "no way in", () => NoWayInControl(map, source.Faction));
                }
                if (AutoTest.Plan == "bridge") Case(map, "unmarched letters", () => UnmarchedLetters(map, source?.Faction));
            }
            finally
            {
                stagedRaids = false;
                Bridge.TestRaidFaults.Clear();
                // A raid that came without the generation patch seeing a request means the patch never applied, and the check below proves nothing.
                int seen = Patch_PawnGenerator_FreshUnrelated.Seen;
                string touched = isolation.Restore();
                if (stats.Arrived > 0 && seen == 0) touched = "the fresh-pawn patch never saw a request" + (touched != null ? "; " + touched : "");
                if (touched != null) RetryResult("isolation", "FAILED, " + touched);
                stats.Restore();
                Bridge.TestFailNextRaid = forced;
            }
        }

        private static readonly System.Reflection.FieldInfo EdgeCellsField = AccessTools.Field(typeof(CellFinder), "mapEdgeCells");
        private static readonly System.Reflection.FieldInfo EdgeCellsSizeField = AccessTools.Field(typeof(CellFinder), "mapEdgeCellsSize");

        /// <summary>
        /// The spawn spot probe leaves <c>CellFinder</c>'s edge cell cache as it found it: the list (same reference, same order) and the map
        /// size it was built for. The search is forced onto the cache (its first 100 draws are refused), with a cache built for another
        /// size (rebuilt by the search), one for this size (shuffled in place) and none, each leaving normally and by a throw. Without the
        /// size put back, a list of another map's cells would stay under this map's size.
        /// </summary>
        private static void EdgeCellCacheKept(Map map)
        {
            if (EdgeCellsField == null || EdgeCellsSizeField == null)
            {
                RetryResult("edge cell cache", "SKIP: CellFinder's cache fields were not found");
                return;
            }
            object gameList = EdgeCellsField.GetValue(null);
            object gameSize = EdgeCellsSizeField.GetValue(null);
            try
            {
                var elsewhere = new IntVec3(map.Size.x + 1, 0, map.Size.z + 1);
                var cases = new (string name, bool cached, IntVec3 size)[] { ("another size", true, elsewhere), ("this size", true, map.Size), ("no cache", false, elsewhere) };
                var problems = new List<string>();
                foreach ((string name, bool cached, IntVec3 size) in cases)
                    foreach (bool throws in new[] { false, true })
                    {
                        var list = cached ? Enumerable.Range(0, 8).Select(i => new IntVec3(i, 0, 1)).ToList() : null;
                        List<IntVec3> order = list?.ToList();
                        EdgeCellsField.SetValue(null, list);
                        EdgeCellsSizeField.SetValue(null, size);
                        int calls = 0;
                        try
                        {
                            Bridge.KeepingEdgeCells(() =>
                            {
                                CellFinder.TryFindRandomEdgeCellWith(c => ++calls > 100, map, 0f, out _);
                                if (throws) throw new System.InvalidOperationException("test");
                                return true;
                            });
                        }
                        catch (System.InvalidOperationException) when (throws) { }
                        string label = name + (throws ? ", thrown" : "");
                        if (calls <= 100) problems.Add($"{label}: the search never reached the cache, nothing was tested");
                        else if (!ReferenceEquals(EdgeCellsField.GetValue(null), list)) problems.Add($"{label}: the list is not the one from before");
                        else if (!((IntVec3)EdgeCellsSizeField.GetValue(null)).Equals(size)) problems.Add($"{label}: the size is {EdgeCellsSizeField.GetValue(null)}, not {size}");
                        else if (list != null && !list.SequenceEqual(order)) problems.Add($"{label}: the list is in another order");
                    }
                RetryResult("edge cell cache", problems.Count == 0 ? "ok" : "FAILED, " + string.Join("; ", problems));
            }
            finally
            {
                EdgeCellsField.SetValue(null, gameList);
                EdgeCellsSizeField.SetValue(null, gameSize);
            }
        }

        /// <summary>
        /// The flake: a group maker that yields nobody at the band's points (Core's Pirate has a snipers-only one, 110 per pawn, while a
        /// pawn may take only about a third of 270 points) fails the raid silently. The seed picks that maker. Before the fix the retry
        /// kept the seed (the same maker again, whatever the arrival: every drop mode leaves enough points for it to stay a candidate) and
        /// compounded the adjusted points, so it failed too; now the second attempt starts from the raw points with the seed cleared.
        /// Also checks that the retry starts from the raw points (EdgeWalkInGroups takes a tenth off the points of every attempt).
        /// The re-rolls are free draws of vanilla's: if every one of them comes up empty anyway (about 0.3 %), correct code ends the same
        /// way. That skips the case and blocks a passing verdict. A retry that keeps the seed, changes the arrival or gives up early fails the case.
        /// </summary>
        private static void SeededRegression(Map map, List<Faction> enemies)
        {
            const float points = 300f;
            Faction enemy = null;
            int? seed = null;
            float adjusted = 0f;
            bool anyEmptyMaker = false;
            foreach (Faction f in enemies)
            {
                seed = FindEmptyGroupSeed(map, f, points, PawnsArrivalModeDefOf.EdgeWalkInGroups, out adjusted);
                if (!seed.HasValue) continue;
                anyEmptyMaker = true;
                // The first enemy with such a maker that can also send a band: the nearest may be at its limit of parties.
                if (!Bridge.PartiesAllowed(f) || Bridge.PickSource(f, map.Tile, needStrength: true) == null) continue;
                enemy = f;
                break;
            }
            if (enemy == null)
            {
                string why = anyEmptyMaker ? "no war band could set out" : "no hostile faction has a group maker that yields nobody at these points";
                RetryResult("seeded regression", "SKIP: " + why);
                RetryResult("points restored", "SKIP: " + why);
                return;
            }
            WorldParty band = DispatchBand(map, enemy, points, PawnsArrivalModeDefOf.EdgeWalkInGroups, seed);
            if (band == null)
            {
                RetryResult("seeded regression", "SKIP: the war band did not set out");
                RetryResult("points restored", "SKIP: the war band did not set out");
                return;
            }
            Bridge.RaidAttempts.Clear();
            bool ok = Bridge.ExecuteDeferred(band, ContextKind.Raid, out DeferredOutcome outcome);
            List<Bridge.RaidAttempt> attempts = Bridge.RaidAttempts.ToList();
            int raiders = RetireBand(map, band);
            string trace = Trace(attempts);
            string header = $"{enemy.Name} seed {seed} (adjusted {adjusted:F0})";
            if (attempts.Count == 0 || attempts[0].result == DeferredOutcome.Done)
            {
                // The draw did not repeat (an age restriction changed the points): nothing was reproduced, which is said, not passed.
                RetryResult("seeded regression", $"SKIP: the first attempt did not fail ({header}: {trace})");
                RetryResult("points restored", "SKIP: the first attempt did not fail");
                return;
            }
            Bridge.RaidAttempt first = attempts[0];
            List<Bridge.RaidAttempt> later = attempts.Skip(1).ToList();
            string detail = $"({header}: {trace}; {raiders} raiders)";
            string regression;
            if (first.result != DeferredOutcome.NoPawns) regression = $"FAILED, the seeded attempt ended {first.result}, not NoPawns {detail}";
            else if (later.Count == 0) regression = $"FAILED, the raid was not rolled again after nobody came out: {outcome} {detail}";
            else if (later.Any(a => a.seed.HasValue)) regression = $"FAILED, a retry kept the group seed {detail}";
            else if (later.Any(a => a.arrival != first.arrival)) regression = $"FAILED, a retry changed the arrival {detail}";
            else if (later[later.Count - 1].result != DeferredOutcome.Done)
                regression = attempts.Count == 1 + SpecRerolls && later.All(a => a.result == DeferredOutcome.NoPawns)
                    ? $"SKIP: every re-roll drew the empty maker too (chance, about 0.3 %) {detail}"
                    : $"FAILED, the raid did not come: {outcome} after {attempts.Count} attempts, the spec rolls up to {1 + SpecRerolls} times {detail}";
            else if (!ok || outcome != DeferredOutcome.Done) regression = $"FAILED, the last attempt came but the outcome is {outcome} {detail}";
            else if (raiders == 0) regression = $"FAILED, the raid came without pawns {detail}";
            else regression = $"ok {detail}";
            RetryResult("seeded regression", regression);
            string restored = Mathf.Approximately(first.pointsAfter, first.points) ? "SKIP: the failed attempt left the points as they were"
                : later.Count == 0 ? "FAILED, no second attempt to start from the raw points"
                : later.Any(a => !Mathf.Approximately(a.points, points)) ? $"FAILED, a retry started from {later.First(a => !Mathf.Approximately(a.points, points)).points:F0} points, not the raw {points:F0} (first attempt left {first.pointsAfter:F0})"
                : "ok";
            RetryResult("points restored", restored);
        }

        /// <summary>
        /// Every roll comes up empty: the band turns back with its own message, counted as NoPawns (after three rolls, not before), and
        /// its strength is back in the garrison. Fired explicitly through the band's arrival, like the world does, not through the run's own
        /// raids. The arrival is one that always finds its spot, so the faults are the only thing that fails.
        /// </summary>
        private static void AllRollsFail(Map map, Settlement source)
        {
            // The run's first band may have emptied this town. Fund only half the raid so returning its full strength would fail.
            const float levy = 75f;
            Faction enemy = source.Faction;
            CompSettlementLife life = source.GetComponent<CompSettlementLife>();
            life.garrison = levy; // Isolation restores the original garrison.
            WorldParty band = DispatchBand(map, enemy, 150f, PawnsArrivalModeDefOf.EdgeWalkInGroups, null, source.ID);
            if (band == null)
            {
                RetryResult("held back", "SKIP: the war band did not set out");
                return;
            }
            float paid = band.strengthPaid;
            if (band.Origin != source || !life.initialized || paid != levy || life.garrison != 0f)
            {
                RetryResult("held back", $"FAILED, expected {source.Label} to pay {levy}, got {band.Origin?.Label} paying {paid} with {life.garrison} left at {source.Label}");
                return;
            }
            float garrisonAfterDispatch = life.garrison;
            BridgeStats stats = BridgeStats.Take();
            Bridge.RaidAttempts.Clear();
            for (int i = 0; i < 1 + SpecRerolls; i++) Bridge.TestRaidFaults.Enqueue(DeferredOutcome.NoPawns);
            bool arrived = band.kind.Worker.ArrivedAtDestination(band);
            List<Bridge.RaidAttempt> attempts = Bridge.RaidAttempts.ToList();
            var problems = new List<string>();
            if (arrived) problems.Add("the band reported a raid");
            if (stats.NoPawns != 1) problems.Add($"StatRaidNoPawns +{stats.NoPawns}");
            if (stats.NoWayIn != 0) problems.Add($"StatRaidNoWayIn +{stats.NoWayIn}");
            if (stats.Retries != SpecRerolls) problems.Add($"retries +{stats.Retries}, not {SpecRerolls}");
            if (stats.Message("LW_WarBandHeldBack") != 1) problems.Add($"LW_WarBandHeldBack x{stats.Message("LW_WarBandHeldBack")}");
            if (stats.Message("LW_WarBandTurnedBack") != 0) problems.Add($"LW_WarBandTurnedBack x{stats.Message("LW_WarBandTurnedBack")}");
            if (attempts.Count != 1 + SpecRerolls || attempts.Any(a => a.result != DeferredOutcome.NoPawns)) problems.Add("attempts: " + Trace(attempts));
            if (band.phase != PartyPhase.Returning) problems.Add($"phase {band.phase}");
            if (band.deferredParms != null) problems.Add("deferredParms kept");
            // What went home is what it took: the band's own way home (ArrivedHome) puts it all back into the garrison.
            if (band.Destroyed) problems.Add("the band was destroyed before it could return its strength");
            else
            {
                band.kind.Worker.ArrivedHome(band);
                if (!Mathf.Approximately(life.garrison, garrisonAfterDispatch + paid))
                    problems.Add($"garrison {life.garrison:F0} after the band came home, expected {garrisonAfterDispatch + paid:F0} (took {paid:F0})");
                band.Disband();
            }
            RetryResult("held back", problems.Count == 0 ? $"ok (paid {paid:F0}, {enemy.Name})" : "FAILED, " + string.Join("; ", problems));
        }

        /// <summary>
        /// No way in: an arrival that cannot resolve a spawn spot is replaced by a walk-in one (the band marched, so never a drop), and
        /// when that fails too the band turns back with the generic message and is counted as NoWayIn. The first case asserts the first
        /// attempt and the re-pick; what the re-pick then rolls is vanilla's (a snipers-only maker may come up empty and be rolled again,
        /// which is the retry working), so only the same arrival, a walk-in one, and the outcome are asserted.
        /// </summary>
        private static void NoWayInControl(Map map, Faction enemy)
        {
            noSpotMode ??= new PawnsArrivalModeDef { defName = "LW_TestNoSpot", workerClass = typeof(PawnsArrivalModeWorker_NoSpot), walkIn = true };
            WorldParty band = DispatchBand(map, enemy, 150f, PawnsArrivalModeDefOf.EdgeWalkInGroups, null);
            if (band == null)
            {
                RetryResult("no way in", "SKIP: the war band did not set out");
            }
            else
            {
                Bridge.RaidAttempts.Clear();
                band.deferredParms.raidArrivalMode = noSpotMode;
                bool ok = Bridge.ExecuteDeferred(band, ContextKind.Raid, out DeferredOutcome outcome);
                List<Bridge.RaidAttempt> attempts = Bridge.RaidAttempts.ToList();
                int raiders = RetireBand(map, band);
                string trace = Trace(attempts);
                string result;
                if (attempts.Count == 0 || attempts[0].arrival != noSpotMode.defName || attempts[0].result != DeferredOutcome.NoWayIn) result = $"FAILED, the first attempt: {trace}";
                else if (attempts.Count < 2) result = $"FAILED, no way in was not tried again: {outcome} ({trace})";
                else if (DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(attempts[1].arrival)?.walkIn != true) result = $"FAILED, the re-pick was {attempts[1].arrival}, not a walk-in mode ({trace})";
                else if (attempts.Skip(2).Any(a => a.arrival != attempts[1].arrival)) result = $"FAILED, a re-roll changed the arrival ({trace})";
                else if (attempts[1].result == DeferredOutcome.NoWayIn) result = $"SKIP: the colony map cannot be entered on foot either ({trace})";
                else if (attempts[attempts.Count - 1].result != DeferredOutcome.Done)
                    result = attempts.Count == 2 + SpecRerolls && attempts.Skip(1).All(a => a.result == DeferredOutcome.NoPawns)
                        ? $"SKIP: every draw of the re-picked arrival came up empty (chance, about 0.02 %) ({trace})"
                        : $"FAILED, the raid did not come: {outcome} ({trace})";
                else if (!ok || outcome != DeferredOutcome.Done) result = $"FAILED, the last attempt came but the outcome is {outcome} ({trace})";
                else if (raiders == 0) result = $"FAILED, the raid came without pawns ({trace})";
                else result = $"ok ({trace}; {raiders} raiders)";
                RetryResult("no way in", result);
            }

            // Both ways in blocked: nothing generated, the band goes home with the generic message.
            band = DispatchBand(map, enemy, 150f, PawnsArrivalModeDefOf.EdgeWalkInGroups, null);
            if (band == null)
            {
                RetryResult("no way in, both blocked", "SKIP: the second war band did not set out");
                return;
            }
            var problems = new List<string>();
            BridgeStats stats = BridgeStats.Take();
            Bridge.RaidAttempts.Clear();
            Bridge.TestRaidFaults.Enqueue(DeferredOutcome.NoWayIn);
            Bridge.TestRaidFaults.Enqueue(DeferredOutcome.NoWayIn);
            bool arrived = band.kind.Worker.ArrivedAtDestination(band);
            List<Bridge.RaidAttempt> blocked = Bridge.RaidAttempts.ToList();
            if (arrived) problems.Add("the blocked band reported a raid");
            if (blocked.Count != 2 || DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(blocked[1].arrival)?.walkIn != true) problems.Add("attempts: " + Trace(blocked) + " (the second is to be a walk-in arrival)");
            if (stats.NoWayIn != 1) problems.Add($"StatRaidNoWayIn +{stats.NoWayIn}");
            if (stats.NoPawns != 0) problems.Add($"StatRaidNoPawns +{stats.NoPawns}");
            if (stats.Retries != 1) problems.Add($"retries +{stats.Retries}, not 1");
            if (stats.Message("LW_WarBandTurnedBack") != 1) problems.Add($"LW_WarBandTurnedBack x{stats.Message("LW_WarBandTurnedBack")}");
            if (stats.Message("LW_WarBandHeldBack") != 0) problems.Add($"LW_WarBandHeldBack x{stats.Message("LW_WarBandHeldBack")}");
            if (band.phase != PartyPhase.Returning || band.deferredParms != null) problems.Add($"band phase {band.phase}, deferredParms kept {band.deferredParms != null}");
            RetryResult("no way in, both blocked", problems.Count == 0 ? "ok" : "FAILED, " + string.Join("; ", problems));
        }

        /// <summary>A nearby fixture town holds a fair and the daily neighbour check dispatches a party.</summary>
        private static void ForceNeighbourVisit()
        {
            Map map = Neighbourhood.Home;
            var setAside = new List<(Lord lord, int index)>();
            try
            {
                AidSetAsideHostileLords(map, setAside);
                ForceNeighbourVisitCore();
            }
            catch (Exception e)
            {
                neighbourResult = "FAIL: " + e.Message;
                probeProblems.Add("neighbourly visit threw " + e);
            }
            finally
            {
                try { AidRestoreLords(map, setAside, text => probeProblems.Add(text)); }
                catch (Exception e) { probeProblems.Add("restoring set-aside lords threw " + e.Message); }
            }
        }

        private static void ForceNeighbourVisitCore()
        {
            neighboured = true;
            var result = new InviteCaseResult();
            Map map = Neighbourhood.Home;
            if (map == null || map.mapPawns.FreeColonistsSpawnedCount == 0)
                result.Missing("a surface home with a free colonist");
            else if (map.GameConditionManager.ActiveConditions.FirstOrDefault(c => c.def.preventNeutralVisitors) is GameCondition blocker)
                result.Missing($"neutral arrivals are blocked by {blocker.def.defName}");
            else if (!LivingWorldMod.Settings.worldParties || WorldParty.All.Count >= LivingWorldMod.Settings.maxParties)
                result.Missing("room for a world party");
            else
            {
                Faction faction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => CanSupplyVisits(f, map)
                    && !NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, f));
                if (faction == null) result.Missing("a friendly faction whose visitor worker can send to the colony");
                else
                {
                    try { CheckNeighbourVisit(map, faction, result); }
                    catch (Exception e) { result.errors.Add(e.ToString()); }
                }
            }
            neighbourResult = result.Outcome + (result.Outcome == "PASS" ? "" : ": " + string.Join("; ", result.errors.Concat(result.missing)));
            Log.Message($"[LivingWorld:test] neighbourly visit {neighbourResult}");
        }

        private static void CheckNeighbourVisit(Map map, Faction faction, InviteCaseResult result)
        {
            using var fixture = new InviteFixture();
            var comp = fixture.comp;
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            var recent = (List<IncidentDef>)AccessTools.Field(typeof(StoryState), "recentRandomIncidents").GetValue(map.StoryState);
            var recentBefore = recent.ToList();
            var questTick = AccessTools.Field(typeof(Storyteller), "lastQuestGiverTraderTick");
            object previousQuestTick = questTick.GetValue(Find.Storyteller);
            Traverse rangeCache = Traverse.Create(typeof(Neighbourhood));
            var rangeFields = new[] { rangeCache.Field("cachedTile"), rangeCache.Field("cachedTick"), rangeCache.Field("cachedReach") };
            object[] rangeBefore = rangeFields.Select(field => field.GetValue()).ToArray();
            AidMark mark = AidMark.Take(map, departedPawns: true);
            try
            {
                CompSettlementLife town = fixture.AddTown(faction, result, "Neighbour visit test town");
                if (town == null) return;
                fixture.ClearFireCaches();
                int letters = Find.LetterStack.LettersListForReading.Count;
                Shocks.StartFair(comp, town);
                result.Check(town.FairOn && Find.LetterStack.LettersListForReading.Count > letters, "the fair started and sent an invitation");

                comp.lastNeighbourVisitTick = FactionState.Never;
                // Give the weighted daily selection one candidate so the fair town must be chosen.
                CompSettlementLife[] active = comp.activeSettlements.ToArray();
                HashSet<WorldParty> beforeDispatch;
                int traffic, sent;
                try
                {
                    comp.activeSettlements.Clear();
                    comp.activeSettlements.Add(town);
                    beforeDispatch = new HashSet<WorldParty>(WorldParty.All);
                    traffic = Bridge.StatMerchants + Bridge.StatVisitors;
                    sent = Neighbours.StatSent;
                    Neighbours.DailyCheck(comp, force: true);
                }
                finally
                {
                    comp.activeSettlements.Clear();
                    comp.activeSettlements.AddRange(active);
                }
                int townId = town.Settlement.ID;
                WorldParty[] dispatched = WorldParty.All.Where(p => !beforeDispatch.Contains(p)).ToArray();
                result.Check(Neighbours.StatSent > sent && Bridge.StatMerchants + Bridge.StatVisitors > traffic
                    && dispatched.Length == 1 && dispatched[0].originId == townId
                    && dispatched[0].phase == PartyPhase.Outbound && dispatched[0].destinationId == map.Parent.ID
                    && dispatched[0].deferredParms?.target == map
                    && (dispatched[0].kind == LWPartyDefOf.LW_Merchants || dispatched[0].kind == LWPartyDefOf.LW_Visitors),
                    $"expected exactly one outbound visiting or trading party from fair town {townId} to the colony");
                Log.Message($"[LivingWorld:test] neighbour fixture town {townId}; sent {Neighbours.StatSent - sent}, party origins [{string.Join(", ", dispatched.Select(p => p.originId))}]");
            }
            finally
            {
                try { mark.Cleanup(map); }
                finally
                {
                    comp.chronicle.Restore(chronicle);
                    recent.Clear();
                    recent.AddRange(recentBefore);
                    questTick.SetValue(Find.Storyteller, previousQuestTick);
                    for (int i = 0; i < rangeFields.Length; i++) rangeFields[i].SetValue(rangeBefore[i]);
                }
            }
        }

        /// <summary>intercept: a colonist caravan waits a few tiles ahead on the war band's route.</summary>
        private static void PlaceCaravanOnRoute(Map map)
        {
            WorldParty band = WorldParty.All.FirstOrDefault(x => RaidBands.Is(x.kind) && x.deferredParms != null);
            Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(x => !x.Downed);
            if (band == null || colonist == null)
            {
                Log.Message("[LivingWorld:test] intercept: no war band or colonist");
                return;
            }
            band.LimitTravelTime(int.MaxValue); // computes the path
            PlanetTile tile = band.PeekPath(3);
            Caravan c = CaravanMaker.MakeCaravan(new[] { colonist }, Faction.OfPlayer, tile, addToWorldPawnsIfNotAlready: true);
            AuditEChecks.Expect(band, colonist, tile);
            Log.Message($"[LivingWorld:test] intercept: caravan {c.Label} placed at {tile} on the route of {band.Label} (at {band.Tile})");
        }

        /// <summary>roadtrade: a caravan with silver waits on the merchants' route.</summary>
        private static void PlaceTraderCaravanOnRoute(Map map)
        {
            WorldParty merchants = WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_Merchants && x.deferredParms != null);
            Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(x => !x.Downed && !StatDefOf.TradePriceImprovement.Worker.IsDisabledFor(x));
            if (merchants == null || colonist == null) return;
            merchants.LimitTravelTime(int.MaxValue);
            PlanetTile tile = merchants.PeekPath(2);
            roadCaravan = CaravanMaker.MakeCaravan(new[] { colonist }, Faction.OfPlayer, tile, addToWorldPawnsIfNotAlready: true);
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = 6000;
            colonist.inventory.innerContainer.TryAdd(silver);
            Log.Message($"[LivingWorld:test] roadtrade: caravan at {tile} on the route of {merchants.Label}");
        }

        private static void TryRoadTrade()
        {
            WorldParty party = WorldParty.All.FirstOrDefault(x => x.kind == LWPartyDefOf.LW_Merchants && x.Tile == roadCaravan.Tile);
            if (party == null) return;
            roadTraded = true;
            Pawn negotiator = roadCaravan.PawnsListForReading.First();
            bool gizmo = party.GetCaravanGizmos(roadCaravan).Any();
            TradeSession.SetupWith(party, negotiator, giftMode: false);
            try
            {
                Tradeable buy = TradeSession.deal.AllTradeables.Where(t => !t.IsCurrency && t.TraderWillTrade && t.CanAdjustTo(1).Accepted).OrderBy(t => t.GetPriceFor(TradeAction.PlayerBuys)).FirstOrDefault();
                if (buy == null)
                {
                    var all = TradeSession.deal.AllTradeables;
                    roadTradeResult = $"merchants had nothing affordable: {all.Count} tradeables, trader-held {all.Count(t => t.CountHeldBy(Transactor.Trader) > 0)}, " +
                                      $"willTrade {all.Count(t => t.TraderWillTrade)}, goods {party.Goods.Count()}, kind {party.TraderKind?.defName}";
                    return;
                }
                int before = negotiator.inventory.innerContainer.TotalStackCountOfDef(buy.ThingDef);
                buy.AdjustTo(1); // positive = from the trader to the player
                TradeSession.deal.TryExecute(out bool traded);
                int after = negotiator.inventory.innerContainer.TotalStackCountOfDef(buy.ThingDef);
                roadTradeResult = $"gizmo={gizmo} bought {buy.ThingDef.defName}: traded={traded} inventory {before}->{after}";
                if (!traded || after <= before) roadTradeResult = "FAILED " + roadTradeResult;
            }
            finally
            {
                TradeSession.Close();
            }
            Log.Message($"[LivingWorld:test] roadtrade: {roadTradeResult}");
        }

        /// <summary>ambush: the vanilla caravan ambush incident, to tell engine limits from our interception code.</summary>
        public static void VanillaAmbush()
        {
            Map map = Find.AnyPlayerHomeMap;
            Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(x => !x.Downed);
            if (colonist == null) return;
            PlanetTile tile = TileFinder.TryFindPassableTileWithTraversalDistance(map.Tile, 2, 4, out PlanetTile t) ? t : map.Tile;
            Caravan c = CaravanMaker.MakeCaravan(new[] { colonist }, Faction.OfPlayer, tile, addToWorldPawnsIfNotAlready: true);
            IncidentDef ambush = DefDatabase<IncidentDef>.GetNamed("Ambush");
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(ambush.category, c);
            parms.forced = true;
            bool executed = ambush.Worker.TryExecute(parms);
            Log.Message($"[LivingWorld:test] vanilla ambush on {c.Label}: {executed}");
            if (!executed) return;
            // The worker queues generation; observe it behind that event, before an unattended battle can remove the map.
            LongEventHandler.QueueLongEvent(() => RecordVanillaAmbushMap(tile), "GeneratingMapForNewEncounter", doAsynchronously: false, null);
        }

        private static void RecordVanillaAmbushMap(PlanetTile tile)
        {
            if (!Find.Maps.Any(m => m.Tile == tile && m.Parent.def == WorldObjectDefOf.Ambush)) return;
            vanillaAmbushMapOpened = true;
            Log.Message($"[LivingWorld:test] vanilla ambush map opened on {tile}");
        }

        private static IEnumerable<string> Checks()
        {
            if (AutoTest.Plan == "roadtrade")
            {
                if (!roadTraded) yield return "caravan never met the merchants";
                else if (roadTradeResult == null || roadTradeResult.StartsWith("FAILED") || roadTradeResult.StartsWith("merchants had")) yield return "road trade: " + roadTradeResult;
                string adviceProblem = CommsHubChecks.Run("selected town", TownMarketAdviceChecks.Check, "market advice");
                if (adviceProblem != null) yield return adviceProblem;
                yield break;
            }
            if (AutoTest.Plan == "ambush")
            {
                if (!vanillaAmbushMapOpened) yield return "no ambush map";
                yield break;
            }
            if (AutoTest.Plan == "intercept")
            {
                if (Interception.StatEncounters == 0) yield return "war band never met the caravan";
                yield break;
            }
            int returning = 0, figures = LivingWorldComponent.Instance.figures.Count;
            foreach (Figure f in LivingWorldComponent.Instance.figures)
            {
                if (f.visits >= 2) returning++;
                Log.Message($"[LivingWorld:test] figure at end: {f.name} ({f.role}, {f.homeName}) status={f.status} visits={f.visits} deeds={f.deeds.Count}");
            }
            if (AutoTest.Plan == "normal" || AutoTest.Plan == "hospitality" || AutoTest.Plan == "spaceports")
            {
                if (figures == 0) yield return "no figures registered";
                else if (returning == 0 && refired.Count > 0 && colonyWiped) yield return "recurring figures SKIP: the colony was wiped out before the second visits arrived";
                else if (returning == 0 && refired.Count > 0) yield return "no figure came back for a second visit";
                else if (returning == 0) yield return "recurring figures SKIP: no figure was free to be called back";
            }
            if (AutoTest.Plan == "normal" && !merchantReturned) yield return "no merchant returned from the same unrequested source";
            if (AutoTest.Plan == "normal" && returnVisitsPassed != 2)
                yield return $"recurring traveller: {returnVisitsPassed}/2 checks passed";
            foreach (string p in probeProblems) yield return p;
            if (AutoTest.Plan == "normal" && neighbourResult != "PASS") yield return "neighbourly visit " + (neighbourResult ?? "SKIP: fixture never ran");
            if (AutoTest.Plan == "normal" && ropeResult != "ok") yield return "rope swap " + (ropeResult ?? "SKIP: fixture never ran");
            Figure ordered = commissionFigure >= 0 ? Figures.ById(commissionFigure) : null;
            if (inspectText != null && (!inspectText.Contains("LW_Inspect_From".Translate("", "").Resolve().Trim().Split(' ')[0]) || !InspectNamesOrder(inspectText)))
                yield return "merchant inspect pane lacks the world's lines";
            if (ordered != null)
            {
                (string problem, string skip) = CommissionVerdict(ordered.name, ordered.visits, ordered.pawn?.Dead != true, ordered.commissionDef != null, commissionPaid);
                if (problem != null) yield return problem;
                if (skip != null) yield return "SKIP: " + skip;
            }
            else if (AutoTest.Plan == "normal")
                yield return commissionTaken ? "commission: the merchant for the accepted order is missing" : "commission SKIP: no merchant order to accept";
            // A ruler can come in the last tick of the run, after the last look at the letters.
            if (AutoTest.Plan == "normal" && !audienceTested && Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_RulerAudience>().FirstOrDefault() is ChoiceLetter_RulerAudience lastAudience)
                AudienceTest(lastAudience);
            if (audienceResult == "FAILED") yield return "ruler audience: accepting the proposal had no effect";
            // The audience letter is only checked in plan normal. A gift visit whose treasury cannot pay its gift skips
            // the letter on purpose (RulerAudience.Open): that documented skip passes as INFO with its reason, any other
            // no-letter case fails.
            if (AutoTest.Plan == "normal" && Figures.StatRulerVisits > 0 && !audienceTested)
            {
                string skip = RulerAudience.TestLastSkip;
                if (skip == RulerAudience.SkipGiftEmptyTreasury)
                    Log.Message($"[LivingWorld:test] ruler visit(s) without an audience letter: documented skip '{skip}'");
                else if (skip != null)
                    yield return $"a ruler visited but no audience letter came (Open skipped: {skip})";
                else
                    yield return "a ruler visited but no audience letter came";
            }
            // The courtesy note is checked whatever the audience-letter flow above did.
            if (AutoTest.Plan == "normal") WatchPoorVisits();
            if (AutoTest.Plan == "normal" && poorVisitIds.Count > poorVisitMatched)
                yield return $"a poor ruler visit was silent: {poorVisitIds.Count - poorVisitMatched} of {poorVisitIds.Count} courtesy letters never came";
            if (AutoTest.Plan == "normal" && poorVisitsAtSave >= 0 && poorVisitsAtSave > poorVisitMatched)
                yield return $"{poorVisitsAtSave - poorVisitMatched} poor visits recorded before the save were never matched after the reload";
            if (AutoTest.Plan == "normal" && Environment.GetEnvironmentVariable("LIVINGWORLD_STAGE_GIFT_VISIT") == "1" && poorVisitIds.Count == 0)
                yield return "LIVINGWORLD_STAGE_GIFT_VISIT asked for a poor visit but none was recorded";
            int stories = 0, told = 0;
            foreach (IncidentContext ctx in LivingWorldComponent.Instance.contexts)
                if (ctx.story != 0)
                {
                    stories++;
                    told += ctx.newsTold;
                }
            Log.Message($"[LivingWorld:test] visitor stories: {stories} groups with news from home, {told} told; ruler visits {Figures.StatRulerVisits} (asked {rulerVisitAsked})");
            // Only if a visit of that faction actually arrived and was considered: it may still be on the road at the end, or come from a town out of a ruler's reach.
            // RulerRolls stages the visit itself and needs no luck.
            if (rulerVisitAsked && Figures.TestRulerVisitEvaluated && Figures.StatRulerVisits == 0) yield return "a ruler visit was forced but never happened";
            if (Bridge.StatTradesArrived > 0 && probeTradeables == 0 && AutoTest.Plan != "spaceports")
            {
                // A caravan killed or gone before it could trade (the world decides) is no market bug.
                if (probeSawTrader) yield return "market probe found no tradeables";
                else if (probeHadHome) Log.Message("[LivingWorld:test] market probe SKIP no silver trade group could trade on the map within a day");
                else Log.Message("[LivingWorld:test] market probe SKIP no colony map");
            }
            if (!Bridge.RaidWorkerSwapped) yield return "raid worker not swapped";
            foreach (string p in AidChecks()) yield return p;
            foreach (string p in TraderChecks()) yield return p;
            if (AutoTest.Plan != "bridge" && AutoTest.Plan != "normal" && AutoTest.Plan != "hospitality" && AutoTest.Plan != "spaceports") yield break;
            if (AutoTest.Plan == "normal" || AutoTest.Plan == "bridge")
            {
                if (!retryTested) yield return "raid retry SKIP: fixtures never ran";
                foreach (string p in retryProblems) yield return p;
            }
            if (AutoTest.Plan == "normal")
            {
                Log.Message($"[LivingWorld:test] raid retries: {Bridge.StatRaidRetries}, raids arrived {Bridge.StatRaidsArrived}");
                if (Bridge.StatRaidsArrived > 0 && Bridge.StatRaidRetries == 0) yield return "the forced raid failure never went through the retry";
                if (!normalRaidOutboundSaved) yield return "normal raid save check never saw an outbound fixture band";
                foreach (string problem in NormalRaidReturnProblems()) yield return problem;
                int colonists = Find.AnyPlayerHomeMap?.mapPawns.FreeColonistsSpawnedCount ?? 0;
                Log.Message($"[LivingWorld:test] colony survived with {colonists} free colonists");
                if (colonyWiped || colonists == 0) yield return "the normal colony did not survive";
            }
            if (Bridge.StatWarBands == 0) yield return "no war band dispatched";
            else if (Bridge.StatRaidsArrived == 0 && (Bridge.StatRaidNoWayIn > 0 || Bridge.StatRaidNoPawns > 0 || Bridge.StatWarBandsTurnedBack > 0))
                // No pawns counts only once every roll came up empty (a run that throws is no world reason: the error gate fails it).
                Log.Message($"[LivingWorld:test] war band did not raid for a world reason: no way in {Bridge.StatRaidNoWayIn}, no pawns after {1 + Bridge.MaxGroupRerolls} rolls {Bridge.StatRaidNoPawns}, turned back {Bridge.StatWarBandsTurnedBack}");
            else if (Bridge.StatRaidsArrived == 0) yield return "war band never raided";
            if (AutoTest.Plan != "spaceports")
            {
                if (Bridge.StatMerchants == 0) yield return "no merchants dispatched";
                else if (Bridge.StatTradesArrived == 0) yield return "merchants never arrived";
            }
            if (AutoTest.Plan != "spaceports")
            {
                if (Bridge.StatVisitors == 0) yield return "no visitors dispatched";
                else if (Bridge.StatVisitsArrived == 0) yield return "visitors never arrived";
            }
            if (ModsConfig.IsActive("Orion.Hospitality") && !HospitalityCompat.Active) yield return "Hospitality active but integration not installed";
            if (Bridge.StatVisitsArrived > 0 && Bridge.StatVisitLords == 0) yield return "visitors arrived but no visit lord (guests never spawned)";
        }
    }
}
