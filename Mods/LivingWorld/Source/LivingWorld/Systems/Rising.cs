using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The colony pays the founders of an occupied town for its rising: for <c>risingDays</c> its people are angrier, and the day their unrest
    /// reaches <see cref="Rebellion.RiseUnrest"/> they rise without dice. If that day does not come, the silver is gone and nobody hears of it.
    /// </summary>
    public static class Rising
    {
        /// <summary>One occupied town the founders could be paid for. <c>Days</c>: until it rises, as things stand today (-1: not in the time paid for).
        /// <c>Refusal</c>: why the offer cannot be sent (null: it can).</summary>
        internal sealed record Offer(CompSettlementLife Town, Faction Founders, Faction Occupier, int Price, int TravelTicks, int Days, string Refusal);

        public static bool Enabled => LivingWorldMod.Settings is { allowConquest: true, simulateDiplomacy: true, simulateEconomy: true };

        /// <summary>The colony's silver is at work in the town: paid for, not over, and its founders still are there to take it back.</summary>
        internal static bool Backed(CompSettlementLife s) =>
            s.risingUntil >= 0 && s.risingUntil >= SimClock.Now && Enabled && s.Occupied
            && Rebellion.CanTakeBack(LivingWorldComponent.Instance?.FactionById(s.originalFactionId), s.Settlement.Faction);

        /// <summary>What the silver adds to the unrest the town drifts toward; 0 for any other town.</summary>
        public static float UnrestTerm(CompSettlementLife s) => Backed(s) ? Tuning.T.risingUnrest : 0f;

        internal static int Price(CompSettlementLife s) => Mathf.RoundToInt(Tuning.T.risingBaseSilver + Tuning.T.risingSilverPerHead * Mathf.RoundToInt(s.population));

        /// <summary>What asking for this much goodwill with the colony changes today: with vanilla's own adjustment, the limits and a quest's lock.</summary>
        internal static int GoodwillChange(Faction f, int ask)
        {
            Faction player = Faction.OfPlayer;
            if (!f.CanChangeGoodwillFor(player, ask)) return 0;
            int now = f.BaseGoodwillWith(player);
            // The adjustment fills vanilla's cache when it is empty, which a preview must not.
            int change = PlayerDiplomacy.PreviewGoodwillCap(f).HasValue ? f.CalculateAdjustedGoodwillChange(player, ask) : ask;
            return Mathf.Clamp(now + change, -100, 100) - now;
        }

        /// <summary>
        /// The day from now on which the town rises if the silver gets there after <paramref name="travelTicks"/>, as things stand today; -1 when it does not
        /// in the time paid for. The town's own daily step on one copy carries its stores and prosperity forward.
        /// </summary>
        internal static int DaysToRise(LivingWorldComponent comp, CompSettlementLife s, int travelTicks)
        {
            FactionState owner = comp.ExistingStateFor(s.Settlement.Faction);
            bool atWar = comp.AtWar(owner);
            int travel = Mathf.CeilToInt(Mathf.Max(0, travelTicks) / (float)GenDate.TicksPerDay);
            CompSettlementLife trial = s.Trial();
            for (int day = 1; day <= travel + Tuning.T.risingDays; day++)
            {
                // The daily step does not know that addicts recover (DrugTrade.DailyStep): without this their unrest would last for ever.
                trial.hooked = s.hooked * Mathf.Pow(1f - 1f / Tuning.T.drugRecoveryDays, LivingWorldMod.Settings.pace * (day - 1));
                trial.occupiedSinceTicks = (int)System.Math.Max(int.MinValue, s.occupiedSinceTicks - (long)day * GenDate.TicksPerDay);
                trial.risingUntil = day > travel ? int.MaxValue : -1;
                SettlementEconomy.DailyStep(trial, owner, LivingWorldMod.Settings.pace, atWar);
                if (day > travel && trial.unrest >= Rebellion.RiseUnrest) return day;
            }
            return -1;
        }

        /// <summary>The offer for one town, or null when its founders cannot take it back by a rising at all.</summary>
        internal static Offer OfferFor(LivingWorldComponent comp, Faction founders, CompSettlementLife s, int travelTicks)
        {
            if (!Enabled || founders == null || s == null || !s.Active || !s.HasEconomyProfile || !s.Occupied || s.originalFactionId != founders.loadID) return null;
            Faction occupier = s.Settlement.Faction;
            if (!Rebellion.CanTakeBack(founders, occupier) || Rebellion.TiedDown(s.Settlement, occupier)) return null;
            int days = DaysToRise(comp, s, travelTicks);
            string town = s.Settlement.Label;
            string refusal = Backed(s) ? "LW_Rising_Already".Translate(town.Named("TOWN")).Resolve()
                : days < 0 ? "LW_Rising_NoHope".Translate(town.Named("TOWN")).Resolve() : null;
            return new Offer(s, founders, occupier, Price(s), travelTicks, days, refusal);
        }

        /// <summary>Every occupied town these founders could be paid for: the ones that would rise first, the soonest on top.</summary>
        internal static List<Offer> Offers(LivingWorldComponent comp, Faction founders, int travelTicks) =>
            comp.activeSettlements.Select(s => OfferFor(comp, founders, s, travelTicks)).Where(o => o != null)
                .OrderBy(o => o.Refusal != null).ThenBy(o => o.Days).ThenBy(o => o.Town.parent.ID).ToList();

        /// <summary>The line on the unrest the town rises at, the day it gets there, and what the colony pays and earns.</summary>
        internal static string Describe(Offer o)
        {
            NamedArgument town = o.Town.Settlement.Label.Named("TOWN"), occupier = o.Occupier.Name.Named("OCCUPIER"),
                line = Rebellion.RiseUnrest.ToStringPercent().Named("LINE"), now = o.Town.unrest.ToStringPercent().Named("NOW");
            if (o.Refusal != null) return "LW_Rising_Line".Translate(town, occupier, line, now).Resolve();
            LivingWorldTuningDef t = Tuning.T;
            string outcome = SettlementOps.SettlementCount(o.Occupier) == 1
                ? "LW_Rising_Fall".Translate(occupier).Resolve()
                : "LW_Rising_Loss".Translate(occupier, GoodwillChange(o.Occupier, t.risingOccupierGoodwill).ToStringWithSign().Named("LOSS")).Resolve();
            return "LW_Rising_Preview".Translate(town, occupier, line, now, CountLabel.Days(o.Days).Named("DAYS"), CountLabel.Days(t.risingDays).Named("LIMIT"),
                outcome.Named("OUTCOME"), o.Founders.Name.Named("FOUNDERS"),
                GoodwillChange(o.Founders, t.risingFounderGoodwill).ToStringWithSign().Named("GAIN")).Resolve();
        }

        /// <summary>Sends the envoy with the silver, if the offer still stands as it is shown.</summary>
        internal static WorldParty Send(LivingWorldComponent comp, Offer shown)
        {
            Offer o = OfferFor(comp, shown.Founders, shown.Town, shown.TravelTicks);
            if (o == null || o.Refusal != null || o.Occupier != shown.Occupier || o.Price != shown.Price) return null;
            return PlayerDiplomacy.Send(o.Founders, EnvoyMission.PlayerBackRising, o.Price, o.Occupier, recordId: o.Town.parent.ID);
        }

        /// <summary>Daily, after the towns' own step: every backed town at the line rises today; a time that ran out ends without news.</summary>
        internal static void DailyStep(LivingWorldComponent comp)
        {
            List<CompSettlementLife> due = null;
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (s.risingUntil < 0) continue;
                if (s.risingUntil < SimClock.Now) s.risingUntil = -1;
                else if (s.unrest >= Rebellion.RiseUnrest) (due ??= new List<CompSettlementLife>()).Add(s);
            }
            if (due == null) return;
            foreach (CompSettlementLife s in due)
                if (comp.CanAllocate && s.Active && Backed(s) && !Rebellion.TiedDown(s.Settlement, s.Settlement.Faction)) Rise(comp, s);
        }

        private static void Rise(LivingWorldComponent comp, CompSettlementLife s)
        {
            LivingWorldTuningDef t = Tuning.T;
            Settlement town = s.Settlement;
            Faction occupier = town.Faction, founders = comp.FactionById(s.originalFactionId), player = Faction.OfPlayer;
            s.risingUntil = -1; // before anything can fail: it is answered for once
            Rebellion.Liberate(comp, s, occupier, founders, backed: true);
            Diplomacy.AddGrudge(comp.ExistingStateFor(occupier), player, t.risingGrudge, "LW_Grudge_BackedRising".Translate(town.Label).Resolve());
            occupier.TryAffectGoodwillWith(player, t.risingOccupierGoodwill, reason: LWHistoryDefOf.LW_PaidForRising, lookTarget: town);
            founders.TryAffectGoodwillWith(player, t.risingFounderGoodwill, reason: LWHistoryDefOf.LW_BackedOurRising, lookTarget: town);
        }
    }
}
