using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal enum SickNotice : byte { None, Shut }
internal enum SickKind : byte { None, Plague }

internal static class Sickness
{
    internal static bool On => !SimClock.InHistory && LivingWorldMod.Settings is { simulateEconomy: true, silentTowns: true };
    internal static bool Any => LivingWorldComponent.Instance?.sickTowns.Count > 0 && On;
    internal static bool Sick(CompSettlementLife s) => s is { sickKind: SickKind.Plague } && On;
    private static int Age(CompSettlementLife s) => Mathf.Max(0, (SimClock.Now - s.sickSince) / GenDate.TicksPerDay);

    private const int ShutDay = 3;
    internal static int ShutSince(CompSettlementLife s) => s.sickSince + ShutDay * GenDate.TicksPerDay;
    internal static bool Shut(CompSettlementLife s) => Sick(s) && Age(s) >= ShutDay;

    internal static bool ShutAt(CompSettlementLife s, long tick) =>
        Sick(s) && tick >= ShutSince(s) && tick <= s.sickSince + (long)Tuning.T.sickDays * GenDate.TicksPerDay;

    internal static bool Concerns(Settlement town)
    {
        foreach (Map map in Find.Maps)
            if (Neighbourhood.OnSurface(map) && Find.WorldGrid.ApproxDistanceInTiles(map.Tile, town.Tile)
                <= Neighbourhood.Radius(map.Tile, Shocks.FairInviteRange)) return true;
        return Roots.HomesOf(town.ID, out _) != null;
    }

    internal static bool Warn(Settlement town) => LivingWorldMod.Settings.letterPolicy != LetterPolicy.Off && Concerns(town);

    private static void Close(CompSettlementLife s)
    {
        if (s.sickTold != SickNotice.None) return;
        s.sickTold = SickNotice.Shut;
        s.fairUntilTicks = -1;
        LivingWorldComponent.Instance.chronicle.CancelFair(s.Settlement.ID);
        Settlement town = s.Settlement;
        if (!Warn(town)) return;
        Find.LetterStack.ReceiveLetter("LW_Sick_ShutLabel".Translate(town.Label.Named("TOWN")),
            ShutText(s), LetterDefOf.NegativeEvent, town, town.Faction);
    }

    private static int DaysLeft(CompSettlementLife s) => Mathf.Max(0, Tuning.T.sickDays - Age(s));

    internal static TaggedString ShutText(CompSettlementLife s) =>
        "LW_Sick_ShutText".Translate(s.Settlement.Label.Named("TOWN"), s.Settlement.Faction.NameColored.Named("FACTION"),
            Mathf.RoundToInt(s.sickDead).Named("DEAD"), Mathf.RoundToInt(s.sickPopulation).Named("POP"),
            Tuning.T.sickCureSilver.Named("SILVER"), CountLabel.Days(DaysLeft(s)).Named("DAYS"));

    internal static bool Allowed(CommodityDef c) => c == LWDefOf.LW_Medicine || c == LWDefOf.LW_Food;
    internal static bool Allowed(Tradeable row) => row.IsCurrency || Allowed(Commodities.Of(row.ThingDef));
    internal static bool CanTrade(CompSettlementLife s, CommodityDef c) => Allowed(c) || !Shut(s);

    internal static bool Accepts(CompSettlementLife s, Faction owner) =>
        Sick(s) && s.Active && owner != null && s.Settlement.Faction == owner;

    private static float Remaining(CompSettlementLife s) => Mathf.Max(0f, Loss(s, s.sickToll, false) - s.sickAid);

    internal static float ReserveValue(CompSettlementLife s, float silver) =>
        Sick(s) ? Mathf.Min(silver, Remaining(s) * Tuning.T.sickCureSilver) : 0f;

    internal static string Tooltip(CompSettlementLife s, ThingDef def)
    {
        if (!Accepts(s, TradeSession.trader?.Faction) || Commodities.Of(def) != LWDefOf.LW_Medicine) return null;
        float cures = ReserveValue(s, DrugTrade.Medicine(TradeSession.deal?.AllTradeables)) / Tuning.T.sickCureSilver;
        return "LW_Sick_TipCure".Translate(s.Settlement.Label.Named("TOWN"), Tuning.T.sickCureSilver.Named("SILVER"),
            Mathf.RoundToInt(cures).Named("N")).Resolve();
    }

    // Set the colony's medicine aside so the market cannot spend the same medicine again.
    // Count only lives actually saved, after the town has treated its own cases each day.
    internal static float Aid(CompSettlementLife s, float silver)
    {
        float reserved = ReserveValue(s, silver);
        s.sickAid += reserved / Tuning.T.sickCureSilver;
        return reserved;
    }

