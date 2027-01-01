using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Merchant caravans between settlements: carry a commodity from where it is plentiful to where it is short,
    /// which evens prices out over time and makes trade partners friends.
    /// </summary>
    public static class Trade
    {
        public const float MaxRange = 14f;

        /// <summary>Price factors of every settlement for today (index = activeSettlements order).</summary>
        private static float[][] prices = new float[0][];
        private static readonly System.Collections.Generic.List<CompSettlementLife> near = new System.Collections.Generic.List<CompSettlementLife>();
        private static readonly System.Collections.Generic.Dictionary<CompSettlementLife, int> slot = new System.Collections.Generic.Dictionary<CompSettlementLife, int>();
        private static readonly System.Collections.Generic.List<int> linked = new System.Collections.Generic.List<int>();

        /// <summary>Merchants launched and deliveries made at once because the peaceful ceiling was reached (diagnostics, tests).</summary>
        public static int StatLaunched, StatSkippedFull;

        internal static void CachePrices(LivingWorldComponent comp)
        {
            int n = comp.activeSettlements.Count, c = Commodities.Count;
            if (prices.Length < n) System.Array.Resize(ref prices, n);
            slot.Clear();
            for (int i = 0; i < n; i++)
            {
                CompSettlementLife s = comp.activeSettlements[i];
                slot[s] = i;
                if (prices[i] == null || prices[i].Length != c) prices[i] = new float[c];
                for (int k = 0; k < c; k++) prices[i][k] = s.PriceFactor(Commodities.All[k]);
            }
        }

        public static void DailyStep(LivingWorldComponent comp, float pace)
        {
            if (!LivingWorldMod.Settings.simulateEconomy) return;
            CachePrices(comp);
            float traffic = PartyBudget.TrafficFactor(); // exactly 1 in history and at Normal: the roll below is bit-identical to what it was
            foreach (CompSettlementLife s in comp.activeSettlements)
            {
                if (!s.Active || Sickness.Shut(s)) continue;
                FactionState fs = comp.StateFor(s.Settlement.Faction);
                if (fs == null || s.Settlement.Faction.def.permanentEnemy) continue;
                float chance = DayChance(fs, s, pace, traffic);
                if (!Rand.Chance(chance)) continue;
                if (!FindDeal(comp, s, out CompSettlementLife dest, out CommodityDef good, out float amount)) continue;
                if (SendSeam != null) SendSeam(s, dest, good, amount);
                else Send(comp, s, dest, good, amount);
            }
        }

        /// <summary>Test seam: when set, DailyStep reports a deal here instead of sending it (the inert proof compares the deals with the pre-traffic rule, which needs the world to stay as it was).</summary>
        internal static System.Action<CompSettlementLife, CompSettlementLife, CommodityDef, float> SendSeam;

        /// <summary>The chance DailyStep rolls for a town: its base chance times the traffic factor (which is exactly 1 in history and at Normal).</summary>
        internal static float DayChance(FactionState fs, CompSettlementLife s, float pace, float traffic) => RollChance(fs, s, pace) * traffic;

        /// <summary>A town's daily chance to look for a deal, before the traffic level.</summary>
        internal static float RollChance(FactionState fs, CompSettlementLife s, float pace) =>
            0.1f * pace * fs.TraitFactor(t => t.tradeVolume) * s.Tier.tradeFactor * (0.5f + s.prosperity);

        internal static bool FindDeal(LivingWorldComponent comp, CompSettlementLife from, out CompSettlementLife best, out CommodityDef bestGood, out float bestAmount)
        {
            best = null;
            bestGood = null;
            bestAmount = 0f;
            if (Sickness.Shut(from)) return false;
            float bestScore = 0f;
            Faction f = from.Settlement.Faction;
            PlanetTile tile = from.Settlement.Tile;
            float capacity = 30f + from.population * 0.6f * from.Tier.tradeFactor;
            float[] fromPrices = slot.TryGetValue(from, out int fi) ? prices[fi] : null;
            float range = Candidates(comp, from, near);
            foreach (CompSettlementLife to in near)
            {
                if (to == from || !to.Active || Sickness.Shut(to)) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(tile, to.Settlement.Tile);
                if (d > range) continue;
                Faction tf = to.Settlement.Faction;
                if (tf.HostileTo(f) || tf.def.permanentEnemy) continue;
                float[] toPrices = slot.TryGetValue(to, out int ti) ? prices[ti] : null;
                bool reached = false; // asked once, when this town first has the best offer
                foreach (CommodityDef c in Commodities.All)
                {
                    float surplus = from.Stock(c) - from.TargetStock(c) * 1.1f;
                    if (surplus <= 1f) continue;
                    float gap = (toPrices?[c.index] ?? to.PriceFactor(c)) - (fromPrices?[c.index] ?? from.PriceFactor(c));
                    if (gap < 0.35f) continue;
                    float amount = Mathf.Min(surplus, capacity, to.TargetStock(c));
                    float score = gap * amount / (d + 4f);
                    if (score > bestScore)
                    {
                        // A town across the water must not outbid one the merchants can walk to.
                        if (!reached && !(reached = Find.WorldReachability.CanReach(tile, to.Settlement.Tile))) break;
                        bestScore = score;
                        best = to;
                        bestGood = c;
                        bestAmount = amount;
                    }
                }
            }
            return best != null;
        }

        /// <summary>The towns a deal from this one may go to, into results; returns the reach used. Road-linked partners beyond MaxRange come after the ones Near found (which are unchanged), not from a wider Near: a bucket is only RangeTiles wide.</summary>
        internal static float Candidates(LivingWorldComponent comp, CompSettlementLife from, System.Collections.Generic.List<CompSettlementLife> results)
        {
            comp.spatial.Near(from.Settlement.Tile, MaxRange, results);
            float range = MaxRange + PartyBudget.RoadRangeBonus();
            if (range > MaxRange) AddRoadLinked(from, range, results);
            return range;
        }

        /// <summary>Adds to results the towns the seller is joined to by finished roads (finished, not decaying routes, from town to town; read-only) that lie within range tiles, as do the towns between, and were not already found.</summary>
        private static void AddRoadLinked(CompSettlementLife from, float range, System.Collections.Generic.List<CompSettlementLife> results)
        {
            RoadState st = Roads.Active ? Roads.State : null;
            if (st == null) return;
            PlanetTile tile = from.Settlement.Tile;
            linked.Clear();
            linked.Add(from.Settlement.ID);
            // A road is only built between towns that already trade, so one beyond MaxRange is reached through the towns between.
            for (int i = 0; i < linked.Count; i++)
                foreach (RoadRoute r in st.routes)
                {
                    if (r.state != RouteState.Finished || r.decaying) continue;
                    int other = r.builderId == linked[i] ? r.otherId : r.otherId == linked[i] ? r.builderId : -1;
                    if (other < 0 || linked.Contains(other) || !(LivingWorldComponent.WorldObjectById(other) is Settlement s)) continue;
                    CompSettlementLife life = s.GetComponent<CompSettlementLife>();
                    if (life == null || !life.Active || Find.WorldGrid.ApproxDistanceInTiles(tile, s.Tile) > range) continue;
                    linked.Add(other);
                    if (!results.Contains(life)) results.Add(life);
                }
        }

        internal static void Send(LivingWorldComponent comp, CompSettlementLife from, CompSettlementLife to, CommodityDef good, float amount)
        {
            if (Sickness.Shut(from) || Sickness.Shut(to)) return;
            bool travel = PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_Merchants);
            from.stock[good.index] -= amount;
            if (travel)
            {
                WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Merchants, from.Settlement.Faction, from.Settlement, to.Settlement);
                p.cargo[good.index] = amount;
                p.strength = 40f + amount * 0.3f;
                StatLaunched++;
                return;
            }
            if (!SimClock.InHistory) StatSkippedFull++; // history delivers at once by design: only a full live map counts
            Deliver(comp, from.Settlement, to, good.index, amount, out float profit);
            Earn(comp, from.Settlement, profit, amount);
        }

        /// <summary>Goods arrive: the buyer's stock rises; returns the seller's profit (silver).</summary>
        public static void Deliver(LivingWorldComponent comp, Settlement seller, CompSettlementLife buyer, int good, float amount, out float profit)
        {
            CommodityDef c = Commodities.All[good];
            float price = buyer.PriceFactor(c);
            buyer.stock[good] += amount;
            buyer.AddImport(c, amount);
            buyer.recentTrade += amount;
            profit = amount * Mathf.Max(0.1f, price - 0.8f);
            Diplomacy.AddTrade(seller?.Faction, buyer.Settlement.Faction, amount / PartyBudget.TrafficFactor()); // the extra deliveries of a busier level do not add trade-link drift: politics stay as at Normal (exactly 1 in history and at Normal)
            Roads.NoteDelivery(seller, buyer.Settlement, amount);
            Faiths.Notify_Delivery(seller, buyer, amount);
            Peoples.Notify_Delivery(seller, buyer, amount);
        }

        public static void Earn(LivingWorldComponent comp, Settlement home, float profit, float volume)
        {
            if (home == null) return;
            CompSettlementLife life = home.GetComponent<CompSettlementLife>();
            if (life != null && life.initialized) life.recentTrade += volume;
            FactionState fs = comp.StateFor(home.Faction);
            if (fs != null)
            {
                fs.treasury += profit;
                if (Testing.BalanceCounters.On) Testing.BalanceCounters.Silver("trade_profit", profit);
            }
        }
    }
}
