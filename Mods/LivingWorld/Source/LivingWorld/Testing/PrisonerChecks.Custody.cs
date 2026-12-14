using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class PrisonerChecks
    {
        private static readonly List<Action> custodyReloadChecks = new();

        private static void CustodyAfterReload()
        {
            foreach (Action check in custodyReloadChecks) check();
            custodyReloadChecks.Clear();
        }

        private sealed partial class CustodyFixture
        {
            private static Action<ThingOwner, Thing> stockAdded;
            private static Action<ThingOwner, Thing> addingStock;
            private static Action<WorldObject> addingWorldObject;
            private static Action<Map> deinitFault;

            private static void AfterStockAdd(ThingOwner __instance, Thing item) => stockAdded?.Invoke(__instance, item);
            private static void BeforeStockAdd(ThingOwner __instance, Thing item) => addingStock?.Invoke(__instance, item);
            private static void BeforeWorldObjectAdd(WorldObject o) => addingWorldObject?.Invoke(o);
            private static bool SkipFixtureDeinit(Map map) => deinitFault == null || map.Parent != null;
            private static void AfterDeinit(Map map) => deinitFault?.Invoke(map);

            private int DeliveredSilver => SilverStacks().Sum(t => t.stackCount) - silverBefore.Values.Sum();
            private Action<CustodyFixture> verifyReload;
            internal bool AwaitingReload { get; private set; }

            internal void RetainForReload(string name)
            {
                Require(verifyReload != null, "fixture did not schedule a reload check");
                int partyId = Party.ID;
                int mapId = Map.uniqueID;
                int[] pawnIds = pawns.Select(p => p.thingIDNumber).ToArray();
                var caravanIds = Find.WorldObjects.Caravans.Where(c => !priorCaravans.Contains(c)).Select(c => c.ID).ToHashSet();
                Dictionary<int, int> silverCounts = silverBefore?.ToDictionary(kv => kv.Key.thingIDNumber, kv => kv.Value);
                custodyReloadChecks.Add(() =>
                {
                    CustodyFixture loaded = null;
                    string failed = null;
                    try
                    {
                        Map map = Find.Maps.Single(m => m.uniqueID == mapId);
                        loaded = new CustodyFixture(map, (Settlement)map.Parent, road, cell);
                        loaded.priorCaravans.RemoveWhere(c => caravanIds.Contains(c.ID));
                        loaded.Party = Find.WorldObjects.AllWorldObjects.OfType<WorldParty>().SingleOrDefault(p => p.ID == partyId);
                        if (loaded.Party != null) loaded.parties.Add(loaded.Party);
                        loaded.pawns.AddRange(Find.WorldPawns.AllPawnsAliveOrDead.Concat(map.mapPawns.AllPawnsSpawned)
                            .Concat(loaded.Party?.Passengers ?? Enumerable.Empty<Pawn>()).Distinct()
                            .Where(p => pawnIds.Contains(p.thingIDNumber)));
                        if (silverCounts != null)
                            loaded.silverBefore = loaded.SilverStacks().Where(t => silverCounts.ContainsKey(t.thingIDNumber))
                                .ToDictionary(t => t, t => silverCounts[t.thingIDNumber]);
                        Require(Hits == ExpectedHits && Witnessed, $"expected {ExpectedHits} exact boundary hits");
                        verifyReload(loaded);
                    }
                    catch (Exception ex) { failed = ex.Message; }
                    finally
                    {
                        try { loaded?.Cleanup(); }
                        catch (Exception ex) { failed = $"{failed} cleanup: {ex}"; }
                    }
                    if (failed != null) problems.Add($"custody {name}: {failed.Trim()}");
                    Log.Message($"[LivingWorld:test] custody {name} {(failed == null ? "PASS" : "FAIL")} (hits={Hits}, exact={Witnessed}, reloaded) {failed?.Trim()}");
                });
                AwaitingReload = true;
            }

            internal void CheckPreparationNotification()
            {
                Pawn pawn = BoardPawn();
                Party.silver = 37;
                silverBefore = SilverStacks().ToDictionary(t => t, t => t.stackCount);
                Arm(pawn, WorldParty.CustodyBoundary.RemovalNotification,
                    () => !Find.WorldObjects.Contains(Party) && DeliveredSilver == 37 && OneOwner(pawn, Map.GetDirectlyHeldThings()),
                    () => pawn.DeSpawn(), matchPassenger: false);

                void Prepare() => Abroad.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
                Prepare();
                Require(Party.Spawned && RetryAt(Party) > Find.TickManager.TicksGame && OneOwner(pawn, Stock),
                    "A3 preparation did not retain the pawn and schedule recovery");
                Prepare();
                ThingOwner receiver = pawn.holdingOwner;
                Require(Party.Destroyed && DeliveredSilver == 37 && (OneOwner(pawn, null) || OneOwner(pawn, Map.GetDirectlyHeldThings())
                    || (IsFixtureCaravan(receiver?.Owner as Caravan) && OneOwner(pawn, receiver))),
                    "preparation orphaned the player pawn when its removal notification despawned it");
            }

            internal void CheckDurableArrivalRetry(bool rejectStock = false, bool rejectBothAdds = false)
            {
                Pawn first = BoardPawn();
                Pawn second = BoardPawn();
                var foreign = Find.FactionManager.AllFactionsListForReading.First(f => FactionState.IsSimulated(f));
                second.SetFaction(foreign);
                Party.Tile = Map.Tile;
                Party.phase = PartyPhase.Returning;
                Party.mission = (byte)EnvoyMission.PlayerMercenary;
                // The party is already home and does not need a slot in the global path budget.
                AccessTools.DeclaredField(typeof(WorldParty), "needsPath").SetValue(Party, false);
                bool throughReload = rejectStock || rejectBothAdds;
                PlanetTile blocked = rejectBothAdds
                    ? Enumerable.Range(0, Map.Tile.Layer.TilesCount).Select(id => new PlanetTile(id, Map.Tile.Layer))
                        .First(tile => !world.pathGrid.Passable(tile))
                    : PlanetTile.Invalid;
                ExpectedHits = throughReload ? 4 : 3;
                Arm(second, WorldParty.CustodyBoundary.BeforeWorldRegistration, () => !Find.WorldObjects.Contains(Party) && Unowned(second));
                stockAdded = (owner, item) =>
                {
                    if (!ReferenceEquals(owner, Stock) || !ReferenceEquals(item, second)) return;
                    stockAdded = null;
                    Hits++;
                    Witnessed &= !Find.WorldObjects.Contains(Party) && In(second, owner) && OneOwner(first, Map.GetDirectlyHeldThings());
                    first.DeSpawn();
                };
                addingWorldObject = obj =>
                {
                    if (!ReferenceEquals(obj, Party)) return;
                    if (!rejectBothAdds || Hits == 3) addingWorldObject = null;
                    Hits++;
                    Witnessed &= !Find.WorldObjects.Contains(Party) && Unowned(first) && In(second, Stock);
                    if (rejectBothAdds && Hits == ExpectedHits) Party.Tile = blocked;
                    throw new InvalidOperationException("custody fixture rejected the source re-add");
                };
                if (rejectStock)
                    addingStock = (owner, item) =>
                    {
                        if (!ReferenceEquals(owner, Stock) || !ReferenceEquals(item, first)) return;
                        addingStock = null;
                        Hits++;
                        Witnessed &= Find.WorldObjects.Contains(Party) && Unowned(first) && In(second, Stock);
                        throw new InvalidOperationException("custody fixture rejected the final stock insertion");
                    };

                var harmony = new Harmony("urekd.livingworld.test.custody-retry");
                bool durable;
                Exception escaped = null;
                int retryAt;
                try
                {
                    harmony.Patch(AccessTools.DeclaredMethod(typeof(ThingOwner), "NotifyAdded"),
                        postfix: new HarmonyMethod(typeof(CustodyFixture), nameof(AfterStockAdd)));
                    harmony.Patch(AccessTools.DeclaredMethod(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add)),
                        prefix: new HarmonyMethod(typeof(CustodyFixture), nameof(BeforeWorldObjectAdd)));
                    if (rejectStock)
                        harmony.Patch(AccessTools.DeclaredMethod(typeof(ThingOwner<Thing>), nameof(ThingOwner.TryAdd), new[] { typeof(Thing), typeof(bool) }),
                            prefix: new HarmonyMethod(typeof(CustodyFixture), nameof(BeforeStockAdd)));
                    var tick = AccessTools.DeclaredMethod(typeof(WorldParty), "TickInterval");
                    try { tick.Invoke(Party, new object[] { 15 }); }
                    catch (TargetInvocationException ex) when (throughReload) { escaped = ex.InnerException; }
                    retryAt = RetryAt(Party);
                    durable = throughReload ? DurableRetry(first, second, rejectBothAdds)
                        : Party.Spawned && WorldParty.All.Contains(Party) && OneOwner(first, Stock) && OneOwner(second, Stock);
                }
                finally
                {
                    stockAdded = null;
                    addingStock = null;
                    addingWorldObject = null;
                    CustodyFault = null;
                    harmony.UnpatchAll(harmony.Id);
                    if (!throughReload)
                    {
                        if (!Party.Destroyed && !Find.WorldObjects.Contains(Party)) Find.WorldObjects.Add(Party);
                        Party.Disband();
                    }
                }
                if (throughReload)
                {
                    int firstId = first.thingIDNumber;
                    int secondId = second.thingIDNumber;
                    int expectedRetryAt = Find.TickManager.TicksGame + GenDate.TicksPerHour;
                    bool playerAfterRescue = first.Faction == Faction.OfPlayer;
                    string factionAfterRescue = first.Faction?.Name ?? "none";
                    bool caravanAfterRescue = first.holdingOwner?.Owner is Caravan;
                    verifyReload = loaded =>
                    {
                        Pawn rescued = loaded.pawns.SingleOrDefault(p => p.thingIDNumber == firstId);
                        bool reloaded = loaded.DurableRetry(rescued, loaded.pawns.SingleOrDefault(p => p.thingIDNumber == secondId), rejectBothAdds);
                        int loadedRetryAt = RetryAt(loaded.Party);
                        Log.Message($"[LivingWorld:test] custody retry (stock rejection={rejectStock}) escaped={escaped?.Message ?? "none"}, durable={durable}, reloaded={reloaded}, retry={retryAt}/{loadedRetryAt}");
                        string factionAfterReload = rescued?.Faction?.Name ?? "none";
                        Log.Message($"[LivingWorld:test] custody retry (stock rejection={rejectStock}) colonist {firstId} faction after rescue={factionAfterRescue}, after reload={factionAfterReload}");
                        Require(playerAfterRescue && rescued?.Faction == Faction.OfPlayer,
                            $"rescued colonist lost the player faction (after rescue: {factionAfterRescue}, after reload: {factionAfterReload})");
                        Require(escaped == null && durable && reloaded
                            && (rejectBothAdds || retryAt == expectedRetryAt && loadedRetryAt == retryAt),
                            "interrupted removal did not give both passengers durable custody through reload");
                        Require(caravanAfterRescue == rejectStock && (rescued.holdingOwner?.Owner is Caravan) == rejectStock,
                            "rescued colonist did not have the expected emergency owner through reload");
                    };
                    return;
                }
                Require(retryAt == Find.TickManager.TicksGame + GenDate.TicksPerHour && durable,
                    "arrival deferred without both exact pawns in stock of a registered party");
            }

            private static int RetryAt(WorldParty party) => party == null ? -1
                : (int)AccessTools.DeclaredField(typeof(WorldParty), "retryRemovalAt").GetValue(party);

            private bool DurableRetry(Pawn first, Pawn second, bool rejectBothAdds)
            {
                bool Kept(Pawn pawn) => pawn != null && OneOwner(pawn, null) && Find.WorldPawns.ForcefullyKeptPawns.Contains(pawn);
                bool CaravanOwns(Pawn pawn) => pawn?.holdingOwner?.Owner is Caravan caravan && caravan.Tile == Map.Tile
                    && caravan.Faction == Faction.OfPlayer && Find.WorldObjects.Contains(caravan) && OneOwner(pawn, pawn.holdingOwner);
                bool registered = Party?.Spawned == true && WorldParty.All.Contains(Party);
                return (Kept(first) || CaravanOwns(first))
                    && (rejectBothAdds ? !registered && Kept(second) : registered && second != null && OneOwner(second, Stock));
            }

            internal void CheckFailedMapRemoval()
            {
                var map = new Map();
                var liveMap = AccessTools.DeclaredMethod(typeof(WorldParty), "LiveMap");
                bool IsLive() => (bool)liveMap.Invoke(null, new object[] { world, map });
                var failure = new InvalidOperationException("custody fixture interrupted map deinit");
                var harmony = new Harmony("urekd.livingworld.test.custody-map-removal");
                var deinit = AccessTools.DeclaredMethod(typeof(MapDeiniter), nameof(MapDeiniter.Deinit));
                Exception observed = null;
                Find.Maps.Add(map);
                try
                {
                    Require(IsLive(), "fixture map was unavailable before removal");
                    deinitFault = current =>
                    {
                        if (!ReferenceEquals(current, map)) return;
                        Hits++;
                        Witnessed = Find.Maps.Contains(map) && !IsLive();
                        throw failure;
                    };
                    harmony.Patch(deinit, prefix: new HarmonyMethod(typeof(CustodyFixture), nameof(SkipFixtureDeinit)),
                        postfix: new HarmonyMethod(typeof(CustodyFixture), nameof(AfterDeinit)));
                    try { Current.Game.DeinitAndRemoveMap(map, notifyPlayer: false); }
                    catch (Exception ex) { observed = ex; }
                    Require(ReferenceEquals(observed, failure) && Find.Maps.Contains(map) && IsLive(),
                        "failed deinit left the still-registered map marked unavailable");
                }
                finally
                {
                    deinitFault = null;
                    harmony.UnpatchAll(harmony.Id);
                    Find.Maps.Remove(map);
                }
            }

            private void AtRetry(WorldParty party, Action action)
            {
                int now = Find.TickManager.TicksGame;
                Require(RetryAt(party) == now + GenDate.TicksPerHour, "A3 no hourly retry after interrupted payout");
                try
                {
                    Find.TickManager.DebugSetTicksGame(RetryAt(party));
                    action();
                }
                finally { Find.TickManager.DebugSetTicksGame(now); }
            }

            internal void CheckFailedCaravan()
            {
                Pawn pawn = BoardPawn();
                Arm(pawn, WorldParty.CustodyBoundary.BeforeCaravanInsert, () => Unowned(pawn));
                Party.Disband();
                Require(Party.Spawned && OneOwner(pawn, Stock) && pawn.Faction == Faction.OfPlayer
                    && !Find.WorldObjects.Caravans.Any(IsFixtureCaravan), "A3 failed stage did not restore its passenger");
                int id = pawn.thingIDNumber;
                verifyReload = loaded =>
                {
                    Pawn rider = loaded.pawns.Single(p => p.thingIDNumber == id);
                    int letters = Find.LetterStack.LettersListForReading.Count;
                    loaded.AtRetry(loaded.Party, () => loaded.Party.StepForTest());
                    Require(loaded.Party.Destroyed && loaded.IsFixtureCaravan(rider.holdingOwner?.Owner as Caravan)
                        && loaded.OneOwner(rider, rider.holdingOwner) && Find.LetterStack.LettersListForReading.Count == letters + 1,
                        "A3 expected one caravan and one letter after reload");
                };
            }

            internal void CheckCaravanPayment()
            {
                var unavailable = Traverse.Create(typeof(WorldParty)).Field("deinitializingMaps").GetValue<HashSet<Map>>();
                var maps = Find.Maps.Where(m => m.IsPlayerHome && unavailable.Add(m)).ToList();
                var harmony = new Harmony("urekd.livingworld.test.caravan-payment");
                try
                {
                    Party.phase = PartyPhase.Returning;
                    Party.silver = ThingDefOf.Silver.stackLimit + 37;
                    int pay = (int)Party.silver;
                    if (!Party.HasReceiver)
                    {
                        Party.Disband();
                        Require(Party.Spawned && Party.silver == pay, "no-home balance lost");
                    }
                    foreach (var m in maps) unavailable.Remove(m);
                    var rider = BoardPawn();
                    foreach (var m in maps) unavailable.Add(m);
                    Party.ReleaseToWorld();
                    var inventory = rider.inventory.innerContainer;
                    int initial = inventory.TotalStackCountOfDef(ThingDefOf.Silver);
                    int Received() => inventory.TotalStackCountOfDef(ThingDefOf.Silver) - initial;
                    var fault = new InvalidOperationException("interrupted inventory callback");
                    stockAdded = (owner, item) =>
                    {
                        if (owner != inventory || item.def != ThingDefOf.Silver) return;
                        stockAdded = null;
                        Hits++;
                        Witnessed = owner.Contains(item) && Party.silver == pay;
                        Party.Disband();
                        throw fault;
                    };
                    harmony.Patch(AccessTools.DeclaredMethod(typeof(ThingOwner), "NotifyAdded"),
                        postfix: new HarmonyMethod(typeof(CustodyFixture), nameof(AfterStockAdd)));
                    Exception seen = null;
                    try { Party.Disband(); }
                    catch (Exception ex) { seen = ex; }
                    Require(seen == fault && Party.Spawned && Party.silver == 37 && Received() == pay - 37,
                        $"reentrant caravan receipt {Received()}/{pay}, pending={Party.silver}, hits={Hits}");
                    AtRetry(Party, () => Party.StepForTest());
                    Require(Party.Destroyed && Received() == pay, $"caravan retry received {Received()}/{pay}");
                }
                finally
                {
                    stockAdded = null;
                    harmony.UnpatchAll(harmony.Id);
                    foreach (var m in maps) unavailable.Remove(m);
                }
            }

            internal void CheckInterruptedSilverPlacement()
            {
                Pawn pawn = BoardPawn();
                Party.Tile = Map.Tile;
                Party.phase = PartyPhase.Returning;
                Party.mission = (byte)EnvoyMission.PlayerMercenary;
                silverBefore = SilverStacks().ToDictionary(t => t, t => t.stackCount);
                int stackLimit = ThingDefOf.Silver.stackLimit;
                int mergeCapacity = silverBefore.Values.Sum(count => Math.Max(0, stackLimit - count));
                int pay = mergeCapacity + stackLimit * 2 + 37;
                Party.silver = pay;
                var fault = new InvalidOperationException("custody fixture interrupted a visible silver stack");
                var arrive = AccessTools.DeclaredMethod(typeof(WorldParty), "Arrive");
                void AfterSpawn(Thing stack)
                {
                    if (stack.def != ThingDefOf.Silver) return;
                    Hits++;
                    Witnessed = stack.Map == Map && SilverStacks().Any(t => ReferenceEquals(t, stack))
                        && Map.GetDirectlyHeldThings().Any(t => ReferenceEquals(t, stack));
                    if (Hits == 1) Party.Disband(); // synchronous receiver callback before the outer deduction
                    throw fault;
                }

                Exception observed = null;
                Map.events.ThingSpawned += AfterSpawn;
                try { arrive.Invoke(Party, null); }
                catch (TargetInvocationException ex) { observed = ex.InnerException; }
                finally { Map.events.ThingSpawned -= AfterSpawn; }
                Require(ReferenceEquals(observed, fault), $"silver placement did not propagate the injected exception (paid {DeliveredSilver} of {pay}, balance {Party.silver})");
                int committed = DeliveredSilver;
                float unpaid = Party.silver;
                AtRetry(Party, () => arrive.Invoke(Party, null));
                Log.Message($"[LivingWorld:test] custody silver placement committed={committed} unpaid={unpaid} final={DeliveredSilver} contract={pay}");
                Require(committed > 0 && committed < pay && unpaid == pay - committed && DeliveredSilver == pay
                    && Party.Destroyed && OneOwner(pawn, Map.GetDirectlyHeldThings()),
                    "arrival failed to keep only the unpaid balance and pay the contract once");
            }

            internal void CheckSilverListerInterruption()
            {
                Pawn pawn = BoardPawn();
                Party.Tile = Map.Tile;
                Party.phase = PartyPhase.Returning;
                Party.mission = (byte)EnvoyMission.PlayerMercenary;
                silverBefore = SilverStacks().ToDictionary(t => t, t => t.stackCount);
                int stackLimit = ThingDefOf.Silver.stackLimit;
                int pay = silverBefore.Values.Sum(count => Math.Max(0, stackLimit - count)) + stackLimit * 2 + 37;
                Party.silver = pay;
                int stackId = -1;
                var fault = new InvalidOperationException("custody fixture interrupted a silver stack in the map lister");
                var arrive = AccessTools.DeclaredMethod(typeof(WorldParty), "Arrive");
                void OnAdded(Thing stack)
                {
                    if (stack.def != ThingDefOf.Silver) return;
                    Hits++;
                    stackId = stack.thingIDNumber;
                    Witnessed = stack.Map == Map && Map.listerThings.AllThings.Any(t => ReferenceEquals(t, stack))
                        && !Map.thingGrid.ThingsListAtFast(stack.Position).Any(t => ReferenceEquals(t, stack));
                    throw fault;
                }

                Exception observed = null;
                Map.thingListChangedCallbacks.onThingAdded += OnAdded;
                try { arrive.Invoke(Party, null); }
                catch (TargetInvocationException ex) { observed = ex.InnerException; }
                finally { Map.thingListChangedCallbacks.onThingAdded -= OnAdded; }
                Require(ReferenceEquals(observed, fault), "silver placement did not propagate the lister fault");
                int committed = DeliveredSilver;
                float unpaid = Party.silver;
                int pawnId = pawn.thingIDNumber;
                verifyReload = loaded =>
                {
                    Require(loaded.Party != null, "the interrupted payout party did not reload");
                    Thing stack = loaded.SilverStacks().SingleOrDefault(t => t.thingIDNumber == stackId);
                    bool restored = stack?.Map == loaded.Map && loaded.Map.thingGrid.ThingsListAtFast(stack.Position).Contains(stack);
                    int reloadedSilver = loaded.DeliveredSilver;
                    float reloadedBalance = loaded.Party.silver;
                    AtRetry(loaded.Party, () => arrive.Invoke(loaded.Party, null));
                    Pawn returned = loaded.pawns.Single(p => p.thingIDNumber == pawnId);
                    Log.Message($"[LivingWorld:test] custody silver lister committed={committed}, unpaid={unpaid}, reloaded={reloadedSilver}/{reloadedBalance}, final={loaded.DeliveredSilver}, contract={pay}");
                    Require(restored && committed > 0 && committed < pay && unpaid == pay - committed
                        && reloadedSilver == committed && reloadedBalance == unpaid && loaded.DeliveredSilver == pay
                        && loaded.Party.Destroyed && loaded.OneOwner(returned, loaded.Map.GetDirectlyHeldThings()),
                        "the lister-saved silver was not counted exactly once across reload");
                };
            }
        }
    }
}
