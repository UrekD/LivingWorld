using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class BridgeChecks
{
    // At the end, after accounting for the scripted visits. The same eligible group and the
    // same winning draw must give different answers on opposite sides of the goodwill threshold.
    private static IEnumerable<string> RulerRolls()
    {
        var problems = new List<string>();
        Map map = Find.AnyPlayerHomeMap;
        FactionState fs = LivingWorldComponent.Instance.livingStates.FirstOrDefault(s => s.faction is { HasGoodwill: true, leader: { Dead: false, Spawned: false } ruler } f
            && !f.def.permanentEnemy && !f.HostileTo(Faction.OfPlayer) && Find.WorldPawns.Contains(ruler)
            && !Find.QuestManager.IsReservedByAnyQuest(ruler) && SettlementOps.CapitalOf(f) != null
            && Find.GoodwillSituationManager.GetMaxGoodwill(f) >= 60);
        if (fs == null || map == null) return new[] { "ruler odds: need a colony and a free ruler with a capital" };
        Faction people = fs.faction;
        Settlement capital = SettlementOps.CapitalOf(people);
        Pawn leader = people.leader;
        var standing = new CommissionChecks.Standing(people);
        var archive = new CommissionChecks.SuccessionArchive();
        bool forced = Figures.TestForceRulerVisit;
        int previous = fs.lastRulerVisitTick, visits = Figures.StatRulerVisits;
        float treasury = fs.treasury;
        Pawn guest = null;
        Lord lord = null;
        Rand.PushState(3723);
        try
        {
            Figures.TestForceRulerVisit = false;
            fs.lastRulerVisitTick = FactionState.Never;
            fs.treasury = 5000;
            guest = TestPeople.New(people.RandomPawnKind(), people, 30f);
            GenSpawn.Spawn(guest, CellFinder.RandomClosewalkCellNear(map.Center, map, 12), map);
            guest.mindState.wantsToTradeWithColony = false;
            // No home town: otherwise a known traveller (or the ruler) takes the guest's place before the first roll.
            IncidentContext scope = Bridge.Scope;
            Bridge.Scope = new IncidentContext { kind = ContextKind.Visit, factionId = people.loadID, createdTicks = Find.TickManager.TicksGame };
            try { lord = LordMaker.MakeNewLord(people, new LordJob_VisitColony(people, guest.Position), map, new[] { guest }); }
            finally { Bridge.Scope = scope; }
            var method = AccessTools.DeclaredMethod(typeof(Figures), "RulerVisits");
            int below = VisitSeed(0.299f, 0.3f), above = VisitSeed(0.3f, 0.301f);
            void Roll(int goodwill, int seed, bool expected)
            {
                standing.Force(FactionRelationKind.Neutral, goodwill);
                if (people.PlayerGoodwill != goodwill || !guest.Spawned || guest.GetLord() != lord || leader.Spawned)
                    throw new InvalidOperationException($"invalid visitor setup at +{goodwill}: goodwill {people.PlayerGoodwill}, guest {guest.kindDef.defName} spawned {guest.Spawned} in the group {guest.GetLord() == lord}, ruler on a map {leader.Spawned}");
                Rand.PushState(seed);
                try
                {
                    bool came = (bool)method.Invoke(null, new object[] { lord, capital });
                    if (came != expected || leader.Spawned != expected || Figures.StatRulerVisits != visits + (expected ? 1 : 0)
                        || fs.lastRulerVisitTick != (expected ? Find.TickManager.TicksGame : FactionState.Never))
                        problems.Add($"ruler odds: +{goodwill}, seed {seed}, expected visit={expected}, got {came}");
                }
                finally { Rand.PopState(); }
            }

            Roll(59, below, false);
            Roll(60, above, false);
            Roll(60, below, true);
            if (leader.GetLord() != lord || !lord.ownedPawns.Contains(leader) || lord.ownedPawns.Contains(guest))
                problems.Add("ruler odds: no actual leader in the visiting group");
            bool poor = Environment.GetEnvironmentVariable("LIVINGWORLD_STAGE_GIFT_VISIT") == "1";
            if (!poor && !Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_RulerAudience>().Any(l => l.ruler == leader && l.faction == people))
                problems.Add("ruler odds: no proposal at +60");
        }
        catch (Exception e) { problems.Add("ruler odds: " + e); }
        finally
        {
            if (leader.Spawned)
            {
                leader.GetLord()?.RemovePawn(leader);
                leader.DeSpawn();
                Find.WorldPawns.PassToWorld(leader);
            }
            if (guest != null)
            {
                if (guest.Spawned) guest.GetLord()?.RemovePawn(guest);
                CommissionChecks.DiscardSuccessionPawn(guest);
            }
            if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            standing.Restore();
            fs.treasury = treasury;
            fs.lastRulerVisitTick = previous;
            Figures.TestForceRulerVisit = forced;
            Figures.StatRulerVisits = visits;
            archive.Restore();
            Rand.PopState();
        }
        return problems;
    }

    private static int VisitSeed(float min, float max)
    {
        for (int seed = 1; seed <= 50000; seed++)
        {
            Rand.PushState(seed);
            try
            {
                float draw = Rand.Value;
                if (min <= draw && draw < max) return seed;
            }
            finally { Rand.PopState(); }
        }
        throw new InvalidOperationException($"no draw in [{min}, {max})");
    }
}
