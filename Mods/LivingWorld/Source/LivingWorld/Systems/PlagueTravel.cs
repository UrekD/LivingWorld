using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld;

internal static class PlagueTravel
{
    internal static bool Marked(WorldParty p) => p is { sickFrom: >= 0 } && Sickness.On;

    internal static void Depart(WorldParty p, CompSettlementLife from)
    {
        if (!Sickness.Sick(from) || Sickness.Shut(from) || from.sickShare < 0.06f) return;
        p.sickFrom = from.Settlement.ID;
        p.sickShare = from.sickShare;
    }

    internal static void Forget(WorldParty p)
    {
        p.sickFrom = -1;
        p.sickShare = 0f;
        if (p.holdState == ArrivalHold.Screening) p.holdState = ArrivalHold.None;
    }

    // Consume the mark even if the destination is already sick. A visit with two stops
    // can pick up a new mark there, but it cannot carry the first town's plague twice.
    internal static void Reach(WorldParty p, CompSettlementLife town)
    {
        if (!Marked(p) || town == null || !town.Active || Sickness.Shut(town)) return;
        float share = p.sickShare;
        Forget(p);
        Sickness.Begin(town, share * 0.5f, imported: true);
    }

    internal static string Door(WorldParty p, bool prompt = false) =>
        "LW_Sick_Door".Translate(p.Label.Named("GROUP"), (p.originName ?? "?").Named("TOWN")).Resolve()
        + (prompt ? " " + "LW_Sick_Close".Translate().Resolve() : "");

    internal static void Decide(WorldParty p, bool admit)
    {
        if (p.Destroyed || !p.Spawned || p.holdState != ArrivalHold.Screening || !Marked(p)) return;
        p.holdState = admit ? ArrivalHold.Used : ArrivalHold.SendHome;
        if (!admit) Forget(p);
    }

    internal static void Ask(WorldParty p)
    {
        void Refuse() => Decide(p, false);
        Find.WindowStack.Add(new Dialog_MessageBox(Door(p, prompt: true), "LW_Arrival_SendHome".Translate(), Refuse,
            "LW_Sick_Admit".Translate(), () => Decide(p, true), cancelAction: Refuse));
    }

    private static bool PlagueDisabled() => Find.Scenario.AllParts.Any(part =>
        part is ScenPart_DisableIncident disabled && disabled.Incident?.defName == "Disease_Plague");

    internal static ArrivalGate Screen(WorldParty p, Map map, bool prompt = true)
    {
        if (map == null || !map.IsPlayerHome || !Find.Maps.Contains(map) || p.Tile != map.Tile) return ArrivalGate.Lost;
        if (PlagueDisabled())
        {
            Forget(p);
            return ArrivalGate.Enter;
        }
        if (p.holdState != ArrivalHold.Screening)
        {
            ArrivalHolds.Release(p);
            p.holdState = ArrivalHold.Screening;
            p.holdUntilTick = SimClock.Now + ArrivalHolds.WaitTicks;
            if (prompt) Ask(p);
        }
        if (SimClock.Now < p.holdUntilTick) return ArrivalGate.Wait;
        Decide(p, false);
        return ArrivalGate.SentHome;
    }

    // Registration can precede the final guest roster. Defer one tick, then remember
    // the deadline on the existing lord context so saving cannot restart the clock.
    internal static void Register(LivingWorldComponent comp, IncidentContext ctx)
    {
        if (ctx.sickDue >= 0 && !comp.exposedGroups.Contains(ctx)) comp.exposedGroups.Add(ctx);
    }

    internal static void Tick(LivingWorldComponent comp, int now)
    {
        for (int i = comp.exposedGroups.Count - 1; i >= 0; i--)
        {
            IncidentContext ctx = comp.exposedGroups[i];
            if (ctx.sickDue > now && Sickness.On) continue;
            comp.exposedGroups.RemoveAt(i);
            bool arrived = ctx.sickDue == 0;
            ctx.sickDue = -1;
            if (!Sickness.On || !comp.contexts.Contains(ctx) || VisitorStories.FindLord(ctx.lordId) is not Lord lord
                || lord.Map is not { IsPlayerHome: true } map) continue;
            if (arrived)
            {
                if (Infect(lord.ownedPawns, 3).Count == 0) continue;
                ctx.sickDue = now + 12 * GenDate.TicksPerHour;
                Register(comp, ctx);
            }
            else if (lord.ownedPawns.Any(p => p.Spawned && p.Map == map && p.health.hediffSet.HasHediff(HediffDefOf.Plague)))
            {
                List<Pawn> cases = Infect(map.mapPawns.FreeColonistsSpawned, 5);
                if (cases.Count > 0)
                    MessageLines.Send("LW_Sick_Brought".Translate(cases.Count.Named("N"), (ctx.originName ?? "?").Named("TOWN")).Resolve(),
                        new LookTargets(cases), MessageTypeDefOf.ThreatBig);
            }
        }
    }

    internal static List<Pawn> Infect(IEnumerable<Pawn> people, int divisor)
    {
        if (PlagueDisabled()) return new();
        IncidentDef plague = DefDatabase<IncidentDef>.GetNamed("Disease_Plague");
        var candidates = people.Where(p => p.Spawned && !p.Dead && p.RaceProps.Humanlike && p.kindDef != PawnKindDefOf.Slave
            && plague.diseaseDevelopmentStage.Has(p.DevelopmentalStage)
            && p.health.immunity.DiseaseContractChanceFactor(plague.diseaseIncident) > 0f).ToList();
        if (candidates.Count == 0 || plague.Worker is not IncidentWorker_Disease worker) return new();
        int count = Mathf.Max(1, Mathf.RoundToInt((float)candidates.Count / divisor));
        return worker.ApplyToPawns(candidates.InRandomOrder().Take(count).ToList(), out _);
    }
}
