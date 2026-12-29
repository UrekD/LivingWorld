using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

internal static partial class SilentTownChecks
{
    private static void HostChecks(CompSettlementLife town)
    {
        var faction = town.Settlement.Faction;
        var entry = DefDatabase<EntityCodexEntryDef>.GetNamed("Metalhorror");
        bool known = entry.Discovered;
        var signs = Find.Anomaly.emergedBiosignatures.ToArray();
        SeedMeals(town, 5);
        try
        {
            foreach (var (size, carriers, expected) in new[] { (1, 4, 0), (1, 5, 1), (3, 5, 1), (8, 12, 1), (3, 0, 0) })
            {
                town.grey = carriers;
                var origin = new IncidentContext { kind = ContextKind.Visit, factionId = faction.loadID,
                    originId = town.Settlement.ID, originName = town.Settlement.Label, createdTicks = SimClock.Now };
                DrugTradeChecks.WithGroup(town, size, origin, lord =>
                {
                    var people = lord.ownedPawns;
                    var ctx = Bridge.ContextOf(lord);
                    GreyHosts.Tick(World, SimClock.Now);
                    Check(ctx != null && !people.Any(MetalhorrorUtility.IsInfected), "host before the trader was chosen");
                    if (size > 1) people[0].mindState.wantsToTradeWithColony = true;
                    GreyHosts.Tick(World, SimClock.Now + 1);
                    GreyHosts.Tick(World, SimClock.Now + 2);
                    var hosts = people.Where(MetalhorrorUtility.IsInfected).ToList();
                    Check(hosts.Count == expected && (size == 1 || !hosts.Contains(people[0])),
                        $"{carriers} carriers, {hosts.Count} hosts among {size} including the trader");
                    foreach (var host in hosts)
                    {
                        var implant = host.health.hediffSet.GetFirstHediff<Hediff_MetalhorrorImplant>();
                        Check(!implant.Visible && implant.ImplantSource.GetSourceDesc().Contains(town.Settlement.Label),
                            "arrival exposed the implant or forgot its town");
                    }
                    if (size == 8) Spared(lord, people[7]);
                });
            }
            town.grey = 5;
            foreach (bool infected in new[] { false, true })
            {
                var raid = new IncidentContext { kind = ContextKind.Raid, partyId = World.NextId(), factionId = faction.loadID,
                    originId = town.Settlement.ID, originName = town.Settlement.Label, createdTicks = SimClock.Now };
                DrugTradeChecks.WithGroup(town, 3, raid, first =>
                    DrugTradeChecks.WithGroup(town, 3, raid, second =>
                    {
                        if (infected) MetalhorrorUtility.Infect(first.ownedPawns[0], null, descResolved: raid.originName);
                        GreyHosts.Tick(World, SimClock.Now + 1);
                        Check(first.ownedPawns.Concat(second.ownedPawns).Count(MetalhorrorUtility.IsInfected) == 1,
                            "a split raid brought multiple hosts or none");
                    }));
            }
            SurvivorHosts(town);
            Check(entry.Discovered == known && signs.SequenceEqual(Find.Anomaly.emergedBiosignatures),
                "hidden arrivals changed discovery");
        }
        finally { TaintedFood.Clear(town); }
    }

    private static void Spared(Lord lord, Pawn pawn)
    {
        var f = pawn.Faction;
        Pawn ruler = f.leader;
        var wards = World.lw_ward;
        var figure = new Figure { id = -5, pawn = pawn, role = FigureRole.Traveller };
        var courier = new WorldParty { def = LWPartyDefOf.LW_Party };
        courier.courier = new CourierLoad(courier) { stage = TripStage.Collecting };
        courier.courier.roster.Add(pawn.thingIDNumber);
        var making = AccessTools.Field(typeof(Mourners), "making");
        var prior = making.GetValue(null);
        void Guard(string role) => Check(!GreyHosts.Eligible(pawn), "host was " + role);
        try
        {
            Check(GreyHosts.Eligible(pawn), "no ordinary visitor for the spared list");
            f.leader = pawn;
            Guard("the ruler");
            f.leader = ruler;
            World.figures.Add(figure);
            Guard("a figure");
            World.figures.Remove(figure);
            World.lw_ward = new() { new WardRecord { pawn = pawn, state = WardState.Coming } };
            Guard("a guest heir");
            World.lw_ward = wards;
            pawn.mindState.hasQuest = true;
            Guard("a visitor with a quest");
            pawn.mindState.hasQuest = false;
            pawn.questTags = new() { "OtherModQuest" };
            Guard("a quest pawn");
            pawn.questTags = null;
            Couriers.Track(courier);
            Guard("a courier");
            Couriers.Untrack(courier);
            AccessTools.Method(typeof(HospitalRoster), "Add").Invoke(null, new object[] { pawn });
            Guard("a Hospital patient");
            AccessTools.Method(typeof(HospitalRoster), "Remove").Invoke(null, new object[] { pawn });
            making.SetValue(null, lord.LordJob);
            var ctx = Bridge.ContextOf(lord);
            GreyHosts.Arriving(lord, ctx);
            Check(ctx.greyDue == -1, "mourners queued for an implant");
            var records = Traverse.Create(pawn.records).Field("records").GetValue<DefMap<RecordDef, float>>();
            records[RecordDefOf.TimeAsColonistOrColonyAnimal] = 100;
            Guard("a former colonist");
            if (ModsConfig.BiotechActive)
            {
                Pawn child = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, f,
                    forceGenerateNewPawn: true, canGeneratePawnRelations: false, developmentalStages: DevelopmentalStage.Child));
                try { Check(!GreyHosts.Eligible(child), "child could be a host"); }
                finally { child.Destroy(); }
            }
        }
        finally
        {
            making.SetValue(null, prior);
            f.leader = ruler;
            World.lw_ward = wards;
            World.figures.Remove(figure);
            Couriers.Untrack(courier);
        }
    }

    private static void SurvivorHosts(CompSettlementLife s)
    {
        var town = s.Settlement;
        var people = town.Faction;
        var group = WorldParty.Launch(LWPartyDefOf.LW_Survivors, people, town, Neighbourhood.Home.Parent);
        var story = new ChronicleEntry { placeName = town.Label };
        var known = new Figure { id = -6, role = FigureRole.Traveller };
        try
        {
            void Board() => Check(group.Board(TestPeople.New(people.def.basicMemberKind ?? people.RandomPawnKind(), people)),
                "survivor could not board");
            Board();
            Board();
            known.pawn = group.Passengers.First();
            World.figures.Add(known);
            group.greySurvivors = true;
            GreyHosts.AtDoor(group, story);
            Check(!group.Passengers.Any(MetalhorrorUtility.IsInfected), "host among two survivors");
            Board();
            GreyHosts.AtDoor(group, story);
            Check(!group.Passengers.Any(MetalhorrorUtility.IsInfected), "host among plague survivors");
            group.greySurvivors = true;
            GreyHosts.AtDoor(group, story);
            GreyHosts.AtDoor(group, story);
            Check(!group.greySurvivors && group.Passengers.Count(MetalhorrorUtility.IsInfected) == 1
                && !MetalhorrorUtility.IsInfected(known.pawn), "wrong host among three survivors");
        }
        finally
        {
            World.figures.Remove(known);
            group.Disband();
        }
    }
}
