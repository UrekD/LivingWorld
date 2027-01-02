using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Tribute and loyalty cases: a town is held through the transfer, given a known state, and the tribute day is driven by
    /// hand; everything a case spoils is disposable.</summary>
    public static partial class TributaryChecks
    {
        private const float One = 1f;
        // The record a case leaves held across the halfway save, with a payment due on the first day after the load.
        private static int boundaryRecordId = -1, boundaryTownId = -1;
        private static string boundarySignature;
        // Medicine was asked for the payment due after the load.
        private static bool boundaryGoods;


        /// <summary>The held town most cases share (one town for all of them: the world has few): the case that needs it first makes it,
        /// the others find it held.</summary>
        private static Case fixture;

        private static Case Fixture(string c)
        {
            if (fixture != null && fixture.record.state == TributaryState.Held && !fixture.town.Destroyed && fixture.town.Faction == ClientOf(fixture.record) && Tributaries.ColonyFor(fixture.town).map != null)
            {
                Fund(fixture);
                return fixture;
            }
            fixture = HeldTown(c);
            return fixture;
        }

        /// <summary>A held town with a colony to pay, in a known state: 300 people, prosperity 0.6, calm, a rich client, nothing in the stores (no goods), the normal rate.</summary>
        private static Case HeldTown(string c, Func<Settlement, bool> where = null, bool quiet = false)
        {
            // A convoy walks only where the colony can be reached: the cases that count on one need a town that can.
            Case x = Start(c, where ?? (t => Tributaries.ColonyFor(t).reachable), pump: true, quiet: quiet);
            if (x == null) return null;
            if (x.record.state != TributaryState.Held || ClientOf(x.record) == null)
            {
                problems.Add($"{c}: the town is {x.record.state} (no held town to charge)");
                return null;
            }
            if (Tributaries.ColonyFor(x.town).map == null)
            {
                Skip(c, "no colony the town could pay");
                Finish(x);
                return null;
            }
            Fund(x);
            return x;
        }

        private static void Fund(Case x)
        {
            CompSettlementLife life = Life(x);
            life.population = 300f;
            life.prosperity = 0.6f;
            life.unrest = 0.35f;
            life.recentTrade = 0f;
            life.specialty = null;
            for (int i = 0; i < life.stock.Length; i++) life.stock[i] = 0f;
            Comp.StateFor(ClientOf(x.record)).treasury = 5000f;
            Blank(x.record);
        }

        /// <summary>A case of the shared town is over: nothing of it stays on the road; the town stays held for the next.</summary>
        private static void Clean(Case x)
        {
            foreach (WorldParty p in WorldParty.All.Where(p => p.kind == LWPartyDefOf.LW_Tribute && p.recordId == x.record.id).ToList()) p.Destroy();
            Tributaries.TestRevolt = Tributaries.TestLiberate = null;
            Tributaries.TestNoColony = Tributaries.TestNoParty = Tributaries.TestPlaceFails = false;
            x.record.goodsRequest = null;
        }

        private static void Blank(TributaryRecord r)
        {
            r.rate = TributeRate.Normal;
            r.accruedSilver = r.arrears = r.shareDays = r.accrualDays = r.paidTotal = 0f;
            r.payments = r.missed = 0;
            r.lastPaymentTick = r.lastShortTick = FactionState.Never;
            r.lastRateTick = r.lastGiftTick = r.lastWarningTick = FactionState.Never;
            r.rateDays = TributaryRecord.RateOpen;
            r.protectedUntilTick = r.abandonedUntilTick = r.lastThreatLetterTick = FactionState.Never;
            r.goodsRequest = null;
        }

        private static CompSettlementLife Life(Case x) => x.town.GetComponent<CompSettlementLife>();

        private static FactionState StateOf(Case x) => Comp.StateFor(ClientOf(x.record));

        private static Map ColonyOf(Case x) => Tributaries.ColonyFor(x.town).map;

        /// <summary>The case is over: nothing of it stays on the road, the town is let go and the budget is as it was.</summary>
        private static void Finish(Case x)
        {
            if (x.record.state == TributaryState.Held) Tributaries.Release(x.record); // sends what is accrued as a last payment
            foreach (WorldParty p in WorldParty.All.Where(p => p.kind == LWPartyDefOf.LW_Tribute && p.recordId == x.record.id).ToList()) p.Destroy();
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>Days of tribute, driven by hand with the revolt switched off (a case that tests a revolt sets it itself).</summary>
        private static void Days(Case x, int n, float pace = One, bool revolt = false)
        {
            Tributaries.TestRevolt = revolt ? (bool?)null : false;
            for (int i = 0; i < n; i++) Tributaries.DailyStep(Comp, pace, x.record);
            Tributaries.TestRevolt = null;
        }

        /// <summary>One day's tribute at a rate: its share of the town's income.</summary>
        private static float Due(CompSettlementLife life, TributeRate rate, float pace = One) =>
            Tributaries.Share(rate) * life.population * Tuning.T.taxPerCapitaPerDay * (0.4f + life.prosperity) * pace;

        private static WorldParty Convoy(TributaryRecord r) => WorldParty.All.FirstOrDefault(p => p.kind == LWPartyDefOf.LW_Tribute && p.recordId == r.id && !p.Destroyed);

        /// <summary>A convoy reaching its destination, as the party's own tick does it.</summary>
        private static void Arrive(WorldParty p)
        {
            if (p.kind.Worker.ArrivedAtDestination(p)) p.Disband();
        }

        private static int Count(Map map, ThingDef def) => map.listerThings.ThingsOfDef(def).Sum(t => t.stackCount);

        private static int Pods(Map map) => map.listerThings.ThingsOfDef(ThingDefOf.DropPodIncoming).Count;

        /// <summary>A payment on the road: 15 days at the normal rate with a surplus of food in the stores (goods in the cargo).</summary>
        private static WorldParty MakeConvoy(string c, Case x, bool goods)
        {
            CompSettlementLife life = Life(x);
            if (goods) life.stock[LWDefOf.LW_Food.index] = 1.2f * life.TargetStock(LWDefOf.LW_Food) + 400f;
            Days(x, Tuning.T.tributeIntervalDays);
            WorldParty p = Convoy(x.record);
            if (p == null) problems.Add($"{c}: no convoy was made (payments {x.record.payments}, parties {WorldParty.All.Count} of {LivingWorldMod.Settings.maxParties})");
            return p;
        }


        /// <summary>15 daily steps: accrued is the sum of the daily dues and the client's treasury is down by as much; the payment falls
        /// due on the last, in tens, the rest stays.</summary>
        private static void Accrual()
        {
            const string c = "tribute: accrual";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                FactionState fs = StateOf(x);
                float sum = 0f, start = fs.treasury;
                for (int i = 0; i < 14; i++)
                {
                    sum += Due(life, TributeRate.Normal);
                    Days(x, 1);
                }
                Expect(c, Math.Abs(r.accruedSilver - sum) <= 1f, $"accrued {r.accruedSilver:F2}, the daily dues add up to {sum:F2}");
                Expect(c, Math.Abs(start - fs.treasury - sum) <= 1f, $"the treasury went down by {start - fs.treasury:F2}, expected {sum:F2}");
                Expect(c, Math.Abs(r.accrualDays - 14f) < 0.001f && Math.Abs(r.shareDays - 7f) < 0.001f && r.arrears == 0f, $"accrualDays {r.accrualDays} shareDays {r.shareDays} arrears {r.arrears}");
                Expect(c, Convoy(r) == null && r.payments == 0, "a payment was made before it fell due");
                sum += Due(life, TributeRate.Normal);
                Days(x, 1);
                int paid = Mathf.FloorToInt(sum / 10f) * 10;
                Expect(c, r.accrualDays == 0f && r.shareDays == 0f && r.arrears == 0f, "the payment did not reset the period");
                Expect(c, Math.Abs(r.accruedSilver - (sum - paid)) <= 1f, $"{r.accruedSilver:F2} stays accrued after paying {paid} (the dues were {sum:F2})");
                WorldParty p = Convoy(r);
                if (p != null) Expect(c, Math.Abs(p.silver - paid) <= 1f, $"the convoy carries {p.silver} silver, expected {paid}");
                else Expect(c, r.payments == 1, "no convoy and no payment by pod");
                Expect(c, r.missed == 0 && r.lastShortTick == FactionState.Never, "a full payment counted or stamped a short cycle");
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>A treasury at the reserve cannot pay: it is left alone, what was due is arrears, and the payment is short (a message, a
        /// count, no debt carried over).</summary>
        private static void Short()
        {
            const string c = "tribute: short";
            Case x = Fixture(c);
            Expect(c, x != null, "no held town for the short-cycle dates");
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                FactionState fs = StateOf(x);
                float reserve = Tuning.T.tributeTreasuryReserve, day = Due(life, TributeRate.Normal);
                fs.treasury = reserve + 30f;
                Days(x, 2);
                Expect(c, Math.Abs(r.accruedSilver - 30f) <= 0.01f && Math.Abs(fs.treasury - reserve) <= 0.01f, $"two days took {r.accruedSilver:F2} and left {fs.treasury:F2}, expected 30 and {reserve}");
                Expect(c, Math.Abs(r.arrears - (2f * day - 30f)) <= 0.01f, $"arrears are {r.arrears:F2}, expected {2f * day - 30f:F2}");
                Expect(c, r.lastShortTick == FactionState.Never, "arrears stamped a short date before the cycle ended");
                Days(x, Tuning.T.tributeIntervalDays - 2);
                Expect(c, fs.treasury >= reserve - 0.01f, $"the treasury went below the reserve ({fs.treasury:F2})");
                Expect(c, r.missed == 1 && r.lastShortTick == SimClock.Now, $"the partial short cycle counted {r.missed} and stamped {r.lastShortTick}");
                Expect(c, r.arrears == 0f && r.accrualDays == 0f, "arrears or days were carried into the next period");
                WorldParty p = Convoy(r);
                Expect(c, p != null ? Math.Abs(p.silver - 30f) <= 0.01f : r.payments == 1, "the 30 silver that were paid did not make a payment");
                Expect(c, r.lastPaymentTick == (p != null ? FactionState.Never : SimClock.Now), "the short cycle confused dispatch and settlement");
                // Nothing at all: no convoy and no payment, but still a short one.
                Clean(x);
                Blank(r);
                fs.treasury = reserve;
                Days(x, Tuning.T.tributeIntervalDays);
                Expect(c, Convoy(r) == null && r.payments == 0 && r.missed == 1, $"a payment of nothing made a convoy or a payment ({r.payments} payments, {r.missed} missed)");
                Expect(c, r.lastShortTick == SimClock.Now && r.lastPaymentTick == FactionState.Never, "an empty short cycle did not stamp only the short date");
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>The rate can be changed once per stretch of days, so unrest cannot be steered by switching at the right moment; a
        /// rate set ahead of time is what accrues.</summary>
        private static void RateCase()
        {
            const string c = "tribute: rate";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                FactionState fs = StateOf(x);
                int interval = Tuning.T.tributeIntervalDays;
                Tributaries.SetRate(r, TributeRate.Heavy);
                Expect(c, r.rate == TributeRate.Heavy && r.lastRateTick == SimClock.Now && r.rateDays == 0f, "the first change of the rate did not go through");
                Expect(c, Tributaries.CannotSetRate(r) != null, "the rate can be changed again at once");
                Tributaries.SetRate(r, TributeRate.Light);
                Expect(c, r.rate == TributeRate.Heavy, "a second change within the stretch of days took effect");
                r.rateDays = interval - 0.5f;
                Expect(c, Tributaries.CannotSetRate(r) != null, "the rate can be changed half a day before the stretch is over");
                r.rateDays = interval;
                Expect(c, Tributaries.CannotSetRate(r) == null, "the rate cannot be changed when the stretch is over");
                Tributaries.SetRate(r, TributeRate.Suspended);
                Expect(c, r.rate == TributeRate.Suspended, "the rate could not be changed when the stretch was over");
                // The stretch is in simulated days (real days times the pace, as unrest moves): at pace 0.5 it is 30 real days, at pace 2
                // it is 7.5.
                Blank(r);
                Tributaries.SetRate(r, TributeRate.Heavy);
                Days(x, interval, pace: 0.5f);
                Expect(c, Tributaries.CannotSetRate(r) != null && Math.Abs(r.rateDays - interval * 0.5f) < 0.001f, $"the lock was over after {interval} days at pace 0.5 ({r.rateDays} simulated days)");
                Days(x, interval, pace: 0.5f);
                Expect(c, Tributaries.CannotSetRate(r) == null, $"the lock held after {2 * interval} days at pace 0.5 ({r.rateDays} simulated days)");
                Blank(r);
                Tributaries.SetRate(r, TributeRate.Heavy);
                Days(x, 8, pace: 2f);
                Expect(c, Tributaries.CannotSetRate(r) == null, $"the lock held after 8 days at pace 2 ({r.rateDays} simulated days)");
                // A payment a rounding error short of its day still falls due (a pace such as 0.3 adds up to 14.9999).
                Blank(r);
                Tributaries.TestNoParty = true;
                r.accruedSilver = 100f;
                r.accrualDays = interval - 1f - 0.0005f;
                Days(x, 1);
                Tributaries.TestNoParty = false;
                Expect(c, r.payments == 1 && r.accrualDays == 0f, $"a payment 0.0005 of a day short did not fall due ({r.payments} payments, {r.accrualDays} days)");
                Clean(x);
                Blank(r);
                r.rate = TributeRate.Suspended;
                float treasury = fs.treasury;
                Days(x, 14);
                Expect(c, r.accruedSilver == 0f && r.accrualDays == 0f && r.shareDays == 0f && fs.treasury == treasury, "a suspended tribute accrued or moved the due date");
                r.rate = TributeRate.Heavy;
                Days(x, 1);
                Expect(c, Math.Abs(r.accruedSilver - Due(life, TributeRate.Heavy)) <= 0.01f && r.accrualDays == 1f && r.payments == 0, $"one day of the heavy rate accrued {r.accruedSilver:F2} over {r.accrualDays} days (a payment can only follow 15 days of tribute)");
                // Switching every day: the sum of the daily shares, and the average share a payment's goods are made at.
                Blank(r);
                float expected = 0f, shares = 0f;
                for (int i = 0; i < interval - 1; i++)
                {
                    r.rate = i % 2 == 0 ? TributeRate.Heavy : TributeRate.Light;
                    expected += Due(life, r.rate);
                    shares += Tributaries.Share(r.rate);
                    Days(x, 1);
                }
                Expect(c, Math.Abs(r.accruedSilver - expected) <= 1f && Math.Abs(r.shareDays - shares) < 0.001f, $"switching every day accrued {r.accruedSilver:F2} with shares {r.shareDays:F2}, expected {expected:F2} and {shares:F2}");
                Blank(r);
                r.rate = TributeRate.Normal;
                Days(x, 1, pace: 2f);
                Expect(c, Math.Abs(r.accruedSilver - Due(life, TributeRate.Normal, 2f)) <= 0.01f && r.accrualDays == 2f && r.shareDays == 1f, $"pace 2 accrued {r.accruedSilver:F2} over {r.accrualDays} days");
            }
            finally
            {
                Clean(x);
            }
        }


        /// <summary>Goods come only from a surplus above 1.2 times the target stock: never negative, never more than the cap or the
        /// surplus; a payment debits exactly what it carries.</summary>
        private static void Goods()
        {
            const string c = "tribute: goods";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                CompSettlementLife life = Life(x);
                TechLevel tech = KnowHow.Effective(ClientOf(x.record));
                CommodityDef food = LWDefOf.LW_Food;
                float limit = 1.2f * life.TargetStock(food);
                foreach (float stock in new[] { limit * 0.5f, limit, limit + 100f })
                {
                    life.stock[food.index] = stock;
                    bool any = Tributaries.PickGoods(life, 0.5f, tech, out CommodityDef goods, out TributeGoods.GoodsPlan plan, out float units);
                    float surplus = Mathf.Max(0f, stock - limit);
                    if (surplus <= 0.0001f) Expect(c, !any, $"goods from stock {stock:F1} (the limit is {limit:F1})");
                    else
                    {
                        Expect(c, any && goods == food && units > 0f, "no goods from a surplus of food");
                        Expect(c, units <= surplus * 0.5f + 0.001f && units <= Tuning.T.tributeGoodsMaxValue / food.silverPerUnit + 0.001f, $"{units:F2} units from a surplus of {surplus:F1}");
                        Expect(c, plan.Any && Math.Abs(plan.madeValue / food.silverPerUnit - units) < 0.001f && plan.madeValue <= surplus * 0.5f * food.silverPerUnit + 0.01f, "the units are not the value of the things planned");
                    }
                }
                life.stock[food.index] = limit + 100000f;
                Expect(c, Tributaries.PickGoods(life, 0.8f, tech, out _, out TributeGoods.GoodsPlan big, out float bigUnits) && big.madeValue <= Tuning.T.tributeGoodsMaxValue + 0.01f && bigUnits <= Tuning.T.tributeGoodsMaxValue / food.silverPerUnit + 0.001f, "the goods of a payment are worth more than the cap");
                // A specialty that cannot be made into things is passed over for the next candidate.
                CommodityDef animals = Commodities.All.FirstOrDefault(d => d.commissionGoods.NullOrEmpty());
                if (animals != null)
                {
                    life.specialty = animals;
                    life.stock[animals.index] = 1.2f * life.TargetStock(animals) + 1000f;
                    life.stock[food.index] = limit + 100f;
                    Expect(c, Tributaries.PickGoods(life, 0.5f, tech, out CommodityDef pick, out _, out _) && pick == food, $"a specialty with no goods was chosen or no other candidate ({pick?.defName})");
                    life.stock[animals.index] = 0f;
                    life.specialty = null;
                }
                // A specialty that can be made is preferred over a larger surplus.
                CommodityDef other = Commodities.All.FirstOrDefault(d => d != food && !d.commissionGoods.NullOrEmpty() && d.defName == "LW_Materials") ?? Commodities.All.First(d => d != food && !d.commissionGoods.NullOrEmpty());
                life.specialty = other;
                life.stock[other.index] = 1.2f * life.TargetStock(other) + 200f;
                life.stock[food.index] = limit + 5000f;
                Expect(c, Tributaries.PickGoods(life, 0.5f, tech, out CommodityDef preferred, out _, out _) && preferred == other, $"the specialty was not preferred ({preferred?.defName})");
                life.specialty = null;
                life.stock[other.index] = 0f;
                // No candidate: silver only. A value below one item stays in the stores.
                life.stock[food.index] = 0f;
                Expect(c, !Tributaries.PickGoods(life, 0.5f, tech, out _, out _, out _), "goods with nothing in the stores");
                CommodityDef parts = Commodities.All.FirstOrDefault(d => d.defName == "LW_Components");
                if (parts != null)
                {
                    life.stock[parts.index] = 1.2f * life.TargetStock(parts) + 0.05f;
                    Expect(c, !Tributaries.PickGoods(life, 0.5f, tech, out _, out _, out _), "goods worth less than one item were made");
                    life.stock[parts.index] = 0f;
                }
                // A payment: what is debited is what the convoy carries, in whole items.
                life.stock[food.index] = limit + 400f;
                float before = life.stock[food.index];
                WorldParty p = MakeConvoy(c, x, goods: false);
                if (p == null) return;
                float units2 = p.cargo[food.index];
                Expect(c, units2 > 0f, "the convoy carries no goods from a surplus of food");
                Expect(c, Math.Abs(before - life.stock[food.index] - units2) < 0.01f, $"{before - life.stock[food.index]:F2} units left the stores, the convoy carries {units2:F2}");
                TributeGoods.GoodsPlan carried = TributeGoods.Plan(food, units2 * food.silverPerUnit, tech);
                Expect(c, carried.Any && Math.Abs(carried.madeValue / food.silverPerUnit - units2) < 0.01f, "the cargo is not made of whole items");
            }
            finally
            {
                Clean(x);
            }
        }

        // Setup S (specs/tribute-goods.md): food has a large surplus, so the automatic pick is always food; medicine's is sized for at
        // least three items at the normal share.

        private sealed class GoodsFixture
        {
            public CommodityDef med, food;
            public TechLevel tech;
            public TributeGoods.GoodsPlan medPlan;
            public float each, surplus, medLimit, foodLimit;
        }

        private static GoodsFixture GoodsS(string c, Case x, float? medSurplus = null)
        {
            CompSettlementLife life = Life(x);
            var f = new GoodsFixture { med = LWDefOf.LW_Medicine, food = LWDefOf.LW_Food, tech = KnowHow.Effective(ClientOf(x.record)) };
            f.medPlan = TributeGoods.Plan(f.med, Tuning.T.tributeGoodsMaxValue, f.tech);
            if (!f.medPlan.Any)
            {
                problems.Add($"{c}: fixture: the client's tech {f.tech} makes no medicine within the cap");
                return null;
            }
            f.each = f.medPlan.madeValue / f.medPlan.count;
            f.medLimit = 1.2f * life.TargetStock(f.med);
            f.foodLimit = 1.2f * life.TargetStock(f.food);
            f.surplus = medSurplus ?? Mathf.Ceil(3f * f.each / (Tributaries.Share(TributeRate.Normal) * f.med.silverPerUnit)) + 1f;
            life.specialty = f.food;
            life.stock[f.food.index] = f.foodLimit + 5000f;
            life.stock[f.med.index] = f.medLimit + f.surplus;
            return f;
        }

        /// <summary>A new payment period from a clean record, for the next sub-case of a case: nothing on the road, the town and its client
        /// as <see cref="Fund"/> leaves them.</summary>
        private static void FreshPeriod(Case x)
        {
            Clean(x);
            Fund(x);
        }

        private static bool OnlyAt(float[] cargo, CommodityDef c) => Commodities.All.All(d => d == c ? cargo[d.index] > 0.0001f : cargo[d.index] <= 0.0001f);

        private static bool NoGoods(float[] cargo) => Commodities.All.All(d => cargo[d.index] <= 0.0001f);

        /// <summary>An asked commodity is the only goods, at the reserve, the share and the whole items the plan makes; the request is
        /// spent.</summary>
        private static void GoodsAsked()
        {
            const string c = "tribute goods g1 (asked)";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                GoodsFixture f = GoodsS(c, x);
                if (f == null) return;
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                Expect(c, r.goodsRequest == f.med.defName, $"the request is '{r.goodsRequest}' after asking for medicine");
                float medBefore = life.stock[f.med.index], foodBefore = life.stock[f.food.index];
                WorldParty p = MakeConvoy(c, x, goods: false);
                if (p == null) return;
                float units = p.cargo[f.med.index];
                Expect(c, OnlyAt(p.cargo, f.med), $"the cargo is not medicine alone (medicine {units:F2}, food {p.cargo[f.food.index]:F2})");
                Expect(c, units <= Tributaries.Share(TributeRate.Normal) * f.surplus + 0.001f, $"{units:F2} units of medicine from a surplus of {f.surplus:F1}");
                TributeGoods.GoodsPlan carried = TributeGoods.Plan(f.med, units * f.med.silverPerUnit, (TechLevel)p.mission);
                Expect(c, carried.Any && carried.count >= 3 && Math.Abs(carried.count * f.each - units * f.med.silverPerUnit) < 0.01f, $"the cargo of {units:F2} units is not whole items ({carried.count} of {f.each:F1})");
                Expect(c, Math.Abs(medBefore - life.stock[f.med.index] - units) < 0.01f, $"{medBefore - life.stock[f.med.index]:F2} units left the medicine stores, the convoy carries {units:F2}");
                Expect(c, Math.Abs(foodBefore - life.stock[f.food.index]) < 0.01f, "food left the stores of a payment that asked for medicine");
                Expect(c, r.goodsRequest == null, $"the request is still '{r.goodsRequest}' after the payment");
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>An asked commodity with nothing to spare sends silver only (no fallback), says why, and spends the request.</summary>
        private static void GoodsAskedShort()
        {
            const string c = "tribute goods g2 (none to spare)";
            Case x = Fixture(c);
            if (x == null) return;
            float cap = Tuning.T.tributeGoodsMaxValue;
            try
            {
                foreach (float over in new[] { 0f, 0.05f })
                {
                    FreshPeriod(x);
                    GoodsFixture f = GoodsS(c, x, over);
                    if (f == null) return;
                    TributaryRecord r = x.record;
                    CompSettlementLife life = Life(x);
                    Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                    float medBefore = life.stock[f.med.index], foodBefore = life.stock[f.food.index];
                    int short0 = Tributaries.StatAskShort;
                    if (over > 0f)
                    {
                        Tributaries.EstimateNextPayment(r, out GoodsPick preview);
                        Expect(c, !preview.Any && preview.shortage == GoodsShort.TooLittle, $"surplus {over}: the preview is {preview.shortage} (any {preview.Any}), expected TooLittle");
                    }
                    WorldParty p = MakeConvoy(c, x, goods: false);
                    if (p == null) return;
                    Expect(c, p.silver > 0f && NoGoods(p.cargo), $"surplus {over}: the payment is not silver only (silver {p.silver}, food {p.cargo[f.food.index]:F2}, medicine {p.cargo[f.med.index]:F2})");
                    Expect(c, Math.Abs(life.stock[f.med.index] - medBefore) < 0.0001f && Math.Abs(life.stock[f.food.index] - foodBefore) < 0.0001f, $"surplus {over}: a stock moved with no goods sent");
                    Expect(c, Tributaries.StatAskShort == short0 + 1, $"surplus {over}: {Tributaries.StatAskShort - short0} short payments counted, expected 1");
                    Expect(c, r.goodsRequest == null, $"surplus {over}: the request is still '{r.goodsRequest}'");
                }
                FreshPeriod(x);
                GoodsFixture g = GoodsS(c, x);
                if (g == null) return;
                CompSettlementLife l = Life(x);
                Tuning.T.tributeGoodsMaxValue = g.each * 0.5f;
                GoodsPick pick = Tributaries.PickGoods(l, 0.5f, g.tech, GoodsAsk.Commodity, g.med);
                Expect(c, !pick.Any && !pick.plan.Any && pick.shortage == GoodsShort.NotMade && pick.ask == GoodsAsk.Commodity, $"a cap below one item: {pick.shortage}, any {pick.Any}, ask {pick.ask}, expected NotMade with no plan");
            }
            finally
            {
                Tuning.T.tributeGoodsMaxValue = cap;
                Clean(x);
            }
        }

        /// <summary>An asked commodity is worth at most the cap.</summary>
        private static void GoodsAskedCap()
        {
            const string c = "tribute goods g3 (the cap)";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                GoodsFixture f = GoodsS(c, x, 100000f);
                if (f == null) return;
                TributaryRecord r = x.record;
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                WorldParty p = MakeConvoy(c, x, goods: false);
                if (p == null) return;
                float units = p.cargo[f.med.index];
                TributeGoods.GoodsPlan carried = TributeGoods.Plan(f.med, units * f.med.silverPerUnit, (TechLevel)p.mission);
                Expect(c, OnlyAt(p.cargo, f.med), $"the cargo is not medicine alone (medicine {units:F2}, food {p.cargo[f.food.index]:F2})");
                Expect(c, carried.Any && carried.count > 0 && carried.madeValue <= Tuning.T.tributeGoodsMaxValue + 0.01f, $"{carried.count} items worth {carried.madeValue:F1}, the cap is {Tuning.T.tributeGoodsMaxValue}");
                Expect(c, units <= Tuning.T.tributeGoodsMaxValue / f.med.silverPerUnit + 0.001f, $"{units:F2} units of medicine, more than the cap allows");
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>Keep sends no goods and touches no stock.</summary>
        private static void GoodsKept()
        {
            const string c = "tribute goods g4 (keep)";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                GoodsFixture f = GoodsS(c, x);
                if (f == null) return;
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Tributaries.AskGoods(r, GoodsAsk.Keep, null);
                Expect(c, r.goodsRequest == TributaryRecord.KeepGoods, $"the request is '{r.goodsRequest}' after asking to keep the goods");
                float medBefore = life.stock[f.med.index], foodBefore = life.stock[f.food.index];
                int short0 = Tributaries.StatAskShort;
                WorldParty p = MakeConvoy(c, x, goods: false);
                if (p == null) return;
                Expect(c, p.silver > 0f && NoGoods(p.cargo), $"the payment carries goods (silver {p.silver}, food {p.cargo[f.food.index]:F2}, medicine {p.cargo[f.med.index]:F2})");
                Expect(c, Math.Abs(life.stock[f.med.index] - medBefore) < 0.0001f && Math.Abs(life.stock[f.food.index] - foodBefore) < 0.0001f, "a stock moved with the goods kept");
                Expect(c, r.goodsRequest == null && Tributaries.StatAskShort == short0, $"the request is '{r.goodsRequest}', {Tributaries.StatAskShort - short0} short payments counted");
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>The silver of a period is the same whatever was asked of the goods, on the same day.</summary>
        private static void GoodsSilverSame()
        {
            const string c = "tribute goods g5 (silver unchanged)";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                var seen = new List<string>();
                var labels = new[] { "automatic", "medicine", "keep" };
                for (int mode = 0; mode < 3; mode++)
                {
                    FreshPeriod(x);
                    GoodsFixture f = GoodsS(c, x);
                    if (f == null) return;
                    TributaryRecord r = x.record;
                    if (mode == 1) Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                    else if (mode == 2) Tributaries.AskGoods(r, GoodsAsk.Keep, null);
                    int day = 0;
                    WorldParty p = null;
                    while (p == null && day < 20)
                    {
                        Days(x, 1);
                        day++;
                        p = Convoy(r);
                    }
                    if (p == null)
                    {
                        problems.Add($"{c}: no payment in 20 days ({labels[mode]})");
                        return;
                    }
                    seen.Add($"{p.silver:F1}|{r.accruedSilver:F2}|{r.arrears:F2}|{r.missed}|{StateOf(x).treasury:F2}|{day}");
                }
                Expect(c, seen.Distinct().Count() == 1, $"the period's silver depends on the goods asked: automatic {seen[0]}, medicine {seen[1]}, keep {seen[2]} (silver|accrued|arrears|missed|treasury|day)");
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>A request holds for one payment (it cannot be changed or withdrawn), whatever that payment carried; a released town
        /// forgets it.</summary>
        private static void GoodsLock()
        {
            const string c = "tribute goods g6 (lock, one payment)";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                GoodsFixture f = GoodsS(c, x);
                if (f == null) return;
                TributaryRecord r = x.record;
                Expect(c, Tributaries.CannotAskGoods(r, x.town) == null, "a town with no request and tribute demanded cannot be asked");
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                Expect(c, Tributaries.CannotAskGoods(r, x.town) != null, "a request that is pending can be changed");
                Tributaries.AskGoods(r, GoodsAsk.Keep, null);
                Expect(c, r.goodsRequest == f.med.defName, $"the request is '{r.goodsRequest}' after a second ask while the first held");
                Days(x, Tuning.T.tributeIntervalDays);
                Expect(c, r.goodsRequest == null && Tributaries.CannotAskGoods(r, x.town) == null, $"after the payment the request is '{r.goodsRequest}', blocked: {Tributaries.CannotAskGoods(r, x.town)}");
                FreshPeriod(x);
                f = GoodsS(c, x, 0f);
                if (f == null) return;
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                Expect(c, r.goodsRequest == f.med.defName, "the short ask was not taken");
                Days(x, Tuning.T.tributeIntervalDays);
                Expect(c, r.goodsRequest == null, $"a short ask is still '{r.goodsRequest}' after its payment");
                // The removal-prep hook also ends yielded towns, so they sit out of the list for the call; with a choice pending the hook
                // is not run.
                FreshPeriod(x);
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                bool choices = ((HashSet<int>)AccessTools.Field(typeof(Tributaries), "pendingChoice").GetValue(null)).Count > 0 || ((HashSet<int>)AccessTools.Field(typeof(Tributaries), "razeChosen").GetValue(null)).Count > 0;
                if (choices) Log.Message($"{Tag}'{c}': the removal hook was not run (a choice is pending and it would be cleared)");
                else
                {
                    var away = new List<(int index, TributaryRecord record)>();
                    for (int i = 0; i < Comp.tributaries.Count; i++)
                        if (Comp.tributaries[i].state == TributaryState.Yielded) away.Add((i, Comp.tributaries[i]));
                    foreach ((int _, TributaryRecord yielded) in away) Comp.tributaries.Remove(yielded);
                    try
                    {
                        Tributaries.Notify_PreparedForRemoval(Comp);
                    }
                    finally
                    {
                        foreach ((int index, TributaryRecord yielded) in away) Comp.tributaries.Insert(Mathf.Min(index, Comp.tributaries.Count), yielded);
                    }
                    Expect(c, r.goodsRequest == null, $"a request survived the save being prepared for removal ('{r.goodsRequest}')");
                }
            }
            finally
            {
                Clean(x);
            }
        }

        private static string Counted(TributeGoods.GoodsPlan plan) => plan.Any ? $"{plan.count} {Commissions.LabelFor(plan.def, plan.count)}" : "nothing";

        /// <summary>The preview is the payment: the same commodity, item and count the convoy then carries, and the lines say it (or why
        /// not).</summary>
        private static void GoodsPreview()
        {
            const string c = "tribute goods g7 (preview is the payment)";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                GoodsFixture f = GoodsS(c, x);
                if (f == null) return;
                TributaryRecord r = x.record;
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                Days(x, Tuning.T.tributeIntervalDays - 1);
                Tributaries.EstimateNextPayment(r, out GoodsPick p);
                Expect(c, p.Any && p.ask == GoodsAsk.Commodity && p.commodity == f.med, $"the preview is {p.commodity?.defName ?? "none"} (ask {p.ask}, any {p.Any}), expected medicine asked");
                string item = Counted(p.plan);
                List<string> lines = Tributaries.GoodsLines(r, x.town);
                Expect(c, lines.Any(l => l.Contains(item)), $"no line says '{item}': {string.Join(" / ", lines)}");
                Expect(c, !lines.Any(NestedTags.In), $"a colour inside the same colour: {string.Join(" / ", lines)}");
                Expect(c, lines.Contains("LW_Tab_Tribute_GoodsAsked".Translate(f.med.label).Resolve()), $"no line names the ask: {string.Join(" / ", lines)}");
                // Meals are counted ("26 simple meals"), in the tab and in the menu of the Goods button.
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.food);
                Tributaries.EstimateNextPayment(r, out GoodsPick meals);
                string counted = Counted(meals.plan);
                Expect(c, meals.plan.count > 1 && !counted.EndsWith(meals.plan.def.label), $"precondition: '{counted}' is not a counted good");
                lines = Tributaries.GoodsLines(r, x.town);
                Expect(c, lines.Any(l => l.Contains(counted)), $"no line says '{counted}': {string.Join(" / ", lines)}");
                List<string> menu = Tributaries.GoodsOptions(r).Select(o => o.Label).ToList();
                Expect(c, menu.Any(l => l.Contains(counted)), $"the Goods menu does not say '{counted}': {string.Join(" / ", menu)}");
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                Days(x, 1);
                WorldParty convoy = Convoy(r);
                if (convoy == null)
                {
                    problems.Add($"{c}: no convoy after the last day");
                    return;
                }
                TributeGoods.GoodsPlan carried = TributeGoods.Plan(f.med, convoy.cargo[f.med.index] * f.med.silverPerUnit, (TechLevel)convoy.mission);
                Expect(c, p.plan.Any && carried.def == p.plan.def && carried.count == p.plan.count, $"the preview said {item}, the convoy carries {carried.count} {carried.def?.label}");
                FreshPeriod(x);
                f = GoodsS(c, x, 0f);
                if (f == null) return;
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                Tributaries.EstimateNextPayment(r, out GoodsPick none);
                Expect(c, !none.Any && none.shortage == GoodsShort.NoSurplus && none.commodity == f.med && Math.Abs(none.kept - f.medLimit) < 0.01f, $"the short preview is {none.shortage} keeping {none.kept:F1}, expected NoSurplus keeping {f.medLimit:F1}");
                lines = Tributaries.GoodsLines(r, x.town);
                string stock = Mathf.RoundToInt(none.stock).ToString(), kept = Mathf.RoundToInt(f.medLimit).ToString();
                Expect(c, lines.Any(l => l.Contains(stock) && l.Contains(kept) && l.Contains(f.med.label)), $"no line holds the stock {stock} and what it keeps {kept}: {string.Join(" / ", lines)}");
            }
            finally
            {
                Clean(x);
            }
        }

        private static readonly System.Reflection.MethodInfo RandStateGetter = AccessTools.PropertyGetter(typeof(Rand), "StateCompressed");

        /// <summary>The previews only read: no number drawn, no faction state made, with a request pending and with the client's state
        /// missing.</summary>
        private static void GoodsReadsOnly()
        {
            const string c = "tribute goods g8 (preview reads only)";
            Case x = Fixture(c);
            if (x == null) return;
            FactionState hidden = null;
            Dictionary<int, FactionState> byId = null;
            Faction client = null;
            try
            {
                GoodsFixture f = GoodsS(c, x);
                if (f == null) return;
                TributaryRecord r = x.record;
                client = ClientOf(r);
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                string request = r.goodsRequest;
                int now = Find.TickManager.TicksGame;
                void Readers(out int estimate)
                {
                    estimate = Tributaries.EstimateNextPayment(r, out GoodsPick _);
                    Tributaries.GoodsLines(r, x.town);
                    Tributaries.GoodsOptions(r);
                    OpenMatters.Build(now);
                }
                ulong rand = (ulong)RandStateGetter.Invoke(null, null);
                int states = Comp.factionStates.Count;
                Readers(out int normal);
                Expect(c, normal > 0, "the estimate is 0 with a state present");
                Expect(c, (ulong)RandStateGetter.Invoke(null, null) == rand, "a reader drew a random number");
                Expect(c, Comp.factionStates.Count == states, $"the readers made {Comp.factionStates.Count - states} faction states");
                // The client's state is out of the index: nothing may make it.
                byId = (Dictionary<int, FactionState>)AccessTools.Field(typeof(LivingWorldComponent), "stateById").GetValue(Comp);
                hidden = byId[client.loadID];
                byId.Remove(client.loadID);
                int byIdCount = byId.Count;
                Readers(out int missing);
                Expect(c, missing == 0, $"the estimate with no state is {missing}, expected 0");
                Expect(c, byId.Count == byIdCount && !byId.ContainsKey(client.loadID) && Comp.factionStates.Count == states, $"a reader made a state for the client ({Comp.factionStates.Count - states} new, index {(byId.ContainsKey(client.loadID) ? "has" : "lacks")} it)");
                Expect(c, (ulong)RandStateGetter.Invoke(null, null) == rand, "a reader drew a random number with no state");
                Expect(c, r.goodsRequest == request, $"a reader changed the request to '{r.goodsRequest}'");
            }
            finally
            {
                if (byId != null && hidden != null && client != null)
                {
                    FactionState made = byId.TryGetValue(client.loadID, out FactionState m) ? m : null;
                    if (made != null && made != hidden) Comp.factionStates.Remove(made);
                    byId[client.loadID] = hidden;
                }
                Clean(x);
            }
        }

        /// <summary>What was dispatched stays what it was: a request made or changed after the payment, or stores emptied, change nothing
        /// in the delivery.</summary>
        private static void GoodsCargoFixed()
        {
            const string c = "tribute goods g9 (cargo fixed)";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                for (int route = 0; route < 2; route++)
                {
                    string how = route == 0 ? "arrival" : "outbound";
                    FreshPeriod(x);
                    GoodsFixture f = GoodsS(c, x);
                    if (f == null) return;
                    TributaryRecord r = x.record;
                    CompSettlementLife life = Life(x);
                    Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                    WorldParty p = MakeConvoy(c, x, goods: false);
                    if (p == null) return;
                    Expect(c, OnlyAt(p.cargo, f.med), $"{how}: the convoy does not carry medicine alone");
                    r.goodsRequest = TributaryRecord.KeepGoods;
                    life.stock[f.med.index] = 0f;
                    life.stock[f.food.index] += 3000f;
                    Map colony = ColonyOf(x);
                    var planned = new List<(ThingDef def, int count, int before)>();
                    foreach (CommodityDef d in Commodities.All)
                    {
                        if (p.cargo[d.index] <= 0.0001f) continue;
                        TributeGoods.GoodsPlan plan = TributeGoods.Plan(d, p.cargo[d.index] * d.silverPerUnit, (TechLevel)p.mission);
                        if (plan.Any) planned.Add((plan.def, plan.count, Count(colony, plan.def)));
                    }
                    Expect(c, planned.Count > 0, $"{how}: nothing is planned in the cargo");
                    if (route == 0) Arrive(p);
                    else
                    {
                        PartyWorker_Tribute.Deliver(p, viaPods: false);
                        p.Destroy();
                    }
                    foreach ((ThingDef def, int count, int before) in planned)
                        Expect(c, Count(colony, def) - before == count, $"{how}: {def.defName} is up by {Count(colony, def) - before}, the convoy carried {count}");
                }
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>A cargo the world's rules no longer make (a lowered tech level): the part without goods is back in the town's stores.</summary>
        private static void GoodsNotMade()
        {
            const string c = "tribute goods g10 (cannot be made)";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                GoodsFixture f = GoodsS(c, x);
                if (f == null) return;
                Tributaries.AskGoods(x.record, GoodsAsk.Commodity, f.med);
                WorldParty p = MakeConvoy(c, x, goods: false);
                if (p == null) return;
                float half = 0.5f * f.each / f.med.silverPerUnit, before = Life(x).stock[f.med.index];
                p.cargo[f.med.index] = half;
                Map colony = ColonyOf(x);
                int had = Count(colony, f.medPlan.def);
                Arrive(p);
                float back = Life(x).stock[f.med.index] - before;
                Expect(c, Count(colony, f.medPlan.def) == had && Math.Abs(back - half) < 0.01f, $"{Count(colony, f.medPlan.def) - had} {f.medPlan.def.defName} came, {back:F2} of {half:F2} units are back in the stores");
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>A convoy reaches the colony: the colony's silver and goods are up by what it carried, the record counts it
        /// once.</summary>
        private static void Delivery()
        {
            const string c = "tribute: delivery";
            Case x = Fixture(c);
            Expect(c, x != null, "no held town for the settlement date check");
            if (x == null) return;
            try
            {
                WorldParty p = MakeConvoy(c, x, goods: true);
                if (p == null) return;
                TributaryRecord r = x.record;
                Map colony = ColonyOf(x);
                int silver = Mathf.RoundToInt(p.silver);
                Expect(c, r.lastPaymentTick == FactionState.Never, "a convoy on the road stamped a settlement");
                TechLevel tech = KnowHow.Effective(ClientOf(r));
                var wanted = new List<(ThingDef def, int count)>();
                float made = silver;
                foreach (CommodityDef d in Commodities.All)
                    if (p.cargo[d.index] > 0.0001f)
                    {
                        TributeGoods.GoodsPlan plan = TributeGoods.Plan(d, p.cargo[d.index] * d.silverPerUnit, tech);
                        if (plan.def == null) continue;
                        wanted.Add((plan.def, plan.count));
                        made += plan.madeValue;
                    }
                Expect(c, silver > 0 && wanted.Count > 0, $"the convoy carries {silver} silver and {wanted.Count} goods");
                Expect(c, p.Faction == ClientOf(r) && p.Origin == x.town && p.Destination == colony.Parent && p.recordId == r.id && r.convoyPartyId == p.ID, "the convoy is not the client's from the town to the colony");
                int silverBefore = Count(colony, ThingDefOf.Silver);
                var before = wanted.ToDictionary(w => w.def, w => Count(colony, w.def));
                int pods = Pods(colony), told = Chronicle(LWChronicleDefOf.LW_TributeCame), renown = Comp.chronicle.RenownScore(), archived = Find.Archive.ArchivablesListForReading.Count;
                Arrive(p);
                Expect(c, p.Destroyed, "the convoy is still there after it arrived");
                ChronicleEntry came = Comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_TributeCame);
                Expect(c, Chronicle(LWChronicleDefOf.LW_TributeCame) == told + 1 && came.text.Contains(silver.ToString()), $"the tribute is not one Chronicle entry with its silver: '{came?.text}'");
                Expect(c, came != null && Page_News.PassesPlayerFilter(came), "tribute missing from Involving you");
                Expect(c, came != null && came.text.Contains(colony.Parent.Label) && came.Target.Tile == colony.Tile,
                    "the receipt does not name and point to the receiving colony");
                Expect(c, Comp.chronicle.RenownScore() == renown && Find.Archive.ArchivablesListForReading.Count == archived, "the tribute raised renown or gave a message");
                Expect(c, Count(colony, ThingDefOf.Silver) - silverBefore == silver, $"the colony's silver is up by {Count(colony, ThingDefOf.Silver) - silverBefore}, the convoy carried {silver}");
                foreach ((ThingDef def, int count) in wanted) Expect(c, Count(colony, def) - before[def] == count, $"{def.defName} is up by {Count(colony, def) - before[def]}, the convoy carried {count}");
                Expect(c, Pods(colony) == pods, "pods came with a convoy that was delivered");
                Expect(c, r.lastPaymentTick == SimClock.Now, "the witnessed delivery has no settlement date");
                Expect(c, r.payments == 1 && Math.Abs(r.paidTotal - made) <= 1f, $"{r.payments} payments, {r.paidTotal:F1} paid, expected {made:F1}");
            }
            finally
            {
                Clean(x);
            }
        }

        /// <summary>With no room for another party the payment comes by drop pods at once, through the same settlement (the same counters);
        /// what cannot be placed comes by pod too.</summary>
        private static void PodsCase()
        {
            const string c = "tribute: pods";
            Case x = Fixture(c);
            Expect(c, x != null, "no held town for the pod settlement check");
            if (x == null) return;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            int maxParties = stored.maxParties;
            try
            {
                TributaryRecord r = x.record;
                Map colony = ColonyOf(x);
                Life(x).stock[LWDefOf.LW_Food.index] = 1.2f * Life(x).TargetStock(LWDefOf.LW_Food) + 400f;
                stored.maxParties = 0;
                int pods = Pods(colony), silver = Count(colony, ThingDefOf.Silver);
                Days(x, Tuning.T.tributeIntervalDays);
                Expect(c, Convoy(r) == null, "a convoy was made with no room for a party");
                Expect(c, r.payments == 1 && r.paidTotal > 0f, $"{r.payments} payments by pod");
                Expect(c, r.lastPaymentTick == SimClock.Now, "immediate settlement by pod did not stamp the record");
                Expect(c, Pods(colony) > pods, "no drop pod came");
                Expect(c, Count(colony, ThingDefOf.Silver) == silver, "silver was put down at once beside the pods");
                stored.maxParties = maxParties;
                Blank(r);
                WorldParty p = MakeConvoy(c, x, goods: true);
                if (p == null) return;
                Tributaries.TestPlaceFails = true;
                pods = Pods(colony);
                int silverNow = Count(colony, ThingDefOf.Silver), things = 1 + p.cargo.Count(u => u > 0f);
                Arrive(p);
                Tributaries.TestPlaceFails = false;
                Expect(c, Pods(colony) >= pods + things && Count(colony, ThingDefOf.Silver) == silverNow, $"{Pods(colony) - pods} pods for things that could not be placed (at least {things}), silver placed anyway: {Count(colony, ThingDefOf.Silver) != silverNow}");
                Expect(c, r.payments == 1, $"{r.payments} payments counted for a delivery by pod");
                Expect(c, r.lastPaymentTick == SimClock.Now, "a convoy settled by pod did not stamp the record");
            }
            finally
            {
                stored.maxParties = maxParties;
                Tributaries.TestPlaceFails = false;
                Clean(x);
            }
        }

        /// <summary>The colony the convoy walked to is gone: another colony (none here, so by pod), or the way home with the payment owed
        /// again; a town with no colony to pay owes and accrues nothing.</summary>
        private static void ColonyGone()
        {
            const string c = "tribute: colony gone";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Map colony = ColonyOf(x);
                // The destination was lost and there is another way to the one colony: it is paid by pod.
                WorldParty p = MakeConvoy(c, x, goods: false);
                if (p == null) return;
                int pods = Pods(colony);
                p.kind.Worker.DestinationLost(p);
                Expect(c, p.Destroyed && r.payments == 1 && Pods(colony) > pods, $"a convoy that lost its way and has a colony: destroyed {p.Destroyed}, {r.payments} payments, {Pods(colony) - pods} pods");
                // No colony at all: the convoy turns back, and what it carries is owed again when it is home.
                Blank(r);
                life.stock[LWDefOf.LW_Food.index] = 1.2f * life.TargetStock(LWDefOf.LW_Food) + 400f;
                WorldParty q = MakeConvoy(c, x, goods: false);
                if (q == null) return;
                float silver = q.silver, units = q.cargo[LWDefOf.LW_Food.index], accrued = r.accruedSilver, stock = life.stock[LWDefOf.LW_Food.index];
                Tributaries.TestNoColony = true;
                q.kind.Worker.DestinationLost(q);
                Tributaries.TestNoColony = false;
                Expect(c, !q.Destroyed && q.phase == PartyPhase.Returning, "a convoy with no colony to go to did not turn back");
                q.kind.Worker.ArrivedHome(q);
                Expect(c, Math.Abs(r.accruedSilver - accrued - silver) <= 0.01f && Math.Abs(life.stock[LWDefOf.LW_Food.index] - stock - units) <= 0.01f, "what the convoy carried was not owed again when it came home");
                Expect(c, r.payments == 0 && r.paidTotal == 0f, "a convoy that turned back counted as a payment");
                q.Destroy();
                Blank(r);
                Tributaries.TestNoColony = true;
                Days(x, 10);
                Expect(c, r.accruedSilver == 0f && r.accrualDays == 0f && r.shareDays == 0f, "tribute accrued with no colony to pay");
                float term = Tributaries.UnrestTerm(life);
                Tributaries.TestNoColony = false;
                Expect(c, Math.Abs(term - Tuning.T.tributeUnrest[(int)TributeRate.Suspended]) < 0.0001f, $"the unrest term with no colony is {term}, not the suspended one");
            }
            finally
            {
                Tributaries.TestNoColony = false;
                Clean(x);
            }
        }

        /// <summary>The subsystem off for 10 days: no accrual and the due dates stand still; on again, it goes on from where it
        /// was.</summary>
        private static void SwitchedOff()
        {
            const string c = "tribute: setting off";
            Case x = Fixture(c);
            Expect(c, x != null, "no held town for the Stewardship reader check");
            if (x == null) return;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool was = stored.tributaries;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Days(x, 3);
                float accrued = r.accruedSilver, days = r.accrualDays;
                Expect(c, days == 3f && accrued > 0f, "no tribute before the setting was switched off");
                string[] controls = Tributaries.Gizmos(x.town).OfType<Command>().Where(g => g.Label != "Free town record").Select(g => g.Label).ToArray();
                r.rate = TributeRate.Heavy;
                stored.tributaries = false;
                int letters = Find.LetterStack.LettersListForReading.Count;
                Days(x, 10);
                Expect(c, r.accruedSilver == accrued && r.accrualDays == days, "tribute accrued with the setting off");
                Expect(c, Tributaries.UnrestTerm(life) == 0f && Tributaries.GarrisonFunding(life) == 1f, "the loyalty terms apply with the setting off");
                Expect(c, Tributaries.Gizmos(x.town).ToArray() is [Command_Action { groupable: false } g] && g.Label == "Free town record",
                    "disabled tribute did not leave exactly one Stewardship command");
                Expect(c, TributaryHistory.TextFor(r).Contains("Tribute set to: Heavy"), "paused tribute did not label the saved levy as configured");
                CheckStewardship(c, x);
                Expect(c, Find.LetterStack.LettersListForReading.Count == letters, "a letter was sent with the setting off");
                r.rate = TributeRate.Normal;
                stored.tributaries = was;
                Days(x, 1);
                Expect(c, r.accrualDays == days + 1f && r.accruedSilver > accrued, "tribute did not go on from where it stood");
                Expect(c, controls.Length >= 3 && controls.SequenceEqual(Tributaries.Gizmos(x.town).OfType<Command>().Where(g => g.Label != "Free town record").Select(g => g.Label)),
                    "the existing tribute controls did not return in order");
            }
            finally
            {
                stored.tributaries = was;
                Clean(x);
            }
        }

        private static void CheckStewardship(string c, Case x)
        {
            var comp = Comp;
            var town = x.town;
            var client = ClientOf(x.record);
            var relation = client.RelationWith(Faction.OfPlayer);
            var kind = relation.kind;
            var selector = Find.WorldSelector;
            var selection = selector.SelectedObjects.ToArray();
            var otherTown = Find.WorldObjects.Settlements.First(s => s != town);
            var stack = Find.WindowStack;
            var rngStack = (Stack<ulong>)AccessTools.Field(typeof(Rand), "stateStack").GetValue(null);
            var queued = (List<Letter>)AccessTools.Field(typeof(LetterStack), "letterQueue").GetValue(Find.LetterStack);
            var fields = typeof(TributaryRecord).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object[] Snapshot() => [RandStateGetter.Invoke(null, null), rngStack.Count, ..rngStack.Cast<object>(),
                comp.IdHighWater, comp.chronicle, comp.chronicle.Revision, comp.factionStates.Count, comp.clientFactionsCreated,
                comp.clientFactionIds.Count, ..comp.clientFactionIds.Cast<object>(), comp.tributaries, ..comp.tributaries.SelectMany(RecordValues),
                queued.Count, ..queued, ..Find.LetterStack.LettersListForReading, ..selector.SelectedObjects];
            IEnumerable<object> RecordValues(TributaryRecord record)
            {
                yield return record;
                if (record == null) yield break;
                foreach (var field in fields)
                {
                    object value = field.GetValue(record);
                    yield return value is float number ? BitConverter.SingleToInt32Bits(number) : value;
                    if (value is System.Collections.IList list)
                    {
                        yield return list.Count;
                        foreach (var item in list) yield return item;
                    }
                }
            }
            void CheckClick(Command_Action cmd, string expected, string failure)
            {
                var before = Snapshot();
                int count = stack.Windows.Count;
                cmd.action();
                int added = stack.Windows.Count - count;
                var dialog = added > 0 ? stack.Windows.OfType<Dialog_MessageBox>().LastOrDefault(w => w.title == "LW_Stewardship_Title".Translate(town.Label)) : null;
                try
                {
                    Expect(c, expected == null ? added == 0 : added == 1 && dialog?.text.Resolve() == expected, failure);
                }
                finally { dialog?.Close(); }
                Expect(c, before.SequenceEqual(Snapshot()), "a Stewardship click changed game state (" + failure + ")");
            }

            int now = SimClock.Now;
            var ended = new TributaryRecord { id = int.MaxValue - 1, settlementId = town.ID, clientFactionId = client.loadID,
                state = TributaryState.Released, heldSinceTicks = 0, endedTicks = now - 1, payments = 1, paidTotal = 25f, missed = 1,
                lastGiftTick = now - 1, lastWarningTick = now - 1 };
            comp.tributaries.Add(ended);
            try
            {
                selector.ClearSelection();
                selector.Select(town, playSound: false);
                var before = Snapshot();
                var command = TributaryHistory.Command(town);
                Expect(c, command != null && TributaryHistory.Read(town) == x.record && x.record.id != ended.id,
                    "a same-town resubmission did not use its own tenure");
                Expect(c, TributaryHistory.Read(new Settlement { ID = town.ID }) == null, "a detached town with the same ID was readable");
                Expect(c, before.SequenceEqual(Snapshot()), "building a command or reading a tenure changed state");
                if (command == null) return;

                selector.Select(otherTown, playSound: false);
                Expect(c, TributaryHistory.Command(town) == null, "Stewardship was available on multiselect");
                CheckClick(command, null, "a single-town command opened with multiple towns selected");
                selector.Deselect(otherTown);

                relation.kind = FactionRelationKind.Hostile;
                before = Snapshot();
                var former = TributaryHistory.Read(town);
                string legacy = former == null ? "" : TributaryHistory.TextFor(former);
                Expect(c, town.Faction == client && former == ended && legacy.StartsWith("Held from") && legacy.Contains("Released on")
                    && legacy.Contains("including goods: 25") && legacy.Contains("Cycles short on silver: 1")
                    && !legacy.Contains("Last tribute payment:") && !legacy.Contains("Last short cycle:")
                    && legacy.Contains("Sent a gift on") && !legacy.Contains("Warned of unrest"),
                    "the former tenure missed its legacy totals or tied care event while the owner was hostile");
                Expect(c, TributaryHistory.Read(town) == former && TributaryHistory.TextFor(ended) == legacy
                    && before.SequenceEqual(Snapshot()), "a repeated history read changed state");
                ended.lastPaymentTick = now;
                ended.lastWarningTick = ended.lastShortTick = now;
                string formerBody = TributaryHistory.TextFor(ended);
                Expect(c, formerBody.Contains("Last tribute payment: " + GenDate.DateFullStringAt(SimClock.TicksAbs, Vector2.zero))
                    && formerBody.Contains("Sent a gift on") && !formerBody.Contains("Warned of unrest") && !formerBody.Contains("Last short cycle:"),
                    "a post-release payment was omitted or a post-release short cycle or warning was shown");
                CheckClick(command, formerBody, "the click missed the original tenure's post-release payment");
                relation.kind = kind;

                ended.lastShortTick = ended.endedTicks;
                formerBody = TributaryHistory.TextFor(ended);
                Expect(c, formerBody.Contains("Last short cycle: " + GenDate.DateFullStringAt((long)SimClock.TicksAbs - 1, Vector2.zero)),
                    "a valid short date was absent from the former tenure");
                town.SetFaction(x.old);
                CheckClick(command, formerBody, "a captured town did not fall back to the retained former tenure");
                var prunedCommand = TributaryHistory.Command(town);
                Expect(c, prunedCommand != null, "no command for the former tenure before pruning");
                comp.tributaries.Remove(ended);
                if (prunedCommand != null) CheckClick(prunedCommand, null, "a command opened after its tenure was pruned");
                town.SetFaction(client);

                // A stale selection can still point to the town. Restore its destruction flag after exercising the reader.
                var destroyed = AccessTools.Field(typeof(WorldObject), "destroyed");
                destroyed.SetValue(town, true);
                try { CheckClick(command, null, "a command opened for a destroyed town"); }
                finally { destroyed.SetValue(town, false); }

                using ((IDisposable)Activator.CreateInstance(AccessTools.Inner(typeof(LivingWorldMod), "RemovalScope"), nonPublic: true))
                    Expect(c, TributaryHistory.Command(town) == null, "Stewardship was available during removal preparation");
                Expect(c, TributaryHistory.Command(town) != null, "Stewardship did not return after removal preparation");
                CheckClick(command, null, "a pre-removal command reopened after re-enable");
            }
            finally
            {
                comp.tributaries.Remove(ended);
                relation.kind = kind;
                town.SetFaction(client);
                selector.ClearSelection();
                foreach (var obj in selection) selector.Select(obj, playSound: false);
            }
        }

        /// <summary>What a convoy on the road does when the record changes: delivered after a release, recalled after a revolt or when the
        /// town is lost (at home, the silver goes to whoever rules the town).</summary>
        private static void ConvoyPolicy()
        {
            const string c = "tribute: convoys when the town changes";
            Case x = HeldTown(c + " (release)");
            Expect(c, x != null, "no held town for the release settlement check");
            if (x != null)
                try
                {
                    FactionState fs = StateOf(x);
                    float funded = fs.treasury;
                    fs.treasury = Tuning.T.tributeTreasuryReserve;
                    Days(x, Tuning.T.tributeIntervalDays);
                    fs.treasury = funded;
                    WorldParty p = MakeConvoy(c, x, goods: true);
                    if (p != null)
                    {
                        Map colony = ColonyOf(x);
                        int silver = Count(colony, ThingDefOf.Silver), carried = Mathf.RoundToInt(p.silver);
                        // Five days of tribute taken since the payment: released with the town, it is sent as a last payment and the rest
                        // goes back to the client.
                        Days(x, 5);
                        float accrued = x.record.accruedSilver, treasury = fs.treasury, sent = Mathf.FloorToInt(accrued / 10f) * 10;
                        float onRoad = WorldParty.All.Where(q => q.kind == LWPartyDefOf.LW_Tribute && q.recordId == x.record.id).Sum(q => q.silver);
                        Expect(c, accrued > 10f, $"{accrued:F2} silver accrued in five days");
                        Tributaries.Release(x.record);
                        Expect(c, p.phase == PartyPhase.Outbound && !p.Destroyed, "a convoy was recalled when the town was released");
                        Expect(c, x.record.accruedSilver == 0f && x.record.arrears == 0f, $"{x.record.accruedSilver:F2} silver stayed accrued on a released record");
                        Expect(c, Math.Abs(fs.treasury - treasury - (accrued - sent)) <= 0.01f, $"the client's treasury is up by {fs.treasury - treasury:F2} after the release, expected the {accrued - sent:F2} that makes no ten");
                        float afterwards = WorldParty.All.Where(q => q.kind == LWPartyDefOf.LW_Tribute && q.recordId == x.record.id).Sum(q => q.silver);
                        Expect(c, Math.Abs(afterwards - onRoad - sent) <= 0.01f, $"{afterwards - onRoad:F2} silver went on the road after the release, expected {sent:F0}");
                        var next = new TributaryRecord { id = int.MaxValue, settlementId = x.town.ID, clientFactionId = x.record.clientFactionId,
                            state = TributaryState.Held, heldSinceTicks = SimClock.Now };
                        Comp.tributaries.Add(next);
                        try { Arrive(p); }
                        finally { Comp.tributaries.Remove(next); }
                        Expect(c, x.record.lastPaymentTick == SimClock.Now && next.lastPaymentTick == FactionState.Never,
                            "the released convoy did not stamp only its original tenure");
                        Expect(c, Count(colony, ThingDefOf.Silver) - silver == carried && x.record.state == TributaryState.Released && x.record.payments == 1, "the convoy was not delivered after the release");
                    }
                }
                finally
                {
                    Finish(x);
                }
            x = HeldTown(c + " (revolt)");
            if (x != null)
                try
                {
                    WorldParty p = MakeConvoy(c, x, goods: true);
                    if (p != null)
                    {
                        FactionState fs = StateOf(x);
                        CompSettlementLife life = Life(x);
                        Days(x, 5);
                        float held = fs.treasury, accruedBefore = x.record.accruedSilver;
                        Tributaries.TestRevolt = true;
                        Tributaries.TestLiberate = false;
                        Tributaries.DailyStep(Comp, One, x.record);
                        Tributaries.TestRevolt = Tributaries.TestLiberate = null;
                        // What was taken from the treasury and not paid (that day's tribute too) is the client's again.
                        Expect(c, accruedBefore > 10f && x.record.accruedSilver == 0f && Math.Abs(fs.treasury - held - accruedBefore) <= 0.01f, $"after a revolt {x.record.accruedSilver:F2} silver stayed accrued and the treasury moved by {fs.treasury - held:F2}, expected {accruedBefore:F2}");
                        float silver = p.silver, treasury = fs.treasury, stock = life.stock[LWDefOf.LW_Food.index], units = p.cargo[LWDefOf.LW_Food.index];
                        Expect(c, x.record.state == TributaryState.Revolted, $"the town is {x.record.state} after a revolt");
                        Expect(c, !p.Destroyed && p.phase == PartyPhase.Returning, "a convoy was not recalled when the town revolted");
                        Map colony = ColonyOf(x);
                        int onMap = Count(colony, ThingDefOf.Silver);
                        p.kind.Worker.ArrivedHome(p);
                        Expect(c, x.record.payments == 0 && Count(colony, ThingDefOf.Silver) == onMap, "a recalled convoy was delivered");
                        Expect(c, Math.Abs(fs.treasury - treasury - silver) <= 0.01f && Math.Abs(life.stock[LWDefOf.LW_Food.index] - stock - units) <= 0.01f, "a recalled convoy's silver and goods did not go to the town's owner at home");
                    }
                }
                finally
                {
                    Tributaries.TestRevolt = Tributaries.TestLiberate = null;
                    Finish(x);
                }
            x = HeldTown(c + " (lost)");
            if (x != null)
                try
                {
                    Faction third = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f) && f != ClientOf(x.record) && f != x.old);
                    WorldParty p = third == null ? null : MakeConvoy(c, x, goods: true);
                    if (p != null)
                    {
                        CompSettlementLife life = Life(x);
                        Days(x, 5);
                        float accrued = x.record.accruedSilver;
                        float silver = p.silver, treasury = Comp.StateFor(third).treasury, stock = life.stock[LWDefOf.LW_Food.index], units = p.cargo[LWDefOf.LW_Food.index];
                        x.town.SetFaction(third);
                        Tributaries.Reconcile(Comp);
                        Expect(c, accrued > 10f && x.record.accruedSilver == 0f && Math.Abs(Comp.StateFor(third).treasury - treasury - accrued) <= 0.01f, $"the {accrued:F2} silver accrued before the town was lost did not go to its new owner (treasury up by {Comp.StateFor(third).treasury - treasury:F2}, {x.record.accruedSilver:F2} left on the record)");
                        treasury = Comp.StateFor(third).treasury;
                        Expect(c, x.record.state == TributaryState.Lost, $"the town is {x.record.state} after it changed hands");
                        Expect(c, !p.Destroyed && p.phase == PartyPhase.Returning, "a convoy was not recalled when the town was lost");
                        p.kind.Worker.ArrivedHome(p);
                        Expect(c, Math.Abs(Comp.StateFor(third).treasury - treasury - silver) <= 0.01f && Math.Abs(life.stock[LWDefOf.LW_Food.index] - stock - units) <= 0.01f, "a recalled convoy's silver and goods did not go to the new owner");
                        Expect(c, x.record.payments == 0, "a convoy of a lost town counted a payment");
                    }
                }
                finally
                {
                    Finish(x);
                }
        }


        /// <summary>Edge accounting: a convoy is worth its goods at their price, one going home returns to the town's holder at removal
        /// prep, and a released town with no colony gives the accrued silver back.</summary>
        private static void Accounting()
        {
            const string c = "tribute: accounting";
            Case x = Fixture(c);
            if (x == null) return;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool economy = stored.simulateEconomy;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                FactionState fs = StateOf(x);
                WorldParty p = MakeConvoy(c, x, goods: true);
                if (p != null)
                {
                    Expect(c, p.mission == (byte)KnowHow.Effective(ClientOf(r)), $"the convoy carries tech {p.mission}, its goods were planned with {KnowHow.Effective(ClientOf(r))}");
                    float worth = p.silver;
                    foreach (CommodityDef d in Commodities.All) worth += p.cargo[d.index] * d.silverPerUnit;
                    Expect(c, p.cargo[LWDefOf.LW_Food.index] > 0f && Math.Abs(p.CargoValue - worth) <= 0.01f, $"the convoy is worth {p.CargoValue:F1}, its silver and goods at their price are {worth:F1}");
                    // On its way home when the save is prepared: back to the holder of the town, nothing destroyed with the party.
                    p.TurnBack();
                    float silver = p.silver, accrued = r.accruedSilver, units = p.cargo[LWDefOf.LW_Food.index], stock = life.stock[LWDefOf.LW_Food.index];
                    Tributaries.Notify_PartiesLeaving();
                    Expect(c, Math.Abs(r.accruedSilver - accrued - silver) <= 0.01f && Math.Abs(life.stock[LWDefOf.LW_Food.index] - stock - units) <= 0.01f && p.silver == 0f, "a convoy on its way home was destroyed with its silver and goods when the save was prepared for removal");
                    p.Destroy();
                }
                Blank(r);
                fs.treasury = Tuning.T.tributeTreasuryReserve;
                Expect(c, Tributaries.EstimateNextPayment(r, out _, out _) == 0, "the estimate counts silver a treasury at its reserve cannot pay");
                fs.treasury = 5000f;
                // The economy off: no tribute is demanded (the client earns nothing, and unrest never moves).
                stored.simulateEconomy = false;
                Days(x, 3);
                Expect(c, !Tributaries.Demanded(r, x.town) && r.accrualDays == 0f && r.accruedSilver == 0f, "tribute was demanded with the economy off");
                stored.simulateEconomy = economy;
            }
            finally
            {
                stored.simulateEconomy = economy;
                Clean(x);
            }
            Case y = HeldTown(c + " (release, no colony)");
            if (y == null) return;
            try
            {
                Days(y, 5);
                FactionState fy = StateOf(y);
                float accrued = y.record.accruedSilver, treasury = fy.treasury;
                Tributaries.AskGoods(y.record, GoodsAsk.Commodity, LWDefOf.LW_Medicine); // a request on a town that is let go goes with it
                // (g6)
                Tributaries.TestNoColony = true;
                Tributaries.Release(y.record);
                Tributaries.TestNoColony = false;
                Expect(c, y.record.goodsRequest == null && Tributaries.AskOf(y.record, out _) == GoodsAsk.Auto, $"a released town keeps the request '{y.record.goodsRequest}'");
                Expect(c, accrued > 10f && y.record.accruedSilver == 0f && Math.Abs(fy.treasury - treasury - accrued) <= 0.01f, $"{accrued:F2} silver accrued, {y.record.accruedSilver:F2} stayed on the released record, the treasury is up by {fy.treasury - treasury:F2}");
            }
            finally
            {
                Tributaries.TestNoColony = false;
                Finish(y);
            }
        }


        /// <summary>The unrest term exactly per rate and modifier (defenders paid for, neglect, a road, nothing demanded), and the garrison
        /// funding factor exactly per rate.</summary>
        private static void Loyalty()
        {
            const string c = "loyalty: terms";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                FactionState fs = StateOf(x);
                LivingWorldTuningDef t = Tuning.T;
                Map colony = ColonyOf(x);
                float road = Roads.Connected(colony, x.town) ? t.tributaryRoadTerm : 0f;
                fs.treasury = 1000f;
                foreach (TributeRate rate in new[] { TributeRate.Suspended, TributeRate.Light, TributeRate.Normal, TributeRate.Heavy })
                {
                    r.rate = rate;
                    Expect(c, Math.Abs(Tributaries.UnrestTerm(life) - (t.tributeUnrest[(int)rate] + road)) < 0.0001f, $"{rate}: the unrest term is {Tributaries.UnrestTerm(life):F4}, expected {t.tributeUnrest[(int)rate] + road:F4}");
                    Expect(c, Math.Abs(Tributaries.GarrisonFunding(life) - t.tributeGarrisonFunding[(int)rate]) < 0.0001f, $"{rate}: the garrison funding is {Tributaries.GarrisonFunding(life)}");
                    float funded = SettlementEconomy.TargetGarrison(life, fs), unfunded = SettlementEconomy.TargetGarrison(life, fs, includePay: false);
                    Expect(c, Math.Abs(funded - unfunded * t.tributeGarrisonFunding[(int)rate]) <= 0.001f * Mathf.Max(1f, unfunded), $"{rate}: the target garrison is {funded:F2} of {unfunded:F2}");
                }
                r.rate = TributeRate.Normal;
                r.protectedUntilTick = SimClock.Now + GenDate.TicksPerDay;
                Expect(c, Math.Abs(Tributaries.UnrestTerm(life) - (t.tributeUnrest[(int)TributeRate.Normal] + t.tributaryProtectedTerm + road)) < 0.0001f, "the term of paid defenders is wrong");
                r.abandonedUntilTick = SimClock.Now + GenDate.TicksPerDay;
                Expect(c, Math.Abs(Tributaries.UnrestTerm(life) - (t.tributeUnrest[(int)TributeRate.Normal] + t.tributaryProtectedTerm + t.tributaryAbandonedTerm + road)) < 0.0001f, "the term of neglect is wrong");
                r.protectedUntilTick = r.abandonedUntilTick = FactionState.Never;
                // A rate that is not demanded counts as suspended.
                r.rate = TributeRate.Heavy;
                Tributaries.TestNoColony = true;
                Expect(c, Math.Abs(Tributaries.UnrestTerm(life) - t.tributeUnrest[(int)TributeRate.Suspended]) < 0.0001f && Math.Abs(Tributaries.GarrisonFunding(life) - t.tributeGarrisonFunding[(int)TributeRate.Suspended]) < 0.0001f, "a rate with no colony to pay counts at its own value");
                Tributaries.TestNoColony = false;
                CompSettlementLife other = Comp.activeSettlements.FirstOrDefault(s => s != life && Tributaries.HeldFor(s.Settlement) == null);
                if (other != null) Expect(c, Tributaries.UnrestTerm(other) == 0f && Tributaries.GarrisonFunding(other) == 1f, "a town that is not held has a tributary term");
            }
            finally
            {
                Tributaries.TestNoColony = false;
                Clean(x);
            }
        }

        /// <summary>The real daily step of a held town against the closed form of the balance table at peace and at war: the settled
        /// unrest and prosperity, within 0.03.</summary>
        private static void EngineAgainstTable()
        {
            List<string> faithKeys = null;
            List<float> faithShares = null;
            bool swapped = false;
            const string c = "loyalty: engine against the balance table";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                FactionState fs = StateOf(x);
                fs.treasury = 100000f;
                Map colony = ColonyOf(x);
                bool road = Roads.Connected(colony, x.town);
                // The balance table is the tribute's alone: the town follows its owner's faith whole while it runs (no faith unrest term).
                (faithKeys, faithShares) = (life.faithKeys, life.faithShares);
                Ideo own = Faiths.OwnerFaith(life);
                if (own != null)
                {
                    life.faithKeys = new List<string> { Faiths.KeyOf(own) };
                    life.faithShares = new List<float> { 1f };
                    swapped = true;
                }
                float[] peaceTable = { 0.00f, 0.12f, 0.25f, 0.50f }, warTable = { 0.15f, 0.28f, 0.41f, 0.65f };
                foreach (TributeRate rate in new[] { TributeRate.Suspended, TributeRate.Light, TributeRate.Normal, TributeRate.Heavy })
                    foreach (bool war in new[] { false, true })
                    {
                        r.rate = rate;
                        life.prosperity = 0.6f;
                        life.unrest = 0.35f;
                        life.hunger = 0f;
                        for (int day = 0; day < 120; day++)
                        {
                            foreach (CommodityDef d in Commodities.All) life.stock[d.index] = life.TargetStock(d) * 1.5f;
                            life.recentTrade = 0f;
                            SettlementEconomy.DailyStep(life, fs, One, war);
                        }
                        float term = Tributaries.UnrestTerm(life);
                        float u = Mathf.Clamp01((term + (war ? 0.085f : -0.06f)) / 0.925f), p = (war ? 0.55f : 0.70f) - 0.25f * u;
                        Expect(c, Math.Abs(life.unrest - u) <= 0.03f && Math.Abs(life.prosperity - p) <= 0.03f, $"{rate} {(war ? "at war" : "at peace")}: unrest {life.unrest:F3} prosperity {life.prosperity:F3}, the closed form gives {u:F3} and {p:F3}");
                        float table = war ? warTable[(int)rate] : peaceTable[(int)rate];
                        if (!road) Expect(c, Math.Abs(life.unrest - table) <= 0.03f, $"{rate} {(war ? "at war" : "at peace")}: unrest {life.unrest:F3}, the balance table says {table:F2}");
                    }
            }
            finally
            {
                if (swapped) (Life(x).faithKeys, Life(x).faithShares) = (faithKeys, faithShares);
                Clean(x);
            }
        }


        private static Quest LockPair(Faction a, Faction b)
        {
            Quest q = Quest.MakeRaw();
            q.SetInitiallyAccepted();
            var part = new QuestPart_FactionGoodwillLocked { faction1 = a, faction2 = b };
            q.AddPart(part);
            AccessTools.Field(typeof(QuestPartActivable), "state").SetValue(part, QuestPartState.Enabled);
            Find.QuestManager.Add(q);
            return q;
        }

        /// <summary>The gates of a revolt: a town with a map or a live quest does not rise (no roll), and a pair vanilla keeps from turning
        /// hostile (a quest lock) does not break.</summary>
        private static void RevoltGates()
        {
            const string c = "revolt: gates";
            Case x = Fixture(c);
            if (x == null) return;
            Quest quest = null;
            Map map = null;
            try
            {
                TributaryRecord r = x.record;
                Faction client = ClientOf(r), player = Faction.OfPlayer;
                int revolts = Chronicle(LWChronicleDefOf.LW_TributaryRevolted);
                void Rise() => Tributaries.DailyStep(Comp, One, r);
                Tributaries.TestRevolt = true;
                Tributaries.TestLiberate = false;
                x.town.questTags ??= new List<string>();
                x.town.questTags.Add("lwtest");
                Rise();
                Expect(c, r.state == TributaryState.Held && !client.HostileTo(player), "a town with a quest tag rose");
                x.town.questTags.Remove("lwtest");
                map = GetOrGenerateMapUtility.GetOrGenerateMap(x.town.Tile, new IntVec3(150, 1, 150), null);
                Rise();
                Expect(c, r.state == TributaryState.Held && !client.HostileTo(player), "a town with a map rose");
                Current.Game.DeinitAndRemoveMap(map, false);
                map = null;
                if (r.state != TributaryState.Held || client.HostileTo(player))
                {
                    problems.Add($"{c}: the town is {r.state} after a map, the quest-locked case cannot go on");
                    return;
                }
                int letters = Find.LetterStack.LettersListForReading.Count;
                try
                {
                    quest = LockPair(player, client);
                }
                catch (Exception e)
                {
                    Skip(c + " (quest lock)", $"the quest lock could not be made: {e.GetType().Name}: {e.Message}");
                }
                if (quest != null)
                {
                    Expect(c, QuestUtility.IsGoodwillLockedByQuest(player, client), "the quest lock does not hold (the case cannot tell)");
                    Rise();
                    Expect(c, r.state == TributaryState.Held && !client.HostileTo(player), "a town whose pair is locked by a quest rose anyway");
                    Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryRevolted) == revolts && Find.LetterStack.LettersListForReading.Count == letters, "a revolt that did not happen was chronicled or sent a letter");
                }
            }
            finally
            {
                Tributaries.TestRevolt = Tributaries.TestLiberate = null;
                if (quest != null) Find.QuestManager.Remove(quest);
                if (map != null && Current.Game.Maps.Contains(map)) Current.Game.DeinitAndRemoveMap(map, false);
                x.town.questTags?.Remove("lwtest");
                Clean(x);
            }
        }

        /// <summary>A town that breaks free: hostile to the colony, a letter and a chronicle entry (each once), the client's grudge, the
        /// record revolted; with conquest off it still breaks free (it changes no owner).</summary>
        private static void BreakFree()
        {
            const string c = "revolt: breaks free";
            Case x = HeldTown(c);
            if (x == null) return;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool conquest = stored.allowConquest;
            try
            {
                TributaryRecord r = x.record;
                Faction client = ClientOf(r), player = Faction.OfPlayer;
                int revolts = Chronicle(LWChronicleDefOf.LW_TributaryRevolted), letters = Find.LetterStack.LettersListForReading.Count;
                stored.allowConquest = false; // the old masters cannot take it back, whatever the roll says
                Tributaries.TestRevolt = true;
                Tributaries.TestLiberate = true;
                Tributaries.DailyStep(Comp, One, r);
                Tributaries.TestRevolt = Tributaries.TestLiberate = null;
                stored.allowConquest = conquest;
                Expect(c, r.state == TributaryState.Revolted && client.HostileTo(player), $"the town is {r.state}, hostile {client.HostileTo(player)}");
                Expect(c, x.town.Faction == client, "a revolt with conquest off changed the owner of the town");
                Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryRevolted) == revolts + 1, "the revolt was not chronicled exactly once");
                Expect(c, Find.LetterStack.LettersListForReading.Count == letters + 1, $"{Find.LetterStack.LettersListForReading.Count - letters} letters for the revolt");
                Expect(c, Diplomacy.GrudgeAgainst(Comp.StateFor(client), player) >= 29f, "the client holds no grudge against the colony");
                Expect(c, !Tributaries.IsClient(client) && Tributaries.WasClient(client), "a revolted client is still a client or no longer a former one");
                Tributaries.TestRevolt = true;
                Tributaries.DailyStep(Comp, One, r);
                Tributaries.TestRevolt = null;
                Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryRevolted) == revolts + 1, "a revolted town rose again");
            }
            finally
            {
                stored.allowConquest = conquest;
                Tributaries.TestRevolt = Tributaries.TestLiberate = null;
                Finish(x);
            }
        }

        /// <summary>The old masters take the town back: founders own it and are not its occupiers, the client lost its only town and is
        /// defeated, the record is lost.</summary>
        private static void Liberation()
        {
            const string c = "revolt: liberation";
            Case x = HeldTown(c, t => SettlementOps.SettlementCount(t.Faction) >= 2 && !t.Faction.def.permanentEnemy);
            if (x == null) return;
            var liveMessages = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            PawnRoot homeRoot = null;
            Pawn rootedColonist = null;
            HashSet<Thought_Memory> oldMemories = null;
            List<Message> oldMessages = null;
            try
            {
                TributaryRecord r = x.record;
                Faction client = ClientOf(r);
                CompSettlementLife life = Life(x);
                Map colony = ColonyOf(x);
                rootedColonist = colony?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.needs?.mood != null);
                if (rootedColonist != null)
                {
                    oldMemories = new HashSet<Thought_Memory>(rootedColonist.needs.mood.thoughts.memories.Memories);
                    oldMessages = liveMessages.ToList();
                    homeRoot = new PawnRoot { pawn = rootedColonist, settlementId = x.town.ID, settlementName = x.town.Label, factionId = client.loadID };
                    Comp.roots.Add(homeRoot);
                }
                int liberated = Chronicle(LWChronicleDefOf.LW_TownLiberated);
                if (x.old.defeated || !x.old.HostileTo(client))
                {
                    Skip(c, "the old masters are defeated or at peace with the client");
                    return;
                }
                Tributaries.TestRevolt = true;
                Tributaries.TestLiberate = true;
                Tributaries.DailyStep(Comp, One, r);
                Tributaries.TestRevolt = Tributaries.TestLiberate = null;
                Expect(c, x.town.Faction == x.old && life.originalFactionId == x.old.loadID && !life.Occupied, "the old masters do not own the town as its founders");
                Expect(c, client.defeated && SettlementOps.SettlementCount(client) == 0, "the client that lost its only town is not defeated");
                Expect(c, r.state == TributaryState.Lost, $"the record is {r.state}");
                Expect(c, Chronicle(LWChronicleDefOf.LW_TownLiberated) == liberated + 1, "the liberation was not chronicled exactly once");
                if (rootedColonist != null)
                {
                    int oldHelped = oldMemories.Count(m => m.def == LWThoughtDefOf.LW_HomeHelped);
                    int helped = rootedColonist.needs.mood.thoughts.memories.Memories.Count(m => m.def == LWThoughtDefOf.LW_HomeHelped);
                    Expect(c, helped == oldHelped, "an autonomous liberation gave the colony's Helped memory");
                    string helpedText = "LW_HomeNews_Helped".Translate(rootedColonist.Named("PAWN"), x.town.Label.Named("HOME")).Resolve().StripTags().CapitalizeFirst();
                    Expect(c, liveMessages.Count(m => m.text == helpedText) == oldMessages.Count(m => m.text == helpedText),
                        "an autonomous liberation sent the colony-helped message");
                    string free = "LW_HomeNews_Free".Translate(rootedColonist.Named("PAWN"), x.town.Label.Named("HOME")).Resolve().StripTags().CapitalizeFirst();
                    Expect(c, liveMessages.Count(m => m.text == free) == oldMessages.Count(m => m.text == free) + 1,
                        $"the autonomous liberation did not send the free-town sentence: {free}");
                }
                Expect(c, AgencyCampaign.ReturnedByRising(Comp, x.town.ID, x.town.Faction, x.old.loadID, life), "the A6 ledger does not read a rising as a return by rising");
                Expect(c, !Tributaries.IsClient(client) && Tributaries.WasClient(client), "a client that lost the town is still a client");
            }
            finally
            {
                Tributaries.TestRevolt = Tributaries.TestLiberate = null;
                Finish(x);
                if (homeRoot != null) Comp.roots.Remove(homeRoot);
                if (rootedColonist?.needs?.mood != null && oldMemories != null)
                {
                    var memories = rootedColonist.needs.mood.thoughts.memories;
                    foreach (Thought_Memory memory in memories.Memories.Where(m => !oldMemories.Contains(m)).ToList()) memories.RemoveMemory(memory);
                }
                if (oldMessages != null && liveMessages != null)
                    foreach (Message message in liveMessages.Where(m => !oldMessages.Contains(m)).ToList()) liveMessages.Remove(message);
            }
        }

        /// <summary>The roll itself: no hazard below the line, a hazard above it (a thousand days of a very restless town do rise), and a
        /// warning at most every ten days.</summary>
        private static void RevoltHazard()
        {
            const string c = "revolt: hazard and warning";
            Case x = HeldTown(c);
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                r.rate = TributeRate.Suspended; // no payments in these days: only the people's patience is tried
                life.unrest = Tuning.T.tributaryRevoltUnrest - 0.01f;
                for (int i = 0; i < 300 && r.state == TributaryState.Held; i++)
                {
                    life.unrest = Tuning.T.tributaryRevoltUnrest - 0.01f;
                    Days(x, 1, revolt: true);
                }
                Expect(c, r.state == TributaryState.Held, "a town below the revolt line rose");
                life.unrest = Tuning.T.tributaryWarnUnrest + 0.02f;
                r.lastWarningTick = FactionState.Never;
                Days(x, 1);
                int warned = r.lastWarningTick;
                Expect(c, warned == SimClock.Now, "no warning from a restless town");
                r.lastWarningTick = SimClock.Now - 9 * GenDate.TicksPerDay;
                int nine = r.lastWarningTick;
                Days(x, 1);
                Expect(c, r.lastWarningTick == nine, "a second warning within ten days");
                r.lastWarningTick = SimClock.Now - 11 * GenDate.TicksPerDay;
                Days(x, 1);
                Expect(c, r.lastWarningTick == SimClock.Now, "no warning after ten days");
                life.unrest = Tuning.T.tributaryWarnUnrest - 0.05f;
                r.lastWarningTick = FactionState.Never;
                Days(x, 1);
                Expect(c, r.lastWarningTick == FactionState.Never, "a calm town warned");
                // Above the line, at 100 % unrest the daily hazard is 0.2 × 0.45: a town that is held there for 200 days rises.
                int days = 0;
                Tributaries.TestLiberate = false;
                while (r.state == TributaryState.Held && days < 200)
                {
                    life.unrest = 1f;
                    Days(x, 1, revolt: true);
                    days++;
                }
                Tributaries.TestLiberate = null;
                Expect(c, r.state == TributaryState.Revolted, $"a town at full unrest did not rise in {days} days");
            }
            finally
            {
                Tributaries.TestLiberate = null;
                Finish(x);
            }
        }


        /// <summary>
        /// Why the kind a town would become as a client cannot answer a call for aid on <paramref name="map"/>: vanilla turns the "request military aid"
        /// option off outside the kind's arrival temperature range (<c>FactionDialogMaker.RequestMilitaryAidOption</c>, the option the levy case clicks),
        /// so such a town is no target for it. Null when the kind may answer here.
        /// </summary>
        internal static string AidNoAnswer(Settlement t, Map map)
        {
            if (t?.Faction == null) return "the town has no faction";
            FactionDef kind = Tributaries.ClientDefFor(t.Faction.def);
            if (kind == null) return $"{t.Faction.def.defName} has no kind that can be a client";
            if (map == null) return "no colony map to call from";
            FloatRange range = kind.allowedArrivalTemperatureRange.ExpandedBy(-4f);
            float temp = map.mapTemperature.SeasonalTemp;
            return range.Includes(temp) ? null : $"{kind.defName} arrives within {range.min:F0}..{range.max:F0} and the colony map is at {temp:F1}";
        }

        /// <summary>
        /// The levy case's own town: one whose kind may answer a call for aid on the colony's map. The shared town may be of a kind the colony's
        /// temperature shuts out (a fresh random world), so the case takes a town of its own then; where no town can answer it skips with the reason
        /// instead of failing on a precondition it never set.
        /// </summary>
        private static Case AidFixture(string c)
        {
            Map map = Find.AnyPlayerHomeMap;
            Case shared = fixture;
            if (shared != null && shared.record.state == TributaryState.Held && !shared.town.Destroyed
                && shared.town.Faction == ClientOf(shared.record) && Tributaries.ColonyFor(shared.town).map != null
                && AidNoAnswer(shared.town, map) == null)
                return Fixture(c);
            int offered = 0;
            var blocked = new List<string>();
            Case x = HeldTown(c, t =>
            {
                string why = AidNoAnswer(t, map);
                if (why == null)
                {
                    offered++;
                    return Tributaries.ColonyFor(t).reachable;
                }
                if (blocked.Count < 4) blocked.Add(why);
                return false;
            }, quiet: true);
            if (x == null)
                Skip(c, map == null ? "no colony map to call from"
                    : offered == 0 ? $"no town whose kind may answer a call for aid here (the colony map is at {map.mapTemperature.SeasonalTemp:F1}): "
                        + (blocked.Count == 0 ? "no candidate town" : string.Join("; ", blocked))
                    : "no town of a kind that may answer a call for aid that the colony can reach");
            return x;
        }

        /// <summary>A held town answers a call for military aid (BridgeChecks.Aid.cs, t-aid): its unrest rises with the share of its garrison taken, and stops at 1.</summary>
        private static void AidLevy()
        {
            const string c = "aid levy";
            Case x = AidFixture(c);
            if (x == null) return;
            CompSettlementLife life = Life(x);
            float garrison = life.garrison, unrest = life.unrest, population = life.population;
            try
            {
                BridgeChecks.TAid(x.town, what => problems.Add($"{c}: {what}"));
            }
            finally
            {
                life.garrison = garrison;
                life.unrest = unrest;
                life.population = population;
                Clean(x);
            }
        }

        /// <summary>A gift: silver from the colony's stores into the client's treasury, the town calmer by min(0.2, N / (10 pop)), once in
        /// ten days; refused with no silver or no colony.</summary>
        private static void Gift()
        {
            const string c = "tribute: gift";
            Case x = Fixture(c);
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                FactionState fs = StateOf(x);
                Map colony = ColonyOf(x);
                int price = Tributaries.GiftPrice(life);
                Expect(c, price == 600, $"the price of a gift to 300 people is {price}, not 600");
                SetColonySilver(colony, 2 * price); // still affordable when the cooldown expires
                life.population = 100000f;
                Expect(c, Tributaries.CannotGift(r, x.town) != null, "a gift that costs more silver than the colony has was allowed");
                life.population = 300f;
                Tributaries.TestNoColony = true;
                Expect(c, Tributaries.CannotGift(r, x.town) != null, "a gift with no colony was allowed");
                Tributaries.TestNoColony = false;
                Expect(c, Tributaries.CannotGift(r, x.town) == null, "a gift the colony can afford was refused: " + Tributaries.CannotGift(r, x.town));
                float treasury = fs.treasury;
                life.unrest = 0.5f;
                int stores = Demands.ColonySilver(colony);
                int lastGift = r.lastGiftTick;
                DiplomacyChecks.BlockSilverSplit(() => Tributaries.SendGift(r));
                Expect(c, Demands.ColonySilver(colony) == stores && fs.treasury == treasury && life.unrest == 0.5f && r.lastGiftTick == lastGift,
                    "a blocked payment sent a gift or started its cooldown");
                Tributaries.SendGift(r);
                Expect(c, stores - Demands.ColonySilver(colony) == price, $"the colony paid {stores - Demands.ColonySilver(colony)} silver, expected {price}");
                Expect(c, Math.Abs(fs.treasury - treasury - price) <= 0.01f, "the gift did not reach the client's treasury");
                Expect(c, Math.Abs(life.unrest - (0.5f - Mathf.Min(0.2f, price / (300f * 10f)))) < 0.0001f, $"the unrest is {life.unrest:F4} after the gift");
                Expect(c, r.lastGiftTick == SimClock.Now && Tributaries.CannotGift(r, x.town) != null, "a second gift was allowed within ten days");
                r.lastGiftTick = SimClock.Now - 11 * GenDate.TicksPerDay;
                Expect(c, (Tributaries.CannotGift(r, x.town) != null) == (Demands.ColonySilver(colony) < price), "the cooldown still holds after ten days");
            }
            finally
            {
                Tributaries.TestNoColony = false;
                Clean(x);
            }
        }


        /// <summary>A held town is left in the world for the halfway save (prepared just before it, see <see cref="PrepareBoundary"/>): its
        /// payment falls due on the first day after the load.</summary>
        private static void BoundaryTown()
        {
            const string c = "tribute: due across the save";
            Case x = Fixture(c);
            if (x == null) return;
            boundaryRecordId = x.record.id;
            boundaryTownId = x.town.ID;
        }

        /// <summary>Just before the save: the record stands one day short of a payment, with a treasury that can pay and goods in the
        /// stores.</summary>
        private static void PrepareBoundary()
        {
            Expect("round trip", Comp.tributaries.Any(r => r.payments > 0 && r.lastPaymentTick >= 0 && r.missed > 0 && r.lastShortTick >= 0),
                "no tenure with a witnessed payment and short cycle reached the save");
            boundarySignature = null;
            boundaryGoods = false;
            if (boundaryRecordId < 0) return;
            TributaryRecord r = Tributaries.RecordById(boundaryRecordId);
            var s = LivingWorldComponent.WorldObjectById(boundaryTownId) as Settlement;
            if (r == null || r.state != TributaryState.Held || s == null)
            {
                Log.Message($"{Tag}the town held for the payment across the save is {r?.state.ToString() ?? "gone"}: not checked");
                boundaryRecordId = -1;
                return;
            }
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            Blank(r);
            r.accrualDays = Tuning.T.tributeIntervalDays - 1;
            r.shareDays = r.accrualDays * 0.5f;
            r.accruedSilver = 640.5f;
            r.arrears = 12.5f;
            r.rate = TributeRate.Normal;
            Comp.StateFor(Comp.FactionById(r.clientFactionId)).treasury = 5000f;
            life.stock[LWDefOf.LW_Food.index] = 1.2f * life.TargetStock(LWDefOf.LW_Food) + 400f;
            // Medicine asked for the payment due after the load, with a surplus of it (the automatic pick would be the food).
            CommodityDef med = LWDefOf.LW_Medicine;
            TributeGoods.GoodsPlan medPlan = TributeGoods.Plan(med, Tuning.T.tributeGoodsMaxValue, KnowHow.Effective(Comp.FactionById(r.clientFactionId)));
            if (medPlan.Any)
            {
                life.stock[med.index] = 1.2f * life.TargetStock(med) + Mathf.Ceil(3f * medPlan.madeValue / medPlan.count / (0.5f * med.silverPerUnit)) + 1f;
                r.goodsRequest = med.defName;
                boundaryGoods = true;
            }
            PrepareBoundaryLetters(r, s);
            boundarySignature = Sign();
        }

        /// <summary>After the load: the record is as it was, the payment is made exactly once on the day it falls due, and not again the
        /// day after.</summary>
        private static void CheckBoundary(LivingWorldComponent c)
        {
            if (boundaryRecordId < 0 || boundarySignature == null) return;
            const string name = "tribute: due across the save";
            TributaryRecord r = c.tributaries.FirstOrDefault(t => t.id == boundaryRecordId);
            if (r == null || r.state != TributaryState.Held)
            {
                problems.Add($"{name}: the record is {r?.state.ToString() ?? "gone"} after the load");
                return;
            }
            Expect(name, Math.Abs(r.accruedSilver - 640.5f) < 0.01f && Math.Abs(r.accrualDays - (Tuning.T.tributeIntervalDays - 1)) < 0.001f && Math.Abs(r.arrears - 12.5f) < 0.01f && r.payments == 0, $"the period came back as {r.accruedSilver} accrued over {r.accrualDays} days with {r.payments} payments");
            Faction client = c.FactionById(r.clientFactionId);
            var s = LivingWorldComponent.WorldObjectById(r.settlementId) as Settlement;
            if (client == null || s == null || !Tributaries.Demanded(r, s))
            {
                problems.Add($"{name}: the town is not charged after the load");
                return;
            }
            CheckBoundaryLetters(c, r);
            CommodityDef med = LWDefOf.LW_Medicine, food = LWDefOf.LW_Food;
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            if (boundaryGoods) Expect(name, r.goodsRequest == med.defName, $"the request for medicine came back as '{r.goodsRequest}'");
            float medStock = life.Stock(med), foodStock = life.Stock(food);
            // By pod, so that the payment is counted the day it is made (a convoy counts when it arrives).
            Tributaries.TestRevolt = false;
            Tributaries.TestNoParty = true;
            Tributaries.DailyStep(c, One, r);
            if (boundaryGoods) Expect(name, life.Stock(med) < medStock - 0.001f && Math.Abs(life.Stock(food) - foodStock) < 0.001f && r.goodsRequest == null, $"the payment after the load debited medicine {medStock - life.Stock(med):F2}, food {foodStock - life.Stock(food):F2}, and left the request '{r.goodsRequest}'");
            Expect(name, r.payments == 1 && r.accrualDays == 0f, $"{r.payments} payments after the day it fell due");
            int payments = r.payments;
            Tributaries.DailyStep(c, One, r);
            Tributaries.TestRevolt = null;
            Tributaries.TestNoParty = false;
            Expect(name, r.payments == payments && r.accrualDays == 1f, "a second payment the day after the first");
            Tributaries.Release(r);
            foreach (WorldParty p in WorldParty.All.Where(p => p.kind == LWPartyDefOf.LW_Tribute && p.recordId == r.id).ToList()) p.Destroy();
        }


        /// <summary>The record's tribute state, for the round trip of the save (floats to the cent: the save writes seven
        /// digits).</summary>
        private static string TributeSign(TributaryRecord r) =>
            $"{(int)r.rate}:{r.accruedSilver:F1}:{r.arrears:F1}:{r.shareDays:F1}:{r.accrualDays:F1}:{r.payments}:{r.missed}:{r.paidTotal:F1}:{r.lastPaymentTick}:{r.lastShortTick}:{r.convoyPartyId}:{r.lastRateTick}:{r.rateDays:F1}:{r.lastGiftTick}:{r.lastWarningTick}:{r.protectedUntilTick}:{r.abandonedUntilTick}:{r.lastThreatLetterTick}:{string.Join("/", r.toldWars ?? new List<int>())}:{r.goodsRequest}";

        /// <summary>Hand-built XML of a record: the new fields load, the ones it lacks load as defaults, and a rate byte out of range
        /// reads as the normal rate.</summary>
        private static void TributeMigration(string dir)
        {
            const string c = "migration (tribute)";
            TributaryRecord a = Load(dir, "<tr_id>9</tr_id><tr_state>1</tr_state><tr_rate>3</tr_rate><tr_accruedSilver>42.5</tr_accruedSilver><tr_accrualDays>4</tr_accrualDays><tr_payments>2</tr_payments><tr_paidTotal>900</tr_paidTotal><tr_lastRate>1234</tr_lastRate><tr_rateDays>4.5</tr_rateDays>");
            Expect(c, a != null && a.rate == TributeRate.Heavy && Math.Abs(a.accruedSilver - 42.5f) < 0.001f && a.accrualDays == 4f && a.payments == 2 && a.paidTotal == 900f && a.lastRateTick == 1234 && a.rateDays == 4.5f, "a record with A4's fields did not load them");
            Expect(c, a != null && a.arrears == 0f && a.shareDays == 0f && a.missed == 0 && a.convoyPartyId == -1 && a.lastGiftTick == FactionState.Never && a.lastWarningTick == FactionState.Never && a.lastPaymentTick == FactionState.Never && a.lastShortTick == FactionState.Never
                && a.protectedUntilTick == FactionState.Never && a.abandonedUntilTick == FactionState.Never && a.lastThreatLetterTick == FactionState.Never && (a.toldWars?.Count ?? 0) == 0, "the fields the record lacks did not load as defaults");
            TributaryRecord wars = Load(dir, "<tr_id>12</tr_id><tr_state>1</tr_state><tr_protectedUntil>5000</tr_protectedUntil><tr_abandonedUntil>6000</tr_abandonedUntil><tr_lastThreat>777</tr_lastThreat><tr_toldWars><li>5</li><li>9</li></tr_toldWars>");
            Expect(c, wars != null && wars.protectedUntilTick == 5000 && wars.abandonedUntilTick == 6000 && wars.lastThreatLetterTick == 777 && wars.toldWars != null && wars.toldWars.SequenceEqual(new[] { 5, 9 }), "a record with A5's fields did not load them");
            TributaryRecord b = Load(dir, "<tr_id>10</tr_id><tr_state>1</tr_state><tr_rate>99</tr_rate>");
            Expect(c, b != null && b.rate == TributeRate.Normal, "a rate byte out of range did not load as the normal rate");
            TributaryRecord d = Load(dir, "<tr_id>11</tr_id><tr_state>1</tr_state>");
            Expect(c, d != null && d.rate == TributeRate.Normal && d.accruedSilver == 0f && d.payments == 0 && d.rateDays == TributaryRecord.RateOpen, "a record from before tribute did not load with the normal rate, nothing owed and a rate that can be changed");
            // The goods request: a requestable commodity or keep is kept; an unknown defName, one that makes no goods, or none at all reads
            // as automatic.
            TributaryRecord med = Load(dir, "<tr_id>13</tr_id><tr_state>1</tr_state><tr_goods>LW_Medicine</tr_goods>");
            Expect(c, med != null && med.goodsRequest == "LW_Medicine", $"a request for medicine loaded as '{med?.goodsRequest}'");
            TributaryRecord keep = Load(dir, "<tr_id>14</tr_id><tr_state>1</tr_state><tr_goods>*keep</tr_goods>");
            Expect(c, keep != null && keep.goodsRequest == TributaryRecord.KeepGoods, $"a request to keep the goods loaded as '{keep?.goodsRequest}'");
            TributaryRecord unknown = Load(dir, "<tr_id>15</tr_id><tr_state>1</tr_state><tr_goods>LW_NoSuchCommodity</tr_goods>");
            Expect(c, unknown != null && unknown.goodsRequest == null, $"a request for an unknown commodity loaded as '{unknown?.goodsRequest}'");
            TributaryRecord animals = Load(dir, "<tr_id>16</tr_id><tr_state>1</tr_state><tr_goods>LW_Animals</tr_goods>");
            Expect(c, animals != null && animals.goodsRequest == null, $"a request for a commodity that makes no goods loaded as '{animals?.goodsRequest}'");
            Expect(c, d != null && d.goodsRequest == null, $"a record with no request loaded as '{d?.goodsRequest}'");
        }
    }
}
