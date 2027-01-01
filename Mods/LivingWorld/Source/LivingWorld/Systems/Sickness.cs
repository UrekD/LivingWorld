using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal enum SickNotice : byte { None, Shut }
internal enum SickKind : byte { None, Plague, GreyFlesh }

internal static class Sickness
{
    internal static bool On => !SimClock.InHistory && LivingWorldMod.Settings is { simulateEconomy: true, silentTowns: true };
    internal static bool Any => LivingWorldComponent.Instance?.sickTowns.Count > 0 && On;
    internal static bool Sick(CompSettlementLife s) => s is { sickKind: SickKind.Plague } && On;
    internal static bool Outbreak(CompSettlementLife s) => s is { greyUntil: > 0 } && TaintedFood.On;
    internal static int Age(CompSettlementLife s) => Mathf.Max(0, (SimClock.Now - s.sickSince) / GenDate.TicksPerDay);

    private const int ShutDay = 3;
    // A blocked request pauses once for the whole time the gates stay shut.
    internal static int ShutSince(CompSettlementLife s) => s.sickKind == SickKind.Plague
        ? System.Math.Min(s.gateSince, s.sickSince + ShutDay * GenDate.TicksPerDay) : s.gateSince;
    internal static bool Shut(CompSettlementLife s) => Outbreak(s) || Sick(s) && Age(s) >= ShutDay;

    internal static bool ShutAt(CompSettlementLife s, long tick) =>
        s != null && tick >= ShutSince(s) && (Outbreak(s) && tick < s.greyUntil
            || Sick(s) && tick <= s.sickSince + (long)Tuning.T.sickDays * GenDate.TicksPerDay);

    internal static bool Concerns(Settlement town) => Nearby(town) || Roots.HomesOf(town.ID, out _) != null;

    internal static bool Nearby(Settlement town)
    {
        foreach (Map map in Find.Maps)
            if (Nearby(town, map)) return true;
        return false;
    }

    internal static bool Nearby(Settlement town, Map map) => Neighbourhood.OnSurface(map)
        && Find.WorldGrid.ApproxDistanceInTiles(map.Tile, town.Tile) <= Neighbourhood.Radius(map.Tile, Shocks.FairInviteRange);

    internal static bool Warn(Settlement town) => LivingWorldMod.Settings.letterPolicy != LetterPolicy.Off && Concerns(town);

    private static void Close(CompSettlementLife s)
    {
        if (s.sickTold != SickNotice.None) return;
        s.sickTold = SickNotice.Shut;
        s.fairUntilTicks = -1;
        LivingWorldComponent.Instance.chronicle.CancelFair(s.Settlement.ID);
        Settlement town = s.Settlement;
        // The colony's own people inside are told of even with letters off.
        string held = Abroad.HeldAt(town, DaysLeft(s));
        if (!Warn(town))
        {
            if (held != null) MessageLines.Send(held, town, MessageTypeDefOf.NegativeEvent);
            return;
        }
        TaggedString text = ShutText(s);
        if (!NoTrade(s) && GreyOutbreak.Banned(s) && !GreyOutbreak.Banned(s, LWDefOf.LW_Food, TradeAction.PlayerBuys))
            text += " " + GreyOutbreak.BanLine(s);
        if (held != null) text += "\n\n" + held;
        Find.LetterStack.ReceiveLetter("LW_Sick_ShutLabel".Translate(town.Label.Named("TOWN")),
            text, LetterDefOf.NegativeEvent, town, town.Faction);
    }

    private static int DaysLeft(CompSettlementLife s) => Mathf.Max(0, Tuning.T.sickDays - Age(s));

    /// <summary>Ticks until shut gates open again, at the latest (0: they are open).</summary>
    internal static int OpensIn(CompSettlementLife s) =>
        !Shut(s) ? 0 : (int)System.Math.Max(0L, System.Math.Max(Outbreak(s) ? s.greyUntil : 0L,
            Sick(s) ? s.sickSince + (long)Tuning.T.sickDays * GenDate.TicksPerDay : 0L) - SimClock.Now);

    /// <summary>The town does not trade with the colony at all, plague or not.</summary>
    private static bool NoTrade(CompSettlementLife s) => s.Settlement.Faction.HostileTo(Faction.OfPlayer) || Sides.ShutTo(s.Settlement.Faction);