    // Spend inherited doses first. The offset survives a reload and is replaced on each conquest.
    internal static void ChangedOwner(CompSettlementLife s)
    {
        s.sickSaved = -s.sickAid;
        ClearReturns(s);
    }

    // Groups without a world party have no cargo holder to wait outside in.
    internal static bool WaitOutside(CompSettlementLife s, float strength, float silver, float trade = 0f)
    {
        if (!Shut(s)) return false;
        int owner = s.Settlement.Faction.loadID;
        if (s.waitingOwner != owner) ClearReturns(s);
        s.waitingOwner = owner;
        s.waitingStrength += strength;
        s.waitingSilver += silver;
        s.waitingTrade += trade;
        return true;
    }

    private static void ClearReturns(CompSettlementLife s)
    {
        s.waitingOwner = -1;
        s.waitingStrength = s.waitingSilver = s.waitingTrade = 0f;
    }

    private static void Recover(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        int dead = Mathf.RoundToInt(s.sickDead), saved = Mathf.Max(0, Mathf.RoundToInt(s.sickSaved));
        bool goodwill = saved > 0 && s.sickSaved * 2f >= s.sickDead;
        Record(s, LWChronicleDefOf.LW_SicknessOver, saved > 0);
        Clear(s);
        if (goodwill)
            town.Faction.TryAffectGoodwillWith(Faction.OfPlayer, AidRequests.FilledGoodwill, canSendMessage: false,
                canSendHostilityLetter: false, reason: LWHistoryDefOf.LW_SentAid);
        if (saved == 0 && !Concerns(town)) return;
        string text = "LW_Sick_OverMsg".Translate(town.Label.Named("TOWN"), dead.Named("COUNT")).Resolve();
        if (saved > 0) text += " " + "LW_Sick_OverThanks".Translate(saved.Named("SAVED"), town.Faction.Name.Named("FACTION")).Resolve();
        MessageLines.Send(text, town, MessageTypeDefOf.PositiveEvent);
    }

    internal static void Begin(CompSettlementLife s, float share, bool imported = false, float pollution = 0f)
    {
        if (!On || !s.Active || Sick(s)) return;
        s.sickKind = SickKind.Plague;
        var sick = LivingWorldComponent.Instance.sickTowns;
        if (!sick.Contains(s)) sick.Add(s);
        s.sickSince = SimClock.Now;
        s.sickPopulation = s.population;
        s.sickToll = s.population * share;
        s.sickShare = imported ? 0f : share;
        s.prosperity = Mathf.Clamp01(s.prosperity - 0.12f);
        s.garrison *= 0.85f;
        Record(s, LWChronicleDefOf.LW_SicknessBegan, polluted: Dlc.Xenotypes && pollution >= Tuning.T.pollutionChronicle);
    }

    private static void Record(CompSettlementLife s, ChronicleEventDef def, bool helped = false, bool polluted = false)
    {
        Settlement st = s.Settlement;
        LivingWorldComponent.Instance.chronicle.RecordIfAvailable(def, (polluted ? "LW_SicknessPollution".Translate() : (TaggedString)def.text).Formatted(st.Label.Named("SETTLEMENT"),
            st.Faction.Name.Named("FACTION"), Mathf.RoundToInt(s.sickDead).Named("COUNT")).Resolve(),
            helped ? Faction.OfPlayer : st.Faction, helped ? st.Faction : null, wo: st, silent: true);
    }

    // Only the base toll rolls forward. Hunger and a shortage of medicine affect today's share alone.
    // The town treats the extra cases first, leaving the old loss in a well-supplied town.
    private static float Loss(CompSettlementLife s, float portion, bool spend)
    {
        float cases = portion * (s.hunger > 0.2f || s.famineDays > 0 ? 2f : 1f);
        CommodityDef med = LWDefOf.LW_Medicine;
        float cost = Tuning.T.sickCureSilver / (float)med.silverPerUnit;
        float treated = Mathf.Min(cases, s.Stock(med) / cost);
        if (spend && treated > 0f) s.stock[med.index] = Mathf.Max(0f, s.Stock(med) - treated * cost);
        return cases * 2f - treated;
    }

    internal static void DailyStep(LivingWorldComponent comp)
    {
        for (int i = comp.sickTowns.Count - 1; i >= 0; i--)
        {
            CompSettlementLife s = comp.sickTowns[i];
            if (!On || !s.Active) Clear(s);
            else if (Sick(s)) Step(s, Age(s));
        }
    }

