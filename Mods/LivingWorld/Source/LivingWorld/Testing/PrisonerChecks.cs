using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "prisoners": three captives of a hostile faction. One is ransomed (offer letter, accept: silver in, captive
    /// gone home), one dies in captivity (grudge, chronicle, the town's visitors will hold it against the colony), one is
    /// set free (chronicle, kind words at home).
    /// </summary>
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
            // Generating the custody colonists recomputes the player's primary ideology.
            // Snapshot the actual save state, including all the prisoners fixtures, in WorldChecks.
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

        private static Pawn Capture(Faction f, Map map)
        {
            Pawn p = PawnGenerator.GeneratePawn(f.RandomPawnKind(), f);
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
            Pawn ransomed = Capture(f, map), dying = Capture(f, map), freed = Capture(f, map);
            if (comp.prisoners.Count != 3) problems.Add($"captives recorded: {comp.prisoners.Count} of 3");
            // Ransom: offered now, accepted.
            Prisoners.TestOfferNow = true;
            int letters = Find.LetterStack.LettersListForReading.Count;
            Prisoners.DailyCheck(comp);
            Prisoners.TestOfferNow = false;
            ChoiceLetter_Ransom offer = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_Ransom>().FirstOrDefault(l => l.prisoner == ransomed);
            int silverBefore = Demands.ColonySilver(map);
            if (offer == null) problems.Add($"no ransom offer (letters {letters} -> {Find.LetterStack.LettersListForReading.Count}, offers {Prisoners.StatOffers})");
            else
            {
                offer.Choices.First().action();
                Log.Message($"[LivingWorld:test] prisoners: ransom {offer.amount} for {ransomed.LabelShort}: silver {silverBefore}->{Demands.ColonySilver(map)}, prisoner={ransomed.IsPrisonerOfColony} spawned={ransomed.Spawned}");
                if (Demands.ColonySilver(map) != silverBefore + offer.amount || ransomed.IsPrisonerOfColony || ransomed.Spawned) problems.Add("ransom: silver or release wrong");
            }
            // Dies in captivity.
            float grudge = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
            int chronicle = comp.chronicle.Count;
            dying.Kill(null);
            // Set free.
            freed.guest.SetGuestStatus(null);
            Prisoners.DailyCheck(comp);
            float grudgeAfter = Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer);
            var home = LivingWorldComponent.WorldObjectById(comp.prisoners.Count == 0 ? -1 : comp.prisoners[0].homeId);
            Log.Message($"[LivingWorld:test] prisoners: grudge {grudge:F0}->{grudgeAfter:F0}, chronicle +{comp.chronicle.Count - chronicle}, records left {comp.prisoners.Count}");
            if (comp.chronicle.Count - chronicle < 2) problems.Add("death in captivity and release not both chronicled");
            if (comp.prisoners.Count != 0) problems.Add($"{comp.prisoners.Count} prisoner records left");
            // The town now has news of the colony's captives for its visitors.
            int towns = comp.activeSettlements.Count(s => s.captiveNews != CaptiveNews.None);
            if (towns == 0) problems.Add("no town heard of its captives");
            FreedReturns(comp, map, freed, f);
            Pleas(comp, map);
            WoundCheck();
            RaidStoryChecks(comp);
            FeudChecks(comp, map, f);
            CareerChecks(comp, map, f);
            HostageChecks(comp, map, f);
            AbroadChecks(comp, map);
            BountyChecks(comp, map);
            WarDeadChecks(comp, map);
        }

        /// <summary>
        /// The colony's raid on a town map (V8) is a story its visitors tell, for a fortnight; not for a town the colony holds as a tributary.
        /// </summary>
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
                // DailyCheck and the figure cap must act only on these fixtures.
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
            // A merchant prince brings a heavier purse when leading their caravan in.
            Figure prince = Figures.FindFor(town.ID, FigureRole.Merchant);
            if (prince != null && map != null)
            {
                prince.visits = Careers.PrinceVisits;
                if (Find.WorldPawns.Contains(prince.pawn)) Find.WorldPawns.RemovePawn(prince.pawn);
                if (!CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 at)) at = map.Center;
                GenSpawn.Spawn(prince.pawn, at, map);
                int before = prince.pawn.inventory.innerContainer.TotalStackCountOfDef(ThingDefOf.Silver);
                Careers.Notify_Led(prince);
                int after = prince.pawn.inventory.innerContainer.TotalStackCountOfDef(ThingDefOf.Silver);
                Log.Message($"[LivingWorld:test] careers: merchant prince purse {before} -> {after}");
                if (after < before + 300) problems.Add("careers: a merchant prince brought no extra silver");
                prince.pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(prince.pawn);
            }
            DreadCareerCheck(comp, map, f);

            // Vanilla must not reuse a retired parent as some group's random pawn.
            var isValid = HarmonyLib.AccessTools.Method(typeof(PawnGenerator), "IsValidCandidateToRedress");
            bool reusable = (bool)isValid.Invoke(null, new object[] { old, new PawnGenerationRequest(old.kindDef, f) });
            Log.Message($"[LivingWorld:test] careers: retired parent reusable by vanilla = {reusable}");
            if (reusable) problems.Add("careers: vanilla may reuse a retired parent as a random pawn");
            // With notable people off, nobody retires (no heir could be registered): the figure carries on unchanged.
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
            // Retiring with the list full: the retiree (the heir's parent) must survive the pruning that registering the heir does.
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
                // Several at once at the cap: every successor's parent must still be a registered figure.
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
                Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(f.RandomPawnKind(), f, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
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

        /// <summary>
        /// Blood feuds: a colonist slays a warlord, the warlord's child swears to kill them; the avenger downed by that
        /// colonist bleeds out on the map, which ends it (and the town swears no new feud for a while); a second feud
        /// ends with the avenger's revenge on another colonist.
        /// </summary>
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
                // The colony talks about it, the hunted one most.
                InteractionDef talk = DefDatabase<InteractionDef>.GetNamed("LW_TalkFeud");
                float hunted = talk.Worker.RandomSelectionWeight(slayer, second), other = talk.Worker.RandomSelectionWeight(second, slayer);
                Log.Message($"[LivingWorld:test] feud: talk weight hunted {hunted:F2}, other {other:F2}");
                if (other <= 0f || hunted <= other) problems.Add("feud: the colony does not talk about the feud (the hunted one most)");
                // Downed by the slayer on the colony's map, then bleeds out (no instigator): the feud ends.
                int ended = Feuds.StatEnded;
                if (!CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(map), map, 0f, out IntVec3 cell)) cell = map.Center;
                if (Find.WorldPawns.Contains(avenger.pawn)) Find.WorldPawns.RemovePawn(avenger.pawn);
                GenSpawn.Spawn(avenger.pawn, cell, map);
                avenger.downedBy = slayer;
                avenger.pawn.Kill(null);
                if (Feuds.StatEnded != ended + 1) problems.Add("feud: the avenger bleeding out after the slayer downed them did not end the feud");
                if (!Legends.Of(comp, slayer).Any(d => d.text.Contains(avenger.name))) problems.Add("feud: no deed for ending it");
                if (slayer.needs?.mood != null && !slayer.needs.mood.thoughts.memories.Memories.Any(m => m.def == LWThoughtDefOf.LW_FeudOver)) problems.Add("feud: no relief when it ended");
                // The town has had enough: its next warlord slain by the colony swears no new feud yet.
                int sworn = Feuds.StatSworn;
                Swear(home, slayer, 52f, out _);
                if (Feuds.StatSworn != sworn) problems.Add("feud: a new feud right after one ended");
            }
            // A second feud ends with the avenger's revenge.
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
            FeudConqueredHome(comp, f, slayer);
            BleedOutCheck(comp, f);
            // A third feud is settled with a blood price carried by an envoy.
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
            Settlement lost = towns[0];
            var request = new PawnGenerationRequest(f.RandomPawnKind(), f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: 50f, fixedChronologicalAge: 50f);
            Pawn old = PawnGenerator.GeneratePawn(request);
            Find.WorldPawns.PassToWorld(old);
            Figure fallen = Figures.Register(old, FigureRole.Warlord, lost);
            SettlementOps.Capture(lost, other);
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
            Feuds.DailyCheck(comp);
            Log.Message($"[LivingWorld:test] feud: {a.name} returns={a.feudReturns}, pending revenge={comp.revenge.Count} (open={a.FeudOpen} alive={a.Alive} hostile={f.HostileTo(Faction.OfPlayer)} defeated={f.defeated} sworn={a.swornTick} now={Find.TickManager.TicksGame} nemesisFaction={a.nemesis?.Faction?.Name})");
            if (a.feudReturns != 1 || comp.revenge.Count != 1) problems.Add("feud: an open feud did not bring the avenger back");
            // Hunting: on the map with their nemesis, the avenger's combat AI keeps the nemesis as its target.
            if (Find.WorldPawns.Contains(a.pawn)) Find.WorldPawns.RemovePawn(a.pawn);
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 at)) at = map.Center;
            GenSpawn.Spawn(a.pawn, at, map);
            Feuds.Hunters[a.pawn] = slayer;
            a.pawn.mindState.duty = new Verse.AI.PawnDuty(DutyDefOf.AssaultColony);
            Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(a.pawn);
            Log.Message($"[LivingWorld:test] feud: hunting target {a.pawn.mindState.enemyTarget?.LabelShort} (nemesis {slayer.LabelShort})");
            if (a.pawn.mindState.enemyTarget != slayer) problems.Add("feud: the avenger does not target the slayer");
            // Breaking off (exit duty): the hunt must not keep them on the map.
            a.pawn.mindState.enemyTarget = null;
            a.pawn.mindState.duty = new Verse.AI.PawnDuty(DutyDefOf.ExitMapBestAndDefendSelf);
            Patch_AIFightEnemy_UpdateEnemyTarget_Feuds.Postfix(a.pawn);
            if (a.pawn.mindState.enemyTarget == slayer) problems.Add("feud: a fleeing avenger is still forced onto the slayer");
            a.pawn.mindState.duty = null;
            // Recovering from a downing forgets who did it.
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
                Feuds.DailyCheck(comp);
                int pending = comp.revenge.Count;
                Feuds.Settle(comp, f, 0);
                Log.Message($"[LivingWorld:test] feud: return pending {pending} -> {comp.revenge.Count} after the blood price");
                if (pending != 1 || comp.revenge.Count != 0) problems.Add("feud: a settled feud's return raid is still pending");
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
            var pawns = new List<Pawn>();
            for (int i = 0; i < 2; i++)
            {
                Pawn p = PawnGenerator.GeneratePawn(friend.RandomPawnKind(), friend);
                if (!CellFinder.TryFindRandomCellNear(hunted.Position, map, 3, c => c.Standable(map), out IntVec3 cell)) cell = hunted.Position;
                GenSpawn.Spawn(p, cell, map);
                pawns.Add(p);
            }
            var lord = LordMaker.MakeNewLord(friend, new LordJob_VisitColony(friend, map.Center), map, pawns);
            var home = comp.StateFor(friend).settlements[0].Settlement;
            comp.contexts.Add(new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = home.ID, originName = home.Label, factionId = friend.loadID,
                                                    lordId = lord.loadID, createdTicks = Find.TickManager.TicksGame - GenDate.TicksPerHour * 4 });
            int before = VisitorStories.StatFeudWarnings;
            if (!hunted.Awake()) RestUtility.WakeUp(hunted); // a sleeping colonist cannot be told (vanilla refuses the interaction)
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

        /// <summary>Downed by the avenger's band, the hunted colonist dies: of blood loss, the band's revenge; of anything else, a moot oath.</summary>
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
            Pawn h1 = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer), h2 = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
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
            // Leave no stray figures behind for the rest of the run.
            foreach (Figure x in new[] { f1, f2 })
            {
                comp.figures.Remove(x);
                if (Find.WorldPawns.Contains(x.pawn)) Find.WorldPawns.RemovePawn(x.pawn);
                x.pawn.Destroy();
            }
        }

        /// <summary>A fresh warlord of the town, slain by the colonist; returns the avenger (or null).</summary>
        private static Figure Swear(Settlement home, Pawn slayer, float age, out Pawn fallen)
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
                Pawn p = PawnGenerator.GeneratePawn(f.RandomPawnKind(), f);
                CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell);
                GenSpawn.Spawn(p, cell, map);
                pawns.Add(p);
            }
            var lord = Verse.AI.Group.LordMaker.MakeNewLord(f, new LordJob_VisitColony(f, map.Center), map, pawns);
            Figures.Notify_GroupArrived(lord, new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = kin.homeId, originName = kin.homeName, factionId = f.loadID, lordId = lord.loadID });
            Log.Message($"[LivingWorld:test] kin: parent came to visit={kin.pawn.Spawned}");
            if (!kin.pawn.Spawned) problems.Add("kin: the parent did not come with their town's visitors");
            // Back home, then the town falls.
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
            // Home again, and their people now friendly enough to visit.
            if (freed.Spawned) freed.DeSpawn();
            if (!Find.WorldPawns.Contains(freed)) Find.WorldPawns.PassToWorld(freed);
            if (f.PlayerGoodwill < 30) f.TryAffectGoodwillWith(Faction.OfPlayer, 30 - f.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
            // Counted before the group exists: making its lord already runs the arrival hook (the captive may come then).
            int silver = Demands.ColonySilver(map), before = Figures.StatFreedReturns;
            var pawns = new List<Pawn>();
            for (int i = 0; i < 3; i++)
            {
                Pawn p = PawnGenerator.GeneratePawn(f.RandomPawnKind(), f);
                CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell);
                GenSpawn.Spawn(p, cell, map);
                pawns.Add(p);
            }
            var lord = Verse.AI.Group.LordMaker.MakeNewLord(f, new LordJob_VisitColony(f, map.Center), map, pawns);
            var ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = fig.homeId, originName = fig.homeName, factionId = f.loadID, lordId = lord.loadID };
            Log.Message($"[LivingWorld:test] prisoners: freed {freed.LabelShort} before the visit: spawned={freed.Spawned} worldPawn={Find.WorldPawns.Contains(freed)} faction={freed.Faction?.Name} available={fig.Available} home={fig.homeName} figuresForHome={comp.figures.Count(x => x.homeId == fig.homeId && x.role == FigureRole.Freed)}");
            Figures.TestForceFreed = true;
            Figures.Notify_GroupArrived(lord, ctx);
            Figures.TestForceFreed = false;
            Log.Message($"[LivingWorld:test] prisoners: freed {freed.LabelShort} came back={freed.Spawned} with a gift: silver {silver}->{Demands.ColonySilver(map)}");
            if (Figures.StatFreedReturns == before || !freed.Spawned) problems.Add("the freed captive did not come back with their town's visitors");
        }

        /// <summary>Visitors from a starving town buy meals; one from a sacked town asks to stay and joins.</summary>
        private static void Pleas(LivingWorldComponent comp, Map map)
        {
            Faction friend = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => FactionState.IsSimulated(x) && !x.HostileTo(Faction.OfPlayer)
                                                                                             && Bridge.CanSendVisitors(x) && comp.StateFor(x)?.settlements.Count > 0);
            if (friend == null)
            {
                Log.Message("[LivingWorld:test] pleas: no friendly faction (skipped)");
                return;
            }
            Verse.AI.Group.Lord Group(HomeStory story, out IncidentContext ctx)
            {
                var pawns = new List<Pawn>();
                for (int i = 0; i < 3; i++)
                {
                    Pawn p = PawnGenerator.GeneratePawn(friend.RandomPawnKind(), friend);
                    CellFinder.TryFindRandomCellNear(map.Center, map, 10, c => c.Standable(map), out IntVec3 cell);
                    GenSpawn.Spawn(p, cell, map);
                    pawns.Add(p);
                }
                var lord = Verse.AI.Group.LordMaker.MakeNewLord(friend, new LordJob_VisitColony(friend, map.Center), map, pawns);
                var home = comp.StateFor(friend).settlements[0].Settlement;
                ctx = new IncidentContext { id = comp.NextId(), kind = ContextKind.Visit, originId = home.ID, originName = home.Label, factionId = friend.loadID,
                                            lordId = lord.loadID, createdTicks = Find.TickManager.TicksGame - GenDate.TicksPerHour * 4, story = (byte)story };
                return lord;
            }
            VisitorPleas.TestAlways = true;
            Kin.TestAlways = true;
            // Food: give the colony meals first.
            Thing meals = ThingMaker.MakeThing(ThingDefOf.MealSimple);
            meals.stackCount = 12;
            GenPlace.TryPlaceThing(meals, map.Center, map, ThingPlaceMode.Near);
            var hungry = Group(HomeStory.Starving, out IncidentContext c1);
            int silver = Demands.ColonySilver(map);
            VisitorPleas.TryPlea(comp, c1, hungry);
            ChoiceLetter_VisitorPlea food = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_VisitorPlea>().LastOrDefault(l => l.kind == PleaKind.BuyFood);
            if (food == null) problems.Add("plea: starving visitors did not ask for food");
            else
            {
                food.Choices.First().action();
                Log.Message($"[LivingWorld:test] pleas: food sold for {food.silver}, silver {silver}->{Demands.ColonySilver(map)}");
                if (Demands.ColonySilver(map) != silver + food.silver) problems.Add("plea: food not paid");
                if (food.silver < VisitorPleas.Meals * 10) problems.Add($"plea: {VisitorPleas.Meals} meals priced at only {food.silver} silver");
            }
            // Refuge.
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
            // Mercenary contract: visitors from a town at war hire the colony's best fighter.
            var warring = Group(HomeStory.War, out IncidentContext c3);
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
                    // A colonist away with the party keeps the game from ending (as if the rest of the colony fell).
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
                    if (Demands.ColonySilver(map) <= silverBefore) problems.Add("mercenary: no pay brought home");
                }
                StrandedCheck(map, merc, problems);
                FlightCheck(map, problems);
            }
            VisitorPleas.TestAlways = false;
            Kin.TestAlways = false;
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
            // The employer gone (or turned hostile) by the time they arrive: no fight, no roll.
            int fights = Mercenaries.StatFights;
            Mercenaries.Fight(LivingWorldComponent.Instance, party, null);
            if (Mercenaries.StatFights != fights || second.Dead) problems.Add("mercenary: fought for an employer that was gone");
            party.ReleaseToWorld();
            Caravan caravan = second.GetCaravan();
            Log.Message($"[LivingWorld:test] merc: stranded -> caravan={caravan != null}, dead={second.Dead}, destroyed={second.Destroyed}");
            if (caravan == null || second.Dead || second.Destroyed) problems.Add("mercenary: a stranded colonist did not go on as a caravan");
            party.Disband();
            if (caravan != null) CaravanEnterMapUtility.Enter(caravan, map, CaravanEnterMode.Edge);
        }
    }
}
