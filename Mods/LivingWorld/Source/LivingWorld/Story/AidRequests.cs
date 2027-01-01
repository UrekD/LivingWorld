using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>A settlement in need asks the colony for a commodity; selling it to them (or their merchants) fulfils it.</summary>
    public class AidRequest : IExposable
    {
        public int id;
        public int settlementId = -1;
        public int issuerFactionId = -1;
        public string settlementName;
        public CommodityDef commodity;
        /// <summary>Silver worth of goods wanted.</summary>
        public float wanted;
        public float delivered;
        public int deadlineTicks;
        public bool done;
        public bool expiredByDeadline, renewed;

        public bool Expired => !done && Find.TickManager.TicksGame > deadlineTicks && !AidRequests.Paused(this);

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref settlementId, "settlement", -1);
            Scribe_Values.Look(ref issuerFactionId, "issuerFactionId", -1);
            Scribe_Values.Look(ref settlementName, "settlementName");
            Scribe_Defs.Look(ref commodity, "commodity");
            Scribe_Values.Look(ref wanted, "wanted");
            Scribe_Values.Look(ref delivered, "delivered");
            Scribe_Values.Look(ref deadlineTicks, "deadline");
            Scribe_Values.Look(ref done, "done");
            Scribe_Values.Look(ref expiredByDeadline, "expiredByDeadline");
            Scribe_Values.Look(ref renewed, "renewed");
        }
    }

    /// <summary>The colony-facing story loop: towns near the colony that starve or run short send a messenger asking
    /// for help; relief earns goodwill, fame and a reward and is remembered in the chronicle.</summary>
    public static partial class AidRequests
    {
        public const float MaxRange = 15f;
        /// <summary>Goodwill for a request filled in full.</summary>
        internal const int FilledGoodwill = 12;

        private static bool ValidIssuer(AidRequest r) =>
            r.issuerFactionId >= 0 && r.commodity != null && Commodities.All.Contains(r.commodity)
            && LivingWorldComponent.WorldObjectById(r.settlementId) is Settlement { Faction: { } owner } town
            && owner.loadID == r.issuerFactionId && WorldParty.Owned(town, owner) && !owner.HostileTo(Faction.OfPlayer);

        internal static bool Paused(AidRequest r) =>
            !Sickness.Allowed(r.commodity) && LivingWorldComponent.WorldObjectById(r.settlementId) is Settlement town
            && town.GetComponent<CompSettlementLife>() is { } s && Sickness.Shut(s) && r.deadlineTicks >= Sickness.ShutSince(s);

        // A request cannot start during the closure. Its original deadline and the town's
        // outbreak date give the exact time to restore, even after a reload.
        internal static void Resume(CompSettlementLife s, int closed)
        {
            if (LivingWorldComponent.Instance?.aidRequests is not { } requests) return;
            foreach (AidRequest r in requests)
                if (!r.done && r.settlementId == s.Settlement.ID && r.issuerFactionId == s.Settlement.Faction?.loadID
                    && !Sickness.Allowed(r.commodity) && r.deadlineTicks >= closed)
                    r.deadlineTicks += SimClock.Now - closed;
        }

        internal static bool IsCurrent(AidRequest r, int now) =>
            r is { done: false } && now <= r.deadlineTicks && ValidIssuer(r) && !Paused(r);

        public static AidRequest ActiveFor(int settlementId)
        {
            foreach (AidRequest r in LivingWorldComponent.Instance.aidRequests)
                if (r.settlementId == settlementId && r.issuerFactionId >= 0 && IsCurrent(r, Find.TickManager.TicksGame)) return r;
            return null;
        }

        internal static void WithdrawFood(Settlement town)
        {
            if (ActiveFor(town.ID) is not { } request || request.commodity != LWDefOf.LW_Food) return;
            request.done = true;
            request.deadlineTicks = SimClock.Now;
            MessageLines.Send("LW_Grey_Withdraw".Translate(town.Label.Named("TOWN")).Resolve(), town, MessageTypeDefOf.NeutralEvent);
        }

        public static void DailyCheck(LivingWorldComponent comp)
        {
            int now = Find.TickManager.TicksGame;
            for (int i = comp.aidRequests.Count - 1; i >= 0; i--)
            {
                AidRequest r = comp.aidRequests[i];
                if (!r.done && ValidIssuer(r) && (now <= r.deadlineTicks || Paused(r))) continue;
                if (!r.done)
                {
                    r.done = true;
                    r.expiredByDeadline = now > r.deadlineTicks && ValidIssuer(r);
                    if (r.expiredByDeadline)
                        MessageLines.Send("LW_AidExpired".Translate(r.settlementName, r.commodity.label), MessageTypeDefOf.NeutralEvent);
                    else r.deadlineTicks = now;
                }
                if (r.done && now - r.deadlineTicks > GenDate.TicksPerDay * 30) comp.aidRequests.RemoveAt(i);
            }
            if (!LivingWorldMod.Settings.marketPrices) return;
            int active = 0;
            foreach (AidRequest r in comp.aidRequests)
                if (!r.done) active++;
            if (active > 0 || now - comp.lastAidRequestTick < GenDate.TicksPerDay * 12 || !Rand.Chance(0.25f)) return;
            Map home = Neighbourhood.Home;
            if (home == null || !home.Tile.Valid) return;
            CompSettlementLife best = null;
            CommodityDef bestGood = null;
            float bestNeed = 0f, range = Neighbourhood.Radius(home.Tile, MaxRange);
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (!s.Active) continue;
                Faction f = s.Settlement.Faction;
                if (f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy || f.PlayerGoodwill < -10) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile);
                if (d > range || Sides.ShutTo(f)) continue;
                foreach (CommodityDef c in Commodities.All)
                {
                    if (c.defName == "LW_Animals") continue; // Pawn sales never enter the market's item receipts.
                    if (!Sickness.CanTrade(s, c, TradeAction.PlayerSells) || DrugTrade.Demand(s, c) > 0f) continue; // what addicts crave is no call for help
                    float need = s.PriceFactor(c) * (c.essential && s.hunger > 0.2f ? 1.5f : 1f) / (d + 5f);
                    if (s.PriceFactor(c) >= 1.9f && need > bestNeed)
                    {
                        bestNeed = need;
                        best = s;
                        bestGood = c;
                    }
                }
            }
            if (best == null) return;
            var req = new AidRequest
            {
                id = comp.NextId(),
                settlementId = best.Settlement.ID,
                issuerFactionId = best.Settlement.Faction.loadID,
                settlementName = best.Settlement.Label,
                commodity = bestGood,
                wanted = Mathf.Round(Mathf.Clamp(best.DailyConsumption(bestGood) * 5f * bestGood.silverPerUnit, 300f, 2500f) / 50f) * 50f,
                deadlineTicks = now + GenDate.TicksPerDay * 15,
            };
            comp.aidRequests.Add(req);
            comp.lastAidRequestTick = now;
            req.renewed = IsRenewal(comp, req);
            if (!req.renewed || Follows.Is(FollowKind.Town, req.settlementId) || Follows.Is(FollowKind.Faction, req.issuerFactionId))
                SendLetter(req, best, bestGood.essential && best.hunger > 0.2f, now);
        }

        private static bool IsRenewal(LivingWorldComponent comp, AidRequest request)
        {
            if (request.settlementId < 0 || request.issuerFactionId < 0 || request.commodity == null) return false;
            AidRequest previous = null;
            foreach (AidRequest candidate in comp.aidRequests)
                if (candidate.settlementId == request.settlementId && candidate.id < request.id
                    && (previous == null || candidate.id > previous.id))
                    previous = candidate;
            return previous is { done: true, expiredByDeadline: true } && previous.issuerFactionId == request.issuerFactionId
                && previous.commodity == request.commodity && previous.wanted == request.wanted;
        }

        /// <summary>Net sales to this market. Purchases while a plea is open count against later deliveries.</summary>
        public static void Notify_Sold(CompSettlementLife market, CommodityDef c, float silver)
        {
            if (!LivingWorldMod.Settings.marketPrices || silver == 0f || market?.Settlement == null) return;
            AidRequest r = ActiveFor(market.Settlement.ID);
            if (r == null || r.commodity != c || GreyOutbreak.Banned(market, c, TradeAction.PlayerSells)) return;
            r.delivered += silver;
            if (r.delivered < r.wanted) return;
            r.done = true;
            Faction f = market.Settlement.Faction;
            f.TryAffectGoodwillWith(Faction.OfPlayer, FilledGoodwill, canSendMessage: true, canSendHostilityLetter: true, reason: LWHistoryDefOf.LW_SentAid);
            market.fame = Mathf.Clamp(market.fame + 0.3f, -1f, 1f);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            ChronicleEventDef def = LWChronicleDefOf.LW_AidDelivered;
            comp.chronicle.Record(def, def.text.Formatted(market.Settlement.Label.Named("SETTLEMENT"), c.label.Named("GOOD")).Resolve(), Faction.OfPlayer, f, market.Settlement);
            Roots.Notify(market.Settlement, HomeNews.Helped);
        }
    }

    [DefOf]
    public static class LWHistoryDefOf
    {
        public static HistoryEventDef LW_SentAid;
        public static HistoryEventDef LW_FoughtOurEnemies;
        public static HistoryEventDef LW_IgnoredOurCall;
        public static HistoryEventDef LW_StoodWithTributary;
        public static HistoryEventDef LW_MadePeace;
        public static HistoryEventDef LW_DemandedTribute;
        public static HistoryEventDef LW_AcceptedProposal;
        public static HistoryEventDef LW_DeclinedProposal;
        public static HistoryEventDef LW_TookEnemyTown;
        public static HistoryEventDef LW_HiredOurBand;
        public static HistoryEventDef LW_ArmedOurEnemy;
        /// <summary>Choose a side (Story/Sides.cs): the goodwill history's reasons.</summary>
        public static HistoryEventDef LW_TookOurSide;
        public static HistoryEventDef LW_TookEnemySide;
        public static HistoryEventDef LW_LeftOurSide;
        public static HistoryEventDef LW_HookedOurTown;
        public static HistoryEventDef LW_InfectedMeals;
        public static HistoryEventDef LW_BrokeOurSiege;
        public static HistoryEventDef LW_TaughtOurPeople;
        public static HistoryEventDef LW_DefendedOurTown;
        public static HistoryEventDef LW_PaidForRising;
        public static HistoryEventDef LW_BackedOurRising;
        public static HistoryEventDef LW_KilledOurHeir;
        public static HistoryEventDef LW_SharedOurFaith;
        public static HistoryEventDef LW_SpreadAnotherFaith;
        public static HistoryEventDef LW_SoldOurHeir;

        static LWHistoryDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWHistoryDefOf));
    }
}
