using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    internal static partial class NoticesChecks
    {
        static partial void RegisterMatters()
        {
            string[] problems = { "notices matters: the midpoint reload did not run the checks" };
            AutoTest.AfterReload.Add(() =>
            {
                var range = Traverse.Create(typeof(Neighbourhood));
                var market = Traverse.Create(typeof(MarketTrade));
                var index = Traverse.Create(typeof(LivingWorldComponent));
                var fields = new[] { range.Field("cachedTile"), range.Field("cachedTick"), range.Field("cachedReach"),
                    market.Field("cachedTrader"), market.Field("cachedOrigin"), market.Field("cachedFrame"),
                    index.Field("objectIndexTick"), index.Field("objectIndexWorld"), index.Field("objectIndexCount"), index.Field("objectIndexDirty"),
                    Traverse.Create(typeof(Territory)).Field("outpostTilesDirty") };
                var values = fields.Select(field => field.GetValue()).ToArray();
                var objects = index.Field("objectById").GetValue<Dictionary<int, WorldObject>>();
                var indexed = objects.ToArray();
                try { problems = CheckMatters(); }
                finally
                {
                    for (int i = 0; i < fields.Length; i++) fields[i].SetValue(values[i]);
                    objects.Clear();
                    foreach (var entry in indexed) objects.Add(entry.Key, entry.Value);
                }
            });
            AutoTest.Checks.Add(() => problems);
        }

        private static string[] CheckMatters()
        {
            var problems = new List<string>();
            void Expect(bool ok, string problem) { if (!ok) problems.Add("notices matters: " + problem); }
            using var random = Rand.Block(0);
            using var fixture = new MattersFixture();
            Settlement town = fixture.Town;
            Figure order = fixture.Order;
            AidRequest aid = fixture.Aid;
            int now = Find.TickManager.TicksGame;
            Matter[] Rows(int tick) => OpenMatters.Build(tick).Where(m => m.sortId == MattersFixture.Id
                && (m.kind == MatterKind.Aid || m.kind == MatterKind.Commission)).ToArray();
            Pawn visitor = Neighbourhood.Home?.mapPawns.FreeColonistsSpawned.FirstOrDefault()
                ?? throw new InvalidOperationException("No spawned pawn for the matters jump check");
            order.pawn = visitor;
            Matter[] rows = Rows(now);
            Expect(rows.Select(m => m.kind).SequenceEqual(new[] { MatterKind.Aid, MatterKind.Commission }), "expected separate rows in deadline order");
            Matter sale = rows.Single(m => m.kind == MatterKind.Aid), handover = rows.Single(m => m.kind == MatterKind.Commission);
            Log.Message($"[LivingWorld:test] notices matters: {sale.what} / {sale.due} | {handover.what} / {handover.due}");
            Expect(sale.what == $"Supply {town.Label} with food: 200 silver worth still wanted · it pays its market price",
                "aid row needs the requested sale, town, commodity and remaining value");
            Map source = visitor.MapHeld;
            Expect(handover.what.StartsWith("Sell 25 simple meals to") && handover.what.Contains("485 silver, fixed")
                && handover.what.Contains($"{Math.Min(Commissions.CountOn(source, order.commissionDef), 25)} of 25 on the {source.Parent.Label} map"),
                "commission row needs the sale direction, item, count, payout and named inventory source");
            order.commissionCount = 1;
            Expect(Rows(now)[1].what.StartsWith("Sell 1 simple meal to"), "commission row must show a count of one");
            order.commissionCount = 25;
            Expect(sale.target.WorldObject == town && handover.target.Thing == visitor, "the sale targets the market and the handover targets the spawned pawn");
            Expect(sale.dueTick == aid.deadlineTicks && sale.due.StripTags().StartsWith("1 day left"), "aid deadline missing");
            Expect(handover.dueTick == order.commissionDue && handover.due.StripTags().StartsWith("due in 2 days")
                && handover.due.StripTags().Contains("lapses in 22 days") && handover.due.Contains("merchant visit") && handover.due.Contains("caravan"),
                "commission deadline or town handover missing");
            CheckGrouping(fixture, now, Expect);
            Expect(!Rows(aid.deadlineTicks + 1).Any(m => m.kind == MatterKind.Aid) && !aid.done, "past aid must disappear before sweep");
            Expect(Rows(order.commissionDue).Single().due.StartsWith("due now; lapses in"), "commission lapse text missing");

            LivingWorldMod.Stored.marketPrices = false;
            Matter pricesOff = Rows(now)[0];
            Expect(pricesOff.what == $"Supply {town.Label} with food: 200 silver worth still wanted"
                && pricesOff.due.Contains("Sales to the town do not count while “Dynamic market prices” is off."),
                "the open request must explain that sales do not credit aid when pricing is off");
            LivingWorldMod.Stored.marketPrices = true;
            var open = new Page_Region();
            void RefreshPanel() => open.RefreshMatters(now, 0, false, LivingWorldComponent.Instance.chronicle.Revision);
            RefreshPanel();
            LivingWorldMod.Stored.figures = false;
            RefreshPanel();
            Expect(open.mattersBuilds == 2, "collection advice did not refresh on disable");
            Expect(Rows(now)[1].due.EndsWith("Enable “Notable people” for collection"), "figures-off row must explain which setting enables collection");
            var letter = new ChoiceLetter_Commission { delivery = true, figureId = order.id, thing = order.commissionDef,
                count = order.commissionCount, price = order.commissionPrice, orderId = order.commissionId };
            Find.LetterStack.LettersListForReading.Add(letter);
            try { Expect(Rows(now)[1].due.EndsWith("Enable “Notable people” for collection"), "figures off invalidates collection advice"); }
            finally { Find.LetterStack.LettersListForReading.Remove(letter); }
            LivingWorldMod.Stored.figures = true;

            Faction owner = town.Faction;
            Faction other = Find.FactionManager.AllFactionsListForReading.First(f => f != owner && FactionState.IsSimulated(f) && !f.HostileTo(Faction.OfPlayer));
            Settlement otherTown = Find.WorldObjects.SettlementBases.First(s => s != town && s.Faction == other);
            var otherAid = new AidRequest { id = MattersFixture.Id - 1, settlementId = otherTown.ID, issuerFactionId = other.loadID, commodity = aid.commodity,
                wanted = 300, deadlineTicks = aid.deadlineTicks };
            var requests = LivingWorldComponent.Instance.aidRequests;
            var ownerField = AccessTools.Field(typeof(WorldObject), "factionInt");
            requests.Add(otherAid);
            try
            {
                Expect(OpenMatters.Build(now).Any(m => m.kind == MatterKind.Aid && m.sortId == otherAid.id && m.target.WorldObject == otherTown)
                    && Rows(now)[0].target.WorldObject == town, "same-commodity aid requests must each target their own town");
                RefreshPanel();
                // Keep aid unchanged while the collection route alone changes.
                requests.Remove(aid);
                RefreshPanel();
                int builds = open.mattersBuilds;
                ownerField.SetValue(town, other);
                RefreshPanel();
                Expect(open.mattersBuilds == builds + 1, "collection advice stayed cached after capture");
                requests.Insert(0, aid);
                order.pawn = owner.leader;
                handover = Rows(now).Single();
                Expect(handover.due.EndsWith("Cannot be handed over now") && handover.target.WorldObject == town,
                    "former owner's handover route must be unavailable and still jump to town");
                aid.settlementId = int.MaxValue;
                Expect(!Rows(now).Any(m => m.kind == MatterKind.Aid), "missing town must hide aid");
            }
            finally
            {
                requests.Remove(otherAid);
                ownerField.SetValue(town, owner);
            }
            aid.done = true;
            order.ClearCommission();
            Expect(Rows(now).Length == 0, "completed matters must leave the list");
            CheckRenewals(Expect);
            return problems.ToArray();
        }

        private static void CheckGrouping(MattersFixture fixture, int now, Action<bool, string> expect)
        {
            var comp = LivingWorldComponent.Instance;
            Figure order = fixture.Order;
            AidRequest aid = fixture.Aid;
            var second = new Figure { id = order.id - 1, name = order.name, homeId = order.homeId, factionId = order.factionId,
                pawn = order.pawn, commissionDef = order.commissionDef, commissionCount = 3,
                commissionPrice = 60, commissionDue = order.commissionDue + 1 };
            var page = new Page_Region();
            void Refresh() => page.RefreshMatters(now, 0, force: true, revision: comp.chronicle.Revision);
            int max = Tuning.T.regionMattersMax, deadline = aid.deadlineTicks;
            try
            {
                Map map = order.pawn.MapHeld;
                second.commissionCount = Commissions.CountOn(map, second.commissionDef) + 1;
                comp.figures.Add(second);
                aid.deadlineTicks = now + 1;
                Tuning.T.regionMattersMax = 1;
                Refresh();
                var all = OpenMatters.Build(now);
                Matter lead = page.matters.Single();
                expect(lead.kind == MatterKind.Aid && lead.sortId == aid.id && lead.urgent && lead.target.WorldObject == fixture.Town
                    && lead.groupHeader?.Contains(fixture.Town.Label) == true && lead.groupHeader.Contains(aid.commodity.label)
                    && lead.groupedAfter?.Select(m => m.sortId).SequenceEqual(new[] { order.id, second.id }) == true
                    && lead.groupedAfter.All(m => m.target.Thing == order.pawn && m.dueTick >= order.commissionDue),
                    "the first unit must keep the sale and both handovers in deadline order with their own targets");
                expect(page.mattersMore == all.Count - 3, "a capped group must count as one unit");
                Log.Message($"[LivingWorld:test] notices grouping: {lead.groupHeader ?? "separate rows"} | {lead.what}");
                Matter stock = lead.groupedAfter.Last();
                string before = stock.what;
                IntVec3 cell = GenRadial.RadialCellsAround(order.pawn.Position, 12f, true)
                    .First(c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && c.GetFirstItem(map) == null);
                Thing meal = GenSpawn.Spawn(second.commissionDef, cell, map);
                try
                {
                    page.RefreshMatters(now, 0.5f, false, comp.chronicle.Revision);
                    expect(stock.what == before, "the stock line refreshed too soon");
                    page.RefreshMatters(now, 1f, false, comp.chronicle.Revision);
                    expect(page.mattersBuilds == 1 && stock.what != before && stock.what == OrderView.From(second, now).Row().what,
                        "the grouped stock line did not refresh independently of the order list");
                    expect(!NestedTags.In(OrderView.From(second, now).Row().due), "a colour inside the same colour: " + OrderView.From(second, now).Row().due);
                }
                finally { meal.Destroy(); }
                Tuning.T.regionMattersMax = all.Count;
                second.homeId = int.MaxValue;
                Refresh();
                expect(page.matters.Any(m => m.sortId == second.id && m.kind == MatterKind.Commission), "a different home must remain standalone");
                second.homeId = order.homeId;
                second.commissionDef = ThingDefOf.Steel;
                Refresh();
                expect(page.matters.Any(m => m.sortId == second.id && m.kind == MatterKind.Commission), "a different commodity must remain standalone");
                aid.settlementId = order.homeId = -1;
                Refresh();
                expect(page.matters.Any(m => m.sortId == order.id && m.kind == MatterKind.Commission), "unknown home IDs must remain standalone");
            }
            finally
            {
                aid.settlementId = order.homeId = fixture.Town.ID;
                aid.deadlineTicks = deadline;
                Tuning.T.regionMattersMax = max;
                comp.figures.Remove(second);
            }
        }

        private static void CheckRenewals(Action<bool, string> expect)
        {
            var comp = LivingWorldComponent.Instance;
            var home = Neighbourhood.Home;
            ThingDef saleGood = DefDatabase<ThingDef>.GetNamed("RawRice");
            int now = Find.TickManager.TicksGame, day = GenDate.TicksPerDay;
            var life = AgencyChecks.TradeMemoryFixture.FindTown(t => t.Tile.Layer == home.Tile.Layer
                && !t.Faction.def.permanentEnemy && t.Faction.PlayerGoodwill >= -10 && t.Visitable
                && t.TraderKind.WillTrade(saleGood)
                && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Tile) <= Neighbourhood.RadiusNoStore(home.Tile, AidRequests.MaxRange))
                ?? throw new InvalidOperationException("No eligible town for the renewal check");
            var town = life.Settlement;
            var archive = Find.Archive.ArchivablesListForReading;
            var messages = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            var letters = Find.LetterStack.LettersListForReading;
            var archived = archive.ToArray();
            var live = messages.ToArray();
            var oldLetters = letters.ToArray();
            var active = comp.activeSettlements.ToArray();
            var old = (comp.aidRequests, comp.followed, comp.lastAidRequestTick,
                life.stock, life.consumptionPerCapita, life.producedDaily, life.importsDaily, Tuning.T.regionMattersMax);
            var ids = AccessTools.GetDeclaredFields(typeof(UniqueIDsManager)).Where(f => !f.IsStatic && f.FieldType == typeof(int)).ToArray();
            var oldIds = ids.Select(f => f.GetValue(Find.UniqueIDsManager)).ToArray();
            int nextId = comp.IdHighWater;
            AidRequest Issue()
            {
                comp.lastAidRequestTick = now - 13 * day;
                for (int i = 0; i < 64; i++)
                {
                    AidRequests.DailyCheck(comp);
                    if (comp.aidRequests.Find(r => !r.done) is { } issued) return issued;
                }
                throw new InvalidOperationException("DailyCheck did not issue a request");
            }
            try
            {
                comp.activeSettlements.Clear();
                comp.activeSettlements.Add(life);
                life.stock = new float[Commodities.Count];
                life.producedDaily = life.importsDaily = new float[Commodities.Count];
                life.consumptionPerCapita = new float[Commodities.Count];
                life.consumptionPerCapita[AidGood.index] = 5f / life.population;
                comp.aidRequests = new();
                comp.followed = new();
                LivingWorldMod.Stored.marketPrices = false;
                comp.lastAidRequestTick = now - 13 * day;
                for (int i = 0; i < 64; i++) AidRequests.DailyCheck(comp);
                expect(comp.aidRequests.Count == 0, "I5 new request when pricing was off");
                LivingWorldMod.Stored.marketPrices = true;
                CommodityDef animals = DefDatabase<CommodityDef>.GetNamed("LW_Animals");
                life.consumptionPerCapita[AidGood.index] = 0f;
                life.consumptionPerCapita[animals.index] = 5f / life.population;
                using (Rand.Block(0))
                    for (int i = 0; i < 64; i++) AidRequests.DailyCheck(comp);
                expect(life.PriceFactor(animals) >= 1.9f && comp.aidRequests.Count == 0,
                    "a livestock shortage should leave the plea slot free");
                life.consumptionPerCapita[animals.index] = 0f;
                life.consumptionPerCapita[AidGood.index] = 5f / life.population;
                // The only town in need stays friendly enough to ask, but we have sided against it.
                War war = SidesChecks.StandAgainst(comp, town.Faction);
                var fair = (life.prosperity, life.recentTrade, life.lastFairTicks, life.fairUntilTicks, town.trader);
                var chronicle = comp.chronicle.Snapshot();
                try
                {
                    town.trader = new Settlement_TraderTracker(town);
                    Shocks.StartFair(comp, life);
                    expect(life.FairOn && !letters.Except(oldLetters).Any(l => l.Label == "LW_FairLabel".Translate(town.Label)),
                        "a shut town must hold its fair without inviting the colony");
                    using (Rand.Block(0))
                        for (int i = 0; i < 64; i++) AidRequests.DailyCheck(comp);
                    expect(comp.aidRequests.Count == 0 && !letters.Except(oldLetters).Any(l => l.Label == "LW_AidLabel".Translate(town.Label)),
                        "a shut town took the aid slot or sent a plea");
                }
                finally
                {
                    comp.wars.Remove(war);
                    (life.prosperity, life.recentTrade, life.lastFairTicks, life.fairUntilTicks, town.trader) = fair;
                    comp.chronicle.Restore(chronicle);
                    comp.aidRequests.Clear();
                }
                var original = Issue();
                expect(original.commodity == AidGood, "a food shortage should still issue a plea");
                foreach (string scenario in new[] { "identical", "town follow", "faction follow", "changed value", "changed issuer", "changed commodity", "legacy", "fulfilled", "outside retention" })
                {
                    var prior = new AidRequest { id = original.id, settlementId = town.ID, settlementName = town.Label,
                        issuerFactionId = scenario == "legacy" ? -1 : original.issuerFactionId + (scenario == "changed issuer" ? 1 : 0),
                        commodity = scenario == "changed commodity" ? Commodities.Of(ThingDefOf.Steel) : original.commodity,
                        wanted = original.wanted - (scenario == "changed value" ? 50 : 0),
                        delivered = 100, deadlineTicks = now - (scenario == "outside retention" ? 31 * day : 1),
                        done = scenario is "fulfilled" or "outside retention", expiredByDeadline = scenario == "outside retention" };
                    comp.aidRequests = new() { prior };
                    if (scenario == "fulfilled")
                    {
                        prior.id++;
                        original.done = original.expiredByDeadline = true;
                        original.deadlineTicks = now - day;
                        comp.aidRequests.Add(original);
                    }
                    comp.followed.Clear();
                    if (scenario == "town follow") comp.followed.Add(new FollowKey { kind = FollowKind.Town, id = town.ID });
                    if (scenario == "faction follow") comp.followed.Add(new FollowKey { kind = FollowKind.Faction, id = town.Faction.loadID });
                    int count = letters.Count;
                    AidRequest issued = Issue();
                    bool quiet = scenario == "identical", renewed = quiet || scenario.EndsWith("follow");
                    expect(issued.issuerFactionId == town.Faction.loadID && issued.renewed == renewed && issued.commodity == AidGood
                        && issued.wanted == 500 && issued.deadlineTicks == now + 15 * day && issued.delivered == 0
                        && comp.lastAidRequestTick == now, scenario + " renewal amount, deadline or metadata changed");
                    expect(letters.Count == count + (quiet ? 0 : 1), scenario + " letter count mismatch");
                    if (scenario is "legacy" or "changed issuer") expect(prior.done && !prior.expiredByDeadline, "invalid issuer was renewed");
                    if (quiet)
                    {
                        expect(prior.expiredByDeadline && messages.Any(m => m.text == "LW_AidExpired".Translate(town.Label, prior.commodity.label).Resolve()),
                            "strict expiry must retain its toast");
                        var earlier = new AidRequest { id = MattersFixture.Id, deadlineTicks = now + 1,
                            settlementId = town.ID, issuerFactionId = town.Faction.loadID, commodity = Commodities.Of(ThingDefOf.Steel), wanted = 100 };
                        comp.aidRequests.Add(earlier);
                        var page = new Page_Region();
                        var all = OpenMatters.Build(now);
                        Tuning.T.regionMattersMax = 1;
                        page.RefreshMatters(now, 0, force: true, revision: comp.chronicle.Revision);
                        expect(page.mattersMore > 0 && page.matters.All(m => m.sortId != issued.id), "fixture must put the renewal beyond the cap");
                        for (int i = 1; i < all.Count && page.mattersMore > 0 && !page.matters.Any(m => m.sortId == issued.id); i++)
                            page.TurnMattersPage(1);
                        Matter row = page.matters.Find(m => m.kind == MatterKind.Aid && m.sortId == issued.id);
                        expect(row?.what == $"Supply {town.Label} with food: 500 silver worth still wanted · it pays its market price · Renewed"
                            && row.dueTick == now + 15 * day && row.due.StripTags().StartsWith("15 days left"),
                            "Region overflow must show the quiet renewal with its full amount and new deadline");
                        Log.Message($"[LivingWorld:test] notices renewal: {letters.Count - count} letters | {row?.what} / {row?.due}");
                        comp.aidRequests.Remove(earlier);
                        CheckRenewalCredit(life, issued, saleGood, now, expect);
                    }
                }
                CheckAidClosures(comp, town, original, now, expect);
            }
            finally
            {
                (comp.aidRequests, comp.followed, comp.lastAidRequestTick,
                    life.stock, life.consumptionPerCapita, life.producedDaily, life.importsDaily, Tuning.T.regionMattersMax) = old;
                comp.activeSettlements.Clear();
                comp.activeSettlements.AddRange(active);
                archive.Clear(); archive.AddRange(archived);
                messages.Clear(); messages.AddRange(live);
                letters.Clear(); letters.AddRange(oldLetters);
                AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(comp, nextId);
                for (int i = 0; i < ids.Length; i++) ids[i].SetValue(Find.UniqueIDsManager, oldIds[i]);
            }
        }

        private static void CheckRenewalCredit(CompSettlementLife life, AidRequest aid, ThingDef saleGood, int now, Action<bool, string> expect)
        {
            var comp = LivingWorldComponent.Instance;
            Settlement town = life.Settlement;
            var order = new Figure { id = MattersFixture.Id - 2, name = town.Faction.leader.LabelShort, pawn = town.Faction.leader,
                homeId = town.ID, homeName = town.Label, factionId = town.Faction.loadID, role = FigureRole.Merchant,
                commissionDef = ThingDefOf.MealSimple, commissionCount = 25, commissionPrice = 485,
                commissionId = MattersFixture.Id - 2, commissionDue = now + 2 * GenDate.TicksPerDay };
            var market = new CommissionChecks.MarketSnap(life);
            var chronicle = comp.chronicle.Snapshot();
            int revision = comp.chronicle.Revision;
            var lastTrade = life.LastTrade;
            var stats = (Commissions.StatDelivered, Commissions.StatDeliveredAtTown);
            Matter[] Group()
            {
                foreach (Matter unit in OpenMatters.BuildRegionUnits(now))
                {
                    if (unit.groupedAfter == null) continue;
                    Matter[] rows = unit.groupedAfter.Prepend(unit).ToArray();
                    if (rows.Any(m => m.kind == MatterKind.Aid && m.sortId == aid.id)
                        && rows.Any(m => m.kind == MatterKind.Commission && m.sortId == order.id)) return rows;
                }
                throw new InvalidOperationException("The renewed aid and commission did not share a Region group");
            }

            comp.figures.Add(order);
            try
            {
                using var trade = new AgencyChecks.TradeMemoryFixture(life);
                float value = 0;
                bool Sell()
                {
                    const int count = 10;
                    Thing food = trade.Add(trade.Inventory, saleGood, count);
                    value = food.MarketValue * count;
                    return trade.Run("renewed aid sale", d => d.Exchanged && trade.Stock.Contains(food) != LivingWorldMod.Stored.marketPrices,
                        d => d.Transfer(food, selling: true, count), records: null, report: false);
                }

                LivingWorldMod.Stored.marketPrices = false;
                const string pricesOff = "Sales to the town do not count while “Dynamic market prices” is off.";
                expect(Group().Single(m => m.kind == MatterKind.Aid && m.sortId == aid.id).due.Contains(pricesOff),
                    "the grouped renewal must show the pricing-off status");
                expect(Sell() && aid.delivered == 0 && order.commissionDef == ThingDefOf.MealSimple,
                    "a real sale with pricing off must leave both requests uncredited");
                LivingWorldMod.Stored.marketPrices = true;
                expect(Sell() && value > 0 && aid.delivered == value && !aid.done && order.commissionCount == 25,
                    "a real qualifying sale must credit aid and leave the commission open at the original count");
                string remaining = (aid.wanted - value).ToString("0.##", CultureInfo.InvariantCulture);
                Matter sale = Group().Single(m => m.kind == MatterKind.Aid && m.sortId == aid.id);
                expect(sale.what.StartsWith($"Supply {town.Label} with {aid.commodity.label}: {remaining} silver worth still wanted") && sale.dueTick == aid.deadlineTicks,
                    "after the sale the grouped aid row must show the remaining amount and the same deadline");

                CommissionChecks.GiveGoods(trade.Caravan, order.commissionDef, order.commissionCount);
                bool handedOver = Commissions.DeliverAtTown(order.id, order.commissionId, trade.Caravan, town);
                expect(handedOver && order.commissionDef == null && Handover.Count(trade.Caravan, ThingDefOf.MealSimple) == 0
                    && CommissionChecks.CaravanSilver(trade.Caravan) == 485 && aid.delivered == value && !aid.done,
                    "a real handover must pay and close the commission without crediting aid");
                var after = OpenMatters.Build(now);
                expect(after.Any(m => m.kind == MatterKind.Aid && m.sortId == aid.id && m.what == sale.what && m.dueTick == sale.dueTick)
                    && !after.Any(m => m.kind == MatterKind.Commission && m.sortId == order.id),
                    "after the handover only the aid action must remain for these two requests");
                Log.Message($"[LivingWorld:test] notices credit: {pricesOff} | sale {aid.delivered:G4} silver credit | handover {handedOver}, {CommissionChecks.CaravanSilver(trade.Caravan)} silver payout");
            }
            finally
            {
                comp.figures.Remove(order);
                market.Restore();
                life.LastTrade = lastTrade;
                comp.chronicle.Restore(chronicle);
                comp.chronicle.Revision = revision;
                (Commissions.StatDelivered, Commissions.StatDeliveredAtTown) = stats;
            }
        }

        private static void CheckAidClosures(LivingWorldComponent comp, Settlement town, AidRequest original, int now, Action<bool, string> expect)
        {
            var hostile = new AidRequest { id = original.id, settlementId = town.ID, issuerFactionId = town.Faction.loadID, commodity = AidGood, wanted = 500, deadlineTicks = now + GenDate.TicksPerDay };
            var lost = new AidRequest { id = original.id + 1, settlementId = int.MaxValue, commodity = AidGood, wanted = 500, deadlineTicks = hostile.deadlineTicks };
            comp.aidRequests = new() { hostile, lost };
            FactionRelation relation = town.Faction.RelationWith(Faction.OfPlayer);
            FactionRelationKind kind = relation.kind;
            try
            {
                relation.kind = FactionRelationKind.Hostile;
                AidRequests.DailyCheck(comp);
            }
            finally { relation.kind = kind; }
            expect(hostile.done && lost.done && hostile.deadlineTicks == now && lost.deadlineTicks == now
                && !hostile.expiredByDeadline && !lost.expiredByDeadline
                && !OpenMatters.Build(now).Any(m => m.kind == MatterKind.Aid && (m.sortId == hostile.id || m.sortId == lost.id)),
                "hostile and lost towns must close their aid rows without marking them as expired renewals");
        }

        internal sealed class MattersFixture : IDisposable
        {
            internal const int Id = -1245;
            private readonly LivingWorldComponent comp = LivingWorldComponent.Instance;
            private readonly bool pricing = LivingWorldMod.Stored.marketPrices;
            private readonly bool figures = LivingWorldMod.Stored.figures;
            internal readonly Settlement Town;
            internal readonly AidRequest Aid;
            internal readonly Figure Order;

            internal MattersFixture()
            {
                Town = AgencyChecks.TradeMemoryFixture.FindTown()?.Settlement ?? throw new InvalidOperationException("No market for the matters fixture");
                int now = Find.TickManager.TicksGame;
                Aid = new AidRequest { id = Id, settlementId = Town.ID, issuerFactionId = Town.Faction.loadID, settlementName = "Notices matters snapshot",
                    commodity = Commodities.Of(ThingDefOf.MealSimple), wanted = 300, delivered = 100, deadlineTicks = now + GenDate.TicksPerDay };
                Order = new Figure { id = Id, homeId = Town.ID, homeName = Town.Label, factionId = Town.Faction.loadID,
                    name = Town.Faction.leader.LabelShort, pawn = Town.Faction.leader, role = FigureRole.Merchant, commissionDef = ThingDefOf.MealSimple,
                    commissionCount = 25, commissionPrice = 485, commissionDue = now + 2 * GenDate.TicksPerDay };
                comp.aidRequests.Add(Aid);
                comp.figures.Add(Order);
                LivingWorldMod.Stored.marketPrices = true;
                LivingWorldMod.Stored.figures = true;
            }

            public void Dispose()
            {
                comp.aidRequests.Remove(Aid);
                comp.figures.Remove(Order);
                LivingWorldMod.Stored.marketPrices = pricing;
                LivingWorldMod.Stored.figures = figures;
            }
        }
    }
}