    internal static TaggedString ShutText(CompSettlementLife s) =>
        (NoTrade(s) ? "LW_Sick_ShutNoTrade" : GreyOutbreak.Banned(s) ? "LW_Sick_ShutBanned" : "LW_Sick_ShutText").Translate(s.Settlement.Label.Named("TOWN"), s.Settlement.Faction.NameColored.Named("FACTION"),
            Mathf.RoundToInt(s.sickDead).Named("DEAD"), Mathf.RoundToInt(s.sickPopulation).Named("POP"),
            Tuning.T.sickCureSilver.Named("SILVER"), CountLabel.Days(DaysLeft(s)).Named("DAYS"));

    internal static bool Allowed(CommodityDef c) => c == LWDefOf.LW_Medicine || c == LWDefOf.LW_Food;
    internal static bool Allowed(Tradeable row) => row.IsCurrency || Allowed(Commodities.Of(row.ThingDef));
    internal static bool CanTrade(CompSettlementLife s, CommodityDef c, TradeAction action) =>
        !GreyOutbreak.Banned(s, c, action) && (Allowed(c) || !Shut(s));

    internal static bool Accepts(CompSettlementLife s, Faction owner) =>
        Sick(s) && s.Active && owner != null && s.Settlement.Faction == owner;

    private static float Remaining(CompSettlementLife s) => Mathf.Max(0f, Loss(s, s.sickToll, false) - s.sickAid - s.sickCare);

