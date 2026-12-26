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
        sellNowLetter.OpenLetter();
    }

    /// <summary>The same merchant with an open order for those goods, selected: their "Sell the agreed goods" command is on the command bar;
    /// nothing is pressed.</summary>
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
        Command_Action command = Commissions.SellCommand(f.pawn);
        if (command == null || command.Disabled)
            Log.Error($"[LivingWorld] ui tour: the sell command of {f.name} is {(command == null ? "missing" : "disabled: " + command.disabledReason)}");
        else
            Log.Message($"[LivingWorld:ui] commission sell now merchant: {f.name} selected, command '{command.defaultLabel}'");
    }

    /// <summary>The same merchant with no order open: "Offer goods" is on the command bar and the confirmation of the first good they would buy is
    /// open, with the terms; nothing is agreed.</summary>
    private static void GoodsOffer()
    {
        CloseDialogs();
        Figure f = sellNowVisit?.figure;
        if (f?.pawn?.Map is not Map map)
        {
            Log.Warning("[LivingWorld:ui] " + GoodsOfferStep + " SKIP: the letter step set up no merchant");
            return;
        }
        // The order of the step before was made up: no silver was set aside for it, so there is none to give back.
        f.ClearCommission();
        CameraJumper.TryHideWorld();
        CameraJumper.TryJumpAndSelect(f.pawn);
        Command_Action command = GoodsOffers.Command(f.pawn);
        if (command == null || command.Disabled)
        {
            Log.Error($"[LivingWorld] ui tour: the offer command of {f.name} is {(command == null ? "missing" : "disabled: " + command.disabledReason)}");
            return;
        }
        List<FloatMenuOption> options = GoodsOffers.MenuOptions(f, map);
        FloatMenuOption option = options.FirstOrDefault(o => o.action != null);
        if (option == null)
        {
            Log.Error($"[LivingWorld] ui tour: {f.name} of {f.homeName} would buy none of {options.Count} goods: {string.Join("; ", options.Select(o => o.Label))}");
            return;
        }
        option.action();
        Log.Message($"[LivingWorld:ui] goods offer: {f.name} selected, command '{command.defaultLabel}', {options.Count(o => o.action != null)} of {options.Count} goods, confirmation of '{option.Label}'");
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
