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
            if (at - 1 < endTraceStep) endTraceStep += 2;
            if (at - 1 < firstTraceStep) firstTraceStep += 2;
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
        HoldTraceFixture(() => SellNowCleanUp(goods), SellNowMerchantStep);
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

    /// <summary>The same merchant with an open order for those goods, selected: their "Sell the order" command is on the command bar;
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
