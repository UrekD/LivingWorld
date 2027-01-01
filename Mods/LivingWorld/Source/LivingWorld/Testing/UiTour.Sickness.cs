using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static void AddSicknessPages()
    {
        if (ModsConfig.AnomalyActive)
        {
            Recent("outbreak-tab", p => MealPage(p, true));
            Recent("warn-town", p => MealPage(p, false));
        }
        Recent("sick-inspect", p => SickTownPage(p, false, false));
        Recent("sick-tab", p => SickTownPage(p, false, true));
        Recent("shut-inspect", p => SickTownPage(p, true, false));
        Recent("shut-tab", p => SickTownPage(p, true, true));
        Recent("crowded-inspect", p => CrowdedPage(p, false));
        Recent("crowded-tab", p => CrowdedPage(p, true));
        Recent("shut-trade", p => GateTrade(p, false));
        Recent("shut-medicine-hover", p => GateTrade(p, true));
        Recent("plague-door", DoorPage);
        Recent("shut-letter", p =>
        {
            var s = Outbreak(p, true);
            var town = s.Settlement;
            LetterPage(p, LetterMaker.MakeLetter("LW_Sick_ShutLabel".Translate(town.Label.Named("TOWN")),
                Sickness.ShutText(s), LetterDefOf.NegativeEvent, town, town.Faction));
            p.Need(town.Label, CountLabel.Days(Tuning.T.sickDays - 4));
        });
    }

    private static CompSettlementLife Outbreak(TourPage p, bool shut, CompSettlementLife s = null)
    {
        var comp = LivingWorldComponent.Instance;
        var settings = LivingWorldMod.Stored;
        var enabled = (settings.simulateEconomy, settings.silentTowns);
        p.Undo(() => (settings.simulateEconomy, settings.silentTowns) = enabled);
        settings.simulateEconomy = settings.silentTowns = true;
        s ??= comp.activeSettlements.First(t => t.Active && t.Settlement.Spawned && !t.Settlement.Faction.IsPlayer);
        var saved = (s.sickKind, s.sickSince, s.sickDead, s.sickPopulation, s.sickShare, s.sickToll, s.sickAid);
        p.Undo(() => (s.sickKind, s.sickSince, s.sickDead, s.sickPopulation, s.sickShare, s.sickToll, s.sickAid) = saved);
        if (!comp.sickTowns.Contains(s))
        {
            p.Undo(() => comp.sickTowns.Remove(s));
            comp.sickTowns.Add(s);
        }
        s.sickKind = SickKind.Plague;
        s.sickSince = SimClock.Now - (shut ? 4 : 1) * GenDate.TicksPerDay;
        s.sickDead = shut ? 9f : 2f;
        s.sickPopulation = s.population + s.sickDead;
        s.sickShare = 0.12f;
        s.sickToll = s.population * s.sickShare;
        s.sickAid = 0f;
        return s;
    }

    private static void InspectWorld(TourPage p, WorldObject obj, bool tab = false, Caravan quoteFor = null)
    {
        var selector = Find.WorldSelector;
        var selected = selector.SelectedObjects.ToList();
        var layer = selector.SelectedLayer;
        var rotation = Find.WorldCameraDriver.sphereRotation;
        var tile = selector.SelectedTile;
        var pane = Find.WorldInterface.inspectPane;
        var was = pane.OpenTabType;
        p.Undo(() =>
        {
            selector.ClearSelection();
            selector.SelectedLayer = layer;
            Find.WorldCameraDriver.sphereRotation = rotation;
            if (tile.Valid) selector.SelectedTile = tile;
            foreach (var previous in selected.Where(o => o.Spawned)) selector.Select(previous, false);
            pane.OpenTabType = was;
        });
        selector.ClearSelection();
        CameraJumper.TryShowWorld();
        if (quoteFor != null)
        {
            selector.Select(quoteFor, false);
            selector.ClearSelection();
        }
        CameraJumper.TryJumpAndSelect(obj);
        p.Watch = w => tab ? w is ImmediateWindow { ID: -235086 } : w == pane;
        nextFrame = () =>
        {
            pane.OpenTabType = tab ? typeof(WITab_SettlementLife) : null;
            if (!tab) return;
            var life = (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
            var state = (life.marketGroupOpen, life.historyGroupOpen, life.TradeTourScroll);
            p.Undo(() => (life.marketGroupOpen, life.historyGroupOpen, life.TradeTourScroll) = state);
            life.marketGroupOpen = life.historyGroupOpen = false;
            life.TradeTourScroll = Vector2.zero;
        };
    }

    private static void MealPage(TourPage p, bool shut, bool tab = true)
    {
        var settings = LivingWorldMod.Stored;
        bool enabled = settings.anomalyTowns;
        p.Undo(() => settings.anomalyTowns = enabled);
        settings.anomalyTowns = true;
        var s = Outbreak(p, shut, AgencyChecks.TradeMemoryFixture.FindTown());
        var saved = (s.grey, s.greySince, s.greyRevealed, s.foodBanUntil, s.foodBanAllowsPurchases, s.greySigns, s.greyUntil, s.greyDead, s.gateSince);
        p.Undo(() => (s.grey, s.greySince, s.greyRevealed, s.foodBanUntil, s.foodBanAllowsPurchases, s.greySigns, s.greyUntil, s.greyDead, s.gateSince) = saved);
        s.sickKind = SickKind.None;
        s.gateSince = s.sickSince;
        s.greyUntil = shut ? SimClock.Now + 6 * GenDate.TicksPerDay : 0;
        s.greyDead = 9;
        s.greySigns = null;
        s.grey = s.greyRevealed = shut ? 0 : 6;
        s.greySince = SimClock.Now - 14 * GenDate.TicksPerDay;
        s.foodBanAllowsPurchases = shut;
        s.foodBanUntil = shut ? SimClock.Now + 56 * GenDate.TicksPerDay : 0;
        if (shut)
        {
            p.Need(GreyOutbreak.BanLine(s));
            if (tab) p.Need(Sickness.TabLine(s));
            p.Verify = () => p.Require(s.CompInspectStringExtra().Contains("LW_Grey_Inspect".Translate().Resolve()), "missing outbreak notice");
        }
        else
        {
            var fixture = new AgencyChecks.TradeMemoryFixture(s);
            p.Undo(fixture.Dispose);
            if (tab)
            {
                p.Need(GreyOutbreak.TabLine(s));
                p.Verify = () => p.Require(p.Buttons.Contains(GreyOutbreak.WarnLabel(s.Settlement)), "no warning button");
            }
        }
        InspectWorld(p, s.Settlement, tab);
    }

    private static void SickTownPage(TourPage p, bool shut, bool tab)
    {
        var s = Outbreak(p, shut);
        InspectWorld(p, s.Settlement, tab);
        string closed = "LW_Sick_Inspect".Translate().Resolve();
        if (tab) p.Need(Sickness.TabLine(s), "LW_TownStory_Button".Translate().Resolve());
        else
        {
            string open = "LW_Sick_InspectOpen".Translate().Resolve();
            p.Need(s.CompInspectStringExtra().Split('\n')[0]);
            p.Verify = () => p.Require(p.Has(closed) == shut && p.Has(open) != shut, "gate notice on wrong day");
        }
    }

    /// <summary>A seat that trades with the titled only (any town without such a seat), with more going on than its inspect pane holds.</summary>
    private static void CrowdedPage(TourPage p, bool tab)
    {
        var towns = LivingWorldComponent.Instance.activeSettlements.Where(t => t.Active && t.Settlement.Spawned && !t.Settlement.Faction.IsPlayer).ToList();
        var s = Outbreak(p, true, towns.Find(t => t.Settlement.TraderKind?.TitleRequiredToTrade != null) ?? towns[0]);
        var former = towns.First(t => t.Settlement.Faction != s.Settlement.Faction).Settlement.Faction;
        var saved = (s.originalFactionId, s.occupiedSinceTicks, s.sackedTicks, s.sackSeverity, s.famineDays, s.unrest);
        p.Undo(() => (s.originalFactionId, s.occupiedSinceTicks, s.sackedTicks, s.sackSeverity, s.famineDays, s.unrest) = saved);
        (s.originalFactionId, s.occupiedSinceTicks) = (former.loadID, SimClock.Now - GenDate.TicksPerDay);
        (s.sackedTicks, s.sackSeverity, s.famineDays, s.unrest) = (SimClock.Now - GenDate.TicksPerDay, 1f, 3, 0.5f);
        InspectWorld(p, s.Settlement, tab);
        if (tab) p.Need("LW_Inspect_Occupied".Translate(former.Name).Resolve(), CountLabel.Of("LW_Inspect_Scarred", 1), Sickness.TabLine(s));
        // The game's last row stands under ours: whole only when nothing has to be scrolled.
        else p.Need("LW_Sick_Inspect".Translate().Resolve(), CountLabel.Of("LW_Inspect_Famine", 3), s.Settlement.GetInspectString().Split('\n').Last());
    }

    private static void DoorPage(TourPage p)
    {
        var s = Outbreak(p, false);
        var group = new WorldParty { def = LWPartyDefOf.LW_Party, kind = LWPartyDefOf.LW_Visitors,
            originName = s.Settlement.Label, holdState = ArrivalHold.Screening };
        PlagueTravel.Depart(group, s);
        WatchDialog<Dialog_MessageBox>(p, () => PlagueTravel.Ask(group));
        p.Need(PlagueTravel.Door(group, true), "LW_Arrival_SendHome".Translate().Resolve(), "LW_Sick_Admit".Translate().Resolve());
    }

    private static Tradeable hoverMedicine;
    private static bool medicinePainted;
    private static bool greySteel;

    private static void GateTrade(TourPage p, bool hover)
    {
        var life = AgencyChecks.TradeMemoryFixture.FindTown(t => !t.TraderKind.hideThingsNotWillingToTrade
            && t.TraderKind.WillTrade(ThingDefOf.Steel) && t.TraderKind.WillTrade(ThingDefOf.MealSurvivalPack)
            && t.TraderKind.WillTrade(ThingDefOf.MedicineIndustrial)) ?? throw new InvalidOperationException("No gate trader");
        Outbreak(p, true, life);
        var fixture = new AgencyChecks.TradeMemoryFixture(life);
        p.Undo(fixture.Dispose);
        LivingWorldMod.Stored.marketPrices = true;
        foreach (var def in new[] { ThingDefOf.Steel, ThingDefOf.MealSurvivalPack, ThingDefOf.MedicineIndustrial })
            fixture.Add(fixture.Inventory, def, 5);
        fixture.Add(fixture.Stock, ThingDefOf.Silver, 1000);
        var dialog = new Dialog_Trade(fixture.Carrier, fixture.Town);
        p.Open(dialog);
        Tradeable Row(ThingDef def) => TradeSession.deal.AllTradeables.First(t => t.ThingDef == def);
        var medicine = Row(ThingDefOf.MedicineIndustrial);
        var food = Row(ThingDefOf.MealSurvivalPack);
        var steel = Row(ThingDefOf.Steel);
        medicine.ForceToDestination(2);
        TradeSession.deal.UpdateCurrencyCount();
        greySteel = medicinePainted = false;
        p.Undo(() => { hoverMedicine = null; greySteel = medicinePainted = false; });
        p.Need(steel.LabelCap, medicine.LabelCap, food.LabelCap, "TraderWillNotTrade".Translate().Resolve());
        p.Verify = () => p.Require(greySteel && !steel.TraderWillTrade && medicine.TraderWillTrade && food.TraderWillTrade,
            "wrong gate restrictions or steel colour");
        if (!hover) return;
        hoverMedicine = medicine;
        string tip = Sickness.Tooltip(life, medicine.ThingDef);
        p.Need(tip);
        p.Watch = w => w == dialog || w is ImmediateWindow { layer: WindowLayer.Super };
        float until = Time.realtimeSinceStartup + 6f;
        void WaitForTip()
        {
            if (!medicinePainted && Time.realtimeSinceStartup < until) nextFrame = WaitForTip;
        }
        nextFrame = WaitForTip;
    }

    [HarmonyPatch]
    private static class GatePaint
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        [HarmonyPrefix, HarmonyPatch(typeof(TransferableUIUtility), nameof(TransferableUIUtility.DrawTransferableInfo))]
        private static void Colour(Transferable trad, Color labelColor)
        {
            if (tourPage?.Watches == true && trad is Tradeable row && row.ThingDef == ThingDefOf.Steel)
                greySteel = labelColor == TradeUI.NoTradeColor;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(TradeUI), "DrawPrice")]
        private static void Hover(Rect rect, Tradeable trad, TradeAction action)
        {
            if (hoverMedicine == null || trad != hoverMedicine || action != TradeAction.PlayerSells
                || Event.current.type != EventType.Repaint || Mouse.IsOver(rect)) return;
            Vector2 point = GUIUtility.GUIToScreenPoint(rect.center);
            UnityEngine.InputSystem.InputSystem.QueueMouseMove(new Vector2(point.x, Screen.height - point.y));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ActiveTip), "DrawInner")]
        private static void Painted(string label)
        {
            if (hoverMedicine != null && Event.current.type == EventType.Repaint
                && label == hoverMedicine.GetPriceTooltip(TradeAction.PlayerSells).TrimEnd()) medicinePainted = true;
        }
    }
}
