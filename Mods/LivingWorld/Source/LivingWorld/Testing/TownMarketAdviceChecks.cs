using System;
using System.Collections;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.CommsHubChecks;
namespace LivingWorld.Testing;
internal static class TownMarketAdviceChecks
{
    internal const string Quiet = "No clear buy or sell suggestion right now.";
    internal static WITab_SettlementLife Tab => (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
    internal static CompSettlementLife Pick() => LivingWorldComponent.Instance.activeSettlements.First(s => !s.Occupied
        && !s.Settlement.EverVisited && TradePlanner.CandidateFault(s, Neighbourhood.Home) == null && Expected(s).Length == 2);
    internal static string[] Expected(CompSettlementLife life) => new[] { true, false }.Select(buy => Commodities.All
        .Where(c => TradePlanner.RepsOf(c).Any(d => buy ? TradePlanner.WillSell(life.Settlement.TraderKind, d) : TradePlanner.WillBuy(life.Settlement.TraderKind, d)))
        .Select(c => (good: c, factor: MarketTrade.PlayerFactorAt(life, c, buy))).Where(x => buy ? x.factor < 0.87f : x.factor > 1.15f)
        .OrderBy(x => buy ? x.factor : -x.factor).ThenBy(x => x.good.defName, StringComparer.Ordinal)
        .Select(x => $"Consider {(buy ? "buying" : "selling")} {x.good.label} here (usual {(buy ? "buy" : "sell")} price ×{x.factor:F2}).")
        .FirstOrDefault()).Where(s => s != null).ToArray();
    internal static bool IsAdvice(string s) => s == Quiet || s.Contains("usual buy price ×") || s.Contains("usual sell price ×");
    internal static void Check()
    {
        var life = Pick();
        var town = life.Settlement;
        var owner = town.Faction;
        var world = LivingWorldComponent.Instance;
        var captor = world.activeSettlements.First(s => s.Settlement.Faction != owner && TradePlanner.TownCandidateFault(s, out _) == null).Settlement.Faction;
        var home = Neighbourhood.Home;
        var homeOwner = Traverse.Create(home.Parent).Field("factionInt");
        var settings = LivingWorldMod.Settings;
        var planner = Traverse.Create(typeof(TradePlanner));
        var kinds = planner.Field("kinds").GetValue<IDictionary>();
        var trader = town.TraderKind;
        var old = (life.fairUntilTicks, life.fame, life.originalFactionId, settings.simulateDiplomacy, captor.def.baseTraderKinds,
            Tuning.T.minPriceFactor, Tuning.T.maxPriceFactor, Event.current, tick: Find.TickManager.TicksGame);
        var replacement = (Settlement)WorldObjectMaker.MakeWorldObject(town.def);
        var copy = replacement.GetComponent<CompSettlementLife>();
        (replacement.Tile, replacement.Name, copy.initialized, copy.population) = (town.Tile, "Market test replacement", true, life.population);
        string[] Paint()
        {
            Traverse.Create(Tab).Method("FillTab").GetValue();
            return Tab.MarketAdvice?.Where(IsAdvice).ToArray() ?? Array.Empty<string>();
        }
        object State() => (string.Join(",", life.stock), string.Join(",", world.factionStates.Select(f => (f.factionId, f.treasury))),
            Field<ThingOwner>(town.trader, "stock") is ThingOwner stock ? string.Join(",", stock.Select(t => (t.thingIDNumber, t.stackCount))) : null,
            town.EverVisited, town.NextRestockTick, world.IdHighWater,
            Field<int>(Find.UniqueIDsManager, "nextWorldObjectID"), Field<int>(Find.UniqueIDsManager, "nextFactionID"),
            string.Join(",", home.resourceCounter.AllCountedAmounts.Select(kv => (kv.Key.defName, kv.Value))),
            string.Join(",", planner.Field("have").GetValue<int[]>()), planner.Field("homeTile").GetValue<PlanetTile>(),
            planner.Field("filter").GetValue<CommodityDef>(), planner.Field("onlyHave").GetValue<bool>(),
            TradePlanner.StatRebuilds, TradePlanner.StatSearches, TradePlanner.CachedLegs, Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>());
        bool Hidden<T>(ref T field, T blocked)
        {
            T saved = field;
            field = blocked;
            try { return Paint().Length == 0; }
            finally { field = saved; }
        }
        void Price(float factor) => Tuning.T.minPriceFactor = Tuning.T.maxPriceFactor = Mathf.Pow(factor, 4f / 3f);
        try
        {
            Event.current = new Event { type = EventType.Repaint, mousePosition = new Vector2(200, 200) };
            life.fairUntilTicks = old.tick + GenDate.TicksPerHour;
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(town, playSound: false);
            Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            Tab.OnOpen();
            Tab.marketGroupOpen = true; // the advice rows live inside the Market group, which a player unfolds first
            kinds.Remove(trader);
            var before = State();
            Expect(Hidden(ref settings.marketPrices, false) && before.Equals(State()), "stock-only repaint changed state or drew advice");
            var expected = Expected(life);
            for (int i = 0; i < 2; i++)
                Expect(expected.Length == 2 && kinds.Contains(trader) == (i != 0) && Paint().SequenceEqual(expected) && before.Equals(State()),
                    $"market repaint {i + 1} differs from the same-tick stock-only tab");
            Expect(Hidden(ref owner.RelationWith(Faction.OfPlayer).kind, FactionRelationKind.Hostile) && Hidden(ref owner.def.baseTraderKinds, []),
                "hostile or traderless town retained advice");
            homeOwner.SetValue(null);
            settings.simulateDiplomacy = false;
            Expect(Neighbourhood.Home == null && Paint().SequenceEqual(expected), "advice depends on home or diplomacy");
            town.SetFaction(captor);
            Expect(life.Occupied && Paint().Length == 0, "captured town retained advice");
            town.SetFaction(owner);
            Expect(Paint().SequenceEqual(expected), "restored town did not regain advice");
            (life.fairUntilTicks, life.fame, life.originalFactionId) = (-1, 0, captor.loadID);
            captor.def.baseTraderKinds = [trader];
            town.SetFaction(captor);
            Price(0.8f);
            Expect(Paint().SequenceEqual(Expected(life)), "same-hour owner change reused the prior advice");
            replacement.SetFaction(captor);
            Find.WorldObjects.Remove(town);
            Find.WorldObjects.Add(replacement);
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(replacement, playSound: false);
            Expect(Paint().SequenceEqual(new[] { Quiet }), "same-tile replacement reused the old market");
            copy.consumptionPerCapita = life.consumptionPerCapita;
            foreach (float factor in new[] { 0.8f, 0.87f, 1.15f, 1.3f })
            {
                Price(factor);
                Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + GenDate.TicksPerHour);
                var rows = factor is 0.87f or 1.15f ? new[] { Quiet } : Expected(copy);
                Expect(rows.Length == 1 && Paint().SequenceEqual(rows), $"open tab failed hourly refresh, strict threshold or tie at {factor}");
            }
        }
        finally
        {
            homeOwner.SetValue(Faction.OfPlayer);
            (life.fairUntilTicks, life.fame, life.originalFactionId, settings.simulateDiplomacy, captor.def.baseTraderKinds,
                Tuning.T.minPriceFactor, Tuning.T.maxPriceFactor, Event.current, _) = old;
            Find.TickManager.DebugSetTicksGame(old.tick);
            Find.WorldSelector.ClearSelection();
            Find.World.UI.inspectPane.CloseOpenTab();
            Tab.marketGroupOpen = false;
            if (replacement.Spawned) Find.WorldObjects.Remove(replacement);
            town.SetFaction(owner);
            if (!town.Spawned) Find.WorldObjects.Add(town);
        }
    }
}
