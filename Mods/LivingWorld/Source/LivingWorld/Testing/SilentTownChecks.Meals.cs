using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

internal static partial class SilentTownChecks
{
    private static ThingDef Pack => ThingDefOf.MealSurvivalPack;
    private static int savedGate, savedBan, savedFullBan;

    private static void Meals()
    {
        World.RebuildIndexes(seedMissing: true);
        if (!TaintedFood.On) { Check(false, "silent-ano needs Anomaly content"); return; }
        var s = AgencyChecks.TradeMemoryFixture.FindTown(t => t.TraderKind.WillTrade(Pack));
        if (s == null) { Check(false, "no market for meals"); return; }

        ResetClosures(s);
        foreach (string mode in new[] { "whole", "clean", "split", "gift", "off", "caravan", "known", "lost", "merged" })
        {
            try { MealDeal(s, mode); }
            finally
            {
                if (TradeSession.Active) TradeSession.Close();
                LivingWorldMod.Stored.anomalyTowns = true;
                TaintedFood.Clear(s);
            }
        }
        var difficulty = Find.Storyteller.difficulty;
        var style = difficulty.AnomalyPlaystyleDef;
        try
        {
            SeedMeals(s, 12);
            difficulty.AnomalyPlaystyleDef = new AnomalyPlaystyleDef { enableAnomalyContent = false };
            GreyOutbreak.CheckDue(World);
            Check(!TaintedFood.On && s.grey == 0 && !Sickness.Shut(s), "Anomaly content disabled");
        }
        finally { difficulty.AnomalyPlaystyleDef = style; }
        Costs(s);
        Texts(s);
        LateEmergence(s);
        KnownMessage(s);
        HostChecks(s);
        SwarmRange(s);
        PlagueAndMeals(s);
        FallFromMeals();
    }

    // One callback per product stack, including four-meal jobs. Measure the vanilla rolls
    // over 100 thirty-day runs at 100% speed, ten hours of stove work a day, no hauling.
    private static void CookRate(Pawn cook, CompMetalhorrorInfectible meal)
    {
        var recipe = DefDatabase<RecipeDef>.GetNamed("CookMealSurvivalBulk");
        int jobs = Mathf.FloorToInt(10f * GenDate.TicksPerHour / recipe.WorkAmountTotal(null));
        int start = meal.Infections, villages = 0;
        Rand.PushState(1726);
        try
        {
            for (int run = 0; run < 100; run++)
            {
                int before = meal.Infections;
                for (int i = 0; i < 30 * jobs; i++) meal.Notify_RecipeProduced(cook);
                if (meal.Infections - before >= GreyOutbreak.Threshold(80)) villages++;
            }
        }
        finally { Rand.PopState(); }
        float daily = (meal.Infections - start) / 3000f;
        Log.Message($"[LivingWorld:test] silent-ano {jobs} bulk survival jobs per day, {daily:F3} infections/day, {villages}/100 reached 12 in 30 days");
        Check(jobs > 0 && Mathf.Abs(daily / jobs - 0.04f) < 0.005f, "cooking rate");
    }