    internal static void Step(CompSettlementLife s, int day)
    {
        if (!Sick(s) || day < 1) return;
        float portion = s.sickToll / Mathf.Max(1, Tuning.T.sickDays - day + 1);
        s.sickToll -= portion;
        float lost = Mathf.Min(Loss(s, portion, true), Mathf.Max(0f, s.population - Tuning.T.minPopulation));
        float saved = Mathf.Min(lost, s.sickAid);
        s.sickAid -= saved;
        s.sickSaved += saved;
        lost -= saved;
        float limit = s.sickPopulation * Tuning.T.silentShare;
        bool crossed = s.sickDead + lost > limit && !Mathf.Approximately(s.sickDead + lost, limit);
        bool fall = crossed && MayFall(s);
        if (crossed && !fall) lost = Mathf.Max(0f, limit - s.sickDead);
        s.population -= lost;
        s.sickDead += lost;
        if (day >= ShutDay) Close(s);
        if (fall) Fall(s);
        else if (crossed || day >= Tuning.T.sickDays) Recover(s);
    }

    // Conquest sometimes allows the last town to fall. Sickness never does.
    internal static bool MayFall(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        return s.Active && SettlementOps.SettlementCount(town.Faction) > 1 && SettlementOps.CanFall(town)
            && SettlementOps.CapitalOf(town.Faction) != town;
    }

    private static void Fall(CompSettlementLife s)
    {
        Settlement town = s.Settlement;
        Faction people = town.Faction;
        string name = town.Label;
        bool tell = Warn(town);
        var known = Survivors.Enabled ? Survivors.SnapshotKnown(town, people) : new System.Collections.Generic.List<int>();
        Record(s, LWChronicleDefOf.LW_TownSilent);
        ClearReturns(s);
        Clear(s);
        Roots.Notify(town, HomeNews.Silent, colonyDidIt: false, survivorIds: known);
        Survivors.Notify_SettlementFell(town, null, people, true, known, silent: true);
        Kin.TellFled(town, known);
        // SettlementEconomy already charged each day's meals, and Loss spent the medicine.
        // Those leaving take a day's food from what remains before the ruin snapshots it.
        CommodityDef food = LWDefOf.LW_Food;
        s.stock[food.index] = Mathf.Max(0f, s.Stock(food) - s.DailyConsumption(food));
        DestroyedSettlement ruin = SettlementOps.Raze(town, null, FallCause.Silent);
        if (tell)
            Find.LetterStack.ReceiveLetter("LW_Silent_Label".Translate(name.Named("TOWN")),
                "LW_Silent_Text".Translate(name.Named("TOWN"), people.NameColored.Named("FACTION")), LetterDefOf.NegativeEvent, ruin, people);
    }

    internal static string TabLine(CompSettlementLife s) => !Sick(s) ? null :
        (Shut(s) ? "LW_Sick_ShutTab" : "LW_Sick_Tab").Translate(Mathf.RoundToInt(s.sickDead).Named("DEAD"), Mathf.RoundToInt(Remaining(s)).Named("TOLL"),
            DaysLeft(s).Named("DAYS")).Resolve();

    internal static void Clear(CompSettlementLife s)
    {
        if (s.waitingOwner >= 0)
        {
            bool pay = s.Active && s.Settlement.Faction?.loadID == s.waitingOwner;
            float strength = s.waitingStrength, silver = s.waitingSilver, trade = s.waitingTrade;
            ClearReturns(s);
            if (pay)
            {
                s.garrison += strength;
                Trade.Earn(LivingWorldComponent.Instance, s.Settlement, silver, trade);
            }
        }
        if (s.sickKind != SickKind.None && SimClock.Now > ShutSince(s))
            AidRequests.Resume(s, ShutSince(s));
        s.sickKind = SickKind.None;
        LivingWorldComponent.Instance?.sickTowns.Remove(s);
        s.sickTold = SickNotice.None;
        s.sickAid = s.sickSaved = 0f;
        s.sickSince = 0;
        s.sickPopulation = s.sickShare = s.sickToll = s.sickDead = 0f;
    }

    internal static void Reset()
    {
        foreach (Settlement st in Find.WorldObjects.Settlements)
            if (st.GetComponent<CompSettlementLife>() is { } s) Clear(s);
        foreach (WorldParty p in WorldParty.All) PlagueTravel.Forget(p);
        if (LivingWorldComponent.Instance is not { } comp) return;
        foreach (IncidentContext ctx in comp.contexts) ctx.sickDue = -1;
        comp.exposedGroups.Clear();
        foreach (int faction in new System.Collections.Generic.List<int>(Bridge.PendingVisitOrigin.Keys))
        {
            var pending = Bridge.PendingVisitOrigin[faction];
            Bridge.PendingVisitOrigin[faction] = (pending.originId, pending.tick, false);
        }
    }
}
