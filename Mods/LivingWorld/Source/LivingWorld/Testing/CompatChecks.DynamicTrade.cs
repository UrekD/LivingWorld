using System;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class CompatChecks
{
    private sealed class TradeWindow : Window
    {
        internal Rect Contents;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public TradeWindow(bool gifts) { absorbInputAroundWindow = gifts; }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override void PreOpen() => base.PreOpen();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override void DoWindowContents(Rect area) => Contents = area;
    }

    private sealed class ChangedTradeWindow : Window
    {
        public override void DoWindowContents(Rect area) { }
    }

    private static int drawn;
    private static Rect button;

    // Press the button without IMGUI. The live merchant, session checks and order menu still run.
    private static bool PressOrderButton(Rect __0, ref bool __result)
    {
        drawn++;
        button = __0;
        __result = true;
        return false;
    }

    private static string DynamicTradeCase()
    {
        const string c = "dti1";
        var harmony = new Harmony("urekd.livingworld.test.dynamictrade");
        var stack = Find.WindowStack;
        try
        {
            bool real = DwActive(DynamicTradeCompat.PackageId);
            WChk(c, real == DynamicTradeCompat.Active, "adapter and active mods disagree");
            WChk(c, !DynamicTradeCompat.TryPatch(harmony, null) && !DynamicTradeCompat.TryPatch(harmony, typeof(ChangedTradeWindow)), "accepted a changed window");
            WChk(c, DynamicTradeCompat.TryPatch(harmony, typeof(TradeWindow)), "did not recognize the replacement window");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TradeOrderChoice), "Button"), prefix: new HarmonyMethod(typeof(CompatChecks), nameof(PressOrderButton)));
            UiTour.WithTradeVisit((cart, arrival) =>
            {
                var area = new Rect(0, 0, 900, 600);
                Window replacement;
                if (real)
                    replacement = stack.Windows.Single(w => w.GetType().FullName == DynamicTradeCompat.WindowName);
                else
                {
                    drawn = 0;
                    cart.windowRect = new Rect(0, 0, 936, 636);
                    TradeOrderChoice.Draw(cart, ref area, replacement: false);
                    WChk(c, drawn == 1 && stack.FloatMenu != null, "vanilla trade did not offer exactly one working button");
                    stack.FloatMenu?.Close(false);
                    replacement = new TradeWindow(false);
                    stack.TryRemove(cart, doCloseSound: false);
                    stack.Add(replacement);
                }
                try
                {
                    drawn = 0;
                    replacement.DoWindowContents(area);
                    WChk(c, drawn == 1 && stack.FloatMenu != null, $"replacement drew {drawn} order buttons, menu open={stack.FloatMenu != null}");
                    if (replacement is TradeWindow window)
                        WChk(c, button.height > 0 && !window.Contents.Overlaps(button) && area.Contains(button.center), "button missing or over trade controls");
                    stack.FloatMenu?.Close(false);
                    drawn = 0;
                    TradeSession.giftMode = true;
                    replacement.DoWindowContents(area);
                    TradeSession.giftMode = false;
                    arrival.partyId = -1;
                    replacement.DoWindowContents(area);
                    arrival.partyId = 123;
                    var deal = TradeSession.deal;
                    TradeSession.deal = null;
                    try { replacement.DoWindowContents(area); }
                    finally { TradeSession.deal = deal; }
                    WChk(c, drawn == 0 && (replacement is not TradeWindow stale || stale.Contents == area), "offered orders for gifts, an ordinary visit or a stale deal");
                }
                finally
                {
                    stack.FloatMenu?.Close(false);
                    stack.TryRemove(replacement, doCloseSound: false);
                }
            });
        }
        finally { harmony.UnpatchAll(harmony.Id); }
        return null;
    }
}

public static partial class UiTour
{
    internal static void WithTradeVisit(Action<Dialog_Trade, IncidentContext> check)
    {
        Map map = Find.AnyPlayerHomeMap;
        Pawn negotiator = map.mapPawns.FreeColonistsSpawned.First(p => !p.Downed && !StatDefOf.TradePriceImprovement.Worker.IsDisabledFor(p));
        Event previous = Event.current;
        var globals = (TradeSession.trader, TradeSession.playerNegotiator, TradeSession.deal, TradeSession.giftMode);
        var comp = LivingWorldComponent.Instance;
        var visit = MakeVisit(map, MakeSurplus) ?? throw new InvalidOperationException("no town for the trade visit");
        Lord lord = null;
        IncidentContext arrival = null;
        Dialog_Trade cart = null;
        try
        {
            PutOnMap(visit);
            Pawn pawn = visit.figure.pawn;
            pawn.trader = new Pawn_TraderTracker(pawn) { traderKind = visit.Town.TraderKind };
            pawn.mindState.wantsToTradeWithColony = true;
            var good = new[] { ThingDefOf.ComponentIndustrial, ThingDefOf.Cloth, ThingDefOf.MedicineHerbal }.First(pawn.TraderKind.WillTrade);
            pawn.inventory.innerContainer.TryAdd(ThingMaker.MakeThing(good));
            lord = LordMaker.MakeNewLord(pawn.Faction, new LordJob_DefendPoint(pawn.Position), map, new[] { pawn });
            comp.contexts.Add(arrival = new IncidentContext { kind = ContextKind.Trade, factionId = pawn.Faction.loadID,
                originId = visit.Town.ID, lordId = lord.loadID, partyId = 123, createdTicks = Find.TickManager.TicksGame });
            // DTI reads Control in PostOpen and skips its own graphics on a layout event.
            Event.current = new Event { type = EventType.Layout };
            Find.WindowStack.Add(cart = new Dialog_Trade(negotiator, pawn));
            check(cart, arrival);
        }
        finally
        {
            Event.current = previous;
            if (cart?.IsOpen == true) cart.Close(false);
            (TradeSession.trader, TradeSession.playerNegotiator, TradeSession.deal, TradeSession.giftMode) = globals;
            if (arrival != null) comp.contexts.Remove(arrival);
            if (lord != null) map.lordManager.RemoveLord(lord);
            visit.End();
        }
    }
}
