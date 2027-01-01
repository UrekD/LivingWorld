using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

/// <summary>Step 1 of the fallen-town survivors plan. Cases use the real party, door letter and custody paths; the two save
/// cases stage a road party and then a door party in a second slot. Nothing here is a gameplay run by itself.</summary>
internal static class SurvivorChecks
{
    private const string Plan = "survivors";
    private const string DoorSlot = "LW-survivor-door";
    private static readonly List<string> Problems = new();
    private static readonly MethodInfo ArriveMethod = AccessTools.Method(typeof(WorldParty), "Arrive");
    private static int casesAttempted;
    private static bool oldSaveChecked, oldSaveLoaded, doorChecked;
    private static bool staged;
    private static int stagedPartyId = -1, stagedKnownPawnId = -1;

    internal static void Register()
    {
        AutoTest.DailyMetrics.Add(() => $"survivors parties={WorldParty.All.Count(Survivors.Is)}");
        if (AutoTest.Plan != Plan) return;
        AutoTest.OnBegin.Add(Begin);
        AutoTest.BeforeSave.Add(StageRoad);
        AutoTest.AfterReload.Add(AfterRoadReload);
        AutoTest.AfterSecondLoad.Add(AfterDoorReload);
        AutoTest.Checks.Add(Checks);
    }

    private static void Begin()
    {
        if (AutoTest.LoadSaveName != null)
        {
            oldSaveChecked = true;
            Log.Message("[LivingWorld:test] survivors old save: loaded without staging a fall");
            return;
        }
        Case("razed launch", f => CheckLaunch(f, f.Fall(1), razed: true), realFall: true);
        Case("captured launch", CapturedLaunch, realFall: true);
        Case("nobody known", NobodyKnown, knownCount: 0);
        Case("known by a filled order", KnownByOrder);
        Case("colony was attacker", ColonyAttacker);
        Case("take known", f => Choice(f, SurvivorAnswer.Taken));
        Case("no way onto the map", CannotEnter);
        Case("feed and send on", f => Choice(f, SurvivorAnswer.Fed));
        Case("turn away", f => Choice(f, SurvivorAnswer.Refused));
        Case("no answer", NoAnswer);
        Case("open matters", InOpenMatters);
        Case("two known at most with four known", TwoAtMost, knownCount: 4, realFall: true);
        Case("second fall inside fifteen days", SecondFall);
        Case("hostile raid then peace and take", RaidThenPeace, realFall: true);
        Case("battle figures", BattleFigures, realFall: true);
        Case("parent joins", ParentJoins, knownCount: 0, realFall: true);
        Case("parent stays behind", ParentStaysBehind, knownCount: 0, realFall: true);
        Case("hostile survivors at the door", HostileSurvivors, realFall: true);
        if (ModsConfig.RoyaltyActive)
        {
            Case("lodger quest held back", f => LodgerQuest(f, group: true), realFall: true);
            Case("lodger quest without a group", f => LodgerQuest(f, group: false), realFall: true);
        }
        else Log.Message("[LivingWorld:test] survivors lodger quest: not run, no Royalty");
        Case("refuge reached", RefugeReached, realFall: true);
        Case("refuge far from the captured town", RefugeFarFromTown, realFall: true);
        Case("own people's refuge first", OwnRefugeFirst, realFall: true);
        Case("no refuge", NoRefuge, realFall: true);
        Case("refuge lost on the way", RefugeLost, realFall: true);
        Case("both switches off", SwitchesOff, realFall: true);
        Case("last town", LastTown, realFall: true, lastTown: true);
        Case("generated passengers released", GeneratedCleanup);
    }

    private static void Case(string name, Action<Fixture> run, int knownCount = 1, bool realFall = false, bool lastTown = false)
    {
        casesAttempted++;
        try
        {
            using var settings = new SettingsPin();
            using var fixture = new Fixture(knownCount, realFall, lastTown);
            run(fixture);
            Log.Message($"[LivingWorld:test] survivors {name}: PASS");
        }
        catch (InvalidOperationException e)
        {
            string result = e.Message.StartsWith("SKIP ") ? e.Message : "FAIL " + e.Message;
            Problems.Add($"survivors {name}: {result}");
            Log.Message($"[LivingWorld:test] survivors {name}: {result}");
        }
        catch (Exception e)
        {
            string result = $"FAIL {e.GetType().Name}: {e.Message}";
            Problems.Add($"survivors {name}: {result}");
            Log.Message($"[LivingWorld:test] survivors {name}: {result}");
        }
    }

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static WorldParty Launch(Fixture f, bool razed)
    {
        WorldParty p = f.Launch(razed);
        Expect(p != null, "the fall launched no survivor party");
        return p;
    }

    private static void CheckLaunch(Fixture f, WorldParty p, bool razed)
    {
        Expect(p != null, "the fall launched no survivor party");
        ChronicleEntry e = Survivors.ForParty(p);
        Expect(e != null, "the party has no survivors chronicle entry");
        Expect(e.worldObjectId == f.Town.ID, "the chronicle entry names another town");
        Expect(e.figures != null && e.figures.Count <= 2, "more than two known figures were selected");
        Expect(p.Passengers.Count() <= 4, "the group has more than two known and two other people");
        Expect(e.text.Contains(f.Town.Label), "the launch text does not name the fallen town");
        Expect(e.text.Contains(razed ? "razed" : "captured"), "the launch text does not say how the town fell");
        Expect(p.Label.Contains(f.Town.Label), "the survivor map label lost the fallen town");
        Expect(f.Known.All(x => e.figures.Contains(x.id)), "a fixture figure was not linked to the launch");
    }

    private static void CapturedLaunch(Fixture f)
    {
        WorldParty p = f.Fall(2);
        CheckLaunch(f, p, razed: false);
        Expect(Survivors.TownLine(f.Life) == Survivors.ForParty(p).text, "the captured town does not tell of its survivors on the road");
        var comp = LivingWorldComponent.Instance;
        List<Figure> original = comp.figures;
        try
        {
            Figure known = f.Known.First();
            comp.figures = new List<Figure> { known };
            while (comp.figures.Count < Figures.MaxFigures)
                comp.figures.Add(new Figure { id = -100 - comp.figures.Count, visits = 100 });
            AccessTools.Method(typeof(Figures), "PruneOld").Invoke(null, new object[] { comp });
            Expect(comp.figures.Contains(known), "pruning forgot a passenger on the way to the colony");
        }
        finally { comp.figures = original; }
        p.Disband();
        Expect(comp.survivorParty == null, "removed survivors still held by the world");
        Expect(p.Destroyed && Survivors.TownLine(f.Life) == null, "the captured town still tells of survivors who are gone");
    }

    private static void GeneratedCleanup(Fixture f)
    {
        WorldParty p = f.LaunchEmpty();
        Pawn stranger = TestPeople.New(f.People.RandomPawnKind(), f.People);
        Expect(stranger != null, "could not make a generated passenger");
        f.CreatedPawns.Add(stranger);
        Find.WorldPawns.PassToWorld(stranger);
        bool patient = true;
        Patch_Hospital_ValidPatient.Postfix(stranger, ref patient);
        Expect(patient, "Hospital lost a free stranger");
        patient = false;
        Patch_Hospital_ValidPatient.Postfix(stranger, ref patient);
        Expect(!patient, "overrode Hospital's refusal");
        Find.WorldPawns.RemovePawn(stranger);
        Expect(p.Board(stranger), "the generated passenger could not board");
        patient = true;
        Patch_Hospital_ValidPatient.Postfix(stranger, ref patient);
        Expect(!patient, "Hospital took a survivor on the road");
        Find.WorldPawns.ForcefullyKeptPawns.Add(stranger);
        p.Disband();
        Expect(p.Destroyed, "the generated passenger's party was not removed");
        Expect(!Find.WorldPawns.ForcefullyKeptPawns.Contains(stranger), "the generated passenger stayed kept forever");
    }

