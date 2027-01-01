using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditXChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan is not ("traffic" or "auditfix")) return;
        Log.Message("[LivingWorld:test] audit X registered");
        AutoTest.Checks.Add(Checks);
    }

    private static IEnumerable<string> Checks()
    {
        using var random = Rand.Block(44);
        var c = LivingWorldComponent.Instance;
        var s = LivingWorldMod.Stored;
        var old = (s.worldParties, s.npcVisitors, s.simulateEconomy, s.maxParties);
        var a = c.activeSettlements.First(t => t.Active && c.activeSettlements.Any(u => u.Active && t != u && u.Settlement.Faction == t.Settlement.Faction));

        var failures = new List<string>();
        var subjects = new List<Pawn>();
        var home = Neighbourhood.Home;
        var counters = (Mercenaries.StatContracts, NpcVisits.StatLaunched, NpcVisits.StatArrived, NpcVisits.StatCounted);
        try
        {
            // The colony can have lost a colonist by day three. Supply our own spare adult and traveler.
            Pawn fighter = null;
            for (int i = 0; i < 12 && (fighter == null || subjects.Count < 2); i++)
            {
                var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                    PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                    fixedGender: Gender.Female, fixedBiologicalAge: 25f, fixedChronologicalAge: 25f));
                subjects.Add(pawn);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(home.Center, home, 8), home);
                if (Mercenaries.CanGo(pawn)) fighter = pawn;
            }
            if (fighter == null || !home.mapPawns.FreeAdultColonistsSpawned.Any(pawn => pawn != fighter))
                return new[] { "X1 SKIP no eligible traveler and spare adult" };
            for (int i = 0; i < 2; i++)
            {
                s.worldParties = i != 0;
                s.maxParties = i == 0 ? 100 : 0;
                var hired = Mercenaries.Hire(fighter, a.Settlement.Faction, a.Settlement, 250);
                if (hired != null)
                {
                    failures.Add($"X1 accepted blocked hire {i}");
                    hired.Disband();
                }
            }
            s.maxParties = System.Math.Max(1, WorldParty.All.Count); // the ordinary limit reached: it never refuses the colony's own
            if (ModsConfig.BiotechActive)
            {
                var pregnancy = HediffMaker.MakeHediff(HediffDefOf.PregnantHuman, fighter);
                fighter.health.AddHediff(pregnancy);
                try
                {
                    if (PregnancyUtility.GetPregnancyHediff(fighter) == null) failures.Add("X1 SKIP pregnancy did not attach");
                    var rejected = Mercenaries.Hire(fighter, a.Settlement.Faction, a.Settlement, 250);
                    if (rejected != null)
                    {
                        failures.Add("X1 pregnancy did not prevent hire");
                        rejected.Disband();
                    }
                }
                finally { fighter.health.RemoveHediff(pregnancy); }
            }
            var accepted = Mercenaries.Hire(fighter, a.Settlement.Faction, a.Settlement, 250);
            try
            {
                if (accepted == null || !accepted.Passengers.Contains(fighter)) failures.Add("X1 full map refused a hire");
            }
            finally { accepted?.Disband(); }
            Visits(c, failures);
            HireReasons(c, failures);
        }
        finally
        {
            (s.worldParties, s.npcVisitors, s.simulateEconomy, s.maxParties) = old;
            (Mercenaries.StatContracts, NpcVisits.StatLaunched, NpcVisits.StatArrived, NpcVisits.StatCounted) = counters;
            foreach (var pawn in subjects)
            {
                if (!pawn.Spawned) pawn.holdingOwner?.Remove(pawn);
                if (!pawn.Destroyed) pawn.Destroy();
                if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
            }
        }
        Log.Message($"[LivingWorld:test] X1/X2 cases={(ModsConfig.BiotechActive ? 11 : 10)} failures={failures.Count}");
        return failures;
    }

    private static void Visits(LivingWorldComponent c, List<string> errors)
    {
        var s = LivingWorldMod.Stored;
        var towns = c.activeSettlements.Where(t => t.Active && t.Settlement.Faction.HasGoodwill).ToList();
        var a = towns.First(t => towns.Any(u => u.Settlement.Faction != t.Settlement.Faction
            && !Roads.Hostile(c, t.Settlement.Faction, u.Settlement.Faction)));
        var f = a.Settlement.Faction;
        var b = towns.First(t => t.Settlement.Faction != f && !Roads.Hostile(c, f, t.Settlement.Faction));
        var g = b.Settlement.Faction;
        var ab = f.RelationWith(g);
        var ba = g.RelationWith(f);
        var old = (ab.baseGoodwill, ba.baseGoodwill, c.npcVisits, c.npcVisitChronicleCount, c.npcVisitChronicleQuarter, NpcVisits.StatGoodwillAsked);
        float nextStopChance = Tuning.T.nextStopChance;
        var carry = Traverse.Create(typeof(Diplomacy)).Field("driftCarry").GetValue<Dictionary<long, float>>();
        long key = Diplomacy.Key(f.loadID, g.loadID);
        bool had = carry.TryGetValue(key, out float value);
        var owner = AccessTools.Field(typeof(WorldObject), "factionInt");
        try
        {
            Tuning.T.nextStopChance = 0;
            ab.baseGoodwill = ba.baseGoodwill = 25;
            carry[key] = 0;
            c.npcVisits = new();
            for (int i = 0; i < 5; i++)
            {
                s.worldParties = s.npcVisitors = s.simulateEconomy = true;
                s.maxParties = 100;
                var party = NpcVisits.Launch(a, b);
                try
                {
                    s.npcVisitors = i != 0;
                    s.simulateEconomy = i != 1;
                    s.worldParties = i != 2;
                    if (i == 3) owner.SetValue(a.Settlement, g);
                    s.maxParties = WorldParty.All.Count;
                    NpcVisits.Arrived(party);
                    int n = i == 4 ? 1 : 0;
                    if ((NpcVisits.PairRecord(c, Roads.PairKey(f.loadID, g.loadID))?.arrivals ?? 0) != n
                        || Diplomacy.CarryOf(f, g) != n * Tuning.T.npcVisitorGoodwill || i != 3 && party.phase != PartyPhase.Returning)
                        errors.Add($"X2 arrival gate {i} carry={Diplomacy.CarryOf(f,g)}");
                }
                finally
                {
                    owner.SetValue(a.Settlement, f);
                    party.Disband();
                }
            }
        }
        finally
        {
            Tuning.T.nextStopChance = nextStopChance;
            (ab.baseGoodwill, ba.baseGoodwill, c.npcVisits, c.npcVisitChronicleCount, c.npcVisitChronicleQuarter, NpcVisits.StatGoodwillAsked) = old;
            if (had) carry[key] = value;
            else carry.Remove(key);
        }
    }

    private static void HireReasons(LivingWorldComponent c, List<string> errors)
    {
        var town = c.activeSettlements.First(t => t.Active).Settlement;
        var f = town.Faction;
        var enemy = c.activeSettlements.First(t => t.Active && t.Settlement.Faction != f).Settlement;
        var home = (Settlement)Neighbourhood.Home.Parent;
        var restore = NoticesChecks.SnapshotTributePresentation();
        try
        {
            foreach (bool gone in new[] { false, true })
            {
                var p = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, home, enemy);
                var hire = new HireContract { id = c.NextId(), envoyId = p.ID, phase = HirePhase.EnvoyOut, hirerId = f.loadID,
                    sourceId = enemy.ID, targetId = town.ID, hirerName = f.Name, enemyName = enemy.Faction.Name,
                    sourceName = enemy.Label, targetName = town.Label, quotedPrice = 77 };
                c.hires.Add(hire);
                p.recordId = hire.id;
                p.mission = (byte)EnvoyMission.PlayerHireBand;
                p.targetFactionId = f.loadID;
                p.silver = 77;
                try
                {
                    f.defeated = gone;
                    if (p.GetInspectString().Contains("Provide a home")) errors.Add("X hidden outbound payment warning");
                    var prior = Find.LetterStack.LettersListForReading.ToArray();
                    PlayerDiplomacy.Answer(p);
                    var key = gone ? "LW_Hire_Why_HirerGone" : "LW_Hire_Why_SourceLost";
                    Traverse.Create(p).Field("retryRemovalAt").SetValue(Find.TickManager.TicksGame + GenDate.TicksPerHour);
                    if (!p.GetInspectString().Contains("Provide a home") || !PlayerDiplomacy.EnvoyStatus(p).Contains("Provide a home"))
                        errors.Add("X retry displayed as travel");
                    if (hire.outcome != key || p.silver != 77 || p.phase != PartyPhase.Returning
                        || !Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Any(l =>
                            !prior.Contains(l) && l.Text.ToString().Contains(HiredBands.Why(hire, key), System.StringComparison.OrdinalIgnoreCase))) errors.Add($"X hire reason gone={gone}");
                }
                finally
                {
                    f.defeated = false;
                    c.hires.Remove(hire);
                    p.silver = 0;
                    p.Disband();
                }
            }
        }
        finally { restore(); }
    }
}
