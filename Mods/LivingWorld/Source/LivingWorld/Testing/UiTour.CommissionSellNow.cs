using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private const string SellNowLetterStep = "commission-sell-now-letter";
    private const string SellNowMerchantStep = "commission-sell-now-merchant";
    private const string GoodsOfferStep = "goods-offer";
    private static TourVisit sellNowVisit;
    private static ChoiceLetter_Commission sellNowLetter;

    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class CommissionSellNowTour
    {
        private static bool Prepare() =>
            (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        private static void Postfix()
        {
            int at = steps.FindIndex(s => s.name == "commission-handover");
            if (at < 0) return;
            steps.Insert(++at, (SellNowLetterStep, SellNowLetter));
            steps.Insert(++at, (SellNowMerchantStep, SellNowMerchant));
            steps.Insert(++at, (GoodsOfferStep, GoodsOffer));
            if (at - 2 < endTraceStep) endTraceStep += 3;
            if (at - 2 < firstTraceStep) firstTraceStep += 3;
        }
    }

    /// <summary>The offer letter of a merchant who stands on the colony map with the goods on it: its first choice is the enabled "Sell
    /// them now"; nothing is answered.</summary>
    private static void SellNowLetter()
    {
        CloseDialogs();
        CleanUpVisit(ref purchase);
        CleanUpVisit(ref commission);
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        CameraJumper.TryHideWorld();
        Map home = Neighbourhood.Home;
        TourVisit visit = home == null ? null : MakeVisit(home, _ => true);
        if (visit == null)
        {
            Log.Warning("[LivingWorld:ui] " + SellNowLetterStep + " SKIP: no colony or no town with a merchant to make");
            return;
        }
        sellNowVisit = visit;
        var goods = new SellNowGoods();
        HoldTraceFixture(() => SellNowCleanUp(goods), GoodsOfferStep);
        visit.fs.treasury = 100000f;
        PutOnMap(visit);
        Pawn pawn = visit.figure.pawn;
        Commissions.TestAlways = true;
        try { Commissions.Notify_MerchantOnMap(visit.figure, visit.Town, home); }
        finally { Commissions.TestAlways = false; }
        sellNowLetter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Commission>()
            .LastOrDefault(l => l.figureId == visit.figure.id && !l.delivery);
        if (sellNowLetter == null)
        {
            Log.Warning($"[LivingWorld:ui] {SellNowLetterStep} SKIP: {visit.figure.name} of {visit.Town.LabelCap} made no offer");
            return;
        }
        // The goods the letter asks for, on the map (forbidden, as the colony would set them aside).
        // Placing can merge into a colony stack (and forbid it), so the stacks already there are recorded to be put back.
        foreach (Thing t in home.listerThings.ThingsOfDef(sellNowLetter.thing)) goods.Before[t] = (t.stackCount, t.IsForbidden(Faction.OfPlayer));
        BridgeChecks.Stock(home, sellNowLetter.thing, sellNowLetter.count);
        goods.Placed.AddRange(home.listerThings.ThingsOfDef(sellNowLetter.thing).Where(t => !goods.Before.ContainsKey(t)));
        DiaOption first = sellNowLetter.Choices.FirstOrDefault();
        string label = "LW_Commission_SellNow".Translate(sellNowLetter.price).Resolve();
        if (first == null || first.disabled || !string.Equals(NoticesChecks.DigestChoiceLabel(first), label, StringComparison.OrdinalIgnoreCase))
            Log.Error($"[LivingWorld] ui tour: the first choice of {visit.figure.name}'s offer is {(first == null ? "missing" : first.disabled ? "disabled: " + first.disabledReason : "not '" + label + "'")}");
        Log.Message($"[LivingWorld:ui] commission sell now letter: {visit.figure.name} of {visit.Town.LabelCap} on the map, {sellNowLetter.count} {sellNowLetter.thing.label} for {sellNowLetter.price}, first choice '{label}'");
        if (!HasOrderTerms(sellNowLetter.Text.Resolve())) Log.Error("[LivingWorld:ui] the commission offer is missing the five terms lines");
        sellNowLetter.OpenLetter();
    }

    /// <summary>Presses the merchant's one orders command, as the player does: its menu stays open for the picture. The menu line of the part
    /// <paramref name="part"/>, or null, logged as an error, when the command or the line is missing or cannot be chosen.</summary>
    private static FloatMenuOption OpenOrdersMenu(Figure f, Command_Action part, string what)
    {
        var command = f.pawn.GetGizmos().OfType<MerchantOrders.OrdersCommand>().FirstOrDefault();
        command?.action();
        FloatMenu menu = command == null ? null : Find.WindowStack.FloatMenu;
        FloatMenuOption line = null;
        if (menu != null)
        {
            menu.vanishIfMouseDistant = false;
            var lines = (List<FloatMenuOption>)FloatMenuOptionsField.GetValue(menu);
            line = part == null ? null : lines.FirstOrDefault(o => !o.Disabled && o.Label == part.defaultLabel);
            Log.Message($"[LivingWorld:ui] {what}: {f.name} selected, command '{command.defaultLabel}', menu: {string.Join(" | ", lines.Select(o => (o.Disabled ? "(off) " : "") + o.Label.Replace('\n', ' ')))}");
        }
        if (line == null)
            Log.Error($"[LivingWorld] ui tour: {what}: the orders command of {f.name} is {(command == null ? "missing" : "there")}, its line is {(part == null ? "missing" : part.Disabled ? "disabled: " + part.disabledReason : "not in the menu")}");
        return line;
    }

    /// <summary>The same merchant with an open order for those goods, selected: the orders command says the sale is ready and its menu is open, the sale on
    /// top; nothing is chosen.</summary>
    private static void SellNowMerchant()
    {
        CloseDialogs();
        if (sellNowVisit?.figure == null || sellNowLetter == null)
        {
            Log.Warning("[LivingWorld:ui] " + SellNowMerchantStep + " SKIP: the letter step set up no merchant");
            return;
        }
        Figure f = sellNowVisit.figure;
        ChoiceLetter_Commission offer = sellNowLetter;
        RemoveSellNowLetter();
        f.commissionDef = offer.thing;
        f.commissionCount = offer.count;
        f.commissionPrice = offer.price;
        f.commissionDue = Find.TickManager.TicksGame + GenDate.TicksPerDay * Commissions.DueDays;
        f.commissionId = LivingWorldComponent.Instance.NextId();
        CameraJumper.TryHideWorld();
        CameraJumper.TryJumpAndSelect(f.pawn);
        OpenOrdersMenu(f, Commissions.SellCommand(f.pawn), "commission sell now merchant");
    }

    /// <summary>The same merchant with no order open: "Offer goods" is chosen in the orders menu and the confirmation of the first good they would
    /// buy is open, with the terms; nothing is agreed.</summary>
    private static void GoodsOffer()
    {
        CloseDialogs();
        Figure f = sellNowVisit?.figure;
        if (f?.pawn?.Map == null)
        {
            Log.Warning("[LivingWorld:ui] " + GoodsOfferStep + " SKIP: the letter step set up no merchant");
            return;
        }
        // The order of the step before was made up: no silver was set aside for it, so there is none to give back.
        f.ClearCommission();
        CameraJumper.TryHideWorld();
        CameraJumper.TryJumpAndSelect(f.pawn);
        if (OpenOrdersMenu(f, GoodsOffers.Command(f.pawn), "goods offer") is not { } offer) return;
        CloseDialogs();
        offer.action();
        FloatMenu goods = Find.WindowStack.FloatMenu;
        List<FloatMenuOption> options = goods == null ? new List<FloatMenuOption>() : (List<FloatMenuOption>)FloatMenuOptionsField.GetValue(goods);
        CloseDialogs();
        FloatMenuOption option = options.FirstOrDefault(o => o.action != null);
        if (option == null)
        {
            Log.Error($"[LivingWorld] ui tour: {f.name} of {f.homeName} would buy none of {options.Count} goods: {string.Join("; ", options.Select(o => o.Label))}");
            return;
        }
        option.action();
        Dialog_MessageBox confirmation = Find.WindowStack.WindowOfType<Dialog_MessageBox>();
        if (!HasOrderTerms(confirmation?.text.Resolve())) Log.Error("[LivingWorld:ui] the goods-offer confirmation is missing the five terms lines");
        Log.Message($"[LivingWorld:ui] goods offer: {options.Count(o => o.action != null)} of {options.Count} goods, confirmation of '{option.Label}'");
    }

    private static void RemoveSellNowLetter()
    {
        if (sellNowLetter == null) return;
        if (Find.LetterStack.LettersListForReading.Contains(sellNowLetter)) Find.LetterStack.RemoveLetter(sellNowLetter);
        Find.Archive.Remove(sellNowLetter);
        sellNowLetter = null;
    }

    private sealed class SellNowGoods
    {
        public readonly Dictionary<Thing, (int count, bool forbidden)> Before = new();
        public readonly List<Thing> Placed = new();
    }

    private static void SellNowCleanUp(SellNowGoods goods)
    {
        CloseDialogs();
        try { RemoveSellNowLetter(); }
        finally
        {
            foreach (Thing t in goods.Placed.Where(t => !t.Destroyed)) t.Destroy();
            foreach (var (t, was) in goods.Before.Where(e => !e.Key.Destroyed))
            {
                if (t.stackCount != was.count) t.stackCount = was.count;
                if (t.Spawned && t.IsForbidden(Faction.OfPlayer) != was.forbidden) t.SetForbidden(was.forbidden, warnOnFail: false);
            }
            CleanUpVisit(ref sellNowVisit);
        }
    }
}