    private static void LastTown(Fixture f)
    {
        var offer = new Rising.Offer(f.Life, f.Attacker, f.People, Rising.Price(f.Life), 0, 1, null);
        string preview = Rising.Describe(offer);
        Expect(preview.Contains("LW_Rising_Fall".Translate(f.People.Name.Named("OCCUPIER")).Resolve())
            && !preview.Contains(Tuning.T.risingOccupierGoodwill.ToStringWithSign()), "the last town preview shows the wrong cost: " + preview);
        WorldParty p = f.Fall(1);
        CheckLaunch(f, p, razed: true);
        Expect(f.People.defeated || SettlementOps.SettlementCount(f.People) == 0,
            "the last town fell without defeating its people");
    }

    private static void NobodyKnown(Fixture f)
    {
        int entries = LivingWorldComponent.Instance.chronicle.entries.Count(e => e.defName == Survivors.EventName);
        Expect(f.Launch(razed: true) == null, "a town with no known person launched a group");
        Expect(LivingWorldComponent.Instance.chronicle.entries.Count(e => e.defName == Survivors.EventName) == entries,
            "a town with no known person wrote a survivors chronicle entry");
    }

    /// <summary>A merchant who never came to the colony (an heir who took the order over) is known by trade once a caravan has filled the order at their town.</summary>
    private static void KnownByOrder(Fixture f)
    {
        using var relations = new RelationPin();
        relations.Set(f.People, Faction.OfPlayer, FactionRelationKind.Neutral, 50);
        Figure heir = f.Known.Single();
        (heir.visits, heir.tradedSilver) = (0, 0f);
        Expect(Survivors.SnapshotKnown(f.Town, f.People).Count == 0, "a merchant the colony never met counts as known");
        const int count = 10, price = 240;
        (heir.commissionDef, heir.commissionCount, heir.commissionPrice) = (ThingDefOf.MealSimple, count, price);
        heir.commissionDue = Find.TickManager.TicksGame + GenDate.TicksPerDay * Commissions.DueDays;
        heir.commissionId = LivingWorldComponent.Instance.NextId();
        var market = new CommissionChecks.MarketSnap(f.Life);
        Caravan caravan = null;
        try
        {
            caravan = CommissionChecks.TownCaravan(f.Town, (ThingDefOf.MealSimple, count));
            Expect(caravan != null, "SKIP no colonist for a caravan");
            Expect(Commissions.DeliverAtTown(heir.id, heir.commissionId, caravan, f.Town), "the town did not take the goods its merchant ordered");
        }
        finally
        {
            RoadChecks.DisposeCaravan(caravan);
            market.Restore();
            heir.ClearCommission();
        }
        Expect(heir.tradedSilver == price, $"the order for {price} silver counts as {heir.tradedSilver} silver of trade with the merchant");
        WorldParty p = Launch(f, razed: true);
        CheckLaunch(f, p, razed: true);
        ArriveAtDoor(f.Map, p);
        Expect(DoorText(p).Contains("LW_Survivors_KnownTrade".Translate().Resolve(), StringComparison.OrdinalIgnoreCase),
            "the door letter does not say that the merchant traded with the colony: " + DoorText(p));
    }

    private static void ColonyAttacker(Fixture f)
    {
        Expect(f.Launch(razed: true, attacker: Faction.OfPlayer) == null, "the colony's own attack launched survivors to the colony");
    }

    private static void ArriveAtDoor(Map map, WorldParty p)
    {
        Expect(ArriveMethod != null, "the private arrival seam is missing");
        p.Tile = map.Tile;
        p.Retarget(map.Parent);
        p.phase = PartyPhase.Outbound;
        p.ResumeCrossing();
        ArriveMethod.Invoke(p, null);
        Expect(!p.Destroyed, "the party was destroyed instead of waiting at the door");
        Expect(p.holdState == ArrivalHold.Waiting, $"the party did not wait at the door ({p.holdState})");
        Expect(Survivors.CanChoose(p), "the waiting party cannot offer its choices");
        int transfers = WorldParty.StatPassengerTransfers;
        ArriveMethod.Invoke(p, null);
        Expect(WorldParty.StatPassengerTransfers == transfers, "waiting at the door copied the passengers");
    }

    private static void Choice(Fixture f, SurvivorAnswer answer)
    {
        using var relations = new RelationPin();
        relations.Set(f.People, Faction.OfPlayer, FactionRelationKind.Neutral, 50);
        WorldParty p = Launch(f, razed: true);
        ArriveAtDoor(f.Map, p);
        ChronicleEntry e = Survivors.ForParty(p);
        Expect(e != null && f.Known.Any(x => e.figures.Contains(x.id)), "the door letter lost the known figure");
        if (answer == SurvivorAnswer.Fed) f.MakeRefuge(f.People);
        int passengers = p.Passengers.Count();
        if (answer == SurvivorAnswer.Fed)
        {
            string choice = Survivors.FeedChoice(p);
            Expect(choice.Contains(passengers + (passengers == 1 ? " meal " : " meals ")) && choice.Contains("may earn goodwill"), "the meal choice: " + choice);
            Expect(CountLabel.Of("LW_Survivors_Meals", 1) == "1 meal" && CountLabel.Of("LW_Survivors_Meals", 2) == "2 meals", "meal count");
            string refusal = "LW_Survivors_NoFood".Translate().Resolve();
            Expect(refusal.Contains("full meal") && refusal.Contains("not forbidden"), "the food refusal omits the meal requirements: " + refusal);
            SpawnMeals(f, passengers);
        }
        float mealsBefore = VisitorPleas.ColonyMeals(f.Map).Sum(t => t.stackCount);
        int goodwillBefore = f.People.RelationWith(Faction.OfPlayer).baseGoodwill;
        Survivors.Choose(p.ID, answer);
        if (answer == SurvivorAnswer.Taken)
        {
            foreach (Figure known in f.Known)
            {
                Expect(known.pawn.Faction == Faction.OfPlayer, $"{known.name} did not join the colony");
                Expect(known.status == FigureStatus.Joined, $"{known.name} did not keep the joined record");
                Expect(known.pawn.Spawned && known.pawn.Map == f.Map, $"{known.name} did not enter the colony map");
            }
        }
        else
        {
            foreach (Figure known in f.Known)
                Expect(known.pawn.Faction != Faction.OfPlayer && known.status == FigureStatus.Active,
                    $"{known.name} joined although the answer was not take");
        }
        if (answer == SurvivorAnswer.Fed)
        {
            float mealsAfter = VisitorPleas.ColonyMeals(f.Map).Sum(t => t.stackCount);
            Expect(mealsAfter <= mealsBefore - passengers, $"food was not consumed for the group ({mealsBefore} -> {mealsAfter}, {passengers} people)");
            Expect(p.Destination is Settlement stop && stop.Faction == f.People, "feeding did not send the group to its people's refuge");
            int goodwillAfter = f.People.RelationWith(Faction.OfPlayer).baseGoodwill;
            Expect(goodwillAfter == goodwillBefore + 3, $"feeding gave {goodwillAfter - goodwillBefore}, not three, goodwill");
        }
    }