    // Reserve a life against the same daily losses as medicine. Hospital has
    // already paid goodwill, so this never enters the medicine credit.
    internal static void SavedPatient(CompSettlementLife s)
    {
        if (Sick(s)) s.sickCare += Mathf.Min(1f, Remaining(s));
    }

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
        Clear(s, keepHold: true);
        int before = goodwill ? town.Faction.PlayerGoodwill : 0;
        if (goodwill)
            town.Faction.TryAffectGoodwillWith(Faction.OfPlayer, AidRequests.FilledGoodwill, canSendMessage: false,
                canSendHostilityLetter: false, reason: LWHistoryDefOf.LW_SentAid);
        int gained = goodwill ? town.Faction.PlayerGoodwill - before : 0;
        if (saved == 0 && !Concerns(town)) return;
        string text = "LW_Sick_OverMsg".Translate(town.Label.Named("TOWN"), dead.Named("COUNT")).Resolve();
        if (saved > 0) text += " " + "LW_Sick_OverThanks".Translate(saved.Named("SAVED"), town.Faction.Name.Named("FACTION")).Resolve();
        if (gained > 0) text += " " + "LW_Sick_OverGoodwill".Translate(town.Faction.Name.Named("FACTION"), gained.Named("GOODWILL")).Resolve();
        MessageLines.Send(text, town, MessageTypeDefOf.PositiveEvent);
    }

    internal static void Begin(CompSettlementLife s, float share, bool imported = false, float pollution = 0f)
    {
        if (!On || !s.Active || s.sickKind != SickKind.None) return;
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

    internal static void Hold(CompSettlementLife s, int dead)
    {
        s.gateSince = System.Math.Min(ShutSince(s), SimClock.Now);
        s.greyUntil = SimClock.Now + (long)Tuning.T.greyShutDays * GenDate.TicksPerDay;
        s.greyDead = dead;
        s.fairUntilTicks = -1;
        var world = LivingWorldComponent.Instance;
        world.chronicle.CancelFair(s.Settlement.ID);
        if (!world.sickTowns.Contains(s)) world.sickTowns.Add(s);
        GreyOutbreak.Schedule(world, s);
    }

    internal static void EndHold(CompSettlementLife s)
    {
        s.greyUntil = s.greyDead = 0;
        if (s.sickKind == SickKind.None) LivingWorldComponent.Instance?.sickTowns.Remove(s);
        if (!Shut(s)) Reopen(s, s.gateSince);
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
            else
            {
                if (s.greyUntil > 0 && (!TaintedFood.On || SimClock.Now >= s.greyUntil)) EndHold(s);
                if (Sick(s)) Step(s, Age(s));
            }
        }
    }

    // A plague brought in between two daily steps ends at its own hour, as the letter says. One that ends with a daily step is left to it.
    internal static void TickEnd(LivingWorldComponent comp)
    {
        for (int i = comp.sickTowns.Count - 1; i >= 0; i--)
        {
            CompSettlementLife s = comp.sickTowns[i];
            if (Sick(s) && s.Active && SimClock.Now > s.sickSince + (long)Tuning.T.sickDays * GenDate.TicksPerDay) Step(s, Age(s));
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
        float cared = Mathf.Min(lost, s.sickCare);
        s.sickCare -= cared;
        lost -= cared;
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

    internal static void Fall(CompSettlementLife s, string outbreak = null)
    {
        Settlement town = s.Settlement;
        Faction people = town.Faction;
        string name = town.Label;
        bool tell = outbreak != null ? LivingWorldMod.Settings.letterPolicy != LetterPolicy.Off : Warn(town);
        var known = Survivors.Enabled ? Survivors.SnapshotKnown(town, people) : new System.Collections.Generic.List<int>();
        Record(s, LWChronicleDefOf.LW_TownSilent);
        ClearReturns(s);
        Clear(s);
        TaintedFood.Clear(s);
        Roots.Notify(town, outbreak == null ? HomeNews.Silent : HomeNews.GreySilent, colonyDidIt: false, survivorIds: known);
        Survivors.Notify_SettlementFell(town, null, people, true, known, silent: true, meals: outbreak != null);
        Kin.TellFled(town, known);
        // SettlementEconomy already charged each day's meals, and Loss spent the medicine.
        // Those leaving take a day's food from what remains before the ruin snapshots it.
        CommodityDef food = LWDefOf.LW_Food;
        s.stock[food.index] = Mathf.Max(0f, s.Stock(food) - s.DailyConsumption(food));
        DestroyedSettlement ruin = SettlementOps.Raze(town, null, FallCause.Silent);
        bool swarm = SilentSwarm.Schedule(ruin, name, outbreak != null);
        string text = outbreak ?? "LW_Silent_Text".Translate(name.Named("TOWN"), people.NameColored.Named("FACTION")).Resolve();
        if (swarm) text += "\n\n" + "LW_Silent_SwarmFall".Translate().Resolve();
        if (tell)
            Find.LetterStack.ReceiveLetter("LW_Silent_Label".Translate(name.Named("TOWN")),
                text, LetterDefOf.NegativeEvent, ruin, people);
    }

    internal static string TabLine(CompSettlementLife s)
    {
        string meal = Outbreak(s) ? "LW_Grey_ShutTab".Translate(s.greyDead.Named("DEAD"),
            CountLabel.Days(Mathf.Max(0, Mathf.CeilToInt((s.greyUntil - SimClock.Now) / (float)GenDate.TicksPerDay))).Named("DAYS")).Resolve() : null;
        if (!Sick(s)) return meal;
        string plague = (Shut(s) && !GreyOutbreak.Banned(s) ? "LW_Sick_ShutTab" : "LW_Sick_Tab").Translate(
            Mathf.RoundToInt(s.sickDead).Named("DEAD"), Mathf.RoundToInt(Remaining(s)).Named("TOLL"), DaysLeft(s).Named("DAYS")).Resolve();
        return meal == null ? plague : meal + "\n" + plague;
    }

    private static void Reopen(CompSettlementLife s, int closed)
    {
        s.gateSince = int.MaxValue;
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
        if (SimClock.Now > closed) AidRequests.Resume(s, closed);
    }

    internal static void Clear(CompSettlementLife s, bool keepHold = false)
    {
        int closed = ShutSince(s);
        if (!keepHold) s.greyUntil = s.greyDead = 0;
        if (s.greyUntil == 0)
        {
            Reopen(s, closed);
            LivingWorldComponent.Instance?.sickTowns.Remove(s);
        }
        s.sickKind = SickKind.None;
        s.sickTold = SickNotice.None;
        s.sickAid = s.sickSaved = s.sickCare = 0f;
        s.patientsSent = s.lastPatient = 0;
        s.sickSince = 0;
        s.sickPopulation = s.sickShare = s.sickToll = s.sickDead = 0f;
    }

    internal static void Reset()
    {
        // Reopen once for the whole closure before the Anomaly reset can end a hold separately.
        foreach (Settlement st in Find.WorldObjects.Settlements)
            if (st.GetComponent<CompSettlementLife>() is { } s) Clear(s);
        TaintedFood.Reset();
        foreach (WorldParty p in WorldParty.All) PlagueTravel.Forget(p);
        if (LivingWorldComponent.Instance is not { } comp) return;
        foreach (IncidentContext ctx in comp.contexts) ctx.sickDue = -1;
        comp.exposedGroups.Clear();
        comp.townPatients.Clear();
        foreach (var pending in Bridge.PendingVisitOrigin) pending.Value.Visit.sickDue = -1;
    }
}
