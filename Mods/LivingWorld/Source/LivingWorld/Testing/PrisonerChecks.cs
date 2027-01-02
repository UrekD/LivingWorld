using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Plan "prisoners": three captives of a hostile faction — one ransomed, one dies in captivity, one set free.</summary>
    public static partial class PrisonerChecks
    {
        private static readonly List<string> problems = new List<string>();
        private static bool custodyCleanupFailed;
        internal static Action<WorldParty, Pawn, WorldParty.CustodyBoundary> CustodyFault { get; private set; }

        private static void FixtureSkip(string check, string reason)
        {
            string result = $"{check} SKIP {reason}";
            Log.Message("[LivingWorld:test] " + result);
            problems.Add(result);
        }

        public static void Register()
        {
            if (AutoTest.Plan != "prisoners") return;
            AutoTest.OnBegin.Add(() => CustodyChecks(saving: false));
            AutoTest.OnBegin.Add(Run);
            // First: generating the custody colonists recomputes the player's primary ideology, so WorldChecks snapshots after.
            AutoTest.BeforeSave.InsertRange(0, new Action[]
            {
                () =>
                {
                    if (custodyCleanupFailed) throw new InvalidOperationException("Custody fixture cleanup was incomplete. Halfway save refused.");
                },
                HostageBeforeSave, AbroadBeforeSave, BountyBeforeSave, WarDeadBeforeSave,
                () => CustodyChecks(saving: true)
            });
            AutoTest.AfterReload.Add(HostageAfterReload);
            AutoTest.AfterReload.Add(AbroadAfterReload);
            AutoTest.AfterReload.Add(BountyAfterReload);
            AutoTest.AfterReload.Add(WarDeadAfterReload);
            AutoTest.AfterReload.Add(CustodyAfterReload);
            AutoTest.Checks.Add(() => problems);
        }

        private static void CustodyChecks(bool saving)
        {
            (string name, System.Action<CustodyFixture> run)[] cases = saving ?
            [
                ("A3-caravan-reload", x => x.CheckFailedCaravan()),
                ("retry-stock-rejected", x => x.CheckDurableArrivalRetry(rejectStock: true)),
                ("retry-registration-rejected", x => x.CheckDurableArrivalRetry(rejectBothAdds: true)),
                ("silver-lister-interrupted", x => x.CheckSilverListerInterruption())
            ] :
            [
                ("board-gap", x =>
                {
                    Pawn pawn = x.SpawnPawn();
                    IntVec3 cell = pawn.Position;
                    x.Arm(pawn, WorldParty.CustodyBoundary.BoardDespawned, () => x.Unowned(pawn));
                    x.Require(!x.Party.Board(pawn), "boarding succeeded after the interruption");
                    x.Require(pawn.Map == x.Map && pawn.Position == cell && x.OneOwner(pawn, x.Map.GetDirectlyHeldThings()), "departure cell did not regain custody");
                }),
                ("board-foreign", x =>
                {
                    Pawn pawn = x.SpawnPawn();
                    ThingOwner foreign = x.SpawnPawn().carryTracker.GetDirectlyHeldThings();
                    WorldParty other = x.Launch();
                    x.Arm(pawn, WorldParty.CustodyBoundary.BoardDespawned, () => x.Unowned(pawn), () =>
                    {
                        x.Require(!other.Board(pawn), "another party reentered boarding for the same pawn");
                        x.Require(foreign.TryAdd(pawn), "the live carrier did not take custody");
                    });
                    x.Require(!x.Party.Board(pawn) && x.OneOwner(pawn, foreign), "boarding disturbed the live carrier's custody");
                    x.Require(!x.Stock.Any() && !other.Passengers.Any(), "boarding left a partial party");
                }),
                ("board-committed", x =>
                {
                    Pawn pawn = x.SpawnPawn();
                    x.Arm(pawn, WorldParty.CustodyBoundary.BoardInserted, () => x.OneOwner(pawn, x.Stock));
                    x.Require(x.Party.Board(pawn) && x.OneOwner(pawn, x.Stock), "committed boarding did not return true with the exact pawn in stock");
                }),
                ("disembark-retry", x =>
                {
                    Pawn earlier = x.BoardPawn();
                    Pawn pawn = x.BoardPawn();
                    x.Arm(pawn, WorldParty.CustodyBoundary.DisembarkRemoved,
                        () => x.Unowned(pawn) && x.OneOwner(earlier, x.Map.GetDirectlyHeldThings()));
                    var arrived = x.Party.Disembark(x.Map);
                    x.Require(arrived.SequenceEqual(new[] { earlier }) && x.OneOwner(earlier, x.Map.GetDirectlyHeldThings()) && x.OneOwner(pawn, x.Stock),
                        "interrupted return lost the earlier arrival or the retained passenger");
                    x.Require(x.Party.Disembark(x.Map).SequenceEqual(new[] { pawn }) && x.OneOwner(pawn, x.Map.GetDirectlyHeldThings()) && !x.Stock.Any(),
                        "retry did not return the retained passenger exactly once");
                }),
                ("caravan-insertion", x =>
                {
                    Pawn pawn = x.BoardPawn();
                    Caravan stage = null;
                    x.Arm(pawn, WorldParty.CustodyBoundary.CaravanInserted, () =>
                    {
                        stage = pawn.holdingOwner?.Owner as Caravan;
                        return x.IsFixtureCaravan(stage) && x.OneOwner(pawn, stage.GetDirectlyHeldThings(), incompleteCaravan: true);
                    });
                    x.Party.ReleaseToWorld();
                    x.Require(x.IsFixtureCaravan(stage) && x.OneOwner(pawn, stage.GetDirectlyHeldThings()) && Find.WorldPawns.Contains(pawn)
                        && !x.Stock.Any(), "the registered caravan and its pawn reference were not completed");
                }),
                ("world-fallback", x =>
                {
                    Pawn pawn = x.BoardPawn();
                    Caravan stage = null;
                    x.Arm(pawn, WorldParty.CustodyBoundary.BeforeCaravanInsert, () =>
                    {
                        stage = Find.WorldObjects.Caravans.SingleOrDefault(x.IsFixtureCaravan);
                        return stage != null && !stage.PawnsListForReading.Any() && x.Unowned(pawn);
                    });
                    x.Party.originId = -1;
                    x.Party.TurnBack();
                    x.Require(stage.Destroyed && !Find.WorldObjects.Contains(stage) && x.Party.Spawned && x.OneOwner(pawn, x.Stock)
                        && pawn.Faction == Faction.OfPlayer, "A3 originless return lost player custody after failed insertion");
                    x.Party.Disband();
                    x.Require(x.Party.Destroyed && x.IsFixtureCaravan(pawn.holdingOwner?.Owner as Caravan), "A3 retry failed");
                }),
                ("corpse-retry", x =>
                {
                    Pawn pawn = x.BoardPawn();
                    // Build the vanilla corpse state without running funeral, mood, or death-letter callbacks.
                    x.Require(x.Stock.Remove(pawn), "could not remove the fixture pawn to create its corpse");
                    pawn.health.SetDead();
                    Corpse corpse = pawn.MakeCorpse(null, null);
                    x.Corpses.Add(corpse);
                    x.Require(corpse != null && x.Stock.TryAdd(corpse, canMergeWithExistingStacks: false), "could not place the fixture corpse in party stock");
                    pawn.Destroy(DestroyMode.KillFinalize);
                    x.Require(pawn.Dead && pawn.Destroyed && !pawn.Discarded && x.Stock.Any(t => ReferenceEquals(t, corpse))
                        && x.In(pawn, corpse.GetDirectlyHeldThings()), "fixture death did not leave the exact dead pawn in its corpse");
                    x.Require(Find.WorldPawns.Contains(pawn), "vanilla dead pawn registry precondition");
                    x.Arm(pawn, WorldParty.CustodyBoundary.DisembarkRemoved,
                        () => corpse.InnerPawn == pawn && !x.Stock.Contains(corpse) && !corpse.Spawned);
                    x.Party.RecoverPassengers(x.Map);
                    x.Require(x.Party.Spawned && !corpse.Destroyed && corpse.InnerPawn == pawn && x.Stock.Contains(corpse),
                        "interrupted map handoff did not retain the intact corpse");
                    x.Party.RecoverPassengers(x.Map);
                    x.Require(x.Party.Destroyed && corpse.Map == x.Map && corpse.InnerPawn == pawn && Find.WorldPawns.Contains(pawn),
                        "retry did not return the same body to the player");
                }),
                ("removal-notification", x =>
                {
                    Pawn pawn = x.BoardPawn();
                    x.Arm(pawn, WorldParty.CustodyBoundary.RemovalNotification,
                        () => !Find.WorldObjects.Contains(x.Party) && x.IsFixtureCaravan(pawn.holdingOwner?.Owner as Caravan)
                            && x.OneOwner(pawn, pawn.holdingOwner));
                    Find.WorldObjects.Remove(x.Party);
                    ThingOwner owner = pawn.holdingOwner;
                    x.Require(x.IsFixtureCaravan(owner?.Owner as Caravan) && Find.WorldPawns.Contains(pawn) && x.OneOwner(pawn, owner)
                        && !x.Stock.Any() && !Find.WorldObjects.Contains(x.Party) && !WorldParty.All.Contains(x.Party),
                        "notification failure blocked passenger rescue or left the party registered");
                }),
                ("disband-notification", x =>
                {
                    Pawn pawn = x.BoardPawn();
                    x.Party.Tile = x.Map.Tile;
                    x.Arm(pawn, WorldParty.CustodyBoundary.RemovalNotification,
                        () => !Find.WorldObjects.Contains(x.Party) && x.OneOwner(pawn, x.Map.GetDirectlyHeldThings()),
                        () => pawn.DeSpawn(), matchPassenger: false);
                    x.Party.Disband();
                    x.Require(x.Party.Spawned && x.OneOwner(pawn, x.Stock), "A3 disband did not defer");
                    x.Party.Disband();
                    x.Require(x.Party.Destroyed && (x.OneOwner(pawn, null) || x.OneOwner(pawn, x.Map.GetDirectlyHeldThings())),
                        "disband removed the party and orphaned the evacuated passenger");
                }),
                ("arrival-pay-once", x => x.CheckArrivalPayOnce()),
                ("removal-retry", x => x.CheckRemovalRetry(() => Find.WorldObjects.Remove(x.Party))),
                ("preparation-retry", x => x.CheckRemovalRetry(() => Abroad.RecoverPassengers(x.Party), true)),
                ("preparation-notification", x => x.CheckPreparationNotification()),
                ("durable-arrival-retry", x => x.CheckDurableArrivalRetry()),
                ("failed-map-removal", x => x.CheckFailedMapRemoval()),
                ("caravan-payment-reentry", x => x.CheckCaravanPayment()),
                ("interrupted-silver-placement", x => x.CheckInterruptedSilverPlacement())
            ];
            foreach (var (name, run) in cases)
            {
                Map map = Neighbourhood.Home;
                Faction player = Faction.OfPlayer;
                PlanetTile road = Find.WorldObjects.Settlements.Select(t => t.Tile).FirstOrDefault(t => t != map?.Tile
                    && Invitations.TrySurfaceTile(t, out _) && t.LayerDef.canFormCaravans && Find.World.pathGrid.Passable(t), PlanetTile.Invalid);
                if (map?.Parent is not Settlement home || !Invitations.GoodHome(map) || player == null || !road.Valid
                    || LWPartyDefOf.LW_Envoy == null || !CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell))
                {
                    if (saving) problems.Add($"custody {name}: no valid home or road for the save fixture");
                    Log.Message($"[LivingWorld:test] custody {name} SKIP (needs a registered player settlement map, a standable cell, the envoy def, and a passable off-home surface tile)");
                    continue;
                }
                var fixture = new CustodyFixture(map, home, road, cell);
                string failed = null;
                Rand.PushState();
                try
                {
                    fixture.Party = fixture.Launch();
                    run(fixture);
                    if (saving) fixture.RetainForReload(name);
                }
                catch (System.Exception ex) { failed = $"{ex.Message} ({ex.TargetSite?.DeclaringType?.Name}.{ex.TargetSite?.Name})"; }
                finally
                {
                    try { if (!fixture.AwaitingReload) fixture.Cleanup(); }
                    catch (System.Exception ex)
                    {
                        custodyCleanupFailed = true;
                        failed = $"{failed} cleanup: {ex}";
                    }
                    finally { Rand.PopState(); }
                }
                if (fixture.AwaitingReload) continue;
                if (fixture.Hits != fixture.ExpectedHits || !fixture.Witnessed)
                    failed = $"{failed} expected {fixture.ExpectedHits} exact boundary hits";
                if (failed != null) problems.Add($"custody {name}: {failed.Trim()}");
                Log.Message($"[LivingWorld:test] custody {name} {(failed == null ? "PASS" : "FAIL")} (hits={fixture.Hits}, exact={fixture.Witnessed}) {failed?.Trim()}");
            }
        }

        private sealed partial class CustodyFixture
        {
            internal readonly Map Map;
            private readonly Settlement home;
            private readonly PlanetTile road;
            private readonly IntVec3 cell;
            private readonly World world = Find.World;
            private readonly bool gameEnding = Find.GameEnder.gameEnding;
            private readonly HashSet<Caravan> priorCaravans = Find.WorldObjects.Caravans.ToHashSet();
            private readonly HashSet<Letter> priorLetters = CurrentLetters().ToHashSet();
            private readonly List<Pawn> pawns = new();
            private readonly List<WorldParty> parties = new();
            internal readonly List<Corpse> Corpses = new();
            private Dictionary<Thing, int> silverBefore;
            private System.Exception injected;
            internal WorldParty Party;
            internal int Hits;
            internal int ExpectedHits = 1;
            internal bool Witnessed;
            internal ThingOwner Stock => Party.GetDirectlyHeldThings();

            internal CustodyFixture(Map map, Settlement home, PlanetTile road, IntVec3 cell)
            {
                Map = map;
                this.home = home;
                this.road = road;
                this.cell = cell;
            }

            internal WorldParty Launch()
            {
                WorldParty party = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, home, null);
                parties.Add(party);
                party.Tile = road;
                Require(Find.WorldObjects.Contains(party) && WorldParty.All.Contains(party), "fixture party was not registered");
                return party;
            }

            internal Pawn SpawnPawn()
            {
                var request = new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, PawnGenerationContext.NonPlayer,
                    forceGenerateNewPawn: true, canGeneratePawnRelations: false);
                Pawn pawn = PawnGenerator.GeneratePawn(request);
                pawns.Add(pawn);
                GenSpawn.Spawn(pawn, cell, Map);
                Require(pawn.Faction == Faction.OfPlayer && !pawn.Dead && OneOwner(pawn, Map.GetDirectlyHeldThings()), "fixture pawn did not spawn as a living colonist");
                return pawn;
            }

            internal Pawn BoardPawn()
            {
                Pawn pawn = SpawnPawn();
                Require(Party.Board(pawn) && OneOwner(pawn, Stock), "fixture passenger did not board");
                return pawn;
            }

            internal void Arm(Pawn pawn, WorldParty.CustodyBoundary boundary, System.Func<bool> witness,
                System.Action whenFired = null, bool matchPassenger = true)
            {
                injected = new System.InvalidOperationException($"custody fixture fault at {boundary}");
                CustodyFault = (party, observed, at) =>
                {
                    if (Find.World != world || !ReferenceEquals(party, Party)
                        || (matchPassenger && observed?.thingIDNumber != pawn.thingIDNumber) || at != boundary) return;
                    CustodyFault = null;
                    Hits++;
                    Witnessed = (!matchPassenger || ReferenceEquals(observed, pawn)) && witness();
                    whenFired?.Invoke();
                    throw injected;
                };
            }

            internal void CheckArrivalPayOnce()
            {
                Pawn pawn = BoardPawn();
                Party.Tile = Map.Tile;
                Party.phase = PartyPhase.Returning;
                Party.mission = (byte)EnvoyMission.PlayerMercenary;
                Party.silver = 237;
                silverBefore = SilverStacks().ToDictionary(t => t, t => t.stackCount);
                ExpectedHits = 2;
                int registry = 0;
                Witnessed = true;
                CustodyFault = (party, observed, at) =>
                {
                    if (Find.World != world || !ReferenceEquals(party, Party) || !ReferenceEquals(observed, pawn)) return;
                    if (at == WorldParty.CustodyBoundary.BeforeWorldRegistration) registry++;
                    if (at == WorldParty.CustodyBoundary.BeforeCaravanInsert)
                    {
                        Hits++;
                        Witnessed &= Unowned(pawn);
                    }
                    else if (at != WorldParty.CustodyBoundary.DisembarkRemoved && at != WorldParty.CustodyBoundary.BeforeCaravanInsert)
                        return;
                    throw new System.InvalidOperationException("custody fixture repeatedly rejected the returning mercenary");
                };
                var tick = HarmonyLib.AccessTools.DeclaredMethod(typeof(WorldParty), "TickInterval");
                int now = Find.TickManager.TicksGame;
                int escaped = 0;
                try
                {
                    foreach (int elapsed in new[] { 0, 15, 30, GenDate.TicksPerHour, GenDate.TicksPerHour + 15 })
                    {
                        Find.TickManager.DebugSetTicksGame(now + elapsed);
                        try { tick.Invoke(Party, new object[] { 15 }); }
                        catch (System.Reflection.TargetInvocationException) { escaped++; }
                    }
                    int paid = SilverStacks().Sum(t => t.stackCount) - silverBefore.Values.Sum();
                    Log.Message($"[LivingWorld:test] custody mercenary retry paid={paid} registry attempts={registry} failed inserts={Hits} escaped={escaped}");
                    Require(paid == 237 && registry == 0 && escaped == 0 && Hits == ExpectedHits && Party.Spawned && OneOwner(pawn, Stock),
                        "arrival reissued pay, retried too often, or lost its retained passenger");
                    CustodyFault = null;
                    Find.TickManager.DebugSetTicksGame(now + GenDate.TicksPerHour * 8);
                    tick.Invoke(Party, new object[] { 15 });
                    Require(Party.Destroyed && OneOwner(pawn, Map.GetDirectlyHeldThings())
                        && SilverStacks().Sum(t => t.stackCount) - silverBefore.Values.Sum() == 237, "recovery did not finish the once-paid arrival");
                }
                finally { Find.TickManager.DebugSetTicksGame(now); }
            }

            private IEnumerable<Thing> SilverStacks() => Map.listerThings.ThingsOfDef(ThingDefOf.Silver);

            internal bool IsFixtureCaravan(Caravan caravan) => caravan != null && !priorCaravans.Contains(caravan)
                && Find.WorldObjects.Contains(caravan) && caravan.Tile == road && caravan.Faction == Faction.OfPlayer;

            internal bool In(Pawn pawn, ThingOwner owner) => owner != null && ReferenceEquals(pawn.holdingOwner, owner)
                && owner.Count(t => t.thingIDNumber == pawn.thingIDNumber && ReferenceEquals(pawn, t)) == 1;

            internal bool Unowned(Pawn pawn) => !pawn.Spawned && pawn.holdingOwner == null && !Find.WorldPawns.Contains(pawn)
                && !Owners(pawn).Any();

            private IEnumerable<ThingOwner> Owners(Pawn pawn)
            {
                IEnumerable<ThingOwner> holders = Find.Maps.Select(m => m.GetDirectlyHeldThings())
                    .Concat(Find.WorldObjects.Caravans.Select(c => c.GetDirectlyHeldThings()))
                    .Concat(WorldParty.All.Concat(parties).Distinct().Select(p => p.GetDirectlyHeldThings()))
                    .Concat(pawns.Select(p => p.carryTracker.GetDirectlyHeldThings()))
                    .Concat(pawns.Select(p => p.Corpse?.GetDirectlyHeldThings()));
                return holders.Where(h => h != null).SelectMany(h => h.Where(t => t.thingIDNumber == pawn.thingIDNumber).Select(_ => h));
            }

            internal bool OneOwner(Pawn pawn, ThingOwner expected, bool incompleteCaravan = false)
            {
                Pawn[] entries = Find.WorldPawns.AllPawnsAliveOrDead.Where(p => p.thingIDNumber == pawn.thingIDNumber).ToArray();
                bool inRegistry = entries.Length == 1 && ReferenceEquals(entries[0], pawn);
                if (expected == null) return !pawn.Spawned && pawn.holdingOwner == null && !Owners(pawn).Any()
                    && inRegistry;
                return In(pawn, expected) && Owners(pawn).SequenceEqual(new[] { expected }) && (expected.Owner is Map) == pawn.Spawned
                    && (expected.Owner is Caravan && !incompleteCaravan ? inRegistry : entries.Length == 0);
            }

            internal void CheckRemovalRetry(System.Action remove, bool prepare = false)
            {
                Pawn pawn = BoardPawn();
                var foreign = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f));
                Require(foreign != null && !foreign.IsPlayer, "fixture needs a foreign faction");
                pawn.SetFaction(foreign);
                Arm(pawn, WorldParty.CustodyBoundary.BeforeWorldRegistration, () => Unowned(pawn));
                System.Exception failure = null;
                try { remove(); }
                catch (System.Exception ex) { failure = ex; }
                bool CausedByFault(System.Exception ex) => ReferenceEquals(ex, injected)
                    || (ex is System.AggregateException aggregate ? aggregate.InnerExceptions.Any(CausedByFault) : ex?.InnerException != null && CausedByFault(ex.InnerException));
                Require((prepare ? failure == null && RetryAt(Party) > Find.TickManager.TicksGame : failure != null && CausedByFault(failure)) && !Party.Destroyed && Find.WorldObjects.Contains(Party)
                    && WorldParty.All.Contains(Party) && OneOwner(pawn, Stock), "failed evacuation did not propagate its cause and restore a live retryable party");
                remove();
                Require(OneOwner(pawn, null) && !Stock.Any() && !Find.WorldObjects.Contains(Party) && !WorldParty.All.Contains(Party),
                    "retry did not evacuate the passenger and remove the party");
            }

            internal void Require(bool condition, string message)
            {
                if (!condition) throw new System.InvalidOperationException(message);
            }

            internal void Cleanup()
            {
                CustodyFault = null;
                var failures = new List<Exception>();
                void Clean(Action action)
                {
                    try { action(); }
                    catch (Exception ex) { failures.Add(ex); }
                }
                Caravan[] stages = Find.WorldObjects.Caravans.Where(c => !priorCaravans.Contains(c)).ToArray();
                bool emptyStage = stages.Any(c => !c.PawnsListForReading.Any());
                if (silverBefore != null)
                    foreach (Thing stack in SilverStacks().ToArray())
                        Clean(() =>
                        {
                            if (silverBefore.TryGetValue(stack, out int count)) stack.stackCount = count;
                            else stack.Destroy();
                        });
                foreach (Pawn pawn in pawns)
                {
                    Clean(() => { if (pawn.Corpse is Corpse corpse) Corpses.Add(corpse); });
                    Clean(() => { if (!pawn.Spawned) pawn.holdingOwner?.Remove(pawn); });
                    Clean(() => { if (!pawn.Destroyed) pawn.Destroy(); });
                    Clean(() => { if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn); });
                }
                foreach (Corpse corpse in Corpses.Where(c => c != null).Distinct())
                    Clean(() => { if (!corpse.Destroyed) corpse.Destroy(); });
                foreach (Caravan stage in stages)
                    Clean(() => { if (stage.Spawned) stage.Destroy(); });
                foreach (WorldParty party in parties)
                    Clean(() => { if (!party.Destroyed) party.Disband(); });
                foreach (Letter letter in CurrentLetters().Where(l => !priorLetters.Contains(l)).ToArray())
                {
                    Clean(() => { if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter); });
                    Clean(() => Find.Archive.Remove(letter));
                }
                Find.GameEnder.gameEnding = gameEnding;
                if (failures.Count > 0) throw new AggregateException("Fixture cleanup failed.", failures);
                Require(pawns.All(p => p.Destroyed && p.holdingOwner == null && !Owners(p).Any()
                    && !Find.WorldPawns.AllPawnsAliveOrDead.Any(entry => entry.thingIDNumber == p.thingIDNumber)), "a fixture pawn remained");
                Require(Corpses.All(c => c == null || c.Destroyed), "a fixture corpse remained");
                Require(Find.WorldObjects.Caravans.All(priorCaravans.Contains), "a fixture caravan remained");
                Require(CurrentLetters().All(priorLetters.Contains), "a fixture letter remained in the stack or archive");
                Require(parties.All(p => !Find.WorldObjects.Contains(p) && !WorldParty.All.Contains(p)), "a fixture party remained registered");
                Require(silverBefore == null || SilverStacks().ToDictionary(t => t, t => t.stackCount).Count == silverBefore.Count
                    && SilverStacks().All(t => silverBefore.TryGetValue(t, out int count) && t.stackCount == count), "fixture silver remained");
                if (emptyStage) problems.Add("custody: an empty fixture caravan was left registered");
            }

            private static IEnumerable<Letter> CurrentLetters() => Find.LetterStack.LettersListForReading
                .Union(Find.Archive.ArchivablesListForReading.OfType<Letter>());
        }

        private static Pawn Capture(Faction f, Map map, Action<Pawn> before = null)
        {
            Pawn p = TestPeople.New(f.RandomPawnKind(), f, 40f); // nobody asks for a minor
            before?.Invoke(p);
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell)) cell = map.Center;
            GenSpawn.Spawn(p, cell, map);
            p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            return p;
        }

        private static void Run()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            comp.RebuildIndexes(seedMissing: true);
            Map map = Neighbourhood.Home;
            Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => FactionState.IsSimulated(x) && x.HostileTo(Faction.OfPlayer)
                                                                                         && comp.StateFor(x)?.settlements.Count > 0 && !x.def.permanentEnemy)
                        ?? Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => FactionState.IsSimulated(x) && x.HostileTo(Faction.OfPlayer) && comp.StateFor(x)?.settlements.Count > 0);
            if (f == null || map == null)
            {
                problems.Add("no hostile faction with towns");
                return;
            }
            FactionState fs = comp.StateFor(f);
            fs.treasury = System.Math.Max(fs.treasury, 5000f);
            int archived = Find.Archive.ArchivablesListForReading.Count, written = comp.chronicle.Count, renown = comp.chronicle.RenownScore();
            Pawn ransomed = Capture(f, map), dying = Capture(f, map), freed = Capture(f, map);
            // Ordinary raiders are written down, one line each with their town, and nothing pops up.
            List<ChronicleEntry> taken = comp.chronicle.entries.Skip(written).Where(e => e.def == LWChronicleDefOf.LW_PrisonerTaken).ToList();
            if (taken.Count != 3 || !taken[0].text.Contains(Prisoners.RecordOf(ransomed)?.homeName ?? "?")) problems.Add($"three captives gave {taken.Count} Chronicle entries: {string.Join(" | ", taken.Select(e => e.text))}");
            if (!taken.All(Page_News.PassesPlayerFilter)) problems.Add("capture missing from Involving you");
            if (taken.Any(e => !e.text.Contains("may offer a ransom"))) problems.Add("an ordinary capture left out the possible ransom");
            if (Find.Archive.ArchivablesListForReading.Skip(archived).OfType<Message>().Any(m => m.lookTargets?.PrimaryTarget.Thing == ransomed)) problems.Add("an ordinary captive gave a message");
            if (comp.chronicle.RenownScore() != renown) problems.Add("captives raised the colony's renown");
            if (comp.prisoners.Count != 3) problems.Add($"captives recorded: {comp.prisoners.Count} of 3");
            // A people with an empty treasury makes no offer, so none is announced.
            float treasury = fs.treasury;
            fs.treasury = 0f;
            Pawn poor = Capture(f, map);
            fs.treasury = treasury;
            string told = comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_PrisonerTaken)?.text ?? "";
            if (!told.Contains(Prisoners.RecordOf(poor)?.name ?? "?") || told.Contains("ransom")) problems.Add($"the capture from a people that cannot pay reads '{told}'");
            comp.prisoners.RemoveAll(r => r.pawn == poor);
            poor.Destroy();
            Prisoners.TestOfferNow = true;
            int letters = Find.LetterStack.LettersListForReading.Count;
            Prisoners.DailyCheck(comp);
            Prisoners.TestOfferNow = false;
            ChoiceLetter_Ransom offer = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Ransom>().FirstOrDefault(l => l.prisoner == ransomed);
            int silverBefore = Demands.ColonySilver(map);
            if (offer == null) problems.Add($"no ransom offer (letters {letters} -> {Find.LetterStack.LettersListForReading.Count}, offers {Prisoners.StatOffers})");
            else
            {
                CompSettlementLife ransomedHome = (LivingWorldComponent.WorldObjectById(Prisoners.RecordOf(ransomed)?.homeId ?? -1) as Settlement)?.GetComponent<CompSettlementLife>();
                float garrisonBefore = ransomedHome?.garrison ?? 0f;
                offer.Choices.First().action();
                Log.Message($"[LivingWorld:test] prisoners: ransom {offer.amount} for {ransomed.LabelShort}: silver {silverBefore}->{Demands.ColonySilver(map)}, prisoner={ransomed.IsPrisonerOfColony} spawned={ransomed.Spawned}");
                if (Demands.ColonySilver(map) != silverBefore + offer.amount || Prisoners.RecordOf(ransomed) != null || ransomed.Spawned && !ransomed.guest.Released) problems.Add("ransom: silver or release wrong");
                // They walk home (Story/Homeward.cs): the garrison grows when they arrive, and the walk is over before the hostage checks read garrisons.
                bool walked = HomewardChecks.Walk(ransomed);
                if (ransomed.Spawned || ransomed.IsPrisonerOfColony) problems.Add("ransom: still in custody after the walk");
                if (ransomedHome != null && Mathf.Abs(ransomedHome.garrison - garrisonBefore - 10f) > 0.01f) problems.Add($"ransom: garrison {garrisonBefore} -> {ransomedHome.garrison} after the {(walked ? "walk" : "instant return")}, expected +10");
            }
            float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
            int chronicle = comp.chronicle.Count;
            dying.Kill(null);
            freed.guest.SetGuestStatus(null);
            Prisoners.DailyCheck(comp);
            float grudgeAfter = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
            var home = LivingWorldComponent.WorldObjectById(comp.prisoners.Count == 0 ? -1 : comp.prisoners[0].homeId);
            Log.Message($"[LivingWorld:test] prisoners: grudge {grudge:F0}->{grudgeAfter:F0}, chronicle +{comp.chronicle.Count - chronicle}, records left {comp.prisoners.Count}");
            if (comp.chronicle.Count - chronicle < 2) problems.Add("death in captivity and release not both chronicled");
            if (comp.prisoners.Count != 0) problems.Add($"{comp.prisoners.Count} prisoner records left");
            int towns = comp.activeSettlements.Count(s => s.captiveNews != CaptiveNews.None);
            if (towns == 0) problems.Add("no town heard of its captives");
            FreedReturns(comp, map, freed, f);
            Pleas(comp, map);
            WoundCheck();
            RaidStoryChecks(comp);
            HomeChecks(comp, map, f);
            FeudChecks(comp, map, f);
            FeudLetterPileChecks(comp, map, f);
            FeudClosedFeudChecks(comp, map, f);
            FeudDuplicateNameChecks(comp, map, f);
            FeudRosterCapChecks(comp, map, f);
            CareerChecks(comp, map, f);
            HostageChecks(comp, map, f);
            AbroadChecks(comp, map);
            BountyChecks(comp, map);
            WarDeadChecks(comp, map);
            EdgeReleaseChecks(comp, map, f);
        }

        private static Faction sideAtEdge;

        private static void ChangeSideAtEdge(Pawn __instance)
        {
            if (sideAtEdge != null && __instance.IsWorldPawn()) __instance.SetFaction(sideAtEdge);
        }

        /// <summary>A released prisoner who walks off is the colony's release, also when another mod (They Remember) gives them a new people
        /// at the map's edge, before the daily step looks.</summary>
        private static void EdgeReleaseChecks(LivingWorldComponent comp, Map map, Faction f)
        {
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != f && FactionState.IsSimulated(x));
            if (other == null)
            {
                FixtureSkip("edge release:", "no second people");
                return;
            }
            var standIn = new Harmony("urekd.livingworld.test.edge-release");
            var standing = new CommissionChecks.Standing(f);
            List<Figure> figures = comp.figures;
            try
            {
                standIn.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.ExitMap)), postfix: new HarmonyMethod(typeof(PrisonerChecks), nameof(ChangeSideAtEdge)));
                foreach ((Faction side, int? farewell) in new (Faction, int?)[] { (null, null), (other, null), (null, 1), (other, 0), (null, -1) })
                {
                    // The roster's cap must not decide who is remembered.
                    comp.figures = new List<Figure>();
                    Figures.ResetCache();
                    EdgeRelease(comp, map, f, side, farewell);
                }
                foreach (Faction side in new[] { null, other })
                {
                    comp.figures = new List<Figure>();
                    Figures.ResetCache();
                    EdgeReleaseOfWarlord(comp, map, f, side);
                }
            }
            catch (System.Exception e)
            {
                problems.Add("edge release: " + e);
            }
            finally
            {
                sideAtEdge = null;
                standIn.UnpatchAll(standIn.Id);
                comp.figures = figures;
                Figures.ResetCache();
                standing.Restore();
            }
        }

        private static void EdgeRelease(LivingWorldComponent comp, Map map, Faction f, Faction side, int? farewell)
        {
            string name = $"edge release ({(side == null ? "home" : "changed sides")}{(farewell == null ? "" : ", seen off " + farewell)})";
            void Expect(bool ok, string what) { if (!ok) problems.Add($"{name}: {what}"); }
            int Releases() => comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_PrisonerReleased);
            FactionState fs = comp.StateFor(f);
            Pawn p = Capture(f, map);
            if (Prisoners.RecordOf(p) is not { } r || Commissions.IssuerTown(r.homeId, f)?.GetComponent<CompSettlementLife>() is not { } home)
            {
                comp.prisoners.RemoveAll(x => x.pawn == p);
                p.Destroy();
                FixtureSkip(name + ":", "the captive has no town");
                return;
            }
            (CaptiveNews news, int tick, float fame) before = (home.captiveNews, home.captiveNewsTick, home.fame);
            try
            {
                (home.captiveNews, home.fame) = (CaptiveNews.None, 0f);
                Diplomacy.AddGrudge(fs, Faction.OfPlayer, 20f, "test");
                float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
                int releases = Releases();
                p.guest.Released = true;
                string warden = map.mapPawns.FreeColonistsSpawned.First().LabelShort;
                if (farewell is int tone)
                {
                    // What They Remember tells, in its order.
                    TheyRememberCompat.Remembered(p, map.mapPawns.FreeColonistsSpawned.First(), tone > 0 ? "liberated" : "walkedout", 0);
                    TheyRememberCompat.SeenOff(p, tone, null);
                }
                sideAtEdge = side;
                p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
                sideAtEdge = null;
                HomewardChecks.Walk(p); // whoever is still theirs walks: the town's part comes with the arrival
                Expect(p.Faction == (side ?? f), $"the fixture left them with {p.Faction?.Name}");
                Prisoners.DailyCheck(comp);
                float eased = grudge - Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
                Log.Message($"[LivingWorld:test] {name}: chronicle +{Releases() - releases}, fame {home.fame:F2}, grudge -{eased:F0}, news {home.captiveNews}, figure {Figures.Of(p)?.role.ToString() ?? "none"}");
                Expect(Releases() == releases + 1, $"{Releases() - releases} releases in the Chronicle");
                string told = comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_PrisonerReleased)?.text ?? "";
                string how = farewell switch { null => "free.", > 0 => $"{warden} saw {p.LabelShort} off as a friend.", 0 => $"{warden} let {p.LabelShort} go.", _ => $"{warden} saw {p.LabelShort} off, but they left with a grudge." };
                Expect(told.EndsWith(how), $"the release reads '{told}'");
                Expect(System.Math.Abs(home.fame - 0.2f) < 0.01f, $"fame {home.fame:F2}, expected 0.20");
                Expect(System.Math.Abs(eased - 10f) < 0.01f, $"the grudge eased by {eased:F1}, expected 10");
                Expect(home.captiveNews == CaptiveNews.Released, $"the town heard {home.captiveNews}");
                Expect(Prisoners.RecordOf(p) == null, "the record stayed");
                if (LivingWorldMod.Settings.figures)
                    Expect((Figures.Of(p)?.role == FigureRole.Freed) == (side == null), $"remembered as {Figures.Of(p)?.role.ToString() ?? "nobody"}");
            }
            finally
            {
                HomewardChecks.Abandon(p);
                (home.captiveNews, home.captiveNewsTick, home.fame) = before;
                comp.prisoners.RemoveAll(x => x.pawn == p);
                if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            }
        }

        /// <summary>The captive is the town's warlord and was converted to the colony's faith. At home they are its warlord still and preach there. With a new people they
        /// are neither: no preacher in the town they never came back to, and its next war party crowns a new warlord.</summary>
        private static void EdgeReleaseOfWarlord(LivingWorldComponent comp, Map map, Faction f, Faction side)
        {
            string name = $"edge release of a warlord ({(side == null ? "home" : "changed sides")})";
            void Expect(bool ok, string what) { if (!ok) problems.Add($"{name}: {what}"); }
            int Releases() => comp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_PrisonerReleased);
            CompSettlementLife home = comp.activeSettlements.FirstOrDefault(s => s.Active && s.Settlement.Faction == f && Commissions.IssuerTown(s.Settlement.ID, f) != null);
            Ideo ours = Dlc.FaithSpread ? Faction.OfPlayer.ideos?.PrimaryIdeo : null, another = ours == null ? null : Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != ours);
            if (home == null || !LivingWorldMod.Settings.figures || ours != null && another == null)
            {
                FixtureSkip(name + ":", home == null ? "no town" : "notable people are disabled, or there is one faith only");
                return;
            }
            Settlement town = home.Settlement;
            Figure warlord = null;
            (CaptiveNews news, int tick, float fame) before = (home.captiveNews, home.captiveNewsTick, home.fame);
            List<PreacherRecord> preachers = comp.lw_preachers;
            Pawn p = null;
            try
            {
                comp.lw_preachers = null;
                FaithSpread.ResetStatics();
                p = Capture(f, map, x =>
                {
                    if (another != null && x.Ideo == ours) x.ideo.SetIdeo(another);
                    warlord = Figures.Register(x, FigureRole.Warlord, town);
                });
                if (warlord == null || Prisoners.RecordOf(p)?.homeId != town.ID)
                {
                    Expect(false, "the fixture has no captive warlord of the town");
                    return;
                }
                if (ours != null) p.ideo.SetIdeo(ours);
                home.fame = 0f;
                FactionState fs = comp.StateFor(f);
                Diplomacy.AddGrudge(fs, Faction.OfPlayer, 20f, "test");
                float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
                int releases = Releases();
                p.guest.Released = true;
                sideAtEdge = side;
                p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.North);
                sideAtEdge = null;
                HomewardChecks.Walk(p); // whoever is still theirs walks: the town's part comes with the arrival
                Prisoners.DailyCheck(comp);
                float eased = grudge - Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
                string preaches = comp.lw_preachers == null ? "nowhere" : string.Join(", ", comp.lw_preachers.Select(r => LivingWorldComponent.WorldObjectById(r.townId)?.Label));
                Log.Message($"[LivingWorld:test] {name}: {warlord.name} is {warlord.status} with {p.Faction?.Name}, preaches {preaches}, chronicle +{Releases() - releases}, fame {home.fame:F2}, grudge -{eased:F0}");
                Expect(p is { Dead: false, Discarded: false } && p.Faction == (side ?? f), $"they are with {p.Faction?.Name}");
                Expect(Releases() == releases + 1, $"{Releases() - releases} releases in the Chronicle");
                Expect(System.Math.Abs(home.fame - 0.2f) < 0.01f && System.Math.Abs(eased - 10f) < 0.01f, $"fame {home.fame:F2} and a grudge eased by {eased:F1}, expected 0.20 and 10");
                Expect((warlord.status == FigureStatus.Gone) == (side != null), $"the warlord is {warlord.status}");
                if (ours != null)
                    Expect(side == null ? comp.lw_preachers?.Count == 1 && comp.lw_preachers[0].pawnId == p.thingIDNumber && comp.lw_preachers[0].townId == town.ID : comp.lw_preachers == null, $"they preach {preaches}");
                if (side == null) return;
                int crowns = WarbandChecks.SendBand(comp, town, Tuning.T.warlordMinFighters, Tuning.T.warlordMinPoints, 4118, out _, out string failed);
                Expect(failed == null && crowns == 1, failed ?? $"the next war party of {town.Label} crowned {crowns} warlords, expected 1");
            }
            finally
            {
                sideAtEdge = null;
                HomewardChecks.Abandon(p);
                (home.captiveNews, home.captiveNewsTick, home.fame) = before;
                comp.lw_preachers = preachers;
                FaithSpread.ResetStatics();
                comp.prisoners.RemoveAll(x => x.pawn == p);
                if (p is { Spawned: true }) p.Destroy();
                else if (p != null && Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            }
        }

        /// <summary>The colony's raid on a town map is a story its visitors tell for a fortnight; not for a town held as a
        /// tributary.</summary>
        private static void RaidStoryChecks(LivingWorldComponent comp)
        {
            CompSettlementLife life = comp.activeSettlements.FirstOrDefault(c => c.Active && c.Settlement.Faction != null && !c.Settlement.Faction.IsPlayer && Tributaries.RecordFor(c.Settlement.ID) == null);
            if (life == null)
            {
                Log.Message("[LivingWorld:test] raid story: no town to raid (skipped)");
                return;
            }
            Settlement town = life.Settlement;
            (CaptiveNews news, int tick) captive = (life.captiveNews, life.captiveNewsTick);
            life.captiveNews = CaptiveNews.None; // what the colony did with a captive outranks the raid
            ChronicleEventDef def = LWChronicleDefOf.LW_ColonyRaidedTown;
            comp.chronicle.Record(def, def.text.Formatted(Faction.OfPlayer.Name.Named("COLONY"), town.Label.Named("SETTLEMENT"), town.Faction.Name.Named("FACTION"), "half".Named("SHARE")).Resolve(),
                                  Faction.OfPlayer, town.Faction, wo: town, involvesPlayer: true, silent: true);
            HomeStory raided = VisitorStories.StoryOf(comp, town);
            var held = new TributaryRecord { id = comp.NextId(), settlementId = town.ID, state = TributaryState.Held };
            comp.tributaries.Add(held);
            HomeStory tributary = VisitorStories.StoryOf(comp, town);
            comp.tributaries.Remove(held);
            life.captiveNews = captive.news;
            life.captiveNewsTick = captive.tick;
            Log.Message($"[LivingWorld:test] raid story: {town.LabelCap} after the colony's raid tells {raided}, held as a tributary tells {tributary}");
            if (raided != HomeStory.ColonyRaided) problems.Add($"raid story: visitors from a town the colony raided tell {raided}");
            if (tributary == HomeStory.ColonyRaided) problems.Add("raid story: visitors from a town the colony holds still tell of the raid");
        }

        /// <summary>A merchant who keeps coming becomes a merchant prince; an old one retires and their child takes over.</summary>
        private static void CareerChecks(LivingWorldComponent comp, Map map, Faction f)
        {
            if (!LivingWorldMod.Settings.figures)
            {
                FixtureSkip("careers:", "notable people are disabled");
                return;
            }

            BridgeChecks.AidMark mark = BridgeChecks.AidMark.Take(map, departedPawns: true);
            BridgeChecks.Isolation isolation = BridgeChecks.Isolation.Take(map, new[] { f });
            List<Figure> figures = comp.figures;
            bool retireNow = Careers.TestRetireNow;
            int warBands = Bridge.StatWarBands, retired = Careers.StatRetired, renowned = Careers.StatRenowned, silver = Careers.StatPrinceSilver;
            try
            {
                // Figure cap and DailyCheck must act only on these fixtures.
                comp.figures = new List<Figure>();
                LivingWorldMod.Settings.figures = true;
                CheckCareers(comp, map, f);
            }
            catch (System.Exception e)
            {
                problems.Add("careers: " + e);
                Log.Message("[LivingWorld:test] careers: FAIL " + e);
            }
            finally
            {
                comp.figures = figures;
                Figures.ResetCache();
                Careers.TestRetireNow = retireNow;
                Bridge.StatWarBands = warBands;
                Careers.StatRetired = retired;
                Careers.StatRenowned = renowned;
                Careers.StatPrinceSilver = silver;
                try
                {
                    mark.Cleanup(map);
                }
                finally
                {
                    string touched = isolation.Restore();
                    if (touched != null) problems.Add("careers isolation: " + touched);
                }
            }
        }

        private static void CheckCareers(LivingWorldComponent comp, Map map, Faction f)
        {
            Settlement town = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == f);
            if (town == null)
            {
                FixtureSkip("careers merchant:", "no town for a merchant");
                DreadCareerCheck(comp, map, f);
                return;
            }
            var request = new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: 70f, fixedChronologicalAge: 70f);
            Pawn old = PawnGenerator.GeneratePawn(request);
            Find.WorldPawns.PassToWorld(old);
            Figure m = Figures.Register(old, FigureRole.Merchant, town);
            m.visits = Careers.PrinceVisits;
            int renowned = Careers.StatRenowned;
            Careers.TellRenown(m);
            Log.Message($"[LivingWorld:test] careers: {m.name} is now '{m.RoleLabel}'");
            if (!m.Renowned || Careers.StatRenowned != renowned + 1 || !m.RoleLabel.Contains("prince")) problems.Add("careers: a merchant of five visits did not become a merchant prince");
            Careers.TestRetireNow = true;
            Careers.DailyCheck(comp);
            Figure heir = Figures.FindFor(town.ID, FigureRole.Merchant);
            Log.Message($"[LivingWorld:test] careers: {m.name} status {m.status}, heir {heir?.name} (successor of {heir?.successorOf}), parent link {heir?.pawn?.GetFather() == old || heir?.pawn?.GetMother() == old}, kept {Figures.ShouldKeep(old)}");
            if (m.status != FigureStatus.Retired || heir == null || heir.successorOf != m.id) problems.Add("careers: the old merchant did not retire to a successor");
            else if (heir.pawn.GetFather() != old && heir.pawn.GetMother() != old) problems.Add("careers: the successor is not the old merchant's child");
            if (!Figures.ShouldKeep(old)) problems.Add("careers: the retired merchant is not kept for their heir");
            Figure prince = Figures.FindFor(town.ID, FigureRole.Merchant);
            if (prince != null && map != null)
            {
                prince.visits = Careers.PrinceVisits;
                if (Find.WorldPawns.Contains(prince.pawn)) Find.WorldPawns.RemovePawn(prince.pawn);
                if (!CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 at)) at = map.Center;
                GenSpawn.Spawn(prince.pawn, at, map);
                int before = Bridge.SilverOf(prince.pawn), told = Careers.StatPrinceSilver;
                Careers.Notify_Led(prince);
                // Only a caravan's pack animals trade (HonestChecks N2): alone they bring nothing, and nothing is announced.
                if (Bridge.SilverOf(prince.pawn) != before || Careers.StatPrinceSilver != told) problems.Add("careers: a merchant prince without a caravan got silver from nowhere");
                prince.pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(prince.pawn);
            }
            DreadCareerCheck(comp, map, f);

            var isValid = HarmonyLib.AccessTools.Method(typeof(PawnGenerator), "IsValidCandidateToRedress");
            bool reusable = (bool)isValid.Invoke(null, new object[] { old, new PawnGenerationRequest(old.kindDef, f) });
            Log.Message($"[LivingWorld:test] careers: retired parent reusable by vanilla = {reusable}");
            if (reusable) problems.Add("careers: vanilla may reuse a retired parent as a random pawn");
            // Figures off: nobody retires, since no heir could be registered.
            Settlement town3 = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == f && Figures.FindFor(x.ID, FigureRole.Merchant) == null && x != town);
            if (town3 != null)
            {
                Pawn old3 = PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: 70f, fixedChronologicalAge: 70f));
                Find.WorldPawns.PassToWorld(old3);
                Figure m3 = Figures.Register(old3, FigureRole.Merchant, town3);
                bool was = LivingWorldMod.Stored.figures;
                try
                {
                    LivingWorldMod.Stored.figures = false;
                    if (Careers.Retire(comp, m3) != null || m3.status != FigureStatus.Active)
                        problems.Add("careers: a figure retired while notable people were off");
                }
                finally
                {
                    LivingWorldMod.Stored.figures = was;
                }
            }
            else FixtureSkip("careers retirement with figures off:", "no second town for a merchant");
            // At the figure cap: retiring must not prune the retiree (the heir's parent).
            var request2 = new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: 70f, fixedChronologicalAge: 70f);
            Settlement town2 = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == f && x != town && Figures.FindFor(x.ID, FigureRole.Warlord) == null);
            if (town2 != null)
            {
                Pawn old2 = PawnGenerator.GeneratePawn(request2);
                Find.WorldPawns.PassToWorld(old2);
                Figure w = Figures.Register(old2, FigureRole.Warlord, town2);
                var fillers = new List<Figure>();
                while (comp.figures.Count < Figures.MaxFigures)
                {
                    var filler = new Figure { id = comp.NextId(), role = FigureRole.Traveller, status = FigureStatus.Active, name = "filler" };
                    fillers.Add(filler);
                    comp.figures.Add(filler);
                }
                Figure heir2 = Careers.Retire(comp, w);
                bool kept = comp.figures.Contains(w);
                Careers.TestRetireNow = true;
                Careers.DailyCheck(comp);
                foreach (Figure x in comp.figures)
                    if (x.successorOf >= 0 && Figures.ById(x.successorOf) == null) problems.Add($"careers: {x.name} succeeds a figure no longer registered");
                comp.figures.RemoveAll(fillers.Contains);
                Log.Message($"[LivingWorld:test] careers: retired at the cap, retiree kept={kept}, heir={heir2?.name}");
                if (!kept || heir2 == null) problems.Add("careers: retiring at the figure cap lost the retiree or the heir");
            }
            else FixtureSkip("careers retirement at the cap:", "no second town for a warlord");
        }

        /// <summary>A dread warlord strengthens their own band and stays active while leading it.</summary>
        private static void DreadCareerCheck(LivingWorldComponent comp, Map map, Faction f)
        {
            const string check = "careers dread warlord:";
            const string tag = "[LivingWorld:test] " + check;
            if (!LivingWorldMod.Settings.raidsAsWarBands || !LivingWorldMod.Settings.worldParties)
            {
                FixtureSkip(check, "war-band travel is disabled");
                return;
            }
            if (WorldParty.All.Count >= LivingWorldMod.Settings.maxParties)
            {
                FixtureSkip(check, "the world party list is full");
                return;
            }
            var (life, dread) = comp.activeSettlements
                .Where(s => s.Active && s.Settlement.Faction == f && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile)
                    && !WorldParty.All.Any(p => p.kind == LWPartyDefOf.LW_WarBand && p.originId == s.Settlement.ID && p.deferredParms != null))
                .Select(s => (life: s, warlord: Figures.FindFor(s.Settlement.ID, FigureRole.Warlord)))
                .Where(x => x.warlord == null || (x.warlord.Available && !x.warlord.FeudOpen && !Riders.Riding(x.warlord)))
                .OrderBy(x => x.warlord == null)
                .FirstOrDefault();
            if (life == null)
            {
                FixtureSkip(check, "no reachable active camp with room for a free warlord");
                return;
            }
            Settlement camp = life.Settlement;
            if (dread == null)
            {
                if (comp.figures.Count >= Figures.MaxFigures)
                {
                    FixtureSkip(check, $"no room to register a warlord at {camp.Label}");
                    return;
                }
                Pawn pawn = TestPeople.New(f.RandomPawnKind(), f, 40f);
                Find.WorldPawns.PassToWorld(pawn);
                dread = Figures.Register(pawn, FigureRole.Warlord, camp);
                if (dread == null || !dread.Available)
                {
                    problems.Add($"{check} could not register a free warlord at {camp.Label}");
                    Log.Message($"{tag} FAIL could not register a free warlord at {camp.Label}");
                    return;
                }
            }

            const float points = 500f;
            IncidentParms raid = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            raid.faction = f;
            raid.points = points;
            raid.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            raid.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            bool hadPreference = Bridge.PreferredSource.TryGetValue(f.loadID, out int preference);
            int visits = dread.visits;
            long age = dread.pawn.ageTracker.AgeBiologicalTicks;
            float garrison = life.garrison;
            try
            {
                dread.visits = Careers.DreadRaids;
                life.garrison = System.Math.Max(garrison, points);
                Bridge.PreferredSource[f.loadID] = camp.ID;
                bool sent = Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, raid);
                WorldParty band = WorldParty.All.SingleOrDefault(p => p.kind == LWPartyDefOf.LW_WarBand && p.deferredParms == raid);
                if (!sent || band == null || band.originId != camp.ID)
                {
                    string detail = $"expected a war band from {camp.Label}, sent={sent}, origin={band?.Origin?.Label ?? "none"}";
                    problems.Add($"{check} {detail}");
                    Log.Message($"{tag} FAIL {detail}");
                    return;
                }

                int before = problems.Count;
                const float expected = 600f;
                if (!(System.Math.Abs(raid.points - expected) <= 1f && System.Math.Abs(band.strength - expected) <= 1f))
                    problems.Add($"{check} expected {expected:F0} encounter strength and raid points, got {band.strength:F0} and {raid.points:F0}");
                if (Riders.Active && band.lw_figureId != dread.id)
                    problems.Add($"{check} the band lacks its warlord");
                dread.pawn.ageTracker.AgeBiologicalTicks = (long)(70f * GenDate.TicksPerYear);
                Careers.TestRetireNow = true;
                Careers.DailyCheck(comp);
                if (dread.status != FigureStatus.Active) problems.Add("careers: a warlord retired while leading a war band to the colony");
                Log.Message($"{tag} {(problems.Count == before ? "PASS" : "FAIL")} band from {camp.Label}, {points:F0} -> {raid.points:F0} raid points, {band.strength:F0} encounter strength, warlord {dread.status} ({dread.pawn.ThingID})");
            }
            finally
            {
                life.garrison = garrison;
                dread.visits = visits;
                dread.pawn.ageTracker.AgeBiologicalTicks = age;
                if (hadPreference) Bridge.PreferredSource[f.loadID] = preference;
                else Bridge.PreferredSource.Remove(f.loadID);
            }
        }

        /// <summary>Blood feuds: an avenger sworn on the slayer ends by bleeding out on the map, a second by revenge, a third settled
        /// with a blood price.</summary>
        private static void FeudChecks(LivingWorldComponent comp, Map map, Faction f)
        {
            Settlement home = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction == f);
            Settlement home2 = Find.WorldObjects.Settlements.FirstOrDefault(s => s != home && s.Faction != null && !s.Faction.IsPlayer && s.Faction.def.humanlikeFaction && !s.Faction.Hidden);
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned.ToList();
            if (home == null || home2 == null || colonists.Count < 2)
            {
                problems.Add("feud: no towns or colonists");
                return;
            }
            Pawn slayer = colonists[0], second = colonists[1];
            Figure avenger = Swear(home, slayer, 52f, out Pawn fallen);
            Log.Message($"[LivingWorld:test] feud: {fallen.LabelShort} slain -> avenger {avenger?.name} sworn on {avenger?.nemesisName}, child={avenger?.heirOfFallen}");
            if (avenger == null || avenger.nemesis != slayer) problems.Add("feud: no avenger swore to kill the slayer");
            else
            {
                if (!avenger.heirOfFallen) problems.Add("feud: an old warlord's avenger is not their child");
                if (!LWThoughtDefOf.LW_MarkedForVengeance.Worker.CurrentState(slayer).Active && !slayer.story.traits.HasTrait(TraitDefOf.Psychopath))
                    problems.Add("feud: the slayer does not feel marked for vengeance");
                InteractionDef talk = DefDatabase<InteractionDef>.GetNamed("LW_TalkFeud");
                float hunted = talk.Worker.RandomSelectionWeight(slayer, second), other = talk.Worker.RandomSelectionWeight(second, slayer);
                Log.Message($"[LivingWorld:test] feud: talk weight hunted {hunted:F2}, other {other:F2}");
                if (other <= 0f || hunted <= other) problems.Add("feud: the colony does not talk about the feud (the hunted one most)");
                // Downed by the slayer, then bleeds out (Kill with no instigator): the feud ends.
                int ended = Feuds.StatEnded;
                if (!CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(map), map, 0f, out IntVec3 cell)) cell = map.Center;
                if (Find.WorldPawns.Contains(avenger.pawn)) Find.WorldPawns.RemovePawn(avenger.pawn);
                GenSpawn.Spawn(avenger.pawn, cell, map);
                avenger.downedBy = slayer;
                avenger.pawn.Kill(null);
                if (Feuds.StatEnded != ended + 1) problems.Add("feud: the avenger bleeding out after the slayer downed them did not end the feud");
                if (!Legends.Of(comp, slayer).Any(d => d.text.Contains(avenger.name))) problems.Add("feud: no deed for ending it");
                if (slayer.needs?.mood != null && !slayer.needs.mood.thoughts.memories.Memories.Any(m => m.def == LWThoughtDefOf.LW_FeudOver)) problems.Add("feud: no relief when it ended");
                // A just-ended feud suppresses the town's next oath.
                int sworn = Feuds.StatSworn;
                Swear(home, slayer, 52f, out _);
                if (Feuds.StatSworn != sworn) problems.Add("feud: a new feud right after one ended");
            }
            Figure avenger2 = Swear(home2, second, 30f, out _);
            if (avenger2 == null || avenger2.nemesis != second) problems.Add("feud: no second avenger");
            else
            {
                if (avenger2.heirOfFallen) problems.Add("feud: a young warlord's avenger should be a comrade");
                FeudWarningCheck(comp, map, avenger2, second);
                int avenged = Feuds.StatAvenged;
                second.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: avenger2.pawn));
                Log.Message($"[LivingWorld:test] feud: {avenger2.name} avenged on {avenger2.nemesisName}: {Feuds.StatAvenged - avenged}");
                if (Feuds.StatAvenged != avenged + 1 || avenger2.FeudOpen) problems.Add("feud: the slayer's death at the avenger's hands was not chronicled");
            }
            FeudReturnAndCapture(comp, map, f, home, slayer);
            FeudReturnsNotSpent(comp, map, f, home, slayer);
            FeudConqueredHome(comp, f, slayer);
            BleedOutCheck(comp, f);
            Settlement home3 = Find.WorldObjects.Settlements.FirstOrDefault(x => x != home && x != home2 && x.Faction != null && !x.Faction.IsPlayer && x.Faction.def.humanlikeFaction
                                                                               && !x.Faction.Hidden && PlayerDiplomacy.CannotSend(x.Faction) == null);
            Figure avenger3 = home3 == null ? null : Swear(home3, slayer, 30f, out _);
            if (avenger3 == null) problems.Add("feud: no third avenger (blood price)");
            else
            {
                int price = Feuds.BloodPrice();
                Thing coins = ThingMaker.MakeThing(ThingDefOf.Silver);
                coins.stackCount = price;
                GenPlace.TryPlaceThing(coins, DropCellFinder.TradeDropSpot(map), map, ThingPlaceMode.Near);
                WorldParty envoy = PlayerDiplomacy.Send(home3.Faction, EnvoyMission.PlayerWeregild, price);
                if (envoy == null) problems.Add($"feud: could not send a blood price ({PlayerDiplomacy.CannotSend(home3.Faction)})");
                else
                {
                    PlayerDiplomacy.TestOutcome = true;
                    PlayerDiplomacy.Answer(envoy);
                    PlayerDiplomacy.TestOutcome = null;
                    Log.Message($"[LivingWorld:test] feud: blood price {price} to {home3.Faction.Name}: settled={!avenger3.FeudOpen}");
                    if (avenger3.FeudOpen) problems.Add("feud: the blood price was taken but the oath stands");
                    string settled = comp.chronicle.entries.FindLast(e => e.def == LWChronicleDefOf.LW_FeudSettled)?.text;
                    if (settled == null || settled.Contains($"{price} silver")) problems.Add($"feud: each avenger's entry names the whole blood price: {settled}");
                    PlayerDiplomacy.Notify_Home(envoy);
                    envoy.Disband();
                }
            }
        }

        /// <summary>A flying-capable animal told about a job that already went back to the pool (def cleared) must not throw.</summary>
        private static void FlightCheck(Map map, List<string> problems)
        {
            PawnKindDef chickenKind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Chicken");
            if (chickenKind == null) return;
            Pawn hen = PawnGenerator.GeneratePawn(chickenKind);
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 8, c => c.Standable(map), out IntVec3 cell)) cell = map.Center;
            GenSpawn.Spawn(hen, cell, map);
            Log.Message($"[LivingWorld:test] flight: {hen.LabelShort} flight={hen.flight != null}, can ever fly={hen.flight?.CanEverFly}");
            if (hen.flight != null && hen.flight.CanEverFly)
            {
                Verse.AI.Job pooled = JobMaker.MakeJob(JobDefOf.Wait);
                pooled.def = null; // what a job returned to the pool looks like
                try
                {
                    hen.flight.Notify_JobStarted(pooled);
                }
                catch (System.Exception e)
                {
                    problems.Add("flight: a pooled job threw in Notify_JobStarted (" + e.GetType().Name + ")");
                }
            }
            hen.Destroy();
        }

        /// <summary>Field wounds, many times over on one pawn: never an untended wound (a stump) to carry home.</summary>
        private static void WoundCheck()
        {
            const string check = "merc: repeated field wounds";
            const string tag = "[LivingWorld:test] " + check;
            Pawn p = null;
            Rand.PushState(0x574F554E);
            try
            {
                p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                p.health.Reset();
                float severity = 0f;
                for (int i = 1; i <= 12; i++)
                {
                    Mercenaries.Wound(p);
                    var hediffs = p.health.hediffSet.hediffs;
                    float wounded = hediffs.OfType<Hediff_Injury>().Sum(h => h.Severity);
                    int missing = hediffs.Count(h => h is Hediff_MissingPart);
                    int untended = hediffs.Count(h => h.TendableNow());
                    if (p.Dead || missing > 0 || untended > 0 || wounded <= severity)
                    {
                        string details = $"call {i}: injury severity {severity:F1} -> {wounded:F1}, {missing} missing parts, {untended} untended, dead={p.Dead}";
                        problems.Add("mercenary: " + details);
                        Log.Message($"{tag} FAIL {details}");
                        return;
                    }
                    severity = wounded;
                    if (p.Downed && i == 1)
                    {
                        FixtureSkip(check, "the pawn was downed before a second call");
                        return;
                    }
                    if (p.Downed || i == 12)
                    {
                        Log.Message($"{tag} PASS {i} calls checked, injury severity {severity:F1}, downed={p.Downed}");
                        return;
                    }
                }
            }
            finally
            {
                Rand.PopState();
                p?.Destroy();
            }
        }

        /// <summary>The warlord's home town fell to another faction before the colony slew them: their own people swear it.</summary>
        private static void FeudConqueredHome(LivingWorldComponent comp, Faction f, Pawn slayer)
        {
            List<Settlement> towns = Find.WorldObjects.Settlements.Where(x => x.Faction == f && !Feuds.RecentlyEnded(comp, x.ID)).ToList();
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x != f && !x.IsPlayer && !x.Hidden && x.def.humanlikeFaction && !x.defeated && FactionState.IsSimulated(x));
            if (towns.Count < 2 || other == null)
            {
                Log.Message("[LivingWorld:test] feud: conquered-home check skipped (needs two towns and another faction)");
                return;
            }
            Settlement lost = towns.FirstOrDefault(t => Commissions.IssuerTown(t.ID, f) != null) ?? towns[0];
            var request = new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: 50f, fixedChronologicalAge: 50f);
            Pawn old = PawnGenerator.GeneratePawn(request);
            Find.WorldPawns.PassToWorld(old);
            Figure fallen = Figures.Register(old, FigureRole.Warlord, lost);
            Prisoners.SetNews(new PrisonerRecord { homeId = lost.ID, factionId = f.loadID }, CaptiveNews.Released);
            if (VisitorStories.StoryOf(comp, lost) != HomeStory.KinReleased) problems.Add("prisoners: the old owners missed the release");
            SettlementOps.Capture(lost, other);
            if (VisitorStories.StoryOf(comp, lost) == HomeStory.KinReleased) problems.Add("prisoners: the new owners inherited the release");
            old.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: slayer));
            Figure avenger = comp.figures.LastOrDefault(x => x.FeudOpen && x.avenges == fallen?.name);
            Settlement at = avenger == null ? null : LivingWorldComponent.WorldObjectById(avenger.homeId) as Settlement;
            Log.Message($"[LivingWorld:test] feud: home {lost.Label} fell to {other.Name}; avenger {avenger?.name} of {at?.Label} ({at?.Faction?.Name})");
            if (avenger == null || avenger.factionId != f.loadID || at?.Faction != f) problems.Add("feud: a conquered home gave the feud to the wrong people");
        }

        /// <summary>An open feud brings the avenger back after a while; capturing the avenger breaks the feud.</summary>
        private static void FeudReturnAndCapture(LivingWorldComponent comp, Map map, Faction f, Settlement used, Pawn slayer)
        {
            Settlement home4 = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == f && x != used);
            if (home4 == null)
            {
                Log.Message("[LivingWorld:test] feud: return/capture skipped (the faction has one town)");
                return;
            }
            Figure a = Swear(home4, slayer, 30f, out _);
            if (a == null)
            {
                problems.Add("feud: no avenger for the return/capture check");
                return;
            }
            comp.revenge.Clear(); // the slaying scheduled a revenge raid already; only the feud's return is tested here
            // Earlier steps (ransom, release) may have mended relations; vengeance raids come only from enemies.
            if (!f.HostileTo(Faction.OfPlayer)) f.TryAffectGoodwillWith(Faction.OfPlayer, -200, canSendMessage: false, canSendHostilityLetter: false);
            a.swornTick -= GenDate.TicksPerDay * (Feuds.ReturnDays + 1);
            float big = Tuning.T.warlordMinPoints;
            try
            {
                Revenge.TestPoints = big - 1f;
                Feuds.DailyCheck(comp);
                if (a.feudReturns != 0 || comp.revenge.Count != 0) problems.Add($"feud: a return was spent on a raid too small for the avenger (returns={a.feudReturns}, pending={comp.revenge.Count})");
                Revenge.TestPoints = big;
                Feuds.DailyCheck(comp);
                if (a.feudReturns == 1 && comp.revenge.Count == 1)
                {
                    // The colony shrank before the raid was due: the return is given back, no raid is queued.
                    comp.revenge[0].fireTicks = Find.TickManager.TicksGame;
                    Revenge.TestPoints = big - 1f;
                    Revenge.DailyCheck(comp);
                    if (a.feudReturns != 0 || comp.revenge.Count != 0) problems.Add($"feud: a raid that became too small kept the avenger's return (returns={a.feudReturns}, pending={comp.revenge.Count})");
                    Revenge.TestPoints = big;
                    a.swornTick -= GenDate.TicksPerDay * Feuds.ReturnDays * 3; // a long wait
                    Feuds.DailyCheck(comp);
                    var first = comp.revenge.ToList();
                    comp.revenge.Clear();
                    Feuds.DailyCheck(comp);
                    if (comp.revenge.Count != 0) problems.Add("feud: after a long wait the second return follows the first at once");
                    comp.revenge.Clear();
                    comp.revenge.AddRange(first);
                }
            }
            finally { Revenge.TestPoints = null; }
            Log.Message($"[LivingWorld:test] feud: {a.name} returns={a.feudReturns}, pending revenge={comp.revenge.Count} (open={a.FeudOpen} alive={a.Alive} hostile={f.HostileTo(Faction.OfPlayer)} defeated={f.defeated} sworn={a.swornTick} now={Find.TickManager.TicksGame} nemesisFaction={a.nemesis?.Faction?.Name})");
            if (a.feudReturns != 1 || comp.revenge.Count != 1) problems.Add("feud: an open feud did not bring the avenger back");
            if (Find.WorldPawns.Contains(a.pawn)) Find.WorldPawns.RemovePawn(a.pawn);
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 at)) at = map.Center;
            GenSpawn.Spawn(a.pawn, at, map);
            Feuds.Hunters[a.pawn] = slayer;
            a.pawn.mindState.duty = new Verse.AI.PawnDuty(DutyDefOf.AssaultColony);
            Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(a.pawn);
            Log.Message($"[LivingWorld:test] feud: hunting target {a.pawn.mindState.enemyTarget?.LabelShort} (nemesis {slayer.LabelShort})");
            if (a.pawn.mindState.enemyTarget != slayer) problems.Add("feud: the avenger does not target the slayer");
            a.pawn.mindState.enemyTarget = null;
            a.pawn.mindState.duty = new Verse.AI.PawnDuty(DutyDefOf.ExitMapBestAndDefendSelf);
            Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(a.pawn);
            if (a.pawn.mindState.enemyTarget == slayer) problems.Add("feud: a fleeing avenger is still forced onto the slayer");
            a.pawn.mindState.duty = null;
            a.downedBy = slayer;
            Feuds.Notify_Undowned(a.pawn);
            if (a.downedBy != null) problems.Add("feud: an old downing is still credited after recovery");
            comp.revenge.Clear();
            if (Find.WorldPawns.Contains(a.pawn)) Find.WorldPawns.RemovePawn(a.pawn);
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell)) cell = map.Center;
            if (!a.pawn.Spawned) GenSpawn.Spawn(a.pawn, cell, map);
            a.pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            Log.Message($"[LivingWorld:test] feud: {a.name} captured, open={a.FeudOpen}, hunting={Feuds.Hunters.ContainsKey(a.pawn)}");
            if (a.FeudOpen) problems.Add("feud: capturing the avenger did not break the feud");
            if (!Feuds.RecentlyEnded(comp, home4.ID)) problems.Add("feud: no cooldown after the feud was broken");
            // A blood price taken while a return raid is pending calls the raid off.
            comp.feudEnded.Remove(home4.ID);
            Figure b = Swear(home4, slayer, 30f, out _);
            if (b == null) problems.Add("feud: no avenger for the blood-price cancel check");
            else
            {
                comp.revenge.Clear();
                b.swornTick -= GenDate.TicksPerDay * (Feuds.ReturnDays + 1);
                Revenge.TestPoints = Tuning.T.warlordMinPoints;
                try { Feuds.DailyCheck(comp); }
                finally { Revenge.TestPoints = null; }
                int pending = comp.revenge.Count;
                Feuds.Settle(comp, f, 0);
                Log.Message($"[LivingWorld:test] feud: return pending {pending} -> {comp.revenge.Count} after the blood price");
                if (pending != 1 || comp.revenge.Count != 0) problems.Add("feud: a settled feud's return raid is still pending");
            }
        }

        /// <summary>A return that did not bring the avenger is given back, once, and the next one is <see cref="Feuds.ReturnDays"/> days off; one that brought them is spent.</summary>
        private static void FeudReturnsNotSpent(LivingWorldComponent comp, Map map, Faction f, Settlement used, Pawn slayer)
        {
            const string check = "feud return:";
            CompSettlementLife life = comp.activeSettlements
                .Where(s => s.Active && s.Settlement.Faction == f && s.Settlement != used && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile))
                .OrderByDescending(s => Feuds.RecentlyEnded(comp, s.Settlement.ID)) // FeudConqueredHome needs the towns without a cooldown
                .FirstOrDefault();
            if (life == null || !Riders.Active)
            {
                Log.Message($"[LivingWorld:test] {check} skipped (no second reachable town of the faction, or riders are off)");
                return;
            }
            Settlement town = life.Settlement;
            comp.feudEnded.Remove(town.ID);
            Figure a = Swear(town, slayer, 30f, out _);
            if (a == null || !a.Available)
            {
                problems.Add($"{check} no free avenger at {town.Label}");
                return;
            }
            if (!f.HostileTo(Faction.OfPlayer)) f.TryAffectGoodwillWith(Faction.OfPlayer, -200, canSendMessage: false, canSendHostilityLetter: false);
            int now = Find.TickManager.TicksGame, before = problems.Count;
            float garrison = life.garrison;
            var faults = Bridge.TestRaidFaults.ToArray();
            Bridge.TestRaidFaults.Clear();
            Revenge.TestPoints = Tuning.T.warlordMinPoints;
            try
            {
                // The storyteller's queue dropped the raid: given back, not again the next day, and no new return at once.
                Queue(town.ID, now - GenDate.TicksPerDay * 3);
                Revenge.DailyCheck(comp);
                GivenBack("a raid that never fired");
                Revenge.DailyCheck(comp);
                Feuds.DailyCheck(comp);
                GivenBack("the day after a raid that never fired");
                if (comp.revenge.Any(r => r.figureId == a.id)) problems.Add($"{check} the next return follows a dropped one at once");

                Queue(town.ID, now);
                Revenge.CancelAllFor(comp, f);
                GivenBack("peace while the raid was queued");
                if (comp.revenge.Any(r => r.factionId == f.loadID)) problems.Add($"{check} peace left a vendetta pending");

                // Vanilla ran the raid (drop pods): nobody of ours came with it.
                Queue(town.ID, now);
                Revenge.Notify_RaidFiredByVanilla(Raid(), f);
                GivenBack("a vanilla raid without the avenger");

                // Without war bands the avenger can never come: the return is spent, or the raids would never end.
                Queue(town.ID, now);
                LivingWorldMod.Settings.raidsAsWarBands = false;
                try { Revenge.Notify_RaidFiredByVanilla(Raid(), f); }
                finally { LivingWorldMod.Settings.raidsAsWarBands = true; }
                Spent("an avenger who can never come got a return back");

                // The band sets out with the avenger, but its raid does not happen: the failed raid and the call-off give back one return, not two.
                OnTheRoad("no raid", band =>
                {
                    if (band.deferredParms.questTag != "LW_Revenge:" + a.id) problems.Add($"{check} the marching raid does not carry its avenger ({band.deferredParms.questTag})");
                    string told = Riders.InspectLine(band);
                    if (told == null || !told.StartsWith("LW_Rider_InspectAvenger".Translate(a.name, a.RoleLabel).Resolve())) problems.Add($"{check} the band promises its avenger: '{told}'");
                    Bridge.TestRaidFaults.Enqueue(DeferredOutcome.NotApplicable);
                    band.Tile = map.Tile;
                    band.kind.Worker.ArrivedAtDestination(band);
                    GivenBack("a band whose raid did not happen");
                });
                OnTheRoad("lost destination", band =>
                {
                    band.kind.Worker.DestinationLost(band);
                    GivenBack("a band that was called off");
                    band.kind.Worker.DestinationLost(band);
                    GivenBack("a band that was called off twice");
                });
                OnTheRoad("body returned", band =>
                {
                    a.feudReturns = Feuds.MaxReturns;
                    Revenge.CancelFor(comp, a); // as Feuds.Notify_BodyReturned does for a comrade
                    band.kind.Worker.DestinationLost(band);
                    Spent("a comrade whose fallen came home got a return back");
                });
                OnTheRoad("too few fighters", band =>
                {
                    (bool came, bool led) = Arrive(band, int.MaxValue);
                    if (!came || led) problems.Add($"{check} a raid below the fighter bar: came={came}, led by the avenger={led}");
                    GivenBack("a raid with too few fighters");
                });
                // An earlier avenger at this town is still sworn but has spent both returns.
                Figure earlier = WarbandChecks.FixtureWarlord(town);
                try
                {
                    if (earlier?.Available != true) { problems.Add($"{check} no second free avenger"); return; }
                    earlier.nemesis = slayer;
                    earlier.avenges = "another loss";
                    earlier.feudReturns = Feuds.MaxReturns;
                    comp.figures.Remove(earlier);
                    comp.figures.Insert(0, earlier);
                    OnTheRoad("two avengers", band =>
                    {
                        (bool came, bool led) = Arrive(band, 1);
                        if (!came || !led) problems.Add($"{check} a raid at the bar: came={came}, led by the queued avenger={led}");
                        Spent("a raid the avenger led was not counted");
                    });
                }
                finally { WarbandChecks.DropWarlord(comp, earlier); }

                // Another town sent the band: the avenger is not with it, so the return is free at once.
                WorldParty other = Send(used.ID);
                try
                {
                    if (other == null || other.originId == town.ID) Log.Message($"[LivingWorld:test] {check} another town's band skipped (from {other?.Origin?.Label ?? "nowhere"})");
                    else
                    {
                        GivenBack("a band of another town");
                        other.kind.Worker.DestinationLost(other);
                        GivenBack("a band of another town that was called off");
                    }
                }
                finally { other?.Disband(); }
                Log.Message($"[LivingWorld:test] {check} {(problems.Count == before ? "PASS" : "FAIL")} {a.name} of {town.Label}");
            }
            finally
            {
                Revenge.TestPoints = null;
                Bridge.TestRaidFaults.Clear();
                foreach (DeferredOutcome fault in faults) Bridge.TestRaidFaults.Enqueue(fault);
                life.garrison = garrison;
                comp.revenge.Clear();
                Feuds.Close(comp, a, null);
            }

            // Both returns used, the oath long past: only a give-back that starts the wait anew passes.
            void Queue(int homeId, int fired)
            {
                a.feudReturns = Feuds.MaxReturns;
                a.swornTick = now - GenDate.TicksPerDay * Feuds.ReturnDays * 4;
                comp.revenge.Clear();
                comp.revenge.Add(new PendingRevenge { factionId = f.loadID, homeId = homeId, figureId = a.id, queued = true, fireTicks = fired });
            }

            void GivenBack(string what)
            {
                int wait = a.swornTick + GenDate.TicksPerDay * Feuds.ReturnDays * (a.feudReturns + 1) - now;
                if (a.feudReturns != Feuds.MaxReturns - 1 || wait != GenDate.TicksPerDay * Feuds.ReturnDays)
                    problems.Add($"{check} {what}: {a.feudReturns} returns used (expected {Feuds.MaxReturns - 1}), the next one in {wait.ToStringTicksToDays()}");
            }

            void Spent(string what)
            {
                if (a.feudReturns != Feuds.MaxReturns) problems.Add($"{check} {what} ({a.feudReturns} returns used)");
            }

            IncidentParms Raid()
            {
                IncidentParms raid = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                raid.faction = f;
                raid.points = Tuning.T.warlordMinPoints;
                raid.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
                raid.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
                raid.questTag = Revenge.QuestTag;
                return raid;
            }

            WorldParty Send(int homeId)
            {
                Queue(homeId, now);
                IncidentParms raid = Raid();
                return Bridge.TryDispatchRaid(IncidentDefOf.RaidEnemy, raid) ? WorldParty.All.FirstOrDefault(p => p.deferredParms == raid) : null;
            }

            void OnTheRoad(string what, Action<WorldParty> then)
            {
                WorldParty band = Send(town.ID);
                try
                {
                    if (band == null || band.originId != town.ID || band.lw_figureId != a.id)
                    {
                        problems.Add($"{check} {what}: no band of {town.Label} with its avenger set out (origin {band?.Origin?.Label ?? "none"}, rider {band?.lw_figureId ?? -1})");
                        return;
                    }
                    Spent("a return on the road was given back at departure");
                    then(band);
                }
                finally { band?.Disband(); }
            }

            // The real raid under another fighter bar; whoever came is taken off the map again, the avenger goes home.
            (bool came, bool led) Arrive(WorldParty band, int bar)
            {
                int was = Tuning.T.warlordMinFighters;
                HashSet<Pawn> pawnsBefore = map.mapPawns.AllPawnsSpawned.ToHashSet();
                HashSet<Lord> lordsBefore = map.lordManager.lords.ToHashSet();
                try
                {
                    Tuning.T.warlordMinFighters = bar;
                    band.Tile = map.Tile;
                    bool came = band.kind.Worker.ArrivedAtDestination(band);
                    return (came, a.pawn.Spawned);
                }
                finally
                {
                    Tuning.T.warlordMinFighters = was;
                    if (a.pawn.Spawned)
                    {
                        a.pawn.GetLord()?.RemovePawn(a.pawn);
                        a.pawn.DeSpawn();
                        Find.WorldPawns.PassToWorld(a.pawn);
                    }
                    foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(x => !pawnsBefore.Contains(x)).ToList())
                    {
                        p.GetLord()?.Notify_PawnLost(p, PawnLostCondition.Vanished);
                        p.DeSpawn();
                        Find.WorldPawns.PassToWorld(p); // not destroyed: a raid may bring the faction's leader
                    }
                    foreach (Lord lord in map.lordManager.lords.Where(l => !lordsBefore.Contains(l)).ToList()) map.lordManager.RemoveLord(lord);
                }
            }
        }

        /// <summary>Friendly visitors standing by the hunted colonist warn them of the feud.</summary>
        private static void FeudWarningCheck(LivingWorldComponent comp, Map map, Figure avenger, Pawn hunted)
        {
            Faction friend = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => FactionState.IsSimulated(x) && !x.HostileTo(Faction.OfPlayer)
                                                                                             && x.loadID != avenger.factionId && comp.StateFor(x)?.settlements.Count > 0);
            if (friend == null || !hunted.Spawned)
            {
                Log.Message("[LivingWorld:test] feud warning skipped (no friendly faction)");
                return;
            }
            if (!hunted.Awake()) RestUtility.WakeUp(hunted); // a sleeping colonist cannot be told (vanilla refuses the interaction)
            var pawns = new List<Pawn>();
            for (int i = 0; i < 2; i++)
            {
                Pawn p = null;
                // A visitor who cannot talk or has just spoken turns the warning into a coin toss; keep trying until one really can warn.
                for (int attempt = 0; attempt < 8 && p == null; attempt++)
                {
                    Pawn cand = TestPeople.New(friend.RandomPawnKind(), friend);
                    if (!CellFinder.TryFindRandomCellNear(hunted.Position, map, 3, c => c.Standable(map), out IntVec3 cell)) cell = hunted.Position;
                    GenSpawn.Spawn(cand, cell, map);
                    if (cand.RaceProps.Humanlike && cand.interactions != null && cand.interactions.CanInteractNowWith(hunted, LWInteractionDefOf.LW_VisitorFeudWarning)) p = cand;
                    else cand.DeSpawn();
                }
                if (p == null)
                {
                    problems.Add("feud: could not bring two visitors who can talk and have not spoken");
                    return;
                }
                pawns.Add(p);
            }
            var lord = LordMaker.MakeNewLord(friend, new LordJob_VisitColony(friend, map.Center), map, pawns);
            var home = comp.StateFor(friend).settlements[0].Settlement;
            comp.contexts.Add(new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = home.ID, originName = home.Label, factionId = friend.loadID,
                                                    lordId = lord.loadID, createdTicks = Find.TickManager.TicksGame - GenDate.TicksPerHour * 4 });
            int before = VisitorStories.StatFeudWarnings;
            VisitorStories.TestWarnAlways = true;
            VisitorStories.HourlyTick(comp);
            VisitorStories.TestWarnAlways = false;
            Log.Message($"[LivingWorld:test] feud: visitors' warnings {before} -> {VisitorStories.StatFeudWarnings}");
            if (VisitorStories.StatFeudWarnings <= before)
                foreach (Pawn t in pawns)
                    Log.Message($"[LivingWorld:test] feud warning diag: teller {t.LabelShort} spawned={t.Spawned} lord={t.GetLord()?.LordJob?.GetType().Name} recent={t.interactions?.InteractedTooRecentlyToInteract()} " +
                                $"canTalkHunted={t.interactions?.CanInteractNowWith(hunted, LWInteractionDefOf.LW_VisitorFeudWarning)} dist={(t.Position - hunted.Position).LengthHorizontal:F1} " +
                                $"hunted awake={hunted.Awake()} downed={hunted.Downed} mental={hunted.InMentalState} faction hostile={friend.HostileTo(Faction.OfPlayer)} ctxWarned={comp.contexts.LastOrDefault()?.warnedOfFeud}");
            if (VisitorStories.StatFeudWarnings <= before) problems.Add("feud: visitors standing by the hunted colonist gave no warning");
        }

        /// <summary>Downed by the avenger's band, the hunted colonist dies: of blood loss, the band's revenge; of anything else, a moot
        /// oath.</summary>
        private static void BleedOutCheck(LivingWorldComponent comp, Faction f)
        {
            Settlement town = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Faction == f);
            if (town == null) return;
            Figure Sworn(Pawn hunted)
            {
                Pawn a = PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true));
                Find.WorldPawns.PassToWorld(a);
                Figure fig = Figures.Register(a, FigureRole.Traveller, town);
                if (fig == null) return null;
                fig.nemesis = hunted;
                fig.nemesisName = hunted.LabelShort;
                fig.avenges = "test";
                fig.nemesisDownedTick = Find.TickManager.TicksGame;
                return fig;
            }
            Pawn h1 = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer), h2 = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            Figure f1 = Sworn(h1), f2 = Sworn(h2);
            if (f1 == null || f2 == null)
            {
                problems.Add("feud: bleed-out check could not register its avengers");
                return;
            }
            int avenged = Feuds.StatAvenged;
            Hediff disease = HediffMaker.MakeHediff(HediffDefOf.Malnutrition, h1);
            Feuds.Notify_ColonistDied(comp, h1, null, disease);
            bool mootRight = Feuds.StatAvenged == avenged && !f1.FeudOpen;
            Feuds.Notify_ColonistDied(comp, h2, null, HediffMaker.MakeHediff(HediffDefOf.BloodLoss, h2));
            bool bleedRight = Feuds.StatAvenged == avenged + 1 && !f2.FeudOpen;
            Log.Message($"[LivingWorld:test] feud: died of something else -> moot={mootRight}; bled out -> avenged={bleedRight}");
            if (!mootRight) problems.Add("feud: a death of something else after the downing counted as vengeance");
            if (!bleedRight) problems.Add("feud: bleeding out after the band's downing did not count as vengeance");
            h1.Destroy();
            h2.Destroy();
            foreach (Figure x in new[] { f1, f2 })
            {
                comp.figures.Remove(x);
                if (Find.WorldPawns.Contains(x.pawn)) Find.WorldPawns.RemovePawn(x.pawn);
                x.pawn.Destroy();
            }
        }

        /// <summary>A fresh warlord of the town, slain by the colonist; returns the avenger (or null).</summary>
        internal static Figure Swear(Settlement home, Pawn slayer, float age, out Pawn fallen)
        {
            Figures.FindFor(home.ID, FigureRole.Warlord)?.pawn?.Kill(null);
            var request = new PawnGenerationRequest(home.Faction.RandomPawnKind(), home.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: age, fixedChronologicalAge: age);
            fallen = PawnGenerator.GeneratePawn(request);
            Find.WorldPawns.PassToWorld(fallen);
            Figures.Register(fallen, FigureRole.Warlord, home);
            fallen.Kill(new DamageInfo(DamageDefOf.Cut, 500f, instigator: slayer));
            Figure next = Figures.FindFor(home.ID, FigureRole.Warlord);
            return next != null && next.FeudOpen ? next : null;
        }

        /// <summary>The new colonist left a parent in their home town: a visit, then the town falls and the parent with it.</summary>
        private static void KinChecks(LivingWorldComponent comp, Map map, Pawn colonist)
        {
            Figure kin = comp.figures.FirstOrDefault(x => x.role == FigureRole.Kin && x.kinOfId == colonist.thingIDNumber);
            bool related = kin != null && colonist.relations.DirectRelationExists(PawnRelationDefOf.Parent, kin.pawn);
            Log.Message($"[LivingWorld:test] kin: {colonist.LabelShort}'s parent {kin?.name} in {kin?.homeName}, related={related}");
            if (kin == null || !related)
            {
                problems.Add("kin: the new colonist has no parent in their home town");
                return;
            }
            var home = LivingWorldComponent.WorldObjectById(kin.homeId) as RimWorld.Planet.Settlement;
            Faction f = kin.pawn.Faction;
            if (f.PlayerGoodwill < 30) f.TryAffectGoodwillWith(Faction.OfPlayer, 30 - f.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
            var pawns = new List<Pawn>();
            for (int i = 0; i < 3; i++)
            {
                Pawn p = TestPeople.New(f.RandomPawnKind(), f);
                CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell);
                GenSpawn.Spawn(p, cell, map);
                pawns.Add(p);
            }
            var lord = Verse.AI.Group.LordMaker.MakeNewLord(f, new LordJob_VisitColony(f, map.Center), map, pawns);
            Figures.Notify_GroupArrived(lord, new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = kin.homeId, originName = kin.homeName, factionId = f.loadID, lordId = lord.loadID });
            Log.Message($"[LivingWorld:test] kin: parent came to visit={kin.pawn.Spawned}");
            if (!kin.pawn.Spawned) problems.Add("kin: the parent did not come with their town's visitors");
            if (kin.pawn.Spawned)
            {
                kin.pawn.GetLord()?.RemovePawn(kin.pawn);
                kin.pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(kin.pawn);
            }
            Kin.Notify_HomeRazed(home);
            bool grief = colonist.needs?.mood?.thoughts.memories.Memories.Any(m => m.def.defName.Contains("Died") && m.otherPawn == kin.pawn) == true;
            Log.Message($"[LivingWorld:test] kin: town razed, parent dead={kin.pawn.Dead}, colonist grieves={grief}");
            if (!kin.pawn.Dead) problems.Add("kin: the parent survived a forced death");
        }

        /// <summary>The freed captive is a figure of their town and comes back with its visitors, bringing a gift.</summary>
        private static void FreedReturns(LivingWorldComponent comp, Map map, Pawn freed, Faction f)
        {
            Figure fig = Figures.Of(freed);
            if (fig == null || fig.role != FigureRole.Freed)
            {
                problems.Add("freed captive not remembered as a figure");
                return;
            }
            if (freed.Spawned) freed.DeSpawn();
            if (!Find.WorldPawns.Contains(freed)) Find.WorldPawns.PassToWorld(freed);
            if (f.PlayerGoodwill < 30) f.TryAffectGoodwillWith(Faction.OfPlayer, 30 - f.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
            // Counted before the group: making its lord already runs the arrival hook.
            int silver = Demands.ColonySilver(map), before = Figures.StatFreedReturns;
            var pawns = new List<Pawn>();
            for (int i = 0; i < 3; i++)
            {
                Pawn p = TestPeople.New(f.RandomPawnKind(), f);
                CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell);
                GenSpawn.Spawn(p, cell, map);
                pawns.Add(p);
            }
            var lord = Verse.AI.Group.LordMaker.MakeNewLord(f, new LordJob_VisitColony(f, map.Center), map, pawns);
            var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = fig.homeId, originName = fig.homeName, factionId = f.loadID, lordId = lord.loadID };
            Log.Message($"[LivingWorld:test] prisoners: freed {freed.LabelShort} before the visit: spawned={freed.Spawned} worldPawn={Find.WorldPawns.Contains(freed)} faction={freed.Faction?.Name} available={fig.Available} home={fig.homeName} figuresForHome={comp.figures.Count(x => x.homeId == fig.homeId && x.role == FigureRole.Freed)}");
            Figures.TestForceFreed = true;
            if (!freed.Spawned) Figures.Notify_GroupArrived(lord, ctx); // the lord's own arrival may have brought them: told twice, a traveller takes their place
            Figures.TestForceFreed = false;
            Log.Message($"[LivingWorld:test] prisoners: freed {freed.LabelShort} came back={freed.Spawned} with a gift: silver {silver}->{Demands.ColonySilver(map)}");
            if (Figures.StatFreedReturns == before || !freed.Spawned) problems.Add("the freed captive did not come back with their town's visitors");
        }

        private static int ForbiddenSilver(Map map) => map.listerThings.ThingsOfDef(ThingDefOf.Silver).Where(t => t.Spawned && t.IsForbidden(Faction.OfPlayer)).Sum(t => t.stackCount);

        /// <summary>Pay dropped on a forbidden part-stack (the crash site's own silver) lies beside it, where the colony can use it.</summary>
        private static void PayBesideForbidden(Map map)
        {
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 15, c => c.Standable(map) && c.GetFirstItem(map) == null, out IntVec3 spot))
            {
                problems.Add("plea: SKIP no free cell for a forbidden stack of silver");
                return;
            }
            const int pay = 225, lying = 300;
            Thing locked = ThingMaker.MakeThing(ThingDefOf.Silver);
            locked.stackCount = lying;
            GenSpawn.Spawn(locked, spot, map);
            locked.SetForbidden(true, false);
            int before = Demands.ColonySilver(map);
            Thing coins = ThingMaker.MakeThing(ThingDefOf.Silver);
            coins.stackCount = pay;
            bool placed = Commissions.SilverPlacer(coins, spot, map, null);
            int got = Demands.ColonySilver(map) - before;
            Log.Message($"[LivingWorld:test] pleas: {pay} silver paid onto a forbidden stack of {lying}: placed={placed}, usable {got}, forbidden stack {locked.stackCount}");
            if (!placed || got != pay || locked.stackCount != lying) problems.Add($"plea: only {got} of {pay} silver paid beside a forbidden stack is usable");
            if (got > 0) Demands.TakeColonySilver(map, got);
            if (!locked.Destroyed) locked.Destroy();
        }

        /// <summary>Visitors from a starving town buy meals; one from a sacked town asks to stay and joins.</summary>
        private static void Pleas(LivingWorldComponent comp, Map map)
        {
            Faction friend = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => FactionState.IsSimulated(x) && !x.HostileTo(Faction.OfPlayer)
                                                                                             && Bridge.CanSendVisitors(x) && comp.StateFor(x)?.settlements.Count > 0);
            if (friend == null)
            {
                problems.Add("pleas: no friendly faction for the fighter contracts");
                return;
            }
            Verse.AI.Group.Lord Group(HomeStory story, out IncidentContext ctx)
            {
                var pawns = new List<Pawn>();
                for (int i = 0; i < 3; i++)
                {
                    Pawn p = TestPeople.New(friend.RandomPawnKind(), friend);
                    CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell);
                    GenSpawn.Spawn(p, cell, map);
                    pawns.Add(p);
                }
                var lord = Verse.AI.Group.LordMaker.MakeNewLord(friend, new LordJob_VisitColony(friend, map.Center), map, pawns);
                var home = comp.StateFor(friend).settlements[0].Settlement;
                ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = home.ID, originName = home.Label, factionId = friend.loadID,
                                            lordId = lord.loadID, createdTicks = Find.TickManager.TicksGame - GenDate.TicksPerHour * 4, story = (byte)story };
                Bridge.ContextOf(lord).originId = home.ID; // the group's own record names the nearest town of its people
                return lord;
            }
            PayBesideForbidden(map);
            VisitorPleas.TestAlways = true;
            Kin.TestAlways = true;
            // The better meals lie there first: the visitors pay for simple ones and must not carry these off.
            Thing fine = ThingMaker.MakeThing(ThingDefOf.MealFine);
            fine.stackCount = 5;
            GenPlace.TryPlaceThing(fine, map.Center, map, ThingPlaceMode.Near);
            Thing meals = ThingMaker.MakeThing(ThingDefOf.MealSimple);
            meals.stackCount = 12;
            GenPlace.TryPlaceThing(meals, map.Center, map, ThingPlaceMode.Near);
            var hungry = Group(HomeStory.Starving, out IncidentContext c1);
            int silver = Demands.ColonySilver(map), forbidden = ForbiddenSilver(map);
            VisitorPleas.TryPlea(comp, c1, hungry);
            ChoiceLetter_VisitorPlea food = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_VisitorPlea>().LastOrDefault(l => l.kind == PleaKind.BuyFood);
            if (food == null) problems.Add("plea: starving visitors did not ask for food");
            else
            {
                int FineMeals() => VisitorPleas.ColonyMeals(map).Where(m => m.def == ThingDefOf.MealFine).Sum(m => m.stackCount);
                int fineBefore = FineMeals();
                food.Choices.First().action();
                if (fineBefore < 5 || FineMeals() != fineBefore) problems.Add($"plea: fine meals {fineBefore} -> {FineMeals()}, sold at the price of simple ones");
                Log.Message($"[LivingWorld:test] pleas: food sold for {food.silver}, silver {silver}->{Demands.ColonySilver(map)}, forbidden {forbidden}->{ForbiddenSilver(map)}");
                if (Demands.ColonySilver(map) != silver + food.silver) problems.Add("plea: food not paid");
                if (food.silver < VisitorPleas.Meals * 10) problems.Add($"plea: {VisitorPleas.Meals} meals priced at only {food.silver} silver");
            }
            var shaken = Group(HomeStory.Sacked, out IncidentContext c2);
            VisitorPleas.TryPlea(comp, c2, shaken);
            ChoiceLetter_VisitorPlea refuge = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_VisitorPlea>().LastOrDefault(l => l.kind == PleaKind.Refuge);
            if (refuge == null) problems.Add("plea: sacked-town visitors did not ask for refuge");
            else
            {
                refuge.Choices.First().action();
                Log.Message($"[LivingWorld:test] pleas: {refuge.asker?.LabelShort} asked to stay, now colonist={refuge.asker?.Faction == Faction.OfPlayer}");
                if (refuge.asker?.Faction != Faction.OfPlayer) problems.Add("plea: the refugee did not join");
                else KinChecks(comp, map, refuge.asker);
            }
            var calm = Group((HomeStory)3, out IncidentContext c4); // saved before local fighting had its own story
            int pleas = VisitorPleas.StatPleas;
            VisitorPleas.TryPlea(comp, c4, calm);
            if ((HomeStory)c4.story != HomeStory.PeopleAtWar || c4.pleaAsked || VisitorPleas.StatPleas != pleas)
                problems.Add("plea: an old faction war was treated as fighting at the town");
            var warring = Group(HomeStory.War, out IncidentContext c3);
            Pawn witness = warring.ownedPawns.FirstOrDefault(p => p.needs?.mood != null);
            if (witness != null) VisitorStories.ApplyArrivalStory(witness, c3.story);
            var oldWar = LWThoughtDefOf.LW_Visitor_HomeAtWar.stages[0];
            if (witness?.needs.mood.thoughts.memories.Memories.Any(m => m.def.defName == "LW_Visitor_WarAtTown") != true
                || (oldWar.untranslatedLabel ?? oldWar.label) != "my people are at war")
                problems.Add("plea: local fighting and older war memories need distinct thoughts");
            VisitorPleas.TryPlea(comp, c3, warring);
            ChoiceLetter_VisitorPlea merc = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_VisitorPlea>().LastOrDefault(l => l.kind == PleaKind.Mercenary);
            if (merc == null) problems.Add("plea: visitors from a town at war did not ask for a fighter");
            else
            {
                Pawn fighter = merc.asker;
                int silverBefore = Demands.ColonySilver(map);
                merc.Choices.First().action();
                WorldParty party = WorldParty.All.FirstOrDefault(p => p.Passengers.Contains(fighter));
                Log.Message($"[LivingWorld:test] merc: {fighter?.LabelShort} left with a party={party != null}, spawned={fighter?.Spawned}");
                if (party == null) problems.Add("mercenary: the fighter did not leave with a party");
                else
                {
                    // A colonist away with the party keeps the game from ending.
                    Find.GameEnder.gameEnding = true;
                    Patch_GameEnder_CheckOrUpdateGameOver.Postfix(Find.GameEnder);
                    if (Find.GameEnder.gameEnding) problems.Add("mercenary: the game would end with a colonist away");
                    Find.GameEnder.gameEnding = false;
                    int hurtBefore = fighter.health.hediffSet.hediffs.Count(h => h is Hediff_Injury);
                    Mercenaries.TestOutcome = 1; // wounded
                    PlayerDiplomacy.Answer(party);
                    Mercenaries.TestOutcome = -1;
                    PlayerDiplomacy.Notify_Home(party);
                    party.Disband();
                    int hurt = fighter.health.hediffSet.hediffs.Count(h => h is Hediff_Injury);
                    Log.Message($"[LivingWorld:test] merc: back home={fighter.Spawned}, wounds {hurtBefore}->{hurt}, silver {silverBefore}->{Demands.ColonySilver(map)}");
                    if (!fighter.Spawned || fighter.Dead) problems.Add("mercenary: the fighter did not come home");
                    if (hurt <= hurtBefore) problems.Add("mercenary: a wounded outcome left no wounds");
                    if (fighter.health.hediffSet.hediffs.Any(h => h is Hediff_Injury && h.TendableNow())) problems.Add("mercenary: field wounds came home untended");
                    if (merc.silver <= 0 || Demands.ColonySilver(map) != silverBefore + merc.silver)
                        problems.Add($"mercenary: wounded fighter brought {Demands.ColonySilver(map) - silverBefore} of {merc.silver}");
                }
                StrandedCheck(map, merc, problems);
                FlightCheck(map, problems);
            }
            VisitorPleas.TestAlways = false;
            Kin.TestAlways = false;
            for (int outcome = 0; outcome < 3; outcome++) Wages(map, friend, c3.originId, outcome);
        }

        /// <summary>A party removed with no map to walk into: the colonist goes on as a caravan, never destroyed.</summary>
        private static void StrandedCheck(Map map, ChoiceLetter_VisitorPlea merc, List<string> problems)
        {
            Pawn second = Mercenaries.BestFighter(map);
            Settlement town = LivingWorldComponent.WorldObjectById(merc.homeId) as Settlement;
            if (second == null || town == null)
            {
                Log.Message($"[LivingWorld:test] merc: stranded check skipped (fighter={second != null}, town={town != null})");
                return;
            }
            WorldParty party = Mercenaries.Hire(second, merc.faction, town, 100);
            if (party == null)
            {
                problems.Add("mercenary: second hire failed");
                return;
            }
            // Employer gone (or hostile) by arrival: no fight, no roll.
            int fights = Mercenaries.StatFights;
            var life = town.GetComponent<CompSettlementLife>();
            float garrison = life.garrison;
            Mercenaries.Fight(LivingWorldComponent.Instance, party, null);
            if (Mercenaries.StatFights != fights || second.Dead || life.garrison != garrison || party.silver != 0f)
                problems.Add("mercenary: fought, added garrison or got paid for an employer that was gone");
            party.ReleaseToWorld();
            Caravan caravan = second.GetCaravan();
            Log.Message($"[LivingWorld:test] merc: stranded -> caravan={caravan != null}, dead={second.Dead}, destroyed={second.Destroyed}");
            if (caravan == null || second.Dead || second.Destroyed) problems.Add("mercenary: a stranded colonist did not go on as a caravan");
            party.Disband();
            if (caravan != null) CaravanEnterMapUtility.Enter(caravan, map, CaravanEnterMode.Edge);
        }
    }
}
