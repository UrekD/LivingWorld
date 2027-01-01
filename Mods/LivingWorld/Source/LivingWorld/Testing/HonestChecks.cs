using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

/// <summary>Silver and goods that are really there: what the world announces, pays or sells is taken from somewhere and arrives where it was said.</summary>
public static partial class PrisonerChecks
{
    [HarmonyPatch(typeof(PrisonerChecks), nameof(Register))]
    private static class Honest
    {
        private static int count;

        private static void Postfix()
        {
            if (AutoTest.Plan != "prisoners") return;
            AutoTest.AfterReload.Add(() =>
            {
                DX x = DFixture(LivingWorldComponent.Instance, Neighbourhood.Home);
                if (x == null) { FixtureSkip("honest", "no two-town faction"); return; }
                try
                {
                    Case(x, "N2", PrincePurse);
                    Case(x, "N1", TenMeals);
                    Case(x, "N12", LateDelivery);
                    Case(x, "N4", RoadWares);
                    Case(x, "N41", FullPacks);
                    Case(x, "N11", OtherTown);
                    Case(x, "N17", StudyTop);
                }
                finally { DRestoreWorld(x); }
            });
            AutoTest.Checks.Add(() => AuditCount("Honest", count, 7));
        }

        private static void Case(DX x, string id, System.Action<DX> body)
        {
            var lords = x.map.lordManager.lords.ToList();
            var parties = WorldParty.All.ToList();
            DCase(x, id, () =>
            {
                try
                {
                    DStance(x.f, 0, false);
                    body(x);
                    count++;
                }
                finally
                {
                    foreach (Lord l in x.map.lordManager.lords.Except(lords).ToList()) Leave(l);
                    foreach (WorldParty p in WorldParty.All.Except(parties).ToList()) p.Disband();
                }
            });
        }

        private static void Leave(Lord lord)
        {
            foreach (Pawn p in lord.ownedPawns.ToList()) p.ExitMap(false, Rot4.North);
        }

