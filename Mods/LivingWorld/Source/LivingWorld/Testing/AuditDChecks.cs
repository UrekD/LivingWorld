using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(NewsChecks), nameof(NewsChecks.Register))]
internal static class AuditDChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan is not ("demands" or "auditfix")) return;
        Log.Message("[LivingWorld:test] audit D registered");
        AutoTest.Checks.Add(MinimumRaid);
        AutoTest.Checks.Add(Checks);
    }

    private static IEnumerable<string> MinimumRaid()
    {
        using var random = Rand.Block(62);
        var comp = LivingWorldComponent.Instance;
        var home = Neighbourhood.Home;
        var f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
            x.def.defName is "TribeSavageImpid" or "PirateYttakin" && !x.defeated && x.HostileTo(Faction.OfPlayer));
        if (!ModsConfig.BiotechActive || home == null || f == null || GenDate.DaysPassed > 12
            || IncidentWorkers.Read(IncidentDefOf.RaidEnemy) is not IncidentWorker_RaidEnemy worker)
        {
            Log.Warning($"[LivingWorld:test] D6 SKIP biotech={ModsConfig.BiotechActive} home={home != null} hostile={f} day={GenDate.DaysPassed} worker={IncidentWorkers.Read(IncidentDefOf.RaidEnemy)}");
            return new[] { "D6 missing fixture" };
        }
        var difficulty = Find.Storyteller.difficulty;
        var story = home.StoryState;
        ref int last = ref AccessTools.FieldRefAccess<StoryState, int>("lastThreatBigTick")(story);
        ref var queue = ref AccessTools.FieldRefAccess<IncidentQueue, List<QueuedIncident>>("queuedIncidents")(Find.Storyteller.incidentQueue);
        ref var truces = ref AccessTools.FieldRefAccess<LivingWorldComponent, Dictionary<int, int>>("tributeTruces")(comp);
        var old = (last, queue, truces, comp.revenge, difficulty.threatScale);
        try
        {
            int now = Find.TickManager.TicksGame;
            last = now - 8 * GenDate.TicksPerDay;
            difficulty.threatScale = 0;
            queue = new();
            truces = new();
            var cause = new PendingRevenge { factionId = f.loadID, fireTicks = now };
            comp.revenge = new() { cause };
            var kind = PawnGroupKindDefOf.Combat;
            float min = f.def.MinPointsToGeneratePawnGroup(kind);
            float points = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, home).points;
            if (points != 35 || min <= points * Revenge.PointsFactor) return new[] { $"D6 SKIP base={points} minimum={min}" };
            Revenge.DailyCheck(comp);
            if (!cause.queued || queue.Count != 1 || queue[0].FireTick != now + 10 || queue[0].FiringIncident.def != IncidentDefOf.RaidEnemy
                || queue[0].FiringIncident.parms is not { questTag: Revenge.QuestTag } p || p.faction != f)
                return new[] { "D6 missing tagged raid for issuer" };
            int errors = AutoTest.ErrorCount;
            var probe = p.ShallowCopy();
            worker.ResolveRaidStrategy(probe, kind);
            bool valid = probe.raidStrategy?.Worker.CanUseWith(probe, kind) == true && AutoTest.ErrorCount == errors;
            Log.Message($"[LivingWorld:test] D6 cases=1/1 {f.def.defName} points={p.points} min={min} valid={valid}");
            return p.points == min && valid ? Array.Empty<string>() : new[] { $"D6 points={p.points} minimum={min} usable={valid}" };
        }
        finally { (last, queue, truces, comp.revenge, difficulty.threatScale) = old; }
    }

    private static void Oath(List<string> errors, LivingWorldComponent comp, Map home, Settlement town)
    {
        var issuer = town.Faction;
        var hunter = PawnGenerator.GeneratePawn(new PawnGenerationRequest(issuer.def.basicMemberKind ?? issuer.RandomPawnKind(), issuer,
            forceGenerateNewPawn: true, canGeneratePawnRelations: false));
        var target = home.mapPawns.FreeColonistsSpawned.First();
        var oath = new Figure { id = comp.NextId(), factionId = issuer.loadID, homeId = town.ID, pawn = hunter,
            swornTick = Find.TickManager.TicksGame, avenges = "fallen", nemesis = target, role = FigureRole.Warlord };
        var thought = AccessTools.Method(typeof(ThoughtWorker_MarkedForVengeance), "CurrentStateInternal");
        bool Marked() => ((ThoughtState)thought.Invoke(new ThoughtWorker_MarkedForVengeance(), new object[] { target })).Active;
        bool had = comp.feudEnded.TryGetValue(town.ID, out int end);
        try
        {
            GenSpawn.Spawn(hunter, CellFinder.RandomClosewalkCellNear(home.Center, home, 8), home);
            comp.figures.Add(oath);
            Feuds.RebuildHunters(comp);
            if (!Marked() || !Feuds.Hunters.ContainsKey(hunter)) errors.Add("D5 missing live oath");
            issuer.defeated = true;
            if (Marked()) errors.Add("D5 invalid oath mood");
            comp.preparedForRemoval = true;
            LivingWorldMod.ReEnable(comp);
            if (oath.FeudOpen || Marked() || Feuds.Hunters.ContainsKey(hunter)) errors.Add("D5 oath restored during cooldown");
        }
        finally
        {
            issuer.defeated = false;
            comp.figures.Remove(oath);
            Feuds.Hunters.Remove(hunter);
            if (had) comp.feudEnded[town.ID] = end;
            else comp.feudEnded.Remove(town.ID);
            hunter.Destroy();
        }
    }

    private static IEnumerable<string> Checks()
    {
        using var random = Rand.Block(41);
        var errors = new List<string>();
        var comp = LivingWorldComponent.Instance;
        var home = Neighbourhood.Home;
        var faction = comp.activeSettlements.First(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer)).Settlement.Faction;
        var parms = new IncidentParms { faction = faction, target = home, questTag = Revenge.QuestTag };
        int now = Find.TickManager.TicksGame;
        var cause = new PendingRevenge { queued = true, factionId = faction.loadID, fireTicks = now };
        var queue = (List<QueuedIncident>)AccessTools.Field(typeof(IncidentQueue), "queuedIncidents").GetValue(Find.Storyteller.incidentQueue);
        var old = queue.ToList();
        var truces = AccessTools.FieldRefAccess<LivingWorldComponent, Dictionary<int, int>>("tributeTruces");
        var saved = truces(comp);
        var prior = comp.revenge;
        var restore = NoticesChecks.SnapshotTributePresentation();
        try
        {
            comp.revenge = new() { cause };
            truces(comp) = new();
            queue.Clear();
            var town = comp.activeSettlements.First(x => x.Active && x.Settlement.Faction == faction).Settlement;
            Oath(errors, comp, home, town);
            Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, now + 10, parms);
            comp.SetTributeTruce(faction, now + GenDate.TicksPerDay);
            // Exercise the reload entry point even on a branch without the component hook.
            AccessTools.Method(typeof(Revenge), "ReconcileTruces")?.Invoke(null, new object[] { comp });
            if (cause.queued || cause.fireTicks < now + GenDate.TicksPerDay || queue.Any(x => x.FiringIncident.parms == parms))
                errors.Add("D4 queued revenge survived truce");
            var second = comp.activeSettlements.First(x => x.Active && x.Settlement.Faction != faction
                && x.Settlement.Faction.HostileTo(Faction.OfPlayer)).Settlement.Faction;
            var outsider = new IncidentParms { faction = second, target = home, questTag = Revenge.QuestTag };
            Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, now + 15, outsider);
            var captive = new PrisonerRecord { pawn = home.mapPawns.FreeColonistsSpawned.First(), factionId = faction.loadID };
            comp.prisoners.Add(captive);
            try
            {
                foreach (bool consumed in new[] { false, true })
                {
                    cause.queued = true;
                    cause.fireTicks = now;
                    cause.lw_rescuePawn = captive.pawn.thingIDNumber;
                    captive.lw_rescues = 1;
                    captive.lw_rescueDue = consumed ? -1 : now;
                    Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, now + 12, parms);
                    Revenge.ReconcileTruces(comp);
                    Revenge.ReconcileTruces(comp);
                    if (cause.queued || cause.rescueCounted != consumed || captive.lw_rescueDue != -1
                        || captive.lw_rescues != (consumed ? 1 : 0) || !queue.Any(x => x.FiringIncident.parms == outsider))
                        errors.Add($"D4 rescue quota consumed={consumed}");
                }
                WorldDanger danger = LivingWorldMod.Stored.worldDanger;
                try
                {
                    LivingWorldMod.Stored.worldDanger = WorldDanger.AsVanilla;
                    foreach (bool waiting in new[] { true, false })
                    {
                        cause.queued = true;
                        cause.rescueCounted = false;
                        cause.fireTicks = captive.lw_rescueDue = now;
                        captive.lw_rescues = 1;
                        if (waiting) Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, now + 10, parms);
                        Revenge.ReconcileDanger(comp);
                        if (captive.lw_rescues != (waiting ? 0 : 1) || captive.lw_rescueDue != (waiting ? -1 : now))
                            errors.Add($"D4 rescue withdrawal waiting={waiting}");
                        comp.revenge.Add(cause);
                    }
                }
                finally { LivingWorldMod.Stored.worldDanger = danger; }
            }
            finally { comp.prisoners.Remove(captive); }
            var unrelated = new IncidentParms { faction = faction, target = home };
            Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, now + 20, unrelated);
            var zero = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)home.Parent, null);
            var rider = home.mapPawns.FreeColonistsSpawned.First(pawn => !pawn.Downed);
            var guard = PawnGenerator.GeneratePawn(new PawnGenerationRequest(faction.def.basicMemberKind ?? faction.RandomPawnKind(),
                faction, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            GenSpawn.Spawn(guard, CellFinder.RandomClosewalkCellNear(home.Center, home, 8), home);
            var lord = LordMaker.MakeNewLord(faction, new LordJob_DefendPoint(home.Center), home, new[] { guard });
            var marker = new IncidentContext { id = comp.NextId(), kind = ContextKind.Raid, factionId = faction.loadID, lordId = lord.loadID };
            var visit = new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit };
            comp.contexts.Add(visit);
            var band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, faction, town, home.Parent);
            var hire = new HireContract { id = comp.NextId(), bandId = band.ID, hirerId = faction.loadID,
                sourceId = town.ID, targetId = home.Parent.ID, phase = HirePhase.Marching };
            band.recordId = hire.id;
            comp.hires.Add(hire);
            comp.contexts.Add(marker);
            var fault = AccessTools.Property(typeof(PrisonerChecks), nameof(PrisonerChecks.CustodyFault));
            var original = fault.GetValue(null);
            int inserts = 0, drops = 0;
            try
            {
                if (!zero.Board(rider)) throw new InvalidOperationException("D1 could not board passenger");
                Action<WorldParty, Pawn, WorldParty.CustodyBoundary> reject = (party, pawn, at) =>
                {
                    if (party != zero || pawn != rider) return;
                    if (at == WorldParty.CustodyBoundary.DisembarkRemoved) drops++;
                    else if (at == WorldParty.CustodyBoundary.BeforeCaravanInsert) inserts++;
                    else return;
                    throw new InvalidOperationException("D1 injected refusal");
                };
                fault.SetValue(null, reject);
                LivingWorldMod.PrepareForRemoval();
                if (drops != 1 || inserts != 1 || comp.preparedForRemoval || !zero.Spawned || !zero.Passengers.Contains(rider)
                    || !comp.contexts.Contains(marker) || !comp.contexts.Contains(visit) || !hire.Active || !comp.revenge.Contains(cause))
                    errors.Add($"D1 zero balance refusal crossed cleanup drops={drops} inserts={inserts}");
            }
            finally
            {
                fault.SetValue(null, original);
                if (comp.preparedForRemoval) LivingWorldMod.ReEnable(comp);
            }
            int Silver() => home.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(s => s.stackCount);
            int before = Silver();
            WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)home.Parent, null);
            p.silver = 137;
            p.phase = PartyPhase.Returning;
            p.mission = (byte)EnvoyMission.PlayerMercenary;
            var merchant = WorldParty.Launch(LWPartyDefOf.LW_Merchants, faction, town, null);
            merchant.silver = 81;
            merchant.SetFaction(null);
            Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, now + 10, parms);
            if (!queue.Any(x => x.FiringIncident.parms == parms) || !band.Spawned || HiredBands.ContractOf(band) != hire
                || Bridge.ContextOf(lord) != marker) errors.Add("D2 missing tagged raid, lord or marching hire");
            LivingWorldMod.PrepareForRemoval();
            if (!merchant.Destroyed || !band.Destroyed || Bridge.ContextOf(lord) != null) errors.Add("D2 NPC profit blocked Prepare");
            home.lordManager.RemoveLord(lord);
            guard.Destroy();
            if (!comp.preparedForRemoval || Silver() - before != 137 || !p.Destroyed) errors.Add("D1 prepared without returning 137 silver");
            if (!zero.Destroyed || hire.Active || comp.contexts.Contains(marker) || !queue.Any(x => x.FiringIncident.parms == unrelated))
                errors.Add("D2 incomplete recovery, retained context or removed unrelated raid");
            comp.hires.Remove(hire);
            if (comp.revenge.Count != 0 || queue.Any(x => x.FiringIncident.parms.questTag == Revenge.QuestTag))
                errors.Add("D2 prepared with pending revenge");
            if (comp.preparedForRemoval) LivingWorldMod.ReEnable(comp);
            if (!merchant.Destroyed)
            {
                merchant.SetFaction(faction);
                merchant.Disband();
            }
            foreach (var phase in new[] { PartyPhase.Outbound, PartyPhase.Returning })
            {
                var convoy = WorldParty.Launch(LWPartyDefOf.LW_Tribute, faction, town, home.Parent);
                convoy.phase = phase;
                convoy.silver = phase == PartyPhase.Returning ? 0 : 59;
                convoy.cargo[0] = 4;
                if (phase == PartyPhase.Returning) convoy.originId = -1;
                LivingWorldMod.PrepareForRemoval();
                if (comp.preparedForRemoval || !convoy.Spawned || convoy.cargo[0] != 4 || phase == PartyPhase.Outbound && convoy.silver != 59)
                    errors.Add($"D1 paid tribute lost {phase}");
                if (comp.preparedForRemoval) LivingWorldMod.ReEnable(comp);
                convoy.Disband();
            }
        }
        finally
        {
            queue.Clear();
            queue.AddRange(old);
            truces(comp) = saved;
            comp.revenge = prior;
            restore();
            if (comp.preparedForRemoval) LivingWorldMod.ReEnable(comp);
        }
        Log.Message($"[LivingWorld:test] D1/D2/D4/D5 cases=4 failures={errors.Count}");
        return errors;
    }
}
