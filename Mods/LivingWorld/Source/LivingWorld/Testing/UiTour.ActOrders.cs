using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using UnityEngine.InputSystem;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private sealed record OrderPaint(Dialog_Trade Cart, bool? Enabled, bool OpenMenu = false, Action After = null);
    private sealed class ForeignTrade(Pawn negotiator, Pawn merchant) : Dialog_Trade(negotiator, merchant);
    private static OrderPaint orderPaint;
    private static bool? paintedOrder;
    private static Vector2 orderAt, acceptAt;
    private static (Vector2 Position, bool Press)? orderClick;
    private static IEnumerator<OrderPaint> orderScenes;

    [HarmonyPatch]
    private static class ActOrdersTour
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan)
            && !plan.NullOrEmpty() ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        [HarmonyPostfix, HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static void Register(bool __runOriginal)
        {
            if (__runOriginal && steps is { Count: > 0 } && steps.Exists(s => s.name == "map") && firstTraceStep >= 0
                && firstTraceStep < endTraceStep && endTraceStep <= steps.Count)
                steps.Insert(endTraceStep++, ("act-orders", ShowActOrders));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonText),
            typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?))]
        private static void ObserveButton(Rect rect, string label, bool active)
        {
            if (orderPaint == null || orderPaint.Cart != Find.WindowStack.currentlyDrawnWindow || Event.current.type != EventType.Repaint) return;
            if (label == "AcceptButton".Translate().Resolve()) acceptAt = GUIUtility.GUIToScreenPoint(rect.center);
            if (label == "LW_ActOrders_Button".Translate().Resolve())
            {
                paintedOrder = active;
                orderAt = GUIUtility.GUIToScreenPoint(rect.center);
            }
        }

        // Feed each transition to the host's regular input pass on a separate frame.
        [HarmonyPrefix, HarmonyPatch("RimWorldWaylith.Imgui.ImguiDispatch", "DispatchInput", MethodType.Normal)]
        private static void SendClick()
        {
            if (orderClick is not { } click) return;
            InputSystem.QueueMouseButton(0, click.Press, click.Position);
            orderClick = click.Press ? (click.Position, false) : null;
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents))]
        private static void ObserveCart(Dialog_Trade __instance)
        {
            if (orderPaint?.Cart != __instance || Event.current.type != EventType.Repaint) return;
            OrderPaint seen = orderPaint;
            orderPaint = null;
            try
            {
                if (paintedOrder != seen.Enabled)
                    throw new InvalidOperationException($"Cart button expected {seen.Enabled?.ToString() ?? "absent"}, saw {paintedOrder?.ToString() ?? "absent"}");
                // This step spans several windows and input frames. Measure the wait from the last verified repaint.
                nextAt = Time.realtimeSinceStartup + RepaintTimeout;
                seen.After?.Invoke();
                if (seen.OpenMenu) ClickAt(orderAt);
                else nextFrame = AdvanceOrderScene;
            }
            catch (Exception e) { nextFrame = () => throw e; }
            finally { paintedOrder = null; }
        }
    }

    private static void ClickAt(Vector2 screenPoint)
    {
        orderClick = (new Vector2(screenPoint.x, Screen.height - screenPoint.y), true);
        nextFrame = AdvanceOrderScene;
    }

    private static void AdvanceOrderScene()
    {
        if (orderClick.HasValue) nextFrame = AdvanceOrderScene;
        else orderPaint = orderScenes.MoveNext() ? orderScenes.Current : null;
    }
    private static void ShowActOrders() { orderScenes = OrderScenes(); AdvanceOrderScene(); }

    private static IEnumerator<OrderPaint> OrderScenes()
    {
        CloseDialogs();
        CameraJumper.TryHideWorld();
        var comp = TraceContext.Live;
        Map map = Neighbourhood.Home;
        Pawn negotiator = map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed
            && !StatDefOf.TradePriceImprovement.Worker.IsDisabledFor(p));
        if (comp == null || !PurchaseOrders.Active || negotiator == null) throw new InvalidOperationException("SKIP cart orders: no live order session or negotiator");
        var speed = Find.TickManager.CurTimeSpeed;
        var globals = (TradeSession.trader, TradeSession.playerNegotiator, TradeSession.deal, TradeSession.giftMode);
        var stack = Find.WindowStack;
        TourVisit visit = null;
        Lord lord = null;
        IncidentContext arrival = null;
        Dialog_Trade cart = null, foreign = null;
        Vector3 mouseBefore = Input.mousePosition;
        var orders = comp.purchaseOrders.ToArray();
        HoldTraceFixture(() =>
        {
            orderScenes?.Dispose(); orderScenes = null; orderPaint = null;
            CloseDialogs();
            if (cart?.IsOpen == true) cart.Close();
            if (foreign?.IsOpen == true) foreign.Close();
            if (orderClick is { Press: false } click) InputSystem.QueueMouseButton(0, false, click.Position);
            orderClick = null;
            InputSystem.QueueMouseMove(mouseBefore);
            (TradeSession.trader, TradeSession.playerNegotiator, TradeSession.deal, TradeSession.giftMode) = globals;
            comp.purchaseOrders.RemoveAll(o => !orders.Contains(o));
            if (arrival != null) comp.contexts.Remove(arrival);
            if (lord != null) map.lordManager.RemoveLord(lord);
            visit?.End();
            Find.TickManager.CurTimeSpeed = speed;
        });
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        visit = MakeVisit(map, MakeSurplus) ?? throw new InvalidOperationException("SKIP cart orders: no town with a merchant and a surplus");
        PutOnMap(visit);
        Pawn pawn = visit.figure.pawn;
        pawn.trader = new Pawn_TraderTracker(pawn) { traderKind = visit.Town.TraderKind };
        pawn.mindState.wantsToTradeWithColony = true;
        var goodDef = new[] { ThingDefOf.ComponentIndustrial, ThingDefOf.Cloth, ThingDefOf.MedicineHerbal }.First(pawn.TraderKind.WillTrade);
        pawn.inventory.innerContainer.TryAdd(ThingMaker.MakeThing(goodDef));
        lord = LordMaker.MakeNewLord(pawn.Faction, new LordJob_DefendPoint(pawn.Position), map, new[] { pawn });
        comp.contexts.Add(arrival = new IncidentContext { kind = ContextKind.Trade, factionId = pawn.Faction.loadID,
            originId = visit.Town.ID, lordId = lord.loadID, partyId = 123, createdTicks = Find.TickManager.TicksGame });

        stack.Add(foreign = new ForeignTrade(negotiator, pawn));
        yield return new OrderPaint(foreign, null);
        var deferred = new Dialog_Trade(negotiator, pawn);
        var current = new Dialog_Trade(negotiator, pawn);
        stack.Add(cart = deferred);
        yield return new OrderPaint(cart, null);
        cart.Close();
        stack.Add(cart = current);
        arrival.partyId = -1;
        yield return new OrderPaint(cart, null);
        arrival.partyId = 123;
        var blocked = new PurchaseOrder { figureId = visit.figure.id, thing = goodDef, count = 1 };
        comp.purchaseOrders.Add(blocked);
        yield return new OrderPaint(cart, false);
        comp.purchaseOrders.Remove(blocked);
        foreign.Close();
        pawn.mindState.traderDismissed = true;
        yield return new OrderPaint(cart, null);
        pawn.mindState.traderDismissed = false;

        var draft = TradeSession.deal.AllTradeables.Single(row => row.ThingDef == goodDef && row.thingsTrader.Count > 0);
        draft.AdjustTo(1);
        int silver = Demands.ColonySilver(map), highWater = comp.IdHighWater;
        var stock = (float[])visit.life.stock.Clone();
        void Unchanged()
        {
            if (draft.CountToTransfer != 1 || !stock.SequenceEqual(visit.life.stock) || !orders.SequenceEqual(comp.purchaseOrders)
                || highWater != comp.IdHighWater || silver != Demands.ColonySilver(map))
                throw new InvalidOperationException("Browsing changed the draft, stock, orders, IDs or silver");
        }
        yield return new OrderPaint(cart, true, OpenMenu: true);
        var menu = stack.FloatMenu ?? throw new InvalidOperationException("Order click did not open a menu");
        string label = PurchaseOrders.MenuOptions(visit.figure, map).First(o => !o.Disabled).Label;
        var options = AccessTools.Field(typeof(FloatMenu), "options");
        var quote = ((List<FloatMenuOption>)options.GetValue(menu)).Single(o => !o.Disabled && o.Label == label);
        if (menu.windowRect.Contains(acceptAt / Prefs.UIScale)) throw new InvalidOperationException("Accept overlaps the order menu");
        ClickAt(acceptAt);
        yield return null;
        if (menu.IsOpen || !cart.IsOpen || stack.WindowOfType<Dialog_MessageBox>() != null)
            throw new InvalidOperationException("Outside click failed to dismiss the menu safely");
        Unchanged();
        Log.Message("[LivingWorld:ui] order menu closed over Accept with the trade draft intact");

        quote.action();
        var confirmation = stack.WindowOfType<Dialog_MessageBox>() ?? throw new InvalidOperationException("Quoted bundle did not open the shipped confirmation");
        Action confirm = confirmation.buttonAAction;
        confirmation.Close();
        pawn.mindState.traderDismissed = true;
        quote.action(); confirm();
        if (stack.WindowOfType<Dialog_MessageBox>() != null) throw new InvalidOperationException("Dismissed merchant opened a confirmation");
        Unchanged();
        pawn.mindState.traderDismissed = false;
        var deal = TradeSession.deal;
        TradeSession.SetupWith(pawn, negotiator, false);
        quote.action(); confirm();
        if (stack.WindowOfType<Dialog_MessageBox>() != null) throw new InvalidOperationException("Stale quote opened a confirmation");
        Unchanged();
        TradeSession.deal = deal;
        using ((IDisposable)Activator.CreateInstance(AccessTools.Inner(typeof(LivingWorldMod), "RemovalScope"), nonPublic: true)) confirm();
        confirm();
        Unchanged();
        cart.Close();
        stack.Add(cart = new Dialog_Trade(negotiator, pawn));
        yield return new OrderPaint(cart, true, OpenMenu: true);
        menu = stack.FloatMenu ?? throw new InvalidOperationException("Order click did not open a menu for capture");
        ExpectTraceRepaint(cart, rows => rows.Contains(label));
        yield return new OrderPaint(cart, true, After: () => TraceRepaint(cart,
            ((List<FloatMenuOption>)options.GetValue(menu)).Where(o => !o.Disabled).Select(o => o.Label).ToArray()));
    }
}