        /// <summary>A trade caravan of the fixture's people through the game's own incident.</summary>
        private static Lord Caravan(DX x)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, x.map);
            parms.faction = x.f;
            parms.forced = true;
            parms.traderKind = x.f.def.caravanTraderKinds.First(k => k.tradeCurrency == TradeCurrency.Silver && k.permitRequiredForTrading == null && k.category != "Slaver");
            var prior = x.map.lordManager.lords.ToList();
            if (!IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(parms)) throw new System.Exception("precondition: the trade incident was refused");
            return x.map.lordManager.lords.Single(l => !prior.Contains(l) && l.LordJob is LordJob_TradeWithColony);
        }

        private static Figure Merchant(DX x, Lord lord) =>
            Figures.FindFor(Bridge.ContextOf(lord).originId, FigureRole.Merchant, x.f.loadID) ?? throw new System.Exception("precondition: the caravan has no known merchant");

        private static int TradeSilver(Figure f) => f.pawn.trader.Goods.Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);

        /// <summary>A merchant prince's extra silver is for sale in the trade window, came out of the treasury, and goes back there unspent.</summary>
        private static void PrincePurse(DX x)
        {
            Lord lord = Caravan(x);
            Figure f = Merchant(x, lord);
            Leave(lord);
            f.visits = Careers.PrinceVisits;
            int told = Careers.StatPrinceSilver;
            try
            {
                x.fs.treasury = 10000f;
                lord = Caravan(x);
                int brought = Careers.StatPrinceSilver - told;
                if (Merchant(x, lord) != f || f.visits != Careers.PrinceVisits + 1) throw new System.Exception("precondition: the prince did not come back");
                DExpect("N2", brought is >= 300 and <= 600 && x.fs.treasury == 10000f - brought, $"the prince announced {brought} silver, the treasury went from 10000 to {x.fs.treasury}");

                foreach ((float funds, int least, int most) in new[] { (10000f, 300, 600), (47f, 40, 40), (5f, 0, 0) })
                {
                    x.fs.treasury = funds;
                    int window = TradeSilver(f), before = Careers.StatPrinceSilver;
                    Careers.Notify_Led(f);
                    int said = Careers.StatPrinceSilver - before;
                    brought += said;
                    DExpect("N2", said >= least && said <= most && TradeSilver(f) == window + said && x.fs.treasury == funds - said,
                        $"at {funds} silver the prince announced {said}, the trade window went from {window} to {TradeSilver(f)}, the treasury to {x.fs.treasury}");
                }

                var parties = WorldParty.All.ToList();
                Leave(lord);
                WorldParty home = WorldParty.All.Except(parties).Single();
                float left = x.fs.treasury;
                home.kind.Worker.ArrivedHome(home);
                DExpect("N2", x.fs.treasury == left + brought, $"{brought} unspent silver went home, the treasury rose by {x.fs.treasury - left}");
            }
            finally { Careers.StatPrinceSilver = told; }
        }

        private static Thing GoodsOnMap(DX x, ThingDef def, int count)
        {
            Thing goods = ThingMaker.MakeThing(def);
            goods.stackCount = count;
            GenSpawn.Spawn(goods, GenRadial.RadialCellsAround(x.map.Center, 20, true).First(c =>
                c.Standable(x.map) && !c.Fogged(x.map) && c.GetItemCount(x.map) == 0 && c.GetEdifice(x.map) == null), x.map);
            goods.SetForbidden(false, false);
            return goods;
        }

        /// <summary>Hungry visitors pay for the ten meals they take, agree anew when those change, and the town eats once they are home.</summary>
        private static void TenMeals(DX x)
        {
            List<Thing> prior = VisitorPleas.ColonyMeals(x.map);
            var silver = SilverSnapshot(x.map);
            var always = (VisitorPleas.TestAlways, VisitorPleas.StatPleas);
            bool parties = LivingWorldMod.Stored.worldParties;
            int food = LWDefOf.LW_Food.index;
            float stored = x.tl.stock[food];
            Thing simple = null;
            var fine = new List<Thing>();
            int Fine() => fine.Where(t => !t.Destroyed).Sum(t => t.stackCount);
            try
            {
                x.fs.treasury = 10000f;
                VisitorPleas.TestAlways = true;
                foreach (Thing t in prior) t.SetForbidden(true, false);
                simple = GoodsOnMap(x, ThingDefOf.MealSimple, 4);
                for (int i = 0; i < 4; i++) fine.Add(GoodsOnMap(x, ThingDefOf.MealFine, 10));
                int mixed = Commissions.RoundPrice((4 * ThingDefOf.MealSimple.BaseMarketValue + 6 * ThingDefOf.MealFine.BaseMarketValue) * VisitorPleas.PriceFactor);
                int allFine = Commissions.RoundPrice(10 * ThingDefOf.MealFine.BaseMarketValue * VisitorPleas.PriceFactor);
                foreach (bool road in new[] { true, false })
                {
                    LivingWorldMod.Stored.worldParties = road;
                    simple.SetForbidden(false, false);
                    (Lord lord, ChoiceLetter_VisitorPlea l) = Hungry(x);
                    DExpect("N1", l.silver == mixed, $"four simple and six fine meals cost {l.silver} silver, worth {mixed}");

                    simple.SetForbidden(true, false);
                    int had = Fine();
                    float funds = x.fs.treasury, stock = x.tl.stock[food];
                    l.Choices.First().action();
                    DExpect("N1", Fine() == had && x.fs.treasury == funds && DNewLetters(x).Contains(l) && l.silver == allFine && DPlain(l.Text).Contains($"{allFine} silver"),
                        $"with only fine meals left the visitors took {had - Fine()} for {funds - x.fs.treasury} silver; the letter says {l.silver}, worth {allFine}");
                    if (DNewLetters(x).Contains(l)) l.Choices.First().action();
                    DExpect("N1", Fine() == had - 10 && x.fs.treasury == funds - allFine && !DNewLetters(x).Contains(l) && x.tl.stock[food] == stock,
                        $"agreed at {allFine}: {had - Fine()} meals for {funds - x.fs.treasury} silver, the town's food {stock} -> {x.tl.stock[food]} before they are home");

                    var before = WorldParty.All.ToList();
                    Leave(lord);
                    WorldParty home = WorldParty.All.Except(before).SingleOrDefault();
                    if (road != (home != null)) throw new System.Exception($"precondition: parties {(road ? "on" : "off")}, a party home: {home != null}");
                    if (road)
                    {
                        DExpect("N1", home.phase == PartyPhase.Returning && x.tl.stock[food] == stock, "the food was in the town before the visitors");
                        home.kind.Worker.ArrivedHome(home);
                    }
                    float gain = 10 * ThingDefOf.MealFine.BaseMarketValue / LWDefOf.LW_Food.silverPerUnit;
                    DExpect("N1", UnityEngine.Mathf.Abs(x.tl.stock[food] - stock - gain) < 0.01f, $"parties {(road ? "on" : "off")}: the town's food rose by {x.tl.stock[food] - stock}, ten fine meals are {gain}");
                }

                simple.SetForbidden(false, false);
                (Lord gone, ChoiceLetter_VisitorPlea late) = Hungry(x);
                Leave(gone);
                int left = simple.stackCount + Fine();
                float purse = x.fs.treasury;
                late.Choices.First().action();
                DExpect("N1", simple.stackCount + Fine() == left && x.fs.treasury == purse && !DNewLetters(x).Contains(late),
                    $"visitors who had left took {left - simple.stackCount - Fine()} meals for {purse - x.fs.treasury} silver");
            }
            finally
            {
                LivingWorldMod.Stored.worldParties = parties;
                silver();
                (VisitorPleas.TestAlways, VisitorPleas.StatPleas) = always;
                x.tl.stock[food] = stored;
                if (simple is { Destroyed: false }) simple.Destroy();
                foreach (Thing t in fine) if (!t.Destroyed) t.Destroy();
                foreach (Thing t in prior) if (t.Spawned) t.SetForbidden(false, false);
            }
        }

        /// <summary>A delivery letter answered after the merchant left moves nothing and keeps the order; on the next visit the goods are paid once.</summary>
        private static void LateDelivery(DX x)
        {
            const int Count = 40, Price = 200;
            ThingDef def = ThingDefOf.WoodLog;
            Lord lord = Caravan(x);
            Figure f = Merchant(x, lord);
            var market = new CommissionChecks.MarketSnap(LivingWorldComponent.WorldObjectById(f.homeId).GetComponent<CompSettlementLife>());
            var silver = SilverSnapshot(x.map);
            Thing wood = null;
            (int, int, ThingDef, float) Books() => (Commissions.CountOn(x.map, def), Demands.ColonySilver(x.map), f.commissionDef, x.fs.treasury);
            try
            {
                wood = GoodsOnMap(x, def, Count);
                x.fs.treasury = 10000f;
                Commissions.Open(f, def, Count, Price);
                var l = (ChoiceLetter_Commission)LetterMaker.MakeLetter(LWLetterDefOf.LW_Commission);
                (l.figureId, l.thing, l.count, l.price, l.delivery, l.orderId) = (f.id, def, Count, Price, true, f.commissionId);
                Leave(lord);
                var before = Books();
                bool closed = Commissions.Accept(l);
                DExpect("N12", closed && Books() == before, $"after the merchant left the letter (closed {closed}) changed wood, silver, order and treasury from {before} to {Books()}");

                lord = Caravan(x);
                if (Merchant(x, lord) != f || f.commissionDef != def) throw new System.Exception("precondition: the merchant did not come back for the order");
                before = Books();
                closed = Commissions.Accept(l);
                DExpect("N12", closed && Books() == (before.Item1 - Count, before.Item2 + Price, null, before.Item4), $"with the merchant here the letter (closed {closed}) changed wood, silver, order and treasury from {before} to {Books()}");
            }
            finally
            {
                Commissions.End(f);
                silver();
                market.Restore();
                if (wood is { Destroyed: false }) wood.Destroy();
            }
        }

        /// <summary>Merchants a player caravan traded with on the road bring to the gate what is left of those wares; others bring the game's.</summary>
        private static void RoadWares(DX x)
        {
            x.fs.treasury = 0f; // no extra silver of a merchant prince
            foreach (bool met in new[] { true, false })
            {
                IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, x.map);
                parms.faction = x.f;
                parms.traderKind = x.f.def.caravanTraderKinds.First(k => k.tradeCurrency == TradeCurrency.Silver && k.permitRequiredForTrading == null && k.category != "Slaver");
                WorldParty p = Bridge.LaunchTraders(IncidentDefOf.TraderCaravanArrival, parms, x.map, x.t);
                var left = new List<(ThingDef def, int count)> { (ThingDefOf.Silver, 7), (ThingDefOf.Gold, 11), (ThingDefOf.Steel, 30) };
                if (met)
                {
                    if (!p.Goods.Any()) throw new System.Exception("precondition: the merchants have no wares on the road");
                    ThingOwner wares = p.GetDirectlyHeldThings();
                    wares.ClearAndDestroyContents();
                    foreach ((ThingDef def, int n) in left)
                    {
                        Thing t = ThingMaker.MakeThing(def);
                        t.stackCount = n;
                        wares.TryAdd(t);
                    }
                }
                var prior = x.map.lordManager.lords.ToList();
                if (!p.kind.Worker.ArrivedAtDestination(p)) throw new System.Exception("precondition: the merchants did not enter the map");
                p.Disband();
                Lord lord = x.map.lordManager.lords.Single(l => !prior.Contains(l) && l.LordJob is LordJob_TradeWithColony);
                var gate = TraderCaravanUtility.FindTrader(lord).trader.Goods.Where(t => t is not Pawn).Select(t => (t.def, t.stackCount)).ToList();
                DExpect("N4", met ? gate.Count == left.Count && left.All(gate.Contains) : gate.Count > 0 && !left.All(gate.Contains),
                    $"wares {(met ? "left after trade on the road" : "nobody saw")}: at the gate {string.Join(", ", gate.Select(g => $"{g.stackCount} {g.def.defName}"))}");
                Leave(lord);
            }
        }

        /// <summary>Pack animals that take nothing: another one brings the road's wares to trade, and what none of them takes is back in the town's books once the party is gone.</summary>
        private static void FullPacks(DX x)
        {
            AccessTools.FieldRef<ThingOwner, int> room = AccessTools.FieldRefAccess<ThingOwner, int>("maxStacks");
            CompSettlementLife life = x.t.GetComponent<CompSettlementLife>();
            var market = new CommissionChecks.MarketSnap(life);
            var left = new List<(ThingDef def, int count)> { (ThingDefOf.Silver, 7), (ThingDefOf.Gold, 11), (ThingDefOf.Steel, 30) };
            try
            {
                foreach (bool all in new[] { false, true })
                {
                    int animals = 0;
                    for (int tries = 0; tries < 12 && animals < (all ? 1 : 2); tries++)
                    {
                        x.fs.treasury = 0f; // no extra silver of a merchant prince
                        IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, x.map);
                        parms.faction = x.f;
                        parms.traderKind = x.f.def.caravanTraderKinds.Where(k => k.tradeCurrency == TradeCurrency.Silver && k.permitRequiredForTrading == null && k.category != "Slaver").RandomElement();
                        WorldParty p = Bridge.LaunchTraders(IncidentDefOf.TraderCaravanArrival, parms, x.map, x.t);
                        if (!p.Goods.Any()) throw new System.Exception("precondition: the merchants have no wares on the road");
                        ThingOwner wares = p.GetDirectlyHeldThings();
                        wares.ClearAndDestroyContents();
                        foreach ((ThingDef def, int n) in left)
                        {
                            Thing t = ThingMaker.MakeThing(def);
                            t.stackCount = n;
                            wares.TryAdd(t);
                        }
                        var had = new List<(ThingOwner pack, int stacks)>();
                        float[] before = (float[])life.stock.Clone();
                        var prior = x.map.lordManager.lords.ToList();
                        try
                        {
                            WorldParty.TestPacks = carriers =>
                            {
                                animals = carriers.Count;
                                foreach (Pawn c in all ? carriers : carriers.Take(1))
                                {
                                    ThingOwner pack = c.inventory.innerContainer;
                                    had.Add((pack, room(pack)));
                                    room(pack) = 0;
                                }
                            };
                            if (!p.kind.Worker.ArrivedAtDestination(p)) throw new System.Exception("precondition: the merchants did not enter the map");
                        }
                        finally
                        {
                            WorldParty.TestPacks = null;
                            foreach ((ThingOwner pack, int stacks) in had) room(pack) = stacks;
                        }
                        p.Disband();
                        Lord lord = x.map.lordManager.lords.Single(l => !prior.Contains(l) && l.LordJob is LordJob_TradeWithColony);
                        if (animals >= (all ? 1 : 2))
                        {
                            var gate = TraderCaravanUtility.FindTrader(lord).trader.Goods.Where(t => t is not Pawn).Select(t => (t.def, t.stackCount)).ToList();
                            float[] back = new float[before.Length];
                            if (all) foreach ((ThingDef def, int n) in left) if (Commodities.Of(def) is { } c) back[c.index] += def.BaseMarketValue * n / c.silverPerUnit;
                            bool booked = Enumerable.Range(0, back.Length).All(i => System.Math.Abs(life.stock[i] - before[i] - back[i]) < 0.01f) && x.fs.treasury == (all ? 7f : 0f);
                            DExpect("N41", (all ? gate.Count == 0 : gate.Count == left.Count && left.All(gate.Contains)) && booked,
                                $"{animals} pack animals, {(all ? "all" : "one")} full: to trade {string.Join(", ", gate.Select(g => $"{g.stackCount} {g.def.defName}"))}, back in {x.t.Label} {string.Join(", ", Commodities.All.Where(c => life.stock[c.index] != before[c.index]).Select(c => $"{life.stock[c.index] - before[c.index]:F2} {c.defName}"))} of {back.Sum():F2}, {x.fs.treasury} silver");
                        }
                        Leave(lord);
                    }
                    if (animals < (all ? 1 : 2)) throw new System.Exception($"precondition: no caravan with {(all ? 1 : 2)} pack animals");
                }
            }
            finally { market.Restore(); }
        }

        /// <summary>The visitors the letter points at belong to another town by now: nobody is paid and nothing is taken.</summary>
        private static void OtherTown(DX x)
        {
            List<Thing> prior = VisitorPleas.ColonyMeals(x.map);
            var silver = SilverSnapshot(x.map);
            var always = (VisitorPleas.TestAlways, VisitorPleas.StatPleas);
            float fame = x.tl.fame;
            Thing meals = null;
            try
            {
                x.fs.treasury = 10000f;
                VisitorPleas.TestAlways = true;
                foreach (Thing t in prior) t.SetForbidden(true, false);
                meals = GoodsOnMap(x, ThingDefOf.MealSimple, 10);
                (Lord lord, ChoiceLetter_VisitorPlea l) = Hungry(x);
                IncidentContext ctx = Bridge.ContextOf(lord);
                ctx.originId = x.t2.ID;
                int had = Demands.ColonySilver(x.map);
                OfferResult answer = VisitorPleas.TryAccept(l);
                DExpect("N11", answer == OfferResult.Moot && Demands.ColonySilver(x.map) == had && x.fs.treasury == 10000f && meals is { Destroyed: false, stackCount: 10 } && ctx.lw_food == 0f && x.tl.fame == fame,
                    $"a letter from {x.t.Label} answered with visitors of {x.t2.Label}: {answer}, {Demands.ColonySilver(x.map) - had} silver, {10000f - x.fs.treasury} from the treasury, they carry {ctx.lw_food} food");
                ctx.originId = x.t.ID;
                answer = VisitorPleas.TryAccept(l);
                DExpect("N11", answer == OfferResult.Done && ctx.lw_food > 0f, $"with visitors of the town that asked: {answer}, they carry {ctx.lw_food} food");
            }
            finally
            {
                silver();
                x.tl.fame = fame;
                (VisitorPleas.TestAlways, VisitorPleas.StatPleas) = always;
                if (meals is { Destroyed: false }) meals.Destroy();
                foreach (Thing t in prior) if (t.Spawned) t.SetForbidden(false, false);
            }
        }

        /// <summary>A student with room for 500 experience below the top of the skill: the menu and the letter name what the skill keeps.</summary>
        private static void StudyTop(DX x)
        {
            AX a = AFixture(x.comp, x.map) ?? throw new System.Exception("precondition: no faction with two reachable towns that can teach");
            try
            {
                HAdvance(20 * GenDate.TicksPerDay, () =>
                {
                    Abroad.TestColonyTech = TechLevel.Animal;
                    SkillDef skill = AExpectedSkill(a.tl);
                    Pawn p = AGen(a, q =>
                    {
                        SkillRecord r = q.skills.GetSkill(skill);
                        r.Level = SkillRecord.MaxLevel;
                        r.xpSinceLastLevel = r.XpRequiredForLevelUp - 501f;
                        r.passion = Passion.Minor;
                    }, false, skill);
                    string menu = Abroad.MenuOptions(a.t).Select(o => o.Label).SingleOrDefault(l => l.StartsWith(p.LabelShort + ":"));
                    DExpect("N17", menu?.Contains("about 500 experience") == true, $"the menu with room for 500: '{menu}'");
                    WorldParty trip = AArrived(a, p, a.t, EnvoyMission.PlayerLearn);
                    trip.lw_abroadSince = ANow - Tuning.T.abroadLearnDays * GenDate.TicksPerDay;
                    trip.lw_abroadUntil = ANow;
                    float before = AXp(p, skill);
                    AStep(trip);
                    DExpect("N17", Mathf.Abs(AXp(p, skill) - before - 500f) < 1f, $"experience {before}->{AXp(p, skill)} with room for 500");
                    string letter = string.Join(" | ", ANewLetters(a).Select(DText));
                    DExpect("N17", letter.Contains("(500 experience)"), $"the letter with 500 kept: '{letter}'");
                    AHome(a, trip);
                });
            }
            finally
            {
                AFinish(a, "N17");
                ARestoreRelations(a.f, a.e, a.relations);
                foreach (Map m in Find.Maps) m.attackTargetsCache.Notify_FactionHostilityChanged(Faction.OfPlayer, a.f);
            }
        }

        /// <summary>Visitors from the fixture's town, which starves, and the letter they send.</summary>
        private static (Lord, ChoiceLetter_VisitorPlea) Hungry(DX x)
        {
            Lord lord = LordMaker.MakeNewLord(x.f, new LordJob_VisitColony(x.f, x.map.Center), x.map, new[] { DSpawn(x, DFresh(x, x.f)) });
            IncidentContext ctx = Bridge.ContextOf(lord) ?? throw new System.Exception("precondition: the visitors have no home");
            (ctx.originId, ctx.originName, ctx.story, ctx.pleaAsked) = (x.t.ID, x.t.Label, (byte)HomeStory.Starving, false);
            ctx.createdTicks = DNow - 4 * GenDate.TicksPerHour;
            VisitorPleas.TryPlea(x.comp, ctx, lord);
            return (lord, DNewLetters(x).OfType<ChoiceLetter_VisitorPlea>().Last());
        }
    }
}