    private static void MealDeal(CompSettlementLife s, string mode)
    {
        using var fixture = new AgencyChecks.TradeMemoryFixture(s);
        LivingWorldMod.Stored.anomalyTowns = mode != "off";
        LivingWorldMod.Stored.marketPrices = mode is "whole" or "clean";
        bool gift = mode == "gift";
        var implant = (Hediff_MetalhorrorImplant)fixture.Carrier.health.AddHediff(HediffDefOf.MetalhorrorImplant);
        if (mode == "known") implant.SetVisible();
        Thing stack = fixture.Add(fixture.Inventory, Pack, gift ? 1 : 5);
        var meal = stack.TryGetComp<CompMetalhorrorInfectible>();
        for (int i = 0; mode != "clean" && i < 2000 && meal.Infections < (gift ? 1 : 3); i++) meal.Notify_RecipeProduced(fixture.Carrier);
        if (mode == "lost")
            AccessTools.Field(typeof(CompMetalhorrorInfectible), "infectedPawns").SetValue(meal, new List<Pawn> { null });
        fixture.Add(fixture.Inventory, ThingDefOf.Silver, 1000);
        fixture.Add(fixture.Stock, ThingDefOf.Silver, 2000);
        WorldParty merchant = null;
        if (mode == "caravan")
        {
            merchant = WorldParty.Launch(LWPartyDefOf.LW_Merchants, fixture.Town.Faction, fixture.Town, null);
            merchant.SetTraderKind(fixture.Town.TraderKind);
            var stock = new ThingOwner<Thing>(merchant);
            AccessTools.Field(typeof(WorldParty), "stock").SetValue(merchant, stock);
            fixture.Add(stock, ThingDefOf.Silver, 2000);
        }
        ITrader trader = merchant == null ? fixture.Town : merchant;
        int n = mode == "split" || gift ? 1 : 5;
        int expected = mode is "off" or "clean" ? 0 : n == 1 || mode == "lost" ? 1 : 3;
        Tradeable Row() => TradeSession.deal.AllTradeables.First(t => t.ThingDef == Pack);
        try
        {
            Thing older = mode == "merged" ? fixture.Add(fixture.Stock, Pack, 2) : null;
            string inspect = s.CompInspectStringExtra();
            int letters = Find.LetterStack.LettersListForReading.Count;
            TradeSession.SetupWith(trader, fixture.Carrier, gift);
            Row().ForceToDestination(n);
            TradeSession.deal.UpdateCurrencyCount();
            string tip = Row().GetPriceTooltip(TradeAction.PlayerSells);
            Check(!tip.ToLowerInvariant().Contains("infect") && !tip.ToLowerInvariant().Contains("metalhorror"), mode + " tip revealed a meal");
            Patch_TradeDeal_TryExecute.Prefix(TradeSession.deal, out var skipped);
            Patch_TradeDeal_TryExecute.Finalizer(!gift, skipped, true, true, null);
            Check(s.grey == 0, mode + " skipped row counted");
            if (older != null)
            {
                Patch_TradeDeal_TryExecute.Prefix(TradeSession.deal, out var capture);
                trader.GiveSoldThingToTrader(stack, n, fixture.Carrier);
                Check(older.TryAbsorbStack(stack, respectStackLimit: false), "could not merge sale");
                Patch_TradeDeal_TryExecute.Finalizer(true, capture, true, true, null);
            }
            else Check(TradeSession.deal.TryExecute(out bool traded) && traded != gift, mode + " failed or unexpected trade flag");
            Check(s.grey == expected && (mode == "lost" ? s.greySigns == null && s.greyRevealed == 0
                : expected == 0 || s.greySigns?.Count == expected && s.greySigns.All(x => x == implant.Biosignature))
                && s.greyKnown == (mode == "known"), mode + " count or knowledge");
            Check(!GreyOutbreak.Visible(s) && GreyOutbreak.TabLine(s) == null && !Sickness.Shut(s)
                && Sickness.TabLine(s) == null && letters == Find.LetterStack.LettersListForReading.Count
                && (mode is "whole" or "clean" || s.CompInspectStringExtra() == inspect), mode + " hidden infection disclosed");
            GreyOutbreak.Warn(s);
            Check(s.grey == expected, mode + " early warning");
            if (mode == "whole")
                Check(World.nextOutbreakCheck == s.greySince + 30L * GenDate.TicksPerDay, "first sale did not set a deadline");
            TradeSession.Close();
            if (mode == "split") Check(meal.Infections == 2 && stack.stackCount == 4, "split did not leave two infections");
            if (mode != "off")
                Check(trader.Goods.Where(t => t.def == Pack).Sum(t => t.stackCount) == (older == null ? 0 : 2)
                    && (older == null || older.TryGetComp<CompMetalhorrorInfectible>().Infections == 0),
                    mode + " sold meals or infections left for resale");
            if (mode == "whole")
            {
                TaintedFood none = null;
                TaintedFood.Capture(ref none, fixture.Add(fixture.Inventory, ThingDefOf.Pemmican, 1));
                Check(none == null, "pemmican counted");
                CookRate(fixture.Carrier, fixture.Add(fixture.Inventory, Pack, 1).TryGetComp<CompMetalhorrorInfectible>());
            }
        }
        finally
        {
            if (TradeSession.Active) TradeSession.Close();
            merchant?.Disband();
            fixture.Carrier.health.RemoveHediff(implant);
        }
    }

    private static void SeedMeals(CompSettlementLife s, int count, bool known = false)
    {
        s.grey = count;
        s.greyKnown = known;
        s.greySince = SimClock.Now - 29 * GenDate.TicksPerDay;
        World.greyTowns.Add(s);
    }

