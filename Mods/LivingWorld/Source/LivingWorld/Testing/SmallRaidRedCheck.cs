using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>A raid below the small-raid bar marches as a raiding party, never as a war band.</summary>
    public static class SmallRaidRedCheck
    {
        public static void Register() => AutoTest.Checks.Add(BelowBarMarchesAsARaidingParty);

        private static IEnumerable<string> BelowBarMarchesAsARaidingParty()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null) yield break;
            if (!LivingWorldMod.Settings.raidsAsWarBands) { Log.Message("[LivingWorld:test] small-raid-red: raids-as-war-bands is off; skipped"); yield break; }
            if (LWPartyDefOf.LW_RaidingParty == null) { Log.Message("[LivingWorld:test] small-raid-red: no LW_RaidingParty def; skipped"); yield break; }
            // The sample must sit below an enabled bar, whatever the tuning says: 40 points decides against both.
            float pointBar = Tuning.T?.smallRaidMaxPoints ?? 0f;
            int fighterBar = Tuning.T?.smallRaidMaxFighters ?? 0;
            float points = 40f;
            bool below = (pointBar > 0f && points < pointBar) || (fighterBar > 0 && Bridge.EstimatedFighters(points) < fighterBar);
            if (!below) { Log.Message("[LivingWorld:test] small-raid-red: 40 points is below no enabled bar; skipped"); yield break; }
            using WarbandChecks.HostileTown fixture = WarbandChecks.HostileTown.Take("small-raid-red", comp, reachable: true);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Faction f = life.Settlement.Faction;
            var parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.faction = f;
            parms.points = points;
            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            // The dispatch touches the world's state (chronicle, letter, counters, garrison); nothing of it may stay behind.
            BridgeChecks.Isolation isolation = null;
            string isolationFailure = null;
            try { isolation = BridgeChecks.Isolation.Take(map, new[] { f }); }
            catch (Exception e) { isolationFailure = $"small-raid-red: isolation unavailable ({e.GetBaseException().Message}); no raid was dispatched"; }
            if (isolationFailure != null) { yield return isolationFailure; yield break; }
            int warBands = Bridge.StatWarBands;
            int raidingParties = Bridge.StatRaidingParties;
            Bridge.PreferredSource[f.loadID] = life.Settlement.ID;
            WorldParty party = null;
            var problems = new List<string>();
            try
            {
                if (Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, parms)) party = WorldParty.All.FirstOrDefault(x => x.deferredParms == parms);
                if (party == null) problems.Add($"small-raid-red: a {points:F0}-point raid from {life.Settlement.Label} set out as no party at all");
                else
                {
                    string kind = party.kind?.defName;
                    if (kind != "LW_RaidingParty")
                        problems.Add($"small-raid-red: a {points:F0}-point raid from {life.Settlement.Label} set out as '{kind}', expected LW_RaidingParty");
                    else
                        Log.Message($"[LivingWorld:test] small-raid-red: a {points:F0}-point raid from {life.Settlement.Label} set out as LW_RaidingParty (good)");
                }
            }
            finally
            {
                Bridge.PreferredSource.Remove(f.loadID);
                if (party != null) BridgeChecks.RetireBand(map, party);
                Bridge.StatWarBands = warBands;
                Bridge.StatRaidingParties = raidingParties;
                string touched = isolation.Restore();
                if (touched != null) problems.Add($"small-raid-red: isolation failed to restore: {touched}");
            }
            foreach (string problem in problems) yield return problem;
        }
    }
}
