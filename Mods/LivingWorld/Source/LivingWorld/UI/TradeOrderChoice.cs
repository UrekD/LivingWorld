using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    internal static class TradeOrderChoice
    {
        private static readonly ConditionalWeakTable<Window, Session> Sessions = new();

        private sealed class Session(LivingWorldComponent world, Pawn merchant, Pawn negotiator)
        {
            private readonly Game game = Current.Game;
            private readonly TradeDeal deal = TradeSession.deal;
            private readonly int removalRevision = LivingWorldMod.RemovalRevision;
            internal readonly Pawn Merchant = merchant;
            internal readonly Pawn Negotiator = negotiator;
            internal readonly Map Map = merchant.Map;
            internal bool Opened;

            internal bool IsCurrent => ReadyWorld == world && Current.Game == game
                && LivingWorldMod.RemovalRevision == removalRevision && TradeSession.deal == deal
                && TradeSession.trader == Merchant && TradeSession.playerNegotiator == Negotiator && !TradeSession.giftMode;
        }

        private readonly record struct Anchor(Figure Figure, int FigureId, Lord Lord, IncidentContext Dispatch, int PartyId, int TownId);

        private static LivingWorldComponent ReadyWorld =>
            TraceContext.Live is { historyDone: true } world && LivingWorldStartup.SimulationReady
            && !LivingWorldMod.PreparingForRemoval && LivingWorldMod.Settings != null && PurchaseOrders.Active ? world : null;

        private static Anchor? Resolve(Window dialog, Session session)
        {
            if (!session.Opened || !session.IsCurrent || Find.WindowStack?.IsOpen(dialog) != true) return null;
            Pawn pawn = session.Merchant, negotiator = session.Negotiator;
            Map map = session.Map;
            if (map is not { IsPlayerHome: true } || !Find.Maps.Contains(map)
                || !negotiator.Spawned || negotiator.Dead || negotiator.Map != map || negotiator.Faction != Faction.OfPlayer
                || Figures.Of(pawn) is not { } figure || !PurchaseOrders.MayTalk(figure, map)
                || pawn.mindState is not { traderDismissed: false }
                || pawn.TraderKind is not { tradeCurrency: TradeCurrency.Silver } || !pawn.CanTradeNow) return null;

            Lord lord = pawn.GetLord();
            if (lord == null || lord.faction != pawn.Faction || lord.lordManager != map.lordManager
                || !map.lordManager.lords.Contains(lord) || !lord.ownedPawns.Contains(pawn)) return null;
            // Vanilla arrivals can have matching figure and town IDs inferred by Bridge. Only a dispatch records a party ID.
            if (Bridge.ContextOf(lord) is not { kind: ContextKind.Trade, partyId: >= 0, originId: >= 0 } dispatch
                || dispatch.factionId != figure.factionId || dispatch.originId != figure.homeId) return null;
            return new Anchor(figure, figure.id, lord, dispatch, dispatch.partyId, dispatch.originId);
        }

        private static bool StillCurrent(Window dialog, Session session, Anchor anchor)
        {
            try { return Resolve(dialog, session) == anchor; }
            catch (Exception e) { LWLog.ErrorOnce("trade order action: " + e, 0x4c57a241); return false; }
        }

        [HarmonyPatch(typeof(Dialog_Trade), MethodType.Constructor, typeof(Pawn), typeof(ITrader), typeof(bool))]
        private static class BindTrade
        {
            private static void Postfix(Dialog_Trade __instance, Pawn playerNegotiator, ITrader trader, bool giftsOnly, bool __runOriginal)
            {
                try
                {
                    if (__runOriginal && __instance.GetType() == typeof(Dialog_Trade) && !giftsOnly
                        && ReadyWorld is { } world && trader is Pawn merchant && playerNegotiator != null
                        && TradeSession.trader == merchant && TradeSession.playerNegotiator == playerNegotiator && TradeSession.deal != null)
                        Sessions.Add(__instance, new Session(world, merchant, playerNegotiator));
                }
                catch (Exception e) { LWLog.ErrorOnce("trade order session: " + e, 0x4c57a242); }
            }
        }

        internal static void BindReplacement(Window replacement)
        {
            try
            {
                if (Find.WindowStack?.WindowOfType<Dialog_Trade>() is { } original
                    && Sessions.TryGetValue(original, out Session session) && session.Opened && session.IsCurrent)
                    Sessions.Add(replacement, new Session(ReadyWorld, session.Merchant, session.Negotiator));
            }
            catch (Exception e) { LWLog.ErrorOnce("trade order replacement: " + e, 0x4c57a245); }
        }

        [HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.PreOpen))]
        private static class OpenTrade
        {
            private static void Postfix(Dialog_Trade __instance, bool __runOriginal) => Open(__instance, __runOriginal);
        }

        internal static void Open(Window __instance, bool __runOriginal)
        {
            try
            {
                if (!Sessions.TryGetValue(__instance, out Session session)) return;
                if (!__runOriginal || session.Opened || !session.IsCurrent) Sessions.Remove(__instance);
                else session.Opened = true;
            }
            catch (Exception e) { LWLog.ErrorOnce("trade order open: " + e, 0x4c57a243); }
        }

        [HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents))]
        private static class DrawChoice
        {
            private static void Postfix(Dialog_Trade __instance, Rect inRect, bool ___giftsOnly, bool __runOriginal)
            {
                if (__runOriginal && !___giftsOnly) Draw(__instance, ref inRect, replacement: false);
            }
        }

        internal static void Draw(Window dialog, ref Rect inRect, bool replacement)
        {
            try
            {
                if (!Sessions.TryGetValue(dialog, out Session session) || Resolve(dialog, session) is not Anchor anchor) return;

                Rect rect;
                if (replacement)
                {
                    // DTI sizes both tables, the summary and the footer from this rectangle. Reserve a row
                    // below them only for this visit, even when the player resizes the window or its summary.
                    if (inRect.width < 52f || inRect.height < 116f) return;
                    rect = new Rect(inRect.xMin, inRect.yMax - 30f, Mathf.Min(210f, inRect.width), 30f);
                    inRect.yMax = rect.yMin - 4f;
                }
                else
                {
                    // Reset starts 250 px left of center. Search is positioned relative to the outer window.
                    float width = Mathf.Min(210f, inRect.width / 2f - 250f - 8f);
                    float windowBottom = inRect.yMax + (dialog.windowRect.height - inRect.height) / 2f;
                    float searchBottom = windowBottom - Window.FooterRowHeight + dialog.commonSearchWidgetOffset.y + Window.QuickSearchSize.y;
                    float top = Mathf.Max(inRect.yMax - 29f, searchBottom + 2f);
                    float height = inRect.yMax - 5f - top;
                    if (width < 52f || height < 16f || inRect.height < 80f) return;
                    rect = new Rect(inRect.xMin, top, width, height);
                }
                string reason = PurchaseOrders.WhyNotOrder(anchor.Figure, session.Map);
                if (!Button(rect, reason) || reason != null || !StillCurrent(dialog, session, anchor)
                    || PurchaseOrders.WhyNotOrder(anchor.Figure, session.Map) != null) return;
                var options = PurchaseOrders.MenuOptions(anchor.Figure, session.Map, () => StillCurrent(dialog, session, anchor));
                if (options.Count > 0)
                    Find.WindowStack.Add(new FloatMenu(options) { absorbInputAroundWindow = true, vanishIfMouseDistant = false });
            }
            catch (Exception e) { LWLog.ErrorOnce("trade order button: " + e, 0x4c57a244); }
        }

        private static bool Button(Rect rect, string reason)
        {
            string label = "LW_ActOrders_Button".Translate();
            string tip = reason ?? "LW_ActOrders_Hint".Translate().Resolve();
            GameFont font = Text.Font;
            TextAnchor alignment = Text.Anchor;
            Color color = GUI.color;
            try
            {
                Text.Font = GameFont.Small;
                string displayed = label.Truncate(rect.width - 12f);
                TooltipHandler.TipRegion(rect, displayed == label ? tip : label + "\n" + tip);
                if (reason != null) GUI.color = color * new Color(0.65f, 0.65f, 0.65f);
                return Widgets.ButtonText(rect, displayed, doMouseoverSound: reason == null, active: reason == null);
            }
            finally { Text.Font = font; Text.Anchor = alignment; GUI.color = color; }
        }
    }
}
