using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

internal static class SilentTownChecks
{
    private static readonly List<string> failures = new();
    private static LivingWorldComponent World => LivingWorldComponent.Instance;
    private static int savedTown = -1;
    private static int savedSince, medicineDeed;
    private static int savedParty = -1;
    private static int savedRuin = -1;
    private static bool reloaded;

    internal static void Register()
    {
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
            var local = World.activeSettlements.First(s => Sickness.Nearby(s.Settlement));
            float baseline = Tuning.T.plagueChance * (0.5f + local.Tier.order * 0.5f);
            Check(Mathf.Approximately(Shocks.PlagueChance(local, 1f, 0.5f, 0f), 2f * baseline), "local plague chance");
            using (SimClock.History(-GenDate.TicksPerDay))
                Check(Mathf.Approximately(Shocks.PlagueChance(local, 1f, 0.5f, 0f), baseline), "plague chance in history");
            Course(town);
            Gates(town);
            Travel(town);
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

    private static void Gates(CompSettlementLife s)
    {
        Start(s);
        Settlement town = s.Settlement;
        s.sickSince -= 3 * GenDate.TicksPerDay - 1;
        Check(!Sickness.Shut(s), "early closure");
        s.sickSince--;
        string notice = Sickness.ShutText(s).Resolve();
        Check(notice.Contains(CountLabel.Days(Tuning.T.sickDays - 3)) && notice.Contains("can save a life"), "closure letter: " + notice);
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
            Check(!request.done && !request.Expired && !Sickness.CanTrade(s, steel) && Sickness.CanTrade(s, LWDefOf.LW_Food),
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
                float previous = s.Stock(med);
                s.stock[med.index] = 0f;
                s.sickToll = (before + value / 40f) / 2f;
                TradeSession.deal.UpdateCurrencyCount();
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
        s.recentTrade = volume;
        Check(MarketTrade.PlayerFactorAt(s, LWDefOf.LW_Medicine, false) <= MarketTrade.Modifiers(s).sell, "medicine premium");
        s.stock[LWDefOf.LW_Medicine.index] = stock;
        Sickness.Aid(s, (12f - s.sickAid) * 40f);
        Faction owner = town.Faction;
        int expected = Mathf.Min(100, owner.BaseGoodwillWith(Faction.OfPlayer) + owner.CalculateAdjustedGoodwillChange(Faction.OfPlayer, 12));
        for (int day = 4; day <= 18; day++) Sickness.Step(s, day);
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
                Check(PlagueTravel.Door(p, prompt: true).Contains("Closing this window") && !PlagueTravel.Door(p).Contains("Closing this window"), "closing warning outside the question");
                PlagueTravel.Decide(p, admit);
                Check(ArrivalHolds.Gate(p) == (admit ? ArrivalGate.Enter : ArrivalGate.SentHome)
                    && PlagueTravel.Marked(p) == admit, $"door decision {admit}");
            }
            DelayedVisit(s, map);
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
    private static void DelayedVisit(CompSettlementLife s, Map map)
    {
        Faction f = s.Settlement.Faction;
        var visitors = new List<Pawn>();
        var locals = map.mapPawns.FreeColonistsSpawned.ToList();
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
            PlagueTravel.Tick(World, now);
            Check(lord.ownedPawns.Count(Ill) == 1 && ctx?.sickDue == now + 12 * GenDate.TicksPerHour, "one visitor in three");
            Pawn immune = locals.First();
            immune.health.immunity.TryAddImmunityRecord(plague, plague);
            immune.health.immunity.GetImmunityRecord(plague).immunity = 1f;
            Check(PlagueTravel.Infect(new[] { immune }, 5).Count == 0, "an immune colonist caught plague");
            PlagueTravel.Tick(World, now + 12 * GenDate.TicksPerHour - 1);
            Check(!locals.Any(Ill), "early spread");
            PlagueTravel.Tick(World, now + 12 * GenDate.TicksPerHour);
            Check(!Ill(immune) && locals.Count(Ill) == Mathf.Max(1, Mathf.RoundToInt((locals.Count - 1) / 5f))
                && ctx?.sickDue == -1, "late or repeated spread");
        }
        finally
        {
            Bridge.PendingVisitOrigin.Remove(question);
            if (lord != null) World.contexts.RemoveAll(c => c.lordId == lord.loadID);
            foreach (Pawn pawn in visitors)
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.Vanished);
                if (!pawn.Destroyed) pawn.Destroy();
            }
            if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            foreach (Pawn pawn in locals)
                if (pawn.health.hediffSet.GetFirstHediffOfDef(plague) is { } illness) pawn.health.RemoveHediff(illness);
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
        p.Tile = map.Tile;
        p.deferredDef = IncidentDefOf.VisitorGroup;
        p.deferredParms = new IncidentParms { target = map, faction = s.Settlement.Faction };
        PlagueTravel.Screen(p, map, prompt: false);
        s.sickSince -= 4 * GenDate.TicksPerDay;
        savedSince = s.sickSince;
        float garrison = s.garrison, volume = s.recentTrade;
        new PartyWorker_WarBand().ArrivedHomeInstant(s.Settlement, 17f, 0f);
        new PartyWorker_Merchants().ArrivedHomeInstant(s.Settlement, 0f, 24f);
        Check(Near(s.garrison, garrison) && Near(s.recentTrade, volume), "instant return passed the gate");
        for (int i = 1; i <= 4; i++) Sickness.Step(s, i);
    }

    private static void AfterReload()
    {
        var ruin = LivingWorldComponent.WorldObjectById(savedRuin) as DestroyedSettlement;
        RuinExpedition record = RuinExpeditions.FindRecord(World, savedRuin);
        Check(ruin != null && record?.explored == true && RuinExpeditions.FindLegend(World, ruin, record.legendId)?.Silent == true,
            "lost the silent ruin or its visit on reload");
        CompSettlementLife s = Find.WorldObjects.Settlements.First(t => t.ID == savedTown).GetComponent<CompSettlementLife>();
        Check(Sickness.Sick(s) && Near(s.sickToll, 28f) && Near(s.sickDead, 8f) && Near(s.sickPopulation, 300f) && Near(s.sickShare, 0.12f) && Sickness.Shut(s) && s.sickTold == SickNotice.Shut && s.sickSince == savedSince,
            "course changed on reload");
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
