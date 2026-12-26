using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Raid survivors return home as one neutral kind: the marching kind is not saved, so the
    /// returning party must not claim a size its context cannot know.</summary>
    public static class RaidReturnRedCheck
    {
        public static void Register()
        {
            AutoTest.Checks.Add(BelowBarRaidReturnsAsRaiders);
            AutoTest.Checks.Add(WarbandChecks.TownSkips); // the last of the war band cases: the total with the red checks in it
        }

        private static IEnumerable<string> BelowBarRaidReturnsAsRaiders()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            if (comp == null || map == null) yield break;
            if (!LivingWorldMod.Settings.raidsAsWarBands) { Log.Message("[LivingWorld:test] raid-return-red: raids-as-war-bands is off; skipped"); yield break; }
            if (LWPartyDefOf.LW_RaidingParty == null || LWPartyDefOf.LW_WarBand == null || LWPartyDefOf.LW_Raiders == null)
            { Log.Message("[LivingWorld:test] raid-return-red: a party kind def is missing; skipped"); yield break; }
            // The sample must sit below an enabled bar, whatever the tuning says: 40 points decides against both.
            float pointBar = Tuning.T?.smallRaidMaxPoints ?? 0f;
            int fighterBar = Tuning.T?.smallRaidMaxFighters ?? 0;
            const float points = 40f;
            bool below = (pointBar > 0f && points < pointBar) || (fighterBar > 0 && Bridge.EstimatedFighters(points) < fighterBar);
            if (!below) { Log.Message("[LivingWorld:test] raid-return-red: 40 points is below no enabled bar; skipped"); yield break; }
            using WarbandChecks.HostileTown fixture = WarbandChecks.HostileTown.Take("raid-return-red", comp, reachable: true);
            if (fixture == null) yield break;
            CompSettlementLife life = fixture.life;
            Faction f = life.Settlement.Faction;
            var parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.faction = f;
            parms.points = points;
            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            // The run touches the world's state (chronicle, letter, counters, garrison); nothing of it may stay behind.
            BridgeChecks.Isolation isolation = null;
            string isolationFailure = null;
            try { isolation = BridgeChecks.Isolation.Take(map, new[] { f }); }
            catch (System.Exception e) { isolationFailure = $"raid-return-red: isolation unavailable ({e.GetBaseException().Message}); no raid was dispatched"; }
            if (isolationFailure != null) { yield return isolationFailure; yield break; }
            int returns = Bridge.StatReturns;
            var observer = Bridge.ObserveVisitReturn;
            var launches = new List<(IncidentContext ctx, WorldParty party)>();
            Bridge.ObserveVisitReturn = (ctx, party) => { launches.Add((ctx, party)); observer?.Invoke(ctx, party); };
            WorldParty band = null, returning = null;
            string marched = null;
            var problems = new List<string>();
            try
            {
                Bridge.PreferredSource[f.loadID] = life.Settlement.ID;
                bool dispatched;
                try { dispatched = Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, parms); }
                finally { Bridge.PreferredSource.Remove(f.loadID); }
                band = dispatched ? WorldParty.All.FirstOrDefault(x => x.deferredParms == parms) : null;
                if (band == null) problems.Add($"raid-return-red: a {points:F0}-point raid from {life.Settlement.Label} set out as no party at all");
                else if (band.kind != LWPartyDefOf.LW_RaidingParty) problems.Add($"raid-return-red: the raid set out as '{band.kind?.defName}', expected LW_RaidingParty (the check's premise)");
                else
                {
                    marched = band.kind.defName;
                    if (!Bridge.ExecuteDeferred(band, ContextKind.Raid, out DeferredOutcome outcome))
                        problems.Add($"raid-return-red: the raiding party's raid did not execute at the colony ({outcome})");
                    else
                    {
                        Lord lord = map.lordManager.lords.FirstOrDefault(l => Bridge.ContextOf(l)?.partyId == band.ID);
                        if (lord == null) problems.Add("raid-return-red: the executed raid left no lord on the map");
                        else
                        {
                            // The band disbands when its raid executes; the survivors' return must not need it.
                            band.Disband();
                            foreach (Pawn pawn in lord.ownedPawns.ToArray()) pawn.ExitMap(false, Rot4.Invalid);
                            returning = launches.FirstOrDefault(x => x.ctx.partyId == band.ID).party;
                            if (returning == null) problems.Add("raid-return-red: the raid's survivors launched no returning party");
                            else if (returning.phase != PartyPhase.Returning || returning.kind != LWPartyDefOf.LW_Raiders)
                                problems.Add($"raid-return-red: a {points:F0}-point raid from {life.Settlement.Label} that marched as {marched} returned as '{returning.kind?.defName}' ('{returning.Label}'), expected LW_Raiders");
                            else if (returning.Label != "raiders" || returning.kind.labelReturning != "{FACTION} raiders (returning)")
                                problems.Add($"raid-return-red: the returning party reads '{returning.Label}' / '{returning.kind.labelReturning}', expected 'raiders' / '{{FACTION}} raiders (returning)'");
                            else
                                Log.Message($"[LivingWorld:test] raid-return-red: a {points:F0}-point raid from {life.Settlement.Label} that marched as {marched} returned as LW_Raiders ('{returning.Label}', inspect '{returning.GetInspectString().Replace('\n', ' ')}') (good)");
                        }
                    }
                }
            }
            finally
            {
                Bridge.ObserveVisitReturn = observer;
                if (returning != null && !returning.Destroyed) returning.Disband();
                if (band != null && !band.Destroyed) BridgeChecks.RetireBand(map, band);
                Bridge.StatReturns = returns;
                string touched = isolation.Restore();
                if (touched != null) problems.Add($"raid-return-red: isolation failed to restore: {touched}");
            }
            foreach (string problem in problems) yield return problem;
        }
    }
}