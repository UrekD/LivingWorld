using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>A read-only strip inside the vanilla Dialog_FormCaravan listing which of the goods at hand the chosen town's
    /// market pays well for, at the observed sell factors the trade planner uses; recorded facts only, hedged as "about" with
    /// the date of the information, no RNG, no new setting, nothing saved.</summary>
    internal static class CaravanPackingAdvice
    {
        /// <summary>The factor at which a town counts as paying well for a good: the roadmap R-6 census bar for a row worth reading.</summary>
        internal const float PaysWellFactor = 1.25f;
        private const int MaxRows = 8;

        internal readonly record struct Advice(List<string> Rows, PlanetTile Tile, int ObservedAbs, int Silver = 0, bool NeedsTitle = false);

        private sealed class Cache
        {
            internal PlanetTile Dest;
            internal int RemovalRevision;
            internal Advice Advice;
        }

        private static readonly ConditionalWeakTable<Dialog_FormCaravan, Cache> Caches = new();

        internal static readonly AccessTools.FieldRef<Dialog_FormCaravan, PlanetTile> DestinationTile =
            AccessTools.FieldRefAccess<Dialog_FormCaravan, PlanetTile>("destinationTile");

        /// <summary>The ready-world guard the other dialog patches use (TradeOrderChoice.cs): live play, defs ready, no removal.</summary>
        private static bool Ready =>
            TraceContext.Live is { historyDone: true } && LivingWorldStartup.SimulationReady
            && !LivingWorldMod.PreparingForRemoval && LivingWorldMod.Settings != null;

        /// <summary>The cached advice of one open dialog, once its destination has been chosen and the advice built.</summary>
        internal static bool TryGetCached(Dialog_FormCaravan dialog, out Advice advice)
        {
            advice = default;
            if (dialog == null || !Caches.TryGetValue(dialog, out Cache cache) || cache?.Advice.Rows == null) return false;
            if (cache.RemovalRevision != LivingWorldMod.RemovalRevision) return false; // a removal pass invalidated the cache
            advice = cache.Advice;
            return true;
        }

        /// <summary>Which goods at hand the town pays well for, from recorded state alone. Pure: no RNG, no writes, no pathfinding.</summary>
        /// <param name="town">The destination settlement, or null.</param>
        /// <param name="packed">The things currently listed in the dialog's packing rows (never the traders' stock).</param>
        /// <param name="nowAbs">The absolute tick the advice is dated with.</param>
        internal static Advice BuildAdvice(LivingWorldComponent comp, Settlement town, List<Thing> packed, int nowAbs)
        {
            var rows = new List<string>();
            if (comp == null || town == null || packed == null || !LivingWorldMod.Settings.marketPrices)
                return new Advice(rows, town?.Tile ?? PlanetTile.Invalid, nowAbs);
            var life = town.GetComponent<CompSettlementLife>();
            if (TradePlanner.TownCandidateFault(life, out TraderKindDef trader) != null)
                return new Advice(rows, town.Tile, nowAbs);
            // The planner's own numbers: the observed sell factor of each distinct commodity the town's trader takes.
            var seen = new HashSet<CommodityDef>();
            var pays = new List<(CommodityDef good, float factor)>();
            foreach (Thing t in packed)
            {
                if (t?.def == null) continue;
                CommodityDef c = Commodities.Of(t.def);
                if (c == null || seen.Contains(c) || !TradePlanner.WillBuy(trader, t.def)
                    || !TradePlanner.Allowed(life, c, t.def, TradeAction.PlayerSells)) continue;
                seen.Add(c);
                float factor = MarketTrade.PlayerFactorAt(life, c, playerBuys: false);
                if (factor >= PaysWellFactor) pays.Add((c, factor));
            }
            pays.Sort((a, b) => b.factor != a.factor ? b.factor.CompareTo(a.factor) : string.CompareOrdinal(a.good.defName, b.good.defName));
            for (int i = 0; i < pays.Count && i < MaxRows; i++)
                rows.Add("LW_CaravanPacking_Good".Translate(
                    (pays[i].good.label ?? "?").Named("GOOD"),
                    pays[i].factor.ToString("0.##").Named("FACTOR")).Resolve());
            return new Advice(rows, town.Tile, nowAbs, Mathf.RoundToInt(TradePlanner.UsualSilver(trader) / 10f) * 10,
                trader.TitleRequiredToTrade != null);
        }

        /// <summary>The tooltip of one advice: the header, the rows, the trader's usual silver, the royal title it asks for
        /// (the trade planner's own line) and the dated footer, in that order.</summary>
        internal static string Tooltip(Advice advice)
        {
            string date = GenDate.DateFullStringAt(advice.ObservedAbs, Find.WorldGrid.LongLatOf(advice.Tile));
            return "LW_CaravanPacking_Header".Translate().Resolve() + "\n"
                + string.Join("\n", advice.Rows) + "\n"
                + (advice.Silver > 0 ? "LW_CaravanPacking_Silver".Translate(advice.Silver.Named("SILVER")).Resolve() + "\n" : "")
                + (advice.NeedsTitle ? "LW_Routes_NeedsTitle".Translate().Resolve() + "\n" : "")
                + "LW_CaravanPacking_Footer".Translate(date.Named("DATE")).Resolve();
        }

        private static List<Thing> PackedThings(Dialog_FormCaravan dialog)
        {
            var packed = new List<Thing>();
            if (dialog.transferables == null) return packed;
            foreach (TransferableOneWay row in dialog.transferables)
            {
                if (row?.AnyThing is Pawn) continue; // pawns and corpses travel as themselves; goods are what the factors read
                if (row.things == null) continue;
                packed.AddRange(row.things);
            }
            return packed;
        }

        /// <summary>Builds (or reuses) the cache for one dialog; returns the advice, or the default when no destination is chosen yet.
        /// Internal so the headless checks exercise the same path the draw postfix uses.</summary>
        internal static Advice AdviceFor(Dialog_FormCaravan dialog)
        {
            if (!Caches.TryGetValue(dialog, out Cache cache)) Caches.AddOrUpdate(dialog, cache = new Cache());
            PlanetTile dest = DestinationTile(dialog);
            if (cache.RemovalRevision != LivingWorldMod.RemovalRevision || cache.Dest != dest)
            {
                cache.Dest = dest;
                cache.Advice = default;
                cache.RemovalRevision = LivingWorldMod.RemovalRevision;
            }
            if (cache.Advice.Rows != null) return cache.Advice;
            if (!dest.Valid || Ready is false || LivingWorldComponent.Instance is not { } comp) return default;
            Settlement town = null;
            foreach (Settlement s in Find.WorldObjects.Settlements)
                if (s is { Spawned: true } && s.Tile == dest) { town = s; break; }
            cache.Advice = BuildAdvice(comp, town, PackedThings(dialog), GenTicks.TicksAbs);
            return cache.Advice;
        }

        [HarmonyPatch(typeof(Dialog_FormCaravan), nameof(Dialog_FormCaravan.Notify_ChoseRoute))]
        private static class ChoseRoute
        {
            private static void Postfix(Dialog_FormCaravan __instance, bool __runOriginal)
            {
                try
                {
                    if (!__runOriginal || __instance.GetType() != typeof(Dialog_FormCaravan)) return;
                    if (Caches.TryGetValue(__instance, out Cache cache)) cache.Advice = default; // a new destination: rebuild on the next draw
                }
                catch (Exception e) { LWLog.ErrorOnce("caravan packing advice route: " + e, 0x6b1d11); }
            }
        }

        [HarmonyPatch(typeof(Dialog_FormCaravan), nameof(Dialog_FormCaravan.DoWindowContents))]
        private static class Draw
        {
            private static void Postfix(Dialog_FormCaravan __instance, bool __runOriginal)
            {
                try
                {
                    if (!__runOriginal || __instance.GetType() != typeof(Dialog_FormCaravan)) return;
                    Advice advice = AdviceFor(__instance);
                    if (advice.Rows == null || advice.Rows.Count == 0) return;
                    // Not the inRect argument: the original moves it down to the list. The dialog has no margin.
                    Rect inRect = __instance.windowRect.AtZero();
                    const float width = 232f;
                    if (inRect.width < width + 40f) return; // too narrow for the title row: stay hidden rather than overlap
                    var rect = new Rect(inRect.xMax - width - 6f, inRect.yMin + 4f, width, 27f);
                    string label = "LW_CaravanPacking_Label".Translate(advice.Rows.Count.Named("COUNT")).Resolve();
                    string tip = Tooltip(advice);
                    GameFont font = Text.Font;
                    TextAnchor alignment = Text.Anchor;
                    Color color = GUI.color;
                    try
                    {
                        Text.Font = GameFont.Tiny;
                        Text.Anchor = TextAnchor.MiddleRight;
                        TooltipHandler.TipRegion(rect, tip);
                        GUI.color = color * new Color(0.85f, 0.9f, 1f);
                        Widgets.Label(rect, label);
                    }
                    finally { Text.Font = font; Text.Anchor = alignment; GUI.color = color; }
                }
                catch (Exception e) { LWLog.ErrorOnce("caravan packing advice draw: " + e, 0x6b1d12); }
            }
        }
    }
}