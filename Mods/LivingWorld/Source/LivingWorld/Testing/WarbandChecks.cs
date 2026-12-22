using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>A band crowns a warlord only when it meets both warlord knobs, and a town's warlord rides only such a
    /// band; a tiny raid crowns nobody.</summary>
    public static class WarbandChecks
    {
        public static void Register()
        {
            AutoTest.Checks.Add(TinyRaidNoCrown);
            AutoTest.Checks.Add(RealWarPartyCrowns);
            AutoTest.Checks.Add(SmallBandNoWarlordRide);
            AutoTest.Checks.Add(PartyBandBelowBarReleasesRider);
        }

        private static CompSettlementLife WarlordlessHostileTown(LivingWorldComponent comp) =>
            comp.activeSettlements.FirstOrDefault(x => x.Active && x.Settlement != null &&
                x.Settlement.Faction.HostileTo(Faction.OfPlayer) && Figures.FindFor(x.Settlement.ID, FigureRole.Warlord) == null);

        /// <summary>Sends a band of exactly the given fighters (all humanlike) worth the given points from the given town;
        /// returns crowns, the warlord that rode and the failure reason, then undoes everything.</summary>
        private static int SendBand(LivingWorldComponent comp, Settlement home, int fighters, float points, int seed,
            out Figure led, out string failed)
        {
            led = null;
            failed = null;
            Faction f = home.Faction;
            Map map = Neighbourhood.Home;
            if (map == null) { failed = "no colony map"; return -1; }
            using var random = Rand.Block(seed);
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            var pawns = new List<Pawn>();
            for (int i = 0; i < fighters; i++)
            {
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                if (pawn == null) break;
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                pawns.Add(pawn);
            }
            // A partial band would measure nothing: the bar counts humanlike fighters.
            int humanlike = pawns.Count(p => p.RaceProps.Humanlike);
            if (humanlike != fighters)
            {
                foreach (Pawn p in pawns) p.Destroy();
                failed = $"only {humanlike} of {fighters} pawns were humanlike fighters";
                return -1;
            }
            Lord lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(map.Center), map, pawns);
            // points=1 marks the tiny case so the measurement census (which filters points=1) never counts it; no party id,
            // so the band arrives on its own instead of as a dispatched raid carrying a rider.
            var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = home.ID,
                originName = home.Label, factionId = f.loadID, partyId = -1, points = points };
            HashSet<int> before = comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID).Select(x => x.id).ToHashSet();
            int crowns;
            try
            {
                Figures.Notify_GroupArrived(lord, ctx);
                // Count the crowns now, before the cleanup removes them, so the check sees what arrived.
                crowns = comp.figures.Count(x => x.role == FigureRole.Warlord && x.homeId == home.ID && !before.Contains(x.id));
                Figure arrived = Figures.FindFor(home.ID, FigureRole.Warlord);
                if (arrived != null && lord.ownedPawns.Contains(arrived.pawn)) led = arrived;
            }
            finally
            {
                foreach (Figure crowned in comp.figures.Where(x => x.role == FigureRole.Warlord && x.homeId == home.ID && !before.Contains(x.id)).ToList())
                    comp.figures.Remove(crowned);
                foreach (Pawn p in lord.ownedPawns.ToArray())
                {
                    lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                    p.Destroy();
                }
                if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            }
            return crowns;
        }

        private static IEnumerable<string> TinyRaidNoCrown()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            CompSettlementLife life = WarlordlessHostileTown(comp);
            if (life == null) { Log.Message("[LivingWorld:test] tiny-raid: no warlord-less hostile town in this world; skipped"); yield break; }
            int crowns = SendBand(comp, life.Settlement, 1, 1f, 4101, out _, out string failed);
            if (failed != null) { yield return $"tiny-raid: {failed}"; yield break; }
            if (crowns > 0)
                yield return $"tiny-raid: a 1-pawn war band from warlord-less town {life.Settlement.Label} crowned a warlord ({crowns})";
            else
                Log.Message($"[LivingWorld:test] tiny-raid: 1-pawn band from {life.Settlement.Label} crowned nobody (good)");
        }

        private static IEnumerable<string> RealWarPartyCrowns()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            CompSettlementLife life = WarlordlessHostileTown(comp);
            if (life == null) { Log.Message("[LivingWorld:test] war-party: no warlord-less hostile town in this world; skipped"); yield break; }
            // A band that meets both knobs must still crown, so the gate never blocks a legitimate war party.
            int crowns = SendBand(comp, life.Settlement, Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4102, out _, out string failed);
            if (failed != null) { yield return $"war-party: {failed}"; yield break; }
            if (crowns != 1)
                yield return $"war-party: a {Tuning.T.warlordMinFighters}-fighter / {Tuning.T.warlordMinPoints:F0}-point band from {life.Settlement.Label} crowned {crowns} warlords (expected 1)";
            else
                Log.Message($"[LivingWorld:test] war-party: a real war party from {life.Settlement.Label} crowned its warlord (good)");
        }

        /// <summary>A free warlord of <paramref name="home"/>, as a town that already has one; null when none could be made.</summary>
        private static Figure FixtureWarlord(Settlement home)
        {
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(home.Faction.RandomPawnKind(), home.Faction,
                PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Find.WorldPawns.PassToWorld(pawn);
            Figure f = Figures.Register(pawn, FigureRole.Warlord, home);
            if (f == null) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
            return f;
        }

        /// <summary>The fixture warlord goes (the figure and their pawn).</summary>
        private static void DropWarlord(LivingWorldComponent comp, Figure warlord)
        {
            if (warlord == null) return;
            comp.figures.Remove(warlord);
            if (warlord.pawn != null && Find.WorldPawns.Contains(warlord.pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(warlord.pawn);
            Figures.ResetCache();
        }

        private static IEnumerable<string> SmallBandNoWarlordRide()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            CompSettlementLife life = WarlordlessHostileTown(comp);
            if (life == null) { Log.Message("[LivingWorld:test] warband-ride: no warlord-less hostile town in this world; skipped"); yield break; }
            Settlement home = life.Settlement;
            int small = Tuning.T.warlordMinFighters - 1;
            if (small < 1) { Log.Message("[LivingWorld:test] warband-ride: the fighter bar leaves no smaller band; skipped"); yield break; }
            // Each band gets its own warlord: one that rode is spent (spawned, then destroyed with its band).
            foreach ((int fighters, float points, int seed, bool expectLed) in new[]
                     { (3, 150f, 4103, false), (small, Tuning.T.warlordMinPoints, 4104, false), (Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints - 1, 4106, false), (Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4105, true),
                       // An ordinary raid the bridge did not send carries no points: its fighters alone decide.
                       (Tuning.T.warlordMinFighters, 0f, 4108, true), (3, 0f, 4109, false) })
            {
                Figure warlord = FixtureWarlord(home);
                try
                {
                    if (warlord == null || !warlord.Available)
                    {
                        yield return $"warband-ride: no free warlord could be made for {home.Label}";
                        yield break;
                    }
                    SendBand(comp, home, fighters, points, seed, out Figure led, out string failed);
                    if (failed != null) { yield return $"warband-ride: {failed}"; yield break; }
                    if (led != null && !expectLed)
                        yield return $"warband-ride: a {fighters}-fighter band of {home.Label} was led by its warlord {warlord.name}";
                    else if (led == null && expectLed)
                        yield return $"warband-ride: a {fighters}-fighter / {points:F0}-point band of {home.Label} arrived without its warlord {warlord.name} (a band at the bar must still be led)";
                    else
                        Log.Message($"[LivingWorld:test] warband-ride: a {fighters}-fighter band of {home.Label} {(expectLed ? "was led by " + led.name : "arrived without its warlord")} (good)");
                }
                finally
                {
                    DropWarlord(comp, warlord);
                }
            }
        }

        /// <summary>A dispatched band that draws below the fighter bar releases its rider: he never led it and stays home.</summary>
        private static IEnumerable<string> PartyBandBelowBarReleasesRider()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null || !LivingWorldMod.Settings.figures) yield break;
            if (!Riders.Active) { Log.Message("[LivingWorld:test] warband-rider: riders are off in this world; skipped"); yield break; }
            CompSettlementLife life = WarlordlessHostileTown(comp);
            if (life == null) { Log.Message("[LivingWorld:test] warband-rider: no warlord-less hostile town in this world; skipped"); yield break; }
            Settlement home = life.Settlement;
            Map map = Neighbourhood.Home;
            if (map == null) { Log.Message("[LivingWorld:test] warband-rider: no colony map; skipped"); yield break; }
            const int fighters = 3;
            if (fighters >= Tuning.T.warlordMinFighters) { Log.Message("[LivingWorld:test] warband-rider: the fighter bar leaves no smaller band; skipped"); yield break; }
            Figure warlord = FixtureWarlord(home);
            try
            {
                if (warlord == null || !warlord.Available)
                {
                    yield return $"warband-rider: no free warlord could be made for {home.Label}";
                    yield break;
                }
                // A real band on the world map carrying the rider, as a dispatch at the bar assigns one.
                WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_WarBand, home.Faction, home, map.Parent);
                party.strength = Tuning.T.warlordMinPoints;
                party.lw_figureId = warlord.id;
                using var random = Rand.Block(4107);
                PawnKindDef kind = home.Faction.def.basicMemberKind ?? home.Faction.RandomPawnKind();
                var pawns = new List<Pawn>();
                for (int i = 0; i < fighters; i++)
                {
                    Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, home.Faction, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                    if (pawn == null) break;
                    GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                    pawns.Add(pawn);
                }
                if (pawns.Count != fighters)
                {
                    foreach (Pawn p in pawns) p.Destroy();
                    yield return $"warband-rider: only {pawns.Count} of {fighters} pawns were generated";
                    yield break;
                }
                Lord lord = LordMaker.MakeNewLord(home.Faction, new LordJob_DefendPoint(map.Center), map, pawns);
                var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, originId = home.ID,
                    originName = home.Label, factionId = home.Faction.loadID, partyId = party.ID,
                    lw_figureId = party.lw_figureId, points = party.strength };
                try
                {
                    Figures.Notify_GroupArrived(lord, ctx);
                    if (party.lw_figureId != -1)
                        yield return $"warband-rider: a {fighters}-fighter band kept its rider {warlord.name} ({party.lw_figureId})";
                    else if (warlord.pawn.Spawned || lord.ownedPawns.Contains(warlord.pawn))
                        yield return $"warband-rider: the below-bar band was led by its warlord {warlord.name}";
                    else if (!warlord.Available || !Find.WorldPawns.Contains(warlord.pawn))
                        yield return $"warband-rider: the released warlord {warlord.name} is not alive at home ({warlord.status})";
                    else
                        Log.Message($"[LivingWorld:test] warband-rider: a {fighters}-fighter / {party.strength:F0}-point band of {home.Label} released its rider {warlord.name} (good)");
                }
                finally
                {
                    foreach (Pawn p in lord.ownedPawns.ToArray())
                    {
                        lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                        p.Destroy();
                    }
                    if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                    if (!party.Destroyed) party.Disband();
                }
            }
            finally
            {
                DropWarlord(comp, warlord);
            }
        }
    }
}
