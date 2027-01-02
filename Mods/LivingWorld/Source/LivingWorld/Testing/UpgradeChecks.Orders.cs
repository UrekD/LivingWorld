using System;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static partial class UpgradeChecks
{
    private static void Orders(XElement component)
    {
        XElement a = component.Element("figures").Elements("li").Single(x => (int?)x.Element("commissionPrice") > 0);
        XElement b = component.Element("purchaseOrders").Elements("li").Single();
        Figure buyer = Figures.ById((int)a.Element("id")), seller = Figures.ById((int)b.Element("figure"));
        PurchaseOrder order = PurchaseOrders.ById((int)b.Element("id"));
        int price = (int)a.Element("commissionPrice"), cost = (int)b.Element("price");
        int sold = (int)a.Element("commissionCount"), bought = (int)b.Element("count");
        int now = Find.TickManager.TicksGame;
        Map map = Neighbourhood.Home;
        Case("commission-load", buyer.commissionId == (int)a.Element("commissionId") && buyer.factionId == (int)a.Element("faction")
            && buyer.homeId == (int)a.Element("home") && buyer.commissionDef.defName == (string)a.Element("commissionDef")
            && buyer.commissionCount == sold && sold > 0 && buyer.commissionPrice == price && buyer.commissionDue == (int)a.Element("commissionDue")
            && buyer.commissionDue > now, $"merchant {buyer.id} owes {price}");
        Case("purchase-load", buyer != seller && order.figureId == seller.id && seller.homeId == (int)b.Element("town")
            && order.townId == seller.homeId && seller.factionId == (int)b.Element("owner") && order.ownerFactionId == seller.factionId
            && order.thing.defName == (string)b.Element("thing") && order.stuff?.defName == (string)b.Element("stuff")
            && order.commodity.defName == (string)b.Element("commodity") && order.units == (float)b.Element("units") && order.units > 0
            && order.count == bought && bought > 0 && order.price == cost && cost > 0
            && order.expiresTick == (int)b.Element("expires") && order.expiresTick > now, $"merchant {seller.id} asks {cost}");

        void Visit(Figure f, CommodityDef c, bool buy, Action settle)
        {
            var town = (Settlement)LivingWorldComponent.WorldObjectById(f.homeId);
            var life = town.GetComponent<CompSettlementLife>();
            if (!f.Available || c == null) throw new InvalidOperationException($"cannot stage visit by {f.name}");
            SettlementEconomy.RecomputeProfile(life); // rebuilt at the first tick after a load; until then every price reads 1
            float stock = life.Stock(c), factor = MarketTrade.PlayerFactorAt(life, c, buy);
            Pawn p = f.pawn;
            try
            {
                life.stock[c.index] = 0;
                if (MarketTrade.PlayerFactorAt(life, c, buy) == factor) life.stock[c.index] = 10 * life.TargetStock(c);
                Case("market-change", MarketTrade.PlayerFactorAt(life, c, buy) != factor, $"old factor {factor} for {c.defName}");
                Find.WorldPawns.RemovePawn(p);
                GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                if (buy) PurchaseOrders.Notify_MerchantOnMap(f, town, map);
                else Commissions.Notify_MerchantOnMap(f, town, map);
                float changed = life.Stock(c);
                try { settle(); }
                finally { life.stock[c.index] += stock - changed; }
            }
            finally
            {
                if (p.Spawned) p.DeSpawn();
                if (!Find.WorldPawns.Contains(p)) Find.WorldPawns.PassToWorld(p);
            }
        }

        Visit(buyer, Commodities.Of(buyer.commissionDef), false, () =>
        {
            var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Commission>()
                .Single(l => l.delivery && l.figureId == buyer.id && l.orderId == buyer.commissionId);
            ThingDef goods = buyer.commissionDef;
            var payer = LivingWorldComponent.Instance.StateFor(buyer.pawn.Faction);
            float treasury = payer.treasury;
            int coins = Demands.ColonySilver(map), have = Commissions.CountOn(map, goods);
            bool Paid() => buyer.commissionDef == null && payer.treasury == treasury && Demands.ColonySilver(map) == coins + price
                && Commissions.CountOn(map, goods) == have - sold;
            Case("commission-delivery", letter.price == price && Commissions.Accept(letter) && Paid(), $"payment {price} for {sold}");
            Commissions.Accept(letter);
            Case("commission-retry", Paid(), "same delivery letter");
            Find.LetterStack.RemoveLetter(letter);
        });
        Visit(seller, order.commodity, true, () =>
        {
            var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Purchase>().Single(l => l.orderId == order.id && l.figureId == seller.id);
            var payee = LivingWorldComponent.Instance.StateFor(seller.pawn.Faction);
            float treasury = payee.treasury;
            int Goods() => map.listerThings.ThingsOfDef(order.thing).Where(t => t.Stuff == order.stuff).Sum(t => t.stackCount);
            int coins = Demands.ColonySilver(map), have = Goods();
            bool Received() => PurchaseOrders.ById(order.id) == null && Demands.ColonySilver(map) == coins - cost
                && payee.treasury == treasury + cost && Goods() == have + bought;
            Case("purchase-delivery", coins >= 2 * cost && PurchaseOrders.Accept(letter) && Received(), $"cost {cost} for {bought}");
            PurchaseOrders.Accept(letter);
            Case("purchase-retry", Received(), "same purchase letter");
        });
    }
}
