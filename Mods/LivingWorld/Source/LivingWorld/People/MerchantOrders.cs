using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The one command of a merchant standing on the colony map. Its menu sells the goods of the open order, offers goods and orders goods;
    /// a line that cannot be chosen now says why.
    /// </summary>
    internal static class MerchantOrders
    {
        /// <summary>Marked, so that a replayed postfix finds it among the gizmos it wraps.</summary>
        internal sealed class OrdersCommand : Command_Action
        {
        }

        /// <summary>The command, its label naming the goods when the open order can be filled now; null when no line of the menu applies to this pawn.</summary>
        internal static OrdersCommand Command(Pawn p)
        {
            if (Figures.Of(p) is not Figure f) return null;
            Command_Action sale = Commissions.SellCommandSafe(p);
            var parts = new List<Command_Action>(3);
            if (sale != null) parts.Add(sale);
            if (GoodsOffers.CommandSafe(p) is Command_Action offer) parts.Add(offer);
            parts.AddRange(PurchaseOrders.GizmosSafe(p).OfType<Command_Action>());
            if (parts.Count == 0) return null;
            bool ready = sale is { Disabled: false };
            NamedArgument name = f.name.Named("NAME");
            return new OrdersCommand
            {
                defaultLabel = (ready
                    ? "LW_Orders_GizmoReady".Translate(name, f.commissionCount.Named("COUNT"), Commissions.Goods(f.commissionDef, f.commissionCount))
                    : "LW_Orders_Gizmo".Translate(name)).Resolve(),
                defaultDesc = ready ? sale.defaultDesc : "LW_Orders_GizmoDesc".Translate(name, (f.homeName ?? "?").Named("HOME")).Resolve(),
                icon = ready ? LWIcons.SellNow : LWIcons.OrderGoods,
                groupable = false,
                action = () => Find.WindowStack.Add(new FloatMenu(parts.ConvertAll(Line))),
            };
        }

        private static FloatMenuOption Line(Command_Action part)
        {
            string label = part.Disabled ? "LW_Orders_NotNow".Translate(part.defaultLabel.Named("ACTION"), part.disabledReason.Named("REASON")).Resolve() : part.defaultLabel;
            return new FloatMenuOption(label, part.Disabled ? null : part.action, part.icon as Texture2D, Color.white) { tooltip = new TipSignal(part.defaultDesc) };
        }

        internal static OrdersCommand CommandSafe(Pawn p)
        {
            try
            {
                return Command(p);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("merchant orders: " + e, 0x4c57b006);
                return null;
            }
        }
    }

    /// <summary>A merchant standing on the colony map gets the orders command (never throws: injected arguments may be null).</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    public static class Patch_Pawn_GetGizmos_Orders
    {
        public static void Postfix(Pawn __instance, ref IEnumerable<Gizmo> __result)
        {
            try
            {
                // Cheap first: most pawns are no merchant the world knows and are left as they are.
                if (__result == null || __instance?.Faction is not Faction { def: not null } faction || faction.IsPlayer || Figures.Of(__instance) is not { role: FigureRole.Merchant }) return;
                if (__result is OrderGizmos existing && existing.Pawn == __instance) return;
                __result = new OrderGizmos(__result, __instance);
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("merchant orders gizmos: " + e, 0x4c57b004);
            }
        }

        private sealed class OrderGizmos : IEnumerable<Gizmo>
        {
            private readonly IEnumerable<Gizmo> original;
            internal readonly Pawn Pawn;

            internal OrderGizmos(IEnumerable<Gizmo> original, Pawn pawn)
            {
                this.original = original;
                Pawn = pawn;
            }

            public IEnumerator<Gizmo> GetEnumerator()
            {
                // The command may be there already: another patch's wrapper around an earlier wrapping of this one, replayed.
                bool has = false;
                foreach (Gizmo gizmo in original)
                {
                    has |= gizmo is MerchantOrders.OrdersCommand;
                    yield return gizmo;
                }
                if (!has && MerchantOrders.CommandSafe(Pawn) is Gizmo command) yield return command;
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
