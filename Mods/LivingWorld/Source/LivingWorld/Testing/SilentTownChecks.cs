using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing;

internal static partial class SilentTownChecks
{
    private static readonly List<string> failures = new();
    private static LivingWorldComponent World => LivingWorldComponent.Instance;
    private static int savedTown = -1;
    private static int savedSince, medicineDeed;
    private static int savedParty = -1;
    private static int savedRuin = -1;
    private static bool reloaded;
    private static int savedContact, savedPatient, savedDue;
    private static string contagion; // set when the real mod is loaded: this plan plays our own rules, except in RealContagion

    internal static void Register()
    {
        if (AutoTest.Plan == "silent-ano")
        {
            AutoTest.OnBegin.Add(Meals);
            AutoTest.BeforeSave.Add(SaveMeals);
            AutoTest.AfterReload.Add(ReloadMeals);
            AutoTest.Checks.Add(FinishMeals);
            return;
        }
        AutoTest.OnBegin.Add(Run);
        AutoTest.BeforeSave.Add(BeforeSave);
        AutoTest.AfterReload.Add(AfterReload);
        AutoTest.Checks.Add(Finish);
    }

    private static void Check(bool ok, string why)
    {
        if (!ok) failures.Add("silent " + why);
    }

    private static bool Near(float a, float b) => Mathf.Abs(a - b) < 0.002f;

    private static void Run()
    {
        contagion = PlagueTravel.ContagionPrefix;
        PlagueTravel.ContagionPrefix = null;
        PlagueTravel.UsesContactTracing = false;
        World.RebuildIndexes(seedMissing: true);
        CompSettlementLife town = AgencyChecks.TradeMemoryFixture.FindTown(t => t.TraderKind.WillTrade(ThingDefOf.MedicineIndustrial)
            && t.TraderKind.WillTrade(ThingDefOf.Steel) && t.TraderKind.WillTrade(ThingDefOf.MealSurvivalPack));
        if (town == null) { failures.Add("silent needs a friendly market"); return; }
        var was = (town.population, town.prosperity, town.garrison, town.hunger, town.famineDays, town.stock);
        try
        {
            town.stock = (float[])town.stock.Clone();
            var medicine = new ThingDef { defName = "TestRemedy", category = ThingCategory.Item,
                statBases = ThingDefOf.MedicineIndustrial.statBases, thingCategories = new() { new ThingCategoryDef() } };
            var meal = new ThingDef { defName = "TestMeal", category = ThingCategory.Item, ingestible = ThingDefOf.MealSurvivalPack.ingestible };
            var raw = new ThingDef { defName = "TestRaw", category = ThingCategory.Item, ingestible = ThingDefOf.RawPotatoes.ingestible };
            Check(Commodities.Of(medicine) == LWDefOf.LW_Medicine && Commodities.Of(meal) == LWDefOf.LW_Food
                && Commodities.Of(raw) == null, "relief outside the usual categories");
            Check(GreyOutbreak.Threshold(80) == 12 && GreyOutbreak.Threshold(150) == 12
                && GreyOutbreak.Threshold(151) == 13 && GreyOutbreak.Threshold(300) == 24 && GreyOutbreak.Threshold(600) == 48
                && GreyOutbreak.Carriers(12, true) == 6 && GreyOutbreak.Carriers(11, true) == 6, "outbreak marks or rounding");
            Check(!GreyOutbreak.Visible(town) && !GreyOutbreak.Banned(town) && town.grey == 0
                && (ModsConfig.AnomalyActive || !TaintedFood.On), "exposure without a sale or DLC");
            Trade.Deliver(World, World.activeSettlements.First(x => x != town).Settlement, town, LWDefOf.LW_Food.index, 1f, out _);
            Check(town.grey == 0, "merchant delivery carried an infection");
            var local = World.activeSettlements.First(s => Sickness.Nearby(s.Settlement));
            float baseline = Tuning.T.plagueChance * (0.5f + local.Tier.order * 0.5f);
            Check(Mathf.Approximately(Shocks.PlagueChance(local, 1f, 0.5f, 0f), 2f * baseline), "local plague chance");
            using (SimClock.History(-GenDate.TicksPerDay))
                Check(!TaintedFood.On && Mathf.Approximately(Shocks.PlagueChance(local, 1f, 0.5f, 0f), baseline), "sickness in history");
            Course(town);
            Deadline(town);
            Gates(town);
            Travel(town);
            Sickness.Clear(town);
            Hospital(local);
            Guards();
        }
        finally
        {
            Sickness.Clear(town);
            (town.population, town.prosperity, town.garrison, town.hunger, town.famineDays, town.stock) = was;
            LivingWorldMod.Stored.silentTowns = true;
        }
    }

    private static void Start(CompSettlementLife s, float share = 0.12f)
    {
        Sickness.Clear(s);
        s.population = 300f;
        s.hunger = 0f;
        s.famineDays = 0;
        s.stock[LWDefOf.LW_Medicine.index] = 200f;
        Shocks.Plague(World, s, share, 0f);
    }

    private static void Course(CompSettlementLife s)
    {
        foreach (bool history in new[] { false, true })
        {
            LivingWorldMod.Stored.silentTowns = history;
            using var scope = history ? SimClock.History(-GenDate.TicksPerDay) : null;
            Start(s);
            Check(s.sickKind == SickKind.None && Near(s.population, 264f) && World.chronicle.entries.Last().def == LWChronicleDefOf.LW_Plague,
                $"legacy plague changed, history {history}");
            int least = Mathf.RoundToInt(Tuning.T.minPopulation);
            foreach (var (people, dead) in new[] { (least, 0), (least + 1, 1), (40, 8) })
            {
                s.population = people;
                Shocks.Plague(World, s, 0.2f, 0f);
                Check(Near(s.population, people - dead) && World.chronicle.entries.Last().text == Shocks.PlagueText(s.Settlement, dead, 0f),
                    $"legacy toll of {people} people, history {history}: {World.chronicle.entries.Last().text}");
            }
        }
        Start(s);
        Check(Sickness.TabLine(s) != null && Near(s.sickToll, 36f), "missing initial toll");
        for (int day = 1; day <= 18; day++)
        {
            Sickness.Step(s, day);
            Check(Near(s.population, 300f - 2f * day) && Sickness.Sick(s) == (day < 18), $"fed town day {day}");
        }
        Check(Near(s.Stock(LWDefOf.LW_Medicine), 200f - 36f * 40f / LWDefOf.LW_Medicine.silverPerUnit), "town medicine not used");
        Start(s);
        s.hunger = 0.21f;
        Sickness.Step(s, 1);
        Check(Near(s.sickDead, 4f), "hunger did not double losses");
        s.hunger = 0f;
        s.famineDays = 1;
        s.stock[LWDefOf.LW_Medicine.index] = 0f;
        Sickness.Step(s, 2);
        Check(Near(s.sickDead, 12f), "famine without medicine");
        s.famineDays = 0;
        Sickness.Step(s, 3);
        Check(Near(s.sickDead, 16f), "shortage after famine");
        Start(s);
        Sickness.Aid(s, 160f);
        Sickness.Step(s, 1);
        Sickness.ChangedOwner(s);
        Sickness.Aid(s, 40f);
        Sickness.Step(s, 2);
        Check(Near(s.sickSaved, 0f) && Near(s.sickAid, 1f) && Near(s.sickDead, 0f), "inherited aid earned thanks");
        Sickness.Step(s, 3);
        Check(Near(s.sickSaved, 1f), "new owner's aid lost");
    }

