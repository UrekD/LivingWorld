using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>What a settlement thinks of the colony, from how its visitors and merchants were treated (goodwill gained
    /// or lost during a visit); fame gives better prices there and is talked about in the chronicle.</summary>
    public static class Fame
    {
        public static void Notify_VisitEnded(IncidentContext ctx, CompSettlementLife home, int goodwillDelta)
        {
            if (goodwillDelta == 0) return;
            home.fame = Mathf.Clamp(home.fame + goodwillDelta / 60f, -1f, 1f);
            if (Mathf.Abs(goodwillDelta) < 4 || ctx.pawnsExited == 0) return; // nobody left the map: nobody tells of the stay
            ChronicleEventDef def = goodwillDelta > 0 ? LWChronicleDefOf.LW_GuestsPraised : LWChronicleDefOf.LW_GuestsComplained;
            Faction f = home.Settlement.Faction;
            LivingWorldComponent.Instance.chronicle.Record(def, def.text.Formatted((ctx.originName ?? home.Settlement.Label).Named("ORIGIN"),
                (ctx.mapLabel ?? "?").Named("COLONY"), f.Name.Named("FACTION")).Resolve(), f, Faction.OfPlayer, home.Settlement);
        }

        /// <summary>The colony paid goodwill for a caravan or for help: that is no doing of the guests', so their visit does not count it.</summary>
        internal static void Notify_GoodwillSpent(Faction f, int change)
        {
            if (change == 0 || LivingWorldComponent.Instance?.contexts is not { } contexts) return;
            foreach (IncidentContext ctx in contexts)
                if (ctx.kind == ContextKind.Visit && ctx.factionId == f.loadID) ctx.goodwillAtStart += change;
        }

        /// <summary>The colony gave something to a town or to a trader of the faction: what that did to the goodwill says nothing of a
        /// stay of visitors from another town.</summary>
        internal static void Notify_Gift(Faction f, int townId, int lordId, int goodwillBefore)
        {
            if (LivingWorldComponent.Instance is not { } comp || f == null || !f.HasGoodwill) return;
            int change = f.PlayerGoodwill - goodwillBefore;
            if (change == 0) return;
            foreach (IncidentContext ctx in comp.contexts)
                if (ctx.kind == ContextKind.Visit && ctx.factionId == f.loadID && ctx.originId != townId && (lordId < 0 || ctx.lordId != lordId)) ctx.goodwillAtStart += change;
        }

        /// <summary>Price bonus for the player in this settlement's market: buy cheaper, sell dearer when famous there.</summary>
        public static float PriceMultiplier(CompSettlementLife home, bool playerBuys) =>
            home == null ? 1f : 1f + (playerBuys ? -0.08f : 0.08f) * home.fame;

        // ---- What fame is worth, in words (UI only: these read, they never write) ---------------------------------

        internal const float ShownFrom = 0.05f;

        /// <summary>The colony's name there is worth a mention: a twentieth either way.</summary>
        public static bool Shown(CompSettlementLife life) => life != null && Mathf.Abs(life.fame) >= ShownFrom;

        /// <summary>How far fame moves the prices there, as a fraction (the same buying and selling), before scarcity and fairs.</summary>
        public static float PricePercent(CompSettlementLife life) => Mathf.Abs(1f - PriceMultiplier(life, playerBuys: true));

        private static string Percent(CompSettlementLife life) => PricePercent(life).ToStringPercent("0.#");

        /// <summary>The town may send visitors to the colony (the daily check's own tests;
        /// <see cref="Neighbours.Eligible(CompSettlementLife, Map)"/>); costly, so per-frame callers keep the answer.</summary>
        internal static bool MayVisit(CompSettlementLife life) => Neighbourhood.Home is { } home && Neighbours.Eligible(life, home);

        /// <summary>The town tab's line: the name, the price effect (market prices on) and, for a good name, the visits
        /// (null when fame is too small to mention).</summary>
        public static string Line(CompSettlementLife life) => Line(life, null);

        /// <summary>As <see cref="Line(CompSettlementLife)"/>, with <paramref name="mayVisit"/> the answer of
        /// <see cref="MayVisit"/> when the caller has it (null: ask).</summary>
        internal static string Line(CompSettlementLife life, bool? mayVisit)
        {
            if (!Shown(life)) return null;
            string town = life.Settlement.Label, fame = life.fame.ToStringPercent();
            string text = "LW_Fame_Line".Translate(town.Named("TOWN"), fame.Named("FAME")).Resolve();
            if (LivingWorldMod.Settings.marketPrices) text += (life.fame > 0f ? "LW_Fame_Good" : "LW_Fame_Bad").Translate(Percent(life).Named("PCT")).Resolve();
            if (life.fame > 0f && LivingWorldMod.Settings.worldParties && (mayVisit ?? MayVisit(life))) text += "LW_Fame_Visits".Translate().Resolve();
            return text;
        }

        /// <summary>The short form for the inspect line of a visitor (null when fame is too small to mention).</summary>
        public static string ShortLine(CompSettlementLife life)
        {
            if (!Shown(life)) return null;
            string text = "LW_Fame_Short".Translate(life.Settlement.Label.Named("TOWN"), life.fame.ToStringPercent().Named("FAME")).Resolve();
            if (LivingWorldMod.Settings.marketPrices) text += (life.fame > 0f ? "LW_Fame_ShortGood" : "LW_Fame_ShortBad").Translate(Percent(life).Named("PCT")).Resolve();
            return text;
        }

        /// <summary>The price tooltip's line: whether the name there makes this price better or worse for the player and
        /// by how much (null when fame is too small to mention).</summary>
        public static string PriceLine(CompSettlementLife life, bool playerBuys)
        {
            if (!Shown(life)) return null;
            bool better = playerBuys ? PriceMultiplier(life, playerBuys: true) < 1f : PriceMultiplier(life, playerBuys: false) > 1f;
            return (better ? "LW_Fame_Price" : "LW_Fame_PriceBad").Translate(life.Settlement.Label.Named("TOWN"), life.fame.ToStringPercent().Named("FAME"), Percent(life).Named("PCT")).Resolve();
        }
    }

    [HarmonyPatch(typeof(Faction), nameof(Faction.TryAffectGoodwillWith))]
    internal static class Patch_Faction_GoodwillSpent
    {
        private static void Prefix(Faction __instance, Faction other, HistoryEventDef reason, out (Faction faction, int goodwill) __state)
        {
            __state = default;
            if (reason == null || other == null || reason != HistoryEventDefOf.RequestedTrader && reason != HistoryEventDefOf.RequestedOrbitalTrader
                && reason != HistoryEventDefOf.RequestedMilitaryAid) return;
            Faction f = __instance.IsPlayer ? other : other.IsPlayer ? __instance : null;
            if (f != null) __state = (f, f.PlayerGoodwill);
        }

        private static void Postfix((Faction faction, int goodwill) __state)
        {
            if (__state.faction is { } f) Fame.Notify_GoodwillSpent(f, f.PlayerGoodwill - __state.goodwill);
        }
    }

    /// <summary>A gift by drop pod, with the prisoners in it who go free: <see cref="Fame.Notify_Gift"/>.</summary>
    [HarmonyPatch(typeof(FactionGiftUtility), nameof(FactionGiftUtility.GiveGift), typeof(List<ActiveTransporterInfo>), typeof(Settlement))]
    public static class Patch_FactionGiftUtility_GiveGift_Fame
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Settlement giveTo, out int? __state) => __state = giveTo?.Faction is { HasGoodwill: true } f ? f.PlayerGoodwill : null;

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(Settlement giveTo, int? __state)
        {
            try
            {
                if (__state is int before) Fame.Notify_Gift(giveTo.Faction, giveTo.ID, -1, before);
            }
            catch (Exception e)
            {
                LWLog.Error("gift by pod: " + e);
            }
        }
    }

    /// <summary>A gift in the trade window, to a town or to a trader on the map: <see cref="Fame.Notify_Gift"/>.</summary>
    [HarmonyPatch(typeof(FactionGiftUtility), nameof(FactionGiftUtility.GiveGift), typeof(List<Tradeable>), typeof(Faction), typeof(GlobalTargetInfo))]
    public static class Patch_FactionGiftUtility_GiveGift_Traded_Fame
    {
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Faction giveTo, out int? __state) => __state = giveTo is { HasGoodwill: true } ? giveTo.PlayerGoodwill : null;

        [HarmonyPriority(Priority.Last)]
        public static void Postfix(Faction giveTo, int? __state)
        {
            try
            {
                if (__state is int before) Fame.Notify_Gift(giveTo, (TradeSession.trader as Settlement)?.ID ?? -1, (TradeSession.trader as Pawn)?.GetLord()?.loadID ?? -1, before);
            }
            catch (Exception e)
            {
                LWLog.Error("gift in a trade: " + e);
            }
        }
    }
}