    private static void NoAnswer(Fixture f)
    {
        WorldParty p = Launch(f, razed: true);
        ArriveAtDoor(f.Map, p);
        ChronicleEntry e = Survivors.ForParty(p);
        p.holdUntilTick = Find.TickManager.TicksGame - 1;
        Survivors.AtDoor(p, e, f.Map);
        Expect(!p.Holding, "an unanswered door letter kept the party waiting");
        Expect(p.Destroyed || p.phase == PartyPhase.Returning || p.Destination is Settlement,
            "an unanswered door letter neither turned the group back nor sent it on");
        Expect(!Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_ArrivalHold>().Any(l => l.partyId == p.ID),
            "the unanswered door letter stayed open");
    }

    private static void CannotEnter(Fixture f)
    {
        using var relations = new RelationPin();
        relations.Set(f.People, Faction.OfPlayer, FactionRelationKind.Neutral, 50);
        WorldParty p = Launch(f, razed: true);
        ArriveAtDoor(f.Map, p);
        Figure known = f.Known.Single();
        PropertyInfo fault = AccessTools.Property(typeof(PrisonerChecks), nameof(PrisonerChecks.CustodyFault));
        object before = fault.GetValue(null);
        int refused = 0;
        Action<WorldParty, Pawn, WorldParty.CustodyBoundary> refuse = (party, pawn, at) =>
        {
            if (party != p || pawn != known.pawn || at != WorldParty.CustodyBoundary.DisembarkRemoved) return;
            refused++;
            throw new InvalidOperationException("the fixture lets nobody onto the map");
        };
        try
        {
            fault.SetValue(null, refuse);
            Survivors.Choose(p.ID, SurvivorAnswer.Taken);
        }
        finally { fault.SetValue(null, before); }
        Expect(refused == 1, $"the step onto the map was refused {refused} times, not once");
        Expect(known.pawn.Faction == f.People && known.status == FigureStatus.Active && Roots.Of(known.pawn) == null,
            $"{known.name} joined the colony without entering it ({known.pawn.Faction?.Name}, {known.status})");
        Expect(p.Holding && p.Passengers.Contains(known.pawn), "who could not enter does not wait at the door with the others");
        Survivors.Choose(p.ID, SurvivorAnswer.Taken);
        Expect(known.pawn.Faction == Faction.OfPlayer && known.status == FigureStatus.Joined && known.pawn.Spawned && known.pawn.Map == f.Map,
            $"{known.name} did not join when the way was free ({known.pawn.Faction?.Name}, {known.status})");
        Expect(Roots.Of(known.pawn)?.settlementId == f.Town.ID, $"{known.name} comes from {Roots.Of(known.pawn)?.settlementName ?? "nowhere"}, not from the fallen town");
    }

    private static void InOpenMatters(Fixture f)
    {
        WorldParty p = Launch(f, razed: true);
        ArriveAtDoor(f.Map, p);
        Expect(ArrivalHolds.Active, "arrivals do not wait in this game, so the list has no part for them");
        List<Matter> rows = OpenMatters.Build(Find.TickManager.TicksGame).Where(m => m.kind == MatterKind.Arrival && m.sortId == p.ID).ToList();
        Expect(rows.Count == 1, $"the survivors at the door stand in the open matters {rows.Count} times");
        string wanted = (p.Label + ": " + p.kind.Worker.InspectExtra(p)).CapitalizeFirst();
        Expect(rows[0].what == wanted && rows[0].dueTick == p.holdUntilTick, $"the open matters say '{rows[0].what}', not '{wanted}'");
        Expect(rows[0].due == null, "the open matters send survivors of a fallen town home: " + rows[0].due);
    }

    private static void BattleFigures(Fixture f)
    {
        f.MakeKnown(FigureRole.Kin);
        f.MakeKnown(FigureRole.Warlord);
        WorldParty p = f.Fall(1);
        Expect(p != null, "the mixed figures produced no survivor party");
        ChronicleEntry e = Survivors.ForParty(p);
        List<Figure> selected = e.figures.Select(Figures.ById).ToList();
        Expect(selected.Any(x => x.role == FigureRole.Kin), "the parent was not preferred over the merchant");
        Expect(selected.Any(x => x.role == FigureRole.Merchant), "the merchant was not selected with the parent");
        Expect(selected.All(x => x.role != FigureRole.Warlord), "the warlord joined the survivors");
        Expect(e.figures.Count == 2, "the mixed fixture did not select two people");
        Expect(selected.All(x => p.Passengers.Contains(x.pawn)), "a selected figure is not aboard");
    }

    private static string FledText(Figure parent, string home, Settlement refuge) =>
        "LW_KinFled".Translate(parent.pawn.Named("PARENT"), Invitations.KnownChild(parent.kinOfId).Named("CHILD"),
            home.Named("HOME"), refuge.Label.Named("REFUGE"));

    private static void ParentJoins(Fixture f)
    {
        f.MakeKnown(FigureRole.Kin);
        Figure parent = f.Known.Single();
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        int lostId = f.Town.ID, peopleId = f.People.loadID;
        string lost = f.Town.Label;
        PlanetTile tile = f.Town.Tile;
        f.MakeRefuge(f.People, tile);
        WorldParty p = f.Fall(1);
        Expect(p != null && p.Passengers.Contains(parent.pawn), "the parent did not set out");
        Settlement elsewhere = Kin.NearestOwnTown(tile, Territory.LayerOf(tile), lostId, f.People);
        Expect(elsewhere != null, "the parent's people have no other town for this case");
        Expect(!Said(FledText(parent, lost, elsewhere)), "a parent on the road was said to live elsewhere");
        Expect(parent.homeId == lostId && parent.homeName == lost, $"the parent on the road is of {parent.homeName}, not of {lost}");
        Figures.RepairLoadedLinks(comp); // what a reload on the road does
        ArriveAtDoor(f.Map, p);
        Expect(DoorText(p).Contains(lost) && DoorText(p).Contains(parent.name) && !DoorText(p).Contains(parent.RoleAt(lost)),
            "the door letter does not name the lost town and the parent, or says twice who the parent is: " + DoorText(p));
        Survivors.Choose(p.ID, SurvivorAnswer.Taken);
        Expect(parent.status == FigureStatus.Joined && parent.pawn.Spawned && parent.pawn.Map == f.Map, "the parent did not join the colony");
        PawnRoot root = Roots.Of(parent.pawn);
        Expect(root != null && root.settlementId == lostId && root.settlementName == lost && root.factionId == peopleId,
            $"the parent's root is {root?.settlementName ?? "missing"}, not {lost}");
        Expect(comp.chronicle.entries.Any(x => x.defName == nameof(LWChronicleDefOf.LW_FigureJoined)
            && x.figures?.Contains(parent.id) == true && x.text.Contains(lost)), "the joining does not name the parent's lost town");
        Figures.RepairLoadedLinks(comp);
        TownStory page = TownStory.Read(comp, tile);
        Expect(page != null && page.figures.Contains(parent) && page.colonists.Contains(parent.pawn),
            "the joined parent is not on the page of the lost town after a reload");
    }

    private static void ParentStaysBehind(Fixture f)
    {
        f.MakeKnown(FigureRole.Kin);
        Figure parent = f.Known.Single();
        string lost = f.Town.Label;
        f.MakeRefuge(f.People, f.Town.Tile);
        f.LaunchEmpty(); // one group is on the road already: no second one sets out
        Expect(f.Fall(1) == null, "a second group set out");
        var refuge = LivingWorldComponent.WorldObjectById(parent.homeId) as Settlement;
        Expect(refuge != null && refuge.Faction == f.People && parent.homeName == refuge.Label, "the parent found no other town of their people");
        Expect(Said(FledText(parent, lost, refuge)), "the escape of a parent who did not set out was not told");
    }

