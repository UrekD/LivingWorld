using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "agencycampaign" (PLAN §4, step A6; 120 days, not in the regression; run for balance, with a seed in <c>LIVINGWORLD_SEED</c>): a disposable game in which the colony takes
    /// up to six towns through the real path (assault map, the hold dialog's own node, the real map removal, the transfer) on the first day, then lives with them. The towns are
    /// put in cells (<c>LIVINGWORLD_CAMPAIGN_CELLS</c>, default <c>HW,HW,HW,NW,NP,BOT</c>): H, N, L = the rate they start at, W or P = at war with their old masters or at peace (forced
    /// every day), BOT = Normal at war with the policy bot of the design's review (N3). Nobody else touches the rate: the cells without a bot are the bot that never intervenes. The
    /// peace cell also gets a road to the colony and is left to its fate in a war with a third faction (A5); the bot cell goes hungry for ten days.
    /// What it measures, per town and at the end: the day each ended and how (a revolt, a return to the old masters, a recapture by war, a razing, the client's defeat: told
    /// apart, N10), exposure, the unrest, what was paid; the three calibration targets as events over exposure days (a run is 120 days, so a median year is read from the rate, with the
    /// censored towns counted); and the silver ledger. It asserts: no NaN or out-of-range number, the daily accrual against its closed form, that no rate changes but the bot's and
    /// never twice inside the lock, that silver taken from a client's treasury is delivered, on the road, accrued, given back or logged lost (never created or dropped), that a fed
    /// Normal tributary whose last sack (if any) is more than 60 days old never revolts, the shape of the run, and the round trip of the rows through the halfway save. The campaign changes no behaviour: it reads the production
    /// code, drives its public calls, and watches a few of its methods through Harmony patches applied only in this plan (they are never unpatched: a process runs one plan, so the
    /// watchers live as long as the campaign does).
    /// <c>LIVINGWORLD_CAMPAIGN_GOODS</c> (empty, <c>keep</c>, or a commodity's defName) has the campaign ask every held town for that of its next payment each day (the default asks nothing, as before); a watcher on the
    /// payment checks the goods against the cap, the reserve and the ask, and the run ends with a goods line.
    /// The default mix has one clean Normal town (NW) and two Normal towns the campaign disturbs on purpose (NP is left to its fate, BOT goes hungry), so the "fed Normal never revolts"
    /// invariant often has no subject in one run: the outcomes line says how many towns it covered (<c>fedNormalSubjects</c>) and warns when none. A fed Normal town that a third party
    /// sacked within <c>townScarFadeDays</c> of its end is not a subject (the headless colony never buys the defenders the letters offer, and a sacked town loses prosperity and rises): its revolt is
    /// logged, with the day and severity of the sack, and counted (<c>fedNormalSackedRevolts</c>), not a problem; a sack that has faded excuses nothing. A seed that must exercise the invariant runs with <c>LIVINGWORLD_CAMPAIGN_CELLS=HW,HW,HW,NW,NW,BOT</c>; the default keeps NP and BOT,
    /// which exercise the road, the aside and the famine. The cells are given to the towns by a
    /// shuffle seeded with the world's seed, not by distance (the nearest towns would always be the Heavy-at-war ones).
    /// The hire probe uses a pair of factions the world has; when it has none it picks a (hirer town, target town) pair by geography (a faction at peace with the colony, a town of another faction
    /// within the war bands' raid range of its town, nearest first), sets up what the offer needs (the hirer's goodwill with the colony, its garrison raised until the quote clears the minimum price, the war with the target's faction, that
    /// faction's hostility to the colony) and puts all of it back when the contract is over (relation kinds and goodwill both ways, the garrison no higher than it was; the pair is kept by id across the
    /// halfway save and compared with what the save saw, not with a war that must still be active). It works in tiers, each handing over to the next when it sends nothing: hirers at peace outside the campaign's own factions, then
    /// the campaign's old masters and clients, then a hirer hostile to the colony (not a permanent enemy, client or old master), made neutral for the probe unless vanilla's kind change would destroy or cancel something of its
    /// (<see cref="NeutralLoss"/>: a site that must remain hostile, quests, a lord or pawns on a map, a trade request, a ship), and last an old master of the campaign that is hostile to the colony, made neutral the same way (a world whose every
    /// talkable faction is an old master and hostile, as seed camp3 is, has no other hirer; clients and former clients are hirers in no tier). The world around the pair is not otherwise restored (lords, attack targets and the callbacks of the kind changes); a run in
    /// which it could not hire at all is a problem, with the reason of every pair (or the counts per filter when there was no pair), unless every faction of the world is out by kind (player or defeated, cannot talk, client or former client, no
    /// town): then there is no subject for the probe in that world and the run says so (WARN) and goes on.
    /// </summary>
    public static class AgencyCampaign
    {
        private const string PlanName = "agencycampaign";
        private const string Tag = "[LivingWorld:campaign] ";
        private const string CellsVariable = "LIVINGWORLD_CAMPAIGN_CELLS";
        /// <summary>What every held town is asked of the goods of its next payment: empty (default) its own choice, <c>keep</c>, or a commodity's defName.</summary>
        private const string GoodsVariable = "LIVINGWORLD_CAMPAIGN_GOODS";
        private const string DefaultCells = "HW,HW,HW,NW,NP,BOT";
        /// <summary>Every town is taken in the first days; the towns of the cells, the days of the events the cells exercise, the log interval (the design's 15 days).</summary>
        private const int TakeDays = 2, LogEvery = 15, RoadDay = 2, AsideDay = 20, FamineFrom = 30, FamineTo = 40;
        /// <summary>A day of the hire probe, how many accepted hires it wants, how many it sends at most, how many pairs of towns it sets up at one go, and how long between tries (days).</summary>
        private const int HireFirstDay = 10, HireMax = 2, HireTries = 4, HireTrials = 8, HireEvery = 10;
        /// <summary>Men a town needs to be the source of a hired band (the literal in <c>HiredBands.BestSource</c>), and the lowest temper of the hire price (the clamp's literal in <c>HiredBands.Price</c>).</summary>
        private const float HireNeed = 120f, HireLowestTemper = 0.7f;
        /// <summary>
        /// The silver a year of raids by the colony is assumed to bring in the comparator of target 3: the colony raiding a town twice in a 60-day year. An assumption, not a measurement
        /// (the bridge counts raids made on the colony, a different thing): change it here and the income line says what it was.
        /// </summary>
        private const float ColonyRaidsPerYear = 2f;
        /// <summary>Days after a town is taken before the bot may raise its rate.</summary>
        private const int BotWaitDays = 15;
        private const float Ln2 = 0.693147f;
        /// <summary>Silver a ledger may be off by (the daily sums are floats).</summary>
        private const float LedgerSlack = 5f;

        private enum Cell : byte { HeavyWar, NormalWar, LightWar, HeavyPeace, NormalPeace, Bot }

        /// <summary>How a record ended. Revolt = BreakFree or Liberated; Recaptured is the old masters' (or a third faction's) war, apart from every revolt (N10).</summary>
        private enum Ending : byte { None, BreakFree, Liberated, Recaptured, Razed, ClientDefeat, Released, Dropped, Other }

        private static readonly Dictionary<string, Cell> cellNames = new Dictionary<string, Cell>
        {
            ["HW"] = Cell.HeavyWar, ["NW"] = Cell.NormalWar, ["LW"] = Cell.LightWar, ["HP"] = Cell.HeavyPeace, ["NP"] = Cell.NormalPeace, ["BOT"] = Cell.Bot,
        };

        private static TributeRate StartRate(Cell c) => c == Cell.HeavyWar || c == Cell.HeavyPeace ? TributeRate.Heavy : c == Cell.LightWar ? TributeRate.Light : TributeRate.Normal;

        private static bool AtPeace(Cell c) => c == Cell.HeavyPeace || c == Cell.NormalPeace;

        /// <summary>One town the campaign took, kept by the ids of the world object and of the record (never by object: the halfway save replaces them all).</summary>
        private sealed class Row
        {
            public int recordId, townId, oldFactionId, clientFactionId;
            public string town, oldName, tier;
            public Cell cell;
            public int heldTick, endTick = -1;
            public Ending ending;
            public string endNote;
            public TributaryState endState;
            public bool resubmit, warAtTake;
            // The rate: where it began, where it has been, and every change the campaign saw (the bot's, counted; anyone else's is a problem).
            public TributeRate startRate, rate, minRate, maxRate;
            public int rateChanges, lastRateTick = FactionState.Never;
            // Why a town may not count as "a fed Normal tributary".
            public bool everAbandoned, everHungry;
            /// <summary>The last sack since the town was held (the world keeps only the last one): when, and how severe it was.</summary>
            public int lastSackTick = FactionState.Never;
            public float lastSackSeverity;
            public float faithMax;
            public float unrestSum, unrestMax;
            public int unrestSamples, hoursAboveLine;
            public int payments, missed;
            public float paid;
            public float lootEstimate;
            // What the cell exercises.
            public int peaceAgain, peaceFailed;
            public bool roadTried, roadLaid, aside, asideDone, famine, famineOver;
            public string roadNote;
            // The bot.
            public int botMoves, botRefused, gifts, giftSilver;
            public float residual;

            public bool WholeRunNormal => startRate == TributeRate.Normal && minRate == TributeRate.Normal && maxRate == TributeRate.Normal;

            /// <summary>The addendum's condition for "a fed Normal tributary": Normal the whole run (never above), never abandoned, never hungry, no faith unrest.</summary>
            public bool FedNormal => WholeRunNormal && !everAbandoned && !everHungry && faithMax <= 0.0001f;

            public bool EverSacked => lastSackTick != FactionState.Never;

            /// <summary>A sack still shows at <paramref name="tick"/>: it was within <c>townScarFadeDays</c> of it (after that the scar and the stores it took are gone).</summary>
            public bool SackShows(int tick) => EverSacked && Days(tick - lastSackTick) <= Tuning.T.townScarFadeDays;

            /// <summary>A fed Normal tributary whose last sack, if any, had faded by <paramref name="tick"/>: the towns the invariant "never revolts" is asserted of.</summary>
            public bool FedNormalUnsacked(int tick) => FedNormal && !SackShows(tick);

            public bool Revolt => ending == Ending.BreakFree || ending == Ending.Liberated;
        }

        /// <summary>The silver of one record: taken from its client, and where it went. Filled by the patches and the scans; the identity is checked daily.</summary>
        private sealed class Ledger
        {
            public float debited, delivered, returned, lostAccrued, lostConvoy, lostPods;
            /// <summary>Convoys seen carrying silver and not settled yet: party id → silver at first sight.</summary>
            public readonly Dictionary<int, float> convoys = new Dictionary<int, float>();
            public readonly HashSet<int> settled = new HashSet<int>();
        }

        private sealed class HireRow
        {
            public int id, price, netFee, envoyId = -1;
            public float strength, sent;
            public string hirer, enemy;
            public HirePhase phase;
            public int sentDay;
            public bool accepted;
            /// <summary>The quote was the minimum price (<c>hireMinPrice</c>): it says nothing about the price per point.</summary>
            public bool floored;
        }

        /// <summary>A payment as the record stood before it was settled: what it counted and what it had been paid.</summary>
        internal struct SettleState
        {
            public int payments;
            public float paid;
        }

        /// <summary>A record as the save must give it back.</summary>
        private struct Snap
        {
            public int id, state, rate, payments, missed;
            public float accrued, paid, unrest, population;
        }

        private static readonly List<string> problems = new List<string>();
        private static readonly HashSet<string> flagged = new HashSet<string>();
        private static readonly List<Row> rows = new List<Row>();
        private static readonly Dictionary<int, Ledger> ledgers = new Dictionary<int, Ledger>();
        private static readonly HashSet<int> attempted = new HashSet<int>();
        private static readonly List<HireRow> hires = new List<HireRow>();
        private static readonly List<Cell> plan = new List<Cell>();
        /// <summary>The plan's cells in the order the towns are taken in: shuffled with the world's seed, so a cell does not mean a distance.</summary>
        private static readonly List<Cell> assignment = new List<Cell>();
        private static readonly List<Snap> snapshot = new List<Snap>();
        private static int startTick = -1, takeFailures, lastLogDay, nextHireDay = HireFirstDay;
        private static bool takingDone, colonyLost, roundTripChecked, hireOffTold;
        private static HireFixture fixture;
        private static string hireWhy;
        /// <summary>The last try of the hire probe found every faction of the world out by kind (see <see cref="HirePairs"/>): no subject for it in this world.</summary>
        private static bool hireNoSubject;
        private static int snapshotTributaries, snapshotClients, snapshotCreated;
        private static int silverStart = -1, injectedSilver, hireQuotes, giftsSilver;
        /// <summary>The bridge's counts of raids and caravans that arrived, when the campaign began (the run's own rates for the comparator of target 3 are the difference).</summary>
        private static int raidsAtStart, tradesAtStart;
        private static float colonyWealth;

        // The goods asked (LIVINGWORLD_CAMPAIGN_GOODS), what the payments carried, and the ask each payment was made under (recorded by a prefix on Pay: the record is cleared by the time Dispatch runs).
        private static string goodsMode = "";
        private static CommodityDef goodsAsked;
        private static int goodsAsks, goodsUnasked, goodsFamineShort;
        private static float goodsTotal;
        private static readonly Dictionary<CommodityDef, float> goodsValue = new Dictionary<CommodityDef, float>();
        private static readonly Dictionary<int, (GoodsAsk ask, CommodityDef asked)> payAsk = new Dictionary<int, (GoodsAsk, CommodityDef)>();

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        public static void Register()
        {
            if (AutoTest.Plan != PlanName) return;
            // The harness shortens the parties' journeys to a day for its short plans; the campaign wants the journeys a player's game has.
            var defaults = new LivingWorldSettings();
            LivingWorldMod.Stored.warBandMaxHours = defaults.warBandMaxHours;
            LivingWorldMod.Stored.merchantMaxHours = defaults.merchantMaxHours;
            ParseCells(Environment.GetEnvironmentVariable(CellsVariable));
            ParseGoods(Environment.GetEnvironmentVariable(GoodsVariable));
            AutoTest.Hourly.Add(Hourly);
            AutoTest.DailyMetrics.Add(Daily);
            AutoTest.BeforeSave.Add(BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Insert(0, Final); // first: the summary reads the world as the run left it, before the controlled tests of the other systems change it
            Watch();
        }

        private static void ParseCells(string list)
        {
            if (string.IsNullOrWhiteSpace(list)) list = DefaultCells;
            foreach (string raw in list.Split(','))
            {
                string name = raw.Trim().ToUpperInvariant();
                if (name.Length == 0) continue;
                if (cellNames.TryGetValue(name, out Cell cell)) plan.Add(cell);
                else problems.Add($"{CellsVariable}: '{name}' is not a cell (HW, NW, LW, HP, NP, BOT)");
            }
            if (plan.Count == 0) problems.Add($"{CellsVariable}: no towns");
        }

        private static void ParseGoods(string value)
        {
            value = value?.Trim() ?? "";
            if (value.Length == 0) return;
            if (value.Equals("keep", StringComparison.OrdinalIgnoreCase))
            {
                goodsMode = "keep";
                return;
            }
            CommodityDef c = DefDatabase<CommodityDef>.GetNamedSilentFail(value);
            if (!Tributaries.Requestable(c))
            {
                problems.Add($"{GoodsVariable}: '{value}' is not 'keep' or a commodity that makes goods");
                return;
            }
            goodsMode = c.defName;
            goodsAsked = c;
        }

        /// <summary>
        /// The towns are taken nearest first; the cells go to them by a shuffle seeded with the world's seed (the same seed, the same order), so the Heavy-at-war towns are not always
        /// the near, land-reachable ones and the peace and bot cells the far ones (distance changes recapture pressure, convoys against pods, and roads).
        /// </summary>
        private static void AssignCells()
        {
            assignment.Clear();
            assignment.AddRange(plan);
            string seed = Find.World?.info?.seedString ?? "";
            Rand.PushState(GenText.StableStringHash(seed) ^ 0x4C574341);
            try
            {
                for (int i = assignment.Count - 1; i > 0; i--)
                {
                    int j = Rand.RangeInclusive(0, i);
                    (assignment[i], assignment[j]) = (assignment[j], assignment[i]);
                }
            }
            finally
            {
                Rand.PopState();
            }
            Log.Message($"{Tag}cells for the towns in the order they are taken (nearest first), shuffled with the world seed '{seed}': {string.Join(",", assignment)}");
        }

        private static void Fail(string key, string message)
        {
            if (flagged.Add(key)) problems.Add(message);
        }

        private static void Expect(string key, bool ok, string message)
        {
            if (!ok) Fail(key, message);
        }

        private static bool Bad(float f) => float.IsNaN(f) || float.IsInfinity(f);

        private static int CampaignDay() => startTick < 0 ? 0 : (SimClock.Now - startTick) / GenDate.TicksPerDay;

        private static float Days(int ticks) => ticks / (float)GenDate.TicksPerDay;

        // ---- Watching the production code ------------------------------------------------------------------------

        /// <summary>
        /// The four places silver changes hands, watched without changing them: what is taken from a client each day, what reaches the colony, what a convoy that turns back
        /// gives its town's holder, and what an ended record gives back. Applied only in this plan; a method that has moved is a problem of the plan, not a skipped check.
        /// </summary>
        private static void Watch()
        {
            var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".campaign");
            WatchOne(harmony, AccessTools.Method(typeof(Tributaries), "Accrue"), nameof(CampaignPatches.AccruePrefix), nameof(CampaignPatches.AccruePostfix));
            WatchOne(harmony, AccessTools.Method(typeof(Tributaries), "SettlePayment"), nameof(CampaignPatches.SettlePrefix), nameof(CampaignPatches.SettlePostfix));
            WatchOne(harmony, AccessTools.Method(typeof(Tributaries), "ReturnAccrued"), nameof(CampaignPatches.ReturnPrefix), nameof(CampaignPatches.ReturnPostfix));
            WatchOne(harmony, AccessTools.Method(typeof(PartyWorker_Tribute), nameof(PartyWorker_Tribute.ArrivedHome)), nameof(CampaignPatches.HomePrefix), null);
            WatchOne(harmony, AccessTools.Method(typeof(PartyWorker_Tribute), "Deliver", new[] { typeof(WorldParty), typeof(Map), typeof(bool) }), nameof(CampaignPatches.DeliverPrefix), null);
            WatchOne(harmony, AccessTools.Method(typeof(Tributaries), "Pay"), nameof(CampaignPatches.PayPrefix), null);
            WatchOne(harmony, AccessTools.Method(typeof(Tributaries), "Dispatch"), nameof(CampaignPatches.DispatchPrefix), null);
        }

        private static void WatchOne(Harmony harmony, MethodBase target, string prefix, string postfix)
        {
            if (target == null)
            {
                problems.Add($"the ledger watches a method that is not there ({prefix})");
                return;
            }
            try
            {
                harmony.Patch(target, prefix == null ? null : new HarmonyMethod(typeof(CampaignPatches), prefix), postfix == null ? null : new HarmonyMethod(typeof(CampaignPatches), postfix));
            }
            catch (Exception e)
            {
                problems.Add($"the ledger could not watch {target.Name}: {e.GetBaseException().Message}");
            }
        }

        /// <summary>The state a daily accrual starts from.</summary>
        internal struct AccrueState
        {
            public float accrued, arrears, treasury;
        }

        /// <summary>What an ended record's accrued silver did when it was let go: where it went is only known after (the owner's treasury moved, or it was lost).</summary>
        internal struct ReturnState
        {
            public float amount, treasury;
            public bool hasOwner;
        }

        /// <summary>
        /// A day's accrual, checked against its closed form: the town's share of the day's income, as much of it as the treasury holds above the reserve, the rest
        /// in arrears. What was taken is the ledger's debit.
        /// </summary>
        internal static void Accrued(TributaryRecord r, CompSettlementLife life, FactionState fs, float pace, AccrueState before)
        {
            if (!ledgers.TryGetValue(r.id, out Ledger ledger)) return;
            float take = r.accruedSilver - before.accrued;
            float treasury = fs?.treasury ?? 0f;
            LivingWorldTuningDef t = Tuning.T;
            float due = Tributaries.Share(r.rate) * life.population * t.taxPerCapitaPerDay * (0.4f + life.prosperity) * pace;
            string key = "accrue:" + r.id;
            if (Bad(take) || Bad(due) || Bad(treasury))
            {
                Fail(key + ":nan", $"{r.townName}: the accrual is not a number (take {take}, due {due}, treasury {treasury})");
                return;
            }
            float expected = Mathf.Min(due, Mathf.Max(0f, before.treasury - t.tributeTreasuryReserve));
            float slack = 0.05f + 1e-4f * due;
            Expect(key + ":take", Mathf.Abs(take - expected) <= slack, $"{r.townName}: the day's accrual took {take:F3} silver, its closed form is {expected:F3} (due {due:F3}, treasury {before.treasury:F1}, reserve {t.tributeTreasuryReserve:F0})");
            Expect(key + ":treasury", Mathf.Abs(before.treasury - treasury - take) <= slack, $"{r.townName}: the client's treasury fell by {before.treasury - treasury:F3}, the accrual took {take:F3}");
            Expect(key + ":arrears", Mathf.Abs(r.arrears - before.arrears - (due - take)) <= slack, $"{r.townName}: arrears grew by {r.arrears - before.arrears:F3}, what was due and not taken is {due - take:F3}");
            ledger.debited += take;
        }

        /// <summary>The ask a payment is made under, as the record stands when it falls due (the payment clears it).</summary>
        internal static void Paying(TributaryRecord r)
        {
            if (r == null) return;
            GoodsAsk ask = Tributaries.AskOf(r, out CommodityDef asked);
            payAsk[r.id] = (ask, asked);
        }

        /// <summary>
        /// A payment goes out (after the town's stores were debited): in every mode its goods are worth at most the cap and leave the commodity at or above what the town keeps; by what was asked,
        /// keep sends none and an asked commodity sends that one or none; with no ask it is counted as unasked (the daily ask may have missed the day). A bot-town payment while its famine is on carries no food.
        /// </summary>
        internal static void Dispatched(TributaryRecord r, CompSettlementLife life, int silver, CommodityDef goods, float units)
        {
            Row row = rows.FirstOrDefault(x => x.recordId == r.id);
            if (row == null) return;
            (GoodsAsk ask, CommodityDef asked) = payAsk.TryGetValue(r.id, out var made) ? made : (GoodsAsk.Auto, (CommodityDef)null);
            payAsk.Remove(r.id);
            bool any = goods != null && units > 0.0001f;
            string key = "goods:" + r.id + ":";
            if (any)
            {
                float value = units * goods.silverPerUnit;
                goodsTotal += value;
                goodsValue[goods] = (goodsValue.TryGetValue(goods, out float had) ? had : 0f) + value;
                Expect(key + "cap", value <= Tuning.T.tributeGoodsMaxValue + 0.01f, $"{row.town}: a payment carried {value:F1} in {goods.defName}, over the cap of {Tuning.T.tributeGoodsMaxValue:F0}");
                float kept = 1.2f * life.TargetStock(goods);
                Expect(key + "reserve", life.Stock(goods) >= kept - 0.01f, $"{row.town}: {goods.defName} fell to {life.Stock(goods):F1} with a payment, below the {kept:F1} the town keeps");
            }
            bool famine = row.cell == Cell.Bot && row.famine && !row.famineOver;
            if (famine) Expect(key + "famine", !(any && goods == LWDefOf.LW_Food), $"{row.town}: a payment carried food while its famine was on");
            switch (ask)
            {
                case GoodsAsk.Keep:
                    Expect(key + "keep", !any, $"{row.town}: a payment carried {goods?.defName} though its goods were to be kept");
                    break;
                case GoodsAsk.Commodity:
                    Expect(key + "asked", !any || goods == asked, $"{row.town}: a payment asked for {asked?.defName} carried {goods?.defName}");
                    if (famine && asked == LWDefOf.LW_Food && !any) goodsFamineShort++;
                    break;
                default:
                    goodsUnasked++;
                    break;
            }
        }

        /// <summary>The day's ask: a held town with no request pending that can be asked is asked what the campaign is set to (with no mode, nothing).</summary>
        private static void AskGoodsOf(TributaryRecord r, Settlement s)
        {
            if (goodsMode.Length == 0 || r.state != TributaryState.Held || r.goodsRequest != null || Tributaries.CannotAskGoods(r, s) != null) return;
            if (goodsMode == "keep") Tributaries.AskGoods(r, GoodsAsk.Keep, null);
            else Tributaries.AskGoods(r, GoodsAsk.Commodity, goodsAsked);
            if (r.goodsRequest != null) goodsAsks++;
        }

        /// <summary>
        /// A payment reached the colony (the record counts it): its silver is delivered. What the record was paid by it (its <c>paidTotal</c> delta) says how much: less than the silver
        /// is a payment whose drop pods failed after part of it was set down, and the rest, which the game destroys, is logged and ledgered as lost in the pods.
        /// </summary>
        internal static void Settled(TributaryRecord r, int silver, SettleState before)
        {
            if (r == null || !ledgers.TryGetValue(r.id, out Ledger ledger) || r.payments <= before.payments) return;
            float arrived = Mathf.Max(0f, r.paidTotal - before.paid);
            if (arrived + 0.5f >= silver)
            {
                ledger.delivered += silver;
                return;
            }
            ledger.delivered += arrived;
            ledger.lostPods += silver - arrived;
            Log.Message($"{Tag}day={CampaignDay()} {r.townName}: a payment of {silver} silver was partly lost in its drop pods, {arrived:F0} of it reached the colony ({silver - arrived:F0} destroyed: counted as lost in pods)");
        }

        /// <summary>An ended record let its accrued silver go: to the owner of the town (its treasury), or nowhere (logged lost by the game).</summary>
        internal static void Returned(LivingWorldComponent comp, TributaryRecord r, Settlement s, ReturnState before)
        {
            if (!ledgers.TryGetValue(r.id, out Ledger ledger) || before.amount <= 0f) return;
            if (!before.hasOwner)
            {
                ledger.lostAccrued += before.amount;
                return;
            }
            Faction owner = s != null && !s.Destroyed ? s.Faction : null;
            float now = owner != null ? comp.StateFor(owner)?.treasury ?? 0f : 0f;
            Expect("return:" + r.id, Mathf.Abs(now - before.treasury - before.amount) <= 0.05f, $"{r.townName}: {before.amount:F2} silver accrued went back to its owner, whose treasury rose by {now - before.treasury:F2}");
            ledger.returned += before.amount;
        }

        /// <summary>A convoy reached home: its silver is back on the record (accrued counts it), or in the treasury of whoever holds the town; with no town or owner to take it, it is lost.</summary>
        internal static void ConvoyHome(WorldParty p)
        {
            if (!ledgers.TryGetValue(p.recordId, out Ledger ledger)) return;
            Settlement home = p.Origin;
            CompSettlementLife life = home?.GetComponent<CompSettlementLife>();
            if (home == null || life == null || !life.initialized) return;
            LivingWorldComponent comp = Comp;
            TributaryRecord r = Tributaries.RecordById(p.recordId);
            Faction client = comp.FactionById(r?.clientFactionId ?? -1);
            if (r != null && r.state == TributaryState.Held && client != null && home.Faction == client) ledger.settled.Add(p.ID);
            else if (comp.StateFor(home.Faction) != null)
            {
                ledger.returned += p.silver;
                ledger.settled.Add(p.ID);
            }
            else return;
            ledger.convoys.Remove(p.ID);
        }

        /// <summary>A convoy sets its payment down at the colony (the settlement that follows counts it, or the loss shows as silver unaccounted for).</summary>
        internal static void ConvoyDelivers(WorldParty p)
        {
            if (!ledgers.TryGetValue(p.recordId, out Ledger ledger)) return;
            ledger.settled.Add(p.ID);
            ledger.convoys.Remove(p.ID);
        }

        // ---- The hourly step: taking the towns, watching them --------------------------------------------------------

        private static void Hourly()
        {
            try
            {
                LivingWorldComponent comp = Comp;
                if (comp == null || !comp.historyDone) return;
                if (startTick < 0)
                {
                    startTick = SimClock.Now;
                    Expect("cells", plan.Count <= Tuning.T.tributaryMax, $"{CellsVariable}: {plan.Count} towns, the colony holds at most {Tuning.T.tributaryMax}");
                    comp.RebuildIndexes(seedMissing: true); // as the agency cases begin: every town has its life before one is picked
                    raidsAtStart = Bridge.StatRaidsArrived;
                    tradesAtStart = Bridge.StatTradesArrived;
                    AssignCells();
                }
                if (!takingDone) TakeNext(comp);
                foreach (Row row in rows)
                    if (row.ending == Ending.None) Observe(comp, row);
                ScanConvoys(out _);
            }
            catch (Exception e)
            {
                Fail("hourly:" + e.GetType().Name + e.Message, $"hourly step: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
        }

        /// <summary>One town an hour, as the agency cases do it (a batch of map generations in one frame is a frame the watchdog sees).</summary>
        private static void TakeNext(LivingWorldComponent comp)
        {
            if (rows.Count >= plan.Count || SimClock.Now - startTick > TakeDays * GenDate.TicksPerDay)
            {
                FinishTaking();
                return;
            }
            if (Neighbourhood.Home == null) return;
            Settlement s = NextTown(comp, assignment[rows.Count] == Cell.NormalPeace);
            if (s == null)
            {
                FinishTaking();
                return;
            }
            attempted.Add(s.ID);
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            Faction owner = s.Faction;
            string tier = life.Tier.defName;
            float loot = LootEstimate(comp, life, owner);
            try
            {
                TributaryRecord r = Take(comp, s, out string why);
                if (r == null)
                {
                    takeFailures++;
                    Log.Message($"{Tag}{s.Label} of {owner.Name} could not be taken: {why}");
                    return;
                }
                Begin(comp, s, r, assignment[rows.Count], tier, loot);
            }
            catch (Exception e)
            {
                takeFailures++;
                Log.Message($"{Tag}{s.Label} of {owner.Name}: taking it threw {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
        }

        /// <summary>
        /// The nearest town (one the colony can reach first) that can be held and whose old masters will go on: a faction with another town, not a permanent enemy,
        /// not a former client, no quest, no map. Factions not yet taken from come first, so the old masters differ. For the cell that lays a road (<paramref name="needRoute"/>),
        /// towns the road planner can reach (a route within the player's limit of links) come first of all, then the same order.
        /// </summary>
        private static Settlement NextTown(LivingWorldComponent comp, bool needRoute)
        {
            Map home = Neighbourhood.Home;
            var taken = new HashSet<int>(rows.Select(x => x.oldFactionId));
            var route = new List<int>();
            Settlement best = null;
            (bool unroutable, bool again, bool far, float distance) bestKey = default;
            foreach (CompSettlementLife c in comp.activeSettlements)
            {
                Settlement s = c.Settlement;
                Faction f = s.Faction;
                if (!c.Active || f == null || f.def.permanentEnemy || s.HasMap || attempted.Contains(s.ID) || SettlementOps.Protected(s) || Tributaries.RecordFor(s.ID) != null || Tributaries.WasClient(f)) continue;
                if (SettlementOps.SettlementCount(f) < 2 || Tributaries.CannotHold(s) != null) continue;
                (bool unroutable, bool again, bool far, float distance) key = (false, taken.Contains(f.loadID), !Tributaries.ColonyFor(s).reachable, Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile));
                if (needRoute && Roads.Active && !Roads.Connected(home, s)) key.unroutable = !Roads.PlanRoute(home.Tile, s.Tile, Tuning.T.roadPlayerMaxEdges, route, out RouteReject _);
                if (best != null && key.CompareTo(bestKey) >= 0) continue;
                best = s;
                bestKey = key;
            }
            return best;
        }

        /// <summary>The real path: assault, the hold dialog's node answered Hold, the people walk out and the map goes, the transfer ticks. Null: the town was not held.</summary>
        private static TributaryRecord Take(LivingWorldComponent comp, Settlement s, out string why)
        {
            why = null;
            TributaryChecks.Assault a = TributaryChecks.Attack(s);
            try
            {
                Tributaries.TestProblems.Clear();
                Tributaries.TestChoice = HoldChoice.Hold;
                try
                {
                    SettlementDefeatUtility.CheckDefeated(s);
                }
                finally
                {
                    Tributaries.TestChoice = null;
                }
                if (Tributaries.TestProblems.Count > 0) why = string.Join("; ", Tributaries.TestProblems);
            }
            finally
            {
                s.GetComponent<CompSettlementLife>().mapGarrison = -1f; // a fixture raid: no aftermath charge on the fixture town
                TributaryChecks.Leave(a);
            }
            TributaryRecord r = Tributaries.RecordFor(s.ID);
            if (r == null)
            {
                why = why ?? "the hold choice made no record";
                return null;
            }
            for (int i = 0; i < 6 && r.state == TributaryState.Yielded; i++) Tributaries.Tick(comp, r);
            if (r.state != TributaryState.Held)
            {
                why = $"the record is {r.state} at stage {r.stage} after the transfer";
                return null;
            }
            return r;
        }

        /// <summary>A town is held: its row, its ledger, its cell's starting rate, the war or the peace of its cell, and the first line of its log.</summary>
        private static void Begin(LivingWorldComponent comp, Settlement s, TributaryRecord r, Cell cell, string tier, float loot)
        {
            Faction client = comp.FactionById(r.clientFactionId), old = comp.FactionById(r.oldFactionId);
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            // The cell's rate is the town's first (the first change is free); what the bot does after is counted.
            TributeRate start = StartRate(cell);
            if (r.rate != start)
            {
                Tributaries.SetRate(r, start);
                Expect("start rate:" + r.id, r.rate == start, $"{s.Label}: the rate could not be set to {start} (is {r.rate}): {Tributaries.CannotSetRate(r)}");
            }
            var row = new Row
            {
                recordId = r.id, townId = s.ID, oldFactionId = r.oldFactionId, clientFactionId = r.clientFactionId, town = s.Label, oldName = r.oldFactionName, tier = tier, cell = cell,
                heldTick = r.heldSinceTicks, resubmit = r.resubmit, lootEstimate = loot, startRate = r.rate, rate = r.rate, minRate = r.rate, maxRate = r.rate, lastRateTick = r.lastRateTick,
            };
            Expect("uniqueness", rows.All(x => x.townId != s.ID), $"{s.Label} was taken twice (a town the colony lost is never counted again)");
            rows.Add(row);
            ledgers[r.id] = new Ledger();
            row.warAtTake = client != null && old != null && Diplomacy.ActiveWar(comp, client, old) != null;
            if (AtPeace(cell)) KeepPeace(comp, row, r);
            else Expect("war:" + r.id, row.warAtTake && r.reconquestWarId >= 0, $"{s.Label} ({cell}) is not at war with {r.oldFactionName} though its cell is (war record {r.reconquestWarId}, old masters defeated {old?.defeated})");
            Log.Message($"{Tag}day=0 took {s.Label} ({tier}, {Mathf.RoundToInt(life.population)} people, garrison {Mathf.RoundToInt(life.garrison)}) from {r.oldFactionName} as {r.clientFactionName}: cell {cell}, record {r.id}, " +
                        $"rate {r.rate}, at war {row.warAtTake}, resubmission {r.resubmit}, loot of a raid {loot:F0}, colony reaches it {(Tributaries.ColonyFor(s).reachable ? "by land" : "by pods only")}");
        }

        private static void FinishTaking()
        {
            takingDone = true;
            int heavy = rows.Count(x => x.cell == Cell.HeavyWar), wanted = plan.Count(c => c == Cell.HeavyWar);
            Expect("shape", heavy >= Mathf.Min(3, wanted), $"only {heavy} towns of the Heavy-at-war cell were taken (3 are needed): the world gave too few towns ({takeFailures} attempts failed)");
            Expect("shape:all", rows.Count == plan.Count, $"{rows.Count} of the {plan.Count} towns of the plan were taken ({takeFailures} attempts failed)");
            Log.Message($"{Tag}taking done on day {CampaignDay()}: {rows.Count} of {plan.Count} towns ({string.Join(" ", rows.Select(x => x.cell.ToString()))}), {takeFailures} failed attempts");
        }

        private static TributeRate At(TributeRate r, int step) => (TributeRate)Mathf.Clamp((int)r + step, 0, (int)TributeRate.Heavy);

        // ---- Watching a town ----------------------------------------------------------------------------------

        /// <summary>
        /// The hour: how the record stands, how it ended if it did, and the facts that decide whether it counts as a fed Normal tributary. <paramref name="sample"/> false is the
        /// final pass of the run, which looks for an ending and the facts but adds no hour to the unrest samples.
        /// </summary>
        private static void Observe(LivingWorldComponent comp, Row row, bool sample = true)
        {
            TributaryRecord r = Tributaries.RecordById(row.recordId);
            if (r == null)
            {
                Ended(comp, row, null);
                return;
            }
            if (!r.Live)
            {
                Ended(comp, row, r);
                return;
            }
            var s = LivingWorldComponent.WorldObjectById(row.townId) as Settlement;
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            if (life == null || !life.initialized) return;
            if (life.hunger > 0.0001f) row.everHungry = true;
            if (r.abandonedUntilTick > SimClock.Now) row.everAbandoned = true;
            NoteSack(row, life);
            row.faithMax = Mathf.Max(row.faithMax, Faiths.UnrestTerm(life));
            if (!sample) return;
            row.unrestSum += life.unrest;
            row.unrestSamples++;
            row.unrestMax = Mathf.Max(row.unrestMax, life.unrest);
            if (life.unrest >= Tuning.T.tributaryRevoltUnrest) row.hoursAboveLine++;
        }

        /// <summary>The town's last sack since it was held (the world keeps one), with the severity it had when first seen.</summary>
        private static void NoteSack(Row row, CompSettlementLife life)
        {
            if (life.sackedTicks == FactionState.Never || life.sackedTicks < row.heldTick || life.sackedTicks == row.lastSackTick) return;
            row.lastSackTick = life.sackedTicks;
            row.lastSackSeverity = life.sackSeverity;
        }

        /// <summary>The town went back to its old masters by a rising of its people (A5's liberation), not by an army: they own it as its founders
        /// and the newest change of hands chronicled for the town is a liberation (an army's reclaim is LW_SettlementReclaimed and also leaves it unoccupied).</summary>
        internal static bool ReturnedByRising(LivingWorldComponent comp, int townId, Faction owner, int oldFactionId, CompSettlementLife life)
        {
            if (owner == null || owner.loadID != oldFactionId || life == null || life.Occupied) return false;
            List<ChronicleEntry> entries = comp.chronicle.entries;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                ChronicleEntry e = entries[i];
                if (e.worldObjectId != townId) continue;
                if (e.def == LWChronicleDefOf.LW_TownLiberated) return true;
                if (e.def == LWChronicleDefOf.LW_SettlementCaptured || e.def == LWChronicleDefOf.LW_SettlementReclaimed) return false;
            }
            return false;
        }

        /// <summary>
        /// The record is over (or gone): how it ended is read from the world now, within the hour. A revolt is the client turned hostile (Revolted) or the old masters having the town
        /// back by a rising of its people (Lost, they own it as its founders and the newest change of hands chronicled for it is a liberation, see <see cref="ReturnedByRising"/>);
        /// a recapture is any other owner than the client (the occupation of a conquest, or the old masters' army taking it back); a town gone is a razing.
        /// </summary>
        private static void Ended(LivingWorldComponent comp, Row row, TributaryRecord r)
        {
            row.endTick = r != null && r.endedTicks >= 0 ? r.endedTicks : SimClock.Now;
            if (r != null)
            {
                row.payments = r.payments;
                row.missed = r.missed;
                row.paid = r.paidTotal;
                row.endState = r.state;
            }
            var s = LivingWorldComponent.WorldObjectById(row.townId) as Settlement;
            Faction client = comp.FactionById(row.clientFactionId), owner = s != null && !s.Destroyed ? s.Faction : null;
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            if (r == null) (row.ending, row.endNote) = (Ending.Dropped, "the record is gone");
            else if (r.state == TributaryState.Revolted) (row.ending, row.endNote) = (Ending.BreakFree, $"{row.town} turned on the colony");
            else if (r.state == TributaryState.Released) (row.ending, row.endNote) = (Ending.Released, "released");
            else if (r.state != TributaryState.Lost) (row.ending, row.endNote) = (Ending.Other, r.state.ToString());
            else if (s == null || s.Destroyed) (row.ending, row.endNote) = (Ending.Razed, "the town is gone");
            else if (ReturnedByRising(comp, row.townId, owner, row.oldFactionId, life)) (row.ending, row.endNote) = (Ending.Liberated, $"{owner.Name} has it back as its founders");
            else if (owner != null && owner != client) (row.ending, row.endNote) = (Ending.Recaptured, $"{owner.Name} took it{(owner.loadID == row.oldFactionId ? " back" : "")}{(life != null && life.Occupied ? ", occupied" : "")}");
            else (row.ending, row.endNote) = (Ending.ClientDefeat, $"its client {(client == null ? "is gone" : client.defeated ? "was defeated" : "owns it")}");
            if (life != null) NoteSack(row, life); // a sack in the last hour before the end
            Log.Message($"{Tag}day={CampaignDay()} ended {row.town} ({row.cell}) after {Days(row.endTick - row.heldTick):F1} days: {row.ending} ({row.endNote}), rate {row.rate}, unrest max {row.unrestMax:F2}, payments {row.payments}/{row.missed} missed, " +
                        $"fed Normal {row.FedNormal} (abandoned {row.everAbandoned}, hungry {row.everHungry}, faith {row.faithMax:F2}, sacked {row.EverSacked})");
            Expect("fed normal:" + row.recordId, !(row.Revolt && row.FedNormalUnsacked(row.endTick)),
                $"{row.town}: a fed Normal tributary rose ({row.ending}: {row.endNote}); Normal the whole run, never abandoned, never hungry, not sacked within {Tuning.T.townScarFadeDays} days of the end{SackNote(row)}, no faith unrest, unrest max {row.unrestMax:F3}, {row.hoursAboveLine} hours above the line");
            if (row.Revolt && row.FedNormal && row.SackShows(row.endTick))
                Log.Message($"{Tag}day={CampaignDay()} {row.town}: a fed Normal tributary rose after it was sacked ({row.ending}), not a problem: {SackNote(row).TrimStart(',', ' ')}, unrest max {row.unrestMax:F3}, {row.hoursAboveLine} hours above the line");
        }

        /// <summary>The last sack of a town as the logs tell it: its day (of the campaign), its severity and how many days before the end it was.</summary>
        private static string SackNote(Row row) => !row.EverSacked ? "" :
            $", last sacked on day {Days(row.lastSackTick - startTick):F0} (severity {row.lastSackSeverity:F2}, {Days((row.endTick >= 0 ? row.endTick : SimClock.Now) - row.lastSackTick):F0} days before the end)";

        private static void NoteRate(Row row, TributaryRecord r)
        {
            row.rate = r.rate;
            row.minRate = (TributeRate)Mathf.Min((int)row.minRate, (int)r.rate);
            row.maxRate = (TributeRate)Mathf.Max((int)row.maxRate, (int)r.rate);
            row.lastRateTick = r.lastRateTick;
        }

        /// <summary>
        /// Convoys of the campaign's records: those carrying silver are noted, those that vanished with silver on them (and were never settled) are the ledger's lost convoys. Run by the
        /// hour and again before every ledger check: the production's daily step runs seven ticks past an hour, so a payment dispatched by the last step of the run (day 120) has no hourly
        /// scan after it (round 1: the gap of every town held to the end was that one convoy, 8 payments dispatched and 7 delivered). <paramref name="late"/> is the silver of the
        /// convoys this call noted for the first time.
        /// </summary>
        private static int ScanConvoys(out float late)
        {
            int noted = 0;
            late = 0f;
            foreach (WorldParty p in WorldParty.All)
                if (p.kind == LWPartyDefOf.LW_Tribute && !p.Destroyed && p.silver > 0.5f && ledgers.TryGetValue(p.recordId, out Ledger ledger) && !ledger.settled.Contains(p.ID) && !ledger.convoys.ContainsKey(p.ID))
                {
                    ledger.convoys[p.ID] = p.silver;
                    late += p.silver;
                    noted++;
                }
            foreach (KeyValuePair<int, Ledger> kv in ledgers)
                foreach (int id in kv.Value.convoys.Keys.ToList())
                {
                    if (WorldParty.All.Any(p => p.ID == id && !p.Destroyed)) continue;
                    kv.Value.lostConvoy += kv.Value.convoys[id];
                    Log.Message($"{Tag}a convoy of record {kv.Key} vanished with {kv.Value.convoys[id]:F0} silver on it and was never settled (a convoy lost to the world: counted)");
                    kv.Value.convoys.Remove(id);
                }
            return noted;
        }

        // ---- The daily step ------------------------------------------------------------------------------------

        /// <summary>One call a day: the colony kept alive, every town's day (the bot, the cell's events, the checks), the hire probe, the ledgers, and every 15 days the log.</summary>
        private static string Daily()
        {
            try
            {
                return DayOf();
            }
            catch (Exception e)
            {
                Fail("daily:" + e.GetType().Name + e.Message, $"daily step: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
                return null;
            }
        }

        private static string DayOf()
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || startTick < 0) return null;
            int day = CampaignDay();
            Map home = Neighbourhood.Home;
            if (home == null)
            {
                if (!colonyLost)
                {
                    colonyLost = true;
                    problems.Add($"day {day}: the colony has no home map any more (nobody is left to be paid)");
                }
                return null;
            }
            KeepAlive(home);
            int silver = Demands.ColonySilver(home);
            if (silverStart < 0) silverStart = silver;
            colonyWealth = home.PlayerWealthForStoryteller;
            foreach (Row row in rows)
                if (row.ending == Ending.None) TownDay(comp, row, day);
            TryHire(comp, home, day);
            UpdateHires(comp);
            KeepHire(comp);
            CheckLedgers();
            if (day > 0 && day % LogEvery == 0 && day != lastLogDay)
            {
                lastLogDay = day;
                LogDay(comp, day, silver);
            }
            return $"campaign day={day} live={rows.Count(x => x.ending == Ending.None)} revolts={rows.Count(x => x.Revolt)} recaptures={rows.Count(x => x.ending == Ending.Recaptured)} colonySilver={silver}";
        }

        /// <summary>The colony's people never starve or tire (nobody plays them for 120 days), so there is a colony to pay.</summary>
        private static void KeepAlive(Map home)
        {
            foreach (Pawn p in home.mapPawns.FreeColonistsSpawned)
            {
                if (p.needs?.food != null) p.needs.food.CurLevelPercentage = 1f;
                if (p.needs?.rest != null) p.needs.rest.CurLevelPercentage = 1f;
            }
        }

        private static void TownDay(LivingWorldComponent comp, Row row, int day)
        {
            TributaryRecord r = Tributaries.RecordById(row.recordId);
            var s = LivingWorldComponent.WorldObjectById(row.townId) as Settlement;
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            if (r == null || !r.Live || s == null || life == null || !life.initialized) return;
            FactionState fs = comp.StateFor(comp.FactionById(row.clientFactionId));
            CheckNumbers(row, r, life, fs);
            ObserveRate(row, r);
            if (r.state != TributaryState.Held) return;
            if (AtPeace(row.cell)) KeepPeace(comp, row, r);
            if (row.cell == Cell.NormalPeace)
            {
                if (!row.roadTried && day >= RoadDay) LayRoad(row, s);
                if (!row.aside && day >= AsideDay) StandAside(comp, row, r);
            }
            if (row.cell == Cell.Bot)
            {
                Famine(row, life, day);
                Policy(comp, row, r, s, life, day);
            }
            AskGoodsOf(r, s);
        }

        /// <summary>Nothing is NaN or out of its range, for the town, its record and its client's treasury.</summary>
        private static void CheckNumbers(Row row, TributaryRecord r, CompSettlementLife life, FactionState fs)
        {
            string k = "numbers:" + row.recordId + ":";
            var values = new (string name, float value)[]
            {
                ("population", life.population), ("prosperity", life.prosperity), ("garrison", life.garrison), ("unrest", life.unrest), ("hunger", life.hunger),
                ("accrued silver", r.accruedSilver), ("arrears", r.arrears), ("share days", r.shareDays), ("accrual days", r.accrualDays), ("paid", r.paidTotal), ("treasury", fs?.treasury ?? 0f),
            };
            foreach ((string name, float value) in values)
                Expect(k + name, !Bad(value), $"{row.town}: {name} is {value}");
            foreach (CommodityDef c in Commodities.All)
            {
                float stock = c.index < life.stock.Length ? life.stock[c.index] : 0f;
                Expect(k + "stock", !Bad(stock) && stock >= 0f, $"{row.town}: the stock of {c.defName} is {stock}");
            }
            if (values.Any(v => Bad(v.value))) return;
            Expect(k + "unrest range", life.unrest >= 0f && life.unrest <= 1f, $"{row.town}: unrest {life.unrest} is outside 0..1");
            Expect(k + "prosperity range", life.prosperity >= 0f && life.prosperity <= 1f, $"{row.town}: prosperity {life.prosperity} is outside 0..1");
            Expect(k + "population", life.population > 0f, $"{row.town}: population {life.population}");
            Expect(k + "garrison", life.garrison >= 0f, $"{row.town}: garrison {life.garrison}");
            Expect(k + "accrued", r.accruedSilver >= -0.01f && r.arrears >= -0.01f, $"{row.town}: accrued {r.accruedSilver} or arrears {r.arrears} is below zero");
            Expect(k + "days", r.accrualDays <= Tuning.T.tributeIntervalDays + 0.01f, $"{row.town}: {r.accrualDays} days accrued of {Tuning.T.tributeIntervalDays} (a payment was due)");
        }

        /// <summary>
        /// Nobody changes a rate but the bot, and never twice inside the lock: the rate the record has is the rate last seen unless the bot moved it today, and two changes are
        /// at least the interval apart (in days of tribute, as the lock counts them).
        /// </summary>
        private static void ObserveRate(Row row, TributaryRecord r)
        {
            if (r.rate == row.rate && r.lastRateTick == row.lastRateTick) return;
            Fail("rate:" + row.recordId, $"{row.town}: the rate went from {row.rate} to {r.rate} (changed at {r.lastRateTick}, last seen {row.lastRateTick}) and the campaign did not do it");
            NoteRate(row, r);
        }

        /// <summary>The campaign changed the rate (the bot): the lock must have been open for the days of tribute since the change before it.</summary>
        private static void MovedRate(Row row, TributaryRecord r)
        {
            if (row.lastRateTick != FactionState.Never)
            {
                float days = Days(r.lastRateTick - row.lastRateTick) * LivingWorldMod.Settings.pace;
                Expect("lock:" + row.recordId, days >= Tuning.T.tributeIntervalDays - 0.01f, $"{row.town}: the rate changed twice within {days:F1} days of tribute (the lock is {Tuning.T.tributeIntervalDays})");
            }
            row.rateChanges++;
            NoteRate(row, r);
        }

        // ---- What the cells do ---------------------------------------------------------------------------------

        /// <summary>
        /// The bot of the review (N3): above the line it lowers the rate a step, raises it when the unrest the next rate settles at stays clear of the warning line, and sends a gift when
        /// the town is restless and the colony can pay. It reads the lock (<see cref="Tributaries.CannotSetRate"/>) and logs the moves it was refused. It lowers at 0.05 below the revolt
        /// line (unrest moves 0.02 a day and a rate holds 15 days). It raises only when the unrest now plus what the next rate adds (the difference of the two rates' terms in
        /// <c>tributeUnrest</c>) is below the warning line less 0.03, never in the first 15 days after the town was taken (round 1: raised to Heavy on day 0 at 0.35, locked for 15 days
        /// while the unrest climbed to the line), and only when the town has settled (<see cref="RaiseOk"/>).
        /// </summary>
        private static void Policy(LivingWorldComponent comp, Row row, TributaryRecord r, Settlement s, CompSettlementLife life, int day)
        {
            LivingWorldTuningDef t = Tuning.T;
            float lowerAbove = t.tributaryRevoltUnrest - 0.05f;
            if (life.unrest >= t.tributaryWarnUnrest && Tributaries.CannotGift(r, s) == null)
            {
                int price = Tributaries.GiftPrice(life), before = r.lastGiftTick;
                Tributaries.SendGift(r);
                Expect("gift:" + row.recordId, r.lastGiftTick != before, $"{row.town}: a gift the colony could pay was not sent");
                if (r.lastGiftTick != before)
                {
                    row.gifts++;
                    row.giftSilver += price;
                    giftsSilver += price;
                }
            }
            TributeRate want = life.unrest >= lowerAbove ? At(r.rate, -1) : RaiseOk(comp, row, r, life) ? At(r.rate, +1) : r.rate;
            if (want == TributeRate.Suspended) want = TributeRate.Light; // the bot lowers a rate, it never gives the tribute up
            if (want == r.rate) return;
            string locked = Tributaries.CannotSetRate(r);
            if (locked != null)
            {
                row.botRefused++;
                Log.Message($"{Tag}day={day} bot: {row.town} at unrest {life.unrest:F2} wants {want} (is {r.rate}), refused: {locked}");
                return;
            }
            Tributaries.SetRate(r, want);
            Expect("bot move:" + row.recordId, r.rate == want, $"{row.town}: the rate was open to change ({want}) and stayed {r.rate}");
            if (r.rate != want) return;
            row.botMoves++;
            Log.Message($"{Tag}day={day} bot: {row.town} at unrest {life.unrest:F2} moved to {want}");
            MovedRate(row, r);
        }

        /// <summary>
        /// The bot may raise the rate a step: 15 days or more after the town was taken, the town settled (no hunger, and its unrest within 0.02 of the target the economy's own formula gives it
        /// now: unrest still climbing after a famine or a change says nothing about where it ends), and the unrest it would settle at (now + the next rate's term - this rate's) below the warning line less 0.03.
        /// </summary>
        private static bool RaiseOk(LivingWorldComponent comp, Row row, TributaryRecord r, CompSettlementLife life)
        {
            TributeRate next = At(r.rate, +1);
            if (next == r.rate || Days(SimClock.Now - row.heldTick) < BotWaitDays) return false;
            if (life.hunger > 0f || Mathf.Abs(life.unrest - CurrentUnrestTarget(comp, life)) > 0.02f) return false;
            List<float> terms = Tuning.T.tributeUnrest;
            float predicted = life.unrest + Term(terms, next) - Term(terms, r.rate);
            return predicted < Tuning.T.tributaryWarnUnrest - 0.03f;
        }

        /// <summary>The unrest target the daily step would give the town now: <see cref="SettlementEconomy.UnrestTarget"/> over the town's own numbers (the occupation term mirrors the literal in <c>DailyStep</c>).</summary>
        private static float CurrentUnrestTarget(LivingWorldComponent comp, CompSettlementLife life)
        {
            float occupation = life.Occupied && SimClock.Now - life.occupiedSinceTicks < GenDate.TicksPerYear * 3 ? 0.45f : 0f;
            return SettlementEconomy.UnrestTarget(life.hunger, comp.AtWar(comp.StateFor(life.Settlement.Faction)), life.prosperity, occupation, Faiths.UnrestTerm(life), Tributaries.UnrestTerm(life), DrugTrade.UnrestTerm(life));
        }

        private static float Term(List<float> terms, TributeRate rate) => terms == null || terms.Count == 0 ? 0f : terms[Mathf.Min((int)rate, terms.Count - 1)];

        /// <summary>Peace with the old masters, forced each day it is needed (the world's own diplomacy declares a new war now and then): the war ends, the pair is neutral.</summary>
        private static void KeepPeace(LivingWorldComponent comp, Row row, TributaryRecord r)
        {
            Faction old = comp.FactionById(r.oldFactionId), client = comp.FactionById(r.clientFactionId);
            if (old == null || client == null || old.defeated) return;
            if (!old.HostileTo(client) && Diplomacy.ActiveWar(comp, client, old) == null) return;
            Log.Message($"{Tag}day={CampaignDay()} peace between {old.Name} and {row.town} is made{(row.peaceAgain > 0 ? " again (a war was declared since)" : "")}");
            row.peaceAgain++;
            Diplomacy.MakePeace(comp, old, client);
            if (old.HostileTo(client) || Diplomacy.ActiveWar(comp, client, old) != null)
            {
                row.peaceFailed++;
                Fail("peace:" + row.recordId, $"{row.town}: peace with {old.Name} could not be made (hostile {old.HostileTo(client)})");
            }
        }

        /// <summary>A road from the colony to the town (the unrest term is lower for a town joined to it): laid link by link as the road tests do, when the world can have one.</summary>
        private static void LayRoad(Row row, Settlement town)
        {
            row.roadTried = true;
            Map home = Neighbourhood.Home;
            if (!Roads.Active || home == null)
            {
                row.roadNote = "roads are off";
                return;
            }
            if (Roads.Connected(home, town))
            {
                row.roadLaid = true;
                row.roadNote = "joined already";
                return;
            }
            var route = new List<int>();
            if (!Roads.PlanRoute(home.Tile, town.Tile, Tuning.T.roadPlayerMaxEdges, route, out RouteReject why))
            {
                row.roadNote = "no route: " + why;
                Fail("road:" + row.recordId, $"{row.town}: the road to the colony cannot be planned ({why}, {Find.WorldGrid.ApproxDistanceInTiles(home.Tile, town.Tile):F0} tiles away, the player's limit is {Tuning.T.roadPlayerMaxEdges} links), though the cell was given a town the planner could reach when the world had one");
                return;
            }
            for (int i = 0; i + 1 < route.Count; i++) Roads.LaySegment(route[i], route[i + 1], LWRoadDefOf.StoneRoad, player: true);
            row.roadLaid = Roads.Connected(home, town);
            row.roadNote = row.roadLaid ? $"{route.Count - 1} links laid" : $"{route.Count - 1} links laid and the town is still not joined";
            Expect("road:" + row.recordId, row.roadLaid, $"{row.town}: a road of {route.Count - 1} links was laid and the town is not joined to the colony");
        }

        /// <summary>
        /// A war between the town's client and a faction the colony is at peace with, as the game would start one: the letter comes, and the colony stands aside (the A5 path:
        /// the town is left to its fate for 60 days). The war ends at once, it is not the world's.
        /// </summary>
        private static void StandAside(LivingWorldComponent comp, Row row, TributaryRecord r)
        {
            row.aside = true;
            Faction client = comp.FactionById(r.clientFactionId);
            Faction third = comp.factionStates.Select(f => f.faction).FirstOrDefault(f => f != null && f != client && !f.IsPlayer && !f.defeated && f.loadID != r.oldFactionId && Diplomacy.Diplomatic(f)
                                                                                       && FactionState.IsSimulated(f) && !f.HostileTo(Faction.OfPlayer) && !Tributaries.WasClient(f)
                                                                                       && (fixture == null || (f.loadID != fixture.hirerId && f.loadID != fixture.enemyId))); // not the hire probe's pair: its hirer may be a hostile faction made neutral for it
            if (client == null || third == null)
            {
                Log.Message($"{Tag}day={CampaignDay()} no faction at peace with the colony to make a war letter of for {row.town}");
                return;
            }
            War war = Diplomacy.StartWar(comp, third, client, "a war for the campaign", ancient: false, announce: false);
            ChoiceLetter_TributaryWar letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TributaryWar>().FirstOrDefault(l => l.recordId == r.id && l.warId == war.id);
            Expect("aside letter:" + row.recordId, letter != null, $"{row.town}: no war letter for a war with {third.Name}, a faction the colony is at peace with");
            if (letter != null)
            {
                Tributaries.StandAside(letter);
                row.asideDone = true;
                Find.LetterStack.RemoveLetter(letter);
                Expect("aside:" + row.recordId, r.abandonedUntilTick > SimClock.Now, $"{row.town}: the colony stood aside and the town is not left to its fate");
                row.everAbandoned = true;
            }
            Diplomacy.EndWar(war, null);
            Log.Message($"{Tag}day={CampaignDay()} {row.town}: a war with {third.Name} was left to the town (abandoned until {Days(r.abandonedUntilTick - SimClock.Now):F0} days from now)");
        }

        /// <summary>Ten days without food in the town (its fields give nothing, its stores are empty): hunger in the unrest target and the economy, then the town's profile is worked out again.</summary>
        private static void Famine(Row row, CompSettlementLife life, int day)
        {
            int food = LWDefOf.LW_Food.index;
            if (day >= FamineFrom && day < FamineTo)
            {
                row.famine = true;
                life.productionPerCapita[food] = 0f;
                life.stock[food] = 0f;
            }
            else if (row.famine && !row.famineOver)
            {
                row.famineOver = true;
                SettlementEconomy.RecomputeProfile(life);
            }
        }

        // ---- Hires -----------------------------------------------------------------------------------------------

        /// <summary>
        /// The hire price the colony is charged, measured on the real path: a faction at peace with the colony that fights an enemy of it is hired for the offer the dialog shows (the
        /// silver is put in the colony's stores when it has too little, and counted as injected), and the contract is followed to its end. When the world has no such pair the probe
        /// makes one (<see cref="SetUpHire"/>: a pair of towns in range of each other, with the hirer's goodwill and garrison, the war and the enemy's hostility the offer needs, through the same
        /// calls the game uses) and puts it all back when the contract is over. One contract at a time; a refusal (the hirer's chance) lets it try again, up to <see cref="HireTries"/> sends.
        /// </summary>
        private static void TryHire(LivingWorldComponent comp, Map home, int day)
        {
            if (day < nextHireDay || !takingDone || hires.Count >= HireTries || hires.Count(h => h.accepted) >= HireMax) return;
            if (!HiredBands.Enabled)
            {
                if (!hireOffTold) Log.Message($"{Tag}hiring is off ({HiredBands.WhyOff()}): no hire price to measure");
                hireOffTold = true;
                return;
            }
            if (fixture != null || hires.Any(h => HiredBands.ById(comp, h.id)?.Active == true)) return; // one contract at a time; a pair the probe set up stays as it is until its contract is over
            nextHireDay = day + HireEvery;
            var why = new List<string>();
            foreach (FactionState hs in comp.factionStates)
            {
                Faction hirer = hs.faction;
                if (hirer == null || hirer.IsPlayer || hirer.defeated || hirer.HostileTo(Faction.OfPlayer) || Tributaries.IsClient(hirer)) continue;
                foreach (HireOffer o in HiredBands.Offers(hirer))
                {
                    if (o.cannot != null)
                    {
                        why.Add($"{hirer.Name} against {o.enemy?.Name}: {o.cannot}");
                        continue;
                    }
                    if (SendHire(home, day, o, "world")) return;
                }
            }
            if (SetUpHire(comp, home, day, why)) return;
            hireWhy = string.Join("; ", why.Take(6));
            Log.Message($"{Tag}day={day} hire: no faction at peace with the colony had an enemy of it to fight, and none could be set up ({(why.Count == 0 ? "no pair of factions fits" : hireWhy)})");
        }

        /// <summary>A relation of two factions as it stood: its kind and its base goodwill, each way (a to b, b to a).</summary>
        private struct Rel
        {
            public FactionRelationKind kindAB, kindBA;
            public int goodwillAB, goodwillBA;

            public bool Same(Rel o) => kindAB == o.kindAB && kindBA == o.kindBA && goodwillAB == o.goodwillAB && goodwillBA == o.goodwillBA;

            public override string ToString() => $"{kindAB}/{kindBA}, goodwill {goodwillAB}/{goodwillBA}";
        }

        /// <summary>
        /// The probe's own pair of factions and town: what it changed, to put back. The factions and the war are kept by id and found again at each use (the halfway save replaces every
        /// faction and every war record; an object kept across it is a dead one that vanilla logs errors for).
        /// </summary>
        private sealed class HireFixture
        {
            public int hirerId = -1, enemyId = -1, warId = -1;
            public string hirerName, enemyName;
            /// <summary>hirerRaised: the hirer's relation with the colony was changed (made neutral when it was hostile, and/or its goodwill raised), to put back.</summary>
            public bool ownWar, enemyMadeHostile, hirerRaised;
            /// <summary>The relations before the probe touched them: the hirer's with the enemy (put back only when the war was the probe's), the enemy's and the hirer's with the colony.</summary>
            public Rel hirerEnemy, enemyColony, hirerColony;
            public int contractId = -1;
            /// <summary>The ids of the wars between the pair that were there before the probe (kept at the end; a war between them that is not one of these and not the probe's own is a replacement the world's reconcile started).</summary>
            public List<int> priorWars = new List<int>();
            /// <summary>The hirer's relation with the enemy as <see cref="KeepHire"/> found it when the world had made peace (what a war that was not the probe's goes back to).</summary>
            public Rel? peaceFound;
            /// <summary>The pair's wars and relations as <see cref="BeforeSave"/> saw them (null: no save yet), for the load to be compared with.</summary>
            public string atSave;
            /// <summary>The world made the hirer hostile again and it now has state a kind change would destroy (<see cref="NeutralLoss"/>): <see cref="KeepHire"/> leaves it hostile (told once).</summary>
            public bool leftHostile;
            /// <summary>The hirer's town whose garrison was raised (by id), what it was, and how many men were added.</summary>
            public int townId = -1;
            public float garrisonWas, garrisonAdded;
            public string townName;
        }

        /// <summary>The factions of a fixture as the world has them now; false when one is gone.</summary>
        private static bool Resolve(LivingWorldComponent comp, HireFixture fx, out Faction hirer, out Faction enemy)
        {
            hirer = comp.FactionById(fx.hirerId);
            enemy = comp.FactionById(fx.enemyId);
            return hirer != null && enemy != null;
        }

        private static War WarOf(LivingWorldComponent comp, HireFixture fx) => fx.warId < 0 ? null : comp.wars.FirstOrDefault(w => w.id == fx.warId);

        private static Rel RelOf(Faction a, Faction b)
        {
            FactionRelation ab = a.RelationWith(b), ba = b.RelationWith(a);
            return new Rel { kindAB = ab.kind, kindBA = ba.kind, goodwillAB = ab.baseGoodwill, goodwillBA = ba.baseGoodwill };
        }

        /// <summary>A hire's quote was the minimum price (nothing about the per-point price can be read from it).</summary>
        private static bool Floored(int price) => price <= Tuning.T.hireMinPrice;

        /// <summary>
        /// What the probe raises a hirer's town to: enough men that the band (<c>hireShare</c> of the garrison) at the lowest temper still costs more than <c>hireMinPrice</c> at
        /// <c>hirePricePerPoint</c>, so the quote reads the per-point price and not the floor (never fewer than a band's <see cref="HireNeed"/>); a full step of 50 silver over the floor, for the rounding to 50.
        /// </summary>
        private static float HireGarrison()
        {
            LivingWorldTuningDef t = Tuning.T;
            float clears = (t.hireMinPrice + 50f) / Mathf.Max(0.0001f, t.hireShare * t.hirePricePerPoint * HireLowestTemper);
            return Mathf.Max(HireNeed, Mathf.Ceil(clears));
        }

        /// <summary>A town of a faction the colony could hire, and a town of another faction within the band's range of it.</summary>
        private struct HirePair
        {
            public CompSettlementLife from, to;
            public float distance;
        }

        /// <summary>
        /// Every (hirer town, target town) pair the probe could use, nearest first: the hirer's faction can talk, is not hostile to the colony and is not a client or former client of it, the
        /// target is a town of another faction (not a client's, not protected) within <see cref="HiredBands.Range"/> of the hirer's town. The old masters and the clients of the campaign's
        /// own towns are left out of both sides (the probe makes its enemy hostile and gives it a second war: that would change the cells the campaign measures) unless
        /// <paramref name="withCampaign"/>, the fallback for a world with nothing else. With <paramref name="withHostile"/> (the last tiers) a faction hostile to the colony is a hirer too
        /// when it is not a permanent enemy (the probe makes it neutral for the hire); a client or former client stays out in every tier, and the campaign's factions unless <paramref name="withCampaign"/> too (the last tier).
        /// <paramref name="census"/> counts what each filter took out (the reason when there is no pair at all); <paramref name="allOutByKind"/>: no faction is a hirer and none is held back for being hostile (every faction is
        /// the player's or defeated, cannot talk, is a client or former client, or has no town on this layer), so the world has no subject for the probe whatever the pairs.
        /// </summary>
        private static List<HirePair> HirePairs(LivingWorldComponent comp, Map home, bool withCampaign, bool withHostile, out string census, out bool allOutByKind)
        {
            Faction player = Faction.OfPlayer;
            var campaign = new HashSet<int>(rows.SelectMany(x => new[] { x.oldFactionId, x.clientFactionId }));
            int factions = 0, unfit = 0, notDiplomatic = 0, campaignFactions = 0, hostile = 0, clients = 0, noTown = 0, hirers = 0, madeNeutral = 0, keptHostile = 0;
            var keptWhy = new SortedDictionary<string, int>();
            int tUnfit = 0, tClients = 0, tInactive = 0, tProtected = 0, tLayer = 0;
            var from = new List<CompSettlementLife>();
            var to = new List<CompSettlementLife>();
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                if (f == null) continue;
                factions++;
                if (f.IsPlayer || f.defeated)
                {
                    unfit++;
                    tUnfit++;
                    continue;
                }
                if (!Diplomacy.Diplomatic(f))
                {
                    notDiplomatic++;
                    tUnfit++;
                    continue;
                }
                if (campaign.Contains(f.loadID))
                {
                    campaignFactions++;
                    if (!withCampaign) continue;
                }
                if (Tributaries.IsClient(f)) tClients++;
                else
                    foreach (CompSettlementLife t in fs.settlements)
                    {
                        if (!t.Active || t.Settlement.Faction != f) tInactive++;
                        else if (SettlementOps.Protected(t.Settlement)) tProtected++;
                        else if (t.Settlement.Tile.Layer != home.Tile.Layer) tLayer++;
                        else to.Add(t);
                    }
                bool hostileToColony = f.HostileTo(player);
                if (hostileToColony && !(withHostile && !f.def.permanentEnemy)) hostile++;
                else if (Tributaries.IsClient(f) || Tributaries.WasClient(f)) clients++;
                else if (hostileToColony && NeutralLoss(f) is string loss)
                {
                    keptHostile++;
                    keptWhy[loss] = keptWhy.TryGetValue(loss, out int n) ? n + 1 : 1;
                }
                else
                {
                    int before = from.Count;
                    foreach (CompSettlementLife t in fs.settlements)
                        if (t.Active && t.Settlement.Faction == f && t.Settlement.Tile.Layer == home.Tile.Layer) from.Add(t);
                    if (from.Count == before) noTown++;
                    else
                    {
                        hirers++;
                        if (hostileToColony) madeNeutral++;
                    }
                }
            }
            var pairs = new List<HirePair>();
            int sameFaction = 0, far = 0;
            float nearestFar = float.MaxValue;
            foreach (CompSettlementLife a in from)
                foreach (CompSettlementLife b in to)
                {
                    if (a.Settlement.Faction == b.Settlement.Faction)
                    {
                        sameFaction++;
                        continue;
                    }
                    float d = Find.WorldGrid.ApproxDistanceInTiles(a.Settlement.Tile, b.Settlement.Tile);
                    if (d > HiredBands.Range)
                    {
                        far++;
                        nearestFar = Mathf.Min(nearestFar, d);
                    }
                    else pairs.Add(new HirePair { from = a, to = b, distance = d });
                }
            allOutByKind = hirers == 0 && hostile == 0 && keptHostile == 0;
            pairs = pairs.OrderBy(x => x.distance).ThenBy(x => x.from.Settlement.ID).ThenBy(x => x.to.Settlement.ID).ToList();
            census = $"{factions} factions: hirers {hirers} with {from.Count} towns (out: player or defeated {unfit}, cannot talk {notDiplomatic}, the campaign's old masters and clients {campaignFactions}{(withCampaign ? " (let in: nothing else fit)" : " (kept out)")}, hostile to the colony {hostile}{(withHostile ? $", made neutral for the probe {madeNeutral}, left hostile because vanilla would destroy or cancel something of theirs {keptHostile}{(keptHostile > 0 ? " (" + string.Join(", ", keptWhy.Select(k => k.Value + " " + k.Key)) + ")" : "")}" : "")}, client or former client {clients}, no town on this layer {noTown}); " +
                     $"{to.Count} target towns (out: faction unfit {tUnfit}, client's {tClients}, inactive {tInactive}, protected {tProtected}, other layer {tLayer}); " +
                     $"{from.Count * to.Count} town pairs: same faction {sameFaction}, farther than {HiredBands.Range:F0} tiles {far}{(far > 0 ? $" (the nearest {nearestFar:F1})" : "")}, in range {pairs.Count}";
            return pairs;
        }

        /// <summary>What one try of <see cref="SetUpHire"/> remembers across its tiers: the pairs already looked at, the hirers that cannot be sent to, and the hostile ones that stay hostile.</summary>
        private sealed class HireTry
        {
            public readonly HashSet<long> seen = new HashSet<long>();
            public readonly Dictionary<int, string> cannotSend = new Dictionary<int, string>();
            public readonly HashSet<int> cannotNeutral = new HashSet<int>();
        }

        private static long PairKey(HirePair p) => ((long)p.from.Settlement.ID << 32) | (uint)p.to.Settlement.ID;

        /// <summary>The tiers of <see cref="SetUpHire"/>, in order: what <see cref="HirePairs"/> is asked for and how the log names it.</summary>
        private static readonly (string name, bool withCampaign, bool withHostile)[] HireTiers =
        {
            ("a hirer at peace with the colony", false, false),
            ("the pairs that include the campaign's old masters and clients", true, false),
            ("a hirer hostile to the colony, made neutral for the probe", false, true),
            ("a campaign old master hostile to the colony, made neutral for the probe", true, true),
        };

        /// <summary>
        /// The world has no pair to hire: the probe picks one by geography (<see cref="HirePairs"/>, nearest first) and makes the rest true for it, through the calls the game and the hire cases
        /// use: a hirer hostile to the colony (the last two tiers, see <see cref="HirePairs"/>) is made neutral with it, its goodwill with the colony is raised to <c>hireMinGoodwill</c> when it is short (as <c>DiplomacyChecks.Relation</c> makes peace), the
        /// enemy is made hostile to the colony when it is not (the offer needs it) and to the hirer (a war record by <see cref="Diplomacy.StartWar"/> and the relation through vanilla's
        /// goodwill), and the hirer's town gets <see cref="HireGarrison"/> men (enough for the quote to clear the minimum price) when it has fewer. A tier that sends nothing (no pair at all, or
        /// every pair refused, or none the envoy and the band can reach, or a hirer that cannot be sent to) hands over to the next, so a tier is decided by what it could send and not by what it listed; no pair is tried
        /// twice in one try and each tier has its own bound of <see cref="HireTrials"/>. The pairs with no source the envoy and the band can reach are left alone (no war is started for them)
        /// and counted. When the last tier has no hirer at all and holds none back for being hostile, every faction is out by kind and <see cref="hireNoSubject"/> is set (the summary warns and does not fail). The first pair whose offer the dialog can make is sent; every pair that is refused is logged with the reason and put back at once. What stays changed is put back by
        /// <see cref="RestoreHire"/>, which asserts each relation (kind and goodwill, both ways) equals the one snapshotted.
        /// </summary>
        private static bool SetUpHire(LivingWorldComponent comp, Map home, int day, List<string> why)
        {
            var attempt = new HireTry();
            string passed = null;
            hireNoSubject = false;
            foreach ((string name, bool withCampaign, bool withHostile) tier in HireTiers)
            {
                List<HirePair> pairs = HirePairs(comp, home, tier.withCampaign, tier.withHostile, out string census, out bool allOutByKind);
                if (pairs.Count == 0)
                {
                    why.Add($"{tier.name}: no pair of towns fits: {census}");
                    Log.Message($"{Tag}day={day} hire: {tier.name}: no candidate pair of towns: {census}");
                    if (tier.withCampaign && tier.withHostile) hireNoSubject = allOutByKind;
                    continue;
                }
                if (passed != null) Log.Message($"{Tag}day={day} hire: nothing could be sent with {passed}; trying {tier.name}: {census}");
                if (TryPairs(comp, home, day, pairs, attempt, tier.name, why)) return true;
                passed = passed == null ? tier.name : passed + " or " + tier.name;
            }
            return false;
        }

        /// <summary>One tier of <see cref="SetUpHire"/>: the pairs in order, each one set up and offered until one is sent. False: none was.</summary>
        private static bool TryPairs(LivingWorldComponent comp, Map home, int day, List<HirePair> pairs, HireTry attempt, string tier, List<string> why)
        {
            Faction player = Faction.OfPlayer;
            float garrisonTo = HireGarrison();
            // The pairs not tried are counted, not logged one by one (a dense world has hundreds).
            int trials = 0, later = 0, noSource = 0, cannotTalk = 0, seenBefore = 0, stuck = 0;
            foreach (HirePair p in pairs)
            {
                if (!attempt.seen.Add(PairKey(p)))
                {
                    seenBefore++;
                    continue;
                }
                Faction hirer = p.from.Settlement.Faction, enemy = p.to.Settlement.Faction;
                string pair = $"{hirer.Name} ({p.from.Settlement.Label}) against {enemy.Name} ({p.to.Settlement.Label}), {p.distance:F1} tiles apart";
                if (!attempt.cannotSend.TryGetValue(hirer.loadID, out string cannot))
                {
                    attempt.cannotSend[hirer.loadID] = cannot = PlayerDiplomacy.CannotSend(hirer);
                    if (cannot != null) Refuse(why, day, $"{hirer.Name} (all its pairs)", cannot);
                }
                if (cannot != null)
                {
                    cannotTalk++;
                    continue;
                }
                if (attempt.cannotNeutral.Contains(hirer.loadID))
                {
                    stuck++;
                    continue;
                }
                if (trials >= HireTrials)
                {
                    later++;
                    continue;
                }
                // The source and the road are checked before anything is changed: a pair with no source makes no war, no hostility and no goodwill.
                if (SourceProblem(home, p) != null)
                {
                    noSource++;
                    continue;
                }
                trials++;
                bool enemyWasNeutral = !enemy.HostileTo(player);
                var fx = new HireFixture
                {
                    hirerId = hirer.loadID, enemyId = enemy.loadID, hirerName = hirer.Name, enemyName = enemy.Name,
                    hirerEnemy = RelOf(hirer, enemy), enemyColony = RelOf(enemy, player), hirerColony = RelOf(hirer, player),
                    priorWars = comp.wars.Where(w => w.Between(hirer.loadID, enemy.loadID)).Select(w => w.id).ToList(),
                };
                var did = new List<string>();
                if (hirer.HostileTo(player))
                {
                    // Checked before every making neutral: vanilla's kind change destroys the sites that must remain hostile (and cannot be undone by putting the relation back).
                    if (NeutralLoss(hirer) is string loss)
                    {
                        attempt.cannotNeutral.Add(hirer.loadID);
                        trials--;
                        stuck++;
                        Refuse(why, day, $"{hirer.Name} (all its pairs)", $"the hirer is hostile to the colony and was left so: {loss}");
                        continue;
                    }
                    fx.hirerRaised = true;
                    Relation(hirer, player, hostile: false);
                    did.Add($"{hirer.Name} made neutral with the colony (was {fx.hirerColony})");
                    if (hirer.HostileTo(player))
                    {
                        // Vanilla would not do it (a goodwill situation caps its goodwill below 0): none of the hirer's other pairs would be made neutral either.
                        attempt.cannotNeutral.Add(hirer.loadID);
                        trials--;
                        stuck++;
                        Refuse(why, day, $"{hirer.Name} (all its pairs)", "the hirer is hostile to the colony and could not be made neutral", did);
                        RestoreHire(comp, fx);
                        continue;
                    }
                }
                if (hirer.PlayerGoodwill < Tuning.T.hireMinGoodwill)
                {
                    fx.hirerRaised = true;
                    RaiseGoodwill(hirer, player, Math.Max(20, Tuning.T.hireMinGoodwill));
                    did.Add($"{hirer.Name}'s goodwill with the colony raised from {fx.hirerColony.goodwillAB} to {hirer.PlayerGoodwill} (it wants {Tuning.T.hireMinGoodwill})");
                }
                if (enemyWasNeutral)
                {
                    fx.enemyMadeHostile = true;
                    Relation(enemy, player, hostile: true);
                    did.Add($"{enemy.Name} made hostile to the colony");
                }
                War war = Diplomacy.ActiveWar(comp, hirer, enemy);
                fx.ownWar = war == null;
                if (fx.ownWar) war = Diplomacy.StartWar(comp, hirer, enemy, "a war for the hire probe", ancient: false, announce: false);
                fx.warId = war?.id ?? -1;
                Relation(hirer, enemy, hostile: true);
                did.Add($"{hirer.Name} at war with {enemy.Name}{(fx.ownWar ? "" : " already")}");
                if (p.from.garrison < garrisonTo)
                {
                    fx.townId = p.from.Settlement.ID;
                    fx.townName = p.from.Settlement.Label;
                    fx.garrisonWas = p.from.garrison;
                    fx.garrisonAdded = garrisonTo - p.from.garrison;
                    p.from.garrison = garrisonTo;
                    did.Add($"the garrison of {fx.townName} raised from {fx.garrisonWas:F0} to {garrisonTo:F0} (a band needs {HireNeed:F0}; {garrisonTo:F0} makes the quote clear the minimum price of {Tuning.T.hireMinPrice} at the lowest temper)");
                }
                HireOffer o = HiredBands.Offers(hirer, p.to.Settlement).FirstOrDefault();
                if (o.hirer == null || o.cannot != null)
                {
                    Refuse(why, day, pair, o.hirer == null ? "no offer" : o.cannot, did);
                    RestoreHire(comp, fx);
                    continue;
                }
                fixture = fx;
                if (SendHire(home, day, o, $"set up, {pair}: {string.Join(", ", did)}")) return true;
                fixture = null;
                Refuse(why, day, pair, "the offer could not be sent", did);
                RestoreHire(comp, fx);
            }
            if (later + noSource + cannotTalk + stuck + seenBefore > 0)
            {
                string left = $"{tier}: {trials} pairs tried and none sent; not tried: {later} left for later (the probe tries {HireTrials} a tier at one go), {noSource} with no source the band and the envoy can reach, {cannotTalk} of a hirer that cannot be sent to, " +
                              $"{stuck} of a hostile hirer that stays hostile, {seenBefore} already looked at in an earlier tier";
                why.Add(left);
                Log.Message($"{Tag}day={day} hire: {left}");
            }
            return false;
        }

        /// <summary>
        /// What vanilla's <c>Faction.Notify_RelationKindChanged</c> does to a hostile faction that is made neutral with the colony (and again when it is made hostile) that putting the relation back
        /// does not undo; null when the faction has none of it. Sites of the faction with <c>factionMustRemainHostile</c> and no map are destroyed (and a letter is sent whatever the probe asks for),
        /// quests tied to the faction get <c>BecameHostileToPlayer</c>, a lord of it on a map is told its relations changed, its pawns on a map (and those it holds) have their guest status
        /// reset when it is hostile again, an active trade request of one of its objects is disabled and its passing ships leave. A faction with any of these is left hostile.
        /// </summary>
        private static string NeutralLoss(Faction f)
        {
            if (Find.WorldObjects.Sites.Any(s => s.factionMustRemainHostile && s.Faction == f && !s.HasMap)) return "a site of it must remain hostile and would be destroyed";
            if (f.questTags != null && f.questTags.Count > 0) return "quests are tied to it";
            foreach (Map m in Find.Maps)
            {
                if (m.lordManager.lords.Any(l => l.faction == f)) return "a lord of it is on a map";
                if (m.mapPawns.AllPawns.Any(p => p.Faction == f || p.HostFaction == f)) return "its pawns are on a map";
                if (m.passingShipManager.passingShips.Any(s => s.Faction == f)) return "its ship is passing";
            }
            if (Find.WorldObjects.AllWorldObjects.Any(o => o.Faction == f && o.GetComponent<TradeRequestComp>()?.ActiveRequest == true)) return "it has an active trade request";
            return null;
        }

        /// <summary>What keeps the band from the target or the envoy from the source town of a pair (null: nothing). The pair's layer and range are its own; this is the reachability <c>HiredBands.BestSource</c> asks of a source.</summary>
        private static string SourceProblem(Map home, HirePair p)
        {
            PlanetTile from = p.from.Settlement.Tile, to = p.to.Settlement.Tile;
            if (!Find.WorldReachability.CanReach(from, to)) return "the band cannot reach the target";
            if (!Find.WorldReachability.CanReach(home.Tile, from)) return "the envoy cannot reach the source";
            return null;
        }

        /// <summary>A pair that was not used: the reason is kept for the problem text and logged, with what was set up for it (and is put back).</summary>
        private static void Refuse(List<string> why, int day, string pair, string reason, List<string> did = null)
        {
            why.Add($"{pair}: {reason}");
            Log.Message($"{Tag}day={day} hire: refused {pair}: {reason}{(did == null ? "" : $" (set up for it: {string.Join(", ", did)}; put back)")}");
        }

        /// <summary>Raises <paramref name="a"/>'s goodwill with <paramref name="b"/> to <paramref name="to"/> through vanilla's own goodwill (a few tries: vanilla pulls a change toward natural goodwill).</summary>
        private static void RaiseGoodwill(Faction a, Faction b, int to)
        {
            for (int i = 0; i < 5 && a.GoodwillWith(b) < to; i++)
                a.TryAffectGoodwillWith(b, to - a.GoodwillWith(b), canSendMessage: false, canSendHostilityLetter: false);
        }

        /// <summary>The colony sends the offer: the silver it lacks is put in its stores (counted as injected), the contract is noted. False: nothing was sent.</summary>
        private static bool SendHire(Map home, int day, HireOffer o, string how)
        {
            int have = Demands.ColonySilver(home);
            if (have < o.price)
            {
                PlaceSilver(home, o.price - have);
                injectedSilver += o.price - have;
            }
            HireContract c = HiredBands.Send(o);
            if (c == null) return false;
            hireQuotes += c.quotedPrice;
            bool floored = Floored(c.quotedPrice);
            hires.Add(new HireRow { id = c.id, envoyId = c.envoyId, price = c.quotedPrice, strength = c.quotedStrength, hirer = c.hirerName, enemy = c.enemyName, phase = c.phase, sentDay = day, floored = floored });
            if (fixture != null) fixture.contractId = c.id;
            Log.Message($"{Tag}day={day} hire ({how}): {c.hirerName} against {c.enemyName} ({c.sourceName} to {c.targetName}), quoted {c.quotedPrice} silver for {c.quotedStrength:F0} points ({c.quotedPrice / Mathf.Max(1f, c.quotedStrength):F2} a point){FlooredNote(floored)}");
            return true;
        }

        private static string FlooredNote(bool floored) => floored ? $", FLOORED: the minimum price of {Tuning.T.hireMinPrice}, not the price per point" : "";

        /// <summary>A pair the probe set up stays at war while its contract is out (the world's own diplomacy makes peace now and then); put back when the contract is over. The factions are found by id each day.</summary>
        private static void KeepHire(LivingWorldComponent comp)
        {
            HireFixture fx = fixture;
            if (fx == null) return;
            HireContract c = HiredBands.ById(comp, fx.contractId);
            if (c == null || !c.Active)
            {
                RestoreHire(comp, fx);
                fixture = null;
                Log.Message($"{Tag}day={CampaignDay()} hire: the contract of {fx.hirerName} against {fx.enemyName} is over ({(c == null ? "gone" : c.phase.ToString())}), the relations are put back");
                return;
            }
            if (!Resolve(comp, fx, out Faction hirer, out Faction enemy))
            {
                Fail("hire fixture:" + fx.contractId, $"hire probe: {(hirer == null ? fx.hirerName : fx.enemyName)}, a faction of the pair it set up, is gone: its relations cannot be kept or put back");
                RestoreHire(comp, fx);
                fixture = null;
                return;
            }
            if (!hirer.HostileTo(enemy))
            {
                // The world made peace: what it was is kept for a war that was not the probe's (the probe's own goes back to what it snapshotted); the war record the world's reconcile starts for the hostility the
                // probe restores is a replacement, ended with the rest at the end (RestoreHire).
                fx.peaceFound ??= RelOf(hirer, enemy);
                Relation(hirer, enemy, hostile: true);
            }
            if (fx.hirerColony.kindAB == FactionRelationKind.Hostile && hirer.HostileTo(Faction.OfPlayer) && !fx.leftHostile) // made neutral for the probe: the world's diplomacy turned it hostile again
            {
                // Checked before every making neutral again, as at the set-up: a site that must remain hostile (a quest may have made one since) would be destroyed by the kind change.
                if (NeutralLoss(hirer) is string loss)
                {
                    fx.leftHostile = true;
                    Log.Message($"{Tag}day={CampaignDay()} hire: {fx.hirerName} turned hostile to the colony again in the middle of the contract and is left so: {loss} (the contract plays out as the world has it)");
                }
                else
                {
                    int was = hirer.GoodwillWith(Faction.OfPlayer);
                    Relation(hirer, Faction.OfPlayer, hostile: false);
                    RaiseGoodwill(hirer, Faction.OfPlayer, Math.Max(20, Tuning.T.hireMinGoodwill));
                    Log.Message($"{Tag}day={CampaignDay()} hire: {fx.hirerName} turned hostile to the colony again in the middle of the contract and is made neutral again (goodwill {was} -> {hirer.GoodwillWith(Faction.OfPlayer)}, {(hirer.HostileTo(Faction.OfPlayer) ? "STILL HOSTILE" : "neutral")})");
                }
            }
            if (fx.enemyMadeHostile && !enemy.HostileTo(Faction.OfPlayer)) Relation(enemy, Faction.OfPlayer, hostile: true);
        }

        /// <summary>
        /// What the probe changed goes back, with the factions and the war found by id: its war ends, each relation it touched (the enemy's and the raised hirer's with the colony, and the hirer's with the
        /// enemy when the war was the probe's: a war that was there before keeps its relation) is set to the kind and the goodwill it had, both ways, and the men added to the hirer's town come out
        /// as far as the town still has them.
        /// </summary>
        private static void RestoreHire(LivingWorldComponent comp, HireFixture fx)
        {
            bool found = Resolve(comp, fx, out Faction hirer, out Faction enemy);
            Faction player = Faction.OfPlayer;
            if (!found) Fail("hire fixture:" + fx.contractId, $"hire probe: {(hirer == null ? fx.hirerName : fx.enemyName)}, a faction of the pair it set up, is gone: its relations cannot be put back");
            if (fx.ownWar)
            {
                War war = WarOf(comp, fx);
                if (war != null) Diplomacy.EndWar(war, null);
                else Fail("hire war:" + fx.warId, $"hire probe: the war {fx.hirerName} against {fx.enemyName} it started (record {fx.warId}) is not in the world's records any more");
            }
            // A war between the pair that the probe did not start and the world did not have before it: the reconcile started it for the hostility the probe kept (or restored) after the world made peace.
            foreach (War replacement in comp.wars.Where(w => w.Active && w.Between(fx.hirerId, fx.enemyId) && w.id != fx.warId && !fx.priorWars.Contains(w.id)).ToList())
            {
                Diplomacy.EndWar(replacement, null);
                Log.Message($"{Tag}day={CampaignDay()} hire: the war {replacement.id} between {fx.hirerName} and {fx.enemyName} started while the probe kept them hostile (the probe's war was {fx.warId}, {(WarOf(comp, fx)?.Active == true ? "active" : "ended")}); it is ended, the wars from before the probe are left as they are");
            }
            if (hirer != null && enemy != null && (fx.ownWar || fx.peaceFound.HasValue)) Restore(hirer, enemy, fx.ownWar ? fx.hirerEnemy : fx.peaceFound.Value);
            if (enemy != null && fx.enemyMadeHostile) Restore(enemy, player, fx.enemyColony);
            if (hirer != null && fx.hirerRaised) Restore(hirer, player, fx.hirerColony);
            if (fx.garrisonAdded <= 0f) return;
            // Never above what the town had: the daily pull toward its target and a band that left have taken men off it since (and a band that comes home gives some back).
            CompSettlementLife town = LivingWorldComponent.WorldObjectById(fx.townId)?.GetComponent<CompSettlementLife>();
            if (town != null)
            {
                float now = town.garrison;
                town.garrison = Mathf.Min(now, fx.garrisonWas);
                Log.Message($"{Tag}day={CampaignDay()} hire: the garrison of {fx.townName} was {fx.garrisonWas:F0} before the probe raised it by {fx.garrisonAdded:F0}; it is {now:F0} now and is put at {town.garrison:F0} (the lower of the two)");
            }
            else Log.Message($"{Tag}day={CampaignDay()} hire: the town {fx.townName}, whose garrison was raised by {fx.garrisonAdded:F0} for the probe, is gone");
            fx.garrisonAdded = 0f;
        }

        /// <summary>
        /// A relation put back as the tests put one back (the tour's clean-up): the base goodwill and the kind of each side, each side told of its kind changing, no letter. Vanilla's own goodwill
        /// cannot do it (a hostile pair stays hostile until goodwill is 0, so a pair that was neutral at -60 comes back at +20). Both goodwill and both kinds are read again and asserted.
        /// </summary>
        private static void Restore(Faction a, Faction b, Rel was)
        {
            Rel before = RelOf(a, b);
            FactionRelation ab = a.RelationWith(b), ba = b.RelationWith(a);
            ab.baseGoodwill = was.goodwillAB;
            ba.baseGoodwill = was.goodwillBA;
            ab.kind = was.kindAB;
            ba.kind = was.kindBA;
            if (before.kindAB != was.kindAB) a.Notify_RelationKindChanged(b, before.kindAB, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
            if (before.kindBA != was.kindBA) b.Notify_RelationKindChanged(a, before.kindBA, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
            Rel after = RelOf(a, b);
            Log.Message($"{Tag}day={CampaignDay()} hire: {a.Name} and {b.Name} put back: {before} -> {after} (was {was})");
            Expect("hire restore:" + a.loadID + ":" + b.loadID, after.Same(was), $"hire probe: {a.Name} and {b.Name} could not be put back as they were (now {after}, was {was}); the rest of the run is not as the world had it");
        }

        /// <summary>Makes a pair hostile or at peace through vanilla's own goodwill (a few tries: vanilla pulls a change toward natural goodwill), as the hire cases do.</summary>
        private static void Relation(Faction a, Faction b, bool hostile)
        {
            for (int i = 0; i < 5 && a.HostileTo(b) != hostile; i++)
                a.TryAffectGoodwillWith(b, hostile ? a.GoodwillToMakeHostile(b) : 20 - a.GoodwillWith(b), canSendMessage: false, canSendHostilityLetter: false);
        }

        private static void UpdateHires(LivingWorldComponent comp)
        {
            foreach (HireRow h in hires)
            {
                HireContract c = HiredBands.ById(comp, h.id);
                if (c == null) continue;
                h.phase = c.phase;
                // The hirer set a band going (it may be void or called off by the next day): the fee was taken at the answer, so it is charged whatever the band did.
                if (c.sentStrength <= 0f || h.accepted) continue;
                h.accepted = true;
                h.netFee = c.netFee;
                h.sent = c.sentStrength;
                Log.Message($"{Tag}day={CampaignDay()} hire: {c.hirerName} took {c.netFee} of the {c.quotedPrice} silver for {c.sentStrength:F0} of the {c.quotedStrength:F0} points ({c.netFee / Mathf.Max(1f, c.sentStrength):F2} a point charged){FlooredNote(h.floored)}");
            }
        }

        /// <summary>
        /// The colony's silver the hires took: the fee of every hire that was accepted, and the quoted silver still out on an envoy (it comes home, in full after a refusal, in part after
        /// an acceptance, and until then it is in neither the colony's stores nor anyone's treasury).
        /// </summary>
        private static float HireOutlay()
        {
            float outlay = 0f;
            foreach (HireRow h in hires)
            {
                HireContract c = Comp == null ? null : HiredBands.ById(Comp, h.id); // the contract itself: an answer given since the last daily step counts
                if (c != null ? c.sentStrength > 0f : h.accepted) outlay += c?.netFee ?? h.netFee;
                foreach (WorldParty p in WorldParty.All)
                    if (p.ID == h.envoyId && !p.Destroyed) outlay += p.silver;
            }
            return outlay;
        }

        /// <summary>What the colony's own silver did: its stores less what was put in (the hire probe's, counted as injected), plus what it spent on gifts and hires.</summary>
        private static float Own(int silver) => silver - silverStart - injectedSilver + giftsSilver + HireOutlay();

        private static void PlaceSilver(Map map, int amount)
        {
            for (; amount > 0; amount -= ThingDefOf.Silver.stackLimit)
            {
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = Math.Min(amount, ThingDefOf.Silver.stackLimit);
                GenPlace.TryPlaceThing(silver, DropCellFinder.TradeDropSpot(map), map, ThingPlaceMode.Near);
            }
        }

        // ---- The ledger ------------------------------------------------------------------------------------------

        /// <summary>
        /// Silver taken from a client's treasury is somewhere: debited = delivered + on the road + accrued + given back + lost with a record's end + lost with a convoy + lost in drop pods. (Arrears is not in
        /// it: it is what was due and not taken, never debited.) Off by more than the slack either way is silver made or silver dropped.
        /// </summary>
        private static void CheckLedgers()
        {
            // A convoy dispatched since the hourly scan (the run's last day) is on the road, not unaccounted for.
            int unseen = ScanConvoys(out float unseenSilver);
            if (unseen > 0 && CampaignDay() > 0)
                Log.Message($"{Tag}day={CampaignDay()} {unseen} convoy(s) with {unseenSilver:F0} silver were dispatched since the last hourly scan: counted as on the road");
            foreach (Row row in rows)
            {
                if (!ledgers.TryGetValue(row.recordId, out Ledger l)) continue;
                TributaryRecord r = Tributaries.RecordById(row.recordId);
                row.residual = Residual(l, r);
                Expect("ledger:" + row.recordId, Mathf.Abs(row.residual) <= Mathf.Max(LedgerSlack, 0.002f * l.debited),
                    $"{row.town}: silver does not add up: {l.debited:F1} taken, {l.delivered:F1} delivered, {InFlight(l):F1} on the road, {r?.accruedSilver ?? 0f:F1} accrued, {l.returned:F1} given back, {l.lostAccrued:F1} + {l.lostConvoy:F1} + {l.lostPods:F1} lost (record, convoy, pods): {row.residual:F1} unaccounted for");
            }
        }

        private static float InFlight(Ledger l)
        {
            float silver = 0f;
            foreach (int id in l.convoys.Keys)
                foreach (WorldParty p in WorldParty.All)
                    if (p.ID == id && !p.Destroyed) silver += p.silver;
            return silver;
        }

        private static float Residual(Ledger l, TributaryRecord r) => l.debited - (l.delivered + InFlight(l) + (r?.accruedSilver ?? 0f) + l.returned + l.lostAccrued + l.lostConvoy + l.lostPods);

        // ---- The log -----------------------------------------------------------------------------------------------

        private static void LogDay(LivingWorldComponent comp, int day, int silver)
        {
            foreach (Row row in rows)
            {
                TributaryRecord r = Tributaries.RecordById(row.recordId);
                var s = LivingWorldComponent.WorldObjectById(row.townId) as Settlement;
                CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
                if (row.ending != Ending.None || r == null || life == null || !life.initialized)
                {
                    Log.Message($"{Tag}day={day} town={row.town} cell={row.cell} record={row.recordId} ended={row.ending} revolted={(row.Revolt ? 1 : 0)} recaptured={(row.ending == Ending.Recaptured ? 1 : 0)} payments={row.payments} missed={row.missed}");
                    continue;
                }
                FactionState fs = comp.StateFor(comp.FactionById(row.clientFactionId));
                Faction old = comp.FactionById(row.oldFactionId), client = comp.FactionById(row.clientFactionId);
                bool war = old != null && client != null && Diplomacy.ActiveWar(comp, client, old) != null;
                Map home = Neighbourhood.Home;
                Log.Message($"{Tag}day={day} town={row.town} cell={row.cell} record={r.id} state={r.state} rate={r.rate} unrest={life.unrest:F3} (max {row.unrestMax:F2}) population={Mathf.RoundToInt(life.population)} prosperity={life.prosperity:F2} " +
                            $"garrison={Mathf.RoundToInt(life.garrison)}/{Mathf.RoundToInt(SettlementEconomy.TargetGarrison(life, fs))} hunger={life.hunger:F2} payments={r.payments} missed={r.missed} paid={r.paidTotal:F0} accrued={r.accruedSilver:F0} treasury={fs?.treasury ?? 0f:F0} " +
                            $"revolted=0 recaptured=0 war={war} road={(home != null && Roads.Connected(home, s))} abandoned={(r.abandonedUntilTick > SimClock.Now)} protected={(r.protectedUntilTick > SimClock.Now)} bot={row.botMoves}/{row.botRefused} gifts={row.gifts}");
            }
            int tribute = (int)rows.Sum(x => Tributaries.RecordById(x.recordId)?.paidTotal ?? x.paid);
            Log.Message($"{Tag}day={day} all live={rows.Count(x => x.ending == Ending.None)} of {rows.Count} revolts={rows.Count(x => x.Revolt)} recaptures={rows.Count(x => x.ending == Ending.Recaptured)} razed={rows.Count(x => x.ending == Ending.Razed)} " +
                        $"clientDefeats={rows.Count(x => x.ending == Ending.ClientDefeat)} colonySilver={silver} (start {silverStart}, injected {injectedSilver}, gifts {giftsSilver}, hire outlay {HireOutlay():F0}, own {Own(silver):F0}) " +
                        $"tributeDelivered={tribute} caravans={Bridge.StatTradesArrived}");
        }

        // ---- The save --------------------------------------------------------------------------------------------

        private static Snap SnapOf(Row row)
        {
            TributaryRecord r = Tributaries.RecordById(row.recordId);
            var s = LivingWorldComponent.WorldObjectById(row.townId) as Settlement;
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            return r == null ? new Snap { id = row.recordId, state = -1 } : new Snap
            {
                id = r.id, state = (int)r.state, rate = (int)r.rate, payments = r.payments, missed = r.missed, accrued = r.accruedSilver, paid = r.paidTotal,
                unrest = life?.unrest ?? -1f, population = life?.population ?? -1f,
            };
        }

        private static void BeforeSave()
        {
            try
            {
                snapshot.Clear();
                foreach (Row row in rows) snapshot.Add(SnapOf(row));
                LivingWorldComponent comp = Comp;
                snapshotTributaries = comp.tributaries.Count;
                snapshotClients = comp.clientFactionIds.Count;
                snapshotCreated = comp.clientFactionsCreated;
                if (fixture != null) fixture.atSave = FixtureState(comp, fixture);
                Log.Message($"{Tag}before the save, day {CampaignDay()}: {rows.Count(x => x.ending == Ending.None)} of {rows.Count} towns held, {snapshotTributaries} records; {FixtureNote(comp)}");
            }
            catch (Exception e)
            {
                Fail("before save", $"before the save: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
        }

        /// <summary>The pair's wars (id, active or ended) and relations as they are now, by id; what the load must give back whatever the world did before the save (a war the world ended or replaced is as saved).</summary>
        private static string FixtureState(LivingWorldComponent comp, HireFixture fx)
        {
            string wars = string.Join(",", comp.wars.Where(w => w.Between(fx.hirerId, fx.enemyId)).OrderBy(w => w.id).Select(w => $"{w.id}{(w.Active ? "+" : "-")}"));
            if (!Resolve(comp, fx, out Faction hirer, out Faction enemy)) return $"wars [{wars}], a faction not found";
            Faction player = Faction.OfPlayer;
            return $"wars [{wars}], hirer/enemy {RelOf(hirer, enemy)}, enemy/colony {RelOf(enemy, player)}, hirer/colony {RelOf(hirer, player)}";
        }

        /// <summary>Whether the hire probe has a pair out, as the save sees it (and the load will): its contract, the factions and the war by id.</summary>
        private static string FixtureNote(LivingWorldComponent comp)
        {
            HireFixture fx = fixture;
            if (fx == null) return "no hire fixture is out (nothing of the probe crosses the save)";
            HireContract c = HiredBands.ById(comp, fx.contractId);
            War war = WarOf(comp, fx);
            bool found = Resolve(comp, fx, out Faction hirer, out Faction enemy);
            return $"a hire fixture is out: {fx.hirerName} (#{fx.hirerId}) against {fx.enemyName} (#{fx.enemyId}), contract {fx.contractId} {(c == null ? "gone" : c.phase.ToString())}, war {fx.warId}{(fx.ownWar ? " (the probe's)" : " (there before)")} " +
                   $"{(war == null ? "not found" : war.Active ? "active" : "ended")}, factions {(found ? "found" : "NOT found")}{(found ? $", {hirer.Name} {(hirer.HostileTo(enemy) ? "hostile to" : "not hostile to")} {enemy.Name}, {enemy.Name} {(enemy.HostileTo(Faction.OfPlayer) ? "hostile to" : "not hostile to")} the colony" : "")}, " +
                   $"garrison raised by {fx.garrisonAdded:F0} in {fx.townName ?? "-"}";
        }

        /// <summary>The rows are kept by id: after the load every one finds its record and its town, and the numbers the save keeps are the numbers it had.</summary>
        private static void AfterReload()
        {
            try
            {
                LivingWorldComponent comp = Comp;
                Expect("round trip", comp.tributaries.Count == snapshotTributaries && comp.clientFactionIds.Count == snapshotClients && comp.clientFactionsCreated == snapshotCreated,
                    $"the registry changed over the save: {snapshotTributaries}/{snapshotClients}/{snapshotCreated} records, clients, created before, {comp.tributaries.Count}/{comp.clientFactionIds.Count}/{comp.clientFactionsCreated} after");
                foreach (Snap before in snapshot)
                {
                    Row row = rows.FirstOrDefault(x => x.recordId == before.id);
                    Snap after = SnapOf(row);
                    string k = "round trip:" + before.id;
                    Expect(k, after.state == before.state && after.rate == before.rate && after.payments == before.payments && after.missed == before.missed,
                        $"{row?.town}: the record changed over the save: state {before.state}->{after.state}, rate {before.rate}->{after.rate}, payments {before.payments}->{after.payments}, missed {before.missed}->{after.missed}");
                    Expect(k + ":floats", Mathf.Abs(after.accrued - before.accrued) <= 0.5f && Mathf.Abs(after.paid - before.paid) <= 0.5f && Mathf.Abs(after.unrest - before.unrest) <= 0.005f && Mathf.Abs(after.population - before.population) <= 0.5f,
                        $"{row?.town}: accrued {before.accrued:F2}->{after.accrued:F2}, paid {before.paid:F2}->{after.paid:F2}, unrest {before.unrest:F4}->{after.unrest:F4}, population {before.population:F1}->{after.population:F1} over the save");
                    if (before.state == (int)TributaryState.Held)
                        Expect(k + ":town", LivingWorldComponent.WorldObjectById(row.townId) is Settlement, $"{row?.town}: the town id {row?.townId} finds no settlement after the load");
                }
                if (fixture != null)
                {
                    // The fixture holds ids only: the factions and the war are the loaded ones. Say what the load gave, and fail when the probe's own war or a faction did not come back.
                    HireFixture fx = fixture;
                    Log.Message($"{Tag}after the reload, day {CampaignDay()}: {FixtureNote(comp)}");
                    bool found = Resolve(comp, fx, out _, out _);
                    string now = FixtureState(comp, fx);
                    Expect("fixture round trip:" + fx.contractId, found && (fx.atSave == null || fx.atSave == now),
                        $"hire probe: its pair of {fx.hirerName} against {fx.enemyName} did not come back from the save as it was saved (saved: {fx.atSave ?? "not taken"}; loaded: {now}; {FixtureNote(comp)})");
                }
                roundTripChecked = true;
            }
            catch (Exception e)
            {
                Fail("after reload", $"after the reload: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
        }

        // ---- The end -----------------------------------------------------------------------------------------------

        private static IEnumerable<string> Final()
        {
            try
            {
                Summarize(Comp);
            }
            catch (Exception e)
            {
                problems.Add($"summary: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            return problems;
        }

        /// <summary>
        /// What happened since the last hourly observation (the production's last daily step runs a few ticks past it, and the evaluation follows before another observer): an ending of a town
        /// (with the fed-Normal assertion that goes with it), a hire that was accepted, and the numbers and the rate of the towns still held. One observation of the world as it stands: no policy
        /// and no day step, which would change it.
        /// </summary>
        private static void FinalObservation(LivingWorldComponent comp)
        {
            foreach (Row row in rows)
            {
                if (row.ending != Ending.None) continue;
                Observe(comp, row, sample: false);
                if (row.ending != Ending.None) continue;
                TributaryRecord r = Tributaries.RecordById(row.recordId);
                var s = LivingWorldComponent.WorldObjectById(row.townId) as Settlement;
                CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
                if (r == null || !r.Live || life == null || !life.initialized) continue;
                CheckNumbers(row, r, life, comp.StateFor(comp.FactionById(row.clientFactionId)));
                ObserveRate(row, r);
            }
            UpdateHires(comp);
        }

        private static void Summarize(LivingWorldComponent comp)
        {
            int now = SimClock.Now;
            if (startTick < 0 || !takingDone) problems.Add("the campaign never took its towns (the world's history was not done, or no town could be taken)");
            if (!roundTripChecked) problems.Add("the round trip of the rows through the save was not checked");
            FinalObservation(comp);
            if (fixture != null)
            {
                RestoreHire(comp, fixture);
                Log.Message($"{Tag}hire: the contract of {fixture.hirerName} against {fixture.enemyName} was still out at the end; the relations are put back");
                fixture = null;
            }
            // The probe could not hire in a run long enough for it: the world had no pair and it could not make one.
            if (takingDone && HiredBands.Enabled && AutoTest.Days >= HireFirstDay + 2 * HireEvery && hires.Count == 0 && hireNoSubject)
                Log.Message($"{Tag}WARN the hire probe has no subject in this world: every faction is the player's or defeated, cannot talk, is a client or former client, or has no town on this layer, so there was no hirer to set up and the hire price was not measured ({hireWhy})");
            else if (takingDone && HiredBands.Enabled && AutoTest.Days >= HireFirstDay + 2 * HireEvery && hires.Count == 0)
                problems.Add($"the hire probe never hired: no faction at peace with the colony had an enemy of it to fight and none could be set up ({hireWhy ?? "never tried"})");
            CheckLedgers();
            int liveRecords = comp.tributaries.Count(x => x.Live), liveRows = rows.Count(x => Tributaries.RecordById(x.recordId)?.Live == true);
            Expect("untracked", liveRecords <= liveRows, $"the colony holds {liveRecords} live tributaries and the campaign watches {liveRows}: a town it did not take (or a take that failed after the yield) is held and costs a slot");
            foreach (Row row in rows)
            {
                // Rows that are still live at the end are told what they were: payments and paid are read from the record.
                TributaryRecord r = Tributaries.RecordById(row.recordId);
                if (row.ending == Ending.None && r != null)
                {
                    row.payments = r.payments;
                    row.missed = r.missed;
                    row.paid = r.paidTotal;
                }
            }
            string seed = Environment.GetEnvironmentVariable("LIVINGWORLD_SEED");
            Log.Message($"{Tag}run seed={(string.IsNullOrEmpty(seed) ? "livingworld" : seed)} days={AutoTest.Days} pace={LivingWorldMod.Settings.pace:F1} cells={string.Join(",", plan)} goods={(goodsMode.Length == 0 ? "auto" : goodsMode)} commit={Environment.GetEnvironmentVariable("LIVINGWORLD_COMMIT") ?? "-"} " +
                        $"tuning share={string.Join("/", Tuning.T.tributeShare)} unrest={string.Join("/", Tuning.T.tributeUnrest)} goodsMax={Tuning.T.tributeGoodsMaxValue:F0} hireShare={Tuning.T.hireShare} hirePerPoint={Tuning.T.hirePricePerPoint} warnLine={Tuning.T.tributaryWarnUnrest} revoltLine={Tuning.T.tributaryRevoltUnrest} hazard={Tuning.T.tributaryRevoltHazard}");
            foreach (Row row in rows)
            {
                float held = Days((row.endTick >= 0 ? row.endTick : now) - row.heldTick);
                Ledger l = ledgers[row.recordId];
                Log.Message($"{Tag}town {row.town} ({row.tier}) cell={row.cell} old={row.oldName} record={row.recordId} held={held:F1}d ending={row.ending} note=\"{row.endNote}\" rate={row.startRate}->{row.rate} (changes {row.rateChanges}, min {row.minRate}, max {row.maxRate}) " +
                            $"unrestMean={(row.unrestSamples == 0 ? 0f : row.unrestSum / row.unrestSamples):F3} unrestMax={row.unrestMax:F3} hoursAboveLine={row.hoursAboveLine} payments={row.payments} missed={row.missed} paid={row.paid:F0} " +
                            $"fedNormal={row.FedNormal} abandoned={row.everAbandoned} hungry={row.everHungry} faith={row.faithMax:F2} sacked={(row.EverSacked ? $"day {Days(row.lastSackTick - startTick):F0} severity {row.lastSackSeverity:F2}" : "never")} resubmission={row.resubmit} atWarAtTake={row.warAtTake} peace={row.peaceAgain}/{row.peaceFailed} " +
                            $"road={row.roadLaid} ({row.roadNote ?? "-"}) famine={row.famine} bot={row.botMoves} moves {row.botRefused} refused {row.gifts} gifts ({row.giftSilver} silver) " +
                            $"ledger taken={l.debited:F0} delivered={l.delivered:F0} given={l.returned:F0} lost={l.lostAccrued + l.lostConvoy + l.lostPods:F0} unaccounted={row.residual:F1} loot={row.lootEstimate:F0}");
            }
            foreach (Cell cell in plan.Distinct())
            {
                List<Row> inCell = rows.Where(x => x.cell == cell).ToList();
                if (inCell.Count == 0) continue;
                Log.Message($"{Tag}cell {cell} towns={inCell.Count} exposure={inCell.Sum(x => Exposure(x, now)):F0}d revolts={inCell.Count(x => x.Revolt)} (breakFree {inCell.Count(x => x.ending == Ending.BreakFree)}, liberated {inCell.Count(x => x.ending == Ending.Liberated)}) " +
                            $"recaptures={inCell.Count(x => x.ending == Ending.Recaptured)} razed={inCell.Count(x => x.ending == Ending.Razed)} clientDefeats={inCell.Count(x => x.ending == Ending.ClientDefeat)} censored={inCell.Count(x => x.ending == Ending.None)} abandoned={inCell.Count(x => x.everAbandoned)} " +
                            $"revoltDays=[{DaysList(inCell.Where(x => x.Revolt), now)}] censoredDays=[{DaysList(inCell.Where(x => !x.Revolt), now)}] median={Median(Samples(inCell, now, anyLoss: false))}");
            }
            List<Row> clean = rows.Where(x => x.WholeRunNormal && !x.everAbandoned).ToList();
            List<Row> heavyWar = rows.Where(x => x.cell == Cell.HeavyWar).ToList();
            string target1 = Median(Samples(clean, now, anyLoss: false)), target1Any = Median(Samples(clean, now, anyLoss: true)), target2 = Median(Samples(heavyWar, now, anyLoss: false));
            // Target 1's set on its own, as events over exposure days for pooling (a revolt is the event, every other ending and the towns still held are censored at their time).
            Log.Message($"{Tag}clean towns={clean.Count} events={clean.Count(x => x.Revolt)} exposure={clean.Sum(x => Exposure(x, now)):F0}d censored={clean.Count(x => !x.Revolt)} " +
                        $"revoltDays=[{DaysList(clean.Where(x => x.Revolt), now)}] censoredDays=[{DaysList(clean.Where(x => !x.Revolt), now)}] median={target1} anyLossEvents={clean.Count(x => x.ending != Ending.None && x.ending != Ending.Released)} anyLossMedian={target1Any}");
            // Income: what every tributary-day brought, as six towns for a 60-day year, and the comparator's parts. The tribute is read from the ledger, not from the payments settled alone: what
            // was paid (silver and goods at their price), plus the silver on the road and the silver accrued of the towns still held (a payment dispatched on the last day and the first
            // payment that is not yet due are income the run earned).
            float exposure = rows.Sum(x => Exposure(x, now)), paid = rows.Sum(x => x.paid), onRoad = 0f, accruedHeld = 0f;
            foreach (Row row in rows)
            {
                TributaryRecord r = Tributaries.RecordById(row.recordId);
                if (r == null || !r.Live) continue;
                accruedHeld += r.accruedSilver;
                if (ledgers.TryGetValue(row.recordId, out Ledger held)) onRoad += InFlight(held);
            }
            float earned = paid + onRoad + accruedHeld;
            float perTownYear = exposure <= 0f ? 0f : earned / exposure * 60f, tributeIncome = perTownYear * 6f;
            float lootPerRaid = rows.Count == 0 ? 0f : rows.Average(x => x.lootEstimate), caravan = CaravanSilver(comp);
            // The comparator in the tribute's units: silver per 60-day year. Caravans are the run's own rate (the bridge's arrivals since the campaign began, scaled to 60 days); the colony's raids are
            // an assumed rate (ColonyRaidsPerYear), because the bridge counts the raids made on the colony, which say nothing of how often it raids.
            float runDays = startTick < 0 ? 0f : Days(now - startTick), scale = runDays <= 0f ? 0f : 60f / runDays;
            int raidsOnColony = Bridge.StatRaidsArrived - raidsAtStart, trades = Bridge.StatTradesArrived - tradesAtStart;
            float caravansPerYear = trades * scale, raidTradeIncome = lootPerRaid * ColonyRaidsPerYear + caravan * caravansPerYear;
            Map home = Neighbourhood.Home;
            int silver = home == null ? 0 : Demands.ColonySilver(home);
            Log.Message($"{Tag}income units=silver per 60-day year (tributeIncome: the six towns, from the ledger: paid + on the road + accrued of the towns still held, per exposure day x 60 x 6; " +
                        $"raidTradeIncome: the colony's, lootPerRaid x colonyRaidsPerYear + caravanSilver x caravansPerYear; colonyRaidsPerYear={ColonyRaidsPerYear:F1} is an ASSUMPTION, not a measurement) " +
                        $"exposure={exposure:F0} tributeDays paid={paid:F0} onRoad={onRoad:F0} accruedHeld={accruedHeld:F0} perTownYear={perTownYear:F0} sixTownYear={tributeIncome:F0} lootPerRaid={lootPerRaid:F0} caravanSilver={caravan:F0} " +
                        $"caravansPerYear={caravansPerYear:F2} (bridge arrivals: {trades} caravans in {runDays:F0} days, scaled by 60/{runDays:F0}; {raidsOnColony} raids made on the colony in the same days, not used) colonyRaidsPerYear={ColonyRaidsPerYear:F1} raidTradeIncome={raidTradeIncome:F0} " +
                        $"colonySilver={silver} start={silverStart} injected={injectedSilver} gifts={giftsSilver} hireQuotes={hireQuotes} hireOutlay={HireOutlay():F0} own={Own(silver):F0} wealth={colonyWealth:F0} caravansArrived={Bridge.StatTradesArrived}");
            if (lootPerRaid > colonyWealth)
                Log.Message($"{Tag}WARN lootPerRaid={lootPerRaid:F0} is above the colony's wealth ({colonyWealth:F0}): it is the loot of a raid on a faction's town (8 % of the owner's treasury and a quarter of the town's stores), so raidTradeIncome overstates what a colony of that wealth could take; read it as an upper bound");
            List<HireRow> accepted = hires.Where(h => h.accepted).ToList();
            float charged = PerPoint(accepted), chargedUnfloored = PerPoint(accepted.Where(h => !h.floored).ToList());
            foreach (HireRow h in hires)
                Log.Message($"{Tag}hire {h.hirer} against {h.enemy}: quoted {h.price} silver for {h.strength:F0} points ({h.price / Mathf.Max(1f, h.strength):F2} a point), {h.phase}{(h.accepted ? $", charged {h.netFee} for {h.sent:F0} points ({h.netFee / Mathf.Max(1f, h.sent):F2} a point charged)" : "")}{FlooredNote(h.floored)}");
            int revolts = rows.Count(x => x.Revolt), recaptures = rows.Count(x => x.ending == Ending.Recaptured);
            // The fed-Normal invariant's subjects: the towns that were Normal the whole run, never abandoned, never hungry, no faith unrest (those that revolted are a problem already) and whose last sack
            // had faded (townScarFadeDays) by their end. A fed Normal town that rose within that time of a sack is no subject: its revolt is counted apart.
            List<Row> fed = rows.Where(x => x.FedNormalUnsacked(x.endTick >= 0 ? x.endTick : now)).ToList();
            float fedExposure = fed.Sum(x => Exposure(x, now));
            int fedSackedRevolts = rows.Count(x => x.Revolt && x.FedNormal && x.SackShows(x.endTick));
            if (fed.Count == 0)
                Log.Message($"{Tag}WARN fed-Normal invariant had no subject: no town was Normal the whole run and also never abandoned, never hungry, without faith unrest and not sacked within {Tuning.T.townScarFadeDays} days of its end, so \"a fed Normal tributary never revolts\" was not tested ({fedSackedRevolts} fed-Normal towns rose within that time of a sack; LIVINGWORLD_CAMPAIGN_CELLS=HW,HW,HW,NW,NW,BOT gives a seed two Normal-at-war towns)");
            Log.Message($"{Tag}outcomes towns={rows.Count} breakFree={rows.Count(x => x.ending == Ending.BreakFree)} liberated={rows.Count(x => x.ending == Ending.Liberated)} recaptured={recaptures} razed={rows.Count(x => x.ending == Ending.Razed)} " +
                        $"clientDefeats={rows.Count(x => x.ending == Ending.ClientDefeat)} dropped={rows.Count(x => x.ending == Ending.Dropped)} other={rows.Count(x => x.ending == Ending.Other)} held={rows.Count(x => x.ending == Ending.None)} resubmissions={rows.Count(x => x.resubmit)} " +
                        $"cleanNormalAnyLoss={target1Any} fedNormalSubjects={fed.Count} fedNormalExposure={fedExposure:F0}d fedNormalSackedRevolts={fedSackedRevolts}");
            Log.Message($"{Tag}coverage road={rows.Count(x => x.roadLaid)}/{rows.Count(x => x.roadTried)} aside={rows.Count(x => x.asideDone)}/{rows.Count(x => x.aside)} famine={rows.Count(x => x.famine)}/{rows.Count(x => x.cell == Cell.Bot)} " +
                        $"gifts={rows.Sum(x => x.gifts)} botMoves={rows.Sum(x => x.botMoves)} hires={accepted.Count}/{hires.Count} (accepted/sent; road laid/tried, aside done/tried, famine/bot towns; gifts and botMoves are counts)");
            int unrestSamples = rows.Sum(x => x.unrestSamples);
            Log.Message($"{Tag}goods mode={(goodsMode.Length == 0 ? "auto" : goodsMode)} asked={goodsAsks} unasked={goodsUnasked} shortPayments={Tributaries.StatAskShort} famineShort={goodsFamineShort} goodsValue={goodsTotal:F0} " +
                        $"byCommodity={string.Join(",", goodsValue.OrderBy(kv => kv.Key.defName, StringComparer.Ordinal).Select(kv => kv.Key.defName + ":" + kv.Value.ToString("F0")))} " +
                        $"meanUnrest={(unrestSamples == 0 ? 0f : rows.Sum(x => x.unrestSum) / unrestSamples):F2} famineTownMaxUnrest={rows.Where(x => x.famine).Select(x => x.unrestMax).DefaultIfEmpty(0f).Max():F2}");
            Log.Message($"{Tag}target1 normalMedianSurvivalDays={target1} target2 heavyWarMedianRevoltDays={target2} target3 tributeIncome={tributeIncome:F0} raidTradeIncome={raidTradeIncome:F0} recaptures={recaptures} revolts={revolts} " +
                        $"hirePricePerPoint={(charged < 0f ? "none" : charged.ToString("F2"))} hirePricePerPointUnfloored={(chargedUnfloored < 0f ? "none" : chargedUnfloored.ToString("F2"))} hiresFloored={accepted.Count(h => h.floored)}/{accepted.Count}");
        }

        /// <summary>The silver charged per point of strength sent, over the hires of the list (strength weighted); negative for none.</summary>
        private static float PerPoint(List<HireRow> list) => list.Sum(h => h.sent) <= 0f ? -1f : list.Sum(h => h.netFee) / list.Sum(h => h.sent);

        /// <summary>The time on record of each town of the list, for pooling the runs of several seeds.</summary>
        private static string DaysList(IEnumerable<Row> list, int now) => string.Join(",", list.Select(x => Exposure(x, now).ToString("F0")));

        private static float Exposure(Row row, int now) => Days((row.endTick >= 0 ? row.endTick : now) - row.heldTick);

        /// <summary>Time on record of each town, and whether it ended in a revolt (a revolt, or with <paramref name="anyLoss"/> any ending but a release: the others are censored).</summary>
        private static List<(float days, bool happened)> Samples(List<Row> list, int now, bool anyLoss) =>
            list.Select(x => (Exposure(x, now), anyLoss ? x.ending != Ending.None && x.ending != Ending.Released : x.Revolt)).ToList();

        /// <summary>
        /// The median days a town lasts: Kaplan-Meier when the curve falls to a half within the run (a plain number), else read from the rate (events over exposure days: <c>~N</c> days
        /// when there were events), or the lower bound the exposure allows with none (<c>&gt;=N</c>, 95 %: three events' worth), or <c>n/a</c> for no towns.
        /// </summary>
        private static string Median(List<(float days, bool happened)> samples)
        {
            if (samples.Count == 0) return "n/a";
            samples.Sort((a, b) => a.days != b.days ? a.days.CompareTo(b.days) : b.happened.CompareTo(a.happened));
            float survival = 1f, exposure = samples.Sum(x => x.days);
            int atRisk = samples.Count, events = samples.Count(x => x.happened);
            foreach ((float days, bool happened) in samples)
            {
                if (happened)
                {
                    survival *= 1f - 1f / atRisk;
                    if (survival <= 0.5f) return days.ToString("F0");
                }
                atRisk--;
            }
            if (events == 0) return ">=" + (exposure * Ln2 / 3f).ToString("F0");
            return "~" + (exposure * Ln2 / events).ToString("F0");
        }

        /// <summary>The silver of one vanilla trader caravan: the silver stock generator of each caravan kind of the factions in the world, weighted by how common the kind is.</summary>
        private static float CaravanSilver(LivingWorldComponent comp)
        {
            var seen = new HashSet<TraderKindDef>();
            float sum = 0f, weight = 0f;
            foreach (FactionState fs in comp.factionStates)
            {
                if (fs.faction?.def?.caravanTraderKinds == null) continue;
                foreach (TraderKindDef kind in fs.faction.def.caravanTraderKinds)
                {
                    if (!seen.Add(kind)) continue;
                    float w = Mathf.Max(0.0001f, kind.commonality);
                    sum += w * SilverOf(kind);
                    weight += w;
                }
            }
            return weight <= 0f ? 0f : sum / weight;
        }

        private static float SilverOf(TraderKindDef kind)
        {
            float silver = 0f;
            foreach (StockGenerator g in kind.stockGenerators)
            {
                if (!(g is StockGenerator_SingleDef) || !g.HandlesThingDef(ThingDefOf.Silver)) continue;
                ThingDefCountRangeClass custom = g.customCountRanges?.Find(c => c.thingDef == ThingDefOf.Silver);
                silver += custom != null ? custom.countRange.Average : g.countRange.Average;
            }
            return silver;
        }

        /// <summary>What a raid on the town would take, as <see cref="Battle.Resolve"/> takes it (a mirror of its terms, 8 % of the owner's treasury and a quarter of every store at its price): the comparator of target 3.</summary>
        private static float LootEstimate(LivingWorldComponent comp, CompSettlementLife life, Faction owner)
        {
            FactionState fd = comp.StateFor(owner);
            float loot = fd != null ? fd.treasury * 0.08f : 0f;
            foreach (CommodityDef c in Commodities.All) loot += life.Stock(c) * 0.25f * c.silverPerUnit;
            return loot;
        }
    }

    /// <summary>
    /// The Harmony side of <see cref="AgencyCampaign"/>'s ledger (patched by hand in the plan, never by an attribute: the game's patch pass must not see them). Each only reports to the
    /// campaign; a failure inside is the campaign's own and never takes the production call down.
    /// </summary>
    internal static class CampaignPatches
    {
        internal static void AccruePrefix(TributaryRecord r, FactionState fs, out AgencyCampaign.AccrueState __state) =>
            __state = new AgencyCampaign.AccrueState { accrued = r.accruedSilver, arrears = r.arrears, treasury = fs?.treasury ?? 0f };

        internal static void AccruePostfix(TributaryRecord r, CompSettlementLife life, FactionState fs, float pace, AgencyCampaign.AccrueState __state) =>
            Safe(() => AgencyCampaign.Accrued(r, life, fs, pace, __state));

        internal static void SettlePrefix(TributaryRecord r, out AgencyCampaign.SettleState __state) =>
            __state = new AgencyCampaign.SettleState { payments = r?.payments ?? int.MaxValue, paid = r?.paidTotal ?? 0f };

        internal static void SettlePostfix(TributaryRecord r, int silver, AgencyCampaign.SettleState __state) => Safe(() => AgencyCampaign.Settled(r, silver, __state));

        internal static void ReturnPrefix(LivingWorldComponent comp, TributaryRecord r, Settlement s, out AgencyCampaign.ReturnState __state)
        {
            Faction owner = s != null && !s.Destroyed ? s.Faction : null;
            FactionState fs = owner != null ? comp.StateFor(owner) : null;
            __state = new AgencyCampaign.ReturnState { amount = r.accruedSilver, treasury = fs?.treasury ?? 0f, hasOwner = fs != null };
        }

        internal static void ReturnPostfix(LivingWorldComponent comp, TributaryRecord r, Settlement s, AgencyCampaign.ReturnState __state) => Safe(() => AgencyCampaign.Returned(comp, r, s, __state));

        internal static void PayPrefix(TributaryRecord r) => Safe(() => AgencyCampaign.Paying(r));

        internal static void DispatchPrefix(TributaryRecord r, CompSettlementLife life, int silver, CommodityDef goods, float units) => Safe(() => AgencyCampaign.Dispatched(r, life, silver, goods, units));

        internal static void HomePrefix(WorldParty p) => Safe(() => AgencyCampaign.ConvoyHome(p));

        internal static void DeliverPrefix(WorldParty p) => Safe(() => AgencyCampaign.ConvoyDelivers(p));

        private static void Safe(Action report)
        {
            try
            {
                report();
            }
            catch (Exception e)
            {
                Log.Message($"[LivingWorld:campaign] a ledger report threw {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
        }
    }
}