    // A plague brought in by travellers starts between two daily steps, and the letter gives the day the gates open.
    private static void Deadline(CompSettlementLife s)
    {
        int daily = World.lastDailyTick;
        try
        {
            World.lastDailyTick = Find.TickManager.TicksGame; // no daily step here
            Start(s, 0.08f);
            for (int day = 1; day < Tuning.T.sickDays; day++) Sickness.Step(s, day);
            s.sickSince -= Tuning.T.sickDays * GenDate.TicksPerDay;
            World.WorldComponentTick();
            Check(Sickness.Shut(s), "gates open before the day in the letter was over");
            s.sickSince--;
            World.WorldComponentTick();
            Check(!Sickness.Sick(s) && !Sickness.Shut(s) && Near(s.population, 276f), $"gates still shut after the day in the letter, {s.population} people");
            World.WorldComponentTick();
            Check(Near(s.population, 276f), "losses after the plague ended");
        }
        finally { World.lastDailyTick = daily; }
    }

    private static void NetMedicine(CompSettlementLife s)
    {
        CommodityDef med = LWDefOf.LW_Medicine;
        var saved = (World.aidRequests, LivingWorldMod.Stored.marketPrices, s.stock[med.index], s.recentTrade, s.sickAid);
        try
        {
            LivingWorldMod.Stored.marketPrices = true;
            var plea = new AidRequest { settlementId = s.Settlement.ID, issuerFactionId = s.Settlement.Faction.loadID,
                commodity = med, wanted = 350f, deadlineTicks = Find.TickManager.TicksGame + GenDate.TicksPerDay };
            World.aidRequests = new() { plea };
            MarketTrade.ApplyDeal(s, new() { (med, 300f, 0f), (med, 0f, 306f) });
            Check(!plea.done && Near(plea.delivered, -6f), "medicine exchange credited gross sales");
            float stock = s.Stock(med);
            float reserved = Sickness.Aid(s, 40f);
            MarketTrade.ApplyDeal(s, new() { (med, 0f, 40f), (med, 80f, 0f) }, reserved);
            Check(Near(reserved, 40f) && Near(s.Stock(med), stock) && Near(plea.delivered, 34f) && !plea.done,
                "plague treatment must count once after the earlier withdrawal");
        }
        finally
        {
            (World.aidRequests, LivingWorldMod.Stored.marketPrices, s.stock[med.index], s.recentTrade, s.sickAid) = saved;
        }
    }