    private static void Costs(CompSettlementLife s)
    {
        var owner = s.Settlement.Faction;
        var other = World.factionStates.Select(fs => fs.faction).First(f => f != owner && Diplomacy.Diplomatic(f)
            && !f.def.permanentEnemyToEveryoneExceptPlayer && f.CanChangeGoodwillFor(Faction.OfPlayer, -1));
        foreach (string mode in new[] { "unknown", "known", "warn", "small", "conquest", "disabled" })
        {
            using var fixture = new AgencyChecks.TradeMemoryFixture(s, isolateHistory: true);
            var old = (s.population, s.garrison, s.fairUntilTicks, s.LastTrade);
            Faction blamed = mode == "conquest" ? other : owner;
            var relations = new[] { blamed.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(blamed) }
                .Select(r => (r, r.baseGoodwill, r.kind)).ToArray();
            var plea = new AidRequest { settlementId = s.Settlement.ID, issuerFactionId = owner.loadID,
                commodity = LWDefOf.LW_Food, wanted = 300f, deadlineTicks = SimClock.Now + GenDate.TicksPerDay };
            if (mode is "unknown" or "known" or "warn") World.aidRequests.Insert(0, plea);
            var state = World.StateFor(blamed);
            var grudges = state.grievances.Select(g => (g, g.amount, g.reason)).ToArray();
            try
            {
                foreach (var (r, _, _) in relations) (r.baseGoodwill, r.kind) = (0, FactionRelationKind.Neutral);
                s.population = mode == "small" ? 40f : 80f;
                s.garrison = 100f;
                bool warn = mode is "warn" or "small", knew = mode == "known";
                int n = mode == "small" ? 22 : warn ? 12 : 4;
                int entries = World.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_GreyOutbreak);
                SeedMeals(s, n, knew || warn);
                GreyOutbreak.CheckDue(World);
                Check(World.nextOutbreakCheck == SimClock.Now + GenDate.TicksPerDay, "last day not scheduled");
                Check(s.grey == n && Near(s.population, mode == "small" ? 40f : 80f) && !Sickness.Shut(s), mode + " spread or early outbreak");
                if (mode == "conquest") { s.Settlement.SetFaction(other); World.RebuildIndexes(seedMissing: false); }
                int previous = owner.PlayerGoodwill, before = blamed.PlayerGoodwill;
                float grudge = Diplomacy.GrudgeAgainst(state, Faction.OfPlayer);
                if (mode == "disabled")
                {
                    LivingWorldMod.Stored.anomalyTowns = false;
                    GreyOutbreak.DailyStep(World);
                    LivingWorldMod.Stored.anomalyTowns = true;
                    Check(s.grey == 0 && !Sickness.Shut(s) && blamed.PlayerGoodwill == before, "switch left an outbreak or blame");
                    continue;
                }
                int max = warn ? 10 : knew ? 40 : 15;
                int loss = -blamed.CalculateAdjustedGoodwillChange(Faction.OfPlayer, -DrugTrade.GoodwillRequest(blamed, max));
                if (warn)
                {
                    GreyOutbreak.Warn(s);
                    Check(s.grey == n && !GreyOutbreak.Visible(s), "visible implant disclosed a signature too soon");
                    s.greyRevealed = n;
                    Check(GreyOutbreak.Visible(s) && GreyOutbreak.CanReach(s.Settlement), "no warning by caravan");
                    GreyOutbreak.Warn(s);
                    GreyOutbreak.Warn(s);
                }
                else s.greySince -= GenDate.TicksPerDay;
                GreyOutbreak.CheckDue(World);
                GreyOutbreak.CheckDue(World);
                Check(World.nextOutbreakCheck == SimClock.Now + 10L * GenDate.TicksPerDay, "gate deadline");
                Check(s.grey == 0 && Near(s.population, mode == "small" ? 20f : warn ? 62f : 68f) && Near(s.garrison, 90f) && Sickness.Shut(s)
                    && !Sickness.Sick(s) && Sickness.TabLine(s) != null && s.CompInspectStringExtra().Contains("LW_Grey_Inspect".Translate().Resolve()),
                    mode + " outcome, gate or notices");
                Check(loss > 0 && loss <= max && before - blamed.PlayerGoodwill == loss && (owner == blamed || owner.PlayerGoodwill == previous)
                    && Near(Diplomacy.GrudgeAgainst(state, Faction.OfPlayer) - grudge, knew ? 40f : 0f)
                    && World.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_GreyOutbreak) == entries + 1, mode + " blame or duplicate");
                var group = new WorldParty { def = LWPartyDefOf.LW_Party, kind = LWPartyDefOf.LW_Visitors };
                PlagueTravel.Depart(group, s);
                Check(!PlagueTravel.Marked(group) && !Sickness.Accepts(s, blamed), "plague from meals");
                var food = LWDefOf.LW_Food;
                Check(Sickness.CanTrade(s, food, TradeAction.PlayerSells) == warn
                    && Sickness.CanTrade(s, food, TradeAction.PlayerBuys) == !knew
                    && Sickness.CanTrade(s, LWDefOf.LW_Medicine, TradeAction.PlayerSells)
                    && Sickness.CanTrade(s, LWDefOf.LW_Medicine, TradeAction.PlayerBuys)
                    && (warn ? !GreyOutbreak.Banned(s) : GreyOutbreak.BanDays(s) == 60), mode + " food ban");
                if (mode is "unknown" or "known" or "warn")
                    Check(plea.done != warn && !plea.expiredByDeadline && (AidRequests.ActiveFor(s.Settlement.ID) == plea) == warn,
                        mode + " food request ended at the wrong time");
                if (mode is "unknown" or "known") BanRows(s, fixture, !knew);
                var clock = SimClock.Save();
                try
                {
                    SimClock.Restore(new(false, 9 * GenDate.TicksPerDay));
                    GreyOutbreak.CheckDue(World);
                    Check(Sickness.Shut(s), "gate opened on day nine");
                    SimClock.Restore(new(false, 10 * GenDate.TicksPerDay));
                    GreyOutbreak.CheckDue(World);
                    Check(!Sickness.Shut(s) && GreyOutbreak.Banned(s) != warn, "gate still shut or ban ended on day ten");
                    if (mode is "unknown" or "known") BanOrders(s, fixture, !knew);
                    SimClock.Restore(new(false, 60 * GenDate.TicksPerDay - 1));
                    Check(GreyOutbreak.Banned(s) != warn, "food ban ended early");
                    SimClock.Restore(new(false, 60 * GenDate.TicksPerDay));
                    GreyOutbreak.DailyStep(World);
                    Check(!GreyOutbreak.Banned(s) && !s.foodBanAllowsPurchases
                        && Sickness.CanTrade(s, food, TradeAction.PlayerSells) && Sickness.CanTrade(s, food, TradeAction.PlayerBuys),
                        "food ban did not end");
                }
                finally { SimClock.Restore(clock); }
            }
            finally
            {
                LivingWorldMod.Stored.anomalyTowns = true;
                Sickness.Clear(s);
                TaintedFood.Clear(s);
                (s.population, s.garrison, s.fairUntilTicks, s.LastTrade) = old;
                if (s.Settlement.Faction != owner) s.Settlement.SetFaction(owner);
                foreach (var (r, goodwill, kind) in relations) (r.baseGoodwill, r.kind) = (goodwill, kind);
                World.aidRequests.Remove(plea);
                state.grievances.Clear();
                foreach (var (g, amount, reason) in grudges) { (g.amount, g.reason) = (amount, reason); state.grievances.Add(g); }
                World.RebuildIndexes(seedMissing: false);
            }
        }
    }

    // Run before any other case seeds the world. The settings switches reset all towns.
    private static void ResetClosures(CompSettlementLife s)
    {
        int now = SimClock.Now, day = GenDate.TicksPerDay;
        var settings = LivingWorldMod.Stored;
        var old = (settings.silentTowns, settings.anomalyTowns, World.aidRequests, World.nextOutbreakCheck);
        foreach (bool anomalyFirst in new[] { false, true })
        {
            var request = new AidRequest { settlementId = s.Settlement.ID, issuerFactionId = s.Settlement.Faction.loadID,
                commodity = Commodities.Of(ThingDefOf.Steel), deadlineTicks = now + 8 * day };
            try
            {
                // Day seven of plague. Gates closed on day three and a second hold began on day five.
                World.aidRequests = new() { request };
                s.sickKind = SickKind.Plague;
                s.sickSince = now - 7 * day;
                s.gateSince = Sickness.ShutSince(s);
                s.greyUntil = now + 8L * day;
                World.sickTowns.Add(s);
                Check(Sickness.Outbreak(s) && AidRequests.Paused(request), "overlapping closures did not pause steel aid");
                if (anomalyFirst)
                {
                    settings.anomalyTowns = false;
                    TaintedFood.Reset();
                    Check(s.greyUntil == 0 && AidRequests.Paused(request) && request.deadlineTicks == now + 8 * day,
                        "turning off Anomaly reopened a town with plague");
                }
                settings.silentTowns = false;
                Sickness.Reset();
                Check(s.sickKind == SickKind.None && s.greyUntil == 0 && !AidRequests.Paused(request)
                    && request.deadlineTicks == now + 12 * day, "four days shut should move aid from day 15 to day 19");
            }
            finally
            {
                Sickness.Clear(s);
                (settings.silentTowns, settings.anomalyTowns, World.aidRequests, World.nextOutbreakCheck) = old;
            }
        }
    }

    private static void PlagueAndMeals(CompSettlementLife s)
    {
        using var fixture = new AgencyChecks.TradeMemoryFixture(s);
        var was = (s.population, s.garrison, s.prosperity, s.hunger, s.famineDays, s.stock, s.fairUntilTicks);
        try
        {
            s.stock = (float[])s.stock.Clone();
            Start(s);
            Sickness.Aid(s, 160f);
            Sickness.Step(s, 1);
            SeedMeals(s, 1);
            s.greyRevealed = 1;
            HeldStudent(s);
            Check(Sickness.Sick(s) && Sickness.Outbreak(s) && Near(s.sickSaved, 2f) && Near(s.sickAid, 2f)
                && Near(s.sickToll, 34f) && s.greyDead == 3 && Near(s.sickDead, 0f)
                && World.sickTowns.Count(t => t == s) == 1, "warning erased plague or relief");
            Sickness.Step(s, 2);
            Sickness.Step(s, 3);
            Check(Near(s.sickSaved, 4f) && Near(s.sickDead, 2f), "plague did not continue after a warning");
            s.sickSince -= 11 * GenDate.TicksPerDay;
            Sickness.EndHold(s);
            Check(!Sickness.Outbreak(s) && Sickness.Sick(s) && Sickness.Shut(s) && Near(s.sickSaved, 4f),
                "ending meal closure ended plague");
            Sickness.Hold(s, 3);
            Sickness.Step(s, Tuning.T.sickDays);
            Check(!Sickness.Sick(s) && Sickness.Outbreak(s) && Sickness.Shut(s) && World.sickTowns.Contains(s),
                "plague recovery opened gates during meal closure");
        }
        finally
        {
            TaintedFood.Clear(s);
            Sickness.Clear(s);
            (s.population, s.garrison, s.prosperity, s.hunger, s.famineDays, s.stock, s.fairUntilTicks) = was;
            World.RebuildIndexes(seedMissing: false);
        }
    }

    private static void HeldStudent(CompSettlementLife s)
    {
        using var random = Rand.Block(1726);
        using var messages = new CommissionChecks.MessageScope();
        var policy = LivingWorldMod.Stored.letterPolicy;
        var town = s.Settlement;
        var trip = new WorldParty { def = LWPartyDefOf.LW_Party, kind = LWPartyDefOf.LW_Envoy, destinationId = town.ID,
            mission = (byte)EnvoyMission.PlayerLearn, lw_abroadSince = 0 };
        trip.SetFaction(Faction.OfPlayer);
        var passengers = new ThingOwner<Thing>(trip);
        AccessTools.Field(typeof(WorldParty), "stock").SetValue(trip, passengers);
        var student = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
        try
        {
            Check(passengers.TryAdd(student, canMergeWithExistingStacks: false), "student could not join the trip");
            WorldParty.All.Add(trip);
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Off;
            int letters = Find.LetterStack.LettersListForReading.Count;
            GreyOutbreak.Warn(s);
            int days = Mathf.CeilToInt(Sickness.OpensIn(s) / (float)GenDate.TicksPerDay);
            string held = "LW_Abroad_Held".Translate(student.Named("PAWN"), town.Label.Named("TOWN"),
                CountLabel.Days(Tuning.T.sickDays).Named("DAYS")).Resolve();
            Check(GreyOutbreak.Letter(town, 1, 3, false, false, true, 0, false, days).Contains(CountLabel.Days(Tuning.T.sickDays)),
                "outbreak letter ignored the longer plague closure");
            Check(Find.LetterStack.LettersListForReading.Count == letters
                && messages.Seen.Count(m => m.def == MessageTypeDefOf.NegativeEvent && m.text.StripTags() == held.StripTags()) == 1,
                "letters off hid the student or gave the shorter meal closure");
        }
        finally
        {
            LivingWorldMod.Stored.letterPolicy = policy;
            WorldParty.All.Remove(trip);
            passengers.Remove(student);
            if (!student.Destroyed) student.Destroy();
            if (Find.WorldPawns.Contains(student)) Find.WorldPawns.RemovePawn(student);
            if (!student.Discarded) student.Discard(silentlyRemoveReferences: true);
        }
    }

    private static void BanRows(CompSettlementLife s, AgencyChecks.TradeMemoryFixture fixture, bool canBuy)
    {
        using var messages = new CommissionChecks.MessageScope();
        string reason = GreyOutbreak.BanLine(s);
        Check(reason.Contains("still buy food") == canBuy && GreyOutbreak.BanReason(s, Pack, TradeAction.PlayerSells) == reason
            && GreyOutbreak.BanReason(s, Pack, TradeAction.PlayerBuys) == (canBuy ? null : reason), "wrong food refusal");
        fixture.Add(fixture.Inventory, Pack, 2);
        fixture.Add(fixture.Inventory, ThingDefOf.Silver, 1000);
        foreach (bool visiting in new[] { false, true })
        {
            WorldParty merchant = null;
            try
            {
                var stock = fixture.Stock;
                if (visiting)
                {
                    merchant = WorldParty.Launch(LWPartyDefOf.LW_Merchants, fixture.Town.Faction, fixture.Town, null);
                    merchant.SetTraderKind(fixture.Town.TraderKind);
                    stock = new ThingOwner<Thing>(merchant);
                    AccessTools.Field(typeof(WorldParty), "stock").SetValue(merchant, stock);
                }
                ITrader trader = visiting ? merchant : fixture.Town;
                fixture.Add(stock, Pack, 1);
                fixture.Add(stock, ThingDefOf.Pemmican, 5);
                fixture.Add(stock, ThingDefOf.Silver, 1000);
                int before = fixture.Inventory.TotalStackCountOfDef(Pack);
                TradeSession.SetupWith(trader, fixture.Carrier, true);
                Tradeable gift = TradeSession.deal.AllTradeables.First(t => t.ThingDef == Pack);
                Check(!gift.TraderWillTrade, "ban allowed a gift row");
                gift.ForceToDestination(1);
                Check(!TradeSession.deal.TryExecute(out _) && fixture.Inventory.TotalStackCountOfDef(Pack) == before,
                    "gift bypassed ban");
                TradeSession.Close();

                TradeSession.SetupWith(trader, fixture.Carrier, false);
                var deal = TradeSession.deal;
                Tradeable meals = deal.AllTradeables.First(t => t.ThingDef == Pack);
                Tradeable pemmican = deal.AllTradeables.First(t => t.ThingDef == ThingDefOf.Pemmican);
                Check(meals.TraderWillTrade == canBuy, "shared food row has wrong availability");
                meals.ForceToDestination(1);
                Check(!deal.TryExecute(out _) && fixture.Inventory.TotalStackCountOfDef(Pack) == before,
                    "stale meal sale bypassed ban");
                pemmican.ForceToSource(1);
                messages.Clear();
                Check(!deal.TryExecute(out _) && fixture.Inventory.TotalStackCountOfDef(Pack) == before
                    && stock.TotalStackCountOfDef(ThingDefOf.Pemmican) == 5
                    && messages.Seen.Any(m => m.def == MessageTypeDefOf.RejectInput && m.text.StripTags() == reason.StripTags()),
                    "mixed deal moved food or gave the wrong refusal");
                // Leave the purchase in place and switch the shared meal row to buying too.
                meals.ForceToSource(1);
                deal.UpdateCurrencyCount();
                bool success = deal.TryExecute(out bool traded);
                Check(success == canBuy && traded == canBuy && fixture.Inventory.TotalStackCountOfDef(Pack) == before + (canBuy ? 1 : 0)
                    && stock.TotalStackCountOfDef(ThingDefOf.Pemmican) == (canBuy ? 4 : 5),
                    (visiting ? "merchant" : "town") + " food purchase under ban");
            }
            finally
            {
                if (TradeSession.Active) TradeSession.Close();
                merchant?.Disband();
            }
        }
    }

    private static void BanOrders(CompSettlementLife s, AgencyChecks.TradeMemoryFixture fixture, bool canBuy)
    {
        using var random = Rand.Block(1726);
        using var messages = new CommissionChecks.MessageScope();
        DrugTradeChecks.WithGroup(s, 1, null, lord =>
        {
            var pawn = lord.ownedPawns[0];
            var map = pawn.Map;
            var town = fixture.Town;
            var f = new Figure { id = -5, pawn = pawn, role = FigureRole.Merchant, factionId = town.Faction.loadID,
                homeId = town.ID, homeName = town.Label, name = pawn.LabelShort };
            var payer = World.StateFor(town.Faction);
            var meals = ThingMaker.MakeThing(ThingDefOf.MealSimple);
            var offer = new ChoiceLetter_Commission { figureId = f.id, relatedFaction = town.Faction, thing = meals.def, count = 10, price = 100 };
            var letters = Find.LetterStack.LettersListForReading;
            var old = (payer.treasury, s.fame, s.stock, s.consumptionPerCapita, s.producedDaily, s.importsDaily,
                LivingWorldMod.Stored.figures, Commissions.SilverPlacer);
            bool paid = false;
            try
            {
                LivingWorldMod.Stored.figures = true;
                World.figures.Insert(0, f);
                payer.treasury = 10000;
                s.fame = 0;
                s.stock = new float[Commodities.Count];
                s.producedDaily = new float[Commodities.Count];
                s.importsDaily = new float[Commodities.Count];
                s.consumptionPerCapita = new float[Commodities.Count];
                s.consumptionPerCapita[LWDefOf.LW_Food.index] = 1f;
                meals.stackCount = offer.count;
                GenSpawn.Spawn(meals, map.AllCells.First(c => c.Standable(map) && !c.Fogged(map) && c.GetFirstItem(map) == null), map);
                Commissions.SilverPlacer = (_, _, _, _) => { paid = true; return false; };
                string ban = GreyOutbreak.BanLine(s);
                var food = LWDefOf.LW_Food;
                Check(GreyOutbreak.BanDays(s) == 50 && !TradePlanner.BuysAny(town.TraderKind, food, s)
                    && TradePlanner.SellsAny(town.TraderKind, food, s) == (canBuy && TradePlanner.SellsAny(town.TraderKind, food)),
                    "wrong market advice after reopening");
                s.stock[food.index] = 100000f;
                var purchase = PurchaseOrders.Quote(s, food, TechLevel.Industrial);
                Check(canBuy ? purchase.Ok : purchase.refusal == ban, "wrong food purchase quote after reopening");
                s.stock[food.index] = 0f;
                Check(!Sickness.Shut(s) && Commissions.SellingMap(f) == map && Commissions.CountOn(map, meals.def) >= offer.count,
                    "no visiting buyer or meals after reopening");
                Check(Commodities.Of(Commissions.PickGood(s)?.thing) != LWDefOf.LW_Food
                    && GoodsOffers.Quote(f, meals.def).refusal == ban && GoodsOffers.Quote(f, ThingDefOf.Pemmican).refusal == ban,
                    "merchant requested or quoted banned food");
                letters.Add(offer);
                Check(Commissions.SellNowOption(offer)?.disabledReason == ban && !Commissions.SellNow(offer)
                    && !Commissions.Accept(offer) && f.commissionDef == null && payer.treasury == 10000, "stale food offer accepted");
                // An order funded before the outbreak still has its original reserve.
                (f.commissionDef, f.commissionCount, f.commissionPrice, f.commissionId) = (meals.def, offer.count, offer.price, 42);
                payer.treasury -= offer.price;
                offer.delivery = true;
                offer.orderId = f.commissionId;
                Check(Commissions.SellCommand(pawn)?.disabledReason == ban && Commissions.WhyNotAtTown(f, town, fixture.Caravan) == ban
                    && !Commissions.SellOrder(f.id, f.commissionId) && !Commissions.Accept(offer) && !paid && f.commissionPrice == offer.price,
                    "banned delivery reached payment or lost its reserve");
                Commissions.Decline(offer);
                Check(f.commissionDef == null && payer.treasury == 10000 && s.fame == 0, "banned order cost silver or fame");
            }
            finally
            {
                letters.Remove(offer);
                World.figures.Remove(f);
                (payer.treasury, s.fame, s.stock, s.consumptionPerCapita, s.producedDaily, s.importsDaily,
                    LivingWorldMod.Stored.figures, Commissions.SilverPlacer) = old;
                if (!meals.Destroyed) meals.Destroy();
            }
        });
    }

    private static void Texts(CompSettlementLife s)
    {
        var town = s.Settlement;
        SeedMeals(s, 6);
        s.greyRevealed = 4;
        foreach (bool discovered in new[] { false, true })
        {
            var lines = new List<string> { GreyOutbreak.TabLine(s), GreyOutbreak.WarnLabel(town), GreyOutbreak.WarnText(town),
                "LW_Grey_Label".Translate(town.Label.Named("TOWN")).Resolve(),
                "LW_Grey_Need".Translate().Resolve(), "LW_Grey_Inspect".Translate().Resolve() };
            foreach (bool fall in new[] { false, true })
                foreach (int cost in new[] { 10, 15, 40 })
                {
                    string letter = GreyOutbreak.Letter(town, 6, 18, fall, cost == 40, cost == 10, cost, discovered, Tuning.T.greyShutDays);
                    Check(letter.ToLowerInvariant().Contains("metalhorror") == discovered && letter.Contains(cost.ToString())
                        && letter.Contains("LW_Grey_Knew".Translate().Resolve()) == (cost == 40)
                        && letter.Contains("still buy food") == (!fall && cost == 15)
                        && letter.Contains("60") == (!fall && cost != 10), "outbreak letter: " + letter);
                    lines.Add(letter);
                }
            Check(lines.All(t => !t.NullOrEmpty() && !t.Contains('{') && !t.Contains("LW_")
                && (discovered || !t.ToLowerInvariant().Contains("metalhorror"))), "spoiler or unresolved outbreak text");
        }
        Check(GreyOutbreak.TabLine(s).Contains("4"), "the tab counted a hidden cook");
        TaintedFood.Clear(s);
    }

    private static void LateEmergence(CompSettlementLife s)
    {
        using var messages = new CommissionChecks.MessageScope();
        var clock = SimClock.Save();
        var prior = (World.nextOutbreakCheck, World.checkedSignatures);
        var signs = Find.Anomaly.emergedBiosignatures;
        int sign = 1;
        while (signs.Contains(sign)) sign++;
        try
        {
            SeedMeals(s, 1);
            s.greySigns = new() { sign };
            GreyOutbreak.CheckDue(World);
            Check(!GreyOutbreak.Visible(s) && !s.greyNotified && messages.Seen.Count == 0, "hidden cook gave a warning");
            SimClock.Restore(new(false, GenDate.TicksPerDay - 1));
            signs.Add(sign);
            World.TickOutbreaks(SimClock.Now);
            string expected = "LW_Grey_Known".Translate(s.Settlement.Label.Named("TOWN")).Resolve();
            Check(World.nextOutbreakCheck == SimClock.Now + 1L && GreyOutbreak.Visible(s) && s.greyNotified
                && expected.StartsWith("Meals you sent") && messages.Seen.Count(m => m.text.StripTags() == expected.StripTags()) == 1,
                "no warning on emergence one tick before expiry");
            SimClock.Restore(new(false, GenDate.TicksPerDay));
            s.greyNotified = false;
            GreyOutbreak.NotifyKnown(s);
            Check(!s.greyNotified, "offered a warning at expiry");
        }
        finally
        {
            SimClock.Restore(clock);
            signs.Remove(sign);
            TaintedFood.Clear(s);
            (World.nextOutbreakCheck, World.checkedSignatures) = prior;
        }
    }

    private static void KnownMessage(CompSettlementLife s)
    {
        using var messages = new CommissionChecks.MessageScope();
        var clock = SimClock.Save();
        int signatures = World.checkedSignatures;
        try
        {
            SeedMeals(s, 1);
            s.greySince = SimClock.Now;
            string text = "LW_Grey_Known".Translate(s.Settlement.Label.Named("TOWN")).Resolve();
            GreyOutbreak.DailyStep(World);
            Check(!GreyOutbreak.Visible(s) && messages.Seen.Count == 0, "infected meals message before it was known");
            s.greyRevealed = 1;
            GreyOutbreak.DailyStep(World);
            Check(GreyOutbreak.Visible(s) && s.greyNotified && messages.Seen.Count(m => m.text.StripTags() == text.StripTags()) == 1,
                "known infected meals did not send one message");
            messages.Clear(); // Vanilla coalesces matching messages that are still live.
            SimClock.Restore(new(false, GenDate.TicksPerDay));
            GreyOutbreak.DailyStep(World);
            Check(GreyOutbreak.Visible(s) && s.greyNotified && messages.Seen.Count == 0,
                "known infected meals vanished or sent another message the next day");
        }
        finally
        {
            SimClock.Restore(clock);
            World.checkedSignatures = signatures;
            TaintedFood.Clear(s);
        }
    }

    private static void FallFromMeals()
    {
        var s = World.activeSettlements.First(x => Sickness.MayFall(x) && Diplomacy.Diplomatic(x.Settlement.Faction)
            && x.Settlement.Faction.CanChangeGoodwillFor(Faction.OfPlayer, -1));
        var home = s.Settlement;
        var tile = home.Tile;
        s.population = 80f;
        Faction owner = home.Faction;
        int goodwill = owner.PlayerGoodwill;
        SeedMeals(s, 12);
        s.greySince -= GenDate.TicksPerDay;
        GreyOutbreak.DailyStep(World);
        Check(Find.WorldObjects.DestroyedSettlementAt(tile) is DestroyedSettlement && goodwill - owner.PlayerGoodwill <= 15
            && World.chronicle.entries.Any(e => e.def == LWChronicleDefOf.LW_TownSilent && e.worldObjectId == home.ID),
            "an unknown sale at the mark did not leave a silent ruin at low cost");
        savedRuin = Find.WorldObjects.DestroyedSettlementAt(tile).ID;
        World.RebuildIndexes(seedMissing: false);
    }

    private static void SaveMeals()
    {
        if (!TaintedFood.On) return;
        SaveDead();
        var towns = World.activeSettlements.Where(t => t.Active && t.sickKind == SickKind.None && !Sickness.Outbreak(t)).Take(3).ToArray();
        var s = towns[0];
        SeedMeals(s, 3, true);
        s.greySigns = new() { 123, 123 };
        s.greyRevealed = 1;
        using (var messages = new CommissionChecks.MessageScope())
        {
            GreyOutbreak.NotifyKnown(s);
            Check(s.greyNotified && messages.Seen.Count == 1, "exposure was not announced before saving");
        }
        savedTown = s.Settlement.ID;
        savedSince = s.greySince;
        Sickness.Hold(towns[1], 9);
        Sickness.Begin(towns[1], 0.12f);
        towns[1].sickSaved = 2f;
        towns[1].sickAid = 1f;
        savedGate = towns[1].Settlement.ID;
        savedBan = towns[1].foodBanUntil = SimClock.Now + 60 * GenDate.TicksPerDay;
        towns[1].foodBanAllowsPurchases = true;
        World.greyTowns.Add(towns[1]);
        // The default false is omitted by Scribe, just as in an earlier 0.17 save.
        savedFullBan = towns[2].Settlement.ID;
        towns[2].foodBanUntil = savedBan;
        World.greyTowns.Add(towns[2]);
    }

    private static void ReloadMeals()
    {
        if (savedTown < 0) return;
        CompSettlementLife Town(int id) => Find.WorldObjects.Settlements.First(t => t.ID == id).GetComponent<CompSettlementLife>();
        var s = Town(savedTown);
        var gate = Town(savedGate);
        Check(s.grey == 3 && s.greySince == savedSince && s.greyKnown && s.greyRevealed == 1
            && s.greySigns?.SequenceEqual(new[] { 123, 123 }) == true, "lost exposure on reload");
        ReloadWarning(s);
        Check(Sickness.Outbreak(gate) && Sickness.Shut(gate) && gate.greyDead == 9 && gate.foodBanUntil == savedBan
            && Sickness.Sick(gate) && Near(gate.sickSaved, 2f) && Near(gate.sickAid, 1f), "lost closure or plague relief on reload");
        var full = Town(savedFullBan);
        Check(Sickness.CanTrade(gate, LWDefOf.LW_Food, TradeAction.PlayerBuys)
            && !Sickness.CanTrade(gate, LWDefOf.LW_Food, TradeAction.PlayerSells)
            && !Sickness.CanTrade(full, LWDefOf.LW_Food, TradeAction.PlayerBuys)
            && !Sickness.CanTrade(full, LWDefOf.LW_Food, TradeAction.PlayerSells), "food ban direction changed on reload");
        ReloadDead();
        reloaded = true;
    }

    private static void ReloadWarning(CompSettlementLife s)
    {
        using var messages = new CommissionChecks.MessageScope();
        var saved = (s.grey, s.greySince, s.greyKnown, s.greySigns, s.greyRevealed, s.greyNotified, s.foodBanUntil, s.foodBanAllowsPurchases);
        int index = World.greyTowns.IndexOf(s);
        try
        {
            Check(s.greyNotified && GreyOutbreak.Visible(s), "lost the notification flag on reload");
            GreyOutbreak.NotifyKnown(s);
            Check(messages.Seen.Count == 0, "repeated an outbreak warning after reload");
            TaintedFood.Clear(s);
            SeedMeals(s, 1);
            s.greyRevealed = 1;
            messages.Clear();
            GreyOutbreak.NotifyKnown(s);
            string expected = "LW_Grey_Known".Translate(s.Settlement.Label.Named("TOWN")).Resolve();
            Check(s.greyNotified && messages.Seen.Count(m => m.text.StripTags() == expected.StripTags()) == 1,
                "a fresh exposure in the same town could not warn again");
        }
        finally
        {
            TaintedFood.Clear(s);
            (s.grey, s.greySince, s.greyKnown, s.greySigns, s.greyRevealed, s.greyNotified, s.foodBanUntil, s.foodBanAllowsPurchases) = saved;
            if (index >= 0) World.greyTowns.Insert(index, s);
        }
    }

    private static IEnumerable<string> FinishMeals()
    {
        Check(reloaded, "missing Anomaly reload");
        if (reloaded && TaintedFood.On) FireSwarm();
        LivingWorldMod.PrepareForRemoval();
        Check(World.silentSwarms.Count == 0 && World.greyArrivals.Count == 0 && World.contexts.All(c => c.greyDue < 0),
            "pending swarm or host after removal");
        Check(!TaintedFood.On && World.greyTowns.Count == 0 && Find.WorldObjects.Settlements
            .All(t => t.GetComponent<CompSettlementLife>() is not { } s || s.grey == 0 && s.greySince == 0
                && s.greySigns == null && !s.greyKnown && !s.greyNotified && s.greyRevealed == 0 && s.foodBanUntil == 0 && !s.foodBanAllowsPurchases && s.greyUntil == 0 && s.greyDead == 0 && s.sickKind == SickKind.None),
            "outbreak state left after removal");
        return failures;
    }
}
