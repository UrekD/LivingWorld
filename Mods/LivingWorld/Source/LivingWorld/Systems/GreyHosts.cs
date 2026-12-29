using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld;

internal static class GreyHosts
{
    private static bool Exposed(IncidentContext ctx, Lord lord)
    {
        if (!TaintedFood.On || ctx.kind == ContextKind.Raid && ctx.partyId < 0 || !Bridge.Linked(ctx, lord.faction)) return false;
        var town = (LivingWorldComponent.WorldObjectById(ctx.originId) as Settlement)?.GetComponent<CompSettlementLife>();
        return town is { Active: true, grey: >= 5 } && GreyOutbreak.DaysLeft(town) > 0;
    }

    // The visitor worker chooses a trader after making the lord. Keep the one-tick
    // delay on the context so a save during the arrival cannot skip it.
    internal static void Arriving(Lord lord, IncidentContext ctx)
    {
        if (ctx.greyDue >= 0 || Mourners.Making(lord) || lord.LordJob is LordJob_KinCollection || !Exposed(ctx, lord)) return;
        ctx.greyDue = SimClock.Now + 1;
        LivingWorldComponent.Instance.greyArrivals.Add(ctx);
    }

    internal static void Tick(LivingWorldComponent world, int now)
    {
        // A walk-in raid can make several lords on the same tick. Check for an
        // existing host and draw a new one across the whole travelling party.
        Dictionary<int, (string town, List<Pawn> people)> bands = null;
        for (int i = world.greyArrivals.Count - 1; i >= 0; i--)
        {
            var ctx = world.greyArrivals[i];
            if (ctx.greyDue > now) continue;
            world.greyArrivals.RemoveAt(i);
            ctx.greyDue = -1;
            if (!world.contexts.Contains(ctx) || VisitorStories.FindLord(ctx.lordId) is not Lord lord
                || lord.Map is not { IsPlayerHome: true } || !Exposed(ctx, lord)) continue;
            var people = lord.ownedPawns.Where(p => p.Faction == lord.faction);
            if (ctx.partyId < 0) { GiveOne(people, ctx.originName); continue; }
            bands ??= new();
            if (!bands.TryGetValue(ctx.partyId, out var band))
                bands[ctx.partyId] = band = (ctx.originName, new List<Pawn>());
            band.people.AddRange(people);
        }
        if (bands != null)
            foreach (var band in bands.Values) GiveOne(band.people, band.town);
    }

    internal static void AtDoor(WorldParty party, ChronicleEntry entry)
    {
        if (!party.greySurvivors) return;
        party.greySurvivors = false;
        if (!TaintedFood.On) return;
        var people = party.Passengers.Where(p => !p.Dead && !p.Destroyed && p.RaceProps.Humanlike).ToList();
        if (people.Count >= 3) GiveOne(people, entry.placeName);
    }

    internal static bool Eligible(Pawn p) =>
        !p.Dead && !p.Destroyed && p.Faction?.IsPlayer == false && p.RaceProps.Humanlike && p.RaceProps.IsFlesh
        && p.DevelopmentalStage.Adult() && p.kindDef != PawnKindDefOf.Slave && !p.IsQuestLodger()
        && p.mindState?.hasQuest != true && p.questTags.NullOrEmpty()
        && !DrugTrade.Known(p) && !Couriers.Reserved(p) && !Wards.IsGuest(p) && !HospitalRoster.IsPatient(p);

    private static void GiveOne(IEnumerable<Pawn> people, string town)
    {
        var group = people.ToList();
        if (group.Any(p => !p.Dead && p.RaceProps.Humanlike && MetalhorrorUtility.IsInfected(p))) return;
        if (group.Where(p => Eligible(p) && MetalhorrorUtility.CanBeInfected(p)).TryRandomElement(out Pawn pawn))
            MetalhorrorUtility.Infect(pawn, null, descResolved: "LW_Grey_Implanted".Translate(town.Named("TOWN")).Resolve());
    }
}
