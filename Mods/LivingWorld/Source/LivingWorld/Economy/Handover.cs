using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// A caravan standing at a town hands goods over: the one receipt and the one command shape shared by a commission delivered at the
    /// merchant's town (People/Commissions.cs) and a vanilla special trade request filled (Incidents/TradeRequests.cs). What the town
    /// receives is stock and recent trade, as a player sale leaves them; never the NPC import flow (unsaved) and never the trader's inventory
    /// (the town consumes the goods). Not a sale: no deal, no aid credit, no arms credit.
    /// </summary>
    public static class Handover
    {
        private static Texture2D icon;

        /// <summary>Vanilla's rule for what a trade request takes: fresh, not worn by a corpse, quality Normal or better.</summary>
        public static bool CanGive(Thing t)
        {
            if (t.GetRotStage() != RotStage.Fresh) return false;
            if (t is Apparel { WornByCorpse: true }) return false;
            CompQuality q = t.TryGetComp<CompQuality>();
            return q == null || (int)q.Quality >= (int)QualityCategory.Normal;
        }

        public static bool Has(Caravan c, ThingDef def, int count) => CaravanInventoryUtility.HasThings(c, def, count, CanGive);

        /// <summary>Units of <paramref name="def"/> in the caravan that <see cref="CanGive"/> accepts.</summary>
        public static int Count(Caravan c, ThingDef def)
        {
            if (c == null || def == null) return 0;
            int n = 0;
            foreach (Thing t in CaravanInventoryUtility.AllInventoryItems(c))
                if (t.def == def && CanGive(t)) n += t.stackCount;
            return n;
        }

        /// <summary>Takes and destroys <paramref name="count"/> givable units (the caller checked <see cref="Has"/>).</summary>
        public static void Take(Caravan c, ThingDef def, int count)
        {
            int remaining = count;
            List<Thing> taken = CaravanInventoryUtility.TakeThings(c, t =>
            {
                if (t.def != def || !CanGive(t)) return 0;
                int n = Mathf.Min(remaining, t.stackCount);
                remaining -= n;
                return n;
            });
            foreach (Thing t in taken) t.Destroy();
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

        /// <summary>A handover command shaped like vanilla's "fulfil trade request": its icon, a confirmation, one callback.
        /// <paramref name="iconOverride"/> picks the caller's own glyph (SellNow, ReturnBody); without it the cached fulfilment
        /// default stays, so a commercial delivery never grows a coffin (INVENTORY: KEEP).</summary>
        public static Command_Action Command(string label, string desc, string confirmText, Action confirmed, string disabledReason, Texture2D iconOverride = null) =>
            Command<Command_Action>(label, desc, confirmText, confirmed, disabledReason, iconOverride);

        /// <summary>The same command as a subclass of <see cref="Command_Action"/>, so that its owner can recognise it among the gizmos.</summary>
        public static T Command<T>(string label, string desc, string confirmText, Action confirmed, string disabledReason, Texture2D iconOverride = null) where T : Command_Action, new()
        {
            Texture2D used = iconOverride;
            if (used == null)
            {
                icon ??= ContentFinder<Texture2D>.Get("UI/Commands/FulfillTradeRequest");
                used = icon;
            }
            var command = new T
            {
                defaultLabel = label,
                defaultDesc = desc,
                icon = used,
                groupable = false,
                action = () => Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(confirmText, confirmed)),
            };
            if (disabledReason != null) command.Disable(disabledReason);
            return command;
        }
    }
}
