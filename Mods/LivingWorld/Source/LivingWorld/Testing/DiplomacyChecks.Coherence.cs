using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The world makes sense to a reader (0.21): rulers do not all go for the same weakest people, stale wars end spread out, a full map refuses nobody who comes to the colony,
    /// the town that sent the last raids is less likely to send the next, and a band's strength is told in words. Every case gives the world back.
    /// </summary>
    public static partial class DiplomacyChecks
    {
        private static void RegisterCoherence()
        {
            AutoTest.Checks.Add(StalemateRest);
            AutoTest.Checks.Add(RulerPrey);
            AutoTest.Checks.Add(FullMapPlayer);
            AutoTest.Checks.Add(RaidMemory);
            AutoTest.Checks.Add(BandWords);
        }

        /// <summary>A people that let one bloodless war fade does not end the next one the day after; a war of two others does.</summary>
        private static IEnumerable<string> StalemateRest() => RunWarEndFixture("stalemate-rest", StalemateRestBody);

        private static IEnumerable<string> StalemateRestBody(WarEndAside aside)
        {
            LivingWorldComponent comp = aside.comp;
            LivingWorldTuningDef t = Tuning.T;
            Faction a = aside.a, b = aside.b;
            // Both extra wars must be free to end: no enemies by birth, no client, no camp and no band on the way.
            bool Endable(Faction x, Faction y) => !Diplomacy.BornEnemy(x, y) && !WorldParty.All.Any(p => CampsAgainst(p, x, y) || MarchesBetween(p, x, y))
                && !comp.hires.Any(h => (h.hirerId == x.loadID && h.enemyId == y.loadID) || (h.hirerId == y.loadID && h.enemyId == x.loadID))
                && !comp.bounties.Any(h => (h.posterId == x.loadID && h.factionId == y.loadID) || (h.posterId == y.loadID && h.factionId == x.loadID));
            List<Faction> others = comp.factionStates.Select(s => s.faction)
                .Where(f => f != a && f != b && Diplomacy.Diplomatic(f) && FactionState.IsSimulated(f) && !Tributaries.IsClient(f) && !Tributaries.WasClient(f)).ToList();
            (Faction c, Faction d) = others.SelectMany(x => others.Where(y => y != x).Select(y => (x, y))).FirstOrDefault(p => Endable(a, p.x) && Endable(p.x, p.y));
            if (c == null) { Log.Message("[LivingWorld:test] stalemate-rest: SKIP, the world has no four peoples free to make peace"); yield break; }
            void Rested()
            {
                foreach (War w in comp.wars)
                    if (!w.Active) w.endTicks = (int)Mathf.Min(w.endTicks, SimClock.Now - (long)(t.warStalemateRestDays + 1) * GenDate.TicksPerDay);
            }
            Rested();
            War Aged(Faction x, Faction y, int more)
            {
                War w = Diplomacy.StartWar(comp, x, y, "stalemate-rest test", ancient: false, announce: false);
                if (w != null) w.startTicks = (int)(SimClock.Now - (long)(t.warStalemateDays + t.warStalemateRestDays + more) * GenDate.TicksPerDay);
                return w;
            }
            War first = Aged(a, b, 30), second = Aged(a, c, 20), third = Aged(c, d, 10);
            if (first == null || second == null || third == null) { yield return "stalemate-rest: a fixture war could not start"; yield break; }
            Diplomacy.StalematePeace(comp);
            if (first.Active || !second.Active || !third.Active) yield return "stalemate-rest: the first day did not end the oldest war alone";
            Diplomacy.StalematePeace(comp);
            if (!second.Active) yield return "stalemate-rest: one people made peace two days in a row";
            if (third.Active) yield return "stalemate-rest: the war of two other peoples waited too";
            Rested();
            Diplomacy.StalematePeace(comp);
            if (second.Active) yield return "stalemate-rest: the second war never ended after the rest";
        }

        /// <summary>The weakest people is the prey of one ruler; when two others are after it, the next one takes the second weakest.</summary>
        private static IEnumerable<string> RulerPrey()
        {
            const string c = "ruler prey";
            LivingWorldComponent comp = hComp;
            if (comp == null) yield break;
            List<FactionState> Prey(FactionState s) => comp.factionStates
                .Where(o => o != s && o.faction != null && !o.faction.defeated && o.settlements.Count > 0 && s.faction.HostileTo(o.faction)).ToList();
            FactionState hunter = comp.factionStates.Where(s => s.faction is { defeated: false } && s.settlements.Count > 0).OrderByDescending(s => Prey(s).Count).FirstOrDefault();
            List<FactionState> prey = hunter == null ? null : Prey(hunter);
            if (prey == null || prey.Count < 2 || comp.factionStates.Count < 4) { Log.Message($"[LivingWorld:test] {c}: SKIP, no ruler with two enemies"); yield break; }
            var saved = comp.factionStates.Select(s => (s, s.strength, s.goal, s.goalTargetId, s.goalSince, s.goalProgress)).ToList();
            bool reclaim = LivingWorldMod.Stored.reclaimWars;
            int goals = Claims.StatGoals;
            var found = new List<string>();
            try
            {
                LivingWorldMod.Stored.reclaimWars = false;
                foreach (FactionState s in comp.factionStates) { s.goal = RulerGoalKind.Hold; s.goalTargetId = -1; s.strength = 5000f; }
                hunter.strength = 1000f;
                prey[0].strength = 1f; // a hamlet: hundreds of times weaker must not outweigh the crowd after it
                prey[1].strength = 500f;
                HashSet<int> Aims()
                {
                    var aims = new HashSet<int>();
                    for (int seed = 1; seed <= 120; seed++)
                    {
                        hunter.goal = RulerGoalKind.Hold;
                        Rand.PushState(seed);
                        try { Rulers.ChooseGoal(comp, hunter); }
                        finally { Rand.PopState(); }
                        if (hunter.goal == RulerGoalKind.Conquer) aims.Add(hunter.goalTargetId);
                    }
                    return aims;
                }
                HashSet<int> alone = Aims();
                if (alone.Count != 1 || !alone.Contains(prey[0].faction.loadID)) found.Add($"{c}: alone the ruler aims at {string.Join(",", alone)}, expected the weakest, {prey[0].faction.loadID}");
                foreach (FactionState other in comp.factionStates.Where(s => s != hunter && s != prey[0] && s.faction is { defeated: false } && s.faction.leader?.thingIDNumber == s.rulerThingId).Take(2))
                {
                    other.goal = RulerGoalKind.Conquer;
                    other.goalTargetId = prey[0].faction.loadID;
                }
                int hunters = Rulers.Hunters(comp, hunter, prey[0].faction);
                HashSet<int> crowded = Aims();
                if (hunters != 2) found.Add($"{c}: {hunters} rulers counted, expected 2");
                if (crowded.Count != 1 || !crowded.Contains(prey[1].faction.loadID)) found.Add($"{c}: with two others after the weakest the ruler aims at {string.Join(",", crowded)}, expected {prey[1].faction.loadID}");
            }
            finally
            {
                LivingWorldMod.Stored.reclaimWars = reclaim;
                Claims.StatGoals = goals;
                foreach (var (s, strength, goal, target, since, progress) in saved)
                {
                    s.strength = strength;
                    s.goal = goal;
                    s.goalTargetId = target;
                    s.goalSince = since;
                    s.goalProgress = progress;
                }
            }
            foreach (string p in found) yield return p;
            Log.Message($"[LivingWorld:test] {c}: done ({found.Count} problems)");
        }

        /// <summary>A full map stops the peoples' own parties, never one that comes to the colony; only the hard stop far above does.</summary>
        private static IEnumerable<string> FullMapPlayer()
        {
            const string c = "full map";
            LivingWorldSettings s = LivingWorldMod.Stored;
            int max = s.maxParties, count = WorldParty.All.Count;
            bool parties = s.worldParties;
            Map map = hMap ?? Find.AnyPlayerHomeMap;
            if (map == null) yield break;
            if (PartyBudget.PlayerCap(40) != 200 || PartyBudget.PlayerCap(0) != 0 || PartyBudget.PlayerCap(int.MaxValue) != int.MaxValue - 1) yield return $"{c}: the hard stop is miscounted";
            Faction f = hComp?.factionStates.Select(x => x.faction)
                .FirstOrDefault(x => x is { defeated: false } && !x.HostileTo(Faction.OfPlayer) && x.def.caravanTraderKinds.Count > 0 && Bridge.PickSource(x, map.Tile, false) != null);
            if (f == null || count == 0) { Log.Message($"[LivingWorld:test] {c}: SKIP, {count} parties, trading people {f?.Name ?? "none"}"); yield break; }
            var found = new List<string>();
            Rand.PushState(2112);
            try
            {
                s.worldParties = true;
                s.maxParties = count;
                if (PartyBudget.CanLaunchNpc()) found.Add($"{c}: the peoples' own parties still set out at {count}/{count}");
                if (!Bridge.PartiesAllowed(f) || !PartyBudget.CanLaunchPlayer(LWPartyDefOf.LW_WarBand)) found.Add($"{c}: {count}/{count} stops a party to the colony");
                var parms = new IncidentParms { faction = f, target = map };
                bool sent = Bridge.TryDispatchTraders(IncidentDefOf.TraderCaravanArrival, parms);
                WorldParty p = WorldParty.All.FirstOrDefault(x => x.deferredParms == parms);
                if (!sent || p == null) found.Add($"{c}: a caravan to the colony did not set out at {count}/{count}");
                p?.Disband();
                s.maxParties = 0;
                if (Bridge.PartiesAllowed(f) || PartyBudget.CanLaunchPlayer(LWPartyDefOf.LW_WarBand)) found.Add($"{c}: the hard stop does not hold");
            }
            finally
            {
                Rand.PopState();
                s.maxParties = max;
                s.worldParties = parties;
            }
            foreach (string p in found) yield return p;
            Log.Message($"[LivingWorld:test] {c}: done ({found.Count} problems)");
        }

        /// <summary>Two raids from one town, and the next ones come from another of the same people far more often.</summary>
        private static IEnumerable<string> RaidMemory()
        {
            const string c = "raid memory";
            LivingWorldComponent comp = hComp;
            Map map = hMap ?? Find.AnyPlayerHomeMap;
            if (comp == null || map == null) yield break;
            const int draws = 200;
            Dictionary<Settlement, int> Sources(Faction f)
            {
                var n = new Dictionary<Settlement, int>();
                for (int seed = 1; seed <= draws; seed++)
                {
                    Rand.PushState(seed);
                    Settlement t = Bridge.RaidSource(f, map.Tile);
                    Rand.PopState();
                    if (t != null) n[t] = n.TryGetValue(t, out int k) ? k + 1 : 1;
                }
                return n;
            }
            ChronicleLog.State saved = comp.chronicle.Snapshot();
            var found = new List<string>();
            bool ran = false;
            try
            {
                comp.chronicle.entries.RemoveAll(e => e.def == LWChronicleDefOf.LW_WarBandMarches || e.def == LWChronicleDefOf.LW_RaidingPartyMarches);
                foreach (Faction f in comp.factionStates.Where(x => x.faction is { defeated: false } && x.settlements.Count > 1).Select(x => x.faction))
                {
                    Dictionary<Settlement, int> before = Sources(f);
                    if (before.Count < 2) continue;
                    ran = true;
                    var (town, times) = before.OrderByDescending(x => x.Value).Select(x => (x.Key, x.Value)).First();
                    for (int i = 0; i < 2; i++) comp.chronicle.Record(LWChronicleDefOf.LW_RaidingPartyMarches, "raid memory test", f, null, town, involvesPlayer: true, silent: true);
                    if (!Bridge.RecentRaidSources().TryGetValue(town.ID, out int raids) || raids != 2) found.Add($"{c}: {raids} raids of {town.Label} remembered, expected 2");
                    Dictionary<Settlement, int> after = Sources(f);
                    after.TryGetValue(town, out int now);
                    Log.Message($"[LivingWorld:test] {c}: {town.Label} of {f.Name} sent {times} of {draws} before and {now} after two raids, {before.Count} towns in reach");
                    if (now >= times) found.Add($"{c}: {town.Label} sends {now} of {draws} raids after two in a row, {times} before");
                    break;
                }
            }
            finally
            {
                comp.chronicle.Restore(saved);
            }
            if (!ran) Log.Message($"[LivingWorld:test] {c}: SKIP, no people with two towns in reach");
            foreach (string p in found) yield return p;
        }

        /// <summary>A band's strength in words: every key exists and one raider of 84 points is no number.</summary>
        private static IEnumerable<string> BandWords()
        {
            float[] strengths = { 0f, 84f, 99.4f, 100f, 299f, 799f, 1999f, 4999f, 5000f };
            string[] keys = { "OneOrTwo", "OneOrTwo", "OneOrTwo", "Handful", "Handful", "Strong", "Large", "SmallArmy", "Army" };
            for (int i = 0; i < strengths.Length; i++)
            {
                if (BandSize.KeyOf(strengths[i]) != "LW_BandSize_" + keys[i]) yield return $"band words: {strengths[i]} is {BandSize.KeyOf(strengths[i])}, expected {keys[i]}";
                if (!BandSize.KeyOf(strengths[i]).CanTranslate()) yield return $"band words: {BandSize.KeyOf(strengths[i])} has no text";
            }
            string raid = "LW_RaidingPartySpottedText".Translate("F", "O".Named("ORIGIN"), "C".Named("COLONY"), "1".Named("ETA"), BandSize.Word(84f).Named("STRENGTH")).Resolve();
            if (!raid.Contains(BandSize.Word(84f)) || raid.Contains("{") || raid.Contains("84")) yield return $"band words: the raid letter reads \"{raid}\"";
        }
    }
}
