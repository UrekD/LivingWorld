using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;

namespace LivingWorld;

internal sealed class TaintedFood
{
    internal static bool On => Sickness.On && LivingWorldMod.Settings.anomalyTowns && ModsConfig.AnomalyActive
        && Find.Storyteller?.difficulty?.AnomalyPlaystyleDef?.enableAnomalyContent == true
        && Find.Anomaly is { QuestlineEnded: false } && !LivingWorldMod.PreparingForRemoval
        && LivingWorldComponent.Instance is { preparedForRemoval: false };

    // Resolve only on the first infected sale. The public count still works if vanilla renames the list.
    private static class Sources
    {
        private static readonly FieldInfo field = typeof(CompMetalhorrorInfectible).GetField("infectedPawns",
            BindingFlags.Instance | BindingFlags.NonPublic);
        internal static List<Pawn> Read(CompMetalhorrorInfectible comp) => field?.GetValue(comp) as List<Pawn>;
    }

    private sealed record Stack(Thing Item, int Count, List<Pawn> Cooks);
    private readonly List<Stack> stacks = new();

    internal static void Capture(ref TaintedFood meals, Thing item)
    {
        if (item.TryGetComp<CompMetalhorrorInfectible>() is not { Infections: > 0 } comp) return;
        meals ??= new();
        meals.stacks.Add(new Stack(item, comp.Infections, Sources.Read(comp) is { } cooks ? new(cooks) : null));
    }

    // A visiting trader appends the sold cooks on merge. Vanilla SplitOff would
    // remove just one random cook, possibly from the trader's original meals.
    internal static void UseMerged(Thing stack, int count, int older)
    {
        if (Sources.Read(stack.TryGetComp<CompMetalhorrorInfectible>()) is { } cooks && cooks.Count > older)
            cooks.RemoveRange(older, cooks.Count - older);
        stack.stackCount -= count;
    }

    // Verify calls this only for rows fully accounted for on both sides, before any market use.
    // Vanilla removes a random entry on split. Subtract the remaining cooks as a multiset.
    internal void Notify_Deal(CompSettlementLife s, List<Thing> goods)
    {
        if (!On || !s.Active || s.Settlement.Faction != TradeSession.trader?.Faction) return;
        foreach (var (item, count, cooks) in stacks)
        {
            var left = item.Destroyed || goods.Contains(item) ? null : item.TryGetComp<CompMetalhorrorInfectible>();
            int given = count - (left?.Infections ?? 0);
            if (given <= 0) continue;
            if (s.grey == 0)
            {
                s.greySince = SimClock.Now;
                if (s.foodBanUntil == 0) LivingWorldComponent.Instance.greyTowns.Add(s);
            }
            s.grey += given;
            GreyOutbreak.Schedule(LivingWorldComponent.Instance, s);
            if (cooks == null) continue;
            if (left != null && Sources.Read(left) is { } remaining)
                foreach (Pawn cook in remaining) cooks.Remove(cook);
            if (cooks.Count != given) continue;
            foreach (Pawn cook in cooks)
            {
                if (cook == null) continue;
                var implant = cook.health?.hediffSet.GetFirstHediff<Hediff_MetalhorrorImplant>();
                if (implant == null)
                {
                    // After emergence the game removes the implant. A lost reference alone reveals nothing.
                    s.greyKnown = true;
                    if (Find.Anomaly.emergedBiosignatures.Count > 0) s.greyRevealed++;
                    continue;
                }
                s.greyKnown |= implant.Visible;
                s.greySigns ??= new();
                s.greySigns.Add(implant.Biosignature);
            }
        }
        GreyOutbreak.NotifyKnown(s);
    }

    internal static void Clear(CompSettlementLife s)
    {
        s.grey = s.greySince = s.foodBanUntil = 0;
        s.foodBanAllowsPurchases = false;
        s.greyKnown = false;
        s.greyNotified = false;
        s.greyRevealed = 0;
        s.greySigns = null;
        LivingWorldComponent.Instance?.greyTowns.Remove(s);
    }

    internal static void Reset()
    {
        if (LivingWorldComponent.Instance is { } world)
        {
            world.nextOutbreakCheck = long.MaxValue;
            world.silentSwarms.Clear();
            foreach (var ctx in world.contexts) ctx.greyDue = -1;
            world.greyArrivals.Clear();
            if (world.survivorParty != null) world.survivorParty.greySurvivors = false;
        }
        foreach (var town in Find.WorldObjects.Settlements)
            if (town.GetComponent<CompSettlementLife>() is { } s)
            {
                if (s.greyUntil > 0) Sickness.EndHold(s);
                Clear(s);
            }
    }
}
