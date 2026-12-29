using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld;

internal static partial class PlagueTravel
{
    internal static bool UsesContactTracing = ModsConfig.IsActive("urekd.contacttracing");
    private static bool OtherModSpreads => UsesContagion || UsesContactTracing;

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

    internal static string SpreadKey => UsesContagion ? "LW_Sick_SpreadContagion"
        : UsesContactTracing ? "LW_Sick_SpreadTracing" : "LW_Sick_Spread";

    internal static string Door(WorldParty p, bool prompt = false) =>
        (UsesContagion ? "LW_Sick_DoorContagion" : UsesContactTracing ? "LW_Sick_DoorTracing" : "LW_Sick_Door")
            .Translate(p.Label.CapitalizeFirst().Named("GROUP"), (p.originName ?? "?").Named("TOWN")).Resolve()
        + (prompt ? " " + "LW_Sick_Close".Translate().Resolve() + TraderKinds.Paragraph(p) : "");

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

    internal static bool PlagueDisabled() => Find.Scenario.AllParts.Any(part =>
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
        if (ctx.sickDue < 0 || comp.exposedGroups.Contains(ctx)) return;
        // A save from before contact tracking has a deadline but no roster.
        if (ctx.sickDue > 0 && ctx.sickVisitors == null && !OtherModSpreads)
        {
            if (VisitorStories.FindLord(ctx.lordId) is not Lord lord) return;
            RememberVisitors(ctx, lord);
        }
        comp.exposedGroups.Add(ctx);
    }

    private const int HalfDay = 12 * GenDate.TicksPerHour;

    // A hospital pod already carries plague. Start the same two contact checks
    // without infecting another pawn or registering a returning visitor party.
    internal static void Patient(LivingWorldComponent comp, Map map, string town, Pawn pawn)
    {
        if (OtherModSpreads) return;
        comp.exposedGroups.Add(new IncidentContext
        {
            originName = town, sickMap = map.uniqueID, sickDue = Find.TickManager.TicksGame + HalfDay,
            sickVisitors = new() { pawn.thingIDNumber }, sickContacts = new()
        });
    }

    private static bool Sick(Pawn p) => !p.Dead && !p.IsColonist && p.health.hediffSet.HasHediff(HediffDefOf.Plague);

    private static void RememberVisitors(IncidentContext ctx, Lord lord)
    {
        ctx.sickMap = lord.Map.uniqueID;
        ctx.sickVisitors = lord.ownedPawns.Where(Sick).Select(p => p.thingIDNumber).ToHashSet();
        ctx.sickContacts = new();
    }

    internal static void Contact(Pawn colonist, Pawn visitor)
    {
        if (OtherModSpreads || colonist is not { Spawned: true, IsFreeColonist: true } || visitor == null
            || visitor.MapHeld != colonist.Map || !Sick(visitor)) return;
        foreach (IncidentContext ctx in LivingWorldComponent.Instance.exposedGroups)
            if (ctx.sickMap == colonist.Map.uniqueID && ctx.sickVisitors.Contains(visitor.thingIDNumber))
                ctx.sickContacts.Add(colonist.thingIDNumber);
    }

    internal static void Tick(LivingWorldComponent comp, int now)
    {
        if (SimClock.InHistory) return;
        for (int i = comp.exposedGroups.Count - 1; i >= 0; i--)
        {
            IncidentContext ctx = comp.exposedGroups[i];
            if (Sickness.On && ContinueExposure(comp, ctx, now)) continue;
            comp.exposedGroups.RemoveAt(i);
            ctx.sickDue = -1;
            ctx.sickVisitors = ctx.sickContacts = null;
        }
    }

    private static bool ContinueExposure(LivingWorldComponent comp, IncidentContext ctx, int now)
    {
        if (ctx.sickDue == 0)
        {
            if (!comp.contexts.Contains(ctx) || VisitorStories.FindLord(ctx.lordId) is not Lord lord
                || lord.Map is not { IsPlayerHome: true }) return false;
            if (UsesContagion)
            {
                if (!PlagueDisabled()) BringPlague(lord);
                return false;
            }
            // Contact Tracing spreads the game's plague from these visitors.
            if (Infect(lord.ownedPawns, 3).Count == 0 || OtherModSpreads) return false;
            RememberVisitors(ctx, lord);
            ctx.sickDue = now + HalfDay;
            return true;
        }
        // A save can still have a contact check due when a mod is added.
        if (OtherModSpreads) return false;
        if (ctx.sickDue > now && (ctx.sickDue - now) % GenDate.TicksPerHour != 0) return true;
        return Look(ctx, now);
    }

    // Downing or arrest can remove a patient from the lord, even while they
    // are still in the colony. Only the original sick visitors can spread it.
    private static bool Look(IncidentContext ctx, int now)
    {
        if (Find.Maps.Find(m => m.uniqueID == ctx.sickMap) is not { IsPlayerHome: true } map) return false;
        bool Source(Pawn p) => ctx.sickVisitors.Contains(p.thingIDNumber) && Sick(p);
        bool here = false;
        List<Pawn> locals = map.mapPawns.FreeColonistsSpawned;
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (!Source(pawn) && !(pawn.carryTracker?.CarriedThing is Pawn carried && Source(carried))) continue;
            here = true;
            if (pawn.GetRoom() is not { ProperRoom: true, CellCount: <= 60, OpenRoofCount: 0 } room) continue;
            foreach (Pawn colonist in locals)
                if (colonist.GetRoom() == room) ctx.sickContacts.Add(colonist.thingIDNumber);
        }
        if (!here) return false;
        if (now < ctx.sickDue) return true;

        bool first = ctx.sickRemaining < 0;
        List<Pawn> cases = Infect(locals, 5, ctx);
        ctx.sickContacts.Clear();
        ctx.sickRemaining -= cases.Count;
        if (cases.Count > 0)
            MessageLines.Send("LW_Sick_Brought".Translate(cases.Count.Named("N"), (ctx.originName ?? "?").Named("TOWN")).Resolve(),
                new LookTargets(cases), MessageTypeDefOf.ThreatBig);
        ctx.sickDue += HalfDay;
        return first && ctx.sickRemaining > 0;
    }

    internal static List<Pawn> Infect(IEnumerable<Pawn> people, int divisor, IncidentContext ctx = null)
    {
        if (SimClock.InHistory || PlagueDisabled()) return new();
        IncidentDef plague = DefDatabase<IncidentDef>.GetNamed("Disease_Plague");
        var candidates = people.Where(p => p.Spawned && !p.Dead && p.RaceProps.Humanlike && p.kindDef != PawnKindDefOf.Slave
            && plague.diseaseDevelopmentStage.Has(p.DevelopmentalStage)
            && p.health.immunity.DiseaseContractChanceFactor(plague.diseaseIncident) > 0f).ToList();
        int count = Mathf.Max(1, Mathf.RoundToInt((float)candidates.Count / divisor));
        if (ctx != null)
        {
            // Fix the allowance before filtering for contact. A second look uses
            // only the balance and only contacts made since the first look.
            if (ctx.sickRemaining < 0) ctx.sickRemaining = count;
            count = ctx.sickRemaining;
            candidates.RemoveAll(p => !ctx.sickContacts.Contains(p.thingIDNumber));
        }
        if (candidates.Count == 0 || plague.Worker is not IncidentWorker_Disease worker) return new();
        return worker.ApplyToPawns(candidates.InRandomOrder().Take(count).ToList(), out _);
    }
}
