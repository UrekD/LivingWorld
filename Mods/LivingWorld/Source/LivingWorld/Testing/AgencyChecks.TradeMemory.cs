using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    public static partial class AgencyChecks
    {
        private static readonly List<string> tradeProblems = new List<string>();
        private static readonly string[] tradeKeys = { "lw_lastTradeTick", "lw_lastTradeOwnerId", "lw_lastTradeOwnerLabel", "lw_lastTradeScar" };
        private static readonly HashSet<string> tradePawns = new HashSet<string>();
        private static readonly AccessTools.FieldRef<UniqueIDsManager, int> NextTaleId =
            AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextTaleID");
        private const string VteManagerName = "VanillaTradingExpanded.TradingManager";
        private static (int id, SettlementTradeMemory memory) savedTrade = (-1, null);
        private static (int tales, int ruins) savedEvents;
        private static (string, float, int, int, FactionRelationKind, FactionRelationKind, int) savedMarket;
        private static HashSet<KeyValuePair<string, float>> savedVteLedger;

        private static void RegisterTradeMemory()
        {
            AutoTest.BeforeSave.Insert(0, SeedTradeMemory);
            AutoTest.AfterReload.Add(CheckTradeSave);
            AutoTest.Checks.Add(CheckTradeMemory);
        }

        private static void TradeExpect(bool ok, string name)
        {
            if (!ok) tradeProblems.Add("markettraces: " + name);
            Log.Message($"[LivingWorld:test] markettraces {(ok ? "ok" : "FAIL case")} {name}");
        }

        private static CompSettlementLife TradeTown() => (LivingWorldComponent.WorldObjectById(savedTrade.id) as Settlement)?.GetComponent<CompSettlementLife>();
        private static (int, int, string, int)? TradeFields(SettlementTradeMemory memory) =>
            memory == null ? null : (memory.Tick, memory.OwnerId, memory.OwnerLabel, memory.Scar);
        private static SettlementTradeMemory SnapshotTrade(CompSettlementLife life) => new SettlementTradeMemory(
            SimClock.TicksAbs, life.Settlement.Faction.loadID, life.Settlement.Faction.Name, life.Scar() >= CompSettlementLife.ScarVisible ? 1 : 0);

        private static void SeedTradeMemory()
        {
            CompSettlementLife life = TradeMemoryFixture.FindTown() ?? throw new InvalidOperationException("SKIP no eligible market");
            savedEvents = TradeEventCounts();
            savedMarket = MarketState(life);
            savedVteLedger = SnapshotVteLedger();
            savedTrade = (life.Settlement.ID, SnapshotTrade(life));
            using var fixture = new TradeMemoryFixture(life);
            TradeExpect(fixture.ExchangeSale(), "whole sale stores date, owner and scar");
        }

        private static (string, float, int, int, FactionRelationKind, FactionRelationKind, int) MarketState(CompSettlementLife life)
        {
            Faction owner = life.Settlement.Faction, colony = Faction.OfPlayer;
            FactionRelation a = owner.RelationWith(colony), b = colony.RelationWith(owner);
            return (string.Join(",", life.stock), life.recentTrade, a.baseGoodwill, b.baseGoodwill, a.kind, b.kind,
                Find.HistoryEventsManager.GetLastTicksGame(HistoryEventDefOf.GaveGift, owner));
        }

        private static (int tales, int ruins) TradeEventCounts() =>
            (Find.TaleManager.AllTalesListForReading.Count(t => t.def == TaleDefOf.TradedWith),
                TraceContext.Live.chronicle.entries.Count(e => e.defName == "LW_RuinResettled"));

        private static Dictionary<ThingDef, float> VteLedger()
        {
            if (!TradeFaults.VteActive) return null;
            Type type = AccessTools.TypeByName(VteManagerName);
            if (type != null && Current.Game?.GetComponent(type) is { } manager
                && AccessTools.Field(type, "thingsAffectedBySoldPurchasedMarketValue")?.GetValue(manager) is Dictionary<ThingDef, float> ledger)
                return ledger;
            throw new InvalidOperationException("SKIP VTE is active but its trade ledger is unavailable");
        }

        private static HashSet<KeyValuePair<string, float>> SnapshotVteLedger() => VteLedger()?.Select(entry =>
            new KeyValuePair<string, float>(entry.Key.defName, entry.Value)).ToHashSet();

        private static void CheckTradeSave()
        {
            CompSettlementLife life = TradeTown();
            TradeExpect(savedTrade.memory != null && TradeFields(life?.LastTrade) == TradeFields(savedTrade.memory), "record round trip by settlement ID");
            TradeExpect(life != null && MarketState(life) == savedMarket, "halfway stock, recent trade, bilateral relations and gift history match pre-fixture values");
            CheckTradeXml("LivingWorldAutotest", savedTrade.memory);
        }

        private static void CheckTradeXml(string name, SettlementTradeMemory expected, int? expectedTaleId = null)
        {
            XDocument xml = XDocument.Load(GenFilePaths.FilePathForSavedGame(name));
            XElement[] fields = xml.Descendants().Where(e => e.Name.LocalName.StartsWith("lw_lastTrade", StringComparison.Ordinal)).ToArray();
            string[] values = expected == null ? Array.Empty<string>() : new[] { expected.Tick.ToString(), expected.OwnerId.ToString(), expected.OwnerLabel, expected.Scar.ToString() };
            TradeExpect(expected == null ? fields.Length == 0 : fields.Length == 4 && fields.All(f => f.Parent == fields[0].Parent)
                && tradeKeys.Zip(values).All(kv => (string)fields[0].Parent.Element(kv.First) == kv.Second), name + " flat trade fields");
            TradeExpect(!xml.Descendants().Any(e => !e.HasElements && tradePawns.Contains(e.Value))
                && xml.Descendants("def").Count(e => e.Value == "TradedWith") == savedEvents.tales
                && xml.Descendants("def").Count(e => e.Value == "LW_RuinResettled") == savedEvents.ruins,
                $"{name} has no fixture pawn, trade tale or refounding entry (pawn IDs: {string.Join(" ", tradePawns)})");
            if (expectedTaleId is int baseline)
            {
                int taleId = (int?)xml.Root.Element("game").Element("uniqueIDsManager").Element("nextTaleID") ?? 0;
                TradeExpect(taleId == baseline, $"{name} nextTaleID {taleId} matches pre-suite value {baseline}");
            }
            if (TradeFaults.VteActive)
            {
                XElement ledger = xml.Descendants("li").SingleOrDefault(e => (string)e.Attribute("Class") == VteManagerName)
                    ?.Element("playerTransactionsBySoldPurchasedMarketValue");
                XElement[] keys = ledger?.Element("keys")?.Elements("li").ToArray();
                XElement[] amounts = ledger?.Element("values")?.Elements("li").ToArray();
                TradeExpect(savedVteLedger != null && keys?.Length == savedVteLedger.Count && amounts?.Length == savedVteLedger.Count
                    && savedVteLedger.SetEquals(keys.Zip(amounts, (key, amount) => new KeyValuePair<string, float>(key.Value, (float)amount))),
                    name + " VTE ledger matches pre-fixture state");
            }
        }

        private static IEnumerable<string> CheckTradeMemory()
        {
            CompSettlementLife life = TradeTown();
            if (savedTrade.memory == null || TradeFields(life?.LastTrade) != TradeFields(savedTrade.memory))
            {
                TradeExpect(false, "SKIP verified trade baseline required for negative cases");
                return tradeProblems;
            }
            CheckMalformedTradeFields();
            if (AutoTest.Plan == "markettraces-lifecycle")
                CheckTradeLifecycle(life);
            else
            {
                var market = MarketState(life);
                savedEvents = TradeEventCounts();
                savedVteLedger = SnapshotVteLedger();
                int nextTaleId = NextTaleId(Find.UniqueIDsManager);
                RunTradeCases(life);
                PrepareTradeSave(life, market, nextTaleId);
            }
            return tradeProblems;
        }

        private static List<Message> LiveMessages => AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");

        /// <summary>The lines on screen that point at a town.</summary>
        private static string[] LinesAbout(Settlement town) =>
            LiveMessages.Where(m => m.lookTargets?.targets?.Any(t => t.WorldObject == town) == true).Select(m => m.text).ToArray();

        /// <summary>The one line after a deal with a known market: the town's plea first, else the goods that moved; none where nothing was traded.</summary>
        private static void CheckMarketLine(CompSettlementLife life, TradeMemoryFixture fixture)
        {
            var world = TraceContext.Live;
            Settlement town = life.Settlement;
            var before = (Stock: (float[])life.stock.Clone(), life.recentTrade, life.LastTrade, world.aidRequests);
            Message[] shown = LiveMessages.ToArray();
            void Deal(string name, Func<DealProbe, bool> outcome, Func<string> line, Action<DealProbe> setup, bool? records = true, int hits = 0)
            {
                LiveMessages.Clear();
                fixture.Run(name, d =>
                {
                    string expected = line();
                    return outcome(d) && (expected == null ? LinesAbout(town).Length == 0 : LinesAbout(town).SequenceEqual(new[] { expected }));
                }, setup, records: records, hits: hits);
            }
            try
            {
                LivingWorldMod.Settings.marketPrices = true;
                var aid = new AidRequest { settlementId = town.ID, issuerFactionId = town.Faction.loadID,
                    deadlineTicks = Find.TickManager.TicksGame + GenDate.TicksPerDay, wanted = 300f };
                world.aidRequests = new List<AidRequest> { aid };
                Deal("a sale just short of the plea still shows a shortfall", d => d.Exchanged && aid.delivered > 299.5f && !aid.done,
                    () => "LW_MarketReceipt_PleaProgress".Translate(town.Label.Named("TOWN"), aid.commodity.label.Named("GOOD"),
                        299.Named("DELIVERED"), 300.Named("WANTED")).Resolve(),
                    d =>
                    {
                        aid.commodity = Commodities.Of(d.Sale.def);
                        aid.delivered = 299.6f - 2 * d.Sale.MarketValue;
                        if (Commodities.Of(d.Purchase.def) == aid.commodity) aid.delivered += d.Purchase.MarketValue;
                        d.Sell(2);
                        d.Purchase.stackCount = 1; // keep the whole-stack receipt with a smaller withdrawal
                        d.Buy();
                    });
                float credited = aid.delivered, volume = life.recentTrade, bought = 0f;
                float[] expectedStock = (float[])life.stock.Clone();
                fixture.Run("a skipped sale earns no aid or trade volume", d => d.Exchanged && d.SaleHeld && d.PurchaseHeld
                    && aid.delivered == credited && life.stock.SequenceEqual(expectedStock)
                    && UnityEngine.Mathf.Approximately(life.recentTrade, volume + bought), d =>
                {
                    CommodityDef purchase = Commodities.Of(d.Purchase.def);
                    float value = d.Purchase.MarketValue * d.Purchase.stackCount;
                    if (purchase == aid.commodity) credited -= value;
                    bought = value / purchase.silverPerUnit;
                    expectedStock[purchase.index] = Math.Max(0f, expectedStock[purchase.index] - bought);
                    d.SkipRows.Add(d.Sell());
                    d.Buy();
                }, records: true, hits: 1);
                aid.delivered = 0f;
                CheckPackHandoff(fixture, aid);
                world.aidRequests = new List<AidRequest>();
                float[] stock = null;
                CommodityDef[] goods = null;
                int available = 0; // of the good sold: what the town got goes into use and is not for sale
                Deal("a deal without a plea names the goods that moved", d => d.Exchanged && fixture.Town.Goods.Where(t => t.def == d.Sale.def).Sum(t => t.stackCount) == available,
                    () => "LW_MarketReceipt_Stock".Translate(town.Label.Named("TOWN"), goods.Where(g => life.stock[g.index] != stock[g.index])
                        .OrderByDescending(g => Math.Abs(life.stock[g.index] - stock[g.index])).ThenBy(g => g.index)
                        .Select(g => (life.stock[g.index] > stock[g.index] ? "LW_MarketReceipt_More" : "LW_MarketReceipt_Less").Translate(g.label.Named("GOOD")).Resolve())
                        .ToCommaList(useAnd: true).Named("CHANGES")).Resolve(),
                    d =>
                    {
                        goods = new[] { d.Sale.def, d.Purchase.def }.Select(Commodities.Of).Distinct().ToArray();
                        foreach (CommodityDef g in goods) life.stock[g.index] = 10f;
                        stock = (float[])life.stock.Clone();
                        available = fixture.Stock.TotalStackCountOfDef(d.Sale.def) - (d.Purchase.def == d.Sale.def ? d.Purchase.stackCount : 0);
                        d.Sell(1);
                        d.Buy();
                    });
                foreach (bool skip in new[] { false, true })
                    fixture.Run("repacked stock, skipped sale " + skip, d => d.Exchanged
                        && fixture.Stock.TotalStackCountOfDef(d.Sale.def) == (skip ? 3 : 1), d =>
                    {
                        d.Sell(2);
                        d.SkipEndpoint = skip;
                        d.AtExit = () =>
                        {
                            foreach (Thing item in fixture.Stock.Where(t => t.def == d.Sale.def).ToList()) item.Destroy();
                            fixture.Add(fixture.Stock, d.Sale.def, 3);
                        };
                    }, records: null, hits: skip ? 1 : 0);
                Deal("no line for a skipped deal", d => d.Exchanged && d.SaleHeld, () => null, d => { d.Sell(); d.SkipDeal = true; }, records: null, hits: 1);
                LiveMessages.Clear();
                fixture.Run("a gift gets the goodwill message and no market line", d => d.Exchanged && !d.SaleHeld && !LinesAbout(town).Any(l => l.EndsWith("in store.")),
                    d => { d.Sell(); d.Deal.CurrencyTradeable.ForceToDestination(150); }, records: null, gift: true);
                LivingWorldMod.Settings.marketPrices = false;
                Deal("no line with market prices off", d => d.Exchanged && d.PurchaseHeld, () => null, d => d.Buy());
                Patch_TradeDeal_TryExecute.Prefix(null, out var missing);
                Patch_TradeDeal_TryExecute.Finalizer(true, null, true, true, null);
                TradeExpect(missing == null, "the market line tolerates missing injected input");
            }
            finally
            {
                Array.Copy(before.Stock, life.stock, before.Stock.Length);
                (life.recentTrade, life.LastTrade, world.aidRequests) = (before.recentTrade, before.LastTrade, before.aidRequests);
                LiveMessages.Clear();
                LiveMessages.AddRange(shown);
            }
        }

        private static void RunTradeCases(CompSettlementLife life)
        {
            using var fixture = new TradeMemoryFixture(life, isolateHistory: true);
            using var faults = new TradeFaults(full: true);
            fixture.Run("empty deal and opening only", d => d.OpenedWithBaseline && d.Success && !d.Traded && d.SaleHeld && d.PurchaseInStock);
            fixture.Run("unaffordable purchase", d => !d.Success && !d.Traded && d.PurchaseInStock,
                d => { d.Deal.CurrencyTradeable.thingsColony.Clear(); d.Buy(); });
            fixture.Run("gift transfers merchandise and gains goodwill", d => d.Exchanged && d.SaleInStock && fixture.Town.Faction.PlayerGoodwill > 0
                && Find.HistoryEventsManager.GetLastTicksGame(HistoryEventDefOf.GaveGift, fixture.Town.Faction) == SimClock.Now,
                d => { d.Sell(); d.Deal.CurrencyTradeable.ForceToDestination(150); }, gift: true);
            fixture.Run("currency only", d => d.Exchanged && d.SaleHeld && d.PurchaseInStock && d.PaidSilver(3),
                d => d.Currency = true, hits: 1);
            fixture.Run("skipped deal with positive flags", d => d.Exchanged && d.SaleHeld, d => { d.Sell(); d.SkipDeal = true; }, hits: 1);
            fixture.Run("skipped endpoint with positive flags", d => d.Exchanged && d.SaleHeld,
                d => { d.Sell(); d.SkipEndpoint = true; }, hits: 1);
            fixture.Run("destroyed receipt", d => d.Exchanged && d.Sale.Destroyed,
                d => { d.Sell(); d.AtExit = () => { if (HasReceipt(d.Sale) && d.SaleInStock) d.Hits++; d.Sale.Destroy(); }; }, hits: 1);
            fixture.Run("split sale", d => d.Exchanged && d.SaleHeld && d.Sale.stackCount == 2 && fixture.Stock.TotalStackCountOfDef(d.Sale.def) == 3,
                d => d.Sell(2));
            Thing merge = null;
            fixture.Run("merged purchase", d => d.Exchanged && d.Purchase.Destroyed && merge.stackCount == 6,
                d => { merge = fixture.Add(fixture.Inventory, d.Purchase.def, 2); d.Buy(); });
            fixture.Run("whole purchase with market prices off", d => d.Exchanged && d.PurchaseHeld && d.Purchase.stackCount == 4,
                d => d.Buy(), records: true);
            fixture.Run("mixed rows prove only purchase", d => d.Exchanged && d.SaleHeld && d.PurchaseHeld,
                d => { d.SkipRows.Add(d.Sell()); d.Buy(); d.AtExit = () => { if (!HasReceipt(d.Sale) && HasReceipt(d.Purchase)) d.Hits++; }; },
                records: true, hits: 2);
            fixture.Run("both rows suppressed", d => d.Exchanged && d.SaleHeld && d.PurchaseInStock,
                d => { d.SkipRows.Add(d.Sell()); d.SkipRows.Add(d.Buy()); }, hits: 2);
            fixture.Run("row throws and deal unwinds", d => d.Error == DealProbe.RowError && d.SaleHeld && TradeMemoryDeal.CurrentAttempt == null,
                d => d.ThrowRow = d.Sell(), hits: 1);
            fixture.Run("nested invocation invalidates attempt", d => d.Exchanged && d.SaleInStock && TradeMemoryDeal.CurrentAttempt == null,
                d => { d.Sell(); d.AtExit = () => {
                    var outer = TradeMemoryDeal.CurrentAttempt;
                    if (HasReceipt(d.Sale) && new TradeDeal().TryExecute(out bool traded) && !traded
                        && outer.Invalidated && TradeMemoryDeal.CurrentAttempt == outer) d.Hits++;
                }; }, hits: 1);
            TradeMemoryDeal.Attempt stale = null;
            fixture.Run("history and worker callbacks are inert", d => d.Exchanged && d.SaleInStock && TradeMemoryDeal.CurrentAttempt == null,
                d => { d.Sell(); d.AtExit = () => { stale = TradeMemoryDeal.CurrentAttempt; if (CheckTradeGuards(life, stale, d.Sale)) d.Hits++; }; }, hits: 1);
            fixture.Run("stale and null callbacks preserve the newer armed deal", d => d.Exchanged && d.SaleInStock && TradeMemoryDeal.CurrentAttempt == null,
                d => { d.Sell(); d.AtExit = () => { if (CheckStaleTrade(life, stale, d.Sale)) d.Hits++; }; }, records: true, hits: 1);
            if (TradeFaults.VteActive)
            {
                fixture.Run("VTE observes the whole sale", d => d.Exchanged && d.SaleInStock && d.Sale.stackCount == 4,
                    d => { d.Sell(); d.WatchVte = true; }, records: true, hits: 1);
                fixture.Run("VTE controlled replacement bypass", d => d.Exchanged && d.SaleInStock && TradeMemoryDeal.CurrentAttempt == null,
                    d => d.ExecuteInstead = () => fixture.Town.GiveSoldThingToTrader(d.Sale, d.Sale.stackCount, fixture.Carrier));
            }
            CheckMarketLine(life, fixture);
            CheckDealEffects(life, fixture);
        }

        private static bool HasReceipt(Thing item) => TradeMemoryDeal.CurrentAttempt?.Receipts.Any(r => r.Stack == item && r.StillHeld()) == true;

        private static bool CheckTradeGuards(CompSettlementLife life, TradeMemoryDeal.Attempt attempt, Thing sale)
        {
            if (attempt?.IsCurrent() != true || !HasReceipt(sale)) return false;
            var before = GuardState(life);
            bool Denied()
            {
                TradeMemoryDeal.Prefix(attempt.Deal, out var denied);
                TradeMemoryDeal.Finalizer(attempt.Deal, attempt, true, true, true, null);
                return denied == null && !SettlementTradeMemory.Lines(life).Any();
            }
            TradeExpect(Task.Run(Denied).GetAwaiter().GetResult() && attempt.IsCurrent() && GuardState(life) == before,
                "worker leaves active receipt, RNG, IDs and Chronicle alone");
            using (SimClock.History(-1)) return Denied() && GuardState(life) == before;
        }

        private static (uint, uint, int, int, int, int, SettlementTradeMemory) GuardState(CompSettlementLife life)
        {
            var comp = LivingWorldComponent.Instance;
            return ((uint)AccessTools.Field(typeof(Rand), "seed").GetValue(null), (uint)AccessTools.Field(typeof(Rand), "iterations").GetValue(null),
                ((ICollection)AccessTools.Field(typeof(Rand), "stateStack").GetValue(null)).Count, comp.IdHighWater, comp.chronicle.Count,
                comp.chronicle.Revision, life.LastTrade);
        }

        private static bool CheckStaleTrade(CompSettlementLife life, TradeMemoryDeal.Attempt stale, Thing sale)
        {
            var active = TradeMemoryDeal.CurrentAttempt;
            if (stale == null || active?.IsCurrent() != true || stale == active || stale.Deal == active.Deal || !HasReceipt(sale)) return false;
            SettlementTradeMemory before = life.LastTrade;
            TradeMemoryDeal.Prefix(null, out var absent);
            TradeMemoryDeal.Finalizer(stale.Deal, stale, true, true, true, null);
            TradeMemoryRow.Prefix(null, out var row);
            TradeMemoryReceipt.Prefix(null, null, null, 0, null, out var receipt);
            TradeMemoryReceipt.Postfix(null, null, 0, null, null, true);
            return absent == null && row == null && receipt == null && active.IsCurrent() && life.LastTrade == before && HasReceipt(sale);
        }

        private static void CheckPackHandoff(TradeMemoryFixture fixture, AidRequest aid)
        {
            Pawn pack = PawnGenerator.GeneratePawn(new PawnGenerationRequest(DefDatabase<PawnKindDef>.GetNamed("Muffalo"), Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            try
            {
                fixture.Caravan.AddPawn(pack, addCarriedPawnToWorldPawnsIfAny: true);
                RoadChecks.Give(fixture.Carrier, ThingDefOf.Steel, 225);
                Thing load = fixture.Add(pack.inventory.innerContainer, fixture.SellDef, 4);
                if (!MassUtility.IsOverEncumbered(fixture.Carrier) || MassUtility.IsOverEncumbered(pack))
                    throw new InvalidOperationException("SKIP pack animal must be the only unencumbered carrier");
                float expectedCredit = 0f;
                fixture.Run("selling a loaded animal keeps the purchase and credits the partial sale once",
                    d => d.Exchanged && d.PurchaseHeld && d.Purchase.stackCount == 4 && fixture.Stock.Contains(pack) && !fixture.Caravan.ContainsPawn(pack)
                        && load.Destroyed && fixture.Stock.TotalStackCountOfDef(d.Sale.def) == 1 && aid.delivered == expectedCredit,
                    d =>
                    {
                        expectedCredit = 2 * d.Sale.MarketValue;
                        if (Commodities.Of(d.Purchase.def) == aid.commodity) expectedCredit -= d.Purchase.stackCount * d.Purchase.MarketValue;
                        TradeExpect(d.Sell(2).thingsColony.Contains(load), "the sale includes both carriers' stacks");
                        Tradeable purchase = d.Buy();
                        d.AnimalRow = d.Transfer(pack, selling: true, 1);
                        d.Deal.AllTradeables.Remove(purchase);
                        d.Deal.AllTradeables.Insert(0, purchase);
                        d.BeforeAnimalSale = () => {
                            if (pack.inventory.innerContainer.Contains(d.Purchase) && HasReceipt(d.Purchase)) d.Hits++;
                        };
                    }, records: true, hits: 1);
            }
            finally { DiscardTradePawn(pack); }
        }

        internal static void CheckPawnTradeAfterSave()
        {
            CompSettlementLife life = TradeTown() ?? throw new InvalidOperationException("SKIP pawn trade needs the saved market");
            using var fixture = new TradeMemoryFixture(life);
            Map map = Neighbourhood.Home;
            Pawn negotiator = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !StatDefOf.TradePriceImprovement.Worker.IsDisabledFor(p)
                && p.mindState.inspirationHandler.CurStateDef != InspirationDefOf.Inspired_Trade);
            Faction faction = fixture.Town.Faction;
            CompSettlementLife origin = map == null ? null : Bridge.NearestSettlement(faction, map.Tile)?.GetComponent<CompSettlementLife>();
            if (negotiator == null || origin?.Active != true) throw new InvalidOperationException("SKIP pawn trade needs home negotiator and inferred market");
            List<Thing> existingGoods = map.listerThings.ThingsOfDef(fixture.BuyDef);
            IntVec3 cell = GenRadial.RadialCellsAround(negotiator.Position, 30f, true).FirstOrDefault(c => c.InBounds(map) && c.Standable(map)
                && !c.Fogged(map) && existingGoods.All(t => t.Position.DistanceToSquared(c) > 169), IntVec3.Invalid);
            if (!cell.IsValid) throw new InvalidOperationException("SKIP no trader position without colony goods near the delivery");
            // The deal only offers silver the trader can reach (Pawn_TraderTracker.ReachableForTrade): a cell
            // behind a wall is not eligible.
            IntVec3[] tiles = GenRadial.RadialCellsAround(cell, 5, true)
                .Where(c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && c.GetFirstItem(map) == null
                    && map.reachability.CanReach(cell, c, Verse.AI.PathEndMode.Touch, TraverseMode.PassDoors, Danger.Some)).Take(2).ToArray();
            if (tiles.Length != 2) throw new InvalidOperationException("SKIP pawn trade needs two clear reachable payment cells");
            bool[] home = tiles.Select(c => map.areaManager.Home[c]).ToArray();
            Pawn trader = PawnGenerator.GeneratePawn(new PawnGenerationRequest(faction.RandomPawnKind(), faction, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Thing good = null;
            Thing[] payments = new Thing[tiles.Length];
            SettlementTradeMemory before = origin.LastTrade;
            float[] stock = (float[])origin.stock.Clone();
            float volume = origin.recentTrade;
            LivingWorldMod.Settings.marketPrices = true;
            try
            {
                GenSpawn.Spawn(trader, cell, map);
                trader.mindState.wantsToTradeWithColony = true;
                trader.trader = new Pawn_TraderTracker(trader) { traderKind = fixture.Town.TraderKind };
                trader.inventory.innerContainer.ClearAndDestroyContents();
                for (int i = 0; i < payments.Length; i++)
                {
                    payments[i] = ThingMaker.MakeThing(ThingDefOf.Silver);
                    payments[i].stackCount = 500;
                    GenSpawn.Spawn(payments[i], tiles[i], map);
                    map.areaManager.Home[tiles[i]] = true;
                }
                Thing silver = payments[1];
                CommodityDef bought = Commodities.Of(fixture.BuyDef);
                // The line names the deal's stock move, and a purchase out of an empty market has none to name.
                if (origin.stock[bought.index] < 1f) origin.stock[bought.index] = 10f;
                bool Exchange(string name, bool known) => fixture.Run(name,
                    d =>
                    {
                        string[] lines = LinesAbout(origin.Settlement);
                        bool tale = Find.TaleManager.AllTalesListForReading.Any(t => t.def == TaleDefOf.TradedWith && t.Concerns(trader));
                        bool ok = d.Exchanged && good.Spawned && silver.stackCount < 500 && payments[0].stackCount == 500
                            && origin.LastTrade == before && origin.recentTrade > volume && lines.Length == (known ? 1 : 0) && tale;
                        // A failed exchange names the clause that broke, lines included, so a world-dependent miss stays diagnosable.
                        if (!ok) Log.Message($"[LivingWorld:trade] {name} witness failed: exchanged={d.Exchanged} goodSpawned={good.Spawned} silver={silver.stackCount} untouched={payments[0].stackCount} lastTradeUnchanged={origin.LastTrade == before} tradedMore={origin.recentTrade > volume} lines=[{string.Join(" | ", lines)}] market={origin.stock[bought.index]:G4} tale={tale}");
                        return ok;
                    },
                    d =>
                    {
                        LiveMessages.Clear();
                        var cash = d.Deal.CurrencyTradeable.thingsColony;
                        if (!payments.All(cash.Contains)) throw new InvalidOperationException("SKIP both silver stacks must be eligible");
                        cash.RemoveAll(item => item != silver);
                        if (cash.Count != 1 || MarketTrade.OriginOf(trader) != origin)
                            throw new InvalidOperationException("SKIP fixture silver or pawn market missing from pawn deal");
                        d.Transfer(good, selling: false, 2);
                    }, trader: trader, negotiator: negotiator);

                TradeExpect(MarketTrade.OriginOf(trader) == null, "an unassigned pawn has no inferred home");
                var world = TraceContext.Live;
                int id = world.IdHighWater;
                Pawn pack = PawnGenerator.GeneratePawn(new PawnGenerationRequest(
                    DefDatabase<PawnKindDef>.GetNamed("Muffalo"), faction, canGeneratePawnRelations: false));
                var lord = new Lord { loadID = -123, faction = faction };
                var context = new IncidentContext { kind = ContextKind.Trade, partyId = 123, lordId = lord.loadID,
                    factionId = faction.loadID, originId = origin.Settlement.ID };
                var figure = new Figure { pawn = trader, role = FigureRole.Merchant, factionId = faction.loadID,
                    homeId = context.originId, name = trader.LabelShort };
                try
                {
                    GenSpawn.Spawn(pack, cell, map);
                    map.lordManager.AddLord(lord);
                    lord.SetJob(new LordJob_TradeWithColony(faction, cell));
                    lord.GotoToil(lord.Graph.StartingToil);
                    lord.AddPawns(new[] { trader, pack });
                    // A trade caravan offers its carrier's inventory in both cases.
                    good = fixture.Add(pack.inventory.innerContainer, fixture.BuyDef, 2);
                    Exchange("nearest-town fallback trades without a line", known: false);
                    good.Destroy();
                    silver.stackCount = 500;
                    good = fixture.Add(pack.inventory.innerContainer, fixture.BuyDef, 2);
                    world.contexts.Add(context);
                    world.figures.Add(figure);
                    if (LineBlocker(map, origin, trader, negotiator, lord, context, figure) is { } why)
                        throw new InvalidOperationException($"SKIP pawn trade line: {why}");
                    Exchange("a trade with a merchant from the town says what moved there", known: true);

                    // Pay first, emptying the only carrier. The trader must take the sale in person.
                    good.Destroy();
                    payments[0].Destroy();
                    good = ThingMaker.MakeThing(fixture.BuyDef);
                    good.stackCount = 6;
                    GenSpawn.Spawn(good, tiles[0], map);
                    pack.inventory.innerContainer.ClearAndDestroyContents();
                    payments[0] = fixture.Add(pack.inventory.innerContainer, ThingDefOf.Silver, 1);
                    Thing kept = fixture.Add(trader.inventory.innerContainer, good.def, 1);
                    float expected = origin.stock[bought.index] + 6 * good.MarketValue / bought.silverPerUnit;
                    fixture.Run("a sale after the last silver reaches the town once", d => d.Exchanged
                        && !pack.inventory.innerContainer.Any && good.Destroyed && kept.stackCount == 1
                        && trader.inventory.innerContainer.TotalStackCountOfDef(good.def) == 1
                        && UnityEngine.Mathf.Approximately(origin.stock[bought.index], expected), d =>
                    {
                        TradeExpect(!d.Deal.AllTradeables.Any(row => row.thingsTrader.Contains(kept)), "private goods stay off the trade list");
                        Tradeable sale = d.Transfer(good, selling: true, 6);
                        sale.thingsColony.RemoveAll(t => t != good);
                        Tradeable currency = d.Deal.CurrencyTradeable;
                        d.Deal.AllTradeables.Remove(currency);
                        d.Deal.AllTradeables.Insert(0, currency);
                    }, trader: trader, negotiator: negotiator);
                }
                finally
                {
                    world.contexts.Remove(context);
                    world.figures.Remove(figure);
                    if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                    DiscardTradePawn(pack);
                }
                TradeExpect(world.IdHighWater == id, "merchant fixture leaves Living World ID cursor unchanged");
            }
            finally
            {
                LivingWorldMod.Settings.marketPrices = false;
                Array.Copy(stock, origin.stock, stock.Length);
                origin.recentTrade = volume;
                for (int i = 0; i < tiles.Length; i++) map.areaManager.Home[tiles[i]] = home[i];
                if (good is { Destroyed: false }) good.Destroy();
                foreach (Thing payment in payments)
                    if (payment is { Destroyed: false }) payment.Destroy();
                DiscardTradePawn(trader);
            }
        }

        /// <summary>The link that stops a pawn trade's market line: it only appears while the
        /// merchant's group still is the arrival it came from, so a world without that group cannot stage the witness.</summary>
        private static string LineBlocker(Map map, CompSettlementLife origin, Pawn trader, Pawn negotiator, Lord lord,
            IncidentContext context, Figure figure)
        {
            if (map is not { IsPlayerHome: true }) return "the home map is not the player home";
            PlanetLayer layer = Territory.LayerOf(origin.Settlement.Tile);
            if (layer is not { IsRootSurface: true } || Territory.LayerOf(map.Tile) != layer)
                return "the market tile is not on the same root layer as the home map";
            if (trader is not { Spawned: true } || trader.Map != map || trader.Faction != origin.Settlement.Faction)
                return "the merchant is not spawned on the home map for the market's faction";
            if (negotiator is not { Spawned: true } || negotiator.Map != map || negotiator.Faction != Faction.OfPlayer)
                return "the negotiator is not spawned on the home map for the player";
            if (lord.faction != trader.Faction || trader.GetLord() != lord || !lord.ownedPawns.Contains(trader)
                || !map.lordManager.lords.Contains(lord))
                return "the merchant's lord does not own it on this map";
            if (Bridge.ContextOf(lord) != context || context.kind != ContextKind.Trade || context.lordId != lord.loadID
                || context.originId != origin.Settlement.ID || context.factionId != origin.Settlement.Faction.loadID)
                return "no arrival context names this merchant's lord and town";
            if (figure is not { Alive: true, role: FigureRole.Merchant } || figure.pawn != trader
                || figure.factionId != origin.Settlement.Faction.loadID || figure.homeId != origin.Settlement.ID
                || figure.name.NullOrEmpty() || Figures.Of(trader) != figure)
                return "the merchant figure is not the live merchant of this town";
            return MarketTrade.OriginOf(trader) == origin ? null : "the merchant has no inferred home market";
        }

        private static void DiscardTradePawn(Pawn pawn)
        {
            tradePawns.Add(pawn.GetUniqueLoadID());
            tradePawns.Add(pawn.ThingID);
            Find.TaleManager.Notify_PawnDiscarded(pawn, silentlyRemoveReferences: true);
            pawn.holdingOwner?.Remove(pawn);
            pawn.inventory.innerContainer.ClearAndDestroyContents();
            if (!pawn.Destroyed) pawn.Destroy();
            if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
            if (!pawn.Discarded) pawn.Discard(silentlyRemoveReferences: true);
        }

        private static void CheckMalformedTradeFields()
        {
            string path = Path.GetTempFileName();
            try
            {
                foreach (var (tick, id, label, scar, wanted) in new (string, string, string, string, (int, int, string, int)?)[]
                {
                    (null, null, null, null, null), ("-5", null, null, null, null), ("invalid", null, null, null, null),
                    ("123", "12", null, "1", (123, -1, null, 1)),
                    ("456", "12", "original", "3", (456, 12, "original", -1)),
                    ("789", null, "original", null, (789, -1, null, -1)),
                    ("1", "invalid", "original", "invalid", (1, -1, null, -1))
                })
                {
                    new XElement("life", tradeKeys.Zip(new[] { tick, id, label, scar })
                        .Where(kv => kv.Second != null).Select(kv => new XElement(kv.First, kv.Second))).Save(path);
                    var life = new CompSettlementLife();
                    Scribe.loader.InitLoading(path);
                    try { life.PostExposeData(); }
                    finally { Scribe.loader.FinalizeLoading(); }
                    TradeExpect(TradeFields(life.LastTrade) == wanted, $"normalize fields ({tick}, {id}, {label}, {scar})");
                }
            }
            finally { File.Delete(path); }
        }

        private static void CheckTradeLifecycle(CompSettlementLife life)
        {
            var comp = TraceContext.Live;
            Settlement town = life.Settlement;
            CompSettlementLife market = comp.activeSettlements.FirstOrDefault(s => s.Settlement.Faction != town.Faction && !s.Settlement.Faction.HostileTo(Faction.OfPlayer))
                ?? throw new InvalidOperationException("SKIP capture requires a second friendly faction");
            SettlementTradeMemory before = life.LastTrade;
            SettlementOps.Capture(town, market.Settlement.Faction);
            life.sackedTicks = SimClock.Now;
            life.sackSeverity = before.Scar == 0 ? 1f : 0f;
            TradeExpect(TradeTown() == life && life.LastTrade == before && town.Faction == market.Settlement.Faction
                && SettlementTradeMemory.Lines(life).SequenceEqual(new[]
                {
                    "LW_TradeMemory_Date".Translate(GenDate.DateFullStringAt(before.Tick, Find.WorldGrid.LongLatOf(town.Tile))).Resolve(),
                    "LW_TradeMemory_Owner".Translate(before.OwnerLabel, town.Faction.Name).Resolve(),
                    (before.Scar == 0 ? "LW_TradeMemory_Scarred" : "LW_TradeMemory_Recovered").Translate().Resolve()
                }), "capture keeps same-town memory and shows changed owner and scar");

            PlanetLayer layer = Find.WorldGrid.Surface;
            PlanetTile site = Enumerable.Range(0, layer.TilesCount).Select(i => new PlanetTile(i, layer)).FirstOrDefault(tile =>
                Territory.CanFound(town.Faction, tile) && TileFinder.IsValidTileForNewSettlement(tile)
                && !Find.WorldObjects.AnyWorldObjectAt(tile) && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(tile), PlanetTile.Invalid);
            if (!site.Valid) throw new InvalidOperationException("SKIP no refoundable site");
            Settlement original = SettlementOps.Found(town.Faction, site, 100f);
            using (var fixture = new TradeMemoryFixture(original.GetComponent<CompSettlementLife>()))
                TradeExpect(fixture.ExchangeSale(), "disposable settlement records an actual exchange");
            SettlementOps.Raze(original, Find.FactionManager.AllFactions.First(f => f.loadID == before.OwnerId));
            DestroyedSettlement ruin = Find.WorldObjects.DestroyedSettlementAt(site);
            if (ruin == null || ruin.HasMap || Find.WorldObjects.AnySettlementBaseAtOrAdjacent(site))
                throw new InvalidOperationException("SKIP raze needs a refoundable ruin");
            Settlement reborn = Expansion.Settle(comp, town.Faction, market.Settlement, site, 100f);
            TradeExpect(original.Destroyed && ruin.Destroyed && reborn != null && reborn.ID != original.ID && reborn.Tile == site
                && reborn.GetComponent<CompSettlementLife>() is { LastTrade: null }, "refounding a seeded site creates a town without a record");
        }

        private static void PrepareTradeSave(CompSettlementLife life, (string, float, int, int, FactionRelationKind, FactionRelationKind, int) market,
            int nextTaleId)
        {
            var comp = TraceContext.Live;
            var inactive = comp.activeSettlements.FirstOrDefault(s => s != life) ?? throw new InvalidOperationException("SKIP preparation needs a second town");
            bool initialized = inactive.initialized;
            float[] stock = (float[])life.stock.Clone();
            float volume = life.recentTrade;
            inactive.LastTrade = life.LastTrade;
            inactive.initialized = false;
            try
            {
                using var fixture = new TradeMemoryFixture(life);
                using var faults = new TradeFaults(full: false);
                LivingWorldMod.Settings.marketPrices = true;
                fixture.Run("removal clears both comps", d => d.Exchanged && d.PurchaseHeld
                    && comp.preparedForRemoval
                    && life.LastTrade == null && inactive.LastTrade == null && TradeMemoryDeal.CurrentAttempt == null,
                    d => { d.Buy(); d.InFinalizer = LivingWorldMod.PrepareForRemoval; }, records: null);
            }
            finally
            {
                inactive.initialized = initialized;
                Array.Copy(stock, life.stock, stock.Length);
                life.recentTrade = volume;
            }
            TradeExpect(MarketState(life) == market, "prepared stock, recent trade, bilateral relations and gift history match pre-suite values");
            const string name = "LW-TradeMemory-Prepared";
            GameDataSaveLoader.SaveGame(name);
            CheckTradeXml(name, null, nextTaleId);
        }

        private sealed class TradeFaults : IDisposable
        {
            internal static bool VteActive => ModsConfig.IsActive("VanillaExpanded.VanillaTradingExpanded");
            private readonly Harmony harmony = new Harmony("urekd.livingworld.test.trade-memory");

            internal TradeFaults(bool full)
            {
                try
                {
                    Patch(typeof(TradeDeal), nameof(TradeDeal.TryExecute), full ? nameof(DealPrefix) : null, nameof(DealPostfix));
                    harmony.Patch(AccessTools.Method(typeof(TradeDeal), nameof(TradeDeal.TryExecute)),
                        finalizer: new HarmonyMethod(typeof(TradeFaults), nameof(DealFinalizer)));
                    if (!full) return;
                    Patch(typeof(TradeDeal), nameof(TradeDeal.UpdateCurrencyCount), postfix: nameof(CurrencyPostfix));
                    Patch(typeof(Tradeable), nameof(Tradeable.ResolveTrade), nameof(RowPrefix));
                    Patch(typeof(Tradeable_Pawn), nameof(Tradeable_Pawn.ResolveTrade), nameof(RowPrefix));
                    Patch(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.GiveSoldThingToTrader), nameof(EndpointPrefix));
                    if (VteActive && AccessTools.Method("VanillaTradingExpanded.TradingManager:RegisterSoldThing") is { } method)
                        harmony.Patch(method, postfix: Hook(nameof(VtePostfix)));
                }
                catch { Dispose(); throw; }
            }

            private void Patch(Type type, string method, string prefix = null, string postfix = null) =>
                harmony.Patch(AccessTools.Method(type, method), prefix: Hook(prefix), postfix: Hook(postfix));
            private static HarmonyMethod Hook(string name) => name == null ? null : new HarmonyMethod(typeof(TradeFaults), name);
            private static bool DealPrefix(TradeDeal __instance, ref bool __result, ref bool actuallyTraded)
            {
                if (DealProbe.Active is not { SkipDeal: true } probe || __instance != probe.Deal) return true;
                probe.Hits++;
                __result = actuallyTraded = true;
                return false;
            }
            private static void DealPostfix(TradeDeal __instance)
            {
                if (DealProbe.Active is { } probe && __instance == probe.Deal) probe.AtExit?.Invoke();
            }
            private static void DealFinalizer(TradeDeal __instance)
            {
                if (DealProbe.Active is { } probe && __instance == probe.Deal) probe.InFinalizer?.Invoke();
            }
            private static void CurrencyPostfix(TradeDeal __instance)
            {
                if (DealProbe.Active is not { Currency: true } probe || __instance != probe.Deal) return;
                probe.Hits++;
                __instance.CurrencyTradeable.ForceToDestination(3);
            }
            private static bool RowPrefix(Tradeable __instance)
            {
                if (DealProbe.Active is not { } probe) return true;
                if (__instance == probe.AnimalRow) probe.BeforeAnimalSale?.Invoke();
                if (__instance == probe.ThrowRow) { probe.Hits++; throw DealProbe.RowError; }
                if (!probe.SkipRows.Contains(__instance)) return true;
                probe.Hits++;
                return false;
            }
            private static bool EndpointPrefix(Thing toGive)
            {
                if (DealProbe.Active is not { SkipEndpoint: true } probe || toGive != probe.Sale) return true;
                probe.Hits++;
                return false;
            }
            private static void VtePostfix(Thing __0, int __1)
            {
                if (DealProbe.Active is { WatchVte: true } probe && __0 == probe.Sale && __1 == 4) probe.Hits++;
            }
            public void Dispose() => harmony.UnpatchAll(harmony.Id);
        }
    }
}