    private static void Gates(CompSettlementLife s)
    {
        Start(s);
        Settlement town = s.Settlement;
        s.sickSince -= 3 * GenDate.TicksPerDay - 1;
        Check(!Sickness.Shut(s), "early closure");
        s.sickSince--;
        string notice = Sickness.ShutText(s).Resolve();
        Check(notice.Contains(CountLabel.Days(Tuning.T.sickDays - 3)) && notice.Contains("can save a life"), "closure letter: " + notice);
        FactionRelation relation = town.Faction.RelationWith(Faction.OfPlayer);
        FactionRelationKind stood = relation.kind;
        try
        {
            relation.kind = FactionRelationKind.Hostile;
            notice = Sickness.ShutText(s).Resolve();
            Check(notice.Contains(CountLabel.Days(Tuning.T.sickDays - 3)) && !notice.Contains("You can still trade") && !notice.Contains("can save a life"), "closure letter of an enemy town: " + notice);
        }
        finally { relation.kind = stood; }
        Check(Sickness.Shut(s) && !Trade.FindDeal(World, s, out _, out _, out _)
            && Bridge.PickSource(town.Faction, town.Tile, false, float.MaxValue, t => t == s) == null, "party left shut gates");
        CompSettlementLife other = World.activeSettlements.First(t => t != s && !town.Faction.HostileTo(t.Settlement.Faction));
        CommodityDef steel = Commodities.Of(ThingDefOf.Steel);
        int now = Find.TickManager.TicksGame;
        var request = new AidRequest { settlementId = town.ID, issuerFactionId = town.Faction.loadID, commodity = steel, deadlineTicks = now - 1 };
        World.aidRequests.Add(request);
        s.sickSince -= GenDate.TicksPerDay;
        try
        {
            AidRequests.DailyCheck(World);
            Check(!request.done && !request.Expired && !Sickness.CanTrade(s, steel, TradeAction.PlayerSells) && Sickness.CanTrade(s, LWDefOf.LW_Food, TradeAction.PlayerSells),
                "blocked plea expired or gate accepted steel");
            AidRequests.Resume(s, Sickness.ShutSince(s));
            Check(request.deadlineTicks == now - 1 + GenDate.TicksPerDay, "lost time on a blocked plea");
        }
        finally { World.aidRequests.Remove(request); s.sickSince += GenDate.TicksPerDay; }
        var due = new TributaryRecord { state = TributaryState.Held, goodsRequest = TributaryRecord.KeepGoods, accrualDays = 10f, accruedSilver = 9f };
        Tributaries.Pay(World, due, town, s, town.Faction);
        Check(due.goodsRequest == TributaryRecord.KeepGoods && due.accrualDays == 10f && due.accruedSilver == 9f, "tribute sent while shut");
        Check(NpcVisits.Launch(s, other) == null && NpcVisits.Launch(other, s) == null, "visit through closed gates");
        WorldParty merchants = WorldParty.Launch(LWPartyDefOf.LW_Merchants, other.Settlement.Faction, other.Settlement, town);
        try
        {
            CommodityDef food = LWDefOf.LW_Food;
            float stored = s.Stock(food);
            merchants.Tile = town.Tile;
            merchants.cargo[food.index] = 4f;
            merchants.kind.Worker.ArrivedAtDestination(merchants);
            Check(merchants.phase == PartyPhase.Returning && Near(s.Stock(food), stored) && Near(merchants.cargo[food.index], 4f),
                "a caravan unloaded after the gates shut");
        }
        finally { if (!merchants.Destroyed) merchants.Disband(); }
        Settlement far = World.activeSettlements.Select(t => t.Settlement).First(t => !Sickness.Concerns(t));
        Check(!Sickness.Warn(far), "letter for a distant town");
        var root = new PawnRoot { settlementId = far.ID, pawn = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.First() };
        World.roots.Add(root);
        try { Check(Sickness.Concerns(far), "distant home town ignored"); }
        finally { World.roots.Remove(root); }
        int letters = Find.LetterStack.LettersListForReading.Count;
        long opening = SimClock.Now + 2L * GenDate.TicksPerDay;
        var fair = World.chronicle.RecordIfAvailable(LWChronicleDefOf.LW_FairPlanned, "fair", town.Faction, wo: town, silent: true, fairOpeningTick: opening);
        Check(Sickness.ShutAt(s, opening) && !fair.ExpiredPreview, "fair forecast during closure");
        for (int day = 1; day <= 3; day++) Sickness.Step(s, day);
        Check(fair.ExpiredPreview, "cancelled fair still waiting for the digest");
        Check(Find.LetterStack.LettersListForReading.Count == letters + (Sickness.Warn(town) ? 1 : 0), "gate notice");
        NetMedicine(s);
        ThingDef medicine = ThingDefOf.MedicineIndustrial;
        foreach (bool gift in new[] { false, true })
        {
            using var fixture = new AgencyChecks.TradeMemoryFixture(s);
            LivingWorldMod.Stored.marketPrices = !gift;
            foreach (ThingDef def in new[] { medicine, ThingDefOf.MealSurvivalPack, ThingDefOf.Steel }) fixture.Add(fixture.Inventory, def, 5);
            fixture.Add(fixture.Stock, ThingDefOf.Silver, 10000);
            fixture.Add(fixture.Stock, ThingDefOf.MealSurvivalPack, 3);
            int shelf = fixture.Stock.TotalStackCountOfDef(ThingDefOf.MealSurvivalPack);
            var saved = (s.hooked, LivingWorldMod.Stored.drugEpidemics);
            LivingWorldMod.Stored.drugEpidemics = true;
            s.hooked = 5f;
            TradeSession.SetupWith(town, fixture.Carrier, gift);
            try
            {
                Tradeable Row(ThingDef def) => TradeSession.deal.AllTradeables.First(t => t.ThingDef == def);
                TradeListOrigin.Prefix(out var prior);
                try
                {
                    Check(!Row(ThingDefOf.Steel).TraderWillTrade && Row(medicine).TraderWillTrade && Row(ThingDefOf.MealSurvivalPack).TraderWillTrade,
                        $"gate rows, gift {gift}");
                    MarketTrade.TestOrigins.Add(town, null);
                    try
                    {
                        Check(!Row(ThingDefOf.Steel).TraderWillTrade && MarketTrade.CurrentOrigin() == null, "row and execution lookup scopes");
                    }
                    finally { MarketTrade.TestOrigins.Remove(town); }
                }
                finally { TradeListOrigin.Finalizer(prior); }
                Check(TradeListOrigin.ForRow() == s, "trade origin after the draw");
                float before = s.sickAid;
                float food = s.Stock(LWDefOf.LW_Food);
                Row(ThingDefOf.MealSurvivalPack).ForceToDestination(1);
                Row(medicine).ForceToDestination(2);
                float value = DrugTrade.Medicine(TradeSession.deal.AllTradeables);
                float toll = s.sickToll;
                CommodityDef med = LWDefOf.LW_Medicine;
                if (!gift)
                {
                    var scarce = s.Trial();
                    scarce.productionPerCapita = null;
                    scarce.consumptionPerCapita = new float[Commodities.Count];
                    scarce.consumptionPerCapita[med.index] = 1f;
                    scarce.stock[med.index] = 1f;
                    float paid = MarketTrade.PlayerFactorAt(scarce, med, true);
                    scarce.stock[med.index] = 0f;
                    Check(scarce.PriceFactorAt(med, 1f) > 1f && Near(MarketTrade.BuyFactorBefore(scarce, med, 1f), paid),
                        "reconstructed medicine price exceeded the sickness cap");
                }
                float previous = s.Stock(med);
                s.stock[med.index] = 0f;
                if (!gift)
                {
                    float priorFame = s.fame;
                    s.fame = 0.1f;
                    string tip = Row(medicine).GetPriceTooltip(TradeAction.PlayerSells);
                    Check(tip.Contains("at market") && tip.Contains(Fame.PriceLine(s, false))
                        && !tip.Contains("LW_Market_Plentiful".Translate(med.label).Resolve()), $"plague medicine at zero stock: {tip}");
                    s.fame = priorFame;
                }
                s.sickToll = (before + value / 40f) / 2f;
                TradeSession.deal.UpdateCurrencyCount();
                Patch_TradeDeal_TryExecute.Prefix(TradeSession.deal, out var skipped);
                Patch_TradeDeal_TryExecute.Finalizer(!gift, skipped, true, true, null);
                Check(Near(s.sickAid, before) && Near(s.Stock(LWDefOf.LW_Food), food) && Near(s.Stock(med), 0f) && Near(s.hooked, 5f),
                    $"a skipped delivery gave relief, gift {gift}");
                Check(value > 0 && Sickness.Tooltip(s, medicine)?.Contains("at market") == true && TradeSession.deal.TryExecute(out _) && Near(s.sickAid - before, value / 40f),
                    $"medicine through gate, gift {gift}");
                Check(Near(s.Stock(med), 0f), "reserved medicine on the market");
                s.sickToll = toll;
                s.stock[med.index] = previous;
                Check(Near(s.hooked, 5f) && Near(ArmsTrade.CountedValue(new() { (LWDefOf.LW_Medicine, value, 0f) }, value), 0f),
                    "plague medicine counted twice");
                Check(s.Stock(LWDefOf.LW_Food) > food && fixture.Stock.TotalStackCountOfDef(ThingDefOf.MealSurvivalPack) == shelf, $"food through gate, gift {gift}");
            }
            finally { TradeSession.Close(); (s.hooked, LivingWorldMod.Stored.drugEpidemics) = saved; }
        }
        float stock = s.Stock(LWDefOf.LW_Medicine);
        s.stock[LWDefOf.LW_Medicine.index] = 0f;
        float volume = s.recentTrade;
        MarketTrade.ApplyDeal(s, new() { (LWDefOf.LW_Medicine, 0f, 40f), (LWDefOf.LW_Medicine, 80f, 0f) }, 40f);
        Check(Near(s.Stock(LWDefOf.LW_Medicine), 0f), "a purchase before a sale recreated reserved medicine");
        CommodityDef meals = LWDefOf.LW_Food;
        float onHand = s.Stock(meals);
        foreach (bool reliefOnly in new[] { false, true })
        {
            s.stock[meals.index] = s.recentTrade = 0f;
            MarketTrade.ApplyDeal(s, new() { (meals, 0f, meals.silverPerUnit), (meals, meals.silverPerUnit, 0f) }, reliefOnly: reliefOnly);
            Check(Near(s.Stock(meals), 0f) && Near(s.recentTrade, reliefOnly ? 0f : 2f), $"food grades and gross volume, relief only {reliefOnly}");
        }
        s.stock[meals.index] = onHand;
        s.recentTrade = volume;
        Check(MarketTrade.PlayerFactorAt(s, LWDefOf.LW_Medicine, false) <= MarketTrade.Modifiers(s).sell, "medicine premium");
        s.stock[LWDefOf.LW_Medicine.index] = stock;
        Sickness.Aid(s, (12f - s.sickAid) * 40f);
        Faction owner = town.Faction;
        int expected = Mathf.Min(100, owner.BaseGoodwillWith(Faction.OfPlayer) + owner.CalculateAdjustedGoodwillChange(Faction.OfPlayer, 12));
        int goodwill = owner.PlayerGoodwill;
        for (int day = 4; day <= 18; day++) Sickness.Step(s, day);
        int gained = owner.PlayerGoodwill - goodwill;
        string named = "LW_Sick_OverGoodwill".Translate(owner.Name.Named("FACTION"), gained.Named("GOODWILL")).Resolve();
        Check(gained <= 0 || Find.Archive.ArchivablesListForReading.OfType<Message>().Any(m => m.text.Contains(named)), "the thanks do not name the goodwill");
        Check(Near(s.population, 276f) && !Sickness.Shut(s), "forty silver per life or reopening");
        ChronicleEntry deed = World.chronicle.entries.Last();
        Sickness.Step(s, 19);
        medicineDeed = deed.id;
        Check(owner.BaseGoodwillWith(Faction.OfPlayer) == expected, "goodwill for saving a third");
        Check(deed.def == LWChronicleDefOf.LW_SicknessOver && deed.factionA == Faction.OfPlayer.loadID
            && deed.factionB == town.Faction.loadID && World.chronicle.entries.Last() == deed, "credit for medicine once");
    }

