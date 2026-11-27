using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    internal sealed class SettlementTradeMemory
    {
        internal readonly int Tick;
        internal readonly int OwnerId;
        internal readonly string OwnerLabel;
        internal readonly int Scar;

        internal SettlementTradeMemory(int tick, int ownerId, string ownerLabel, int scar)
        {
            Tick = tick;
            bool knownOwner = ownerId >= 0 && !string.IsNullOrWhiteSpace(ownerLabel);
            OwnerId = knownOwner ? ownerId : -1;
            OwnerLabel = knownOwner ? ownerLabel : null;
            Scar = scar is 0 or 1 ? scar : -1;
        }

        internal static void Look(ref SettlementTradeMemory memory)
        {
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                int loadedTick = ReadInt("lw_lastTradeTick");
                int loadedOwnerId = ReadInt("lw_lastTradeOwnerId");
                int loadedScar = ReadInt("lw_lastTradeScar");
                string loadedOwnerLabel = null;
                Scribe_Values.Look(ref loadedOwnerLabel, "lw_lastTradeOwnerLabel");
                memory = loadedTick >= 0 ? new SettlementTradeMemory(loadedTick, loadedOwnerId, loadedOwnerLabel, loadedScar) : null;
                return;
            }
            if (Scribe.mode != LoadSaveMode.Saving || memory == null || memory.Tick < 0
                || LivingWorldComponent.Instance?.preparedForRemoval == true) return;

            int tick = memory.Tick, ownerId = memory.OwnerId, scar = memory.Scar;
            string ownerLabel = memory.OwnerLabel;
            Scribe_Values.Look(ref tick, "lw_lastTradeTick", -1);
            Scribe_Values.Look(ref ownerId, "lw_lastTradeOwnerId", -1);
            Scribe_Values.Look(ref ownerLabel, "lw_lastTradeOwnerLabel");
            Scribe_Values.Look(ref scar, "lw_lastTradeScar", -1);
        }

        private static int ReadInt(string key)
        {
            // Scribe's integer reader returns zero on malformed values, which is meaningful for ticks and scars.
            string value = null;
            Scribe_Values.Look(ref value, key);
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ? number : -1;
        }

        internal static IEnumerable<string> Lines(CompSettlementLife life)
        {
            if (TraceContext.Live == null || life?.LastTrade is not { } memory || !life.Active) yield break;
            Settlement town = life.Settlement;
            Vector2 ll = Territory.LayerOf(town.Tile) != null ? Find.WorldGrid.LongLatOf(town.Tile) : Vector2.zero;
            yield return "LW_TradeMemory_Date".Translate(GenDate.DateFullStringAt(memory.Tick, ll));
            if (memory.OwnerId >= 0 && town.Faction is { } owner && owner.loadID != memory.OwnerId && !owner.Name.NullOrEmpty())
                yield return "LW_TradeMemory_Owner".Translate(memory.OwnerLabel, owner.Name);
            bool scarred = life.Scar() >= CompSettlementLife.ScarVisible;
            if (memory.Scar >= 0 && scarred != (memory.Scar == 1))
                yield return (scarred ? "LW_TradeMemory_Scarred" : "LW_TradeMemory_Recovered").Translate();
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
    internal static class TradeMemoryDeal
    {
        internal sealed class Attempt
        {
            internal readonly LivingWorldComponent World;
            internal readonly TradeDeal Deal;
            internal readonly CompSettlementLife Life;
            internal readonly Settlement Town;
            internal readonly Faction Owner;
            internal readonly int OwnerId;
            internal readonly Pawn Negotiator;
            internal readonly Caravan Caravan;
            internal readonly Settlement_TraderTracker Tracker;
            private readonly PlanetTile tile;
            private readonly PlanetLayer layer;
            internal readonly Dictionary<Tradeable, int> RowIndices = new(ReferenceEqualityComparer.Instance);
            internal readonly SettlementTradeMemory Memory;
            internal readonly List<TradeMemoryReceipt> Receipts = new List<TradeMemoryReceipt>();
            internal TradeMemoryRow Row;
            internal bool Invalidated;

            internal Attempt(LivingWorldComponent world, TradeDeal deal, CompSettlementLife life, Faction owner,
                Pawn negotiator, Caravan caravan, Settlement_TraderTracker tracker, PlanetTile tile, PlanetLayer layer)
            {
                World = world;
                Deal = deal;
                Life = life;
                Town = life.Settlement;
                Owner = owner;
                OwnerId = owner.loadID;
                Negotiator = negotiator;
                Caravan = caravan;
                Tracker = tracker;
                this.tile = tile;
                this.layer = layer;
                for (int i = 0; i < deal.AllTradeables.Count; i++)
                    if (deal.AllTradeables[i] is { } row) RowIndices.TryAdd(row, i);
                Memory = new SettlementTradeMemory(SimClock.TicksAbs, OwnerId, owner.Name,
                    life.Scar() >= CompSettlementLife.ScarVisible ? 1 : 0);
            }

            internal bool IsCurrent()
            {
                return TraceContext.Live == World && CurrentAttempt == this && !Invalidated && !TradeSession.giftMode
                    && TradeSession.deal == Deal && TradeSession.trader == Town && TradeSession.playerNegotiator == Negotiator
                    && Town.Faction == Owner && Owner.loadID == OwnerId
                    && Town.trader == Tracker && Tracker.settlement == Town
                    && Town.GetComponent<CompSettlementLife>() == Life && Life.Active
                    && Negotiator.GetCaravan() == Caravan && Caravan.Spawned && Caravan.IsPlayerControlled
                    && Caravan.ContainsPawn(Negotiator) && OnTile(Town.Tile) && OnTile(Caravan.Tile);
            }

            private bool OnTile(PlanetTile current) => current.tileId == tile.tileId && Territory.LayerOf(current) == layer;
        }

        internal static Attempt CurrentAttempt { get; private set; }

        internal static void Prefix(TradeDeal __instance, out Attempt __state)
        {
            __state = null;
            try
            {
                LivingWorldComponent world = TraceContext.Live;
                if (world == null || __instance == null) return;
                if (CurrentAttempt != null)
                {
                    CurrentAttempt.Invalidated = true;
                    return;
                }
                if (__instance != TradeSession.deal || TradeSession.giftMode
                    || TradeSession.trader is not Settlement town || town.Faction is not { } owner
                    || town.trader is not { } tracker || tracker.settlement != town
                    || town.GetComponent<CompSettlementLife>() is not { Active: true } life
                    || TradeSession.playerNegotiator is not { } negotiator
                    || negotiator.GetCaravan() is not { Spawned: true, IsPlayerControlled: true } caravan
                    || !caravan.ContainsPawn(negotiator)) return;

                PlanetTile tile = town.Tile;
                PlanetLayer layer = Territory.LayerOf(tile);
                if (layer == null || caravan.Tile.tileId != tile.tileId || Territory.LayerOf(caravan.Tile) != layer) return;
                __state = CurrentAttempt = new Attempt(world, __instance, life, owner, negotiator, caravan, tracker, tile, layer);
            }
            catch (Exception e) { LWLog.ErrorOnce("trade memory deal entry: " + e, 0x4c57a211); }
        }

        internal static void Finalizer(TradeDeal __instance, Attempt __state, bool __runOriginal, bool __result,
            bool actuallyTraded, Exception __exception)
        {
            if (!UnityData.IsInMainThread || __state == null || __instance != __state.Deal || CurrentAttempt != __state) return;
            try
            {
                if (__exception != null || !__runOriginal || !__result || !actuallyTraded
                    || !__state.IsCurrent()) return;

                foreach (TradeMemoryReceipt receipt in __state.Receipts)
                {
                    if (!receipt.StillHeld()) continue;
                    __state.Life.LastTrade = __state.Memory;
                    break;
                }
            }
            catch (Exception e) { LWLog.ErrorOnce("trade memory deal exit: " + e, 0x4c57a212); }
            finally { CurrentAttempt = null; }
        }
    }

    // TransferNoSplit removes a whole stack from the row before calling the tracker. Keep the
    // exact source-side references while this vanilla row is resolving.
    [HarmonyPatch(typeof(Tradeable), nameof(Tradeable.ResolveTrade))]
    internal sealed class TradeMemoryRow
    {
        internal TradeMemoryDeal.Attempt Attempt;
        internal Tradeable Tradeable;
        internal TradeAction Action;
        internal HashSet<Thing> Items;
        internal int Index;
        internal bool Completed;

        internal bool MatchesEndpoint(Settlement_TraderTracker tracker, Pawn negotiator) =>
            Attempt.Row == this && tracker == Attempt.Tracker && negotiator == Attempt.Negotiator && Attempt.IsCurrent()
            && IsInDeal(Attempt, Tradeable, Index) && Tradeable.ActionToDo == Action;

        private static bool IsInDeal(TradeMemoryDeal.Attempt attempt, Tradeable row, int index) =>
            index < attempt.Deal.AllTradeables.Count && ReferenceEquals(attempt.Deal.AllTradeables[index], row);

        internal static void Prefix(Tradeable __instance, out TradeMemoryRow __state)
        {
            __state = null;
            try
            {
                if (TraceContext.Live == null || __instance == null
                    || TradeMemoryDeal.CurrentAttempt is not { } attempt || !attempt.IsCurrent()) return;
                if (attempt.Row != null)
                {
                    attempt.Invalidated = true;
                    return;
                }
                if (__instance.IsFavor || __instance.thingsColony == null || __instance.thingsTrader == null) return;
                TradeAction action = __instance.ActionToDo;
                if (action == TradeAction.None) return;
                List<Thing> items = action == TradeAction.PlayerSells ? __instance.thingsColony : __instance.thingsTrader;
                if (items.Count == 0 || __instance.IsCurrency) return;
                if (!attempt.RowIndices.TryGetValue(__instance, out int index) || !IsInDeal(attempt, __instance, index))
                    index = attempt.Deal.AllTradeables.FindIndex(row => ReferenceEquals(row, __instance));
                if (index < 0) return;
                __state = attempt.Row = new TradeMemoryRow
                {
                    Attempt = attempt, Tradeable = __instance, Index = index, Action = action,
                    Items = new HashSet<Thing>(items, ReferenceEqualityComparer.Instance)
                };
            }
            catch (Exception e) { LWLog.ErrorOnce("trade memory row entry: " + e, 0x4c57a213); }
        }

        internal static void Finalizer(TradeMemoryRow __state, bool __runOriginal, Exception __exception)
        {
            if (!UnityData.IsInMainThread || __state == null || __state.Attempt.Row != __state) return;
            TradeMemoryDeal.Attempt attempt = __state.Attempt;
            try
            {
                __state.Completed = __runOriginal && __exception == null && attempt.IsCurrent();
            }
            catch (Exception e) { LWLog.ErrorOnce("trade memory row exit: " + e, 0x4c57a214); }
            finally { attempt.Row = null; }
        }
    }

    [HarmonyPatch]
    internal sealed class TradeMemoryReceipt
    {
        internal TradeMemoryRow Row;
        internal Thing Stack;
        internal int Count;
        internal ThingOwner Source;
        private bool received;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.GiveSoldThingToTrader));
            yield return AccessTools.Method(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.GiveSoldThingToPlayer));
        }

        internal static void Prefix(Settlement_TraderTracker __instance, MethodBase __originalMethod,
            Thing toGive, int countToGive, Pawn playerNegotiator, out TradeMemoryReceipt __state)
        {
            __state = null;
            try
            {
                if (TraceContext.Live == null || __instance == null || toGive == null || toGive.Destroyed || toGive.Spawned
                    || toGive is Pawn || toGive.def == ThingDefOf.Silver || countToGive <= 0 || countToGive != toGive.stackCount
                    || TradeMemoryDeal.CurrentAttempt?.Row is not { } row || !row.MatchesEndpoint(__instance, playerNegotiator)) return;

                TradeAction direction = __originalMethod?.Name switch
                {
                    nameof(Settlement_TraderTracker.GiveSoldThingToTrader) => TradeAction.PlayerSells,
                    nameof(Settlement_TraderTracker.GiveSoldThingToPlayer) => TradeAction.PlayerBuys,
                    _ => TradeAction.None
                };
                if (row.Action != direction || !row.Items.Contains(toGive)) return;
                ThingOwner source = direction == TradeAction.PlayerSells
                    ? CaravanInventory(row.Attempt, toGive)
                    : TraderStock(__instance);
                if (source == null || source != toGive.holdingOwner || !ContainsStack(source, toGive)) return;
                __state = new TradeMemoryReceipt { Row = row, Stack = toGive, Count = countToGive, Source = source };
            }
            catch (Exception e) { LWLog.ErrorOnce("trade memory receipt entry: " + e, 0x4c57a215); }
        }

        internal static void Postfix(Settlement_TraderTracker __instance, Thing toGive, int countToGive,
            Pawn playerNegotiator, TradeMemoryReceipt __state, bool __runOriginal)
        {
            try
            {
                if (TraceContext.Live == null || !__runOriginal || __state == null || __state.received
                    || toGive != __state.Stack || countToGive != __state.Count
                    || !__state.Row.MatchesEndpoint(__instance, playerNegotiator)
                    || !__state.IntactIn(__state.ReceivingOwner())) return;
                __state.received = true;
                __state.Row.Attempt.Receipts.Add(__state);
            }
            catch (Exception e) { LWLog.ErrorOnce("trade memory receipt exit: " + e, 0x4c57a216); }
        }

        // A later animal sale can move a purchase intact into another inventory in this caravan.
        internal bool StillHeld() => received && Row.Completed && IntactIn(ReceivingOwner());

        private bool IntactIn(ThingOwner held) => held != null && held != Source && !Stack.Destroyed && !Stack.Spawned
            && Stack.stackCount == Count && Stack.holdingOwner == held && ContainsStack(held, Stack) && !ContainsStack(Source, Stack);

        private ThingOwner ReceivingOwner() => Row.Action == TradeAction.PlayerSells
            ? TraderStock(Row.Attempt.Tracker)
            : CaravanInventory(Row.Attempt, Stack);

        private static ThingOwner TraderStock(Settlement_TraderTracker tracker) =>
            tracker.GetDirectlyHeldThings() is { } stock && stock.Owner == tracker ? stock : null;

        private static ThingOwner CaravanInventory(TradeMemoryDeal.Attempt attempt, Thing item)
        {
            return item.holdingOwner is { Owner: Pawn_InventoryTracker inventory } owner && owner == inventory.innerContainer
                && inventory.pawn is { } pawn && pawn.inventory == inventory && attempt.Caravan.ContainsPawn(pawn) ? owner : null;
        }

        // ThingOwner.Contains checks the back-reference. Verify the exact reference in the contents too.
        private static bool ContainsStack(ThingOwner owner, Thing stack) => owner.Count > 0
            && (ReferenceEquals(owner[owner.Count - 1], stack) || owner.IndexOf(stack) >= 0);
    }
}
