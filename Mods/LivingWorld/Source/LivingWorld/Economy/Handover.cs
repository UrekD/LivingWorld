using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A caravan at a town hands goods over: the receipt and command shape shared by a delivered commission and a filled trade
    /// request. The town's stores gain stock and recent trade, never the unsaved NPC import flow; not a sale, no credits.
    /// </summary>
    public static class Handover
    {
        private static Texture2D icon;

        // Vanilla requests have no HP floor. A fixed-price order requires the full-value part of the market health curve.
        public static bool CanGive(Thing t) => t.def.category == ThingCategory.Item && CanFillRequest(t)
            && !CompBiocodable.IsBiocoded(t) && (!t.def.useHitPoints || t.HitPoints >= 0.9f * t.MaxHitPoints)
            && t.MarketValue > 0f;

        /// <summary>Forbidden goods count too, but go last: forbidding is how the colony keeps ordered meals from being eaten until the merchant comes.</summary>
        internal static IEnumerable<Thing> CheapestFirst(IEnumerable<Thing> goods) =>
            goods.Where(CanGive).OrderBy(t => t.Spawned && t.IsForbidden(Faction.OfPlayer)).ThenBy(t => t.MarketValue).ThenBy(t => t.thingIDNumber);

        private static IEnumerable<Thing> Available(Caravan c, ThingDef def) =>
            CheapestFirst(CaravanInventoryUtility.AllInventoryItems(c).Where(t => t.def == def));

        /// <summary>Vanilla's rule for what a trade request takes: fresh, not worn by a corpse, quality Normal or better.</summary>
        internal static bool CanFillRequest(Thing t)
        {
            if (t.GetRotStage() != RotStage.Fresh) return false;
            if (t is Apparel { WornByCorpse: true }) return false;
            CompQuality q = t.TryGetComp<CompQuality>();
            return q == null || (int)q.Quality >= (int)QualityCategory.Normal;
        }

        public static bool Has(Caravan c, ThingDef def, int count) => Count(c, def) >= count;

        /// <summary>Units of <paramref name="def"/> in the caravan that <see cref="CanGive"/> accepts.</summary>
        public static int Count(Caravan c, ThingDef def, bool tradeRequest = false)
        {
            if (c == null || def == null) return 0;
            if (tradeRequest)
                return CaravanInventoryUtility.AllInventoryItems(c).Where(t => t.def == def && CanFillRequest(t)).Sum(t => t.stackCount);
            return Available(c, def).Sum(t => t.stackCount);
        }

        /// <summary>Takes and destroys <paramref name="count"/> givable units (the caller checked <see cref="Has"/>).</summary>
        public static void Take(Caravan c, ThingDef def, int count)
        {
            foreach (Thing t in Available(c, def).ToList())
            {
                if (count <= 0) break;
                int take = Mathf.Min(count, t.stackCount);
                t.holdingOwner.Take(t, take).Destroy();
                count -= take;
            }
        }

        /// <summary>Silver into the caravan, in stacks no taller than the stack limit.</summary>
        public static void Pay(Caravan c, int silver)
        {
            while (silver > 0)
            {
                Thing s = ThingMaker.MakeThing(ThingDefOf.Silver);
                s.stackCount = Mathf.Min(silver, s.def.stackLimit);
                silver -= s.stackCount;
                CaravanInventoryUtility.GiveThing(c, s);
            }
        }

        /// <summary>The commodity units goods are worth to a town's stores (0 and a null commodity for goods that do not trade).</summary>
        public static float Units(ThingDef def, int count, out CommodityDef c)
        {
            c = Commodities.Of(def);
            return c == null ? 0f : def.BaseMarketValue * count / c.silverPerUnit;
        }

        /// <summary>The town takes the goods into its stores and counts them as recent trade. Returns the units added.</summary>
        public static float Receive(CompSettlementLife life, ThingDef def, int count)
        {
            float units = Units(def, count, out CommodityDef c);
            if (life == null || !life.initialized || c == null || c.index >= life.stock.Length) return 0f;
            life.stock[c.index] += units;
            life.recentTrade += units;
            return units;
        }

        /// <summary>A handover command shaped like vanilla's "fulfil trade request". <paramref name="iconOverride"/> picks the
        /// caller's glyph; without it the cached default stays, so a commercial delivery never grows a coffin (INVENTORY: KEEP).</summary>
        public static Command_Action Command(string label, string desc, string confirmText, Action confirmed, string disabledReason, Texture2D iconOverride = null, string confirmLabel = null)
        {
            Texture2D used = iconOverride;
            if (used == null)
            {
                icon ??= ContentFinder<Texture2D>.Get("UI/Commands/FulfillTradeRequest");
                used = icon;
            }
            var command = new Command_Action
            {
                defaultLabel = label,
                defaultDesc = desc,
                icon = used,
                groupable = false,
                action = () => Find.WindowStack.Add(OrderView.Confirmation(confirmText, confirmed, confirmLabel)),
            };
            if (disabledReason != null) command.Disable(disabledReason);
            return command;
        }
    }
}