    private static void Travel(CompSettlementLife s)
    {
        Map map = Neighbourhood.Home;
        Settlement town = s.Settlement;
        Start(s, 0.16f);
        Check(VisitorStories.StoryOf(World, town) == HomeStory.Sick, "missing home story");
        var peaceful = World.activeSettlements.First(t => t.Active && t.Settlement.Faction != town.Faction
            && !town.Faction.HostileTo(t.Settlement.Faction));
        var band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, town.Faction, town, peaceful.Settlement);
        try
        {
            float strength = peaceful.garrison;
            band.Tile = peaceful.Settlement.Tile;
            Check(PlagueTravel.Marked(band) && !band.kind.Worker.ArrivedAtDestination(band)
                && !Sickness.Sick(peaceful) && Near(peaceful.garrison, strength), "called-off attack spread plague");
        }
        finally { if (!band.Destroyed) band.Disband(); }
        WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Visitors, town.Faction, town, map.Parent);
        CompSettlementLife next = World.activeSettlements.First(t => t != s);
        var was = (next.prosperity, next.garrison);
        try
        {
            s.sickSince -= 3 * GenDate.TicksPerDay;
            Check(p.sickFrom == town.ID, "mark lost when the gates shut");
            PlagueTravel.Reach(p, next);
            Check(Near(next.sickToll, next.population * 0.08f) && !PlagueTravel.Marked(p), "second town did not take half");
            PlagueTravel.Depart(p, next);
            PlagueTravel.Depart(p, s);
            Check(!PlagueTravel.Marked(p), "a second hop or a departure after closure");
            Start(s, 0.05f);
            PlagueTravel.Depart(p, s);
            Check(!PlagueTravel.Marked(p), "small course marked a visitor");
            Start(s);
            p.Tile = map.Tile;
            p.deferredDef = IncidentDefOf.VisitorGroup;
            p.deferredParms = new IncidentParms { target = map, faction = town.Faction };
            var disabled = new ScenPart_DisableIncident();
            HarmonyLib.AccessTools.Field(typeof(ScenPart_IncidentBase), "incident").SetValue(disabled, DefDatabase<IncidentDef>.GetNamed("Disease_Plague"));
            var parts = HarmonyLib.Traverse.Create(Find.Scenario).Field("parts").GetValue<List<ScenPart>>();
            parts.Add(disabled);
            try
            {
                PlagueTravel.Depart(p, s);
                Check(PlagueTravel.Screen(p, map, prompt: false) == ArrivalGate.Enter && !PlagueTravel.Marked(p), "disabled plague blocked entry");
                Check(PlagueTravel.Infect(map.mapPawns.FreeColonistsSpawned, 5).Count == 0, "scenario allowed visitor plague");
            }
            finally { parts.Remove(disabled); }
            foreach (bool admit in new[] { false, true })
            {
                p.holdState = ArrivalHold.None;
                PlagueTravel.Depart(p, s);
                Check(PlagueTravel.Screen(p, map, prompt: false) == ArrivalGate.Wait && PlagueTravel.Door(p).Contains(town.Label), "door");
                Check(PlagueTravel.Door(p, prompt: true).Contains("room of their own"), "missing advice at the door");
                Check(PlagueTravel.Door(p, prompt: true).Contains("Closing this window") && !PlagueTravel.Door(p).Contains("Closing this window"), "closing warning outside the question");
                PlagueTravel.Decide(p, admit);
                Check(ArrivalHolds.Gate(p) == (admit ? ArrivalGate.Enter : ArrivalGate.SentHome)
                    && PlagueTravel.Marked(p) == admit, $"door decision {admit}");
            }
            DelayedVisit(s, map, p);
        }
        finally
        {
            p.deferredParms = null;
            p.Disband();
            Sickness.Clear(next);
            (next.prosperity, next.garrison) = was;
        }
    }

    // Hospitality can create its lord in a later callback, after the bridge scope ended.
    private static void DelayedVisit(CompSettlementLife s, Map map, WorldParty party)
    {
        Faction f = s.Settlement.Faction;
        var visitors = new List<Pawn>();
        var locals = map.mapPawns.FreeColonistsSpawned.ToList();
        var extra = new List<Pawn>();
        var plague = HediffDefOf.Plague;
        bool Ill(Pawn p) => p.health.hediffSet.HasHediff(plague);
        Lord lord = null;
        var question = new IncidentParms { faction = f, target = map };
        try
        {
            for (int i = 0; i < 3; i++)
            {
                Pawn pawn = TestPeople.New(f.def.basicMemberKind ?? f.RandomPawnKind(), f);
                visitors.Add(pawn);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
            }
            int now = SimClock.Now;
            Bridge.PendingVisitOrigin.Add(question, new(map, new IncidentContext { kind = ContextKind.Visit,
                factionId = f.loadID, originId = s.Settlement.ID, originName = s.Settlement.Label, sickDue = 0 }));
            Bridge.SpawnGuests(new IncidentParms { faction = f, target = map }, map, () =>
            {
                Check(Bridge.Scope?.sickDue != 0, "another visit inherited the mark");
                return true;
            });
            Bridge.SpawnGuests(question, map, () =>
            {
                lord = LordMaker.MakeNewLord(f, new LordJob_VisitColony(f, map.Center), map, visitors);
                return true;
            });
            IncidentContext ctx = Bridge.ContextOf(lord);
            Check(ctx?.sickDue == 0 && !Bridge.PendingVisitOrigin.TryGetValue(question, out _), "delayed visitor lost the mark");
            Check(ctx != null && s.lw_thankedDeed == medicineDeed && ctx.lw_thanksStory == (byte)HomeStory.ColonyHelped
                && !VisitorStories.Thank(World, ctx), "visitors did not give thanks exactly once");
            ContagionVisit(ctx, lord, now, party);
            if (contagion != null)
            {
                RealContagion(ctx, lord, now);
                return; // it replaces the game's way of giving a disease, which the rest relies on
            }
            ContactTracingVisit(ctx, lord, now, party);
            PlagueTravel.Tick(World, now);
            Check(lord.ownedPawns.Count(Ill) == 1 && ctx?.sickDue == now + 12 * GenDate.TicksPerHour, "one visitor in three");
            Pawn immune = locals.First();
            immune.health.immunity.TryAddImmunityRecord(plague, plague);
            immune.health.immunity.GetImmunityRecord(plague).immunity = 1f;
            Check(PlagueTravel.Infect(new[] { immune }, 5).Count == 0, "an immune colonist caught plague");
            Pawn patient = lord.ownedPawns.Single(Ill);
            Pawn carer = locals[1];
            int hour = GenDate.TicksPerHour;
            var feed = new JobDriver_FoodFeedPatient { pawn = carer, job = new Job { targetB = patient } };
            using (SimClock.History(-GenDate.TicksPerDay))
            {
                PlagueContact.Talk(patient, carer, true);
                PlagueTravel.Tick(World, now + 12 * hour);
                Check(ctx.sickDue == now + 12 * hour && ctx.sickContacts.Count == 0, "contact in history");
            }
            feed.Cleanup(JobCondition.Incompletable);
            PlagueContact.Talk(patient, carer, false);
            PlagueContact.Talk(carer, lord.ownedPawns.First(p => !Ill(p)), true);
            PlagueContact.Arrest(patient, carer, false);
            Check(ctx.sickContacts.Count == 0, "failed acts or a healthy visitor counted");

            // A separate stay without a single contact must pass both checks quietly.
            var isolated = new IncidentContext { sickDue = now + 12 * hour, sickMap = map.uniqueID,
                sickVisitors = new() { patient.thingIDNumber }, sickContacts = new() };
            World.exposedGroups.Add(isolated);
            World.exposedGroups.Remove(ctx);
            PlagueTravel.Tick(World, now + 12 * hour);
            Check(!locals.Any(Ill) && isolated.sickDue == now + 24 * hour, "spread without contact");
            PlagueTravel.Tick(World, now + 24 * hour);
            Check(!locals.Any(Ill) && isolated.sickDue == -1, "isolation failed after a day");
            PlagueTravel.Register(World, ctx);

            // Nine susceptible colonists give two places across the two checks.
            while (locals.Count < 10)
            {
                Pawn pawn = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                extra.Add(pawn);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                locals.Add(pawn);
            }
            PlagueContact.Talk(patient, immune, true);
            Check(ctx.sickContacts.Remove(immune.thingIDNumber), "visitor spoke first");
            PlagueContact.Talk(immune, patient, true);
            feed.Cleanup(JobCondition.Succeeded);
            Check(ctx.sickContacts.SetEquals(new[] { immune.thingIDNumber, carer.thingIDNumber }), "talk or feeding lost");
            PlagueTravel.Tick(World, now + 12 * hour - 1);
            Check(!locals.Any(Ill), "early spread");
            PlagueTravel.Tick(World, now + 12 * hour);
            Check(Ill(carer) && locals.Count(Ill) == 1 && ctx.sickRemaining == 1 && ctx.sickContacts.Count == 0,
                "missed the carer, infected a bystander or carried an old contact forward");
            lord.RemovePawn(patient);
            PlagueContact.Talk(carer, locals[2], true);
            Check(ctx.sickContacts.Count == 0, "colonist spread plague");
            SharedRoom(ctx, patient, locals[2], map, now);
            PlagueContact.Carry(locals[3].carryTracker, patient, true);
            Check(ctx.sickContacts.Remove(locals[3].thingIDNumber), "carried patient");
            PlagueContact.CarryCount(locals[3].carryTracker, patient, 1);
            Check(ctx.sickContacts.Remove(locals[3].thingIDNumber), "counted carry");
            PlagueContact.Arrest(patient, locals[3], true);
            Check(ctx.sickContacts.Count == 2, "arrest after the first check");
            PlagueTravel.Tick(World, now + 24 * hour);
            Check(!Ill(immune) && locals.Count(Ill) == 2 && (Ill(locals[2]) || Ill(locals[3]))
                && ctx.sickDue == -1 && !World.exposedGroups.Contains(ctx), "late contact or shared limit");
        }
        finally
        {
            Bridge.PendingVisitOrigin.Remove(question);
            if (lord != null) World.contexts.RemoveAll(c => c.lordId == lord.loadID);
            if (lord != null) World.exposedGroups.RemoveAll(c => c.lordId == lord.loadID);
            foreach (Pawn pawn in visitors)
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.Vanished);
                if (!pawn.Destroyed) pawn.Destroy();
            }
            if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            foreach (Pawn pawn in locals)
                if (pawn.health.hediffSet.GetFirstHediffOfDef(plague) is { } illness) pawn.health.RemoveHediff(illness);
            foreach (Pawn pawn in extra) pawn.Destroy();
        }
    }

    // Resolve these by name just like the optional mod. Keep the fake out of its namespace.
    private sealed class ResolvedTransmissionProfile
    {
        public HediffDef ResolveHediffForPawn(Pawn pawn) => HediffDefOf.Plague;
    }

    private static class DiseaseProfileCache
    {
        public static bool TryGetResolvedProfile(HediffDef def, out ResolvedTransmissionProfile profile)
        {
            profile = new();
            return def == HediffDefOf.Plague;
        }
    }

    private static class ContagionDiseaseUtility
    {
        public static bool HasDiseaseOrIncubation(Pawn pawn, HediffDef def) =>
            def == HediffDefOf.Plague && pawn == carrier;
    }

    private static Pawn allowed, carrier;
    private static int seeds;

    private static class ContagionSeedingExecutionUtility
    {
        public static bool IsEligiblePawn(Pawn pawn, ResolvedTransmissionProfile profile, Map map, out HediffDef blocked)
        {
            blocked = null;
            return pawn == allowed && pawn.Map == map;
        }

        public static bool TrySeedArrivalCarrier(Pawn pawn, ResolvedTransmissionProfile profile, float chance, out bool visible)
        {
            visible = false;
            seeds++;
            carrier = pawn;
            return true;
        }
    }

    // The Workshop mod itself, not the stand-ins above: a renamed method there fails here.
    private static void RealContagion(IncidentContext ctx, Lord lord, int now)
    {
        try
        {
            PlagueTravel.ContagionPrefix = contagion;
            System.Reflection.MethodInfo carries = HarmonyLib.AccessTools.TypeByName(contagion + "ContagionDiseaseUtility")?.GetMethod("HasDiseaseOrIncubation");
            int Carriers() => lord.ownedPawns.Count(p => carries?.Invoke(null, new object[] { p, HediffDefOf.Plague }) is true);
            Check(carries != null && Carriers() == 0, "Contagion is not the version we know, or the group came sick");
            PlagueTravel.Tick(World, now);
            Check(Carriers() == 1 && ctx.sickDue == -1 && !World.exposedGroups.Contains(ctx), $"Contagion got {Carriers()} carriers from a sick town (want 1)");
            Log.Message($"[LivingWorld:test] Contagion carriers: {Carriers()} of {lord.ownedPawns.Count}");
        }
        finally { PlagueTravel.ContagionPrefix = null; }
    }

    private static void ContagionVisit(IncidentContext ctx, Lord lord, int now, WorldParty party)
    {
        string prefix = PlagueTravel.ContagionPrefix;
        Rand.PushState(76124);
        try
        {
            PlagueTravel.ContagionPrefix = typeof(SilentTownChecks).FullName + "+";
            string door = PlagueTravel.Door(party, prompt: true);
            Check(door.Contains(party.originName) && door.Contains("before they look sick") && door.Contains("Closing this window"),
                "Contagion advice at the door");
            allowed = lord.ownedPawns.Last();
            seeds = 0;
            using (SimClock.History(-GenDate.TicksPerDay)) PlagueTravel.Tick(World, now);
            Check(seeds == 0 && ctx.sickDue == 0, "Contagion seeded in history");
            PlagueTravel.Tick(World, now);
            Check(seeds == 1 && carrier == allowed && ctx.sickDue == -1 && !World.exposedGroups.Contains(ctx),
                "Contagion did not take over the visit");

            // Their incident postfix may already have left a hidden carrier in the group.
            allowed = lord.ownedPawns.First();
            ctx.sickDue = 0;
            PlagueTravel.Register(World, ctx);
            PlagueTravel.Tick(World, now);
            Check(seeds == 1 && ctx.sickDue == -1, "Contagion group seeded twice");

            carrier = allowed = null;
            ctx.sickDue = 0;
            PlagueTravel.Register(World, ctx);
            PlagueTravel.Tick(World, now);
            Check(seeds == 1 && ctx.sickDue == -1, "Contagion refusal ignored");

            // Enabling Contagion on a save also retires a detached exposure before either check.
            var old = new IncidentContext { sickDue = now + 12 * GenDate.TicksPerHour, sickMap = lord.Map.uniqueID,
                sickVisitors = new(), sickContacts = new() };
            World.exposedGroups.Add(old);
            PlagueTravel.Tick(World, now + 1);
            Check(old.sickDue == -1 && old.sickContacts == null && !World.exposedGroups.Contains(old),
                "saved exposure survived Contagion");
            PlagueTravel.Tick(World, now + 12 * GenDate.TicksPerHour);
            PlagueTravel.Tick(World, now + GenDate.TicksPerDay);
            Check(seeds == 1, "Contagion retried at a contact check");
        }
        finally
        {
            Rand.PopState();
            PlagueTravel.ContagionPrefix = prefix;
            carrier = allowed = null;
            ctx.sickDue = 0;
            PlagueTravel.Register(World, ctx);
        }
    }

    private static void ContactTracingVisit(IncidentContext ctx, Lord lord, int now, WorldParty party)
    {
        bool Ill(Pawn p) => p.health.hediffSet.HasHediff(HediffDefOf.Plague);
        Rand.PushState(76124);
        try
        {
            PlagueTravel.UsesContactTracing = true;
            string door = PlagueTravel.Door(party, prompt: true);
            Check(door.Contains(party.originName) && door.Contains("room of their own") && door.Contains("pass it on")
                && door.Contains("Closing this window"), "Contact Tracing advice at the door");
            Check(PlagueTravel.SpreadKey.Translate().Resolve().Contains("Contact Tracing"), "Contact Tracing setting");
            using (SimClock.History(-GenDate.TicksPerDay)) PlagueTravel.Tick(World, now);
            Check(ctx.sickDue == 0 && !lord.ownedPawns.Any(Ill), "Contact Tracing visit in history");
            PlagueTravel.Tick(World, now);
            Check(lord.ownedPawns.Count(Ill) == 1 && ctx.sickDue == -1 && ctx.sickVisitors == null
                && ctx.sickContacts == null && !World.exposedGroups.Contains(ctx), "Contact Tracing visit");

            Pawn patient = lord.ownedPawns.FirstOrDefault(Ill);
            if (patient == null) return;
            Pawn carer = lord.Map.mapPawns.FreeColonistsSpawned.First();
            int count = World.exposedGroups.Count;
            PlagueTravel.Patient(World, lord.Map, party.originName, patient);
            Check(World.exposedGroups.Count == count, "scheduled a Hospital check with Contact Tracing");

            // A contact can happen before the first tick after loading an old save.
            var old = new IncidentContext { sickDue = now + 12 * GenDate.TicksPerHour, sickMap = lord.Map.uniqueID,
                sickVisitors = new() { patient.thingIDNumber }, sickContacts = new() };
            World.exposedGroups.Add(old);
            PlagueContact.Talk(patient, carer, true);
            Check(old.sickContacts.Count == 0, "recorded contact with Contact Tracing");
            old.sickContacts.Add(carer.thingIDNumber);
            PlagueTravel.Tick(World, now + 1);
            Check(old.sickDue == -1 && old.sickContacts == null && !World.exposedGroups.Contains(old),
                "saved exposure survived Contact Tracing");
            PlagueTravel.Tick(World, now + 12 * GenDate.TicksPerHour);
            PlagueTravel.Tick(World, now + GenDate.TicksPerDay);
            Check(!Ill(carer), "Living World spread plague with Contact Tracing");
        }
        finally
        {
            Rand.PopState();
            PlagueTravel.UsesContactTracing = false;
            foreach (Pawn pawn in lord.ownedPawns)
                if (pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Plague) is { } illness) pawn.health.RemoveHediff(illness);
            ctx.sickDue = 0;
            PlagueTravel.Register(World, ctx);
        }
    }

    private static void SharedRoom(IncidentContext ctx, Pawn visitor, Pawn local, Map map, int now)
    {
        int hour = GenDate.TicksPerHour;
        var walls = new List<Thing>();
        var positions = (visitor.Position, local.Position);
        CellRect room = map.AllCells.Select(c => new CellRect(c.x, c.z, 4, 3)).First(r =>
            r.Cells.All(c => c.InBounds(map) && !c.OnEdge(map) && !c.Fogged(map) && !c.Roofed(map)
                && c.Standable(map) && c.GetThingList(map).Count == 0));
        CellRect inside = room.ContractedBy(1);
        try
        {
            visitor.Position = inside.Min;
            local.Position = inside.Max;
            PlagueTravel.Tick(World, now + 13 * hour);
            Check(ctx.sickContacts.Count == 0, "outdoor neighbours");
            foreach (IntVec3 cell in room.EdgeCells)
                walls.Add(GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog), cell, map));
            map.roofGrid.SetRoof(inside.Min, RoofDefOf.RoofConstructed);
            PlagueTravel.Tick(World, now + 14 * hour);
            Check(ctx.sickContacts.Count == 0, "open roof");
            map.roofGrid.SetRoof(inside.Max, RoofDefOf.RoofConstructed);
            PlagueTravel.Tick(World, now + 15 * hour);
            Check(ctx.sickContacts.SetEquals(new[] { local.thingIDNumber }), "shared room after leaving the lord");
        }
        finally
        {
            (visitor.Position, local.Position) = positions;
            foreach (IntVec3 cell in inside.Cells) map.roofGrid.SetRoof(cell, null);
            foreach (Thing wall in walls) wall.Destroy();
        }
    }

    private static void MassCasualties(HarmonyLib.Harmony hooks, FakeHospital hospital, Map map, Faction faction)
    {
        Check(!Patch_Hospital_MassCasualty.Patch(hooks, typeof(FakeHospital.Worker))
            && Patch_Hospital_MassCasualty.Patch(hooks, typeof(FakeHospital.MassWorker)), "mass worker binding");
        var worker = new FakeHospital.MassWorker();
        var parms = new IncidentParms { target = map, faction = faction };
        void Draw(bool plague)
        {
            worker.events.Clear();
            Rand.PushState(537);
            try
            {
                for (int i = 0; i < 64; i++) worker.TryExecuteWorker(parms);
                Check(worker.events.Count == (plague ? 4 : 3)
                    && worker.events.Contains(FakeHospital.MassWorker.MCEType.Pandemic) == plague,
                    $"mass event choices with plague allowed={plague}: {string.Join(", ", worker.events)}");
            }
            finally { Rand.PopState(); }
        }

        Check(!worker.TryExecuteWorker(parms), "mass event with no free bed");
        hospital.beds = 1;
        hospital.refuseFaction = true;
        Check(!worker.TryExecuteWorker(parms), "mass event from a refused faction");
        hospital.refuseFaction = false;
        hospital.refusePlague = true;
        Draw(false);
        hospital.refusePlague = false;
        Draw(true);
        var disabled = new ScenPart_DisableIncident();
        HarmonyLib.AccessTools.Field(typeof(ScenPart_IncidentBase), "incident").SetValue(disabled, DefDatabase<IncidentDef>.GetNamed("Disease_Plague"));
        var parts = HarmonyLib.Traverse.Create(Find.Scenario).Field("parts").GetValue<List<ScenPart>>();
        parts.Add(disabled);
        try { Draw(false); }
        finally { parts.Remove(disabled); }
        Check(parms.pawnCount >= 2, "mass event lost its own group size");
    }

    private static void Hospital(CompSettlementLife s)
    {
        if (HospitalRoster.Component != null) return;
        Map map = Neighbourhood.Home;
        var hooks = new HarmonyLib.Harmony("LivingWorld.Test.SickTown");
        var hospital = new FakeHospital(map);
        var worker = new FakeHospital.Worker();
        var relation = s.Settlement.Faction.RelationWith(Faction.OfPlayer);
        var was = (s.population, s.prosperity, s.garrison, s.hunger, s.famineDays, s.stock, relation.kind, LivingWorldMod.Stored.townPatients);
        var made = new List<Pawn>();
        bool Arrive() => worker.TryExecuteWorker(new IncidentParms { target = map });
        try
        {
            map.components.Add(hospital);
            HospitalRoster.Init(hooks, FakeHospital.Resolve);
            TownPatients.Init(hooks, FakeHospital.Resolve);
            SettingsSearch.Invalidate();
            Check(SettingsSearch.Matches("LW_Settings_TownPatients", "hospital")
                && SettingsSearch.BindingOf("LW_Settings_TownPatients") == "townPatients", "Hospital switch missing from search");
            s.stock = (float[])s.stock.Clone();
            Start(s);
            s.sickSince -= 4 * GenDate.TicksPerDay;
            relation.kind = FactionRelationKind.Neutral;
            LivingWorldMod.Stored.townPatients = true;
            Check(TownPatients.Active && Sickness.Shut(s) && !Arrive(), "closed hospital");
            hospital.open = true;
            Check(!Arrive(), "no hospital bed");
            MassCasualties(hooks, hospital, map, s.Settlement.Faction);
            hospital.refusePlague = true;
            Check(!Arrive(), "refused plague");
            hospital.refusePlague = false;
            hospital.refuseFaction = true;
            Check(!Arrive(), "refused faction");
            hospital.refuseFaction = false;
            relation.kind = FactionRelationKind.Hostile;
            Check(!Arrive(), "hostile town sent a patient");
            relation.kind = FactionRelationKind.Neutral;
            LivingWorldMod.Stored.townPatients = false;
            Check(!Arrive(), "patients switched off");
            LivingWorldMod.Stored.townPatients = true;
            s.sickKind = SickKind.GreyFlesh;
            Check(!Arrive(), "meal outbreak sent a Hospital patient");
            s.sickKind = SickKind.Plague;
            int goodwill = relation.baseGoodwill;
            for (int i = 0; i < 4; i++)
            {
                if (!Arrive()) { Check(false, $"patient {i + 1} missing behind shut gates"); return; }
                Pawn p = hospital.Patients.Keys.Single();
                made.Add(p);
                Check(p.Faction == s.Settlement.Faction && Figures.Of(p) == null && p.health.hediffSet.HasHediff(HediffDefOf.Plague)
                    && p.GetLord()?.LordJob is FakeHospital.PatientJob, "wrong patient, illness or lord");
                int records = World.chronicle.entries.Count;
                if (i == 0)
                {
                    Pawn doctor = map.mapPawns.FreeColonistsSpawned.First();
                    PlagueContact.Tend(doctor, p);
                    Check(World.exposedGroups.Any(c => c.sickVisitors?.Contains(p.thingIDNumber) == true
                        && c.sickContacts.Contains(doctor.thingIDNumber)), "treating the patient made no contact");
                    p.health.RemoveHediff(p.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Plague));
                    hospital.PatientLeaves(p);
                    HospitalRoster.Refresh();
                    Check(Near(s.sickCare, 0f), "credited before departure");
                    hospital.PatientLeftTheMap(p);
                    hospital.PatientLeftTheMap(p);
                    Check(Near(s.sickCare, 1f) && World.chronicle.entries.Count == records + 1
                        && World.chronicle.entries.Last().def == LWChronicleDefOf.LW_PatientHome, "recovery not credited once");
                }
                else if (i == 1)
                {
                    hospital.PatientDied(p);
                    Check(World.chronicle.entries.Count == records + 1 && World.chronicle.entries.Last().def == LWChronicleDefOf.LW_PatientDied,
                        "missing or repeated patient death");
                    var story = TownStory.Read(World, s.Settlement.Tile);
                    Check(TownTale.Sections(World, story).Any(section => section.lines.Any(line =>
                        line.text.Contains(World.chronicle.entries.Last().text))), "missing death in the town story");
                }
                else
                {
                    if (i == 2)
                    {
                        hospital.DismissPatient(p);
                        p.health.RemoveHediff(p.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Plague));
                    }
                    hospital.PatientLeaves(p);
                    hospital.PatientLeftTheMap(p);
                    Check(World.chronicle.entries.Count == records, "dismissed or still sick patient credited");
                }
                s.lastPatient -= 2 * GenDate.TicksPerDay - 1;
                Check(!Arrive(), "two patients in two days");
                s.lastPatient--;
            }
            Check(!Arrive() && s.patientsSent == 4, "fifth patient in one outbreak");
            Sickness.Step(s, 1);
            Check(Near(s.sickDead, 1f) && Near(s.sickCare, 0f) && Near(s.sickSaved, 0f)
                && goodwill == relation.baseGoodwill, "wrong toll or extra goodwill");
            Sickness.Clear(s);
            Check(s.patientsSent == 0, "patient limit carried to next outbreak");
        }
        finally
        {
            Sickness.Clear(s);
            (s.population, s.prosperity, s.garrison, s.hunger, s.famineDays, s.stock, relation.kind, LivingWorldMod.Stored.townPatients) = was;
            map.components.Remove(hospital);
            hooks.UnpatchAll(hooks.Id);
            HospitalRoster.Init(hooks, _ => null);
            TownPatients.Init(hooks, _ => null);
            SettingsSearch.Invalidate();
            Check(!SettingsSearch.Keys().Contains("LW_Settings_TownPatients"), "Hospital setting without Hospital");
            HospitalRoster.Refresh();
            foreach (Pawn p in made.Concat(hospital.Patients.Keys).Distinct())
            {
                World.exposedGroups.RemoveAll(c => c.sickVisitors?.Contains(p.thingIDNumber) == true);
                Lord lord = p.GetLord();
                if (!p.Destroyed) p.Destroy();
                if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
        }
    }

    private static void HardWinter(CompSettlementLife s, float share = 0.18f)
    {
        Start(s, share);
        s.hunger = 1f;
        s.stock[LWDefOf.LW_Medicine.index] = 0f;
        s.stock[LWDefOf.LW_Food.index] = 1f;
        for (int day = 1; day <= 18 && Sickness.Sick(s); day++) Sickness.Step(s, day);
    }

    private static void Guards()
    {
        using var settings = new SurvivorChecks.SettingsPin();
        void Survives(CompSettlementLife life, string why)
        {
            HardWinter(life);
            Check(life.Active && !Sickness.Sick(life) && Near(life.population, 150f), $"failed protection for {why}");
        }
        using (var last = new SurvivorChecks.Fixture(0, realFall: true, lastTown: true))
            Survives(last.Life, "last town");

        using var f = new SurvivorChecks.Fixture(1, realFall: true);
        CompSettlementLife s = f.Life;
        string name = f.Town.Label;
        var refuge = f.MakeRefuge(f.People).GetComponent<CompSettlementLife>();
        refuge.population = 10000f;
        Check(Sickness.MayFall(s) && !Sickness.MayFall(refuge), "capital guard");
        Check(!SettlementOps.DefeatText(f.People, null).Contains("?"), "missing conqueror in defeat text");
        HardWinter(s, 0.12f);
        Check(s.Active && Near(s.population, 156f), "less than half fell");
        HardWinter(s, 0.125f);
        Check(s.Active && Near(s.population, 150f), "exactly half fell");

        LivingWorldMod.Stored.allowConquest = false;
        Survives(s, "conquest off");
        LivingWorldMod.Stored.allowConquest = true;
        var tags = f.Town.questTags;
        f.Town.questTags = new List<string> { "SilentTownFixture" };
        try { Survives(s, "quest"); }
        finally { f.Town.questTags = tags; }

        Settlement mapped = f.MakeRefuge(f.People);
        Map map = GetOrGenerateMapUtility.GetOrGenerateMap(mapped.Tile, new IntVec3(150, 1, 150), null);
        try
        {
            Check(mapped.HasMap, "no map for protected town");
            Survives(mapped.GetComponent<CompSettlementLife>(), "map");
        }
        finally { if (map != null && Current.Game.Maps.Contains(map)) Current.Game.DeinitAndRemoveMap(map, false); }

        HardWinter(s);
        WorldParty party = WorldParty.All.FirstOrDefault(p => Survivors.Is(p) && p.originId == f.Town.ID);
        if (party != null) f.TrackParty(party);
        Check(f.Town.Destroyed && Survivors.LastLaunchSucceeded && party != null && f.Known.Any(k => party.Passengers.Contains(k.pawn)),
            "no known survivor left " + name);
        Check(party != null && Survivors.ForParty(party) is { factionA: -1 } sent && !sent.text.Contains("?"), "survivors named an attacker");
        if (party != null)
        {
            int letters = Find.LetterStack.LettersListForReading.Count;
            party.Tile = f.Map.Tile;
            party.Retarget(f.Map.Parent);
            Survivors.AtDoor(party, Survivors.ForParty(party), f.Map);
            var dialog = Find.WindowStack.WindowOfType<Dialog_NodeTree>();
            Check(dialog != null && Survivors.CanChoose(party) && Find.LetterStack.LettersListForReading.Count == letters,
                "survivors lost their choice or sent a third letter");
            if (dialog != null) Find.WindowStack.TryRemove(dialog, doCloseSound: false);
        }
    }

    private static void Ruin()
    {
        CompSettlementLife s = World.activeSettlements.First(t => !Sickness.Sick(t) && Sickness.MayFall(t)
            && t.Settlement.Faction.def.humanlikeFaction && SettlementOps.CapitalOf(t.Settlement.Faction)
                ?.GetComponent<CompSettlementLife>()?.population > 156f);
        PlanetTile tile = s.Settlement.Tile;
        string place = s.Settlement.Label;
        s.stock = new float[Commodities.Count];
        s.stock[Commodities.Of(ThingDefOf.Steel).index] = 1000f;
        HardWinter(s);
        DestroyedSettlement ruin = Find.WorldObjects.DestroyedSettlementAt(tile) as DestroyedSettlement;
        Check(ruin != null, "over half died but there is no ruin");
        if (ruin == null) return;
        savedRuin = ruin.ID;
        RuinExpedition record = RuinExpeditions.FindRecord(World, ruin.ID);
        LegendRecord legend = RuinExpeditions.FindLegend(World, ruin, record.legendId);
        Check(legend.Silent && legend.place == place && legend.factionB == -1 && !LegendRecords.Render(legend).Contains("?"),
            "ruin legend");
        Check(record.snapshot && record.finds.Count > 0 && record.finds.All(x => x.commodityIndex == Commodities.Of(ThingDefOf.Steel).index)
            && record.finds.Sum(x => DefDatabase<ThingDef>.GetNamed(x.thingDefName).BaseMarketValue * x.count) <= 600f, "finds include spent stores");
        TownStory story = TownStory.Read(World, tile);
        TownEvent end = story.events.Last(e => e.defName == "LW_TownSilent");
        Check(TownTale.Sections(World, story).Last().lines.Last().text.Contains(end.text), "missing dated end");
        Check(RuinExpeditions.StoryText(World, ruin, record, false).Contains("LW_Ruin_FallSilent".Translate(legend.year.Named("YEAR")).Resolve()),
            "entry did not explain the fall");
        RuinExpeditions.Enter(RuinChecks.MakeCaravan(ruin), ruin);
        Check(record.explored && ruin.HasMap && ruin.Map.listerThings.AllThings.OfType<Corpse>()
            .Any(c => RuinMapGeneration.HouseCells.Contains(c.Position)), "no unburied dead in the houses");
        World.RebuildIndexes(seedMissing: false);
    }

    private static void BeforeSave()
    {
        Ruin();
        CompSettlementLife s = World.activeSettlements.First(t => t.Active && !t.Settlement.Faction.HostileTo(Faction.OfPlayer));
        savedTown = s.Settlement.ID;
        Start(s);
        Map map = Neighbourhood.Home;
        WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Visitors, s.Settlement.Faction, s.Settlement, map.Parent);
        savedParty = p.ID;
        // A patient left in the colony after the visit was settled.
        Pawn patient = TestPeople.New(s.Settlement.Faction.RandomPawnKind(), s.Settlement.Faction);
        GenSpawn.Spawn(patient, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
        patient.health.AddHediff(HediffDefOf.Plague);
        savedPatient = patient.thingIDNumber;
        savedContact = map.mapPawns.FreeColonistsSpawned.First().thingIDNumber;
        savedDue = SimClock.Now + 6 * GenDate.TicksPerHour;
        World.exposedGroups.Add(new IncidentContext { sickDue = savedDue, sickRemaining = 1, sickMap = map.uniqueID,
            sickVisitors = new() { savedPatient }, sickContacts = new() { savedContact } });
        p.Tile = map.Tile;
        p.deferredDef = IncidentDefOf.VisitorGroup;
        p.deferredParms = new IncidentParms { target = map, faction = s.Settlement.Faction };
        PlagueTravel.Screen(p, map, prompt: false);
        s.sickSince -= 4 * GenDate.TicksPerDay;
        savedSince = s.sickSince;
        s.patientsSent = 2;
        s.lastPatient = savedSince + GenDate.TicksPerDay;
        World.townPatients.Add(new TownPatient { pawnId = -999, townId = savedTown, outbreak = savedSince });
        float garrison = s.garrison, volume = s.recentTrade;
        new PartyWorker_WarBand().ArrivedHomeInstant(s.Settlement, 17f, 0f);
        new PartyWorker_Merchants().ArrivedHomeInstant(s.Settlement, 0f, 24f);
        Check(Near(s.garrison, garrison) && Near(s.recentTrade, volume), "instant return passed the gate");
        for (int i = 1; i <= 4; i++) Sickness.Step(s, i);
    }

    private static void AfterReload()
    {
        IncidentContext exposure = World.exposedGroups.SingleOrDefault(c => c.sickVisitors?.Contains(savedPatient) == true);
        Check(exposure?.sickContacts?.Contains(savedContact) == true && exposure.sickRemaining == 1
            && exposure.sickDue == savedDue && exposure.sickMap == Neighbourhood.Home.uniqueID
            && !World.contexts.Contains(exposure), "lost contact or reopened settled visit after reload");
        World.exposedGroups.Remove(exposure);
        Neighbourhood.Home.mapPawns.AllPawnsSpawned.Single(pawn => pawn.thingIDNumber == savedPatient).Destroy();
        var ruin = LivingWorldComponent.WorldObjectById(savedRuin) as DestroyedSettlement;
        RuinExpedition record = RuinExpeditions.FindRecord(World, savedRuin);
        Check(ruin != null && record?.explored == true && RuinExpeditions.FindLegend(World, ruin, record.legendId)?.Silent == true,
            "lost the silent ruin or its visit on reload");
        CompSettlementLife s = Find.WorldObjects.Settlements.First(t => t.ID == savedTown).GetComponent<CompSettlementLife>();
        Check(Sickness.Sick(s) && Near(s.sickToll, 28f) && Near(s.sickDead, 8f) && Near(s.sickPopulation, 300f) && Near(s.sickShare, 0.12f) && Sickness.Shut(s) && s.sickTold == SickNotice.Shut && s.sickSince == savedSince,
            "course changed on reload");
        Check(s.patientsSent == 2 && s.lastPatient == savedSince + GenDate.TicksPerDay
            && !World.townPatients.Any(p => p.pawnId == -999), "lost outbreak limits or retained a missing patient on reload");
        WorldParty p = WorldParty.All.First(t => t.ID == savedParty);
        Check(p.sickFrom == savedTown && Near(p.sickShare, 0.12f) && p.holdState == ArrivalHold.Screening, "mark or choice lost on reload");
        PlagueTravel.Decide(p, false);
        p.deferredParms = null;
        p.Disband();
        float garrison = s.garrison, volume = s.recentTrade;
        Sickness.Clear(s);
        Sickness.Clear(s);
        Check(Near(s.garrison, garrison + 17f) && Near(s.recentTrade, volume + 62f), "instant returns lost or paid twice");
        reloaded = true;
    }

    private static IEnumerable<string> Finish()
    {
        Check(reloaded, "missing reload");
        LivingWorldMod.PrepareForRemoval();
        Check(!Sickness.On && Find.WorldObjects.Settlements.All(t => t.GetComponent<CompSettlementLife>() is not { } s || s.sickKind == SickKind.None),
            "sickness left after removal");
        return failures;
    }
}
