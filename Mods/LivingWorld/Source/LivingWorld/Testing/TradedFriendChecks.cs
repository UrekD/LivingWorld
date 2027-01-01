using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>A completed trade with a merchant figure records the negotiator as a friend exactly once and credits exactly the settled
/// silver; gifts, capped and zero payouts, figures off and a prepared-for-removal save write nothing.</summary>
internal static class TradedFriendChecks
{
    private const string Tag = "tradedfriend";
    private const int StagedPerDeal = 4;
    // The gift's goodwill shrinks with the faction's goodwill (GiftGoodwillFactorRelationsCurve) and TryExecute's gift
    // branch reports actuallyTraded only when it buys some, so the fixture stages enough value below the curve's knee.
    private const int GiftStagedSteel = 64;

    internal static void Register()
    {
        // The fixture mutates the world, so it belongs to the trading plans only.
        if (AutoTest.Plan is not ("roadtrade" or "traded-friend")) return;
        AutoTest.Checks.Add(Check);
    }

    private static IEnumerable<string> Check()
    {
        var problems = new List<string>();
        Map map = Neighbourhood.Home;
        if (map == null) { problems.Add($"{Tag} SKIP no home map"); return problems; }
        CompSettlementLife life = AgencyChecks.TradeMemoryFixture.FindTown(s => s.Faction.PlayerGoodwill < 50);
        if (life == null) { problems.Add($"{Tag} SKIP no eligible market town"); return problems; }
        Settlement town = life.Settlement;
        PawnKindDef traderKind = TraderPawnKind(town.Faction, map);
        if (traderKind == null) { problems.Add($"{Tag} SKIP no trader pawn kind for {town.Faction?.Name}"); return problems; }
        ThingDef goodDef = GoodTheKindTrades(town.TraderKind);
        if (goodDef == null) { problems.Add($"{Tag} SKIP the kind trades nothing stackable"); return problems; }
        using var random = Rand.Block(4611);
        LivingWorldSettings settings = LivingWorldMod.Stored;
        bool figures = settings.figures;
        Pawn merchant = null;
        Pawn carrier = null;
        Pawn giftCarrier = null;
        Pawn blockedFigures = null; // a fresh negotiator per blocked case (deals 5 and 6)
        Pawn blockedRemoval = null;
        Figure figure = null;
        var spawned = new List<Thing>();
        int steelBefore = ColonySteelUnits(map);
        int silverBefore = Demands.ColonySilver(map);
        float expectedTotal = 0f;
        int dealsDone = 0;
        try
        {
            settings.figures = true;
            // The guaranteed negotiator: generated with the trading skill enabled, never borrowed from the colony.
            carrier = GenerateCarrier();
            if (carrier == null) { problems.Add($"{Tag} SKIP could not generate a trader-capable negotiator"); return problems; }
            IntVec3 carrierCell = FreeCellNear(map, new IntVec3(map.Size.x / 2, 0, map.Size.z / 2), homeOnly: true);
            if (!carrierCell.IsValid) { problems.Add($"{Tag} SKIP no free home-area cell for the negotiator"); return problems; }
            GenSpawn.Spawn(carrier, carrierCell, map);
            merchant = PawnGenerator.GeneratePawn(new PawnGenerationRequest(traderKind, town.Faction,
                PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            merchant.mindState.wantsToTradeWithColony = true;
            IntVec3 merchantCell = FreeCellNear(map, new IntVec3(map.Size.x / 2, 0, map.Size.z / 2), homeOnly: true);
            if (!merchantCell.IsValid) { problems.Add($"{Tag} SKIP no free home-area cell to spawn the merchant"); return problems; }
            GenSpawn.Spawn(merchant, merchantCell, map);
            figure = Figures.Register(merchant, FigureRole.Merchant, town);
            if (figure == null || merchant.trader == null) { problems.Add($"{Tag} SKIP the figure or its trader tracker was not created"); return problems; }
            merchant.trader.traderKind = town.TraderKind;
            AddToInventory(merchant, goodDef, 4);
            AddToInventory(merchant, ThingDefOf.Silver, 1000);
            dealsDone += RunDeal(problems, merchant, figure, carrier, map, merchantCell, spawned, 1, ref expectedTotal);
            dealsDone += RunDeal(problems, merchant, figure, carrier, map, merchantCell, spawned, 2, ref expectedTotal);
            Expect(problems, figure.friends.Count(id => id == carrier.thingIDNumber) == 1,
                $"a second trade kept the single friend entry ({figure.friends.Count(id => id == carrier.thingIDNumber)})");
            // A trader short of funds pays less than the quote: only the settled payout may be remembered.
            SetMerchantSilver(merchant, 3);
            dealsDone += RunDeal(problems, merchant, figure, carrier, map, merchantCell, spawned, 3, ref expectedTotal, capped: true);
            // The same with a colony that holds no silver: the deal takes the last coin out of the row, and it is credited all the same.
            SetMerchantSilver(merchant, 3);
            dealsDone += RunDeal(problems, merchant, figure, carrier, map, merchantCell, spawned, 7, ref expectedTotal, capped: true, emptied: true);
            // A trader with no silver at all: the deal still completes, but nothing is credited.
            SetMerchantSilver(merchant, 0);
            dealsDone += RunDeal(problems, merchant, figure, carrier, map, merchantCell, spawned, 4, ref expectedTotal, zero: true);
            // Deals 5 and 6 must detect the removal of either Figures guard: funded, expected credit frozen, fresh negotiator each.
            SetMerchantSilver(merchant, 1000);
            blockedFigures = FreshNegotiator(problems, map, merchantCell, 5);
            // Figures switched off: the deal completes, the figure writes nothing.
            settings.figures = false;
            if (blockedFigures != null) dealsDone += RunDeal(problems, merchant, figure, blockedFigures, map, merchantCell, spawned, 5, ref expectedTotal, blocked: true);
            settings.figures = true;
            // The guard's removal half is the active scope (LivingWorldMod.PreparingForRemoval), not the component
            // field: set the backing field Notify_Traded reads directly, figures on, so removing the scope half leaks here.
            FieldInfo scopeField = AccessTools.Field(typeof(LivingWorldMod), "<PreparingForRemoval>k__BackingField");
            if (scopeField == null) problems.Add($"{Tag} SKIP deal 6: the removal scope field is missing (the gate changed shape)");
            else
            {
                bool priorScope = (bool)scopeField.GetValue(null);
                blockedRemoval = FreshNegotiator(problems, map, merchantCell, 6);
                scopeField.SetValue(null, true);
                try
                {
                    if (blockedRemoval != null) dealsDone += RunDeal(problems, merchant, figure, blockedRemoval, map, merchantCell, spawned, 6, ref expectedTotal, blocked: true);
                }
                finally { scopeField.SetValue(null, priorScope); }
            }
            Expect(problems, dealsDone == 7, $"all seven deals ran ({dealsDone}/7)");
            Expect(problems, figure.tradedSilver == expectedTotal,
                $"the traded silver is the settled total ({figure.tradedSilver} vs {expectedTotal})");
            Expect(problems, figure.friends.Count(id => id == carrier.thingIDNumber) == 1,
                "the single friend entry survived all seven deals");
            // Every deal consumes only its staged stock: the colony's total steel units are exactly what they were.
            Expect(problems, ColonySteelUnits(map) == steelBefore,
                $"seven fixture sales left the colony's steel units untouched ({ColonySteelUnits(map)} vs {steelBefore})");
            // A gift is not a trade: the gifted silver stays out of tradedSilver and the gift's negotiator is not befriended.
            RunGiftDeal(problems, merchant, figure, map, merchantCell, spawned, ref giftCarrier);
        }
        catch (System.Exception e)
        {
            problems.Add($"{Tag}: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            settings.figures = figures;
            if (TradeSession.Active) TradeSession.Close();
            RestoreProceeds(map, silverBefore, problems);
            foreach (Thing t in spawned) if (!t.Destroyed) t.Destroy();
            if (carrier != null && carrier.Spawned && !carrier.Destroyed) carrier.Destroy();
            if (giftCarrier != null && giftCarrier.Spawned && !giftCarrier.Destroyed) giftCarrier.Destroy();
            if (merchant != null && merchant.Spawned && !merchant.Destroyed) merchant.Destroy();
            if (blockedFigures != null && blockedFigures.Spawned && !blockedFigures.Destroyed) blockedFigures.Destroy();
            if (blockedRemoval != null && blockedRemoval.Spawned && !blockedRemoval.Destroyed) blockedRemoval.Destroy();
            if (figure != null) { LivingWorldComponent.Instance.figures.Remove(figure); Figures.ResetCache(); }
            // After cleanup: a staged remainder could otherwise mask an overshoot.
            Expect(problems, ColonySteelUnits(map) == steelBefore,
                $"after cleanup the colony's steel units are untouched ({ColonySteelUnits(map)} vs {steelBefore})");
        }
        return problems;
    }

    // One completed sale of staged stock; adds the settled silver to expectedTotal, returns 1 when it ran.
    // With <paramref name="blocked"/> the deal must write nothing: no credit, no friend. With <paramref name="emptied"/> the colony shows no silver of its own.
    private static int RunDeal(List<string> problems, Pawn merchant, Figure figure, Pawn negotiator, Map map,
        IntVec3 merchantCell, List<Thing> spawned, int which, ref float expectedTotal, bool capped = false, bool zero = false, bool blocked = false, bool emptied = false)
    {
        float frozenCredit = figure.tradedSilver; // the credit a blocked deal must leave untouched
        int friendsBefore = figure.friends.Count;
        IntVec3 cell = FreeCellNear(map, merchantCell + IntVec3.South, homeOnly: true);
        if (!cell.IsValid) cell = FreeCellNear(map, merchantCell + IntVec3.South, homeOnly: false);
        if (!cell.IsValid) { problems.Add($"{Tag} SKIP deal {which}: no free cell for the staged stock"); return 0; }
        Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
        steel.stackCount = StagedPerDeal;
        GenSpawn.Spawn(steel, cell, map);
        spawned.Add(steel);
        float silverBefore = figure.tradedSilver;
        TradeSession.SetupWith(merchant, negotiator, false);
        Tradeable row = TradeSession.deal.AllTradeables.FirstOrDefault(t => !t.IsCurrency && t.ThingDef == ThingDefOf.Steel);
        Tradeable currency = TradeSession.deal.CurrencyTradeable;
        Thing currencyThing = currency?.AnyThing as Thing;
        int held = row?.CountHeldBy(Transactor.Colony) ?? -1;
        if (row == null || held < StagedPerDeal || !row.thingsColony.Contains(steel))
        {
            string rowState = row == null ? "missing" : $"held {held}, staged listed {row.thingsColony.Contains(steel)}";
            problems.Add($"{Tag} SKIP deal {which}: no colony-side steel row (row {rowState}; spawned={steel.Spawned} cell={cell} home={map.areaManager.Home[cell]} fogged={cell.Fogged(map)})");
            TradeSession.Close();
            return 0;
        }
        // TransferNoSplit takes the row's colony things in list order and the colony's own stacks come first, so the staged stack goes to
        // the front.
        if (row.thingsColony.Remove(steel)) row.thingsColony.Insert(0, steel);
        row.AdjustTo(-StagedPerDeal);
        TradeSession.deal.UpdateCurrencyCount(); // what the dialog keeps current: the currency row must be set before the deal runs
        if (emptied) currency?.thingsColony.Clear();
        int quoted = Mathf.Abs(currency?.CountToTransfer ?? 0); // the quote the trader would have paid, before any cap inside TryExecute
        bool ok = TradeSession.deal.TryExecute(out bool traded);
        TradeSession.Close();
        Expect(problems, ok && traded, $"deal {which} completed (ok {ok}, traded {traded})");
        if (!ok || !traded) return 0;
        // The settled silver: what the currency row ended with, after any cap to the trader's funds.
        float settled = currency != null && currencyThing != null ? Mathf.Abs(currency.CountToTransfer) * currencyThing.MarketValue : 0f;
        if (currencyThing != null)
        {
            if (capped) Expect(problems, quoted > 0 && settled < quoted * currencyThing.MarketValue,
                $"deal {which} was capped by the trader's funds (quote {quoted}, settled {settled:+0.##;-0.##;0})");
            if (zero) Expect(problems, quoted > 0 && settled == 0f,
                $"deal {which} settled nothing (quote {quoted}, settled {settled})");
        }
        if (blocked)
        {
            // A positive settlement is required so the block is genuinely tested (a zero settlement bypasses the notification).
            Expect(problems, settled > 0f,
                $"deal {which} (blocked) settled positive silver, so the guard is genuinely tested (quote {quoted}, settled {settled:+0.##;-0.##;0})");
            Expect(problems, figure.tradedSilver == frozenCredit,
                $"deal {which} (blocked) wrote no traded silver ({frozenCredit} vs {figure.tradedSilver})");
            Expect(problems, figure.friends.Count == friendsBefore && !figure.friends.Contains(negotiator.thingIDNumber),
                $"deal {which} (blocked) befriended nobody (friends {friendsBefore} -> {figure.friends.Count}, negotiator listed {figure.friends.Contains(negotiator.thingIDNumber)})");
            return 1;
        }
        expectedTotal += settled;
        Expect(problems, figure.tradedSilver == expectedTotal,
            $"deal {which} credited exactly the settled silver ({silverBefore} + {settled:+0.##;-0.##;0} = {figure.tradedSilver} vs {expectedTotal})");
        return 1;
    }

    // Removes the fixture's proceeds exactly; a gift hands real silver over, so a loss is spawned back.
    private static void RestoreProceeds(Map map, int silverBefore, List<string> problems)
    {
        try
        {
            int gained = Demands.ColonySilver(map) - silverBefore;
            if (gained > 0) Demands.TakeColonySilver(map, gained);
            else if (gained < 0) SpawnColonySilver(map, -gained, problems);
            Expect(problems, Demands.ColonySilver(map) == silverBefore,
                $"the colony's silver is back where it was ({Demands.ColonySilver(map)} vs {silverBefore}; delta {gained})");
        }
        catch (System.Exception e) { problems.Add($"{Tag}: restore proceeds: {e.GetType().Name}: {e.Message}"); }
    }

    // Put silver back exactly: ColonySilver counts spawned silver only, so the restored amount is spawned.
    private static void SpawnColonySilver(Map map, int amount, List<string> problems)
    {
        IntVec3 center = new IntVec3(map.Size.x / 2, 0, map.Size.z / 2);
        IntVec3 cell = FreeCellNear(map, center, homeOnly: true);
        if (!cell.IsValid) cell = FreeCellNear(map, center, homeOnly: false);
        if (!cell.IsValid) { problems.Add($"{Tag}: restore proceeds: no free cell to put {amount} silver back"); return; }
        Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
        silver.stackCount = amount;
        GenSpawn.Spawn(silver, cell, map);
    }

    // Vanilla keeps the currency row's count through the gift branch (GiveGift only resolves rows), so an unguarded
    // postfix would credit the gifted silver and befriend the negotiator; nothing may be written here.
    private static void RunGiftDeal(List<string> problems, Pawn merchant, Figure figure, Map map,
        IntVec3 merchantCell, List<Thing> spawned, ref Pawn giftCarrier)
    {
        float silverBeforeGift = figure.tradedSilver;
        int friendsBefore = figure.friends.Count;
        giftCarrier = GenerateCarrier();
        if (giftCarrier == null) { problems.Add($"{Tag} SKIP gift: could not generate a second negotiator"); return; }
        IntVec3 giftCell = FreeCellNear(map, merchantCell + IntVec3.South, homeOnly: true);
        if (!giftCell.IsValid) giftCell = FreeCellNear(map, merchantCell + IntVec3.South, homeOnly: false);
        if (!giftCell.IsValid) { problems.Add($"{Tag} SKIP gift: no free cell for the gift negotiator"); return; }
        GenSpawn.Spawn(giftCarrier, giftCell, map);
        int giftSilver = Mathf.Min(20, Demands.ColonySilver(map));
        if (giftSilver <= 0) { problems.Add($"{Tag} SKIP gift: the colony has no silver to gift"); return; }
        // Stage the gift stock BEFORE the session opens: the deal's rows are built by SetupWith.
        IntVec3 cell = FreeCellNear(map, merchantCell + IntVec3.South, homeOnly: true);
        if (!cell.IsValid) cell = FreeCellNear(map, merchantCell + IntVec3.South, homeOnly: false);
        if (!cell.IsValid) { problems.Add($"{Tag} SKIP gift: no free cell for the staged stock"); return; }
        Thing steel = ThingMaker.MakeThing(ThingDefOf.Steel);
        steel.stackCount = GiftStagedSteel;
        GenSpawn.Spawn(steel, cell, map);
        spawned.Add(steel);
        TradeSession.SetupWith(merchant, giftCarrier, giftMode: true);
        try
        {
            Tradeable row = TradeSession.deal.AllTradeables.FirstOrDefault(t => !t.IsCurrency && t.ThingDef == ThingDefOf.Steel);
            Tradeable currency = TradeSession.deal.CurrencyTradeable;
            if (row == null || currency == null || currency.AnyThing is not Thing)
            {
                problems.Add($"{Tag} SKIP gift: no colony-side steel or silver row (row {(row == null ? "missing" : "present")}, currency {(currency == null ? "missing" : "present")})");
                return;
            }
            int held = row.CountHeldBy(Transactor.Colony);
            if (held < GiftStagedSteel || !row.thingsColony.Contains(steel))
            {
                problems.Add($"{Tag} SKIP gift: the staged steel never became a colony-side row entry (held {held}, staged listed {row.thingsColony.Contains(steel)})");
                return;
            }
            // The gifted steel comes from the staged stack only.
            if (row.thingsColony.Remove(steel)) row.thingsColony.Insert(0, steel);
            // Gift mode flips the sign convention (PositiveCountDirection is Destination): a positive count
            // is the colony handing things over. The currency count survives TryExecute untouched.
            row.AdjustTo(GiftStagedSteel);
            currency.AdjustTo(giftSilver);
            int goodwill = FactionGiftUtility.GetGoodwillChange(TradeSession.deal.AllTradeables, merchant.Faction);
            bool ok = TradeSession.deal.TryExecute(out bool traded);
            Expect(problems, ok && traded,
                $"the gift completed and bought goodwill (ok {ok}, traded {traded}; goodwill {goodwill}, faction goodwill {merchant.Faction.PlayerGoodwill}, silver stack {currency.AnyThing.MarketValue:+0.#})");
        }
        finally
        {
            TradeSession.Close();
            TradeSession.giftMode = false; // Close() leaves the flag set; the next session sets its own
        }
        Expect(problems, figure.tradedSilver == silverBeforeGift,
            $"the gift wrote no traded silver ({figure.tradedSilver} vs {silverBeforeGift})");
        Expect(problems, figure.friends.Count == friendsBefore,
            $"the gift befriended nobody ({figure.friends.Count} vs {friendsBefore})");
    }

    // The guaranteed negotiator: a colonist whose trading skill is not disabled (the TradeMemoryFixture recipe).
    private static Pawn GenerateCarrier() => PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist,
        Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
        validatorPostGear: p => !StatDefOf.TradePriceImprovement.Worker.IsDisabledFor(p)));

    // A fresh negotiator for one blocked case; null with a loud SKIP when it could not be made.
    // A never-spawned pawn needs no cleanup.
    private static Pawn FreshNegotiator(List<string> problems, Map map, IntVec3 merchantCell, int which)
    {
        Pawn p = GenerateCarrier();
        if (p == null) { problems.Add($"{Tag} SKIP deal {which}: could not generate a fresh negotiator"); return null; }
        IntVec3 cell = FreeCellNear(map, merchantCell + IntVec3.South, homeOnly: true);
        if (!cell.IsValid) cell = FreeCellNear(map, merchantCell + IntVec3.South, homeOnly: false);
        if (!cell.IsValid) { problems.Add($"{Tag} SKIP deal {which}: no free cell for the fresh negotiator"); return null; }
        GenSpawn.Spawn(p, cell, map);
        return p;
    }

    private static void SetMerchantSilver(Pawn merchant, int count)
    {
        var silver = merchant.inventory.innerContainer.ToList()
            .Where(t => t != null && t.def == ThingDefOf.Silver).ToList();
        foreach (Thing t in silver) { merchant.inventory.innerContainer.Remove(t); t.Destroy(); }
        if (count > 0) AddToInventory(merchant, ThingDefOf.Silver, count);
    }

    // Steel as units across every stack the map knows: an overshoot of the staged stock shows as lost units.
    private static int ColonySteelUnits(Map map) =>
        map.listerThings.AllThings.Where(t => t != null && t.def == ThingDefOf.Steel && t.Map == map && !t.Destroyed).Sum(t => t.stackCount);

    private static void AddToInventory(Pawn p, ThingDef def, int count)
    {
        Thing thing = ThingMaker.MakeThing(def);
        thing.stackCount = count;
        p.inventory.innerContainer.TryAdd(thing);
    }

    // The first free standable cell around center (optionally only inside the home area — what the
    // trader's ColonyThingsWillingToBuy enumerates), so a spawned good is really sellable.
    private static IntVec3 FreeCellNear(Map map, IntVec3 center, bool homeOnly)
    {
        foreach (IntVec3 c in GenRadial.RadialCellsAround(center, 8, useCenter: true))
            if (c.IsValid && c.Standable(map) && !c.Filled(map) && (!homeOnly || map.areaManager.Home[c]))
                return c;
        return IntVec3.Invalid;
    }

    // The same group choice the succession rig makes for a faction's trader kind.
    private static PawnKindDef TraderPawnKind(Faction faction, Map map)
    {
        var group = new PawnGroupMakerParms { faction = faction, tile = map.Tile, groupKind = PawnGroupKindDefOf.Trader, points = 1000f };
        return faction.def.pawnGroupMakers?.Where(m => m.kindDef == group.groupKind && m.CanGenerateFrom(group))
            .SelectMany(m => m.traders).Where(o => o.selectionWeight > 0f).Select(o => o.kind)
            .FirstOrDefault(k => k.trader && k != PawnKindDefOf.Slave && k.defaultFactionDef == faction.def);
    }

    private static ThingDef GoodTheKindTrades(TraderKindDef kind)
    {
        if (kind.WillTrade(ThingDefOf.Steel)) return ThingDefOf.Steel;
        return DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => d.category == ThingCategory.Item && d.stackLimit >= 4 && kind.WillTrade(d));
    }

    private static void Expect(List<string> problems, bool ok, string what)
    {
        if (!ok) problems.Add($"{Tag}: {what}");
        Log.Message($"[LivingWorld:{Tag}] {(ok ? "PASS" : "FAIL")} {what}");
    }
}
