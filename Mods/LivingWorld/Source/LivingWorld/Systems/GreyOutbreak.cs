using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal static class GreyOutbreak
{
    internal static bool Any => LivingWorldComponent.Instance?.greyTowns.Count > 0 && TaintedFood.On;
    internal static bool Banned(CompSettlementLife s) => s is { foodBanUntil: > 0 } && s.foodBanUntil > SimClock.Now && TaintedFood.On;

    // Gifts and deliveries to the town have the same direction as a player sale.
    internal static bool Banned(CompSettlementLife s, CommodityDef c, TradeAction action) =>
        c == LWDefOf.LW_Food && Banned(s)
        && (action == TradeAction.PlayerSells || action == TradeAction.PlayerBuys && !s.foodBanAllowsPurchases);

    internal static string BanReason(CompSettlementLife s, ThingDef thing, TradeAction action) =>
        Banned(s, Commodities.Of(thing), action) ? BanLine(s) : null;

    // A second cook may still be hidden. Only count the signatures the player has seen.
    private static int Revealed(CompSettlementLife s) => s is { grey: > 0 } && TaintedFood.On
        ? s.greyRevealed + (s.greySigns?.Count(Find.Anomaly.emergedBiosignatures.Contains) ?? 0) : 0;

    internal static bool Visible(CompSettlementLife s) => Revealed(s) > 0;

    internal static void NotifyKnown(CompSettlementLife s)
    {
        if (s == null || s.greyNotified || !Visible(s) || DaysLeft(s) == 0) return;
        s.greyNotified = true;
        Settlement town = s.Settlement;
        MessageLines.Send(KnownText(town), town, MessageTypeDefOf.NegativeEvent);
    }

    internal static string KnownText(Settlement town) =>
        (CanReach(town) ? "LW_Grey_Known" : "LW_Grey_KnownFar").Translate(town.Label.Named("TOWN")).Resolve();

    internal static string TabLine(CompSettlementLife s)
    {
        int count = Revealed(s);
        return count == 0 ? null : "LW_Grey_Tab".Translate(CountLabel.Of("LW_Count_People", count).Named("N"),
            CountLabel.Days(DaysLeft(s)).Named("DAYS")).Resolve();
    }

    internal static string WarnLabel(Settlement town) => "LW_Grey_Warn".Translate(town.Label.Named("TOWN")).Resolve();
    internal static string WarnText(Settlement town) => "LW_Grey_WarnText".Translate(town.Label.Named("TOWN")).Resolve();

    internal static int Threshold(float population) => Mathf.Max(Tuning.T.greyMin, Mathf.CeilToInt(population * Tuning.T.greyShare));
    internal static int DaysLeft(CompSettlementLife s) => Mathf.Max(0, Tuning.T.greyDays - (SimClock.Now - s.greySince) / GenDate.TicksPerDay);

    internal static bool CanReach(Settlement town) =>
        Find.WorldObjects.Caravans.Any(c => c.IsPlayerControlled && c.Tile == town.Tile)
        || Neighbourhood.HasRadio;

    internal static void Warn(CompSettlementLife s)
    {
        if (Visible(s) && s.Active && !s.Settlement.Faction.defeated && CanReach(s.Settlement)) Resolve(s, true);
    }

    // Deals and warnings can happen at any hour. Keep one derived deadline so that the
    // town does not get up to another day of sales or closure until the next daily step.
    internal static void Schedule(LivingWorldComponent world, CompSettlementLife s)
    {
        if (s.grey > 0)
            world.nextOutbreakCheck = System.Math.Min(world.nextOutbreakCheck, s.greySince + (long)Tuning.T.greyDays * GenDate.TicksPerDay);
        if (s.greyUntil > 0)
            world.nextOutbreakCheck = System.Math.Min(world.nextOutbreakCheck, s.greyUntil);
    }

    internal static void CheckDue(LivingWorldComponent world)
    {
        world.nextOutbreakCheck = long.MaxValue;
        for (int i = world.sickTowns.Count - 1; i >= 0; i--)
        {
            var s = world.sickTowns[i];
            if (s.greyUntil == 0) continue;
            if (!TaintedFood.On || !s.Active || SimClock.Now >= s.greyUntil) Sickness.EndHold(s);
            else Schedule(world, s);
        }
        DailyStep(world);
        foreach (var s in world.greyTowns)
            if (s.grey > 0) Schedule(world, s);
    }

    internal static void DailyStep(LivingWorldComponent world)
    {
        world.checkedSignatures = TaintedFood.On ? Find.Anomaly.emergedBiosignatures.Count : 0;
        for (int i = world.greyTowns.Count - 1; i >= 0; i--)
        {
            CompSettlementLife s = world.greyTowns[i];
            if (!TaintedFood.On || !s.Active || s.Settlement.Faction.defeated || s.grey == 0 && !Banned(s)) TaintedFood.Clear(s);
            else if (s.grey > 0 && DaysLeft(s) == 0) Resolve(s, false);
            else NotifyKnown(s);
        }
    }

    internal static int Carriers(int count, bool warned) => warned ? (count + 1) / 2 : count;

    private static void Resolve(CompSettlementLife s, bool warned)
    {
        Settlement town = s.Settlement;
        Faction owner = town.Faction;
        var world = LivingWorldComponent.Instance;
        bool knew = s.greyKnown && !warned;
        int n = Carriers(s.grey, warned);
        bool over = n >= Threshold(s.population);
        bool fall = over && Sickness.MayFall(s);
        // Consume the exposure before callbacks. Plague and its relief continue separately.
        TaintedFood.Clear(s);
        float limit = s.population * Tuning.T.silentShare;
        float loss = over ? limit + (fall ? 1f : 0f) : Mathf.Min(3f * n, limit);
        loss = Mathf.Min(loss, Mathf.Max(0f, s.population - Tuning.T.minPopulation));
        s.population -= loss;
        s.garrison *= 0.9f;
        int dead = Mathf.RoundToInt(loss);
        if (!fall)
        {
            Sickness.Hold(s, dead);
            if (!warned)
            {
                s.foodBanUntil = SimClock.Now + Tuning.T.greyBanDays * GenDate.TicksPerDay;
                s.foodBanAllowsPurchases = !knew;
                world.greyTowns.Add(s);
                AidRequests.WithdrawFood(town);
            }
        }

        int before = owner.PlayerGoodwill;
        if (knew)
            Diplomacy.AddGrudge(world.ExistingStateFor(owner), Faction.OfPlayer, 40f,
                "LW_Grudge_Meals".Translate(town.Label.Named("TOWN")).Resolve());
        if (Diplomacy.Diplomatic(owner))
            owner.TryAffectGoodwillWith(Faction.OfPlayer, -DrugTrade.GoodwillRequest(owner, warned ? 10 : knew ? 40 : 15),
                canSendMessage: false, canSendHostilityLetter: true, reason: LWHistoryDefOf.LW_InfectedMeals, lookTarget: town);
        int cost = Mathf.Max(0, before - owner.PlayerGoodwill);
        var def = LWChronicleDefOf.LW_GreyOutbreak;
        world.chronicle.RecordIfAvailable(def, def.text.Formatted(town.Label.Named("SETTLEMENT"), owner.Name.Named("FACTION"),
            dead.Named("COUNT"), Faction.OfPlayer.Name.Named("COLONY")).Resolve(), owner, wo: town, involvesPlayer: true, silent: true);
        bool discovered = DefDatabase<EntityCodexEntryDef>.GetNamedSilentFail("Metalhorror")?.Discovered == true;
        int days = Mathf.CeilToInt(Sickness.OpensIn(s) / (float)GenDate.TicksPerDay);
        string text = Letter(town, n, dead, fall, knew, warned, cost, discovered, days);
        if (fall)
        {
            s.sickDead = dead;
            Sickness.Fall(s, text);
            return;
        }
        Roots.Notify(town, HomeNews.GreyHeld);
        string held = Abroad.HeldAt(town, days);
        if (LivingWorldMod.Settings.letterPolicy == LetterPolicy.Off)
        {
            if (held != null) MessageLines.Send(held, town, MessageTypeDefOf.NegativeEvent);
            return;
        }
        if (held != null) text += "\n\n" + held;
        Find.LetterStack.ReceiveLetter("LW_Grey_Label".Translate(town.Label.Named("TOWN")), text, LetterDefOf.NegativeEvent, town, owner);
    }

    internal static string Letter(Settlement town, int n, int dead, bool fall, bool knew, bool warned, int cost, bool discovered, int days)
    {
        var name = town.Label.Named("TOWN");
        string text = (discovered ? "LW_Grey_Named" : "LW_Grey_Unknown").Translate(name, CountLabel.Of("LW_Count_People", n).Named("N")).Resolve();
        text += " " + (fall ? "LW_Grey_Silent" : "LW_Grey_Held").Translate(name, dead.Named("DEAD"),
            CountLabel.Days(days).Named("DAYS")).Resolve();
        text += "\n\n" + "LW_Grey_Source".Translate(town.Faction.NameColored.Named("FACTION"), Faction.OfPlayer.Name.Named("COLONY")).Resolve();
        if (knew) text += " " + "LW_Grey_Knew".Translate().Resolve();
        if (cost > 0) text += " " + "LW_Grey_Cost".Translate(cost.Named("G")).Resolve();
        if (!fall && !warned) text += " " + BanLine(town, Tuning.T.greyBanDays, !knew);
        return text;
    }

    internal static int BanDays(CompSettlementLife s) => Mathf.CeilToInt((s.foodBanUntil - SimClock.Now) / (float)GenDate.TicksPerDay);

    internal static string BanLine(CompSettlementLife s) =>
        BanLine(s.Settlement, BanDays(s), s.foodBanAllowsPurchases);

    private static string BanLine(Settlement town, int days, bool canBuy) =>
        (canBuy ? "LW_Grey_BanIncoming" : "LW_Grey_Ban").Translate(
            town.Label.Named("TOWN"), CountLabel.Days(days).Named("DAYS")).Resolve();
}