    private static void LodgerQuest(Fixture f, bool group)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        comp.refugees.Clear();
        comp.lastRefugeesTick = FactionState.Never;
        if (!group) f.LaunchEmpty();
        bool always = Refugees.TestAlways;
        try
        {
            Refugees.TestAlways = true;
            Expect(f.Fall(1) != null == group, "the fall did not set up the case");
        }
        finally { Refugees.TestAlways = always; }
        Expect(comp.refugees.Count == (group ? 0 : 1), $"{comp.refugees.Count} lodger quests wait after the fall (a group set out: {group})");
    }

    private static void HostileSurvivors(Fixture f)
    {
        WorldParty p = f.Fall(1);
        Expect(p != null, "the battle launched no survivor party for the hostile case");
        using var relations = new RelationPin();
        relations.Set(p.Faction, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
        ArriveAtDoor(f.Map, p);
        string enemies = "LW_Survivors_DoorHostile".Translate();
        Expect(DoorText(p).Contains(enemies), "the door letter does not say that their people are enemies: " + DoorText(p));
        Survivors.Choose(p.ID, SurvivorAnswer.Taken);
        Expect(p.Holding, "people of an enemy were let in");
        relations.Set(p.Faction, Faction.OfPlayer, FactionRelationKind.Neutral, 50);
        p.StepForTest();
        Expect(DoorText(p).Contains(enemies), "the door was checked again before the hour was over");
        p.holdCheckTick = Find.TickManager.TicksGame;
        p.StepForTest();
        Expect(p.Holding && !DoorText(p).Contains(enemies), "the hourly check did not see the peace");
    }

    /// <summary>The whole text stands among the live messages, split into lines as <see cref="MessageLines"/> does.</summary>
    private static bool Said(string text)
    {
        List<Message> live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
        return MessageLines.Split(text).All(line => live.Any(m => m.text == line.CapitalizeFirst()));
    }

    private static string Told(string key, string town, Settlement refuge = null) => refuge == null
        ? key.Translate(town.Named("TOWN")).Resolve()
        : key.Translate(town.Named("TOWN"), refuge.Label.Named("REFUGE")).Resolve();

    private static string DoorText(WorldParty p) => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_ArrivalHold>()
        .FirstOrDefault(l => l.partyId == p.ID)?.Text.Resolve().StripTags() ?? "";

    /// <summary>Runs the step while these are the only towns a group can choose from.</summary>
    private static void OnlyTowns(Action step, params Settlement[] towns)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        comp.spatial.Rebuild(towns.Select(t => t.GetComponent<CompSettlementLife>()).ToList());
        try { step(); }
        finally { comp.spatial.Rebuild(comp.activeSettlements); }
    }

    /// <summary>The party stands at the goal it chose itself and arrives there.</summary>
    private static void ArriveAtGoal(WorldParty p)
    {
        p.Tile = p.Destination.Tile;
        p.ResumeCrossing();
        ArriveMethod.Invoke(p, null);
    }

    private static Faction ForeignFaction(Fixture f, WorldParty p)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Faction foreign = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
            x != p.Faction && x != Faction.OfPlayer && !x.IsPlayer && FactionState.IsSimulated(x)
            && !x.defeated && !x.def.permanentEnemy && Diplomacy.ActiveWar(comp, p.Faction, x) == null
            && !NpcVisits.PairFull(comp, p.Faction, x));
        Expect(foreign != null, "SKIP no foreign people for a refuge");
        return foreign;
    }

    private static void RefugeReached(Fixture f)
    {
        WorldParty p = f.Fall(1);
        Expect(p != null, "the battle launched no survivor party for the refuge case");
        ChronicleEntry e = Survivors.ForParty(p);
        using var relations = new RelationPin();
        relations.Set(p.Faction, Faction.OfPlayer, FactionRelationKind.Neutral, 50);
        Faction foreign = ForeignFaction(f, p);
        relations.Set(p.Faction, foreign, FactionRelationKind.Ally, 100);
        Settlement refuge = f.MakeRefuge(foreign);
        List<Pawn> passengers = p.Passengers.ToList();
        ArriveAtDoor(f.Map, p);
        OnlyTowns(() => Survivors.Choose(p.ID, SurvivorAnswer.Refused), refuge);
        Expect(!p.Destroyed && !p.Holding && p.Destination == refuge, "the group sent on did not choose the refuge");
        Expect(NextStop.InspectLine(p) == null, "the movement view sends the survivors home after their refuge: " + NextStop.InspectLine(p));
        Expect(Said(Told("LW_Survivors_Onward", e.placeName, refuge)), "the walk to the refuge was not told");
        // An open order: the silver set aside for it is the old people's.
        const int price = 240;
        FactionState payer = LivingWorldComponent.Instance.StateFor(p.Faction);
        float treasury = payer.treasury;
        Figure ordering = Figures.ById(e.figures.First());
        (ordering.commissionDef, ordering.commissionCount, ordering.commissionPrice) = (ThingDefOf.MealSimple, 10, price);
        ordering.commissionDue = Find.TickManager.TicksGame + GenDate.TicksPerDay * Commissions.DueDays;
        ordering.commissionId = LivingWorldComponent.Instance.NextId();
        float returned;
        bool open;
        try
        {
            ArriveAtGoal(p);
            (returned, open) = (payer.treasury - treasury, ordering.commissionDef != null);
        }
        finally
        {
            payer.treasury = treasury;
            ordering.ClearCommission();
        }
        Expect(!open && Math.Abs(returned - price) < 1f, $"the order of a merchant who changed people: still open {open}, {returned:F0} of {price} silver went back to those who set it aside");
        Expect(p.Destroyed, "the group did not end its journey at the refuge");
        Expect(Said(Told("LW_Survivors_Arrived", e.placeName, refuge)), "the refuge was not told");
        foreach (int id in e.figures)
        {
            Figure known = Figures.ById(id);
            Expect(known != null, "a selected figure disappeared at the refuge");
            Expect(known.pawn.Faction == refuge.Faction && known.factionId == foreign.loadID, $"{known.name} did not belong to the refuge people");
            Expect(known.homeId == refuge.ID && known.homeName == refuge.Label, $"{known.name} kept the lost home");
        }
        foreach (Pawn pawn in passengers)
            Expect(!Find.WorldPawns.ForcefullyKeptPawns.Contains(pawn), "a passenger remained kept forever after the refuge handoff");
    }

    private static void RefugeFarFromTown(Fixture f)
    {
        WorldParty p = f.Fall(2);
        Expect(p != null, "the captured town launched no survivor party");
        ChronicleEntry e = Survivors.ForParty(p);
        PlanetTile colony = f.Map.Tile, lost = f.Town.Tile;
        float Tiles(PlanetTile a, PlanetTile b) => Find.WorldGrid.ApproxDistanceInTiles(a, b);
        float near = Tiles(colony, lost);
        Settlement refuge = f.MakeRefuge(p.Faction, where: t => Tiles(colony, t) <= Tuning.T.npcVisitorRange - 1f && Tiles(lost, t) > near * 2f + 1f);
        ArriveAtDoor(f.Map, p);
        OnlyTowns(() => Survivors.Choose(p.ID, SurvivorAnswer.Refused), refuge);
        Expect(!p.Destroyed && p.Destination == refuge,
            $"a refuge {Tiles(lost, refuge.Tile):F0} tiles from the captured town was refused, with the colony {near:F0} tiles from it: {(p.Destroyed ? "the group is gone" : "it goes to " + (p.Destination?.Label ?? "nowhere"))}");
        Expect(Said(Told("LW_Survivors_Onward", e.placeName, refuge)), "the walk to the far refuge was not told");
    }

    private static void OwnRefugeFirst(Fixture f)
    {
        WorldParty p = f.Fall(1);
        Expect(p != null, "the battle launched no survivor party for the refuge preference case");
        ChronicleEntry e = Survivors.ForParty(p);
        Faction foreign = ForeignFaction(f, p);
        using var relations = new RelationPin();
        relations.Set(p.Faction, foreign, FactionRelationKind.Ally, 100);
        f.MakeRefuge(foreign, f.Town.Tile);
        f.MakeRefuge(p.Faction, f.Town.Tile);
        Survivors.SendOnward(p, e, SurvivorAnswer.Refused);
        Expect(p.Destination is Settlement chosen && chosen.Faction == p.Faction,
            "the survivors did not prefer their own people's town");
    }

    private static void NoRefuge(Fixture f)
    {
        WorldParty p = f.Fall(1);
        Expect(p != null, "the battle launched no survivor party for the no-refuge case");
        ChronicleEntry e = Survivors.ForParty(p);
        Dictionary<int, int> expected = NearestHomes(e);
        ArriveAtDoor(f.Map, p);
        OnlyTowns(() => Survivors.Choose(p.ID, SurvivorAnswer.Refused));
        Expect(p.Destroyed, "a group without a refuge stayed on the map");
        Expect(Said(Told("LW_Survivors_Refused", e.placeName)), "sending the group away was not told");
        foreach (int id in e.figures)
            Expect(Figures.ById(id).homeId == expected[id], "the no-refuge home did not use the nearest-own-town rule");
    }

    private static Dictionary<int, int> NearestHomes(ChronicleEntry e) => e.figures.ToDictionary(id => id, id =>
        Kin.NearestOwnTown(e.tile, Territory.LayerOf(e.tile), e.worldObjectId, Figures.ById(id).pawn.Faction, requireOpen: true)?.ID ?? -1);

    private static void RefugeLost(Fixture f)
    {
        WorldParty p = f.Fall(1);
        Expect(p != null, "the battle launched no survivor party for the lost-refuge case");
        ChronicleEntry e = Survivors.ForParty(p);
        Settlement first = f.MakeRefuge(p.Faction), second = f.MakeRefuge(p.Faction);
        string lost = Told("LW_Survivors_Lost", e.placeName);
        ArriveAtDoor(f.Map, p);
        OnlyTowns(() => Survivors.Choose(p.ID, SurvivorAnswer.Refused), first);
        Expect(p.Destination == first, "the group sent on did not choose the first refuge");
        first.Destroy();
        OnlyTowns(() => p.StepForTest(), second);
        Expect(!p.Destroyed && p.Destination == second, "the group did not look for a second refuge after the first was lost");
        Expect(Said(Told("LW_Survivors_Onward", e.placeName, second)), "the walk to the second refuge was not told");
        Expect(!Said(lost), "the group was said to have scattered while it walked on");
        CompSettlementLife life = second.GetComponent<CompSettlementLife>();
        life.sickKind = SickKind.Plague;
        life.sickSince = SimClock.Now - 3 * GenDate.TicksPerDay;
        Dictionary<int, int> expected = NearestHomes(e);
        OnlyTowns(() => ArriveAtGoal(p));
        Expect(!Said(Told("LW_Survivors_Arrived", e.placeName, second)), "survivors entered a shut refuge");
        Sickness.Clear(life);
        Expect(p.Destroyed, "the group stayed on the map after the second refuge was lost");
        Expect(Said(lost), "the end of the group was not told");
        foreach (int id in e.figures)
            Expect(Figures.ById(id).homeId == expected[id], "the home after two lost refuges did not use the nearest-own-town rule");
    }

    private static void SwitchesOff(Fixture f)
    {
        WorldParty p = f.Fall(1);
        Expect(p != null, "the battle launched no survivor party for the switches-off case");
        ChronicleEntry e = Survivors.ForParty(p);
        ArriveAtDoor(f.Map, p);
        LivingWorldSettings settings = LivingWorldMod.Stored;
        bool figures = settings.figures, parties = settings.worldParties;
        try
        {
            settings.figures = settings.worldParties = false;
            p.StepForTest();
        }
        finally
        {
            settings.figures = figures;
            settings.worldParties = parties;
        }
        Expect(p.Destroyed && DoorText(p) == "", "switching both features off left the group or its letter");
        Expect(Said(Told("LW_Survivors_Off", e.placeName)), "switching both features off was silent");
    }

    private static void TwoAtMost(Fixture f)
    {
        WorldParty p = f.Fall(1);
        Expect(p != null, "four known people produced no survivor party");
        ChronicleEntry e = Survivors.ForParty(p);
        Expect(e.figures.Count == 2, "four known people did not select exactly two known survivors");
        Expect(p.Passengers.Count() <= 4, "the launch selected more than four people in all");
    }

    private static void SecondFall(Fixture f)
    {
        WorldParty first = Launch(f, razed: true);
        Expect(f.Launch(razed: false) == null, "a second survivor group launched while the first was on the road");
        if (!first.Destroyed) first.Disband();
        Expect(first.Destroyed, "the first party could not be cleared for the cooldown check");
        Expect(f.Launch(razed: false) == null, "a second fall launched inside the fifteen-day cooldown");
    }

    private static void RaidThenPeace(Fixture f)
    {
        using var relations = new RelationPin();
        relations.Set(f.People, Faction.OfPlayer, FactionRelationKind.Neutral, 50);
        Faction blocker = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
            x != f.People && x != Faction.OfPlayer && !x.IsPlayer && FactionState.IsSimulated(x)
            && !x.defeated && !x.def.permanentEnemy);
        Expect(blocker != null, "no faction is available to raid at the door");
        relations.Set(blocker, f.People, FactionRelationKind.Hostile, -80);
        relations.Set(blocker, Faction.OfPlayer, FactionRelationKind.Hostile, -80);
        WorldParty p = f.Fall(1);
        Expect(p != null, "the battle launched no survivor party");
        Lord lord = MakeLord(f, blocker);
        foreach (Map map in Find.Maps) map.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, blocker);
        ArriveAtDoor(f.Map, p);
        Expect(GenHostility.AnyHostileActiveThreatToPlayer(f.Map), "the staged assault is not an active threat");
        Expect(DoorText(p).Contains("LW_Survivors_DoorRaid".Translate()), "the raid did not hold the door letter: " + DoorText(p));
        Survivors.Choose(p.ID, SurvivorAnswer.Taken);
        Expect(p.Holding, "the active raid allowed the survivors to enter");
        relations.Set(blocker, f.People, FactionRelationKind.Neutral, 50);
        relations.Set(blocker, Faction.OfPlayer, FactionRelationKind.Neutral, 0);
        foreach (Map map in Find.Maps) map.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, blocker);
        Expect(!GenHostility.AnyHostileActiveThreatToPlayer(f.Map), "the staged raid remained hostile after peace");
        Expect(!ArrivalHolds.Blocked(f.Map, f.People, out _), "the peaceful door is still blocked");
        Survivors.Choose(p.ID, SurvivorAnswer.Taken);
        foreach (Figure known in f.Known)
        {
            Expect(known.pawn.Faction == Faction.OfPlayer, $"{known.name} did not join after peace");
            Expect(known.pawn.Spawned && known.pawn.Map == f.Map, $"{known.name} did not enter the colony after peace");
        }
        Expect(lord != null, "the staged raid lord disappeared");
    }

    private static Lord MakeLord(Fixture f, Faction faction)
    {
        Pawn pawn = TestPeople.New(faction.RandomPawnKind(), faction);
        f.CreatedPawns.Add(pawn);
        GenSpawn.Spawn(pawn, SpawnCell(f.Map), f.Map);
        Lord lord = LordMaker.MakeNewLord(faction,
            new LordJob_AssaultColony(faction, canKidnap: false, canTimeoutOrFlee: true), f.Map, new List<Pawn> { pawn });
        f.CreatedLords.Add(lord);
        return lord;
    }

    private static IntVec3 SpawnCell(Map map)
    {
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(map.Center, 12, true))
            if (cell.Standable(map) && !cell.Fogged(map) && cell.GetItemCount(map) == 0 && cell.GetEdifice(map) == null)
                return cell;
        throw new InvalidOperationException("no clear cell for a test thing");
    }

    private static void SpawnMeals(Fixture f, int count)
    {
        Expect(count > 0, "the door group is empty");
        Thing meal = ThingMaker.MakeThing(ThingDefOf.MealSimple);
        meal.stackCount = count;
        GenSpawn.Spawn(meal, SpawnCell(f.Map), f.Map);
        meal.SetForbidden(false, false);
        f.Meals.Add(meal);
    }

    private static void StageRoad()
    {
        if (AutoTest.LoadSaveName != null || staged) return;
        Fixture f = null;
        try
        {
            f = new Fixture(knownCount: 1);
            WorldParty p = Launch(f, razed: true);
            Expect(p.Passengers.Any(x => x.thingIDNumber == f.Known[0].pawn.thingIDNumber), "the known person was not aboard for the road save");
            stagedPartyId = p.ID;
            stagedKnownPawnId = f.Known[0].pawn.thingIDNumber;
            staged = true;
        }
        catch (Exception e)
        {
            f?.Dispose();
            Problems.Add("survivors road staging: " + e.Message);
            Log.Message($"[LivingWorld:test] survivors road staging: FAIL {e.Message}");
        }
    }

    private static void AfterRoadReload()
    {
        if (AutoTest.LoadSaveName != null)
        {
            oldSaveLoaded = true;
            return;
        }
        if (!staged) return;
        try
        {
            using (new SettingsPin())
            {
                WorldParty p = WorldParty.All.FirstOrDefault(x => x.ID == stagedPartyId && Survivors.Is(x));
                Expect(p != null, "the road party did not survive the reload");
                Expect(LivingWorldComponent.Instance.survivorParty == p, "the road party was not indexed on reload");
                ChronicleEntry e = Survivors.ForParty(p);
                Expect(e != null && e.figures != null && e.figures.Count > 0,
                    "the road chronicle link did not survive");
                Map map = Neighbourhood.Home;
                Expect(map != null, "no colony map after the road reload");
                ArriveAtDoor(map, p);
                Expect(Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_ArrivalHold>().Any(l => l.partyId == p.ID),
                    "the door letter did not survive the road reload");
                GameDataSaveLoader.SaveGame(DoorSlot);
                AutoTest.SecondLoadName = DoorSlot;
            }
        }
        catch (Exception e)
        {
            Problems.Add("survivors road reload: " + e.Message);
            Log.Message($"[LivingWorld:test] survivors road reload: FAIL {e.Message}");
        }
    }

    private static void AfterDoorReload()
    {
        if (AutoTest.SecondLoadName != DoorSlot) return;
        try
        {
            using (new SettingsPin())
            {
                WorldParty p = WorldParty.All.FirstOrDefault(x => x.ID == stagedPartyId && Survivors.Is(x));
                Expect(p != null, "the door party did not survive the second load");
                Expect(p.holdState == ArrivalHold.Waiting && Survivors.CanChoose(p), "the door state did not survive the second load");
                Pawn known = p.Passengers.FirstOrDefault(x => x.thingIDNumber == stagedKnownPawnId);
                Expect(known != null, "the known person was lost at the door reload");
                int knownId = known.thingIDNumber;
                Expect(Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_ArrivalHold>().Any(l => l.partyId == p.ID),
                    "the door letter did not survive the second load");
                LivingWorldMod.PrepareForRemoval();
                Expect(!WorldParty.All.Any(Survivors.Is), "removal left a survivor party");
                Expect(!Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_ArrivalHold>().Any(l => l.partyId == p.ID),
                    "removal left the door letter");
                Expect(Find.WorldPawns.AllPawnsAliveOrDead.Any(x => x.thingIDNumber == knownId && !x.Destroyed),
                    "removal did not leave the known person as a plain world pawn");
                doorChecked = true;
            }
        }
        catch (Exception e)
        {
            Problems.Add("survivors door reload/removal: " + e.Message);
            Log.Message($"[LivingWorld:test] survivors door reload/removal: FAIL {e.Message}");
        }
        finally
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp?.preparedForRemoval == true) LivingWorldMod.ReEnable(comp);
        }
    }

    private static IEnumerable<string> Checks()
    {
        if (AutoTest.Plan != Plan) yield break;
        if (AutoTest.LoadSaveName != null)
        {
            if (!oldSaveChecked || !oldSaveLoaded) yield return "survivors old save did not complete both load checks";
        }
        else
        {
            if (casesAttempted == 0) yield return "survivors cases never ran";
            if (!doorChecked) yield return "survivors door reload/removal did not complete";
        }
        foreach (string problem in Problems) yield return problem;
    }

    internal sealed class SettingsPin : IDisposable
    {
        private readonly LivingWorldSettings settings = LivingWorldMod.Stored;
        private readonly (bool figures, bool parties, int cap, bool conquest) old;

        internal SettingsPin()
        {
            old = (settings.figures, settings.worldParties, settings.maxParties, settings.allowConquest);
            settings.figures = settings.worldParties = true;
            settings.maxParties = Math.Max(settings.maxParties, 300);
            settings.allowConquest = true;
        }

        public void Dispose()
        {
            (settings.figures, settings.worldParties, settings.maxParties, settings.allowConquest) = old;
        }
    }

    private sealed class RelationPin : IDisposable
    {
        private readonly List<(Faction a, Faction b, FactionRelationKind kind, int goodwill)> saved = new();

        internal void Set(Faction a, Faction b, FactionRelationKind kind, int goodwill)
        {
            foreach ((Faction x, Faction y) in new[] { (a, b), (b, a) })
            {
                FactionRelation relation = x.RelationWith(y);
                Expect(relation != null, "a fixture faction has no relation");
                saved.Add((x, y, relation.kind, relation.baseGoodwill));
                relation.kind = kind;
                relation.baseGoodwill = goodwill;
            }
        }

        public void Dispose()
        {
            for (int i = saved.Count - 1; i >= 0; i--)
            {
                var row = saved[i];
                FactionRelation relation = row.a.RelationWith(row.b);
                if (relation == null) continue;
                relation.kind = row.kind;
                relation.baseGoodwill = row.goodwill;
            }
            saved.Clear();
        }
    }

    internal sealed class Fixture : IDisposable
    {
        private readonly LivingWorldComponent comp = LivingWorldComponent.Instance;
        private readonly List<Figure> figuresBefore;
        private readonly ChronicleLog.State chronicle;
        private readonly List<PawnRoot> rootsBefore;
        private readonly List<PendingRefugees> refugeesBefore;
        private readonly int refugeesTickBefore;
        private readonly List<Pawn> createdPawns = new();
        private readonly List<Lord> createdLords = new();
        private readonly List<Thing> meals = new();
        private readonly List<WorldParty> parties = new();
        private readonly List<Settlement> extraTowns = new();
        private readonly List<Faction> createdFactions = new();
        private bool disposed;
        private int createdTownId = -1;
        private PlanetTile createdTownTile = PlanetTile.Invalid;
        private HashSet<int> worldObjectsBefore;
        private Faction people;

        internal Map Map { get; }
        internal CompSettlementLife Life { get; private set; }
        internal Settlement Town => Life.Settlement;
        internal Faction People => people;
        internal Faction Attacker { get; private set; }
        internal List<Figure> Known { get; } = new();
        internal List<Pawn> CreatedPawns => createdPawns;
        internal List<Lord> CreatedLords => createdLords;
        internal List<Thing> Meals => meals;

        internal Fixture(int knownCount, bool realFall = false, bool lastTown = false)
        {
            Map = Neighbourhood.Home ?? Find.AnyPlayerHomeMap;
            Expect(Map?.Parent is Settlement colony && colony.Faction?.IsPlayer == true, "SKIP no player home settlement");
            figuresBefore = comp.figures.ToList();
            chronicle = comp.chronicle.Snapshot();
            rootsBefore = comp.roots.ToList();
            refugeesBefore = comp.refugees.ToList();
            refugeesTickBefore = comp.lastRefugeesTick;
            worldObjectsBefore = Find.WorldObjects.AllWorldObjects.Select(o => o.ID).ToHashSet();
            try
            {
                if (realFall) MakeBattleTown(lastTown);
                else SelectExistingTown(lastTown);
                for (int i = 0; i < knownCount; i++) MakeKnown();
            }
            catch { Dispose(); throw; }
        }

        private void SelectExistingTown(bool lastTown = false)
        {
            Life = comp.activeSettlements.FirstOrDefault(life =>
                life != null && life.Active && life.Settlement != null && life.Settlement.HasName
                && life.Settlement.Faction != null && !life.Settlement.Faction.IsPlayer
                && !life.Settlement.Faction.defeated && !life.Settlement.Faction.def.permanentEnemy
                && !life.Settlement.Faction.HostileTo(Faction.OfPlayer)
                && Diplomacy.ActiveWar(comp, life.Settlement.Faction, Faction.OfPlayer) == null
                && life.Settlement.Tile.Valid && Map.Tile.Valid
                && Find.WorldReachability.CanReach(Map.Tile, life.Settlement.Tile)
                && Find.WorldGrid.ApproxDistanceInTiles(Map.Tile, life.Settlement.Tile)
                    <= Neighbourhood.RadiusNoStore(Map.Tile, 40f)
                && (!lastTown || SettlementOps.SettlementCount(life.Settlement.Faction) == 1 && SettlementOps.CanFall(life.Settlement))
                && !comp.figures.Any(f => f.homeId == life.Settlement.ID && f.factionId == life.Settlement.Faction.loadID));
            Expect(Life != null, "SKIP no reachable fallen-town fixture without an existing figure");
            people = Life.Settlement.Faction;
            Attacker = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f =>
                f != People && !f.IsPlayer && FactionState.IsSimulated(f) && !f.defeated);
            Expect(Attacker != null, "SKIP no attacker faction for the fixture");
        }

        private void MakeBattleTown(bool lastTown = false)
        {
            if (lastTown)
            {
                Faction faction = MakeTemporaryFaction();
                var lastTiles = new List<PlanetTile>();
                Territory.PassableWithin(Map.Tile, 24, lastTiles);
                foreach (PlanetTile tile in lastTiles)
                {
                    if (!BattleTile(tile)) continue;
                    Settlement town;
                    Rand.PushState(0x53555648);
                    try { town = SettlementOps.Found(faction, tile, 70f); }
                    finally { Rand.PopState(); }
                    if (town == null) continue;
                    createdTownId = town.ID;
                    createdTownTile = tile;
                    comp.RebuildIndexes(seedMissing: false);
                    Life = town.GetComponent<CompSettlementLife>();
                    people = faction;
                    Attacker = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f =>
                        f != people && f != Faction.OfPlayer && !f.IsPlayer && FactionState.IsSimulated(f)
                        && !f.defeated && !Tributaries.IsClient(f));
                    if (Life?.Active == true && Life.Settlement.HasName && Attacker != null
                        && SettlementOps.CanFall(town) && SettlementOps.SettlementCount(people) == 1) return;
                    DestroyCreatedTown();
                }
                Expect(false, "SKIP no disposable last-town battle fixture");
                return;
            }
            var tiles = new List<PlanetTile>();
            Territory.PassableWithin(Map.Tile, 24, tiles);
            foreach (PlanetTile tile in tiles)
            {
                if (!BattleTile(tile)) continue;
                foreach (Faction candidate in Find.FactionManager.AllFactionsListForReading)
                {
                    if (!BattlePeople(candidate)) continue;
                    Settlement town;
                    Rand.PushState(0x53555646);
                    try { town = SettlementOps.Found(candidate, tile, 70f); }
                    finally { Rand.PopState(); }
                    if (town == null) continue;
                    createdTownId = town.ID;
                    createdTownTile = tile;
                    comp.RebuildIndexes(seedMissing: false);
                    Life = town.GetComponent<CompSettlementLife>();
                    if (Life?.Active == true && Life.Settlement.HasName && SettlementOps.CanFall(town)
                        && SettlementOps.SettlementCount(candidate) > 1)
                    {
                        people = candidate;
                        Attacker = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f =>
                            f != people && f != Faction.OfPlayer && !f.IsPlayer && FactionState.IsSimulated(f)
                            && !f.defeated && !Tributaries.IsClient(f));
                        if (Attacker != null) return;
                    }
                    DestroyCreatedTown();
                }
            }
            Expect(false, "SKIP no disposable battle town and attacker");
        }

        private Faction MakeTemporaryFaction()
        {
            FactionDef def = Find.FactionManager.AllFactionsListForReading.Select(x => x.def)
                .FirstOrDefault(d => d != null && d.humanlikeFaction && !d.isPlayer && !d.hidden && !d.permanentEnemy
                    && (d.basicMemberKind != null || d.pawnGroupMakers != null && d.pawnGroupMakers.Count > 0));
            Expect(def != null, "SKIP no faction kind for a disposable last town");
            Faction faction = Rebellion.CreateFaction(def);
            Expect(faction != null, "could not make a temporary faction");
            foreach (Faction other in Find.FactionManager.AllFactionsListForReading.ToList())
                if (other != faction) faction.TryMakeInitialRelationsWith(other);
            createdFactions.Add(faction);
            return faction;
        }

        private bool BattlePeople(Faction f) => f != null && f != Faction.OfPlayer && !f.IsPlayer
            && FactionState.IsSimulated(f) && !f.defeated && !f.def.permanentEnemy
            && !f.HostileTo(Faction.OfPlayer) && Diplomacy.ActiveWar(comp, f, Faction.OfPlayer) == null
            && SettlementOps.SettlementCount(f) > 0;

        private bool BattleTile(PlanetTile tile, PlanetTile? center = null)
        {
            PlanetTile at = center ?? Map.Tile;
            if (!tile.Valid || tile.Layer != at.Layer || tile == at) return false;
            float distance = Find.WorldGrid.ApproxDistanceInTiles(at, tile);
            return distance >= 3f && distance <= 40f
                && !Find.WorldObjects.AnyWorldObjectAt(tile) && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(tile)
                && TileFinder.IsValidTileForNewSettlement(tile) && Find.WorldReachability.CanReach(at, tile);
        }

        private void DropCreatedFactions()
        {
            if (createdFactions.Count == 0) return;
            var ids = createdFactions.Select(f => f.loadID).ToHashSet();
            foreach (Faction faction in createdFactions)
            {
                if (faction == null) continue;
                Pawn leader = faction.leader;
                List<Ideo> ideos = faction.ideos?.AllIdeos?.ToList();
                faction.temporary = true;
                AccessTools.Method(typeof(FactionManager), "Remove", new[] { typeof(Faction) })?.Invoke(Find.FactionManager, new object[] { faction });
                if (leader != null && Find.WorldPawns.Contains(leader)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(leader);
                if (ideos != null)
                    foreach (Ideo ideo in ideos)
                        if (Find.IdeoManager.IdeosListForReading.Contains(ideo) && ideo != Faction.OfPlayer.ideos?.PrimaryIdeo
                            && !Find.FactionManager.AllFactionsListForReading.Any(o => o.ideos != null && o.ideos.AllIdeos.Contains(ideo)))
                            Find.IdeoManager.Remove(ideo);
            }
            createdFactions.Clear();
            comp.factionStates.RemoveAll(fs => ids.Contains(fs.factionId));
            Faiths.TestInvalidate();
            comp.RebuildIndexes(seedMissing: false);
        }

        private void DestroyCreatedTown()
        {
            if (createdTownId >= 0)
            {
                Settlement town = Find.WorldObjects.Settlements.FirstOrDefault(s => s.ID == createdTownId);
                if (town != null && !town.Destroyed) town.Destroy();
            }
            foreach (Settlement town in extraTowns)
                if (!town.Destroyed) town.Destroy();
            if (createdTownTile.Valid)
                foreach (DestroyedSettlement ruin in Find.WorldObjects.AllWorldObjects.OfType<DestroyedSettlement>().ToList())
                    if (!worldObjectsBefore.Contains(ruin.ID) && ruin.Tile == createdTownTile && !ruin.Destroyed) ruin.Destroy();
            foreach (DestroyedSettlement ruin in Find.WorldObjects.AllWorldObjects.OfType<DestroyedSettlement>().ToList())
                if (!worldObjectsBefore.Contains(ruin.ID) && !ruin.Destroyed) ruin.Destroy();
            createdTownId = -1;
            createdTownTile = PlanetTile.Invalid;
            comp.RebuildIndexes(seedMissing: false);
        }

        internal Settlement MakeRefuge(Faction faction, PlanetTile? near = null, Predicate<PlanetTile> where = null)
        {
            Expect(faction != null, "no people for a disposable refuge");
            PlanetTile center = near ?? Map.Tile;
            var tiles = new List<PlanetTile>();
            Territory.PassableWithin(center, near == null ? 24 : 12, tiles);
            foreach (PlanetTile tile in tiles)
            {
                if (!BattleTile(tile, center) || where?.Invoke(tile) == false) continue;
                Settlement town;
                Rand.PushState(0x53555647);
                try { town = SettlementOps.Found(faction, tile, 70f); }
                finally { Rand.PopState(); }
                if (town == null) continue;
                extraTowns.Add(town);
                comp.RebuildIndexes(seedMissing: false);
                return town;
            }
            Expect(false, "SKIP no disposable refuge tile");
            return null;
        }

        internal void MakeKnown(FigureRole role = FigureRole.Merchant)
        {
            using var settings = new SettingsPin();
            PawnKindDef kind = People.def.basicMemberKind ?? People.RandomPawnKind();
            Pawn pawn = TestPeople.New(kind, People, 40f);
            if (pawn == null) return;
            createdPawns.Add(pawn);
            if (pawn.Faction != People)
            {
                pawn.Destroy(DestroyMode.Vanish);
                return;
            }
            Find.WorldPawns.PassToWorld(pawn);
            Figure figure = Figures.Register(pawn, role, Town);
            if (figure == null) return;
            if (role == FigureRole.Kin) MakeChildFor(figure);
            figure.visits = role == FigureRole.Warlord ? 5 : 1;
            figure.tradedSilver = role == FigureRole.Warlord ? 1000f : 10f;
            figure.status = FigureStatus.Active;
            Known.Add(figure);
        }

        private void MakeChildFor(Figure figure)
        {
            PawnKindDef kind = Faction.OfPlayer.def.basicMemberKind ?? Faction.OfPlayer.RandomPawnKind();
            Pawn child = TestPeople.New(kind, Faction.OfPlayer);
            Expect(child != null, "could not make the colonist for a kin figure");
            createdPawns.Add(child);
            GenSpawn.Spawn(child, SpawnCell(Map), Map);
            figure.kinOfId = child.thingIDNumber;
        }

        internal WorldParty LaunchEmpty()
        {
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Survivors, People, Town, Map.Parent);
            Expect(p != null, "could not launch an empty survivor party");
            TrackParty(p);
            return p;
        }

        internal WorldParty Launch(bool razed, Faction attacker = null)
        {
            var before = WorldParty.All.Select(p => p.ID).ToHashSet();
            List<int> known = Survivors.SnapshotKnown(Town, People);
            using (new SettingsPin())
                Survivors.Notify_SettlementFell(Town, attacker ?? Attacker, People, razed, known);
            WorldParty p = WorldParty.All.FirstOrDefault(x => Survivors.Is(x) && !before.Contains(x.ID));
            if (p != null) TrackParty(p);
            return p;
        }

        internal WorldParty Fall(int testFall)
        {
            var before = WorldParty.All.Select(p => p.ID).ToHashSet();
            int? oldFall = Battle.TestFall;
            bool oldNoFall = Battle.TestNoFall, oldAlways = Kin.TestAlways;
            bool? oldDies = Kin.TestDies;
            try
            {
                using (new SettingsPin())
                using (var relations = new RelationPin())
                {
                    relations.Set(People, Faction.OfPlayer, FactionRelationKind.Neutral, 50);
                    Battle.TestNoFall = false;
                    Battle.TestFall = testFall;
                    Kin.TestAlways = false;
                    Kin.TestDies = false;
                    BattleResult result = AuditFChecks.HostileBattle(Attacker, null, Life, 1e6f);
                    Expect(result.razed == (testFall == 1) && result.captured == (testFall == 2),
                        $"Battle.Resolve did not force fall {testFall}: won={result.attackerWon}, razed={result.razed}, captured={result.captured}");
                }
            }
            finally
            {
                Battle.TestFall = oldFall;
                Battle.TestNoFall = oldNoFall;
                Kin.TestAlways = oldAlways;
                Kin.TestDies = oldDies;
            }
            WorldParty p = WorldParty.All.FirstOrDefault(x => Survivors.Is(x) && !before.Contains(x.ID));
            if (p != null) TrackParty(p);
            return p;
        }

        internal void TrackParty(WorldParty p)
        {
            parties.Add(p);
            foreach (Pawn pawn in p.Passengers)
                if (!createdPawns.Contains(pawn)) createdPawns.Add(pawn);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (WorldParty p in parties)
                if (!p.Destroyed) p.Disband();
            foreach (Lord lord in createdLords)
                if (Map.lordManager.lords.Contains(lord)) Map.lordManager.RemoveLord(lord);
            foreach (Thing meal in meals)
                if (!meal.Destroyed) meal.Destroy(DestroyMode.Vanish);
            foreach (Pawn pawn in createdPawns)
            {
                if (pawn == null || pawn.Destroyed) continue;
                if (pawn.Spawned) pawn.DeSpawn();
                if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
                if (!pawn.Destroyed) pawn.Destroy(DestroyMode.Vanish);
            }
            if (createdTownId >= 0 || createdTownTile.Valid || extraTowns.Count > 0) DestroyCreatedTown();
            DropCreatedFactions();
            comp.figures.Clear();
            comp.figures.AddRange(figuresBefore);
            comp.roots.Clear();
            comp.roots.AddRange(rootsBefore);
            comp.refugees.Clear();
            comp.refugees.AddRange(refugeesBefore);
            comp.lastRefugeesTick = refugeesTickBefore;
            comp.chronicle.Restore(chronicle);
        }
    }
}
